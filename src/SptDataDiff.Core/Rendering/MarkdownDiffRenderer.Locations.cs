using System.Text;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Rendering;

public static partial class MarkdownDiffRenderer
{
    private static void RenderLocationsSection(
        StringBuilder sb,
        LocationsDiffSection locations,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        Line(sb, "## Locations");

        if (locations.AddedMaps.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Maps");
            Line(sb);
            var (visibleAddedMaps, omittedAddedMaps) = ApplyMarkdownCap(locations.AddedMaps, fullMarkdown);
            foreach (var m in visibleAddedMaps)
            {
                Line(sb, $"- **{EscapeInlineText(m.DisplayName)}** (`{EscapeInlineCode(m.MapKey)}`, enabled: {BoolStr(m.Enabled)})");
            }

            AppendOmittedBullet(sb, omittedAddedMaps, "Added Maps entry(s)");
        }

        if (locations.RemovedMaps.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Maps");
            Line(sb);
            var (visibleRemovedMaps, omittedRemovedMaps) = ApplyMarkdownCap(locations.RemovedMaps, fullMarkdown);
            foreach (var m in visibleRemovedMaps)
            {
                Line(sb, $"- **{EscapeInlineText(m.DisplayName)}** (`{EscapeInlineCode(m.MapKey)}`, enabled: {BoolStr(m.Enabled)})");
            }

            AppendOmittedBullet(sb, omittedRemovedMaps, "Removed Maps entry(s)");
        }

        foreach (var map in locations.ModifiedMaps)
        {
            Line(sb);
            Line(sb, $"### {EscapeInlineText(map.DisplayName)} (`{EscapeInlineCode(map.MapKey)}`)");
            Line(sb);

            if (map.Base is { HasChanges: true } baseDiff)
            {
                foreach (var sc in baseDiff.ScalarChanges)
                {
                    Line(sb, $"- **Base `{EscapeInlineCode(sc.Field)}`:** {FormatScalarValue(sc.Before, names)} -> {FormatScalarValue(sc.After, names)}");
                }

                AppendMongoIdSetDiffBullet(sb, "Base AccessKeys", baseDiff.AccessKeys, names, fullMarkdown);
                AppendMongoIdSetDiffBullet(sb, "Base AccessKeysPvE", baseDiff.AccessKeysPvE, names, fullMarkdown);

                foreach (var modeDiff in baseDiff.AccessRequirements)
                {
                    foreach (var a in modeDiff.Added)
                    {
                        Line(
                            sb,
                            $"- **Base AccessRequirements `{EscapeInlineCode(modeDiff.Mode)}` [Added]** {EscapeInlineText(a.DisplayName)} (`{a.ItemId.Value}`) x{IntStr(a.Count)}");
                    }

                    foreach (var r in modeDiff.Removed)
                    {
                        Line(
                            sb,
                            $"- **Base AccessRequirements `{EscapeInlineCode(modeDiff.Mode)}` [Removed]** {EscapeInlineText(r.DisplayName)} (`{r.ItemId.Value}`) x{IntStr(r.Count)}");
                    }

                    foreach (var m in modeDiff.Modified)
                    {
                        Line(
                            sb,
                            $"- **Base AccessRequirements `{EscapeInlineCode(modeDiff.Mode)}` [Modified]** {EscapeInlineText(m.DisplayName)} (`{m.ItemId.Value}`): count {IntStr(m.BeforeCount)} -> {IntStr(m.AfterCount)}");
                    }
                }
            }

            if (map.StaticLoot is { HasChanges: true } sl)
            {
                var (visibleAddedCont, omittedAddedCont) = ApplyMarkdownCap(
                    sl.AddedContainers,
                    fullMarkdown,
                    static list => list.OrderByDescending(static c => c.Items.Count).ThenBy(static c => c.ContainerId));
                foreach (var ac in visibleAddedCont)
                {
                    Line(sb, $"- **StaticLoot [Added Container]** {EscapeInlineText(ac.ContainerDisplayName)} (`{ac.ContainerId.Value}`): avg items/container={NumStr(ac.ExpectedItemCount)}, pool entries={IntStr(ac.Items.Count)}");
                }

                AppendOmittedBullet(sb, omittedAddedCont, "StaticLoot [Added Container] entry(s)");

                var (visibleRemovedCont, omittedRemovedCont) = ApplyMarkdownCap(
                    sl.RemovedContainers,
                    fullMarkdown,
                    static list => list.OrderByDescending(static c => c.Items.Count).ThenBy(static c => c.ContainerId));
                foreach (var rc in visibleRemovedCont)
                {
                    Line(sb, $"- **StaticLoot [Removed Container]** {EscapeInlineText(rc.ContainerDisplayName)} (`{rc.ContainerId.Value}`)");
                }

                AppendOmittedBullet(sb, omittedRemovedCont, "StaticLoot [Removed Container] entry(s)");

                var (visibleModCont, omittedModCont) = ApplyMarkdownCap(
                    sl.ModifiedContainers,
                    fullMarkdown,
                    static list => list
                        .OrderByDescending(static c => c.AddedItems.Count + c.RemovedItems.Count + c.ModifiedItems.Count)
                        .ThenBy(static c => c.ContainerId));
                foreach (var mc in visibleModCont)
                {
                    Line(
                        sb,
                        $"- **StaticLoot [Modified Container]** {EscapeInlineText(mc.ContainerDisplayName)} (`{mc.ContainerId.Value}`): avg items/container {NumStr(mc.BeforeExpectedItemCount)} -> {NumStr(mc.AfterExpectedItemCount)}, pool weight {NumStr(mc.BeforeTotalPoolWeight)} -> {NumStr(mc.AfterTotalPoolWeight)}");

                    var (visibleAddedItems, omittedAddedItems) = ApplyMarkdownCap(
                        mc.AddedItems,
                        fullMarkdown,
                        static list => list
                            .OrderByDescending(static i => i.Share)
                            .ThenByDescending(static i => i.RelativeProbability)
                            .ThenBy(static i => i.ItemId));
                    foreach (var ai in visibleAddedItems)
                    {
                        Line(sb, $"  - **[Added]** {EscapeInlineText(ai.DisplayName)} (`{ai.ItemId.Value}`): weight={NumStr(ai.RelativeProbability)}, drop share={PctFromRatio(ai.Share)}");
                    }

                    AppendOmittedBullet(sb, omittedAddedItems, "StaticLoot [Added] item(s)", "  ");

                    var (visibleRemovedItems, omittedRemovedItems) = ApplyMarkdownCap(
                        mc.RemovedItems,
                        fullMarkdown,
                        static list => list
                            .OrderByDescending(static i => i.Share)
                            .ThenByDescending(static i => i.RelativeProbability)
                            .ThenBy(static i => i.ItemId));
                    foreach (var ri in visibleRemovedItems)
                    {
                        Line(sb, $"  - **[Removed]** {EscapeInlineText(ri.DisplayName)} (`{ri.ItemId.Value}`): was weight={NumStr(ri.RelativeProbability)}, drop share={PctFromRatio(ri.Share)}");
                    }

                    AppendOmittedBullet(sb, omittedRemovedItems, "StaticLoot [Removed] item(s)", "  ");

                    var (visibleModItems, omittedModItems) = ApplyMarkdownCap(
                        mc.ModifiedItems,
                        fullMarkdown,
                        static list => list
                            .OrderByDescending(static i => Math.Abs(i.After.Share - i.Before.Share))
                            .ThenByDescending(static i => Math.Abs(i.After.RelativeProbability - i.Before.RelativeProbability))
                            .ThenBy(static i => i.ItemId));
                    foreach (var mi in visibleModItems)
                    {
                        Line(
                            sb,
                            $"  - **[Modified]** {EscapeInlineText(mi.DisplayName)} (`{mi.ItemId.Value}`): weight {NumStr(mi.Before.RelativeProbability)} -> {NumStr(mi.After.RelativeProbability)}, drop share {PctFromRatio(mi.Before.Share)} -> {PctFromRatio(mi.After.Share)}");
                    }

                    AppendOmittedBullet(sb, omittedModItems, "StaticLoot [Modified] item(s)", "  ");
                }

                AppendOmittedBullet(sb, omittedModCont, "StaticLoot [Modified Container] entry(s)");
            }

            if (map.StaticAmmo is { HasChanges: true } sa)
            {
                var (visibleAddedCal, omittedAddedCal) = ApplyMarkdownCap(sa.AddedCalibers, fullMarkdown);
                foreach (var ac in visibleAddedCal)
                {
                    Line(sb, $"- **StaticAmmo [Added Caliber]** `{EscapeInlineCode(ac.Caliber)}` ({IntStr(ac.Items.Count)} item(s))");
                }

                AppendOmittedBullet(sb, omittedAddedCal, "StaticAmmo [Added Caliber] entry(s)");

                var (visibleRemovedCal, omittedRemovedCal) = ApplyMarkdownCap(sa.RemovedCalibers, fullMarkdown);
                foreach (var rc in visibleRemovedCal)
                {
                    Line(sb, $"- **StaticAmmo [Removed Caliber]** `{EscapeInlineCode(rc.Caliber)}`");
                }

                AppendOmittedBullet(sb, omittedRemovedCal, "StaticAmmo [Removed Caliber] entry(s)");

                var (visibleModCal, omittedModCal) = ApplyMarkdownCap(sa.ModifiedCalibers, fullMarkdown);
                foreach (var mc in visibleModCal)
                {
                    Line(sb, $"- **StaticAmmo [Modified Caliber]** `{EscapeInlineCode(mc.Caliber)}`: +{IntStr(mc.AddedItems.Count)} / -{IntStr(mc.RemovedItems.Count)} / ~{IntStr(mc.ModifiedItems.Count)}");
                }

                AppendOmittedBullet(sb, omittedModCal, "StaticAmmo [Modified Caliber] entry(s)");
            }

            if (map.LooseLoot is { HasChanges: true } ll)
            {
                var (visibleAdded, omittedAdded) = ApplyMarkdownCap(
                    ll.AddedSpawnpoints,
                    fullMarkdown,
                    static list => list
                        .OrderByDescending(static sp => sp.Summary.ExpectedSpawns)
                        .ThenByDescending(static sp => sp.Summary.ExpectedUnits)
                        .ThenByDescending(static sp => sp.Summary.SpawnpointCount)
                        .ThenBy(static sp => sp.ItemId),
                    DefaultLooseLootMarkdownCap);

                foreach (var sp in visibleAdded)
                {
                    Line(sb, $"- **LooseLoot [Added]** {EscapeInlineText(sp.DisplayName)} (`{sp.ItemId.Value}`): points={IntStr(sp.Summary.SpawnpointCount)}, avg spawns={NumStr(sp.Summary.ExpectedSpawns)}, avg units={NumStr(sp.Summary.ExpectedUnits)}");
                }

                AppendOmittedBullet(sb, omittedAdded, "LooseLoot [Added] spawnpoint item(s)");

                var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(
                    ll.RemovedSpawnpoints,
                    fullMarkdown,
                    static list => list
                        .OrderByDescending(static sp => sp.Summary.ExpectedSpawns)
                        .ThenByDescending(static sp => sp.Summary.ExpectedUnits)
                        .ThenByDescending(static sp => sp.Summary.SpawnpointCount)
                        .ThenBy(static sp => sp.ItemId),
                    DefaultLooseLootMarkdownCap);

                foreach (var sp in visibleRemoved)
                {
                    Line(sb, $"- **LooseLoot [Removed]** {EscapeInlineText(sp.DisplayName)} (`{sp.ItemId.Value}`): was points={IntStr(sp.Summary.SpawnpointCount)}, avg spawns={NumStr(sp.Summary.ExpectedSpawns)}");
                }

                AppendOmittedBullet(sb, omittedRemoved, "LooseLoot [Removed] spawnpoint item(s)");

                var (visibleModified, omittedModified) = ApplyMarkdownCap(
                    ll.ModifiedSpawnpoints,
                    fullMarkdown,
                    static list => list
                        .OrderByDescending(static sp => Math.Abs(sp.After.ExpectedSpawns - sp.Before.ExpectedSpawns))
                        .ThenByDescending(static sp => Math.Abs(sp.After.ExpectedUnits - sp.Before.ExpectedUnits))
                        .ThenByDescending(static sp => Math.Abs(sp.After.SpawnpointCount - sp.Before.SpawnpointCount))
                        .ThenBy(static sp => sp.ItemId),
                    DefaultLooseLootMarkdownCap);

                foreach (var sp in visibleModified)
                {
                    Line(
                        sb,
                        $"- **LooseLoot [Modified]** {EscapeInlineText(sp.DisplayName)} (`{sp.ItemId.Value}`): points {IntStr(sp.Before.SpawnpointCount)} -> {IntStr(sp.After.SpawnpointCount)}, avg spawns {NumStr(sp.Before.ExpectedSpawns)} -> {NumStr(sp.After.ExpectedSpawns)}, avg units {NumStr(sp.Before.ExpectedUnits)} -> {NumStr(sp.After.ExpectedUnits)}");
                }

                AppendOmittedBullet(sb, omittedModified, "LooseLoot [Modified] spawnpoint item(s)");

                var (visibleAddedForced, omittedAddedForced) = ApplyMarkdownCap(ll.AddedForced, fullMarkdown);
                foreach (var fp in visibleAddedForced)
                {
                    Line(sb, $"- **ForcedLoot [Added]** {EscapeInlineText(fp.DisplayName)} (`{fp.ItemId.Value}`): points={IntStr(fp.Summary.PointCount)}, avg spawns={NumStr(fp.Summary.ExpectedSpawns)}");
                }

                AppendOmittedBullet(sb, omittedAddedForced, "ForcedLoot [Added] item(s)");

                var (visibleRemovedForced, omittedRemovedForced) = ApplyMarkdownCap(ll.RemovedForced, fullMarkdown);
                foreach (var fp in visibleRemovedForced)
                {
                    Line(sb, $"- **ForcedLoot [Removed]** {EscapeInlineText(fp.DisplayName)} (`{fp.ItemId.Value}`): was points={IntStr(fp.Summary.PointCount)}");
                }

                AppendOmittedBullet(sb, omittedRemovedForced, "ForcedLoot [Removed] item(s)");

                var (visibleModForced, omittedModForced) = ApplyMarkdownCap(ll.ModifiedForced, fullMarkdown);
                foreach (var fp in visibleModForced)
                {
                    Line(sb, $"- **ForcedLoot [Modified]** {EscapeInlineText(fp.DisplayName)} (`{fp.ItemId.Value}`): avg spawns {NumStr(fp.Before.ExpectedSpawns)} -> {NumStr(fp.After.ExpectedSpawns)}");
                }

                AppendOmittedBullet(sb, omittedModForced, "ForcedLoot [Modified] item(s)");
            }

            if (map.StaticContainers is { HasChanges: true } scDiff)
            {
                var (visibleWeapons, omittedWeapons) = ApplyMarkdownCap(scDiff.WeaponDeltas, fullMarkdown);
                foreach (var wd in visibleWeapons)
                {
                    Line(sb, $"- **StaticWeapons** {EscapeInlineText(wd.DisplayName)} (`{wd.Weapon.RootTpl.Value}`): count {IntStr(wd.BeforeCount)} -> {IntStr(wd.AfterCount)}");
                }

                AppendOmittedBullet(sb, omittedWeapons, "StaticWeapons entry(s)");

                var (visibleAddedSc, omittedAddedSc) = ApplyMarkdownCap(scDiff.AddedContainers, fullMarkdown);
                foreach (var ac in visibleAddedSc)
                {
                    Line(sb, $"- **StaticContainers [Added]** {EscapeInlineText(ac.DisplayName)} (`{ac.ContainerId.Value}`): containers={IntStr(ac.Summary.TotalCount)}, expected active={NumStr(ac.Summary.SumProbability)}");
                }

                AppendOmittedBullet(sb, omittedAddedSc, "StaticContainers [Added] entry(s)");

                var (visibleRemovedSc, omittedRemovedSc) = ApplyMarkdownCap(scDiff.RemovedContainers, fullMarkdown);
                foreach (var rc in visibleRemovedSc)
                {
                    Line(sb, $"- **StaticContainers [Removed]** {EscapeInlineText(rc.DisplayName)} (`{rc.ContainerId.Value}`): was containers={IntStr(rc.Summary.TotalCount)}");
                }

                AppendOmittedBullet(sb, omittedRemovedSc, "StaticContainers [Removed] entry(s)");

                var (visibleModSc, omittedModSc) = ApplyMarkdownCap(scDiff.ModifiedContainers, fullMarkdown);
                foreach (var mc in visibleModSc)
                {
                    Line(
                        sb,
                        $"- **StaticContainers [Modified]** {EscapeInlineText(mc.DisplayName)} (`{mc.ContainerId.Value}`): containers {IntStr(mc.Before.TotalCount)} -> {IntStr(mc.After.TotalCount)}, expected active {NumStr(mc.Before.SumProbability)} -> {NumStr(mc.After.SumProbability)}");
                }

                AppendOmittedBullet(sb, omittedModSc, "StaticContainers [Modified] entry(s)");

                var (visibleForcedSc, omittedForcedSc) = ApplyMarkdownCap(scDiff.ForcedDeltas, fullMarkdown);
                foreach (var fd in visibleForcedSc)
                {
                    var containerLabel = fd.ContainerDisplayName is { Length: > 0 } cn
                        ? $" in {EscapeInlineText(cn)}"
                        : string.Empty;
                    Line(sb, $"- **StaticForced** {EscapeInlineText(fd.ItemDisplayName)} (`{fd.Forced.ItemTpl.Value}`){containerLabel}: count {IntStr(fd.BeforeCount)} -> {IntStr(fd.AfterCount)}");
                }

                AppendOmittedBullet(sb, omittedForcedSc, "StaticForced entry(s)");
            }

            if (map.BossSpawns is { HasChanges: true } bossDiff)
            {
                AppendBossSpawnsDiff(sb, bossDiff, fullMarkdown);
            }

            if (map.Extracts is { HasChanges: true } extDiff)
            {
                AppendExitListDiff(sb, "Exit", extDiff.Exits, fullMarkdown);
                AppendSecretExitListDiff(sb, extDiff.SecretExits, fullMarkdown);
                AppendExitListDiff(sb, "AllExtracts", extDiff.AllExtracts, fullMarkdown);
            }
        }
    }

    private static void AppendBossSpawnsDiff(StringBuilder sb, BossSpawnsDiff bossDiff, bool fullMarkdown)
    {
        var (visibleAdded, omittedAdded) = ApplyMarkdownCap(bossDiff.Added, fullMarkdown);
        foreach (var a in visibleAdded)
        {
            Line(
                sb,
                $"- **BossSpawn [Added]** `{EscapeInlineCode(a.BossName)}` ({FormatBossSpawnContext(a)}): chance={NumStr(a.BossChance)}%, escort=`{EscapeInlineCode(a.BossEscortType)}` x`{EscapeInlineCode(a.BossEscortAmount)}`, supports={IntStr(a.Supports.Count)}");
        }

        AppendOmittedBullet(sb, omittedAdded, "BossSpawn [Added] entry(s)");

        var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(bossDiff.Removed, fullMarkdown);
        foreach (var r in visibleRemoved)
        {
            Line(
                sb,
                $"- **BossSpawn [Removed]** `{EscapeInlineCode(r.BossName)}` ({FormatBossSpawnContext(r)}): was chance={NumStr(r.BossChance)}%, escort=`{EscapeInlineCode(r.BossEscortType)}` x`{EscapeInlineCode(r.BossEscortAmount)}`, supports={IntStr(r.Supports.Count)}");
        }

        AppendOmittedBullet(sb, omittedRemoved, "BossSpawn [Removed] entry(s)");

        var (visibleModified, omittedModified) = ApplyMarkdownCap(bossDiff.Modified, fullMarkdown);
        foreach (var m in visibleModified)
        {
            Line(
                sb,
                $"- **BossSpawn [Modified]** `{EscapeInlineCode(m.After.BossName)}` ({FormatBossSpawnContext(m.After)}): {FormatBossSpawnDeltaSummary(m.Before, m.After)}");
        }

        AppendOmittedBullet(sb, omittedModified, "BossSpawn [Modified] entry(s)");
    }

    private static string FormatBossSpawnContext(BossSpawnEntry spawn)
    {
        var zone = string.IsNullOrEmpty(spawn.BossZone) ? "any" : EscapeInlineText(spawn.BossZone);
        return string.IsNullOrEmpty(spawn.TriggerId)
            ? $"zone={zone}"
            : $"zone={zone}, trigger={EscapeInlineText(spawn.TriggerId)}";
    }

    private static string FormatBossSpawnDeltaSummary(BossSpawnEntry before, BossSpawnEntry after)
    {
        var parts = new List<string>();
        if (Math.Abs(before.BossChance - after.BossChance) >= 1e-9)
        {
            parts.Add($"chance {NumStr(before.BossChance)}% -> {NumStr(after.BossChance)}%");
        }

        if (!string.Equals(before.BossDifficult, after.BossDifficult, StringComparison.Ordinal))
        {
            parts.Add($"difficulty `{EscapeInlineCode(before.BossDifficult)}` -> `{EscapeInlineCode(after.BossDifficult)}`");
        }

        if (!string.Equals(before.BossEscortType, after.BossEscortType, StringComparison.Ordinal)
            || !string.Equals(before.BossEscortAmount, after.BossEscortAmount, StringComparison.Ordinal)
            || !string.Equals(before.BossEscortDifficult, after.BossEscortDifficult, StringComparison.Ordinal))
        {
            parts.Add($"escort `{EscapeInlineCode(before.BossEscortType)}` x`{EscapeInlineCode(before.BossEscortAmount)}` -> `{EscapeInlineCode(after.BossEscortType)}` x`{EscapeInlineCode(after.BossEscortAmount)}`");
        }

        if (Math.Abs(before.Time - after.Time) >= 1e-9)
        {
            parts.Add($"time {NumStr(before.Time)} -> {NumStr(after.Time)}");
        }

        if (Math.Abs(before.Delay - after.Delay) >= 1e-9)
        {
            parts.Add($"delay {NumStr(before.Delay)} -> {NumStr(after.Delay)}");
        }

        if (before.ForceSpawn != after.ForceSpawn)
        {
            parts.Add($"forceSpawn {BoolStr(before.ForceSpawn)} -> {BoolStr(after.ForceSpawn)}");
        }

        if (before.IgnoreMaxBots != after.IgnoreMaxBots)
        {
            parts.Add($"ignoreMaxBots {BoolStr(before.IgnoreMaxBots)} -> {BoolStr(after.IgnoreMaxBots)}");
        }

        if (before.RandomTimeSpawn != after.RandomTimeSpawn)
        {
            parts.Add($"randomTimeSpawn {BoolStr(before.RandomTimeSpawn)} -> {BoolStr(after.RandomTimeSpawn)}");
        }

        if (before.DependKarma != after.DependKarma)
        {
            parts.Add($"dependKarma {BoolStr(before.DependKarma)} -> {BoolStr(after.DependKarma)}");
        }

        if (before.DependKarmaPvE != after.DependKarmaPvE)
        {
            parts.Add($"dependKarmaPvE {BoolStr(before.DependKarmaPvE)} -> {BoolStr(after.DependKarmaPvE)}");
        }

        if (!string.Equals(before.TriggerName, after.TriggerName, StringComparison.Ordinal))
        {
            parts.Add($"triggerName `{EscapeInlineCode(before.TriggerName)}` -> `{EscapeInlineCode(after.TriggerName)}`");
        }

        if (!before.SpawnModes.SequenceEqual(after.SpawnModes, StringComparer.Ordinal))
        {
            parts.Add($"modes [{string.Join(", ", before.SpawnModes)}] -> [{string.Join(", ", after.SpawnModes)}]");
        }

        if (!BossSupportsEqualForRender(before.Supports, after.Supports))
        {
            parts.Add($"supports {FormatBossSupports(before.Supports)} -> {FormatBossSupports(after.Supports)}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "modified";
    }

    private static bool BossSupportsEqualForRender(IReadOnlyList<BossSupportEntry> left, IReadOnlyList<BossSupportEntry> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].BossEscortType, right[i].BossEscortType, StringComparison.Ordinal)
                || !string.Equals(left[i].BossEscortAmount, right[i].BossEscortAmount, StringComparison.Ordinal)
                || !left[i].BossEscortDifficult.SequenceEqual(right[i].BossEscortDifficult, StringComparer.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string FormatBossSupports(IReadOnlyList<BossSupportEntry> supports) =>
        supports.Count == 0
            ? "[]"
            : $"[{string.Join("; ", supports.Select(static s => $"{EscapeInlineText(s.BossEscortType)} x{EscapeInlineText(s.BossEscortAmount)} ({string.Join("/", s.BossEscortDifficult)})"))}]";

    private static void AppendExitListDiff(StringBuilder sb, string label, LocationExitListDiff diff, bool fullMarkdown)
    {
        var (visibleAdded, omittedAdded) = ApplyMarkdownCap(diff.Added, fullMarkdown);
        foreach (var a in visibleAdded)
        {
            var sideTag = a.Exit.Side is { Length: > 0 } side ? $" [{EscapeInlineText(side)}]" : string.Empty;
            var itemTag = FormatOptionalExitItemTag(a.Exit.RequiredItemId, a.RequiredItemDisplayName, a.Exit.Count);
            Line(
                sb,
                $"- **{label} [Added]** `{EscapeInlineCode(a.Exit.Name)}`{sideTag}: chance={NumStr(a.Exit.Chance)}%, time={NumStr(a.Exit.ExfiltrationTime)}s{itemTag}");
        }

        AppendOmittedBullet(sb, omittedAdded, $"{label} [Added] entry(s)");

        var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(diff.Removed, fullMarkdown);
        foreach (var r in visibleRemoved)
        {
            var sideTag = r.Exit.Side is { Length: > 0 } side ? $" [{EscapeInlineText(side)}]" : string.Empty;
            var itemTag = FormatOptionalExitItemTag(r.Exit.RequiredItemId, r.RequiredItemDisplayName, r.Exit.Count);
            Line(
                sb,
                $"- **{label} [Removed]** `{EscapeInlineCode(r.Exit.Name)}`{sideTag}: was chance={NumStr(r.Exit.Chance)}%, time={NumStr(r.Exit.ExfiltrationTime)}s{itemTag}");
        }

        AppendOmittedBullet(sb, omittedRemoved, $"{label} [Removed] entry(s)");

        var (visibleModified, omittedModified) = ApplyMarkdownCap(diff.Modified, fullMarkdown);
        foreach (var m in visibleModified)
        {
            var sideTag = m.After.Side is { Length: > 0 } side ? $" [{EscapeInlineText(side)}]" : string.Empty;
            Line(
                sb,
                $"- **{label} [Modified]** `{EscapeInlineCode(m.After.Name)}`{sideTag}: {FormatExitDeltaSummary(m)}");
        }

        AppendOmittedBullet(sb, omittedModified, $"{label} [Modified] entry(s)");
    }

    private static string FormatOptionalExitItemTag(MongoId? itemId, string? displayName, int count)
    {
        if (itemId is not { } id)
        {
            return string.Empty;
        }

        var countSuffix = count > 0 ? $" x{IntStr(count)}" : string.Empty;
        return $", item={EscapeInlineText(displayName ?? id.Value)} (`{id.Value}`){countSuffix}";
    }

    private static string FormatExitDeltaSummary(LocationExitModification mod)
    {
        var b = mod.Before;
        var a = mod.After;
        var parts = new List<string>();

        if (Math.Abs(b.Chance - a.Chance) >= 1e-9)
        {
            parts.Add($"chance {NumStr(b.Chance)}% -> {NumStr(a.Chance)}%");
        }

        if (NullableDoublesDiffer(b.ChancePvE, a.ChancePvE))
        {
            parts.Add($"chancePvE `{FormatNullableDoubleRender(b.ChancePvE)}` -> `{FormatNullableDoubleRender(a.ChancePvE)}`");
        }

        if (Math.Abs(b.ExfiltrationTime - a.ExfiltrationTime) >= 1e-9)
        {
            parts.Add($"time {NumStr(b.ExfiltrationTime)}s -> {NumStr(a.ExfiltrationTime)}s");
        }

        if (NullableDoublesDiffer(b.ExfiltrationTimePvE, a.ExfiltrationTimePvE))
        {
            parts.Add($"timePvE `{FormatNullableDoubleRender(b.ExfiltrationTimePvE)}` -> `{FormatNullableDoubleRender(a.ExfiltrationTimePvE)}`");
        }

        if (Math.Abs(b.MinTime - a.MinTime) >= 1e-9 || Math.Abs(b.MaxTime - a.MaxTime) >= 1e-9)
        {
            parts.Add($"window {NumStr(b.MinTime)}-{NumStr(b.MaxTime)}s -> {NumStr(a.MinTime)}-{NumStr(a.MaxTime)}s");
        }

        if (NullableDoublesDiffer(b.MinTimePvE, a.MinTimePvE) || NullableDoublesDiffer(b.MaxTimePvE, a.MaxTimePvE))
        {
            parts.Add($"windowPvE `{FormatNullableDoubleRender(b.MinTimePvE)}`..`{FormatNullableDoubleRender(b.MaxTimePvE)}` -> `{FormatNullableDoubleRender(a.MinTimePvE)}`..`{FormatNullableDoubleRender(a.MaxTimePvE)}`");
        }

        if (b.RequiredItemId != a.RequiredItemId)
        {
            var bItem = b.RequiredItemId is { } bid ? $"{EscapeInlineText(mod.BeforeRequiredItemDisplayName ?? bid.Value)} (`{bid.Value}`)" : "`none`";
            var aItem = a.RequiredItemId is { } aid ? $"{EscapeInlineText(mod.AfterRequiredItemDisplayName ?? aid.Value)} (`{aid.Value}`)" : "`none`";
            parts.Add($"item {bItem} -> {aItem}");
        }
        else if (a.RequiredItemId is { } sameId && (b.Count != a.Count || b.CountPvE != a.CountPvE))
        {
            parts.Add($"item={EscapeInlineText(mod.AfterRequiredItemDisplayName ?? sameId.Value)} (`{sameId.Value}`)");
        }

        if (b.Count != a.Count)
        {
            parts.Add($"count {IntStr(b.Count)} -> {IntStr(a.Count)}");
        }

        if (b.CountPvE != a.CountPvE)
        {
            parts.Add($"countPvE `{FormatNullableIntRender(b.CountPvE)}` -> `{FormatNullableIntRender(a.CountPvE)}`");
        }

        if (!string.Equals(b.PassageRequirement, a.PassageRequirement, StringComparison.Ordinal))
        {
            parts.Add($"requirement `{EscapeInlineCode(b.PassageRequirement)}` -> `{EscapeInlineCode(a.PassageRequirement)}`");
        }

        if (!string.Equals(b.ExfiltrationType, a.ExfiltrationType, StringComparison.Ordinal))
        {
            parts.Add($"type `{EscapeInlineCode(b.ExfiltrationType)}` -> `{EscapeInlineCode(a.ExfiltrationType)}`");
        }

        if (!string.Equals(b.EntryPoints, a.EntryPoints, StringComparison.Ordinal))
        {
            parts.Add($"entryPoints `{EscapeInlineCode(b.EntryPoints)}` -> `{EscapeInlineCode(a.EntryPoints)}`");
        }

        if (!string.Equals(b.SptName, a.SptName, StringComparison.Ordinal))
        {
            parts.Add($"sptName `{FormatNullableScalar(b.SptName)}` -> `{FormatNullableScalar(a.SptName)}`");
        }

        if (!string.Equals(b.RequiredSlot, a.RequiredSlot, StringComparison.Ordinal))
        {
            parts.Add($"slot `{FormatNullableScalar(b.RequiredSlot)}` -> `{FormatNullableScalar(a.RequiredSlot)}`");
        }

        if (!string.Equals(b.RequirementTip, a.RequirementTip, StringComparison.Ordinal))
        {
            parts.Add($"tip `{EscapeInlineCode(b.RequirementTip)}` -> `{EscapeInlineCode(a.RequirementTip)}`");
        }

        if (b.PlayersCount != a.PlayersCount)
        {
            parts.Add($"players {IntStr(b.PlayersCount)} -> {IntStr(a.PlayersCount)}");
        }

        if (b.PlayersCountPvE != a.PlayersCountPvE)
        {
            parts.Add($"playersPvE `{FormatNullableIntRender(b.PlayersCountPvE)}` -> `{FormatNullableIntRender(a.PlayersCountPvE)}`");
        }

        if (b.EventAvailable != a.EventAvailable)
        {
            parts.Add($"eventAvailable {BoolStr(b.EventAvailable)} -> {BoolStr(a.EventAvailable)}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "modified";
    }

    private static void AppendSecretExitListDiff(StringBuilder sb, SecretExitListDiff diff, bool fullMarkdown)
    {
        var (visibleAdded, omittedAdded) = ApplyMarkdownCap(diff.Added, fullMarkdown);
        foreach (var a in visibleAdded)
        {
            var itemTag = a.Exit.ItemId is { } id
                ? $", item={EscapeInlineText(a.ItemDisplayName ?? id.Value)} (`{id.Value}`)"
                : string.Empty;
            Line(
                sb,
                $"- **SecretExit [Added]** `{EscapeInlineCode(a.Exit.Name)}`: time={NumStr(a.Exit.ExfiltrationTime)}s, pmc={BoolStr(a.Exit.EligibleForPmc)}, scav={BoolStr(a.Exit.EligibleForScav)}{itemTag}");
        }

        AppendOmittedBullet(sb, omittedAdded, "SecretExit [Added] entry(s)");

        var (visibleRemoved, omittedRemoved) = ApplyMarkdownCap(diff.Removed, fullMarkdown);
        foreach (var r in visibleRemoved)
        {
            var itemTag = r.Exit.ItemId is { } id
                ? $", item={EscapeInlineText(r.ItemDisplayName ?? id.Value)} (`{id.Value}`)"
                : string.Empty;
            Line(
                sb,
                $"- **SecretExit [Removed]** `{EscapeInlineCode(r.Exit.Name)}`: was time={NumStr(r.Exit.ExfiltrationTime)}s{itemTag}");
        }

        AppendOmittedBullet(sb, omittedRemoved, "SecretExit [Removed] entry(s)");

        var (visibleModified, omittedModified) = ApplyMarkdownCap(diff.Modified, fullMarkdown);
        foreach (var m in visibleModified)
        {
            Line(
                sb,
                $"- **SecretExit [Modified]** `{EscapeInlineCode(m.After.Name)}`: {FormatSecretExitDeltaSummary(m)}");
        }

        AppendOmittedBullet(sb, omittedModified, "SecretExit [Modified] entry(s)");
    }

    private static string FormatSecretExitDeltaSummary(SecretExitModification mod)
    {
        var b = mod.Before;
        var a = mod.After;
        var parts = new List<string>();

        if (b.ItemId != a.ItemId)
        {
            var bItem = b.ItemId is { } bid ? $"{EscapeInlineText(mod.BeforeItemDisplayName ?? bid.Value)} (`{bid.Value}`)" : "`none`";
            var aItem = a.ItemId is { } aid ? $"{EscapeInlineText(mod.AfterItemDisplayName ?? aid.Value)} (`{aid.Value}`)" : "`none`";
            parts.Add($"item {bItem} -> {aItem}");
        }
        else if (a.ItemId is { } sameId)
        {
            parts.Add($"item={EscapeInlineText(mod.AfterItemDisplayName ?? sameId.Value)} (`{sameId.Value}`)");
        }

        if (b.EligibleForPmc != a.EligibleForPmc)
        {
            parts.Add($"pmc {BoolStr(b.EligibleForPmc)} -> {BoolStr(a.EligibleForPmc)}");
        }

        if (b.EligibleForScav != a.EligibleForScav)
        {
            parts.Add($"scav {BoolStr(b.EligibleForScav)} -> {BoolStr(a.EligibleForScav)}");
        }

        if (Math.Abs(b.ExfiltrationTime - a.ExfiltrationTime) >= 1e-9)
        {
            parts.Add($"time {NumStr(b.ExfiltrationTime)}s -> {NumStr(a.ExfiltrationTime)}s");
        }

        if (NullableDoublesDiffer(b.ExfiltrationTimePvE, a.ExfiltrationTimePvE))
        {
            parts.Add($"timePvE `{FormatNullableDoubleRender(b.ExfiltrationTimePvE)}` -> `{FormatNullableDoubleRender(a.ExfiltrationTimePvE)}`");
        }

        if (b.EventAvailable != a.EventAvailable)
        {
            parts.Add($"eventAvailable {BoolStr(b.EventAvailable)} -> {BoolStr(a.EventAvailable)}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "modified";
    }
}
