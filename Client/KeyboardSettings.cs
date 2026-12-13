using System.Runtime.CompilerServices;
using IPA.Config;
using IPA.Config.Stores;

[assembly: InternalsVisibleTo(GeneratedStore.AssemblyVisibilityTarget)]

namespace SaberChat
{
    internal class KeyboardConfig
    {
        public virtual bool PinyinKeyboardEnabled { get; set; } = true;
    }

    internal static class KeyboardSettings
    {
        private static KeyboardConfig store;
        private static bool enabled = true;

        internal static void Initialize(Config config)
        {
            if (config == null) return;
            store = GeneratedStore.Generated<KeyboardConfig>(config);
            enabled = store.PinyinKeyboardEnabled;
        }

        internal static bool Enabled
        {
            get => store != null ? store.PinyinKeyboardEnabled : enabled;
            set
            {
                enabled = value;
                if (store != null) store.PinyinKeyboardEnabled = value;
            }
        }
    }
}
