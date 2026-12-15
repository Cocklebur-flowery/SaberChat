using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace SaberChat.Tests
{
    internal readonly struct ReceivedPacket
    {
        internal readonly int Index;
        internal readonly byte[] Data;

        internal ReceivedPacket(int index, byte[] data)
        {
            Index = index;
            Data = data;
        }

        internal byte Kind => Data.Length > 3 ? Data[3] : (byte)0;
        internal byte Slot => Data.Length > 4 ? Data[4] : (byte)0;
    }

    internal sealed class LoopbackClient : IDisposable
    {
        private readonly object sync = new object();
        private readonly List<ReceivedPacket> received = new List<ReceivedPacket>();
        private readonly List<string> trace = new List<string>();
        private readonly UdpClient udp;
        private readonly CancellationTokenSource cts = new CancellationTokenSource();
        private readonly Task receiveTask;
        private readonly LoopbackServer server;
        private Exception receiveError;
        private bool disposed;

        internal string Name { get; }
        internal IPEndPoint LocalEndPoint { get; }
        internal byte Slot { get; private set; }
        internal uint Membership { get; private set; }
        internal uint RoomId { get; private set; }

        internal int ReceivedCount { get { lock (sync) return received.Count; } }

        internal LoopbackClient(string name, LoopbackServer server)
        {
            Name = name ?? "Client";
            this.server = server ?? throw new ArgumentNullException(nameof(server));
            var target = server.EndPoint;
            if (target.AddressFamily != AddressFamily.InterNetwork || !IPAddress.IsLoopback(target.Address))
                throw new ArgumentException($"LoopbackClient only connects to IPv4 loopback, got {target}.", nameof(server));

            udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            try
            {
                udp.Connect(target);
                LocalEndPoint = (IPEndPoint)udp.Client.LocalEndPoint;
                receiveTask = Task.Run(ReceiveLoopAsync);
            }
            catch
            {
                udp.Dispose();
                cts.Dispose();
                throw;
            }
        }

        internal void Send(byte[] packet)
        {
            if (packet == null) throw new ArgumentNullException(nameof(packet));
            RecordTrace($"-> {Summarize(packet)}");
            udp.Send(packet, packet.Length);
        }

        internal byte Join(int timeoutMs = 5_000)
        {
            int mark = ReceivedCount;
            Send(Protocol.Packet(Protocol.Join));
            var welcome = WaitForPacket(mark, p => p.Length == 5 && p[3] == Protocol.Welcome,
                timeoutMs, "Welcome after Join");
            Assert.That(Protocol.Valid(welcome.Data), Is.True, Describe("Welcome must pass Protocol.Valid."));
            Slot = welcome.Slot;
            return Slot;
        }

        internal DirectoryView Browse(uint request, int timeoutMs = 5_000)
        {
            int mark = ReceivedCount;
            Send(RoomProtocol.Command(request, 0, RoomProtocol.Browse, 0));
            var reply = WaitForDirectory(mark, request, timeoutMs, $"Browse(req={request})");
            Membership = reply.Membership;
            RoomId = reply.RoomId;
            return reply;
        }

        internal DirectoryView JoinAndBrowse(uint browseRequest = 1, int timeoutMs = 5_000)
        {
            Join(timeoutMs);
            var dir = Browse(browseRequest, timeoutMs);
            Assert.That(dir.Result, Is.EqualTo(RoomProtocol.Ok), Describe("Initial Browse must succeed."));
            Assert.That(dir.Slot, Is.EqualTo(Slot), Describe("Directory slot must match Welcome slot."));
            return dir;
        }

        internal DirectoryView CreateRoom(uint request, uint world, int timeoutMs = 5_000) =>
            SendRoomRequest(request, RoomProtocol.Create, world, timeoutMs);

        internal DirectoryView JoinRoom(uint request, uint roomId, int timeoutMs = 5_000) =>
            SendRoomRequest(request, RoomProtocol.Join, roomId, timeoutMs);

        internal void EnableVoice(int timeoutMs = 5_000)
        {
            int mark = ReceivedCount;
            Send(Protocol.Packet(Protocol.VoiceReady));
            var ack = WaitForPacket(mark, p => p.Length == 5 && p[3] == Protocol.VoiceReady,
                timeoutMs, "VoiceReady acknowledgement");
            Assert.That(ack.Slot, Is.EqualTo(Slot), Describe("VoiceReady echo slot mismatch."));
        }

        internal void EnableStatus(int timeoutMs = 5_000)
        {
            int mark = ReceivedCount;
            Send(Protocol.Packet(Protocol.StatusReady));
            var ack = WaitForPacket(mark, p => p.Length == 5 && p[3] == Protocol.StatusReady,
                timeoutMs, "StatusReady acknowledgement");
            Assert.That(ack.Slot, Is.EqualTo(Slot), Describe("StatusReady echo slot mismatch."));
        }

        internal void SendPose(uint sequence, byte mask = 1, float x = 0f, float y = 1.5f, float z = 0f) =>
            Send(RoomProtocol.Wrap(ServerScenario.BuildPose(sequence, mask, x, y, z), Membership));

        internal void SendVoice(uint sequence, byte payloadByte = 0x5A, int payloadLength = 16)
        {
            var voice = ServerScenario.BuildVoice(sequence, payloadLength);
            for (int i = 0; i < payloadLength; i++)
                voice[Protocol.AudioHeader + i] = payloadByte;
            Send(RoomProtocol.Wrap(voice, Membership));
        }

        internal void SendStatus(uint sequence, byte state, byte difficulty = 2,
            ushort elapsed = 15, ushort total = 180, string title = "Test Song")
        {
            var status = Protocol.StatusPacket(sequence, state, difficulty, elapsed, total, title);
            Send(RoomProtocol.Wrap(status, Membership));
        }

        internal void SendNoticeReady() => Send(NoticeProtocol.ReadyPacket(Membership));

        internal void SendSpaceReady(uint revision) => Send(SpaceProtocol.ReadyPacket(Membership, revision));

        internal void SendSpaceInteract(uint requestId, uint entityId) =>
            Send(SpaceProtocol.InteractPacket(Membership, requestId, entityId));

        internal void SendLeave() => Send(RoomProtocol.Wrap(Protocol.Packet(Protocol.Leave), Membership));

        internal ReceivedPacket WaitForPacket(int fromIndex, Func<byte[], bool> predicate,
            int timeoutMs = 5_000, string description = null)
        {
            var deadline = Stopwatch.StartNew();
            int scan = fromIndex;

            lock (sync)
            {
                while (true)
                {
                    while (scan < received.Count)
                    {
                        var pkt = received[scan];
                        if (predicate(pkt.Data)) return pkt;
                        scan++;
                    }

                    if (receiveError != null)
                        throw new InvalidOperationException(
                            Describe($"UDP receive loop failed while waiting for {description ?? "packet"}."),
                            receiveError);

                    int remaining = timeoutMs - (int)deadline.ElapsedMilliseconds;
                    if (remaining <= 0)
                        Assert.Fail(Describe($"Timed out after {timeoutMs} ms waiting for {description ?? "UDP packet"}."));

                    Monitor.Wait(sync, remaining);
                }
            }
        }

        internal List<ReceivedPacket> ReceivedSince(int fromIndex)
        {
            lock (sync)
            {
                var list = new List<ReceivedPacket>(Math.Max(0, received.Count - fromIndex));
                for (int i = fromIndex; i < received.Count; i++)
                    list.Add(received[i]);
                return list;
            }
        }

        internal string Describe(string expectation)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[{Name} {LocalEndPoint} slot={Slot} room={RoomId} mem={Membership}] {expectation}");
            sb.AppendLine("Client packet trace:");
            lock (sync)
            {
                for (int i = 0; i < trace.Count; i++)
                    sb.Append("  ").Append(i + 1).Append(". ").AppendLine(trace[i]);
            }
            sb.AppendLine(server.FormatDiagnostics());
            return sb.ToString();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            cts.Cancel();
            udp.Dispose();
            try
            {
                if (!receiveTask.Wait(2_000))
                    throw new TimeoutException($"[{Name}] UDP receive task did not finish within 2000 ms.");
            }
            catch (AggregateException e)
            {
                Exception inner = e.Flatten().InnerException;
                if (inner != null)
                    throw new InvalidOperationException($"[{Name}] UDP receive loop failed unexpectedly.", inner);
                throw;
            }
            finally
            {
                cts.Dispose();
            }
        }

        private DirectoryView SendRoomRequest(uint request, byte operation, uint target, int timeoutMs)
        {
            int mark = ReceivedCount;
            Send(RoomProtocol.Command(request, Membership, operation, target));
            var reply = WaitForDirectory(mark, request, timeoutMs, $"RoomRequest(req={request}, op={operation}, target={target})");
            Membership = reply.Membership;
            RoomId = reply.RoomId;
            return reply;
        }

        private DirectoryView WaitForDirectory(int fromIndex, uint expectedRequest, int timeoutMs, string description)
        {
            var pkt = WaitForPacket(fromIndex,
                p => p.Length >= 5 && p[3] == RoomProtocol.Directory && RoomProtocol.Read(p, 5) == expectedRequest,
                timeoutMs, description);
            Assert.That(Protocol.Valid(pkt.Data), Is.True, Describe("Directory packet must pass Protocol.Valid."));
            return new DirectoryView(pkt.Data);
        }

        private async Task ReceiveLoopAsync()
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var result = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                    var data = result.Buffer;
                    lock (sync)
                    {
                        received.Add(new ReceivedPacket(received.Count, data));
                        trace.Add($"<- {Summarize(data)}");
                        Monitor.PulseAll(sync);
                    }
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (cts.IsCancellationRequested) { }
            catch (SocketException) when (cts.IsCancellationRequested) { }
            catch (Exception e)
            {
                lock (sync)
                {
                    receiveError = e;
                    Monitor.PulseAll(sync);
                }
                throw;
            }
        }

        private void RecordTrace(string entry)
        {
            lock (sync) trace.Add(entry);
        }

        private static string Summarize(byte[] data)
        {
            if (data == null) return "null";
            if (data.Length < 5) return $"Raw(len={data.Length})";
            byte kind = data[3];
            byte slot = data[4];
            if (kind == Protocol.Join) return "Join";
            if (kind == Protocol.Welcome) return $"Welcome(slot={slot})";
            if (kind == Protocol.Leave) return $"Leave(slot={slot})";
            if (kind == Protocol.Pose && data.Length == 94)
                return $"Pose(slot={slot}, mask={data[5]}, seq={BitConverter.ToUInt32(data, 6)})";
            if (kind == Protocol.VoiceReady) return $"VoiceReady(slot={slot})";
            if (kind == Protocol.StatusReady) return $"StatusReady(slot={slot})";
            if (kind == Protocol.Voice && data.Length > Protocol.AudioHeader)
                return $"Voice(slot={slot}, seq={BitConverter.ToUInt32(data, 5)}, payload={data.Length - Protocol.AudioHeader}B)";
            if (kind == Protocol.Status && data.Length >= 10)
                return $"Status(slot={slot}, seq={BitConverter.ToUInt32(data, 5)}, state={data[9]})";
            if (kind == RoomProtocol.Request && data.Length == 18)
                return $"RoomRequest(req={RoomProtocol.Read(data, 5)}, origin={RoomProtocol.Read(data, 9)}, op={data[13]}, target={RoomProtocol.Read(data, 14)})";
            if (kind == RoomProtocol.Directory && Protocol.Valid(data))
                return $"Directory(slot={slot}, req={RoomProtocol.Read(data, 5)}, mem={RoomProtocol.Read(data, 9)}, room={RoomProtocol.Read(data, 13)}, res={data[17]})";
            if (kind == RoomProtocol.Scoped && data.Length >= 18)
                return $"Scoped(slot={slot}, mem={RoomProtocol.Read(data, 5)}, sender={RoomProtocol.Read(data, 9)}, inner={Summarize(RoomProtocol.Unwrap(data))})";
            if (kind == NoticeProtocol.Ready && data.Length == NoticeProtocol.ReadyLength)
                return $"NoticeReady(mem={NoticeProtocol.Membership(data)})";
            if (kind == NoticeProtocol.Message && NoticeProtocol.Valid(data))
                return $"Notice(slot={slot}, mem={NoticeProtocol.Membership(data)}, seq={NoticeProtocol.Sequence(data)}, text=\"{NoticeProtocol.ReadText(data)}\")";
            if (kind == SpaceProtocol.Ready && data.Length == SpaceProtocol.ReadyLength)
                return $"SpaceReady(mem={SpaceProtocol.Membership(data)}, rev={SpaceProtocol.ReadyRevision(data)})";
            if (kind == SpaceProtocol.Snapshot && data.Length >= SpaceProtocol.SnapshotHeader)
                return $"SpaceSnapshot(slot={slot}, mem={SpaceProtocol.Membership(data)}, rev={SpaceProtocol.SnapshotRevision(data)}, count={SpaceProtocol.SnapshotCount(data)})";
            if (kind == SpaceProtocol.Delta && data.Length >= SpaceProtocol.DeltaHeader)
                return $"SpaceDelta(slot={slot}, mem={SpaceProtocol.Membership(data)}, {SpaceProtocol.DeltaFromRevision(data)}->{SpaceProtocol.DeltaToRevision(data)}, op={SpaceProtocol.DeltaOp(data)})";
            if (kind == SpaceProtocol.Interact && data.Length == SpaceProtocol.InteractLength)
                return $"SpaceInteract(mem={SpaceProtocol.Membership(data)}, req={SpaceProtocol.InteractRequestId(data)}, entity={SpaceProtocol.InteractEntityId(data)})";
            return $"Packet(kind={kind}, slot={slot}, len={data.Length})";
        }
    }
}
