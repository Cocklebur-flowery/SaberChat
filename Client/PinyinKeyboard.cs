using System;
using System.Collections.Generic;
using System.IO;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SaberChat
{
    internal sealed class PinyinKeyboard
    {
        internal const string ResourceName = "SaberChat.PinyinKeyboard.bsml";
        private const string Digits = "1234567890";
        private const string Keys = "qwertyuiopasdfghjklzxcvbnm";
        private const int PageSize = 5;
        private const int PrevKey = 0;
        private const int CandidateStart = 1;
        private const int NextKey = 6;
        private const int DigitStart = 7;
        private const int TopLetterStart = 17;
        private const int CapsKey = 36;
        private const int BottomLetterStart = 37;
        private const int DeleteKey = 44;
        private const int ModeKey = 45;
        private const int SpaceKey = 46;
        private const int ClearKey = 47;
        private const int CancelKey = 48;
        private const int OkKey = 49;
        private const int ButtonCount = 50;
        private static readonly string[] Empty = new string[0];
        private static Dictionary<string, string[]> table;

        [UIObject("pinyin-keyboard")] private GameObject root = null;
        [UIComponent("draft")] private TMP_Text draft = null;
        [UIComponent("composition")] private TMP_Text composition = null;

        private readonly Action<string> defaultSubmit;
        private readonly Action defaultCancel;
        private Action<string> activeSubmit;
        private Action activeCancel;
        private Button[] buttons;
        private TMP_Text[] labels;
        private string original = "";
        private string text = "";
        private string syllable = "";
        private string[] matches = Empty;
        private int maxLength;
        private bool latin;
        private bool uppercase;
        private int page;

        internal GameObject Root => root;
        internal string Text => text;

        private PinyinKeyboard(Action<string> onSubmit, Action onCancel)
        {
            defaultSubmit = onSubmit;
            defaultCancel = onCancel;
        }

        internal static PinyinKeyboard Create(GameObject parent, Action<string> onSubmit = null, Action onCancel = null)
        {
            if (!parent) throw new ArgumentNullException(nameof(parent));
            var keyboard = new PinyinKeyboard(onSubmit, onCancel);
            var content = Utilities.GetResourceContent(typeof(PinyinKeyboard).Assembly, ResourceName);
            BSMLParser.Instance.Parse(content, parent, keyboard);
            keyboard.Bind();
            keyboard.Open("", 0);
            return keyboard;
        }

        internal void Open(string initialText = "", int maxLength = 0)
        {
            Open(initialText, maxLength, defaultSubmit, defaultCancel);
        }

        internal void Open(string initialText, int maxLength, Action<string> onSubmit, Action onCancel = null)
        {
            original = initialText ?? "";
            text = original;
            this.maxLength = maxLength;
            activeSubmit = onSubmit;
            activeCancel = onCancel;
            latin = false;
            uppercase = false;
            Reset();
            Draw();
        }

        internal static string DeleteLast(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            int length = value.Length;
            if (length >= 2 && char.IsSurrogatePair(value, length - 2))
                return value.Substring(0, length - 2);
            return value.Substring(0, length - 1);
        }

        private void Bind()
        {
            LoadTable();
            if (!root || !draft || !composition)
                throw new InvalidOperationException("Unexpected keyboard layout");
            buttons = root.GetComponentsInChildren<Button>(true);
            if (buttons.Length != ButtonCount)
                throw new InvalidOperationException("Unexpected keyboard layout");
            labels = new TMP_Text[buttons.Length];
            for (int i = 0; i < buttons.Length; i++)
            {
                int key = i;
                labels[i] = buttons[i].GetComponentInChildren<TMP_Text>(true);
                buttons[i].onClick.AddListener(() => Press(key));
            }
        }

        internal static Dictionary<string, string[]> LoadTable()
        {
            if (table != null) return table;
            var loaded = new Dictionary<string, string[]>();
            using (var stream = typeof(PinyinKeyboard).Assembly.GetManifestResourceStream("SaberChat.Pinyin.txt"))
            {
                if (stream == null) throw new InvalidOperationException("Missing resource SaberChat.Pinyin.txt");
                using (var reader = new StreamReader(stream))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        int split = line.IndexOf(' ');
                        if (split <= 0) continue;
                        loaded[line.Substring(0, split)] = SplitGlyphs(line.Substring(split + 1));
                    }
                }
            }
            table = loaded;
            return table;
        }

        private static string[] SplitGlyphs(string chars)
        {
            var list = new List<string>(chars.Length);
            for (int i = 0; i < chars.Length; i++)
            {
                if (i + 1 < chars.Length && char.IsSurrogatePair(chars, i))
                {
                    list.Add(chars.Substring(i, 2));
                    i++;
                }
                else list.Add(chars[i].ToString());
            }
            return list.ToArray();
        }

        private static int LetterIndex(int key)
        {
            if (key >= TopLetterStart && key < CapsKey) return key - TopLetterStart;
            if (key >= BottomLetterStart && key < DeleteKey) return 19 + (key - BottomLetterStart);
            return -1;
        }

        private bool CanAppend(int count) => maxLength <= 0 || text.Length + count <= maxLength;

        private void Reset()
        {
            syllable = "";
            page = 0;
        }

        private void Press(int key)
        {
            if (key == PrevKey) page = Math.Max(0, page - 1);
            else if (key == NextKey) { if ((page + 1) * PageSize < matches.Length) page++; }
            else if (key >= CandidateStart && key < NextKey)
            {
                int index = page * PageSize + key - CandidateStart;
                if (index >= matches.Length || !CanAppend(matches[index].Length)) return;
                text += matches[index];
                Reset();
            }
            else if (key >= DigitStart && key < TopLetterStart)
            {
                if (syllable.Length > 0 || !CanAppend(1)) return;
                text += Digits[key - DigitStart];
            }
            else if (key == CapsKey)
            {
                if (!latin) return;
                uppercase = !uppercase;
            }
            else if (LetterIndex(key) >= 0)
            {
                char letter = Keys[LetterIndex(key)];
                if (latin)
                {
                    if (!CanAppend(1)) return;
                    text += uppercase ? char.ToUpperInvariant(letter) : letter;
                }
                else
                {
                    if (!CanAppend(1) || syllable.Length >= 6) return;
                    syllable += letter;
                }
                page = 0;
            }
            else if (key == DeleteKey)
            {
                if (syllable.Length > 0) syllable = syllable.Substring(0, syllable.Length - 1);
                else if (text.Length > 0) text = DeleteLast(text);
                page = 0;
            }
            else if (key == ModeKey)
            {
                latin = !latin;
                Reset();
            }
            else if (key == SpaceKey)
            {
                if (syllable.Length > 0)
                {
                    int index = page * PageSize;
                    if (index >= matches.Length || !CanAppend(matches[index].Length)) return;
                    text += matches[index];
                    Reset();
                }
                else
                {
                    if (!CanAppend(1)) return;
                    text += ' ';
                }
            }
            else if (key == ClearKey)
            {
                text = "";
                Reset();
            }
            else if (key == CancelKey)
            {
                text = original;
                Reset();
                Draw();
                activeCancel?.Invoke();
                return;
            }
            else if (key == OkKey)
            {
                if (syllable.Length > 0) return;
                original = text;
                activeSubmit?.Invoke(text);
                return;
            }
            Draw();
        }

        private void Draw()
        {
            if (!LoadTable().TryGetValue(syllable, out matches)) matches = Empty;
            ChineseText.Set(draft, maxLength > 0 ? text + "   " + text.Length + "/" + maxLength : text);
            composition.text = latin
                ? (uppercase ? "English   /   CAPS" : "English")
                : syllable.Length == 0
                    ? "Pinyin   /   v = ü"
                    : syllable + (matches.Length == 0 ? "   ..." : $"   {page + 1}/{(matches.Length + PageSize - 1) / PageSize}");

            for (int i = 0; i < PageSize; i++)
            {
                int index = page * PageSize + i;
                int key = CandidateStart + i;
                bool has = index < matches.Length;
                buttons[key].interactable = has && CanAppend(matches[index].Length);
                if (labels[key]) ChineseText.Set(labels[key], has ? matches[index] : "-");
            }

            buttons[PrevKey].interactable = page > 0;
            buttons[NextKey].interactable = (page + 1) * PageSize < matches.Length;

            bool canInsertSingle = syllable.Length == 0 && CanAppend(1);
            for (int i = 0; i < Digits.Length; i++)
                buttons[DigitStart + i].interactable = canInsertSingle;

            bool showUpper = !latin || uppercase;
            bool canTypeLetter = latin ? CanAppend(1) : (CanAppend(1) && syllable.Length < 6);
            for (int key = TopLetterStart; key < DeleteKey; key++)
            {
                int index = LetterIndex(key);
                if (index < 0) continue;
                char ch = Keys[index];
                if (showUpper) ch = char.ToUpperInvariant(ch);
                if (labels[key]) labels[key].text = ch.ToString();
                buttons[key].interactable = canTypeLetter;
            }

            buttons[CapsKey].interactable = latin;
            if (labels[CapsKey]) labels[CapsKey].text = uppercase ? "abc" : "ABC";
            buttons[DeleteKey].interactable = syllable.Length > 0 || text.Length > 0;
            if (labels[ModeKey]) labels[ModeKey].text = latin ? "CN" : "EN";

            int firstCandidate = page * PageSize;
            bool spaceCommits = syllable.Length > 0 && firstCandidate < matches.Length && CanAppend(matches[firstCandidate].Length);
            buttons[SpaceKey].interactable = syllable.Length == 0 ? CanAppend(1) : spaceCommits;
            buttons[ClearKey].interactable = syllable.Length > 0 || text.Length > 0;
            buttons[OkKey].interactable = syllable.Length == 0;
        }
    }
}
