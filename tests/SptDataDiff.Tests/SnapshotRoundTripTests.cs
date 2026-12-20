using System.IO.Compression;
using System.Text;
using SptDataDiff.Core.Diffing;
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
    [InlineData("""{"schemaVersion":2,"locales":{},"items":{},"economy":{"handbookCategories":{},"handbookItems":{},"fleaPrices":{}},"configs":{},"locations":{"shoreline":{"mapKey":"shoreline","base":{"baseId":"terminal","id":"Terminal","rawName":"Terminal","enabled":true,"accessKeys":[],"accessKeysPvE":[],"accessRequirements":{}},"staticLoot":{},"staticAmmo":{},"looseLoot":{"spawnpoints":{},"spawnpointsForced":{}},"staticContainers":{"staticWeapons":[],"containersByTpl":{},"staticForced":[]}}},"quests":{},"traders":{},"hideout":{},"globals":{},"bots":{}}""")]
    [InlineData("""{"schemaVersion":2,"locales":{},"items":{},"economy":{"handbookCategories":{},"handbookItems":{},"fleaPrices":{}},"configs":{},"locations":{},"quests":{},"traders":{"100000000000000000000001":{"id":"100000000000000000000001"}},"hideout":{},"globals":{},"bots":{}}""")]
    [InlineData("""{"schemaVersion":2,"locales":{},"items":{},"economy":{"handbookCategories":{},"handbookItems":{},"fleaPrices":{}},"configs":{},"locations":{},"quests":{"100000000000000000000040":{"id":"100000000000000000000040","rawQuestName":"Q","nameLocaleKey":"Q","traderId":"100000000000000000000030","location":"any","type":"PickUp","side":"Pmc","restartable":false,"instantComplete":false,"secretQuest":false,"isStoryQuest":false,"notDisplayedQuest":false,"inBufferZoneOnly":false,"gameModes":[],"conditions":{"availableForStart":[],"availableForFinish":[],"fail":[]},"rewards":{"started":[],"success":[],"fail":[]}}},"traders":{},"hideout":{},"globals":{},"bots":{}}""")]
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

    [Fact]
    public void Loader_Resolves_Spt50_StoryChapters_All_Four_Paths_Seeds_ShuffleInvariant_Embedded_En_Names_Without_20Lang_Bloat_And_Retains_Unlock_Locales()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();
        var dirA = builderA.BuildDefaultDataset(shuffleOrderAndJitter: false);
        var dirB = builderB.BuildDefaultDataset(shuffleOrderAndJitter: true);

        var chapter1 = TestSptDataBuilder.Id(0x9001);
        var chapter2 = TestSptDataBuilder.Id(0x9002);
        var chapter3 = TestSptDataBuilder.Id(0x9003);
        var chapter4 = TestSptDataBuilder.Id(0x9004);

        var qPath1Self = chapter1;
        var qPath2NoteString = TestSptDataBuilder.Id(0x9010);
        var qPath2NoteObjArr = TestSptDataBuilder.Id(0x9011);
        var qPath3CounterCond = TestSptDataBuilder.Id(0x9012);
        var qPath4QuestTarget = TestSptDataBuilder.Id(0x9013);
        var qNonStoryEmbeddedName = TestSptDataBuilder.Id(0x9014);
        var qNonStoryBlankNoObjFallback = TestSptDataBuilder.Id(0x9015);
        var qStoryBareHexFallback = TestSptDataBuilder.Id(0x9016);
        var qEnJsonWinsOverEmbedded = TestSptDataBuilder.Id(0x9017);

        var noteStrId = TestSptDataBuilder.Id(0x9101);
        var noteObjId = TestSptDataBuilder.Id(0x9102);
        var noteCondHolderId = TestSptDataBuilder.Id(0x9103);

        var nestedCounterCondId = TestSptDataBuilder.Id(0x9201);
        var autoStartObjCondId = TestSptDataBuilder.Id(0x9202);
        var orphanBareHexLow = TestSptDataBuilder.Id(0x9203);
        var orphanBareHexHigh = TestSptDataBuilder.Id(0x9204);
        var nonStoryObjId = TestSptDataBuilder.Id(0x9205);

        var orphanUnlockLocId = TestSptDataBuilder.Id(0x9301);
        var orphanUnlockTraderId = TestSptDataBuilder.Id(0x9302);

        void WriteExtendedStoryFixture(string rootDir, bool shuffled)
        {
            var enPath = Path.Combine(rootDir, "database", "locales", "global", "en.json");
            var enDict = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(enPath, Encoding.UTF8))!;
            enDict[$"{chapter1} name"] = "Chapter One: Tour";
            enDict[$"{chapter2} Name"] = "Chapter Two: Signal";
            enDict[$"{chapter3} name"] = "Chapter Three: Blackout";
            enDict[$"{chapter4} Name"] = "Chapter Four: Escape";
            enDict[$"{qPath3CounterCond} name"] = "   "; // whitespace in en.json -> must still seed from localization.en!
            enDict[$"{qEnJsonWinsOverEmbedded} name"] = "Official EnJson Quest Title";
            enDict[$"{orphanUnlockLocId} Name"] = "Bunker Hermetic Sector";
            enDict[$"{orphanUnlockTraderId} Nickname"] = "Hidden Radio Contact";
            enDict["unreferenced_chapter_noise Name"] = "Must Be Pruned";
            File.WriteAllText(enPath, System.Text.Json.JsonSerializer.Serialize(enDict), new UTF8Encoding(false));

            var chapters = shuffled
                ? new object[]
                {
                    new { ChapterId = chapter4.Value },
                    new { ChapterId = chapter2.Value },
                    new { ChapterId = chapter1.Value },
                    new { ChapterId = chapter3.Value },
                }
                : new object[]
                {
                    new { ChapterId = chapter1.Value },
                    new { ChapterId = chapter2.Value },
                    new { ChapterId = chapter3.Value },
                    new { ChapterId = chapter4.Value },
                };
            File.WriteAllText(
                Path.Combine(rootDir, "database", "templates", "mainQuests.json"),
                System.Text.Json.JsonSerializer.Serialize(new { chapters }),
                new UTF8Encoding(false));

            var notes = shuffled
                ? new object[]
                {
                    new { id = noteCondHolderId.Value, chapterId = chapter3.Value, conditionIds = new[] { nestedCounterCondId.Value } },
                    new { id = noteObjId.Value, chapterId = chapter2.Value, conditionIds = Array.Empty<string>() },
                    new { id = noteStrId.Value, chapterId = chapter2.Value, conditionIds = Array.Empty<string>() },
                }
                : new object[]
                {
                    new { id = noteStrId.Value, chapterId = chapter2.Value, conditionIds = Array.Empty<string>() },
                    new { id = noteObjId.Value, chapterId = chapter2.Value, conditionIds = Array.Empty<string>() },
                    new { id = noteCondHolderId.Value, chapterId = chapter3.Value, conditionIds = new[] { nestedCounterCondId.Value } },
                };
            File.WriteAllText(
                Path.Combine(rootDir, "database", "templates", "mainQuestNotes.json"),
                System.Text.Json.JsonSerializer.Serialize(notes),
                new UTF8Encoding(false));

            Dictionary<string, object?> Make20LangBlob(Dictionary<string, string> enPayload)
            {
                var blob = new Dictionary<string, object?>();
                var langs = shuffled
                    ? new[] { "tr", "ru", "pl", "kr", "jp", "fr", "es", "en", "de", "cz", "ch" }
                    : new[] { "ch", "cz", "de", "en", "es", "fr", "jp", "kr", "pl", "ru", "tr" };
                foreach (var l in langs)
                {
                    blob[l] = string.Equals(l, "en", StringComparison.Ordinal)
                        ? enPayload
                        : new Dictionary<string, string>
                        {
                            ["foreign_bloat_key"] = $"Foreign_{l}",
                            [orphanBareHexLow.Value] = $"Foreign_Obj_{l}",
                        };
                }

                return blob;
            }

            var bareHexEn = shuffled
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [$"{qStoryBareHexFallback} description"] = "Long description ignored",
                    [orphanBareHexHigh.Value] = "Zeta fallback objective",
                    [$"{qStoryBareHexFallback} name"] = "   ",
                    [orphanBareHexLow.Value] = "Alpha fallback objective",
                }
                : new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [$"{qStoryBareHexFallback} name"] = "   ",
                    [orphanBareHexLow.Value] = "Alpha fallback objective",
                    [orphanBareHexHigh.Value] = "Zeta fallback objective",
                    [$"{qStoryBareHexFallback} description"] = "Long description ignored",
                };

            var emptyConds = new
            {
                AvailableForStart = Array.Empty<object>(),
                AvailableForFinish = Array.Empty<object>(),
                Fail = Array.Empty<object>(),
                AutoStart = Array.Empty<object>(),
            };
            var emptyRewards = new
            {
                Started = Array.Empty<object>(),
                Success = Array.Empty<object>(),
                Fail = Array.Empty<object>(),
            };

            var questsDict = new Dictionary<string, object?>
            {
                // (1) questId itself in chapterIds -> chapter1
                [qPath1Self.Value] = new
                {
                    _id = qPath1Self.Value,
                    name = $"{qPath1Self} name",
                    traderId = TestSptDataBuilder.TraderStorytellerId.Value,
                    location = "any",
                    type = "Completion",
                    side = "Pmc",
                    isStoryQuest = true,
                    notDisplayedQuest = true,
                    inBufferZoneOnly = false,
                    conditions = emptyConds,
                    rewards = emptyRewards,
                },
                // (2a) quest.notes.Success as bare string -> chapter2
                [qPath2NoteString.Value] = new
                {
                    _id = qPath2NoteString.Value,
                    name = $"{qPath2NoteString} name",
                    traderId = TestSptDataBuilder.TraderPraporId.Value,
                    location = "any",
                    type = "Completion",
                    side = "Pmc",
                    isStoryQuest = true,
                    notes = new { Success = noteStrId.Value },
                    localization = Make20LangBlob(new Dictionary<string, string>
                    {
                        [$"{qPath2NoteString} name"] = "Signal Direct Embedded Name",
                    }),
                    conditions = emptyConds,
                    rewards = new
                    {
                        Started = Array.Empty<object>(),
                        Success = new object[]
                        {
                            new { id = TestSptDataBuilder.Id(0x9401).Value, type = "LocationUnlock", target = orphanUnlockLocId.Value },
                            new { id = TestSptDataBuilder.Id(0x9402).Value, type = "TraderDialogueUnlock", target = orphanUnlockTraderId.Value },
                        },
                        Fail = Array.Empty<object>(),
                    },
                },
                // (2b) quest.notes.Fail as object[] -> chapter2
                [qPath2NoteObjArr.Value] = new
                {
                    _id = qPath2NoteObjArr.Value,
                    name = $"{qPath2NoteObjArr} name",
                    traderId = TestSptDataBuilder.TraderPraporId.Value,
                    location = "any",
                    type = "Completion",
                    side = "Pmc",
                    isStoryQuest = true,
                    notes = new { Fail = new object[] { new { id = noteObjId.Value } } },
                    localization = Make20LangBlob(new Dictionary<string, string>
                    {
                        [autoStartObjCondId.Value] = "AutoStart Objective Title",
                    }),
                    conditions = new
                    {
                        AvailableForStart = Array.Empty<object>(),
                        AvailableForFinish = Array.Empty<object>(),
                        Fail = Array.Empty<object>(),
                        AutoStart = new object[]
                        {
                            new
                            {
                                id = autoStartObjCondId.Value,
                                conditionType = "CompletableItem",
                                target = TestSptDataBuilder.EncryptedCassetteItemId.Value,
                                value = 1,
                            },
                        },
                    },
                    rewards = emptyRewards,
                },
                // (3) nested counter condition ID in mainQuestNotes.conditionIds -> chapter3
                [qPath3CounterCond.Value] = new
                {
                    _id = qPath3CounterCond.Value,
                    name = $"{qPath3CounterCond} name",
                    traderId = TestSptDataBuilder.TraderPraporId.Value,
                    location = "any",
                    type = "Elimination",
                    side = "Pmc",
                    isStoryQuest = true,
                    inBufferZoneOnly = true,
                    localization = Make20LangBlob(new Dictionary<string, string>
                    {
                        [$"{qPath3CounterCond} name"] = "",
                        [TestSptDataBuilder.Id(0x9299).Value] = "Clear the blackout perimeter",
                    }),
                    conditions = new
                    {
                        AvailableForStart = Array.Empty<object>(),
                        AvailableForFinish = new object[]
                        {
                            new
                            {
                                id = TestSptDataBuilder.Id(0x9299).Value,
                                conditionType = "CounterCreator",
                                value = 3,
                                counter = new
                                {
                                    id = TestSptDataBuilder.Id(0x9298).Value,
                                    conditions = new object[]
                                    {
                                        new { id = nestedCounterCondId.Value, conditionType = "Kills", target = "Savage", value = 1 },
                                    },
                                },
                            },
                        },
                        Fail = Array.Empty<object>(),
                        AutoStart = Array.Empty<object>(),
                    },
                    rewards = emptyRewards,
                },
                // (4) Quest-condition target in chapterIds -> chapter4
                [qPath4QuestTarget.Value] = new
                {
                    _id = qPath4QuestTarget.Value,
                    name = $"{qPath4QuestTarget} name",
                    traderId = TestSptDataBuilder.TraderPraporId.Value,
                    location = "any",
                    type = "Completion",
                    side = "Pmc",
                    isStoryQuest = true,
                    localization = bareHexEn is not null
                        ? Make20LangBlob(new Dictionary<string, string> { [$"{qPath4QuestTarget} name"] = "Escape Prologue" })
                        : null,
                    conditions = new
                    {
                        AvailableForStart = new object[]
                        {
                            new { id = TestSptDataBuilder.Id(0x9280).Value, conditionType = "Quest", target = chapter4.Value, status = new[] { 4 } },
                        },
                        AvailableForFinish = Array.Empty<object>(),
                        Fail = Array.Empty<object>(),
                        AutoStart = Array.Empty<object>(),
                    },
                    rewards = emptyRewards,
                },
                // Non-story quest with embedded localization.en["<id> name"] -> seeded!
                [qNonStoryEmbeddedName.Value] = new
                {
                    _id = qNonStoryEmbeddedName.Value,
                    name = $"{qNonStoryEmbeddedName} name",
                    traderId = TestSptDataBuilder.TraderPraporId.Value,
                    location = "any",
                    type = "PickUp",
                    side = "Pmc",
                    isStoryQuest = false,
                    localization = Make20LangBlob(new Dictionary<string, string>
                    {
                        [$"{qNonStoryEmbeddedName} name"] = "Side Quest Embedded Title",
                    }),
                    conditions = emptyConds,
                    rewards = emptyRewards,
                },
                // Non-story quest with blank name in localization.en -> MUST NOT use bare-24-hex objective label!
                [qNonStoryBlankNoObjFallback.Value] = new
                {
                    _id = qNonStoryBlankNoObjFallback.Value,
                    QuestName = "Raw NonStory Fallback",
                    name = $"{qNonStoryBlankNoObjFallback} name",
                    traderId = TestSptDataBuilder.TraderPraporId.Value,
                    location = "any",
                    type = "PickUp",
                    side = "Pmc",
                    isStoryQuest = false,
                    localization = Make20LangBlob(new Dictionary<string, string>
                    {
                        [$"{qNonStoryBlankNoObjFallback} name"] = "",
                        [nonStoryObjId.Value] = "Should Not Become Side Quest Title",
                    }),
                    conditions = new
                    {
                        AvailableForStart = Array.Empty<object>(),
                        AvailableForFinish = new object[]
                        {
                            new { id = nonStoryObjId.Value, conditionType = "VisitPlace", target = "zone_1", value = 1 },
                        },
                        Fail = Array.Empty<object>(),
                        AutoStart = Array.Empty<object>(),
                    },
                    rewards = emptyRewards,
                },
                // Story quest falling back to Ordinal-sorted bare-24-hex keys in localization.en
                [qStoryBareHexFallback.Value] = new
                {
                    _id = qStoryBareHexFallback.Value,
                    name = $"{qStoryBareHexFallback} name",
                    traderId = TestSptDataBuilder.TraderStorytellerId.Value,
                    location = "any",
                    type = "Exploration",
                    side = "Pmc",
                    isStoryQuest = true,
                    localization = Make20LangBlob(bareHexEn!),
                    conditions = emptyConds,
                    rewards = emptyRewards,
                },
                // Quest already in en.json -> en.json MUST NOT be overwritten by localization.en!
                [qEnJsonWinsOverEmbedded.Value] = new
                {
                    _id = qEnJsonWinsOverEmbedded.Value,
                    name = $"{qEnJsonWinsOverEmbedded} name",
                    traderId = TestSptDataBuilder.TraderPraporId.Value,
                    location = "any",
                    type = "Completion",
                    side = "Pmc",
                    isStoryQuest = true,
                    localization = Make20LangBlob(new Dictionary<string, string>
                    {
                        [$"{qEnJsonWinsOverEmbedded} name"] = "Embedded Override That Must Lose",
                    }),
                    conditions = emptyConds,
                    rewards = emptyRewards,
                },
            };

            File.WriteAllText(
                Path.Combine(rootDir, "database", "templates", "quests.json"),
                System.Text.Json.JsonSerializer.Serialize(questsDict),
                new UTF8Encoding(false));
        }

        WriteExtendedStoryFixture(dirA, shuffled: false);
        WriteExtendedStoryFixture(dirB, shuffled: true);

        var snapA = SptDataLoader.LoadFromDirectory(dirA);
        var snapB = SptDataLoader.LoadFromDirectory(dirB);

        // All 4 StoryChapterId resolution paths
        Assert.Equal(chapter1, snapA.Quests[qPath1Self].StoryChapterId);
        Assert.True(snapA.Quests[qPath1Self].IsStoryQuest);
        Assert.True(snapA.Quests[qPath1Self].NotDisplayedQuest);
        Assert.False(snapA.Quests[qPath1Self].InBufferZoneOnly);

        Assert.Equal(chapter2, snapA.Quests[qPath2NoteString].StoryChapterId);
        Assert.Equal(chapter2, snapA.Quests[qPath2NoteObjArr].StoryChapterId);
        Assert.Single(snapA.Quests[qPath2NoteObjArr].Conditions.AutoStart);

        Assert.Equal(chapter3, snapA.Quests[qPath3CounterCond].StoryChapterId);
        Assert.True(snapA.Quests[qPath3CounterCond].InBufferZoneOnly);

        Assert.Equal(chapter4, snapA.Quests[qPath4QuestTarget].StoryChapterId);
        Assert.Null(snapA.Quests[qNonStoryEmbeddedName].StoryChapterId);

        // Deterministic English fallback name seeding & precedence
        var resolver = new SptNameResolver(snapA);
        Assert.Equal("Chapter One: Tour", resolver.GetQuestName(qPath1Self));
        Assert.Equal("Signal Direct Embedded Name", resolver.GetQuestName(qPath2NoteString));
        Assert.Equal("AutoStart Objective Title", resolver.GetQuestName(qPath2NoteObjArr));
        Assert.Equal("Clear the blackout perimeter", resolver.GetQuestName(qPath3CounterCond));
        Assert.Equal("Side Quest Embedded Title", resolver.GetQuestName(qNonStoryEmbeddedName));
        Assert.Equal("Raw NonStory Fallback", resolver.GetQuestName(qNonStoryBlankNoObjFallback));
        Assert.False(snapA.Locales.ContainsKey($"{qNonStoryBlankNoObjFallback} name"));
        Assert.Equal("Alpha fallback objective", resolver.GetQuestName(qStoryBareHexFallback));
        Assert.Equal("Official EnJson Quest Title", resolver.GetQuestName(qEnJsonWinsOverEmbedded));

        // Retained chapter, LocationUnlock, and TraderDialogueUnlock locales
        Assert.Equal("Chapter Two: Signal", resolver.GetQuestName(chapter2));
        Assert.Equal("Chapter Four: Escape", resolver.GetQuestName(chapter4));
        Assert.Equal("Bunker Hermetic Sector", resolver.GetRewardTargetName("LocationUnlock", orphanUnlockLocId.Value));
        Assert.Equal("Hidden Radio Contact", resolver.GetRewardTargetName("TraderDialogueUnlock", orphanUnlockTraderId.Value));

        // Zero 20-language / description / bare-hex objective bloat in SptSnapshot.Locales
        Assert.DoesNotContain("foreign_bloat_key", snapA.Locales.Keys);
        Assert.DoesNotContain($"{qStoryBareHexFallback} description", snapA.Locales.Keys);
        Assert.DoesNotContain(orphanBareHexLow.Value, snapA.Locales.Keys);
        Assert.DoesNotContain(orphanBareHexHigh.Value, snapA.Locales.Keys);
        Assert.DoesNotContain("unreferenced_chapter_noise Name", snapA.Locales.Keys);

        // 100% shuffle invariance & .json.gz parity
        using var msA = new MemoryStream();
        using var msB = new MemoryStream();
        SnapshotCodec.Save(snapA, msA);
        SnapshotCodec.Save(snapB, msB);
        Assert.Equal(DecompressUtf8(msA.ToArray()), DecompressUtf8(msB.ToArray()));
    }

    [Fact]
    public void Loader_Reads_And_RoundTrips_Spt50_LocationBase_AccessRequirements_BossSpawns_And_Extracts_With_Shuffle_Parity()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var dirA = builderA.BuildDefaultDataset(shuffleOrderAndJitter: false);
        var dirB = builderB.BuildDefaultDataset(shuffleOrderAndJitter: true);

        void WriteSpt50Locations(string rootDir, bool shuffled)
        {
            var terminalBase = new
            {
                _Id = TestSptDataBuilder.TerminalBaseId.Value,
                Id = "Terminal",
                Name = "Terminal",
                Enabled = true,
                HighLevelLocationId = "   ",
                AccessKeys = Array.Empty<string>(),
                AccessKeysPvE = Array.Empty<string>(),
            };
            File.WriteAllText(
                Path.Combine(rootDir, "database", "locations", "terminal", "base.json"),
                System.Text.Json.JsonSerializer.Serialize(terminalBase),
                new UTF8Encoding(false));

            var accessObj = shuffled
                ? new Dictionary<string, object?>
                {
                    ["transit_PVP"] = new Dictionary<string, object?>
                    {
                        [TestSptDataBuilder.RoubleItemId.Value] = new { count = 25000 },
                        [TestSptDataBuilder.Dorm206KeyId.Value] = new { count = 1 },
                    },
                    ["transit_PVE"] = new Dictionary<string, object?>(),
                    ["menu_PVE"] = new Dictionary<string, object?>
                    {
                        [TestSptDataBuilder.Dorm206KeyId.Value] = new { count = "2" },
                    },
                }
                : new Dictionary<string, object?>
                {
                    ["menu_PVE"] = new Dictionary<string, object?>
                    {
                        [TestSptDataBuilder.Dorm206KeyId.Value] = new { count = 2 },
                    },
                    ["transit_PVE"] = new Dictionary<string, object?>(),
                    ["transit_PVP"] = new Dictionary<string, object?>
                    {
                        [TestSptDataBuilder.Dorm206KeyId.Value] = new { count = 1 },
                        [TestSptDataBuilder.RoubleItemId.Value] = new { count = 25000 },
                    },
                };

            var bossSanitar = new
            {
                BossName = "bossSanitar",
                BossChance = 35,
                BossDifficult = "normal",
                BossEscortType = "followerSanitar",
                BossEscortDifficult = "normal",
                BossEscortAmount = "0",
                BossZone = "ZoneSanatorium1,ZoneSanatorium2",
                Time = -1,
                Delay = 0,
                ForceSpawn = false,
                IgnoreMaxBots = true,
                RandomTimeSpawn = false,
                DependKarma = false,
                DependKarmaPVE = false,
                TriggerId = "",
                TriggerName = "",
                spawnMode = shuffled ? new[] { "regular", "pve" } : new[] { "pve", "regular" },
                Supports = shuffled
                    ? new object[]
                    {
                        new
                        {
                            BossEscortType = "followerSanitar",
                            BossEscortDifficult = new[] { "hard", "normal" },
                            BossEscortAmount = "2,3",
                        },
                        new
                        {
                            BossEscortType = "sectantWarrior",
                            BossEscortDifficult = new[] { "normal" },
                            BossEscortAmount = "1",
                        },
                    }
                    : new object[]
                    {
                        new
                        {
                            BossEscortType = "sectantWarrior",
                            BossEscortDifficult = new[] { "normal" },
                            BossEscortAmount = "1",
                        },
                        new
                        {
                            BossEscortType = "followerSanitar",
                            BossEscortDifficult = new[] { "normal", "hard" },
                            BossEscortAmount = "2,3",
                        },
                    },
            };

            var bossPartisan = new
            {
                BossName = "bossPartisan",
                BossChance = 20.5,
                BossDifficult = "normal",
                BossEscortType = "followerBully",
                BossEscortDifficult = "normal",
                BossEscortAmount = "0",
                BossZone = "ZoneForestGasStation",
                Time = 120,
                Delay = 15,
                ForceSpawn = true,
                IgnoreMaxBots = false,
                RandomTimeSpawn = true,
                DependKarma = true,
                DependKarmaPVE = true,
                TriggerId = "trig_karma_1",
                TriggerName = "interactObject",
                spawnMode = new[] { "pve" },
                Supports = (object?)null,
            };

            var exitPaid = new
            {
                Name = "Shoreline_V-Ex",
                EntryPoints = "Village,Riverside",
                Chance = 100,
                ChancePVE = 100,
                MinTime = 0,
                MinTimePVE = 0,
                MaxTime = 0,
                MaxTimePVE = 0,
                PlayersCount = 4,
                PlayersCountPVE = 4,
                ExfiltrationTime = 60,
                ExfiltrationTimePVE = 45,
                ExfiltrationType = "SharedTimer",
                PassageRequirement = "TransferItem",
                RequirementTip = "EXFIL_Item",
                Id = TestSptDataBuilder.RoubleItemId.Value,
                Count = 5000,
                CountPVE = 4000,
                RequiredSlot = "",
                EventAvailable = false,
            };

            var exitStandard = new
            {
                Name = "Road_to_Customs",
                EntryPoints = "Village",
                Chance = 100,
                MinTime = 0,
                MaxTime = 0,
                PlayersCount = 0,
                ExfiltrationTime = 7,
                ExfiltrationType = "Individual",
                PassageRequirement = "None",
                RequirementTip = "",
                Id = "",
                Count = 0,
                EventAvailable = false,
            };

            var secretNoteExit = new
            {
                Name = "shoreline_secret_smuggler_boat",
                Id = TestSptDataBuilder.EncryptedCassetteItemId.Value,
                EligibleForPMC = true,
                EligibleForScav = false,
                ExfiltrationTime = 12,
                ExfiltrationTimePVE = 10,
                EventAvailable = true,
            };

            var secretKeyExit = new
            {
                Name = "shoreline_secret_bunker_door",
                Id = TestSptDataBuilder.Dorm206KeyId.Value,
                EligibleForPMC = true,
                EligibleForScav = true,
                ExfiltrationTime = 8,
                EventAvailable = false,
            };

            var shorelineBase = new
            {
                _Id = TestSptDataBuilder.ShorelineBaseId.Value,
                Id = "Shoreline",
                Name = "Shoreline",
                Enabled = true,
                LockedByQuest = true,
                HiddenWhenLockedByQuest = true,
                HighLevelLocationId = "sandbox",
                IsSecret = true,
                Locked = false,
                SafeLocation = false,
                DisabledForScav = true,
                Insurance = true,
                EnableCoop = true,
                EscapeTimeLimit = 45,
                EscapeTimeLimitPVE = 40,
                EscapeTimeLimitCoop = 35,
                BotMax = 26,
                BotMaxPVE = 22,
                RequiredPlayerLevelMin = 10,
                RequiredPlayerLevelMax = 80,
                GlobalLootChanceModifier = 1.0,
                GlobalLootChanceModifierPvE = 1.15,
                GlobalContainerChanceModifier = 1.25,
                ForceOfflineRaidInPVE = false,
                ForceOnlineRaidInPVE = true,
                SavageForceOfflineRaidInPVE = true,
                SavageForceOnlineRaidInPVE = false,
                AccessKeys = new[] { TestSptDataBuilder.Dorm206KeyId.Value },
                AccessKeysPvE = new[] { TestSptDataBuilder.Dorm206KeyId.Value },
                access = accessObj,
                BossLocationSpawn = shuffled
                    ? new object[] { bossSanitar, bossPartisan }
                    : new object[] { bossPartisan, bossSanitar },
                exits = shuffled
                    ? new object[] { exitPaid, exitStandard }
                    : new object[] { exitStandard, exitPaid },
                secretExits = shuffled
                    ? new object[] { secretNoteExit, secretKeyExit }
                    : new object[] { secretKeyExit, secretNoteExit },
            };

            File.WriteAllText(
                Path.Combine(rootDir, "database", "locations", "shoreline", "base.json"),
                System.Text.Json.JsonSerializer.Serialize(shorelineBase),
                new UTF8Encoding(false));

            var allExtractKey = new
            {
                Name = "Pier_Boat_Key",
                SPTName = "exit_pmc_pier_key",
                Side = "Pmc",
                EntryPoints = "Village,Riverside",
                Chance = 75,
                ChancePVE = 100,
                MinTime = 0,
                MaxTime = 0,
                PlayersCount = 0,
                ExfiltrationTime = 15,
                ExfiltrationTimePVE = 10,
                ExfiltrationType = "SharedTimer",
                PassageRequirement = "Reference",
                RequirementTip = "EXFIL_Item",
                Id = TestSptDataBuilder.Dorm206KeyId.Value,
                Count = 1,
                RequiredSlot = "Pockets",
                EventAvailable = false,
            };

            var allExtractScav = new
            {
                Name = "Ruined_House_Fence",
                SPTName = "exit_scav_fence",
                Side = "Scav",
                EntryPoints = "ScavZone",
                Chance = 100,
                MinTime = 0,
                MaxTime = 0,
                PlayersCount = 0,
                ExfiltrationTime = 7,
                ExfiltrationType = "Individual",
                PassageRequirement = "None",
                RequirementTip = "",
                Id = "",
                Count = 0,
                EventAvailable = false,
            };

            var allExtracts = shuffled
                ? new object[] { allExtractScav, allExtractKey }
                : new object[] { allExtractKey, allExtractScav };

            File.WriteAllText(
                Path.Combine(rootDir, "database", "locations", "shoreline", "allExtracts.json"),
                System.Text.Json.JsonSerializer.Serialize(allExtracts),
                new UTF8Encoding(false));
        }

        WriteSpt50Locations(dirA, shuffled: false);
        WriteSpt50Locations(dirB, shuffled: true);

        var snapA = SptDataLoader.LoadFromDirectory(dirA);
        var snapB = SptDataLoader.LoadFromDirectory(dirB);

        // Blank HighLevelLocationId normalized to null
        Assert.Null(snapA.Locations["terminal"].Base.HighLevelLocationId);

        var shore = snapA.Locations["shoreline"];
        Assert.True(shore.Base.LockedByQuest);
        Assert.True(shore.Base.HiddenWhenLockedByQuest);
        Assert.Equal("sandbox", shore.Base.HighLevelLocationId);
        Assert.True(shore.Base.IsSecret);
        Assert.False(shore.Base.Locked);
        Assert.False(shore.Base.SafeLocation);
        Assert.True(shore.Base.DisabledForScav);
        Assert.True(shore.Base.Insurance);
        Assert.True(shore.Base.EnableCoop);
        Assert.Equal(45, shore.Base.EscapeTimeLimit);
        Assert.Equal(40, shore.Base.EscapeTimeLimitPvE);
        Assert.Equal(35, shore.Base.EscapeTimeLimitCoop);
        Assert.Equal(26, shore.Base.BotMax);
        Assert.Equal(22, shore.Base.BotMaxPvE);
        Assert.Equal(10, shore.Base.RequiredPlayerLevelMin);
        Assert.Equal(80, shore.Base.RequiredPlayerLevelMax);
        Assert.Equal(1.25, shore.Base.GlobalContainerChanceModifier);
        Assert.False(shore.Base.ForceOfflineRaidInPvE);
        Assert.True(shore.Base.ForceOnlineRaidInPvE);
        Assert.True(shore.Base.SavageForceOfflineRaidInPvE);
        Assert.False(shore.Base.SavageForceOnlineRaidInPvE);

        // AccessRequirements sorted by mode key & MongoId (empty transit_PVE omitted)
        Assert.Equal(["menu_PVE", "transit_PVP"], shore.Base.AccessRequirements.Keys.ToArray());
        Assert.Equal(2, shore.Base.AccessRequirements["menu_PVE"][TestSptDataBuilder.Dorm206KeyId]);
        Assert.Equal(1, shore.Base.AccessRequirements["transit_PVP"][TestSptDataBuilder.Dorm206KeyId]);
        Assert.Equal(25000, shore.Base.AccessRequirements["transit_PVP"][TestSptDataBuilder.RoubleItemId]);

        var resolver = new SptNameResolver(snapA);
        Assert.Equal("Dorm room 206 key", resolver.GetItemName(TestSptDataBuilder.Dorm206KeyId));
        Assert.Equal("Encrypted Cassette", resolver.GetItemName(TestSptDataBuilder.EncryptedCassetteItemId));

        // BossSpawns sorted deterministically (bossPartisan before bossSanitar)
        Assert.Equal(2, shore.BossSpawns.Count);
        Assert.Equal("bossPartisan", shore.BossSpawns[0].BossName);
        Assert.True(shore.BossSpawns[0].DependKarma);
        Assert.True(shore.BossSpawns[0].DependKarmaPvE);
        Assert.Empty(shore.BossSpawns[0].Supports);

        Assert.Equal("bossSanitar", shore.BossSpawns[1].BossName);
        Assert.Equal(["pve", "regular"], shore.BossSpawns[1].SpawnModes.ToArray());
        Assert.Equal(2, shore.BossSpawns[1].Supports.Count);
        Assert.Equal("followerSanitar", shore.BossSpawns[1].Supports[0].BossEscortType);
        Assert.Equal(["hard", "normal"], shore.BossSpawns[1].Supports[0].BossEscortDifficult.ToArray());
        Assert.Equal("2,3", shore.BossSpawns[1].Supports[0].BossEscortAmount);

        // Extracts: exits, secretExits, allExtracts
        Assert.Equal(2, shore.Extracts.Exits.Count);
        var paidExit = Assert.Single(shore.Extracts.Exits, e => e.Name == "Shoreline_V-Ex");
        Assert.Equal(TestSptDataBuilder.RoubleItemId, paidExit.RequiredItemId);
        Assert.Equal(5000, paidExit.Count);
        Assert.Equal(4000, paidExit.CountPvE);
        Assert.Null(paidExit.RequiredSlot);

        Assert.Equal(2, shore.Extracts.SecretExits.Count);
        var cassetteSecret = Assert.Single(shore.Extracts.SecretExits, s => s.Name == "shoreline_secret_smuggler_boat");
        Assert.Equal(TestSptDataBuilder.EncryptedCassetteItemId, cassetteSecret.ItemId);
        Assert.True(cassetteSecret.EligibleForPmc);
        Assert.False(cassetteSecret.EligibleForScav);

        Assert.Equal(2, shore.Extracts.AllExtracts.Count);
        var pierAll = Assert.Single(shore.Extracts.AllExtracts, e => e.Name == "Pier_Boat_Key");
        Assert.Equal(TestSptDataBuilder.Dorm206KeyId, pierAll.RequiredItemId);
        Assert.Equal("Pmc", pierAll.Side);
        Assert.Equal("Pockets", pierAll.RequiredSlot);

        // Tier 2: Hideout, Globals, and Bots hydrated and normalized identically across A & shuffled B
        Assert.Equal("Workbench", resolver.GetHideoutAreaName(10));
        Assert.True(snapA.Hideout.Areas.ContainsKey(TestSptDataBuilder.HideoutAreaWorkbenchId));
        Assert.True(snapA.Hideout.Recipes.ContainsKey(TestSptDataBuilder.HideoutRecipeRifleId));
        Assert.True(snapA.Hideout.ScavRecipes.ContainsKey(TestSptDataBuilder.HideoutScavRecipeId));
        Assert.True(snapA.Hideout.CustomisationGlobals.ContainsKey(TestSptDataBuilder.HideoutCustomisationFloorId));
        Assert.True(snapA.Hideout.CustomisationSlots.ContainsKey(TestSptDataBuilder.HideoutCustomisationSlotId));
        Assert.True(snapA.Globals.Mastering.ContainsKey("CustomRifle"));
        Assert.Equal(TestSptDataBuilder.WeaponItemId, snapA.Globals.ItemPresets[TestSptDataBuilder.GlobalWeaponPresetId].RootTpl);
        Assert.True(snapA.Bots.Types.ContainsKey("assault"));
        Assert.Empty(snapA.Bots.Types["assault"].Generation["grenades"].Whitelist);
        Assert.Empty(snapB.Bots.Types["assault"].Generation["grenades"].Whitelist);

        // Byte-identical gzip round-trip & shuffle parity
        using var msA = new MemoryStream();
        using var msB = new MemoryStream();
        using var msReloaded = new MemoryStream();
        SnapshotCodec.Save(snapA, msA);
        SnapshotCodec.Save(snapB, msB);

        msA.Position = 0;
        var reloadedA = SnapshotCodec.Load(msA);
        SnapshotCodec.Save(reloadedA, msReloaded);

        var jsonA = DecompressUtf8(msA.ToArray());
        var jsonB = DecompressUtf8(msB.ToArray());
        var jsonReloaded = DecompressUtf8(msReloaded.ToArray());

        Assert.Equal(jsonA, jsonB);
        Assert.Equal(jsonA, jsonReloaded);
    }

    [Fact]
    public void Loader_AutoResolves_Spt311_Spt50_InstallRoot_And_DirectDatabase_Layouts_Identically()
    {
        using var canonicalBuilder = new TestSptDataBuilder();
        var canonicalDir = canonicalBuilder.BuildDefaultDataset();
        var canonicalSnap = InputSourceResolver.Resolve(canonicalDir);

        using var msCanonical = new MemoryStream();
        SnapshotCodec.Save(canonicalSnap, msCanonical);
        var canonicalJson = DecompressUtf8(msCanonical.ToArray());

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_layouts_{Guid.NewGuid():N}");
        try
        {
            // 1. SPT 3.11 layout: <install>/SPT_Data/Server/{database,configs}
            var spt311Install = Path.Combine(tempRoot, "spt311");
            CopyDirectory(canonicalDir, Path.Combine(spt311Install, "SPT_Data", "Server"));

            // 2. SPT 5.0 runtime layout: <install>/SPT_Runtime/SPT_Data/{database,configs}
            var spt50Install = Path.Combine(tempRoot, "spt50");
            CopyDirectory(canonicalDir, Path.Combine(spt50Install, "SPT_Runtime", "SPT_Data"));

            // 3. Legacy 3.x Aki_Data layout: <install>/Aki_Data/Server/{database,configs}
            var akiInstall = Path.Combine(tempRoot, "aki3x");
            CopyDirectory(canonicalDir, Path.Combine(akiInstall, "Aki_Data", "Server"));

            string[] candidateInputs =
            [
                spt311Install,
                Path.Combine(spt311Install, "SPT_Data"),
                Path.Combine(spt311Install, "SPT_Data", "Server"),
                Path.Combine(spt311Install, "SPT_Data", "Server", "database"),
                spt50Install,
                Path.Combine(spt50Install, "SPT_Runtime"),
                akiInstall,
                Path.Combine(akiInstall, "Aki_Data"),
                Path.Combine(canonicalDir, "database"),
            ];

            foreach (var input in candidateInputs)
            {
                var snap = InputSourceResolver.Resolve(input);
                Assert.NotEmpty(snap.Configs);

                using var ms = new MemoryStream();
                SnapshotCodec.Save(snap, ms);
                Assert.Equal(canonicalJson, DecompressUtf8(ms.ToArray()));
            }

            var emptyUnrelated = Path.Combine(tempRoot, "empty_folder");
            Directory.CreateDirectory(emptyUnrelated);
            var ex = Assert.Throws<DirectoryNotFoundException>(() => InputSourceResolver.Resolve(emptyUnrelated));
            Assert.Contains("SPT_Data", ex.Message, StringComparison.Ordinal);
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
    public void Loader_Handles_Modded_311_ArrayProduction_ScavCaseFallback_StringComposedKey_And_BlankOptionalInts()
    {
        using var builder = new TestSptDataBuilder();
        var dir = builder.BuildDefaultDataset();

        // 1. Blank optional int strings across items, traders, and quests
        var itemsPath = Path.Combine(dir, "database", "templates", "items.json");
        using (var itemsDoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(itemsPath)))
        {
            var dict = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(itemsDoc.RootElement.GetRawText())!;
            dict[TestSptDataBuilder.Id(0x99).Value] = System.Text.Json.JsonElement.Parse(
                $$"""
                {
                  "_id": "{{TestSptDataBuilder.Id(0x99)}}",
                  "_name": "blank_int_item",
                  "_parent": "{{TestSptDataBuilder.RootNodeId}}",
                  "_type": "Item",
                  "_props": {
                    "Width": "",
                    "Height": "   ",
                    "MaximumNumberOfUsage": ""
                  }
                }
                """);
            File.WriteAllText(itemsPath, System.Text.Json.JsonSerializer.Serialize(dict), new UTF8Encoding(false));
        }

        var praporBasePath = Path.Combine(dir, "database", "traders", TestSptDataBuilder.TraderPraporId.Value, "base.json");
        var praporBaseText = File.ReadAllText(praporBasePath)
            .Replace("\"price_rate\": 0", "\"price_rate\": \"\"", StringComparison.Ordinal);
        File.WriteAllText(praporBasePath, praporBaseText, new UTF8Encoding(false));

        // 2. Top-level array production.json + separate hideout/scavcase.json fallback
        var prodPath = Path.Combine(dir, "database", "hideout", "production.json");
        using (var prodDoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(prodPath)))
        {
            var recipesJson = prodDoc.RootElement.GetProperty("recipes").GetRawText();
            var scavJson = prodDoc.RootElement.GetProperty("scavRecipes").GetRawText();
            File.WriteAllText(prodPath, recipesJson, new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(dir, "database", "hideout", "scavcase.json"),
                scavJson,
                new UTF8Encoding(false));
        }

        // 3. Asymmetric string vs object composedKey in looseLoot.json
        var loosePath = Path.Combine(dir, "database", "locations", "terminal", "looseLoot.json");
        File.WriteAllText(
            loosePath,
            $$"""
            {
              "spawnpoints": [
                {
                  "locationId": "term_sp_1",
                  "probability": 0.5,
                  "template": {
                    "Id": "term_loot_1",
                    "IsAlwaysSpawn": false,
                    "Items": [
                      { "_id": "{{TestSptDataBuilder.Id(0xe1)}}", "_tpl": "{{TestSptDataBuilder.Dorm206KeyId}}", "composedKey": { "key": "ck_obj_to_str" } }
                    ]
                  },
                  "itemDistribution": [
                    { "composedKey": "ck_obj_to_str", "relativeProbability": 10 }
                  ]
                },
                {
                  "locationId": "term_sp_2",
                  "probability": 0.5,
                  "template": {
                    "Id": "term_loot_2",
                    "IsAlwaysSpawn": false,
                    "Items": [
                      { "_id": "{{TestSptDataBuilder.Id(0xe2)}}", "_tpl": "{{TestSptDataBuilder.AmmoItemId}}", "composedKey": "ck_str_to_obj" }
                    ]
                  },
                  "itemDistribution": [
                    { "composedKey": { "key": "ck_str_to_obj" }, "relativeProbability": 10 }
                  ]
                }
              ],
              "spawnpointsForced": []
            }
            """,
            new UTF8Encoding(false));

        var snap = SptDataLoader.LoadFromDirectory(dir);

        var blankItem = snap.Items[TestSptDataBuilder.Id(0x99)];
        Assert.Null(blankItem.Width);
        Assert.Null(blankItem.Height);
        Assert.Null(blankItem.MaxUses);
        Assert.Equal(0, snap.Traders[TestSptDataBuilder.TraderPraporId].Base.Repair!.PriceRate);

        Assert.True(snap.Hideout.Recipes.ContainsKey(TestSptDataBuilder.HideoutRecipeRifleId));
        Assert.True(snap.Hideout.ScavRecipes.ContainsKey(TestSptDataBuilder.HideoutScavRecipeId));

        var termLoose = snap.Locations["terminal"].LooseLoot.Spawnpoints;
        Assert.Equal(0.5, termLoose[TestSptDataBuilder.Dorm206KeyId].ExpectedSpawns);
        Assert.Equal(0.5, termLoose[TestSptDataBuilder.AmmoItemId].ExpectedSpawns);
    }

    [Fact]
    public void SnapshotCodec_Rejects_NonGzip_File_With_Actionable_Path_And_Snapshot_Hint()
    {
        var plainJsonPath = Path.Combine(Path.GetTempPath(), $"not_a_snapshot_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(plainJsonPath, """{"schemaVersion": 2}""", new UTF8Encoding(false));
            var ex = Assert.Throws<InvalidDataException>(() => InputSourceResolver.Resolve(plainJsonPath));
            Assert.Contains(Path.GetFileName(plainJsonPath), ex.Message, StringComparison.Ordinal);
            Assert.Contains(".json.gz", ex.Message, StringComparison.Ordinal);
            Assert.Contains("spt-data-diff snapshot", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(plainJsonPath))
            {
                File.Delete(plainJsonPath);
            }
        }
    }

    [Fact]
    public void Loader_And_SnapshotCodec_Load_Optional_Customization_Retain_Locales_Coalesce_Legacy_V2_And_Skip_Snapshot_Artifact()
    {
        using var builder = new TestSptDataBuilder();
        var dir = builder.BuildDefaultDataset();

        var snap = SptDataLoader.LoadFromDirectory(dir);
        Assert.Equal(3, snap.Customization.Count);

        var rootNode = snap.Customization[TestSptDataBuilder.CustomizationRootNodeId];
        Assert.Null(rootNode.ParentId);
        Assert.Equal("Node", rootNode.Type);
        Assert.Equal("UpperBody", rootNode.Name);

        var standaloneShirt = snap.Customization[TestSptDataBuilder.StandaloneCustShirtId];
        Assert.Equal(TestSptDataBuilder.CustomizationRootNodeId, standaloneShirt.ParentId);
        Assert.Equal(TestSptDataBuilder.CustProtoId, standaloneShirt.ProtoId);
        Assert.Equal("Item", standaloneShirt.Type);
        var shirtPropKeys = standaloneShirt.Props.EnumerateObject().Select(static p => p.Name).ToArray();
        Assert.Equal(["AvailableAsDefault", "BodyPart", "Side"], shirtPropKeys);

        // Standalone customization Name and ShortName retained even when absent from configs/*.json
        Assert.Equal("BEAR Summer Field", snap.Locales[$"{TestSptDataBuilder.StandaloneCustShirtId} Name"]);
        Assert.Equal("Summer Field", snap.Locales[$"{TestSptDataBuilder.StandaloneCustShirtId} ShortName"]);

        var resolver = new SptNameResolver(snap);
        Assert.Equal("BEAR Summer Field", resolver.GetCustomizationName(TestSptDataBuilder.StandaloneCustShirtId));
        Assert.Equal("UpperBody", resolver.GetCustomizationName(TestSptDataBuilder.CustomizationRootNodeId));

        // Uncompressed SptSnapshot JSON containing "customization" must be auto-skipped by ModDirectoryScanner
        using var msPopulated = new MemoryStream();
        SnapshotCodec.Save(snap, msPopulated);
        var populatedSnapshotJson = DecompressUtf8(msPopulated.ToArray());
        Assert.Contains("\"customization\":", populatedSnapshotJson, StringComparison.Ordinal);

        var tempScanDir = Path.Combine(Path.GetTempPath(), $"spt_snap_artifact_scan_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempScanDir);
        try
        {
            File.WriteAllText(Path.Combine(tempScanDir, "uncompressed-v2-snapshot.json"), populatedSnapshotJson, new UTF8Encoding(false));
            var scanResult = SptDataDiff.Core.Impact.ModDirectoryScanner.ScanDirectories([tempScanDir]);
            Assert.Equal(0, scanResult.ScannedFileCount);
            Assert.Equal(1, scanResult.SkippedGeneratedFileCount);
            Assert.Empty(scanResult.ReferencesById);
        }
        finally
        {
            Directory.Delete(tempScanDir, recursive: true);
        }

        // Directory without optional customization.json loads empty Customization and matches reloaded .v2.json.gz AND legacy .v2.json.gz without "customization"
        using var noCustBuilder = new TestSptDataBuilder();
        var noCustDir = noCustBuilder.BuildDefaultDataset();
        File.Delete(Path.Combine(noCustDir, "database", "templates", "customization.json"));
        File.WriteAllText(
            Path.Combine(noCustDir, "configs", "pmc.json"),
            """{ "customOutfits": {} }""",
            new UTF8Encoding(false));

        var noCustSnap = SptDataLoader.LoadFromDirectory(noCustDir);
        Assert.Empty(noCustSnap.Customization);

        using var msNoCustDir = new MemoryStream();
        SnapshotCodec.Save(noCustSnap, msNoCustDir);
        var noCustJson = DecompressUtf8(msNoCustDir.ToArray());

        // Simulate a legacy 0.4.0 .v2.json.gz snapshot where the root "customization" property is completely omitted
        using var docNoCust = System.Text.Json.JsonDocument.Parse(noCustJson);
        using var legacyBuffer = new MemoryStream();
        using (var legacyGz = new GZipStream(legacyBuffer, CompressionMode.Compress, leaveOpen: true))
        using (var writer = new System.Text.Json.Utf8JsonWriter(legacyGz))
        {
            writer.WriteStartObject();
            foreach (var prop in docNoCust.RootElement.EnumerateObject())
            {
                if (string.Equals(prop.Name, "customization", StringComparison.Ordinal))
                {
                    continue;
                }

                prop.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        legacyBuffer.Position = 0;
        var loadedLegacy = SnapshotCodec.Load(legacyBuffer);
        Assert.NotNull(loadedLegacy.Customization);
        Assert.Empty(loadedLegacy.Customization);

        using var msResavedLegacy = new MemoryStream();
        SnapshotCodec.Save(loadedLegacy, msResavedLegacy);
        Assert.Equal(noCustJson, DecompressUtf8(msResavedLegacy.ToArray()));

        // Explicit "customization": null also coalesces to empty, while corrupt customization entries fail loudly with InvalidDataException
        var explicitNullJson = noCustJson.Replace("\"customization\":{}", "\"customization\":null", StringComparison.Ordinal);
        using (var nullCustStream = CompressUtf8(explicitNullJson))
        {
            var loadedNullCust = SnapshotCodec.Load(nullCustStream);
            Assert.Empty(loadedNullCust.Customization);
        }

        var nullEntryJson = noCustJson.Replace(
            "\"customization\":{}",
            $"\"customization\":{{\"{TestSptDataBuilder.StandaloneCustShirtId}\":null}}",
            StringComparison.Ordinal);
        using (var badEntryStream = CompressUtf8(nullEntryJson))
        {
            Assert.Throws<InvalidDataException>(() => SnapshotCodec.Load(badEntryStream));
        }

        var nonObjectPropsJson = noCustJson.Replace(
            "\"customization\":{}",
            $"\"customization\":{{\"{TestSptDataBuilder.StandaloneCustShirtId}\":{{\"id\":\"{TestSptDataBuilder.StandaloneCustShirtId}\",\"name\":\"bad\",\"type\":\"Item\",\"props\":[]}}}}",
            StringComparison.Ordinal);
        using (var badPropsStream = CompressUtf8(nonObjectPropsJson))
        {
            Assert.Throws<InvalidDataException>(() => SnapshotCodec.Load(badPropsStream));
        }
    }

    [Fact]
    public void SptDataLoader_Loads_Sibling_Runtime_SptLogger_Across_All_Entry_Layouts_And_Never_Leaks_From_Unrelated_Parents()
    {
        using var canonicalBuilder = new TestSptDataBuilder();
        var canonicalDir = canonicalBuilder.BuildDefaultDataset();

        const string loggerJson416 = """
        {
          "loggers": [
            {
              "type": "Console",
              "logLevel": "Information",
              "filters": [
                { "type": "Exclude", "name": "Microsoft.*", "matchingType": "Regex" }
              ]
            }
          ]
        }
        """;

        const string loggerJson417 = """
        {
          "loggers": [
            {
              "type": "Console",
              "logLevel": "Information",
              "filters": [
                { "type": "Exclude", "name": "Microsoft.*", "matchingType": "Regex", "maxLogLevel": "Warning" }
              ]
            }
          ]
        }
        """;

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_runtime_logger_{Guid.NewGuid():N}");
        try
        {
            // 1. SPT 4.x/5.0 layout: <install>/SPT_Runtime/{sptLogger.json, SPT_Data/{configs,database}}
            var install416 = Path.Combine(tempRoot, "install416");
            var runtime416 = Path.Combine(install416, "SPT_Runtime");
            var sptData416 = Path.Combine(runtime416, "SPT_Data");
            CopyDirectory(canonicalDir, sptData416);
            File.WriteAllText(Path.Combine(runtime416, "sptLogger.json"), loggerJson416, new UTF8Encoding(false));

            var install417 = Path.Combine(tempRoot, "install417");
            var runtime417 = Path.Combine(install417, "SPT_Runtime");
            var sptData417 = Path.Combine(runtime417, "SPT_Data");
            CopyDirectory(canonicalDir, sptData417);
            File.WriteAllText(Path.Combine(runtime417, "sptLogger.json"), loggerJson417, new UTF8Encoding(false));

            string[] entryPoints416 =
            [
                install416,
                runtime416,
                sptData416,
                Path.Combine(sptData416, "database"),
            ];

            string? expected416Json = null;
            foreach (var entry in entryPoints416)
            {
                var snap = InputSourceResolver.Resolve(entry);
                Assert.True(snap.Configs.ContainsKey("sptLogger.json"), $"Expected sptLogger.json from '{entry}'.");

                using var ms = new MemoryStream();
                SnapshotCodec.Save(snap, ms);
                var json = DecompressUtf8(ms.ToArray());
                expected416Json ??= json;
                Assert.Equal(expected416Json, json);
            }

            // Round-trip snap <-> dir diff between 4.1.6 and 4.1.7 emits exact maxLogLevel addition
            var snap416 = InputSourceResolver.Resolve(install416);
            var snap417 = InputSourceResolver.Resolve(install417);
            using var ms416 = new MemoryStream();
            SnapshotCodec.Save(snap416, ms416);
            ms416.Position = 0;
            var reloaded416 = SnapshotCodec.Load(ms416);

            Assert.False(SptDiffEngine.Diff(reloaded416, snap416).HasSectionChanges);
            var upgradeReport = SptDiffEngine.Diff(reloaded416, snap417);
            var loggerFileDiff = Assert.Single(upgradeReport.Configs!.ModifiedFiles, f => f.FileName == "sptLogger.json");
            var change = Assert.Single(loggerFileDiff.Changes);
            Assert.Equal("loggers[0].filters[0].maxLogLevel", change.Path);
            Assert.Equal(JsonChangeKind.Added, change.Kind);
            Assert.Equal("Warning", change.AfterValue?.GetString());

            // 2. Non-SPT_Data folder must NOT pick up a stray sptLogger.json in its parent directory
            var strayParent = Path.Combine(tempRoot, "stray_parent");
            var standaloneData = Path.Combine(strayParent, "custom_data_dir");
            CopyDirectory(canonicalDir, standaloneData);
            File.WriteAllText(Path.Combine(strayParent, "sptLogger.json"), loggerJson416, new UTF8Encoding(false));

            var standaloneSnap = InputSourceResolver.Resolve(standaloneData);
            Assert.False(standaloneSnap.Configs.ContainsKey("sptLogger.json"));

            // 3. Explicit configs/sptLogger.json takes precedence over sibling SPT_Runtime/sptLogger.json
            File.WriteAllText(Path.Combine(sptData416, "configs", "sptLogger.json"), loggerJson417, new UTF8Encoding(false));
            var overrideSnap = InputSourceResolver.Resolve(install416);
            Assert.False(SptDiffEngine.Diff(overrideSnap, snap417).HasSectionChanges);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static MemoryStream CompressUtf8(string json)
    {
        var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionMode.Compress, leaveOpen: true))
        {
            gz.Write(Encoding.UTF8.GetBytes(json));
        }

        ms.Position = 0;
        return ms;
    }

    private static void CopyDirectory(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destinationDir, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            CopyDirectory(subDir, Path.Combine(destinationDir, Path.GetFileName(subDir)));
        }
    }

    private static string DecompressUtf8(byte[] gzipBytes)
    {
        using var input = new MemoryStream(gzipBytes);
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gz, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
