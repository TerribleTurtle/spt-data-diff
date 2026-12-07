using System.Text;
using System.Text.Json;
using SptDataDiff.Core;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Rendering;
using SptDataDiff.Core.Resolution;

namespace SptDataDiff.Tests;

public sealed class HideoutGlobalsBotsDiffTests
{
    private static MongoId FakeId(int index) =>
        MongoId.Parse($"10000000000000000000{index:x4}");

    private static JsonElement ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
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
            RarityPvE: "Common",
            MaxUses: null,
            CanSellOnRagfair: true,
            CanRequireOnRagfair: true,
            Grids: [],
            Props: ParseJson("{}"));

    private static SptSnapshot MakeSnapshot(
        IReadOnlyDictionary<string, string>? locales = null,
        IReadOnlyDictionary<MongoId, ItemTemplate>? items = null,
        HideoutSection? hideout = null,
        GlobalsSection? globals = null,
        BotsSection? bots = null) =>
        new(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            Locales: locales ?? new Dictionary<string, string>(StringComparer.Ordinal),
            Items: items ?? new Dictionary<MongoId, ItemTemplate>(),
            Economy: new EconomySection(
                new Dictionary<MongoId, HandbookCategory>(),
                new Dictionary<MongoId, HandbookItem>(),
                new Dictionary<MongoId, double>()),
            Configs: new Dictionary<string, JsonElement>(StringComparer.Ordinal),
            Locations: new Dictionary<string, LocationData>(StringComparer.Ordinal),
            Quests: new Dictionary<MongoId, QuestEntry>(),
            Traders: new Dictionary<MongoId, TraderEntry>(),
            Hideout: hideout ?? HideoutSection.Empty,
            Globals: globals ?? GlobalsSection.Empty,
            Bots: bots ?? BotsSection.Empty);

    [Fact]
    public void HideoutReader_And_DiffEngine_Strip_Ephemeral_Ids_Normalize_Bonus_Sets_Handle_Bare_QuestComplete_And_Slice_By_Parent()
    {
        var rootNode = FakeId(0x0001);
        var medsNode = FakeId(0x0002);
        var electronicsNode = FakeId(0x0003);
        var medkitTpl = FakeId(0x0101);
        var syringeTpl = FakeId(0x0102);
        var wireTpl = FakeId(0x0201);
        var posterItemTpl = FakeId(0x0103);
        var questId = FakeId(0x0301);

        var areaMedstationId = FakeId(0x0401);
        var areaGeneratorId = FakeId(0x0402);
        var recipeSalewaId = FakeId(0x0501);
        var recipeWireId = FakeId(0x0502);
        var scavRecipeId = FakeId(0x0601);
        var custGlobalId = FakeId(0x0701);
        var custSlotId = FakeId(0x0702);

        var items = new Dictionary<MongoId, ItemTemplate>
        {
            [rootNode] = MakeItem(rootNode, "Root", null, "Node"),
            [medsNode] = MakeItem(medsNode, "Meds", rootNode, "Node"),
            [electronicsNode] = MakeItem(electronicsNode, "Electronics", rootNode, "Node"),
            [medkitTpl] = MakeItem(medkitTpl, "medkit_salewa", medsNode),
            [syringeTpl] = MakeItem(syringeTpl, "med_syringe", medsNode),
            [posterItemTpl] = MakeItem(posterItemTpl, "med_poster", medsNode),
            [wireTpl] = MakeItem(wireTpl, "elec_wires", electronicsNode),
        };

        var locales = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["hideout_area_7_name"] = "Medstation",
            ["hideout_area_4_name"] = "Generator",
            [$"{medkitTpl} Name"] = "Salewa first aid kit",
            [$"{syringeTpl} Name"] = "Disposable syringe",
            [$"{posterItemTpl} Name"] = "Medstation Poster",
            [$"{wireTpl} Name"] = "Bundle of wires",
        };

        var tempDirA = Path.Combine(Path.GetTempPath(), $"spt_hideout_test_a_{Guid.NewGuid():N}");
        var tempDirB = Path.Combine(Path.GetTempPath(), $"spt_hideout_test_b_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(tempDirA, "hideout"));
        Directory.CreateDirectory(Path.Combine(tempDirB, "hideout"));

        try
        {
            // Dataset A vs Dataset B (identical semantics, shuffled order, different ephemeral bonus/improvement/condition IDs, int vs float)
            File.WriteAllText(
                Path.Combine(tempDirA, "hideout", "settings.json"),
                """{"generatorSpeedWithoutFuel": 0.05, "generatorFuelFlowRate": 0.001, "gpuBoostRate": 0.04, "airFilterUnitFlowRate": 0.005, "cultistAmuletBonusPercent": 15}""",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(tempDirB, "hideout", "settings.json"),
                """{"cultistAmuletBonusPercent": 15.0, "airFilterUnitFlowRate": 0.005, "gpuBoostRate": 0.040, "generatorFuelFlowRate": 0.001, "generatorSpeedWithoutFuel": 0.05}""",
                new UTF8Encoding(false));

            File.WriteAllText(
                Path.Combine(tempDirA, "hideout", "areas.json"),
                $$"""
                [
                  {
                    "_id": "{{areaMedstationId}}",
                    "type": 7,
                    "enabled": true,
                    "needsFuel": true,
                    "takeFromSlotLocked": false,
                    "craftGivesExp": true,
                    "displayLevel": true,
                    "enableAreaRequirements": false,
                    "parentArea": null,
                    "requirements": [],
                    "stages": {
                      "1": {
                        "constructionTime": 3600,
                        "slots": 1,
                        "autoUpgrade": false,
                        "displayInterface": true,
                        "requirements": [
                          { "type": "Item", "templateId": "{{syringeTpl}}", "count": 2, "isFunctional": false },
                          { "type": "Area", "areaType": 4, "requiredLevel": 1 }
                        ],
                        "bonuses": [
                          {
                            "id": "10000000000000000000aaaa",
                            "type": "HealthRegeneration",
                            "value": 10,
                            "passive": true,
                            "production": false,
                            "visible": true,
                            "filter": ["{{syringeTpl}}", "{{medkitTpl}}"]
                          }
                        ],
                        "improvements": [
                          {
                            "id": "10000000000000000000bbbb",
                            "improvementTime": 120,
                            "requirements": [{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }],
                            "bonuses": [
                              {
                                "id": "10000000000000000000cccc",
                                "type": "ExperienceRate",
                                "value": 2,
                                "passive": true,
                                "production": false,
                                "visible": true
                              }
                            ]
                          }
                        ]
                      }
                    }
                  },
                  {
                    "_id": "{{areaGeneratorId}}",
                    "type": 4,
                    "enabled": true,
                    "needsFuel": true,
                    "takeFromSlotLocked": false,
                    "craftGivesExp": false,
                    "displayLevel": true,
                    "enableAreaRequirements": false,
                    "parentArea": null,
                    "requirements": [],
                    "stages": {
                      "1": {
                        "constructionTime": 1800,
                        "slots": 2,
                        "autoUpgrade": false,
                        "displayInterface": true,
                        "requirements": [{ "type": "Item", "templateId": "{{wireTpl}}", "count": 4 }],
                        "bonuses": [],
                        "improvements": []
                      }
                    }
                  }
                ]
                """,
                new UTF8Encoding(false));

            // B: reverse areas, reverse requirements, reverse bonus.filter, flip 10 -> 10.0 and 2 -> 2.0, replace all ephemeral bonus/improvement IDs!
            File.WriteAllText(
                Path.Combine(tempDirB, "hideout", "areas.json"),
                $$"""
                [
                  {
                    "_id": "{{areaGeneratorId}}",
                    "type": 4,
                    "enabled": true,
                    "needsFuel": true,
                    "takeFromSlotLocked": false,
                    "craftGivesExp": false,
                    "displayLevel": true,
                    "enableAreaRequirements": false,
                    "parentArea": null,
                    "requirements": [],
                    "stages": {
                      "1": {
                        "constructionTime": 1800.0,
                        "slots": 2,
                        "autoUpgrade": false,
                        "displayInterface": true,
                        "requirements": [{ "type": "Item", "templateId": "{{wireTpl}}", "count": 4 }],
                        "bonuses": [],
                        "improvements": []
                      }
                    }
                  },
                  {
                    "_id": "{{areaMedstationId}}",
                    "type": 7,
                    "enabled": true,
                    "needsFuel": true,
                    "takeFromSlotLocked": false,
                    "craftGivesExp": true,
                    "displayLevel": true,
                    "enableAreaRequirements": false,
                    "parentArea": null,
                    "requirements": [],
                    "stages": {
                      "1": {
                        "constructionTime": 3600.0,
                        "slots": 1,
                        "autoUpgrade": false,
                        "displayInterface": true,
                        "requirements": [
                          { "type": "Area", "areaType": 4, "requiredLevel": 1 },
                          { "type": "Item", "templateId": "{{syringeTpl}}", "count": 2, "isFunctional": false }
                        ],
                        "bonuses": [
                          {
                            "id": "10000000000000000000dddd",
                            "type": "HealthRegeneration",
                            "value": 10.0,
                            "passive": true,
                            "production": false,
                            "visible": true,
                            "filter": ["{{medkitTpl}}", "{{syringeTpl}}", "{{medkitTpl}}"]
                          }
                        ],
                        "improvements": [
                          {
                            "id": "10000000000000000000eeee",
                            "improvementTime": 120.0,
                            "requirements": [{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }],
                            "bonuses": [
                              {
                                "id": "10000000000000000000ffff",
                                "type": "ExperienceRate",
                                "value": 2.0,
                                "passive": true,
                                "production": false,
                                "visible": true
                              }
                            ]
                          }
                        ]
                      }
                    }
                  }
                ]
                """,
                new UTF8Encoding(false));

            // production.json: includes BOTH bare {"type": "QuestComplete"} AND {"type": "QuestComplete", "questId": "..."} + scavRecipes
            var prodJsonA = $$"""
            {
              "recipes": [
                {
                  "_id": "{{recipeSalewaId}}",
                  "areaType": 7,
                  "endProduct": "{{medkitTpl}}",
                  "count": 1,
                  "productionTime": 1500,
                  "productionLimitCount": 0,
                  "continuous": false,
                  "locked": true,
                  "needFuelForAllProductionTime": false,
                  "isEncoded": false,
                  "isCodeProduction": false,
                  "requirements": [
                    { "type": "QuestComplete" },
                    { "type": "QuestComplete", "questId": "{{questId}}" },
                    { "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }
                  ]
                },
                {
                  "_id": "{{recipeWireId}}",
                  "areaType": 4,
                  "endProduct": "{{wireTpl}}",
                  "count": 2,
                  "productionTime": 900,
                  "productionLimitCount": 0,
                  "continuous": false,
                  "locked": false,
                  "needFuelForAllProductionTime": false,
                  "isEncoded": false,
                  "isCodeProduction": false,
                  "requirements": [
                    { "type": "Area", "areaType": 4, "requiredLevel": 1 }
                  ]
                }
              ],
              "scavRecipes": [
                {
                  "_id": "{{scavRecipeId}}",
                  "productionTime": 2500,
                  "requirements": [{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }],
                  "endProducts": {
                    "Common": { "min": 1, "max": 2 },
                    "Rare": { "min": 0, "max": 1 },
                    "Superrare": { "min": 0, "max": 0 }
                  }
                }
              ]
            }
            """;
            File.WriteAllText(Path.Combine(tempDirA, "hideout", "production.json"), prodJsonA, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(tempDirB, "hideout", "production.json"), prodJsonA, new UTF8Encoding(false));

            // customisation.json: different ephemeral condition IDs between A and B -> must produce 0 diffs!
            File.WriteAllText(
                Path.Combine(tempDirA, "hideout", "customisation.json"),
                $$"""
                {
                  "globals": [
                    {
                      "id": "{{custGlobalId}}",
                      "type": "poster",
                      "systemName": "Poster_Meds",
                      "index": 0,
                      "isEnabled": true,
                      "itemId": "{{posterItemTpl}}",
                      "conditions": [
                        { "id": "100000000000000000009001", "conditionType": "Block", "index": 0 }
                      ]
                    }
                  ],
                  "slots": [
                    {
                      "id": "{{custSlotId}}",
                      "type": "posterSlot",
                      "systemName": "Poster_MedStation_1",
                      "slotId": "Poster_MedStation_1",
                      "areaTypeId": 7,
                      "index": 0,
                      "isEnabled": true,
                      "conditions": [
                        { "id": "100000000000000000009002", "conditionType": "HideoutArea", "areaType": 7, "value": 1, "compareMethod": ">=" }
                      ]
                    }
                  ]
                }
                """,
                new UTF8Encoding(false));

            File.WriteAllText(
                Path.Combine(tempDirB, "hideout", "customisation.json"),
                $$"""
                {
                  "globals": [
                    {
                      "id": "{{custGlobalId}}",
                      "type": "poster",
                      "systemName": "Poster_Meds",
                      "index": 0,
                      "isEnabled": true,
                      "itemId": "{{posterItemTpl}}",
                      "conditions": [
                        { "id": "100000000000000000009991", "conditionType": "Block", "index": 0 }
                      ]
                    }
                  ],
                  "slots": [
                    {
                      "id": "{{custSlotId}}",
                      "type": "posterSlot",
                      "systemName": "Poster_MedStation_1",
                      "slotId": "Poster_MedStation_1",
                      "areaTypeId": 7,
                      "index": 0,
                      "isEnabled": true,
                      "conditions": [
                        { "id": "100000000000000000009992", "conditionType": "HideoutArea", "areaType": 7, "value": 1.0, "compareMethod": ">=" }
                      ]
                    }
                  ]
                }
                """,
                new UTF8Encoding(false));

            var hideoutA = HideoutReader.ReadHideout(tempDirA);
            var hideoutB = HideoutReader.ReadHideout(tempDirB);

            var snapA = MakeSnapshot(locales: locales, items: items, hideout: hideoutA);
            var snapB = MakeSnapshot(locales: locales, items: items, hideout: hideoutB);
            var names = new DiffNameResolver(snapA, snapB);
            Assert.Equal("Medstation", names.GetHideoutAreaName(7));
            Assert.Equal("Area 99", names.GetHideoutAreaName(99));

            // 1. Ephemeral IDs, shuffled order, and int/float differences yield ZERO diffs
            var zeroDiff = HideoutDiffEngine.Diff(snapA, snapB, TemplateSubtreeFilter.Unfiltered, names);
            Assert.False(zeroDiff.HasChanges);

            // 2. Now mutate B: settings gpuBoostRate, Medstation stage 1 constructionTime, Wire recipe count, Salewa recipe time, ScavRecipe Rare.max, and Poster isEnabled
            File.WriteAllText(
                Path.Combine(tempDirB, "hideout", "settings.json"),
                """{"cultistAmuletBonusPercent": 15.0, "airFilterUnitFlowRate": 0.005, "gpuBoostRate": 0.055, "generatorFuelFlowRate": 0.001, "generatorSpeedWithoutFuel": 0.05}""",
                new UTF8Encoding(false));

            var mutatedProdJson = prodJsonA
                .Replace("\"productionTime\": 1500", "\"productionTime\": 1200", StringComparison.Ordinal)
                .Replace("\"count\": 2", "\"count\": 5", StringComparison.Ordinal)
                .Replace("\"Rare\": { \"min\": 0, \"max\": 1 }", "\"Rare\": { \"min\": 0, \"max\": 3 }", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(tempDirB, "hideout", "production.json"), mutatedProdJson, new UTF8Encoding(false));

            var mutatedHideoutB = HideoutReader.ReadHideout(tempDirB);
            var mutatedSnapB = MakeSnapshot(locales: locales, items: items, hideout: mutatedHideoutB);
            var mutNames = new DiffNameResolver(snapA, mutatedSnapB);

            var fullDiff = HideoutDiffEngine.Diff(snapA, mutatedSnapB, TemplateSubtreeFilter.Unfiltered, mutNames);
            Assert.True(fullDiff.HasChanges);
            Assert.Single(fullDiff.SettingsChanges);
            Assert.Equal(2, fullDiff.ModifiedRecipes.Count);
            Assert.Single(fullDiff.ModifiedScavRecipes);

            // 3. --parent Meds slices out non-item settings and Electronics-only Wire recipe while retaining Meds Salewa recipe and syringe-requiring ScavRecipe!
            var hierarchy = TemplateHierarchy.FromSnapshots(snapA, mutatedSnapB);
            var medsFilter = TemplateSubtreeFilter.Create(hierarchy, ["Meds"]);
            var slicedDiff = HideoutDiffEngine.Diff(snapA, mutatedSnapB, medsFilter, mutNames);
            Assert.True(slicedDiff.HasChanges);
            Assert.Empty(slicedDiff.SettingsChanges);
            var onlyRecipe = Assert.Single(slicedDiff.ModifiedRecipes);
            Assert.Equal(recipeSalewaId, onlyRecipe.Id);
            Assert.Equal("Salewa first aid kit", onlyRecipe.EndProductDisplayName);
            Assert.Equal("Medstation", onlyRecipe.AreaDisplayName);
            Assert.Single(slicedDiff.ModifiedScavRecipes);

            // 4. Area requirement swapping out of --parent (Meds -> Electronics) reports ModifiedAreas (RemovedRequirementsCount=1), NOT RemovedAreas!
            var swappedAreasJson = File.ReadAllText(Path.Combine(tempDirB, "hideout", "areas.json"), Encoding.UTF8)
                .Replace(syringeTpl.Value, wireTpl.Value, StringComparison.Ordinal)
                .Replace(medkitTpl.Value, wireTpl.Value, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(tempDirB, "hideout", "areas.json"), swappedAreasJson, new UTF8Encoding(false));

            var swappedCustJson = File.ReadAllText(Path.Combine(tempDirB, "hideout", "customisation.json"), Encoding.UTF8)
                .Replace("\"isEnabled\": true", "\"isEnabled\": false", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(tempDirB, "hideout", "customisation.json"), swappedCustJson, new UTF8Encoding(false));

            var swappedSnapB = MakeSnapshot(locales: locales, items: items, hideout: HideoutReader.ReadHideout(tempDirB));
            var swappedSliced = HideoutDiffEngine.Diff(snapA, swappedSnapB, medsFilter, new DiffNameResolver(snapA, swappedSnapB));
            Assert.Empty(swappedSliced.RemovedAreas);
            var modArea = Assert.Single(swappedSliced.ModifiedAreas);
            Assert.Equal(areaMedstationId, modArea.Id);
            var modStage = Assert.Single(modArea.ModifiedStages);
            Assert.Equal(1, modStage.RemovedRequirementsCount);
            Assert.Equal(1, modStage.RemovedBonusesCount);
            Assert.Equal(1, modStage.RemovedImprovementsCount);
            var modCust = Assert.Single(swappedSliced.ModifiedCustomisations);
            Assert.Equal(custGlobalId, modCust.Id);
            Assert.Equal("Global", modCust.Kind);
        }
        finally
        {
            if (Directory.Exists(tempDirA))
            {
                Directory.Delete(tempDirA, recursive: true);
            }

            if (Directory.Exists(tempDirB))
            {
                Directory.Delete(tempDirB, recursive: true);
            }
        }
    }

    [Fact]
    public void HideoutDiffEngine_StageKeyComparer_Maintains_Total_Order_Without_Duplicates_For_Mixed_Stage_Keys()
    {
        static HideoutStage MakeStage(double constructionTime) =>
            new(
                ConstructionTime: constructionTime,
                Slots: 0,
                AutoUpgrade: false,
                DisplayInterface: true,
                Container: null,
                GlobalCounterId: null,
                Requirements: [],
                Bonuses: [],
                Improvements: []);

        var areaExactReproId = FakeId(0x0498);
        string[] exactCycleKeys = ["0", "1", "10", "1a", "2", "3", "4", "5", "6", "7"];
        var exactBeforeStages = new SortedDictionary<string, HideoutStage>(StringComparer.Ordinal);
        var exactAfterStages = new SortedDictionary<string, HideoutStage>(StringComparer.Ordinal);
        foreach (var key in exactCycleKeys)
        {
            exactBeforeStages[key] = MakeStage(100);
            exactAfterStages[key] = MakeStage(key == "1a" ? 250 : 100);
        }

        var exactBeforeArea = new HideoutAreaEntry(
            Id: areaExactReproId,
            Type: 6,
            Enabled: true,
            NeedsFuel: false,
            TakeFromSlotLocked: false,
            CraftGivesExp: false,
            DisplayLevel: true,
            EnableAreaRequirements: false,
            ParentArea: null,
            Requirements: [],
            Stages: exactBeforeStages);
        var exactAfterArea = exactBeforeArea with { Stages = exactAfterStages };

        var areaId = FakeId(0x0499);
        string[] keys = ["0", "01", "1", "10", "1a", "2", "3", "4", "5", "6", "7"];

        var beforeStages = new SortedDictionary<string, HideoutStage>(StringComparer.Ordinal);
        var afterStages = new SortedDictionary<string, HideoutStage>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            beforeStages[key] = MakeStage(100);
            afterStages[key] = MakeStage(key is "1a" or "10" or "2" or "01" or "1" ? 200 : 100);
        }

        afterStages["2b"] = MakeStage(300);
        afterStages["11"] = MakeStage(300);

        var beforeArea = new HideoutAreaEntry(
            Id: areaId,
            Type: 7,
            Enabled: true,
            NeedsFuel: false,
            TakeFromSlotLocked: false,
            CraftGivesExp: false,
            DisplayLevel: true,
            EnableAreaRequirements: false,
            ParentArea: null,
            Requirements: [],
            Stages: beforeStages);

        var afterArea = beforeArea with { Stages = afterStages };

        var snapBefore = MakeSnapshot(
            hideout: HideoutSection.Empty with
            {
                Areas = new SortedDictionary<MongoId, HideoutAreaEntry>
                {
                    [areaExactReproId] = exactBeforeArea,
                    [areaId] = beforeArea,
                },
            });
        var snapAfter = MakeSnapshot(
            hideout: HideoutSection.Empty with
            {
                Areas = new SortedDictionary<MongoId, HideoutAreaEntry>
                {
                    [areaExactReproId] = exactAfterArea,
                    [areaId] = afterArea,
                },
            });

        var diff = HideoutDiffEngine.Diff(
            snapBefore,
            snapAfter,
            TemplateSubtreeFilter.Unfiltered,
            new DiffNameResolver(snapBefore, snapAfter));

        Assert.Equal(2, diff.ModifiedAreas.Count);
        Assert.Equal(["1a"], diff.ModifiedAreas[0].ModifiedStages.Select(static s => s.StageKey));
        Assert.Equal(["01", "1", "2", "10", "1a"], diff.ModifiedAreas[1].ModifiedStages.Select(static s => s.StageKey));
        Assert.Equal(["11", "2b"], diff.ModifiedAreas[1].AddedStages);
    }

    [Fact]
    public void GlobalsReader_And_DiffEngine_Strip_Preset_Ephemeral_Ids_Diff_Config_Sets_Mastering_BotPresets_Scatterings_Infection_And_Slice_By_Parent()
    {
        var rootNode = FakeId(0x0001);
        var rifleNode = FakeId(0x0010);
        var currencyNode = FakeId(0x0020);
        var m4Tpl = FakeId(0x0110);
        var hk416Tpl = FakeId(0x0111);
        var suppressorTpl = FakeId(0x0112);
        var stockTpl = FakeId(0x0113);
        var roubleTpl = FakeId(0x0210);
        var euroTpl = FakeId(0x0211);
        var presetM4Id = FakeId(0x0801);
        var presetRoubleCaseId = FakeId(0x0802);

        var items = new Dictionary<MongoId, ItemTemplate>
        {
            [rootNode] = MakeItem(rootNode, "Root", null, "Node"),
            [rifleNode] = MakeItem(rifleNode, "AssaultRifle", rootNode, "Node"),
            [currencyNode] = MakeItem(currencyNode, "Money", rootNode, "Node"),
            [m4Tpl] = MakeItem(m4Tpl, "weapon_m4a1", rifleNode),
            [hk416Tpl] = MakeItem(hk416Tpl, "weapon_hk416", rifleNode),
            [suppressorTpl] = MakeItem(suppressorTpl, "silencer_nt4", rifleNode),
            [stockTpl] = MakeItem(stockTpl, "stock_moe", rifleNode),
            [roubleTpl] = MakeItem(roubleTpl, "roubles", currencyNode),
            [euroTpl] = MakeItem(euroTpl, "euros", currencyNode),
        };

        var locales = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"{m4Tpl} Name"] = "Colt M4A1 5.56x45 assault rifle",
            [$"{hk416Tpl} Name"] = "HK 416A5 5.56x45 assault rifle",
            [$"{roubleTpl} Name"] = "Roubles",
        };

        var tempDirA = Path.Combine(Path.GetTempPath(), $"spt_globals_test_a_{Guid.NewGuid():N}");
        var tempDirB = Path.Combine(Path.GetTempPath(), $"spt_globals_test_b_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirA);
        Directory.CreateDirectory(tempDirB);

        try
        {
            // globals.json A vs B: identical semantics, completely different ephemeral _parent/_id/parentId on ItemPresets,
            // shuffled attachment order, shuffled unordered 24-hex sets & Mastering.Templates, int vs float, shuffled RestrictionsInRaid
            File.WriteAllText(
                Path.Combine(tempDirA, "globals.json"),
                $$"""
                {
                  "config": {
                    "RagFair": { "minUserLevel": 15 },
                    "SavagePlayCooldown": 1200,
                    "BlacklistTemplates": ["{{euroTpl}}", "{{roubleTpl}}"],
                    "RestrictionsInRaid": [
                      { "TemplateId": "{{roubleTpl}}", "MaxInLobby": 500000, "MaxInRaid": 1000000 },
                      { "TemplateId": "{{euroTpl}}", "MaxInLobby": 25000, "MaxInRaid": 50000 }
                    ],
                    "Mastering": [
                      {
                        "Name": "M4",
                        "Level2": 1500,
                        "Level3": 2500,
                        "Templates": ["{{hk416Tpl}}", "{{m4Tpl}}"]
                      }
                    ]
                  },
                  "ItemPresets": {
                    "{{presetM4Id}}": {
                      "_id": "{{presetM4Id}}",
                      "_type": "Preset",
                      "_changeWeaponName": false,
                      "_name": "M4A1 SOPMOD",
                      "_encyclopedia": "{{m4Tpl}}",
                      "_parent": "10000000000000000000a001",
                      "_items": [
                        { "_id": "10000000000000000000a001", "_tpl": "{{m4Tpl}}" },
                        { "_id": "10000000000000000000a002", "_tpl": "{{suppressorTpl}}", "parentId": "10000000000000000000a001", "slotId": "mod_muzzle", "upd": { "StackObjectsCount": 1 } },
                        { "_id": "10000000000000000000a003", "_tpl": "{{stockTpl}}", "parentId": "10000000000000000000a001", "slotId": "mod_stock" }
                      ]
                    }
                  },
                  "bot_presets": [
                    { "UseThis": true, "Role": "assault", "BotDifficulty": "normal", "VisibleAngle": 160, "VisibleDistance": 125.0 }
                  ],
                  "BotWeaponScatterings": [
                    { "Name": "Rifle", "PriorityScatter1meter": 0.1, "PriorityScatter10meter": 0.05, "PriorityScatter100meter": 0.01 }
                  ],
                  "LocationInfection": {
                    "Interchange": 0,
                    "laboratory": 0.5
                  }
                }
                """,
                new UTF8Encoding(false));

            File.WriteAllText(
                Path.Combine(tempDirB, "globals.json"),
                $$"""
                {
                  "LocationInfection": {
                    "laboratory": 0.50,
                    "Interchange": 0.0
                  },
                  "BotWeaponScatterings": [
                    { "Name": "Rifle", "PriorityScatter100meter": 0.01, "PriorityScatter10meter": 0.05, "PriorityScatter1meter": 0.10 }
                  ],
                  "bot_presets": [
                    { "BotDifficulty": "normal", "Role": "assault", "VisibleDistance": 125, "VisibleAngle": 160.0, "UseThis": true }
                  ],
                  "ItemPresets": {
                    "{{presetM4Id}}": {
                      "_id": "{{presetM4Id}}",
                      "_type": "Preset",
                      "_changeWeaponName": false,
                      "_name": "M4A1 SOPMOD",
                      "_encyclopedia": "{{m4Tpl}}",
                      "_parent": "10000000000000000000b901",
                      "_items": [
                        { "_id": "10000000000000000000b903", "_tpl": "{{stockTpl}}", "parentId": "10000000000000000000b901", "slotId": "mod_stock" },
                        { "_id": "10000000000000000000b901", "_tpl": "{{m4Tpl}}" },
                        { "_id": "10000000000000000000b902", "_tpl": "{{suppressorTpl}}", "parentId": "10000000000000000000b901", "slotId": "mod_muzzle", "upd": { "StackObjectsCount": 1.0 } }
                      ]
                    }
                  },
                  "config": {
                    "SavagePlayCooldown": 1200.0,
                    "RagFair": { "minUserLevel": 15 },
                    "BlacklistTemplates": ["{{roubleTpl}}", "{{euroTpl}}", "{{roubleTpl}}"],
                    "RestrictionsInRaid": [
                      { "TemplateId": "{{euroTpl}}", "MaxInLobby": 25000, "MaxInRaid": 50000 },
                      { "TemplateId": "{{roubleTpl}}", "MaxInLobby": 500000, "MaxInRaid": 1000000 }
                    ],
                    "Mastering": [
                      {
                        "Name": "M4",
                        "Templates": ["{{m4Tpl}}", "{{hk416Tpl}}"],
                        "Level3": 2500,
                        "Level2": 1500
                      }
                    ]
                  }
                }
                """,
                new UTF8Encoding(false));

            var snapA = MakeSnapshot(locales: locales, items: items, globals: GlobalsReader.ReadGlobals(tempDirA));
            var snapB = MakeSnapshot(locales: locales, items: items, globals: GlobalsReader.ReadGlobals(tempDirB));
            var names = new DiffNameResolver(snapA, snapB);

            // 1. Ephemeral _parent/_id/parentId differences, shuffled attachments, unordered 24-hex sets, and int/float parity produce ZERO diffs!
            var zeroDiff = GlobalsDiffEngine.Diff(snapA, snapB, TemplateSubtreeFilter.Unfiltered, names);
            Assert.False(zeroDiff.HasChanges);

            // 2. Mutate B across all 6 Globals sub-domains:
            // - config.RestrictionsInRaid[roubleTpl].MaxInLobby 500000 -> 1000000 + RagFair.minUserLevel 15 -> 20
            // - Mastering["M4"] Level2 1500 -> 1600
            // - ItemPresets[presetM4Id] removes suppressorTpl + adds presetRoubleCaseId
            // - bot_presets["assault:normal"] VisibleDistance 125 -> 150
            // - BotWeaponScatterings["Rifle"] PriorityScatter10meter 0.05 -> 0.08
            // - LocationInfection["Interchange"] 0 -> 0.35
            File.WriteAllText(
                Path.Combine(tempDirB, "globals.json"),
                $$"""
                {
                  "config": {
                    "RagFair": { "minUserLevel": 20 },
                    "SavagePlayCooldown": 1200,
                    "BlacklistTemplates": ["{{roubleTpl}}", "{{euroTpl}}"],
                    "RestrictionsInRaid": [
                      { "TemplateId": "{{euroTpl}}", "MaxInLobby": 25000, "MaxInRaid": 50000 },
                      { "TemplateId": "{{roubleTpl}}", "MaxInLobby": 1000000, "MaxInRaid": 1000000 }
                    ],
                    "Mastering": [
                      {
                        "Name": "M4",
                        "Level2": 1600,
                        "Level3": 2500,
                        "Templates": ["{{m4Tpl}}", "{{hk416Tpl}}"]
                      }
                    ]
                  },
                  "ItemPresets": {
                    "{{presetM4Id}}": {
                      "_id": "{{presetM4Id}}",
                      "_type": "Preset",
                      "_changeWeaponName": false,
                      "_name": "M4A1 SOPMOD",
                      "_encyclopedia": "{{m4Tpl}}",
                      "_parent": "10000000000000000000c001",
                      "_items": [
                        { "_id": "10000000000000000000c001", "_tpl": "{{m4Tpl}}" },
                        { "_id": "10000000000000000000c003", "_tpl": "{{stockTpl}}", "parentId": "10000000000000000000c001", "slotId": "mod_stock" }
                      ]
                    },
                    "{{presetRoubleCaseId}}": {
                      "_id": "{{presetRoubleCaseId}}",
                      "_type": "Preset",
                      "_changeWeaponName": false,
                      "_name": "Rouble Stack",
                      "_parent": "10000000000000000000d001",
                      "_items": [
                        { "_id": "10000000000000000000d001", "_tpl": "{{roubleTpl}}" }
                      ]
                    }
                  },
                  "bot_presets": [
                    { "UseThis": true, "Role": "assault", "BotDifficulty": "normal", "VisibleAngle": 160, "VisibleDistance": 150.0 }
                  ],
                  "BotWeaponScatterings": [
                    { "Name": "Rifle", "PriorityScatter1meter": 0.1, "PriorityScatter10meter": 0.08, "PriorityScatter100meter": 0.01 }
                  ],
                  "LocationInfection": {
                    "Interchange": 0.35,
                    "laboratory": 0.5
                  }
                }
                """,
                new UTF8Encoding(false));

            var mutSnapB = MakeSnapshot(locales: locales, items: items, globals: GlobalsReader.ReadGlobals(tempDirB));
            var mutNames = new DiffNameResolver(snapA, mutSnapB);

            var fullDiff = GlobalsDiffEngine.Diff(snapA, mutSnapB, TemplateSubtreeFilter.Unfiltered, mutNames);
            Assert.True(fullDiff.HasChanges);
            Assert.Equal(2, fullDiff.ConfigChanges.Count);
            Assert.Contains(fullDiff.ConfigChanges, c => c.Path == $"RestrictionsInRaid[{roubleTpl}].MaxInLobby");
            Assert.Single(fullDiff.ModifiedMastering);
            Assert.Single(fullDiff.AddedItemPresets);
            var fullModPreset = Assert.Single(fullDiff.ModifiedItemPresets);
            Assert.Empty(fullModPreset.ScalarChanges);
            var fullRemovedMuzzle = Assert.Single(fullModPreset.ItemTreeChanges);
            Assert.Equal($"[{m4Tpl}].children[-]", fullRemovedMuzzle.Path);
            Assert.Equal(JsonChangeKind.Removed, fullRemovedMuzzle.Kind);
            Assert.NotNull(fullRemovedMuzzle.BeforeValue);
            Assert.Equal(suppressorTpl.Value, fullRemovedMuzzle.BeforeValue.Value.GetProperty("_tpl").GetString());
            Assert.Equal("mod_muzzle", fullRemovedMuzzle.BeforeValue.Value.GetProperty("slotId").GetString());
            Assert.Single(fullDiff.ModifiedBotPresets);
            Assert.Single(fullDiff.ModifiedWeaponScatterings);
            Assert.Single(fullDiff.LocationInfectionChanges);

            // 3. --parent AssaultRifle slices strictly to AssaultRifle Mastering and M4 ItemPreset, excluding Money RestrictionsInRaid, Money Preset, and non-item BotPresets/Scatterings/LocationInfection!
            var hierarchy = TemplateHierarchy.FromSnapshots(snapA, mutSnapB);
            var rifleFilter = TemplateSubtreeFilter.Create(hierarchy, ["AssaultRifle"]);
            var rifleDiff = GlobalsDiffEngine.Diff(snapA, mutSnapB, rifleFilter, mutNames);
            Assert.True(rifleDiff.HasChanges);
            Assert.Empty(rifleDiff.ConfigChanges);
            Assert.Single(rifleDiff.ModifiedMastering);
            Assert.Empty(rifleDiff.AddedItemPresets);
            var modPreset = Assert.Single(rifleDiff.ModifiedItemPresets);
            Assert.Equal(presetM4Id, modPreset.Id);
            Assert.Empty(modPreset.ScalarChanges);
            var removedMuzzle = Assert.Single(modPreset.ItemTreeChanges);
            Assert.Equal($"[{m4Tpl}].children[-]", removedMuzzle.Path);
            Assert.Equal(JsonChangeKind.Removed, removedMuzzle.Kind);
            Assert.NotNull(removedMuzzle.BeforeValue);
            Assert.Equal(suppressorTpl.Value, removedMuzzle.BeforeValue.Value.GetProperty("_tpl").GetString());
            Assert.Equal("mod_muzzle", removedMuzzle.BeforeValue.Value.GetProperty("slotId").GetString());
            Assert.Empty(rifleDiff.ModifiedBotPresets);
            Assert.Empty(rifleDiff.ModifiedWeaponScatterings);
            Assert.Empty(rifleDiff.LocationInfectionChanges);

            // 4. --parent Money slices strictly to RestrictionsInRaid[roubleTpl].MaxInLobby and AddedItemPresets[presetRoubleCaseId]!
            var moneyFilter = TemplateSubtreeFilter.Create(hierarchy, ["Money"]);
            var moneyDiff = GlobalsDiffEngine.Diff(snapA, mutSnapB, moneyFilter, mutNames);
            Assert.True(moneyDiff.HasChanges);
            var cfgChange = Assert.Single(moneyDiff.ConfigChanges);
            Assert.Equal($"RestrictionsInRaid[{roubleTpl}].MaxInLobby", cfgChange.Path);
            Assert.Empty(moneyDiff.ModifiedMastering);
            var addedPreset = Assert.Single(moneyDiff.AddedItemPresets);
            Assert.Equal(presetRoubleCaseId, addedPreset.Id);
            Assert.Empty(moneyDiff.ModifiedItemPresets);
        }
        finally
        {
            if (Directory.Exists(tempDirA))
            {
                Directory.Delete(tempDirA, recursive: true);
            }

            if (Directory.Exists(tempDirB))
            {
                Directory.Delete(tempDirB, recursive: true);
            }
        }
    }

    [Fact]
    public void GlobalsDiffEngine_Pairs_ItemPreset_Attachments_By_SlotId_Then_Tpl_Without_Positional_Shift_And_Preserves_Symmetry()
    {
        var rifleTpl = FakeId(0x0110);
        var suppressorTpl = FakeId(0x0112);
        var stockTpl = FakeId(0x0113);
        var scopeATpl = FakeId(0x0114);
        var scopeBTpl = FakeId(0x0115);
        var laserATpl = FakeId(0x0116);
        var laserBTpl = FakeId(0x0117);
        var coverTpl = FakeId(0x0118);
        var presetId = FakeId(0x0810);

        var tempDirA = Path.Combine(Path.GetTempPath(), $"spt_preset_tree_a_{Guid.NewGuid():N}");
        var tempDirB = Path.Combine(Path.GetTempPath(), $"spt_preset_tree_b_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirA);
        Directory.CreateDirectory(tempDirB);

        try
        {
            File.WriteAllText(
                Path.Combine(tempDirA, "globals.json"),
                $$"""
                {
                  "ItemPresets": {
                    "{{presetId}}": {
                      "_id": "{{presetId}}",
                      "_type": "Preset",
                      "_changeWeaponName": false,
                      "_name": "Tactical M4",
                      "_parent": "10000000000000000000a100",
                      "_items": [
                        { "_id": "10000000000000000000a100", "_tpl": "{{rifleTpl}}" },
                        { "_id": "10000000000000000000a101", "_tpl": "{{suppressorTpl}}", "parentId": "10000000000000000000a100", "slotId": "mod_muzzle" },
                        { "_id": "10000000000000000000a102", "_tpl": "{{scopeATpl}}", "parentId": "10000000000000000000a100", "slotId": "mod_scope" },
                        { "_id": "10000000000000000000a103", "_tpl": "{{laserATpl}}", "parentId": "10000000000000000000a102", "slotId": "mod_tactical" },
                        { "_id": "10000000000000000000a104", "_tpl": "{{coverTpl}}", "parentId": "10000000000000000000a102", "slotId": "mod_mount" },
                        { "_id": "10000000000000000000a105", "_tpl": "{{stockTpl}}", "parentId": "10000000000000000000a100", "slotId": "mod_stock" }
                      ]
                    }
                  }
                }
                """,
                new UTF8Encoding(false));

            // Remove mod_muzzle (earlier than mod_scope and mod_stock), swap mod_scope (scopeATpl -> scopeBTpl),
            // swap nested mod_tactical (laserATpl -> laserBTpl), keep nested mod_mount and sibling mod_stock untouched!
            File.WriteAllText(
                Path.Combine(tempDirB, "globals.json"),
                $$"""
                {
                  "ItemPresets": {
                    "{{presetId}}": {
                      "_id": "{{presetId}}",
                      "_type": "Preset",
                      "_changeWeaponName": false,
                      "_name": "Tactical M4",
                      "_parent": "10000000000000000000b100",
                      "_items": [
                        { "_id": "10000000000000000000b105", "_tpl": "{{stockTpl}}", "parentId": "10000000000000000000b100", "slotId": "mod_stock" },
                        { "_id": "10000000000000000000b102", "_tpl": "{{scopeBTpl}}", "parentId": "10000000000000000000b100", "slotId": "mod_scope" },
                        { "_id": "10000000000000000000b104", "_tpl": "{{coverTpl}}", "parentId": "10000000000000000000b102", "slotId": "mod_mount" },
                        { "_id": "10000000000000000000b103", "_tpl": "{{laserBTpl}}", "parentId": "10000000000000000000b102", "slotId": "mod_tactical" },
                        { "_id": "10000000000000000000b100", "_tpl": "{{rifleTpl}}" }
                      ]
                    }
                  }
                }
                """,
                new UTF8Encoding(false));

            var snapA = MakeSnapshot(globals: GlobalsReader.ReadGlobals(tempDirA));
            var snapB = MakeSnapshot(globals: GlobalsReader.ReadGlobals(tempDirB));

            var diffAB = GlobalsDiffEngine.Diff(snapA, snapB, TemplateSubtreeFilter.Unfiltered, new DiffNameResolver(snapA, snapB));
            var modAB = Assert.Single(diffAB.ModifiedItemPresets);
            Assert.Empty(modAB.ScalarChanges);
            Assert.Equal(3, modAB.ItemTreeChanges.Count);

            var scopeChangeAB = Assert.Single(modAB.ItemTreeChanges, c => c.Path == $"[{rifleTpl}].children[mod_scope]._tpl");
            Assert.Equal(JsonChangeKind.Modified, scopeChangeAB.Kind);
            Assert.Equal(scopeATpl.Value, scopeChangeAB.BeforeValue!.Value.GetString());
            Assert.Equal(scopeBTpl.Value, scopeChangeAB.AfterValue!.Value.GetString());

            var laserChangeAB = Assert.Single(modAB.ItemTreeChanges, c => c.Path == $"[{rifleTpl}].children[mod_scope].children[mod_tactical]._tpl");
            Assert.Equal(JsonChangeKind.Modified, laserChangeAB.Kind);
            Assert.Equal(laserATpl.Value, laserChangeAB.BeforeValue!.Value.GetString());
            Assert.Equal(laserBTpl.Value, laserChangeAB.AfterValue!.Value.GetString());

            var removedMuzzleAB = Assert.Single(modAB.ItemTreeChanges, c => c.Kind == JsonChangeKind.Removed);
            Assert.Equal($"[{rifleTpl}].children[-]", removedMuzzleAB.Path);
            Assert.Equal(suppressorTpl.Value, removedMuzzleAB.BeforeValue!.Value.GetProperty("_tpl").GetString());

            // Reversal symmetry: B -> A
            var diffBA = GlobalsDiffEngine.Diff(snapB, snapA, TemplateSubtreeFilter.Unfiltered, new DiffNameResolver(snapB, snapA));
            var modBA = Assert.Single(diffBA.ModifiedItemPresets);
            Assert.Equal(3, modBA.ItemTreeChanges.Count);
            Assert.Contains(modBA.ItemTreeChanges, c => c.Path == $"[{rifleTpl}].children[mod_scope]._tpl" && c.Kind == JsonChangeKind.Modified);
            Assert.Contains(modBA.ItemTreeChanges, c => c.Path == $"[{rifleTpl}].children[mod_scope].children[mod_tactical]._tpl" && c.Kind == JsonChangeKind.Modified);
            var addedMuzzleBA = Assert.Single(modBA.ItemTreeChanges, c => c.Kind == JsonChangeKind.Added);
            Assert.Equal($"[{rifleTpl}].children[+]", addedMuzzleBA.Path);
            Assert.Equal(suppressorTpl.Value, addedMuzzleBA.AfterValue!.Value.GetProperty("_tpl").GetString());

            // Direct JsonElementDiffer.DiffCanonicalItemTrees root-level formatting ([key], [-], [+])
            var rootBefore = ParseJson($$"""
            [
              { "_tpl": "{{suppressorTpl}}", "slotId": "mod_muzzle" },
              { "_tpl": "{{rifleTpl}}", "upd": { "Folded": false } },
              { "_tpl": "{{stockTpl}}" }
            ]
            """);
            var rootAfter = ParseJson($$"""
            [
              { "_tpl": "{{scopeBTpl}}", "slotId": "mod_muzzle" },
              { "_tpl": "{{rifleTpl}}", "upd": { "Folded": true } },
              { "_tpl": "{{coverTpl}}" }
            ]
            """);
            var rootChanges = JsonElementDiffer.DiffCanonicalItemTrees(rootBefore, rootAfter);
            Assert.Equal(4, rootChanges.Count);
            Assert.Contains(rootChanges, c => c.Path == "[mod_muzzle]._tpl" && c.Kind == JsonChangeKind.Modified);
            Assert.Contains(rootChanges, c => c.Path == $"[{rifleTpl}].upd.Folded" && c.Kind == JsonChangeKind.Modified);
            Assert.Contains(rootChanges, c => c.Path == "[-]" && c.Kind == JsonChangeKind.Removed);
            Assert.Contains(rootChanges, c => c.Path == "[+]" && c.Kind == JsonChangeKind.Added);
        }
        finally
        {
            if (Directory.Exists(tempDirA))
            {
                Directory.Delete(tempDirA, recursive: true);
            }

            if (Directory.Exists(tempDirB))
            {
                Directory.Delete(tempDirB, recursive: true);
            }
        }
    }

    [Fact]
    public void GlobalsReader_Resolves_ItemPreset_RootTpl_Deterministically_For_Normalized_Or_Omitted_Parent_And_Shuffled_Items()
    {
        var lowSortAttachmentTpl = FakeId(0x0050); // Deliberately smaller MongoId than rifleTpl!
        var rifleTpl = FakeId(0x0110);
        var highSortAttachmentTpl = FakeId(0x0990);
        var cycleA = FakeId(0x0302);
        var cycleB = FakeId(0x0301);

        var presetTrimCaseParentId = FakeId(0x0821);
        var presetOmittedParentId = FakeId(0x0822);
        var presetCycleFallbackId = FakeId(0x0823);

        var locales = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"{rifleTpl} Name"] = "Colt M4A1 5.56x45 assault rifle",
            [$"{lowSortAttachmentTpl} Name"] = "NT-4 Suppressor",
        };

        var tempDirA = Path.Combine(Path.GetTempPath(), $"spt_preset_root_a_{Guid.NewGuid():N}");
        var tempDirB = Path.Combine(Path.GetTempPath(), $"spt_preset_root_b_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirA);
        Directory.CreateDirectory(tempDirB);

        try
        {
            File.WriteAllText(
                Path.Combine(tempDirA, "globals.json"),
                $$"""
                {
                  "ItemPresets": {
                    "{{presetTrimCaseParentId}}": {
                      "_id": "{{presetTrimCaseParentId}}",
                      "_parent": "10000000000000000000a001",
                      "_items": [
                        { "_id": "10000000000000000000a001", "_tpl": "{{rifleTpl}}" },
                        { "_id": "10000000000000000000a002", "_tpl": "{{lowSortAttachmentTpl}}", "parentId": "10000000000000000000a001", "slotId": "mod_muzzle" }
                      ]
                    },
                    "{{presetOmittedParentId}}": {
                      "_id": "{{presetOmittedParentId}}",
                      "_items": [
                        { "_id": "10000000000000000000c001", "_tpl": "{{rifleTpl}}" },
                        { "_id": "10000000000000000000c002", "_tpl": "{{lowSortAttachmentTpl}}", "parentId": "10000000000000000000c001", "slotId": "mod_muzzle" },
                        { "_id": "10000000000000000000c003", "_tpl": "{{highSortAttachmentTpl}}", "parentId": "10000000000000000000c001", "slotId": "mod_stock" }
                      ]
                    },
                    "{{presetCycleFallbackId}}": {
                      "_id": "{{presetCycleFallbackId}}",
                      "_items": [
                        { "_id": "10000000000000000000e001", "_tpl": "{{cycleA}}", "parentId": "10000000000000000000e002" },
                        { "_id": "10000000000000000000e002", "_tpl": "{{cycleB}}", "parentId": "10000000000000000000e001" }
                      ]
                    }
                  }
                }
                """,
                new UTF8Encoding(false));

            // B shuffles child attachments BEFORE the root receiver, puts whitespace + uppercase hex in _parent,
            // omits _parent/_encyclopedia on presetOmittedParentId, and reverses the cycle items!
            File.WriteAllText(
                Path.Combine(tempDirB, "globals.json"),
                $$"""
                {
                  "ItemPresets": {
                    "{{presetTrimCaseParentId}}": {
                      "_id": "{{presetTrimCaseParentId}}",
                      "_parent": "  10000000000000000000A001  ",
                      "_items": [
                        { "_id": "10000000000000000000a002", "_tpl": "{{lowSortAttachmentTpl}}", "parentId": "10000000000000000000a001", "slotId": "mod_muzzle" },
                        { "_id": "10000000000000000000a001", "_tpl": "{{rifleTpl}}" }
                      ]
                    },
                    "{{presetOmittedParentId}}": {
                      "_id": "{{presetOmittedParentId}}",
                      "_items": [
                        { "_id": "10000000000000000000d002", "_tpl": "{{lowSortAttachmentTpl}}", "parentId": "10000000000000000000d001", "slotId": "mod_muzzle" },
                        { "_id": "10000000000000000000d003", "_tpl": "{{highSortAttachmentTpl}}", "parentId": "10000000000000000000d001", "slotId": "mod_stock" },
                        { "_id": "10000000000000000000d001", "_tpl": "{{rifleTpl}}" }
                      ]
                    },
                    "{{presetCycleFallbackId}}": {
                      "_id": "{{presetCycleFallbackId}}",
                      "_items": [
                        { "_id": "10000000000000000000f002", "_tpl": "{{cycleB}}", "parentId": "10000000000000000000f001" },
                        { "_id": "10000000000000000000f001", "_tpl": "{{cycleA}}", "parentId": "10000000000000000000f002" }
                      ]
                    }
                  }
                }
                """,
                new UTF8Encoding(false));

            var globalsA = GlobalsReader.ReadGlobals(tempDirA);
            var globalsB = GlobalsReader.ReadGlobals(tempDirB);

            Assert.Equal(rifleTpl, globalsA.ItemPresets[presetTrimCaseParentId].RootTpl);
            Assert.Equal(rifleTpl, globalsB.ItemPresets[presetTrimCaseParentId].RootTpl);

            Assert.Equal(rifleTpl, globalsA.ItemPresets[presetOmittedParentId].RootTpl);
            Assert.Equal(rifleTpl, globalsB.ItemPresets[presetOmittedParentId].RootTpl);

            Assert.Equal(cycleB, globalsA.ItemPresets[presetCycleFallbackId].RootTpl);
            Assert.Equal(cycleB, globalsB.ItemPresets[presetCycleFallbackId].RootTpl);

            var snapA = MakeSnapshot(locales: locales, globals: globalsA);
            var snapB = MakeSnapshot(locales: locales, globals: globalsB);
            var names = new DiffNameResolver(snapA, snapB);

            var emptySnap = MakeSnapshot(locales: locales);
            var addedDiff = GlobalsDiffEngine.Diff(emptySnap, snapB, TemplateSubtreeFilter.Unfiltered, new DiffNameResolver(emptySnap, snapB));
            var omittedSummary = Assert.Single(addedDiff.AddedItemPresets, p => p.Id == presetOmittedParentId);
            Assert.Equal("Colt M4A1 5.56x45 assault rifle preset", omittedSummary.DisplayName);
            Assert.Equal("Colt M4A1 5.56x45 assault rifle", omittedSummary.RootItemDisplayName);

            var diff = GlobalsDiffEngine.Diff(snapA, snapB, TemplateSubtreeFilter.Unfiltered, names);
            Assert.False(diff.HasChanges);
        }
        finally
        {
            if (Directory.Exists(tempDirA))
            {
                Directory.Delete(tempDirA, recursive: true);
            }

            if (Directory.Exists(tempDirB))
            {
                Directory.Delete(tempDirB, recursive: true);
            }
        }
    }

    [Fact]
    public void BotReader_And_BotsDiffEngine_Normalize_EmptyArray_Vs_EmptyObject_Whitelists_Skip_Procedural_Blobs_And_Slice_By_Parent()
    {
        var rootNode = FakeId(0x0001);
        var headwearNode = FakeId(0x0030);
        var ammoNode = FakeId(0x0040);
        var rifleNode = FakeId(0x0050);
        var helmetTpl = FakeId(0x0310);
        var capTpl = FakeId(0x0311);
        var bpAmmoTpl = FakeId(0x0410);
        var psAmmoTpl = FakeId(0x0411);
        var akTpl = FakeId(0x0510);
        var akStockATpl = FakeId(0x0511);
        var akStockBTpl = FakeId(0x0512);

        var items = new Dictionary<MongoId, ItemTemplate>
        {
            [rootNode] = MakeItem(rootNode, "Root", null, "Node"),
            [headwearNode] = MakeItem(headwearNode, "Headwear", rootNode, "Node"),
            [ammoNode] = MakeItem(ammoNode, "Ammo", rootNode, "Node"),
            [rifleNode] = MakeItem(rifleNode, "AssaultRifle", rootNode, "Node"),
            [helmetTpl] = MakeItem(helmetTpl, "helmet_ulach", headwearNode),
            [capTpl] = MakeItem(capTpl, "cap_usec", headwearNode),
            [bpAmmoTpl] = MakeItem(bpAmmoTpl, "ammo_545_bp", ammoNode),
            [psAmmoTpl] = MakeItem(psAmmoTpl, "ammo_545_ps", ammoNode),
            [akTpl] = MakeItem(akTpl, "weapon_ak74n", rifleNode),
            [akStockATpl] = MakeItem(akStockATpl, "stock_ak_wood", rifleNode),
            [akStockBTpl] = MakeItem(akStockBTpl, "stock_ak_poly", rifleNode),
        };

        var locales = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"{helmetTpl} Name"] = "HighCom Striker ULACH",
            [$"{capTpl} Name"] = "USEC baseball cap",
            [$"{bpAmmoTpl} Name"] = "5.45x39mm BP gs",
            [$"{psAmmoTpl} Name"] = "5.45x39mm PS gs",
            [$"{akTpl} Name"] = "Kalashnikov AK-74N",
        };

        var tempDirA = Path.Combine(Path.GetTempPath(), $"spt_bots_test_a_{Guid.NewGuid():N}");
        var tempDirB = Path.Combine(Path.GetTempPath(), $"spt_bots_test_b_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(tempDirA, "bots", "types"));
        Directory.CreateDirectory(Path.Combine(tempDirB, "bots", "types"));

        try
        {
            File.WriteAllText(
                Path.Combine(tempDirA, "bots", "core.json"),
                """{"SAVAGE_KILL_DIST": 40, "START_SECONDS_AFTER_SPAWN": 15}""",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(tempDirB, "bots", "core.json"),
                """{"START_SECONDS_AFTER_SPAWN": 15.0, "SAVAGE_KILL_DIST": 40.0}""",
                new UTF8Encoding(false));

            // A uses 4.1.6 whitelist: [] and procedural appearance/weaponBuilds/difficulty;
            // B uses 5.0 whitelist: {}, shuffled BodyParts[] variants, completely different procedural blobs -> MUST produce ZERO diffs!
            File.WriteAllText(
                Path.Combine(tempDirA, "bots", "types", "assault.json"),
                $$"""
                {
                  "appearance": { "body": { "aaa": 1 }, "head": { "bbb": 2 } },
                  "firstName": ["Ivan"],
                  "lastName": ["Petrov"],
                  "weaponBuilds": [{ "Id": "ephemeral_1", "Items": [] }],
                  "equipmentBuilds": [{ "Id": "ephemeral_eq_1" }],
                  "modWeights": { "mod_scope": { "foo": 10 } },
                  "difficulty": { "normal": { "Core": { "VisibleAngle": 140 } } },
                  "health": {
                    "Hydration": { "min": 100, "max": 100 },
                    "Energy": { "min": 100, "max": 100 },
                    "Temperature": { "min": 36, "max": 40 },
                    "BodyParts": [
                      { "Head": { "min": 35, "max": 35 }, "Chest": { "min": 85, "max": 85 } },
                      { "Head": { "min": 30, "max": 30 }, "Chest": { "min": 80, "max": 80 } }
                    ]
                  },
                  "experience": {
                    "level": { "min": 0, "max": 1 },
                    "reward": { "normal": { "min": 100, "max": 200 } },
                    "standingForKill": { "normal": -0.04 },
                    "aggressorBonus": { "normal": 0.02 },
                    "useSimpleAnimator": false
                  },
                  "chances": {
                    "equipment": { "Headwear": 75 },
                    "weaponMods": { "mod_stock": 95 },
                    "equipmentMods": { "front_plate": 50 }
                  },
                  "inventory": {
                    "equipment": {
                      "Headwear": { "{{helmetTpl}}": 200, "{{capTpl}}": 800 }
                    },
                    "Ammo": {
                      "Caliber545x39": { "{{bpAmmoTpl}}": 100, "{{psAmmoTpl}}": 900 }
                    },
                    "items": {
                      "Pockets": { "{{psAmmoTpl}}": 500 },
                      "SpecialLoot": {}
                    },
                    "mods": {
                      "{{akTpl}}": {
                        "mod_stock": ["{{akStockBTpl}}", "{{akStockATpl}}"]
                      }
                    }
                  },
                  "generation": {
                    "items": {
                      "grenades": { "weights": { "0": 50, "1": 10 }, "whitelist": [] },
                      "secureAmmoStacks": {
                        "FirstPrimaryWeapon": { "weights": { "10": 100 }, "whitelist": [] }
                      }
                    }
                  },
                  "skills": {
                    "Common": {
                      "BotReload": { "min": 1500, "max": 1500 }
                    }
                  }
                }
                """,
                new UTF8Encoding(false));

            File.WriteAllText(
                Path.Combine(tempDirB, "bots", "types", "assault.json"),
                $$"""
                {
                  "appearance": { "body": { "zzz_changed_ignored": 999 } },
                  "firstName": ["CompletelyDifferent"],
                  "weaponBuilds": [{ "Id": "ephemeral_999", "Items": [{ "foo": "bar" }] }],
                  "equipmentBuilds": [{ "Id": "ephemeral_eq_999" }],
                  "modWeights": { "mod_scope": { "bar": 999 } },
                  "difficulty": { "normal": { "Core": { "VisibleAngle": 999 } } },
                  "difficultyVariants": { "pmc": { "foo": 123 } },
                  "health": {
                    "Hydration": { "min": 100.0, "max": 100.0 },
                    "Energy": { "min": 100, "max": 100 },
                    "Temperature": { "min": 36, "max": 40.0 },
                    "BodyParts": [
                      { "Chest": { "max": 80, "min": 80 }, "Head": { "max": 30.0, "min": 30 } },
                      { "Chest": { "max": 85, "min": 85 }, "Head": { "max": 35, "min": 35.0 } }
                    ]
                  },
                  "experience": {
                    "useSimpleAnimator": false,
                    "aggressorBonus": { "normal": 0.020 },
                    "standingForKill": { "normal": -0.04 },
                    "reward": { "normal": { "max": 200.0, "min": 100 } },
                    "level": { "max": 1, "min": 0 }
                  },
                  "chances": {
                    "equipmentMods": { "front_plate": 50.0 },
                    "weaponMods": { "mod_stock": 95 },
                    "equipment": { "Headwear": 75.0 }
                  },
                  "inventory": {
                    "equipment": {
                      "Headwear": { "{{capTpl}}": 800.0, "{{helmetTpl}}": 200 }
                    },
                    "Ammo": {
                      "Caliber545x39": { "{{psAmmoTpl}}": 900, "{{bpAmmoTpl}}": 100.0 }
                    },
                    "items": {
                      "SpecialLoot": {},
                      "Pockets": { "{{psAmmoTpl}}": 500 }
                    },
                    "mods": {
                      "{{akTpl}}": {
                        "mod_stock": ["{{akStockATpl}}", "{{akStockBTpl}}", "{{akStockATpl}}"]
                      }
                    }
                  },
                  "generation": {
                    "items": {
                      "secureAmmoStacks": {
                        "FirstPrimaryWeapon": { "weights": { "10": 100.0 }, "whitelist": {} }
                      },
                      "grenades": { "weights": { "1": 10, "0": 50.0 }, "whitelist": {} }
                    }
                  },
                  "skills": {
                    "Common": {
                      "BotReload": { "max": 1500.0, "min": 1500 }
                    }
                  }
                }
                """,
                new UTF8Encoding(false));

            var snapA = MakeSnapshot(locales: locales, items: items, bots: BotReader.ReadBots(tempDirA));
            var snapB = MakeSnapshot(locales: locales, items: items, bots: BotReader.ReadBots(tempDirB));
            var names = new DiffNameResolver(snapA, snapB);

            // 1. [] vs {} generation whitelists, shuffled BodyParts[], int/float parity, and mutated procedural blobs produce ZERO diffs!
            var zeroDiff = BotsDiffEngine.Diff(snapA, snapB, TemplateSubtreeFilter.Unfiltered, names);
            Assert.False(zeroDiff.HasChanges);

            // 2. Mutate B across core.json, health, chances, equipment weight, ammo weight, mod pool, generation weights/whitelist, and skills
            File.WriteAllText(
                Path.Combine(tempDirB, "bots", "core.json"),
                """{"START_SECONDS_AFTER_SPAWN": 20, "SAVAGE_KILL_DIST": 40}""",
                new UTF8Encoding(false));

            var mutatedAssaultJson = File.ReadAllText(Path.Combine(tempDirB, "bots", "types", "assault.json"), Encoding.UTF8)
                .Replace("\"Headwear\": 75.0", "\"Headwear\": 90", StringComparison.Ordinal)
                .Replace($"\"{helmetTpl}\": 200", $"\"{helmetTpl}\": 450", StringComparison.Ordinal)
                .Replace($"\"{bpAmmoTpl}\": 100.0", $"\"{bpAmmoTpl}\": 350", StringComparison.Ordinal)
                .Replace($"\"{akStockBTpl}\", ", string.Empty, StringComparison.Ordinal)
                .Replace("\"grenades\": { \"weights\": { \"1\": 10, \"0\": 50.0 }, \"whitelist\": {} }",
                         $$"""
                         "grenades": { "weights": { "1": 25, "0": 50 }, "whitelist": { "{{bpAmmoTpl}}": 10 } }
                         """,
                         StringComparison.Ordinal)
                .Replace("\"BotReload\": { \"max\": 1500.0, \"min\": 1500 }", "\"BotReload\": { \"max\": 2500, \"min\": 2500 }", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(tempDirB, "bots", "types", "assault.json"), mutatedAssaultJson, new UTF8Encoding(false));

            var mutSnapB = MakeSnapshot(locales: locales, items: items, bots: BotReader.ReadBots(tempDirB));
            var mutNames = new DiffNameResolver(snapA, mutSnapB);

            var fullDiff = BotsDiffEngine.Diff(snapA, mutSnapB, TemplateSubtreeFilter.Unfiltered, mutNames);
            Assert.True(fullDiff.HasChanges);
            Assert.Single(fullDiff.CoreChanges);
            var modBot = Assert.Single(fullDiff.ModifiedTypes);
            Assert.Equal("assault", modBot.BotType);
            Assert.Single(modBot.ChanceChanges);
            Assert.Equal(3, modBot.PoolChanges.Count); // helmetTpl equipment + bpAmmoTpl Ammo + bpAmmoTpl grenades whitelist
            Assert.Single(modBot.ModChanges);
            Assert.Single(modBot.GenerationWeightChanges);
            Assert.Single(modBot.SkillChanges);

            // 3. --parent Headwear slices strictly to helmetTpl equipment pool delta, excluding core, chances, ammo, mods, generation weights, and skills!
            var hierarchy = TemplateHierarchy.FromSnapshots(snapA, mutSnapB);
            var headwearFilter = TemplateSubtreeFilter.Create(hierarchy, ["Headwear"]);
            var headwearDiff = BotsDiffEngine.Diff(snapA, mutSnapB, headwearFilter, mutNames);
            Assert.True(headwearDiff.HasChanges);
            Assert.Empty(headwearDiff.CoreChanges);
            var slicedBot = Assert.Single(headwearDiff.ModifiedTypes);
            Assert.Empty(slicedBot.ChanceChanges);
            Assert.Empty(slicedBot.ModChanges);
            Assert.Empty(slicedBot.GenerationWeightChanges);
            Assert.Empty(slicedBot.SkillChanges);
            var poolDelta = Assert.Single(slicedBot.PoolChanges);
            Assert.Equal("Equipment", poolDelta.PoolKind);
            Assert.Equal("Headwear", poolDelta.GroupKey);
            Assert.Equal(helmetTpl, poolDelta.ItemId);
            Assert.Equal("HighCom Striker ULACH", poolDelta.DisplayName);
            Assert.Equal(200.0, poolDelta.BeforeWeight);
            Assert.Equal(450.0, poolDelta.AfterWeight);
        }
        finally
        {
            if (Directory.Exists(tempDirA))
            {
                Directory.Delete(tempDirA, recursive: true);
            }

            if (Directory.Exists(tempDirB))
            {
                Directory.Delete(tempDirB, recursive: true);
            }
        }
    }

    [Fact]
    public void SptDiffEngine_Slices_Hideout_Globals_And_Bots_EndToEnd_Under_Parent_Filter_And_Renders_Markdown()
    {
        using var beforeBuilder = new Fixtures.TestSptDataBuilder();
        using var afterBuilder = new Fixtures.TestSptDataBuilder();
        var beforeDir = beforeBuilder.BuildDefaultDataset();
        var afterDir = afterBuilder.BuildDefaultDataset();

        // Mutate hideout recipe ProductionTime (produces WeaponItemId), globals Mastering["CustomRifle"] Level2 (WeaponItemId),
        // globals RagFair.minUserLevel (non-item), and bots assault TacticalVest RigItemId weight + WeaponItemId equipment weight
        var prodPath = Path.Combine(afterDir, "database", "hideout", "production.json");
        File.WriteAllText(
            prodPath,
            File.ReadAllText(prodPath, Encoding.UTF8).Replace("\"productionTime\": 3600", "\"productionTime\": 1800", StringComparison.Ordinal),
            new UTF8Encoding(false));

        var globalsPath = Path.Combine(afterDir, "database", "globals.json");
        File.WriteAllText(
            globalsPath,
            File.ReadAllText(globalsPath, Encoding.UTF8)
                .Replace("\"minUserLevel\": 15", "\"minUserLevel\": 20", StringComparison.Ordinal)
                .Replace("\"Level2\": 1500", "\"Level2\": 1750", StringComparison.Ordinal),
            new UTF8Encoding(false));

        var botPath = Path.Combine(afterDir, "database", "bots", "types", "assault.json");
        File.WriteAllText(
            botPath,
            File.ReadAllText(botPath, Encoding.UTF8)
                .Replace($"\"{Fixtures.TestSptDataBuilder.RigItemId}\": 500", $"\"{Fixtures.TestSptDataBuilder.RigItemId}\": 900", StringComparison.Ordinal)
                .Replace($"\"{Fixtures.TestSptDataBuilder.WeaponItemId}\": 1000", $"\"{Fixtures.TestSptDataBuilder.WeaponItemId}\": 1400", StringComparison.Ordinal),
            new UTF8Encoding(false));

        var beforeSnap = SptDataLoader.LoadFromDirectory(beforeDir);
        var afterSnap = SptDataLoader.LoadFromDirectory(afterDir);

        // Slice to WeaponItemId: keeps WeaponItemId recipe, CustomRifle Mastering, and assault FirstPrimaryWeapon delta,
        // while excluding non-item RagFair.minUserLevel and non-Weapon RigItemId delta!
        var slicedReport = SptDiffEngine.Diff(
            beforeSnap,
            afterSnap,
            new DiffOptions { ParentFilters = [Fixtures.TestSptDataBuilder.WeaponItemId.Value] });

        Assert.NotNull(slicedReport.Hideout);
        Assert.Single(slicedReport.Hideout!.ModifiedRecipes);

        Assert.NotNull(slicedReport.Globals);
        Assert.Empty(slicedReport.Globals!.ConfigChanges);
        Assert.Single(slicedReport.Globals.ModifiedMastering);

        Assert.NotNull(slicedReport.Bots);
        var slicedBot = Assert.Single(slicedReport.Bots!.ModifiedTypes);
        var onlyWeaponPool = Assert.Single(slicedBot.PoolChanges);
        Assert.Equal(Fixtures.TestSptDataBuilder.WeaponItemId, onlyWeaponPool.ItemId);

        var md = MarkdownDiffRenderer.Render(slicedReport);
        Assert.Contains("## Hideout", md, StringComparison.Ordinal);
        Assert.Contains("## Globals", md, StringComparison.Ordinal);
        Assert.Contains("## Bots", md, StringComparison.Ordinal);
        Assert.Contains("Workbench", md, StringComparison.Ordinal);
    }
}
