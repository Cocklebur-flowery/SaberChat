using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;

namespace SaberChat
{
    internal static class Program
    {
        static int Main(string[] args)
        {
            ServerOptions options;
            try { options = ServerOptions.Parse(args); }
            catch (Exception e) when (e is FormatException || e is JsonException || e is IOException ||
                                      e is UnauthorizedAccessException || e is ArgumentException ||
                                      e is InvalidOperationException)
            {
                Console.Error.WriteLine($"Configuration error: {e.Message}");
                return 2;
            }

            var endpoint = new IPEndPoint(options.BindAddress, Protocol.Port);
            UdpClient udp;
            try { udp = new UdpClient(endpoint); }
            catch (SocketException e)
            {
                Console.Error.WriteLine($"Cannot bind {endpoint}: {e.SocketErrorCode}");
                return 1;
            }

            using (udp) Run(udp, new SessionTable(options.MaxPlayers));
            return 0;
        }

        static void Send(UdpClient udp, byte[] data, IPEndPoint target)
        {
            try { udp.Send(data, data.Length, target); }
            catch (SocketException e) { Console.Error.WriteLine(e.SocketErrorCode); }
        }

        internal static bool SendNotice(UdpClient udp, SessionTable sessions, Guid sessionId, string text, long now) =>
            SendNotice(udp, sessions.Find(sessionId), text, now);

        internal static bool SendNotice(UdpClient udp, Session session, string text, long now)
        {
            if (session == null || session.Room == null || session.Membership == 0) return false;
            if (!NoticeProtocol.TryNormalize(text, out string normalized)) return false;
            if (session.IsNoticeReady(now))
            {
                var packet = NoticeProtocol.Create(session.Slot, session.Membership,
                    session.NextNoticeSequence(), normalized);
                if (packet == null) return false;
                Send(udp, packet, session.Endpoint);
                return true;
            }
            return session.QueueNotice(normalized);
        }

        private static void FlushNotices(UdpClient udp, Session session)
        {
            while (session.TryDequeueNotice(out string text))
            {
                var packet = NoticeProtocol.Create(session.Slot, session.Membership,
                    session.NextNoticeSequence(), text);
                if (packet != null) Send(udp, packet, session.Endpoint);
            }
        }

        static void Run(UdpClient udp, SessionTable sessions)
        {
            var plugins = new PluginHost(sessions,
                (id, text) => SendNotice(udp, sessions, id, text, Environment.TickCount64));
            var console = new ConsoleHost(sessions, plugins);
            using var stop = new CancellationTokenSource();

            void OnCancel(object sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                try { stop.Cancel(); }
                catch (ObjectDisposedException) { }
            }

            void Relay(byte[] data, Session sender, WorldDirectory.Room room = null, uint previous = 0)
            {
                data[4] = sender.Slot;
                for (int i = 1; i <= sessions.Capacity; i++)
                {
                    var recipient = sessions[i];
                    if (recipient == null || recipient == sender || recipient.Room != (room ?? sender.Room) ||
                        !recipient.Accepts(data[3])) continue;
                    var message = recipient.UsesRooms
                        ? RoomProtocol.Wrap(data, recipient.Membership, previous == 0 ? sender.Membership : previous)
                        : data;
                    Send(udp, message, recipient.Endpoint);
                }
            }

            void SendDirectory(Session sender, uint request, byte result)
            {
                var directory = sessions.Directory;
                var snapshot = RoomProtocol.Snapshot(sender.Slot, request, sender.Membership,
                    sender.Room.Id, result, sessions.Capacity, directory.Rooms.Count);
                for (int i = 1; i <= sessions.Capacity; i++)
                {
                    var peer = sessions[i];
                    if (peer != null && peer.Room == sender.Room)
                        RoomProtocol.SetPeer(snapshot, peer.Slot, peer.Membership);
                }
                for (int i = 0; i < directory.Rooms.Count; i++)
                {
                    var room = directory.Rooms[i];
                    RoomProtocol.SetRoom(snapshot, i, room.Id, room.World, room.Count);
                }
                Send(udp, snapshot, sender.Endpoint);
            }

            void Request(Session sender, byte[] data)
            {
                uint request = RoomProtocol.Read(data, 5);
                uint origin = RoomProtocol.Read(data, 9);
                byte operation = data[13];
                uint target = RoomProtocol.Read(data, 14);
                var directory = sessions.Directory;
                var old = sender.Room;
                uint previous = sender.Membership;
                long now = Environment.TickCount64;

                void Reply(byte status)
                {
                    sender.LastOrigin = origin;
                    sender.LastRequest = request;
                    sender.LastResult = status;
                    SendDirectory(sender, request, status);
                }

                void CompleteMove()
                {
                    if (old != sender.Room)
                    {
                        sender.ResetNoticeState();
                        Relay(Protocol.Packet(Protocol.Leave), sender, old, previous);
                        Console.WriteLine($"Moved {sender.Slot} room={sender.Room.Id} session={sender.Id}");
                    }
                    Reply(RoomProtocol.Ok);
                }

                if (operation == RoomProtocol.Browse)
                {
                    sender.UsesRooms = true;
                    SendDirectory(sender, request, RoomProtocol.Ok);
                    return;
                }
                if (!sender.UsesRooms) return;
                if (sender.LastOrigin == origin && origin != 0)
                {
                    if (request == sender.LastRequest)
                    {
                        SendDirectory(sender, request, sender.LastResult);
                        return;
                    }
                    if (unchecked((int)(request - sender.LastRequest)) < 0)
                    {
                        SendDirectory(sender, request, RoomProtocol.Stale);
                        return;
                    }
                }
                if (origin != previous)
                {
                    SendDirectory(sender, request, RoomProtocol.Stale);
                    return;
                }

                if (operation == RoomProtocol.Create)
                {
                    string worldName = WorldDirectory.WorldName(target);
                    if (!directory.CanCreate(target))
                    {
                        Reply(RoomProtocol.Unavailable);
                        plugins.OnRoomCreateRejected(sender, target, worldName,
                            target >= RoomProtocol.Worlds.Length ? "Invalid world." : "Room limit reached.", false);
                        return;
                    }

                    var createRequest = plugins.OnBeforeCreateRoom(sender, target, worldName);
                    if (createRequest.IsCancelled)
                    {
                        Reply(RoomProtocol.Unavailable);
                        if (!string.IsNullOrEmpty(createRequest.CancelReason))
                            SendNotice(udp, sender, createRequest.CancelReason, now);
                        plugins.OnRoomCreateRejected(sender, target, worldName, createRequest.CancelReason, true);
                        return;
                    }

                    if (!directory.Create(sender, target, now))
                    {
                        Reply(RoomProtocol.Unavailable);
                        plugins.OnRoomCreateRejected(sender, target, worldName, "Room unavailable.", false);
                        return;
                    }

                    CompleteMove();
                    if (old != sender.Room)
                        plugins.OnRoomCreated(sender, sender.Room, old.Id);
                    return;
                }

                if (operation == RoomProtocol.Join)
                {
                    var room = directory.Find(target);
                    if (room == null)
                    {
                        Reply(RoomProtocol.NotFound);
                        plugins.OnRoomJoinRejected(sender, target, null, "Room not found.", false);
                        return;
                    }

                    if (room == old)
                    {
                        Reply(RoomProtocol.Ok);
                        return;
                    }

                    var joinRequest = plugins.OnBeforeJoinRoom(sender, room);
                    if (joinRequest.IsCancelled)
                    {
                        Reply(RoomProtocol.Unavailable);
                        if (!string.IsNullOrEmpty(joinRequest.CancelReason))
                            SendNotice(udp, sender, joinRequest.CancelReason, now);
                        plugins.OnRoomJoinRejected(sender, target, room, joinRequest.CancelReason, true);
                        return;
                    }

                    if (!directory.Join(sender, target, now))
                    {
                        Reply(RoomProtocol.NotFound);
                        plugins.OnRoomJoinRejected(sender, target, null, "Room not found.", false);
                        return;
                    }

                    CompleteMove();
                    if (old != sender.Room)
                        plugins.OnRoomJoined(sender, sender.Room, old.Id);
                    return;
                }
            }

            void Remove(Session session, bool timedOut)
            {
                var snapshot = PluginHost.Snapshot(session);
                Relay(Protocol.Packet(Protocol.Leave), session);
                sessions.Remove(session, Environment.TickCount64);
                Console.WriteLine($"Left {session.Slot} session={session.Id}{(timedOut ? " timeout" : "")}");
                plugins.OnSessionLeft(snapshot, timedOut);
            }

            Console.CancelKeyPress += OnCancel;
            plugins.LoadAll();
            console.StartReader();
            Console.WriteLine($"SaberChat UDP {udp.Client.LocalEndPoint} maxPlayers={sessions.Capacity}");
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    if (console.Drain(8))
                    {
                        stop.Cancel();
                        break;
                    }
                    long now = Environment.TickCount64;
                    sessions.Directory.Collect(now);
                    for (int i = 1; i <= sessions.Capacity; i++)
                    {
                        var peer = sessions[i];
                        if (peer != null && now - peer.LastActivity >= Protocol.TimeoutMs) Remove(peer, true);
                    }
                    if (!udp.Client.Poll(100000, SelectMode.SelectRead)) continue;
                    IPEndPoint source = null;
                    byte[] data;
                    try { data = udp.Receive(ref source); }
                    catch (SocketException) { continue; }
                    if (!Protocol.Valid(data) || data[4] != 0) continue;

                    if (data[3] == Protocol.Join)
                    {
                        var peer = sessions.Join(source, Environment.TickCount64, out bool created);
                        if (peer == null) continue;
                        Send(udp, Protocol.Packet(Protocol.Welcome, peer.Slot), source);
                        if (created)
                        {
                            Console.WriteLine($"Joined {peer.Slot} session={peer.Id}");
                            plugins.OnSessionJoined(peer);
                        }
                        continue;
                    }

                    var sender = sessions.Find(source);
                    if (sender == null) continue;
                    if (data[3] == RoomProtocol.Request)
                    {
                        Request(sender, data);
                        continue;
                    }
                    if (data[3] == NoticeProtocol.Ready)
                    {
                        if (sender.UsesRooms && NoticeProtocol.Membership(data) == sender.Membership)
                        {
                            sender.MarkNoticeReady(Environment.TickCount64);
                            FlushNotices(udp, sender);
                        }
                        continue;
                    }
                    if (data[3] == RoomProtocol.Scoped)
                    {
                        if (!sender.UsesRooms || RoomProtocol.Read(data, 5) != sender.Membership ||
                            RoomProtocol.Read(data, 9) != 0) continue;
                        data = RoomProtocol.Unwrap(data);
                        if (!Protocol.Valid(data)) continue;
                    }
                    else if (sender.UsesRooms && RoomProtocol.IsRoomData(data[3])) continue;
                    switch (data[3])
                    {
                        case Protocol.Leave:
                            Remove(sender, false);
                            break;
                        case Protocol.StatusReady:
                            sender.AcceptsStatus = true;
                            Send(udp, Protocol.Packet(Protocol.StatusReady, sender.Slot), source);
                            break;
                        case Protocol.VoiceReady:
                            sender.AcceptsVoice = true;
                            Send(udp, Protocol.Packet(Protocol.VoiceReady, sender.Slot), source);
                            break;
                        case Protocol.Status when sender.AcceptsStatus:
                        case Protocol.Voice when sender.AcceptsVoice:
                            Relay(data, sender);
                            break;
                        case Protocol.Name:
                            sender.AcceptsNames = true;
                            sender.Nickname = Protocol.ReadName(data);
                            Relay(data, sender);
                            break;
                        case Protocol.Pose:
                            sender.LastActivity = Environment.TickCount64;
                            Relay(data, sender);
                            break;
                    }
                }
            }
            finally
            {
                console.StopReader();
                Console.CancelKeyPress -= OnCancel;
                plugins.Shutdown();
            }
        }
    }
}
