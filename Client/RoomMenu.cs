using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Settings;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = IPA.Logging.Logger;

namespace SaberChat
{
    internal sealed class RoomMenu : MonoBehaviour
    {
        private RoomClient room;
        private Logger log;
        private BSMLSettings settings;
        private int menuHandle = -1;
        private float refreshAt;
        private string error;

        [UIValue("server")] private string Server { get; set; }
        [UIValue("nickname")] private string Nickname { get; set; }
        [UIComponent("status")] private TMP_Text status = null;
        [UIComponent("mic-status")] private TMP_Text micStatus = null;
        [UIComponent("players")] private TMP_Text players = null;

        internal void Initialize(RoomClient client, Logger logger)
        {
            room = client;
            log = logger;
            Server = client.Host;
            Nickname = client.Nickname;
        }

        private void Update()
        {
            if (Time.unscaledTime < refreshAt) return;
            refreshAt = Time.unscaledTime + .25f;
            var scene = SceneManager.GetActiveScene();
            if (scene.name != "MainMenu") return;
            if (menuHandle != scene.handle)
            {
                // BSML can replace its settings container during a soft restart.
                var current = BSMLSettings.Instance;
                current.AddSettingsMenu("SaberChat", "SaberChat.RoomMenu.bsml", this);
                settings = current;
                menuHandle = scene.handle;
                log.Info($"SaberChat settings registered for menu {menuHandle}");
            }
            if (status && status.isActiveAndEnabled) Refresh();
        }

        private void Refresh()
        {
            if (status) status.text = error ?? room.Status;
            if (micStatus) micStatus.text = room.MicStatus;
            if (players) players.text = room.Roster();
        }

        [UIAction("join")]
        private void Join()
        {
            error = room.Connect(Server, Nickname);
            Refresh();
        }

        [UIAction("toggle-mic")]
        private void ToggleMic()
        {
            room.ToggleMic();
            Refresh();
        }

        [UIAction("leave")]
        private void Leave()
        {
            error = null;
            room.Disconnect();
            Refresh();
        }

        private void OnDestroy()
        {
            settings?.RemoveSettingsMenu(this);
        }
    }
}
