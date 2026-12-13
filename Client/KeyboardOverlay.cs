using System;
using BeatSaberMarkupLanguage;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SaberChat
{
    internal sealed class KeyboardOverlay : MonoBehaviour
    {
        private const float BarWidth = 94f, BarHeight = 7.2f;
        private const int PageSize = 5;
        private const int ModeButton = 0, PrevButton = 1, CandidateStart = 2, NextButton = 7, ButtonCount = 8;
        private const string BarBsml =
            "<horizontal spacing='0.5' horizontal-fit='PreferredSize' vertical-fit='PreferredSize'>" +
            "<button text='EN' pref-width='10' pref-height='6' />" +
            "<text text='EN' font-size='3' color='#58E5FF' pref-width='15' pref-height='6' align='Center' />" +
            "<button text='Prev' pref-width='8' pref-height='6' />" +
            "<button text='-' pref-width='9.5' pref-height='6' />" +
            "<button text='-' pref-width='9.5' pref-height='6' />" +
            "<button text='-' pref-width='9.5' pref-height='6' />" +
            "<button text='-' pref-width='9.5' pref-height='6' />" +
            "<button text='-' pref-width='9.5' pref-height='6' />" +
            "<button text='Next' pref-width='8' pref-height='6' />" +
            "</horizontal>";
        private static readonly string[] Empty = new string[0];
        private static readonly Color BackdropColor = new Color(.05f, .09f, .16f, .94f);
        private static readonly Color AccentColor = new Color(.35f, .9f, 1f, 1f);
        private static readonly Color MutedColor = new Color(.75f, .82f, .9f, .85f);

        private readonly Vector3[] corners = new Vector3[4];
        private Func<string> read;
        private Action<string> apply;
        private Func<bool> valid;
        private Action<bool> onModeChanged;
        private RectTransform avoid, trackedKey;
        private GameObject barRoot;
        private Button[] buttons;
        private TMP_Text[] labels;
        private TMP_Text composition;
        private Color defaultModeColor = Color.white;
        private string syllable = "";
        private string[] matches = Empty;
        private int limit, page, lastTextLength = -1, layoutMisses;
        private bool bound, chinese, preferBottom, hasLayout, layoutReady, barFailed, hasLastAvoid;
        private Rect lastRect;
        private Vector3 lastKeyPos, lastAvoidPos;
        private Vector2 lastKeySize;

        internal bool IsChineseActive => chinese && KeyboardSettings.Enabled && IsValid();

        internal static KeyboardOverlay Attach(RectTransform root, Func<string> read, int limit, Action<string> apply, Func<bool> valid)
        {
            if (!root) return null;
            var overlay = root.GetComponent<KeyboardOverlay>();
            if (!KeyboardSettings.Enabled)
            {
                if (overlay) overlay.Bind(read, limit, apply, valid);
                return overlay;
            }
            if (!overlay) overlay = root.gameObject.AddComponent<KeyboardOverlay>();
            overlay.Bind(read, limit, apply, valid);
            return overlay;
        }

        internal void Configure(RectTransform avoidRect, bool bottomPreferred, Action<bool> modeChanged)
        {
            if (onModeChanged != null && !ReferenceEquals(onModeChanged, modeChanged) && chinese)
                SetChinese(false);
            avoid = avoidRect;
            preferBottom = bottomPreferred;
            onModeChanged = modeChanged;
            hasLayout = false;
            layoutMisses = 0;
            Sync();
        }

        internal bool HandleChar(char ch)
        {
            if (!IsChineseActive) return false;
            if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')) return HandleLetter(ch);
            if (ch == ' ') return HandleSpace();
            return false;
        }

        internal bool HandleLetter(char ch)
        {
            if (!IsChineseActive) return false;
            char lower = char.ToLowerInvariant(ch);
            if (lower < 'a' || lower > 'z') return false;
            if (syllable.Length < 6 && CanAppend(CurrentText().Length, 1))
            {
                syllable += lower;
                page = 0;
                Draw();
            }
            return true;
        }

        internal bool HandleSpace()
        {
            if (!IsChineseActive || syllable.Length == 0) return false;
            CommitIndex(page * PageSize);
            return true;
        }

        internal bool HandleBackspace()
        {
            if (!IsChineseActive || syllable.Length == 0) return false;
            syllable = syllable.Substring(0, syllable.Length - 1);
            page = 0;
            Draw();
            return true;
        }

        internal void Hide()
        {
            SetChinese(false);
            if (barRoot && barRoot.activeSelf) barRoot.SetActive(false);
        }

        private void Bind(Func<string> read, int limit, Action<string> apply, Func<bool> valid)
        {
            SetChinese(false);
            this.read = read;
            this.limit = limit;
            this.apply = apply;
            this.valid = valid;
            onModeChanged = null;
            avoid = null;
            preferBottom = false;
            bound = true;
            hasLayout = layoutReady = barFailed = false;
            layoutMisses = 0;
            lastTextLength = -1;
            Draw();
            Sync();
        }

        private void OnEnable()
        {
            SetChinese(false);
            hasLayout = layoutReady = barFailed = false;
            layoutMisses = 0;
            lastTextLength = -1;
            Sync();
        }

        private void OnDisable()
        {
            Hide();
            bound = false;
            read = null;
            apply = null;
            valid = null;
            onModeChanged = null;
            avoid = null;
            trackedKey = null;
        }

        private void Update() => Sync();

        private void OnDestroy()
        {
            Hide();
            bound = false;
            read = null;
            apply = null;
            valid = null;
            onModeChanged = null;
            avoid = null;
            trackedKey = null;
            if (barRoot) Destroy(barRoot);
        }

        private bool IsValid()
        {
            if (!bound || !this || !gameObject || !isActiveAndEnabled) return false;
            try { return valid == null || valid(); }
            catch { return false; }
        }

        private string CurrentText()
        {
            if (read == null) return "";
            try { return read() ?? ""; }
            catch { return ""; }
        }

        private bool CanAppend(int currentLength, int count) => limit <= 0 || currentLength + count <= limit;

        private void ClearComposition()
        {
            syllable = "";
            matches = Empty;
            page = 0;
        }

        private void SetChinese(bool enabled)
        {
            bool changed = chinese != enabled;
            bool hadSyllable = syllable.Length > 0;
            chinese = enabled;
            ClearComposition();
            if (changed || hadSyllable) Draw();
            if (!changed) return;
            var listener = onModeChanged;
            if (listener != null)
            {
                try { listener(enabled); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
        }

        private void Sync()
        {
            if (!KeyboardSettings.Enabled || !IsValid()) { Hide(); return; }
            var root = transform as RectTransform;
            if (!root) return;
            EnsureBar();
            if (!barRoot) return;
            if (!hasLayout || root.rect != lastRect || TrackedChanged(root)) Layout(root);
            if (!layoutReady)
            {
                if (barRoot.activeSelf) barRoot.SetActive(false);
                return;
            }
            if (!barRoot.activeSelf)
            {
                barRoot.SetActive(true);
                Draw();
            }
            else if (chinese)
            {
                int currentLen = CurrentText().Length;
                if (currentLen != lastTextLength) Draw();
            }
            if (barRoot.transform.GetSiblingIndex() != transform.childCount - 1)
                barRoot.transform.SetAsLastSibling();
        }

        private void ToggleMode()
        {
            if (!KeyboardSettings.Enabled || !IsValid()) { Hide(); return; }
            SetChinese(!chinese);
            Draw();
        }

        private void PrevPage()
        {
            if (!IsChineseActive) { Sync(); return; }
            if (page > 0) { page--; Draw(); }
        }

        private void NextPage()
        {
            if (!IsChineseActive) { Sync(); return; }
            RefreshMatches();
            if ((page + 1) * PageSize < matches.Length) { page++; Draw(); }
        }

        private void SelectCandidate(int slot)
        {
            if (!IsChineseActive) { Sync(); return; }
            CommitIndex(page * PageSize + slot);
        }

        private void CommitIndex(int index)
        {
            if (!IsChineseActive) return;
            RefreshMatches();
            if (index < 0 || index >= matches.Length) return;
            string candidate = matches[index];
            string current = CurrentText();
            if (!CanAppend(current.Length, candidate.Length)) return;
            var callback = apply;
            ClearComposition();
            Draw();
            if (callback != null && KeyboardSettings.Enabled && IsValid())
            {
                callback(current + candidate);
                if (IsValid()) Draw();
            }
        }

        private void RefreshMatches()
        {
            if (string.IsNullOrEmpty(syllable)) { matches = Empty; page = 0; return; }
            if (!PinyinKeyboard.LoadTable().TryGetValue(syllable, out matches)) matches = Empty;
            int maxPage = matches.Length == 0 ? 0 : (matches.Length - 1) / PageSize;
            if (page > maxPage) page = maxPage;
        }

        private void Draw()
        {
            if (buttons == null || labels == null || !composition) return;
            int currentLen = IsValid() ? CurrentText().Length : 0;
            lastTextLength = currentLen;
            if (chinese) RefreshMatches();
            else matches = Empty;

            if (labels[ModeButton])
            {
                labels[ModeButton].text = chinese ? "CN" : "EN";
                labels[ModeButton].color = chinese ? AccentColor : defaultModeColor;
            }
            if (!chinese)
            {
                composition.text = "EN";
                composition.color = MutedColor;
            }
            else if (syllable.Length == 0)
            {
                composition.text = "Pinyin";
                composition.color = AccentColor;
            }
            else
            {
                composition.color = AccentColor;
                composition.text = matches.Length == 0
                    ? syllable + " ..."
                    : $"{syllable} {page + 1}/{(matches.Length + PageSize - 1) / PageSize}";
            }

            for (int i = 0; i < PageSize; i++)
            {
                int index = page * PageSize + i;
                int buttonIndex = CandidateStart + i;
                bool has = chinese && index < matches.Length;
                buttons[buttonIndex].interactable = has && CanAppend(currentLen, matches[index].Length);
                if (labels[buttonIndex]) ChineseText.Set(labels[buttonIndex], has ? matches[index] : "-");
            }

            buttons[PrevButton].interactable = chinese && page > 0;
            buttons[NextButton].interactable = chinese && (page + 1) * PageSize < matches.Length;
        }

        private void EnsureBar()
        {
            if (barRoot || barFailed || BSMLParser.Instance == null) return;
            var rect = CreateChild(transform, "SaberChat Pinyin Bar", new Vector2(.5f, .5f), true);
            rect.sizeDelta = new Vector2(BarWidth, BarHeight);

            var bgRect = CreateChild(rect, "Background", new Vector2(.5f, .5f), true);
            bgRect.anchorMin = Vector2.zero;
            bgRect.anchorMax = Vector2.one;
            bgRect.offsetMin = bgRect.offsetMax = Vector2.zero;
            Image bg = null;
            try
            {
                BSMLParser.Instance.Parse("<bg bg='round-rect-panel' />", bgRect.gameObject, this);
                bg = bgRect.GetComponentInChildren<Image>(true);
            }
            catch (Exception ex) { Debug.LogException(ex); }
            if (!bg) bg = bgRect.gameObject.AddComponent<Image>();
            if (!bg.material || bg.material == Graphic.defaultGraphicMaterial)
            {
                var m = FindNoGlow();
                if (m) bg.material = m;
            }
            if (bg.rectTransform != bgRect)
            {
                bg.rectTransform.anchorMin = Vector2.zero;
                bg.rectTransform.anchorMax = Vector2.one;
                bg.rectTransform.offsetMin = bg.rectTransform.offsetMax = Vector2.zero;
            }
            bg.color = BackdropColor;
            bg.raycastTarget = true;

            var content = CreateChild(rect, "Content", new Vector2(.5f, .5f), false);
            content.sizeDelta = new Vector2(BarWidth, BarHeight);
            try { BSMLParser.Instance.Parse(BarBsml, content.gameObject, this); }
            catch (Exception ex) { barFailed = true; Destroy(rect.gameObject); Debug.LogException(ex); return; }

            var parsedButtons = content.GetComponentsInChildren<Button>(true);
            if (parsedButtons.Length != ButtonCount) { barFailed = true; Destroy(rect.gameObject); return; }

            TMP_Text parsedComposition = null;
            foreach (var text in content.GetComponentsInChildren<TMP_Text>(true))
            {
                if (!text || IsUnderButton(text.transform, content)) continue;
                parsedComposition = text;
                break;
            }
            if (!parsedComposition) { barFailed = true; Destroy(rect.gameObject); return; }

            buttons = parsedButtons;
            labels = new TMP_Text[ButtonCount];
            for (int i = 0; i < ButtonCount; i++)
            {
                labels[i] = buttons[i].GetComponentInChildren<TMP_Text>(true);
                if (labels[i])
                {
                    labels[i].richText = false;
                    labels[i].enableWordWrapping = false;
                    labels[i].fontSize = i >= CandidateStart && i < NextButton ? 3.4f : 3.1f;
                }
            }
            if (labels[PrevButton]) labels[PrevButton].text = "<";
            if (labels[NextButton]) labels[NextButton].text = ">";
            if (labels[ModeButton]) defaultModeColor = labels[ModeButton].color;

            composition = parsedComposition;
            composition.richText = false;
            composition.enableWordWrapping = false;
            composition.overflowMode = TextOverflowModes.Ellipsis;
            composition.raycastTarget = false;

            buttons[ModeButton].onClick.AddListener(ToggleMode);
            buttons[PrevButton].onClick.AddListener(PrevPage);
            buttons[NextButton].onClick.AddListener(NextPage);
            for (int i = 0; i < PageSize; i++)
            {
                int slot = i;
                buttons[CandidateStart + i].onClick.AddListener(() => SelectCandidate(slot));
            }

            SetLayer(rect, gameObject.layer);
            barRoot = rect.gameObject;
            barRoot.SetActive(false);
            hasLayout = layoutReady = false;
            Draw();
        }

        private void Layout(RectTransform root)
        {
            if (Mathf.Abs(root.lossyScale.x) < 1e-4f || Mathf.Abs(root.lossyScale.y) < 1e-4f)
            {
                hasLayout = false;
                return;
            }

            bool hasContainer = root.rect.width >= 20f && root.rect.height >= 15f;
            bool hasKeys = MeasureKeys(root, out Rect keysBounds, out float z, out RectTransform sample);
            if (!hasKeys)
            {
                layoutMisses++;
                if (layoutMisses < 5) { hasLayout = layoutReady = false; return; }
                keysBounds = hasContainer ? root.rect : new Rect(-BarWidth * .5f, -20f, BarWidth, 40f);
                z = 0f;
            }
            else layoutMisses = 0;

            Rect container = hasContainer ? root.rect : keysBounds;
            bool hasAvoid = MeasureAvoid(root, keysBounds, out Rect avoidBounds);

            float maxW = hasContainer ? Mathf.Min(keysBounds.width, container.width - 1f) : keysBounds.width;
            if (maxW < 20f) maxW = keysBounds.width;
            float idealScale = Mathf.Clamp(maxW / BarWidth, 0.45f, 1.05f);

            EvaluateSide(true, idealScale, keysBounds, hasContainer, container, hasAvoid, avoidBounds,
                out float topX, out float topY, out bool topFits, out bool topHits);
            EvaluateSide(false, idealScale, keysBounds, hasContainer, container, hasAvoid, avoidBounds,
                out float botX, out float botY, out bool botFits, out bool botHits);

            float x, y, scale = idealScale;
            bool topGood = topFits && !topHits;
            bool botGood = botFits && !botHits;

            if (topGood && botGood)
            {
                bool useBottom = preferBottom;
                x = useBottom ? botX : topX;
                y = useBottom ? botY : topY;
            }
            else if (topGood) { x = topX; y = topY; }
            else if (botGood) { x = botX; y = botY; }
            else if (TryFitInside(keysBounds, hasContainer, container, hasAvoid, avoidBounds, idealScale,
                out float fitX, out float fitY, out float fitScale))
            {
                x = fitX; y = fitY; scale = fitScale;
            }
            else
            {
                float topRoom = container.yMax - keysBounds.yMax;
                float botRoom = keysBounds.yMin - container.yMin;
                bool useBottom;
                if (!topHits && !botHits) useBottom = preferBottom || botRoom > topRoom;
                else if (!botHits) useBottom = true;
                else if (!topHits) useBottom = false;
                else useBottom = preferBottom;
                x = useBottom ? botX : topX;
                y = useBottom ? botY : topY;
            }

            var barRect = (RectTransform)barRoot.transform;
            barRect.sizeDelta = new Vector2(BarWidth, BarHeight);
            barRect.localPosition = new Vector3(x, y, z);
            barRect.localScale = Vector3.one * scale;

            lastRect = root.rect;
            trackedKey = sample;
            if (trackedKey)
            {
                lastKeyPos = root.InverseTransformPoint(trackedKey.position);
                lastKeySize = trackedKey.rect.size;
            }
            hasLastAvoid = avoid && avoid.gameObject.activeInHierarchy;
            if (hasLastAvoid) lastAvoidPos = root.InverseTransformPoint(avoid.position);
            hasLayout = hasKeys;
            layoutReady = true;
        }

        private bool TryFitInside(Rect keysBounds, bool hasContainer, Rect container, bool hasAvoid, Rect avoidBounds,
            float idealScale, out float x, out float y, out float scale)
        {
            x = y = 0f;
            scale = idealScale;
            if (!hasContainer) return false;
            float minScale = Mathf.Max(0.45f, idealScale * 0.65f);
            float topRoom = container.yMax - keysBounds.yMax;
            float botRoom = keysBounds.yMin - container.yMin;

            bool topOk = TryScaleSide(true, topRoom, minScale, idealScale, keysBounds, container, hasAvoid, avoidBounds,
                out float topX, out float topY, out float topScale);
            bool botOk = TryScaleSide(false, botRoom, minScale, idealScale, keysBounds, container, hasAvoid, avoidBounds,
                out float botX, out float botY, out float botScale);

            if (!topOk && !botOk) return false;
            bool useBottom = botOk && (!topOk || preferBottom || botScale > topScale + 0.05f);
            x = useBottom ? botX : topX;
            y = useBottom ? botY : topY;
            scale = useBottom ? botScale : topScale;
            return true;
        }

        private static bool TryScaleSide(bool top, float room, float minScale, float idealScale, Rect keysBounds,
            Rect container, bool hasAvoid, Rect avoidBounds, out float x, out float y, out float scale)
        {
            x = y = 0f;
            scale = 0f;
            if (room < BarHeight * minScale + 0.25f) return false;
            scale = Mathf.Clamp((room - 0.25f) / BarHeight, minScale, idealScale);
            EvaluateSide(top, scale, keysBounds, true, container, hasAvoid, avoidBounds,
                out x, out y, out bool fits, out bool hits);
            return fits && !hits;
        }

        private static void EvaluateSide(bool top, float scale, Rect keysBounds, bool hasContainer, Rect container,
            bool hasAvoid, Rect avoidBounds, out float x, out float y, out bool fitsContainer, out bool hitsAvoid)
        {
            float barW = BarWidth * scale;
            float barH = BarHeight * scale;
            float gap = 0.8f * scale;
            float room = hasContainer ? (top ? container.yMax - keysBounds.yMax : keysBounds.yMin - container.yMin) : float.PositiveInfinity;
            if (hasContainer && room >= barH && room < barH + gap)
                gap = Mathf.Max(0.2f * scale, (room - barH) * 0.5f);

            x = keysBounds.center.x;
            if (hasContainer && container.width >= barW)
                x = Mathf.Clamp(x, container.xMin + barW * 0.5f, container.xMax - barW * 0.5f);
            y = top ? keysBounds.yMax + gap + barH * 0.5f : keysBounds.yMin - gap - barH * 0.5f;

            var rect = new Rect(x - barW * 0.5f, y - barH * 0.5f, barW, barH);
            fitsContainer = !hasContainer || (rect.yMin >= container.yMin - 0.1f && rect.yMax <= container.yMax + 0.1f);
            hitsAvoid = hasAvoid && Overlaps(rect, avoidBounds, 1.0f);
        }

        private bool MeasureKeys(RectTransform root, out Rect bounds, out float z, out RectTransform sample)
        {
            Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 max = -min;
            float minZ = float.PositiveInfinity;
            sample = null;
            foreach (var button in root.GetComponentsInChildren<Button>(false))
            {
                if (!button || (barRoot && button.transform.IsChildOf(barRoot.transform))) continue;
                var rect = button.transform as RectTransform;
                if (!rect || rect == root) continue;
                var r = rect.rect;
                if (r.width < 0.5f || r.height < 0.5f || r.width > 120f || r.height > 40f) continue;
                rect.GetWorldCorners(corners);
                for (int i = 0; i < 4; i++)
                {
                    Vector3 p = root.InverseTransformPoint(corners[i]);
                    if (p.x < min.x) min.x = p.x;
                    if (p.y < min.y) min.y = p.y;
                    if (p.x > max.x) max.x = p.x;
                    if (p.y > max.y) max.y = p.y;
                    if (p.z < minZ) minZ = p.z;
                }
                if (!sample) sample = rect;
            }
            bool ok = max.x - min.x >= 20f && max.y - min.y >= 10f;
            bounds = ok ? Rect.MinMaxRect(min.x, min.y, max.x, max.y) : default(Rect);
            z = ok && Mathf.Abs(minZ) < 5f ? Mathf.Min(0f, minZ) : 0f;
            return ok;
        }

        private bool MeasureAvoid(RectTransform root, Rect keysBounds, out Rect bounds)
        {
            bounds = default(Rect);
            if (!avoid || !avoid.gameObject.activeInHierarchy) return false;
            avoid.GetWorldCorners(corners);
            Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 max = -min;
            for (int i = 0; i < 4; i++)
            {
                Vector3 p = root.InverseTransformPoint(corners[i]);
                if (p.x < min.x) min.x = p.x;
                if (p.y < min.y) min.y = p.y;
                if (p.x > max.x) max.x = p.x;
                if (p.y > max.y) max.y = p.y;
            }
            if (float.IsInfinity(min.x) || float.IsNaN(min.x)) return false;
            if (max.y - min.y < 6f) { float cy = (min.y + max.y) * 0.5f; min.y = cy - 4f; max.y = cy + 4f; }
            if (max.x - min.x < 10f) { float cx = (min.x + max.x) * 0.5f; min.x = cx - keysBounds.width * 0.5f; max.x = cx + keysBounds.width * 0.5f; }
            if (min.y < keysBounds.yMin && max.y > keysBounds.yMax) return false;
            bounds = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            return true;
        }

        private bool TrackedChanged(RectTransform root)
        {
            if (Mathf.Abs(root.lossyScale.x) < 1e-4f || Mathf.Abs(root.lossyScale.y) < 1e-4f) return false;
            if (trackedKey)
            {
                if (!trackedKey.gameObject.activeInHierarchy) return true;
                if ((root.InverseTransformPoint(trackedKey.position) - lastKeyPos).sqrMagnitude > 0.01f) return true;
                if ((trackedKey.rect.size - lastKeySize).sqrMagnitude > 0.01f) return true;
            }
            bool avoidNow = avoid && avoid.gameObject.activeInHierarchy;
            if (avoidNow != hasLastAvoid) return true;
            if (avoidNow && (root.InverseTransformPoint(avoid.position) - lastAvoidPos).sqrMagnitude > 0.01f) return true;
            return false;
        }

        private static bool Overlaps(Rect a, Rect b, float pad) =>
            a.xMin < b.xMax + pad && a.xMax > b.xMin - pad &&
            a.yMin < b.yMax + pad && a.yMax > b.yMin - pad;

        private static bool IsUnderButton(Transform target, Transform stop)
        {
            for (var t = target; t && t != stop; t = t.parent)
                if (t.GetComponent<Button>()) return true;
            return false;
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
            var r = (RectTransform)obj.transform;
            r.SetParent(parent, false);
            r.anchorMin = r.anchorMax = new Vector2(.5f, .5f);
            r.pivot = pivot;
            r.anchoredPosition = Vector2.zero;
            return r;
        }

        private static void SetLayer(Transform root, int layer)
        {
            root.gameObject.layer = layer;
            for (int i = 0; i < root.childCount; i++) SetLayer(root.GetChild(i), layer);
        }
    }
}
