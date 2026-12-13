using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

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

            void Request(Session sender, byte[] data)
            {
                uint request = RoomProtocol.Read(data, 5);
                uint origin = RoomProtocol.Read(data, 9);
                byte operation = data[13];
                uint target = RoomProtocol.Read(data, 14);
                byte result = RoomProtocol.Ok;
                var directory = sessions.Directory;
                var old = sender.Room;
                uint previous = sender.Membership;
                if (operation == RoomProtocol.Browse)
                    sender.UsesRooms = true;
                else if (!sender.UsesRooms) return;
                else if (sender.LastOrigin == origin && sender.LastRequest == request && origin != 0)
                    result = sender.LastResult;
                else if (origin != previous)
                    result = RoomProtocol.Stale;
                else
                {
                    if (operation == RoomProtocol.Create && !directory.Create(sender, target, Environment.TickCount64))
                        result = RoomProtocol.Unavailable;
                    if (operation == RoomProtocol.Join && !directory.Join(sender, target, Environment.TickCount64))
                        result = RoomProtocol.NotFound;
                    sender.LastOrigin = origin;
                    sender.LastRequest = request;
                    sender.LastResult = result;
                    if (old != sender.Room)
                    {
                        sender.ResetNoticeState();
                        Relay(Protocol.Packet(Protocol.Leave), sender, old, previous);
                        Console.WriteLine($"Moved {sender.Slot} room={sender.Room.Id} session={sender.Id}");
                    }
                }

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

            void Remove(Session session)
            {
                Relay(Protocol.Packet(Protocol.Leave), session);
                sessions.Remove(session, Environment.TickCount64);
                Console.WriteLine($"Left {session.Slot} session={session.Id}");
            }

            Console.WriteLine($"SaberChat UDP {udp.Client.LocalEndPoint} maxPlayers={sessions.Capacity}");
            while (true)
            {
                long now = Environment.TickCount64;
                sessions.Directory.Collect(now);
                for (int i = 1; i <= sessions.Capacity; i++)
                {
                    var peer = sessions[i];
                    if (peer != null && now - peer.LastActivity >= Protocol.TimeoutMs) Remove(peer);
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
                    if (created) Console.WriteLine($"Joined {peer.Slot} session={peer.Id}");
                    Send(udp, Protocol.Packet(Protocol.Welcome, peer.Slot), source);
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
                        Remove(sender);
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
    }
}
