using System;
using System.Collections.Generic;
using System.IO;

namespace SaberChat
{
    // Formal v1 read-only world content TCP framing and manifest contract.
    // All multi-byte integers are little endian. Compatible with Unity 2022 and .NET 10.
    internal static class ContentProtocol
    {
        internal const byte Magic0 = 83, Magic1 = 67, Magic2 = 67, VersionByte = 49; // "SCC1"
        internal const int ManifestSchemaVersion = 1;
        internal const int Sha256Length = 32;
        internal const int RequestLength = 37;
        internal const int ResponseHeaderLength = 45;

        internal const byte KindManifest = 1, KindBundle = 2;
        internal const byte StatusOk = 0, StatusBadRequest = 1, StatusNotFound = 2,
            StatusBusy = 3, StatusUnsupportedVersion = 4, StatusInternalError = 5;

        internal const int MaxManifestBytes = 64 * 1024;
        internal const int MaxBundlesPerWorld = 32;
        internal const long MaxBundleBytes = 128L * 1024L * 1024L;
        internal const long MaxWorldTotalBytes = 256L * 1024L * 1024L;
        internal const int MaxIdLength = 64;
        internal const int MaxAssetPathLength = 256;

        internal const string RequiredPlatform = "win64";
        internal const string RequiredCompression = "lz4";
        internal const string RequiredUnityPrefix = "2022.3.";
        internal const string EntryKindScene = "scene";
        internal const string EntryKindPrefab = "prefab";

        internal sealed class WorldManifest
        {
            public int SchemaVersion { get; set; }
            public string WorldId { get; set; }
            public string ContentVersion { get; set; }
            public string Platform { get; set; }
            public string Compression { get; set; }
            public bool TypeTree { get; set; }
            public string UnityVersion { get; set; }
            public EntryDescriptor Entry { get; set; }
            public BundleDescriptor[] Bundles { get; set; }
        }

        internal sealed class EntryDescriptor
        {
            public string Kind { get; set; }
            public string Bundle { get; set; }
            public string AssetPath { get; set; }
        }

        internal sealed class BundleDescriptor
        {
            public string Name { get; set; }
            public long Size { get; set; }
            public string Sha256 { get; set; }
            public string[] Dependencies { get; set; }
        }

        internal static byte[] BuildRequest(byte kind, byte[] sha256)
        {
            if (kind != KindManifest && kind != KindBundle)
                throw new ArgumentOutOfRangeException(nameof(kind));
            if (sha256 == null || sha256.Length != Sha256Length)
                throw new ArgumentException("SHA-256 must be 32 bytes.", nameof(sha256));

            var data = new byte[RequestLength];
            data[0] = Magic0;
            data[1] = Magic1;
            data[2] = Magic2;
            data[3] = VersionByte;
            data[4] = kind;
            Buffer.BlockCopy(sha256, 0, data, 5, Sha256Length);
            return data;
        }

        internal static bool TryParseRequest(byte[] data, out byte kind, out byte[] sha256, out byte errorStatus)
        {
            kind = 0;
            sha256 = null;
            errorStatus = StatusBadRequest;
            if (data == null || data.Length != RequestLength) return false;
            if (data[0] != Magic0 || data[1] != Magic1 || data[2] != Magic2) return false;
            if (data[3] != VersionByte)
            {
                errorStatus = StatusUnsupportedVersion;
                return false;
            }
            if (data[4] != KindManifest && data[4] != KindBundle) return false;

            kind = data[4];
            sha256 = new byte[Sha256Length];
            Buffer.BlockCopy(data, 5, sha256, 0, Sha256Length);
            errorStatus = StatusOk;
            return true;
        }

        internal static byte[] BuildResponseHeader(byte status, ulong payloadLength, byte[] sha256)
        {
            var data = new byte[ResponseHeaderLength];
            data[0] = Magic0;
            data[1] = Magic1;
            data[2] = Magic2;
            data[3] = VersionByte;
            data[4] = status;
            if (status == StatusOk)
            {
                if (sha256 == null || sha256.Length != Sha256Length)
                    throw new ArgumentException("SHA-256 must be 32 bytes for Ok response.", nameof(sha256));
                BitConverter.GetBytes(payloadLength).CopyTo(data, 5);
                Buffer.BlockCopy(sha256, 0, data, 13, Sha256Length);
            }
            return data;
        }

        internal static bool TryParseResponseHeader(byte[] data, out byte status, out ulong payloadLength, out byte[] sha256)
        {
            status = StatusBadRequest;
            payloadLength = 0;
            sha256 = null;
            if (data == null || data.Length != ResponseHeaderLength) return false;
            if (data[0] != Magic0 || data[1] != Magic1 || data[2] != Magic2 || data[3] != VersionByte)
                return false;
            if (data[4] > StatusInternalError) return false;

            status = data[4];
            payloadLength = BitConverter.ToUInt64(data, 5);
            if (status != StatusOk)
            {
                if (payloadLength != 0) return false;
                for (int i = 13; i < ResponseHeaderLength; i++)
                    if (data[i] != 0) return false;
                return true;
            }
            if (payloadLength == 0 || payloadLength > (ulong)MaxBundleBytes)
                return false;

            sha256 = new byte[Sha256Length];
            Buffer.BlockCopy(data, 13, sha256, 0, Sha256Length);
            return true;
        }

        internal static bool ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = stream.Read(buffer, offset + total, count - total);
                if (read <= 0) return false;
                total += read;
            }
            return true;
        }

        internal static bool TryParseSha256Hex(string hex, out byte[] bytes)
        {
            bytes = null;
            if (hex == null || hex.Length != Sha256Length * 2) return false;
            var result = new byte[Sha256Length];
            for (int i = 0; i < Sha256Length; i++)
            {
                int hi = HexValue(hex[i * 2]);
                int lo = HexValue(hex[i * 2 + 1]);
                if (hi < 0 || lo < 0) return false;
                result[i] = (byte)((hi << 4) | lo);
            }
            bytes = result;
            return true;
        }

        internal static string ToHexLower(byte[] bytes)
        {
            if (bytes == null || bytes.Length != Sha256Length)
                throw new ArgumentException("SHA-256 must be 32 bytes.", nameof(bytes));
            const string digits = "0123456789abcdef";
            var chars = new char[Sha256Length * 2];
            for (int i = 0; i < Sha256Length; i++)
            {
                byte b = bytes[i];
                chars[i * 2] = digits[b >> 4];
                chars[i * 2 + 1] = digits[b & 0x0F];
            }
            return new string(chars);
        }

        internal static bool ValidateManifest(WorldManifest manifest, string expectedWorldId, out string error)
        {
            error = null;
            if (manifest == null) { error = "Manifest is null."; return false; }
            if (manifest.SchemaVersion != ManifestSchemaVersion)
            {
                error = $"Unsupported schemaVersion {manifest.SchemaVersion}; expected {ManifestSchemaVersion}.";
                return false;
            }
            if (!IsValidIdentifier(manifest.WorldId, true))
            {
                error = "Invalid worldId.";
                return false;
            }
            if (!string.IsNullOrEmpty(expectedWorldId) &&
                !string.Equals(manifest.WorldId, expectedWorldId, StringComparison.Ordinal))
            {
                error = $"worldId '{manifest.WorldId}' does not match directory '{expectedWorldId}'.";
                return false;
            }
            if (!IsValidVersion(manifest.ContentVersion))
            {
                error = "Invalid contentVersion.";
                return false;
            }
            if (!string.Equals(manifest.Platform, RequiredPlatform, StringComparison.Ordinal))
            {
                error = $"Unsupported platform '{manifest.Platform}'; expected '{RequiredPlatform}'.";
                return false;
            }
            if (!string.Equals(manifest.Compression, RequiredCompression, StringComparison.Ordinal))
            {
                error = $"Unsupported compression '{manifest.Compression}'; expected '{RequiredCompression}'.";
                return false;
            }
            if (!manifest.TypeTree)
            {
                error = "typeTree must be true.";
                return false;
            }
            if (!IsValidUnityVersion(manifest.UnityVersion))
            {
                error = $"Unsupported unityVersion '{manifest.UnityVersion}'; expected '{RequiredUnityPrefix}*'.";
                return false;
            }
            if (manifest.Bundles == null || manifest.Bundles.Length == 0 || manifest.Bundles.Length > MaxBundlesPerWorld)
            {
                error = $"bundles count must be between 1 and {MaxBundlesPerWorld}.";
                return false;
            }

            var byName = new Dictionary<string, int>(manifest.Bundles.Length, StringComparer.Ordinal);
            var bySha = new Dictionary<string, int>(manifest.Bundles.Length, StringComparer.Ordinal);
            long totalSize = 0;

            for (int i = 0; i < manifest.Bundles.Length; i++)
            {
                var bundle = manifest.Bundles[i];
                if (bundle == null) { error = $"bundles[{i}] is null."; return false; }
                if (!IsValidIdentifier(bundle.Name, false))
                {
                    error = $"Invalid bundle name '{bundle.Name}'.";
                    return false;
                }
                if (byName.ContainsKey(bundle.Name))
                {
                    error = $"Duplicate bundle name '{bundle.Name}'.";
                    return false;
                }
                if (bundle.Size < 1 || bundle.Size > MaxBundleBytes)
                {
                    error = $"Bundle '{bundle.Name}' size {bundle.Size} out of range (1..{MaxBundleBytes}).";
                    return false;
                }
                totalSize += bundle.Size;
                if (totalSize > MaxWorldTotalBytes)
                {
                    error = $"Total bundle size exceeds {MaxWorldTotalBytes} bytes.";
                    return false;
                }
                if (!TryParseSha256Hex(bundle.Sha256, out _))
                {
                    error = $"Bundle '{bundle.Name}' has invalid lowercase sha256.";
                    return false;
                }
                if (bySha.ContainsKey(bundle.Sha256))
                {
                    error = $"Duplicate bundle sha256 '{bundle.Sha256}' in manifest.";
                    return false;
                }
                if (bundle.Dependencies == null)
                {
                    error = $"Bundle '{bundle.Name}' dependencies must be an array.";
                    return false;
                }
                byName[bundle.Name] = i;
                bySha[bundle.Sha256] = i;
            }

            if (manifest.Entry == null) { error = "entry is required."; return false; }
            bool isScene = string.Equals(manifest.Entry.Kind, EntryKindScene, StringComparison.Ordinal);
            bool isPrefab = string.Equals(manifest.Entry.Kind, EntryKindPrefab, StringComparison.Ordinal);
            if (!isScene && !isPrefab)
            {
                error = $"Invalid entry.kind '{manifest.Entry.Kind}'; expected 'scene' or 'prefab'.";
                return false;
            }
            if (string.IsNullOrEmpty(manifest.Entry.Bundle) || !byName.ContainsKey(manifest.Entry.Bundle))
            {
                error = $"entry.bundle '{manifest.Entry.Bundle}' does not match any declared bundle.";
                return false;
            }
            if (!IsValidAssetPath(manifest.Entry.AssetPath, isScene))
            {
                error = $"Invalid entry.assetPath '{manifest.Entry.AssetPath}'.";
                return false;
            }

            for (int i = 0; i < manifest.Bundles.Length; i++)
            {
                var bundle = manifest.Bundles[i];
                var seenDeps = new Dictionary<string, byte>(bundle.Dependencies.Length, StringComparer.Ordinal);
                for (int d = 0; d < bundle.Dependencies.Length; d++)
                {
                    string dep = bundle.Dependencies[d];
                    if (string.IsNullOrEmpty(dep) || !byName.ContainsKey(dep))
                    {
                        error = $"Bundle '{bundle.Name}' has dangling dependency '{dep}'.";
                        return false;
                    }
                    if (string.Equals(dep, bundle.Name, StringComparison.Ordinal))
                    {
                        error = $"Bundle '{bundle.Name}' cannot depend on itself.";
                        return false;
                    }
                    if (seenDeps.ContainsKey(dep))
                    {
                        error = $"Bundle '{bundle.Name}' lists duplicate dependency '{dep}'.";
                        return false;
                    }
                    seenDeps[dep] = 1;
                }
            }

            return TryBuildLoadOrder(manifest, out _, out error);
        }

        internal static bool TryBuildLoadOrder(WorldManifest manifest, out List<BundleDescriptor> order, out string error)
        {
            order = null;
            error = null;
            if (manifest == null || manifest.Bundles == null || manifest.Entry == null)
            {
                error = "Manifest entry or bundles missing.";
                return false;
            }

            int n = manifest.Bundles.Length;
            var byName = new Dictionary<string, int>(n, StringComparer.Ordinal);
            for (int i = 0; i < n; i++) byName[manifest.Bundles[i].Name] = i;

            if (string.IsNullOrEmpty(manifest.Entry.Bundle) || !byName.TryGetValue(manifest.Entry.Bundle, out int entryIndex))
            {
                error = $"entry.bundle '{manifest.Entry.Bundle}' does not match any declared bundle.";
                return false;
            }

            var state = new byte[n]; // 0 = unvisited, 1 = visiting, 2 = done
            var result = new List<BundleDescriptor>(n);
            if (!VisitBundle(entryIndex, manifest.Bundles, byName, state, result, out error))
                return false;

            if (result.Count != n)
            {
                for (int i = 0; i < n; i++)
                {
                    if (state[i] == 0)
                    {
                        error = $"Bundle '{manifest.Bundles[i].Name}' is not reachable from entry bundle '{manifest.Entry.Bundle}'.";
                        return false;
                    }
                }
            }

            order = result;
            return true;
        }

        private static bool VisitBundle(int index, BundleDescriptor[] bundles, Dictionary<string, int> byName,
            byte[] state, List<BundleDescriptor> result, out string error)
        {
            error = null;
            state[index] = 1;
            var bundle = bundles[index];
            for (int i = 0; i < bundle.Dependencies.Length; i++)
            {
                string depName = bundle.Dependencies[i];
                if (!byName.TryGetValue(depName, out int depIndex))
                {
                    error = $"Bundle '{bundle.Name}' has dangling dependency '{depName}'.";
                    return false;
                }
                if (state[depIndex] == 1)
                {
                    error = $"Dependency cycle detected involving bundle '{depName}'.";
                    return false;
                }
                if (state[depIndex] == 0 && !VisitBundle(depIndex, bundles, byName, state, result, out error))
                    return false;
            }
            state[index] = 2;
            result.Add(bundle);
            return true;
        }

        private static bool IsValidIdentifier(string value, bool allowUpper)
        {
            if (string.IsNullOrEmpty(value) || value.Length > MaxIdLength) return false;
            if (value == "." || value == ".." || value.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-' ||
                    (allowUpper && c >= 'A' && c <= 'Z');
                if (!ok) return false;
            }
            return true;
        }

        private static bool IsValidVersion(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > MaxIdLength) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_' || c == '+';
                if (!ok) return false;
            }
            return true;
        }

        private static bool IsValidUnityVersion(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > MaxIdLength) return false;
            if (!value.StartsWith(RequiredUnityPrefix, StringComparison.Ordinal)) return false;

            int index = RequiredUnityPrefix.Length;
            if (!ConsumeDigits(value, ref index)) return false;
            if (index >= value.Length || value[index] != 'f') return false;
            index++;
            if (!ConsumeDigits(value, ref index)) return false;
            if (index == value.Length) return true;
            if (value[index] != 'c') return false;
            index++;
            return ConsumeDigits(value, ref index) && index == value.Length;
        }

        private static bool ConsumeDigits(string value, ref int index)
        {
            int start = index;
            while (index < value.Length && value[index] >= '0' && value[index] <= '9') index++;
            return index > start;
        }

        private static bool IsValidAssetPath(string value, bool isScene)
        {
            if (string.IsNullOrEmpty(value) || value.Length > MaxAssetPathLength || value.Trim() != value)
                return false;
            if (!value.StartsWith("Assets/", StringComparison.Ordinal)) return false;
            string ext = isScene ? ".unity" : ".prefab";
            if (!value.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return false;

            int pos = "Assets/".Length;
            if (pos >= value.Length) return false;
            int lastStart = pos;
            while (pos < value.Length)
            {
                int slash = value.IndexOf('/', pos);
                int end = slash < 0 ? value.Length : slash;
                int len = end - pos;
                if (len <= 0) return false;

                bool allDots = true;
                for (int i = pos; i < end; i++)
                {
                    char c = value[i];
                    if (c != '.') allDots = false;
                    if (char.IsControl(c) || c == '\\' || c == ':' || c == '*' ||
                        c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                        return false;
                }
                if (allDots && (len == 1 || len == 2)) return false;
                if (char.IsWhiteSpace(value[pos]) || char.IsWhiteSpace(value[end - 1]) || value[end - 1] == '.')
                    return false;

                lastStart = pos;
                if (slash < 0) break;
                pos = slash + 1;
                if (pos == value.Length) return false;
            }
            return value.Length - lastStart > ext.Length;
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return -1;
        }
    }
}
