using System;

namespace SaberChat
{
    // One outstanding operation. Retrying the same request cannot create a second room.
    internal sealed class RoomBrowser
    {
        private uint request = BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0);
        private byte[] pending;
        private float next;
        private readonly uint[] peers = new uint[Protocol.Limit + 1];
        internal RoomProtocol.Room[] Entries { get; private set; } = Array.Empty<RoomProtocol.Room>();
        internal uint Current { get; private set; }
        internal uint Membership { get; private set; }
        internal int Capacity { get; private set; } = Protocol.Limit;
        internal byte Result { get; private set; }
        internal bool Switching => pending != null && pending[13] != RoomProtocol.Browse;

        internal void Reset()
        {
            pending = null;
            next = 0;
            Current = Membership = 0;
            Result = RoomProtocol.Ok;
            Capacity = Protocol.Limit;
            Entries = Array.Empty<RoomProtocol.Room>();
            Array.Clear(peers, 0, peers.Length);
        }

        internal void Change(byte operation, uint target)
        {
            if (Membership == 0 || Switching) return;
            pending = RoomProtocol.Command(++request, Membership, operation, target);
            next = 0;
            Result = RoomProtocol.Ok;
        }

        internal byte[] Poll(float now)
        {
            if (now < next) return null;
            if (pending == null) pending = RoomProtocol.Command(++request, Membership, RoomProtocol.Browse, 0);
            next = now + (Switching ? .35f : 1f);
            return pending;
        }

        internal bool Apply(byte[] data, float now, Action<int> remove)
        {
            if (pending == null || RoomProtocol.Read(data, 5) != request) return false;
            uint membership = RoomProtocol.Read(data, 9);
            bool changed = Membership != 0 && Membership != membership;
            if (Switching || changed) Result = data[17];
            pending = null;
            next = now + 1;
            Entries = RoomProtocol.Rooms(data);
            Current = RoomProtocol.Read(data, 13);
            Membership = membership;
            Capacity = data[18];
            for (int i = 1; i <= Protocol.Limit; i++)
            {
                uint value = RoomProtocol.Peer(data, i);
                if (!changed && peers[i] != 0 && peers[i] != value) remove(i);
                peers[i] = value;
            }
            return changed;
        }

        internal bool Accept(byte[] packet)
        {
            uint sender = RoomProtocol.Read(packet, 9);
            int id = packet[4];
            if (sender == 0 || sender != peers[id] || RoomProtocol.Read(packet, 5) != Membership) return false;
            if (packet[16] == Protocol.Leave) peers[id] = 0;
            return true;
        }
    }
}
