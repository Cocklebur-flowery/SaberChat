using System;
using System.Text;

namespace SaberChat
{
    // Optional v1 extension. All integers are little endian.
    // Ready (client -> server): header (5, slot=0), membership (4).
    // Message (server -> client): header (5, slot=1..Limit), membership (4), sequence (4), UTF-8 text.
    internal static class NoticeProtocol
    {
        internal const byte Ready = 13, Message = 14;
        internal const int ReadyLength = 9, Header = 13, MaxChars = 120, MaxBytes = 360;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static uint Membership(byte[] data) => BitConverter.ToUInt32(data, 5);
        internal static uint Sequence(byte[] data) => BitConverter.ToUInt32(data, 9);
        internal static string ReadText(byte[] data) => Utf8.GetString(data, Header, data.Length - Header);

        private static void Write(byte[] data, int index, uint value) =>
            BitConverter.GetBytes(value).CopyTo(data, index);

        internal static byte[] ReadyPacket(uint membership)
        {
            if (membership == 0) throw new ArgumentOutOfRangeException(nameof(membership));
            var data = Protocol.Packet(Ready);
            Array.Resize(ref data, ReadyLength);
            Write(data, 5, membership);
            return data;
        }

        internal static bool TryNormalize(string text, out string normalized)
        {
            normalized = null;
            if (text == null) return false;
            string trimmed = text.Trim();
            if (!ValidText(trimmed)) return false;
            try
            {
                int count = Utf8.GetByteCount(trimmed);
                if (count == 0 || count > MaxBytes) return false;
            }
            catch (EncoderFallbackException)
            {
                return false;
            }
            normalized = trimmed;
            return true;
        }

        internal static byte[] Create(byte slot, uint membership, uint sequence, string text)
        {
            if (slot == 0 || slot > Protocol.Limit || membership == 0 || sequence == 0) return null;
            if (!TryNormalize(text, out string normalized)) return null;
            byte[] bytes;
            try { bytes = Utf8.GetBytes(normalized); }
            catch (EncoderFallbackException) { return null; }
            if (bytes.Length == 0 || bytes.Length > MaxBytes) return null;
            var data = Protocol.Packet(Message, slot);
            Array.Resize(ref data, Header + bytes.Length);
            Write(data, 5, membership);
            Write(data, 9, sequence);
            bytes.CopyTo(data, Header);
            return Valid(data) ? data : null;
        }

        private static bool ValidText(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxChars || text.Trim() != text)
                return false;
            foreach (char c in text)
                if (char.IsControl(c) || c == '\u2028' || c == '\u2029' || c == '<' || c == '>')
                    return false;
            return true;
        }

        internal static bool Valid(byte[] data)
        {
            if (data[3] == Ready)
                return data.Length == ReadyLength && data[4] == 0 && Membership(data) != 0;
            if (data[3] != Message) return false;
            if (data.Length <= Header || data.Length > Header + MaxBytes ||
                data[4] == 0 || Membership(data) == 0 || Sequence(data) == 0)
                return false;
            string text;
            try { text = ReadText(data); }
            catch (DecoderFallbackException) { return false; }
            return ValidText(text);
        }
    }
}
