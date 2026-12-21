using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Loading;

internal sealed class CanonicalLootTreeComparer :
    IEqualityComparer<IReadOnlyList<CanonicalLootItemNode>>,
    IComparer<IReadOnlyList<CanonicalLootItemNode>>,
    IComparer<CanonicalLootItemNode>
{
    public static readonly CanonicalLootTreeComparer Instance = new();

    public bool Equals(IReadOnlyList<CanonicalLootItemNode>? x, IReadOnlyList<CanonicalLootItemNode>? y)
    {
        if (ReferenceEquals(x, y))
        {
            return true;
        }

        if (x is null || y is null || x.Count != y.Count)
        {
            return false;
        }

        for (var i = 0; i < x.Count; i++)
        {
            if (!NodesEqual(x[i], y[i]))
            {
                return false;
            }
        }

        return true;
    }

    public int GetHashCode(IReadOnlyList<CanonicalLootItemNode> obj)
    {
        var hc = new HashCode();
        hc.Add(obj.Count);
        for (var i = 0; i < obj.Count; i++)
        {
            AddNodeHash(ref hc, obj[i]);
        }

        return hc.ToHashCode();
    }

    public int Compare(IReadOnlyList<CanonicalLootItemNode>? x, IReadOnlyList<CanonicalLootItemNode>? y)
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

        var min = Math.Min(x.Count, y.Count);
        for (var i = 0; i < min; i++)
        {
            var c = Compare(x[i], y[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return x.Count.CompareTo(y.Count);
    }

    public int Compare(CanonicalLootItemNode? x, CanonicalLootItemNode? y)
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

        var c = string.CompareOrdinal(x.SlotId, y.SlotId);
        if (c != 0)
        {
            return c;
        }

        c = x.Tpl.CompareTo(y.Tpl);
        if (c != 0)
        {
            return c;
        }

        c = x.StackCount.CompareTo(y.StackCount);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.FireMode, y.FireMode);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.Folded, y.Folded);
        return c != 0 ? c : Compare(x.Children, y.Children);
    }

    private bool NodesEqual(CanonicalLootItemNode a, CanonicalLootItemNode b) =>
        string.Equals(a.SlotId, b.SlotId, StringComparison.Ordinal)
        && a.Tpl == b.Tpl
        && a.StackCount == b.StackCount
        && string.Equals(a.FireMode, b.FireMode, StringComparison.Ordinal)
        && a.Folded == b.Folded
        && Equals(a.Children, b.Children);

    private static void AddNodeHash(ref HashCode hc, CanonicalLootItemNode node)
    {
        hc.Add(node.SlotId, StringComparer.Ordinal);
        hc.Add(node.Tpl);
        hc.Add(node.StackCount);
        hc.Add(node.FireMode, StringComparer.Ordinal);
        hc.Add(node.Folded);
        hc.Add(node.Children.Count);
        for (var i = 0; i < node.Children.Count; i++)
        {
            AddNodeHash(ref hc, node.Children[i]);
        }
    }
}

internal sealed class StaticWeaponEntryComparer : IComparer<StaticWeaponEntry>
{
    public static readonly StaticWeaponEntryComparer Instance = new();

    public int Compare(StaticWeaponEntry? x, StaticWeaponEntry? y)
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

        var c = x.RootTpl.CompareTo(y.RootTpl);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.FireMode, y.FireMode);
        return c != 0 ? c : CanonicalLootTreeComparer.Instance.Compare(x.Children, y.Children);
    }
}

internal sealed class BossSupportEntryComparer : IComparer<BossSupportEntry>
{
    public static readonly BossSupportEntryComparer Instance = new();

    public int Compare(BossSupportEntry? x, BossSupportEntry? y)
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

        var c = string.CompareOrdinal(x.BossEscortType, y.BossEscortType);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.BossEscortAmount, y.BossEscortAmount);
        if (c != 0)
        {
            return c;
        }

        return CompareStringLists(x.BossEscortDifficult, y.BossEscortDifficult);
    }

    internal static int CompareStringLists(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var min = Math.Min(left.Count, right.Count);
        for (var i = 0; i < min; i++)
        {
            var c = string.CompareOrdinal(left[i], right[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return left.Count.CompareTo(right.Count);
    }
}

internal sealed class BossSpawnEntryComparer : IComparer<BossSpawnEntry>
{
    public static readonly BossSpawnEntryComparer Instance = new();

    public int Compare(BossSpawnEntry? x, BossSpawnEntry? y)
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

        var c = string.CompareOrdinal(x.BossName, y.BossName);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.BossZone, y.BossZone);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.TriggerId, y.TriggerId);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.TriggerName, y.TriggerName);
        if (c != 0)
        {
            return c;
        }

        c = x.BossChance.CompareTo(y.BossChance);
        if (c != 0)
        {
            return c;
        }

        c = x.Time.CompareTo(y.Time);
        if (c != 0)
        {
            return c;
        }

        c = x.Delay.CompareTo(y.Delay);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.BossDifficult, y.BossDifficult);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.BossEscortType, y.BossEscortType);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.BossEscortDifficult, y.BossEscortDifficult);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.BossEscortAmount, y.BossEscortAmount);
        if (c != 0)
        {
            return c;
        }

        c = x.ForceSpawn.CompareTo(y.ForceSpawn);
        if (c != 0)
        {
            return c;
        }

        c = x.IgnoreMaxBots.CompareTo(y.IgnoreMaxBots);
        if (c != 0)
        {
            return c;
        }

        c = x.RandomTimeSpawn.CompareTo(y.RandomTimeSpawn);
        if (c != 0)
        {
            return c;
        }

        c = x.DependKarma.CompareTo(y.DependKarma);
        if (c != 0)
        {
            return c;
        }

        c = x.DependKarmaPvE.CompareTo(y.DependKarmaPvE);
        if (c != 0)
        {
            return c;
        }

        c = BossSupportEntryComparer.CompareStringLists(x.SpawnModes, y.SpawnModes);
        if (c != 0)
        {
            return c;
        }

        var minSup = Math.Min(x.Supports.Count, y.Supports.Count);
        for (var i = 0; i < minSup; i++)
        {
            c = BossSupportEntryComparer.Instance.Compare(x.Supports[i], y.Supports[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return x.Supports.Count.CompareTo(y.Supports.Count);
    }
}

internal sealed class LocationExitEntryComparer : IComparer<LocationExitEntry>
{
    public static readonly LocationExitEntryComparer Instance = new();

    public int Compare(LocationExitEntry? x, LocationExitEntry? y)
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

        var c = string.CompareOrdinal(x.Name, y.Name);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.Side, y.Side);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.SptName, y.SptName);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.EntryPoints, y.EntryPoints);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.PassageRequirement, y.PassageRequirement);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.ExfiltrationType, y.ExfiltrationType);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.RequiredItemId, y.RequiredItemId);
        if (c != 0)
        {
            return c;
        }

        c = x.Count.CompareTo(y.Count);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.CountPvE, y.CountPvE);
        if (c != 0)
        {
            return c;
        }

        c = x.Chance.CompareTo(y.Chance);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.ChancePvE, y.ChancePvE);
        if (c != 0)
        {
            return c;
        }

        c = x.ExfiltrationTime.CompareTo(y.ExfiltrationTime);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.ExfiltrationTimePvE, y.ExfiltrationTimePvE);
        if (c != 0)
        {
            return c;
        }

        c = x.MinTime.CompareTo(y.MinTime);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.MinTimePvE, y.MinTimePvE);
        if (c != 0)
        {
            return c;
        }

        c = x.MaxTime.CompareTo(y.MaxTime);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.MaxTimePvE, y.MaxTimePvE);
        if (c != 0)
        {
            return c;
        }

        c = x.PlayersCount.CompareTo(y.PlayersCount);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.PlayersCountPvE, y.PlayersCountPvE);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.RequirementTip, y.RequirementTip);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.RequiredSlot, y.RequiredSlot);
        return c != 0 ? c : x.EventAvailable.CompareTo(y.EventAvailable);
    }
}

internal sealed class SecretExitEntryComparer : IComparer<SecretExitEntry>
{
    public static readonly SecretExitEntryComparer Instance = new();

    public int Compare(SecretExitEntry? x, SecretExitEntry? y)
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

        var c = string.CompareOrdinal(x.Name, y.Name);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.ItemId, y.ItemId);
        if (c != 0)
        {
            return c;
        }

        c = x.EligibleForPmc.CompareTo(y.EligibleForPmc);
        if (c != 0)
        {
            return c;
        }

        c = x.EligibleForScav.CompareTo(y.EligibleForScav);
        if (c != 0)
        {
            return c;
        }

        c = x.ExfiltrationTime.CompareTo(y.ExfiltrationTime);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.ExfiltrationTimePvE, y.ExfiltrationTimePvE);
        return c != 0 ? c : x.EventAvailable.CompareTo(y.EventAvailable);
    }
}
