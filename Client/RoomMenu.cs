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

        [UIValue("server")] private string Server { get => owner.server; set { owner.server = value; owner.version++; } }
        [UIValue("nickname")] private string Nickname { get => owner.nickname; set { owner.nickname = value; owner.version++; } }
        [UIValue("pinyin-keyboard")]
        private bool PinyinKeyboardEnabled
        {
            get => KeyboardSettings.Enabled;
            set
            {
                if (KeyboardSettings.Enabled == value) return;
                KeyboardSettings.Enabled = value;
                owner.version++;
                Refresh();
            }
        }
        [UIComponent("status")] private TMP_Text status = null;
        [UIComponent("mic-status")] private TMP_Text micStatus = null;
        [UIComponent("players")] private TMP_Text players = null;

        [UIObject("connection-panel")] private GameObject connectionPanel = null;
        [UIObject("rooms-panel")] private GameObject roomsPanel = null;
        [UIComponent("location")] private TMP_Text location = null;
        [UIObject("room-list-view")] private GameObject roomListView = null;
        [UIComponent("list-header")] private TMP_Text listHeader = null;
        [UIComponent("show-all")] private Button showAll = null;
        [UIComponent("room-a")] private Button first = null;
        [UIComponent("room-b")] private Button second = null;
        [UIComponent("room-c")] private Button third = null;
        [UIComponent("page-prev")] private Button pagePrev = null;
        [UIComponent("page")] private TMP_Text page = null;
        [UIComponent("page-next")] private Button pageNext = null;
        [UIComponent("new-room")] private Button newRoom = null;
        [UIComponent("lobby")] private Button lobby = null;
        [UIObject("create-room-view")] private GameObject createRoomView = null;
        [UIComponent("world-prev")] private Button worldPrev = null;
        [UIComponent("world")] private TMP_Text world = null;
        [UIComponent("world-next")] private Button worldNext = null;
        [UIComponent("create-info")] private TMP_Text createInfo = null;
        [UIComponent("view-world")] private Button viewWorld = null;
        [UIComponent("create-back")] private Button createBack = null;
        [UIComponent("create")] private Button create = null;
        private readonly uint[] displayed = new uint[3];
        private enum Tab { Server, Rooms, Home, Players, Avatar, Voice, Keyboard }
        [UIObject("keyboard-panel")] private GameObject keyboardPanel = null;
        [UIObject("pinyin-button")] private GameObject pinyinButton = null;
        private PinyinKeyboard keyboard;
        private Tab tab;
        private int version, synced = -1, syncedKeyboard = -1;
        [UIObject("home-panel")] private GameObject homePanel = null;
        [UIObject("players-panel")] private GameObject playersPanel = null;
        [UIObject("voice-panel")] private GameObject voicePanel = null;
        [UIObject("avatar-panel")] private GameObject avatarPanel = null;
        [UIComponent("here")] private TMP_Text here = null;
        [UIComponent("summary")] private TMP_Text summary = null;
        [UIComponent("names")] private Button names = null;
        [UIComponent("models")] private Button models = null;
        private RoomBrowser Browser => room.Browser;

        internal void Initialize(RoomClient client, Logger logger)
        {
            owner = this;
            client.Menu = social = new SocialMenu(this, client);
            room = client;
            log = logger;
            Server = client.Host;
            Nickname = client.Nickname;
        }

        internal void BindPanel(RoomMenu source)
        {
            tab = Tab.Home;
            owner = source;
            room = source.room;
        }

        [UIAction("close-panel")]
        private void ClosePanel() => gameObject.SetActive(false);

        private void Update()
        {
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
            int keyboardState = KeyboardSettings.Enabled ? 1 : 0;
            if (synced != owner.version || syncedKeyboard != keyboardState)
            {
                foreach (var field in connectionPanel.GetComponentsInChildren<BeatSaberMarkupLanguage.Components.Settings.StringSetting>(true))
                {
                    field.ReceiveValue();
                    if (field.TextMesh && field.Text == Nickname)
                        ChineseText.Set(field.TextMesh, Nickname);
                }
                foreach (var toggle in connectionPanel.GetComponentsInChildren<BeatSaberMarkupLanguage.Components.Settings.ToggleSetting>(true))
                    toggle.ReceiveValue();
                synced = owner.version;
                syncedKeyboard = keyboardState;
            }
            if (homePanel && tab == Tab.Keyboard && !KeyboardSettings.Enabled)
                tab = Tab.Server;
            if (pinyinButton && pinyinButton.activeSelf != KeyboardSettings.Enabled)
                pinyinButton.SetActive(KeyboardSettings.Enabled);
            bool browsing = tab == Tab.Rooms;
            if (connectionPanel.activeSelf != (tab == Tab.Server)) connectionPanel.SetActive(tab == Tab.Server);
            if (homePanel)
            {
                keyboardPanel.SetActive(tab == Tab.Keyboard);
                homePanel.SetActive(tab == Tab.Home);
                playersPanel.SetActive(tab == Tab.Players);
                avatarPanel.SetActive(tab == Tab.Avatar);
                voicePanel.SetActive(tab == Tab.Voice);
                if (tab == Tab.Home)
                {
                    here.text = Browser.Membership == 0 ? "Welcome to SaberChat" : Browser.Location();
                    ChineseText.Set(summary, (room.Nickname.Length == 0 ? "Player" : room.Nickname) + "   /   " + room.MicStatus);
                }
                if (tab == Tab.Avatar)
                {
                    models.GetComponentInChildren<TMP_Text>(true).text = "Remote avatars: " + (room.ShowModels ? "On" : "Off");
                    names.GetComponentInChildren<TMP_Text>(true).text = "Nameplates: " + (room.ShowNames ? "On" : "Off");
                }
            }
            if (roomsPanel.activeSelf != browsing) roomsPanel.SetActive(browsing);
            string message = room.Status;
            if (homePanel && tab == Tab.Server)
            {
                bool pending = Nickname != room.Nickname || Server != room.Host;
                if (pending)
                    message = room.Connected ? "已连接 · 点 Connect 应用修改" : "待连接 · 点 Connect 应用昵称";
                else if (room.Connecting) message = "正在连接 " + room.Host;
                else if (room.Connected) message = "已连接 · 当前昵称 " +
                    (room.Nickname.Length == 0 ? "Player" : room.Nickname);
                else message = "离线 · 点 Connect 连接";
            }
            ChineseText.Set(status, tab == Tab.Server && error != null ? error : message);
            if (browsing)
            {
                RefreshRooms();
                return;
            }
            if (micStatus) micStatus.text = room.MicStatus;
            if (players && (tab == Tab.Players || !homePanel))
            {
                string roster = room.Roster();
                ChineseText.Set(players, homePanel && roster.Length == 0 ? "Join a server to see players" : roster);
            }
        }

        [UIAction("post-parse")]
        private void Parsed() { synced = -1; syncedKeyboard = -1; Refresh(); }

        [UIAction("server-tab")]
        private void ServerTab() { tab = Tab.Server; Refresh(); }

        [UIAction("rooms-tab")]
        private void RoomsTab()
        {
            tab = Tab.Rooms;
            error = null;
            Browser.ShowAllRooms();
            Refresh();
        }

        [UIAction("pinyin")]
        private void EditNickname()
        {
            if (!KeyboardSettings.Enabled) return;
            tab = Tab.Keyboard;
            Refresh();
            if (keyboard == null)
                keyboard = PinyinKeyboard.Create(keyboardPanel, value =>
                {
                    Nickname = value;
                    error = null;
                    ServerTab();
                }, () =>
                {
                    error = null;
                    ServerTab();
                });
            keyboard.Open(Nickname, 16);
        }

        [UIAction("home-tab")]
        private void HomeTab() { tab = Tab.Home; Refresh(); }

        [UIAction("players-tab")]
        private void PlayersTab() { tab = Tab.Players; Refresh(); }

        [UIAction("voice-tab")]
        private void VoiceTab() { tab = Tab.Voice; Refresh(); }

        [UIAction("avatar-tab")]
        internal void AvatarTab() { tab = Tab.Avatar; Refresh(); }

        [UIAction("models")]
        private void Models() { room.ShowModels = !room.ShowModels; Refresh(); }

        [UIAction("names")]
        private void Names() { room.ShowNames = !room.ShowNames; Refresh(); }

        [UIAction("open-create")]
        private void OpenCreate() { Browser.OpenCreate(); Refresh(); }

        [UIAction("cancel-create")]
        private void CancelCreate() { Browser.CancelCreate(); Refresh(); }

        [UIAction("view-world-rooms")]
        private void ViewWorldRooms() { Browser.ViewSelectedWorld(); Refresh(); }

        [UIAction("show-all-rooms")]
        private void ShowAllRooms() { Browser.ShowAllRooms(); Refresh(); }

        [UIAction("world-prev")]
        private void PreviousWorld() { Browser.SelectWorld(-1); Refresh(); }

        [UIAction("world-next")]
        private void NextWorld() { Browser.SelectWorld(1); Refresh(); }

        [UIAction("page-prev")]
        private void PreviousPage() { Browser.StepPage(-1); Refresh(); }

        [UIAction("page-next")]
        private void NextPage() { Browser.StepPage(1); Refresh(); }

        [UIAction("create-room")]
        private void Create()
        {
            if (Browser.Entries.Length >= RoomProtocol.MaxRooms) return;
            Change(RoomProtocol.Create, (uint)Browser.SelectedWorld);
        }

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

        private string ResultMessage()
        {
            if (Browser.Result == RoomProtocol.NotFound) return "Room expired";
            if (Browser.Result == RoomProtocol.Unavailable)
                return Browser.Entries.Length >= RoomProtocol.MaxRooms
                    ? "Rooms full (16/16)"
                    : "Unavailable / denied";
            if (Browser.Result == RoomProtocol.Stale) return "Changed - retry";
            return null;
        }

        private void RefreshRooms()
        {
            if (!roomListView || !createRoomView) return;
            bool available = Browser.Membership != 0;
            bool enabled = available && !Browser.Switching;
            bool creating = available && Browser.Creating;
            bool full = Browser.Entries.Length >= RoomProtocol.MaxRooms;
            string failure = ResultMessage();

            location.text = !available
                ? (room.Connected ? "Connected - loading rooms..." : "Offline - connect in Server tab")
                : "Here: " + Browser.Location() + "   |   " + room.MicStatus;

            if (roomListView.activeSelf != !creating) roomListView.SetActive(!creating);
            if (createRoomView.activeSelf != creating) createRoomView.SetActive(creating);

            if (!creating)
            {
                string title = !available
                    ? "Rooms"
                    : Browser.FilterWorld < 0
                        ? $"All Rooms ({Browser.VisibleCount})"
                        : $"{RoomProtocol.Worlds[Browser.FilterWorld]} Rooms ({Browser.VisibleCount})";
                if (Browser.Switching) listHeader.text = title + "  |  Switching...";
                else if (failure != null) listHeader.text = title + "  |  " + failure;
                else listHeader.text = title;

                bool showFilterReset = available && Browser.FilterWorld >= 0;
                if (showAll.gameObject.activeSelf != showFilterReset) showAll.gameObject.SetActive(showFilterReset);
                showAll.interactable = enabled;

                DrawRow(first, 0, available, enabled);
                DrawRow(second, 1, available, enabled);
                DrawRow(third, 2, available, enabled);
                bool canPage = enabled && Browser.Pages > 1;
                pagePrev.interactable = canPage;
                pageNext.interactable = canPage;
                page.text = $"{Browser.Page + 1}/{Browser.Pages}";
                newRoom.interactable = enabled && !full;
                newRoom.GetComponentInChildren<TMP_Text>(true).text = full ? "Rooms Full" : "New Room";
                lobby.interactable = enabled && Browser.Current != RoomProtocol.Lobby;
                return;
            }

            string worldName = RoomProtocol.Worlds[Browser.SelectedWorld];
            int worldCount = Browser.CountInWorld(Browser.SelectedWorld);
            world.text = worldName;
            worldPrev.interactable = enabled;
            worldNext.interactable = enabled;
            if (Browser.Switching) createInfo.text = $"Creating & joining {worldName}...";
            else if (failure != null) createInfo.text = failure;
            else if (full) createInfo.text = $"Rooms full ({Browser.Entries.Length}/{RoomProtocol.MaxRooms})";
            else createInfo.text = $"{worldName}: {worldCount} active   |   Rooms: {Browser.Entries.Length}/{RoomProtocol.MaxRooms}";

            viewWorld.interactable = enabled;
            viewWorld.GetComponentInChildren<TMP_Text>(true).text = $"View {worldName} ({worldCount})";
            createBack.interactable = enabled;
            create.interactable = enabled && !full;
        }

        private void DrawRow(Button button, int index, bool available, bool enabled)
        {
            var entry = Browser.Row(index);
            displayed[index] = entry.Id;
            bool here = entry.Id != 0 && entry.Id == Browser.Current;
            button.interactable = enabled && entry.Id != 0 && !here;
            string label;
            if (entry.Id != 0)
            {
                string worldName = RoomProtocol.Worlds[entry.World];
                label = $"{(here ? "Here" : "Join")}  #{entry.Id}  {worldName}  ({entry.Count})";
            }
            else if (index == 0)
            {
                label = !available
                    ? "Connect in Server tab to see rooms"
                    : Browser.FilterWorld < 0
                        ? "No rooms available"
                        : $"No rooms in {RoomProtocol.Worlds[Browser.FilterWorld]}";
            }
            else
            {
                label = "-";
            }
            button.GetComponentInChildren<TMP_Text>(true).text = label;
        }

        [UIAction("join")]
        private void Join()
        {
            error = room.Connect(Server, Nickname);
            if (error == null) { Server = room.Host; Nickname = room.Nickname; }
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
