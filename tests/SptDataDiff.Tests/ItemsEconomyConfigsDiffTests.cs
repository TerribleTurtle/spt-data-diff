using System.Text.Json;
using SptDataDiff.Core;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Rendering;
using SptDataDiff.Core.Resolution;
using SptDataDiff.Tests.Fixtures;

namespace SptDataDiff.Tests;

public sealed class ItemsEconomyConfigsDiffTests
{
    private static MongoId FakeId(int index) =>
        MongoId.Parse($"10000000000000000000{index:x4}");

    private static JsonElement ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static ItemTemplate MakeItem(
        MongoId id,
        string name,
        MongoId? parentId,
        string type = "Item",
        int? maxUses = null,
        IReadOnlyList<GridSummary>? grids = null,
        string propsJson = "{}") =>
        new(
            Id: id,
            Name: name,
            ParentId: parentId,
            Type: type,
            ProtoId: null,
            Width: 1,
            Height: 1,
            QuestItem: false,
            RarityPvE: "Common",
            MaxUses: maxUses,
            CanSellOnRagfair: true,
            CanRequireOnRagfair: true,
            Grids: grids ?? [],
            Props: ParseJson(propsJson));

    private static SptSnapshot EmptySnapshot(
        IReadOnlyDictionary<string, string>? locales = null,
        IReadOnlyDictionary<MongoId, ItemTemplate>? items = null,
        EconomySection? economy = null,
        IReadOnlyDictionary<string, JsonElement>? configs = null) =>
        new(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            Locales: locales ?? new Dictionary<string, string>(StringComparer.Ordinal),
            Items: items ?? new Dictionary<MongoId, ItemTemplate>(),
            Economy: economy ?? new EconomySection(
                new Dictionary<MongoId, HandbookCategory>(),
                new Dictionary<MongoId, HandbookItem>(),
                new Dictionary<MongoId, double>()),
            Configs: configs ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal),
            Locations: new Dictionary<string, LocationData>(StringComparer.Ordinal),
            Quests: new Dictionary<MongoId, QuestEntry>(),
            Traders: new Dictionary<MongoId, TraderEntry>(),
            Hideout: HideoutSection.Empty,
            Globals: GlobalsSection.Empty,
            Bots: BotsSection.Empty);

    [Fact]
    public void JsonElementDiffer_Treats_Integer_And_Float_Parity_Equal_And_Diffs_Item_Props_Sets()
    {
        var aId = FakeId(0x101);
        var bId = FakeId(0x102);
        var cId = FakeId(0x103);

        var beforeProps = ParseJson($$"""
        {
          "Weight": 1,
          "Ergonomics": 45.0,
          "ConflictingItems": ["{{bId}}", "{{aId}}", "{{aId}}"],
          "KeyIds": ["{{aId}}"],
          "Grids": [
            {
              "_name": "1",
              "_props": {
                "filters": [
                  {
                    "Filter": ["{{bId}}", "{{aId}}", "{{bId}}"],
                    "ExcludedFilter": ["{{cId}}"]
                  }
                ]
              }
            }
          ],
          "Slots": [
            {
              "_name": "mod_muzzle",
              "_props": {
                "filters": [
                  {
                    "TargetItemFilter": ["{{aId}}", "{{bId}}"]
                  }
                ]
              }
            }
          ]
        }
        """);

        // Reorder sets, collapse duplicate aId/bId, flip 1 <-> 1.0 and 45.0 <-> 45 -> 0 diffs!
        var identicalAfterProps = ParseJson($$"""
        {
          "Weight": 1.0,
          "Ergonomics": 45,
          "ConflictingItems": ["{{aId}}", "{{bId}}"],
          "KeyIds": ["{{aId}}"],
          "Grids": [
            {
              "_name": "1",
              "_props": {
                "filters": [
                  {
                    "Filter": ["{{aId}}", "{{bId}}"],
                    "ExcludedFilter": ["{{cId}}"]
                  }
                ]
              }
            }
          ],
          "Slots": [
            {
              "_name": "mod_muzzle",
              "_props": {
                "filters": [
                  {
                    "TargetItemFilter": ["{{bId}}", "{{aId}}"]
                  }
                ]
              }
            }
          ]
        }
        """);

        Assert.True(JsonElementDiffer.NumbersEqual(ParseJson("1"), ParseJson("1.0")));
        Assert.Empty(JsonElementDiffer.DiffItemProps(beforeProps, identicalAfterProps));

        // Now add cId to Filter and remove bId from ConflictingItems
        var mutatedAfterProps = ParseJson($$"""
        {
          "Weight": 1.0,
          "Ergonomics": 45,
          "ConflictingItems": ["{{aId}}"],
          "KeyIds": ["{{aId}}"],
          "Grids": [
            {
              "_name": "1",
              "_props": {
                "filters": [
                  {
                    "Filter": ["{{aId}}", "{{bId}}", "{{cId}}"],
                    "ExcludedFilter": ["{{cId}}"]
                  }
                ]
              }
            }
          ],
          "Slots": [
            {
              "_name": "mod_muzzle",
              "_props": {
                "filters": [
                  {
                    "TargetItemFilter": ["{{bId}}", "{{aId}}"]
                  }
                ]
              }
            }
          ]
        }
        """);

        var changes = JsonElementDiffer.DiffItemProps(beforeProps, mutatedAfterProps);
        Assert.Equal(2, changes.Count);

        var conflictDiff = Assert.Single(changes, c => c.Path == "ConflictingItems");
        Assert.Equal(JsonChangeKind.SetChanged, conflictDiff.Kind);
        Assert.Empty(conflictDiff.SetAdded!);
        Assert.Equal([bId], conflictDiff.SetRemoved!);

        var gridFilterDiff = Assert.Single(changes, c => c.Path.Contains("Filter", StringComparison.Ordinal));
        Assert.Equal(JsonChangeKind.SetChanged, gridFilterDiff.Kind);
        Assert.Equal([cId], gridFilterDiff.SetAdded!);
        Assert.Empty(gridFilterDiff.SetRemoved!);
    }

    [Fact]
    public void ItemsDiffEngine_ParentFilter_Retains_Both_Node_And_Item_Ids_And_Tracks_Spine_And_Props_Mutations()
    {
        var rootId = FakeId(1);
        var keyNodeId = FakeId(2);
        var mechKeyNodeId = FakeId(3);
        var cardNodeId = FakeId(4);
        var key206Id = FakeId(5);
        var key303Id = FakeId(6);
        var newCardItemId = FakeId(7);
        var ammoId = FakeId(8);

        var locales = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"{keyNodeId} Name"] = "Keys",
            [$"{mechKeyNodeId} Name"] = "Mechanical keys",
            [$"{cardNodeId} Name"] = "Electronic keys",
            [$"{key206Id} Name"] = "Dorm room 206 key",
            [$"{key206Id} ShortName"] = "Dorm 206",
            [$"{key303Id} Name"] = "Dorm room 303 key",
            [$"{newCardItemId} Name"] = "TerraGroup Labs keycard",
            [$"{ammoId} Name"] = "5.45x39mm BP",
        };

        var before = EmptySnapshot(
            locales: locales,
            items: new Dictionary<MongoId, ItemTemplate>
            {
                [rootId] = MakeItem(rootId, "Item", null, "Node"),
                [keyNodeId] = MakeItem(keyNodeId, "Key", rootId, "Node"),
                [mechKeyNodeId] = MakeItem(mechKeyNodeId, "KeyMechanical", keyNodeId, "Node"),
                [key206Id] = MakeItem(key206Id, "key_206", mechKeyNodeId, "Item", maxUses: 40, propsJson: """{"MaximumNumberOfUsage": 40, "Weight": 0.01}"""),
                [key303Id] = MakeItem(key303Id, "key_303", mechKeyNodeId, "Item", maxUses: 40),
                [ammoId] = MakeItem(ammoId, "patron_bp", rootId, "Item", propsJson: """{"Damage": 48}"""),
            });

        var after = EmptySnapshot(
            locales: locales,
            items: new Dictionary<MongoId, ItemTemplate>
            {
                [rootId] = MakeItem(rootId, "Item", null, "Node"),
                [keyNodeId] = MakeItem(keyNodeId, "Key", rootId, "Node"),
                [mechKeyNodeId] = MakeItem(mechKeyNodeId, "KeyMechanical", keyNodeId, "Node"),
                // Added Node AND Added Item under Key!
                [cardNodeId] = MakeItem(cardNodeId, "Keycard", keyNodeId, "Node"),
                [newCardItemId] = MakeItem(newCardItemId, "keycard_labs", cardNodeId, "Item", maxUses: 10),
                // Modified key206 (MaxUses 40 -> 25, Weight 0.01 -> 0.02); key303 removed!
                [key206Id] = MakeItem(key206Id, "key_206", mechKeyNodeId, "Item", maxUses: 25, propsJson: """{"MaximumNumberOfUsage": 25, "Weight": 0.02}"""),
                // Unrelated non-Key ammo mutation must be excluded by --parent Key!
                [ammoId] = MakeItem(ammoId, "patron_bp", rootId, "Item", propsJson: """{"Damage": 55}"""),
            });

        var filter = TemplateSubtreeFilter.Create(TemplateHierarchy.FromSnapshots(before, after), ["Key"]);
        Assert.Contains(keyNodeId, filter.AllowedIds);
        Assert.Contains(mechKeyNodeId, filter.AllowedIds);
        Assert.Contains(cardNodeId, filter.AllowedIds);
        Assert.Contains(newCardItemId, filter.AllowedIds);
        Assert.DoesNotContain(ammoId, filter.AllowedIds);

        var names = new DiffNameResolver(before, after);
        var diff = ItemsDiffEngine.Diff(before, after, filter, names);

        Assert.True(diff.HasChanges);
        Assert.Equal(2, diff.Added.Count);
        Assert.Contains(diff.Added, a => a.Id == cardNodeId && a.Type == "Node" && a.DisplayName == "Electronic keys");
        Assert.Contains(diff.Added, a => a.Id == newCardItemId && a.Type == "Item" && a.DisplayName == "TerraGroup Labs keycard");

        var removed = Assert.Single(diff.Removed);
        Assert.Equal(key303Id, removed.Id);
        Assert.Equal("Dorm room 303 key", removed.DisplayName);

        var modified = Assert.Single(diff.Modified);
        Assert.Equal(key206Id, modified.Id);
        Assert.Equal("Dorm room 206 key", modified.DisplayName);
        Assert.Equal("Dorm 206", modified.ShortName);
        Assert.Contains(modified.SpineChanges, s => s.Field == "MaxUses" && s.Before == "40" && s.After == "25");
        // MaximumNumberOfUsage should not be double-reported in PropsChanges when MaxUses spine already captured it
        Assert.DoesNotContain(modified.PropsChanges, p => p.Path == "MaximumNumberOfUsage");
        Assert.Contains(modified.PropsChanges, p => p.Path == "Weight" && p.Kind == JsonChangeKind.Modified);
    }

    [Fact]
    public void EconomyDiffEngine_Applies_MinPricePct_And_MinPriceRub_While_Preserving_Adds_Removals_And_Category_Moves()
    {
        var rootId = FakeId(1);
        var keyNodeId = FakeId(2);
        var keyA = FakeId(10);
        var keyB = FakeId(11);
        var keyMovedAndTinyPrice = FakeId(12);
        var keyAdded = FakeId(13);
        var keyRemoved = FakeId(14);
        var nonKeyAmmo = FakeId(15);

        var catRoot = FakeId(20);
        var catKeysA = FakeId(21);
        var catKeysB = FakeId(22);

        var items = new Dictionary<MongoId, ItemTemplate>
        {
            [rootId] = MakeItem(rootId, "Item", null, "Node"),
            [keyNodeId] = MakeItem(keyNodeId, "Key", rootId, "Node"),
            [keyA] = MakeItem(keyA, "key_a", keyNodeId),
            [keyB] = MakeItem(keyB, "key_b", keyNodeId),
            [keyMovedAndTinyPrice] = MakeItem(keyMovedAndTinyPrice, "key_moved", keyNodeId),
            [keyAdded] = MakeItem(keyAdded, "key_added", keyNodeId),
            [keyRemoved] = MakeItem(keyRemoved, "key_removed", keyNodeId),
            [nonKeyAmmo] = MakeItem(nonKeyAmmo, "ammo_other", rootId),
        };

        var before = EmptySnapshot(
            items: items,
            economy: new EconomySection(
                HandbookCategories: new Dictionary<MongoId, HandbookCategory>
                {
                    [catRoot] = new(catRoot, null),
                    [catKeysA] = new(catKeysA, catRoot),
                    [catKeysB] = new(catKeysB, catRoot),
                },
                HandbookItems: new Dictionary<MongoId, HandbookItem>
                {
                    [keyA] = new(keyA, catKeysA, 10000), // -> 10300 (+3%, +300 RUB: below 5% / 500 RUB)
                    [keyB] = new(keyB, catKeysA, 10000), // -> 12000 (+20%, +2000 RUB: above both)
                    [keyMovedAndTinyPrice] = new(keyMovedAndTinyPrice, catKeysA, 10000), // -> catKeysB, 10100 (+1%: price suppressed, ParentId move MUST still report!)
                    [keyRemoved] = new(keyRemoved, catKeysA, 5000),
                    [nonKeyAmmo] = new(nonKeyAmmo, catRoot, 500), // -> 5000 (filtered out by --parent Key)
                },
                FleaPrices: new Dictionary<MongoId, double>
                {
                    [keyA] = 20000, // -> 20400 (+2%, +400 RUB: suppressed)
                    [keyB] = 20000, // -> 25000 (+25%, +5000 RUB: reported)
                    [keyRemoved] = 9000,
                }));

        var after = EmptySnapshot(
            items: items,
            economy: new EconomySection(
                HandbookCategories: new Dictionary<MongoId, HandbookCategory>
                {
                    [catRoot] = new(catRoot, null),
                    [catKeysA] = new(catKeysA, catRoot),
                    [catKeysB] = new(catKeysB, catKeysA), // Category ParentId moved!
                },
                HandbookItems: new Dictionary<MongoId, HandbookItem>
                {
                    [keyA] = new(keyA, catKeysA, 10300),
                    [keyB] = new(keyB, catKeysA, 12000),
                    [keyMovedAndTinyPrice] = new(keyMovedAndTinyPrice, catKeysB, 10100),
                    [keyAdded] = new(keyAdded, catKeysA, 100), // Tiny price, but Added -> MUST report!
                    [nonKeyAmmo] = new(nonKeyAmmo, catRoot, 5000),
                },
                FleaPrices: new Dictionary<MongoId, double>
                {
                    [keyA] = 20400,
                    [keyB] = 25000,
                    [keyAdded] = 150,
                }));

        var options = new DiffOptions
        {
            ParentFilters = ["Key"],
            MinPricePct = 5.0,
            MinPriceRub = 500.0,
        };
        var filter = TemplateSubtreeFilter.Create(TemplateHierarchy.FromSnapshots(before, after), options.ParentFilters);
        var names = new DiffNameResolver(before, after);

        var diff = EconomyDiffEngine.Diff(before, after, filter, names, options);

        // Category move on catKeysB (used by keyMovedAndTinyPrice) reported
        var catMod = Assert.Single(diff.ModifiedCategories);
        Assert.Equal(catKeysB, catMod.Id);

        // Added & Removed always reported despite small RUB values
        Assert.Equal(keyAdded, Assert.Single(diff.AddedHandbookItems).Id);
        Assert.Equal(keyRemoved, Assert.Single(diff.RemovedHandbookItems).Id);
        Assert.Equal(keyAdded, Assert.Single(diff.AddedFleaPrices).Id);
        Assert.Equal(keyRemoved, Assert.Single(diff.RemovedFleaPrices).Id);

        // keyA suppressed; nonKeyAmmo sliced out; keyB reported with price delta; keyMovedAndTinyPrice reported ONLY for CategoryMove!
        Assert.Equal(2, diff.ModifiedHandbookItems.Count);
        var modB = Assert.Single(diff.ModifiedHandbookItems, m => m.Id == keyB);
        Assert.Null(modB.CategoryMove);
        Assert.NotNull(modB.PriceChange);
        Assert.Equal(2000.0, modB.PriceChange!.AbsoluteDelta);

        var modMoved = Assert.Single(diff.ModifiedHandbookItems, m => m.Id == keyMovedAndTinyPrice);
        Assert.NotNull(modMoved.CategoryMove);
        Assert.Equal(catKeysA, modMoved.CategoryMove!.BeforeParentId);
        Assert.Equal(catKeysB, modMoved.CategoryMove.AfterParentId);
        Assert.Null(modMoved.PriceChange);

        var fleaMod = Assert.Single(diff.ModifiedFleaPrices);
        Assert.Equal(keyB, fleaMod.Id);
    }

    [Fact]
    public void ConfigsDiffEngine_Preserves_CultistCircle_DirectRewards_Multisets_While_Deduplicating_Set_Arrays_And_Presets()
    {
        var keyId = TestSptDataBuilder.Dorm206KeyId;
        var ammoId = TestSptDataBuilder.AmmoItemId;
        var weaponId = TestSptDataBuilder.WeaponItemId;
        var scopeId = TestSptDataBuilder.ScopeItemId;
        var laserId = TestSptDataBuilder.LaserItemId;
        var presetId = FakeId(0x300);
        var traderId = TestSptDataBuilder.TraderPraporId;
        var dailyId = FakeId(0x301);

        var beforeConfigs = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["hideout.json"] = ParseJson($$"""
            {
              "cultistCircle": {
                "rewardItemBlacklist": ["{{ammoId}}", "{{keyId}}", "{{ammoId}}"],
                "directRewards": [
                  {
                    "requiredItems": ["{{keyId}}", "{{ammoId}}", "{{keyId}}"],
                    "reward": ["{{weaponId}}", "{{weaponId}}"],
                    "craftTimeSeconds": 3600,
                    "repeatable": false
                  },
                  {
                    "requiredItems": ["{{ammoId}}"],
                    "reward": ["{{scopeId}}"],
                    "craftTimeSeconds": 1800,
                    "repeatable": true
                  }
                ]
              }
            }
            """),
            ["item.json"] = ParseJson($$"""
            {
              "blacklist": ["{{weaponId}}", "{{keyId}}"],
              "customItemGlobalPresets": [
                {
                  "_id": "{{presetId}}",
                  "_type": "Preset",
                  "_changeWeaponName": false,
                  "_name": "Rifle Preset",
                  "_encyclopedia": "{{weaponId}}",
                  "_parent": "{{FakeId(0x401)}}",
                  "_items": [
                    { "_id": "{{FakeId(0x401)}}", "_tpl": "{{weaponId}}" },
                    { "_id": "{{FakeId(0x402)}}", "_tpl": "{{scopeId}}", "parentId": "{{FakeId(0x401)}}", "slotId": "mod_scope" },
                    { "_id": "{{FakeId(0x403)}}", "_tpl": "{{laserId}}", "parentId": "{{FakeId(0x402)}}", "slotId": "mod_tactical" }
                  ]
                }
              ]
            }
            """),
            ["trader.json"] = ParseJson($$"""
            {
              "updateTime": [
                { "_name": "storyteller", "traderId": "{{TestSptDataBuilder.TraderStorytellerId}}", "seconds": { "min": 3600, "max": 3600 } },
                { "_name": "prapor", "traderId": "{{traderId}}", "seconds": { "min": 1800, "max": 3600 } }
              ]
            }
            """),
            ["quest.json"] = ParseJson($$"""
            {
              "repeatableQuests": [
                {
                  "id": "{{dailyId}}",
                  "name": "Daily",
                  "traderWhitelist": [
                    {
                      "traderId": "{{traderId}}",
                      "rewardBaseWhitelist": ["{{keyId}}", "{{keyId}}", "{{ammoId}}"]
                    }
                  ]
                }
              ]
            }
            """),
        };

        // Reorder directRewards & multiset elements (keeping exact counts 2x keyId, 2x weaponId),
        // deduplicate set blacklists/whitelists, reorder updateTime, and regenerate preset ephemeral _id/_parent!
        var shuffledIdenticalConfigs = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["hideout.json"] = ParseJson($$"""
            {
              "cultistCircle": {
                "rewardItemBlacklist": ["{{keyId}}", "{{ammoId}}"],
                "directRewards": [
                  {
                    "requiredItems": ["{{ammoId}}"],
                    "reward": ["{{scopeId}}"],
                    "craftTimeSeconds": 1800,
                    "repeatable": true
                  },
                  {
                    "requiredItems": ["{{keyId}}", "{{keyId}}", "{{ammoId}}"],
                    "reward": ["{{weaponId}}", "{{weaponId}}"],
                    "craftTimeSeconds": 3600.0,
                    "repeatable": false
                  }
                ]
              }
            }
            """),
            ["item.json"] = ParseJson($$"""
            {
              "blacklist": ["{{keyId}}", "{{weaponId}}"],
              "customItemGlobalPresets": [
                {
                  "_id": "{{presetId}}",
                  "_type": "Preset",
                  "_changeWeaponName": false,
                  "_name": "Rifle Preset",
                  "_encyclopedia": "{{weaponId}}",
                  "_parent": "{{FakeId(0x501)}}",
                  "_items": [
                    { "_id": "{{FakeId(0x503)}}", "_tpl": "{{laserId}}", "parentId": "{{FakeId(0x502)}}", "slotId": "mod_tactical" },
                    { "_id": "{{FakeId(0x501)}}", "_tpl": "{{weaponId}}" },
                    { "_id": "{{FakeId(0x502)}}", "_tpl": "{{scopeId}}", "parentId": "{{FakeId(0x501)}}", "slotId": "mod_scope" }
                  ]
                }
              ]
            }
            """),
            ["trader.json"] = ParseJson($$"""
            {
              "updateTime": [
                { "_name": "prapor", "traderId": "{{traderId}}", "seconds": { "min": 1800, "max": 3600 } },
                { "_name": "storyteller", "traderId": "{{TestSptDataBuilder.TraderStorytellerId}}", "seconds": { "min": 3600, "max": 3600 } }
              ]
            }
            """),
            ["quest.json"] = ParseJson($$"""
            {
              "repeatableQuests": [
                {
                  "id": "{{dailyId}}",
                  "name": "Daily",
                  "traderWhitelist": [
                    {
                      "traderId": "{{traderId}}",
                      "rewardBaseWhitelist": ["{{ammoId}}", "{{keyId}}"]
                    }
                  ]
                }
              ]
            }
            """),
        };

        var snapBefore = EmptySnapshot(configs: beforeConfigs);
        var snapShuffled = EmptySnapshot(configs: shuffledIdenticalConfigs);
        var noChanges = ConfigsDiffEngine.Diff(snapBefore, snapShuffled, TemplateSubtreeFilter.Unfiltered);
        Assert.False(noChanges.HasChanges);

        // Now change ONLY multiset multiplicity in cultistCircle.directRewards (2x keyId -> 3x keyId, 2x weaponId -> 1x weaponId)
        var multisetMutatedConfigs = new Dictionary<string, JsonElement>(shuffledIdenticalConfigs, StringComparer.Ordinal)
        {
            ["hideout.json"] = ParseJson($$"""
            {
              "cultistCircle": {
                "rewardItemBlacklist": ["{{keyId}}", "{{ammoId}}"],
                "directRewards": [
                  {
                    "requiredItems": ["{{ammoId}}"],
                    "reward": ["{{scopeId}}"],
                    "craftTimeSeconds": 1800,
                    "repeatable": true
                  },
                  {
                    "requiredItems": ["{{keyId}}", "{{keyId}}", "{{keyId}}", "{{ammoId}}"],
                    "reward": ["{{weaponId}}"],
                    "craftTimeSeconds": 3600,
                    "repeatable": false
                  }
                ]
              }
            }
            """),
        };

        var snapMutated = EmptySnapshot(configs: multisetMutatedConfigs);
        var multisetDiff = ConfigsDiffEngine.Diff(snapBefore, snapMutated, TemplateSubtreeFilter.Unfiltered);
        Assert.True(multisetDiff.HasChanges);
        var hideoutDiff = Assert.Single(multisetDiff.ModifiedFiles);
        Assert.Equal("hideout.json", hideoutDiff.FileName);
        Assert.Equal(2, hideoutDiff.Changes.Count);
        var reqChange = Assert.Single(hideoutDiff.Changes, c => c.Path.EndsWith(".requiredItems", StringComparison.Ordinal));
        Assert.Equal(JsonChangeKind.MultisetChanged, reqChange.Kind);
        var reqDelta = Assert.Single(reqChange.MultisetDeltas!);
        Assert.Equal(keyId.Value, reqDelta.Element);
        Assert.Equal(2, reqDelta.BeforeCount);
        Assert.Equal(3, reqDelta.AfterCount);

        var rewChange = Assert.Single(hideoutDiff.Changes, c => c.Path.EndsWith(".reward", StringComparison.Ordinal));
        Assert.Equal(JsonChangeKind.MultisetChanged, rewChange.Kind);
        var rewDelta = Assert.Single(rewChange.MultisetDeltas!);
        Assert.Equal(weaponId.Value, rewDelta.Element);
        Assert.Equal(2, rewDelta.BeforeCount);
        Assert.Equal(1, rewDelta.AfterCount);
    }

    [Fact]
    public void ConfigsDiffEngine_Slices_ObjectKeys_LootMaxSpawnLimits_ArrayElements_And_Gifts_Under_ParentFilter()
    {
        var rootId = TestSptDataBuilder.RootNodeId;
        var keyNodeId = TestSptDataBuilder.KeyNodeId;
        var mechKeyNodeId = TestSptDataBuilder.MechKeyNodeId;
        var dormKeyId = TestSptDataBuilder.Dorm206KeyId;
        var ammoId = TestSptDataBuilder.AmmoItemId;
        var weaponId = TestSptDataBuilder.WeaponItemId;

        var items = new Dictionary<MongoId, ItemTemplate>
        {
            [rootId] = MakeItem(rootId, "Item", null, "Node"),
            [keyNodeId] = MakeItem(keyNodeId, "Key", rootId, "Node"),
            [mechKeyNodeId] = MakeItem(mechKeyNodeId, "KeyMechanical", keyNodeId, "Node"),
            [dormKeyId] = MakeItem(dormKeyId, "key_dorm_206", mechKeyNodeId, "Item"),
            [ammoId] = MakeItem(ammoId, "patron_545", rootId, "Item"),
            [weaponId] = MakeItem(weaponId, "weapon_rifle", rootId, "Item"),
        };

        var beforeConfigs = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["location.json"] = ParseJson($$"""
            {
              "looseLootMultiplier": { "shoreline": 1.0 },
              "lootMaxSpawnLimits": {
                "shoreline": {
                  "{{dormKeyId}}": 1,
                  "{{ammoId}}": 5
                },
                "woods": {
                  "{{weaponId}}": 2
                }
              }
            }
            """),
            ["gifts.json"] = ParseJson($$"""
            {
              "gifts": {
                "PromoKeyGift": {
                  "sender": "System",
                  "items": [
                    { "_id": "{{FakeId(0x601)}}", "_tpl": "{{dormKeyId}}", "upd": { "StackObjectsCount": 1 } },
                    { "_id": "{{FakeId(0x602)}}", "_tpl": "{{weaponId}}", "upd": { "StackObjectsCount": 1 } }
                  ]
                }
              }
            }
            """),
            ["bot.json"] = ParseJson($$"""
            {
              "itemSpawnLimits": {
                "pmc": {
                  "{{dormKeyId}}": 1,
                  "{{ammoId}}": 4
                }
              },
              "rewardByRole": {
                "prapor": "{{dormKeyId}}",
                "skier": "{{ammoId}}"
              }
            }
            """),
            ["weather.json"] = ParseJson("""{ "acceleration": 7 }"""),
        };

        // First mutate ONLY non-Key entries (looseLootMultiplier, ammoId & weaponId spawn limits, weaponId in gift, weather.json)
        var nonKeyMutatedConfigs = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["location.json"] = ParseJson($$"""
            {
              "looseLootMultiplier": { "shoreline": 2.5 },
              "lootMaxSpawnLimits": {
                "shoreline": {
                  "{{dormKeyId}}": 1,
                  "{{ammoId}}": 99
                },
                "woods": {
                  "{{weaponId}}": 50
                }
              }
            }
            """),
            ["gifts.json"] = ParseJson($$"""
            {
              "gifts": {
                "PromoKeyGift": {
                  "sender": "Prapor",
                  "items": [
                    { "_id": "{{FakeId(0x701)}}", "_tpl": "{{dormKeyId}}", "upd": { "StackObjectsCount": 1 } },
                    { "_id": "{{FakeId(0x702)}}", "_tpl": "{{weaponId}}", "upd": { "StackObjectsCount": 5 } }
                  ]
                }
              }
            }
            """),
            ["bot.json"] = ParseJson($$"""
            {
              "itemSpawnLimits": {
                "pmc": {
                  "{{dormKeyId}}": 1,
                  "{{ammoId}}": 10
                }
              },
              "rewardByRole": {
                "prapor": "{{dormKeyId}}",
                "skier": "{{weaponId}}"
              }
            }
            """),
            ["weather.json"] = ParseJson("""{ "acceleration": 14 }"""),
        };

        var snapBefore = EmptySnapshot(items: items, configs: beforeConfigs);
        var snapNonKeyAfter = EmptySnapshot(items: items, configs: nonKeyMutatedConfigs);
        var keyFilter = TemplateSubtreeFilter.Create(TemplateHierarchy.FromSnapshots(snapBefore, snapNonKeyAfter), ["Key"]);

        var slicedClean = ConfigsDiffEngine.Diff(snapBefore, snapNonKeyAfter, keyFilter);
        Assert.False(slicedClean.HasChanges);

        // Now mutate Dorm206KeyId in lootMaxSpawnLimits (1 -> 3) AND in gifts.json (StackObjectsCount 1 -> 2)
        var keyMutatedConfigs = new Dictionary<string, JsonElement>(nonKeyMutatedConfigs, StringComparer.Ordinal)
        {
            ["location.json"] = ParseJson($$"""
            {
              "looseLootMultiplier": { "shoreline": 2.5 },
              "lootMaxSpawnLimits": {
                "shoreline": {
                  "{{dormKeyId}}": 3,
                  "{{ammoId}}": 99
                }
              }
            }
            """),
            ["gifts.json"] = ParseJson($$"""
            {
              "gifts": {
                "PromoKeyGift": {
                  "sender": "Prapor",
                  "items": [
                    { "_id": "{{FakeId(0x801)}}", "_tpl": "{{dormKeyId}}", "upd": { "StackObjectsCount": 2 } },
                    { "_id": "{{FakeId(0x802)}}", "_tpl": "{{weaponId}}", "upd": { "StackObjectsCount": 5 } }
                  ]
                }
              }
            }
            """),
        };

        var snapKeyAfter = EmptySnapshot(items: items, configs: keyMutatedConfigs);
        var slicedMutated = ConfigsDiffEngine.Diff(snapBefore, snapKeyAfter, keyFilter);
        Assert.True(slicedMutated.HasChanges);
        Assert.Equal(2, slicedMutated.ModifiedFiles.Count);

        var locCfg = Assert.Single(slicedMutated.ModifiedFiles, f => f.FileName == "location.json");
        var keyLimitChange = Assert.Single(locCfg.Changes);
        Assert.Equal($"lootMaxSpawnLimits.shoreline.{dormKeyId}", keyLimitChange.Path);
        Assert.Equal(JsonChangeKind.Modified, keyLimitChange.Kind);

        var giftCfg = Assert.Single(slicedMutated.ModifiedFiles, f => f.FileName == "gifts.json");
        Assert.NotEmpty(giftCfg.Changes);
    }

    [Fact]
    public void ItemsDiffEngine_Ignores_Reordered_Named_Grids_With_Zero_Spine_Or_Props_Diff()
    {
        var rigId = FakeId(0x910);
        var beforeProps = """
        {
          "Grids": [
            { "_name": "main", "_props": { "cellsH": 2, "cellsV": 3 } },
            { "_name": "pouch", "_props": { "cellsH": 1, "cellsV": 2 } }
          ]
        }
        """;
        var afterProps = """
        {
          "Grids": [
            { "_name": "pouch", "_props": { "cellsH": 1, "cellsV": 2 } },
            { "_name": "main", "_props": { "cellsH": 2, "cellsV": 3 } }
          ]
        }
        """;

        var beforeItem = MakeItem(
            rigId,
            "rig_reordered",
            parentId: null,
            grids: [new GridSummary("main", 2, 3, null, null), new GridSummary("pouch", 1, 2, null, null)],
            propsJson: beforeProps);
        var afterItem = MakeItem(
            rigId,
            "rig_reordered",
            parentId: null,
            grids: [new GridSummary("pouch", 1, 2, null, null), new GridSummary("main", 2, 3, null, null)],
            propsJson: afterProps);

        var snapA = EmptySnapshot(items: new Dictionary<MongoId, ItemTemplate> { [rigId] = beforeItem });
        var snapB = EmptySnapshot(items: new Dictionary<MongoId, ItemTemplate> { [rigId] = afterItem });

        var report = SptDiffEngine.Diff(snapA, snapB);
        Assert.False(report.HasChangesOrAlerts);
        Assert.Empty(report.Items!.Modified);
    }

    [Fact]
    public void JsonElementDiffer_Maintains_Reversal_Symmetry_For_CultistRewards_And_CanonicalItemTrees()
    {
        var req1 = FakeId(0x921);
        var req2 = FakeId(0x922);
        var req3 = FakeId(0x923);
        var rew = FakeId(0x924);

        // Site 3: 2 distinct cultist recipes sharing the same reward collapsing into 1 recipe
        var cultistA = ParseJson($$"""
        {
          "cultistCircle": {
            "directRewards": [
              { "requiredItems": ["{{req1}}"], "reward": ["{{rew}}"] },
              { "requiredItems": ["{{req2}}"], "reward": ["{{rew}}"] }
            ]
          }
        }
        """);
        var cultistB = ParseJson($$"""
        {
          "cultistCircle": {
            "directRewards": [
              { "requiredItems": ["{{req3}}"], "reward": ["{{rew}}"] }
            ]
          }
        }
        """);

        var cultistAB = JsonElementDiffer.DiffConfigElements(cultistA, cultistB);
        var cultistBA = JsonElementDiffer.DiffConfigElements(cultistB, cultistA);

        Assert.Equal(2, cultistAB.Count(c => c.Kind == JsonChangeKind.Removed));
        Assert.Equal(1, cultistAB.Count(c => c.Kind == JsonChangeKind.Added));
        Assert.DoesNotContain(cultistAB, c => c.Kind is JsonChangeKind.Modified or JsonChangeKind.MultisetChanged);

        Assert.Equal(1, cultistBA.Count(c => c.Kind == JsonChangeKind.Removed));
        Assert.Equal(2, cultistBA.Count(c => c.Kind == JsonChangeKind.Added));
        Assert.DoesNotContain(cultistBA, c => c.Kind is JsonChangeKind.Modified or JsonChangeKind.MultisetChanged);

        // Site 4: 2 distinct gift item stacks sharing the same _tpl collapsing into 1 stack
        var giftA = ParseJson($$"""
        {
          "gifts": {
            "Pack": {
              "items": [
                { "_tpl": "{{rew}}", "upd": { "StackObjectsCount": 1 } },
                { "_tpl": "{{rew}}", "upd": { "StackObjectsCount": 2 } }
              ]
            }
          }
        }
        """);
        var giftB = ParseJson($$"""
        {
          "gifts": {
            "Pack": {
              "items": [
                { "_tpl": "{{rew}}", "upd": { "StackObjectsCount": 3 } }
              ]
            }
          }
        }
        """);

        var giftAB = JsonElementDiffer.DiffConfigElements(giftA, giftB);
        var giftBA = JsonElementDiffer.DiffConfigElements(giftB, giftA);

        Assert.Equal(2, giftAB.Count(c => c.Kind == JsonChangeKind.Removed));
        Assert.Equal(1, giftAB.Count(c => c.Kind == JsonChangeKind.Added));
        Assert.DoesNotContain(giftAB, c => c.Kind == JsonChangeKind.Modified);

        Assert.Equal(1, giftBA.Count(c => c.Kind == JsonChangeKind.Removed));
        Assert.Equal(2, giftBA.Count(c => c.Kind == JsonChangeKind.Added));
        Assert.DoesNotContain(giftBA, c => c.Kind == JsonChangeKind.Modified);
    }

    [Fact]
    public void JsonElementDiffer_Normalizes_NegativeZero_In_SemanticSignature()
    {
        // Duplicate recipes differing only in -0.0 vs 0: if SemanticSignature disagrees on "-0" vs "0",
        // exact multiset cancellation fails and 2-to-2 matching cannot collapse them, producing false diffs!
        var req = FakeId(0x931);
        var rew = FakeId(0x932);
        var before = ParseJson($$"""
        {
          "cultistCircle": {
            "directRewards": [
              { "requiredItems": ["{{req}}"], "reward": ["{{rew}}"], "bonus": -0.0 },
              { "requiredItems": ["{{req}}"], "reward": ["{{rew}}"], "bonus": -0 }
            ]
          }
        }
        """);
        var after = ParseJson($$"""
        {
          "cultistCircle": {
            "directRewards": [
              { "requiredItems": ["{{req}}"], "reward": ["{{rew}}"], "bonus": 0 },
              { "requiredItems": ["{{req}}"], "reward": ["{{rew}}"], "bonus": 0.0 }
            ]
          }
        }
        """);
        Assert.Empty(JsonElementDiffer.DiffConfigElements(before, after));
    }

    [Fact]
    public void ItemsDiffEngine_Emits_Lossless_Reparentings_And_BulkPropertyRollups_At_100_Item_Threshold_And_Compacts_Default_Markdown()
    {
        var rootId = FakeId(0x1f00);
        var parentA = FakeId(0x1f01);
        var parentB = FakeId(0x1f02);

        var locales = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"{rootId} Name"] = "Item Root",
            [$"{parentA} Name"] = "Info Parent",
            [$"{parentB} Name"] = "QuestItem Parent",
        };

        var beforeItems = new Dictionary<MongoId, ItemTemplate>
        {
            [rootId] = MakeItem(rootId, "ItemRoot", null, type: "Node"),
            [parentA] = MakeItem(parentA, "InfoNode", rootId, type: "Node"),
            [parentB] = MakeItem(parentB, "QuestItemNode", rootId, type: "Node"),
        };
        var afterItems = new Dictionary<MongoId, ItemTemplate>(beforeItems);

        // 100 items get RagfairLevelToTrade = 0 (50 as int 0, 50 as float 0.0 to prove numeric canonical grouping):
        // - indices 0..94 (95 items): bulk-only under parentA
        // - indices 95..97 (3 items): bulk prop + reparented parentA -> parentB
        // - index 98 (1 item): bulk prop + reparented null -> parentA
        // - index 99 (1 item): bulk prop + outlier Weight 1 -> 2.5 under parentA
        for (var i = 0; i < 100; i++)
        {
            var id = FakeId(0x2000 + i);
            locales[$"{id} Name"] = $"Bulk Item {i:D3}";
            locales[$"{id} ShortName"] = $"B{i:D3}";

            MongoId? bParent = i == 98 ? null : parentA;
            MongoId? aParent = i is >= 95 and <= 97 ? parentB : parentA;

            var ragfairToken = (i % 2 == 0) ? "0" : "0.0";
            var afterProps = i == 99
                ? $$"""{"Weight": 2.5, "RagfairLevelToTrade": {{ragfairToken}}}"""
                : $$"""{"Weight": 1, "RagfairLevelToTrade": {{ragfairToken}}}""";

            beforeItems[id] = MakeItem(id, $"bulk_item_{i:D3}", bParent, propsJson: """{"Weight": 1}""");
            afterItems[id] = MakeItem(id, $"bulk_item_{i:D3}", aParent, propsJson: afterProps);
        }

        // 5 outlier items get RagfairLevelToTrade = 2 (below BulkRollupMinItems = 100 -> must NOT roll up)
        for (var i = 0; i < 5; i++)
        {
            var id = FakeId(0x2100 + i);
            locales[$"{id} Name"] = $"TierTwo Item {i}";
            locales[$"{id} ShortName"] = $"T2_{i}";
            beforeItems[id] = MakeItem(id, $"tiertwo_{i}", parentA, propsJson: """{"Weight": 1}""");
            afterItems[id] = MakeItem(id, $"tiertwo_{i}", parentA, propsJson: """{"Weight": 1, "RagfairLevelToTrade": 2}""");
        }

        var beforeSnap = EmptySnapshot(locales: locales, items: beforeItems);
        var afterSnap = EmptySnapshot(locales: locales, items: afterItems);

        var report = SptDiffEngine.Diff(beforeSnap, afterSnap);
        Assert.NotNull(report.Items);

        // 1. JSON model remains 100% lossless across all 105 modified items
        Assert.Equal(105, report.Items!.Modified.Count);
        Assert.Equal(100, ItemsDiffEngine.BulkRollupMinItems);

        // 2. BulkPropertyRollups captures the 100-item RagfairLevelToTrade=0 group and excludes the 5-item RagfairLevelToTrade=2 group
        var rollup = Assert.Single(report.Items.BulkPropertyRollups);
        Assert.Equal("RagfairLevelToTrade", rollup.Path);
        Assert.Equal(JsonChangeKind.Added, rollup.Kind);
        Assert.Equal(100, rollup.ItemCount);
        Assert.True(rollup.AfterValue.HasValue);
        Assert.Equal(0, rollup.AfterValue!.Value.GetInt32());

        // 3. Reparentings groups parentA -> parentB (3 items) and null -> parentA (1 item), sorted by ItemCount desc
        Assert.Equal(2, report.Items.Reparentings.Count);
        Assert.Equal(parentA, report.Items.Reparentings[0].BeforeParentId);
        Assert.Equal("Info Parent", report.Items.Reparentings[0].BeforeParentDisplayName);
        Assert.Equal(parentB, report.Items.Reparentings[0].AfterParentId);
        Assert.Equal("QuestItem Parent", report.Items.Reparentings[0].AfterParentDisplayName);
        Assert.Equal(3, report.Items.Reparentings[0].ItemCount);
        Assert.Equal([FakeId(0x2000 + 95), FakeId(0x2000 + 96), FakeId(0x2000 + 97)], report.Items.Reparentings[0].ItemIds);

        Assert.Null(report.Items.Reparentings[1].BeforeParentId);
        Assert.Null(report.Items.Reparentings[1].BeforeParentDisplayName);
        Assert.Equal(parentA, report.Items.Reparentings[1].AfterParentId);
        Assert.Equal(1, report.Items.Reparentings[1].ItemCount);
        Assert.Equal([FakeId(0x2000 + 98)], report.Items.Reparentings[1].ItemIds);

        // 4. Default compacted Markdown renders rollup tables, collapses the 95 bulk-only items, and retains all outliers & reparented spine items
        var defaultMd = MarkdownDiffRenderer.Render(report);
        Assert.Contains("### Parent Hierarchy Migrations", defaultMd, StringComparison.Ordinal);
        Assert.Contains("### Bulk Schema Property Rollups", defaultMd, StringComparison.Ordinal);
        Assert.Contains("| `_props.RagfairLevelToTrade` | Added | `0` | 100 |", defaultMd, StringComparison.Ordinal);
        Assert.Contains("95 item(s) with only bulk rolled-up property changes omitted", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("**Bulk Item 000**", defaultMd, StringComparison.Ordinal);
        Assert.Contains("**Bulk Item 095**", defaultMd, StringComparison.Ordinal);
        Assert.Contains("**Bulk Item 098**", defaultMd, StringComparison.Ordinal);
        Assert.Contains("**Bulk Item 099**", defaultMd, StringComparison.Ordinal);
        Assert.Contains("`_props.Weight` (**Modified**): `1` -> `2.5`", defaultMd, StringComparison.Ordinal);
        Assert.Contains("**TierTwo Item 0**", defaultMd, StringComparison.Ordinal);
        Assert.Contains("`_props.RagfairLevelToTrade` (**Added**): `2`", defaultMd, StringComparison.Ordinal);

        // 5. --full Markdown expands all 105 items including Bulk Item 000 and its _props.RagfairLevelToTrade line
        var fullMd = MarkdownDiffRenderer.Render(report, fullMarkdown: true);
        Assert.Contains("### Parent Hierarchy Migrations", fullMd, StringComparison.Ordinal);
        Assert.Contains("### Bulk Schema Property Rollups", fullMd, StringComparison.Ordinal);
        Assert.DoesNotContain("omitted", fullMd, StringComparison.Ordinal);
        Assert.Contains("**Bulk Item 000**", fullMd, StringComparison.Ordinal);
        Assert.Contains("`_props.RagfairLevelToTrade` (**Added**): `0`", fullMd, StringComparison.Ordinal);

        // 6. --parent slicing to QuestItemNode includes only the 3 reparented items (< 100 -> 0 bulk rollups)
        var slicedReport = SptDiffEngine.Diff(
            beforeSnap,
            afterSnap,
            new DiffOptions { ParentFilters = ["QuestItemNode"] });
        Assert.NotNull(slicedReport.Items);
        Assert.Equal(3, slicedReport.Items!.Modified.Count);
        Assert.Empty(slicedReport.Items.BulkPropertyRollups);
        var slicedReparent = Assert.Single(slicedReport.Items.Reparentings);
        Assert.Equal(3, slicedReparent.ItemCount);
    }

    [Fact]
    public void ItemsDiffEngine_RollsUp_Bulk_Mirrored_Spine_Props_And_Collapses_Default_Markdown()
    {
        var rootId = FakeId(0x0001);
        var parentA = FakeId(0x0010);
        var parentB = FakeId(0x0020);

        var locales = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"{rootId} Name"] = "Item Root",
            [$"{parentA} Name"] = "Keys Parent",
            [$"{parentB} Name"] = "Special Keys Parent",
        };

        var beforeItems = new Dictionary<MongoId, ItemTemplate>
        {
            [rootId] = MakeItem(rootId, "ItemRoot", null, type: "Node"),
            [parentA] = MakeItem(parentA, "KeysNode", rootId, type: "Node"),
            [parentB] = MakeItem(parentB, "SpecialKeysNode", rootId, type: "Node"),
        };
        var afterItems = new Dictionary<MongoId, ItemTemplate>(beforeItems);

        // 100 items gain mirrored _props spine fields RarityPvE="Common" and MaximumNumberOfUsage=40:
        // - indices 0..97 (98 items): bulk mirrored spine changes only
        // - index 98 (1 item): bulk mirrored spine changes + reparented parentA -> parentB
        // - index 99 (1 item): bulk mirrored spine changes + outlier Width 1 -> 2
        for (var i = 0; i < 100; i++)
        {
            var id = FakeId(0x2500 + i);
            locales[$"{id} Name"] = $"Spine Bulk Item {i:D3}";
            locales[$"{id} ShortName"] = $"SB{i:D3}";

            var aParent = i == 98 ? parentB : parentA;
            var afterWidth = i == 99 ? 2 : 1;

            beforeItems[id] = MakeItem(
                id,
                $"spine_bulk_{i:D3}",
                parentA,
                propsJson: """{"Width": 1}""") with
            {
                RarityPvE = null,
            };
            afterItems[id] = MakeItem(
                id,
                $"spine_bulk_{i:D3}",
                aParent,
                maxUses: 40,
                propsJson: $$"""{"Width": {{afterWidth}}, "RarityPvE": "Common", "MaximumNumberOfUsage": 40}""") with
            {
                Width = afterWidth,
                RarityPvE = "Common",
            };
        }

        var beforeSnap = EmptySnapshot(locales: locales, items: beforeItems);
        var afterSnap = EmptySnapshot(locales: locales, items: afterItems);

        var report = SptDiffEngine.Diff(beforeSnap, afterSnap);
        Assert.NotNull(report.Items);
        Assert.Equal(100, report.Items!.Modified.Count);

        // PropsChanges must remain empty (mirrored props are on SpineChanges, never duplicated in PropsChanges)
        Assert.All(report.Items.Modified, static m => Assert.Empty(m.PropsChanges));

        Assert.Equal(2, report.Items.BulkPropertyRollups.Count);
        var maxUsesRollup = Assert.Single(report.Items.BulkPropertyRollups, r => r.Path == "MaximumNumberOfUsage");
        Assert.Equal(JsonChangeKind.Added, maxUsesRollup.Kind);
        Assert.Equal(100, maxUsesRollup.ItemCount);
        Assert.Equal(40, maxUsesRollup.AfterValue!.Value.GetInt32());

        var rarityRollup = Assert.Single(report.Items.BulkPropertyRollups, r => r.Path == "RarityPvE");
        Assert.Equal(JsonChangeKind.Added, rarityRollup.Kind);
        Assert.Equal(100, rarityRollup.ItemCount);
        Assert.Equal("Common", rarityRollup.AfterValue!.Value.GetString());

        var defaultMd = MarkdownDiffRenderer.Render(report);
        Assert.Contains("| `_props.RarityPvE` | Added | `\"Common\"` | 100 |", defaultMd, StringComparison.Ordinal);
        Assert.Contains("| `_props.MaximumNumberOfUsage` | Added | `40` | 100 |", defaultMd, StringComparison.Ordinal);
        Assert.Contains("98 item(s) with only bulk rolled-up property changes omitted", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("**Spine Bulk Item 000**", defaultMd, StringComparison.Ordinal);
        Assert.Contains("**Spine Bulk Item 098**", defaultMd, StringComparison.Ordinal);
        Assert.Contains("`ParentId`:", defaultMd, StringComparison.Ordinal);
        Assert.Contains("**Spine Bulk Item 099**", defaultMd, StringComparison.Ordinal);
        Assert.Contains("`Width`: `1` -> `2`", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("`RarityPvE`: `null` -> `Common`", defaultMd, StringComparison.Ordinal);
        Assert.DoesNotContain("`MaxUses`: `null` -> `40`", defaultMd, StringComparison.Ordinal);

        var fullMd = MarkdownDiffRenderer.Render(report, fullMarkdown: true);
        Assert.DoesNotContain("omitted", fullMd, StringComparison.Ordinal);
        Assert.Contains("**Spine Bulk Item 000**", fullMd, StringComparison.Ordinal);
        Assert.Contains("`RarityPvE`: `null` -> `Common`", fullMd, StringComparison.Ordinal);
        Assert.Contains("`MaxUses`: `null` -> `40`", fullMd, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfigsDiffEngine_Spt417_Core_Http_And_SptLogger_Changes_Diff_Cleanly()
    {
        var shotgunId = FakeId(0x4171);

        var beforeCore = ParseJson($$"""
        {
          "fixes": {
            "fixShotgunDispersion": true,
            "shotgunIdsToFix": ["{{shotgunId}}"],
            "removeModItemsFromProfile": false,
            "removeInvalidTradersFromProfile": false,
            "fixProfileBreakingInventoryItemIssues": false
          },
          "features": {
            "compressProfile": true
          }
        }
        """);

        var afterCore = ParseJson($$"""
        {
          "fixes": {
            "fixShotgunDispersion": true,
            "shotgunIdsToFix": ["{{shotgunId}}"],
            "purgeDisabledModdedContent": false,
            "fixProfileBreakingInventoryItemIssues": false
          },
          "features": {
            "compressProfile": true,
            "hideLauncherProfiles": false
          }
        }
        """);

        var beforeHttp = ParseJson("""
        {
          "ip": "127.0.0.1",
          "port": 6969,
          "serverImagePathOverride": {}
        }
        """);

        var afterHttp = ParseJson("""
        {
          "ip": "127.0.0.1",
          "port": 6969,
          "serverImagePathOverride": {},
          "trustedProxies": []
        }
        """);

        var afterHttpWithCidrs = ParseJson("""
        {
          "ip": "127.0.0.1",
          "port": 6969,
          "serverImagePathOverride": {},
          "trustedProxies": ["172.18.0.0/16", "10.0.0.1"]
        }
        """);

        var beforeLogger = ParseJson("""
        {
          "loggers": [
            {
              "type": "File",
              "logLevel": "Information",
              "filePath": "./user/logs/spt/",
              "filters": [
                { "type": "Exclude", "name": ".*RequestLogger", "matchingType": "Regex" },
                { "type": "Exclude", "name": "Microsoft.*", "matchingType": "Regex" }
              ]
            },
            {
              "type": "Console",
              "logLevel": "Information",
              "filters": [
                { "type": "Exclude", "name": "Microsoft.*", "matchingType": "Regex" }
              ]
            }
          ]
        }
        """);

        var afterLogger = ParseJson("""
        {
          "loggers": [
            {
              "type": "File",
              "logLevel": "Information",
              "filePath": "./user/logs/spt/",
              "filters": [
                { "type": "Exclude", "name": ".*RequestLogger", "matchingType": "Regex" },
                { "type": "Exclude", "name": "Microsoft.*", "matchingType": "Regex", "maxLogLevel": "Warning" }
              ]
            },
            {
              "type": "Console",
              "logLevel": "Information",
              "filters": [
                { "type": "Exclude", "name": "Microsoft.*", "matchingType": "Regex", "maxLogLevel": "Warning" }
              ]
            }
          ]
        }
        """);

        var items = new Dictionary<MongoId, ItemTemplate>
        {
            [shotgunId] = MakeItem(shotgunId, "Shotgun", parentId: null),
        };

        var beforeSnap = EmptySnapshot(
            items: items,
            configs: new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["core.json"] = beforeCore,
                ["http.json"] = beforeHttp,
                ["sptLogger.json"] = beforeLogger,
            });

        var afterSnap = EmptySnapshot(
            items: items,
            configs: new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["core.json"] = afterCore,
                ["http.json"] = afterHttp,
                ["sptLogger.json"] = afterLogger,
            });

        var report = SptDiffEngine.Diff(beforeSnap, afterSnap);
        Assert.NotNull(report.Configs);
        Assert.Empty(report.Configs!.AddedFiles);
        Assert.Empty(report.Configs.RemovedFiles);
        Assert.Equal(3, report.Configs.ModifiedFiles.Count);

        var coreDiff = Assert.Single(report.Configs.ModifiedFiles, f => f.FileName == "core.json");
        Assert.Equal(4, coreDiff.Changes.Count);
        Assert.Contains(coreDiff.Changes, c => c.Path == "fixes.removeModItemsFromProfile" && c.Kind == JsonChangeKind.Removed);
        Assert.Contains(coreDiff.Changes, c => c.Path == "fixes.removeInvalidTradersFromProfile" && c.Kind == JsonChangeKind.Removed);
        Assert.Contains(coreDiff.Changes, c => c.Path == "fixes.purgeDisabledModdedContent" && c.Kind == JsonChangeKind.Added && c.AfterValue?.ValueKind == JsonValueKind.False);
        Assert.Contains(coreDiff.Changes, c => c.Path == "features.hideLauncherProfiles" && c.Kind == JsonChangeKind.Added && c.AfterValue?.ValueKind == JsonValueKind.False);

        var httpDiff = Assert.Single(report.Configs.ModifiedFiles, f => f.FileName == "http.json");
        var trustedAdded = Assert.Single(httpDiff.Changes);
        Assert.Equal("trustedProxies", trustedAdded.Path);
        Assert.Equal(JsonChangeKind.Added, trustedAdded.Kind);
        Assert.Equal(JsonValueKind.Array, trustedAdded.AfterValue?.ValueKind);
        Assert.Equal(0, trustedAdded.AfterValue!.Value.GetArrayLength());

        var loggerDiff = Assert.Single(report.Configs.ModifiedFiles, f => f.FileName == "sptLogger.json");
        Assert.Equal(2, loggerDiff.Changes.Count);
        Assert.Contains(loggerDiff.Changes, c => c.Path == "loggers[0].filters[1].maxLogLevel" && c.Kind == JsonChangeKind.Added && c.AfterValue?.GetString() == "Warning");
        Assert.Contains(loggerDiff.Changes, c => c.Path == "loggers[1].filters[0].maxLogLevel" && c.Kind == JsonChangeKind.Added && c.AfterValue?.GetString() == "Warning");

        // Populating http.json trustedProxies with non-MongoId IP/CIDR strings must diff cleanly via positional entries
        var populatedHttpSnap = EmptySnapshot(configs: new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["http.json"] = afterHttpWithCidrs,
        });
        var emptyHttpSnap = EmptySnapshot(configs: new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["http.json"] = afterHttp,
        });
        var proxyPopulatedReport = SptDiffEngine.Diff(emptyHttpSnap, populatedHttpSnap);
        var proxyFileDiff = Assert.Single(proxyPopulatedReport.Configs!.ModifiedFiles);
        Assert.Equal(2, proxyFileDiff.Changes.Count);
        Assert.Contains(proxyFileDiff.Changes, c => c.Path == "trustedProxies[0]" && c.Kind == JsonChangeKind.Added && c.AfterValue?.GetString() == "172.18.0.0/16");
        Assert.Contains(proxyFileDiff.Changes, c => c.Path == "trustedProxies[1]" && c.Kind == JsonChangeKind.Added && c.AfterValue?.GetString() == "10.0.0.1");

        // Verify --parent slicing cleanly excludes sptLogger.json (no MongoIds) and unrelated boolean flags in core.json
        var parentFilter = TemplateSubtreeFilter.Create(
            TemplateHierarchy.FromSnapshots(beforeSnap, afterSnap),
            [shotgunId.Value]);
        var slicedConfigs = ConfigsDiffEngine.Diff(beforeSnap, afterSnap, parentFilter);
        Assert.False(slicedConfigs.HasChanges);
    }
}
