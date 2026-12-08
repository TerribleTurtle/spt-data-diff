using System.Globalization;
using System.Text;
using SptDataDiff.Core.Diffing;

namespace SptDataDiff.Core.Rendering;

public static class GitHubAnnotationsDiffRenderer
{
    public const int DefaultSiteCap = 3;

    public static string Render(
        DiffReport report,
        string? sourceRoot = null,
        bool full = false)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.SchemaVersion != SchemaConstants.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported diff report schemaVersion '{report.SchemaVersion}'. Expected '{SchemaConstants.CurrentSchemaVersion}'.");
        }

        if (report.Impact is not { } impact)
        {
            return string.Empty;
        }

        var hasScanWarning = impact.ScanWarning is { Length: > 0 };
        var hasWatchWarning = impact.WatchProfileWarning is { Length: > 0 };
        if (!hasScanWarning && !hasWatchWarning && impact.Alerts.Count == 0)
        {
            return string.Empty;
        }

        var effectiveRoot = SarifDiffRenderer.NormalizeExplicitOrInferredSourceRoot(report, sourceRoot);
        var sb = new StringBuilder(512);

        if (impact.ScanWarning is { Length: > 0 } scanWarning)
        {
            sb.Append("::warning title=")
                .Append(EscapeProperty("spt-data-diff Scan Warning"))
                .Append("::")
                .Append(EscapeData(scanWarning))
                .Append('\n');
        }

        if (impact.WatchProfileWarning is { Length: > 0 } watchWarning)
        {
            sb.Append("::warning title=")
                .Append(EscapeProperty("spt-data-diff Watch Profile Warning"))
                .Append("::")
                .Append(EscapeData(watchWarning))
                .Append('\n');
        }

        foreach (var alert in impact.Alerts)
        {
            var (ruleId, _, _, command) = SarifDiffRenderer.MapAlertRule(alert.Kind);
            var title = BuildAnnotationTitle(ruleId, alert, report.NameResolver);

            var totalSites = alert.Provenance.Count;
            var visibleSiteCount = full
                ? totalSites
                : Math.Min(totalSites, DefaultSiteCap);
            var omittedSites = totalSites - visibleSiteCount;
            var escapedMessage = EscapeData(
                SarifDiffRenderer.BuildAlertMessageText(alert, report.NameResolver, full, omittedSites));
            var escapedTitle = EscapeProperty(title);

            if (visibleSiteCount == 0)
            {
                sb.Append("::")
                    .Append(command)
                    .Append(" title=")
                    .Append(escapedTitle)
                    .Append("::")
                    .Append(escapedMessage)
                    .Append('\n');
                continue;
            }

            for (var i = 0; i < visibleSiteCount; i++)
            {
                var prov = alert.Provenance[i];
                var filePath = FormatAnnotationFilePath(prov.Source, effectiveRoot);
                var line = prov.Line is > 0 ? prov.Line.Value : 1;

                sb.Append("::")
                    .Append(command)
                    .Append(" file=")
                    .Append(EscapeProperty(filePath))
                    .Append(CultureInfo.InvariantCulture, $",line={line},title=")
                    .Append(escapedTitle)
                    .Append("::")
                    .Append(escapedMessage)
                    .Append('\n');
            }
        }

        return sb.ToString();
    }

    private static string BuildAnnotationTitle(string ruleId, ImpactAlert alert, DiffNameResolver? names)
    {
        var displayName = SarifDiffRenderer.ResolveAlertDisplayName(alert, names);
        return displayName is { Length: > 0 }
            ? $"{ruleId} {alert.Kind}: {displayName} ({alert.Target})"
            : $"{ruleId} {alert.Kind}: {alert.Target}";
    }

    private static string FormatAnnotationFilePath(string rawSource, string? effectiveRoot)
    {
        if (SarifDiffRenderer.TryResolveRelativeDisplayPath(rawSource, effectiveRoot, out var relSlashPath, out var absFullPath))
        {
            return relSlashPath;
        }

        if (absFullPath is not null)
        {
            return absFullPath.Replace('\\', '/');
        }

        return relSlashPath.Length > 0
            ? relSlashPath
            : SarifDiffRenderer.StripWindowsExtendedDevicePrefix(rawSource.Trim()).Replace('\\', '/');
    }

    private static string EscapeData(string value) =>
        value
            .Replace("%", "%25", StringComparison.Ordinal)
            .Replace("\r", "%0D", StringComparison.Ordinal)
            .Replace("\n", "%0A", StringComparison.Ordinal);

    private static string EscapeProperty(string value) =>
        value
            .Replace("%", "%25", StringComparison.Ordinal)
            .Replace("\r", "%0D", StringComparison.Ordinal)
            .Replace("\n", "%0A", StringComparison.Ordinal)
            .Replace(":", "%3A", StringComparison.Ordinal)
            .Replace(",", "%2C", StringComparison.Ordinal);
}
