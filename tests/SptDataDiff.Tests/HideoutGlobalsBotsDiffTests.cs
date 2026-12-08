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
    public void HideoutDiffEngine_Closes_All_Six_Parent_Filter_Leaks_While_Preserving_Owned_Scalars_And_Stress_Testing_Settings_Slicing()
    {
        var rootNode = FakeId(0x0001);
        var medsNode = FakeId(0x0002);
        var electronicsNode = FakeId(0x0003);
        var salewaTpl = FakeId(0x0101);
        var syringeTpl = FakeId(0x0102);
        var medCaseTpl = FakeId(0x0103);
        var posterMedsTpl = FakeId(0x0104);
        var wireTpl = FakeId(0x0201);
        var capacitorTpl = FakeId(0x0202);
        var junkBoxTpl = FakeId(0x0203);
        var questId = FakeId(0x0301);

        var parentAreaBeforeId = FakeId(0x0400);
        var parentAreaAfterId = FakeId(0x0409);
        var areaLeakFreeId = FakeId(0x0401);
        var areaContainerAndInScopeBonusImpId = FakeId(0x0402);

        var recipeOwnedSalewaId = FakeId(0x0501);
        var recipeUnownedNoMedsDeltaId = FakeId(0x0502);
        var recipeUnownedMedsReqDeltaId = FakeId(0x0503);
        var recipeTransitionOutId = FakeId(0x0504);

        var scavOwnedId = FakeId(0x0601);
        var scavSwapOutId = FakeId(0x0602);
        var scavSwapInId = FakeId(0x0603);

        var custGlobalOwnedId = FakeId(0x0701);
        var custGlobalUnownedNoDeltaId = FakeId(0x0702);
        var custGlobalUnownedCondDeltaId = FakeId(0x0703);
        var custSlotNoDeltaId = FakeId(0x0704);
        var custSlotCondDeltaId = FakeId(0x0705);

        var items = new Dictionary<MongoId, ItemTemplate>
        {
            [rootNode] = MakeItem(rootNode, "Root", null, "Node"),
            [medsNode] = MakeItem(medsNode, "Meds", rootNode, "Node"),
            [electronicsNode] = MakeItem(electronicsNode, "Electronics", rootNode, "Node"),
            [salewaTpl] = MakeItem(salewaTpl, "medkit_salewa", medsNode),
            [syringeTpl] = MakeItem(syringeTpl, "med_syringe", medsNode),
            [medCaseTpl] = MakeItem(medCaseTpl, "container_medcase", medsNode),
            [posterMedsTpl] = MakeItem(posterMedsTpl, "poster_meds", medsNode),
            [wireTpl] = MakeItem(wireTpl, "elec_wires", electronicsNode),
            [capacitorTpl] = MakeItem(capacitorTpl, "elec_cap", electronicsNode),
            [junkBoxTpl] = MakeItem(junkBoxTpl, "container_junkbox", electronicsNode),
        };

        var locales = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["hideout_area_7_name"] = "Medstation",
            ["hideout_area_4_name"] = "Generator",
            [$"{salewaTpl} Name"] = "Salewa first aid kit",
            [$"{syringeTpl} Name"] = "Disposable syringe",
            [$"{medCaseTpl} Name"] = "Medicine case",
            [$"{posterMedsTpl} Name"] = "Medstation Poster",
            [$"{wireTpl} Name"] = "Bundle of wires",
            [$"{capacitorTpl} Name"] = "Capacitors",
            [$"{junkBoxTpl} Name"] = "Lucky Scav Junk box",
        };

        // 1a. Stress-test DiffSettings when in-scope Meds IDs are present & unchanged while non-item scalars & Electronics IDs mutate -> 0 diffs!
        var settingsUnchangedMedsBefore = ParseJson($$"""
            {
              "gpuBoostRate": 0.04,
              "generatorSpeedWithoutFuel": 0.05,
              "itemWeights": {
                "{{salewaTpl}}": 10,
                "{{wireTpl}}": 5
              },
              "directRecords": [
                { "itemTpl": "{{salewaTpl}}", "rate": 1.5 },
                { "itemTpl": "{{wireTpl}}", "rate": 2.0 }
              ],
              "allowedList": ["{{syringeTpl}}", "{{wireTpl}}"]
            }
            """);
        var settingsUnchangedMedsAfter = ParseJson($$"""
            {
              "gpuBoostRate": 0.09,
              "generatorSpeedWithoutFuel": 0.12,
              "itemWeights": {
                "{{salewaTpl}}": 10,
                "{{wireTpl}}": 99
              },
              "directRecords": [
                { "itemTpl": "{{salewaTpl}}", "rate": 1.5 },
                { "itemTpl": "{{wireTpl}}", "rate": 8.5 }
              ],
              "allowedList": ["{{syringeTpl}}", "{{capacitorTpl}}"]
            }
            """);

        var snapSettingsNoopA = MakeSnapshot(locales: locales, items: items, hideout: HideoutSection.Empty with { Settings = settingsUnchangedMedsBefore });
        var snapSettingsNoopB = MakeSnapshot(locales: locales, items: items, hideout: HideoutSection.Empty with { Settings = settingsUnchangedMedsAfter });
        var baseHierarchy = TemplateHierarchy.FromSnapshots(snapSettingsNoopA, snapSettingsNoopB);
        var baseMedsFilter = TemplateSubtreeFilter.Create(baseHierarchy, ["Meds"]);

        var settingsNoopDiff = HideoutDiffEngine.Diff(
            snapSettingsNoopA,
            snapSettingsNoopB,
            baseMedsFilter,
            new DiffNameResolver(snapSettingsNoopA, snapSettingsNoopB));
        Assert.Empty(settingsNoopDiff.SettingsChanges);

        // 1b. Stress-test DiffSettings one-sided presence (only after has in-scope Meds ID, and reverse)
        var settingsNoMedsBefore = ParseJson($$"""{ "gpuBoostRate": 0.04, "itemWeights": { "{{wireTpl}}": 5 } }""");
        var settingsWithMedsAfter = ParseJson($$"""{ "gpuBoostRate": 0.09, "itemWeights": { "{{salewaTpl}}": 25, "{{wireTpl}}": 99 } }""");
        var snapOneSidedA = MakeSnapshot(locales: locales, items: items, hideout: HideoutSection.Empty with { Settings = settingsNoMedsBefore });
        var snapOneSidedB = MakeSnapshot(locales: locales, items: items, hideout: HideoutSection.Empty with { Settings = settingsWithMedsAfter });
        var oneSidedForward = HideoutDiffEngine.Diff(
            snapOneSidedA,
            snapOneSidedB,
            baseMedsFilter,
            new DiffNameResolver(snapOneSidedA, snapOneSidedB));
        var addedSetting = Assert.Single(oneSidedForward.SettingsChanges);
        Assert.Equal("itemWeights", addedSetting.Path);
        Assert.Equal(JsonChangeKind.Added, addedSetting.Kind);
        Assert.True(addedSetting.AfterValue!.Value.TryGetProperty(salewaTpl.Value, out _));
        Assert.False(addedSetting.AfterValue!.Value.TryGetProperty(wireTpl.Value, out _));

        var oneSidedReverse = HideoutDiffEngine.Diff(
            snapOneSidedB,
            snapOneSidedA,
            baseMedsFilter,
            new DiffNameResolver(snapOneSidedB, snapOneSidedA));
        var removedSetting = Assert.Single(oneSidedReverse.SettingsChanges);
        Assert.Equal("itemWeights", removedSetting.Path);
        Assert.Equal(JsonChangeKind.Removed, removedSetting.Kind);

        // 2-6. Full combined multi-domain leak regression across Settings, Areas/Stages/Bonuses/Improvements, Recipes, ScavRecipes, and Customisations
        var fullSettingsBefore = settingsUnchangedMedsBefore;
        var fullSettingsAfter = ParseJson($$"""
            {
              "gpuBoostRate": 0.09,
              "generatorSpeedWithoutFuel": 0.12,
              "itemWeights": {
                "{{salewaTpl}}": 35,
                "{{wireTpl}}": 99
              },
              "directRecords": [
                { "itemTpl": "{{salewaTpl}}", "rate": 4.25 },
                { "itemTpl": "{{wireTpl}}", "rate": 8.5 }
              ],
              "allowedList": ["{{syringeTpl}}", "{{capacitorTpl}}"]
            }
            """);

        static JsonElement Canon(string raw) => ParseJson(raw);

        // Area 1: matches Meds, mutates ALL non-item Area scalars, ALL non-item Stage scalars, out-of-scope Container (wire -> junkBox),
        // out-of-scope Area/Stage requirements, out-of-scope Bonus.Filter & Bonus.TemplateId, and ImprovementTime + out-of-scope Improvement Reqs/Bonuses -> MUST emit ZERO diff!
        var areaLeakFreeBefore = new HideoutAreaEntry(
            Id: areaLeakFreeId,
            Type: 7,
            Enabled: true,
            NeedsFuel: false,
            TakeFromSlotLocked: false,
            CraftGivesExp: true,
            DisplayLevel: true,
            EnableAreaRequirements: true,
            ParentArea: parentAreaBeforeId,
            Requirements: [Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }"""), Canon("""{ "type": "Area", "areaType": 4, "requiredLevel": 1 }""")],
            Stages: new SortedDictionary<string, HideoutStage>(StringComparer.Ordinal)
            {
                ["1"] = new HideoutStage(
                    ConstructionTime: 3600,
                    Slots: 1,
                    AutoUpgrade: false,
                    DisplayInterface: true,
                    Container: wireTpl,
                    GlobalCounterId: "counter_a",
                    Requirements:
                    [
                        Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 2 }"""),
                        Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 3 }"""),
                    ],
                    Bonuses:
                    [
                        new HideoutBonus("AdditionalSlots", 2, true, false, true, null, null, wireTpl, [salewaTpl, wireTpl]),
                        new HideoutBonus("EnergyRegeneration", 5, true, false, true, null, null, null, []),
                    ],
                    Improvements:
                    [
                        new HideoutImprovement(
                            ImprovementTime: 120,
                            Requirements:
                            [
                                Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }"""),
                                Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 2 }"""),
                            ],
                            Bonuses:
                            [
                                new HideoutBonus("AdditionalSlots", 1, true, false, true, null, null, null, [salewaTpl, wireTpl]),
                                new HideoutBonus("ExperienceRate", 2, true, false, true, null, null, null, []),
                            ]),
                    ]),
            });

        var areaLeakFreeAfter = new HideoutAreaEntry(
            Id: areaLeakFreeId,
            Type: 8,
            Enabled: false,
            NeedsFuel: true,
            TakeFromSlotLocked: true,
            CraftGivesExp: false,
            DisplayLevel: false,
            EnableAreaRequirements: false,
            ParentArea: parentAreaAfterId,
            Requirements: [Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }"""), Canon("""{ "type": "Area", "areaType": 4, "requiredLevel": 3 }""")],
            Stages: new SortedDictionary<string, HideoutStage>(StringComparer.Ordinal)
            {
                ["1"] = new HideoutStage(
                    ConstructionTime: 7200,
                    Slots: 4,
                    AutoUpgrade: true,
                    DisplayInterface: false,
                    Container: junkBoxTpl,
                    GlobalCounterId: "counter_b",
                    Requirements:
                    [
                        Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 2 }"""),
                        Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 9 }"""),
                    ],
                    Bonuses:
                    [
                        new HideoutBonus("AdditionalSlots", 2, true, false, true, null, null, capacitorTpl, [salewaTpl, capacitorTpl]),
                        new HideoutBonus("EnergyRegeneration", 15, true, false, true, null, null, null, []),
                    ],
                    Improvements:
                    [
                        new HideoutImprovement(
                            ImprovementTime: 900,
                            Requirements:
                            [
                                Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }"""),
                                Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 8 }"""),
                                Canon("""{ "type": "Area", "areaType": 4, "requiredLevel": 2 }"""),
                            ],
                            Bonuses:
                            [
                                new HideoutBonus("AdditionalSlots", 1, true, false, true, null, null, capacitorTpl, [salewaTpl, capacitorTpl]),
                                new HideoutBonus("ExperienceRate", 9, true, false, true, null, null, null, []),
                            ]),
                    ]),
            });

        // Area 2: mutates Stage.Container into Meds (junkBoxTpl -> medCaseTpl) AND mutates in-scope Bonus.Filter ([salewaTpl] -> [salewaTpl, syringeTpl])
        // AND in-scope Improvement Bonus value (1 -> 3), alongside non-item Stage/Area scalar changes -> ONLY Container + 1 bonus swap + 1 improvement swap emitted!
        var areaContainerBefore = new HideoutAreaEntry(
            Id: areaContainerAndInScopeBonusImpId,
            Type: 4,
            Enabled: true,
            NeedsFuel: true,
            TakeFromSlotLocked: false,
            CraftGivesExp: false,
            DisplayLevel: true,
            EnableAreaRequirements: false,
            ParentArea: null,
            Requirements: [],
            Stages: new SortedDictionary<string, HideoutStage>(StringComparer.Ordinal)
            {
                ["1"] = new HideoutStage(
                    1000,
                    1,
                    false,
                    true,
                    junkBoxTpl,
                    "cnt_1",
                    [],
                    [new HideoutBonus("AdditionalSlots", 1, true, false, true, null, null, null, [salewaTpl, wireTpl])],
                    [
                        new HideoutImprovement(
                            60,
                            [],
                            [new HideoutBonus("AdditionalSlots", 1, true, false, true, null, null, null, [salewaTpl])]),
                    ]),
            });
        var areaContainerAfter = areaContainerBefore with
        {
            Enabled = false,
            NeedsFuel = false,
            Stages = new SortedDictionary<string, HideoutStage>(StringComparer.Ordinal)
            {
                ["1"] = new HideoutStage(
                    2500,
                    3,
                    true,
                    false,
                    medCaseTpl,
                    "cnt_2",
                    [],
                    [new HideoutBonus("AdditionalSlots", 1, true, false, true, null, null, null, [salewaTpl, syringeTpl, capacitorTpl])],
                    [
                        new HideoutImprovement(
                            180,
                            [],
                            [new HideoutBonus("AdditionalSlots", 3, true, false, true, null, null, null, [salewaTpl])]),
                    ]),
            },
        };

        // Recipes:
        // 1) Owned Salewa (EndProduct = salewaTpl in Meds): mutates ProductionTime + Count + out-of-scope wire/quest requirements -> retains scalars, 0 req deltas!
        // 2) Unowned Wire (EndProduct = wireTpl, requires syringeTpl): mutates scalars + out-of-scope wire/area reqs while syringeTpl unchanged -> omitted completely!
        // 3) Unowned Capacitor (EndProduct = capacitorTpl, requires syringeTpl x1 -> x4): mutates scalars + syringeTpl req -> 0 scalars, +1/-1 req delta!
        // 4) Transition recipe (EndProduct = salewaTpl -> wireTpl): retains EndProduct & ProductionTime scalars!
        var recipesBefore = new SortedDictionary<MongoId, HideoutRecipeEntry>
        {
            [recipeOwnedSalewaId] = new HideoutRecipeEntry(
                recipeOwnedSalewaId,
                AreaType: 7,
                EndProduct: salewaTpl,
                Count: 1,
                ProductionTime: 1500,
                ProductionLimitCount: 0,
                Continuous: false,
                Locked: false,
                NeedFuelForAllProductionTime: false,
                IsEncoded: false,
                IsCodeProduction: false,
                Requirements:
                [
                    Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }"""),
                    Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 2 }"""),
                    Canon($$"""{ "type": "QuestComplete", "questId": "{{questId}}" }"""),
                ]),
            [recipeUnownedNoMedsDeltaId] = new HideoutRecipeEntry(
                recipeUnownedNoMedsDeltaId,
                AreaType: 4,
                EndProduct: wireTpl,
                Count: 2,
                ProductionTime: 900,
                ProductionLimitCount: 0,
                Continuous: false,
                Locked: false,
                NeedFuelForAllProductionTime: false,
                IsEncoded: false,
                IsCodeProduction: false,
                Requirements:
                [
                    Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }"""),
                    Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 2 }"""),
                ]),
            [recipeUnownedMedsReqDeltaId] = new HideoutRecipeEntry(
                recipeUnownedMedsReqDeltaId,
                AreaType: 4,
                EndProduct: capacitorTpl,
                Count: 1,
                ProductionTime: 600,
                ProductionLimitCount: 0,
                Continuous: false,
                Locked: false,
                NeedFuelForAllProductionTime: false,
                IsEncoded: false,
                IsCodeProduction: false,
                Requirements:
                [
                    Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }"""),
                    Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 1 }"""),
                ]),
            [recipeTransitionOutId] = new HideoutRecipeEntry(
                recipeTransitionOutId,
                AreaType: 7,
                EndProduct: salewaTpl,
                Count: 1,
                ProductionTime: 500,
                ProductionLimitCount: 0,
                Continuous: false,
                Locked: false,
                NeedFuelForAllProductionTime: false,
                IsEncoded: false,
                IsCodeProduction: false,
                Requirements: []),
        };

        var recipesAfter = new SortedDictionary<MongoId, HideoutRecipeEntry>
        {
            [recipeOwnedSalewaId] = recipesBefore[recipeOwnedSalewaId] with
            {
                Count = 3,
                ProductionTime = 1200,
                Requirements =
                [
                    Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }"""),
                    Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 7 }"""),
                ],
            },
            [recipeUnownedNoMedsDeltaId] = recipesBefore[recipeUnownedNoMedsDeltaId] with
            {
                AreaType = 7,
                Count = 5,
                ProductionTime = 450,
                Locked = true,
                Requirements =
                [
                    Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }"""),
                    Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 9 }"""),
                    Canon("""{ "type": "Area", "areaType": 4, "requiredLevel": 2 }"""),
                ],
            },
            [recipeUnownedMedsReqDeltaId] = recipesBefore[recipeUnownedMedsReqDeltaId] with
            {
                Count = 8,
                ProductionTime = 300,
                Requirements =
                [
                    Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 4 }"""),
                    Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 5 }"""),
                ],
            },
            [recipeTransitionOutId] = recipesBefore[recipeTransitionOutId] with
            {
                EndProduct = wireTpl,
                ProductionTime = 800,
            },
        };

        // ScavRecipes:
        // 1) Owned (both sides match Meds via syringeTpl): mutates ProductionTime, EndProducts.Rare, and out-of-scope wireTpl req -> retains scalars, 0 req delta!
        // 2) SwapOut (before syringeTpl -> after wireTpl, mutating ProductionTime + EndProducts): 0 scalars, RemovedRequirementsCount = 1!
        // 3) SwapIn (before wireTpl -> after syringeTpl, mutating ProductionTime + EndProducts): 0 scalars, AddedRequirementsCount = 1!
        var scavEndBefore = new SortedDictionary<string, ScavRecipeProductRange>(StringComparer.Ordinal)
        {
            ["Common"] = new(1, 2),
            ["Rare"] = new(0, 1),
        };
        var scavEndAfter = new SortedDictionary<string, ScavRecipeProductRange>(StringComparer.Ordinal)
        {
            ["Common"] = new(1, 2),
            ["Rare"] = new(1, 4),
        };

        var scavBefore = new SortedDictionary<MongoId, HideoutScavRecipeEntry>
        {
            [scavOwnedId] = new(
                scavOwnedId,
                ProductionTime: 2500,
                Requirements:
                [
                    Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }"""),
                    Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 2 }"""),
                ],
                EndProducts: scavEndBefore),
            [scavSwapOutId] = new(
                scavSwapOutId,
                ProductionTime: 2000,
                Requirements: [Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }""")],
                EndProducts: scavEndBefore),
            [scavSwapInId] = new(
                scavSwapInId,
                ProductionTime: 1800,
                Requirements: [Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 1 }""")],
                EndProducts: scavEndBefore),
        };

        var scavAfter = new SortedDictionary<MongoId, HideoutScavRecipeEntry>
        {
            [scavOwnedId] = new(
                scavOwnedId,
                ProductionTime: 1900,
                Requirements:
                [
                    Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }"""),
                    Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 6 }"""),
                ],
                EndProducts: scavEndAfter),
            [scavSwapOutId] = new(
                scavSwapOutId,
                ProductionTime: 1100,
                Requirements: [Canon($$"""{ "type": "Item", "templateId": "{{wireTpl}}", "count": 1 }""")],
                EndProducts: scavEndAfter),
            [scavSwapInId] = new(
                scavSwapInId,
                ProductionTime: 900,
                Requirements: [Canon($$"""{ "type": "Item", "templateId": "{{syringeTpl}}", "count": 1 }""")],
                EndProducts: scavEndAfter),
        };

        // Customisations:
        // 1) Owned Global (ItemId = posterMedsTpl): mutates IsEnabled + SystemName + out-of-scope HideoutArea/wireTpl conditions -> retains scalars, 0 cond deltas!
        // 2) Unowned Global (ItemId = wireTpl, condition has syringeTpl unchanged): mutates IsEnabled + SystemName + out-of-scope condition -> omitted completely!
        // 3) Unowned Global (ItemId = null, condition syringeTpl mutates): mutates IsEnabled + syringeTpl condition -> 0 scalars, +1/-1 cond delta!
        // 4) Slot (condition has syringeTpl unchanged): mutates ALL Slot scalars + HideoutArea condition -> omitted completely!
        // 5) Slot (condition syringeTpl removed -> wireTpl): mutates ALL Slot scalars + removes syringeTpl condition -> 0 scalars, RemovedConditionsCount = 1!
        var custGlobalsBefore = new SortedDictionary<MongoId, HideoutCustomisationEntry>
        {
            [custGlobalOwnedId] = new(
                custGlobalOwnedId,
                Type: "poster",
                SystemName: "Poster_Meds_V1",
                Index: 0,
                IsEnabled: true,
                ItemId: posterMedsTpl,
                Conditions:
                [
                    Canon("""{ "conditionType": "HideoutArea", "areaType": 7, "value": 1 }"""),
                    Canon($$"""{ "conditionType": "HandoverItem", "target": ["{{wireTpl}}"], "value": 1 }"""),
                ]),
            [custGlobalUnownedNoDeltaId] = new(
                custGlobalUnownedNoDeltaId,
                Type: "poster",
                SystemName: "Poster_Wire_V1",
                Index: 1,
                IsEnabled: true,
                ItemId: wireTpl,
                Conditions:
                [
                    Canon($$"""{ "conditionType": "HandoverItem", "target": ["{{syringeTpl}}"], "value": 1 }"""),
                    Canon("""{ "conditionType": "HideoutArea", "areaType": 4, "value": 1 }"""),
                ]),
            [custGlobalUnownedCondDeltaId] = new(
                custGlobalUnownedCondDeltaId,
                Type: "statuette",
                SystemName: "Statuette_Generic_V1",
                Index: 2,
                IsEnabled: true,
                ItemId: null,
                Conditions:
                [
                    Canon($$"""{ "conditionType": "HandoverItem", "target": ["{{syringeTpl}}"], "value": 1 }"""),
                ]),
        };

        var custGlobalsAfter = new SortedDictionary<MongoId, HideoutCustomisationEntry>
        {
            [custGlobalOwnedId] = custGlobalsBefore[custGlobalOwnedId] with
            {
                SystemName = "Poster_Meds_V2",
                IsEnabled = false,
                Conditions =
                [
                    Canon("""{ "conditionType": "HideoutArea", "areaType": 7, "value": 3 }"""),
                    Canon($$"""{ "conditionType": "HandoverItem", "target": ["{{wireTpl}}"], "value": 5 }"""),
                ],
            },
            [custGlobalUnownedNoDeltaId] = custGlobalsBefore[custGlobalUnownedNoDeltaId] with
            {
                SystemName = "Poster_Wire_V2",
                Index = 9,
                IsEnabled = false,
                Conditions =
                [
                    Canon($$"""{ "conditionType": "HandoverItem", "target": ["{{syringeTpl}}"], "value": 1 }"""),
                    Canon("""{ "conditionType": "HideoutArea", "areaType": 4, "value": 3 }"""),
                ],
            },
            [custGlobalUnownedCondDeltaId] = custGlobalsBefore[custGlobalUnownedCondDeltaId] with
            {
                SystemName = "Statuette_Generic_V2",
                Index = 8,
                IsEnabled = false,
                Conditions =
                [
                    Canon($$"""{ "conditionType": "HandoverItem", "target": ["{{syringeTpl}}"], "value": 3 }"""),
                ],
            },
        };

        var custSlotsBefore = new SortedDictionary<MongoId, HideoutCustomisationSlotEntry>
        {
            [custSlotNoDeltaId] = new(
                custSlotNoDeltaId,
                Type: "posterSlot",
                SystemName: "Slot_A_V1",
                SlotId: "slot_a_1",
                AreaTypeId: 7,
                Index: 0,
                IsEnabled: true,
                Conditions:
                [
                    Canon($$"""{ "conditionType": "HandoverItem", "target": ["{{syringeTpl}}"], "value": 1 }"""),
                    Canon("""{ "conditionType": "HideoutArea", "areaType": 7, "value": 1 }"""),
                ]),
            [custSlotCondDeltaId] = new(
                custSlotCondDeltaId,
                Type: "posterSlot",
                SystemName: "Slot_B_V1",
                SlotId: "slot_b_1",
                AreaTypeId: 7,
                Index: 1,
                IsEnabled: true,
                Conditions:
                [
                    Canon($$"""{ "conditionType": "HandoverItem", "target": ["{{syringeTpl}}"], "value": 1 }"""),
                ]),
        };

        var custSlotsAfter = new SortedDictionary<MongoId, HideoutCustomisationSlotEntry>
        {
            [custSlotNoDeltaId] = new(
                custSlotNoDeltaId,
                Type: "wallSlot",
                SystemName: "Slot_A_V2",
                SlotId: "slot_a_2",
                AreaTypeId: 4,
                Index: 5,
                IsEnabled: false,
                Conditions:
                [
                    Canon($$"""{ "conditionType": "HandoverItem", "target": ["{{syringeTpl}}"], "value": 1 }"""),
                    Canon("""{ "conditionType": "HideoutArea", "areaType": 7, "value": 3 }"""),
                ]),
            [custSlotCondDeltaId] = new(
                custSlotCondDeltaId,
                Type: "wallSlot",
                SystemName: "Slot_B_V2",
                SlotId: "slot_b_2",
                AreaTypeId: 4,
                Index: 6,
                IsEnabled: false,
                Conditions:
                [
                    Canon($$"""{ "conditionType": "HandoverItem", "target": ["{{wireTpl}}"], "value": 1 }"""),
                ]),
        };

        var hideoutBefore = new HideoutSection(
            Settings: fullSettingsBefore,
            Areas: new SortedDictionary<MongoId, HideoutAreaEntry>
            {
                [areaLeakFreeId] = areaLeakFreeBefore,
                [areaContainerAndInScopeBonusImpId] = areaContainerBefore,
            },
            Recipes: recipesBefore,
            ScavRecipes: scavBefore,
            CustomisationGlobals: custGlobalsBefore,
            CustomisationSlots: custSlotsBefore);

        var hideoutAfter = new HideoutSection(
            Settings: fullSettingsAfter,
            Areas: new SortedDictionary<MongoId, HideoutAreaEntry>
            {
                [areaLeakFreeId] = areaLeakFreeAfter,
                [areaContainerAndInScopeBonusImpId] = areaContainerAfter,
            },
            Recipes: recipesAfter,
            ScavRecipes: scavAfter,
            CustomisationGlobals: custGlobalsAfter,
            CustomisationSlots: custSlotsAfter);

        var snapBefore = MakeSnapshot(locales: locales, items: items, hideout: hideoutBefore);
        var snapAfter = MakeSnapshot(locales: locales, items: items, hideout: hideoutAfter);
        var hierarchy = TemplateHierarchy.FromSnapshots(snapBefore, snapAfter);
        var medsFilter = TemplateSubtreeFilter.Create(hierarchy, ["Meds"]);
        var sliced = HideoutDiffEngine.Diff(snapBefore, snapAfter, medsFilter, new DiffNameResolver(snapBefore, snapAfter));

        // 1. Settings: strictly salewaTpl paths, zero gpuBoostRate / generatorSpeedWithoutFuel / wireTpl / capacitorTpl leaks
        Assert.Equal(2, sliced.SettingsChanges.Count);
        Assert.Contains(sliced.SettingsChanges, c => c.Path == $"itemWeights.{salewaTpl}" && c.Kind == JsonChangeKind.Modified);
        Assert.Contains(sliced.SettingsChanges, c => c.Path == "directRecords[0].rate" && c.Kind == JsonChangeKind.Modified);

        // 2. Areas & Stages: areaLeakFreeId suppressed completely; areaContainerAndInScopeBonusImpId reports ONLY Stage.Container + projected bonus/imp deltas!
        var onlyArea = Assert.Single(sliced.ModifiedAreas);
        Assert.Equal(areaContainerAndInScopeBonusImpId, onlyArea.Id);
        Assert.Empty(onlyArea.ScalarChanges);
        var onlyStage = Assert.Single(onlyArea.ModifiedStages);
        var onlyStageScalar = Assert.Single(onlyStage.ScalarChanges);
        Assert.Equal("Container", onlyStageScalar.Field);
        Assert.Equal(junkBoxTpl.Value, onlyStageScalar.Before);
        Assert.Equal(medCaseTpl.Value, onlyStageScalar.After);
        Assert.Equal(1, onlyStage.AddedBonusesCount);
        Assert.Equal(1, onlyStage.RemovedBonusesCount);
        Assert.Equal(1, onlyStage.AddedImprovementsCount);
        Assert.Equal(1, onlyStage.RemovedImprovementsCount);

        // 3. Recipes: owned Salewa & transitioning recipe keep scalars (0 out-of-scope req deltas); unowned Wire omitted; unowned Cap keeps only Meds req delta (0 scalars)
        Assert.Equal(3, sliced.ModifiedRecipes.Count);
        var ownedSalewaMod = Assert.Single(sliced.ModifiedRecipes, r => r.Id == recipeOwnedSalewaId);
        Assert.Equal(2, ownedSalewaMod.ScalarChanges.Count);
        Assert.Contains(ownedSalewaMod.ScalarChanges, s => s.Field == "Count");
        Assert.Contains(ownedSalewaMod.ScalarChanges, s => s.Field == "ProductionTime");
        Assert.Equal(0, ownedSalewaMod.AddedRequirementsCount);
        Assert.Equal(0, ownedSalewaMod.RemovedRequirementsCount);

        var unownedCapMod = Assert.Single(sliced.ModifiedRecipes, r => r.Id == recipeUnownedMedsReqDeltaId);
        Assert.Empty(unownedCapMod.ScalarChanges);
        Assert.Equal(1, unownedCapMod.AddedRequirementsCount);
        Assert.Equal(1, unownedCapMod.RemovedRequirementsCount);

        var transitionMod = Assert.Single(sliced.ModifiedRecipes, r => r.Id == recipeTransitionOutId);
        Assert.Contains(transitionMod.ScalarChanges, s => s.Field == "EndProduct");
        Assert.Contains(transitionMod.ScalarChanges, s => s.Field == "ProductionTime");

        // 4. ScavRecipes: owned retains scalars & filters out wireTpl req delta; one-sided swaps suppress scalars!
        Assert.Equal(3, sliced.ModifiedScavRecipes.Count);
        var scavOwnedMod = Assert.Single(sliced.ModifiedScavRecipes, s => s.Id == scavOwnedId);
        Assert.Equal(2, scavOwnedMod.ScalarChanges.Count);
        Assert.Equal(0, scavOwnedMod.AddedRequirementsCount);
        Assert.Equal(0, scavOwnedMod.RemovedRequirementsCount);

        var scavOutMod = Assert.Single(sliced.ModifiedScavRecipes, s => s.Id == scavSwapOutId);
        Assert.Empty(scavOutMod.ScalarChanges);
        Assert.Equal(0, scavOutMod.AddedRequirementsCount);
        Assert.Equal(1, scavOutMod.RemovedRequirementsCount);

        var scavInMod = Assert.Single(sliced.ModifiedScavRecipes, s => s.Id == scavSwapInId);
        Assert.Empty(scavInMod.ScalarChanges);
        Assert.Equal(1, scavInMod.AddedRequirementsCount);
        Assert.Equal(0, scavInMod.RemovedRequirementsCount);

        // 5 & 6. Customisations: owned Global retains scalars (0 out-of-scope cond deltas); unowned Global & Slot suppress scalars and filter conditions!
        Assert.Equal(3, sliced.ModifiedCustomisations.Count);
        var ownedGlobalMod = Assert.Single(sliced.ModifiedCustomisations, c => c.Id == custGlobalOwnedId);
        Assert.Equal(2, ownedGlobalMod.ScalarChanges.Count);
        Assert.Equal(0, ownedGlobalMod.AddedConditionsCount);
        Assert.Equal(0, ownedGlobalMod.RemovedConditionsCount);

        var unownedGlobalCondMod = Assert.Single(sliced.ModifiedCustomisations, c => c.Id == custGlobalUnownedCondDeltaId);
        Assert.Empty(unownedGlobalCondMod.ScalarChanges);
        Assert.Equal(1, unownedGlobalCondMod.AddedConditionsCount);
        Assert.Equal(1, unownedGlobalCondMod.RemovedConditionsCount);

        var slotCondMod = Assert.Single(sliced.ModifiedCustomisations, c => c.Id == custSlotCondDeltaId);
        Assert.Empty(slotCondMod.ScalarChanges);
        Assert.Equal(0, slotCondMod.AddedConditionsCount);
        Assert.Equal(1, slotCondMod.RemovedConditionsCount);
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
