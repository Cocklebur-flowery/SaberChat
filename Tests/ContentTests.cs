using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using NUnit.Framework;

namespace SaberChat.Tests
{
    [TestFixture]
    [Category("R0c-F")]
    [NonParallelizable]
    public sealed class ContentTests
    {
        private const int LargeBundleSize = 8 * 1024 * 1024; // 8 MiB: bounded, fast to hash, larger than loopback TCP buffers.
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        [Test]
        public void EmptyWorldsDirectoryStartsUdpOnlyWithoutContentTcp()
        {
            string tempDir;
            using (var server = LoopbackServer.Create())
            {
                tempDir = server.TempDirectory;
                server.CreateEmptyWorldsDirectory();
                server.Start();

                Assert.That(server.StdoutContains("SaberChat Content TCP"), Is.False,
                    $"Empty worlds/ directory must not start Content TCP.\n{server.FormatDiagnostics()}");

                using (var client = new LoopbackClient("UdpOnly", server))
                {
                    var dir = client.JoinAndBrowse(1);
                    Assert.That(dir.Result, Is.EqualTo(RoomProtocol.Ok));
                }

                // Bind a temporary TcpListener on 127.0.0.1:38408 to prove TCP is free without probing any external service.
                var tcpProbe = new TcpListener(IPAddress.Loopback, Protocol.Port);
                try
                {
                    tcpProbe.Start(1);
                }
                catch (SocketException e)
                {
                    Assert.Fail(
                        $"TCP {IPAddress.Loopback}:{Protocol.Port} should be free when worlds/ is empty, but bind failed ({e.SocketErrorCode}); either the server opened TCP unexpectedly or another process occupies the port.\n{server.FormatDiagnostics()}");
                }
                finally
                {
                    tcpProbe.Stop();
                }

                Assert.That(server.Stop(), Is.EqualTo(0), server.FormatDiagnostics());
            }

            Assert.That(Directory.Exists(tempDir), Is.False,
                $"Temporary directory '{tempDir}' must be deleted.");
        }

        [Test]
        public void DependencyCycleManifestFailsStartupWithLocatableError()
        {
            string tempDir;
            using (var server = LoopbackServer.Create())
            {
                tempDir = server.TempDirectory;
                var bundleA = WriteSyntheticBundle(server.WorldsDirectory, 256, seed: 0x11);
                var bundleB = WriteSyntheticBundle(server.WorldsDirectory, 256, seed: 0x22);

                WriteManifestJson(server.WorldsDirectory, "Lounge", BuildManifestJson(
                    worldId: "Lounge",
                    contentVersion: "1.0.0",
                    entryBundle: "bundle-a",
                    bundles: new[]
                    {
                        ("bundle-a", bundleA.Size, bundleA.ShaHex, new[] { "bundle-b" }),
                        ("bundle-b", bundleB.Size, bundleB.ShaHex, new[] { "bundle-a" })
                    }));

                int exitCode = server.StartAndWaitForExit();
                string stderr = string.Join("\n", server.StderrSince(0));
                Assert.That(exitCode, Is.EqualTo(2), server.FormatDiagnostics());
                Assert.That(stderr, Does.Contain("Content error:"));
                Assert.That(stderr, Does.Contain("worlds/Lounge/manifest.json"));
                Assert.That(stderr, Does.Contain("cycle").IgnoreCase);
            }

            Assert.That(Directory.Exists(tempDir), Is.False);
        }

        [Test]
        public void BundleDigestMismatchFailsStartupWithLocatableError()
        {
            string tempDir;
            using (var server = LoopbackServer.Create())
            {
                tempDir = server.TempDirectory;
                var bundle = WriteSyntheticBundle(server.WorldsDirectory, 512, seed: 0x33);

                // Corrupt one byte in place while keeping identical file length.
                byte[] corrupted = File.ReadAllBytes(bundle.Path);
                corrupted[0] ^= 0xFF;
                File.WriteAllBytes(bundle.Path, corrupted);

                WriteManifestJson(server.WorldsDirectory, "Lounge", BuildManifestJson(
                    worldId: "Lounge",
                    contentVersion: "1.0.0",
                    entryBundle: "lounge-main",
                    bundles: new[]
                    {
                        ("lounge-main", bundle.Size, bundle.ShaHex, Array.Empty<string>())
                    }));

                int exitCode = server.StartAndWaitForExit();
                string stderr = string.Join("\n", server.StderrSince(0));
                Assert.That(exitCode, Is.EqualTo(2), server.FormatDiagnostics());
                Assert.That(stderr, Does.Contain("Content error:"));
                Assert.That(stderr, Does.Contain("lounge-main"));
                Assert.That(stderr, Does.Contain("SHA-256 mismatch"));
            }

            Assert.That(Directory.Exists(tempDir), Is.False);
        }

        [Test]
        public void InvalidUnicodeManifestsFailStartupWithLocatableError()
        {
            // 1. Lone surrogate JSON escape (\ud800) must exit 2 with locatable manifest path.
            string tempDir1;
            using (var server = LoopbackServer.Create())
            {
                tempDir1 = server.TempDirectory;
                var bundle = WriteSyntheticBundle(server.WorldsDirectory, 128, seed: 0x44);
                string rawJson =
                    "{\n" +
                    "  \"schemaVersion\": 1,\n" +
                    "  \"worldId\": \"Lounge\",\n" +
                    "  \"contentVersion\": \"\\ud800\",\n" +
                    "  \"platform\": \"win64\",\n" +
                    "  \"compression\": \"lz4\",\n" +
                    "  \"typeTree\": true,\n" +
                    "  \"unityVersion\": \"2022.3.22f1\",\n" +
                    "  \"entry\": { \"kind\": \"scene\", \"bundle\": \"lounge-main\", \"assetPath\": \"Assets/Lounge/Main.unity\" },\n" +
                    $"  \"bundles\": [{{ \"name\": \"lounge-main\", \"size\": {bundle.Size}, \"sha256\": \"{bundle.ShaHex}\", \"dependencies\": [] }}]\n" +
                    "}";
                WriteManifestJson(server.WorldsDirectory, "Lounge", rawJson);

                int exitCode = server.StartAndWaitForExit();
                string stderr = string.Join("\n", server.StderrSince(0));
                Assert.That(exitCode, Is.EqualTo(2), server.FormatDiagnostics());
                Assert.That(stderr, Does.Contain("Content error:"));
                Assert.That(stderr, Does.Contain("worlds/Lounge/manifest.json"));
            }
            Assert.That(Directory.Exists(tempDir1), Is.False);

            // 2. Invalid raw UTF-8 byte sequence must also exit 2 with locatable manifest path.
            string tempDir2;
            using (var server = LoopbackServer.Create())
            {
                tempDir2 = server.TempDirectory;
                string loungeDir = Path.Combine(server.WorldsDirectory, "Lounge");
                Directory.CreateDirectory(loungeDir);
                File.WriteAllBytes(Path.Combine(loungeDir, "manifest.json"), new byte[] { 0x7B, 0xFF, 0xFE, 0x7D });

                int exitCode = server.StartAndWaitForExit();
                string stderr = string.Join("\n", server.StderrSince(0));
                Assert.That(exitCode, Is.EqualTo(2), server.FormatDiagnostics());
                Assert.That(stderr, Does.Contain("Content error:"));
                Assert.That(stderr, Does.Contain("worlds/Lounge/manifest.json"));
                Assert.That(stderr, Does.Contain("UTF-8"));
            }
            Assert.That(Directory.Exists(tempDir2), Is.False);
        }

        [Test]
        public void RegisteredManifestAndBundlesMatchByteForByteAndHandleHalfPacketsAndErrors()
        {
            string tempDir;
            using (var server = LoopbackServer.Create())
            {
                tempDir = server.TempDirectory;
                var shared = WriteSyntheticBundle(server.WorldsDirectory, 4_096, seed: 0x51);
                var main = WriteSyntheticBundle(server.WorldsDirectory, 24_576, seed: 0x62);
                byte[] sharedBytes = File.ReadAllBytes(shared.Path);
                byte[] mainBytes = File.ReadAllBytes(main.Path);

                string manifestJson = BuildManifestJson(
                    worldId: "Lounge",
                    contentVersion: "1.2.3",
                    entryBundle: "lounge-main",
                    bundles: new[]
                    {
                        ("lounge-main", main.Size, main.ShaHex, new[] { "shared-materials" }),
                        ("shared-materials", shared.Size, shared.ShaHex, Array.Empty<string>())
                    });
                byte[] manifestBytes = WriteManifestJson(server.WorldsDirectory, "Lounge", manifestJson);
                byte[] manifestSha = SHA256.HashData(manifestBytes);

                server.Start();
                AssertContentTcpReady(server, worlds: 1, bundles: 2);

                // Exact byte-for-byte manifest & bundle downloads.
                byte[] downloadedManifest = DownloadExact(ContentProtocol.KindManifest, manifestSha, manifestBytes.Length);
                Assert.That(downloadedManifest, Is.EqualTo(manifestBytes));

                byte[] downloadedShared = DownloadExact(ContentProtocol.KindBundle, shared.ShaBytes, sharedBytes.Length);
                Assert.That(downloadedShared, Is.EqualTo(sharedBytes));

                byte[] downloadedMain = DownloadExact(ContentProtocol.KindBundle, main.ShaBytes, mainBytes.Length);
                Assert.That(downloadedMain, Is.EqualTo(mainBytes));

                // Split (half-packet) valid request reassembles cleanly.
                using (var tcp = ConnectContentClient())
                {
                    var stream = tcp.GetStream();
                    byte[] req = ContentProtocol.BuildRequest(ContentProtocol.KindManifest, manifestSha);
                    stream.Write(req, 0, 13);
                    stream.Flush();
                    stream.Write(req, 13, req.Length - 13);
                    stream.Flush();

                    byte[] header = ReadExactBytes(stream, ContentProtocol.ResponseHeaderLength);
                    Assert.That(ContentProtocol.TryParseResponseHeader(header, out byte status, out ulong length, out byte[] digest), Is.True);
                    Assert.That(status, Is.EqualTo(ContentProtocol.StatusOk));
                    Assert.That(length, Is.EqualTo((ulong)manifestBytes.Length));
                    Assert.That(digest, Is.EqualTo(manifestSha));
                    byte[] body = ReadExactBytes(stream, (int)length);
                    Assert.That(body, Is.EqualTo(manifestBytes));
                    Assert.That(stream.ReadByte(), Is.EqualTo(-1), "Server must close connection after single response.");
                }

                // Truncated half-packet closed by client must not crash server or leak concurrency permits.
                SendTruncatedRequestAndExpectEof(ContentProtocol.BuildRequest(ContentProtocol.KindManifest, manifestSha));

                // Protocol error status headers: NotFound, UnsupportedVersion, BadRequest.
                byte[] unknownSha = SHA256.HashData(Utf8NoBom.GetBytes("unregistered-content"));
                AssertErrorResponse(ContentProtocol.BuildRequest(ContentProtocol.KindBundle, unknownSha),
                    ContentProtocol.StatusNotFound);

                byte[] wrongVersion = ContentProtocol.BuildRequest(ContentProtocol.KindManifest, manifestSha);
                wrongVersion[3] = (byte)'2'; // "SCC2"
                AssertErrorResponse(wrongVersion, ContentProtocol.StatusUnsupportedVersion);

                byte[] badKind = ContentProtocol.BuildRequest(ContentProtocol.KindManifest, manifestSha);
                badKind[4] = 9;
                AssertErrorResponse(badKind, ContentProtocol.StatusBadRequest);

                // Positive control after malformed/half-packet traffic: normal bundle download still succeeds.
                byte[] afterErrors = DownloadExact(ContentProtocol.KindBundle, shared.ShaBytes, sharedBytes.Length);
                Assert.That(afterErrors, Is.EqualTo(sharedBytes));

                Assert.That(server.Stop(), Is.EqualTo(0), server.FormatDiagnostics());
            }

            Assert.That(Directory.Exists(tempDir), Is.False);
        }

        [Test]
        public void ConcurrencyLimitReturnsBusyWhileUdpRemainsResponsive()
        {
            string tempDir;
            using (var server = LoopbackServer.Create())
            {
                tempDir = server.TempDirectory;
                var bigBundle = WriteSyntheticBundle(server.WorldsDirectory, LargeBundleSize, seed: 0x77);
                WriteManifestJson(server.WorldsDirectory, "Lounge", BuildManifestJson(
                    worldId: "Lounge",
                    contentVersion: "1.0.0",
                    entryBundle: "lounge-big",
                    bundles: new[]
                    {
                        ("lounge-big", bigBundle.Size, bigBundle.ShaHex, Array.Empty<string>())
                    }));

                server.Start();
                AssertContentTcpReady(server, worlds: 1, bundles: 1);

                var holders = new List<TcpClient>(ContentServer.MaxConcurrentTransfers);
                try
                {
                    byte[] bundleReq = ContentProtocol.BuildRequest(ContentProtocol.KindBundle, bigBundle.ShaBytes);
                    for (int i = 0; i < ContentServer.MaxConcurrentTransfers; i++)
                        SendTruncatedRequestAndExpectEof(bundleReq);

                    for (int i = 0; i < ContentServer.MaxConcurrentTransfers; i++)
                    {
                        var holder = ConnectContentClient(receiveBufferSize: 4_096);
                        holders.Add(holder);
                        var stream = holder.GetStream();
                        stream.Write(bundleReq, 0, bundleReq.Length);
                        stream.Flush();

                        byte[] header = ReadExactBytes(stream, ContentProtocol.ResponseHeaderLength);
                        Assert.That(ContentProtocol.TryParseResponseHeader(header, out byte status, out ulong length, out byte[] sha),
                            Is.True, $"Holder #{i + 1} expected valid SCC1 response header.");
                        Assert.That(status, Is.EqualTo(ContentProtocol.StatusOk));
                        Assert.That(length, Is.EqualTo((ulong)LargeBundleSize));
                        Assert.That(sha, Is.EqualTo(bigBundle.ShaBytes));
                        ReadExactBytes(stream, 16); // Confirms streaming started and keeps socket stalled mid-bundle.
                    }

                    // 5th concurrent TCP connection must receive StatusBusy with zero length, zero digest, and no body.
                    using (var fifth = ConnectContentClient())
                    {
                        var stream = fifth.GetStream();
                        byte[] busyHeader = ReadExactBytes(stream, ContentProtocol.ResponseHeaderLength);
                        Assert.That(ContentProtocol.TryParseResponseHeader(busyHeader, out byte status, out ulong length, out byte[] sha),
                            Is.True, "5th connection should receive a valid Busy SCC1 header.");
                        Assert.That(status, Is.EqualTo(ContentProtocol.StatusBusy));
                        Assert.That(length, Is.EqualTo(0UL));
                        Assert.That(sha, Is.Null);
                        Assert.That(stream.ReadByte(), Is.EqualTo(-1), "Busy response must carry no body.");
                    }

                    // While all 4 TCP transfers remain saturated, UDP Join/Browse/Create still responds promptly.
                    using (var udpClient = new LoopbackClient("UdpWhileTcpBusy", server))
                    {
                        var dir = udpClient.JoinAndBrowse(1);
                        Assert.That(dir.Result, Is.EqualTo(RoomProtocol.Ok));
                        var created = udpClient.CreateRoom(2, world: 1);
                        Assert.That(created.Result, Is.EqualTo(RoomProtocol.Ok));
                        Assert.That(created.RoomId, Is.EqualTo(2u));
                    }
                }
                finally
                {
                    for (int i = 0; i < holders.Count; i++)
                        holders[i].Dispose();
                }

                Assert.That(server.Stop(), Is.EqualTo(0), server.FormatDiagnostics());
            }

            Assert.That(Directory.Exists(tempDir), Is.False);
        }

        [Test]
        public void StopDuringActiveDownloadExitsCleanlyAndReleasesBundleFile()
        {
            string tempDir;
            using (var server = LoopbackServer.Create())
            {
                tempDir = server.TempDirectory;
                var bigBundle = WriteSyntheticBundle(server.WorldsDirectory, LargeBundleSize, seed: 0x88);
                byte[] expectedPrefix = new byte[1_024];
                using (var fs = File.OpenRead(bigBundle.Path))
                    Assert.That(ContentProtocol.ReadExact(fs, expectedPrefix, 0, expectedPrefix.Length), Is.True);

                WriteManifestJson(server.WorldsDirectory, "Lounge", BuildManifestJson(
                    worldId: "Lounge",
                    contentVersion: "1.0.0",
                    entryBundle: "lounge-big",
                    bundles: new[]
                    {
                        ("lounge-big", bigBundle.Size, bigBundle.ShaHex, Array.Empty<string>())
                    }));

                server.Start();
                AssertContentTcpReady(server, worlds: 1, bundles: 1);

                long totalPayloadRead = 0;
                using (var tcp = ConnectContentClient(receiveBufferSize: 4_096))
                {
                    var stream = tcp.GetStream();
                    byte[] req = ContentProtocol.BuildRequest(ContentProtocol.KindBundle, bigBundle.ShaBytes);
                    stream.Write(req, 0, req.Length);
                    stream.Flush();

                    // Prove download has started: valid StatusOk header + verified first 1024 payload bytes.
                    byte[] header = ReadExactBytes(stream, ContentProtocol.ResponseHeaderLength);
                    Assert.That(ContentProtocol.TryParseResponseHeader(header, out byte status, out ulong length, out byte[] sha), Is.True);
                    Assert.That(status, Is.EqualTo(ContentProtocol.StatusOk));
                    Assert.That(length, Is.EqualTo((ulong)LargeBundleSize));
                    Assert.That(sha, Is.EqualTo(bigBundle.ShaBytes));

                    byte[] prefix = ReadExactBytes(stream, expectedPrefix.Length);
                    Assert.That(prefix, Is.EqualTo(expectedPrefix));
                    totalPayloadRead += prefix.Length;

                    // Stop the server while the download is still actively stalled mid-transfer.
                    int exitCode = server.Stop(timeoutMs: 6_000);
                    Assert.That(exitCode, Is.EqualTo(0), server.FormatDiagnostics());
                    Assert.That(server.StdoutContains("Stopping server..."), Is.True, server.FormatDiagnostics());

                    // Drain remaining buffered bytes: accept ONLY EOF or genuine reset/abort (never read timeout).
                    var drainBuffer = new byte[16_384];
                    try
                    {
                        while (true)
                        {
                            int n = stream.Read(drainBuffer, 0, drainBuffer.Length);
                            if (n <= 0) break;
                            totalPayloadRead += n;
                        }
                    }
                    catch (IOException e) when (e.InnerException is SocketException se && IsDisconnectError(se.SocketErrorCode))
                    {
                    }
                    catch (SocketException se) when (IsDisconnectError(se.SocketErrorCode))
                    {
                    }
                }

                Assert.That(totalPayloadRead, Is.GreaterThanOrEqualTo(expectedPrefix.Length));
                Assert.That(totalPayloadRead, Is.LessThan(LargeBundleSize),
                    $"Expected stop to interrupt transfer mid-download, but read {totalPayloadRead}/{LargeBundleSize} bytes.");

                // Verify the server closed its pinned FileShare.Read bundle handle on exit.
                using (var exclusive = new FileStream(bigBundle.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Assert.That(exclusive.Length, Is.EqualTo(LargeBundleSize));
            }

            Assert.That(Directory.Exists(tempDir), Is.False,
                $"Temporary directory '{tempDir}' must be deleted after active-download shutdown.");
        }

        private readonly struct StagedBundle
        {
            internal readonly string Path;
            internal readonly long Size;
            internal readonly byte[] ShaBytes;
            internal readonly string ShaHex;

            internal StagedBundle(string path, long size, byte[] shaBytes, string shaHex)
            {
                Path = path;
                Size = size;
                ShaBytes = shaBytes;
                ShaHex = shaHex;
            }
        }

        private static StagedBundle WriteSyntheticBundle(string worldsDir, int sizeBytes, byte seed)
        {
            string bundlesDir = Path.Combine(worldsDir, "bundles");
            Directory.CreateDirectory(bundlesDir);

            string tempPath = Path.Combine(bundlesDir, "staging-" + Guid.NewGuid().ToString("N") + ".tmp");
            byte[] shaBytes;
            var chunk = new byte[Math.Min(16_384, sizeBytes)];
            for (int i = 0; i < chunk.Length; i++)
                chunk[i] = (byte)(seed + (i * 31));

            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16_384))
            {
                int remaining = sizeBytes;
                int block = 0;
                while (remaining > 0)
                {
                    int count = Math.Min(chunk.Length, remaining);
                    chunk[0] = (byte)(seed ^ (block & 0xFF));
                    fs.Write(chunk, 0, count);
                    hash.AppendData(chunk, 0, count);
                    remaining -= count;
                    block++;
                }
                shaBytes = hash.GetHashAndReset();
            }

            string shaHex = ContentProtocol.ToHexLower(shaBytes);
            string finalPath = Path.Combine(bundlesDir, shaHex + ".bundle");
            if (File.Exists(finalPath)) File.Delete(tempPath);
            else File.Move(tempPath, finalPath);

            return new StagedBundle(finalPath, sizeBytes, shaBytes, shaHex);
        }

        private static byte[] WriteManifestJson(string worldsDir, string worldId, string json)
        {
            string worldDir = Path.Combine(worldsDir, worldId);
            Directory.CreateDirectory(worldDir);
            byte[] bytes = Utf8NoBom.GetBytes(json);
            File.WriteAllBytes(Path.Combine(worldDir, "manifest.json"), bytes);
            return bytes;
        }

        private static string BuildManifestJson(string worldId, string contentVersion, string entryBundle,
            (string Name, long Size, string ShaHex, string[] Deps)[] bundles)
        {
            var bundleDtos = new ContentProtocol.BundleDescriptor[bundles.Length];
            for (int i = 0; i < bundles.Length; i++)
            {
                bundleDtos[i] = new ContentProtocol.BundleDescriptor
                {
                    Name = bundles[i].Name,
                    Size = bundles[i].Size,
                    Sha256 = bundles[i].ShaHex,
                    Dependencies = bundles[i].Deps
                };
            }

            var manifest = new ContentProtocol.WorldManifest
            {
                SchemaVersion = ContentProtocol.ManifestSchemaVersion,
                WorldId = worldId,
                ContentVersion = contentVersion,
                Platform = ContentProtocol.RequiredPlatform,
                Compression = ContentProtocol.RequiredCompression,
                TypeTree = true,
                UnityVersion = "2022.3.22f1",
                Entry = new ContentProtocol.EntryDescriptor
                {
                    Kind = ContentProtocol.EntryKindScene,
                    Bundle = entryBundle,
                    AssetPath = $"Assets/SaberChatWorlds/{worldId}/{worldId}.unity"
                },
                Bundles = bundleDtos
            };

            return JsonSerializer.Serialize(manifest, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            });
        }

        private static void AssertContentTcpReady(LoopbackServer server, int worlds, int bundles)
        {
            string expected = $"SaberChat Content TCP {server.EndPoint} worlds={worlds} bundles={bundles}";
            Assert.That(server.StdoutContains(expected), Is.True,
                $"Expected own child Content TCP banner '{expected}' before opening SCC1 connections.\n{server.FormatDiagnostics()}");
        }

        private static bool IsDisconnectError(SocketError code) =>
            code == SocketError.ConnectionReset ||
            code == SocketError.ConnectionAborted ||
            code == SocketError.Shutdown;

        private static TcpClient ConnectContentClient(int receiveBufferSize = 0, int connectTimeoutMs = 5_000)
        {
            var client = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                client.NoDelay = true;
                client.SendTimeout = 5_000;
                client.ReceiveTimeout = 5_000;
                if (receiveBufferSize > 0)
                    client.ReceiveBufferSize = receiveBufferSize;
                using var cts = new CancellationTokenSource(connectTimeoutMs);
                client.ConnectAsync(IPAddress.Loopback, Protocol.Port, cts.Token).AsTask().GetAwaiter().GetResult();
                return client;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        private static byte[] DownloadExact(byte kind, byte[] expectedSha, int expectedLength)
        {
            using var tcp = ConnectContentClient();
            var stream = tcp.GetStream();
            byte[] req = ContentProtocol.BuildRequest(kind, expectedSha);
            stream.Write(req, 0, req.Length);
            stream.Flush();

            byte[] header = ReadExactBytes(stream, ContentProtocol.ResponseHeaderLength);
            Assert.That(ContentProtocol.TryParseResponseHeader(header, out byte status, out ulong length, out byte[] sha),
                Is.True, "Expected valid SCC1 response header.");
            Assert.That(status, Is.EqualTo(ContentProtocol.StatusOk));
            Assert.That(length, Is.EqualTo((ulong)expectedLength));
            Assert.That(sha, Is.EqualTo(expectedSha));

            byte[] body = ReadExactBytes(stream, expectedLength);
            Assert.That(stream.ReadByte(), Is.EqualTo(-1), "Server must close TCP connection after payload.");
            return body;
        }

        private static void AssertErrorResponse(byte[] rawRequest, byte expectedStatus)
        {
            using var tcp = ConnectContentClient();
            var stream = tcp.GetStream();
            stream.Write(rawRequest, 0, rawRequest.Length);
            stream.Flush();

            byte[] header = ReadExactBytes(stream, ContentProtocol.ResponseHeaderLength);
            Assert.That(ContentProtocol.TryParseResponseHeader(header, out byte status, out ulong length, out byte[] sha),
                Is.True, $"Expected valid SCC1 error header for status {expectedStatus}.");
            Assert.That(status, Is.EqualTo(expectedStatus));
            Assert.That(length, Is.EqualTo(0UL));
            Assert.That(sha, Is.Null, "Error response digest must be all zeros.");
            Assert.That(stream.ReadByte(), Is.EqualTo(-1), "Error response must carry no body.");
        }

        private static void SendTruncatedRequestAndExpectEof(byte[] validRequest)
        {
            using var half = ConnectContentClient();
            var stream = half.GetStream();
            stream.Write(validRequest, 0, 11);
            stream.Flush();
            half.Client.Shutdown(SocketShutdown.Send);
            Assert.That(stream.ReadByte(), Is.EqualTo(-1),
                "Server must close with EOF and no response bytes after a truncated 11-byte request.");
        }

        private static byte[] ReadExactBytes(NetworkStream stream, int count)
        {
            var buffer = new byte[count];
            Assert.That(ContentProtocol.ReadExact(stream, buffer, 0, count), Is.True,
                $"TCP stream ended before reading {count} bytes.");
            return buffer;
        }
    }
}
