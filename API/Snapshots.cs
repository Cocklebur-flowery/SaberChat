using System;

namespace SaberChat.API
{
    public readonly struct SessionSnapshot
    {
        private readonly string nickname;

        public Guid Id { get; }
        public byte Slot { get; }
        public string Nickname => nickname ?? string.Empty;
        public uint RoomId { get; }

        public SessionSnapshot(Guid id, byte slot, string nickname, uint roomId)
        {
            Id = id;
            Slot = slot;
            this.nickname = nickname ?? string.Empty;
            RoomId = roomId;
        }
    }

    public readonly struct RoomSnapshot
    {
        private readonly string worldName;

        public uint Id { get; }
        public uint WorldId { get; }
        public string WorldName => worldName ?? string.Empty;
        public int PlayerCount { get; }
        public bool IsLobby { get; }

        public RoomSnapshot(uint id, uint worldId, string worldName, int playerCount, bool isLobby)
        {
            Id = id;
            WorldId = worldId;
            this.worldName = worldName ?? string.Empty;
            PlayerCount = playerCount < 0 ? 0 : playerCount;
            IsLobby = isLobby;
        }
    }
}
