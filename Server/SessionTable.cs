using System;
using System.Net;

namespace SaberChat
{
    internal sealed class Session
    {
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
        internal bool AcceptsNames;
        internal bool AcceptsVoice;
        internal bool AcceptsStatus;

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
            WorldDirectory.Leave(session, now);
            slots[session.Slot] = null;
        }
    }
}
