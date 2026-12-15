using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using NUnit.Framework;

namespace SaberChat.Tests
{
    [TestFixture]
    public sealed class RelaySampleTests
    {
        private const int PlayerCount = 2;
        private const int WarmupCount = 1_000;
        private const int MeasuredCount = 10_000;

        [Test, Category("R0d-Sample")]
        public void TwoPlayerSameRoomPoseRelaySample()
        {
            long now = 1_000;
            var aliceEndpoint = new IPEndPoint(IPAddress.Loopback, 41001);
            var bobEndpoint = new IPEndPoint(IPAddress.Loopback, 41002);
            bool recording = false;
            int recordedCount = 0;
            var recorded = new (IPEndPoint Target, byte[] Data)[MeasuredCount];

            void OnSend(byte[] data, IPEndPoint target)
            {
                if (!recording) return;
                int index = recordedCount++;
                if ((uint)index < (uint)recorded.Length) recorded[index] = (target, data);
            }

            string noPluginsDir = Path.Combine(Path.GetTempPath(), "SaberChat.Tests.NoPlugins." + Guid.NewGuid().ToString("N"));
            var sessions = new SessionTable(Protocol.Limit);
            var runtime = new ServerRuntime(sessions, OnSend, () => now, noPluginsDir);
            try
            {
                runtime.Receive(aliceEndpoint, Protocol.Packet(Protocol.Join));
                runtime.Receive(aliceEndpoint, RoomProtocol.Command(1, 0, RoomProtocol.Browse, 0));
                runtime.Receive(bobEndpoint, Protocol.Packet(Protocol.Join));
                runtime.Receive(bobEndpoint, RoomProtocol.Command(1, 0, RoomProtocol.Browse, 0));

                Session alice = sessions.Find(aliceEndpoint);
                Session bob = sessions.Find(bobEndpoint);
                Assert.That(alice, Is.Not.Null);
                Assert.That(bob, Is.Not.Null);
                Assert.That(alice.UsesRooms && bob.UsesRooms, Is.True);
                Assert.That(alice.Slot != bob.Slot && alice.Membership != 0u && bob.Membership != 0u, Is.True);
                Assert.That(alice.Room, Is.Not.Null.And.SameAs(bob.Room));

                var inputs = new byte[WarmupCount + MeasuredCount][];
                for (int i = 0; i < inputs.Length; i++)
                    inputs[i] = RoomProtocol.Wrap(ServerScenario.BuildPose((uint)(i + 1)), alice.Membership, 0);

                recording = true;
                for (int i = 0; i < WarmupCount; i++) runtime.Receive(aliceEndpoint, inputs[i]);
                recording = false;
                Assert.That(recordedCount, Is.EqualTo(WarmupCount));

                Array.Clear(recorded, 0, WarmupCount);
                recordedCount = 0;
                _ = GC.GetAllocatedBytesForCurrentThread();
                _ = Stopwatch.GetTimestamp();

                recording = true;
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = WarmupCount; i < inputs.Length; i++) runtime.Receive(aliceEndpoint, inputs[i]);
                long end = Stopwatch.GetTimestamp();
                long allocAfter = GC.GetAllocatedBytesForCurrentThread();
                recording = false;

                Assert.That(recordedCount, Is.EqualTo(MeasuredCount));
                for (int i = 0; i < MeasuredCount; i++)
                {
                    (IPEndPoint target, byte[] data) = recorded[i];
                    if (!bobEndpoint.Equals(target))
                        Assert.Fail($"Packet #{i} targeted {target}, expected {bobEndpoint}.");
                    byte[] expectedPose = ServerScenario.BuildPose((uint)(WarmupCount + i + 1));
                    expectedPose[4] = alice.Slot;
                    byte[] expected = RoomProtocol.Wrap(expectedPose, bob.Membership, alice.Membership);
                    if (data == null || !data.AsSpan().SequenceEqual(expected))
                        Assert.Fail($"Packet #{i} bytes did not match expected relayed Pose.");
                }

                TimeSpan elapsed = Stopwatch.GetElapsedTime(start, end);
                long allocBytes = allocAfter - allocBefore;
                double inputPerSec = elapsed.TotalSeconds > 0d ? MeasuredCount / elapsed.TotalSeconds : 0d;
                TestContext.Out.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"R0_SAMPLE players={PlayerCount} warmup={WarmupCount} input={MeasuredCount} output={recordedCount} elapsed_ms={elapsed.TotalMilliseconds:F3} input_per_sec={inputPerSec:F1} alloc_bytes={allocBytes} bytes_per_input={(double)allocBytes / MeasuredCount:F1}"));
            }
            finally
            {
                runtime.Plugins.Shutdown();
            }
        }
    }
}
