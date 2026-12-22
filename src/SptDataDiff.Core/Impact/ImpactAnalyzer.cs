using System.Globalization;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Resolution;

namespace SptDataDiff.Core.Impact;

public static partial class ImpactAnalyzer
{
    public static ImpactReport Analyze(
        UnslicedDiffState unslicedState,
        DiffOptions options)
    {
        ArgumentNullException.ThrowIfNull(unslicedState);
        ArgumentNullException.ThrowIfNull(options);

        var profile = options.WatchProfile
            ?? (!string.IsNullOrWhiteSpace(options.WatchProfilePath)
                ? WatchProfileLoader.Load(options.WatchProfilePath)
                : null);

        var ignoredSet = ValidateAndBuildIgnoredSet(profile);

        var allScanDirs = new List<string>();
        foreach (var d in options.ScanDirs)
        {
            if (!string.IsNullOrWhiteSpace(d))
            {
                allScanDirs.Add(d);
            }
        }

        if (profile is not null)
        {
            foreach (var d in profile.ScanDirs)
            {
                if (!string.IsNullOrWhiteSpace(d))
                {
                    allScanDirs.Add(d);
                }
            }
        }

        var excludedWatchPath = profile?.SourcePath is { Length: > 0 } spPath
            ? spPath
            : (!string.IsNullOrWhiteSpace(options.WatchProfilePath) ? options.WatchProfilePath : null);
        var excludeFilesList = new List<string>();
        if (excludedWatchPath is not null)
        {
            excludeFilesList.Add(excludedWatchPath);
        }

        if (options.ExcludedOutputFiles is { Count: > 0 } excludedOutputs)
        {
            foreach (var outputPath in excludedOutputs)
            {
                if (!string.IsNullOrWhiteSpace(outputPath))
                {
                    excludeFilesList.Add(outputPath);
                }
            }
        }

        IReadOnlyList<string>? excludeFiles = excludeFilesList.Count > 0 ? excludeFilesList : null;

        var scanResult = ModDirectoryScanner.ScanDirectories(
            allScanDirs,
            includeTests: options.IncludeTests,
            excludeDirsOverride: profile?.ExcludeDirs,
            excludeFiles: excludeFiles);

        var symbolicResolution = SymbolicSnapshotResolver.Resolve(
            scanResult,
            unslicedState.Before,
            unslicedState.After,
            profile,
            ignoredSet,
            unslicedState.CombinedHierarchy);

        // Merge scanned IDs + resolved symbolic Trader/HideoutArea IDs + WatchProfile.WatchedIds
        var combinedRefs = new SortedDictionary<MongoId, List<SourceProvenance>>();
        foreach (var (id, provs) in scanResult.ReferencesById)
        {
            combinedRefs[id] = [.. provs];
        }

        foreach (var (id, provs) in symbolicResolution.ResolvedEntityProvenance)
        {
            if (!combinedRefs.TryGetValue(id, out var list))
            {
                list = [];
                combinedRefs[id] = list;
            }

            list.AddRange(provs);
        }

        var profileProvenanceSource = profile?.SourcePath is { Length: > 0 } sp
            ? Path.GetFullPath(sp)
            : "watchProfile";

        var profileWatchedIds = new HashSet<MongoId>();
        if (profile is not null)
        {
            foreach (var rawId in profile.WatchedIds)
            {
                if (MongoId.TryParse(rawId, out var wid))
                {
                    profileWatchedIds.Add(wid);
                    if (!combinedRefs.TryGetValue(wid, out var list))
                    {
                        list = [];
                        combinedRefs[wid] = list;
                    }

                    list.Add(new SourceProvenance(profileProvenanceSource, Line: null));
                }
            }
        }

        foreach (var ignoredId in ignoredSet)
        {
            combinedRefs.Remove(ignoredId);
        }

        var watchProfileWarning = BuildWatchProfileOverlapWarning(profile, profileWatchedIds, ignoredSet);

        var beforeCatalog = BuildEntityCatalog(unslicedState.Before, unslicedState.Names.Before);
        var afterCatalog = BuildEntityCatalog(unslicedState.After, unslicedState.Names.After);
        var unslicedMutations = BuildUnslicedMutationIndex(unslicedState);

        var verifiedIds = new List<VerifiedEntityRef>();
        var alerts = new List<ImpactAlert>();
        var alertedModifiedIds = new HashSet<MongoId>();
        var reparentedById = new SortedDictionary<MongoId, (string EntityKind, string DisplayName, List<SourceProvenance> Provenance, List<string> Details)>();
        var suppressedModDeclaredIdCount = 0;

        void AddReparentedAlert(
            MongoId targetId,
            string entityKind,
            string displayName,
            IEnumerable<SourceProvenance> provenances,
            string detail)
        {
            if (!reparentedById.TryGetValue(targetId, out var bucket))
            {
                bucket = (entityKind, displayName, [], []);
                reparentedById[targetId] = bucket;
            }

            bucket.Provenance.AddRange(provenances);
            if (!bucket.Details.Contains(detail, StringComparer.Ordinal))
            {
                bucket.Details.Add(detail);
            }
        }

        // 1. Validate & check mutations for all referenced MongoIds (scanDirs + watchedIds)
        foreach (var (id, rawProvenance) in combinedRefs)
        {
            var provenance = NormalizeProvenance(rawProvenance);
            var inBefore = beforeCatalog.TryGetValue(id, out var bInfo);
            var inAfter = afterCatalog.TryGetValue(id, out var aInfo);

            if (!inBefore && !inAfter)
            {
                if (scanResult.ModDeclaredIds.Contains(id) && !profileWatchedIds.Contains(id))
                {
                    suppressedModDeclaredIdCount++;
                    continue;
                }

                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.BrokenId,
                    Target: id.Value,
                    EntityKind: null,
                    DisplayName: null,
                    Provenance: provenance,
                    Details: ["Referenced 24-hex MongoId does not exist in before or after snapshot."]));
                continue;
            }

            if (inBefore && (!inAfter || !IsEntityPresentInDomain(unslicedState.After, afterCatalog, bInfo.EntityKind, id)))
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.Removed,
                    Target: id.Value,
                    EntityKind: bInfo.EntityKind,
                    DisplayName: bInfo.DisplayName,
                    Provenance: provenance,
                    Details: [$"Removed in after snapshot ({bInfo.EntityKind}: {bInfo.DisplayName})."]));
                continue;
            }

            verifiedIds.Add(new VerifiedEntityRef(
                Id: id,
                EntityKind: aInfo.EntityKind,
                DisplayName: aInfo.DisplayName,
                Provenance: provenance));

            if (inBefore
                && unslicedState.Before.Items.TryGetValue(id, out var bWatchedItem)
                && unslicedState.After.Items.TryGetValue(id, out var aWatchedItem)
                && bWatchedItem.ParentId != aWatchedItem.ParentId)
            {
                AddReparentedAlert(
                    id,
                    aInfo.EntityKind,
                    aInfo.DisplayName,
                    provenance,
                    $"Item parent changed: {FormatParentRef(bWatchedItem.ParentId, unslicedState.Names)} -> {FormatParentRef(aWatchedItem.ParentId, unslicedState.Names)}.");
            }

            if (inBefore
                && unslicedState.Before.Customization.TryGetValue(id, out var bWatchedCust)
                && unslicedState.After.Customization.TryGetValue(id, out var aWatchedCust)
                && bWatchedCust.ParentId != aWatchedCust.ParentId)
            {
                AddReparentedAlert(
                    id,
                    aInfo.EntityKind,
                    aInfo.DisplayName,
                    provenance,
                    $"Customization parent changed: {FormatCustomizationParentRef(bWatchedCust.ParentId, unslicedState)} -> {FormatCustomizationParentRef(aWatchedCust.ParentId, unslicedState)}.");
            }

            if (inBefore && unslicedMutations.TryGetValue(id, out var changeDetails) && changeDetails.Count > 0)
            {
                alertedModifiedIds.Add(id);
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.Modified,
                    Target: id.Value,
                    EntityKind: aInfo.EntityKind,
                    DisplayName: aInfo.DisplayName,
                    Provenance: provenance,
                    Details: [.. changeDetails]));
            }
        }

        // 1b. Emit alerts for symbolic references that silently rebound to a different MongoId across snapshots
        foreach (var rebind in symbolicResolution.ReboundReferences)
        {
            var symbolName = $"{rebind.Family}.{rebind.Member}";
            var hasAfterInfo = afterCatalog.TryGetValue(rebind.AfterId, out var afterInfo);
            var hasBeforeInfo = beforeCatalog.TryGetValue(rebind.BeforeId, out var beforeInfo);
            var displayName = hasAfterInfo
                ? afterInfo.DisplayName
                : hasBeforeInfo
                    ? beforeInfo.DisplayName
                    : null;

            var details = new List<string>(3)
            {
                $"Symbolic constant {symbolName} changed target ID: {rebind.BeforeId.Value} -> {rebind.AfterId.Value}.",
            };

            var expectedDomain = rebind.Family switch
            {
                "QuestTpl" => "Quest",
                "ItemTpl" => "Item",
                _ => hasBeforeInfo ? beforeInfo.EntityKind : hasAfterInfo ? afterInfo.EntityKind : string.Empty,
            };

            if (afterCatalog.TryGetValue(rebind.BeforeId, out var beforeIdInAfter)
                && IsEntityPresentInDomain(unslicedState.After, afterCatalog, expectedDomain, rebind.BeforeId))
            {
                details.Add($"Previous ID {rebind.BeforeId.Value} still exists in after snapshot as '{beforeIdInAfter.DisplayName}' ({beforeIdInAfter.EntityKind}).");
            }
            else
            {
                details.Add($"Previous ID {rebind.BeforeId.Value} was removed in after snapshot.");
            }

            if (beforeCatalog.TryGetValue(rebind.AfterId, out var afterIdInBefore)
                && IsEntityPresentInDomain(unslicedState.Before, beforeCatalog, expectedDomain, rebind.AfterId))
            {
                details.Add($"New ID {rebind.AfterId.Value} previously belonged to '{afterIdInBefore.DisplayName}' ({afterIdInBefore.EntityKind}) in before snapshot.");
            }
            else
            {
                details.Add($"New ID {rebind.AfterId.Value} was newly added in after snapshot.");
            }

            alerts.Add(new ImpactAlert(
                Kind: ImpactAlertKind.Modified,
                Target: symbolName,
                EntityKind: "SymbolicReference",
                DisplayName: displayName,
                Provenance: NormalizeProvenance(rebind.Provenance),
                Details: details));
        }

        // 2. Evaluate WatchProfile watchedParents, watchedProps, and watchedConfigs
        if (profile is not null)
        {
            var watchProv = new[] { new SourceProvenance(profileProvenanceSource, Line: null) };
            var hasPreIgnoreEntityScope = allScanDirs.Count > 0 || profile.WatchedIds.Count > 0;
            EvaluateWatchedParentsAndProps(
                unslicedState,
                profile,
                watchProv,
                afterCatalog,
                combinedRefs.Keys,
                ignoredSet,
                hasPreIgnoreEntityScope,
                alertedModifiedIds,
                AddReparentedAlert,
                alerts);

            EvaluateWatchedConfigs(
                unslicedState,
                profile,
                watchProv,
                alerts);
        }
        else if (symbolicResolution.AutoEvaluatedConfigs.Count > 0)
        {
            EvaluateAutoDetectedConfigs(
                unslicedState,
                symbolicResolution.AutoEvaluatedConfigs,
                alerts);
        }

        foreach (var (reparentedId, rep) in reparentedById)
        {
            alerts.Add(new ImpactAlert(
                Kind: ImpactAlertKind.Reparented,
                Target: reparentedId.Value,
                EntityKind: rep.EntityKind,
                DisplayName: rep.DisplayName,
                Provenance: NormalizeProvenance(rep.Provenance),
                Details: rep.Details));
        }

        // Sort alerts deterministically by urgency: Removed -> BrokenId -> Reparented -> Modified -> NewWatchedDescendant, then Target
        alerts.Sort(static (a, b) =>
        {
            var c = GetAlertUrgencyRank(a.Kind).CompareTo(GetAlertUrgencyRank(b.Kind));
            return c != 0 ? c : string.CompareOrdinal(a.Target, b.Target);
        });

        return new ImpactReport(
            ScannedFileCount: scanResult.ScannedFileCount,
            DistinctReferencedIdCount: combinedRefs.Count - suppressedModDeclaredIdCount,
            VerifiedIdCount: verifiedIds.Count,
            VerifiedIds: verifiedIds,
            Alerts: alerts)
        {
            ConfiguredScanDirCount = allScanDirs.Count,
            SkippedDllCount = scanResult.SkippedDllCount,
            SkippedGeneratedFileCount = scanResult.SkippedGeneratedFileCount,
            SuppressedModDeclaredIdCount = suppressedModDeclaredIdCount,
            ResolvedSymbolicSummary = symbolicResolution.ResolvedSymbolicSummary,
            SymbolicReferenceHint = symbolicResolution.UnresolvedSymbolicHint,
            WatchProfileWarning = watchProfileWarning,
        };
    }

    private static string? BuildWatchProfileOverlapWarning(
        WatchProfile? profile,
        HashSet<MongoId> profileWatchedIds,
        HashSet<MongoId> ignoredSet)
    {
        if (profile is null || profileWatchedIds.Count == 0 || ignoredSet.Count == 0)
        {
            return null;
        }

        var overlaps = profileWatchedIds
            .Where(ignoredSet.Contains)
            .Order()
            .ToArray();
        if (overlaps.Length == 0)
        {
            return null;
        }

        const int PreviewCap = 5;
        var listed = string.Join(", ", overlaps.Take(PreviewCap).Select(static id => id.Value));
        var remainder = overlaps.Length > PreviewCap
            ? string.Create(CultureInfo.InvariantCulture, $" (+{overlaps.Length - PreviewCap} more)")
            : string.Empty;
        var sourceClause = !string.IsNullOrWhiteSpace(profile.SourcePath)
            ? $" in '{profile.SourcePath}'"
            : string.Empty;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"Watch profile{sourceClause} lists {overlaps.Length} MongoId(s) in both 'watchedIds' and 'ignoredIds' ({listed}{remainder}); 'ignoredIds' takes precedence and suppresses alerts for overlapping ID(s).");
    }

    internal static HashSet<MongoId> ValidateAndBuildIgnoredSet(WatchProfile? profile)
    {
        if (profile is null)
        {
            return [];
        }

        var sourceLabel = string.IsNullOrWhiteSpace(profile.SourcePath) ? "<in-memory>" : profile.SourcePath;
        if (profile.SchemaVersion < SchemaConstants.MinSupportedWatchProfileSchemaVersion
            || profile.SchemaVersion > SchemaConstants.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported watch profile schemaVersion '{profile.SchemaVersion}' in '{sourceLabel}'. Expected '{SchemaConstants.MinSupportedWatchProfileSchemaVersion}'..'{SchemaConstants.CurrentSchemaVersion}'.");
        }

        var ignoredSet = new HashSet<MongoId>();
        if (profile.IgnoredIds is { } rawIgnoredIds)
        {
            foreach (var rawId in rawIgnoredIds)
            {
                if (!MongoId.TryParse(rawId, out var ignoredId))
                {
                    throw new InvalidDataException(
                        $"Invalid 24-hex MongoId '{rawId ?? "<null>"}' in watch profile '{sourceLabel}' property 'ignoredIds'.");
                }

                ignoredSet.Add(ignoredId);
            }
        }

        return ignoredSet;
    }

    private static void EvaluateWatchedParentsAndProps(
        UnslicedDiffState state,
        WatchProfile profile,
        IReadOnlyList<SourceProvenance> watchProv,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> afterCatalog,
        IEnumerable<MongoId> explicitWatchedIds,
        HashSet<MongoId> ignoredSet,
        bool hasPreIgnoreEntityScope,
        HashSet<MongoId> alertedModifiedIds,
        Action<MongoId, string, string, IEnumerable<SourceProvenance>, string> addReparentedAlert,
        List<ImpactAlert> alerts)
    {
        var beforeHierarchy = TemplateHierarchy.FromSnapshot(state.Before);
        var afterHierarchy = TemplateHierarchy.FromSnapshot(state.After);

        var newDescendants = new SortedDictionary<MongoId, List<string>>();
        var watchedSubtreeUnion = new HashSet<MongoId>();
        var seenParentQueries = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawParentQuery in profile.WatchedParents)
        {
            var parentQuery = rawParentQuery.Trim();
            if (parentQuery.Length == 0 || !seenParentQueries.Add(parentQuery))
            {
                continue;
            }

            var roots = state.CombinedHierarchy.ResolveMatchingRoots(parentQuery);
            if (roots.Count == 0)
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.BrokenId,
                    Target: parentQuery,
                    EntityKind: "WatchedParent",
                    DisplayName: null,
                    Provenance: watchProv,
                    Details: [$"Watched parent '{parentQuery}' did not match any template in before or after snapshot."]));
                continue;
            }

            var bSub = beforeHierarchy.ResolveSubtree(roots);
            var aSub = afterHierarchy.ResolveSubtree(roots);
            watchedSubtreeUnion.UnionWith(bSub);
            watchedSubtreeUnion.UnionWith(aSub);

            foreach (var id in bSub)
            {
                if (ignoredSet.Contains(id)
                    || !state.Before.Items.TryGetValue(id, out var bItem)
                    || !state.After.Items.TryGetValue(id, out var aItem))
                {
                    continue;
                }

                var kind = string.Equals(aItem.Type, "Node", StringComparison.OrdinalIgnoreCase) ? "Node" : "Item";
                var displayName = state.Names.GetItemName(id);
                if (!aSub.Contains(id))
                {
                    addReparentedAlert(
                        id,
                        kind,
                        displayName,
                        watchProv,
                        $"Moved out of watched parent '{parentQuery}' subtree ({FormatParentRef(bItem.ParentId, state.Names)} -> {FormatParentRef(aItem.ParentId, state.Names)}).");
                }
                else if (bItem.ParentId != aItem.ParentId)
                {
                    addReparentedAlert(
                        id,
                        kind,
                        displayName,
                        watchProv,
                        $"Direct parent changed within watched parent '{parentQuery}' subtree ({FormatParentRef(bItem.ParentId, state.Names)} -> {FormatParentRef(aItem.ParentId, state.Names)}).");
                }
            }

            foreach (var id in aSub)
            {
                if (!bSub.Contains(id) && !ignoredSet.Contains(id))
                {
                    if (!newDescendants.TryGetValue(id, out var matchedQueries))
                    {
                        matchedQueries = [];
                        newDescendants[id] = matchedQueries;
                    }

                    matchedQueries.Add(parentQuery);
                }
            }
        }

        foreach (var (newId, parentQueries) in newDescendants)
        {
            var kind = state.After.Items.TryGetValue(newId, out var tpl) ? tpl.Type : "Item";
            var displayName = state.Names.GetItemName(newId);
            var joinedParents = string.Join(", ", parentQueries.Select(static q => $"'{q}'"));
            alerts.Add(new ImpactAlert(
                Kind: ImpactAlertKind.NewWatchedDescendant,
                Target: newId.Value,
                EntityKind: kind,
                DisplayName: displayName,
                Provenance: watchProv,
                Details: [$"New {kind} added under watched parent {joinedParents}."]));
        }

        // Evaluate watchedProps against modified items
        if (profile.WatchedProps.Count > 0)
        {
            var explicitSet = explicitWatchedIds.ToHashSet();
            var hasScope = hasPreIgnoreEntityScope || seenParentQueries.Count > 0;

            foreach (var itemMod in state.Items.Modified)
            {
                if (ignoredSet.Contains(itemMod.Id) || alertedModifiedIds.Contains(itemMod.Id))
                {
                    continue;
                }

                if (hasScope && !watchedSubtreeUnion.Contains(itemMod.Id) && !explicitSet.Contains(itemMod.Id))
                {
                    continue;
                }

                var matchedPropChanges = MatchWatchedPropChanges(itemMod, profile.WatchedProps);
                if (matchedPropChanges.Count > 0)
                {
                    alertedModifiedIds.Add(itemMod.Id);
                    var info = afterCatalog.TryGetValue(itemMod.Id, out var cat)
                        ? cat
                        : (EntityKind: itemMod.Type, DisplayName: itemMod.DisplayName);

                    alerts.Add(new ImpactAlert(
                        Kind: ImpactAlertKind.Modified,
                        Target: itemMod.Id.Value,
                        EntityKind: info.EntityKind,
                        DisplayName: info.DisplayName,
                        Provenance: watchProv,
                        Details: matchedPropChanges));
                }
            }
        }
    }

    private static List<string> MatchWatchedPropChanges(ItemModification itemMod, IReadOnlyList<string> watchedProps)
    {
        var matches = new List<string>();
        foreach (var prop in watchedProps)
        {
            var normalized = prop.Trim();
            foreach (var spine in itemMod.SpineChanges)
            {
                if (SpineMatchesWatchedProp(spine.Field, normalized))
                {
                    matches.Add($"items: watched prop '{prop}' changed ({spine.Field}: {spine.Before ?? "null"} -> {spine.After ?? "null"})");
                }
            }

            foreach (var pc in itemMod.PropsChanges)
            {
                if (PathMatchesWatchedProp(pc.Path, normalized))
                {
                    matches.Add($"items: watched prop '{prop}' changed at {FormatJsonValueChangeInline($"_props.{pc.Path}", pc)}");
                }
            }
        }

        return matches;
    }

    private static bool SpineMatchesWatchedProp(string spineField, string watchedProp)
    {
        if (string.Equals(spineField, watchedProp, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return (string.Equals(spineField, "MaxUses", StringComparison.OrdinalIgnoreCase)
                && string.Equals(watchedProp, "MaximumNumberOfUsage", StringComparison.OrdinalIgnoreCase))
            || (string.Equals(spineField, "Name", StringComparison.OrdinalIgnoreCase)
                && string.Equals(watchedProp, "_name", StringComparison.OrdinalIgnoreCase))
            || (string.Equals(spineField, "ParentId", StringComparison.OrdinalIgnoreCase)
                && string.Equals(watchedProp, "_parent", StringComparison.OrdinalIgnoreCase))
            || (string.Equals(spineField, "ProtoId", StringComparison.OrdinalIgnoreCase)
                && string.Equals(watchedProp, "_proto", StringComparison.OrdinalIgnoreCase));
    }

    private static bool PathMatchesWatchedProp(string changePath, string watchedProp)
    {
        if (string.Equals(changePath, watchedProp, StringComparison.OrdinalIgnoreCase)
            || changePath.StartsWith($"{watchedProp}.", StringComparison.OrdinalIgnoreCase)
            || changePath.StartsWith($"{watchedProp}[", StringComparison.OrdinalIgnoreCase)
            || changePath.EndsWith($".{watchedProp}", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static int GetAlertUrgencyRank(ImpactAlertKind kind) =>
        kind switch
        {
            ImpactAlertKind.Removed => 0,
            ImpactAlertKind.BrokenId => 1,
            ImpactAlertKind.Reparented => 2,
            ImpactAlertKind.Modified => 3,
            ImpactAlertKind.NewWatchedDescendant => 4,
            _ => 5,
        };

    private static string FormatParentRef(MongoId? parentId, DiffNameResolver names) =>
        parentId is { } pid ? $"{names.GetItemName(pid)} ({pid.Value})" : "none";

    private static string ResolveCustomizationName(MongoId id, UnslicedDiffState state)
    {
        var afterName = state.Names.After.GetCustomizationName(id);
        return !string.Equals(afterName, id.Value, StringComparison.Ordinal)
            ? afterName
            : state.Names.Before.GetCustomizationName(id);
    }

    private static string FormatCustomizationParentRef(MongoId? parentId, UnslicedDiffState state) =>
        parentId is { } pid ? $"{ResolveCustomizationName(pid, state)} ({pid.Value})" : "none";

    private static string? FormatCustomizationMongoRef(MongoId? id, UnslicedDiffState state) =>
        id is { } pid ? $"{ResolveCustomizationName(pid, state)} ({pid.Value})" : null;

    private static SourceProvenance[] NormalizeProvenance(IEnumerable<SourceProvenance> raw) =>
        raw.Distinct()
            .OrderBy(static p => p.Source, StringComparer.Ordinal)
            .ThenBy(static p => p.Line ?? int.MaxValue)
            .ToArray();
}
