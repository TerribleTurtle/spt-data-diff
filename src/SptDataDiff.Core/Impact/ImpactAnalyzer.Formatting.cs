using System.Globalization;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Resolution;

namespace SptDataDiff.Core.Impact;

public static partial class ImpactAnalyzer
{
    private static string FormatQuestConditionStageDetail(string stageName, QuestConditionStageDiff stage)
    {
        var parts = new List<string>();
        foreach (var m in stage.Modified.Take(3))
        {
            if (string.Equals(m.Before.CompareMethod, m.After.CompareMethod, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(m.After.CompareMethod)
                && m.Before.Value is { } bv
                && m.After.Value is { } av)
            {
                parts.Add($"{m.After.ConditionType} ({m.After.CompareMethod}): {FormatNum(bv)} -> {FormatNum(av)}");
            }
            else
            {
                parts.Add($"{m.After.ConditionType}: {FormatQuestConditionRHS(m.Before)} -> {FormatQuestConditionRHS(m.After)}");
            }
        }

        if (stage.Modified.Count > 3)
        {
            parts.Add($"+{IntStr(stage.Modified.Count - 3)} more modified");
        }

        if (stage.Added.Count > 0)
        {
            var preview = string.Join(", ", stage.Added.Take(2).Select(FormatQuestConditionBrief));
            var more = stage.Added.Count > 2 ? $", +{IntStr(stage.Added.Count - 2)} more" : string.Empty;
            parts.Add($"+{IntStr(stage.Added.Count)} added: {preview}{more}");
        }

        if (stage.Removed.Count > 0)
        {
            var preview = string.Join(", ", stage.Removed.Take(2).Select(FormatQuestConditionBrief));
            var more = stage.Removed.Count > 2 ? $", +{IntStr(stage.Removed.Count - 2)} more" : string.Empty;
            parts.Add($"-{IntStr(stage.Removed.Count)} removed: {preview}{more}");
        }

        return $"quests: {stageName} ({string.Join("; ", parts)})";
    }

    private static string FormatQuestConditionBrief(QuestCondition cond)
    {
        var rhs = FormatQuestConditionRHS(cond);
        return rhs.Length > 0 ? $"{cond.ConditionType} {rhs}" : cond.ConditionType;
    }

    private static string FormatQuestConditionRHS(QuestCondition cond)
    {
        if (cond.Value is { } val)
        {
            return !string.IsNullOrWhiteSpace(cond.CompareMethod)
                ? $"{cond.CompareMethod} {FormatNum(val)}"
                : FormatNum(val);
        }

        return cond.Targets.Count > 0
            ? $"[{string.Join(", ", cond.Targets.Take(2))}]"
            : "configured";
    }

    private static string FormatQuestRewardStageDetail(string stageName, QuestRewardStageDiff stage, DiffNameResolver names)
    {
        var parts = new List<string>();
        foreach (var m in stage.Modified.Take(3))
        {
            parts.Add(FormatQuestRewardModification(m, names));
        }

        foreach (var a in stage.AddedOrIncreased.Take(2))
        {
            parts.Add($"{a.Reward.Type} ({FormatQuestRewardValue(a.Reward, names)}): count {IntStr(a.BeforeCount)} -> {IntStr(a.AfterCount)}");
        }

        foreach (var r in stage.RemovedOrDecreased.Take(2))
        {
            parts.Add($"{r.Reward.Type} ({FormatQuestRewardValue(r.Reward, names)}): count {IntStr(r.BeforeCount)} -> {IntStr(r.AfterCount)}");
        }

        var extra = Math.Max(0, stage.Modified.Count - 3)
            + Math.Max(0, stage.AddedOrIncreased.Count - 2)
            + Math.Max(0, stage.RemovedOrDecreased.Count - 2);
        if (extra > 0)
        {
            parts.Add($"+{IntStr(extra)} more");
        }

        return $"quests: {stageName} ({string.Join("; ", parts)})";
    }

    private static string FormatQuestRewardValue(QuestReward reward, DiffNameResolver names)
    {
        if (reward.Items.Count > 0)
        {
            var root = reward.Items[0];
            var qty = root.Upd?.StackObjectsCount ?? 1;
            var valSuffix = reward.Value is { } v && Math.Abs(v - qty) >= 1e-9
                ? $", value={FormatNum(v)}"
                : string.Empty;
            return $"{names.GetItemName(root.Tpl)} x{IntStr(qty)}{valSuffix}";
        }

        if (reward.Value is { } val)
        {
            return FormatNum(val);
        }

        return reward.Target ?? reward.Type;
    }

    private static string FormatQuestRewardModification(QuestRewardModification mod, DiffNameResolver names)
    {
        var beforeVal = FormatQuestRewardValue(mod.Before, names);
        var afterVal = FormatQuestRewardValue(mod.After, names);
        var samePrimary = string.Equals(beforeVal, afterVal, StringComparison.Ordinal);
        var secondary = QuestRewardDeltaDescriber.DescribeSecondaryDeltas(mod.Before, mod.After, includeValueDelta: samePrimary);

        if (!samePrimary)
        {
            if (secondary.Count == 0)
            {
                return $"{mod.After.Type}: {beforeVal} -> {afterVal}";
            }

            var meta = string.Join(", ", secondary.Select(FormatRewardFieldDeltaPlain));
            return $"{mod.After.Type}: {beforeVal} -> {afterVal} ({meta})";
        }

        var deltaText = secondary.Count > 0
            ? string.Join(", ", secondary.Select(FormatRewardFieldDeltaPlain))
            : "modified";
        return string.Equals(afterVal, mod.After.Type, StringComparison.Ordinal)
            ? $"{mod.After.Type}: {deltaText}"
            : $"{mod.After.Type} ({afterVal}): {deltaText}";
    }

    private static string FormatRewardFieldDeltaPlain(QuestRewardFieldDelta delta) =>
        delta.Field is { } field
            ? $"{field} {delta.Before ?? "null"} -> {delta.After ?? "null"}"
            : delta.Note ?? "modified";

    private static string FormatOfferCostSummary(TraderOffer offer, DiffNameResolver names)
    {
        if (offer.BarterGroups.Count == 0 || offer.BarterGroups[0].Count == 0)
        {
            return "free";
        }

        return string.Join(
            " + ",
            offer.BarterGroups[0].Take(2).Select(r => $"{FormatNum(r.Count)} {names.GetItemShortName(r.Tpl)}"));
    }

    private static string FormatTraderOfferDelta(TraderOffer before, TraderOffer after, DiffNameResolver names)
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

        if (before.Upd.BuyRestrictionMax != after.Upd.BuyRestrictionMax)
        {
            parts.Add($"buyLimit {FormatNullableInt(before.Upd.BuyRestrictionMax)} -> {FormatNullableInt(after.Upd.BuyRestrictionMax)}");
        }

        if (before.Upd.StackObjectsCount != after.Upd.StackObjectsCount
            || before.Upd.UnlimitedCount != after.Upd.UnlimitedCount)
        {
            parts.Add($"stock {FormatOfferStock(before.Upd)} -> {FormatOfferStock(after.Upd)}");
        }

        if (before.QuestUnlocks.Count != after.QuestUnlocks.Count
            || !before.QuestUnlocks.SequenceEqual(after.QuestUnlocks))
        {
            parts.Add($"questUnlocks {IntStr(before.QuestUnlocks.Count)} -> {IntStr(after.QuestUnlocks.Count)}");
        }

        if (parts.Count == 0)
        {
            parts.Add($"attachments {IntStr(before.Children.Count)} -> {IntStr(after.Children.Count)}");
        }

        return string.Join("; ", parts);
    }

    private static string FormatOfferStock(TraderOfferUpd upd) =>
        upd.UnlimitedCount == true
            ? "unlimited"
            : FormatNullableInt(upd.StackObjectsCount);

    private static string FormatTraderSuitDelta(TraderSuit before, TraderSuit after)
    {
        var parts = new List<string>();
        if (before.IsActive != after.IsActive)
        {
            parts.Add($"isActive {FormatBool(before.IsActive)} -> {FormatBool(after.IsActive)}");
        }

        if (before.Requirements.LoyaltyLevel != after.Requirements.LoyaltyLevel)
        {
            parts.Add($"LL{IntStr(before.Requirements.LoyaltyLevel)} -> LL{IntStr(after.Requirements.LoyaltyLevel)}");
        }

        if (before.Requirements.ProfileLevel != after.Requirements.ProfileLevel)
        {
            parts.Add($"level {IntStr(before.Requirements.ProfileLevel)} -> {IntStr(after.Requirements.ProfileLevel)}");
        }

        if (!NumericDiffMath.FloatsEqual(before.Requirements.Standing, after.Requirements.Standing))
        {
            parts.Add($"standing {FormatNum(before.Requirements.Standing)} -> {FormatNum(after.Requirements.Standing)}");
        }

        if (parts.Count == 0)
        {
            parts.Add($"itemReqs {IntStr(before.Requirements.ItemRequirements.Count)} -> {IntStr(after.Requirements.ItemRequirements.Count)}");
        }

        return string.Join("; ", parts);
    }

    private static string FormatLocationExitDelta(LocationExitEntry before, LocationExitEntry after)
    {
        var parts = new List<string>();
        if (before.Count != after.Count)
        {
            parts.Add($"count {IntStr(before.Count)} -> {IntStr(after.Count)}");
        }

        if (before.CountPvE != after.CountPvE)
        {
            parts.Add($"countPvE {FormatNullableInt(before.CountPvE)} -> {FormatNullableInt(after.CountPvE)}");
        }

        if (!NumericDiffMath.FloatsEqual(before.Chance, after.Chance))
        {
            parts.Add($"chance {FormatNum(before.Chance)}% -> {FormatNum(after.Chance)}%");
        }

        if (!NumericDiffMath.FloatsEqual(before.ExfiltrationTime, after.ExfiltrationTime))
        {
            parts.Add($"time {FormatNum(before.ExfiltrationTime)}s -> {FormatNum(after.ExfiltrationTime)}s");
        }

        if (parts.Count == 0)
        {
            parts.Add($"passage '{before.PassageRequirement}' -> '{after.PassageRequirement}'");
        }

        return string.Join("; ", parts);
    }

    private static string FormatSecretExitDelta(SecretExitEntry before, SecretExitEntry after)
    {
        var parts = new List<string>();
        if (!NumericDiffMath.FloatsEqual(before.ExfiltrationTime, after.ExfiltrationTime))
        {
            parts.Add($"time {FormatNum(before.ExfiltrationTime)}s -> {FormatNum(after.ExfiltrationTime)}s");
        }

        if (before.EligibleForPmc != after.EligibleForPmc)
        {
            parts.Add($"pmc {FormatBool(before.EligibleForPmc)} -> {FormatBool(after.EligibleForPmc)}");
        }

        if (before.EligibleForScav != after.EligibleForScav)
        {
            parts.Add($"scav {FormatBool(before.EligibleForScav)} -> {FormatBool(after.EligibleForScav)}");
        }

        if (before.EventAvailable != after.EventAvailable)
        {
            parts.Add($"eventAvailable {FormatBool(before.EventAvailable)} -> {FormatBool(after.EventAvailable)}");
        }

        if (parts.Count == 0)
        {
            parts.Add($"timePvE {FormatNullableWeight(before.ExfiltrationTimePvE)} -> {FormatNullableWeight(after.ExfiltrationTimePvE)}");
        }

        return string.Join("; ", parts);
    }

    private static string FormatHideoutAreaDelta(HideoutAreaModification areaMod)
    {
        var parts = new List<string>();
        foreach (var s in areaMod.ScalarChanges)
        {
            parts.Add(FormatScalarChange(s));
        }

        if (areaMod.AddedRequirementsCount > 0 || areaMod.RemovedRequirementsCount > 0)
        {
            parts.Add($"reqs +{IntStr(areaMod.AddedRequirementsCount)}/-{IntStr(areaMod.RemovedRequirementsCount)}");
        }

        if (areaMod.AddedStages.Count > 0)
        {
            parts.Add($"+stages [{string.Join(", ", areaMod.AddedStages)}]");
        }

        if (areaMod.RemovedStages.Count > 0)
        {
            parts.Add($"-stages [{string.Join(", ", areaMod.RemovedStages)}]");
        }

        foreach (var st in areaMod.ModifiedStages.Take(3))
        {
            var stParts = st.ScalarChanges.Select(FormatScalarChange).ToList();
            if (st.AddedRequirementsCount > 0 || st.RemovedRequirementsCount > 0)
            {
                stParts.Add($"reqs +{IntStr(st.AddedRequirementsCount)}/-{IntStr(st.RemovedRequirementsCount)}");
            }

            if (st.AddedBonusesCount > 0 || st.RemovedBonusesCount > 0)
            {
                stParts.Add($"bonuses +{IntStr(st.AddedBonusesCount)}/-{IntStr(st.RemovedBonusesCount)}");
            }

            if (st.AddedImprovementsCount > 0 || st.RemovedImprovementsCount > 0)
            {
                stParts.Add($"improvements +{IntStr(st.AddedImprovementsCount)}/-{IntStr(st.RemovedImprovementsCount)}");
            }

            parts.Add($"stage {st.StageKey}: {string.Join(", ", stParts)}");
        }

        if (areaMod.ModifiedStages.Count > 3)
        {
            parts.Add($"+{IntStr(areaMod.ModifiedStages.Count - 3)} more stage(s)");
        }

        return string.Join("; ", parts);
    }

    private static string FormatHideoutRecipeDelta(
        IReadOnlyList<ScalarFieldChange> scalars,
        int addedReqs,
        int removedReqs)
    {
        var parts = scalars.Select(FormatScalarChange).ToList();
        if (addedReqs > 0 || removedReqs > 0)
        {
            parts.Add($"reqs +{IntStr(addedReqs)}/-{IntStr(removedReqs)}");
        }

        return string.Join("; ", parts);
    }

    private static string FormatHideoutCustomisationDelta(HideoutCustomisationModification custMod)
    {
        var parts = custMod.ScalarChanges.Select(FormatScalarChange).ToList();
        if (custMod.AddedConditionsCount > 0 || custMod.RemovedConditionsCount > 0)
        {
            parts.Add($"conditions +{IntStr(custMod.AddedConditionsCount)}/-{IntStr(custMod.RemovedConditionsCount)}");
        }

        return string.Join("; ", parts);
    }

    private static string FormatMasteringDelta(WeaponMasteringModification mod)
    {
        var parts = mod.ScalarChanges.Select(FormatScalarChange).ToList();
        if (mod.Templates.HasChanges)
        {
            parts.Add($"templates +{IntStr(mod.Templates.Added.Count)}/-{IntStr(mod.Templates.Removed.Count)}");
        }

        return string.Join("; ", parts);
    }

    private static string FormatItemPresetDelta(GlobalItemPresetModification mod)
    {
        var parts = mod.ScalarChanges.Select(FormatScalarChange).ToList();
        foreach (var ch in mod.ItemTreeChanges.Take(3))
        {
            parts.Add(FormatJsonValueChangeInline(ch.Path, ch));
        }

        if (mod.ItemTreeChanges.Count > 3)
        {
            parts.Add($"+{IntStr(mod.ItemTreeChanges.Count - 3)} more tree change(s)");
        }

        return string.Join("; ", parts);
    }

    private static List<string> FormatCappedJsonChanges(string label, IReadOnlyList<JsonValueChange> changes)
    {
        const int MaxDetailLines = 10;
        var details = changes
            .Take(MaxDetailLines)
            .Select(c => $"{label}: {FormatJsonValueChangeInline(c.Path, c)}")
            .ToList();
        if (changes.Count > MaxDetailLines)
        {
            details.Add($"... (+{IntStr(changes.Count - MaxDetailLines)} more)");
        }

        return details;
    }

    private static string FormatJsonChangesPreview(IReadOnlyList<JsonValueChange> changes)
    {
        var preview = string.Join("; ", changes.Take(3).Select(static c => FormatJsonValueChangeInline(c.Path, c)));
        return changes.Count > 3
            ? $"{preview}; +{IntStr(changes.Count - 3)} more"
            : preview;
    }

    private static string FormatJsonChangeForReferencedId(JsonValueChange change, MongoId referencedId)
    {
        if (change.Kind == JsonChangeKind.SetChanged)
        {
            var inAdded = change.SetAdded?.Contains(referencedId) == true;
            var inRemoved = change.SetRemoved?.Contains(referencedId) == true;
            var counts = $"+{IntStr(change.SetAdded?.Count ?? 0)} / -{IntStr(change.SetRemoved?.Count ?? 0)}";
            if (inAdded && !inRemoved)
            {
                return $"{change.Path} (added to set, {counts})";
            }

            if (inRemoved && !inAdded)
            {
                return $"{change.Path} (removed from set, {counts})";
            }
        }

        return FormatJsonValueChangeInline(change.Path, change);
    }

    private static string FormatJsonValueChangeInline(string pathLabel, JsonValueChange change) =>
        change.Kind switch
        {
            JsonChangeKind.Modified =>
                $"{pathLabel}: {FormatJsonPreview(change.BeforeValue)} -> {FormatJsonPreview(change.AfterValue)}",
            JsonChangeKind.Added =>
                $"{pathLabel} (Added: none -> {FormatJsonPreview(change.AfterValue)})",
            JsonChangeKind.Removed =>
                $"{pathLabel} (Removed: {FormatJsonPreview(change.BeforeValue)} -> none)",
            JsonChangeKind.SetChanged =>
                $"{pathLabel} (SetChanged: +{IntStr(change.SetAdded?.Count ?? 0)} / -{IntStr(change.SetRemoved?.Count ?? 0)})",
            JsonChangeKind.MultisetChanged =>
                $"{pathLabel} (MultisetChanged: {FormatMultisetInline(change.MultisetDeltas)})",
            _ => $"{pathLabel} ({change.Kind})",
        };

    private static string FormatMultisetInline(IReadOnlyList<MultisetCountDelta>? deltas)
    {
        if (deltas is null || deltas.Count == 0)
        {
            return "0 deltas";
        }

        var parts = deltas
            .Take(3)
            .Select(static d => $"{TruncatePreview(d.Element, 40)} ({IntStr(d.BeforeCount)} -> {IntStr(d.AfterCount)})");
        var extra = deltas.Count > 3 ? $", +{IntStr(deltas.Count - 3)} more" : string.Empty;
        return string.Join(", ", parts) + extra;
    }

    private static string FormatJsonPreview(JsonElement? element)
    {
        if (element is not { } el)
        {
            return "null";
        }

        return TruncatePreview(LoaderJsonHelpers.CanonicalJsonText(el), 80);
    }

    private static string TruncatePreview(string text, int maxLen) =>
        text.Length <= maxLen ? text : string.Concat(text.AsSpan(0, maxLen - 3), "...");

    private static string FormatPriceDeltaInline(PriceDelta pd)
    {
        var sign = pd.AbsoluteDelta >= 0 ? "+" : string.Empty;
        var pctPart = pd.PercentDelta is { } pct
            ? $", {(pct >= 0 ? "+" : string.Empty)}{FormatNum(pct)}%"
            : string.Empty;
        return $"{FormatNum(pd.Before)} -> {FormatNum(pd.After)} RUB ({sign}{FormatNum(pd.AbsoluteDelta)} RUB{pctPart})";
    }

    private static string FormatOptionalNamedRef(string? displayName, MongoId? id) =>
        displayName is { Length: > 0 } dn
            ? dn
            : (id is { } mid ? mid.Value : "none");

    private static string FormatScalarChange(ScalarFieldChange change) =>
        $"{change.Field}: {change.Before ?? "null"} -> {change.After ?? "null"}";

    private static string FormatNullableWeight(double? value) =>
        value is { } v ? FormatNum(v) : "none";

    private static string FormatNullableInt(int? value) =>
        value is { } v ? IntStr(v) : "none";

    private static string FormatPctRatio(double share) =>
        $"{(share * 100.0).ToString("0.####", CultureInfo.InvariantCulture)}%";

    private static string FormatNum(double value) =>
        value.ToString("0.######", CultureInfo.InvariantCulture);

    private static string IntStr(int value) =>
        value.ToString(CultureInfo.InvariantCulture);

    private static string FormatBool(bool value) =>
        value ? "true" : "false";
}
