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
        private bool resumePanel, leftReady, rightReady;
        private XRNode side;
        private Transform hand;
        private Transform grip;
        private Vector3 gripPoint;
        private float distance;
        private XRNode gripSide;
        private bool leftReleased, rightReleased;

        private void Drag(Transform head)
        {
            var panel = (RectTransform)screen.transform;
            if (!grip)
            {
                if (!BeginGrab(panel, XRNode.LeftHand, ref leftReleased) &&
                    !BeginGrab(panel, XRNode.RightHand, ref rightReleased)) return;
                leftReleased = rightReleased = false;
            }
            var input = InputDevices.GetDeviceAtXRNode(gripSide);
            if (!grip.gameObject.activeInHierarchy ||
                !input.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked ||
                !input.TryGetFeatureValue(CommonUsages.gripButton, out bool pressed) || !pressed)
            {
                grip = null;
                return;
            }
            if (input.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick) &&
                Mathf.Abs(stick.y) > .2f)
                distance = Mathf.Clamp(distance + stick.y * Mathf.Min(Time.unscaledDeltaTime, .05f) * 1.5f, .35f, 3f);

            var hit = grip.position + grip.forward * distance;
            var center = hit - panel.TransformVector(gripPoint);
            var forward = center - head.position;
            if (forward.sqrMagnitude < .16f || Vector3.Dot(forward, head.forward) < .15f) return;
            panel.rotation = Quaternion.LookRotation(forward, Vector3.up);
            panel.position = hit - panel.TransformVector(gripPoint);
        }

        private bool BeginGrab(RectTransform panel, XRNode node, ref bool ready)
        {
            var input = InputDevices.GetDeviceAtXRNode(node);
            if (!input.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked ||
                !input.TryGetFeatureValue(CommonUsages.gripButton, out bool down))
            {
                ready = false;
                return false;
            }
            bool edge = down && ready;
            ready = !down;
            if (!edge) return false;
            var controller = Controller(node);
            if (!controller) return false;
            var ray = new Ray(controller.position, controller.forward);
            if (!new Plane(panel.forward, panel.position).Raycast(ray, out float depth) || depth > 3f) return false;
            var point = panel.InverseTransformPoint(ray.GetPoint(depth));
            if (!panel.rect.Contains((Vector2)point)) return false;
            grip = controller;
            gripSide = node;
            gripPoint = point;
            distance = depth;
            return true;
        }

        internal static Transform Controller(XRNode node)
        {
            foreach (var c in Object.FindObjectsOfType<VRController>())
                if (c.isActiveAndEnabled && c.node == node) return c.transform;
            return null;
        }

        private static bool Press(XRNode node, ref bool ready)
        {
            var device = InputDevices.GetDeviceAtXRNode(node);
            if (!device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked ||
                !device.TryGetFeatureValue(CommonUsages.secondaryButton, out bool down))
            {
                ready = false;
                return false;
            }
            bool edge = ready && down;
            ready = !down;
            return edge;
        }
        internal bool BlockMovement => gesture.Held || screen && screen.gameObject.activeSelf;
        internal bool BlockInteraction { get; private set; }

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
            bool wasBlocked = BlockMovement || grip;
            try
            {
                TickInternal();
            }
            finally
            {
                BlockInteraction = wasBlocked || BlockMovement || grip;
            }
        }

        private void TickInternal()
        {
            var camera = Camera.main;
            if (InMenu && screen && screen.gameObject.activeSelf && !gesture.Held && camera)
                Drag(camera.transform);
            else
            {
                grip = null;
                leftReleased = rightReleased = false;
            }
            if (!InMenu)
            {
                if (screen) Object.Destroy(screen.gameObject);
                screen = null;
                if (wheel) wheel.Dispose();
                wheel = null;
                resumePanel = leftReady = rightReady = false;
                gesture = default;
                return;
            }
            bool left = Press(XRNode.LeftHand, ref leftReady);
            bool right = Press(XRNode.RightHand, ref rightReady);
            if (!gesture.Held)
            {
                if (grip || (!left && !right)) return;
                gesture = default;
                side = left ? XRNode.LeftHand : XRNode.RightHand;
                hand = Controller(side);
            }
            var input = InputDevices.GetDeviceAtXRNode(side);
            bool wasOpen = gesture.Open;
            if ((!wasOpen && !camera) || !hand || !hand.gameObject.activeInHierarchy || !input.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked ||
                !input.TryGetFeatureValue(CommonUsages.secondaryButton, out bool click) ||
                !input.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 axis))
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
                    wheel.Open(camera.transform, hand, gesture.Highlight);
                }
                else wheel.Follow(hand, gesture.Highlight);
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
