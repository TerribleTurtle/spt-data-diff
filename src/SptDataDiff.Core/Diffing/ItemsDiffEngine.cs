using System.Globalization;
using System.Text;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

public static class ItemsDiffEngine
{
    public static ItemsDiffSection Diff(
        SptSnapshot before,
        SptSnapshot after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(names);

        var allIds = new SortedSet<MongoId>(before.Items.Keys);
        foreach (var id in after.Items.Keys)
        {
            allIds.Add(id);
        }

        var added = new List<ItemSummaryEntry>();
        var removed = new List<ItemSummaryEntry>();
        var modified = new List<ItemModification>();

        foreach (var id in allIds)
        {
            if (!filter.Contains(id))
            {
                continue;
            }

            var inBefore = before.Items.TryGetValue(id, out var bItem);
            var inAfter = after.Items.TryGetValue(id, out var aItem);

            if (!inBefore && inAfter)
            {
                added.Add(ToSummary(aItem!, names));
            }
            else if (inBefore && !inAfter)
            {
                removed.Add(ToSummary(bItem!, names));
            }
            else if (inBefore && inAfter)
            {
                var (spineChanges, mirroredChangedProps) = DiffSpine(bItem!, aItem!, names);
                var propsChanges = JsonElementDiffer.DiffItemProps(bItem!.Props, aItem!.Props, mirroredChangedProps);

                if (spineChanges.Count > 0 || propsChanges.Count > 0)
                {
                    modified.Add(new ItemModification(
                        Id: id,
                        Name: aItem.Name,
                        DisplayName: names.GetItemName(id),
                        ShortName: names.GetItemShortName(id),
                        Type: aItem.Type,
                        SpineChanges: spineChanges,
                        PropsChanges: propsChanges));
                }
            }
        }

        return new ItemsDiffSection(added, removed, modified);
    }

    private static ItemSummaryEntry ToSummary(ItemTemplate item, DiffNameResolver names) =>
        new(
            Id: item.Id,
            Name: item.Name,
            DisplayName: names.GetItemName(item.Id),
            ShortName: names.GetItemShortName(item.Id),
            Type: item.Type,
            ParentId: item.ParentId,
            ParentDisplayName: item.ParentId is { } pid ? names.GetItemName(pid) : null);

    private static (List<ScalarFieldChange> SpineChanges, HashSet<string> MirroredPropsToSkip) DiffSpine(
        ItemTemplate before,
        ItemTemplate after,
        DiffNameResolver names)
    {
        var changes = new List<ScalarFieldChange>();
        var skipProps = new HashSet<string>(StringComparer.Ordinal);

        if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal))
        {
            changes.Add(new ScalarFieldChange("Name", before.Name, after.Name));
        }

        if (before.ParentId != after.ParentId)
        {
            changes.Add(new ScalarFieldChange(
                "ParentId",
                FormatMongoRef(before.ParentId, names),
                FormatMongoRef(after.ParentId, names)));
        }

        if (!string.Equals(before.Type, after.Type, StringComparison.Ordinal))
        {
            changes.Add(new ScalarFieldChange("Type", before.Type, after.Type));
        }

        if (before.ProtoId != after.ProtoId)
        {
            changes.Add(new ScalarFieldChange(
                "ProtoId",
                FormatMongoRef(before.ProtoId, names),
                FormatMongoRef(after.ProtoId, names)));
        }

        if (before.Width != after.Width)
        {
            changes.Add(new ScalarFieldChange("Width", FormatNullableInt(before.Width), FormatNullableInt(after.Width)));
            skipProps.Add("Width");
        }

        if (before.Height != after.Height)
        {
            changes.Add(new ScalarFieldChange("Height", FormatNullableInt(before.Height), FormatNullableInt(after.Height)));
            skipProps.Add("Height");
        }

        if (before.QuestItem != after.QuestItem)
        {
            changes.Add(new ScalarFieldChange("QuestItem", FormatNullableBool(before.QuestItem), FormatNullableBool(after.QuestItem)));
            skipProps.Add("QuestItem");
        }

        if (!string.Equals(before.RarityPvE, after.RarityPvE, StringComparison.Ordinal))
        {
            changes.Add(new ScalarFieldChange("RarityPvE", before.RarityPvE, after.RarityPvE));
            skipProps.Add("RarityPvE");
        }

        if (before.MaxUses != after.MaxUses)
        {
            changes.Add(new ScalarFieldChange("MaxUses", FormatNullableInt(before.MaxUses), FormatNullableInt(after.MaxUses)));
            skipProps.Add("MaximumNumberOfUsage");
        }

        if (before.CanSellOnRagfair != after.CanSellOnRagfair)
        {
            changes.Add(new ScalarFieldChange(
                "CanSellOnRagfair",
                FormatNullableBool(before.CanSellOnRagfair),
                FormatNullableBool(after.CanSellOnRagfair)));
            skipProps.Add("CanSellOnRagfair");
        }

        if (before.CanRequireOnRagfair != after.CanRequireOnRagfair)
        {
            changes.Add(new ScalarFieldChange(
                "CanRequireOnRagfair",
                FormatNullableBool(before.CanRequireOnRagfair),
                FormatNullableBool(after.CanRequireOnRagfair)));
            skipProps.Add("CanRequireOnRagfair");
        }

        if (!GridsEqual(before.Grids, after.Grids))
        {
            changes.Add(new ScalarFieldChange("Grids", FormatGrids(before.Grids), FormatGrids(after.Grids)));
        }

        return (changes, skipProps);
    }

    private static bool GridsEqual(IReadOnlyList<GridSummary> left, IReadOnlyList<GridSummary> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var useNamedOrder = HasUniqueNonEmptyGridNames(left) && HasUniqueNonEmptyGridNames(right);
        var normalizedLeft = useNamedOrder ? SortGridsByName(left) : left;
        var normalizedRight = useNamedOrder ? SortGridsByName(right) : right;

        for (var i = 0; i < normalizedLeft.Count; i++)
        {
            var a = normalizedLeft[i];
            var b = normalizedRight[i];
            if (!string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                || a.CellsH != b.CellsH
                || a.CellsV != b.CellsV
                || a.MaxCount != b.MaxCount
                || !NumericDiffMath.NullableFloatsEqual(a.MaxWeight, b.MaxWeight))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasUniqueNonEmptyGridNames(IReadOnlyList<GridSummary> grids)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in grids)
        {
            if (string.IsNullOrEmpty(g.Name) || !seen.Add(g.Name))
            {
                return false;
            }
        }

        return true;
    }

    private static GridSummary[] SortGridsByName(IReadOnlyList<GridSummary> grids) =>
        grids.OrderBy(static g => g.Name, StringComparer.Ordinal).ToArray();

    private static string FormatGrids(IReadOnlyList<GridSummary> grids)
    {
        if (grids.Count == 0)
        {
            return "[]";
        }

        var ordered = HasUniqueNonEmptyGridNames(grids) ? SortGridsByName(grids) : grids;
        var sb = new StringBuilder();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            var g = ordered[i];
            sb.Append(CultureInfo.InvariantCulture, $"{g.Name}:{g.CellsH}x{g.CellsV}");
            if (g.MaxCount is { } mc && mc > 0)
            {
                sb.Append(CultureInfo.InvariantCulture, $"(maxCount={mc})");
            }

            if (g.MaxWeight is { } mw && mw > 0.0)
            {
                sb.Append(CultureInfo.InvariantCulture, $"(maxWeight={mw:G})");
            }
        }

        return sb.ToString();
    }

    private static string? FormatMongoRef(MongoId? id, DiffNameResolver names) =>
        id is { } v ? $"{names.GetItemName(v)} ({v.Value})" : null;

    private static string? FormatNullableInt(int? value) =>
        value?.ToString(CultureInfo.InvariantCulture);

    private static string? FormatNullableBool(bool? value) =>
        value is null ? null : (value.Value ? "true" : "false");
}
