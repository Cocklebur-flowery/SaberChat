using System;
using System.Collections.Generic;

namespace SaberChat
{
    internal sealed class WorldDirectory
    {
        internal const int IdleMs = 30000;
        internal const int MaxRooms = RoomProtocol.MaxRooms;
        internal const uint Lobby = RoomProtocol.Lobby;
        private uint generation = System.BitConverter.ToUInt32(System.Guid.NewGuid().ToByteArray(), 0);

        internal sealed class Room
        {
            internal readonly uint Id;
            internal readonly byte World;
            internal readonly RoomSpace Space = new RoomSpace();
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

        internal static string WorldName(uint world) =>
            world < RoomProtocol.Worlds.Length ? RoomProtocol.Worlds[world] : string.Empty;

        internal bool CanCreate(uint world) =>
            world < RoomProtocol.Worlds.Length && rooms.Count < MaxRooms && nextId < uint.MaxValue;

        internal Room Find(uint id)
        {
            foreach (var room in rooms)
                if (room.Id == id) return room;
            return null;
        }

        internal bool Create(Session player, uint world, long now)
        {
            if (!CanCreate(world)) return false;
            var room = new Room(++nextId, (byte)world);
            rooms.Add(room);
            Move(player, room, now);
            return true;
        }

        internal bool Join(Session player, uint id, long now)
        {
            var room = Find(id);
            if (room == null) return false;
            Move(player, room, now);
            return true;
        }

        private void Move(Session player, Room target, long now)
        {
            if (player.Room == target) return;
            Leave(player, now);
            if (++generation == 0) generation++;
            player.Membership = generation;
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

        internal void Collect(long now, Action<Room> onDestroyed = null)
        {
            // The first entry is the permanent lobby.
            for (int i = rooms.Count - 1; i > 0; i--)
                if (rooms[i].Count == 0 && now - rooms[i].EmptySince >= IdleMs)
                {
                    var room = rooms[i];
                    room.Space.Clear();
                    rooms.RemoveAt(i);
                    onDestroyed?.Invoke(room);
                }
        }
    }
}
