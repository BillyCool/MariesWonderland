using MariesWonderland.Models.Type;

namespace MariesWonderland.Summons;

/// <summary>Whether a tier hands out a costume (which brings its paired weapon) or a weapon on its own.</summary>
public enum TierKind
{
    COSTUME,
    WEAPON
}

/// <summary>A tier of a banner: a rarity and kind, such as the 4-star costume tier.</summary>
public readonly record struct TierKey(RarityType Rarity, TierKind Kind)
{
    public override string ToString() => $"{Rarity} {Kind}";
}

/// <summary>One line of a rate table: how much of the odds a rarity and kind gets.</summary>
public sealed record RateTier(RarityType Rarity, TierKind Kind, double Weight)
{
    public TierKey Key => new(Rarity, Kind);
}

/// <summary>Where a guaranteed last summon draws from once its tier is rolled.</summary>
public enum GuaranteeSource
{
    /// <summary>The rolled tier, like any other summon.</summary>
    ANY,

    /// <summary>The featured costumes alone (the listed ones when there are any, else those of the rules).</summary>
    FEATURED,

    /// <summary>The listed featured costumes at their shares, and the costumes the rules add splitting what they leave.</summary>
    FEATURED_AND_RULES,

    /// <summary>The costumes the rules add alone, by the rules' weights.</summary>
    RULES
}

/// <summary>
/// What the last summon of a multi-summon is guaranteed to be: at least <see cref="Rarity"/> (the tiers below hand their
/// odds to the tiers of that rarity for that roll), only <see cref="Kind"/> when set, drawn from <see cref="From"/>
/// (anything other than <see cref="GuaranteeSource.ANY"/> needs <see cref="TierKind.COSTUME"/>).
/// </summary>
public sealed record SlotGuarantee(RarityType Rarity, TierKind? Kind = null, GuaranteeSource From = GuaranteeSource.ANY)
{
    /// <summary>The regular guarantee: 3-star or higher, of any kind.</summary>
    public static readonly SlotGuarantee ThreeStar = new(RarityType.S_RARE);
}

/// <summary>A named rate table (a preset): the odds of each rarity and kind. What the last summon is guaranteed to be is the banner's or phase's <see cref="SlotGuarantee"/>.</summary>
public sealed record RateProfile(string Name, IReadOnlyList<RateTier> Tiers, string Title = "")
{
    /// <summary>
    /// The tier a roll lands on. <paramref name="unit"/> is a number in [0, 1). With <paramref name="minRarity"/> the
    /// tiers below it give their odds to the tiers of exactly that rarity (in proportion to their own odds) and the
    /// higher tiers keep theirs, which is how a last slot of "3-star or higher" works in the real banners.
    /// </summary>
    public RateTier Roll(double unit, RarityType minRarity = 0, TierKind? onlyKind = null)
    {
        IReadOnlyList<RateTier> tiers = Effective(minRarity, onlyKind);
        double roll = unit * tiers.Sum(t => t.Weight);
        foreach (RateTier tier in tiers)
        {
            roll -= tier.Weight;
            if (roll < 0)
            {
                return tier;
            }
        }

        return tiers[^1];
    }

    /// <summary>The tiers and weights a roll uses, with or without a minimum rarity (and kind) for the slot.</summary>
    public IReadOnlyList<RateTier> Effective(RarityType minRarity = 0, TierKind? onlyKind = null)
    {
        List<RateTier> tiers = [.. Tiers.Where(t => t.Weight > 0)];
        if (minRarity > 0 && onlyKind != null && tiers.Any(t => t.Rarity >= minRarity && t.Kind == onlyKind))
        {
            // A last slot held to one kind (a 4-star costume for sure): only that kind's tiers at the minimum rarity or above can come up.
            return [.. tiers.Where(t => t.Rarity >= minRarity && t.Kind == onlyKind)];
        }

        if (minRarity > 0)
        {
            double freed = tiers.Where(t => t.Rarity < minRarity).Sum(t => t.Weight);
            double atMinimum = tiers.Where(t => t.Rarity == minRarity).Sum(t => t.Weight);
            if (tiers.Any(t => t.Rarity >= minRarity))
            {
                return [.. tiers
                    .Where(t => t.Rarity >= minRarity)
                    .Select(t => t.Rarity == minRarity && atMinimum > 0 ? t with { Weight = t.Weight + freed * t.Weight / atMinimum } : t)];
            }
        }

        return tiers;
    }
}

/// <summary>
/// A featured item of a banner. <see cref="Share"/> is its fraction (0 to 1) of its own tier (rarity and kind).
/// <see cref="PromotionOrder"/> is its place among the slides beside the banner art (0 = not shown). A costume always
/// comes with the weapon <see cref="CostumeWeaponPairs"/> links to it.
/// </summary>
public sealed record FeaturedItem(PossessionType PossessionType, int PossessionId, double Share, int PromotionOrder = 0);

/// <summary>
/// A rule that features every summonable costume of the given series (costume emblems) or characters, of one rarity,
/// released by the banner's start. With <see cref="Exclusive"/> the rule's items own the whole tier ("a Summer character
/// guaranteed upon a 4-star costume"), split equally; otherwise each gets <see cref="Share"/> divided by their count.
/// <see cref="Include"/> adds costumes the rule wouldn't match (e.g. released after the banner's start) and
/// <see cref="Exclude"/> takes matched ones out (e.g. another crossover's costumes of the same emblem).
/// </summary>
public sealed record FeaturedRule(IReadOnlyList<int> Series, IReadOnlyList<int> Characters, RarityType Rarity, bool Exclusive, double Share = 0, IReadOnlyList<int>? Include = null, IReadOnlyList<int>? Exclude = null, double Weight = 1)
{
    public TierKey Tier => new(Rarity, TierKind.COSTUME);

    public IReadOnlyList<int> Includes => Include ?? [];

    public IReadOnlyList<int> Excludes => Exclude ?? [];
}

/// <summary>An item a price phase hands out with every execution on top of the summoned ones (it goes to the gift box).</summary>
public sealed record BannerBonus(PossessionType PossessionType, int PossessionId, int Count);

/// <summary>What a price phase is: one summon, a 10x, or a 10x that costs nothing once.</summary>
public enum PhaseKind
{
    SINGLE,
    MULTI,
    FIRST_FREE
}

/// <summary>
/// What a phase's limit counts: nothing, every execution for good, the executions of the current game day (08:00 UTC
/// reset), or a single execution for good. Phases of the same kind share one counter (the gem and ticket 10x).
/// </summary>
public enum LimitScope
{
    NONE,
    TOTAL,
    PER_DAY,
    ONCE
}

/// <summary>
/// One purchasable action of a banner. Its client id is <c>gachaId * 10 + <see cref="Slot"/></c>. <see cref="LastSlot"/>
/// guarantees the last summon of each execution: <see cref="Guarantee"/>, or the banner's when null. <see cref="ProfileKey"/>
/// rolls this phase with another rate profile than the banner's (a step-up's steps can differ in rates).
/// </summary>
public sealed record PhaseSetup(int Slot, PhaseKind Kind, PriceType PriceType, int PriceId, int Price, int RegularPrice, int Draws, LimitScope LimitScope = LimitScope.NONE, int Limit = 0, bool LastSlot = false, IReadOnlyList<BannerBonus>? Bonus = null, string? ProfileKey = null, AttributeType? WeaponAttribute = null, SlotGuarantee? Guarantee = null, bool FeaturedOnly = false)
{
    public IReadOnlyList<BannerBonus> Bonuses => Bonus ?? [];

    /// <summary>What this phase's last summon is guaranteed to be on <paramref name="banner"/>; null = nothing (not held).</summary>
    public SlotGuarantee? GuaranteeOn(BannerSetup banner) => LastSlot ? Guarantee ?? banner.Guarantee : null;

    /// <summary>The executions allowed (0 = no limit).</summary>
    public int EffectiveLimit => LimitScope switch { LimitScope.NONE => 0, LimitScope.ONCE => 1, _ => Limit };
}

/// <summary>Where a banner's setup comes from.</summary>
public enum BannerSource
{
    ASSUMED,
    SIMULATOR,
    EXCHANGE,
    ADMIN
}

/// <summary>
/// What a banner adds to master data: its rate profile, price phases and featured items.
/// <list type="bullet">
/// <item><see cref="SharesMedalOf"/>: a banner with no medal row of its own hands out that banner's shard.</item>
/// <item><see cref="WeaponAttribute"/> / <see cref="WeaponSkillBehaviour"/>: only weapons of that attribute, or with a skill of that behaviour, are in the pool; a costume only when its weapon is.</item>
/// <item><see cref="ExclusiveTiers"/>: tiers that hold only the featured items (shares normalized, nothing else can come up).</item>
/// <item><see cref="Guarantee"/>: what the last summon of a multi-summon is guaranteed to be (a phase can have its own).</item>
/// <item><see cref="BoostOtherSlots"/>: false gives the featured items no boost outside the guaranteed slot (they come up there instead).</item>
/// <item><see cref="UnownedCostumes"/>: the 4-star costume tier skips costumes the user owns, unless they own every one.</item>
/// <item><see cref="Listing"/>: the banner image and dates of a banner that master data has no banner row for.</item>
/// <item><see cref="DuplicateRankWeights"/>: the odds of duplicate ranks 1 (most materials) to 5, instead of equal ones.</item>
/// <item><see cref="AwakeningGrant"/>: each costume comes with the materials for that many awakenings, sent to the gift box.</item>
/// <item><see cref="StepUp"/>: a step-up banner. Its phases are its steps (the slot is the step number, each a 10x), played in order and
/// started over after the last, and it is listed from its <see cref="Listing"/>.</item>
/// </list>
/// </summary>
public sealed record BannerSetup
{
    public required int GachaId { get; init; }

    public string Title { get; init; } = "";

    public BannerSource Source { get; init; } = BannerSource.ASSUMED;

    public string? SourceRef { get; init; }

    public RateProfile Profile { get; init; } = GachaTable.Standard;

    public IReadOnlyList<PhaseSetup> Phases { get; init; } = PhasePresets.Regular;

    public IReadOnlyList<FeaturedItem> Featured { get; init; } = [];

    public IReadOnlyList<FeaturedRule> Rules { get; init; } = [];

    public IReadOnlyList<TierKey> ExclusiveTiers { get; init; } = [];

    public int? SharesMedalOf { get; init; }

    public AttributeType? WeaponAttribute { get; init; }

    public SkillBehaviourType? WeaponSkillBehaviour { get; init; }

    public bool UnownedCostumes { get; init; }

    /// <summary>What the last summon of a held phase is guaranteed to be, unless the phase has its own.</summary>
    public SlotGuarantee Guarantee { get; init; } = SlotGuarantee.ThreeStar;

    /// <summary>False: the featured items get no boost in the slots that aren't guaranteed.</summary>
    public bool BoostOtherSlots { get; init; } = true;

    /// <summary>
    /// Every costume this banner hands out (new or a duplicate) comes with the materials for this many awakenings in the gift
    /// box, so the user awakens it themselves (0 = none; the "Max Awakening" summons are 5).
    /// </summary>
    public int AwakeningGrant { get; init; }

    /// <summary>Relative odds of a duplicate costume's rank 1 to 5 (5 numbers); null = equal.</summary>
    public IReadOnlyList<int>? DuplicateRankWeights { get; init; }

    /// <summary>How the banner is listed on the summon screen (art, dates, place); null = not listed.</summary>
    public BannerListing? Listing { get; init; }

    /// <summary>A step-up banner: the phases are steps 1 to n.</summary>
    public bool StepUp { get; init; }

    /// <summary>A step-up banner: how many times the player can go through all the steps; 0 = without a limit.</summary>
    public int MaxRounds { get; init; }

    /// <summary>False hides the banner from the summon list and refuses its draws.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Every exclusive tier: the listed ones and those of the exclusive rules.</summary>
    public IReadOnlySet<TierKey> AllExclusiveTiers => new HashSet<TierKey>([.. ExclusiveTiers, .. Rules.Where(r => r.Exclusive).Select(r => r.Tier)]);
}

/// <summary>
/// A banner's listing, for a banner master data has no banner row for: the banner image (asset) and the dates it runs
/// (Unix ms; 0 = open at that end, which shows the usual far-away dates) and its place in the list.
/// </summary>
public sealed record BannerListing(string Asset, long Start = 0, long End = 0, int SortOrder = 0)
{
    /// <summary>The start shown when none is set: before the game's launch.</summary>
    public const long OpenStart = 1609459200000;

    /// <summary>The end shown when none is set (the master data's far-future rows use 2099 too).</summary>
    public const long OpenEnd = 4070908800000;
}

/// <summary>The usual price phases.</summary>
public static class PhasePresets
{
    public const int PremiumTicketId = 1002;
    public const int PremiumTicketX10Id = 1003;

    /// <summary>300 gems a summon, 3000 a 10x, and the single and 10x tickets.</summary>
    public static readonly IReadOnlyList<PhaseSetup> Regular =
    [
        new(1, PhaseKind.SINGLE, PriceType.GEM, 0, 300, 300, 1),
        new(2, PhaseKind.MULTI, PriceType.GEM, 0, 3000, 3000, 10, LastSlot: true),
        new(3, PhaseKind.SINGLE, PriceType.CONSUMABLE_ITEM, PremiumTicketId, 1, 1, 1),
        new(4, PhaseKind.MULTI, PriceType.CONSUMABLE_ITEM, PremiumTicketX10Id, 1, 1, 10, LastSlot: true)
    ];
}

/// <summary>
/// The banner data master data lacks: rate profiles (presets), phase presets and, per banner, its setup. A banner that
/// isn't listed uses the <c>standard</c> profile, the regular phases and no featured items. Built from the seed
/// (<see cref="GachaSeed"/>) or the database (<see cref="GachaBannerStore"/>); immutable.
/// </summary>
public sealed class GachaTable
{
    /// <summary>The odds of a regular premium banner: 5% 4-star, 15% 3-star, 80% 2-star, and 3-star or higher in the last slot.</summary>
    public static readonly RateProfile Standard = new(
        "standard",
        [
            new RateTier(RarityType.SS_RARE, TierKind.COSTUME, 2),
            new RateTier(RarityType.SS_RARE, TierKind.WEAPON, 3),
            new RateTier(RarityType.S_RARE, TierKind.COSTUME, 5),
            new RateTier(RarityType.S_RARE, TierKind.WEAPON, 10),
            new RateTier(RarityType.RARE, TierKind.WEAPON, 80)
        ]);

    public static readonly GachaTable Empty = new([]);

    private readonly Dictionary<int, BannerSetup> _byGachaId;

    public GachaTable(IEnumerable<BannerSetup> banners, IReadOnlyDictionary<string, RateProfile>? profiles = null, IReadOnlyDictionary<string, IReadOnlyList<PhaseSetup>>? phasePresets = null)
    {
        _byGachaId = banners.ToDictionary(b => b.GachaId);
        Profiles = profiles ?? new Dictionary<string, RateProfile> { [Standard.Name] = Standard };
        PhasePresetsByName = phasePresets ?? new Dictionary<string, IReadOnlyList<PhaseSetup>> { ["regular"] = PhasePresets.Regular };
    }

    public IReadOnlyCollection<BannerSetup> All => _byGachaId.Values;

    public IReadOnlyDictionary<string, RateProfile> Profiles { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<PhaseSetup>> PhasePresetsByName { get; }

    /// <summary>The profile unlisted banners use.</summary>
    public RateProfile DefaultProfile => Profiles.GetValueOrDefault(Standard.Name) ?? Standard;

    /// <summary>The banner's own entry; null when it just uses the standard summon.</summary>
    public BannerSetup? Find(int gachaId) => _byGachaId.GetValueOrDefault(gachaId);

    /// <summary>The banner's setup, or the default one for an unlisted banner.</summary>
    public BannerSetup SetupOf(int gachaId) => Find(gachaId) ?? new BannerSetup { GachaId = gachaId, Profile = DefaultProfile };

    /// <summary>The rate profile of a banner.</summary>
    public RateProfile ProfileOf(int gachaId) => Find(gachaId)?.Profile ?? DefaultProfile;

    /// <summary>A copy with one banner replaced (or added), or removed when <paramref name="setup"/> is null.</summary>
    public GachaTable With(int gachaId, BannerSetup? setup)
    {
        List<BannerSetup> banners = [.. _byGachaId.Values.Where(b => b.GachaId != gachaId)];
        if (setup != null)
        {
            banners.Add(setup);
        }

        return new GachaTable(banners, Profiles, PhasePresetsByName);
    }
}
