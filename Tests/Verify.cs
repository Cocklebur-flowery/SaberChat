#:property PublishAot=false
#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml.Linq;

const string project = "Tests/SaberChat.Tests.csproj";
using var cancelCts = new CancellationTokenSource();
ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cancelCts.Cancel(); };
Console.CancelKeyPress += onCancel;
PosixSignalRegistration? sigTerm = OperatingSystem.IsWindows() ? null
    : PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; cancelCts.Cancel(); });

string? dotnet = null, tempDir = null;
string[]? summaryLines = null;
int exitCode = 1;

try
{
    if (!File.Exists(project))
        throw new FileNotFoundException($"'{project}' not found. Run from the repository root.");

    string dotnetExe = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
    dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h && File.Exists(h) ? h
        : new DirectoryInfo(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory())).Parent?.Parent?.Parent is { } sdkRoot
            ? Path.Combine(sdkRoot.FullName, dotnetExe) : null;
    if (dotnet is null || !File.Exists(dotnet))
        throw new FileNotFoundException($"Cannot locate {dotnetExe}.");

    TimeSpan buildTime = RunStep("build", ["build", project, "-c", "Release", "--disable-build-servers"], 300, null);
    tempDir = Path.TrimEndingDirectorySeparator(Directory.CreateTempSubdirectory("sc-").FullName);
    TimeSpan testTime = RunStep("test",
        ["test", project, "-c", "Release", "--no-build", "--disable-build-servers", "--results-directory", tempDir, "--", $"NUnit.TestOutputXml={tempDir}"],
        120, tempDir);

    string xmlPath = Path.Combine(tempDir, "SaberChat.Tests.xml");
    if (!File.Exists(xmlPath))
        throw new FileNotFoundException("Expected NUnit XML 'SaberChat.Tests.xml' was not created.");

    XElement root = XDocument.Load(xmlPath).Root ?? throw new InvalidDataException("NUnit XML has no root element.");
    if (root.Name != "test-run" || (string?)root.Attribute("result") != "Passed")
        throw new InvalidDataException($"Invalid test-run: root='{root.Name.LocalName}', result='{(string?)root.Attribute("result") ?? "<missing>"}'.");

    int total = (int?)root.Attribute("total") ?? throw new InvalidDataException("Missing test-run total.");
    int passed = (int?)root.Attribute("passed") ?? throw new InvalidDataException("Missing test-run passed.");
    int failed = (int?)root.Attribute("failed") ?? 0, skipped = (int?)root.Attribute("skipped") ?? 0, inconclusive = (int?)root.Attribute("inconclusive") ?? 0;
    if (failed != 0 || skipped != 0 || inconclusive != 0)
        throw new InvalidDataException($"Non-passing counts: failed={failed}, skipped={skipped}, inconclusive={inconclusive}.");
    if (root.Descendants("test-suite").FirstOrDefault(s => (string?)s.Attribute("result") != "Passed") is { } badSuite)
        throw new InvalidDataException($"Suite '{(string?)badSuite.Attribute("fullname") ?? (string?)badSuite.Attribute("name")}' result was '{(string?)badSuite.Attribute("result") ?? "<missing>"}'.");

    var cases = root.Descendants("test-case").ToList();
    if (cases.FirstOrDefault(c => (string?)c.Attribute("result") != "Passed") is { } badCase)
        throw new InvalidDataException($"Test '{(string?)badCase.Attribute("fullname") ?? (string?)badCase.Attribute("name")}' result was '{(string?)badCase.Attribute("result") ?? "<missing>"}'.");
    if (total <= 0 || passed != total || cases.Count != total)
        throw new InvalidDataException($"Invalid test counts: total={total}, passed={passed}, cases={cases.Count}.");

    var groupCounts = cases
        .SelectMany(c => c.AncestorsAndSelf().Elements("properties").Elements("property")
            .Where(p => (string?)p.Attribute("name") == "Category")
            .Select(p => ((string?)p.Attribute("value"))?.Trim())
            .Where(v => !string.IsNullOrEmpty(v))
            .Distinct(StringComparer.Ordinal))
        .GroupBy(v => v!, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

    string[] required = ["R0b-A", "R0b-B", "R0b-C", "R0c-D", "R0c-E", "R0c-F"];
    string[] missing = required.Where(g => !groupCounts.ContainsKey(g)).ToArray();
    if (missing.Length > 0)
        throw new InvalidDataException($"Missing required categories: {string.Join(", ", missing)}.");

    string[] samples = cases.SelectMany(c => c.Elements("output"))
        .SelectMany(o => o.Value.Split('\n')).Select(l => l.TrimEnd('\r'))
        .Where(l => l.StartsWith("R0_SAMPLE", StringComparison.Ordinal)).ToArray();
    if (samples.Length != 1)
        throw new InvalidDataException($"Expected 1 R0_SAMPLE line in test-case output, found {samples.Length}.");

    var requiredSet = new HashSet<string>(required, StringComparer.Ordinal);
    string groupsText = string.Join(", ", required.Select(g => $"{g}={groupCounts[g]}")
        .Concat(groupCounts.Where(kv => !requiredSet.Contains(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}")));

    summaryLines =
    [
        string.Create(CultureInfo.InvariantCulture, $"Verify PASSED: total={cases.Count}, build={buildTime.TotalSeconds:F2}s, test={testTime.TotalSeconds:F2}s"),
        $"Groups: {groupsText}",
        samples[0]
    ];
    exitCode = 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Verify FAILED: {ex.Message}");
    exitCode = cancelCts.IsCancellationRequested ? 130 : 1;
}
finally
{
    sigTerm?.Dispose();
    Console.CancelKeyPress -= onCancel;
    if (tempDir is not null)
    {
        try { DeleteDirectoryBounded(tempDir); }
        catch (Exception ex) { Console.Error.WriteLine($"Verify FAILED: cleanup failed: {ex.Message}"); exitCode = 1; }
    }
}

if (exitCode == 0 && summaryLines is not null)
    foreach (string line in summaryLines) Console.WriteLine(line);
return exitCode;

TimeSpan RunStep(string name, string[] args, int timeoutSec, string? testTempDir)
{
    cancelCts.Token.ThrowIfCancellationRequested();
    var psi = new ProcessStartInfo { FileName = dotnet!, UseShellExecute = false };
    foreach (string arg in args) psi.ArgumentList.Add(arg);
    if (testTempDir is not null)
        psi.Environment["TMPDIR"] = psi.Environment["TEMP"] = psi.Environment["TMP"] = testTempDir;

    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start dotnet {name}.");
    using var stepCts = CancellationTokenSource.CreateLinkedTokenSource(cancelCts.Token);
    stepCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
    var sw = Stopwatch.StartNew();
    try
    {
        proc.WaitForExitAsync(stepCts.Token).GetAwaiter().GetResult();
    }
    catch (OperationCanceledException)
    {
        Exception? killError = null;
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (proc.HasExited) { }
        catch (Exception ex) { killError = ex; }

        bool exited = proc.WaitForExit(5000);
        sw.Stop();
        string why = cancelCts.IsCancellationRequested
            ? string.Create(CultureInfo.InvariantCulture, $"dotnet {name} cancelled after {sw.Elapsed.TotalSeconds:F2}s")
            : string.Create(CultureInfo.InvariantCulture, $"dotnet {name} timed out after {sw.Elapsed.TotalSeconds:F2}s (limit {timeoutSec}s)");
        if (!exited) why += "; process tree did not exit within 5s after kill";
        if (killError is not null) why += $"; kill error: {killError.Message}";
        throw new OperationCanceledException(why, killError);
    }

    sw.Stop();
    if (proc.ExitCode != 0)
        throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"dotnet {name} exited with code {proc.ExitCode} after {sw.Elapsed.TotalSeconds:F2}s."));
    return sw.Elapsed;
}

static void DeleteDirectoryBounded(string path)
{
    for (int attempt = 0; ; attempt++)
    {
        if (!Directory.Exists(path)) return;
        try { Directory.Delete(path, recursive: true); return; }
        catch (DirectoryNotFoundException) { return; }
        catch (Exception ex) when (attempt < 19 && (ex is IOException || ex is UnauthorizedAccessException)) { Thread.Sleep(100); }
    }
}
