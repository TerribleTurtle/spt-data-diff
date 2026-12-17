using System.Text;
using System.Text.Json;
using SptDataDiff.Cli;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Impact;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
using SptDataDiff.Tests.Fixtures;

namespace SptDataDiff.Tests;

public sealed class CliIntegrationTests
{
    [Fact]
    public void Snapshot_And_Diff_DirToDir_SnapToDir_And_SnapToSnap_Achieve_ZeroDiff_Parity_And_Valid_JsonSchema()
    {
        using var beforeBuilder = new TestSptDataBuilder();
        using var afterJitterBuilder = new TestSptDataBuilder();
        var beforeDir = beforeBuilder.BuildDefaultDataset(shuffleOrderAndJitter: false);
        var afterDir = afterJitterBuilder.BuildDefaultDataset(shuffleOrderAndJitter: true);

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_parity_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var beforeSnap = Path.Combine(tempRoot, "before.json.gz");
            var afterSnap = Path.Combine(tempRoot, "after.json.gz");
            var jsonOutPath = Path.Combine(tempRoot, "report.json");

            // 1. snapshot beforeDir -> beforeSnap (exit 0)
            var (snapExit1, snapOut1, snapErr1) = RunCli("snapshot", beforeDir, beforeSnap);
            Assert.Equal(0, snapExit1);
            Assert.Empty(snapErr1);
            Assert.Contains("schemaVersion: 2", snapOut1, StringComparison.Ordinal);
            Assert.True(File.Exists(beforeSnap));

            // 2. snapshot afterDir --out afterSnap (exit 0)
            var (snapExit2, _, snapErr2) = RunCli("snapshot", afterDir, "--out", afterSnap);
            Assert.Equal(0, snapExit2);
            Assert.Empty(snapErr2);
            Assert.True(File.Exists(afterSnap));

            // 3. dir <-> dir with --exit-code -> 0
            var (d2dExit, d2dOut, d2dErr) = RunCli("diff", beforeDir, afterDir, "--exit-code");
            Assert.Equal(0, d2dExit);
            Assert.Empty(d2dErr);
            Assert.Contains("No changes detected", d2dOut, StringComparison.Ordinal);

            // 4. snap <-> live dir with --exit-code -> 0
            var (s2dExit, s2dOut, s2dErr) = RunCli("diff", beforeSnap, afterDir, "--exit-code");
            Assert.Equal(0, s2dExit);
            Assert.Empty(s2dErr);
            Assert.Equal(d2dOut, s2dOut);

            // 5. snap <-> snap with --format json --out report.json --exit-code -> 0 + concise stdout summary
            var (s2sExit, s2sOut, s2sErr) = RunCli(
                "diff",
                beforeSnap,
                afterSnap,
                "--format",
                "json",
                "--out",
                jsonOutPath,
                "--exit-code");
            Assert.Equal(0, s2sExit);
            Assert.Empty(s2sErr);
            Assert.Contains("Wrote JSON report (schemaVersion: 2)", s2sOut, StringComparison.Ordinal);
            Assert.Contains(jsonOutPath, s2sOut, StringComparison.Ordinal);
            Assert.Contains("Status: No changes detected.", s2sOut, StringComparison.Ordinal);
            Assert.Contains("Game Sections: 0/9 section(s) changed.", s2sOut, StringComparison.Ordinal);
            Assert.True(File.Exists(jsonOutPath));

            using var jsonDoc = JsonDocument.Parse(File.ReadAllText(jsonOutPath, Encoding.UTF8));
            Assert.Equal(2, jsonDoc.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.True(jsonDoc.RootElement.TryGetProperty("hideout", out _));
            Assert.True(jsonDoc.RootElement.TryGetProperty("globals", out _));
            Assert.True(jsonDoc.RootElement.TryGetProperty("bots", out _));

            // 5b. --section hideout,globals,bots filters strictly to the 3 new sections
            var (tier2Exit, tier2Md, tier2Err) = RunCli(
                "diff",
                beforeSnap,
                afterSnap,
                "--section",
                "hideout,globals,bots",
                "--exit-code");
            Assert.Equal(0, tier2Exit);
            Assert.Empty(tier2Err);
            Assert.DoesNotContain("| Items |", tier2Md, StringComparison.Ordinal);
            Assert.Contains("| Hideout | No changes |", tier2Md, StringComparison.Ordinal);
            Assert.Contains("| Globals | No changes |", tier2Md, StringComparison.Ordinal);
            Assert.Contains("| Bots | No changes |", tier2Md, StringComparison.Ordinal);

            // 6. Safety: writing inside an input SPT_Data directory or overwriting an input snapshot exits 2
            var (insideSptExit, _, insideSptErr) = RunCli("snapshot", beforeDir, Path.Combine(beforeDir, "nested.json.gz"));
            Assert.Equal(2, insideSptExit);
            Assert.Contains("must not write inside input SPT_Data directory", insideSptErr, StringComparison.Ordinal);

            var (overwriteSnapExit, _, overwriteSnapErr) = RunCli("diff", beforeSnap, afterSnap, "--out", beforeSnap);
            Assert.Equal(2, overwriteSnapExit);
            Assert.Contains("must not overwrite input path", overwriteSnapErr, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Diff_ExitCode_Boundaries_Distinguish_Zero_One_And_Two_Across_Changes_VerifiedIds_Alerts_And_Errors()
    {
        using var beforeBuilder = new TestSptDataBuilder();
        using var afterBuilder = new TestSptDataBuilder();
        var beforeDir = beforeBuilder.BuildDefaultDataset();
        var afterDir = afterBuilder.BuildDefaultDataset();

        // Mutate flea price on Dorm206KeyId in afterDir (+5000 RUB, +25%)
        var pricesPath = Path.Combine(afterDir, "database", "templates", "prices.json");
        var pricesJson = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(pricesPath, Encoding.UTF8))!;
        pricesJson[TestSptDataBuilder.Dorm206KeyId.Value] += 5000;
        File.WriteAllText(pricesPath, JsonSerializer.Serialize(pricesJson), new UTF8Encoding(false));

        var tempModRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_mod_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(tempModRoot, "src"));
        try
        {
            // Mod file referencing an UNCHANGED valid ID (WeaponItemId)
            var modCs = Path.Combine(tempModRoot, "src", "Mod.cs");
            File.WriteAllText(modCs, $"public const string Gun = \"{TestSptDataBuilder.WeaponItemId}\";\n", new UTF8Encoding(false));

            // Boundary A: diff WITH changes, WITHOUT --exit-code -> exit 0
            var (noFlagExit, noFlagOut, noFlagErr) = RunCli("diff", beforeDir, afterDir);
            Assert.Equal(0, noFlagExit);
            Assert.Empty(noFlagErr);
            Assert.Contains("Dorm room 206 key", noFlagOut, StringComparison.Ordinal);

            // Boundary B: diff WITH rendered changes, WITH --exit-code -> exit 1
            var (withFlagExit, _, withFlagErr) = RunCli("diff", beforeDir, afterDir, "--exit-code");
            Assert.Equal(1, withFlagExit);
            Assert.Empty(withFlagErr);

            // Boundary C: diff filtered to --section quests (where 0 changes exist) + --scan-dir with ONLY verified unchanged ID -> exit 0!
            var (cleanSliceExit, cleanSliceOut, cleanSliceErr) = RunCli(
                "diff",
                beforeDir,
                afterDir,
                "--section",
                "quests",
                "--scan-dir",
                tempModRoot,
                "--exit-code");
            Assert.Equal(0, cleanSliceExit);
            Assert.Empty(cleanSliceErr);
            Assert.Contains("Verified References", cleanSliceOut, StringComparison.Ordinal);

            // Boundary D: --min-price-rub threshold suppresses the +5000 RUB change -> exit 0!
            var (threshExit, _, threshErr) = RunCli(
                "diff",
                beforeDir,
                afterDir,
                "--min-price-rub=10000",
                "--exit-code");
            Assert.Equal(0, threshExit);
            Assert.Empty(threshErr);

            // Boundary E: Mod references Dorm206KeyId (mutated in economy), while --section quests hides economy diff -> unsliced Modified alert still triggers exit 1!
            File.WriteAllText(modCs, $"public const string Key = \"{TestSptDataBuilder.Dorm206KeyId}\";\n", new UTF8Encoding(false));
            var (modAlertExit, modAlertOut, modAlertErr) = RunCli(
                "diff",
                beforeDir,
                afterDir,
                "--section",
                "quests",
                "--scan-dir",
                tempModRoot,
                "--exit-code");
            Assert.Equal(1, modAlertExit);
            Assert.Empty(modAlertErr);
            Assert.Contains("[Modified]", modAlertOut, StringComparison.Ordinal);

            // Boundary F: Watch profile with BrokenId -> exit 1 with --exit-code, exit 0 without --exit-code
            var watchPath = Path.Combine(tempModRoot, "watch.jsonc");
            File.WriteAllText(
                watchPath,
                """
                {
                  // Watch profile test
                  "schemaVersion": 1,
                  "watchedIds": ["10000000000000000000dead"],
                }
                """,
                new UTF8Encoding(false));

            var (brokenExit1, _, _) = RunCli("diff", beforeDir, beforeDir, "--watch", watchPath, "--exit-code");
            Assert.Equal(1, brokenExit1);

            var (brokenExit0, _, _) = RunCli("diff", beforeDir, beforeDir, "--watch", watchPath);
            Assert.Equal(0, brokenExit0);

            // Boundary G: --out pointing at the --watch profile must exit 2 without overwriting it
            var originalWatchText = File.ReadAllText(watchPath, Encoding.UTF8);
            var (overwriteWatchExit, _, overwriteWatchErr) = RunCli(
                "diff", beforeDir, beforeDir, "--watch", watchPath, "--out", watchPath);
            Assert.Equal(2, overwriteWatchExit);
            Assert.Contains("must not overwrite input path", overwriteWatchErr, StringComparison.Ordinal);
            Assert.Equal(originalWatchText, File.ReadAllText(watchPath, Encoding.UTF8));
        }
        finally
        {
            if (Directory.Exists(tempModRoot))
            {
                Directory.Delete(tempModRoot, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("snapshot")]
    [InlineData("snapshot", "only-one-arg")]
    [InlineData("snapshot", "nonexistent_spt_dir_xyz", "out.json.gz")]
    [InlineData("diff")]
    [InlineData("diff", "only-before")]
    [InlineData("diff", "nonexistent_before_xyz", "nonexistent_after_xyz")]
    [InlineData("diff", "a", "b", "--format", "xml")]
    [InlineData("diff", "a", "b", "--section", "bogus")]
    [InlineData("diff", "a", "b", "--section", "items", "--section", ",")]
    [InlineData("diff", "a", "b", "--min-price-pct", "-5")]
    [InlineData("diff", "a", "b", "--min-price-rub", "not-a-number")]
    [InlineData("diff", "a", "b", "--min-loot-pct", "NaN")]
    [InlineData("diff", "a", "b", "--unknown-flag")]
    [InlineData("diff", "a", "b", "--out")]
    [InlineData("init", "nonexistent_mod_dir_xyz")]
    [InlineData("init", "   ")]
    [InlineData("init", "dir_a", "extra_arg")]
    [InlineData("init", "--unknown-flag")]
    [InlineData("init", "--out")]
    [InlineData("init", "--out", "   ")]
    [InlineData("init", "--out", "a.jsonc", "-o", "b.jsonc")]
    [InlineData("init", "--force=notabool")]
    [InlineData("init", "--detect=notabool")]
    [InlineData("init", "--from", "some_spt_source")]
    [InlineData("init", "--detect=false", "--from", "some_spt_source")]
    [InlineData("init", "--detect", "--from")]
    [InlineData("init", "--detect", "--from", "   ")]
    [InlineData("init", "--detect", "--from", "a", "--from", "b")]
    [InlineData("init", ".", "--detect", "--from", "nonexistent_spt_source_xyz")]
    [InlineData("diff", "a", "b", "--impact-only")]
    [InlineData("diff", "a", "b", "-s", "impact")]
    [InlineData("diff", "a", "b", "-s", "impact,items")]
    [InlineData("diff", "a", "b", "--exit-on-alerts")]
    [InlineData("diff", "a", "b", "--scan-dir", ".", "--impact-only", "-s", "items")]
    [InlineData("diff", "a", "b", "--scan-dir", ".", "--impact-only", "-s", "impact,items")]
    [InlineData("diff", "a", "b", "--scan-dir", ".", "--impact-only=false", "-s", "impact")]
    [InlineData("diff", "a", "b", "--scan-dir", ".", "--exit-code", "--exit-on-alerts")]
    [InlineData("diff", "a", "b", "--format", "sarif")]
    [InlineData("diff", "a", "b", "-f", "github")]
    [InlineData("diff", "a", "b", "--sarif", "out.sarif")]
    [InlineData("diff", "a", "b", "--fail-on", "action")]
    [InlineData("diff", "a", "b", "--scan-dir", ".", "--fail-on", "bogus")]
    [InlineData("diff", "a", "b", "--scan-dir", ".", "--fail-on")]
    [InlineData("diff", "a", "b", "--scan-dir", ".", "--fail-on", "action", "--fail-on", "review")]
    [InlineData("diff", "a", "b", "--scan-dir", ".", "--exit-code", "--fail-on", "action")]
    [InlineData("diff", "a", "b", "--scan-dir", ".", "--exit-on-alerts=false", "--fail-on", "action")]
    [InlineData("diff", "a", "b", "--scan-dir", ".", "--sarif")]
    [InlineData("diff", "a", "b", "--scan-dir", ".", "--sarif", "   ")]
    [InlineData("diff", "a", "b", "--scan-dir", ".", "--sarif", "a.sarif", "--sarif", "b.sarif")]
    [InlineData("check", "a", "b", "--fail-on", "bogus")]
    [InlineData("check", "a", "b", "--fail-on")]
    [InlineData("check", "a", "b", "--fail-on", "action", "--fail-on", "any")]
    [InlineData("check", "a", "b", "--exit-code=false", "--fail-on", "action")]
    [InlineData("check", "a", "b", "--exit-on-alerts=false", "--fail-on", "review")]
    [InlineData("check", "a", "b", "--sarif")]
    [InlineData("check", "a", "b", "--sarif", "   ")]
    [InlineData("check", "a", "b", "--sarif", "a.sarif", "--sarif", "b.sarif")]
    [InlineData("check")]
    [InlineData("check", "only-before")]
    [InlineData("check", "a", "b", "   ")]
    [InlineData("check", "a", "b", "c", "extra")]
    [InlineData("check", "a", "b", "mod_dir", "--watch", "mod.watch.jsonc")]
    [InlineData("check", "a", "b", "--scan-dir", ".")]
    [InlineData("check", "a", "b", "--impact-only", "-s", "items")]
    [InlineData("check", "a", "b", "--impact-only=false", "-s", "impact")]
    [InlineData("check", "a", "b", "--exit-code=true", "--exit-on-alerts=false")]
    [InlineData("check", "a", "b", "nonexistent_mod_dir_xyz")]
    [InlineData("help", "bogus")]
    [InlineData("--help", "check", "extra")]
    [InlineData("--version", "extra")]
    public void Invalid_Cli_Arguments_Or_Missing_Paths_Exit_Two_With_Stderr_Message(params string[] args)
    {
        var (exitCode, stdout, stderr) = RunCli(args);

        Assert.Equal(2, exitCode);
        Assert.Empty(stdout);
        Assert.NotEmpty(stderr);
    }

    [Fact]
    public void Diff_With_Legacy_SchemaVersion1_Or_Partial_SchemaVersion2_Snapshot_Exits_Two_With_Actionable_Stderr()
    {
        using var builder = new TestSptDataBuilder();
        var liveDir = builder.BuildDefaultDataset();
        var legacyV1SnapPath = Path.Combine(builder.RootDirectory, "legacy_v1.json.gz");

        using (var fs = File.Create(legacyV1SnapPath))
        using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest))
        {
            gz.Write(Encoding.UTF8.GetBytes("{\"schemaVersion\":1}"));
        }

        var (exitCode, stdout, stderr) = RunCli("diff", legacyV1SnapPath, liveDir);

        Assert.Equal(2, exitCode);
        Assert.Empty(stdout);
        Assert.Contains("Error:", stderr, StringComparison.Ordinal);
        Assert.Contains("spt-data-diff snapshot <spt-data-dir> <out.json.gz>", stderr, StringComparison.Ordinal);

        var partialV2SnapPath = Path.Combine(builder.RootDirectory, "partial_v2.json.gz");
        using (var fs = File.Create(partialV2SnapPath))
        using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest))
        {
            gz.Write(Encoding.UTF8.GetBytes("{\"schemaVersion\":2}"));
        }

        var (exitCode2, stdout2, stderr2) = RunCli("diff", partialV2SnapPath, liveDir);
        Assert.Equal(2, exitCode2);
        Assert.Empty(stdout2);
        Assert.Contains("Error:", stderr2, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("snapshot", "--help")]
    [InlineData("diff", "--help")]
    [InlineData("init", "--help")]
    [InlineData("init", "-h")]
    [InlineData("help", "init")]
    [InlineData("check", "--help")]
    [InlineData("check", "-h")]
    [InlineData("help", "check")]
    [InlineData("help", "diff")]
    [InlineData("help", "snapshot")]
    public void Subcommand_Help_Exits_Zero(params string[] args)
    {
        var (exitCode, stdout, stderr) = RunCli(args);

        Assert.Equal(0, exitCode);
        Assert.Empty(stderr);
        Assert.Contains("Usage:", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Diff_Fails_Fast_With_ExitCode_Two_On_Invalid_Watch_Or_Missing_ScanDirs_And_IgnoredIds_Flips_ExitCode_One_To_Zero()
    {
        using var builder = new TestSptDataBuilder();
        var liveDir = builder.BuildDefaultDataset();

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_watch_ignore_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var nonexistentBefore = Path.Combine(tempRoot, "missing_before_spt");
            var nonexistentAfter = Path.Combine(tempRoot, "missing_after_spt");
            var missingWatchPath = Path.Combine(tempRoot, "missing.watch.jsonc");
            var missingScanDir = Path.Combine(tempRoot, "missing_scan_dir");

            // 1. Missing --watch exits 2 before resolving before/after snapshots
            var (missWatchExit, missWatchOut, missWatchErr) = RunCli(
                "diff", nonexistentBefore, nonexistentAfter, "--watch", missingWatchPath);
            Assert.Equal(2, missWatchExit);
            Assert.Empty(missWatchOut);
            Assert.Contains("Watch profile file not found", missWatchErr, StringComparison.Ordinal);

            // 2. Malformed --watch exits 2 with watch path in stderr before resolving before/after snapshots
            var badWatchPath = Path.Combine(tempRoot, "bad.watch.jsonc");
            File.WriteAllText(badWatchPath, """{"schemaVersion":1,"unknownProp":[]}""", new UTF8Encoding(false));
            var (badWatchExit, badWatchOut, badWatchErr) = RunCli(
                "diff", nonexistentBefore, nonexistentAfter, "--watch", badWatchPath);
            Assert.Equal(2, badWatchExit);
            Assert.Empty(badWatchOut);
            Assert.Contains(badWatchPath, badWatchErr, StringComparison.Ordinal);

            // 3. Nonexistent --scan-dir exits 2 before resolving before/after snapshots
            var (badScanExit, badScanOut, badScanErr) = RunCli(
                "diff", nonexistentBefore, nonexistentAfter, "--scan-dir", missingScanDir);
            Assert.Equal(2, badScanExit);
            Assert.Empty(badScanOut);
            Assert.Contains("Mod scan directory not found", badScanErr, StringComparison.Ordinal);

            // 4. Nonexistent scanDirs inside --watch exits 2 before resolving before/after snapshots
            var watchWithBadDir = Path.Combine(tempRoot, "bad_dir.watch.jsonc");
            File.WriteAllText(
                watchWithBadDir,
                """
                {
                  "schemaVersion": 1,
                  "scanDirs": ["./does_not_exist_subdir"]
                }
                """,
                new UTF8Encoding(false));
            var (badProfileDirExit, badProfileDirOut, badProfileDirErr) = RunCli(
                "diff", nonexistentBefore, nonexistentAfter, "--watch", watchWithBadDir);
            Assert.Equal(2, badProfileDirExit);
            Assert.Empty(badProfileDirOut);
            Assert.Contains("Mod scan directory not found", badProfileDirErr, StringComparison.Ordinal);

            // 5. End-to-end --watch + --exit-code flips from 1 (BrokenId) to 0 once custom ID is added to ignoredIds
            var modDir = Path.Combine(tempRoot, "my_mod");
            Directory.CreateDirectory(modDir);
            const string customModItemId = "10000000000000000000dead";

            File.WriteAllText(
                Path.Combine(modDir, "Mod.cs"),
                $"public static class CustomItems {{ public const string Custom = \"{customModItemId}\"; public const string Valid = \"{TestSptDataBuilder.WeaponItemId}\"; }}\n",
                new UTF8Encoding(false));

            var modWatchPath = Path.Combine(modDir, "mod.watch.jsonc");
            File.WriteAllText(
                modWatchPath,
                """
                {
                  "schemaVersion": 1,
                  "scanDirs": ["."]
                }
                """,
                new UTF8Encoding(false));

            var (unignoredExit, unignoredOut, unignoredErr) = RunCli(
                "diff", liveDir, liveDir, "--watch", modWatchPath, "--exit-code");
            Assert.Equal(1, unignoredExit);
            Assert.Empty(unignoredErr);
            Assert.Contains("[BrokenId]", unignoredOut, StringComparison.Ordinal);

            File.WriteAllText(
                modWatchPath,
                $$"""
                {
                  "schemaVersion": 1,
                  "scanDirs": ["."],
                  "ignoredIds": ["{{customModItemId}}"]
                }
                """,
                new UTF8Encoding(false));

            var (ignoredExit, ignoredOut, ignoredErr) = RunCli(
                "diff", liveDir, liveDir, "--watch", modWatchPath, "--exit-code");
            Assert.Equal(0, ignoredExit);
            Assert.Empty(ignoredErr);
            Assert.DoesNotContain("[BrokenId]", ignoredOut, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Init_Generates_Valid_Starter_WatchProfile_And_Works_EndToEnd_With_Diff_Watch()
    {
        using var builder = new TestSptDataBuilder();
        var liveDir = builder.BuildDefaultDataset();

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_init_{Guid.NewGuid():N}");
        var modDir = Path.Combine(tempRoot, "my_mod");
        Directory.CreateDirectory(Path.Combine(modDir, "src"));
        try
        {
            File.WriteAllText(
                Path.Combine(modDir, "src", "Mod.cs"),
                $"public static class ModIds {{ public const string Gun = \"{TestSptDataBuilder.WeaponItemId}\"; }}\n",
                new UTF8Encoding(false));

            var (initExit, initOut, initErr) = RunCli("init", modDir);
            Assert.Equal(0, initExit);
            Assert.Empty(initErr);
            Assert.Contains("schemaVersion: 2", initOut, StringComparison.Ordinal);

            var expectedWatchPath = Path.Combine(modDir, "mod.watch.jsonc");
            Assert.True(File.Exists(expectedWatchPath));

            var loaded = WatchProfileLoader.Load(expectedWatchPath);
            Assert.Equal(2, loaded.SchemaVersion);
            Assert.Null(loaded.ExcludeDirs);
            Assert.Single(loaded.ScanDirs);
            Assert.Empty(loaded.WatchedParents);
            Assert.Empty(loaded.WatchedIds);
            Assert.Empty(loaded.IgnoredIds ?? []);
            Assert.Empty(loaded.WatchedProps);
            Assert.Empty(loaded.WatchedConfigs);

            var (diffExit, diffOut, diffErr) = RunCli(
                "diff", liveDir, liveDir, "--watch", expectedWatchPath, "--exit-code");
            Assert.Equal(0, diffExit);
            Assert.Empty(diffErr);
            Assert.Contains("Verified References", diffOut, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Init_Injects_WorkingDirectory_Encodes_EscapeSensitive_Relative_ScanDirs_Creates_ParentDirs_And_Enforces_Overwrite_And_Path_Guards()
    {
        using var builder = new TestSptDataBuilder();
        var liveDir = builder.BuildDefaultDataset();

        var originalCwd = Environment.CurrentDirectory;
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_init_safety_{Guid.NewGuid():N}");
        var modDir = Path.Combine(tempRoot, "tags", "foo");
        Directory.CreateDirectory(Path.Combine(modDir, "src"));
        Directory.CreateDirectory(Path.Combine(modDir, "tests"));
        try
        {
            // Valid ID in src/, fake broken ID in tests/ to prove omitted excludeDirs preserves default test exclusion
            File.WriteAllText(
                Path.Combine(modDir, "src", "Mod.cs"),
                $"public static class TagsFooMod {{ public const string Valid = \"{TestSptDataBuilder.WeaponItemId}\"; }}\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(modDir, "tests", "ModTests.cs"),
                "public static class TagsFooTests { public const string SyntheticTestOnly = \"10000000000000000000beef\"; }\n",
                new UTF8Encoding(false));

            // 1. Default [mod-dir] uses injected workingDirectory without mutating Environment.CurrentDirectory
            var (defaultExit, defaultOut, defaultErr) = RunCliInDir(modDir, "init");
            Assert.Equal(originalCwd, Environment.CurrentDirectory);
            Assert.Equal(0, defaultExit);
            Assert.Empty(defaultErr);

            var defaultWatchPath = Path.Combine(modDir, "mod.watch.jsonc");
            Assert.True(File.Exists(defaultWatchPath));
            var defaultBytes = File.ReadAllBytes(defaultWatchPath);
            Assert.False(defaultBytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "Expected UTF-8 without BOM.");

            var defaultText = Encoding.UTF8.GetString(defaultBytes);
            Assert.DoesNotContain("\r\n", defaultText, StringComparison.Ordinal);
            Assert.Contains("\"scanDirs\": [\".\"]", defaultText, StringComparison.Ordinal);
            Assert.Contains("excludeDirs", defaultText, StringComparison.Ordinal);
            Assert.DoesNotContain("\"excludeDirs\":", defaultText, StringComparison.Ordinal);
            Assert.Contains(defaultWatchPath, defaultOut, StringComparison.Ordinal);

            // 2. Refuse overwrite without --force (exit 2), then overwrite cleanly with --force (exit 0)
            const string customContent = "// custom user edit\n{\"schemaVersion\":1}\n";
            File.WriteAllText(defaultWatchPath, customContent, new UTF8Encoding(false));

            var (refuseExit, refuseOut, refuseErr) = RunCliInDir(modDir, "init");
            Assert.Equal(2, refuseExit);
            Assert.Empty(refuseOut);
            Assert.Contains("--force", refuseErr, StringComparison.Ordinal);
            Assert.Equal(customContent, File.ReadAllText(defaultWatchPath, Encoding.UTF8));

            var (forceExit, _, forceErr) = RunCliInDir(modDir, "init", "--force");
            Assert.Equal(0, forceExit);
            Assert.Empty(forceErr);
            Assert.Equal(defaultText, File.ReadAllText(defaultWatchPath, Encoding.UTF8));

            var (selfDiffExit, selfDiffOut, selfDiffErr) = RunCliInDir(
                modDir, "diff", liveDir, liveDir, "--watch", "./mod.watch.jsonc", "--exit-code");
            Assert.Equal(0, selfDiffExit);
            Assert.Empty(selfDiffErr);
            Assert.Contains("Verified References", selfDiffOut, StringComparison.Ordinal);

            // 3. Escape-sensitive folder names ('tags', 'foo' -> \t, \f if unescaped on Windows) + missing --out parent dir creation
            var siblingWatchPath = Path.Combine(tempRoot, "profiles", "mod.watch.jsonc");
            var (relExit, _, relErr) = RunCliInDir(tempRoot, "init", Path.Combine("tags", "foo"), "--out", Path.Combine("profiles", "mod.watch.jsonc"));
            Assert.Equal(0, relExit);
            Assert.Empty(relErr);
            Assert.True(File.Exists(siblingWatchPath));

            var siblingText = File.ReadAllText(siblingWatchPath, Encoding.UTF8);
            Assert.Contains("\"scanDirs\": [\"../tags/foo\"]", siblingText, StringComparison.Ordinal);

            var loadedSibling = WatchProfileLoader.Load(siblingWatchPath);
            Assert.Null(loadedSibling.ExcludeDirs);
            Assert.Equal([Path.GetFullPath(modDir)], loadedSibling.ScanDirs);

            // End-to-end diff --watch using init-generated sibling profile: src/ verified, tests/ skipped by default exclusions
            var (diffExit, diffOut, diffErr) = RunCli(
                "diff", liveDir, liveDir, "--watch", siblingWatchPath, "--exit-code");
            Assert.Equal(0, diffExit);
            Assert.Empty(diffErr);
            Assert.Contains("Verified References", diffOut, StringComparison.Ordinal);

            // 4. Directory --out errors (existing directory and trailing directory separator) exit 2
            var existingDirOut = Path.Combine(tempRoot, "existing_out_dir");
            Directory.CreateDirectory(existingDirOut);
            var (dirOutExit, dirOutStdout, dirOutStderr) = RunCliInDir(tempRoot, "init", modDir, "--out", existingDirOut);
            Assert.Equal(2, dirOutExit);
            Assert.Empty(dirOutStdout);
            Assert.Contains("directory", dirOutStderr, StringComparison.OrdinalIgnoreCase);

            var trailingSlashDir = Path.Combine(tempRoot, "trailing_slash_out") + Path.DirectorySeparatorChar;
            var (slashExit, slashStdout, slashStderr) = RunCliInDir(tempRoot, "init", modDir, "--out", trailingSlashDir);
            Assert.Equal(2, slashExit);
            Assert.Empty(slashStdout);
            Assert.Contains("directory", slashStderr, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(tempRoot, "trailing_slash_out")));

            // 5. Cross-root / cross-drive init on Windows emits rooted '/'-normalized scanDirs without writing to a nonexistent drive
            if (OperatingSystem.IsWindows())
            {
                var realCrossRootWatchPath = Path.Combine(tempRoot, "cross_root_profiles", "mod.watch.jsonc");
                var devicePrefixedOutPath = realCrossRootWatchPath.StartsWith(@"\\", StringComparison.Ordinal)
                    ? realCrossRootWatchPath
                    : @"\\?\" + realCrossRootWatchPath;

                var (crossExit, crossStdout, crossStderr) = RunCliInDir(tempRoot, "init", modDir, "--out", devicePrefixedOutPath);
                Assert.Equal(0, crossExit);
                Assert.Empty(crossStderr);
                Assert.Contains("schemaVersion: 2", crossStdout, StringComparison.Ordinal);
                Assert.True(File.Exists(realCrossRootWatchPath));

                var expectedRootedScanDir = Path.GetFullPath(modDir).Replace('\\', '/');
                var crossWatchText = File.ReadAllText(realCrossRootWatchPath, Encoding.UTF8);
                Assert.Contains($"\"scanDirs\": [\"{expectedRootedScanDir}\"]", crossWatchText, StringComparison.Ordinal);

                var loadedCrossWatch = WatchProfileLoader.Load(realCrossRootWatchPath);
                Assert.Equal([Path.GetFullPath(modDir)], loadedCrossWatch.ScanDirs);

                var (crossCheckExit, crossCheckOut, crossCheckErr) = RunCli(
                    "check", liveDir, liveDir, "--watch", realCrossRootWatchPath, "--exit-code");
                Assert.Equal(0, crossCheckExit);
                Assert.Empty(crossCheckErr);
                Assert.Contains("Verified References", crossCheckOut, StringComparison.Ordinal);
            }

            // 6. Top-level --help lists 'init'
            var (topHelpExit, topHelpOut, topHelpErr) = RunCli("--help");
            Assert.Equal(0, topHelpExit);
            Assert.Empty(topHelpErr);
            Assert.Contains("spt-data-diff init [mod-dir] [--out <file>] [--force]", topHelpOut, StringComparison.Ordinal);

            Assert.Equal(originalCwd, Environment.CurrentDirectory);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Diff_Full_Flag_Expands_Bulk_Rollups_And_LooseLoot_Top25_While_Json_Stays_Lossless_And_Identical()
    {
        using var beforeBuilder = new TestSptDataBuilder();
        using var afterBuilder = new TestSptDataBuilder();
        var beforeDir = beforeBuilder.BuildDefaultDataset();
        var afterDir = afterBuilder.BuildDefaultDataset();

        var (helpExit, helpOut, helpErr) = RunCli("diff", "--help");
        Assert.Equal(0, helpExit);
        Assert.Empty(helpErr);
        Assert.Contains("--full", helpOut, StringComparison.Ordinal);

        // Add 101 synthetic items to before & after items.json so 100 get RagfairLevelToTrade=0 and 1 outlier gets 4,
        // plus 28 loose loot spawnpoints on bigmap in afterDir so default Markdown truncates to top 25 movers.
        var beforeItemsPath = Path.Combine(beforeDir, "database", "templates", "items.json");
        var afterItemsPath = Path.Combine(afterDir, "database", "templates", "items.json");
        var beforeItemsObj = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(beforeItemsPath, Encoding.UTF8))!;
        var afterItemsObj = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(afterItemsPath, Encoding.UTF8))!;

        for (var i = 0; i < 101; i++)
        {
            var id = $"10000000000000000000{(0x3000 + i):x4}";
            var ragfairLevel = i == 100 ? 4 : 0;
            using var bDoc = JsonDocument.Parse($$"""
            {
              "_id": "{{id}}",
              "_name": "cli_bulk_{{i:D3}}",
              "_parent": "{{TestSptDataBuilder.MechKeyNodeId}}",
              "_type": "Item",
              "_props": { "Weight": 0.1 }
            }
            """);
            using var aDoc = JsonDocument.Parse($$"""
            {
              "_id": "{{id}}",
              "_name": "cli_bulk_{{i:D3}}",
              "_parent": "{{TestSptDataBuilder.MechKeyNodeId}}",
              "_type": "Item",
              "_props": { "Weight": 0.1, "RagfairLevelToTrade": {{ragfairLevel}} }
            }
            """);
            beforeItemsObj[id] = bDoc.RootElement.Clone();
            afterItemsObj[id] = aDoc.RootElement.Clone();
        }

        File.WriteAllText(beforeItemsPath, JsonSerializer.Serialize(beforeItemsObj), new UTF8Encoding(false));
        File.WriteAllText(afterItemsPath, JsonSerializer.Serialize(afterItemsObj), new UTF8Encoding(false));

        var afterLoosePath = Path.Combine(afterDir, "database", "locations", "shoreline", "looseLoot.json");
        using var looseBaseDoc = JsonDocument.Parse(File.ReadAllText(afterLoosePath, Encoding.UTF8));
        var spawnpoints = new List<JsonElement>();
        foreach (var sp in looseBaseDoc.RootElement.GetProperty("spawnpoints").EnumerateArray())
        {
            spawnpoints.Add(sp.Clone());
        }

        for (var i = 0; i < 28; i++)
        {
            var id = $"10000000000000000000{(0x3000 + i):x4}";
            var prob = (0.01 + (i * 0.02)).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            using var spDoc = JsonDocument.Parse($$"""
            {
              "probability": {{prob}},
              "template": {
                "Id": "sp_extra_{{i:D2}}",
                "IsAlwaysSpawn": false,
                "Items": [{ "_id": "e0000000000000000000{{i:x4}}", "_tpl": "{{id}}" }]
              },
              "itemDistribution": [{ "composedKey": { "key": "e0000000000000000000{{i:x4}}" }, "relativeProbability": 1 }]
            }
            """);
            spawnpoints.Add(spDoc.RootElement.Clone());
        }

        var updatedLoose = new Dictionary<string, object?>
        {
            ["spawnpoints"] = spawnpoints,
            ["spawnpointsForced"] = looseBaseDoc.RootElement.GetProperty("spawnpointsForced").Clone(),
        };
        File.WriteAllText(afterLoosePath, JsonSerializer.Serialize(updatedLoose), new UTF8Encoding(false));

        var (defExit, defMd, defErr) = RunCli("diff", beforeDir, afterDir);
        Assert.Equal(0, defExit);
        Assert.Empty(defErr);
        Assert.Contains("### Bulk Schema Property Rollups", defMd, StringComparison.Ordinal);
        Assert.Contains("100 item(s) with only bulk rolled-up property changes omitted", defMd, StringComparison.Ordinal);
        Assert.Contains("100000000000000000003064", defMd, StringComparison.Ordinal); // outlier index 100 (0x3064)
        Assert.DoesNotContain("- **cli_bulk_000**", defMd, StringComparison.Ordinal);
        Assert.Contains("3 more LooseLoot [Added] spawnpoint item(s) omitted", defMd, StringComparison.Ordinal);
        // Lowest mover i=0 (0x3000, prob 0.01) omitted from top 25; highest mover i=27 (0x301b, prob 0.55) included
        Assert.DoesNotContain("`100000000000000000003000`): points=", defMd, StringComparison.Ordinal);
        Assert.Contains("`10000000000000000000301b`): points=", defMd, StringComparison.Ordinal);

        var (fullExit, fullMd, fullErr) = RunCli("diff", beforeDir, afterDir, "--full");
        Assert.Equal(0, fullExit);
        Assert.Empty(fullErr);
        Assert.DoesNotContain("omitted", fullMd, StringComparison.Ordinal);
        Assert.Contains("`100000000000000000003000` [Item]", fullMd, StringComparison.Ordinal);
        Assert.Contains("`100000000000000000003000`): points=", fullMd, StringComparison.Ordinal);

        var (jsonExit1, jsonDefault, jsonErr1) = RunCli("diff", beforeDir, afterDir, "--format", "json");
        var (jsonExit2, jsonFull, jsonErr2) = RunCli("diff", beforeDir, afterDir, "--format", "json", "--full");
        Assert.Equal(0, jsonExit1);
        Assert.Equal(0, jsonExit2);
        Assert.Empty(jsonErr1);
        Assert.Empty(jsonErr2);
        Assert.Equal(jsonDefault, jsonFull);

        using var reportDoc = JsonDocument.Parse(jsonDefault);
        Assert.Equal(101, reportDoc.RootElement.GetProperty("items").GetProperty("modified").GetArrayLength());
        Assert.Equal(1, reportDoc.RootElement.GetProperty("items").GetProperty("bulkPropertyRollups").GetArrayLength());
    }

    [Fact]
    public void Cli_Guards_Resolved_DataRoot_Against_DirectDatabase_Overlap_While_Allowing_UserMods_Output()
    {
        using var builder = new TestSptDataBuilder();
        var canonicalDir = builder.BuildDefaultDataset();

        var installRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_install_{Guid.NewGuid():N}");
        try
        {
            var sptDataDir = Path.Combine(installRoot, "SPT_Data");
            CopyDirRecursive(canonicalDir, sptDataDir);
            var modDir = Path.Combine(installRoot, "user", "mods", "MyMod");
            Directory.CreateDirectory(modDir);

            // 1. Passing <SPT_Data>/database directly must STILL block writing into sibling <SPT_Data>/configs
            var directDatabaseArg = Path.Combine(sptDataDir, "database");
            var evilConfigOut = Path.Combine(sptDataDir, "configs", "overwritten.json");
            var (badExit, _, badErr) = RunCli("diff", canonicalDir, directDatabaseArg, "--format", "json", "--out", evilConfigOut);
            Assert.Equal(2, badExit);
            Assert.Contains("must not write inside input SPT_Data directory", badErr, StringComparison.Ordinal);
            Assert.False(File.Exists(evilConfigOut));

            // 2. Passing <installRoot> must allow writing a report inside <installRoot>/user/mods/MyMod (outside SPT_Data)
            var safeModReportOut = Path.Combine(modDir, "porting-report.md");
            var (okExit, okOut, okErr) = RunCli("diff", canonicalDir, installRoot, "--out", safeModReportOut);
            Assert.Equal(0, okExit);
            Assert.Empty(okErr);
            Assert.Contains("Wrote Markdown report", okOut, StringComparison.Ordinal);
            Assert.True(File.Exists(safeModReportOut));
        }
        finally
        {
            if (Directory.Exists(installRoot))
            {
                Directory.Delete(installRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Check_AutoDiscovers_WatchProfile_Defaults_To_ImpactOnly_Gates_AlertsOnly_Prevents_SelfPoisoning_And_Emits_Stderr_ScanWarning()
    {
        using var beforeBuilder = new TestSptDataBuilder();
        using var afterBuilder = new TestSptDataBuilder();
        var beforeDir = beforeBuilder.BuildDefaultDataset();
        var afterDir = afterBuilder.BuildDefaultDataset();

        // Mutate Dorm206KeyId flea price (+5000 RUB) so global Economy section has changes
        var pricesPath = Path.Combine(afterDir, "database", "templates", "prices.json");
        var pricesJson = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(pricesPath, Encoding.UTF8))!;
        pricesJson[TestSptDataBuilder.Dorm206KeyId.Value] += 5000;
        File.WriteAllText(pricesPath, JsonSerializer.Serialize(pricesJson), new UTF8Encoding(false));

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_check_{Guid.NewGuid():N}");
        var modDir = Path.Combine(tempRoot, "my_mod");
        var dllOnlyDir = Path.Combine(tempRoot, "compiled_dll_mod");
        var emptyScanDir = Path.Combine(tempRoot, "empty_mod");
        Directory.CreateDirectory(Path.Combine(modDir, "src"));
        Directory.CreateDirectory(dllOnlyDir);
        Directory.CreateDirectory(emptyScanDir);

        try
        {
            const string customModId = "10000000000000000000cafe";
            var modCsPath = Path.Combine(modDir, "src", "Mod.cs");
            File.WriteAllText(
                modCsPath,
                $"public static class ModRefs {{ public const string Gun = \"{TestSptDataBuilder.WeaponItemId}\"; }}\n",
                new UTF8Encoding(false));

            // 1. Zero-config `check <before> <after>` in workingDirectory scans `.`, omits all 9 game sections,
            //    and exits 0 under `--exit-code` even though global Economy changed on an unwatched item!
            var (cleanExit, cleanMd, cleanErr) = RunCliInDir(modDir, "check", beforeDir, afterDir, "--exit-code");
            Assert.Equal(0, cleanExit);
            Assert.Empty(cleanErr);
            Assert.Contains("## Mod Impact", cleanMd, StringComparison.Ordinal);
            Assert.DoesNotContain("| Items |", cleanMd, StringComparison.Ordinal);
            Assert.DoesNotContain("## Economy", cleanMd, StringComparison.Ordinal);

            // 2. Add a custom mod ID -> `check` without mod.watch.jsonc flags BrokenId and exits 1 with --exit-code
            File.WriteAllText(
                modCsPath,
                $"public static class ModRefs {{ public const string Gun = \"{TestSptDataBuilder.WeaponItemId}\"; public const string Custom = \"{customModId}\"; }}\n",
                new UTF8Encoding(false));

            var (brokenExit, brokenMd, brokenErr) = RunCli("check", beforeDir, afterDir, modDir, "--exit-code");
            Assert.Equal(1, brokenExit);
            Assert.Empty(brokenErr);
            Assert.Contains("[BrokenId]", brokenMd, StringComparison.Ordinal);

            // 3. Auto-discover `<mod-dir>/mod.watch.jsonc`: adding customModId to ignoredIds flips exit 1 -> 0 without `--watch`!
            var autoWatchPath = Path.Combine(modDir, "mod.watch.jsonc");
            File.WriteAllText(
                autoWatchPath,
                $$"""
                {
                  "schemaVersion": 2,
                  "scanDirs": ["./src"],
                  "ignoredIds": ["{{customModId}}"]
                }
                """,
                new UTF8Encoding(false));

            var (autoExit, autoJson, autoErr) = RunCliInDir(
                modDir, "check", beforeDir, afterDir, "--format", "json", "--exit-code");
            Assert.Equal(0, autoExit);
            Assert.Empty(autoErr);
            using (var doc = JsonDocument.Parse(autoJson))
            {
                var root = doc.RootElement;
                Assert.Equal(2, root.GetProperty("schemaVersion").GetInt32());
                Assert.False(root.TryGetProperty("items", out _));
                Assert.False(root.TryGetProperty("economy", out _));
                Assert.Equal(0, root.GetProperty("impact").GetProperty("alerts").GetArrayLength());
                Assert.Equal(1, root.GetProperty("impact").GetProperty("verifiedIdCount").GetInt32());
            }

            // 4. Overlap guard protects auto-discovered `<mod-dir>/mod.watch.jsonc` against `-o ./mod.watch.jsonc`,
            //    and passing a file path as `[mod-dir]` exits 2 with an actionable `--watch` hint!
            var (watchOverlapExit, _, watchOverlapErr) = RunCliInDir(
                modDir, "check", beforeDir, afterDir, "-o", "./mod.watch.jsonc");
            Assert.Equal(2, watchOverlapExit);
            Assert.Contains("must not overwrite input path", watchOverlapErr, StringComparison.Ordinal);

            var (fileAsDirExit, _, fileAsDirErr) = RunCli("check", beforeDir, afterDir, autoWatchPath);
            Assert.Equal(2, fileAsDirExit);
            Assert.Contains("--watch", fileAsDirErr, StringComparison.Ordinal);

            // 4b. `check -s impact,economy --exit-code` includes Economy section while still exiting 0 when 0 mod alerts exist
            var (checkWithSecExit, checkWithSecMd, checkWithSecErr) = RunCliInDir(
                modDir, "check", beforeDir, afterDir, "-s", "impact,economy", "--exit-code");
            Assert.Equal(0, checkWithSecExit);
            Assert.Empty(checkWithSecErr);
            Assert.Contains("## Mod Impact", checkWithSecMd, StringComparison.Ordinal);
            Assert.Contains("## Economy", checkWithSecMd, StringComparison.Ordinal);

            // 5. Self-poisoning defense on `-o ./report.json` (both JSON and Markdown written to a .json path inside scanDirs!)
            File.WriteAllText(
                autoWatchPath,
                $$"""
                {
                  "schemaVersion": 2,
                  "scanDirs": ["."],
                  "ignoredIds": ["{{customModId}}"]
                }
                """,
                new UTF8Encoding(false));

            // Write full 9-section JSON diff (containing Dorm206KeyId!) into modDir/report.json, then re-run `check` with & without `-o ./report.json`
            var inDirJsonReport = Path.Combine(modDir, "report.json");
            var (fullWriteExit, fullWriteSummary, fullWriteErr) = RunCliInDir(
                modDir, "diff", beforeDir, afterDir, "--watch", "./mod.watch.jsonc", "-f", "json", "-o", "./report.json");
            Assert.Equal(0, fullWriteExit);
            Assert.Empty(fullWriteErr);
            Assert.Contains("Wrote JSON report", fullWriteSummary, StringComparison.Ordinal);
            Assert.Contains("Economy", fullWriteSummary, StringComparison.Ordinal);
            Assert.Contains(TestSptDataBuilder.Dorm206KeyId.Value, File.ReadAllText(inDirJsonReport, Encoding.UTF8), StringComparison.Ordinal);

            var (rerunNoOutExit, _, rerunNoOutErr) = RunCliInDir(modDir, "check", beforeDir, afterDir, "--exit-code");
            Assert.Equal(0, rerunNoOutExit);
            Assert.Empty(rerunNoOutErr);

            // Even if someone wrote Markdown text into `./bad-ext-report.json` (not valid JSON!), passing `-o ./bad-ext-report.json` excludes it via ExcludedOutputFiles!
            var markdownInJsonExt = Path.Combine(modDir, "bad-ext-report.json");
            File.WriteAllText(
                markdownInJsonExt,
                $"# Stale Markdown in .json file referencing {TestSptDataBuilder.Dorm206KeyId} and 10000000000000000000dead\n",
                new UTF8Encoding(false));

            var (excludedRerunExit, excludedRerunSummary, excludedRerunErr) = RunCliInDir(
                modDir, "check", beforeDir, afterDir, "-o", "./bad-ext-report.json", "--exit-code");
            Assert.Equal(0, excludedRerunExit);
            Assert.Empty(excludedRerunErr);
            Assert.Contains("Wrote Markdown report", excludedRerunSummary, StringComparison.Ordinal);
            Assert.Contains("0 alert(s)", excludedRerunSummary, StringComparison.Ordinal);
            File.Delete(markdownInJsonExt);

            // 6. When mod references changed Dorm206KeyId, `-o` prints urgency breakdown to stdout and `--exit-code` returns 1
            File.WriteAllText(
                modCsPath,
                $"public static class ModRefs {{ public const string Key = \"{TestSptDataBuilder.Dorm206KeyId}\"; }}\n",
                new UTF8Encoding(false));
            var alertReportOut = Path.Combine(modDir, "alerts.md");
            var (alertExit, alertSummary, alertErr) = RunCliInDir(
                modDir, "check", beforeDir, afterDir, "-o", alertReportOut, "--exit-code");
            Assert.Equal(1, alertExit);
            Assert.Empty(alertErr);
            Assert.Contains("Action Required: 0", alertSummary, StringComparison.Ordinal);
            Assert.Contains("Review Changes:  1", alertSummary, StringComparison.Ordinal);
            Assert.Contains("Next: Open", alertSummary, StringComparison.Ordinal);

            // 7. Compiled `.dll`-only folder and empty scan folder emit `Warning: ...` to stderr while keeping JSON stdout clean
            File.WriteAllBytes(Path.Combine(dllOnlyDir, "MyCompiledMod.dll"), [0x4D, 0x5A, 0x90, 0x00]);
            var (dllExit, dllJson, dllErr) = RunCli("check", beforeDir, afterDir, dllOnlyDir, "-f", "json");
            Assert.Equal(0, dllExit);
            Assert.Contains("Warning:", dllErr, StringComparison.Ordinal);
            Assert.Contains("1 compiled .dll", dllErr, StringComparison.Ordinal);
            using (var dllDoc = JsonDocument.Parse(dllJson))
            {
                Assert.Equal(0, dllDoc.RootElement.GetProperty("impact").GetProperty("scannedFileCount").GetInt32());
            }

            var (emptyExit, _, emptyErr) = RunCli("check", beforeDir, afterDir, emptyScanDir);
            Assert.Equal(0, emptyExit);
            Assert.Contains("Warning: Scanned 0 source or config files", emptyErr, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Diff_ImpactOnly_SectionImpact_ExitOnAlerts_And_Contextual_Help_Work_Cleanly()
    {
        using var beforeBuilder = new TestSptDataBuilder();
        using var afterBuilder = new TestSptDataBuilder();
        var beforeDir = beforeBuilder.BuildDefaultDataset();
        var afterDir = afterBuilder.BuildDefaultDataset();

        // Mutate Dorm206KeyId flea price (+5000 RUB) AND add a new item in Items section
        var pricesPath = Path.Combine(afterDir, "database", "templates", "prices.json");
        var pricesJson = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(pricesPath, Encoding.UTF8))!;
        pricesJson[TestSptDataBuilder.Dorm206KeyId.Value] += 5000;
        File.WriteAllText(pricesPath, JsonSerializer.Serialize(pricesJson), new UTF8Encoding(false));

        var tempModDir = Path.Combine(Path.GetTempPath(), $"spt_cli_diff_flags_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempModDir);
        try
        {
            // Mod references unchanged WeaponItemId -> 0 alerts, while Economy has changes
            var modCs = Path.Combine(tempModDir, "Mod.cs");
            File.WriteAllText(
                modCs,
                $"public static class ModRefs {{ public const string Gun = \"{TestSptDataBuilder.WeaponItemId}\"; }}\n",
                new UTF8Encoding(false));

            // 1. `diff --scan-dir <dir> --impact-only` == `diff --scan-dir <dir> -s impact` (suppresses all 9 sections)
            var (impFlagExit, impFlagJson, impFlagErr) = RunCli(
                "diff", beforeDir, afterDir, "--scan-dir", tempModDir, "--impact-only", "-f", "json", "--exit-code");
            var (secImpExit, secImpJson, secImpErr) = RunCli(
                "diff", beforeDir, afterDir, "--scan-dir", tempModDir, "-s", "impact", "-f", "json", "--exit-code");
            Assert.Equal(0, impFlagExit);
            Assert.Equal(0, secImpExit);
            Assert.Empty(impFlagErr);
            Assert.Empty(secImpErr);
            Assert.Equal(impFlagJson, secImpJson);
            using (var impDoc = JsonDocument.Parse(impFlagJson))
            {
                Assert.False(impDoc.RootElement.TryGetProperty("economy", out _));
                Assert.False(impDoc.RootElement.TryGetProperty("items", out _));
                Assert.True(impDoc.RootElement.TryGetProperty("impact", out _));
            }

            // 2. `diff --scan-dir <dir> -s impact,economy` includes BOTH Impact and Economy (and omits the other 8 sections)
            var (comboExit, comboJson, comboErr) = RunCli(
                "diff", beforeDir, afterDir, "--scan-dir", tempModDir, "-s", "impact,economy", "-f", "json");
            Assert.Equal(0, comboExit);
            Assert.Empty(comboErr);
            using (var comboDoc = JsonDocument.Parse(comboJson))
            {
                Assert.True(comboDoc.RootElement.TryGetProperty("impact", out _));
                Assert.True(comboDoc.RootElement.TryGetProperty("economy", out _));
                Assert.False(comboDoc.RootElement.TryGetProperty("items", out _));
            }

            // 3. `--exit-on-alerts` vs `--exit-code` on full 9-section diff:
            //    When Economy changed on unwatched item: `--exit-code` -> 1, `--exit-on-alerts` -> 0!
            var (anyDiffExit, _, _) = RunCli("diff", beforeDir, afterDir, "--scan-dir", tempModDir, "--exit-code");
            var (alertsOnlyCleanExit, _, _) = RunCli("diff", beforeDir, afterDir, "--scan-dir", tempModDir, "--exit-on-alerts");
            Assert.Equal(1, anyDiffExit);
            Assert.Equal(0, alertsOnlyCleanExit);

            //    Once Mod.cs references mutated Dorm206KeyId -> `--exit-on-alerts` flips to 1!
            File.WriteAllText(
                modCs,
                $"public static class ModRefs {{ public const string Key = \"{TestSptDataBuilder.Dorm206KeyId}\"; }}\n",
                new UTF8Encoding(false));
            var (alertsOnlyHitExit, _, _) = RunCli("diff", beforeDir, afterDir, "--scan-dir", tempModDir, "--exit-on-alerts");
            Assert.Equal(1, alertsOnlyHitExit);

            // 4. Contextual usage errors & friendly 0-arg overview:
            //    - `init --unknown` shows `Init options:` without dumping `Diff options:`
            var (initBadExit, _, initBadErr) = RunCli("init", "--unknown");
            Assert.Equal(2, initBadExit);
            Assert.Contains("Init options:", initBadErr, StringComparison.Ordinal);
            Assert.DoesNotContain("Diff options", initBadErr, StringComparison.Ordinal);

            //    - `check only-one` shows `Check options:` without dumping `Init options:`
            var (checkBadExit, _, checkBadErr) = RunCli("check", "only-one");
            Assert.Equal(2, checkBadExit);
            Assert.Contains("Check options", checkBadErr, StringComparison.Ordinal);
            Assert.DoesNotContain("Init options:", checkBadErr, StringComparison.Ordinal);

            //    - Trailing directory slash on `diff -o` exits 2 without creating the directory
            var nonExistentOutDir = Path.Combine(tempModDir, "uncreated_out_dir") + Path.DirectorySeparatorChar;
            var (slashDiffExit, _, slashDiffErr) = RunCli("diff", beforeDir, afterDir, "-o", nonExistentOutDir);
            Assert.Equal(2, slashDiffExit);
            Assert.Contains("directory", slashDiffErr, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(tempModDir, "uncreated_out_dir")));

            //    - 0-arg invocation prints friendly command + PowerShell quickstart overview without `Error: Missing command.` or full flag dump
            var (zeroArgExit, zeroArgOut, zeroArgErr) = RunCli();
            Assert.Equal(2, zeroArgExit);
            Assert.Empty(zeroArgOut);
            Assert.Contains("Usage:", zeroArgErr, StringComparison.Ordinal);
            Assert.Contains("spt-data-diff check", zeroArgErr, StringComparison.Ordinal);
            Assert.DoesNotContain("Error: Missing command.", zeroArgErr, StringComparison.Ordinal);
            Assert.DoesNotContain("--min-loot-pct", zeroArgErr, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempModDir))
            {
                Directory.Delete(tempModDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Check_Skips_Dts_Suppresses_Json_SelfIds_Prints_Summary_Notes_And_Emits_Stderr_SymbolicHint_When_Zero_ReferencedIds()
    {
        using var beforeBuilder = new TestSptDataBuilder();
        using var afterBuilder = new TestSptDataBuilder();
        var beforeDir = beforeBuilder.BuildDefaultDataset();
        var afterDir = afterBuilder.BuildDefaultDataset();

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_wave2_{Guid.NewGuid():N}");
        var symbolicOnlyModDir = Path.Combine(tempRoot, "symbolic_only_mod");
        var hybridModDir = Path.Combine(tempRoot, "hybrid_mod");
        Directory.CreateDirectory(Path.Combine(symbolicOnlyModDir, "types"));
        Directory.CreateDirectory(Path.Combine(symbolicOnlyModDir, "src"));
        Directory.CreateDirectory(Path.Combine(hybridModDir, "db"));
        Directory.CreateDirectory(Path.Combine(hybridModDir, "src"));

        try
        {
            // 1. Symbolic-only TS mod (LiveFleaPrices pattern): types/*.d.ts SDK stub with fake hex IDs + src/mod.ts with ConfigTypes.RAGFAIR & ItemTpl.MONEY_ROUBLES (0 literal hex IDs!)
            File.WriteAllText(
                Path.Combine(symbolicOnlyModDir, "types", "ItemTpl.d.ts"),
                "export declare enum ItemTpl { MONEY_ROUBLES = '10000000000000000000dead' }\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(symbolicOnlyModDir, "src", "mod.ts"),
                "export const cfg = ConfigTypes.RAGFAIR;\nexport const roubles = ItemTpl.MONEY_ROUBLES;\n",
                new UTF8Encoding(false));

            // JSON stdout stays schema-pure while stderr emits SymbolicReferenceHint because DistinctReferencedIdCount == 0
            var (symJsonExit, symJsonOut, symJsonErr) = RunCli(
                "check", beforeDir, afterDir, symbolicOnlyModDir, "-f", "json", "--exit-code");
            Assert.Equal(0, symJsonExit);
            Assert.Contains("Hint:", symJsonErr, StringComparison.Ordinal);
            Assert.Contains("ConfigTypes: 1", symJsonErr, StringComparison.Ordinal);
            Assert.Contains("ItemTpl: 1", symJsonErr, StringComparison.Ordinal);
            Assert.Contains("ragfair.json", symJsonErr, StringComparison.Ordinal);
            using (var symDoc = JsonDocument.Parse(symJsonOut))
            {
                var imp = symDoc.RootElement.GetProperty("impact");
                Assert.Equal(1, imp.GetProperty("scannedFileCount").GetInt32());
                Assert.Equal(0, imp.GetProperty("distinctReferencedIdCount").GetInt32());
                Assert.Equal(0, imp.GetProperty("alerts").GetArrayLength());
            }

            // -o summary also prints Hint on stdout
            var symReportPath = Path.Combine(tempRoot, "symbolic-report.md");
            var (symOutExit, symOutSummary, symOutErr) = RunCli(
                "check", beforeDir, afterDir, symbolicOnlyModDir, "-o", symReportPath, "--exit-code");
            Assert.Equal(0, symOutExit);
            Assert.Contains("Hint:", symOutSummary, StringComparison.Ordinal);
            Assert.Contains("ragfair.json", symOutSummary, StringComparison.Ordinal);
            Assert.Contains("Hint:", symOutErr, StringComparison.Ordinal);

            // 2. Hybrid mod: custom JSON _id + valid vanilla _tpl + Traders.FENCE symbol (DistinctReferencedIdCount == 1 > 0)
            File.WriteAllText(
                Path.Combine(hybridModDir, "db", "assort.json"),
                $$"""
                {
                  "items": [
                    { "_id": "10000000000000000000cafe", "_tpl": "{{TestSptDataBuilder.WeaponItemId}}" }
                  ]
                }
                """,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(hybridModDir, "src", "TraderMod.cs"),
                "public static class TraderMod { public static void Init() { _ = Traders.FENCE; } }\n",
                new UTF8Encoding(false));

            var hybridReportPath = Path.Combine(tempRoot, "hybrid-report.json");
            var (hybExit, hybSummary, hybErr) = RunCli(
                "check", beforeDir, afterDir, hybridModDir, "-f", "json", "-o", hybridReportPath, "--exit-code");
            Assert.Equal(0, hybExit);
            Assert.Empty(hybErr);
            Assert.Contains("1/1 ID(s) verified, 0 alert(s).", hybSummary, StringComparison.Ordinal);
            Assert.Contains("Suppressed 1 mod-declared self-ID(s)", hybSummary, StringComparison.Ordinal);
            Assert.Contains("Hint:", hybSummary, StringComparison.Ordinal);
            Assert.Contains("Traders: 1", hybSummary, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Init_Detect_Populates_ScanDirs_WatchedParents_WatchedConfigs_Commented_WatchedIds_DllWarning_And_Preserves_Plain_Init()
    {
        using var builder = new TestSptDataBuilder();
        var liveDir = builder.BuildDefaultDataset();

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_smart_init_{Guid.NewGuid():N}");
        var tsModDir = Path.Combine(tempRoot, "ts_mod");
        var csModDir = Path.Combine(tempRoot, "cs_mod");
        var mixedRootDir = Path.Combine(tempRoot, "mixed_mod");
        var rootRefManifestDir = Path.Combine(tempRoot, "root_ref_manifest_mod");
        var wideModDir = Path.Combine(tempRoot, "wide_mod");
        var dllOnlyDir = Path.Combine(tempRoot, "dll_only_mod");

        Directory.CreateDirectory(Path.Combine(tsModDir, "config"));
        Directory.CreateDirectory(Path.Combine(tsModDir, "src"));
        Directory.CreateDirectory(Path.Combine(tsModDir, "types"));
        Directory.CreateDirectory(Path.Combine(tsModDir, "dist"));
        Directory.CreateDirectory(Path.Combine(csModDir, "src"));
        Directory.CreateDirectory(Path.Combine(csModDir, "tests"));
        Directory.CreateDirectory(Path.Combine(mixedRootDir, "src"));
        Directory.CreateDirectory(Path.Combine(rootRefManifestDir, "src"));
        Directory.CreateDirectory(dllOnlyDir);

        try
        {
            var snapPath = Path.Combine(tempRoot, "baseline.json.gz");
            var (snapExit, _, snapErr) = RunCli("snapshot", liveDir, snapPath);
            Assert.Equal(0, snapExit);
            Assert.Empty(snapErr);

            // 1. TypeScript mod layout: root tooling manifests + .d.ts stubs + dist/ + active config/ & src/
            File.WriteAllText(Path.Combine(tsModDir, "package.json"), "{ \"name\": \"ts-mod\", \"version\": \"1.0.0\" }\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(tsModDir, "tsconfig.json"), "{ \"compilerOptions\": { \"strict\": true } }\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(tsModDir, "packageBuild.ts"), "console.log('packaging');\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(tsModDir, ".eslintrc.json"), "{ \"root\": true }\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(tsModDir, "types", "ItemTpl.d.ts"), "export declare enum ItemTpl { FOO = '10000000000000000000dead' }\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(tsModDir, "dist", "mod.js"), "exports.x = '10000000000000000000beef';\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(tsModDir, "config", "config.json"), "{ \"enabled\": true }\n", new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(tsModDir, "src", "mod.ts"),
                """
                export function preSptLoad(): void {
                    const root = BaseClasses.ITEM;
                    const boxes = BaseClasses.AMMO_BOX;
                    const launcher = BaseClasses.UBGL;
                    const cfgA = ConfigTypes.ITEM;
                    const cfgB = ConfigTypes.BTR;
                    const trader = Traders.PRAPOR;
                    const bench = HideoutAreas.WORKBENCH;
                }
                """,
                new UTF8Encoding(false));

            var (tsExit1, tsOut1, tsErr1) = RunCli("init", tsModDir, "--detect");
            Assert.Equal(0, tsExit1);
            Assert.Empty(tsErr1);
            Assert.Contains("schemaVersion: 2", tsOut1, StringComparison.Ordinal);

            var tsWatchPath = Path.Combine(tsModDir, "mod.watch.jsonc");
            var tsWatchText1 = File.ReadAllText(tsWatchPath, Encoding.UTF8);
            Assert.DoesNotContain("\r\n", tsWatchText1, StringComparison.Ordinal);
            Assert.Contains("\"scanDirs\": [\"config\", \"src\"]", tsWatchText1, StringComparison.Ordinal);
            Assert.Contains("\"watchedParents\": [\"AmmoBox\", \"Launcher\"]", tsWatchText1, StringComparison.Ordinal);
            Assert.Contains("\"watchedIds\": []", tsWatchText1, StringComparison.Ordinal);
            Assert.Contains("\"watchedConfigs\": [\"btrdelivery.json\", \"item.json\"]", tsWatchText1, StringComparison.Ordinal);

            // Re-running with --force is byte-identical (existing mod.watch.jsonc in root does not defeat narrowing)
            var (tsExitForce, _, tsErrForce) = RunCli("init", tsModDir, "--detect", "--force");
            Assert.Equal(0, tsExitForce);
            Assert.Empty(tsErrForce);
            Assert.Equal(tsWatchText1, File.ReadAllText(tsWatchPath, Encoding.UTF8));

            // 2. --detect --from <snapshot> populates sorted 24-hex watchedIds with // <DisplayName> comments
            var (tsFromExit, _, tsFromErr) = RunCli("init", tsModDir, "--detect", "--from", snapPath, "--force");
            Assert.Equal(0, tsFromExit);
            Assert.Empty(tsFromErr);

            var tsFromText = File.ReadAllText(tsWatchPath, Encoding.UTF8);
            Assert.Contains($"\"{TestSptDataBuilder.TraderPraporId}\", // Prapor", tsFromText, StringComparison.Ordinal);
            Assert.Contains($"\"{TestSptDataBuilder.HideoutAreaWorkbenchId}\" // Workbench", tsFromText, StringComparison.Ordinal);

            var loadedTsFrom = WatchProfileLoader.Load(tsWatchPath);
            Assert.Equal(
                [Path.Combine(tsModDir, "config"), Path.Combine(tsModDir, "src")],
                loadedTsFrom.ScanDirs);
            Assert.Equal(["AmmoBox", "Launcher"], loadedTsFrom.WatchedParents);
            Assert.Equal(
                [TestSptDataBuilder.TraderPraporId.Value, TestSptDataBuilder.HideoutAreaWorkbenchId.Value],
                loadedTsFrom.WatchedIds);
            Assert.Equal(["btrdelivery.json", "item.json"], loadedTsFrom.WatchedConfigs);

            // Safety guard: --out inside --from SPT_Data directory or overwriting --from snapshot exits 2
            var (overlapSnapExit, _, overlapSnapErr) = RunCli("init", tsModDir, "--detect", "--from", snapPath, "--out", snapPath, "--force");
            Assert.Equal(2, overlapSnapExit);
            Assert.Contains("must not overwrite input path", overlapSnapErr, StringComparison.Ordinal);

            var (overlapDirExit, _, overlapDirErr) = RunCli(
                "init", tsModDir, "--detect", "--from", liveDir, "--out", Path.Combine(liveDir, "configs", "evil.watch.jsonc"));
            Assert.Equal(2, overlapDirExit);
            Assert.Contains("must not write inside input SPT_Data directory", overlapDirErr, StringComparison.Ordinal);

            // 3. C# DI + PascalCase HideoutAreas layout (with sentinel NotSet and absent ChristmasTree skipped)
            File.WriteAllText(Path.Combine(csModDir, "MyMod.sln"), "\n", new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(csModDir, "src", "Mod.cs"),
                """
                using SPTarkov.Server.Core.Models.Spt.Config;
                namespace CsMod;
                public sealed class ModConfig;
                public sealed class Loader(RagfairConfig ragfair, ModConfig localCfg)
                {
                    public void Run()
                    {
                        _ = HideoutAreas.Workbench;
                        _ = HideoutAreas.NotSet;
                        _ = HideoutAreas.ChristmasTree;
                    }
                }
                """,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(csModDir, "tests", "ModTests.cs"),
                "public static class ModTests { public static void T() { _ = ConfigTypes.QUEST; } }\n",
                new UTF8Encoding(false));

            var (csExit, _, csErr) = RunCli("init", csModDir, "--detect", "--from", liveDir);
            Assert.Equal(0, csExit);
            Assert.Empty(csErr);

            var loadedCs = WatchProfileLoader.Load(Path.Combine(csModDir, "mod.watch.jsonc"));
            Assert.Equal([Path.Combine(csModDir, "src")], loadedCs.ScanDirs);
            Assert.Empty(loadedCs.WatchedParents);
            Assert.Equal([TestSptDataBuilder.HideoutAreaWorkbenchId.Value], loadedCs.WatchedIds);
            Assert.Equal(["ragfair.json"], loadedCs.WatchedConfigs);

            // 4. Mixed-root layout, root-manifest-with-reference layout, and >4 active subdirs layout all keep ["."]
            File.WriteAllText(Path.Combine(mixedRootDir, "bundles.json"), "{ \"manifest\": [] }\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(mixedRootDir, "src", "Mod.cs"), "namespace Mixed;\n", new UTF8Encoding(false));
            var (mixedExit, _, mixedErr) = RunCli("init", mixedRootDir, "--detect");
            Assert.Equal(0, mixedExit);
            Assert.Empty(mixedErr);
            Assert.Contains("\"scanDirs\": [\".\"]", File.ReadAllText(Path.Combine(mixedRootDir, "mod.watch.jsonc"), Encoding.UTF8), StringComparison.Ordinal);

            File.WriteAllText(
                Path.Combine(rootRefManifestDir, "package.json"),
                $$"""{ "name": "quirky-mod", "customRef": "{{TestSptDataBuilder.WeaponItemId}}" }""",
                new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(rootRefManifestDir, "src", "mod.ts"), "export const ok = true;\n", new UTF8Encoding(false));
            var (quirkyExit, _, quirkyErr) = RunCli("init", rootRefManifestDir, "--detect");
            Assert.Equal(0, quirkyExit);
            Assert.Empty(quirkyErr);
            Assert.Contains("\"scanDirs\": [\".\"]", File.ReadAllText(Path.Combine(rootRefManifestDir, "mod.watch.jsonc"), Encoding.UTF8), StringComparison.Ordinal);

            for (var i = 1; i <= 5; i++)
            {
                var sub = Path.Combine(wideModDir, $"Project{i}");
                Directory.CreateDirectory(sub);
                File.WriteAllText(Path.Combine(sub, "Entry.cs"), $"namespace P{i};\n", new UTF8Encoding(false));
            }

            var (wideExit, _, wideErr) = RunCli("init", wideModDir, "--detect");
            Assert.Equal(0, wideExit);
            Assert.Empty(wideErr);
            Assert.Contains("\"scanDirs\": [\".\"]", File.ReadAllText(Path.Combine(wideModDir, "mod.watch.jsonc"), Encoding.UTF8), StringComparison.Ordinal);

            // 5. .dll-only folder retains ["."] and writes warning to stderr
            File.WriteAllBytes(Path.Combine(dllOnlyDir, "CompiledMod.dll"), [0x4D, 0x5A, 0x90, 0x00]);
            var (dllExit, _, dllErr) = RunCli("init", dllOnlyDir, "--detect");
            Assert.Equal(0, dllExit);
            Assert.Contains("Warning:", dllErr, StringComparison.Ordinal);
            Assert.Contains("1 compiled .dll", dllErr, StringComparison.Ordinal);
            Assert.Contains("\"scanDirs\": [\".\"]", File.ReadAllText(Path.Combine(dllOnlyDir, "mod.watch.jsonc"), Encoding.UTF8), StringComparison.Ordinal);

            // 6. Sibling --out and cross-root (Windows \\?\) --out resolve narrowed scanDirs accurately
            var siblingOut = Path.Combine(tempRoot, "profiles", "ts.watch.jsonc");
            var (sibExit, _, sibErr) = RunCli("init", tsModDir, "--detect", "--out", siblingOut);
            Assert.Equal(0, sibExit);
            Assert.Empty(sibErr);
            var sibText = File.ReadAllText(siblingOut, Encoding.UTF8);
            Assert.Contains("\"scanDirs\": [\"../ts_mod/config\", \"../ts_mod/src\"]", sibText, StringComparison.Ordinal);
            var loadedSib = WatchProfileLoader.Load(siblingOut);
            Assert.Equal([Path.Combine(tsModDir, "config"), Path.Combine(tsModDir, "src")], loadedSib.ScanDirs);

            if (OperatingSystem.IsWindows())
            {
                var crossPath = Path.Combine(tempRoot, "cross_detect", "ts.watch.jsonc");
                var deviceCrossPath = crossPath.StartsWith(@"\\", StringComparison.Ordinal) ? crossPath : @"\\?\" + crossPath;
                var (crossExit, _, crossErr) = RunCli("init", tsModDir, "--detect", "--out", deviceCrossPath);
                Assert.Equal(0, crossExit);
                Assert.Empty(crossErr);
                var loadedCross = WatchProfileLoader.Load(crossPath);
                Assert.Equal([Path.Combine(tsModDir, "config"), Path.Combine(tsModDir, "src")], loadedCross.ScanDirs);
            }

            // 7. init --help lists --detect and --from
            var (helpExit, helpOut, helpErr) = RunCli("init", "--help");
            Assert.Equal(0, helpExit);
            Assert.Empty(helpErr);
            Assert.Contains("--detect", helpOut, StringComparison.Ordinal);
            Assert.Contains("--from", helpOut, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Check_And_Diff_Surface_WatchProfileWarning_On_WatchedIds_IgnoredIds_Overlap_Across_Markdown_Summary_And_Stderr()
    {
        using var builder = new TestSptDataBuilder();
        var sptDir = builder.BuildDefaultDataset();
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_watch_overlap_{Guid.NewGuid():N}");
        var modDir = Path.Combine(tempRoot, "mod");
        Directory.CreateDirectory(Path.Combine(modDir, "src"));

        try
        {
            var csCustomId = "10000000000000000000c501";
            File.WriteAllText(
                Path.Combine(modDir, "src", "Mod.cs"),
                $$"""
                namespace OverlapMod;
                public sealed class CloneSpec
                {
                    public string NewId { get; init; } = "{{csCustomId}}";
                    public string RefKey { get; init; } = "{{TestSptDataBuilder.Dorm206KeyId}}";
                }
                """,
                new UTF8Encoding(false));

            var watchPath = Path.Combine(modDir, "mod.watch.jsonc");
            File.WriteAllText(
                watchPath,
                $$"""
                {
                  "schemaVersion": 2,
                  "scanDirs": ["src"],
                  "watchedIds": ["{{TestSptDataBuilder.TraderPraporId}}", "{{TestSptDataBuilder.Dorm206KeyId}}"],
                  "ignoredIds": ["{{TestSptDataBuilder.Dorm206KeyId.Value.ToUpperInvariant()}}"]
                }
                """,
                new UTF8Encoding(false));

            // 1. `check` without -o writes Markdown to stdout and WatchProfileWarning to stderr
            var (chkExit, chkMd, chkErr) = RunCli("check", sptDir, sptDir, modDir, "--exit-code");
            Assert.Equal(0, chkExit);
            Assert.Contains($"Warning: Watch profile in '{Path.GetFullPath(watchPath)}' lists 1 MongoId(s) in both 'watchedIds' and 'ignoredIds' ({TestSptDataBuilder.Dorm206KeyId})", chkErr, StringComparison.Ordinal);
            Assert.Contains("> **Warning:** Watch profile", chkMd, StringComparison.Ordinal);
            Assert.Contains("Suppressed 1 mod-declared self-ID(s) from `BrokenId` checks.", chkMd, StringComparison.Ordinal);

            // 2. `diff --watch -o` writes clean schema-valid JSON report, WatchProfileWarning in stdout summary, and Warning on stderr
            var outJsonPath = Path.Combine(tempRoot, "out.json");
            var (diffExit, diffSummary, diffErr) = RunCli(
                "diff", sptDir, sptDir, "--watch", watchPath, "--impact-only", "-f", "json", "-o", outJsonPath, "--exit-on-alerts");
            Assert.Equal(0, diffExit);
            Assert.Contains("Watch Profile Warning: Watch profile", diffSummary, StringComparison.Ordinal);
            Assert.Contains("Note: Suppressed 1 mod-declared self-ID(s) from BrokenId checks.", diffSummary, StringComparison.Ordinal);
            Assert.Contains("Warning: Watch profile", diffErr, StringComparison.Ordinal);
            Assert.DoesNotContain("watchProfileWarning", File.ReadAllText(outJsonPath, Encoding.UTF8), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Check_And_Diff_Resolve_Symbolic_QuestTpl_And_CategoryGated_ItemTpl_EndToEnd_And_Fail_Closed_On_Ambiguity()
    {
        using var beforeBuilder = new TestSptDataBuilder();
        using var afterBuilder = new TestSptDataBuilder();
        var beforeDir = beforeBuilder.BuildDefaultDataset();
        var afterDir = afterBuilder.BuildDefaultDataset();

        // Mutate Dorm206KeyId MaxUses in afterDir/database/templates/items.json so ItemTpl.KEY_DORM_ROOM_206 triggers [Modified]
        var afterItemsPath = Path.Combine(afterDir, "database", "templates", "items.json");
        var updatedAfterItems = File.ReadAllText(afterItemsPath, Encoding.UTF8)
            .Replace("\"MaximumNumberOfUsage\": 40", "\"MaximumNumberOfUsage\": 25", StringComparison.Ordinal);
        File.WriteAllText(afterItemsPath, updatedAfterItems, new UTF8Encoding(false));

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_wave2_sym_{Guid.NewGuid():N}");
        var modDir = Path.Combine(tempRoot, "mod");
        Directory.CreateDirectory(Path.Combine(modDir, "src"));

        try
        {
            File.WriteAllText(
                Path.Combine(modDir, "src", "Mod.cs"),
                """
                namespace SymbolicPortMod;
                public static class Mod
                {
                    public static void OnLoad()
                    {
                        _ = ItemTpl.KEY_DORM_ROOM_206;
                        _ = QuestTpl.DEBUT;
                        _ = ItemTpl.MONEY_ROUBLES; // No Money Node in synthetic dataset -> fails closed into Hint
                        _ = QuestTpl.UNKNOWN_QUEST; // 0 matches -> fails closed into Hint
                    }
                }
                """,
                new UTF8Encoding(false));

            var outMdPath = Path.Combine(tempRoot, "check-report.md");
            var (chkExit, chkSummary, chkErr) = RunCli(
                "check", beforeDir, afterDir, modDir, "-o", outMdPath, "--exit-code");

            Assert.Equal(1, chkExit);
            Assert.Empty(chkErr);
            Assert.Contains("2/2 ID(s) verified, 1 alert(s).", chkSummary, StringComparison.Ordinal);
            Assert.Contains("Note: Resolved 2 symbolic SPT reference(s) against snapshots (ItemTpl: 1, QuestTpl: 1).", chkSummary, StringComparison.Ordinal);
            Assert.Contains("2 auto-resolved; 2 unresolved: ItemTpl: 1, QuestTpl: 1", chkSummary, StringComparison.Ordinal);

            var mdText = File.ReadAllText(outMdPath, Encoding.UTF8);
            Assert.Contains($"- **[Modified]** `{TestSptDataBuilder.Dorm206KeyId}`", mdText, StringComparison.Ordinal);
            Assert.Contains("MaxUses: 40 -> 25", mdText, StringComparison.Ordinal);

            // Ignoring Dorm206KeyId via mod.watch.jsonc suppresses the alert and exits 0
            File.WriteAllText(
                Path.Combine(modDir, "mod.watch.jsonc"),
                $$"""
                {
                  "schemaVersion": 2,
                  "scanDirs": ["src"],
                  "ignoredIds": ["{{TestSptDataBuilder.Dorm206KeyId}}"]
                }
                """,
                new UTF8Encoding(false));

            var (ignoredExit, ignoredJson, ignoredErr) = RunCli(
                "check", beforeDir, afterDir, modDir, "-f", "json", "--exit-code");
            Assert.Equal(0, ignoredExit);
            Assert.Empty(ignoredErr);
            using var doc = JsonDocument.Parse(ignoredJson);
            var impactEl = doc.RootElement.GetProperty("impact");
            Assert.Equal(1, impactEl.GetProperty("distinctReferencedIdCount").GetInt32());
            Assert.Equal(1, impactEl.GetProperty("verifiedIdCount").GetInt32());
            Assert.Equal(0, impactEl.GetProperty("alerts").GetArrayLength());
            Assert.Equal(
                TestSptDataBuilder.QuestDebutId.Value,
                impactEl.GetProperty("verifiedIds")[0].GetProperty("id").GetString());
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Check_And_Diff_FailOn_Thresholds_Gate_Action_Review_And_Any_While_Preserving_Bare_Exit_Flag_Defaults()
    {
        using var beforeBuilder = new TestSptDataBuilder();
        using var afterBuilder = new TestSptDataBuilder();
        var beforeDir = beforeBuilder.BuildDefaultDataset();
        var afterDir = afterBuilder.BuildDefaultDataset();

        // Add a brand-new Key item under MechKeyNodeId (triggers NewWatchedDescendant under watchedParents: ["Key"])
        // AND mutate Dorm206KeyId flea price (+5000 RUB, so global Economy has changes and referencing Dorm206KeyId triggers Modified).
        const string newDescendantKeyId = "10000000000000000000f101";
        var afterItemsPath = Path.Combine(afterDir, "database", "templates", "items.json");
        var afterItemsObj = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(afterItemsPath, Encoding.UTF8))!;
        using (var newItemDoc = JsonDocument.Parse($$"""
        {
          "_id": "{{newDescendantKeyId}}",
          "_name": "key_new_wave3",
          "_parent": "{{TestSptDataBuilder.MechKeyNodeId}}",
          "_type": "Item",
          "_props": { "Weight": 0.01, "MaximumNumberOfUsage": 10 }
        }
        """))
        {
            afterItemsObj[newDescendantKeyId] = newItemDoc.RootElement.Clone();
        }

        File.WriteAllText(afterItemsPath, JsonSerializer.Serialize(afterItemsObj), new UTF8Encoding(false));

        var pricesPath = Path.Combine(afterDir, "database", "templates", "prices.json");
        var pricesJson = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(pricesPath, Encoding.UTF8))!;
        pricesJson[TestSptDataBuilder.Dorm206KeyId.Value] += 5000;
        File.WriteAllText(pricesPath, JsonSerializer.Serialize(pricesJson), new UTF8Encoding(false));

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_failon_{Guid.NewGuid():N}");
        var modDir = Path.Combine(tempRoot, "my_mod");
        Directory.CreateDirectory(Path.Combine(modDir, "src"));

        try
        {
            var modCsPath = Path.Combine(modDir, "src", "Mod.cs");
            var watchPath = Path.Combine(modDir, "mod.watch.jsonc");

            // Stage 1: Informational alert ONLY (NewWatchedDescendant via watchedParents: ["Key"], Mod.cs references unchanged WeaponItemId)
            File.WriteAllText(
                modCsPath,
                $"public static class ModRefs {{ public const string Gun = \"{TestSptDataBuilder.WeaponItemId}\"; }}\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                watchPath,
                """
                {
                  "schemaVersion": 2,
                  "scanDirs": ["src"],
                  "watchedParents": ["Key"]
                }
                """,
                new UTF8Encoding(false));

            // Bare --exit-code / --exit-on-alerts retain 'any' default -> exit 1 on NewWatchedDescendant
            Assert.Equal(1, RunCli("check", beforeDir, afterDir, modDir, "--exit-code").ExitCode);
            Assert.Equal(1, RunCli("check", beforeDir, afterDir, modDir, "--exit-on-alerts").ExitCode);
            Assert.Equal(1, RunCli("diff", beforeDir, afterDir, "--watch", watchPath, "--exit-on-alerts").ExitCode);

            // --fail-on any -> exit 1; --fail-on review / action -> exit 0 (including when combined with --exit-code / --exit-on-alerts!)
            Assert.Equal(1, RunCli("check", beforeDir, afterDir, modDir, "--fail-on", "any").ExitCode);
            Assert.Equal(0, RunCli("check", beforeDir, afterDir, modDir, "--fail-on", "review").ExitCode);
            Assert.Equal(0, RunCli("check", beforeDir, afterDir, modDir, "--fail-on=action").ExitCode);
            Assert.Equal(0, RunCli("check", beforeDir, afterDir, modDir, "--exit-code", "--fail-on", "review").ExitCode);
            Assert.Equal(0, RunCli("check", beforeDir, afterDir, modDir, "--exit-on-alerts", "--fail-on", "action").ExitCode);
            Assert.Equal(0, RunCli("diff", beforeDir, afterDir, "--watch", watchPath, "--fail-on", "review").ExitCode);
            Assert.Equal(0, RunCli("diff", beforeDir, afterDir, "--watch", watchPath, "--exit-on-alerts", "--fail-on", "review").ExitCode);

            // Stage 2: Review alert (Modified on Dorm206KeyId) + Informational
            File.WriteAllText(
                modCsPath,
                $"public static class ModRefs {{ public const string Key = \"{TestSptDataBuilder.Dorm206KeyId}\"; }}\n",
                new UTF8Encoding(false));

            Assert.Equal(0, RunCli("check", beforeDir, afterDir, modDir).ExitCode); // No gating flags -> 0
            Assert.Equal(0, RunCli("check", beforeDir, afterDir, modDir, "--fail-on", "action").ExitCode);
            Assert.Equal(0, RunCli("check", beforeDir, afterDir, modDir, "--exit-code", "--fail-on", "ACTION").ExitCode);
            Assert.Equal(1, RunCli("check", beforeDir, afterDir, modDir, "--fail-on", "review").ExitCode);
            Assert.Equal(0, RunCli("diff", beforeDir, afterDir, "--watch", watchPath, "--fail-on", "action").ExitCode);
            Assert.Equal(1, RunCli("diff", beforeDir, afterDir, "--watch", watchPath, "--fail-on", "review").ExitCode);

            // Stage 3: Action Required alert (BrokenId)
            File.WriteAllText(
                modCsPath,
                "public static class ModRefs { public const string Broken = \"10000000000000000000dead\"; }\n",
                new UTF8Encoding(false));

            Assert.Equal(1, RunCli("check", beforeDir, afterDir, modDir, "--fail-on", "action").ExitCode);
            Assert.Equal(1, RunCli("diff", beforeDir, afterDir, "--watch", watchPath, "--fail-on", "action").ExitCode);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void SinglePass_Sarif_And_GitHub_Formats_Enforce_Overlap_Guards_ExcludedOutputFiles_Stdout_Purity_And_Synced_Help()
    {
        using var beforeBuilder = new TestSptDataBuilder();
        using var afterBuilder = new TestSptDataBuilder();
        var beforeDir = beforeBuilder.BuildDefaultDataset();
        var afterDir = afterBuilder.BuildDefaultDataset();

        var pricesPath = Path.Combine(afterDir, "database", "templates", "prices.json");
        var pricesJson = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(pricesPath, Encoding.UTF8))!;
        pricesJson[TestSptDataBuilder.Dorm206KeyId.Value] += 5000;
        File.WriteAllText(pricesPath, JsonSerializer.Serialize(pricesJson), new UTF8Encoding(false));

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_sarif_gh_{Guid.NewGuid():N}");
        var repoRoot = Path.Combine(tempRoot, "repo");
        var modDir = Path.Combine(repoRoot, "packages", "my_mod");
        Directory.CreateDirectory(Path.Combine(modDir, "src"));

        try
        {
            var beforeSnap = Path.Combine(tempRoot, "before.json.gz");
            Assert.Equal(0, RunCli("snapshot", beforeDir, beforeSnap).ExitCode);

            var modCsPath = Path.Combine(modDir, "src", "Mod.cs");
            var watchPath = Path.Combine(modDir, "mod.watch.jsonc");
            File.WriteAllText(
                modCsPath,
                $"public static class ModRefs {{ public const string Key = \"{TestSptDataBuilder.Dorm206KeyId}\"; }}\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                watchPath,
                """
                {
                  "schemaVersion": 2,
                  "scanDirs": ["."],
                  "watchedIds": ["10000000000000000000dead"]
                }
                """,
                new UTF8Encoding(false));

            // 1. Overlap & directory guards on --sarif <path> (all exit 2 before mutating disk)
            var existingDir = Path.Combine(tempRoot, "existing_sarif_dir");
            Directory.CreateDirectory(existingDir);
            Assert.Equal(2, RunCli("check", beforeSnap, afterDir, modDir, "--sarif", existingDir).ExitCode);

            var trailingDir = Path.Combine(tempRoot, "uncreated_sarif_dir") + Path.DirectorySeparatorChar;
            Assert.Equal(2, RunCli("check", beforeSnap, afterDir, modDir, "--sarif", trailingDir).ExitCode);
            Assert.False(Directory.Exists(Path.Combine(tempRoot, "uncreated_sarif_dir")));

            var (overSnapExit, _, overSnapErr) = RunCli("check", beforeSnap, afterDir, modDir, "--sarif", beforeSnap);
            Assert.Equal(2, overSnapExit);
            Assert.Contains("must not overwrite input path", overSnapErr, StringComparison.Ordinal);

            var evilInsideAfter = Path.Combine(afterDir, "configs", "evil.sarif");
            var (overSptExit, _, overSptErr) = RunCli(
                "check", beforeSnap, Path.Combine(afterDir, "database"), modDir, "--sarif", evilInsideAfter);
            Assert.Equal(2, overSptExit);
            Assert.Contains("must not write inside input SPT_Data directory", overSptErr, StringComparison.Ordinal);
            Assert.False(File.Exists(evilInsideAfter));

            var originalWatch = File.ReadAllText(watchPath, Encoding.UTF8);
            var (overAutoWatchExit, _, overAutoWatchErr) = RunCliInDir(
                modDir, "check", beforeSnap, afterDir, "--sarif", "./mod.watch.jsonc");
            Assert.Equal(2, overAutoWatchExit);
            Assert.Contains("must not overwrite input path", overAutoWatchErr, StringComparison.Ordinal);
            Assert.Equal(originalWatch, File.ReadAllText(watchPath, Encoding.UTF8));

            var (overExplicitWatchExit, _, overExplicitWatchErr) = RunCli(
                "diff", beforeSnap, afterDir, "--watch", watchPath, "--sarif", watchPath);
            Assert.Equal(2, overExplicitWatchExit);
            Assert.Contains("must not overwrite input path", overExplicitWatchErr, StringComparison.Ordinal);

            var sameOutAndSarif = Path.Combine(tempRoot, "collision.sarif");
            var (sameOutExit, _, sameOutErr) = RunCliInDir(
                tempRoot, "check", beforeSnap, afterDir, modDir, "-o", "./collision.sarif", "--sarif", sameOutAndSarif);
            Assert.Equal(2, sameOutExit);
            Assert.Contains("--out", sameOutErr, StringComparison.Ordinal);
            Assert.False(File.Exists(sameOutAndSarif));

            // 2. ExcludedOutputFiles on --sarif prevents stale non-SARIF .json target from self-poisoning the scan,
            //    and raw stdout (-f json|github|markdown|sarif without -o) stays 100% pure!
            var inModSarifJson = Path.Combine(modDir, "ci-sidecar.json");
            File.WriteAllText(
                inModSarifJson,
                "{ \"stalePoison\": \"10000000000000000000beef\" }\n",
                new UTF8Encoding(false));

            // 2a. -f json --sarif (from repoRoot on ./packages/my_mod): pure v2 JSON on stdout + monorepo-relative %SRCROOT% URIs in SARIF!
            var (jsonSidecarExit, rawJsonStdout, jsonSidecarErr) = RunCliInDir(
                repoRoot,
                "check",
                beforeSnap,
                afterDir,
                "./packages/my_mod",
                "-f",
                "json",
                "--sarif",
                inModSarifJson,
                "--fail-on",
                "action");
            Assert.Equal(1, jsonSidecarExit); // watchedIds has BrokenId 1000...dead
            Assert.Empty(jsonSidecarErr);
            Assert.DoesNotContain("Wrote", rawJsonStdout, StringComparison.Ordinal);

            using (var v2Doc = JsonDocument.Parse(rawJsonStdout))
            {
                var alertsEl = v2Doc.RootElement.GetProperty("impact").GetProperty("alerts");
                // Exactly 2 alerts (1000...dead BrokenId + Dorm206KeyId Modified); 1000...beef from stale ci-sidecar.json was excluded!
                Assert.Equal(2, alertsEl.GetArrayLength());
            }

            using (var sarifDoc = JsonDocument.Parse(File.ReadAllText(inModSarifJson, Encoding.UTF8)))
            {
                var results = sarifDoc.RootElement.GetProperty("runs")[0].GetProperty("results");
                Assert.Equal(2, results.GetArrayLength());

                // Alert 0: BrokenId from mod.watch.jsonc -> line 1 fallback & repoRoot-relative URI
                var loc0 = results[0].GetProperty("locations")[0].GetProperty("physicalLocation");
                Assert.Equal("packages/my_mod/mod.watch.jsonc", loc0.GetProperty("artifactLocation").GetProperty("uri").GetString());
                Assert.Equal("%SRCROOT%", loc0.GetProperty("artifactLocation").GetProperty("uriBaseId").GetString());
                Assert.Equal(1, loc0.GetProperty("region").GetProperty("startLine").GetInt32());

                // Alert 1: Modified from src/Mod.cs -> line 1 & repoRoot-relative URI
                var loc1 = results[1].GetProperty("locations")[0].GetProperty("physicalLocation");
                Assert.Equal("packages/my_mod/src/Mod.cs", loc1.GetProperty("artifactLocation").GetProperty("uri").GetString());
                Assert.Equal(1, loc1.GetProperty("region").GetProperty("startLine").GetInt32());
            }

            // 2b. -f github --sarif without -o: pure ::error / ::warning lines on stdout (zero sidecar receipt!)
            //     Also re-scans modDir while ci-sidecar.json exists on disk, verifying zero self-poisoning!
            var secondSarifPath = Path.Combine(tempRoot, "out", "results.sarif");
            var (ghExit, ghStdout, ghErr) = RunCliInDir(
                repoRoot,
                "check",
                beforeSnap,
                afterDir,
                "./packages/my_mod",
                "-f",
                "github",
                "--sarif",
                secondSarifPath,
                "--fail-on",
                "review");
            Assert.Equal(1, ghExit);
            Assert.Empty(ghErr);
            Assert.DoesNotContain("Wrote", ghStdout, StringComparison.Ordinal);
            var ghLines = ghStdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, ghLines.Length);
            Assert.StartsWith("::error file=packages/my_mod/mod.watch.jsonc,line=1,title=SDD002 BrokenId", ghLines[0], StringComparison.Ordinal);
            Assert.StartsWith("::warning file=packages/my_mod/src/Mod.cs,line=1,title=SDD004 Modified", ghLines[1], StringComparison.Ordinal);
            Assert.True(File.Exists(secondSarifPath));

            // 2c. -f sarif directly to stdout matches sidecar SARIF output
            var (directSarifExit, directSarifStdout, directSarifErr) = RunCliInDir(
                repoRoot,
                "check",
                beforeSnap,
                afterDir,
                "./packages/my_mod",
                "-f",
                "sarif");
            Assert.Equal(0, directSarifExit); // No exit gate passed -> 0
            Assert.Empty(directSarifErr);
            Assert.Equal(File.ReadAllText(secondSarifPath, Encoding.UTF8), directSarifStdout);

            // 2d. -o summary mode WITH --sarif prints both primary report and SARIF sidecar receipts
            var mdOutPath = Path.Combine(tempRoot, "summary-report.md");
            var sidecarOutPath = Path.Combine(tempRoot, "summary-sidecar.sarif");
            var (sumExit, sumStdout, sumErr) = RunCli(
                "check", beforeSnap, afterDir, modDir, "-o", mdOutPath, "--sarif", sidecarOutPath);
            Assert.Equal(0, sumExit);
            Assert.Empty(sumErr);
            Assert.Contains(mdOutPath, sumStdout, StringComparison.Ordinal);
            Assert.Contains(sidecarOutPath, sumStdout, StringComparison.Ordinal);
            Assert.Contains("SARIF 2.1.0", sumStdout, StringComparison.Ordinal);

            // 3. Synced check --help and diff --help include all CI flags and full section list
            var (chkHelpExit, chkHelpOut, chkHelpErr) = RunCli("check", "--help");
            Assert.Equal(0, chkHelpExit);
            Assert.Empty(chkHelpErr);
            Assert.Contains("sarif", chkHelpOut, StringComparison.Ordinal);
            Assert.Contains("github", chkHelpOut, StringComparison.Ordinal);
            Assert.Contains("--sarif", chkHelpOut, StringComparison.Ordinal);
            Assert.Contains("--fail-on", chkHelpOut, StringComparison.Ordinal);
            Assert.Contains("--impact-only", chkHelpOut, StringComparison.Ordinal);
            Assert.Contains("--exit-on-alerts", chkHelpOut, StringComparison.Ordinal);
            Assert.Contains("impact,items,economy,configs,locations,quests,traders,hideout,globals,bots", chkHelpOut, StringComparison.Ordinal);

            var (diffHelpExit, diffHelpOut, diffHelpErr) = RunCli("diff", "--help");
            Assert.Equal(0, diffHelpExit);
            Assert.Empty(diffHelpErr);
            Assert.Contains("sarif", diffHelpOut, StringComparison.Ordinal);
            Assert.Contains("github", diffHelpOut, StringComparison.Ordinal);
            Assert.Contains("--sarif", diffHelpOut, StringComparison.Ordinal);
            Assert.Contains("--fail-on", diffHelpOut, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void ContainsSnapshotCatalogId_Matches_ImpactAnalyzer_Catalog_Oracle_Across_All_Domains_And_Stripped_Config_Ephemeral_Ids()
    {
        using var builder = new TestSptDataBuilder();
        var sptDir = builder.BuildDefaultDataset();

        var suitOfferHexId = TestSptDataBuilder.Id(0x9a1);
        var praporSuitsPath = Path.Combine(sptDir, "database", "traders", TestSptDataBuilder.TraderPraporId.Value, "suits.json");
        var updatedSuitsJson = File.ReadAllText(praporSuitsPath, Encoding.UTF8)
            .Replace("\"suit_offer_1\"", $"\"{suitOfferHexId}\"", StringComparison.Ordinal);
        File.WriteAllText(praporSuitsPath, updatedSuitsJson, new UTF8Encoding(false));

        var ephemeralGiftItemId = TestSptDataBuilder.Id(0x9a2);
        var realGiftItemTplId = TestSptDataBuilder.Id(0x9a3);
        File.WriteAllText(
            Path.Combine(sptDir, "configs", "gifts.json"),
            $$"""
            {
              "gifts": {
                "StarterGift": {
                  "items": [
                    {
                      "_id": "{{ephemeralGiftItemId}}",
                      "_tpl": "{{realGiftItemTplId}}"
                    }
                  ]
                }
              }
            }
            """,
            new UTF8Encoding(false));

        var baseSnapshot = SptDataLoader.LoadFromDirectory(sptDir);
        var questVarHexId = TestSptDataBuilder.Id(0x9a4);
        var questVarCondId = TestSptDataBuilder.Id(0x9a5);
        var debutQuest = baseSnapshot.Quests[TestSptDataBuilder.QuestDebutId];
        using var emptyQuestObj = JsonDocument.Parse("{}");
        var snapshot = baseSnapshot with
        {
            Quests = new SortedDictionary<MongoId, QuestEntry>(baseSnapshot.Quests.ToDictionary())
            {
                [debutQuest.Id] = debutQuest with
                {
                    Conditions = debutQuest.Conditions with
                    {
                        AvailableForStart =
                        [
                            .. debutQuest.Conditions.AvailableForStart,
                            new QuestCondition(
                                questVarCondId.Value,
                                "GlobalVariableValue",
                                [questVarHexId.Value],
                                1,
                                ">=",
                                null,
                                [],
                                [],
                                emptyQuestObj.RootElement.Clone()),
                        ],
                    },
                },
            },
        };

        Assert.Throws<ArgumentNullException>(() => ImpactAnalyzer.ContainsSnapshotCatalogId(null!, TestSptDataBuilder.Dorm206KeyId));

        MongoId[] expectedPresent =
        [
            TestSptDataBuilder.RootNodeId,                 // Node
            TestSptDataBuilder.Dorm206KeyId,               // Item
            TestSptDataBuilder.Id(0x90),                   // ItemSlot (Grids._id)
            TestSptDataBuilder.ProtoBaseId,                // ItemPrototype (Item._proto)
            TestSptDataBuilder.CustProtoId,                // ItemPrototype (Customization._proto)
            TestSptDataBuilder.CustomizationRootNodeId,    // CustomizationNode
            TestSptDataBuilder.StandaloneCustShirtId,      // Customization
            TestSptDataBuilder.SuitUsecId,                 // Suit (suiteId)
            suitOfferHexId,                                // Suit (24-hex offer _id)
            TestSptDataBuilder.HbRootCatId,                // HandbookCategory
            TestSptDataBuilder.ShorelineBaseId,            // Location (base._Id)
            TestSptDataBuilder.TraderPraporId,             // Trader
            TestSptDataBuilder.QuestDebutId,               // Quest
            TestSptDataBuilder.StoryChapterTourId,         // StoryChapter
            TestSptDataBuilder.Id(0xe1),                   // QuestCondition
            questVarHexId,                                 // QuestVariable
            TestSptDataBuilder.HideoutAreaWorkbenchId,     // HideoutArea
            TestSptDataBuilder.HideoutRecipeRifleId,       // HideoutRecipe (crafting)
            TestSptDataBuilder.HideoutScavRecipeId,        // HideoutRecipe (scav case)
            TestSptDataBuilder.HideoutCustomisationFloorId,// HideoutCustomisation (global)
            TestSptDataBuilder.HideoutCustomisationSlotId, // HideoutCustomisation (slot)
            TestSptDataBuilder.GlobalWeaponPresetId,       // ItemPreset
            TestSptDataBuilder.ConfigBannedItemId,         // Config (value)
            TestSptDataBuilder.ConfigReferencedCustId,     // Config (property key) + Customization
            realGiftItemTplId,                             // Config (canonicalized gifts.json _tpl)
        ];

        MongoId[] expectedAbsent =
        [
            TestSptDataBuilder.UnreferencedCustId,         // Orphan locale-only ID
            TestSptDataBuilder.IgnoredBearSuitId,          // Skipped bearsuits.json/usecsuits.json ID
            ephemeralGiftItemId,                           // Stripped ephemeral gifts.json _id
            TestSptDataBuilder.Id(0xdead),                 // Unknown synthetic MongoId
        ];

        foreach (var id in expectedPresent)
        {
            Assert.True(ImpactAnalyzer.ContainsSnapshotCatalogId(snapshot, id), $"Expected '{id}' to be present in snapshot catalog.");
            AssertOracleParity(snapshot, id, expectedPresent: true);
        }

        foreach (var id in expectedAbsent)
        {
            Assert.False(ImpactAnalyzer.ContainsSnapshotCatalogId(snapshot, id), $"Expected '{id}' to be absent from snapshot catalog.");
            AssertOracleParity(snapshot, id, expectedPresent: false);
        }

        static void AssertOracleParity(SptDataDiff.Core.Models.SptSnapshot snap, MongoId probeId, bool expectedPresent)
        {
            var profile = new WatchProfile(
                SchemaVersion: 2,
                ScanDirs: [],
                ExcludeDirs: null,
                WatchedParents: [],
                WatchedIds: [probeId.Value],
                WatchedProps: [],
                WatchedConfigs: []);
            var report = SptDiffEngine.Diff(
                snap,
                snap,
                new DiffOptions { ImpactOnly = true, WatchProfile = profile });
            var hasBrokenAlert = report.Impact!.Alerts.Any(a => a.Kind == ImpactAlertKind.BrokenId && a.Target == probeId.Value);
            Assert.Equal(!expectedPresent, hasBrokenAlert);
        }
    }

    [Fact]
    public void Init_Detect_SingleScan_Seeds_QuestTpl_And_ItemTpl_Emits_Commented_From_IgnoredIds_Prints_Summary_And_Syncs_Help()
    {
        using var builder = new TestSptDataBuilder();
        var liveDir = builder.BuildDefaultDataset();

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_wave4_init_{Guid.NewGuid():N}");
        var modDir = Path.Combine(tempRoot, "wave4_mod");
        var rootSymManifestDir = Path.Combine(tempRoot, "root_sym_manifest_mod");
        var lateRootFileDir = Path.Combine(tempRoot, "late_root_file_mod");

        Directory.CreateDirectory(Path.Combine(modDir, "config"));
        Directory.CreateDirectory(Path.Combine(modDir, "db"));
        Directory.CreateDirectory(Path.Combine(modDir, "scripts"));
        Directory.CreateDirectory(Path.Combine(modDir, "src", "core"));
        Directory.CreateDirectory(Path.Combine(modDir, "types"));
        Directory.CreateDirectory(Path.Combine(modDir, "empty_dir"));
        Directory.CreateDirectory(Path.Combine(rootSymManifestDir, "src"));

        try
        {
            var snapPath = Path.Combine(tempRoot, "baseline.json.gz");
            var (snapExit, _, snapErr) = RunCli("snapshot", liveDir, snapPath);
            Assert.Equal(0, snapExit);
            Assert.Empty(snapErr);

            var csSelfId = "10000000000000000000cafe";
            var jsonSelfId = "10000000000000000000c0de";
            var customCandidateA = "10000000000000000000beef";
            var customCandidateB = "10000000000000000000dead";

            // Root ESM manifests without refs + stub-only types/ + 4 active subdirs (config, db, scripts, src)
            File.WriteAllText(Path.Combine(modDir, "package.json"), "{ \"name\": \"wave4-mod\", \"type\": \"module\" }\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(modDir, "eslint.config.mjs"), "export default [];\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(modDir, "types", "sdk.d.mts"), "export declare const IgnoredStub = '10000000000000000000aaaa';\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(modDir, "config", "settings.toml"), "# comment\nenabled = true\n", new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(modDir, "db", "custom_item.json"),
                $$"""
                {
                  "_id": "{{jsonSelfId}}",
                  "_type": "Item",
                  "_parent": "{{TestSptDataBuilder.KeyNodeId}}",
                  "_proto": "{{TestSptDataBuilder.ProtoBaseId}}",
                  "_props": {}
                }
                """,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(modDir, "scripts", "entry.mts"),
                $$"""
                export function load(): void {
                    const parent = BaseClasses.KEY;
                    const trader = Traders.PRAPOR;
                    const area = HideoutAreas.WORKBENCH;
                    const quest = QuestTpl.DEBUT;
                    const item = ItemTpl.KEY_DORM_ROOM_206_KEY;
                    const unknownQuest = QuestTpl.NONEXISTENT_QUEST_XYZ;
                    const unknownItem = ItemTpl.KEY_NONEXISTENT_KEY_XYZ;
                    const cfg = ConfigTypes.ITEM;
                    const customB = "{{customCandidateB}}";
                }
                """,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(modDir, "src", "core", "Loader.cs"),
                $$"""
                namespace Wave4Mod;
                public sealed class Loader
                {
                    public string NewId { get; init; } = "{{csSelfId}}";
                    public const string SlotRef = "{{TestSptDataBuilder.Id(0x90)}}";
                    public const string CondRef = "{{TestSptDataBuilder.Id(0xe1)}}";
                    public const string ConfigRef = "{{TestSptDataBuilder.ConfigBannedItemId}}";
                    public const string CustomA = "{{customCandidateA}}";
                }
                """,
                new UTF8Encoding(false));

            // 1. `init --detect` without `--from`: narrows 4 active subdirs, prints Detected summary, keeps watchedIds & ignoredIds empty
            var (detExit, detOut, detErr) = RunCli("init", modDir, "--detect");
            Assert.Equal(0, detExit);
            Assert.Empty(detErr);
            Assert.Contains("Created watch profile (schemaVersion: 2)", detOut, StringComparison.Ordinal);
            Assert.Contains("Detected:", detOut, StringComparison.Ordinal);
            Assert.Contains("4 scanDir(s) (config, db, scripts, src)", detOut, StringComparison.Ordinal);
            Assert.Contains("1 watchedParent(s)", detOut, StringComparison.Ordinal);
            Assert.Contains("0 watchedId(s)", detOut, StringComparison.Ordinal);
            Assert.Contains("1 watchedConfig(s)", detOut, StringComparison.Ordinal);

            var watchPath = Path.Combine(modDir, "mod.watch.jsonc");
            var noFromText = File.ReadAllText(watchPath, Encoding.UTF8);
            Assert.Contains("\"scanDirs\": [\"config\", \"db\", \"scripts\", \"src\"]", noFromText, StringComparison.Ordinal);
            Assert.Contains("\"watchedIds\": [],\n", noFromText, StringComparison.Ordinal);
            Assert.Contains("\"ignoredIds\": [],\n", noFromText, StringComparison.Ordinal);

            // 2. `init --detect --from <snap>` seeds QuestTpl + ItemTpl + Traders + HideoutAreas watchedIds (with GetQuestName 'Debut' comment)
            //    and emits commented ignoredIds candidates ONLY for unrecognized non-ModDeclaredIds literals
            var (fromExit, fromOut, fromErr) = RunCli("init", modDir, "--detect", "--from", snapPath, "--force");
            Assert.Equal(0, fromExit);
            Assert.Empty(fromErr);
            Assert.Contains("Detected:", fromOut, StringComparison.Ordinal);
            Assert.Contains("4 watchedId(s)", fromOut, StringComparison.Ordinal);
            Assert.Contains("2 commented ignoredIds candidate(s)", fromOut, StringComparison.Ordinal);
            Assert.Contains("Note:", fromOut, StringComparison.Ordinal);

            var fromText = File.ReadAllText(watchPath, Encoding.UTF8);
            Assert.DoesNotContain("\r\n", fromText, StringComparison.Ordinal);
            Assert.Contains($"\"{TestSptDataBuilder.Dorm206KeyId}\", // Dorm room 206 key\n", fromText, StringComparison.Ordinal);
            Assert.Contains($"\"{TestSptDataBuilder.TraderPraporId}\", // Prapor\n", fromText, StringComparison.Ordinal);
            Assert.Contains($"\"{TestSptDataBuilder.QuestDebutId}\", // Debut\n", fromText, StringComparison.Ordinal);
            Assert.DoesNotContain("Debut Upper", fromText, StringComparison.Ordinal);
            Assert.Contains($"\"{TestSptDataBuilder.HideoutAreaWorkbenchId}\" // Workbench\n", fromText, StringComparison.Ordinal);

            // Commented ignoredIds candidates include customCandidateA & customCandidateB with file:line provenance,
            // while excluding ModDeclaredIds (csSelfId, jsonSelfId) and catalog-recognized slot/proto/condition/config IDs
            Assert.Contains($"    // \"{customCandidateA}\", // ", fromText, StringComparison.Ordinal);
            Assert.Contains("src/core/Loader.cs:8", fromText, StringComparison.Ordinal);
            Assert.Contains($"    // \"{customCandidateB}\" // ", fromText, StringComparison.Ordinal);
            Assert.Contains("scripts/entry.mts:10", fromText, StringComparison.Ordinal);
            Assert.DoesNotContain(csSelfId, fromText, StringComparison.Ordinal);
            Assert.DoesNotContain(jsonSelfId, fromText, StringComparison.Ordinal);
            Assert.DoesNotContain(TestSptDataBuilder.Id(0x90).Value, fromText, StringComparison.Ordinal);
            Assert.DoesNotContain(TestSptDataBuilder.ProtoBaseId.Value, fromText, StringComparison.Ordinal);
            Assert.DoesNotContain(TestSptDataBuilder.Id(0xe1).Value, fromText, StringComparison.Ordinal);
            Assert.DoesNotContain(TestSptDataBuilder.ConfigBannedItemId.Value, fromText, StringComparison.Ordinal);

            // Strict JSONC parse (no trailing commas) + WatchProfileLoader verify 0 active ignoredIds
            using (var strictDoc = JsonDocument.Parse(fromText, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = false,
            }))
            {
                Assert.Equal(0, strictDoc.RootElement.GetProperty("ignoredIds").GetArrayLength());
            }

            var loadedFrom = WatchProfileLoader.Load(watchPath);
            Assert.Equal(
                [
                    TestSptDataBuilder.Dorm206KeyId.Value,
                    TestSptDataBuilder.TraderPraporId.Value,
                    TestSptDataBuilder.QuestDebutId.Value,
                    TestSptDataBuilder.HideoutAreaWorkbenchId.Value,
                ],
                loadedFrom.WatchedIds);
            Assert.Empty(loadedFrom.IgnoredIds ?? []);

            // Running check before uncommenting still alerts on customCandidateA/B (exit 1); uncommenting both yields exit 0
            var (chkBeforeUncomment, _, chkBeforeErr) = RunCli("check", snapPath, snapPath, modDir, "--exit-code");
            Assert.Equal(1, chkBeforeUncomment);
            Assert.Empty(chkBeforeErr);

            var uncommentedText = fromText
                .Replace($"    // \"{customCandidateA}\",", $"    \"{customCandidateA}\",", StringComparison.Ordinal)
                .Replace($"    // \"{customCandidateB}\"", $"    \"{customCandidateB}\"", StringComparison.Ordinal);
            File.WriteAllText(watchPath, uncommentedText, new UTF8Encoding(false));

            var (chkAfterUncomment, _, chkAfterErr) = RunCli("check", snapPath, snapPath, modDir, "--exit-code");
            Assert.Equal(0, chkAfterUncomment);
            Assert.Empty(chkAfterErr);

            // 3. Root manifest with symbolic reference keeps ["."]; non-manifest root file sorting after 4 subdirs keeps ["."]
            File.WriteAllText(Path.Combine(rootSymManifestDir, "packageBuild.ts"), "const x = ConfigTypes.LOOT;\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(rootSymManifestDir, "src", "mod.ts"), "export const ok = 1;\n", new UTF8Encoding(false));
            var (rootSymExit, _, rootSymErr) = RunCli("init", rootSymManifestDir, "--detect");
            Assert.Equal(0, rootSymExit);
            Assert.Empty(rootSymErr);
            Assert.Contains("\"scanDirs\": [\".\"]", File.ReadAllText(Path.Combine(rootSymManifestDir, "mod.watch.jsonc"), Encoding.UTF8), StringComparison.Ordinal);

            foreach (var sub in new[] { "a_dir", "b_dir", "c_dir", "d_dir" })
            {
                var p = Path.Combine(lateRootFileDir, sub);
                Directory.CreateDirectory(p);
                File.WriteAllText(Path.Combine(p, "f.cs"), "namespace N;\n", new UTF8Encoding(false));
            }

            File.WriteAllText(Path.Combine(lateRootFileDir, "z_non_manifest.ini"), "enabled = true\n", new UTF8Encoding(false));
            var (lateExit, _, lateErr) = RunCli("init", lateRootFileDir, "--detect");
            Assert.Equal(0, lateExit);
            Assert.Empty(lateErr);
            Assert.Contains("\"scanDirs\": [\".\"]", File.ReadAllText(Path.Combine(lateRootFileDir, "mod.watch.jsonc"), Encoding.UTF8), StringComparison.Ordinal);

            // 4. Cross-drive (Windows \\?\) --out with 4 narrowed subdirs
            if (OperatingSystem.IsWindows())
            {
                var crossOut = Path.Combine(tempRoot, "cross_wave4", "mod.watch.jsonc");
                var deviceCrossOut = crossOut.StartsWith(@"\\", StringComparison.Ordinal) ? crossOut : @"\\?\" + crossOut;
                var (crossExit, _, crossErr) = RunCli("init", modDir, "--detect", "--out", deviceCrossOut);
                Assert.Equal(0, crossExit);
                Assert.Empty(crossErr);
                var loadedCross = WatchProfileLoader.Load(crossOut);
                Assert.Equal(
                    [
                        Path.Combine(modDir, "config"),
                        Path.Combine(modDir, "db"),
                        Path.Combine(modDir, "scripts"),
                        Path.Combine(modDir, "src"),
                    ],
                    loadedCross.ScanDirs);
            }

            // 5. Synced `init --help` documents QuestTpl.*, ItemTpl.*, and commented ignoredIds
            var (helpExit, helpOut, helpErr) = RunCli("init", "--help");
            Assert.Equal(0, helpExit);
            Assert.Empty(helpErr);
            Assert.Contains("QuestTpl.*", helpOut, StringComparison.Ordinal);
            Assert.Contains("ItemTpl.*", helpOut, StringComparison.Ordinal);
            Assert.Contains("ignoredIds", helpOut, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Init_Detect_From_Seeds_Spt50_Traders_And_Recognizes_QuestVariable_Ids_Without_IgnoredIds_Noise()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_init_spt50_{Guid.NewGuid():N}");
        var modDir = Path.Combine(tempRoot, "mod");
        var srcDir = Path.Combine(modDir, "src");
        Directory.CreateDirectory(srcDir);

        try
        {
            using var builder = new TestSptDataBuilder();
            var baseSnap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());
            var debut = baseSnap.Quests[TestSptDataBuilder.QuestDebutId];

            var storylineId = MongoId.Parse("100000000000000000009301");
            var traderStoryId = MongoId.Parse("100000000000000000009302");
            var kermanId = MongoId.Parse("100000000000000000009303");
            var scientistId = MongoId.Parse("100000000000000000009304");
            var questVarId = MongoId.Parse("100000000000000000009310");
            var condId = MongoId.Parse("100000000000000000009311");

            static TraderEntry MakeTrader(MongoId id, string baseNickname) =>
                new(
                    id,
                    new TraderBaseInfo(
                        baseNickname,
                        "RUB",
                        false,
                        true,
                        true,
                        new TraderItemFilter([], []),
                        new TraderItemFilter([], []),
                        [],
                        null,
                        null),
                    [],
                    [],
                    []);

            using var emptyObj = JsonDocument.Parse("{}");
            var varCond = new QuestCondition(
                condId.Value,
                "GlobalVariableValue",
                [questVarId.Value],
                1,
                ">=",
                null,
                [],
                [],
                emptyObj.RootElement.Clone());

            var snap = baseSnap with
            {
                Traders = new SortedDictionary<MongoId, TraderEntry>(baseSnap.Traders.ToDictionary())
                {
                    [storylineId] = MakeTrader(storylineId, "trader_player"),
                    [traderStoryId] = MakeTrader(traderStoryId, "trader_story"),
                    [kermanId] = MakeTrader(kermanId, "trader_kerman"),
                    [scientistId] = MakeTrader(scientistId, "trader_scientist"),
                },
                Locales = new Dictionary<string, string>(baseSnap.Locales, StringComparer.Ordinal)
                {
                    // Mirror live SPT 5.0: STORYLINE (trader_player) and trader_story have no en.json Nickname entries.
                    [$"{kermanId} Nickname"] = "Mr. Kerman",
                    [$"{scientistId} Nickname"] = "Survivor",
                },
                Quests = new SortedDictionary<MongoId, QuestEntry>(baseSnap.Quests.ToDictionary())
                {
                    [debut.Id] = debut with
                    {
                        Conditions = debut.Conditions with
                        {
                            AvailableForStart = [.. debut.Conditions.AvailableForStart, varCond],
                        },
                    },
                },
            };

            var snapPath = Path.Combine(tempRoot, "spt50.json.gz");
            SptDataDiff.Core.Serialization.SnapshotCodec.Save(snap, snapPath);

            File.WriteAllText(
                Path.Combine(srcDir, "StoryMod.cs"),
                $$"""
                using SPTarkov.Server.Core.Models.Enums;

                namespace StoryMod;

                public static class Hooks
                {
                    public const string GateVar = "{{questVarId}}";

                    public static void Init()
                    {
                        _ = Traders.STORYLINE;
                        _ = Traders.KERMAN;
                        _ = Traders.SCIENTIST;
                    }
                }
                """,
                new UTF8Encoding(false));

            var (exitCode, stdout, stderr) = RunCli("init", modDir, "--detect", "--from", snapPath);
            Assert.Equal(0, exitCode);
            Assert.Empty(stderr);
            Assert.Contains("3 watchedId(s)", stdout, StringComparison.Ordinal);
            Assert.Contains("0 commented ignoredIds candidate(s)", stdout, StringComparison.Ordinal);

            var watchPath = Path.Combine(modDir, "mod.watch.jsonc");
            var text = File.ReadAllText(watchPath, Encoding.UTF8);
            Assert.Contains($"\"{storylineId}\", // trader_player", text, StringComparison.Ordinal);
            Assert.Contains($"\"{kermanId}\", // Mr. Kerman", text, StringComparison.Ordinal);
            Assert.Contains($"\"{scientistId}\" // Survivor", text, StringComparison.Ordinal);
            Assert.DoesNotContain(traderStoryId.Value, text, StringComparison.Ordinal);
            Assert.DoesNotContain(questVarId.Value, text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }


    private static void CopyDirRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destinationDir, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            CopyDirRecursive(subDir, Path.Combine(destinationDir, Path.GetFileName(subDir)));
        }
    }

    private static (int ExitCode, string Stdout, string Stderr) RunCli(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = Program.Run(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private static (int ExitCode, string Stdout, string Stderr) RunCliInDir(string workingDirectory, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = Program.Run(args, stdout, stderr, workingDirectory);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }
}
