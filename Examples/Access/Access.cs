using System;
using System.Collections.Generic;
using SaberChat.API;

namespace SaberChat.Examples.Access
{
    public sealed class AccessPlugin : IServerPlugin
    {
        private const uint ProtectedRoomId = 2;
        private const string DenyReason = "房间 #2 需要服主放行后才能加入。";
        private readonly HashSet<Guid> allowedSessions = new HashSet<Guid>();
        private IPluginContext context;

        public PluginInfo Info => new PluginInfo("saberchat.access", "Access", "1.0.0", SaberChatApi.Version);

        public void OnEnable(IPluginContext context)
        {
            this.context = context;
            allowedSessions.Clear();
            context.Events.BeforeJoinRoom += OnBeforeJoinRoom;
            context.Events.SessionLeft += OnSessionLeft;
            if (!context.RegisterCommand("allow", "临时放行在线会话加入房间 #2: allow <session-guid>", OnAllowCommand))
                context.Log.Warn("Command 'allow' could not be registered.");
            context.Log.Info("Access plugin enabled (room #2 requires host approval).");
        }

        public void OnDisable()
        {
            allowedSessions.Clear();
            if (context == null) return;
            context.UnregisterCommand("allow");
            context.Events.BeforeJoinRoom -= OnBeforeJoinRoom;
            context.Events.SessionLeft -= OnSessionLeft;
            context.Log.Info("Access plugin disabled.");
            context = null;
        }

        private void OnBeforeJoinRoom(RoomJoinRequest request)
        {
            if (request.TargetRoom.Id != ProtectedRoomId) return;
            if (allowedSessions.Contains(request.Session.Id)) return;
            request.Cancel(DenyReason);
        }

        private void OnSessionLeft(SessionLeftEvent e)
        {
            allowedSessions.Remove(e.Session.Id);
        }

        private void OnAllowCommand(CommandContext command)
        {
            if (command.Arguments.Count != 1)
            {
                command.WriteLine("用法: allow <session-guid>");
                return;
            }
            if (!Guid.TryParse(command.Arguments[0], out Guid sessionId) || sessionId == Guid.Empty)
            {
                command.WriteLine("无效的会话 Guid，请先运行 sessions 查看在线会话。");
                return;
            }
            var ctx = context;
            if (ctx == null || !ctx.TryGetSession(sessionId, out SessionSnapshot session))
            {
                command.WriteLine($"会话 {sessionId} 不在线。");
                return;
            }
            if (allowedSessions.Add(session.Id))
                command.WriteLine($"已临时放行会话 {session.Id} 加入房间 #{ProtectedRoomId}（仅本次连接有效）。");
            else
                command.WriteLine($"会话 {session.Id} 已在房间 #{ProtectedRoomId} 临时放行列表中。");
        }
    }
}
