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
    BotsSection Bots,
    IReadOnlyDictionary<MongoId, CustomizationTemplate>? Customization = null)
{
    private static readonly IReadOnlyDictionary<MongoId, CustomizationTemplate> EmptyCustomization =
        new SortedDictionary<MongoId, CustomizationTemplate>();

    public IReadOnlyDictionary<MongoId, CustomizationTemplate> Customization { get; init; } =
        Customization ?? EmptyCustomization;
}
