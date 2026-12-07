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
    TradersDiffSection Traders,
    HideoutDiffSection Hideout,
    GlobalsDiffSection Globals,
    BotsDiffSection Bots);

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
            Traders: TradersDiffEngine.Diff(before, after, unfiltered, names),
            Hideout: HideoutDiffEngine.Diff(before, after, unfiltered, names),
            Globals: GlobalsDiffEngine.Diff(before, after, unfiltered, names),
            Bots: BotsDiffEngine.Diff(before, after, unfiltered, names));
    }

    public static DiffReport Diff(
        SptSnapshot before,
        SptSnapshot after,
        DiffOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var opts = options ?? DiffOptions.Default;
        var effectiveOpts = opts;
        UnslicedDiffState? unsliced = null;

        if (opts.HasImpactScan)
        {
            var resolvedProfile = opts.WatchProfile
                ?? (!string.IsNullOrWhiteSpace(opts.WatchProfilePath)
                    ? WatchProfileLoader.Load(opts.WatchProfilePath)
                    : null);

            if (resolvedProfile is not null)
            {
                _ = ImpactAnalyzer.ValidateAndBuildIgnoredSet(resolvedProfile);
                if (opts.WatchProfile is null)
                {
                    effectiveOpts = opts with { WatchProfile = resolvedProfile };
                }
            }

            ModDirectoryScanner.ValidateDirectoriesExist(effectiveOpts.ScanDirs);
            if (resolvedProfile is not null)
            {
                ModDirectoryScanner.ValidateDirectoriesExist(resolvedProfile.ScanDirs);
            }

            unsliced = ComputeUnslicedState(before, after, effectiveOpts);
        }

        var names = unsliced?.Names ?? new DiffNameResolver(before, after);
        var hierarchy = unsliced?.CombinedHierarchy ?? TemplateHierarchy.FromSnapshots(before, after);
        var filter = TemplateSubtreeFilter.Create(hierarchy, effectiveOpts.ParentFilters);

        // Reuse unsliced section diffs directly when --parent is not active; otherwise run sliced section projections
        ItemsDiffSection? items = effectiveOpts.IncludesSection(DiffSectionKind.Items)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Items
                : ItemsDiffEngine.Diff(before, after, filter, names))
            : null;

        EconomyDiffSection? economy = effectiveOpts.IncludesSection(DiffSectionKind.Economy)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Economy
                : EconomyDiffEngine.Diff(before, after, filter, names, effectiveOpts))
            : null;

        ConfigsDiffSection? configs = effectiveOpts.IncludesSection(DiffSectionKind.Configs)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Configs
                : ConfigsDiffEngine.Diff(before, after, filter))
            : null;

        LocationsDiffSection? locations = effectiveOpts.IncludesSection(DiffSectionKind.Locations)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Locations
                : LocationsDiffEngine.Diff(before, after, filter, names, effectiveOpts))
            : null;

        QuestsDiffSection? quests = effectiveOpts.IncludesSection(DiffSectionKind.Quests)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Quests
                : QuestsDiffEngine.Diff(before, after, filter, names))
            : null;

        TradersDiffSection? traders = effectiveOpts.IncludesSection(DiffSectionKind.Traders)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Traders
                : TradersDiffEngine.Diff(before, after, filter, names))
            : null;

        HideoutDiffSection? hideout = effectiveOpts.IncludesSection(DiffSectionKind.Hideout)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Hideout
                : HideoutDiffEngine.Diff(before, after, filter, names))
            : null;

        GlobalsDiffSection? globals = effectiveOpts.IncludesSection(DiffSectionKind.Globals)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Globals
                : GlobalsDiffEngine.Diff(before, after, filter, names))
            : null;

        BotsDiffSection? bots = effectiveOpts.IncludesSection(DiffSectionKind.Bots)
            ? (!filter.IsActive && unsliced is not null
                ? unsliced.Bots
                : BotsDiffEngine.Diff(before, after, filter, names))
            : null;

        ImpactReport? impact = unsliced is not null
            ? ImpactAnalyzer.Analyze(unsliced, effectiveOpts)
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
            Hideout: hideout,
            Globals: globals,
            Bots: bots,
            Impact: impact)
        {
            NameResolver = names,
        };
    }
}
