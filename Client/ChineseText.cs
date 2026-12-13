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
                foreach (var name in new[] { "Microsoft YaHei", "SimHei", "SimSun" })
                {
                    try
                    {
                        var source = Font.CreateDynamicFontFromOSFont(name, 48);
                        if (!source || !source.HasCharacter('中')) continue;
                        var candidate = TMP_FontAsset.CreateFontAsset(source);
                        if (candidate && candidate.TryAddCharacters("中文玩家昵称ABC123"))
                        {
                            font = candidate;
                            Debug.Log("[SaberChat] Chinese font: " + name);
                            break;
                        }
                    }
                    catch (System.Exception ex) { Debug.LogWarning("[SaberChat] " + ex.Message); }
                }
                if (!font) Debug.LogWarning("[SaberChat] No compatible Chinese font available.");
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
