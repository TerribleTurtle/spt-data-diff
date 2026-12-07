using System.Text.Json;

namespace SptDataDiff.Core.Models;

public sealed record HideoutBonus(
    string Type,
    double? Value,
    bool Passive,
    bool Production,
    bool Visible,
    string? SkillType,
    string? Icon,
    MongoId? TemplateId,
    IReadOnlyList<MongoId> Filter);

public sealed record HideoutImprovement(
    double ImprovementTime,
    IReadOnlyList<JsonElement> Requirements,
    IReadOnlyList<HideoutBonus> Bonuses);

public sealed record HideoutStage(
    double ConstructionTime,
    int Slots,
    bool AutoUpgrade,
    bool DisplayInterface,
    MongoId? Container,
    string? GlobalCounterId,
    IReadOnlyList<JsonElement> Requirements,
    IReadOnlyList<HideoutBonus> Bonuses,
    IReadOnlyList<HideoutImprovement> Improvements);

public sealed record HideoutAreaEntry(
    MongoId Id,
    int Type,
    bool Enabled,
    bool NeedsFuel,
    bool TakeFromSlotLocked,
    bool CraftGivesExp,
    bool DisplayLevel,
    bool EnableAreaRequirements,
    MongoId? ParentArea,
    IReadOnlyList<JsonElement> Requirements,
    IReadOnlyDictionary<string, HideoutStage> Stages);

public sealed record HideoutRecipeEntry(
    MongoId Id,
    int AreaType,
    MongoId EndProduct,
    int Count,
    double ProductionTime,
    int ProductionLimitCount,
    bool Continuous,
    bool Locked,
    bool NeedFuelForAllProductionTime,
    bool IsEncoded,
    bool IsCodeProduction,
    IReadOnlyList<JsonElement> Requirements);

public sealed record ScavRecipeProductRange(
    int Min,
    int Max);

public sealed record HideoutScavRecipeEntry(
    MongoId Id,
    double ProductionTime,
    IReadOnlyList<JsonElement> Requirements,
    IReadOnlyDictionary<string, ScavRecipeProductRange> EndProducts);

public sealed record HideoutCustomisationEntry(
    MongoId Id,
    string Type,
    string SystemName,
    int Index,
    bool IsEnabled,
    MongoId? ItemId,
    IReadOnlyList<JsonElement> Conditions);

public sealed record HideoutCustomisationSlotEntry(
    MongoId Id,
    string Type,
    string SystemName,
    string SlotId,
    int AreaTypeId,
    int Index,
    bool IsEnabled,
    IReadOnlyList<JsonElement> Conditions);

public sealed record HideoutSection(
    JsonElement Settings,
    IReadOnlyDictionary<MongoId, HideoutAreaEntry> Areas,
    IReadOnlyDictionary<MongoId, HideoutRecipeEntry> Recipes,
    IReadOnlyDictionary<MongoId, HideoutScavRecipeEntry> ScavRecipes,
    IReadOnlyDictionary<MongoId, HideoutCustomisationEntry> CustomisationGlobals,
    IReadOnlyDictionary<MongoId, HideoutCustomisationSlotEntry> CustomisationSlots)
{
    private static readonly JsonElement EmptyJsonObject = ParseEmptyObject();

    public static HideoutSection Empty { get; } = new(
        Settings: EmptyJsonObject,
        Areas: new SortedDictionary<MongoId, HideoutAreaEntry>(),
        Recipes: new SortedDictionary<MongoId, HideoutRecipeEntry>(),
        ScavRecipes: new SortedDictionary<MongoId, HideoutScavRecipeEntry>(),
        CustomisationGlobals: new SortedDictionary<MongoId, HideoutCustomisationEntry>(),
        CustomisationSlots: new SortedDictionary<MongoId, HideoutCustomisationSlotEntry>());

    private static JsonElement ParseEmptyObject()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }
}
