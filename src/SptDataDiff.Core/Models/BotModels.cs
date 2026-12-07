using System.Text.Json;

namespace SptDataDiff.Core.Models;

public sealed record BotMinMaxRange(
    double Min,
    double Max);

public sealed record BotHealthSummary(
    BotMinMaxRange? Hydration,
    BotMinMaxRange? Energy,
    BotMinMaxRange? Temperature,
    IReadOnlyList<IReadOnlyDictionary<string, BotMinMaxRange>> BodyPartVariants)
{
    public static BotHealthSummary Empty { get; } = new(null, null, null, []);
}

public sealed record BotChancesSummary(
    IReadOnlyDictionary<string, double> Equipment,
    IReadOnlyDictionary<string, double> WeaponMods,
    IReadOnlyDictionary<string, double> EquipmentMods)
{
    public static BotChancesSummary Empty { get; } = new(
        new SortedDictionary<string, double>(StringComparer.Ordinal),
        new SortedDictionary<string, double>(StringComparer.Ordinal),
        new SortedDictionary<string, double>(StringComparer.Ordinal));
}

public sealed record BotInventorySummary(
    IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, double>> Equipment,
    IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, double>> Ammo,
    IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, double>> Items,
    IReadOnlyDictionary<MongoId, IReadOnlyDictionary<string, IReadOnlyList<MongoId>>> Mods)
{
    public static BotInventorySummary Empty { get; } = new(
        new SortedDictionary<string, IReadOnlyDictionary<MongoId, double>>(StringComparer.Ordinal),
        new SortedDictionary<string, IReadOnlyDictionary<MongoId, double>>(StringComparer.Ordinal),
        new SortedDictionary<string, IReadOnlyDictionary<MongoId, double>>(StringComparer.Ordinal),
        new SortedDictionary<MongoId, IReadOnlyDictionary<string, IReadOnlyList<MongoId>>>());
}

public sealed record BotGenerationCategory(
    IReadOnlyDictionary<string, double> Weights,
    IReadOnlyDictionary<MongoId, double> Whitelist,
    double? Min,
    double? Max);

public sealed record BotTypeData(
    string BotType,
    BotHealthSummary Health,
    JsonElement Experience,
    BotChancesSummary Chances,
    BotInventorySummary Inventory,
    IReadOnlyDictionary<string, BotGenerationCategory> Generation,
    IReadOnlyDictionary<string, BotMinMaxRange> Skills);

public sealed record BotsSection(
    JsonElement Core,
    IReadOnlyDictionary<string, BotTypeData> Types)
{
    internal static readonly JsonElement EmptyJsonObject = ParseEmptyObject();

    public static BotsSection Empty { get; } = new(
        Core: EmptyJsonObject,
        Types: new SortedDictionary<string, BotTypeData>(StringComparer.Ordinal));

    private static JsonElement ParseEmptyObject()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }
}
