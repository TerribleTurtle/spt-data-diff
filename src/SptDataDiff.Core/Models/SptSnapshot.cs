using System.Text.Json;

namespace SptDataDiff.Core.Models;

public sealed record HideoutSection
{
    public static HideoutSection Empty { get; } = new();
}

public sealed record GlobalsSection
{
    public static GlobalsSection Empty { get; } = new();
}

public sealed record BotsSection
{
    public static BotsSection Empty { get; } = new();
}

public sealed record SptSnapshot(
    int SchemaVersion,
    IReadOnlyDictionary<string, string> Locales,
    IReadOnlyDictionary<MongoId, ItemTemplate> Items,
    EconomySection Economy,
    IReadOnlyDictionary<string, JsonElement> Configs,
    IReadOnlyDictionary<string, LocationData> Locations,
    IReadOnlyDictionary<MongoId, QuestEntry> Quests,
    IReadOnlyDictionary<MongoId, TraderEntry> Traders,
    HideoutSection Hideout,
    GlobalsSection Globals,
    BotsSection Bots);
