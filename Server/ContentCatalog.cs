using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;

namespace SaberChat
{
    internal sealed class ContentCatalog : IDisposable
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly JsonSerializerOptions ManifestJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false,
            MaxDepth = 16
        };

        internal sealed class WorldContent
        {
            internal readonly byte WorldIndex;
            internal readonly string WorldId;
            internal readonly string ContentVersion;
            internal readonly byte[] ManifestBytes;
            internal readonly byte[] ManifestSha256;
            internal readonly string ManifestSha256Hex;
            internal readonly ContentProtocol.WorldManifest Manifest;

            internal int ManifestSize => ManifestBytes.Length;

            internal WorldContent(byte worldIndex, byte[] manifestBytes, byte[] manifestSha256,
                string manifestSha256Hex, ContentProtocol.WorldManifest manifest)
            {
                WorldIndex = worldIndex;
                WorldId = manifest.WorldId;
                ContentVersion = manifest.ContentVersion;
                ManifestBytes = manifestBytes;
                ManifestSha256 = manifestSha256;
                ManifestSha256Hex = manifestSha256Hex;
                Manifest = manifest;
            }
        }

        internal sealed class BundleFile : IDisposable
        {
            private readonly FileStream stream;
            internal readonly long Size;
            internal readonly byte[] Sha256;
            internal readonly string Sha256Hex;

            internal SafeFileHandle Handle => stream.SafeFileHandle;

            internal BundleFile(FileStream stream, long size, byte[] sha256, string sha256Hex)
            {
                this.stream = stream;
                Size = size;
                Sha256 = sha256;
                Sha256Hex = sha256Hex;
            }

            public void Dispose() => stream.Dispose();
        }

        private readonly Dictionary<byte, WorldContent> worldsByIndex = new Dictionary<byte, WorldContent>();
        private readonly Dictionary<string, WorldContent> manifestsBySha = new Dictionary<string, WorldContent>(StringComparer.Ordinal);
        private readonly Dictionary<string, BundleFile> bundlesBySha = new Dictionary<string, BundleFile>(StringComparer.Ordinal);
        private bool disposed;

        internal bool HasContent => worldsByIndex.Count > 0;
        internal int WorldCount => worldsByIndex.Count;
        internal int BundleCount => bundlesBySha.Count;

        internal bool TryGetWorld(byte worldIndex, out WorldContent world) =>
            worldsByIndex.TryGetValue(worldIndex, out world);

        internal bool TryGetManifest(string sha256Hex, out byte[] rawBytes, out byte[] sha256)
        {
            if (manifestsBySha.TryGetValue(sha256Hex, out var world))
            {
                rawBytes = world.ManifestBytes;
                sha256 = world.ManifestSha256;
                return true;
            }
            rawBytes = null;
            sha256 = null;
            return false;
        }

        internal bool TryGetBundle(string sha256Hex, out BundleFile bundle) =>
            bundlesBySha.TryGetValue(sha256Hex, out bundle);

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var bundle in bundlesBySha.Values)
                bundle.Dispose();
        }

        internal static ContentCatalog Load(string worldsDirectory = null)
        {
            var catalog = new ContentCatalog();
            try
            {
                string root = Path.GetFullPath(worldsDirectory ?? Path.Combine(AppContext.BaseDirectory, "worlds"));
                if (!InspectRootDirectory(root)) return catalog;

                string[] entries = Directory.GetFileSystemEntries(root);
                Array.Sort(entries, StringComparer.Ordinal);
                string bundlesDir = Path.Combine(root, "bundles");
                string bundlesPrefix = AppendDirectorySeparator(Path.GetFullPath(bundlesDir));
                bool bundlesDirChecked = false;

                for (int i = 0; i < entries.Length; i++)
                {
                    string entryPath = entries[i];
                    string name = Path.GetFileName(entryPath);
                    if (string.IsNullOrEmpty(name)) continue;

                    FileAttributes attrs = EnsureNoLink(entryPath, $"worlds/{name}");
                    if ((attrs & FileAttributes.Directory) == 0)
                    {
                        if (string.Equals(name, "bundles", StringComparison.OrdinalIgnoreCase) ||
                            MatchesKnownWorldIgnoreCase(name))
                            throw new InvalidDataException($"Expected directory at 'worlds/{name}', found file.");
                        continue;
                    }

                    if (string.Equals(name, "bundles", StringComparison.Ordinal))
                    {
                        bundlesDirChecked = true;
                        continue;
                    }
                    if (string.Equals(name, "bundles", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Bundle directory must be lowercase 'bundles', found '{name}'.");
                    if (string.Equals(name, RoomProtocol.Worlds[0], StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"World '{RoomProtocol.Worlds[0]}' is built-in and cannot use external content.");

                    int worldIndex = FindNonLobbyWorld(name);
                    if (worldIndex < 0)
                        throw new InvalidDataException($"Unknown world content directory 'worlds/{name}'.");
                    if (catalog.worldsByIndex.ContainsKey((byte)worldIndex))
                        throw new InvalidDataException($"Duplicate world content entry for '{name}'.");

                    string manifestLabel = $"worlds/{name}/manifest.json";
                    string manifestPath = Path.Combine(entryPath, "manifest.json");
                    FileAttributes manifestAttrs = EnsureNoLink(manifestPath, manifestLabel, "file");
                    if ((manifestAttrs & FileAttributes.Directory) != 0)
                        throw new InvalidDataException($"Expected file at '{manifestLabel}', found directory.");

                    byte[] rawManifest = ReadManifestBytes(manifestPath, manifestLabel);
                    var manifest = DeserializeManifest(rawManifest, manifestLabel);
                    if (!ContentProtocol.ValidateManifest(manifest, name, out string error))
                        throw new InvalidDataException($"Invalid manifest '{manifestLabel}': {error}");

                    if (!bundlesDirChecked)
                    {
                        FileAttributes bundlesAttrs = EnsureNoLink(bundlesDir, "worlds/bundles", "directory");
                        if ((bundlesAttrs & FileAttributes.Directory) == 0)
                            throw new InvalidDataException("Expected directory at 'worlds/bundles', found file.");
                        bundlesDirChecked = true;
                    }

                    for (int b = 0; b < manifest.Bundles.Length; b++)
                    {
                        var spec = manifest.Bundles[b];
                        if (catalog.bundlesBySha.TryGetValue(spec.Sha256, out var existing))
                        {
                            if (existing.Size != spec.Size)
                                throw new InvalidDataException(
                                    $"Bundle '{spec.Name}' ({spec.Sha256}) in '{name}' declares size {spec.Size}, conflicts with {existing.Size}.");
                            continue;
                        }

                        string bundleLabel = $"worlds/bundles/{spec.Sha256}.bundle";
                        string bundlePath = Path.GetFullPath(Path.Combine(bundlesDir, spec.Sha256 + ".bundle"));
                        if (!bundlePath.StartsWith(bundlesPrefix, StringComparison.Ordinal))
                            throw new InvalidDataException($"Bundle path escaped worlds/bundles for '{spec.Name}'.");
                        FileAttributes bundleAttrs = EnsureNoLink(bundlePath, bundleLabel, "file");
                        if ((bundleAttrs & FileAttributes.Directory) != 0)
                            throw new InvalidDataException($"Expected file at '{bundleLabel}', found directory.");

                        var pinned = OpenAndVerifyBundle(bundlePath, spec, name);
                        catalog.bundlesBySha[spec.Sha256] = pinned;
                    }

                    byte[] manifestSha = SHA256.HashData(rawManifest);
                    string manifestHex = ContentProtocol.ToHexLower(manifestSha);
                    var worldContent = new WorldContent((byte)worldIndex, rawManifest, manifestSha, manifestHex, manifest);
                    catalog.worldsByIndex[(byte)worldIndex] = worldContent;
                    catalog.manifestsBySha[manifestHex] = worldContent;
                }

                return catalog;
            }
            catch
            {
                catalog.Dispose();
                throw;
            }
        }

        private static bool InspectRootDirectory(string root)
        {
            if (new FileInfo(root).LinkTarget != null)
                throw new InvalidDataException("Symbolic link is not allowed: worlds directory.");

            FileAttributes attrs;
            try { attrs = File.GetAttributes(root); }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }

            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Symbolic link or reparse point is not allowed: worlds directory.");
            if ((attrs & FileAttributes.Directory) == 0)
                throw new InvalidDataException("'worlds' exists but is not a directory.");
            return true;
        }

        private static FileAttributes EnsureNoLink(string path, string label, string missingKind = null)
        {
            if (new FileInfo(path).LinkTarget != null)
                throw new InvalidDataException($"Symbolic link is not allowed: {label}.");
            FileAttributes attrs;
            try { attrs = File.GetAttributes(path); }
            catch (FileNotFoundException) when (missingKind != null)
            {
                throw new InvalidDataException($"Missing required {missingKind} '{label}'.");
            }
            catch (DirectoryNotFoundException) when (missingKind != null)
            {
                throw new InvalidDataException($"Missing required {missingKind} '{label}'.");
            }
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Symbolic link or reparse point is not allowed: {label}.");
            return attrs;
        }

        private static byte[] ReadManifestBytes(string path, string label)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
            if (stream.Length < 1 || stream.Length > ContentProtocol.MaxManifestBytes)
                throw new InvalidDataException(
                    $"Manifest '{label}' size {stream.Length} out of range (1..{ContentProtocol.MaxManifestBytes}).");
            var bytes = new byte[stream.Length];
            if (!ContentProtocol.ReadExact(stream, bytes, 0, bytes.Length))
                throw new InvalidDataException($"Manifest '{label}' changed size during read.");
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                throw new InvalidDataException($"Manifest '{label}' must be UTF-8 without BOM.");
            try { StrictUtf8.GetString(bytes); }
            catch (DecoderFallbackException)
            {
                throw new InvalidDataException($"Manifest '{label}' is not valid UTF-8.");
            }
            return bytes;
        }

        private static ContentProtocol.WorldManifest DeserializeManifest(byte[] rawBytes, string label)
        {
            try
            {
                return JsonSerializer.Deserialize<ContentProtocol.WorldManifest>(rawBytes, ManifestJsonOptions);
            }
            catch (Exception e) when (e is JsonException || e is InvalidOperationException || e is NotSupportedException)
            {
                throw new InvalidDataException($"Invalid JSON in '{label}': {e.Message}", e);
            }
        }

        private static BundleFile OpenAndVerifyBundle(string path, ContentProtocol.BundleDescriptor spec, string worldName)
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                16384, FileOptions.Asynchronous | FileOptions.RandomAccess);
            try
            {
                if (stream.Length != spec.Size)
                    throw new InvalidDataException(
                        $"Bundle '{spec.Name}' ({spec.Sha256}) in '{worldName}' size mismatch: manifest={spec.Size}, disk={stream.Length}.");

                using var sha = SHA256.Create();
                byte[] actualSha = sha.ComputeHash(stream);
                if (stream.Position != spec.Size || stream.Length != spec.Size)
                    throw new InvalidDataException(
                        $"Bundle '{spec.Name}' ({spec.Sha256}) in '{worldName}' changed size during verification.");

                string actualHex = ContentProtocol.ToHexLower(actualSha);
                if (!string.Equals(actualHex, spec.Sha256, StringComparison.Ordinal))
                    throw new InvalidDataException(
                        $"Bundle '{spec.Name}' SHA-256 mismatch: manifest={spec.Sha256}, disk={actualHex}.");

                return new BundleFile(stream, spec.Size, actualSha, spec.Sha256);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        private static bool MatchesKnownWorldIgnoreCase(string name)
        {
            for (int i = 0; i < RoomProtocol.Worlds.Length; i++)
                if (string.Equals(RoomProtocol.Worlds[i], name, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static int FindNonLobbyWorld(string folder)
        {
            for (int i = 1; i < RoomProtocol.Worlds.Length; i++)
                if (string.Equals(RoomProtocol.Worlds[i], folder, StringComparison.Ordinal))
                    return i;
            return -1;
        }

        private static string AppendDirectorySeparator(string path) =>
            path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;
    }
}
