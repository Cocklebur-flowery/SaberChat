using System.Globalization;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;
using Logger = IPA.Logging.Logger;

namespace SaberChat
{
    internal sealed class TrackingProbe : MonoBehaviour
    {
        private enum State { Missing, Untracked, Incomplete, Ready }
        private const float HeightDelta = 0.08f, HeightCooldown = 0.5f;

        private Logger log;
        private float nextSample, nextHeightLog, lastDevY, lastCamY, lastCamLocalY;
        private State head, left, right;
        private volatile bool inMenu, originDirty;
        private bool seenMenu, lastHasOrigin;
        private TrackingOriginModeFlags lastOrigin;
        private XRInputSubsystem originSub;

        internal void Initialize(Logger logger)
        {
            log = logger;
            SceneManager.sceneLoaded += SceneLoaded;
            SceneManager.sceneUnloaded += SceneUnloaded;
            SceneManager.activeSceneChanged += SceneChanged;
            Sample("Started");
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= SceneLoaded;
            SceneManager.sceneUnloaded -= SceneUnloaded;
            SceneManager.activeSceneChanged -= SceneChanged;
            BindSubsystem(null);
            log?.Info($"M0 #{GetInstanceID()} stopped");
        }

        private void SceneLoaded(Scene scene, LoadSceneMode mode)
        {
            Sample($"Loaded {scene.name} ({mode})");
        }

        private void SceneUnloaded(Scene scene)
        {
            Sample($"Unloaded {scene.name}");
        }

        private void SceneChanged(Scene previous, Scene current)
        {
            Sample($"Scene {previous.name} -> {current.name}");
        }

        private void Update()
        {
            float now = Time.unscaledTime;
            bool poll = now >= nextSample;
            if (poll) Sample(null);
            if (inMenu && now >= nextHeightLog && (poll || originDirty))
                CheckHeight(now, originDirty ? "OriginUpdated" : null);
        }

        private void Sample(string reason)
        {
            nextSample = Time.unscaledTime + 0.25f;
            var h = Read(XRNode.Head);
            var l = Read(XRNode.LeftHand);
            var r = Read(XRNode.RightHand);
            if (reason == null && h == head && l == left && r == right) return;
            head = h;
            left = l;
            right = r;
            log.Info($"M0 #{GetInstanceID()} {reason ?? "Tracking"} [{SceneManager.GetActiveScene().name}] Head={h} Left={l} Right={r}");
            if (reason != null) UpdateMenu();
        }

        private void UpdateMenu()
        {
            bool menu = SceneManager.GetActiveScene().name == "MainMenu" &&
                !SceneManager.GetSceneByName("GameCore").isLoaded;
            if (menu == inMenu) return;
            inMenu = menu;
            originDirty = false;
            if (menu)
            {
                CheckHeight(Time.unscaledTime, seenMenu ? "MenuEnter" : "MenuFirst");
                seenMenu = true;
            }
            else BindSubsystem(null);
        }

        private void CheckHeight(float now, string reason)
        {
            originDirty = false;
            var device = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            BindSubsystem(device.isValid ? device.subsystem : null);
            Vector3 devPos = default(Vector3);
            float devY = device.isValid && device.TryGetFeatureValue(CommonUsages.devicePosition, out devPos)
                ? devPos.y : float.NaN;
            var cam = Camera.main;
            var camT = cam ? cam.transform : null;
            float camY = camT ? camT.position.y : float.NaN;
            float camLocalY = camT ? camT.localPosition.y : float.NaN;
            bool hasOrigin = originSub != null;
            var origin = hasOrigin ? originSub.GetTrackingOriginMode() : TrackingOriginModeFlags.Unknown;

            if (reason == null)
            {
                if (float.IsNaN(devY) != float.IsNaN(lastDevY) || float.IsNaN(camY) != float.IsNaN(lastCamY) ||
                    hasOrigin != lastHasOrigin || Moved(devY, lastDevY) || Moved(camY, lastCamY) || Moved(camLocalY, lastCamLocalY))
                    reason = "Height";
                else if (origin != lastOrigin)
                    reason = "OriginMode";
                else return;
            }

            lastDevY = devY;
            lastCamY = camY;
            lastCamLocalY = camLocalY;
            lastHasOrigin = hasOrigin;
            lastOrigin = origin;
            nextHeightLog = now + HeightCooldown;
            log?.Info($"M0 #{GetInstanceID()} {reason} [MainMenu] devY={Fmt(devY)} camY={Fmt(camY)} camLocalY={Fmt(camLocalY)} origin={(hasOrigin ? origin.ToString() : "na")}");
        }

        private void BindSubsystem(XRInputSubsystem current)
        {
            if (current == originSub) return;
            if (originSub != null) originSub.trackingOriginUpdated -= OnOriginUpdated;
            originSub = current;
            if (originSub != null) originSub.trackingOriginUpdated += OnOriginUpdated;
        }

        private void OnOriginUpdated(XRInputSubsystem _)
        {
            if (inMenu) originDirty = true;
        }

        private static bool Moved(float a, float b) => !float.IsNaN(a) && !float.IsNaN(b) && Mathf.Abs(a - b) >= HeightDelta;
        private static string Fmt(float y) => float.IsNaN(y) ? "na" : y.ToString("F3", CultureInfo.InvariantCulture);

        private static State Read(XRNode node)
        {
            var device = InputDevices.GetDeviceAtXRNode(node);
            if (!device.isValid) return State.Missing;
            if (!device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked))
                return State.Incomplete;
            if (!tracked) return State.Untracked;
            return device.TryGetFeatureValue(CommonUsages.devicePosition, out Vector3 _) &&
                   device.TryGetFeatureValue(CommonUsages.deviceRotation, out Quaternion _)
                ? State.Ready : State.Incomplete;
        }
    }
}
