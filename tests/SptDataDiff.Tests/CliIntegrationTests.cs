using System.Text;
using System.Text.Json;
using SptDataDiff.Cli;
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
            Assert.Contains("schemaVersion: 1", snapOut1, StringComparison.Ordinal);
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
            Assert.Equal(1, jsonDoc.RootElement.GetProperty("schemaVersion").GetInt32());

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
    public void Invalid_Cli_Arguments_Or_Missing_Paths_Exit_Two_With_Stderr_Message(params string[] args)
    {
        var (exitCode, stdout, stderr) = RunCli(args);

        Assert.Equal(2, exitCode);
        Assert.Empty(stdout);
        Assert.NotEmpty(stderr);
    }

    [Fact]
    public void Diff_With_Partial_SchemaVersion1_Snapshot_Exits_Two_With_Stderr_Message()
    {
        using var builder = new TestSptDataBuilder();
        var liveDir = builder.BuildDefaultDataset();
        var partialSnapPath = Path.Combine(builder.RootDirectory, "partial.json.gz");

        using (var fs = File.Create(partialSnapPath))
        using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest))
        {
            gz.Write(Encoding.UTF8.GetBytes("{\"schemaVersion\":1}"));
        }

        var (exitCode, stdout, stderr) = RunCli("diff", partialSnapPath, liveDir);

        Assert.Equal(2, exitCode);
        Assert.Empty(stdout);
        Assert.Contains("Error:", stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("snapshot", "--help")]
    [InlineData("diff", "--help")]
    public void Subcommand_Help_Exits_Zero(params string[] args)
    {
        var (exitCode, stdout, stderr) = RunCli(args);

        Assert.Equal(0, exitCode);
        Assert.Empty(stderr);
        Assert.Contains("Usage:", stdout, StringComparison.Ordinal);
    }

    private static (int ExitCode, string Stdout, string Stderr) RunCli(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = Program.Run(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }
}
