namespace SptDataDiff.Core.Models;

public sealed record LocationData(
    string MapKey,
    LocationBase Base,
    IReadOnlyDictionary<MongoId, StaticContainerPool> StaticLoot,
    IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, StaticPoolItem>> StaticAmmo,
    LooseLootSummary LooseLoot,
    StaticContainersSummary StaticContainers);

public sealed record LocationBase(
    string BaseId,
    string Id,
    string RawName,
    bool Enabled,
    double? GlobalLootChanceModifier,
    double? GlobalLootChanceModifierPvE,
    IReadOnlyList<MongoId> AccessKeys,
    IReadOnlyList<MongoId> AccessKeysPvE);

public sealed record ItemCountWeight(
    int Count,
    double RelativeProbability);

public sealed record StaticPoolItem(
    double RelativeProbability,
    double Share);

public sealed record StaticContainerPool(
    double ExpectedItemCount,
    double TotalPoolWeight,
    IReadOnlyList<ItemCountWeight> ItemCountDistribution,
    IReadOnlyDictionary<MongoId, StaticPoolItem> ItemsByTpl);

public sealed record CanonicalLootItemNode(
    string SlotId,
    MongoId Tpl,
    int StackCount,
    string? FireMode,
    bool? Folded,
    IReadOnlyList<CanonicalLootItemNode> Children);

public sealed record LooseChildTreeVariant(
    IReadOnlyList<CanonicalLootItemNode> ChildTree,
    int VariantCount);

public sealed record LooseSpawnSummary(
    int SpawnpointCount,
    int AlwaysSpawnCount,
    double TotalRelWeight,
    double ExpectedSpawns,
    double ExpectedUnits,
    double MaxProbability,
    IReadOnlyList<LooseChildTreeVariant> ChildVariants);

public sealed record ForcedSpawnSummary(
    int PointCount,
    int AlwaysSpawnCount,
    double ExpectedSpawns,
    double ExpectedUnits);

public sealed record LooseLootSummary(
    IReadOnlyDictionary<MongoId, LooseSpawnSummary> Spawnpoints,
    IReadOnlyDictionary<MongoId, ForcedSpawnSummary> SpawnpointsForced);

public sealed record StaticWeaponEntry(
    MongoId RootTpl,
    string? FireMode,
    IReadOnlyList<CanonicalLootItemNode> Children);

public sealed record StaticContainerTplSummary(
    int TotalCount,
    int AlwaysSpawnCount,
    double SumProbability);

public sealed record StaticForcedEntry(
    string ContainerId,
    MongoId? ContainerTpl,
    MongoId ItemTpl);

public sealed record StaticContainersSummary(
    IReadOnlyList<StaticWeaponEntry> StaticWeapons,
    IReadOnlyDictionary<MongoId, StaticContainerTplSummary> ContainersByTpl,
    IReadOnlyList<StaticForcedEntry> StaticForced);
