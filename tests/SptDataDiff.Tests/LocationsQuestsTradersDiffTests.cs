using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Serialization;
using SptDataDiff.Tests.Fixtures;

namespace SptDataDiff.Tests;

public sealed class LocationsQuestsTradersDiffTests
{
    private static MongoId FakeId(int index) =>
        MongoId.Parse($"10000000000000000000{index:x4}");

    [Fact]
    public void SptDiffEngine_Produces_Zero_Diffs_Across_Shuffled_Regenerated_Dir_And_Gzip_Inputs()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var dirA = builderA.BuildDefaultDataset(shuffleOrderAndJitter: false);
        var dirB = builderB.BuildDefaultDataset(shuffleOrderAndJitter: true);

        var snapDirA = InputSourceResolver.Resolve(dirA);
        var snapDirB = InputSourceResolver.Resolve(dirB);

        var gzPath = Path.Combine(builderA.RootDirectory, "snapA.json.gz");
        SnapshotCodec.Save(snapDirA, gzPath);
        var snapGzA = InputSourceResolver.Resolve(gzPath);

        // Verify dir<->dir, snap<->dir, and snap<->snap symmetry with 0 false diffs across all 6 sections
        var dirToDir = SptDiffEngine.Diff(snapDirA, snapDirB);
        var snapToDir = SptDiffEngine.Diff(snapGzA, snapDirB);
        var snapToSnap = SptDiffEngine.Diff(snapGzA, snapGzA);

        Assert.NotNull(dirToDir.Items);
        Assert.NotNull(dirToDir.Economy);
        Assert.NotNull(dirToDir.Configs);
        Assert.NotNull(dirToDir.Locations);
        Assert.NotNull(dirToDir.Quests);
        Assert.NotNull(dirToDir.Traders);

        Assert.False(dirToDir.HasChangesOrAlerts);
        Assert.False(snapToDir.HasChangesOrAlerts);
        Assert.False(snapToSnap.HasChangesOrAlerts);
    }

    [Fact]
    public void LocationsDiffEngine_StressTests_50Way_Shuffled_Float_Stability_1e9_Floor_And_PerSpawnpoint_Dedup()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var dirA = builderA.BuildDefaultDataset();
        var dirB = builderB.BuildDefaultDataset();

        var targetId = TestSptDataBuilder.Dorm206KeyId;
        var otherId = TestSptDataBuilder.AmmoItemId;

        // Build 60 spawnpoints with non-terminating binary fractions (0.1, 0.2, 0.3, 0.7, 1/3, 1/7)
        // plus 1 multi-preset spawnpoint with 3 presets of targetId to stress per-spawnpoint SpawnpointCount dedup.
        var spotsForward = new List<object>();
        for (var i = 0; i < 60; i++)
        {
            var prob = ((i % 7) + 1) / 9.0;
            var relA = ((i % 5) + 1) * 1.1;
            var relB = ((i % 11) + 2) * 0.7;
            spotsForward.Add(new
            {
                locationId = $"spot_{i}",
                probability = prob,
                template = new
                {
                    Id = $"tpl_{i}",
                    IsAlwaysSpawn = i % 13 == 0,
                    Items = i == 0
                        ? new object[]
                        {
                            new { composedKey = "p1", _id = FakeId(0x1000 + i).Value, _tpl = targetId.Value },
                            new { composedKey = "p2", _id = FakeId(0x2000 + i).Value, _tpl = targetId.Value },
                            new { composedKey = "p3", _id = FakeId(0x3000 + i).Value, _tpl = targetId.Value },
                            new { composedKey = "other", _id = FakeId(0x4000 + i).Value, _tpl = otherId.Value },
                        }
                        : new object[]
                        {
                            new { composedKey = "p1", _id = FakeId(0x1000 + i).Value, _tpl = targetId.Value },
                            new { composedKey = "other", _id = FakeId(0x4000 + i).Value, _tpl = otherId.Value },
                        },
                },
                itemDistribution = i == 0
                    ? new object[]
                    {
                        new { composedKey = new { key = "p1" }, relativeProbability = relA },
                        new { composedKey = new { key = "p2" }, relativeProbability = relA * 0.5 },
                        new { composedKey = new { key = "p3" }, relativeProbability = relA * 0.25 },
                        new { composedKey = new { key = "other" }, relativeProbability = relB },
                    }
                    : new object[]
                    {
                        new { composedKey = new { key = "p1" }, relativeProbability = relA },
                        new { composedKey = new { key = "other" }, relativeProbability = relB },
                    },
            });
        }

        // Deterministic permutation of all 60 spawnpoints AND staticContainers
        var rng = new Random(42);
        var spotsShuffled = spotsForward.OrderBy(_ => rng.Next()).ToArray();

        var containersForward = Enumerable.Range(0, 40)
            .Select(i => (object)new
            {
                probability = ((i % 6) + 1) / 7.0,
                template = new
                {
                    Id = $"cont_{i}",
                    IsContainer = true,
                    IsAlwaysSpawn = i % 9 == 0,
                    Items = new object[]
                    {
                        new { _id = FakeId(0x5000 + i).Value, _tpl = TestSptDataBuilder.SafeContainerId.Value },
                    },
                },
            })
            .ToArray();
        var containersShuffled = containersForward.OrderBy(_ => rng.Next()).ToArray();

        File.WriteAllText(
            Path.Combine(dirA, "database", "locations", "shoreline", "looseLoot.json"),
            JsonSerializer.Serialize(new { spawnpoints = spotsForward, spawnpointsForced = Array.Empty<object>() }),
            new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(dirB, "database", "locations", "shoreline", "looseLoot.json"),
            JsonSerializer.Serialize(new { spawnpoints = spotsShuffled, spawnpointsForced = Array.Empty<object>() }),
            new UTF8Encoding(false));

        File.WriteAllText(
            Path.Combine(dirA, "database", "locations", "shoreline", "staticContainers.json"),
            JsonSerializer.Serialize(new { staticWeapons = Array.Empty<object>(), staticContainers = containersForward, staticForced = Array.Empty<object>() }),
            new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(dirB, "database", "locations", "shoreline", "staticContainers.json"),
            JsonSerializer.Serialize(new { staticWeapons = Array.Empty<object>(), staticContainers = containersShuffled, staticForced = Array.Empty<object>() }),
            new UTF8Encoding(false));

        var snapA = SptDataLoader.LoadFromDirectory(dirA);
        var snapB = SptDataLoader.LoadFromDirectory(dirB);

        // Verify per-spawnpoint deduplication: 60 spawnpoints (NOT 62 despite 3 presets in spot_0!)
        Assert.Equal(60, snapA.Locations["shoreline"].LooseLoot.Spawnpoints[targetId].SpawnpointCount);
        Assert.Equal(60, snapB.Locations["shoreline"].LooseLoot.Spawnpoints[targetId].SpawnpointCount);

        var shuffleReport = SptDiffEngine.Diff(snapA, snapB);
        Assert.NotNull(shuffleReport.Locations);
        Assert.False(shuffleReport.Locations!.HasChanges);

        // Also inject sub-1e-9 ULP noise (4e-10) directly into LooseSpawnSummary & StaticContainerTplSummary -> must remain 0 diff!
        var shoreB = snapB.Locations["shoreline"];
        var origKeySummary = shoreB.LooseLoot.Spawnpoints[targetId];
        var jitteredLoose = new Dictionary<MongoId, LooseSpawnSummary>(shoreB.LooseLoot.Spawnpoints)
        {
            [targetId] = origKeySummary with
            {
                ExpectedSpawns = origKeySummary.ExpectedSpawns + 4e-10,
                ExpectedUnits = origKeySummary.ExpectedUnits - 4e-10,
            },
        };
        var origContSummary = shoreB.StaticContainers.ContainersByTpl[TestSptDataBuilder.SafeContainerId];
        var jitteredContainers = new Dictionary<MongoId, StaticContainerTplSummary>(shoreB.StaticContainers.ContainersByTpl)
        {
            [TestSptDataBuilder.SafeContainerId] = origContSummary with
            {
                SumProbability = origContSummary.SumProbability + 4e-10,
            },
        };
        var jitteredSnapB = snapB with
        {
            Locations = new Dictionary<string, LocationData>(snapB.Locations, StringComparer.Ordinal)
            {
                ["shoreline"] = shoreB with
                {
                    LooseLoot = shoreB.LooseLoot with { Spawnpoints = jitteredLoose },
                    StaticContainers = shoreB.StaticContainers with { ContainersByTpl = jitteredContainers },
                },
            },
        };

        Assert.False(SptDiffEngine.Diff(snapA, jitteredSnapB).Locations!.HasChanges);

        // Now add a real 61st spawnpoint -> MUST report SpawnpointCount 60 -> 61!
        var realChangeLoose = new Dictionary<MongoId, LooseSpawnSummary>(shoreB.LooseLoot.Spawnpoints)
        {
            [targetId] = origKeySummary with
            {
                SpawnpointCount = 61,
                ExpectedSpawns = origKeySummary.ExpectedSpawns + 0.25,
                ExpectedUnits = origKeySummary.ExpectedUnits + 0.25,
            },
        };
        var realSnapB = snapB with
        {
            Locations = new Dictionary<string, LocationData>(snapB.Locations, StringComparer.Ordinal)
            {
                ["shoreline"] = shoreB with
                {
                    LooseLoot = shoreB.LooseLoot with { Spawnpoints = realChangeLoose },
                },
            },
        };

        var realDiff = SptDiffEngine.Diff(snapA, realSnapB).Locations!;
        Assert.True(realDiff.HasChanges);
        var shoreMod = Assert.Single(realDiff.ModifiedMaps);
        Assert.Equal("shoreline", shoreMod.MapKey);
        var spMod = Assert.Single(shoreMod.LooseLoot!.ModifiedSpawnpoints);
        Assert.Equal(60, spMod.Before.SpawnpointCount);
        Assert.Equal(61, spMod.After.SpawnpointCount);
    }

    [Fact]
    public void LocationsDiffEngine_Preserves_StaticLoot_Denominators_Under_Parent_And_Applies_MinLootPct()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var dirA = builderA.BuildDefaultDataset();
        var dirB = builderB.BuildDefaultDataset();

        // In builderA: Jacket has ExpectedItemCount = 1.0, Dorm206KeyId rel=25, AmmoItemId rel=75 -> TotalPoolWeight=100, Key Share=0.25
        // In builderB: Keep Dorm206KeyId rel=25, increase AmmoItemId rel=175 -> TotalPoolWeight=200, Key Share=0.125 (50% drop!)
        // AND add SafeContainerId with ONLY AmmoItemId (no keys -> must be omitted under --parent Key!)
        File.WriteAllText(
            Path.Combine(dirB, "database", "locations", "shoreline", "staticLoot.json"),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                [TestSptDataBuilder.JacketContainerId.Value] = new
                {
                    itemcountDistribution = new object[]
                    {
                        new { count = 0, relativeProbability = 20 },
                        new { count = 1, relativeProbability = 60 },
                        new { count = 2, relativeProbability = 20 },
                    },
                    itemDistribution = new object[]
                    {
                        new { tpl = TestSptDataBuilder.Dorm206KeyId.Value, relativeProbability = 25 },
                        new { tpl = TestSptDataBuilder.AmmoItemId.Value, relativeProbability = 175 },
                    },
                },
                [TestSptDataBuilder.SafeContainerId.Value] = new
                {
                    itemcountDistribution = new object[]
                    {
                        new { count = 1, relativeProbability = 100 },
                    },
                    itemDistribution = new object[]
                    {
                        new { tpl = TestSptDataBuilder.AmmoItemId.Value, relativeProbability = 100 },
                    },
                },
            }),
            new UTF8Encoding(false));

        var snapA = SptDataLoader.LoadFromDirectory(dirA);
        var snapB = SptDataLoader.LoadFromDirectory(dirB);

        var slicedReport = SptDiffEngine.Diff(snapA, snapB, new DiffOptions
        {
            Sections = new HashSet<DiffSectionKind> { DiffSectionKind.Locations },
            ParentFilters = ["Key"],
        });

        Assert.Null(slicedReport.Items);
        Assert.NotNull(slicedReport.Locations);
        var shore = Assert.Single(slicedReport.Locations!.ModifiedMaps);
        Assert.Empty(shore.StaticLoot!.AddedContainers); // SafeContainerId has 0 keys -> omitted!

        var jacketMod = Assert.Single(shore.StaticLoot.ModifiedContainers);
        Assert.Equal(TestSptDataBuilder.JacketContainerId, jacketMod.ContainerId);
        // Denominators preserved from unsliced pool (100 -> 200, NOT 25 -> 25)!
        Assert.Equal(1.0, jacketMod.BeforeExpectedItemCount);
        Assert.Equal(1.0, jacketMod.AfterExpectedItemCount);
        Assert.Equal(100.0, jacketMod.BeforeTotalPoolWeight);
        Assert.Equal(200.0, jacketMod.AfterTotalPoolWeight);

        var keyMod = Assert.Single(jacketMod.ModifiedItems);
        Assert.Equal(TestSptDataBuilder.Dorm206KeyId, keyMod.ItemId);
        Assert.Equal(0.25, keyMod.Before.Share);
        Assert.Equal(0.125, keyMod.After.Share);
        Assert.Equal(0.25, keyMod.BeforeExpectedPerContainer);
        Assert.Equal(0.125, keyMod.AfterExpectedPerContainer);

        // Now test --min-loot-pct: a 50% drop is suppressed by MinLootPct = 60%, and reported at MinLootPct = 40%!
        var suppressed = SptDiffEngine.Diff(snapA, snapB, new DiffOptions
        {
            Sections = new HashSet<DiffSectionKind> { DiffSectionKind.Locations },
            ParentFilters = ["Key"],
            MinLootPct = 60.0,
        });
        Assert.False(suppressed.Locations!.HasChanges);

        var reported = SptDiffEngine.Diff(snapA, snapB, new DiffOptions
        {
            Sections = new HashSet<DiffSectionKind> { DiffSectionKind.Locations },
            ParentFilters = ["Key"],
            MinLootPct = 40.0,
        });
        Assert.True(reported.Locations!.HasChanges);
    }

    [Fact]
    public void Traders_And_Quests_Slice_Dogtag_Barter_ChildMods_Services_And_Quest_Conditions_Rewards_Under_Parent()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var dirA = builderA.BuildDefaultDataset();
        var dirB = builderB.BuildDefaultDataset();

        var snapA = SptDataLoader.LoadFromDirectory(dirA);
        var rawSnapB = SptDataLoader.LoadFromDirectory(dirB);

        // Mutate in snapB:
        // 1. Prapor's WeaponItemId offer changes DogtagItemId barter count 2.0 -> 4.0 AND LaserItemId child LoyalLevelOverride 3 -> 4
        // 2. Prapor's duplicate Dorm206KeyId offers change from 2 copies to 1 copy (multiset removal!)
        // 3. Storyteller's CultistsAid service changes RoubleItemId itemsToPay 100000 -> 150000
        // 4. Quest Debut changes HandoverItem (which targets Dorm206KeyId) value 1 -> 2, AND changes Experience 5000 -> 9000
        var praporB = rawSnapB.Traders[TestSptDataBuilder.TraderPraporId];
        var newPraporOffers = new List<TraderOffer>();
        var keptOneKeyOffer = false;
        foreach (var offer in praporB.Offers)
        {
            if (offer.RootTpl == TestSptDataBuilder.WeaponItemId)
            {
                var updatedBarter = new IReadOnlyList<TraderBarterRequirement>[]
                {
                    [
                        new TraderBarterRequirement(TestSptDataBuilder.RoubleItemId, 45000.0, null, null, null),
                        new TraderBarterRequirement(TestSptDataBuilder.DogtagItemId, 4.0, 15, "Usec", true),
                    ],
                };
                var updatedChildren = offer.Children
                    .Select(c => c.Tpl == TestSptDataBuilder.LaserItemId ? c with { LoyalLevelOverride = 4 } : c)
                    .ToArray();
                newPraporOffers.Add(offer with { BarterGroups = updatedBarter, Children = updatedChildren });
            }
            else if (offer.RootTpl == TestSptDataBuilder.Dorm206KeyId && !keptOneKeyOffer)
            {
                keptOneKeyOffer = true;
                newPraporOffers.Add(offer);
            }
        }

        var stB = rawSnapB.Traders[TestSptDataBuilder.TraderStorytellerId];
        var updatedService = stB.Services[0] with
        {
            ItemsToPay = new SortedDictionary<MongoId, double>
            {
                [TestSptDataBuilder.RoubleItemId] = 150000.0,
            },
        };

        var debutB = rawSnapB.Quests[TestSptDataBuilder.QuestDebutId];
        var updatedFinish = debutB.Conditions.AvailableForFinish
            .Select(c => c.ConditionType == "HandoverItem" ? c with { Value = 2.0 } : c)
            .ToArray();
        var updatedSuccessRew = debutB.Rewards.Success
            .Select(r => r.Type == "Experience" ? r with { Value = 9000.0 } : r)
            .ToArray();

        var snapB = rawSnapB with
        {
            Traders = new Dictionary<MongoId, TraderEntry>(rawSnapB.Traders)
            {
                [TestSptDataBuilder.TraderPraporId] = praporB with { Offers = newPraporOffers },
                [TestSptDataBuilder.TraderStorytellerId] = stB with { Services = [updatedService] },
            },
            Quests = new Dictionary<MongoId, QuestEntry>(rawSnapB.Quests)
            {
                [TestSptDataBuilder.QuestDebutId] = debutB with
                {
                    Conditions = debutB.Conditions with { AvailableForFinish = updatedFinish },
                    Rewards = debutB.Rewards with { Success = updatedSuccessRew },
                },
            },
        };

        // A. Slice by dogtag_usec -> catches Prapor's WeaponItemId offer (barter input), ignores Dorm206KeyId offer & Storyteller service!
        var dogtagDiff = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { ParentFilters = ["dogtag_usec"] });
        var dogtagPrapor = Assert.Single(dogtagDiff.Traders!.Modified);
        Assert.Equal(TestSptDataBuilder.TraderPraporId, dogtagPrapor.Id);
        var modWeaponOffer = Assert.Single(dogtagPrapor.Offers!.Modified);
        Assert.Equal(TestSptDataBuilder.WeaponItemId, modWeaponOffer.RootTpl);
        Assert.Empty(dogtagPrapor.Offers.Removed);

        // B. Slice by mod_laser -> catches Prapor's WeaponItemId offer via 3-level nested child mod!
        var laserDiff = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { ParentFilters = ["mod_laser"] });
        Assert.Single(Assert.Single(laserDiff.Traders!.Modified).Offers!.Modified);

        // C. Slice by money_roubles -> catches Storyteller's CultistsAid service (itemsToPay)!
        var roubleDiff = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { ParentFilters = ["money_roubles"] });
        Assert.Contains(roubleDiff.Traders!.Modified, t =>
            t.Id == TestSptDataBuilder.TraderStorytellerId && t.Services is { Modified.Count: 1 });

        // D. Slice by Key -> catches Prapor's duplicate Dorm206KeyId multiset count reduction (2 -> 1), Storyteller's service (itemsToReceive),
        //    AND Quest Debut's HandoverItem condition while slicing out Debut's unrelated Experience 5000 -> 9000 reward change!
        var keyDiff = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { ParentFilters = ["Key"] });
        var keyPrapor = Assert.Single(keyDiff.Traders!.Modified, t => t.Id == TestSptDataBuilder.TraderPraporId);
        var removedKeyOffer = Assert.Single(keyPrapor.Offers!.Removed);
        Assert.Equal(TestSptDataBuilder.Dorm206KeyId, removedKeyOffer.Offer.RootTpl);
        Assert.Equal(2, removedKeyOffer.BeforeCount);
        Assert.Equal(1, removedKeyOffer.AfterCount);

        var keyQuestMod = Assert.Single(keyDiff.Quests!.Modified);
        Assert.Equal(TestSptDataBuilder.QuestDebutId, keyQuestMod.Id);
        Assert.Single(keyQuestMod.AvailableForFinish.Modified);
        Assert.False(keyQuestMod.SuccessRewards.HasChanges);
    }

    [Fact]
    public void TradersAndQuests_MultisetPairing_Enforces_Strict_OneToOne_Reversal_Symmetry()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();
        var rawA = SptDataLoader.LoadFromDirectory(builderA.BuildDefaultDataset());
        var rawB = SptDataLoader.LoadFromDirectory(builderB.BuildDefaultDataset());

        // Site 1: 2 distinct offers for Dorm206KeyId at LL1 collapsing into 1 offer at LL1
        static TraderOffer MakeKeyOffer(double price) => new(
            RootTpl: TestSptDataBuilder.Dorm206KeyId,
            LoyaltyLevel: 1,
            Upd: new TraderOfferUpd(null, 1, true, null, null, null, null),
            Children: [],
            BarterGroups: [[new TraderBarterRequirement(TestSptDataBuilder.RoubleItemId, price, null, null, null)]],
            QuestUnlocks: []);

        // Site 2: 2 distinct Experience rewards collapsing into 1 Experience reward
        static QuestReward MakeXpReward(double value) => new(
            Type: "Experience",
            Target: null,
            TraderId: null,
            LoyaltyLevel: null,
            FindInRaid: null,
            IsEncoded: null,
            Value: value,
            Message: null,
            IsHidden: null,
            Unknown: null,
            GameMode: null,
            AvailableInGameEditions: null,
            IllustrationConfig: null,
            Items: []);

        var praporA = rawA.Traders[TestSptDataBuilder.TraderPraporId];
        var praporB = rawB.Traders[TestSptDataBuilder.TraderPraporId];
        var debutA = rawA.Quests[TestSptDataBuilder.QuestDebutId];
        var debutB = rawB.Quests[TestSptDataBuilder.QuestDebutId];

        var snapA = rawA with
        {
            Traders = new Dictionary<MongoId, TraderEntry>(rawA.Traders)
            {
                [TestSptDataBuilder.TraderPraporId] = praporA with { Offers = [MakeKeyOffer(10000), MakeKeyOffer(20000)] },
            },
            Quests = new Dictionary<MongoId, QuestEntry>(rawA.Quests)
            {
                [TestSptDataBuilder.QuestDebutId] = debutA with
                {
                    Rewards = debutA.Rewards with { Success = [MakeXpReward(1000), MakeXpReward(2000)] },
                },
            },
        };

        var snapB = rawB with
        {
            Traders = new Dictionary<MongoId, TraderEntry>(rawB.Traders)
            {
                [TestSptDataBuilder.TraderPraporId] = praporB with { Offers = [MakeKeyOffer(30000)] },
            },
            Quests = new Dictionary<MongoId, QuestEntry>(rawB.Quests)
            {
                [TestSptDataBuilder.QuestDebutId] = debutB with
                {
                    Rewards = debutB.Rewards with { Success = [MakeXpReward(3000)] },
                },
            },
        };

        var ab = SptDiffEngine.Diff(snapA, snapB);
        var ba = SptDiffEngine.Diff(snapB, snapA);

        var abOffers = Assert.Single(ab.Traders!.Modified).Offers!;
        var baOffers = Assert.Single(ba.Traders!.Modified).Offers!;
        Assert.Empty(abOffers.Modified);
        Assert.Equal(2, abOffers.Removed.Count);
        Assert.Single(abOffers.Added);
        Assert.Empty(baOffers.Modified);
        Assert.Single(baOffers.Removed);
        Assert.Equal(2, baOffers.Added.Count);

        var abRewards = Assert.Single(ab.Quests!.Modified).SuccessRewards;
        var baRewards = Assert.Single(ba.Quests!.Modified).SuccessRewards;
        Assert.Empty(abRewards.Modified);
        Assert.Equal(2, abRewards.RemovedOrDecreased.Count);
        Assert.Single(abRewards.AddedOrIncreased);
        Assert.Empty(baRewards.Modified);
        Assert.Single(baRewards.RemovedOrDecreased);
        Assert.Equal(2, baRewards.AddedOrIncreased.Count);
    }

    [Fact]
    public void LocationsDiffEngine_Detects_Rare_StaticPool_Share_Changes_Below_1e9_Down_To_1e12()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();
        var rawA = SptDataLoader.LoadFromDirectory(builderA.BuildDefaultDataset());
        var rawB = SptDataLoader.LoadFromDirectory(builderB.BuildDefaultDataset());

        var rareId = TestSptDataBuilder.Dorm206KeyId;
        var containerId = TestSptDataBuilder.JacketContainerId;

        var shoreA = rawA.Locations["shoreline"];
        var poolA = shoreA.StaticLoot[containerId];
        var itemsA = new SortedDictionary<MongoId, StaticPoolItem>(poolA.ItemsByTpl.ToDictionary())
        {
            [rareId] = new StaticPoolItem(RelativeProbability: 1.0, Share: 1e-10),
        };
        var snapA = rawA with
        {
            Locations = new Dictionary<string, LocationData>(rawA.Locations, StringComparer.Ordinal)
            {
                ["shoreline"] = shoreA with
                {
                    StaticLoot = new Dictionary<MongoId, StaticContainerPool>(shoreA.StaticLoot)
                    {
                        [containerId] = poolA with { ItemsByTpl = itemsA },
                    },
                },
            },
        };

        var shoreB = rawB.Locations["shoreline"];
        var poolB = shoreB.StaticLoot[containerId];
        var itemsB = new SortedDictionary<MongoId, StaticPoolItem>(poolB.ItemsByTpl.ToDictionary())
        {
            [rareId] = new StaticPoolItem(RelativeProbability: 1.0, Share: 5e-10),
        };
        var snapB = rawB with
        {
            Locations = new Dictionary<string, LocationData>(rawB.Locations, StringComparer.Ordinal)
            {
                ["shoreline"] = shoreB with
                {
                    StaticLoot = new Dictionary<MongoId, StaticContainerPool>(shoreB.StaticLoot)
                    {
                        [containerId] = poolB with { ItemsByTpl = itemsB },
                    },
                },
            },
        };

        var noThresh = SptDiffEngine.Diff(snapA, snapB);
        var mapNoThresh = Assert.Single(noThresh.Locations!.ModifiedMaps);
        Assert.Single(Assert.Single(mapNoThresh.StaticLoot!.ModifiedContainers).ModifiedItems, m => m.ItemId == rareId);

        var withThresh = SptDiffEngine.Diff(snapA, snapB, new DiffOptions { MinLootPct = 10.0 });
        var mapWithThresh = Assert.Single(withThresh.Locations!.ModifiedMaps);
        Assert.Single(Assert.Single(mapWithThresh.StaticLoot!.ModifiedContainers).ModifiedItems, m => m.ItemId == rareId);
    }
}
