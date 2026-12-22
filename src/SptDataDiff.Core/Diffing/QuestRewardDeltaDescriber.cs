using System.Globalization;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

internal readonly record struct QuestRewardFieldDelta(
    string? Field,
    string? Before,
    string? After,
    string? Note);

internal static class QuestRewardDeltaDescriber
{
    public static List<QuestRewardFieldDelta> DescribeSecondaryDeltas(
        QuestReward before,
        QuestReward after,
        bool includeValueDelta = false)
    {
        var deltas = new List<QuestRewardFieldDelta>();

        if (includeValueDelta && !NumericDiffMath.NullableFloatsEqual(before.Value, after.Value))
        {
            deltas.Add(new QuestRewardFieldDelta(
                "value",
                FormatNullableDouble(before.Value),
                FormatNullableDouble(after.Value),
                null));
        }

        if (before.LoyaltyLevel != after.LoyaltyLevel)
        {
            deltas.Add(new QuestRewardFieldDelta(
                "loyaltyLevel",
                FormatNullableInt(before.LoyaltyLevel),
                FormatNullableInt(after.LoyaltyLevel),
                null));
        }

        if (before.FindInRaid != after.FindInRaid)
        {
            deltas.Add(new QuestRewardFieldDelta(
                "findInRaid",
                FormatNullableBool(before.FindInRaid),
                FormatNullableBool(after.FindInRaid),
                null));
        }

        if (before.IsEncoded != after.IsEncoded)
        {
            deltas.Add(new QuestRewardFieldDelta(
                "isEncoded",
                FormatNullableBool(before.IsEncoded),
                FormatNullableBool(after.IsEncoded),
                null));
        }

        if (before.IsHidden != after.IsHidden)
        {
            deltas.Add(new QuestRewardFieldDelta(
                "isHidden",
                FormatNullableBool(before.IsHidden),
                FormatNullableBool(after.IsHidden),
                null));
        }

        if (before.Unknown != after.Unknown)
        {
            deltas.Add(new QuestRewardFieldDelta(
                "unknown",
                FormatNullableBool(before.Unknown),
                FormatNullableBool(after.Unknown),
                null));
        }

        if (!string.Equals(before.Message, after.Message, StringComparison.Ordinal))
        {
            deltas.Add(new QuestRewardFieldDelta(
                "message",
                FormatNullableString(before.Message),
                FormatNullableString(after.Message),
                null));
        }

        if (!QuestsDiffEngine.NullableSequencesEqual(before.GameMode, after.GameMode))
        {
            deltas.Add(new QuestRewardFieldDelta(
                "gameMode",
                FormatStringList(before.GameMode),
                FormatStringList(after.GameMode),
                null));
        }

        if (!QuestsDiffEngine.NullableSequencesEqual(before.AvailableInGameEditions, after.AvailableInGameEditions))
        {
            deltas.Add(new QuestRewardFieldDelta(
                "availableInGameEditions",
                FormatStringList(before.AvailableInGameEditions),
                FormatStringList(after.AvailableInGameEditions),
                null));
        }

        if (IllustrationConfigsDiffer(before, after))
        {
            deltas.Add(new QuestRewardFieldDelta(null, null, null, "illustrationConfig changed"));
        }

        if (SecondaryItemDetailsDiffer(before.Items, after.Items))
        {
            deltas.Add(new QuestRewardFieldDelta(null, null, null, "item details changed"));
        }

        return deltas;
    }

    private static bool IllustrationConfigsDiffer(QuestReward before, QuestReward after)
    {
        if (before.IllustrationConfig is null != after.IllustrationConfig is null)
        {
            return true;
        }

        return before.IllustrationConfig is { } bIc
            && after.IllustrationConfig is { } aIc
            && !JsonElementDiffer.DeepEqualsNumericAware(bIc, aIc);
    }

    private static bool SecondaryItemDetailsDiffer(
        IReadOnlyList<QuestRewardItemNode> before,
        IReadOnlyList<QuestRewardItemNode> after)
    {
        if (before.Count != after.Count)
        {
            return true;
        }

        if (before.Count == 0)
        {
            return false;
        }

        var bRoot = before[0];
        var aRoot = after[0];
        if (!string.Equals(bRoot.SlotId, aRoot.SlotId, StringComparison.Ordinal)
            || RootNonStackUpdDiffers(bRoot.Upd, aRoot.Upd)
            || bRoot.Children.Count != aRoot.Children.Count)
        {
            return true;
        }

        for (var ci = 0; ci < bRoot.Children.Count; ci++)
        {
            if (!QuestsDiffEngine.RewardNodesEqual(bRoot.Children[ci], aRoot.Children[ci]))
            {
                return true;
            }
        }

        for (var i = 1; i < before.Count; i++)
        {
            if (!QuestsDiffEngine.RewardNodesEqual(before[i], after[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool RootNonStackUpdDiffers(QuestRewardItemUpd? a, QuestRewardItemUpd? b)
    {
        if (ReferenceEquals(a, b))
        {
            return false;
        }

        var nonStackDiffers = a?.SpawnedInSession != b?.SpawnedInSession
            || !string.Equals(a?.FireMode, b?.FireMode, StringComparison.Ordinal)
            || a?.Folded != b?.Folded
            || !NumericDiffMath.NullableFloatsEqual(a?.RepairableDurability, b?.RepairableDurability)
            || !NumericDiffMath.NullableFloatsEqual(a?.RepairableMaxDurability, b?.RepairableMaxDurability);

        if (nonStackDiffers)
        {
            return true;
        }

        return (a is null) != (b is null)
            && (a?.StackObjectsCount ?? 1) == (b?.StackObjectsCount ?? 1);
    }

    private static string FormatNullableDouble(double? value) =>
        value is { } v ? v.ToString("G15", CultureInfo.InvariantCulture) : "null";

    private static string FormatNullableInt(int? value) =>
        value is { } v ? v.ToString(CultureInfo.InvariantCulture) : "null";

    private static string FormatNullableBool(bool? value) =>
        value is { } v ? (v ? "true" : "false") : "null";

    private static string FormatNullableString(string? value) =>
        value is null ? "null" : $"\"{value}\"";

    private static string FormatStringList(IReadOnlyList<string>? values) =>
        values is null ? "null" : $"[{string.Join(", ", values)}]";
}
