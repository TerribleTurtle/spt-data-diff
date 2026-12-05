using System.Text.Json;

namespace SptDataDiff.Core.Models;

public sealed record TraderEntry(
    MongoId Id,
    TraderBaseInfo Base,
    IReadOnlyList<TraderOffer> Offers,
    IReadOnlyList<TraderSuit> Suits,
    IReadOnlyList<TraderService> Services);

public sealed record TraderItemFilter(
    IReadOnlyList<MongoId> Category,
    IReadOnlyList<MongoId> IdList);

public sealed record TraderLoyaltyLevel(
    int MinLevel,
    double MinSalesSum,
    double MinStanding,
    double BuyPriceCoef,
    double ExchangePriceCoef,
    double HealPriceCoef,
    double InsurancePriceCoef,
    double RepairPriceCoef);

public sealed record TraderInsuranceInfo(
    bool Availability,
    int MinPayment,
    int MinReturnHour,
    int MaxReturnHour,
    int MaxStorageTime,
    IReadOnlyList<MongoId> ExcludedCategory);

public sealed record TraderRepairInfo(
    bool Availability,
    string? Currency,
    double CurrencyCoefficient,
    double Quality,
    int PriceRate,
    IReadOnlyList<MongoId> ExcludedCategory,
    IReadOnlyList<MongoId> ExcludedIdList);

public sealed record TraderBaseInfo(
    string Nickname,
    string Currency,
    bool AvailableInRaid,
    bool IsAvailableInPvE,
    bool UnlockedByDefault,
    TraderItemFilter ItemsBuy,
    TraderItemFilter ItemsBuyProhibited,
    IReadOnlyList<TraderLoyaltyLevel> LoyaltyLevels,
    TraderInsuranceInfo? Insurance,
    TraderRepairInfo? Repair);

public sealed record TraderOfferUpd(
    int? BuyRestrictionMax,
    int? StackObjectsCount,
    bool? UnlimitedCount,
    double? RepairableDurability,
    double? RepairableMaxDurability,
    string? FireMode,
    bool? Folded);

public sealed record TraderOfferChild(
    string ParentSlotPath,
    MongoId Tpl,
    int StackCount,
    bool? Folded,
    int? LoyalLevelOverride);

public sealed record TraderBarterRequirement(
    MongoId Tpl,
    double Count,
    int? Level,
    string? Side,
    bool? OnlyFunctional);

public sealed record TraderQuestUnlock(
    string Stage,
    MongoId QuestId);

public sealed record TraderOffer(
    MongoId RootTpl,
    int LoyaltyLevel,
    TraderOfferUpd Upd,
    IReadOnlyList<TraderOfferChild> Children,
    IReadOnlyList<IReadOnlyList<TraderBarterRequirement>> BarterGroups,
    IReadOnlyList<TraderQuestUnlock> QuestUnlocks);

public sealed record SuitItemRequirement(
    MongoId Tpl,
    double Count,
    bool? OnlyFunctional);

public sealed record TraderSuitRequirements(
    int LoyaltyLevel,
    int ProfileLevel,
    double Standing,
    MongoId? RequiredTid,
    int? PrestigeLevel,
    IReadOnlyList<MongoId> QuestRequirements,
    IReadOnlyList<MongoId> AchievementRequirements,
    IReadOnlyList<SuitItemRequirement> ItemRequirements,
    IReadOnlyList<JsonElement> SkillRequirements);

public sealed record TraderSuit(
    string Id,
    MongoId SuiteId,
    bool IsActive,
    bool? IsHiddenInPvE,
    bool? ExternalObtain,
    bool? InternalObtain,
    TraderSuitRequirements Requirements);

public sealed record TraderService(
    string ServiceType,
    IReadOnlyDictionary<MongoId, double> ItemsToPay,
    IReadOnlyList<MongoId> ItemsToReceive,
    JsonElement Requirements);
