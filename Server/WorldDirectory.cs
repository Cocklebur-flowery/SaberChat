using System.Collections.Generic;

namespace SaberChat
{
    internal sealed class WorldDirectory
    {
        internal const int IdleMs = 30000;
        internal const int MaxRooms = 16;
        internal const uint Lobby = 1;
        internal static readonly string[] Worlds = { "Lobby", "Lounge", "Practice" };

        internal sealed class Room
        {
            internal readonly uint Id;
            internal readonly byte World;
            internal int Count;
            internal long EmptySince;

            internal Room(uint id, byte world)
            {
                Id = id;
                World = world;
            }
        }

        private readonly List<Room> rooms = new List<Room> { new Room(Lobby, 0) };
        private uint nextId = Lobby;
        internal IReadOnlyList<Room> Rooms => rooms;

        internal void Enter(Session player) => Move(player, rooms[0], 0);

        internal bool Create(Session player, uint world, long now)
        {
            if (world >= Worlds.Length || rooms.Count >= MaxRooms || nextId == uint.MaxValue)
                return false;
            var room = new Room(++nextId, (byte)world);
            rooms.Add(room);
            Move(player, room, now);
            return true;
        }

        internal bool Join(Session player, uint id, long now)
        {
            foreach (var room in rooms)
            {
                if (room.Id != id) continue;
                Move(player, room, now);
                return true;
            }
            return false;
        }

        private static void Move(Session player, Room target, long now)
        {
            if (player.Room == target) return;
            Leave(player, now);
            player.Room = target;
            target.Count++;
        }

        internal static void Leave(Session player, long now)
        {
            var old = player.Room;
            if (old == null) return;
            player.Room = null;
            if (--old.Count == 0) old.EmptySince = now;
        }

        internal void Collect(long now)
        {
            // The first entry is the permanent lobby.
            for (int i = rooms.Count - 1; i > 0; i--)
                if (rooms[i].Count == 0 && now - rooms[i].EmptySince >= IdleMs)
                    rooms.RemoveAt(i);
        }
    }
}
