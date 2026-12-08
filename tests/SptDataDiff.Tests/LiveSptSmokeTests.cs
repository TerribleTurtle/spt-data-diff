using System.Diagnostics;
using System.Globalization;
using System.Text;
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

    [Fact]
    public void Live_Spt416_To_Spt50_CrossVersion_Snapshots_Under_10MB_ByteIdentical_Json_Parity_FullMarkdown_And_SchemaValid()
    {
        var repoRoot = GetRepoRoot();
        var spt416Dir = ResolveLiveSptDataDir(repoRoot);
        var spt50Dir = ResolveLiveSpt50DataDir(repoRoot);
        if (spt416Dir is null || spt50Dir is null)
        {
            return;
        }

        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(Path.GetFullPath(spt416Dir), Path.GetFullPath(spt50Dir), comparison))
        {
            return;
        }

        const long MaxSnapshotBytes = 10L * 1024L * 1024L;
        var tempSnap416 = Path.Combine(Path.GetTempPath(), $"spt416_xver_{Guid.NewGuid():N}.json.gz");
        var tempSnap50 = Path.Combine(Path.GetTempPath(), $"spt50_xver_{Guid.NewGuid():N}.json.gz");
        var tempReportJson = Path.Combine(Path.GetTempPath(), $"spt_416_50_report_{Guid.NewGuid():N}.json");
        var tempModDir = Path.Combine(Path.GetTempPath(), $"spt_416_50_mod_{Guid.NewGuid():N}");
        var tempSmartInitDir = Path.Combine(Path.GetTempPath(), $"spt_416_50_smart_init_{Guid.NewGuid():N}");

        try
        {
            // 1. Snapshot both 4.1.6 and 5.0 read-only SPT_Data directories to $TEMP (< 10 MB each)
            var (snap416Exit, _, snap416Err) = RunCli("snapshot", spt416Dir, tempSnap416);
            Assert.True(snap416Exit == 0, $"SPT 4.1.6 snapshot failed (exit {snap416Exit}): {snap416Err}");
            var snap416Len = new FileInfo(tempSnap416).Length;
            Assert.True(snap416Len > 1024 && snap416Len < MaxSnapshotBytes, $"Expected 4.1.6 snapshot < 10 MB, got {snap416Len} bytes.");

            var (snap50Exit, _, snap50Err) = RunCli("snapshot", spt50Dir, tempSnap50);
            Assert.True(snap50Exit == 0, $"SPT 5.0 snapshot failed (exit {snap50Exit}): {snap50Err}");
            var snap50Len = new FileInfo(tempSnap50).Length;
            Assert.True(snap50Len > 1024 && snap50Len < MaxSnapshotBytes, $"Expected 5.0 snapshot < 10 MB, got {snap50Len} bytes.");

            // 2. Verify SPT 5.0 snap <-> dir self-parity across all 9 sections
            var (self50Exit, self50Out, self50Err) = RunCli("diff", tempSnap50, spt50Dir, "--exit-code");
            Assert.True(self50Exit == 0, $"SPT 5.0 snap->dir self-parity failed (exit {self50Exit}):\n{self50Err}\n{self50Out}");
            Assert.Contains("No changes detected.", self50Out, StringComparison.Ordinal);

            // 3. Cross-version 4.1.6 -> 5.0 JSON parity: dir<->dir == snap<->dir == snap<->snap byte-for-byte
            var (d2dExit, d2dJson, d2dErr) = RunCli("diff", spt416Dir, spt50Dir, "--format", "json");
            Assert.True(d2dExit == 0, $"dir<->dir 4.1.6->5.0 diff failed: {d2dErr}");

            var (s2dExit, s2dJson, s2dErr) = RunCli("diff", tempSnap416, spt50Dir, "--format", "json");
            Assert.True(s2dExit == 0, $"snap<->dir 4.1.6->5.0 diff failed: {s2dErr}");

            var (s2sExit, s2sJson, s2sErr) = RunCli("diff", tempSnap416, tempSnap50, "--format", "json");
            Assert.True(s2sExit == 0, $"snap<->snap 4.1.6->5.0 diff failed: {s2sErr}");

            Assert.Equal(d2dJson, s2dJson);
            Assert.Equal(d2dJson, s2sJson);

            using (var doc = JsonDocument.Parse(s2sJson))
            {
                var root = doc.RootElement;
                Assert.Equal(2, root.GetProperty("schemaVersion").GetInt32());
                Assert.True(root.GetProperty("items").GetProperty("reparentings").GetArrayLength() > 0);
                Assert.True(root.GetProperty("items").GetProperty("bulkPropertyRollups").GetArrayLength() > 0);
                Assert.Equal(JsonValueKind.Object, root.GetProperty("hideout").ValueKind);
                Assert.Equal(JsonValueKind.Object, root.GetProperty("globals").ValueKind);
                Assert.Equal(JsonValueKind.Object, root.GetProperty("bots").ValueKind);
            }

            // 4. Validate live 4.1.6 -> 5.0 JSON report against schemas/diff-report.v2.schema.json
            var pwshExe = ResolvePwshExecutable();
            if (pwshExe is not null)
            {
                File.WriteAllText(tempReportJson, s2sJson, new UTF8Encoding(false));
                var schemaPath = Path.Combine(repoRoot, "schemas", "diff-report.v2.schema.json");
                var psi = new ProcessStartInfo
                {
                    FileName = pwshExe,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-NonInteractive");
                psi.ArgumentList.Add("-Command");
                psi.ArgumentList.Add(
                    $"Test-Json -Path '{tempReportJson.Replace("'", "''", StringComparison.Ordinal)}' -SchemaFile '{schemaPath.Replace("'", "''", StringComparison.Ordinal)}' -ErrorAction SilentlyContinue");

                using var proc = Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start pwsh process.");
                var stdout = proc.StandardOutput.ReadToEnd().Trim();
                var stderr = proc.StandardError.ReadToEnd().Trim();
                proc.WaitForExit(30_000);
                Assert.True(
                    proc.ExitCode == 0 && string.Equals(stdout, "True", StringComparison.OrdinalIgnoreCase),
                    $"Live 4.1.6->5.0 DiffReport failed diff-report.v2.schema.json validation: {stderr}");
            }

            // 5. Compacted default Markdown vs expanded --full Markdown
            var (defMdExit, defMd, defMdErr) = RunCli("diff", tempSnap416, tempSnap50);
            Assert.True(defMdExit == 0, $"Default Markdown diff failed: {defMdErr}");
            Assert.DoesNotContain("\r\n", defMd, StringComparison.Ordinal);
            Assert.DoesNotContain("\u2014", defMd, StringComparison.Ordinal);
            Assert.Contains("### Parent Hierarchy Migrations", defMd, StringComparison.Ordinal);
            Assert.Contains("### Bulk Schema Property Rollups", defMd, StringComparison.Ordinal);
            Assert.Contains("## Hideout", defMd, StringComparison.Ordinal);
            Assert.Contains("## Globals", defMd, StringComparison.Ordinal);
            Assert.Contains("## Bots", defMd, StringComparison.Ordinal);
            Assert.Contains("pass `--full` to expand", defMd, StringComparison.Ordinal);

            var (fullMdExit, fullMd, fullMdErr) = RunCli("diff", tempSnap416, tempSnap50, "--full");
            Assert.True(fullMdExit == 0, $"--full Markdown diff failed: {fullMdErr}");
            Assert.DoesNotContain("\r\n", fullMd, StringComparison.Ordinal);
            Assert.DoesNotContain("\u2014", fullMd, StringComparison.Ordinal);
            Assert.Contains("### Parent Hierarchy Migrations", fullMd, StringComparison.Ordinal);
            Assert.Contains("### Bulk Schema Property Rollups", fullMd, StringComparison.Ordinal);
            Assert.DoesNotContain("pass `--full` to expand", fullMd, StringComparison.Ordinal);
            Assert.True(fullMd.Length > defMd.Length);

            // 6. Live 4.1.6 -> 5.0 `check` Mod Impact caps (< 1,000 lines), Gap 4/5 notes, .d.ts skip, and lossless --full expansion
            string reparentedId;
            string[] sampleModifiedIds;
            using (var diffDoc = JsonDocument.Parse(s2sJson))
            {
                var itemsEl = diffDoc.RootElement.GetProperty("items");
                reparentedId = itemsEl
                    .GetProperty("reparentings")[0]
                    .GetProperty("itemIds")[0]
                    .GetString()!;
                sampleModifiedIds = itemsEl
                    .GetProperty("modified")
                    .EnumerateArray()
                    .Take(28)
                    .Select(static el => el.GetProperty("id").GetString()!)
                    .ToArray();
            }

            Assert.Equal(28, sampleModifiedIds.Length);
            Directory.CreateDirectory(Path.Combine(tempModDir, "types"));
            File.WriteAllText(
                Path.Combine(tempModDir, "types", "ItemTpl.d.ts"),
                "export declare const SDK_STUB_ID = \"10000000000000000000dead\";\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(tempModDir, "preset.json"),
                "{\n  \"_id\": \"10000000000000000000beef\",\n  \"_name\": \"CustomPreset\"\n}\n",
                new UTF8Encoding(false));

            var csBuilder = new StringBuilder();
            csBuilder.AppendLine("namespace SyntheticSmokeMod;");
            csBuilder.AppendLine("public static class Refs {");
            csBuilder.AppendLine(CultureInfo.InvariantCulture, $"  public const string Rep0 = \"{reparentedId}\";");
            csBuilder.AppendLine(CultureInfo.InvariantCulture, $"  public const string Rep1 = \"{reparentedId}\";");
            csBuilder.AppendLine(CultureInfo.InvariantCulture, $"  public const string Rep2 = \"{reparentedId}\";");
            csBuilder.AppendLine(CultureInfo.InvariantCulture, $"  public const string Rep3 = \"{reparentedId}\";");
            for (var i = 0; i < 28; i++)
            {
                csBuilder.AppendLine(CultureInfo.InvariantCulture, $"  public const string Broken{i:D2} = \"1000000000000000000090{i:x2}\";");
            }

            for (var i = 0; i < sampleModifiedIds.Length; i++)
            {
                csBuilder.AppendLine(CultureInfo.InvariantCulture, $"  public const string Mod{i:D2} = \"{sampleModifiedIds[i]}\";");
            }

            csBuilder.AppendLine("  public static string Sym => ItemTpl.MONEY_ROUBLES + ConfigTypes.RAGFAIR;");
            csBuilder.AppendLine("}");
            File.WriteAllText(Path.Combine(tempModDir, "Mod.cs"), csBuilder.ToString(), new UTF8Encoding(false));

            var (chkDefExit, chkDefMd, chkDefErr) = RunCli("check", tempSnap416, tempSnap50, tempModDir, "--exit-code");
            Assert.True(chkDefExit == 1, $"Expected exit 1 on actionable alerts, got {chkDefExit}: {chkDefErr}");
            Assert.DoesNotContain("10000000000000000000dead", chkDefMd, StringComparison.Ordinal);
            Assert.DoesNotContain("10000000000000000000beef", chkDefMd, StringComparison.Ordinal);
            Assert.Contains("Suppressed 1 mod-declared self-ID(s) from `BrokenId` checks.", chkDefMd, StringComparison.Ordinal);
            Assert.Contains("Resolved 2 symbolic SPT reference(s) against snapshots (ItemTpl: 1, ConfigTypes: 1 [ragfair.json]).", chkDefMd, StringComparison.Ordinal);
            Assert.Contains("3 more [BrokenId] alert(s) omitted (pass `--full` to expand)", chkDefMd, StringComparison.Ordinal);
            Assert.Contains($"- **[Reparented]** `{reparentedId}`", chkDefMd, StringComparison.Ordinal);
            Assert.Contains("(+1 more)", chkDefMd, StringComparison.Ordinal);
            var chkDefLines = chkDefMd.Split('\n').Length;
            Assert.True(chkDefLines < 1000, $"Expected default check Markdown < 1,000 lines, got {chkDefLines}.");

            var (chkFullExit, chkFullMd, chkFullErr) = RunCli("check", tempSnap416, tempSnap50, tempModDir, "--full");
            Assert.True(chkFullExit == 0, $"Full check Markdown failed: {chkFullErr}");
            Assert.DoesNotContain("omitted", chkFullMd, StringComparison.Ordinal);
            Assert.DoesNotContain("pass `--full` to expand", chkFullMd, StringComparison.Ordinal);
            Assert.DoesNotContain("(+1 more)", chkFullMd, StringComparison.Ordinal);
            Assert.Contains("Mod.cs:6]", chkFullMd, StringComparison.Ordinal);

            // 7. Live `init --detect --from <tempSnap50>` resolves Traders + HideoutAreas with // <DisplayName> comments and validates against watch-profile.v2.schema.json
            Directory.CreateDirectory(Path.Combine(tempSmartInitDir, "src"));
            File.WriteAllText(
                Path.Combine(tempSmartInitDir, "src", "SmartMod.cs"),
                """
                using SPTarkov.Server.Core.Models.Spt.Config;
                namespace SmartSmokeMod;
                public sealed class SmartMod(RagfairConfig ragfair)
                {
                    public void Load()
                    {
                        _ = Traders.FENCE;
                        _ = HideoutAreas.WaterCloset;
                        _ = BaseClasses.AMMO_BOX;
                    }
                }
                """,
                new UTF8Encoding(false));

            var (smartInitExit, _, smartInitErr) = RunCli("init", tempSmartInitDir, "--detect", "--from", tempSnap50);
            Assert.True(smartInitExit == 0, $"Live smart init failed (exit {smartInitExit}): {smartInitErr}");

            var smartWatchPath = Path.Combine(tempSmartInitDir, "mod.watch.jsonc");
            var smartWatchText = File.ReadAllText(smartWatchPath, Encoding.UTF8);
            Assert.Contains("// Fence\n", smartWatchText, StringComparison.Ordinal);
            Assert.Contains("// Lavatory\n", smartWatchText, StringComparison.Ordinal);
            Assert.Contains("\"scanDirs\": [\"src\"]", smartWatchText, StringComparison.Ordinal);
            Assert.Contains("\"watchedParents\": [\"AmmoBox\"]", smartWatchText, StringComparison.Ordinal);
            Assert.Contains("\"watchedConfigs\": [\"ragfair.json\"]", smartWatchText, StringComparison.Ordinal);

            var loadedSmartWatch = SptDataDiff.Core.Impact.WatchProfileLoader.Load(smartWatchPath);
            Assert.Equal(2, loadedSmartWatch.WatchedIds.Count);

            if (pwshExe is not null)
            {
                var normalizedWatchJsonPath = Path.Combine(tempSmartInitDir, "normalized.watch.json");
                using (var watchDoc = JsonDocument.Parse(smartWatchText, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = false,
                }))
                {
                    File.WriteAllText(normalizedWatchJsonPath, JsonSerializer.Serialize(watchDoc.RootElement), new UTF8Encoding(false));
                }

                var watchSchemaPath = Path.Combine(repoRoot, "schemas", "watch-profile.v2.schema.json");
                var watchPsi = new ProcessStartInfo
                {
                    FileName = pwshExe,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                watchPsi.ArgumentList.Add("-NoProfile");
                watchPsi.ArgumentList.Add("-NonInteractive");
                watchPsi.ArgumentList.Add("-Command");
                watchPsi.ArgumentList.Add(
                    $"Test-Json -Path '{normalizedWatchJsonPath.Replace("'", "''", StringComparison.Ordinal)}' -SchemaFile '{watchSchemaPath.Replace("'", "''", StringComparison.Ordinal)}' -ErrorAction SilentlyContinue");

                using var watchProc = Process.Start(watchPsi)
                    ?? throw new InvalidOperationException("Failed to start pwsh process.");
                var watchOut = watchProc.StandardOutput.ReadToEnd().Trim();
                var watchErr = watchProc.StandardError.ReadToEnd().Trim();
                watchProc.WaitForExit(30_000);
                Assert.True(
                    watchProc.ExitCode == 0 && string.Equals(watchOut, "True", StringComparison.OrdinalIgnoreCase),
                    $"Live smart-init watch profile failed watch-profile.v2.schema.json validation: {watchErr}");
            }

            var (smartChkExit, smartChkJson, smartChkErr) = RunCli(
                "check", tempSnap416, tempSnap50, tempSmartInitDir, "-f", "json", "--exit-code");
            Assert.True(smartChkExit == 1, $"Expected live 4.1.6->5.0 smart-init check to surface alerts (exit 1), got {smartChkExit}: {smartChkErr}\n{smartChkJson}");

            // 8. Live Wave 4 `init --detect --from <tempSnap50> --force` seeds QuestTpl + ItemTpl watchedIds,
            //    comments unrecognized non-ModDeclaredIds hex candidates under ignoredIds (0 active), and prints Detected summary
            File.WriteAllText(
                Path.Combine(tempSmartInitDir, "src", "SmartMod.cs"),
                """
                using SPTarkov.Server.Core.Models.Spt.Config;
                namespace SmartSmokeMod;
                public sealed class SmartMod(RagfairConfig ragfair)
                {
                    public string NewId { get; init; } = "10000000000000000000cafe";
                    public const string CustomTagId = "10000000000000000000dead";

                    public void Load()
                    {
                        _ = Traders.FENCE;
                        _ = HideoutAreas.WaterCloset;
                        _ = QuestTpl.DEBUT;
                        _ = ItemTpl.MONEY_ROUBLES;
                        _ = BaseClasses.AMMO_BOX;
                    }
                }
                """,
                new UTF8Encoding(false));

            var (wave4InitExit, wave4InitOut, wave4InitErr) = RunCli("init", tempSmartInitDir, "--detect", "--from", tempSnap50, "--force");
            Assert.True(wave4InitExit == 0, $"Live Wave 4 smart init failed (exit {wave4InitExit}): {wave4InitErr}");
            Assert.Contains("Detected:", wave4InitOut, StringComparison.Ordinal);
            Assert.Contains("4 watchedId(s)", wave4InitOut, StringComparison.Ordinal);
            Assert.Contains("1 commented ignoredIds candidate(s)", wave4InitOut, StringComparison.Ordinal);

            var wave4WatchText = File.ReadAllText(smartWatchPath, Encoding.UTF8);
            Assert.Contains("// Fence\n", wave4WatchText, StringComparison.Ordinal);
            Assert.Contains("// Lavatory\n", wave4WatchText, StringComparison.Ordinal);
            Assert.Contains("// Debut\n", wave4WatchText, StringComparison.Ordinal);
            Assert.Contains("// Roubles\n", wave4WatchText, StringComparison.Ordinal);
            Assert.Contains("    // \"10000000000000000000dead\" // ", wave4WatchText, StringComparison.Ordinal);
            Assert.DoesNotContain("10000000000000000000cafe", wave4WatchText, StringComparison.Ordinal);

            var loadedWave4Watch = SptDataDiff.Core.Impact.WatchProfileLoader.Load(smartWatchPath);
            Assert.Equal(4, loadedWave4Watch.WatchedIds.Count);
            Assert.Empty(loadedWave4Watch.IgnoredIds ?? []);
        }
        finally
        {
            if (File.Exists(tempSnap416))
            {
                File.Delete(tempSnap416);
            }

            if (File.Exists(tempSnap50))
            {
                File.Delete(tempSnap50);
            }

            if (File.Exists(tempReportJson))
            {
                File.Delete(tempReportJson);
            }

            if (Directory.Exists(tempModDir))
            {
                Directory.Delete(tempModDir, recursive: true);
            }

            if (Directory.Exists(tempSmartInitDir))
            {
                Directory.Delete(tempSmartInitDir, recursive: true);
            }
        }

        Assert.False(File.Exists(tempSnap416));
        Assert.False(File.Exists(tempSnap50));
        Assert.False(File.Exists(tempReportJson));
        Assert.False(Directory.Exists(tempModDir));
        Assert.False(Directory.Exists(tempSmartInitDir));
    }

    private static string? ResolvePwshExecutable()
    {
        var candidates = OperatingSystem.IsWindows()
            ? new[] { "pwsh.exe", "pwsh" }
            : new[] { "pwsh" };

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var exe in candidates)
            {
                var full = Path.Combine(dir, exe);
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }

        return null;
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
        SptDataDiff.Core.Loading.SptDataLoader.TryResolveDataPaths(path, out _);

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
