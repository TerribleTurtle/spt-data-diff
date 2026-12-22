using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Rendering;

public static class SarifDiffRenderer
{
    public const string SarifSchemaUrl = "https://json.schemastore.org/sarif-2.1.0.json";
    public const string SarifVersion = "2.1.0";
    public const string SrcRootUriBaseId = "%SRCROOT%";

    internal const int DefaultAlertDetailCap = 8;

    private const string ToolName = "spt-data-diff";
    private const string ToolInformationUri = "https://github.com/TerribleTurtle/spt-data-diff";
    private const string AlertGlossaryHelpUri = "https://github.com/TerribleTurtle/spt-data-diff#sample-output--alert-glossary";

    private static readonly char[] PathSeparators = ['/', '\\'];

    private static readonly JsonSerializerOptions IndentedOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        NewLine = "\n",
    };

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private static readonly SarifReportingDescriptor[] Rules =
    [
        new(
            Id: "SDD001",
            Name: "Removed",
            ShortDescription: new("Referenced SPT entity or watched config path was removed"),
            FullDescription: new("An item, sub-slot, clothing template, quest, quest condition, story chapter, trader, hideout entity, weapon preset, or watched config path existed in the before SPT snapshot and was deleted in the after snapshot."),
            HelpUri: AlertGlossaryHelpUri,
            DefaultConfiguration: new("error"),
            Help: new("Remove or replace references to the deleted ID or config path at the reported location.")),
        new(
            Id: "SDD002",
            Name: "BrokenId",
            ShortDescription: new("Referenced MongoId or watched target does not exist in before or after SPT data"),
            FullDescription: new("A referenced 24-hex MongoId, watched parent category, or watched config path was not found in either the before or after SPT snapshot."),
            HelpUri: AlertGlossaryHelpUri,
            DefaultConfiguration: new("error"),
            Help: new("Fix mistyped vanilla SPT/BSG template IDs, or add custom mod-defined 24-hex IDs to ignoredIds in mod.watch.jsonc.")),
        new(
            Id: "SDD003",
            Name: "Reparented",
            ShortDescription: new("Watched item or clothing template changed parent hierarchy"),
            FullDescription: new("A watched item or clothing template changed its _parent ID, exited a watchedParents category subtree, or gained an intermediate parent node."),
            HelpUri: AlertGlossaryHelpUri,
            DefaultConfiguration: new("error"),
            Help: new("Re-check parent-category checks, subtree filters, and slot or outfit compatibility rules.")),
        new(
            Id: "SDD004",
            Name: "Modified",
            ShortDescription: new("Referenced SPT entity, watched property, or watched config value changed"),
            FullDescription: new("Game data changed between the before and after SPT snapshots on a referenced entity, watchedProps field, or watchedConfigs selector."),
            HelpUri: AlertGlossaryHelpUri,
            DefaultConfiguration: new("warning"),
            Help: new("Review the before -> after deltas to confirm your mod's assumptions, balance, and overrides remain valid.")),
        new(
            Id: "SDD005",
            Name: "NewWatchedDescendant",
            ShortDescription: new("New SPT item was added under a watched parent category"),
            FullDescription: new("A new SPT item template was introduced under one of the watchedParents categories in mod.watch.jsonc."),
            HelpUri: AlertGlossaryHelpUri,
            DefaultConfiguration: new("note"),
            Help: new("Check whether your mod needs per-item overrides, pricing, or blacklist rules for the newly added item.")),
    ];

    public static string Render(
        DiffReport report,
        string? sourceRoot = null,
        bool full = false,
        bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.SchemaVersion != SchemaConstants.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported diff report schemaVersion '{report.SchemaVersion}'. Expected '{SchemaConstants.CurrentSchemaVersion}'.");
        }

        var effectiveRoot = NormalizeExplicitOrInferredSourceRoot(report, sourceRoot);
        var (fullVersion, semanticVersion) = ResolveToolVersions();

        Dictionary<string, SarifArtifactLocation>? originalUriBaseIds = null;
        if (effectiveRoot is not null)
        {
            originalUriBaseIds = new Dictionary<string, SarifArtifactLocation>(StringComparer.Ordinal)
            {
                [SrcRootUriBaseId] = new(Uri: FormatDirectoryFileUri(effectiveRoot), UriBaseId: null),
            };
        }

        var notifications = BuildToolNotifications(report.Impact);
        SarifInvocation[]? invocations = notifications.Count > 0
            ? [new SarifInvocation(ExecutionSuccessful: true, ToolExecutionNotifications: notifications)]
            : null;

        var results = BuildResults(report, effectiveRoot, full);

        var sarifLog = new SarifLog(
            Schema: SarifSchemaUrl,
            Version: SarifVersion,
            Runs:
            [
                new SarifRun(
                    Tool: new SarifTool(
                        Driver: new SarifToolComponent(
                            Name: ToolName,
                            Version: fullVersion,
                            SemanticVersion: semanticVersion,
                            InformationUri: ToolInformationUri,
                            Rules: Rules)),
                    OriginalUriBaseIds: originalUriBaseIds,
                    Invocations: invocations,
                    Results: results),
            ]);

        return JsonSerializer.Serialize(sarifLog, indented ? IndentedOptions : CompactOptions);
    }

    internal static (string RuleId, int RuleIndex, string SarifLevel, string GitHubCommand) MapAlertRule(
        ImpactAlertKind kind) =>
        kind switch
        {
            ImpactAlertKind.Removed => ("SDD001", 0, "error", "error"),
            ImpactAlertKind.BrokenId => ("SDD002", 1, "error", "error"),
            ImpactAlertKind.Reparented => ("SDD003", 2, "error", "error"),
            ImpactAlertKind.Modified => ("SDD004", 3, "warning", "warning"),
            ImpactAlertKind.NewWatchedDescendant => ("SDD005", 4, "note", "notice"),
            _ => ("SDD004", 3, "warning", "warning"),
        };

    internal static string? NormalizeExplicitOrInferredSourceRoot(DiffReport report, string? sourceRoot)
    {
        if (!string.IsNullOrWhiteSpace(sourceRoot))
        {
            return NormalizeFullDirectoryPath(sourceRoot);
        }

        return InferCommonSourceRoot(report);
    }

    private static string NormalizeFullDirectoryPath(string directoryPath)
    {
        var clean = StripWindowsExtendedDevicePrefix(Path.GetFullPath(directoryPath));
        return Path.TrimEndingDirectorySeparator(clean);
    }

    internal static string StripWindowsExtendedDevicePrefix(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }

        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[8..];
        }

        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)
            && path.Length > 6
            && path[5] == ':')
        {
            return path[4..];
        }

        return path;
    }

    private static string? FindCommonDirectoryAncestor(List<string> directories)
    {
        if (directories.Count == 0)
        {
            return null;
        }

        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var common = NormalizeFullDirectoryPath(directories[0]);
        var commonRoot = Path.GetPathRoot(common);
        for (var i = 1; i < directories.Count; i++)
        {
            var candidate = NormalizeFullDirectoryPath(directories[i]);
            while (!IsSameOrUnderDirectory(candidate, common, comparison))
            {
                var parent = Path.GetDirectoryName(common);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, common, comparison))
                {
                    return NormalizeFullDirectoryPath(directories[0]);
                }

                var trimmedParent = Path.TrimEndingDirectorySeparator(parent);
                if (!string.IsNullOrEmpty(commonRoot)
                    && string.Equals(trimmedParent, Path.TrimEndingDirectorySeparator(commonRoot), comparison))
                {
                    return NormalizeFullDirectoryPath(directories[0]);
                }

                common = trimmedParent;
            }
        }

        return common;
    }

    private static bool IsSameOrUnderDirectory(string candidatePath, string baseDir, StringComparison comparison)
    {
        var normalizedCandidate = NormalizeFullDirectoryPath(candidatePath);
        var normalizedBase = NormalizeFullDirectoryPath(baseDir);

        if (string.Equals(normalizedCandidate, normalizedBase, comparison))
        {
            return true;
        }

        var baseWithSep = normalizedBase.EndsWith(Path.DirectorySeparatorChar)
            || normalizedBase.EndsWith(Path.AltDirectorySeparatorChar)
            ? normalizedBase
            : normalizedBase + Path.DirectorySeparatorChar;

        return normalizedCandidate.StartsWith(baseWithSep, comparison);
    }

    internal static bool TryResolveRelativeDisplayPath(
        string rawSource,
        string? effectiveRoot,
        out string relativeSlashPath,
        out string? absoluteFullPath)
    {
        if (string.IsNullOrWhiteSpace(rawSource))
        {
            relativeSlashPath = "watchProfile";
            absoluteFullPath = null;
            return true;
        }

        var stripped = StripWindowsExtendedDevicePrefix(rawSource.Trim());
        if (!IsFullyQualifiedSourcePath(stripped))
        {
            var normalizedRel = NormalizeRelativeSlashSegments(stripped);
            if (!StartsWithParentTraversal(normalizedRel))
            {
                relativeSlashPath = normalizedRel.Length > 0 ? normalizedRel : stripped.Replace('\\', '/');
                absoluteFullPath = null;
                return true;
            }

            if (effectiveRoot is not null)
            {
                var resolvedFromRoot = StripWindowsExtendedDevicePrefix(Path.GetFullPath(stripped, effectiveRoot));
                return TryMakeStrictlyInsideRoot(resolvedFromRoot, effectiveRoot, out relativeSlashPath, out absoluteFullPath);
            }

            relativeSlashPath = normalizedRel;
            absoluteFullPath = null;
            return false;
        }

        var cleanFull = StripWindowsExtendedDevicePrefix(Path.GetFullPath(stripped));
        if (effectiveRoot is not null)
        {
            return TryMakeStrictlyInsideRoot(cleanFull, effectiveRoot, out relativeSlashPath, out absoluteFullPath);
        }

        relativeSlashPath = string.Empty;
        absoluteFullPath = cleanFull;
        return false;
    }

    internal static string? ResolveAlertDisplayName(ImpactAlert alert, DiffNameResolver? names)
    {
        if (!string.IsNullOrWhiteSpace(alert.DisplayName))
        {
            return alert.DisplayName;
        }

        if (names is not null && MongoId.TryParse(alert.Target, out var targetId))
        {
            var afterCandidate = names.After.GetConditionTargetName(string.Empty, targetId.Value);
            if (!string.IsNullOrWhiteSpace(afterCandidate)
                && !string.Equals(afterCandidate, targetId.Value, StringComparison.Ordinal))
            {
                return afterCandidate;
            }

            var beforeCandidate = names.Before.GetConditionTargetName(string.Empty, targetId.Value);
            if (!string.IsNullOrWhiteSpace(beforeCandidate)
                && !string.Equals(beforeCandidate, targetId.Value, StringComparison.Ordinal))
            {
                return beforeCandidate;
            }
        }

        return null;
    }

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

    private static string FormatAlertFixHint(ImpactAlert alert) =>
        alert.Kind switch
        {
            ImpactAlertKind.Removed when string.Equals(alert.EntityKind, "Config", StringComparison.Ordinal) =>
                "Update or remove references to this deleted config file or property in your mod and watch profile.",
            ImpactAlertKind.Removed =>
                "Remove or replace this ID in your mod; it no longer exists in the target SPT version.",
            ImpactAlertKind.BrokenId when string.Equals(alert.EntityKind, "Config", StringComparison.Ordinal) =>
                "Check the watchedConfigs path spelling or remove obsolete entries from your watch profile.",
            ImpactAlertKind.BrokenId when MongoId.TryParse(alert.Target, out _) =>
                "Fix the typo if this should be a vanilla SPT ID, or add custom mod-defined IDs to ignoredIds in your watch profile.",
            ImpactAlertKind.BrokenId =>
                "Check the spelling of this target in your watch profile or verify the parent node exists in SPT items.json.",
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

    internal static string BuildAlertMessageText(
        ImpactAlert alert,
        DiffNameResolver? names,
        bool full,
        int omittedSiteCount = 0)
    {
        var displayName = ResolveAlertDisplayName(alert, names);
        var kindLabel = alert.EntityKind is { Length: > 0 } ek
            ? FormatEntityKindLabel(ek)
            : null;
        var headerSuffix = displayName is { Length: > 0 }
            ? $" - {displayName} ({kindLabel ?? "Unknown"})"
            : kindLabel is { Length: > 0 }
                ? $" ({kindLabel})"
                : string.Empty;

        var sb = new StringBuilder(256);
        sb.Append('[').Append(alert.Kind).Append("] ").Append(alert.Target).Append(headerSuffix);

        var orderedDetails = OrderImpactAlertDetails(alert.Details);
        if (orderedDetails.Count > 0)
        {
            var visibleCount = full ? orderedDetails.Count : Math.Min(orderedDetails.Count, DefaultAlertDetailCap);
            sb.Append(": ");
            for (var i = 0; i < visibleCount; i++)
            {
                if (i > 0)
                {
                    sb.Append("; ");
                }

                sb.Append(orderedDetails[i]);
            }

            var omittedDetails = orderedDetails.Count - visibleCount;
            if (omittedDetails > 0)
            {
                sb.Append(CultureInfo.InvariantCulture, $" (+{omittedDetails} more detail(s); pass --full to expand)");
            }
        }

        if (omittedSiteCount > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $" (+{omittedSiteCount} more site(s); pass --full to expand)");
        }

        if (sb[^1] != '.')
        {
            sb.Append('.');
        }

        sb.Append(" Fix hint: ").Append(FormatAlertFixHint(alert));
        return sb.ToString();
    }

    private static List<SarifResult> BuildResults(DiffReport report, string? effectiveRoot, bool full)
    {
        if (report.Impact is not { Alerts.Count: > 0 } impact)
        {
            return [];
        }

        var results = new List<SarifResult>(impact.Alerts.Count);
        foreach (var alert in impact.Alerts)
        {
            var (ruleId, ruleIndex, level, _) = MapAlertRule(alert.Kind);
            var messageText = BuildAlertMessageText(alert, report.NameResolver, full);

            SarifLocation[]? locations = null;
            List<SarifRelatedLocation>? relatedLocations = null;
            var fingerprintLocationKey = string.Empty;

            if (alert.Provenance.Count > 0)
            {
                var (primaryArtifact, primaryKey) = BuildArtifactLocation(alert.Provenance[0].Source, effectiveRoot);
                fingerprintLocationKey = primaryKey;
                var primaryLine = ResolveOneBasedLine(alert.Provenance[0].Line);
                locations =
                [
                    new SarifLocation(
                        PhysicalLocation: new SarifPhysicalLocation(
                            ArtifactLocation: primaryArtifact,
                            Region: new SarifRegion(StartLine: primaryLine))),
                ];

                if (alert.Provenance.Count > 1)
                {
                    relatedLocations = new List<SarifRelatedLocation>(alert.Provenance.Count - 1);
                    for (var i = 1; i < alert.Provenance.Count; i++)
                    {
                        var prov = alert.Provenance[i];
                        var (relArtifact, _) = BuildArtifactLocation(prov.Source, effectiveRoot);
                        relatedLocations.Add(new SarifRelatedLocation(
                            Id: i,
                            PhysicalLocation: new SarifPhysicalLocation(
                                ArtifactLocation: relArtifact,
                                Region: new SarifRegion(StartLine: ResolveOneBasedLine(prov.Line))),
                            Message: new SarifMessage($"Additional reference to '{alert.Target}'.")));
                    }
                }
            }

            var partialFingerprints = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["primaryLocationLineHash"] = ComputePrimaryLocationFingerprint(
                    ruleId,
                    alert.EntityKind ?? string.Empty,
                    alert.Target,
                    fingerprintLocationKey),
            };

            results.Add(new SarifResult(
                RuleId: ruleId,
                RuleIndex: ruleIndex,
                Level: level,
                Message: new SarifMessage(messageText),
                Locations: locations,
                RelatedLocations: relatedLocations,
                PartialFingerprints: partialFingerprints));
        }

        return results;
    }

    private static List<SarifNotification> BuildToolNotifications(ImpactReport? impact)
    {
        if (impact is null)
        {
            return [];
        }

        var notifications = new List<SarifNotification>(2);
        if (impact.ScanWarning is { Length: > 0 } scanWarning)
        {
            notifications.Add(new SarifNotification(Level: "warning", Message: new SarifMessage(scanWarning)));
        }

        if (impact.WatchProfileWarning is { Length: > 0 } watchWarning)
        {
            notifications.Add(new SarifNotification(Level: "warning", Message: new SarifMessage(watchWarning)));
        }

        return notifications;
    }

    private static (SarifArtifactLocation Artifact, string FingerprintLocationKey) BuildArtifactLocation(
        string rawSource,
        string? effectiveRoot)
    {
        if (TryResolveRelativeDisplayPath(rawSource, effectiveRoot, out var relSlashPath, out var absFullPath))
        {
            var encodedRelUri = EncodeRelativeUriPath(relSlashPath);
            return (new SarifArtifactLocation(Uri: encodedRelUri, UriBaseId: SrcRootUriBaseId), relSlashPath);
        }

        if (absFullPath is not null)
        {
            var fileUri = new Uri(absFullPath).AbsoluteUri;
            return (new SarifArtifactLocation(Uri: fileUri, UriBaseId: null), Path.GetFileName(absFullPath));
        }

        var fallbackUri = EncodeRelativeUriPath(relSlashPath);
        return (new SarifArtifactLocation(Uri: fallbackUri, UriBaseId: null), relSlashPath);
    }

    private static string EncodeRelativeUriPath(string slashRelativePath)
    {
        var segments = slashRelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return Uri.EscapeDataString(slashRelativePath);
        }

        if (segments.Length == 1)
        {
            return Uri.EscapeDataString(segments[0]);
        }

        var sb = new StringBuilder(slashRelativePath.Length + 8);
        for (var i = 0; i < segments.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('/');
            }

            sb.Append(Uri.EscapeDataString(segments[i]));
        }

        return sb.ToString();
    }

    private static string FormatDirectoryFileUri(string fullDirectoryPath)
    {
        var clean = NormalizeFullDirectoryPath(fullDirectoryPath);
        var withSep = clean.EndsWith(Path.DirectorySeparatorChar) || clean.EndsWith(Path.AltDirectorySeparatorChar)
            ? clean
            : clean + Path.DirectorySeparatorChar;
        var uri = new Uri(withSep).AbsoluteUri;
        return uri.EndsWith('/') ? uri : uri + "/";
    }

    private static string? InferCommonSourceRoot(DiffReport report)
    {
        if (report.Impact is not { } impact)
        {
            return null;
        }

        var candidateDirs = new List<string>();
        foreach (var alert in impact.Alerts)
        {
            CollectFullyQualifiedParentDirs(alert.Provenance, candidateDirs);
        }

        foreach (var verified in impact.VerifiedIds)
        {
            CollectFullyQualifiedParentDirs(verified.Provenance, candidateDirs);
        }

        return FindCommonDirectoryAncestor(candidateDirs);
    }

    private static void CollectFullyQualifiedParentDirs(
        IReadOnlyList<SourceProvenance> provenance,
        List<string> dirs)
    {
        foreach (var prov in provenance)
        {
            if (string.IsNullOrWhiteSpace(prov.Source))
            {
                continue;
            }

            var stripped = StripWindowsExtendedDevicePrefix(prov.Source.Trim());
            if (!IsFullyQualifiedSourcePath(stripped))
            {
                continue;
            }

            var parent = Path.GetDirectoryName(Path.GetFullPath(stripped));
            if (!string.IsNullOrEmpty(parent))
            {
                dirs.Add(parent);
            }
        }
    }

    private static bool TryMakeStrictlyInsideRoot(
        string cleanFullSource,
        string effectiveRoot,
        out string relativeSlashPath,
        out string? absoluteFullPath)
    {
        var rel = Path.GetRelativePath(effectiveRoot, cleanFullSource);
        if (!IsFullyQualifiedSourcePath(rel)
            && !string.Equals(rel, ".", StringComparison.Ordinal)
            && !StartsWithParentTraversal(rel))
        {
            relativeSlashPath = NormalizeRelativeSlashSegments(rel);
            absoluteFullPath = null;
            return true;
        }

        relativeSlashPath = string.Empty;
        absoluteFullPath = cleanFullSource;
        return false;
    }

    private static bool IsFullyQualifiedSourcePath(string path) =>
        Path.IsPathFullyQualified(path)
        || (OperatingSystem.IsWindows() && (path.StartsWith('/') || path.StartsWith('\\')));

    private static string NormalizeRelativeSlashSegments(string rawRelativePath)
    {
        var parts = rawRelativePath.Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries);
        var normalized = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (string.Equals(part, ".", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(part, "..", StringComparison.Ordinal))
            {
                if (normalized.Count > 0 && !string.Equals(normalized[^1], "..", StringComparison.Ordinal))
                {
                    normalized.RemoveAt(normalized.Count - 1);
                    continue;
                }
            }

            normalized.Add(part);
        }

        return string.Join('/', normalized);
    }

    private static bool StartsWithParentTraversal(string path) =>
        string.Equals(path, "..", StringComparison.Ordinal)
        || path.StartsWith("../", StringComparison.Ordinal)
        || path.StartsWith(@"..\", StringComparison.Ordinal);

    private static int ResolveOneBasedLine(int? line) =>
        line is > 0 ? line.Value : 1;

    private static string ComputePrimaryLocationFingerprint(
        string ruleId,
        string entityKind,
        string target,
        string locationKey)
    {
        var payload = Encoding.UTF8.GetBytes($"{ruleId}\n{entityKind}\n{target}\n{locationKey}");
        var digest = SHA256.HashData(payload);
        return Convert.ToHexStringLower(digest.AsSpan(0, 16));
    }

    private static (string FullVersion, string SemanticVersion) ResolveToolVersions()
    {
        var raw = typeof(SarifDiffRenderer).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "0.7.1";
        var plusIdx = raw.IndexOf('+');
        var semVer = plusIdx > 0 ? raw[..plusIdx] : raw;
        return (raw, semVer);
    }

    private static bool IsLocationImpactDetail(string detail) =>
        detail.StartsWith("locations (", StringComparison.Ordinal)
        || detail.StartsWith("locations:", StringComparison.Ordinal);

    private sealed record SarifLog(
        [property: JsonPropertyName("$schema")] string Schema,
        string Version,
        IReadOnlyList<SarifRun> Runs);

    private sealed record SarifRun(
        SarifTool Tool,
        IReadOnlyDictionary<string, SarifArtifactLocation>? OriginalUriBaseIds,
        IReadOnlyList<SarifInvocation>? Invocations,
        IReadOnlyList<SarifResult> Results);

    private sealed record SarifTool(SarifToolComponent Driver);

    private sealed record SarifToolComponent(
        string Name,
        string Version,
        string SemanticVersion,
        string InformationUri,
        IReadOnlyList<SarifReportingDescriptor> Rules);

    private sealed record SarifReportingDescriptor(
        string Id,
        string Name,
        SarifMessage ShortDescription,
        SarifMessage FullDescription,
        string HelpUri,
        SarifReportingConfiguration DefaultConfiguration,
        SarifMessage Help);

    private sealed record SarifReportingConfiguration(string Level);

    private sealed record SarifInvocation(
        bool ExecutionSuccessful,
        IReadOnlyList<SarifNotification>? ToolExecutionNotifications);

    private sealed record SarifNotification(
        string Level,
        SarifMessage Message);

    private sealed record SarifResult(
        string RuleId,
        int RuleIndex,
        string Level,
        SarifMessage Message,
        IReadOnlyList<SarifLocation>? Locations,
        IReadOnlyList<SarifRelatedLocation>? RelatedLocations,
        IReadOnlyDictionary<string, string> PartialFingerprints);

    private sealed record SarifLocation(SarifPhysicalLocation PhysicalLocation);

    private sealed record SarifRelatedLocation(
        int Id,
        SarifPhysicalLocation PhysicalLocation,
        SarifMessage Message);

    private sealed record SarifPhysicalLocation(
        SarifArtifactLocation ArtifactLocation,
        SarifRegion Region);

    private sealed record SarifArtifactLocation(
        string Uri,
        string? UriBaseId);

    private sealed record SarifRegion(int StartLine);

    private sealed record SarifMessage(string Text);
}
