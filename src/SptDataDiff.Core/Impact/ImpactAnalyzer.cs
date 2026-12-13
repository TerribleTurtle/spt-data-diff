using System.Globalization;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Resolution;

namespace SptDataDiff.Core.Impact;

public static class ImpactAnalyzer
{
    private const int MaxConditionRecursionDepth = 16;

    private static readonly string[] ItemSubSlotArrayNames =
    [
        "Slots",
        "Grids",
        "Chambers",
        "StackSlots",
        "Cartridges",
    ];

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

    public static bool ContainsSnapshotCatalogId(SptSnapshot snapshot, MongoId id)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Items.ContainsKey(id)
            || snapshot.Customization.ContainsKey(id)
            || snapshot.Quests.ContainsKey(id)
            || snapshot.Traders.ContainsKey(id)
            || snapshot.Economy.HandbookCategories.ContainsKey(id)
            || snapshot.Hideout.Areas.ContainsKey(id)
            || snapshot.Hideout.Recipes.ContainsKey(id)
            || snapshot.Hideout.ScavRecipes.ContainsKey(id)
            || snapshot.Hideout.CustomisationGlobals.ContainsKey(id)
            || snapshot.Hideout.CustomisationSlots.ContainsKey(id)
            || snapshot.Globals.ItemPresets.ContainsKey(id)
            || HasLocationBaseId(snapshot, id)
            || HasTraderSuitId(snapshot, id)
            || HasStoryChapterId(snapshot, id)
            || HasQuestConditionId(snapshot, id)
            || HasQuestVariableId(snapshot, id)
            || HasItemSlotId(snapshot, id)
            || HasItemPrototypeId(snapshot, id)
            || HasConfigCatalogId(snapshot, id);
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

    private static void EvaluateAutoDetectedConfigs(
        UnslicedDiffState state,
        IReadOnlyDictionary<string, IReadOnlyList<SourceProvenance>> autoConfigs,
        List<ImpactAlert> alerts)
    {
        foreach (var (configFileName, rawProvenance) in autoConfigs)
        {
            var inBeforeFile = TryFindConfig(state.Before.Configs, configFileName, out var beforeFileName, out _);
            var inAfterFile = TryFindConfig(state.After.Configs, configFileName, out var afterFileName, out _);
            if (!inBeforeFile && !inAfterFile)
            {
                continue;
            }

            var provenance = NormalizeProvenance(rawProvenance);
            if (inBeforeFile && !inAfterFile)
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.Removed,
                    Target: beforeFileName,
                    EntityKind: "Config",
                    DisplayName: beforeFileName,
                    Provenance: provenance,
                    Details: [$"Watched config file '{beforeFileName}' was removed."]));
                continue;
            }

            var resolvedFileName = afterFileName;
            if (state.Configs.AddedFiles.Contains(resolvedFileName, StringComparer.Ordinal))
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.Modified,
                    Target: resolvedFileName,
                    EntityKind: "Config",
                    DisplayName: resolvedFileName,
                    Provenance: provenance,
                    Details: [$"Watched config file '{resolvedFileName}' was added."]));
            }
            else
            {
                var fileDiff = state.Configs.ModifiedFiles.FirstOrDefault(
                    f => string.Equals(f.FileName, resolvedFileName, StringComparison.Ordinal));
                if (fileDiff is not null)
                {
                    alerts.Add(new ImpactAlert(
                        Kind: ImpactAlertKind.Modified,
                        Target: resolvedFileName,
                        EntityKind: "Config",
                        DisplayName: resolvedFileName,
                        Provenance: provenance,
                        Details: FormatCappedJsonChanges($"configs ({resolvedFileName})", fileDiff.Changes)));
                }
            }
        }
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

    private static void EvaluateWatchedConfigs(
        UnslicedDiffState state,
        WatchProfile profile,
        IReadOnlyList<SourceProvenance> watchProv,
        List<ImpactAlert> alerts)
    {
        var seenSelectors = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawSelector in profile.WatchedConfigs)
        {
            var selector = rawSelector.Trim();
            if (selector.Length == 0)
            {
                continue;
            }

            var colonIdx = selector.IndexOf(':', StringComparison.Ordinal);
            var rawFile = colonIdx >= 0 ? selector[..colonIdx].Trim() : selector;
            var subPath = colonIdx >= 0 ? selector[(colonIdx + 1)..].Trim() : null;

            var normalizedTargetFile = NormalizeWatchedConfigFile(rawFile);
            if (IsGlobalsConfigFile(normalizedTargetFile))
            {
                EvaluateWatchedGlobalsSelector(state, selector, subPath, seenSelectors, watchProv, alerts);
                continue;
            }

            if (IsBotsCoreConfigFile(normalizedTargetFile))
            {
                EvaluateWatchedBotsCoreSelector(state, selector, subPath, seenSelectors, watchProv, alerts);
                continue;
            }

            var configTarget = normalizedTargetFile.StartsWith("configs/", StringComparison.OrdinalIgnoreCase)
                && normalizedTargetFile.Length > "configs/".Length
                ? normalizedTargetFile["configs/".Length..]
                : normalizedTargetFile;

            var requestedFileName = configTarget.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? configTarget
                : $"{configTarget}.json";

            var inBeforeFile = TryFindConfig(state.Before.Configs, requestedFileName, out var beforeFileName, out var bCfg);
            var inAfterFile = TryFindConfig(state.After.Configs, requestedFileName, out var afterFileName, out var aCfg);
            var resolvedFileName = inAfterFile ? afterFileName : (inBeforeFile ? beforeFileName : requestedFileName);

            var dedupKey = string.IsNullOrEmpty(subPath)
                ? resolvedFileName.ToUpperInvariant()
                : $"{resolvedFileName.ToUpperInvariant()}:{subPath}";
            if (!seenSelectors.Add(dedupKey))
            {
                continue;
            }

            if (!inBeforeFile && !inAfterFile)
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.BrokenId,
                    Target: selector,
                    EntityKind: "Config",
                    DisplayName: resolvedFileName,
                    Provenance: watchProv,
                    Details: [$"Watched config file '{requestedFileName}' does not exist in before or after snapshot."]));
                continue;
            }

            if (inBeforeFile && !inAfterFile)
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.Removed,
                    Target: selector,
                    EntityKind: "Config",
                    DisplayName: resolvedFileName,
                    Provenance: watchProv,
                    Details: [$"Watched config file '{resolvedFileName}' was removed."]));
                continue;
            }

            if (string.IsNullOrEmpty(subPath))
            {
                if (state.Configs.AddedFiles.Contains(resolvedFileName, StringComparer.Ordinal))
                {
                    alerts.Add(new ImpactAlert(
                        Kind: ImpactAlertKind.Modified,
                        Target: selector,
                        EntityKind: "Config",
                        DisplayName: resolvedFileName,
                        Provenance: watchProv,
                        Details: [$"Watched config file '{resolvedFileName}' was added."]));
                }
                else
                {
                    var fileDiff = state.Configs.ModifiedFiles.FirstOrDefault(f => string.Equals(f.FileName, resolvedFileName, StringComparison.Ordinal));
                    if (fileDiff is not null)
                    {
                        alerts.Add(new ImpactAlert(
                            Kind: ImpactAlertKind.Modified,
                            Target: selector,
                            EntityKind: "Config",
                            DisplayName: resolvedFileName,
                            Provenance: watchProv,
                            Details: FormatCappedJsonChanges($"configs ({resolvedFileName})", fileDiff.Changes)));
                    }
                }

                continue;
            }

            // Sub-path selector file.json:sub.path
            var inBeforePath = inBeforeFile && JsonSubPathExists(bCfg, subPath);
            var inAfterPath = inAfterFile && JsonSubPathExists(aCfg, subPath);

            if (!inBeforePath && !inAfterPath)
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.BrokenId,
                    Target: selector,
                    EntityKind: "Config",
                    DisplayName: selector,
                    Provenance: watchProv,
                    Details: [$"Watched config path '{selector}' does not exist in before or after snapshot."]));
                continue;
            }

            if (inBeforePath && !inAfterPath)
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.Removed,
                    Target: selector,
                    EntityKind: "Config",
                    DisplayName: selector,
                    Provenance: watchProv,
                    Details: [$"Watched config path '{selector}' was removed."]));
                continue;
            }

            if (!inBeforePath && inAfterPath)
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.Modified,
                    Target: selector,
                    EntityKind: "Config",
                    DisplayName: selector,
                    Provenance: watchProv,
                    Details: [$"Watched config path '{selector}' was added."]));
                continue;
            }

            var cfgDiff = state.Configs.ModifiedFiles.FirstOrDefault(f => string.Equals(f.FileName, resolvedFileName, StringComparison.Ordinal));
            if (cfgDiff is not null)
            {
                var matchingChanges = cfgDiff.Changes
                    .Where(c => ConfigChangeTouchesSelector(c.Path, subPath))
                    .ToArray();

                if (matchingChanges.Length > 0)
                {
                    alerts.Add(new ImpactAlert(
                        Kind: ImpactAlertKind.Modified,
                        Target: selector,
                        EntityKind: "Config",
                        DisplayName: selector,
                        Provenance: watchProv,
                        Details: FormatCappedJsonChanges($"configs ({resolvedFileName})", matchingChanges)));
                }
            }
        }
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

    internal static string NormalizeWatchedConfigFile(string rawFile)
    {
        var normalized = rawFile.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        var rest = normalized;
        if (rest.StartsWith("SPT_Runtime/", StringComparison.OrdinalIgnoreCase))
        {
            rest = rest["SPT_Runtime/".Length..];
        }

        if (rest.StartsWith("SPT_Data/", StringComparison.OrdinalIgnoreCase))
        {
            rest = rest["SPT_Data/".Length..];
        }
        else if (rest.StartsWith("Aki_Data/", StringComparison.OrdinalIgnoreCase))
        {
            rest = rest["Aki_Data/".Length..];
        }

        if (rest.StartsWith("Server/", StringComparison.OrdinalIgnoreCase))
        {
            rest = rest["Server/".Length..];
        }

        return rest.StartsWith("configs/", StringComparison.OrdinalIgnoreCase)
            || rest.StartsWith("database/", StringComparison.OrdinalIgnoreCase)
            ? rest
            : normalized;
    }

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

    private static bool IsGlobalsConfigFile(string normalizedFile) =>
        string.Equals(normalizedFile, "globals.json", StringComparison.OrdinalIgnoreCase)
        || string.Equals(normalizedFile, "globals", StringComparison.OrdinalIgnoreCase)
        || string.Equals(normalizedFile, "database/globals.json", StringComparison.OrdinalIgnoreCase)
        || string.Equals(normalizedFile, "database/globals", StringComparison.OrdinalIgnoreCase);

    private static bool IsBotsCoreConfigFile(string normalizedFile) =>
        string.Equals(normalizedFile, "bots/core.json", StringComparison.OrdinalIgnoreCase)
        || string.Equals(normalizedFile, "bots/core", StringComparison.OrdinalIgnoreCase)
        || string.Equals(normalizedFile, "database/bots/core.json", StringComparison.OrdinalIgnoreCase)
        || string.Equals(normalizedFile, "database/bots/core", StringComparison.OrdinalIgnoreCase);

    private static bool HasJsonObjectProperties(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        using var enumerator = element.EnumerateObject();
        return enumerator.MoveNext();
    }

    private static bool HasAnyGlobalsContent(GlobalsSection globals) =>
        HasJsonObjectProperties(globals.Config)
        || globals.Mastering.Count > 0
        || globals.ItemPresets.Count > 0
        || globals.BotPresets.Count > 0
        || globals.WeaponScatterings.Count > 0
        || globals.LocationInfection.Count > 0;

    private static void EvaluateWatchedGlobalsSelector(
        UnslicedDiffState state,
        string selector,
        string? subPath,
        HashSet<string> seenSelectors,
        IReadOnlyList<SourceProvenance> watchProv,
        List<ImpactAlert> alerts)
    {
        var dedupKey = string.IsNullOrEmpty(subPath)
            ? "GLOBALS.JSON"
            : $"GLOBALS.JSON:{subPath}";
        if (!seenSelectors.Add(dedupKey))
        {
            return;
        }

        var hasBefore = HasAnyGlobalsContent(state.Before.Globals);
        var hasAfter = HasAnyGlobalsContent(state.After.Globals);

        if (!hasBefore && !hasAfter)
        {
            alerts.Add(new ImpactAlert(
                Kind: ImpactAlertKind.BrokenId,
                Target: selector,
                EntityKind: "Config",
                DisplayName: "globals.json",
                Provenance: watchProv,
                Details: ["Watched config file 'globals.json' does not exist in before or after snapshot."]));
            return;
        }

        if (hasBefore && !hasAfter)
        {
            alerts.Add(new ImpactAlert(
                Kind: ImpactAlertKind.Removed,
                Target: selector,
                EntityKind: "Config",
                DisplayName: "globals.json",
                Provenance: watchProv,
                Details: ["Watched config file 'globals.json' was removed."]));
            return;
        }

        if (string.IsNullOrEmpty(subPath))
        {
            if (!hasBefore && hasAfter)
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.Modified,
                    Target: selector,
                    EntityKind: "Config",
                    DisplayName: "globals.json",
                    Provenance: watchProv,
                    Details: ["Watched config file 'globals.json' was added."]));
            }
            else if (state.Globals.HasChanges)
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.Modified,
                    Target: selector,
                    EntityKind: "Config",
                    DisplayName: "globals.json",
                    Provenance: watchProv,
                    Details: BuildGlobalsWholeFileSummaryDetails(state.Globals)));
            }

            return;
        }

        if (string.Equals(subPath, "config", StringComparison.OrdinalIgnoreCase))
        {
            var details = FormatCappedJsonChanges("globals (config)", state.Globals.ConfigChanges);

            var masteringCount = state.Globals.AddedMastering.Count + state.Globals.RemovedMastering.Count + state.Globals.ModifiedMastering.Count;
            if (masteringCount > 0)
            {
                details.Add($"globals (config.Mastering): {masteringCount.ToString(CultureInfo.InvariantCulture)} entry change(s)");
            }

            if (details.Count > 0)
            {
                alerts.Add(new ImpactAlert(ImpactAlertKind.Modified, selector, "Config", selector, watchProv, details));
            }

            return;
        }

        if (TryMatchPrefixedSubSelector(subPath, ["Mastering", "config.Mastering"], out var masteringKey))
        {
            EvaluateDictionaryDomainSelector(
                selector,
                "globals (Mastering)",
                masteringKey,
                k => state.Before.Globals.Mastering.ContainsKey(k),
                k => state.After.Globals.Mastering.ContainsKey(k),
                hasBefore,
                hasAfter,
                () => state.Globals.AddedMastering.Select(static x => $"added '{x.Name}' (none -> L2={IntStr(x.Level2)}, L3={IntStr(x.Level3)})")
                    .Concat(state.Globals.RemovedMastering.Select(static x => $"removed '{x.Name}' (L2={IntStr(x.Level2)}, L3={IntStr(x.Level3)} -> none)"))
                    .Concat(state.Globals.ModifiedMastering.Select(static x => $"'{x.Name}' ({FormatMasteringDelta(x)})"))
                    .ToList(),
                k => state.Globals.ModifiedMastering.FirstOrDefault(m => string.Equals(m.Name, k, StringComparison.Ordinal)) is { } mm
                    ? [$"globals (Mastering): '{k}' ({FormatMasteringDelta(mm)})"]
                    : [],
                watchProv,
                alerts);
            return;
        }

        if (TryMatchPrefixedSubSelector(subPath, ["ItemPresets"], out var presetKey))
        {
            EvaluateDictionaryDomainSelector(
                selector,
                "globals (ItemPresets)",
                presetKey,
                k => MongoId.TryParse(k, out var pid) && state.Before.Globals.ItemPresets.ContainsKey(pid),
                k => MongoId.TryParse(k, out var pid) && state.After.Globals.ItemPresets.ContainsKey(pid),
                hasBefore,
                hasAfter,
                () => state.Globals.AddedItemPresets.Select(static x => $"added '{x.DisplayName}' ({x.Id.Value})")
                    .Concat(state.Globals.RemovedItemPresets.Select(static x => $"removed '{x.DisplayName}' ({x.Id.Value})"))
                    .Concat(state.Globals.ModifiedItemPresets.Select(static x => $"'{x.DisplayName}' ({x.Id.Value}): {FormatItemPresetDelta(x)}"))
                    .ToList(),
                k => MongoId.TryParse(k, out var pid)
                    && state.Globals.ModifiedItemPresets.FirstOrDefault(m => m.Id == pid) is { } mp
                    ? [$"globals (ItemPresets): '{mp.DisplayName}' ({mp.Id.Value}): {FormatItemPresetDelta(mp)}"]
                    : [],
                watchProv,
                alerts);
            return;
        }

        if (TryMatchPrefixedSubSelector(subPath, ["bot_presets", "BotPresets"], out var botPresetKey))
        {
            EvaluateDictionaryDomainSelector(
                selector,
                "globals (bot_presets)",
                botPresetKey,
                k => state.Before.Globals.BotPresets.ContainsKey(k),
                k => state.After.Globals.BotPresets.ContainsKey(k),
                hasBefore,
                hasAfter,
                () => state.Globals.AddedBotPresets.Select(static x => $"added '{x}'")
                    .Concat(state.Globals.RemovedBotPresets.Select(static x => $"removed '{x}'"))
                    .Concat(state.Globals.ModifiedBotPresets.Select(static x => $"'{x.Key}' ({FormatJsonChangesPreview(x.Changes)})"))
                    .ToList(),
                k => state.Globals.ModifiedBotPresets.FirstOrDefault(m => string.Equals(m.Key, k, StringComparison.Ordinal)) is { } mb
                    ? FormatCappedJsonChanges($"globals (bot_presets[{k}])", mb.Changes)
                    : [],
                watchProv,
                alerts);
            return;
        }

        if (TryMatchPrefixedSubSelector(subPath, ["BotWeaponScatterings", "WeaponScatterings", "config.BotWeaponScatterings", "config.WeaponScatterings"], out var scatterKey))
        {
            EvaluateDictionaryDomainSelector(
                selector,
                "globals (BotWeaponScatterings)",
                scatterKey,
                k => state.Before.Globals.WeaponScatterings.ContainsKey(k),
                k => state.After.Globals.WeaponScatterings.ContainsKey(k),
                hasBefore,
                hasAfter,
                () => state.Globals.AddedWeaponScatterings.Select(static x => $"added '{x.Name}'")
                    .Concat(state.Globals.RemovedWeaponScatterings.Select(static x => $"removed '{x.Name}'"))
                    .Concat(state.Globals.ModifiedWeaponScatterings.Select(static x => $"'{x.Name}' ({string.Join("; ", x.ScalarChanges.Select(FormatScalarChange))})"))
                    .ToList(),
                k => state.Globals.ModifiedWeaponScatterings.FirstOrDefault(m => string.Equals(m.Name, k, StringComparison.Ordinal)) is { } ms
                    ? [$"globals (BotWeaponScatterings): '{k}' ({string.Join("; ", ms.ScalarChanges.Select(FormatScalarChange))})"]
                    : [],
                watchProv,
                alerts);
            return;
        }

        if (TryMatchPrefixedSubSelector(subPath, ["LocationInfection"], out var locInfKey))
        {
            EvaluateDictionaryDomainSelector(
                selector,
                "globals (LocationInfection)",
                locInfKey,
                k => state.Before.Globals.LocationInfection.ContainsKey(k),
                k => state.After.Globals.LocationInfection.ContainsKey(k),
                hasBefore,
                hasAfter,
                () => state.Globals.LocationInfectionChanges
                    .Select(static c => $"globals (LocationInfection): {c.Field} ({c.Before ?? "null"} -> {c.After ?? "null"})")
                    .ToList(),
                k => state.Globals.LocationInfectionChanges.FirstOrDefault(c => string.Equals(c.Field, k, StringComparison.Ordinal)) is { } ch
                    ? [$"globals (LocationInfection): {ch.Field} ({ch.Before ?? "null"} -> {ch.After ?? "null"})"]
                    : [],
                watchProv,
                alerts);
            return;
        }

        var cfgSubPath = subPath.StartsWith("config.", StringComparison.OrdinalIgnoreCase)
            ? subPath["config.".Length..]
            : subPath;

        EvaluateJsonConfigChangesSelector(
            selector,
            "globals (config)",
            state.Before.Globals.Config,
            state.After.Globals.Config,
            cfgSubPath,
            state.Globals.ConfigChanges,
            watchProv,
            alerts);
    }

    private static List<string> BuildGlobalsWholeFileSummaryDetails(GlobalsDiffSection globals)
    {
        var details = new List<string>();
        if (globals.ConfigChanges.Count > 0)
        {
            details.Add($"globals (config): {globals.ConfigChanges.Count.ToString(CultureInfo.InvariantCulture)} change(s)");
        }

        var mastering = globals.AddedMastering.Count + globals.RemovedMastering.Count + globals.ModifiedMastering.Count;
        if (mastering > 0)
        {
            details.Add($"globals (Mastering): {mastering.ToString(CultureInfo.InvariantCulture)} entry change(s)");
        }

        var presets = globals.AddedItemPresets.Count + globals.RemovedItemPresets.Count + globals.ModifiedItemPresets.Count;
        if (presets > 0)
        {
            details.Add($"globals (ItemPresets): {presets.ToString(CultureInfo.InvariantCulture)} preset change(s)");
        }

        var botPresets = globals.AddedBotPresets.Count + globals.RemovedBotPresets.Count + globals.ModifiedBotPresets.Count;
        if (botPresets > 0)
        {
            details.Add($"globals (bot_presets): {botPresets.ToString(CultureInfo.InvariantCulture)} preset change(s)");
        }

        var scatter = globals.AddedWeaponScatterings.Count + globals.RemovedWeaponScatterings.Count + globals.ModifiedWeaponScatterings.Count;
        if (scatter > 0)
        {
            details.Add($"globals (BotWeaponScatterings): {scatter.ToString(CultureInfo.InvariantCulture)} entry change(s)");
        }

        if (globals.LocationInfectionChanges.Count > 0)
        {
            details.Add($"globals (LocationInfection): {globals.LocationInfectionChanges.Count.ToString(CultureInfo.InvariantCulture)} map change(s)");
        }

        return details;
    }

    private static bool TryMatchPrefixedSubSelector(
        string subPath,
        IReadOnlyList<string> prefixes,
        out string? key)
    {
        foreach (var prefix in prefixes)
        {
            if (string.Equals(subPath, prefix, StringComparison.OrdinalIgnoreCase))
            {
                key = null;
                return true;
            }

            if (subPath.StartsWith($"{prefix}.", StringComparison.OrdinalIgnoreCase))
            {
                var tail = subPath[(prefix.Length + 1)..].Trim();
                if (tail.Length > 0)
                {
                    key = tail;
                    return true;
                }
            }

            if (subPath.StartsWith($"{prefix}[", StringComparison.OrdinalIgnoreCase)
                && subPath.EndsWith(']'))
            {
                var tail = subPath[(prefix.Length + 1)..^1].Trim();
                if (tail.Length > 0)
                {
                    key = tail;
                    return true;
                }
            }
        }

        key = null;
        return false;
    }

    private static void EvaluateDictionaryDomainSelector(
        string selector,
        string domainLabel,
        string? itemKey,
        Func<string, bool> existsInBefore,
        Func<string, bool> existsInAfter,
        bool domainExistsInBefore,
        bool domainExistsInAfter,
        Func<List<string>> getWholeDomainChanges,
        Func<string, List<string>> getSingleKeyChanges,
        IReadOnlyList<SourceProvenance> watchProv,
        List<ImpactAlert> alerts)
    {
        if (itemKey is null)
        {
            if (!domainExistsInBefore && !domainExistsInAfter)
            {
                alerts.Add(new ImpactAlert(
                    ImpactAlertKind.BrokenId,
                    selector,
                    "Config",
                    selector,
                    watchProv,
                    [$"Watched config path '{selector}' does not exist in before or after snapshot."]));
                return;
            }

            var allChanges = getWholeDomainChanges();
            if (allChanges.Count > 0)
            {
                var capped = CapDetails(allChanges, prefix: $"{domainLabel}: ");
                alerts.Add(new ImpactAlert(ImpactAlertKind.Modified, selector, "Config", selector, watchProv, capped));
            }

            return;
        }

        var inB = existsInBefore(itemKey);
        var inA = existsInAfter(itemKey);
        if (!inB && !inA)
        {
            alerts.Add(new ImpactAlert(
                ImpactAlertKind.BrokenId,
                selector,
                "Config",
                selector,
                watchProv,
                [$"Watched config path '{selector}' does not exist in before or after snapshot."]));
            return;
        }

        if (inB && !inA)
        {
            alerts.Add(new ImpactAlert(
                ImpactAlertKind.Removed,
                selector,
                "Config",
                selector,
                watchProv,
                [$"Watched config path '{selector}' was removed."]));
            return;
        }

        if (!inB && inA)
        {
            alerts.Add(new ImpactAlert(
                ImpactAlertKind.Modified,
                selector,
                "Config",
                selector,
                watchProv,
                [$"Watched config path '{selector}' was added."]));
            return;
        }

        var keyDetails = getSingleKeyChanges(itemKey);
        if (keyDetails.Count > 0)
        {
            alerts.Add(new ImpactAlert(ImpactAlertKind.Modified, selector, "Config", selector, watchProv, keyDetails));
        }
    }

    private static List<string> CapDetails(List<string> raw, string prefix)
    {
        const int MaxDetailLines = 10;
        var list = raw.Take(MaxDetailLines).Select(x => prefix + x).ToList();
        if (raw.Count > MaxDetailLines)
        {
            list.Add($"... (+{(raw.Count - MaxDetailLines).ToString(CultureInfo.InvariantCulture)} more)");
        }

        return list;
    }

    private static void EvaluateWatchedBotsCoreSelector(
        UnslicedDiffState state,
        string selector,
        string? subPath,
        HashSet<string> seenSelectors,
        IReadOnlyList<SourceProvenance> watchProv,
        List<ImpactAlert> alerts)
    {
        var dedupKey = string.IsNullOrEmpty(subPath)
            ? "BOTS/CORE.JSON"
            : $"BOTS/CORE.JSON:{subPath}";
        if (!seenSelectors.Add(dedupKey))
        {
            return;
        }

        var hasBefore = HasJsonObjectProperties(state.Before.Bots.Core);
        var hasAfter = HasJsonObjectProperties(state.After.Bots.Core);

        if (!hasBefore && !hasAfter)
        {
            alerts.Add(new ImpactAlert(
                Kind: ImpactAlertKind.BrokenId,
                Target: selector,
                EntityKind: "Config",
                DisplayName: "bots/core.json",
                Provenance: watchProv,
                Details: ["Watched config file 'bots/core.json' does not exist in before or after snapshot."]));
            return;
        }

        if (hasBefore && !hasAfter)
        {
            alerts.Add(new ImpactAlert(
                Kind: ImpactAlertKind.Removed,
                Target: selector,
                EntityKind: "Config",
                DisplayName: "bots/core.json",
                Provenance: watchProv,
                Details: ["Watched config file 'bots/core.json' was removed."]));
            return;
        }

        if (string.IsNullOrEmpty(subPath))
        {
            if (!hasBefore && hasAfter)
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.Modified,
                    Target: selector,
                    EntityKind: "Config",
                    DisplayName: "bots/core.json",
                    Provenance: watchProv,
                    Details: ["Watched config file 'bots/core.json' was added."]));
            }
            else if (state.Bots.CoreChanges.Count > 0)
            {
                alerts.Add(new ImpactAlert(
                    Kind: ImpactAlertKind.Modified,
                    Target: selector,
                    EntityKind: "Config",
                    DisplayName: "bots/core.json",
                    Provenance: watchProv,
                    Details: FormatCappedJsonChanges("bots (core.json)", state.Bots.CoreChanges)));
            }

            return;
        }

        EvaluateJsonConfigChangesSelector(
            selector,
            "bots (core.json)",
            state.Before.Bots.Core,
            state.After.Bots.Core,
            subPath,
            state.Bots.CoreChanges,
            watchProv,
            alerts);
    }

    private static void EvaluateJsonConfigChangesSelector(
        string selector,
        string label,
        JsonElement beforeRoot,
        JsonElement afterRoot,
        string subPath,
        IReadOnlyList<JsonValueChange> allChanges,
        IReadOnlyList<SourceProvenance> watchProv,
        List<ImpactAlert> alerts)
    {
        var inBeforePath = beforeRoot.ValueKind == JsonValueKind.Object && JsonSubPathExists(beforeRoot, subPath);
        var inAfterPath = afterRoot.ValueKind == JsonValueKind.Object && JsonSubPathExists(afterRoot, subPath);

        if (!inBeforePath && !inAfterPath)
        {
            alerts.Add(new ImpactAlert(
                Kind: ImpactAlertKind.BrokenId,
                Target: selector,
                EntityKind: "Config",
                DisplayName: selector,
                Provenance: watchProv,
                Details: [$"Watched config path '{selector}' does not exist in before or after snapshot."]));
            return;
        }

        if (inBeforePath && !inAfterPath)
        {
            alerts.Add(new ImpactAlert(
                Kind: ImpactAlertKind.Removed,
                Target: selector,
                EntityKind: "Config",
                DisplayName: selector,
                Provenance: watchProv,
                Details: [$"Watched config path '{selector}' was removed."]));
            return;
        }

        if (!inBeforePath && inAfterPath)
        {
            alerts.Add(new ImpactAlert(
                Kind: ImpactAlertKind.Modified,
                Target: selector,
                EntityKind: "Config",
                DisplayName: selector,
                Provenance: watchProv,
                Details: [$"Watched config path '{selector}' was added."]));
            return;
        }

        var matchingChanges = allChanges
            .Where(c => ConfigChangeTouchesSelector(c.Path, subPath))
            .ToArray();

        if (matchingChanges.Length > 0)
        {
            alerts.Add(new ImpactAlert(
                Kind: ImpactAlertKind.Modified,
                Target: selector,
                EntityKind: "Config",
                DisplayName: selector,
                Provenance: watchProv,
                Details: FormatCappedJsonChanges(label, matchingChanges)));
        }
    }

    private static bool TryFindConfig(
        IReadOnlyDictionary<string, JsonElement> configs,
        string requestedFileName,
        out string matchedFileName,
        out JsonElement element)
    {
        if (configs.TryGetValue(requestedFileName, out element))
        {
            matchedFileName = requestedFileName;
            return true;
        }

        foreach (var (key, val) in configs)
        {
            if (string.Equals(key, requestedFileName, StringComparison.OrdinalIgnoreCase))
            {
                matchedFileName = key;
                element = val;
                return true;
            }
        }

        matchedFileName = requestedFileName;
        element = default;
        return false;
    }

    private static bool ConfigChangeTouchesSelector(string changePath, string selectorPath) =>
        string.Equals(changePath, selectorPath, StringComparison.Ordinal)
        || changePath.StartsWith($"{selectorPath}.", StringComparison.Ordinal)
        || changePath.StartsWith($"{selectorPath}[", StringComparison.Ordinal)
        || selectorPath.StartsWith($"{changePath}.", StringComparison.Ordinal)
        || selectorPath.StartsWith($"{changePath}[", StringComparison.Ordinal);

    private static bool JsonSubPathExists(JsonElement root, string dotPath)
    {
        var current = root;
        foreach (var rawSegment in dotPath.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var seg = rawSegment.AsSpan();
            var bracketIdx = seg.IndexOf('[');
            var propSpan = bracketIdx >= 0 ? seg[..bracketIdx] : seg;

            if (!propSpan.IsEmpty)
            {
                if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(propSpan, out current))
                {
                    return false;
                }
            }

            while (bracketIdx >= 0)
            {
                var rest = seg[(bracketIdx + 1)..];
                var closeIdx = rest.IndexOf(']');
                if (closeIdx <= 0)
                {
                    return false;
                }

                var indexSpan = rest[..closeIdx];
                if (current.ValueKind != JsonValueKind.Array)
                {
                    return false;
                }

                if (int.TryParse(indexSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var arrIndex))
                {
                    if (arrIndex < 0 || arrIndex >= current.GetArrayLength())
                    {
                        return false;
                    }

                    current = current[arrIndex];
                }
                else if (TryFindArrayObjectByKey(current, indexSpan.ToString(), out var keyedElem))
                {
                    current = keyedElem;
                }
                else
                {
                    return false;
                }
                seg = rest[(closeIdx + 1)..];
                if (seg.IsEmpty)
                {
                    break;
                }

                if (seg[0] != '[')
                {
                    return false;
                }

                bracketIdx = 0;
            }
        }

        return true;
    }

    private static bool TryFindArrayObjectByKey(JsonElement arr, string keyToken, out JsonElement matched)
    {
        ReadOnlySpan<string> keyProps = ["_id", "id", "name", "Name", "traderId", "TemplateId", "templateId"];
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var propName in keyProps)
            {
                if (item.TryGetProperty(propName, out var propVal)
                    && propVal.ValueKind == JsonValueKind.String
                    && string.Equals(propVal.GetString(), keyToken, StringComparison.OrdinalIgnoreCase))
                {
                    matched = item;
                    return true;
                }
            }
        }

        matched = default;
        return false;
    }

    private static Dictionary<MongoId, (string EntityKind, string DisplayName)> BuildEntityCatalog(
        SptSnapshot snapshot,
        SptNameResolver names)
    {
        var catalog = new Dictionary<MongoId, (string EntityKind, string DisplayName)>();

        // 1a. Item sub-slot _id arrays (Slots, Grids, Chambers, StackSlots, Cartridges)
        foreach (var (itemId, tpl) in snapshot.Items)
        {
            CollectItemSubSlotsIntoCatalog(itemId, tpl.Props, names, catalog);
        }

        // 1b. Quest conditions (all 4 stages + recursive counter/visibility conditions) and StoryChapterId
        foreach (var (questId, quest) in snapshot.Quests)
        {
            if (quest.StoryChapterId is { } chapterId)
            {
                catalog.TryAdd(chapterId, ("StoryChapter", names.GetQuestName(chapterId)));
            }

            var questName = names.GetQuestName(questId);
            CollectQuestConditionsIntoCatalog(quest.Conditions.AvailableForStart, questName, catalog, depth: 0);
            CollectQuestConditionsIntoCatalog(quest.Conditions.AvailableForFinish, questName, catalog, depth: 0);
            CollectQuestConditionsIntoCatalog(quest.Conditions.Fail, questName, catalog, depth: 0);
            CollectQuestConditionsIntoCatalog(quest.Conditions.AutoStart, questName, catalog, depth: 0);
            CollectQuestVariablesIntoCatalog(quest, questName, catalog);
        }

        // 1c. Item, customization, and nested slot/grid/stackslot prototypes (_proto) — overwritten below when an ID is also a top-level entity
        foreach (var tpl in snapshot.Items.Values)
        {
            if (tpl.ProtoId is { } protoId)
            {
                catalog.TryAdd(protoId, ("ItemPrototype", ResolveConfigIdName(snapshot, protoId)));
            }

            CollectItemPrototypeIdsIntoCatalog(tpl.Props, snapshot, catalog);
        }

        foreach (var cust in snapshot.Customization.Values)
        {
            if (cust.ProtoId is { } protoId)
            {
                catalog.TryAdd(protoId, ("ItemPrototype", ResolveConfigIdName(snapshot, protoId)));
            }

            CollectItemPrototypeIdsIntoCatalog(cust.Props, snapshot, catalog);
        }

        // 2. Suits
        foreach (var trader in snapshot.Traders.Values)
        {
            foreach (var suit in trader.Suits)
            {
                var suitName = names.GetSuitName(suit.SuiteId);
                catalog[suit.SuiteId] = ("Suit", suitName);
                if (MongoId.TryParse(suit.Id, out var offerSuitId))
                {
                    catalog.TryAdd(offerSuitId, ("Suit", suitName));
                }
            }
        }

        // 3. Handbook categories
        foreach (var catId in snapshot.Economy.HandbookCategories.Keys)
        {
            catalog[catId] = ("HandbookCategory", names.GetHandbookCategoryName(catId));
        }

        // 4. Locations
        foreach (var loc in snapshot.Locations.Values)
        {
            if (MongoId.TryParse(loc.Base.BaseId, out var locId))
            {
                catalog[locId] = ("Location", names.GetLocationName(loc.MapKey));
            }
        }

        // 5. Traders
        foreach (var traderId in snapshot.Traders.Keys)
        {
            catalog[traderId] = ("Trader", names.GetTraderName(traderId));
        }

        // 6. Quests
        foreach (var questId in snapshot.Quests.Keys)
        {
            catalog[questId] = ("Quest", names.GetQuestName(questId));
        }

        // 6b. Hideout areas, recipes (crafting + scav case), and customisations (globals + slots)
        foreach (var (areaId, area) in snapshot.Hideout.Areas)
        {
            catalog[areaId] = ("HideoutArea", names.GetHideoutAreaName(area.Type));
        }

        foreach (var (recipeId, recipe) in snapshot.Hideout.Recipes)
        {
            catalog[recipeId] = ("HideoutRecipe", $"{names.GetItemName(recipe.EndProduct)} ({names.GetHideoutAreaName(recipe.AreaType)})");
        }

        foreach (var scavId in snapshot.Hideout.ScavRecipes.Keys)
        {
            catalog[scavId] = ("HideoutRecipe", $"Scav Case Recipe ({scavId.Value})");
        }

        foreach (var (custId, cust) in snapshot.Hideout.CustomisationGlobals)
        {
            var label = cust.ItemId is { } iid
                ? names.GetItemName(iid)
                : cust.SystemName;
            catalog[custId] = ("HideoutCustomisation", string.IsNullOrWhiteSpace(label) ? custId.Value : label);
        }

        foreach (var (slotId, slot) in snapshot.Hideout.CustomisationSlots)
        {
            var label = string.IsNullOrWhiteSpace(slot.SystemName)
                ? slotId.Value
                : $"{slot.SystemName} ({names.GetHideoutAreaName(slot.AreaTypeId)})";
            catalog[slotId] = ("HideoutCustomisation", label);
        }

        // 6c. Globals ItemPresets
        foreach (var (presetId, preset) in snapshot.Globals.ItemPresets)
        {
            var label = !string.IsNullOrWhiteSpace(preset.Name)
                ? preset.Name
                : (preset.RootTpl is { } rt ? $"{names.GetItemName(rt)} preset" : presetId.Value);
            catalog[presetId] = ("ItemPreset", label);
        }

        // 6d. Customization templates & category nodes
        foreach (var (custId, cust) in snapshot.Customization)
        {
            var kind = string.Equals(cust.Type, "Node", StringComparison.OrdinalIgnoreCase)
                ? "CustomizationNode"
                : "Customization";
            catalog[custId] = (kind, names.GetCustomizationName(custId));
        }

        // 7. Items & Nodes (highest priority)
        foreach (var (itemId, tpl) in snapshot.Items)
        {
            var kind = string.Equals(tpl.Type, "Node", StringComparison.OrdinalIgnoreCase) ? "Node" : "Item";
            catalog[itemId] = (kind, names.GetItemName(itemId));
        }

        // 8. Configs (lowest priority fallback via TryAdd so every typed entity above wins when shared; canonicalize first to strip ephemeral _items/_parent IDs)
        foreach (var (cfgName, rawCfg) in snapshot.Configs)
        {
            var canonicalCfg = ConfigsDiffEngine.CanonicalizeConfig(cfgName, rawCfg);
            CollectConfigIdsIntoCatalog(canonicalCfg, snapshot, catalog);
        }

        return catalog;
    }

    private static bool IsEntityPresentInDomain(
        SptSnapshot snapshot,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog,
        string entityKind,
        MongoId id) =>
        entityKind switch
        {
            "Item" or "Node" => snapshot.Items.ContainsKey(id),
            "Customization" or "CustomizationNode" => snapshot.Customization.ContainsKey(id),
            "ItemSlot" => HasItemSlotId(snapshot, id),
            "Quest" => snapshot.Quests.ContainsKey(id),
            "QuestCondition" => HasQuestConditionId(snapshot, id),
            "QuestVariable" => HasQuestVariableId(snapshot, id),
            "StoryChapter" => HasStoryChapterId(snapshot, id),
            "Trader" => snapshot.Traders.ContainsKey(id),
            "HandbookCategory" => snapshot.Economy.HandbookCategories.ContainsKey(id),
            "Location" => HasLocationBaseId(snapshot, id),
            "Suit" => HasTraderSuitId(snapshot, id)
                || snapshot.Customization.ContainsKey(id),
            "HideoutArea" => snapshot.Hideout.Areas.ContainsKey(id),
            "HideoutRecipe" => snapshot.Hideout.Recipes.ContainsKey(id) || snapshot.Hideout.ScavRecipes.ContainsKey(id),
            "HideoutCustomisation" => snapshot.Hideout.CustomisationGlobals.ContainsKey(id)
                || snapshot.Hideout.CustomisationSlots.ContainsKey(id),
            "ItemPreset" => snapshot.Globals.ItemPresets.ContainsKey(id),
            "ItemPrototype" => HasItemPrototypeId(snapshot, id),
            _ => catalog.ContainsKey(id),
        };

    private static void CollectConfigIdsIntoCatalog(
        JsonElement element,
        SptSnapshot snapshot,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (prop.Name.Length == MongoId.HexLength && MongoId.TryParse(prop.Name, out var keyId))
                    {
                        catalog.TryAdd(keyId, ("Config", ResolveConfigIdName(snapshot, keyId)));
                    }

                    CollectConfigIdsIntoCatalog(prop.Value, snapshot, catalog);
                }

                break;

            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    CollectConfigIdsIntoCatalog(child, snapshot, catalog);
                }

                break;

            case JsonValueKind.String:
            {
                var raw = element.GetString();
                if (raw is { Length: MongoId.HexLength } && MongoId.TryParse(raw, out var valId))
                {
                    catalog.TryAdd(valId, ("Config", ResolveConfigIdName(snapshot, valId)));
                }

                break;
            }
        }
    }

    private static bool HasLocationBaseId(SptSnapshot snapshot, MongoId id)
    {
        foreach (var loc in snapshot.Locations.Values)
        {
            if (MongoId.TryParse(loc.Base.BaseId, out var locId) && locId == id)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasTraderSuitId(SptSnapshot snapshot, MongoId id)
    {
        foreach (var trader in snapshot.Traders.Values)
        {
            foreach (var suit in trader.Suits)
            {
                if (suit.SuiteId == id || (MongoId.TryParse(suit.Id, out var offerSuitId) && offerSuitId == id))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasConfigCatalogId(SptSnapshot snapshot, MongoId id)
    {
        foreach (var (cfgName, rawCfg) in snapshot.Configs)
        {
            var canonicalCfg = ConfigsDiffEngine.CanonicalizeConfig(cfgName, rawCfg);
            if (ElementContainsConfigCatalogId(canonicalCfg, id))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ElementContainsConfigCatalogId(JsonElement element, MongoId id)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if ((prop.Name.Length == MongoId.HexLength
                            && MongoId.TryParse(prop.Name, out var keyId)
                            && keyId == id)
                        || ElementContainsConfigCatalogId(prop.Value, id))
                    {
                        return true;
                    }
                }

                return false;

            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    if (ElementContainsConfigCatalogId(child, id))
                    {
                        return true;
                    }
                }

                return false;

            case JsonValueKind.String:
                return element.GetString() is { Length: MongoId.HexLength } raw
                    && MongoId.TryParse(raw, out var valId)
                    && valId == id;

            default:
                return false;
        }
    }

    private static void CollectItemPrototypeIdsIntoCatalog(
        JsonElement element,
        SptSnapshot snapshot,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "_proto", StringComparison.Ordinal)
                        && prop.Value.ValueKind == JsonValueKind.String
                        && prop.Value.GetString() is { Length: MongoId.HexLength } rawProto
                        && MongoId.TryParse(rawProto, out var protoId))
                    {
                        catalog.TryAdd(protoId, ("ItemPrototype", ResolveConfigIdName(snapshot, protoId)));
                    }
                    else
                    {
                        CollectItemPrototypeIdsIntoCatalog(prop.Value, snapshot, catalog);
                    }
                }

                break;

            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    CollectItemPrototypeIdsIntoCatalog(child, snapshot, catalog);
                }

                break;
        }
    }

    private static bool HasItemPrototypeId(SptSnapshot snapshot, MongoId id)
    {
        if (snapshot.Items.ContainsKey(id) || snapshot.Customization.ContainsKey(id))
        {
            return true;
        }

        foreach (var tpl in snapshot.Items.Values)
        {
            if (tpl.ProtoId == id || ElementContainsPrototypeId(tpl.Props, id))
            {
                return true;
            }
        }

        foreach (var cust in snapshot.Customization.Values)
        {
            if (cust.ProtoId == id || ElementContainsPrototypeId(cust.Props, id))
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectItemSubSlotsIntoCatalog(
        MongoId itemId,
        JsonElement props,
        SptNameResolver names,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog)
    {
        if (props.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        string? itemDisplayName = null;
        foreach (var arrayName in ItemSubSlotArrayNames)
        {
            if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(props, arrayName, out var arrEl)
                || arrEl.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var slotEl in arrEl.EnumerateArray())
            {
                if (slotEl.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var rawId = LoaderJsonHelpers.ReadOptionalString(slotEl, "_id");
                if (rawId is not { Length: MongoId.HexLength } || !MongoId.TryParse(rawId, out var slotId))
                {
                    continue;
                }

                itemDisplayName ??= names.GetItemName(itemId);
                var rawSlotName = LoaderJsonHelpers.ReadOptionalString(slotEl, "_name");
                var slotLabel = !string.IsNullOrWhiteSpace(rawSlotName) ? rawSlotName : arrayName;
                catalog.TryAdd(slotId, ("ItemSlot", $"{itemDisplayName} ({slotLabel})"));
            }
        }
    }

    private static bool HasItemSlotId(SptSnapshot snapshot, MongoId id)
    {
        foreach (var tpl in snapshot.Items.Values)
        {
            if (tpl.Props.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var arrayName in ItemSubSlotArrayNames)
            {
                if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(tpl.Props, arrayName, out var arrEl)
                    || arrEl.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var slotEl in arrEl.EnumerateArray())
                {
                    if (slotEl.ValueKind == JsonValueKind.Object
                        && LoaderJsonHelpers.ReadOptionalString(slotEl, "_id") is { Length: MongoId.HexLength } rawId
                        && MongoId.TryParse(rawId, out var slotId)
                        && slotId == id)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static void CollectQuestConditionsIntoCatalog(
        IReadOnlyList<QuestCondition> conditions,
        string questName,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog,
        int depth)
    {
        if (depth > MaxConditionRecursionDepth)
        {
            return;
        }

        foreach (var cond in conditions)
        {
            if (cond.Id is { Length: MongoId.HexLength } && MongoId.TryParse(cond.Id, out var condId))
            {
                var label = !string.IsNullOrWhiteSpace(cond.ConditionType)
                    ? $"{questName} ({cond.ConditionType})"
                    : questName;
                catalog.TryAdd(condId, ("QuestCondition", label));
            }

            if (cond.CounterConditions.Count > 0)
            {
                CollectQuestConditionsIntoCatalog(cond.CounterConditions, questName, catalog, depth + 1);
            }

            if (cond.VisibilityConditions.Count > 0)
            {
                CollectQuestConditionsIntoCatalog(cond.VisibilityConditions, questName, catalog, depth + 1);
            }
        }
    }

    private static bool HasQuestConditionId(SptSnapshot snapshot, MongoId id)
    {
        foreach (var quest in snapshot.Quests.Values)
        {
            if (ConditionListContainsId(quest.Conditions.AvailableForStart, id, depth: 0)
                || ConditionListContainsId(quest.Conditions.AvailableForFinish, id, depth: 0)
                || ConditionListContainsId(quest.Conditions.Fail, id, depth: 0)
                || ConditionListContainsId(quest.Conditions.AutoStart, id, depth: 0))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ConditionListContainsId(IReadOnlyList<QuestCondition> conditions, MongoId id, int depth)
    {
        if (depth > MaxConditionRecursionDepth)
        {
            return false;
        }

        foreach (var cond in conditions)
        {
            if (cond.Id is { Length: MongoId.HexLength }
                && MongoId.TryParse(cond.Id, out var condId)
                && condId == id)
            {
                return true;
            }

            if ((cond.CounterConditions.Count > 0 && ConditionListContainsId(cond.CounterConditions, id, depth + 1))
                || (cond.VisibilityConditions.Count > 0 && ConditionListContainsId(cond.VisibilityConditions, id, depth + 1)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasStoryChapterId(SptSnapshot snapshot, MongoId id)
    {
        if (snapshot.Quests.ContainsKey(id))
        {
            return true;
        }

        foreach (var quest in snapshot.Quests.Values)
        {
            if (quest.StoryChapterId == id)
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectQuestVariablesIntoCatalog(
        QuestEntry quest,
        string questName,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog)
    {
        var label = $"{questName} (GlobalVariable)";
        CollectConditionQuestVariables(quest.Conditions.AvailableForStart, label, catalog, depth: 0);
        CollectConditionQuestVariables(quest.Conditions.AvailableForFinish, label, catalog, depth: 0);
        CollectConditionQuestVariables(quest.Conditions.Fail, label, catalog, depth: 0);
        CollectConditionQuestVariables(quest.Conditions.AutoStart, label, catalog, depth: 0);
        CollectRewardQuestVariables(quest.Rewards.Started, label, catalog);
        CollectRewardQuestVariables(quest.Rewards.Success, label, catalog);
        CollectRewardQuestVariables(quest.Rewards.Fail, label, catalog);
    }

    private static void CollectConditionQuestVariables(
        IReadOnlyList<QuestCondition> conditions,
        string label,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog,
        int depth)
    {
        if (depth > MaxConditionRecursionDepth)
        {
            return;
        }

        foreach (var cond in conditions)
        {
            if (string.Equals(cond.ConditionType, "GlobalVariableValue", StringComparison.Ordinal))
            {
                foreach (var target in cond.Targets)
                {
                    if (target is { Length: MongoId.HexLength } && MongoId.TryParse(target, out var varId))
                    {
                        catalog.TryAdd(varId, ("QuestVariable", label));
                    }
                }
            }

            if (cond.CounterConditions.Count > 0)
            {
                CollectConditionQuestVariables(cond.CounterConditions, label, catalog, depth + 1);
            }

            if (cond.VisibilityConditions.Count > 0)
            {
                CollectConditionQuestVariables(cond.VisibilityConditions, label, catalog, depth + 1);
            }
        }
    }

    private static void CollectRewardQuestVariables(
        IReadOnlyList<QuestReward> rewards,
        string label,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog)
    {
        foreach (var reward in rewards)
        {
            if (string.Equals(reward.Type, "GlobalVariable", StringComparison.Ordinal)
                && reward.Target is { Length: MongoId.HexLength }
                && MongoId.TryParse(reward.Target, out var varId))
            {
                catalog.TryAdd(varId, ("QuestVariable", label));
            }
        }
    }

    private static bool HasQuestVariableId(SptSnapshot snapshot, MongoId id)
    {
        foreach (var quest in snapshot.Quests.Values)
        {
            if (ConditionListContainsQuestVariableId(quest.Conditions.AvailableForStart, id, depth: 0)
                || ConditionListContainsQuestVariableId(quest.Conditions.AvailableForFinish, id, depth: 0)
                || ConditionListContainsQuestVariableId(quest.Conditions.Fail, id, depth: 0)
                || ConditionListContainsQuestVariableId(quest.Conditions.AutoStart, id, depth: 0)
                || RewardListContainsQuestVariableId(quest.Rewards.Started, id)
                || RewardListContainsQuestVariableId(quest.Rewards.Success, id)
                || RewardListContainsQuestVariableId(quest.Rewards.Fail, id))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ConditionListContainsQuestVariableId(IReadOnlyList<QuestCondition> conditions, MongoId id, int depth)
    {
        if (depth > MaxConditionRecursionDepth)
        {
            return false;
        }

        foreach (var cond in conditions)
        {
            if (string.Equals(cond.ConditionType, "GlobalVariableValue", StringComparison.Ordinal))
            {
                foreach (var target in cond.Targets)
                {
                    if (target is { Length: MongoId.HexLength }
                        && MongoId.TryParse(target, out var varId)
                        && varId == id)
                    {
                        return true;
                    }
                }
            }

            if ((cond.CounterConditions.Count > 0 && ConditionListContainsQuestVariableId(cond.CounterConditions, id, depth + 1))
                || (cond.VisibilityConditions.Count > 0 && ConditionListContainsQuestVariableId(cond.VisibilityConditions, id, depth + 1)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool RewardListContainsQuestVariableId(IReadOnlyList<QuestReward> rewards, MongoId id)
    {
        foreach (var reward in rewards)
        {
            if (string.Equals(reward.Type, "GlobalVariable", StringComparison.Ordinal)
                && reward.Target is { Length: MongoId.HexLength }
                && MongoId.TryParse(reward.Target, out var varId)
                && varId == id)
            {
                return true;
            }
        }

        return false;
    }

    private static bool ElementContainsPrototypeId(JsonElement element, MongoId id)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "_proto", StringComparison.Ordinal)
                        && prop.Value.ValueKind == JsonValueKind.String
                        && prop.Value.GetString() is { Length: MongoId.HexLength } rawProto
                        && MongoId.TryParse(rawProto, out var protoId))
                    {
                        if (protoId == id)
                        {
                            return true;
                        }
                    }
                    else if (ElementContainsPrototypeId(prop.Value, id))
                    {
                        return true;
                    }
                }

                return false;

            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    if (ElementContainsPrototypeId(child, id))
                    {
                        return true;
                    }
                }

                return false;

            default:
                return false;
        }
    }

    private static string ResolveConfigIdName(SptSnapshot snapshot, MongoId id)
    {
        if (snapshot.Locales.TryGetValue($"{id.Value} Name", out var upper) && !string.IsNullOrWhiteSpace(upper))
        {
            return upper;
        }

        if (snapshot.Locales.TryGetValue($"{id.Value} name", out var lower) && !string.IsNullOrWhiteSpace(lower))
        {
            return lower;
        }

        if (snapshot.Locales.TryGetValue(id.Value, out var bare) && !string.IsNullOrWhiteSpace(bare))
        {
            return bare;
        }

        return id.Value;
    }

    private static Dictionary<MongoId, List<string>> BuildUnslicedMutationIndex(UnslicedDiffState state)
    {
        var map = new Dictionary<MongoId, List<string>>();

        void AddReason(MongoId id, string detail)
        {
            if (!map.TryGetValue(id, out var list))
            {
                list = [];
                map[id] = list;
            }

            if (!list.Contains(detail, StringComparer.Ordinal))
            {
                list.Add(detail);
            }
        }

        // 1. Items
        foreach (var itemMod in state.Items.Modified)
        {
            const int MaxItemDetails = 5;
            var itemDeltas = new List<string>(itemMod.SpineChanges.Count + itemMod.PropsChanges.Count);
            foreach (var s in itemMod.SpineChanges)
            {
                itemDeltas.Add(FormatScalarChange(s));
            }

            foreach (var p in itemMod.PropsChanges)
            {
                itemDeltas.Add(FormatJsonValueChangeInline($"_props.{p.Path}", p));
            }

            foreach (var d in itemDeltas.Take(MaxItemDetails))
            {
                AddReason(itemMod.Id, $"items: {d}");
            }

            if (itemDeltas.Count > MaxItemDetails)
            {
                AddReason(itemMod.Id, $"items: ... (+{IntStr(itemDeltas.Count - MaxItemDetails)} more property change(s))");
            }
        }

        // 1b. Customization
        foreach (var (custId, bCust) in state.Before.Customization)
        {
            if (!state.After.Customization.TryGetValue(custId, out var aCust))
            {
                continue;
            }

            var custDeltas = DiffCustomizationDeltas(bCust, aCust, state);
            if (custDeltas.Count == 0)
            {
                continue;
            }

            const int MaxCustomizationDetails = 5;
            foreach (var d in custDeltas.Take(MaxCustomizationDetails))
            {
                AddReason(custId, $"customization: {d}");
            }

            if (custDeltas.Count > MaxCustomizationDetails)
            {
                AddReason(custId, $"customization: ... (+{IntStr(custDeltas.Count - MaxCustomizationDetails)} more property change(s))");
            }
        }

        // 2. Economy
        foreach (var catMod in state.Economy.ModifiedCategories)
        {
            AddReason(
                catMod.Id,
                $"economy: handbook category parent: {FormatOptionalNamedRef(catMod.BeforeParentDisplayName, catMod.BeforeParentId)} -> {FormatOptionalNamedRef(catMod.AfterParentDisplayName, catMod.AfterParentId)}");
        }

        foreach (var hbAdd in state.Economy.AddedHandbookItems)
        {
            AddReason(hbAdd.Id, $"economy: handbook item added (none -> {FormatNum(hbAdd.Price)} RUB in {hbAdd.CategoryDisplayName})");
        }

        foreach (var hbRem in state.Economy.RemovedHandbookItems)
        {
            AddReason(hbRem.Id, $"economy: handbook item removed ({FormatNum(hbRem.Price)} RUB in {hbRem.CategoryDisplayName} -> none)");
        }

        foreach (var hbMod in state.Economy.ModifiedHandbookItems)
        {
            if (hbMod.CategoryMove is { } cm)
            {
                AddReason(
                    hbMod.Id,
                    $"economy: handbook category: {FormatOptionalNamedRef(cm.BeforeParentDisplayName, cm.BeforeParentId)} -> {FormatOptionalNamedRef(cm.AfterParentDisplayName, cm.AfterParentId)}");
            }

            if (hbMod.PriceChange is { } pc)
            {
                AddReason(hbMod.Id, $"economy: handbook price: {FormatPriceDeltaInline(pc)}");
            }
        }

        foreach (var fleaAdd in state.Economy.AddedFleaPrices)
        {
            AddReason(fleaAdd.Id, $"economy: flea price: none -> {FormatNum(fleaAdd.Price)} RUB");
        }

        foreach (var fleaRem in state.Economy.RemovedFleaPrices)
        {
            AddReason(fleaRem.Id, $"economy: flea price: {FormatNum(fleaRem.Price)} RUB -> none");
        }

        foreach (var fleaMod in state.Economy.ModifiedFleaPrices)
        {
            AddReason(fleaMod.Id, $"economy: flea price: {FormatPriceDeltaInline(fleaMod.PriceChange)}");
        }

        // 3. Quests
        foreach (var qMod in state.Quests.Modified)
        {
            foreach (var s in qMod.ScalarChanges)
            {
                AddReason(qMod.Id, $"quests: {FormatScalarChange(s)}");
            }

            if (qMod.AvailableForStart.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestConditionStageDetail("AvailableForStart", qMod.AvailableForStart));
            }

            if (qMod.AvailableForFinish.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestConditionStageDetail("AvailableForFinish", qMod.AvailableForFinish));
            }

            if (qMod.FailConditions.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestConditionStageDetail("FailConditions", qMod.FailConditions));
            }

            if (qMod.AutoStart.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestConditionStageDetail("AutoStart", qMod.AutoStart));
            }

            if (qMod.StartedRewards.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestRewardStageDetail("StartedRewards", qMod.StartedRewards, state.Names));
            }

            if (qMod.SuccessRewards.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestRewardStageDetail("SuccessRewards", qMod.SuccessRewards, state.Names));
            }

            if (qMod.FailRewards.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestRewardStageDetail("FailRewards", qMod.FailRewards, state.Names));
            }
        }

        // 4. Traders
        foreach (var tMod in state.Traders.Modified)
        {
            AttributeTraderEntityMutations(tMod, AddReason);

            if (tMod.Offers is { } offers)
            {
                foreach (var a in offers.Added)
                {
                    AddReason(
                        a.Offer.RootTpl,
                        $"traders ({tMod.DisplayName}): offer count {IntStr(a.BeforeCount)} -> {IntStr(a.AfterCount)} (LL{IntStr(a.Offer.LoyaltyLevel)}, {FormatOfferCostSummary(a.Offer, state.Names)})");
                }

                foreach (var r in offers.Removed)
                {
                    AddReason(
                        r.Offer.RootTpl,
                        $"traders ({tMod.DisplayName}): offer count {IntStr(r.BeforeCount)} -> {IntStr(r.AfterCount)} (was LL{IntStr(r.Offer.LoyaltyLevel)}, {FormatOfferCostSummary(r.Offer, state.Names)})");
                }

                foreach (var m in offers.Modified)
                {
                    AddReason(
                        m.RootTpl,
                        $"traders ({tMod.DisplayName}): offer ({FormatTraderOfferDelta(m.Before, m.After, state.Names)})");
                }
            }

            if (tMod.Suits is { } suits)
            {
                foreach (var s in suits.Added)
                {
                    AddReason(
                        s.Suit.SuiteId,
                        $"traders ({tMod.DisplayName}): suit added (none -> LL{IntStr(s.Suit.Requirements.LoyaltyLevel)}, level {IntStr(s.Suit.Requirements.ProfileLevel)})");
                }

                foreach (var s in suits.Removed)
                {
                    AddReason(
                        s.Suit.SuiteId,
                        $"traders ({tMod.DisplayName}): suit removed (LL{IntStr(s.Suit.Requirements.LoyaltyLevel)}, level {IntStr(s.Suit.Requirements.ProfileLevel)} -> none)");
                }

                foreach (var s in suits.Modified)
                {
                    AddReason(
                        s.SuiteId,
                        $"traders ({tMod.DisplayName}): suit ({FormatTraderSuitDelta(s.Before, s.After)})");
                }
            }
        }

        // 5. Locations (attributing container-level changes to container IDs and loot/access/extract item changes to item IDs!)
        foreach (var addedMap in state.Locations.AddedMaps)
        {
            if (state.After.Locations.TryGetValue(addedMap.MapKey, out var addedLoc))
            {
                AttributeFullMapAccessAndExtractItems(addedLoc, addedMap.DisplayName, isAddedMap: true, AddReason);
            }
        }

        foreach (var removedMap in state.Locations.RemovedMaps)
        {
            if (state.Before.Locations.TryGetValue(removedMap.MapKey, out var removedLoc))
            {
                AttributeFullMapAccessAndExtractItems(removedLoc, removedMap.DisplayName, isAddedMap: false, AddReason);
            }
        }

        foreach (var locMod in state.Locations.ModifiedMaps)
        {
            if (state.After.Locations.TryGetValue(locMod.MapKey, out var afterLoc)
                && MongoId.TryParse(afterLoc.Base.BaseId, out var mapBaseId))
            {
                AttributeLocationEntityMutations(mapBaseId, locMod, AddReason);
            }

            if (locMod.Base is { } bDiff)
            {
                foreach (var k in bDiff.AccessKeys.Added)
                {
                    AddReason(k, $"locations ({locMod.DisplayName}): AccessKeys (none -> required)");
                }

                foreach (var k in bDiff.AccessKeys.Removed)
                {
                    AddReason(k, $"locations ({locMod.DisplayName}): AccessKeys (required -> none)");
                }

                foreach (var k in bDiff.AccessKeysPvE.Added)
                {
                    AddReason(k, $"locations ({locMod.DisplayName}): AccessKeysPvE (none -> required)");
                }

                foreach (var k in bDiff.AccessKeysPvE.Removed)
                {
                    AddReason(k, $"locations ({locMod.DisplayName}): AccessKeysPvE (required -> none)");
                }

                foreach (var modeDiff in bDiff.AccessRequirements)
                {
                    foreach (var a in modeDiff.Added)
                    {
                        AddReason(a.ItemId, $"locations ({locMod.DisplayName}): AccessRequirements ({modeDiff.Mode}): 0 -> {IntStr(a.Count)}");
                    }

                    foreach (var r in modeDiff.Removed)
                    {
                        AddReason(r.ItemId, $"locations ({locMod.DisplayName}): AccessRequirements ({modeDiff.Mode}): {IntStr(r.Count)} -> 0");
                    }

                    foreach (var m in modeDiff.Modified)
                    {
                        AddReason(m.ItemId, $"locations ({locMod.DisplayName}): AccessRequirements ({modeDiff.Mode}): {IntStr(m.BeforeCount)} -> {IntStr(m.AfterCount)}");
                    }
                }
            }

            if (locMod.Extracts is { } extDiff)
            {
                AttributeExitListMutations(extDiff.Exits, "exits", locMod.DisplayName, AddReason);
                AttributeSecretExitListMutations(extDiff.SecretExits, locMod.DisplayName, AddReason);
                AttributeExitListMutations(extDiff.AllExtracts, "allExtracts", locMod.DisplayName, AddReason);
            }

            if (locMod.StaticContainers is { } scDiff)
            {
                foreach (var c in scDiff.AddedContainers)
                {
                    AddReason(
                        c.ContainerId,
                        $"locations ({locMod.DisplayName}): static container count 0 -> {IntStr(c.Summary.TotalCount)}, sumProb 0 -> {FormatNum(c.Summary.SumProbability)}");
                }

                foreach (var c in scDiff.RemovedContainers)
                {
                    AddReason(
                        c.ContainerId,
                        $"locations ({locMod.DisplayName}): static container count {IntStr(c.Summary.TotalCount)} -> 0, sumProb {FormatNum(c.Summary.SumProbability)} -> 0");
                }

                foreach (var c in scDiff.ModifiedContainers)
                {
                    AddReason(
                        c.ContainerId,
                        $"locations ({locMod.DisplayName}): static container count {IntStr(c.Before.TotalCount)} -> {IntStr(c.After.TotalCount)}, sumProb {FormatNum(c.Before.SumProbability)} -> {FormatNum(c.After.SumProbability)}");
                }

                foreach (var f in scDiff.ForcedDeltas)
                {
                    AddReason(f.Forced.ItemTpl, $"locations ({locMod.DisplayName}): staticForced count {IntStr(f.BeforeCount)} -> {IntStr(f.AfterCount)}");
                    if (f.Forced.ContainerTpl is { } ct)
                    {
                        AddReason(ct, $"locations ({locMod.DisplayName}): staticForced container count {IntStr(f.BeforeCount)} -> {IntStr(f.AfterCount)}");
                    }
                }

                foreach (var w in scDiff.WeaponDeltas)
                {
                    AddReason(w.Weapon.RootTpl, $"locations ({locMod.DisplayName}): staticWeapons count {IntStr(w.BeforeCount)} -> {IntStr(w.AfterCount)}");
                }
            }

            if (locMod.StaticLoot is { } slDiff)
            {
                foreach (var c in slDiff.AddedContainers)
                {
                    AddReason(c.ContainerId, $"locations ({locMod.DisplayName}): staticLoot expectedItems 0 -> {FormatNum(c.ExpectedItemCount)}");
                    foreach (var i in c.Items)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): staticLoot in {c.ContainerDisplayName} (share 0% -> {FormatPctRatio(i.Share)}, weight 0 -> {FormatNum(i.RelativeProbability)})");
                    }
                }

                foreach (var c in slDiff.RemovedContainers)
                {
                    AddReason(c.ContainerId, $"locations ({locMod.DisplayName}): staticLoot expectedItems {FormatNum(c.ExpectedItemCount)} -> 0");
                    foreach (var i in c.Items)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): staticLoot in {c.ContainerDisplayName} (share {FormatPctRatio(i.Share)} -> 0%, weight {FormatNum(i.RelativeProbability)} -> 0)");
                    }
                }

                foreach (var c in slDiff.ModifiedContainers)
                {
                    if (c.DistributionChanged)
                    {
                        AddReason(
                            c.ContainerId,
                            $"locations ({locMod.DisplayName}): staticLoot expectedItems {FormatNum(c.BeforeExpectedItemCount)} -> {FormatNum(c.AfterExpectedItemCount)} (totalWeight {FormatNum(c.BeforeTotalPoolWeight)} -> {FormatNum(c.AfterTotalPoolWeight)})");
                    }

                    foreach (var i in c.AddedItems)
                    {
                        AddReason(
                            i.ItemId,
                            $"locations ({locMod.DisplayName}): staticLoot in {c.ContainerDisplayName} (share 0% -> {FormatPctRatio(i.Share)}, weight 0 -> {FormatNum(i.RelativeProbability)})");
                    }

                    foreach (var i in c.RemovedItems)
                    {
                        AddReason(
                            i.ItemId,
                            $"locations ({locMod.DisplayName}): staticLoot in {c.ContainerDisplayName} (share {FormatPctRatio(i.Share)} -> 0%, weight {FormatNum(i.RelativeProbability)} -> 0)");
                    }

                    foreach (var i in c.ModifiedItems)
                    {
                        AddReason(
                            i.ItemId,
                            $"locations ({locMod.DisplayName}): staticLoot in {c.ContainerDisplayName} (share {FormatPctRatio(i.Before.Share)} -> {FormatPctRatio(i.After.Share)}, weight {FormatNum(i.Before.RelativeProbability)} -> {FormatNum(i.After.RelativeProbability)})");
                    }
                }
            }

            if (locMod.StaticAmmo is { } saDiff)
            {
                foreach (var cal in saDiff.AddedCalibers)
                {
                    foreach (var i in cal.Items)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): staticAmmo ({cal.Caliber}) share 0% -> {FormatPctRatio(i.Share)}, weight 0 -> {FormatNum(i.RelativeProbability)}");
                    }
                }

                foreach (var cal in saDiff.RemovedCalibers)
                {
                    foreach (var i in cal.Items)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): staticAmmo ({cal.Caliber}) share {FormatPctRatio(i.Share)} -> 0%, weight {FormatNum(i.RelativeProbability)} -> 0");
                    }
                }

                foreach (var cal in saDiff.ModifiedCalibers)
                {
                    foreach (var i in cal.AddedItems)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): staticAmmo ({cal.Caliber}) share 0% -> {FormatPctRatio(i.Share)}, weight 0 -> {FormatNum(i.RelativeProbability)}");
                    }

                    foreach (var i in cal.RemovedItems)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): staticAmmo ({cal.Caliber}) share {FormatPctRatio(i.Share)} -> 0%, weight {FormatNum(i.RelativeProbability)} -> 0");
                    }

                    foreach (var i in cal.ModifiedItems)
                    {
                        AddReason(
                            i.ItemId,
                            $"locations ({locMod.DisplayName}): staticAmmo ({cal.Caliber}) share {FormatPctRatio(i.Before.Share)} -> {FormatPctRatio(i.After.Share)}, weight {FormatNum(i.Before.RelativeProbability)} -> {FormatNum(i.After.RelativeProbability)}");
                    }
                }
            }

            if (locMod.LooseLoot is { } llDiff)
            {
                foreach (var sp in llDiff.AddedSpawnpoints)
                {
                    AddReason(
                        sp.ItemId,
                        $"locations ({locMod.DisplayName}): looseLoot spawnpoints 0 -> {IntStr(sp.Summary.SpawnpointCount)} (expectedUnits 0 -> {FormatNum(sp.Summary.ExpectedUnits)})");
                }

                foreach (var sp in llDiff.RemovedSpawnpoints)
                {
                    AddReason(
                        sp.ItemId,
                        $"locations ({locMod.DisplayName}): looseLoot spawnpoints {IntStr(sp.Summary.SpawnpointCount)} -> 0 (expectedUnits {FormatNum(sp.Summary.ExpectedUnits)} -> 0)");
                }

                foreach (var sp in llDiff.ModifiedSpawnpoints)
                {
                    AddReason(
                        sp.ItemId,
                        $"locations ({locMod.DisplayName}): looseLoot spawnpoints {IntStr(sp.Before.SpawnpointCount)} -> {IntStr(sp.After.SpawnpointCount)} (expectedUnits {FormatNum(sp.Before.ExpectedUnits)} -> {FormatNum(sp.After.ExpectedUnits)})");
                }

                foreach (var spf in llDiff.AddedForced)
                {
                    AddReason(
                        spf.ItemId,
                        $"locations ({locMod.DisplayName}): looseLoot forced points 0 -> {IntStr(spf.Summary.PointCount)} (expectedUnits 0 -> {FormatNum(spf.Summary.ExpectedUnits)})");
                }

                foreach (var spf in llDiff.RemovedForced)
                {
                    AddReason(
                        spf.ItemId,
                        $"locations ({locMod.DisplayName}): looseLoot forced points {IntStr(spf.Summary.PointCount)} -> 0 (expectedUnits {FormatNum(spf.Summary.ExpectedUnits)} -> 0)");
                }

                foreach (var spf in llDiff.ModifiedForced)
                {
                    AddReason(
                        spf.ItemId,
                        $"locations ({locMod.DisplayName}): looseLoot forced points {IntStr(spf.Before.PointCount)} -> {IntStr(spf.After.PointCount)} (expectedUnits {FormatNum(spf.Before.ExpectedUnits)} -> {FormatNum(spf.After.ExpectedUnits)})");
                }
            }
        }

        // 6. Configs
        foreach (var cfgFile in state.Configs.ModifiedFiles)
        {
            foreach (var ch in cfgFile.Changes)
            {
                foreach (var id in ExtractMongoIdsFromJsonChange(ch))
                {
                    AddReason(id, $"configs ({cfgFile.FileName}): {FormatJsonChangeForReferencedId(ch, id)}");
                }
            }
        }

        // 7. Hideout
        foreach (var ch in state.Hideout.SettingsChanges)
        {
            foreach (var id in ExtractMongoIdsFromJsonChange(ch))
            {
                AddReason(id, $"hideout (settings): {FormatJsonChangeForReferencedId(ch, id)}");
            }
        }

        foreach (var areaMod in state.Hideout.ModifiedAreas)
        {
            AddReason(areaMod.Id, $"hideout: area '{areaMod.DisplayName}' ({FormatHideoutAreaDelta(areaMod)})");
        }

        foreach (var recAdd in state.Hideout.AddedRecipes)
        {
            AddReason(recAdd.EndProduct, $"hideout ({recAdd.AreaDisplayName}): craft recipe added (none -> x{IntStr(recAdd.Count)}, {FormatNum(recAdd.ProductionTime)}s)");
        }

        foreach (var recRem in state.Hideout.RemovedRecipes)
        {
            AddReason(recRem.EndProduct, $"hideout ({recRem.AreaDisplayName}): craft recipe removed (x{IntStr(recRem.Count)}, {FormatNum(recRem.ProductionTime)}s -> none)");
        }

        foreach (var recMod in state.Hideout.ModifiedRecipes)
        {
            var recipeDelta = FormatHideoutRecipeDelta(recMod.ScalarChanges, recMod.AddedRequirementsCount, recMod.RemovedRequirementsCount);
            AddReason(recMod.Id, $"hideout ({recMod.AreaDisplayName}): recipe ({recipeDelta})");
            AddReason(recMod.EndProduct, $"hideout ({recMod.AreaDisplayName}): craft recipe ({recipeDelta})");
            if (state.Before.Hideout.Recipes.TryGetValue(recMod.Id, out var bRec) && bRec.EndProduct != recMod.EndProduct)
            {
                AddReason(
                    bRec.EndProduct,
                    $"hideout ({recMod.AreaDisplayName}): craft recipe output: {state.Names.GetItemName(bRec.EndProduct)} -> {recMod.EndProductDisplayName}");
            }
        }

        foreach (var scavMod in state.Hideout.ModifiedScavRecipes)
        {
            var scavDelta = FormatHideoutRecipeDelta(scavMod.ScalarChanges, scavMod.AddedRequirementsCount, scavMod.RemovedRequirementsCount);
            AddReason(scavMod.Id, $"hideout: scav case recipe ({scavDelta})");
        }

        foreach (var custAdd in state.Hideout.AddedCustomisations)
        {
            if (custAdd.ItemId is { } iid)
            {
                AddReason(iid, $"hideout: customisation '{custAdd.SystemName}' added (none -> enabled={FormatBool(custAdd.IsEnabled)})");
            }
        }

        foreach (var custRem in state.Hideout.RemovedCustomisations)
        {
            if (custRem.ItemId is { } iid)
            {
                AddReason(iid, $"hideout: customisation '{custRem.SystemName}' removed (enabled={FormatBool(custRem.IsEnabled)} -> none)");
            }
        }

        foreach (var custMod in state.Hideout.ModifiedCustomisations)
        {
            var custDelta = FormatHideoutCustomisationDelta(custMod);
            AddReason(custMod.Id, $"hideout: customisation '{custMod.SystemName}' ({custDelta})");
            if (state.After.Hideout.CustomisationGlobals.TryGetValue(custMod.Id, out var aCust) && aCust.ItemId is { } aItemId)
            {
                AddReason(aItemId, $"hideout: customisation '{custMod.SystemName}' ({custDelta})");
            }

            if (state.Before.Hideout.CustomisationGlobals.TryGetValue(custMod.Id, out var bCust) && bCust.ItemId is { } bItemId)
            {
                AddReason(bItemId, $"hideout: customisation '{custMod.SystemName}' ({custDelta})");
            }
        }

        // 8. Globals
        foreach (var ch in state.Globals.ConfigChanges)
        {
            foreach (var id in ExtractMongoIdsFromJsonChange(ch))
            {
                AddReason(id, $"globals (config): {FormatJsonChangeForReferencedId(ch, id)}");
            }
        }

        foreach (var mAdd in state.Globals.AddedMastering)
        {
            foreach (var tpl in mAdd.Templates)
            {
                AddReason(tpl, $"globals (Mastering '{mAdd.Name}'): none -> L2={IntStr(mAdd.Level2)}, L3={IntStr(mAdd.Level3)}");
            }
        }

        foreach (var mRem in state.Globals.RemovedMastering)
        {
            foreach (var tpl in mRem.Templates)
            {
                AddReason(tpl, $"globals (Mastering '{mRem.Name}'): L2={IntStr(mRem.Level2)}, L3={IntStr(mRem.Level3)} -> none");
            }
        }

        foreach (var mMod in state.Globals.ModifiedMastering)
        {
            foreach (var tpl in mMod.Templates.Added)
            {
                AddReason(tpl, $"globals (Mastering '{mMod.Name}'): template membership absent -> included");
            }

            foreach (var tpl in mMod.Templates.Removed)
            {
                AddReason(tpl, $"globals (Mastering '{mMod.Name}'): template membership included -> removed");
            }

            if (mMod.ScalarChanges.Count > 0
                && state.After.Globals.Mastering.TryGetValue(mMod.Name, out var afterMastering))
            {
                var scalarSummary = string.Join("; ", mMod.ScalarChanges.Select(FormatScalarChange));
                foreach (var tpl in afterMastering.Templates)
                {
                    AddReason(tpl, $"globals (Mastering '{mMod.Name}'): {scalarSummary}");
                }
            }
        }

        foreach (var pAdd in state.Globals.AddedItemPresets)
        {
            if (pAdd.RootTpl is { } rt)
            {
                AddReason(rt, $"globals (ItemPresets): preset '{pAdd.DisplayName}' (none -> added)");
            }
        }

        foreach (var pRem in state.Globals.RemovedItemPresets)
        {
            if (pRem.RootTpl is { } rt)
            {
                AddReason(rt, $"globals (ItemPresets): preset '{pRem.DisplayName}' (present -> removed)");
            }
        }

        foreach (var pMod in state.Globals.ModifiedItemPresets)
        {
            var presetDelta = FormatItemPresetDelta(pMod);
            AddReason(pMod.Id, $"globals (ItemPresets): preset '{pMod.DisplayName}' ({presetDelta})");
            if (pMod.RootTpl is { } rt)
            {
                AddReason(rt, $"globals (ItemPresets): preset '{pMod.DisplayName}' ({presetDelta})");
            }
        }

        // 9. Bots
        foreach (var ch in state.Bots.CoreChanges)
        {
            foreach (var id in ExtractMongoIdsFromJsonChange(ch))
            {
                AddReason(id, $"bots (core.json): {FormatJsonChangeForReferencedId(ch, id)}");
            }
        }

        foreach (var botMod in state.Bots.ModifiedTypes)
        {
            foreach (var pc in botMod.PoolChanges)
            {
                AddReason(
                    pc.ItemId,
                    $"bots ({botMod.BotType}): {pc.PoolKind} ({pc.GroupKey}) weight {FormatNullableWeight(pc.BeforeWeight)} -> {FormatNullableWeight(pc.AfterWeight)}");
            }

            foreach (var mc in botMod.ModChanges)
            {
                AddReason(
                    mc.ParentItemId,
                    $"bots ({botMod.BotType}): mods ({mc.SlotName}) +{IntStr(mc.ModItems.Added.Count)} / -{IntStr(mc.ModItems.Removed.Count)}");
                foreach (var mid in mc.ModItems.Added)
                {
                    AddReason(mid, $"bots ({botMod.BotType}): mod pool ({mc.SlotName}) on {mc.ParentDisplayName} (absent -> allowed)");
                }

                foreach (var mid in mc.ModItems.Removed)
                {
                    AddReason(mid, $"bots ({botMod.BotType}): mod pool ({mc.SlotName}) on {mc.ParentDisplayName} (allowed -> removed)");
                }
            }
        }

        return map;
    }

    private static void AttributeFullMapAccessAndExtractItems(
        LocationData loc,
        string mapDisplayName,
        bool isAddedMap,
        Action<MongoId, string> addReason)
    {
        var suffix = isAddedMap ? "added with new map" : "removed with map";
        foreach (var (mode, items) in loc.Base.AccessRequirements)
        {
            foreach (var (itemId, cnt) in items)
            {
                if (cnt > 0)
                {
                    var transition = isAddedMap ? $"0 -> {IntStr(cnt)}" : $"{IntStr(cnt)} -> 0";
                    addReason(itemId, $"locations ({mapDisplayName}): AccessRequirements ({mode}): {transition} ({suffix})");
                }
            }
        }

        foreach (var exit in loc.Extracts.Exits)
        {
            if (exit.RequiredItemId is { } id)
            {
                var transition = isAddedMap ? $"0 -> {IntStr(exit.Count)}" : $"{IntStr(exit.Count)} -> 0";
                addReason(id, $"locations ({mapDisplayName}): exits ({exit.Name}): count {transition} ({suffix})");
            }
        }

        foreach (var secret in loc.Extracts.SecretExits)
        {
            if (secret.ItemId is { } id)
            {
                var transition = isAddedMap ? $"0s -> {FormatNum(secret.ExfiltrationTime)}s" : $"{FormatNum(secret.ExfiltrationTime)}s -> none";
                addReason(id, $"locations ({mapDisplayName}): secretExits ({secret.Name}): time {transition} ({suffix})");
            }
        }

        foreach (var allExt in loc.Extracts.AllExtracts)
        {
            if (allExt.RequiredItemId is { } id)
            {
                var transition = isAddedMap ? $"0 -> {IntStr(allExt.Count)}" : $"{IntStr(allExt.Count)} -> 0";
                addReason(id, $"locations ({mapDisplayName}): allExtracts ({allExt.Name}): count {transition} ({suffix})");
            }
        }
    }

    private static void AttributeExitListMutations(
        LocationExitListDiff diff,
        string sectionLabel,
        string mapDisplayName,
        Action<MongoId, string> addReason)
    {
        foreach (var a in diff.Added)
        {
            if (a.Exit.RequiredItemId is { } id)
            {
                addReason(
                    id,
                    $"locations ({mapDisplayName}): {sectionLabel} ({a.Exit.Name}) added (count 0 -> {IntStr(a.Exit.Count)}, chance {FormatNum(a.Exit.Chance)}%)");
            }
        }

        foreach (var r in diff.Removed)
        {
            if (r.Exit.RequiredItemId is { } id)
            {
                addReason(
                    id,
                    $"locations ({mapDisplayName}): {sectionLabel} ({r.Exit.Name}) removed (count {IntStr(r.Exit.Count)} -> 0)");
            }
        }

        foreach (var m in diff.Modified)
        {
            var bId = m.Before.RequiredItemId;
            var aId = m.After.RequiredItemId;
            if (bId is { } sameId && aId == sameId)
            {
                addReason(
                    sameId,
                    $"locations ({mapDisplayName}): {sectionLabel} ({m.After.Name}): {FormatLocationExitDelta(m.Before, m.After)}");
            }
            else
            {
                if (bId is { } removedReqId)
                {
                    addReason(
                        removedReqId,
                        $"locations ({mapDisplayName}): {sectionLabel} ({m.Before.Name}): requiredItem count {IntStr(m.Before.Count)} -> 0");
                }

                if (aId is { } addedReqId)
                {
                    addReason(
                        addedReqId,
                        $"locations ({mapDisplayName}): {sectionLabel} ({m.After.Name}): requiredItem count 0 -> {IntStr(m.After.Count)}");
                }
            }
        }
    }

    private static void AttributeSecretExitListMutations(
        SecretExitListDiff diff,
        string mapDisplayName,
        Action<MongoId, string> addReason)
    {
        foreach (var a in diff.Added)
        {
            if (a.Exit.ItemId is { } id)
            {
                addReason(
                    id,
                    $"locations ({mapDisplayName}): secretExits ({a.Exit.Name}) added (time 0s -> {FormatNum(a.Exit.ExfiltrationTime)}s)");
            }
        }

        foreach (var r in diff.Removed)
        {
            if (r.Exit.ItemId is { } id)
            {
                addReason(
                    id,
                    $"locations ({mapDisplayName}): secretExits ({r.Exit.Name}) removed (time {FormatNum(r.Exit.ExfiltrationTime)}s -> none)");
            }
        }

        foreach (var m in diff.Modified)
        {
            var bId = m.Before.ItemId;
            var aId = m.After.ItemId;
            if (bId is { } sameId && aId == sameId)
            {
                addReason(
                    sameId,
                    $"locations ({mapDisplayName}): secretExits ({m.After.Name}): {FormatSecretExitDelta(m.Before, m.After)}");
            }
            else
            {
                if (bId is { } removedItemId)
                {
                    addReason(
                        removedItemId,
                        $"locations ({mapDisplayName}): secretExits ({m.Before.Name}): item {removedItemId.Value} -> none");
                }

                if (aId is { } addedItemId)
                {
                    addReason(
                        addedItemId,
                        $"locations ({mapDisplayName}): secretExits ({m.After.Name}): item none -> {addedItemId.Value}");
                }
            }
        }
    }

    private static void AttributeTraderEntityMutations(TraderModification tMod, Action<MongoId, string> addReason)
    {
        var details = new List<string>();
        if (tMod.Base is { HasChanges: true } baseDiff)
        {
            foreach (var s in baseDiff.ScalarChanges
                .Concat(baseDiff.LoyaltyChanges)
                .Concat(baseDiff.InsuranceChanges)
                .Concat(baseDiff.RepairChanges))
            {
                details.Add(FormatScalarChange(s));
            }

            AppendSetDeltaIfChanged(details, "ItemsBuy.Category", baseDiff.ItemsBuyCategory);
            AppendSetDeltaIfChanged(details, "ItemsBuy.IdList", baseDiff.ItemsBuyIdList);
            AppendSetDeltaIfChanged(details, "ItemsBuyProhibited.Category", baseDiff.ItemsBuyProhibitedCategory);
            AppendSetDeltaIfChanged(details, "ItemsBuyProhibited.IdList", baseDiff.ItemsBuyProhibitedIdList);
            AppendSetDeltaIfChanged(details, "Insurance.ExcludedCategory", baseDiff.InsuranceExcludedCategory);
            AppendSetDeltaIfChanged(details, "Repair.ExcludedCategory", baseDiff.RepairExcludedCategory);
            AppendSetDeltaIfChanged(details, "Repair.ExcludedIdList", baseDiff.RepairExcludedIdList);
        }

        if (tMod.Offers is { HasChanges: true } offers)
        {
            details.Add($"offers (+{IntStr(offers.Added.Count)} added, -{IntStr(offers.Removed.Count)} removed, ~{IntStr(offers.Modified.Count)} modified)");
        }

        if (tMod.Suits is { HasChanges: true } suits)
        {
            details.Add($"suits (+{IntStr(suits.Added.Count)} added, -{IntStr(suits.Removed.Count)} removed, ~{IntStr(suits.Modified.Count)} modified)");
        }

        if (tMod.Services is { HasChanges: true } services)
        {
            details.Add($"services (+{IntStr(services.Added.Count)} added, -{IntStr(services.Removed.Count)} removed, ~{IntStr(services.Modified.Count)} modified)");
        }

        const int MaxTraderDetails = 6;
        foreach (var d in details.Take(MaxTraderDetails))
        {
            addReason(tMod.Id, $"traders: {d}");
        }

        if (details.Count > MaxTraderDetails)
        {
            addReason(tMod.Id, $"traders: ... (+{IntStr(details.Count - MaxTraderDetails)} more trader change(s))");
        }
    }

    private static void AttributeLocationEntityMutations(
        MongoId mapBaseId,
        LocationModification locMod,
        Action<MongoId, string> addReason)
    {
        var details = new List<string>();
        if (locMod.Base is { HasChanges: true } bDiff)
        {
            foreach (var s in bDiff.ScalarChanges)
            {
                details.Add(FormatScalarChange(s));
            }

            AppendSetDeltaIfChanged(details, "AccessKeys", bDiff.AccessKeys);
            AppendSetDeltaIfChanged(details, "AccessKeysPvE", bDiff.AccessKeysPvE);
            foreach (var req in bDiff.AccessRequirements)
            {
                details.Add($"AccessRequirements ({req.Mode}) (+{IntStr(req.Added.Count)} / -{IntStr(req.Removed.Count)} / ~{IntStr(req.Modified.Count)})");
            }
        }

        if (locMod.BossSpawns is { HasChanges: true } boss)
        {
            details.Add($"bossSpawns (+{IntStr(boss.Added.Count)} / -{IntStr(boss.Removed.Count)} / ~{IntStr(boss.Modified.Count)})");
        }

        if (locMod.Extracts is { HasChanges: true } ext)
        {
            var extCount = ext.Exits.Added.Count + ext.Exits.Removed.Count + ext.Exits.Modified.Count
                + ext.SecretExits.Added.Count + ext.SecretExits.Removed.Count + ext.SecretExits.Modified.Count
                + ext.AllExtracts.Added.Count + ext.AllExtracts.Removed.Count + ext.AllExtracts.Modified.Count;
            details.Add($"extracts ({IntStr(extCount)} change(s))");
        }

        if (locMod.StaticContainers is { HasChanges: true } sc)
        {
            var scCount = sc.AddedContainers.Count + sc.RemovedContainers.Count + sc.ModifiedContainers.Count + sc.ForcedDeltas.Count + sc.WeaponDeltas.Count;
            details.Add($"staticContainers ({IntStr(scCount)} change(s))");
        }

        if (locMod.StaticLoot is { HasChanges: true } sl)
        {
            var slCount = sl.AddedContainers.Count + sl.RemovedContainers.Count + sl.ModifiedContainers.Count;
            details.Add($"staticLoot ({IntStr(slCount)} container pool(s))");
        }

        if (locMod.StaticAmmo is { HasChanges: true } sa)
        {
            var saCount = sa.AddedCalibers.Count + sa.RemovedCalibers.Count + sa.ModifiedCalibers.Count;
            details.Add($"staticAmmo ({IntStr(saCount)} caliber(s))");
        }

        if (locMod.LooseLoot is { HasChanges: true } ll)
        {
            var llCount = ll.AddedSpawnpoints.Count + ll.RemovedSpawnpoints.Count + ll.ModifiedSpawnpoints.Count
                + ll.AddedForced.Count + ll.RemovedForced.Count + ll.ModifiedForced.Count;
            details.Add($"looseLoot ({IntStr(llCount)} item(s))");
        }

        const int MaxLocDetails = 6;
        foreach (var d in details.Take(MaxLocDetails))
        {
            addReason(mapBaseId, $"locations ({locMod.DisplayName}): {d}");
        }

        if (details.Count > MaxLocDetails)
        {
            addReason(mapBaseId, $"locations ({locMod.DisplayName}): ... (+{IntStr(details.Count - MaxLocDetails)} more map change(s))");
        }
    }

    private static void AppendSetDeltaIfChanged(List<string> details, string label, MongoIdSetDiff diff)
    {
        if (diff.HasChanges)
        {
            details.Add($"{label} (+{IntStr(diff.Added.Count)} / -{IntStr(diff.Removed.Count)})");
        }
    }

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
            parts.Add($"{m.After.Type}: {FormatQuestRewardValue(m.Before, names)} -> {FormatQuestRewardValue(m.After, names)}");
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
            return $"{names.GetItemName(root.Tpl)} x{IntStr(qty)}";
        }

        if (reward.Value is { } val)
        {
            return FormatNum(val);
        }

        return reward.Target ?? reward.Type;
    }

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

    private static HashSet<MongoId> ExtractMongoIdsFromJsonChange(JsonValueChange change)
    {
        var ids = new HashSet<MongoId>();

        // Extract 24-hex tokens from path segments
        foreach (var token in change.Path.Split(['.', '[', ']', '='], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length == MongoId.HexLength && MongoId.TryParse(token, out var pid))
            {
                ids.Add(pid);
            }
        }

        if (change.SetAdded is not null)
        {
            ids.UnionWith(change.SetAdded);
        }

        if (change.SetRemoved is not null)
        {
            ids.UnionWith(change.SetRemoved);
        }

        if (change.MultisetDeltas is not null)
        {
            foreach (var d in change.MultisetDeltas)
            {
                if (MongoId.TryParse(d.Element, out var mid))
                {
                    ids.Add(mid);
                }
            }
        }

        if (change.BeforeValue is { } bv)
        {
            CollectJsonMongoIds(bv, ids);
        }

        if (change.AfterValue is { } av)
        {
            CollectJsonMongoIds(av, ids);
        }

        return ids;
    }

    private static void CollectJsonMongoIds(JsonElement el, HashSet<MongoId> ids)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.String:
            {
                var s = el.GetString();
                if (s is { Length: MongoId.HexLength } && MongoId.TryParse(s, out var id))
                {
                    ids.Add(id);
                }

                break;
            }

            case JsonValueKind.Array:
                foreach (var item in el.EnumerateArray())
                {
                    CollectJsonMongoIds(item, ids);
                }

                break;

            case JsonValueKind.Object:
                foreach (var prop in el.EnumerateObject())
                {
                    if (prop.Name.Length == MongoId.HexLength && MongoId.TryParse(prop.Name, out var kid))
                    {
                        ids.Add(kid);
                    }

                    CollectJsonMongoIds(prop.Value, ids);
                }

                break;
        }
    }

    private static SourceProvenance[] NormalizeProvenance(IEnumerable<SourceProvenance> raw) =>
        raw.Distinct()
            .OrderBy(static p => p.Source, StringComparer.Ordinal)
            .ThenBy(static p => p.Line ?? int.MaxValue)
            .ToArray();

    private static List<string> DiffCustomizationDeltas(
        CustomizationTemplate before,
        CustomizationTemplate after,
        UnslicedDiffState state)
    {
        var deltas = new List<string>();

        if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal))
        {
            deltas.Add(FormatScalarChange(new ScalarFieldChange("Name", before.Name, after.Name)));
        }

        if (before.ParentId != after.ParentId)
        {
            deltas.Add(FormatScalarChange(new ScalarFieldChange(
                "ParentId",
                FormatCustomizationMongoRef(before.ParentId, state),
                FormatCustomizationMongoRef(after.ParentId, state))));
        }

        if (!string.Equals(before.Type, after.Type, StringComparison.Ordinal))
        {
            deltas.Add(FormatScalarChange(new ScalarFieldChange("Type", before.Type, after.Type)));
        }

        if (before.ProtoId != after.ProtoId)
        {
            deltas.Add(FormatScalarChange(new ScalarFieldChange(
                "ProtoId",
                FormatCustomizationMongoRef(before.ProtoId, state),
                FormatCustomizationMongoRef(after.ProtoId, state))));
        }

        foreach (var p in JsonElementDiffer.DiffItemProps(before.Props, after.Props))
        {
            deltas.Add(FormatJsonValueChangeInline($"_props.{p.Path}", p));
        }

        return deltas;
    }
}
