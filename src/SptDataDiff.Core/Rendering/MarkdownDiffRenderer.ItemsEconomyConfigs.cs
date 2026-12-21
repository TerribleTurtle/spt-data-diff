using System.Text;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Rendering;

public static partial class MarkdownDiffRenderer
{
    private static void RenderItemsSection(
        StringBuilder sb,
        ItemsDiffSection items,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Items");

        if (items.Added.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Items");
            Line(sb);
            foreach (var item in items.Added)
            {
                var parent = item.ParentId is { } pid
                    ? $", parent: {EscapeInlineText(item.ParentDisplayName ?? pid.Value)} (`{pid.Value}`)"
                    : string.Empty;
                Line(sb, $"- **{EscapeInlineText(item.DisplayName)}** ({EscapeInlineText(item.ShortName)}) - `{item.Id.Value}` [{item.Type}{parent}]");
            }
        }

        if (items.Removed.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Items");
            Line(sb);
            foreach (var item in items.Removed)
            {
                var parent = item.ParentId is { } pid
                    ? $", parent: {EscapeInlineText(item.ParentDisplayName ?? pid.Value)} (`{pid.Value}`)"
                    : string.Empty;
                Line(sb, $"- **{EscapeInlineText(item.DisplayName)}** ({EscapeInlineText(item.ShortName)}) - `{item.Id.Value}` [{item.Type}{parent}]");
            }
        }

        if (items.Reparentings.Count > 0)
        {
            Line(sb);
            Line(sb, "### Parent Hierarchy Migrations");
            Line(sb);
            Line(sb, "_Items whose parent category (`_parent`) changed between versions._");
            Line(sb);
            Line(sb, "| From Parent | To Parent | Items |");
            Line(sb, "|---|---|---|");
            foreach (var group in items.Reparentings)
            {
                var fromCell = FormatParentTableCell(group.BeforeParentId, group.BeforeParentDisplayName);
                var toCell = FormatParentTableCell(group.AfterParentId, group.AfterParentDisplayName);
                Line(sb, $"| {fromCell} | {toCell} | {IntStr(group.ItemCount)} |");
            }
        }

        if (items.BulkPropertyRollups.Count > 0)
        {
            Line(sb);
            Line(sb, "### Bulk Schema Property Rollups");
            Line(sb);
            Line(sb, "_Identical property changes shared by 100+ items are grouped here to reduce noise._");
            Line(sb);
            Line(sb, "| Property | Change | Value | Items |");
            Line(sb, "|---|---|---|---|");
            foreach (var rollup in items.BulkPropertyRollups)
            {
                var propCell = $"`{EscapeTableCell(EscapeInlineCode("_props." + rollup.Path))}`";
                var valueCell = FormatRollupValueCell(rollup, fullMarkdown);
                Line(sb, $"| {propCell} | {rollup.Kind} | {valueCell} | {IntStr(rollup.ItemCount)} |");
            }
        }

        if (items.Modified.Count > 0)
        {
            var rolledUpKeys = new HashSet<PropertyChangeSignatureKey>();
            if (!fullMarkdown && items.BulkPropertyRollups.Count > 0)
            {
                foreach (var rollup in items.BulkPropertyRollups)
                {
                    rolledUpKeys.Add(ItemsDiffEngine.CreateSignatureKey(rollup));
                }
            }

            Line(sb);
            Line(sb, "### Modified Items");
            Line(sb);

            var collapsedBulkOnlyCount = 0;
            foreach (var mod in items.Modified)
            {
                IReadOnlyList<ScalarFieldChange> visibleSpine = rolledUpKeys.Count == 0
                    ? mod.SpineChanges
                    : mod.SpineChanges
                        .Where(sc => !ItemsDiffEngine.TryCreateMirroredSpineSignatureKey(sc, out var key)
                            || !rolledUpKeys.Contains(key))
                        .ToArray();

                IReadOnlyList<JsonValueChange> visibleProps = rolledUpKeys.Count == 0
                    ? mod.PropsChanges
                    : mod.PropsChanges
                        .Where(pc => !rolledUpKeys.Contains(ItemsDiffEngine.CreateSignatureKey(pc)))
                        .ToArray();

                if (!fullMarkdown && visibleSpine.Count == 0 && visibleProps.Count == 0)
                {
                    collapsedBulkOnlyCount++;
                    continue;
                }

                Line(sb, $"- **{EscapeInlineText(mod.DisplayName)}** ({EscapeInlineText(mod.ShortName)}) - `{mod.Id.Value}` [{mod.Type}]");
                foreach (var sc in visibleSpine)
                {
                    Line(sb, $"  - `{EscapeInlineCode(sc.Field)}`: {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                foreach (var pc in visibleProps)
                {
                    Line(sb, $"  - {FormatJsonValueChange("_props." + pc.Path, pc, names, fullMarkdown)}");
                }
            }

            if (collapsedBulkOnlyCount > 0)
            {
                Line(
                    sb,
                    $"- _... {IntStr(collapsedBulkOnlyCount)} item(s) with only bulk rolled-up property changes omitted (pass `--full` to expand)._");
            }
        }
    }

    private static string FormatParentTableCell(MongoId? parentId, string? parentDisplayName) =>
        parentId is { } pid
            ? $"{EscapeTableCell(parentDisplayName ?? pid.Value)} (`{pid.Value}`)"
            : "none";

    private static string FormatRollupValueCell(BulkPropertyRollup rollup, bool fullMarkdown) =>
        rollup.Kind switch
        {
            JsonChangeKind.Added => $"`{EscapeTableCell(FormatJsonPreview(rollup.AfterValue))}`",
            JsonChangeKind.Removed => $"was `{EscapeTableCell(FormatJsonPreview(rollup.BeforeValue))}`",
            JsonChangeKind.Modified =>
                $"`{EscapeTableCell(FormatJsonPreview(rollup.BeforeValue))}` -> `{EscapeTableCell(FormatJsonPreview(rollup.AfterValue))}`",
            JsonChangeKind.SetChanged =>
                $"+{IntStr(rollup.SetAdded?.Count ?? 0)} / -{IntStr(rollup.SetRemoved?.Count ?? 0)}",
            JsonChangeKind.MultisetChanged => EscapeTableCell(FormatMultisetDeltas(rollup.MultisetDeltas, fullMarkdown)),
            _ => rollup.Kind.ToString(),
        };

    private static void RenderEconomySection(StringBuilder sb, EconomyDiffSection econ, bool fullMarkdown)
    {
        Line(sb, "## Economy");

        if (econ.AddedCategories.Count > 0 || econ.RemovedCategories.Count > 0 || econ.ModifiedCategories.Count > 0)
        {
            Line(sb);
            Line(sb, "### Handbook Categories");
            Line(sb);

            var (visibleAddedCats, omittedAddedCats) = ApplyMarkdownCap(econ.AddedCategories, fullMarkdown);
            foreach (var c in visibleAddedCats)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(c.DisplayName)} (`{c.Id.Value}`)");
            }

            AppendOmittedBullet(sb, omittedAddedCats, "Handbook Categories [Added] entry(s)");

            var (visibleRemovedCats, omittedRemovedCats) = ApplyMarkdownCap(econ.RemovedCategories, fullMarkdown);
            foreach (var c in visibleRemovedCats)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(c.DisplayName)} (`{c.Id.Value}`)");
            }

            AppendOmittedBullet(sb, omittedRemovedCats, "Handbook Categories [Removed] entry(s)");

            var (visibleMovedCats, omittedMovedCats) = ApplyMarkdownCap(econ.ModifiedCategories, fullMarkdown);
            foreach (var c in visibleMovedCats)
            {
                var bParent = c.BeforeParentDisplayName ?? c.BeforeParentId?.Value ?? "none";
                var aParent = c.AfterParentDisplayName ?? c.AfterParentId?.Value ?? "none";
                Line(sb, $"- **[Moved]** {EscapeInlineText(c.DisplayName)} (`{c.Id.Value}`): parent `{EscapeInlineCode(bParent)}` -> `{EscapeInlineCode(aParent)}`");
            }

            AppendOmittedBullet(sb, omittedMovedCats, "Handbook Categories [Moved] entry(s)");
        }

        if (econ.AddedHandbookItems.Count > 0 || econ.RemovedHandbookItems.Count > 0 || econ.ModifiedHandbookItems.Count > 0)
        {
            Line(sb);
            Line(sb, "### Handbook Items");
            Line(sb);

            var (visibleAddedHb, omittedAddedHb) = ApplyMarkdownCap(
                econ.AddedHandbookItems,
                fullMarkdown,
                static list => list.OrderByDescending(static i => i.Price).ThenBy(static i => i.Id));
            foreach (var i in visibleAddedHb)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(i.DisplayName)} (`{i.Id.Value}`): {NumStr(i.Price)} RUB in {EscapeInlineText(i.CategoryDisplayName)} (`{i.CategoryId.Value}`)");
            }

            AppendOmittedBullet(sb, omittedAddedHb, "Handbook Items [Added] entry(s)");

            var (visibleRemovedHb, omittedRemovedHb) = ApplyMarkdownCap(
                econ.RemovedHandbookItems,
                fullMarkdown,
                static list => list.OrderByDescending(static i => i.Price).ThenBy(static i => i.Id));
            foreach (var i in visibleRemovedHb)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(i.DisplayName)} (`{i.Id.Value}`): was {NumStr(i.Price)} RUB in {EscapeInlineText(i.CategoryDisplayName)} (`{i.CategoryId.Value}`)");
            }

            AppendOmittedBullet(sb, omittedRemovedHb, "Handbook Items [Removed] entry(s)");

            var (visibleModifiedHb, omittedModifiedHb) = ApplyMarkdownCap(
                econ.ModifiedHandbookItems,
                fullMarkdown,
                static list => list
                    .OrderByDescending(static m => m.CategoryMove is not null ? 1 : 0)
                    .ThenByDescending(static m => Math.Abs(m.PriceChange?.AbsoluteDelta ?? 0.0))
                    .ThenBy(static m => m.Id));
            foreach (var m in visibleModifiedHb)
            {
                var parts = new List<string>(2);
                if (m.CategoryMove is { } mv)
                {
                    var bp = mv.BeforeParentDisplayName ?? mv.BeforeParentId?.Value ?? "none";
                    var ap = mv.AfterParentDisplayName ?? mv.AfterParentId?.Value ?? "none";
                    parts.Add($"category `{EscapeInlineCode(bp)}` -> `{EscapeInlineCode(ap)}`");
                }

                if (m.PriceChange is { } pd)
                {
                    parts.Add($"price {FormatPriceDelta(pd)}");
                }

                Line(sb, $"- **[Modified]** {EscapeInlineText(m.DisplayName)} (`{m.Id.Value}`): {string.Join("; ", parts)}");
            }

            AppendOmittedBullet(sb, omittedModifiedHb, "Handbook Items [Modified] entry(s)");
        }

        if (econ.AddedFleaPrices.Count > 0 || econ.RemovedFleaPrices.Count > 0 || econ.ModifiedFleaPrices.Count > 0)
        {
            Line(sb);
            Line(sb, "### Flea Market Prices");
            Line(sb);

            var (visibleAddedFlea, omittedAddedFlea) = ApplyMarkdownCap(
                econ.AddedFleaPrices,
                fullMarkdown,
                static list => list.OrderByDescending(static f => f.Price).ThenBy(static f => f.Id));
            foreach (var f in visibleAddedFlea)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(f.DisplayName)} (`{f.Id.Value}`): {NumStr(f.Price)} RUB");
            }

            AppendOmittedBullet(sb, omittedAddedFlea, "Flea Market Prices [Added] entry(s)");

            var (visibleRemovedFlea, omittedRemovedFlea) = ApplyMarkdownCap(
                econ.RemovedFleaPrices,
                fullMarkdown,
                static list => list.OrderByDescending(static f => f.Price).ThenBy(static f => f.Id));
            foreach (var f in visibleRemovedFlea)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(f.DisplayName)} (`{f.Id.Value}`): was {NumStr(f.Price)} RUB");
            }

            AppendOmittedBullet(sb, omittedRemovedFlea, "Flea Market Prices [Removed] entry(s)");

            var (visibleModifiedFlea, omittedModifiedFlea) = ApplyMarkdownCap(
                econ.ModifiedFleaPrices,
                fullMarkdown,
                static list => list
                    .OrderByDescending(static f => Math.Abs(f.PriceChange.AbsoluteDelta))
                    .ThenBy(static f => f.Id));
            foreach (var f in visibleModifiedFlea)
            {
                Line(sb, $"- **[Modified]** {EscapeInlineText(f.DisplayName)} (`{f.Id.Value}`): {FormatPriceDelta(f.PriceChange)}");
            }

            AppendOmittedBullet(sb, omittedModifiedFlea, "Flea Market Prices [Modified] entry(s)");
        }
    }

    private static string FormatPriceDelta(PriceDelta pd)
    {
        var sign = pd.AbsoluteDelta >= 0 ? "+" : string.Empty;
        var pctPart = pd.PercentDelta is { } pct
            ? $", {(pct >= 0 ? "+" : string.Empty)}{NumStr(pct)}%"
            : string.Empty;
        return $"{NumStr(pd.Before)} -> {NumStr(pd.After)} RUB ({sign}{NumStr(pd.AbsoluteDelta)} RUB{pctPart})";
    }

    private static void RenderConfigsSection(
        StringBuilder sb,
        ConfigsDiffSection cfg,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Configs");

        if (cfg.AddedFiles.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Config Files");
            Line(sb);
            foreach (var f in cfg.AddedFiles)
            {
                Line(sb, $"- `{EscapeInlineCode(f)}`");
            }
        }

        if (cfg.RemovedFiles.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Config Files");
            Line(sb);
            foreach (var f in cfg.RemovedFiles)
            {
                Line(sb, $"- `{EscapeInlineCode(f)}`");
            }
        }

        foreach (var fileDiff in cfg.ModifiedFiles)
        {
            Line(sb);
            Line(sb, $"### `{EscapeInlineCode(fileDiff.FileName)}`");
            Line(sb);
            foreach (var change in fileDiff.Changes)
            {
                Line(sb, $"- {FormatJsonValueChange(change.Path, change, names, fullMarkdown)}");
            }
        }
    }
}
