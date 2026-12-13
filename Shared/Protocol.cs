using System;
using System.Text;

namespace SaberChat
{
    // Little endian: SC, version, kind, slot, tracking mask, uint sequence, 3 x (xyz, xyzw).
    internal static class Protocol
    {
        internal const byte Join = 1, Welcome = 2, Pose = 3, Leave = 4, Name = 5;
        // VoiceReady opts in to reception. Voice carries a uint sequence then one mono Opus frame.
        internal const byte VoiceReady = 6, Voice = 7;
        internal const byte StatusReady = 8, Status = 9;
        internal const byte Idle = 0, Playing = 1, Paused = 2;
        internal const int AudioHeader = 9, MaxAudio = 400;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        // Status: sequence (uint), state, then difficulty, elapsed and total seconds (ushort), UTF-8 title.
        internal static byte[] StatusPacket(uint sequence, byte state, byte difficulty = 0,
            ushort elapsed = 0, ushort total = 0, string title = "")
        {
            var packet = Packet(Status);
            Array.Resize(ref packet, 10);
            BitConverter.GetBytes(sequence).CopyTo(packet, 5);
            packet[9] = state;
            if (state == Idle) return packet;
            byte[] bytes;
            try { bytes = Utf8.GetBytes(title); }
            catch (EncoderFallbackException) { return StatusPacket(sequence, Idle); }
            Array.Resize(ref packet, 15 + bytes.Length);
            packet[10] = difficulty;
            BitConverter.GetBytes(elapsed).CopyTo(packet, 11);
            BitConverter.GetBytes(total).CopyTo(packet, 13);
            bytes.CopyTo(packet, 15);
            return Valid(packet) ? packet : StatusPacket(sequence, Idle);
        }

        internal static string SongTitle(byte[] packet) => Utf8.GetString(packet, 15, packet.Length - 15);

        private static bool ValidStatus(byte[] b)
        {
            if (b.Length == 10) return b[9] == Idle;
            if (b.Length < 16 || b.Length > 111 || (b[9] != Playing && b[9] != Paused) || b[10] > 4)
                return false;
            int total = BitConverter.ToUInt16(b, 13);
            if (total == 0 || BitConverter.ToUInt16(b, 11) > total) return false;
            string title;
            try { title = SongTitle(b); }
            catch (DecoderFallbackException) { return false; }
            if (string.IsNullOrWhiteSpace(title) || title.Length > 32) return false;
            foreach (char c in title)
                if (char.IsControl(c) || c == '\u2028' || c == '\u2029') return false;
            return true;
        }

        // A blank name opts in to receiving names while using the slot label.
        internal static byte[] NamePacket(string name)
        {
            if (name.Length > 16) return null;
            var packet = Packet(Name);
            byte[] bytes;
            try { bytes = Utf8.GetBytes(name); }
            catch (EncoderFallbackException) { return null; }
            Array.Resize(ref packet, 5 + bytes.Length);
            bytes.CopyTo(packet, 5);
            return Valid(packet) ? packet : null;
        }

        internal static string ReadName(byte[] packet) => Utf8.GetString(packet, 5, packet.Length - 5);

        internal const int Limit = 8, TimeoutMs = 5000, Port = 38408;
        internal static byte[] Packet(byte kind, byte slot = 0)
        {
            var b = new byte[kind == Pose ? 94 : 5];
            b[0] = 83;
            b[1] = 67;
            b[2] = 1;
            b[3] = kind;
            b[4] = slot;
            return b;
        }

        internal static bool Valid(byte[] b)
        {
            if (b.Length < 5 || b[0] != 83 || b[1] != 67 || b[2] != 1 || b[4] > Limit) return false;
            if (b[3] >= RoomProtocol.Request && b[3] <= RoomProtocol.Scoped) return RoomProtocol.Valid(b);
            if (b[3] == NoticeProtocol.Ready || b[3] == NoticeProtocol.Message) return NoticeProtocol.Valid(b);
            if (b[3] == Status) return ValidStatus(b);
            if (b[3] == StatusReady || b[3] == VoiceReady) return b.Length == 5;
            if (b[3] == Voice) return b.Length > AudioHeader && b.Length <= AudioHeader + MaxAudio;
            if (b[3] == Name)
            {
                if (b.Length > 53) return false;
                string name;
                try { name = ReadName(b); }
                catch (DecoderFallbackException) { return false; }
                if (name.Length > 16 || name.Trim() != name) return false;
                foreach (char c in name)
                    if (!char.IsLetterOrDigit(c) && c != ' ' && c != '-' && c != '_') return false;
                return true;
            }
            if (b[3] != Pose)
                return b.Length == 5 && (b[3] == Join || b[3] == Welcome || b[3] == Leave);
            if (b.Length != 94 || b[5] > 7) return false;
            for (int n = 0; n < 3; n++)
            {
                if ((b[5] & (1 << n)) == 0) continue;
                float norm = 0;
                for (int i = 0; i < 7; i++)
                {
                    float f = BitConverter.ToSingle(b, 10 + n * 28 + i * 4);
                    if (!(Math.Abs(f) <= 100)) return false;
                    if (i >= 3) norm += f * f;
                }
                if (!(norm > 0.98f && norm < 1.02f)) return false;
            }
            return true;
        }
    }
}
