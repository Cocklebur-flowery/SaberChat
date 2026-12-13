using System;
using System.Collections.Generic;

namespace SaberChat
{
    internal sealed class RoomSpace
    {
        internal readonly struct DeltaRecord
        {
            internal readonly uint FromRevision;
            internal readonly uint ToRevision;
            internal readonly byte Op;
            internal readonly uint EntityId;
            internal readonly SpaceProtocol.EntityData Entity;

            private DeltaRecord(uint fromRevision, uint toRevision, byte op, uint entityId, SpaceProtocol.EntityData entity)
            {
                FromRevision = fromRevision;
                ToRevision = toRevision;
                Op = op;
                EntityId = entityId;
                Entity = entity;
            }

            internal static DeltaRecord Upsert(uint fromRevision, uint toRevision, SpaceProtocol.EntityData entity) =>
                new DeltaRecord(fromRevision, toRevision, SpaceProtocol.OpUpsert, entity.Id, entity);

            internal static DeltaRecord Remove(uint fromRevision, uint toRevision, uint entityId) =>
                new DeltaRecord(fromRevision, toRevision, SpaceProtocol.OpRemove, entityId, default);

            internal byte[] BuildPacket(byte slot, uint membership) =>
                Op == SpaceProtocol.OpUpsert
                    ? SpaceProtocol.DeltaUpsertPacket(slot, membership, FromRevision, ToRevision, Entity)
                    : SpaceProtocol.DeltaRemovePacket(slot, membership, FromRevision, ToRevision, EntityId);
        }

        private sealed class Entry
        {
            internal readonly string OwnerPluginId;
            internal SpaceProtocol.EntityData Data;

            internal Entry(string ownerPluginId, SpaceProtocol.EntityData data)
            {
                OwnerPluginId = ownerPluginId;
                Data = data;
            }
        }

        private readonly List<Entry> entries = new List<Entry>();
        private uint nextEntityId;

        internal uint Revision { get; private set; } = 1;
        internal bool HasLastDelta { get; private set; }
        internal DeltaRecord LastDelta { get; private set; }
        internal int Count => entries.Count;

        internal bool TrySpawn(string ownerPluginId, SpaceProtocol.EntityData spec,
            out SpaceProtocol.EntityData created, out DeltaRecord delta)
        {
            created = default;
            delta = default;
            if (string.IsNullOrWhiteSpace(ownerPluginId) ||
                entries.Count >= SpaceProtocol.MaxEntities || nextEntityId == uint.MaxValue)
                return false;
            if (!SpaceProtocol.TryNormalizeEntity(spec, out var normalized)) return false;

            normalized.Id = ++nextEntityId;
            entries.Add(new Entry(ownerPluginId.Trim(), normalized));
            uint from = Revision;
            Revision = SpaceProtocol.NextRevision(Revision);
            LastDelta = delta = DeltaRecord.Upsert(from, Revision, normalized);
            HasLastDelta = true;
            created = normalized;
            return true;
        }

        internal bool TryUpdate(string ownerPluginId, uint entityId, SpaceProtocol.EntityData spec,
            out SpaceProtocol.EntityData updated, out DeltaRecord delta)
        {
            updated = default;
            delta = default;
            if (entityId == 0 || string.IsNullOrWhiteSpace(ownerPluginId)) return false;
            var entry = FindEntry(entityId);
            if (entry == null || !OwnerMatches(entry.OwnerPluginId, ownerPluginId)) return false;
            if (!SpaceProtocol.TryNormalizeEntity(spec, out var normalized)) return false;

            normalized.Id = entityId;
            entry.Data = normalized;
            uint from = Revision;
            Revision = SpaceProtocol.NextRevision(Revision);
            LastDelta = delta = DeltaRecord.Upsert(from, Revision, normalized);
            HasLastDelta = true;
            updated = normalized;
            return true;
        }

        internal bool TryRemove(string ownerPluginId, uint entityId, out DeltaRecord delta)
        {
            delta = default;
            if (entityId == 0 || string.IsNullOrWhiteSpace(ownerPluginId)) return false;
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].Data.Id != entityId) continue;
                if (!OwnerMatches(entries[i].OwnerPluginId, ownerPluginId)) return false;
                entries.RemoveAt(i);
                uint from = Revision;
                Revision = SpaceProtocol.NextRevision(Revision);
                LastDelta = delta = DeltaRecord.Remove(from, Revision, entityId);
                HasLastDelta = true;
                return true;
            }
            return false;
        }

        internal int RemoveByOwner(string ownerPluginId, List<DeltaRecord> removedDeltas)
        {
            if (string.IsNullOrWhiteSpace(ownerPluginId)) return 0;
            int removed = 0;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                if (!OwnerMatches(entries[i].OwnerPluginId, ownerPluginId)) continue;
                uint id = entries[i].Data.Id;
                entries.RemoveAt(i);
                uint from = Revision;
                Revision = SpaceProtocol.NextRevision(Revision);
                LastDelta = DeltaRecord.Remove(from, Revision, id);
                HasLastDelta = true;
                removedDeltas?.Add(LastDelta);
                removed++;
            }
            return removed;
        }

        internal bool TryGet(uint entityId, out SpaceProtocol.EntityData data, out string ownerPluginId)
        {
            var entry = FindEntry(entityId);
            if (entry == null)
            {
                data = default;
                ownerPluginId = null;
                return false;
            }
            data = entry.Data;
            ownerPluginId = entry.OwnerPluginId;
            return true;
        }

        internal List<SpaceProtocol.EntityData> CopyEntities()
        {
            var list = new List<SpaceProtocol.EntityData>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
                list.Add(entries[i].Data);
            return list;
        }

        internal List<(string OwnerPluginId, SpaceProtocol.EntityData Data)> CopyEntries()
        {
            var list = new List<(string, SpaceProtocol.EntityData)>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
                list.Add((entries[i].OwnerPluginId, entries[i].Data));
            return list;
        }

        internal bool TryGetDirectDelta(uint fromRevision, out DeltaRecord delta)
        {
            if (HasLastDelta && LastDelta.FromRevision == fromRevision && LastDelta.ToRevision == Revision)
            {
                delta = LastDelta;
                return true;
            }
            delta = default;
            return false;
        }

        internal byte[] BuildSnapshot(byte slot, uint membership) =>
            SpaceProtocol.SnapshotPacket(slot, membership, Revision,
                SpaceProtocol.SpawnX(slot), 0f, 0f, CopyEntities());

        internal void Clear()
        {
            entries.Clear();
            HasLastDelta = false;
            LastDelta = default;
        }

        private Entry FindEntry(uint entityId)
        {
            for (int i = 0; i < entries.Count; i++)
                if (entries[i].Data.Id == entityId) return entries[i];
            return null;
        }

        private static bool OwnerMatches(string actual, string expected) =>
            string.Equals(actual, expected.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
