using SptDataDiff.Core.Impact;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Resolution;

namespace SptDataDiff.Core.Diffing;

public sealed record UnslicedDiffState(
    SptSnapshot Before,
    SptSnapshot After,
    DiffNameResolver Names,
    TemplateHierarchy CombinedHierarchy,
    ItemsDiffSection Items,
    EconomyDiffSection Economy,
    ConfigsDiffSection Configs,
    LocationsDiffSection Locations,
    QuestsDiffSection Quests,
    TradersDiffSection Traders);

public static class SptDiffEngine
{
    public static UnslicedDiffState ComputeUnslicedState(
        SptSnapshot before,
        SptSnapshot after,
        DiffOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var opts = options ?? DiffOptions.Default;
        var names = new DiffNameResolver(before, after);
        var hierarchy = TemplateHierarchy.FromSnapshots(before, after);
        var unfiltered = TemplateSubtreeFilter.Unfiltered;

        return new UnslicedDiffState(
            Before: before,
            After: after,
            Names: names,
            CombinedHierarchy: hierarchy,
            Items: ItemsDiffEngine.Diff(before, after, unfiltered, names),
            Economy: EconomyDiffEngine.Diff(before, after, unfiltered, names, opts),
            Configs: ConfigsDiffEngine.Diff(before, after, unfiltered),
            Locations: LocationsDiffEngine.Diff(before, after, unfiltered, names, opts),
            Quests: QuestsDiffEngine.Diff(before, after, unfiltered, names),
            Traders: TradersDiffEngine.Diff(before, after, unfiltered, names));
    }

    public static DiffReport Diff(
        SptSnapshot before,
        SptSnapshot after,
        DiffOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var opts = options ?? DiffOptions.Default;
        UnslicedDiffState? unsliced = null;

        if (opts.HasImpactScan)
        {
            unsliced = ComputeUnslicedState(before, after, opts);
        }

        var names = unsliced?.Names ?? new DiffNameResolver(before, after);
        var hierarchy = unsliced?.CombinedHierarchy ?? TemplateHierarchy.FromSnapshots(before, after);
        var filter = TemplateSubtreeFilter.Create(hierarchy, opts.ParentFilters);

        // Reuse unsliced section diffs directly when --parent is not active; otherwise run sliced section projections
        ItemsDiffSection? items = opts.IncludesSection(DiffSectionKind.Items)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Items
                : ItemsDiffEngine.Diff(before, after, filter, names))
            : null;

        EconomyDiffSection? economy = opts.IncludesSection(DiffSectionKind.Economy)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Economy
                : EconomyDiffEngine.Diff(before, after, filter, names, opts))
            : null;

        ConfigsDiffSection? configs = opts.IncludesSection(DiffSectionKind.Configs)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Configs
                : ConfigsDiffEngine.Diff(before, after, filter))
            : null;

        LocationsDiffSection? locations = opts.IncludesSection(DiffSectionKind.Locations)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Locations
                : LocationsDiffEngine.Diff(before, after, filter, names, opts))
            : null;

        QuestsDiffSection? quests = opts.IncludesSection(DiffSectionKind.Quests)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Quests
                : QuestsDiffEngine.Diff(before, after, filter, names))
            : null;

        TradersDiffSection? traders = opts.IncludesSection(DiffSectionKind.Traders)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Traders
                : TradersDiffEngine.Diff(before, after, filter, names))
            : null;

        ImpactReport? impact = unsliced is not null
            ? ImpactAnalyzer.Analyze(unsliced, opts)
            : null;

        return new DiffReport(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            ParentFilters: filter.Queries,
            UnresolvedParentFilters: filter.UnresolvedQueries,
            Items: items,
            Economy: economy,
            Configs: configs,
            Locations: locations,
            Quests: quests,
            Traders: traders,
            Impact: impact);
    }
}
