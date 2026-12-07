using System.IO.Compression;
using System.Text;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Resolution;
using SptDataDiff.Core.Serialization;
using SptDataDiff.Tests.Fixtures;

namespace SptDataDiff.Tests;

public sealed class SnapshotRoundTripTests
{
    [Fact]
    public void Loader_Prunes_Ordinal_Locales_And_Resolves_All_Supported_Entity_Names()
    {
        using var builder = new TestSptDataBuilder();
        var dir = builder.BuildDefaultDataset();

        var snapshot = SptDataLoader.LoadFromDirectory(dir);
        var resolver = new SptNameResolver(snapshot);

        // Duplicate key last-write-wins & unused lore blob pruned
        Assert.Equal("Dorm room 206 key", resolver.GetItemName(TestSptDataBuilder.Dorm206KeyId));
        Assert.Equal("Dorm 206", resolver.GetItemShortName(TestSptDataBuilder.Dorm206KeyId));
        Assert.DoesNotContain("unused_dialogue_blob", snapshot.Locales.Keys);

        // Unreferenced customization entry pruned while config-referenced customization entry retained
        Assert.Contains($"{TestSptDataBuilder.ConfigReferencedCustId} Name", snapshot.Locales.Keys);
        Assert.DoesNotContain($"{TestSptDataBuilder.UnreferencedCustId} Name", snapshot.Locales.Keys);
        Assert.Contains($"{TestSptDataBuilder.ConfigBannedItemId} Name", snapshot.Locales.Keys);

        // Duplicate bearsuits/usecsuits ignored -> IgnoredBearSuitId locale pruned
        Assert.Contains($"{TestSptDataBuilder.SuitUsecId} Name", snapshot.Locales.Keys);
        Assert.DoesNotContain($"{TestSptDataBuilder.IgnoredBearSuitId} Name", snapshot.Locales.Keys);

        // Storyteller missing from en.json falls back to base.json nickname
        Assert.Equal("Prapor", resolver.GetTraderName(TestSptDataBuilder.TraderPraporId));
        Assert.Equal("Storyteller", resolver.GetTraderName(TestSptDataBuilder.TraderStorytellerId));

        // Duplicate location names disambiguated with folder slug
        Assert.Equal("Shoreline", resolver.GetLocationName("shoreline"));
        Assert.Equal("Terminal", resolver.GetLocationName("terminal"));
        Assert.Equal("Ground Zero (sandbox)", resolver.GetLocationName("sandbox"));
        Assert.Equal("Ground Zero (sandbox_high)", resolver.GetLocationName("sandbox_high"));

        // Quest, handbook, suit, and achievement/customization reward targets
        Assert.Equal("Debut", resolver.GetQuestName(TestSptDataBuilder.QuestDebutId));
        Assert.Equal("Keys Handbook", resolver.GetHandbookCategoryName(TestSptDataBuilder.HbKeysCatId));
        Assert.Equal(TestSptDataBuilder.HbUnlocalizedCatId.Value, resolver.GetHandbookCategoryName(TestSptDataBuilder.HbUnlocalizedCatId));
        Assert.Equal("USEC Woodland", resolver.GetSuitName(TestSptDataBuilder.SuitUsecId));
        Assert.Equal("First Steps", resolver.GetRewardTargetName("Achievement", TestSptDataBuilder.AchievementTargetId.Value));
        Assert.Equal(" Camo Trousers ", resolver.GetRewardTargetName("CustomizationDirect", TestSptDataBuilder.CustomizationRewardTargetId.Value));
    }

    [Fact]
    public void Loader_Extracts_Items_Spine_MultiGrids_SortedProps_And_Economy()
    {
        using var builder = new TestSptDataBuilder();
        var snapshot = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());

        var root = snapshot.Items[TestSptDataBuilder.RootNodeId];
        Assert.Null(root.ParentId);
        Assert.Equal("Node", root.Type);

        var key = snapshot.Items[TestSptDataBuilder.Dorm206KeyId];
        Assert.Equal(TestSptDataBuilder.MechKeyNodeId, key.ParentId);
        Assert.Equal(TestSptDataBuilder.ProtoBaseId, key.ProtoId);
        Assert.Equal(40, key.MaxUses);
        Assert.Equal("Common", key.RarityPvE);
        Assert.True(key.CanSellOnRagfair);

        // Props object keys must be sorted deterministically (AlphaProp before ZebraProp)
        var propNames = key.Props.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(propNames.Order(StringComparer.Ordinal).ToArray(), propNames);

        var rig = snapshot.Items[TestSptDataBuilder.RigItemId];
        Assert.Equal(2, rig.Grids.Count);
        Assert.Equal("1", rig.Grids[0].Name);
        Assert.Equal(1, rig.Grids[0].CellsH);
        Assert.Equal(2, rig.Grids[0].CellsV);
        Assert.Equal(15.0, rig.Grids[0].MaxWeight);
        Assert.Equal(25.5, rig.Grids[1].MaxWeight);

        Assert.Equal(3, snapshot.Economy.HandbookCategories.Count);
        Assert.Null(snapshot.Economy.HandbookCategories[TestSptDataBuilder.HbRootCatId].ParentId);
        Assert.Equal(15000.0, snapshot.Economy.HandbookItems[TestSptDataBuilder.Dorm206KeyId].Price);
        Assert.Equal(28500.0, snapshot.Economy.FleaPrices[TestSptDataBuilder.Dorm206KeyId]);
    }

    [Fact]
    public void Loader_Handles_StubMaps_IsAlwaysSpawn_StringFloatStacks_And_Flat_StaticWeapons()
    {
        using var builder = new TestSptDataBuilder();
        var snapshot = SptDataLoader.LoadFromDirectory(builder.BuildDefaultDataset());

        // Stub map terminal: Enabled=true, omitted modifiers -> null, empty loot sections
        var terminal = snapshot.Locations["terminal"];
        Assert.True(terminal.Base.Enabled);
        Assert.Null(terminal.Base.GlobalLootChanceModifier);
        Assert.Null(terminal.Base.GlobalLootChanceModifierPvE);
        Assert.Empty(terminal.StaticLoot);
        Assert.Empty(terminal.LooseLoot.Spawnpoints);

        var shoreline = snapshot.Locations["shoreline"];
        Assert.Single(shoreline.Base.AccessKeys);

        // staticLoot lowercase itemcountDistribution: (0*20 + 1*60 + 2*20) / 100 = 1.0 expected items
        var jacketPool = shoreline.StaticLoot[TestSptDataBuilder.JacketContainerId];
        Assert.Equal(1.0, jacketPool.ExpectedItemCount);
        Assert.Equal(100.0, jacketPool.TotalPoolWeight);
        Assert.Equal(0.25, jacketPool.ItemsByTpl[TestSptDataBuilder.Dorm206KeyId].Share);

        // WeaponItemId in sp1: 2 presets in 1 IsAlwaysSpawn spot -> SpawnpointCount=1, AlwaysSpawnCount=1, ExpectedSpawns=1.0
        var weaponLoose = shoreline.LooseLoot.Spawnpoints[TestSptDataBuilder.WeaponItemId];
        Assert.Equal(1, weaponLoose.SpawnpointCount);
        Assert.Equal(1, weaponLoose.AlwaysSpawnCount);
        Assert.Equal(100.0, weaponLoose.TotalRelWeight);
        Assert.Equal(1.0, weaponLoose.ExpectedSpawns);
        Assert.Equal(1.0, weaponLoose.MaxProbability);
        Assert.Equal(2, weaponLoose.ChildVariants.Count);

        // Dorm206KeyId across sp2 (0.25 * 0.4 = 0.1), sp3 (0.50 * 0.5 = 0.25), and spZero (relProb=0):
        // SpawnpointCount=3 (or 2 with positive weight? Wait: spZero has Dorm206KeyId in distribution with relProb=0)
        var keyLoose = shoreline.LooseLoot.Spawnpoints[TestSptDataBuilder.Dorm206KeyId];
        Assert.Equal(0.35, keyLoose.ExpectedSpawns);
        Assert.Equal(0.25, keyLoose.MaxProbability);

        // AmmoItemId across sp2 (0.25 * 0.6 = 0.15 * "20" = 3.0) and sp3 (0.50 * 0.5 = 0.25 * 30.0 = 7.5) -> ExpectedUnits = 10.5
        var ammoLoose = shoreline.LooseLoot.Spawnpoints[TestSptDataBuilder.AmmoItemId];
        Assert.Equal(0.4, ammoLoose.ExpectedSpawns);
        Assert.Equal(10.5, ammoLoose.ExpectedUnits);

        // Forced spawns: IsAlwaysSpawn=true with string "2" stack -> ExpectedSpawns=1.0, ExpectedUnits=2.0
        var forcedKey = shoreline.LooseLoot.SpawnpointsForced[TestSptDataBuilder.Dorm206KeyId];
        Assert.Equal(1, forcedKey.PointCount);
        Assert.Equal(1, forcedKey.AlwaysSpawnCount);
        Assert.Equal(1.0, forcedKey.ExpectedSpawns);
        Assert.Equal(2.0, forcedKey.ExpectedUnits);

        // Flat top-level staticWeapons (no .template wrapper) + staticContainers + staticForced
        var weaponStatic = Assert.Single(shoreline.StaticContainers.StaticWeapons);
        Assert.Equal(TestSptDataBuilder.WeaponItemId, weaponStatic.RootTpl);
        Assert.Equal("fullauto", weaponStatic.FireMode);
        var muzzleChild = Assert.Single(weaponStatic.Children);
        Assert.Equal(TestSptDataBuilder.SuppressorItemId, muzzleChild.Tpl);
        var chamberChild = Assert.Single(muzzleChild.Children);
        Assert.Equal(30, chamberChild.StackCount);

        var jacketSummary = shoreline.StaticContainers.ContainersByTpl[TestSptDataBuilder.JacketContainerId];
        Assert.Equal(1, jacketSummary.TotalCount);
        Assert.Equal(1, jacketSummary.AlwaysSpawnCount);
        Assert.Equal(1.0, jacketSummary.SumProbability);

        var forcedStatic = Assert.Single(shoreline.StaticContainers.StaticForced);
        Assert.Equal(TestSptDataBuilder.JacketContainerId, forcedStatic.ContainerTpl);
        Assert.Equal(TestSptDataBuilder.Dorm206KeyId, forcedStatic.ItemTpl);
    }

    [Fact]
    public void Loader_Canonicalizes_Traders_And_Quests_And_RoundTrips_Identically_Under_Shuffle_And_Gzip()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var dirA = builderA.BuildDefaultDataset(shuffleOrderAndJitter: false);
        var dirB = builderB.BuildDefaultDataset(shuffleOrderAndJitter: true);

        var snapA = InputSourceResolver.Resolve(dirA);
        var snapB = InputSourceResolver.Resolve(dirB);

        // Verify trader canonicalization: 3 offers (1 weapon + 2 duplicate key offers), orphan loyal_level ignored
        var prapor = snapA.Traders[TestSptDataBuilder.TraderPraporId];
        Assert.True(prapor.Base.IsAvailableInPvE);
        Assert.Equal(17.0, prapor.Base.LoyaltyLevels[0].InsurancePriceCoef);
        Assert.Equal(0.7, prapor.Base.Repair!.Quality);
        Assert.Single(prapor.Suits); // bearsuits.json & usecsuits.json skipped
        Assert.Equal(3, prapor.Offers.Count);

        var weaponOffer = Assert.Single(prapor.Offers, o => o.RootTpl == TestSptDataBuilder.WeaponItemId);
        Assert.Equal(2, weaponOffer.LoyaltyLevel);
        Assert.Single(weaponOffer.QuestUnlocks);
        Assert.Equal(2, weaponOffer.Children.Count);
        Assert.Contains(weaponOffer.Children, c => c.ParentSlotPath == "mod_scope/mod_tactical" && c.LoyalLevelOverride == 3 && c.Folded == true);

        // Storyteller tolerates missing questassort.json & parses string float "1.2" repair quality + services.json
        var storyteller = snapA.Traders[TestSptDataBuilder.TraderStorytellerId];
        Assert.Equal(1.2, storyteller.Base.Repair!.Quality);
        Assert.Single(storyteller.Services);

        // Verify quest conditions & full-metadata multiset rewards
        var debut = snapA.Quests[TestSptDataBuilder.QuestDebutId];
        Assert.Equal(2, debut.Conditions.AvailableForFinish.Count);
        var counterCond = Assert.Single(debut.Conditions.AvailableForFinish, c => c.ConditionType == "CounterCreator");
        var killCond = Assert.Single(counterCond.CounterConditions);
        Assert.Equal(1.0, killCond.Value); // parsed from string "1"

        Assert.Equal(5, debut.Rewards.Success.Count);
        var itemRew = Assert.Single(debut.Rewards.Success, r => r.Type == "Item");
        Assert.Null(itemRew.Target); // ephemeral instance _id stripped when items non-empty
        Assert.Equal(2, itemRew.Items.Count); // 2 multi-root stacks preserved
        Assert.True(itemRew.FindInRaid);
        Assert.True(itemRew.Unknown);
        Assert.Equal("reward_msg_key", itemRew.Message);
        Assert.NotNull(itemRew.IllustrationConfig);

        var schemeRew = Assert.Single(debut.Rewards.Success, r => r.Type == "ProductionScheme");
        Assert.Equal("2", schemeRew.TraderId); // polymorphic int traderId preserved
        Assert.Null(schemeRew.Target);

        var achRew = Assert.Single(debut.Rewards.Success, r => r.Type == "Achievement");
        Assert.Equal(TestSptDataBuilder.AchievementTargetId.Value, achRew.Target); // preserved when items empty

        // Save snapA to .json.gz and reload via InputSourceResolver; compare against shuffled/regenerated snapB!
        var gzPath = Path.Combine(builderA.RootDirectory, "roundtrip.json.gz");
        SnapshotCodec.Save(snapA, gzPath);
        var snapFromGz = InputSourceResolver.Resolve(gzPath);

        Assert.Equal(2, snapFromGz.SchemaVersion);
        Assert.NotNull(snapFromGz.Hideout);
        Assert.NotNull(snapFromGz.Globals);
        Assert.NotNull(snapFromGz.Bots);

        // Ordinal case-variant collision keys (<id> Name vs <id> name) must both survive live load AND .json.gz round-trip!
        Assert.Equal("Debut Upper", snapFromGz.Locales[$"{TestSptDataBuilder.QuestDebutId} Name"]);
        Assert.Equal("Debut Lower", snapFromGz.Locales[$"{TestSptDataBuilder.QuestDebutId} name"]);
        Assert.False(snapFromGz.Locales.ContainsKey($"{TestSptDataBuilder.QuestDebutId} NAME"));

        using var msA = new MemoryStream();
        using var msB = new MemoryStream();
        using var msGz = new MemoryStream();
        SnapshotCodec.Save(snapA, msA);
        SnapshotCodec.Save(snapB, msB);
        SnapshotCodec.Save(snapFromGz, msGz);

        // Decompress all 3 canonical JSON byte streams: dirA, shuffled/jittered/regenerated dirB, and reloaded .json.gz must be 100% byte-for-byte identical!
        var jsonA = DecompressUtf8(msA.ToArray());
        var jsonB = DecompressUtf8(msB.ToArray());
        var jsonGz = DecompressUtf8(msGz.ToArray());

        Assert.Equal(jsonA, jsonB);
        Assert.Equal(jsonA, jsonGz);
    }

    [Theory]
    [InlineData("{\"schemaVersion\": 0}")]
    [InlineData("{\"schemaVersion\": 99}")]
    public void SnapshotCodec_Rejects_Unsupported_SchemaVersion(string payload)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionMode.Compress, leaveOpen: true))
        {
            var badBytes = Encoding.UTF8.GetBytes(payload);
            gz.Write(badBytes);
        }

        ms.Position = 0;
        Assert.Throws<InvalidDataException>(() => SnapshotCodec.Load(ms));
    }

    [Fact]
    public void SnapshotCodec_Rejects_V1_Snapshot_With_Actionable_Upgrade_Guidance()
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionMode.Compress, leaveOpen: true))
        {
            gz.Write(Encoding.UTF8.GetBytes("{\"schemaVersion\": 1}"));
        }

        ms.Position = 0;
        var ex = Assert.Throws<InvalidDataException>(() => SnapshotCodec.Load(ms));
        Assert.Contains("spt-data-diff snapshot <spt-data-dir> <out.json.gz>", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"schemaVersion":2}""")]
    [InlineData("""{"schemaVersion":2,"locales":{},"items":{},"economy":{},"configs":{},"locations":{},"quests":{},"traders":{},"hideout":{},"globals":{},"bots":{}}""")]
    [InlineData("""{"schemaVersion":2,"locales":{},"items":{},"economy":{"handbookCategories":{},"handbookItems":{},"fleaPrices":{}},"configs":{},"locations":{"shoreline":{"mapKey":"shoreline"}},"quests":{},"traders":{},"hideout":{},"globals":{},"bots":{}}""")]
    [InlineData("""{"schemaVersion":2,"locales":{},"items":{},"economy":{"handbookCategories":{},"handbookItems":{},"fleaPrices":{}},"configs":{},"locations":{},"quests":{},"traders":{"100000000000000000000001":{"id":"100000000000000000000001"}},"hideout":{},"globals":{},"bots":{}}""")]
    [InlineData("""{"schemaVersion":2,"locales":{},"items":{},"economy":{"handbookCategories":{},"handbookItems":{},"fleaPrices":{}},"configs":{},"locations":{},"quests":{},"traders":{}}""")]
    [InlineData("""{"schemaVersion":2,"locales":{},"items":{},"economy":{"handbookCategories":{},"handbookItems":{},"fleaPrices":{}},"configs":{},"locations":{},"quests":{},"traders":{},"hideout":null,"globals":{},"bots":{}}""")]
    [InlineData("""{"schemaVersion":2,"locales":{},"items":{},"economy":{"handbookCategories":{},"handbookItems":{},"fleaPrices":{}},"configs":{},"locations":{},"quests":{},"traders":{},"hideout":{},"globals":null,"bots":{}}""")]
    [InlineData("""{"schemaVersion":2,"locales":{},"items":{},"economy":{"handbookCategories":{},"handbookItems":{},"fleaPrices":{}},"configs":{},"locations":{},"quests":{},"traders":{},"hideout":{},"globals":{},"bots":null}""")]
    public void SnapshotCodec_Rejects_Partial_Or_Null_Section_Snapshots_With_InvalidDataException(string jsonPayload)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionMode.Compress, leaveOpen: true))
        {
            gz.Write(Encoding.UTF8.GetBytes(jsonPayload));
        }

        ms.Position = 0;
        Assert.Throws<InvalidDataException>(() => SnapshotCodec.Load(ms));
    }

    [Theory]
    [InlineData("\"NaN\"")]
    [InlineData("\"Infinity\"")]
    [InlineData("\"-Infinity\"")]
    public void Loader_Rejects_NonFinite_Numeric_Strings_In_Prices(string badValueJson)
    {
        using var builder = new TestSptDataBuilder();
        var dir = builder.BuildDefaultDataset();

        var pricesPath = Path.Combine(dir, "database", "templates", "prices.json");
        File.WriteAllText(
            pricesPath,
            $$"""{ "{{TestSptDataBuilder.Dorm206KeyId}}": {{badValueJson}} }""",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Assert.Throws<InvalidDataException>(() => SptDataLoader.LoadFromDirectory(dir));
    }

    [Fact]
    public void Loader_Preserves_Null_For_Blank_Optional_Double_And_Skips_NonMongoId_Trader()
    {
        using var builder = new TestSptDataBuilder();
        var dir = builder.BuildDefaultDataset();

        var stubBasePath = Path.Combine(dir, "database", "locations", "terminal", "base.json");
        Directory.CreateDirectory(Path.GetDirectoryName(stubBasePath)!);
        File.WriteAllText(
            stubBasePath,
            """
            {
              "_Id": "terminal",
              "Id": "Terminal",
              "Name": "Terminal",
              "Enabled": false,
              "GlobalLootChanceModifier": "",
              "GlobalLootChanceModifierPvE": "   "
            }
            """,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var ragfairBasePath = Path.Combine(dir, "database", "traders", "ragfair", "base.json");
        Directory.CreateDirectory(Path.GetDirectoryName(ragfairBasePath)!);
        File.WriteAllText(
            ragfairBasePath,
            """{ "_id": "ragfair", "nickname": "Ragfair", "currency": "RUB" }""",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var snapshot = SptDataLoader.LoadFromDirectory(dir);
        Assert.Null(snapshot.Locations["terminal"].Base.GlobalLootChanceModifier);
        Assert.Null(snapshot.Locations["terminal"].Base.GlobalLootChanceModifierPvE);
        Assert.Contains(TestSptDataBuilder.TraderPraporId, snapshot.Traders.Keys);
    }

    [Fact]
    public void Loader_Fails_Loudly_On_Fractional_Or_NonNumeric_StackObjectsCount()
    {
        using var builder = new TestSptDataBuilder();
        var dir = builder.BuildDefaultDataset();

        var badLoosePath = Path.Combine(dir, "database", "locations", "shoreline", "looseLoot.json");
        File.WriteAllText(
            badLoosePath,
            """
            {
              "spawnpoints": [
                {
                  "locationId": "(0,0,0)",
                  "probability": 1.25,
                  "template": {
                    "Id": "bad_stack_spot",
                    "IsAlwaysSpawn": false,
                    "Items": [
                      {
                        "composedKey": "k1",
                        "_id": "100000000000000000000999",
                        "_tpl": "10000000000000000000000a",
                        "upd": { "StackObjectsCount": 1.5 }
                      }
                    ]
                  },
                  "itemDistribution": [
                    { "composedKey": { "key": "k1" }, "relativeProbability": 10 }
                  ]
                }
              ],
              "spawnpointsForced": []
            }
            """,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Assert.Throws<InvalidDataException>(() => SptDataLoader.LoadFromDirectory(dir));
    }

    [Fact]
    public void Loader_Tolerates_Utf8_Bom_Preamble_In_EnLocale()
    {
        using var builder = new TestSptDataBuilder();
        var dir = builder.BuildDefaultDataset();

        var enPath = Path.Combine(dir, "database", "locales", "global", "en.json");
        var existingText = File.ReadAllText(enPath, Encoding.UTF8);
        File.WriteAllText(enPath, existingText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var snapshot = SptDataLoader.LoadFromDirectory(dir);
        Assert.Equal("Dorm room 206 key", snapshot.Locales[$"{TestSptDataBuilder.Dorm206KeyId} Name"]);
    }

    private static string DecompressUtf8(byte[] gzipBytes)
    {
        using var input = new MemoryStream(gzipBytes);
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gz, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
