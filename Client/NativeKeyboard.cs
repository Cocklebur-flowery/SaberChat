using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HMUI;
using TMPro;
using UnityEngine;

namespace SaberChat
{
    internal static class NativeKeyboard
    {
        private static readonly MethodInfo openKeyboard =
            AccessTools.Method(typeof(UIKeyboardManager), "OpenKeyboardFor", new[] { typeof(InputFieldView) });
        private static readonly FieldInfo selectedInput = AccessTools.Field(typeof(UIKeyboardManager), "_selectedInput");
        private static readonly FieldInfo keyboardRoot = AccessTools.Field(typeof(UIKeyboardManager), "_keyboardContainerTransform");
        private static readonly FieldInfo lengthLimit = AccessTools.Field(typeof(InputFieldView), "_textLengthLimit");
        private static readonly FieldInfo useUppercase = AccessTools.Field(typeof(InputFieldView), "_useUppercase");
        private static readonly FieldInfo textView = AccessTools.Field(typeof(InputFieldView), "_textView");
        private static readonly ConditionalWeakTable<TMP_Text, Tuple<TMP_FontAsset, Material>> savedFonts =
            new ConditionalWeakTable<TMP_Text, Tuple<TMP_FontAsset, Material>>();
        private static bool anyFontBound;

        internal static void Install(Harmony harmony)
        {
            if (harmony == null) return;
            if (openKeyboard == null || selectedInput == null || keyboardRoot == null ||
                lengthLimit == null || useUppercase == null || textView == null)
            {
                Debug.LogWarning("[SaberChat] NativeKeyboard disabled: target members not found.");
                return;
            }
            try
            {
                var patches = Harmony.GetPatchInfo(openKeyboard)?.Postfixes;
                if (patches != null)
                    foreach (var p in patches)
                        if (p.owner == harmony.Id) return;
                harmony.Patch(openKeyboard, postfix: new HarmonyMethod(AccessTools.Method(typeof(NativeKeyboard), nameof(OnOpen))));
            }
            catch (Exception ex) { Debug.LogWarning("[SaberChat] NativeKeyboard install failed: " + ex.Message); }
        }

        private static void OnOpen(UIKeyboardManager __instance, InputFieldView __0)
        {
            if (!__instance || !__0 || (!KeyboardSettings.Enabled && !anyFontBound)) return;
            try
            {
                if (!KeyboardSettings.Enabled)
                {
                    if (!HasChinese(__0.text)) RestoreFont(TextOf(__0));
                    return;
                }
                var root = keyboardRoot.GetValue(__instance) as RectTransform;
                if (!Valid(__instance, root, __0)) return;
                SyncFont(TextOf(__0), __0.text);
                KeyboardOverlay.Attach(root, () => Valid(__instance, root, __0) ? (__0.text ?? "") : "",
                    Limit(__0), value => Apply(__instance, root, __0, value), () => Valid(__instance, root, __0));
            }
            catch (Exception ex) { Debug.LogWarning("[SaberChat] NativeKeyboard attach failed: " + ex.Message); }
        }

        private static void Apply(UIKeyboardManager manager, RectTransform root, InputFieldView input, string value)
        {
            if (value == null || !Valid(manager, root, input)) return;
            if ((bool)useUppercase.GetValue(input) && value.Length > 0) value = value.ToUpperInvariant();
            int limit = Limit(input);
            if (limit > 0 && value.Length > limit)
                value = value.Substring(0, char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit);
            SyncFont(TextOf(input), value);
            input.SetText(value);
            input.onValueChanged?.Invoke(input);
        }

        private static bool Valid(UIKeyboardManager manager, RectTransform root, InputFieldView input) =>
            KeyboardSettings.Enabled && manager && manager.isActiveAndEnabled &&
            root && root.gameObject.activeInHierarchy && input && input.isActiveAndEnabled &&
            ReferenceEquals(selectedInput.GetValue(manager), input);

        private static int Limit(InputFieldView input) => Math.Max(0, (int)lengthLimit.GetValue(input));
        private static TextMeshProUGUI TextOf(InputFieldView input) => textView.GetValue(input) as TextMeshProUGUI;

        private static void SyncFont(TMP_Text label, string value)
        {
            if (!label) return;
            if (!HasChinese(value)) { RestoreFont(label); return; }
            var font = label.font;
            var material = label.fontSharedMaterial;
            ChineseText.Bind(label);
            if (label.font != font && !savedFonts.TryGetValue(label, out _))
            {
                savedFonts.Add(label, Tuple.Create(font, material));
                anyFontBound = true;
            }
        }

        private static void RestoreFont(TMP_Text label)
        {
            if (!label || !savedFonts.TryGetValue(label, out var saved)) return;
            if (saved.Item1 && label.font != saved.Item1) label.font = saved.Item1;
            if (saved.Item2 && label.fontSharedMaterial != saved.Item2) label.fontSharedMaterial = saved.Item2;
            savedFonts.Remove(label);
        }

        private static bool HasChinese(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            foreach (char ch in value)
                if (ch >= 0x2e80) return true;
            return false;
        }
    }
}
