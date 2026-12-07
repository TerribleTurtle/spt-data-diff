using System.Text.Json;

namespace SptDataDiff.Core.Models;

public sealed record QuestEntry(
    MongoId Id,
    string RawQuestName,
    string NameLocaleKey,
    MongoId TraderId,
    string Location,
    string Type,
    string Side,
    bool Restartable,
    bool InstantComplete,
    bool SecretQuest,
    bool IsStoryQuest,
    bool NotDisplayedQuest,
    bool InBufferZoneOnly,
    MongoId? StoryChapterId,
    IReadOnlyList<string> GameModes,
    QuestConditions Conditions,
    QuestRewards Rewards);

public sealed record QuestConditions(
    IReadOnlyList<QuestCondition> AvailableForStart,
    IReadOnlyList<QuestCondition> AvailableForFinish,
    IReadOnlyList<QuestCondition> Fail,
    IReadOnlyList<QuestCondition> AutoStart);

public sealed record QuestCondition(
    string Id,
    string ConditionType,
    IReadOnlyList<string> Targets,
    double? Value,
    string? CompareMethod,
    bool? OnlyFoundInRaid,
    IReadOnlyList<QuestCondition> CounterConditions,
    IReadOnlyList<QuestCondition> VisibilityConditions,
    JsonElement ExtraProps);

public sealed record QuestRewards(
    IReadOnlyList<QuestReward> Started,
    IReadOnlyList<QuestReward> Success,
    IReadOnlyList<QuestReward> Fail);

public sealed record QuestRewardItemUpd(
    int? StackObjectsCount,
    bool? SpawnedInSession,
    string? FireMode,
    bool? Folded,
    double? RepairableDurability,
    double? RepairableMaxDurability);

public sealed record QuestRewardItemNode(
    MongoId Tpl,
    string? SlotId,
    QuestRewardItemUpd? Upd,
    IReadOnlyList<QuestRewardItemNode> Children);

public sealed record QuestReward(
    string Type,
    string? Target,
    string? TraderId,
    int? LoyaltyLevel,
    bool? FindInRaid,
    bool? IsEncoded,
    double? Value,
    string? Message,
    bool? IsHidden,
    bool? Unknown,
    IReadOnlyList<string>? GameMode,
    IReadOnlyList<string>? AvailableInGameEditions,
    JsonElement? IllustrationConfig,
    IReadOnlyList<QuestRewardItemNode> Items);
