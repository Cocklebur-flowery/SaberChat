using System;
using System.Collections;
using System.Collections.Generic;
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
        private static readonly ConditionalWeakTable<ModalKeyboard, KeySession> sessions =
            new ConditionalWeakTable<ModalKeyboard, KeySession>();

        private sealed class KeySession
        {
            private readonly List<Tuple<KEYBOARD.KEY, Action<KEYBOARD.KEY>>> saved =
                new List<Tuple<KEYBOARD.KEY, Action<KEYBOARD.KEY>>>();
            private bool hooked;

            internal void Hook(ModalKeyboard modal, KeyboardOverlay overlay)
            {
                Restore();
                if (!IsValid(modal) || !overlay || modal.Keyboard.Keys == null) return;
                foreach (var key in modal.Keyboard.Keys)
                {
                    if (key == null) continue;
                    if (IsBackspaceKey(key))
                    {
                        var original = key.KeyAction;
                        saved.Add(Tuple.Create(key, original));
                        key.KeyAction = pressed =>
                        {
                            if (!IsValid(modal) || !overlay || !overlay.IsChineseActive)
                            {
                                Restore();
                                original?.Invoke(pressed);
                                return;
                            }
                            if (!overlay.HandleBackspace()) original?.Invoke(pressed);
                        };
                    }
                    else if (IsSpaceKey(key))
                    {
                        var original = key.KeyAction;
                        saved.Add(Tuple.Create(key, original));
                        key.KeyAction = pressed =>
                        {
                            if (!IsValid(modal) || !overlay || !overlay.IsChineseActive)
                            {
                                Restore();
                                InvokeOriginal(modal, pressed, original, " ");
                                return;
                            }
                            if (!overlay.HandleSpace()) InvokeOriginal(modal, pressed, original, " ");
                        };
                    }
                    else if (TryGetLetter(key, out char letter))
                    {
                        var original = key.KeyAction;
                        saved.Add(Tuple.Create(key, original));
                        key.KeyAction = pressed =>
                        {
                            if (!IsValid(modal) || !overlay || !overlay.IsChineseActive)
                            {
                                Restore();
                                InvokeOriginal(modal, pressed, original, letter.ToString());
                                return;
                            }
                            overlay.HandleLetter(letter);
                        };
                    }
                }
                hooked = saved.Count > 0;
            }

            internal void Restore()
            {
                if (!hooked && saved.Count == 0) return;
                for (int i = 0; i < saved.Count; i++)
                {
                    var key = saved[i].Item1;
                    if (key != null) key.KeyAction = saved[i].Item2;
                }
                saved.Clear();
                hooked = false;
            }
        }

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
            var patches = Harmony.GetPatchInfo(target)?.Postfixes;
            if (patches != null)
                foreach (var p in patches)
                    if (p.owner == harmony.Id) return;
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
        }

        private static void OnModalEnable(ModalKeyboard __instance)
        {
            if (!__instance) return;
            if (sessions.TryGetValue(__instance, out var existing)) existing.Restore();
            if (!KeyboardSettings.Enabled || !__instance.isActiveAndEnabled)
            {
                var overlay = __instance.GetComponent<KeyboardOverlay>();
                if (overlay) overlay.Hide();
                return;
            }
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
            if (!sessions.TryGetValue(modal, out var session))
            {
                session = new KeySession();
                sessions.Add(modal, session);
            }
            session.Restore();
            var overlay = KeyboardOverlay.Attach(
                root,
                () => Read(modal),
                0,
                value => Apply(modal, value),
                () => IsValid(modal));
            if (overlay)
            {
                overlay.Configure(text.rectTransform, true, chinese =>
                {
                    if (chinese) session.Hook(modal, overlay);
                    else session.Restore();
                });
            }
        }

        private static void InvokeOriginal(ModalKeyboard modal, KEYBOARD.KEY key, Action<KEYBOARD.KEY> original, string fallback)
        {
            if (original != null) { original(key); return; }
            if (!IsActive(modal)) return;
            string piece = key != null && !string.IsNullOrEmpty(key.Value) ? key.Value : fallback;
            if (!string.IsNullOrEmpty(piece)) modal.SetText(Read(modal) + piece);
        }

        private static bool IsBackspaceKey(KEYBOARD.KEY key) =>
            key != null && key.KeyAction != null &&
            string.Equals(key.KeyAction.Method.Name, "Backspace", StringComparison.Ordinal);

        private static bool IsSpaceKey(KEYBOARD.KEY key)
        {
            if (key == null) return false;
            if (key.Value == " ") return true;
            if (string.Equals(key.Name, "SPACE", StringComparison.OrdinalIgnoreCase)) return true;
            return key.KeyAction != null &&
                string.Equals(key.KeyAction.Method.Name, "Space", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryGetLetter(KEYBOARD.KEY key, out char letter)
        {
            letter = '\0';
            if (key == null || key.KeyAction != null) return false;
            string value = key.Value;
            if (string.IsNullOrEmpty(value) || value.Length != 1) return false;
            char ch = value[0];
            if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z'))
            {
                letter = char.ToLowerInvariant(ch);
                return true;
            }
            return false;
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
            var keys = modal.Keyboard.Keys;
            return text && text.isActiveAndEnabled && keys != null && keys.Count > 0;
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
