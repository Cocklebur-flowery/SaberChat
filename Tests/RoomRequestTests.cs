using System;
using NUnit.Framework;

namespace SaberChat.Tests
{
    [TestFixture]
    [Category("R0b-B")]
    public sealed class RoomRequestTests
    {
        [Test]
        public void DuplicateCreateRequestCreatesOnlyOneRoomAndReplaysCachedOk()
        {
            using var scenario = new ServerScenario(capacity: 4, startTime: 1_000);
            var alice = scenario.Endpoint(42001, "Alice");
            var lease = scenario.JoinAndBrowse(alice);
            uint origin = lease.Membership;

            var createPacket = RoomProtocol.Command(request: 2, membership: origin, RoomProtocol.Create, target: 1);

            int firstMark = scenario.PacketCount;
            scenario.Send(alice, createPacket);
            var firstReplies = scenario.PacketsSince(firstMark, alice);
            Assert.That(firstReplies.Count, Is.EqualTo(1),
                scenario.Describe("Create should reply with one Directory snapshot."));
            var firstDir = scenario.DecodeDirectory(firstReplies[0].Data);

            Assert.That(firstDir.Request, Is.EqualTo(2u));
            Assert.That(firstDir.Result, Is.EqualTo(RoomProtocol.Ok),
                scenario.Describe("Initial Lounge create should succeed."));
            Assert.That(firstDir.RoomId, Is.EqualTo(2u),
                scenario.Describe("First created room should be #2."));
            Assert.That(firstDir.Membership, Is.Not.EqualTo(origin),
                scenario.Describe("Moving into a newly created room must issue a new membership."));
            Assert.That(firstDir.Rooms.Length, Is.EqualTo(2));
            Assert.That(firstDir.CountOf(WorldDirectory.Lobby), Is.EqualTo(0));
            Assert.That(firstDir.CountOf(2), Is.EqualTo(1));
            Assert.That(firstDir.Rooms[1].World, Is.EqualTo((byte)1));

            // Replay exact same Create packet (simulating UDP retry).
            int retryMark = scenario.PacketCount;
            scenario.Send(alice, createPacket);
            var retryReplies = scenario.PacketsSince(retryMark, alice);
            Assert.That(retryReplies.Count, Is.EqualTo(1),
                scenario.Describe("Duplicate Create should return one cached Directory snapshot."));
            var retryDir = scenario.DecodeDirectory(retryReplies[0].Data);

            Assert.That(retryDir.Request, Is.EqualTo(2u));
            Assert.That(retryDir.Result, Is.EqualTo(RoomProtocol.Ok),
                scenario.Describe("Duplicate Create must replay cached Ok."));
            Assert.That(retryDir.RoomId, Is.EqualTo(2u),
                scenario.Describe("Duplicate Create must keep Alice in room #2."));
            Assert.That(retryDir.Membership, Is.EqualTo(firstDir.Membership),
                scenario.Describe("Duplicate Create must not rotate membership."));
            Assert.That(retryDir.Rooms.Length, Is.EqualTo(2),
                scenario.Describe("Duplicate Create must not create room #3."));
            Assert.That(scenario.Directory.Rooms.Count, Is.EqualTo(2));
            Assert.That(retryDir.CountOf(WorldDirectory.Lobby), Is.EqualTo(0));
            Assert.That(retryDir.CountOf(2), Is.EqualTo(1));
        }

        [Test]
        public void EmptyRoomSurvivesOneMillisecondBeforeIdleExpiryAndLobbyPersists()
        {
            using var scenario = new ServerScenario(capacity: 4, startTime: 1_000);
            var alice = scenario.Endpoint(42011, "Alice");
            var lease = scenario.JoinAndBrowse(alice);

            // Alice moves to newly created room #2 at t=1000, leaving Lobby empty.
            int createMark = scenario.PacketCount;
            scenario.Send(alice, RoomProtocol.Command(2, lease.Membership, RoomProtocol.Create, target: 1));
            var created = scenario.DecodeDirectory(scenario.PacketsSince(createMark, alice)[0].Data);
            Assert.That(created.Result, Is.EqualTo(RoomProtocol.Ok));
            uint room2Membership = created.Membership;
            var room2 = scenario.Directory.Find(2);
            Assert.That(room2, Is.Not.Null);
            Assert.That(room2.Space.TrySpawn("test.owner", ServerScenario.MakeEntitySpec(), out _, out _), Is.True);

            // Keep Alice alive in room #2 for > IdleMs (30000 ms) while Lobby stays empty.
            uint poseSeq = 1;
            for (long t = 5_000; t <= 33_000; t += 4_000)
            {
                scenario.TickAt(t);
                scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(poseSeq++), room2Membership));
            }
            Assert.That(scenario.Directory.Find(WorldDirectory.Lobby), Is.Not.Null,
                scenario.Describe("Permanent Lobby must not be collected while empty for over 30 s."));
            Assert.That(scenario.Directory.Rooms.Count, Is.EqualTo(2));

            // Alice returns to Lobby at t=33000; room #2 is now empty (EmptySince = 33000).
            int returnMark = scenario.PacketCount;
            scenario.Send(alice, RoomProtocol.Command(3, room2Membership, RoomProtocol.Join, WorldDirectory.Lobby));
            var backLobby = scenario.DecodeDirectory(scenario.PacketsSince(returnMark, alice)[0].Data);
            Assert.That(backLobby.Result, Is.EqualTo(RoomProtocol.Ok));
            uint lobbyMembership = backLobby.Membership;
            Assert.That(room2.Count, Is.EqualTo(0));

            // Keep Alice alive until right before room #2's 30000 ms idle expiry (33000 + 30000 = 63000).
            for (long t = 37_000; t <= 61_000; t += 4_000)
            {
                scenario.TickAt(t);
                scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(poseSeq++), lobbyMembership));
            }

            // 1 ms before expiry (62999): room #2 must still exist.
            scenario.TickAt(33_000 + WorldDirectory.IdleMs - 1);
            Assert.That(scenario.Directory.Find(2), Is.SameAs(room2),
                scenario.Describe("Empty room #2 must still exist 1 ms before IdleMs expiry."));
            Assert.That(scenario.Directory.Rooms.Count, Is.EqualTo(2));

            int browseBeforeMark = scenario.PacketCount;
            scenario.Send(alice, RoomProtocol.Command(4, lobbyMembership, RoomProtocol.Browse, 0));
            var dirBefore = scenario.DecodeDirectory(scenario.PacketsSince(browseBeforeMark, alice)[0].Data);
            Assert.That(dirBefore.CountOf(2), Is.EqualTo(0),
                scenario.Describe("Browse 1 ms before expiry should still list empty room #2."));

            // Exact expiry (63000): room #2 is collected and its space cleared.
            scenario.TickAt(33_000 + WorldDirectory.IdleMs);
            Assert.That(scenario.Directory.Find(2), Is.Null,
                scenario.Describe("Empty room #2 must be destroyed at exact IdleMs boundary."));
            Assert.That(scenario.Directory.Rooms.Count, Is.EqualTo(1));
            Assert.That(room2.Space.Count, Is.EqualTo(0),
                scenario.Describe("Collected room must clear its RoomSpace entities."));

            // Even after Alice leaves and the server has zero players for > IdleMs, Lobby persists.
            scenario.Send(alice, RoomProtocol.Wrap(Protocol.Packet(Protocol.Leave), lobbyMembership));
            scenario.TickAt(63_000 + WorldDirectory.IdleMs + 1_000);
            Assert.That(scenario.Directory.Rooms.Count, Is.EqualTo(1),
                scenario.Describe("Lobby must persist even when the entire server is empty past IdleMs."));
            Assert.That(scenario.Directory.Rooms[0].Id, Is.EqualTo(WorldDirectory.Lobby));
            Assert.That(scenario.Directory.Rooms[0].Count, Is.EqualTo(0));
        }

        [TestCase(2u, 3u, 4u, TestName = "DelayedOldRequestAfterAccessDisabledReturnsStale_NormalSequence")]
        [TestCase(uint.MaxValue, 1u, 2u, TestName = "DelayedOldRequestAfterAccessDisabledReturnsStale_UIntWrapAround")]
        public void DelayedOldRequestAfterAccessDisabledReturnsStaleWithoutMovingPlayer(
            uint firstRequest, uint secondRequest, uint freshRequest)
        {
            using var scenario = ServerScenario.WithAccessPlugin(capacity: 4, startTime: 1_000);
            var alice = scenario.Endpoint(42021, "Alice");
            var bob = scenario.Endpoint(42022, "Bob");

            // Player A creates room #2 (Lounge) so #2 exists and is occupied by A.
            var aliceLease = scenario.JoinAndBrowse(alice);
            int aliceCreateMark = scenario.PacketCount;
            scenario.Send(alice, RoomProtocol.Command(2, aliceLease.Membership, RoomProtocol.Create, target: 1));
            var aliceIn2 = scenario.DecodeDirectory(scenario.PacketsSince(aliceCreateMark, alice)[0].Data);
            Assert.That(aliceIn2.Result, Is.EqualTo(RoomProtocol.Ok), scenario.Describe("Alice should create room #2."));
            Assert.That(aliceIn2.RoomId, Is.EqualTo(2u));
            uint aliceMembership = aliceIn2.Membership;

            // Player B stays in Lobby and opts into notices.
            var bobLease = scenario.JoinAndBrowse(bob);
            uint bobOrigin = bobLease.Membership;
            scenario.Send(bob, NoticeProtocol.ReadyPacket(bobOrigin));
            var sessionB = scenario.Sessions[bobLease.Slot];

            // 1. Bob requests Join #2 -> rejected by Access plugin.
            var firstJoinPacket = RoomProtocol.Command(firstRequest, bobOrigin, RoomProtocol.Join, target: 2);
            int reject1Mark = scenario.PacketCount;
            scenario.Send(bob, firstJoinPacket);
            var reject1Bob = scenario.PacketsSince(reject1Mark, bob);
            Assert.That(reject1Bob.Count, Is.EqualTo(2),
                scenario.Describe("First rejected Join #2 should send Directory(Unavailable) and Access Notice."));
            var reject1Dir = scenario.DecodeDirectory(reject1Bob[0].Data);
            Assert.That(reject1Dir.Request, Is.EqualTo(firstRequest));
            Assert.That(reject1Dir.Result, Is.EqualTo(RoomProtocol.Unavailable),
                scenario.Describe("Access plugin must reject Bob's first Join #2."));
            Assert.That(reject1Dir.RoomId, Is.EqualTo(WorldDirectory.Lobby));
            Assert.That(reject1Dir.Membership, Is.EqualTo(bobOrigin));
            Assert.That(reject1Dir.CountOf(WorldDirectory.Lobby), Is.EqualTo(1));
            Assert.That(reject1Dir.CountOf(2), Is.EqualTo(1));
            Assert.That(reject1Bob[1].Kind, Is.EqualTo(NoticeProtocol.Message));
            Assert.That(NoticeProtocol.Valid(reject1Bob[1].Data), Is.True);
            Assert.That(NoticeProtocol.ReadText(reject1Bob[1].Data), Does.Contain("#2"));
            Assert.That(scenario.PacketsSince(reject1Mark, alice), Is.Empty);

            // 2. Bob sends a second rejected mutation under the same origin (advances LastRequest).
            var secondRejectedPacket = RoomProtocol.Command(secondRequest, bobOrigin, RoomProtocol.Create,
                target: (uint)RoomProtocol.Worlds.Length);
            int reject2Mark = scenario.PacketCount;
            scenario.Send(bob, secondRejectedPacket);
            var reject2Bob = scenario.PacketsSince(reject2Mark, bob);
            Assert.That(reject2Bob.Count, Is.EqualTo(1));
            var reject2Dir = scenario.DecodeDirectory(reject2Bob[0].Data);
            Assert.That(reject2Dir.Request, Is.EqualTo(secondRequest));
            Assert.That(reject2Dir.Result, Is.EqualTo(RoomProtocol.Unavailable),
                scenario.Describe("Second invalid mutation must be rejected as Unavailable."));
            Assert.That(reject2Dir.RoomId, Is.EqualTo(WorldDirectory.Lobby));
            Assert.That(reject2Dir.Membership, Is.EqualTo(bobOrigin));
            Assert.That(reject2Dir.CountOf(WorldDirectory.Lobby), Is.EqualTo(1));
            Assert.That(reject2Dir.CountOf(2), Is.EqualTo(1));

            // 3. Disable Access plugin.
            Assert.That(scenario.DisablePlugin("saberchat.access"), Is.True,
                scenario.Describe("Disabling Access plugin should succeed."));

            // 4. Delayed replay of the FIRST Join #2 packet must return Stale and NOT move Bob.
            int replayMark = scenario.PacketCount;
            scenario.Send(bob, firstJoinPacket);
            var replayBob = scenario.PacketsSince(replayMark, bob);
            Assert.That(replayBob.Count, Is.EqualTo(1),
                scenario.Describe("Replayed older request should return only one Directory(Stale) packet."));
            var replayDir = scenario.DecodeDirectory(replayBob[0].Data);
            Assert.That(replayDir.Request, Is.EqualTo(firstRequest));
            Assert.That(replayDir.Result, Is.EqualTo(RoomProtocol.Stale),
                scenario.Describe("Delayed older request must return Stale instead of executing after Access disable."));
            Assert.That(replayDir.RoomId, Is.EqualTo(WorldDirectory.Lobby),
                scenario.Describe("Bob must remain in Lobby after Stale replay."));
            Assert.That(replayDir.Membership, Is.EqualTo(bobOrigin),
                scenario.Describe("Bob's membership must stay unchanged after Stale replay."));
            Assert.That(replayDir.CountOf(WorldDirectory.Lobby), Is.EqualTo(1),
                scenario.Describe("Lobby count must stay 1 after Stale replay."));
            Assert.That(replayDir.CountOf(2), Is.EqualTo(1),
                scenario.Describe("Room #2 count must stay 1 after Stale replay."));
            Assert.That(sessionB.Room.Id, Is.EqualTo(WorldDirectory.Lobby));
            Assert.That(sessionB.Membership, Is.EqualTo(bobOrigin));
            Assert.That(scenario.PacketsSince(replayMark, alice), Is.Empty,
                scenario.Describe("Alice in room #2 must not see any traffic from Bob's Stale replay."));

            // 5. A brand-new Join #2 request now succeeds cleanly.
            int freshMark = scenario.PacketCount;
            scenario.Send(bob, RoomProtocol.Command(freshRequest, bobOrigin, RoomProtocol.Join, target: 2));
            var freshBob = scenario.PacketsSince(freshMark, bob);
            Assert.That(freshBob.Count, Is.EqualTo(1));
            var freshDir = scenario.DecodeDirectory(freshBob[0].Data);
            Assert.That(freshDir.Request, Is.EqualTo(freshRequest));
            Assert.That(freshDir.Result, Is.EqualTo(RoomProtocol.Ok),
                scenario.Describe("Fresh Join #2 request after disabling Access should succeed."));
            Assert.That(freshDir.RoomId, Is.EqualTo(2u));
            Assert.That(freshDir.Membership, Is.Not.EqualTo(bobOrigin),
                scenario.Describe("Successful Join #2 must assign Bob a new membership."));
            Assert.That(freshDir.CountOf(WorldDirectory.Lobby), Is.EqualTo(0));
            Assert.That(freshDir.CountOf(2), Is.EqualTo(2));
            Assert.That(RoomProtocol.Peer(freshDir.Raw, aliceLease.Slot), Is.EqualTo(aliceMembership),
                scenario.Describe("Directory snapshot for room #2 must include Alice's membership."));
            Assert.That(RoomProtocol.Peer(freshDir.Raw, bobLease.Slot), Is.EqualTo(freshDir.Membership));
            Assert.That(sessionB.Room.Id, Is.EqualTo(2u));
            Assert.That(scenario.Directory.Find(WorldDirectory.Lobby).Count, Is.EqualTo(0));
            Assert.That(scenario.Directory.Find(2).Count, Is.EqualTo(2));
        }

        [Test]
        public void JoinMissingRoomAndWrongOriginKeepRoomAndMembershipUnchanged()
        {
            using var scenario = new ServerScenario(capacity: 4, startTime: 1_000);
            var alice = scenario.Endpoint(42031, "Alice");
            var lease = scenario.JoinAndBrowse(alice);
            uint origin = lease.Membership;

            // Missing room -> NotFound, membership and lobby count unchanged.
            var missingPacket = RoomProtocol.Command(2, origin, RoomProtocol.Join, target: 99);
            int notFoundMark = scenario.PacketCount;
            scenario.Send(alice, missingPacket);
            var notFoundDir = scenario.DecodeDirectory(scenario.PacketsSince(notFoundMark, alice)[0].Data);
            Assert.That(notFoundDir.Result, Is.EqualTo(RoomProtocol.NotFound),
                scenario.Describe("Joining a non-existent room should return NotFound."));
            Assert.That(notFoundDir.RoomId, Is.EqualTo(WorldDirectory.Lobby));
            Assert.That(notFoundDir.Membership, Is.EqualTo(origin));
            Assert.That(notFoundDir.CountOf(WorldDirectory.Lobby), Is.EqualTo(1));

            // Exact retry of rejected NotFound replays cached NotFound.
            int retryMark = scenario.PacketCount;
            scenario.Send(alice, missingPacket);
            var retryDir = scenario.DecodeDirectory(scenario.PacketsSince(retryMark, alice)[0].Data);
            Assert.That(retryDir.Result, Is.EqualTo(RoomProtocol.NotFound));
            Assert.That(retryDir.Membership, Is.EqualTo(origin));

            // Wrong origin membership -> Stale, no room created.
            int staleOriginMark = scenario.PacketCount;
            uint wrongOrigin = origin == uint.MaxValue ? 1u : origin + 1u;
            scenario.Send(alice, RoomProtocol.Command(3, wrongOrigin, RoomProtocol.Create, target: 1));
            var staleDir = scenario.DecodeDirectory(scenario.PacketsSince(staleOriginMark, alice)[0].Data);
            Assert.That(staleDir.Result, Is.EqualTo(RoomProtocol.Stale),
                scenario.Describe("Request with mismatched origin membership must return Stale."));
            Assert.That(staleDir.RoomId, Is.EqualTo(WorldDirectory.Lobby));
            Assert.That(staleDir.Membership, Is.EqualTo(origin));
            Assert.That(scenario.Directory.Rooms.Count, Is.EqualTo(1));
        }
    }
}
