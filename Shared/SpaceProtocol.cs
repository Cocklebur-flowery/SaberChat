using System;
using System.Collections.Generic;
using System.Text;

namespace SaberChat
{
    // Optional v1 extension for shared per-room space, spawn, entities, and interaction.
    // All multi-byte integers and IEEE-754 floats are little endian.
    internal static class SpaceProtocol
    {
        internal const byte Ready = 15, Snapshot = 16, Delta = 17, Interact = 18;
        internal const byte ShapeCube = 0, ShapeSphere = 1;
        internal const byte FlagInteractable = 1;
        internal const byte OpUpsert = 0, OpRemove = 1;

        internal const int ReadyLength = 13, SnapshotHeader = 26, DeltaHeader = 18, RemoveLength = 22, InteractLength = 17;
        internal const int EntityBaseSize = 50, MaxEntities = 10, MaxLabelChars = 24, MaxLabelBytes = 48, MaxPacketBytes = 1200;
        internal const float MaxCoord = 100f, MinScale = 0.05f, MaxScale = 10f;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal struct EntityData
        {
            internal uint Id;
            internal byte Shape;
            internal bool Interactable;
            internal byte R, G, B;
            internal float PosX, PosY, PosZ;
            internal float RotX, RotY, RotZ, RotW;
            internal float ScaleX, ScaleY, ScaleZ;
            internal string Label;
        }

        internal static bool IsSpace(byte[] data) =>
            data != null && data.Length >= 4 && data[3] >= Ready && data[3] <= Interact;

        internal static float SpawnX(byte slot) => (slot - 1) * 2f;
        internal static uint NextRevision(uint revision) => revision == uint.MaxValue ? 1u : revision + 1u;

        internal static uint Membership(byte[] data) => ReadUInt32(data, 5);
        internal static uint ReadyRevision(byte[] data) => ReadUInt32(data, 9);
        internal static uint SnapshotRevision(byte[] data) => ReadUInt32(data, 9);
        internal static float SnapshotSpawnX(byte[] data) => ReadSingle(data, 13);
        internal static float SnapshotSpawnY(byte[] data) => ReadSingle(data, 17);
        internal static float SnapshotSpawnZ(byte[] data) => ReadSingle(data, 21);
        internal static byte SnapshotCount(byte[] data) => data[25];

        internal static uint DeltaFromRevision(byte[] data) => ReadUInt32(data, 9);
        internal static uint DeltaToRevision(byte[] data) => ReadUInt32(data, 13);
        internal static byte DeltaOp(byte[] data) => data[17];
        internal static uint DeltaRemovedId(byte[] data) => ReadUInt32(data, 18);

        internal static uint InteractRequestId(byte[] data) => ReadUInt32(data, 9);
        internal static uint InteractEntityId(byte[] data) => ReadUInt32(data, 13);

        internal static byte[] ReadyPacket(uint membership, uint revision)
        {
            if (membership == 0) throw new ArgumentOutOfRangeException(nameof(membership));
            var data = Protocol.Packet(Ready);
            Array.Resize(ref data, ReadyLength);
            WriteUInt32(data, 5, membership);
            WriteUInt32(data, 9, revision);
            return data;
        }

        internal static byte[] InteractPacket(uint membership, uint requestId, uint entityId)
        {
            if (membership == 0) throw new ArgumentOutOfRangeException(nameof(membership));
            if (requestId == 0) throw new ArgumentOutOfRangeException(nameof(requestId));
            if (entityId == 0) throw new ArgumentOutOfRangeException(nameof(entityId));
            var data = Protocol.Packet(Interact);
            Array.Resize(ref data, InteractLength);
            WriteUInt32(data, 5, membership);
            WriteUInt32(data, 9, requestId);
            WriteUInt32(data, 13, entityId);
            return data;
        }

        internal static byte[] SnapshotPacket(byte slot, uint membership, uint revision,
            float spawnX, float spawnY, float spawnZ, IReadOnlyList<EntityData> entities)
        {
            if (slot == 0 || slot > Protocol.Limit || membership == 0 || revision == 0 || entities == null)
                return null;
            if (!ValidCoord(spawnX) || !ValidCoord(spawnY) || !ValidCoord(spawnZ) || entities.Count > MaxEntities)
                return null;

            int count = entities.Count;
            var labelBytes = new byte[count][];
            int total = SnapshotHeader;
            uint prevId = 0;
            for (int i = 0; i < count; i++)
            {
                var entity = entities[i];
                if (entity.Id <= prevId || !TryEncodeEntityLabel(entity, out byte[] bytes)) return null;
                prevId = entity.Id;
                labelBytes[i] = bytes;
                total += EntityBaseSize + bytes.Length;
            }
            if (total > MaxPacketBytes) return null;

            var data = Protocol.Packet(Snapshot, slot);
            Array.Resize(ref data, total);
            WriteUInt32(data, 5, membership);
            WriteUInt32(data, 9, revision);
            WriteSingle(data, 13, spawnX);
            WriteSingle(data, 17, spawnY);
            WriteSingle(data, 21, spawnZ);
            data[25] = (byte)count;

            int offset = SnapshotHeader;
            for (int i = 0; i < count; i++)
                offset = WriteEntity(data, offset, entities[i], labelBytes[i]);
            return Valid(data) ? data : null;
        }

        internal static byte[] DeltaUpsertPacket(byte slot, uint membership,
            uint fromRevision, uint toRevision, EntityData entity)
        {
            if (slot == 0 || slot > Protocol.Limit || membership == 0 ||
                fromRevision == 0 || toRevision != NextRevision(fromRevision) || entity.Id == 0)
                return null;
            if (!TryEncodeEntityLabel(entity, out byte[] bytes)) return null;
            int total = DeltaHeader + EntityBaseSize + bytes.Length;
            if (total > MaxPacketBytes) return null;

            var data = Protocol.Packet(Delta, slot);
            Array.Resize(ref data, total);
            WriteUInt32(data, 5, membership);
            WriteUInt32(data, 9, fromRevision);
            WriteUInt32(data, 13, toRevision);
            data[17] = OpUpsert;
            WriteEntity(data, DeltaHeader, entity, bytes);
            return Valid(data) ? data : null;
        }

        internal static byte[] DeltaRemovePacket(byte slot, uint membership,
            uint fromRevision, uint toRevision, uint entityId)
        {
            if (slot == 0 || slot > Protocol.Limit || membership == 0 ||
                fromRevision == 0 || toRevision != NextRevision(fromRevision) || entityId == 0)
                return null;
            var data = Protocol.Packet(Delta, slot);
            Array.Resize(ref data, RemoveLength);
            WriteUInt32(data, 5, membership);
            WriteUInt32(data, 9, fromRevision);
            WriteUInt32(data, 13, toRevision);
            data[17] = OpRemove;
            WriteUInt32(data, 18, entityId);
            return Valid(data) ? data : null;
        }

        internal static EntityData[] ReadSnapshotEntities(byte[] data)
        {
            int count = data[25];
            var result = new EntityData[count];
            int offset = SnapshotHeader;
            for (int i = 0; i < count; i++)
                TryReadEntity(data, ref offset, out result[i]);
            return result;
        }

        internal static EntityData ReadDeltaEntity(byte[] data)
        {
            int offset = DeltaHeader;
            TryReadEntity(data, ref offset, out var entity);
            return entity;
        }

        internal static bool TryNormalizeEntity(EntityData input, out EntityData normalized)
        {
            normalized = input;
            if (input.Shape > ShapeSphere) return false;
            if (!ValidCoord(input.PosX) || !ValidCoord(input.PosY) || !ValidCoord(input.PosZ)) return false;
            if (!ValidQuaternion(input.RotX, input.RotY, input.RotZ, input.RotW)) return false;
            if (!ValidScale(input.ScaleX) || !ValidScale(input.ScaleY) || !ValidScale(input.ScaleZ)) return false;
            string label = input.Label == null ? string.Empty : input.Label.Trim();
            if (!ValidLabel(label)) return false;
            try
            {
                if (Utf8.GetByteCount(label) > MaxLabelBytes) return false;
            }
            catch (EncoderFallbackException)
            {
                return false;
            }
            normalized.Label = label;
            return true;
        }

        internal static bool Valid(byte[] data)
        {
            if (data == null || data.Length < 5 || data.Length > MaxPacketBytes ||
                data[0] != 83 || data[1] != 67 || data[2] != 1 || data[4] > Protocol.Limit)
                return false;

            switch (data[3])
            {
                case Ready:
                    return data.Length == ReadyLength && data[4] == 0 && Membership(data) != 0;

                case Interact:
                    return data.Length == InteractLength && data[4] == 0 &&
                        Membership(data) != 0 && InteractRequestId(data) != 0 && InteractEntityId(data) != 0;

                case Snapshot:
                    if (data.Length < SnapshotHeader || data[4] == 0 ||
                        Membership(data) == 0 || SnapshotRevision(data) == 0)
                        return false;
                    if (!ValidCoord(SnapshotSpawnX(data)) || !ValidCoord(SnapshotSpawnY(data)) ||
                        !ValidCoord(SnapshotSpawnZ(data)))
                        return false;
                    int count = data[25];
                    if (count > MaxEntities) return false;
                    int offset = SnapshotHeader;
                    uint prevId = 0;
                    for (int i = 0; i < count; i++)
                    {
                        if (!TryReadEntity(data, ref offset, out var entity) || entity.Id <= prevId)
                            return false;
                        prevId = entity.Id;
                    }
                    return offset == data.Length;

                case Delta:
                    if (data.Length < DeltaHeader || data[4] == 0 || Membership(data) == 0)
                        return false;
                    uint from = DeltaFromRevision(data);
                    uint to = DeltaToRevision(data);
                    if (from == 0 || to != NextRevision(from)) return false;
                    byte op = DeltaOp(data);
                    if (op == OpRemove)
                        return data.Length == RemoveLength && DeltaRemovedId(data) != 0;
                    if (op != OpUpsert) return false;
                    int deltaOffset = DeltaHeader;
                    return TryReadEntity(data, ref deltaOffset, out var upserted) &&
                        upserted.Id != 0 && deltaOffset == data.Length;

                default:
                    return false;
            }
        }

        private static bool TryEncodeEntityLabel(EntityData entity, out byte[] bytes)
        {
            bytes = null;
            if (!TryNormalizeEntity(entity, out var normalized)) return false;
            if (normalized.Label.Length == 0)
            {
                bytes = Array.Empty<byte>();
                return true;
            }
            try { bytes = Utf8.GetBytes(normalized.Label); }
            catch (EncoderFallbackException) { return false; }
            return bytes.Length <= MaxLabelBytes;
        }

        private static int WriteEntity(byte[] data, int offset, EntityData entity, byte[] labelBytes)
        {
            WriteUInt32(data, offset, entity.Id);
            data[offset + 4] = entity.Shape;
            data[offset + 5] = entity.Interactable ? FlagInteractable : (byte)0;
            data[offset + 6] = entity.R;
            data[offset + 7] = entity.G;
            data[offset + 8] = entity.B;
            WriteSingle(data, offset + 9, entity.PosX);
            WriteSingle(data, offset + 13, entity.PosY);
            WriteSingle(data, offset + 17, entity.PosZ);
            WriteSingle(data, offset + 21, entity.RotX);
            WriteSingle(data, offset + 25, entity.RotY);
            WriteSingle(data, offset + 29, entity.RotZ);
            WriteSingle(data, offset + 33, entity.RotW);
            WriteSingle(data, offset + 37, entity.ScaleX);
            WriteSingle(data, offset + 41, entity.ScaleY);
            WriteSingle(data, offset + 45, entity.ScaleZ);
            data[offset + 49] = (byte)labelBytes.Length;
            if (labelBytes.Length > 0)
                Buffer.BlockCopy(labelBytes, 0, data, offset + 50, labelBytes.Length);
            return offset + EntityBaseSize + labelBytes.Length;
        }

        private static bool TryReadEntity(byte[] data, ref int offset, out EntityData entity)
        {
            entity = default;
            if (offset + EntityBaseSize > data.Length) return false;
            uint id = ReadUInt32(data, offset);
            byte shape = data[offset + 4];
            byte flags = data[offset + 5];
            if (id == 0 || shape > ShapeSphere || (flags & ~FlagInteractable) != 0) return false;

            float px = ReadSingle(data, offset + 9);
            float py = ReadSingle(data, offset + 13);
            float pz = ReadSingle(data, offset + 17);
            float rx = ReadSingle(data, offset + 21);
            float ry = ReadSingle(data, offset + 25);
            float rz = ReadSingle(data, offset + 29);
            float rw = ReadSingle(data, offset + 33);
            float sx = ReadSingle(data, offset + 37);
            float sy = ReadSingle(data, offset + 41);
            float sz = ReadSingle(data, offset + 45);
            int labelLen = data[offset + 49];

            if (!ValidCoord(px) || !ValidCoord(py) || !ValidCoord(pz) ||
                !ValidQuaternion(rx, ry, rz, rw) ||
                !ValidScale(sx) || !ValidScale(sy) || !ValidScale(sz) ||
                labelLen > MaxLabelBytes || offset + EntityBaseSize + labelLen > data.Length)
                return false;

            string label = string.Empty;
            if (labelLen > 0)
            {
                try { label = Utf8.GetString(data, offset + 50, labelLen); }
                catch (DecoderFallbackException) { return false; }
                if (label.Length == 0 || !ValidLabel(label)) return false;
            }

            entity = new EntityData
            {
                Id = id,
                Shape = shape,
                Interactable = (flags & FlagInteractable) != 0,
                R = data[offset + 6],
                G = data[offset + 7],
                B = data[offset + 8],
                PosX = px, PosY = py, PosZ = pz,
                RotX = rx, RotY = ry, RotZ = rz, RotW = rw,
                ScaleX = sx, ScaleY = sy, ScaleZ = sz,
                Label = label
            };
            offset += EntityBaseSize + labelLen;
            return true;
        }

        private static bool ValidCoord(float value) => value >= -MaxCoord && value <= MaxCoord;
        private static bool ValidScale(float value) => value >= MinScale && value <= MaxScale;

        private static bool ValidQuaternion(float x, float y, float z, float w)
        {
            if (!(x >= -1.1f && x <= 1.1f && y >= -1.1f && y <= 1.1f &&
                  z >= -1.1f && z <= 1.1f && w >= -1.1f && w <= 1.1f))
                return false;
            float norm = x * x + y * y + z * z + w * w;
            return norm > 0.98f && norm < 1.02f;
        }

        private static bool ValidLabel(string text)
        {
            if (text.Length == 0) return true;
            if (text.Length > MaxLabelChars || text.Trim() != text) return false;
            foreach (char c in text)
                if (char.IsControl(c) || c == '\u2028' || c == '\u2029' || c == '<' || c == '>')
                    return false;
            return true;
        }

        private static uint ReadUInt32(byte[] data, int index) => BitConverter.ToUInt32(data, index);
        private static float ReadSingle(byte[] data, int index) => BitConverter.ToSingle(data, index);
        private static void WriteUInt32(byte[] data, int index, uint value) => BitConverter.GetBytes(value).CopyTo(data, index);
        private static void WriteSingle(byte[] data, int index, float value) => BitConverter.GetBytes(value).CopyTo(data, index);
    }
}
