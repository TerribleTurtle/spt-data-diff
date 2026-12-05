using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

public static class EconomyDiffEngine
{
    public static EconomyDiffSection Diff(
        SptSnapshot before,
        SptSnapshot after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names,
        DiffOptions options)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(options);

        var bEcon = before.Economy;
        var aEcon = after.Economy;

        // Collect direct handbook categories referenced by sliced items when --parent is active
        HashSet<MongoId>? relevantCategoryIds = null;
        if (filter.IsActive)
        {
            relevantCategoryIds = [];
            foreach (var (itemId, hbItem) in bEcon.HandbookItems)
            {
                if (filter.Contains(itemId))
                {
                    relevantCategoryIds.Add(hbItem.ParentId);
                }
            }

            foreach (var (itemId, hbItem) in aEcon.HandbookItems)
            {
                if (filter.Contains(itemId))
                {
                    relevantCategoryIds.Add(hbItem.ParentId);
                }
            }
        }

        // 1. HandbookCategories
        var catIds = new SortedSet<MongoId>(bEcon.HandbookCategories.Keys);
        foreach (var id in aEcon.HandbookCategories.Keys)
        {
            catIds.Add(id);
        }

        var addedCats = new List<HandbookCategoryEntry>();
        var removedCats = new List<HandbookCategoryEntry>();
        var modifiedCats = new List<HandbookCategoryModification>();

        foreach (var catId in catIds)
        {
            if (filter.IsActive && !filter.Contains(catId) && !relevantCategoryIds!.Contains(catId))
            {
                continue;
            }

            var inB = bEcon.HandbookCategories.TryGetValue(catId, out var bCat);
            var inA = aEcon.HandbookCategories.TryGetValue(catId, out var aCat);

            if (!inB && inA)
            {
                addedCats.Add(ToCategoryEntry(aCat!, names));
            }
            else if (inB && !inA)
            {
                removedCats.Add(ToCategoryEntry(bCat!, names));
            }
            else if (inB && inA && bCat!.ParentId != aCat!.ParentId)
            {
                modifiedCats.Add(new HandbookCategoryModification(
                    Id: catId,
                    DisplayName: names.GetHandbookCategoryName(catId),
                    BeforeParentId: bCat.ParentId,
                    BeforeParentDisplayName: bCat.ParentId is { } bp ? names.GetHandbookCategoryName(bp) : null,
                    AfterParentId: aCat.ParentId,
                    AfterParentDisplayName: aCat.ParentId is { } ap ? names.GetHandbookCategoryName(ap) : null));
            }
        }

        // 2. HandbookItems
        var hbItemIds = new SortedSet<MongoId>(bEcon.HandbookItems.Keys);
        foreach (var id in aEcon.HandbookItems.Keys)
        {
            hbItemIds.Add(id);
        }

        var addedHbItems = new List<HandbookItemEntry>();
        var removedHbItems = new List<HandbookItemEntry>();
        var modifiedHbItems = new List<HandbookItemModification>();

        foreach (var itemId in hbItemIds)
        {
            if (!filter.Contains(itemId))
            {
                continue;
            }

            var inB = bEcon.HandbookItems.TryGetValue(itemId, out var bItem);
            var inA = aEcon.HandbookItems.TryGetValue(itemId, out var aItem);

            if (!inB && inA)
            {
                addedHbItems.Add(ToHandbookItemEntry(aItem!, names));
            }
            else if (inB && !inA)
            {
                removedHbItems.Add(ToHandbookItemEntry(bItem!, names));
            }
            else if (inB && inA)
            {
                HandbookCategoryModification? categoryMove = null;
                if (bItem!.ParentId != aItem!.ParentId)
                {
                    categoryMove = new HandbookCategoryModification(
                        Id: itemId,
                        DisplayName: names.GetItemName(itemId),
                        BeforeParentId: bItem.ParentId,
                        BeforeParentDisplayName: names.GetHandbookCategoryName(bItem.ParentId),
                        AfterParentId: aItem.ParentId,
                        AfterParentDisplayName: names.GetHandbookCategoryName(aItem.ParentId));
                }

                PriceDelta? priceChange = null;
                if (NumericDiffMath.IsSignificantPriceDelta(
                    bItem.Price,
                    aItem.Price,
                    options.MinPricePct,
                    options.MinPriceRub))
                {
                    priceChange = CreatePriceDelta(bItem.Price, aItem.Price);
                }

                if (categoryMove is not null || priceChange is not null)
                {
                    modifiedHbItems.Add(new HandbookItemModification(
                        Id: itemId,
                        DisplayName: names.GetItemName(itemId),
                        CategoryMove: categoryMove,
                        PriceChange: priceChange));
                }
            }
        }

        // 3. FleaPrices
        var fleaIds = new SortedSet<MongoId>(bEcon.FleaPrices.Keys);
        foreach (var id in aEcon.FleaPrices.Keys)
        {
            fleaIds.Add(id);
        }

        var addedFlea = new List<FleaPriceEntry>();
        var removedFlea = new List<FleaPriceEntry>();
        var modifiedFlea = new List<FleaPriceModification>();

        foreach (var itemId in fleaIds)
        {
            if (!filter.Contains(itemId))
            {
                continue;
            }

            var inB = bEcon.FleaPrices.TryGetValue(itemId, out var bPrice);
            var inA = aEcon.FleaPrices.TryGetValue(itemId, out var aPrice);

            if (!inB && inA)
            {
                addedFlea.Add(new FleaPriceEntry(itemId, names.GetItemName(itemId), aPrice));
            }
            else if (inB && !inA)
            {
                removedFlea.Add(new FleaPriceEntry(itemId, names.GetItemName(itemId), bPrice));
            }
            else if (inB && inA
                && NumericDiffMath.IsSignificantPriceDelta(bPrice, aPrice, options.MinPricePct, options.MinPriceRub))
            {
                modifiedFlea.Add(new FleaPriceModification(
                    Id: itemId,
                    DisplayName: names.GetItemName(itemId),
                    PriceChange: CreatePriceDelta(bPrice, aPrice)));
            }
        }

        return new EconomyDiffSection(
            AddedCategories: addedCats,
            RemovedCategories: removedCats,
            ModifiedCategories: modifiedCats,
            AddedHandbookItems: addedHbItems,
            RemovedHandbookItems: removedHbItems,
            ModifiedHandbookItems: modifiedHbItems,
            AddedFleaPrices: addedFlea,
            RemovedFleaPrices: removedFlea,
            ModifiedFleaPrices: modifiedFlea);
    }

    private static HandbookCategoryEntry ToCategoryEntry(HandbookCategory category, DiffNameResolver names) =>
        new(
            Id: category.Id,
            DisplayName: names.GetHandbookCategoryName(category.Id),
            ParentId: category.ParentId,
            ParentDisplayName: category.ParentId is { } pid ? names.GetHandbookCategoryName(pid) : null);

    private static HandbookItemEntry ToHandbookItemEntry(HandbookItem item, DiffNameResolver names) =>
        new(
            Id: item.Id,
            DisplayName: names.GetItemName(item.Id),
            CategoryId: item.ParentId,
            CategoryDisplayName: names.GetHandbookCategoryName(item.ParentId),
            Price: item.Price);

    private static PriceDelta CreatePriceDelta(double before, double after)
    {
        var delta = LoaderJsonHelpers.RoundCanonical(after - before);
        double? pct = Math.Abs(before) < NumericDiffMath.CanonicalEpsilon
            ? null
            : LoaderJsonHelpers.RoundCanonical(((after - before) / Math.Abs(before)) * 100.0);
        return new PriceDelta(before, after, delta, pct);
    }
}
