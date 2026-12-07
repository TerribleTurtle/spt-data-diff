using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Resolution;

namespace SptDataDiff.Core.Impact;

public sealed record SymbolicResolutionResult(
    IReadOnlyDictionary<MongoId, IReadOnlyList<SourceProvenance>> ResolvedEntityProvenance,
    IReadOnlyDictionary<string, IReadOnlyList<SourceProvenance>> AutoEvaluatedConfigs,
    string? ResolvedSymbolicSummary,
    string? UnresolvedSymbolicHint);

public static class SymbolicSnapshotResolver
{
    private static readonly string[] CanonicalSymbolicFamilyOrder =
    [
        "ItemTpl",
        "BaseClasses",
        "Traders",
        "QuestTpl",
        "HideoutAreas",
        "ConfigTypes",
        "SptConfig",
    ];

    private static readonly FrozenDictionary<string, string> CSharpConfigTypeToFileName =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AirdropConfig"] = "airdrop.json",
            ["BackupConfig"] = "backup.json",
            ["BotConfig"] = "bot.json",
            ["BtrDeliveryConfig"] = "btrdelivery.json",
            ["CoreConfig"] = "core.json",
            ["GiftsConfig"] = "gifts.json",
            ["HealthConfig"] = "health.json",
            ["HideoutConfig"] = "hideout.json",
            ["HttpConfig"] = "http.json",
            ["InRaidConfig"] = "inraid.json",
            ["InsuranceConfig"] = "insurance.json",
            ["InventoryConfig"] = "inventory.json",
            ["ItemConfig"] = "item.json",
            ["LocaleConfig"] = "locale.json",
            ["LocationConfig"] = "location.json",
            ["LootConfig"] = "loot.json",
            ["LostOnDeathConfig"] = "lostondeath.json",
            ["MatchConfig"] = "match.json",
            ["PlayerScavConfig"] = "playerscav.json",
            ["PmcChatResponseConfig"] = "pmcchatresponse.json",
            ["PmcConfig"] = "pmc.json",
            ["QuestConfig"] = "quest.json",
            ["RagfairConfig"] = "ragfair.json",
            ["RepairConfig"] = "repair.json",
            ["ScavCaseConfig"] = "scavcase.json",
            ["SeasonalEventConfig"] = "seasonalevents.json",
            ["TraderConfig"] = "trader.json",
            ["WeatherConfig"] = "weather.json",
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, int> HideoutAreaTypeByNormalizedName =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["NOTSET"] = -1,
            ["VENTS"] = 0,
            ["SECURITY"] = 1,
            ["LAVATORY"] = 2,
            ["WATERCLOSET"] = 2,
            ["STASH"] = 3,
            ["GENERATOR"] = 4,
            ["HEATING"] = 5,
            ["WATERCOLLECTOR"] = 6,
            ["MEDSTATION"] = 7,
            ["NUTRITIONUNIT"] = 8,
            ["KITCHEN"] = 8,
            ["RESTSPACE"] = 9,
            ["WORKBENCH"] = 10,
            ["INTELCENTER"] = 11,
            ["INTELLIGENCECENTER"] = 11,
            ["SHOOTINGRANGE"] = 12,
            ["LIBRARY"] = 13,
            ["SCAVCASE"] = 14,
            ["ILLUMINATION"] = 15,
            ["PLACEOFFAME"] = 16,
            ["HALLOFFAME"] = 16,
            ["AIRFILTERING"] = 17,
            ["AIRFILTERINGUNIT"] = 17,
            ["SOLARPOWER"] = 18,
            ["BOOZEGENERATOR"] = 19,
            ["BITCOINFARM"] = 20,
            ["CHRISTMASTREE"] = 21,
            ["CHRISTMASILLUMINATION"] = 21,
            ["EMERGENCYWALL"] = 22,
            ["DEFECTIVEWALL"] = 22,
            ["GYM"] = 23,
            ["WEAPONSTAND"] = 24,
            ["WEAPONRACK"] = 24,
            ["WEAPONSTANDSECONDARY"] = 25,
            ["EQUIPMENTPRESETSSTAND"] = 26,
            ["GEARRACK"] = 26,
            ["CIRCLEOFCULTISTS"] = 27,
            ["CULTISTCIRCLE"] = 27,
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> BaseClassNodeNameAliases =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // 7 SDK enum-to-Node._name semantic aliases
            ["UBGL"] = "Launcher",
            ["COMPOUND"] = "CompoundItem",
            ["RAIL_COVER"] = "RailCovers",
            ["THROW_WEAPON"] = "ThrowWeap",
            ["LIGHT_LASER_DESIGNATOR"] = "LightLaser",
            ["CHARGING_HANDLE"] = "Charge",
            ["COMB_MUZZLE_DEVICE"] = "MuzzleCombo",
            // 5 single-token / compound-word canonical Node._name casing aliases
            ["ARMBAND"] = "ArmBand",
            ["FACECOVER"] = "FaceCover",
            ["GAS_BLOCK"] = "Gasblock",
            ["MEDKIT"] = "MedKit",
            ["NIGHTVISION"] = "NightVision",
        }.ToFrozenDictionary(StringComparer.Ordinal);

    public static string MapConfigTypeFileName(string member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return member switch
        {
            "BTR" => "btrdelivery.json",
            "SEASONAL_EVENT" => "seasonalevents.json",
            _ => string.Concat(member.Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant(), ".json"),
        };
    }

    public static bool TryMapCSharpConfigTypeFileName(string typeName, out string configFileName)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        if (CSharpConfigTypeToFileName.TryGetValue(typeName, out var mapped))
        {
            configFileName = mapped;
            return true;
        }

        configFileName = string.Empty;
        return false;
    }

    public static bool TryMapHideoutAreaType(string member, out int areaType)
    {
        ArgumentNullException.ThrowIfNull(member);
        var normalized = NormalizeLookupKey(member);
        if (normalized.Length > 0 && HideoutAreaTypeByNormalizedName.TryGetValue(normalized, out areaType))
        {
            return true;
        }

        areaType = 0;
        return false;
    }

    public static bool TryMapBaseClassNodeName(string member, out string nodeName)
    {
        ArgumentNullException.ThrowIfNull(member);
        var trimmed = member.Trim();
        if (trimmed.Length == 0 || string.Equals(trimmed, "ITEM", StringComparison.OrdinalIgnoreCase))
        {
            nodeName = string.Empty;
            return false;
        }

        if (BaseClassNodeNameAliases.TryGetValue(trimmed, out var aliased))
        {
            nodeName = aliased;
            return true;
        }

        var sb = new StringBuilder(trimmed.Length);
        var startNewWord = true;
        foreach (var ch in trimmed)
        {
            if (ch == '_')
            {
                startNewWord = true;
                continue;
            }

            if (startNewWord)
            {
                sb.Append(char.ToUpperInvariant(ch));
                startNewWord = false;
            }
            else
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        if (sb.Length == 0)
        {
            nodeName = string.Empty;
            return false;
        }

        nodeName = sb.ToString();
        return true;
    }

    public static SymbolicResolutionResult Resolve(
        ModScanResult scanResult,
        SptSnapshot before,
        SptSnapshot after,
        WatchProfile? profile,
        IReadOnlySet<MongoId>? ignoredIds = null,
        TemplateHierarchy? combinedHierarchy = null)
    {
        ArgumentNullException.ThrowIfNull(scanResult);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        if (scanResult.SymbolicReferences.Count == 0 && scanResult.SymbolicEnumCounts.Count == 0)
        {
            return new SymbolicResolutionResult(
                FrozenDictionary<MongoId, IReadOnlyList<SourceProvenance>>.Empty,
                FrozenDictionary<string, IReadOnlyList<SourceProvenance>>.Empty,
                ResolvedSymbolicSummary: null,
                UnresolvedSymbolicHint: null);
        }

        var ignored = ignoredIds ?? FrozenSet<MongoId>.Empty;
        var (localeTraders, baseTraders) = BuildTraderLookup(before, after);
        var areaIdsByType = BuildHideoutAreaLookup(before, after);
        var profileWatchedConfigs = BuildProfileWatchedConfigFiles(profile);
        var (profileWatchedParents, profileWatchedParentRoots) = BuildProfileWatchedParents(profile, combinedHierarchy);

        var entityProv = new SortedDictionary<MongoId, HashSet<(string Source, int? Line)>>();
        var autoCfgProv = new SortedDictionary<string, HashSet<(string Source, int? Line)>>(StringComparer.Ordinal);

        var resolvedCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var resolvedConfigFiles = new SortedSet<string>(StringComparer.Ordinal);
        var unresolvedCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var unresolvedConfigFiles = new SortedSet<string>(StringComparer.Ordinal);
        var unresolvedParentNames = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var hit in scanResult.SymbolicReferences)
        {
            switch (hit.Family)
            {
                case "Traders":
                {
                    var matchedTraderIds = ResolveTraderIds(hit.Member, localeTraders, baseTraders);
                    if (matchedTraderIds is null || matchedTraderIds.Count == 0)
                    {
                        IncrementCount(unresolvedCounts, hit.Family);
                        break;
                    }

                    var anyNonIgnored = false;
                    foreach (var traderId in matchedTraderIds)
                    {
                        AddProvenance(entityProv, traderId, hit.Provenance);
                        if (!ignored.Contains(traderId))
                        {
                            anyNonIgnored = true;
                        }
                    }

                    if (anyNonIgnored)
                    {
                        IncrementCount(resolvedCounts, hit.Family);
                    }

                    break;
                }

                case "HideoutAreas":
                {
                    if (!TryMapHideoutAreaType(hit.Member, out var areaType))
                    {
                        IncrementCount(unresolvedCounts, hit.Family);
                        break;
                    }

                    // Sentinel (NOTSET = -1) and inactive areas absent from both snapshots (e.g. CHRISTMAS_TREE = 21)
                    // are intentionally skipped without emitting BrokenId or unresolved hints.
                    if (areaType < 0 || !areaIdsByType.TryGetValue(areaType, out var areaIds) || areaIds.Count == 0)
                    {
                        break;
                    }

                    var anyNonIgnored = false;
                    foreach (var areaId in areaIds)
                    {
                        AddProvenance(entityProv, areaId, hit.Provenance);
                        if (!ignored.Contains(areaId))
                        {
                            anyNonIgnored = true;
                        }
                    }

                    if (anyNonIgnored)
                    {
                        IncrementCount(resolvedCounts, hit.Family);
                    }

                    break;
                }

                case "ConfigTypes":
                case "SptConfig":
                {
                    var cfgFile = string.Equals(hit.Family, "ConfigTypes", StringComparison.Ordinal)
                        ? MapConfigTypeFileName(hit.Member)
                        : CSharpConfigTypeToFileName.TryGetValue(hit.Member, out var csCfg)
                            ? csCfg
                            : string.Empty;

                    if (cfgFile.Length == 0)
                    {
                        break;
                    }

                    if (profile is null)
                    {
                        if (ContainsConfigFile(before.Configs, cfgFile) || ContainsConfigFile(after.Configs, cfgFile))
                        {
                            AddStringProvenance(autoCfgProv, cfgFile, hit.Provenance);
                            IncrementCount(resolvedCounts, hit.Family);
                            resolvedConfigFiles.Add(cfgFile);
                        }
                        else
                        {
                            IncrementCount(unresolvedCounts, hit.Family);
                            unresolvedConfigFiles.Add(cfgFile);
                        }
                    }
                    else if (!profileWatchedConfigs.Contains(cfgFile))
                    {
                        IncrementCount(unresolvedCounts, hit.Family);
                        unresolvedConfigFiles.Add(cfgFile);
                    }

                    break;
                }

                case "BaseClasses":
                {
                    if (TryMapBaseClassNodeName(hit.Member, out var nodeName))
                    {
                        var isCovered = profileWatchedParents.Contains(nodeName)
                            || (combinedHierarchy is not null
                                && profileWatchedParentRoots.Count > 0
                                && combinedHierarchy.ResolveMatchingRoots(nodeName).Overlaps(profileWatchedParentRoots));
                        if (!isCovered)
                        {
                            IncrementCount(unresolvedCounts, hit.Family);
                            unresolvedParentNames.Add(nodeName);
                        }
                    }
                    else
                    {
                        IncrementCount(unresolvedCounts, hit.Family);
                    }

                    break;
                }

                default:
                    IncrementCount(unresolvedCounts, hit.Family);
                    break;
            }
        }

        // Fallback when a caller constructed a synthetic ModScanResult with SymbolicEnumCounts only (no SymbolicReferences)
        if (scanResult.SymbolicReferences.Count == 0 && scanResult.SymbolicEnumCounts.Count > 0)
        {
            foreach (var (family, count) in scanResult.SymbolicEnumCounts)
            {
                if (count > 0)
                {
                    unresolvedCounts[family] = count;
                }
            }

            foreach (var cfg in scanResult.SymbolicConfigFiles)
            {
                unresolvedConfigFiles.Add(cfg);
            }
        }

        var frozenEntityProv = new SortedDictionary<MongoId, IReadOnlyList<SourceProvenance>>();
        foreach (var (id, provSet) in entityProv)
        {
            frozenEntityProv[id] = FreezeProvenanceSet(provSet);
        }

        var frozenAutoCfgProv = new SortedDictionary<string, IReadOnlyList<SourceProvenance>>(StringComparer.Ordinal);
        foreach (var (cfg, provSet) in autoCfgProv)
        {
            frozenAutoCfgProv[cfg] = FreezeProvenanceSet(provSet);
        }

        return new SymbolicResolutionResult(
            ResolvedEntityProvenance: frozenEntityProv,
            AutoEvaluatedConfigs: frozenAutoCfgProv,
            ResolvedSymbolicSummary: FormatResolvedSummary(resolvedCounts, resolvedConfigFiles),
            UnresolvedSymbolicHint: FormatUnresolvedHint(resolvedCounts, unresolvedCounts, unresolvedConfigFiles, unresolvedParentNames));
    }

    private static (Dictionary<string, SortedSet<MongoId>> ByLocale, Dictionary<string, SortedSet<MongoId>> ByBaseNickname) BuildTraderLookup(
        SptSnapshot before,
        SptSnapshot after)
    {
        var byLocale = new Dictionary<string, SortedSet<MongoId>>(StringComparer.Ordinal);
        var byBase = new Dictionary<string, SortedSet<MongoId>>(StringComparer.Ordinal);
        IndexSnapshotTraders(before, byLocale, byBase);
        IndexSnapshotTraders(after, byLocale, byBase);
        return (byLocale, byBase);
    }

    private static void IndexSnapshotTraders(
        SptSnapshot snapshot,
        Dictionary<string, SortedSet<MongoId>> byLocale,
        Dictionary<string, SortedSet<MongoId>> byBase)
    {
        foreach (var (traderId, trader) in snapshot.Traders)
        {
            if (snapshot.Locales.TryGetValue($"{traderId.Value} Nickname", out var localeNick)
                && !string.IsNullOrWhiteSpace(localeNick))
            {
                var normLocale = NormalizeLookupKey(localeNick);
                if (normLocale.Length > 0)
                {
                    AddIdBucket(byLocale, normLocale, traderId);
                }
            }

            if (!string.IsNullOrWhiteSpace(trader.Base.Nickname))
            {
                var normBase = NormalizeLookupKey(trader.Base.Nickname);
                if (normBase.Length > 0)
                {
                    AddIdBucket(byBase, normBase, traderId);
                }
            }
        }
    }

    private static SortedSet<MongoId>? ResolveTraderIds(
        string member,
        Dictionary<string, SortedSet<MongoId>> byLocale,
        Dictionary<string, SortedSet<MongoId>> byBase)
    {
        ReadOnlySpan<string> candidates = member switch
        {
            "LIGHTHOUSEKEEPER" => ["LIGHTKEEPER", "LIGHTHOUSEKEEPER", "CARETAKER"],
            "BTR" => ["BTRDRIVER", "BTR", "TRADERBTR"],
            _ => [NormalizeLookupKey(member)],
        };

        foreach (var key in candidates)
        {
            if (key.Length > 0 && byLocale.TryGetValue(key, out var localeMatches) && localeMatches.Count > 0)
            {
                return localeMatches;
            }
        }

        foreach (var key in candidates)
        {
            if (key.Length > 0 && byBase.TryGetValue(key, out var baseMatches) && baseMatches.Count > 0)
            {
                return baseMatches;
            }
        }

        return null;
    }

    private static Dictionary<int, SortedSet<MongoId>> BuildHideoutAreaLookup(SptSnapshot before, SptSnapshot after)
    {
        var byType = new Dictionary<int, SortedSet<MongoId>>();
        IndexSnapshotAreas(before, byType);
        IndexSnapshotAreas(after, byType);
        return byType;
    }

    private static void IndexSnapshotAreas(SptSnapshot snapshot, Dictionary<int, SortedSet<MongoId>> byType)
    {
        foreach (var (areaId, area) in snapshot.Hideout.Areas)
        {
            if (!byType.TryGetValue(area.Type, out var set))
            {
                set = [];
                byType[area.Type] = set;
            }

            set.Add(areaId);
        }
    }

    private static HashSet<string> BuildProfileWatchedConfigFiles(WatchProfile? profile)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (profile is null)
        {
            return set;
        }

        foreach (var rawSelector in profile.WatchedConfigs)
        {
            if (string.IsNullOrWhiteSpace(rawSelector))
            {
                continue;
            }

            var selector = rawSelector.Trim();
            var colonIdx = selector.IndexOf(':', StringComparison.Ordinal);
            var rawFile = (colonIdx >= 0 ? selector[..colonIdx] : selector).Trim();
            var normalized = ImpactAnalyzer.NormalizeWatchedConfigFile(rawFile);
            if (normalized.StartsWith("configs/", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized["configs/".Length..];
            }

            if (normalized.Length == 0 || normalized.Contains('/', StringComparison.Ordinal))
            {
                continue;
            }

            if (!normalized.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                normalized += ".json";
            }

            set.Add(normalized);
        }

        return set;
    }

    private static (HashSet<string> Names, HashSet<MongoId> Roots) BuildProfileWatchedParents(
        WatchProfile? profile,
        TemplateHierarchy? combinedHierarchy)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new HashSet<MongoId>();
        if (profile is null)
        {
            return (set, roots);
        }

        foreach (var rawParent in profile.WatchedParents)
        {
            if (!string.IsNullOrWhiteSpace(rawParent))
            {
                var trimmed = rawParent.Trim();
                set.Add(trimmed);
                if (combinedHierarchy is not null)
                {
                    roots.UnionWith(combinedHierarchy.ResolveMatchingRoots(trimmed));
                }
            }
        }

        return (set, roots);
    }

    private static bool ContainsConfigFile(IReadOnlyDictionary<string, JsonElement> configs, string requestedFileName)
    {
        if (configs.ContainsKey(requestedFileName))
        {
            return true;
        }

        foreach (var key in configs.Keys)
        {
            if (string.Equals(key, requestedFileName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? FormatResolvedSummary(
        SortedDictionary<string, int> resolvedCounts,
        SortedSet<string> resolvedConfigFiles)
    {
        var (total, parts) = OrderFamilyCounts(resolvedCounts);
        if (total == 0)
        {
            return null;
        }

        var configSuffix = resolvedConfigFiles.Count > 0
            ? $" [{string.Join(", ", resolvedConfigFiles)}]"
            : string.Empty;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"Resolved {total} symbolic SPT reference(s) against snapshots ({string.Join(", ", parts)}{configSuffix}).");
    }

    private static string? FormatUnresolvedHint(
        SortedDictionary<string, int> resolvedCounts,
        SortedDictionary<string, int> unresolvedCounts,
        SortedSet<string> unresolvedConfigFiles,
        SortedSet<string> unresolvedParentNames)
    {
        var (unresolvedTotal, parts) = OrderFamilyCounts(unresolvedCounts);
        if (unresolvedTotal == 0)
        {
            return null;
        }

        var (resolvedTotal, _) = OrderFamilyCounts(resolvedCounts);

        var configsSegment = unresolvedConfigFiles.Count > 0
            ? $"watchedConfigs ({string.Join(", ", unresolvedConfigFiles)})"
            : "watchedConfigs";
        var parentsSegment = unresolvedParentNames.Count > 0
            ? $"watchedParents ({string.Join(", ", unresolvedParentNames)})"
            : "watchedParents";

        var guidanceClause = unresolvedConfigFiles.Count > 0
            ? $"{configsSegment}, {parentsSegment}, or watchedIds"
            : $"{parentsSegment}, {configsSegment}, or watchedIds";

        if (resolvedTotal > 0)
        {
            var totalDetected = resolvedTotal + unresolvedTotal;
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Detected {totalDetected} symbolic SPT enum reference(s) in source files ({resolvedTotal} auto-resolved; {unresolvedTotal} unresolved: {string.Join(", ", parts)}). Add {guidanceClause} in mod.watch.jsonc to track unresolved targets.");
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"Detected {unresolvedTotal} symbolic SPT enum reference(s) ({string.Join(", ", parts)}) in source files. Symbolic enums are not resolved to 24-hex MongoIds; add {guidanceClause} in mod.watch.jsonc to track those targets.");
    }

    private static (int Total, List<string> Parts) OrderFamilyCounts(SortedDictionary<string, int> counts)
    {
        var total = 0;
        var parts = new List<string>(counts.Count);
        foreach (var family in CanonicalSymbolicFamilyOrder)
        {
            if (counts.TryGetValue(family, out var count) && count > 0)
            {
                total += count;
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{family}: {count}"));
            }
        }

        foreach (var (family, count) in counts)
        {
            if (count > 0 && Array.IndexOf(CanonicalSymbolicFamilyOrder, family) < 0)
            {
                total += count;
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{family}: {count}"));
            }
        }

        return (total, parts);
    }

    private static void IncrementCount(SortedDictionary<string, int> counts, string key) =>
        counts[key] = counts.TryGetValue(key, out var existing) ? existing + 1 : 1;

    private static void AddIdBucket(Dictionary<string, SortedSet<MongoId>> index, string key, MongoId id)
    {
        if (!index.TryGetValue(key, out var set))
        {
            set = [];
            index[key] = set;
        }

        set.Add(id);
    }

    private static void AddProvenance(
        SortedDictionary<MongoId, HashSet<(string Source, int? Line)>> buckets,
        MongoId id,
        SourceProvenance prov)
    {
        if (!buckets.TryGetValue(id, out var set))
        {
            set = [];
            buckets[id] = set;
        }

        set.Add((prov.Source, prov.Line));
    }

    private static void AddStringProvenance(
        SortedDictionary<string, HashSet<(string Source, int? Line)>> buckets,
        string key,
        SourceProvenance prov)
    {
        if (!buckets.TryGetValue(key, out var set))
        {
            set = [];
            buckets[key] = set;
        }

        set.Add((prov.Source, prov.Line));
    }

    private static SourceProvenance[] FreezeProvenanceSet(HashSet<(string Source, int? Line)> set) =>
        set.OrderBy(static x => x.Source, StringComparer.Ordinal)
            .ThenBy(static x => x.Line ?? int.MaxValue)
            .Select(static x => new SourceProvenance(x.Source, x.Line))
            .ToArray();

    private static string NormalizeLookupKey(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(char.ToUpperInvariant(ch));
            }
        }

        return sb.ToString();
    }
}
