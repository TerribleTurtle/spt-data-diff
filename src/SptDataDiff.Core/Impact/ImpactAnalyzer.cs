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
                alerts);

            EvaluateWatchedConfigs(
                unslicedState,
                profile,
                watchProv,
                alerts);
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
                if (current.ValueKind != JsonValueKind.Array
                    || !int.TryParse(indexSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var arrIndex)
                    || arrIndex < 0
                    || arrIndex >= current.GetArrayLength())
                {
                    return false;
                }

                current = current[arrIndex];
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
