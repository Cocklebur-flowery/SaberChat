using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;
using Logger = IPA.Logging.Logger;

namespace SaberChat
{
    internal sealed class TrackingProbe : MonoBehaviour
    {
        private enum State { Missing, Untracked, Incomplete, Ready }

        private Logger log;
        private float nextSample;
        private State head, left, right;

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
            if (Time.unscaledTime >= nextSample) Sample(null);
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
        }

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
