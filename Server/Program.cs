using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;

namespace SaberChat
{
    internal static class Program
    {
        static int Main(string[] args)
        {
            ServerOptions options;
            try { options = ServerOptions.Parse(args); }
            catch (Exception e) when (e is FormatException || e is JsonException || e is IOException ||
                                      e is UnauthorizedAccessException || e is ArgumentException ||
                                      e is InvalidOperationException)
            {
                Console.Error.WriteLine($"Configuration error: {e.Message}");
                return 2;
            }

            ContentCatalog catalog;
            try { catalog = ContentCatalog.Load(); }
            catch (Exception e) when (e is InvalidDataException || e is JsonException || e is IOException ||
                                      e is UnauthorizedAccessException || e is ArgumentException ||
                                      e is InvalidOperationException)
            {
                Console.Error.WriteLine($"Content error: {e.Message}");
                return 2;
            }

            using (catalog)
            {
                var endpoint = new IPEndPoint(options.BindAddress, Protocol.Port);
                UdpClient udp;
                try { udp = new UdpClient(endpoint); }
                catch (SocketException e)
                {
                    Console.Error.WriteLine($"Cannot bind {endpoint}: {e.SocketErrorCode}");
                    return 1;
                }

                using (udp)
                {
                    ContentServer contentServer = null;
                    if (catalog.HasContent)
                    {
                        contentServer = new ContentServer(options.BindAddress, Protocol.Port, catalog);
                        try { contentServer.Start(); }
                        catch (SocketException e)
                        {
                            Console.Error.WriteLine($"Cannot bind TCP {endpoint}: {e.SocketErrorCode}");
                            contentServer.Dispose();
                            return 1;
                        }
                        Console.WriteLine($"SaberChat Content TCP {contentServer.LocalEndPoint} worlds={catalog.WorldCount} bundles={catalog.BundleCount}");
                    }

                    using (contentServer)
                        Run(udp, new SessionTable(options.MaxPlayers));
                }
            }
            return 0;
        }

        static void Send(UdpClient udp, byte[] data, IPEndPoint target)
        {
            try { udp.Send(data, data.Length, target); }
            catch (SocketException e) { Console.Error.WriteLine(e.SocketErrorCode); }
        }

        static void Run(UdpClient udp, SessionTable sessions)
        {
            var runtime = new ServerRuntime(sessions, (data, target) => Send(udp, data, target),
                static () => Environment.TickCount64);
            var console = new ConsoleHost(sessions, runtime.Plugins);
            using var stop = new CancellationTokenSource();

            void OnCancel(object sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                try { stop.Cancel(); }
                catch (ObjectDisposedException) { }
            }

            Console.CancelKeyPress += OnCancel;
            runtime.Plugins.LoadAll();
            console.StartReader();
            Console.WriteLine($"SaberChat UDP {udp.Client.LocalEndPoint} maxPlayers={sessions.Capacity}");
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    if (console.Drain(8))
                    {
                        stop.Cancel();
                        break;
                    }
                    runtime.Tick();
                    if (!udp.Client.Poll(100000, SelectMode.SelectRead)) continue;
                    IPEndPoint source = null;
                    byte[] data;
                    try { data = udp.Receive(ref source); }
                    catch (SocketException) { continue; }
                    runtime.Receive(source, data);
                }
            }
            finally
            {
                console.StopReader();
                Console.CancelKeyPress -= OnCancel;
                runtime.Plugins.Shutdown();
            }
        }
    }
}
