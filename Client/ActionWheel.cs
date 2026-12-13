using System;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.FloatingScreen;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SaberChat
{
    internal struct StickGesture
    {
        internal const int None = -1, Toggle = -2;
        internal bool Held, Open;
        private bool released, centered;
        private int choice;
        private float start;
        internal int Highlight { get; private set; }

        internal static int Sector(float x, float y)
        {
            if (x * x + y * y < .45f * .45f) return None;
            return ((int)Math.Floor(Math.Atan2(x, y) * 3 / Math.PI + 6.5)) % 6;
        }

        internal int Tick(bool click, float time, float x, float y)
        {
            if (!Held)
            {
                if (!click) return None;
                start = time;
                Held = true;
                Highlight = choice = None;
            }
            if (!Open)
            {
                if (!click) { Held = false; return Toggle; }
                Open = time - start >= .38f;
                return None;
            }
            if (!click) released = true;
            if (released && click) { Held = Open = false; return None; }
            float radius = x * x + y * y;
            if (radius < .25f * .25f)
            {
                centered = true;
                if (Highlight == None && choice == None) return None;
                Held = Open = false;
                return choice;
            }
            if (!centered || !released) return None;
            int index = Sector(x, y);
            if (index != None && index != Highlight)
            {
                choice = None;
                Highlight = index;
            }
            if (radius >= .82f * .82f) choice = index;
            return None;
        }
    }

    internal sealed class ActionWheel : Graphic
    {
        private static readonly string[] Titles = { "Menu", "Mic", "Recenter", "Names", "Models", "Avatar" };
        private static readonly string[] Actions = { "Open menu", "Toggle mic", "Recenter", "Nameplates", "Avatars", "Avatar page" };
        private TMP_Text caption;
        private readonly TMP_Text[] labels = new TMP_Text[6];
        private int selected = -2;
        private Vector3 offset = Vector3.up * .15f + Vector3.forward * .07f;
        private Quaternion orientation = Quaternion.identity;

        internal static ActionWheel Create()
        {
            var screen = FloatingScreen.CreateFloatingScreen(new Vector2(96, 96), false,
                Vector3.zero, Quaternion.identity, 0, true);
            screen.transform.localScale = Vector3.one * .0028f;
            var background = screen.GetComponentInChildren<Image>(true);
            var obj = new GameObject("SaberChat Wheel", typeof(RectTransform), typeof(CanvasRenderer));
            obj.layer = screen.gameObject.layer;
            var rect = (RectTransform)obj.transform;
            rect.SetParent(screen.transform, false);
            rect.sizeDelta = new Vector2(96, 96);
            var wheel = obj.AddComponent<ActionWheel>();
            wheel.raycastTarget = false;
            if (background)
            {
                wheel.material = background.material;
                background.enabled = false;
            }
            for (int i = 0; i < 6; i++)
                wheel.labels[i] = Label(rect, Titles[i], Direction(i * 60) * 33, 3.7f);
            wheel.caption = Label(rect, "", Vector2.zero, 3.3f);
            return wheel;
        }

        private static TMP_Text Label(RectTransform parent, string title, Vector2 position, float size)
        {
            var text = BeatSaberUI.CreateText(parent, title, position, new Vector2(28, 16));
            text.fontSize = size;
            text.alignment = TextAlignmentOptions.Center;
            text.raycastTarget = false;
            return text;
        }

        private static Vector2 Direction(float degrees)
        {
            float a = degrees * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(a), Mathf.Cos(a));
        }

        internal void Open(Transform head, Transform hand, int index)
        {
            var forward = RemotePlayer.HorizontalDirection(hand.position - head.position, head);
            offset = Vector3.up * .15f + forward * .07f;
            orientation = Quaternion.LookRotation(forward, Vector3.up);
            Follow(hand, index);
        }

        internal void Follow(Transform hand, int index)
        {
            var root = transform.parent;
            root.SetPositionAndRotation(hand.position + offset, orientation);
            if (!root.gameObject.activeSelf) root.gameObject.SetActive(true);
            if (selected == index) return;
            selected = index;
            for (int i = 0; i < labels.Length; i++)
            {
                labels[i].color = i == index ? Color.cyan : Color.white;
                labels[i].text = i == index ? "> " + Titles[i] + " <" : Titles[i];
            }
            caption.text = index < 0 ? "SABERCHAT\nB / Y exit" : Actions[index] + "\nFlick";
            SetVerticesDirty();
        }

        internal void Hide() => transform.parent.gameObject.SetActive(false);
        internal void Dispose() => Destroy(transform.parent.gameObject);

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Arc(mesh, 0, 360, 0, 18, new Color32(9, 21, 39, 250));
            for (int i = 0; i < 6; i++)
            {
                float angle = i * 60 - 29;
                bool active = i == selected;
                Arc(mesh, angle, 58, 19, 45, active ? new Color32(0, 103, 143, 255) : new Color32(18, 39, 64, 247));
                Arc(mesh, angle, 58, 45, 46, active ? new Color32(98, 245, 255, 255) : new Color32(54, 108, 148, 255));
            }
        }

        private static void Arc(VertexHelper mesh, float start, float span, float inner, float outer, Color32 color)
        {
            int steps = Mathf.CeilToInt(span / 4);
            for (int i = 0; i <= steps; i++)
            {
                var dir = Direction(start + span * i / steps);
                int n = mesh.currentVertCount;
                mesh.AddVert(dir * inner, color, Vector2.zero);
                mesh.AddVert(dir * outer, color, Vector2.zero);
                if (i == 0) continue;
                mesh.AddTriangle(n - 2, n - 1, n + 1);
                mesh.AddTriangle(n - 2, n + 1, n);
            }
        }
    }
}
