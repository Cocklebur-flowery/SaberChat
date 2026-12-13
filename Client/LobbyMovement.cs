using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;
using Logger = IPA.Logging.Logger;

namespace SaberChat
{
    internal sealed class LobbyMovement
    {
        private Transform rig, head, left, right;
        private Vector3 homePosition, displacement;
        private Quaternion homeRotation, yaw = Quaternion.identity;
        private bool active, clickHeld, turned, waitForCenter;

        private bool Bind()
        {
            var camera = Camera.main;
            if (!camera || !camera.stereoEnabled) return false;
            head = camera.transform;
            left = right = null;
            foreach (var controller in Object.FindObjectsOfType<VRController>())
            {
                if (!controller.isActiveAndEnabled) continue;
                if (controller.node == XRNode.LeftHand)
                {
                    if (left) return false;
                    left = controller.transform;
                }
                if (controller.node == XRNode.RightHand)
                {
                    if (right) return false;
                    right = controller.transform;
                }
            }
            if (!left || !right) return false;
            // Only move a local tracking hierarchy, never a menu or scene root.
            var candidate = head.parent;
            for (int depth = 0; candidate && depth < 3; depth++, candidate = candidate.parent)
            {
                if (!left.IsChildOf(candidate) || !right.IsChildOf(candidate)) continue;
                if (candidate.GetComponentInChildren<Canvas>(true) ||
                    Vector3.Dot(candidate.up, Vector3.up) < .999f ||
                    (candidate.lossyScale - Vector3.one).sqrMagnitude > .001f) return false;
                rig = candidate;
                homePosition = rig.position;
                homeRotation = rig.rotation;
                return true;
            }
            return false;
        }

        internal void Tick(Logger log, bool blocked)
        {
            if (SceneManager.GetActiveScene().name != "MainMenu" ||
                SceneManager.GetSceneByName("GameCore").isLoaded)
            {
                Restore();
                return;
            }
            var l = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            var r = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            l.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool click);
            bool toggle = click && !clickHeld;
            clickHeld = click;
            if (blocked) waitForCenter = true;
            if (waitForCenter) toggle = false;
            if (toggle && !active)
            {
                if (!Bind())
                {
                    log.Warn("M2 movement disabled: no isolated head and controller rig.");
                    return;
                }
                active = true;
                log.Info($"M2 movement enabled on {rig.name}");
                return;
            }
            if (active && (toggle || !rig || !head || !left || !right || !head.IsChildOf(rig) ||
                !left.IsChildOf(rig) || !right.IsChildOf(rig) ||
                !InputDevices.GetDeviceAtXRNode(XRNode.Head).TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) ||
                !tracked))
            {
                Restore();
                return;
            }

            l.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 move);
            r.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 turn);
            if (waitForCenter)
            {
                if (!blocked && move.magnitude < .2f && turn.magnitude < .25f) waitForCenter = false;
                return;
            }
            if (!active) return;
            if (Mathf.Abs(turn.x) < .35f) turned = false;
            if (!turned && Mathf.Abs(turn.x) > .75f)
            {
                turned = true;
                var delta = Quaternion.AngleAxis(30f * Mathf.Sign(turn.x), Vector3.up);
                var pivot = head.position - homePosition;
                displacement = pivot + delta * (displacement - pivot);
                yaw = delta * yaw;
            }
            if (move.magnitude > .2f)
            {
                var forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
                var direction = forward * move.y + Vector3.Cross(Vector3.up, forward) * move.x;
                displacement += Vector3.ClampMagnitude(direction, 1f) * (1.5f * Mathf.Min(Time.unscaledDeltaTime, .05f));
                displacement = Vector3.ClampMagnitude(displacement, 12f);
            }
            rig.SetPositionAndRotation(homePosition + displacement, yaw * homeRotation);
        }

        internal void ToRoom(ref Vector3 position, ref Quaternion rotation)
        {
            if (!active) return;
            // XR samples are relative to the initial tracking orientation.
            var inverse = Quaternion.Inverse(homeRotation);
            var localYaw = inverse * yaw * homeRotation;
            position = inverse * displacement + localYaw * position;
            rotation = localYaw * rotation;
        }

        internal void Restore()
        {
            if (active && rig) rig.SetPositionAndRotation(homePosition, homeRotation);
            active = turned = false;
            displacement = Vector3.zero;
            yaw = Quaternion.identity;
            rig = head = left = right = null;
        }
    }
}
