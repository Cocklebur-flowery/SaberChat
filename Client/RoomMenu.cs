using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Settings;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using Logger = IPA.Logging.Logger;

namespace SaberChat
{
    internal sealed class RoomMenu : MonoBehaviour
    {
        private RoomClient room;
        private Logger log;
        private BSMLSettings settings;
        private SocialMenu social;
        private RoomMenu owner;
        private string server, nickname;
        private int menuHandle = -1;
        private float refreshAt;
        private string error;

        [UIValue("server")] private string Server { get => owner.server; set => owner.server = value; }
        [UIValue("nickname")] private string Nickname { get => owner.nickname; set => owner.nickname = value; }
        [UIComponent("status")] private TMP_Text status = null;
        [UIComponent("mic-status")] private TMP_Text micStatus = null;
        [UIComponent("players")] private TMP_Text players = null;

        [UIObject("connection-panel")] private GameObject connectionPanel = null;
        [UIObject("rooms-panel")] private GameObject roomsPanel = null;
        [UIComponent("location")] private TMP_Text location = null;
        [UIComponent("world")] private TMP_Text world = null;
        [UIComponent("room-a")] private Button first = null;
        [UIComponent("room-b")] private Button second = null;
        [UIComponent("room-c")] private Button third = null;
        [UIComponent("page")] private Button page = null;
        [UIComponent("create")] private Button create = null;
        [UIComponent("lobby")] private Button lobby = null;
        private readonly uint[] displayed = new uint[3];
        private bool browsing;
        private RoomBrowser Browser => room.Browser;

        internal void Initialize(RoomClient client, Logger logger)
        {
            owner = this;
            social = new SocialMenu(this);
            room = client;
            log = logger;
            Server = client.Host;
            Nickname = client.Nickname;
        }

        internal void BindPanel(RoomMenu source)
        {
            owner = source;
            room = source.room;
        }

        [UIAction("close-panel")]
        private void ClosePanel() => gameObject.SetActive(false);

        private void Update()
        {
            if (owner == this) social.Tick();
            if (Time.unscaledTime < refreshAt) return;
            refreshAt = Time.unscaledTime + .25f;
            var scene = SceneManager.GetActiveScene();
            if (scene.name != "MainMenu") return;
            if (owner == this && menuHandle != scene.handle)
            {
                // BSML can replace its settings container during a soft restart.
                var current = BSMLSettings.Instance;
                current.AddSettingsMenu("SaberChat", "SaberChat.RoomMenu.bsml", this);
                settings = current;
                social.Register();
                menuHandle = scene.handle;
                log.Info($"SaberChat settings registered for menu {menuHandle}");
            }
            if (status && status.isActiveAndEnabled) Refresh();
        }

        private void Refresh()
        {
            if (!status || !connectionPanel || !roomsPanel) return;
            if (connectionPanel.activeSelf == browsing) connectionPanel.SetActive(!browsing);
            if (roomsPanel.activeSelf != browsing) roomsPanel.SetActive(browsing);
            status.text = error ?? room.Status;
            if (browsing)
            {
                RefreshRooms();
                return;
            }
            if (micStatus) micStatus.text = room.MicStatus;
            if (players) players.text = room.Roster();
        }

        [UIAction("post-parse")]
        private void Parsed() => Refresh();

        [UIAction("server-tab")]
        private void ServerTab() { browsing = false; Refresh(); }

        [UIAction("rooms-tab")]
        private void RoomsTab() { browsing = true; error = null; Refresh(); }

        [UIAction("world-prev")]
        private void PreviousWorld() { Browser.SelectWorld(-1); Refresh(); }

        [UIAction("world-next")]
        private void NextWorld() { Browser.SelectWorld(1); Refresh(); }

        [UIAction("page-next")]
        private void NextPage() { Browser.StepPage(1); Refresh(); }

        [UIAction("create-room")]
        private void Create() => Change(RoomProtocol.Create, (uint)Browser.SelectedWorld);

        [UIAction("return-lobby")]
        private void Lobby() => Change(RoomProtocol.Join, RoomProtocol.Lobby);

        [UIAction("room-a")]
        private void JoinFirst() => Change(RoomProtocol.Join, displayed[0]);

        [UIAction("room-b")]
        private void JoinSecond() => Change(RoomProtocol.Join, displayed[1]);

        [UIAction("room-c")]
        private void JoinThird() => Change(RoomProtocol.Join, displayed[2]);

        private void Change(byte operation, uint target)
        {
            if (operation == RoomProtocol.Join && (target == 0 || target == Browser.Current)) return;
            Browser.Change(operation, target);
            Refresh();
        }

        private void RefreshRooms()
        {
            bool available = Browser.Membership != 0;
            bool enabled = available && !Browser.Switching;
            if (!available) location.text = "Connect to a v0.8+ server to browse rooms";
            else if (Browser.Switching) location.text = "Switching rooms...";
            else if (Browser.Result == RoomProtocol.NotFound) location.text = "Room expired. Choose another room.";
            else if (Browser.Result == RoomProtocol.Unavailable) location.text = "Cannot create room. Try again later.";
            else if (Browser.Result == RoomProtocol.Stale) location.text = "Room changed. Please retry.";
            else location.text = "Here: " + Browser.Location() + "   |   " + room.MicStatus;

            world.text = RoomProtocol.Worlds[Browser.SelectedWorld] + "  (" + Browser.VisibleCount + ")";
            DrawRow(first, 0, enabled);
            DrawRow(second, 1, enabled);
            DrawRow(third, 2, enabled);
            page.interactable = available && Browser.Pages > 1;
            page.GetComponentInChildren<TMP_Text>(true).text = $"Page {Browser.Page + 1}/{Browser.Pages}";
            create.interactable = enabled && Browser.Entries.Length < RoomProtocol.MaxRooms;
            lobby.interactable = enabled && Browser.Current != RoomProtocol.Lobby;
        }

        private void DrawRow(Button button, int index, bool enabled)
        {
            var entry = Browser.Row(index);
            displayed[index] = entry.Id;
            bool here = entry.Id == Browser.Current;
            button.interactable = enabled && entry.Id != 0 && !here;
            string label = entry.Id == 0 ? (index == 0 ? "No rooms" : "-") :
                $"{(here ? "Current" : "Join")}   #{entry.Id}     {entry.Count} online";
            button.GetComponentInChildren<TMP_Text>(true).text = label;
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
            social?.Dispose();
            settings?.RemoveSettingsMenu(this);
        }
    }
}
