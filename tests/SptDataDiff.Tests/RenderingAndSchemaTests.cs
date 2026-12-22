using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SptDataDiff.Cli;
using SptDataDiff.Core;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Impact;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Rendering;
using SptDataDiff.Tests.Fixtures;

namespace SptDataDiff.Tests;

public sealed class RenderingAndSchemaTests
{
    private static MongoId FakeId(int suffix) =>
        MongoId.Parse($"10000000000000000000{suffix:x4}");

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

    [Fact]
    public void MarkdownDiffRenderer_Renders_Clean_Zero_Diff_Deterministically()
    {
        using var builder = new TestSptDataBuilder();
        var dir = builder.BuildDefaultDataset();
        var snap = SptDataLoader.LoadFromDirectory(dir);

        var report = SptDiffEngine.Diff(snap, snap);
        var markdown = MarkdownDiffRenderer.Render(report);

        Assert.DoesNotContain("\r\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", markdown, StringComparison.Ordinal);
        Assert.Contains("# SPT Data Diff Report", markdown, StringComparison.Ordinal);
        Assert.Contains("No changes detected", markdown, StringComparison.Ordinal);
        Assert.Contains("| Items | No changes |", markdown, StringComparison.Ordinal);
        Assert.Contains("| Hideout | No changes |", markdown, StringComparison.Ordinal);
        Assert.Contains("| Globals | No changes |", markdown, StringComparison.Ordinal);
        Assert.Contains("| Bots | No changes |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("## Items\n", markdown, StringComparison.Ordinal);

        var filteredReport = SptDiffEngine.Diff(
            snap,
            snap,
            new DiffOptions
            {
                Sections = new HashSet<DiffSectionKind>
                {
                    DiffSectionKind.Hideout,
                    DiffSectionKind.Globals,
                    DiffSectionKind.Bots,
                },
            });
        var filteredMarkdown = MarkdownDiffRenderer.Render(filteredReport);
        Assert.DoesNotContain("| Items |", filteredMarkdown, StringComparison.Ordinal);
        Assert.Contains("| Hideout | No changes |", filteredMarkdown, StringComparison.Ordinal);
        Assert.Contains("| Globals | No changes |", filteredMarkdown, StringComparison.Ordinal);
        Assert.Contains("| Bots | No changes |", filteredMarkdown, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownDiffRenderer_Renders_All_Six_Sections_Impact_Alerts_And_Escapes_Table_Pipes()
    {
        var richReport = BuildComprehensiveDiffReport();

        var markdown = MarkdownDiffRenderer.Render(richReport);

        Assert.DoesNotContain("\r\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", markdown, StringComparison.Ordinal);
        Assert.Contains("# SPT Data Diff Report", markdown, StringComparison.Ordinal);
        Assert.Contains("Parent filter(s):", markdown, StringComparison.Ordinal);
        Assert.Contains("Unresolved parent filter(s):", markdown, StringComparison.Ordinal);
        Assert.Contains("MissingParentNode", markdown, StringComparison.Ordinal);

        // Impact section
        Assert.Contains("## Mod Impact", markdown, StringComparison.Ordinal);
        Assert.Contains("BrokenId", markdown, StringComparison.Ordinal);
        Assert.Contains("Removed", markdown, StringComparison.Ordinal);
        Assert.Contains("Modified", markdown, StringComparison.Ordinal);
        Assert.Contains("Reparented", markdown, StringComparison.Ordinal);
        Assert.Contains("NewWatchedDescendant", markdown, StringComparison.Ordinal);
        Assert.Contains("Pipe \\| Key", markdown, StringComparison.Ordinal);

        // All 6 domain sections rendered with English names
        Assert.Contains("## Items", markdown, StringComparison.Ordinal);
        Assert.Contains("### Parent Hierarchy Migrations", markdown, StringComparison.Ordinal);
        Assert.Contains("### Bulk Schema Property Rollups", markdown, StringComparison.Ordinal);
        Assert.Contains("Dorm room 206 key", markdown, StringComparison.Ordinal);
        Assert.Contains("SetChanged", markdown, StringComparison.Ordinal);
        Assert.Contains("MultisetChanged", markdown, StringComparison.Ordinal);

        Assert.Contains("## Economy", markdown, StringComparison.Ordinal);
        Assert.Contains("Keys Handbook", markdown, StringComparison.Ordinal);

        Assert.Contains("## Configs", markdown, StringComparison.Ordinal);
        Assert.Contains("item.json", markdown, StringComparison.Ordinal);

        Assert.Contains("## Locations", markdown, StringComparison.Ordinal);
        Assert.Contains("Shoreline", markdown, StringComparison.Ordinal);
        Assert.Contains("AccessRequirements", markdown, StringComparison.Ordinal);
        Assert.Contains("menu_PVE", markdown, StringComparison.Ordinal);
        Assert.Contains("BossSpawn", markdown, StringComparison.Ordinal);
        Assert.Contains("bossSanitar", markdown, StringComparison.Ordinal);
        Assert.Contains("SecretExit", markdown, StringComparison.Ordinal);
        Assert.Contains("AllExtracts", markdown, StringComparison.Ordinal);

        Assert.Contains("## Quests", markdown, StringComparison.Ordinal);
        Assert.Contains("Debut", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Old Quest** (`100000000000000000000602`) - Prapor, any [Elimination]", markdown, StringComparison.Ordinal);
        Assert.Contains("story, chapter: Tour (`100000000000000000000043`)", markdown, StringComparison.Ordinal);
        Assert.Contains("- **AutoStart:** +1 added, -0 removed, ~1 modified", markdown, StringComparison.Ordinal);

        Assert.Contains("## Traders", markdown, StringComparison.Ordinal);
        Assert.Contains("Prapor", markdown, StringComparison.Ordinal);

        Assert.Contains("## Hideout", markdown, StringComparison.Ordinal);
        Assert.Contains("Workbench", markdown, StringComparison.Ordinal);

        Assert.Contains("## Globals", markdown, StringComparison.Ordinal);
        Assert.Contains("Custom Rifle Default", markdown, StringComparison.Ordinal);

        Assert.Contains("## Bots", markdown, StringComparison.Ordinal);
        Assert.Contains("### `assault`", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void JsonDiffRenderer_Emits_SchemaVersion_Two_CamelCase_And_Rejects_Invalid_SchemaVersion()
    {
        var richReport = BuildComprehensiveDiffReport();

        var indentedJson = JsonDiffRenderer.Render(richReport, indented: true);
        var compactJson = JsonDiffRenderer.Render(richReport, indented: false);

        Assert.Contains("\n", indentedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", compactJson, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(indentedJson);
        var root = doc.RootElement;
        Assert.Equal(2, SchemaConstants.CurrentSchemaVersion);
        Assert.Equal(SchemaConstants.CurrentSchemaVersion, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("Key", root.GetProperty("parentFilters")[0].GetString());
        Assert.Equal("MissingParentNode", root.GetProperty("unresolvedParentFilters")[0].GetString());
        Assert.True(root.TryGetProperty("items", out _));
        Assert.True(root.TryGetProperty("economy", out _));
        Assert.True(root.TryGetProperty("configs", out _));
        Assert.True(root.TryGetProperty("locations", out _));
        Assert.True(root.TryGetProperty("quests", out _));
        Assert.True(root.TryGetProperty("traders", out _));
        Assert.True(root.TryGetProperty("hideout", out _));
        Assert.True(root.TryGetProperty("globals", out _));
        Assert.True(root.TryGetProperty("bots", out _));
        Assert.True(root.TryGetProperty("impact", out _));

        // Computed helper booleans must not leak into JSON
        Assert.False(root.TryGetProperty("hasChanges", out _));
        Assert.False(root.TryGetProperty("hasSectionChanges", out _));
        Assert.False(root.TryGetProperty("hasChangesOrAlerts", out _));

        // Invalid schemaVersion must throw InvalidDataException
        Assert.Throws<InvalidDataException>(() => JsonDiffRenderer.Render(richReport with { SchemaVersion = 1 }));
        Assert.Throws<InvalidDataException>(() => JsonDiffRenderer.Render(richReport with { SchemaVersion = 99 }));
        Assert.Throws<InvalidDataException>(() => MarkdownDiffRenderer.Render(richReport with { SchemaVersion = 1 }));
    }

    [Fact]
    public void Draft202012_Schemas_Validate_Rendered_Reports_WatchProfiles_And_Reject_Malformed_Inputs_Via_TestJson()
    {
        var repoRoot = GetRepoRoot();
        var diffV1SchemaPath = Path.Combine(repoRoot, "schemas", "diff-report.v1.schema.json");
        var watchV1SchemaPath = Path.Combine(repoRoot, "schemas", "watch-profile.v1.schema.json");
        var diffSchemaPath = Path.Combine(repoRoot, "schemas", "diff-report.v2.schema.json");
        var watchSchemaPath = Path.Combine(repoRoot, "schemas", "watch-profile.v2.schema.json");

        Assert.True(File.Exists(diffV1SchemaPath), $"Missing v1 diff schema file: {diffV1SchemaPath}");
        Assert.True(File.Exists(watchV1SchemaPath), $"Missing v1 watch schema file: {watchV1SchemaPath}");
        Assert.True(File.Exists(diffSchemaPath), $"Missing v2 diff schema file: {diffSchemaPath}");
        Assert.True(File.Exists(watchSchemaPath), $"Missing v2 watch schema file: {watchSchemaPath}");

        using (var diffSchemaDoc = JsonDocument.Parse(File.ReadAllText(diffSchemaPath, Encoding.UTF8)))
        {
            Assert.Equal(
                "https://json-schema.org/draft/2020-12/schema",
                diffSchemaDoc.RootElement.GetProperty("$schema").GetString());
            Assert.Equal(
                "https://raw.githubusercontent.com/TerribleTurtle/spt-data-diff/main/schemas/diff-report.v2.schema.json",
                diffSchemaDoc.RootElement.GetProperty("$id").GetString());
            Assert.Equal(
                2,
                diffSchemaDoc.RootElement.GetProperty("properties").GetProperty("schemaVersion").GetProperty("const").GetInt32());
        }

        using (var watchSchemaDoc = JsonDocument.Parse(File.ReadAllText(watchSchemaPath, Encoding.UTF8)))
        {
            var schemaRoot = watchSchemaDoc.RootElement;
            Assert.Equal(
                "https://json-schema.org/draft/2020-12/schema",
                schemaRoot.GetProperty("$schema").GetString());
            Assert.Equal(
                "https://raw.githubusercontent.com/TerribleTurtle/spt-data-diff/main/schemas/watch-profile.v2.schema.json",
                schemaRoot.GetProperty("$id").GetString());
            Assert.Equal(
                2,
                schemaRoot.GetProperty("properties").GetProperty("schemaVersion").GetProperty("const").GetInt32());

            var props = schemaRoot.GetProperty("properties");
            foreach (var propName in new[]
            {
                "$schema",
                "schemaVersion",
                "scanDirs",
                "excludeDirs",
                "watchedParents",
                "watchedIds",
                "ignoredIds",
                "watchedProps",
                "watchedConfigs",
            })
            {
                var desc = props.GetProperty(propName).GetProperty("description").GetString();
                Assert.False(string.IsNullOrWhiteSpace(desc), $"Missing description on property '{propName}'.");
            }

            var mongoIdDesc = schemaRoot.GetProperty("$defs").GetProperty("mongoId").GetProperty("description").GetString();
            Assert.False(string.IsNullOrWhiteSpace(mongoIdDesc));
        }

        using var builder = new TestSptDataBuilder();
        var dir = builder.BuildDefaultDataset();
        var snap = SptDataLoader.LoadFromDirectory(dir);

        var cleanJson = JsonDiffRenderer.Render(SptDiffEngine.Diff(snap, snap));
        var singleSectionJson = JsonDiffRenderer.Render(SptDiffEngine.Diff(
            snap,
            snap,
            new DiffOptions { Sections = new HashSet<DiffSectionKind> { DiffSectionKind.Items } }));
        var tier2SectionsJson = JsonDiffRenderer.Render(SptDiffEngine.Diff(
            snap,
            snap,
            new DiffOptions
            {
                Sections = new HashSet<DiffSectionKind>
                {
                    DiffSectionKind.Hideout,
                    DiffSectionKind.Globals,
                    DiffSectionKind.Bots,
                },
            }));
        var richJson = JsonDiffRenderer.Render(BuildComprehensiveDiffReport());

        var jsoncV1WatchProfile = """
            {
              // Legacy v1 watch profile remains supported by WatchProfileLoader
              "$schema": "./schemas/watch-profile.v1.schema.json",
              "schemaVersion": 1,
              "scanDirs": ["./src"],
              "excludeDirs": ["tests", "*Tests*"],
              "watchedParents": ["Key"],
              "watchedIds": ["100000000000000000000004"],
              "ignoredIds": ["10000000000000000000dead"],
              "watchedProps": ["MaximumNumberOfUsage", "Weight"],
              "watchedConfigs": ["item.json:blacklist", "location.json"]
            }
            """;
        var parsedV1Watch = WatchProfileLoader.Parse(jsoncV1WatchProfile);
        Assert.Equal(1, parsedV1Watch.SchemaVersion);
        Assert.Equal(["10000000000000000000dead"], parsedV1Watch.IgnoredIds);

        var jsoncWatchProfile = """
            {
              // Comment-stripped v2 watch profile for KeysInLoot
              "$schema": "./schemas/watch-profile.v2.schema.json",
              "schemaVersion": 2,
              "scanDirs": ["./src"],
              "excludeDirs": ["tests", "*Tests*"],
              "watchedParents": ["Key"],
              "watchedIds": ["100000000000000000000004"],
              "ignoredIds": ["10000000000000000000dead"],
              "watchedProps": ["MaximumNumberOfUsage", "Weight"],
              "watchedConfigs": ["item.json:blacklist", "location.json"]
            }
            """;
        var parsedWatch = WatchProfileLoader.Parse(jsoncWatchProfile);
        Assert.Equal(2, parsedWatch.SchemaVersion);
        Assert.Equal(["10000000000000000000dead"], parsedWatch.IgnoredIds);

        // Normalize JSONC (comments + trailing commas) into strict JSON for Test-Json
        string commentStrippedV1WatchJson;
        using (var watchV1Doc = JsonDocument.Parse(jsoncV1WatchProfile, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }))
        {
            commentStrippedV1WatchJson = JsonSerializer.Serialize(watchV1Doc.RootElement);
        }

        string commentStrippedWatchJson;
        using (var watchDoc = JsonDocument.Parse(jsoncWatchProfile, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }))
        {
            commentStrippedWatchJson = JsonSerializer.Serialize(watchDoc.RootElement);
        }

        var nullExcludeWatchJson = """{"schemaVersion":2,"excludeDirs":null}""";

        var invalidDiffWrongVersion = """{"schemaVersion":1,"parentFilters":[],"unresolvedParentFilters":[]}""";
        var invalidDiffExtraProp = """{"schemaVersion":2,"parentFilters":[],"unresolvedParentFilters":[],"unexpected":true}""";
        var invalidDiffBadHideoutProp = """{"schemaVersion":2,"parentFilters":[],"unresolvedParentFilters":[],"hideout":{"unexpected":true}}""";
        var invalidDiffMissingAutoStart = """{"schemaVersion":2,"parentFilters":[],"unresolvedParentFilters":[],"quests":{"added":[],"removed":[],"modified":[{"id":"100000000000000000000040","displayName":"Debut","traderId":"100000000000000000000030","traderDisplayName":"Prapor","scalarChanges":[],"availableForStart":{"added":[],"removed":[],"modified":[]},"availableForFinish":{"added":[],"removed":[],"modified":[]},"failConditions":{"added":[],"removed":[],"modified":[]},"startedRewards":{"addedOrIncreased":[],"removedOrDecreased":[],"modified":[]},"successRewards":{"addedOrIncreased":[],"removedOrDecreased":[],"modified":[]},"failRewards":{"addedOrIncreased":[],"removedOrDecreased":[],"modified":[]}}]}}""";
        var invalidDiffMissingAccessRequirements = """{"schemaVersion":2,"parentFilters":[],"unresolvedParentFilters":[],"locations":{"addedMaps":[],"removedMaps":[],"modifiedMaps":[{"mapKey":"shoreline","displayName":"Shoreline","base":{"scalarChanges":[],"accessKeys":{"added":[],"removed":[]},"accessKeysPvE":{"added":[],"removed":[]}}}]}}""";
        var invalidDiffExtraBossProp = """{"schemaVersion":2,"parentFilters":[],"unresolvedParentFilters":[],"locations":{"addedMaps":[],"removedMaps":[],"modifiedMaps":[{"mapKey":"shoreline","displayName":"Shoreline","bossSpawns":{"added":[],"removed":[],"modified":[],"unexpected":true}}]}}""";
        var invalidDiffBadSecretExitId = """{"schemaVersion":2,"parentFilters":[],"unresolvedParentFilters":[],"locations":{"addedMaps":[],"removedMaps":[],"modifiedMaps":[{"mapKey":"shoreline","displayName":"Shoreline","extracts":{"exits":{"added":[],"removed":[],"modified":[]},"secretExits":{"added":[{"exit":{"name":"sec","itemId":"not-a-mongoid","eligibleForPmc":true,"eligibleForScav":false,"exfiltrationTime":10,"eventAvailable":false}}],"removed":[],"modified":[]},"allExtracts":{"added":[],"removed":[],"modified":[]}}}]}}""";
        var invalidWatchWrongSchemaConst = """{"schemaVersion":1}""";
        var invalidWatchBadId = """{"schemaVersion":2,"watchedIds":["not-a-24-hex-mongoid"]}""";
        var invalidWatchBadIgnoredId = """{"schemaVersion":2,"ignoredIds":["not-a-24-hex-mongoid"]}""";
        var invalidWatchNullIgnoredIds = """{"schemaVersion":2,"ignoredIds":null}""";
        var invalidWatchExtraProp = """{"schemaVersion":2,"watchedTypo":["Key"]}""";

        var pwshExe = ResolvePwshExecutable();
        Assert.NotNull(pwshExe);

        Assert.True(RunPwshTestJson(pwshExe!, cleanJson, diffSchemaPath, out var cleanErr), $"Clean diff report failed schema validation: {cleanErr}");
        Assert.True(RunPwshTestJson(pwshExe!, singleSectionJson, diffSchemaPath, out var singleErr), $"Single-section diff report failed schema validation: {singleErr}");
        Assert.True(RunPwshTestJson(pwshExe!, tier2SectionsJson, diffSchemaPath, out var tier2Err), $"Hideout/Globals/Bots diff report failed schema validation: {tier2Err}");
        Assert.True(RunPwshTestJson(pwshExe!, richJson, diffSchemaPath, out var richErr), $"Rich 9-section + impact diff report failed schema validation: {richErr}");

        Assert.False(RunPwshTestJson(pwshExe!, invalidDiffWrongVersion, diffSchemaPath, out _), "v2 diff schema should reject schemaVersion != 2.");
        Assert.False(RunPwshTestJson(pwshExe!, invalidDiffExtraProp, diffSchemaPath, out _), "v2 diff schema should reject unknown properties.");
        Assert.False(RunPwshTestJson(pwshExe!, invalidDiffBadHideoutProp, diffSchemaPath, out _), "v2 diff schema should reject unknown properties inside hideoutDiffSection.");
        Assert.False(RunPwshTestJson(pwshExe!, invalidDiffMissingAutoStart, diffSchemaPath, out _), "v2 diff schema should require autoStart on questModification.");
        Assert.False(RunPwshTestJson(pwshExe!, invalidDiffMissingAccessRequirements, diffSchemaPath, out _), "v2 diff schema should require accessRequirements on locationBaseDiff.");
        Assert.False(RunPwshTestJson(pwshExe!, invalidDiffExtraBossProp, diffSchemaPath, out _), "v2 diff schema should reject unknown properties on bossSpawnsDiff.");
        Assert.False(RunPwshTestJson(pwshExe!, invalidDiffBadSecretExitId, diffSchemaPath, out _), "v2 diff schema should enforce 24-hex mongoId on secretExitEntry.itemId.");

        Assert.True(RunPwshTestJson(pwshExe!, commentStrippedV1WatchJson, watchV1SchemaPath, out var watchV1Err), $"v1 watch profile failed v1 schema validation: {watchV1Err}");
        Assert.True(RunPwshTestJson(pwshExe!, commentStrippedWatchJson, watchSchemaPath, out var watchErr), $"Comment-stripped v2 watch profile failed schema validation: {watchErr}");
        Assert.True(RunPwshTestJson(pwshExe!, nullExcludeWatchJson, watchSchemaPath, out var nullExErr), $"Watch profile with null excludeDirs failed schema validation: {nullExErr}");

        Assert.False(RunPwshTestJson(pwshExe!, invalidWatchWrongSchemaConst, watchSchemaPath, out _), "v2 watch schema file should require schemaVersion const 2.");
        Assert.False(RunPwshTestJson(pwshExe!, invalidWatchBadId, watchSchemaPath, out _), "Watch schema should reject non-24-hex watchedIds.");
        Assert.False(RunPwshTestJson(pwshExe!, invalidWatchBadIgnoredId, watchSchemaPath, out _), "Watch schema should reject non-24-hex ignoredIds.");
        Assert.False(RunPwshTestJson(pwshExe!, invalidWatchNullIgnoredIds, watchSchemaPath, out _), "Watch schema should reject null ignoredIds.");
        Assert.False(RunPwshTestJson(pwshExe!, invalidWatchExtraProp, watchSchemaPath, out _), "Watch schema should reject unknown properties.");
        Assert.Throws<InvalidDataException>(() => WatchProfileLoader.Parse(invalidWatchBadId));
        Assert.Throws<InvalidDataException>(() => WatchProfileLoader.Parse(invalidWatchBadIgnoredId));
        Assert.Throws<InvalidDataException>(() => WatchProfileLoader.Parse(invalidWatchNullIgnoredIds));
        Assert.Throws<InvalidDataException>(() => WatchProfileLoader.Parse(invalidWatchExtraProp));
        Assert.Null(WatchProfileLoader.Parse(nullExcludeWatchJson).ExcludeDirs);
    }

    [Fact]
    public void Golden_Example_WatchProfile_Matches_Cli_Init_Output_Verbatim_And_Passes_WatchProfileLoader_And_TestJson_Schema()
    {
        var repoRoot = GetRepoRoot();
        var goldenExamplePath = Path.Combine(repoRoot, "examples", "mod.watch.jsonc");
        var watchSchemaPath = Path.Combine(repoRoot, "schemas", "watch-profile.v2.schema.json");

        Assert.True(File.Exists(goldenExamplePath), $"Missing golden example file: {goldenExamplePath}");
        Assert.True(File.Exists(watchSchemaPath), $"Missing watch schema file: {watchSchemaPath}");

        var goldenBytes = File.ReadAllBytes(goldenExamplePath);
        Assert.False(goldenBytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "Golden example must be UTF-8 without BOM.");
        var goldenText = Encoding.UTF8.GetString(goldenBytes);
        Assert.Contains("watch-profile.v2.schema.json", goldenText, StringComparison.Ordinal);

        var tempDir = Path.Combine(Path.GetTempPath(), $"spt_golden_init_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = Program.Run(["init", "."], stdout, stderr, tempDir);
            Assert.Equal(0, exitCode);
            Assert.Empty(stderr.ToString());

            var generatedPath = Path.Combine(tempDir, "mod.watch.jsonc");
            var generatedBytes = File.ReadAllBytes(generatedPath);
            var generatedText = Encoding.UTF8.GetString(generatedBytes);

            Assert.Equal(goldenText, generatedText);
            Assert.Equal(goldenBytes, generatedBytes);

            var loadedGolden = WatchProfileLoader.Load(goldenExamplePath);
            Assert.Equal(2, loadedGolden.SchemaVersion);
            Assert.Equal(SchemaConstants.CurrentSchemaVersion, loadedGolden.SchemaVersion);
            Assert.Null(loadedGolden.ExcludeDirs);
            Assert.Single(loadedGolden.ScanDirs);
            Assert.Empty(loadedGolden.WatchedParents);
            Assert.Empty(loadedGolden.WatchedIds);
            Assert.Empty(loadedGolden.IgnoredIds ?? []);
            Assert.Empty(loadedGolden.WatchedProps);
            Assert.Empty(loadedGolden.WatchedConfigs);

            string commentStrippedInitJson;
            using (var initDoc = JsonDocument.Parse(generatedText, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = false,
            }))
            {
                commentStrippedInitJson = JsonSerializer.Serialize(initDoc.RootElement);
            }

            var pwshExe = ResolvePwshExecutable();
            Assert.NotNull(pwshExe);
            Assert.True(
                RunPwshTestJson(pwshExe!, commentStrippedInitJson, watchSchemaPath, out var schemaErr),
                $"CLI init / examples/mod.watch.jsonc failed watch-profile.v2.schema.json validation: {schemaErr}");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void MarkdownDiffRenderer_Truncates_PerMap_LooseLoot_Sublists_To_Top_25_Movers_By_Default_And_Expands_With_Full()
    {
        var added = new List<LooseSpawnEntry>();
        var removed = new List<LooseSpawnEntry>();
        var modified = new List<LooseSpawnModification>();

        for (var i = 0; i < 28; i++)
        {
            var addId = FakeId(0x5100 + i);
            added.Add(new LooseSpawnEntry(
                addId,
                $"Added_{i:D2}",
                new LooseSpawnSummary(1, 0, 1.0, 0.10 + (i * 0.10), 0.10 + (i * 0.10), 0.5, [])));
        }

        for (var i = 0; i < 27; i++)
        {
            var remId = FakeId(0x5200 + i);
            removed.Add(new LooseSpawnEntry(
                remId,
                $"Removed_{i:D2}",
                new LooseSpawnSummary(1, 0, 1.0, 0.05 + (i * 0.10), 0.05 + (i * 0.10), 0.5, [])));
        }

        for (var i = 0; i < 30; i++)
        {
            var modId = FakeId(0x5300 + i);
            var delta = (i % 2 == 0 ? 1.0 : -1.0) * (0.02 + (i * 0.05));
            modified.Add(new LooseSpawnModification(
                modId,
                $"Modified_{i:D2}",
                new LooseSpawnSummary(2, 0, 1.0, 2.0, 2.0, 0.5, []),
                new LooseSpawnSummary(2, 0, 1.0, 2.0 + delta, 2.0 + delta, 0.5, [])));
        }

        var report = new DiffReport(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: [],
            UnresolvedParentFilters: [],
            Items: null,
            Economy: null,
            Configs: null,
            Locations: new LocationsDiffSection(
                AddedMaps: [],
                RemovedMaps: [],
                ModifiedMaps:
                [
                    new LocationModification(
                        "tarkovstreets",
                        "Streets of Tarkov",
                        Base: null,
                        StaticLoot: null,
                        StaticAmmo: null,
                        LooseLoot: new LooseLootDiff(added, removed, modified, [], [], []),
                        StaticContainers: null),
                ]),
            Quests: null,
            Traders: null,
            Hideout: null,
            Globals: null,
            Bots: null,
            Impact: null);

        var defaultMd = MarkdownDiffRenderer.Render(report);
        Assert.Contains("3 more LooseLoot [Added] spawnpoint item(s) omitted", defaultMd, StringComparison.Ordinal);
        Assert.Contains("2 more LooseLoot [Removed] spawnpoint item(s) omitted", defaultMd, StringComparison.Ordinal);
        Assert.Contains("5 more LooseLoot [Modified] spawnpoint item(s) omitted", defaultMd, StringComparison.Ordinal);

        // Lowest movers omitted, highest absolute movers (including negative delta i=29!) retained
        Assert.DoesNotContain("Added_00", defaultMd, StringComparison.Ordinal);
        Assert.Contains("Added_27", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("Removed_00", defaultMd, StringComparison.Ordinal);
        Assert.Contains("Removed_26", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("Modified_00", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("Modified_04", defaultMd, StringComparison.Ordinal);
        Assert.Contains("Modified_05", defaultMd, StringComparison.Ordinal);
        Assert.Contains("Modified_29", defaultMd, StringComparison.Ordinal);

        var fullMd = MarkdownDiffRenderer.Render(report, new DiffOptions { FullMarkdown = true });
        Assert.DoesNotContain("omitted", fullMd, StringComparison.Ordinal);
        Assert.Contains("Added_00", fullMd, StringComparison.Ordinal);
        Assert.Contains("Removed_00", fullMd, StringComparison.Ordinal);
        Assert.Contains("Modified_00", fullMd, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownDiffRenderer_Groups_Impact_Alerts_By_Urgency_With_Fix_Hints_ScanWarning_And_PlainEnglish_Kinds()
    {
        var brokenMongoId = FakeId(0x9901).Value;
        var removedItemId = FakeId(0x9902).Value;
        var reparentedItemId = FakeId(0x9903).Value;
        var modifiedItemId = FakeId(0x9904).Value;
        var newDescendantId = FakeId(0x9905).Value;

        var impact = new ImpactReport(
            ScannedFileCount: 0,
            DistinctReferencedIdCount: 5,
            VerifiedIdCount: 1,
            VerifiedIds:
            [
                new VerifiedEntityRef(
                    FakeId(0x9906),
                    "ItemPrototype",
                    "Proto Key",
                    [new SourceProvenance("src/Mod.cs", 10)]),
            ],
            Alerts:
            [
                // Intentionally scrambled input order to prove renderer groups & orders by urgency
                new ImpactAlert(
                    ImpactAlertKind.NewWatchedDescendant,
                    newDescendantId,
                    "Item",
                    "New Key",
                    [new SourceProvenance("watchProfile", null)],
                    ["New Item added under watched parent 'Key'."]),
                new ImpactAlert(
                    ImpactAlertKind.Modified,
                    modifiedItemId,
                    "Item",
                    "Dorm room 206 key",
                    [new SourceProvenance("src/Mod.cs", 22)],
                    ["items: Weight: 0.01 -> 0.05"]),
                new ImpactAlert(
                    ImpactAlertKind.Reparented,
                    reparentedItemId,
                    "Item",
                    "Moved Key",
                    [new SourceProvenance("src/Mod.cs", 18)],
                    ["Item parent changed: Key -> Mechanical keys."]),
                new ImpactAlert(
                    ImpactAlertKind.BrokenId,
                    "item.json:missingProp",
                    "Config",
                    "item.json:missingProp",
                    [new SourceProvenance("watchProfile", null)],
                    ["Watched config path 'item.json:missingProp' does not exist in before or after snapshot."]),
                new ImpactAlert(
                    ImpactAlertKind.BrokenId,
                    brokenMongoId,
                    null,
                    null,
                    [new SourceProvenance("src/Mod.cs", 12)],
                    ["Referenced 24-hex MongoId does not exist in before or after snapshot."]),
                new ImpactAlert(
                    ImpactAlertKind.Removed,
                    removedItemId,
                    "ItemPrototype",
                    "Old Prototype",
                    [new SourceProvenance("src/Mod.cs", 8)],
                    ["Removed in after snapshot (ItemPrototype: Old Prototype)."]),
            ])
        {
            ConfiguredScanDirCount = 1,
            SkippedDllCount = 2,
        };

        var report = new DiffReport(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: [],
            UnresolvedParentFilters: [],
            Items: new ItemsDiffSection([], [], []),
            Economy: null,
            Configs: null,
            Locations: null,
            Quests: null,
            Traders: null,
            Hideout: null,
            Globals: null,
            Bots: null,
            Impact: impact);

        var md = MarkdownDiffRenderer.Render(report);

        Assert.DoesNotContain("\r\n", md, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", md, StringComparison.Ordinal);

        // Mod Impact appears first in Summary table ahead of Items
        var summaryImpactIdx = md.IndexOf("| Mod Impact |", StringComparison.Ordinal);
        var summaryItemsIdx = md.IndexOf("| Items |", StringComparison.Ordinal);
        Assert.True(summaryImpactIdx >= 0 && summaryItemsIdx > summaryImpactIdx, "Expected Mod Impact row before Items row in Summary.");

        // ScanWarning surfaced in Mod Impact
        Assert.Contains("skipped 2 compiled .dll binary file(s)", md, StringComparison.Ordinal);

        // Preserved H3 headings
        Assert.Contains("### Alerts", md, StringComparison.Ordinal);
        Assert.Contains("### Verified References", md, StringComparison.Ordinal);

        // Urgency sub-tier ordering: Action Required -> Review Changes -> Informational
        var actionIdx = md.IndexOf("#### Action Required", StringComparison.Ordinal);
        var reviewIdx = md.IndexOf("#### Review Changes", StringComparison.Ordinal);
        var infoIdx = md.IndexOf("#### Informational", StringComparison.Ordinal);
        Assert.True(actionIdx >= 0, "Expected Action Required sub-tier heading.");
        Assert.True(reviewIdx > actionIdx, "Expected Review Changes after Action Required.");
        Assert.True(infoIdx > reviewIdx, "Expected Informational after Review Changes.");

        // Action Required internal ordering: Removed -> BrokenId -> Reparented, preserving [Kind] tokens
        var removedIdx = md.IndexOf($"- **[Removed]** `{removedItemId}`", StringComparison.Ordinal);
        var brokenMongoIdx = md.IndexOf($"- **[BrokenId]** `{brokenMongoId}`", StringComparison.Ordinal);
        var brokenCfgIdx = md.IndexOf("- **[BrokenId]** `item.json:missingProp`", StringComparison.Ordinal);
        var reparentedIdx = md.IndexOf($"- **[Reparented]** `{reparentedItemId}`", StringComparison.Ordinal);
        var modifiedIdx = md.IndexOf($"- **[Modified]** `{modifiedItemId}`", StringComparison.Ordinal);
        var newDescIdx = md.IndexOf($"- **[NewWatchedDescendant]** `{newDescendantId}`", StringComparison.Ordinal);

        Assert.True(removedIdx > actionIdx && removedIdx < reviewIdx);
        Assert.True(brokenMongoIdx > removedIdx && brokenMongoIdx < reparentedIdx);
        Assert.True(brokenCfgIdx > removedIdx && brokenCfgIdx < reparentedIdx);
        Assert.True(reparentedIdx > brokenMongoIdx && reparentedIdx < reviewIdx);
        Assert.True(modifiedIdx > reviewIdx && modifiedIdx < infoIdx);
        Assert.True(newDescIdx > infoIdx);

        // Fix hints rendered, including ignoredIds guidance for MongoId BrokenId
        Assert.Contains("Fix hint:", md, StringComparison.Ordinal);
        Assert.Contains("`ignoredIds`", md, StringComparison.Ordinal);
        Assert.Contains("watchedConfigs", md, StringComparison.Ordinal);

        // Plain-English entity kind label in Markdown while JSON remains untouched
        Assert.Contains("Item Prototype", md, StringComparison.Ordinal);
        var json = JsonDiffRenderer.Render(report);
        Assert.Contains("\"ItemPrototype\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("scanWarning", json, StringComparison.OrdinalIgnoreCase);

        // Single-tier report omits empty sub-tier headings and omits ScanWarning when null
        var singleTierImpact = new ImpactReport(
            ScannedFileCount: 1,
            DistinctReferencedIdCount: 1,
            VerifiedIdCount: 1,
            VerifiedIds: [],
            Alerts:
            [
                new ImpactAlert(
                    ImpactAlertKind.Modified,
                    modifiedItemId,
                    "Item",
                    "Dorm room 206 key",
                    [new SourceProvenance("src/Mod.cs", 22)],
                    ["items: Weight: 0.01 -> 0.05"]),
            ])
        {
            ConfiguredScanDirCount = 1,
            SkippedDllCount = 0,
        };
        var singleTierMd = MarkdownDiffRenderer.Render(report with { Impact = singleTierImpact });
        Assert.DoesNotContain("#### Action Required", singleTierMd, StringComparison.Ordinal);
        Assert.Contains("#### Review Changes", singleTierMd, StringComparison.Ordinal);
        Assert.DoesNotContain("#### Informational", singleTierMd, StringComparison.Ordinal);
        Assert.DoesNotContain("compiled .dll", singleTierMd, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownDiffRenderer_Caps_VerifiedReferences_And_HighCardinality_Sections_And_Expands_With_Full()
    {
        var verified = Enumerable.Range(0, 28)
            .Select(i => new VerifiedEntityRef(
                FakeId(0x6100 + i),
                "Item",
                $"VerifiedItem_{i:D2}",
                [new SourceProvenance("src/Mod.cs", i + 1)]))
            .ToArray();

        var fleaModified = Enumerable.Range(0, 28)
            .Select(i => new FleaPriceModification(
                FakeId(0x6200 + i),
                $"FleaItem_{i:D2}",
                new PriceDelta(1000, 1000 + ((i + 1) * 100), (i + 1) * 100, (i + 1) * 10.0)))
            .ToArray();

        var staticLootModified = Enumerable.Range(0, 28)
            .Select(i => new StaticPoolItemModification(
                FakeId(0x6300 + i),
                $"StaticItem_{i:D2}",
                new StaticPoolItem(10, 0.01),
                new StaticPoolItem(10 + i + 1, 0.01 + ((i + 1) * 0.001)),
                0.02,
                0.02 + ((i + 1) * 0.002)))
            .ToArray();

        var addedOffers = Enumerable.Range(0, 27)
            .Select(i => new TraderOfferCountDelta(
                new TraderOffer(
                    FakeId(0x6400 + i),
                    1,
                    new TraderOfferUpd(null, 1, true, null, null, null, null),
                    [],
                    [],
                    []),
                $"OfferItem_{i:D2}",
                0,
                1))
            .ToArray();

        var addedQuests = Enumerable.Range(0, 27)
            .Select(i => new QuestSummaryEntry(
                FakeId(0x6500 + i),
                $"QuestItem_{i:D2}",
                TestSptDataBuilder.TraderPraporId,
                "Prapor",
                "Shoreline",
                "Completion"))
            .ToArray();

        var botPools = Enumerable.Range(0, 28)
            .Select(i => new BotPoolItemDelta(
                "Equipment",
                "TacticalVest",
                FakeId(0x6600 + i),
                $"BotPoolItem_{i:D2}",
                100,
                100 + ((i + 1) * 10)))
            .ToArray();

        var botMods = Enumerable.Range(0, 27)
            .Select(i => new BotModSlotDiff(
                FakeId(0x6700 + i),
                $"BotModParent_{i:D2}",
                "mod_muzzle",
                new MongoIdSetDiff([FakeId(0x6800 + i)], [])))
            .ToArray();

        var report = new DiffReport(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: [],
            UnresolvedParentFilters: [],
            Items: null,
            Economy: new EconomyDiffSection([], [], [], [], [], [], [], [], fleaModified),
            Configs: null,
            Locations: new LocationsDiffSection(
                [],
                [],
                [
                    new LocationModification(
                        "shoreline",
                        "Shoreline",
                        Base: null,
                        StaticLoot: new StaticLootDiff(
                            [],
                            [],
                            [
                                new StaticContainerPoolModification(
                                    TestSptDataBuilder.JacketContainerId,
                                    "Jacket",
                                    1.0,
                                    2.0,
                                    100.0,
                                    200.0,
                                    true,
                                    [],
                                    [],
                                    staticLootModified),
                            ]),
                        StaticAmmo: null,
                        LooseLoot: null,
                        StaticContainers: null),
                ]),
            Quests: new QuestsDiffSection(addedQuests, [], []),
            Traders: new TradersDiffSection(
                [],
                [],
                [
                    new TraderModification(
                        TestSptDataBuilder.TraderPraporId,
                        "Prapor",
                        Base: null,
                        Offers: new TraderOffersDiff(addedOffers, [], []),
                        Suits: null,
                        Services: null),
                ]),
            Hideout: null,
            Globals: null,
            Bots: new BotsDiffSection(
                [],
                [],
                [],
                [
                    new BotTypeModification(
                        "assault",
                        [],
                        [],
                        [],
                        botPools,
                        botMods,
                        [],
                        []),
                ]),
            Impact: new ImpactReport(1, 28, 28, verified, []));

        var defaultMd = MarkdownDiffRenderer.Render(report);
        Assert.Contains("3 more verified reference(s) omitted (pass `--full` to expand)", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("VerifiedItem_27", defaultMd, StringComparison.Ordinal);

        Assert.Contains("3 more Flea Market Prices [Modified] entry(s) omitted (pass `--full` to expand)", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("FleaItem_00", defaultMd, StringComparison.Ordinal);
        Assert.Contains("FleaItem_27", defaultMd, StringComparison.Ordinal);

        Assert.Contains("3 more StaticLoot [Modified] item(s) omitted (pass `--full` to expand)", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("StaticItem_00", defaultMd, StringComparison.Ordinal);
        Assert.Contains("StaticItem_27", defaultMd, StringComparison.Ordinal);

        Assert.Contains("2 more Offer [Added] entry(s) omitted (pass `--full` to expand)", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("OfferItem_26", defaultMd, StringComparison.Ordinal);

        Assert.Contains("2 more Added Quests entry(s) omitted (pass `--full` to expand)", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("QuestItem_26", defaultMd, StringComparison.Ordinal);

        Assert.Contains("3 more bot pool change(s) omitted (pass `--full` to expand)", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("BotPoolItem_00", defaultMd, StringComparison.Ordinal);
        Assert.Contains("BotPoolItem_27", defaultMd, StringComparison.Ordinal);

        Assert.Contains("2 more bot mod slot change(s) omitted (pass `--full` to expand)", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("BotModParent_26", defaultMd, StringComparison.Ordinal);

        var fullMd = MarkdownDiffRenderer.Render(report, fullMarkdown: true);
        Assert.DoesNotContain("omitted", fullMd, StringComparison.Ordinal);
        Assert.DoesNotContain("pass `--full` to expand", fullMd, StringComparison.Ordinal);
        Assert.Contains("VerifiedItem_27", fullMd, StringComparison.Ordinal);
        Assert.Contains("FleaItem_00", fullMd, StringComparison.Ordinal);
        Assert.Contains("StaticItem_00", fullMd, StringComparison.Ordinal);
        Assert.Contains("OfferItem_26", fullMd, StringComparison.Ordinal);
        Assert.Contains("QuestItem_26", fullMd, StringComparison.Ordinal);
        Assert.Contains("BotPoolItem_00", fullMd, StringComparison.Ordinal);
        Assert.Contains("BotModParent_26", fullMd, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownDiffRenderer_Resolves_24Hex_Ids_Via_NameResolver_And_Falls_Back_Safely_When_Null()
    {
        using var builder = new TestSptDataBuilder();
        var dir = builder.BuildDefaultDataset();
        var snap = SptDataLoader.LoadFromDirectory(dir);

        // Add a custom locale entry for the scav recipe ID to verify Scav Recipe name resolution
        var enrichedLocales = new Dictionary<string, string>(snap.Locales, StringComparer.Ordinal)
        {
            [$"{TestSptDataBuilder.HideoutScavRecipeId} Name"] = "Moonshine Scav Run",
        };
        var enrichedSnap = snap with { Locales = enrichedLocales };
        var resolver = new DiffNameResolver(enrichedSnap, enrichedSnap);

        var unknownId = FakeId(0x9abc);
        using var emptyDoc = JsonDocument.Parse("{}");
        var emptyObj = emptyDoc.RootElement.Clone();

        var offerBefore = new TraderOffer(
            TestSptDataBuilder.Dorm206KeyId,
            1,
            new TraderOfferUpd(3, 1, false, null, null, null, null),
            [],
            [[new TraderBarterRequirement(TestSptDataBuilder.RoubleItemId, 12000, null, null, null)]],
            []);
        var offerAfter = offerBefore with
        {
            BarterGroups = [[new TraderBarterRequirement(TestSptDataBuilder.RoubleItemId, 15000, null, null, null)]],
        };

        var condBefore = new QuestCondition("c1", "HandoverItem", [TestSptDataBuilder.Dorm206KeyId.Value], 1, ">=", true, [], [], emptyObj);
        var condAfter = condBefore with { Value = 2 };
        var rewardBefore = new QuestReward(
            "Item",
            null,
            null,
            null,
            true,
            false,
            1,
            null,
            false,
            false,
            [],
            [],
            emptyObj,
            [new QuestRewardItemNode(TestSptDataBuilder.Dorm206KeyId, null, new QuestRewardItemUpd(1, true, null, null, null, null), [])]);
        var rewardAfter = rewardBefore with { Value = 3 };

        var report = new DiffReport(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: [],
            UnresolvedParentFilters: [],
            Items: null,
            Economy: null,
            Configs: new ConfigsDiffSection(
                [],
                [],
                [
                    new ConfigFileDiff(
                        "item.json",
                        [
                            new JsonValueChange(
                                "blacklist",
                                JsonChangeKind.SetChanged,
                                SetAdded: [TestSptDataBuilder.Dorm206KeyId, unknownId],
                                SetRemoved: []),
                        ]),
                ]),
            Locations: new LocationsDiffSection(
                [],
                [],
                [
                    new LocationModification(
                        "shoreline",
                        "Shoreline",
                        Base: new LocationBaseDiff(
                            [],
                            AccessKeys: new MongoIdSetDiff([TestSptDataBuilder.Dorm206KeyId], []),
                            AccessKeysPvE: new MongoIdSetDiff([], []),
                            AccessRequirements: []),
                        StaticLoot: null,
                        StaticAmmo: null,
                        LooseLoot: null,
                        StaticContainers: null),
                ]),
            Quests: new QuestsDiffSection(
                [],
                [],
                [
                    new QuestModification(
                        TestSptDataBuilder.QuestDebutId,
                        "Debut",
                        TestSptDataBuilder.TraderPraporId,
                        "Prapor",
                        [],
                        new QuestConditionStageDiff([], [], []),
                        new QuestConditionStageDiff([], [], [new QuestConditionModification("c1", condBefore, condAfter)]),
                        new QuestConditionStageDiff([], [], []),
                        new QuestConditionStageDiff([], [], []),
                        new QuestRewardStageDiff([], [], []),
                        new QuestRewardStageDiff([], [], [new QuestRewardModification(rewardBefore, rewardAfter)]),
                        new QuestRewardStageDiff([], [], [])),
                ]),
            Traders: new TradersDiffSection(
                [],
                [],
                [
                    new TraderModification(
                        TestSptDataBuilder.TraderPraporId,
                        "Prapor",
                        Base: new TraderBaseDiff(
                            [],
                            ItemsBuyCategory: new MongoIdSetDiff([TestSptDataBuilder.HbKeysCatId], []),
                            ItemsBuyIdList: new MongoIdSetDiff([], []),
                            ItemsBuyProhibitedCategory: new MongoIdSetDiff([], []),
                            ItemsBuyProhibitedIdList: new MongoIdSetDiff([], []),
                            [],
                            [],
                            new MongoIdSetDiff([], []),
                            [],
                            new MongoIdSetDiff([], []),
                            new MongoIdSetDiff([], [])),
                        Offers: new TraderOffersDiff(
                            [],
                            [],
                            [new TraderOfferModification(TestSptDataBuilder.Dorm206KeyId, "Dorm room 206 key", offerBefore, offerAfter)]),
                        Suits: null,
                        Services: null),
                ]),
            Hideout: new HideoutDiffSection(
                [],
                [],
                [],
                [],
                [],
                [],
                [],
                AddedScavRecipes:
                [
                    new HideoutScavRecipeSummaryEntry(
                        TestSptDataBuilder.HideoutScavRecipeId,
                        2500,
                        new SortedDictionary<string, ScavRecipeProductRange>(StringComparer.Ordinal)
                        {
                            ["Common"] = new ScavRecipeProductRange(1, 2),
                        }),
                ],
                RemovedScavRecipes: [],
                ModifiedScavRecipes: [],
                AddedCustomisations:
                [
                    new HideoutCustomisationSummaryEntry(
                        TestSptDataBuilder.HideoutCustomisationSlotId,
                        "Slot",
                        "poster",
                        "Poster_Workbench_1",
                        true,
                        null,
                        null,
                        10,
                        "Workbench"),
                ],
                RemovedCustomisations: [],
                ModifiedCustomisations:
                [
                    new HideoutCustomisationModification(
                        TestSptDataBuilder.HideoutCustomisationFloorId,
                        "Global",
                        "Floor_Tile",
                        "Config Referenced Jacket",
                        [new ScalarFieldChange("IsEnabled", "true", "false")],
                        0,
                        0),
                ]),
            Globals: new GlobalsDiffSection(
                [],
                [],
                [],
                [
                    new WeaponMasteringModification(
                        "CustomRifle",
                        [],
                        new MongoIdSetDiff([TestSptDataBuilder.WeaponItemId], [])),
                ],
                [],
                [],
                [],
                [],
                [],
                [],
                [],
                [],
                [],
                []),
            Bots: new BotsDiffSection(
                [],
                [],
                [],
                [
                    new BotTypeModification(
                        "assault",
                        [],
                        [],
                        [],
                        [],
                        [
                            new BotModSlotDiff(
                                TestSptDataBuilder.WeaponItemId,
                                "Custom Rifle",
                                "mod_muzzle",
                                new MongoIdSetDiff([TestSptDataBuilder.SuppressorItemId], [])),
                        ],
                        [],
                        []),
                ]),
            Impact: null)
        {
            NameResolver = resolver,
        };

        var resolvedMd = MarkdownDiffRenderer.Render(report);

        // SetChanged & MongoIdSetDiff resolved to display names while unknown ID stays raw without duplication
        Assert.Contains($"Dorm room 206 key (`{TestSptDataBuilder.Dorm206KeyId.Value}`)", resolvedMd, StringComparison.Ordinal);
        Assert.Contains($"Keys Handbook (`{TestSptDataBuilder.HbKeysCatId.Value}`)", resolvedMd, StringComparison.Ordinal);
        Assert.Contains($"`{unknownId.Value}`", resolvedMd, StringComparison.Ordinal);
        Assert.DoesNotContain($"{unknownId.Value} (`{unknownId.Value}`)", resolvedMd, StringComparison.Ordinal);

        // Trader offer cost delta resolved instead of degenerate "LL1 -> LL1"
        Assert.DoesNotContain("LL1 -> LL1", resolvedMd, StringComparison.Ordinal);
        Assert.Contains("12000", resolvedMd, StringComparison.Ordinal);
        Assert.Contains("15000", resolvedMd, StringComparison.Ordinal);

        // Globals mastering templates & Bots mod items resolved
        Assert.Contains($"Custom Rifle (`{TestSptDataBuilder.WeaponItemId.Value}`)", resolvedMd, StringComparison.Ordinal);
        Assert.Contains($"mod_suppressor (`{TestSptDataBuilder.SuppressorItemId.Value}`)", resolvedMd, StringComparison.Ordinal);

        // Hideout scav recipe & customisations resolved
        Assert.Contains($"Moonshine Scav Run (`{TestSptDataBuilder.HideoutScavRecipeId.Value}`)", resolvedMd, StringComparison.Ordinal);
        Assert.Contains("Common: 1..2", resolvedMd, StringComparison.Ordinal);
        Assert.Contains("Workbench", resolvedMd, StringComparison.Ordinal);
        Assert.Contains("Config Referenced Jacket", resolvedMd, StringComparison.Ordinal);

        // Quest condition & reward sub-bullets resolve targets via NameResolver
        Assert.Contains($"- **[Modified]** `HandoverItem` (Dorm room 206 key (`{TestSptDataBuilder.Dorm206KeyId.Value}`))", resolvedMd, StringComparison.Ordinal);
        Assert.Contains($"- **[Modified]** `Item`: Dorm room 206 key (`{TestSptDataBuilder.Dorm206KeyId.Value}`)", resolvedMd, StringComparison.Ordinal);

        // Null NameResolver must fall back cleanly to raw IDs without throwing
        var fallbackMd = MarkdownDiffRenderer.Render(report with { NameResolver = null });
        Assert.Contains(TestSptDataBuilder.Dorm206KeyId.Value, fallbackMd, StringComparison.Ordinal);
        Assert.Contains(TestSptDataBuilder.HbKeysCatId.Value, fallbackMd, StringComparison.Ordinal);
        Assert.Contains(TestSptDataBuilder.HideoutScavRecipeId.Value, fallbackMd, StringComparison.Ordinal);
        Assert.DoesNotContain("Moonshine Scav Run", fallbackMd, StringComparison.Ordinal);
        Assert.Contains($"- **[Modified]** `HandoverItem` (`{TestSptDataBuilder.Dorm206KeyId.Value}`)", fallbackMd, StringComparison.Ordinal);
        Assert.Contains($"- **[Modified]** `Item`: `{TestSptDataBuilder.Dorm206KeyId.Value}`", fallbackMd, StringComparison.Ordinal);

        // NameResolver must never leak into JSON output
        var json = JsonDiffRenderer.Render(report);
        Assert.DoesNotContain("nameResolver", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MarkdownDiffRenderer_Caps_Inline_SetChanged_And_MultisetChanged_And_Expands_With_Full()
    {
        var setAdded = Enumerable.Range(0, 12).Select(i => FakeId(0x7100 + i)).ToArray();
        var multisetDeltas = Enumerable.Range(0, 7)
            .Select(i => new MultisetCountDelta($"slot_{i:D2}", 1, 2))
            .ToArray();

        var report = new DiffReport(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: [],
            UnresolvedParentFilters: [],
            Items: null,
            Economy: null,
            Configs: new ConfigsDiffSection(
                [],
                [],
                [
                    new ConfigFileDiff(
                        "item.json",
                        [
                            new JsonValueChange("blacklist", JsonChangeKind.SetChanged, SetAdded: setAdded, SetRemoved: []),
                            new JsonValueChange("rewards", JsonChangeKind.MultisetChanged, MultisetDeltas: multisetDeltas),
                        ]),
                ]),
            Locations: null,
            Quests: null,
            Traders: null,
            Hideout: null,
            Globals: null,
            Bots: null,
            Impact: new ImpactReport(0, 0, 0, [], [])
            {
                ConfiguredScanDirCount = 1,
                SkippedDllCount = 0,
            });

        var defaultMd = MarkdownDiffRenderer.Render(report);
        Assert.Contains("... +2 more (pass `--full` to expand)", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeId(0x710b).Value, defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("slot_06", defaultMd, StringComparison.Ordinal);
        // Non-DLL 0-file ScanWarning surfaced in header, summary, and Mod Impact
        Assert.Contains("Scanned 0 source or config files in the configured scan directory", defaultMd, StringComparison.Ordinal);
        Assert.Contains("No impact alerts (warning: 0 source or config files were scanned", defaultMd, StringComparison.Ordinal);

        var fullMd = MarkdownDiffRenderer.Render(report, fullMarkdown: true);
        Assert.DoesNotContain("pass `--full` to expand", fullMd, StringComparison.Ordinal);
        Assert.DoesNotContain("omitted", fullMd, StringComparison.Ordinal);
        Assert.Contains(FakeId(0x710b).Value, fullMd, StringComparison.Ordinal);
        Assert.Contains("slot_06", fullMd, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownDiffRenderer_Renders_ThirdPlus_QuestCondition_Target_Deltas_And_MultiIngredient_Barter_Deltas()
    {
        using var builder = new TestSptDataBuilder();
        var dir = builder.BuildDefaultDataset();
        var snap = SptDataLoader.LoadFromDirectory(dir);
        var resolver = new DiffNameResolver(snap, snap);

        using var emptyDoc = JsonDocument.Parse("{}");
        var emptyObj = emptyDoc.RootElement.Clone();

        var condBefore = new QuestCondition(
            "c_multi",
            "HandoverItem",
            [TestSptDataBuilder.Dorm206KeyId.Value, TestSptDataBuilder.RigItemId.Value, TestSptDataBuilder.WeaponItemId.Value],
            1,
            ">=",
            true,
            [],
            [],
            emptyObj);
        var condAfter = condBefore with
        {
            Targets = [TestSptDataBuilder.Dorm206KeyId.Value, TestSptDataBuilder.RigItemId.Value, TestSptDataBuilder.AmmoItemId.Value],
        };

        var barterOfferBefore = new TraderOffer(
            TestSptDataBuilder.Dorm206KeyId,
            1,
            new TraderOfferUpd(null, 1, true, null, null, null, null),
            [],
            [
                [
                    new TraderBarterRequirement(TestSptDataBuilder.RoubleItemId, 1000, null, null, null),
                    new TraderBarterRequirement(TestSptDataBuilder.RigItemId, 1, null, null, null),
                    new TraderBarterRequirement(TestSptDataBuilder.WeaponItemId, 1, null, null, null),
                ],
                [
                    new TraderBarterRequirement(TestSptDataBuilder.EncryptedCassetteItemId, 2, null, null, null),
                ],
            ],
            []);
        var barterOfferAfter = barterOfferBefore with
        {
            BarterGroups =
            [
                [
                    new TraderBarterRequirement(TestSptDataBuilder.RoubleItemId, 1000, null, null, null),
                    new TraderBarterRequirement(TestSptDataBuilder.RigItemId, 1, null, null, null),
                    new TraderBarterRequirement(TestSptDataBuilder.WeaponItemId, 2, null, null, null),
                ],
                [
                    new TraderBarterRequirement(TestSptDataBuilder.EncryptedCassetteItemId, 3, null, null, null),
                ],
            ],
        };

        var report = new DiffReport(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: [],
            UnresolvedParentFilters: [],
            Items: null,
            Economy: null,
            Configs: null,
            Locations: null,
            Quests: new QuestsDiffSection(
                [],
                [],
                [
                    new QuestModification(
                        TestSptDataBuilder.QuestDebutId,
                        "Debut",
                        TestSptDataBuilder.TraderPraporId,
                        "Prapor",
                        [],
                        new QuestConditionStageDiff([], [], []),
                        new QuestConditionStageDiff([], [], [new QuestConditionModification("c_multi", condBefore, condAfter)]),
                        new QuestConditionStageDiff([], [], []),
                        new QuestConditionStageDiff([], [], []),
                        new QuestRewardStageDiff([], [], []),
                        new QuestRewardStageDiff([], [], []),
                        new QuestRewardStageDiff([], [], [])),
                ]),
            Traders: new TradersDiffSection(
                [],
                [],
                [
                    new TraderModification(
                        TestSptDataBuilder.TraderPraporId,
                        "Prapor",
                        Base: null,
                        Offers: new TraderOffersDiff(
                            Added: [new TraderOfferCountDelta(barterOfferAfter, "Dorm room 206 key", 0, 1)],
                            Removed: [],
                            Modified: [new TraderOfferModification(TestSptDataBuilder.Dorm206KeyId, "Dorm room 206 key", barterOfferBefore, barterOfferAfter)]),
                        Suits: null,
                        Services: null),
                ]),
            Hideout: null,
            Globals: null,
            Bots: null,
            Impact: null)
        {
            NameResolver = resolver,
        };

        var md = MarkdownDiffRenderer.Render(report);

        // Quest condition delta must show the actual 3rd-index added/removed targets (not identical [T1, T2] -> [T1, T2])
        Assert.Contains($"5.45x39mm BP gs (`{TestSptDataBuilder.AmmoItemId.Value}`)", md, StringComparison.Ordinal);
        Assert.Contains($"Custom Rifle (`{TestSptDataBuilder.WeaponItemId.Value}`)", md, StringComparison.Ordinal);
        Assert.DoesNotContain(
            $"targets [Dorm room 206 key (`{TestSptDataBuilder.Dorm206KeyId.Value}`), Tactical Rig (`{TestSptDataBuilder.RigItemId.Value}`)] -> [Dorm room 206 key (`{TestSptDataBuilder.Dorm206KeyId.Value}`), Tactical Rig (`{TestSptDataBuilder.RigItemId.Value}`)]",
            md,
            StringComparison.Ordinal);

        // Trader offer must retain 3rd barter ingredient and 2nd barter group in both [Added] and [Modified] cost delta
        Assert.Contains("1 Custom Rifle", md, StringComparison.Ordinal);
        Assert.Contains("2 Custom Rifle", md, StringComparison.Ordinal);
        Assert.Contains("2 Cassette", md, StringComparison.Ordinal);
        Assert.Contains("3 Cassette", md, StringComparison.Ordinal);
        Assert.Contains("cost ", md, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownDiffRenderer_Caps_Impact_Alerts_Per_Kind_Orders_NonLocation_Details_First_Renders_Gap4_And_Gap5_Notes_And_Expands_Under_Full()
    {
        var alerts = new List<ImpactAlert>();

        // Action Required: 2 Removed + 28 BrokenId + 2 Reparented = 32 total
        for (var i = 0; i < 2; i++)
        {
            alerts.Add(new ImpactAlert(
                ImpactAlertKind.Removed,
                FakeId(0x9100 + i).Value,
                "Item",
                $"RemovedItem_{i:D2}",
                [new SourceProvenance("src/Mod.cs", i + 1)],
                [$"Removed in after snapshot (Item: RemovedItem_{i:D2})."]));
        }

        for (var i = 0; i < 28; i++)
        {
            alerts.Add(new ImpactAlert(
                ImpactAlertKind.BrokenId,
                FakeId(0x9200 + i).Value,
                null,
                null,
                [new SourceProvenance("src/Mod.cs", 10 + i)],
                ["Referenced 24-hex MongoId does not exist in before or after snapshot."]));
        }

        for (var i = 0; i < 2; i++)
        {
            alerts.Add(new ImpactAlert(
                ImpactAlertKind.Reparented,
                FakeId(0x9300 + i).Value,
                "Customization",
                $"ReparentedClothing_{i:D2}",
                [new SourceProvenance("src/Mod.cs", 50 + i)],
                [$"Customization parent changed: UpperBody -> LowerBody ({i:D2})."]));
        }

        // Review Changes: 27 Modified alerts; Mod_00 has 12 details (locations sandwiched before hideout/configs) + 5 provenance entries
        var mod0Details = new[]
        {
            "items: _props.Weight: 0.01 -> 0.05",
            "economy: flea price: 1000 -> 2000 RUB (+1000 RUB, +100%)",
            "quests (AvailableForFinish): HandoverItem (>=): 1 -> 2",
            "locations (Customs): staticLoot in Jacket (share 1% -> 2%, weight 10 -> 20)",
            "locations (Factory): staticLoot in Jacket (share 1% -> 2%, weight 10 -> 20)",
            "locations (Interchange): staticLoot in Jacket (share 1% -> 2%, weight 10 -> 20)",
            "locations (Lighthouse): staticLoot in Jacket (share 1% -> 2%, weight 10 -> 20)",
            "locations (Reserve): staticLoot in Jacket (share 1% -> 2%, weight 10 -> 20)",
            "locations (Shoreline): staticLoot in Jacket (share 1% -> 2%, weight 10 -> 20)",
            "locations (Woods): staticLoot in Jacket (share 1% -> 2%, weight 10 -> 20)",
            "hideout (Workbench): craft recipe added (none -> x1, 3600s)",
            "configs (item.json): blacklist: added 100000000000000000008000",
        };
        var mod0Provenance = new[]
        {
            new SourceProvenance("src/A.cs", 1),
            new SourceProvenance("src/B.cs", 2),
            new SourceProvenance("src/C.cs", 3),
            new SourceProvenance("src/D.cs", 4),
            new SourceProvenance("src/E.cs", 5),
        };
        alerts.Add(new ImpactAlert(
            ImpactAlertKind.Modified,
            FakeId(0x9400).Value,
            "Item",
            "ModifiedItem_00",
            mod0Provenance,
            mod0Details));

        // Mod_01 has <= 8 details (3 total), with locations appearing ahead of bots in input
        alerts.Add(new ImpactAlert(
            ImpactAlertKind.Modified,
            FakeId(0x9401).Value,
            "Item",
            "ModifiedItem_01",
            [new SourceProvenance("src/Mod.cs", 71)],
            [
                "locations (Streets of Tarkov): looseLoot spawnpoints 1 -> 2 (expectedUnits 0.1 -> 0.2)",
                "bots (assault): Equipment (TacticalVest) weight 100 -> 150",
            ]));

        for (var i = 2; i < 27; i++)
        {
            alerts.Add(new ImpactAlert(
                ImpactAlertKind.Modified,
                FakeId(0x9400 + i).Value,
                "Item",
                $"ModifiedItem_{i:D2}",
                [new SourceProvenance("src/Mod.cs", 70 + i)],
                [$"items: _props.Ergonomics: {i} -> {i + 1}"]));
        }

        // Informational: 26 NewWatchedDescendant alerts
        for (var i = 0; i < 26; i++)
        {
            alerts.Add(new ImpactAlert(
                ImpactAlertKind.NewWatchedDescendant,
                FakeId(0x9500 + i).Value,
                "Item",
                $"NewDescItem_{i:D2}",
                [new SourceProvenance("mod.watch.jsonc", null)],
                ["New Item added under watched parent 'Key'."]));
        }

        var verifiedRef = new VerifiedEntityRef(
            FakeId(0x9600),
            "ItemSlot",
            "Custom Rifle (mod_pistol_grip)",
            [
                new SourceProvenance("db/a.json", 10),
                new SourceProvenance("db/b.json", 20),
                new SourceProvenance("db/c.json", 30),
                new SourceProvenance("db/d.json", 40),
            ]);

        var symbolicHint =
            "Detected 3 symbolic SPT enum reference(s) (ItemTpl: 2, ConfigTypes: 1) in source files. Symbolic enums are not resolved to 24-hex MongoIds; add watchedConfigs (ragfair.json), watchedParents, or watchedIds in mod.watch.jsonc to track those targets.";

        var impact = new ImpactReport(
            ScannedFileCount: 8,
            DistinctReferencedIdCount: 86,
            VerifiedIdCount: 58,
            VerifiedIds: [verifiedRef],
            Alerts: alerts)
        {
            ConfiguredScanDirCount = 1,
            SuppressedModDeclaredIdCount = 42,
            SymbolicReferenceHint = symbolicHint,
        };

        var report = new DiffReport(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: [],
            UnresolvedParentFilters: [],
            Items: null,
            Economy: null,
            Configs: null,
            Locations: null,
            Quests: null,
            Traders: null,
            Hideout: null,
            Globals: null,
            Bots: null,
            Impact: impact);

        var defaultMd = MarkdownDiffRenderer.Render(report);
        Assert.DoesNotContain("\r\n", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", defaultMd, StringComparison.Ordinal);

        // Gap 4 & Gap 5 diagnostic notes rendered in Mod Impact header
        Assert.Contains("Suppressed 42 mod-declared self-ID(s) from `BrokenId` checks.", defaultMd, StringComparison.Ordinal);
        Assert.Contains("Detected 3 symbolic SPT enum reference(s) (ItemTpl: 2, ConfigTypes: 1)", defaultMd, StringComparison.Ordinal);
        Assert.Contains("ragfair.json", defaultMd, StringComparison.Ordinal);

        // Full tier headings preserve total counts across all kinds in each tier
        Assert.Contains("#### Action Required (32)", defaultMd, StringComparison.Ordinal);
        Assert.Contains("#### Review Changes (27)", defaultMd, StringComparison.Ordinal);
        Assert.Contains("#### Informational (26)", defaultMd, StringComparison.Ordinal);

        // Per-kind 25 cap: BrokenId capped at 25 (3 omitted), while BOTH Removed and BOTH Reparented remain visible!
        Assert.Contains($"- **[Removed]** `{FakeId(0x9100).Value}`", defaultMd, StringComparison.Ordinal);
        Assert.Contains($"- **[Removed]** `{FakeId(0x9101).Value}`", defaultMd, StringComparison.Ordinal);
        Assert.Contains($"- **[BrokenId]** `{FakeId(0x9200 + 24).Value}`", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain($"- **[BrokenId]** `{FakeId(0x9200 + 25).Value}`", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain($"- **[BrokenId]** `{FakeId(0x9200 + 27).Value}`", defaultMd, StringComparison.Ordinal);
        Assert.Contains("3 more [BrokenId] alert(s) omitted (pass `--full` to expand)", defaultMd, StringComparison.Ordinal);

        var brokenOmittedIdx = defaultMd.IndexOf("3 more [BrokenId] alert(s) omitted", StringComparison.Ordinal);
        var reparented0Idx = defaultMd.IndexOf($"- **[Reparented]** `{FakeId(0x9300).Value}`", StringComparison.Ordinal);
        var reparented1Idx = defaultMd.IndexOf($"- **[Reparented]** `{FakeId(0x9301).Value}`", StringComparison.Ordinal);
        Assert.True(brokenOmittedIdx > 0);
        Assert.True(reparented0Idx > brokenOmittedIdx, "Expected [Reparented] alerts to remain visible after capped [BrokenId] alerts.");
        Assert.True(reparented1Idx > reparented0Idx);

        // Review Changes and Informational each cap at 25 per kind
        Assert.Contains("ModifiedItem_24", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("ModifiedItem_25", defaultMd, StringComparison.Ordinal);
        Assert.Contains("2 more [Modified] alert(s) omitted (pass `--full` to expand)", defaultMd, StringComparison.Ordinal);

        Assert.Contains("NewDescItem_24", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("NewDescItem_25", defaultMd, StringComparison.Ordinal);
        Assert.Contains("1 more [NewWatchedDescendant] alert(s) omitted (pass `--full` to expand)", defaultMd, StringComparison.Ordinal);

        // Per-alert 8-line detail cap orders all 5 non-locations lines ahead of the 3 kept locations lines (4 omitted)
        var itemsIdx = defaultMd.IndexOf("  - items: _props.Weight: 0.01 -> 0.05", StringComparison.Ordinal);
        var econIdx = defaultMd.IndexOf("  - economy: flea price: 1000 -> 2000 RUB", StringComparison.Ordinal);
        var questIdx = defaultMd.IndexOf("  - quests (AvailableForFinish): HandoverItem (>=): 1 -> 2", StringComparison.Ordinal);
        var hideoutIdx = defaultMd.IndexOf("  - hideout (Workbench): craft recipe added", StringComparison.Ordinal);
        var configIdx = defaultMd.IndexOf("  - configs (item.json): blacklist:", StringComparison.Ordinal);
        var locCustomsIdx = defaultMd.IndexOf("  - locations (Customs):", StringComparison.Ordinal);
        var locInterchangeIdx = defaultMd.IndexOf("  - locations (Interchange):", StringComparison.Ordinal);
        var detailOmittedIdx = defaultMd.IndexOf("  - _... 4 more detail line(s) omitted (pass `--full` to expand)._", StringComparison.Ordinal);

        Assert.True(itemsIdx > 0 && econIdx > itemsIdx && questIdx > econIdx && hideoutIdx > questIdx && configIdx > hideoutIdx);
        Assert.True(locCustomsIdx > configIdx && locInterchangeIdx > locCustomsIdx);
        Assert.True(detailOmittedIdx > locInterchangeIdx);
        Assert.DoesNotContain("locations (Lighthouse):", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("locations (Woods):", defaultMd, StringComparison.Ordinal);

        // Mod_01 (<= 8 details) also orders non-locations bots delta ahead of locations delta
        var botsIdx = defaultMd.IndexOf("  - bots (assault): Equipment (TacticalVest)", StringComparison.Ordinal);
        var streetsIdx = defaultMd.IndexOf("  - locations (Streets of Tarkov): looseLoot", StringComparison.Ordinal);
        Assert.True(botsIdx > 0 && streetsIdx > botsIdx);

        // Default provenance truncates > 3 entries
        Assert.Contains("[src/A.cs:1, src/B.cs:2, src/C.cs:3 (+2 more)]", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("src/E.cs:5", defaultMd, StringComparison.Ordinal);
        Assert.Contains("db/a.json:10, db/b.json:20, db/c.json:30 (+1 more)", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("db/d.json:40", defaultMd, StringComparison.Ordinal);

        // --full expands all alerts, details, and provenance lists with ZERO "omitted" or "pass `--full` to expand"
        var fullMd = MarkdownDiffRenderer.Render(report, fullMarkdown: true);
        Assert.DoesNotContain("\r\n", fullMd, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", fullMd, StringComparison.Ordinal);
        Assert.DoesNotContain("omitted", fullMd, StringComparison.Ordinal);
        Assert.DoesNotContain("pass `--full` to expand", fullMd, StringComparison.Ordinal);
        Assert.DoesNotContain("(+2 more)", fullMd, StringComparison.Ordinal);
        Assert.DoesNotContain("(+1 more)", fullMd, StringComparison.Ordinal);

        Assert.Contains($"- **[BrokenId]** `{FakeId(0x9200 + 27).Value}`", fullMd, StringComparison.Ordinal);
        Assert.Contains("ModifiedItem_26", fullMd, StringComparison.Ordinal);
        Assert.Contains("NewDescItem_25", fullMd, StringComparison.Ordinal);
        Assert.Contains("locations (Woods): staticLoot in Jacket", fullMd, StringComparison.Ordinal);
        Assert.Contains("[src/A.cs:1, src/B.cs:2, src/C.cs:3, src/D.cs:4, src/E.cs:5]", fullMd, StringComparison.Ordinal);
        Assert.Contains("db/a.json:10, db/b.json:20, db/c.json:30, db/d.json:40", fullMd, StringComparison.Ordinal);
        Assert.Contains("Suppressed 42 mod-declared self-ID(s) from `BrokenId` checks.", fullMd, StringComparison.Ordinal);
        Assert.Contains("Detected 3 symbolic SPT enum reference(s)", fullMd, StringComparison.Ordinal);

        // When SuppressedModDeclaredIdCount == 0 and SymbolicReferenceHint == null, neither Note nor Hint appears
        var quietMd = MarkdownDiffRenderer.Render(
            report with
            {
                Impact = impact with { SuppressedModDeclaredIdCount = 0, SymbolicReferenceHint = null },
            });
        Assert.DoesNotContain("- **Note:**", quietMd, StringComparison.Ordinal);
        Assert.DoesNotContain("- **Hint:**", quietMd, StringComparison.Ordinal);

        // JSON stays 100% lossless and schema-valid with zero leaked diagnostic fields
        var json = JsonDiffRenderer.Render(report);
        Assert.DoesNotContain("suppressedModDeclaredIdCount", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("symbolicReferenceHint", json, StringComparison.OrdinalIgnoreCase);
        using (var doc = JsonDocument.Parse(json))
        {
            var impactEl = doc.RootElement.GetProperty("impact");
            Assert.Equal(85, impactEl.GetProperty("alerts").GetArrayLength());
            var mod0Json = impactEl.GetProperty("alerts").EnumerateArray().First(el => el.GetProperty("target").GetString() == FakeId(0x9400).Value);
            Assert.Equal(12, mod0Json.GetProperty("details").GetArrayLength());
            Assert.Equal(5, mod0Json.GetProperty("provenance").GetArrayLength());
        }

        var pwshExe = ResolvePwshExecutable();
        if (pwshExe is not null)
        {
            var schemaPath = Path.Combine(GetRepoRoot(), "schemas", "diff-report.v2.schema.json");
            Assert.True(RunPwshTestJson(pwshExe, json, schemaPath, out var schemaErr), $"Impact report failed v2 JSON schema validation: {schemaErr}");
        }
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

    private static bool RunPwshTestJson(string pwshExe, string jsonPayload, string schemaPath, out string stderr)
    {
        var tempJsonPath = Path.Combine(Path.GetTempPath(), $"spt_schema_check_{Guid.NewGuid():N}.json");
        File.WriteAllText(tempJsonPath, jsonPayload, new UTF8Encoding(false));
        try
        {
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
                $"Test-Json -Path '{tempJsonPath.Replace("'", "''", StringComparison.Ordinal)}' -SchemaFile '{schemaPath.Replace("'", "''", StringComparison.Ordinal)}' -ErrorAction SilentlyContinue");

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start pwsh process.");
            var stdout = proc.StandardOutput.ReadToEnd().Trim();
            stderr = proc.StandardError.ReadToEnd().Trim();
            proc.WaitForExit(15_000);
            return proc.ExitCode == 0 && string.Equals(stdout, "True", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(tempJsonPath))
            {
                File.Delete(tempJsonPath);
            }
        }
    }

    private static DiffReport BuildComprehensiveDiffReport()
    {
        using var emptyDoc = JsonDocument.Parse("{}");
        using var zeroDoc = JsonDocument.Parse("0");
        using var numBeforeDoc = JsonDocument.Parse("10");
        using var numAfterDoc = JsonDocument.Parse("25");
        using var nullDoc = JsonDocument.Parse("null");

        var emptyObj = emptyDoc.RootElement.Clone();
        var zeroNum = zeroDoc.RootElement.Clone();
        var beforeNum = numBeforeDoc.RootElement.Clone();
        var afterNum = numAfterDoc.RootElement.Clone();
        var nullEl = nullDoc.RootElement.Clone();

        var items = new ItemsDiffSection(
            Added:
            [
                new ItemSummaryEntry(
                    FakeId(0x0101),
                    "key_added",
                    "Added Key",
                    "AddKey",
                    "Item",
                    TestSptDataBuilder.MechKeyNodeId,
                    "Mechanical keys"),
            ],
            Removed:
            [
                new ItemSummaryEntry(
                    FakeId(0x0102),
                    "key_removed",
                    "Removed Key",
                    "RemKey",
                    "Item",
                    null,
                    null),
            ],
            Modified:
            [
                new ItemModification(
                    TestSptDataBuilder.Dorm206KeyId,
                    "key_dorm_206",
                    "Dorm room 206 key",
                    "Dorm 206",
                    "Item",
                    SpineChanges:
                    [
                        new ScalarFieldChange("MaxUses", "40", "25"),
                    ],
                    PropsChanges:
                    [
                        new JsonValueChange("Weight", JsonChangeKind.Modified, BeforeValue: beforeNum, AfterValue: afterNum),
                        new JsonValueChange("ExtraTag", JsonChangeKind.Added, AfterValue: nullEl),
                        new JsonValueChange(
                            "Grids[1].filters[0].Filter",
                            JsonChangeKind.SetChanged,
                            SetAdded: [FakeId(0x0201)],
                            SetRemoved: [FakeId(0x0202)]),
                        new JsonValueChange(
                            "Slots",
                            JsonChangeKind.MultisetChanged,
                            MultisetDeltas: [new MultisetCountDelta("slot_a", 1, 2)]),
                    ]),
            ],
            Reparentings:
            [
                new ItemReparentingGroup(
                    TestSptDataBuilder.KeyNodeId,
                    "Key",
                    TestSptDataBuilder.MechKeyNodeId,
                    "Mechanical keys",
                    1,
                    [TestSptDataBuilder.Dorm206KeyId]),
            ],
            BulkPropertyRollups:
            [
                new BulkPropertyRollup(
                    "RagfairLevelToTrade",
                    JsonChangeKind.Added,
                    120,
                    AfterValue: zeroNum),
            ]);

        var economy = new EconomyDiffSection(
            AddedCategories: [new HandbookCategoryEntry(FakeId(0x0301), "New Cat", TestSptDataBuilder.HbRootCatId, "Gear")],
            RemovedCategories: [new HandbookCategoryEntry(FakeId(0x0302), "Old Cat", null, null)],
            ModifiedCategories:
            [
                new HandbookCategoryModification(
                    TestSptDataBuilder.HbKeysCatId,
                    "Keys Handbook",
                    TestSptDataBuilder.HbRootCatId,
                    "Gear",
                    FakeId(0x0301),
                    "New Cat"),
            ],
            AddedHandbookItems: [new HandbookItemEntry(FakeId(0x0101), "Added Key", TestSptDataBuilder.HbKeysCatId, "Keys Handbook", 15000)],
            RemovedHandbookItems: [new HandbookItemEntry(FakeId(0x0102), "Removed Key", TestSptDataBuilder.HbKeysCatId, "Keys Handbook", 8000)],
            ModifiedHandbookItems:
            [
                new HandbookItemModification(
                    TestSptDataBuilder.Dorm206KeyId,
                    "Dorm room 206 key",
                    CategoryMove: new HandbookCategoryModification(
                        TestSptDataBuilder.Dorm206KeyId,
                        "Dorm room 206 key",
                        TestSptDataBuilder.HbRootCatId,
                        "Gear",
                        TestSptDataBuilder.HbKeysCatId,
                        "Keys Handbook"),
                    PriceChange: new PriceDelta(10000, 12500, 2500, 25.0)),
            ],
            AddedFleaPrices: [new FleaPriceEntry(FakeId(0x0101), "Added Key", 22000)],
            RemovedFleaPrices: [new FleaPriceEntry(FakeId(0x0102), "Removed Key", 9000)],
            ModifiedFleaPrices:
            [
                new FleaPriceModification(
                    TestSptDataBuilder.Dorm206KeyId,
                    "Dorm room 206 key",
                    new PriceDelta(0, 18000, 18000, null)),
            ]);

        var configs = new ConfigsDiffSection(
            AddedFiles: ["newconfig.json"],
            RemovedFiles: ["legacy.json"],
            ModifiedFiles:
            [
                new ConfigFileDiff(
                    "item.json",
                    [
                        new JsonValueChange("blacklist", JsonChangeKind.SetChanged, SetAdded: [FakeId(0x0401)], SetRemoved: []),
                    ]),
            ]);

        var locations = new LocationsDiffSection(
            AddedMaps: [new LocationSummaryEntry("newmap", "New Map", true)],
            RemovedMaps: [new LocationSummaryEntry("oldmap", "Old Map", false)],
            ModifiedMaps:
            [
                new LocationModification(
                    "shoreline",
                    "Shoreline",
                    Base: new LocationBaseDiff(
                        ScalarChanges:
                        [
                            new ScalarFieldChange("GlobalLootChanceModifier", "0.2", "0.25"),
                            new ScalarFieldChange("LockedByQuest", "false", "true"),
                        ],
                        AccessKeys: new MongoIdSetDiff([TestSptDataBuilder.Dorm206KeyId], []),
                        AccessKeysPvE: new MongoIdSetDiff([], []),
                        AccessRequirements:
                        [
                            new AccessRequirementModeDiff(
                                "menu_PVE",
                                Added: [new AccessRequirementItemEntry(FakeId(0x0101), "Added Key", 1)],
                                Removed: [],
                                Modified: [new AccessRequirementItemModification(TestSptDataBuilder.Dorm206KeyId, "Dorm room 206 key", 1, 2)]),
                        ]),
                    StaticLoot: new StaticLootDiff(
                        AddedContainers:
                        [
                            new StaticContainerPoolEntry(
                                FakeId(0x0501),
                                "Added Safe",
                                2.0,
                                100.0,
                                [new StaticPoolItemEntry(TestSptDataBuilder.Dorm206KeyId, "Dorm room 206 key", 50.0, 0.5, 1.0)]),
                        ],
                        RemovedContainers: [],
                        ModifiedContainers:
                        [
                            new StaticContainerPoolModification(
                                TestSptDataBuilder.JacketContainerId,
                                "Jacket",
                                1.5,
                                2.0,
                                100.0,
                                120.0,
                                DistributionChanged: true,
                                AddedItems: [new StaticPoolItemEntry(FakeId(0x0101), "Added Key", 20.0, 0.166666666667, 0.333333333333)],
                                RemovedItems: [],
                                ModifiedItems:
                                [
                                    new StaticPoolItemModification(
                                        TestSptDataBuilder.Dorm206KeyId,
                                        "Dorm room 206 key",
                                        new StaticPoolItem(40.0, 0.4),
                                        new StaticPoolItem(60.0, 0.5),
                                        0.6,
                                        1.0),
                                ]),
                        ]),
                    StaticAmmo: new StaticAmmoDiff(
                        AddedCalibers: [new StaticAmmoCaliberEntry("Caliber9x19PARA", [new StaticPoolItemEntry(TestSptDataBuilder.AmmoItemId, "5.45x39mm BP gs", 100, 1.0, null)])],
                        RemovedCalibers: [],
                        ModifiedCalibers:
                        [
                            new StaticAmmoCaliberModification(
                                "Caliber545x39",
                                AddedItems: [],
                                RemovedItems: [],
                                ModifiedItems:
                                [
                                    new StaticPoolItemModification(
                                        TestSptDataBuilder.AmmoItemId,
                                        "5.45x39mm BP gs",
                                        new StaticPoolItem(50, 0.5),
                                        new StaticPoolItem(80, 0.8),
                                        null,
                                        null),
                                ]),
                        ]),
                    LooseLoot: new LooseLootDiff(
                        AddedSpawnpoints:
                        [
                            new LooseSpawnEntry(
                                FakeId(0x0101),
                                "Added Key",
                                new LooseSpawnSummary(2, 1, 100, 1.25, 1.25, 1.0, [])),
                        ],
                        RemovedSpawnpoints: [],
                        ModifiedSpawnpoints:
                        [
                            new LooseSpawnModification(
                                TestSptDataBuilder.Dorm206KeyId,
                                "Dorm room 206 key",
                                new LooseSpawnSummary(
                                    3,
                                    1,
                                    150,
                                    1.4,
                                    1.4,
                                    1.0,
                                    [
                                        new LooseChildTreeVariant(
                                            [new CanonicalLootItemNode("mod_scope", TestSptDataBuilder.ScopeItemId, 1, null, true, [])],
                                            1),
                                    ]),
                                new LooseSpawnSummary(4, 1, 200, 1.8, 1.8, 1.0, [])),
                        ],
                        AddedForced: [new ForcedSpawnEntry(TestSptDataBuilder.Dorm206KeyId, "Dorm room 206 key", new ForcedSpawnSummary(1, 1, 1.0, 1.0))],
                        RemovedForced: [],
                        ModifiedForced:
                        [
                            new ForcedSpawnModification(
                                FakeId(0x0101),
                                "Added Key",
                                new ForcedSpawnSummary(1, 0, 0.5, 0.5),
                                new ForcedSpawnSummary(2, 1, 1.5, 1.5)),
                        ]),
                    StaticContainers: new StaticContainersDiff(
                        WeaponDeltas:
                        [
                            new StaticWeaponCountDelta(
                                new StaticWeaponEntry(
                                    TestSptDataBuilder.WeaponItemId,
                                    "fullauto",
                                    [new CanonicalLootItemNode("patron_in_weapon", TestSptDataBuilder.AmmoItemId, 1, null, null, [])]),
                                "Custom Rifle",
                                1,
                                2),
                        ],
                        AddedContainers: [new StaticContainerCountEntry(FakeId(0x0501), "Added Safe", new StaticContainerTplSummary(3, 3, 3.0))],
                        RemovedContainers: [],
                        ModifiedContainers:
                        [
                            new StaticContainerCountModification(
                                TestSptDataBuilder.JacketContainerId,
                                "Jacket",
                                new StaticContainerTplSummary(10, 5, 7.5),
                                new StaticContainerTplSummary(12, 6, 9.0)),
                        ],
                        ForcedDeltas:
                        [
                            new StaticForcedCountDelta(
                                new StaticForcedEntry("forced_container_1", TestSptDataBuilder.JacketContainerId, TestSptDataBuilder.Dorm206KeyId),
                                "Dorm room 206 key",
                                "Jacket",
                                0,
                                1),
                        ]),
                    BossSpawns: new BossSpawnsDiff(
                        Added:
                        [
                            new BossSpawnEntry(
                                "bossPartisan",
                                20,
                                "normal",
                                "followerBully",
                                "normal",
                                "0",
                                "ZoneWoods",
                                120,
                                10,
                                true,
                                false,
                                true,
                                true,
                                true,
                                "trig_1",
                                "interactObject",
                                ["pve"],
                                []),
                        ],
                        Removed: [],
                        Modified:
                        [
                            new BossSpawnModification(
                                new BossSpawnEntry(
                                    "bossSanitar",
                                    30,
                                    "normal",
                                    "followerSanitar",
                                    "normal",
                                    "0",
                                    "ZoneResort",
                                    -1,
                                    0,
                                    false,
                                    true,
                                    false,
                                    false,
                                    false,
                                    "",
                                    "",
                                    ["pve", "regular"],
                                    [new BossSupportEntry("followerSanitar", ["normal"], "2")]),
                                new BossSpawnEntry(
                                    "bossSanitar",
                                    45,
                                    "normal",
                                    "followerSanitar",
                                    "normal",
                                    "0",
                                    "ZoneResort",
                                    -1,
                                    0,
                                    false,
                                    true,
                                    false,
                                    false,
                                    false,
                                    "",
                                    "",
                                    ["pve", "regular"],
                                    [new BossSupportEntry("followerSanitar", ["hard", "normal"], "2,3")])),
                        ]),
                    Extracts: new LocationExtractsDiff(
                        Exits: new LocationExitListDiff(
                            Added: [],
                            Removed: [],
                            Modified:
                            [
                                new LocationExitModification(
                                    new LocationExitEntry("Shoreline_V-Ex", null, null, "Village", 100, 100, 0, null, 0, null, 4, 4, 60, 45, "SharedTimer", "TransferItem", "EXFIL_Item", TestSptDataBuilder.RoubleItemId, 5000, 5000, null, false),
                                    new LocationExitEntry("Shoreline_V-Ex", null, null, "Village", 100, 100, 0, null, 0, null, 4, 4, 60, 45, "SharedTimer", "TransferItem", "EXFIL_Item", TestSptDataBuilder.RoubleItemId, 15000, 12000, null, false),
                                    "money_roubles",
                                    "money_roubles"),
                            ]),
                        SecretExits: new SecretExitListDiff(
                            Added:
                            [
                                new SecretExitDiffEntry(
                                    new SecretExitEntry("shoreline_secret_boat", TestSptDataBuilder.EncryptedCassetteItemId, true, false, 12, 10, true),
                                    "Encrypted Cassette"),
                            ],
                            Removed: [],
                            Modified: []),
                        AllExtracts: new LocationExitListDiff(
                            Added:
                            [
                                new LocationExitDiffEntry(
                                    new LocationExitEntry("Pier_Boat_Key", "Pmc", "exit_pmc_pier_key", "Village", 75, 100, 0, null, 0, null, 0, null, 15, 10, "SharedTimer", "Reference", "EXFIL_Item", TestSptDataBuilder.Dorm206KeyId, 1, 1, "Pockets", false),
                                    "Dorm room 206 key"),
                            ],
                            Removed: [],
                            Modified: []))),
            ]);

        var sampleCondBefore = new QuestCondition("cond_1", "HandoverItem", [TestSptDataBuilder.Dorm206KeyId.Value], 1, ">=", true, [], [], emptyObj);
        var sampleCondAfter = new QuestCondition("cond_1", "HandoverItem", [TestSptDataBuilder.Dorm206KeyId.Value], 2, ">=", false, [], [], emptyObj);
        var sampleRewardBefore = new QuestReward(
            "Item",
            null,
            TestSptDataBuilder.TraderPraporId.Value,
            1,
            true,
            false,
            1,
            null,
            false,
            false,
            ["regular"],
            ["standard"],
            emptyObj,
            [new QuestRewardItemNode(TestSptDataBuilder.Dorm206KeyId, null, new QuestRewardItemUpd(1, true, null, null, null, null), [])]);
        var sampleRewardAfter = sampleRewardBefore with { Value = 2 };

        var quests = new QuestsDiffSection(
            Added:
            [
                new QuestSummaryEntry(FakeId(0x0601), "New Quest", TestSptDataBuilder.TraderPraporId, "Prapor", "Shoreline", "Completion"),
                new QuestSummaryEntry(
                    FakeId(0x0603),
                    "Locate the signal tower",
                    TestSptDataBuilder.TraderStorytellerId,
                    "Storyteller",
                    "Shoreline",
                    "Exploration",
                    IsStoryQuest: true,
                    StoryChapterId: TestSptDataBuilder.StoryChapterTourId,
                    StoryChapterDisplayName: "Tour"),
            ],
            Removed: [new QuestSummaryEntry(FakeId(0x0602), "Old Quest", TestSptDataBuilder.TraderPraporId, "Prapor", "any", "Elimination")],
            Modified:
            [
                new QuestModification(
                    TestSptDataBuilder.QuestDebutId,
                    "Debut",
                    TestSptDataBuilder.TraderPraporId,
                    "Prapor",
                    ScalarChanges: [new ScalarFieldChange("Restartable", "false", "true")],
                    AvailableForStart: new QuestConditionStageDiff([], [], []),
                    AvailableForFinish: new QuestConditionStageDiff([sampleCondAfter], [], [new QuestConditionModification("cond_1", sampleCondBefore, sampleCondAfter)]),
                    FailConditions: new QuestConditionStageDiff([], [sampleCondBefore], []),
                    AutoStart: new QuestConditionStageDiff([sampleCondAfter], [], [new QuestConditionModification("cond_1", sampleCondBefore, sampleCondAfter)]),
                    StartedRewards: new QuestRewardStageDiff([], [], []),
                    SuccessRewards: new QuestRewardStageDiff(
                        [new QuestRewardCountDelta(sampleRewardAfter, 0, 1)],
                        [],
                        [new QuestRewardModification(sampleRewardBefore, sampleRewardAfter)]),
                    FailRewards: new QuestRewardStageDiff([], [new QuestRewardCountDelta(sampleRewardBefore, 1, 0)], [])),
            ]);

        var offerBefore = new TraderOffer(
            TestSptDataBuilder.Dorm206KeyId,
            1,
            new TraderOfferUpd(3, 1, false, null, null, null, null),
            [new TraderOfferChild("mod_scope", TestSptDataBuilder.ScopeItemId, 1, false, null)],
            [[new TraderBarterRequirement(TestSptDataBuilder.RoubleItemId, 12000, null, null, null)]],
            [new TraderQuestUnlock("success", TestSptDataBuilder.QuestDebutId)]);
        var offerAfter = offerBefore with { LoyaltyLevel = 2 };

        var suitBefore = new TraderSuit(
            "suit_offer_1",
            TestSptDataBuilder.SuitUsecId,
            true,
            false,
            false,
            true,
            new TraderSuitRequirements(1, 10, 0.2, TestSptDataBuilder.TraderPraporId, 0, [TestSptDataBuilder.QuestDebutId], [], [new SuitItemRequirement(TestSptDataBuilder.RoubleItemId, 50000, true)], [emptyObj]));
        var suitAfter = suitBefore with { IsActive = false };

        var serviceBefore = new TraderService(
            "ExUsecLoyalty",
            new SortedDictionary<MongoId, double> { [TestSptDataBuilder.RoubleItemId] = 25000 },
            [TestSptDataBuilder.Dorm206KeyId],
            emptyObj);
        var serviceAfter = serviceBefore with
        {
            ItemsToPay = new SortedDictionary<MongoId, double> { [TestSptDataBuilder.RoubleItemId] = 35000 },
        };

        var traders = new TradersDiffSection(
            Added: [new TraderSummaryEntry(FakeId(0x0701), "New Trader", "RUB")],
            Removed: [new TraderSummaryEntry(FakeId(0x0702), "Old Trader", "USD")],
            Modified:
            [
                new TraderModification(
                    TestSptDataBuilder.TraderPraporId,
                    "Prapor",
                    Base: new TraderBaseDiff(
                        ScalarChanges: [new ScalarFieldChange("AvailableInRaid", "false", "true")],
                        ItemsBuyCategory: new MongoIdSetDiff([TestSptDataBuilder.KeyNodeId], []),
                        ItemsBuyIdList: new MongoIdSetDiff([], []),
                        ItemsBuyProhibitedCategory: new MongoIdSetDiff([], []),
                        ItemsBuyProhibitedIdList: new MongoIdSetDiff([], [FakeId(0x0102)]),
                        LoyaltyChanges: [new ScalarFieldChange("LoyaltyLevels[0].BuyPriceCoef", "50", "45")],
                        InsuranceChanges: [new ScalarFieldChange("Insurance.MinPayment", "0", "100")],
                        InsuranceExcludedCategory: new MongoIdSetDiff([], []),
                        RepairChanges: [new ScalarFieldChange("Repair.Quality", "0.7", "0.8")],
                        RepairExcludedCategory: new MongoIdSetDiff([], []),
                        RepairExcludedIdList: new MongoIdSetDiff([], [])),
                    Offers: new TraderOffersDiff(
                        Added: [new TraderOfferCountDelta(offerAfter, "Dorm room 206 key", 0, 1)],
                        Removed: [],
                        Modified: [new TraderOfferModification(TestSptDataBuilder.Dorm206KeyId, "Dorm room 206 key", offerBefore, offerAfter)]),
                    Suits: new TraderSuitsDiff(
                        Added: [new TraderSuitEntry(suitAfter, "USEC Woodland")],
                        Removed: [],
                        Modified: [new TraderSuitModification(TestSptDataBuilder.SuitUsecId, "USEC Woodland", suitBefore, suitAfter)]),
                    Services: new TraderServicesDiff(
                        Added: [serviceAfter],
                        Removed: [],
                        Modified: [new TraderServiceModification("ExUsecLoyalty", serviceBefore, serviceAfter)])),
            ]);

        var impact = new ImpactReport(
            ScannedFileCount: 3,
            DistinctReferencedIdCount: 4,
            VerifiedIdCount: 2,
            VerifiedIds:
            [
                new VerifiedEntityRef(
                    TestSptDataBuilder.Dorm206KeyId,
                    "Item",
                    "Pipe | Key",
                    [new SourceProvenance("src/Mod.cs", 42)]),
            ],
            Alerts:
            [
                new ImpactAlert(
                    ImpactAlertKind.BrokenId,
                    FakeId(0x9999).Value,
                    null,
                    null,
                    [new SourceProvenance("src/Mod.cs", 15)],
                    ["Referenced 24-hex MongoId does not exist in before or after snapshot."]),
                new ImpactAlert(
                    ImpactAlertKind.Removed,
                    FakeId(0x0102).Value,
                    "Item",
                    "Removed Key",
                    [new SourceProvenance("data/keys.jsonc", 8)],
                    ["Removed in after snapshot (Item: Removed Key)."]),
                new ImpactAlert(
                    ImpactAlertKind.Modified,
                    TestSptDataBuilder.Dorm206KeyId.Value,
                    "Item",
                    "Dorm room 206 key",
                    [new SourceProvenance("src/Mod.cs", 42)],
                    ["items: MaxUses; 4 _props change(s)"]),
                new ImpactAlert(
                    ImpactAlertKind.NewWatchedDescendant,
                    FakeId(0x0101).Value,
                    "Item",
                    "Added Key",
                    [new SourceProvenance("watchProfile", null)],
                    ["New Item added under watched parent 'Key'."]),
                new ImpactAlert(
                    ImpactAlertKind.Reparented,
                    TestSptDataBuilder.Dorm206KeyId.Value,
                    "Item",
                    "Dorm room 206 key",
                    [new SourceProvenance("watchProfile", null)],
                    ["Moved out of watched parent 'Key' subtree."]),
            ]);

        var hideout = new HideoutDiffSection(
            SettingsChanges: [new JsonValueChange("gpuBoostRate", JsonChangeKind.Modified, BeforeValue: beforeNum, AfterValue: afterNum)],
            AddedAreas: [new HideoutAreaSummaryEntry(FakeId(0x0701), 10, "Workbench", true, 3)],
            RemovedAreas: [],
            ModifiedAreas:
            [
                new HideoutAreaModification(
                    TestSptDataBuilder.HideoutAreaWorkbenchId,
                    10,
                    "Workbench",
                    [new ScalarFieldChange("NeedsFuel", "true", "false")],
                    0,
                    0,
                    ["2"],
                    [],
                    [new HideoutStageModification("1", [new ScalarFieldChange("ConstructionTime", "1800", "900")], 1, 0, 1, 0, 0, 0)]),
            ],
            AddedRecipes:
            [
                new HideoutRecipeSummaryEntry(
                    TestSptDataBuilder.HideoutRecipeRifleId,
                    10,
                    "Workbench",
                    TestSptDataBuilder.WeaponItemId,
                    "Custom Rifle",
                    1,
                    3600,
                    true),
            ],
            RemovedRecipes: [],
            ModifiedRecipes:
            [
                new HideoutRecipeModification(
                    TestSptDataBuilder.HideoutRecipeRifleId,
                    10,
                    "Workbench",
                    TestSptDataBuilder.WeaponItemId,
                    "Custom Rifle",
                    [new ScalarFieldChange("ProductionTime", "3600", "2400")],
                    1,
                    0),
            ],
            AddedScavRecipes:
            [
                new HideoutScavRecipeSummaryEntry(
                    TestSptDataBuilder.HideoutScavRecipeId,
                    2500,
                    new SortedDictionary<string, ScavRecipeProductRange>(StringComparer.Ordinal)
                    {
                        ["Common"] = new ScavRecipeProductRange(1, 2),
                    }),
            ],
            RemovedScavRecipes: [],
            ModifiedScavRecipes:
            [
                new HideoutScavRecipeModification(
                    TestSptDataBuilder.HideoutScavRecipeId,
                    [new ScalarFieldChange("EndProducts.Common", "1..2", "2..3")],
                    0,
                    0),
            ],
            AddedCustomisations:
            [
                new HideoutCustomisationSummaryEntry(
                    TestSptDataBuilder.HideoutCustomisationFloorId,
                    "Global",
                    "floor",
                    "Floor_Tile",
                    true,
                    TestSptDataBuilder.ConfigReferencedCustId,
                    "Config Referenced Jacket",
                    null,
                    null),
            ],
            RemovedCustomisations: [],
            ModifiedCustomisations:
            [
                new HideoutCustomisationModification(
                    TestSptDataBuilder.HideoutCustomisationSlotId,
                    "Slot",
                    "Poster_Workbench_1",
                    null,
                    [new ScalarFieldChange("IsEnabled", "true", "false")],
                    1,
                    0),
            ]);

        var globals = new GlobalsDiffSection(
            ConfigChanges: [new JsonValueChange("RagFair.minUserLevel", JsonChangeKind.Modified, BeforeValue: beforeNum, AfterValue: afterNum)],
            AddedMastering: [new WeaponMasteringEntry("CustomRifle", 1500, 2500, [TestSptDataBuilder.WeaponItemId])],
            RemovedMastering: [],
            ModifiedMastering:
            [
                new WeaponMasteringModification(
                    "CustomRifle",
                    [new ScalarFieldChange("Level2", "1500", "1600")],
                    new MongoIdSetDiff([TestSptDataBuilder.WeaponItemId], [])),
            ],
            AddedItemPresets:
            [
                new GlobalItemPresetSummaryEntry(
                    TestSptDataBuilder.GlobalWeaponPresetId,
                    "Custom Rifle Default",
                    TestSptDataBuilder.WeaponItemId,
                    "Custom Rifle"),
            ],
            RemovedItemPresets: [],
            ModifiedItemPresets:
            [
                new GlobalItemPresetModification(
                    TestSptDataBuilder.GlobalWeaponPresetId,
                    "Custom Rifle Default",
                    TestSptDataBuilder.WeaponItemId,
                    "Custom Rifle",
                    [new ScalarFieldChange("ChangeWeaponName", "false", "true")],
                    []),
            ],
            AddedBotPresets: ["pmcUSEC:hard"],
            RemovedBotPresets: [],
            ModifiedBotPresets:
            [
                new BotPresetModification(
                    "assault:normal",
                    [new JsonValueChange("VisibleAngle", JsonChangeKind.Modified, BeforeValue: beforeNum, AfterValue: afterNum)]),
            ],
            AddedWeaponScatterings: [new WeaponScatteringEntry("SMG", 0.12, 0.06, 0.02)],
            RemovedWeaponScatterings: [],
            ModifiedWeaponScatterings:
            [
                new WeaponScatteringModification(
                    "Rifle",
                    [new ScalarFieldChange("PriorityScatter10Meter", "0.05", "0.08")]),
            ],
            LocationInfectionChanges: [new ScalarFieldChange("shoreline", "0", "0.25")]);

        var bots = new BotsDiffSection(
            CoreChanges: [new JsonValueChange("SAVAGE_KILL_DIST", JsonChangeKind.Modified, BeforeValue: beforeNum, AfterValue: afterNum)],
            AddedTypes: [new BotTypeSummaryEntry("pmcusec", 4, 2, 1)],
            RemovedTypes: [],
            ModifiedTypes:
            [
                new BotTypeModification(
                    "assault",
                    HealthChanges: [new ScalarFieldChange("Hydration", "100..100", "110..110")],
                    ExperienceChanges: [new JsonValueChange("reward.normal.max", JsonChangeKind.Modified, BeforeValue: beforeNum, AfterValue: afterNum)],
                    ChanceChanges: [new ScalarFieldChange("equipment.TacticalVest", "85", "95")],
                    PoolChanges: [new BotPoolItemDelta("Equipment", "TacticalVest", TestSptDataBuilder.RigItemId, "Tactical Rig", 500, 750)],
                    ModChanges:
                    [
                        new BotModSlotDiff(
                            TestSptDataBuilder.WeaponItemId,
                            "Custom Rifle",
                            "mod_muzzle",
                            new MongoIdSetDiff([TestSptDataBuilder.SuppressorItemId], [])),
                    ],
                    GenerationWeightChanges: [new ScalarFieldChange("grenades.weights.1", "10", "25")],
                    SkillChanges: [new ScalarFieldChange("Common.BotReload", "1500..1500", "2000..2000")]),
            ]);

        return new DiffReport(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: ["Key"],
            UnresolvedParentFilters: ["MissingParentNode"],
            Items: items,
            Economy: economy,
            Configs: configs,
            Locations: locations,
            Quests: quests,
            Traders: traders,
            Hideout: hideout,
            Globals: globals,
            Bots: bots,
            Impact: impact);
    }

    [Fact]
    public void ResolvedSymbolicSummary_Renders_In_Markdown_And_Cli_OutputSummary_Without_Leaking_Into_JsonSchema()
    {
        using var beforeBuilder = new TestSptDataBuilder();
        using var afterBuilder = new TestSptDataBuilder();
        var beforeDir = beforeBuilder.BuildDefaultDataset();
        var afterDir = afterBuilder.BuildDefaultDataset();

        // Mutate item.json in afterDir so profile-free ConfigTypes.ITEM triggers a real Modified config alert
        File.WriteAllText(
            Path.Combine(afterDir, "configs", "item.json"),
            $$"""{ "blacklist": ["{{TestSptDataBuilder.ConfigBannedItemId}}", "{{TestSptDataBuilder.Dorm206KeyId}}"] }""",
            new UTF8Encoding(false));

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_render_sym_{Guid.NewGuid():N}");
        var modDir = Path.Combine(tempRoot, "mod");
        Directory.CreateDirectory(Path.Combine(modDir, "src"));
        try
        {
            File.WriteAllText(
                Path.Combine(modDir, "src", "mod.ts"),
                """
                export function load() {
                    _ = Traders.PRAPOR;
                    _ = HideoutAreas.WORKBENCH;
                    _ = ConfigTypes.ITEM;
                    _ = ItemTpl.MONEY_ROUBLES;
                }
                """,
                new UTF8Encoding(false));

            var mdOutPath = Path.Combine(tempRoot, "report.md");
            using var mdStdout = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            using var mdStderr = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            var mdExit = SptDataDiff.Cli.Program.Run(
                ["check", beforeDir, afterDir, modDir, "-o", mdOutPath, "--exit-code"],
                mdStdout,
                mdStderr,
                tempRoot);

            Assert.Equal(1, mdExit);
            Assert.Empty(mdStderr.ToString());
            var summary = mdStdout.ToString();
            Assert.Contains("2/2 ID(s) verified, 1 alert(s).", summary, StringComparison.Ordinal);
            Assert.Contains("Note: Resolved 3 symbolic SPT reference(s) against snapshots", summary, StringComparison.Ordinal);
            Assert.Contains("Hint:", summary, StringComparison.Ordinal);
            Assert.Contains("ItemTpl: 1", summary, StringComparison.Ordinal);

            var markdown = File.ReadAllText(mdOutPath, Encoding.UTF8);
            Assert.DoesNotContain("\r\n", markdown, StringComparison.Ordinal);
            Assert.DoesNotContain("\u2014", markdown, StringComparison.Ordinal);
            Assert.Contains("- **Note:** Resolved 3 symbolic SPT reference(s) against snapshots", markdown, StringComparison.Ordinal);
            Assert.Contains("- **[Modified]** `item.json`", markdown, StringComparison.Ordinal);

            var jsonOutPath = Path.Combine(tempRoot, "report.json");
            using var jsonStdout = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            using var jsonStderr = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            var jsonExit = SptDataDiff.Cli.Program.Run(
                ["check", beforeDir, afterDir, modDir, "-f", "json", "-o", jsonOutPath],
                jsonStdout,
                jsonStderr,
                tempRoot);

            Assert.Equal(0, jsonExit);
            Assert.Empty(jsonStderr.ToString());
            var json = File.ReadAllText(jsonOutPath, Encoding.UTF8);
            Assert.DoesNotContain("resolvedSymbolicSummary", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("symbolicReferenceHint", json, StringComparison.OrdinalIgnoreCase);

            var pwshExe = ResolvePwshExecutable();
            if (pwshExe is not null)
            {
                var schemaPath = Path.Combine(GetRepoRoot(), "schemas", "diff-report.v2.schema.json");
                Assert.True(
                    RunPwshTestJson(pwshExe, json, schemaPath, out var schemaErr),
                    $"JSON report failed diff-report.v2.schema.json validation: {schemaErr}");
            }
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
    public void Init_Detect_With_From_Sanitizes_Jsonc_Comments_Preserves_Plain_Init_Golden_Parity_And_Validates_Against_WatchProfileV2_Schema()
    {
        var repoRoot = GetRepoRoot();
        var goldenExamplePath = Path.Combine(repoRoot, "examples", "mod.watch.jsonc");
        var watchSchemaPath = Path.Combine(repoRoot, "schemas", "watch-profile.v2.schema.json");
        var goldenBytes = File.ReadAllBytes(goldenExamplePath);

        using var builder = new TestSptDataBuilder();
        var sptDir = builder.BuildDefaultDataset();

        // Inject a multiline locale label on hideout_area_10_name to verify single-line JSONC comment sanitization
        var enLocalePath = Path.Combine(sptDir, "database", "locales", "global", "en.json");
        var enLocaleText = File.ReadAllText(enLocalePath, Encoding.UTF8)
            .Replace("\"Workbench\"", "\"Workbench\\r\\nStation\"", StringComparison.Ordinal);
        File.WriteAllText(enLocalePath, enLocaleText, new UTF8Encoding(false));

        var tempModDir = Path.Combine(Path.GetTempPath(), $"spt_smart_init_schema_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(tempModDir, "src"));
        try
        {
            File.WriteAllText(
                Path.Combine(tempModDir, "package.json"),
                "{ \"name\": \"schema-smart-init-test\" }\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(tempModDir, "src", "mod.ts"),
                """
                export function load(): void {
                    _ = Traders.PRAPOR;
                    _ = HideoutAreas.WORKBENCH;
                    _ = BaseClasses.ITEM;
                    _ = BaseClasses.KEY;
                    _ = ConfigTypes.ITEM;
                }
                """,
                new UTF8Encoding(false));

            // 1. Plain `init .` on a populated mod folder remains 100% byte-identical to examples/mod.watch.jsonc
            using (var plainOut = new StringWriter())
            using (var plainErr = new StringWriter())
            {
                var plainExit = Program.Run(["init", "."], plainOut, plainErr, tempModDir);
                Assert.Equal(0, plainExit);
                Assert.Empty(plainErr.ToString());
                var plainBytes = File.ReadAllBytes(Path.Combine(tempModDir, "mod.watch.jsonc"));
                Assert.Equal(goldenBytes, plainBytes);
            }

            // 2. `init . --detect --from <sptDir> --force` emits valid JSONC without BOM, \r\n, trailing commas, or broken line comments
            using (var detOut = new StringWriter())
            using (var detErr = new StringWriter())
            {
                var detExit = Program.Run(["init", ".", "--detect", "--from", sptDir, "--force"], detOut, detErr, tempModDir);
                Assert.Equal(0, detExit);
                Assert.Empty(detErr.ToString());
            }

            var generatedPath = Path.Combine(tempModDir, "mod.watch.jsonc");
            var generatedBytes = File.ReadAllBytes(generatedPath);
            Assert.False(generatedBytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "Expected UTF-8 without BOM.");

            var generatedText = Encoding.UTF8.GetString(generatedBytes);
            Assert.DoesNotContain("\r\n", generatedText, StringComparison.Ordinal);
            Assert.Contains("\"scanDirs\": [\"src\"]", generatedText, StringComparison.Ordinal);
            Assert.Contains("\"watchedParents\": [\"Key\"]", generatedText, StringComparison.Ordinal);
            Assert.Contains($"\"{TestSptDataBuilder.TraderPraporId}\", // Prapor\n", generatedText, StringComparison.Ordinal);
            Assert.Contains($"\"{TestSptDataBuilder.HideoutAreaWorkbenchId}\" // Workbench Station\n", generatedText, StringComparison.Ordinal);
            Assert.Contains("\"watchedConfigs\": [\"item.json\"]", generatedText, StringComparison.Ordinal);

            var loaded = WatchProfileLoader.Load(generatedPath);
            Assert.Equal(2, loaded.SchemaVersion);
            Assert.Equal([Path.Combine(tempModDir, "src")], loaded.ScanDirs);
            Assert.Equal(["Key"], loaded.WatchedParents);
            Assert.Equal(
                [TestSptDataBuilder.TraderPraporId.Value, TestSptDataBuilder.HideoutAreaWorkbenchId.Value],
                loaded.WatchedIds);
            Assert.Equal(["item.json"], loaded.WatchedConfigs);

            string commentStrippedJson;
            using (var strictJsoncDoc = JsonDocument.Parse(generatedText, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = false,
            }))
            {
                commentStrippedJson = JsonSerializer.Serialize(strictJsoncDoc.RootElement);
            }

            var pwshExe = ResolvePwshExecutable();
            Assert.NotNull(pwshExe);
            Assert.True(
                RunPwshTestJson(pwshExe!, commentStrippedJson, watchSchemaPath, out var watchSchemaErr),
                $"Detected mod.watch.jsonc failed watch-profile.v2.schema.json validation: {watchSchemaErr}");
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
    public void MarkdownDiffRenderer_And_JsonDiffRenderer_Surface_WatchProfileWarning_Without_Altering_V2_Json_Schema()
    {
        var overlapId = FakeId(0x9a01);
        var impact = new ImpactReport(
            ScannedFileCount: 2,
            DistinctReferencedIdCount: 0,
            VerifiedIdCount: 0,
            VerifiedIds: [],
            Alerts: [])
        {
            ConfiguredScanDirCount = 1,
            SuppressedModDeclaredIdCount = 3,
            WatchProfileWarning = $"Watch profile in 'mod.watch.jsonc' lists 1 MongoId(s) in both 'watchedIds' and 'ignoredIds' ({overlapId}); 'ignoredIds' takes precedence and suppresses alerts for overlapping ID(s).",
        };

        var report = new DiffReport(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: [],
            UnresolvedParentFilters: [],
            Items: null,
            Economy: null,
            Configs: null,
            Locations: null,
            Quests: null,
            Traders: null,
            Hideout: null,
            Globals: null,
            Bots: null,
            Impact: impact);

        var md = MarkdownDiffRenderer.Render(report);
        Assert.DoesNotContain("\r\n", md, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", md, StringComparison.Ordinal);
        Assert.Contains("- watch profile warning |", md, StringComparison.Ordinal);
        Assert.Contains($"> **Warning:** Watch profile in 'mod.watch.jsonc' lists 1 MongoId(s) in both 'watchedIds' and 'ignoredIds' ({overlapId})", md, StringComparison.Ordinal);
        Assert.Contains("- **Note:** Suppressed 3 mod-declared self-ID(s) from `BrokenId` checks.", md, StringComparison.Ordinal);

        var json = JsonDiffRenderer.Render(report, indented: true);
        Assert.DoesNotContain("watchProfileWarning", json, StringComparison.OrdinalIgnoreCase);

        var pwshExe = ResolvePwshExecutable();
        if (pwshExe is not null)
        {
            var schemaPath = Path.Combine(GetRepoRoot(), "schemas", "diff-report.v2.schema.json");
            Assert.True(
                RunPwshTestJson(pwshExe, json, schemaPath, out var schemaErr),
                $"DiffReport JSON with WatchProfileWarning failed v2 schema validation: {schemaErr}");
        }
    }

    [Fact]
    public void Resolved_ItemTpl_And_QuestTpl_And_ZeroResolved_FailClosed_Hint_Render_Clean_Markdown_And_SchemaValid_V2_Json()
    {
        using var builder = new TestSptDataBuilder();
        var sptDir = builder.BuildDefaultDataset();
        var snap = SptDataLoader.LoadFromDirectory(sptDir);

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_render_wave2_{Guid.NewGuid():N}");
        var resolvedModDir = Path.Combine(tempRoot, "resolved_mod");
        var failClosedModDir = Path.Combine(tempRoot, "fail_closed_mod");
        Directory.CreateDirectory(resolvedModDir);
        Directory.CreateDirectory(failClosedModDir);

        try
        {
            File.WriteAllText(
                Path.Combine(resolvedModDir, "mod.ts"),
                "export const k = ItemTpl.KEY_DORM_206;\nexport const q = QuestTpl.DEBUT;\n",
                new UTF8Encoding(false));

            var resolvedReport = SptDiffEngine.Diff(snap, snap, new DiffOptions
            {
                ScanDirs = [resolvedModDir],
                ImpactOnly = true,
            });
            var resolvedMd = MarkdownDiffRenderer.Render(resolvedReport, fullMarkdown: true);
            Assert.DoesNotContain("\r\n", resolvedMd, StringComparison.Ordinal);
            Assert.DoesNotContain("\u2014", resolvedMd, StringComparison.Ordinal);
            Assert.Contains("- **Note:** Resolved 2 symbolic SPT reference(s) against snapshots (ItemTpl: 1, QuestTpl: 1).", resolvedMd, StringComparison.Ordinal);
            Assert.DoesNotContain("- **Hint:**", resolvedMd, StringComparison.Ordinal);

            File.WriteAllText(
                Path.Combine(failClosedModDir, "mod.ts"),
                "export const missingItem = ItemTpl.KEY_NONEXISTENT;\nexport const missingQuest = QuestTpl.NONEXISTENT_QUEST;\n",
                new UTF8Encoding(false));

            var failClosedReport = SptDiffEngine.Diff(snap, snap, new DiffOptions
            {
                ScanDirs = [failClosedModDir],
                ImpactOnly = true,
            });
            var failClosedMd = MarkdownDiffRenderer.Render(failClosedReport);
            Assert.DoesNotContain("\r\n", failClosedMd, StringComparison.Ordinal);
            Assert.DoesNotContain("\u2014", failClosedMd, StringComparison.Ordinal);
            Assert.Contains(
                "Detected 2 symbolic SPT enum reference(s) (ItemTpl: 1, QuestTpl: 1) in source files that could not be uniquely resolved against snapshots.",
                failClosedMd,
                StringComparison.Ordinal);

            var resolvedJson = JsonDiffRenderer.Render(resolvedReport, indented: true);
            var pwshExe = ResolvePwshExecutable();
            if (pwshExe is not null)
            {
                var schemaPath = Path.Combine(GetRepoRoot(), "schemas", "diff-report.v2.schema.json");
                Assert.True(
                    RunPwshTestJson(pwshExe, resolvedJson, schemaPath, out var schemaErr),
                    $"Resolved ItemTpl/QuestTpl DiffReport JSON failed v2 schema validation: {schemaErr}");
            }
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
    public void DiffReport_HasAlertsAtOrAbove_Respects_Action_Review_And_Any_Thresholds()
    {
        DiffReport CreateReportWithAlerts(ImpactReport? impact) => new(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: [],
            UnresolvedParentFilters: [],
            Items: null,
            Economy: null,
            Configs: null,
            Locations: null,
            Quests: null,
            Traders: null,
            Hideout: null,
            Globals: null,
            Bots: null,
            Impact: impact);

        var noImpact = CreateReportWithAlerts(null);
        Assert.False(noImpact.HasAlertsAtOrAbove(AlertFailThreshold.Any));
        Assert.False(noImpact.HasAlertsAtOrAbove(AlertFailThreshold.Review));
        Assert.False(noImpact.HasAlertsAtOrAbove(AlertFailThreshold.Action));
        Assert.Throws<ArgumentOutOfRangeException>(() => noImpact.HasAlertsAtOrAbove((AlertFailThreshold)99));

        var emptyAlerts = CreateReportWithAlerts(new ImpactReport(1, 0, 0, [], []));
        Assert.False(emptyAlerts.HasAlertsAtOrAbove(AlertFailThreshold.Any));

        var infoOnly = CreateReportWithAlerts(new ImpactReport(
            1,
            0,
            0,
            [],
            [
                new ImpactAlert(
                    ImpactAlertKind.NewWatchedDescendant,
                    FakeId(0xa001).Value,
                    "Item",
                    "New Key",
                    [new SourceProvenance("mod.watch.jsonc", null)],
                    ["Added under watched parent Key."]),
            ]));
        Assert.True(infoOnly.HasAlertsAtOrAbove(AlertFailThreshold.Any));
        Assert.False(infoOnly.HasAlertsAtOrAbove(AlertFailThreshold.Review));
        Assert.False(infoOnly.HasAlertsAtOrAbove(AlertFailThreshold.Action));

        var reviewAndInfo = CreateReportWithAlerts(new ImpactReport(
            1,
            1,
            1,
            [],
            [
                infoOnly.Impact!.Alerts[0],
                new ImpactAlert(
                    ImpactAlertKind.Modified,
                    FakeId(0xa002).Value,
                    "Item",
                    "Changed Key",
                    [new SourceProvenance("src/Mod.cs", 10)],
                    ["items: Weight: 0.1 -> 0.2"]),
            ]));
        Assert.True(reviewAndInfo.HasAlertsAtOrAbove(AlertFailThreshold.Any));
        Assert.True(reviewAndInfo.HasAlertsAtOrAbove(AlertFailThreshold.Review));
        Assert.False(reviewAndInfo.HasAlertsAtOrAbove(AlertFailThreshold.Action));

        foreach (var actionKind in new[]
        {
            ImpactAlertKind.Removed,
            ImpactAlertKind.BrokenId,
            ImpactAlertKind.Reparented,
        })
        {
            var actionReport = CreateReportWithAlerts(new ImpactReport(
                1,
                1,
                0,
                [],
                [
                    new ImpactAlert(
                        actionKind,
                        FakeId(0xa003).Value,
                        "Item",
                        "Broken Entity",
                        [new SourceProvenance("src/Mod.cs", 12)],
                        ["Action required detail."]),
                ]));
            Assert.True(actionReport.HasAlertsAtOrAbove(AlertFailThreshold.Any));
            Assert.True(actionReport.HasAlertsAtOrAbove(AlertFailThreshold.Review));
            Assert.True(actionReport.HasAlertsAtOrAbove(AlertFailThreshold.Action));
        }
    }

    [Fact]
    public void SarifDiffRenderer_Emits_Valid_Sarif210_SrcRoot_Uris_Rules_SDD001_To_SDD005_RelatedLocations_Line1_Fallback_And_Scanner_Skips_Output()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_sarif_render_{Guid.NewGuid():N}");
        var modRoot = Path.Combine(tempRoot, "my_mod");
        var externalDir = Path.Combine(tempRoot, "external_profiles");
        Directory.CreateDirectory(Path.Combine(modRoot, "src", "My Mod"));
        Directory.CreateDirectory(externalDir);

        try
        {
            var primaryFile = Path.Combine(modRoot, "src", "Mod.cs");
            var spacedFile = Path.Combine(modRoot, "src", "My Mod", "Item#1.cs");
            var watchFile = Path.Combine(modRoot, "mod.watch.jsonc");
            var externalWatch = Path.Combine(externalDir, "shared.watch.jsonc");

            var alerts = new[]
            {
                new ImpactAlert(
                    ImpactAlertKind.Removed,
                    FakeId(0xb001).Value,
                    "Item",
                    "Dorm room 206 key",
                    [
                        new SourceProvenance(primaryFile, 14),
                        new SourceProvenance(spacedFile, 27),
                        new SourceProvenance(watchFile, null),
                    ],
                    ["Removed in after snapshot (Item: Dorm room 206 key)."]),
                new ImpactAlert(
                    ImpactAlertKind.BrokenId,
                    FakeId(0xb002).Value,
                    null,
                    null,
                    [new SourceProvenance(watchFile, null)],
                    ["Referenced 24-hex MongoId does not exist in before or after snapshot."]),
                new ImpactAlert(
                    ImpactAlertKind.BrokenId,
                    FakeId(0xb003).Value,
                    null,
                    null,
                    [new SourceProvenance(watchFile, null)],
                    ["Referenced 24-hex MongoId does not exist in before or after snapshot."]),
                new ImpactAlert(
                    ImpactAlertKind.Reparented,
                    FakeId(0xb004).Value,
                    "Item",
                    "Custom Plate",
                    [new SourceProvenance(primaryFile, 42)],
                    ["Item parent changed: Armor -> ArmorPlate."]),
                new ImpactAlert(
                    ImpactAlertKind.Modified,
                    FakeId(0xb005).Value,
                    "Item",
                    "Factory exit key",
                    [new SourceProvenance(primaryFile, 9)],
                    [
                        "locations (bigmap): loose spawnpoints: 1 -> 2",
                        "items: MaxUses: 20 -> 40",
                    ]),
                new ImpactAlert(
                    ImpactAlertKind.NewWatchedDescendant,
                    FakeId(0xb006).Value,
                    "Item",
                    "New Reserve Key",
                    [new SourceProvenance(externalWatch, null)],
                    ["Added under watched parent 'Key'."]),
            };

            var impact = new ImpactReport(
                ScannedFileCount: 0,
                DistinctReferencedIdCount: 5,
                VerifiedIdCount: 3,
                VerifiedIds: [],
                Alerts: alerts)
            {
                ConfiguredScanDirCount = 1,
                SkippedDllCount = 2,
                WatchProfileWarning = "Watch profile lists 1 MongoId(s) in both 'watchedIds' and 'ignoredIds'.",
            };

            var report = new DiffReport(
                SchemaVersion: SchemaConstants.CurrentSchemaVersion,
                ParentFilters: [],
                UnresolvedParentFilters: [],
                Items: null,
                Economy: null,
                Configs: null,
                Locations: null,
                Quests: null,
                Traders: null,
                Hideout: null,
                Globals: null,
                Bots: null,
                Impact: impact);

            Assert.Throws<ArgumentNullException>(() => SarifDiffRenderer.Render(null!));
            Assert.Throws<InvalidDataException>(() => SarifDiffRenderer.Render(report with { SchemaVersion = 1 }, modRoot));
            Assert.Throws<InvalidDataException>(() => SarifDiffRenderer.Render(report with { SchemaVersion = 99 }, modRoot));

            var sarifJson = SarifDiffRenderer.Render(report, sourceRoot: modRoot, indented: true);
            var compactSarif = SarifDiffRenderer.Render(report, sourceRoot: modRoot, indented: false);
            Assert.DoesNotContain("\r\n", sarifJson, StringComparison.Ordinal);
            Assert.DoesNotContain("\n", compactSarif, StringComparison.Ordinal);

            using var doc = JsonDocument.Parse(sarifJson);
            var root = doc.RootElement;
            Assert.Equal("https://json.schemastore.org/sarif-2.1.0.json", root.GetProperty("$schema").GetString());
            Assert.Equal("2.1.0", root.GetProperty("version").GetString());

            var run = Assert.Single(root.GetProperty("runs").EnumerateArray());
            var driver = run.GetProperty("tool").GetProperty("driver");
            Assert.Equal("spt-data-diff", driver.GetProperty("name").GetString());

            var rules = driver.GetProperty("rules");
            Assert.Equal(5, rules.GetArrayLength());
            Assert.Equal("SDD001", rules[0].GetProperty("id").GetString());
            Assert.Equal("error", rules[0].GetProperty("defaultConfiguration").GetProperty("level").GetString());
            Assert.Equal("SDD002", rules[1].GetProperty("id").GetString());
            Assert.Equal("error", rules[1].GetProperty("defaultConfiguration").GetProperty("level").GetString());
            Assert.Equal("SDD003", rules[2].GetProperty("id").GetString());
            Assert.Equal("error", rules[2].GetProperty("defaultConfiguration").GetProperty("level").GetString());
            Assert.Equal("SDD004", rules[3].GetProperty("id").GetString());
            Assert.Equal("warning", rules[3].GetProperty("defaultConfiguration").GetProperty("level").GetString());
            Assert.Equal("SDD005", rules[4].GetProperty("id").GetString());
            Assert.Equal("note", rules[4].GetProperty("defaultConfiguration").GetProperty("level").GetString());

            // originalUriBaseIds.%SRCROOT%.uri ends with '/'
            var srcRootUri = run.GetProperty("originalUriBaseIds").GetProperty("%SRCROOT%").GetProperty("uri").GetString();
            Assert.NotNull(srcRootUri);
            Assert.StartsWith("file:///", srcRootUri!, StringComparison.Ordinal);
            Assert.EndsWith("/", srcRootUri!, StringComparison.Ordinal);

            // Tool execution notifications capture ScanWarning + WatchProfileWarning without inflating results
            var invocation = Assert.Single(run.GetProperty("invocations").EnumerateArray());
            Assert.True(invocation.GetProperty("executionSuccessful").GetBoolean());
            Assert.Equal(2, invocation.GetProperty("toolExecutionNotifications").GetArrayLength());

            var results = run.GetProperty("results");
            Assert.Equal(6, results.GetArrayLength());

            // Result 0: SDD001 Removed with primary location + 2 relatedLocations (URI-escaped space/# and line-1 watch fallback)
            var r0 = results[0];
            Assert.Equal("SDD001", r0.GetProperty("ruleId").GetString());
            Assert.Equal(0, r0.GetProperty("ruleIndex").GetInt32());
            Assert.Equal("error", r0.GetProperty("level").GetString());
            var r0Primary = Assert.Single(r0.GetProperty("locations").EnumerateArray()).GetProperty("physicalLocation");
            Assert.Equal("src/Mod.cs", r0Primary.GetProperty("artifactLocation").GetProperty("uri").GetString());
            Assert.Equal("%SRCROOT%", r0Primary.GetProperty("artifactLocation").GetProperty("uriBaseId").GetString());
            Assert.Equal(14, r0Primary.GetProperty("region").GetProperty("startLine").GetInt32());

            var r0Related = r0.GetProperty("relatedLocations");
            Assert.Equal(2, r0Related.GetArrayLength());
            Assert.Equal(1, r0Related[0].GetProperty("id").GetInt32());
            Assert.Equal(
                "src/My%20Mod/Item%231.cs",
                r0Related[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString());
            Assert.Equal(
                "%SRCROOT%",
                r0Related[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uriBaseId").GetString());
            Assert.Equal(27, r0Related[0].GetProperty("physicalLocation").GetProperty("region").GetProperty("startLine").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(r0Related[0].GetProperty("message").GetProperty("text").GetString()));

            Assert.Equal(2, r0Related[1].GetProperty("id").GetInt32());
            Assert.Equal(
                "mod.watch.jsonc",
                r0Related[1].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString());
            Assert.Equal(1, r0Related[1].GetProperty("physicalLocation").GetProperty("region").GetProperty("startLine").GetInt32());

            // Results 1 & 2: Two BrokenId alerts both on mod.watch.jsonc line 1 must get distinct partialFingerprints
            var r1 = results[1];
            var r2 = results[2];
            Assert.Equal("SDD002", r1.GetProperty("ruleId").GetString());
            Assert.Equal(1, r1.GetProperty("ruleIndex").GetInt32());
            Assert.Equal("error", r1.GetProperty("level").GetString());
            var r1Loc = Assert.Single(r1.GetProperty("locations").EnumerateArray()).GetProperty("physicalLocation");
            Assert.Equal("mod.watch.jsonc", r1Loc.GetProperty("artifactLocation").GetProperty("uri").GetString());
            Assert.Equal(1, r1Loc.GetProperty("region").GetProperty("startLine").GetInt32());
            Assert.False(r1.TryGetProperty("relatedLocations", out _));

            var fp1 = r1.GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString();
            var fp2 = r2.GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString();
            Assert.False(string.IsNullOrWhiteSpace(fp1));
            Assert.NotEqual(fp1, fp2);

            // Result 3: SDD003 Reparented -> error
            Assert.Equal("SDD003", results[3].GetProperty("ruleId").GetString());
            Assert.Equal(2, results[3].GetProperty("ruleIndex").GetInt32());
            Assert.Equal("error", results[3].GetProperty("level").GetString());

            // Result 4: SDD004 Modified -> warning, non-locations details ordered ahead of locations details
            Assert.Equal("SDD004", results[4].GetProperty("ruleId").GetString());
            Assert.Equal(3, results[4].GetProperty("ruleIndex").GetInt32());
            Assert.Equal("warning", results[4].GetProperty("level").GetString());
            var modMsg = results[4].GetProperty("message").GetProperty("text").GetString()!;
            Assert.True(
                modMsg.IndexOf("items: MaxUses", StringComparison.Ordinal)
                < modMsg.IndexOf("locations (bigmap)", StringComparison.Ordinal));

            // Result 5: SDD005 NewWatchedDescendant outside sourceRoot -> absolute file:/// URI without uriBaseId, startLine 1
            var r5 = results[5];
            Assert.Equal("SDD005", r5.GetProperty("ruleId").GetString());
            Assert.Equal(4, r5.GetProperty("ruleIndex").GetInt32());
            Assert.Equal("note", r5.GetProperty("level").GetString());
            var r5Artifact = Assert.Single(r5.GetProperty("locations").EnumerateArray())
                .GetProperty("physicalLocation")
                .GetProperty("artifactLocation");
            Assert.StartsWith("file:///", r5Artifact.GetProperty("uri").GetString()!, StringComparison.Ordinal);
            Assert.False(r5Artifact.TryGetProperty("uriBaseId", out _));

            // Inferred sourceRoot (sourceRoot: null) resolves common ancestor tempRoot so both my_mod and external_profiles stay %SRCROOT%-relative,
            // and dot-segment relative paths collapse cleanly without leaking '..' under %SRCROOT%.
            using (var inferredDoc = JsonDocument.Parse(SarifDiffRenderer.Render(report, sourceRoot: null)))
            {
                var inferredR5Artifact = inferredDoc.RootElement.GetProperty("runs")[0].GetProperty("results")[5]
                    .GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation");
                Assert.Equal("external_profiles/shared.watch.jsonc", inferredR5Artifact.GetProperty("uri").GetString());
                Assert.Equal("%SRCROOT%", inferredR5Artifact.GetProperty("uriBaseId").GetString());
            }

            var dotSegReport = report with
            {
                Impact = new ImpactReport(
                    1,
                    1,
                    0,
                    [],
                    [
                        new ImpactAlert(
                            ImpactAlertKind.BrokenId,
                            FakeId(0xb007).Value,
                            null,
                            null,
                            [
                                new SourceProvenance("src/./sub/../Mod.cs", 5),
                                new SourceProvenance("src/../../escaped.cs", 8),
                            ],
                            ["Broken ID"]),
                    ]),
            };
            using (var dotSegDoc = JsonDocument.Parse(SarifDiffRenderer.Render(dotSegReport, sourceRoot: modRoot)))
            {
                var dotRes = dotSegDoc.RootElement.GetProperty("runs")[0].GetProperty("results")[0];
                var dotPrimary = dotRes.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation");
                Assert.Equal("src/Mod.cs", dotPrimary.GetProperty("uri").GetString());
                Assert.Equal("%SRCROOT%", dotPrimary.GetProperty("uriBaseId").GetString());

                var dotEscaped = dotRes.GetProperty("relatedLocations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation");
                Assert.StartsWith("file:///", dotEscaped.GetProperty("uri").GetString()!, StringComparison.Ordinal);
                Assert.False(dotEscaped.TryGetProperty("uriBaseId", out _));
            }

            // Writing rendered SARIF as .sarif.json inside modRoot is auto-skipped by ModDirectoryScanner
            var sarifJsonArtifactPath = Path.Combine(modRoot, "ci-output.sarif.json");
            File.WriteAllText(sarifJsonArtifactPath, sarifJson, new UTF8Encoding(false));
            var scan = ModDirectoryScanner.ScanDirectories([modRoot], excludeDirsOverride: []);
            Assert.Equal(0, scan.ScannedFileCount);
            Assert.Equal(1, scan.SkippedGeneratedFileCount);
            Assert.Empty(scan.ReferencesById);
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
    public void GitHubAnnotationsDiffRenderer_Fans_Out_Three_Sites_By_Default_All_Under_Full_Escapes_Commands_And_Emits_Warnings()
    {
        var sites = new[]
        {
            new SourceProvenance("src/A,1:x%.cs", 10),
            new SourceProvenance("src/B.cs", 20),
            new SourceProvenance("mod.watch.jsonc", null),
            new SourceProvenance("src/D.cs", 40),
            new SourceProvenance("src/E.cs", 50),
        };

        var alerts = new[]
        {
            new ImpactAlert(
                ImpactAlertKind.Removed,
                FakeId(0xc001).Value,
                "Item",
                "Key, 206: A%B",
                sites,
                ["Removed in after snapshot.\nLine 2\r\n50% change."]),
            new ImpactAlert(
                ImpactAlertKind.Modified,
                FakeId(0xc002).Value,
                "Item",
                "Factory key",
                [new SourceProvenance("src/Prices.cs", 7)],
                ["economy: flea price: 45000 -> 65000 RUB (+20000 RUB, +44.44%)"]),
            new ImpactAlert(
                ImpactAlertKind.NewWatchedDescendant,
                FakeId(0xc003).Value,
                "Item",
                "New Key",
                [new SourceProvenance("mod.watch.jsonc", null)],
                ["Added under watched parent 'Key'."]),
        };

        var report = new DiffReport(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: [],
            UnresolvedParentFilters: [],
            Items: null,
            Economy: null,
            Configs: null,
            Locations: null,
            Quests: null,
            Traders: null,
            Hideout: null,
            Globals: null,
            Bots: null,
            Impact: new ImpactReport(
                ScannedFileCount: 0,
                DistinctReferencedIdCount: 3,
                VerifiedIdCount: 2,
                VerifiedIds: [],
                Alerts: alerts)
            {
                ConfiguredScanDirCount = 1,
                WatchProfileWarning = "Overlap 100% warning",
            });

        Assert.Throws<ArgumentNullException>(() => GitHubAnnotationsDiffRenderer.Render(null!));
        Assert.Throws<InvalidDataException>(() => GitHubAnnotationsDiffRenderer.Render(report with { SchemaVersion = 1 }));

        var cleanReport = report with
        {
            Impact = new ImpactReport(2, 1, 1, [], []),
        };
        Assert.Equal(string.Empty, GitHubAnnotationsDiffRenderer.Render(cleanReport));

        var defaultRendered = GitHubAnnotationsDiffRenderer.Render(report, full: false);
        Assert.DoesNotContain("\r\n", defaultRendered, StringComparison.Ordinal);
        var defaultLines = defaultRendered.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        // 2 warnings (ScanWarning + WatchProfileWarning) + 3 capped sites for Removed + 1 Modified + 1 NewWatchedDescendant = 7 lines
        Assert.Equal(7, defaultLines.Length);
        Assert.StartsWith("::warning title=spt-data-diff Scan Warning::", defaultLines[0], StringComparison.Ordinal);
        Assert.Contains("Overlap 100%25 warning", defaultLines[1], StringComparison.Ordinal);

        // Property escaping (%, :, ,) and message data escaping (%, \r, \n) + line=1 fallback
        Assert.StartsWith("::error file=src/A%2C1%3Ax%25.cs,line=10,title=SDD001 Removed%3A Key%2C 206%3A A%25B", defaultLines[2], StringComparison.Ordinal);
        Assert.Contains("50%25 change.", defaultLines[2], StringComparison.Ordinal);
        Assert.Contains("%0A", defaultLines[2], StringComparison.Ordinal);
        Assert.Contains("+2 more site(s)", defaultLines[2], StringComparison.Ordinal);
        Assert.StartsWith("::error file=src/B.cs,line=20,", defaultLines[3], StringComparison.Ordinal);
        Assert.StartsWith("::error file=mod.watch.jsonc,line=1,", defaultLines[4], StringComparison.Ordinal);

        Assert.StartsWith("::warning file=src/Prices.cs,line=7,title=SDD004 Modified%3A Factory key", defaultLines[5], StringComparison.Ordinal);
        Assert.Contains("+44.44%25", defaultLines[5], StringComparison.Ordinal);
        Assert.StartsWith("::notice file=mod.watch.jsonc,line=1,title=SDD005 NewWatchedDescendant%3A New Key", defaultLines[6], StringComparison.Ordinal);

        var fullRendered = GitHubAnnotationsDiffRenderer.Render(report, full: true);
        var fullLines = fullRendered.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        // 2 warnings + all 5 sites for Removed + 1 Modified + 1 NewWatchedDescendant = 9 lines
        Assert.Equal(9, fullLines.Length);
        Assert.Contains(fullLines, static l => l.StartsWith("::error file=src/D.cs,line=40,", StringComparison.Ordinal));
        Assert.Contains(fullLines, static l => l.StartsWith("::error file=src/E.cs,line=50,", StringComparison.Ordinal));
    }

    [Fact]
    public void QuestRewardModification_RendersMetadataAndAttachmentDeltas_WithoutRedundantSameValueArrows()
    {
        var xpBefore = new QuestReward(
            Type: "Experience",
            Target: null,
            TraderId: null,
            LoyaltyLevel: null,
            FindInRaid: null,
            IsEncoded: null,
            Value: 2000,
            Message: null,
            IsHidden: false,
            Unknown: false,
            GameMode: [],
            AvailableInGameEditions: ["pve", "pvp-season", "regular"],
            IllustrationConfig: null,
            Items: []);
        var xpAfter = xpBefore with
        {
            GameMode = ["pve", "pvp-season", "regular"],
            AvailableInGameEditions = [],
        };

        var unlockBefore = new QuestReward(
            Type: "AssortmentUnlock",
            Target: null,
            TraderId: TestSptDataBuilder.TraderPraporId.Value,
            LoyaltyLevel: 1,
            FindInRaid: false,
            IsEncoded: false,
            Value: 1,
            Message: null,
            IsHidden: false,
            Unknown: false,
            GameMode: null,
            AvailableInGameEditions: null,
            IllustrationConfig: null,
            Items: [new QuestRewardItemNode(TestSptDataBuilder.Dorm206KeyId, null, new QuestRewardItemUpd(1, null, null, null, null, null), [])]);
        var unlockAfter = unlockBefore with
        {
            LoyaltyLevel = 2,
            FindInRaid = true,
            Items =
            [
                new QuestRewardItemNode(
                    TestSptDataBuilder.Dorm206KeyId,
                    null,
                    new QuestRewardItemUpd(1, null, null, null, null, null),
                    [new QuestRewardItemNode(TestSptDataBuilder.ScopeItemId, "mod_scope", null, [])]),
            ],
        };

        var xpValueAndMetaAfter = xpBefore with
        {
            Value = 3500,
            IsHidden = true,
        };

        using var illBeforeDoc = JsonDocument.Parse("{\"isBigImage\":false}");
        using var illAfterDoc = JsonDocument.Parse("{\"isBigImage\":true}");
        var typeOnlyBefore = new QuestReward(
            Type: "TraderUnlock",
            Target: null,
            TraderId: null,
            LoyaltyLevel: null,
            FindInRaid: null,
            IsEncoded: null,
            Value: null,
            Message: "old",
            IsHidden: null,
            Unknown: null,
            GameMode: null,
            AvailableInGameEditions: null,
            IllustrationConfig: illBeforeDoc.RootElement.Clone(),
            Items: []);
        var typeOnlyAfter = typeOnlyBefore with
        {
            Message = "new",
            IllustrationConfig = illAfterDoc.RootElement.Clone(),
        };

        var questMod = new QuestModification(
            Id: TestSptDataBuilder.QuestDebutId,
            DisplayName: "Debut",
            TraderId: TestSptDataBuilder.TraderPraporId,
            TraderDisplayName: "Prapor",
            ScalarChanges: [],
            AvailableForStart: new QuestConditionStageDiff([], [], []),
            AvailableForFinish: new QuestConditionStageDiff([], [], []),
            FailConditions: new QuestConditionStageDiff([], [], []),
            AutoStart: new QuestConditionStageDiff([], [], []),
            StartedRewards: new QuestRewardStageDiff([], [], []),
            SuccessRewards: new QuestRewardStageDiff(
                [],
                [],
                [
                    new QuestRewardModification(xpBefore, xpAfter),
                    new QuestRewardModification(unlockBefore, unlockAfter),
                    new QuestRewardModification(xpBefore, xpValueAndMetaAfter),
                    new QuestRewardModification(typeOnlyBefore, typeOnlyAfter),
                ]),
            FailRewards: new QuestRewardStageDiff([], [], []));

        var report = new DiffReport(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: [],
            UnresolvedParentFilters: [],
            Items: null,
            Economy: null,
            Configs: null,
            Locations: null,
            Quests: new QuestsDiffSection([], [], [questMod]),
            Traders: null,
            Hideout: null,
            Globals: null,
            Bots: null,
            Impact: null);

        var markdown = MarkdownDiffRenderer.Render(report);

        Assert.DoesNotContain("2000 -> 2000", markdown, StringComparison.Ordinal);
        Assert.Contains("`Experience` (2000):", markdown, StringComparison.Ordinal);
        Assert.Contains("`gameMode` `[]` -> `[pve, pvp-season, regular]`", markdown, StringComparison.Ordinal);
        Assert.Contains("`availableInGameEditions` `[pve, pvp-season, regular]` -> `[]`", markdown, StringComparison.Ordinal);

        Assert.DoesNotContain("x1 -> ", markdown, StringComparison.Ordinal);
        Assert.Contains("`loyaltyLevel` `1` -> `2`", markdown, StringComparison.Ordinal);
        Assert.Contains("`findInRaid` `false` -> `true`", markdown, StringComparison.Ordinal);
        Assert.Contains("item details changed", markdown, StringComparison.Ordinal);

        Assert.Contains("`Experience`: 2000 -> 3500 (`isHidden` `false` -> `true`)", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("`TraderUnlock` (`TraderUnlock`)", markdown, StringComparison.Ordinal);
        Assert.Contains("`TraderUnlock`: `message` `\"old\"` -> `\"new\"`, illustrationConfig changed", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ImpactAnalyzer_QuestRewardMetadataOnlyChange_ReportsChangedFieldsInsteadOfIdenticalValues()
    {
        using var builder = new TestSptDataBuilder();
        var baseSnap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());
        var baseQuest = baseSnap.Quests[TestSptDataBuilder.QuestDebutId];

        var xpBefore = new QuestReward(
            Type: "Experience",
            Target: null,
            TraderId: null,
            LoyaltyLevel: null,
            FindInRaid: null,
            IsEncoded: null,
            Value: 1000,
            Message: null,
            IsHidden: false,
            Unknown: false,
            GameMode: [],
            AvailableInGameEditions: ["pve", "regular"],
            IllustrationConfig: null,
            Items: []);
        var xpAfter = xpBefore with
        {
            GameMode = ["pve", "regular"],
            AvailableInGameEditions = [],
        };

        var itemBefore = new QuestReward(
            Type: "Item",
            Target: null,
            TraderId: null,
            LoyaltyLevel: null,
            FindInRaid: false,
            IsEncoded: null,
            Value: 1,
            Message: null,
            IsHidden: false,
            Unknown: false,
            GameMode: null,
            AvailableInGameEditions: null,
            IllustrationConfig: null,
            Items: [new QuestRewardItemNode(TestSptDataBuilder.Dorm206KeyId, null, new QuestRewardItemUpd(1, null, null, null, null, null), [])]);
        var itemAfter = itemBefore with
        {
            Value = 3,
            FindInRaid = true,
        };

        var beforeQuests = new Dictionary<MongoId, QuestEntry>(baseSnap.Quests)
        {
            [TestSptDataBuilder.QuestDebutId] = baseQuest with { Rewards = baseQuest.Rewards with { Success = [xpBefore, itemBefore] } },
        };
        var afterQuests = new Dictionary<MongoId, QuestEntry>(baseSnap.Quests)
        {
            [TestSptDataBuilder.QuestDebutId] = baseQuest with { Rewards = baseQuest.Rewards with { Success = [xpAfter, itemAfter] } },
        };

        var beforeSnap = baseSnap with { Quests = beforeQuests };
        var afterSnap = baseSnap with { Quests = afterQuests };

        var profile = new WatchProfile(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds: [TestSptDataBuilder.QuestDebutId.Value],
            WatchedProps: [],
            WatchedConfigs: []);

        var report = SptDiffEngine.Diff(beforeSnap, afterSnap, new DiffOptions { WatchProfile = profile, ImpactOnly = true });
        var alert = Assert.Single(report.Impact!.Alerts);
        Assert.Equal(ImpactAlertKind.Modified, alert.Kind);
        var detail = Assert.Single(alert.Details);
        Assert.DoesNotContain("1000 -> 1000", detail, StringComparison.Ordinal);
        Assert.Contains("gameMode [] -> [pve, regular]", detail, StringComparison.Ordinal);
        Assert.Contains("availableInGameEditions [pve, regular] -> []", detail, StringComparison.Ordinal);
        Assert.Contains("value=3 (findInRaid false -> true)", detail, StringComparison.Ordinal);
    }
}
