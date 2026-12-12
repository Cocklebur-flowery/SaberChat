using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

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

            var endpoint = new IPEndPoint(options.BindAddress, Protocol.Port);
            UdpClient udp;
            try { udp = new UdpClient(endpoint); }
            catch (SocketException e)
            {
                Console.Error.WriteLine($"Cannot bind {endpoint}: {e.SocketErrorCode}");
                return 1;
            }

            using (udp) Run(udp, new SessionTable(options.MaxPlayers));
            return 0;
        }

        static void Send(UdpClient udp, byte[] data, IPEndPoint target)
        {
            try { udp.Send(data, data.Length, target); }
            catch (SocketException e) { Console.Error.WriteLine(e.SocketErrorCode); }
        }

        static void Run(UdpClient udp, SessionTable sessions)
        {
            void Relay(byte[] data, Session sender)
            {
                data[4] = sender.Slot;
                for (int i = 1; i <= sessions.Capacity; i++)
                {
                    var recipient = sessions[i];
                    if (recipient != null && recipient != sender && recipient.Accepts(data[3]))
                        Send(udp, data, recipient.Endpoint);
                }
            }

            void Remove(Session session)
            {
                Relay(Protocol.Packet(Protocol.Leave), session);
                sessions.Remove(session, Environment.TickCount64);
                Console.WriteLine($"Left {session.Slot} session={session.Id}");
            }

            Console.WriteLine($"SaberChat UDP {udp.Client.LocalEndPoint} maxPlayers={sessions.Capacity}");
            while (true)
            {
                long now = Environment.TickCount64;
                sessions.Directory.Collect(now);
                for (int i = 1; i <= sessions.Capacity; i++)
                {
                    var peer = sessions[i];
                    if (peer != null && now - peer.LastActivity >= Protocol.TimeoutMs) Remove(peer);
                }
                if (!udp.Client.Poll(100000, SelectMode.SelectRead)) continue;
                IPEndPoint source = null;
                byte[] data;
                try { data = udp.Receive(ref source); }
                catch (SocketException) { continue; }
                if (!Protocol.Valid(data) || data[4] != 0) continue;

                if (data[3] == Protocol.Join)
                {
                    var peer = sessions.Join(source, Environment.TickCount64, out bool created);
                    if (peer == null) continue;
                    if (created) Console.WriteLine($"Joined {peer.Slot} session={peer.Id}");
                    Send(udp, Protocol.Packet(Protocol.Welcome, peer.Slot), source);
                    continue;
                }

                var sender = sessions.Find(source);
                if (sender == null) continue;
                switch (data[3])
                {
                    case Protocol.Leave:
                        Remove(sender);
                        break;
                    case Protocol.StatusReady:
                        sender.AcceptsStatus = true;
                        Send(udp, Protocol.Packet(Protocol.StatusReady, sender.Slot), source);
                        break;
                    case Protocol.VoiceReady:
                        sender.AcceptsVoice = true;
                        Send(udp, Protocol.Packet(Protocol.VoiceReady, sender.Slot), source);
                        break;
                    case Protocol.Status when sender.AcceptsStatus:
                    case Protocol.Voice when sender.AcceptsVoice:
                        Relay(data, sender);
                        break;
                    case Protocol.Name:
                        sender.AcceptsNames = true;
                        Relay(data, sender);
                        break;
                    case Protocol.Pose:
                        sender.LastActivity = Environment.TickCount64;
                        Relay(data, sender);
                        break;
                }
            }
        }
    }
}
