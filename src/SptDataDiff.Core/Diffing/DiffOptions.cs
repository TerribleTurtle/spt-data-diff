using System.Collections.Frozen;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Resolution;

namespace SptDataDiff.Core.Diffing;

public enum DiffSectionKind
{
    Items,
    Economy,
    Configs,
    Locations,
    Quests,
    Traders,
    Hideout,
    Globals,
    Bots,
}

public sealed record DiffOptions
{
    public static DiffOptions Default { get; } = new();

    public IReadOnlySet<DiffSectionKind>? Sections { get; init; }

    public IReadOnlyList<string> ParentFilters { get; init; } = [];

    public double MinPricePct { get; init; }

    public double MinPriceRub { get; init; }

    public double MinLootPct { get; init; }

    public IReadOnlyList<string> ScanDirs { get; init; } = [];

    public bool IncludeTests { get; init; }

    public bool FullMarkdown { get; init; }

    public bool ImpactOnly { get; init; }

    public IReadOnlyList<string> ExcludedOutputFiles { get; init; } = [];

    public string? WatchProfilePath { get; init; }

    public Impact.WatchProfile? WatchProfile { get; init; }

    public bool IncludesSection(DiffSectionKind section) =>
        !ImpactOnly && (Sections is null || Sections.Count == 0 || Sections.Contains(section));

    public bool HasImpactScan =>
        ScanDirs.Count > 0 || WatchProfile is not null || !string.IsNullOrWhiteSpace(WatchProfilePath);
}

public sealed class TemplateSubtreeFilter
{
    public static TemplateSubtreeFilter Unfiltered { get; } = new(
        isActive: false,
        queries: [],
        allowedIds: FrozenSet<MongoId>.Empty,
        unresolvedQueries: []);

    private TemplateSubtreeFilter(
        bool isActive,
        IReadOnlyList<string> queries,
        IReadOnlySet<MongoId> allowedIds,
        IReadOnlyList<string> unresolvedQueries)
    {
        IsActive = isActive;
        Queries = queries;
        AllowedIds = allowedIds;
        UnresolvedQueries = unresolvedQueries;
    }

    public bool IsActive { get; }

    public IReadOnlyList<string> Queries { get; }

    public IReadOnlySet<MongoId> AllowedIds { get; }

    public IReadOnlyList<string> UnresolvedQueries { get; }

    public static TemplateSubtreeFilter Create(
        TemplateHierarchy hierarchy,
        IReadOnlyList<string>? parentFilters)
    {
        ArgumentNullException.ThrowIfNull(hierarchy);

        if (parentFilters is null || parentFilters.Count == 0)
        {
            return Unfiltered;
        }

        var normalizedQueries = new List<string>();
        foreach (var raw in parentFilters)
        {
            if (!string.IsNullOrWhiteSpace(raw))
            {
                normalizedQueries.Add(raw.Trim());
            }
        }

        if (normalizedQueries.Count == 0)
        {
            return Unfiltered;
        }

        var allowed = new HashSet<MongoId>();
        var unresolved = new List<string>();

        foreach (var query in normalizedQueries)
        {
            var matchedRoots = hierarchy.ResolveMatchingRoots(query);
            if (matchedRoots.Count == 0)
            {
                unresolved.Add(query);
                continue;
            }

            allowed.UnionWith(hierarchy.ResolveSubtree(query));
        }

        return new TemplateSubtreeFilter(
            isActive: true,
            queries: normalizedQueries,
            allowedIds: allowed.ToFrozenSet(),
            unresolvedQueries: unresolved);
    }

    public bool Contains(MongoId id) => !IsActive || AllowedIds.Contains(id);

    public bool ContainsRawId(string? candidate) =>
        !IsActive || (MongoId.TryParse(candidate, out var id) && AllowedIds.Contains(id));
}

public sealed class DiffNameResolver
{
    private readonly SptSnapshot _before;
    private readonly SptSnapshot _after;
    private readonly SptNameResolver _beforeNames;
    private readonly SptNameResolver _afterNames;

    public DiffNameResolver(SptSnapshot before, SptSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        _before = before;
        _after = after;
        _beforeNames = new SptNameResolver(before);
        _afterNames = new SptNameResolver(after);
    }

    public SptNameResolver Before => _beforeNames;

    public SptNameResolver After => _afterNames;

    public string GetItemName(MongoId id)
    {
        if (_after.Items.ContainsKey(id) || _after.Locales.ContainsKey($"{id.Value} Name"))
        {
            return _afterNames.GetItemName(id);
        }

        return _beforeNames.GetItemName(id);
    }

    public string GetItemShortName(MongoId id)
    {
        if (_after.Items.ContainsKey(id) || _after.Locales.ContainsKey($"{id.Value} ShortName"))
        {
            return _afterNames.GetItemShortName(id);
        }

        return _beforeNames.GetItemShortName(id);
    }

    public string GetTraderName(MongoId id) =>
        _after.Traders.ContainsKey(id) || _after.Locales.ContainsKey($"{id.Value} Nickname")
            ? _afterNames.GetTraderName(id)
            : _beforeNames.GetTraderName(id);

    public string GetLocationName(string mapKey) =>
        _after.Locations.ContainsKey(mapKey)
            ? _afterNames.GetLocationName(mapKey)
            : _beforeNames.GetLocationName(mapKey);

    public string ResolveQuestLocation(string questLocation)
    {
        var afterVal = _afterNames.ResolveQuestLocation(questLocation);
        if (!string.Equals(afterVal, questLocation, StringComparison.Ordinal))
        {
            return afterVal;
        }

        return _beforeNames.ResolveQuestLocation(questLocation);
    }

    public string GetQuestName(MongoId id) =>
        _after.Quests.ContainsKey(id)
            ? _afterNames.GetQuestName(id)
            : _beforeNames.GetQuestName(id);

    public string GetHandbookCategoryName(MongoId id) =>
        _after.Economy.HandbookCategories.ContainsKey(id) || _after.Locales.ContainsKey(id.Value)
            ? _afterNames.GetHandbookCategoryName(id)
            : _beforeNames.GetHandbookCategoryName(id);

    public string GetSuitName(MongoId suiteId) =>
        _after.Locales.ContainsKey($"{suiteId.Value} Name")
            ? _afterNames.GetSuitName(suiteId)
            : _beforeNames.GetSuitName(suiteId);

    public string GetHideoutAreaName(int areaType)
    {
        var localeKey = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"hideout_area_{areaType}_name");
        return _after.Locales.ContainsKey(localeKey)
            ? _afterNames.GetHideoutAreaName(areaType)
            : _beforeNames.GetHideoutAreaName(areaType);
    }
}

internal static class NumericDiffMath
{
    public const double CanonicalEpsilon = 1e-9;
    public const double ShareEpsilon = 1e-12;

    public static bool FloatsEqual(double left, double right, double epsilon = CanonicalEpsilon) =>
        Math.Abs(left - right) < epsilon;

    public static bool NullableFloatsEqual(double? left, double? right, double epsilon = CanonicalEpsilon)
    {
        if (left is null && right is null)
        {
            return true;
        }

        if (left is not { } lv || right is not { } rv)
        {
            return false;
        }

        return FloatsEqual(lv, rv, epsilon);
    }

    public static double RelativePercentDelta(double before, double after, double epsilon = CanonicalEpsilon)
    {
        var absDelta = Math.Abs(after - before);
        if (absDelta < epsilon)
        {
            return 0.0;
        }

        if (Math.Abs(before) < epsilon)
        {
            return double.PositiveInfinity;
        }

        return (absDelta / Math.Abs(before)) * 100.0;
    }

    public static bool IsSignificantPriceDelta(double before, double after, double minPricePct, double minPriceRub)
    {
        var absDelta = Math.Abs(after - before);
        if (absDelta < CanonicalEpsilon)
        {
            return false;
        }

        if (minPriceRub > 0.0 && absDelta + CanonicalEpsilon < minPriceRub)
        {
            return false;
        }

        if (minPricePct > 0.0)
        {
            var pctDelta = RelativePercentDelta(before, after);
            if (pctDelta + CanonicalEpsilon < minPricePct)
            {
                return false;
            }
        }

        return true;
    }

    public static bool MeetsLootThreshold(double before, double after, double minLootPct, double epsilon = CanonicalEpsilon)
    {
        if (FloatsEqual(before, after, epsilon))
        {
            return false;
        }

        if (minLootPct <= 0.0)
        {
            return true;
        }

        return RelativePercentDelta(before, after, epsilon) + CanonicalEpsilon >= minLootPct;
    }

    public static double RoundExpectedPerContainer(double expectedItemCount, double share) =>
        LoaderJsonHelpers.RoundShare(expectedItemCount * share);
}
