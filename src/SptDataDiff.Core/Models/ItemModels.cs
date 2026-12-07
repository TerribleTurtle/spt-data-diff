using System.Text.Json;

namespace SptDataDiff.Core.Models;

public sealed record GridSummary(
    string Name,
    int CellsH,
    int CellsV,
    int? MaxCount,
    double? MaxWeight);

public sealed record ItemTemplate(
    MongoId Id,
    string Name,
    MongoId? ParentId,
    string Type,
    MongoId? ProtoId,
    int? Width,
    int? Height,
    bool? QuestItem,
    string? RarityPvE,
    int? MaxUses,
    bool? CanSellOnRagfair,
    bool? CanRequireOnRagfair,
    IReadOnlyList<GridSummary> Grids,
    JsonElement Props);

public sealed record CustomizationTemplate(
    MongoId Id,
    string Name,
    MongoId? ParentId,
    string Type,
    MongoId? ProtoId,
    JsonElement Props);

public sealed record HandbookCategory(
    MongoId Id,
    MongoId? ParentId);

public sealed record HandbookItem(
    MongoId Id,
    MongoId ParentId,
    double Price);

public sealed record EconomySection(
    IReadOnlyDictionary<MongoId, HandbookCategory> HandbookCategories,
    IReadOnlyDictionary<MongoId, HandbookItem> HandbookItems,
    IReadOnlyDictionary<MongoId, double> FleaPrices);
