using System.Globalization;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

public static class QuestsDiffEngine
{
    public static QuestsDiffSection Diff(
        SptSnapshot before,
        SptSnapshot after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(names);

        var questIds = new SortedSet<MongoId>(before.Quests.Keys);
        foreach (var id in after.Quests.Keys)
        {
            questIds.Add(id);
        }

        var added = new List<QuestSummaryEntry>();
        var removed = new List<QuestSummaryEntry>();
        var modified = new List<QuestModification>();

        foreach (var qid in questIds)
        {
            var inB = before.Quests.TryGetValue(qid, out var bQuest);
            var inA = after.Quests.TryGetValue(qid, out var aQuest);

            if (!inB && inA)
            {
                if (!filter.IsActive || QuestReferencesFilter(aQuest!, filter))
                {
                    added.Add(ToSummary(aQuest!, names));
                }

                continue;
            }

            if (inB && !inA)
            {
                if (!filter.IsActive || QuestReferencesFilter(bQuest!, filter))
                {
                    removed.Add(ToSummary(bQuest!, names));
                }

                continue;
            }

            var mod = DiffSingleQuest(bQuest!, aQuest!, filter, names);
            if (mod.HasChanges)
            {
                modified.Add(mod);
            }
        }

        return new QuestsDiffSection(added, removed, modified);
    }

    private static QuestSummaryEntry ToSummary(QuestEntry quest, DiffNameResolver names) =>
        new(
            Id: quest.Id,
            DisplayName: names.GetQuestName(quest.Id),
            TraderId: quest.TraderId,
            TraderDisplayName: names.GetTraderName(quest.TraderId),
            LocationDisplayName: names.ResolveQuestLocation(quest.Location),
            Type: quest.Type,
            IsStoryQuest: quest.IsStoryQuest,
            StoryChapterId: quest.StoryChapterId,
            StoryChapterDisplayName: quest.StoryChapterId is { } chapterId
                ? ResolveQuestOrChapterName(chapterId, names)
                : null);

    private static QuestModification DiffSingleQuest(
        QuestEntry before,
        QuestEntry after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var scalarChanges = new List<ScalarFieldChange>();
        if (!filter.IsActive)
        {
            var bName = names.Before.GetQuestName(before.Id);
            var aName = names.After.GetQuestName(after.Id);
            if (!string.Equals(bName, aName, StringComparison.Ordinal))
            {
                scalarChanges.Add(new ScalarFieldChange("QuestName", bName, aName));
            }

            if (before.TraderId != after.TraderId)
            {
                scalarChanges.Add(new ScalarFieldChange(
                    "TraderId",
                    $"{names.GetTraderName(before.TraderId)} ({before.TraderId})",
                    $"{names.GetTraderName(after.TraderId)} ({after.TraderId})"));
            }

            if (!string.Equals(before.Location, after.Location, StringComparison.Ordinal))
            {
                scalarChanges.Add(new ScalarFieldChange(
                    "Location",
                    names.ResolveQuestLocation(before.Location),
                    names.ResolveQuestLocation(after.Location)));
            }

            if (!string.Equals(before.Type, after.Type, StringComparison.Ordinal))
            {
                scalarChanges.Add(new ScalarFieldChange("Type", before.Type, after.Type));
            }

            if (!string.Equals(before.Side, after.Side, StringComparison.Ordinal))
            {
                scalarChanges.Add(new ScalarFieldChange("Side", before.Side, after.Side));
            }

            if (before.Restartable != after.Restartable)
            {
                scalarChanges.Add(new ScalarFieldChange("Restartable", FormatBool(before.Restartable), FormatBool(after.Restartable)));
            }

            if (before.InstantComplete != after.InstantComplete)
            {
                scalarChanges.Add(new ScalarFieldChange("InstantComplete", FormatBool(before.InstantComplete), FormatBool(after.InstantComplete)));
            }

            if (before.SecretQuest != after.SecretQuest)
            {
                scalarChanges.Add(new ScalarFieldChange("SecretQuest", FormatBool(before.SecretQuest), FormatBool(after.SecretQuest)));
            }

            if (before.IsStoryQuest != after.IsStoryQuest)
            {
                scalarChanges.Add(new ScalarFieldChange("IsStoryQuest", FormatBool(before.IsStoryQuest), FormatBool(after.IsStoryQuest)));
            }

            if (before.NotDisplayedQuest != after.NotDisplayedQuest)
            {
                scalarChanges.Add(new ScalarFieldChange("NotDisplayedQuest", FormatBool(before.NotDisplayedQuest), FormatBool(after.NotDisplayedQuest)));
            }

            if (before.InBufferZoneOnly != after.InBufferZoneOnly)
            {
                scalarChanges.Add(new ScalarFieldChange("InBufferZoneOnly", FormatBool(before.InBufferZoneOnly), FormatBool(after.InBufferZoneOnly)));
            }

            if (before.StoryChapterId != after.StoryChapterId)
            {
                scalarChanges.Add(new ScalarFieldChange(
                    "StoryChapterId",
                    FormatChapterRef(before.StoryChapterId, names),
                    FormatChapterRef(after.StoryChapterId, names)));
            }

            if (!before.GameModes.SequenceEqual(after.GameModes, StringComparer.Ordinal))
            {
                scalarChanges.Add(new ScalarFieldChange(
                    "GameModes",
                    string.Join(",", before.GameModes),
                    string.Join(",", after.GameModes)));
            }
        }

        var startDiff = DiffConditionStage(before.Conditions.AvailableForStart, after.Conditions.AvailableForStart, filter);
        var finishDiff = DiffConditionStage(before.Conditions.AvailableForFinish, after.Conditions.AvailableForFinish, filter);
        var failCondDiff = DiffConditionStage(before.Conditions.Fail, after.Conditions.Fail, filter);
        var autoStartDiff = DiffConditionStage(before.Conditions.AutoStart, after.Conditions.AutoStart, filter);

        var startedRewDiff = DiffRewardStage(before.Rewards.Started, after.Rewards.Started, filter);
        var successRewDiff = DiffRewardStage(before.Rewards.Success, after.Rewards.Success, filter);
        var failRewDiff = DiffRewardStage(before.Rewards.Fail, after.Rewards.Fail, filter);

        return new QuestModification(
            Id: after.Id,
            DisplayName: names.GetQuestName(after.Id),
            TraderId: after.TraderId,
            TraderDisplayName: names.GetTraderName(after.TraderId),
            ScalarChanges: scalarChanges,
            AvailableForStart: startDiff,
            AvailableForFinish: finishDiff,
            FailConditions: failCondDiff,
            AutoStart: autoStartDiff,
            StartedRewards: startedRewDiff,
            SuccessRewards: successRewDiff,
            FailRewards: failRewDiff);
    }

    private static QuestConditionStageDiff DiffConditionStage(
        IReadOnlyList<QuestCondition> beforeList,
        IReadOnlyList<QuestCondition> afterList,
        TemplateSubtreeFilter filter)
    {
        var bFiltered = FilterConditions(beforeList, filter);
        var aFiltered = FilterConditions(afterList, filter);

        if (TryIndexConditionsById(bFiltered, out var bById) && TryIndexConditionsById(aFiltered, out var aById))
        {
            var ids = new SortedSet<string>(bById.Keys, StringComparer.Ordinal);
            foreach (var k in aById.Keys)
            {
                ids.Add(k);
            }

            var added = new List<QuestCondition>();
            var removed = new List<QuestCondition>();
            var modified = new List<QuestConditionModification>();

            foreach (var id in ids)
            {
                var inB = bById.TryGetValue(id, out var bCond);
                var inA = aById.TryGetValue(id, out var aCond);

                if (!inB && inA)
                {
                    added.Add(aCond!);
                }
                else if (inB && !inA)
                {
                    removed.Add(bCond!);
                }
                else if (inB && inA && !ConditionsSemanticallyEqual(bCond!, aCond!))
                {
                    modified.Add(new QuestConditionModification(id, bCond!, aCond!));
                }
            }

            return new QuestConditionStageDiff(added, removed, modified);
        }

        // Fallback multiset diff if condition IDs are blank or non-unique
        var unmatchedAfter = new List<QuestCondition>(aFiltered);
        var unmatchedBefore = new List<QuestCondition>();

        foreach (var bCond in bFiltered)
        {
            var idx = unmatchedAfter.FindIndex(a => ConditionsSemanticallyEqual(bCond, a));
            if (idx >= 0)
            {
                unmatchedAfter.RemoveAt(idx);
            }
            else
            {
                unmatchedBefore.Add(bCond);
            }
        }

        return new QuestConditionStageDiff(unmatchedAfter, unmatchedBefore, []);
    }

    private static bool TryIndexConditionsById(
        List<QuestCondition> list,
        out SortedDictionary<string, QuestCondition> map)
    {
        map = new SortedDictionary<string, QuestCondition>(StringComparer.Ordinal);
        foreach (var cond in list)
        {
            if (string.IsNullOrEmpty(cond.Id) || !map.TryAdd(cond.Id, cond))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ConditionsSemanticallyEqual(QuestCondition a, QuestCondition b)
    {
        if (!string.Equals(a.ConditionType, b.ConditionType, StringComparison.Ordinal)
            || !a.Targets.SequenceEqual(b.Targets, StringComparer.Ordinal)
            || !NumericDiffMath.NullableFloatsEqual(a.Value, b.Value)
            || !string.Equals(a.CompareMethod, b.CompareMethod, StringComparison.Ordinal)
            || a.OnlyFoundInRaid != b.OnlyFoundInRaid
            || a.CounterConditions.Count != b.CounterConditions.Count
            || a.VisibilityConditions.Count != b.VisibilityConditions.Count
            || !JsonElementDiffer.DeepEqualsNumericAware(a.ExtraProps, b.ExtraProps))
        {
            return false;
        }

        return !DiffConditionStage(a.CounterConditions, b.CounterConditions, TemplateSubtreeFilter.Unfiltered).HasChanges
            && !DiffConditionStage(a.VisibilityConditions, b.VisibilityConditions, TemplateSubtreeFilter.Unfiltered).HasChanges;
    }

    private static QuestRewardStageDiff DiffRewardStage(
        IReadOnlyList<QuestReward> beforeList,
        IReadOnlyList<QuestReward> afterList,
        TemplateSubtreeFilter filter)
    {
        var bFiltered = FilterRewards(beforeList, filter);
        var aFiltered = FilterRewards(afterList, filter);

        var distinct = new List<QuestReward>();
        var bCounts = CountRewardMultiset(bFiltered, distinct);
        var aCounts = CountRewardMultiset(aFiltered, distinct);

        distinct.Sort(QuestRewardComparer.Instance);

        var addedOrIncreased = new List<QuestRewardCountDelta>();
        var removedOrDecreased = new List<QuestRewardCountDelta>();
        var onlyBefore = new List<(QuestReward Reward, int Count)>();
        var onlyAfter = new List<(QuestReward Reward, int Count)>();

        foreach (var reward in distinct)
        {
            var bCnt = GetRewardCount(bCounts, reward);
            var aCnt = GetRewardCount(aCounts, reward);
            if (bCnt == aCnt)
            {
                continue;
            }

            if (bCnt > 0 && aCnt > 0)
            {
                if (aCnt > bCnt)
                {
                    addedOrIncreased.Add(new QuestRewardCountDelta(reward, bCnt, aCnt));
                }
                else
                {
                    removedOrDecreased.Add(new QuestRewardCountDelta(reward, bCnt, aCnt));
                }
            }
            else if (bCnt > 0)
            {
                onlyBefore.Add((reward, bCnt));
            }
            else
            {
                onlyAfter.Add((reward, aCnt));
            }
        }

        // Pair strict symmetric 1-to-1 modifications sharing the same (Type, IdentityKey)
        var pairedBefore = new bool[onlyBefore.Count];
        var pairedAfter = new bool[onlyAfter.Count];
        var modified = new List<QuestRewardModification>();

        var beforeByKey = new SortedDictionary<string, List<int>>(StringComparer.Ordinal);
        for (var bi = 0; bi < onlyBefore.Count; bi++)
        {
            var key = GetRewardPairingKey(onlyBefore[bi].Reward);
            if (!beforeByKey.TryGetValue(key, out var list))
            {
                list = [];
                beforeByKey[key] = list;
            }

            list.Add(bi);
        }

        var afterByKey = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var ai = 0; ai < onlyAfter.Count; ai++)
        {
            var key = GetRewardPairingKey(onlyAfter[ai].Reward);
            if (!afterByKey.TryGetValue(key, out var list))
            {
                list = [];
                afterByKey[key] = list;
            }

            list.Add(ai);
        }

        foreach (var (key, bIndices) in beforeByKey)
        {
            if (bIndices.Count != 1
                || !afterByKey.TryGetValue(key, out var aIndices)
                || aIndices.Count != 1)
            {
                continue;
            }

            var bi = bIndices[0];
            var ai = aIndices[0];
            if (onlyBefore[bi].Count != 1 || onlyAfter[ai].Count != 1)
            {
                continue;
            }

            pairedBefore[bi] = true;
            pairedAfter[ai] = true;
            modified.Add(new QuestRewardModification(onlyBefore[bi].Reward, onlyAfter[ai].Reward));
        }

        for (var bi = 0; bi < onlyBefore.Count; bi++)
        {
            if (!pairedBefore[bi])
            {
                removedOrDecreased.Add(new QuestRewardCountDelta(onlyBefore[bi].Reward, onlyBefore[bi].Count, 0));
            }
        }

        for (var ai = 0; ai < onlyAfter.Count; ai++)
        {
            if (!pairedAfter[ai])
            {
                addedOrIncreased.Add(new QuestRewardCountDelta(onlyAfter[ai].Reward, 0, onlyAfter[ai].Count));
            }
        }

        return new QuestRewardStageDiff(addedOrIncreased, removedOrDecreased, modified);
    }

    private static string GetRewardPairingKey(QuestReward reward)
    {
        if (reward.Items.Count > 0)
        {
            var rootTpls = string.Join("+", reward.Items.Select(static i => i.Tpl.Value));
            return $"{reward.Type}|items:{rootTpls}|{reward.TraderId ?? string.Empty}";
        }

        return $"{reward.Type}|target:{reward.Target ?? string.Empty}|{reward.TraderId ?? string.Empty}";
    }

    private static List<(QuestReward Reward, int Count)> CountRewardMultiset(
        List<QuestReward> rewards,
        List<QuestReward> distinctAccumulator)
    {
        var counts = new List<(QuestReward Reward, int Count)>();
        foreach (var rew in rewards)
        {
            var canonical = CanonicalizeRewardOrder(rew);
            var idx = counts.FindIndex(x => RewardsSemanticallyEqual(x.Reward, canonical));
            if (idx >= 0)
            {
                counts[idx] = (counts[idx].Reward, counts[idx].Count + 1);
            }
            else
            {
                counts.Add((canonical, 1));
                if (!distinctAccumulator.Any(d => RewardsSemanticallyEqual(d, canonical)))
                {
                    distinctAccumulator.Add(canonical);
                }
            }
        }

        return counts;
    }

    private static int GetRewardCount(List<(QuestReward Reward, int Count)> counts, QuestReward target)
    {
        foreach (var (reward, cnt) in counts)
        {
            if (RewardsSemanticallyEqual(reward, target))
            {
                return cnt;
            }
        }

        return 0;
    }

    private static QuestReward CanonicalizeRewardOrder(QuestReward reward)
    {
        if (reward.Items.Count <= 1)
        {
            return reward;
        }

        var sortedItems = reward.Items.OrderBy(static n => n, Comparer<QuestRewardItemNode>.Create(QuestRewardComparer.CompareItemNode)).ToArray();
        return reward with { Items = sortedItems };
    }

    private static bool RewardsSemanticallyEqual(QuestReward a, QuestReward b)
    {
        if (!string.Equals(a.Type, b.Type, StringComparison.Ordinal)
            || !string.Equals(a.Target, b.Target, StringComparison.Ordinal)
            || !string.Equals(a.TraderId, b.TraderId, StringComparison.Ordinal)
            || a.LoyaltyLevel != b.LoyaltyLevel
            || !NumericDiffMath.NullableFloatsEqual(a.Value, b.Value)
            || a.FindInRaid != b.FindInRaid
            || a.IsEncoded != b.IsEncoded
            || a.IsHidden != b.IsHidden
            || a.Unknown != b.Unknown
            || !string.Equals(a.Message, b.Message, StringComparison.Ordinal)
            || !NullableSequencesEqual(a.GameMode, b.GameMode)
            || !NullableSequencesEqual(a.AvailableInGameEditions, b.AvailableInGameEditions)
            || a.Items.Count != b.Items.Count)
        {
            return false;
        }

        if (a.IllustrationConfig is null != b.IllustrationConfig is null)
        {
            return false;
        }

        if (a.IllustrationConfig is { } icA
            && b.IllustrationConfig is { } icB
            && !JsonElementDiffer.DeepEqualsNumericAware(icA, icB))
        {
            return false;
        }

        for (var i = 0; i < a.Items.Count; i++)
        {
            if (!RewardNodesEqual(a.Items[i], b.Items[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool RewardNodesEqual(QuestRewardItemNode a, QuestRewardItemNode b)
    {
        if (a.Tpl != b.Tpl
            || !string.Equals(a.SlotId, b.SlotId, StringComparison.Ordinal)
            || !RewardUpdsEqual(a.Upd, b.Upd)
            || a.Children.Count != b.Children.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Children.Count; i++)
        {
            if (!RewardNodesEqual(a.Children[i], b.Children[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool RewardUpdsEqual(QuestRewardItemUpd? a, QuestRewardItemUpd? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        return a.StackObjectsCount == b.StackObjectsCount
            && a.SpawnedInSession == b.SpawnedInSession
            && string.Equals(a.FireMode, b.FireMode, StringComparison.Ordinal)
            && a.Folded == b.Folded
            && NumericDiffMath.NullableFloatsEqual(a.RepairableDurability, b.RepairableDurability)
            && NumericDiffMath.NullableFloatsEqual(a.RepairableMaxDurability, b.RepairableMaxDurability);
    }

    internal static bool NullableSequencesEqual(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        return a.SequenceEqual(b, StringComparer.Ordinal);
    }

    private static bool QuestReferencesFilter(QuestEntry quest, TemplateSubtreeFilter filter) =>
        FilterConditions(quest.Conditions.AvailableForStart, filter).Count > 0
        || FilterConditions(quest.Conditions.AvailableForFinish, filter).Count > 0
        || FilterConditions(quest.Conditions.Fail, filter).Count > 0
        || FilterConditions(quest.Conditions.AutoStart, filter).Count > 0
        || FilterRewards(quest.Rewards.Started, filter).Count > 0
        || FilterRewards(quest.Rewards.Success, filter).Count > 0
        || FilterRewards(quest.Rewards.Fail, filter).Count > 0;

    private static List<QuestCondition> FilterConditions(
        IReadOnlyList<QuestCondition> conditions,
        TemplateSubtreeFilter filter)
    {
        if (!filter.IsActive)
        {
            return [.. conditions];
        }

        var list = new List<QuestCondition>();
        foreach (var cond in conditions)
        {
            if (ConditionReferencesFilter(cond, filter))
            {
                list.Add(cond);
            }
        }

        return list;
    }

    private static bool ConditionReferencesFilter(QuestCondition cond, TemplateSubtreeFilter filter)
    {
        foreach (var target in cond.Targets)
        {
            if (filter.ContainsRawId(target))
            {
                return true;
            }
        }

        if (ConfigsDiffEngine.ContainsAnyAllowedId(cond.ExtraProps, filter))
        {
            return true;
        }

        foreach (var cc in cond.CounterConditions)
        {
            if (ConditionReferencesFilter(cc, filter))
            {
                return true;
            }
        }

        foreach (var vc in cond.VisibilityConditions)
        {
            if (ConditionReferencesFilter(vc, filter))
            {
                return true;
            }
        }

        return false;
    }

    private static List<QuestReward> FilterRewards(
        IReadOnlyList<QuestReward> rewards,
        TemplateSubtreeFilter filter)
    {
        if (!filter.IsActive)
        {
            return [.. rewards];
        }

        var list = new List<QuestReward>();
        foreach (var rew in rewards)
        {
            if (RewardReferencesFilter(rew, filter))
            {
                list.Add(rew);
            }
        }

        return list;
    }

    private static bool RewardReferencesFilter(QuestReward rew, TemplateSubtreeFilter filter)
    {
        if (!string.IsNullOrEmpty(rew.Target) && filter.ContainsRawId(rew.Target))
        {
            return true;
        }

        return RewardItemNodesReferenceFilter(rew.Items, filter);
    }

    private static bool RewardItemNodesReferenceFilter(
        IReadOnlyList<QuestRewardItemNode> nodes,
        TemplateSubtreeFilter filter)
    {
        foreach (var node in nodes)
        {
            if (filter.Contains(node.Tpl) || RewardItemNodesReferenceFilter(node.Children, filter))
            {
                return true;
            }
        }

        return false;
    }

    private static string ResolveQuestOrChapterName(MongoId id, DiffNameResolver names)
    {
        var viaQuests = names.GetQuestName(id);
        if (!string.Equals(viaQuests, id.Value, StringComparison.Ordinal))
        {
            return viaQuests;
        }

        var viaAfter = names.After.GetQuestName(id);
        if (!string.Equals(viaAfter, id.Value, StringComparison.Ordinal))
        {
            return viaAfter;
        }

        return names.Before.GetQuestName(id);
    }

    private static string? FormatChapterRef(MongoId? id, DiffNameResolver names) =>
        id is { } v ? $"{ResolveQuestOrChapterName(v, names)} ({v.Value})" : null;

    private static string FormatBool(bool value) =>
        value ? "true" : "false";
}
