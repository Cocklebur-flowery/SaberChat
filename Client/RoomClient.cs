using System;
using System.Net;
using System.Net.Sockets;
using UnityEngine;
using TMPro;
using UnityEngine.XR;
using Logger = IPA.Logging.Logger;

namespace SaberChat
{
    internal sealed class RoomClient : MonoBehaviour
    {
        private static readonly XRNode[] Nodes = { XRNode.Head, XRNode.LeftHand, XRNode.RightHand };
        private readonly RemotePlayer[] players = new RemotePlayer[Protocol.Limit + 1];
        private readonly string[] names = new string[Protocol.Limit + 1];
        private byte[] namePacket;
        private TextMeshPro notice;
        private float noticeUntil;
        internal SocialMenu Menu;
        internal bool ShowNames = true, ShowModels = true;
        private UdpClient udp;
        private Logger log;
        private readonly LobbyMovement movement = new LobbyMovement();
        private readonly RoomVoice voice = new RoomVoice();
        private float voiceAck;
        private readonly PlayStatus playStatus = new PlayStatus();
        private float nextStatus, statusUntil;
        internal string MicStatus => voice.Status;
        internal void ToggleMic() => voice.Toggle(log);
        internal readonly RoomBrowser Browser = new RoomBrowser();
        private RoomSpaceClient space;
        private Action<byte[]> send;
        private byte slot;
        private uint sequence;
        private float nextJoin, nextPose, lastWelcome, nextNoticeReady;
        private uint noticeMembership, noticeSequence;

        internal string Host { get; private set; } = "127.0.0.1";
        internal string Nickname { get; private set; } = "";
        internal bool Connected => slot != 0;
        internal bool Connecting => udp != null && slot == 0;
        internal string Status => udp == null ? "Offline" :
            (slot == 0 ? "Connecting to " : "Connected to ") + Host + ":" + Protocol.Port;

        internal string Roster()
        {
            if (slot == 0) return "";
            var list = new System.Collections.Generic.List<string>();
            list.Add((Nickname.Length == 0 ? "Player" : Nickname) + " #" + slot + " (you)");
            foreach (var player in players)
                if (player != null) list.Add(player.DisplayName);
            return $"Online  {list.Count}/{Browser.Capacity}\n" + string.Join("     ", list.ToArray());
        }

        internal void Initialize(Logger logger)
        {
            log = logger;
            send = Send;
            space = new RoomSpaceClient(transform);
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged += SceneChanged;
            const string prefix = "--saberchat-name=";
            const string endpoint = "--saberchat=";
            string host = null;
            foreach (string arg in Environment.GetCommandLineArgs())
            {
                if (arg.StartsWith(prefix, StringComparison.Ordinal))
                    Nickname = arg.Substring(prefix.Length).Trim();
                if (arg.StartsWith(endpoint, StringComparison.Ordinal))
                    host = arg.Substring(endpoint.Length);
            }
            if (Protocol.NamePacket(Nickname) == null) Nickname = "";
            if (host != null)
            {
                string error = Connect(host, Nickname);
                if (error != null) log.Warn(error);
            }
        }

        internal string Connect(string host, string name)
        {
            host = (host ?? "").Trim();
            name = (name ?? "").Trim();
            if (!IPAddress.TryParse(host, out var address) || address.AddressFamily != AddressFamily.InterNetwork ||
                address.ToString() != host || address.Equals(IPAddress.Any) || address.GetAddressBytes()[0] >= 224)
                return "Enter an IPv4 address such as 192.168.1.20";
            var packet = Protocol.NamePacket(name);
            if (packet == null) return "Name: up to 16 letters, digits, spaces, - or _";
            Nickname = name;
            namePacket = packet;
            if (udp != null && host == Host) return null;
            Disconnect();
            Host = host;
            nextJoin = nextPose = 0;
            try
            {
                udp = new UdpClient();
                udp.Connect(address, Protocol.Port);
                udp.Client.Blocking = false;
                log.Info($"M1 connecting to {address}:{Protocol.Port}");
                return null;
            }
            catch (SocketException e)
            {
                log.Warn(e.Message);
                udp?.Close();
                udp = null;
                return "Connection failed: " + e.SocketErrorCode;
            }
        }

        private void SceneChanged(UnityEngine.SceneManagement.Scene previous, UnityEngine.SceneManagement.Scene current)
        {
            playStatus.Clear();
            nextStatus = 0;
            nextNoticeReady = 0;
            movement.Restore();
            space?.OnSceneChanged();
            if (notice) notice.gameObject.SetActive(false);
        }

        private void OnDisable()
        {
            voice.StopMic();
            movement.Restore();
            space?.SetHidden();
        }

        private void Update()
        {
            Menu?.Tick();
            if (udp == null) return;
            float now = Time.realtimeSinceStartup;
            if (slot != 0 && now - lastWelcome > Protocol.TimeoutMs / 1000f)
            {
                log.Warn("M1 disconnected. Retrying.");
                ResetRoom();
            }
            for (int i = 1; i < players.Length; i++)
                if (players[i] != null && now - players[i].Last > 2f) Remove(i);
            try
            {
                if (now >= nextJoin)
                {
                    nextJoin = now + 1;
                    Send(Protocol.Packet(Protocol.Join));
                }
                for (int i = 0; i < 32 && udp.Client.Poll(0, SelectMode.SelectRead); i++)
                {
                    IPEndPoint source = null;
                    Receive(udp.Receive(ref source), now);
                }
                if (voice.Ready && now - voiceAck > Protocol.TimeoutMs / 1000f)
                {
                    voice.Ready = false;
                    voice.StopMic();
                }
                if (slot != 0)
                {
                    var command = Browser.Poll(now);
                    if (command != null) Send(command);
                    if (Browser.Membership != 0 && now >= nextNoticeReady && CanShowNotice())
                    {
                        nextNoticeReady = now + 1f;
                        Send(NoticeProtocol.ReadyPacket(Browser.Membership));
                    }
                    movement.Tick(log, Menu != null && Menu.BlockMovement);
                    space?.Tick(now, slot, Browser.Membership, Menu != null && Menu.BlockInteraction, send);
                    voice.Capture(send, log);
                    if (now < statusUntil && now >= nextStatus)
                    {
                        nextStatus = now + .5f;
                        Send(playStatus.Snapshot());
                    }
                }
                else
                {
                    space?.SetHidden();
                }
                if (slot != 0 && now >= nextPose)
                {
                    nextPose = now + 1f / 30;
                    SendPose();
                }
            }
            catch (SocketException) { /* Nonblocking UDP can drop a frame. */ }
        }

        private void LateUpdate()
        {
            if (slot == 0 && (!notice || !notice.gameObject.activeSelf)) return;
            float now = Time.realtimeSinceStartup;
            var camera = Camera.main;
            foreach (var player in players) player?.Render(camera, now, ShowModels, ShowNames);
            space?.Render(camera);
            if (notice && notice.gameObject.activeSelf && now > noticeUntil)
                notice.gameObject.SetActive(false);
        }

        internal void Recenter() => movement.Restore();

        private static bool CanShowNotice() =>
            UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "MainMenu" && Camera.main;

        internal void Notify(string message)
        {
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "MainMenu") return;
            var camera = Camera.main;
            if (!camera)
            {
                if (notice) notice.gameObject.SetActive(false);
                return;
            }
            if (!notice) notice = RemotePlayer.Label(transform);
            ChineseText.Set(notice, message);
            var head = camera.transform;
            var forward = RemotePlayer.HorizontalForward(head);
            notice.transform.SetPositionAndRotation(head.position + forward * 1.6f + Vector3.up * .36f,
                Quaternion.LookRotation(forward, Vector3.up));
            noticeUntil = Time.realtimeSinceStartup + 2.5f;
            notice.gameObject.SetActive(true);
        }

        private void Send(byte[] data)
        {
            if (Browser.Membership != 0 && RoomProtocol.IsRoomData(data[3]))
                data = RoomProtocol.Wrap(data, Browser.Membership);
            udp.Send(data, data.Length);
        }

        private void SendPose()
        {
            var data = Protocol.Packet(Protocol.Pose);
            BitConverter.GetBytes(++sequence).CopyTo(data, 6);
            for (int i = 0; i < Nodes.Length; i++)
            {
                var device = InputDevices.GetDeviceAtXRNode(Nodes[i]);
                if (!device.isValid || !device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) ||
                    !tracked || !device.TryGetFeatureValue(CommonUsages.devicePosition, out Vector3 p) ||
                    !device.TryGetFeatureValue(CommonUsages.deviceRotation, out Quaternion q)) continue;
                movement.ToRoom(ref p, ref q);
                data[5] |= (byte)(1 << i);
                Buffer.BlockCopy(new[] { p.x, p.y, p.z, q.x, q.y, q.z, q.w }, 0, data, 10 + i * 28, 28);
            }
            Send(data);
        }

        private void Receive(byte[] data, float now)
        {
            if (SpaceProtocol.IsSpace(data))
            {
                if (slot != 0 && SpaceProtocol.Valid(data) && data[4] == slot)
                    space?.Receive(data, now, slot, Browser.Membership, send);
                return;
            }
            if (!Protocol.Valid(data) || data[4] == 0) return;
            byte id = data[4];
            if (data[3] == Protocol.Welcome)
            {
                lastWelcome = now;
                if (slot != id)
                {
                    ResetRoom();
                    slot = id;
                    log.Info($"M1 joined slot {slot}");
                }
                Send(namePacket);
                Send(Protocol.Packet(Protocol.VoiceReady));
                Send(Protocol.Packet(Protocol.StatusReady));
                return;
            }
            if (slot == 0) return;
            if (data[3] == Protocol.VoiceReady && id == slot)
            {
                voice.Ready = true;
                voiceAck = now;
                return;
            }
            if (data[3] == Protocol.StatusReady && id == slot)
            {
                statusUntil = now + Protocol.TimeoutMs / 1000f;
                return;
            }
            if (data[3] == RoomProtocol.Directory && id == slot)
            {
                if (Browser.Apply(data, now, Remove))
                {
                    ClearSpace();
                    log.Info($"Joined room {Browser.Current}");
                    Send(namePacket);
                }
                return;
            }
            if (data[3] == NoticeProtocol.Message && id == slot)
            {
                ReceiveNotice(data);
                return;
            }
            if (id == slot) return;
            if (data[3] == RoomProtocol.Scoped)
            {
                var message = RoomProtocol.Unwrap(data);
                if (!Protocol.Valid(message) || !Browser.Accept(data)) return;
                data = message;
            }
            else if (Browser.Membership != 0 && RoomProtocol.IsRoomData(data[3])) return;
            if (data[3] == Protocol.Status)
            {
                players[id]?.SetStatus(data, now);
                return;
            }
            if (data[3] == Protocol.Voice)
            {
                if (players[id] != null) voice.Receive(id, players[id].Root, data, log);
                return;
            }
            if (data[3] == Protocol.Name)
            {
                names[id] = Protocol.ReadName(data);
                players[id]?.Rename(names[id]);
                return;
            }
            if (data[3] == Protocol.Leave) Remove(id);
            if (data[3] != Protocol.Pose) return;
            if (players[id] == null)
            {
                players[id] = new RemotePlayer(transform, id, names[id]);
                Notify(players[id].DisplayName + " joined");
                log.Info($"M1 remote {id} connected");
            }
            players[id].Apply(data, now, space.PlayerOffset(id, slot));
        }

        private void Remove(int id)
        {
            voice.Remove(id);
            names[id] = null;
            if (players[id] == null) return;
            if (slot != 0) Notify(players[id].DisplayName + " left");
            Destroy(players[id].Root);
            players[id] = null;
            log.Info($"M1 remote {id} removed");
        }

        private void ReceiveNotice(byte[] data)
        {
            uint membership = NoticeProtocol.Membership(data);
            if (Browser.Membership == 0 || membership != Browser.Membership) return;
            uint seq = NoticeProtocol.Sequence(data);
            if (noticeMembership == membership)
            {
                if (unchecked((int)(seq - noticeSequence)) <= 0) return;
            }
            else
            {
                noticeMembership = membership;
            }
            noticeSequence = seq;
            string text = NoticeProtocol.ReadText(data);
            log.Info($"Notice: {text}");
            Notify(text);
        }

        private void ClearSpace()
        {
            movement.Restore();
            voice.StopMic();
            nextStatus = nextPose = nextNoticeReady = 0;
            noticeMembership = noticeSequence = 0;
            playStatus.Clear();
            space?.Clear();
            for (int i = 1; i < players.Length; i++) Remove(i);
            if (notice) notice.gameObject.SetActive(false);
        }

        private void ResetRoom()
        {
            slot = 0;
            voice.Ready = false;
            statusUntil = 0;
            Browser.Reset();
            ClearSpace();
        }

        private void OnDestroy()
        {
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged -= SceneChanged;
            Disconnect();
            space?.Dispose();
        }

        internal void Disconnect()
        {
            if (udp == null) return;
            try { Send(Protocol.Packet(Protocol.Leave)); }
            catch (SocketException) { }
            finally { udp.Close(); udp = null; ResetRoom(); }
            log.Info("Disconnected manually. Retries stopped.");
        }
    }
}
