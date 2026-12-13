using System;
using TMPro;
using UnityEngine;

namespace SaberChat
{
    internal sealed class RemotePlayer
    {
        internal readonly GameObject Root;
        internal float Last { get; private set; }
        internal string DisplayName { get; private set; }

        private readonly byte slot;
        private readonly Transform[] parts = new Transform[3];
        private readonly Vector3[] positions = new Vector3[3];
        private readonly Quaternion[] rotations = new Quaternion[3];
        private readonly float[] visibility = new float[3];
        private readonly float[] lastTracked = new float[3];
        private readonly TextMeshPro label;
        private uint statusSequence;
        private float statusExpires;
        private string song = "";
        private bool showSong;
        private uint sequence;
        private bool received;

        internal RemotePlayer(Transform parent, byte id, string name)
        {
            slot = id;
            Root = new GameObject($"SaberChat Player {id}");
            Root.transform.SetParent(parent, false);
            var properties = new MaterialPropertyBlock();
            for (int i = 0; i < parts.Length; i++)
            {
                var obj = GameObject.CreatePrimitive(i == 0 ? PrimitiveType.Sphere : PrimitiveType.Cube);
                obj.name = i == 0 ? "Head" : i == 1 ? "LeftHand" : "RightHand";
                obj.GetComponent<Collider>().enabled = false;
                obj.transform.SetParent(Root.transform, false);
                properties.SetColor("_Color", i == 0 ? Color.white : i == 1 ?
                    new Color(1f, .14f, .24f) : new Color(.1f, .63f, 1f));
                obj.GetComponent<Renderer>().SetPropertyBlock(properties);
                obj.SetActive(false);
                parts[i] = obj.transform;
                lastTracked[i] = float.NegativeInfinity;
            }
            label = Label(Root.transform);
            Rename(name);
        }

        internal static TextMeshPro Label(Transform parent)
        {
            var obj = new GameObject("SaberChat Label", typeof(RectTransform));
            obj.transform.SetParent(parent, false);
            var text = obj.AddComponent<TextMeshPro>();
            text.richText = false;
            text.alignment = TextAlignmentOptions.Center;
            text.fontSize = 3.6f;
            text.rectTransform.sizeDelta = new Vector2(8f, 1f);
            text.transform.localScale = Vector3.one * .16f;
            text.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            obj.SetActive(false);
            return text;
        }

        internal static Vector3 HorizontalForward(Transform head)
        {
            if (head)
            {
                var forward = head.forward;
                forward.y = 0f;
                if (forward.sqrMagnitude >= 1e-4f) return forward.normalized;
                var up = head.forward.y > 0f ? -head.up : head.up;
                up.y = 0f;
                if (up.sqrMagnitude >= 1e-4f) return up.normalized;
            }
            return Vector3.forward;
        }

        internal static Vector3 HorizontalDirection(Vector3 vector, Transform fallback)
        {
            vector.y = 0f;
            return vector.sqrMagnitude >= 1e-4f ? vector.normalized : HorizontalForward(fallback);
        }

        internal void Rename(string name)
        {
            DisplayName = string.IsNullOrEmpty(name) ? $"Player {slot}" : $"{name} #{slot}";
            ChineseText.Set(label, DisplayName + (showSong ? song : ""));
        }

        internal void SetStatus(byte[] data, float now)
        {
            uint current = BitConverter.ToUInt32(data, 5);
            if (statusExpires > now && unchecked((int)(current - statusSequence)) <= 0) return;
            statusSequence = current;
            statusExpires = now + 3f;
            song = PlayStatus.Format(data);
            if (showSong) ChineseText.Set(label, DisplayName + song);
        }

        internal void Apply(byte[] data, float now, Vector3 offset)
        {
            uint current = BitConverter.ToUInt32(data, 6);
            if (received && unchecked((int)(current - sequence)) <= 0) return;
            received = true;
            sequence = current;
            Last = now;
            for (int i = 0; i < parts.Length; i++)
            {
                if ((data[5] & (1 << i)) == 0) continue;
                int k = 10 + i * 28;
                float F(int index) => BitConverter.ToSingle(data, k + 4 * index);
                positions[i] = new Vector3(F(0), F(1), F(2)) + offset;
                rotations[i] = new Quaternion(F(3), F(4), F(5), F(6));
                lastTracked[i] = now;
            }
        }

        internal void Render(Camera camera, float now, bool models, bool names)
        {
            float blend = 1f - Mathf.Exp(-24f * Time.unscaledDeltaTime);
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                // Hold through short tracking gaps, then shrink until hidden.
                float target = now - lastTracked[i] <= .15f ? 1f : 0f;
                visibility[i] = Mathf.MoveTowards(visibility[i], target, Time.unscaledDeltaTime * 7f);
                if (!models || visibility[i] == 0)
                {
                    if (part.gameObject.activeSelf) part.gameObject.SetActive(false);
                    continue;
                }
                bool snap = !part.gameObject.activeSelf || (part.localPosition - positions[i]).sqrMagnitude > 4f;
                part.localPosition = snap ? positions[i] : Vector3.Lerp(part.localPosition, positions[i], blend);
                part.localRotation = snap ? rotations[i] : Quaternion.Slerp(part.localRotation, rotations[i], blend);
                part.localScale = visibility[i] * (i == 0 ? new Vector3(.22f, .24f, .2f) : new Vector3(.08f, .08f, .16f));
                if (!part.gameObject.activeSelf) part.gameObject.SetActive(true);
            }
            bool inLobby = song.Length > 0 && now < statusExpires &&
                UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "MainMenu";
            if (showSong != inLobby)
            {
                showSong = inLobby;
                ChineseText.Set(label, DisplayName + (showSong ? song : ""));
                label.rectTransform.sizeDelta = showSong ? new Vector2(13f, 2f) : new Vector2(8f, 1f);
            }
            bool show = names && camera && visibility[0] > .5f;
            if (show)
            {
                var position = parts[0].position + Vector3.up * (showSong ? .34f : .25f);
                var forward = HorizontalDirection(position - camera.transform.position, camera.transform);
                label.transform.SetPositionAndRotation(position, Quaternion.LookRotation(forward, Vector3.up));
            }
            if (show != label.gameObject.activeSelf) label.gameObject.SetActive(show);
        }
    }
}
