using System.Globalization;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Impact;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Rendering;

public static class MarkdownDiffRenderer
{
    public const int DefaultLooseLootMarkdownCap = 25;
    public const int DefaultMarkdownListCap = 25;
    private const int DefaultImpactAlertDetailsCap = 8;
    private const int DefaultProvenancePreviewCap = 3;
    private const int DefaultInlineSetPreviewCap = 10;
    private const int DefaultMultisetPreviewCap = 5;

    public static string Render(DiffReport report, DiffOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Render(report, options.FullMarkdown);
    }

    public static string Render(DiffReport report, bool fullMarkdown = false)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.SchemaVersion != SchemaConstants.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported diff report schemaVersion '{report.SchemaVersion}'. Expected '{SchemaConstants.CurrentSchemaVersion}'.");
        }

        var names = report.NameResolver;
        var sb = new StringBuilder(4096);
        Line(sb, "# SPT Data Diff Report");
        Line(sb);
        Line(sb, $"- **Schema version:** {IntStr(report.SchemaVersion)}");

        if (report.ParentFilters.Count > 0)
        {
            var filters = string.Join(", ", report.ParentFilters.Select(static f => $"`{EscapeInlineCode(f)}`"));
            Line(sb, $"- **Parent filter(s):** {filters}");
        }

        if (report.UnresolvedParentFilters.Count > 0)
        {
            var unresolved = string.Join(", ", report.UnresolvedParentFilters.Select(static f => $"`{EscapeInlineCode(f)}`"));
            Line(sb, $"- **Warning: Unresolved parent filter(s):** {unresolved}");
        }

        Line(sb, FormatReportStatusLine(report));
        Line(sb);

        RenderSummaryTable(sb, report);

        if (report.Impact is { } impact)
        {
            Line(sb);
            RenderImpactSection(sb, impact, names, fullMarkdown);
        }

        if (report.Items is { HasChanges: true } items)
        {
            Line(sb);
            RenderItemsSection(sb, items, names, fullMarkdown);
        }

        if (report.Economy is { HasChanges: true } economy)
        {
            Line(sb);
            RenderEconomySection(sb, economy, fullMarkdown);
        }

        if (report.Configs is { HasChanges: true } configs)
        {
            Line(sb);
            RenderConfigsSection(sb, configs, names, fullMarkdown);
        }

        if (report.Locations is { HasChanges: true } locations)
        {
            Line(sb);
            RenderLocationsSection(sb, locations, names, fullMarkdown);
        }

        if (report.Quests is { HasChanges: true } quests)
        {
            Line(sb);
            RenderQuestsSection(sb, quests, names, fullMarkdown);
        }

        if (report.Traders is { HasChanges: true } traders)
        {
            Line(sb);
            RenderTradersSection(sb, traders, names, fullMarkdown);
        }

        if (report.Hideout is { HasChanges: true } hideout)
        {
            Line(sb);
            RenderHideoutSection(sb, hideout, names, fullMarkdown);
        }

        if (report.Globals is { HasChanges: true } globals)
        {
            Line(sb);
            RenderGlobalsSection(sb, globals, names, fullMarkdown);
        }

        if (report.Bots is { HasChanges: true } bots)
        {
            Line(sb);
            RenderBotsSection(sb, bots, names, fullMarkdown);
        }

        return sb.ToString();
    }

    private static string FormatReportStatusLine(DiffReport report)
    {
        if (report.Impact is { HasAlerts: true } impact)
        {
            var (actionCount, reviewCount, infoCount) = CountAlertTiers(impact.Alerts);
            var breakdown = FormatAlertTierCounts(actionCount, reviewCount, infoCount);
            return report.HasSectionChanges
                ? $"- **Status:** Mod impact alerts ({breakdown}) and game data changes detected."
                : $"- **Status:** Mod impact alerts detected ({breakdown}).";
        }

        if (report.Impact?.ScanWarning is { Length: > 0 })
        {
            return report.HasSectionChanges
                ? "- **Status:** Scan warning (0 mod source or config files scanned) and game data changes detected."
                : "- **Status:** Scan warning detected (0 mod source or config files scanned).";
        }

        return report.HasChangesOrAlerts
            ? "- **Status:** Game data changes detected."
            : "- **Status:** No changes detected.";
    }

    private static (int ActionRequired, int ReviewChanges, int Informational) CountAlertTiers(
        IReadOnlyList<ImpactAlert> alerts)
    {
        var action = 0;
        var review = 0;
        var info = 0;
        foreach (var alert in alerts)
        {
            switch (GetAlertUrgencyTier(alert.Kind))
            {
                case AlertUrgencyTier.ActionRequired:
                    action++;
                    break;
                case AlertUrgencyTier.ReviewChanges:
                    review++;
                    break;
                default:
                    info++;
                    break;
            }
        }

        return (action, review, info);
    }

    private static string FormatAlertTierCounts(int actionCount, int reviewCount, int infoCount) =>
        $"{IntStr(actionCount)} action required, {IntStr(reviewCount)} review, {IntStr(infoCount)} informational";

    private enum AlertUrgencyTier
    {
        ActionRequired = 0,
        ReviewChanges = 1,
        Informational = 2,
    }

    private static AlertUrgencyTier GetAlertUrgencyTier(ImpactAlertKind kind) =>
        kind switch
        {
            ImpactAlertKind.Removed or ImpactAlertKind.BrokenId or ImpactAlertKind.Reparented => AlertUrgencyTier.ActionRequired,
            ImpactAlertKind.Modified => AlertUrgencyTier.ReviewChanges,
            _ => AlertUrgencyTier.Informational,
        };

    private static int GetActionRequiredOrder(ImpactAlertKind kind) =>
        kind switch
        {
            ImpactAlertKind.Removed => 0,
            ImpactAlertKind.BrokenId => 1,
            ImpactAlertKind.Reparented => 2,
            _ => 3,
        };

    private static void RenderSummaryTable(StringBuilder sb, DiffReport report)
    {
        Line(sb, "## Summary");
        Line(sb);
        Line(sb, "| Section | Status |");
        Line(sb, "|---|---|");

        if (report.Impact is { } impact)
        {
            var warningSuffix = (impact.ScanWarning is { Length: > 0 }, impact.WatchProfileWarning is { Length: > 0 }) switch
            {
                (true, true) => " - scan warning, watch profile warning",
                (true, false) => " - scan warning",
                (false, true) => " - watch profile warning",
                _ => string.Empty,
            };
            string summaryText;
            if (impact.Alerts.Count == 0)
            {
                summaryText = $"0 alerts ({IntStr(impact.VerifiedIdCount)}/{IntStr(impact.DistinctReferencedIdCount)} ID(s) verified across {IntStr(impact.ScannedFileCount)} file(s)){warningSuffix}";
            }
            else
            {
                var (actionCount, reviewCount, infoCount) = CountAlertTiers(impact.Alerts);
                summaryText = $"{IntStr(impact.Alerts.Count)} alert(s) ({FormatAlertTierCounts(actionCount, reviewCount, infoCount)}; {IntStr(impact.VerifiedIdCount)}/{IntStr(impact.DistinctReferencedIdCount)} ID(s) verified across {IntStr(impact.ScannedFileCount)} file(s)){warningSuffix}";
            }

            Line(sb, $"| Mod Impact | {summaryText} |");
        }

        if (report.Items is { } items)
        {
            Line(sb, $"| Items | {FormatAddRemoveModStatus(items.Added.Count, items.Removed.Count, items.Modified.Count)} |");
        }

        if (report.Economy is { } econ)
        {
            var status = !econ.HasChanges
                ? "No changes"
                : FormatPartsStatus(
                    ("categories", econ.AddedCategories.Count + econ.RemovedCategories.Count + econ.ModifiedCategories.Count),
                    ("handbook items", econ.AddedHandbookItems.Count + econ.RemovedHandbookItems.Count + econ.ModifiedHandbookItems.Count),
                    ("flea prices", econ.AddedFleaPrices.Count + econ.RemovedFleaPrices.Count + econ.ModifiedFleaPrices.Count));
            Line(sb, $"| Economy | {status} |");
        }

        if (report.Configs is { } cfg)
        {
            Line(sb, $"| Configs | {FormatAddRemoveModStatus(cfg.AddedFiles.Count, cfg.RemovedFiles.Count, cfg.ModifiedFiles.Count, "file")} |");
        }

        if (report.Locations is { } loc)
        {
            Line(sb, $"| Locations | {FormatAddRemoveModStatus(loc.AddedMaps.Count, loc.RemovedMaps.Count, loc.ModifiedMaps.Count, "map")} |");
        }

        if (report.Quests is { } q)
        {
            Line(sb, $"| Quests | {FormatAddRemoveModStatus(q.Added.Count, q.Removed.Count, q.Modified.Count)} |");
        }

        if (report.Traders is { } t)
        {
            Line(sb, $"| Traders | {FormatAddRemoveModStatus(t.Added.Count, t.Removed.Count, t.Modified.Count)} |");
        }

        if (report.Hideout is { } hideout)
        {
            var status = !hideout.HasChanges
                ? "No changes"
                : FormatPartsStatus(
                    ("settings", hideout.SettingsChanges.Count),
                    ("areas", hideout.AddedAreas.Count + hideout.RemovedAreas.Count + hideout.ModifiedAreas.Count),
                    ("recipes", hideout.AddedRecipes.Count + hideout.RemovedRecipes.Count + hideout.ModifiedRecipes.Count),
                    ("scav recipes", hideout.AddedScavRecipes.Count + hideout.RemovedScavRecipes.Count + hideout.ModifiedScavRecipes.Count),
                    ("customisations", hideout.AddedCustomisations.Count + hideout.RemovedCustomisations.Count + hideout.ModifiedCustomisations.Count));
            Line(sb, $"| Hideout | {status} |");
        }

        if (report.Globals is { } globals)
        {
            var status = !globals.HasChanges
                ? "No changes"
                : FormatPartsStatus(
                    ("config properties", globals.ConfigChanges.Count),
                    ("mastering entries", globals.AddedMastering.Count + globals.RemovedMastering.Count + globals.ModifiedMastering.Count),
                    ("item presets", globals.AddedItemPresets.Count + globals.RemovedItemPresets.Count + globals.ModifiedItemPresets.Count),
                    ("bot presets", globals.AddedBotPresets.Count + globals.RemovedBotPresets.Count + globals.ModifiedBotPresets.Count),
                    ("weapon scatterings", globals.AddedWeaponScatterings.Count + globals.RemovedWeaponScatterings.Count + globals.ModifiedWeaponScatterings.Count),
                    ("location infections", globals.LocationInfectionChanges.Count));
            Line(sb, $"| Globals | {status} |");
        }

        if (report.Bots is { } bots)
        {
            var status = !bots.HasChanges
                ? "No changes"
                : FormatPartsStatus(
                    ("core properties", bots.CoreChanges.Count),
                    ("bot types", bots.AddedTypes.Count + bots.RemovedTypes.Count + bots.ModifiedTypes.Count));
            Line(sb, $"| Bots | {status} |");
        }
    }

    private static void RenderImpactSection(
        StringBuilder sb,
        ImpactReport impact,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Mod Impact");
        Line(sb);
        Line(
            sb,
            $"- **Scanned files:** {IntStr(impact.ScannedFileCount)} · **Distinct referenced IDs:** {IntStr(impact.DistinctReferencedIdCount)} · **Verified IDs:** {IntStr(impact.VerifiedIdCount)}");

        if (impact.SuppressedModDeclaredIdCount > 0)
        {
            Line(
                sb,
                $"- **Note:** Suppressed {IntStr(impact.SuppressedModDeclaredIdCount)} mod-declared self-ID(s) from `BrokenId` checks.");
        }

        if (impact.ResolvedSymbolicSummary is { Length: > 0 } resolvedSymbolicSummary)
        {
            Line(sb, $"- **Note:** {EscapeInlineText(resolvedSymbolicSummary)}");
        }

        if (impact.SymbolicReferenceHint is { Length: > 0 } symbolicHint)
        {
            Line(sb, $"- **Hint:** {EscapeInlineText(symbolicHint)}");
        }

        if (impact.ScanWarning is { Length: > 0 } scanWarning)
        {
            Line(sb);
            Line(sb, $"> **Warning:** {EscapeInlineText(scanWarning)}");
        }

        if (impact.WatchProfileWarning is { Length: > 0 } watchProfileWarning)
        {
            Line(sb);
            Line(sb, $"> **Warning:** {EscapeInlineText(watchProfileWarning)}");
        }

        Line(sb);
        Line(sb, "### Alerts");
        Line(sb);

        if (impact.Alerts.Count == 0)
        {
            Line(
                sb,
                impact.ScanWarning is { Length: > 0 }
                    ? "- No impact alerts (warning: 0 source or config files were scanned; see warning above)."
                    : "- No impact alerts.");
        }
        else
        {
            var actionRequired = impact.Alerts
                .Where(static a => GetAlertUrgencyTier(a.Kind) == AlertUrgencyTier.ActionRequired)
                .OrderBy(static a => GetActionRequiredOrder(a.Kind))
                .ToArray();
            var reviewChanges = impact.Alerts
                .Where(static a => GetAlertUrgencyTier(a.Kind) == AlertUrgencyTier.ReviewChanges)
                .ToArray();
            var informational = impact.Alerts
                .Where(static a => GetAlertUrgencyTier(a.Kind) == AlertUrgencyTier.Informational)
                .ToArray();

            var renderedTier = false;
            renderedTier = RenderImpactAlertTier(sb, "Action Required", actionRequired, names, renderedTier, fullMarkdown);
            renderedTier = RenderImpactAlertTier(sb, "Review Changes", reviewChanges, names, renderedTier, fullMarkdown);
            _ = RenderImpactAlertTier(sb, "Informational", informational, names, renderedTier, fullMarkdown);
        }

        if (impact.VerifiedIds.Count > 0)
        {
            Line(sb);
            Line(sb, "### Verified References");
            Line(sb);
            Line(sb, "| ID | Kind | Name | Provenance |");
            Line(sb, "|---|---|---|---|");
            var (visibleVerified, omittedVerified) = ApplyMarkdownCap(impact.VerifiedIds, fullMarkdown);
            foreach (var v in visibleVerified)
            {
                Line(
                    sb,
                    $"| `{v.Id.Value}` | {EscapeTableCell(FormatEntityKindLabel(v.EntityKind))} | {EscapeTableCell(v.DisplayName)} | {EscapeTableCell(FormatProvenanceList(v.Provenance, fullMarkdown))} |");
            }

            if (omittedVerified > 0)
            {
                Line(sb);
                Line(sb, $"_... {IntStr(omittedVerified)} more verified reference(s) omitted (pass `--full` to expand)._");
            }
        }
    }

    private static bool RenderImpactAlertTier(
        StringBuilder sb,
        string tierTitle,
        ImpactAlert[] alerts,
        DiffNameResolver? names,
        bool hasPriorTier,
        bool fullMarkdown)
    {
        if (alerts.Length == 0)
        {
            return hasPriorTier;
        }

        if (hasPriorTier)
        {
            Line(sb);
        }

        Line(sb, $"#### {tierTitle} ({IntStr(alerts.Length)})");
        Line(sb);

        foreach (var kindGroup in alerts.GroupBy(static a => a.Kind))
        {
            var kindAlerts = kindGroup.ToArray();
            var (visibleAlerts, omittedAlerts) = ApplyMarkdownCap(kindAlerts, fullMarkdown);
            foreach (var alert in visibleAlerts)
            {
                var displayName = !string.IsNullOrWhiteSpace(alert.DisplayName)
                    ? alert.DisplayName
                    : MongoId.TryParse(alert.Target, out var targetId) && TryResolveEntityName(targetId, names, out var resolved)
                        ? resolved
                        : null;
                var kindLabel = alert.EntityKind is { Length: > 0 } ek
                    ? FormatEntityKindLabel(ek)
                    : null;
                var label = displayName is { Length: > 0 }
                    ? $" - {EscapeInlineText(displayName)} ({kindLabel ?? "Unknown"})"
                    : kindLabel is { Length: > 0 }
                        ? $" ({kindLabel})"
                        : string.Empty;
                var prov = FormatProvenanceList(alert.Provenance, fullMarkdown);
                Line(sb, $"- **[{alert.Kind}]** `{EscapeInlineCode(alert.Target)}`{label} [{prov}]");

                var orderedDetails = OrderImpactAlertDetails(alert.Details);
                var (visibleDetails, omittedDetails) = ApplyMarkdownCap(
                    orderedDetails,
                    fullMarkdown,
                    cap: DefaultImpactAlertDetailsCap);
                foreach (var detail in visibleDetails)
                {
                    Line(sb, $"  - {EscapeInlineText(detail)}");
                }

                AppendOmittedBullet(sb, omittedDetails, "detail line(s)", "  ");
                Line(sb, $"  - **Fix hint:** {FormatAlertFixHint(alert)}");
            }

            AppendOmittedBullet(sb, omittedAlerts, $"[{kindGroup.Key}] alert(s)");
        }

        return true;
    }

    private static IReadOnlyList<string> OrderImpactAlertDetails(IReadOnlyList<string> details)
    {
        if (details.Count <= 1)
        {
            return details;
        }

        var sawLocation = false;
        var needsReorder = false;
        for (var i = 0; i < details.Count; i++)
        {
            if (IsLocationImpactDetail(details[i]))
            {
                sawLocation = true;
            }
            else if (sawLocation)
            {
                needsReorder = true;
                break;
            }
        }

        return needsReorder
            ? [.. details.OrderBy(static d => IsLocationImpactDetail(d) ? 1 : 0)]
            : details;
    }

    private static bool IsLocationImpactDetail(string detail) =>
        detail.StartsWith("locations (", StringComparison.Ordinal)
        || detail.StartsWith("locations:", StringComparison.Ordinal);

    private static string FormatAlertFixHint(ImpactAlert alert) =>
        alert.Kind switch
        {
            ImpactAlertKind.Removed when string.Equals(alert.EntityKind, "Config", StringComparison.Ordinal) =>
                "Update or remove references to this deleted config file or property in your mod and watch profile.",
            ImpactAlertKind.Removed =>
                "Remove or replace this ID in your mod; it no longer exists in the target SPT version.",
            ImpactAlertKind.BrokenId when string.Equals(alert.EntityKind, "Config", StringComparison.Ordinal) =>
                "Check the `watchedConfigs` path spelling or remove obsolete entries from your watch profile.",
            ImpactAlertKind.BrokenId when MongoId.TryParse(alert.Target, out _) =>
                "Fix the typo if this should be a vanilla SPT ID, or add custom mod-defined IDs to `ignoredIds` in your watch profile.",
            ImpactAlertKind.BrokenId =>
                "Check the spelling of this target in your watch profile or verify the parent node exists in SPT `items.json`.",
            ImpactAlertKind.Reparented =>
                "Verify any parent-category checks, subtree filters, or slot/container rules in your mod still match the new parent.",
            ImpactAlertKind.Modified =>
                "Review the before -> after changes above to confirm your mod's assumptions or overrides are still valid.",
            ImpactAlertKind.NewWatchedDescendant =>
                "Decide whether your mod should also handle or exclude this newly added item under your watched parent.",
            _ => "Review this alert against your mod's behavior in the target SPT version.",
        };

    private static string FormatEntityKindLabel(string entityKind) =>
        entityKind switch
        {
            "CustomizationNode" => "Customization Node",
            "ItemSlot" => "Item Slot",
            "QuestCondition" => "Quest Condition",
            "QuestVariable" => "Quest Variable",
            "StoryChapter" => "Story Chapter",
            "WatchedParent" => "Watched Parent",
            "ItemPrototype" => "Item Prototype",
            "HandbookCategory" => "Handbook Category",
            "HideoutArea" => "Hideout Area",
            "HideoutRecipe" => "Hideout Recipe",
            "HideoutScavRecipe" => "Scav Case Recipe",
            "HideoutCustomisation" => "Hideout Customisation",
            "ItemPreset" => "Item Preset",
            "ParentNode" => "Parent Category",
            _ => entityKind,
        };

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

    private static void RenderLocationsSection(
        StringBuilder sb,
        LocationsDiffSection locations,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Locations");

        if (locations.AddedMaps.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Maps");
            Line(sb);
            var (visibleAddedMaps, omittedAddedMaps) = ApplyMarkdownCap(locations.AddedMaps, fullMarkdown);
            foreach (var m in visibleAddedMaps)
            {
                Line(sb, $"- **{EscapeInlineText(m.DisplayName)}** (`{EscapeInlineCode(m.MapKey)}`, enabled: {BoolStr(m.Enabled)})");
            }

            AppendOmittedBullet(sb, omittedAddedMaps, "Added Maps entry(s)");
        }

        if (locations.RemovedMaps.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Maps");
            Line(sb);
            var (visibleRemovedMaps, omittedRemovedMaps) = ApplyMarkdownCap(locations.RemovedMaps, fullMarkdown);
            foreach (var m in visibleRemovedMaps)
            {
                Line(sb, $"- **{EscapeInlineText(m.DisplayName)}** (`{EscapeInlineCode(m.MapKey)}`, enabled: {BoolStr(m.Enabled)})");
            }

            AppendOmittedBullet(sb, omittedRemovedMaps, "Removed Maps entry(s)");
        }

        foreach (var map in locations.ModifiedMaps)
        {
            Line(sb);
            Line(sb, $"### {EscapeInlineText(map.DisplayName)} (`{EscapeInlineCode(map.MapKey)}`)");
            Line(sb);

            if (map.Base is { HasChanges: true } baseDiff)
            {
                foreach (var sc in baseDiff.ScalarChanges)
                {
                    Line(sb, $"- **Base `{EscapeInlineCode(sc.Field)}`:** {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                AppendMongoIdSetDiffBullet(sb, "Base AccessKeys", baseDiff.AccessKeys, names, fullMarkdown);
                AppendMongoIdSetDiffBullet(sb, "Base AccessKeysPvE", baseDiff.AccessKeysPvE, names, fullMarkdown);

                foreach (var modeDiff in baseDiff.AccessRequirements)
                {
                    foreach (var a in modeDiff.Added)
                    {
                        Line(
                            sb,
                            $"- **Base AccessRequirements `{EscapeInlineCode(modeDiff.Mode)}` [Added]** {EscapeInlineText(a.DisplayName)} (`{a.ItemId.Value}`) x{IntStr(a.Count)}");
                    }

                    foreach (var r in modeDiff.Removed)
                    {
                        Line(
                            sb,
                            $"- **Base AccessRequirements `{EscapeInlineCode(modeDiff.Mode)}` [Removed]** {EscapeInlineText(r.DisplayName)} (`{r.ItemId.Value}`) x{IntStr(r.Count)}");
                    }

                    foreach (var m in modeDiff.Modified)
                    {
                        Line(
                            sb,
                            $"- **Base AccessRequirements `{EscapeInlineCode(modeDiff.Mode)}` [Modified]** {EscapeInlineText(m.DisplayName)} (`{m.ItemId.Value}`): count {IntStr(m.BeforeCount)} -> {IntStr(m.AfterCount)}");
                    }
                }
            }

            if (map.StaticLoot is { HasChanges: true } sl)
            {
                var (visibleAddedCont, omittedAddedCont) = ApplyMarkdownCap(
                    sl.AddedContainers,
                    fullMarkdown,
                    static list => list.OrderByDescending(static c => c.Items.Count).ThenBy(static c => c.ContainerId));
                foreach (var ac in visibleAddedCont)
                {
                    Line(sb, $"- **StaticLoot [Added Container]** {EscapeInlineText(ac.ContainerDisplayName)} (`{ac.ContainerId.Value}`): avg items/container={NumStr(ac.ExpectedItemCount)}, pool entries={IntStr(ac.Items.Count)}");
                }

                AppendOmittedBullet(sb, omittedAddedCont, "StaticLoot [Added Container] entry(s)");

                var (visibleRemovedCont, omittedRemovedCont) = ApplyMarkdownCap(
                    sl.RemovedContainers,
                    fullMarkdown,
                    static list => list.OrderByDescending(static c => c.Items.Count).ThenBy(static c => c.ContainerId));
                foreach (var rc in visibleRemovedCont)
                {
                    Line(sb, $"- **StaticLoot [Removed Container]** {EscapeInlineText(rc.ContainerDisplayName)} (`{rc.ContainerId.Value}`)");
                }

                AppendOmittedBullet(sb, omittedRemovedCont, "StaticLoot [Removed Container] entry(s)");

                var (visibleModCont, omittedModCont) = ApplyMarkdownCap(
                    sl.ModifiedContainers,
                    fullMarkdown,
                    static list => list
                        .OrderByDescending(static c => c.AddedItems.Count + c.RemovedItems.Count + c.ModifiedItems.Count)
                        .ThenBy(static c => c.ContainerId));
                foreach (var mc in visibleModCont)
                {
                    Line(
                        sb,
                        $"- **StaticLoot [Modified Container]** {EscapeInlineText(mc.ContainerDisplayName)} (`{mc.ContainerId.Value}`): avg items/container {NumStr(mc.BeforeExpectedItemCount)} -> {NumStr(mc.AfterExpectedItemCount)}, pool weight {NumStr(mc.BeforeTotalPoolWeight)} -> {NumStr(mc.AfterTotalPoolWeight)}");

                    var (visibleAddedItems, omittedAddedItems) = ApplyMarkdownCap(
                        mc.AddedItems,
                        fullMarkdown,
                        static list => list
                            .OrderByDescending(static i => i.Share)
                            .ThenByDescending(static i => i.RelativeProbability)
                            .ThenBy(static i => i.ItemId));
                    foreach (var ai in visibleAddedItems)
                    {
                        Line(sb, $"  - **[Added]** {EscapeInlineText(ai.DisplayName)} (`{ai.ItemId.Value}`): weight={NumStr(ai.RelativeProbability)}, drop share={PctFromRatio(ai.Share)}");
                    }

                    AppendOmittedBullet(sb, omittedAddedItems, "StaticLoot [Added] item(s)", "  ");

                    var (visibleRemovedItems, omittedRemovedItems) = ApplyMarkdownCap(
                        mc.RemovedItems,
                        fullMarkdown,
                        static list => list
                            .OrderByDescending(static i => i.Share)
                            .ThenByDescending(static i => i.RelativeProbability)
                            .ThenBy(static i => i.ItemId));
                    foreach (var ri in visibleRemovedItems)
                    {
                        Line(sb, $"  - **[Removed]** {EscapeInlineText(ri.DisplayName)} (`{ri.ItemId.Value}`): was weight={NumStr(ri.RelativeProbability)}, drop share={PctFromRatio(ri.Share)}");
                    }

                    AppendOmittedBullet(sb, omittedRemovedItems, "StaticLoot [Removed] item(s)", "  ");

                    var (visibleModItems, omittedModItems) = ApplyMarkdownCap(
                        mc.ModifiedItems,
                        fullMarkdown,
                        static list => list
                            .OrderByDescending(static i => Math.Abs(i.After.Share - i.Before.Share))
                            .ThenByDescending(static i => Math.Abs(i.After.RelativeProbability - i.Before.RelativeProbability))
                            .ThenBy(static i => i.ItemId));
                    foreach (var mi in visibleModItems)
                    {
                        Line(
                            sb,
                            $"  - **[Modified]** {EscapeInlineText(mi.DisplayName)} (`{mi.ItemId.Value}`): weight {NumStr(mi.Before.RelativeProbability)} -> {NumStr(mi.After.RelativeProbability)}, drop share {PctFromRatio(mi.Before.Share)} -> {PctFromRatio(mi.After.Share)}");
                    }

                    AppendOmittedBullet(sb, omittedModItems, "StaticLoot [Modified] item(s)", "  ");
                }

                AppendOmittedBullet(sb, omittedModCont, "StaticLoot [Modified Container] entry(s)");
            }

            if (map.StaticAmmo is { HasChanges: true } sa)
            {
                var (visibleAddedCal, omittedAddedCal) = ApplyMarkdownCap(sa.AddedCalibers, fullMarkdown);
                foreach (var ac in visibleAddedCal)
                {
                    Line(sb, $"- **StaticAmmo [Added Caliber]** `{EscapeInlineCode(ac.Caliber)}` ({IntStr(ac.Items.Count)} item(s))");
                }

                AppendOmittedBullet(sb, omittedAddedCal, "StaticAmmo [Added Caliber] entry(s)");

                var (visibleRemovedCal, omittedRemovedCal) = ApplyMarkdownCap(sa.RemovedCalibers, fullMarkdown);
                foreach (var rc in visibleRemovedCal)
                {
                    Line(sb, $"- **StaticAmmo [Removed Caliber]** `{EscapeInlineCode(rc.Caliber)}`");
                }

                AppendOmittedBullet(sb, omittedRemovedCal, "StaticAmmo [Removed Caliber] entry(s)");

                var (visibleModCal, omittedModCal) = ApplyMarkdownCap(sa.ModifiedCalibers, fullMarkdown);
                foreach (var mc in visibleModCal)
                {
                    Line(sb, $"- **StaticAmmo [Modified Caliber]** `{EscapeInlineCode(mc.Caliber)}`: +{IntStr(mc.AddedItems.Count)} / -{IntStr(mc.RemovedItems.Count)} / ~{IntStr(mc.ModifiedItems.Count)}");
                }

                AppendOmittedBullet(sb, omittedModCal, "StaticAmmo [Modified Caliber] entry(s)");
            }

            if (map.LooseLoot is { HasChanges: true } ll)
            {
                var (visibleAdded, omittedAdded) = ApplyMarkdownCap(
                    ll.AddedSpawnpoints,
                    fullMarkdown,
                    static list => list
                        .OrderByDescending(static sp => sp.Summary.ExpectedSpawns)
                        .ThenByDescending(static sp => sp.Summary.ExpectedUnits)
                        .ThenByDescending(static sp => sp.Summary.SpawnpointCount)
                        .ThenBy(static sp => sp.ItemId),
                    DefaultLooseLootMarkdownCap);

                foreach (var sp in visibleAdded)
                {
                    Line(sb, $"- **LooseLoot [Added]** {EscapeInlineText(sp.DisplayName)} (`{sp.ItemId.Value}`): points={IntStr(sp.Summary.SpawnpointCount)}, avg spawns={NumStr(sp.Summary.ExpectedSpawns)}, avg units={NumStr(sp.Summary.ExpectedUnits)}");
                }

                AppendOmittedBullet(sb, omittedAdded, "LooseLoot [Added] spawnpoint item(s)");

                var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(
                    ll.RemovedSpawnpoints,
                    fullMarkdown,
                    static list => list
                        .OrderByDescending(static sp => sp.Summary.ExpectedSpawns)
                        .ThenByDescending(static sp => sp.Summary.ExpectedUnits)
                        .ThenByDescending(static sp => sp.Summary.SpawnpointCount)
                        .ThenBy(static sp => sp.ItemId),
                    DefaultLooseLootMarkdownCap);

                foreach (var sp in visibleRemoved)
                {
                    Line(sb, $"- **LooseLoot [Removed]** {EscapeInlineText(sp.DisplayName)} (`{sp.ItemId.Value}`): was points={IntStr(sp.Summary.SpawnpointCount)}, avg spawns={NumStr(sp.Summary.ExpectedSpawns)}");
                }

                AppendOmittedBullet(sb, omittedRemoved, "LooseLoot [Removed] spawnpoint item(s)");

                var (visibleModified, omittedModified) = ApplyMarkdownCap(
                    ll.ModifiedSpawnpoints,
                    fullMarkdown,
                    static list => list
                        .OrderByDescending(static sp => Math.Abs(sp.After.ExpectedSpawns - sp.Before.ExpectedSpawns))
                        .ThenByDescending(static sp => Math.Abs(sp.After.ExpectedUnits - sp.Before.ExpectedUnits))
                        .ThenByDescending(static sp => Math.Abs(sp.After.SpawnpointCount - sp.Before.SpawnpointCount))
                        .ThenBy(static sp => sp.ItemId),
                    DefaultLooseLootMarkdownCap);

                foreach (var sp in visibleModified)
                {
                    Line(
                        sb,
                        $"- **LooseLoot [Modified]** {EscapeInlineText(sp.DisplayName)} (`{sp.ItemId.Value}`): points {IntStr(sp.Before.SpawnpointCount)} -> {IntStr(sp.After.SpawnpointCount)}, avg spawns {NumStr(sp.Before.ExpectedSpawns)} -> {NumStr(sp.After.ExpectedSpawns)}, avg units {NumStr(sp.Before.ExpectedUnits)} -> {NumStr(sp.After.ExpectedUnits)}");
                }

                AppendOmittedBullet(sb, omittedModified, "LooseLoot [Modified] spawnpoint item(s)");

                var (visibleAddedForced, omittedAddedForced) = ApplyMarkdownCap(ll.AddedForced, fullMarkdown);
                foreach (var fp in visibleAddedForced)
                {
                    Line(sb, $"- **ForcedLoot [Added]** {EscapeInlineText(fp.DisplayName)} (`{fp.ItemId.Value}`): points={IntStr(fp.Summary.PointCount)}, avg spawns={NumStr(fp.Summary.ExpectedSpawns)}");
                }

                AppendOmittedBullet(sb, omittedAddedForced, "ForcedLoot [Added] item(s)");

                var (visibleRemovedForced, omittedRemovedForced) = ApplyMarkdownCap(ll.RemovedForced, fullMarkdown);
                foreach (var fp in visibleRemovedForced)
                {
                    Line(sb, $"- **ForcedLoot [Removed]** {EscapeInlineText(fp.DisplayName)} (`{fp.ItemId.Value}`): was points={IntStr(fp.Summary.PointCount)}");
                }

                AppendOmittedBullet(sb, omittedRemovedForced, "ForcedLoot [Removed] item(s)");

                var (visibleModForced, omittedModForced) = ApplyMarkdownCap(ll.ModifiedForced, fullMarkdown);
                foreach (var fp in visibleModForced)
                {
                    Line(sb, $"- **ForcedLoot [Modified]** {EscapeInlineText(fp.DisplayName)} (`{fp.ItemId.Value}`): avg spawns {NumStr(fp.Before.ExpectedSpawns)} -> {NumStr(fp.After.ExpectedSpawns)}");
                }

                AppendOmittedBullet(sb, omittedModForced, "ForcedLoot [Modified] item(s)");
            }

            if (map.StaticContainers is { HasChanges: true } scDiff)
            {
                var (visibleWeapons, omittedWeapons) = ApplyMarkdownCap(scDiff.WeaponDeltas, fullMarkdown);
                foreach (var wd in visibleWeapons)
                {
                    Line(sb, $"- **StaticWeapons** {EscapeInlineText(wd.DisplayName)} (`{wd.Weapon.RootTpl.Value}`): count {IntStr(wd.BeforeCount)} -> {IntStr(wd.AfterCount)}");
                }

                AppendOmittedBullet(sb, omittedWeapons, "StaticWeapons entry(s)");

                var (visibleAddedSc, omittedAddedSc) = ApplyMarkdownCap(scDiff.AddedContainers, fullMarkdown);
                foreach (var ac in visibleAddedSc)
                {
                    Line(sb, $"- **StaticContainers [Added]** {EscapeInlineText(ac.DisplayName)} (`{ac.ContainerId.Value}`): containers={IntStr(ac.Summary.TotalCount)}, expected active={NumStr(ac.Summary.SumProbability)}");
                }

                AppendOmittedBullet(sb, omittedAddedSc, "StaticContainers [Added] entry(s)");

                var (visibleRemovedSc, omittedRemovedSc) = ApplyMarkdownCap(scDiff.RemovedContainers, fullMarkdown);
                foreach (var rc in visibleRemovedSc)
                {
                    Line(sb, $"- **StaticContainers [Removed]** {EscapeInlineText(rc.DisplayName)} (`{rc.ContainerId.Value}`): was containers={IntStr(rc.Summary.TotalCount)}");
                }

                AppendOmittedBullet(sb, omittedRemovedSc, "StaticContainers [Removed] entry(s)");

                var (visibleModSc, omittedModSc) = ApplyMarkdownCap(scDiff.ModifiedContainers, fullMarkdown);
                foreach (var mc in visibleModSc)
                {
                    Line(
                        sb,
                        $"- **StaticContainers [Modified]** {EscapeInlineText(mc.DisplayName)} (`{mc.ContainerId.Value}`): containers {IntStr(mc.Before.TotalCount)} -> {IntStr(mc.After.TotalCount)}, expected active {NumStr(mc.Before.SumProbability)} -> {NumStr(mc.After.SumProbability)}");
                }

                AppendOmittedBullet(sb, omittedModSc, "StaticContainers [Modified] entry(s)");

                var (visibleForcedSc, omittedForcedSc) = ApplyMarkdownCap(scDiff.ForcedDeltas, fullMarkdown);
                foreach (var fd in visibleForcedSc)
                {
                    var containerLabel = fd.ContainerDisplayName is { Length: > 0 } cn
                        ? $" in {EscapeInlineText(cn)}"
                        : string.Empty;
                    Line(sb, $"- **StaticForced** {EscapeInlineText(fd.ItemDisplayName)} (`{fd.Forced.ItemTpl.Value}`){containerLabel}: count {IntStr(fd.BeforeCount)} -> {IntStr(fd.AfterCount)}");
                }

                AppendOmittedBullet(sb, omittedForcedSc, "StaticForced entry(s)");
            }

            if (map.BossSpawns is { HasChanges: true } bossDiff)
            {
                AppendBossSpawnsDiff(sb, bossDiff, fullMarkdown);
            }

            if (map.Extracts is { HasChanges: true } extDiff)
            {
                AppendExitListDiff(sb, "Exit", extDiff.Exits, fullMarkdown);
                AppendSecretExitListDiff(sb, extDiff.SecretExits, fullMarkdown);
                AppendExitListDiff(sb, "AllExtracts", extDiff.AllExtracts, fullMarkdown);
            }
        }
    }

    private static void AppendBossSpawnsDiff(StringBuilder sb, BossSpawnsDiff bossDiff, bool fullMarkdown)
    {
        var (visibleAdded, omittedAdded) = ApplyMarkdownCap(bossDiff.Added, fullMarkdown);
        foreach (var a in visibleAdded)
        {
            Line(
                sb,
                $"- **BossSpawn [Added]** `{EscapeInlineCode(a.BossName)}` ({FormatBossSpawnContext(a)}): chance={NumStr(a.BossChance)}%, escort=`{EscapeInlineCode(a.BossEscortType)}` x`{EscapeInlineCode(a.BossEscortAmount)}`, supports={IntStr(a.Supports.Count)}");
        }

        AppendOmittedBullet(sb, omittedAdded, "BossSpawn [Added] entry(s)");

        var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(bossDiff.Removed, fullMarkdown);
        foreach (var r in visibleRemoved)
        {
            Line(
                sb,
                $"- **BossSpawn [Removed]** `{EscapeInlineCode(r.BossName)}` ({FormatBossSpawnContext(r)}): was chance={NumStr(r.BossChance)}%, escort=`{EscapeInlineCode(r.BossEscortType)}` x`{EscapeInlineCode(r.BossEscortAmount)}`, supports={IntStr(r.Supports.Count)}");
        }

        AppendOmittedBullet(sb, omittedRemoved, "BossSpawn [Removed] entry(s)");

        var (visibleModified, omittedModified) = ApplyMarkdownCap(bossDiff.Modified, fullMarkdown);
        foreach (var m in visibleModified)
        {
            Line(
                sb,
                $"- **BossSpawn [Modified]** `{EscapeInlineCode(m.After.BossName)}` ({FormatBossSpawnContext(m.After)}): {FormatBossSpawnDeltaSummary(m.Before, m.After)}");
        }

        AppendOmittedBullet(sb, omittedModified, "BossSpawn [Modified] entry(s)");
    }

    private static string FormatBossSpawnContext(BossSpawnEntry spawn)
    {
        var zone = string.IsNullOrEmpty(spawn.BossZone) ? "any" : EscapeInlineText(spawn.BossZone);
        return string.IsNullOrEmpty(spawn.TriggerId)
            ? $"zone={zone}"
            : $"zone={zone}, trigger={EscapeInlineText(spawn.TriggerId)}";
    }

    private static string FormatBossSpawnDeltaSummary(BossSpawnEntry before, BossSpawnEntry after)
    {
        var parts = new List<string>();
        if (Math.Abs(before.BossChance - after.BossChance) >= 1e-9)
        {
            parts.Add($"chance {NumStr(before.BossChance)}% -> {NumStr(after.BossChance)}%");
        }

        if (!string.Equals(before.BossDifficult, after.BossDifficult, StringComparison.Ordinal))
        {
            parts.Add($"difficulty `{EscapeInlineCode(before.BossDifficult)}` -> `{EscapeInlineCode(after.BossDifficult)}`");
        }

        if (!string.Equals(before.BossEscortType, after.BossEscortType, StringComparison.Ordinal)
            || !string.Equals(before.BossEscortAmount, after.BossEscortAmount, StringComparison.Ordinal)
            || !string.Equals(before.BossEscortDifficult, after.BossEscortDifficult, StringComparison.Ordinal))
        {
            parts.Add($"escort `{EscapeInlineCode(before.BossEscortType)}` x`{EscapeInlineCode(before.BossEscortAmount)}` -> `{EscapeInlineCode(after.BossEscortType)}` x`{EscapeInlineCode(after.BossEscortAmount)}`");
        }

        if (Math.Abs(before.Time - after.Time) >= 1e-9)
        {
            parts.Add($"time {NumStr(before.Time)} -> {NumStr(after.Time)}");
        }

        if (Math.Abs(before.Delay - after.Delay) >= 1e-9)
        {
            parts.Add($"delay {NumStr(before.Delay)} -> {NumStr(after.Delay)}");
        }

        if (before.ForceSpawn != after.ForceSpawn)
        {
            parts.Add($"forceSpawn {BoolStr(before.ForceSpawn)} -> {BoolStr(after.ForceSpawn)}");
        }

        if (before.IgnoreMaxBots != after.IgnoreMaxBots)
        {
            parts.Add($"ignoreMaxBots {BoolStr(before.IgnoreMaxBots)} -> {BoolStr(after.IgnoreMaxBots)}");
        }

        if (before.RandomTimeSpawn != after.RandomTimeSpawn)
        {
            parts.Add($"randomTimeSpawn {BoolStr(before.RandomTimeSpawn)} -> {BoolStr(after.RandomTimeSpawn)}");
        }

        if (before.DependKarma != after.DependKarma)
        {
            parts.Add($"dependKarma {BoolStr(before.DependKarma)} -> {BoolStr(after.DependKarma)}");
        }

        if (before.DependKarmaPvE != after.DependKarmaPvE)
        {
            parts.Add($"dependKarmaPvE {BoolStr(before.DependKarmaPvE)} -> {BoolStr(after.DependKarmaPvE)}");
        }

        if (!string.Equals(before.TriggerName, after.TriggerName, StringComparison.Ordinal))
        {
            parts.Add($"triggerName `{EscapeInlineCode(before.TriggerName)}` -> `{EscapeInlineCode(after.TriggerName)}`");
        }

        if (!before.SpawnModes.SequenceEqual(after.SpawnModes, StringComparer.Ordinal))
        {
            parts.Add($"modes [{string.Join(", ", before.SpawnModes)}] -> [{string.Join(", ", after.SpawnModes)}]");
        }

        if (!BossSupportsEqualForRender(before.Supports, after.Supports))
        {
            parts.Add($"supports {FormatBossSupports(before.Supports)} -> {FormatBossSupports(after.Supports)}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "modified";
    }

    private static bool BossSupportsEqualForRender(IReadOnlyList<BossSupportEntry> left, IReadOnlyList<BossSupportEntry> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].BossEscortType, right[i].BossEscortType, StringComparison.Ordinal)
                || !string.Equals(left[i].BossEscortAmount, right[i].BossEscortAmount, StringComparison.Ordinal)
                || !left[i].BossEscortDifficult.SequenceEqual(right[i].BossEscortDifficult, StringComparer.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string FormatBossSupports(IReadOnlyList<BossSupportEntry> supports) =>
        supports.Count == 0
            ? "[]"
            : $"[{string.Join("; ", supports.Select(static s => $"{EscapeInlineText(s.BossEscortType)} x{EscapeInlineText(s.BossEscortAmount)} ({string.Join("/", s.BossEscortDifficult)})"))}]";

    private static void AppendExitListDiff(StringBuilder sb, string label, LocationExitListDiff diff, bool fullMarkdown)
    {
        var (visibleAdded, omittedAdded) = ApplyMarkdownCap(diff.Added, fullMarkdown);
        foreach (var a in visibleAdded)
        {
            var sideTag = a.Exit.Side is { Length: > 0 } side ? $" [{EscapeInlineText(side)}]" : string.Empty;
            var itemTag = FormatOptionalExitItemTag(a.Exit.RequiredItemId, a.RequiredItemDisplayName, a.Exit.Count);
            Line(
                sb,
                $"- **{label} [Added]** `{EscapeInlineCode(a.Exit.Name)}`{sideTag}: chance={NumStr(a.Exit.Chance)}%, time={NumStr(a.Exit.ExfiltrationTime)}s{itemTag}");
        }

        AppendOmittedBullet(sb, omittedAdded, $"{label} [Added] entry(s)");

        var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(diff.Removed, fullMarkdown);
        foreach (var r in visibleRemoved)
        {
            var sideTag = r.Exit.Side is { Length: > 0 } side ? $" [{EscapeInlineText(side)}]" : string.Empty;
            var itemTag = FormatOptionalExitItemTag(r.Exit.RequiredItemId, r.RequiredItemDisplayName, r.Exit.Count);
            Line(
                sb,
                $"- **{label} [Removed]** `{EscapeInlineCode(r.Exit.Name)}`{sideTag}: was chance={NumStr(r.Exit.Chance)}%, time={NumStr(r.Exit.ExfiltrationTime)}s{itemTag}");
        }

        AppendOmittedBullet(sb, omittedRemoved, $"{label} [Removed] entry(s)");

        var (visibleModified, omittedModified) = ApplyMarkdownCap(diff.Modified, fullMarkdown);
        foreach (var m in visibleModified)
        {
            var sideTag = m.After.Side is { Length: > 0 } side ? $" [{EscapeInlineText(side)}]" : string.Empty;
            Line(
                sb,
                $"- **{label} [Modified]** `{EscapeInlineCode(m.After.Name)}`{sideTag}: {FormatExitDeltaSummary(m)}");
        }

        AppendOmittedBullet(sb, omittedModified, $"{label} [Modified] entry(s)");
    }

    private static string FormatOptionalExitItemTag(MongoId? itemId, string? displayName, int count)
    {
        if (itemId is not { } id)
        {
            return string.Empty;
        }

        var countSuffix = count > 0 ? $" x{IntStr(count)}" : string.Empty;
        return $", item={EscapeInlineText(displayName ?? id.Value)} (`{id.Value}`){countSuffix}";
    }

    private static string FormatExitDeltaSummary(LocationExitModification mod)
    {
        var b = mod.Before;
        var a = mod.After;
        var parts = new List<string>();

        if (Math.Abs(b.Chance - a.Chance) >= 1e-9)
        {
            parts.Add($"chance {NumStr(b.Chance)}% -> {NumStr(a.Chance)}%");
        }

        if (NullableDoublesDiffer(b.ChancePvE, a.ChancePvE))
        {
            parts.Add($"chancePvE `{FormatNullableDoubleRender(b.ChancePvE)}` -> `{FormatNullableDoubleRender(a.ChancePvE)}`");
        }

        if (Math.Abs(b.ExfiltrationTime - a.ExfiltrationTime) >= 1e-9)
        {
            parts.Add($"time {NumStr(b.ExfiltrationTime)}s -> {NumStr(a.ExfiltrationTime)}s");
        }

        if (NullableDoublesDiffer(b.ExfiltrationTimePvE, a.ExfiltrationTimePvE))
        {
            parts.Add($"timePvE `{FormatNullableDoubleRender(b.ExfiltrationTimePvE)}` -> `{FormatNullableDoubleRender(a.ExfiltrationTimePvE)}`");
        }

        if (Math.Abs(b.MinTime - a.MinTime) >= 1e-9 || Math.Abs(b.MaxTime - a.MaxTime) >= 1e-9)
        {
            parts.Add($"window {NumStr(b.MinTime)}-{NumStr(b.MaxTime)}s -> {NumStr(a.MinTime)}-{NumStr(a.MaxTime)}s");
        }

        if (NullableDoublesDiffer(b.MinTimePvE, a.MinTimePvE) || NullableDoublesDiffer(b.MaxTimePvE, a.MaxTimePvE))
        {
            parts.Add($"windowPvE `{FormatNullableDoubleRender(b.MinTimePvE)}`..`{FormatNullableDoubleRender(b.MaxTimePvE)}` -> `{FormatNullableDoubleRender(a.MinTimePvE)}`..`{FormatNullableDoubleRender(a.MaxTimePvE)}`");
        }

        if (b.RequiredItemId != a.RequiredItemId)
        {
            var bItem = b.RequiredItemId is { } bid ? $"{EscapeInlineText(mod.BeforeRequiredItemDisplayName ?? bid.Value)} (`{bid.Value}`)" : "`none`";
            var aItem = a.RequiredItemId is { } aid ? $"{EscapeInlineText(mod.AfterRequiredItemDisplayName ?? aid.Value)} (`{aid.Value}`)" : "`none`";
            parts.Add($"item {bItem} -> {aItem}");
        }
        else if (a.RequiredItemId is { } sameId && (b.Count != a.Count || b.CountPvE != a.CountPvE))
        {
            parts.Add($"item={EscapeInlineText(mod.AfterRequiredItemDisplayName ?? sameId.Value)} (`{sameId.Value}`)");
        }

        if (b.Count != a.Count)
        {
            parts.Add($"count {IntStr(b.Count)} -> {IntStr(a.Count)}");
        }

        if (b.CountPvE != a.CountPvE)
        {
            parts.Add($"countPvE `{FormatNullableIntRender(b.CountPvE)}` -> `{FormatNullableIntRender(a.CountPvE)}`");
        }

        if (!string.Equals(b.PassageRequirement, a.PassageRequirement, StringComparison.Ordinal))
        {
            parts.Add($"requirement `{EscapeInlineCode(b.PassageRequirement)}` -> `{EscapeInlineCode(a.PassageRequirement)}`");
        }

        if (!string.Equals(b.ExfiltrationType, a.ExfiltrationType, StringComparison.Ordinal))
        {
            parts.Add($"type `{EscapeInlineCode(b.ExfiltrationType)}` -> `{EscapeInlineCode(a.ExfiltrationType)}`");
        }

        if (!string.Equals(b.EntryPoints, a.EntryPoints, StringComparison.Ordinal))
        {
            parts.Add($"entryPoints `{EscapeInlineCode(b.EntryPoints)}` -> `{EscapeInlineCode(a.EntryPoints)}`");
        }

        if (!string.Equals(b.SptName, a.SptName, StringComparison.Ordinal))
        {
            parts.Add($"sptName `{FormatNullableScalar(b.SptName)}` -> `{FormatNullableScalar(a.SptName)}`");
        }

        if (!string.Equals(b.RequiredSlot, a.RequiredSlot, StringComparison.Ordinal))
        {
            parts.Add($"slot `{FormatNullableScalar(b.RequiredSlot)}` -> `{FormatNullableScalar(a.RequiredSlot)}`");
        }

        if (!string.Equals(b.RequirementTip, a.RequirementTip, StringComparison.Ordinal))
        {
            parts.Add($"tip `{EscapeInlineCode(b.RequirementTip)}` -> `{EscapeInlineCode(a.RequirementTip)}`");
        }

        if (b.PlayersCount != a.PlayersCount)
        {
            parts.Add($"players {IntStr(b.PlayersCount)} -> {IntStr(a.PlayersCount)}");
        }

        if (b.PlayersCountPvE != a.PlayersCountPvE)
        {
            parts.Add($"playersPvE `{FormatNullableIntRender(b.PlayersCountPvE)}` -> `{FormatNullableIntRender(a.PlayersCountPvE)}`");
        }

        if (b.EventAvailable != a.EventAvailable)
        {
            parts.Add($"eventAvailable {BoolStr(b.EventAvailable)} -> {BoolStr(a.EventAvailable)}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "modified";
    }

    private static void AppendSecretExitListDiff(StringBuilder sb, SecretExitListDiff diff, bool fullMarkdown)
    {
        var (visibleAdded, omittedAdded) = ApplyMarkdownCap(diff.Added, fullMarkdown);
        foreach (var a in visibleAdded)
        {
            var itemTag = a.Exit.ItemId is { } id
                ? $", item={EscapeInlineText(a.ItemDisplayName ?? id.Value)} (`{id.Value}`)"
                : string.Empty;
            Line(
                sb,
                $"- **SecretExit [Added]** `{EscapeInlineCode(a.Exit.Name)}`: time={NumStr(a.Exit.ExfiltrationTime)}s, pmc={BoolStr(a.Exit.EligibleForPmc)}, scav={BoolStr(a.Exit.EligibleForScav)}{itemTag}");
        }

        AppendOmittedBullet(sb, omittedAdded, "SecretExit [Added] entry(s)");

        var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(diff.Removed, fullMarkdown);
        foreach (var r in visibleRemoved)
        {
            var itemTag = r.Exit.ItemId is { } id
                ? $", item={EscapeInlineText(r.ItemDisplayName ?? id.Value)} (`{id.Value}`)"
                : string.Empty;
            Line(
                sb,
                $"- **SecretExit [Removed]** `{EscapeInlineCode(r.Exit.Name)}`: was time={NumStr(r.Exit.ExfiltrationTime)}s{itemTag}");
        }

        AppendOmittedBullet(sb, omittedRemoved, "SecretExit [Removed] entry(s)");

        var (visibleModified, omittedModified) = ApplyMarkdownCap(diff.Modified, fullMarkdown);
        foreach (var m in visibleModified)
        {
            Line(
                sb,
                $"- **SecretExit [Modified]** `{EscapeInlineCode(m.After.Name)}`: {FormatSecretExitDeltaSummary(m)}");
        }

        AppendOmittedBullet(sb, omittedModified, "SecretExit [Modified] entry(s)");
    }

    private static string FormatSecretExitDeltaSummary(SecretExitModification mod)
    {
        var b = mod.Before;
        var a = mod.After;
        var parts = new List<string>();

        if (b.ItemId != a.ItemId)
        {
            var bItem = b.ItemId is { } bid ? $"{EscapeInlineText(mod.BeforeItemDisplayName ?? bid.Value)} (`{bid.Value}`)" : "`none`";
            var aItem = a.ItemId is { } aid ? $"{EscapeInlineText(mod.AfterItemDisplayName ?? aid.Value)} (`{aid.Value}`)" : "`none`";
            parts.Add($"item {bItem} -> {aItem}");
        }
        else if (a.ItemId is { } sameId)
        {
            parts.Add($"item={EscapeInlineText(mod.AfterItemDisplayName ?? sameId.Value)} (`{sameId.Value}`)");
        }

        if (b.EligibleForPmc != a.EligibleForPmc)
        {
            parts.Add($"pmc {BoolStr(b.EligibleForPmc)} -> {BoolStr(a.EligibleForPmc)}");
        }

        if (b.EligibleForScav != a.EligibleForScav)
        {
            parts.Add($"scav {BoolStr(b.EligibleForScav)} -> {BoolStr(a.EligibleForScav)}");
        }

        if (Math.Abs(b.ExfiltrationTime - a.ExfiltrationTime) >= 1e-9)
        {
            parts.Add($"time {NumStr(b.ExfiltrationTime)}s -> {NumStr(a.ExfiltrationTime)}s");
        }

        if (NullableDoublesDiffer(b.ExfiltrationTimePvE, a.ExfiltrationTimePvE))
        {
            parts.Add($"timePvE `{FormatNullableDoubleRender(b.ExfiltrationTimePvE)}` -> `{FormatNullableDoubleRender(a.ExfiltrationTimePvE)}`");
        }

        if (b.EventAvailable != a.EventAvailable)
        {
            parts.Add($"eventAvailable {BoolStr(b.EventAvailable)} -> {BoolStr(a.EventAvailable)}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "modified";
    }

    private static bool NullableDoublesDiffer(double? left, double? right)
    {
        if (left is null && right is null)
        {
            return false;
        }

        if (left is not { } lv || right is not { } rv)
        {
            return true;
        }

        return Math.Abs(lv - rv) >= 1e-9;
    }

    private static string FormatNullableDoubleRender(double? value) =>
        value is { } v ? NumStr(v) : "null";

    private static string FormatNullableIntRender(int? value) =>
        value is { } v ? IntStr(v) : "null";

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

    private static void RenderHideoutSection(
        StringBuilder sb,
        HideoutDiffSection hideout,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Hideout");

        if (hideout.SettingsChanges.Count > 0)
        {
            Line(sb);
            Line(sb, "### Settings");
            Line(sb);
            foreach (var c in hideout.SettingsChanges)
            {
                Line(sb, $"- {FormatJsonValueChange(c.Path, c, names, fullMarkdown)}");
            }
        }

        if (hideout.AddedAreas.Count > 0 || hideout.RemovedAreas.Count > 0 || hideout.ModifiedAreas.Count > 0)
        {
            Line(sb);
            Line(sb, "### Areas");
            Line(sb);

            foreach (var a in hideout.AddedAreas)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(a.DisplayName)} (`{a.Id.Value}`, type={IntStr(a.AreaType)}, stages={IntStr(a.StageCount)}, enabled={BoolStr(a.Enabled)})");
            }

            foreach (var r in hideout.RemovedAreas)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(r.DisplayName)} (`{r.Id.Value}`, type={IntStr(r.AreaType)})");
            }

            foreach (var m in hideout.ModifiedAreas)
            {
                Line(sb, $"- **[Modified]** {EscapeInlineText(m.DisplayName)} (`{m.Id.Value}`, type={IntStr(m.AreaType)})");
                foreach (var sc in m.ScalarChanges)
                {
                    Line(sb, $"  - `{EscapeInlineCode(sc.Field)}`: {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                if (m.AddedRequirementsCount > 0 || m.RemovedRequirementsCount > 0)
                {
                    Line(sb, $"  - Area requirements: +{IntStr(m.AddedRequirementsCount)} / -{IntStr(m.RemovedRequirementsCount)}");
                }

                if (m.AddedStages.Count > 0)
                {
                    Line(sb, $"  - Added stages: {string.Join(", ", m.AddedStages.Select(static s => $"`{EscapeInlineCode(s)}`"))}");
                }

                if (m.RemovedStages.Count > 0)
                {
                    Line(sb, $"  - Removed stages: {string.Join(", ", m.RemovedStages.Select(static s => $"`{EscapeInlineCode(s)}`"))}");
                }

                foreach (var st in m.ModifiedStages)
                {
                    var deltas = new List<string>();
                    foreach (var sc in st.ScalarChanges)
                    {
                        deltas.Add($"`{EscapeInlineCode(sc.Field)}` {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                    }

                    if (st.AddedRequirementsCount > 0 || st.RemovedRequirementsCount > 0)
                    {
                        deltas.Add($"requirements +{IntStr(st.AddedRequirementsCount)}/-{IntStr(st.RemovedRequirementsCount)}");
                    }

                    if (st.AddedBonusesCount > 0 || st.RemovedBonusesCount > 0)
                    {
                        deltas.Add($"bonuses +{IntStr(st.AddedBonusesCount)}/-{IntStr(st.RemovedBonusesCount)}");
                    }

                    if (st.AddedImprovementsCount > 0 || st.RemovedImprovementsCount > 0)
                    {
                        deltas.Add($"improvements +{IntStr(st.AddedImprovementsCount)}/-{IntStr(st.RemovedImprovementsCount)}");
                    }

                    Line(sb, $"  - Stage `{EscapeInlineCode(st.StageKey)}`: {string.Join(", ", deltas)}");
                }
            }
        }

        if (hideout.AddedRecipes.Count > 0 || hideout.RemovedRecipes.Count > 0 || hideout.ModifiedRecipes.Count > 0)
        {
            Line(sb);
            Line(sb, "### Production Recipes");
            Line(sb);

            foreach (var a in hideout.AddedRecipes)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(a.EndProductDisplayName)} (`{a.EndProduct.Value}`) x{IntStr(a.Count)} in {EscapeInlineText(a.AreaDisplayName)} - recipe `{a.Id.Value}` ({NumStr(a.ProductionTime)}s)");
            }

            foreach (var r in hideout.RemovedRecipes)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(r.EndProductDisplayName)} (`{r.EndProduct.Value}`) x{IntStr(r.Count)} in {EscapeInlineText(r.AreaDisplayName)} - recipe `{r.Id.Value}`");
            }

            foreach (var m in hideout.ModifiedRecipes)
            {
                var parts = new List<string>();
                foreach (var sc in m.ScalarChanges)
                {
                    parts.Add($"`{EscapeInlineCode(sc.Field)}` {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                if (m.AddedRequirementsCount > 0 || m.RemovedRequirementsCount > 0)
                {
                    parts.Add($"requirements +{IntStr(m.AddedRequirementsCount)}/-{IntStr(m.RemovedRequirementsCount)}");
                }

                Line(sb, $"- **[Modified]** {EscapeInlineText(m.EndProductDisplayName)} (`{m.EndProduct.Value}`) in {EscapeInlineText(m.AreaDisplayName)} (`{m.Id.Value}`): {string.Join(", ", parts)}");
            }
        }

        if (hideout.AddedScavRecipes.Count > 0 || hideout.RemovedScavRecipes.Count > 0 || hideout.ModifiedScavRecipes.Count > 0)
        {
            Line(sb);
            Line(sb, "### Scav Case Recipes");
            Line(sb);

            foreach (var a in hideout.AddedScavRecipes)
            {
                var label = FormatScavRecipeLabel(a.Id, names);
                var products = FormatScavEndProducts(a.EndProducts);
                var productSuffix = products.Length > 0 ? $", rewards: {products}" : string.Empty;
                Line(sb, $"- **[Added]** {label} ({NumStr(a.ProductionTime)}s{productSuffix})");
            }

            foreach (var r in hideout.RemovedScavRecipes)
            {
                var label = FormatScavRecipeLabel(r.Id, names);
                var products = FormatScavEndProducts(r.EndProducts);
                var productSuffix = products.Length > 0 ? $" (was rewards: {products})" : string.Empty;
                Line(sb, $"- **[Removed]** {label}{productSuffix}");
            }

            foreach (var m in hideout.ModifiedScavRecipes)
            {
                var parts = new List<string>();
                foreach (var sc in m.ScalarChanges)
                {
                    parts.Add($"`{EscapeInlineCode(sc.Field)}` {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                if (m.AddedRequirementsCount > 0 || m.RemovedRequirementsCount > 0)
                {
                    parts.Add($"requirements +{IntStr(m.AddedRequirementsCount)}/-{IntStr(m.RemovedRequirementsCount)}");
                }

                Line(sb, $"- **[Modified]** {FormatScavRecipeLabel(m.Id, names)}: {string.Join(", ", parts)}");
            }
        }

        if (hideout.AddedCustomisations.Count > 0 || hideout.RemovedCustomisations.Count > 0 || hideout.ModifiedCustomisations.Count > 0)
        {
            Line(sb);
            Line(sb, "### Customisations");
            Line(sb);

            foreach (var a in hideout.AddedCustomisations)
            {
                Line(sb, $"- **[Added {EscapeInlineText(a.Kind)}]** {FormatCustomisationSummaryLabel(a, names)} - `{a.Id.Value}` [{EscapeInlineText(a.Type)}]");
            }

            foreach (var r in hideout.RemovedCustomisations)
            {
                Line(sb, $"- **[Removed {EscapeInlineText(r.Kind)}]** {FormatCustomisationSummaryLabel(r, names)} - `{r.Id.Value}` [{EscapeInlineText(r.Type)}]");
            }

            foreach (var m in hideout.ModifiedCustomisations)
            {
                var parts = new List<string>();
                foreach (var sc in m.ScalarChanges)
                {
                    parts.Add($"`{EscapeInlineCode(sc.Field)}` {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                if (m.AddedConditionsCount > 0 || m.RemovedConditionsCount > 0)
                {
                    parts.Add($"conditions +{IntStr(m.AddedConditionsCount)}/-{IntStr(m.RemovedConditionsCount)}");
                }

                Line(sb, $"- **[Modified {EscapeInlineText(m.Kind)}]** {FormatCustomisationModLabel(m, names)} (`{m.Id.Value}`): {string.Join(", ", parts)}");
            }
        }
    }

    private static string FormatScavRecipeLabel(MongoId id, DiffNameResolver? names) =>
        TryResolveEntityName(id, names, out var resolved)
            ? $"{EscapeInlineText(resolved)} (`{id.Value}`)"
            : $"Scav Recipe `{id.Value}`";

    private static string FormatScavEndProducts(IReadOnlyDictionary<string, ScavRecipeProductRange> endProducts) =>
        endProducts.Count == 0
            ? string.Empty
            : string.Join(
                ", ",
                endProducts
                    .OrderBy(static kv => kv.Key, StringComparer.Ordinal)
                    .Select(static kv => $"{EscapeInlineText(kv.Key)}: {IntStr(kv.Value.Min)}..{IntStr(kv.Value.Max)}"));

    private static string FormatCustomisationSummaryLabel(HideoutCustomisationSummaryEntry entry, DiffNameResolver? names)
    {
        var resolvedItem = !string.IsNullOrWhiteSpace(entry.ItemDisplayName)
            ? entry.ItemDisplayName
            : entry.ItemId is { } iid && TryResolveEntityName(iid, names, out var itemName)
                ? itemName
                : TryResolveEntityName(entry.Id, names, out var idName)
                    ? idName
                    : null;

        var baseLabel = resolvedItem is { Length: > 0 }
            ? $"{EscapeInlineText(resolvedItem)} (`{EscapeInlineCode(entry.SystemName)}`)"
            : $"`{EscapeInlineCode(entry.SystemName)}`";

        return entry.AreaDisplayName is { Length: > 0 } area
            ? $"{baseLabel} in {EscapeInlineText(area)}"
            : baseLabel;
    }

    private static string FormatCustomisationModLabel(HideoutCustomisationModification mod, DiffNameResolver? names)
    {
        var resolvedName = !string.IsNullOrWhiteSpace(mod.ItemDisplayName)
            ? mod.ItemDisplayName
            : TryResolveEntityName(mod.Id, names, out var idName)
                ? idName
                : null;

        return resolvedName is { Length: > 0 }
            ? $"{EscapeInlineText(resolvedName)} (`{EscapeInlineCode(mod.SystemName)}`)"
            : $"`{EscapeInlineCode(mod.SystemName)}`";
    }

    private static void RenderGlobalsSection(
        StringBuilder sb,
        GlobalsDiffSection globals,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Globals");

        if (globals.ConfigChanges.Count > 0)
        {
            Line(sb);
            Line(sb, "### Config");
            Line(sb);
            foreach (var c in globals.ConfigChanges)
            {
                Line(sb, $"- {FormatJsonValueChange(c.Path, c, names, fullMarkdown)}");
            }
        }

        if (globals.AddedMastering.Count > 0 || globals.RemovedMastering.Count > 0 || globals.ModifiedMastering.Count > 0)
        {
            Line(sb);
            Line(sb, "### Weapon Mastering");
            Line(sb);

            foreach (var a in globals.AddedMastering)
            {
                Line(sb, $"- **[Added]** `{EscapeInlineCode(a.Name)}`: L2={IntStr(a.Level2)}, L3={IntStr(a.Level3)}, templates={IntStr(a.Templates.Count)}");
            }

            foreach (var r in globals.RemovedMastering)
            {
                Line(sb, $"- **[Removed]** `{EscapeInlineCode(r.Name)}`");
            }

            foreach (var m in globals.ModifiedMastering)
            {
                var parts = new List<string>();
                foreach (var sc in m.ScalarChanges)
                {
                    parts.Add($"`{EscapeInlineCode(sc.Field)}` {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                if (m.Templates.HasChanges)
                {
                    var templateDetail = FormatMongoIdSetInlineDetails(m.Templates.Added, m.Templates.Removed, names, fullMarkdown);
                    var suffix = templateDetail.Length > 0 ? $" ({templateDetail})" : string.Empty;
                    parts.Add($"templates +{IntStr(m.Templates.Added.Count)}/-{IntStr(m.Templates.Removed.Count)}{suffix}");
                }

                Line(sb, $"- **[Modified]** `{EscapeInlineCode(m.Name)}`: {string.Join(", ", parts)}");
            }
        }

        if (globals.AddedItemPresets.Count > 0 || globals.RemovedItemPresets.Count > 0 || globals.ModifiedItemPresets.Count > 0)
        {
            Line(sb);
            Line(sb, "### Item Presets");
            Line(sb);

            foreach (var a in globals.AddedItemPresets)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(a.DisplayName)} (`{a.Id.Value}`)");
            }

            foreach (var r in globals.RemovedItemPresets)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(r.DisplayName)} (`{r.Id.Value}`)");
            }

            foreach (var m in globals.ModifiedItemPresets)
            {
                Line(sb, $"- **[Modified]** {EscapeInlineText(m.DisplayName)} (`{m.Id.Value}`)");
                foreach (var sc in m.ScalarChanges)
                {
                    Line(sb, $"  - `{EscapeInlineCode(sc.Field)}`: {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                foreach (var tc in m.ItemTreeChanges)
                {
                    Line(sb, $"  - {FormatJsonValueChange("_items" + tc.Path, tc, names, fullMarkdown)}");
                }
            }
        }

        if (globals.AddedBotPresets.Count > 0 || globals.RemovedBotPresets.Count > 0 || globals.ModifiedBotPresets.Count > 0)
        {
            Line(sb);
            Line(sb, "### Bot Presets");
            Line(sb);

            foreach (var a in globals.AddedBotPresets)
            {
                Line(sb, $"- **[Added]** `{EscapeInlineCode(a)}`");
            }

            foreach (var r in globals.RemovedBotPresets)
            {
                Line(sb, $"- **[Removed]** `{EscapeInlineCode(r)}`");
            }

            foreach (var m in globals.ModifiedBotPresets)
            {
                Line(sb, $"- **[Modified]** `{EscapeInlineCode(m.Key)}` ({IntStr(m.Changes.Count)} change(s))");
                foreach (var c in m.Changes)
                {
                    Line(sb, $"  - {FormatJsonValueChange(c.Path, c, names, fullMarkdown)}");
                }
            }
        }

        if (globals.AddedWeaponScatterings.Count > 0 || globals.RemovedWeaponScatterings.Count > 0 || globals.ModifiedWeaponScatterings.Count > 0)
        {
            Line(sb);
            Line(sb, "### Weapon Scatterings");
            Line(sb);

            foreach (var a in globals.AddedWeaponScatterings)
            {
                Line(sb, $"- **[Added]** `{EscapeInlineCode(a.Name)}`: 1m={NumStr(a.PriorityScatter1Meter)}, 10m={NumStr(a.PriorityScatter10Meter)}, 100m={NumStr(a.PriorityScatter100Meter)}");
            }

            foreach (var r in globals.RemovedWeaponScatterings)
            {
                Line(sb, $"- **[Removed]** `{EscapeInlineCode(r.Name)}`");
            }

            foreach (var m in globals.ModifiedWeaponScatterings)
            {
                var parts = m.ScalarChanges.Select(sc =>
                    $"`{EscapeInlineCode(sc.Field)}` {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                Line(sb, $"- **[Modified]** `{EscapeInlineCode(m.Name)}`: {string.Join(", ", parts)}");
            }
        }

        if (globals.LocationInfectionChanges.Count > 0)
        {
            Line(sb);
            Line(sb, "### Location Infection");
            Line(sb);
            foreach (var sc in globals.LocationInfectionChanges)
            {
                Line(sb, $"- `{EscapeInlineCode(sc.Field)}`: {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
            }
        }
    }

    private static void RenderBotsSection(
        StringBuilder sb,
        BotsDiffSection bots,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Bots");

        if (bots.CoreChanges.Count > 0)
        {
            Line(sb);
            Line(sb, "### `core.json`");
            Line(sb);
            var (visibleCore, omittedCore) = ApplyMarkdownCap(bots.CoreChanges, fullMarkdown);
            foreach (var c in visibleCore)
            {
                Line(sb, $"- {FormatJsonValueChange(c.Path, c, names, fullMarkdown)}");
            }

            AppendOmittedBullet(sb, omittedCore, "bot core property change(s)");
        }

        if (bots.AddedTypes.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Bot Types");
            Line(sb);
            var (visibleAdded, omittedAdded) = ApplyMarkdownCap(bots.AddedTypes, fullMarkdown);
            foreach (var a in visibleAdded)
            {
                Line(sb, $"- `{EscapeInlineCode(a.BotType)}` (equipmentSlots={IntStr(a.EquipmentSlotCount)}, ammoCalibers={IntStr(a.AmmoCaliberCount)}, moddedParents={IntStr(a.ModdedParentCount)})");
            }

            AppendOmittedBullet(sb, omittedAdded, "Added Bot Types entry(s)");
        }

        if (bots.RemovedTypes.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Bot Types");
            Line(sb);
            var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(bots.RemovedTypes, fullMarkdown);
            foreach (var r in visibleRemoved)
            {
                Line(sb, $"- `{EscapeInlineCode(r.BotType)}`");
            }

            AppendOmittedBullet(sb, omittedRemoved, "Removed Bot Types entry(s)");
        }

        var (visibleModifiedTypes, omittedModifiedTypes) = ApplyMarkdownCap(
            bots.ModifiedTypes,
            fullMarkdown,
            static list => list
                .OrderByDescending(static m =>
                    m.HealthChanges.Count
                    + m.ExperienceChanges.Count
                    + m.ChanceChanges.Count
                    + m.PoolChanges.Count
                    + m.ModChanges.Count
                    + m.GenerationWeightChanges.Count
                    + m.SkillChanges.Count)
                .ThenBy(static m => m.BotType, StringComparer.Ordinal));

        foreach (var mod in visibleModifiedTypes)
        {
            Line(sb);
            Line(sb, $"### `{EscapeInlineCode(mod.BotType)}`");
            Line(sb);

            var (visibleHealth, omittedHealth) = ApplyMarkdownCap(mod.HealthChanges, fullMarkdown);
            foreach (var hc in visibleHealth)
            {
                Line(sb, $"- **Health `{EscapeInlineCode(hc.Field)}`:** `{FormatNullableScalar(hc.Before)}` -> `{FormatNullableScalar(hc.After)}`");
            }

            AppendOmittedBullet(sb, omittedHealth, "bot health change(s)");

            var (visibleExp, omittedExp) = ApplyMarkdownCap(mod.ExperienceChanges, fullMarkdown);
            foreach (var ec in visibleExp)
            {
                Line(sb, $"- **Experience** {FormatJsonValueChange(ec.Path, ec, names, fullMarkdown)}");
            }

            AppendOmittedBullet(sb, omittedExp, "bot experience change(s)");

            var (visibleChances, omittedChances) = ApplyMarkdownCap(mod.ChanceChanges, fullMarkdown);
            foreach (var cc in visibleChances)
            {
                Line(sb, $"- **Chances `{EscapeInlineCode(cc.Field)}`:** `{FormatNullableScalar(cc.Before)}` -> `{FormatNullableScalar(cc.After)}`");
            }

            AppendOmittedBullet(sb, omittedChances, "bot chance change(s)");

            var (visiblePools, omittedPools) = ApplyMarkdownCap(
                mod.PoolChanges,
                fullMarkdown,
                static list => list
                    .OrderByDescending(static pc => GetBotPoolWeightMagnitude(pc))
                    .ThenBy(static pc => pc.PoolKind, StringComparer.Ordinal)
                    .ThenBy(static pc => pc.GroupKey, StringComparer.Ordinal)
                    .ThenBy(static pc => pc.ItemId));
            foreach (var pc in visiblePools)
            {
                var weightDesc = (pc.BeforeWeight, pc.AfterWeight) switch
                {
                    (null, { } aw) => $"added (weight={NumStr(aw)})",
                    ({ } bw, null) => $"removed (was weight={NumStr(bw)})",
                    ({ } bw, { } aw) => $"weight {NumStr(bw)} -> {NumStr(aw)}",
                    _ => "changed",
                };
                Line(sb, $"- **{EscapeInlineText(pc.PoolKind)} `{EscapeInlineCode(pc.GroupKey)}`:** {EscapeInlineText(pc.DisplayName)} (`{pc.ItemId.Value}`) {weightDesc}");
            }

            AppendOmittedBullet(sb, omittedPools, "bot pool change(s)");

            var (visibleMods, omittedMods) = ApplyMarkdownCap(
                mod.ModChanges,
                fullMarkdown,
                static list => list
                    .OrderByDescending(static mc => mc.ModItems.Added.Count + mc.ModItems.Removed.Count)
                    .ThenBy(static mc => mc.ParentItemId)
                    .ThenBy(static mc => mc.SlotName, StringComparer.Ordinal));
            foreach (var mc in visibleMods)
            {
                var modDetails = FormatMongoIdSetInlineDetails(mc.ModItems.Added, mc.ModItems.Removed, names, fullMarkdown);
                var suffix = modDetails.Length > 0 ? $" ({modDetails})" : string.Empty;
                Line(sb, $"- **Mods** {EscapeInlineText(mc.ParentDisplayName)} (`{mc.ParentItemId.Value}`) `{EscapeInlineCode(mc.SlotName)}`: +{IntStr(mc.ModItems.Added.Count)} / -{IntStr(mc.ModItems.Removed.Count)}{suffix}");
            }

            AppendOmittedBullet(sb, omittedMods, "bot mod slot change(s)");

            var (visibleGen, omittedGen) = ApplyMarkdownCap(mod.GenerationWeightChanges, fullMarkdown);
            foreach (var gc in visibleGen)
            {
                Line(sb, $"- **Generation `{EscapeInlineCode(gc.Field)}`:** `{FormatNullableScalar(gc.Before)}` -> `{FormatNullableScalar(gc.After)}`");
            }

            AppendOmittedBullet(sb, omittedGen, "bot generation weight change(s)");

            var (visibleSkills, omittedSkills) = ApplyMarkdownCap(mod.SkillChanges, fullMarkdown);
            foreach (var sc in visibleSkills)
            {
                Line(sb, $"- **Skills `{EscapeInlineCode(sc.Field)}`:** `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
            }

            AppendOmittedBullet(sb, omittedSkills, "bot skill change(s)");
        }

        if (omittedModifiedTypes > 0)
        {
            Line(sb);
            Line(sb, $"_... {IntStr(omittedModifiedTypes)} more modified bot type(s) omitted (pass `--full` to expand)._");
        }
    }

    private static double GetBotPoolWeightMagnitude(BotPoolItemDelta delta) =>
        (delta.BeforeWeight, delta.AfterWeight) switch
        {
            ({ } bw, { } aw) => Math.Abs(aw - bw),
            (null, { } aw) => Math.Abs(aw),
            ({ } bw, null) => Math.Abs(bw),
            _ => 0.0,
        };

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
            Line(sb, $"  - **[Modified]** `{EscapeInlineCode(mod.After.Type)}`: {FormatQuestRewardValue(mod.Before, names)} -> {FormatQuestRewardValue(mod.After, names)}");
        }

        AppendOmittedBullet(sb, omittedModified, $"{stageName} [Modified] reward(s)", "  ");
    }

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

    private static void AppendMongoIdSetDiffBullet(
        StringBuilder sb,
        string label,
        MongoIdSetDiff diff,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        if (!diff.HasChanges)
        {
            return;
        }

        var detail = FormatMongoIdSetInlineDetails(diff.Added, diff.Removed, names, fullMarkdown);
        Line(sb, $"- **{label}:** {detail}");
    }

    private static string FormatMongoIdSetInlineDetails(
        IReadOnlyList<MongoId>? added,
        IReadOnlyList<MongoId>? removed,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        var parts = new List<string>(2);
        if (added is { Count: > 0 })
        {
            parts.Add($"added: {FormatResolvedIdList(added, names, fullMarkdown)}");
        }

        if (removed is { Count: > 0 })
        {
            parts.Add($"removed: {FormatResolvedIdList(removed, names, fullMarkdown)}");
        }

        return string.Join("; ", parts);
    }

    private static string FormatResolvedIdList(
        IReadOnlyList<MongoId> ids,
        DiffNameResolver? names,
        bool fullMarkdown,
        int inlineCap = DefaultInlineSetPreviewCap)
    {
        var (visible, omitted) = ApplyMarkdownCap(ids, fullMarkdown, cap: inlineCap);
        var rendered = string.Join(", ", visible.Select(id => FormatResolvedMongoId(id, names)));
        return omitted > 0
            ? $"{rendered}, ... +{IntStr(omitted)} more (pass `--full` to expand)"
            : rendered;
    }

    private static string FormatResolvedMongoId(MongoId id, DiffNameResolver? names) =>
        TryResolveEntityName(id, names, out var displayName)
            ? $"{EscapeInlineText(displayName)} (`{id.Value}`)"
            : $"`{id.Value}`";

    private static bool TryResolveEntityName(MongoId id, DiffNameResolver? names, out string displayName)
    {
        if (names is null)
        {
            displayName = string.Empty;
            return false;
        }

        var afterCandidate = names.After.GetConditionTargetName(string.Empty, id.Value);
        if (!string.IsNullOrWhiteSpace(afterCandidate) && !string.Equals(afterCandidate, id.Value, StringComparison.Ordinal))
        {
            displayName = afterCandidate;
            return true;
        }

        var beforeCandidate = names.Before.GetConditionTargetName(string.Empty, id.Value);
        if (!string.IsNullOrWhiteSpace(beforeCandidate) && !string.Equals(beforeCandidate, id.Value, StringComparison.Ordinal))
        {
            displayName = beforeCandidate;
            return true;
        }

        displayName = string.Empty;
        return false;
    }

    private static string FormatScalarValue(string? value, DiffNameResolver? names)
    {
        if (value is null)
        {
            return "`null`";
        }

        if (names is not null
            && MongoId.TryParse(value, out var id)
            && TryResolveEntityName(id, names, out var displayName))
        {
            return $"{EscapeInlineText(displayName)} (`{id.Value}`)";
        }

        return $"`{EscapeInlineCode(value)}`";
    }

    private static string FormatJsonValueChange(
        string fullPath,
        JsonValueChange change,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        var codePath = $"`{EscapeInlineCode(fullPath)}`";
        return change.Kind switch
        {
            JsonChangeKind.Added =>
                $"{codePath} (**Added**): {FormatJsonValuePreview(change.AfterValue, names)}",
            JsonChangeKind.Removed =>
                $"{codePath} (**Removed**): was {FormatJsonValuePreview(change.BeforeValue, names)}",
            JsonChangeKind.Modified =>
                $"{codePath} (**Modified**): {FormatJsonValuePreview(change.BeforeValue, names)} -> {FormatJsonValuePreview(change.AfterValue, names)}",
            JsonChangeKind.SetChanged => FormatSetChangedValue(codePath, change, names, fullMarkdown),
            JsonChangeKind.MultisetChanged =>
                $"{codePath} (**MultisetChanged**): {FormatMultisetDeltas(change.MultisetDeltas, fullMarkdown)}",
            _ => $"{codePath} (**{change.Kind}**)",
        };
    }

    private static string FormatSetChangedValue(
        string codePath,
        JsonValueChange change,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        var summary = $"{codePath} (**SetChanged**): +{IntStr(change.SetAdded?.Count ?? 0)} / -{IntStr(change.SetRemoved?.Count ?? 0)}";
        var detail = FormatMongoIdSetInlineDetails(change.SetAdded, change.SetRemoved, names, fullMarkdown);
        return detail.Length > 0 ? $"{summary} ({detail})" : summary;
    }

    private static string FormatJsonValuePreview(JsonElement? element, DiffNameResolver? names)
    {
        var preview = $"`{FormatJsonPreview(element)}`";
        if (names is not null
            && element is { ValueKind: JsonValueKind.String } el
            && MongoId.TryParse(el.GetString(), out var id)
            && TryResolveEntityName(id, names, out var displayName))
        {
            return $"{preview} ({EscapeInlineText(displayName)})";
        }

        return preview;
    }

    private static string FormatMultisetDeltas(IReadOnlyList<MultisetCountDelta>? deltas, bool fullMarkdown)
    {
        if (deltas is null || deltas.Count == 0)
        {
            return "0 deltas";
        }

        var (visible, omitted) = ApplyMarkdownCap(deltas, fullMarkdown, cap: DefaultMultisetPreviewCap);
        var rendered = string.Join(
            ", ",
            visible.Select(static d => $"`{EscapeInlineCode(Truncate(d.Element, 60))}` ({IntStr(d.BeforeCount)} -> {IntStr(d.AfterCount)})"));
        return omitted > 0
            ? $"{rendered}, ... +{IntStr(omitted)} more (pass `--full` to expand)"
            : rendered;
    }

    private static (IEnumerable<T> Visible, int OmittedCount) ApplyMarkdownCap<T>(
        IReadOnlyList<T> items,
        bool fullMarkdown,
        Func<IReadOnlyList<T>, IEnumerable<T>>? topMoversOrder = null,
        int cap = DefaultMarkdownListCap)
    {
        if (fullMarkdown || items.Count <= cap)
        {
            return (items, 0);
        }

        var ordered = topMoversOrder is not null ? topMoversOrder(items) : items;
        return (ordered.Take(cap), items.Count - cap);
    }

    private static void AppendOmittedBullet(StringBuilder sb, int omittedCount, string label, string indent = "")
    {
        if (omittedCount > 0)
        {
            Line(sb, $"{indent}- _... {IntStr(omittedCount)} more {label} omitted (pass `--full` to expand)._");
        }
    }

    private static string FormatJsonPreview(JsonElement? element)
    {
        if (element is not { } el)
        {
            return "null";
        }

        var text = LoaderJsonHelpers.CanonicalJsonText(el);
        return EscapeInlineCode(Truncate(text, 120));
    }

    private static string FormatPriceDelta(PriceDelta pd)
    {
        var sign = pd.AbsoluteDelta >= 0 ? "+" : string.Empty;
        var pctPart = pd.PercentDelta is { } pct
            ? $", {(pct >= 0 ? "+" : string.Empty)}{NumStr(pct)}%"
            : string.Empty;
        return $"{NumStr(pd.Before)} -> {NumStr(pd.After)} RUB ({sign}{NumStr(pd.AbsoluteDelta)} RUB{pctPart})";
    }

    private static string FormatProvenanceList(IReadOnlyList<SourceProvenance> provenance, bool fullMarkdown)
    {
        if (provenance.Count == 0)
        {
            return "unknown";
        }

        if (fullMarkdown || provenance.Count <= DefaultProvenancePreviewCap)
        {
            return string.Join(
                ", ",
                provenance.Select(static p => p.Line is { } ln ? $"{p.Source}:{IntStr(ln)}" : p.Source));
        }

        var formatted = provenance
            .Take(DefaultProvenancePreviewCap)
            .Select(static p => p.Line is { } ln ? $"{p.Source}:{IntStr(ln)}" : p.Source);

        return $"{string.Join(", ", formatted)} (+{IntStr(provenance.Count - DefaultProvenancePreviewCap)} more)";
    }

    private static string FormatAddRemoveModStatus(int added, int removed, int modified, string? noun = null)
    {
        if (added == 0 && removed == 0 && modified == 0)
        {
            return "No changes";
        }

        var unit = noun is { Length: > 0 } ? $" {noun}(s)" : string.Empty;
        var parts = new List<string>(3);
        if (added > 0)
        {
            parts.Add($"{IntStr(added)} added");
        }

        if (removed > 0)
        {
            parts.Add($"{IntStr(removed)} removed");
        }

        if (modified > 0)
        {
            parts.Add($"{IntStr(modified)} modified");
        }

        return string.Join(", ", parts) + unit;
    }

    private static string FormatPartsStatus(params (string Label, int Count)[] parts)
    {
        var active = parts
            .Where(static p => p.Count > 0)
            .Select(static p => $"{IntStr(p.Count)} {p.Label} changed")
            .ToArray();

        return active.Length == 0 ? "No changes" : string.Join(", ", active);
    }

    private static string FormatNullableScalar(string? value) =>
        value is null ? "null" : EscapeInlineCode(value);

    private static string EscapeTableCell(string text) =>
        text
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal);

    private static string EscapeInlineText(string text) =>
        text
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);

    private static string EscapeInlineCode(string text) =>
        text
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("`", "'", StringComparison.Ordinal);

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : string.Concat(text.AsSpan(0, maxLength - 3), "...");

    private static string IntStr(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string NumStr(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static string PctFromRatio(double share) =>
        $"{(share * 100.0).ToString("0.####", CultureInfo.InvariantCulture)}%";

    private static string BoolStr(bool value) => value ? "true" : "false";

    private static void Line(StringBuilder sb, string text = "")
    {
        sb.Append(text);
        sb.Append('\n');
    }
}
