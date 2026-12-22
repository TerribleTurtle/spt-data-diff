using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Resolution;

namespace SptDataDiff.Core.Impact;

public sealed record SymbolicReferenceRebind(
    string Family,
    string Member,
    MongoId BeforeId,
    MongoId AfterId,
    IReadOnlyList<SourceProvenance> Provenance);

public sealed record SymbolicResolutionResult(
    IReadOnlyDictionary<MongoId, IReadOnlyList<SourceProvenance>> ResolvedEntityProvenance,
    IReadOnlyDictionary<string, IReadOnlyList<SourceProvenance>> AutoEvaluatedConfigs,
    string? ResolvedSymbolicSummary,
    string? UnresolvedSymbolicHint)
{
    public IReadOnlyList<SymbolicReferenceRebind> ReboundReferences { get; init; } = [];
}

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

    private static readonly FrozenDictionary<string, string[]> ItemTplCategoryNodeAliases =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["BARTER"] = ["BarterItem"],
            ["CONTAINER"] = ["SimpleContainer"],
            ["FLARE"] = ["GrenadeLauncher"],
            ["GRENADE"] = ["ThrowWeap"],
            ["QUEST"] = ["QuestItem", "Completable"],
            ["RAILCOVER"] = ["RailCovers"],
            ["RANGEFINDER"] = ["PortableRangeFinder"],
            ["RANGE_FINDER"] = ["PortableRangeFinder"],
            ["SECURE"] = ["MobContainer"],
            ["SECURE_CONTAINER"] = ["MobContainer"],
            ["SIGNALPISTOL"] = ["GrenadeLauncher"],
            ["SIGNAL_PISTOL"] = ["GrenadeLauncher"],
            ["STIM"] = ["Stimulator"],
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

        var ignored = ResolveIgnoredSet(ignoredIds, profile);
        var isSameSnapshot = ReferenceEquals(before, after);
        var effectiveHierarchy = combinedHierarchy ?? (NeedsTemplateHierarchy(scanResult, profile, isSameSnapshot)
            ? (isSameSnapshot ? TemplateHierarchy.FromSnapshot(before) : TemplateHierarchy.FromSnapshots(before, after))
            : null);
        var (localeTraders, baseTraders) = BuildTraderLookup(before, after);
        var areaIdsByType = BuildHideoutAreaLookup(before, after);
        Dictionary<string, SortedSet<MongoId>>? beforeQuestIdsByTitle = null;
        Dictionary<string, SortedSet<MongoId>>? afterQuestIdsByTitle = null;
        SingleSnapshotItemTplLookup? beforeItemTplLookup = null;
        SingleSnapshotItemTplLookup? afterItemTplLookup = null;
        var profileWatchedConfigs = BuildProfileWatchedConfigFiles(profile);
        var (profileWatchedParents, profileWatchedParentRoots) = BuildProfileWatchedParents(profile, effectiveHierarchy);

        var entityProv = new SortedDictionary<MongoId, HashSet<(string Source, int? Line)>>();
        var autoCfgProv = new SortedDictionary<string, HashSet<(string Source, int? Line)>>(StringComparer.Ordinal);
        var rebindProv = new SortedDictionary<(string Family, string Member), (MongoId BeforeId, MongoId AfterId, HashSet<(string Source, int? Line)> Provenance)>(
            Comparer<(string Family, string Member)>.Create(static (a, b) =>
            {
                var c = string.CompareOrdinal(a.Family, b.Family);
                return c != 0 ? c : string.CompareOrdinal(a.Member, b.Member);
            }));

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
                        if (!ignored.Contains(traderId))
                        {
                            AddProvenance(entityProv, traderId, hit.Provenance);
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
                        if (!ignored.Contains(areaId))
                        {
                            AddProvenance(entityProv, areaId, hit.Provenance);
                            anyNonIgnored = true;
                        }
                    }

                    if (anyNonIgnored)
                    {
                        IncrementCount(resolvedCounts, hit.Family);
                    }

                    break;
                }

                case "QuestTpl":
                {
                    var normalizedMember = NormalizeLookupKey(hit.Member);
                    if (normalizedMember.Length == 0)
                    {
                        IncrementCount(unresolvedCounts, hit.Family);
                        break;
                    }

                    beforeQuestIdsByTitle ??= BuildQuestTitleLookup(before);
                    afterQuestIdsByTitle ??= isSameSnapshot ? beforeQuestIdsByTitle : BuildQuestTitleLookup(after);

                    var beforeMatch = ResolveSingleSnapshotQuest(beforeQuestIdsByTitle, normalizedMember);
                    var afterMatch = isSameSnapshot
                        ? beforeMatch
                        : ResolveSingleSnapshotQuest(afterQuestIdsByTitle, normalizedMember);

                    if (beforeMatch.Outcome == BucketMatchOutcome.Ambiguous
                        || afterMatch.Outcome == BucketMatchOutcome.Ambiguous
                        || (beforeMatch.Outcome == BucketMatchOutcome.None && afterMatch.Outcome == BucketMatchOutcome.None))
                    {
                        IncrementCount(unresolvedCounts, hit.Family);
                        break;
                    }

                    if (beforeMatch.Outcome == BucketMatchOutcome.Unique
                        && afterMatch.Outcome == BucketMatchOutcome.Unique
                        && beforeMatch.Id != afterMatch.Id)
                    {
                        if (!ignored.Contains(beforeMatch.Id) || !ignored.Contains(afterMatch.Id))
                        {
                            AddRebindProvenance(rebindProv, hit.Family, hit.Member, beforeMatch.Id, afterMatch.Id, hit.Provenance);
                            IncrementCount(resolvedCounts, hit.Family);
                        }

                        break;
                    }

                    var resolvedQuestId = afterMatch.Outcome == BucketMatchOutcome.Unique
                        ? afterMatch.Id
                        : beforeMatch.Id;
                    if (!ignored.Contains(resolvedQuestId))
                    {
                        AddProvenance(entityProv, resolvedQuestId, hit.Provenance);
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

                case "ItemTpl":
                {
                    beforeItemTplLookup ??= new SingleSnapshotItemTplLookup(
                        before,
                        isSameSnapshot && effectiveHierarchy is not null
                            ? effectiveHierarchy
                            : TemplateHierarchy.FromSnapshot(before));
                    afterItemTplLookup ??= isSameSnapshot
                        ? beforeItemTplLookup
                        : new SingleSnapshotItemTplLookup(after, TemplateHierarchy.FromSnapshot(after));

                    var beforeMatch = beforeItemTplLookup.TryResolve(hit.Member);
                    var afterMatch = isSameSnapshot
                        ? beforeMatch
                        : afterItemTplLookup.TryResolve(hit.Member);

                    var beforePrimary = beforeMatch.Tier is ItemMatchTier.EnName or ItemMatchTier.MoneyStem;
                    var afterPrimary = afterMatch.Tier is ItemMatchTier.EnName or ItemMatchTier.MoneyStem;

                    // Preserve primary EnName/MoneyStem precedence over unrelated ShortName/_name fallbacks
                    // (including when the fallback tier is ambiguous in the opposite snapshot).
                    if (beforeMatch.Outcome == BucketMatchOutcome.Unique
                        && beforePrimary
                        && afterMatch.Tier == ItemMatchTier.Fallback)
                    {
                        if (!ignored.Contains(beforeMatch.Id))
                        {
                            AddProvenance(entityProv, beforeMatch.Id, hit.Provenance);
                            IncrementCount(resolvedCounts, hit.Family);
                        }

                        break;
                    }

                    if (afterMatch.Outcome == BucketMatchOutcome.Unique
                        && afterPrimary
                        && beforeMatch.Tier == ItemMatchTier.Fallback)
                    {
                        if (!ignored.Contains(afterMatch.Id))
                        {
                            AddProvenance(entityProv, afterMatch.Id, hit.Provenance);
                            IncrementCount(resolvedCounts, hit.Family);
                        }

                        break;
                    }

                    if (beforeMatch.Outcome == BucketMatchOutcome.Ambiguous
                        || afterMatch.Outcome == BucketMatchOutcome.Ambiguous
                        || (beforeMatch.Outcome == BucketMatchOutcome.None && afterMatch.Outcome == BucketMatchOutcome.None))
                    {
                        IncrementCount(unresolvedCounts, hit.Family);
                        break;
                    }

                    if (beforeMatch.Outcome == BucketMatchOutcome.Unique
                        && afterMatch.Outcome == BucketMatchOutcome.Unique
                        && beforeMatch.Id != afterMatch.Id)
                    {
                        if (!ignored.Contains(beforeMatch.Id) || !ignored.Contains(afterMatch.Id))
                        {
                            AddRebindProvenance(rebindProv, hit.Family, hit.Member, beforeMatch.Id, afterMatch.Id, hit.Provenance);
                            IncrementCount(resolvedCounts, hit.Family);
                        }

                        break;
                    }

                    var resolvedItemId = afterMatch.Outcome == BucketMatchOutcome.Unique
                        ? afterMatch.Id
                        : beforeMatch.Id;
                    if (!ignored.Contains(resolvedItemId))
                    {
                        AddProvenance(entityProv, resolvedItemId, hit.Provenance);
                        IncrementCount(resolvedCounts, hit.Family);
                    }

                    break;
                }

                case "BaseClasses":
                {
                    if (TryMapBaseClassNodeName(hit.Member, out var nodeName))
                    {
                        var isCovered = profileWatchedParents.Contains(nodeName)
                            || (effectiveHierarchy is not null
                                && profileWatchedParentRoots.Count > 0
                                && effectiveHierarchy.ResolveMatchingRoots(nodeName).Overlaps(profileWatchedParentRoots));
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

        var frozenRebinds = new List<SymbolicReferenceRebind>(rebindProv.Count);
        foreach (var ((family, member), entry) in rebindProv)
        {
            frozenRebinds.Add(new SymbolicReferenceRebind(
                Family: family,
                Member: member,
                BeforeId: entry.BeforeId,
                AfterId: entry.AfterId,
                Provenance: FreezeProvenanceSet(entry.Provenance)));
        }

        return new SymbolicResolutionResult(
            ResolvedEntityProvenance: frozenEntityProv,
            AutoEvaluatedConfigs: frozenAutoCfgProv,
            ResolvedSymbolicSummary: FormatResolvedSummary(resolvedCounts, resolvedConfigFiles),
            UnresolvedSymbolicHint: FormatUnresolvedHint(resolvedCounts, unresolvedCounts, unresolvedConfigFiles, unresolvedParentNames))
        {
            ReboundReferences = frozenRebinds,
        };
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
            "STORYLINE" => ["STORYLINE", "TRADERPLAYER"],
            "KERMAN" => ["MRKERMAN", "KERMAN", "TRADERKERMAN"],
            "VOEVODA" => ["VOEVODA", "TRADERVOEVODA"],
            "RADIO_STATION" => ["RADIOSTATION", "TRADERRADIO"],
            "SCIENTIST" => ["SCIENTIST", "SURVIVOR", "TRADERSCIENTIST"],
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

    private static bool NeedsTemplateHierarchy(ModScanResult scanResult, WatchProfile? profile, bool isSameSnapshot)
    {
        if (profile is { WatchedParents.Count: > 0 })
        {
            return true;
        }

        if (!isSameSnapshot)
        {
            return false;
        }

        foreach (var hit in scanResult.SymbolicReferences)
        {
            if (string.Equals(hit.Family, "ItemTpl", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlySet<MongoId> ResolveIgnoredSet(IReadOnlySet<MongoId>? ignoredIds, WatchProfile? profile)
    {
        if (ignoredIds is not null)
        {
            return ignoredIds;
        }

        if (profile?.IgnoredIds is not { Count: > 0 } rawIgnoredIds)
        {
            return FrozenSet<MongoId>.Empty;
        }

        var parsed = new HashSet<MongoId>();
        foreach (var rawId in rawIgnoredIds)
        {
            if (MongoId.TryParse(rawId, out var id))
            {
                parsed.Add(id);
            }
        }

        return parsed;
    }

    private static Dictionary<string, SortedSet<MongoId>> BuildQuestTitleLookup(SptSnapshot snapshot)
    {
        var byTitle = new Dictionary<string, SortedSet<MongoId>>(StringComparer.Ordinal);
        IndexSnapshotQuests(snapshot, byTitle);
        return byTitle;
    }

    private static (BucketMatchOutcome Outcome, MongoId Id) ResolveSingleSnapshotQuest(
        Dictionary<string, SortedSet<MongoId>> byTitle,
        string normalizedMember)
    {
        if (!byTitle.TryGetValue(normalizedMember, out var matched) || matched.Count == 0)
        {
            return (BucketMatchOutcome.None, default);
        }

        return matched.Count == 1
            ? (BucketMatchOutcome.Unique, matched.Min)
            : (BucketMatchOutcome.Ambiguous, default);
    }

    private static void IndexSnapshotQuests(SptSnapshot snapshot, Dictionary<string, SortedSet<MongoId>> byTitle)
    {
        foreach (var (questId, quest) in snapshot.Quests)
        {
            if (!string.IsNullOrWhiteSpace(quest.NameLocaleKey)
                && snapshot.Locales.TryGetValue(quest.NameLocaleKey, out var byLocaleKey))
            {
                AddNormalizedTitleBucket(byTitle, byLocaleKey, questId);
            }

            if (snapshot.Locales.TryGetValue($"{questId.Value} name", out var byLowerId))
            {
                AddNormalizedTitleBucket(byTitle, byLowerId, questId);
            }

            if (snapshot.Locales.TryGetValue($"{questId.Value} Name", out var byUpperId))
            {
                AddNormalizedTitleBucket(byTitle, byUpperId, questId);
            }

            AddNormalizedTitleBucket(byTitle, quest.RawQuestName, questId);
        }
    }

    private static void AddNormalizedTitleBucket(Dictionary<string, SortedSet<MongoId>> index, string? rawCandidate, MongoId id)
    {
        if (string.IsNullOrWhiteSpace(rawCandidate))
        {
            return;
        }

        var normalized = NormalizeLookupKey(rawCandidate);
        if (normalized.Length > 0)
        {
            AddIdBucket(index, normalized, id);
        }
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
            $"Detected {unresolvedTotal} symbolic SPT enum reference(s) ({string.Join(", ", parts)}) in source files that could not be uniquely resolved against snapshots. Add {guidanceClause} in mod.watch.jsonc to track unresolved targets.");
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

    private static void AddRebindProvenance(
        SortedDictionary<(string Family, string Member), (MongoId BeforeId, MongoId AfterId, HashSet<(string Source, int? Line)> Provenance)> buckets,
        string family,
        string member,
        MongoId beforeId,
        MongoId afterId,
        SourceProvenance prov)
    {
        var key = (family, member);
        if (!buckets.TryGetValue(key, out var entry))
        {
            entry = (beforeId, afterId, []);
            buckets[key] = entry;
        }

        entry.Provenance.Add((prov.Source, prov.Line));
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

    private static string TrimTrailingAsciiS(string normalizedUpper) =>
        normalizedUpper.Length > 2 && normalizedUpper[^1] == 'S'
            ? normalizedUpper[..^1]
            : normalizedUpper;

    private enum BucketMatchOutcome
    {
        None = 0,
        Unique = 1,
        Ambiguous = 2,
    }

    private static BucketMatchOutcome EvaluateCandidateBuckets(
        out MongoId uniqueId,
        ReadOnlySpan<SortedSet<MongoId>?> buckets)
    {
        uniqueId = default;
        var hasValue = false;
        foreach (var bucket in buckets)
        {
            if (bucket is null || bucket.Count == 0)
            {
                continue;
            }

            if (bucket.Count >= 2)
            {
                return BucketMatchOutcome.Ambiguous;
            }

            var candidate = bucket.Min;
            if (!hasValue)
            {
                uniqueId = candidate;
                hasValue = true;
            }
            else if (uniqueId != candidate)
            {
                return BucketMatchOutcome.Ambiguous;
            }
        }

        return hasValue ? BucketMatchOutcome.Unique : BucketMatchOutcome.None;
    }

    private enum ItemMatchTier
    {
        None = 0,
        EnName = 1,
        MoneyStem = 2,
        Fallback = 3,
    }

    private sealed class SingleSnapshotItemTplLookup(
        SptSnapshot snapshot,
        TemplateHierarchy hierarchy)
    {
        private readonly Dictionary<string, SingleSnapshotCategoryIndex?> _indexByPrefix = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SingleSnapshotCategoryIndex> _indexByRootKey = new(StringComparer.Ordinal);

        public (BucketMatchOutcome Outcome, MongoId Id, ItemMatchTier Tier) TryResolve(string member)
        {
            for (var splitIdx = member.LastIndexOf('_'); splitIdx > 0; splitIdx = member.LastIndexOf('_', splitIdx - 1))
            {
                var rawPrefix = member[..splitIdx].Trim('_');
                var rawRest = member[(splitIdx + 1)..].Trim('_');
                if (rawPrefix.Length == 0 || rawRest.Length == 0)
                {
                    continue;
                }

                var categoryIndex = ResolveCategoryIndex(rawPrefix);
                if (categoryIndex is null)
                {
                    continue;
                }

                return categoryIndex.TryResolve(
                    normPrefix: NormalizeLookupKey(rawPrefix),
                    normRest: NormalizeLookupKey(rawRest));
            }

            return (BucketMatchOutcome.None, default, ItemMatchTier.None);
        }

        private SingleSnapshotCategoryIndex? ResolveCategoryIndex(string prefix)
        {
            if (_indexByPrefix.TryGetValue(prefix, out var cached))
            {
                return cached;
            }

            string[] candidateNodeNames;
            if (ItemTplCategoryNodeAliases.TryGetValue(prefix, out var aliased))
            {
                candidateNodeNames = aliased;
            }
            else if (TryMapBaseClassNodeName(prefix, out var mappedNodeName))
            {
                candidateNodeNames = [mappedNodeName];
            }
            else
            {
                _indexByPrefix[prefix] = null;
                return null;
            }

            var nodeRoots = new SortedSet<MongoId>();
            foreach (var nodeName in candidateNodeNames)
            {
                foreach (var rootId in hierarchy.ResolveMatchingRoots(nodeName))
                {
                    if (IsCategoryNodeTemplate(rootId, snapshot))
                    {
                        nodeRoots.Add(rootId);
                    }
                }
            }

            if (nodeRoots.Count == 0)
            {
                _indexByPrefix[prefix] = null;
                return null;
            }

            var rootKey = string.Join(',', nodeRoots.Select(static r => r.Value));
            if (!_indexByRootKey.TryGetValue(rootKey, out var built))
            {
                var isMoneyCategory = nodeRoots.Any(r => IsMoneyNodeTemplate(r, snapshot));
                built = SingleSnapshotCategoryIndex.Build(snapshot, hierarchy, nodeRoots, isMoneyCategory);
                _indexByRootKey[rootKey] = built;
            }

            _indexByPrefix[prefix] = built;
            return built;
        }

        private static bool IsCategoryNodeTemplate(MongoId id, SptSnapshot snapshot) =>
            snapshot.Items.TryGetValue(id, out var tpl)
            && string.Equals(tpl.Type, "Node", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(tpl.Name, "Item", StringComparison.OrdinalIgnoreCase);

        private static bool IsMoneyNodeTemplate(MongoId id, SptSnapshot snapshot) =>
            snapshot.Items.TryGetValue(id, out var tpl)
            && string.Equals(tpl.Name, "Money", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class SingleSnapshotCategoryIndex(
        Dictionary<string, SortedSet<MongoId>> byEnName,
        Dictionary<string, SortedSet<MongoId>>? byMoneyEnStem,
        Dictionary<string, SortedSet<MongoId>> byShortName,
        Dictionary<string, SortedSet<MongoId>> byInternalName)
    {
        public static SingleSnapshotCategoryIndex Build(
            SptSnapshot snapshot,
            TemplateHierarchy hierarchy,
            IReadOnlySet<MongoId> nodeRoots,
            bool isMoneyCategory)
        {
            var byEnName = new Dictionary<string, SortedSet<MongoId>>(StringComparer.Ordinal);
            var byMoneyEnStem = isMoneyCategory
                ? new Dictionary<string, SortedSet<MongoId>>(StringComparer.Ordinal)
                : null;
            var byShortName = new Dictionary<string, SortedSet<MongoId>>(StringComparer.Ordinal);
            var byInternalName = new Dictionary<string, SortedSet<MongoId>>(StringComparer.Ordinal);

            foreach (var id in hierarchy.ResolveSubtree(nodeRoots))
            {
                if (!snapshot.Items.TryGetValue(id, out var tpl)
                    || !string.Equals(tpl.Type, "Item", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                IndexSnapshotItem(snapshot, id, byEnName, byMoneyEnStem, byShortName, byInternalName);
            }

            return new SingleSnapshotCategoryIndex(byEnName, byMoneyEnStem, byShortName, byInternalName);
        }

        public (BucketMatchOutcome Outcome, MongoId Id, ItemMatchTier Tier) TryResolve(string normPrefix, string normRest)
        {
            if (normRest.Length == 0)
            {
                return (BucketMatchOutcome.None, default, ItemMatchTier.None);
            }

            var prefixPlusRest = string.Concat(normPrefix, normRest);
            var restPlusPrefix = string.Concat(normRest, normPrefix);

            byEnName.TryGetValue(normRest, out var enExact);
            byEnName.TryGetValue(prefixPlusRest, out var enLead);
            byEnName.TryGetValue(restPlusPrefix, out var enTrail);
            var enOutcome = EvaluateCandidateBuckets(out var matchedId, [enExact, enLead, enTrail]);
            if (enOutcome == BucketMatchOutcome.Unique)
            {
                return (BucketMatchOutcome.Unique, matchedId, ItemMatchTier.EnName);
            }

            if (enOutcome == BucketMatchOutcome.Ambiguous)
            {
                return (BucketMatchOutcome.Ambiguous, default, ItemMatchTier.EnName);
            }

            if (byMoneyEnStem is not null)
            {
                byMoneyEnStem.TryGetValue(TrimTrailingAsciiS(normRest), out var moneyEnStem);
                var moneyOutcome = EvaluateCandidateBuckets(out matchedId, [moneyEnStem]);
                if (moneyOutcome == BucketMatchOutcome.Unique)
                {
                    return (BucketMatchOutcome.Unique, matchedId, ItemMatchTier.MoneyStem);
                }

                if (moneyOutcome == BucketMatchOutcome.Ambiguous)
                {
                    return (BucketMatchOutcome.Ambiguous, default, ItemMatchTier.MoneyStem);
                }
            }

            byShortName.TryGetValue(normRest, out var shortExact);
            byInternalName.TryGetValue(normRest, out var rawExact);
            byInternalName.TryGetValue(prefixPlusRest, out var rawLead);
            byInternalName.TryGetValue(restPlusPrefix, out var rawTrail);
            var fallbackOutcome = EvaluateCandidateBuckets(out matchedId, [shortExact, rawExact, rawLead, rawTrail]);
            return fallbackOutcome switch
            {
                BucketMatchOutcome.Unique => (BucketMatchOutcome.Unique, matchedId, ItemMatchTier.Fallback),
                BucketMatchOutcome.Ambiguous => (BucketMatchOutcome.Ambiguous, default, ItemMatchTier.Fallback),
                _ => (BucketMatchOutcome.None, default, ItemMatchTier.None),
            };
        }

        private static void IndexSnapshotItem(
            SptSnapshot snapshot,
            MongoId id,
            Dictionary<string, SortedSet<MongoId>> byEnName,
            Dictionary<string, SortedSet<MongoId>>? byMoneyEnStem,
            Dictionary<string, SortedSet<MongoId>> byShortName,
            Dictionary<string, SortedSet<MongoId>> byInternalName)
        {
            if (!snapshot.Items.TryGetValue(id, out var item))
            {
                return;
            }

            if (snapshot.Locales.TryGetValue($"{id.Value} Name", out var enName)
                && !string.IsNullOrWhiteSpace(enName))
            {
                var normEn = NormalizeLookupKey(enName);
                if (normEn.Length > 0)
                {
                    AddIdBucket(byEnName, normEn, id);
                    if (byMoneyEnStem is not null)
                    {
                        var stem = TrimTrailingAsciiS(normEn);
                        if (stem.Length > 0)
                        {
                            AddIdBucket(byMoneyEnStem, stem, id);
                        }
                    }
                }
            }

            if (snapshot.Locales.TryGetValue($"{id.Value} ShortName", out var shortName)
                && !string.IsNullOrWhiteSpace(shortName))
            {
                var normShort = NormalizeLookupKey(shortName);
                if (normShort.Length > 0)
                {
                    AddIdBucket(byShortName, normShort, id);
                }
            }

            if (!string.IsNullOrWhiteSpace(item.Name))
            {
                var normInternal = NormalizeLookupKey(item.Name);
                if (normInternal.Length > 0)
                {
                    AddIdBucket(byInternalName, normInternal, id);
                }
            }
        }
    }
}
