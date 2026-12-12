using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SaberChat
{
    internal sealed class PlayStatus
    {
        // 1.40.8 stores the current level on the scene installer, including mission levels.
        private static readonly FieldInfo Setup = typeof(GameplayCoreInstaller).GetField(
            "_sceneSetupData", BindingFlags.Instance | BindingFlags.NonPublic);
        private AudioTimeSyncController clock;
        private GameplayCoreSceneSetupData level;
        private uint sequence;

        internal void Clear()
        {
            clock = null;
            level = null;
        }

        private void Bind(Scene scene)
        {
            foreach (var root in scene.GetRootGameObjects())
            {
                if (!clock) clock = root.GetComponentInChildren<AudioTimeSyncController>(true);
                if (level == null)
                {
                    var installer = root.GetComponentInChildren<GameplayCoreInstaller>(true);
                    if (installer) level = Setup?.GetValue(installer) as GameplayCoreSceneSetupData;
                }
                if (clock && level != null) break;
            }
        }

        internal byte[] Snapshot()
        {
            sequence++;
            var scene = SceneManager.GetActiveScene();
            if (scene.name != "GameCore") return Protocol.StatusPacket(sequence, Protocol.Idle);
            if (!clock || level == null) Bind(scene);
            if (!clock || level?.beatmapLevel == null || !clock.isReady ||
                clock.state == AudioTimeSyncController.State.Stopped || !(clock.songLength > 0))
                return Protocol.StatusPacket(sequence, Protocol.Idle);

            string title = level.beatmapLevel.songName ?? "";
            title = title.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            if (title.Length > 32)
            {
                int length = char.IsHighSurrogate(title[30]) ? 30 : 31;
                title = title.Substring(0, length) + "…";
            }
            if (title.Length == 0) title = "Unknown";
            int total = Mathf.Clamp(Mathf.FloorToInt(clock.songLength), 1, ushort.MaxValue);
            int elapsed = Mathf.Clamp(Mathf.FloorToInt(clock.songTime), 0, total);
            byte state = clock.state == AudioTimeSyncController.State.Paused ? Protocol.Paused : Protocol.Playing;
            return Protocol.StatusPacket(sequence, state, (byte)level.beatmapKey.difficulty,
                (ushort)elapsed, (ushort)total, title);
        }

        private static string TimeText(int seconds) => $"{seconds / 60}:{seconds % 60:00}";

        internal static string Format(byte[] data)
        {
            if (data[9] == Protocol.Idle) return "";
            string state = data[9] == Protocol.Paused ? "Paused" : "Playing";
            string difficulty = data[10] == 4 ? "Expert+" : ((BeatmapDifficulty)data[10]).ToString();
            string elapsed = TimeText(BitConverter.ToUInt16(data, 11));
            string total = TimeText(BitConverter.ToUInt16(data, 13));
            return $"\n{Protocol.SongTitle(data)}\n{state}  {difficulty}  {elapsed} / {total}";
        }
    }
}
