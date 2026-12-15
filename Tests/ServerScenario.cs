using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using NUnit.Framework;

namespace SaberChat.Tests
{
    internal readonly struct SentPacket
    {
        internal readonly long Time;
        internal readonly IPEndPoint Target;
        internal readonly byte[] Data;

        internal SentPacket(long time, IPEndPoint target, byte[] data)
        {
            Time = time;
            Target = target;
            Data = data;
        }

        internal byte Kind => Data.Length > 3 ? Data[3] : (byte)0;
        internal byte Slot => Data.Length > 4 ? Data[4] : (byte)0;
    }

    internal readonly struct DirectoryView
    {
        internal readonly byte Slot;
        internal readonly uint Request;
        internal readonly uint Membership;
        internal readonly uint RoomId;
        internal readonly byte Result;
        internal readonly byte Capacity;
        internal readonly RoomProtocol.Room[] Rooms;
        internal readonly byte[] Raw;

        internal DirectoryView(byte[] data)
        {
            Raw = data;
            Slot = data[4];
            Request = RoomProtocol.Read(data, 5);
            Membership = RoomProtocol.Read(data, 9);
            RoomId = RoomProtocol.Read(data, 13);
            Result = data[17];
            Capacity = data[18];
            Rooms = RoomProtocol.Rooms(data);
        }

        internal int CountOf(uint roomId)
        {
            for (int i = 0; i < Rooms.Length; i++)
                if (Rooms[i].Id == roomId) return Rooms[i].Count;
            return -1;
        }
    }

    internal readonly struct ClientLease
    {
        internal readonly IPEndPoint Endpoint;
        internal readonly byte Slot;
        internal readonly uint Membership;
        internal readonly uint RoomId;

        internal ClientLease(IPEndPoint endpoint, byte slot, uint membership, uint roomId)
        {
            Endpoint = endpoint;
            Slot = slot;
            Membership = membership;
            RoomId = roomId;
        }
    }

    internal sealed class ServerScenario : IDisposable
    {
        private readonly List<SentPacket> sent = new List<SentPacket>();
        private readonly List<string> trace = new List<string>();
        private readonly Dictionary<IPEndPoint, string> labels = new Dictionary<IPEndPoint, string>();
        private readonly string ownedTempDirectory;
        private bool disposed;

        internal long Now { get; private set; }
        internal ServerRuntime Runtime { get; private set; }
        internal SessionTable Sessions => Runtime.Sessions;
        internal WorldDirectory Directory => Runtime.Sessions.Directory;
        internal int PacketCount => sent.Count;

        internal ServerScenario(int capacity = Protocol.Limit, long startTime = 1_000)
            : this(capacity, startTime, pluginsDirectory: null, ownedTempDirectory: null)
        {
        }

        private ServerScenario(int capacity, long startTime, string pluginsDirectory, string ownedTempDirectory)
        {
            Now = startTime;
            this.ownedTempDirectory = ownedTempDirectory;
            string isolatedPlugins = pluginsDirectory ??
                Path.Combine(Path.GetTempPath(), "SaberChat.Tests.NoPlugins." + Guid.NewGuid().ToString("N"));
            Runtime = new ServerRuntime(new SessionTable(capacity), RecordSent, () => Now, isolatedPlugins);
            Runtime.Plugins.LoadAll();
        }

        internal static ServerScenario WithAccessPlugin(int capacity = Protocol.Limit, long startTime = 1_000)
        {
            string sourceDir = FindExamplePluginDirectory("Access");
            string tempRoot = System.IO.Directory.CreateTempSubdirectory("SaberChat.Tests.Plugins.").FullName;
            string pluginsRoot = Path.Combine(tempRoot, "plugins");
            string accessDir = Path.Combine(pluginsRoot, "Access");

            ServerScenario scenario = null;
            try
            {
                System.IO.Directory.CreateDirectory(accessDir);
                File.Copy(Path.Combine(sourceDir, "Access.dll"), Path.Combine(accessDir, "Access.dll"));
                string deps = Path.Combine(sourceDir, "Access.deps.json");
                if (File.Exists(deps))
                    File.Copy(deps, Path.Combine(accessDir, "Access.deps.json"));

                scenario = new ServerScenario(capacity, startTime, pluginsRoot, tempRoot);
                var loaded = scenario.Runtime.Plugins.ListPlugins();
                Assert.That(loaded.Count, Is.EqualTo(1),
                    $"Expected only the isolated Access plugin to load from '{pluginsRoot}'.");
                Assert.That(loaded[0].Info.Id, Is.EqualTo("saberchat.access"));
                Assert.That(loaded[0].Enabled, Is.True, "Access plugin should be enabled after LoadAll.");
                return scenario;
            }
            catch (Exception failure)
            {
                try
                {
                    if (scenario != null) scenario.Dispose();
                    else ReleaseTempDirectory(tempRoot);
                }
                catch (Exception cleanupFailure)
                {
                    throw new AggregateException("Plugin scenario setup failed and cleanup also failed.",
                        failure, cleanupFailure);
                }
                throw;
            }
        }

        internal IPEndPoint Endpoint(int port, string label = null)
        {
            var endpoint = new IPEndPoint(IPAddress.Loopback, port);
            if (!string.IsNullOrEmpty(label)) labels[endpoint] = label;
            return endpoint;
        }

        internal void SetTime(long nowMs)
        {
            if (nowMs < Now)
                throw new ArgumentOutOfRangeException(nameof(nowMs), $"Clock cannot move backwards ({Now} -> {nowMs}).");
            Now = nowMs;
        }

        internal void Advance(long deltaMs) => SetTime(Now + deltaMs);

        internal void Tick()
        {
            trace.Add($"t={Now} tick");
            Runtime.Tick();
        }

        internal void TickAt(long nowMs)
        {
            SetTime(nowMs);
            Tick();
        }

        internal void Send(IPEndPoint source, byte[] packet)
        {
            trace.Add($"t={Now} {LabelOf(source)} -> server {Summarize(packet)}");
            Runtime.Receive(source, packet != null ? (byte[])packet.Clone() : null);
        }

        internal List<string> ExecuteCommand(string line)
        {
            var output = new List<string>();
            var console = new ConsoleHost(Sessions, Runtime.Plugins, output.Add);
            console.Execute(line);
            trace.Add($"t={Now} console `{line}` -> {string.Join(" | ", output)}");
            return output;
        }

        internal bool DisablePlugin(string pluginId)
        {
            bool ok = Runtime.Plugins.Disable(pluginId, out string message);
            trace.Add($"t={Now} plugin disable {pluginId} -> ok={ok} ({message})");
            return ok;
        }

        internal List<SentPacket> PacketsSince(int mark, IPEndPoint target = null)
        {
            var result = new List<SentPacket>();
            for (int i = mark; i < sent.Count; i++)
            {
                if (target != null && !target.Equals(sent[i].Target)) continue;
                result.Add(sent[i]);
            }
            return result;
        }

        internal ClientLease JoinAndBrowse(IPEndPoint client, uint browseRequest = 1)
        {
            int joinMark = PacketCount;
            Send(client, Protocol.Packet(Protocol.Join));
            var joinReplies = PacketsSince(joinMark, client);
            Assert.That(joinReplies.Count, Is.EqualTo(1), Describe("Join should produce one Welcome packet."));
            Assert.That(joinReplies[0].Kind, Is.EqualTo(Protocol.Welcome), Describe("Expected Welcome after Join."));
            byte slot = joinReplies[0].Slot;

            int browseMark = PacketCount;
            Send(client, RoomProtocol.Command(browseRequest, 0, RoomProtocol.Browse, 0));
            var browseReplies = PacketsSince(browseMark, client);
            Assert.That(browseReplies.Count, Is.EqualTo(1), Describe("Browse should produce one Directory packet."));
            var dir = DecodeDirectory(browseReplies[0].Data);
            Assert.That(dir.Result, Is.EqualTo(RoomProtocol.Ok), Describe("Browse should succeed with Ok."));
            Assert.That(dir.Slot, Is.EqualTo(slot), Describe("Directory slot should match Welcome slot."));
            return new ClientLease(client, slot, dir.Membership, dir.RoomId);
        }

        internal DirectoryView DecodeDirectory(byte[] data)
        {
            Assert.That(data, Is.Not.Null, Describe("Expected a Directory packet."));
            Assert.That(data.Length >= 5 && data[3] == RoomProtocol.Directory, Is.True,
                Describe($"Expected RoomProtocol.Directory, got {Summarize(data)}."));
            Assert.That(Protocol.Valid(data), Is.True, Describe("Server Directory packet must pass Protocol.Valid."));
            return new DirectoryView(data);
        }

        internal string Describe(string expectation)
        {
            var sb = new StringBuilder();
            sb.AppendLine(expectation);
            sb.AppendLine("Event sequence:");
            for (int i = 0; i < trace.Count; i++)
                sb.Append("  ").Append(i + 1).Append(". ").AppendLine(trace[i]);
            return sb.ToString();
        }

        internal static byte[] BuildPose(uint sequence, byte mask = 1, float x = 0f, float y = 1.5f, float z = 0f)
        {
            var packet = Protocol.Packet(Protocol.Pose);
            packet[5] = mask;
            BitConverter.GetBytes(sequence).CopyTo(packet, 6);
            for (int joint = 0; joint < 3; joint++)
            {
                if ((mask & (1 << joint)) == 0) continue;
                int offset = 10 + joint * 28;
                BitConverter.GetBytes(x).CopyTo(packet, offset);
                BitConverter.GetBytes(y).CopyTo(packet, offset + 4);
                BitConverter.GetBytes(z).CopyTo(packet, offset + 8);
                BitConverter.GetBytes(1f).CopyTo(packet, offset + 24);
            }
            return packet;
        }

        internal static byte[] BuildVoice(uint sequence, int payloadLength = 16)
        {
            var packet = Protocol.Packet(Protocol.Voice);
            Array.Resize(ref packet, Protocol.AudioHeader + payloadLength);
            BitConverter.GetBytes(sequence).CopyTo(packet, 5);
            for (int i = 0; i < payloadLength; i++)
                packet[Protocol.AudioHeader + i] = (byte)(i + 1);
            return packet;
        }

        internal static SpaceProtocol.EntityData MakeEntitySpec(
            byte shape = SpaceProtocol.ShapeSphere,
            bool interactable = true,
            float x = 0f, float y = 1.5f, float z = 0f,
            float scale = 0.5f,
            byte r = 240, byte g = 200, byte b = 80,
            string label = "Lamp")
        {
            return new SpaceProtocol.EntityData
            {
                Shape = shape,
                Interactable = interactable,
                R = r, G = g, B = b,
                PosX = x, PosY = y, PosZ = z,
                RotX = 0f, RotY = 0f, RotZ = 0f, RotW = 1f,
                ScaleX = scale, ScaleY = scale, ScaleZ = scale,
                Label = label
            };
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ShutdownPlugins();
            if (ownedTempDirectory != null)
                ReleaseTempDirectory(ownedTempDirectory);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ShutdownPlugins()
        {
            var runtime = Runtime;
            Runtime = null;
            runtime?.Plugins.Shutdown();
        }

        private static void ReleaseTempDirectory(string directory)
        {
            for (int attempt = 0; attempt < 10 && System.IO.Directory.Exists(directory); attempt++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                try
                {
                    System.IO.Directory.Delete(directory, recursive: true);
                    return;
                }
                catch (Exception e) when (attempt < 9 && (e is IOException || e is UnauthorizedAccessException))
                {
                }
            }
        }

        private void RecordSent(byte[] data, IPEndPoint target)
        {
            var copy = (byte[])data.Clone();
            sent.Add(new SentPacket(Now, target, copy));
            trace.Add($"t={Now} server -> {LabelOf(target)} {Summarize(copy)}");
        }

        private string LabelOf(IPEndPoint endpoint) =>
            endpoint != null && labels.TryGetValue(endpoint, out string name) ? name : endpoint?.ToString() ?? "null";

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
            if (kind == Protocol.Voice) return $"Voice(slot={slot}, len={data.Length})";
            if (kind == Protocol.Name) return $"Name(slot={slot}, len={data.Length})";
            if (kind == RoomProtocol.Request && data.Length == 18)
                return $"RoomRequest(req={RoomProtocol.Read(data, 5)}, origin={RoomProtocol.Read(data, 9)}, op={data[13]}, target={RoomProtocol.Read(data, 14)})";
            if (kind == RoomProtocol.Directory && Protocol.Valid(data))
            {
                var rooms = RoomProtocol.Rooms(data);
                var sb = new StringBuilder();
                sb.Append($"Directory(slot={slot}, req={RoomProtocol.Read(data, 5)}, mem={RoomProtocol.Read(data, 9)}, room={RoomProtocol.Read(data, 13)}, res={data[17]}, rooms=[");
                for (int i = 0; i < rooms.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append('#').Append(rooms[i].Id).Append(':').Append(rooms[i].Count);
                }
                sb.Append("])");
                return sb.ToString();
            }
            if (kind == RoomProtocol.Scoped && data.Length >= 18)
                return $"Scoped(slot={slot}, mem={RoomProtocol.Read(data, 5)}, sender={RoomProtocol.Read(data, 9)}, inner={Summarize(RoomProtocol.Unwrap(data))})";
            if (kind == NoticeProtocol.Ready && data.Length == NoticeProtocol.ReadyLength)
                return $"NoticeReady(mem={NoticeProtocol.Membership(data)})";
            if (kind == NoticeProtocol.Message && NoticeProtocol.Valid(data))
                return $"Notice(slot={slot}, mem={NoticeProtocol.Membership(data)}, seq={NoticeProtocol.Sequence(data)})";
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

        private static string FindExamplePluginDirectory(string pluginName)
        {
            string baseDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            var tfmDir = new DirectoryInfo(baseDir);
            var configDir = tfmDir.Parent;
            if (configDir == null || string.IsNullOrEmpty(configDir.Name) || string.IsNullOrEmpty(tfmDir.Name))
                throw new DirectoryNotFoundException(
                    $"Cannot determine test configuration and target framework from '{baseDir}'.");

            var dir = tfmDir;
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Examples", pluginName, pluginName + ".csproj")))
                dir = dir.Parent;
            if (dir == null)
                throw new DirectoryNotFoundException(
                    $"Could not locate repository root containing Examples/{pluginName}/{pluginName}.csproj from '{baseDir}'.");

            string pluginDir = Path.Combine(dir.FullName, "Examples", pluginName, "bin", configDir.Name, tfmDir.Name);
            string dllPath = Path.Combine(pluginDir, pluginName + ".dll");
            if (!File.Exists(dllPath))
                throw new FileNotFoundException($"Compiled example plugin was not found at '{dllPath}'.", dllPath);

            return pluginDir;
        }
    }
}
