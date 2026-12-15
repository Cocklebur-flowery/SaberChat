using System;
using System.Net;

namespace SaberChat
{
    internal sealed class ServerRuntime
    {
        private readonly SessionTable sessions;
        private readonly Action<byte[], IPEndPoint> send;
        private readonly Func<long> clock;
        private readonly PluginHost plugins;
        private readonly Action<WorldDirectory.Room> onRoomDestroyed;

        internal SessionTable Sessions => sessions;
        internal PluginHost Plugins => plugins;

        internal ServerRuntime(SessionTable sessions, Action<byte[], IPEndPoint> send,
            Func<long> clock = null, string pluginsDirectory = null)
        {
            this.sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            this.send = send ?? throw new ArgumentNullException(nameof(send));
            this.clock = clock ?? DefaultClock;
            plugins = new PluginHost(
                sessions,
                (id, text) => SendNotice(id, text, this.clock()),
                pluginsDirectory,
                onSpaceDelta: (room, delta) => BroadcastSpaceDelta(room, delta, this.clock()));
            onRoomDestroyed = plugins.OnRoomDestroyed;
        }

        private static long DefaultClock() => Environment.TickCount64;

        internal bool SendNotice(Guid sessionId, string text, long now) =>
            SendNotice(sessions.Find(sessionId), text, now);

        internal bool SendNotice(Session session, string text, long now)
        {
            if (session == null || session.Room == null || session.Membership == 0) return false;
            if (!NoticeProtocol.TryNormalize(text, out string normalized)) return false;
            if (session.IsNoticeReady(now))
            {
                var packet = NoticeProtocol.Create(session.Slot, session.Membership,
                    session.NextNoticeSequence(), normalized);
                if (packet == null) return false;
                send(packet, session.Endpoint);
                return true;
            }
            return session.QueueNotice(normalized);
        }

        private void FlushNotices(Session session)
        {
            while (session.TryDequeueNotice(out string text))
            {
                var packet = NoticeProtocol.Create(session.Slot, session.Membership,
                    session.NextNoticeSequence(), text);
                if (packet != null) send(packet, session.Endpoint);
            }
        }

        private void BroadcastSpaceDelta(WorldDirectory.Room room, RoomSpace.DeltaRecord delta, long now)
        {
            for (int i = 1; i <= sessions.Capacity; i++)
            {
                var recipient = sessions[i];
                if (recipient == null || recipient.Room != room || !recipient.IsSpaceReady(now)) continue;
                var packet = delta.BuildPacket(recipient.Slot, recipient.Membership);
                if (packet != null) send(packet, recipient.Endpoint);
            }
        }

        internal void HandleSpacePacket(Session sender, byte[] data, long now)
        {
            if (data[3] == SpaceProtocol.Ready)
            {
                uint membership = SpaceProtocol.Membership(data);
                if (!sender.UsesRooms || sender.Room == null || membership != sender.Membership) return;
                uint reported = SpaceProtocol.ReadyRevision(data);
                sender.MarkSpaceReady(reported, now);
                var space = sender.Room.Space;
                if (reported == space.Revision) return;
                if (reported != 0 && space.TryGetDirectDelta(reported, out var delta))
                {
                    var packet = delta.BuildPacket(sender.Slot, sender.Membership);
                    if (packet != null) send(packet, sender.Endpoint);
                    return;
                }
                var snapshot = space.BuildSnapshot(sender.Slot, sender.Membership);
                if (snapshot != null) send(snapshot, sender.Endpoint);
                return;
            }

            if (data[3] == SpaceProtocol.Interact)
            {
                uint membership = SpaceProtocol.Membership(data);
                if (sender.Room == null || membership != sender.Membership ||
                    !sender.IsSpaceSynced(sender.Room.Space.Revision, now)) return;
                uint requestId = SpaceProtocol.InteractRequestId(data);
                if (!sender.TryAcceptInteractRequest(requestId)) return;
                if (sender.IsInteractRateLimited(now)) return;
                uint entityId = SpaceProtocol.InteractEntityId(data);
                if (!sender.Room.Space.TryGet(entityId, out var entity, out string ownerPluginId)) return;
                if (!entity.Interactable) return;
                if (!sender.IsWithinInteractRange(entity, now)) return;
                sender.MarkInteractAccepted(now);
                plugins?.OnEntityInteracted(sender, sender.Room, ownerPluginId, entity);
            }
        }

        private void Relay(byte[] data, Session sender, WorldDirectory.Room room = null, uint previous = 0)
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
                send(message, recipient.Endpoint);
            }
        }

        private void SendDirectory(Session sender, uint request, byte result)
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
            send(snapshot, sender.Endpoint);
        }

        private void Request(Session sender, byte[] data)
        {
            uint request = RoomProtocol.Read(data, 5);
            uint origin = RoomProtocol.Read(data, 9);
            byte operation = data[13];
            uint target = RoomProtocol.Read(data, 14);
            var directory = sessions.Directory;
            var old = sender.Room;
            uint previous = sender.Membership;
            long now = clock();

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
                    sender.ResetSpaceState();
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
                        SendNotice(sender, createRequest.CancelReason, now);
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
                        SendNotice(sender, joinRequest.CancelReason, now);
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

        private void Remove(Session session, bool timedOut)
        {
            var snapshot = PluginHost.Snapshot(session);
            Relay(Protocol.Packet(Protocol.Leave), session);
            sessions.Remove(session, clock());
            Console.WriteLine($"Left {session.Slot} session={session.Id}{(timedOut ? " timeout" : "")}");
            plugins.OnSessionLeft(snapshot, timedOut);
        }

        internal void Tick()
        {
            long now = clock();
            sessions.Directory.Collect(now, onRoomDestroyed);
            for (int i = 1; i <= sessions.Capacity; i++)
            {
                var peer = sessions[i];
                if (peer != null && now - peer.LastActivity >= Protocol.TimeoutMs) Remove(peer, true);
            }
        }

        internal void Receive(IPEndPoint source, byte[] data)
        {
            bool isSpace = SpaceProtocol.IsSpace(data);
            if (data == null || data.Length < 5 || data[4] != 0 ||
                (isSpace ? !SpaceProtocol.Valid(data) : !Protocol.Valid(data))) return;

            if (data[3] == Protocol.Join)
            {
                var peer = sessions.Join(source, clock(), out bool created);
                if (peer == null) return;
                send(Protocol.Packet(Protocol.Welcome, peer.Slot), source);
                if (created)
                {
                    Console.WriteLine($"Joined {peer.Slot} session={peer.Id}");
                    plugins.OnSessionJoined(peer);
                }
                return;
            }

            var sender = sessions.Find(source);
            if (sender == null) return;
            if (isSpace)
            {
                HandleSpacePacket(sender, data, clock());
                return;
            }
            if (data[3] == RoomProtocol.Request)
            {
                Request(sender, data);
                return;
            }
            if (data[3] == NoticeProtocol.Ready)
            {
                if (sender.UsesRooms && NoticeProtocol.Membership(data) == sender.Membership)
                {
                    sender.MarkNoticeReady(clock());
                    FlushNotices(sender);
                }
                return;
            }
            if (data[3] == RoomProtocol.Scoped)
            {
                if (!sender.UsesRooms || RoomProtocol.Read(data, 5) != sender.Membership ||
                    RoomProtocol.Read(data, 9) != 0) return;
                data = RoomProtocol.Unwrap(data);
                if (!Protocol.Valid(data)) return;
            }
            else if (sender.UsesRooms && RoomProtocol.IsRoomData(data[3])) return;
            switch (data[3])
            {
                case Protocol.Leave:
                    Remove(sender, false);
                    break;
                case Protocol.StatusReady:
                    sender.AcceptsStatus = true;
                    send(Protocol.Packet(Protocol.StatusReady, sender.Slot), source);
                    break;
                case Protocol.VoiceReady:
                    sender.AcceptsVoice = true;
                    send(Protocol.Packet(Protocol.VoiceReady, sender.Slot), source);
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
                    long poseNow = clock();
                    sender.LastActivity = poseNow;
                    sender.RecordPose(data, poseNow);
                    Relay(data, sender);
                    break;
            }
        }
    }
}
