using System.Globalization;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Resolution;

namespace SptDataDiff.Core.Impact;

public static class ImpactAnalyzer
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
        IReadOnlyList<string>? excludeFiles = excludedWatchPath is not null ? [excludedWatchPath] : null;

        var scanResult = ModDirectoryScanner.ScanDirectories(
            allScanDirs,
            includeTests: options.IncludeTests,
            excludeDirsOverride: profile?.ExcludeDirs,
            excludeFiles: excludeFiles);

        // Merge scanned IDs + WatchProfile.WatchedIds
        var combinedRefs = new SortedDictionary<MongoId, List<SourceProvenance>>();
        foreach (var (id, provs) in scanResult.ReferencesById)
        {
            combinedRefs[id] = [.. provs];
        }

        var profileProvenanceSource = profile?.SourcePath is { Length: > 0 } sp
            ? Path.GetFullPath(sp)
            : "watchProfile";

        if (profile is not null)
        {
            foreach (var rawId in profile.WatchedIds)
            {
                if (MongoId.TryParse(rawId, out var wid))
                {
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

        var beforeCatalog = BuildEntityCatalog(unslicedState.Before, unslicedState.Names.Before);
        var afterCatalog = BuildEntityCatalog(unslicedState.After, unslicedState.Names.After);
        var unslicedMutations = BuildUnslicedMutationIndex(unslicedState);

        var verifiedIds = new List<VerifiedEntityRef>();
        var alerts = new List<ImpactAlert>();
        var alertedModifiedIds = new HashSet<MongoId>();
        var reparentedById = new SortedDictionary<MongoId, (string EntityKind, string DisplayName, List<SourceProvenance> Provenance, List<string> Details)>();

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

        // Sort alerts deterministically: Kind -> Target
        alerts.Sort(static (a, b) =>
        {
            var c = a.Kind.CompareTo(b.Kind);
            return c != 0 ? c : string.CompareOrdinal(a.Target, b.Target);
        });

        return new ImpactReport(
            ScannedFileCount: scanResult.ScannedFileCount,
            DistinctReferencedIdCount: combinedRefs.Count,
            VerifiedIdCount: verifiedIds.Count,
            VerifiedIds: verifiedIds,
            Alerts: alerts);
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

            var bSub = beforeHierarchy.ResolveSubtree(parentQuery);
            var aSub = afterHierarchy.ResolveSubtree(parentQuery);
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
                    matches.Add($"items: watched prop '{prop}' changed at _props.{pc.Path} ({pc.Kind})");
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

            var normalizedTargetFile = rawFile.Replace('\\', '/');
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

            var requestedFileName = rawFile.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? rawFile
                : $"{rawFile}.json";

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
                            Details: [$"Watched config '{resolvedFileName}' has {fileDiff.Changes.Count.ToString(CultureInfo.InvariantCulture)} change(s)."]));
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
                    const int MaxDetailLines = 10;
                    var details = matchingChanges
                        .Take(MaxDetailLines)
                        .Select(c => $"configs ({resolvedFileName}): {c.Path} ({c.Kind})")
                        .ToList();
                    if (matchingChanges.Length > MaxDetailLines)
                    {
                        var extraCount = matchingChanges.Length - MaxDetailLines;
                        details.Add($"... (+{extraCount.ToString(CultureInfo.InvariantCulture)} more)");
                    }

                    alerts.Add(new ImpactAlert(
                        Kind: ImpactAlertKind.Modified,
                        Target: selector,
                        EntityKind: "Config",
                        DisplayName: selector,
                        Provenance: watchProv,
                        Details: details));
                }
            }
        }
    }

    private static string FormatParentRef(MongoId? parentId, DiffNameResolver names) =>
        parentId is { } pid ? $"{names.GetItemName(pid)} ({pid.Value})" : "none";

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
            var details = new List<string>();
            foreach (var c in state.Globals.ConfigChanges.Take(10))
            {
                details.Add($"globals (config): {c.Path} ({c.Kind})");
            }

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
                () => state.Globals.AddedMastering.Select(static x => $"added '{x.Name}'")
                    .Concat(state.Globals.RemovedMastering.Select(static x => $"removed '{x.Name}'"))
                    .Concat(state.Globals.ModifiedMastering.Select(static x => $"modified '{x.Name}'"))
                    .ToList(),
                k => state.Globals.ModifiedMastering.Any(m => string.Equals(m.Name, k, StringComparison.Ordinal))
                    ? [$"globals (Mastering): '{k}' modified"]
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
                    .Concat(state.Globals.ModifiedItemPresets.Select(static x => $"modified '{x.DisplayName}' ({x.Id.Value})"))
                    .ToList(),
                k => MongoId.TryParse(k, out var pid)
                    && state.Globals.ModifiedItemPresets.FirstOrDefault(m => m.Id == pid) is { } mp
                    ? [$"globals (ItemPresets): '{mp.DisplayName}' ({mp.Id.Value}) modified"]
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
                    .Concat(state.Globals.ModifiedBotPresets.Select(static x => $"modified '{x.Key}'"))
                    .ToList(),
                k => state.Globals.ModifiedBotPresets.FirstOrDefault(m => string.Equals(m.Key, k, StringComparison.Ordinal)) is { } mb
                    ? mb.Changes.Take(10).Select(c => $"globals (bot_presets[{k}]): {c.Path} ({c.Kind})").ToList()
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
                    .Concat(state.Globals.ModifiedWeaponScatterings.Select(static x => $"modified '{x.Name}'"))
                    .ToList(),
                k => state.Globals.ModifiedWeaponScatterings.Any(m => string.Equals(m.Name, k, StringComparison.Ordinal))
                    ? [$"globals (BotWeaponScatterings): '{k}' modified"]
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
                    Details: [$"Watched config 'bots/core.json' has {state.Bots.CoreChanges.Count.ToString(CultureInfo.InvariantCulture)} change(s)."]));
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
            const int MaxDetailLines = 10;
            var details = matchingChanges
                .Take(MaxDetailLines)
                .Select(c => $"{label}: {c.Path} ({c.Kind})")
                .ToList();
            if (matchingChanges.Length > MaxDetailLines)
            {
                details.Add($"... (+{(matchingChanges.Length - MaxDetailLines).ToString(CultureInfo.InvariantCulture)} more)");
            }

            alerts.Add(new ImpactAlert(
                Kind: ImpactAlertKind.Modified,
                Target: selector,
                EntityKind: "Config",
                DisplayName: selector,
                Provenance: watchProv,
                Details: details));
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

        // 1. Configs (lowest priority so typed entities win when shared; canonicalize first to strip ephemeral _items/_parent IDs)
        foreach (var (cfgName, rawCfg) in snapshot.Configs)
        {
            var canonicalCfg = ConfigsDiffEngine.CanonicalizeConfig(cfgName, rawCfg);
            CollectConfigIdsIntoCatalog(canonicalCfg, snapshot, catalog);
        }

        // 1b. Item and nested slot/grid/stackslot prototypes (_proto) — overwritten below when an ID is also a top-level entity
        foreach (var tpl in snapshot.Items.Values)
        {
            if (tpl.ProtoId is { } protoId)
            {
                catalog.TryAdd(protoId, ("ItemPrototype", ResolveConfigIdName(snapshot, protoId)));
            }

            CollectItemPrototypeIdsIntoCatalog(tpl.Props, snapshot, catalog);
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

        // 7. Items & Nodes (highest priority)
        foreach (var (itemId, tpl) in snapshot.Items)
        {
            var kind = string.Equals(tpl.Type, "Node", StringComparison.OrdinalIgnoreCase) ? "Node" : "Item";
            catalog[itemId] = (kind, names.GetItemName(itemId));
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
            "Quest" => snapshot.Quests.ContainsKey(id),
            "Trader" => snapshot.Traders.ContainsKey(id),
            "HandbookCategory" => snapshot.Economy.HandbookCategories.ContainsKey(id),
            "Location" => snapshot.Locations.Values.Any(l => MongoId.TryParse(l.Base.BaseId, out var lid) && lid == id),
            "Suit" => snapshot.Traders.Values.SelectMany(static t => t.Suits)
                .Any(s => s.SuiteId == id || (MongoId.TryParse(s.Id, out var sid) && sid == id)),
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
        foreach (var tpl in snapshot.Items.Values)
        {
            if (tpl.ProtoId == id || ElementContainsPrototypeId(tpl.Props, id))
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
            var summaryParts = new List<string>();
            if (itemMod.SpineChanges.Count > 0)
            {
                summaryParts.Add(string.Join(", ", itemMod.SpineChanges.Select(static s => s.Field)));
            }

            if (itemMod.PropsChanges.Count > 0)
            {
                summaryParts.Add($"{itemMod.PropsChanges.Count.ToString(CultureInfo.InvariantCulture)} _props change(s)");
            }

            AddReason(itemMod.Id, $"items: {string.Join("; ", summaryParts)}");
        }

        // 2. Economy
        foreach (var catMod in state.Economy.ModifiedCategories)
        {
            AddReason(catMod.Id, "economy: handbook category parent changed");
        }

        foreach (var hbAdd in state.Economy.AddedHandbookItems)
        {
            AddReason(hbAdd.Id, "economy: handbook item added");
        }

        foreach (var hbRem in state.Economy.RemovedHandbookItems)
        {
            AddReason(hbRem.Id, "economy: handbook item removed");
        }

        foreach (var hbMod in state.Economy.ModifiedHandbookItems)
        {
            AddReason(hbMod.Id, "economy: handbook item modified");
        }

        foreach (var fleaAdd in state.Economy.AddedFleaPrices)
        {
            AddReason(fleaAdd.Id, "economy: flea price added");
        }

        foreach (var fleaRem in state.Economy.RemovedFleaPrices)
        {
            AddReason(fleaRem.Id, "economy: flea price removed");
        }

        foreach (var fleaMod in state.Economy.ModifiedFleaPrices)
        {
            AddReason(fleaMod.Id, "economy: flea price modified");
        }

        // 3. Quests
        foreach (var qMod in state.Quests.Modified)
        {
            var parts = new List<string>();
            if (qMod.ScalarChanges.Count > 0)
            {
                parts.Add(string.Join(", ", qMod.ScalarChanges.Select(static s => s.Field)));
            }

            if (qMod.AvailableForStart.HasChanges)
            {
                parts.Add("AvailableForStart");
            }

            if (qMod.AvailableForFinish.HasChanges)
            {
                parts.Add("AvailableForFinish");
            }

            if (qMod.FailConditions.HasChanges)
            {
                parts.Add("FailConditions");
            }

            if (qMod.AutoStart.HasChanges)
            {
                parts.Add("AutoStart");
            }

            if (qMod.StartedRewards.HasChanges || qMod.SuccessRewards.HasChanges || qMod.FailRewards.HasChanges)
            {
                parts.Add("Rewards");
            }

            AddReason(qMod.Id, $"quests: {string.Join(", ", parts)} modified");
        }

        // 4. Traders
        foreach (var tMod in state.Traders.Modified)
        {
            AddReason(tMod.Id, "traders: trader definition/assortment modified");

            if (tMod.Offers is { } offers)
            {
                foreach (var a in offers.Added)
                {
                    AddReason(a.Offer.RootTpl, $"traders ({tMod.DisplayName}): offer added/increased");
                }

                foreach (var r in offers.Removed)
                {
                    AddReason(r.Offer.RootTpl, $"traders ({tMod.DisplayName}): offer removed/decreased");
                }

                foreach (var m in offers.Modified)
                {
                    AddReason(m.RootTpl, $"traders ({tMod.DisplayName}): offer modified");
                }
            }

            if (tMod.Suits is { } suits)
            {
                foreach (var s in suits.Added)
                {
                    AddReason(s.Suit.SuiteId, $"traders ({tMod.DisplayName}): suit added");
                }

                foreach (var s in suits.Removed)
                {
                    AddReason(s.Suit.SuiteId, $"traders ({tMod.DisplayName}): suit removed");
                }

                foreach (var s in suits.Modified)
                {
                    AddReason(s.SuiteId, $"traders ({tMod.DisplayName}): suit modified");
                }
            }
        }

        // 5. Locations (attributing container-level changes to container IDs and loot/access/extract item changes to item IDs!)
        foreach (var addedMap in state.Locations.AddedMaps)
        {
            if (state.After.Locations.TryGetValue(addedMap.MapKey, out var addedLoc))
            {
                AttributeFullMapAccessAndExtractItems(addedLoc, addedMap.DisplayName, "added with new map", AddReason);
            }
        }

        foreach (var removedMap in state.Locations.RemovedMaps)
        {
            if (state.Before.Locations.TryGetValue(removedMap.MapKey, out var removedLoc))
            {
                AttributeFullMapAccessAndExtractItems(removedLoc, removedMap.DisplayName, "removed with map", AddReason);
            }
        }

        foreach (var locMod in state.Locations.ModifiedMaps)
        {
            if (state.After.Locations.TryGetValue(locMod.MapKey, out var afterLoc)
                && MongoId.TryParse(afterLoc.Base.BaseId, out var mapBaseId))
            {
                AddReason(mapBaseId, $"locations ({locMod.DisplayName}): map data modified");
            }

            if (locMod.Base is { } bDiff)
            {
                foreach (var k in bDiff.AccessKeys.Added.Concat(bDiff.AccessKeys.Removed))
                {
                    AddReason(k, $"locations ({locMod.DisplayName}): AccessKeys changed");
                }

                foreach (var k in bDiff.AccessKeysPvE.Added.Concat(bDiff.AccessKeysPvE.Removed))
                {
                    AddReason(k, $"locations ({locMod.DisplayName}): AccessKeysPvE changed");
                }

                foreach (var modeDiff in bDiff.AccessRequirements)
                {
                    foreach (var a in modeDiff.Added)
                    {
                        AddReason(a.ItemId, $"locations ({locMod.DisplayName}): AccessRequirements ({modeDiff.Mode}) added");
                    }

                    foreach (var r in modeDiff.Removed)
                    {
                        AddReason(r.ItemId, $"locations ({locMod.DisplayName}): AccessRequirements ({modeDiff.Mode}) removed");
                    }

                    foreach (var m in modeDiff.Modified)
                    {
                        AddReason(m.ItemId, $"locations ({locMod.DisplayName}): AccessRequirements ({modeDiff.Mode}) modified");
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
                    AddReason(c.ContainerId, $"locations ({locMod.DisplayName}): static container added");
                }

                foreach (var c in scDiff.RemovedContainers)
                {
                    AddReason(c.ContainerId, $"locations ({locMod.DisplayName}): static container removed");
                }

                foreach (var c in scDiff.ModifiedContainers)
                {
                    AddReason(c.ContainerId, $"locations ({locMod.DisplayName}): static container count/probability modified");
                }

                foreach (var f in scDiff.ForcedDeltas)
                {
                    AddReason(f.Forced.ItemTpl, $"locations ({locMod.DisplayName}): staticForced changed");
                    if (f.Forced.ContainerTpl is { } ct)
                    {
                        AddReason(ct, $"locations ({locMod.DisplayName}): staticForced container entry changed");
                    }
                }

                foreach (var w in scDiff.WeaponDeltas)
                {
                    AddReason(w.Weapon.RootTpl, $"locations ({locMod.DisplayName}): staticWeapons changed");
                }
            }

            if (locMod.StaticLoot is { } slDiff)
            {
                foreach (var c in slDiff.AddedContainers)
                {
                    AddReason(c.ContainerId, $"locations ({locMod.DisplayName}): staticLoot pool added");
                    foreach (var i in c.Items)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): added in new container pool");
                    }
                }

                foreach (var c in slDiff.RemovedContainers)
                {
                    AddReason(c.ContainerId, $"locations ({locMod.DisplayName}): staticLoot pool removed");
                    foreach (var i in c.Items)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): removed with container pool");
                    }
                }

                foreach (var c in slDiff.ModifiedContainers)
                {
                    if (c.DistributionChanged)
                    {
                        AddReason(c.ContainerId, $"locations ({locMod.DisplayName}): staticLoot itemcountDistribution modified");
                    }

                    foreach (var i in c.AddedItems)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): added to {c.ContainerDisplayName} staticLoot");
                    }

                    foreach (var i in c.RemovedItems)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): removed from {c.ContainerDisplayName} staticLoot");
                    }

                    foreach (var i in c.ModifiedItems)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): modified in {c.ContainerDisplayName} staticLoot");
                    }
                }
            }

            if (locMod.StaticAmmo is { } saDiff)
            {
                foreach (var cal in saDiff.AddedCalibers)
                {
                    foreach (var i in cal.Items)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): added to staticAmmo ({cal.Caliber})");
                    }
                }

                foreach (var cal in saDiff.RemovedCalibers)
                {
                    foreach (var i in cal.Items)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): removed from staticAmmo ({cal.Caliber})");
                    }
                }

                foreach (var cal in saDiff.ModifiedCalibers)
                {
                    foreach (var i in cal.AddedItems.Select(static x => x.ItemId)
                        .Concat(cal.RemovedItems.Select(static x => x.ItemId))
                        .Concat(cal.ModifiedItems.Select(static x => x.ItemId)))
                    {
                        AddReason(i, $"locations ({locMod.DisplayName}): staticAmmo ({cal.Caliber}) modified");
                    }
                }
            }

            if (locMod.LooseLoot is { } llDiff)
            {
                foreach (var sp in llDiff.AddedSpawnpoints.Select(static x => x.ItemId)
                    .Concat(llDiff.RemovedSpawnpoints.Select(static x => x.ItemId))
                    .Concat(llDiff.ModifiedSpawnpoints.Select(static x => x.ItemId)))
                {
                    AddReason(sp, $"locations ({locMod.DisplayName}): looseLoot spawnpoints modified");
                }

                foreach (var spf in llDiff.AddedForced.Select(static x => x.ItemId)
                    .Concat(llDiff.RemovedForced.Select(static x => x.ItemId))
                    .Concat(llDiff.ModifiedForced.Select(static x => x.ItemId)))
                {
                    AddReason(spf, $"locations ({locMod.DisplayName}): looseLoot forced spawnpoints modified");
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
                    AddReason(id, $"configs ({cfgFile.FileName}): {ch.Path}");
                }
            }
        }

        // 7. Hideout
        foreach (var areaMod in state.Hideout.ModifiedAreas)
        {
            AddReason(areaMod.Id, $"hideout: area '{areaMod.DisplayName}' modified");
        }

        foreach (var recAdd in state.Hideout.AddedRecipes)
        {
            AddReason(recAdd.EndProduct, $"hideout ({recAdd.AreaDisplayName}): craft recipe added");
        }

        foreach (var recRem in state.Hideout.RemovedRecipes)
        {
            AddReason(recRem.EndProduct, $"hideout ({recRem.AreaDisplayName}): craft recipe removed");
        }

        foreach (var recMod in state.Hideout.ModifiedRecipes)
        {
            AddReason(recMod.Id, $"hideout ({recMod.AreaDisplayName}): recipe modified");
            AddReason(recMod.EndProduct, $"hideout ({recMod.AreaDisplayName}): craft recipe modified");
            if (state.Before.Hideout.Recipes.TryGetValue(recMod.Id, out var bRec) && bRec.EndProduct != recMod.EndProduct)
            {
                AddReason(bRec.EndProduct, $"hideout ({recMod.AreaDisplayName}): craft recipe output changed");
            }
        }

        foreach (var scavMod in state.Hideout.ModifiedScavRecipes)
        {
            AddReason(scavMod.Id, "hideout: scav case recipe modified");
        }

        foreach (var custAdd in state.Hideout.AddedCustomisations)
        {
            if (custAdd.ItemId is { } iid)
            {
                AddReason(iid, $"hideout: customisation '{custAdd.SystemName}' added");
            }
        }

        foreach (var custRem in state.Hideout.RemovedCustomisations)
        {
            if (custRem.ItemId is { } iid)
            {
                AddReason(iid, $"hideout: customisation '{custRem.SystemName}' removed");
            }
        }

        foreach (var custMod in state.Hideout.ModifiedCustomisations)
        {
            AddReason(custMod.Id, $"hideout: customisation '{custMod.SystemName}' modified");
            if (state.After.Hideout.CustomisationGlobals.TryGetValue(custMod.Id, out var aCust) && aCust.ItemId is { } aItemId)
            {
                AddReason(aItemId, $"hideout: customisation '{custMod.SystemName}' modified");
            }

            if (state.Before.Hideout.CustomisationGlobals.TryGetValue(custMod.Id, out var bCust) && bCust.ItemId is { } bItemId)
            {
                AddReason(bItemId, $"hideout: customisation '{custMod.SystemName}' modified");
            }
        }

        // 8. Globals
        foreach (var ch in state.Globals.ConfigChanges)
        {
            foreach (var id in ExtractMongoIdsFromJsonChange(ch))
            {
                AddReason(id, $"globals (config): {ch.Path}");
            }
        }

        foreach (var mAdd in state.Globals.AddedMastering)
        {
            foreach (var tpl in mAdd.Templates)
            {
                AddReason(tpl, $"globals (Mastering): added to '{mAdd.Name}'");
            }
        }

        foreach (var mRem in state.Globals.RemovedMastering)
        {
            foreach (var tpl in mRem.Templates)
            {
                AddReason(tpl, $"globals (Mastering): removed with '{mRem.Name}'");
            }
        }

        foreach (var mMod in state.Globals.ModifiedMastering)
        {
            foreach (var tpl in mMod.Templates.Added)
            {
                AddReason(tpl, $"globals (Mastering): added to '{mMod.Name}'");
            }

            foreach (var tpl in mMod.Templates.Removed)
            {
                AddReason(tpl, $"globals (Mastering): removed from '{mMod.Name}'");
            }

            if (mMod.ScalarChanges.Count > 0
                && state.After.Globals.Mastering.TryGetValue(mMod.Name, out var afterMastering))
            {
                foreach (var tpl in afterMastering.Templates)
                {
                    AddReason(tpl, $"globals (Mastering): '{mMod.Name}' thresholds modified");
                }
            }
        }

        foreach (var pAdd in state.Globals.AddedItemPresets)
        {
            if (pAdd.RootTpl is { } rt)
            {
                AddReason(rt, $"globals (ItemPresets): preset '{pAdd.DisplayName}' added");
            }
        }

        foreach (var pRem in state.Globals.RemovedItemPresets)
        {
            if (pRem.RootTpl is { } rt)
            {
                AddReason(rt, $"globals (ItemPresets): preset '{pRem.DisplayName}' removed");
            }
        }

        foreach (var pMod in state.Globals.ModifiedItemPresets)
        {
            AddReason(pMod.Id, $"globals (ItemPresets): preset '{pMod.DisplayName}' modified");
            if (pMod.RootTpl is { } rt)
            {
                AddReason(rt, $"globals (ItemPresets): preset '{pMod.DisplayName}' modified");
            }
        }

        // 9. Bots
        foreach (var ch in state.Bots.CoreChanges)
        {
            foreach (var id in ExtractMongoIdsFromJsonChange(ch))
            {
                AddReason(id, $"bots (core.json): {ch.Path}");
            }
        }

        foreach (var botMod in state.Bots.ModifiedTypes)
        {
            foreach (var pc in botMod.PoolChanges)
            {
                AddReason(pc.ItemId, $"bots ({botMod.BotType}): {pc.PoolKind} ({pc.GroupKey}) pool changed");
            }

            foreach (var mc in botMod.ModChanges)
            {
                AddReason(mc.ParentItemId, $"bots ({botMod.BotType}): mods ({mc.SlotName}) changed");
                foreach (var mid in mc.ModItems.Added.Concat(mc.ModItems.Removed))
                {
                    AddReason(mid, $"bots ({botMod.BotType}): mod pool ({mc.SlotName}) changed");
                }
            }
        }

        return map;
    }

    private static void AttributeFullMapAccessAndExtractItems(
        LocationData loc,
        string mapDisplayName,
        string actionSuffix,
        Action<MongoId, string> addReason)
    {
        foreach (var (mode, items) in loc.Base.AccessRequirements)
        {
            foreach (var (itemId, cnt) in items)
            {
                if (cnt > 0)
                {
                    addReason(itemId, $"locations ({mapDisplayName}): AccessRequirements ({mode}) {actionSuffix}");
                }
            }
        }

        foreach (var exit in loc.Extracts.Exits)
        {
            if (exit.RequiredItemId is { } id)
            {
                addReason(id, $"locations ({mapDisplayName}): exits ({exit.Name}) {actionSuffix}");
            }
        }

        foreach (var secret in loc.Extracts.SecretExits)
        {
            if (secret.ItemId is { } id)
            {
                addReason(id, $"locations ({mapDisplayName}): secretExits ({secret.Name}) {actionSuffix}");
            }
        }

        foreach (var allExt in loc.Extracts.AllExtracts)
        {
            if (allExt.RequiredItemId is { } id)
            {
                addReason(id, $"locations ({mapDisplayName}): allExtracts ({allExt.Name}) {actionSuffix}");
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
                addReason(id, $"locations ({mapDisplayName}): {sectionLabel} ({a.Exit.Name}) added");
            }
        }

        foreach (var r in diff.Removed)
        {
            if (r.Exit.RequiredItemId is { } id)
            {
                addReason(id, $"locations ({mapDisplayName}): {sectionLabel} ({r.Exit.Name}) removed");
            }
        }

        foreach (var m in diff.Modified)
        {
            var bId = m.Before.RequiredItemId;
            var aId = m.After.RequiredItemId;
            if (bId is { } sameId && aId == sameId)
            {
                addReason(sameId, $"locations ({mapDisplayName}): {sectionLabel} ({m.After.Name}) modified");
            }
            else
            {
                if (bId is { } removedReqId)
                {
                    addReason(removedReqId, $"locations ({mapDisplayName}): {sectionLabel} ({m.Before.Name}) item requirement removed");
                }

                if (aId is { } addedReqId)
                {
                    addReason(addedReqId, $"locations ({mapDisplayName}): {sectionLabel} ({m.After.Name}) item requirement added");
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
                addReason(id, $"locations ({mapDisplayName}): secretExits ({a.Exit.Name}) added");
            }
        }

        foreach (var r in diff.Removed)
        {
            if (r.Exit.ItemId is { } id)
            {
                addReason(id, $"locations ({mapDisplayName}): secretExits ({r.Exit.Name}) removed");
            }
        }

        foreach (var m in diff.Modified)
        {
            var bId = m.Before.ItemId;
            var aId = m.After.ItemId;
            if (bId is { } sameId && aId == sameId)
            {
                addReason(sameId, $"locations ({mapDisplayName}): secretExits ({m.After.Name}) modified");
            }
            else
            {
                if (bId is { } removedItemId)
                {
                    addReason(removedItemId, $"locations ({mapDisplayName}): secretExits ({m.Before.Name}) item removed");
                }

                if (aId is { } addedItemId)
                {
                    addReason(addedItemId, $"locations ({mapDisplayName}): secretExits ({m.After.Name}) item added");
                }
            }
        }
    }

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

    private static SourceProvenance[] NormalizeProvenance(List<SourceProvenance> raw) =>
        raw.Distinct()
            .OrderBy(static p => p.Source, StringComparer.Ordinal)
            .ThenBy(static p => p.Line ?? int.MaxValue)
            .ToArray();
}
