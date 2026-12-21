using System.Globalization;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Impact;

public static partial class ImpactAnalyzer
{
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
}
