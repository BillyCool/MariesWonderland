using MariesWonderland.Models.Type;

namespace MariesWonderland.Summons;

/// <summary>An item a summon can hand out. <see cref="PossessionType"/> is a <see cref="Models.Type.PossessionType"/> value.</summary>
public readonly record struct PoolItem(int PossessionType, int PossessionId, RarityType Rarity, int CharacterId = 0);

/// <summary>
/// The items of one tier (a rarity and kind) of a banner: the featured items, each with a fraction of the tier, and
/// the rest of the pool, which splits what the featured items leave over equally.
/// </summary>
public sealed class TierPool(IReadOnlyList<PoolItem> rest, IReadOnlyList<(PoolItem Item, double Share)> featured)
{
    public static readonly TierPool Empty = new([], []);

    public IReadOnlyList<PoolItem> Rest { get; } = rest;

    public IReadOnlyList<(PoolItem Item, double Share)> Featured { get; } = featured;

    public bool IsEmpty => Rest.Count == 0 && Featured.Count == 0;

    /// <summary>
    /// The pool without the costumes in <paramref name="owned"/>; when that leaves nothing, the whole pool (a user who owns
    /// every costume of it gets a duplicate).
    /// </summary>
    public TierPool ExceptOwned(IReadOnlySet<int> owned)
    {
        TierPool left = new([.. Rest.Where(i => !owned.Contains(i.PossessionId))], [.. Featured.Where(f => !owned.Contains(f.Item.PossessionId))]);
        return left.IsEmpty ? this : left;
    }

    /// <summary>Picks an item; <paramref name="unit"/> is a number in [0, 1).</summary>
    public PoolItem PickItem(double unit, Random random)
    {
        double featuredTotal = Featured.Sum(f => f.Share);

        // With nothing else in the pool the featured items split the tier by their shares.
        double scale = Rest.Count == 0 ? featuredTotal : 1;
        double roll = unit * scale;
        foreach ((PoolItem item, double share) in Featured)
        {
            roll -= share;
            if (roll < 0)
            {
                return item;
            }
        }

        // Only featured items: with no shares at all they split the tier equally; otherwise a rounding left over at the
        // very end of the roll lands on the last one.
        if (Rest.Count == 0)
        {
            if (Featured.Count == 0)
            {
                throw new InvalidOperationException("The tier has no item to pick.");
            }
            return featuredTotal <= 0 ? Featured[random.Next(Featured.Count)].Item : Featured[^1].Item;
        }

        return Rest[random.Next(Rest.Count)];
    }
}
