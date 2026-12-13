using IPA;
using UnityEngine;
using Config = IPA.Config.Config;
using Logger = IPA.Logging.Logger;

namespace SaberChat
{
    [Plugin(RuntimeOptions.SingleStartInit)]
    public sealed class Plugin
    {
        private readonly Logger log;
        private GameObject root;
        private HarmonyLib.Harmony keyboards;

        [Init]
        public Plugin(Logger logger, Config config)
        {
            log = logger;
            KeyboardSettings.Initialize(config);
        }

        [OnStart]
        public void Start()
        {
            if (root != null) return;
            root = new GameObject("SaberChat.M0");
            Object.DontDestroyOnLoad(root);
            root.AddComponent<TrackingProbe>().Initialize(log);
            var room = root.AddComponent<RoomClient>();
            room.Initialize(log);
            root.AddComponent<RoomMenu>().Initialize(room, log);
            keyboards = new HarmonyLib.Harmony("SaberChat.Keyboard");
            NativeKeyboard.Install(keyboards);
        }

        [OnExit]
        public void Exit()
        {
            keyboards?.UnpatchSelf();
            if (root != null) Object.Destroy(root);
        }
    }
}
