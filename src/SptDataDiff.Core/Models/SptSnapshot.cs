using System.Text.Json;

namespace SptDataDiff.Core.Models;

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
