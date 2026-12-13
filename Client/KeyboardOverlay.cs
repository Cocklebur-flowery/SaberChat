using System;
using BeatSaberMarkupLanguage;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SaberChat
{
    internal sealed class KeyboardOverlay : MonoBehaviour
    {
        private const float KeyboardWidth = 96f, KeyboardHeight = 66f;
        private const string ButtonBsml = "<horizontal horizontal-fit='PreferredSize' vertical-fit='PreferredSize'><button text='Pinyin' pref-width='18' pref-height='7' /></horizontal>";
        private static readonly Color BackdropColor = new Color(.05f, .09f, .16f, .96f);
        private readonly Vector3[] corners = new Vector3[4];
        private Func<string> read;
        private Action<string> apply;
        private Func<bool> valid;
        private int limit, session;
        private GameObject buttonRoot, panel, host;
        private Rect lastRect;
        private bool bound, hasLayout, buttonFailed;
        private float currentScale = 1f;

        internal static void Attach(RectTransform root, Func<string> read, int limit, Action<string> apply, Func<bool> valid)
        {
            if (!root) return;
            var overlay = root.GetComponent<KeyboardOverlay>();
            if (!KeyboardSettings.Enabled) { if (overlay) overlay.Bind(read, limit, apply, valid); return; }
            if (!overlay) overlay = root.gameObject.AddComponent<KeyboardOverlay>();
            overlay.Bind(read, limit, apply, valid);
        }

        private void Bind(Func<string> read, int limit, Action<string> apply, Func<bool> valid)
        {
            this.read = read; this.limit = limit; this.apply = apply; this.valid = valid;
            bound = true; hasLayout = buttonFailed = false; Close(); Sync();
        }

        private void OnEnable() { hasLayout = buttonFailed = false; Close(); Sync(); }
        private void OnDisable()
        {
            Hide();
            bound = false;
            read = null;
            apply = null;
            valid = null;
        }
        private void Update() => Sync();
        private void OnDestroy() { Hide(); if (buttonRoot) Destroy(buttonRoot); if (panel) Destroy(panel); }
        private bool IsValid() { if (!bound || !this || !gameObject || !isActiveAndEnabled) return false; try { return valid == null || valid(); } catch { return false; } }
        private void Hide() { Close(); if (buttonRoot && buttonRoot.activeSelf) buttonRoot.SetActive(false); }
        private void Close() { session++; if (host) { host.SetActive(false); Destroy(host); host = null; } if (panel && panel.activeSelf) panel.SetActive(false); }
        private void Sync()
        {
            if (!KeyboardSettings.Enabled || !IsValid()) { Hide(); return; }
            var root = transform as RectTransform;
            if (!root) return;
            bool open = panel && panel.activeSelf;
            if (!open) EnsureButton();
            var target = open ? panel : buttonRoot;
            if (!target) return;
            if (!hasLayout || root.rect != lastRect) Layout(root);
            if (!target.activeSelf) target.SetActive(true);
            if (target.transform.GetSiblingIndex() != transform.childCount - 1) target.transform.SetAsLastSibling();
        }

        private void Open()
        {
            var root = transform as RectTransform;
            if (!root || !KeyboardSettings.Enabled || !IsValid()) { Hide(); return; }
            Close(); EnsurePanel();
            int token = ++session;
            Layout(root);
            if (buttonRoot && buttonRoot.activeSelf) buttonRoot.SetActive(false);
            panel.SetActive(true); panel.transform.SetAsLastSibling();
            var rect = CreateChild(panel.transform, "SaberChat Pinyin Host", new Vector2(.5f, .5f), false);
            rect.sizeDelta = new Vector2(KeyboardWidth, KeyboardHeight); rect.localScale = Vector3.one * currentScale;
            host = rect.gameObject;
            try
            {
                var initial = read() ?? "";
                var keyboard = PinyinKeyboard.Create(host, value => Finish(token, value),
                    () => Finish(token, null));
                keyboard.Open(initial, limit);
                SetLayer(rect, gameObject.layer);
            }
            catch (Exception ex) { Close(); Sync(); Debug.LogException(ex); }
        }

        private void Finish(int token, string value)
        {
            if (token != session) return;
            var callback = apply;
            bool ok = value != null && KeyboardSettings.Enabled && IsValid();
            Close(); Sync();
            if (ok && callback != null) callback(value);
        }

        private void EnsureButton()
        {
            if (buttonRoot || buttonFailed || BSMLParser.Instance == null) return;
            var rect = CreateChild(transform, "SaberChat Pinyin Button", new Vector2(1f, 0f), true);
            rect.sizeDelta = new Vector2(18f, 7f);
            try { BSMLParser.Instance.Parse(ButtonBsml, rect.gameObject, this); }
            catch (Exception ex) { buttonFailed = true; Destroy(rect.gameObject); Debug.LogException(ex); return; }
            var button = rect.GetComponentInChildren<Button>(true);
            if (!button) { buttonFailed = true; Destroy(rect.gameObject); return; }
            var label = button.GetComponentInChildren<TMP_Text>(true);
            if (label) label.fontSize = 3.5f;
            button.onClick.AddListener(Open); SetLayer(rect, gameObject.layer);
            buttonRoot = rect.gameObject; hasLayout = false;
        }

        private void EnsurePanel()
        {
            if (panel) return;
            var rect = CreateChild(transform, "SaberChat Pinyin Overlay", new Vector2(.5f, .5f), true);
            Image bg = null;
            if (BSMLParser.Instance != null)
                try { BSMLParser.Instance.Parse("<bg bg='round-rect-panel' />", rect.gameObject, this); bg = rect.GetComponentInChildren<Image>(true); }
                catch (Exception ex) { Debug.LogException(ex); }
            if (!bg) bg = rect.gameObject.AddComponent<Image>();
            if (!bg.material || bg.material == Graphic.defaultGraphicMaterial) { var m = FindNoGlow(); if (m) bg.material = m; }
            if (bg.rectTransform != rect) { bg.rectTransform.anchorMin = Vector2.zero; bg.rectTransform.anchorMax = Vector2.one; bg.rectTransform.offsetMin = bg.rectTransform.offsetMax = Vector2.zero; }
            bg.color = BackdropColor; bg.raycastTarget = true; SetLayer(rect, gameObject.layer);
            panel = rect.gameObject; panel.SetActive(false);
        }
        private void Layout(RectTransform root)
        {
            lastRect = root.rect;
            var bounds = Measure(root, out hasLayout);
            currentScale = Mathf.Clamp(Mathf.Min(Mathf.Max(1f, bounds.width - 6f) / KeyboardWidth, Mathf.Max(1f, bounds.height - 6f) / KeyboardHeight), .72f, 1.05f);
            if (buttonRoot) { buttonRoot.transform.localPosition = new Vector3(bounds.xMax - 1f, bounds.yMax + 1.5f, 0f); buttonRoot.transform.localScale = Vector3.one * Mathf.Clamp(currentScale, .85f, 1f); }
            if (panel) { var r = (RectTransform)panel.transform; r.sizeDelta = new Vector2(Mathf.Max(bounds.width, KeyboardWidth * currentScale + 6f), Mathf.Max(bounds.height, KeyboardHeight * currentScale + 6f)); r.localPosition = new Vector3(bounds.center.x, bounds.center.y, 0f); }
            if (host) host.transform.localScale = Vector3.one * currentScale;
        }
        private Rect Measure(RectTransform root, out bool stable)
        {
            if (root.rect.width >= 20f && root.rect.height >= 15f) { stable = true; return root.rect; }
            Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity), max = -min;
            foreach (var c in root.GetComponentsInChildren<RectTransform>(false))
            {
                if (!c || c == root || (buttonRoot && c.IsChildOf(buttonRoot.transform)) || (panel && c.IsChildOf(panel.transform))) continue;
                var r = c.rect; if (r.width < 1f || r.height < 1f || r.width > 220f || r.height > 220f) continue;
                c.GetWorldCorners(corners);
                for (int i = 0; i < 4; i++) { Vector2 p = root.InverseTransformPoint(corners[i]); min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            }
            stable = max.x - min.x >= 20f && max.y - min.y >= 15f;
            return stable ? Rect.MinMaxRect(min.x, min.y, max.x, max.y) : new Rect(-KeyboardWidth * .5f, -KeyboardHeight * .5f, KeyboardWidth, KeyboardHeight);
        }
        private Material FindNoGlow()
        {
            Material fallback = null;
            foreach (var img in GetComponentsInChildren<Image>(true))
            {
                var mat = img ? img.material : null;
                if (!mat || mat == Graphic.defaultGraphicMaterial) continue;
                if (mat.shader && mat.shader.name.IndexOf("NoGlow", StringComparison.OrdinalIgnoreCase) >= 0) return mat;
                if (!fallback) fallback = mat;
            }
            foreach (var mat in Resources.FindObjectsOfTypeAll<Material>()) if (mat && mat.name == "UINoGlow") return mat;
            return fallback;
        }
        private static RectTransform CreateChild(Transform parent, string name, Vector2 pivot, bool ignore)
        {
            var obj = ignore ? new GameObject(name, typeof(RectTransform), typeof(LayoutElement)) : new GameObject(name, typeof(RectTransform));
            if (ignore) obj.GetComponent<LayoutElement>().ignoreLayout = true;
            var r = (RectTransform)obj.transform; r.SetParent(parent, false); r.anchorMin = r.anchorMax = new Vector2(.5f, .5f); r.pivot = pivot; r.anchoredPosition = Vector2.zero;
            return r;
        }
        private static void SetLayer(Transform root, int layer) { root.gameObject.layer = layer; for (int i = 0; i < root.childCount; i++) SetLayer(root.GetChild(i), layer); }
    }
}
