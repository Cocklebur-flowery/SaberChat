using System;
using System.Collections.Generic;

namespace SaberChat.API
{
    public static class SaberChatApi
    {
        public const int Version = 2;
    }

    public readonly struct PluginInfo
    {
        private readonly string id;
        private readonly string name;
        private readonly string version;

        public string Id => id ?? string.Empty;
        public string Name => name ?? string.Empty;
        public string Version => version ?? string.Empty;
        public int ApiVersion { get; }

        public PluginInfo(string id, string name, string version, int apiVersion = SaberChatApi.Version)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("Plugin id is required.", nameof(id));
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Plugin name is required.", nameof(name));
            if (string.IsNullOrWhiteSpace(version))
                throw new ArgumentException("Plugin version is required.", nameof(version));
            if (apiVersion < 1)
                throw new ArgumentOutOfRangeException(nameof(apiVersion));

            this.id = id.Trim();
            this.name = name.Trim();
            this.version = version.Trim();
            ApiVersion = apiVersion;
        }
    }

    public interface IServerPlugin
    {
        PluginInfo Info { get; }
        void OnEnable(IPluginContext context);
        void OnDisable();
    }

    public interface IPluginLogger
    {
        void Info(string message);
        void Warn(string message);
        void Error(string message);
    }

    public sealed class CommandContext
    {
        private readonly Action<string> writeLine;

        public string Command { get; }
        public IReadOnlyList<string> Arguments { get; }
        public string RawArguments { get; }

        public CommandContext(string command, IReadOnlyList<string> arguments, string rawArguments,
            Action<string> writeLine)
        {
            if (string.IsNullOrWhiteSpace(command))
                throw new ArgumentException("Command name is required.", nameof(command));
            this.writeLine = writeLine ?? throw new ArgumentNullException(nameof(writeLine));
            Command = command.Trim();
            Arguments = arguments ?? Array.Empty<string>();
            RawArguments = rawArguments ?? string.Empty;
        }

        public void WriteLine(string message) => writeLine(message ?? string.Empty);
    }

    public interface IPluginContext
    {
        IPluginEvents Events { get; }
        IPluginLogger Log { get; }
        int MaxPlayers { get; }

        IReadOnlyList<SessionSnapshot> GetSessions();
        bool TryGetSession(Guid sessionId, out SessionSnapshot session);
        IReadOnlyList<RoomSnapshot> GetRooms();
        bool TryGetRoom(uint roomId, out RoomSnapshot room);
        IReadOnlyList<SessionSnapshot> GetRoomMembers(uint roomId);
        IReadOnlyList<EntitySnapshot> GetRoomEntities(uint roomId);
        bool TryGetEntity(uint roomId, uint entityId, out EntitySnapshot entity);
        bool SpawnEntity(uint roomId, EntitySpec spec, out EntitySnapshot entity);
        bool UpdateEntity(uint roomId, uint entityId, EntitySpec spec, out EntitySnapshot entity);
        bool RemoveEntity(uint roomId, uint entityId);

        bool SendNotice(Guid sessionId, string message);
        bool RegisterCommand(string name, string description, Action<CommandContext> handler);
        bool UnregisterCommand(string name);
    }
}
