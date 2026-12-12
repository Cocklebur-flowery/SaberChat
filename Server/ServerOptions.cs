using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace SaberChat
{
    internal sealed class ServerOptions
    {
        internal IPAddress BindAddress { get; private set; } = IPAddress.Loopback;
        internal int MaxPlayers { get; private set; } = Protocol.Limit;

        internal static ServerOptions Parse(string[] args)
        {
            var options = new ServerOptions();
            if (args.Length == 0) return options;
            if (args.Length == 1 && !args[0].StartsWith("-", StringComparison.Ordinal))
            {
                options.BindAddress = ParseAddress(args[0]);
                return options;
            }
            if (args.Length != 2 || args[0] != "--config" || string.IsNullOrWhiteSpace(args[1]))
                throw new FormatException("Usage: SaberChat.Server [IPv4 | --config <file.json>]");

            using var file = File.OpenRead(args[1]);
            using var config = JsonDocument.Parse(file, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (config.RootElement.ValueKind != JsonValueKind.Object)
                throw new FormatException("Expected a JSON object with bindAddress and/or maxPlayers.");

            foreach (var property in config.RootElement.EnumerateObject())
            {
                var value = property.Value;
                switch (property.Name)
                {
                    case "bindAddress":
                        if (value.ValueKind != JsonValueKind.String)
                            throw new FormatException("bindAddress must be an IPv4 string.");
                        options.BindAddress = ParseAddress(value.GetString());
                        break;
                    case "maxPlayers":
                        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int limit) ||
                            limit < 1 || limit > Protocol.Limit)
                            throw new FormatException($"maxPlayers must be an integer from 1 to {Protocol.Limit}.");
                        options.MaxPlayers = limit;
                        break;
                    default:
                        throw new FormatException($"Unknown setting '{property.Name}'. Use bindAddress or maxPlayers.");
                }
            }
            return options;
        }

        private static IPAddress ParseAddress(string text)
        {
            if (!IPAddress.TryParse(text, out var address) ||
                address.AddressFamily != AddressFamily.InterNetwork || address.ToString() != text)
                throw new FormatException("bindAddress must be a dotted IPv4 address, e.g. 127.0.0.1.");
            return address;
        }
    }
}
