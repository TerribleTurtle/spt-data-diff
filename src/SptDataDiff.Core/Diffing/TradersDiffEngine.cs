using System.Globalization;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

public static class TradersDiffEngine
{
    public static TradersDiffSection Diff(
        SptSnapshot before,
        SptSnapshot after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(names);

        var traderIds = new SortedSet<MongoId>(before.Traders.Keys);
        foreach (var tid in after.Traders.Keys)
        {
            traderIds.Add(tid);
        }

        var added = new List<TraderSummaryEntry>();
        var removed = new List<TraderSummaryEntry>();
        var modified = new List<TraderModification>();

        foreach (var tid in traderIds)
        {
            var inB = before.Traders.TryGetValue(tid, out var bTrader);
            var inA = after.Traders.TryGetValue(tid, out var aTrader);

            if (!inB && inA)
            {
                if (!filter.IsActive || TraderReferencesFilter(aTrader!, filter))
                {
                    added.Add(new TraderSummaryEntry(tid, names.GetTraderName(tid), aTrader!.Base.Currency));
                }

                continue;
            }

            if (inB && !inA)
            {
                if (!filter.IsActive || TraderReferencesFilter(bTrader!, filter))
                {
                    removed.Add(new TraderSummaryEntry(tid, names.GetTraderName(tid), bTrader!.Base.Currency));
                }

                continue;
            }

            var mod = DiffSingleTrader(bTrader!, aTrader!, filter, names);
            if (mod.HasChanges)
            {
                modified.Add(mod);
            }
        }

        return new TradersDiffSection(added, removed, modified);
    }

    private static TraderModification DiffSingleTrader(
        TraderEntry before,
        TraderEntry after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var baseDiff = DiffBase(before.Base, after.Base, filter);
        var offersDiff = DiffOffers(before.Offers, after.Offers, filter, names);
        var suitsDiff = DiffSuits(before.Suits, after.Suits, filter, names);
        var servicesDiff = DiffServices(before.Services, after.Services, filter);

        return new TraderModification(
            Id: after.Id,
            DisplayName: names.GetTraderName(after.Id),
            Base: baseDiff.HasChanges ? baseDiff : null,
            Offers: offersDiff.HasChanges ? offersDiff : null,
            Suits: suitsDiff.HasChanges ? suitsDiff : null,
            Services: servicesDiff.HasChanges ? servicesDiff : null);
    }

    private static TraderBaseDiff DiffBase(
        TraderBaseInfo before,
        TraderBaseInfo after,
        TemplateSubtreeFilter filter)
    {
        var scalars = new List<ScalarFieldChange>();
        var loyaltyChanges = new List<ScalarFieldChange>();
        var insuranceChanges = new List<ScalarFieldChange>();
        var repairChanges = new List<ScalarFieldChange>();

        if (!filter.IsActive)
        {
            if (!string.Equals(before.Nickname, after.Nickname, StringComparison.Ordinal))
            {
                scalars.Add(new ScalarFieldChange("Nickname", before.Nickname, after.Nickname));
            }

            if (!string.Equals(before.Currency, after.Currency, StringComparison.Ordinal))
            {
                scalars.Add(new ScalarFieldChange("Currency", before.Currency, after.Currency));
            }

            if (before.AvailableInRaid != after.AvailableInRaid)
            {
                scalars.Add(new ScalarFieldChange("AvailableInRaid", FormatBool(before.AvailableInRaid), FormatBool(after.AvailableInRaid)));
            }

            if (before.IsAvailableInPvE != after.IsAvailableInPvE)
            {
                scalars.Add(new ScalarFieldChange("IsAvailableInPvE", FormatBool(before.IsAvailableInPvE), FormatBool(after.IsAvailableInPvE)));
            }

            if (before.UnlockedByDefault != after.UnlockedByDefault)
            {
                scalars.Add(new ScalarFieldChange("UnlockedByDefault", FormatBool(before.UnlockedByDefault), FormatBool(after.UnlockedByDefault)));
            }

            DiffLoyaltyLevels(before.LoyaltyLevels, after.LoyaltyLevels, loyaltyChanges);
            DiffInsuranceScalars(before.Insurance, after.Insurance, insuranceChanges);
            DiffRepairScalars(before.Repair, after.Repair, repairChanges);
        }

        var buyCat = LocationsDiffEngine.DiffMongoIdSets(before.ItemsBuy.Category, after.ItemsBuy.Category, filter);
        var buyIds = LocationsDiffEngine.DiffMongoIdSets(before.ItemsBuy.IdList, after.ItemsBuy.IdList, filter);
        var prohibCat = LocationsDiffEngine.DiffMongoIdSets(before.ItemsBuyProhibited.Category, after.ItemsBuyProhibited.Category, filter);
        var prohibIds = LocationsDiffEngine.DiffMongoIdSets(before.ItemsBuyProhibited.IdList, after.ItemsBuyProhibited.IdList, filter);

        var insExcludedCat = LocationsDiffEngine.DiffMongoIdSets(
            before.Insurance?.ExcludedCategory ?? [],
            after.Insurance?.ExcludedCategory ?? [],
            filter);

        var repExcludedCat = LocationsDiffEngine.DiffMongoIdSets(
            before.Repair?.ExcludedCategory ?? [],
            after.Repair?.ExcludedCategory ?? [],
            filter);

        var repExcludedIds = LocationsDiffEngine.DiffMongoIdSets(
            before.Repair?.ExcludedIdList ?? [],
            after.Repair?.ExcludedIdList ?? [],
            filter);

        return new TraderBaseDiff(
            ScalarChanges: scalars,
            ItemsBuyCategory: buyCat,
            ItemsBuyIdList: buyIds,
            ItemsBuyProhibitedCategory: prohibCat,
            ItemsBuyProhibitedIdList: prohibIds,
            LoyaltyChanges: loyaltyChanges,
            InsuranceChanges: insuranceChanges,
            InsuranceExcludedCategory: insExcludedCat,
            RepairChanges: repairChanges,
            RepairExcludedCategory: repExcludedCat,
            RepairExcludedIdList: repExcludedIds);
    }

    private static void DiffLoyaltyLevels(
        IReadOnlyList<TraderLoyaltyLevel> before,
        IReadOnlyList<TraderLoyaltyLevel> after,
        List<ScalarFieldChange> changes)
    {
        if (before.Count != after.Count)
        {
            changes.Add(new ScalarFieldChange(
                "LoyaltyLevels.Count",
                before.Count.ToString(CultureInfo.InvariantCulture),
                after.Count.ToString(CultureInfo.InvariantCulture)));
        }

        var min = Math.Min(before.Count, after.Count);
        for (var i = 0; i < min; i++)
        {
            var b = before[i];
            var a = after[i];
            var prefix = $"LL{i + 1}";
            if (b.MinLevel != a.MinLevel)
            {
                changes.Add(new ScalarFieldChange($"{prefix}.MinLevel", FmtInt(b.MinLevel), FmtInt(a.MinLevel)));
            }

            if (!NumericDiffMath.FloatsEqual(b.MinSalesSum, a.MinSalesSum))
            {
                changes.Add(new ScalarFieldChange($"{prefix}.MinSalesSum", FmtDbl(b.MinSalesSum), FmtDbl(a.MinSalesSum)));
            }

            if (!NumericDiffMath.FloatsEqual(b.MinStanding, a.MinStanding))
            {
                changes.Add(new ScalarFieldChange($"{prefix}.MinStanding", FmtDbl(b.MinStanding), FmtDbl(a.MinStanding)));
            }

            if (!NumericDiffMath.FloatsEqual(b.BuyPriceCoef, a.BuyPriceCoef))
            {
                changes.Add(new ScalarFieldChange($"{prefix}.BuyPriceCoef", FmtDbl(b.BuyPriceCoef), FmtDbl(a.BuyPriceCoef)));
            }

            if (!NumericDiffMath.FloatsEqual(b.ExchangePriceCoef, a.ExchangePriceCoef))
            {
                changes.Add(new ScalarFieldChange($"{prefix}.ExchangePriceCoef", FmtDbl(b.ExchangePriceCoef), FmtDbl(a.ExchangePriceCoef)));
            }

            if (!NumericDiffMath.FloatsEqual(b.HealPriceCoef, a.HealPriceCoef))
            {
                changes.Add(new ScalarFieldChange($"{prefix}.HealPriceCoef", FmtDbl(b.HealPriceCoef), FmtDbl(a.HealPriceCoef)));
            }

            if (!NumericDiffMath.FloatsEqual(b.InsurancePriceCoef, a.InsurancePriceCoef))
            {
                changes.Add(new ScalarFieldChange($"{prefix}.InsurancePriceCoef", FmtDbl(b.InsurancePriceCoef), FmtDbl(a.InsurancePriceCoef)));
            }

            if (!NumericDiffMath.FloatsEqual(b.RepairPriceCoef, a.RepairPriceCoef))
            {
                changes.Add(new ScalarFieldChange($"{prefix}.RepairPriceCoef", FmtDbl(b.RepairPriceCoef), FmtDbl(a.RepairPriceCoef)));
            }
        }
    }

    private static void DiffInsuranceScalars(
        TraderInsuranceInfo? before,
        TraderInsuranceInfo? after,
        List<ScalarFieldChange> changes)
    {
        if (before is null && after is null)
        {
            return;
        }

        if (before is null || after is null)
        {
            changes.Add(new ScalarFieldChange("Insurance", before is null ? "null" : "configured", after is null ? "null" : "configured"));
            return;
        }

        if (before.Availability != after.Availability)
        {
            changes.Add(new ScalarFieldChange("Insurance.Availability", FormatBool(before.Availability), FormatBool(after.Availability)));
        }

        if (before.MinPayment != after.MinPayment)
        {
            changes.Add(new ScalarFieldChange("Insurance.MinPayment", FmtInt(before.MinPayment), FmtInt(after.MinPayment)));
        }

        if (before.MinReturnHour != after.MinReturnHour)
        {
            changes.Add(new ScalarFieldChange("Insurance.MinReturnHour", FmtInt(before.MinReturnHour), FmtInt(after.MinReturnHour)));
        }

        if (before.MaxReturnHour != after.MaxReturnHour)
        {
            changes.Add(new ScalarFieldChange("Insurance.MaxReturnHour", FmtInt(before.MaxReturnHour), FmtInt(after.MaxReturnHour)));
        }

        if (before.MaxStorageTime != after.MaxStorageTime)
        {
            changes.Add(new ScalarFieldChange("Insurance.MaxStorageTime", FmtInt(before.MaxStorageTime), FmtInt(after.MaxStorageTime)));
        }
    }

    private static void DiffRepairScalars(
        TraderRepairInfo? before,
        TraderRepairInfo? after,
        List<ScalarFieldChange> changes)
    {
        if (before is null && after is null)
        {
            return;
        }

        if (before is null || after is null)
        {
            changes.Add(new ScalarFieldChange("Repair", before is null ? "null" : "configured", after is null ? "null" : "configured"));
            return;
        }

        if (before.Availability != after.Availability)
        {
            changes.Add(new ScalarFieldChange("Repair.Availability", FormatBool(before.Availability), FormatBool(after.Availability)));
        }

        if (!string.Equals(before.Currency, after.Currency, StringComparison.Ordinal))
        {
            changes.Add(new ScalarFieldChange("Repair.Currency", before.Currency, after.Currency));
        }

        if (!NumericDiffMath.FloatsEqual(before.CurrencyCoefficient, after.CurrencyCoefficient))
        {
            changes.Add(new ScalarFieldChange("Repair.CurrencyCoefficient", FmtDbl(before.CurrencyCoefficient), FmtDbl(after.CurrencyCoefficient)));
        }

        if (!NumericDiffMath.FloatsEqual(before.Quality, after.Quality))
        {
            changes.Add(new ScalarFieldChange("Repair.Quality", FmtDbl(before.Quality), FmtDbl(after.Quality)));
        }

        if (before.PriceRate != after.PriceRate)
        {
            changes.Add(new ScalarFieldChange("Repair.PriceRate", FmtInt(before.PriceRate), FmtInt(after.PriceRate)));
        }
    }

    private static TraderOffersDiff DiffOffers(
        IReadOnlyList<TraderOffer> beforeOffers,
        IReadOnlyList<TraderOffer> afterOffers,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var bFiltered = FilterOffers(beforeOffers, filter);
        var aFiltered = FilterOffers(afterOffers, filter);

        var distinct = new List<TraderOffer>();
        var bCounts = CountOfferMultiset(bFiltered, distinct);
        var aCounts = CountOfferMultiset(aFiltered, distinct);

        distinct.Sort(TraderOfferComparer.Instance);

        var added = new List<TraderOfferCountDelta>();
        var removed = new List<TraderOfferCountDelta>();
        var onlyBefore = new List<(TraderOffer Offer, int Count)>();
        var onlyAfter = new List<(TraderOffer Offer, int Count)>();

        foreach (var offer in distinct)
        {
            var bCnt = GetOfferCount(bCounts, offer);
            var aCnt = GetOfferCount(aCounts, offer);
            if (bCnt == aCnt)
            {
                continue;
            }

            if (bCnt > 0 && aCnt > 0)
            {
                if (aCnt > bCnt)
                {
                    added.Add(new TraderOfferCountDelta(offer, names.GetItemName(offer.RootTpl), bCnt, aCnt));
                }
                else
                {
                    removed.Add(new TraderOfferCountDelta(offer, names.GetItemName(offer.RootTpl), bCnt, aCnt));
                }
            }
            else if (bCnt > 0)
            {
                onlyBefore.Add((offer, bCnt));
            }
            else
            {
                onlyAfter.Add((offer, aCnt));
            }
        }

        // Pair unambiguous 1-to-1 offer modifications sharing RootTpl (preferring matching LoyaltyLevel first)
        var pairedBefore = new bool[onlyBefore.Count];
        var pairedAfter = new bool[onlyAfter.Count];
        var modified = new List<TraderOfferModification>();

        PairOffers(onlyBefore, onlyAfter, pairedBefore, pairedAfter, modified, names, requireSameLoyalty: true);
        PairOffers(onlyBefore, onlyAfter, pairedBefore, pairedAfter, modified, names, requireSameLoyalty: false);

        for (var bi = 0; bi < onlyBefore.Count; bi++)
        {
            if (!pairedBefore[bi])
            {
                var o = onlyBefore[bi];
                removed.Add(new TraderOfferCountDelta(o.Offer, names.GetItemName(o.Offer.RootTpl), o.Count, 0));
            }
        }

        for (var ai = 0; ai < onlyAfter.Count; ai++)
        {
            if (!pairedAfter[ai])
            {
                var o = onlyAfter[ai];
                added.Add(new TraderOfferCountDelta(o.Offer, names.GetItemName(o.Offer.RootTpl), 0, o.Count));
            }
        }

        return new TraderOffersDiff(added, removed, modified);
    }

    private static void PairOffers(
        List<(TraderOffer Offer, int Count)> onlyBefore,
        List<(TraderOffer Offer, int Count)> onlyAfter,
        bool[] pairedBefore,
        bool[] pairedAfter,
        List<TraderOfferModification> modified,
        DiffNameResolver names,
        bool requireSameLoyalty)
    {
        var beforeByKey = new SortedDictionary<(MongoId RootTpl, int Loyalty), List<int>>();
        for (var bi = 0; bi < onlyBefore.Count; bi++)
        {
            if (pairedBefore[bi])
            {
                continue;
            }

            var offer = onlyBefore[bi].Offer;
            var key = (offer.RootTpl, requireSameLoyalty ? offer.LoyaltyLevel : 0);
            if (!beforeByKey.TryGetValue(key, out var list))
            {
                list = [];
                beforeByKey[key] = list;
            }

            list.Add(bi);
        }

        var afterByKey = new Dictionary<(MongoId RootTpl, int Loyalty), List<int>>();
        for (var ai = 0; ai < onlyAfter.Count; ai++)
        {
            if (pairedAfter[ai])
            {
                continue;
            }

            var offer = onlyAfter[ai].Offer;
            var key = (offer.RootTpl, requireSameLoyalty ? offer.LoyaltyLevel : 0);
            if (!afterByKey.TryGetValue(key, out var list))
            {
                list = [];
                afterByKey[key] = list;
            }

            list.Add(ai);
        }

        foreach (var (key, bIndices) in beforeByKey)
        {
            if (bIndices.Count != 1
                || !afterByKey.TryGetValue(key, out var aIndices)
                || aIndices.Count != 1)
            {
                continue;
            }

            var bi = bIndices[0];
            var ai = aIndices[0];
            if (onlyBefore[bi].Count != 1 || onlyAfter[ai].Count != 1)
            {
                continue;
            }

            pairedBefore[bi] = true;
            pairedAfter[ai] = true;
            var bOffer = onlyBefore[bi].Offer;
            modified.Add(new TraderOfferModification(
                bOffer.RootTpl,
                names.GetItemName(bOffer.RootTpl),
                bOffer,
                onlyAfter[ai].Offer));
        }
    }

    private static List<(TraderOffer Offer, int Count)> CountOfferMultiset(
        List<TraderOffer> offers,
        List<TraderOffer> distinctAccumulator)
    {
        var counts = new List<(TraderOffer Offer, int Count)>();
        foreach (var rawOffer in offers)
        {
            var offer = CanonicalizeOffer(rawOffer);
            var idx = counts.FindIndex(x => OffersSemanticallyEqual(x.Offer, offer));
            if (idx >= 0)
            {
                counts[idx] = (counts[idx].Offer, counts[idx].Count + 1);
            }
            else
            {
                counts.Add((offer, 1));
                if (!distinctAccumulator.Any(d => OffersSemanticallyEqual(d, offer)))
                {
                    distinctAccumulator.Add(offer);
                }
            }
        }

        return counts;
    }

    private static int GetOfferCount(List<(TraderOffer Offer, int Count)> counts, TraderOffer target)
    {
        foreach (var (offer, cnt) in counts)
        {
            if (OffersSemanticallyEqual(offer, target))
            {
                return cnt;
            }
        }

        return 0;
    }

    private static TraderOffer CanonicalizeOffer(TraderOffer offer)
    {
        var sortedGroups = offer.BarterGroups
            .Select(static grp => (IReadOnlyList<TraderBarterRequirement>)grp
                .OrderBy(static r => r, Comparer<TraderBarterRequirement>.Create(TraderOfferComparer.CompareBarterRequirement))
                .ToArray())
            .OrderBy(static g => g, Comparer<IReadOnlyList<TraderBarterRequirement>>.Create(TraderOfferComparer.CompareBarterGroup))
            .ToArray();

        var sortedUnlocks = offer.QuestUnlocks
            .OrderBy(static u => u, Comparer<TraderQuestUnlock>.Create(TraderOfferComparer.CompareQuestUnlock))
            .ToArray();

        return offer with
        {
            BarterGroups = sortedGroups,
            QuestUnlocks = sortedUnlocks,
        };
    }

    private static bool OffersSemanticallyEqual(TraderOffer a, TraderOffer b)
    {
        if (a.RootTpl != b.RootTpl
            || a.LoyaltyLevel != b.LoyaltyLevel
            || !OfferUpdsEqual(a.Upd, b.Upd)
            || a.Children.Count != b.Children.Count
            || a.BarterGroups.Count != b.BarterGroups.Count
            || !a.QuestUnlocks.SequenceEqual(b.QuestUnlocks))
        {
            return false;
        }

        for (var i = 0; i < a.Children.Count; i++)
        {
            if (a.Children[i] != b.Children[i])
            {
                return false;
            }
        }

        for (var gi = 0; gi < a.BarterGroups.Count; gi++)
        {
            var gA = a.BarterGroups[gi];
            var gB = b.BarterGroups[gi];
            if (gA.Count != gB.Count)
            {
                return false;
            }

            for (var ri = 0; ri < gA.Count; ri++)
            {
                var rA = gA[ri];
                var rB = gB[ri];
                if (rA.Tpl != rB.Tpl
                    || !NumericDiffMath.FloatsEqual(rA.Count, rB.Count)
                    || rA.Level != rB.Level
                    || !string.Equals(rA.Side, rB.Side, StringComparison.Ordinal)
                    || rA.OnlyFunctional != rB.OnlyFunctional)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool OfferUpdsEqual(TraderOfferUpd a, TraderOfferUpd b) =>
        a.BuyRestrictionMax == b.BuyRestrictionMax
        && a.StackObjectsCount == b.StackObjectsCount
        && a.UnlimitedCount == b.UnlimitedCount
        && NumericDiffMath.NullableFloatsEqual(a.RepairableDurability, b.RepairableDurability)
        && NumericDiffMath.NullableFloatsEqual(a.RepairableMaxDurability, b.RepairableMaxDurability)
        && string.Equals(a.FireMode, b.FireMode, StringComparison.Ordinal)
        && a.Folded == b.Folded;

    private static TraderSuitsDiff DiffSuits(
        IReadOnlyList<TraderSuit> beforeSuits,
        IReadOnlyList<TraderSuit> afterSuits,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var bFiltered = FilterSuits(beforeSuits, filter);
        var aFiltered = FilterSuits(afterSuits, filter);

        var bByKey = IndexSuits(bFiltered);
        var aByKey = IndexSuits(aFiltered);

        var keys = new SortedSet<string>(bByKey.Keys, StringComparer.Ordinal);
        foreach (var k in aByKey.Keys)
        {
            keys.Add(k);
        }

        var added = new List<TraderSuitEntry>();
        var removed = new List<TraderSuitEntry>();
        var modified = new List<TraderSuitModification>();

        foreach (var key in keys)
        {
            var inB = bByKey.TryGetValue(key, out var bSuit);
            var inA = aByKey.TryGetValue(key, out var aSuit);

            if (!inB && inA)
            {
                added.Add(new TraderSuitEntry(aSuit!, names.GetSuitName(aSuit!.SuiteId)));
            }
            else if (inB && !inA)
            {
                removed.Add(new TraderSuitEntry(bSuit!, names.GetSuitName(bSuit!.SuiteId)));
            }
            else if (inB && inA && !SuitsSemanticallyEqual(bSuit!, aSuit!))
            {
                modified.Add(new TraderSuitModification(aSuit!.SuiteId, names.GetSuitName(aSuit.SuiteId), bSuit!, aSuit));
            }
        }

        return new TraderSuitsDiff(added, removed, modified);
    }

    private static SortedDictionary<string, TraderSuit> IndexSuits(List<TraderSuit> suits)
    {
        var dict = new SortedDictionary<string, TraderSuit>(StringComparer.Ordinal);
        foreach (var s in suits)
        {
            var key = $"{s.SuiteId.Value}|{s.Id}";
            dict[key] = s;
        }

        return dict;
    }

    private static bool SuitsSemanticallyEqual(TraderSuit a, TraderSuit b)
    {
        if (a.SuiteId != b.SuiteId
            || a.IsActive != b.IsActive
            || a.IsHiddenInPvE != b.IsHiddenInPvE
            || a.ExternalObtain != b.ExternalObtain
            || a.InternalObtain != b.InternalObtain)
        {
            return false;
        }

        var rA = a.Requirements;
        var rB = b.Requirements;
        if (rA.LoyaltyLevel != rB.LoyaltyLevel
            || rA.ProfileLevel != rB.ProfileLevel
            || !NumericDiffMath.FloatsEqual(rA.Standing, rB.Standing)
            || rA.RequiredTid != rB.RequiredTid
            || rA.PrestigeLevel != rB.PrestigeLevel
            || !rA.QuestRequirements.SequenceEqual(rB.QuestRequirements)
            || !rA.AchievementRequirements.SequenceEqual(rB.AchievementRequirements)
            || rA.ItemRequirements.Count != rB.ItemRequirements.Count
            || rA.SkillRequirements.Count != rB.SkillRequirements.Count)
        {
            return false;
        }

        for (var i = 0; i < rA.ItemRequirements.Count; i++)
        {
            var iA = rA.ItemRequirements[i];
            var iB = rB.ItemRequirements[i];
            if (iA.Tpl != iB.Tpl
                || !NumericDiffMath.FloatsEqual(iA.Count, iB.Count)
                || iA.OnlyFunctional != iB.OnlyFunctional)
            {
                return false;
            }
        }

        for (var i = 0; i < rA.SkillRequirements.Count; i++)
        {
            if (!JsonElementDiffer.DeepEqualsNumericAware(rA.SkillRequirements[i], rB.SkillRequirements[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static TraderServicesDiff DiffServices(
        IReadOnlyList<TraderService> beforeServices,
        IReadOnlyList<TraderService> afterServices,
        TemplateSubtreeFilter filter)
    {
        var bFiltered = FilterServices(beforeServices, filter);
        var aFiltered = FilterServices(afterServices, filter);

        var bMap = new SortedDictionary<string, TraderService>(StringComparer.Ordinal);
        foreach (var s in bFiltered)
        {
            bMap[s.ServiceType] = s;
        }

        var aMap = new SortedDictionary<string, TraderService>(StringComparer.Ordinal);
        foreach (var s in aFiltered)
        {
            aMap[s.ServiceType] = s;
        }

        var types = new SortedSet<string>(bMap.Keys, StringComparer.Ordinal);
        foreach (var t in aMap.Keys)
        {
            types.Add(t);
        }

        var added = new List<TraderService>();
        var removed = new List<TraderService>();
        var modified = new List<TraderServiceModification>();

        foreach (var serviceType in types)
        {
            var inB = bMap.TryGetValue(serviceType, out var bSvc);
            var inA = aMap.TryGetValue(serviceType, out var aSvc);

            if (!inB && inA)
            {
                added.Add(aSvc!);
            }
            else if (inB && !inA)
            {
                removed.Add(bSvc!);
            }
            else if (inB && inA && !ServicesSemanticallyEqual(bSvc!, aSvc!))
            {
                modified.Add(new TraderServiceModification(serviceType, bSvc!, aSvc!));
            }
        }

        return new TraderServicesDiff(added, removed, modified);
    }

    private static bool ServicesSemanticallyEqual(TraderService a, TraderService b)
    {
        if (!string.Equals(a.ServiceType, b.ServiceType, StringComparison.Ordinal)
            || a.ItemsToPay.Count != b.ItemsToPay.Count
            || !a.ItemsToReceive.SequenceEqual(b.ItemsToReceive)
            || !JsonElementDiffer.DeepEqualsNumericAware(a.Requirements, b.Requirements))
        {
            return false;
        }

        foreach (var (itemId, costA) in a.ItemsToPay)
        {
            if (!b.ItemsToPay.TryGetValue(itemId, out var costB)
                || !NumericDiffMath.FloatsEqual(costA, costB))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TraderReferencesFilter(TraderEntry trader, TemplateSubtreeFilter filter) =>
        trader.Base.ItemsBuy.Category.Any(filter.Contains)
        || trader.Base.ItemsBuy.IdList.Any(filter.Contains)
        || trader.Base.ItemsBuyProhibited.Category.Any(filter.Contains)
        || trader.Base.ItemsBuyProhibited.IdList.Any(filter.Contains)
        || (trader.Base.Insurance?.ExcludedCategory.Any(filter.Contains) ?? false)
        || (trader.Base.Repair?.ExcludedCategory.Any(filter.Contains) ?? false)
        || (trader.Base.Repair?.ExcludedIdList.Any(filter.Contains) ?? false)
        || FilterOffers(trader.Offers, filter).Count > 0
        || FilterSuits(trader.Suits, filter).Count > 0
        || FilterServices(trader.Services, filter).Count > 0;

    private static List<TraderOffer> FilterOffers(IReadOnlyList<TraderOffer> offers, TemplateSubtreeFilter filter)
    {
        if (!filter.IsActive)
        {
            return [.. offers];
        }

        var result = new List<TraderOffer>();
        foreach (var offer in offers)
        {
            if (OfferMatchesFilter(offer, filter))
            {
                result.Add(offer);
            }
        }

        return result;
    }

    private static bool OfferMatchesFilter(TraderOffer offer, TemplateSubtreeFilter filter)
    {
        if (filter.Contains(offer.RootTpl))
        {
            return true;
        }

        foreach (var child in offer.Children)
        {
            if (filter.Contains(child.Tpl))
            {
                return true;
            }
        }

        foreach (var group in offer.BarterGroups)
        {
            foreach (var req in group)
            {
                if (filter.Contains(req.Tpl))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static List<TraderSuit> FilterSuits(IReadOnlyList<TraderSuit> suits, TemplateSubtreeFilter filter)
    {
        if (!filter.IsActive)
        {
            return [.. suits];
        }

        var result = new List<TraderSuit>();
        foreach (var suit in suits)
        {
            if (filter.Contains(suit.SuiteId) || suit.Requirements.ItemRequirements.Any(r => filter.Contains(r.Tpl)))
            {
                result.Add(suit);
            }
        }

        return result;
    }

    private static List<TraderService> FilterServices(IReadOnlyList<TraderService> services, TemplateSubtreeFilter filter)
    {
        if (!filter.IsActive)
        {
            return [.. services];
        }

        var result = new List<TraderService>();
        foreach (var svc in services)
        {
            if (svc.ItemsToPay.Keys.Any(filter.Contains)
                || svc.ItemsToReceive.Any(filter.Contains)
                || ConfigsDiffEngine.ContainsAnyAllowedId(svc.Requirements, filter))
            {
                result.Add(svc);
            }
        }

        return result;
    }

    private static string FormatBool(bool value) => value ? "true" : "false";

    private static string FmtInt(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FmtDbl(double value) => value.ToString("G", CultureInfo.InvariantCulture);
}
