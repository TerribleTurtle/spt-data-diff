using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Impact;

public static partial class ImpactAnalyzer
{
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
            const int MaxItemDetails = 5;
            var itemDeltas = new List<string>(itemMod.SpineChanges.Count + itemMod.PropsChanges.Count);
            foreach (var s in itemMod.SpineChanges)
            {
                itemDeltas.Add(FormatScalarChange(s));
            }

            foreach (var p in itemMod.PropsChanges)
            {
                itemDeltas.Add(FormatJsonValueChangeInline($"_props.{p.Path}", p));
            }

            foreach (var d in itemDeltas.Take(MaxItemDetails))
            {
                AddReason(itemMod.Id, $"items: {d}");
            }

            if (itemDeltas.Count > MaxItemDetails)
            {
                AddReason(itemMod.Id, $"items: ... (+{IntStr(itemDeltas.Count - MaxItemDetails)} more property change(s))");
            }
        }

        // 1b. Customization
        foreach (var (custId, bCust) in state.Before.Customization)
        {
            if (!state.After.Customization.TryGetValue(custId, out var aCust))
            {
                continue;
            }

            var custDeltas = DiffCustomizationDeltas(bCust, aCust, state);
            if (custDeltas.Count == 0)
            {
                continue;
            }

            const int MaxCustomizationDetails = 5;
            foreach (var d in custDeltas.Take(MaxCustomizationDetails))
            {
                AddReason(custId, $"customization: {d}");
            }

            if (custDeltas.Count > MaxCustomizationDetails)
            {
                AddReason(custId, $"customization: ... (+{IntStr(custDeltas.Count - MaxCustomizationDetails)} more property change(s))");
            }
        }

        // 2. Economy
        foreach (var catMod in state.Economy.ModifiedCategories)
        {
            AddReason(
                catMod.Id,
                $"economy: handbook category parent: {FormatOptionalNamedRef(catMod.BeforeParentDisplayName, catMod.BeforeParentId)} -> {FormatOptionalNamedRef(catMod.AfterParentDisplayName, catMod.AfterParentId)}");
        }

        foreach (var hbAdd in state.Economy.AddedHandbookItems)
        {
            AddReason(hbAdd.Id, $"economy: handbook item added (none -> {FormatNum(hbAdd.Price)} RUB in {hbAdd.CategoryDisplayName})");
        }

        foreach (var hbRem in state.Economy.RemovedHandbookItems)
        {
            AddReason(hbRem.Id, $"economy: handbook item removed ({FormatNum(hbRem.Price)} RUB in {hbRem.CategoryDisplayName} -> none)");
        }

        foreach (var hbMod in state.Economy.ModifiedHandbookItems)
        {
            if (hbMod.CategoryMove is { } cm)
            {
                AddReason(
                    hbMod.Id,
                    $"economy: handbook category: {FormatOptionalNamedRef(cm.BeforeParentDisplayName, cm.BeforeParentId)} -> {FormatOptionalNamedRef(cm.AfterParentDisplayName, cm.AfterParentId)}");
            }

            if (hbMod.PriceChange is { } pc)
            {
                AddReason(hbMod.Id, $"economy: handbook price: {FormatPriceDeltaInline(pc)}");
            }
        }

        foreach (var fleaAdd in state.Economy.AddedFleaPrices)
        {
            AddReason(fleaAdd.Id, $"economy: flea price: none -> {FormatNum(fleaAdd.Price)} RUB");
        }

        foreach (var fleaRem in state.Economy.RemovedFleaPrices)
        {
            AddReason(fleaRem.Id, $"economy: flea price: {FormatNum(fleaRem.Price)} RUB -> none");
        }

        foreach (var fleaMod in state.Economy.ModifiedFleaPrices)
        {
            AddReason(fleaMod.Id, $"economy: flea price: {FormatPriceDeltaInline(fleaMod.PriceChange)}");
        }

        // 3. Quests
        foreach (var qMod in state.Quests.Modified)
        {
            foreach (var s in qMod.ScalarChanges)
            {
                AddReason(qMod.Id, $"quests: {FormatScalarChange(s)}");
            }

            if (qMod.AvailableForStart.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestConditionStageDetail("AvailableForStart", qMod.AvailableForStart));
            }

            if (qMod.AvailableForFinish.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestConditionStageDetail("AvailableForFinish", qMod.AvailableForFinish));
            }

            if (qMod.FailConditions.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestConditionStageDetail("FailConditions", qMod.FailConditions));
            }

            if (qMod.AutoStart.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestConditionStageDetail("AutoStart", qMod.AutoStart));
            }

            if (qMod.StartedRewards.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestRewardStageDetail("StartedRewards", qMod.StartedRewards, state.Names));
            }

            if (qMod.SuccessRewards.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestRewardStageDetail("SuccessRewards", qMod.SuccessRewards, state.Names));
            }

            if (qMod.FailRewards.HasChanges)
            {
                AddReason(qMod.Id, FormatQuestRewardStageDetail("FailRewards", qMod.FailRewards, state.Names));
            }
        }

        // 4. Traders
        foreach (var tMod in state.Traders.Modified)
        {
            AttributeTraderEntityMutations(tMod, AddReason);

            if (tMod.Offers is { } offers)
            {
                foreach (var a in offers.Added)
                {
                    AddReason(
                        a.Offer.RootTpl,
                        $"traders ({tMod.DisplayName}): offer count {IntStr(a.BeforeCount)} -> {IntStr(a.AfterCount)} (LL{IntStr(a.Offer.LoyaltyLevel)}, {FormatOfferCostSummary(a.Offer, state.Names)})");
                }

                foreach (var r in offers.Removed)
                {
                    AddReason(
                        r.Offer.RootTpl,
                        $"traders ({tMod.DisplayName}): offer count {IntStr(r.BeforeCount)} -> {IntStr(r.AfterCount)} (was LL{IntStr(r.Offer.LoyaltyLevel)}, {FormatOfferCostSummary(r.Offer, state.Names)})");
                }

                foreach (var m in offers.Modified)
                {
                    AddReason(
                        m.RootTpl,
                        $"traders ({tMod.DisplayName}): offer ({FormatTraderOfferDelta(m.Before, m.After, state.Names)})");
                }
            }

            if (tMod.Suits is { } suits)
            {
                foreach (var s in suits.Added)
                {
                    AddReason(
                        s.Suit.SuiteId,
                        $"traders ({tMod.DisplayName}): suit added (none -> LL{IntStr(s.Suit.Requirements.LoyaltyLevel)}, level {IntStr(s.Suit.Requirements.ProfileLevel)})");
                }

                foreach (var s in suits.Removed)
                {
                    AddReason(
                        s.Suit.SuiteId,
                        $"traders ({tMod.DisplayName}): suit removed (LL{IntStr(s.Suit.Requirements.LoyaltyLevel)}, level {IntStr(s.Suit.Requirements.ProfileLevel)} -> none)");
                }

                foreach (var s in suits.Modified)
                {
                    AddReason(
                        s.SuiteId,
                        $"traders ({tMod.DisplayName}): suit ({FormatTraderSuitDelta(s.Before, s.After)})");
                }
            }
        }

        // 5. Locations (attributing container-level changes to container IDs and loot/access/extract item changes to item IDs!)
        foreach (var addedMap in state.Locations.AddedMaps)
        {
            if (state.After.Locations.TryGetValue(addedMap.MapKey, out var addedLoc))
            {
                AttributeFullMapAccessAndExtractItems(addedLoc, addedMap.DisplayName, isAddedMap: true, AddReason);
            }
        }

        foreach (var removedMap in state.Locations.RemovedMaps)
        {
            if (state.Before.Locations.TryGetValue(removedMap.MapKey, out var removedLoc))
            {
                AttributeFullMapAccessAndExtractItems(removedLoc, removedMap.DisplayName, isAddedMap: false, AddReason);
            }
        }

        foreach (var locMod in state.Locations.ModifiedMaps)
        {
            if (state.After.Locations.TryGetValue(locMod.MapKey, out var afterLoc)
                && MongoId.TryParse(afterLoc.Base.BaseId, out var mapBaseId))
            {
                AttributeLocationEntityMutations(mapBaseId, locMod, AddReason);
            }

            if (locMod.Base is { } bDiff)
            {
                foreach (var k in bDiff.AccessKeys.Added)
                {
                    AddReason(k, $"locations ({locMod.DisplayName}): AccessKeys (none -> required)");
                }

                foreach (var k in bDiff.AccessKeys.Removed)
                {
                    AddReason(k, $"locations ({locMod.DisplayName}): AccessKeys (required -> none)");
                }

                foreach (var k in bDiff.AccessKeysPvE.Added)
                {
                    AddReason(k, $"locations ({locMod.DisplayName}): AccessKeysPvE (none -> required)");
                }

                foreach (var k in bDiff.AccessKeysPvE.Removed)
                {
                    AddReason(k, $"locations ({locMod.DisplayName}): AccessKeysPvE (required -> none)");
                }

                foreach (var modeDiff in bDiff.AccessRequirements)
                {
                    foreach (var a in modeDiff.Added)
                    {
                        AddReason(a.ItemId, $"locations ({locMod.DisplayName}): AccessRequirements ({modeDiff.Mode}): 0 -> {IntStr(a.Count)}");
                    }

                    foreach (var r in modeDiff.Removed)
                    {
                        AddReason(r.ItemId, $"locations ({locMod.DisplayName}): AccessRequirements ({modeDiff.Mode}): {IntStr(r.Count)} -> 0");
                    }

                    foreach (var m in modeDiff.Modified)
                    {
                        AddReason(m.ItemId, $"locations ({locMod.DisplayName}): AccessRequirements ({modeDiff.Mode}): {IntStr(m.BeforeCount)} -> {IntStr(m.AfterCount)}");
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
                    AddReason(
                        c.ContainerId,
                        $"locations ({locMod.DisplayName}): static container count 0 -> {IntStr(c.Summary.TotalCount)}, sumProb 0 -> {FormatNum(c.Summary.SumProbability)}");
                }

                foreach (var c in scDiff.RemovedContainers)
                {
                    AddReason(
                        c.ContainerId,
                        $"locations ({locMod.DisplayName}): static container count {IntStr(c.Summary.TotalCount)} -> 0, sumProb {FormatNum(c.Summary.SumProbability)} -> 0");
                }

                foreach (var c in scDiff.ModifiedContainers)
                {
                    AddReason(
                        c.ContainerId,
                        $"locations ({locMod.DisplayName}): static container count {IntStr(c.Before.TotalCount)} -> {IntStr(c.After.TotalCount)}, sumProb {FormatNum(c.Before.SumProbability)} -> {FormatNum(c.After.SumProbability)}");
                }

                foreach (var f in scDiff.ForcedDeltas)
                {
                    AddReason(f.Forced.ItemTpl, $"locations ({locMod.DisplayName}): staticForced count {IntStr(f.BeforeCount)} -> {IntStr(f.AfterCount)}");
                    if (f.Forced.ContainerTpl is { } ct)
                    {
                        AddReason(ct, $"locations ({locMod.DisplayName}): staticForced container count {IntStr(f.BeforeCount)} -> {IntStr(f.AfterCount)}");
                    }
                }

                foreach (var w in scDiff.WeaponDeltas)
                {
                    AddReason(w.Weapon.RootTpl, $"locations ({locMod.DisplayName}): staticWeapons count {IntStr(w.BeforeCount)} -> {IntStr(w.AfterCount)}");
                }
            }

            if (locMod.StaticLoot is { } slDiff)
            {
                foreach (var c in slDiff.AddedContainers)
                {
                    AddReason(c.ContainerId, $"locations ({locMod.DisplayName}): staticLoot expectedItems 0 -> {FormatNum(c.ExpectedItemCount)}");
                    foreach (var i in c.Items)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): staticLoot in {c.ContainerDisplayName} (share 0% -> {FormatPctRatio(i.Share)}, weight 0 -> {FormatNum(i.RelativeProbability)})");
                    }
                }

                foreach (var c in slDiff.RemovedContainers)
                {
                    AddReason(c.ContainerId, $"locations ({locMod.DisplayName}): staticLoot expectedItems {FormatNum(c.ExpectedItemCount)} -> 0");
                    foreach (var i in c.Items)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): staticLoot in {c.ContainerDisplayName} (share {FormatPctRatio(i.Share)} -> 0%, weight {FormatNum(i.RelativeProbability)} -> 0)");
                    }
                }

                foreach (var c in slDiff.ModifiedContainers)
                {
                    if (c.DistributionChanged)
                    {
                        AddReason(
                            c.ContainerId,
                            $"locations ({locMod.DisplayName}): staticLoot expectedItems {FormatNum(c.BeforeExpectedItemCount)} -> {FormatNum(c.AfterExpectedItemCount)} (totalWeight {FormatNum(c.BeforeTotalPoolWeight)} -> {FormatNum(c.AfterTotalPoolWeight)})");
                    }

                    foreach (var i in c.AddedItems)
                    {
                        AddReason(
                            i.ItemId,
                            $"locations ({locMod.DisplayName}): staticLoot in {c.ContainerDisplayName} (share 0% -> {FormatPctRatio(i.Share)}, weight 0 -> {FormatNum(i.RelativeProbability)})");
                    }

                    foreach (var i in c.RemovedItems)
                    {
                        AddReason(
                            i.ItemId,
                            $"locations ({locMod.DisplayName}): staticLoot in {c.ContainerDisplayName} (share {FormatPctRatio(i.Share)} -> 0%, weight {FormatNum(i.RelativeProbability)} -> 0)");
                    }

                    foreach (var i in c.ModifiedItems)
                    {
                        AddReason(
                            i.ItemId,
                            $"locations ({locMod.DisplayName}): staticLoot in {c.ContainerDisplayName} (share {FormatPctRatio(i.Before.Share)} -> {FormatPctRatio(i.After.Share)}, weight {FormatNum(i.Before.RelativeProbability)} -> {FormatNum(i.After.RelativeProbability)})");
                    }
                }
            }

            if (locMod.StaticAmmo is { } saDiff)
            {
                foreach (var cal in saDiff.AddedCalibers)
                {
                    foreach (var i in cal.Items)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): staticAmmo ({cal.Caliber}) share 0% -> {FormatPctRatio(i.Share)}, weight 0 -> {FormatNum(i.RelativeProbability)}");
                    }
                }

                foreach (var cal in saDiff.RemovedCalibers)
                {
                    foreach (var i in cal.Items)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): staticAmmo ({cal.Caliber}) share {FormatPctRatio(i.Share)} -> 0%, weight {FormatNum(i.RelativeProbability)} -> 0");
                    }
                }

                foreach (var cal in saDiff.ModifiedCalibers)
                {
                    foreach (var i in cal.AddedItems)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): staticAmmo ({cal.Caliber}) share 0% -> {FormatPctRatio(i.Share)}, weight 0 -> {FormatNum(i.RelativeProbability)}");
                    }

                    foreach (var i in cal.RemovedItems)
                    {
                        AddReason(i.ItemId, $"locations ({locMod.DisplayName}): staticAmmo ({cal.Caliber}) share {FormatPctRatio(i.Share)} -> 0%, weight {FormatNum(i.RelativeProbability)} -> 0");
                    }

                    foreach (var i in cal.ModifiedItems)
                    {
                        AddReason(
                            i.ItemId,
                            $"locations ({locMod.DisplayName}): staticAmmo ({cal.Caliber}) share {FormatPctRatio(i.Before.Share)} -> {FormatPctRatio(i.After.Share)}, weight {FormatNum(i.Before.RelativeProbability)} -> {FormatNum(i.After.RelativeProbability)}");
                    }
                }
            }

            if (locMod.LooseLoot is { } llDiff)
            {
                foreach (var sp in llDiff.AddedSpawnpoints)
                {
                    AddReason(
                        sp.ItemId,
                        $"locations ({locMod.DisplayName}): looseLoot spawnpoints 0 -> {IntStr(sp.Summary.SpawnpointCount)} (expectedUnits 0 -> {FormatNum(sp.Summary.ExpectedUnits)})");
                }

                foreach (var sp in llDiff.RemovedSpawnpoints)
                {
                    AddReason(
                        sp.ItemId,
                        $"locations ({locMod.DisplayName}): looseLoot spawnpoints {IntStr(sp.Summary.SpawnpointCount)} -> 0 (expectedUnits {FormatNum(sp.Summary.ExpectedUnits)} -> 0)");
                }

                foreach (var sp in llDiff.ModifiedSpawnpoints)
                {
                    AddReason(
                        sp.ItemId,
                        $"locations ({locMod.DisplayName}): looseLoot spawnpoints {IntStr(sp.Before.SpawnpointCount)} -> {IntStr(sp.After.SpawnpointCount)} (expectedUnits {FormatNum(sp.Before.ExpectedUnits)} -> {FormatNum(sp.After.ExpectedUnits)})");
                }

                foreach (var spf in llDiff.AddedForced)
                {
                    AddReason(
                        spf.ItemId,
                        $"locations ({locMod.DisplayName}): looseLoot forced points 0 -> {IntStr(spf.Summary.PointCount)} (expectedUnits 0 -> {FormatNum(spf.Summary.ExpectedUnits)})");
                }

                foreach (var spf in llDiff.RemovedForced)
                {
                    AddReason(
                        spf.ItemId,
                        $"locations ({locMod.DisplayName}): looseLoot forced points {IntStr(spf.Summary.PointCount)} -> 0 (expectedUnits {FormatNum(spf.Summary.ExpectedUnits)} -> 0)");
                }

                foreach (var spf in llDiff.ModifiedForced)
                {
                    AddReason(
                        spf.ItemId,
                        $"locations ({locMod.DisplayName}): looseLoot forced points {IntStr(spf.Before.PointCount)} -> {IntStr(spf.After.PointCount)} (expectedUnits {FormatNum(spf.Before.ExpectedUnits)} -> {FormatNum(spf.After.ExpectedUnits)})");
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
                    AddReason(id, $"configs ({cfgFile.FileName}): {FormatJsonChangeForReferencedId(ch, id)}");
                }
            }
        }

        // 7. Hideout
        foreach (var ch in state.Hideout.SettingsChanges)
        {
            foreach (var id in ExtractMongoIdsFromJsonChange(ch))
            {
                AddReason(id, $"hideout (settings): {FormatJsonChangeForReferencedId(ch, id)}");
            }
        }

        foreach (var areaMod in state.Hideout.ModifiedAreas)
        {
            AddReason(areaMod.Id, $"hideout: area '{areaMod.DisplayName}' ({FormatHideoutAreaDelta(areaMod)})");
        }

        foreach (var recAdd in state.Hideout.AddedRecipes)
        {
            AddReason(recAdd.EndProduct, $"hideout ({recAdd.AreaDisplayName}): craft recipe added (none -> x{IntStr(recAdd.Count)}, {FormatNum(recAdd.ProductionTime)}s)");
        }

        foreach (var recRem in state.Hideout.RemovedRecipes)
        {
            AddReason(recRem.EndProduct, $"hideout ({recRem.AreaDisplayName}): craft recipe removed (x{IntStr(recRem.Count)}, {FormatNum(recRem.ProductionTime)}s -> none)");
        }

        foreach (var recMod in state.Hideout.ModifiedRecipes)
        {
            var recipeDelta = FormatHideoutRecipeDelta(recMod.ScalarChanges, recMod.AddedRequirementsCount, recMod.RemovedRequirementsCount);
            AddReason(recMod.Id, $"hideout ({recMod.AreaDisplayName}): recipe ({recipeDelta})");
            AddReason(recMod.EndProduct, $"hideout ({recMod.AreaDisplayName}): craft recipe ({recipeDelta})");
            if (state.Before.Hideout.Recipes.TryGetValue(recMod.Id, out var bRec) && bRec.EndProduct != recMod.EndProduct)
            {
                AddReason(
                    bRec.EndProduct,
                    $"hideout ({recMod.AreaDisplayName}): craft recipe output: {state.Names.GetItemName(bRec.EndProduct)} -> {recMod.EndProductDisplayName}");
            }
        }

        foreach (var scavMod in state.Hideout.ModifiedScavRecipes)
        {
            var scavDelta = FormatHideoutRecipeDelta(scavMod.ScalarChanges, scavMod.AddedRequirementsCount, scavMod.RemovedRequirementsCount);
            AddReason(scavMod.Id, $"hideout: scav case recipe ({scavDelta})");
        }

        foreach (var custAdd in state.Hideout.AddedCustomisations)
        {
            if (custAdd.ItemId is { } iid)
            {
                AddReason(iid, $"hideout: customisation '{custAdd.SystemName}' added (none -> enabled={FormatBool(custAdd.IsEnabled)})");
            }
        }

        foreach (var custRem in state.Hideout.RemovedCustomisations)
        {
            if (custRem.ItemId is { } iid)
            {
                AddReason(iid, $"hideout: customisation '{custRem.SystemName}' removed (enabled={FormatBool(custRem.IsEnabled)} -> none)");
            }
        }

        foreach (var custMod in state.Hideout.ModifiedCustomisations)
        {
            var custDelta = FormatHideoutCustomisationDelta(custMod);
            AddReason(custMod.Id, $"hideout: customisation '{custMod.SystemName}' ({custDelta})");
            if (state.After.Hideout.CustomisationGlobals.TryGetValue(custMod.Id, out var aCust) && aCust.ItemId is { } aItemId)
            {
                AddReason(aItemId, $"hideout: customisation '{custMod.SystemName}' ({custDelta})");
            }

            if (state.Before.Hideout.CustomisationGlobals.TryGetValue(custMod.Id, out var bCust) && bCust.ItemId is { } bItemId)
            {
                AddReason(bItemId, $"hideout: customisation '{custMod.SystemName}' ({custDelta})");
            }
        }

        // 8. Globals
        foreach (var ch in state.Globals.ConfigChanges)
        {
            foreach (var id in ExtractMongoIdsFromJsonChange(ch))
            {
                AddReason(id, $"globals (config): {FormatJsonChangeForReferencedId(ch, id)}");
            }
        }

        foreach (var mAdd in state.Globals.AddedMastering)
        {
            foreach (var tpl in mAdd.Templates)
            {
                AddReason(tpl, $"globals (Mastering '{mAdd.Name}'): none -> L2={IntStr(mAdd.Level2)}, L3={IntStr(mAdd.Level3)}");
            }
        }

        foreach (var mRem in state.Globals.RemovedMastering)
        {
            foreach (var tpl in mRem.Templates)
            {
                AddReason(tpl, $"globals (Mastering '{mRem.Name}'): L2={IntStr(mRem.Level2)}, L3={IntStr(mRem.Level3)} -> none");
            }
        }

        foreach (var mMod in state.Globals.ModifiedMastering)
        {
            foreach (var tpl in mMod.Templates.Added)
            {
                AddReason(tpl, $"globals (Mastering '{mMod.Name}'): template membership absent -> included");
            }

            foreach (var tpl in mMod.Templates.Removed)
            {
                AddReason(tpl, $"globals (Mastering '{mMod.Name}'): template membership included -> removed");
            }

            if (mMod.ScalarChanges.Count > 0
                && state.After.Globals.Mastering.TryGetValue(mMod.Name, out var afterMastering))
            {
                var scalarSummary = string.Join("; ", mMod.ScalarChanges.Select(FormatScalarChange));
                foreach (var tpl in afterMastering.Templates)
                {
                    AddReason(tpl, $"globals (Mastering '{mMod.Name}'): {scalarSummary}");
                }
            }
        }

        foreach (var pAdd in state.Globals.AddedItemPresets)
        {
            if (pAdd.RootTpl is { } rt)
            {
                AddReason(rt, $"globals (ItemPresets): preset '{pAdd.DisplayName}' (none -> added)");
            }
        }

        foreach (var pRem in state.Globals.RemovedItemPresets)
        {
            if (pRem.RootTpl is { } rt)
            {
                AddReason(rt, $"globals (ItemPresets): preset '{pRem.DisplayName}' (present -> removed)");
            }
        }

        foreach (var pMod in state.Globals.ModifiedItemPresets)
        {
            var presetDelta = FormatItemPresetDelta(pMod);
            AddReason(pMod.Id, $"globals (ItemPresets): preset '{pMod.DisplayName}' ({presetDelta})");
            if (pMod.RootTpl is { } rt)
            {
                AddReason(rt, $"globals (ItemPresets): preset '{pMod.DisplayName}' ({presetDelta})");
            }
        }

        // 9. Bots
        foreach (var ch in state.Bots.CoreChanges)
        {
            foreach (var id in ExtractMongoIdsFromJsonChange(ch))
            {
                AddReason(id, $"bots (core.json): {FormatJsonChangeForReferencedId(ch, id)}");
            }
        }

        foreach (var botMod in state.Bots.ModifiedTypes)
        {
            foreach (var pc in botMod.PoolChanges)
            {
                AddReason(
                    pc.ItemId,
                    $"bots ({botMod.BotType}): {pc.PoolKind} ({pc.GroupKey}) weight {FormatNullableWeight(pc.BeforeWeight)} -> {FormatNullableWeight(pc.AfterWeight)}");
            }

            foreach (var mc in botMod.ModChanges)
            {
                AddReason(
                    mc.ParentItemId,
                    $"bots ({botMod.BotType}): mods ({mc.SlotName}) +{IntStr(mc.ModItems.Added.Count)} / -{IntStr(mc.ModItems.Removed.Count)}");
                foreach (var mid in mc.ModItems.Added)
                {
                    AddReason(mid, $"bots ({botMod.BotType}): mod pool ({mc.SlotName}) on {mc.ParentDisplayName} (absent -> allowed)");
                }

                foreach (var mid in mc.ModItems.Removed)
                {
                    AddReason(mid, $"bots ({botMod.BotType}): mod pool ({mc.SlotName}) on {mc.ParentDisplayName} (allowed -> removed)");
                }
            }
        }

        return map;
    }

    private static void AttributeFullMapAccessAndExtractItems(
        LocationData loc,
        string mapDisplayName,
        bool isAddedMap,
        Action<MongoId, string> addReason)
    {
        var suffix = isAddedMap ? "added with new map" : "removed with map";
        foreach (var (mode, items) in loc.Base.AccessRequirements)
        {
            foreach (var (itemId, cnt) in items)
            {
                if (cnt > 0)
                {
                    var transition = isAddedMap ? $"0 -> {IntStr(cnt)}" : $"{IntStr(cnt)} -> 0";
                    addReason(itemId, $"locations ({mapDisplayName}): AccessRequirements ({mode}): {transition} ({suffix})");
                }
            }
        }

        foreach (var exit in loc.Extracts.Exits)
        {
            if (exit.RequiredItemId is { } id)
            {
                var transition = isAddedMap ? $"0 -> {IntStr(exit.Count)}" : $"{IntStr(exit.Count)} -> 0";
                addReason(id, $"locations ({mapDisplayName}): exits ({exit.Name}): count {transition} ({suffix})");
            }
        }

        foreach (var secret in loc.Extracts.SecretExits)
        {
            if (secret.ItemId is { } id)
            {
                var transition = isAddedMap ? $"0s -> {FormatNum(secret.ExfiltrationTime)}s" : $"{FormatNum(secret.ExfiltrationTime)}s -> none";
                addReason(id, $"locations ({mapDisplayName}): secretExits ({secret.Name}): time {transition} ({suffix})");
            }
        }

        foreach (var allExt in loc.Extracts.AllExtracts)
        {
            if (allExt.RequiredItemId is { } id)
            {
                var transition = isAddedMap ? $"0 -> {IntStr(allExt.Count)}" : $"{IntStr(allExt.Count)} -> 0";
                addReason(id, $"locations ({mapDisplayName}): allExtracts ({allExt.Name}): count {transition} ({suffix})");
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
                addReason(
                    id,
                    $"locations ({mapDisplayName}): {sectionLabel} ({a.Exit.Name}) added (count 0 -> {IntStr(a.Exit.Count)}, chance {FormatNum(a.Exit.Chance)}%)");
            }
        }

        foreach (var r in diff.Removed)
        {
            if (r.Exit.RequiredItemId is { } id)
            {
                addReason(
                    id,
                    $"locations ({mapDisplayName}): {sectionLabel} ({r.Exit.Name}) removed (count {IntStr(r.Exit.Count)} -> 0)");
            }
        }

        foreach (var m in diff.Modified)
        {
            var bId = m.Before.RequiredItemId;
            var aId = m.After.RequiredItemId;
            if (bId is { } sameId && aId == sameId)
            {
                addReason(
                    sameId,
                    $"locations ({mapDisplayName}): {sectionLabel} ({m.After.Name}): {FormatLocationExitDelta(m.Before, m.After)}");
            }
            else
            {
                if (bId is { } removedReqId)
                {
                    addReason(
                        removedReqId,
                        $"locations ({mapDisplayName}): {sectionLabel} ({m.Before.Name}): requiredItem count {IntStr(m.Before.Count)} -> 0");
                }

                if (aId is { } addedReqId)
                {
                    addReason(
                        addedReqId,
                        $"locations ({mapDisplayName}): {sectionLabel} ({m.After.Name}): requiredItem count 0 -> {IntStr(m.After.Count)}");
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
                addReason(
                    id,
                    $"locations ({mapDisplayName}): secretExits ({a.Exit.Name}) added (time 0s -> {FormatNum(a.Exit.ExfiltrationTime)}s)");
            }
        }

        foreach (var r in diff.Removed)
        {
            if (r.Exit.ItemId is { } id)
            {
                addReason(
                    id,
                    $"locations ({mapDisplayName}): secretExits ({r.Exit.Name}) removed (time {FormatNum(r.Exit.ExfiltrationTime)}s -> none)");
            }
        }

        foreach (var m in diff.Modified)
        {
            var bId = m.Before.ItemId;
            var aId = m.After.ItemId;
            if (bId is { } sameId && aId == sameId)
            {
                addReason(
                    sameId,
                    $"locations ({mapDisplayName}): secretExits ({m.After.Name}): {FormatSecretExitDelta(m.Before, m.After)}");
            }
            else
            {
                if (bId is { } removedItemId)
                {
                    addReason(
                        removedItemId,
                        $"locations ({mapDisplayName}): secretExits ({m.Before.Name}): item {removedItemId.Value} -> none");
                }

                if (aId is { } addedItemId)
                {
                    addReason(
                        addedItemId,
                        $"locations ({mapDisplayName}): secretExits ({m.After.Name}): item none -> {addedItemId.Value}");
                }
            }
        }
    }

    private static void AttributeTraderEntityMutations(TraderModification tMod, Action<MongoId, string> addReason)
    {
        var details = new List<string>();
        if (tMod.Base is { HasChanges: true } baseDiff)
        {
            foreach (var s in baseDiff.ScalarChanges
                .Concat(baseDiff.LoyaltyChanges)
                .Concat(baseDiff.InsuranceChanges)
                .Concat(baseDiff.RepairChanges))
            {
                details.Add(FormatScalarChange(s));
            }

            AppendSetDeltaIfChanged(details, "ItemsBuy.Category", baseDiff.ItemsBuyCategory);
            AppendSetDeltaIfChanged(details, "ItemsBuy.IdList", baseDiff.ItemsBuyIdList);
            AppendSetDeltaIfChanged(details, "ItemsBuyProhibited.Category", baseDiff.ItemsBuyProhibitedCategory);
            AppendSetDeltaIfChanged(details, "ItemsBuyProhibited.IdList", baseDiff.ItemsBuyProhibitedIdList);
            AppendSetDeltaIfChanged(details, "Insurance.ExcludedCategory", baseDiff.InsuranceExcludedCategory);
            AppendSetDeltaIfChanged(details, "Repair.ExcludedCategory", baseDiff.RepairExcludedCategory);
            AppendSetDeltaIfChanged(details, "Repair.ExcludedIdList", baseDiff.RepairExcludedIdList);
        }

        if (tMod.Offers is { HasChanges: true } offers)
        {
            details.Add($"offers (+{IntStr(offers.Added.Count)} added, -{IntStr(offers.Removed.Count)} removed, ~{IntStr(offers.Modified.Count)} modified)");
        }

        if (tMod.Suits is { HasChanges: true } suits)
        {
            details.Add($"suits (+{IntStr(suits.Added.Count)} added, -{IntStr(suits.Removed.Count)} removed, ~{IntStr(suits.Modified.Count)} modified)");
        }

        if (tMod.Services is { HasChanges: true } services)
        {
            details.Add($"services (+{IntStr(services.Added.Count)} added, -{IntStr(services.Removed.Count)} removed, ~{IntStr(services.Modified.Count)} modified)");
        }

        const int MaxTraderDetails = 6;
        foreach (var d in details.Take(MaxTraderDetails))
        {
            addReason(tMod.Id, $"traders: {d}");
        }

        if (details.Count > MaxTraderDetails)
        {
            addReason(tMod.Id, $"traders: ... (+{IntStr(details.Count - MaxTraderDetails)} more trader change(s))");
        }
    }

    private static void AttributeLocationEntityMutations(
        MongoId mapBaseId,
        LocationModification locMod,
        Action<MongoId, string> addReason)
    {
        var details = new List<string>();
        if (locMod.Base is { HasChanges: true } bDiff)
        {
            foreach (var s in bDiff.ScalarChanges)
            {
                details.Add(FormatScalarChange(s));
            }

            AppendSetDeltaIfChanged(details, "AccessKeys", bDiff.AccessKeys);
            AppendSetDeltaIfChanged(details, "AccessKeysPvE", bDiff.AccessKeysPvE);
            foreach (var req in bDiff.AccessRequirements)
            {
                details.Add($"AccessRequirements ({req.Mode}) (+{IntStr(req.Added.Count)} / -{IntStr(req.Removed.Count)} / ~{IntStr(req.Modified.Count)})");
            }
        }

        if (locMod.BossSpawns is { HasChanges: true } boss)
        {
            details.Add($"bossSpawns (+{IntStr(boss.Added.Count)} / -{IntStr(boss.Removed.Count)} / ~{IntStr(boss.Modified.Count)})");
        }

        if (locMod.Extracts is { HasChanges: true } ext)
        {
            var extCount = ext.Exits.Added.Count + ext.Exits.Removed.Count + ext.Exits.Modified.Count
                + ext.SecretExits.Added.Count + ext.SecretExits.Removed.Count + ext.SecretExits.Modified.Count
                + ext.AllExtracts.Added.Count + ext.AllExtracts.Removed.Count + ext.AllExtracts.Modified.Count;
            details.Add($"extracts ({IntStr(extCount)} change(s))");
        }

        if (locMod.StaticContainers is { HasChanges: true } sc)
        {
            var scCount = sc.AddedContainers.Count + sc.RemovedContainers.Count + sc.ModifiedContainers.Count + sc.ForcedDeltas.Count + sc.WeaponDeltas.Count;
            details.Add($"staticContainers ({IntStr(scCount)} change(s))");
        }

        if (locMod.StaticLoot is { HasChanges: true } sl)
        {
            var slCount = sl.AddedContainers.Count + sl.RemovedContainers.Count + sl.ModifiedContainers.Count;
            details.Add($"staticLoot ({IntStr(slCount)} container pool(s))");
        }

        if (locMod.StaticAmmo is { HasChanges: true } sa)
        {
            var saCount = sa.AddedCalibers.Count + sa.RemovedCalibers.Count + sa.ModifiedCalibers.Count;
            details.Add($"staticAmmo ({IntStr(saCount)} caliber(s))");
        }

        if (locMod.LooseLoot is { HasChanges: true } ll)
        {
            var llCount = ll.AddedSpawnpoints.Count + ll.RemovedSpawnpoints.Count + ll.ModifiedSpawnpoints.Count
                + ll.AddedForced.Count + ll.RemovedForced.Count + ll.ModifiedForced.Count;
            details.Add($"looseLoot ({IntStr(llCount)} item(s))");
        }

        const int MaxLocDetails = 6;
        foreach (var d in details.Take(MaxLocDetails))
        {
            addReason(mapBaseId, $"locations ({locMod.DisplayName}): {d}");
        }

        if (details.Count > MaxLocDetails)
        {
            addReason(mapBaseId, $"locations ({locMod.DisplayName}): ... (+{IntStr(details.Count - MaxLocDetails)} more map change(s))");
        }
    }

    private static void AppendSetDeltaIfChanged(List<string> details, string label, MongoIdSetDiff diff)
    {
        if (diff.HasChanges)
        {
            details.Add($"{label} (+{IntStr(diff.Added.Count)} / -{IntStr(diff.Removed.Count)})");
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

    private static List<string> DiffCustomizationDeltas(
        CustomizationTemplate before,
        CustomizationTemplate after,
        UnslicedDiffState state)
    {
        var deltas = new List<string>();

        if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal))
        {
            deltas.Add(FormatScalarChange(new ScalarFieldChange("Name", before.Name, after.Name)));
        }

        if (before.ParentId != after.ParentId)
        {
            deltas.Add(FormatScalarChange(new ScalarFieldChange(
                "ParentId",
                FormatCustomizationMongoRef(before.ParentId, state),
                FormatCustomizationMongoRef(after.ParentId, state))));
        }

        if (!string.Equals(before.Type, after.Type, StringComparison.Ordinal))
        {
            deltas.Add(FormatScalarChange(new ScalarFieldChange("Type", before.Type, after.Type)));
        }

        if (before.ProtoId != after.ProtoId)
        {
            deltas.Add(FormatScalarChange(new ScalarFieldChange(
                "ProtoId",
                FormatCustomizationMongoRef(before.ProtoId, state),
                FormatCustomizationMongoRef(after.ProtoId, state))));
        }

        foreach (var p in JsonElementDiffer.DiffItemProps(before.Props, after.Props))
        {
            deltas.Add(FormatJsonValueChangeInline($"_props.{p.Path}", p));
        }

        return deltas;
    }
}
