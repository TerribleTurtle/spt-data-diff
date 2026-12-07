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

    [Fact]
    public void QuestsDiffEngine_Diffs_Spt50_StoryFlags_ChapterId_AutoStart_And_Slices_CompletableItem_Under_Parent()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var snapA = SptDataLoader.LoadFromDirectory(builderA.BuildDefaultDataset());
        var rawSnapB = SptDataLoader.LoadFromDirectory(builderB.BuildDefaultDataset());

        var newChapterId = FakeId(0x9501);
        var addedAutoStartQuestId = FakeId(0x9502);
        var addedUnrelatedQuestId = FakeId(0x9503);

        var storyBefore = rawSnapB.Quests[TestSptDataBuilder.StorySubQuestId];
        var updatedAutoStart = storyBefore.Conditions.AutoStart
            .Select(c => c.ConditionType == "CompletableItem" ? c with { Value = 2.0 } : c)
            .ToArray();

        var modifiedStory = storyBefore with
        {
            IsStoryQuest = false,
            NotDisplayedQuest = true,
            InBufferZoneOnly = false,
            StoryChapterId = newChapterId,
            Conditions = storyBefore.Conditions with { AutoStart = updatedAutoStart },
        };

        using var emptyDoc = JsonDocument.Parse("{}");
        var emptyObj = emptyDoc.RootElement.Clone();

        var addedAutoStartOnlyQuest = new QuestEntry(
            Id: addedAutoStartQuestId,
            RawQuestName: "AutoStart Cassette Followup",
            NameLocaleKey: $"{addedAutoStartQuestId} name",
            TraderId: TestSptDataBuilder.TraderStorytellerId,
            Location: "any",
            Type: "Exploration",
            Side: "Pmc",
            Restartable: false,
            InstantComplete: false,
            SecretQuest: false,
            IsStoryQuest: true,
            NotDisplayedQuest: false,
            InBufferZoneOnly: false,
            StoryChapterId: newChapterId,
            GameModes: ["regular"],
            Conditions: new QuestConditions(
                AvailableForStart: [],
                AvailableForFinish: [],
                Fail: [],
                AutoStart:
                [
                    new QuestCondition(
                        Id: FakeId(0x9510).Value,
                        ConditionType: "CompletableItem",
                        Targets: [TestSptDataBuilder.EncryptedCassetteItemId.Value],
                        Value: 1.0,
                        CompareMethod: null,
                        OnlyFoundInRaid: null,
                        CounterConditions: [],
                        VisibilityConditions: [],
                        ExtraProps: emptyObj),
                ]),
            Rewards: new QuestRewards([], [], []));

        var addedUnrelatedQuest = addedAutoStartOnlyQuest with
        {
            Id = addedUnrelatedQuestId,
            RawQuestName = "Unrelated Side Quest",
            IsStoryQuest = false,
            StoryChapterId = null,
            Conditions = new QuestConditions([], [], [], []),
        };

        var localesB = new SortedDictionary<string, string>(
            new Dictionary<string, string>(rawSnapB.Locales, StringComparer.Ordinal)
            {
                [$"{newChapterId} name"] = "Falling Skies",
            },
            StringComparer.Ordinal);

        var questsB = new Dictionary<MongoId, QuestEntry>(rawSnapB.Quests)
        {
            [TestSptDataBuilder.StorySubQuestId] = modifiedStory,
            [addedAutoStartQuestId] = addedAutoStartOnlyQuest,
            [addedUnrelatedQuestId] = addedUnrelatedQuest,
        };

        var snapB = rawSnapB with
        {
            Locales = localesB,
            Quests = questsB,
        };

        // 1. Unsliced diff: captures IsStoryQuest, NotDisplayedQuest, InBufferZoneOnly, StoryChapterId (name + MongoId),
        //    AutoStart condition modification, and Added story summary metadata!
        var unsliced = SptDiffEngine.Diff(snapA, snapB);
        Assert.NotNull(unsliced.Quests);

        var addedStorySummary = Assert.Single(unsliced.Quests!.Added, q => q.Id == addedAutoStartQuestId);
        Assert.True(addedStorySummary.IsStoryQuest);
        Assert.Equal(newChapterId, addedStorySummary.StoryChapterId);
        Assert.Equal("Falling Skies", addedStorySummary.StoryChapterDisplayName);

        var addedNonStorySummary = Assert.Single(unsliced.Quests.Added, q => q.Id == addedUnrelatedQuestId);
        Assert.False(addedNonStorySummary.IsStoryQuest);
        Assert.Null(addedNonStorySummary.StoryChapterId);
        Assert.Null(addedNonStorySummary.StoryChapterDisplayName);

        var storyMod = Assert.Single(unsliced.Quests.Modified, m => m.Id == TestSptDataBuilder.StorySubQuestId);
        Assert.Contains(storyMod.ScalarChanges, s => s.Field == "IsStoryQuest" && s.Before == "true" && s.After == "false");
        Assert.Contains(storyMod.ScalarChanges, s => s.Field == "NotDisplayedQuest" && s.Before == "false" && s.After == "true");
        Assert.Contains(storyMod.ScalarChanges, s => s.Field == "InBufferZoneOnly" && s.Before == "true" && s.After == "false");
        Assert.Contains(
            storyMod.ScalarChanges,
            s => s.Field == "StoryChapterId"
                 && s.Before == $"Tour ({TestSptDataBuilder.StoryChapterTourId})"
                 && s.After == $"Falling Skies ({newChapterId})");
        Assert.Single(storyMod.AutoStart.Modified);

        // 2. Sliced under --parent CompletableNoteNode:
        //    - Retains addedAutoStartOnlyQuest via QuestReferencesFilter on Conditions.AutoStart!
        //    - Excludes addedUnrelatedQuest!
        //    - Retains storyMod via Conditions.AutoStart modification while omitting scalar changes!
        var sliced = SptDiffEngine.Diff(snapA, snapB, new DiffOptions
        {
            Sections = new HashSet<DiffSectionKind> { DiffSectionKind.Quests },
            ParentFilters = ["CompletableNoteNode"],
        });

        Assert.NotNull(sliced.Quests);
        var slicedAdded = Assert.Single(sliced.Quests!.Added);
        Assert.Equal(addedAutoStartQuestId, slicedAdded.Id);

        var slicedMod = Assert.Single(sliced.Quests.Modified);
        Assert.Equal(TestSptDataBuilder.StorySubQuestId, slicedMod.Id);
        Assert.Empty(slicedMod.ScalarChanges);
        Assert.Single(slicedMod.AutoStart.Modified);
    }

    [Fact]
    public void LocationsDiffEngine_Diffs_Spt50_BaseFlags_And_Slices_AccessRequirements_And_Extracts_Under_Parent()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var rawA = SptDataLoader.LoadFromDirectory(builderA.BuildDefaultDataset());
        var rawB = SptDataLoader.LoadFromDirectory(builderB.BuildDefaultDataset());

        var shoreA = rawA.Locations["shoreline"];
        var shoreA50 = shoreA with
        {
            Base = shoreA.Base with
            {
                LockedByQuest = false,
                HiddenWhenLockedByQuest = false,
                HighLevelLocationId = null,
                IsSecret = false,
                Locked = false,
                SafeLocation = false,
                DisabledForScav = false,
                Insurance = true,
                EnableCoop = true,
                EscapeTimeLimit = 45,
                EscapeTimeLimitPvE = 45,
                EscapeTimeLimitCoop = 45,
                BotMax = 26,
                BotMaxPvE = 24,
                RequiredPlayerLevelMin = 1,
                RequiredPlayerLevelMax = 100,
                GlobalContainerChanceModifier = 1.0,
                ForceOfflineRaidInPvE = false,
                ForceOnlineRaidInPvE = false,
                SavageForceOfflineRaidInPvE = false,
                SavageForceOnlineRaidInPvE = false,
                AccessRequirements = new SortedDictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.Ordinal)
                {
                    ["menu_PVE"] = new SortedDictionary<MongoId, int>
                    {
                        [TestSptDataBuilder.Dorm206KeyId] = 1,
                        [TestSptDataBuilder.RoubleItemId] = 50000,
                    },
                },
            },
            Extracts = new LocationExtractsSummary(
                Exits:
                [
                    new LocationExitEntry("Road_to_Customs", null, null, "Village", 100, null, 0, null, 0, null, 0, null, 7, null, "Individual", "None", "", null, 0, null, null, false),
                    new LocationExitEntry("Shoreline_V-Ex", null, null, "Village", 100, 100, 0, null, 0, null, 4, 4, 60, 45, "SharedTimer", "TransferItem", "EXFIL_Item", TestSptDataBuilder.RoubleItemId, 5000, 5000, null, false),
                    new LocationExitEntry("Dorm_Gate_Key_Exit", null, null, "Village", 100, null, 0, null, 0, null, 0, null, 10, null, "Individual", "Reference", "EXFIL_Item", TestSptDataBuilder.Dorm206KeyId, 1, null, null, false),
                ],
                SecretExits:
                [
                    new SecretExitEntry("secret_key_tunnel", TestSptDataBuilder.Dorm206KeyId, true, false, 10, 8, false),
                    new SecretExitEntry("secret_cassette_boat", TestSptDataBuilder.EncryptedCassetteItemId, true, true, 15, null, false),
                ],
                AllExtracts:
                [
                    new LocationExitEntry("All_Key_Gate", "Pmc", "all_key_gate", "Village", 80, 100, 0, null, 0, null, 0, null, 12, 10, "Individual", "Reference", "", TestSptDataBuilder.Dorm206KeyId, 1, 1, null, false),
                    new LocationExitEntry("All_Free_Fence", "Scav", "all_free_fence", "Scav", 100, null, 0, null, 0, null, 0, null, 7, null, "Individual", "None", "", null, 0, null, null, false),
                ]),
        };

        var shoreB50 = shoreA50 with
        {
            Base = shoreA50.Base with
            {
                LockedByQuest = true,
                HiddenWhenLockedByQuest = true,
                HighLevelLocationId = "sandbox",
                IsSecret = true,
                Locked = true,
                SafeLocation = true,
                DisabledForScav = true,
                Insurance = false,
                EnableCoop = false,
                EscapeTimeLimit = 35,
                EscapeTimeLimitPvE = 30,
                EscapeTimeLimitCoop = 25,
                BotMax = 20,
                BotMaxPvE = 18,
                RequiredPlayerLevelMin = 15,
                RequiredPlayerLevelMax = 79,
                GlobalContainerChanceModifier = 1.35,
                ForceOfflineRaidInPvE = true,
                ForceOnlineRaidInPvE = true,
                SavageForceOfflineRaidInPvE = true,
                SavageForceOnlineRaidInPvE = true,
                AccessRequirements = new SortedDictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.Ordinal)
                {
                    ["menu_PVE"] = new SortedDictionary<MongoId, int>
                    {
                        [TestSptDataBuilder.Dorm206KeyId] = 2, // modified 1 -> 2
                    }, // RoubleItemId removed
                    ["transit_PVE"] = new SortedDictionary<MongoId, int>
                    {
                        [TestSptDataBuilder.Dorm206KeyId] = 1, // added in new mode
                    },
                },
            },
            BossSpawns =
            [
                new BossSpawnEntry(
                    "bossSanitar",
                    45,
                    "normal",
                    "followerSanitar",
                    "normal",
                    "2",
                    "ZoneSanatorium",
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
                    []),
            ],
            Extracts = new LocationExtractsSummary(
                Exits:
                [
                    new LocationExitEntry("Road_to_Customs", null, null, "Village", 50, null, 0, null, 0, null, 0, null, 12, null, "Individual", "None", "", null, 0, null, null, false),
                    new LocationExitEntry("Shoreline_V-Ex", null, null, "Village", 100, 100, 0, null, 0, null, 4, 4, 60, 45, "SharedTimer", "TransferItem", "EXFIL_Item", TestSptDataBuilder.RoubleItemId, 15000, 12000, null, false),
                    new LocationExitEntry("Dorm_Gate_Key_Exit", null, null, "Village", 100, null, 0, null, 0, null, 0, null, 20, null, "Individual", "Reference", "EXFIL_Item", TestSptDataBuilder.Dorm206KeyId, 1, null, null, false),
                ],
                SecretExits:
                [
                    new SecretExitEntry("secret_key_tunnel", TestSptDataBuilder.Dorm206KeyId, true, true, 18, 12, true),
                    new SecretExitEntry("secret_cassette_boat", TestSptDataBuilder.EncryptedCassetteItemId, false, true, 15, null, false),
                ],
                AllExtracts:
                [
                    new LocationExitEntry("All_Key_Gate", "Pmc", "all_key_gate", "Village", 100, 100, 0, null, 0, null, 0, null, 12, 10, "Individual", "Reference", "", TestSptDataBuilder.Dorm206KeyId, 2, 2, null, false),
                    new LocationExitEntry("All_Free_Fence", "Scav", "all_free_fence", "Scav", 60, null, 0, null, 0, null, 0, null, 7, null, "Individual", "None", "", null, 0, null, null, false),
                ]),
        };

        var stubTemplate = rawB.Locations["terminal"];
        var labyrinthKeyMap = stubTemplate with
        {
            MapKey = "labyrinth",
            Base = stubTemplate.Base with
            {
                BaseId = FakeId(0x9801).Value,
                Id = "Labyrinth",
                RawName = "Labyrinth",
                AccessRequirements = new SortedDictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.Ordinal)
                {
                    ["transit_PVE"] = new SortedDictionary<MongoId, int> { [TestSptDataBuilder.Dorm206KeyId] = 1 },
                },
            },
        };
        var secretCassetteMap = stubTemplate with
        {
            MapKey = "secret_bunker",
            Base = stubTemplate.Base with
            {
                BaseId = FakeId(0x9802).Value,
                Id = "SecretBunker",
                RawName = "Secret Bunker",
            },
            Extracts = new LocationExtractsSummary(
                Exits: [],
                SecretExits: [new SecretExitEntry("bunker_hatch", TestSptDataBuilder.EncryptedCassetteItemId, true, false, 10, null, false)],
                AllExtracts: []),
        };

        var snapA = rawA with
        {
            Locations = new Dictionary<string, LocationData>(rawA.Locations, StringComparer.Ordinal)
            {
                ["shoreline"] = shoreA50,
            },
        };
        var snapB = rawB with
        {
            Locations = new Dictionary<string, LocationData>(rawB.Locations, StringComparer.Ordinal)
            {
                ["shoreline"] = shoreB50,
                ["labyrinth"] = labyrinthKeyMap,
                ["secret_bunker"] = secretCassetteMap,
            },
        };

        // 1. Unsliced diff: captures all 21 5.0 LocationBase scalars, AccessRequirements, BossSpawns, and Extracts
        var unsliced = SptDiffEngine.Diff(snapA, snapB).Locations!;
        Assert.Equal(2, unsliced.AddedMaps.Count);
        var uShore = Assert.Single(unsliced.ModifiedMaps);
        Assert.NotNull(uShore.Base);
        Assert.Equal(21, uShore.Base!.ScalarChanges.Count);
        Assert.Contains(uShore.Base.ScalarChanges, s => s.Field == "LockedByQuest" && s.Before == "false" && s.After == "true");
        Assert.Contains(uShore.Base.ScalarChanges, s => s.Field == "HiddenWhenLockedByQuest" && s.Before == "false" && s.After == "true");
        Assert.Contains(uShore.Base.ScalarChanges, s => s.Field == "HighLevelLocationId" && s.Before is null && s.After == "sandbox");
        Assert.Contains(uShore.Base.ScalarChanges, s => s.Field == "EscapeTimeLimitPvE" && s.Before == "45" && s.After == "30");
        Assert.Contains(uShore.Base.ScalarChanges, s => s.Field == "BotMaxPvE" && s.Before == "24" && s.After == "18");
        Assert.Contains(uShore.Base.ScalarChanges, s => s.Field == "GlobalContainerChanceModifier" && s.Before == "1" && s.After == "1.35");
        Assert.Contains(uShore.Base.ScalarChanges, s => s.Field == "SavageForceOfflineRaidInPvE" && s.Before == "false" && s.After == "true");

        Assert.Equal(2, uShore.Base.AccessRequirements.Count);
        var menuMode = Assert.Single(uShore.Base.AccessRequirements, m => m.Mode == "menu_PVE");
        var modKeyReq = Assert.Single(menuMode.Modified);
        Assert.Equal("Dorm room 206 key", modKeyReq.DisplayName);
        Assert.Equal(1, modKeyReq.BeforeCount);
        Assert.Equal(2, modKeyReq.AfterCount);
        Assert.Single(menuMode.Removed, r => r.ItemId == TestSptDataBuilder.RoubleItemId);

        Assert.NotNull(uShore.BossSpawns);
        Assert.Single(uShore.BossSpawns!.Added);

        Assert.NotNull(uShore.Extracts);
        Assert.Equal(3, uShore.Extracts!.Exits.Modified.Count);
        Assert.Equal(2, uShore.Extracts.SecretExits.Modified.Count);
        Assert.Equal(2, uShore.Extracts.AllExtracts.Modified.Count);

        // 2. Sliced under --parent Key:
        //    - AddedMaps retains ONLY labyrinth (via AccessRequirements) and excludes secret_bunker!
        //    - Shoreline suppresses Base.ScalarChanges and BossSpawns, and slices AccessRequirements & Extracts to Dorm206KeyId!
        var keySliced = SptDiffEngine.Diff(snapA, snapB, new DiffOptions
        {
            Sections = new HashSet<DiffSectionKind> { DiffSectionKind.Locations },
            ParentFilters = ["Key"],
        }).Locations!;

        var addedKeyMap = Assert.Single(keySliced.AddedMaps);
        Assert.Equal("labyrinth", addedKeyMap.MapKey);

        var kShore = Assert.Single(keySliced.ModifiedMaps);
        Assert.Empty(kShore.Base!.ScalarChanges);
        Assert.Null(kShore.BossSpawns);

        var kMenu = Assert.Single(kShore.Base.AccessRequirements, m => m.Mode == "menu_PVE");
        Assert.Empty(kMenu.Removed); // RoubleItemId sliced out!
        Assert.Single(kMenu.Modified, m => m.ItemId == TestSptDataBuilder.Dorm206KeyId);
        Assert.Single(kShore.Base.AccessRequirements, m => m.Mode == "transit_PVE" && m.Added.Count == 1);

        var kExitMod = Assert.Single(kShore.Extracts!.Exits.Modified);
        Assert.Equal("Dorm_Gate_Key_Exit", kExitMod.After.Name);
        Assert.Equal("Dorm room 206 key", kExitMod.AfterRequiredItemDisplayName);

        var kSecretMod = Assert.Single(kShore.Extracts.SecretExits.Modified);
        Assert.Equal("secret_key_tunnel", kSecretMod.After.Name);
        Assert.Equal("Dorm room 206 key", kSecretMod.AfterItemDisplayName);

        var kAllMod = Assert.Single(kShore.Extracts.AllExtracts.Modified);
        Assert.Equal("All_Key_Gate", kAllMod.After.Name);

        // 3. Sliced under --parent CompletableNoteNode -> retains secret_bunker in AddedMaps and secret_cassette_boat in SecretExits!
        var noteSliced = SptDiffEngine.Diff(snapA, snapB, new DiffOptions
        {
            Sections = new HashSet<DiffSectionKind> { DiffSectionKind.Locations },
            ParentFilters = ["CompletableNoteNode"],
        }).Locations!;

        Assert.Equal("secret_bunker", Assert.Single(noteSliced.AddedMaps).MapKey);
        var nShore = Assert.Single(noteSliced.ModifiedMaps);
        Assert.Null(nShore.Base);
        Assert.Null(nShore.BossSpawns);
        Assert.Empty(nShore.Extracts!.Exits.Modified);
        Assert.Empty(nShore.Extracts.AllExtracts.Modified);
        Assert.Equal("secret_cassette_boat", Assert.Single(nShore.Extracts.SecretExits.Modified).After.Name);
    }

    [Fact]
    public void LocationsDiffEngine_BossSpawns_Enforces_Multiset_Cancellation_And_Strict_OneToOne_Reversal_Symmetry()
    {
        using var builderA = new TestSptDataBuilder();
        using var builderB = new TestSptDataBuilder();

        var rawA = SptDataLoader.LoadFromDirectory(builderA.BuildDefaultDataset());
        var rawB = SptDataLoader.LoadFromDirectory(builderB.BuildDefaultDataset());

        static BossSpawnEntry MakeSpawn(string name, string zone, string triggerId, double chance, string escortAmount = "0") =>
            new(
                BossName: name,
                BossChance: chance,
                BossDifficult: "normal",
                BossEscortType: "followerBully",
                BossEscortDifficult: "normal",
                BossEscortAmount: escortAmount,
                BossZone: zone,
                Time: -1,
                Delay: 0,
                ForceSpawn: false,
                IgnoreMaxBots: false,
                RandomTimeSpawn: false,
                DependKarma: false,
                DependKarmaPvE: false,
                TriggerId: triggerId,
                TriggerName: "",
                SpawnModes: ["pve", "regular"],
                Supports: []);

        var shoreA = rawA.Locations["shoreline"];
        var shoreB = rawB.Locations["shoreline"];

        // Group 1: Exact multiset cancellation + unambiguous 1-to-1 pair on ("bossSanitar", "ZoneResort", "")
        //   A has [chance=30, chance=30], B has [chance=30, chance=55] -> 1 exact 30 cancels, remaining 30 <-> 55 pairs 1-to-1!
        // Group 2: Ambiguous 2-to-1 collapse on ("pmcBot", "ZonePier", "trig_1")
        //   A has [chance=20, chance=40], B has [chance=80] -> MUST NOT pair (2Removed + 1Added in A->B, 1Removed + 2Added in B->A)!
        // Group 3: Pure addition ("bossPartisan", "ZoneWoods", "") in B only!
        var snapA = rawA with
        {
            Locations = new Dictionary<string, LocationData>(rawA.Locations, StringComparer.Ordinal)
            {
                ["shoreline"] = shoreA with
                {
                    BossSpawns =
                    [
                        MakeSpawn("bossSanitar", "ZoneResort", "", 30),
                        MakeSpawn("bossSanitar", "ZoneResort", "", 30),
                        MakeSpawn("pmcBot", "ZonePier", "trig_1", 20),
                        MakeSpawn("pmcBot", "ZonePier", "trig_1", 40),
                    ],
                },
            },
        };

        var snapB = rawB with
        {
            Locations = new Dictionary<string, LocationData>(rawB.Locations, StringComparer.Ordinal)
            {
                ["shoreline"] = shoreB with
                {
                    BossSpawns =
                    [
                        MakeSpawn("bossSanitar", "ZoneResort", "", 30),
                        MakeSpawn("bossSanitar", "ZoneResort", "", 55),
                        MakeSpawn("pmcBot", "ZonePier", "trig_1", 80),
                        MakeSpawn("bossPartisan", "ZoneWoods", "", 25),
                    ],
                },
            },
        };

        var ab = Assert.Single(SptDiffEngine.Diff(snapA, snapB).Locations!.ModifiedMaps).BossSpawns!;
        var ba = Assert.Single(SptDiffEngine.Diff(snapB, snapA).Locations!.ModifiedMaps).BossSpawns!;

        // Verify 1-to-1 pairing on Sanitar and non-pairing on 2-to-1 pmcBot
        var abMod = Assert.Single(ab.Modified);
        Assert.Equal("bossSanitar", abMod.Before.BossName);
        Assert.Equal(30.0, abMod.Before.BossChance);
        Assert.Equal(55.0, abMod.After.BossChance);
        Assert.Equal(2, ab.Removed.Count);
        Assert.Equal(2, ab.Added.Count); // pmcBot(80) + bossPartisan(25)

        // Exact reversal symmetry: Diff(A,B) vs Diff(B,A)
        Assert.Equal(ab.Added, ba.Removed);
        Assert.Equal(ab.Removed, ba.Added);
        Assert.Equal(ab.Modified.Count, ba.Modified.Count);
        for (var i = 0; i < ab.Modified.Count; i++)
        {
            Assert.Equal(ab.Modified[i].Before, ba.Modified[i].After);
            Assert.Equal(ab.Modified[i].After, ba.Modified[i].Before);
        }
    }
}
