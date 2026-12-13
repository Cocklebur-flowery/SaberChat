using System;
using System.Collections;
using System.Runtime.CompilerServices;
using BeatSaberMarkupLanguage.Components;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace SaberChat
{
    internal static class BsmlKeyboard
    {
        private const int InitWaitFrames = 5;
        private static readonly ConditionalWeakTable<ModalKeyboard, Coroutine> pending =
            new ConditionalWeakTable<ModalKeyboard, Coroutine>();

        internal static void Install(Harmony harmony)
        {
            if (harmony == null) return;
            var target = AccessTools.Method(typeof(ModalKeyboard), "OnEnable", Type.EmptyTypes);
            var postfix = AccessTools.Method(typeof(BsmlKeyboard), nameof(OnModalEnable));
            if (target == null || postfix == null)
            {
                Debug.LogWarning("[SaberChat] ModalKeyboard.OnEnable not found");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
        }

        private static void OnModalEnable(ModalKeyboard __instance)
        {
            if (!KeyboardSettings.Enabled || !__instance || !__instance.isActiveAndEnabled) return;
            if (pending.TryGetValue(__instance, out var previous))
            {
                if (previous != null) __instance.StopCoroutine(previous);
                pending.Remove(__instance);
            }
            var routine = __instance.StartCoroutine(DeferredAttach(__instance));
            if (routine != null) pending.Add(__instance, routine);
        }

        private static IEnumerator DeferredAttach(ModalKeyboard modal)
        {
            for (int i = 0; i < InitWaitFrames; i++)
            {
                yield return null;
                if (!KeyboardSettings.Enabled || !modal || !modal.isActiveAndEnabled) break;
                if (IsActive(modal))
                {
                    pending.Remove(modal);
                    Attach(modal);
                    yield break;
                }
            }
            if (!ReferenceEquals(modal, null)) pending.Remove(modal);
        }

        private static void Attach(ModalKeyboard modal)
        {
            var root = modal.transform as RectTransform;
            if (!root || !IsValid(modal)) return;
            TMP_Text text = modal.Keyboard.KeyboardText;
            if (HasChinese(text.text)) ChineseText.Bind(text);
            KeyboardOverlay.Attach(
                root,
                () => Read(modal),
                0,
                value => Apply(modal, value),
                () => IsValid(modal));
        }

        private static string Read(ModalKeyboard modal)
        {
            if (!modal || modal.Keyboard == null) return "";
            TMP_Text text = modal.Keyboard.KeyboardText;
            return text ? text.text ?? "" : "";
        }

        private static void Apply(ModalKeyboard modal, string value)
        {
            if (!IsValid(modal)) return;
            string text = value ?? "";
            if (HasChinese(text)) ChineseText.Bind(modal.Keyboard.KeyboardText);
            modal.SetText(text);
        }

        private static bool IsValid(ModalKeyboard modal) => KeyboardSettings.Enabled && IsActive(modal);

        private static bool IsActive(ModalKeyboard modal)
        {
            if (!modal || !modal.isActiveAndEnabled || modal.Keyboard == null) return false;
            TMP_Text text = modal.Keyboard.KeyboardText;
            return text && text.isActiveAndEnabled;
        }

        private static bool HasChinese(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (char ch in text)
                if (ch >= 0x2e80) return true;
            return false;
        }
    }
}
