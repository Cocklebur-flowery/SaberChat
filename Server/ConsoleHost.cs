using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace SaberChat
{
    internal sealed class ConsoleHost
    {
        private const int MaxQueuedLines = 64;
        private readonly ConcurrentQueue<string> pending = new ConcurrentQueue<string>();
        private readonly SessionTable sessions;
        private readonly PluginHost plugins;
        private readonly Action<string> writeLine;
        private volatile bool stopped;

        internal ConsoleHost(SessionTable sessions, PluginHost plugins, Action<string> writeLine = null)
        {
            this.sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            this.plugins = plugins ?? throw new ArgumentNullException(nameof(plugins));
            this.writeLine = writeLine ?? Console.WriteLine;
        }

        internal void StartReader()
        {
            var thread = new Thread(ReadLoop)
            {
                IsBackground = true,
                Name = "SaberChat.Console"
            };
            thread.Start();
        }

        internal void StopReader() => stopped = true;

        private void ReadLoop()
        {
            while (!stopped)
            {
                string line;
                try { line = Console.In.ReadLine(); }
                catch (IOException) { break; }
                catch (ObjectDisposedException) { break; }
                if (line == null) break; // stdin EOF keeps the server running.
                line = line.Trim();
                if (line.Length == 0) continue;
                if (pending.Count < MaxQueuedLines) pending.Enqueue(line);
            }
        }

        internal bool Drain(int maxCommands)
        {
            for (int i = 0; i < maxCommands && pending.TryDequeue(out string line); i++)
            {
                if (Execute(line)) return true;
            }
            return false;
        }

        internal bool Execute(string line)
        {
            if (!TryParse(line, out string command, out var args, out string rawArgs)) return false;

            if (command.Equals("stop", StringComparison.OrdinalIgnoreCase))
            {
                writeLine("Stopping server...");
                return true;
            }
            if (command.Equals("help", StringComparison.OrdinalIgnoreCase))
            {
                PrintHelp();
                return false;
            }
            if (command.Equals("plugins", StringComparison.OrdinalIgnoreCase))
            {
                PrintPlugins();
                return false;
            }
            if (command.Equals("enable", StringComparison.OrdinalIgnoreCase))
            {
                if (args.Count != 1) { writeLine("Usage: enable <pluginId>"); return false; }
                plugins.Enable(args[0], out string msg);
                writeLine(msg);
                return false;
            }
            if (command.Equals("disable", StringComparison.OrdinalIgnoreCase))
            {
                if (args.Count != 1) { writeLine("Usage: disable <pluginId>"); return false; }
                plugins.Disable(args[0], out string msg);
                writeLine(msg);
                return false;
            }
            if (command.Equals("unload", StringComparison.OrdinalIgnoreCase))
            {
                if (args.Count != 1) { writeLine("Usage: unload <pluginId>"); return false; }
                plugins.Unload(args[0], out string msg);
                writeLine(msg);
                return false;
            }
            if (command.Equals("sessions", StringComparison.OrdinalIgnoreCase))
            {
                PrintSessions();
                return false;
            }
            if (command.Equals("rooms", StringComparison.OrdinalIgnoreCase))
            {
                PrintRooms();
                return false;
            }
            if (!plugins.TryExecuteCommand(command, args, rawArgs, writeLine))
                writeLine($"Unknown command '{command}'. Type 'help' for commands.");
            return false;
        }

        private void PrintHelp()
        {
            writeLine("Commands: help | plugins | enable <id> | disable <id> | unload <id> | sessions | rooms | stop");
            var custom = plugins.ListCommands();
            for (int i = 0; i < custom.Count; i++)
            {
                var c = custom[i];
                string desc = c.Description.Length > 0 ? " - " + c.Description : "";
                writeLine($"  {c.Name} [{c.PluginId}]{desc}");
            }
        }

        private void PrintPlugins()
        {
            var list = plugins.ListPlugins();
            if (list.Count == 0)
            {
                writeLine("Plugins: (none)");
                return;
            }
            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                writeLine($"  {item.Info.Id} ({item.Info.Name} v{item.Info.Version}) [{(item.Enabled ? "enabled" : "disabled")}]");
            }
        }

        private void PrintSessions()
        {
            int count = 0;
            for (int i = 1; i <= sessions.Capacity; i++)
            {
                var peer = sessions[i];
                if (peer == null) continue;
                count++;
                string name = string.IsNullOrEmpty(peer.Nickname) ? "-" : peer.Nickname;
                writeLine($"  {peer.Id} slot={peer.Slot} room={peer.Room?.Id ?? 0} name={name}");
            }
            if (count == 0) writeLine("Sessions: (none)");
        }

        private void PrintRooms()
        {
            var rooms = sessions.Directory.Rooms;
            for (int i = 0; i < rooms.Count; i++)
            {
                var room = rooms[i];
                writeLine($"  #{room.Id} {WorldDirectory.WorldName(room.World)} players={room.Count}");
            }
        }

        private static bool TryParse(string line, out string command, out List<string> args, out string rawArgs)
        {
            command = null;
            args = new List<string>();
            rawArgs = string.Empty;
            if (string.IsNullOrWhiteSpace(line)) return false;

            string trimmed = line.Trim();
            int i = 0;
            while (i < trimmed.Length && !char.IsWhiteSpace(trimmed[i])) i++;
            command = trimmed.Substring(0, i);
            while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i])) i++;
            rawArgs = i < trimmed.Length ? trimmed.Substring(i) : string.Empty;

            var token = new StringBuilder();
            bool inQuotes = false;
            bool hasToken = false;
            for (; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                    hasToken = true;
                    continue;
                }
                if (!inQuotes && char.IsWhiteSpace(c))
                {
                    if (hasToken)
                    {
                        args.Add(token.ToString());
                        token.Clear();
                        hasToken = false;
                    }
                    continue;
                }
                token.Append(c);
                hasToken = true;
            }
            if (hasToken) args.Add(token.ToString());
            return command.Length > 0;
        }
    }
}
