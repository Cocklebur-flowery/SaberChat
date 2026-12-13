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
        private bool held, armed;
        internal bool BlockMovement => screen && screen.gameObject.activeSelf;

        internal SocialMenu(RoomMenu source)
        {
            this.source = source;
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
                armed = held = false;
                return;
            }
            var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (!right.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool click))
            {
                armed = held = false;
                return;
            }
            if (!click)
            {
                if (held) Toggle();
                armed = true;
            }
            held = armed && click;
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
            if (screen) Object.Destroy(screen.gameObject);
        }
    }
}
