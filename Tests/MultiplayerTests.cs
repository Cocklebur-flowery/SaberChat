using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using NUnit.Framework;

namespace SaberChat.Tests
{
    [TestFixture]
    [Category("R0c-D")]
    [NonParallelizable]
    public sealed class MultiplayerTests
    {
        [Test]
        public void SameRoomRelayLoungeLampLateJoinRoomIsolationAndReconnect()
        {
            string tempDir;
            using (var server = LoopbackServer.Create())
            {
                tempDir = server.TempDirectory;
                server.StageExamplePlugin("LoungeLamp");
                server.Start();

                using var alice = new LoopbackClient("Alice", server);
                using var bob = new LoopbackClient("Bob", server);
                using var charlie = new LoopbackClient("Charlie", server);

                // Alice creates room #2 (Lounge -> LoungeLamp spawns initial OFF lamp) and Bob joins #2.
                alice.JoinAndBrowse(1);
                bob.JoinAndBrowse(1);

                var aliceIn2 = alice.CreateRoom(2, world: 1);
                Assert.That(aliceIn2.Result, Is.EqualTo(RoomProtocol.Ok), alice.Describe("Alice should create Lounge #2."));
                Assert.That(aliceIn2.RoomId, Is.EqualTo(2u));

                var bobIn2 = bob.JoinRoom(2, roomId: 2);
                Assert.That(bobIn2.Result, Is.EqualTo(RoomProtocol.Ok), bob.Describe("Bob should join Lounge #2."));
                Assert.That(bobIn2.RoomId, Is.EqualTo(2u));
                Assert.That(bobIn2.CountOf(2), Is.EqualTo(2));

                alice.EnableVoice();
                alice.EnableStatus();
                bob.EnableVoice();
                bob.EnableStatus();

                // Both sync SpaceReady(0) and verify initial OFF lamp state.
                uint lampId = ExpectInitialLampSnapshot(alice, expectedRevision: 2u, expectedOn: false);
                uint bobLampId = ExpectInitialLampSnapshot(bob, expectedRevision: 2u, expectedOn: false);
                Assert.That(bobLampId, Is.EqualTo(lampId));
                alice.SendSpaceReady(2);
                bob.SendSpaceReady(2);

                // Interleave Pose, synthetic Voice, song Status, and LoungeLamp toggle in room #2.
                int aliceMark = alice.ReceivedCount;
                int bobMark = bob.ReceivedCount;

                float alicePoseX = 1f - SpaceProtocol.SpawnX(alice.Slot);
                float bobPoseX = 1f - SpaceProtocol.SpawnX(bob.Slot);
                alice.SendPose(sequence: 1, mask: 1, x: alicePoseX, y: 1.3f, z: 1.8f);
                bob.SendPose(sequence: 1, mask: 1, x: bobPoseX, y: 1.3f, z: 1.8f);
                alice.SendVoice(sequence: 10, payloadByte: 0xA1, payloadLength: 24);
                bob.SendVoice(sequence: 20, payloadByte: 0xB2, payloadLength: 20);
                alice.SendStatus(sequence: 30, Protocol.Playing, difficulty: 3, elapsed: 42, total: 210, title: "Saber Anthem");
                bob.SendStatus(sequence: 40, Protocol.Paused, difficulty: 1, elapsed: 15, total: 120, title: "Warmup Beat");
                alice.SendSpaceInteract(requestId: 1, entityId: lampId);

                // Verify Bob received Alice's Pose, Voice, Status, and lamp-ON Delta with exact payloads & memberships.
                ExpectScopedPose(bob, bobMark, alice, expectedSeq: 1, expectedX: alicePoseX, expectedY: 1.3f, expectedZ: 1.8f);
                ExpectScopedVoice(bob, bobMark, alice, expectedSeq: 10, expectedByte: 0xA1, expectedLength: 24);
                ExpectScopedStatus(bob, bobMark, alice, expectedSeq: 30, expectedState: Protocol.Playing,
                    expectedDifficulty: 3, expectedElapsed: 42, expectedTotal: 210, expectedTitle: "Saber Anthem");
                ExpectLampDelta(bob, bobMark, expectedFromRev: 2u, expectedToRev: 3u, lampId, expectedOn: true);

                // Verify Alice received Bob's Pose, Voice, Status, and lamp-ON Delta.
                ExpectScopedPose(alice, aliceMark, bob, expectedSeq: 1, expectedX: bobPoseX, expectedY: 1.3f, expectedZ: 1.8f);
                ExpectScopedVoice(alice, aliceMark, bob, expectedSeq: 20, expectedByte: 0xB2, expectedLength: 20);
                ExpectScopedStatus(alice, aliceMark, bob, expectedSeq: 40, expectedState: Protocol.Paused,
                    expectedDifficulty: 1, expectedElapsed: 15, expectedTotal: 120, expectedTitle: "Warmup Beat");
                ExpectLampDelta(alice, aliceMark, expectedFromRev: 2u, expectedToRev: 3u, lampId, expectedOn: true);

                alice.SendSpaceReady(3);
                bob.SendSpaceReady(3);

                // Late joiner Charlie enters room #2 and immediately observes lamp ON via SpaceSnapshot.
                charlie.JoinAndBrowse(1);
                var charlieIn2 = charlie.JoinRoom(2, roomId: 2);
                Assert.That(charlieIn2.Result, Is.EqualTo(RoomProtocol.Ok));
                Assert.That(charlieIn2.CountOf(2), Is.EqualTo(3));
                charlie.EnableVoice();
                charlie.EnableStatus();
                uint charlieLampId = ExpectInitialLampSnapshot(charlie, expectedRevision: 3u, expectedOn: true);
                Assert.That(charlieLampId, Is.EqualTo(lampId));
                charlie.SendSpaceReady(3);

                // Split rooms: Bob moves to Lobby #1 while Alice and Charlie stay in #2.
                uint bobOldRoom2Membership = bob.Membership;
                int aliceBobLeftMark = alice.ReceivedCount;
                var bobInLobby = bob.JoinRoom(3, WorldDirectory.Lobby);
                Assert.That(bobInLobby.Result, Is.EqualTo(RoomProtocol.Ok));
                Assert.That(bobInLobby.RoomId, Is.EqualTo(WorldDirectory.Lobby));
                ExpectScopedLeave(alice, aliceBobLeftMark, bob.Slot, bobOldRoom2Membership);

                // Re-arm Bob's SpaceReady in Lobby #1 before taking bobIsolationMark so any wrong
                // cross-room SpaceDelta broadcast from room #2 will definitely be sent to Bob and caught.
                uint bobLobbyRev = ExpectEmptySpaceSnapshot(bob);
                bob.SendSpaceReady(bobLobbyRev);
                var bobSyncedLobby = bob.Browse(4);
                Assert.That(bobSyncedLobby.Result, Is.EqualTo(RoomProtocol.Ok));
                Assert.That(bobSyncedLobby.RoomId, Is.EqualTo(WorldDirectory.Lobby));
                Assert.That(bobSyncedLobby.Membership, Is.EqualTo(bobInLobby.Membership));

                // Isolation check: send Pose, Voice, Status, and lamp toggle inside room #2;
                // confirm Charlie & Alice receive all 4, while Bob receives ZERO cross-room packets.
                int bobIsolationMark = bob.ReceivedCount;
                int charlieIsolationMark = charlie.ReceivedCount;
                int aliceLampOffMark = alice.ReceivedCount;

                float charliePoseX = 1f - SpaceProtocol.SpawnX(charlie.Slot);
                alice.SendPose(sequence: 2, mask: 1, x: alicePoseX, y: 1.3f, z: 1.8f);
                alice.SendVoice(sequence: 11, payloadByte: 0xC3, payloadLength: 18);
                alice.SendStatus(sequence: 31, Protocol.Playing, difficulty: 4, elapsed: 99, total: 200, title: "Room2 Secret");
                charlie.SendPose(sequence: 1, mask: 1, x: charliePoseX, y: 1.3f, z: 1.8f);
                charlie.SendSpaceInteract(requestId: 1, entityId: lampId);

                // Positive control inside room #2: Charlie receives all 4 events and Alice receives lamp OFF delta.
                ExpectScopedPose(charlie, charlieIsolationMark, alice, expectedSeq: 2, expectedX: alicePoseX, expectedY: 1.3f, expectedZ: 1.8f);
                ExpectScopedVoice(charlie, charlieIsolationMark, alice, expectedSeq: 11, expectedByte: 0xC3, expectedLength: 18);
                ExpectScopedStatus(charlie, charlieIsolationMark, alice, expectedSeq: 31, expectedState: Protocol.Playing,
                    expectedDifficulty: 4, expectedElapsed: 99, expectedTotal: 200, expectedTitle: "Room2 Secret");
                ExpectLampDelta(charlie, charlieIsolationMark, expectedFromRev: 3u, expectedToRev: 4u, lampId, expectedOn: false);
                ExpectLampDelta(alice, aliceLampOffMark, expectedFromRev: 3u, expectedToRev: 4u, lampId, expectedOn: false);

                // Protocol barrier on Bob: wait for server console barrier + Bob's Browse(5),
                // then assert Bob's COMPLETE unfiltered packet list contains ONLY Browse(5)'s Directory reply.
                server.SyncConsole();
                var bobBarrier = bob.Browse(5);
                Assert.That(bobBarrier.Result, Is.EqualTo(RoomProtocol.Ok));
                Assert.That(bobBarrier.RoomId, Is.EqualTo(WorldDirectory.Lobby));
                Assert.That(bobBarrier.Membership, Is.EqualTo(bobInLobby.Membership));
                var allBobPackets = bob.ReceivedSince(bobIsolationMark);
                Assert.That(allBobPackets.Count, Is.EqualTo(1),
                    bob.Describe($"Bob in Lobby #1 must receive ZERO cross-room packets from room #2 (got {allBobPackets.Count} packets)."));
                Assert.That(allBobPackets[0].Kind, Is.EqualTo(RoomProtocol.Directory));
                Assert.That(RoomProtocol.Read(allBobPackets[0].Data, 5), Is.EqualTo(5u));

                // Positive liveness control for Bob in Lobby #1: Charlie moves to Lobby and sends Pose/Voice/Status.
                var charlieInLobby = charlie.JoinRoom(3, WorldDirectory.Lobby);
                Assert.That(charlieInLobby.Result, Is.EqualTo(RoomProtocol.Ok));
                int bobLobbyLiveMark = bob.ReceivedCount;
                charlie.SendPose(sequence: 2, mask: 1, x: 0.5f, y: 1.6f, z: -0.5f);
                charlie.SendVoice(sequence: 21, payloadByte: 0xD4, payloadLength: 16);
                charlie.SendStatus(sequence: 41, Protocol.Playing, difficulty: 2, elapsed: 5, total: 90, title: "Lobby Live");
                ExpectScopedPose(bob, bobLobbyLiveMark, charlie, expectedSeq: 2, expectedX: 0.5f, expectedY: 1.6f, expectedZ: -0.5f);
                ExpectScopedVoice(bob, bobLobbyLiveMark, charlie, expectedSeq: 21, expectedByte: 0xD4, expectedLength: 16);
                ExpectScopedStatus(bob, bobLobbyLiveMark, charlie, expectedSeq: 41, expectedState: Protocol.Playing,
                    expectedDifficulty: 2, expectedElapsed: 5, expectedTotal: 90, expectedTitle: "Lobby Live");

                // Leave and reconnect Charlie, then rejoin room #2 and positively verify full relay + lamp toggle.
                uint charlieOldMembership = charlie.Membership;
                byte charlieOldSlot = charlie.Slot;
                int bobCharlieLeaveMark = bob.ReceivedCount;
                charlie.SendLeave();
                ExpectScopedLeave(bob, bobCharlieLeaveMark, charlieOldSlot, charlieOldMembership);

                var reconnectedDir = charlie.JoinAndBrowse(1);
                Assert.That(reconnectedDir.Membership, Is.Not.EqualTo(charlieOldMembership),
                    charlie.Describe("Reconnected client must receive a fresh membership."));
                var charlieBackIn2 = charlie.JoinRoom(2, roomId: 2);
                Assert.That(charlieBackIn2.Result, Is.EqualTo(RoomProtocol.Ok));
                Assert.That(charlieBackIn2.CountOf(2), Is.EqualTo(2));
                charlie.EnableVoice();
                charlie.EnableStatus();

                // Reconnected Charlie syncs current OFF lamp (rev=4), then toggles lamp back ON (4->5).
                ExpectInitialLampSnapshot(charlie, expectedRevision: 4u, expectedOn: false);
                charlie.SendSpaceReady(4);
                alice.SendSpaceReady(4);
                alice.Browse(9);
                charlie.Browse(9);

                int aliceAfterReconnectMark = alice.ReceivedCount;
                float charlieNewPoseX = 1f - SpaceProtocol.SpawnX(charlie.Slot);
                charlie.SendPose(sequence: 1, mask: 1, x: charlieNewPoseX, y: 1.3f, z: 1.8f);
                charlie.SendVoice(sequence: 1, payloadByte: 0xE5, payloadLength: 16);
                charlie.SendStatus(sequence: 1, Protocol.Playing, difficulty: 0, elapsed: 1, total: 60, title: "Back Online");
                charlie.SendSpaceInteract(requestId: 1, entityId: lampId);

                ExpectScopedPose(alice, aliceAfterReconnectMark, charlie, expectedSeq: 1,
                    expectedX: charlieNewPoseX, expectedY: 1.3f, expectedZ: 1.8f);
                ExpectScopedVoice(alice, aliceAfterReconnectMark, charlie, expectedSeq: 1, expectedByte: 0xE5, expectedLength: 16);
                ExpectScopedStatus(alice, aliceAfterReconnectMark, charlie, expectedSeq: 1, expectedState: Protocol.Playing,
                    expectedDifficulty: 0, expectedElapsed: 1, expectedTotal: 60, expectedTitle: "Back Online");
                ExpectLampDelta(alice, aliceAfterReconnectMark, expectedFromRev: 4u, expectedToRev: 5u, lampId, expectedOn: true);

                Assert.That(server.Stop(), Is.EqualTo(0), server.FormatDiagnostics());
            }

            Assert.That(Directory.Exists(tempDir), Is.False,
                $"Temporary server directory '{tempDir}' must be deleted after Dispose.");
        }

        private sealed class SimulatedTestFailureException : Exception
        {
            internal SimulatedTestFailureException() : base("Simulated test failure while server is running.") { }
        }

        [Test]
        public void ExceptionAndCancellationReleaseServerProcessPortsAndTempDirectory()
        {
            // 1. Specific simulated exception after server start must stop our child, free port, and delete temp dir.
            string exceptionTempDir = null;
            bool exceptionServerStarted = false;
            Assert.Throws<SimulatedTestFailureException>(() =>
            {
                using var server = LoopbackServer.Create();
                exceptionTempDir = server.TempDirectory;
                server.StageExamplePlugin("Welcome");
                server.Start();
                exceptionServerStarted = true;
                throw new SimulatedTestFailureException();
            });

            Assert.That(exceptionServerStarted, Is.True, "Server must have started before simulated exception.");
            Assert.That(exceptionTempDir, Is.Not.Null);
            Assert.That(Directory.Exists(exceptionTempDir), Is.False,
                "Exception unwind must delete the server's temporary directory.");
            AssertUdpPortAvailable();

            // 2. Cancellation during wait must unwind cleanly, stop our child process, and free port & temp dir.
            string cancelTempDir = null;
            bool cancelServerStarted = false;
            using (var cts = new CancellationTokenSource())
            {
                var ex = Assert.Throws<OperationCanceledException>(() =>
                {
                    using var server = LoopbackServer.Create();
                    cancelTempDir = server.TempDirectory;
                    server.StageExamplePlugin("Welcome");
                    server.Start();
                    cancelServerStarted = true;
                    cts.Cancel();
                    server.WaitForStdout(server.StdoutCount, _ => false, timeoutMs: 5_000, ct: cts.Token);
                });
                Assert.That(ex.CancellationToken, Is.EqualTo(cts.Token));
            }

            Assert.That(cancelServerStarted, Is.True, "Server must have started before cancellation.");
            Assert.That(cancelTempDir, Is.Not.Null);
            Assert.That(Directory.Exists(cancelTempDir), Is.False,
                "Cancellation unwind must delete the server's temporary directory.");

            // 3. Pre-cancelled Start must not leak a process or temporary directory.
            string preCancelTempDir = null;
            using (var preCancelled = new CancellationTokenSource())
            {
                preCancelled.Cancel();
                var ex = Assert.Throws<OperationCanceledException>(() =>
                {
                    using var server = LoopbackServer.Create();
                    preCancelTempDir = server.TempDirectory;
                    server.Start(ct: preCancelled.Token);
                });
                Assert.That(ex.CancellationToken, Is.EqualTo(preCancelled.Token));
            }
            Assert.That(Directory.Exists(preCancelTempDir), Is.False,
                "Pre-cancelled Start must delete its temporary directory.");

            // Positive verification: a fresh server binds 127.0.0.1:38408 immediately and stops cleanly.
            using (var fresh = LoopbackServer.Create())
            {
                fresh.Start();
                Assert.That(fresh.Stop(), Is.EqualTo(0), fresh.FormatDiagnostics());
            }
        }

        private static void AssertUdpPortAvailable()
        {
            using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, Protocol.Port));
            Assert.That(((IPEndPoint)probe.Client.LocalEndPoint).Port, Is.EqualTo(Protocol.Port));
        }

        private static uint ExpectEmptySpaceSnapshot(LoopbackClient client)
        {
            int mark = client.ReceivedCount;
            client.SendSpaceReady(0);
            var pkt = client.WaitForPacket(mark,
                p => SpaceProtocol.IsSpace(p) && p[3] == SpaceProtocol.Snapshot &&
                     SpaceProtocol.Membership(p) == client.Membership,
                description: "empty Lobby SpaceSnapshot");
            Assert.That(SpaceProtocol.Valid(pkt.Data), Is.True, client.Describe("Lobby Snapshot must pass SpaceProtocol.Valid."));
            Assert.That(pkt.Slot, Is.EqualTo(client.Slot));
            Assert.That(SpaceProtocol.Membership(pkt.Data), Is.EqualTo(client.Membership));
            Assert.That(SpaceProtocol.SnapshotSpawnX(pkt.Data), Is.EqualTo(SpaceProtocol.SpawnX(client.Slot)));
            Assert.That(SpaceProtocol.SnapshotCount(pkt.Data), Is.EqualTo((byte)0),
                client.Describe("Lobby should contain 0 entities."));
            return SpaceProtocol.SnapshotRevision(pkt.Data);
        }

        private static uint ExpectInitialLampSnapshot(LoopbackClient client, uint expectedRevision, bool expectedOn)
        {
            int mark = client.ReceivedCount;
            client.SendSpaceReady(0);
            var pkt = client.WaitForPacket(mark,
                p => SpaceProtocol.IsSpace(p) && p[3] == SpaceProtocol.Snapshot &&
                     SpaceProtocol.Membership(p) == client.Membership,
                description: $"SpaceSnapshot rev={expectedRevision}");
            Assert.That(SpaceProtocol.Valid(pkt.Data), Is.True, client.Describe("Snapshot must pass SpaceProtocol.Valid."));
            Assert.That(pkt.Slot, Is.EqualTo(client.Slot));
            Assert.That(SpaceProtocol.SnapshotRevision(pkt.Data), Is.EqualTo(expectedRevision));
            Assert.That(SpaceProtocol.SnapshotSpawnX(pkt.Data), Is.EqualTo(SpaceProtocol.SpawnX(client.Slot)));
            var entities = SpaceProtocol.ReadSnapshotEntities(pkt.Data);
            Assert.That(entities.Length, Is.EqualTo(1), client.Describe("Lounge should contain exactly one LoungeLamp."));
            AssertLampEntity(entities[0], expectedOn, client);
            return entities[0].Id;
        }

        private static void ExpectLampDelta(LoopbackClient client, int fromIndex,
            uint expectedFromRev, uint expectedToRev, uint lampId, bool expectedOn)
        {
            var pkt = client.WaitForPacket(fromIndex,
                p => SpaceProtocol.IsSpace(p) && p[3] == SpaceProtocol.Delta &&
                     SpaceProtocol.Membership(p) == client.Membership &&
                     SpaceProtocol.DeltaToRevision(p) == expectedToRev,
                description: $"SpaceDelta {expectedFromRev}->{expectedToRev} lampOn={expectedOn}");
            Assert.That(SpaceProtocol.Valid(pkt.Data), Is.True, client.Describe("Delta must pass SpaceProtocol.Valid."));
            Assert.That(SpaceProtocol.DeltaFromRevision(pkt.Data), Is.EqualTo(expectedFromRev));
            Assert.That(SpaceProtocol.DeltaOp(pkt.Data), Is.EqualTo(SpaceProtocol.OpUpsert));
            var entity = SpaceProtocol.ReadDeltaEntity(pkt.Data);
            Assert.That(entity.Id, Is.EqualTo(lampId));
            AssertLampEntity(entity, expectedOn, client);
        }

        private static void AssertLampEntity(SpaceProtocol.EntityData entity, bool expectedOn, LoopbackClient client)
        {
            Assert.That(entity.Shape, Is.EqualTo(SpaceProtocol.ShapeSphere), client.Describe("Lamp shape mismatch."));
            Assert.That(entity.Interactable, Is.True, client.Describe("Lamp must be interactable."));
            Assert.That(entity.Label, Is.EqualTo(expectedOn ? "休息室灯 · 开" : "休息室灯 · 关"),
                client.Describe("Lamp label state mismatch."));
            Assert.That(entity.R, Is.EqualTo(expectedOn ? (byte)255 : (byte)88));
            Assert.That(entity.G, Is.EqualTo(expectedOn ? (byte)214 : (byte)96));
            Assert.That(entity.B, Is.EqualTo(expectedOn ? (byte)92 : (byte)118));
        }

        private static void ExpectScopedPose(LoopbackClient receiver, int fromIndex, LoopbackClient sender,
            uint expectedSeq, float expectedX, float expectedY, float expectedZ)
        {
            var pkt = receiver.WaitForPacket(fromIndex, p =>
            {
                if (p.Length < 18 || p[3] != RoomProtocol.Scoped) return false;
                var inner = RoomProtocol.Unwrap(p);
                return inner.Length == 94 && inner[3] == Protocol.Pose &&
                       inner[4] == sender.Slot && BitConverter.ToUInt32(inner, 6) == expectedSeq;
            }, description: $"Scoped Pose(seq={expectedSeq}) from {sender.Name}");

            Assert.That(Protocol.Valid(pkt.Data), Is.True);
            Assert.That(RoomProtocol.Read(pkt.Data, 5), Is.EqualTo(receiver.Membership));
            Assert.That(RoomProtocol.Read(pkt.Data, 9), Is.EqualTo(sender.Membership));
            var inner = RoomProtocol.Unwrap(pkt.Data);
            Assert.That(BitConverter.ToSingle(inner, 10), Is.EqualTo(expectedX));
            Assert.That(BitConverter.ToSingle(inner, 14), Is.EqualTo(expectedY));
            Assert.That(BitConverter.ToSingle(inner, 18), Is.EqualTo(expectedZ));
        }

        private static void ExpectScopedVoice(LoopbackClient receiver, int fromIndex, LoopbackClient sender,
            uint expectedSeq, byte expectedByte, int expectedLength)
        {
            var pkt = receiver.WaitForPacket(fromIndex, p =>
            {
                if (p.Length < 18 || p[3] != RoomProtocol.Scoped) return false;
                var inner = RoomProtocol.Unwrap(p);
                return inner.Length > Protocol.AudioHeader && inner[3] == Protocol.Voice &&
                       inner[4] == sender.Slot && BitConverter.ToUInt32(inner, 5) == expectedSeq;
            }, description: $"Scoped Voice(seq={expectedSeq}) from {sender.Name}");

            Assert.That(Protocol.Valid(pkt.Data), Is.True);
            Assert.That(RoomProtocol.Read(pkt.Data, 5), Is.EqualTo(receiver.Membership));
            Assert.That(RoomProtocol.Read(pkt.Data, 9), Is.EqualTo(sender.Membership));
            var inner = RoomProtocol.Unwrap(pkt.Data);
            Assert.That(inner.Length, Is.EqualTo(Protocol.AudioHeader + expectedLength));
            for (int i = 0; i < expectedLength; i++)
                Assert.That(inner[Protocol.AudioHeader + i], Is.EqualTo(expectedByte));
        }

        private static void ExpectScopedStatus(LoopbackClient receiver, int fromIndex, LoopbackClient sender,
            uint expectedSeq, byte expectedState, byte expectedDifficulty, ushort expectedElapsed,
            ushort expectedTotal, string expectedTitle)
        {
            var pkt = receiver.WaitForPacket(fromIndex, p =>
            {
                if (p.Length < 18 || p[3] != RoomProtocol.Scoped) return false;
                var inner = RoomProtocol.Unwrap(p);
                return inner.Length >= 10 && inner[3] == Protocol.Status &&
                       inner[4] == sender.Slot && BitConverter.ToUInt32(inner, 5) == expectedSeq;
            }, description: $"Scoped Status(seq={expectedSeq}) from {sender.Name}");

            Assert.That(Protocol.Valid(pkt.Data), Is.True);
            Assert.That(RoomProtocol.Read(pkt.Data, 5), Is.EqualTo(receiver.Membership));
            Assert.That(RoomProtocol.Read(pkt.Data, 9), Is.EqualTo(sender.Membership));
            var inner = RoomProtocol.Unwrap(pkt.Data);
            Assert.That(inner[9], Is.EqualTo(expectedState));
            Assert.That(inner[10], Is.EqualTo(expectedDifficulty));
            Assert.That(BitConverter.ToUInt16(inner, 11), Is.EqualTo(expectedElapsed));
            Assert.That(BitConverter.ToUInt16(inner, 13), Is.EqualTo(expectedTotal));
            Assert.That(Protocol.SongTitle(inner), Is.EqualTo(expectedTitle));
        }

        private static void ExpectScopedLeave(LoopbackClient receiver, int fromIndex, byte departedSlot, uint departedMembership)
        {
            var pkt = receiver.WaitForPacket(fromIndex, p =>
            {
                if (p.Length < 18 || p[3] != RoomProtocol.Scoped) return false;
                var inner = RoomProtocol.Unwrap(p);
                return inner.Length == 5 && inner[3] == Protocol.Leave && inner[4] == departedSlot;
            }, description: $"Scoped Leave(slot={departedSlot})");

            Assert.That(RoomProtocol.Read(pkt.Data, 5), Is.EqualTo(receiver.Membership));
            Assert.That(RoomProtocol.Read(pkt.Data, 9), Is.EqualTo(departedMembership));
        }
    }
}
