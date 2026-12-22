using System.Text;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Impact;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Rendering;

public static partial class MarkdownDiffRenderer
{
    private enum AlertUrgencyTier
    {
        ActionRequired = 0,
        ReviewChanges = 1,
        Informational = 2,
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
            ImpactAlertKind.Modified when string.Equals(alert.EntityKind, "SymbolicReference", StringComparison.Ordinal) =>
                "Verify whether your mod expects the old or new MongoId for this rebound symbolic constant (saved configs, hardcoded IDs, or quest/item assumptions may silently target a different entity).",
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
            "SymbolicReference" => "Symbolic Reference",
            _ => entityKind,
        };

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
}
