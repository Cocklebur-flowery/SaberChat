using System;
using System.Collections.Generic;
using System.Net;

namespace SaberChat
{
    internal sealed class Session
    {
        internal const int MaxPendingNotices = 4;
        internal const int PoseMaxAgeMs = 2000;
        internal const int InteractCooldownMs = 200;
        internal const float MaxInteractDistance = 3.5f;

        // A slot can be reused. This identity lasts for one connection only.
        internal readonly Guid Id = Guid.NewGuid();
        internal readonly byte Slot;
        internal readonly IPEndPoint Endpoint;
        internal WorldDirectory.Room Room;
        internal uint Membership;
        internal bool UsesRooms;
        internal uint LastRequest, LastOrigin;
        internal byte LastResult;
        internal long LastActivity;
        internal string Nickname = string.Empty;
        internal bool AcceptsNames;
        internal bool AcceptsVoice;
        internal bool AcceptsStatus;
        internal uint NoticeMembership;
        internal long LastNoticeReady;
        internal uint SpaceMembership;
        internal uint SpaceRevision;
        internal long LastSpaceReady;
        private readonly Queue<string> pendingNotices = new Queue<string>();
        private uint noticeSequence;
        private uint poseMembership;
        private uint lastPoseSequence;
        private long lastPoseTime;
        private byte poseMask;
        private bool hasPose;
        private readonly float[] poseX = new float[3];
        private readonly float[] poseY = new float[3];
        private readonly float[] poseZ = new float[3];
        private uint lastInteractMembership;
        private uint lastInteractRequest;
        private long lastInteractTime;
        private bool hasAcceptedInteract;

        internal Session(byte slot, IPEndPoint endpoint, long now)
        {
            Slot = slot;
            Endpoint = endpoint;
            LastActivity = now;
        }

        internal bool Accepts(byte kind) =>
            (kind != Protocol.Name || AcceptsNames) &&
            (kind != Protocol.Voice || AcceptsVoice) &&
            (kind != Protocol.Status || AcceptsStatus);

        internal bool IsNoticeReady(long now) =>
            UsesRooms && Membership != 0 && NoticeMembership == Membership &&
            now >= LastNoticeReady && now - LastNoticeReady < Protocol.TimeoutMs;

        internal void MarkNoticeReady(long now)
        {
            NoticeMembership = Membership;
            LastNoticeReady = now;
        }

        internal uint NextNoticeSequence()
        {
            if (++noticeSequence == 0) noticeSequence = 1;
            return noticeSequence;
        }

        internal bool QueueNotice(string text)
        {
            if (Membership == 0 || NoticeMembership == Membership || pendingNotices.Count >= MaxPendingNotices)
                return false;
            pendingNotices.Enqueue(text);
            return true;
        }

        internal bool TryDequeueNotice(out string text)
        {
            if (pendingNotices.Count == 0)
            {
                text = null;
                return false;
            }
            text = pendingNotices.Dequeue();
            return true;
        }

        internal void ResetNoticeState()
        {
            NoticeMembership = 0;
            LastNoticeReady = 0;
            pendingNotices.Clear();
        }

        internal bool IsSpaceReady(long now) =>
            UsesRooms && Membership != 0 && SpaceMembership == Membership &&
            now >= LastSpaceReady && now - LastSpaceReady < Protocol.TimeoutMs;

        internal bool IsSpaceSynced(uint roomRevision, long now) =>
            IsSpaceReady(now) && roomRevision != 0 && SpaceRevision == roomRevision;

        internal void MarkSpaceReady(uint reportedRevision, long now)
        {
            SpaceMembership = Membership;
            SpaceRevision = reportedRevision;
            LastSpaceReady = now;
        }

        internal void RecordPose(byte[] data, long now)
        {
            if (Membership == 0) return;
            uint seq = BitConverter.ToUInt32(data, 6);
            if (poseMembership == Membership && hasPose && unchecked((int)(seq - lastPoseSequence)) <= 0)
                return;
            byte mask = data[5];
            poseMembership = Membership;
            lastPoseSequence = seq;
            poseMask = mask;
            hasPose = true;
            if (mask == 0)
            {
                lastPoseTime = 0;
                return;
            }
            lastPoseTime = now;
            for (int i = 0; i < 3; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                int offset = 10 + i * 28;
                poseX[i] = BitConverter.ToSingle(data, offset);
                poseY[i] = BitConverter.ToSingle(data, offset + 4);
                poseZ[i] = BitConverter.ToSingle(data, offset + 8);
            }
        }

        internal bool TryAcceptInteractRequest(uint requestId)
        {
            if (Membership == 0 || requestId == 0) return false;
            if (lastInteractMembership == Membership &&
                unchecked((int)(requestId - lastInteractRequest)) <= 0)
                return false;
            lastInteractMembership = Membership;
            lastInteractRequest = requestId;
            return true;
        }

        internal bool IsInteractRateLimited(long now) =>
            hasAcceptedInteract && now >= lastInteractTime && now - lastInteractTime < InteractCooldownMs;

        internal void MarkInteractAccepted(long now)
        {
            hasAcceptedInteract = true;
            lastInteractTime = now;
        }

        internal bool IsWithinInteractRange(SpaceProtocol.EntityData entity, long now)
        {
            if (!hasPose || poseMask == 0 || poseMembership != Membership ||
                now < lastPoseTime || now - lastPoseTime >= PoseMaxAgeMs)
                return false;
            float spawnX = SpaceProtocol.SpawnX(Slot);
            float halfExtent = 0.5f * Math.Max(entity.ScaleX, Math.Max(entity.ScaleY, entity.ScaleZ));
            float maxReach = MaxInteractDistance + halfExtent;
            float limitSq = maxReach * maxReach;
            for (int i = 0; i < 3; i++)
            {
                if ((poseMask & (1 << i)) == 0) continue;
                float dx = (poseX[i] + spawnX) - entity.PosX;
                float dy = poseY[i] - entity.PosY;
                float dz = poseZ[i] - entity.PosZ;
                if (dx * dx + dy * dy + dz * dz <= limitSq) return true;
            }
            return false;
        }

        internal void ResetSpaceState()
        {
            SpaceMembership = 0;
            SpaceRevision = 0;
            LastSpaceReady = 0;
            poseMembership = 0;
            lastPoseSequence = 0;
            lastPoseTime = 0;
            poseMask = 0;
            hasPose = false;
            lastInteractMembership = 0;
            lastInteractRequest = 0;
            lastInteractTime = 0;
            hasAcceptedInteract = false;
        }
    }

    internal sealed class SessionTable
    {
        private readonly Session[] slots;
        internal readonly WorldDirectory Directory = new WorldDirectory();
        internal int Capacity => slots.Length - 1;
        internal Session this[int slot] => slots[slot];

        internal SessionTable(int capacity)
        {
            if (capacity < 1 || capacity > Protocol.Limit)
                throw new ArgumentOutOfRangeException(nameof(capacity));
            slots = new Session[capacity + 1]; // Slot zero is reserved by the protocol.
        }

        internal Session Find(IPEndPoint source)
        {
            for (int i = 1; i <= Capacity; i++)
                if (source.Equals(slots[i]?.Endpoint)) return slots[i];
            return null;
        }

        internal Session Find(Guid id)
        {
            for (int i = 1; i <= Capacity; i++)
                if (slots[i]?.Id == id) return slots[i];
            return null;
        }

        internal Session Join(IPEndPoint source, long now, out bool created)
        {
            created = false;
            var current = Find(source);
            if (current != null)
            {
                current.LastActivity = now;
                return current;
            }

            for (byte slot = 1; slot <= Capacity; slot++)
            {
                if (slots[slot] != null) continue;
                created = true;
                var session = new Session(slot, source, now);
                Directory.Enter(session);
                return slots[slot] = session;
            }
            return null;
        }

        internal void Remove(Session session, long now)
        {
            if (slots[session.Slot] != session) return;
            session.ResetNoticeState();
            session.ResetSpaceState();
            session.Nickname = string.Empty;
            WorldDirectory.Leave(session, now);
            slots[session.Slot] = null;
        }
    }
}
