using System;

namespace SaberChat.API
{
    public interface IPluginEvents
    {
        event Action<SessionJoinedEvent> SessionJoined;
        event Action<SessionLeftEvent> SessionLeft;
        event Action<RoomCreateRequest> BeforeCreateRoom;
        event Action<RoomCreatedEvent> RoomCreated;
        event Action<RoomCreateRejectedEvent> RoomCreateRejected;
        event Action<RoomJoinRequest> BeforeJoinRoom;
        event Action<RoomJoinedEvent> RoomJoined;
        event Action<RoomJoinRejectedEvent> RoomJoinRejected;
        event Action<RoomDestroyedEvent> RoomDestroyed;
        event Action<EntityInteractedEvent> EntityInteracted;
    }

    public readonly struct SessionJoinedEvent
    {
        public SessionSnapshot Session { get; }

        public SessionJoinedEvent(SessionSnapshot session)
        {
            Session = session;
        }
    }

    public readonly struct SessionLeftEvent
    {
        public SessionSnapshot Session { get; }
        public bool TimedOut { get; }

        public SessionLeftEvent(SessionSnapshot session, bool timedOut)
        {
            Session = session;
            TimedOut = timedOut;
        }
    }

    public sealed class RoomCreateRequest
    {
        public SessionSnapshot Session { get; }
        public uint WorldId { get; }
        public string WorldName { get; }
        public bool IsCancelled { get; private set; }
        public string CancelReason { get; private set; } = string.Empty;

        public RoomCreateRequest(SessionSnapshot session, uint worldId, string worldName)
        {
            Session = session;
            WorldId = worldId;
            WorldName = worldName ?? string.Empty;
        }

        public void Cancel(string reason = null)
        {
            if (IsCancelled) return;
            IsCancelled = true;
            CancelReason = string.IsNullOrWhiteSpace(reason) ? string.Empty : reason.Trim();
        }
    }

    public readonly struct RoomCreatedEvent
    {
        public SessionSnapshot Session { get; }
        public RoomSnapshot Room { get; }
        public uint PreviousRoomId { get; }

        public RoomCreatedEvent(SessionSnapshot session, RoomSnapshot room, uint previousRoomId)
        {
            Session = session;
            Room = room;
            PreviousRoomId = previousRoomId;
        }
    }

    public readonly struct RoomCreateRejectedEvent
    {
        private readonly string worldName;
        private readonly string reason;

        public SessionSnapshot Session { get; }
        public uint WorldId { get; }
        public string WorldName => worldName ?? string.Empty;
        public string Reason => reason ?? string.Empty;
        public bool CancelledByPlugin { get; }

        public RoomCreateRejectedEvent(SessionSnapshot session, uint worldId, string worldName,
            string reason, bool cancelledByPlugin)
        {
            Session = session;
            WorldId = worldId;
            this.worldName = worldName ?? string.Empty;
            this.reason = reason ?? string.Empty;
            CancelledByPlugin = cancelledByPlugin;
        }
    }

    public sealed class RoomJoinRequest
    {
        public SessionSnapshot Session { get; }
        public RoomSnapshot TargetRoom { get; }
        public bool IsCancelled { get; private set; }
        public string CancelReason { get; private set; } = string.Empty;

        public RoomJoinRequest(SessionSnapshot session, RoomSnapshot targetRoom)
        {
            Session = session;
            TargetRoom = targetRoom;
        }

        public void Cancel(string reason = null)
        {
            if (IsCancelled) return;
            IsCancelled = true;
            CancelReason = string.IsNullOrWhiteSpace(reason) ? string.Empty : reason.Trim();
        }
    }

    public readonly struct RoomJoinedEvent
    {
        public SessionSnapshot Session { get; }
        public RoomSnapshot Room { get; }
        public uint PreviousRoomId { get; }

        public RoomJoinedEvent(SessionSnapshot session, RoomSnapshot room, uint previousRoomId)
        {
            Session = session;
            Room = room;
            PreviousRoomId = previousRoomId;
        }
    }

    public readonly struct RoomJoinRejectedEvent
    {
        private readonly string reason;

        public SessionSnapshot Session { get; }
        public uint TargetRoomId { get; }
        public RoomSnapshot? TargetRoom { get; }
        public string Reason => reason ?? string.Empty;
        public bool CancelledByPlugin { get; }

        public RoomJoinRejectedEvent(SessionSnapshot session, uint targetRoomId, RoomSnapshot? targetRoom,
            string reason, bool cancelledByPlugin)
        {
            Session = session;
            TargetRoomId = targetRoomId;
            TargetRoom = targetRoom;
            this.reason = reason ?? string.Empty;
            CancelledByPlugin = cancelledByPlugin;
        }
    }

    public readonly struct RoomDestroyedEvent
    {
        public RoomSnapshot Room { get; }

        public RoomDestroyedEvent(RoomSnapshot room)
        {
            Room = room;
        }
    }

    public readonly struct EntityInteractedEvent
    {
        public SessionSnapshot Session { get; }
        public RoomSnapshot Room { get; }
        public EntitySnapshot Entity { get; }

        public EntityInteractedEvent(SessionSnapshot session, RoomSnapshot room, EntitySnapshot entity)
        {
            Session = session;
            Room = room;
            Entity = entity;
        }
    }
}
