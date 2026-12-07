using System.Text.Json;
using SptDataDiff.Cli;

namespace SptDataDiff.Tests;

public sealed class LiveSptSmokeTests
{
    [Fact]
    public void Live_SptData_And_KeysInLoot_Snapshot_And_Diff_Parity_Pass_With_Zero_False_Alarms()
    {
        var repoRoot = GetRepoRoot();
        var sptDataDir = ResolveLiveSptDataDir(repoRoot);
        if (sptDataDir is null)
        {
            // Bring-your-own-data repo: skip cleanly on CI or machines without a local SPT install.
            return;
        }

        var tempSnapPath = Path.Combine(Path.GetTempPath(), $"spt_live_smoke_{Guid.NewGuid():N}.json.gz");
        string? tempSpt50SnapPath = null;
        try
        {
            // 1. Snapshot live read-only SPT_Data to $TEMP
            var (snapExit, snapOut, snapErr) = RunCli("snapshot", sptDataDir, tempSnapPath);
            Assert.True(snapExit == 0, $"Live snapshot failed (exit {snapExit}): {snapErr}");
            Assert.Contains("schemaVersion: 2", snapOut, StringComparison.Ordinal);
            Assert.True(File.Exists(tempSnapPath));
            Assert.True(new FileInfo(tempSnapPath).Length > 1024);

            // 2. snap -> live dir parity across all sections must have 0 false-positive diffs
            var (s2dExit, s2dOut, s2dErr) = RunCli("diff", tempSnapPath, sptDataDir, "--exit-code");
            Assert.True(s2dExit == 0, $"Live snap->dir parity failed (exit {s2dExit}):\n{s2dErr}\n{s2dOut}");
            Assert.Contains("No changes detected.", s2dOut, StringComparison.Ordinal);

            // 3. live dir -> snap reverse direction parity in JSON mode
            var (d2sExit, d2sJson, d2sErr) = RunCli("diff", sptDataDir, tempSnapPath, "--format", "json", "--exit-code");
            Assert.True(d2sExit == 0, $"Live dir->snap JSON parity failed (exit {d2sExit}):\n{d2sErr}\n{d2sJson}");
            using (var parityDoc = JsonDocument.Parse(d2sJson))
            {
                Assert.Equal(2, parityDoc.RootElement.GetProperty("schemaVersion").GetInt32());
            }

            // 4. Optional sibling mod impact check (e.g. ../keys-in-loot or SPT_MOD_SCAN_DIR)
            var modScanDir = ResolveOptionalModScanDir(repoRoot);
            if (modScanDir is not null)
            {
                var targetsSpt50 = ModTargetsSpt50(modScanDir);
                var modSptDataDir = targetsSpt50
                    ? ResolveLiveSpt50DataDir(repoRoot)
                    : sptDataDir;

                if (modSptDataDir is not null)
                {
                    string modSnapPath;
                    if (targetsSpt50)
                    {
                        tempSpt50SnapPath = Path.Combine(Path.GetTempPath(), $"spt50_live_smoke_{Guid.NewGuid():N}.json.gz");
                        var (snap50Exit, snap50Out, snap50Err) = RunCli("snapshot", modSptDataDir, tempSpt50SnapPath);
                        Assert.True(snap50Exit == 0, $"Live SPT 5.0 snapshot failed (exit {snap50Exit}): {snap50Err}");
                        Assert.Contains("schemaVersion: 2", snap50Out, StringComparison.Ordinal);
                        Assert.True(File.Exists(tempSpt50SnapPath));
                        Assert.True(new FileInfo(tempSpt50SnapPath).Length > 1024);
                        modSnapPath = tempSpt50SnapPath;
                    }
                    else
                    {
                        modSnapPath = tempSnapPath;
                    }

                    var (modExit, modJson, modErr) = RunCli(
                        "diff",
                        modSnapPath,
                        modSptDataDir,
                        "--scan-dir",
                        modScanDir,
                        "--parent",
                        "Key",
                        "--format",
                        "json",
                        "--exit-code");

                    Assert.True(modExit == 0, $"Live mod scan parity failed (exit {modExit}):\n{modErr}\n{modJson}");

                    using var modDoc = JsonDocument.Parse(modJson);
                    Assert.Equal(0, modDoc.RootElement.GetProperty("unresolvedParentFilters").GetArrayLength());
                    var impact = modDoc.RootElement.GetProperty("impact");
                    var distinctCount = impact.GetProperty("distinctReferencedIdCount").GetInt32();
                    var verifiedCount = impact.GetProperty("verifiedIdCount").GetInt32();
                    var alertCount = impact.GetProperty("alerts").GetArrayLength();

                    Assert.True(distinctCount > 0, "Expected live mod scan directory to contain referenced 24-hex MongoIds.");
                    Assert.Equal(distinctCount, verifiedCount);
                    Assert.Equal(0, alertCount);
                }
            }
        }
        finally
        {
            if (File.Exists(tempSnapPath))
            {
                File.Delete(tempSnapPath);
            }

            if (tempSpt50SnapPath is not null && File.Exists(tempSpt50SnapPath))
            {
                File.Delete(tempSpt50SnapPath);
            }
        }

        Assert.False(File.Exists(tempSnapPath), "Temporary smoke snapshot in $TEMP must be deleted after verification.");
        if (tempSpt50SnapPath is not null)
        {
            Assert.False(File.Exists(tempSpt50SnapPath), "Temporary SPT 5.0 smoke snapshot in $TEMP must be deleted after verification.");
        }
    }

    private static string GetRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SptDataDiff.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName
            ?? throw new DirectoryNotFoundException("Could not locate repository root containing SptDataDiff.slnx.");
    }

    private static string? ResolveLiveSptDataDir(string repoRoot)
    {
        var envPath = ReadEnvOrDotEnv(repoRoot, "SPT_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(envPath) && IsValidSptDataDir(envPath))
        {
            return Path.GetFullPath(envPath);
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady || drive.DriveType != DriveType.Fixed)
                    {
                        continue;
                    }

                    var candidate = Path.Combine(drive.RootDirectory.FullName, "SPT", "SPT_Runtime", "SPT_Data");
                    if (IsValidSptDataDir(candidate))
                    {
                        return candidate;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip locked or inaccessible drives cleanly.
                }
            }
        }

        return null;
    }

    private static string? ResolveOptionalModScanDir(string repoRoot)
    {
        var envMod = ReadEnvOrDotEnv(repoRoot, "SPT_MOD_SCAN_DIR");
        if (!string.IsNullOrWhiteSpace(envMod) && Directory.Exists(envMod))
        {
            return Path.GetFullPath(envMod);
        }

        var siblingKeysInLoot = Path.GetFullPath(Path.Combine(repoRoot, "..", "keys-in-loot"));
        return Directory.Exists(siblingKeysInLoot) ? siblingKeysInLoot : null;
    }

    private static bool ModTargetsSpt50(string modScanDir)
    {
        var propsPath = Path.Combine(modScanDir, "Directory.Build.props");
        if (!File.Exists(propsPath))
        {
            return false;
        }

        var propsText = File.ReadAllText(propsPath);
        return propsText.Contains("<SptPackageVersion>5.", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveLiveSpt50DataDir(string repoRoot)
    {
        var envPath = ReadEnvOrDotEnv(repoRoot, "SPT_50_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            var resolvedEnv = Path.IsPathRooted(envPath)
                ? Path.GetFullPath(envPath)
                : Path.GetFullPath(Path.Combine(repoRoot, envPath));
            if (IsValidSptDataDir(resolvedEnv))
            {
                return resolvedEnv;
            }
        }

        var relativeCandidate = Path.GetFullPath(
            Path.Combine(repoRoot, "..", "..", "oss", "server-csharp", "Libraries", "SPTushonka.Server.Assets", "SPT_Data"));
        return IsValidSptDataDir(relativeCandidate) ? relativeCandidate : null;
    }

    private static bool IsValidSptDataDir(string path) =>
        Directory.Exists(path) && Directory.Exists(Path.Combine(path, "database"));

    private static string? ReadEnvOrDotEnv(string repoRoot, string key)
    {
        var direct = Environment.GetEnvironmentVariable(key);
        if (!string.IsNullOrWhiteSpace(direct))
        {
            return direct.Trim();
        }

        var dotEnvPath = Path.Combine(repoRoot, ".env");
        if (!File.Exists(dotEnvPath))
        {
            return null;
        }

        foreach (var rawLine in File.ReadLines(dotEnvPath))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            var k = line[..eq].Trim();
            if (string.Equals(k, key, StringComparison.Ordinal))
            {
                return line[(eq + 1)..].Trim().Trim('"', '\'');
            }
        }

        return null;
    }

    private static (int ExitCode, string Stdout, string Stderr) RunCli(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = Program.Run(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }
}
