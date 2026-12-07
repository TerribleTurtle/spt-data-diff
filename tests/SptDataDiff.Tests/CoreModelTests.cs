using System.Globalization;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Impact;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Rendering;
using SptDataDiff.Core.Resolution;

namespace SptDataDiff.Tests;

public sealed class CoreModelTests
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static MongoId FakeId(int index) =>
        MongoId.Parse($"10000000000000000000{index:x4}");

    private static JsonElement EmptyProps()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }

    private static ItemTemplate MakeItem(MongoId id, string name, MongoId? parentId, string type = "Item") =>
        new(
            Id: id,
            Name: name,
            ParentId: parentId,
            Type: type,
            ProtoId: null,
            Width: 1,
            Height: 1,
            QuestItem: false,
            RarityPvE: null,
            MaxUses: null,
            CanSellOnRagfair: true,
            CanRequireOnRagfair: true,
            Grids: [],
            Props: EmptyProps());

    private static SptSnapshot EmptySnapshot(
        IReadOnlyDictionary<string, string>? locales = null,
        IReadOnlyDictionary<MongoId, ItemTemplate>? items = null,
        IReadOnlyDictionary<string, LocationData>? locations = null,
        IReadOnlyDictionary<MongoId, QuestEntry>? quests = null,
        IReadOnlyDictionary<MongoId, TraderEntry>? traders = null) =>
        new(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            Locales: locales ?? new Dictionary<string, string>(StringComparer.Ordinal),
            Items: items ?? new Dictionary<MongoId, ItemTemplate>(),
            Economy: new EconomySection(
                new Dictionary<MongoId, HandbookCategory>(),
                new Dictionary<MongoId, HandbookItem>(),
                new Dictionary<MongoId, double>()),
            Configs: new Dictionary<string, JsonElement>(StringComparer.Ordinal),
            Locations: locations ?? new Dictionary<string, LocationData>(StringComparer.Ordinal),
            Quests: quests ?? new Dictionary<MongoId, QuestEntry>(),
            Traders: traders ?? new Dictionary<MongoId, TraderEntry>(),
            Hideout: HideoutSection.Empty,
            Globals: GlobalsSection.Empty,
            Bots: BotsSection.Empty);

    [Fact]
    public void MongoId_Validates_Normalizes_Compares_And_RoundTrips_Json()
    {
        Assert.True(default(MongoId).IsEmpty);
        Assert.Equal(string.Empty, default(MongoId).Value);

        Assert.True(MongoId.TryParse("1000000000000000000000AB", out var upper));
        Assert.Equal("1000000000000000000000ab", upper.Value);
        Assert.False(upper.IsEmpty);

        var lower = MongoId.Parse("1000000000000000000000ab");
        var smaller = MongoId.Parse("100000000000000000000001");
        Assert.Equal(lower, upper);
        Assert.True(smaller < lower);
        Assert.True(smaller <= lower);
        Assert.True(lower > smaller);
        Assert.True(lower >= upper);

        Assert.False(MongoId.TryParse((string?)null, out _));
        Assert.False(MongoId.TryParse(string.Empty, out _));
        Assert.False(MongoId.TryParse("10000000000000000000001", out _));
        Assert.False(MongoId.TryParse("1000000000000000000000001", out _));
        Assert.False(MongoId.TryParse("1000000000000000000000zz", out _));

        var map = new Dictionary<MongoId, int> { [smaller] = 10, [upper] = 20 };
        var json = JsonSerializer.Serialize(map, JsonOpts);
        var roundTripped = JsonSerializer.Deserialize<Dictionary<MongoId, int>>(json, JsonOpts);
        Assert.NotNull(roundTripped);
        Assert.Equal(10, roundTripped[smaller]);
        Assert.Equal(20, roundTripped[lower]);
    }

    [Fact]
    public void TemplateHierarchy_Resolves_By_Id_InternalName_And_EnName_Across_Before_Union_After()
    {
        var rootId = FakeId(1);
        var keyNodeId = FakeId(2);
        var mechKeyNodeId = FakeId(3);
        var dormKeyId = FakeId(4);
        var reparentedId = FakeId(5);
        var unrelatedId = FakeId(6);

        var beforeItems = new Dictionary<MongoId, ItemTemplate>
        {
            [rootId] = MakeItem(rootId, "Item", null, "Node"),
            [keyNodeId] = MakeItem(keyNodeId, "Key", rootId, "Node"),
            [mechKeyNodeId] = MakeItem(mechKeyNodeId, "KeyMechanical", keyNodeId, "Node"),
            [dormKeyId] = MakeItem(dormKeyId, "key_dorm_206", mechKeyNodeId, "Item"),
            [reparentedId] = MakeItem(reparentedId, "key_old_moved_out", mechKeyNodeId, "Item"),
            [unrelatedId] = MakeItem(unrelatedId, "barter_bolts", rootId, "Item"),
        };

        var afterKeyCardId = FakeId(7);
        var afterItems = new Dictionary<MongoId, ItemTemplate>
        {
            [rootId] = MakeItem(rootId, "Item", null, "Node"),
            [keyNodeId] = MakeItem(keyNodeId, "Key", rootId, "Node"),
            [mechKeyNodeId] = MakeItem(mechKeyNodeId, "KeyMechanical", keyNodeId, "Node"),
            [dormKeyId] = MakeItem(dormKeyId, "key_dorm_206", mechKeyNodeId, "Item"),
            [reparentedId] = MakeItem(reparentedId, "key_old_moved_out", rootId, "Item"),
            [afterKeyCardId] = MakeItem(afterKeyCardId, "keycard_new", keyNodeId, "Item"),
            [unrelatedId] = MakeItem(unrelatedId, "barter_bolts", rootId, "Item"),
        };

        var before = EmptySnapshot(
            locales: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"{keyNodeId} Name"] = "Keys",
                [$"{mechKeyNodeId} Name"] = "Mechanical keys",
            },
            items: beforeItems);
        var after = EmptySnapshot(
            locales: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"{keyNodeId} Name"] = "Keys",
                [$"{mechKeyNodeId} Name"] = "Mechanical keys",
            },
            items: afterItems);

        var hierarchy = TemplateHierarchy.FromSnapshots(before, after);

        // Matches by _name ("Key"), retains both Node and Item IDs, and unions before + after lineages
        var byName = hierarchy.ResolveSubtree("key");
        Assert.Equal(
            new HashSet<MongoId> { keyNodeId, mechKeyNodeId, dormKeyId, reparentedId, afterKeyCardId },
            byName);

        // Matches by EnName ("Mechanical keys")
        var byEnName = hierarchy.ResolveSubtree("Mechanical keys");
        Assert.Equal(
            new HashSet<MongoId> { mechKeyNodeId, dormKeyId, reparentedId },
            byEnName);

        // Matches by 24-hex MongoId
        var byId = hierarchy.ResolveSubtree(keyNodeId.Value);
        Assert.Equal(byName, byId);
    }

    [Fact]
    public void TemplateHierarchy_Handles_Cycles_And_Enforces_32_Hop_Cap()
    {
        var items = new Dictionary<MongoId, ItemTemplate>();

        // 2-node cycle A <-> B
        var cycleA = FakeId(100);
        var cycleB = FakeId(101);
        var childOfCycle = FakeId(102);
        items[cycleA] = MakeItem(cycleA, "CycleRoot", cycleB, "Node");
        items[cycleB] = MakeItem(cycleB, "CyclePeer", cycleA, "Node");
        items[childOfCycle] = MakeItem(childOfCycle, "CycleChild", cycleB, "Item");

        // Chain of 35 nodes: hop 0 (chainRoot) -> hop 1 -> ... -> hop 32 (included) -> hop 33 (excluded)
        var chainIds = Enumerable.Range(200, 35).Select(FakeId).ToArray();
        items[chainIds[0]] = MakeItem(chainIds[0], "DeepRoot", null, "Node");
        for (var hop = 1; hop < chainIds.Length; hop++)
        {
            items[chainIds[hop]] = MakeItem(chainIds[hop], $"Hop_{hop}", chainIds[hop - 1], hop == 34 ? "Item" : "Node");
        }

        var hierarchy = TemplateHierarchy.FromSnapshot(EmptySnapshot(items: items));

        var cycleSubtree = hierarchy.ResolveSubtree("CycleRoot");
        Assert.Contains(cycleA, cycleSubtree);
        Assert.Contains(cycleB, cycleSubtree);
        Assert.Contains(childOfCycle, cycleSubtree);

        var deepSubtree = hierarchy.ResolveSubtree("DeepRoot");
        Assert.Contains(chainIds[0], deepSubtree);
        Assert.Contains(chainIds[32], deepSubtree);
        Assert.DoesNotContain(chainIds[33], deepSubtree);
        Assert.DoesNotContain(chainIds[34], deepSubtree);
    }

    [Fact]
    public void TemplateHierarchy_Prefers_Node_Over_SameNamed_Item_And_Falls_Back_To_Item_When_No_Node_Matches()
    {
        var rootId = FakeId(300);
        var lootContainerNodeId = FakeId(301);
        var ammoBoxNodeId = FakeId(302);
        var woodenAmmoBoxItemId = FakeId(303);
        var bpAmmoPackItemId = FakeId(304);

        var items = new Dictionary<MongoId, ItemTemplate>
        {
            [rootId] = MakeItem(rootId, "Item", null, "Node"),
            [lootContainerNodeId] = MakeItem(lootContainerNodeId, "LootContainer", rootId, "Node"),
            [ammoBoxNodeId] = MakeItem(ammoBoxNodeId, "AmmoBox", rootId, "Node"),
            [woodenAmmoBoxItemId] = MakeItem(woodenAmmoBoxItemId, "AmmoBox", lootContainerNodeId, "Item"),
            [bpAmmoPackItemId] = MakeItem(bpAmmoPackItemId, "ammo_box_545x39_bp", ammoBoxNodeId, "Item"),
        };

        var snapshot = EmptySnapshot(
            locales: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"{ammoBoxNodeId} Name"] = "Ammo container",
                [$"{woodenAmmoBoxItemId} Name"] = "Wooden ammo box",
            },
            items: items);

        var hierarchy = TemplateHierarchy.FromSnapshot(snapshot);

        // "AmmoBox" matches both the AmmoBox category Node and the Wooden ammo box Item (_name: "AmmoBox");
        // ResolveMatchingRoots and ResolveSubtree must prefer the Node and exclude the LootContainer Item.
        Assert.Equal(new HashSet<MongoId> { ammoBoxNodeId }, hierarchy.ResolveMatchingRoots("AmmoBox"));
        Assert.Equal(new HashSet<MongoId> { ammoBoxNodeId }, hierarchy.ResolveMatchingRoots("ammobox"));
        Assert.Equal(
            new HashSet<MongoId> { ammoBoxNodeId, bpAmmoPackItemId },
            hierarchy.ResolveSubtree("AmmoBox"));

        // When no Node matches the query, fallback to matching Item templates remains intact.
        Assert.Equal(
            new HashSet<MongoId> { woodenAmmoBoxItemId },
            hierarchy.ResolveMatchingRoots("Wooden ammo box"));
        Assert.Equal(
            new HashSet<MongoId> { woodenAmmoBoxItemId },
            hierarchy.ResolveMatchingRoots(woodenAmmoBoxItemId.Value));
    }

    [Fact]
    public void SptNameResolver_Disambiguates_Duplicate_Locations_And_Resolves_Fallbacks()
    {
        var itemWithLocale = FakeId(10);
        var itemFallbackName = FakeId(11);
        var traderPrapor = FakeId(20);
        var traderStoryteller = FakeId(21);
        var questByKey = FakeId(30);
        var questByIdLower = FakeId(31);
        var questByRaw = FakeId(32);
        var hbCatId = FakeId(40);
        var hbMissingId = FakeId(41);
        var suitId = FakeId(50);
        var achTarget = FakeId(60);
        var custTarget = FakeId(61);

        LocationData MakeLoc(string mapKey, string baseId, string rawName) =>
            new(
                mapKey,
                new LocationBase(
                    baseId,
                    mapKey,
                    rawName,
                    true,
                    false,
                    false,
                    null,
                    false,
                    false,
                    false,
                    false,
                    true,
                    false,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    1.0,
                    1.0,
                    null,
                    false,
                    false,
                    false,
                    false,
                    [],
                    [],
                    new Dictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.Ordinal)),
                new Dictionary<MongoId, StaticContainerPool>(),
                new Dictionary<string, IReadOnlyDictionary<MongoId, StaticPoolItem>>(StringComparer.Ordinal),
                new LooseLootSummary(new Dictionary<MongoId, LooseSpawnSummary>(), new Dictionary<MongoId, ForcedSpawnSummary>()),
                new StaticContainersSummary([], new Dictionary<MongoId, StaticContainerTplSummary>(), []),
                [],
                LocationExtractsSummary.Empty);

        TraderEntry MakeTrader(MongoId id, string nickname) =>
            new(
                id,
                new TraderBaseInfo(
                    nickname,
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

        QuestEntry MakeQuest(MongoId id, string rawQuestName, string nameKey, string location) =>
            new(
                id,
                rawQuestName,
                nameKey,
                traderPrapor,
                location,
                "PickUp",
                "Pmc",
                false,
                false,
                false,
                false,
                false,
                false,
                null,
                [],
                new QuestConditions([], [], [], []),
                new QuestRewards([], [], []));

        var snapshot = EmptySnapshot(
            locales: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"{itemWithLocale} Name"] = "Dorm room 206 key",
                [$"{itemWithLocale} ShortName"] = "Dorm 206",
                [$"{traderPrapor} Nickname"] = "Prapor",
                ["loc_customs Name"] = "Customs",
                ["loc_gz_low Name"] = "Ground Zero",
                ["loc_gz_high Name"] = "Ground Zero",
                ["loc_fac_day Name"] = "Factory",
                ["loc_fac_night Name"] = "Factory",
                ["loc_dev Name"] = "Arena",
                ["loc_hideout Name"] = "Arena",
                ["quest_custom_key"] = "Debut",
                [$"{questByIdLower} name"] = "Checking",
                [hbCatId.Value] = "Mechanical keys",
                [$"{suitId} Name"] = "USEC Tier 2",
                [$"{achTarget} name"] = "Welcome to Tarkov",
                [$"{custTarget} Name"] = "Summer Field Pants",
            },
            items: new Dictionary<MongoId, ItemTemplate>
            {
                [itemWithLocale] = MakeItem(itemWithLocale, "key_206", null),
                [itemFallbackName] = MakeItem(itemFallbackName, "unlocalized_key", null),
            },
            locations: new Dictionary<string, LocationData>(StringComparer.Ordinal)
            {
                ["bigmap"] = MakeLoc("bigmap", "loc_customs", "Customs"),
                ["sandbox"] = MakeLoc("sandbox", "loc_gz_low", "Sandbox"),
                ["sandbox_high"] = MakeLoc("sandbox_high", "loc_gz_high", "Sandbox"),
                ["factory4_day"] = MakeLoc("factory4_day", "loc_fac_day", "Factory"),
                ["factory4_night"] = MakeLoc("factory4_night", "loc_fac_night", "Factory"),
                ["develop"] = MakeLoc("develop", "loc_dev", "Arena"),
                ["hideout"] = MakeLoc("hideout", "loc_hideout", "Hideout"),
            },
            quests: new Dictionary<MongoId, QuestEntry>
            {
                [questByKey] = MakeQuest(questByKey, "Raw Debut", "quest_custom_key", "loc_customs"),
                [questByIdLower] = MakeQuest(questByIdLower, "Raw Checking", "missing_key", "loc_gz_high"),
                [questByRaw] = MakeQuest(questByRaw, "Fallback Quest Name", "missing_key_2", "any"),
            },
            traders: new Dictionary<MongoId, TraderEntry>
            {
                [traderPrapor] = MakeTrader(traderPrapor, "PraporRaw"),
                [traderStoryteller] = MakeTrader(traderStoryteller, "Storyteller"),
            });

        var resolver = new SptNameResolver(snapshot);

        Assert.Equal("Dorm room 206 key", resolver.GetItemName(itemWithLocale));
        Assert.Equal("Dorm 206", resolver.GetItemShortName(itemWithLocale));
        Assert.Equal("unlocalized_key", resolver.GetItemName(itemFallbackName));

        Assert.Equal("Prapor", resolver.GetTraderName(traderPrapor));
        Assert.Equal("Storyteller", resolver.GetTraderName(traderStoryteller));

        Assert.Equal("Customs", resolver.GetLocationName("bigmap"));
        Assert.Equal("Ground Zero (sandbox)", resolver.GetLocationName("sandbox"));
        Assert.Equal("Ground Zero (sandbox_high)", resolver.GetLocationName("sandbox_high"));
        Assert.Equal("Factory (factory4_day)", resolver.GetLocationName("factory4_day"));
        Assert.Equal("Factory (factory4_night)", resolver.GetLocationName("factory4_night"));
        Assert.Equal("Arena (develop)", resolver.GetLocationName("develop"));
        Assert.Equal("Arena (hideout)", resolver.GetLocationName("hideout"));

        Assert.Equal("Any", resolver.ResolveQuestLocation("any"));
        Assert.Equal("Marathon", resolver.ResolveQuestLocation("marathon"));
        Assert.Equal("Customs", resolver.ResolveQuestLocation("loc_customs"));
        Assert.Equal("Ground Zero (sandbox_high)", resolver.ResolveQuestLocation("loc_gz_high"));

        Assert.Equal("Debut", resolver.GetQuestName(questByKey));
        Assert.Equal("Checking", resolver.GetQuestName(questByIdLower));
        Assert.Equal("Fallback Quest Name", resolver.GetQuestName(questByRaw));

        Assert.Equal("Mechanical keys", resolver.GetHandbookCategoryName(hbCatId));
        Assert.Equal(hbMissingId.Value, resolver.GetHandbookCategoryName(hbMissingId));

        Assert.Equal("USEC Tier 2", resolver.GetSuitName(suitId));
        Assert.Equal("Welcome to Tarkov", resolver.GetRewardTargetName("Achievement", achTarget.Value));
        Assert.Equal("Summer Field Pants", resolver.GetRewardTargetName("CustomizationDirect", custTarget.Value));
    }

    [Fact]
    public void SptNameResolver_Resolves_LocationUnlock_TraderDialogueUnlock_And_CompletableItem_Condition_Targets()
    {
        var cassetteItemId = FakeId(70);
        var unlocalizedItemId = FakeId(71);
        var traderPrapor = FakeId(72);
        var traderStoryteller = FakeId(73);
        var orphanDialogueTrader = FakeId(74);
        var customsLocId = FakeId(75);
        var gzHighLocId = FakeId(76);
        var gzLowLocId = FakeId(77);
        var orphanLocId = FakeId(78);
        var storyQuestId = FakeId(79);
        var orphanChapterId = FakeId(80);

        LocationData MakeLoc(string mapKey, string baseId, string rawName) =>
            new(
                mapKey,
                new LocationBase(
                    baseId,
                    mapKey,
                    rawName,
                    true,
                    false,
                    false,
                    null,
                    false,
                    false,
                    false,
                    false,
                    true,
                    false,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    1.0,
                    1.0,
                    null,
                    false,
                    false,
                    false,
                    false,
                    [],
                    [],
                    new Dictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.Ordinal)),
                new Dictionary<MongoId, StaticContainerPool>(),
                new Dictionary<string, IReadOnlyDictionary<MongoId, StaticPoolItem>>(StringComparer.Ordinal),
                new LooseLootSummary(new Dictionary<MongoId, LooseSpawnSummary>(), new Dictionary<MongoId, ForcedSpawnSummary>()),
                new StaticContainersSummary([], new Dictionary<MongoId, StaticContainerTplSummary>(), []),
                [],
                LocationExtractsSummary.Empty);

        TraderEntry MakeTrader(MongoId id, string nickname) =>
            new(
                id,
                new TraderBaseInfo(
                    nickname,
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

        var snapshot = EmptySnapshot(
            locales: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"{cassetteItemId} Name"] = "Encrypted Cassette",
                [$"{traderPrapor} Nickname"] = "Prapor",
                [$"{orphanDialogueTrader} Nickname"] = "Radio Operator",
                [$"{customsLocId} Name"] = "Customs",
                [$"{gzLowLocId} Name"] = "Ground Zero",
                [$"{gzHighLocId} Name"] = "Ground Zero",
                [$"{orphanLocId} Name"] = "Secret Bunker",
                [$"{storyQuestId} name"] = "Locate the signal tower",
                [$"{orphanChapterId} Name"] = "Falling Skies",
            },
            items: new Dictionary<MongoId, ItemTemplate>
            {
                [cassetteItemId] = MakeItem(cassetteItemId, "cassette_01", null),
                [unlocalizedItemId] = MakeItem(unlocalizedItemId, "transponder_raw", null),
            },
            locations: new Dictionary<string, LocationData>(StringComparer.Ordinal)
            {
                ["bigmap"] = MakeLoc("bigmap", customsLocId.Value, "Customs"),
                ["sandbox"] = MakeLoc("sandbox", gzLowLocId.Value, "Sandbox"),
                ["sandbox_high"] = MakeLoc("sandbox_high", gzHighLocId.Value, "Sandbox"),
            },
            quests: new Dictionary<MongoId, QuestEntry>
            {
                [storyQuestId] = new QuestEntry(
                    storyQuestId,
                    string.Empty,
                    $"{storyQuestId} name",
                    traderStoryteller,
                    customsLocId.Value,
                    "Exploration",
                    "Pmc",
                    false,
                    false,
                    false,
                    true,
                    false,
                    true,
                    orphanChapterId,
                    [],
                    new QuestConditions([], [], [], []),
                    new QuestRewards([], [], [])),
            },
            traders: new Dictionary<MongoId, TraderEntry>
            {
                [traderPrapor] = MakeTrader(traderPrapor, "PraporRaw"),
                [traderStoryteller] = MakeTrader(traderStoryteller, "Storyteller"),
            });

        var resolver = new SptNameResolver(snapshot);

        // LocationUnlock resolves via ResolveQuestLocation (including duplicate map disambiguation & orphan locale)
        Assert.Equal("Customs", resolver.GetRewardTargetName("LocationUnlock", customsLocId.Value));
        Assert.Equal("Ground Zero (sandbox_high)", resolver.GetRewardTargetName("LocationUnlock", gzHighLocId.Value));
        Assert.Equal("Secret Bunker", resolver.GetRewardTargetName("LocationUnlock", orphanLocId.Value));

        // TraderDialogueUnlock resolves via GetTraderName when target is a MongoId
        Assert.Equal("Prapor", resolver.GetRewardTargetName("TraderDialogueUnlock", traderPrapor.Value));
        Assert.Equal("Storyteller", resolver.GetRewardTargetName("TraderDialogueUnlock", traderStoryteller.Value));
        Assert.Equal("Radio Operator", resolver.GetRewardTargetName("TraderDialogueUnlock", orphanDialogueTrader.Value));

        // CompletableItem & condition target resolution
        Assert.Equal("Encrypted Cassette", resolver.GetConditionTargetName("CompletableItem", cassetteItemId.Value));
        Assert.Equal("transponder_raw", resolver.GetConditionTargetName("CompletableItem", unlocalizedItemId.Value));
        Assert.Equal("Encrypted Cassette", resolver.GetConditionTargetName("HandoverItem", cassetteItemId.Value));
        Assert.Equal("Locate the signal tower", resolver.GetConditionTargetName("Quest", storyQuestId.Value));
        Assert.Equal("Falling Skies", resolver.GetQuestName(orphanChapterId));
        Assert.Equal("Prapor", resolver.GetConditionTargetName("TraderLoyalty", traderPrapor.Value));
    }

    [Fact]
    public void DiffOptions_ImpactOnly_Suppresses_Data_Sections_Attaches_NameResolver_And_Never_Leaks_JsonIgnore_Properties()
    {
        var itemId = FakeId(90);
        var before = EmptySnapshot(
            locales: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"{itemId} Name"] = "Dorm room 206 key",
            },
            items: new Dictionary<MongoId, ItemTemplate>
            {
                [itemId] = MakeItem(itemId, "key_206", null) with { Width = 1 },
            });
        var after = EmptySnapshot(
            locales: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"{itemId} Name"] = "Dorm room 206 key",
            },
            items: new Dictionary<MongoId, ItemTemplate>
            {
                [itemId] = MakeItem(itemId, "key_206", null) with { Width = 2 },
            });

        var tempScanDir = Path.Combine(Path.GetTempPath(), $"spt_core_impact_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempScanDir);
        try
        {
            var excludedOutPath = Path.Combine(tempScanDir, "diff-report.json");
            File.WriteAllText(excludedOutPath, $"{{\"staleId\":\"{FakeId(0xbad9)}\"}}\n", new UTF8Encoding(false));

            var options = new DiffOptions
            {
                ImpactOnly = true,
                ExcludedOutputFiles = [excludedOutPath],
                ScanDirs = [tempScanDir],
                WatchProfile = new WatchProfile(
                    SchemaVersion: 2,
                    ScanDirs: [],
                    ExcludeDirs: null,
                    WatchedParents: [],
                    WatchedIds: [itemId.Value],
                    WatchedProps: [],
                    WatchedConfigs: []),
            };

            foreach (var section in Enum.GetValues<DiffSectionKind>())
            {
                Assert.False(options.IncludesSection(section));
            }

            var report = SptDiffEngine.Diff(before, after, options);

            Assert.Null(report.Items);
            Assert.Null(report.Economy);
            Assert.Null(report.Configs);
            Assert.Null(report.Locations);
            Assert.Null(report.Quests);
            Assert.Null(report.Traders);
            Assert.Null(report.Hideout);
            Assert.Null(report.Globals);
            Assert.Null(report.Bots);
            Assert.False(report.HasSectionChanges);
            Assert.True(report.HasActionableAlerts);
            Assert.True(report.HasChangesOrAlerts);

            Assert.NotNull(report.NameResolver);
            Assert.Equal("Dorm room 206 key", report.NameResolver!.GetItemName(itemId));

            Assert.NotNull(report.Impact);
            Assert.Equal(0, report.Impact!.ScannedFileCount);
            Assert.Equal(1, report.Impact.ConfiguredScanDirCount);
            Assert.Equal(0, report.Impact.SkippedDllCount);
            Assert.NotNull(report.Impact.ScanWarning);

            // Positional constructors remain unchanged
            var positionalImpact = new ImpactReport(0, 0, 0, [], []);
            Assert.Null(positionalImpact.ScanWarning);

            // Serialized JSON v2 must not leak any [JsonIgnore] body properties
            var json = JsonDiffRenderer.Render(report);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            Assert.False(root.TryGetProperty("nameResolver", out _));
            Assert.False(root.TryGetProperty("items", out _));

            var impactEl = root.GetProperty("impact");
            Assert.False(impactEl.TryGetProperty("configuredScanDirCount", out _));
            Assert.False(impactEl.TryGetProperty("skippedDllCount", out _));
            Assert.False(impactEl.TryGetProperty("skippedGeneratedFileCount", out _));
            Assert.False(impactEl.TryGetProperty("scanWarning", out _));
            Assert.False(impactEl.TryGetProperty("hasAlerts", out _));
        }
        finally
        {
            Directory.Delete(tempScanDir, recursive: true);
        }
    }
}
