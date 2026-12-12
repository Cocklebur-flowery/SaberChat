using System;

namespace SaberChat
{
    // Optional v1 extension. All integers are little endian. A membership changes on every move.
    internal static class RoomProtocol
    {
        internal const byte Request = 10, Directory = 11, Scoped = 12;
        internal const byte Browse = 0, Create = 1, Join = 2;
        internal const byte Ok = 0, NotFound = 1, Unavailable = 2, Stale = 3;
        internal const int MaxRooms = 16;
        internal const uint Lobby = 1;
        internal static readonly string[] Worlds = { "Lobby", "Lounge", "Practice" };
        private const int Entries = 19 + Protocol.Limit * 4;

        internal struct Room
        {
            internal uint Id;
            internal byte World, Count;
        }

        internal static uint Read(byte[] data, int index) => BitConverter.ToUInt32(data, index);
        private static void Write(byte[] data, int index, uint value) => BitConverter.GetBytes(value).CopyTo(data, index);

        // Request: request ID, expected membership, operation, target world index or room ID.
        internal static byte[] Command(uint request, uint membership, byte operation, uint target)
        {
            var data = Protocol.Packet(Request);
            Array.Resize(ref data, 18);
            Write(data, 5, request);
            Write(data, 9, membership);
            data[13] = operation;
            Write(data, 14, target);
            return data;
        }

        // Directory: echoed request, membership, room ID, result, capacity, same-room peers, room list.
        internal static byte[] Snapshot(byte slot, uint request, uint membership, uint room,
            byte result, int capacity, int count)
        {
            var data = Protocol.Packet(Directory, slot);
            Array.Resize(ref data, Entries + 6 * count);
            Write(data, 5, request);
            Write(data, 9, membership);
            Write(data, 13, room);
            data[17] = result;
            data[18] = (byte)capacity;
            return data;
        }

        internal static void SetPeer(byte[] data, byte slot, uint value) => Write(data, 19 + (slot - 1) * 4, value);
        internal static uint Peer(byte[] data, int slot) => Read(data, 19 + (slot - 1) * 4);

        internal static void SetRoom(byte[] data, int index, uint id, byte world, int count)
        {
            int start = Entries + index * 6;
            Write(data, start, id);
            data[start + 4] = world;
            data[start + 5] = (byte)count;
        }

        internal static Room[] Rooms(byte[] data)
        {
            var rooms = new Room[(data.Length - Entries) / 6];
            for (int i = 0; i < rooms.Length; i++)
            {
                int start = Entries + i * 6;
                rooms[i] = new Room { Id = Read(data, start), World = data[start + 4], Count = data[start + 5] };
            }
            return rooms;
        }

        internal static bool IsRoomData(byte kind) => kind == Protocol.Pose || kind == Protocol.Name ||
            kind == Protocol.Status || kind == Protocol.Voice || kind == Protocol.Leave;

        // Keep the original header and payload inside the envelope. Only the server assigns a sender.
        internal static byte[] Wrap(byte[] message, uint membership, uint sender = 0)
        {
            var data = Protocol.Packet(Scoped, message[4]);
            Array.Resize(ref data, 13 + message.Length);
            Write(data, 5, membership);
            Write(data, 9, sender);
            message.CopyTo(data, 13);
            return data;
        }

        internal static byte[] Unwrap(byte[] data)
        {
            var message = new byte[data.Length - 13];
            Buffer.BlockCopy(data, 13, message, 0, message.Length);
            return message;
        }

        internal static bool Valid(byte[] data)
        {
            if (data[3] == Request)
                return data.Length == 18 && data[4] == 0 && data[13] <= Join;
            if (data[3] == Scoped)
                return data.Length >= 18 && data.Length <= 13 + Protocol.AudioHeader + Protocol.MaxAudio &&
                    Read(data, 5) != 0 && data[4] == data[17] && IsRoomData(data[16]);
            if (data.Length < Entries + 6 || data.Length > Entries + MaxRooms * 6 ||
                (data.Length - Entries) % 6 != 0 || data[4] == 0 || data[4] > data[18] ||
                data[18] > Protocol.Limit || data[17] > Stale || Read(data, 9) == 0 ||
                Peer(data, data[4]) != Read(data, 9) || Read(data, Entries) != Lobby) return false;
            uint prior = 0;
            bool found = false;
            int total = 0;
            for (int i = Entries; i < data.Length; i += 6)
            {
                uint id = Read(data, i);
                if (id <= prior || data[i + 4] >= Worlds.Length) return false;
                total += data[i + 5];
                if (id == Read(data, 13) && data[i + 5] > 0) found = true;
                prior = id;
            }
            return found && total <= data[18];
        }
    }
}
