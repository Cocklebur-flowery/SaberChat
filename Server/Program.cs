using System;
using System.Net;
using System.Net.Sockets;

namespace SaberChat
{
    internal static class Program
    {
        static readonly IPEndPoint[] peers = new IPEndPoint[Protocol.Limit + 1];
        static readonly long[] last = new long[peers.Length];

        static readonly bool[] acceptsNames = new bool[peers.Length];

        static readonly bool[] acceptsVoice = new bool[peers.Length];

        static readonly bool[] acceptsStatus = new bool[peers.Length];

        static void Send(UdpClient udp, byte[] data, IPEndPoint target)
        {
            try { udp.Send(data, data.Length, target); }
            catch (SocketException e) { Console.Error.WriteLine(e.SocketErrorCode); }
        }

        static void Relay(UdpClient udp, byte[] data, byte slot)
        {
            data[4] = slot;
            for (int i = 1; i < peers.Length; i++)
                if (i != slot && peers[i] != null
                    && (data[3] != Protocol.Name || acceptsNames[i])
                    && (data[3] != Protocol.Status || acceptsStatus[i])
                    && (data[3] != Protocol.Voice || acceptsVoice[i]))
                    Send(udp, data, peers[i]);
        }

        static void Remove(UdpClient udp, byte slot)
        {
            peers[slot] = null;
            acceptsNames[slot] = false;
            acceptsVoice[slot] = false;
            acceptsStatus[slot] = false;
            Relay(udp, Protocol.Packet(Protocol.Leave), slot);
            Console.WriteLine($"Left {slot}");
        }

        static void Main(string[] args)
        {
            var address = args.Length == 0 ? IPAddress.Loopback : IPAddress.Parse(args[0]);
            using var udp = new UdpClient(new IPEndPoint(address, Protocol.Port));
            Console.WriteLine($"SaberChat UDP {udp.Client.LocalEndPoint}");
            while (true)
            {
                long now = Environment.TickCount64;
                for (byte i = 1; i < peers.Length; i++)
                    if (peers[i] != null && now - last[i] >= Protocol.TimeoutMs) Remove(udp, i);
                if (!udp.Client.Poll(100000, SelectMode.SelectRead)) continue;
                IPEndPoint source = null;
                byte[] data;
                try { data = udp.Receive(ref source); }
                catch (SocketException) { continue; }
                if (!Protocol.Valid(data) || data[4] != 0) continue;
                int id = Array.IndexOf(peers, source);
                if (data[3] == Protocol.Join)
                {
                    if (id < 0)
                    {
                        id = Array.IndexOf(peers, null, 1);
                        if (id < 0) continue;
                        peers[id] = source;
                        Console.WriteLine($"Joined {id}");
                    }
                    last[id] = Environment.TickCount64;
                    Send(udp, Protocol.Packet(Protocol.Welcome, (byte)id), source);
                }
                else if (id > 0 && data[3] == Protocol.Leave) Remove(udp, (byte)id);
                else if (id > 0 && data[3] == Protocol.StatusReady)
                {
                    acceptsStatus[id] = true;
                    Send(udp, Protocol.Packet(Protocol.StatusReady, (byte)id), source);
                }
                else if (id > 0 && data[3] == Protocol.Status && acceptsStatus[id])
                    Relay(udp, data, (byte)id);
                else if (id > 0 && data[3] == Protocol.VoiceReady)
                {
                    acceptsVoice[id] = true;
                    Send(udp, Protocol.Packet(Protocol.VoiceReady, (byte)id), source);
                }
                else if (id > 0 && data[3] == Protocol.Voice && acceptsVoice[id])
                    Relay(udp, data, (byte)id);
                else if (id > 0 && data[3] == Protocol.Name)
                {
                    acceptsNames[id] = true;
                    Relay(udp, data, (byte)id);
                }
                else if (id > 0 && data[3] == Protocol.Pose)
                {
                    last[id] = Environment.TickCount64;
                    Relay(udp, data, (byte)id);
                }
            }
        }
    }
}
