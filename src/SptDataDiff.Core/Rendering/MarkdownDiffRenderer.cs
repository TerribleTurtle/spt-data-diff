using System.Text;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Rendering;

public static partial class MarkdownDiffRenderer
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
}
