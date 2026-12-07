namespace SptDataDiff.Core.Models;

public sealed record LocationData(
    string MapKey,
    LocationBase Base,
    IReadOnlyDictionary<MongoId, StaticContainerPool> StaticLoot,
    IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, StaticPoolItem>> StaticAmmo,
    LooseLootSummary LooseLoot,
    StaticContainersSummary StaticContainers,
    IReadOnlyList<BossSpawnEntry> BossSpawns,
    LocationExtractsSummary Extracts);

public sealed record LocationBase(
    string BaseId,
    string Id,
    string RawName,
    bool Enabled,
    bool LockedByQuest,
    bool HiddenWhenLockedByQuest,
    string? HighLevelLocationId,
    bool IsSecret,
    bool Locked,
    bool SafeLocation,
    bool DisabledForScav,
    bool Insurance,
    bool EnableCoop,
    int? EscapeTimeLimit,
    int? EscapeTimeLimitPvE,
    int? EscapeTimeLimitCoop,
    int? BotMax,
    int? BotMaxPvE,
    int? RequiredPlayerLevelMin,
    int? RequiredPlayerLevelMax,
    double? GlobalLootChanceModifier,
    double? GlobalLootChanceModifierPvE,
    double? GlobalContainerChanceModifier,
    bool ForceOfflineRaidInPvE,
    bool ForceOnlineRaidInPvE,
    bool SavageForceOfflineRaidInPvE,
    bool SavageForceOnlineRaidInPvE,
    IReadOnlyList<MongoId> AccessKeys,
    IReadOnlyList<MongoId> AccessKeysPvE,
    IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, int>> AccessRequirements);

public sealed record BossSupportEntry(
    string BossEscortType,
    IReadOnlyList<string> BossEscortDifficult,
    string BossEscortAmount)
{
    public bool Equals(BossSupportEntry? other) =>
        other is not null
        && string.Equals(BossEscortType, other.BossEscortType, StringComparison.Ordinal)
        && string.Equals(BossEscortAmount, other.BossEscortAmount, StringComparison.Ordinal)
        && BossEscortDifficult.SequenceEqual(other.BossEscortDifficult, StringComparer.Ordinal);

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(BossEscortType, StringComparer.Ordinal);
        hc.Add(BossEscortAmount, StringComparer.Ordinal);
        hc.Add(BossEscortDifficult.Count);
        for (var i = 0; i < BossEscortDifficult.Count; i++)
        {
            hc.Add(BossEscortDifficult[i], StringComparer.Ordinal);
        }

        return hc.ToHashCode();
    }
}

public sealed record BossSpawnEntry(
    string BossName,
    double BossChance,
    string BossDifficult,
    string BossEscortType,
    string BossEscortDifficult,
    string BossEscortAmount,
    string BossZone,
    double Time,
    double Delay,
    bool ForceSpawn,
    bool IgnoreMaxBots,
    bool RandomTimeSpawn,
    bool DependKarma,
    bool DependKarmaPvE,
    string TriggerId,
    string TriggerName,
    IReadOnlyList<string> SpawnModes,
    IReadOnlyList<BossSupportEntry> Supports)
{
    public bool Equals(BossSpawnEntry? other) =>
        other is not null
        && string.Equals(BossName, other.BossName, StringComparison.Ordinal)
        && BossChance.Equals(other.BossChance)
        && string.Equals(BossDifficult, other.BossDifficult, StringComparison.Ordinal)
        && string.Equals(BossEscortType, other.BossEscortType, StringComparison.Ordinal)
        && string.Equals(BossEscortDifficult, other.BossEscortDifficult, StringComparison.Ordinal)
        && string.Equals(BossEscortAmount, other.BossEscortAmount, StringComparison.Ordinal)
        && string.Equals(BossZone, other.BossZone, StringComparison.Ordinal)
        && Time.Equals(other.Time)
        && Delay.Equals(other.Delay)
        && ForceSpawn == other.ForceSpawn
        && IgnoreMaxBots == other.IgnoreMaxBots
        && RandomTimeSpawn == other.RandomTimeSpawn
        && DependKarma == other.DependKarma
        && DependKarmaPvE == other.DependKarmaPvE
        && string.Equals(TriggerId, other.TriggerId, StringComparison.Ordinal)
        && string.Equals(TriggerName, other.TriggerName, StringComparison.Ordinal)
        && SpawnModes.SequenceEqual(other.SpawnModes, StringComparer.Ordinal)
        && Supports.SequenceEqual(other.Supports);

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(BossName, StringComparer.Ordinal);
        hc.Add(BossChance);
        hc.Add(BossDifficult, StringComparer.Ordinal);
        hc.Add(BossEscortType, StringComparer.Ordinal);
        hc.Add(BossEscortDifficult, StringComparer.Ordinal);
        hc.Add(BossEscortAmount, StringComparer.Ordinal);
        hc.Add(BossZone, StringComparer.Ordinal);
        hc.Add(Time);
        hc.Add(Delay);
        hc.Add(ForceSpawn);
        hc.Add(IgnoreMaxBots);
        hc.Add(RandomTimeSpawn);
        hc.Add(DependKarma);
        hc.Add(DependKarmaPvE);
        hc.Add(TriggerId, StringComparer.Ordinal);
        hc.Add(TriggerName, StringComparer.Ordinal);
        hc.Add(SpawnModes.Count);
        for (var i = 0; i < SpawnModes.Count; i++)
        {
            hc.Add(SpawnModes[i], StringComparer.Ordinal);
        }

        hc.Add(Supports.Count);
        for (var i = 0; i < Supports.Count; i++)
        {
            hc.Add(Supports[i]);
        }

        return hc.ToHashCode();
    }
}

public sealed record LocationExitEntry(
    string Name,
    string? Side,
    string? SptName,
    string EntryPoints,
    double Chance,
    double? ChancePvE,
    double MinTime,
    double? MinTimePvE,
    double MaxTime,
    double? MaxTimePvE,
    int PlayersCount,
    int? PlayersCountPvE,
    double ExfiltrationTime,
    double? ExfiltrationTimePvE,
    string ExfiltrationType,
    string PassageRequirement,
    string RequirementTip,
    MongoId? RequiredItemId,
    int Count,
    int? CountPvE,
    string? RequiredSlot,
    bool EventAvailable);

public sealed record SecretExitEntry(
    string Name,
    MongoId? ItemId,
    bool EligibleForPmc,
    bool EligibleForScav,
    double ExfiltrationTime,
    double? ExfiltrationTimePvE,
    bool EventAvailable);

public sealed record LocationExtractsSummary(
    IReadOnlyList<LocationExitEntry> Exits,
    IReadOnlyList<SecretExitEntry> SecretExits,
    IReadOnlyList<LocationExitEntry> AllExtracts)
{
    public static LocationExtractsSummary Empty { get; } = new([], [], []);
}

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
