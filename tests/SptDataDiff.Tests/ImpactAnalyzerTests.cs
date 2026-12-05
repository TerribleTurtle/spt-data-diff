using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Impact;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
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

        // Reject unsupported schemaVersion
        Assert.Throws<InvalidDataException>(() => WatchProfileLoader.Parse("""{ "schemaVersion": 2 }"""));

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
    public void ImpactAnalyzer_Rejects_InMemory_WatchProfile_With_Unsupported_SchemaVersion()
    {
        using var builder = new TestSptDataBuilder();
        var snap = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());

        var badProfile = new WatchProfile(
            SchemaVersion: 99,
            ScanDirs: [],
            ExcludeDirs: null,
            WatchedParents: [],
            WatchedIds: [],
            WatchedProps: [],
            WatchedConfigs: []);

        Assert.Throws<InvalidDataException>(() => SptDiffEngine.Diff(snap, snap, new DiffOptions
        {
            WatchProfile = badProfile,
        }));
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
}
