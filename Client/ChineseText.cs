using TMPro;
using UnityEngine;

namespace SaberChat
{
    internal static class ChineseText
    {
        private static TMP_FontAsset font;
        private static bool tried;

        // Never edit the game's shared TMP assets or global fallback list.
        internal static void Bind(TMP_Text text)
        {
            if (!text) return;
            if (!tried)
            {
                tried = true;
                string fonts = System.Environment.GetFolderPath(System.Environment.SpecialFolder.Fonts);
                if (string.IsNullOrEmpty(fonts)) fonts = System.IO.Path.Combine(System.Environment.GetEnvironmentVariable("WINDIR"), "Fonts");
                foreach (var name in new[] { "msyh.ttc", "simhei.ttf", "simsun.ttc" })
                {
                    try
                    {
                        string path = System.IO.Path.Combine(fonts, name);
                        if (!System.IO.File.Exists(path)) continue;
                        var source = new Font(path);
                        if (!source) continue;
                        var candidate = TMP_FontAsset.CreateFontAsset(source);
                        if (!candidate) continue;
                        candidate.TryAddCharacters("中文玩家昵称ABC123", out string missing);
                        Debug.Log("[SaberChat] Font probe " + name + " missing: " + missing);
                        if (candidate.HasCharacter('中'))
                        {
                            font = candidate;
                            Debug.Log("[SaberChat] Chinese font: " + name);
                            break;
                        }
                    }
                    catch (System.Exception ex) { Debug.LogWarning("[SaberChat] " + ex.Message); }
                }
                if (!font) Debug.LogWarning("[SaberChat] No compatible Chinese font available in " + fonts);
            }
            if (font) text.font = font;
        }

        internal static void Set(TMP_Text label, string value)
        {
            foreach (char ch in value)
                if (ch >= 0x2e80) { Bind(label); break; }
            label.text = value;
        }
    }
}
