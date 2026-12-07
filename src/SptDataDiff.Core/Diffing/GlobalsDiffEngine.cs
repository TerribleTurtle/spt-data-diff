using System.Globalization;
using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

public static class GlobalsDiffEngine
{
    public static GlobalsDiffSection Diff(
        SptSnapshot before,
        SptSnapshot after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(names);

        var bGlobals = before.Globals;
        var aGlobals = after.Globals;

        var configChanges = DiffConfig(bGlobals.Config, aGlobals.Config, filter);
        var (addedMastering, removedMastering, modifiedMastering) = DiffMastering(bGlobals.Mastering, aGlobals.Mastering, filter);
        var (addedPresets, removedPresets, modifiedPresets) = DiffItemPresets(bGlobals.ItemPresets, aGlobals.ItemPresets, filter, names);
        var (addedBots, removedBots, modifiedBots) = filter.IsActive
            ? ([], [], [])
            : DiffBotPresets(bGlobals.BotPresets, aGlobals.BotPresets);
        var (addedScatter, removedScatter, modifiedScatter) = filter.IsActive
            ? ([], [], [])
            : DiffWeaponScatterings(bGlobals.WeaponScatterings, aGlobals.WeaponScatterings);
        var infectionChanges = filter.IsActive
            ? []
            : DiffLocationInfection(bGlobals.LocationInfection, aGlobals.LocationInfection);

        return new GlobalsDiffSection(
            ConfigChanges: configChanges,
            AddedMastering: addedMastering,
            RemovedMastering: removedMastering,
            ModifiedMastering: modifiedMastering,
            AddedItemPresets: addedPresets,
            RemovedItemPresets: removedPresets,
            ModifiedItemPresets: modifiedPresets,
            AddedBotPresets: addedBots,
            RemovedBotPresets: removedBots,
            ModifiedBotPresets: modifiedBots,
            AddedWeaponScatterings: addedScatter,
            RemovedWeaponScatterings: removedScatter,
            ModifiedWeaponScatterings: modifiedScatter,
            LocationInfectionChanges: infectionChanges);
    }

    private static IReadOnlyList<JsonValueChange> DiffConfig(
        JsonElement before,
        JsonElement after,
        TemplateSubtreeFilter filter)
    {
        var bObj = before.ValueKind == JsonValueKind.Object ? before : GlobalsSection.Empty.Config;
        var aObj = after.ValueKind == JsonValueKind.Object ? after : GlobalsSection.Empty.Config;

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

            effectiveBefore = hasB ? slicedB : GlobalsSection.Empty.Config;
            effectiveAfter = hasA ? slicedA : GlobalsSection.Empty.Config;
        }
        else
        {
            effectiveBefore = bObj;
            effectiveAfter = aObj;
        }

        return JsonElementDiffer.DiffConfigElements(effectiveBefore, effectiveAfter);
    }

    private static (
        List<WeaponMasteringEntry> Added,
        List<WeaponMasteringEntry> Removed,
        List<WeaponMasteringModification> Modified) DiffMastering(
        IReadOnlyDictionary<string, WeaponMasteringEntry> before,
        IReadOnlyDictionary<string, WeaponMasteringEntry> after,
        TemplateSubtreeFilter filter)
    {
        var keys = new SortedSet<string>(before.Keys, StringComparer.Ordinal);
        foreach (var k in after.Keys)
        {
            keys.Add(k);
        }

        var added = new List<WeaponMasteringEntry>();
        var removed = new List<WeaponMasteringEntry>();
        var modified = new List<WeaponMasteringModification>();

        foreach (var key in keys)
        {
            var inB = before.TryGetValue(key, out var bEntry);
            var inA = after.TryGetValue(key, out var aEntry);

            if (!inB && inA)
            {
                var projectedA = SliceMastering(aEntry!, filter);
                if (!filter.IsActive || projectedA.Templates.Count > 0)
                {
                    added.Add(projectedA);
                }
            }
            else if (inB && !inA)
            {
                var projectedB = SliceMastering(bEntry!, filter);
                if (!filter.IsActive || projectedB.Templates.Count > 0)
                {
                    removed.Add(projectedB);
                }
            }
            else if (inB && inA)
            {
                var projectedB = SliceMastering(bEntry!, filter);
                var projectedA = SliceMastering(aEntry!, filter);
                if (filter.IsActive && projectedB.Templates.Count == 0 && projectedA.Templates.Count == 0)
                {
                    continue;
                }

                var scalars = new List<ScalarFieldChange>();
                if (bEntry!.Level2 != aEntry!.Level2)
                {
                    scalars.Add(new ScalarFieldChange("Level2", IntStr(bEntry.Level2), IntStr(aEntry.Level2)));
                }

                if (bEntry.Level3 != aEntry.Level3)
                {
                    scalars.Add(new ScalarFieldChange("Level3", IntStr(bEntry.Level3), IntStr(aEntry.Level3)));
                }

                var templateDiff = DiffMongoIdSets(projectedB.Templates, projectedA.Templates);
                var mod = new WeaponMasteringModification(key, scalars, templateDiff);
                if (mod.HasChanges)
                {
                    modified.Add(mod);
                }
            }
        }

        return (added, removed, modified);
    }

    private static WeaponMasteringEntry SliceMastering(WeaponMasteringEntry entry, TemplateSubtreeFilter filter) =>
        !filter.IsActive
            ? entry
            : entry with { Templates = entry.Templates.Where(filter.Contains).ToArray() };

    private static MongoIdSetDiff DiffMongoIdSets(IReadOnlyList<MongoId> before, IReadOnlyList<MongoId> after)
    {
        var bSet = before.ToHashSet();
        var aSet = after.ToHashSet();
        var added = after.Where(id => !bSet.Contains(id)).Order().ToArray();
        var removed = before.Where(id => !aSet.Contains(id)).Order().ToArray();
        return new MongoIdSetDiff(added, removed);
    }

    private static (
        List<GlobalItemPresetSummaryEntry> Added,
        List<GlobalItemPresetSummaryEntry> Removed,
        List<GlobalItemPresetModification> Modified) DiffItemPresets(
        IReadOnlyDictionary<MongoId, GlobalItemPresetEntry> before,
        IReadOnlyDictionary<MongoId, GlobalItemPresetEntry> after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var ids = new SortedSet<MongoId>(before.Keys);
        foreach (var id in after.Keys)
        {
            ids.Add(id);
        }

        var added = new List<GlobalItemPresetSummaryEntry>();
        var removed = new List<GlobalItemPresetSummaryEntry>();
        var modified = new List<GlobalItemPresetModification>();

        foreach (var id in ids)
        {
            var inB = before.TryGetValue(id, out var bPre);
            var inA = after.TryGetValue(id, out var aPre);

            if (!inB && inA)
            {
                if (!filter.IsActive || PresetMatchesFilter(aPre!, filter))
                {
                    added.Add(ToPresetSummary(aPre!, names));
                }
            }
            else if (inB && !inA)
            {
                if (!filter.IsActive || PresetMatchesFilter(bPre!, filter))
                {
                    removed.Add(ToPresetSummary(bPre!, names));
                }
            }
            else if (inB && inA)
            {
                if (filter.IsActive && !PresetMatchesFilter(bPre!, filter) && !PresetMatchesFilter(aPre!, filter))
                {
                    continue;
                }

                var scalars = new List<ScalarFieldChange>();
                if (!string.Equals(bPre!.Name, aPre!.Name, StringComparison.Ordinal))
                {
                    scalars.Add(new ScalarFieldChange("Name", bPre.Name, aPre.Name));
                }

                if (!string.Equals(bPre.Type, aPre.Type, StringComparison.Ordinal))
                {
                    scalars.Add(new ScalarFieldChange("Type", bPre.Type, aPre.Type));
                }

                if (bPre.ChangeWeaponName != aPre.ChangeWeaponName)
                {
                    scalars.Add(new ScalarFieldChange(
                        "ChangeWeaponName",
                        BoolStr(bPre.ChangeWeaponName),
                        BoolStr(aPre.ChangeWeaponName)));
                }

                if (bPre.Encyclopedia != aPre.Encyclopedia)
                {
                    scalars.Add(new ScalarFieldChange(
                        "Encyclopedia",
                        FormatMongoRef(bPre.Encyclopedia, names),
                        FormatMongoRef(aPre.Encyclopedia, names)));
                }

                if (bPre.RootTpl != aPre.RootTpl)
                {
                    scalars.Add(new ScalarFieldChange(
                        "RootTpl",
                        FormatMongoRef(bPre.RootTpl, names),
                        FormatMongoRef(aPre.RootTpl, names)));
                }

                var bItems = bPre.CanonicalItems.ValueKind == JsonValueKind.Array
                    ? bPre.CanonicalItems
                    : GlobalsSection.EmptyJsonArray;
                var aItems = aPre.CanonicalItems.ValueKind == JsonValueKind.Array
                    ? aPre.CanonicalItems
                    : GlobalsSection.EmptyJsonArray;
                var itemTreeChanges = JsonElementDiffer.DiffCanonicalItemTrees(bItems, aItems);

                var mod = new GlobalItemPresetModification(
                    Id: id,
                    DisplayName: ResolvePresetDisplayName(aPre, names),
                    RootTpl: aPre.RootTpl,
                    RootItemDisplayName: aPre.RootTpl is { } rt ? names.GetItemName(rt) : null,
                    ScalarChanges: scalars,
                    ItemTreeChanges: itemTreeChanges);

                if (mod.HasChanges)
                {
                    modified.Add(mod);
                }
            }
        }

        return (added, removed, modified);
    }

    internal static string ResolvePresetDisplayName(GlobalItemPresetEntry preset, DiffNameResolver names)
    {
        if (!string.IsNullOrWhiteSpace(preset.Name))
        {
            return preset.Name;
        }

        if (preset.RootTpl is { } rt)
        {
            return $"{names.GetItemName(rt)} preset";
        }

        return preset.Id.Value;
    }

    private static GlobalItemPresetSummaryEntry ToPresetSummary(GlobalItemPresetEntry preset, DiffNameResolver names) =>
        new(
            Id: preset.Id,
            DisplayName: ResolvePresetDisplayName(preset, names),
            RootTpl: preset.RootTpl,
            RootItemDisplayName: preset.RootTpl is { } rt ? names.GetItemName(rt) : null);

    private static bool PresetMatchesFilter(GlobalItemPresetEntry preset, TemplateSubtreeFilter filter) =>
        (preset.Encyclopedia is { } enc && filter.Contains(enc))
        || (preset.RootTpl is { } rt && filter.Contains(rt))
        || ConfigsDiffEngine.ContainsAnyAllowedId(preset.CanonicalItems, filter);

    private static (
        List<string> Added,
        List<string> Removed,
        List<BotPresetModification> Modified) DiffBotPresets(
        IReadOnlyDictionary<string, JsonElement> before,
        IReadOnlyDictionary<string, JsonElement> after)
    {
        var keys = new SortedSet<string>(before.Keys, StringComparer.Ordinal);
        foreach (var k in after.Keys)
        {
            keys.Add(k);
        }

        var added = new List<string>();
        var removed = new List<string>();
        var modified = new List<BotPresetModification>();

        foreach (var key in keys)
        {
            var inB = before.TryGetValue(key, out var bVal);
            var inA = after.TryGetValue(key, out var aVal);

            if (!inB && inA)
            {
                added.Add(key);
            }
            else if (inB && !inA)
            {
                removed.Add(key);
            }
            else if (inB && inA)
            {
                var changes = JsonElementDiffer.DiffConfigElements(bVal, aVal);
                if (changes.Count > 0)
                {
                    modified.Add(new BotPresetModification(key, changes));
                }
            }
        }

        return (added, removed, modified);
    }

    private static (
        List<WeaponScatteringEntry> Added,
        List<WeaponScatteringEntry> Removed,
        List<WeaponScatteringModification> Modified) DiffWeaponScatterings(
        IReadOnlyDictionary<string, WeaponScatteringEntry> before,
        IReadOnlyDictionary<string, WeaponScatteringEntry> after)
    {
        var keys = new SortedSet<string>(before.Keys, StringComparer.Ordinal);
        foreach (var k in after.Keys)
        {
            keys.Add(k);
        }

        var added = new List<WeaponScatteringEntry>();
        var removed = new List<WeaponScatteringEntry>();
        var modified = new List<WeaponScatteringModification>();

        foreach (var key in keys)
        {
            var inB = before.TryGetValue(key, out var bEntry);
            var inA = after.TryGetValue(key, out var aEntry);

            if (!inB && inA)
            {
                added.Add(aEntry!);
            }
            else if (inB && !inA)
            {
                removed.Add(bEntry!);
            }
            else if (inB && inA)
            {
                var scalars = new List<ScalarFieldChange>();
                if (!NumericDiffMath.FloatsEqual(bEntry!.PriorityScatter1Meter, aEntry!.PriorityScatter1Meter))
                {
                    scalars.Add(new ScalarFieldChange(
                        "PriorityScatter1Meter",
                        NumStr(bEntry.PriorityScatter1Meter),
                        NumStr(aEntry.PriorityScatter1Meter)));
                }

                if (!NumericDiffMath.FloatsEqual(bEntry.PriorityScatter10Meter, aEntry.PriorityScatter10Meter))
                {
                    scalars.Add(new ScalarFieldChange(
                        "PriorityScatter10Meter",
                        NumStr(bEntry.PriorityScatter10Meter),
                        NumStr(aEntry.PriorityScatter10Meter)));
                }

                if (!NumericDiffMath.FloatsEqual(bEntry.PriorityScatter100Meter, aEntry.PriorityScatter100Meter))
                {
                    scalars.Add(new ScalarFieldChange(
                        "PriorityScatter100Meter",
                        NumStr(bEntry.PriorityScatter100Meter),
                        NumStr(aEntry.PriorityScatter100Meter)));
                }

                if (scalars.Count > 0)
                {
                    modified.Add(new WeaponScatteringModification(key, scalars));
                }
            }
        }

        return (added, removed, modified);
    }

    private static List<ScalarFieldChange> DiffLocationInfection(
        IReadOnlyDictionary<string, double> before,
        IReadOnlyDictionary<string, double> after)
    {
        var keys = new SortedSet<string>(before.Keys, StringComparer.Ordinal);
        foreach (var k in after.Keys)
        {
            keys.Add(k);
        }

        var changes = new List<ScalarFieldChange>();
        foreach (var key in keys)
        {
            var inB = before.TryGetValue(key, out var bVal);
            var inA = after.TryGetValue(key, out var aVal);

            if (!inB && inA)
            {
                changes.Add(new ScalarFieldChange(key, null, NumStr(aVal)));
            }
            else if (inB && !inA)
            {
                changes.Add(new ScalarFieldChange(key, NumStr(bVal), null));
            }
            else if (inB && inA && !NumericDiffMath.FloatsEqual(bVal, aVal))
            {
                changes.Add(new ScalarFieldChange(key, NumStr(bVal), NumStr(aVal)));
            }
        }

        return changes;
    }

    private static string? FormatMongoRef(MongoId? id, DiffNameResolver names) =>
        id is { } v ? $"{names.GetItemName(v)} ({v.Value})" : null;

    private static string IntStr(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string NumStr(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static string BoolStr(bool value) => value ? "true" : "false";
}
