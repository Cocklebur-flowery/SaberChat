using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace SaberChat.Tests
{
    [TestFixture]
    [Category("R0b-C")]
    public sealed class SpaceProtocolTests
    {
        [Test]
        public void HandVerifiedWireSamplesMatchSpaceAndRoomProtocolEncoding()
        {
            byte[] expectedReady =
            {
                0x53, 0x43, 0x01, 0x0F, 0x00, // "SC", v1, Ready(15), slot=0
                0x04, 0x03, 0x02, 0x01,       // membership = 0x01020304
                0x08, 0x07, 0x06, 0x05        // revision   = 0x05060708
            };
            byte[] actualReady = SpaceProtocol.ReadyPacket(0x01020304u, 0x05060708u);
            Assert.That(actualReady, Is.EqualTo(expectedReady));
            Assert.That(SpaceProtocol.Valid(expectedReady), Is.True);
            Assert.That(SpaceProtocol.Membership(expectedReady), Is.EqualTo(0x01020304u));
            Assert.That(SpaceProtocol.ReadyRevision(expectedReady), Is.EqualTo(0x05060708u));

            byte[] expectedInteract =
            {
                0x53, 0x43, 0x01, 0x12, 0x00, // "SC", v1, Interact(18), slot=0
                0x44, 0x33, 0x22, 0x11,       // membership = 0x11223344
                0x07, 0x00, 0x00, 0x00,       // requestId  = 7
                0x09, 0x00, 0x00, 0x00        // entityId   = 9
            };
            byte[] actualInteract = SpaceProtocol.InteractPacket(0x11223344u, 7u, 9u);
            Assert.That(actualInteract, Is.EqualTo(expectedInteract));
            Assert.That(SpaceProtocol.Valid(expectedInteract), Is.True);
            Assert.That(SpaceProtocol.InteractRequestId(expectedInteract), Is.EqualTo(7u));
            Assert.That(SpaceProtocol.InteractEntityId(expectedInteract), Is.EqualTo(9u));

            // DeltaRemove also verifies revision wraparound uint.MaxValue -> 1.
            byte[] expectedDeltaRemove =
            {
                0x53, 0x43, 0x01, 0x11, 0x02, // "SC", v1, Delta(17), slot=2
                0x2A, 0x00, 0x00, 0x00,       // membership   = 42
                0xFF, 0xFF, 0xFF, 0xFF,       // fromRevision = uint.MaxValue
                0x01, 0x00, 0x00, 0x00,       // toRevision   = 1
                0x01,                         // OpRemove(1)
                0x05, 0x00, 0x00, 0x00        // entityId     = 5
            };
            byte[] actualDeltaRemove = SpaceProtocol.DeltaRemovePacket(2, 42u, uint.MaxValue, 1u, 5u);
            Assert.That(actualDeltaRemove, Is.EqualTo(expectedDeltaRemove));
            Assert.That(SpaceProtocol.Valid(expectedDeltaRemove), Is.True);
            Assert.That(SpaceProtocol.DeltaFromRevision(expectedDeltaRemove), Is.EqualTo(uint.MaxValue));
            Assert.That(SpaceProtocol.DeltaToRevision(expectedDeltaRemove), Is.EqualTo(1u));
            Assert.That(SpaceProtocol.DeltaOp(expectedDeltaRemove), Is.EqualTo(SpaceProtocol.OpRemove));
            Assert.That(SpaceProtocol.DeltaRemovedId(expectedDeltaRemove), Is.EqualTo(5u));

            byte[] expectedSnapshot =
            {
                0x53, 0x43, 0x01, 0x10, 0x02, // "SC", v1, Snapshot(16), slot=2
                0x0B, 0x00, 0x00, 0x00,       // membership = 11
                0x02, 0x00, 0x00, 0x00,       // revision   = 2
                0x00, 0x00, 0x00, 0x40,       // spawnX = 2.0f
                0x00, 0x00, 0x00, 0x00,       // spawnY = 0.0f
                0x00, 0x00, 0x00, 0x00,       // spawnZ = 0.0f
                0x01,                         // count  = 1
                0x01, 0x00, 0x00, 0x00,       // entity.Id = 1
                0x01, 0x01,                   // ShapeSphere(1), FlagInteractable(1)
                0xFF, 0x80, 0x10,             // RGB = (255, 128, 16)
                0x00, 0x00, 0x80, 0x3F,       // PosX = 1.0f
                0x00, 0x00, 0xC0, 0x3F,       // PosY = 1.5f
                0x00, 0x00, 0x00, 0xC0,       // PosZ = -2.0f
                0x00, 0x00, 0x00, 0x00,       // RotX = 0.0f
                0x00, 0x00, 0x00, 0x00,       // RotY = 0.0f
                0x00, 0x00, 0x00, 0x00,       // RotZ = 0.0f
                0x00, 0x00, 0x80, 0x3F,       // RotW = 1.0f
                0x00, 0x00, 0x00, 0x3F,       // ScaleX = 0.5f
                0x00, 0x00, 0x00, 0x3F,       // ScaleY = 0.5f
                0x00, 0x00, 0x00, 0x3F,       // ScaleZ = 0.5f
                0x02, 0x48, 0x69              // labelLen = 2, "Hi"
            };
            var entity = new SpaceProtocol.EntityData
            {
                Id = 1,
                Shape = SpaceProtocol.ShapeSphere,
                Interactable = true,
                R = 0xFF, G = 0x80, B = 0x10,
                PosX = 1.0f, PosY = 1.5f, PosZ = -2.0f,
                RotX = 0f, RotY = 0f, RotZ = 0f, RotW = 1.0f,
                ScaleX = 0.5f, ScaleY = 0.5f, ScaleZ = 0.5f,
                Label = "Hi"
            };
            byte[] actualSnapshot = SpaceProtocol.SnapshotPacket(2, 11u, 2u, 2.0f, 0f, 0f, new[] { entity });
            Assert.That(actualSnapshot, Is.EqualTo(expectedSnapshot));
            Assert.That(SpaceProtocol.Valid(expectedSnapshot), Is.True);
            Assert.That(SpaceProtocol.SnapshotSpawnX(expectedSnapshot), Is.EqualTo(2.0f));
            var decoded = SpaceProtocol.ReadSnapshotEntities(expectedSnapshot);
            Assert.That(decoded.Length, Is.EqualTo(1));
            Assert.That(decoded[0].Id, Is.EqualTo(1u));
            Assert.That(decoded[0].Shape, Is.EqualTo(SpaceProtocol.ShapeSphere));
            Assert.That(decoded[0].Interactable, Is.True);
            Assert.That(decoded[0].R, Is.EqualTo((byte)0xFF));
            Assert.That(decoded[0].G, Is.EqualTo((byte)0x80));
            Assert.That(decoded[0].B, Is.EqualTo((byte)0x10));
            Assert.That(decoded[0].PosX, Is.EqualTo(1.0f));
            Assert.That(decoded[0].PosY, Is.EqualTo(1.5f));
            Assert.That(decoded[0].PosZ, Is.EqualTo(-2.0f));
            Assert.That(decoded[0].RotW, Is.EqualTo(1.0f));
            Assert.That(decoded[0].ScaleX, Is.EqualTo(0.5f));
            Assert.That(decoded[0].Label, Is.EqualTo("Hi"));

            byte[] expectedRoomJoin =
            {
                0x53, 0x43, 0x01, 0x0A, 0x00, // "SC", v1, RoomRequest(10), slot=0
                0x02, 0x00, 0x00, 0x00,       // request    = 2
                0x44, 0x33, 0x22, 0x11,       // membership = 0x11223344
                0x02,                         // Join(2)
                0x02, 0x00, 0x00, 0x00        // target     = 2
            };
            byte[] actualRoomJoin = RoomProtocol.Command(2u, 0x11223344u, RoomProtocol.Join, 2u);
            Assert.That(actualRoomJoin, Is.EqualTo(expectedRoomJoin));
            Assert.That(Protocol.Valid(expectedRoomJoin), Is.True);
        }

        [Test]
        public void InvalidLengthsTruncationsAndNonFiniteValuesAreRejectedWithoutStateChange()
        {
            // Short headers and truncated/extended control packets.
            Assert.That(SpaceProtocol.Valid(null), Is.False);
            Assert.That(SpaceProtocol.Valid(Array.Empty<byte>()), Is.False);
            Assert.That(SpaceProtocol.Valid(new byte[] { 0x53, 0x43, 0x01, SpaceProtocol.Ready }), Is.False);

            byte[] ready = SpaceProtocol.ReadyPacket(10u, 1u);
            Assert.That(SpaceProtocol.Valid(Slice(ready, ready.Length - 1)), Is.False, "Truncated Ready");
            Assert.That(SpaceProtocol.Valid(AppendByte(ready, 0)), Is.False, "Overlong Ready");
            Assert.That(SpaceProtocol.Valid(PatchByte(ready, 4, 1)), Is.False, "Ready with non-zero slot");

            byte[] interact = SpaceProtocol.InteractPacket(10u, 1u, 1u);
            Assert.That(SpaceProtocol.Valid(Slice(interact, interact.Length - 1)), Is.False, "Truncated Interact");
            Assert.That(SpaceProtocol.Valid(AppendByte(interact, 0)), Is.False, "Overlong Interact");
            Assert.That(SpaceProtocol.Valid(PatchUInt32(interact, 9, 0u)), Is.False, "Interact with requestId=0");
            Assert.That(SpaceProtocol.Valid(PatchUInt32(interact, 13, 0u)), Is.False, "Interact with entityId=0");

            // Snapshot & Delta truncations, trailing bytes, non-sequential revisions, and non-finite floats.
            var validEntity = ServerScenario.MakeEntitySpec(label: "Lamp");
            validEntity.Id = 1;
            byte[] snapshot = SpaceProtocol.SnapshotPacket(1, 10u, 2u, 0f, 0f, 0f, new[] { validEntity });
            Assert.That(snapshot, Is.Not.Null);
            Assert.That(SpaceProtocol.Valid(Slice(snapshot, SpaceProtocol.SnapshotHeader - 1)), Is.False, "Truncated snapshot header");
            Assert.That(SpaceProtocol.Valid(Slice(snapshot, snapshot.Length - 1)), Is.False, "Truncated snapshot payload");
            Assert.That(SpaceProtocol.Valid(AppendByte(snapshot, 0)), Is.False, "Snapshot with trailing byte");
            Assert.That(SpaceProtocol.Valid(PatchFloat(snapshot, 13, float.NaN)), Is.False, "Snapshot spawnX NaN");
            Assert.That(SpaceProtocol.Valid(PatchFloat(snapshot, 13, float.PositiveInfinity)), Is.False, "Snapshot spawnX +Inf");
            Assert.That(SpaceProtocol.Valid(PatchFloat(snapshot, SpaceProtocol.SnapshotHeader + 9, float.NegativeInfinity)), Is.False, "Snapshot entity PosX -Inf");
            Assert.That(SpaceProtocol.Valid(PatchFloat(snapshot, SpaceProtocol.SnapshotHeader + 33, float.NaN)), Is.False, "Snapshot entity RotW NaN");
            Assert.That(SpaceProtocol.Valid(PatchFloat(snapshot, SpaceProtocol.SnapshotHeader + 37, float.PositiveInfinity)), Is.False, "Snapshot entity ScaleX +Inf");

            byte[] deltaUpsert = SpaceProtocol.DeltaUpsertPacket(1, 10u, 1u, 2u, validEntity);
            Assert.That(deltaUpsert, Is.Not.Null);
            Assert.That(SpaceProtocol.Valid(Slice(deltaUpsert, deltaUpsert.Length - 1)), Is.False, "Truncated DeltaUpsert");
            Assert.That(SpaceProtocol.Valid(AppendByte(deltaUpsert, 0)), Is.False, "Overlong DeltaUpsert");
            Assert.That(SpaceProtocol.Valid(PatchUInt32(deltaUpsert, 13, 3u)), Is.False, "DeltaUpsert skipping revision");
            Assert.That(SpaceProtocol.Valid(PatchFloat(deltaUpsert, SpaceProtocol.DeltaHeader + 13, float.NaN)), Is.False, "DeltaUpsert PosY NaN");

            byte[] deltaRemove = SpaceProtocol.DeltaRemovePacket(1, 10u, 1u, 2u, 1u);
            Assert.That(SpaceProtocol.Valid(Slice(deltaRemove, deltaRemove.Length - 1)), Is.False, "Truncated DeltaRemove");
            Assert.That(SpaceProtocol.Valid(AppendByte(deltaRemove, 0)), Is.False, "Overlong DeltaRemove");
            Assert.That(SpaceProtocol.Valid(PatchByte(deltaRemove, 17, 2)), Is.False, "Unknown Delta op");

            // Pose and RoomRequest truncation / non-finite validation.
            byte[] pose = ServerScenario.BuildPose(1, mask: 1, x: 0f, y: 1.5f, z: 0f);
            Assert.That(Protocol.Valid(Slice(pose, pose.Length - 1)), Is.False, "Truncated Pose");
            Assert.That(Protocol.Valid(AppendByte(pose, 0)), Is.False, "Overlong Pose");
            Assert.That(Protocol.Valid(PatchFloat(pose, 10, float.NaN)), Is.False, "Pose PosX NaN");
            Assert.That(Protocol.Valid(PatchFloat(pose, 14, float.PositiveInfinity)), Is.False, "Pose PosY +Inf");
            Assert.That(Protocol.Valid(PatchFloat(pose, 34, 0.5f)), Is.False, "Pose non-unit quaternion");

            byte[] roomReq = RoomProtocol.Command(2, 10u, RoomProtocol.Join, 2);
            Assert.That(Protocol.Valid(Slice(roomReq, roomReq.Length - 1)), Is.False, "Truncated RoomRequest");
            Assert.That(Protocol.Valid(AppendByte(roomReq, 0)), Is.False, "Overlong RoomRequest");
            Assert.That(Protocol.Valid(PatchByte(roomReq, 13, 3)), Is.False, "Invalid RoomRequest op");

            // Entity normalization rejects non-finite and out-of-range values.
            var badPos = ServerScenario.MakeEntitySpec(x: float.NaN);
            var badInf = ServerScenario.MakeEntitySpec(y: float.PositiveInfinity);
            var badNegInf = ServerScenario.MakeEntitySpec(z: float.NegativeInfinity);
            var badScale = ServerScenario.MakeEntitySpec(scale: float.NaN);
            var badRot = ServerScenario.MakeEntitySpec();
            badRot.RotW = float.NaN;
            var badRichText = ServerScenario.MakeEntitySpec(label: "<b>Lamp</b>");
            Assert.That(SpaceProtocol.TryNormalizeEntity(badPos, out _), Is.False);
            Assert.That(SpaceProtocol.TryNormalizeEntity(badInf, out _), Is.False);
            Assert.That(SpaceProtocol.TryNormalizeEntity(badNegInf, out _), Is.False);
            Assert.That(SpaceProtocol.TryNormalizeEntity(badScale, out _), Is.False);
            Assert.That(SpaceProtocol.TryNormalizeEntity(badRot, out _), Is.False);
            Assert.That(SpaceProtocol.TryNormalizeEntity(badRichText, out _), Is.False);

            // Feeding malformed packets through production ServerRuntime.Receive leaves all state intact.
            using var scenario = new ServerScenario(capacity: 2, startTime: 1_000);
            var alice = scenario.Endpoint(43001, "Alice");
            var lease = scenario.JoinAndBrowse(alice);
            var session = scenario.Sessions[lease.Slot];
            var lobby = scenario.Directory.Find(WorldDirectory.Lobby);

            scenario.SetTime(2_000);
            int mark = scenario.PacketCount;
            scenario.Send(alice, Slice(SpaceProtocol.ReadyPacket(lease.Membership, 0), SpaceProtocol.ReadyLength - 1));
            scenario.Send(alice, AppendByte(SpaceProtocol.InteractPacket(lease.Membership, 1, 1), 0));
            scenario.Send(alice, RoomProtocol.Wrap(PatchFloat(pose, 10, float.NaN), lease.Membership));
            scenario.Send(alice, Slice(RoomProtocol.Command(2, lease.Membership, RoomProtocol.Create, 1), 17));

            Assert.That(scenario.PacketsSince(mark), Is.Empty,
                scenario.Describe("Malformed packets must be dropped silently."));
            Assert.That(session.LastActivity, Is.EqualTo(1_000),
                scenario.Describe("Rejected NaN Pose must not refresh LastActivity."));
            Assert.That(session.SpaceRevision, Is.EqualTo(0u),
                scenario.Describe("Rejected truncated Ready must not mark space ready."));
            Assert.That(lobby.Space.Revision, Is.EqualTo(1u));
            Assert.That(scenario.Directory.Rooms.Count, Is.EqualTo(1));
        }

        [Test]
        public void RoomSpaceEnforcesOwnershipAndMaxEntityCapacity()
        {
            var space = new RoomSpace();
            Assert.That(space.Revision, Is.EqualTo(1u));

            Assert.That(space.TrySpawn("plugin.alpha",
                ServerScenario.MakeEntitySpec(label: "Alpha-1"), out var first, out var spawnDelta), Is.True);
            Assert.That(first.Id, Is.EqualTo(1u));
            Assert.That(space.Revision, Is.EqualTo(2u));
            Assert.That(spawnDelta.FromRevision, Is.EqualTo(1u));
            Assert.That(spawnDelta.ToRevision, Is.EqualTo(2u));

            // Non-owner cannot update or remove plugin.alpha's entity; state and revision stay unchanged.
            Assert.That(space.TryUpdate("plugin.beta", first.Id,
                ServerScenario.MakeEntitySpec(label: "Hijacked"), out _, out _), Is.False,
                "Non-owner update must be rejected.");
            Assert.That(space.TryRemove("plugin.beta", first.Id, out _), Is.False,
                "Non-owner remove must be rejected.");
            Assert.That(space.Revision, Is.EqualTo(2u));
            Assert.That(space.TryGet(first.Id, out var intact, out string owner), Is.True);
            Assert.That(owner, Is.EqualTo("plugin.alpha"));
            Assert.That(intact.Label, Is.EqualTo("Alpha-1"));

            // Owner can update its own entity.
            Assert.That(space.TryUpdate("plugin.alpha", first.Id,
                ServerScenario.MakeEntitySpec(r: 10, g: 20, b: 30, label: "Alpha-Updated"),
                out var updated, out _), Is.True);
            Assert.That(updated.Label, Is.EqualTo("Alpha-Updated"));
            Assert.That(updated.R, Is.EqualTo((byte)10));
            Assert.That(space.Revision, Is.EqualTo(3u));

            // Fill remaining slots up to SpaceProtocol.MaxEntities (10 total) with max 48-byte UTF-8 labels.
            string maxUtf8Label = new string('灯', 16); // 16 chars, 48 UTF-8 bytes.
            for (int i = 2; i <= SpaceProtocol.MaxEntities; i++)
            {
                string ownerId = i <= 6 ? "plugin.alpha" : "plugin.beta";
                Assert.That(space.TrySpawn(ownerId,
                    ServerScenario.MakeEntitySpec(x: i * 0.5f, label: maxUtf8Label), out var created, out _), Is.True,
                    $"Entity #{i} within MaxEntities should spawn.");
                Assert.That(created.Id, Is.EqualTo((uint)i));
            }
            Assert.That(space.Count, Is.EqualTo(SpaceProtocol.MaxEntities));

            uint revisionAtCap = space.Revision;
            Assert.That(space.TrySpawn("plugin.beta",
                ServerScenario.MakeEntitySpec(label: "Overflow"), out _, out _), Is.False,
                "Spawning beyond MaxEntities must fail.");
            Assert.That(space.Count, Is.EqualTo(SpaceProtocol.MaxEntities));
            Assert.That(space.Revision, Is.EqualTo(revisionAtCap),
                "Rejected overflow spawn must not advance revision.");

            // Full 10-entity max-label snapshot must stay within single-UDP MaxPacketBytes (1200).
            byte[] fullSnapshot = space.BuildSnapshot(slot: 1, membership: 99u);
            Assert.That(fullSnapshot, Is.Not.Null);
            Assert.That(fullSnapshot.Length, Is.LessThanOrEqualTo(SpaceProtocol.MaxPacketBytes));
            Assert.That(SpaceProtocol.Valid(fullSnapshot), Is.True);
            Assert.That(SpaceProtocol.SnapshotCount(fullSnapshot), Is.EqualTo((byte)SpaceProtocol.MaxEntities));

            // RemoveByOwner deletes only plugin.alpha's entities and leaves plugin.beta's intact.
            var removedDeltas = new List<RoomSpace.DeltaRecord>();
            int removed = space.RemoveByOwner("plugin.alpha", removedDeltas);
            Assert.That(removed, Is.EqualTo(6));
            Assert.That(removedDeltas.Count, Is.EqualTo(6));
            Assert.That(space.Count, Is.EqualTo(4));
            Assert.That(space.TryGet(1u, out _, out _), Is.False);
            Assert.That(space.TryGet(7u, out _, out string remainingOwner), Is.True);
            Assert.That(remainingOwner, Is.EqualTo("plugin.beta"));
        }

        [Test]
        public void SpaceInteractRejectsExactDuplicateRequestIdAfterCooldown()
        {
            using var scenario = new ServerScenario(capacity: 2, startTime: 1_000);
            var lobby = scenario.Directory.Find(WorldDirectory.Lobby);
            Assert.That(lobby.Space.TrySpawn("test.owner",
                ServerScenario.MakeEntitySpec(interactable: true, x: 0f, y: 1.5f, z: 0f, label: "Button"),
                out var button, out _), Is.True);

            var alice = scenario.Endpoint(43010, "Alice");
            var lease = scenario.JoinAndBrowse(alice);
            var session = scenario.Sessions[lease.Slot];

            scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(1, mask: 1, x: 0f, y: 1.5f, z: 0f), lease.Membership));
            scenario.Send(alice, SpaceProtocol.ReadyPacket(lease.Membership, lobby.Space.Revision));

            var interactPacket = SpaceProtocol.InteractPacket(lease.Membership, requestId: 5, entityId: button.Id);
            scenario.Send(alice, interactPacket);
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.True,
                scenario.Describe("Initial synced in-range Interact(req=5) should succeed."));

            // Advance past cooldown while still within pose and sync windows, with no higher requestId sent.
            scenario.SetTime(1_000 + Session.InteractCooldownMs);
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Cooldown must have elapsed before replaying the exact same requestId."));

            scenario.Send(alice, interactPacket);
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Exact duplicate Interact(req=5) after cooldown must be rejected."));

            scenario.Send(alice, SpaceProtocol.InteractPacket(lease.Membership, requestId: 6, entityId: button.Id));
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.True,
                scenario.Describe("Positive control: immediate next Interact(req=6) should succeed."));
        }

        [Test]
        public void SpaceInteractRejectsUnsyncedOutOfOrderCooldownAndInvalidPose()
        {
            using var scenario = new ServerScenario(capacity: 2, startTime: 1_000);
            var lobby = scenario.Directory.Find(WorldDirectory.Lobby);
            Assert.That(lobby.Space.TrySpawn("test.owner",
                ServerScenario.MakeEntitySpec(interactable: true, x: 0f, y: 1.5f, z: 0f, label: "Button"),
                out var button, out _), Is.True);
            Assert.That(lobby.Space.TrySpawn("test.owner",
                ServerScenario.MakeEntitySpec(interactable: false, x: 0f, y: 1.5f, z: 0f, label: "Decor"),
                out var decor, out _), Is.True);
            uint rev = lobby.Space.Revision; // 3

            var alice = scenario.Endpoint(43011, "Alice");
            var lease = scenario.JoinAndBrowse(alice);
            var session = scenario.Sessions[lease.Slot];

            // Record valid close Pose at t=1000, but report stale revision (rev - 1): must reject.
            scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(1, mask: 1, x: 0f, y: 1.5f, z: 0f), lease.Membership));
            scenario.Send(alice, SpaceProtocol.ReadyPacket(lease.Membership, rev - 1));
            scenario.Send(alice, SpaceProtocol.InteractPacket(lease.Membership, requestId: 1, entityId: button.Id));
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Unsynced client reporting an older revision must not interact."));

            // Sync to exact room revision: Interact(req=5) succeeds.
            scenario.Send(alice, SpaceProtocol.ReadyPacket(lease.Membership, rev));
            scenario.Send(alice, SpaceProtocol.InteractPacket(lease.Membership, requestId: 5, entityId: button.Id));
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.True,
                scenario.Describe("Synced in-range client should have Interact(req=5) accepted."));

            // 1 ms before 200 ms cooldown ends (1199): req=6 is rate-limited and must not refresh lastInteractTime.
            scenario.SetTime(1_000 + Session.InteractCooldownMs - 1);
            scenario.Send(alice, SpaceProtocol.InteractPacket(lease.Membership, requestId: 6, entityId: button.Id));
            Assert.That(session.IsInteractRateLimited(1_000 + Session.InteractCooldownMs), Is.False,
                scenario.Describe("Cooldown-rejected Interact must not advance lastInteractTime."));

            // Past cooldown (1250): strictly older req=5 and req=4 (watermark advanced to 6) and non-interactable entity are rejected.
            scenario.SetTime(1_250);
            scenario.Send(alice, SpaceProtocol.InteractPacket(lease.Membership, requestId: 5, entityId: button.Id));
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Strictly older Interact requestId=5 (behind req=6) must be rejected."));

            scenario.Send(alice, SpaceProtocol.InteractPacket(lease.Membership, requestId: 4, entityId: button.Id));
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Out-of-order older Interact requestId=4 must be rejected."));

            scenario.Send(alice, SpaceProtocol.InteractPacket(lease.Membership, requestId: 7, entityId: decor.Id));
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Non-interactable entity must reject Interact."));

            // Fresh req=8 succeeds.
            scenario.Send(alice, SpaceProtocol.InteractPacket(lease.Membership, requestId: 8, entityId: button.Id));
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.True,
                scenario.Describe("Fresh Interact(req=8) after cooldown should be accepted."));

            // Pose expired (last pose was t=1000, PoseMaxAgeMs=2000 -> expired at t=3000): rejected.
            scenario.SetTime(1_000 + Session.PoseMaxAgeMs);
            scenario.Send(alice, SpaceProtocol.InteractPacket(lease.Membership, requestId: 9, entityId: button.Id));
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Interact with expired Pose must be rejected."));

            // Out-of-range Pose (20 m away): rejected.
            scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(2, mask: 1, x: 20f, y: 1.5f, z: 0f), lease.Membership));
            scenario.Send(alice, SpaceProtocol.InteractPacket(lease.Membership, requestId: 10, entityId: button.Id));
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Out-of-range Pose must reject Interact."));

            // Valid close Pose followed by mask=0 (tracking lost): must clear pose and reject Interact.
            scenario.SetTime(3_050);
            scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(3, mask: 1, x: 0f, y: 1.5f, z: 0f), lease.Membership));
            scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(4, mask: 0), lease.Membership));
            scenario.Send(alice, SpaceProtocol.InteractPacket(lease.Membership, requestId: 11, entityId: button.Id));
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Pose with mask=0 must clear tracking rather than reusing previous coordinates."));

            // Fresh close Pose restores interaction.
            scenario.SetTime(3_100);
            scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(5, mask: 1, x: 0f, y: 1.5f, z: 0f), lease.Membership));
            scenario.Send(alice, SpaceProtocol.InteractPacket(lease.Membership, requestId: 12, entityId: button.Id));
            Assert.That(session.IsInteractRateLimited(scenario.Now), Is.True,
                scenario.Describe("Fresh in-range Pose should allow Interact(req=12)."));
        }

        [Test]
        public void SpaceReadyDeliversSingleStepDeltaOrFullSnapshotWithVerifiedPayloads()
        {
            using var scenario = new ServerScenario(capacity: 4, startTime: 1_000);
            var lobby = scenario.Directory.Find(WorldDirectory.Lobby);
            var alice = scenario.Endpoint(43021, "Alice");
            var bob = scenario.Endpoint(43022, "Bob");
            var aliceLease = scenario.JoinAndBrowse(alice);
            var bobLease = scenario.JoinAndBrowse(bob);

            // Initial Ready(0) -> full Snapshot rev=1 with 0 entities and slot-based spawnX.
            int initMark = scenario.PacketCount;
            scenario.Send(alice, SpaceProtocol.ReadyPacket(aliceLease.Membership, 0));
            var initReplies = scenario.PacketsSince(initMark, alice);
            Assert.That(initReplies.Count, Is.EqualTo(1), scenario.Describe("Ready(0) should return one Snapshot."));
            byte[] snap1 = initReplies[0].Data;
            Assert.That(SpaceProtocol.Valid(snap1), Is.True);
            Assert.That(snap1[3], Is.EqualTo(SpaceProtocol.Snapshot));
            Assert.That(snap1[4], Is.EqualTo(aliceLease.Slot));
            Assert.That(SpaceProtocol.Membership(snap1), Is.EqualTo(aliceLease.Membership));
            Assert.That(SpaceProtocol.SnapshotRevision(snap1), Is.EqualTo(1u));
            Assert.That(SpaceProtocol.SnapshotSpawnX(snap1), Is.EqualTo(SpaceProtocol.SpawnX(aliceLease.Slot)));
            Assert.That(SpaceProtocol.SnapshotCount(snap1), Is.EqualTo((byte)0));

            // Up-to-date Ready(1) -> no redundant packet.
            int syncedMark = scenario.PacketCount;
            scenario.Send(alice, SpaceProtocol.ReadyPacket(aliceLease.Membership, 1));
            Assert.That(scenario.PacketsSince(syncedMark, alice), Is.Empty,
                scenario.Describe("Ready matching current revision should not send Snapshot or Delta."));

            // One mutation (rev 1 -> 2): Ready(1) recovers via single-step Upsert Delta.
            Assert.That(lobby.Space.TrySpawn("test.owner",
                ServerScenario.MakeEntitySpec(shape: SpaceProtocol.ShapeSphere, interactable: true,
                    x: 1f, y: 1.3f, z: 1.8f, r: 255, g: 200, b: 40, label: "Lamp On"),
                out var lamp, out _), Is.True);

            int singleStepMark = scenario.PacketCount;
            scenario.Send(alice, SpaceProtocol.ReadyPacket(aliceLease.Membership, 1));
            var singleStepReplies = scenario.PacketsSince(singleStepMark, alice);
            Assert.That(singleStepReplies.Count, Is.EqualTo(1));
            byte[] deltaUpsert = singleStepReplies[0].Data;
            Assert.That(SpaceProtocol.Valid(deltaUpsert), Is.True);
            Assert.That(deltaUpsert[3], Is.EqualTo(SpaceProtocol.Delta),
                scenario.Describe("Missing exactly 1 revision should return a Delta packet."));
            Assert.That(SpaceProtocol.DeltaFromRevision(deltaUpsert), Is.EqualTo(1u));
            Assert.That(SpaceProtocol.DeltaToRevision(deltaUpsert), Is.EqualTo(2u));
            Assert.That(SpaceProtocol.DeltaOp(deltaUpsert), Is.EqualTo(SpaceProtocol.OpUpsert));
            var deltaEntity = SpaceProtocol.ReadDeltaEntity(deltaUpsert);
            Assert.That(deltaEntity.Id, Is.EqualTo(lamp.Id));
            Assert.That(deltaEntity.Label, Is.EqualTo("Lamp On"));
            Assert.That(deltaEntity.R, Is.EqualTo((byte)255));
            Assert.That(deltaEntity.PosZ, Is.EqualTo(1.8f));

            // Two more mutations (rev 2 -> 3 -> 4): Ready(2) missed 2 revisions -> full Snapshot recovery.
            Assert.That(lobby.Space.TryUpdate("test.owner", lamp.Id,
                ServerScenario.MakeEntitySpec(shape: SpaceProtocol.ShapeSphere, interactable: true,
                    x: 1f, y: 1.3f, z: 1.8f, r: 70, g: 80, b: 90, label: "Lamp Off"),
                out _, out _), Is.True);
            Assert.That(lobby.Space.TrySpawn("test.owner",
                ServerScenario.MakeEntitySpec(shape: SpaceProtocol.ShapeCube, interactable: false,
                    x: -1f, y: 1f, z: 2f, r: 120, g: 130, b: 140, label: "Table"),
                out var table, out _), Is.True);
            Assert.That(lobby.Space.Revision, Is.EqualTo(4u));

            int multiStepMark = scenario.PacketCount;
            scenario.Send(alice, SpaceProtocol.ReadyPacket(aliceLease.Membership, 2));
            var multiStepReplies = scenario.PacketsSince(multiStepMark, alice);
            Assert.That(multiStepReplies.Count, Is.EqualTo(1));
            byte[] fullSnap = multiStepReplies[0].Data;
            Assert.That(SpaceProtocol.Valid(fullSnap), Is.True);
            Assert.That(fullSnap[3], Is.EqualTo(SpaceProtocol.Snapshot),
                scenario.Describe("Missing 2+ revisions must fall back to a full Snapshot."));
            Assert.That(SpaceProtocol.SnapshotRevision(fullSnap), Is.EqualTo(4u));
            Assert.That(SpaceProtocol.SnapshotCount(fullSnap), Is.EqualTo((byte)2));
            var snapEntities = SpaceProtocol.ReadSnapshotEntities(fullSnap);
            Assert.That(snapEntities[0].Id, Is.EqualTo(lamp.Id));
            Assert.That(snapEntities[0].Label, Is.EqualTo("Lamp Off"));
            Assert.That(snapEntities[0].R, Is.EqualTo((byte)70));
            Assert.That(snapEntities[1].Id, Is.EqualTo(table.Id));
            Assert.That(snapEntities[1].Shape, Is.EqualTo(SpaceProtocol.ShapeCube));
            Assert.That(snapEntities[1].Label, Is.EqualTo("Table"));

            // Remove entity #2 (rev 4 -> 5): Ready(4) recovers via single-step Remove Delta.
            Assert.That(lobby.Space.TryRemove("test.owner", table.Id, out _), Is.True);
            int removeStepMark = scenario.PacketCount;
            scenario.Send(alice, SpaceProtocol.ReadyPacket(aliceLease.Membership, 4));
            var removeReplies = scenario.PacketsSince(removeStepMark, alice);
            Assert.That(removeReplies.Count, Is.EqualTo(1));
            byte[] deltaRemove = removeReplies[0].Data;
            Assert.That(SpaceProtocol.Valid(deltaRemove), Is.True);
            Assert.That(deltaRemove[3], Is.EqualTo(SpaceProtocol.Delta));
            Assert.That(SpaceProtocol.DeltaFromRevision(deltaRemove), Is.EqualTo(4u));
            Assert.That(SpaceProtocol.DeltaToRevision(deltaRemove), Is.EqualTo(5u));
            Assert.That(SpaceProtocol.DeltaOp(deltaRemove), Is.EqualTo(SpaceProtocol.OpRemove));
            Assert.That(SpaceProtocol.DeltaRemovedId(deltaRemove), Is.EqualTo(table.Id));

            // Slot 2 late joiner receives Snapshot with SpawnX(2) == 2.0f and current single entity.
            int bobSnapMark = scenario.PacketCount;
            scenario.Send(bob, SpaceProtocol.ReadyPacket(bobLease.Membership, 0));
            var bobReplies = scenario.PacketsSince(bobSnapMark, bob);
            Assert.That(bobReplies.Count, Is.EqualTo(1));
            byte[] bobSnap = bobReplies[0].Data;
            Assert.That(SpaceProtocol.Valid(bobSnap), Is.True);
            Assert.That(bobSnap[3], Is.EqualTo(SpaceProtocol.Snapshot));
            Assert.That(bobSnap[4], Is.EqualTo(bobLease.Slot));
            Assert.That(SpaceProtocol.SnapshotRevision(bobSnap), Is.EqualTo(5u));
            Assert.That(SpaceProtocol.SnapshotSpawnX(bobSnap), Is.EqualTo(2.0f));
            var bobEntities = SpaceProtocol.ReadSnapshotEntities(bobSnap);
            Assert.That(bobEntities.Length, Is.EqualTo(1));
            Assert.That(bobEntities[0].Label, Is.EqualTo("Lamp Off"));
        }

        [Test]
        public void OldMembershipSpaceAndRoomPacketsDoNotPolluteNewRoom()
        {
            using var scenario = new ServerScenario(capacity: 4, startTime: 1_000);
            var lobby = scenario.Directory.Find(WorldDirectory.Lobby);
            Assert.That(lobby.Space.TrySpawn("test.owner",
                ServerScenario.MakeEntitySpec(x: 0f, y: 1.5f, z: 0f, label: "Lobby Orb"),
                out _, out _), Is.True);

            var alice = scenario.Endpoint(43031, "Alice");
            var bob = scenario.Endpoint(43032, "Bob");
            var aliceLease = scenario.JoinAndBrowse(alice);
            uint oldMembership = aliceLease.Membership;
            var sessionA = scenario.Sessions[aliceLease.Slot];

            // Alice syncs Lobby space, records Pose, and opts into Notices under oldMembership.
            scenario.Send(alice, SpaceProtocol.ReadyPacket(oldMembership, lobby.Space.Revision));
            scenario.Send(alice, NoticeProtocol.ReadyPacket(oldMembership));
            scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(1, mask: 1, x: 0f, y: 1.5f, z: 0f), oldMembership));
            Assert.That(sessionA.IsSpaceSynced(lobby.Space.Revision, scenario.Now), Is.True);
            Assert.That(sessionA.IsNoticeReady(scenario.Now), Is.True);

            // Alice creates and moves into room #2 (Lounge); Bob joins room #2 as well.
            int createMark = scenario.PacketCount;
            scenario.Send(alice, RoomProtocol.Command(2, oldMembership, RoomProtocol.Create, target: 1));
            var aliceIn2 = scenario.DecodeDirectory(scenario.PacketsSince(createMark, alice)[0].Data);
            Assert.That(aliceIn2.Result, Is.EqualTo(RoomProtocol.Ok));
            uint newMembership = aliceIn2.Membership;
            Assert.That(newMembership, Is.Not.EqualTo(oldMembership));
            Assert.That(sessionA.IsSpaceReady(scenario.Now), Is.False,
                scenario.Describe("Moving to room #2 must reset space sync state."));
            Assert.That(sessionA.IsNoticeReady(scenario.Now), Is.False,
                scenario.Describe("Moving to room #2 must reset notice state."));

            var room2 = scenario.Directory.Find(2);
            Assert.That(room2.Space.TrySpawn("test.owner",
                ServerScenario.MakeEntitySpec(x: 0f, y: 1.5f, z: 0f, label: "Lounge Lamp"),
                out var loungeLamp, out _), Is.True);

            var bobLease = scenario.JoinAndBrowse(bob);
            scenario.Send(bob, RoomProtocol.Command(2, bobLease.Membership, RoomProtocol.Join, target: 2));

            // Replay stale oldMembership packets (SpaceReady, Pose, Interact, NoticeReady): all must be ignored.
            int staleMark = scenario.PacketCount;
            scenario.Send(alice, SpaceProtocol.ReadyPacket(oldMembership, 0));
            scenario.Send(alice, SpaceProtocol.ReadyPacket(oldMembership, room2.Space.Revision));
            scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(2, mask: 1, x: 0f, y: 1.5f, z: 0f), oldMembership));
            scenario.Send(alice, SpaceProtocol.InteractPacket(oldMembership, requestId: 1, entityId: loungeLamp.Id));
            scenario.Send(alice, NoticeProtocol.ReadyPacket(oldMembership));

            Assert.That(scenario.PacketsSince(staleMark), Is.Empty,
                scenario.Describe("Old-membership packets must produce no replies and must not relay to room #2 peers."));
            Assert.That(sessionA.IsSpaceReady(scenario.Now), Is.False);
            Assert.That(sessionA.IsNoticeReady(scenario.Now), Is.False);
            Assert.That(sessionA.IsInteractRateLimited(scenario.Now), Is.False);

            // Positive control: newMembership SpaceReady returns ONLY room #2's snapshot ("Lounge Lamp").
            int newSnapMark = scenario.PacketCount;
            scenario.Send(alice, SpaceProtocol.ReadyPacket(newMembership, 0));
            var snapReplies = scenario.PacketsSince(newSnapMark, alice);
            Assert.That(snapReplies.Count, Is.EqualTo(1));
            byte[] room2Snap = snapReplies[0].Data;
            Assert.That(SpaceProtocol.Valid(room2Snap), Is.True);
            Assert.That(room2Snap[3], Is.EqualTo(SpaceProtocol.Snapshot));
            Assert.That(SpaceProtocol.Membership(room2Snap), Is.EqualTo(newMembership));
            Assert.That(SpaceProtocol.SnapshotRevision(room2Snap), Is.EqualTo(room2.Space.Revision));
            var room2Entities = SpaceProtocol.ReadSnapshotEntities(room2Snap);
            Assert.That(room2Entities.Length, Is.EqualTo(1));
            Assert.That(room2Entities[0].Label, Is.EqualTo("Lounge Lamp"),
                scenario.Describe("Room #2 snapshot must reflect room #2 entities, never Lobby entities."));

            // Sync room #2 revision, verify old-membership Pose did NOT carry into room #2, then send fresh Pose.
            scenario.Send(alice, SpaceProtocol.ReadyPacket(newMembership, room2.Space.Revision));
            scenario.Send(alice, SpaceProtocol.InteractPacket(newMembership, requestId: 1, entityId: loungeLamp.Id));
            Assert.That(sessionA.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Old-membership Pose must not satisfy room #2 interaction range."));

            int freshPoseMark = scenario.PacketCount;
            scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(3, mask: 1, x: 0f, y: 1.5f, z: 0f), newMembership));
            var bobPoses = scenario.PacketsSince(freshPoseMark, bob);
            Assert.That(bobPoses.Count, Is.EqualTo(1),
                scenario.Describe("Positive control: new-membership Pose should relay to Bob in room #2."));
            Assert.That(RoomProtocol.Unwrap(bobPoses[0].Data)[3], Is.EqualTo(Protocol.Pose));

            // Even after syncing room #2 with a fresh close Pose, oldMembership Interact must neither trigger cooldown nor consume req=2.
            scenario.Send(alice, SpaceProtocol.InteractPacket(oldMembership, requestId: 2, entityId: loungeLamp.Id));
            Assert.That(sessionA.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Old-membership Interact after room #2 sync and fresh Pose must not trigger cooldown."));

            scenario.Send(alice, SpaceProtocol.InteractPacket(newMembership, requestId: 2, entityId: loungeLamp.Id));
            Assert.That(sessionA.IsInteractRateLimited(scenario.Now), Is.True,
                scenario.Describe("Positive control: synced new-membership Interact with fresh Pose should succeed and not have req=2 consumed by old membership."));
        }

        private static byte[] Slice(byte[] source, int length)
        {
            var copy = new byte[length];
            Buffer.BlockCopy(source, 0, copy, 0, length);
            return copy;
        }

        private static byte[] AppendByte(byte[] source, byte extra)
        {
            var copy = new byte[source.Length + 1];
            Buffer.BlockCopy(source, 0, copy, 0, source.Length);
            copy[source.Length] = extra;
            return copy;
        }

        private static byte[] PatchByte(byte[] source, int index, byte value)
        {
            var copy = (byte[])source.Clone();
            copy[index] = value;
            return copy;
        }

        private static byte[] PatchUInt32(byte[] source, int index, uint value)
        {
            var copy = (byte[])source.Clone();
            BitConverter.GetBytes(value).CopyTo(copy, index);
            return copy;
        }

        private static byte[] PatchFloat(byte[] source, int index, float value)
        {
            var copy = (byte[])source.Clone();
            BitConverter.GetBytes(value).CopyTo(copy, index);
            return copy;
        }
    }
}
