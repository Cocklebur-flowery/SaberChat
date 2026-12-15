using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using NUnit.Framework;

namespace SaberChat.Tests
{
    internal sealed class LoopbackServer : IDisposable
    {
        private static readonly SemaphoreSlim SerialGate = new SemaphoreSlim(1, 1);
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly object sync = new object();
        private readonly List<string> stdoutLines = new List<string>();
        private readonly List<string> stderrLines = new List<string>();
        private readonly List<string> combinedLog = new List<string>();
        private readonly string repoRoot;
        private readonly string buildConfig;
        private readonly string targetFramework;

        private Process process;
        private int processId;
        private bool exited;
        private int? exitCode;
        private bool stdoutClosed;
        private bool stderrClosed;
        private int syncCounter;
        private bool disposed;

        internal IPEndPoint EndPoint { get; } = new IPEndPoint(IPAddress.Loopback, Protocol.Port);
        internal string TempDirectory { get; }
        internal string WorldsDirectory => Path.Combine(TempDirectory, "worlds");
        internal int StdoutCount { get { lock (sync) return stdoutLines.Count; } }
        internal int StderrCount { get { lock (sync) return stderrLines.Count; } }

        private LoopbackServer(string tempDirectory, string repoRoot, string buildConfig, string targetFramework)
        {
            TempDirectory = tempDirectory;
            this.repoRoot = repoRoot;
            this.buildConfig = buildConfig;
            this.targetFramework = targetFramework;
        }

        internal static LoopbackServer Create()
        {
            if (!SerialGate.Wait(TimeSpan.FromSeconds(15)))
                throw new TimeoutException("Timed out waiting for exclusive loopback server slot.");

            string tempRoot = null;
            try
            {
                LocateBuildLayout(out string repoRoot, out string config, out string tfm);
                string serverOutDir = Path.Combine(repoRoot, "Server", "bin", config, tfm);
                string[] requiredFiles =
                {
                    "SaberChat.Server.dll",
                    "SaberChat.API.dll",
                    "SaberChat.Server.deps.json",
                    "SaberChat.Server.runtimeconfig.json"
                };

                foreach (string file in requiredFiles)
                {
                    string src = Path.Combine(serverOutDir, file);
                    if (!File.Exists(src))
                        throw new FileNotFoundException($"Compiled server output was not found at '{src}'.", src);
                }

                tempRoot = Directory.CreateTempSubdirectory("SaberChat.R0c.").FullName;
                foreach (string file in requiredFiles)
                    File.Copy(Path.Combine(serverOutDir, file), Path.Combine(tempRoot, file));

                return new LoopbackServer(tempRoot, repoRoot, config, tfm);
            }
            catch (Exception failure)
            {
                try
                {
                    if (tempRoot != null) DeleteOwnedDirectory(tempRoot);
                }
                catch (Exception cleanupFailure)
                {
                    SerialGate.Release();
                    throw new AggregateException("Failed to stage LoopbackServer and failed to clean temp directory.",
                        failure, cleanupFailure);
                }
                SerialGate.Release();
                throw;
            }
        }

        internal void StageExamplePlugin(string pluginName)
        {
            EnsureNotStarted();
            string srcDir = Path.Combine(repoRoot, "Examples", pluginName, "bin", buildConfig, targetFramework);
            string dllSrc = Path.Combine(srcDir, pluginName + ".dll");
            if (!File.Exists(dllSrc))
                throw new FileNotFoundException($"Compiled example plugin was not found at '{dllSrc}'.", dllSrc);

            string dstDir = Path.Combine(TempDirectory, "plugins", pluginName);
            Directory.CreateDirectory(dstDir);
            File.Copy(dllSrc, Path.Combine(dstDir, pluginName + ".dll"));

            string depsSrc = Path.Combine(srcDir, pluginName + ".deps.json");
            if (File.Exists(depsSrc))
                File.Copy(depsSrc, Path.Combine(dstDir, pluginName + ".deps.json"));
        }

        internal void StageProbePlugin(string folderName, string corruptDepsJson = null)
        {
            EnsureNotStarted();
            string srcDir = Path.Combine(repoRoot, "Tests", "ProbePlugin", "bin", buildConfig, targetFramework);
            string dllSrc = Path.Combine(srcDir, "ProbePlugin.dll");
            if (!File.Exists(dllSrc))
                throw new FileNotFoundException($"Compiled ProbePlugin was not found at '{dllSrc}'.", dllSrc);

            string dstDir = Path.Combine(TempDirectory, "plugins", folderName);
            Directory.CreateDirectory(dstDir);
            File.Copy(dllSrc, Path.Combine(dstDir, folderName + ".dll"));

            if (corruptDepsJson != null)
                File.WriteAllText(Path.Combine(dstDir, folderName + ".deps.json"), corruptDepsJson, Utf8NoBom);
        }

        internal void CreateEmptyWorldsDirectory()
        {
            EnsureNotStarted();
            Directory.CreateDirectory(WorldsDirectory);
        }

        internal void Start(int readyTimeoutMs = 10_000, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            LaunchProcess();

            string udpBanner = $"SaberChat UDP {EndPoint}";
            bool ready = false;
            try
            {
                bool finished = WaitUntil(() =>
                {
                    for (int i = 0; i < stdoutLines.Count; i++)
                    {
                        if (stdoutLines[i].StartsWith(udpBanner, StringComparison.Ordinal))
                        {
                            ready = true;
                            return true;
                        }
                    }
                    return exited;
                }, readyTimeoutMs, ct);

                if (ready) return;
                if (!finished)
                {
                    ForceKillAndFinalize("startup timeout");
                    Assert.Fail($"Timed out waiting {readyTimeoutMs} ms for server ready banner '{udpBanner}'.\n{FormatDiagnostics()}");
                }

                int code = FinalizeExitedProcess();
                string diagnostics = FormatDiagnostics();
                if (StderrContains("Cannot bind"))
                    Assert.Fail($"Port conflict on {EndPoint}: isolated server exited with code {code} before binding; no packets were sent.\n{diagnostics}");
                Assert.Fail($"Server exited prematurely with code {code} before ready banner '{udpBanner}'.\n{diagnostics}");
            }
            finally
            {
                if (!ready) ForceKillAndFinalize("startup aborted");
            }
        }

        internal int StartAndWaitForExit(int timeoutMs = 10_000, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            LaunchProcess();
            bool exitedNormally = false;
            try
            {
                if (!WaitUntil(() => exited, timeoutMs, ct))
                {
                    ForceKillAndFinalize("exit wait timeout");
                    Assert.Fail($"Timed out waiting {timeoutMs} ms for server to exit.\n{FormatDiagnostics()}");
                }
                exitedNormally = true;
                return FinalizeExitedProcess();
            }
            finally
            {
                if (!exitedNormally) ForceKillAndFinalize("exit wait aborted");
            }
        }

        internal List<string> RunCommand(string command, int timeoutMs = 5_000, CancellationToken ct = default)
        {
            int startIndex = WriteCommandWithSentinel(command, out string sentinelPrefix);
            int sentinelIndex = WaitForLineIndex(stdoutLines, startIndex,
                line => line.StartsWith(sentinelPrefix, StringComparison.Ordinal),
                timeoutMs, $"command barrier for '{command}'", ct);

            var captured = new List<string>(sentinelIndex - startIndex);
            lock (sync)
            {
                for (int i = startIndex; i < sentinelIndex; i++)
                    captured.Add(stdoutLines[i]);
            }
            return captured;
        }

        internal void SyncConsole(int timeoutMs = 5_000, CancellationToken ct = default)
        {
            int startIndex = WriteCommandWithSentinel(null, out string sentinelPrefix);
            WaitForLineIndex(stdoutLines, startIndex,
                line => line.StartsWith(sentinelPrefix, StringComparison.Ordinal),
                timeoutMs, "console sync barrier", ct);
        }

        internal string WaitForStdout(int fromIndex, Func<string, bool> predicate,
            int timeoutMs = 5_000, string description = null, CancellationToken ct = default)
        {
            int index = WaitForLineIndex(stdoutLines, fromIndex, predicate, timeoutMs,
                description ?? "expected stdout line", ct);
            lock (sync) return stdoutLines[index];
        }

        internal string WaitForStderr(int fromIndex, Func<string, bool> predicate,
            int timeoutMs = 5_000, string description = null, CancellationToken ct = default)
        {
            int index = WaitForLineIndex(stderrLines, fromIndex, predicate, timeoutMs,
                description ?? "expected stderr line", ct);
            lock (sync) return stderrLines[index];
        }

        internal bool StdoutContains(string substring)
        {
            lock (sync)
            {
                for (int i = 0; i < stdoutLines.Count; i++)
                    if (stdoutLines[i].Contains(substring, StringComparison.Ordinal)) return true;
                return false;
            }
        }

        internal List<string> StdoutSince(int fromIndex) => CopySince(stdoutLines, fromIndex);
        internal List<string> StderrSince(int fromIndex) => CopySince(stderrLines, fromIndex);

        internal int Stop(int timeoutMs = 5_000)
        {
            if (process == null)
                throw new InvalidOperationException("Server process has not been started.");
            return StopProcess(gracefulTimeoutMs: timeoutMs, failOnTimeout: true);
        }

        internal string FormatDiagnostics()
        {
            var sb = new StringBuilder();
            lock (sync)
            {
                string codeText = exitCode.HasValue ? exitCode.Value.ToString() : "n/a";
                sb.AppendLine($"Server pid={processId} tempDir={TempDirectory} exited={exited} exitCode={codeText}");
                if (combinedLog.Count == 0)
                    sb.AppendLine("  (no stdout/stderr output)");
                else
                    for (int i = 0; i < combinedLog.Count; i++)
                        sb.Append("  ").AppendLine(combinedLog[i]);
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            List<Exception> errors = null;
            try
            {
                if (process != null)
                {
                    try
                    {
                        StopProcess(gracefulTimeoutMs: 1_500, failOnTimeout: false);
                    }
                    catch (Exception e)
                    {
                        (errors ??= new List<Exception>()).Add(e);
                    }

                    try
                    {
                        process.Dispose();
                    }
                    catch (Exception e)
                    {
                        (errors ??= new List<Exception>()).Add(e);
                    }
                    finally
                    {
                        process = null;
                    }
                }

                try
                {
                    DeleteOwnedDirectory(TempDirectory);
                }
                catch (Exception e)
                {
                    (errors ??= new List<Exception>()).Add(e);
                }
            }
            finally
            {
                SerialGate.Release();
            }

            if (errors == null) return;
            if (errors.Count == 1)
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            throw new AggregateException("Multiple errors occurred while disposing LoopbackServer.", errors);
        }

        private void EnsureNotStarted()
        {
            if (process != null)
                throw new InvalidOperationException("Cannot stage plugins or worlds after server start.");
        }

        private void LaunchProcess()
        {
            EnsureNotStarted();
            string serverDll = Path.Combine(TempDirectory, "SaberChat.Server.dll");
            var startInfo = new ProcessStartInfo
            {
                FileName = ResolveDotnetHostPath(),
                WorkingDirectory = TempDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = Utf8NoBom,
                StandardOutputEncoding = Utf8NoBom,
                StandardErrorEncoding = Utf8NoBom
            };
            startInfo.ArgumentList.Add(serverDll);
            startInfo.ArgumentList.Add(EndPoint.Address.ToString());

            var proc = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => OnStreamData(stdoutLines, "[out] ", e.Data, isStdout: true);
            proc.ErrorDataReceived += (_, e) => OnStreamData(stderrLines, "[err] ", e.Data, isStdout: false);
            proc.Exited += (_, _) =>
            {
                int? code = null;
                try { code = proc.ExitCode; }
                catch (InvalidOperationException) { }
                lock (sync)
                {
                    if (code.HasValue) exitCode = code;
                    exited = true;
                    Monitor.PulseAll(sync);
                }
            };

            if (!proc.Start())
            {
                proc.Dispose();
                throw new InvalidOperationException($"Failed to start '{startInfo.FileName} {serverDll}'.");
            }

            process = proc;
            processId = proc.Id;
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }

        private void OnStreamData(List<string> target, string prefix, string data, bool isStdout)
        {
            lock (sync)
            {
                if (data == null)
                {
                    if (isStdout) stdoutClosed = true;
                    else stderrClosed = true;
                }
                else
                {
                    target.Add(data);
                    combinedLog.Add(prefix + data);
                }
                Monitor.PulseAll(sync);
            }
        }

        private int StopProcess(int gracefulTimeoutMs, bool failOnTimeout)
        {
            var proc = process;
            if (proc == null) return 0;

            bool alreadyExited;
            lock (sync) alreadyExited = exited;
            if (!alreadyExited)
            {
                try
                {
                    proc.StandardInput.WriteLine("stop");
                    proc.StandardInput.Flush();
                }
                catch (IOException) { }
                catch (ObjectDisposedException) { }

                if (!WaitUntil(() => exited, gracefulTimeoutMs, CancellationToken.None))
                {
                    int killedCode = ForceKillAndFinalize(failOnTimeout ? "stop timeout" : "dispose fallback");
                    if (failOnTimeout)
                        Assert.Fail($"Server did not stop cleanly within {gracefulTimeoutMs} ms.\n{FormatDiagnostics()}");
                    return killedCode;
                }
            }

            return FinalizeExitedProcess();
        }

        private int ForceKillAndFinalize(string reason)
        {
            var proc = process;
            if (proc == null) return 0;

            if (!proc.HasExited)
            {
                try
                {
                    proc.Kill(); // Kill ONLY our own launched child process, never the process tree.
                }
                catch (InvalidOperationException) when (proc.HasExited) { }
                catch (Win32Exception) when (proc.HasExited) { }

                if (!proc.WaitForExit(3_000))
                    throw new TimeoutException(
                        $"Child server process pid={processId} did not exit within 3000 ms after Kill ({reason}).");
            }

            return FinalizeExitedProcess();
        }

        private int FinalizeExitedProcess()
        {
            var proc = process;
            if (proc == null) return 0;

            if (!proc.WaitForExit(2_000))
                throw new TimeoutException($"Child server process pid={processId} did not complete exit within 2000 ms.");

            int code = proc.ExitCode;
            lock (sync)
            {
                exitCode = code;
                exited = true;
                Monitor.PulseAll(sync);
            }

            if (!WaitUntil(() => stdoutClosed && stderrClosed, 2_000, CancellationToken.None))
                throw new TimeoutException(
                    $"Child server pid={processId} output pipes did not reach EOF within 2000 ms.\n{FormatDiagnostics()}");

            return code;
        }

        private int WriteCommandWithSentinel(string command, out string sentinelPrefix)
        {
            var proc = process ?? throw new InvalidOperationException("Server process has not been started.");
            int token = Interlocked.Increment(ref syncCounter);
            string sentinel = $"__r0c_sync_{token}";
            sentinelPrefix = $"Unknown command '{sentinel}'.";

            int startIndex = StdoutCount;
            if (command != null) proc.StandardInput.WriteLine(command);
            proc.StandardInput.WriteLine(sentinel);
            proc.StandardInput.Flush();
            return startIndex;
        }

        private int WaitForLineIndex(List<string> lines, int fromIndex, Func<string, bool> predicate,
            int timeoutMs, string description, CancellationToken ct)
        {
            int scan = fromIndex;
            int found = -1;
            bool done = WaitUntil(() =>
            {
                while (scan < lines.Count)
                {
                    if (predicate(lines[scan]))
                    {
                        found = scan;
                        return true;
                    }
                    scan++;
                }
                return exited && stdoutClosed && stderrClosed;
            }, timeoutMs, ct);

            if (found >= 0) return found;
            if (done)
                Assert.Fail($"Server exited before {description}.\n{FormatDiagnostics()}");
            Assert.Fail($"Timed out waiting {timeoutMs} ms for {description}.\n{FormatDiagnostics()}");
            return -1;
        }

        private bool WaitUntil(Func<bool> condition, int timeoutMs, CancellationToken ct)
        {
            var deadline = Stopwatch.StartNew();
            using var reg = ct.Register(PulseWaiters);
            lock (sync)
            {
                while (!condition())
                {
                    ct.ThrowIfCancellationRequested();
                    int remaining = timeoutMs - (int)deadline.ElapsedMilliseconds;
                    if (remaining <= 0) return false;
                    Monitor.Wait(sync, remaining);
                }
                return true;
            }
        }

        private List<string> CopySince(List<string> source, int fromIndex)
        {
            lock (sync)
            {
                var list = new List<string>(Math.Max(0, source.Count - fromIndex));
                for (int i = fromIndex; i < source.Count; i++)
                    list.Add(source[i]);
                return list;
            }
        }

        private bool StderrContains(string substring)
        {
            lock (sync)
            {
                for (int i = 0; i < stderrLines.Count; i++)
                    if (stderrLines[i].Contains(substring, StringComparison.Ordinal)) return true;
                return false;
            }
        }

        private void PulseWaiters()
        {
            lock (sync) Monitor.PulseAll(sync);
        }

        private static void DeleteOwnedDirectory(string directory)
        {
            var sw = Stopwatch.StartNew();
            var spin = new SpinWait();
            while (Directory.Exists(directory))
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                    return;
                }
                catch (Exception e) when (sw.ElapsedMilliseconds < 2_000 && (e is IOException || e is UnauthorizedAccessException))
                {
                    spin.SpinOnce();
                }
            }
        }

        private static void LocateBuildLayout(out string repoRoot, out string config, out string tfm)
        {
            string baseDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            var tfmDir = new DirectoryInfo(baseDir);
            var configDir = tfmDir.Parent;
            if (configDir == null || string.IsNullOrEmpty(configDir.Name) || string.IsNullOrEmpty(tfmDir.Name))
                throw new DirectoryNotFoundException(
                    $"Cannot determine test configuration and target framework from '{baseDir}'.");

            var dir = tfmDir;
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Server", "SaberChat.Server.csproj")))
                dir = dir.Parent;
            if (dir == null)
                throw new DirectoryNotFoundException(
                    $"Could not locate repository root containing Server/SaberChat.Server.csproj from '{baseDir}'.");

            repoRoot = dir.FullName;
            config = configDir.Name;
            tfm = tfmDir.Name;
        }

        private static string ResolveDotnetHostPath()
        {
            string envHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
            if (!string.IsNullOrWhiteSpace(envHost) && File.Exists(envHost))
                return envHost;

            string processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath) && File.Exists(processPath))
            {
                string fileName = Path.GetFileNameWithoutExtension(processPath);
                if (string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase))
                    return processPath;
            }

            string exe = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
            string dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            if (!string.IsNullOrWhiteSpace(dotnetRoot))
            {
                string candidate = Path.Combine(dotnetRoot, exe);
                if (File.Exists(candidate)) return candidate;
            }

            string runtimeDir = Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory());
            var dir = new DirectoryInfo(runtimeDir);
            for (int i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, exe);
                if (File.Exists(candidate)) return candidate;
            }

            return exe;
        }
    }
}
