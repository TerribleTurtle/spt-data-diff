using System.Text.Json;

namespace SptDataDiff.Core.Models;

public sealed record WeaponMasteringEntry(
    string Name,
    int Level2,
    int Level3,
    IReadOnlyList<MongoId> Templates);

public sealed record GlobalItemPresetEntry(
    MongoId Id,
    string Name,
    string Type,
    bool ChangeWeaponName,
    MongoId? Encyclopedia,
    MongoId? RootTpl,
    JsonElement CanonicalItems);

public sealed record WeaponScatteringEntry(
    string Name,
    double PriorityScatter1Meter,
    double PriorityScatter10Meter,
    double PriorityScatter100Meter);

public sealed record GlobalsSection(
    JsonElement Config,
    IReadOnlyDictionary<string, WeaponMasteringEntry> Mastering,
    IReadOnlyDictionary<MongoId, GlobalItemPresetEntry> ItemPresets,
    IReadOnlyDictionary<string, JsonElement> BotPresets,
    IReadOnlyDictionary<string, WeaponScatteringEntry> WeaponScatterings,
    IReadOnlyDictionary<string, double> LocationInfection)
{
    private static readonly JsonElement EmptyJsonObject = ParseJson("{}");
    internal static readonly JsonElement EmptyJsonArray = ParseJson("[]");

    public static GlobalsSection Empty { get; } = new(
        Config: EmptyJsonObject,
        Mastering: new SortedDictionary<string, WeaponMasteringEntry>(StringComparer.Ordinal),
        ItemPresets: new SortedDictionary<MongoId, GlobalItemPresetEntry>(),
        BotPresets: new SortedDictionary<string, JsonElement>(StringComparer.Ordinal),
        WeaponScatterings: new SortedDictionary<string, WeaponScatteringEntry>(StringComparer.Ordinal),
        LocationInfection: new SortedDictionary<string, double>(StringComparer.Ordinal));

    private static JsonElement ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
