using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace SaberChat.Tests
{
    [TestFixture]
    [Category("R0c-E")]
    [NonParallelizable]
    public sealed class PluginTests
    {
        [Test]
        public void FaultyPluginsAreIsolatedFailedEnableCleansUpRepeatJoinFiresOnceAndGateExceptionsKeepRoom()
        {
            string tempDir;
            using (var server = LoopbackServer.Create())
            {
                tempDir = server.TempDirectory;
                server.StageProbePlugin("01_BadDeps", corruptDepsJson: "{ not valid json");
                server.StageProbePlugin("02_ThrowCallback");
                server.StageProbePlugin("03_Healthy");
                server.StageProbePlugin("04_DupHealthy");
                server.StageProbePlugin("05_FailEnable");
                server.StageProbePlugin("06_ThrowGate");
                server.Start();

                // Bad deps.json, duplicate ID, and failing OnEnable are all reported without crashing the server.
                string badDepsErr = server.WaitForStderr(0, line => line.Contains("01_BadDeps"),
                    description: "bad deps.json stderr diagnostic");
                Assert.That(badDepsErr, Does.Contain("Plugin load failed (01_BadDeps)"));

                string dupErr = server.WaitForStderr(0, line => line.Contains("04_DupHealthy"),
                    description: "duplicate plugin ID stderr diagnostic");
                Assert.That(dupErr, Does.Contain("duplicate id 'test.probe.healthy'"));

                string failEnableErr = server.WaitForStderr(0, line => line.Contains("test.probe.failenable"),
                    description: "OnEnable exception stderr diagnostic");
                Assert.That(failEnableErr, Does.Contain("OnEnable error"));

                // Prove FailEnable genuinely registered both its command and entity before throwing.
                string preThrowLine = server.WaitForStdout(0, line => line.Contains("FAILENABLE_PRETHROW"),
                    description: "FailEnable pre-throw registration proof");
                Assert.That(preThrowLine, Does.Contain("cmd=True spawned=True"));

                // Only the healthy / non-startup-failing plugins remain registered.
                var pluginLines = server.RunCommand("plugins");
                string pluginText = string.Join("\n", pluginLines);
                Assert.That(pluginText, Does.Contain("test.probe.throwcb"));
                Assert.That(pluginText, Does.Contain("test.probe.healthy"));
                Assert.That(pluginText, Does.Contain("test.probe.throwgate"));
                Assert.That(pluginText, Does.Not.Contain("test.probe.failenable"));
                Assert.That(pluginText, Does.Not.Contain("01_BadDeps"));
                Assert.That(CountOccurrences(pluginLines, "test.probe.healthy"), Is.EqualTo(1),
                    $"Duplicate ID must not register twice.\n{pluginText}");

                // Failed OnEnable truly freed 'fail-cmd' from the command table (not merely hidden by Enabled=false).
                Assert.That(string.Join("\n", server.RunCommand("probe-claim fail-cmd")),
                    Does.Contain("PROBE_CLAIM name=fail-cmd registered=True unregistered=True"),
                    "Failed OnEnable must truly remove 'fail-cmd' from PluginHost's command table.");
                Assert.That(string.Join("\n", server.RunCommand("probe-claim throwcb-ping")),
                    Does.Contain("PROBE_CLAIM name=throwcb-ping registered=False unregistered=False"),
                    "Positive control: claiming an actively owned command must still collide.");
                Assert.That(string.Join("\n", server.RunCommand("fail-cmd")), Does.Contain("Unknown command 'fail-cmd'"));
                Assert.That(string.Join("\n", server.RunCommand("dup-cmd")), Does.Contain("Unknown command 'dup-cmd'"));
                Assert.That(string.Join("\n", server.RunCommand("throwcb-ping")), Does.Contain("THROWCB_PING_OK"));
                Assert.That(string.Join("\n", server.RunCommand("throwgate-ping")), Does.Contain("THROWGATE_PING_OK"));

                // Alice joins: ThrowCallback throws on SessionJoined, yet Healthy still runs and FailEnable does not.
                using var alice = new LoopbackClient("Alice", server);
                using var bob = new LoopbackClient("Bob", server);

                int joinErrMark = server.StderrCount;
                alice.JoinAndBrowse(1);
                server.WaitForStderr(joinErrMark,
                    line => line.Contains("Plugin [test.probe.throwcb] SessionJoined error:"),
                    description: "SessionJoined callback exception log");
                server.WaitForStdout(0,
                    line => line.Contains("PROBE_JOINED count=1 slot=1"),
                    description: "Healthy plugin SessionJoined after ThrowCallback exception");
                Assert.That(server.StdoutContains("FAIL_JOIN_SHOULD_NOT_FIRE"), Is.False,
                    "Failed OnEnable plugin must not retain SessionJoined subscription.");

                // Lobby snapshot has ONLY Healthy's entity ("Probe-1"), proving FailEnable's entity was removed.
                var lobbyEntities = FetchSpaceSnapshotEntities(alice);
                Assert.That(lobbyEntities.Length, Is.EqualTo(1), alice.Describe("Only Probe-1 should exist in Lobby."));
                Assert.That(lobbyEntities[0].Label, Is.EqualTo("Probe-1"));

                // Repeat Join from the same UDP endpoint must reuse originalSlot and fire SessionJoined only once.
                byte originalSlot = alice.Slot;
                byte repeatSlot = alice.Join();
                Assert.That(repeatSlot, Is.EqualTo(originalSlot));
                string statusAfterRepeat = string.Join("\n", server.RunCommand("probe-status"));
                Assert.That(statusAfterRepeat, Does.Contain("joins=1"),
                    $"Repeat Join from same endpoint must not increment SessionJoined.\n{statusAfterRepeat}");

                // Positive control: a second distinct client increments SessionJoined to 2.
                bob.JoinAndBrowse(1);
                string statusAfterBob = string.Join("\n", server.RunCommand("probe-status"));
                Assert.That(statusAfterBob, Does.Contain("joins=2"),
                    $"Second distinct client must increment SessionJoined.\n{statusAfterBob}");

                // Admission exception in BeforeCreateRoom (Practice) denies creation and keeps Alice in Lobby.
                alice.SendNoticeReady();
                bob.SendNoticeReady();
                alice.Browse(10);
                bob.Browse(10);

                uint aliceOrigMem = alice.Membership;
                int aliceNoticeMark = alice.ReceivedCount;
                int createErrMark = server.StderrCount;
                var practiceReply = alice.CreateRoom(2, world: 2);
                Assert.That(practiceReply.Result, Is.EqualTo(RoomProtocol.Unavailable),
                    alice.Describe("BeforeCreateRoom exception must cancel room creation."));
                Assert.That(practiceReply.RoomId, Is.EqualTo(WorldDirectory.Lobby));
                Assert.That(practiceReply.Membership, Is.EqualTo(aliceOrigMem));
                Assert.That(practiceReply.Rooms.Length, Is.EqualTo(1));
                Assert.That(practiceReply.CountOf(WorldDirectory.Lobby), Is.EqualTo(2));
                ExpectNotice(alice, aliceNoticeMark, "Request denied by plugin error.");
                server.WaitForStderr(createErrMark,
                    line => line.Contains("Plugin [test.probe.throwgate] BeforeCreateRoom error:"),
                    description: "BeforeCreateRoom exception log");

                // Positive control: Lounge creation succeeds (also confirms FailEnable's BeforeCreateRoom was cleaned up).
                var loungeReply = alice.CreateRoom(3, world: 1);
                Assert.That(loungeReply.Result, Is.EqualTo(RoomProtocol.Ok),
                    alice.Describe("Lounge creation should succeed once FailEnable was rolled back."));
                Assert.That(loungeReply.RoomId, Is.EqualTo(2u));
                Assert.That(loungeReply.CountOf(WorldDirectory.Lobby), Is.EqualTo(1));
                Assert.That(loungeReply.CountOf(2), Is.EqualTo(1));

                // Admission exception in BeforeJoinRoom (#2) keeps Bob in Lobby with unchanged membership and counts.
                uint bobOrigMem = bob.Membership;
                int bobNoticeMark = bob.ReceivedCount;
                int joinGateErrMark = server.StderrCount;
                var bobJoinDenied = bob.JoinRoom(2, roomId: 2);
                Assert.That(bobJoinDenied.Result, Is.EqualTo(RoomProtocol.Unavailable),
                    bob.Describe("BeforeJoinRoom exception must deny room join."));
                Assert.That(bobJoinDenied.RoomId, Is.EqualTo(WorldDirectory.Lobby));
                Assert.That(bobJoinDenied.Membership, Is.EqualTo(bobOrigMem));
                Assert.That(bobJoinDenied.CountOf(WorldDirectory.Lobby), Is.EqualTo(1));
                Assert.That(bobJoinDenied.CountOf(2), Is.EqualTo(1));
                ExpectNotice(bob, bobNoticeMark, "Request denied by plugin error.");
                server.WaitForStderr(joinGateErrMark,
                    line => line.Contains("Plugin [test.probe.throwgate] BeforeJoinRoom error:"),
                    description: "BeforeJoinRoom exception log");

                // Disabling ThrowGate unblocks Bob's join into room #2.
                Assert.That(string.Join("\n", server.RunCommand("disable test.probe.throwgate")),
                    Does.Contain("Plugin 'test.probe.throwgate' disabled."));
                var bobJoinAllowed = bob.JoinRoom(3, roomId: 2);
                Assert.That(bobJoinAllowed.Result, Is.EqualTo(RoomProtocol.Ok));
                Assert.That(bobJoinAllowed.RoomId, Is.EqualTo(2u));
                Assert.That(bobJoinAllowed.CountOf(2), Is.EqualTo(2));

                Assert.That(server.Stop(), Is.EqualTo(0), server.FormatDiagnostics());
            }

            Assert.That(Directory.Exists(tempDir), Is.False,
                $"Temporary directory '{tempDir}' must be cleaned up.");
        }

        [Test]
        public void DisableReEnableAndUnloadCleanRegistrationsAndBlockStaleContextWrites()
        {
            string tempDir;
            using (var server = LoopbackServer.Create())
            {
                tempDir = server.TempDirectory;
                server.StageProbePlugin("03_Healthy");
                server.Start();

                using var alice = new LoopbackClient("Alice", server);
                using var bob = new LoopbackClient("Bob", server);
                using var charlie = new LoopbackClient("Charlie", server);
                using var dave = new LoopbackClient("Dave", server);

                alice.JoinAndBrowse(1);
                alice.SendNoticeReady();

                // SpaceReady(0) -> Snapshot confirms Probe-1 exists and marks Alice space-ready for live deltas.
                var initialEntities = FetchSpaceSnapshotEntities(alice);
                Assert.That(initialEntities.Length, Is.EqualTo(1));
                Assert.That(initialEntities[0].Label, Is.EqualTo("Probe-1"));
                uint entity1Id = initialEntities[0].Id;

                Guid aliceGuid = ReadFirstSessionGuid(server);
                string status1 = string.Join("\n", server.RunCommand("probe-status"));
                Assert.That(status1, Does.Contain($"enables=1 disables=0 joins=1 entity={entity1Id} lobbyEntities=1"));

                // 1. Disable: blocks writes during OnDisable, removes entity (broadcasts DeltaRemove), command, and subscription.
                int disableDeltaMark = alice.ReceivedCount;
                int disableLogMark = server.StdoutCount;
                string disableOut = string.Join("\n", server.RunCommand("disable test.probe.healthy"));
                Assert.That(disableOut, Does.Contain("PROBE_DISABLE_WRITES spawn=False cmd=False notice=False"));
                Assert.That(disableOut, Does.Contain("Plugin 'test.probe.healthy' disabled."));

                var removed1 = alice.WaitForPacket(disableDeltaMark,
                    p => SpaceProtocol.IsSpace(p) && p[3] == SpaceProtocol.Delta &&
                         SpaceProtocol.DeltaOp(p) == SpaceProtocol.OpRemove &&
                         SpaceProtocol.DeltaRemovedId(p) == entity1Id,
                    description: $"DeltaRemove for Probe-1 (id={entity1Id}) on disable");
                Assert.That(SpaceProtocol.Valid(removed1.Data), Is.True);

                Assert.That(FetchSpaceSnapshotEntities(alice).Length, Is.EqualTo(0),
                    alice.Describe("Lobby must have 0 entities after disabling Healthy."));
                Assert.That(string.Join("\n", server.RunCommand("probe-status")),
                    Does.Contain("Unknown command 'probe-status'"));

                // Joining Bob while disabled must NOT fire Healthy's SessionJoined.
                bob.JoinAndBrowse(1);
                server.SyncConsole();
                Assert.That(string.Join("\n", server.StdoutSince(disableLogMark)),
                    Does.Not.Contain("PROBE_JOINED"),
                    "Disabled plugin must not receive SessionJoined.");

                // 2. Re-enable: Healthy.OnEnable asserts RegisterCommand succeeds (proving old commands were freed).
                Assert.That(FetchSpaceSnapshotEntities(alice).Length, Is.EqualTo(0));
                int reEnableDeltaMark = alice.ReceivedCount;
                int reEnableLogMark = server.StdoutCount;
                string enableOut = string.Join("\n", server.RunCommand("enable test.probe.healthy"));
                Assert.That(enableOut, Does.Contain("Plugin 'test.probe.healthy' enabled."));

                var upserted2 = alice.WaitForPacket(reEnableDeltaMark,
                    p => SpaceProtocol.IsSpace(p) && p[3] == SpaceProtocol.Delta &&
                         SpaceProtocol.DeltaOp(p) == SpaceProtocol.OpUpsert,
                    description: "DeltaUpsert for Probe-2 on re-enable");
                Assert.That(SpaceProtocol.Valid(upserted2.Data), Is.True);
                var entity2 = SpaceProtocol.ReadDeltaEntity(upserted2.Data);
                Assert.That(entity2.Label, Is.EqualTo("Probe-2"));
                Assert.That(entity2.Id, Is.Not.EqualTo(entity1Id));

                string status2 = string.Join("\n", server.RunCommand("probe-status"));
                Assert.That(status2, Does.Contain($"enables=2 disables=1 joins=1 entity={entity2.Id} lobbyEntities=1"));

                // Exercise all write & read APIs on the disposed pre-disable IPluginContext.
                alice.SendNoticeReady();
                alice.Browse(8);
                int staleNoticeMark = alice.ReceivedCount;
                int staleLogMark = server.StdoutCount;
                string staleOut = string.Join("\n", server.RunCommand($"probe-stale {aliceGuid}"));
                Assert.That(staleOut,
                    Does.Contain("PROBE_STALE spawn=False update=False remove=False regCmd=False unregCmd=False notice=False gotSession=False gotRoom=False gotEntity=False maxPlayers=0 sessions=0 rooms=0 entities=0"),
                    $"Disposed context must reject all writes and return empty reads.\n{staleOut}");

                Assert.That(string.Join("\n", server.RunCommand("ghost-cmd")),
                    Does.Contain("Unknown command 'ghost-cmd'"));
                Assert.That(string.Join("\n", server.RunCommand("probe-status")),
                    Does.Contain($"entity={entity2.Id} lobbyEntities=1"),
                    "Stale context must not remove active command or active entity.");

                // Barrier on Alice: verify stale.SendNotice delivered no Notice packet.
                alice.Browse(9);
                var aliceAfterStale = alice.ReceivedSince(staleNoticeMark);
                for (int i = 0; i < aliceAfterStale.Count; i++)
                    Assert.That(aliceAfterStale[i].Kind, Is.Not.EqualTo(NoticeProtocol.Message),
                        alice.Describe("Stale context SendNotice must not deliver a Notice."));

                // Charlie joins: active SessionJoined fires ONCE (not duplicated across disable/re-enable), stale never fires.
                charlie.JoinAndBrowse(1);
                string status3 = string.Join("\n", server.RunCommand("probe-status"));
                Assert.That(status3, Does.Contain("joins=2"));
                var logsSinceReEnable = server.StdoutSince(reEnableLogMark);
                Assert.That(CountOccurrences(logsSinceReEnable, "PROBE_JOINED"), Is.EqualTo(1),
                    $"SessionJoined must fire exactly once after re-enable (no leaked duplicate handler).\n{string.Join("\n", logsSinceReEnable)}");
                Assert.That(string.Join("\n", server.StdoutSince(staleLogMark)),
                    Does.Not.Contain("STALE_EVENT_FIRED"),
                    "Event subscribed via disposed context must never fire.");

                // Charlie creates a room after re-enable: BeforeCreateRoom must fire once (not duplicated across disable/re-enable).
                int createRoomLogMark = server.StdoutCount;
                var charlieRoom = charlie.CreateRoom(2, world: 1);
                Assert.That(charlieRoom.Result, Is.EqualTo(RoomProtocol.Ok),
                    charlie.Describe("Charlie should create a Lounge room after Healthy re-enable."));
                Assert.That(charlieRoom.RoomId, Is.EqualTo(2u),
                    charlie.Describe("Charlie's created room should receive room id #2."));
                server.SyncConsole();
                var logsSinceCreate = server.StdoutSince(createRoomLogMark);
                Assert.That(CountOccurrences(logsSinceCreate, "PROBE_BEFORE_CREATE"), Is.EqualTo(1),
                    $"BeforeCreateRoom must fire exactly once after re-enable (no leaked duplicate handler).\n{string.Join("\n", logsSinceCreate)}\n{server.FormatDiagnostics()}");

                // 3. Unload: permanently removes plugin, entity (still unmodified "Probe-2"), command, and subscription.
                var beforeUnload = FetchSpaceSnapshotEntities(alice);
                Assert.That(beforeUnload.Length, Is.EqualTo(1));
                Assert.That(beforeUnload[0].Id, Is.EqualTo(entity2.Id));
                Assert.That(beforeUnload[0].Label, Is.EqualTo("Probe-2"),
                    "Stale UpdateEntity must not have mutated Probe-2.");
                int unloadDeltaMark = alice.ReceivedCount;
                int unloadLogMark = server.StdoutCount;
                string unloadOut = string.Join("\n", server.RunCommand("unload test.probe.healthy"));
                Assert.That(unloadOut, Does.Contain("Plugin 'test.probe.healthy' unloaded."));

                var removed2 = alice.WaitForPacket(unloadDeltaMark,
                    p => SpaceProtocol.IsSpace(p) && p[3] == SpaceProtocol.Delta &&
                         SpaceProtocol.DeltaOp(p) == SpaceProtocol.OpRemove &&
                         SpaceProtocol.DeltaRemovedId(p) == entity2.Id,
                    description: $"DeltaRemove for Probe-2 (id={entity2.Id}) on unload");
                Assert.That(SpaceProtocol.Valid(removed2.Data), Is.True);
                Assert.That(FetchSpaceSnapshotEntities(alice).Length, Is.EqualTo(0));

                Assert.That(string.Join("\n", server.RunCommand("plugins")), Does.Contain("Plugins: (none)"));
                Assert.That(string.Join("\n", server.RunCommand("probe-status")),
                    Does.Contain("Unknown command 'probe-status'"));
                Assert.That(string.Join("\n", server.RunCommand("enable test.probe.healthy")),
                    Does.Contain("Plugin 'test.probe.healthy' not found."));

                dave.JoinAndBrowse(1);
                server.SyncConsole();
                Assert.That(string.Join("\n", server.StdoutSince(unloadLogMark)),
                    Does.Not.Contain("PROBE_JOINED"),
                    "Unloaded plugin must not receive SessionJoined.");

                Assert.That(server.Stop(), Is.EqualTo(0), server.FormatDiagnostics());
            }

            Assert.That(Directory.Exists(tempDir), Is.False,
                $"Temporary directory '{tempDir}' must be cleaned up.");
        }

        private static SpaceProtocol.EntityData[] FetchSpaceSnapshotEntities(LoopbackClient client)
        {
            int mark = client.ReceivedCount;
            client.SendSpaceReady(0);
            var pkt = client.WaitForPacket(mark,
                p => SpaceProtocol.IsSpace(p) && p[3] == SpaceProtocol.Snapshot &&
                     SpaceProtocol.Membership(p) == client.Membership,
                description: "Lobby SpaceSnapshot");
            Assert.That(SpaceProtocol.Valid(pkt.Data), Is.True, client.Describe("SpaceSnapshot must be valid."));
            return SpaceProtocol.ReadSnapshotEntities(pkt.Data);
        }

        private static void ExpectNotice(LoopbackClient client, int fromIndex, string expectedText)
        {
            var pkt = client.WaitForPacket(fromIndex,
                p => p.Length > NoticeProtocol.Header && p[3] == NoticeProtocol.Message,
                description: $"Notice containing '{expectedText}'");
            Assert.That(NoticeProtocol.Valid(pkt.Data), Is.True, client.Describe("Notice must pass NoticeProtocol.Valid."));
            Assert.That(NoticeProtocol.ReadText(pkt.Data), Is.EqualTo(expectedText));
        }

        private static Guid ReadFirstSessionGuid(LoopbackServer server)
        {
            var lines = server.RunCommand("sessions");
            for (int i = 0; i < lines.Count; i++)
            {
                string trimmed = lines[i].Trim();
                int space = trimmed.IndexOf(' ');
                string token = space > 0 ? trimmed.Substring(0, space) : trimmed;
                if (Guid.TryParse(token, out Guid id) && id != Guid.Empty) return id;
            }
            Assert.Fail($"Could not parse session GUID from 'sessions' output:\n{string.Join("\n", lines)}");
            return Guid.Empty;
        }

        private static int CountOccurrences(List<string> lines, string substring)
        {
            int count = 0;
            for (int i = 0; i < lines.Count; i++)
                if (lines[i].Contains(substring, StringComparison.Ordinal)) count++;
            return count;
        }
    }
}
