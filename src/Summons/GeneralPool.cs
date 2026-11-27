namespace MariesWonderland.Summons;

/// <summary>
/// The gacha "general pool": what a banner's non-featured items come from. Items listed as off (costumes and the weapons
/// that have no costume) are not in it, a weapon that comes with a costume follows that costume, and every other item is
/// in. Optionally its items refresh every <c>RefreshEveryMonths</c> months from <c>RefreshFrom</c>: an item released
/// after the last refresh waits for the next one. The rules live in the database (<see cref="GeneralPoolStore"/>); this
/// object holds the live, immutable copy (<see cref="Current"/>), replaced as a whole whenever they change.
/// </summary>
public sealed class GeneralPool
{
    private volatile GeneralPoolRules _rules;

    public GeneralPool() : this([], [])
    {
    }

    public GeneralPool(IEnumerable<int> offCostumes, IEnumerable<int> offWeapons, DateTimeOffset? refreshFrom = null, int refreshEveryMonths = 0)
    {
        _rules = new GeneralPoolRules(offCostumes.ToHashSet(), offWeapons.ToHashSet(), refreshFrom, refreshEveryMonths, 0);
    }

    /// <summary>The rules now; read once per pool build so a change can't land halfway through.</summary>
    public GeneralPoolRules Current => _rules;

    /// <summary>Replaces the rules.</summary>
    public void ReplaceRules(IEnumerable<int> offCostumes, IEnumerable<int> offWeapons, DateTimeOffset? refreshFrom, int refreshEveryMonths)
        => _rules = new GeneralPoolRules(offCostumes.ToHashSet(), offWeapons.ToHashSet(), refreshFrom, refreshEveryMonths, _rules.Version + 1);
}

/// <summary>An immutable copy of the general pool's rules.</summary>
public sealed record GeneralPoolRules(IReadOnlySet<int> OffCostumes, IReadOnlySet<int> OffWeapons, DateTimeOffset? RefreshFrom, int RefreshEveryMonths, int Version)
{
    public bool IsCostumeOff(int costumeId) => OffCostumes.Contains(costumeId);

    public bool IsWeaponOff(int weaponId) => OffWeapons.Contains(weaponId);

    /// <summary>The moment the pool of a banner starting at <paramref name="startMs"/> was last refreshed: items released later are not in it.</summary>
    public long CutoffFor(long startMs)
    {
        if (RefreshFrom is not { } from || RefreshEveryMonths <= 0 || startMs <= 0 || startMs < from.ToUnixTimeMilliseconds())
        {
            return startMs;
        }

        DateTimeOffset cutoff = from;
        while (cutoff.AddMonths(RefreshEveryMonths).ToUnixTimeMilliseconds() <= startMs)
        {
            cutoff = cutoff.AddMonths(RefreshEveryMonths);
        }

        return cutoff.ToUnixTimeMilliseconds();
    }
}
