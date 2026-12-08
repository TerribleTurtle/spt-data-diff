using System.Globalization;
using System.Text.Json;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

public static class HideoutDiffEngine
{
    public static HideoutDiffSection Diff(
        SptSnapshot before,
        SptSnapshot after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(names);

        var bHideout = before.Hideout;
        var aHideout = after.Hideout;

        var settingsChanges = DiffSettings(bHideout.Settings, aHideout.Settings, filter);
        var (addedAreas, removedAreas, modifiedAreas) = DiffAreas(bHideout.Areas, aHideout.Areas, filter, names);
        var (addedRecipes, removedRecipes, modifiedRecipes) = DiffRecipes(bHideout.Recipes, aHideout.Recipes, filter, names);
        var (addedScav, removedScav, modifiedScav) = DiffScavRecipes(bHideout.ScavRecipes, aHideout.ScavRecipes, filter);
        var (addedCust, removedCust, modifiedCust) = DiffCustomisations(
            bHideout.CustomisationGlobals,
            aHideout.CustomisationGlobals,
            bHideout.CustomisationSlots,
            aHideout.CustomisationSlots,
            filter,
            names);

        return new HideoutDiffSection(
            SettingsChanges: settingsChanges,
            AddedAreas: addedAreas,
            RemovedAreas: removedAreas,
            ModifiedAreas: modifiedAreas,
            AddedRecipes: addedRecipes,
            RemovedRecipes: removedRecipes,
            ModifiedRecipes: modifiedRecipes,
            AddedScavRecipes: addedScav,
            RemovedScavRecipes: removedScav,
            ModifiedScavRecipes: modifiedScav,
            AddedCustomisations: addedCust,
            RemovedCustomisations: removedCust,
            ModifiedCustomisations: modifiedCust);
    }

    private static IReadOnlyList<JsonValueChange> DiffSettings(
        JsonElement before,
        JsonElement after,
        TemplateSubtreeFilter filter)
    {
        if (before.ValueKind != JsonValueKind.Object && after.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var bObj = before.ValueKind == JsonValueKind.Object ? before : HideoutSection.Empty.Settings;
        var aObj = after.ValueKind == JsonValueKind.Object ? after : HideoutSection.Empty.Settings;

        JsonElement effectiveBefore;
        JsonElement effectiveAfter;
        if (filter.IsActive)
        {
            var hasB = ConfigsDiffEngine.TrySliceConfigElement(bObj, path: string.Empty, parentProp: string.Empty, filter, out var slicedB);
            var hasA = ConfigsDiffEngine.TrySliceConfigElement(aObj, path: string.Empty, parentProp: string.Empty, filter, out var slicedA);
            if (!hasB && !hasA)
            {
                return [];
            }

            effectiveBefore = hasB ? slicedB : HideoutSection.Empty.Settings;
            effectiveAfter = hasA ? slicedA : HideoutSection.Empty.Settings;
        }
        else
        {
            effectiveBefore = bObj;
            effectiveAfter = aObj;
        }

        return JsonElementDiffer.DiffConfigElements(effectiveBefore, effectiveAfter);
    }

    private static (
        List<HideoutAreaSummaryEntry> Added,
        List<HideoutAreaSummaryEntry> Removed,
        List<HideoutAreaModification> Modified) DiffAreas(
        IReadOnlyDictionary<MongoId, HideoutAreaEntry> before,
        IReadOnlyDictionary<MongoId, HideoutAreaEntry> after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var ids = new SortedSet<MongoId>(before.Keys);
        foreach (var id in after.Keys)
        {
            ids.Add(id);
        }

        var added = new List<HideoutAreaSummaryEntry>();
        var removed = new List<HideoutAreaSummaryEntry>();
        var modified = new List<HideoutAreaModification>();

        foreach (var id in ids)
        {
            var inB = before.TryGetValue(id, out var bArea);
            var inA = after.TryGetValue(id, out var aArea);

            if (!inB && inA)
            {
                if (!filter.IsActive || AreaMatchesFilter(aArea!, filter))
                {
                    added.Add(ToAreaSummary(aArea!, names));
                }
            }
            else if (inB && !inA)
            {
                if (!filter.IsActive || AreaMatchesFilter(bArea!, filter))
                {
                    removed.Add(ToAreaSummary(bArea!, names));
                }
            }
            else if (inB && inA)
            {
                if (filter.IsActive && !AreaMatchesFilter(bArea!, filter) && !AreaMatchesFilter(aArea!, filter))
                {
                    continue;
                }

                var mod = DiffSingleArea(bArea!, aArea!, filter, names);
                if (mod.HasChanges)
                {
                    modified.Add(mod);
                }
            }
        }

        return (added, removed, modified);
    }

    private static HideoutAreaSummaryEntry ToAreaSummary(HideoutAreaEntry area, DiffNameResolver names) =>
        new(
            Id: area.Id,
            AreaType: area.Type,
            DisplayName: names.GetHideoutAreaName(area.Type),
            Enabled: area.Enabled,
            StageCount: area.Stages.Count);

    private static HideoutAreaModification DiffSingleArea(
        HideoutAreaEntry before,
        HideoutAreaEntry after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var scalarChanges = new List<ScalarFieldChange>();
        if (!filter.IsActive)
        {
            if (before.Type != after.Type)
            {
                scalarChanges.Add(new ScalarFieldChange("Type", IntStr(before.Type), IntStr(after.Type)));
            }

            if (before.Enabled != after.Enabled)
            {
                scalarChanges.Add(new ScalarFieldChange("Enabled", BoolStr(before.Enabled), BoolStr(after.Enabled)));
            }

            if (before.NeedsFuel != after.NeedsFuel)
            {
                scalarChanges.Add(new ScalarFieldChange("NeedsFuel", BoolStr(before.NeedsFuel), BoolStr(after.NeedsFuel)));
            }

            if (before.TakeFromSlotLocked != after.TakeFromSlotLocked)
            {
                scalarChanges.Add(new ScalarFieldChange(
                    "TakeFromSlotLocked",
                    BoolStr(before.TakeFromSlotLocked),
                    BoolStr(after.TakeFromSlotLocked)));
            }

            if (before.CraftGivesExp != after.CraftGivesExp)
            {
                scalarChanges.Add(new ScalarFieldChange("CraftGivesExp", BoolStr(before.CraftGivesExp), BoolStr(after.CraftGivesExp)));
            }

            if (before.DisplayLevel != after.DisplayLevel)
            {
                scalarChanges.Add(new ScalarFieldChange("DisplayLevel", BoolStr(before.DisplayLevel), BoolStr(after.DisplayLevel)));
            }

            if (before.EnableAreaRequirements != after.EnableAreaRequirements)
            {
                scalarChanges.Add(new ScalarFieldChange(
                    "EnableAreaRequirements",
                    BoolStr(before.EnableAreaRequirements),
                    BoolStr(after.EnableAreaRequirements)));
            }

            if (before.ParentArea != after.ParentArea)
            {
                scalarChanges.Add(new ScalarFieldChange("ParentArea", before.ParentArea?.Value, after.ParentArea?.Value));
            }
        }

        var bReqs = filter.IsActive
            ? before.Requirements.Where(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter))
            : before.Requirements;
        var aReqs = filter.IsActive
            ? after.Requirements.Where(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter))
            : after.Requirements;
        var (addedAreaReqs, removedAreaReqs) = CountMultisetDelta(
            bReqs.Select(static r => HideoutReader.CanonicalElementText(r)),
            aReqs.Select(static r => HideoutReader.CanonicalElementText(r)));

        var stageKeys = new SortedSet<string>(before.Stages.Keys, StageKeyComparer.Instance);
        foreach (var k in after.Stages.Keys)
        {
            stageKeys.Add(k);
        }

        var addedStages = new List<string>();
        var removedStages = new List<string>();
        var modifiedStages = new List<HideoutStageModification>();

        foreach (var stageKey in stageKeys)
        {
            var inB = before.Stages.TryGetValue(stageKey, out var bStage);
            var inA = after.Stages.TryGetValue(stageKey, out var aStage);

            if (!inB && inA)
            {
                if (!filter.IsActive || StageMatchesFilter(aStage!, filter))
                {
                    addedStages.Add(stageKey);
                }
            }
            else if (inB && !inA)
            {
                if (!filter.IsActive || StageMatchesFilter(bStage!, filter))
                {
                    removedStages.Add(stageKey);
                }
            }
            else if (inB && inA)
            {
                if (filter.IsActive && !StageMatchesFilter(bStage!, filter) && !StageMatchesFilter(aStage!, filter))
                {
                    continue;
                }

                var stageMod = DiffStage(stageKey, bStage!, aStage!, filter);
                if (stageMod.HasChanges)
                {
                    modifiedStages.Add(stageMod);
                }
            }
        }

        return new HideoutAreaModification(
            Id: after.Id,
            AreaType: after.Type,
            DisplayName: names.GetHideoutAreaName(after.Type),
            ScalarChanges: scalarChanges,
            AddedRequirementsCount: addedAreaReqs,
            RemovedRequirementsCount: removedAreaReqs,
            AddedStages: addedStages,
            RemovedStages: removedStages,
            ModifiedStages: modifiedStages);
    }

    private static HideoutStageModification DiffStage(
        string stageKey,
        HideoutStage before,
        HideoutStage after,
        TemplateSubtreeFilter filter)
    {
        var scalars = new List<ScalarFieldChange>();
        if (!filter.IsActive)
        {
            if (!NumericDiffMath.FloatsEqual(before.ConstructionTime, after.ConstructionTime))
            {
                scalars.Add(new ScalarFieldChange("ConstructionTime", NumStr(before.ConstructionTime), NumStr(after.ConstructionTime)));
            }

            if (before.Slots != after.Slots)
            {
                scalars.Add(new ScalarFieldChange("Slots", IntStr(before.Slots), IntStr(after.Slots)));
            }

            if (before.AutoUpgrade != after.AutoUpgrade)
            {
                scalars.Add(new ScalarFieldChange("AutoUpgrade", BoolStr(before.AutoUpgrade), BoolStr(after.AutoUpgrade)));
            }

            if (before.DisplayInterface != after.DisplayInterface)
            {
                scalars.Add(new ScalarFieldChange("DisplayInterface", BoolStr(before.DisplayInterface), BoolStr(after.DisplayInterface)));
            }
        }

        if (before.Container != after.Container
            && (!filter.IsActive
                || (before.Container is { } bc && filter.Contains(bc))
                || (after.Container is { } ac && filter.Contains(ac))))
        {
            scalars.Add(new ScalarFieldChange("Container", before.Container?.Value, after.Container?.Value));
        }

        if (!filter.IsActive && !string.Equals(before.GlobalCounterId, after.GlobalCounterId, StringComparison.Ordinal))
        {
            scalars.Add(new ScalarFieldChange("GlobalCounterId", before.GlobalCounterId, after.GlobalCounterId));
        }

        var bReqs = filter.IsActive
            ? before.Requirements.Where(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter))
            : before.Requirements;
        var aReqs = filter.IsActive
            ? after.Requirements.Where(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter))
            : after.Requirements;
        var (addedReqs, removedReqs) = CountMultisetDelta(
            bReqs.Select(static r => HideoutReader.CanonicalElementText(r)),
            aReqs.Select(static r => HideoutReader.CanonicalElementText(r)));

        var bBonuses = filter.IsActive
            ? before.Bonuses.Where(b => BonusMatchesFilter(b, filter)).Select(b => ProjectBonusForFilter(b, filter))
            : before.Bonuses;
        var aBonuses = filter.IsActive
            ? after.Bonuses.Where(b => BonusMatchesFilter(b, filter)).Select(b => ProjectBonusForFilter(b, filter))
            : after.Bonuses;
        var (addedBonuses, removedBonuses) = CountMultisetDelta(
            bBonuses.Select(HideoutReader.FormatBonusSortKey),
            aBonuses.Select(HideoutReader.FormatBonusSortKey));

        var bImps = filter.IsActive
            ? before.Improvements.Where(i => ImprovementMatchesFilter(i, filter)).Select(i => ProjectImprovementForFilter(i, filter))
            : before.Improvements;
        var aImps = filter.IsActive
            ? after.Improvements.Where(i => ImprovementMatchesFilter(i, filter)).Select(i => ProjectImprovementForFilter(i, filter))
            : after.Improvements;
        var (addedImps, removedImps) = CountMultisetDelta(
            bImps.Select(HideoutReader.FormatImprovementSortKey),
            aImps.Select(HideoutReader.FormatImprovementSortKey));

        return new HideoutStageModification(
            StageKey: stageKey,
            ScalarChanges: scalars,
            AddedRequirementsCount: addedReqs,
            RemovedRequirementsCount: removedReqs,
            AddedBonusesCount: addedBonuses,
            RemovedBonusesCount: removedBonuses,
            AddedImprovementsCount: addedImps,
            RemovedImprovementsCount: removedImps);
    }

    private static (
        List<HideoutRecipeSummaryEntry> Added,
        List<HideoutRecipeSummaryEntry> Removed,
        List<HideoutRecipeModification> Modified) DiffRecipes(
        IReadOnlyDictionary<MongoId, HideoutRecipeEntry> before,
        IReadOnlyDictionary<MongoId, HideoutRecipeEntry> after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var ids = new SortedSet<MongoId>(before.Keys);
        foreach (var id in after.Keys)
        {
            ids.Add(id);
        }

        var added = new List<HideoutRecipeSummaryEntry>();
        var removed = new List<HideoutRecipeSummaryEntry>();
        var modified = new List<HideoutRecipeModification>();

        foreach (var id in ids)
        {
            var inB = before.TryGetValue(id, out var bRec);
            var inA = after.TryGetValue(id, out var aRec);

            if (!inB && inA)
            {
                if (!filter.IsActive || RecipeMatchesFilter(aRec!, filter))
                {
                    added.Add(ToRecipeSummary(aRec!, names));
                }
            }
            else if (inB && !inA)
            {
                if (!filter.IsActive || RecipeMatchesFilter(bRec!, filter))
                {
                    removed.Add(ToRecipeSummary(bRec!, names));
                }
            }
            else if (inB && inA)
            {
                if (filter.IsActive && !RecipeMatchesFilter(bRec!, filter) && !RecipeMatchesFilter(aRec!, filter))
                {
                    continue;
                }

                var mod = DiffSingleRecipe(bRec!, aRec!, filter, names);
                if (mod.HasChanges)
                {
                    modified.Add(mod);
                }
            }
        }

        return (added, removed, modified);
    }

    private static HideoutRecipeSummaryEntry ToRecipeSummary(HideoutRecipeEntry recipe, DiffNameResolver names) =>
        new(
            Id: recipe.Id,
            AreaType: recipe.AreaType,
            AreaDisplayName: names.GetHideoutAreaName(recipe.AreaType),
            EndProduct: recipe.EndProduct,
            EndProductDisplayName: names.GetItemName(recipe.EndProduct),
            Count: recipe.Count,
            ProductionTime: recipe.ProductionTime,
            Locked: recipe.Locked);

    private static HideoutRecipeModification DiffSingleRecipe(
        HideoutRecipeEntry before,
        HideoutRecipeEntry after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var scalars = new List<ScalarFieldChange>();
        var retainScalars = !filter.IsActive
            || filter.Contains(before.EndProduct)
            || filter.Contains(after.EndProduct);
        if (retainScalars)
        {
            if (before.AreaType != after.AreaType)
            {
                scalars.Add(new ScalarFieldChange(
                    "AreaType",
                    $"{names.GetHideoutAreaName(before.AreaType)} ({IntStr(before.AreaType)})",
                    $"{names.GetHideoutAreaName(after.AreaType)} ({IntStr(after.AreaType)})"));
            }

            if (before.EndProduct != after.EndProduct)
            {
                scalars.Add(new ScalarFieldChange(
                    "EndProduct",
                    $"{names.GetItemName(before.EndProduct)} ({before.EndProduct.Value})",
                    $"{names.GetItemName(after.EndProduct)} ({after.EndProduct.Value})"));
            }

            if (before.Count != after.Count)
            {
                scalars.Add(new ScalarFieldChange("Count", IntStr(before.Count), IntStr(after.Count)));
            }

            if (!NumericDiffMath.FloatsEqual(before.ProductionTime, after.ProductionTime))
            {
                scalars.Add(new ScalarFieldChange("ProductionTime", NumStr(before.ProductionTime), NumStr(after.ProductionTime)));
            }

            if (before.ProductionLimitCount != after.ProductionLimitCount)
            {
                scalars.Add(new ScalarFieldChange(
                    "ProductionLimitCount",
                    IntStr(before.ProductionLimitCount),
                    IntStr(after.ProductionLimitCount)));
            }

            if (before.Continuous != after.Continuous)
            {
                scalars.Add(new ScalarFieldChange("Continuous", BoolStr(before.Continuous), BoolStr(after.Continuous)));
            }

            if (before.Locked != after.Locked)
            {
                scalars.Add(new ScalarFieldChange("Locked", BoolStr(before.Locked), BoolStr(after.Locked)));
            }

            if (before.NeedFuelForAllProductionTime != after.NeedFuelForAllProductionTime)
            {
                scalars.Add(new ScalarFieldChange(
                    "NeedFuelForAllProductionTime",
                    BoolStr(before.NeedFuelForAllProductionTime),
                    BoolStr(after.NeedFuelForAllProductionTime)));
            }

            if (before.IsEncoded != after.IsEncoded)
            {
                scalars.Add(new ScalarFieldChange("IsEncoded", BoolStr(before.IsEncoded), BoolStr(after.IsEncoded)));
            }

            if (before.IsCodeProduction != after.IsCodeProduction)
            {
                scalars.Add(new ScalarFieldChange("IsCodeProduction", BoolStr(before.IsCodeProduction), BoolStr(after.IsCodeProduction)));
            }
        }

        var bReqs = filter.IsActive
            ? before.Requirements.Where(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter))
            : before.Requirements;
        var aReqs = filter.IsActive
            ? after.Requirements.Where(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter))
            : after.Requirements;
        var (addedReqs, removedReqs) = CountMultisetDelta(
            bReqs.Select(static r => HideoutReader.CanonicalElementText(r)),
            aReqs.Select(static r => HideoutReader.CanonicalElementText(r)));

        return new HideoutRecipeModification(
            Id: after.Id,
            AreaType: after.AreaType,
            AreaDisplayName: names.GetHideoutAreaName(after.AreaType),
            EndProduct: after.EndProduct,
            EndProductDisplayName: names.GetItemName(after.EndProduct),
            ScalarChanges: scalars,
            AddedRequirementsCount: addedReqs,
            RemovedRequirementsCount: removedReqs);
    }

    private static (
        List<HideoutScavRecipeSummaryEntry> Added,
        List<HideoutScavRecipeSummaryEntry> Removed,
        List<HideoutScavRecipeModification> Modified) DiffScavRecipes(
        IReadOnlyDictionary<MongoId, HideoutScavRecipeEntry> before,
        IReadOnlyDictionary<MongoId, HideoutScavRecipeEntry> after,
        TemplateSubtreeFilter filter)
    {
        var ids = new SortedSet<MongoId>(before.Keys);
        foreach (var id in after.Keys)
        {
            ids.Add(id);
        }

        var added = new List<HideoutScavRecipeSummaryEntry>();
        var removed = new List<HideoutScavRecipeSummaryEntry>();
        var modified = new List<HideoutScavRecipeModification>();

        foreach (var id in ids)
        {
            var inB = before.TryGetValue(id, out var bScav);
            var inA = after.TryGetValue(id, out var aScav);

            if (!inB && inA)
            {
                if (!filter.IsActive || ScavRecipeMatchesFilter(aScav!, filter))
                {
                    added.Add(new HideoutScavRecipeSummaryEntry(aScav!.Id, aScav.ProductionTime, aScav.EndProducts));
                }
            }
            else if (inB && !inA)
            {
                if (!filter.IsActive || ScavRecipeMatchesFilter(bScav!, filter))
                {
                    removed.Add(new HideoutScavRecipeSummaryEntry(bScav!.Id, bScav.ProductionTime, bScav.EndProducts));
                }
            }
            else if (inB && inA)
            {
                var bMatches = !filter.IsActive || ScavRecipeMatchesFilter(bScav!, filter);
                var aMatches = !filter.IsActive || ScavRecipeMatchesFilter(aScav!, filter);
                if (!bMatches && !aMatches)
                {
                    continue;
                }

                var scalars = new List<ScalarFieldChange>();
                if (bMatches && aMatches)
                {
                    if (!NumericDiffMath.FloatsEqual(bScav!.ProductionTime, aScav!.ProductionTime))
                    {
                        scalars.Add(new ScalarFieldChange("ProductionTime", NumStr(bScav.ProductionTime), NumStr(aScav.ProductionTime)));
                    }

                    var rarities = new SortedSet<string>(bScav.EndProducts.Keys, StringComparer.Ordinal);
                    foreach (var k in aScav.EndProducts.Keys)
                    {
                        rarities.Add(k);
                    }

                    foreach (var rarity in rarities)
                    {
                        var hasBRange = bScav.EndProducts.TryGetValue(rarity, out var bRange);
                        var hasARange = aScav.EndProducts.TryGetValue(rarity, out var aRange);
                        if (!hasBRange || !hasARange || bRange != aRange)
                        {
                            scalars.Add(new ScalarFieldChange(
                                $"EndProducts.{rarity}",
                                hasBRange ? $"{IntStr(bRange!.Min)}..{IntStr(bRange.Max)}" : null,
                                hasARange ? $"{IntStr(aRange!.Min)}..{IntStr(aRange.Max)}" : null));
                        }
                    }
                }

                var bReqs = filter.IsActive
                    ? bScav!.Requirements.Where(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter))
                    : bScav!.Requirements;
                var aReqs = filter.IsActive
                    ? aScav!.Requirements.Where(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter))
                    : aScav!.Requirements;
                var (addedReqs, removedReqs) = CountMultisetDelta(
                    bReqs.Select(static r => HideoutReader.CanonicalElementText(r)),
                    aReqs.Select(static r => HideoutReader.CanonicalElementText(r)));

                var mod = new HideoutScavRecipeModification(id, scalars, addedReqs, removedReqs);
                if (mod.HasChanges)
                {
                    modified.Add(mod);
                }
            }
        }

        return (added, removed, modified);
    }

    private static (
        List<HideoutCustomisationSummaryEntry> Added,
        List<HideoutCustomisationSummaryEntry> Removed,
        List<HideoutCustomisationModification> Modified) DiffCustomisations(
        IReadOnlyDictionary<MongoId, HideoutCustomisationEntry> beforeGlobals,
        IReadOnlyDictionary<MongoId, HideoutCustomisationEntry> afterGlobals,
        IReadOnlyDictionary<MongoId, HideoutCustomisationSlotEntry> beforeSlots,
        IReadOnlyDictionary<MongoId, HideoutCustomisationSlotEntry> afterSlots,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var added = new List<HideoutCustomisationSummaryEntry>();
        var removed = new List<HideoutCustomisationSummaryEntry>();
        var modified = new List<HideoutCustomisationModification>();

        var globalIds = new SortedSet<MongoId>(beforeGlobals.Keys);
        foreach (var id in afterGlobals.Keys)
        {
            globalIds.Add(id);
        }

        foreach (var id in globalIds)
        {
            var inB = beforeGlobals.TryGetValue(id, out var bG);
            var inA = afterGlobals.TryGetValue(id, out var aG);

            if (!inB && inA)
            {
                if (!filter.IsActive || CustomisationGlobalMatchesFilter(aG!, filter))
                {
                    added.Add(ToGlobalCustomisationSummary(aG!, names));
                }
            }
            else if (inB && !inA)
            {
                if (!filter.IsActive || CustomisationGlobalMatchesFilter(bG!, filter))
                {
                    removed.Add(ToGlobalCustomisationSummary(bG!, names));
                }
            }
            else if (inB && inA)
            {
                if (filter.IsActive
                    && !CustomisationGlobalMatchesFilter(bG!, filter)
                    && !CustomisationGlobalMatchesFilter(aG!, filter))
                {
                    continue;
                }

                var retainGlobalScalars = !filter.IsActive
                    || (bG!.ItemId is { } bItemId && filter.Contains(bItemId))
                    || (aG!.ItemId is { } aItemId && filter.Contains(aItemId));
                var scalars = new List<ScalarFieldChange>();
                if (retainGlobalScalars)
                {
                    if (!string.Equals(bG!.Type, aG!.Type, StringComparison.Ordinal))
                    {
                        scalars.Add(new ScalarFieldChange("Type", bG.Type, aG.Type));
                    }

                    if (!string.Equals(bG.SystemName, aG.SystemName, StringComparison.Ordinal))
                    {
                        scalars.Add(new ScalarFieldChange("SystemName", bG.SystemName, aG.SystemName));
                    }

                    if (bG.Index != aG.Index)
                    {
                        scalars.Add(new ScalarFieldChange("Index", IntStr(bG.Index), IntStr(aG.Index)));
                    }

                    if (bG.IsEnabled != aG.IsEnabled)
                    {
                        scalars.Add(new ScalarFieldChange("IsEnabled", BoolStr(bG.IsEnabled), BoolStr(aG.IsEnabled)));
                    }

                    if (bG.ItemId != aG.ItemId)
                    {
                        scalars.Add(new ScalarFieldChange(
                            "ItemId",
                            bG.ItemId is { } bi ? $"{names.GetItemName(bi)} ({bi.Value})" : null,
                            aG.ItemId is { } ai ? $"{names.GetItemName(ai)} ({ai.Value})" : null));
                    }
                }

                var bConds = filter.IsActive
                    ? bG!.Conditions.Where(c => ConfigsDiffEngine.ContainsAnyAllowedId(c, filter))
                    : bG!.Conditions;
                var aConds = filter.IsActive
                    ? aG!.Conditions.Where(c => ConfigsDiffEngine.ContainsAnyAllowedId(c, filter))
                    : aG!.Conditions;
                var (addedConds, removedConds) = CountMultisetDelta(
                    bConds.Select(static c => HideoutReader.CanonicalElementText(c)),
                    aConds.Select(static c => HideoutReader.CanonicalElementText(c)));

                var mod = new HideoutCustomisationModification(
                    Id: id,
                    Kind: "Global",
                    SystemName: aG.SystemName,
                    ItemDisplayName: aG.ItemId is { } iid ? names.GetItemName(iid) : null,
                    ScalarChanges: scalars,
                    AddedConditionsCount: addedConds,
                    RemovedConditionsCount: removedConds);

                if (mod.HasChanges)
                {
                    modified.Add(mod);
                }
            }
        }

        var slotIds = new SortedSet<MongoId>(beforeSlots.Keys);
        foreach (var id in afterSlots.Keys)
        {
            slotIds.Add(id);
        }

        foreach (var id in slotIds)
        {
            var inB = beforeSlots.TryGetValue(id, out var bS);
            var inA = afterSlots.TryGetValue(id, out var aS);

            if (!inB && inA)
            {
                if (!filter.IsActive || CustomisationSlotMatchesFilter(aS!, filter))
                {
                    added.Add(ToSlotCustomisationSummary(aS!, names));
                }
            }
            else if (inB && !inA)
            {
                if (!filter.IsActive || CustomisationSlotMatchesFilter(bS!, filter))
                {
                    removed.Add(ToSlotCustomisationSummary(bS!, names));
                }
            }
            else if (inB && inA)
            {
                if (filter.IsActive
                    && !CustomisationSlotMatchesFilter(bS!, filter)
                    && !CustomisationSlotMatchesFilter(aS!, filter))
                {
                    continue;
                }

                var scalars = new List<ScalarFieldChange>();
                if (!filter.IsActive)
                {
                    if (!string.Equals(bS!.Type, aS!.Type, StringComparison.Ordinal))
                    {
                        scalars.Add(new ScalarFieldChange("Type", bS.Type, aS.Type));
                    }

                    if (!string.Equals(bS.SystemName, aS.SystemName, StringComparison.Ordinal))
                    {
                        scalars.Add(new ScalarFieldChange("SystemName", bS.SystemName, aS.SystemName));
                    }

                    if (!string.Equals(bS.SlotId, aS.SlotId, StringComparison.Ordinal))
                    {
                        scalars.Add(new ScalarFieldChange("SlotId", bS.SlotId, aS.SlotId));
                    }

                    if (bS.AreaTypeId != aS.AreaTypeId)
                    {
                        scalars.Add(new ScalarFieldChange(
                            "AreaTypeId",
                            $"{names.GetHideoutAreaName(bS.AreaTypeId)} ({IntStr(bS.AreaTypeId)})",
                            $"{names.GetHideoutAreaName(aS.AreaTypeId)} ({IntStr(aS.AreaTypeId)})"));
                    }

                    if (bS.Index != aS.Index)
                    {
                        scalars.Add(new ScalarFieldChange("Index", IntStr(bS.Index), IntStr(aS.Index)));
                    }

                    if (bS.IsEnabled != aS.IsEnabled)
                    {
                        scalars.Add(new ScalarFieldChange("IsEnabled", BoolStr(bS.IsEnabled), BoolStr(aS.IsEnabled)));
                    }
                }

                var bConds = filter.IsActive
                    ? bS!.Conditions.Where(c => ConfigsDiffEngine.ContainsAnyAllowedId(c, filter))
                    : bS!.Conditions;
                var aConds = filter.IsActive
                    ? aS!.Conditions.Where(c => ConfigsDiffEngine.ContainsAnyAllowedId(c, filter))
                    : aS!.Conditions;
                var (addedConds, removedConds) = CountMultisetDelta(
                    bConds.Select(static c => HideoutReader.CanonicalElementText(c)),
                    aConds.Select(static c => HideoutReader.CanonicalElementText(c)));

                var mod = new HideoutCustomisationModification(
                    Id: id,
                    Kind: "Slot",
                    SystemName: aS.SystemName,
                    ItemDisplayName: null,
                    ScalarChanges: scalars,
                    AddedConditionsCount: addedConds,
                    RemovedConditionsCount: removedConds);

                if (mod.HasChanges)
                {
                    modified.Add(mod);
                }
            }
        }

        return (added, removed, modified);
    }

    private static HideoutCustomisationSummaryEntry ToGlobalCustomisationSummary(
        HideoutCustomisationEntry entry,
        DiffNameResolver names) =>
        new(
            Id: entry.Id,
            Kind: "Global",
            Type: entry.Type,
            SystemName: entry.SystemName,
            IsEnabled: entry.IsEnabled,
            ItemId: entry.ItemId,
            ItemDisplayName: entry.ItemId is { } iid ? names.GetItemName(iid) : null,
            AreaTypeId: null,
            AreaDisplayName: null);

    private static HideoutCustomisationSummaryEntry ToSlotCustomisationSummary(
        HideoutCustomisationSlotEntry entry,
        DiffNameResolver names) =>
        new(
            Id: entry.Id,
            Kind: "Slot",
            Type: entry.Type,
            SystemName: entry.SystemName,
            IsEnabled: entry.IsEnabled,
            ItemId: null,
            ItemDisplayName: null,
            AreaTypeId: entry.AreaTypeId,
            AreaDisplayName: names.GetHideoutAreaName(entry.AreaTypeId));

    private static bool AreaMatchesFilter(HideoutAreaEntry area, TemplateSubtreeFilter filter) =>
        area.Requirements.Any(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter))
        || area.Stages.Values.Any(s => StageMatchesFilter(s, filter));

    private static bool StageMatchesFilter(HideoutStage stage, TemplateSubtreeFilter filter) =>
        (stage.Container is { } cid && filter.Contains(cid))
        || stage.Requirements.Any(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter))
        || stage.Bonuses.Any(b => BonusMatchesFilter(b, filter))
        || stage.Improvements.Any(i => ImprovementMatchesFilter(i, filter));

    private static HideoutBonus ProjectBonusForFilter(HideoutBonus bonus, TemplateSubtreeFilter filter) =>
        bonus with
        {
            TemplateId = bonus.TemplateId is { } tid && filter.Contains(tid) ? tid : null,
            Filter = bonus.Filter.Count == 0
                ? []
                : bonus.Filter.Where(filter.Contains).Distinct().Order().ToArray(),
        };

    private static HideoutImprovement ProjectImprovementForFilter(HideoutImprovement imp, TemplateSubtreeFilter filter) =>
        new(
            ImprovementTime: 0,
            Requirements: HideoutReader.NormalizeCanonicalElementMultiset(
                imp.Requirements.Where(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter)),
                stripIdProperty: true),
            Bonuses: HideoutReader.SortBonuses(
                imp.Bonuses
                    .Where(b => BonusMatchesFilter(b, filter))
                    .Select(b => ProjectBonusForFilter(b, filter))));

    private static bool BonusMatchesFilter(HideoutBonus bonus, TemplateSubtreeFilter filter) =>
        (bonus.TemplateId is { } tid && filter.Contains(tid))
        || bonus.Filter.Any(filter.Contains);

    private static bool ImprovementMatchesFilter(HideoutImprovement imp, TemplateSubtreeFilter filter) =>
        imp.Requirements.Any(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter))
        || imp.Bonuses.Any(b => BonusMatchesFilter(b, filter));

    private static bool RecipeMatchesFilter(HideoutRecipeEntry recipe, TemplateSubtreeFilter filter) =>
        filter.Contains(recipe.EndProduct)
        || recipe.Requirements.Any(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter));

    private static bool ScavRecipeMatchesFilter(HideoutScavRecipeEntry scav, TemplateSubtreeFilter filter) =>
        scav.Requirements.Any(r => ConfigsDiffEngine.ContainsAnyAllowedId(r, filter));

    private static bool CustomisationGlobalMatchesFilter(HideoutCustomisationEntry entry, TemplateSubtreeFilter filter) =>
        (entry.ItemId is { } iid && filter.Contains(iid))
        || entry.Conditions.Any(c => ConfigsDiffEngine.ContainsAnyAllowedId(c, filter));

    private static bool CustomisationSlotMatchesFilter(HideoutCustomisationSlotEntry entry, TemplateSubtreeFilter filter) =>
        entry.Conditions.Any(c => ConfigsDiffEngine.ContainsAnyAllowedId(c, filter));

    internal static (int AddedCount, int RemovedCount) CountMultisetDelta(
        IEnumerable<string> beforeSignatures,
        IEnumerable<string> afterSignatures)
    {
        var bCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sig in beforeSignatures)
        {
            bCounts[sig] = bCounts.GetValueOrDefault(sig) + 1;
        }

        var aCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sig in afterSignatures)
        {
            aCounts[sig] = aCounts.GetValueOrDefault(sig) + 1;
        }

        var allKeys = new HashSet<string>(bCounts.Keys, StringComparer.Ordinal);
        allKeys.UnionWith(aCounts.Keys);

        var added = 0;
        var removed = 0;
        foreach (var key in allKeys)
        {
            var bCnt = bCounts.GetValueOrDefault(key);
            var aCnt = aCounts.GetValueOrDefault(key);
            var shared = Math.Min(bCnt, aCnt);
            removed += bCnt - shared;
            added += aCnt - shared;
        }

        return (added, removed);
    }

    private static string IntStr(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string NumStr(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static string BoolStr(bool value) => value ? "true" : "false";

    private sealed class StageKeyComparer : IComparer<string>
    {
        public static StageKeyComparer Instance { get; } = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            var xIsInt = int.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var xi);
            var yIsInt = int.TryParse(y, NumberStyles.Integer, CultureInfo.InvariantCulture, out var yi);

            if (xIsInt && yIsInt)
            {
                var numCmp = xi.CompareTo(yi);
                return numCmp != 0 ? numCmp : string.CompareOrdinal(x, y);
            }

            if (xIsInt != yIsInt)
            {
                return xIsInt ? -1 : 1;
            }

            return string.CompareOrdinal(x, y);
        }
    }
}
