using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using SaberChat.API;

namespace SaberChat
{
    internal sealed class PluginHost
    {
        private static readonly HashSet<string> BuiltInCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "help", "plugins", "enable", "disable", "unload", "sessions", "rooms", "stop"
        };

        private readonly SessionTable sessions;
        private readonly Func<Guid, string, bool> sendNotice;
        private readonly Action<WorldDirectory.Room, RoomSpace.DeltaRecord> onSpaceDelta;
        private readonly string pluginsDirectory;
        private readonly List<PluginEntry> plugins = new List<PluginEntry>();
        private readonly Dictionary<string, CommandEntry> commands =
            new Dictionary<string, CommandEntry>(StringComparer.OrdinalIgnoreCase);

        private readonly EventSlot<SessionJoinedEvent> sessionJoined = new EventSlot<SessionJoinedEvent>();
        private readonly EventSlot<SessionLeftEvent> sessionLeft = new EventSlot<SessionLeftEvent>();
        private readonly EventSlot<RoomCreateRequest> beforeCreateRoom = new EventSlot<RoomCreateRequest>();
        private readonly EventSlot<RoomCreatedEvent> roomCreated = new EventSlot<RoomCreatedEvent>();
        private readonly EventSlot<RoomCreateRejectedEvent> roomCreateRejected = new EventSlot<RoomCreateRejectedEvent>();
        private readonly EventSlot<RoomJoinRequest> beforeJoinRoom = new EventSlot<RoomJoinRequest>();
        private readonly EventSlot<RoomJoinedEvent> roomJoined = new EventSlot<RoomJoinedEvent>();
        private readonly EventSlot<RoomJoinRejectedEvent> roomJoinRejected = new EventSlot<RoomJoinRejectedEvent>();
        private readonly EventSlot<RoomDestroyedEvent> roomDestroyed = new EventSlot<RoomDestroyedEvent>();
        private readonly EventSlot<EntityInteractedEvent> entityInteracted = new EventSlot<EntityInteractedEvent>();

        internal PluginHost(SessionTable sessions, Func<Guid, string, bool> sendNotice, string pluginsDirectory = null,
            Action<WorldDirectory.Room, RoomSpace.DeltaRecord> onSpaceDelta = null)
        {
            this.sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            this.sendNotice = sendNotice ?? throw new ArgumentNullException(nameof(sendNotice));
            this.pluginsDirectory = pluginsDirectory ?? Path.Combine(AppContext.BaseDirectory, "plugins");
            this.onSpaceDelta = onSpaceDelta;
        }

        internal int MaxPlayers => sessions.Capacity;

        internal void LoadAll()
        {
            if (!Directory.Exists(pluginsDirectory)) return;
            string[] dirs;
            try { dirs = Directory.GetDirectories(pluginsDirectory); }
            catch (IOException e)
            {
                Console.Error.WriteLine($"Plugin scan error: {e.Message}");
                return;
            }
            catch (UnauthorizedAccessException e)
            {
                Console.Error.WriteLine($"Plugin scan error: {e.Message}");
                return;
            }

            Array.Sort(dirs, ComparePaths);
            foreach (string dir in dirs)
            {
                string folder = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(folder)) continue;
                string dllPath = Path.Combine(dir, folder + ".dll");
                if (!File.Exists(dllPath))
                {
                    Console.Error.WriteLine($"Plugin skipped: {folder} (missing {folder}.dll)");
                    continue;
                }
                LoadPlugin(folder, dllPath);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void LoadPlugin(string folder, string dllPath)
        {
            var entry = CreateEntry(folder, dllPath);
            if (entry == null) return;
            plugins.Add(entry);
            if (!EnableEntry(entry))
            {
                UnloadEntry(entry);
                return;
            }
            Console.WriteLine($"Plugin loaded: {entry.Info.Id} ({entry.Info.Name} v{entry.Info.Version})");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private PluginEntry CreateEntry(string folder, string dllPath)
        {
            PluginLoadContext loadContext = null;
            try
            {
                string fullPath = Path.GetFullPath(dllPath);
                var resolver = new AssemblyDependencyResolver(fullPath);
                loadContext = new PluginLoadContext(folder, resolver);
                var assembly = loadContext.LoadFromAssemblyPath(fullPath);
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException e)
                {
                    Console.Error.WriteLine($"Plugin rejected ({folder}): failed to inspect types ({e.Message})");
                    loadContext.Unload();
                    return null;
                }

                Type pluginType = null;
                foreach (var type in types)
                {
                    if (!type.IsPublic || type.IsAbstract || type.IsInterface) continue;
                    if (!typeof(IServerPlugin).IsAssignableFrom(type)) continue;
                    if (pluginType != null)
                    {
                        Console.Error.WriteLine($"Plugin rejected ({folder}): multiple IServerPlugin implementations");
                        loadContext.Unload();
                        return null;
                    }
                    pluginType = type;
                }

                if (pluginType == null)
                {
                    Console.Error.WriteLine($"Plugin rejected ({folder}): no public IServerPlugin type");
                    loadContext.Unload();
                    return null;
                }

                var plugin = (IServerPlugin)Activator.CreateInstance(pluginType);
                var info = plugin.Info;
                if (!IsValidId(info.Id))
                {
                    Console.Error.WriteLine($"Plugin rejected ({folder}): invalid plugin id");
                    loadContext.Unload();
                    return null;
                }
                if (info.ApiVersion != SaberChatApi.Version)
                {
                    Console.Error.WriteLine(
                        $"Plugin rejected ({info.Id}): API v{info.ApiVersion} != v{SaberChatApi.Version}");
                    loadContext.Unload();
                    return null;
                }
                if (FindPlugin(info.Id) != null)
                {
                    Console.Error.WriteLine($"Plugin rejected ({folder}): duplicate id '{info.Id}'");
                    loadContext.Unload();
                    return null;
                }

                return new PluginEntry(info, plugin, loadContext);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Plugin load failed ({folder}): {e.GetType().Name}: {e.Message}");
                loadContext?.Unload();
                return null;
            }
        }

        internal bool Enable(string id, out string message)
        {
            var entry = FindPlugin(id);
            if (entry == null)
            {
                message = $"Plugin '{id}' not found.";
                return false;
            }
            if (entry.Enabled)
            {
                message = $"Plugin '{entry.Info.Id}' is already enabled.";
                return false;
            }
            if (!EnableEntry(entry))
            {
                message = $"Plugin '{entry.Info.Id}' failed to enable.";
                return false;
            }
            message = $"Plugin '{entry.Info.Id}' enabled.";
            return true;
        }

        internal bool Disable(string id, out string message)
        {
            var entry = FindPlugin(id);
            if (entry == null)
            {
                message = $"Plugin '{id}' not found.";
                return false;
            }
            if (!entry.Enabled)
            {
                message = $"Plugin '{entry.Info.Id}' is already disabled.";
                return false;
            }
            DisableEntry(entry);
            message = $"Plugin '{entry.Info.Id}' disabled.";
            return true;
        }

        internal bool Unload(string id, out string message)
        {
            var entry = FindPlugin(id);
            if (entry == null)
            {
                message = $"Plugin '{id}' not found.";
                return false;
            }
            string pluginId = entry.Info.Id;
            UnloadEntry(entry);
            message = $"Plugin '{pluginId}' unloaded.";
            return true;
        }

        internal void Shutdown()
        {
            for (int i = plugins.Count - 1; i >= 0; i--)
                UnloadEntry(plugins[i]);
        }

        private bool EnableEntry(PluginEntry entry)
        {
            var context = new PluginContext(this, entry);
            entry.Context = context;
            try
            {
                entry.Plugin.OnEnable(context);
                entry.Enabled = true;
                return true;
            }
            catch (Exception e)
            {
                LogPluginError(entry.Info.Id, "OnEnable", e);
                entry.Enabled = false;
                context.Dispose();
                entry.Context = null;
                RemoveAllRegistrations(entry);
                return false;
            }
        }

        private void DisableEntry(PluginEntry entry)
        {
            entry.Enabled = false;
            var context = entry.Context;
            context?.BeginDisable();
            try
            {
                entry.Plugin?.OnDisable();
            }
            catch (Exception e)
            {
                LogPluginError(entry.Info.Id, "OnDisable", e);
            }
            finally
            {
                context?.Dispose();
                entry.Context = null;
                RemoveAllRegistrations(entry);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void UnloadEntry(PluginEntry entry)
        {
            if (entry.Enabled) DisableEntry(entry);
            else
            {
                entry.Context?.Dispose();
                entry.Context = null;
                RemoveAllRegistrations(entry);
            }
            plugins.Remove(entry);
            entry.Plugin = null;
            var loadContext = entry.LoadContext;
            entry.LoadContext = null;
            loadContext?.Unload();
        }

        private void RemoveAllRegistrations(PluginEntry entry)
        {
            sessionJoined.RemoveAll(entry);
            sessionLeft.RemoveAll(entry);
            beforeCreateRoom.RemoveAll(entry);
            roomCreated.RemoveAll(entry);
            roomCreateRejected.RemoveAll(entry);
            beforeJoinRoom.RemoveAll(entry);
            roomJoined.RemoveAll(entry);
            roomJoinRejected.RemoveAll(entry);
            roomDestroyed.RemoveAll(entry);
            entityInteracted.RemoveAll(entry);

            var owned = new List<string>();
            foreach (var pair in commands)
                if (pair.Value.Owner == entry) owned.Add(pair.Key);
            foreach (string key in owned) commands.Remove(key);

            RemovePluginEntities(entry.Info.Id);
        }

        private void RemovePluginEntities(string ownerPluginId)
        {
            var deltas = new List<RoomSpace.DeltaRecord>();
            var rooms = sessions.Directory.Rooms;
            for (int i = 0; i < rooms.Count; i++)
            {
                deltas.Clear();
                var room = rooms[i];
                room.Space.RemoveByOwner(ownerPluginId, deltas);
                for (int j = 0; j < deltas.Count; j++)
                    onSpaceDelta?.Invoke(room, deltas[j]);
            }
        }

        internal IReadOnlyList<(PluginInfo Info, bool Enabled)> ListPlugins()
        {
            var list = new List<(PluginInfo, bool)>(plugins.Count);
            foreach (var entry in plugins)
                list.Add((entry.Info, entry.Enabled));
            return list;
        }

        internal IReadOnlyList<(string Name, string Description, string PluginId)> ListCommands()
        {
            var list = new List<(string Name, string Description, string PluginId)>(commands.Count);
            foreach (var entry in commands.Values)
                if (entry.Owner.Enabled) list.Add((entry.Name, entry.Description, entry.Owner.Info.Id));
            list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            return list;
        }

        internal bool TryExecuteCommand(string name, IReadOnlyList<string> args, string rawArgs, Action<string> writeLine)
        {
            if (!commands.TryGetValue(name, out var entry) || !entry.Owner.Enabled) return false;
            try
            {
                entry.Handler(new CommandContext(entry.Name, args, rawArgs, writeLine));
            }
            catch (Exception e)
            {
                LogPluginError(entry.Owner.Info.Id, $"command '{entry.Name}'", e);
                writeLine($"Command '{entry.Name}' failed ({e.GetType().Name}).");
            }
            return true;
        }

        internal void OnSessionJoined(Session session) =>
            sessionJoined.Dispatch(new SessionJoinedEvent(Snapshot(session)), "SessionJoined");

        internal void OnSessionLeft(SessionSnapshot snapshot, bool timedOut) =>
            sessionLeft.Dispatch(new SessionLeftEvent(snapshot, timedOut), "SessionLeft");

        internal RoomCreateRequest OnBeforeCreateRoom(Session session, uint worldId, string worldName)
        {
            var request = new RoomCreateRequest(Snapshot(session), worldId, worldName);
            beforeCreateRoom.DispatchCancellable(request, "BeforeCreateRoom",
                r => r.IsCancelled, (r, reason) => r.Cancel(reason));
            return request;
        }

        internal void OnRoomCreated(Session session, WorldDirectory.Room room, uint previousRoomId) =>
            roomCreated.Dispatch(new RoomCreatedEvent(Snapshot(session), Snapshot(room), previousRoomId), "RoomCreated");

        internal void OnRoomCreateRejected(Session session, uint worldId, string worldName,
            string reason, bool cancelledByPlugin) =>
            roomCreateRejected.Dispatch(
                new RoomCreateRejectedEvent(Snapshot(session), worldId, worldName, reason, cancelledByPlugin),
                "RoomCreateRejected");

        internal RoomJoinRequest OnBeforeJoinRoom(Session session, WorldDirectory.Room targetRoom)
        {
            var request = new RoomJoinRequest(Snapshot(session), Snapshot(targetRoom));
            beforeJoinRoom.DispatchCancellable(request, "BeforeJoinRoom",
                r => r.IsCancelled, (r, reason) => r.Cancel(reason));
            return request;
        }

        internal void OnRoomJoined(Session session, WorldDirectory.Room room, uint previousRoomId) =>
            roomJoined.Dispatch(new RoomJoinedEvent(Snapshot(session), Snapshot(room), previousRoomId), "RoomJoined");

        internal void OnRoomJoinRejected(Session session, uint targetRoomId, WorldDirectory.Room targetRoom,
            string reason, bool cancelledByPlugin)
        {
            RoomSnapshot? target = targetRoom != null ? Snapshot(targetRoom) : (RoomSnapshot?)null;
            roomJoinRejected.Dispatch(
                new RoomJoinRejectedEvent(Snapshot(session), targetRoomId, target, reason, cancelledByPlugin),
                "RoomJoinRejected");
        }

        internal void OnRoomDestroyed(WorldDirectory.Room room) =>
            roomDestroyed.Dispatch(new RoomDestroyedEvent(Snapshot(room)), "RoomDestroyed");

        internal void OnEntityInteracted(Session session, WorldDirectory.Room room,
            string ownerPluginId, SpaceProtocol.EntityData entity) =>
            entityInteracted.DispatchToOwner(ownerPluginId,
                new EntityInteractedEvent(Snapshot(session), Snapshot(room), Snapshot(room.Id, ownerPluginId, entity)),
                "EntityInteracted");

        internal static SessionSnapshot Snapshot(Session session) =>
            new SessionSnapshot(session.Id, session.Slot, session.Nickname, session.Room?.Id ?? 0);

        internal static RoomSnapshot Snapshot(WorldDirectory.Room room) =>
            new RoomSnapshot(room.Id, room.World, WorldDirectory.WorldName(room.World),
                room.Count, room.Id == WorldDirectory.Lobby);

        internal static EntitySnapshot Snapshot(uint roomId, string ownerPluginId, SpaceProtocol.EntityData data) =>
            new EntitySnapshot(
                data.Id,
                roomId,
                ownerPluginId,
                (EntityShape)data.Shape,
                new EntityTransform(
                    new Vec3(data.PosX, data.PosY, data.PosZ),
                    new Quat(data.RotX, data.RotY, data.RotZ, data.RotW),
                    new Vec3(data.ScaleX, data.ScaleY, data.ScaleZ)),
                new ColorRgb(data.R, data.G, data.B),
                data.Label,
                data.Interactable);

        private static SpaceProtocol.EntityData ToEntityData(EntitySpec spec) =>
            new SpaceProtocol.EntityData
            {
                Shape = (byte)spec.Shape,
                Interactable = spec.Interactable,
                R = spec.Color.R,
                G = spec.Color.G,
                B = spec.Color.B,
                PosX = spec.Transform.Position.X,
                PosY = spec.Transform.Position.Y,
                PosZ = spec.Transform.Position.Z,
                RotX = spec.Transform.Rotation.X,
                RotY = spec.Transform.Rotation.Y,
                RotZ = spec.Transform.Rotation.Z,
                RotW = spec.Transform.Rotation.W,
                ScaleX = spec.Transform.Scale.X,
                ScaleY = spec.Transform.Scale.Y,
                ScaleZ = spec.Transform.Scale.Z,
                Label = spec.Label
            };

        private IReadOnlyList<SessionSnapshot> GetSessions()
        {
            var list = new List<SessionSnapshot>();
            for (int i = 1; i <= sessions.Capacity; i++)
                if (sessions[i] != null) list.Add(Snapshot(sessions[i]));
            return list;
        }

        private bool TryGetSession(Guid sessionId, out SessionSnapshot snapshot)
        {
            var session = sessions.Find(sessionId);
            if (session == null)
            {
                snapshot = default;
                return false;
            }
            snapshot = Snapshot(session);
            return true;
        }

        private IReadOnlyList<RoomSnapshot> GetRooms()
        {
            var rooms = sessions.Directory.Rooms;
            var list = new List<RoomSnapshot>(rooms.Count);
            for (int i = 0; i < rooms.Count; i++)
                list.Add(Snapshot(rooms[i]));
            return list;
        }

        private bool TryGetRoom(uint roomId, out RoomSnapshot snapshot)
        {
            var room = sessions.Directory.Find(roomId);
            if (room == null)
            {
                snapshot = default;
                return false;
            }
            snapshot = Snapshot(room);
            return true;
        }

        private IReadOnlyList<SessionSnapshot> GetRoomMembers(uint roomId)
        {
            if (sessions.Directory.Find(roomId) == null) return Array.Empty<SessionSnapshot>();
            var list = new List<SessionSnapshot>();
            for (int i = 1; i <= sessions.Capacity; i++)
            {
                var peer = sessions[i];
                if (peer != null && peer.Room?.Id == roomId) list.Add(Snapshot(peer));
            }
            return list;
        }

        private IReadOnlyList<EntitySnapshot> GetRoomEntities(uint roomId)
        {
            var room = sessions.Directory.Find(roomId);
            if (room == null) return Array.Empty<EntitySnapshot>();
            var entries = room.Space.CopyEntries();
            var list = new List<EntitySnapshot>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
                list.Add(Snapshot(roomId, entries[i].OwnerPluginId, entries[i].Data));
            return list;
        }

        private bool TryGetEntity(uint roomId, uint entityId, out EntitySnapshot snapshot)
        {
            var room = sessions.Directory.Find(roomId);
            if (room == null || !room.Space.TryGet(entityId, out var data, out string ownerPluginId))
            {
                snapshot = default;
                return false;
            }
            snapshot = Snapshot(roomId, ownerPluginId, data);
            return true;
        }

        private bool SpawnEntity(PluginEntry owner, uint roomId, EntitySpec spec, out EntitySnapshot snapshot)
        {
            snapshot = default;
            var room = sessions.Directory.Find(roomId);
            if (room == null || !room.Space.TrySpawn(owner.Info.Id, ToEntityData(spec), out var created, out var delta))
                return false;
            onSpaceDelta?.Invoke(room, delta);
            snapshot = Snapshot(roomId, owner.Info.Id, created);
            return true;
        }

        private bool UpdateEntity(PluginEntry owner, uint roomId, uint entityId, EntitySpec spec, out EntitySnapshot snapshot)
        {
            snapshot = default;
            var room = sessions.Directory.Find(roomId);
            if (room == null || !room.Space.TryUpdate(owner.Info.Id, entityId, ToEntityData(spec), out var updated, out var delta))
                return false;
            onSpaceDelta?.Invoke(room, delta);
            snapshot = Snapshot(roomId, owner.Info.Id, updated);
            return true;
        }

        private bool RemoveEntity(PluginEntry owner, uint roomId, uint entityId)
        {
            var room = sessions.Directory.Find(roomId);
            if (room == null || !room.Space.TryRemove(owner.Info.Id, entityId, out var delta))
                return false;
            onSpaceDelta?.Invoke(room, delta);
            return true;
        }

        private bool RegisterCommand(PluginEntry owner, string name, string description, Action<CommandContext> handler)
        {
            if (handler == null || !IsValidCommandName(name)) return false;
            string normalized = name.Trim();
            if (BuiltInCommands.Contains(normalized) || commands.ContainsKey(normalized))
            {
                Console.Error.WriteLine($"Plugin [{owner.Info.Id}] command conflict: '{normalized}'");
                return false;
            }
            commands[normalized] = new CommandEntry(owner, normalized, (description ?? string.Empty).Trim(), handler);
            return true;
        }

        private bool UnregisterCommand(PluginEntry owner, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string normalized = name.Trim();
            if (!commands.TryGetValue(normalized, out var entry) || entry.Owner != owner) return false;
            return commands.Remove(normalized);
        }

        private PluginEntry FindPlugin(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            string target = id.Trim();
            foreach (var entry in plugins)
                if (string.Equals(entry.Info.Id, target, StringComparison.OrdinalIgnoreCase)) return entry;
            return null;
        }

        private static bool IsValidId(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            foreach (char c in value)
                if (char.IsWhiteSpace(c) || char.IsControl(c)) return false;
            return true;
        }

        private static bool IsValidCommandName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string trimmed = value.Trim();
            if (trimmed.Length > 32) return false;
            foreach (char c in trimmed)
                if (char.IsWhiteSpace(c) || char.IsControl(c)) return false;
            return true;
        }

        private static int ComparePaths(string a, string b)
        {
            int cmp = StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(a), Path.GetFileName(b));
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a, b);
        }

        private static void LogPluginError(string pluginId, string action, Exception e) =>
            Console.Error.WriteLine($"Plugin [{pluginId}] {action} error: {e.GetType().Name}: {e.Message}");

        private sealed class PluginEntry
        {
            internal readonly PluginInfo Info;
            internal IServerPlugin Plugin;
            internal PluginLoadContext LoadContext;
            internal PluginContext Context;
            internal bool Enabled;

            internal PluginEntry(PluginInfo info, IServerPlugin plugin, PluginLoadContext loadContext)
            {
                Info = info;
                Plugin = plugin;
                LoadContext = loadContext;
            }
        }

        private sealed class CommandEntry
        {
            internal readonly PluginEntry Owner;
            internal readonly string Name;
            internal readonly string Description;
            internal readonly Action<CommandContext> Handler;

            internal CommandEntry(PluginEntry owner, string name, string description, Action<CommandContext> handler)
            {
                Owner = owner;
                Name = name;
                Description = description;
                Handler = handler;
            }
        }

        private sealed class PluginLoadContext : AssemblyLoadContext
        {
            private static readonly string ApiAssemblyName = typeof(IServerPlugin).Assembly.GetName().Name;
            private readonly AssemblyDependencyResolver resolver;

            internal PluginLoadContext(string name, AssemblyDependencyResolver resolver)
                : base($"SaberChat.Plugin.{name}", isCollectible: true)
            {
                this.resolver = resolver;
            }

            protected override Assembly Load(AssemblyName assemblyName)
            {
                if (string.Equals(assemblyName.Name, ApiAssemblyName, StringComparison.OrdinalIgnoreCase))
                    return null;
                string path = resolver.ResolveAssemblyToPath(assemblyName);
                return path != null ? LoadFromAssemblyPath(path) : null;
            }

            protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
            {
                string path = resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
                return path != null ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
            }
        }

        private sealed class EventSlot<T>
        {
            private readonly List<(PluginEntry Owner, Action<T> Handler)> handlers =
                new List<(PluginEntry Owner, Action<T> Handler)>();

            internal void Add(PluginEntry owner, Action<T> handler)
            {
                if (handler != null) handlers.Add((owner, handler));
            }

            internal void Remove(PluginEntry owner, Action<T> handler)
            {
                if (handler == null) return;
                for (int i = handlers.Count - 1; i >= 0; i--)
                {
                    if (handlers[i].Owner == owner && handlers[i].Handler == handler)
                    {
                        handlers.RemoveAt(i);
                        return;
                    }
                }
            }

            internal void RemoveAll(PluginEntry owner)
            {
                for (int i = handlers.Count - 1; i >= 0; i--)
                    if (handlers[i].Owner == owner) handlers.RemoveAt(i);
            }

            internal void Dispatch(T evt, string eventName)
            {
                if (handlers.Count == 0) return;
                var snapshot = handlers.ToArray();
                for (int i = 0; i < snapshot.Length; i++)
                {
                    var item = snapshot[i];
                    if (!item.Owner.Enabled) continue;
                    try { item.Handler(evt); }
                    catch (Exception e) { LogPluginError(item.Owner.Info.Id, eventName, e); }
                }
            }

            internal void DispatchToOwner(string ownerPluginId, T evt, string eventName)
            {
                if (handlers.Count == 0 || string.IsNullOrWhiteSpace(ownerPluginId)) return;
                var snapshot = handlers.ToArray();
                for (int i = 0; i < snapshot.Length; i++)
                {
                    var item = snapshot[i];
                    if (!item.Owner.Enabled ||
                        !string.Equals(item.Owner.Info.Id, ownerPluginId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    try { item.Handler(evt); }
                    catch (Exception e) { LogPluginError(item.Owner.Info.Id, eventName, e); }
                }
            }

            internal void DispatchCancellable(T request, string eventName,
                Func<T, bool> isCancelled, Action<T, string> cancel)
            {
                if (handlers.Count == 0) return;
                var snapshot = handlers.ToArray();
                for (int i = 0; i < snapshot.Length; i++)
                {
                    if (isCancelled(request)) break;
                    var item = snapshot[i];
                    if (!item.Owner.Enabled) continue;
                    try { item.Handler(request); }
                    catch (Exception e)
                    {
                        LogPluginError(item.Owner.Info.Id, eventName, e);
                        cancel(request, "Request denied by plugin error.");
                        break;
                    }
                }
            }
        }

        private sealed class PluginContext : IPluginContext, IPluginEvents, IPluginLogger
        {
            private const int Disposed = 0, Active = 1, Disabling = 2;
            private volatile int state = Active;
            private PluginHost host;
            private PluginEntry owner;
            private readonly string pluginId;

            internal PluginContext(PluginHost host, PluginEntry owner)
            {
                this.host = host;
                this.owner = owner;
                pluginId = owner.Info.Id;
            }

            internal void BeginDisable() => state = Disabling;

            internal void Dispose()
            {
                state = Disposed;
                host = null;
                owner = null;
            }

            public IPluginEvents Events => this;
            public IPluginLogger Log => this;
            public int MaxPlayers
            {
                get
                {
                    var h = host;
                    return state == Active && h != null ? h.MaxPlayers : 0;
                }
            }

            public IReadOnlyList<SessionSnapshot> GetSessions()
            {
                var h = host;
                return state == Active && h != null ? h.GetSessions() : Array.Empty<SessionSnapshot>();
            }

            public bool TryGetSession(Guid sessionId, out SessionSnapshot session)
            {
                var h = host;
                if (state != Active || h == null)
                {
                    session = default;
                    return false;
                }
                return h.TryGetSession(sessionId, out session);
            }

            public IReadOnlyList<RoomSnapshot> GetRooms()
            {
                var h = host;
                return state == Active && h != null ? h.GetRooms() : Array.Empty<RoomSnapshot>();
            }

            public bool TryGetRoom(uint roomId, out RoomSnapshot room)
            {
                var h = host;
                if (state != Active || h == null)
                {
                    room = default;
                    return false;
                }
                return h.TryGetRoom(roomId, out room);
            }

            public IReadOnlyList<SessionSnapshot> GetRoomMembers(uint roomId)
            {
                var h = host;
                return state == Active && h != null ? h.GetRoomMembers(roomId) : Array.Empty<SessionSnapshot>();
            }

            public IReadOnlyList<EntitySnapshot> GetRoomEntities(uint roomId)
            {
                var h = host;
                return state == Active && h != null ? h.GetRoomEntities(roomId) : Array.Empty<EntitySnapshot>();
            }

            public bool TryGetEntity(uint roomId, uint entityId, out EntitySnapshot entity)
            {
                var h = host;
                if (state != Active || h == null)
                {
                    entity = default;
                    return false;
                }
                return h.TryGetEntity(roomId, entityId, out entity);
            }

            public bool SpawnEntity(uint roomId, EntitySpec spec, out EntitySnapshot entity)
            {
                var h = host;
                var o = owner;
                if (state != Active || h == null || o == null)
                {
                    entity = default;
                    return false;
                }
                return h.SpawnEntity(o, roomId, spec, out entity);
            }

            public bool UpdateEntity(uint roomId, uint entityId, EntitySpec spec, out EntitySnapshot entity)
            {
                var h = host;
                var o = owner;
                if (state != Active || h == null || o == null)
                {
                    entity = default;
                    return false;
                }
                return h.UpdateEntity(o, roomId, entityId, spec, out entity);
            }

            public bool RemoveEntity(uint roomId, uint entityId)
            {
                var h = host;
                var o = owner;
                int s = state;
                return (s == Active || s == Disabling) && h != null && o != null && h.RemoveEntity(o, roomId, entityId);
            }

            public bool SendNotice(Guid sessionId, string message)
            {
                var h = host;
                return state == Active && h != null && h.sendNotice(sessionId, message);
            }

            public bool RegisterCommand(string name, string description, Action<CommandContext> handler)
            {
                var h = host;
                var o = owner;
                return state == Active && h != null && o != null && h.RegisterCommand(o, name, description, handler);
            }

            public bool UnregisterCommand(string name)
            {
                var h = host;
                var o = owner;
                int s = state;
                return (s == Active || s == Disabling) && h != null && o != null && h.UnregisterCommand(o, name);
            }

            public void Info(string message)
            {
                if (state != Disposed) Console.WriteLine($"[Plugin:{pluginId}] {message}");
            }

            public void Warn(string message)
            {
                if (state != Disposed) Console.Error.WriteLine($"[Plugin:{pluginId}] WARN: {message}");
            }

            public void Error(string message)
            {
                if (state != Disposed) Console.Error.WriteLine($"[Plugin:{pluginId}] ERROR: {message}");
            }

            public event Action<SessionJoinedEvent> SessionJoined
            {
                add { var h = host; var o = owner; if (state == Active && h != null && o != null) h.sessionJoined.Add(o, value); }
                remove { var h = host; var o = owner; int s = state; if ((s == Active || s == Disabling) && h != null && o != null) h.sessionJoined.Remove(o, value); }
            }

            public event Action<SessionLeftEvent> SessionLeft
            {
                add { var h = host; var o = owner; if (state == Active && h != null && o != null) h.sessionLeft.Add(o, value); }
                remove { var h = host; var o = owner; int s = state; if ((s == Active || s == Disabling) && h != null && o != null) h.sessionLeft.Remove(o, value); }
            }

            public event Action<RoomCreateRequest> BeforeCreateRoom
            {
                add { var h = host; var o = owner; if (state == Active && h != null && o != null) h.beforeCreateRoom.Add(o, value); }
                remove { var h = host; var o = owner; int s = state; if ((s == Active || s == Disabling) && h != null && o != null) h.beforeCreateRoom.Remove(o, value); }
            }

            public event Action<RoomCreatedEvent> RoomCreated
            {
                add { var h = host; var o = owner; if (state == Active && h != null && o != null) h.roomCreated.Add(o, value); }
                remove { var h = host; var o = owner; int s = state; if ((s == Active || s == Disabling) && h != null && o != null) h.roomCreated.Remove(o, value); }
            }

            public event Action<RoomCreateRejectedEvent> RoomCreateRejected
            {
                add { var h = host; var o = owner; if (state == Active && h != null && o != null) h.roomCreateRejected.Add(o, value); }
                remove { var h = host; var o = owner; int s = state; if ((s == Active || s == Disabling) && h != null && o != null) h.roomCreateRejected.Remove(o, value); }
            }

            public event Action<RoomJoinRequest> BeforeJoinRoom
            {
                add { var h = host; var o = owner; if (state == Active && h != null && o != null) h.beforeJoinRoom.Add(o, value); }
                remove { var h = host; var o = owner; int s = state; if ((s == Active || s == Disabling) && h != null && o != null) h.beforeJoinRoom.Remove(o, value); }
            }

            public event Action<RoomJoinedEvent> RoomJoined
            {
                add { var h = host; var o = owner; if (state == Active && h != null && o != null) h.roomJoined.Add(o, value); }
                remove { var h = host; var o = owner; int s = state; if ((s == Active || s == Disabling) && h != null && o != null) h.roomJoined.Remove(o, value); }
            }

            public event Action<RoomJoinRejectedEvent> RoomJoinRejected
            {
                add { var h = host; var o = owner; if (state == Active && h != null && o != null) h.roomJoinRejected.Add(o, value); }
                remove { var h = host; var o = owner; int s = state; if ((s == Active || s == Disabling) && h != null && o != null) h.roomJoinRejected.Remove(o, value); }
            }

            public event Action<RoomDestroyedEvent> RoomDestroyed
            {
                add { var h = host; var o = owner; if (state == Active && h != null && o != null) h.roomDestroyed.Add(o, value); }
                remove { var h = host; var o = owner; int s = state; if ((s == Active || s == Disabling) && h != null && o != null) h.roomDestroyed.Remove(o, value); }
            }

            public event Action<EntityInteractedEvent> EntityInteracted
            {
                add { var h = host; var o = owner; if (state == Active && h != null && o != null) h.entityInteracted.Add(o, value); }
                remove { var h = host; var o = owner; int s = state; if ((s == Active || s == Disabling) && h != null && o != null) h.entityInteracted.Remove(o, value); }
            }
        }
    }
}
