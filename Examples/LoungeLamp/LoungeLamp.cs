using System;
using System.Collections.Generic;
using SaberChat.API;

namespace SaberChat.Examples.LoungeLamp
{
    public sealed class LoungeLampPlugin : IServerPlugin
    {
        private const string TargetWorld = "Lounge";
        private static readonly EntityTransform LampTransform = new EntityTransform(
            new Vec3(1f, 1.3f, 1.8f),
            Quat.Identity,
            new Vec3(0.36f, 0.36f, 0.36f));
        private static readonly ColorRgb OffColor = new ColorRgb(88, 96, 118);
        private static readonly ColorRgb OnColor = new ColorRgb(255, 214, 92);

        private struct LampState
        {
            internal uint EntityId;
            internal bool IsOn;
        }

        private readonly Dictionary<uint, LampState> lamps = new Dictionary<uint, LampState>();
        private IPluginContext context;

        public PluginInfo Info => new PluginInfo("saberchat.lounge.lamp", "LoungeLamp", "1.0.0", SaberChatApi.Version);

        public void OnEnable(IPluginContext context)
        {
            this.context = context;
            lamps.Clear();
            context.Events.RoomCreated += OnRoomCreated;
            context.Events.RoomDestroyed += OnRoomDestroyed;
            context.Events.EntityInteracted += OnEntityInteracted;

            var rooms = context.GetRooms();
            for (int i = 0; i < rooms.Count; i++)
                if (IsLounge(rooms[i])) EnsureLamp(rooms[i].Id);

            context.Log.Info("LoungeLamp plugin enabled.");
        }

        public void OnDisable()
        {
            lamps.Clear();
            if (context == null) return;
            context.Events.RoomCreated -= OnRoomCreated;
            context.Events.RoomDestroyed -= OnRoomDestroyed;
            context.Events.EntityInteracted -= OnEntityInteracted;
            context.Log.Info("LoungeLamp plugin disabled.");
            context = null;
        }

        private void OnRoomCreated(RoomCreatedEvent e)
        {
            if (IsLounge(e.Room)) EnsureLamp(e.Room.Id);
        }

        private void OnRoomDestroyed(RoomDestroyedEvent e)
        {
            lamps.Remove(e.Room.Id);
        }

        private void OnEntityInteracted(EntityInteractedEvent e)
        {
            var ctx = context;
            if (ctx == null || !lamps.TryGetValue(e.Room.Id, out var state) || state.EntityId != e.Entity.Id)
                return;
            bool nextOn = !state.IsOn;
            if (ctx.UpdateEntity(e.Room.Id, state.EntityId, BuildSpec(nextOn), out _))
                lamps[e.Room.Id] = new LampState { EntityId = state.EntityId, IsOn = nextOn };
        }

        private void EnsureLamp(uint roomId)
        {
            var ctx = context;
            if (ctx == null || lamps.ContainsKey(roomId)) return;
            if (ctx.SpawnEntity(roomId, BuildSpec(false), out var created))
                lamps[roomId] = new LampState { EntityId = created.Id, IsOn = false };
        }

        private static bool IsLounge(RoomSnapshot room) =>
            string.Equals(room.WorldName, TargetWorld, StringComparison.OrdinalIgnoreCase);

        private static EntitySpec BuildSpec(bool isOn) =>
            new EntitySpec(
                EntityShape.Sphere,
                LampTransform,
                isOn ? OnColor : OffColor,
                isOn ? "休息室灯 · 开" : "休息室灯 · 关",
                interactable: true);
    }
}
