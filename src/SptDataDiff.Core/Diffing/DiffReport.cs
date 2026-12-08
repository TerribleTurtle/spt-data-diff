using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SptDataDiff.Core.Impact;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

public sealed record DiffReport(
    int SchemaVersion,
    IReadOnlyList<string> ParentFilters,
    IReadOnlyList<string> UnresolvedParentFilters,
    ItemsDiffSection? Items,
    EconomyDiffSection? Economy,
    ConfigsDiffSection? Configs,
    LocationsDiffSection? Locations,
    QuestsDiffSection? Quests,
    TradersDiffSection? Traders,
    HideoutDiffSection? Hideout,
    GlobalsDiffSection? Globals,
    BotsDiffSection? Bots,
    ImpactReport? Impact)
{
    [JsonIgnore]
    public bool HasSectionChanges =>
        (Items?.HasChanges ?? false)
        || (Economy?.HasChanges ?? false)
        || (Configs?.HasChanges ?? false)
        || (Locations?.HasChanges ?? false)
        || (Quests?.HasChanges ?? false)
        || (Traders?.HasChanges ?? false)
        || (Hideout?.HasChanges ?? false)
        || (Globals?.HasChanges ?? false)
        || (Bots?.HasChanges ?? false);

    [JsonIgnore]
    public bool HasActionableAlerts => Impact?.HasAlerts ?? false;

    [JsonIgnore]
    public bool HasChangesOrAlerts => HasSectionChanges || HasActionableAlerts;

    [JsonIgnore]
    public DiffNameResolver? NameResolver { get; init; }

    public bool HasAlertsAtOrAbove(AlertFailThreshold threshold)
    {
        if (threshold is not (AlertFailThreshold.Action or AlertFailThreshold.Review or AlertFailThreshold.Any))
        {
            throw new ArgumentOutOfRangeException(nameof(threshold), threshold, "Unsupported alert fail threshold.");
        }

        if (Impact is not { Alerts.Count: > 0 } impact)
        {
            return false;
        }

        if (threshold == AlertFailThreshold.Any)
        {
            return true;
        }

        foreach (var alert in impact.Alerts)
        {
            var matches = threshold switch
            {
                AlertFailThreshold.Action => alert.Kind is ImpactAlertKind.Removed
                    or ImpactAlertKind.BrokenId
                    or ImpactAlertKind.Reparented,
                AlertFailThreshold.Review => alert.Kind is ImpactAlertKind.Removed
                    or ImpactAlertKind.BrokenId
                    or ImpactAlertKind.Reparented
                    or ImpactAlertKind.Modified,
                _ => true,
            };

            if (matches)
            {
                return true;
            }
        }

        return false;
    }
}

public enum AlertFailThreshold
{
    Action,
    Review,
    Any,
}

[JsonConverter(typeof(JsonStringEnumConverter<JsonChangeKind>))]
public enum JsonChangeKind
{
    Added,
    Removed,
    Modified,
    SetChanged,
    MultisetChanged,
}

public sealed record MultisetCountDelta(
    string Element,
    int BeforeCount,
    int AfterCount);

public sealed record JsonValueChange(
    string Path,
    JsonChangeKind Kind,
    JsonElement? BeforeValue = null,
    JsonElement? AfterValue = null,
    IReadOnlyList<MongoId>? SetAdded = null,
    IReadOnlyList<MongoId>? SetRemoved = null,
    IReadOnlyList<MultisetCountDelta>? MultisetDeltas = null);

public sealed record ScalarFieldChange(
    string Field,
    string? Before,
    string? After);

// --- 1. Items ---

public sealed record ItemSummaryEntry(
    MongoId Id,
    string Name,
    string DisplayName,
    string ShortName,
    string Type,
    MongoId? ParentId,
    string? ParentDisplayName);

public sealed record ItemModification(
    MongoId Id,
    string Name,
    string DisplayName,
    string ShortName,
    string Type,
    IReadOnlyList<ScalarFieldChange> SpineChanges,
    IReadOnlyList<JsonValueChange> PropsChanges);

public sealed record ItemReparentingGroup(
    MongoId? BeforeParentId,
    string? BeforeParentDisplayName,
    MongoId? AfterParentId,
    string? AfterParentDisplayName,
    int ItemCount,
    IReadOnlyList<MongoId> ItemIds);

public sealed record BulkPropertyRollup(
    string Path,
    JsonChangeKind Kind,
    int ItemCount,
    JsonElement? BeforeValue = null,
    JsonElement? AfterValue = null,
    IReadOnlyList<MongoId>? SetAdded = null,
    IReadOnlyList<MongoId>? SetRemoved = null,
    IReadOnlyList<MultisetCountDelta>? MultisetDeltas = null);

public sealed record ItemsDiffSection(
    IReadOnlyList<ItemSummaryEntry> Added,
    IReadOnlyList<ItemSummaryEntry> Removed,
    IReadOnlyList<ItemModification> Modified,
    IReadOnlyList<ItemReparentingGroup>? Reparentings = null,
    IReadOnlyList<BulkPropertyRollup>? BulkPropertyRollups = null)
{
    public IReadOnlyList<ItemReparentingGroup> Reparentings { get; init; } = Reparentings ?? [];

    public IReadOnlyList<BulkPropertyRollup> BulkPropertyRollups { get; init; } = BulkPropertyRollups ?? [];

    [JsonIgnore]
    public bool HasChanges =>
        Added.Count > 0
        || Removed.Count > 0
        || Modified.Count > 0
        || Reparentings.Count > 0
        || BulkPropertyRollups.Count > 0;
}

// --- 2. Economy ---

public sealed record HandbookCategoryEntry(
    MongoId Id,
    string DisplayName,
    MongoId? ParentId,
    string? ParentDisplayName);

public sealed record HandbookCategoryModification(
    MongoId Id,
    string DisplayName,
    MongoId? BeforeParentId,
    string? BeforeParentDisplayName,
    MongoId? AfterParentId,
    string? AfterParentDisplayName);

public sealed record PriceDelta(
    double Before,
    double After,
    double AbsoluteDelta,
    double? PercentDelta);

public sealed record HandbookItemEntry(
    MongoId Id,
    string DisplayName,
    MongoId CategoryId,
    string CategoryDisplayName,
    double Price);

public sealed record HandbookItemModification(
    MongoId Id,
    string DisplayName,
    HandbookCategoryModification? CategoryMove,
    PriceDelta? PriceChange);

public sealed record FleaPriceEntry(
    MongoId Id,
    string DisplayName,
    double Price);

public sealed record FleaPriceModification(
    MongoId Id,
    string DisplayName,
    PriceDelta PriceChange);

public sealed record EconomyDiffSection(
    IReadOnlyList<HandbookCategoryEntry> AddedCategories,
    IReadOnlyList<HandbookCategoryEntry> RemovedCategories,
    IReadOnlyList<HandbookCategoryModification> ModifiedCategories,
    IReadOnlyList<HandbookItemEntry> AddedHandbookItems,
    IReadOnlyList<HandbookItemEntry> RemovedHandbookItems,
    IReadOnlyList<HandbookItemModification> ModifiedHandbookItems,
    IReadOnlyList<FleaPriceEntry> AddedFleaPrices,
    IReadOnlyList<FleaPriceEntry> RemovedFleaPrices,
    IReadOnlyList<FleaPriceModification> ModifiedFleaPrices)
{
    [JsonIgnore]
    public bool HasChanges =>
        AddedCategories.Count > 0
        || RemovedCategories.Count > 0
        || ModifiedCategories.Count > 0
        || AddedHandbookItems.Count > 0
        || RemovedHandbookItems.Count > 0
        || ModifiedHandbookItems.Count > 0
        || AddedFleaPrices.Count > 0
        || RemovedFleaPrices.Count > 0
        || ModifiedFleaPrices.Count > 0;
}

// --- 3. Configs ---

public sealed record ConfigFileDiff(
    string FileName,
    IReadOnlyList<JsonValueChange> Changes);

public sealed record ConfigsDiffSection(
    IReadOnlyList<string> AddedFiles,
    IReadOnlyList<string> RemovedFiles,
    IReadOnlyList<ConfigFileDiff> ModifiedFiles)
{
    [JsonIgnore]
    public bool HasChanges => AddedFiles.Count > 0 || RemovedFiles.Count > 0 || ModifiedFiles.Count > 0;
}

// --- 4. Locations ---

public sealed record MongoIdSetDiff(
    IReadOnlyList<MongoId> Added,
    IReadOnlyList<MongoId> Removed)
{
    [JsonIgnore]
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0;
}

public sealed record LocationSummaryEntry(
    string MapKey,
    string DisplayName,
    bool Enabled);

public sealed record AccessRequirementItemEntry(
    MongoId ItemId,
    string DisplayName,
    int Count);

public sealed record AccessRequirementItemModification(
    MongoId ItemId,
    string DisplayName,
    int BeforeCount,
    int AfterCount);

public sealed record AccessRequirementModeDiff(
    string Mode,
    IReadOnlyList<AccessRequirementItemEntry> Added,
    IReadOnlyList<AccessRequirementItemEntry> Removed,
    IReadOnlyList<AccessRequirementItemModification> Modified)
{
    [JsonIgnore]
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0 || Modified.Count > 0;
}

public sealed record LocationBaseDiff(
    IReadOnlyList<ScalarFieldChange> ScalarChanges,
    MongoIdSetDiff AccessKeys,
    MongoIdSetDiff AccessKeysPvE,
    IReadOnlyList<AccessRequirementModeDiff> AccessRequirements)
{
    [JsonIgnore]
    public bool HasChanges =>
        ScalarChanges.Count > 0
        || AccessKeys.HasChanges
        || AccessKeysPvE.HasChanges
        || AccessRequirements.Count > 0;
}

public sealed record StaticPoolItemEntry(
    MongoId ItemId,
    string DisplayName,
    double RelativeProbability,
    double Share,
    double? ExpectedPerContainer);

public sealed record StaticPoolItemModification(
    MongoId ItemId,
    string DisplayName,
    StaticPoolItem Before,
    StaticPoolItem After,
    double? BeforeExpectedPerContainer,
    double? AfterExpectedPerContainer);

public sealed record StaticContainerPoolEntry(
    MongoId ContainerId,
    string ContainerDisplayName,
    double ExpectedItemCount,
    double TotalPoolWeight,
    IReadOnlyList<StaticPoolItemEntry> Items);

public sealed record StaticContainerPoolModification(
    MongoId ContainerId,
    string ContainerDisplayName,
    double BeforeExpectedItemCount,
    double AfterExpectedItemCount,
    double BeforeTotalPoolWeight,
    double AfterTotalPoolWeight,
    bool DistributionChanged,
    IReadOnlyList<StaticPoolItemEntry> AddedItems,
    IReadOnlyList<StaticPoolItemEntry> RemovedItems,
    IReadOnlyList<StaticPoolItemModification> ModifiedItems)
{
    [JsonIgnore]
    public bool HasChanges =>
        DistributionChanged
        || AddedItems.Count > 0
        || RemovedItems.Count > 0
        || ModifiedItems.Count > 0;
}

public sealed record StaticLootDiff(
    IReadOnlyList<StaticContainerPoolEntry> AddedContainers,
    IReadOnlyList<StaticContainerPoolEntry> RemovedContainers,
    IReadOnlyList<StaticContainerPoolModification> ModifiedContainers)
{
    [JsonIgnore]
    public bool HasChanges =>
        AddedContainers.Count > 0 || RemovedContainers.Count > 0 || ModifiedContainers.Count > 0;
}

public sealed record StaticAmmoCaliberEntry(
    string Caliber,
    IReadOnlyList<StaticPoolItemEntry> Items);

public sealed record StaticAmmoCaliberModification(
    string Caliber,
    IReadOnlyList<StaticPoolItemEntry> AddedItems,
    IReadOnlyList<StaticPoolItemEntry> RemovedItems,
    IReadOnlyList<StaticPoolItemModification> ModifiedItems)
{
    [JsonIgnore]
    public bool HasChanges => AddedItems.Count > 0 || RemovedItems.Count > 0 || ModifiedItems.Count > 0;
}

public sealed record StaticAmmoDiff(
    IReadOnlyList<StaticAmmoCaliberEntry> AddedCalibers,
    IReadOnlyList<StaticAmmoCaliberEntry> RemovedCalibers,
    IReadOnlyList<StaticAmmoCaliberModification> ModifiedCalibers)
{
    [JsonIgnore]
    public bool HasChanges =>
        AddedCalibers.Count > 0 || RemovedCalibers.Count > 0 || ModifiedCalibers.Count > 0;
}

public sealed record LooseSpawnEntry(
    MongoId ItemId,
    string DisplayName,
    LooseSpawnSummary Summary);

public sealed record LooseSpawnModification(
    MongoId ItemId,
    string DisplayName,
    LooseSpawnSummary Before,
    LooseSpawnSummary After);

public sealed record ForcedSpawnEntry(
    MongoId ItemId,
    string DisplayName,
    ForcedSpawnSummary Summary);

public sealed record ForcedSpawnModification(
    MongoId ItemId,
    string DisplayName,
    ForcedSpawnSummary Before,
    ForcedSpawnSummary After);

public sealed record LooseLootDiff(
    IReadOnlyList<LooseSpawnEntry> AddedSpawnpoints,
    IReadOnlyList<LooseSpawnEntry> RemovedSpawnpoints,
    IReadOnlyList<LooseSpawnModification> ModifiedSpawnpoints,
    IReadOnlyList<ForcedSpawnEntry> AddedForced,
    IReadOnlyList<ForcedSpawnEntry> RemovedForced,
    IReadOnlyList<ForcedSpawnModification> ModifiedForced)
{
    [JsonIgnore]
    public bool HasChanges =>
        AddedSpawnpoints.Count > 0
        || RemovedSpawnpoints.Count > 0
        || ModifiedSpawnpoints.Count > 0
        || AddedForced.Count > 0
        || RemovedForced.Count > 0
        || ModifiedForced.Count > 0;
}

public sealed record StaticWeaponCountDelta(
    StaticWeaponEntry Weapon,
    string DisplayName,
    int BeforeCount,
    int AfterCount);

public sealed record StaticContainerCountEntry(
    MongoId ContainerId,
    string DisplayName,
    StaticContainerTplSummary Summary);

public sealed record StaticContainerCountModification(
    MongoId ContainerId,
    string DisplayName,
    StaticContainerTplSummary Before,
    StaticContainerTplSummary After);

public sealed record StaticForcedCountDelta(
    StaticForcedEntry Forced,
    string ItemDisplayName,
    string? ContainerDisplayName,
    int BeforeCount,
    int AfterCount);

public sealed record StaticContainersDiff(
    IReadOnlyList<StaticWeaponCountDelta> WeaponDeltas,
    IReadOnlyList<StaticContainerCountEntry> AddedContainers,
    IReadOnlyList<StaticContainerCountEntry> RemovedContainers,
    IReadOnlyList<StaticContainerCountModification> ModifiedContainers,
    IReadOnlyList<StaticForcedCountDelta> ForcedDeltas)
{
    [JsonIgnore]
    public bool HasChanges =>
        WeaponDeltas.Count > 0
        || AddedContainers.Count > 0
        || RemovedContainers.Count > 0
        || ModifiedContainers.Count > 0
        || ForcedDeltas.Count > 0;
}

public sealed record BossSpawnModification(
    BossSpawnEntry Before,
    BossSpawnEntry After);

public sealed record BossSpawnsDiff(
    IReadOnlyList<BossSpawnEntry> Added,
    IReadOnlyList<BossSpawnEntry> Removed,
    IReadOnlyList<BossSpawnModification> Modified)
{
    [JsonIgnore]
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0 || Modified.Count > 0;
}

public sealed record LocationExitDiffEntry(
    LocationExitEntry Exit,
    string? RequiredItemDisplayName);

public sealed record LocationExitModification(
    LocationExitEntry Before,
    LocationExitEntry After,
    string? BeforeRequiredItemDisplayName,
    string? AfterRequiredItemDisplayName);

public sealed record LocationExitListDiff(
    IReadOnlyList<LocationExitDiffEntry> Added,
    IReadOnlyList<LocationExitDiffEntry> Removed,
    IReadOnlyList<LocationExitModification> Modified)
{
    [JsonIgnore]
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0 || Modified.Count > 0;
}

public sealed record SecretExitDiffEntry(
    SecretExitEntry Exit,
    string? ItemDisplayName);

public sealed record SecretExitModification(
    SecretExitEntry Before,
    SecretExitEntry After,
    string? BeforeItemDisplayName,
    string? AfterItemDisplayName);

public sealed record SecretExitListDiff(
    IReadOnlyList<SecretExitDiffEntry> Added,
    IReadOnlyList<SecretExitDiffEntry> Removed,
    IReadOnlyList<SecretExitModification> Modified)
{
    [JsonIgnore]
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0 || Modified.Count > 0;
}

public sealed record LocationExtractsDiff(
    LocationExitListDiff Exits,
    SecretExitListDiff SecretExits,
    LocationExitListDiff AllExtracts)
{
    [JsonIgnore]
    public bool HasChanges => Exits.HasChanges || SecretExits.HasChanges || AllExtracts.HasChanges;
}

public sealed record LocationModification(
    string MapKey,
    string DisplayName,
    LocationBaseDiff? Base,
    StaticLootDiff? StaticLoot,
    StaticAmmoDiff? StaticAmmo,
    LooseLootDiff? LooseLoot,
    StaticContainersDiff? StaticContainers,
    BossSpawnsDiff? BossSpawns = null,
    LocationExtractsDiff? Extracts = null)
{
    [JsonIgnore]
    public bool HasChanges =>
        (Base?.HasChanges ?? false)
        || (StaticLoot?.HasChanges ?? false)
        || (StaticAmmo?.HasChanges ?? false)
        || (LooseLoot?.HasChanges ?? false)
        || (StaticContainers?.HasChanges ?? false)
        || (BossSpawns?.HasChanges ?? false)
        || (Extracts?.HasChanges ?? false);
}

public sealed record LocationsDiffSection(
    IReadOnlyList<LocationSummaryEntry> AddedMaps,
    IReadOnlyList<LocationSummaryEntry> RemovedMaps,
    IReadOnlyList<LocationModification> ModifiedMaps)
{
    [JsonIgnore]
    public bool HasChanges => AddedMaps.Count > 0 || RemovedMaps.Count > 0 || ModifiedMaps.Count > 0;
}

// --- 5. Quests ---

public sealed record QuestSummaryEntry(
    MongoId Id,
    string DisplayName,
    MongoId TraderId,
    string TraderDisplayName,
    string LocationDisplayName,
    string Type,
    bool IsStoryQuest = false,
    MongoId? StoryChapterId = null,
    string? StoryChapterDisplayName = null);

public sealed record QuestConditionModification(
    string ConditionId,
    QuestCondition Before,
    QuestCondition After);

public sealed record QuestConditionStageDiff(
    IReadOnlyList<QuestCondition> Added,
    IReadOnlyList<QuestCondition> Removed,
    IReadOnlyList<QuestConditionModification> Modified)
{
    [JsonIgnore]
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0 || Modified.Count > 0;
}

public sealed record QuestRewardCountDelta(
    QuestReward Reward,
    int BeforeCount,
    int AfterCount);

public sealed record QuestRewardModification(
    QuestReward Before,
    QuestReward After);

public sealed record QuestRewardStageDiff(
    IReadOnlyList<QuestRewardCountDelta> AddedOrIncreased,
    IReadOnlyList<QuestRewardCountDelta> RemovedOrDecreased,
    IReadOnlyList<QuestRewardModification> Modified)
{
    [JsonIgnore]
    public bool HasChanges =>
        AddedOrIncreased.Count > 0 || RemovedOrDecreased.Count > 0 || Modified.Count > 0;
}

public sealed record QuestModification(
    MongoId Id,
    string DisplayName,
    MongoId TraderId,
    string TraderDisplayName,
    IReadOnlyList<ScalarFieldChange> ScalarChanges,
    QuestConditionStageDiff AvailableForStart,
    QuestConditionStageDiff AvailableForFinish,
    QuestConditionStageDiff FailConditions,
    QuestConditionStageDiff AutoStart,
    QuestRewardStageDiff StartedRewards,
    QuestRewardStageDiff SuccessRewards,
    QuestRewardStageDiff FailRewards)
{
    [JsonIgnore]
    public bool HasChanges =>
        ScalarChanges.Count > 0
        || AvailableForStart.HasChanges
        || AvailableForFinish.HasChanges
        || FailConditions.HasChanges
        || AutoStart.HasChanges
        || StartedRewards.HasChanges
        || SuccessRewards.HasChanges
        || FailRewards.HasChanges;
}

public sealed record QuestsDiffSection(
    IReadOnlyList<QuestSummaryEntry> Added,
    IReadOnlyList<QuestSummaryEntry> Removed,
    IReadOnlyList<QuestModification> Modified)
{
    [JsonIgnore]
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0 || Modified.Count > 0;
}

// --- 6. Traders ---

public sealed record TraderSummaryEntry(
    MongoId Id,
    string DisplayName,
    string Currency);

public sealed record TraderBaseDiff(
    IReadOnlyList<ScalarFieldChange> ScalarChanges,
    MongoIdSetDiff ItemsBuyCategory,
    MongoIdSetDiff ItemsBuyIdList,
    MongoIdSetDiff ItemsBuyProhibitedCategory,
    MongoIdSetDiff ItemsBuyProhibitedIdList,
    IReadOnlyList<ScalarFieldChange> LoyaltyChanges,
    IReadOnlyList<ScalarFieldChange> InsuranceChanges,
    MongoIdSetDiff InsuranceExcludedCategory,
    IReadOnlyList<ScalarFieldChange> RepairChanges,
    MongoIdSetDiff RepairExcludedCategory,
    MongoIdSetDiff RepairExcludedIdList)
{
    [JsonIgnore]
    public bool HasChanges =>
        ScalarChanges.Count > 0
        || ItemsBuyCategory.HasChanges
        || ItemsBuyIdList.HasChanges
        || ItemsBuyProhibitedCategory.HasChanges
        || ItemsBuyProhibitedIdList.HasChanges
        || LoyaltyChanges.Count > 0
        || InsuranceChanges.Count > 0
        || InsuranceExcludedCategory.HasChanges
        || RepairChanges.Count > 0
        || RepairExcludedCategory.HasChanges
        || RepairExcludedIdList.HasChanges;
}

public sealed record TraderOfferCountDelta(
    TraderOffer Offer,
    string DisplayName,
    int BeforeCount,
    int AfterCount);

public sealed record TraderOfferModification(
    MongoId RootTpl,
    string DisplayName,
    TraderOffer Before,
    TraderOffer After);

public sealed record TraderOffersDiff(
    IReadOnlyList<TraderOfferCountDelta> Added,
    IReadOnlyList<TraderOfferCountDelta> Removed,
    IReadOnlyList<TraderOfferModification> Modified)
{
    [JsonIgnore]
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0 || Modified.Count > 0;
}

public sealed record TraderSuitEntry(
    TraderSuit Suit,
    string DisplayName);

public sealed record TraderSuitModification(
    MongoId SuiteId,
    string DisplayName,
    TraderSuit Before,
    TraderSuit After);

public sealed record TraderSuitsDiff(
    IReadOnlyList<TraderSuitEntry> Added,
    IReadOnlyList<TraderSuitEntry> Removed,
    IReadOnlyList<TraderSuitModification> Modified)
{
    [JsonIgnore]
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0 || Modified.Count > 0;
}

public sealed record TraderServiceModification(
    string ServiceType,
    TraderService Before,
    TraderService After);

public sealed record TraderServicesDiff(
    IReadOnlyList<TraderService> Added,
    IReadOnlyList<TraderService> Removed,
    IReadOnlyList<TraderServiceModification> Modified)
{
    [JsonIgnore]
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0 || Modified.Count > 0;
}

public sealed record TraderModification(
    MongoId Id,
    string DisplayName,
    TraderBaseDiff? Base,
    TraderOffersDiff? Offers,
    TraderSuitsDiff? Suits,
    TraderServicesDiff? Services)
{
    [JsonIgnore]
    public bool HasChanges =>
        (Base?.HasChanges ?? false)
        || (Offers?.HasChanges ?? false)
        || (Suits?.HasChanges ?? false)
        || (Services?.HasChanges ?? false);
}

public sealed record TradersDiffSection(
    IReadOnlyList<TraderSummaryEntry> Added,
    IReadOnlyList<TraderSummaryEntry> Removed,
    IReadOnlyList<TraderModification> Modified)
{
    [JsonIgnore]
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0 || Modified.Count > 0;
}

// --- 7. Hideout ---

public sealed record HideoutAreaSummaryEntry(
    MongoId Id,
    int AreaType,
    string DisplayName,
    bool Enabled,
    int StageCount);

public sealed record HideoutStageModification(
    string StageKey,
    IReadOnlyList<ScalarFieldChange> ScalarChanges,
    int AddedRequirementsCount,
    int RemovedRequirementsCount,
    int AddedBonusesCount,
    int RemovedBonusesCount,
    int AddedImprovementsCount,
    int RemovedImprovementsCount)
{
    [JsonIgnore]
    public bool HasChanges =>
        ScalarChanges.Count > 0
        || AddedRequirementsCount > 0
        || RemovedRequirementsCount > 0
        || AddedBonusesCount > 0
        || RemovedBonusesCount > 0
        || AddedImprovementsCount > 0
        || RemovedImprovementsCount > 0;
}

public sealed record HideoutAreaModification(
    MongoId Id,
    int AreaType,
    string DisplayName,
    IReadOnlyList<ScalarFieldChange> ScalarChanges,
    int AddedRequirementsCount,
    int RemovedRequirementsCount,
    IReadOnlyList<string> AddedStages,
    IReadOnlyList<string> RemovedStages,
    IReadOnlyList<HideoutStageModification> ModifiedStages)
{
    [JsonIgnore]
    public bool HasChanges =>
        ScalarChanges.Count > 0
        || AddedRequirementsCount > 0
        || RemovedRequirementsCount > 0
        || AddedStages.Count > 0
        || RemovedStages.Count > 0
        || ModifiedStages.Count > 0;
}

public sealed record HideoutRecipeSummaryEntry(
    MongoId Id,
    int AreaType,
    string AreaDisplayName,
    MongoId EndProduct,
    string EndProductDisplayName,
    int Count,
    double ProductionTime,
    bool Locked);

public sealed record HideoutRecipeModification(
    MongoId Id,
    int AreaType,
    string AreaDisplayName,
    MongoId EndProduct,
    string EndProductDisplayName,
    IReadOnlyList<ScalarFieldChange> ScalarChanges,
    int AddedRequirementsCount,
    int RemovedRequirementsCount)
{
    [JsonIgnore]
    public bool HasChanges =>
        ScalarChanges.Count > 0
        || AddedRequirementsCount > 0
        || RemovedRequirementsCount > 0;
}

public sealed record HideoutScavRecipeSummaryEntry(
    MongoId Id,
    double ProductionTime,
    IReadOnlyDictionary<string, ScavRecipeProductRange> EndProducts);

public sealed record HideoutScavRecipeModification(
    MongoId Id,
    IReadOnlyList<ScalarFieldChange> ScalarChanges,
    int AddedRequirementsCount,
    int RemovedRequirementsCount)
{
    [JsonIgnore]
    public bool HasChanges =>
        ScalarChanges.Count > 0
        || AddedRequirementsCount > 0
        || RemovedRequirementsCount > 0;
}

public sealed record HideoutCustomisationSummaryEntry(
    MongoId Id,
    string Kind,
    string Type,
    string SystemName,
    bool IsEnabled,
    MongoId? ItemId,
    string? ItemDisplayName,
    int? AreaTypeId,
    string? AreaDisplayName);

public sealed record HideoutCustomisationModification(
    MongoId Id,
    string Kind,
    string SystemName,
    string? ItemDisplayName,
    IReadOnlyList<ScalarFieldChange> ScalarChanges,
    int AddedConditionsCount,
    int RemovedConditionsCount)
{
    [JsonIgnore]
    public bool HasChanges =>
        ScalarChanges.Count > 0
        || AddedConditionsCount > 0
        || RemovedConditionsCount > 0;
}

public sealed record HideoutDiffSection(
    IReadOnlyList<JsonValueChange> SettingsChanges,
    IReadOnlyList<HideoutAreaSummaryEntry> AddedAreas,
    IReadOnlyList<HideoutAreaSummaryEntry> RemovedAreas,
    IReadOnlyList<HideoutAreaModification> ModifiedAreas,
    IReadOnlyList<HideoutRecipeSummaryEntry> AddedRecipes,
    IReadOnlyList<HideoutRecipeSummaryEntry> RemovedRecipes,
    IReadOnlyList<HideoutRecipeModification> ModifiedRecipes,
    IReadOnlyList<HideoutScavRecipeSummaryEntry> AddedScavRecipes,
    IReadOnlyList<HideoutScavRecipeSummaryEntry> RemovedScavRecipes,
    IReadOnlyList<HideoutScavRecipeModification> ModifiedScavRecipes,
    IReadOnlyList<HideoutCustomisationSummaryEntry> AddedCustomisations,
    IReadOnlyList<HideoutCustomisationSummaryEntry> RemovedCustomisations,
    IReadOnlyList<HideoutCustomisationModification> ModifiedCustomisations)
{
    public static HideoutDiffSection Empty { get; } = new(
        SettingsChanges: [],
        AddedAreas: [],
        RemovedAreas: [],
        ModifiedAreas: [],
        AddedRecipes: [],
        RemovedRecipes: [],
        ModifiedRecipes: [],
        AddedScavRecipes: [],
        RemovedScavRecipes: [],
        ModifiedScavRecipes: [],
        AddedCustomisations: [],
        RemovedCustomisations: [],
        ModifiedCustomisations: []);

    [JsonIgnore]
    public bool HasChanges =>
        SettingsChanges.Count > 0
        || AddedAreas.Count > 0
        || RemovedAreas.Count > 0
        || ModifiedAreas.Count > 0
        || AddedRecipes.Count > 0
        || RemovedRecipes.Count > 0
        || ModifiedRecipes.Count > 0
        || AddedScavRecipes.Count > 0
        || RemovedScavRecipes.Count > 0
        || ModifiedScavRecipes.Count > 0
        || AddedCustomisations.Count > 0
        || RemovedCustomisations.Count > 0
        || ModifiedCustomisations.Count > 0;
}

// --- 8. Globals ---

public sealed record WeaponMasteringModification(
    string Name,
    IReadOnlyList<ScalarFieldChange> ScalarChanges,
    MongoIdSetDiff Templates)
{
    [JsonIgnore]
    public bool HasChanges => ScalarChanges.Count > 0 || Templates.HasChanges;
}

public sealed record GlobalItemPresetSummaryEntry(
    MongoId Id,
    string DisplayName,
    MongoId? RootTpl,
    string? RootItemDisplayName);

public sealed record GlobalItemPresetModification(
    MongoId Id,
    string DisplayName,
    MongoId? RootTpl,
    string? RootItemDisplayName,
    IReadOnlyList<ScalarFieldChange> ScalarChanges,
    IReadOnlyList<JsonValueChange> ItemTreeChanges)
{
    [JsonIgnore]
    public bool HasChanges => ScalarChanges.Count > 0 || ItemTreeChanges.Count > 0;
}

public sealed record BotPresetModification(
    string Key,
    IReadOnlyList<JsonValueChange> Changes);

public sealed record WeaponScatteringModification(
    string Name,
    IReadOnlyList<ScalarFieldChange> ScalarChanges);

public sealed record GlobalsDiffSection(
    IReadOnlyList<JsonValueChange> ConfigChanges,
    IReadOnlyList<WeaponMasteringEntry> AddedMastering,
    IReadOnlyList<WeaponMasteringEntry> RemovedMastering,
    IReadOnlyList<WeaponMasteringModification> ModifiedMastering,
    IReadOnlyList<GlobalItemPresetSummaryEntry> AddedItemPresets,
    IReadOnlyList<GlobalItemPresetSummaryEntry> RemovedItemPresets,
    IReadOnlyList<GlobalItemPresetModification> ModifiedItemPresets,
    IReadOnlyList<string> AddedBotPresets,
    IReadOnlyList<string> RemovedBotPresets,
    IReadOnlyList<BotPresetModification> ModifiedBotPresets,
    IReadOnlyList<WeaponScatteringEntry> AddedWeaponScatterings,
    IReadOnlyList<WeaponScatteringEntry> RemovedWeaponScatterings,
    IReadOnlyList<WeaponScatteringModification> ModifiedWeaponScatterings,
    IReadOnlyList<ScalarFieldChange> LocationInfectionChanges)
{
    public static GlobalsDiffSection Empty { get; } = new(
        ConfigChanges: [],
        AddedMastering: [],
        RemovedMastering: [],
        ModifiedMastering: [],
        AddedItemPresets: [],
        RemovedItemPresets: [],
        ModifiedItemPresets: [],
        AddedBotPresets: [],
        RemovedBotPresets: [],
        ModifiedBotPresets: [],
        AddedWeaponScatterings: [],
        RemovedWeaponScatterings: [],
        ModifiedWeaponScatterings: [],
        LocationInfectionChanges: []);

    [JsonIgnore]
    public bool HasChanges =>
        ConfigChanges.Count > 0
        || AddedMastering.Count > 0
        || RemovedMastering.Count > 0
        || ModifiedMastering.Count > 0
        || AddedItemPresets.Count > 0
        || RemovedItemPresets.Count > 0
        || ModifiedItemPresets.Count > 0
        || AddedBotPresets.Count > 0
        || RemovedBotPresets.Count > 0
        || ModifiedBotPresets.Count > 0
        || AddedWeaponScatterings.Count > 0
        || RemovedWeaponScatterings.Count > 0
        || ModifiedWeaponScatterings.Count > 0
        || LocationInfectionChanges.Count > 0;
}

// --- 9. Bots ---

public sealed record BotPoolItemDelta(
    string PoolKind,
    string GroupKey,
    MongoId ItemId,
    string DisplayName,
    double? BeforeWeight,
    double? AfterWeight);

public sealed record BotModSlotDiff(
    MongoId ParentItemId,
    string ParentDisplayName,
    string SlotName,
    MongoIdSetDiff ModItems);

public sealed record BotTypeSummaryEntry(
    string BotType,
    int EquipmentSlotCount,
    int AmmoCaliberCount,
    int ModdedParentCount);

public sealed record BotTypeModification(
    string BotType,
    IReadOnlyList<ScalarFieldChange> HealthChanges,
    IReadOnlyList<JsonValueChange> ExperienceChanges,
    IReadOnlyList<ScalarFieldChange> ChanceChanges,
    IReadOnlyList<BotPoolItemDelta> PoolChanges,
    IReadOnlyList<BotModSlotDiff> ModChanges,
    IReadOnlyList<ScalarFieldChange> GenerationWeightChanges,
    IReadOnlyList<ScalarFieldChange> SkillChanges)
{
    [JsonIgnore]
    public bool HasChanges =>
        HealthChanges.Count > 0
        || ExperienceChanges.Count > 0
        || ChanceChanges.Count > 0
        || PoolChanges.Count > 0
        || ModChanges.Count > 0
        || GenerationWeightChanges.Count > 0
        || SkillChanges.Count > 0;
}

public sealed record BotsDiffSection(
    IReadOnlyList<JsonValueChange> CoreChanges,
    IReadOnlyList<BotTypeSummaryEntry> AddedTypes,
    IReadOnlyList<BotTypeSummaryEntry> RemovedTypes,
    IReadOnlyList<BotTypeModification> ModifiedTypes)
{
    public static BotsDiffSection Empty { get; } = new(
        CoreChanges: [],
        AddedTypes: [],
        RemovedTypes: [],
        ModifiedTypes: []);

    [JsonIgnore]
    public bool HasChanges =>
        CoreChanges.Count > 0
        || AddedTypes.Count > 0
        || RemovedTypes.Count > 0
        || ModifiedTypes.Count > 0;
}

// --- 10. Impact ---

[JsonConverter(typeof(JsonStringEnumConverter<ImpactAlertKind>))]
public enum ImpactAlertKind
{
    BrokenId,
    Removed,
    Modified,
    NewWatchedDescendant,
    Reparented,
}

public sealed record SourceProvenance(
    string Source,
    int? Line);

public sealed record VerifiedEntityRef(
    MongoId Id,
    string EntityKind,
    string DisplayName,
    IReadOnlyList<SourceProvenance> Provenance);

public sealed record ImpactAlert(
    ImpactAlertKind Kind,
    string Target,
    string? EntityKind,
    string? DisplayName,
    IReadOnlyList<SourceProvenance> Provenance,
    IReadOnlyList<string> Details);

public sealed record ImpactReport(
    int ScannedFileCount,
    int DistinctReferencedIdCount,
    int VerifiedIdCount,
    IReadOnlyList<VerifiedEntityRef> VerifiedIds,
    IReadOnlyList<ImpactAlert> Alerts)
{
    [JsonIgnore]
    public bool HasAlerts => Alerts.Count > 0;

    [JsonIgnore]
    public int ConfiguredScanDirCount { get; init; }

    [JsonIgnore]
    public int SkippedDllCount { get; init; }

    [JsonIgnore]
    public int SkippedGeneratedFileCount { get; init; }

    [JsonIgnore]
    public int SuppressedModDeclaredIdCount { get; init; }

    [JsonIgnore]
    public string? ResolvedSymbolicSummary { get; init; }

    [JsonIgnore]
    public string? SymbolicReferenceHint { get; init; }

    [JsonIgnore]
    public string? WatchProfileWarning { get; init; }

    [JsonIgnore]
    public string? ScanWarning =>
        ConfiguredScanDirCount > 0 && ScannedFileCount == 0
            ? SkippedDllCount > 0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"Scanned 0 source or config files (skipped {SkippedDllCount} compiled .dll binary file(s)). Compiled .dll binaries cannot be scanned for MongoIds; point at your mod's source directory instead.")
                : "Scanned 0 source or config files in the configured scan directory. Verify the path points to your mod's source or config files."
            : null;
}
