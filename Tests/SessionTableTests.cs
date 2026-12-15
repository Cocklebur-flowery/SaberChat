using System;
using System.Net;
using NUnit.Framework;

namespace SaberChat.Tests
{
    [TestFixture]
    [Category("R0b-A")]
    public sealed class SessionTableTests
    {
        [Test]
        public void RepeatJoinFromSameEndpointRefreshesActivityWithoutAllocatingSecondSlot()
        {
            var sessions = new SessionTable(capacity: 2);
            const long firstJoinTime = 1_000, repeatJoinTime = 2_500;

            var first = sessions.Join(new IPEndPoint(IPAddress.Loopback, 40123), firstJoinTime, out bool createdFirst);
            Assert.That(createdFirst, Is.True);
            Assert.That(first, Is.Not.Null);
            Assert.That(first.Id, Is.Not.EqualTo(Guid.Empty));
            Assert.That(first.Slot, Is.EqualTo((byte)1));
            Assert.That(first.Membership, Is.Not.EqualTo(0u));
            Assert.That(first.LastActivity, Is.EqualTo(firstJoinTime));
            Assert.That(sessions.Directory.Rooms.Count, Is.EqualTo(1));
            var lobby = sessions.Directory.Rooms[0];
            Assert.That(lobby.Id, Is.EqualTo(WorldDirectory.Lobby));
            Assert.That(first.Room, Is.SameAs(lobby));
            Assert.That(lobby.Count, Is.EqualTo(1));

            uint membership = first.Membership;
            var repeated = sessions.Join(new IPEndPoint(IPAddress.Loopback, 40123), repeatJoinTime, out bool createdSecond);
            Assert.That(createdSecond, Is.False, "Duplicate Join packets must reuse the existing session.");
            Assert.That(repeated, Is.SameAs(first));
            Assert.That(repeated.Membership, Is.EqualTo(membership));
            Assert.That(repeated.Room, Is.SameAs(lobby));
            Assert.That(repeated.LastActivity, Is.EqualTo(repeatJoinTime));
            Assert.That(lobby.Count, Is.EqualTo(1));
            Assert.That(sessions.Find(first.Id), Is.SameAs(first));
            Assert.That(sessions[first.Slot], Is.SameAs(first));
            Assert.That(sessions[2], Is.Null, "Repeat Join must not consume another slot.");
        }

        [Test]
        public void PoseHeartbeatRefreshesActivityAndTimeoutExpiresExactlyAtBoundary()
        {
            using var scenario = new ServerScenario(capacity: 2, startTime: 1_000);
            var alice = scenario.Endpoint(41011, "Alice");
            var bob = scenario.Endpoint(41012, "Bob");

            var aliceLease = scenario.JoinAndBrowse(alice);
            var bobLease = scenario.JoinAndBrowse(bob);
            var lobby = scenario.Directory.Find(WorldDirectory.Lobby);
            var sessionA = scenario.Sessions[aliceLease.Slot];
            Guid aliceId = sessionA.Id;

            Assert.That(lobby.Count, Is.EqualTo(2), scenario.Describe("Lobby should hold both players after Join."));

            // Heartbeat Pose from Alice refreshes LastActivity at t=4000 and relays to Bob.
            scenario.SetTime(4_000);
            int poseMark = scenario.PacketCount;
            scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(1), aliceLease.Membership));
            Assert.That(sessionA.LastActivity, Is.EqualTo(4_000),
                scenario.Describe("Pose heartbeat should refresh Alice's LastActivity."));
            var poseRelays = scenario.PacketsSince(poseMark, bob);
            Assert.That(poseRelays.Count, Is.EqualTo(1), scenario.Describe("Same-room peer should receive Pose."));
            Assert.That(RoomProtocol.Unwrap(poseRelays[0].Data)[3], Is.EqualTo(Protocol.Pose));

            // Keep Bob alive past Alice's timeout deadline.
            scenario.SetTime(5_500);
            scenario.Send(bob, RoomProtocol.Wrap(ServerScenario.BuildPose(1), bobLease.Membership));

            // 1 ms before Alice's 5000 ms timeout (4000 + 5000 - 1 = 8999): Alice must remain active.
            int beforeExpiryMark = scenario.PacketCount;
            scenario.TickAt(4_000 + Protocol.TimeoutMs - 1);
            Assert.That(scenario.Sessions[aliceLease.Slot], Is.SameAs(sessionA),
                scenario.Describe("Alice must still be online 1 ms before timeout."));
            Assert.That(lobby.Count, Is.EqualTo(2),
                scenario.Describe("Lobby count must stay 2 at 1 ms before timeout."));
            Assert.That(scenario.PacketsSince(beforeExpiryMark, bob), Is.Empty,
                scenario.Describe("No Leave relay should be sent before timeout."));

            // Exactly at timeout boundary (4000 + 5000 = 9000): Alice is evicted and Bob receives Leave.
            int expiryMark = scenario.PacketCount;
            scenario.TickAt(4_000 + Protocol.TimeoutMs);
            Assert.That(scenario.Sessions[aliceLease.Slot], Is.Null,
                scenario.Describe("Alice's slot must be cleared at exact timeout boundary."));
            Assert.That(scenario.Sessions.Find(aliceId), Is.Null,
                scenario.Describe("Timed-out session GUID must no longer resolve."));
            Assert.That(lobby.Count, Is.EqualTo(1),
                scenario.Describe("Lobby count must drop to 1 when Alice times out."));
            Assert.That(scenario.Sessions[bobLease.Slot], Is.Not.Null,
                scenario.Describe("Bob refreshed later and must remain online."));

            var leavePackets = scenario.PacketsSince(expiryMark, bob);
            Assert.That(leavePackets.Count, Is.EqualTo(1),
                scenario.Describe("Remaining room peer must receive one Leave packet on timeout."));
            Assert.That(leavePackets[0].Kind, Is.EqualTo(RoomProtocol.Scoped));
            Assert.That(RoomProtocol.Read(leavePackets[0].Data, 5), Is.EqualTo(bobLease.Membership));
            Assert.That(RoomProtocol.Read(leavePackets[0].Data, 9), Is.EqualTo(aliceLease.Membership));
            var innerLeave = RoomProtocol.Unwrap(leavePackets[0].Data);
            Assert.That(innerLeave[3], Is.EqualTo(Protocol.Leave));
            Assert.That(innerLeave[4], Is.EqualTo(aliceLease.Slot));
        }

        [Test]
        public void ExplicitLeaveRemovesSessionAndNotifiesSameRoomPeer()
        {
            using var scenario = new ServerScenario(capacity: 2, startTime: 1_000);
            var alice = scenario.Endpoint(41021, "Alice");
            var bob = scenario.Endpoint(41022, "Bob");

            var aliceLease = scenario.JoinAndBrowse(alice);
            var bobLease = scenario.JoinAndBrowse(bob);
            var lobby = scenario.Directory.Find(WorldDirectory.Lobby);
            Guid aliceId = scenario.Sessions[aliceLease.Slot].Id;

            scenario.SetTime(1_500);
            int leaveMark = scenario.PacketCount;
            scenario.Send(alice, RoomProtocol.Wrap(Protocol.Packet(Protocol.Leave), aliceLease.Membership));

            Assert.That(scenario.Sessions[aliceLease.Slot], Is.Null,
                scenario.Describe("Explicit Leave must vacate the sender's slot."));
            Assert.That(scenario.Sessions.Find(aliceId), Is.Null,
                scenario.Describe("Explicit Leave must remove the session GUID."));
            Assert.That(lobby.Count, Is.EqualTo(1),
                scenario.Describe("Lobby count must drop to 1 after Alice leaves."));

            var leaveRelays = scenario.PacketsSince(leaveMark, bob);
            Assert.That(leaveRelays.Count, Is.EqualTo(1),
                scenario.Describe("Same-room peer should receive one scoped Leave packet."));
            Assert.That(leaveRelays[0].Kind, Is.EqualTo(RoomProtocol.Scoped));
            Assert.That(RoomProtocol.Read(leaveRelays[0].Data, 9), Is.EqualTo(aliceLease.Membership));
            var innerLeave = RoomProtocol.Unwrap(leaveRelays[0].Data);
            Assert.That(innerLeave[3], Is.EqualTo(Protocol.Leave));
            Assert.That(innerLeave[4], Is.EqualTo(aliceLease.Slot));

            // Subsequent packets from departed endpoint are ignored without rejoining.
            int afterLeaveMark = scenario.PacketCount;
            scenario.Send(alice, RoomProtocol.Command(9, aliceLease.Membership, RoomProtocol.Browse, 0));
            Assert.That(scenario.PacketsSince(afterLeaveMark), Is.Empty,
                scenario.Describe("Packets from a departed endpoint must be ignored until a fresh Join."));
        }

        [Test]
        public void SlotReuseDoesNotInheritGuidAuthorizationVoiceOrInteractionState()
        {
            using var scenario = ServerScenario.WithAccessPlugin(capacity: 2, startTime: 1_000);
            var lobby = scenario.Directory.Find(WorldDirectory.Lobby);
            Assert.That(lobby.Space.TrySpawn("test.owner",
                ServerScenario.MakeEntitySpec(x: 0f, y: 1.5f, z: 0f), out var entity, out _), Is.True);
            uint lobbyRev = lobby.Space.Revision;

            var alice = scenario.Endpoint(41031, "Alice");
            var bob = scenario.Endpoint(41032, "Bob");
            var charlie = scenario.Endpoint(41033, "Charlie");

            var aliceLease = scenario.JoinAndBrowse(alice);
            var bobLease = scenario.JoinAndBrowse(bob);
            var sessionA = scenario.Sessions[aliceLease.Slot];
            Guid oldGuid = sessionA.Id;

            // Bob creates room #2 (protected by Access).
            int createMark = scenario.PacketCount;
            scenario.Send(bob, RoomProtocol.Command(2, bobLease.Membership, RoomProtocol.Create, 1));
            var bobIn2 = scenario.DecodeDirectory(scenario.PacketsSince(createMark, bob)[0].Data);
            Assert.That(bobIn2.Result, Is.EqualTo(RoomProtocol.Ok), scenario.Describe("Bob should create room #2."));
            Assert.That(bobIn2.RoomId, Is.EqualTo(2u));
            uint bobMembership = bobIn2.Membership;

            // Authorize Alice for room #2, confirm access works, then return Alice to Lobby.
            scenario.ExecuteCommand($"allow {oldGuid}");
            int join2Mark = scenario.PacketCount;
            scenario.Send(alice, RoomProtocol.Command(2, aliceLease.Membership, RoomProtocol.Join, 2));
            var aliceIn2 = scenario.DecodeDirectory(scenario.PacketsSince(join2Mark, alice)[0].Data);
            Assert.That(aliceIn2.Result, Is.EqualTo(RoomProtocol.Ok),
                scenario.Describe("Authorized Alice should enter room #2."));
            Assert.That(aliceIn2.RoomId, Is.EqualTo(2u));

            int returnLobbyMark = scenario.PacketCount;
            scenario.Send(alice, RoomProtocol.Command(3, aliceIn2.Membership, RoomProtocol.Join, WorldDirectory.Lobby));
            var aliceInLobby = scenario.DecodeDirectory(scenario.PacketsSince(returnLobbyMark, alice)[0].Data);
            Assert.That(aliceInLobby.Result, Is.EqualTo(RoomProtocol.Ok));
            uint aliceMembership = aliceInLobby.Membership;

            // Populate voice, status, nickname, notice, space sync, pose, and interaction state on slot 1.
            scenario.SetTime(1_050);
            scenario.Send(alice, Protocol.Packet(Protocol.VoiceReady));
            scenario.Send(alice, Protocol.Packet(Protocol.StatusReady));
            scenario.Send(alice, RoomProtocol.Wrap(Protocol.NamePacket("Alice"), aliceMembership));
            scenario.Send(alice, NoticeProtocol.ReadyPacket(aliceMembership));
            scenario.Send(alice, SpaceProtocol.ReadyPacket(aliceMembership, lobbyRev));
            scenario.Send(alice, RoomProtocol.Wrap(ServerScenario.BuildPose(1, mask: 1, x: 0f, y: 1.5f, z: 0f), aliceMembership));
            scenario.Send(alice, SpaceProtocol.InteractPacket(aliceMembership, requestId: 10, entityId: entity.Id));

            Assert.That(sessionA.AcceptsVoice, Is.True);
            Assert.That(sessionA.AcceptsStatus, Is.True);
            Assert.That(sessionA.AcceptsNames, Is.True);
            Assert.That(sessionA.Nickname, Is.EqualTo("Alice"));
            Assert.That(sessionA.IsNoticeReady(scenario.Now), Is.True);
            Assert.That(sessionA.IsSpaceSynced(lobbyRev, scenario.Now), Is.True);
            Assert.That(sessionA.IsInteractRateLimited(scenario.Now), Is.True,
                scenario.Describe("Alice's initial interaction should succeed and start cooldown."));

            // Alice leaves, freeing slot 1.
            scenario.SetTime(1_100);
            scenario.Send(alice, RoomProtocol.Wrap(Protocol.Packet(Protocol.Leave), aliceMembership));
            Assert.That(scenario.Sessions[1], Is.Null, scenario.Describe("Slot 1 should be empty after Alice leaves."));

            // Charlie joins 100 ms after Alice interacted (still inside 200 ms cooldown & 2000 ms pose window).
            scenario.SetTime(1_150);
            int charlieJoinMark = scenario.PacketCount;
            scenario.Send(charlie, Protocol.Packet(Protocol.Join));
            var charlieJoinReplies = scenario.PacketsSince(charlieJoinMark, charlie);
            Assert.That(charlieJoinReplies.Count, Is.EqualTo(1));
            Assert.That(charlieJoinReplies[0].Kind, Is.EqualTo(Protocol.Welcome));
            Assert.That(charlieJoinReplies[0].Slot, Is.EqualTo((byte)1),
                scenario.Describe("Charlie must reuse freed slot 1."));

            var sessionC = scenario.Sessions[1];
            Assert.That(sessionC, Is.Not.Null);
            Assert.That(sessionC, Is.Not.SameAs(sessionA));
            Assert.That(sessionC.Id, Is.Not.EqualTo(oldGuid),
                scenario.Describe("Reused slot must receive a fresh session GUID."));
            Assert.That(scenario.Sessions.Find(oldGuid), Is.Null,
                scenario.Describe("Previous occupant's GUID must not resolve."));
            Assert.That(sessionC.Nickname, Is.EqualTo(string.Empty));
            Assert.That(sessionC.AcceptsVoice, Is.False);
            Assert.That(sessionC.AcceptsStatus, Is.False);
            Assert.That(sessionC.AcceptsNames, Is.False);
            Assert.That(sessionC.UsesRooms, Is.False);
            Assert.That(sessionC.IsNoticeReady(scenario.Now), Is.False);
            Assert.That(sessionC.IsSpaceReady(scenario.Now), Is.False);
            Assert.That(sessionC.IsInteractRateLimited(scenario.Now), Is.False);

            // Browse to enter room-aware mode, then verify room #2 authorization was NOT inherited.
            int browseMark = scenario.PacketCount;
            scenario.Send(charlie, RoomProtocol.Command(1, 0, RoomProtocol.Browse, 0));
            uint charlieMembership = scenario.DecodeDirectory(scenario.PacketsSince(browseMark, charlie)[0].Data).Membership;

            int denyMark = scenario.PacketCount;
            scenario.Send(charlie, RoomProtocol.Command(2, charlieMembership, RoomProtocol.Join, 2));
            var denyReplies = scenario.PacketsSince(denyMark, charlie);
            Assert.That(denyReplies.Count, Is.EqualTo(1));
            var deniedDir = scenario.DecodeDirectory(denyReplies[0].Data);
            Assert.That(deniedDir.Result, Is.EqualTo(RoomProtocol.Unavailable),
                scenario.Describe("New occupant on slot 1 must not inherit Access authorization for room #2."));
            Assert.That(deniedDir.RoomId, Is.EqualTo(WorldDirectory.Lobby));

            // Verify voice opt-in was NOT inherited (with positive control after opting in).
            int bobLobbyMark = scenario.PacketCount;
            scenario.Send(bob, RoomProtocol.Command(3, bobMembership, RoomProtocol.Join, WorldDirectory.Lobby));
            uint bobLobbyMembership = scenario.DecodeDirectory(scenario.PacketsSince(bobLobbyMark, bob)[0].Data).Membership;
            scenario.Send(bob, Protocol.Packet(Protocol.VoiceReady));

            int unoptedVoiceMark = scenario.PacketCount;
            scenario.Send(bob, RoomProtocol.Wrap(ServerScenario.BuildVoice(1), bobLobbyMembership));
            Assert.That(scenario.PacketsSince(unoptedVoiceMark, charlie), Is.Empty,
                scenario.Describe("New occupant on slot 1 must not receive Voice before sending VoiceReady."));

            scenario.Send(charlie, Protocol.Packet(Protocol.VoiceReady));
            int optedVoiceMark = scenario.PacketCount;
            scenario.Send(bob, RoomProtocol.Wrap(ServerScenario.BuildVoice(2), bobLobbyMembership));
            var voiceRelays = scenario.PacketsSince(optedVoiceMark, charlie);
            Assert.That(voiceRelays.Count, Is.EqualTo(1),
                scenario.Describe("Positive control: Charlie should receive Voice after opting in."));
            Assert.That(RoomProtocol.Unwrap(voiceRelays[0].Data)[3], Is.EqualTo(Protocol.Voice));

            // Verify space sync, pose, request watermark, and cooldown were NOT inherited.
            scenario.Send(charlie, SpaceProtocol.InteractPacket(charlieMembership, requestId: 1, entityId: entity.Id));
            Assert.That(sessionC.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Unsynced new occupant must not inherit space sync."));

            scenario.Send(charlie, SpaceProtocol.ReadyPacket(charlieMembership, lobbyRev));
            scenario.Send(charlie, SpaceProtocol.InteractPacket(charlieMembership, requestId: 1, entityId: entity.Id));
            Assert.That(sessionC.IsInteractRateLimited(scenario.Now), Is.False,
                scenario.Describe("Synced new occupant without Pose must not inherit old slot 1 Pose."));

            scenario.Send(charlie, RoomProtocol.Wrap(ServerScenario.BuildPose(1, mask: 1, x: 0f, y: 1.5f, z: 0f), charlieMembership));
            scenario.Send(charlie, SpaceProtocol.InteractPacket(charlieMembership, requestId: 2, entityId: entity.Id));
            Assert.That(sessionC.IsInteractRateLimited(scenario.Now), Is.True,
                scenario.Describe("New occupant should accept requestId=2 (< old 10) within old slot's 200 ms cooldown."));
        }
    }
}
