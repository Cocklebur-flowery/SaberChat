using SaberChat.API;

namespace SaberChat.Examples.Welcome
{
    public sealed class WelcomePlugin : IServerPlugin
    {
        private const string Message = "欢迎来到 SaberChat 服务器！";
        private IPluginContext context;

        public PluginInfo Info => new PluginInfo("saberchat.welcome", "Welcome", "1.0.0", SaberChatApi.Version);

        public void OnEnable(IPluginContext context)
        {
            this.context = context;
            context.Events.SessionJoined += OnSessionJoined;
            context.Log.Info("Welcome plugin enabled.");
        }

        public void OnDisable()
        {
            if (context == null) return;
            context.Events.SessionJoined -= OnSessionJoined;
            context.Log.Info("Welcome plugin disabled.");
            context = null;
        }

        private void OnSessionJoined(SessionJoinedEvent e)
        {
            context?.SendNotice(e.Session.Id, Message);
        }
    }
}
