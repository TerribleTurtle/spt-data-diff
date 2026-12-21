using System.Text;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Rendering;

public static partial class MarkdownDiffRenderer
{
    private static void RenderHideoutSection(
        StringBuilder sb,
        HideoutDiffSection hideout,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Hideout");

        if (hideout.SettingsChanges.Count > 0)
        {
            Line(sb);
            Line(sb, "### Settings");
            Line(sb);
            foreach (var c in hideout.SettingsChanges)
            {
                Line(sb, $"- {FormatJsonValueChange(c.Path, c, names, fullMarkdown)}");
            }
        }

        if (hideout.AddedAreas.Count > 0 || hideout.RemovedAreas.Count > 0 || hideout.ModifiedAreas.Count > 0)
        {
            Line(sb);
            Line(sb, "### Areas");
            Line(sb);

            foreach (var a in hideout.AddedAreas)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(a.DisplayName)} (`{a.Id.Value}`, type={IntStr(a.AreaType)}, stages={IntStr(a.StageCount)}, enabled={BoolStr(a.Enabled)})");
            }

            foreach (var r in hideout.RemovedAreas)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(r.DisplayName)} (`{r.Id.Value}`, type={IntStr(r.AreaType)})");
            }

            foreach (var m in hideout.ModifiedAreas)
            {
                Line(sb, $"- **[Modified]** {EscapeInlineText(m.DisplayName)} (`{m.Id.Value}`, type={IntStr(m.AreaType)})");
                foreach (var sc in m.ScalarChanges)
                {
                    Line(sb, $"  - `{EscapeInlineCode(sc.Field)}`: {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                if (m.AddedRequirementsCount > 0 || m.RemovedRequirementsCount > 0)
                {
                    Line(sb, $"  - Area requirements: +{IntStr(m.AddedRequirementsCount)} / -{IntStr(m.RemovedRequirementsCount)}");
                }

                if (m.AddedStages.Count > 0)
                {
                    Line(sb, $"  - Added stages: {string.Join(", ", m.AddedStages.Select(static s => $"`{EscapeInlineCode(s)}`"))}");
                }

                if (m.RemovedStages.Count > 0)
                {
                    Line(sb, $"  - Removed stages: {string.Join(", ", m.RemovedStages.Select(static s => $"`{EscapeInlineCode(s)}`"))}");
                }

                foreach (var st in m.ModifiedStages)
                {
                    var deltas = new List<string>();
                    foreach (var sc in st.ScalarChanges)
                    {
                        deltas.Add($"`{EscapeInlineCode(sc.Field)}` {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                    }

                    if (st.AddedRequirementsCount > 0 || st.RemovedRequirementsCount > 0)
                    {
                        deltas.Add($"requirements +{IntStr(st.AddedRequirementsCount)}/-{IntStr(st.RemovedRequirementsCount)}");
                    }

                    if (st.AddedBonusesCount > 0 || st.RemovedBonusesCount > 0)
                    {
                        deltas.Add($"bonuses +{IntStr(st.AddedBonusesCount)}/-{IntStr(st.RemovedBonusesCount)}");
                    }

                    if (st.AddedImprovementsCount > 0 || st.RemovedImprovementsCount > 0)
                    {
                        deltas.Add($"improvements +{IntStr(st.AddedImprovementsCount)}/-{IntStr(st.RemovedImprovementsCount)}");
                    }

                    Line(sb, $"  - Stage `{EscapeInlineCode(st.StageKey)}`: {string.Join(", ", deltas)}");
                }
            }
        }

        if (hideout.AddedRecipes.Count > 0 || hideout.RemovedRecipes.Count > 0 || hideout.ModifiedRecipes.Count > 0)
        {
            Line(sb);
            Line(sb, "### Production Recipes");
            Line(sb);

            foreach (var a in hideout.AddedRecipes)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(a.EndProductDisplayName)} (`{a.EndProduct.Value}`) x{IntStr(a.Count)} in {EscapeInlineText(a.AreaDisplayName)} - recipe `{a.Id.Value}` ({NumStr(a.ProductionTime)}s)");
            }

            foreach (var r in hideout.RemovedRecipes)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(r.EndProductDisplayName)} (`{r.EndProduct.Value}`) x{IntStr(r.Count)} in {EscapeInlineText(r.AreaDisplayName)} - recipe `{r.Id.Value}`");
            }

            foreach (var m in hideout.ModifiedRecipes)
            {
                var parts = new List<string>();
                foreach (var sc in m.ScalarChanges)
                {
                    parts.Add($"`{EscapeInlineCode(sc.Field)}` {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                if (m.AddedRequirementsCount > 0 || m.RemovedRequirementsCount > 0)
                {
                    parts.Add($"requirements +{IntStr(m.AddedRequirementsCount)}/-{IntStr(m.RemovedRequirementsCount)}");
                }

                Line(sb, $"- **[Modified]** {EscapeInlineText(m.EndProductDisplayName)} (`{m.EndProduct.Value}`) in {EscapeInlineText(m.AreaDisplayName)} (`{m.Id.Value}`): {string.Join(", ", parts)}");
            }
        }

        if (hideout.AddedScavRecipes.Count > 0 || hideout.RemovedScavRecipes.Count > 0 || hideout.ModifiedScavRecipes.Count > 0)
        {
            Line(sb);
            Line(sb, "### Scav Case Recipes");
            Line(sb);

            foreach (var a in hideout.AddedScavRecipes)
            {
                var label = FormatScavRecipeLabel(a.Id, names);
                var products = FormatScavEndProducts(a.EndProducts);
                var productSuffix = products.Length > 0 ? $", rewards: {products}" : string.Empty;
                Line(sb, $"- **[Added]** {label} ({NumStr(a.ProductionTime)}s{productSuffix})");
            }

            foreach (var r in hideout.RemovedScavRecipes)
            {
                var label = FormatScavRecipeLabel(r.Id, names);
                var products = FormatScavEndProducts(r.EndProducts);
                var productSuffix = products.Length > 0 ? $" (was rewards: {products})" : string.Empty;
                Line(sb, $"- **[Removed]** {label}{productSuffix}");
            }

            foreach (var m in hideout.ModifiedScavRecipes)
            {
                var parts = new List<string>();
                foreach (var sc in m.ScalarChanges)
                {
                    parts.Add($"`{EscapeInlineCode(sc.Field)}` {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                if (m.AddedRequirementsCount > 0 || m.RemovedRequirementsCount > 0)
                {
                    parts.Add($"requirements +{IntStr(m.AddedRequirementsCount)}/-{IntStr(m.RemovedRequirementsCount)}");
                }

                Line(sb, $"- **[Modified]** {FormatScavRecipeLabel(m.Id, names)}: {string.Join(", ", parts)}");
            }
        }

        if (hideout.AddedCustomisations.Count > 0 || hideout.RemovedCustomisations.Count > 0 || hideout.ModifiedCustomisations.Count > 0)
        {
            Line(sb);
            Line(sb, "### Customisations");
            Line(sb);

            foreach (var a in hideout.AddedCustomisations)
            {
                Line(sb, $"- **[Added {EscapeInlineText(a.Kind)}]** {FormatCustomisationSummaryLabel(a, names)} - `{a.Id.Value}` [{EscapeInlineText(a.Type)}]");
            }

            foreach (var r in hideout.RemovedCustomisations)
            {
                Line(sb, $"- **[Removed {EscapeInlineText(r.Kind)}]** {FormatCustomisationSummaryLabel(r, names)} - `{r.Id.Value}` [{EscapeInlineText(r.Type)}]");
            }

            foreach (var m in hideout.ModifiedCustomisations)
            {
                var parts = new List<string>();
                foreach (var sc in m.ScalarChanges)
                {
                    parts.Add($"`{EscapeInlineCode(sc.Field)}` {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                if (m.AddedConditionsCount > 0 || m.RemovedConditionsCount > 0)
                {
                    parts.Add($"conditions +{IntStr(m.AddedConditionsCount)}/-{IntStr(m.RemovedConditionsCount)}");
                }

                Line(sb, $"- **[Modified {EscapeInlineText(m.Kind)}]** {FormatCustomisationModLabel(m, names)} (`{m.Id.Value}`): {string.Join(", ", parts)}");
            }
        }
    }

    private static string FormatScavRecipeLabel(MongoId id, DiffNameResolver? names) =>
        TryResolveEntityName(id, names, out var resolved)
            ? $"{EscapeInlineText(resolved)} (`{id.Value}`)"
            : $"Scav Recipe `{id.Value}`";

    private static string FormatScavEndProducts(IReadOnlyDictionary<string, ScavRecipeProductRange> endProducts) =>
        endProducts.Count == 0
            ? string.Empty
            : string.Join(
                ", ",
                endProducts
                    .OrderBy(static kv => kv.Key, StringComparer.Ordinal)
                    .Select(static kv => $"{EscapeInlineText(kv.Key)}: {IntStr(kv.Value.Min)}..{IntStr(kv.Value.Max)}"));

    private static string FormatCustomisationSummaryLabel(HideoutCustomisationSummaryEntry entry, DiffNameResolver? names)
    {
        var resolvedItem = !string.IsNullOrWhiteSpace(entry.ItemDisplayName)
            ? entry.ItemDisplayName
            : entry.ItemId is { } iid && TryResolveEntityName(iid, names, out var itemName)
                ? itemName
                : TryResolveEntityName(entry.Id, names, out var idName)
                    ? idName
                    : null;

        var baseLabel = resolvedItem is { Length: > 0 }
            ? $"{EscapeInlineText(resolvedItem)} (`{EscapeInlineCode(entry.SystemName)}`)"
            : $"`{EscapeInlineCode(entry.SystemName)}`";

        return entry.AreaDisplayName is { Length: > 0 } area
            ? $"{baseLabel} in {EscapeInlineText(area)}"
            : baseLabel;
    }

    private static string FormatCustomisationModLabel(HideoutCustomisationModification mod, DiffNameResolver? names)
    {
        var resolvedName = !string.IsNullOrWhiteSpace(mod.ItemDisplayName)
            ? mod.ItemDisplayName
            : TryResolveEntityName(mod.Id, names, out var idName)
                ? idName
                : null;

        return resolvedName is { Length: > 0 }
            ? $"{EscapeInlineText(resolvedName)} (`{EscapeInlineCode(mod.SystemName)}`)"
            : $"`{EscapeInlineCode(mod.SystemName)}`";
    }

    private static void RenderGlobalsSection(
        StringBuilder sb,
        GlobalsDiffSection globals,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Globals");

        if (globals.ConfigChanges.Count > 0)
        {
            Line(sb);
            Line(sb, "### Config");
            Line(sb);
            foreach (var c in globals.ConfigChanges)
            {
                Line(sb, $"- {FormatJsonValueChange(c.Path, c, names, fullMarkdown)}");
            }
        }

        if (globals.AddedMastering.Count > 0 || globals.RemovedMastering.Count > 0 || globals.ModifiedMastering.Count > 0)
        {
            Line(sb);
            Line(sb, "### Weapon Mastering");
            Line(sb);

            foreach (var a in globals.AddedMastering)
            {
                Line(sb, $"- **[Added]** `{EscapeInlineCode(a.Name)}`: L2={IntStr(a.Level2)}, L3={IntStr(a.Level3)}, templates={IntStr(a.Templates.Count)}");
            }

            foreach (var r in globals.RemovedMastering)
            {
                Line(sb, $"- **[Removed]** `{EscapeInlineCode(r.Name)}`");
            }

            foreach (var m in globals.ModifiedMastering)
            {
                var parts = new List<string>();
                foreach (var sc in m.ScalarChanges)
                {
                    parts.Add($"`{EscapeInlineCode(sc.Field)}` {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                if (m.Templates.HasChanges)
                {
                    var templateDetail = FormatMongoIdSetInlineDetails(m.Templates.Added, m.Templates.Removed, names, fullMarkdown);
                    var suffix = templateDetail.Length > 0 ? $" ({templateDetail})" : string.Empty;
                    parts.Add($"templates +{IntStr(m.Templates.Added.Count)}/-{IntStr(m.Templates.Removed.Count)}{suffix}");
                }

                Line(sb, $"- **[Modified]** `{EscapeInlineCode(m.Name)}`: {string.Join(", ", parts)}");
            }
        }

        if (globals.AddedItemPresets.Count > 0 || globals.RemovedItemPresets.Count > 0 || globals.ModifiedItemPresets.Count > 0)
        {
            Line(sb);
            Line(sb, "### Item Presets");
            Line(sb);

            foreach (var a in globals.AddedItemPresets)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(a.DisplayName)} (`{a.Id.Value}`)");
            }

            foreach (var r in globals.RemovedItemPresets)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(r.DisplayName)} (`{r.Id.Value}`)");
            }

            foreach (var m in globals.ModifiedItemPresets)
            {
                Line(sb, $"- **[Modified]** {EscapeInlineText(m.DisplayName)} (`{m.Id.Value}`)");
                foreach (var sc in m.ScalarChanges)
                {
                    Line(sb, $"  - `{EscapeInlineCode(sc.Field)}`: {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                foreach (var tc in m.ItemTreeChanges)
                {
                    Line(sb, $"  - {FormatJsonValueChange("_items" + tc.Path, tc, names, fullMarkdown)}");
                }
            }
        }

        if (globals.AddedBotPresets.Count > 0 || globals.RemovedBotPresets.Count > 0 || globals.ModifiedBotPresets.Count > 0)
        {
            Line(sb);
            Line(sb, "### Bot Presets");
            Line(sb);

            foreach (var a in globals.AddedBotPresets)
            {
                Line(sb, $"- **[Added]** `{EscapeInlineCode(a)}`");
            }

            foreach (var r in globals.RemovedBotPresets)
            {
                Line(sb, $"- **[Removed]** `{EscapeInlineCode(r)}`");
            }

            foreach (var m in globals.ModifiedBotPresets)
            {
                Line(sb, $"- **[Modified]** `{EscapeInlineCode(m.Key)}` ({IntStr(m.Changes.Count)} change(s))");
                foreach (var c in m.Changes)
                {
                    Line(sb, $"  - {FormatJsonValueChange(c.Path, c, names, fullMarkdown)}");
                }
            }
        }

        if (globals.AddedWeaponScatterings.Count > 0 || globals.RemovedWeaponScatterings.Count > 0 || globals.ModifiedWeaponScatterings.Count > 0)
        {
            Line(sb);
            Line(sb, "### Weapon Scatterings");
            Line(sb);

            foreach (var a in globals.AddedWeaponScatterings)
            {
                Line(sb, $"- **[Added]** `{EscapeInlineCode(a.Name)}`: 1m={NumStr(a.PriorityScatter1Meter)}, 10m={NumStr(a.PriorityScatter10Meter)}, 100m={NumStr(a.PriorityScatter100Meter)}");
            }

            foreach (var r in globals.RemovedWeaponScatterings)
            {
                Line(sb, $"- **[Removed]** `{EscapeInlineCode(r.Name)}`");
            }

            foreach (var m in globals.ModifiedWeaponScatterings)
            {
                var parts = m.ScalarChanges.Select(sc =>
                    $"`{EscapeInlineCode(sc.Field)}` {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                Line(sb, $"- **[Modified]** `{EscapeInlineCode(m.Name)}`: {string.Join(", ", parts)}");
            }
        }

        if (globals.LocationInfectionChanges.Count > 0)
        {
            Line(sb);
            Line(sb, "### Location Infection");
            Line(sb);
            foreach (var sc in globals.LocationInfectionChanges)
            {
                Line(sb, $"- `{EscapeInlineCode(sc.Field)}`: {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
            }
        }
    }

    private static void RenderBotsSection(
        StringBuilder sb,
        BotsDiffSection bots,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Bots");

        if (bots.CoreChanges.Count > 0)
        {
            Line(sb);
            Line(sb, "### `core.json`");
            Line(sb);
            var (visibleCore, omittedCore) = ApplyMarkdownCap(bots.CoreChanges, fullMarkdown);
            foreach (var c in visibleCore)
            {
                Line(sb, $"- {FormatJsonValueChange(c.Path, c, names, fullMarkdown)}");
            }

            AppendOmittedBullet(sb, omittedCore, "bot core property change(s)");
        }

        if (bots.AddedTypes.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Bot Types");
            Line(sb);
            var (visibleAdded, omittedAdded) = ApplyMarkdownCap(bots.AddedTypes, fullMarkdown);
            foreach (var a in visibleAdded)
            {
                Line(sb, $"- `{EscapeInlineCode(a.BotType)}` (equipmentSlots={IntStr(a.EquipmentSlotCount)}, ammoCalibers={IntStr(a.AmmoCaliberCount)}, moddedParents={IntStr(a.ModdedParentCount)})");
            }

            AppendOmittedBullet(sb, omittedAdded, "Added Bot Types entry(s)");
        }

        if (bots.RemovedTypes.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Bot Types");
            Line(sb);
            var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(bots.RemovedTypes, fullMarkdown);
            foreach (var r in visibleRemoved)
            {
                Line(sb, $"- `{EscapeInlineCode(r.BotType)}`");
            }

            AppendOmittedBullet(sb, omittedRemoved, "Removed Bot Types entry(s)");
        }

        var (visibleModifiedTypes, omittedModifiedTypes) = ApplyMarkdownCap(
            bots.ModifiedTypes,
            fullMarkdown,
            static list => list
                .OrderByDescending(static m =>
                    m.HealthChanges.Count
                    + m.ExperienceChanges.Count
                    + m.ChanceChanges.Count
                    + m.PoolChanges.Count
                    + m.ModChanges.Count
                    + m.GenerationWeightChanges.Count
                    + m.SkillChanges.Count)
                .ThenBy(static m => m.BotType, StringComparer.Ordinal));

        foreach (var mod in visibleModifiedTypes)
        {
            Line(sb);
            Line(sb, $"### `{EscapeInlineCode(mod.BotType)}`");
            Line(sb);

            var (visibleHealth, omittedHealth) = ApplyMarkdownCap(mod.HealthChanges, fullMarkdown);
            foreach (var hc in visibleHealth)
            {
                Line(sb, $"- **Health `{EscapeInlineCode(hc.Field)}`:** `{FormatNullableScalar(hc.Before)}` -> `{FormatNullableScalar(hc.After)}`");
            }

            AppendOmittedBullet(sb, omittedHealth, "bot health change(s)");

            var (visibleExp, omittedExp) = ApplyMarkdownCap(mod.ExperienceChanges, fullMarkdown);
            foreach (var ec in visibleExp)
            {
                Line(sb, $"- **Experience** {FormatJsonValueChange(ec.Path, ec, names, fullMarkdown)}");
            }

            AppendOmittedBullet(sb, omittedExp, "bot experience change(s)");

            var (visibleChances, omittedChances) = ApplyMarkdownCap(mod.ChanceChanges, fullMarkdown);
            foreach (var cc in visibleChances)
            {
                Line(sb, $"- **Chances `{EscapeInlineCode(cc.Field)}`:** `{FormatNullableScalar(cc.Before)}` -> `{FormatNullableScalar(cc.After)}`");
            }

            AppendOmittedBullet(sb, omittedChances, "bot chance change(s)");

            var (visiblePools, omittedPools) = ApplyMarkdownCap(
                mod.PoolChanges,
                fullMarkdown,
                static list => list
                    .OrderByDescending(static pc => GetBotPoolWeightMagnitude(pc))
                    .ThenBy(static pc => pc.PoolKind, StringComparer.Ordinal)
                    .ThenBy(static pc => pc.GroupKey, StringComparer.Ordinal)
                    .ThenBy(static pc => pc.ItemId));
            foreach (var pc in visiblePools)
            {
                var weightDesc = (pc.BeforeWeight, pc.AfterWeight) switch
                {
                    (null, { } aw) => $"added (weight={NumStr(aw)})",
                    ({ } bw, null) => $"removed (was weight={NumStr(bw)})",
                    ({ } bw, { } aw) => $"weight {NumStr(bw)} -> {NumStr(aw)}",
                    _ => "changed",
                };
                Line(sb, $"- **{EscapeInlineText(pc.PoolKind)} `{EscapeInlineCode(pc.GroupKey)}`:** {EscapeInlineText(pc.DisplayName)} (`{pc.ItemId.Value}`) {weightDesc}");
            }

            AppendOmittedBullet(sb, omittedPools, "bot pool change(s)");

            var (visibleMods, omittedMods) = ApplyMarkdownCap(
                mod.ModChanges,
                fullMarkdown,
                static list => list
                    .OrderByDescending(static mc => mc.ModItems.Added.Count + mc.ModItems.Removed.Count)
                    .ThenBy(static mc => mc.ParentItemId)
                    .ThenBy(static mc => mc.SlotName, StringComparer.Ordinal));
            foreach (var mc in visibleMods)
            {
                var modDetails = FormatMongoIdSetInlineDetails(mc.ModItems.Added, mc.ModItems.Removed, names, fullMarkdown);
                var suffix = modDetails.Length > 0 ? $" ({modDetails})" : string.Empty;
                Line(sb, $"- **Mods** {EscapeInlineText(mc.ParentDisplayName)} (`{mc.ParentItemId.Value}`) `{EscapeInlineCode(mc.SlotName)}`: +{IntStr(mc.ModItems.Added.Count)} / -{IntStr(mc.ModItems.Removed.Count)}{suffix}");
            }

            AppendOmittedBullet(sb, omittedMods, "bot mod slot change(s)");

            var (visibleGen, omittedGen) = ApplyMarkdownCap(mod.GenerationWeightChanges, fullMarkdown);
            foreach (var gc in visibleGen)
            {
                Line(sb, $"- **Generation `{EscapeInlineCode(gc.Field)}`:** `{FormatNullableScalar(gc.Before)}` -> `{FormatNullableScalar(gc.After)}`");
            }

            AppendOmittedBullet(sb, omittedGen, "bot generation weight change(s)");

            var (visibleSkills, omittedSkills) = ApplyMarkdownCap(mod.SkillChanges, fullMarkdown);
            foreach (var sc in visibleSkills)
            {
                Line(sb, $"- **Skills `{EscapeInlineCode(sc.Field)}`:** `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
            }

            AppendOmittedBullet(sb, omittedSkills, "bot skill change(s)");
        }

        if (omittedModifiedTypes > 0)
        {
            Line(sb);
            Line(sb, $"_... {IntStr(omittedModifiedTypes)} more modified bot type(s) omitted (pass `--full` to expand)._");
        }
    }

    private static double GetBotPoolWeightMagnitude(BotPoolItemDelta delta) =>
        (delta.BeforeWeight, delta.AfterWeight) switch
        {
            ({ } bw, { } aw) => Math.Abs(aw - bw),
            (null, { } aw) => Math.Abs(aw),
            ({ } bw, null) => Math.Abs(bw),
            _ => 0.0,
        };
}
