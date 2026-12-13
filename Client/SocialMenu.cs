using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.FloatingScreen;
using BeatSaberMarkupLanguage.MenuButtons;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.SceneManagement;

namespace SaberChat
{
    internal sealed class SocialMenu
    {
        private readonly RoomMenu source;
        private readonly MenuButton button;
        private MenuButtons buttons;
        private FloatingScreen screen;
        private readonly RoomClient client;
        private StickGesture gesture;
        private ActionWheel wheel;
        private bool resumePanel;
        internal bool BlockMovement => gesture.Held || screen && screen.gameObject.activeSelf;

        internal SocialMenu(RoomMenu source, RoomClient client)
        {
            this.source = source;
            this.client = client;
            button = new MenuButton("SaberChat", Toggle);
        }

        internal void Register()
        {
            var current = MenuButtons.Instance;
            if (buttons == current) return;
            buttons = current;
            buttons.RegisterButton(button);
        }

        private static bool InMenu => SceneManager.GetActiveScene().name == "MainMenu" &&
            !SceneManager.GetSceneByName("GameCore").isLoaded;

        internal void Tick()
        {
            if (!InMenu)
            {
                if (screen) Object.Destroy(screen.gameObject);
                screen = null;
                if (wheel) wheel.Dispose();
                wheel = null;
                resumePanel = false;
                gesture = default;
                return;
            }
            var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            var camera = Camera.main;
            bool wasOpen = gesture.Open;
            if (!camera || !right.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked ||
                !right.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool click) ||
                !right.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 axis))
            {
                gesture = default;
                if (wasOpen) EndWheel(true);
                return;
            }
            int result = gesture.Tick(click, Time.unscaledTime, axis.x, axis.y);
            if (gesture.Open)
            {
                if (!wasOpen)
                {
                    if (!wheel) wheel = ActionWheel.Create();
                    resumePanel = screen && screen.gameObject.activeSelf;
                    if (resumePanel) screen.gameObject.SetActive(false);
                }
                wheel.Show(camera.transform, gesture.Highlight);
                return;
            }
            if (wasOpen) EndWheel(result == StickGesture.None);
            switch (result)
            {
                case StickGesture.Toggle:
                case 0: Toggle(); break;
                case 1: client.ToggleMic(); client.Notify(client.MicStatus); break;
                case 2: client.Recenter(); client.Notify("Movement reset"); break;
                case 3:
                    client.ShowNames = !client.ShowNames;
                    client.Notify(client.ShowNames ? "Nameplates on" : "Nameplates off");
                    break;
                case 4:
                    client.ShowModels = !client.ShowModels;
                    client.Notify(client.ShowModels ? "Avatars on" : "Avatars off");
                    break;
                case 5:
                    Toggle();
                    if (screen) screen.GetComponent<RoomMenu>().AvatarTab();
                    break;
            }
        }

        private void EndWheel(bool cancelled)
        {
            if (wheel) wheel.Hide();
            if (cancelled && resumePanel && screen) screen.gameObject.SetActive(true);
            resumePanel = false;
        }

        private void Parse()
        {
            try
            {
                var panel = screen.gameObject.AddComponent<RoomMenu>();
                panel.BindPanel(source);
                var content = Utilities.GetResourceContent(typeof(RoomMenu).Assembly, "SaberChat.SocialMenu.bsml");
                BSMLParser.Instance.Parse(content, screen.gameObject, panel);
            }
            catch
            {
                Object.Destroy(screen.gameObject);
                screen = null;
                throw;
            }
        }

        private void Toggle()
        {
            var camera = Camera.main;
            if (!InMenu || !camera) return;
            if (screen && screen.gameObject.activeSelf)
            {
                screen.gameObject.SetActive(false);
                return;
            }
            var head = camera.transform;
            var position = head.TransformPoint(0, -.05f, 1.35f);
            if (!screen)
            {
                screen = FloatingScreen.CreateFloatingScreen(new Vector2(148, 82), false,
                    position, head.rotation, 0, true);
                screen.transform.localScale = Vector3.one * .011f;
                Parse();
            }
            screen.transform.SetPositionAndRotation(position, head.rotation);
            screen.gameObject.SetActive(true);
        }

        internal void Dispose()
        {
            buttons?.UnregisterButton(button);
            if (wheel) wheel.Dispose();
            if (screen) Object.Destroy(screen.gameObject);
        }
    }
}
