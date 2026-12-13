using System;
using System.Collections.Generic;
using System.Net;

namespace SaberChat
{
    internal sealed class Session
    {
        internal const int MaxPendingNotices = 4;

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
        private readonly Queue<string> pendingNotices = new Queue<string>();
        private uint noticeSequence;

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
            session.Nickname = string.Empty;
            WorldDirectory.Leave(session, now);
            slots[session.Slot] = null;
        }
    }
}
