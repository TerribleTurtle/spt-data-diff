using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Impact;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Rendering;
using SptDataDiff.Tests.Fixtures;

namespace SptDataDiff.Tests;

public sealed class ImpactAnalyzerTests
{
    private static MongoId FakeId(int index) =>
        MongoId.Parse($"10000000000000000000{index:x4}");

    [Fact]
    public void ModDirectoryScanner_Respects_Default_Exclusions_IncludeTests_ExcludeDirs_Override_Comments_And_FileLine_Provenance()
    {
        var tempModRoot = Path.Combine(Path.GetTempPath(), $"spt_mod_scan_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempModRoot);
        try
        {
            var srcId = TestSptDataBuilder.Dorm206KeyId;
            var jsoncId = TestSptDataBuilder.QuestDebutId;
            var tsId = TestSptDataBuilder.JacketContainerId;
            var commentedId = FakeId(0xdead);
            var hiddenGitId = FakeId(0x9001);
            var toolsId = FakeId(0x9002);
            var schemasId = FakeId(0x9003);
            var unitTestId = FakeId(0x9004);
            var suiteTestsId = FakeId(0x9005);

            // 1. Active C# file with line 1 header, line 2 comment (must be ignored), line 3 URL + active constant, line 4 SHA256 (must not match!)
            var csPath = Path.Combine(tempModRoot, "src", "BalanceConstants.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(csPath)!);
            File.WriteAllText(
                csPath,
                $"namespace Mod;\n" +
                $"// Old removed ID {commentedId} should be ignored in comments\n" +
                $"public const string UrlAndKey = \"https://example.test // {srcId}\";\n" +
                $"public const string Sha256 = \"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\";\n",
                new UTF8Encoding(false));

            // 2. Active JSONC file with block comment spanning lines 2-3, active ID on line 5
            var jsoncPath = Path.Combine(tempModRoot, "data", "catalog.jsonc");
            Directory.CreateDirectory(Path.GetDirectoryName(jsoncPath)!);
            File.WriteAllText(
                jsoncPath,
                "{\n" +
                "  /* multi-line comment\n" +
                $"     ignoring {commentedId} */\n" +
                "  \"questRef\":\n" +
                $"    \"{jsoncId}\",\n" +
                "}\n",
                new UTF8Encoding(false));

            // 3. Active TypeScript file
            var tsPath = Path.Combine(tempModRoot, "client", "mod.ts");
            Directory.CreateDirectory(Path.GetDirectoryName(tsPath)!);
            File.WriteAllText(tsPath, $"export const JACKET = '{tsId}';\n", new UTF8Encoding(false));

            // 4. Excluded directories by default: .cache, .git, tools, schemas, tests, Mod.Tests, bin, obj, dist, node_modules
            void WriteExcluded(string relDir, string fileName, MongoId id)
            {
                var p = Path.Combine(tempModRoot, relDir, fileName);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, $"\"{id}\"\n", new UTF8Encoding(false));
            }

            WriteExcluded(".cache", "notes.json", hiddenGitId);
            WriteExcluded(".git", "config.json", hiddenGitId);
            WriteExcluded("tools", "gen.js", toolsId);
            WriteExcluded("schemas", "schema.json", schemasId);
            WriteExcluded("tests", "Unit.cs", unitTestId);
            WriteExcluded("MyMod.Tests", "Integration.cs", suiteTestsId);
            WriteExcluded("bin", "out.json", FakeId(0x9006));
            WriteExcluded("obj", "out.cs", FakeId(0x9007));
            WriteExcluded("dist", "bundle.js", FakeId(0x9008));
            WriteExcluded("node_modules", "pkg.js", FakeId(0x9009));

            // Default scan
            var defaultScan = ModDirectoryScanner.ScanDirectories([tempModRoot]);
            Assert.Equal(3, defaultScan.ScannedFileCount);
            Assert.Equal(3, defaultScan.ReferencesById.Count);
            Assert.DoesNotContain(commentedId, defaultScan.ReferencesById.Keys);
            Assert.DoesNotContain(hiddenGitId, defaultScan.ReferencesById.Keys);
            Assert.DoesNotContain(toolsId, defaultScan.ReferencesById.Keys);
            Assert.DoesNotContain(schemasId, defaultScan.ReferencesById.Keys);
            Assert.DoesNotContain(unitTestId, defaultScan.ReferencesById.Keys);
            Assert.DoesNotContain(suiteTestsId, defaultScan.ReferencesById.Keys);

            // Verify exact 1-based file:line provenance!
            var srcProv = Assert.Single(defaultScan.ReferencesById[srcId]);
            Assert.Equal(Path.GetFullPath(csPath), srcProv.Source);
            Assert.Equal(3, srcProv.Line);

            var jsoncProv = Assert.Single(defaultScan.ReferencesById[jsoncId]);
            Assert.Equal(Path.GetFullPath(jsoncPath), jsoncProv.Source);
            Assert.Equal(5, jsoncProv.Line);

            // With includeTests: true -> tests and MyMod.Tests ARE scanned, while .cache/tools/schemas/bin/obj remain excluded
            var withTestsScan = ModDirectoryScanner.ScanDirectories([tempModRoot], includeTests: true);
            Assert.Equal(5, withTestsScan.ScannedFileCount);
            Assert.Contains(unitTestId, withTestsScan.ReferencesById.Keys);
            Assert.Contains(suiteTestsId, withTestsScan.ReferencesById.Keys);
            Assert.DoesNotContain(toolsId, withTestsScan.ReferencesById.Keys);

            // With custom WatchProfile.excludeDirs override -> e.g. excluding only [".*", "bin", "obj", "dist", "node_modules", "*Tests*", "tests"] allows "tools" and "schemas"!
            var customExcludeScan = ModDirectoryScanner.ScanDirectories(
                [tempModRoot],
                includeTests: false,
                excludeDirsOverride: [".*", "bin", "obj", "dist", "node_modules", "tests", "*Tests*"]);
            Assert.Contains(toolsId, customExcludeScan.ReferencesById.Keys);
            Assert.Contains(schemasId, customExcludeScan.ReferencesById.Keys);
            Assert.DoesNotContain(hiddenGitId, customExcludeScan.ReferencesById.Keys);
        }
        finally
        {
            Directory.Delete(tempModRoot, recursive: true);
        }
    }

    [Fact]
    public void ImpactAnalyzer_Validates_And_Flags_Mutations_On_NonKey_Containers_And_Quests_Even_When_Parent_Key_Slices_Sections()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var dirA = builderA.BuildDefaultDataset();
        var dirB = builderB.BuildDefaultDataset();

        var snapA = SptDataLoader.LoadFromDirectory(dirA);
        var rawSnapB = SptDataLoader.LoadFromDirectory(dirB);

        // Mutate ONLY non-Key entities in snapB:
        // 1. SafeContainerId (non-Key Item): removed from after.Items, EVEN THOUGH stale orphan references linger in prices.json AND configs/item.json!
        // 2. JacketContainerId (non-Key Item): Grids resized 3x3 -> 4x4 AND Shoreline staticContainers TotalCount 1 -> 3!
        // 3. QuestDebutId (Quest): location changed from Shoreline to "any" AND AvailableForStart level changed 2 -> 5!
        // 4. Dorm206KeyId (Key Item): completely UNCHANGED!
        var itemsB = new Dictionary<MongoId, ItemTemplate>(rawSnapB.Items);
        itemsB.Remove(TestSptDataBuilder.SafeContainerId);
        var jacketBefore = itemsB[TestSptDataBuilder.JacketContainerId];
        itemsB[TestSptDataBuilder.JacketContainerId] = jacketBefore with
        {
            Width = 4,
            Height = 4,
            Grids = [new GridSummary("main", 4, 4, null, null)],
        };

        var fleaPricesB = new Dictionary<MongoId, double>(rawSnapB.Economy.FleaPrices)
        {
            // Lingering orphan flea price for deleted SafeContainerId!
            [TestSptDataBuilder.SafeContainerId] = 55000.0,
        };
        using var itemBlacklistDoc = JsonDocument.Parse($$"""
        {
          "blacklist": ["{{TestSptDataBuilder.ConfigBannedItemId}}", "{{TestSptDataBuilder.SafeContainerId}}"]
        }
        """);
        var configsWithOrphan = new Dictionary<string, JsonElement>(rawSnapB.Configs, StringComparer.Ordinal)
        {
            ["item.json"] = itemBlacklistDoc.RootElement.Clone(),
        };

        var shoreB = rawSnapB.Locations["shoreline"];
        var containersByTplB = new Dictionary<MongoId, StaticContainerTplSummary>(shoreB.StaticContainers.ContainersByTpl)
        {
            [TestSptDataBuilder.JacketContainerId] = new StaticContainerTplSummary(TotalCount: 3, AlwaysSpawnCount: 1, SumProbability: 2.2),
        };
        containersByTplB.Remove(TestSptDataBuilder.SafeContainerId);

        var debutB = rawSnapB.Quests[TestSptDataBuilder.QuestDebutId];
        var updatedStart = debutB.Conditions.AvailableForStart
            .Select(c => c with { Value = 5.0 })
            .ToArray();

        var snapB = rawSnapB with
        {
            Items = itemsB,
            Economy = rawSnapB.Economy with { FleaPrices = fleaPricesB },
            Configs = configsWithOrphan,
            Locations = new Dictionary<string, LocationData>(rawSnapB.Locations, StringComparer.Ordinal)
            {
                ["shoreline"] = shoreB with
                {
                    StaticContainers = shoreB.StaticContainers with { ContainersByTpl = containersByTplB },
                },
            },
            Quests = new Dictionary<MongoId, QuestEntry>(rawSnapB.Quests)
            {
                [TestSptDataBuilder.QuestDebutId] = debutB with
                {
                    Location = "any",
                    Conditions = debutB.Conditions with { AvailableForStart = updatedStart },
                },
            },
        };

        // Create a synthetic mod directory referencing:
        // - Dorm206KeyId (verified clean)
        // - JacketContainerId (non-Key container -> Modified!)
        // - SafeContainerId (non-Key container -> Removed!)
        // - QuestDebutId (Quest -> Modified!)
        // - TraderStorytellerId (Trader -> verified clean)
        // - BrokenTypoId (absent in both -> BrokenId!)
        var brokenTypoId = FakeId(0xbad1);
        var modDir = Path.Combine(Path.GetTempPath(), $"spt_kil_sim_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modDir);
        try
        {
            var constsFile = Path.Combine(modDir, "BalanceConstants.cs");
            File.WriteAllText(
                constsFile,
                $"public static class BalanceConstants {{\n" +
                $"    public const string Jacket = \"{TestSptDataBuilder.JacketContainerId}\";\n" +
                $"    public const string Safe = \"{TestSptDataBuilder.SafeContainerId}\";\n" +
                $"    public const string Broken = \"{brokenTypoId}\";\n" +
                $"}}\n",
                new UTF8Encoding(false));

            var catalogFile = Path.Combine(modDir, "key_catalog.jsonc");
            File.WriteAllText(
                catalogFile,
                "{\n" +
                $"  \"key\": \"{TestSptDataBuilder.Dorm206KeyId}\",\n" +
                $"  \"quest\": \"{TestSptDataBuilder.QuestDebutId}\",\n" +
                $"  \"trader\": \"{TestSptDataBuilder.TraderStorytellerId}\",\n" +
                "}\n",
                new UTF8Encoding(false));

            // Run SptDiffEngine.Diff WITH --parent Key AND --scan-dir modDir!
            var report = SptDiffEngine.Diff(snapA, snapB, new DiffOptions
            {
                ParentFilters = ["Key"],
                ScanDirs = [modDir],
            });

            // Rendered section diffs are sliced by --parent Key -> ZERO Key section changes!
            Assert.False(report.HasSectionChanges);

            // Yet Impact ran against UNSLICED state -> catches BrokenId, Safe Removed, Jacket Modified, and Debut Quest Modified!
            Assert.True(report.HasActionableAlerts);
            Assert.True(report.HasChangesOrAlerts);
            Assert.NotNull(report.Impact);
            Assert.Equal(2, report.Impact!.ScannedFileCount);
            Assert.Equal(6, report.Impact.DistinctReferencedIdCount);

            // 4 IDs still exist in snapB (Dorm206KeyId, JacketContainerId, QuestDebutId, TraderStorytellerId)
            Assert.Equal(4, report.Impact.VerifiedIdCount);

            var alerts = report.Impact.Alerts;
            var brokenAlert = Assert.Single(alerts, a => a.Kind == ImpactAlertKind.BrokenId);
            Assert.Equal(brokenTypoId.Value, brokenAlert.Target);
            Assert.Equal(4, Assert.Single(brokenAlert.Provenance).Line);

            var removedAlert = Assert.Single(alerts, a => a.Kind == ImpactAlertKind.Removed);
            Assert.Equal(TestSptDataBuilder.SafeContainerId.Value, removedAlert.Target);
            Assert.Equal("Item", removedAlert.EntityKind);
            Assert.Equal(3, Assert.Single(removedAlert.Provenance).Line);

            var jacketAlert = Assert.Single(alerts, a =>
                a.Kind == ImpactAlertKind.Modified && a.Target == TestSptDataBuilder.JacketContainerId.Value);
            Assert.Equal("Item", jacketAlert.EntityKind);
            Assert.Equal(2, Assert.Single(jacketAlert.Provenance).Line);
            Assert.Contains(jacketAlert.Details, d => d.Contains("items", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(jacketAlert.Details, d => d.Contains("locations", StringComparison.OrdinalIgnoreCase));

            var questAlert = Assert.Single(alerts, a =>
                a.Kind == ImpactAlertKind.Modified && a.Target == TestSptDataBuilder.QuestDebutId.Value);
            Assert.Equal("Quest", questAlert.EntityKind);
            Assert.Equal("Debut", questAlert.DisplayName);
            Assert.Equal(3, Assert.Single(questAlert.Provenance).Line);
        }
        finally
        {
            Directory.Delete(modDir, recursive: true);
        }
    }

    [Fact]
    public void WatchProfileLoader_Parses_Jsonc_Validates_SchemaVersion_And_Detects_NewWatchedDescendants_WatchedProps_And_WatchedConfigs()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var dirA = builderA.BuildDefaultDataset();
        var dirB = builderB.BuildDefaultDataset();

        var snapA = SptDataLoader.LoadFromDirectory(dirA);
        var rawSnapB = SptDataLoader.LoadFromDirectory(dirB);

        // Accept schemaVersion 1 and 2; reject <1 and >2
        Assert.Equal(1, WatchProfileLoader.Parse("""{ "schemaVersion": 1 }""").SchemaVersion);
        Assert.Equal(2, WatchProfileLoader.Parse("""{ "schemaVersion": 2 }""").SchemaVersion);
        Assert.Throws<InvalidDataException>(() => WatchProfileLoader.Parse("""{ "schemaVersion": 0 }"""));
        Assert.Throws<InvalidDataException>(() => WatchProfileLoader.Parse("""{ "schemaVersion": -1 }"""));
        Assert.Throws<InvalidDataException>(() => WatchProfileLoader.Parse("""{ "schemaVersion": 3 }"""));

        // Add a brand-new key item under MechKeyNodeId in snapB, mutate RigItemId's Grids, and mutate hideout.json config!
        var brandNewKeyId = FakeId(0x7777);
        using var emptyDoc = JsonDocument.Parse("{}");
        var newKeyTpl = new ItemTemplate(
            Id: brandNewKeyId,
            Name: "key_new_resort_999",
            ParentId: TestSptDataBuilder.MechKeyNodeId,
            Type: "Item",
            ProtoId: null,
            Width: 1,
            Height: 1,
            QuestItem: false,
            RarityPvE: "Rare",
            MaxUses: 40,
            CanSellOnRagfair: true,
            CanRequireOnRagfair: true,
            Grids: [],
            Props: emptyDoc.RootElement.Clone());

        var itemsB = new Dictionary<MongoId, ItemTemplate>(rawSnapB.Items)
        {
            [brandNewKeyId] = newKeyTpl,
            [TestSptDataBuilder.RigItemId] = rawSnapB.Items[TestSptDataBuilder.RigItemId] with
            {
                Grids = [new GridSummary("1", 2, 3, null, null)],
            },
        };
        var localesB = new Dictionary<string, string>(rawSnapB.Locales, StringComparer.Ordinal)
        {
            [$"{brandNewKeyId} Name"] = "Health Resort 999 key",
        };
        using var pmcCfgDoc = JsonDocument.Parse("""{ "customOutfits": {} }""");
        using var newModCfgDoc = JsonDocument.Parse("""{ "spawnRules": { "enabled": true } }""");
        var configsB = new Dictionary<string, JsonElement>(rawSnapB.Configs, StringComparer.Ordinal)
        {
            ["pmc.json"] = pmcCfgDoc.RootElement.Clone(),
            ["newfeature.json"] = newModCfgDoc.RootElement.Clone(),
        };

        var snapB = rawSnapB with
        {
            Items = itemsB,
            Locales = localesB,
            Configs = configsB,
        };

        var watchDir = Path.Combine(Path.GetTempPath(), $"spt_watch_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(watchDir);
        try
        {
            var watchPath = Path.Combine(watchDir, "watch.jsonc");
            File.WriteAllText(
                watchPath,
                $$"""
                {
                  // JSONC comment + trailing commas!
                  "schemaVersion": 1,
                  "scanDirs": [],
                  "watchedParents": ["Key", "Item"],
                  "watchedIds": ["{{TestSptDataBuilder.HbKeysCatId}}", "{{TestSptDataBuilder.SuitUsecId}}"],
                  "watchedProps": ["Grids"],
                  "watchedConfigs": ["pmc.json:customOutfits", "newfeature.json:spawnRules"],
                }
                """,
                new UTF8Encoding(false));

            var profile = WatchProfileLoader.Load(watchPath);
            Assert.Equal(1, profile.SchemaVersion);
            Assert.Null(profile.ExcludeDirs);

            var report = SptDiffEngine.Diff(snapA, snapB, new DiffOptions
            {
                ParentFilters = ["Key"],
                WatchProfilePath = watchPath,
            });

            Assert.NotNull(report.Impact);
            // HbKeysCatId (HandbookCategory) and SuitUsecId (Suit) both resolve cleanly with 0 false BrokenId alarms!
            Assert.DoesNotContain(report.Impact!.Alerts, a => a.Kind == ImpactAlertKind.BrokenId);
            Assert.Equal(2, report.Impact.VerifiedIdCount);

            // Brand-new key under watchedParents "Key" -> NewWatchedDescendant!
            var newDescAlert = Assert.Single(report.Impact.Alerts, a =>
                a.Kind == ImpactAlertKind.NewWatchedDescendant && a.Target == brandNewKeyId.Value);
            Assert.Equal("Health Resort 999 key", newDescAlert.DisplayName);

            // RigItemId under watchedParents "Item" mutated watchedProps "Grids" -> Modified!
            Assert.Contains(report.Impact.Alerts, a =>
                a.Kind == ImpactAlertKind.Modified && a.Target == TestSptDataBuilder.RigItemId.Value);

            // Watched config selector pmc.json:customOutfits mutated AND newly added newfeature.json:spawnRules detected -> Modified!
            Assert.Contains(report.Impact.Alerts, a =>
                a.Kind == ImpactAlertKind.Modified && a.Target == "pmc.json:customOutfits" && a.EntityKind == "Config");
            Assert.Contains(report.Impact.Alerts, a =>
                a.Kind == ImpactAlertKind.Modified && a.Target == "newfeature.json:spawnRules" && a.EntityKind == "Config");
        }
        finally
        {
            Directory.Delete(watchDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"watchedTypo":["Key"]}""")]
    [InlineData("""{"schemaVersion":1,"ExcludedDirs":["bin"]}""")]
    [InlineData("""{"$schema":123,"schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":1,"scanDirs":null}""")]
    [InlineData("""{"schemaVersion":1,"watchedParents":null}""")]
    [InlineData("""{"schemaVersion":1,"watchedIds":null}""")]
    [InlineData("""{"schemaVersion":1,"watchedProps":null}""")]
    [InlineData("""{"schemaVersion":1,"watchedConfigs":null}""")]
    [InlineData("""{"schemaVersion":1,"scanDirs":[""]}""")]
    [InlineData("""{"schemaVersion":1,"excludeDirs":["   "]}""")]
    [InlineData("""{"schemaVersion":1,"watchedParents":[""]}""")]
    [InlineData("""{"schemaVersion":1,"watchedProps":["  "]}""")]
    [InlineData("""{"schemaVersion":1,"watchedConfigs":[""]}""")]
    [InlineData("""{"schemaVersion":1,"watchedIds":[" 100000000000000000000004 "]}""")]
    public void WatchProfileLoader_Strictly_Enforces_WatchProfile_V1_Schema(string invalidWatchJson)
    {
        Assert.Throws<InvalidDataException>(() => WatchProfileLoader.Parse(invalidWatchJson));
    }

    [Fact]
    public void ImpactAnalyzer_Accepts_V1_And_V2_InMemory_WatchProfiles_And_Rejects_OutOfRange_SchemaVersions_With_SourceLabel()
    {
        using var builder = new TestSptDataBuilder();
        var snap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());

        foreach (var supportedVer in new[] { 1, 2 })
        {
            var validProfile = new WatchProfile(
                SchemaVersion: supportedVer,
                ScanDirs: [],
                ExcludeDirs: null,
                WatchedParents: [],
                WatchedIds: [],
                WatchedProps: [],
                WatchedConfigs: []);

            var report = SptDiffEngine.Diff(snap, snap, new DiffOptions { WatchProfile = validProfile });
            Assert.NotNull(report.Impact);
        }

        foreach (var badVer in new[] { -1, 0, 3, 99 })
        {
            var badInMemory = new WatchProfile(
                SchemaVersion: badVer,
                ScanDirs: [],
                ExcludeDirs: null,
                WatchedParents: [],
                WatchedIds: [],
                WatchedProps: [],
                WatchedConfigs: []);

            var inMemEx = Assert.Throws<InvalidDataException>(() => SptDiffEngine.Diff(snap, snap, new DiffOptions
            {
                WatchProfile = badInMemory,
            }));
            Assert.Contains("<in-memory>", inMemEx.Message, StringComparison.Ordinal);

            var badWithSource = badInMemory with { SourcePath = @"C:\mods\Custom\mod.watch.jsonc" };
            var srcEx = Assert.Throws<InvalidDataException>(() => SptDiffEngine.Diff(snap, snap, new DiffOptions
            {
                WatchProfile = badWithSource,
            }));
            Assert.Contains(@"C:\mods\Custom\mod.watch.jsonc", srcEx.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ImpactAnalyzer_Unresolved_WatchedParents_Preserves_WatchedProps_Scope_Without_AlertStorm()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var snapA = SptDataLoader.LoadFromDirectory(builderA.BuildDefaultDataset());
        var rawSnapB = SptDataLoader.LoadFromDirectory(builderB.BuildDefaultDataset());

        // Mutate MaxUses on Dorm206KeyId (an unrelated item when watchedParents only lists a nonexistent node)
        var itemsB = new Dictionary<MongoId, ItemTemplate>(rawSnapB.Items)
        {
            [TestSptDataBuilder.Dorm206KeyId] = rawSnapB.Items[TestSptDataBuilder.Dorm206KeyId] with { MaxUses = 10 },
        };
        var snapB = rawSnapB with { Items = itemsB };

        var profile = new WatchProfile(
            SchemaVersion: 1,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: ["NonExistentParentNode"],
            WatchedIds: [],
            WatchedProps: ["MaxUses"],
            WatchedConfigs: []);

        var report = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { WatchProfile = profile });

        Assert.NotNull(report.Impact);
        Assert.Single(report.Impact!.Alerts, a => a.Kind == ImpactAlertKind.BrokenId && a.Target == "NonExistentParentNode");
        Assert.DoesNotContain(report.Impact.Alerts, a => a.Kind == ImpactAlertKind.Modified);
    }

    [Fact]
    public void ImpactAnalyzer_Detects_Item_Reparented_Out_Of_WatchedParent_Via_WatchedProps()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var snapA = SptDataLoader.LoadFromDirectory(builderA.BuildDefaultDataset());
        var rawSnapB = SptDataLoader.LoadFromDirectory(builderB.BuildDefaultDataset());

        // Move Dorm206KeyId OUT of MechKeyNodeId (under Key) to ItemRootNodeId (outside Key)
        var itemsB = new Dictionary<MongoId, ItemTemplate>(rawSnapB.Items)
        {
            [TestSptDataBuilder.Dorm206KeyId] = rawSnapB.Items[TestSptDataBuilder.Dorm206KeyId] with
            {
                ParentId = TestSptDataBuilder.RootNodeId,
            },
        };
        var snapB = rawSnapB with { Items = itemsB };

        var profile = new WatchProfile(
            SchemaVersion: 1,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: ["Key"],
            WatchedIds: [],
            WatchedProps: ["_parent"],
            WatchedConfigs: []);

        var report = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { WatchProfile = profile });

        Assert.NotNull(report.Impact);
        var modAlert = Assert.Single(report.Impact!.Alerts, a =>
            a.Kind == ImpactAlertKind.Modified && a.Target == TestSptDataBuilder.Dorm206KeyId.Value);
        Assert.Contains(modAlert.Details, d => d.Contains("ParentId", StringComparison.Ordinal));
    }

    [Fact]
    public void ImpactAnalyzer_WatchedConfigs_Supports_CaseInsensitive_FileName_ArrayPath_Dedup_And_TruncationNotice()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var rawSnapA = SptDataLoader.LoadFromDirectory(builderA.BuildDefaultDataset());
        var rawSnapB = SptDataLoader.LoadFromDirectory(builderB.BuildDefaultDataset());

        using var arrBefore = JsonDocument.Parse("""{ "entries": [ { "value": 1 } ] }""");
        using var arrAfter = JsonDocument.Parse("""{ "entries": [ { "value": 2 } ] }""");
        using var bigBefore = JsonDocument.Parse("""{ "rules": { "k01":1,"k02":1,"k03":1,"k04":1,"k05":1,"k06":1,"k07":1,"k08":1,"k09":1,"k10":1,"k11":1,"k12":1 } }""");
        using var bigAfter = JsonDocument.Parse("""{ "rules": { "k01":2,"k02":2,"k03":2,"k04":2,"k05":2,"k06":2,"k07":2,"k08":2,"k09":2,"k10":2,"k11":2,"k12":2 } }""");
        using var itemAfter = JsonDocument.Parse($$"""{ "blacklist": ["{{TestSptDataBuilder.ConfigBannedItemId}}", "{{TestSptDataBuilder.Dorm206KeyId}}"] }""");

        var configsA = new Dictionary<string, JsonElement>(rawSnapA.Configs, StringComparer.Ordinal)
        {
            ["arraycfg.json"] = arrBefore.RootElement.Clone(),
            ["bigcfg.json"] = bigBefore.RootElement.Clone(),
        };
        var configsB = new Dictionary<string, JsonElement>(rawSnapB.Configs, StringComparer.Ordinal)
        {
            ["item.json"] = itemAfter.RootElement.Clone(),
            ["arraycfg.json"] = arrAfter.RootElement.Clone(),
            ["bigcfg.json"] = bigAfter.RootElement.Clone(),
        };

        var snapA = rawSnapA with { Configs = configsA };
        var snapB = rawSnapB with { Configs = configsB };

        var profile = new WatchProfile(
            SchemaVersion: 1,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: ["NonExistentDup", "NonExistentDup"],
            WatchedIds: [],
            WatchedProps: [],
            WatchedConfigs:
            [
                "ITEM.JSON:blacklist",
                "item.json:blacklist",
                "arraycfg.json:entries[0].value",
                "bigcfg.json:rules",
            ]);

        var report = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { WatchProfile = profile });

        Assert.NotNull(report.Impact);
        // Duplicate unresolved parent emits only 1 BrokenId
        Assert.Single(report.Impact!.Alerts, a => a.Kind == ImpactAlertKind.BrokenId && a.Target == "NonExistentDup");
        // No false BrokenId for ITEM.JSON or entries[0].value
        Assert.DoesNotContain(report.Impact.Alerts, a => a.Kind == ImpactAlertKind.BrokenId && a.EntityKind == "Config");
        // Deduplicated item.json:blacklist alert (1 alert, not 2)
        Assert.Single(report.Impact.Alerts, a => a.Kind == ImpactAlertKind.Modified && string.Equals(a.DisplayName, "item.json:blacklist", StringComparison.OrdinalIgnoreCase));
        // Array-indexed path triggers Modified
        Assert.Single(report.Impact.Alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == "arraycfg.json:entries[0].value");
        // >10 changes includes explicit truncation notice
        var bigAlert = Assert.Single(report.Impact.Alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == "bigcfg.json:rules");
        Assert.Equal(11, bigAlert.Details.Count);
        Assert.Contains("+2 more", bigAlert.Details[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void ModDirectoryScanner_Does_Not_DoubleScan_Alias_Directory_Links_Or_Roots()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_mod_link_{Guid.NewGuid():N}");
        var realDir = Path.Combine(tempRoot, "real");
        var aliasDir = Path.Combine(tempRoot, "alias");
        var cyclicDir = Path.Combine(realDir, "loop");
        Directory.CreateDirectory(realDir);
        try
        {
            var modCs = Path.Combine(realDir, "Mod.cs");
            File.WriteAllText(modCs, $"public const string Key = \"{TestSptDataBuilder.Dorm206KeyId}\";\n", new UTF8Encoding(false));

            CreateDirectoryLink(aliasDir, realDir);
            CreateDirectoryLink(cyclicDir, realDir);

            // 1. Scanning parent containing real/, alias/ -> real/, and cyclic real/loop/ -> real/ must terminate and scan Mod.cs only once
            var parentScan = ModDirectoryScanner.ScanDirectories([tempRoot]);
            Assert.Equal(1, parentScan.ScannedFileCount);
            Assert.Single(parentScan.ReferencesById[TestSptDataBuilder.Dorm206KeyId]);

            // 2. Passing both real/ and alias/ explicitly as separate roots -> must still scan Mod.cs only once
            var dualRootScan = ModDirectoryScanner.ScanDirectories([realDir, aliasDir]);
            Assert.Equal(1, dualRootScan.ScannedFileCount);
            Assert.Single(dualRootScan.ReferencesById[TestSptDataBuilder.Dorm206KeyId]);
        }
        finally
        {
            if (Directory.Exists(cyclicDir))
            {
                Directory.Delete(cyclicDir, recursive: false);
            }

            if (Directory.Exists(aliasDir))
            {
                Directory.Delete(aliasDir, recursive: false);
            }

            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static void CreateDirectoryLink(string linkPath, string targetPath)
    {
        if (OperatingSystem.IsWindows())
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add("mklink");
            psi.ArgumentList.Add("/J");
            psi.ArgumentList.Add(linkPath);
            psi.ArgumentList.Add(targetPath);

            using var proc = System.Diagnostics.Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start cmd.exe for mklink /J.");
            proc.WaitForExit(10_000);
            if (proc.ExitCode != 0)
            {
                throw new IOException($"mklink /J failed: {proc.StandardError.ReadToEnd()}");
            }
        }
        else
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
        }
    }

    [Fact]
    public void WatchProfileLoader_Parses_IgnoredIds_And_Includes_SourcePath_AllowedProperties_And_Whitespace_Hints_In_Errors()
    {
        const string sourcePath = @"C:\mods\MyMod\mod.watch.jsonc";

        var parsed = WatchProfileLoader.Parse(
            """
            {
              "schemaVersion": 1,
              "ignoredIds": ["10000000000000000000DEAD", "10000000000000000000beef"]
            }
            """,
            sourcePath);

        Assert.Equal(["10000000000000000000dead", "10000000000000000000beef"], parsed.IgnoredIds);
        Assert.Empty(WatchProfileLoader.Parse("""{"schemaVersion":1}""", sourcePath).IgnoredIds!);
        Assert.Equal(2, WatchProfileLoader.Parse("""{"schemaVersion":2}""", sourcePath).SchemaVersion);

        // Every InvalidDataException path includes sourcePath
        string[] invalidPayloads =
        [
            "{ broken json",
            "[]",
            """{"$schema":123,"schemaVersion":1}""",
            """{"schemaVersion":0}""",
            """{"schemaVersion":3}""",
            """{"schemaVersion":1,"ignoredIds":null}""",
            """{"schemaVersion":1,"ignoredIds":"not-array"}""",
            """{"schemaVersion":1,"ignoredIds":[123]}""",
            """{"schemaVersion":1,"ignoredIds":["   "]}""",
        ];

        foreach (var payload in invalidPayloads)
        {
            var ex = Assert.Throws<InvalidDataException>(() => WatchProfileLoader.Parse(payload, sourcePath));
            Assert.Contains(sourcePath, ex.Message, StringComparison.Ordinal);
        }

        // Unknown property lists sorted allowed properties + sourcePath
        var unknownPropEx = Assert.Throws<InvalidDataException>(
            () => WatchProfileLoader.Parse("""{"schemaVersion":1,"watchedTypo":[]}""", sourcePath));
        Assert.Contains(sourcePath, unknownPropEx.Message, StringComparison.Ordinal);
        Assert.Contains(
            "$schema, excludeDirs, ignoredIds, scanDirs, schemaVersion, watchedConfigs, watchedIds, watchedParents, watchedProps",
            unknownPropEx.Message,
            StringComparison.Ordinal);

        // Surrounding whitespace on valid 24-hex MongoId appends actionable hint; non-hex garbage does not
        var wsWatchedEx = Assert.Throws<InvalidDataException>(
            () => WatchProfileLoader.Parse("""{"schemaVersion":1,"watchedIds":[" 100000000000000000000004 "]}""", sourcePath));
        Assert.Contains(sourcePath, wsWatchedEx.Message, StringComparison.Ordinal);
        Assert.Contains("(remove surrounding whitespace)", wsWatchedEx.Message, StringComparison.Ordinal);

        var wsIgnoredEx = Assert.Throws<InvalidDataException>(
            () => WatchProfileLoader.Parse("""{"schemaVersion":1,"ignoredIds":["\t10000000000000000000dead\n"]}""", sourcePath));
        Assert.Contains(sourcePath, wsIgnoredEx.Message, StringComparison.Ordinal);
        Assert.Contains("(remove surrounding whitespace)", wsIgnoredEx.Message, StringComparison.Ordinal);

        var badHexEx = Assert.Throws<InvalidDataException>(
            () => WatchProfileLoader.Parse("""{"schemaVersion":1,"ignoredIds":["not-a-valid-mongoid"]}""", sourcePath));
        Assert.Contains(sourcePath, badHexEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("(remove surrounding whitespace)", badHexEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ModDirectoryScanner_ValidateDirectoriesExist_And_ExcludeFiles_Skips_WatchFile_Across_Relative_And_Linked_Paths()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_scan_excl_{Guid.NewGuid():N}");
        var realDir = Path.Combine(tempRoot, "real");
        var subConfigDir = Path.Combine(realDir, "config");
        var aliasDir = Path.Combine(tempRoot, "alias");
        Directory.CreateDirectory(subConfigDir);
        try
        {
            var modCs = Path.Combine(realDir, "Mod.cs");
            var watchJsonc = Path.Combine(subConfigDir, "mod.watch.jsonc");
            var customExportJson = Path.Combine(subConfigDir, "custom_export.json");
            var ignoredCustomId = FakeId(0xdead);
            var watchOnlyIgnoredId = FakeId(0xbeef);

            File.WriteAllText(
                modCs,
                $"public const string Key = \"{TestSptDataBuilder.Dorm206KeyId}\";\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                watchJsonc,
                $$"""
                {
                  "schemaVersion": 1,
                  "watchedIds": ["{{TestSptDataBuilder.Dorm206KeyId}}"],
                  "ignoredIds": ["{{watchOnlyIgnoredId}}"]
                }
                """,
                new UTF8Encoding(false));
            File.WriteAllText(
                customExportJson,
                $$"""
                {
                  "exportedKey": "{{TestSptDataBuilder.Dorm206KeyId}}",
                  "customId": "{{ignoredCustomId}}"
                }
                """,
                new UTF8Encoding(false));

            // 1. ValidateDirectoriesExist checks existing dirs, ignores whitespace, and rejects missing dirs or file paths
            ModDirectoryScanner.ValidateDirectoriesExist([realDir, "   "]);
            var missingDir = Path.Combine(tempRoot, "does_not_exist");
            var missingEx = Assert.Throws<DirectoryNotFoundException>(
                () => ModDirectoryScanner.ValidateDirectoriesExist([realDir, missingDir]));
            Assert.Contains(Path.GetFullPath(missingDir), missingEx.Message, StringComparison.Ordinal);
            Assert.Throws<DirectoryNotFoundException>(() => ModDirectoryScanner.ValidateDirectoriesExist([modCs]));

            // 2. Without excludeFiles -> mod.watch.jsonc is auto-skipped by WatchProfile signature, while custom_export.json IS scanned
            var unexcludedScan = ModDirectoryScanner.ScanDirectories([realDir]);
            Assert.Equal(2, unexcludedScan.ScannedFileCount);
            Assert.Equal(1, unexcludedScan.SkippedGeneratedFileCount);
            Assert.DoesNotContain(watchOnlyIgnoredId, unexcludedScan.ReferencesById.Keys);
            Assert.Contains(ignoredCustomId, unexcludedScan.ReferencesById.Keys);
            Assert.Equal(2, unexcludedScan.ReferencesById[TestSptDataBuilder.Dorm206KeyId].Count);

            // 3. With relative excludeFiles path -> custom_export.json excluded from ScannedFileCount and ReferencesById
            var relativeExportPath = Path.Combine(realDir, "config", "..", "config", "custom_export.json");
            var excludedScan = ModDirectoryScanner.ScanDirectories([realDir], excludeFiles: [relativeExportPath]);
            Assert.Equal(1, excludedScan.ScannedFileCount);
            Assert.DoesNotContain(ignoredCustomId, excludedScan.ReferencesById.Keys);
            Assert.DoesNotContain(watchOnlyIgnoredId, excludedScan.ReferencesById.Keys);
            var singleProv = Assert.Single(excludedScan.ReferencesById[TestSptDataBuilder.Dorm206KeyId]);
            Assert.Equal(Path.GetFullPath(modCs), singleProv.Source);
            Assert.Equal(1, singleProv.Line);

            // 4. Canonical symlink/junction resolution: alias/config/custom_export.json <-> real/
            CreateDirectoryLink(aliasDir, realDir);
            var aliasExportPath = Path.Combine(aliasDir, "config", "custom_export.json");

            var scanRealExcludeAlias = ModDirectoryScanner.ScanDirectories([realDir], excludeFiles: [aliasExportPath]);
            Assert.Equal(1, scanRealExcludeAlias.ScannedFileCount);
            Assert.DoesNotContain(ignoredCustomId, scanRealExcludeAlias.ReferencesById.Keys);

            var scanAliasExcludeReal = ModDirectoryScanner.ScanDirectories([aliasDir], excludeFiles: [customExportJson]);
            Assert.Equal(1, scanAliasExcludeReal.ScannedFileCount);
            Assert.DoesNotContain(ignoredCustomId, scanAliasExcludeReal.ReferencesById.Keys);
        }
        finally
        {
            if (Directory.Exists(aliasDir))
            {
                Directory.Delete(aliasDir, recursive: false);
            }

            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void ImpactAnalyzer_IgnoredIds_Suppresses_BrokenId_Removed_Modified_NewDescendant_WatchedProps_And_SelfScan()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var snapA = SptDataLoader.LoadFromDirectory(builderA.BuildDefaultDataset());
        var rawSnapB = SptDataLoader.LoadFromDirectory(builderB.BuildDefaultDataset());

        var customBrokenId = FakeId(0xdead);
        var newIgnoredKeyId = FakeId(0x7778);
        var newActiveKeyId = FakeId(0x7779);
        using var emptyDoc = JsonDocument.Parse("{}");

        ItemTemplate CreateKeyTemplate(MongoId id, string name) => new(
            Id: id,
            Name: name,
            ParentId: TestSptDataBuilder.MechKeyNodeId,
            Type: "Item",
            ProtoId: null,
            Width: 1,
            Height: 1,
            QuestItem: false,
            RarityPvE: "Rare",
            MaxUses: 40,
            CanSellOnRagfair: true,
            CanRequireOnRagfair: true,
            Grids: [],
            Props: emptyDoc.RootElement.Clone());

        var itemsB = new Dictionary<MongoId, ItemTemplate>(rawSnapB.Items)
        {
            [newIgnoredKeyId] = CreateKeyTemplate(newIgnoredKeyId, "key_ignored_new"),
            [newActiveKeyId] = CreateKeyTemplate(newActiveKeyId, "key_active_new"),
            [TestSptDataBuilder.Dorm206KeyId] = rawSnapB.Items[TestSptDataBuilder.Dorm206KeyId] with { MaxUses = 10 },
        };
        itemsB.Remove(TestSptDataBuilder.SafeContainerId);

        var debutB = rawSnapB.Quests[TestSptDataBuilder.QuestDebutId];
        var snapB = rawSnapB with
        {
            Items = itemsB,
            Quests = new Dictionary<MongoId, QuestEntry>(rawSnapB.Quests)
            {
                [TestSptDataBuilder.QuestDebutId] = debutB with { Location = "any" },
            },
        };

        var modDir = Path.Combine(Path.GetTempPath(), $"spt_ignore_mod_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modDir);
        try
        {
            var modCs = Path.Combine(modDir, "Mod.cs");
            File.WriteAllText(
                modCs,
                "public static class ModIds {\n" +
                $"    public const string Weapon = \"{TestSptDataBuilder.WeaponItemId}\";\n" +
                $"    public const string Custom = \"{customBrokenId}\";\n" +
                $"    public const string RemovedSafe = \"{TestSptDataBuilder.SafeContainerId}\";\n" +
                $"    public const string ModifiedQuest = \"{TestSptDataBuilder.QuestDebutId}\";\n" +
                "}\n",
                new UTF8Encoding(false));

            // Place mod.watch.jsonc directly inside modDir with scanDirs: ["."] to verify self-scan skip!
            var watchPath = Path.Combine(modDir, "mod.watch.jsonc");
            File.WriteAllText(
                watchPath,
                $$"""
                {
                  "schemaVersion": 1,
                  "scanDirs": ["."],
                  "watchedParents": ["Key"],
                  "watchedIds": ["{{TestSptDataBuilder.TraderPraporId}}", "{{customBrokenId}}"],
                  "ignoredIds": [
                    "{{customBrokenId}}",
                    "{{TestSptDataBuilder.SafeContainerId}}",
                    "{{TestSptDataBuilder.QuestDebutId}}",
                    "{{newIgnoredKeyId}}",
                    "{{TestSptDataBuilder.Dorm206KeyId}}"
                  ],
                  "watchedProps": ["MaxUses"]
                }
                """,
                new UTF8Encoding(false));

            var report = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { WatchProfilePath = watchPath });
            Assert.NotNull(report.Impact);

            // Only Mod.cs was scanned (mod.watch.jsonc was skipped)
            Assert.Equal(1, report.Impact!.ScannedFileCount);

            // Active non-ignored refs: WeaponItemId (from Mod.cs) + TraderPraporId (from watchedIds)
            Assert.Equal(2, report.Impact.DistinctReferencedIdCount);
            Assert.Equal(2, report.Impact.VerifiedIdCount);

            var praporRef = Assert.Single(report.Impact.VerifiedIds, v => v.Id == TestSptDataBuilder.TraderPraporId);
            var praporProv = Assert.Single(praporRef.Provenance);
            Assert.Null(praporProv.Line);

            // Only newActiveKeyId emits an alert; BrokenId, Removed, Modified, newIgnoredKeyId, and Dorm206KeyId watchedProps are all suppressed!
            var singleAlert = Assert.Single(report.Impact.Alerts);
            Assert.Equal(ImpactAlertKind.NewWatchedDescendant, singleAlert.Kind);
            Assert.Equal(newActiveKeyId.Value, singleAlert.Target);
        }
        finally
        {
            Directory.Delete(modDir, recursive: true);
        }
    }

    [Fact]
    public void ImpactAnalyzer_WatchedProps_Preserves_Scope_When_All_Scoped_Ids_Are_Ignored_And_Filters_Global_WatchedProps()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var snapA = SptDataLoader.LoadFromDirectory(builderA.BuildDefaultDataset());
        var rawSnapB = SptDataLoader.LoadFromDirectory(builderB.BuildDefaultDataset());

        // Mutate Grids on BOTH JacketContainerId and RigItemId
        var itemsB = new Dictionary<MongoId, ItemTemplate>(rawSnapB.Items)
        {
            [TestSptDataBuilder.JacketContainerId] = rawSnapB.Items[TestSptDataBuilder.JacketContainerId] with
            {
                Grids = [new GridSummary("main", 4, 4, null, null)],
            },
            [TestSptDataBuilder.RigItemId] = rawSnapB.Items[TestSptDataBuilder.RigItemId] with
            {
                Grids = [new GridSummary("1", 2, 3, null, null)],
            },
        };
        var snapB = rawSnapB with { Items = itemsB };

        // 1. watchedIds all ignored -> must preserve scope and NOT alert-storm on RigItemId!
        var allWatchedIgnoredProfile = new WatchProfile(
            SchemaVersion: 1,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds: [TestSptDataBuilder.JacketContainerId.Value],
            WatchedProps: ["Grids"],
            WatchedConfigs: [],
            IgnoredIds: [TestSptDataBuilder.JacketContainerId.Value]);

        var watchedScopedReport = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { WatchProfile = allWatchedIgnoredProfile });
        Assert.NotNull(watchedScopedReport.Impact);
        Assert.Empty(watchedScopedReport.Impact!.Alerts);

        // 2. scanDirs all ignored -> must preserve scope and NOT alert-storm on RigItemId!
        var modDir = Path.Combine(Path.GetTempPath(), $"spt_all_ignored_scan_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modDir);
        try
        {
            File.WriteAllText(
                Path.Combine(modDir, "Mod.cs"),
                $"public const string Id = \"{TestSptDataBuilder.JacketContainerId}\";\n",
                new UTF8Encoding(false));

            var allScannedIgnoredProfile = new WatchProfile(
                SchemaVersion: 1,
                ScanDirs: [modDir],
                ExcludeDirs: null,
                WatchedParents: [],
                WatchedIds: [],
                WatchedProps: ["Grids"],
                WatchedConfigs: [],
                IgnoredIds: [TestSptDataBuilder.JacketContainerId.Value]);

            var scanScopedReport = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { WatchProfile = allScannedIgnoredProfile });
            Assert.NotNull(scanScopedReport.Impact);
            Assert.Empty(scanScopedReport.Impact!.Alerts);
        }
        finally
        {
            Directory.Delete(modDir, recursive: true);
        }

        // 3. Global watchedProps (zero scanDirs, zero watchedIds, zero watchedParents) -> suppresses ignoredId while still alerting on RigItemId
        var globalWatchedPropsProfile = new WatchProfile(
            SchemaVersion: 1,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds: [],
            WatchedProps: ["Grids"],
            WatchedConfigs: [],
            IgnoredIds: [TestSptDataBuilder.JacketContainerId.Value]);

        var globalReport = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { WatchProfile = globalWatchedPropsProfile });
        Assert.NotNull(globalReport.Impact);
        var singleMod = Assert.Single(globalReport.Impact!.Alerts);
        Assert.Equal(ImpactAlertKind.Modified, singleMod.Kind);
        Assert.Equal(TestSptDataBuilder.RigItemId.Value, singleMod.Target);
    }

    [Fact]
    public void ImpactAnalyzer_And_SptDiffEngine_Reject_Invalid_InMemory_IgnoredIds_FailFast_On_ScanDirs_And_Reuse_Preloaded_WatchProfile()
    {
        using var builder = new TestSptDataBuilder();
        var snap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());
        var unsliced = SptDiffEngine.ComputeUnslicedState(snap, snap);

        foreach (var badIgnored in new[] { "not-a-24-hex-id", " 100000000000000000000004 ", null! })
        {
            var badProfile = new WatchProfile(
                SchemaVersion: 1,
                ScanDirs: [],
                ExcludeDirs: null,
                WatchedParents: [],
                WatchedIds: [],
                WatchedProps: [],
                WatchedConfigs: [],
                IgnoredIds: [badIgnored]);

            Assert.Throws<InvalidDataException>(() => SptDiffEngine.Diff(snap, snap, new DiffOptions { WatchProfile = badProfile }));
            Assert.Throws<InvalidDataException>(() => ImpactAnalyzer.Analyze(unsliced, new DiffOptions { WatchProfile = badProfile }));
        }

        // Fail-fast on missing scanDirs in SptDiffEngine.Diff
        var missingDir = Path.Combine(Path.GetTempPath(), $"spt_missing_dir_{Guid.NewGuid():N}");
        Assert.Throws<DirectoryNotFoundException>(() =>
            SptDiffEngine.Diff(snap, snap, new DiffOptions { ScanDirs = [missingDir] }));

        var profileWithMissingDir = new WatchProfile(
            SchemaVersion: 1,
            ScanDirs: [missingDir],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds: [],
            WatchedProps: [],
            WatchedConfigs: []);
        Assert.Throws<DirectoryNotFoundException>(() =>
            SptDiffEngine.Diff(snap, snap, new DiffOptions { WatchProfile = profileWithMissingDir }));

        // Pre-loaded WatchProfile is forwarded and never re-read from WatchProfilePath
        var validPreloaded = new WatchProfile(
            SchemaVersion: 1,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds: [TestSptDataBuilder.Dorm206KeyId.Value],
            WatchedProps: [],
            WatchedConfigs: [],
            SourcePath: Path.Combine(Path.GetTempPath(), $"spt_deleted_watch_{Guid.NewGuid():N}.jsonc"));

        var report = SptDiffEngine.Diff(snap, snap, new DiffOptions
        {
            WatchProfile = validPreloaded,
            WatchProfilePath = validPreloaded.SourcePath,
        });
        Assert.NotNull(report.Impact);
        Assert.Equal(1, report.Impact!.VerifiedIdCount);
    }

    [Fact]
    public void ImpactAnalyzer_Verifies_Item_And_Slot_Prototype_MongoIds_And_Alerts_When_Prototype_Removed()
    {
        using var builder = new TestSptDataBuilder();
        var baseSnap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());

        var stackSlotProtoId = MongoId.Parse("10000000000000000000aa01");
        var spineProtoOnlyId = MongoId.Parse("10000000000000000000aa02");

        using var boxPropsDoc = JsonDocument.Parse(
            $$"""
            {
              "StackSlots": [
                {
                  "_name": "cartridges",
                  "_proto": "{{stackSlotProtoId}}",
                  "_max_count": 30
                }
              ]
            }
            """);

        var itemsBefore = new Dictionary<MongoId, ItemTemplate>(baseSnap.Items)
        {
            [TestSptDataBuilder.WeaponItemId] = baseSnap.Items[TestSptDataBuilder.WeaponItemId] with
            {
                ProtoId = spineProtoOnlyId,
                Props = boxPropsDoc.RootElement.Clone(),
            },
            // Dorm206KeyId uses AmmoItemId as ProtoId -> AmmoItemId must remain EntityKind "Item", not "ItemPrototype"
            [TestSptDataBuilder.Dorm206KeyId] = baseSnap.Items[TestSptDataBuilder.Dorm206KeyId] with
            {
                ProtoId = TestSptDataBuilder.AmmoItemId,
            },
        };
        var snapBefore = baseSnap with { Items = itemsBefore };

        var profile = new WatchProfile(
            SchemaVersion: 1,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds: [stackSlotProtoId.Value, spineProtoOnlyId.Value, TestSptDataBuilder.AmmoItemId.Value],
            WatchedProps: [],
            WatchedConfigs: []);

        // 1. Self-diff: both prototype IDs resolve as ItemPrototype, while real Item keeps EntityKind "Item"
        var selfReport = SptDiffEngine.Diff(snapBefore, snapBefore, new DiffOptions { WatchProfile = profile });
        Assert.NotNull(selfReport.Impact);
        Assert.Empty(selfReport.Impact!.Alerts);
        Assert.Equal(3, selfReport.Impact.VerifiedIdCount);
        Assert.Contains(selfReport.Impact.VerifiedIds, v => v.Id == stackSlotProtoId && v.EntityKind == "ItemPrototype");
        Assert.Contains(selfReport.Impact.VerifiedIds, v => v.Id == spineProtoOnlyId && v.EntityKind == "ItemPrototype");
        Assert.Contains(selfReport.Impact.VerifiedIds, v => v.Id == TestSptDataBuilder.AmmoItemId && v.EntityKind == "Item");

        // 2. Upgrade diff where stackSlotProtoId disappears from items (even if mentioned in configs) -> Removed alert
        using var afterBlacklistCfg = JsonDocument.Parse($$"""{ "blacklist": ["{{stackSlotProtoId}}"] }""");
        var itemsAfter = new Dictionary<MongoId, ItemTemplate>(itemsBefore)
        {
            [TestSptDataBuilder.WeaponItemId] = itemsBefore[TestSptDataBuilder.WeaponItemId] with
            {
                Props = baseSnap.Items[TestSptDataBuilder.WeaponItemId].Props,
            },
        };
        var configsAfter = new Dictionary<string, JsonElement>(baseSnap.Configs, StringComparer.Ordinal)
        {
            ["item.json"] = afterBlacklistCfg.RootElement.Clone(),
        };
        var snapAfter = baseSnap with { Items = itemsAfter, Configs = configsAfter };

        var upgradeReport = SptDiffEngine.Diff(snapBefore, snapAfter, new DiffOptions { WatchProfile = profile });
        Assert.NotNull(upgradeReport.Impact);
        var removedAlert = Assert.Single(upgradeReport.Impact!.Alerts, a => a.Kind == ImpactAlertKind.Removed);
        Assert.Equal(stackSlotProtoId.Value, removedAlert.Target);
        Assert.Equal("ItemPrototype", removedAlert.EntityKind);
    }

    [Fact]
    public void ImpactAnalyzer_Reports_AutoStart_In_Watched_Quest_Modification_Alert()
    {
        using var builder = new TestSptDataBuilder();
        var snapBefore = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());

        using var emptyExtraDoc = JsonDocument.Parse("{}");
        var autoStartCond = new QuestCondition(
            Id: FakeId(0x9a01).Value,
            ConditionType: "Level",
            Targets: [],
            Value: 5.0,
            CompareMethod: ">=",
            OnlyFoundInRaid: null,
            CounterConditions: [],
            VisibilityConditions: [],
            ExtraProps: emptyExtraDoc.RootElement.Clone());

        var questBefore = snapBefore.Quests[TestSptDataBuilder.QuestDebutId];
        var questsAfter = new Dictionary<MongoId, QuestEntry>(snapBefore.Quests)
        {
            [TestSptDataBuilder.QuestDebutId] = questBefore with
            {
                Conditions = questBefore.Conditions with { AutoStart = [autoStartCond] },
            },
        };
        var snapAfter = snapBefore with { Quests = questsAfter };

        var profile = new WatchProfile(
            SchemaVersion: 2,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds: [TestSptDataBuilder.QuestDebutId.Value],
            WatchedProps: [],
            WatchedConfigs: []);

        var report = SptDiffEngine.Diff(snapBefore, snapAfter, new DiffOptions { WatchProfile = profile });
        Assert.NotNull(report.Impact);
        var modAlert = Assert.Single(report.Impact!.Alerts, a => a.Kind == ImpactAlertKind.Modified);
        Assert.Equal(TestSptDataBuilder.QuestDebutId.Value, modAlert.Target);
        Assert.Equal(["quests: AutoStart (+1 added: Level >= 5)"], modAlert.Details);
    }

    [Fact]
    public void ImpactAnalyzer_Attributes_Location_AccessRequirements_And_Extracts_Item_Mutations_Even_Under_Disjoint_Parent_Filter()
    {
        using var builder = new TestSptDataBuilder();
        var snapBefore = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());

        var shoreBefore = snapBefore.Locations["shoreline"];
        var configuredBefore = shoreBefore with
        {
            Base = shoreBefore.Base with
            {
                AccessRequirements = new SortedDictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.Ordinal)
                {
                    ["menu_PVE"] = new SortedDictionary<MongoId, int>
                    {
                        [TestSptDataBuilder.Dorm206KeyId] = 1,
                    },
                },
            },
            Extracts = new LocationExtractsSummary(
                Exits:
                [
                    new LocationExitEntry("Shoreline_V-Ex", null, null, "Village", 100, null, 0, null, 0, null, 4, null, 60, null, "SharedTimer", "TransferItem", "", TestSptDataBuilder.RoubleItemId, 5000, null, null, false),
                ],
                SecretExits: [],
                AllExtracts:
                [
                    new LocationExitEntry("Dogtag_Gate", "Pmc", "dogtag_gate", "Village", 100, null, 0, null, 0, null, 0, null, 10, null, "Individual", "TransferItem", "", TestSptDataBuilder.DogtagItemId, 1, null, null, false),
                ]),
        };

        var configuredAfter = configuredBefore with
        {
            Base = configuredBefore.Base with
            {
                AccessRequirements = new SortedDictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.Ordinal)
                {
                    ["menu_PVE"] = new SortedDictionary<MongoId, int>
                    {
                        [TestSptDataBuilder.Dorm206KeyId] = 2,
                    },
                },
            },
            Extracts = new LocationExtractsSummary(
                Exits:
                [
                    new LocationExitEntry("Shoreline_V-Ex", null, null, "Village", 100, null, 0, null, 0, null, 4, null, 60, null, "SharedTimer", "TransferItem", "", TestSptDataBuilder.RoubleItemId, 20000, null, null, false),
                ],
                SecretExits:
                [
                    new SecretExitEntry("cassette_secret_raft", TestSptDataBuilder.EncryptedCassetteItemId, true, false, 12, null, false),
                ],
                AllExtracts: []), // Dogtag_Gate removed
        };

        var snapA = snapBefore with
        {
            Locations = new Dictionary<string, LocationData>(snapBefore.Locations, StringComparer.Ordinal)
            {
                ["shoreline"] = configuredBefore,
            },
        };
        var snapB = snapBefore with
        {
            Locations = new Dictionary<string, LocationData>(snapBefore.Locations, StringComparer.Ordinal)
            {
                ["shoreline"] = configuredAfter,
                ["labyrinth"] = snapBefore.Locations["terminal"] with
                {
                    MapKey = "labyrinth",
                    Base = snapBefore.Locations["terminal"].Base with
                    {
                        BaseId = FakeId(0x9988).Value,
                        Id = "Labyrinth",
                        RawName = "Labyrinth",
                        AccessRequirements = new SortedDictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.Ordinal)
                        {
                            ["transit_PVE"] = new SortedDictionary<MongoId, int>
                            {
                                [TestSptDataBuilder.LaserItemId] = 1,
                            },
                        },
                    },
                },
            },
        };

        var profile = new WatchProfile(
            SchemaVersion: 2,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds:
            [
                TestSptDataBuilder.Dorm206KeyId.Value,
                TestSptDataBuilder.RoubleItemId.Value,
                TestSptDataBuilder.EncryptedCassetteItemId.Value,
                TestSptDataBuilder.DogtagItemId.Value,
                TestSptDataBuilder.LaserItemId.Value,
            ],
            WatchedProps: [],
            WatchedConfigs: []);

        var report = SptDiffEngine.Diff(snapA, snapB, new DiffOptions
        {
            ParentFilters = ["weapon_custom_rifle"],
            WatchProfile = profile,
        });

        Assert.False(report.HasSectionChanges);
        Assert.NotNull(report.Impact);
        Assert.Equal(5, report.Impact!.Alerts.Count);

        var keyAlert = Assert.Single(report.Impact.Alerts, a => a.Target == TestSptDataBuilder.Dorm206KeyId.Value);
        Assert.Contains(keyAlert.Details, d => d.Contains("AccessRequirements", StringComparison.Ordinal));

        var roubleAlert = Assert.Single(report.Impact.Alerts, a => a.Target == TestSptDataBuilder.RoubleItemId.Value);
        Assert.Contains(roubleAlert.Details, d => d.Contains("exits", StringComparison.OrdinalIgnoreCase));

        var cassetteAlert = Assert.Single(report.Impact.Alerts, a => a.Target == TestSptDataBuilder.EncryptedCassetteItemId.Value);
        Assert.Contains(cassetteAlert.Details, d => d.Contains("secretExits", StringComparison.OrdinalIgnoreCase));

        var dogtagAlert = Assert.Single(report.Impact.Alerts, a => a.Target == TestSptDataBuilder.DogtagItemId.Value);
        Assert.Contains(dogtagAlert.Details, d => d.Contains("allExtracts", StringComparison.OrdinalIgnoreCase));

        var laserAlert = Assert.Single(report.Impact.Alerts, a => a.Target == TestSptDataBuilder.LaserItemId.Value);
        Assert.Contains(laserAlert.Details, d => d.Contains("AccessRequirements (transit_PVE)", StringComparison.Ordinal));
    }

    [Fact]
    public void ImpactAnalyzer_Indexes_Hideout_And_ItemPreset_Entities_And_Flags_Removals_And_Mutations()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();
        var snapA = SptDataLoader.LoadFromDirectory(builderA.BuildDefaultDataset());
        var rawSnapB = SptDataLoader.LoadFromDirectory(builderB.BuildDefaultDataset());

        var watchIds = new[]
        {
            TestSptDataBuilder.HideoutAreaWorkbenchId.Value,
            TestSptDataBuilder.HideoutRecipeRifleId.Value,
            TestSptDataBuilder.HideoutScavRecipeId.Value,
            TestSptDataBuilder.HideoutCustomisationFloorId.Value,
            TestSptDataBuilder.HideoutCustomisationSlotId.Value,
            TestSptDataBuilder.GlobalWeaponPresetId.Value,
            TestSptDataBuilder.RigItemId.Value,
        };

        var profile = new WatchProfile(
            SchemaVersion: 2,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds: watchIds,
            WatchedProps: [],
            WatchedConfigs: []);

        // 1. Clean self-diff verifies all 7 IDs with exact EntityKind and English DisplayName
        var cleanReport = SptDiffEngine.Diff(snapA, snapA, new DiffOptions { WatchProfile = profile });
        Assert.NotNull(cleanReport.Impact);
        Assert.Empty(cleanReport.Impact!.Alerts);
        Assert.Equal(7, cleanReport.Impact.VerifiedIdCount);

        Assert.Contains(cleanReport.Impact.VerifiedIds, v =>
            v.Id == TestSptDataBuilder.HideoutAreaWorkbenchId && v.EntityKind == "HideoutArea" && v.DisplayName == "Workbench");
        Assert.Contains(cleanReport.Impact.VerifiedIds, v =>
            v.Id == TestSptDataBuilder.HideoutRecipeRifleId && v.EntityKind == "HideoutRecipe" && v.DisplayName.Contains("Custom Rifle", StringComparison.Ordinal));
        Assert.Contains(cleanReport.Impact.VerifiedIds, v =>
            v.Id == TestSptDataBuilder.HideoutScavRecipeId && v.EntityKind == "HideoutRecipe");
        Assert.Contains(cleanReport.Impact.VerifiedIds, v =>
            v.Id == TestSptDataBuilder.HideoutCustomisationFloorId && v.EntityKind == "HideoutCustomisation" && v.DisplayName == "Config Referenced Jacket");
        Assert.Contains(cleanReport.Impact.VerifiedIds, v =>
            v.Id == TestSptDataBuilder.HideoutCustomisationSlotId && v.EntityKind == "HideoutCustomisation" && v.DisplayName.Contains("Poster_Workbench_1", StringComparison.Ordinal));
        Assert.Contains(cleanReport.Impact.VerifiedIds, v =>
            v.Id == TestSptDataBuilder.GlobalWeaponPresetId && v.EntityKind == "ItemPreset" && v.DisplayName == "Custom Rifle Default");

        // 2. Remove HideoutRecipeRifleId (even when referenced in configs!), modify Workbench area, customisation slot, global weapon preset, and bot assault RigItemId weight
        using var orphanCfgDoc = JsonDocument.Parse($$"""{ "orphanRef": "{{TestSptDataBuilder.HideoutRecipeRifleId}}" }""");
        var configsB = new Dictionary<string, JsonElement>(rawSnapB.Configs, StringComparer.Ordinal)
        {
            ["orphan.json"] = orphanCfgDoc.RootElement.Clone(),
        };

        var areasB = new SortedDictionary<MongoId, HideoutAreaEntry>(rawSnapB.Hideout.Areas.ToDictionary());
        areasB[TestSptDataBuilder.HideoutAreaWorkbenchId] = areasB[TestSptDataBuilder.HideoutAreaWorkbenchId] with { NeedsFuel = false };

        var recipesB = new SortedDictionary<MongoId, HideoutRecipeEntry>(rawSnapB.Hideout.Recipes.ToDictionary());
        recipesB.Remove(TestSptDataBuilder.HideoutRecipeRifleId);

        var slotsB = new SortedDictionary<MongoId, HideoutCustomisationSlotEntry>(rawSnapB.Hideout.CustomisationSlots.ToDictionary());
        slotsB[TestSptDataBuilder.HideoutCustomisationSlotId] = slotsB[TestSptDataBuilder.HideoutCustomisationSlotId] with { IsEnabled = false };

        var presetsB = new SortedDictionary<MongoId, GlobalItemPresetEntry>(rawSnapB.Globals.ItemPresets.ToDictionary());
        presetsB[TestSptDataBuilder.GlobalWeaponPresetId] = presetsB[TestSptDataBuilder.GlobalWeaponPresetId] with { ChangeWeaponName = true };

        var assaultB = rawSnapB.Bots.Types["assault"];
        var eqB = new SortedDictionary<string, IReadOnlyDictionary<MongoId, double>>(assaultB.Inventory.Equipment.ToDictionary(), StringComparer.Ordinal)
        {
            ["TacticalVest"] = new SortedDictionary<MongoId, double> { [TestSptDataBuilder.RigItemId] = 950.0 },
        };
        var botTypesB = new SortedDictionary<string, BotTypeData>(rawSnapB.Bots.Types.ToDictionary(), StringComparer.Ordinal)
        {
            ["assault"] = assaultB with { Inventory = assaultB.Inventory with { Equipment = eqB } },
        };

        var snapB = rawSnapB with
        {
            Configs = configsB,
            Hideout = rawSnapB.Hideout with
            {
                Areas = areasB,
                Recipes = recipesB,
                CustomisationSlots = slotsB,
            },
            Globals = rawSnapB.Globals with { ItemPresets = presetsB },
            Bots = rawSnapB.Bots with { Types = botTypesB },
        };

        var diffReport = SptDiffEngine.Diff(snapA, snapB, new DiffOptions
        {
            ParentFilters = ["Key"], // Slice output to Key while ImpactAnalyzer runs unsliced!
            WatchProfile = profile,
        });

        Assert.NotNull(diffReport.Impact);
        var alerts = diffReport.Impact!.Alerts;

        var removedRecipe = Assert.Single(alerts, a =>
            a.Kind == ImpactAlertKind.Removed && a.Target == TestSptDataBuilder.HideoutRecipeRifleId.Value);
        Assert.Equal("HideoutRecipe", removedRecipe.EntityKind);

        Assert.Contains(alerts, a =>
            a.Kind == ImpactAlertKind.Modified
            && a.Target == TestSptDataBuilder.HideoutAreaWorkbenchId.Value
            && a.EntityKind == "HideoutArea");
        Assert.Contains(alerts, a =>
            a.Kind == ImpactAlertKind.Modified
            && a.Target == TestSptDataBuilder.HideoutCustomisationSlotId.Value
            && a.EntityKind == "HideoutCustomisation");
        Assert.Contains(alerts, a =>
            a.Kind == ImpactAlertKind.Modified
            && a.Target == TestSptDataBuilder.GlobalWeaponPresetId.Value
            && a.EntityKind == "ItemPreset");
        var rigAlert = Assert.Single(alerts, a =>
            a.Kind == ImpactAlertKind.Modified && a.Target == TestSptDataBuilder.RigItemId.Value);
        Assert.Contains(rigAlert.Details, d => d.Contains("bots (assault)", StringComparison.Ordinal));
    }

    [Fact]
    public void ImpactAnalyzer_Emits_Reparented_On_WatchedItem_ParentEdit_WatchedParent_SubtreeExit_And_IntermediateNode_Insertion()
    {
        using var builder = new TestSptDataBuilder();
        var baseSnap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());
        using var emptyDoc = JsonDocument.Parse("{}");
        var emptyProps = emptyDoc.RootElement.Clone();

        ItemTemplate MakeTpl(MongoId id, string name, MongoId? parentId, string type = "Item") =>
            new(id, name, parentId, type, null, 1, 1, false, "Common", null, true, true, [], emptyProps);

        var infoNode = FakeId(0x6101);
        var questItemNode = FakeId(0x6102);
        var headwearNode = FakeId(0x6103);
        var helmetInterNode = FakeId(0x6104);
        var exitedQuestFolder = FakeId(0x6111);
        var ignoredExitedItem = FakeId(0x6112);
        var deletedInfoItem = FakeId(0x6113);
        var ulachHelmet = FakeId(0x6114);
        var directWatchedItem = FakeId(0x6115);

        var itemsA = new Dictionary<MongoId, ItemTemplate>(baseSnap.Items)
        {
            [infoNode] = MakeTpl(infoNode, "Info", TestSptDataBuilder.RootNodeId, "Node"),
            [questItemNode] = MakeTpl(questItemNode, "QuestItem", TestSptDataBuilder.RootNodeId, "Node"),
            [headwearNode] = MakeTpl(headwearNode, "Headwear", TestSptDataBuilder.RootNodeId, "Node"),
            [exitedQuestFolder] = MakeTpl(exitedQuestFolder, "quest_folder", infoNode),
            [ignoredExitedItem] = MakeTpl(ignoredExitedItem, "ignored_quest_item", infoNode),
            [deletedInfoItem] = MakeTpl(deletedInfoItem, "deleted_info_item", infoNode),
            [ulachHelmet] = MakeTpl(ulachHelmet, "helmet_ulach", headwearNode),
            [directWatchedItem] = MakeTpl(directWatchedItem, "direct_watched", TestSptDataBuilder.RootNodeId),
        };

        var itemsB = new Dictionary<MongoId, ItemTemplate>(itemsA)
        {
            // (a) Direct watchedIds item ParentId changed Root -> QuestItem
            [directWatchedItem] = itemsA[directWatchedItem] with { ParentId = questItemNode },
            // (b) Subtree exit out of watchedParents "Info" -> "QuestItem"
            [exitedQuestFolder] = itemsA[exitedQuestFolder] with { ParentId = questItemNode },
            // Ignored item also exits "Info" -> must NOT alert
            [ignoredExitedItem] = itemsA[ignoredExitedItem] with { ParentId = questItemNode },
            // (c) Intermediate node Helmet inserted under watchedParents "Headwear": Headwear -> Helmet -> Ulach
            [helmetInterNode] = MakeTpl(helmetInterNode, "Helmet", headwearNode, "Node"),
            [ulachHelmet] = itemsA[ulachHelmet] with { ParentId = helmetInterNode },
        };
        // Deleted item under "Info" must NOT emit Reparented
        itemsB.Remove(deletedInfoItem);

        var locales = new Dictionary<string, string>(baseSnap.Locales, StringComparer.Ordinal)
        {
            [$"{infoNode} Name"] = "Info",
            [$"{questItemNode} Name"] = "Quest Items",
            [$"{headwearNode} Name"] = "Headwear",
            [$"{helmetInterNode} Name"] = "Helmets",
            [$"{exitedQuestFolder} Name"] = "Intelligence Folder",
            [$"{ulachHelmet} Name"] = "ULACH Helmet",
            [$"{directWatchedItem} Name"] = "Direct Watched Item",
        };

        var snapA = baseSnap with { Items = itemsA, Locales = locales };
        var snapB = baseSnap with { Items = itemsB, Locales = locales };

        var profile = new WatchProfile(
            SchemaVersion: 2,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: ["Info", "Headwear"],
            WatchedIds: [directWatchedItem.Value],
            WatchedProps: [],
            WatchedConfigs: [],
            IgnoredIds: [ignoredExitedItem.Value]);

        var report = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { WatchProfile = profile });
        Assert.NotNull(report.Impact);
        var reparented = report.Impact!.Alerts.Where(static a => a.Kind == ImpactAlertKind.Reparented).ToArray();

        Assert.Equal(3, reparented.Length);
        Assert.Contains(reparented, a => a.Target == directWatchedItem.Value);
        Assert.Contains(reparented, a => a.Target == exitedQuestFolder.Value && a.Details.Any(d => d.Contains("Info", StringComparison.Ordinal)));
        Assert.Contains(reparented, a => a.Target == ulachHelmet.Value && a.Details.Any(d => d.Contains("Headwear", StringComparison.Ordinal)));
        Assert.DoesNotContain(reparented, a => a.Target == ignoredExitedItem.Value);
        Assert.DoesNotContain(reparented, a => a.Target == deletedInfoItem.Value);
    }

    [Fact]
    public void ImpactAnalyzer_WatchedConfigs_Supports_GlobalsJson_And_BotsCoreJson_And_Rejects_Unknown_WatchedBots_Key()
    {
        Assert.Throws<InvalidDataException>(() =>
            WatchProfileLoader.Parse("""{ "schemaVersion": 2, "watchedBots": ["assault"] }"""));

        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();
        var dirA = builderA.BuildDefaultDataset();
        var dirB = builderB.BuildDefaultDataset();

        var globalsPathB = Path.Combine(dirB, "database", "globals.json");
        File.WriteAllText(
            globalsPathB,
            File.ReadAllText(globalsPathB, Encoding.UTF8)
                .Replace("\"minUserLevel\": 15", "\"minUserLevel\": 20", StringComparison.Ordinal)
                .Replace("\"Level2\": 1500", "\"Level2\": 1800", StringComparison.Ordinal)
                .Replace("\"shoreline\": 0", "\"shoreline\": 0.4", StringComparison.Ordinal),
            new UTF8Encoding(false));

        var botCorePathB = Path.Combine(dirB, "database", "bots", "core.json");
        File.WriteAllText(
            botCorePathB,
            File.ReadAllText(botCorePathB, Encoding.UTF8)
                .Replace("\"SAVAGE_KILL_DIST\": 40.0", "\"SAVAGE_KILL_DIST\": 55", StringComparison.Ordinal),
            new UTF8Encoding(false));

        var snapA = SptDataLoader.LoadFromDirectory(dirA);
        var snapB = SptDataLoader.LoadFromDirectory(dirB);

        var profile = new WatchProfile(
            SchemaVersion: 2,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds: [],
            WatchedProps: [],
            WatchedConfigs:
            [
                "globals.json:RagFair.minUserLevel",
                "globals.json:Mastering.CustomRifle",
                "globals.json:LocationInfection.shoreline",
                "globals.json:NonExistentGlobalKey",
                "bots/core.json:SAVAGE_KILL_DIST",
                "bots/core.json:NON_EXISTENT_BOT_CORE_KEY",
            ]);

        var report = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { WatchProfile = profile });
        Assert.NotNull(report.Impact);
        var alerts = report.Impact!.Alerts;

        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == "globals.json:RagFair.minUserLevel");
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == "globals.json:Mastering.CustomRifle");
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == "globals.json:LocationInfection.shoreline");
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.BrokenId && a.Target == "globals.json:NonExistentGlobalKey");
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == "bots/core.json:SAVAGE_KILL_DIST");
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.BrokenId && a.Target == "bots/core.json:NON_EXISTENT_BOT_CORE_KEY");
    }

    [Fact]
    public void ModDirectoryScanner_Scans_Cfg_Yml_Yaml_Xml_Excludes_Build_Out_Artifacts_Blocks_SelfPoisoning_And_Reports_Dll_Warnings()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();
        var snapA = SptDataLoader.LoadFromDirectory(builderA.BuildDefaultDataset());
        var rawSnapB = SptDataLoader.LoadFromDirectory(builderB.BuildDefaultDataset());

        // Remove SafeContainerId in snapB so any full DiffReport written to disk contains SafeContainerId in items.removed!
        var itemsB = new Dictionary<MongoId, ItemTemplate>(rawSnapB.Items);
        itemsB.Remove(TestSptDataBuilder.SafeContainerId);
        var snapB = rawSnapB with { Items = itemsB };

        var cfgActiveId = FakeId(0xcf01);
        var cfgQuotedId = FakeId(0xcf02);
        var cfgCommentedId = FakeId(0xcfde);

        var ymlSemiId1 = FakeId(0xcf11);
        var ymlSemiId2 = FakeId(0xcf12);
        var yamlQuotedId = FakeId(0xcf13);
        var yamlCommentedId = FakeId(0xcfdf);

        var xmlActiveId = FakeId(0xcf21);
        var xmlCdataId = FakeId(0xcf22);
        var xmlCommentedId = FakeId(0xcfe0);

        var modJsonWithSchemaVerId = TestSptDataBuilder.Dorm206KeyId;
        var buildExcludedId = FakeId(0xcf91);
        var outExcludedId = FakeId(0xcf92);
        var artifactsExcludedId = FakeId(0xcf93);

        var modDir = Path.Combine(Path.GetTempPath(), $"spt_ext_poison_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modDir);
        try
        {
            // 1. BepInEx .cfg file with # and ; comments, apostrophes in unquoted text, and "#" / ";" inside double quotes
            var cfgPath = Path.Combine(modDir, "BepInEx", "config", "MyMod.cfg");
            Directory.CreateDirectory(Path.GetDirectoryName(cfgPath)!);
            File.WriteAllText(
                cfgPath,
                $"## Prapor's plugin settings (old: {cfgCommentedId})\n" +
                $"Description = Prapor's custom reward ; inline comment {cfgCommentedId}\n" +
                $"RewardItem = {cfgActiveId} ; old {cfgCommentedId}\n" +
                $"QuotedUrl = \"https://example.test/#{cfgQuotedId};v2\" # trailing {cfgCommentedId}\n",
                new UTF8Encoding(false));

            // 2. .yml and .yaml files: apostrophe in unquoted value must NOT trap # comment; unquoted ';' in YAML must NOT truncate second ID
            var ymlPath = Path.Combine(modDir, "config", "loot.yml");
            Directory.CreateDirectory(Path.GetDirectoryName(ymlPath)!);
            File.WriteAllText(
                ymlPath,
                $"# Prapor's YAML header {yamlCommentedId}\n" +
                $"title: Prapor's Stash # comment {yamlCommentedId}\n" +
                $"items: {ymlSemiId1};{ymlSemiId2} # comment {yamlCommentedId}\n",
                new UTF8Encoding(false));

            var yamlPath = Path.Combine(modDir, "config", "rules.yaml");
            File.WriteAllText(
                yamlPath,
                $"tag: \"item#{yamlQuotedId}\" # comment {yamlCommentedId}\n",
                new UTF8Encoding(false));

            // 3. .xml file: apostrophe in element text must NOT trap multi-line <!-- ... --> comment; CDATA preserved
            var xmlPath = Path.Combine(modDir, "config", "items.xml");
            File.WriteAllText(
                xmlPath,
                $"<root>\n" +
                $"  <desc>Prapor's stash \"special</desc>\n" +
                $"  <!-- multi-line XML comment\n" +
                $"       old id: {xmlCommentedId} -->\n" +
                $"  <item id=\"{xmlActiveId}\" /><!-- inline {xmlCommentedId} -->\n" +
                $"  <raw><![CDATA[ <!-- {xmlCdataId} --> ]]></raw>\n" +
                $"</root>\n",
                new UTF8Encoding(false));

            // 4. Legitimate mod JSON file that happens to define its own "schemaVersion" alongside custom mod properties -> MUST be scanned!
            var modJsonPath = Path.Combine(modDir, "config", "mod_settings.json");
            File.WriteAllText(
                modJsonPath,
                $$"""
                {
                  "schemaVersion": 2,
                  "customKeyId": "{{modJsonWithSchemaVerId}}"
                }
                """,
                new UTF8Encoding(false));

            // 5. Default excluded directories: build/, out/, artifacts/
            foreach (var (dirName, excludedId) in new[]
            {
                ("build", buildExcludedId),
                ("out", outExcludedId),
                ("artifacts", artifactsExcludedId),
            })
            {
                var p = Path.Combine(modDir, dirName, "generated.json");
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, $"\"{excludedId}\"\n", new UTF8Encoding(false));
            }

            // 6. Self-poisoning artifacts written directly into modDir: a full DiffReport JSON (mentioning SafeContainerId!) and a WatchProfile JSONC
            var priorDiffReportJson = JsonDiffRenderer.Render(SptDiffEngine.Diff(snapA, snapB));
            Assert.Contains(TestSptDataBuilder.SafeContainerId.Value, priorDiffReportJson, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(modDir, "diff-report.json"), priorDiffReportJson, new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(modDir, "mod.watch.jsonc"),
                $$"""
                {
                  "$schema": "https://raw.githubusercontent.com/TerribleTurtle/spt-data-diff/main/schemas/watch-profile.v2.schema.json",
                  "schemaVersion": 2,
                  "scanDirs": ["."],
                  "ignoredIds": ["{{FakeId(0xdead)}}"]
                }
                """,
                new UTF8Encoding(false));

            // Re-scan modDir WITHOUT ExcludedOutputFiles or WatchProfilePath -> neither diff-report.json nor mod.watch.jsonc may poison the scan!
            var scan = ModDirectoryScanner.ScanDirectories([modDir]);
            Assert.Equal(5, scan.ScannedFileCount);
            Assert.Equal(2, scan.SkippedGeneratedFileCount);

            // Active IDs with exact 1-based line numbers
            Assert.Equal(3, Assert.Single(scan.ReferencesById[cfgActiveId]).Line);
            Assert.Equal(4, Assert.Single(scan.ReferencesById[cfgQuotedId]).Line);
            Assert.Equal(3, Assert.Single(scan.ReferencesById[ymlSemiId1]).Line);
            Assert.Equal(3, Assert.Single(scan.ReferencesById[ymlSemiId2]).Line);
            Assert.Equal(1, Assert.Single(scan.ReferencesById[yamlQuotedId]).Line);
            Assert.Equal(5, Assert.Single(scan.ReferencesById[xmlActiveId]).Line);
            Assert.Equal(6, Assert.Single(scan.ReferencesById[xmlCdataId]).Line);
            Assert.Contains(modJsonWithSchemaVerId, scan.ReferencesById.Keys);

            // Commented, build/out/artifacts-excluded, and self-poisoning report/watch IDs are all absent!
            Assert.DoesNotContain(cfgCommentedId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(yamlCommentedId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(xmlCommentedId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(buildExcludedId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(outExcludedId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(artifactsExcludedId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(TestSptDataBuilder.SafeContainerId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(FakeId(0xdead), scan.ReferencesById.Keys);
        }
        finally
        {
            Directory.Delete(modDir, recursive: true);
        }

        // 7. Compiled .dll-only folder (even containing mod.watch.jsonc + diff-report.json) emits .dll ScanWarning; empty folder emits 0-file ScanWarning; scanDirs:[] emits null ScanWarning
        var dllModDir = Path.Combine(Path.GetTempPath(), $"spt_dll_only_{Guid.NewGuid():N}");
        var emptyModDir = Path.Combine(Path.GetTempPath(), $"spt_empty_only_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dllModDir);
        Directory.CreateDirectory(emptyModDir);
        try
        {
            File.WriteAllBytes(Path.Combine(dllModDir, "MyCompiledMod.dll"), [0x4D, 0x5A]);
            File.WriteAllBytes(Path.Combine(dllModDir, "MyCompiledMod.Helper.dll"), [0x4D, 0x5A]);
            File.WriteAllText(
                Path.Combine(dllModDir, "diff-report.json"),
                JsonDiffRenderer.Render(SptDiffEngine.Diff(snapA, snapB)),
                new UTF8Encoding(false));

            var dllReport = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { ScanDirs = [dllModDir] });
            Assert.NotNull(dllReport.Impact);
            Assert.Equal(0, dllReport.Impact!.ScannedFileCount);
            Assert.Equal(1, dllReport.Impact.ConfiguredScanDirCount);
            Assert.Equal(2, dllReport.Impact.SkippedDllCount);
            Assert.Equal(1, dllReport.Impact.SkippedGeneratedFileCount);
            Assert.Empty(dllReport.Impact.Alerts);
            Assert.NotNull(dllReport.Impact.ScanWarning);
            Assert.Contains("2 compiled .dll", dllReport.Impact.ScanWarning!, StringComparison.Ordinal);
            Assert.Contains("source directory", dllReport.Impact.ScanWarning!, StringComparison.OrdinalIgnoreCase);

            var emptyReport = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { ScanDirs = [emptyModDir] });
            Assert.NotNull(emptyReport.Impact);
            Assert.Equal(0, emptyReport.Impact!.ScannedFileCount);
            Assert.Equal(1, emptyReport.Impact.ConfiguredScanDirCount);
            Assert.Equal(0, emptyReport.Impact.SkippedDllCount);
            Assert.NotNull(emptyReport.Impact.ScanWarning);
            Assert.DoesNotContain(".dll", emptyReport.Impact.ScanWarning!, StringComparison.OrdinalIgnoreCase);

            var noScanDirWatchReport = SptDiffEngine.Diff(snapA, snapB, new DiffOptions
            {
                WatchProfile = new WatchProfile(
                    SchemaVersion: 2,
                    ScanDirs: [],
                    ExcludeDirs: null,
                    WatchedParents: [],
                    WatchedIds: [TestSptDataBuilder.Dorm206KeyId.Value],
                    WatchedProps: [],
                    WatchedConfigs: []),
            });
            Assert.NotNull(noScanDirWatchReport.Impact);
            Assert.Equal(0, noScanDirWatchReport.Impact!.ConfiguredScanDirCount);
            Assert.Null(noScanDirWatchReport.Impact.ScanWarning);
        }
        finally
        {
            Directory.Delete(dllModDir, recursive: true);
            Directory.Delete(emptyModDir, recursive: true);
        }
    }

    [Fact]
    public void ImpactAnalyzer_Normalizes_WatchedConfigs_Prefixes_Across_311_40_50_Layouts_And_Sorts_Alerts_By_Urgency()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();
        var dirA = builderA.BuildDefaultDataset();
        var dirB = builderB.BuildDefaultDataset();

        var globalsPathB = Path.Combine(dirB, "database", "globals.json");
        File.WriteAllText(
            globalsPathB,
            File.ReadAllText(globalsPathB, Encoding.UTF8)
                .Replace("\"minUserLevel\": 15", "\"minUserLevel\": 20", StringComparison.Ordinal),
            new UTF8Encoding(false));

        var botCorePathB = Path.Combine(dirB, "database", "bots", "core.json");
        File.WriteAllText(
            botCorePathB,
            File.ReadAllText(botCorePathB, Encoding.UTF8)
                .Replace("\"SAVAGE_KILL_DIST\": 40.0", "\"SAVAGE_KILL_DIST\": 55", StringComparison.Ordinal),
            new UTF8Encoding(false));

        var snapA = SptDataLoader.LoadFromDirectory(dirA);
        var rawSnapB = SptDataLoader.LoadFromDirectory(dirB);

        using var itemAfter = JsonDocument.Parse($$"""{ "blacklist": ["{{TestSptDataBuilder.ConfigBannedItemId}}", "{{TestSptDataBuilder.Dorm206KeyId}}"] }""");
        using var pmcBefore = JsonDocument.Parse("""{ "botRelativeLevelDeltaMax": 5 }""");
        using var pmcAfter = JsonDocument.Parse("""{ "botRelativeLevelDeltaMax": 10 }""");
        using var locCfg = JsonDocument.Parse("""{ "allowDuplicateItems": false }""");

        var configsA = new Dictionary<string, JsonElement>(rawSnapB.Configs, StringComparer.Ordinal)
        {
            ["pmc.json"] = pmcBefore.RootElement.Clone(),
            ["location.json"] = locCfg.RootElement.Clone(),
        };
        var configsB = new Dictionary<string, JsonElement>(rawSnapB.Configs, StringComparer.Ordinal)
        {
            ["item.json"] = itemAfter.RootElement.Clone(),
            ["pmc.json"] = pmcAfter.RootElement.Clone(),
            ["location.json"] = locCfg.RootElement.Clone(),
        };

        var newKeyId = FakeId(0x8101);
        using var emptyPropsDoc = JsonDocument.Parse("{}");
        var itemsB = new Dictionary<MongoId, ItemTemplate>(rawSnapB.Items)
        {
            // Reparented watched item
            [TestSptDataBuilder.Dorm206KeyId] = rawSnapB.Items[TestSptDataBuilder.Dorm206KeyId] with
            {
                ParentId = TestSptDataBuilder.RootNodeId,
            },
            // NewWatchedDescendant under Key
            [newKeyId] = new ItemTemplate(
                newKeyId,
                "key_new_8101",
                TestSptDataBuilder.MechKeyNodeId,
                "Item",
                null,
                1,
                1,
                false,
                "Rare",
                40,
                true,
                true,
                [],
                emptyPropsDoc.RootElement.Clone()),
        };
        // Removed watched item
        itemsB.Remove(TestSptDataBuilder.SafeContainerId);

        var snapWithConfigsA = snapA with { Configs = configsA };
        var snapB = rawSnapB with { Items = itemsB, Configs = configsB };

        var missingWatchedId = FakeId(0x8199);
        var profile = new WatchProfile(
            SchemaVersion: 2,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: ["Key"],
            WatchedIds:
            [
                TestSptDataBuilder.SafeContainerId.Value,
                missingWatchedId.Value,
                TestSptDataBuilder.Dorm206KeyId.Value,
            ],
            WatchedProps: [],
            WatchedConfigs:
            [
                "configs/item.json:blacklist",
                "Server/configs/item.json:blacklist",
                "SPT_Data\\Server\\configs\\pmc",
                "./SPT_Runtime/SPT_Data/Server/configs/location.json",
                "Aki_Data/Server/configs/item.json",
                "SPT_Data/Server/database/globals.json:RagFair.minUserLevel",
                "SPT_Runtime/SPT_Data/database/bots/core.json:SAVAGE_KILL_DIST",
                "configs/globals.json",
                "database/item.json",
                "SPT_Runtime/item.json",
                "configs/",
            ]);

        var report = SptDiffEngine.Diff(snapWithConfigsA, snapB, new DiffOptions { WatchProfile = profile });
        Assert.NotNull(report.Impact);
        var alerts = report.Impact!.Alerts;

        // Valid SPT 3.11 / 4.0 / 5.0 prefixed configs resolve without BrokenId and deduplicate equivalent selectors
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == "configs/item.json:blacklist");
        Assert.DoesNotContain(alerts, a => a.Target == "Server/configs/item.json:blacklist");
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == "SPT_Data\\Server\\configs\\pmc");
        Assert.DoesNotContain(alerts, a => a.Target == "./SPT_Runtime/SPT_Data/Server/configs/location.json"); // unchanged -> 0 alerts (not BrokenId!)
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == "Aki_Data/Server/configs/item.json");
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == "SPT_Data/Server/database/globals.json:RagFair.minUserLevel");
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == "SPT_Runtime/SPT_Data/database/bots/core.json:SAVAGE_KILL_DIST");

        // Bogus cross-domain or bare root prefixes still emit BrokenId
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.BrokenId && a.Target == "configs/globals.json");
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.BrokenId && a.Target == "database/item.json");
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.BrokenId && a.Target == "SPT_Runtime/item.json");
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.BrokenId && a.Target == "configs/");

        // Urgency sort order: Removed -> BrokenId -> Reparented -> Modified -> NewWatchedDescendant, then Target (Ordinal)
        static int ExpectedRank(ImpactAlertKind k) => k switch
        {
            ImpactAlertKind.Removed => 0,
            ImpactAlertKind.BrokenId => 1,
            ImpactAlertKind.Reparented => 2,
            ImpactAlertKind.Modified => 3,
            ImpactAlertKind.NewWatchedDescendant => 4,
            _ => 5,
        };

        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.Removed);
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.BrokenId);
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.Reparented);
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.Modified);
        Assert.Contains(alerts, a => a.Kind == ImpactAlertKind.NewWatchedDescendant);

        for (var i = 1; i < alerts.Count; i++)
        {
            var prev = alerts[i - 1];
            var curr = alerts[i];
            var prevRank = ExpectedRank(prev.Kind);
            var currRank = ExpectedRank(curr.Kind);
            Assert.True(prevRank <= currRank, $"Expected {prev.Kind} (rank {prevRank}) <= {curr.Kind} (rank {currRank}) at index {i}.");
            if (prevRank == currRank)
            {
                Assert.True(
                    string.CompareOrdinal(prev.Target, curr.Target) <= 0,
                    $"Expected Ordinal target order '{prev.Target}' <= '{curr.Target}' within {curr.Kind}.");
            }
        }
    }

    [Fact]
    public void ImpactAnalyzer_Emits_Concrete_BeforeAfter_Deltas_Across_All_Nine_Domains_WatchedProps_And_WatchedConfigs()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();
        var dirA = builderA.BuildDefaultDataset();
        var dirB = builderB.BuildDefaultDataset();

        var globalsPathB = Path.Combine(dirB, "database", "globals.json");
        File.WriteAllText(
            globalsPathB,
            File.ReadAllText(globalsPathB, Encoding.UTF8)
                .Replace("\"minUserLevel\": 15", "\"minUserLevel\": 20", StringComparison.Ordinal)
                .Replace("\"Level2\": 1500", "\"Level2\": 1800", StringComparison.Ordinal),
            new UTF8Encoding(false));

        var botCorePathB = Path.Combine(dirB, "database", "bots", "core.json");
        File.WriteAllText(
            botCorePathB,
            File.ReadAllText(botCorePathB, Encoding.UTF8)
                .Replace("\"SAVAGE_KILL_DIST\": 40.0", "\"SAVAGE_KILL_DIST\": 55", StringComparison.Ordinal),
            new UTF8Encoding(false));

        var snapA = SptDataLoader.LoadFromDirectory(dirA);
        var rawSnapB = SptDataLoader.LoadFromDirectory(dirB);

        // 1. Items: mutate Dorm206KeyId (MaxUses + _props.Weight) and LaserItemId (_props.Weight for watchedProps)
        using var dormPropsBefore = JsonDocument.Parse("""{ "Weight": 0.01 }""");
        using var dormPropsAfter = JsonDocument.Parse("""{ "Weight": 0.05 }""");
        using var laserPropsBefore = JsonDocument.Parse("""{ "Weight": 0.1 }""");
        using var laserPropsAfter = JsonDocument.Parse("""{ "Weight": 0.25 }""");

        var itemsA = new Dictionary<MongoId, ItemTemplate>(snapA.Items)
        {
            [TestSptDataBuilder.Dorm206KeyId] = snapA.Items[TestSptDataBuilder.Dorm206KeyId] with { Props = dormPropsBefore.RootElement.Clone() },
            [TestSptDataBuilder.LaserItemId] = snapA.Items[TestSptDataBuilder.LaserItemId] with { Props = laserPropsBefore.RootElement.Clone() },
        };
        var itemsB = new Dictionary<MongoId, ItemTemplate>(rawSnapB.Items)
        {
            [TestSptDataBuilder.Dorm206KeyId] = rawSnapB.Items[TestSptDataBuilder.Dorm206KeyId] with
            {
                MaxUses = 10,
                Props = dormPropsAfter.RootElement.Clone(),
            },
            [TestSptDataBuilder.LaserItemId] = rawSnapB.Items[TestSptDataBuilder.LaserItemId] with
            {
                Props = laserPropsAfter.RootElement.Clone(),
            },
        };

        // 2. Economy: mutate Dorm206KeyId flea price (20000 -> 25000) and handbook price
        var hbDormBefore = snapA.Economy.HandbookItems[TestSptDataBuilder.Dorm206KeyId];
        var fleaDormBefore = snapA.Economy.FleaPrices[TestSptDataBuilder.Dorm206KeyId];
        var hbItemsB = new Dictionary<MongoId, HandbookItem>(rawSnapB.Economy.HandbookItems)
        {
            [TestSptDataBuilder.Dorm206KeyId] = hbDormBefore with { Price = hbDormBefore.Price + 3000 },
        };
        var fleaPricesB = new Dictionary<MongoId, double>(rawSnapB.Economy.FleaPrices)
        {
            [TestSptDataBuilder.Dorm206KeyId] = fleaDormBefore + 5000,
        };

        // 3. Configs: add ScopeItemId to item.json:blacklist and mutate pmc.json:botRelativeLevelDeltaMax (5 -> 10)
        using var pmcBefore = JsonDocument.Parse("""{ "botRelativeLevelDeltaMax": 5 }""");
        using var pmcAfter = JsonDocument.Parse("""{ "botRelativeLevelDeltaMax": 10 }""");
        using var itemCfgAfter = JsonDocument.Parse($$"""{ "blacklist": ["{{TestSptDataBuilder.ConfigBannedItemId}}", "{{TestSptDataBuilder.ScopeItemId}}"] }""");
        var configsA = new Dictionary<string, JsonElement>(snapA.Configs, StringComparer.Ordinal)
        {
            ["pmc.json"] = pmcBefore.RootElement.Clone(),
        };
        var configsB = new Dictionary<string, JsonElement>(rawSnapB.Configs, StringComparer.Ordinal)
        {
            ["pmc.json"] = pmcAfter.RootElement.Clone(),
            ["item.json"] = itemCfgAfter.RootElement.Clone(),
        };

        // 4. Locations: mutate Dorm206KeyId looseLoot spawnpoints on Shoreline
        var shoreB = rawSnapB.Locations["shoreline"];
        var dormLooseBefore = shoreB.LooseLoot.Spawnpoints[TestSptDataBuilder.Dorm206KeyId];
        var looseSpawnsB = new Dictionary<MongoId, LooseSpawnSummary>(shoreB.LooseLoot.Spawnpoints)
        {
            [TestSptDataBuilder.Dorm206KeyId] = dormLooseBefore with
            {
                SpawnpointCount = dormLooseBefore.SpawnpointCount + 3,
                ExpectedUnits = dormLooseBefore.ExpectedUnits + 1.25,
            },
        };

        // 5. Quests: mutate QuestDebutId Location and AvailableForStart Level (2 -> 5)
        var debutB = rawSnapB.Quests[TestSptDataBuilder.QuestDebutId];
        var updatedStart = debutB.Conditions.AvailableForStart
            .Select(static c => c.ConditionType == "Level" ? c with { Value = 5.0 } : c)
            .ToArray();

        // 6. Traders: mutate Prapor currency (RUB -> USD) and unique WeaponItemId offer LoyaltyLevel (2 -> 4)
        var praporB = rawSnapB.Traders[TestSptDataBuilder.TraderPraporId];
        var offersB = praporB.Offers.ToArray();
        var weaponOfferIdx = Array.FindIndex(offersB, static o => o.RootTpl == TestSptDataBuilder.WeaponItemId);
        var firstOfferBefore = offersB[weaponOfferIdx];
        offersB[weaponOfferIdx] = firstOfferBefore with { LoyaltyLevel = firstOfferBefore.LoyaltyLevel + 2 };

        // 7. Hideout: mutate Workbench NeedsFuel (true -> false) and Rifle Recipe ProductionTime
        var areasB = new SortedDictionary<MongoId, HideoutAreaEntry>(rawSnapB.Hideout.Areas.ToDictionary());
        areasB[TestSptDataBuilder.HideoutAreaWorkbenchId] = areasB[TestSptDataBuilder.HideoutAreaWorkbenchId] with { NeedsFuel = false };
        var recipesB = new SortedDictionary<MongoId, HideoutRecipeEntry>(rawSnapB.Hideout.Recipes.ToDictionary());
        var rifleRecBefore = recipesB[TestSptDataBuilder.HideoutRecipeRifleId];
        recipesB[TestSptDataBuilder.HideoutRecipeRifleId] = rifleRecBefore with { ProductionTime = rifleRecBefore.ProductionTime + 600 };

        // 8. Globals: mutate GlobalWeaponPresetId ChangeWeaponName (false -> true); Mastering & RagFair already mutated above
        var presetsB = new SortedDictionary<MongoId, GlobalItemPresetEntry>(rawSnapB.Globals.ItemPresets.ToDictionary());
        presetsB[TestSptDataBuilder.GlobalWeaponPresetId] = presetsB[TestSptDataBuilder.GlobalWeaponPresetId] with { ChangeWeaponName = true };

        // 9. Bots: mutate assault Equipment TacticalVest RigItemId weight -> 950
        var assaultB = rawSnapB.Bots.Types["assault"];
        var rigWeightBefore = assaultB.Inventory.Equipment["TacticalVest"][TestSptDataBuilder.RigItemId];
        var eqB = new SortedDictionary<string, IReadOnlyDictionary<MongoId, double>>(assaultB.Inventory.Equipment.ToDictionary(), StringComparer.Ordinal)
        {
            ["TacticalVest"] = new SortedDictionary<MongoId, double> { [TestSptDataBuilder.RigItemId] = 950.0 },
        };
        var botTypesB = new SortedDictionary<string, BotTypeData>(rawSnapB.Bots.Types.ToDictionary(), StringComparer.Ordinal)
        {
            ["assault"] = assaultB with { Inventory = assaultB.Inventory with { Equipment = eqB } },
        };

        var configuredSnapA = snapA with { Items = itemsA, Configs = configsA };
        var configuredSnapB = rawSnapB with
        {
            Items = itemsB,
            Economy = rawSnapB.Economy with { HandbookItems = hbItemsB, FleaPrices = fleaPricesB },
            Configs = configsB,
            Locations = new Dictionary<string, LocationData>(rawSnapB.Locations, StringComparer.Ordinal)
            {
                ["shoreline"] = shoreB with { LooseLoot = shoreB.LooseLoot with { Spawnpoints = looseSpawnsB } },
            },
            Quests = new Dictionary<MongoId, QuestEntry>(rawSnapB.Quests)
            {
                [TestSptDataBuilder.QuestDebutId] = debutB with
                {
                    Location = "any",
                    Conditions = debutB.Conditions with { AvailableForStart = updatedStart },
                },
            },
            Traders = new Dictionary<MongoId, TraderEntry>(rawSnapB.Traders)
            {
                [TestSptDataBuilder.TraderPraporId] = praporB with
                {
                    Base = praporB.Base with { Currency = "USD" },
                    Offers = offersB,
                },
            },
            Hideout = rawSnapB.Hideout with { Areas = areasB, Recipes = recipesB },
            Globals = rawSnapB.Globals with { ItemPresets = presetsB },
            Bots = rawSnapB.Bots with { Types = botTypesB },
        };

        var profile = new WatchProfile(
            SchemaVersion: 2,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: ["Item"],
            WatchedIds:
            [
                TestSptDataBuilder.Dorm206KeyId.Value,
                TestSptDataBuilder.ScopeItemId.Value,
                TestSptDataBuilder.QuestDebutId.Value,
                TestSptDataBuilder.TraderPraporId.Value,
                firstOfferBefore.RootTpl.Value,
                TestSptDataBuilder.HideoutAreaWorkbenchId.Value,
                TestSptDataBuilder.HideoutRecipeRifleId.Value,
                TestSptDataBuilder.GlobalWeaponPresetId.Value,
                TestSptDataBuilder.WeaponItemId.Value,
                TestSptDataBuilder.RigItemId.Value,
            ],
            WatchedProps: ["Weight"],
            WatchedConfigs:
            [
                "pmc.json:botRelativeLevelDeltaMax",
                "globals.json:RagFair.minUserLevel",
                "bots/core.json:SAVAGE_KILL_DIST",
            ]);

        var report = SptDiffEngine.Diff(configuredSnapA, configuredSnapB, new DiffOptions { WatchProfile = profile });
        Assert.NotNull(report.Impact);
        var alerts = report.Impact!.Alerts;

        ImpactAlert FindModified(string target) =>
            Assert.Single(alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == target);

        // 1. Items + 2. Economy + 4. Locations on Dorm206KeyId
        var dormAlert = FindModified(TestSptDataBuilder.Dorm206KeyId.Value);
        Assert.Contains(dormAlert.Details, d => d.Contains("items:", StringComparison.Ordinal) && d.Contains("MaxUses: 40 -> 10", StringComparison.Ordinal));
        Assert.Contains(dormAlert.Details, d => d.Contains("items:", StringComparison.Ordinal) && d.Contains("_props.Weight: 0.01 -> 0.05", StringComparison.Ordinal));
        Assert.Contains(dormAlert.Details, d => d.Contains("economy:", StringComparison.Ordinal) && d.Contains($"{fleaDormBefore:0} -> {fleaDormBefore + 5000:0} RUB", StringComparison.Ordinal));
        Assert.Contains(dormAlert.Details, d => d.Contains("economy:", StringComparison.Ordinal) && d.Contains($"{hbDormBefore.Price:0} -> {hbDormBefore.Price + 3000:0} RUB", StringComparison.Ordinal));
        Assert.Contains(dormAlert.Details, d => d.Contains("locations (Shoreline): looseLoot spawnpoints", StringComparison.Ordinal) && d.Contains($"{dormLooseBefore.SpawnpointCount} -> {dormLooseBefore.SpawnpointCount + 3}", StringComparison.Ordinal));

        // watchedProps _props transition on LaserItemId
        var laserAlert = FindModified(TestSptDataBuilder.LaserItemId.Value);
        Assert.Contains(laserAlert.Details, d => d.Contains("_props.Weight", StringComparison.Ordinal) && d.Contains("0.1 -> 0.25", StringComparison.Ordinal));

        // 3. Configs (entity reference + watchedConfigs)
        var scopeAlert = FindModified(TestSptDataBuilder.ScopeItemId.Value);
        Assert.Contains(scopeAlert.Details, d => d.Contains("configs (item.json): blacklist", StringComparison.Ordinal) && d.Contains("added", StringComparison.OrdinalIgnoreCase));
        var pmcCfgAlert = FindModified("pmc.json:botRelativeLevelDeltaMax");
        Assert.Contains(pmcCfgAlert.Details, d => d.Contains("5 -> 10", StringComparison.Ordinal));

        // 5. Quests
        var questAlert = FindModified(TestSptDataBuilder.QuestDebutId.Value);
        Assert.Contains(questAlert.Details, d => d.Contains("quests:", StringComparison.Ordinal) && d.Contains("Shoreline -> Any", StringComparison.Ordinal));
        Assert.Contains(questAlert.Details, d => d.Contains("AvailableForStart", StringComparison.Ordinal) && d.Contains("2 -> 5", StringComparison.Ordinal));

        // 6. Traders (trader base + offer)
        var traderAlert = FindModified(TestSptDataBuilder.TraderPraporId.Value);
        Assert.Contains(traderAlert.Details, d => d.Contains("traders:", StringComparison.Ordinal) && d.Contains("RUB -> USD", StringComparison.Ordinal));
        var offerItemAlert = FindModified(firstOfferBefore.RootTpl.Value);
        Assert.Contains(offerItemAlert.Details, d => d.Contains("traders (Prapor):", StringComparison.Ordinal) && d.Contains($"LL{firstOfferBefore.LoyaltyLevel} -> LL{firstOfferBefore.LoyaltyLevel + 2}", StringComparison.Ordinal));

        // 7. Hideout (area + recipe)
        var areaAlert = FindModified(TestSptDataBuilder.HideoutAreaWorkbenchId.Value);
        Assert.Contains(areaAlert.Details, d => d.Contains("hideout:", StringComparison.Ordinal) && d.Contains("NeedsFuel: true -> false", StringComparison.Ordinal));
        var recipeAlert = FindModified(TestSptDataBuilder.HideoutRecipeRifleId.Value);
        Assert.Contains(recipeAlert.Details, d => d.Contains("hideout", StringComparison.Ordinal) && d.Contains($"{rifleRecBefore.ProductionTime:0} -> {rifleRecBefore.ProductionTime + 600:0}", StringComparison.Ordinal));

        // 8. Globals (preset + mastering + watchedConfigs)
        var presetAlert = FindModified(TestSptDataBuilder.GlobalWeaponPresetId.Value);
        Assert.Contains(presetAlert.Details, d => d.Contains("globals (ItemPresets):", StringComparison.Ordinal) && d.Contains("ChangeWeaponName: false -> true", StringComparison.Ordinal));
        var weaponAlert = FindModified(TestSptDataBuilder.WeaponItemId.Value);
        Assert.Contains(weaponAlert.Details, d => d.Contains("globals (Mastering", StringComparison.Ordinal) && d.Contains("1500 -> 1800", StringComparison.Ordinal));
        var globalsCfgAlert = FindModified("globals.json:RagFair.minUserLevel");
        Assert.Contains(globalsCfgAlert.Details, d => d.Contains("15 -> 20", StringComparison.Ordinal));

        // 9. Bots (pool weight + watchedConfigs)
        var rigAlert = FindModified(TestSptDataBuilder.RigItemId.Value);
        Assert.Contains(rigAlert.Details, d => d.Contains("bots (assault):", StringComparison.Ordinal) && d.Contains($"{rigWeightBefore:0} -> 950", StringComparison.Ordinal));
        var botCoreCfgAlert = FindModified("bots/core.json:SAVAGE_KILL_DIST");
        Assert.Contains(botCoreCfgAlert.Details, d => d.Contains("40 -> 55", StringComparison.Ordinal));
    }

    [Fact]
    public void ImpactAnalyzer_Indexes_Customization_Prevents_FalseRemoved_When_Dropped_From_Configs_And_Emits_Removed_Reparented_And_Modified()
    {
        using var builder = new TestSptDataBuilder();
        var baseSnap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());

        var lowerBodyNodeId = FakeId(0x8201);
        var reparentedPantsId = FakeId(0x8202);
        var removedProtoCustId = FakeId(0x8203);
        var removedOnlyProtoId = FakeId(0x8204);

        using var emptyPropsDoc = JsonDocument.Parse("{}");
        using var pantsPropsDoc = JsonDocument.Parse("""{ "BodyPart": "Feet", "AvailableAsDefault": false }""");
        using var custRefModifiedPropsDoc = JsonDocument.Parse("""{ "BodyPart": "Feet", "Side": ["Bear"] }""");

        var locales = new Dictionary<string, string>(baseSnap.Locales, StringComparer.Ordinal)
        {
            [$"{reparentedPantsId} Name"] = "Tactical Cargo Pants",
            [$"{removedProtoCustId} Name"] = "Removed Prototype Jacket",
        };

        var customizationBefore = new SortedDictionary<MongoId, CustomizationTemplate>(baseSnap.Customization.ToDictionary())
        {
            [lowerBodyNodeId] = new CustomizationTemplate(
                lowerBodyNodeId,
                "LowerBody",
                null,
                "Node",
                null,
                emptyPropsDoc.RootElement.Clone()),
            [reparentedPantsId] = new CustomizationTemplate(
                reparentedPantsId,
                "cust_cargo_pants",
                TestSptDataBuilder.CustomizationRootNodeId,
                "Item",
                null,
                pantsPropsDoc.RootElement.Clone()),
            [removedProtoCustId] = new CustomizationTemplate(
                removedProtoCustId,
                "cust_removed_proto",
                TestSptDataBuilder.CustomizationRootNodeId,
                "Item",
                removedOnlyProtoId,
                emptyPropsDoc.RootElement.Clone()),
        };

        // After:
        // 1. ConfigReferencedCustId is dropped from configs/pmc.json (4.1.6 -> 5.0 pattern), stays in Customization, AND mutates Name + _props!
        // 2. StandaloneCustShirtId is deleted from Customization, EVEN THOUGH a stale orphan reference lingers in configs/pmc.json!
        // 3. reparentedPantsId moves ParentId from UpperBody (CustomizationRootNodeId) -> LowerBody (lowerBodyNodeId)!
        // 4. removedProtoCustId is deleted from Customization (so removedOnlyProtoId disappears from customization _proto, even with orphan config ref)!
        var customizationAfter = new SortedDictionary<MongoId, CustomizationTemplate>(customizationBefore)
        {
            [TestSptDataBuilder.ConfigReferencedCustId] = customizationBefore[TestSptDataBuilder.ConfigReferencedCustId] with
            {
                Name = "cust_ref_v2",
                Props = custRefModifiedPropsDoc.RootElement.Clone(),
            },
            [reparentedPantsId] = customizationBefore[reparentedPantsId] with
            {
                ParentId = lowerBodyNodeId,
            },
        };
        customizationAfter.Remove(TestSptDataBuilder.StandaloneCustShirtId);
        customizationAfter.Remove(removedProtoCustId);

        using var beforePmcConfigDoc = JsonDocument.Parse(
            $$"""
            {
              "customOutfits": {
                "{{TestSptDataBuilder.ConfigReferencedCustId}}": true,
                "{{TestSptDataBuilder.StandaloneCustShirtId}}": true,
                "{{TestSptDataBuilder.CustProtoId}}": true,
                "{{removedOnlyProtoId}}": true
              }
            }
            """);
        var configsBefore = new Dictionary<string, JsonElement>(baseSnap.Configs, StringComparer.Ordinal)
        {
            ["pmc.json"] = beforePmcConfigDoc.RootElement.Clone(),
        };

        using var afterPmcConfigDoc = JsonDocument.Parse(
            $$"""
            {
              "customOutfits": {
                "{{TestSptDataBuilder.StandaloneCustShirtId}}": true,
                "{{TestSptDataBuilder.CustProtoId}}": true,
                "{{removedOnlyProtoId}}": true
              }
            }
            """);
        var configsAfter = new Dictionary<string, JsonElement>(baseSnap.Configs, StringComparer.Ordinal)
        {
            ["pmc.json"] = afterPmcConfigDoc.RootElement.Clone(),
        };

        var snapBefore = baseSnap with { Locales = locales, Customization = customizationBefore, Configs = configsBefore };
        var snapAfter = baseSnap with { Locales = locales, Customization = customizationAfter, Configs = configsAfter };

        var profile = new WatchProfile(
            SchemaVersion: 2,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds:
            [
                TestSptDataBuilder.CustomizationRootNodeId.Value,
                TestSptDataBuilder.ConfigReferencedCustId.Value,
                TestSptDataBuilder.StandaloneCustShirtId.Value,
                TestSptDataBuilder.CustProtoId.Value,
                reparentedPantsId.Value,
                removedOnlyProtoId.Value,
            ],
            WatchedProps: [],
            WatchedConfigs: []);

        var report = SptDiffEngine.Diff(snapBefore, snapAfter, new DiffOptions { WatchProfile = profile });
        Assert.NotNull(report.Impact);
        var impact = report.Impact!;

        // 0 BrokenId alerts
        Assert.DoesNotContain(impact.Alerts, static a => a.Kind == ImpactAlertKind.BrokenId);

        // ConfigReferencedCustId was dropped from configs/pmc.json while remaining in Customization -> NO false Removed!
        Assert.DoesNotContain(
            impact.Alerts,
            a => a.Kind == ImpactAlertKind.Removed && a.Target == TestSptDataBuilder.ConfigReferencedCustId.Value);
        var verifiedCustRef = Assert.Single(impact.VerifiedIds, v => v.Id == TestSptDataBuilder.ConfigReferencedCustId);
        Assert.Equal("Customization", verifiedCustRef.EntityKind);
        Assert.Equal("Config Referenced Jacket", verifiedCustRef.DisplayName);

        // CustomizationNode verified
        var verifiedNode = Assert.Single(impact.VerifiedIds, v => v.Id == TestSptDataBuilder.CustomizationRootNodeId);
        Assert.Equal("CustomizationNode", verifiedNode.EntityKind);
        Assert.Equal("UpperBody", verifiedNode.DisplayName);

        // ConfigReferencedCustId Modified alert includes customization Name and _props deltas
        var modCustAlert = Assert.Single(
            impact.Alerts,
            a => a.Kind == ImpactAlertKind.Modified && a.Target == TestSptDataBuilder.ConfigReferencedCustId.Value);
        Assert.Equal("Customization", modCustAlert.EntityKind);
        Assert.Contains(modCustAlert.Details, static d => d.Contains("customization: Name: cust_ref -> cust_ref_v2", StringComparison.Ordinal));
        Assert.Contains(modCustAlert.Details, static d => d.Contains("customization: _props.BodyPart:", StringComparison.Ordinal) && d.Contains("\"Body\" -> \"Feet\"", StringComparison.Ordinal));

        // reparentedPantsId emits Reparented alert with resolved CustomizationNode parent names
        var reparentAlert = Assert.Single(
            impact.Alerts,
            a => a.Kind == ImpactAlertKind.Reparented && a.Target == reparentedPantsId.Value);
        Assert.Equal("Customization", reparentAlert.EntityKind);
        Assert.Contains(
            reparentAlert.Details,
            d => d.Contains($"UpperBody ({TestSptDataBuilder.CustomizationRootNodeId})", StringComparison.Ordinal)
                && d.Contains($"LowerBody ({lowerBodyNodeId})", StringComparison.Ordinal));

        // StandaloneCustShirtId and customization _proto (CustProtoId & removedOnlyProtoId) emit Removed despite orphan config refs!
        var removedShirt = Assert.Single(
            impact.Alerts,
            a => a.Kind == ImpactAlertKind.Removed && a.Target == TestSptDataBuilder.StandaloneCustShirtId.Value);
        Assert.Equal("Customization", removedShirt.EntityKind);
        Assert.Equal("BEAR Summer Field", removedShirt.DisplayName);

        Assert.Contains(
            impact.Alerts,
            a => a.Kind == ImpactAlertKind.Removed && a.Target == TestSptDataBuilder.CustProtoId.Value && a.EntityKind == "ItemPrototype");
        Assert.Contains(
            impact.Alerts,
            a => a.Kind == ImpactAlertKind.Removed && a.Target == removedOnlyProtoId.Value && a.EntityKind == "ItemPrototype");

        // Also verify legacy before-snapshot (empty Customization, ID only in configs/pmc.json) -> new after-snapshot (dropped from configs, present in Customization) has 0 false Removed!
        using var cleanAfterPmcDoc = JsonDocument.Parse("""{ "customOutfits": {} }""");
        var legacyBefore = baseSnap with { Customization = new SortedDictionary<MongoId, CustomizationTemplate>() };
        var cleanAfter = baseSnap with
        {
            Configs = new Dictionary<string, JsonElement>(baseSnap.Configs, StringComparer.Ordinal)
            {
                ["pmc.json"] = cleanAfterPmcDoc.RootElement.Clone(),
            },
        };
        var legacyReport = SptDiffEngine.Diff(legacyBefore, cleanAfter, new DiffOptions
        {
            WatchProfile = new WatchProfile(
                SchemaVersion: 2,
                ScanDirs: [],
                ExcludeDirs: null,
                WatchedParents: [],
                WatchedIds: [TestSptDataBuilder.ConfigReferencedCustId.Value],
                WatchedProps: [],
                WatchedConfigs: []),
        });
        Assert.DoesNotContain(legacyReport.Impact!.Alerts, static a => a.Kind is ImpactAlertKind.Removed or ImpactAlertKind.BrokenId);
        var legacyVerified = Assert.Single(legacyReport.Impact.VerifiedIds);
        Assert.Equal("Customization", legacyVerified.EntityKind);

        var markdown = MarkdownDiffRenderer.Render(report, fullMarkdown: true);
        Assert.Contains("| `100000000000000000000053` | Customization Node | UpperBody |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ImpactAnalyzer_Indexes_All_Five_ItemSubSlot_Arrays_QuestConditions_And_StoryChapters_And_Detects_Removals()
    {
        using var builder = new TestSptDataBuilder();
        var baseSnap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());

        var slotGripId = FakeId(0x8301);
        var gridMainId = FakeId(0x8302);
        var chamberMainId = FakeId(0x8303);
        var stackSlotId = FakeId(0x8304);
        var cartridgeSlotId = FakeId(0x8305);
        var removedChamberId = FakeId(0x8306);

        var failCondId = FakeId(0x8311);
        var removedCounterCondId = FakeId(0x8312);
        var standaloneChapterId = FakeId(0x8320);
        var removedChapterId = FakeId(0x8321);
        var storyQuestAId = FakeId(0x8322);
        var storyQuestBId = FakeId(0x8323);

        using var weaponPropsBefore = JsonDocument.Parse(
            $$"""
            {
              "Width": 4,
              "Height": 2,
              "Slots": [
                { "_id": "{{slotGripId}}", "_name": "mod_pistol_grip", "_parent": "{{TestSptDataBuilder.WeaponItemId}}" }
              ],
              "Grids": [
                { "_id": "{{gridMainId}}", "_name": "main", "_parent": "{{TestSptDataBuilder.WeaponItemId}}" }
              ],
              "Chambers": [
                { "_id": "{{chamberMainId}}", "_name": "patron_in_weapon", "_parent": "{{TestSptDataBuilder.WeaponItemId}}" },
                { "_id": "{{removedChamberId}}", "_name": "patron_in_weapon_aux", "_parent": "{{TestSptDataBuilder.WeaponItemId}}" }
              ],
              "StackSlots": [
                { "_id": "{{stackSlotId}}", "_name": "cartridges", "_parent": "{{TestSptDataBuilder.WeaponItemId}}" }
              ],
              "Cartridges": [
                { "_id": "{{cartridgeSlotId}}", "_name": "cartridges_mag", "_parent": "{{TestSptDataBuilder.WeaponItemId}}" }
              ]
            }
            """);

        using var weaponPropsAfter = JsonDocument.Parse(
            $$"""
            {
              "Width": 4,
              "Height": 2,
              "Slots": [
                { "_id": "{{slotGripId}}", "_name": "mod_pistol_grip", "_parent": "{{TestSptDataBuilder.WeaponItemId}}" }
              ],
              "Grids": [
                { "_id": "{{gridMainId}}", "_name": "main", "_parent": "{{TestSptDataBuilder.WeaponItemId}}" }
              ],
              "Chambers": [
                { "_id": "{{chamberMainId}}", "_name": "patron_in_weapon", "_parent": "{{TestSptDataBuilder.WeaponItemId}}" }
              ],
              "StackSlots": [
                { "_id": "{{stackSlotId}}", "_name": "cartridges", "_parent": "{{TestSptDataBuilder.WeaponItemId}}" }
              ],
              "Cartridges": [
                { "_id": "{{cartridgeSlotId}}", "_name": "cartridges_mag", "_parent": "{{TestSptDataBuilder.WeaponItemId}}" }
              ]
            }
            """);

        var itemsBefore = new Dictionary<MongoId, ItemTemplate>(baseSnap.Items)
        {
            [TestSptDataBuilder.WeaponItemId] = baseSnap.Items[TestSptDataBuilder.WeaponItemId] with
            {
                Props = weaponPropsBefore.RootElement.Clone(),
            },
        };
        var itemsAfter = new Dictionary<MongoId, ItemTemplate>(baseSnap.Items)
        {
            [TestSptDataBuilder.WeaponItemId] = baseSnap.Items[TestSptDataBuilder.WeaponItemId] with
            {
                Props = weaponPropsAfter.RootElement.Clone(),
            },
        };

        using var emptyExtraDoc = JsonDocument.Parse("{}");
        var emptyExtra = emptyExtraDoc.RootElement.Clone();
        var debutBefore = baseSnap.Quests[TestSptDataBuilder.QuestDebutId];
        var failCond = new QuestCondition(failCondId.Value, "Standing", [], 0.1, "<", null, [], [], emptyExtra);
        var extraCounterCond = new QuestCondition(removedCounterCondId.Value, "VisitPlace", ["zone_a"], 1, ">=", null, [], [], emptyExtra);
        var finishWithExtraCounter = debutBefore.Conditions.AvailableForFinish
            .Select(c => c.ConditionType == "CounterCreator"
                ? c with { CounterConditions = [.. c.CounterConditions, extraCounterCond] }
                : c)
            .ToArray();

        var emptyConditions = new QuestConditions([], [], [], []);
        var emptyRewards = new QuestRewards([], [], []);
        var storyQuestA = new QuestEntry(
            storyQuestAId,
            "Story A",
            string.Empty,
            TestSptDataBuilder.TraderPraporId,
            "any",
            "Completion",
            "Pmc",
            false,
            false,
            false,
            true,
            false,
            false,
            standaloneChapterId,
            ["regular"],
            emptyConditions,
            emptyRewards);
        var storyQuestB = storyQuestA with
        {
            Id = storyQuestBId,
            RawQuestName = "Story B",
            StoryChapterId = removedChapterId,
        };

        var locales = new Dictionary<string, string>(baseSnap.Locales, StringComparer.Ordinal)
        {
            [$"{standaloneChapterId} name"] = "Falling Skies",
            [$"{removedChapterId} name"] = "Deleted Chapter",
        };

        var questsBefore = new Dictionary<MongoId, QuestEntry>(baseSnap.Quests)
        {
            [TestSptDataBuilder.QuestDebutId] = debutBefore with
            {
                Conditions = debutBefore.Conditions with
                {
                    AvailableForFinish = finishWithExtraCounter,
                    Fail = [failCond],
                },
            },
            [storyQuestAId] = storyQuestA,
            [storyQuestBId] = storyQuestB,
        };

        var questsAfter = new Dictionary<MongoId, QuestEntry>(baseSnap.Quests)
        {
            [TestSptDataBuilder.QuestDebutId] = debutBefore with
            {
                Conditions = debutBefore.Conditions with
                {
                    Fail = [failCond],
                },
            },
            [storyQuestAId] = storyQuestA,
            [storyQuestBId] = storyQuestB with { StoryChapterId = null },
        };

        var startCondId = TestSptDataBuilder.Id(0xe1);

        // Put shared/orphan refs in BOTH before.Configs AND after.Configs to verify typed sub-entities always beat Config in BuildEntityCatalog!
        using var sharedConfigDoc = JsonDocument.Parse(
            $$"""
            {
              "blacklist": [
                "{{TestSptDataBuilder.ConfigBannedItemId}}",
                "{{slotGripId}}",
                "{{startCondId}}",
                "{{standaloneChapterId}}",
                "{{removedChamberId}}",
                "{{removedCounterCondId}}",
                "{{removedChapterId}}"
              ]
            }
            """);
        var sharedConfigs = new Dictionary<string, JsonElement>(baseSnap.Configs, StringComparer.Ordinal)
        {
            ["item.json"] = sharedConfigDoc.RootElement.Clone(),
        };

        var snapBefore = baseSnap with { Locales = locales, Items = itemsBefore, Quests = questsBefore, Configs = sharedConfigs };
        var snapAfter = baseSnap with { Locales = locales, Items = itemsAfter, Quests = questsAfter, Configs = sharedConfigs };
        var visibilityCondId = TestSptDataBuilder.Id(0xe3);
        var counterKillsCondId = TestSptDataBuilder.Id(0xe6);
        var autoStartCondId = TestSptDataBuilder.Id(0xef03);

        var profile = new WatchProfile(
            SchemaVersion: 2,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds:
            [
                slotGripId.Value,
                gridMainId.Value,
                chamberMainId.Value,
                stackSlotId.Value,
                cartridgeSlotId.Value,
                removedChamberId.Value,
                startCondId.Value,
                visibilityCondId.Value,
                counterKillsCondId.Value,
                failCondId.Value,
                autoStartCondId.Value,
                removedCounterCondId.Value,
                standaloneChapterId.Value,
                removedChapterId.Value,
                TestSptDataBuilder.StoryChapterTourId.Value,
            ],
            WatchedProps: [],
            WatchedConfigs: []);

        var report = SptDiffEngine.Diff(snapBefore, snapAfter, new DiffOptions { WatchProfile = profile });
        Assert.NotNull(report.Impact);
        var impact = report.Impact!;

        Assert.DoesNotContain(impact.Alerts, static a => a.Kind == ImpactAlertKind.BrokenId);

        // All 5 item sub-slot arrays verify as ItemSlot with "<ItemName> (<slotName>)"
        foreach (var (slotId, expectedLabel) in new (MongoId Id, string Label)[]
        {
            (slotGripId, "Custom Rifle (mod_pistol_grip)"),
            (gridMainId, "Custom Rifle (main)"),
            (chamberMainId, "Custom Rifle (patron_in_weapon)"),
            (stackSlotId, "Custom Rifle (cartridges)"),
            (cartridgeSlotId, "Custom Rifle (cartridges_mag)"),
        })
        {
            var v = Assert.Single(impact.VerifiedIds, x => x.Id == slotId);
            Assert.Equal("ItemSlot", v.EntityKind);
            Assert.Equal(expectedLabel, v.DisplayName);
        }

        // All 4 quest condition stages + nested visibility & counter conditions verify as QuestCondition
        foreach (var condId in new[] { startCondId, visibilityCondId, counterKillsCondId, failCondId, autoStartCondId })
        {
            var v = Assert.Single(impact.VerifiedIds, x => x.Id == condId);
            Assert.Equal("QuestCondition", v.EntityKind);
        }

        // Non-quest StoryChapterId verifies as StoryChapter, while top-level Quest StoryChapterTourId keeps EntityKind == "Quest"
        var verifiedChapter = Assert.Single(impact.VerifiedIds, x => x.Id == standaloneChapterId);
        Assert.Equal("StoryChapter", verifiedChapter.EntityKind);
        Assert.Equal("Falling Skies", verifiedChapter.DisplayName);

        var verifiedTopQuestChapter = Assert.Single(impact.VerifiedIds, x => x.Id == TestSptDataBuilder.StoryChapterTourId);
        Assert.Equal("Quest", verifiedTopQuestChapter.EntityKind);

        // Removed slot, nested counter condition, and story chapter all emit Removed despite lingering orphan config refs
        Assert.Contains(impact.Alerts, a => a.Kind == ImpactAlertKind.Removed && a.Target == removedChamberId.Value && a.EntityKind == "ItemSlot");
        Assert.Contains(impact.Alerts, a => a.Kind == ImpactAlertKind.Removed && a.Target == removedCounterCondId.Value && a.EntityKind == "QuestCondition");
        Assert.Contains(impact.Alerts, a => a.Kind == ImpactAlertKind.Removed && a.Target == removedChapterId.Value && a.EntityKind == "StoryChapter");

        var markdown = MarkdownDiffRenderer.Render(report, fullMarkdown: true);
        Assert.Contains("| Item Slot | Custom Rifle (mod_pistol_grip) |", markdown, StringComparison.Ordinal);
        Assert.Contains("| Quest Condition |", markdown, StringComparison.Ordinal);
        Assert.Contains("| Story Chapter | Falling Skies |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ModDirectoryScanner_Skips_Dts_Stubs_Universally_Preserves_Types_Source_Collects_Json_ModDeclaredIds_Falls_Back_On_Malformed_Json_And_Detects_Symbolic_Enums()
    {
        var modRoot = Path.Combine(Path.GetTempPath(), $"spt_wave2_scan_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modRoot);
        try
        {
            var dtsRootStubId = FakeId(0x8401);
            var dtsSrcTypesStubId = FakeId(0x8402);
            var typesRealTsId = FakeId(0x8403);
            var typesRealJsonRefId = FakeId(0x8404);
            var srcTypesRealTsId = FakeId(0x8405);

            var presetSelfId = FakeId(0x8410);
            var rootInstId = FakeId(0x8411);
            var childInstId = FakeId(0x8412);
            var brokenTplId = FakeId(0x8413);
            var customCloneKeyId = FakeId(0x8414);
            var customCloneNewId = FakeId(0x8415);
            var customIdPropId = FakeId(0x8416);
            var customQuestKeyId = FakeId(0x8417);
            var customCondId = FakeId(0x8418);
            var brokenQuestTargetId = FakeId(0x8419);

            var malformedSelfId = FakeId(0x8420);
            var malformedTplId = FakeId(0x8421);
            var malformedCommentId = FakeId(0x8422);

            // 1. TypeScript .d.ts declaration stubs in types/ and src/types/ (mixed casing) -> skipped universally!
            Directory.CreateDirectory(Path.Combine(modRoot, "types"));
            Directory.CreateDirectory(Path.Combine(modRoot, "src", "types"));
            File.WriteAllText(
                Path.Combine(modRoot, "types", "ItemTpl.d.ts"),
                $"export declare const STUB = '{dtsRootStubId}';\nexport const X = ItemTpl.MONEY_ROUBLES;\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(modRoot, "src", "types", "Custom.D.TS"),
                $"export type CustomId = '{dtsSrcTypesStubId}';\n",
                new UTF8Encoding(false));

            // 2. Non-stub user .ts and .json inside types/ and src/types/ -> MUST still be scanned!
            File.WriteAllText(
                Path.Combine(modRoot, "types", "constants.ts"),
                $"export const REAL_TYPES_TS = '{typesRealTsId}';\nexport const CFG = ConfigTypes.RAGFAIR;\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(modRoot, "types", "lookup.json"),
                $$"""{ "targetTpl": "{{typesRealJsonRefId}}" }""",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(modRoot, "src", "types", "helpers.ts"),
                $"export const REAL_SRC_TYPES_TS = '{srcTypesRealTsId}';\n",
                new UTF8Encoding(false));

            // 3. Valid JSONC with identity fields (_id, id, Id, ID, newId, NewId, customId, CustomId) + custom template keys
            var dbJsoncPath = Path.Combine(modRoot, "db", "custom_bundle.jsonc");
            Directory.CreateDirectory(Path.GetDirectoryName(dbJsoncPath)!);
            File.WriteAllText(
                dbJsoncPath,
                $$"""
                {
                  // Preset with instance _id + broken _tpl
                  "presets": [
                    {
                      "_id": "{{presetSelfId}}",
                      "_type": "Preset",
                      "_parent": "{{rootInstId}}",
                      "_items": [
                        { "_id": "{{rootInstId}}", "_tpl": "{{TestSptDataBuilder.WeaponItemId}}" },
                        { "_id": "{{childInstId}}", "_tpl": "{{brokenTplId}}", "parentId": "{{rootInstId}}" }
                      ],
                    }
                  ],
                  "clones": {
                    "{{customCloneKeyId}}": {
                      "itemTplToClone": "{{TestSptDataBuilder.Dorm206KeyId}}",
                      "NewId": "{{customCloneNewId}}",
                      "CustomId": "{{customIdPropId}}"
                    }
                  },
                  "quests": {
                    "{{customQuestKeyId}}": {
                      "QuestName": "Custom Quest",
                      "conditions": {
                        "AvailableForFinish": [
                          { "id": "{{customCondId}}", "target": ["{{brokenQuestTargetId}}"] }
                        ]
                      }
                    }
                  }
                }
                """,
                new UTF8Encoding(false));

            // 4. Malformed JSON fragment -> must NOT throw, must NOT trust _id as ModDeclaredIds, must strip comments and record raw hex refs!
            var malformedJsonPath = Path.Combine(modRoot, "db", "malformed_fragment.jsonc");
            File.WriteAllText(
                malformedJsonPath,
                "{\n" +
                $"  // commented id {malformedCommentId}\n" +
                $"  \"_id\": \"{malformedSelfId}\",\n" +
                $"  \"_tpl\": \"{malformedTplId}\",\n" +
                "  BROKEN_UNQUOTED_TOKEN: [\n",
                new UTF8Encoding(false));

            // 5. C# and JS symbolic UPPER_SNAKE_CASE enums vs PascalCase/camelCase/comment non-matches (+ <24-char short JS file!)
            File.WriteAllText(
                Path.Combine(modRoot, "src", "Symbols.cs"),
                """
                namespace MyMod;
                // Commented out ItemTpl.COMMENTED_ONLY and ConfigTypes.WEATHER must not count
                public sealed class ModService
                {
                    public void Run()
                    {
                        var a = ItemTpl.MONEY_ROUBLES;
                        var b = SPTarkov.Server.Core.Models.Enums.ItemTpl.KEY_DORM_206;
                        var c = BaseClasses.BARTER_ITEM;
                        var d = Traders.FENCE;
                        var e = QuestTpl.DEBUT;
                        var f = HideoutAreas.WORKBENCH;
                        var g = ConfigTypes.IN_RAID;
                        var h = ConfigTypes.SEASONAL_EVENT;
                        // Non-matches: PascalCase/mixed-case methods/properties or custom prefix
                        Traders.TryAdd("x", "y");
                        var ok = config.Traders.EnableTraders;
                        var ids = Traders.IDs;
                        var custom = MyTraders.FENCE;
                    }
                }
                """,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(modRoot, "src", "tiny.js"),
                "Traders.PRAPOR;\n",
                new UTF8Encoding(false));

            // Scan with default excludeDirs AND with custom excludeDirsOverride: [] -> .d.ts must be skipped in BOTH!
            foreach (var overrideDirs in new IReadOnlyList<string>?[] { null, [] })
            {
                var scan = ModDirectoryScanner.ScanDirectories([modRoot], excludeDirsOverride: overrideDirs);

                // 7 real files: types/constants.ts, types/lookup.json, src/types/helpers.ts, db/custom_bundle.jsonc, db/malformed_fragment.jsonc, src/Symbols.cs, src/tiny.js
                Assert.Equal(7, scan.ScannedFileCount);

                // .d.ts IDs completely absent; types/*.ts, types/*.json, and src/types/*.ts retained
                Assert.DoesNotContain(dtsRootStubId, scan.ReferencesById.Keys);
                Assert.DoesNotContain(dtsSrcTypesStubId, scan.ReferencesById.Keys);
                Assert.Contains(typesRealTsId, scan.ReferencesById.Keys);
                Assert.Contains(typesRealJsonRefId, scan.ReferencesById.Keys);
                Assert.Contains(srcTypesRealTsId, scan.ReferencesById.Keys);

                // Valid JSONC: all 24-hex IDs still recorded in ReferencesById, while ONLY identity/template-key IDs enter ModDeclaredIds
                Assert.Contains(presetSelfId, scan.ReferencesById.Keys);
                Assert.Contains(brokenTplId, scan.ReferencesById.Keys);
                Assert.Contains(brokenQuestTargetId, scan.ReferencesById.Keys);

                Assert.Contains(presetSelfId, scan.ModDeclaredIds);
                Assert.Contains(rootInstId, scan.ModDeclaredIds);
                Assert.Contains(childInstId, scan.ModDeclaredIds);
                Assert.Contains(customCloneKeyId, scan.ModDeclaredIds);
                Assert.Contains(customCloneNewId, scan.ModDeclaredIds);
                Assert.Contains(customIdPropId, scan.ModDeclaredIds);
                Assert.Contains(customQuestKeyId, scan.ModDeclaredIds);
                Assert.Contains(customCondId, scan.ModDeclaredIds);

                Assert.DoesNotContain(brokenTplId, scan.ModDeclaredIds);
                Assert.DoesNotContain(brokenQuestTargetId, scan.ModDeclaredIds);
                Assert.DoesNotContain(typesRealJsonRefId, scan.ModDeclaredIds);
                Assert.DoesNotContain(TestSptDataBuilder.WeaponItemId, scan.ModDeclaredIds);
                Assert.DoesNotContain(TestSptDataBuilder.Dorm206KeyId, scan.ModDeclaredIds);

                // Malformed JSON fallback: comment stripped, raw hex provenance preserved, NOT added to ModDeclaredIds
                Assert.DoesNotContain(malformedCommentId, scan.ReferencesById.Keys);
                Assert.Equal(3, Assert.Single(scan.ReferencesById[malformedSelfId]).Line);
                Assert.Equal(4, Assert.Single(scan.ReferencesById[malformedTplId]).Line);
                Assert.DoesNotContain(malformedSelfId, scan.ModDeclaredIds);

                // Symbolic UPPER_SNAKE_CASE counts across .ts, .cs, and <24-char .js (excluding .d.ts, comments, Traders.TryAdd/EnableTraders/IDs, MyTraders.FENCE)
                Assert.Equal(2, scan.SymbolicEnumCounts["ItemTpl"]);
                Assert.Equal(1, scan.SymbolicEnumCounts["BaseClasses"]);
                Assert.Equal(2, scan.SymbolicEnumCounts["Traders"]);
                Assert.Equal(1, scan.SymbolicEnumCounts["QuestTpl"]);
                Assert.Equal(1, scan.SymbolicEnumCounts["HideoutAreas"]);
                Assert.Equal(3, scan.SymbolicEnumCounts["ConfigTypes"]);
                Assert.Equal(["inraid.json", "ragfair.json", "seasonalevents.json"], scan.SymbolicConfigFiles);
            }
        }
        finally
        {
            Directory.Delete(modRoot, recursive: true);
        }
    }

    [Fact]
    public void ImpactAnalyzer_Suppresses_NonVanilla_Json_ModDeclaredIds_While_Preserving_Vanilla_Overrides_BrokenRefs_CsTsLiterals_And_JsonSchema()
    {
        using var builder = new TestSptDataBuilder();
        var snapBefore = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());

        // Mutate snapAfter:
        // - Dorm206KeyId (overridden via JSON "_id" in mod) -> reparented + MaxUses changed (must emit Reparented + Modified!)
        // - SafeContainerId (overridden via JSON "_id" in mod) -> deleted from Items (must emit Removed!)
        // - StandaloneCustShirtId (overridden via JSON "_id" in mod) -> Name mutated in Customization (must emit Modified!)
        var itemsAfter = new Dictionary<MongoId, ItemTemplate>(snapBefore.Items)
        {
            [TestSptDataBuilder.Dorm206KeyId] = snapBefore.Items[TestSptDataBuilder.Dorm206KeyId] with
            {
                ParentId = TestSptDataBuilder.RootNodeId,
                MaxUses = 15,
            },
        };
        itemsAfter.Remove(TestSptDataBuilder.SafeContainerId);

        var custAfter = new SortedDictionary<MongoId, CustomizationTemplate>(snapBefore.Customization.ToDictionary())
        {
            [TestSptDataBuilder.StandaloneCustShirtId] = snapBefore.Customization[TestSptDataBuilder.StandaloneCustShirtId] with
            {
                Name = "bear_shirt_v2",
            },
        };

        var snapAfter = snapBefore with
        {
            Items = itemsAfter,
            Customization = custAfter,
        };

        // Mod-declared custom IDs (must be suppressed from BrokenId)
        var presetSelfId = FakeId(0x8501);
        var presetRootInstId = FakeId(0x8502);
        var presetChildInstId = FakeId(0x8503);
        var customTraderId = FakeId(0x8504);
        var assortOfferId = FakeId(0x8505);
        var customClonedItemId = FakeId(0x8506);
        var customQuestId = FakeId(0x8507);
        var customQuestCondId = FakeId(0x8508);

        // Genuinely broken / undeclared IDs (MUST fire BrokenId!)
        var brokenPresetTplId = FakeId(0x8591);
        var danglingPresetParentId = FakeId(0x8592);
        var staleSellCategoryId = FakeId(0x8593);
        var orphanBarterKeyId = FakeId(0x8594);
        var brokenQuestTargetId = FakeId(0x8595);
        var undeclaredCsId = FakeId(0x8596);
        var undeclaredTsId = FakeId(0x8597);
        var explicitWatchedCustomId = FakeId(0x8598);

        var modRoot = Path.Combine(Path.GetTempPath(), $"spt_wave2_impact_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modRoot);
        try
        {
            Directory.CreateDirectory(Path.Combine(modRoot, "db"));
            Directory.CreateDirectory(Path.Combine(modRoot, "src"));

            // 1. Vanilla overrides + custom item clone in items.json
            File.WriteAllText(
                Path.Combine(modRoot, "db", "items.json"),
                $$"""
                {
                  "{{TestSptDataBuilder.Dorm206KeyId}}": {
                    "_id": "{{TestSptDataBuilder.Dorm206KeyId}}",
                    "_props": { "MaximumNumberOfUsage": 25 }
                  },
                  "{{TestSptDataBuilder.SafeContainerId}}": {
                    "_id": "{{TestSptDataBuilder.SafeContainerId}}",
                    "_props": {}
                  },
                  "{{TestSptDataBuilder.StandaloneCustShirtId}}": {
                    "_id": "{{TestSptDataBuilder.StandaloneCustShirtId}}",
                    "_type": "Item",
                    "_props": {}
                  },
                  "{{customClonedItemId}}": {
                    "itemTplToClone": "{{TestSptDataBuilder.WeaponItemId}}",
                    "overrideProperties": {}
                  },
                  "explicitWatchedDecl": {
                    "_id": "{{explicitWatchedCustomId}}"
                  }
                }
                """,
                new UTF8Encoding(false));

            // 2. Presets with self/instance _id, intra-preset parentId, broken _tpl, and dangling parentId
            File.WriteAllText(
                Path.Combine(modRoot, "db", "presets.json"),
                $$"""
                [
                  {
                    "_id": "{{presetSelfId}}",
                    "_type": "Preset",
                    "_parent": "{{presetRootInstId}}",
                    "_items": [
                      { "_id": "{{presetRootInstId}}", "_tpl": "{{TestSptDataBuilder.WeaponItemId}}" },
                      { "_id": "{{presetChildInstId}}", "_tpl": "{{brokenPresetTplId}}", "parentId": "{{presetRootInstId}}" },
                      { "_id": "{{presetChildInstId}}", "_tpl": "{{TestSptDataBuilder.ScopeItemId}}", "parentId": "{{danglingPresetParentId}}" }
                    ]
                  }
                ]
                """,
                new UTF8Encoding(false));

            // 3. Trader base.json (custom trader _id + stale sell_category) + assort.json (intra-mod _tpl to customClonedItemId + orphan barter_scheme key)
            File.WriteAllText(
                Path.Combine(modRoot, "db", "base.json"),
                $$"""
                {
                  "_id": "{{customTraderId}}",
                  "sell_category": ["{{staleSellCategoryId}}"]
                }
                """,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(modRoot, "db", "assort.json"),
                $$"""
                {
                  "items": [
                    { "_id": "{{assortOfferId}}", "_tpl": "{{customClonedItemId}}", "parentId": "hideout", "slotId": "hideout" }
                  ],
                  "barter_scheme": {
                    "{{assortOfferId}}": [[{ "count": 1, "_tpl": "{{TestSptDataBuilder.WeaponItemId}}" }]],
                    "{{orphanBarterKeyId}}": [[{ "count": 1, "_tpl": "{{TestSptDataBuilder.WeaponItemId}}" }]]
                  },
                  "loyal_level_items": {
                    "{{assortOfferId}}": 1
                  }
                }
                """,
                new UTF8Encoding(false));

            // 4. Custom quest + locale keys referencing customQuestId and customQuestCondId + broken quest target
            File.WriteAllText(
                Path.Combine(modRoot, "db", "quests.json"),
                $$"""
                {
                  "{{customQuestId}}": {
                    "QuestName": "Custom Recon",
                    "conditions": {
                      "AvailableForFinish": [
                        { "id": "{{customQuestCondId}}", "target": ["{{brokenQuestTargetId}}"] }
                      ]
                    }
                  }
                }
                """,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(modRoot, "db", "en.json"),
                $$"""
                {
                  "{{customQuestId}} name": "Custom Recon",
                  "{{customQuestCondId}}": "Eliminate target"
                }
                """,
                new UTF8Encoding(false));

            // 5. Undeclared C#/TS hex literals + UPPER_SNAKE_CASE symbolic enums
            File.WriteAllText(
                Path.Combine(modRoot, "src", "Mod.cs"),
                $$"""
                public static class ModCode
                {
                    public const string UndeclaredCs = "{{undeclaredCsId}}";
                    public static void Configure()
                    {
                        _ = ItemTpl.MONEY_ROUBLES;
                        _ = BaseClasses.KEY_MECHANICAL;
                        _ = ConfigTypes.RAGFAIR;
                    }
                }
                """,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(modRoot, "src", "client.ts"),
                $"export const UNDECLARED_TS = '{undeclaredTsId}';\n",
                new UTF8Encoding(false));

            var profile = new WatchProfile(
                SchemaVersion: 2,
                ScanDirs: [modRoot],
                ExcludeDirs: null,
                WatchedParents: [],
                WatchedIds: [explicitWatchedCustomId.Value],
                WatchedProps: [],
                WatchedConfigs: []);

            var report = SptDiffEngine.Diff(snapBefore, snapAfter, new DiffOptions
            {
                WatchProfile = profile,
                ImpactOnly = true,
            });

            Assert.NotNull(report.Impact);
            var impact = report.Impact!;

            // 8 non-vanilla JSON mod-declared IDs suppressed (explicitWatchedCustomId stays strict because user put it in watchedIds)
            Assert.Equal(8, impact.SuppressedModDeclaredIdCount);

            // Vanilla overrides via JSON "_id" STILL retain Removed, Reparented, Modified, and VerifiedIds!
            Assert.Contains(impact.Alerts, a => a.Kind == ImpactAlertKind.Removed && a.Target == TestSptDataBuilder.SafeContainerId.Value);
            Assert.Contains(impact.Alerts, a => a.Kind == ImpactAlertKind.Reparented && a.Target == TestSptDataBuilder.Dorm206KeyId.Value);
            Assert.Contains(impact.Alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == TestSptDataBuilder.Dorm206KeyId.Value);
            Assert.Contains(impact.Alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == TestSptDataBuilder.StandaloneCustShirtId.Value);
            Assert.Contains(impact.VerifiedIds, v => v.Id == TestSptDataBuilder.Dorm206KeyId);
            Assert.Contains(impact.VerifiedIds, v => v.Id == TestSptDataBuilder.StandaloneCustShirtId);

            // Exact BrokenId set: ONLY the 8 genuinely broken/undeclared/explicitly-watched IDs, ZERO suppressed JSON self-IDs!
            var actualBrokenTargets = impact.Alerts
                .Where(static a => a.Kind == ImpactAlertKind.BrokenId)
                .Select(static a => a.Target)
                .OrderBy(static t => t, StringComparer.Ordinal)
                .ToArray();
            var expectedBrokenTargets = new[]
            {
                brokenPresetTplId.Value,
                danglingPresetParentId.Value,
                staleSellCategoryId.Value,
                orphanBarterKeyId.Value,
                brokenQuestTargetId.Value,
                undeclaredCsId.Value,
                undeclaredTsId.Value,
                explicitWatchedCustomId.Value,
            }.OrderBy(static t => t, StringComparer.Ordinal).ToArray();
            Assert.Equal(expectedBrokenTargets, actualBrokenTargets);

            // Invariant: DistinctReferencedIdCount == VerifiedIdCount + RemovedIdCount + BrokenIdCount (no phantom unverified gap)
            Assert.Equal(
                impact.VerifiedIdCount + 1 + expectedBrokenTargets.Length,
                impact.DistinctReferencedIdCount);

            // SymbolicReferenceHint populated with counts, mapped ragfair.json filename, and watch-profile guidance (0 em-dashes)
            Assert.NotNull(impact.SymbolicReferenceHint);
            Assert.DoesNotContain("\u2014", impact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.Contains("ItemTpl: 1", impact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.Contains("BaseClasses: 1", impact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.Contains("ConfigTypes: 1", impact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.Contains("ragfair.json", impact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.Contains("watchedConfigs", impact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.Contains("watchedParents", impact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.Contains("watchedIds", impact.SymbolicReferenceHint!, StringComparison.Ordinal);

            // JSON rendering must leak ZERO extra keys onto impactReport (diff-report.v2.schema.json sets additionalProperties: false)
            var renderedJson = JsonDiffRenderer.Render(report, indented: true);
            using var jsonDoc = JsonDocument.Parse(renderedJson);
            var impactJson = jsonDoc.RootElement.GetProperty("impact");
            var actualImpactProps = impactJson.EnumerateObject()
                .Select(static p => p.Name)
                .OrderBy(static n => n, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(
                ["alerts", "distinctReferencedIdCount", "scannedFileCount", "verifiedIdCount", "verifiedIds"],
                actualImpactProps);
        }
        finally
        {
            Directory.Delete(modRoot, recursive: true);
        }
    }

    [Fact]
    public void ModDirectoryScanner_And_SymbolicSnapshotResolver_Capture_FileLine_Provenance_Gated_CSharp_Configs_PascalCase_HideoutAreas_And_Resolve_Snapshots()
    {
        var modRoot = Path.Combine(Path.GetTempPath(), $"spt_wave1_sym_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(modRoot, "src"));
        try
        {
            var tsPath = Path.Combine(modRoot, "src", "mod.ts");
            File.WriteAllText(
                tsPath,
                """
                // Line 1 comment: ConfigTypes.WEATHER and Traders.FENCE must be ignored
                export function runTs() {
                    const btrCfg = ConfigTypes.BTR;
                    const keeper = Traders.LIGHTHOUSEKEEPER;
                    const driver = Traders.BTR;
                    const ubgl = BaseClasses.UBGL;
                    const rootItem = BaseClasses.ITEM;
                    const tree = HideoutAreas.CHRISTMAS_TREE;
                    const none = HideoutAreas.NOTSET;
                }
                """,
                new UTF8Encoding(false));

            var csImportedPath = Path.Combine(modRoot, "src", "EditMod.cs");
            File.WriteAllText(
                csImportedPath,
                """
                using SPTarkov.Server.Core.Models.Enums;
                using SPTarkov.Server.Core.Models.Enums.Hideout;
                using SPTarkov.Server.Core.Models.Spt.Config;

                namespace MyMod;

                public sealed class ModConfig
                {
                    public object? TraderConfig { get; init; }
                    public bool HasTrader => TraderConfig is not null;
                }

                public sealed class EditMod(RagfairConfig ragfairConfig, SeasonalEventConfig eventConfig, ModConfig modCfg)
                {
                    public void Run()
                    {
                        // Non-matches: mod-defined classes, plain + interpolated string literals, method calls, and camelCase property chains
                        const string logMsg = "Skipping WeatherConfig and BtrDeliveryConfig";
                        var interpMsg = $"Skipping WeatherConfig today for {modCfg.HasTrader}";
                        _ = modCfg.TraderConfig;
                        _ = modCfg.Traders.Fence;
                        _ = modCfg.HideoutAreas.WaterCloset;
                        _ = HideoutAreas.FirstOrDefault;
                        var area = HideoutAreas.WaterCloset;
                        var inactive = HideoutAreas.ChristmasIllumination;
                        var sentinel = HideoutAreas.NotSet;
                        var refTrader = Traders.REF;
                    }
                }
                """,
                new UTF8Encoding(false));

            var csUngatedPath = Path.Combine(modRoot, "src", "NoUsing.cs");
            File.WriteAllText(
                csUngatedPath,
                """
                // using SPTarkov.Server.Core.Models.Spt.Config;
                namespace OtherMod;

                public sealed class NoUsing(RagfairConfig localModel, SVMConfig svm)
                {
                    public SPTarkov.Server.Core.Models.Spt.Config.BtrDeliveryConfig? ExplicitBtr { get; init; }
                }
                """,
                new UTF8Encoding(false));

            var scan = ModDirectoryScanner.ScanDirectories([modRoot]);
            Assert.Equal(3, scan.ScannedFileCount);

            // Config files: ConfigTypes.BTR -> btrdelivery.json, RagfairConfig -> ragfair.json, SeasonalEventConfig -> seasonalevents.json,
            // plus fully-qualified SPTarkov.Server.Core.Models.Spt.Config.BtrDeliveryConfig in NoUsing.cs;
            // excludes ModConfig, SVMConfig, modCfg.TraderConfig, commented WeatherConfig, string-literal WeatherConfig, and ungated RagfairConfig!
            Assert.Equal(["btrdelivery.json", "ragfair.json", "seasonalevents.json"], scan.SymbolicConfigFiles);

            var canonicalTs = scan.SymbolicReferences.First(r => r.Member == "BTR" && r.Family == "ConfigTypes").Provenance.Source;
            var canonicalCs = scan.SymbolicReferences.First(r => r.Member == "RagfairConfig").Provenance.Source;
            var canonicalNoUsing = scan.SymbolicReferences.First(r => r.Member == "BtrDeliveryConfig").Provenance.Source;

            Assert.Equal(
                [new SourceProvenance(canonicalNoUsing, 6), new SourceProvenance(canonicalTs, 3)],
                scan.SymbolicConfigProvenance["btrdelivery.json"]);
            Assert.Equal([new SourceProvenance(canonicalCs, 13)], scan.SymbolicConfigProvenance["ragfair.json"]);
            Assert.Equal([new SourceProvenance(canonicalCs, 13)], scan.SymbolicConfigProvenance["seasonalevents.json"]);

            // PascalCase HideoutAreas.WaterCloset/ChristmasIllumination/NotSet captured with exact lines;
            // modCfg.HideoutAreas.WaterCloset, HideoutAreas.FirstOrDefault, and modCfg.Traders.Fence excluded!
            Assert.Contains(scan.SymbolicReferences, r => r.Family == "HideoutAreas" && r.Member == "WaterCloset" && r.Provenance.Line == 24);
            Assert.Contains(scan.SymbolicReferences, r => r.Family == "HideoutAreas" && r.Member == "ChristmasIllumination" && r.Provenance.Line == 25);
            Assert.Contains(scan.SymbolicReferences, r => r.Family == "HideoutAreas" && r.Member == "NotSet" && r.Provenance.Line == 26);
            Assert.DoesNotContain(scan.SymbolicReferences, r => r.Member == "FirstOrDefault");
            Assert.DoesNotContain(scan.SymbolicReferences, r => r.Family == "Traders" && r.Member == "Fence");
            Assert.Equal(3, scan.SymbolicEnumCounts["Traders"]); // LIGHTHOUSEKEEPER, BTR, REF

            // BaseClasses -> canonical Node._name (7 name aliases + 5 compound-word casing aliases, skipping root ITEM)
            Assert.False(SymbolicSnapshotResolver.TryMapBaseClassNodeName("ITEM", out _));
            Assert.True(SymbolicSnapshotResolver.TryMapBaseClassNodeName("UBGL", out var ubglNode));
            Assert.Equal("Launcher", ubglNode);
            Assert.True(SymbolicSnapshotResolver.TryMapBaseClassNodeName("COMPOUND", out var compoundNode));
            Assert.Equal("CompoundItem", compoundNode);
            Assert.True(SymbolicSnapshotResolver.TryMapBaseClassNodeName("RAIL_COVER", out var railNode));
            Assert.Equal("RailCovers", railNode);
            Assert.True(SymbolicSnapshotResolver.TryMapBaseClassNodeName("THROW_WEAPON", out var throwNode));
            Assert.Equal("ThrowWeap", throwNode);
            Assert.True(SymbolicSnapshotResolver.TryMapBaseClassNodeName("LIGHT_LASER_DESIGNATOR", out var laserNode));
            Assert.Equal("LightLaser", laserNode);
            Assert.True(SymbolicSnapshotResolver.TryMapBaseClassNodeName("CHARGING_HANDLE", out var chargeNode));
            Assert.Equal("Charge", chargeNode);
            Assert.True(SymbolicSnapshotResolver.TryMapBaseClassNodeName("COMB_MUZZLE_DEVICE", out var muzzleNode));
            Assert.Equal("MuzzleCombo", muzzleNode);
            Assert.True(SymbolicSnapshotResolver.TryMapBaseClassNodeName("FACECOVER", out var faceNode));
            Assert.Equal("FaceCover", faceNode);
            Assert.True(SymbolicSnapshotResolver.TryMapBaseClassNodeName("KEY_MECHANICAL", out var mechKeyNode));
            Assert.Equal("KeyMechanical", mechKeyNode);

            // Snapshot-backed resolution across 4.1.6 -> 5.0 trader nickname shifts + HideoutArea.Type = 2 (Lavatory / WaterCloset),
            // silently skipping sentinel (-1) and absent Christmas Tree (21)
            using var builder = new TestSptDataBuilder();
            var snapBefore = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());
            var lightkeeperId = FakeId(0x8601);
            var btrTraderId = FakeId(0x8602);
            var refTraderId = FakeId(0x8603);
            var lavatoryAreaId = FakeId(0x8610);

            TraderEntry MakeMinimalTrader(MongoId id, string baseNickname) =>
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

            var tradersBefore = new SortedDictionary<MongoId, TraderEntry>(snapBefore.Traders.ToDictionary())
            {
                [lightkeeperId] = MakeMinimalTrader(lightkeeperId, "caretaker"),
                [btrTraderId] = MakeMinimalTrader(btrTraderId, "\u0411\u0422\u0420"),
                [refTraderId] = MakeMinimalTrader(refTraderId, "Arena"),
            };
            var tradersAfter = new SortedDictionary<MongoId, TraderEntry>(snapBefore.Traders.ToDictionary())
            {
                [lightkeeperId] = MakeMinimalTrader(lightkeeperId, "lightkeeper"),
                [btrTraderId] = MakeMinimalTrader(btrTraderId, "trader_btr"),
                [refTraderId] = MakeMinimalTrader(refTraderId, "ref"),
            };
            var locales = new Dictionary<string, string>(snapBefore.Locales, StringComparer.Ordinal)
            {
                [$"{lightkeeperId} Nickname"] = "Lightkeeper",
                [$"{btrTraderId} Nickname"] = "BTR Driver",
                [$"{refTraderId} Nickname"] = "Ref",
                ["hideout_area_2_name"] = "Lavatory",
            };
            var areas = new SortedDictionary<MongoId, HideoutAreaEntry>(snapBefore.Hideout.Areas.ToDictionary())
            {
                [lavatoryAreaId] = snapBefore.Hideout.Areas[TestSptDataBuilder.HideoutAreaWorkbenchId] with
                {
                    Id = lavatoryAreaId,
                    Type = 2,
                },
            };

            using var emptyCfgDoc = JsonDocument.Parse("{}");
            var configs = new Dictionary<string, JsonElement>(snapBefore.Configs, StringComparer.Ordinal)
            {
                ["btrdelivery.json"] = emptyCfgDoc.RootElement.Clone(),
                ["ragfair.json"] = emptyCfgDoc.RootElement.Clone(),
                ["seasonalevents.json"] = emptyCfgDoc.RootElement.Clone(),
            };

            var before416 = snapBefore with
            {
                Locales = locales,
                Traders = tradersBefore,
                Hideout = snapBefore.Hideout with { Areas = areas },
                Configs = configs,
            };
            var after50 = before416 with { Traders = tradersAfter };

            var resolution = SymbolicSnapshotResolver.Resolve(scan, before416, after50, profile: null);

            Assert.Equal([new SourceProvenance(canonicalTs, 4)], resolution.ResolvedEntityProvenance[lightkeeperId]);
            Assert.Equal([new SourceProvenance(canonicalTs, 5)], resolution.ResolvedEntityProvenance[btrTraderId]);
            Assert.Equal([new SourceProvenance(canonicalCs, 27)], resolution.ResolvedEntityProvenance[refTraderId]);
            Assert.Equal([new SourceProvenance(canonicalCs, 24)], resolution.ResolvedEntityProvenance[lavatoryAreaId]);
            Assert.Equal(4, resolution.ResolvedEntityProvenance.Count);

            Assert.Equal(["btrdelivery.json", "ragfair.json", "seasonalevents.json"], resolution.AutoEvaluatedConfigs.Keys.Order(StringComparer.Ordinal));
            Assert.NotNull(resolution.ResolvedSymbolicSummary);
            Assert.NotNull(resolution.UnresolvedSymbolicHint);
            Assert.Contains("BaseClasses: 2", resolution.UnresolvedSymbolicHint!, StringComparison.Ordinal);
            Assert.Contains("watchedParents (Launcher)", resolution.UnresolvedSymbolicHint!, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(modRoot, recursive: true);
        }
    }

    [Fact]
    public void ImpactAnalyzer_Resolves_Symbolic_Traders_HideoutAreas_And_ProfileFree_Configs_Respects_IgnoredIds_WatchProfile_OptOut_And_DirSnap_Parity()
    {
        using var builder = new TestSptDataBuilder();
        var baseDir = builder.BuildDefaultDataset();
        var snapBefore = SptDataLoader.LoadFromDirectory(baseDir);

        var lightkeeperId = FakeId(0x8701);
        var btrId = FakeId(0x8702);
        var lavatoryAreaId = FakeId(0x8710);

        TraderEntry MakeMinimalTrader(MongoId id, string baseNickname) =>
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

        var locales = new Dictionary<string, string>(snapBefore.Locales, StringComparer.Ordinal)
        {
            [$"{lightkeeperId} Nickname"] = "Lightkeeper",
            [$"{btrId} Nickname"] = "BTR Driver",
            ["hideout_area_2_name"] = "Lavatory",
        };

        var tradersBefore = new SortedDictionary<MongoId, TraderEntry>(snapBefore.Traders.ToDictionary())
        {
            [lightkeeperId] = MakeMinimalTrader(lightkeeperId, "caretaker"),
            [btrId] = MakeMinimalTrader(btrId, "\u0411\u0422\u0420"),
        };
        var tradersAfter = new SortedDictionary<MongoId, TraderEntry>(snapBefore.Traders.ToDictionary())
        {
            [TestSptDataBuilder.TraderPraporId] = snapBefore.Traders[TestSptDataBuilder.TraderPraporId] with
            {
                Base = snapBefore.Traders[TestSptDataBuilder.TraderPraporId].Base with { Currency = "USD" },
            },
            [lightkeeperId] = MakeMinimalTrader(lightkeeperId, "lightkeeper"),
            [btrId] = MakeMinimalTrader(btrId, "trader_btr"),
        };

        var workbench = snapBefore.Hideout.Areas[TestSptDataBuilder.HideoutAreaWorkbenchId];
        var lavatoryBefore = workbench with { Id = lavatoryAreaId, Type = 2 };
        var lavatoryStage1After = workbench.Stages["1"] with { ConstructionTime = 60 };
        var lavatoryAfter = lavatoryBefore with
        {
            Stages = new SortedDictionary<string, HideoutStage>(StringComparer.Ordinal)
            {
                ["1"] = lavatoryStage1After,
            },
        };

        var areasBefore = new SortedDictionary<MongoId, HideoutAreaEntry>(snapBefore.Hideout.Areas.ToDictionary())
        {
            [lavatoryAreaId] = lavatoryBefore,
        };
        var areasAfter = new SortedDictionary<MongoId, HideoutAreaEntry>(snapBefore.Hideout.Areas.ToDictionary())
        {
            [lavatoryAreaId] = lavatoryAfter,
        };

        using var ragfairBeforeDoc = JsonDocument.Parse("""{ "minUserLevel": 15 }""");
        using var ragfairAfterDoc = JsonDocument.Parse("""{ "minUserLevel": 10 }""");
        using var inraidBeforeDoc = JsonDocument.Parse("""{ "saveLoot": true }""");

        var configsBefore = new Dictionary<string, JsonElement>(snapBefore.Configs, StringComparer.Ordinal)
        {
            ["ragfair.json"] = ragfairBeforeDoc.RootElement.Clone(),
            ["inraid.json"] = inraidBeforeDoc.RootElement.Clone(),
        };
        var configsAfter = new Dictionary<string, JsonElement>(snapBefore.Configs, StringComparer.Ordinal)
        {
            ["ragfair.json"] = ragfairAfterDoc.RootElement.Clone(),
            // inraid.json intentionally removed in after!
        };

        var before = snapBefore with
        {
            Locales = locales,
            Traders = tradersBefore,
            Hideout = snapBefore.Hideout with { Areas = areasBefore },
            Configs = configsBefore,
        };
        var after = before with
        {
            Traders = tradersAfter,
            Hideout = snapBefore.Hideout with { Areas = areasAfter },
            Configs = configsAfter,
        };

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave1_e2e_{Guid.NewGuid():N}");
        var modRoot = Path.Combine(tempRoot, "mod");
        Directory.CreateDirectory(Path.Combine(modRoot, "src"));
        try
        {
            var tsFile = Path.Combine(modRoot, "src", "index.ts");
            File.WriteAllText(
                tsFile,
                """
                export function preSptLoad() {
                    _ = ConfigTypes.IN_RAID;
                    _ = Traders.LIGHTHOUSEKEEPER;
                    _ = Traders.BTR;
                    _ = HideoutAreas.WORKBENCH;
                    _ = HideoutAreas.CHRISTMAS_TREE;
                    _ = HideoutAreas.NOTSET;
                    _ = BaseClasses.UBGL;
                }
                """,
                new UTF8Encoding(false));

            var csFile = Path.Combine(modRoot, "src", "ServerMod.cs");
            File.WriteAllText(
                csFile,
                """
                using SPTarkov.Server.Core.Models.Enums;
                using SPTarkov.Server.Core.Models.Enums.Hideout;
                using SPTarkov.Server.Core.Models.Spt.Config;

                namespace TestMod;

                public sealed class SVMConfig { }

                public sealed class ServerMod(RagfairConfig ragfairConfig, SVMConfig svmcfg)
                {
                    public void OnLoad()
                    {
                        _ = Traders.PRAPOR;
                        _ = HideoutAreas.WaterCloset;
                        _ = HideoutAreas.ChristmasIllumination;
                        _ = HideoutAreas.NotSet;
                        _ = ItemTpl.MONEY_ROUBLES;
                        _ = QuestTpl.DEBUT;
                    }
                }
                """,
                new UTF8Encoding(false));

            // 1. Profile-free run (profile is null): auto-evaluates ragfair.json + inraid.json and resolves Traders + HideoutAreas
            var freeOptions = new DiffOptions
            {
                ScanDirs = [modRoot],
                ImpactOnly = true,
            };
            var freeReport = SptDiffEngine.Diff(before, after, freeOptions);
            Assert.NotNull(freeReport.Impact);
            var freeImpact = freeReport.Impact!;

            // 6 distinct resolved entity IDs: Prapor, Lightkeeper, BTR, Workbench, Lavatory, Debut (0 BrokenIds!)
            Assert.Equal(6, freeImpact.DistinctReferencedIdCount);
            Assert.Equal(6, freeImpact.VerifiedIdCount);
            Assert.DoesNotContain(freeImpact.Alerts, static a => a.Kind == ImpactAlertKind.BrokenId);

            var lightkeeperVerified = Assert.Single(freeImpact.VerifiedIds, v => v.Id == lightkeeperId);
            Assert.Equal("Trader", lightkeeperVerified.EntityKind);
            Assert.Equal("Lightkeeper", lightkeeperVerified.DisplayName);
            Assert.Equal(3, Assert.Single(lightkeeperVerified.Provenance).Line);

            var debutVerified = Assert.Single(freeImpact.VerifiedIds, v => v.Id == TestSptDataBuilder.QuestDebutId);
            Assert.Equal("Quest", debutVerified.EntityKind);
            Assert.Equal("Debut", debutVerified.DisplayName);
            Assert.Equal(18, Assert.Single(debutVerified.Provenance).Line);

            var praporAlert = Assert.Single(freeImpact.Alerts, a => a.Target == TestSptDataBuilder.TraderPraporId.Value);
            Assert.Equal(ImpactAlertKind.Modified, praporAlert.Kind);
            Assert.Equal("Trader", praporAlert.EntityKind);
            Assert.Equal(13, Assert.Single(praporAlert.Provenance).Line);

            var lavatoryAlert = Assert.Single(freeImpact.Alerts, a => a.Target == lavatoryAreaId.Value);
            Assert.Equal(ImpactAlertKind.Modified, lavatoryAlert.Kind);
            Assert.Equal("HideoutArea", lavatoryAlert.EntityKind);
            Assert.Equal("Lavatory", lavatoryAlert.DisplayName);
            Assert.Equal(14, Assert.Single(lavatoryAlert.Provenance).Line);

            var ragfairAlert = Assert.Single(freeImpact.Alerts, a => a.Target == "ragfair.json");
            Assert.Equal(ImpactAlertKind.Modified, ragfairAlert.Kind);
            Assert.Equal("Config", ragfairAlert.EntityKind);
            Assert.Equal(9, Assert.Single(ragfairAlert.Provenance).Line);

            var inraidAlert = Assert.Single(freeImpact.Alerts, a => a.Target == "inraid.json");
            Assert.Equal(ImpactAlertKind.Removed, inraidAlert.Kind);
            Assert.Equal("Config", inraidAlert.EntityKind);
            Assert.Equal(2, Assert.Single(inraidAlert.Provenance).Line);

            // ResolvedSymbolicSummary reports resolved Traders/QuestTpl/HideoutAreas/ConfigTypes/SptConfig;
            // SymbolicReferenceHint reports ONLY remaining unresolved ItemTpl/BaseClasses (0 em-dashes!)
            Assert.NotNull(freeImpact.ResolvedSymbolicSummary);
            Assert.DoesNotContain("\u2014", freeImpact.ResolvedSymbolicSummary!, StringComparison.Ordinal);
            Assert.Contains("Traders: 3", freeImpact.ResolvedSymbolicSummary!, StringComparison.Ordinal);
            Assert.Contains("QuestTpl: 1", freeImpact.ResolvedSymbolicSummary!, StringComparison.Ordinal);
            Assert.Contains("HideoutAreas: 2", freeImpact.ResolvedSymbolicSummary!, StringComparison.Ordinal);
            Assert.Contains("inraid.json", freeImpact.ResolvedSymbolicSummary!, StringComparison.Ordinal);
            Assert.Contains("ragfair.json", freeImpact.ResolvedSymbolicSummary!, StringComparison.Ordinal);

            Assert.NotNull(freeImpact.SymbolicReferenceHint);
            Assert.DoesNotContain("\u2014", freeImpact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.Contains("ItemTpl: 1", freeImpact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.Contains("BaseClasses: 1", freeImpact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.Contains("watchedParents (Launcher)", freeImpact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.DoesNotContain("Traders:", freeImpact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.DoesNotContain("QuestTpl:", freeImpact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.DoesNotContain("HideoutAreas:", freeImpact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.DoesNotContain("ConfigTypes:", freeImpact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.DoesNotContain("SptConfig:", freeImpact.SymbolicReferenceHint!, StringComparison.Ordinal);

            // Snapshot round-trip parity (snap <-> snap matches in-memory loaded snapshots byte-for-byte)
            var beforeSnapPath = Path.Combine(tempRoot, "before.v2.json.gz");
            var afterSnapPath = Path.Combine(tempRoot, "after.v2.json.gz");
            SptDataDiff.Core.Serialization.SnapshotCodec.Save(before, beforeSnapPath);
            SptDataDiff.Core.Serialization.SnapshotCodec.Save(after, afterSnapPath);
            var reloadedReport = SptDiffEngine.Diff(
                SptDataDiff.Core.Serialization.SnapshotCodec.Load(beforeSnapPath),
                SptDataDiff.Core.Serialization.SnapshotCodec.Load(afterSnapPath),
                freeOptions);
            Assert.Equal(JsonDiffRenderer.Render(freeReport), JsonDiffRenderer.Render(reloadedReport));
            Assert.Equal(MarkdownDiffRenderer.Render(freeReport), MarkdownDiffRenderer.Render(reloadedReport));

            // 2. WatchProfile run (profile is not null):
            // - IgnoredIds suppresses resolved BTR trader and Lavatory hideout area
            // - WatchedConfigs: [] disables profile-free auto-config alerts (WatchProfile is sole source of truth!)
            var profile = new WatchProfile(
                SchemaVersion: 2,
                ScanDirs: [modRoot],
                ExcludeDirs: null,
                WatchedParents: [],
                WatchedIds: [],
                WatchedProps: [],
                WatchedConfigs: [],
                IgnoredIds: [btrId.Value, lavatoryAreaId.Value]);

            var profileReport = SptDiffEngine.Diff(before, after, new DiffOptions
            {
                WatchProfile = profile,
                ImpactOnly = true,
            });
            var profileImpact = profileReport.Impact!;

            Assert.Equal(4, profileImpact.DistinctReferencedIdCount); // Prapor, Lightkeeper, Debut, Workbench
            Assert.Equal(4, profileImpact.VerifiedIdCount);
            Assert.DoesNotContain(profileImpact.VerifiedIds, v => v.Id == btrId || v.Id == lavatoryAreaId);
            Assert.DoesNotContain(profileImpact.Alerts, a => a.Target == lavatoryAreaId.Value);
            Assert.DoesNotContain(profileImpact.Alerts, a => a.Target is "ragfair.json" or "inraid.json");
            Assert.Single(profileImpact.Alerts, a => a.Target == TestSptDataBuilder.TraderPraporId.Value);

            Assert.NotNull(profileImpact.SymbolicReferenceHint);
            Assert.Contains("inraid.json", profileImpact.SymbolicReferenceHint!, StringComparison.Ordinal);
            Assert.Contains("ragfair.json", profileImpact.SymbolicReferenceHint!, StringComparison.Ordinal);

            // JSON schema purity: zero leaked [JsonIgnore] keys
            var json = JsonDiffRenderer.Render(freeReport);
            Assert.DoesNotContain("resolvedSymbolicSummary", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("symbolicReferenceHint", json, StringComparison.OrdinalIgnoreCase);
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
    public void ModDirectoryScanner_Scans_Mts_Cts_Mjs_Cjs_Toml_Ini_Skips_Dmts_Dcts_Sarif_And_Exposes_Sorted_Canonical_ScannedFiles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave1b_ext_{Guid.NewGuid():N}");
        var rootZ = Path.Combine(tempRoot, "z_root");
        var rootA = Path.Combine(tempRoot, "a_root");
        Directory.CreateDirectory(Path.Combine(rootZ, "types"));
        Directory.CreateDirectory(Path.Combine(rootA, "cfg"));

        try
        {
            var mtsId = FakeId(0x9101);
            var ctsId = FakeId(0x9102);
            var mjsId = FakeId(0x9103);
            var cjsId = FakeId(0x9104);
            var tomlBasicId = FakeId(0x9105);
            var tomlLiteralHashId = FakeId(0x9106);
            var tomlMultiId = FakeId(0x9107);
            var tomlCommentedId = FakeId(0x9108);
            var iniActiveId = FakeId(0x9109);
            var iniQuotedSemiId = FakeId(0x910a);
            var iniHashCommentId = FakeId(0x910b);
            var iniSemiCommentId = FakeId(0x910c);
            var pkgJsonId = FakeId(0x910d);

            var dmtsStubId = FakeId(0x91e1);
            var dctsStubId = FakeId(0x91e2);
            var sarifExtId = FakeId(0x91e3);
            var sarifJsonId = FakeId(0x91e4);
            var mdIgnoredId = FakeId(0x91e5);
            var txtIgnoredId = FakeId(0x91e6);

            var mtsPath = Path.Combine(rootZ, "mod.mts");
            var ctsPath = Path.Combine(rootZ, "helper.cts");
            var mjsPath = Path.Combine(rootA, "entry.mjs");
            var cjsPath = Path.Combine(rootA, "legacy.cjs");
            var tomlPath = Path.Combine(rootA, "cfg", "settings.toml");
            var iniPath = Path.Combine(rootA, "cfg", "tweaks.ini");
            var pkgJsonPath = Path.Combine(rootA, "versioned.json");

            File.WriteAllText(
                mtsPath,
                $"export const MTS_REF = '{mtsId}';\nexport const T = Traders.PRAPOR;\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                ctsPath,
                $"export const CTS_REF = \"{ctsId}\";\nexport const C = ConfigTypes.RAGFAIR;\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                mjsPath,
                $"export const MJS_REF = '{mjsId}';\nexport const H = HideoutAreas.WORKBENCH;\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                cjsPath,
                $"module.exports = {{ ref: '{cjsId}', q: QuestTpl.DEBUT }};\n",
                new UTF8Encoding(false));

            File.WriteAllText(
                tomlPath,
                $"# Top comment {tomlCommentedId}\n" +
                $"basic = \"{tomlBasicId}\" # inline comment {tomlCommentedId}\n" +
                $"literal_with_hash = 'https://mod.test/#{tomlLiteralHashId}'\n" +
                $"multi = \"\"\"\nline1\n# inside multiline string {tomlMultiId}\n\"\"\"\n",
                new UTF8Encoding(false));

            File.WriteAllText(
                iniPath,
                $"; Semicolon header {iniSemiCommentId}\n" +
                $"# Hash header {iniHashCommentId}\n" +
                $"Note = Player's stash ; trailing semi comment {iniSemiCommentId}\n" +
                $"Active = {iniActiveId} # trailing hash comment {iniHashCommentId}\n" +
                $"Quoted = \"keep ; {iniQuotedSemiId} # inside quotes\"\n",
                new UTF8Encoding(false));

            // Non-SARIF JSON that happens to declare version 2.1.0 -> MUST NOT be skipped!
            File.WriteAllText(
                pkgJsonPath,
                $$"""{ "name": "my-mod", "version": "2.1.0", "ref": "{{pkgJsonId}}" }""",
                new UTF8Encoding(false));

            // Skipped declaration stubs, .sarif, SARIF 2.1.0 JSON artifact, .md, and .txt
            File.WriteAllText(
                Path.Combine(rootZ, "types", "api.d.mts"),
                $"export declare const STUB_MTS = '{dmtsStubId}';\nexport const S = Traders.FENCE;\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(rootZ, "types", "common.D.CTS"),
                $"export declare const STUB_CTS = '{dctsStubId}';\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(rootA, "report.sarif"),
                $$"""{ "version": "2.1.0", "id": "{{sarifExtId}}" }""",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(rootA, "report.sarif.json"),
                $$"""
                {
                  "$schema": "https://json.schemastore.org/sarif-2.1.0.json",
                  "version": "2.1.0",
                  "runs": [
                    {
                      "tool": { "driver": { "name": "spt-data-diff", "version": "0.6.0" } },
                      "results": [{ "ruleId": "SDD002", "message": { "text": "{{sarifJsonId}}" } }]
                    }
                  ]
                }
                """,
                new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(rootA, "README.md"), $"{mdIgnoredId}\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(rootA, "notes.txt"), $"{txtIgnoredId}\n", new UTF8Encoding(false));

            // Pass roots in reverse order [rootZ, rootA] to prove ScannedFiles is sorted canonically by StringComparer.Ordinal
            var scan = ModDirectoryScanner.ScanDirectories([rootZ, rootA], excludeDirsOverride: []);

            var expectedFiles = new[]
            {
                Path.GetFullPath(mtsPath),
                Path.GetFullPath(ctsPath),
                Path.GetFullPath(mjsPath),
                Path.GetFullPath(cjsPath),
                Path.GetFullPath(tomlPath),
                Path.GetFullPath(iniPath),
                Path.GetFullPath(pkgJsonPath),
            }.OrderBy(static p => p, StringComparer.Ordinal).ToArray();

            Assert.Equal(expectedFiles.Length, scan.ScannedFileCount);
            Assert.Equal(expectedFiles, scan.ScannedFiles);
            Assert.Equal(1, scan.SkippedGeneratedFileCount); // report.sarif.json

            Assert.Equal(2, Assert.Single(scan.ReferencesById[tomlBasicId]).Line);
            Assert.Equal(3, Assert.Single(scan.ReferencesById[tomlLiteralHashId]).Line);
            Assert.Equal(6, Assert.Single(scan.ReferencesById[tomlMultiId]).Line);
            Assert.DoesNotContain(tomlCommentedId, scan.ReferencesById.Keys);

            Assert.Equal(4, Assert.Single(scan.ReferencesById[iniActiveId]).Line);
            Assert.Equal(5, Assert.Single(scan.ReferencesById[iniQuotedSemiId]).Line);
            Assert.DoesNotContain(iniHashCommentId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(iniSemiCommentId, scan.ReferencesById.Keys);

            Assert.Contains(mtsId, scan.ReferencesById.Keys);
            Assert.Contains(ctsId, scan.ReferencesById.Keys);
            Assert.Contains(mjsId, scan.ReferencesById.Keys);
            Assert.Contains(cjsId, scan.ReferencesById.Keys);
            Assert.Contains(pkgJsonId, scan.ReferencesById.Keys);

            Assert.DoesNotContain(dmtsStubId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(dctsStubId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(sarifExtId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(sarifJsonId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(mdIgnoredId, scan.ReferencesById.Keys);
            Assert.DoesNotContain(txtIgnoredId, scan.ReferencesById.Keys);

            Assert.Equal(1, scan.SymbolicEnumCounts["Traders"]);
            Assert.Equal(1, scan.SymbolicEnumCounts["ConfigTypes"]);
            Assert.Equal(1, scan.SymbolicEnumCounts["HideoutAreas"]);
            Assert.Equal(1, scan.SymbolicEnumCounts["QuestTpl"]);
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
    public void ModDirectoryScanner_Blanks_JsTs_And_CSharp_String_Literals_While_Preserving_Nested_Interpolation_Holes_And_Line_Numbers()
    {
        var modRoot = Path.Combine(Path.GetTempPath(), $"spt_wave1b_blank_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modRoot);

        try
        {
            var tsPath = Path.Combine(modRoot, "interp.mts");
            File.WriteAllText(
                tsPath,
                "const a = \"Traders.PRAPOR\";\n" +
                "const b = 'ConfigTypes.WEATHER';\n" +
                "const c = fn$(\" {Traders.THERAPIST} \");\n" +
                "const d = `line4 Traders.SKIER and bare {Traders.JAEGER} and escaped \\${ConfigTypes.BTR}\n" +
                "line5 escapedSlash \\\\${Traders.FENCE}\n" +
                "line6 nested ${true ? `inner ConfigTypes.AIRDROP ${HideoutAreas.WORKBENCH}` : \"QuestTpl.DEBUT}\"}\n" +
                "line7 objHole ${{ x: ConfigTypes.RAGFAIR }.x} trailing ItemTpl.MONEY_ROUBLES`;\n",
                new UTF8Encoding(false));

            var csPath = Path.Combine(modRoot, "Interp.cs");
            File.WriteAllText(
                csPath,
                "namespace InterpTest;\n" +
                "public sealed class Box { public object? Area { get; init; } }\n" +
                "public static class Runner {\n" +
                "  public static void Go(char ch) {\n" +
                "    var p = \"Traders.PRAPOR\";\n" +
                "    var v = @\"ConfigTypes.WEATHER \"\"Traders.THERAPIST\"\"\";\n" +
                "    var r = \"\"\"\n" +
                "      QuestTpl.DEBUT\n" +
                "      \"\"\";\n" +
                "    var s1 = $\"Skip Traders.SKIER {(ch == '}' ? $\"Inner ConfigTypes.BTR {new Box { Area = HideoutAreas.WaterCloset }}\" : \"ItemTpl.MONEY_ROUBLES}\")}\";\n" +
                "    var s2 = $@\"Skip \"\"Traders.JAEGER\"\" {{ConfigTypes.AIRDROP}} {Traders.PEACEKEEPER}\";\n" +
                "    var s3 = @$\"Skip {{QuestTpl.DEBUT}} {BaseClasses.ASSAULT_RIFLE}\";\n" +
                "    var s4 = $$\"\"\"\n" +
                "      { \"fake\": \"Traders.PRAPOR\", \"single\": {ConfigTypes.WEATHER},\n" +
                "        \"real\": \"{{new { R = Traders.REF }.R}}\" }\n" +
                "      \"\"\";\n" +
                "  }\n" +
                "}\n",
                new UTF8Encoding(false));

            var scan = ModDirectoryScanner.ScanDirectories([modRoot]);
            Assert.Equal(2, scan.ScannedFileCount);

            var actualRefs = scan.SymbolicReferences
                .Select(static r => $"{Path.GetFileName(r.Provenance.Source)}:{r.Provenance.Line}:{r.Family}.{r.Member}")
                .ToArray();

            var expectedRefs = new[]
            {
                "Interp.cs:10:HideoutAreas.WaterCloset",
                "Interp.cs:11:Traders.PEACEKEEPER",
                "Interp.cs:12:BaseClasses.ASSAULT_RIFLE",
                "Interp.cs:15:Traders.REF",
                "interp.mts:5:Traders.FENCE",
                "interp.mts:6:HideoutAreas.WORKBENCH",
                "interp.mts:7:ConfigTypes.RAGFAIR",
            };

            Assert.Equal(expectedRefs, actualRefs);
            Assert.Equal(["ragfair.json"], scan.SymbolicConfigFiles);
        }
        finally
        {
            if (Directory.Exists(modRoot))
            {
                Directory.Delete(modRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void ModDirectoryScanner_Scopes_CSharp_GlobalUsings_Csproj_And_DirectoryBuildProps_Strictly_Within_Csproj_And_ScanRoot_Bounds()
    {
        var outerEnvelope = Path.Combine(Path.GetTempPath(), $"spt_wave1b_bounds_{Guid.NewGuid():N}");
        var scanRootA = Path.Combine(outerEnvelope, "workspace_a");
        var scanRootB = Path.Combine(outerEnvelope, "workspace_b");
        Directory.CreateDirectory(scanRootA);
        Directory.CreateDirectory(scanRootB);

        try
        {
            // Decoy Directory.Build.props and Outer.csproj ABOVE scanRootA/scanRootB -> MUST NEVER be read!
            File.WriteAllText(
                Path.Combine(outerEnvelope, "Directory.Build.props"),
                """<Project><ItemGroup><Using Include="SPTarkov.Server.Core.Models.Spt.Config" /></ItemGroup></Project>""",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(outerEnvelope, "Outer.csproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Using Include="SPTarkov.Server.Core.Models.Spt.Config" /></ItemGroup></Project>""",
                new UTF8Encoding(false));

            // Workspace A:
            // 1) ProjectGlobal: A_Consumer.cs alphabetically BEFORE Z_GlobalUsings.cs -> resolves RagfairConfig (ragfair.json)
            var projGlobalDir = Path.Combine(scanRootA, "ProjectGlobal");
            Directory.CreateDirectory(Path.Combine(projGlobalDir, "Services"));
            File.WriteAllText(Path.Combine(projGlobalDir, "ProjectGlobal.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n", new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(projGlobalDir, "Services", "A_Consumer.cs"),
                "namespace PG;\npublic sealed class Consumer(RagfairConfig ragfair) { }\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(projGlobalDir, "Z_GlobalUsings.cs"),
                "global using SPTarkov.Server.Core.Models.Spt.Config;\n",
                new UTF8Encoding(false));

            // 2) ProjectCsproj: <Using Include="SPTarkov.Server.Core.Models.Spt.Config" /> -> resolves WeatherConfig (weather.json)
            var projCsprojDir = Path.Combine(scanRootA, "ProjectCsproj");
            Directory.CreateDirectory(projCsprojDir);
            File.WriteAllText(
                Path.Combine(projCsprojDir, "ProjectCsproj.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <Using Include="System.Text;SPTarkov.Server.Core.Models.Spt.Config" />
                  </ItemGroup>
                </Project>
                """,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(projCsprojDir, "WeatherConsumer.cs"),
                "namespace PC;\npublic sealed class WeatherConsumer(WeatherConfig weather) { }\n",
                new UTF8Encoding(false));

            // 3) ProjectIsolated: own .csproj with only XML-commented <Using>, Alias <Using>, and string-literal "global using ..." -> MUST NOT resolve BtrDeliveryConfig or LocationConfig!
            var projIsolatedDir = Path.Combine(scanRootA, "ProjectIsolated");
            Directory.CreateDirectory(projIsolatedDir);
            File.WriteAllText(
                Path.Combine(projIsolatedDir, "ProjectIsolated.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <!-- <Using Include="SPTarkov.Server.Core.Models.Spt.Config" /> -->
                    <Using Include="SPTarkov.Server.Core.Models.Spt.Config" Alias="SptCfg" />
                  </ItemGroup>
                </Project>
                """,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(projIsolatedDir, "IsolatedConsumer.cs"),
                """
                namespace PI;
                public sealed class BtrDeliveryConfig { }
                public sealed class IsolatedConsumer(BtrDeliveryConfig btr, LocationConfig loc)
                {
                    public const string FakeUsing = "global using SPTarkov.Server.Core.Models.Spt.Config;";
                }
                """,
                new UTF8Encoding(false));

            // 4) LooseUnscoped under scanRootA (outside any inner .csproj, testing above-scanRoot decoy immunity) -> MUST NOT resolve AirdropConfig!
            var looseDir = Path.Combine(scanRootA, "Loose");
            Directory.CreateDirectory(looseDir);
            File.WriteAllText(
                Path.Combine(looseDir, "LooseConsumer.cs"),
                "namespace Loose;\npublic sealed class LooseConsumer(AirdropConfig airdrop) { }\n",
                new UTF8Encoding(false));

            var scanA = ModDirectoryScanner.ScanDirectories([scanRootA]);
            Assert.Equal(["ragfair.json", "weather.json"], scanA.SymbolicConfigFiles);

            // Workspace B: root Directory.Build.props inherited by ServerMod.csproj, explicitly removed in ClientPlugin.csproj!
            File.WriteAllText(
                Path.Combine(scanRootB, "Directory.Build.props"),
                """
                <Project>
                  <ItemGroup>
                    <Using Include="SPTarkov.Server.Core.Models.Spt.Config" />
                  </ItemGroup>
                </Project>
                """,
                new UTF8Encoding(false));

            var serverDir = Path.Combine(scanRootB, "ServerMod");
            Directory.CreateDirectory(serverDir);
            File.WriteAllText(Path.Combine(serverDir, "ServerMod.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n", new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(serverDir, "InRaidService.cs"),
                "namespace ServerMod;\npublic sealed class InRaidService(InRaidConfig cfg) { }\n",
                new UTF8Encoding(false));

            var clientDir = Path.Combine(scanRootB, "ClientPlugin");
            Directory.CreateDirectory(clientDir);
            File.WriteAllText(
                Path.Combine(clientDir, "ClientPlugin.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <Using Remove="SPTarkov.Server.Core.Models.Spt.Config" />
                  </ItemGroup>
                </Project>
                """,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(clientDir, "ClientPatch.cs"),
                "namespace ClientPlugin;\npublic sealed class ClientPatch(TraderConfig trader) { }\n",
                new UTF8Encoding(false));

            var scanB = ModDirectoryScanner.ScanDirectories([scanRootB]);
            Assert.Equal(["inraid.json"], scanB.SymbolicConfigFiles);
        }
        finally
        {
            if (Directory.Exists(outerEnvelope))
            {
                Directory.Delete(outerEnvelope, recursive: true);
            }
        }
    }

    [Fact]
    public void ImpactAnalyzer_Suppresses_Code_SelfId_Initializers_While_Keeping_Comparisons_ReferenceFields_VanillaOverrides_And_WatchedIds_Strict()
    {
        using var builder = new TestSptDataBuilder();
        var snapBefore = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());
        var itemsAfter = new Dictionary<MongoId, ItemTemplate>(snapBefore.Items)
        {
            [TestSptDataBuilder.Dorm206KeyId] = snapBefore.Items[TestSptDataBuilder.Dorm206KeyId] with { MaxUses = 12 },
        };
        itemsAfter.Remove(TestSptDataBuilder.SafeContainerId);
        var snapAfter = snapBefore with { Items = itemsAfter };

        // Suppressed C#/TS self-IDs
        var csNewIdStr = FakeId(0x9201);
        var csNewIdCtor = FakeId(0x9202);
        var csCustomIdQual = FakeId(0x9203);
        var csLowerCustomId = FakeId(0x9204);
        var csUnderscoreId = FakeId(0x9205);
        var tsObjNewId = FakeId(0x9206);
        var tsQuotedUnderscoreId = FakeId(0x9207);
        var tsTypedCustomId = FakeId(0x9208);

        // Must remain STRICT (BrokenId!)
        var csEqCompareId = FakeId(0x9301);
        var csEqMongoCtorCompareId = FakeId(0x9302);
        var csNeqCompareId = FakeId(0x9303);
        var tsStrictEqCompareId = FakeId(0x9304);
        var tsStrictNeqCompareId = FakeId(0x9305);
        var tsTernaryId = FakeId(0x9306);
        var stringEmbeddedAssignId = FakeId(0x9307);
        var refTemplateId = FakeId(0x9308);
        var refItemTplId = FakeId(0x9309);
        var refParentId = FakeId(0x930a);
        var refQuestId = FakeId(0x930b);
        var refTargetId = FakeId(0x930c);
        var refPlainId = FakeId(0x930d);
        var explicitWatchedSelfId = FakeId(0x930e);

        var modRoot = Path.Combine(Path.GetTempPath(), $"spt_wave1b_selfids_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modRoot);

        try
        {
            File.WriteAllText(
                Path.Combine(modRoot, "CustomItems.cs"),
                $$"""
                namespace SelfIdMod;
                public sealed class CustomItems
                {
                    public void Register(ItemDto item, bool cond)
                    {
                        var details = new
                        {
                            NewId = "{{csNewIdStr}}",
                            newId = new MongoId("{{csNewIdCtor}}"),
                            CustomId = new SPTarkov.Server.Core.Models.Common.MongoId("{{csCustomIdQual}}"),
                            customId = "{{csLowerCustomId}}",
                            _id = "{{csUnderscoreId}}",
                            ExplicitWatched = new { NewId = "{{explicitWatchedSelfId}}" },
                            VanillaModified = new { NewId = "{{TestSptDataBuilder.Dorm206KeyId}}" },
                            VanillaRemoved = new { _id = "{{TestSptDataBuilder.SafeContainerId}}" },
                            Template = "{{refTemplateId}}",
                            ItemTpl = "{{refItemTplId}}",
                            ParentId = "{{refParentId}}",
                            QuestId = "{{refQuestId}}",
                            Target = "{{refTargetId}}",
                            Id = "{{refPlainId}}",
                        };

                        if (item._id == "{{csEqCompareId}}"
                            || item.NewId == new MongoId("{{csEqMongoCtorCompareId}}")
                            || item._id != "{{csNeqCompareId}}")
                        {
                        }

                        var sql = "SELECT * FROM items WHERE _id = '{{stringEmbeddedAssignId}}'";
                    }
                }
                """,
                new UTF8Encoding(false));

            File.WriteAllText(
                Path.Combine(modRoot, "customItems.mts"),
                $$"""
                export function registerTs(item: { _id: string; newId: string }, flag: boolean) {
                    const customId: string = "{{tsTypedCustomId}}";
                    const clone = {
                        newId: '{{tsObjNewId}}',
                        "_id": "{{tsQuotedUnderscoreId}}",
                    };
                    const picked = flag ? item._id : "{{tsTernaryId}}";
                    if (item._id === "{{tsStrictEqCompareId}}" || item.newId !== '{{tsStrictNeqCompareId}}') {
                        return clone;
                    }
                    return [customId, picked];
                }
                """,
                new UTF8Encoding(false));

            var overlapIgnoredId = TestSptDataBuilder.TraderPraporId;
            var profile = new WatchProfile(
                SchemaVersion: 2,
                ScanDirs: [modRoot],
                ExcludeDirs: null,
                WatchedParents: [],
                WatchedIds: [explicitWatchedSelfId.Value, overlapIgnoredId.Value],
                WatchedProps: [],
                WatchedConfigs: [],
                SourcePath: Path.Combine(modRoot, "mod.watch.jsonc"),
                IgnoredIds: [overlapIgnoredId.Value.ToUpperInvariant()]);

            var report = SptDiffEngine.Diff(snapBefore, snapAfter, new DiffOptions
            {
                WatchProfile = profile,
                ImpactOnly = true,
            });

            var impact = report.Impact!;
            Assert.Equal(8, impact.SuppressedModDeclaredIdCount);
            Assert.NotNull(impact.WatchProfileWarning);
            Assert.Contains(overlapIgnoredId.Value, impact.WatchProfileWarning!, StringComparison.Ordinal);
            Assert.Contains("'watchedIds' and 'ignoredIds'", impact.WatchProfileWarning!, StringComparison.Ordinal);

            // Vanilla overrides remain strict!
            Assert.Contains(impact.Alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == TestSptDataBuilder.Dorm206KeyId.Value);
            Assert.Contains(impact.Alerts, a => a.Kind == ImpactAlertKind.Removed && a.Target == TestSptDataBuilder.SafeContainerId.Value);

            var actualBroken = impact.Alerts
                .Where(static a => a.Kind == ImpactAlertKind.BrokenId)
                .Select(static a => a.Target)
                .OrderBy(static t => t, StringComparer.Ordinal)
                .ToArray();

            var expectedBroken = new[]
            {
                csEqCompareId.Value,
                csEqMongoCtorCompareId.Value,
                csNeqCompareId.Value,
                tsStrictEqCompareId.Value,
                tsStrictNeqCompareId.Value,
                tsTernaryId.Value,
                stringEmbeddedAssignId.Value,
                refTemplateId.Value,
                refItemTplId.Value,
                refParentId.Value,
                refQuestId.Value,
                refTargetId.Value,
                refPlainId.Value,
                explicitWatchedSelfId.Value,
            }.OrderBy(static t => t, StringComparer.Ordinal).ToArray();

            Assert.Equal(expectedBroken, actualBroken);
        }
        finally
        {
            if (Directory.Exists(modRoot))
            {
                Directory.Delete(modRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void SymbolicSnapshotResolver_Resolves_Unique_QuestTpl_Across_Title_Sources_And_Fails_Closed_On_Collisions()
    {
        using var builder = new TestSptDataBuilder();
        var baseSnap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());
        var templateQuest = baseSnap.Quests[TestSptDataBuilder.QuestDebutId];

        var qByLocaleKey = FakeId(0x9401);
        var qByLowerId = FakeId(0x9402);
        var qByUpperId = FakeId(0x9403);
        var qByRawOnly = FakeId(0x9404);
        var qRemovedBeforeOnly = FakeId(0x9405);
        var qAddedAfterOnly = FakeId(0x9406);
        var qCollisionA = FakeId(0x9407);
        var qCollisionB = FakeId(0x9408);
        var qCrossVerOld = FakeId(0x9409);
        var qCrossVerNew = FakeId(0x940a);
        var qIgnored = FakeId(0x940b);

        QuestEntry MakeQuest(MongoId id, string nameLocaleKey, string rawQuestName, string side = "Pmc") =>
            templateQuest with
            {
                Id = id,
                NameLocaleKey = nameLocaleKey,
                RawQuestName = rawQuestName,
                Side = side,
                Conditions = new QuestConditions([], [], [], []),
                Rewards = new QuestRewards([], [], []),
            };

        var questsBefore = new SortedDictionary<MongoId, QuestEntry>
        {
            [qByLocaleKey] = MakeQuest(qByLocaleKey, "custom_q_key_1", "InternalDev_01"),
            [qByLowerId] = MakeQuest(qByLowerId, string.Empty, string.Empty),
            [qByUpperId] = MakeQuest(qByUpperId, "missing_locale_key", string.Empty),
            [qByRawOnly] = MakeQuest(qByRawOnly, string.Empty, " Eagle-Eye: Part 1 "),
            [qRemovedBeforeOnly] = MakeQuest(qRemovedBeforeOnly, string.Empty, "Legacy Escort"),
            [qCollisionA] = MakeQuest(qCollisionA, string.Empty, string.Empty),
            [qCollisionB] = MakeQuest(qCollisionB, string.Empty, "Shared Conflict!"),
            [qCrossVerOld] = MakeQuest(qCrossVerOld, string.Empty, "Replaced Storyline"),
            [qIgnored] = MakeQuest(qIgnored, string.Empty, "Muted Delivery"),
        };

        var questsAfter = new SortedDictionary<MongoId, QuestEntry>
        {
            [qByLocaleKey] = MakeQuest(qByLocaleKey, "custom_q_key_1", "InternalDev_01", side: "Bear"),
            [qByLowerId] = MakeQuest(qByLowerId, string.Empty, string.Empty),
            [qByUpperId] = MakeQuest(qByUpperId, "missing_locale_key", string.Empty),
            [qByRawOnly] = MakeQuest(qByRawOnly, string.Empty, " Eagle-Eye: Part 1 "),
            [qAddedAfterOnly] = MakeQuest(qAddedAfterOnly, string.Empty, string.Empty),
            [qCollisionA] = MakeQuest(qCollisionA, string.Empty, string.Empty),
            [qCollisionB] = MakeQuest(qCollisionB, string.Empty, "Shared Conflict!"),
            [qCrossVerNew] = MakeQuest(qCrossVerNew, string.Empty, "Replaced Storyline"),
            [qIgnored] = MakeQuest(qIgnored, string.Empty, "Muted Delivery", side: "Bear"),
        };

        var localesBefore = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["custom_q_key_1"] = "The Punisher - Part 6",
            [$"{qByLowerId} name"] = "Sew it Good - Part 1",
            [$"{qByUpperId} Name"] = " Gunsmith - Part 22 ",
            [$"{qCollisionA} name"] = "Shared Conflict",
        };
        var localesAfter = new Dictionary<string, string>(localesBefore, StringComparer.Ordinal)
        {
            [$"{qAddedAfterOnly} name"] = "Closer to the People",
        };

        var before = baseSnap with { Quests = questsBefore, Locales = localesBefore };
        var after = baseSnap with { Quests = questsAfter, Locales = localesAfter };

        var modRoot = Path.Combine(Path.GetTempPath(), $"spt_wave2_questtpl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modRoot);
        try
        {
            var srcFile = Path.Combine(modRoot, "QuestsMod.cs");
            File.WriteAllText(
                srcFile,
                """
                namespace Wave2QuestTest;
                public static class QuestsMod
                {
                    public static void Run()
                    {
                        _ = QuestTpl.THE_PUNISHER_PART_6;
                        _ = QuestTpl.SEW_IT_GOOD_PART_1;
                        _ = QuestTpl.GUNSMITH_PART_22;
                        _ = QuestTpl.EAGLE_EYE_PART_1;
                        _ = QuestTpl.LEGACY_ESCORT;
                        _ = QuestTpl.CLOSER_TO_THE_PEOPLE;
                        _ = QuestTpl.SHARED_CONFLICT;
                        _ = QuestTpl.REPLACED_STORYLINE;
                        _ = QuestTpl.NO_SUCH_QUEST_ANYWHERE;
                        _ = QuestTpl.MUTED_DELIVERY;
                    }
                }
                """,
                new UTF8Encoding(false));

            // Even if one side of a >=2 title collision (qCollisionA) is in ignoredIds, SHARED_CONFLICT MUST still fail closed!
            var profile = new WatchProfile(
                SchemaVersion: 2,
                ScanDirs: [modRoot],
                ExcludeDirs: null,
                WatchedParents: [],
                WatchedIds: [],
                WatchedProps: [],
                WatchedConfigs: [],
                IgnoredIds: [qIgnored.Value, qCollisionA.Value]);

            var scan = ModDirectoryScanner.ScanDirectories([modRoot]);
            var directResolution = SymbolicSnapshotResolver.Resolve(scan, before, after, profile);
            Assert.DoesNotContain(qIgnored, directResolution.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(qCollisionA, directResolution.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(qCollisionB, directResolution.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(qCrossVerOld, directResolution.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(qCrossVerNew, directResolution.ResolvedEntityProvenance.Keys);
            Assert.Equal(6, directResolution.ResolvedEntityProvenance.Count);

            var replacedRebind = Assert.Single(directResolution.ReboundReferences);
            Assert.Equal("QuestTpl", replacedRebind.Family);
            Assert.Equal("REPLACED_STORYLINE", replacedRebind.Member);
            Assert.Equal(qCrossVerOld, replacedRebind.BeforeId);
            Assert.Equal(qCrossVerNew, replacedRebind.AfterId);
            Assert.Equal(13, Assert.Single(replacedRebind.Provenance).Line);

            var report = SptDiffEngine.Diff(before, after, new DiffOptions
            {
                WatchProfile = profile,
                ImpactOnly = true,
            });
            var impact = report.Impact!;

            // 6 uniquely resolved non-ignored quests: 5 present in after (VerifiedIds) + 1 removed in after ([Removed] alert)
            // plus 1 silent cross-snapshot rebind ([Modified] SymbolicReference alert for QuestTpl.REPLACED_STORYLINE)
            Assert.Equal(6, impact.DistinctReferencedIdCount);
            Assert.Equal(5, impact.VerifiedIdCount);
            Assert.Contains(impact.VerifiedIds, v => v.Id == qByLocaleKey && v.EntityKind == "Quest");
            Assert.Contains(impact.VerifiedIds, v => v.Id == qByLowerId && v.EntityKind == "Quest");
            Assert.Contains(impact.VerifiedIds, v => v.Id == qByUpperId && v.EntityKind == "Quest");
            Assert.Contains(impact.VerifiedIds, v => v.Id == qByRawOnly && v.EntityKind == "Quest");
            Assert.Contains(impact.VerifiedIds, v => v.Id == qAddedAfterOnly && v.EntityKind == "Quest");

            var removedAlert = Assert.Single(impact.Alerts, a => a.Kind == ImpactAlertKind.Removed);
            Assert.Equal(qRemovedBeforeOnly.Value, removedAlert.Target);
            Assert.Equal(10, Assert.Single(removedAlert.Provenance).Line);

            var modifiedAlert = Assert.Single(impact.Alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == qByLocaleKey.Value);
            Assert.Equal(6, Assert.Single(modifiedAlert.Provenance).Line);

            var rebindAlert = Assert.Single(impact.Alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == "QuestTpl.REPLACED_STORYLINE");
            Assert.Equal("SymbolicReference", rebindAlert.EntityKind);
            Assert.Equal("Replaced Storyline", rebindAlert.DisplayName);
            Assert.Equal(13, Assert.Single(rebindAlert.Provenance).Line);
            Assert.Contains(rebindAlert.Details, d => d.Contains($"{qCrossVerOld.Value} -> {qCrossVerNew.Value}", StringComparison.Ordinal));
            Assert.Contains(rebindAlert.Details, d => d.Contains("was removed in after snapshot", StringComparison.Ordinal));
            Assert.Contains(rebindAlert.Details, d => d.Contains("was newly added in after snapshot", StringComparison.Ordinal));

            // 7 resolved (6 direct + 1 rebound), 2 unresolved (SHARED_CONFLICT, NO_SUCH_QUEST_ANYWHERE), 1 ignored (MUTED_DELIVERY)
            Assert.Contains("Resolved 7 symbolic SPT reference(s) against snapshots (QuestTpl: 7).", impact.ResolvedSymbolicSummary, StringComparison.Ordinal);
            Assert.Contains("7 auto-resolved; 2 unresolved: QuestTpl: 2", impact.SymbolicReferenceHint, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(modRoot))
            {
                Directory.Delete(modRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void SymbolicSnapshotResolver_Resolves_CategoryGated_ItemTpl_With_LongestPrefix_Money_ShortName_Fallbacks_And_Fails_Closed_On_Homonyms_And_Nodes()
    {
        using var builder = new TestSptDataBuilder();
        var baseSnap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());
        using var emptyPropsDoc = JsonDocument.Parse("{}");
        var emptyProps = emptyPropsDoc.RootElement.Clone();

        ItemTemplate MakeNode(MongoId id, string name, MongoId parentId) =>
            new(id, name, parentId, "Node", null, null, null, null, null, null, null, null, [], emptyProps);

        ItemTemplate MakeItem(MongoId id, string name, MongoId parentId, int width = 1) =>
            new(id, name, parentId, "Item", null, width, 1, false, null, null, true, true, [], emptyProps);

        var moneyNodeId = FakeId(0x9501);
        var barterNodeId = FakeId(0x9502);
        var batteryNodeId = FakeId(0x9503);
        var medKitNodeId = FakeId(0x9504);
        var throwWeapNodeId = FakeId(0x9505);
        var questItemNodeId = FakeId(0x9506);

        var roubleSingularId = FakeId(0x9511);
        var dollarPluralId = FakeId(0x9512);
        var goldCoinAId = FakeId(0x9513);
        var goldCoinBId = FakeId(0x9514);
        var aaBatteryId = FakeId(0x9515);
        var homonymBarterId = FakeId(0x9516);
        var homonymMedKitId = FakeId(0x9517);
        var dupCompAId = FakeId(0x9518);
        var dupCompBId = FakeId(0x9519);
        var nonMoneySingularId = FakeId(0x951a);
        var fallbackShortCollisionId = FakeId(0x951b);
        var fallbackRawCollisionId = FakeId(0x951c);
        var fakeCategoryItemRootId = FakeId(0x951d);
        var childUnderFakeItemRootId = FakeId(0x951e);
        var grenadeRemovedId = FakeId(0x951f);
        var questDocIgnoredId = FakeId(0x9520);

        var itemsBefore = new SortedDictionary<MongoId, ItemTemplate>(baseSnap.Items.ToDictionary())
        {
            [moneyNodeId] = MakeNode(moneyNodeId, "Money", TestSptDataBuilder.RootNodeId),
            [barterNodeId] = MakeNode(barterNodeId, "BarterItem", TestSptDataBuilder.RootNodeId),
            [batteryNodeId] = MakeNode(batteryNodeId, "Battery", barterNodeId),
            [medKitNodeId] = MakeNode(medKitNodeId, "MedKit", TestSptDataBuilder.RootNodeId),
            [throwWeapNodeId] = MakeNode(throwWeapNodeId, "ThrowWeap", TestSptDataBuilder.RootNodeId),
            [questItemNodeId] = MakeNode(questItemNodeId, "QuestItem", TestSptDataBuilder.RootNodeId),

            [roubleSingularId] = MakeItem(roubleSingularId, "item_money_rub", moneyNodeId),
            [dollarPluralId] = MakeItem(dollarPluralId, "item_money_usd", moneyNodeId),
            [goldCoinAId] = MakeItem(goldCoinAId, "item_money_gold_1", moneyNodeId),
            [goldCoinBId] = MakeItem(goldCoinBId, "item_money_gold_2", moneyNodeId),
            [aaBatteryId] = MakeItem(aaBatteryId, "barter_elec_aa", batteryNodeId),
            [homonymBarterId] = MakeItem(homonymBarterId, "barter_proto", barterNodeId),
            [homonymMedKitId] = MakeItem(homonymMedKitId, "medkit_proto", medKitNodeId),
            [dupCompAId] = MakeItem(dupCompAId, "barter_dup_1", batteryNodeId),
            [dupCompBId] = MakeItem(dupCompBId, "barter_dup_2", barterNodeId),
            [nonMoneySingularId] = MakeItem(nonMoneySingularId, "barter_tool_01", barterNodeId),
            [fallbackShortCollisionId] = MakeItem(fallbackShortCollisionId, "barter_misc_a", barterNodeId),
            [fallbackRawCollisionId] = MakeItem(fallbackRawCollisionId, "shared_code", barterNodeId),
            [fakeCategoryItemRootId] = MakeItem(fakeCategoryItemRootId, "FakeCategory", TestSptDataBuilder.RootNodeId),
            [childUnderFakeItemRootId] = MakeItem(childUnderFakeItemRootId, "fake_leaf", fakeCategoryItemRootId),
            [grenadeRemovedId] = MakeItem(grenadeRemovedId, "weapon_rgd5", throwWeapNodeId),
            [questDocIgnoredId] = MakeItem(questDocIgnoredId, "quest_folder", questItemNodeId),
        };

        var itemsAfter = new SortedDictionary<MongoId, ItemTemplate>(itemsBefore)
        {
            [homonymBarterId] = MakeItem(homonymBarterId, "barter_proto", barterNodeId, width: 2),
        };
        itemsAfter.Remove(grenadeRemovedId);

        var locales = new Dictionary<string, string>(baseSnap.Locales, StringComparer.Ordinal)
        {
            [$"{roubleSingularId} Name"] = "Rouble",
            [$"{dollarPluralId} Name"] = "Dollars",
            [$"{goldCoinAId} Name"] = "Gold Coins",
            [$"{goldCoinAId} ShortName"] = "GOLD_COIN", // Must NOT rescue >=2 Money singular/plural collision!
            [$"{goldCoinBId} Name"] = "Gold Coins",
            [$"{aaBatteryId} Name"] = "AA Battery",
            [$"{homonymBarterId} Name"] = "Shared Prototype",
            [$"{homonymMedKitId} Name"] = "Shared Prototype",
            [$"{dupCompAId} Name"] = "Dup Component",
            [$"{dupCompAId} ShortName"] = "Dup Component", // Must NOT rescue >=2 "<id> Name" collision!
            [$"{dupCompBId} Name"] = "Dup Component",
            [$"{nonMoneySingularId} Name"] = "Wrench",
            [$"{nonMoneySingularId} ShortName"] = "Wrn",
            [$"{fallbackShortCollisionId} Name"] = "Unrelated Display A",
            [$"{fallbackShortCollisionId} ShortName"] = "SHARED_CODE",
            [$"{fallbackRawCollisionId} Name"] = "Unrelated Display B",
            [$"{fakeCategoryItemRootId} Name"] = "FakeCategory",
            [$"{childUnderFakeItemRootId} Name"] = "Target Leaf",
            [$"{grenadeRemovedId} Name"] = "RGD-5 hand grenade",
            [$"{questDocIgnoredId} Name"] = "Secret Folder",
        };

        var before = baseSnap with { Items = itemsBefore, Locales = locales };
        var after = baseSnap with { Items = itemsAfter, Locales = locales };

        var modRoot = Path.Combine(Path.GetTempPath(), $"spt_wave2_itemtpl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modRoot);
        try
        {
            File.WriteAllText(
                Path.Combine(modRoot, "ItemsMod.ts"),
                """
                export function checkItems() {
                    // 10 unique resolutions (including Money singular/plural, aliases, cross-category homonyms, ShortName/_name fallbacks, and before-only removed item)
                    _ = ItemTpl.KEY_MECHANICAL_DORM_ROOM_206_KEY;
                    _ = ItemTpl.KEY_DORM_ROOM_206;
                    _ = ItemTpl.KEY_DORM_206;
                    _ = ItemTpl.MONEY_ROUBLES;
                    _ = ItemTpl.MONEY_DOLLAR;
                    _ = ItemTpl.BARTER_AA_BATTERY;
                    _ = ItemTpl.BARTER_SHARED_PROTOTYPE;
                    _ = ItemTpl.MEDKIT_SHARED_PROTOTYPE;
                    _ = ItemTpl.COMPLETABLENOTENODE_CASSETTE_STORY_01;
                    _ = ItemTpl.GRENADE_RGD5_HAND;

                    // 1 ignored unique resolution (QUEST -> QuestItem)
                    _ = ItemTpl.QUEST_SECRET_FOLDER;

                    // 9 fail-closed unresolved references (intra-category collisions, Money stem collision, ShortName/_name collision, non-Money plural, Node exclusions, Item-as-category exclusion, root ITEM exclusion)
                    _ = ItemTpl.BARTER_DUP_COMPONENT;
                    _ = ItemTpl.MONEY_GOLD_COIN;
                    _ = ItemTpl.BARTER_SHARED_CODE;
                    _ = ItemTpl.BARTER_WRENCHES;
                    _ = ItemTpl.KEY_KEYS;
                    _ = ItemTpl.KEY_MECHANICAL_KEYS;
                    _ = ItemTpl.FAKE_CATEGORY_TARGET_LEAF;
                    _ = ItemTpl.ITEM_DORM_ROOM_206_KEY;
                    _ = ItemTpl.BARTER_NO_SUCH_ITEM;
                }
                """,
                new UTF8Encoding(false));

            var profile = new WatchProfile(
                SchemaVersion: 2,
                ScanDirs: [modRoot],
                ExcludeDirs: null,
                WatchedParents: [],
                WatchedIds: [],
                WatchedProps: [],
                WatchedConfigs: [],
                IgnoredIds: [questDocIgnoredId.Value, dupCompAId.Value]);

            // Direct SymbolicSnapshotResolver.Resolve WITHOUT passing combinedHierarchy proves self-contained lazy hierarchy construction
            var scan = ModDirectoryScanner.ScanDirectories([modRoot]);
            var directRes = SymbolicSnapshotResolver.Resolve(scan, before, after, profile);

            // KEY_MECHANICAL_DORM_ROOM_206_KEY, KEY_DORM_ROOM_206, and KEY_DORM_206 all resolve to Dorm206KeyId (3 provenance lines on 1 distinct MongoId -> 8 distinct MongoIds total!)
            Assert.Equal(8, directRes.ResolvedEntityProvenance.Count);
            Assert.Equal([3, 4, 5], directRes.ResolvedEntityProvenance[TestSptDataBuilder.Dorm206KeyId].Select(static p => p.Line!.Value).ToArray());
            Assert.Contains(roubleSingularId, directRes.ResolvedEntityProvenance.Keys);
            Assert.Contains(dollarPluralId, directRes.ResolvedEntityProvenance.Keys);
            Assert.Contains(aaBatteryId, directRes.ResolvedEntityProvenance.Keys);
            Assert.Contains(homonymBarterId, directRes.ResolvedEntityProvenance.Keys);
            Assert.Contains(homonymMedKitId, directRes.ResolvedEntityProvenance.Keys);
            Assert.Contains(TestSptDataBuilder.EncryptedCassetteItemId, directRes.ResolvedEntityProvenance.Keys);
            Assert.Contains(grenadeRemovedId, directRes.ResolvedEntityProvenance.Keys);

            // Excluded: ignored item, colliding items, Node templates, non-Money plural, Item-as-category child
            Assert.DoesNotContain(questDocIgnoredId, directRes.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(dupCompAId, directRes.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(dupCompBId, directRes.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(goldCoinAId, directRes.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(goldCoinBId, directRes.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(fallbackShortCollisionId, directRes.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(fallbackRawCollisionId, directRes.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(nonMoneySingularId, directRes.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(TestSptDataBuilder.KeyNodeId, directRes.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(TestSptDataBuilder.MechKeyNodeId, directRes.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(childUnderFakeItemRootId, directRes.ResolvedEntityProvenance.Keys);

            var report = SptDiffEngine.Diff(before, after, new DiffOptions
            {
                WatchProfile = profile,
                ImpactOnly = true,
            });
            var impact = report.Impact!;

            Assert.Equal(8, impact.DistinctReferencedIdCount);
            Assert.Equal(7, impact.VerifiedIdCount); // 7 present in after + 1 removed grenade
            Assert.Contains(impact.Alerts, a => a.Kind == ImpactAlertKind.Removed && a.Target == grenadeRemovedId.Value);
            Assert.Contains(impact.Alerts, a => a.Kind == ImpactAlertKind.Modified && a.Target == homonymBarterId.Value);
            Assert.DoesNotContain(impact.Alerts, a => a.Target == homonymMedKitId.Value); // MedKit homonym untouched!

            Assert.Contains("Resolved 10 symbolic SPT reference(s) against snapshots (ItemTpl: 10).", impact.ResolvedSymbolicSummary, StringComparison.Ordinal);
            Assert.Contains("10 auto-resolved; 9 unresolved: ItemTpl: 9", impact.SymbolicReferenceHint, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(modRoot))
            {
                Directory.Delete(modRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void SymbolicSnapshotResolver_Resolves_Spt50_Traders_With_And_Without_Locales_Avoiding_TraderStory_Collision()
    {
        var modRoot = Path.Combine(Path.GetTempPath(), $"spt_sym_traders50_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modRoot);
        try
        {
            var srcPath = Path.Combine(modRoot, "Mod.cs");
            File.WriteAllText(
                srcPath,
                """
                using SPTarkov.Server.Core.Models.Enums;

                namespace TestMod;

                public static class TraderRefs
                {
                    public static void Touch()
                    {
                        _ = Traders.STORYLINE;
                        _ = Traders.KERMAN;
                        _ = Traders.VOEVODA;
                        _ = Traders.TARAN;
                        _ = Traders.RADIO_STATION;
                        _ = Traders.SCIENTIST;
                        _ = Traders.WipeOnly;
                        _ = Traders.NoAssortRefresh;
                    }
                }
                """,
                new UTF8Encoding(false));

            var scan = ModDirectoryScanner.ScanDirectories([modRoot]);
            Assert.Equal(6, scan.SymbolicEnumCounts["Traders"]);
            Assert.DoesNotContain(scan.SymbolicReferences, r => r.Member is "WipeOnly" or "NoAssortRefresh");

            using var builder = new TestSptDataBuilder();
            var baseSnap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());

            var storylineId = FakeId(0x9101);
            var traderStoryId = FakeId(0x9102);
            var kermanId = FakeId(0x9103);
            var voevodaId = FakeId(0x9104);
            var taranId = FakeId(0x9105);
            var radioId = FakeId(0x9106);
            var scientistId = FakeId(0x9107);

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

            var traders = new SortedDictionary<MongoId, TraderEntry>(baseSnap.Traders.ToDictionary())
            {
                [storylineId] = MakeTrader(storylineId, "trader_player"),
                [traderStoryId] = MakeTrader(traderStoryId, "trader_story"),
                [kermanId] = MakeTrader(kermanId, "trader_kerman"),
                [voevodaId] = MakeTrader(voevodaId, "trader_voevoda"),
                [taranId] = MakeTrader(taranId, "taran"),
                [radioId] = MakeTrader(radioId, "trader_radio"),
                [scientistId] = MakeTrader(scientistId, "trader_scientist"),
            };

            // 1. With full English locales (STORYLINE seeded to trader_player, trader_story also present)
            var fullLocales = new Dictionary<string, string>(baseSnap.Locales, StringComparer.Ordinal)
            {
                [$"{storylineId} Nickname"] = "trader_player",
                [$"{traderStoryId} Nickname"] = "trader_story",
                [$"{kermanId} Nickname"] = "Mr. Kerman",
                [$"{voevodaId} Nickname"] = "Voevoda",
                [$"{taranId} Nickname"] = "Taran",
                [$"{radioId} Nickname"] = "Radio station",
                [$"{scientistId} Nickname"] = "Survivor",
            };

            var snapWithLocales = baseSnap with { Traders = traders, Locales = fullLocales };
            var resWithLocales = SymbolicSnapshotResolver.Resolve(scan, snapWithLocales, snapWithLocales, profile: null);

            Assert.Equal(6, resWithLocales.ResolvedEntityProvenance.Count);
            Assert.Contains(storylineId, resWithLocales.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(traderStoryId, resWithLocales.ResolvedEntityProvenance.Keys);
            Assert.Contains(kermanId, resWithLocales.ResolvedEntityProvenance.Keys);
            Assert.Contains(voevodaId, resWithLocales.ResolvedEntityProvenance.Keys);
            Assert.Contains(taranId, resWithLocales.ResolvedEntityProvenance.Keys);
            Assert.Contains(radioId, resWithLocales.ResolvedEntityProvenance.Keys);
            Assert.Contains(scientistId, resWithLocales.ResolvedEntityProvenance.Keys);
            Assert.Null(resWithLocales.UnresolvedSymbolicHint);

            // 2. Without en.json locales (base.nickname fallback only)
            var snapNoLocales = baseSnap with
            {
                Traders = traders,
                Locales = new Dictionary<string, string>(StringComparer.Ordinal),
            };
            var resNoLocales = SymbolicSnapshotResolver.Resolve(scan, snapNoLocales, snapNoLocales, profile: null);

            Assert.Equal(6, resNoLocales.ResolvedEntityProvenance.Count);
            Assert.Contains(storylineId, resNoLocales.ResolvedEntityProvenance.Keys);
            Assert.DoesNotContain(traderStoryId, resNoLocales.ResolvedEntityProvenance.Keys);
            Assert.Contains(kermanId, resNoLocales.ResolvedEntityProvenance.Keys);
            Assert.Contains(voevodaId, resNoLocales.ResolvedEntityProvenance.Keys);
            Assert.Contains(taranId, resNoLocales.ResolvedEntityProvenance.Keys);
            Assert.Contains(radioId, resNoLocales.ResolvedEntityProvenance.Keys);
            Assert.Contains(scientistId, resNoLocales.ResolvedEntityProvenance.Keys);
            Assert.Null(resNoLocales.UnresolvedSymbolicHint);
        }
        finally
        {
            if (Directory.Exists(modRoot))
            {
                Directory.Delete(modRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void ImpactAnalyzer_Indexes_QuestVariables_From_GlobalVariable_Conditions_And_Rewards_And_Renders_QuestVariable_Label()
    {
        var modRoot = Path.Combine(Path.GetTempPath(), $"spt_quest_vars_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modRoot);
        try
        {
            using var builder = new TestSptDataBuilder();
            var baseSnap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());
            var debut = baseSnap.Quests[TestSptDataBuilder.QuestDebutId];

            var topCondVarId = FakeId(0x9201);
            var nestedCondVarId = FakeId(0x9202);
            var visCondVarId = FakeId(0x9205);
            var rewardVarId = FakeId(0x9203);
            var removedVarId = FakeId(0x9204);
            var condAId = FakeId(0x9210);
            var condBId = FakeId(0x9211);
            var condNestedId = FakeId(0x9212);
            var condVisId = FakeId(0x9214);
            var condRemovedId = FakeId(0x9213);

            using var emptyObj = JsonDocument.Parse("{}");
            var emptyExtra = emptyObj.RootElement.Clone();

            var topCond = new QuestCondition(
                condAId.Value,
                "GlobalVariableValue",
                [topCondVarId.Value],
                1,
                ">=",
                null,
                [],
                [],
                emptyExtra);
            var nestedLeaf = new QuestCondition(
                condNestedId.Value,
                "GlobalVariableValue",
                [nestedCondVarId.Value],
                1,
                "==",
                null,
                [],
                [],
                emptyExtra);
            var visLeaf = new QuestCondition(
                condVisId.Value,
                "GlobalVariableValue",
                [visCondVarId.Value],
                1,
                "==",
                null,
                [],
                [],
                emptyExtra);
            var counterHost = new QuestCondition(
                condBId.Value,
                "CounterCreator",
                [],
                1,
                ">=",
                null,
                [nestedLeaf],
                [visLeaf],
                emptyExtra);
            var removedCond = new QuestCondition(
                condRemovedId.Value,
                "GlobalVariableValue",
                [removedVarId.Value],
                1,
                ">=",
                null,
                [],
                [],
                emptyExtra);
            var rewardVar = new QuestReward(
                "GlobalVariable",
                rewardVarId.Value,
                null,
                null,
                null,
                null,
                1,
                null,
                false,
                false,
                null,
                null,
                null,
                []);

            var beforeQuest = debut with
            {
                Conditions = debut.Conditions with
                {
                    AvailableForStart = [.. debut.Conditions.AvailableForStart, topCond, counterHost],
                    AutoStart = [removedCond],
                },
                Rewards = debut.Rewards with
                {
                    Success = [.. debut.Rewards.Success, rewardVar],
                },
            };
            var afterQuest = beforeQuest with
            {
                Conditions = beforeQuest.Conditions with
                {
                    AutoStart = [],
                },
            };

            // Keep removedVarId inside an after config entry to prove IsEntityPresentInDomain still fires Removed for QuestVariable.
            using var afterConfigDoc = JsonDocument.Parse($$"""{ "legacyVar": "{{removedVarId}}" }""");
            var afterConfigs = new SortedDictionary<string, JsonElement>(baseSnap.Configs.ToDictionary(), StringComparer.Ordinal)
            {
                ["quest.json"] = afterConfigDoc.RootElement.Clone(),
            };

            var beforeSnap = baseSnap with
            {
                Quests = new SortedDictionary<MongoId, QuestEntry>(baseSnap.Quests.ToDictionary())
                {
                    [debut.Id] = beforeQuest,
                },
            };
            var afterSnap = baseSnap with
            {
                Quests = new SortedDictionary<MongoId, QuestEntry>(baseSnap.Quests.ToDictionary())
                {
                    [debut.Id] = afterQuest,
                },
                Configs = afterConfigs,
            };

            Assert.True(ImpactAnalyzer.ContainsSnapshotCatalogId(beforeSnap, topCondVarId));
            Assert.True(ImpactAnalyzer.ContainsSnapshotCatalogId(beforeSnap, nestedCondVarId));
            Assert.True(ImpactAnalyzer.ContainsSnapshotCatalogId(beforeSnap, visCondVarId));
            Assert.True(ImpactAnalyzer.ContainsSnapshotCatalogId(beforeSnap, rewardVarId));
            Assert.True(ImpactAnalyzer.ContainsSnapshotCatalogId(beforeSnap, removedVarId));
            Assert.False(ImpactAnalyzer.ContainsSnapshotCatalogId(afterSnap with { Configs = baseSnap.Configs }, removedVarId));

            File.WriteAllText(
                Path.Combine(modRoot, "vars.json"),
                $$"""
                {
                  "top": "{{topCondVarId}}",
                  "nested": "{{nestedCondVarId}}",
                  "vis": "{{visCondVarId}}",
                  "reward": "{{rewardVarId}}",
                  "removed": "{{removedVarId}}"
                }
                """,
                new UTF8Encoding(false));

            var report = SptDiffEngine.Diff(beforeSnap, afterSnap, new DiffOptions
            {
                ScanDirs = [modRoot],
                ImpactOnly = true,
            });
            var impact = report.Impact!;

            Assert.Equal(5, impact.DistinctReferencedIdCount);
            Assert.Equal(4, impact.VerifiedIdCount);
            Assert.DoesNotContain(impact.Alerts, a => a.Kind == ImpactAlertKind.BrokenId);
            Assert.DoesNotContain(impact.Alerts, a => a.Kind == ImpactAlertKind.Modified);

            var removedAlert = Assert.Single(impact.Alerts, a => a.Kind == ImpactAlertKind.Removed);
            Assert.Equal(removedVarId.Value, removedAlert.Target);
            Assert.Equal("QuestVariable", removedAlert.EntityKind);

            Assert.All(impact.VerifiedIds, v => Assert.Equal("QuestVariable", v.EntityKind));
            Assert.Contains(impact.VerifiedIds, v => v.Id == topCondVarId);
            Assert.Contains(impact.VerifiedIds, v => v.Id == nestedCondVarId);
            Assert.Contains(impact.VerifiedIds, v => v.Id == visCondVarId);
            Assert.Contains(impact.VerifiedIds, v => v.Id == rewardVarId);

            var md = MarkdownDiffRenderer.Render(report, fullMarkdown: true);
            Assert.Contains("Quest Variable", md, StringComparison.Ordinal);

            var sarif = SarifDiffRenderer.Render(report, modRoot);
            Assert.Contains("Quest Variable", sarif, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(modRoot))
            {
                Directory.Delete(modRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void SymbolicSnapshotResolver_Detects_QuestTpl_And_ItemTpl_Silent_Rebinds_Across_Snapshots_And_Renders_All_Formats()
    {
        using var builder = new TestSptDataBuilder();
        var baseSnap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());
        var templateQuest = baseSnap.Quests[TestSptDataBuilder.QuestDebutId];
        using var emptyPropsDoc = JsonDocument.Parse("{}");
        var emptyProps = emptyPropsDoc.RootElement.Clone();

        QuestEntry MakeQuest(MongoId id, string rawName) =>
            templateQuest with
            {
                Id = id,
                NameLocaleKey = $"{id.Value} name",
                RawQuestName = rawName,
                Conditions = new QuestConditions([], [], [], []),
                Rewards = new QuestRewards([], [], []),
            };

        ItemTemplate MakeNode(MongoId id, string name, MongoId parentId) =>
            new(id, name, parentId, "Node", null, null, null, null, null, null, null, null, [], emptyProps);

        ItemTemplate MakeItem(MongoId id, string name, MongoId parentId) =>
            new(id, name, parentId, "Item", null, 1, 1, false, null, null, true, true, [], emptyProps);

        // Rotated quests (both IDs exist in both snapshots, like SPT 5.0 Punisher/Sew It Good/Tarkov Shooter)
        var qPunisher1Old = FakeId(0x9701);
        var qPunisher1New = FakeId(0x9702);
        var qIgnoredRebindOld = FakeId(0x9703);
        var qIgnoredRebindNew = FakeId(0x9704);
        var qPartialIgnoreOld = FakeId(0x9705);
        var qPartialIgnoreNew = FakeId(0x9706);

        // Item rebinds: (1) old renamed + new added, (2) swapped names, (3) cross-tier guards (unique & ambiguous fallback), (4) intra-snapshot ambiguity guard
        var stockNodeId = FakeId(0x9710);
        var barterNodeId = FakeId(0x9711);

        var stockOldId = FakeId(0x9721);
        var stockNewId = FakeId(0x9722);
        var posterAId = FakeId(0x9723);
        var posterBId = FakeId(0x9724);
        var crossTierRemovedEnId = FakeId(0x9725);
        var crossTierUnrelatedShortId = FakeId(0x9726);
        var ambigAfterId1 = FakeId(0x9727);
        var ambigAfterId2 = FakeId(0x9728);
        var crossTierAmbigBeforeRemovedEnId = FakeId(0x9729);
        var crossTierAmbigShortAId = FakeId(0x972a);
        var crossTierAmbigShortBId = FakeId(0x972b);
        var crossTierReverseAddedEnId = FakeId(0x972c);
        var crossTierReverseShortAId = FakeId(0x972d);
        var crossTierReverseShortBId = FakeId(0x972e);

        var questsBefore = new SortedDictionary<MongoId, QuestEntry>(baseSnap.Quests.ToDictionary())
        {
            [qPunisher1Old] = MakeQuest(qPunisher1Old, "Punisher_1_Old"),
            [qPunisher1New] = MakeQuest(qPunisher1New, "Punisher_2_Old"),
            [qIgnoredRebindOld] = MakeQuest(qIgnoredRebindOld, "Ignored_Old"),
            [qPartialIgnoreOld] = MakeQuest(qPartialIgnoreOld, "Partial_Old"),
        };
        var questsAfter = new SortedDictionary<MongoId, QuestEntry>(baseSnap.Quests.ToDictionary())
        {
            [qPunisher1Old] = MakeQuest(qPunisher1Old, "Punisher_2_New"),
            [qPunisher1New] = MakeQuest(qPunisher1New, "Punisher_1_New"),
            [qIgnoredRebindNew] = MakeQuest(qIgnoredRebindNew, "Ignored_New"),
            [qPartialIgnoreNew] = MakeQuest(qPartialIgnoreNew, "Partial_New"),
        };

        var itemsBefore = new SortedDictionary<MongoId, ItemTemplate>(baseSnap.Items.ToDictionary())
        {
            [stockNodeId] = MakeNode(stockNodeId, "Stock", TestSptDataBuilder.RootNodeId),
            [barterNodeId] = MakeNode(barterNodeId, "BarterItem", TestSptDataBuilder.RootNodeId),
            [stockOldId] = MakeItem(stockOldId, "stock_ar15_colt_stock_tube_A2", stockNodeId),
            [posterAId] = MakeItem(posterAId, "poster_a", barterNodeId),
            [posterBId] = MakeItem(posterBId, "poster_b", barterNodeId),
            [crossTierRemovedEnId] = MakeItem(crossTierRemovedEnId, "barter_widget_old", barterNodeId),
            [crossTierUnrelatedShortId] = MakeItem(crossTierUnrelatedShortId, "barter_other_item", barterNodeId),
            [ambigAfterId1] = MakeItem(ambigAfterId1, "barter_ambig_1", barterNodeId),
            [crossTierAmbigBeforeRemovedEnId] = MakeItem(crossTierAmbigBeforeRemovedEnId, "barter_coil_old", barterNodeId),
            [crossTierAmbigShortAId] = MakeItem(crossTierAmbigShortAId, "barter_coil_dup_a", barterNodeId),
            [crossTierAmbigShortBId] = MakeItem(crossTierAmbigShortBId, "barter_coil_dup_b", barterNodeId),
            [crossTierReverseShortAId] = MakeItem(crossTierReverseShortAId, "barter_prism_dup_a", barterNodeId),
            [crossTierReverseShortBId] = MakeItem(crossTierReverseShortBId, "barter_prism_dup_b", barterNodeId),
        };
        var itemsAfter = new SortedDictionary<MongoId, ItemTemplate>(baseSnap.Items.ToDictionary())
        {
            [stockNodeId] = MakeNode(stockNodeId, "Stock", TestSptDataBuilder.RootNodeId),
            [barterNodeId] = MakeNode(barterNodeId, "BarterItem", TestSptDataBuilder.RootNodeId),
            [stockOldId] = MakeItem(stockOldId, "stock_ar15_magpul_enhanced", stockNodeId),
            [stockNewId] = MakeItem(stockNewId, "stock_ar15_colt_a2_tube", stockNodeId),
            [posterAId] = MakeItem(posterAId, "poster_a", barterNodeId),
            [posterBId] = MakeItem(posterBId, "poster_b", barterNodeId),
            [crossTierUnrelatedShortId] = MakeItem(crossTierUnrelatedShortId, "barter_other_item", barterNodeId),
            [ambigAfterId1] = MakeItem(ambigAfterId1, "barter_ambig_1", barterNodeId),
            [ambigAfterId2] = MakeItem(ambigAfterId2, "barter_ambig_2", barterNodeId),
            [crossTierAmbigShortAId] = MakeItem(crossTierAmbigShortAId, "barter_coil_dup_a", barterNodeId),
            [crossTierAmbigShortBId] = MakeItem(crossTierAmbigShortBId, "barter_coil_dup_b", barterNodeId),
            [crossTierReverseAddedEnId] = MakeItem(crossTierReverseAddedEnId, "barter_prism_new", barterNodeId),
            [crossTierReverseShortAId] = MakeItem(crossTierReverseShortAId, "barter_prism_dup_a", barterNodeId),
            [crossTierReverseShortBId] = MakeItem(crossTierReverseShortBId, "barter_prism_dup_b", barterNodeId),
        };

        var localesBefore = new Dictionary<string, string>(baseSnap.Locales, StringComparer.Ordinal)
        {
            [$"{qPunisher1Old} name"] = "The Punisher - Part 1",
            [$"{qPunisher1New} name"] = "The Punisher - Part 2",
            [$"{qIgnoredRebindOld} name"] = "Ignored Rebind Quest",
            [$"{qPartialIgnoreOld} name"] = "Partial Ignore Quest",
            [$"{stockOldId} Name"] = "AR-15 Colt A2 buffer tube",
            [$"{posterAId} Name"] = "Bison vs Undertaker poster",
            [$"{posterBId} Name"] = "Arena poster",
            [$"{crossTierRemovedEnId} Name"] = "Copper Fuse",
            [$"{crossTierUnrelatedShortId} Name"] = "Unrelated Capacitor",
            [$"{crossTierUnrelatedShortId} ShortName"] = "Copper Fuse",
            [$"{ambigAfterId1} Name"] = "Duplicate Relay",
            [$"{crossTierAmbigBeforeRemovedEnId} Name"] = "Tesla Coil",
            [$"{crossTierAmbigShortAId} Name"] = "Unrelated Coil A",
            [$"{crossTierAmbigShortAId} ShortName"] = "Tesla Coil",
            [$"{crossTierAmbigShortBId} Name"] = "Unrelated Coil B",
            [$"{crossTierAmbigShortBId} ShortName"] = "Tesla Coil",
            [$"{crossTierReverseShortAId} Name"] = "Unrelated Prism A",
            [$"{crossTierReverseShortAId} ShortName"] = "Quartz Prism",
            [$"{crossTierReverseShortBId} Name"] = "Unrelated Prism B",
            [$"{crossTierReverseShortBId} ShortName"] = "Quartz Prism",
        };
        var localesAfter = new Dictionary<string, string>(baseSnap.Locales, StringComparer.Ordinal)
        {
            [$"{qPunisher1Old} name"] = "The Punisher - Part 2",
            [$"{qPunisher1New} name"] = "The Punisher - Part 1",
            [$"{qIgnoredRebindNew} name"] = "Ignored Rebind Quest",
            [$"{qPartialIgnoreNew} name"] = "Partial Ignore Quest",
            [$"{stockOldId} Name"] = "AR-15 Magpul Enhanced Receiver Extension",
            [$"{stockNewId} Name"] = "AR-15 Colt A2 buffer tube",
            [$"{posterAId} Name"] = "Arena poster",
            [$"{posterBId} Name"] = "Bison vs Undertaker poster",
            [$"{crossTierUnrelatedShortId} Name"] = "Unrelated Capacitor",
            [$"{crossTierUnrelatedShortId} ShortName"] = "Copper Fuse",
            [$"{ambigAfterId1} Name"] = "Duplicate Relay",
            [$"{ambigAfterId2} Name"] = "Duplicate Relay",
            [$"{crossTierAmbigShortAId} Name"] = "Unrelated Coil A",
            [$"{crossTierAmbigShortAId} ShortName"] = "Tesla Coil",
            [$"{crossTierAmbigShortBId} Name"] = "Unrelated Coil B",
            [$"{crossTierAmbigShortBId} ShortName"] = "Tesla Coil",
            [$"{crossTierReverseAddedEnId} Name"] = "Quartz Prism",
            [$"{crossTierReverseShortAId} Name"] = "Unrelated Prism A",
            [$"{crossTierReverseShortAId} ShortName"] = "Quartz Prism",
            [$"{crossTierReverseShortBId} Name"] = "Unrelated Prism B",
            [$"{crossTierReverseShortBId} ShortName"] = "Quartz Prism",
        };

        // Keep qPartialIgnoreOld inside an after config blacklist to verify domain-presence check still reports it removed.
        using var lingeringCfgDoc = JsonDocument.Parse($$"""{ "legacyQuestBlacklist": ["{{qPartialIgnoreOld.Value}}"] }""");
        var configsAfter = new SortedDictionary<string, JsonElement>(baseSnap.Configs.ToDictionary(), StringComparer.Ordinal)
        {
            ["quest.json"] = lingeringCfgDoc.RootElement.Clone(),
        };

        var before = baseSnap with { Quests = questsBefore, Items = itemsBefore, Locales = localesBefore };
        var after = baseSnap with { Quests = questsAfter, Items = itemsAfter, Locales = localesAfter, Configs = configsAfter };

        var modRoot = Path.Combine(Path.GetTempPath(), $"spt_rebind_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(modRoot);
        try
        {
            File.WriteAllText(
                Path.Combine(modRoot, "PortingMod.cs"),
                """
                namespace RebindMod;
                public static class PortingMod
                {
                    public static void Run()
                    {
                        _ = QuestTpl.THE_PUNISHER_PART_1;
                        _ = QuestTpl.IGNORED_REBIND_QUEST;
                        _ = QuestTpl.PARTIAL_IGNORE_QUEST;
                        _ = ItemTpl.STOCK_AR15_COLT_A2_BUFFER_TUBE;
                        _ = ItemTpl.BARTER_BISON_VS_UNDERTAKER_POSTER;
                        _ = ItemTpl.BARTER_COPPER_FUSE;
                        _ = ItemTpl.BARTER_DUPLICATE_RELAY;
                        _ = ItemTpl.BARTER_TESLA_COIL;
                        _ = ItemTpl.BARTER_QUARTZ_PRISM;
                        _ = QuestTpl.THE_PUNISHER_PART_1;
                    }
                }
                """,
                new UTF8Encoding(false));

            var profile = new WatchProfile(
                SchemaVersion: 2,
                ScanDirs: [modRoot],
                ExcludeDirs: null,
                WatchedParents: [],
                WatchedIds: [],
                WatchedProps: [],
                WatchedConfigs: [],
                IgnoredIds: [qIgnoredRebindOld.Value, qIgnoredRebindNew.Value, qPartialIgnoreOld.Value]);

            var report = SptDiffEngine.Diff(before, after, new DiffOptions
            {
                WatchProfile = profile,
                ImpactOnly = true,
            });
            var impact = report.Impact!;

            // 1. Rotated quest IDs (both IDs still exist in both snapshots, multi-site provenance aggregated)
            var punisherAlert = Assert.Single(impact.Alerts, a => a.Target == "QuestTpl.THE_PUNISHER_PART_1");
            Assert.Equal(ImpactAlertKind.Modified, punisherAlert.Kind);
            Assert.Equal("SymbolicReference", punisherAlert.EntityKind);
            Assert.Equal("The Punisher - Part 1", punisherAlert.DisplayName);
            Assert.Equal([6, 15], punisherAlert.Provenance.Select(static p => p.Line!.Value).ToArray());
            Assert.Contains(punisherAlert.Details, d => d.Contains($"{qPunisher1Old.Value} -> {qPunisher1New.Value}", StringComparison.Ordinal));
            Assert.Contains(punisherAlert.Details, d => d.Contains("The Punisher - Part 2", StringComparison.Ordinal));

            // 2. Ignored rebind: both IDs ignored -> suppressed; only one ID ignored -> still alerts
            // and lingering config reference does not misreport removed quest ID as still existing in Config
            Assert.DoesNotContain(impact.Alerts, a => a.Target == "QuestTpl.IGNORED_REBIND_QUEST");
            var partialIgnoreAlert = Assert.Single(impact.Alerts, a => a.Target == "QuestTpl.PARTIAL_IGNORE_QUEST" && a.Kind == ImpactAlertKind.Modified);
            Assert.Contains(partialIgnoreAlert.Details, d => d.Contains("was removed in after snapshot.", StringComparison.Ordinal));
            Assert.DoesNotContain(partialIgnoreAlert.Details, d => d.Contains("(Config)", StringComparison.Ordinal));

            // 3. Item rebind: old renamed + new added (AR-15 Colt A2 buffer tube pattern)
            var stockAlert = Assert.Single(impact.Alerts, a => a.Target == "ItemTpl.STOCK_AR15_COLT_A2_BUFFER_TUBE");
            Assert.Equal(ImpactAlertKind.Modified, stockAlert.Kind);
            Assert.Equal("SymbolicReference", stockAlert.EntityKind);
            Assert.Equal("AR-15 Colt A2 buffer tube", stockAlert.DisplayName);
            Assert.Contains(stockAlert.Details, d => d.Contains($"{stockOldId.Value} -> {stockNewId.Value}", StringComparison.Ordinal));
            Assert.Contains(stockAlert.Details, d => d.Contains("AR-15 Magpul Enhanced Receiver Extension", StringComparison.Ordinal));
            Assert.Contains(stockAlert.Details, d => d.Contains("newly added in after snapshot", StringComparison.Ordinal));

            // 4. Item rebind: swapped names (Bison vs Undertaker poster pattern)
            var posterAlert = Assert.Single(impact.Alerts, a => a.Target == "ItemTpl.BARTER_BISON_VS_UNDERTAKER_POSTER");
            Assert.Equal(ImpactAlertKind.Modified, posterAlert.Kind);
            Assert.Contains(posterAlert.Details, d => d.Contains($"{posterAId.Value} -> {posterBId.Value}", StringComparison.Ordinal));
            Assert.Contains(posterAlert.Details, d => d.Contains("Arena poster", StringComparison.Ordinal));

            // 5. Cross-tier guards:
            //    - Unique(EnName) in before + Unique(Fallback) in after -> emits Removed on before ID (no false rebind)
            //    - Unique(EnName) in before + Ambiguous(Fallback) in after -> emits Removed on before ID (not dropped!)
            //    - Ambiguous(Fallback) in before + Unique(EnName) in after -> resolves cleanly to after ID (verified!)
            Assert.DoesNotContain(impact.Alerts, a => a.Target == "ItemTpl.BARTER_COPPER_FUSE");
            var removedCopper = Assert.Single(impact.Alerts, a => a.Kind == ImpactAlertKind.Removed && a.Target == crossTierRemovedEnId.Value);
            Assert.Equal(11, Assert.Single(removedCopper.Provenance).Line);

            Assert.DoesNotContain(impact.Alerts, a => a.Target == "ItemTpl.BARTER_TESLA_COIL");
            var removedTesla = Assert.Single(impact.Alerts, a => a.Kind == ImpactAlertKind.Removed && a.Target == crossTierAmbigBeforeRemovedEnId.Value);
            Assert.Equal(13, Assert.Single(removedTesla.Provenance).Line);

            Assert.DoesNotContain(impact.Alerts, a => a.Target == "ItemTpl.BARTER_QUARTZ_PRISM");
            Assert.Contains(impact.VerifiedIds, v => v.Id == crossTierReverseAddedEnId && v.Provenance.Any(static p => p.Line == 14));

            // 6. Intra-snapshot ambiguity guard: unique in before + >=2 in after MUST fail closed (no alert, counted unresolved)
            Assert.DoesNotContain(impact.Alerts, a => a.Target == "ItemTpl.BARTER_DUPLICATE_RELAY");
            Assert.DoesNotContain(impact.Alerts, a => a.Target == ambigAfterId1.Value || a.Target == ambigAfterId2.Value);
            Assert.Contains("1 unresolved: ItemTpl: 1", impact.SymbolicReferenceHint, StringComparison.Ordinal);

            // 7. Renderers + exit gating
            Assert.True(report.HasAlertsAtOrAbove(AlertFailThreshold.Review));

            var md = MarkdownDiffRenderer.Render(report, fullMarkdown: true);
            Assert.Contains("`QuestTpl.THE_PUNISHER_PART_1` - The Punisher - Part 1 (Symbolic Reference)", md, StringComparison.Ordinal);
            Assert.Contains("rebound symbolic constant", md, StringComparison.Ordinal);

            var sarif = SarifDiffRenderer.Render(report, modRoot);
            Assert.Contains("QuestTpl.THE_PUNISHER_PART_1", sarif, StringComparison.Ordinal);
            Assert.Contains("Symbolic Reference", sarif, StringComparison.Ordinal);

            var gh = GitHubAnnotationsDiffRenderer.Render(report, modRoot);
            Assert.Contains("::warning file=PortingMod.cs,line=6,title=SDD004 Modified%3A The Punisher - Part 1 (QuestTpl.THE_PUNISHER_PART_1)::", gh, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(modRoot))
            {
                Directory.Delete(modRoot, recursive: true);
            }
        }
    }
}
