using System.Text;
using System.Text.Json;
using SptDataDiff.Cli;
using SptDataDiff.Core.Impact;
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

            // 5. snap <-> snap with --format json --out report.json --exit-code -> 0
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
            Assert.Empty(s2sOut);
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

            // 5. Cross-drive error on Windows exits 2 without touching target drive
            if (OperatingSystem.IsWindows())
            {
                var currentRoot = Path.GetPathRoot(modDir);
                var otherDriveRoot = string.Equals(currentRoot, "Z:\\", StringComparison.OrdinalIgnoreCase)
                    ? "Y:\\"
                    : "Z:\\";
                var crossDriveOut = Path.Combine(otherDriveRoot, "spt_cross_drive_test", "mod.watch.jsonc");

                var (crossExit, crossStdout, crossStderr) = RunCliInDir(tempRoot, "init", modDir, "--out", crossDriveOut);
                Assert.Equal(2, crossExit);
                Assert.Empty(crossStdout);
                Assert.Contains("different roots", crossStderr, StringComparison.Ordinal);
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
            var (okExit, _, okErr) = RunCli("diff", canonicalDir, installRoot, "--out", safeModReportOut);
            Assert.Equal(0, okExit);
            Assert.Empty(okErr);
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
