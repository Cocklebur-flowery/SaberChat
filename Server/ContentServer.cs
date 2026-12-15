using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace SaberChat
{
    internal sealed class ContentServer : IDisposable
    {
        internal const int MaxConcurrentTransfers = 4;
        internal const int ReadTimeoutMs = 5000;
        internal const int WriteTimeoutMs = 15000;
        private const int BusyRejectTimeoutMs = 500;
        private const int ShutdownWaitMs = 2000;
        private const int StreamBufferSize = 16384;

        private readonly IPEndPoint endpoint;
        private readonly ContentCatalog catalog;
        private readonly SemaphoreSlim concurrency = new SemaphoreSlim(MaxConcurrentTransfers, MaxConcurrentTransfers);
        private readonly CancellationTokenSource shutdown = new CancellationTokenSource();
        private readonly object workersLock = new object();
        private readonly List<Task> activeWorkers = new List<Task>(MaxConcurrentTransfers);
        private TcpListener listener;
        private Task acceptTask;
        private bool disposed;

        internal ContentServer(IPAddress bindAddress, int port, ContentCatalog catalog)
        {
            endpoint = new IPEndPoint(bindAddress, port);
            this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        internal EndPoint LocalEndPoint => listener?.LocalEndpoint ?? endpoint;

        internal void Start()
        {
            listener = new TcpListener(endpoint);
            listener.Start(16);
            acceptTask = Task.Run(() => AcceptLoopAsync(shutdown.Token));
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { shutdown.Cancel(); }
            catch (ObjectDisposedException) { }
            try { listener?.Stop(); }
            catch (SocketException) { }

            if (acceptTask != null)
            {
                try { acceptTask.Wait(ShutdownWaitMs); }
                catch (AggregateException) { }
            }

            Task[] remaining;
            lock (workersLock) remaining = activeWorkers.ToArray();
            if (remaining.Length > 0)
            {
                try { Task.WaitAll(remaining, ShutdownWaitMs); }
                catch (AggregateException) { }
            }

            shutdown.Dispose();
            concurrency.Dispose();
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }

                if (!concurrency.Wait(0))
                {
                    await RejectBusyAsync(client, ct).ConfigureAwait(false);
                    continue;
                }

                TrackWorker(Task.Run(() => HandleClientAsync(client, ct)));
            }
        }

        private void TrackWorker(Task worker)
        {
            lock (workersLock) activeWorkers.Add(worker);
            _ = worker.ContinueWith(RemoveWorker, this, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private static void RemoveWorker(Task finished, object state)
        {
            var server = (ContentServer)state;
            lock (server.workersLock) server.activeWorkers.Remove(finished);
        }

        private static async Task RejectBusyAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    var stream = client.GetStream();
                    var header = ContentProtocol.BuildResponseHeader(ContentProtocol.StatusBusy, 0, null);
                    using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    writeCts.CancelAfter(BusyRejectTimeoutMs);
                    await stream.WriteAsync(header, 0, header.Length, writeCts.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (IsExpectedNetworkError(e)) { }
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    var stream = client.GetStream();
                    var req = new byte[ContentProtocol.RequestLength];
                    bool gotRequest;
                    using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        readCts.CancelAfter(ReadTimeoutMs);
                        gotRequest = await ReadExactAsync(stream, req, 0, req.Length, readCts.Token).ConfigureAwait(false);
                    }
                    if (!gotRequest) return;

                    if (!ContentProtocol.TryParseRequest(req, out byte kind, out byte[] shaBytes, out byte errorStatus))
                    {
                        await WriteErrorAsync(stream, errorStatus, ct).ConfigureAwait(false);
                        return;
                    }

                    string hex = ContentProtocol.ToHexLower(shaBytes);
                    if (kind == ContentProtocol.KindManifest)
                    {
                        if (!catalog.TryGetManifest(hex, out byte[] rawManifest, out byte[] storedSha))
                        {
                            await WriteErrorAsync(stream, ContentProtocol.StatusNotFound, ct).ConfigureAwait(false);
                            return;
                        }
                        var header = ContentProtocol.BuildResponseHeader(
                            ContentProtocol.StatusOk, (ulong)rawManifest.Length, storedSha);
                        await WriteChunkAsync(stream, header, header.Length, ct).ConfigureAwait(false);
                        await WriteChunkAsync(stream, rawManifest, rawManifest.Length, ct).ConfigureAwait(false);
                        return;
                    }

                    if (!catalog.TryGetBundle(hex, out var bundle))
                    {
                        await WriteErrorAsync(stream, ContentProtocol.StatusNotFound, ct).ConfigureAwait(false);
                        return;
                    }

                    var bundleHeader = ContentProtocol.BuildResponseHeader(
                        ContentProtocol.StatusOk, (ulong)bundle.Size, bundle.Sha256);
                    await WriteChunkAsync(stream, bundleHeader, bundleHeader.Length, ct).ConfigureAwait(false);

                    var buffer = new byte[StreamBufferSize];
                    long fileOffset = 0;
                    long remaining = bundle.Size;
                    while (remaining > 0)
                    {
                        int toRead = (int)Math.Min(buffer.Length, remaining);
                        int read = await RandomAccess.ReadAsync(
                            bundle.Handle, buffer.AsMemory(0, toRead), fileOffset, ct).ConfigureAwait(false);
                        if (read <= 0) return;
                        await WriteChunkAsync(stream, buffer, read, ct).ConfigureAwait(false);
                        fileOffset += read;
                        remaining -= read;
                    }
                }
            }
            catch (Exception e) when (IsExpectedNetworkError(e)) { }
            finally
            {
                try { concurrency.Release(); }
                catch (ObjectDisposedException) { }
            }
        }

        private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, int offset, int count, CancellationToken ct)
        {
            int total = 0;
            while (total < count)
            {
                int read = await stream.ReadAsync(buffer, offset + total, count - total, ct).ConfigureAwait(false);
                if (read <= 0) return false;
                total += read;
            }
            return true;
        }

        private static Task WriteErrorAsync(NetworkStream stream, byte status, CancellationToken ct)
        {
            var header = ContentProtocol.BuildResponseHeader(status, 0, null);
            return WriteChunkAsync(stream, header, header.Length, ct);
        }

        private static async Task WriteChunkAsync(NetworkStream stream, byte[] buffer, int count, CancellationToken ct)
        {
            using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            writeCts.CancelAfter(WriteTimeoutMs);
            await stream.WriteAsync(buffer, 0, count, writeCts.Token).ConfigureAwait(false);
        }

        private static bool IsExpectedNetworkError(Exception e) =>
            e is IOException || e is SocketException || e is OperationCanceledException || e is ObjectDisposedException;
    }
}
