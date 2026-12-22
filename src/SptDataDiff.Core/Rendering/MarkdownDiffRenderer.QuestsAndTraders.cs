using System.Text;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Rendering;

public static partial class MarkdownDiffRenderer
{
    private static void RenderQuestsSection(
        StringBuilder sb,
        QuestsDiffSection quests,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Quests");

        if (quests.Added.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Quests");
            Line(sb);
            var (visibleAdded, omittedAdded) = ApplyMarkdownCap(quests.Added, fullMarkdown);
            foreach (var q in visibleAdded)
            {
                Line(sb, FormatQuestSummaryBullet(q));
            }

            AppendOmittedBullet(sb, omittedAdded, "Added Quests entry(s)");
        }

        if (quests.Removed.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Quests");
            Line(sb);
            var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(quests.Removed, fullMarkdown);
            foreach (var q in visibleRemoved)
            {
                Line(sb, FormatQuestSummaryBullet(q));
            }

            AppendOmittedBullet(sb, omittedRemoved, "Removed Quests entry(s)");
        }

        var (visibleModified, omittedModified) = ApplyMarkdownCap(
            quests.Modified,
            fullMarkdown,
            static list => list
                .OrderByDescending(static m => CountQuestModChanges(m))
                .ThenBy(static m => m.Id));

        foreach (var mod in visibleModified)
        {
            Line(sb);
            Line(sb, $"### {EscapeInlineText(mod.DisplayName)} (`{mod.Id.Value}`) - {EscapeInlineText(mod.TraderDisplayName)}");
            Line(sb);

            foreach (var sc in mod.ScalarChanges)
            {
                Line(sb, $"- `{EscapeInlineCode(sc.Field)}`: {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
            }

            AppendQuestConditionStage(sb, "AvailableForStart", mod.AvailableForStart, names, fullMarkdown);
            AppendQuestConditionStage(sb, "AvailableForFinish", mod.AvailableForFinish, names, fullMarkdown);
            AppendQuestConditionStage(sb, "FailConditions", mod.FailConditions, names, fullMarkdown);
            AppendQuestConditionStage(sb, "AutoStart", mod.AutoStart, names, fullMarkdown);

            AppendQuestRewardStage(sb, "StartedRewards", mod.StartedRewards, names, fullMarkdown);
            AppendQuestRewardStage(sb, "SuccessRewards", mod.SuccessRewards, names, fullMarkdown);
            AppendQuestRewardStage(sb, "FailRewards", mod.FailRewards, names, fullMarkdown);
        }

        if (omittedModified > 0)
        {
            Line(sb);
            Line(sb, $"_... {IntStr(omittedModified)} more modified quest(s) omitted (pass `--full` to expand)._");
        }
    }

    private static int CountQuestModChanges(QuestModification mod) =>
        mod.ScalarChanges.Count
        + mod.AvailableForStart.Added.Count + mod.AvailableForStart.Removed.Count + mod.AvailableForStart.Modified.Count
        + mod.AvailableForFinish.Added.Count + mod.AvailableForFinish.Removed.Count + mod.AvailableForFinish.Modified.Count
        + mod.FailConditions.Added.Count + mod.FailConditions.Removed.Count + mod.FailConditions.Modified.Count
        + mod.AutoStart.Added.Count + mod.AutoStart.Removed.Count + mod.AutoStart.Modified.Count
        + mod.StartedRewards.AddedOrIncreased.Count + mod.StartedRewards.RemovedOrDecreased.Count + mod.StartedRewards.Modified.Count
        + mod.SuccessRewards.AddedOrIncreased.Count + mod.SuccessRewards.RemovedOrDecreased.Count + mod.SuccessRewards.Modified.Count
        + mod.FailRewards.AddedOrIncreased.Count + mod.FailRewards.RemovedOrDecreased.Count + mod.FailRewards.Modified.Count;

    private static string FormatQuestSummaryBullet(QuestSummaryEntry q)
    {
        var storyTag = q.IsStoryQuest ? ", story" : string.Empty;
        var chapterTag = q.StoryChapterId is { } cid
            ? $", chapter: {EscapeInlineText(q.StoryChapterDisplayName ?? cid.Value)} (`{cid.Value}`)"
            : string.Empty;
        return $"- **{EscapeInlineText(q.DisplayName)}** (`{q.Id.Value}`) - {EscapeInlineText(q.TraderDisplayName)}, {EscapeInlineText(q.LocationDisplayName)} [{q.Type}{storyTag}{chapterTag}]";
    }

    private static void AppendQuestConditionStage(
        StringBuilder sb,
        string stageName,
        QuestConditionStageDiff stage,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        if (!stage.HasChanges)
        {
            return;
        }

        Line(
            sb,
            $"- **{stageName}:** +{IntStr(stage.Added.Count)} added, -{IntStr(stage.Removed.Count)} removed, ~{IntStr(stage.Modified.Count)} modified");

        var (visibleAdded, omittedAdded) = ApplyMarkdownCap(stage.Added, fullMarkdown, cap: DefaultInlineSetPreviewCap);
        foreach (var cond in visibleAdded)
        {
            Line(sb, $"  - **[Added]** {FormatQuestConditionSummary(cond, names, fullMarkdown)}");
        }

        AppendOmittedBullet(sb, omittedAdded, $"{stageName} [Added] condition(s)", "  ");

        var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(stage.Removed, fullMarkdown, cap: DefaultInlineSetPreviewCap);
        foreach (var cond in visibleRemoved)
        {
            Line(sb, $"  - **[Removed]** {FormatQuestConditionSummary(cond, names, fullMarkdown)}");
        }

        AppendOmittedBullet(sb, omittedRemoved, $"{stageName} [Removed] condition(s)", "  ");

        var (visibleModified, omittedModified) = ApplyMarkdownCap(stage.Modified, fullMarkdown, cap: DefaultInlineSetPreviewCap);
        foreach (var mod in visibleModified)
        {
            Line(sb, $"  - **[Modified]** {FormatQuestConditionModification(mod, names, fullMarkdown)}");
        }

        AppendOmittedBullet(sb, omittedModified, $"{stageName} [Modified] condition(s)", "  ");
    }

    private static string FormatQuestConditionSummary(QuestCondition cond, DiffNameResolver? names, bool fullMarkdown)
    {
        var parts = new List<string>(3) { $"`{EscapeInlineCode(cond.ConditionType)}`" };
        if (cond.Targets.Count > 0)
        {
            parts.Add($"target: {FormatConditionTargetList(cond.ConditionType, cond.Targets, names, fullMarkdown)}");
        }

        if (cond.Value is { } val)
        {
            var op = !string.IsNullOrWhiteSpace(cond.CompareMethod) ? $"{EscapeInlineText(cond.CompareMethod)} " : string.Empty;
            parts.Add($"value={op}{NumStr(val)}");
        }

        if (cond.OnlyFoundInRaid is { } fir)
        {
            parts.Add($"FiR={BoolStr(fir)}");
        }

        return string.Join(", ", parts);
    }

    private static string FormatQuestConditionModification(
        QuestConditionModification mod,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        var b = mod.Before;
        var a = mod.After;
        var deltas = new List<string>();
        if (NullableDoublesDiffer(b.Value, a.Value))
        {
            deltas.Add($"value `{FormatNullableDoubleRender(b.Value)}` -> `{FormatNullableDoubleRender(a.Value)}`");
        }

        if (!string.Equals(b.CompareMethod, a.CompareMethod, StringComparison.Ordinal))
        {
            deltas.Add($"compare `{FormatNullableScalar(b.CompareMethod)}` -> `{FormatNullableScalar(a.CompareMethod)}`");
        }

        if (b.OnlyFoundInRaid != a.OnlyFoundInRaid)
        {
            deltas.Add($"FiR `{(b.OnlyFoundInRaid is { } bf ? BoolStr(bf) : "null")}` -> `{(a.OnlyFoundInRaid is { } af ? BoolStr(af) : "null")}`");
        }

        if (!b.Targets.SequenceEqual(a.Targets, StringComparer.Ordinal))
        {
            var bSet = new HashSet<string>(b.Targets, StringComparer.Ordinal);
            var aSet = new HashSet<string>(a.Targets, StringComparer.Ordinal);
            var addedTargets = a.Targets.Where(t => !bSet.Contains(t)).Distinct(StringComparer.Ordinal).ToArray();
            var removedTargets = b.Targets.Where(t => !aSet.Contains(t)).Distinct(StringComparer.Ordinal).ToArray();

            if (addedTargets.Length > 0 || removedTargets.Length > 0)
            {
                var targetParts = new List<string>(2);
                if (addedTargets.Length > 0)
                {
                    targetParts.Add($"added: {FormatConditionTargetList(a.ConditionType, addedTargets, names, fullMarkdown)}");
                }

                if (removedTargets.Length > 0)
                {
                    targetParts.Add($"removed: {FormatConditionTargetList(b.ConditionType, removedTargets, names, fullMarkdown)}");
                }

                deltas.Add($"targets ({string.Join("; ", targetParts)})");
            }
            else
            {
                var bTargets = FormatConditionTargetList(b.ConditionType, b.Targets, names, fullMarkdown);
                var aTargets = FormatConditionTargetList(a.ConditionType, a.Targets, names, fullMarkdown);
                deltas.Add($"targets [{bTargets}] -> [{aTargets}]");
            }
        }

        var targetContext = a.Targets.Count > 0
            ? $" ({FormatConditionTarget(a.ConditionType, a.Targets[0], names)})"
            : string.Empty;
        var deltaText = deltas.Count > 0 ? string.Join(", ", deltas) : "modified";
        return $"`{EscapeInlineCode(a.ConditionType)}`{targetContext}: {deltaText}";
    }

    private static string FormatConditionTargetList(
        string conditionType,
        IReadOnlyList<string> targets,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        var (visible, omitted) = ApplyMarkdownCap(targets, fullMarkdown, cap: DefaultInlineSetPreviewCap);
        var rendered = string.Join(", ", visible.Select(t => FormatConditionTarget(conditionType, t, names)));
        return omitted > 0
            ? $"{rendered}, ... +{IntStr(omitted)} more (pass `--full` to expand)"
            : rendered;
    }

    private static string FormatConditionTarget(string conditionType, string rawTarget, DiffNameResolver? names)
    {
        if (names is not null)
        {
            var resolved = names.After.GetConditionTargetName(conditionType, rawTarget);
            if (string.Equals(resolved, rawTarget, StringComparison.Ordinal))
            {
                resolved = names.Before.GetConditionTargetName(conditionType, rawTarget);
            }

            if (!string.IsNullOrWhiteSpace(resolved) && !string.Equals(resolved, rawTarget, StringComparison.Ordinal))
            {
                return $"{EscapeInlineText(resolved)} (`{EscapeInlineCode(rawTarget)}`)";
            }
        }

        return $"`{EscapeInlineCode(rawTarget)}`";
    }

    private static void AppendQuestRewardStage(
        StringBuilder sb,
        string stageName,
        QuestRewardStageDiff stage,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        if (!stage.HasChanges)
        {
            return;
        }

        Line(
            sb,
            $"- **{stageName}:** +{IntStr(stage.AddedOrIncreased.Count)} added/increased, -{IntStr(stage.RemovedOrDecreased.Count)} removed/decreased, ~{IntStr(stage.Modified.Count)} modified");

        var (visibleAdded, omittedAdded) = ApplyMarkdownCap(stage.AddedOrIncreased, fullMarkdown, cap: DefaultInlineSetPreviewCap);
        foreach (var delta in visibleAdded)
        {
            Line(sb, $"  - **[Added]** {FormatQuestRewardSummary(delta.Reward, names)} (count {IntStr(delta.BeforeCount)} -> {IntStr(delta.AfterCount)})");
        }

        AppendOmittedBullet(sb, omittedAdded, $"{stageName} [Added] reward(s)", "  ");

        var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(stage.RemovedOrDecreased, fullMarkdown, cap: DefaultInlineSetPreviewCap);
        foreach (var delta in visibleRemoved)
        {
            Line(sb, $"  - **[Removed]** {FormatQuestRewardSummary(delta.Reward, names)} (count {IntStr(delta.BeforeCount)} -> {IntStr(delta.AfterCount)})");
        }

        AppendOmittedBullet(sb, omittedRemoved, $"{stageName} [Removed] reward(s)", "  ");

        var (visibleModified, omittedModified) = ApplyMarkdownCap(stage.Modified, fullMarkdown, cap: DefaultInlineSetPreviewCap);
        foreach (var mod in visibleModified)
        {
            Line(sb, $"  - **[Modified]** {FormatQuestRewardModification(mod, names)}");
        }

        AppendOmittedBullet(sb, omittedModified, $"{stageName} [Modified] reward(s)", "  ");
    }

    private static string FormatQuestRewardModification(QuestRewardModification mod, DiffNameResolver? names)
    {
        var typeCode = $"`{EscapeInlineCode(mod.After.Type)}`";
        var beforeVal = FormatQuestRewardValue(mod.Before, names);
        var afterVal = FormatQuestRewardValue(mod.After, names);
        var samePrimary = string.Equals(beforeVal, afterVal, StringComparison.Ordinal);
        var secondary = QuestRewardDeltaDescriber.DescribeSecondaryDeltas(mod.Before, mod.After, includeValueDelta: samePrimary);

        if (!samePrimary)
        {
            if (secondary.Count == 0)
            {
                return $"{typeCode}: {beforeVal} -> {afterVal}";
            }

            var meta = string.Join(", ", secondary.Select(FormatRewardFieldDeltaMarkdown));
            return $"{typeCode}: {beforeVal} -> {afterVal} ({meta})";
        }

        var deltaText = secondary.Count > 0
            ? string.Join(", ", secondary.Select(FormatRewardFieldDeltaMarkdown))
            : "modified";
        return string.Equals(afterVal, typeCode, StringComparison.Ordinal)
            ? $"{typeCode}: {deltaText}"
            : $"{typeCode} ({afterVal}): {deltaText}";
    }

    private static string FormatRewardFieldDeltaMarkdown(QuestRewardFieldDelta delta) =>
        delta.Field is { } field
            ? $"`{EscapeInlineCode(field)}` `{EscapeInlineCode(delta.Before ?? "null")}` -> `{EscapeInlineCode(delta.After ?? "null")}`"
            : delta.Note ?? "modified";

    private static string FormatQuestRewardSummary(QuestReward reward, DiffNameResolver? names) =>
        $"`{EscapeInlineCode(reward.Type)}` {FormatQuestRewardValue(reward, names)}";

    private static string FormatQuestRewardValue(QuestReward reward, DiffNameResolver? names)
    {
        if (reward.Items.Count > 0)
        {
            var root = reward.Items[0];
            var qty = root.Upd?.StackObjectsCount ?? 1;
            var itemLabel = FormatResolvedMongoId(root.Tpl, names);
            var valSuffix = reward.Value is { } v && Math.Abs(v - qty) >= 1e-9
                ? $", value={NumStr(v)}"
                : string.Empty;
            return $"{itemLabel} x{IntStr(qty)}{valSuffix}";
        }

        if (!string.IsNullOrWhiteSpace(reward.Target))
        {
            var targetLabel = FormatRewardTarget(reward.Type, reward.Target, names);
            return reward.Value is { } v
                ? $"{targetLabel} ({NumStr(v)})"
                : targetLabel;
        }

        if (reward.Value is { } val)
        {
            return NumStr(val);
        }

        return $"`{EscapeInlineCode(reward.Type)}`";
    }

    private static string FormatRewardTarget(string rewardType, string rawTarget, DiffNameResolver? names)
    {
        if (names is not null)
        {
            var resolved = names.After.GetRewardTargetName(rewardType, rawTarget);
            if (string.Equals(resolved, rawTarget, StringComparison.Ordinal))
            {
                resolved = names.Before.GetRewardTargetName(rewardType, rawTarget);
            }

            if (!string.IsNullOrWhiteSpace(resolved) && !string.Equals(resolved, rawTarget, StringComparison.Ordinal))
            {
                return $"{EscapeInlineText(resolved)} (`{EscapeInlineCode(rawTarget)}`)";
            }
        }

        return $"`{EscapeInlineCode(rawTarget)}`";
    }

    private static void RenderTradersSection(
        StringBuilder sb,
        TradersDiffSection traders,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Traders");

        if (traders.Added.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Traders");
            Line(sb);
            var (visibleAdded, omittedAdded) = ApplyMarkdownCap(traders.Added, fullMarkdown);
            foreach (var t in visibleAdded)
            {
                Line(sb, $"- **{EscapeInlineText(t.DisplayName)}** (`{t.Id.Value}`, currency: {EscapeInlineText(t.Currency)})");
            }

            AppendOmittedBullet(sb, omittedAdded, "Added Traders entry(s)");
        }

        if (traders.Removed.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Traders");
            Line(sb);
            var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(traders.Removed, fullMarkdown);
            foreach (var t in visibleRemoved)
            {
                Line(sb, $"- **{EscapeInlineText(t.DisplayName)}** (`{t.Id.Value}`, currency: {EscapeInlineText(t.Currency)})");
            }

            AppendOmittedBullet(sb, omittedRemoved, "Removed Traders entry(s)");
        }

        foreach (var mod in traders.Modified)
        {
            Line(sb);
            Line(sb, $"### {EscapeInlineText(mod.DisplayName)} (`{mod.Id.Value}`)");
            Line(sb);

            if (mod.Base is { HasChanges: true } baseDiff)
            {
                foreach (var sc in baseDiff.ScalarChanges
                    .Concat(baseDiff.LoyaltyChanges)
                    .Concat(baseDiff.InsuranceChanges)
                    .Concat(baseDiff.RepairChanges))
                {
                    Line(sb, $"- **Base `{EscapeInlineCode(sc.Field)}`:** {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                AppendMongoIdSetDiffBullet(sb, "ItemsBuy.Category", baseDiff.ItemsBuyCategory, names, fullMarkdown);
                AppendMongoIdSetDiffBullet(sb, "ItemsBuy.IdList", baseDiff.ItemsBuyIdList, names, fullMarkdown);
                AppendMongoIdSetDiffBullet(sb, "ItemsBuyProhibited.Category", baseDiff.ItemsBuyProhibitedCategory, names, fullMarkdown);
                AppendMongoIdSetDiffBullet(sb, "ItemsBuyProhibited.IdList", baseDiff.ItemsBuyProhibitedIdList, names, fullMarkdown);
                AppendMongoIdSetDiffBullet(sb, "Insurance.ExcludedCategory", baseDiff.InsuranceExcludedCategory, names, fullMarkdown);
                AppendMongoIdSetDiffBullet(sb, "Repair.ExcludedCategory", baseDiff.RepairExcludedCategory, names, fullMarkdown);
                AppendMongoIdSetDiffBullet(sb, "Repair.ExcludedIdList", baseDiff.RepairExcludedIdList, names, fullMarkdown);
            }

            if (mod.Offers is { HasChanges: true } offers)
            {
                var (visibleAddedOffers, omittedAddedOffers) = ApplyMarkdownCap(offers.Added, fullMarkdown);
                foreach (var a in visibleAddedOffers)
                {
                    var cost = FormatOfferCostSummary(a.Offer, names);
                    Line(sb, $"- **Offer [Added]** {EscapeInlineText(a.DisplayName)} (`{a.Offer.RootTpl.Value}`, LL{IntStr(a.Offer.LoyaltyLevel)}, cost: {cost}): count {IntStr(a.BeforeCount)} -> {IntStr(a.AfterCount)}");
                }

                AppendOmittedBullet(sb, omittedAddedOffers, "Offer [Added] entry(s)");

                var (visibleRemovedOffers, omittedRemovedOffers) = ApplyMarkdownCap(offers.Removed, fullMarkdown);
                foreach (var r in visibleRemovedOffers)
                {
                    var cost = FormatOfferCostSummary(r.Offer, names);
                    Line(sb, $"- **Offer [Removed]** {EscapeInlineText(r.DisplayName)} (`{r.Offer.RootTpl.Value}`, LL{IntStr(r.Offer.LoyaltyLevel)}, cost: {cost}): count {IntStr(r.BeforeCount)} -> {IntStr(r.AfterCount)}");
                }

                AppendOmittedBullet(sb, omittedRemovedOffers, "Offer [Removed] entry(s)");

                var (visibleModifiedOffers, omittedModifiedOffers) = ApplyMarkdownCap(offers.Modified, fullMarkdown);
                foreach (var m in visibleModifiedOffers)
                {
                    Line(sb, $"- **Offer [Modified]** {EscapeInlineText(m.DisplayName)} (`{m.RootTpl.Value}`): {FormatTraderOfferDelta(m.Before, m.After, names)}");
                }

                AppendOmittedBullet(sb, omittedModifiedOffers, "Offer [Modified] entry(s)");
            }

            if (mod.Suits is { HasChanges: true } suits)
            {
                var (visibleAddedSuits, omittedAddedSuits) = ApplyMarkdownCap(suits.Added, fullMarkdown);
                foreach (var a in visibleAddedSuits)
                {
                    Line(sb, $"- **Suit [Added]** {EscapeInlineText(a.DisplayName)} (`{a.Suit.SuiteId.Value}`)");
                }

                AppendOmittedBullet(sb, omittedAddedSuits, "Suit [Added] entry(s)");

                var (visibleRemovedSuits, omittedRemovedSuits) = ApplyMarkdownCap(suits.Removed, fullMarkdown);
                foreach (var r in visibleRemovedSuits)
                {
                    Line(sb, $"- **Suit [Removed]** {EscapeInlineText(r.DisplayName)} (`{r.Suit.SuiteId.Value}`)");
                }

                AppendOmittedBullet(sb, omittedRemovedSuits, "Suit [Removed] entry(s)");

                var (visibleModifiedSuits, omittedModifiedSuits) = ApplyMarkdownCap(suits.Modified, fullMarkdown);
                foreach (var m in visibleModifiedSuits)
                {
                    Line(sb, $"- **Suit [Modified]** {EscapeInlineText(m.DisplayName)} (`{m.SuiteId.Value}`)");
                }

                AppendOmittedBullet(sb, omittedModifiedSuits, "Suit [Modified] entry(s)");
            }

            if (mod.Services is { HasChanges: true } services)
            {
                var (visibleAddedServices, omittedAddedServices) = ApplyMarkdownCap(services.Added, fullMarkdown);
                foreach (var a in visibleAddedServices)
                {
                    Line(sb, $"- **Service [Added]** `{EscapeInlineCode(a.ServiceType)}`");
                }

                AppendOmittedBullet(sb, omittedAddedServices, "Service [Added] entry(s)");

                var (visibleRemovedServices, omittedRemovedServices) = ApplyMarkdownCap(services.Removed, fullMarkdown);
                foreach (var r in visibleRemovedServices)
                {
                    Line(sb, $"- **Service [Removed]** `{EscapeInlineCode(r.ServiceType)}`");
                }

                AppendOmittedBullet(sb, omittedRemovedServices, "Service [Removed] entry(s)");

                var (visibleModifiedServices, omittedModifiedServices) = ApplyMarkdownCap(services.Modified, fullMarkdown);
                foreach (var m in visibleModifiedServices)
                {
                    Line(sb, $"- **Service [Modified]** `{EscapeInlineCode(m.ServiceType)}`");
                }

                AppendOmittedBullet(sb, omittedModifiedServices, "Service [Modified] entry(s)");
            }
        }
    }

    private static string FormatOfferCostSummary(TraderOffer offer, DiffNameResolver? names)
    {
        if (offer.BarterGroups.Count == 0)
        {
            return "free";
        }

        var groups = new List<string>(offer.BarterGroups.Count);
        foreach (var group in offer.BarterGroups)
        {
            if (group.Count == 0)
            {
                continue;
            }

            groups.Add(string.Join(" + ", group.Select(r => FormatBarterRequirement(r, names))));
        }

        return groups.Count == 0 ? "free" : string.Join(" OR ", groups);
    }

    private static string FormatBarterRequirement(TraderBarterRequirement req, DiffNameResolver? names)
    {
        var baseText = $"{NumStr(req.Count)} {FormatOfferCurrencyOrItem(req.Tpl, names)}";
        var qualifiers = new List<string>(3);
        if (req.Level is { } lvl)
        {
            qualifiers.Add($"lvl>={IntStr(lvl)}");
        }

        if (!string.IsNullOrWhiteSpace(req.Side))
        {
            qualifiers.Add(EscapeInlineText(req.Side));
        }

        if (req.OnlyFunctional == true)
        {
            qualifiers.Add("functional");
        }

        return qualifiers.Count > 0 ? $"{baseText} ({string.Join(", ", qualifiers)})" : baseText;
    }

    private static bool BarterGroupsEqual(
        IReadOnlyList<IReadOnlyList<TraderBarterRequirement>> left,
        IReadOnlyList<IReadOnlyList<TraderBarterRequirement>> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (left[i].Count != right[i].Count || !left[i].SequenceEqual(right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string FormatOfferCurrencyOrItem(MongoId tpl, DiffNameResolver? names)
    {
        if (names is not null)
        {
            var shortName = names.GetItemShortName(tpl);
            if (!string.IsNullOrWhiteSpace(shortName) && !string.Equals(shortName, tpl.Value, StringComparison.Ordinal))
            {
                return EscapeInlineText(shortName);
            }
        }

        return $"`{tpl.Value}`";
    }

    private static string FormatTraderOfferDelta(TraderOffer before, TraderOffer after, DiffNameResolver? names)
    {
        var parts = new List<string>();
        if (before.LoyaltyLevel != after.LoyaltyLevel)
        {
            parts.Add($"LL{IntStr(before.LoyaltyLevel)} -> LL{IntStr(after.LoyaltyLevel)}");
        }

        var bCost = FormatOfferCostSummary(before, names);
        var aCost = FormatOfferCostSummary(after, names);
        if (!string.Equals(bCost, aCost, StringComparison.Ordinal))
        {
            parts.Add($"cost {bCost} -> {aCost}");
        }
        else if (!BarterGroupsEqual(before.BarterGroups, after.BarterGroups))
        {
            var rawBeforeCost = FormatOfferCostSummary(before, names: null);
            var rawAfterCost = FormatOfferCostSummary(after, names: null);
            parts.Add($"cost {rawBeforeCost} -> {rawAfterCost}");
        }

        if (before.Upd.BuyRestrictionMax != after.Upd.BuyRestrictionMax)
        {
            parts.Add($"buyLimit `{FormatNullableIntRender(before.Upd.BuyRestrictionMax)}` -> `{FormatNullableIntRender(after.Upd.BuyRestrictionMax)}`");
        }

        if (before.Upd.StackObjectsCount != after.Upd.StackObjectsCount
            || before.Upd.UnlimitedCount != after.Upd.UnlimitedCount)
        {
            parts.Add($"stock `{FormatOfferStockRender(before.Upd)}` -> `{FormatOfferStockRender(after.Upd)}`");
        }

        if (before.QuestUnlocks.Count != after.QuestUnlocks.Count
            || !before.QuestUnlocks.SequenceEqual(after.QuestUnlocks))
        {
            parts.Add($"questUnlocks {IntStr(before.QuestUnlocks.Count)} -> {IntStr(after.QuestUnlocks.Count)}");
        }

        if (parts.Count == 0)
        {
            parts.Add(before.Children.Count != after.Children.Count
                ? $"attachments {IntStr(before.Children.Count)} -> {IntStr(after.Children.Count)}"
                : "modified");
        }

        return string.Join("; ", parts);
    }

    private static string FormatOfferStockRender(TraderOfferUpd upd) =>
        upd.UnlimitedCount == true
            ? "unlimited"
            : FormatNullableIntRender(upd.StackObjectsCount);
}
