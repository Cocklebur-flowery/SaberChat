using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SaberChat
{
    internal sealed class PinyinKeyboard
    {
        private const string Keys = "qwertyuiopasdfghjklzxcvbnm";
        private const int Size = 5;
        private readonly Dictionary<string, string> table = new Dictionary<string, string>();
        private readonly Button[] buttons;
        private readonly TMP_Text draft, composition;
        private readonly Action<string> finish;
        private string name, syllable, matches;
        private bool latin;
        private int page;

        internal PinyinKeyboard(GameObject panel, TMP_Text draft, TMP_Text composition, Action<string> finish)
        {
            this.draft = draft;
            this.composition = composition;
            this.finish = finish;
            using (var reader = new StreamReader(typeof(PinyinKeyboard).Assembly.GetManifestResourceStream("SaberChat.Pinyin.txt")))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    int split = line.IndexOf(' ');
                    table.Add(line.Substring(0, split), line.Substring(split + 1));
                }
            }
            buttons = panel.GetComponentsInChildren<Button>(true);
            if (buttons.Length != 38) throw new InvalidOperationException("Unexpected keyboard layout");
            for (int i = 0; i < buttons.Length; i++)
            {
                int key = i;
                buttons[i].onClick.AddListener(() => Press(key));
            }
        }

        internal void Open(string value)
        {
            name = value;
            latin = false;
            Reset();
            Draw();
        }

        private void Reset()
        {
            syllable = "";
            page = 0;
        }

        private void Press(int key)
        {
            if (key == 0) page = Math.Max(0, page - 1);
            else if (key == 6) { if ((page + 1) * Size < matches.Length) page++; }
            else if (key < 6)
            {
                int index = page * Size + key - 1;
                if (index >= matches.Length || name.Length >= 16) return;
                name += matches[index];
                Reset();
            }
            else if (key < 33)
            {
                if (name.Length >= 16) return;
                char letter = Keys[key - 7];
                if (latin) name += letter;
                else if (syllable.Length < 6) syllable += letter;
                page = 0;
            }
            else if (key == 33) { latin = !latin; Reset(); }
            else if (key == 34)
            {
                if (syllable.Length > 0) syllable = syllable.Substring(0, syllable.Length - 1);
                else if (name.Length > 0) name = name.Substring(0, name.Length - 1);
                page = 0;
            }
            else if (key == 35) { name = ""; Reset(); }
            else if (key == 36) { finish(null); return; }
            else if (key == 37 && syllable.Length == 0) { finish(name); return; }
            Draw();
        }

        private void Draw()
        {
            if (!table.TryGetValue(syllable, out matches)) matches = "";
            ChineseText.Set(draft, name + "   " + name.Length + "/16");
            composition.text = latin ? "English" : syllable.Length == 0 ? "Pinyin   /   v = ü" :
                syllable + (matches.Length == 0 ? "   ..." : $"   {page + 1}/{(matches.Length + Size - 1) / Size}");
            for (int i = 0; i < Size; i++)
            {
                int index = page * Size + i;
                var button = buttons[i + 1];
                button.interactable = index < matches.Length;
                ChineseText.Set(button.GetComponentInChildren<TMP_Text>(true),
                    index < matches.Length ? matches[index].ToString() : "-");
            }
            buttons[0].interactable = page > 0;
            buttons[6].interactable = (page + 1) * Size < matches.Length;
            buttons[33].GetComponentInChildren<TMP_Text>(true).text = latin ? "CN" : "EN";
            buttons[37].interactable = syllable.Length == 0;
        }
    }
}
