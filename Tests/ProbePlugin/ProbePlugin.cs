using System;
using System.IO;
using SaberChat.API;

namespace SaberChat.Tests.Probe
{
    public sealed class ProbePlugin : IServerPlugin
    {
        private readonly string mode;
        private readonly PluginInfo info;
        private IPluginContext activeContext;
        private IPluginContext lastDisposedContext;
        private Guid lastJoinedSessionId;
        private int enableCount;
        private int disableCount;
        private int joinCount;
        private int beforeCreateCount;
        private uint spawnedEntityId;

        public ProbePlugin()
        {
            string location = typeof(ProbePlugin).Assembly.Location;
            string folder = Path.GetFileName(Path.GetDirectoryName(location) ?? string.Empty);
            mode = ParseMode(folder);
            info = BuildInfo(mode);
        }

        public PluginInfo Info => info;

        public void OnEnable(IPluginContext context)
        {
            activeContext = context;
            enableCount++;

            switch (mode)
            {
                case "healthy":
                    context.Events.SessionJoined += OnHealthySessionJoined;
                    context.Events.BeforeCreateRoom += OnHealthyBeforeCreateRoom;
                    if (!context.SpawnEntity(1, MakeSpec($"Probe-{enableCount}"), out var entity))
                        throw new InvalidOperationException("Healthy OnEnable failed to spawn Lobby entity.");
                    spawnedEntityId = entity.Id;
                    RequireRegister(context, "probe-status", "Print healthy probe counters", OnProbeStatus);
                    RequireRegister(context, "probe-stale", "Verify stale context rejects writes", OnProbeStale);
                    RequireRegister(context, "probe-claim", "Claim and release a command name", OnProbeClaim);
                    context.Log.Info($"PROBE_ENABLED mode={mode} enables={enableCount} entity={spawnedEntityId}");
                    break;

                case "duphealthy":
                    context.RegisterCommand("dup-cmd", "Duplicate plugin command", cmd => cmd.WriteLine("DUP_ACTIVE"));
                    context.Log.Info("DUP_SHOULD_NOT_ENABLE");
                    break;

                case "failenable":
                    bool regCmd = context.RegisterCommand("fail-cmd", "Should be rolled back", cmd => cmd.WriteLine("FAIL_CMD_ACTIVE"));
                    context.Events.SessionJoined += _ => Console.WriteLine("FAIL_JOIN_SHOULD_NOT_FIRE");
                    context.Events.BeforeCreateRoom += req => req.Cancel("FailEnable should have been rolled back.");
                    bool spawned = context.SpawnEntity(1, MakeSpec("FailEntity"), out var failEntity);
                    Console.WriteLine($"FAILENABLE_PRETHROW cmd={regCmd} spawned={spawned} entity={failEntity.Id}");
                    if (!regCmd || !spawned)
                        throw new InvalidOperationException("FailEnable precondition failed before simulated error.");
                    throw new InvalidOperationException("Simulated OnEnable failure.");

                case "throwcallback":
                    context.Events.SessionJoined += _ =>
                        throw new InvalidOperationException("Simulated SessionJoined callback error.");
                    RequireRegister(context, "throwcb-ping", "Verify ThrowCallback remains loaded",
                        cmd => cmd.WriteLine("THROWCB_PING_OK"));
                    context.Log.Info("PROBE_ENABLED mode=throwcallback");
                    break;

                case "throwgate":
                    context.Events.BeforeCreateRoom += OnThrowBeforeCreateRoom;
                    context.Events.BeforeJoinRoom += OnThrowBeforeJoinRoom;
                    RequireRegister(context, "throwgate-ping", "Verify ThrowGate remains loaded",
                        cmd => cmd.WriteLine("THROWGATE_PING_OK"));
                    context.Log.Info("PROBE_ENABLED mode=throwgate");
                    break;
            }
        }

        public void OnDisable()
        {
            disableCount++;
            var ctx = activeContext;
            if (mode == "healthy" && ctx != null)
            {
                // Intentionally leave commands, subscriptions, and entities for PluginHost to clean up.
                bool spawnDuringDisable = ctx.SpawnEntity(1, MakeSpec("DuringDisable"), out _);
                bool cmdDuringDisable = ctx.RegisterCommand("disable-cmd", "Should fail", _ => { });
                bool noticeDuringDisable = lastJoinedSessionId != Guid.Empty &&
                    ctx.SendNotice(lastJoinedSessionId, "disable notice");
                Console.WriteLine(
                    $"PROBE_DISABLE_WRITES spawn={spawnDuringDisable} cmd={cmdDuringDisable} notice={noticeDuringDisable}");
                lastDisposedContext = ctx;
            }
            activeContext = null;
        }

        private void OnHealthySessionJoined(SessionJoinedEvent e)
        {
            joinCount++;
            lastJoinedSessionId = e.Session.Id;
            Console.WriteLine($"PROBE_JOINED count={joinCount} slot={e.Session.Slot} id={e.Session.Id}");
        }

        private void OnHealthyBeforeCreateRoom(RoomCreateRequest request)
        {
            beforeCreateCount++;
            Console.WriteLine($"PROBE_BEFORE_CREATE count={beforeCreateCount} world={request.WorldName}");
        }

        private void OnProbeStatus(CommandContext cmd)
        {
            var ctx = activeContext;
            int lobbyEntities = ctx != null ? ctx.GetRoomEntities(1).Count : -1;
            cmd.WriteLine(
                $"PROBE_STATUS enables={enableCount} disables={disableCount} joins={joinCount} entity={spawnedEntityId} lobbyEntities={lobbyEntities}");
        }

        private void OnProbeClaim(CommandContext cmd)
        {
            var ctx = activeContext;
            string name = cmd.Arguments.Count >= 1 ? cmd.Arguments[0] : string.Empty;
            bool registered = ctx != null && ctx.RegisterCommand(name, "Temporary claim check", _ => { });
            bool unregistered = registered && ctx.UnregisterCommand(name);
            cmd.WriteLine($"PROBE_CLAIM name={name} registered={registered} unregistered={unregistered}");
        }

        private void OnProbeStale(CommandContext cmd)
        {
            var stale = lastDisposedContext;
            if (stale == null)
            {
                cmd.WriteLine("PROBE_STALE missing=true");
                return;
            }

            Guid targetSession = Guid.Empty;
            if (cmd.Arguments.Count >= 1)
                Guid.TryParse(cmd.Arguments[0], out targetSession);

            bool spawn = stale.SpawnEntity(1, MakeSpec("StaleEntity"), out _);
            bool update = stale.UpdateEntity(1, spawnedEntityId, MakeSpec("StaleUpdated"), out _);
            bool remove = stale.RemoveEntity(1, spawnedEntityId);
            bool regCmd = stale.RegisterCommand("ghost-cmd", "Should fail", _ => { });
            bool unregCmd = stale.UnregisterCommand("probe-status");
            bool notice = targetSession != Guid.Empty && stale.SendNotice(targetSession, "stale notice");
            stale.Events.SessionJoined += OnStaleSessionJoined;

            bool gotSession = targetSession != Guid.Empty && stale.TryGetSession(targetSession, out _);
            bool gotRoom = stale.TryGetRoom(1, out _);
            bool gotEntity = stale.TryGetEntity(1, spawnedEntityId, out _);
            int maxPlayers = stale.MaxPlayers;
            int sessions = stale.GetSessions().Count;
            int rooms = stale.GetRooms().Count;
            int entities = stale.GetRoomEntities(1).Count;
            cmd.WriteLine(
                $"PROBE_STALE spawn={spawn} update={update} remove={remove} regCmd={regCmd} unregCmd={unregCmd} notice={notice} gotSession={gotSession} gotRoom={gotRoom} gotEntity={gotEntity} maxPlayers={maxPlayers} sessions={sessions} rooms={rooms} entities={entities}");
        }

        private static void OnStaleSessionJoined(SessionJoinedEvent e)
        {
            Console.WriteLine($"STALE_EVENT_FIRED slot={e.Session.Slot}");
        }

        private static void OnThrowBeforeCreateRoom(RoomCreateRequest request)
        {
            if (string.Equals(request.WorldName, "Practice", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Simulated BeforeCreateRoom gate error.");
        }

        private static void OnThrowBeforeJoinRoom(RoomJoinRequest request)
        {
            if (request.TargetRoom.Id == 2)
                throw new InvalidOperationException("Simulated BeforeJoinRoom gate error.");
        }

        private static void RequireRegister(IPluginContext context, string name, string description,
            Action<CommandContext> handler)
        {
            if (!context.RegisterCommand(name, description, handler))
                throw new InvalidOperationException($"Failed to register required command '{name}'.");
        }

        private static string ParseMode(string folder)
        {
            int sep = folder.IndexOf('_');
            string suffix = sep >= 0 && sep + 1 < folder.Length ? folder.Substring(sep + 1) : folder;
            return suffix.ToLowerInvariant();
        }

        private static PluginInfo BuildInfo(string mode)
        {
            switch (mode)
            {
                case "healthy":
                case "duphealthy":
                    return new PluginInfo("test.probe.healthy", "ProbeHealthy", "1.0.0", SaberChatApi.Version);
                case "failenable":
                    return new PluginInfo("test.probe.failenable", "ProbeFailEnable", "1.0.0", SaberChatApi.Version);
                case "throwcallback":
                    return new PluginInfo("test.probe.throwcb", "ProbeThrowCallback", "1.0.0", SaberChatApi.Version);
                case "throwgate":
                    return new PluginInfo("test.probe.throwgate", "ProbeThrowGate", "1.0.0", SaberChatApi.Version);
                default:
                    return new PluginInfo("test.probe." + (string.IsNullOrEmpty(mode) ? "default" : mode),
                        "ProbeDefault", "1.0.0", SaberChatApi.Version);
            }
        }

        private static EntitySpec MakeSpec(string label) =>
            new EntitySpec(
                EntityShape.Cube,
                new EntityTransform(new Vec3(0f, 1.5f, 1.5f), Quat.Identity, new Vec3(0.4f, 0.4f, 0.4f)),
                new ColorRgb(60, 190, 130),
                label,
                interactable: true);
    }
}
