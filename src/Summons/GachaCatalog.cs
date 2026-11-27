using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;

namespace MariesWonderland.Summons;

/// <summary>One price phase as the server sells it. <see cref="Kind"/> is null for step-up and box phases.</summary>
public sealed record PricePhase
{
    public int PhaseId { get; init; }
    public PhaseKind? Kind { get; init; }
    public PriceType PriceType { get; init; }
    public int PriceId { get; init; }
    public int Price { get; init; }
    public int RegularPrice { get; init; }
    public int DrawCount { get; init; }
    public int FixedRarityMin { get; init; }
    public int FixedCount { get; init; }
    public LimitScope LimitScope { get; init; }
    public int Limit { get; init; }
    public int StepNumber { get; init; }
    public IReadOnlyList<BannerBonus> Bonus { get; init; } = [];

    /// <summary>The rate profile this phase rolls with when it is not the banner's (a step of a step-up); null = the banner's.</summary>
    public RateProfile? Profile { get; init; }

    /// <summary>A step that only draws weapons of one element (and costumes whose weapon is of it); null = the banner's own pool.</summary>
    public AttributeType? WeaponAttribute { get; init; }

    /// <summary>What the last summon of each execution is guaranteed to be; null = nothing.</summary>
    public SlotGuarantee? Guarantee { get; init; }

    /// <summary>A step that holds only the featured costumes and weapons at 4-star.</summary>
    public bool FeaturedOnly { get; init; }
}

/// <summary>A banner of the summon list. Dates are the master data's; <see cref="PoolAsOf"/> is the banner's start, the moment its pool is taken at.</summary>
public sealed record GachaEntry
{
    public int GachaId { get; init; }
    public GachaLabelType LabelType { get; init; }
    public GachaModeType ModeType { get; init; }
    public long StartDatetime { get; init; }
    public long EndDatetime { get; init; }
    public long PoolAsOf { get; init; }
    public EntityMGachaMedal? Medal { get; init; }
    public string BannerAssetName { get; init; } = string.Empty;
    public int SortOrder { get; init; }
    public GachaDecorationType DecorationType { get; init; } = GachaDecorationType.NORMAL;
    public int RelatedMainQuestChapterId { get; init; }
    public IReadOnlyList<PricePhase> PricePhases { get; init; } = [];
    public int MaxStepNumber { get; init; }
    public int MaxRounds { get; init; }
    public BoxSummon? BoxSummon { get; init; }

    /// <summary>The gacha id the client knows a step of a step-up by: the banner's (first step's) id plus the step number minus one.</summary>
    public int StepGachaId(int step) => GachaId + step - 1;
}

/// <summary>A featured item's slide: the item and, for a costume, the weapon that comes with it.</summary>
public sealed record PromotionSlide(PossessionType PossessionType, int PossessionId, int Order, int PairedWeaponId);

/// <summary>A problem found in a banner's setup against master data. Errors keep the setup from being saved.</summary>
public sealed record GachaProblem(int GachaId, bool IsError, string Message)
{
    public override string ToString() => $"{(IsError ? "Error" : "Warning")} banner {GachaId}: {Message}";
}

/// <summary>
/// A banner's built pools: every tier with its items (featured with their shares, the rest equal), the pools of the
/// slots that aren't guaranteed when the featured get no boost there, and the pools a guaranteed slot can draw from.
/// </summary>
public sealed class BannerPools
{
    public required IReadOnlyDictionary<TierKey, TierPool> Tiers { get; init; }

    /// <summary>Without <see cref="BannerSetup.BoostOtherSlots"/>: the pools of the slots that aren't guaranteed.</summary>
    public IReadOnlyDictionary<TierKey, TierPool>? UnboostedTiers { get; init; }

    /// <summary><see cref="GuaranteeSource.FEATURED"/>: the featured costumes, by their shares.</summary>
    public TierPool? GuaranteedPool { get; init; }

    /// <summary><see cref="GuaranteeSource.FEATURED_AND_RULES"/>: the featured by their shares, the rules' costumes sharing what is left.</summary>
    public TierPool? GuaranteedWithRules { get; init; }

    /// <summary><see cref="GuaranteeSource.RULES"/>: the costumes the banner's rules add (featured or not, at their weights).</summary>
    public TierPool? GuaranteedRulesOnly { get; init; }

    public TierPool PoolForTier(TierKey key) => Tiers.GetValueOrDefault(key, TierPool.Empty);

    /// <summary>
    /// The pool a guaranteed slot draws from when it isn't the rolled tier's; null = the rolled tier like any other summon
    /// (also when the banner has no costume to hold the slot to). The draw and the rates both use it.
    /// </summary>
    public TierPool? GuaranteedSlotPool(SlotGuarantee? guarantee)
    {
        if (guarantee is not { Kind: TierKind.COSTUME, From: not GuaranteeSource.ANY })
        {
            return null;
        }

        return guarantee.From switch
        {
            GuaranteeSource.RULES => GuaranteedRulesOnly ?? GuaranteedPool,
            GuaranteeSource.FEATURED_AND_RULES => GuaranteedWithRules ?? GuaranteedPool,
            _ => GuaranteedPool
        };
    }
}

/// <summary>
/// The summon list with everything precomputed: entries and price phases, each banner's pools and slides, and the
/// problems of each setup. Immutable; built once per (master data, banner setups, general pool, pairing) by
/// <see cref="GachaCatalogProvider"/> and replaced as a whole.
/// </summary>
public sealed class GachaCatalog
{
    /// <summary>The most slides a banner shows: the page dots overflow the screen beyond about 20 (a 159-item banner did). The rest are dropped, with a validation warning.</summary>
    public const int MaxSlides = 20;

    private readonly Dictionary<int, GachaEntry> _byId = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int, AttributeType?, bool), Lazy<BannerPools>> _pools = new();
    private readonly Dictionary<int, IReadOnlyList<PromotionSlide>> _slides = [];

    private GachaCatalog(SummonItems items, GachaTable setups, GeneralPoolRules pool, CostumeWeaponPairs.Snapshot pairs, List<GachaEntry> entries)
    {
        Items = items;
        Setups = setups;
        PoolRules = pool;
        Pairs = pairs;
        Entries = entries;
        foreach (GachaEntry entry in entries)
        {
            // A step id taken by another banner keeps the first (the seed check refuses such overlaps).
            _byId.TryAdd(entry.GachaId, entry);
            for (int step = 1; entry.ModeType == GachaModeType.STEPUP && step <= entry.MaxStepNumber; step++)
            {
                _byId.TryAdd(entry.StepGachaId(step), entry);
            }
        }
    }

    public SummonItems Items { get; }

    public GachaTable Setups { get; }

    public GeneralPoolRules PoolRules { get; }

    public CostumeWeaponPairs.Snapshot Pairs { get; }

    public IReadOnlyList<GachaEntry> Entries { get; }

    public List<GachaProblem> Problems { get; } = [];

    public GachaEntry? FindEntry(int gachaId) => _byId.GetValueOrDefault(gachaId);

    /// <summary>The built pools of a premium or step-up banner.</summary>
    public BannerPools? PoolsFor(int gachaId, AttributeType? weaponAttribute = null, bool featuredOnly = false)
    {
        if (FindEntry(gachaId) is not { BoxSummon: null } entry)
        {
            return null;
        }

        return _pools.GetOrAdd((gachaId, weaponAttribute, featuredOnly), key =>
        {
            BannerSetup setup = Setups.SetupOf(key.Item1);
            return new Lazy<BannerPools>(() =>
            {
                return BuildPools(Items, ForPhase(setup, key.Item2, key.Item3), entry.PoolAsOf, PoolRules, Pairs);
            });
        }).Value;
    }

    /// <summary>The setup a phase's pools are built from: its own element, and for a "featured only" step the listed featured alone at 4-star.</summary>
    public static BannerSetup ForPhase(BannerSetup setup, AttributeType? weaponAttribute, bool featuredOnly)
    {
        BannerSetup built = weaponAttribute is { } attribute ? setup with { WeaponAttribute = attribute } : setup;
        if (featuredOnly)
        {
            // Only the listed featured costumes and weapons at 4-star: the rules' costumes are out, both 4-star tiers hold the featured alone.
            built = built with { Rules = [], ExclusiveTiers = [.. setup.ExclusiveTiers, new TierKey(RarityType.SS_RARE, TierKind.COSTUME), new TierKey(RarityType.SS_RARE, TierKind.WEAPON)], BoostOtherSlots = true };
        }

        return built;
    }

    public IReadOnlyList<PromotionSlide> SlidesFor(int gachaId) => _slides.GetValueOrDefault(gachaId) ?? [];

    public BannerSetup SetupOf(int gachaId) => Setups.SetupOf(gachaId);

    public static GachaCatalog Build(SummonItems items, BoxSummonTable boxes, GachaTable setups, GeneralPoolRules pool, CostumeWeaponPairs.Snapshot pairs)
    {
        GachaCatalog catalog = new(items, setups, pool, pairs, BuildEntries(items, boxes, setups));
        foreach (GachaEntry entry in catalog.Entries.Where(e => e.BoxSummon == null).DistinctBy(e => e.GachaId))
        {
            BannerSetup setup = setups.SetupOf(entry.GachaId);
            catalog._slides[entry.GachaId] = [.. setup.Featured.Where(f => f.PromotionOrder > 0).OrderBy(f => f.PromotionOrder)
                .Select(f => new PromotionSlide(f.PossessionType, f.PossessionId, f.PromotionOrder, f.PossessionType == PossessionType.COSTUME ? pairs.WeaponOf(f.PossessionId) : 0))];
        }

        foreach (BannerSetup setup in setups.All)
        {
            catalog.Problems.AddRange(ValidateBanner(items, setup, pool, pairs, setups.Profiles));
        }

        catalog.Problems.AddRange(GachaSeed.CheckIds(setups.All, boxes.All.Select(b => b.GachaId)).Select(e => new GachaProblem(e.GachaId, true, e.Message)));

        return catalog;
    }

    #region Entries

    private const int PhaseIdMultiplier = 10;

    private static List<GachaEntry> BuildEntries(SummonItems items, BoxSummonTable boxes, GachaTable setups)
    {
        DarkMasterMemoryDatabase db = items.Database;
        List<GachaEntry> entries = [];

        // The summon list is our banner records alone, each listed once from its own listing (image, dates, place). Master
        // data's m_mom_banner rows only drive Mama's banner (BannerService), never the summon list.
        foreach (BannerSetup setup in setups.All.Where(s => s.Listing != null && s.Enabled && boxes.FindBox(s.GachaId) == null).OrderBy(s => s.GachaId))
        {
            BannerListing listing = setup.Listing!;
            entries.Add(new GachaEntry
            {
                GachaId = setup.GachaId,
                LabelType = GachaLabelType.PREMIUM,
                ModeType = setup.StepUp ? GachaModeType.STEPUP : GachaModeType.BASIC,
                StartDatetime = listing.Start == 0 ? BannerListing.OpenStart : listing.Start,
                EndDatetime = listing.End == 0 ? BannerListing.OpenEnd : listing.End,
                PoolAsOf = listing.Start,
                // A shard is optional: some banners never had one. A banner without a medal row of its own can hand out another banner's shard.
                Medal = items.MedalByGachaId.GetValueOrDefault(setup.GachaId)
                    ?? (setup.SharesMedalOf is { } shared ? items.MedalByGachaId.GetValueOrDefault(shared) : null),
                BannerAssetName = listing.Asset,
                SortOrder = listing.SortOrder,
                DecorationType = GachaDecorationType.FESTIVAL,
                PricePhases = [.. setup.Phases.Select(p => PhaseOf(setup.GachaId, p, setup, setups.Profiles))],
                MaxStepNumber = setup.StepUp ? setup.Phases.Max(p => p.Slot) : 0,
                MaxRounds = setup.StepUp ? setup.MaxRounds : 0
            });
        }

        // Box summons: chapter summons on the Chapter tab (refilled on the 1st of each month), Mama's Dream on the Event tab.
        foreach (BoxSummon summon in boxes.All)
        {
            bool isChapter = summon.Kind == BoxSummonKind.CHAPTER;
            int sortOrder = db.EntityMMomBanner.FirstOrDefault(b => b.DestinationDomainType == DomainType.GACHA && b.DestinationDomainId == summon.GachaId)?.SortOrderDesc ?? summon.GachaId;
            int[] batches = [1, 10, 100];
            entries.Add(new GachaEntry
            {
                GachaId = summon.GachaId,
                LabelType = isChapter ? GachaLabelType.CHAPTER : GachaLabelType.EVENT,
                ModeType = GachaModeType.BOX,
                BannerAssetName = summon.AssetName,
                SortOrder = sortOrder,
                RelatedMainQuestChapterId = summon.MainQuestChapterId,
                BoxSummon = summon,
                // One ticket per draw, in batches of 1, 10 or 100.
                PricePhases = [.. batches.Select((batch, index) => new PricePhase
                {
                    PhaseId = summon.GachaId * PhaseIdMultiplier + index + 1,
                    PriceType = PriceType.CONSUMABLE_ITEM,
                    PriceId = summon.TicketItemId,
                    Price = batch,
                    RegularPrice = batch,
                    DrawCount = batch
                })]
            });
        }

        return entries;
    }

    /// <summary>A banner's price phase as the draw uses it (also for the admin preview of an unsaved setup).</summary>
    public static PricePhase PhaseOf(int gachaId, PhaseSetup phase, BannerSetup setup, IReadOnlyDictionary<string, RateProfile> profiles)
    {
        // A phase can roll with its own profile and have its own guarantee (a step of a step-up).
        RateProfile? own = phase.ProfileKey is { } key ? profiles.GetValueOrDefault(key) : null;
        return ToPricePhase(gachaId, phase, phase.GuaranteeOn(setup), own, setup.StepUp) with { WeaponAttribute = setup.StepUp ? phase.WeaponAttribute : null, FeaturedOnly = setup.StepUp && phase.FeaturedOnly };
    }

    private static PricePhase ToPricePhase(int gachaId, PhaseSetup phase, SlotGuarantee? guarantee, RateProfile? own, bool stepUp) => new()
    {
        PhaseId = gachaId * PhaseIdMultiplier + phase.Slot,
        Kind = stepUp ? null : phase.Kind,
        StepNumber = stepUp ? phase.Slot : 0,
        Profile = own,
        PriceType = phase.PriceType,
        PriceId = phase.PriceId,
        Price = phase.Price,
        RegularPrice = phase.RegularPrice,
        DrawCount = phase.Draws,
        Guarantee = guarantee,
        FixedRarityMin = guarantee == null ? 0 : (int)guarantee.Rarity,
        FixedCount = guarantee == null ? 0 : 1,
        LimitScope = phase.LimitScope,
        Limit = phase.EffectiveLimit,
        Bonus = phase.Bonuses
    };

    #endregion

    #region Pools

    /// <summary>
    /// Builds every tier of a banner: the catalog as of the banner's start (refreshed by the general pool's schedule),
    /// without the general pool's switched-off items, without any weapon that comes with a costume (it rides on its
    /// costume), filtered by the banner's weapon attribute or skill, with the featured items set apart with their shares.
    /// An exclusive tier holds only its featured items.
    /// </summary>
    public static BannerPools BuildPools(SummonItems items, BannerSetup setup, long poolAsOf, GeneralPoolRules pool, CostumeWeaponPairs.Snapshot pairs)
    {
        Dictionary<(PossessionType, int), double> featured = FeaturedShares(items, setup, poolAsOf);
        Dictionary<TierKey, TierPool> tiers = BuildTiers(items, setup, poolAsOf, pool, pairs, featured, setup.AllExclusiveTiers);
        bool held = setup.Guarantee.From != GuaranteeSource.ANY || setup.Phases.Any(p => p.Guarantee is { From: not GuaranteeSource.ANY });
        if (setup.BoostOtherSlots && !held)
        {
            return new BannerPools { Tiers = tiers };
        }

        // The last slot draws from the featured costumes alone (the listed ones when there are any, else those of the rules); the other
        // slots draw without any featured boost, but the costumes a rule only adds to the pool (no share) are in them at the same chance as the rest.
        HashSet<int> listed = [.. setup.Featured.Where(f => f.PossessionType == PossessionType.COSTUME && f.Share > 0).Select(f => f.PossessionId)];
        List<(PoolItem Item, double Share)> guaranteed = [.. tiers.Where(t => t.Key.Kind == TierKind.COSTUME).SelectMany(t => t.Value.Featured).Where(f => listed.Count == 0 || listed.Contains(f.Item.PossessionId))];
        Dictionary<(PossessionType, int), double> addedByRules = featured.Where(f => f.Value < 0).ToDictionary(f => f.Key, f => f.Value);
        return new BannerPools
        {
            Tiers = tiers,
            UnboostedTiers = !setup.BoostOtherSlots ? BuildTiers(items, setup, poolAsOf, pool, pairs, addedByRules, new HashSet<TierKey>()) : null,
            GuaranteedPool = guaranteed.Count > 0 ? new TierPool([], guaranteed) : null,
            GuaranteedWithRules = WithRules(tiers, featured, listed),
            GuaranteedRulesOnly = RulesOnly(items, setup, poolAsOf, tiers)
        };
    }

    /// <summary>
    /// The share of an item that joins its tier at the same chance as every other item of it (a rule with no share); the tier
    /// build turns it into a real share once it knows how many items the tier holds.
    /// </summary>
    public const double EqualShare = -1;

    /// <summary>
    /// A held last slot that draws from the listed featured costumes by their shares and from the costumes the rules add (a rule's weight
    /// is their relative chance) by what the featured leave. Null when no rule adds a costume.
    /// </summary>
    private static TierPool? RulesOnly(SummonItems items, BannerSetup setup, long poolAsOf, Dictionary<TierKey, TierPool> tiers)
    {
        Dictionary<int, double> weights = [];
        foreach (FeaturedRule rule in setup.Rules.Where(r => !r.Exclusive && r.Share == 0))
        {
            foreach (int id in ResolveRule(items, rule, poolAsOf))
            {
                weights.TryAdd(id, rule.Weight);
            }
        }

        List<PoolItem> pool = [.. tiers.Where(t => t.Key.Kind == TierKind.COSTUME).SelectMany(t => t.Value.Featured.Select(f => f.Item).Concat(t.Value.Rest)).Where(i => weights.ContainsKey(i.PossessionId))];
        double total = pool.Sum(i => weights[i.PossessionId]);
        return pool.Count == 0 ? null : new TierPool([], [.. pool.Select(i => (i, weights[i.PossessionId] / total))]);
    }

    private static TierPool? WithRules(Dictionary<TierKey, TierPool> tiers, Dictionary<(PossessionType, int), double> featured, HashSet<int> listed)
    {
        List<(PoolItem Item, double Share)> items = [.. tiers.Where(t => t.Key.Kind == TierKind.COSTUME).SelectMany(t => t.Value.Featured)];
        List<(PoolItem Item, double Weight)> added = [.. items.Where(i => !listed.Contains(i.Item.PossessionId) && featured.TryGetValue((PossessionType.COSTUME, i.Item.PossessionId), out double w) && w < 0).Select(i => (i.Item, -featured[(PossessionType.COSTUME, i.Item.PossessionId)]))];
        if (added.Count == 0)
        {
            return null;
        }

        List<(PoolItem Item, double Share)> listedItems = [.. items.Where(i => listed.Contains(i.Item.PossessionId))];
        double left = Math.Max(0, 1 - listedItems.Sum(i => i.Share));
        double weights = added.Sum(a => a.Weight);
        return new TierPool([], [.. listedItems, .. added.Select(a => (a.Item, left * a.Weight / weights))]);
    }

    /// <summary>The featured items with their shares: the listed ones and those the rules resolve to (a listed item keeps its own share, a rule without a share gives <see cref="EqualShare"/>).</summary>
    public static Dictionary<(PossessionType, int), double> FeaturedShares(SummonItems items, BannerSetup setup, long poolAsOf)
    {
        Dictionary<(PossessionType, int), double> shares = [];
        foreach (FeaturedItem item in setup.Featured)
        {
            // A share of 0 only shows the item on the banner's slides: it takes no part in the odds and stays in its tier's rest.
            if (item.Share > 0)
            {
                shares[(item.PossessionType, item.PossessionId)] = item.Share;
            }
        }

        foreach (FeaturedRule rule in setup.Rules)
        {
            // A costume the banner lists keeps its own share, so a rule's share is split among the costumes it adds beyond the list.
            List<int> costumes = [.. ResolveRule(items, rule, poolAsOf).Where(id => !shares.ContainsKey((PossessionType.COSTUME, id)))];
            double explicitShare = setup.Featured.Where(f => f.PossessionType == PossessionType.COSTUME && items.RarityOf(PossessionType.COSTUME, f.PossessionId) == rule.Rarity).Sum(f => f.Share);
            double each = costumes.Count == 0 ? 0 : rule.Exclusive ? Math.Max(0, 1 - explicitShare) / costumes.Count : rule.Share > 0 ? rule.Share / costumes.Count : -rule.Weight;
            foreach (int costumeId in costumes)
            {
                shares.TryAdd((PossessionType.COSTUME, costumeId), each);
            }
        }

        return shares;
    }

    /// <summary>The summonable costumes of a rule's series or characters and rarity, released by <paramref name="poolAsOf"/> (0 = any time).</summary>
    public static List<int> ResolveRule(SummonItems items, FeaturedRule rule, long poolAsOf)
        => [.. items.PoolCostumes
            .Where(c => c.Rarity == rule.Rarity && (rule.Includes.Contains(c.Id) || (!rule.Excludes.Contains(c.Id) && (poolAsOf <= 0 || c.Released <= poolAsOf)
                && (rule.Series.Contains(c.Emblem) || rule.Characters.Contains(c.CharacterId)))))
            .Select(c => c.Id)
            .Order()];

    private static Dictionary<TierKey, TierPool> BuildTiers(SummonItems items, BannerSetup setup, long poolAsOf, GeneralPoolRules pool, CostumeWeaponPairs.Snapshot pairs,
        Dictionary<(PossessionType, int), double> featured, IReadOnlySet<TierKey> exclusive)
    {
        long cutoff = pool.CutoffFor(poolAsOf);
        bool IsAvailableByCutoff(long released) => cutoff <= 0 || released <= cutoff;
        bool IsFeatured(PossessionType type, int id) => featured.ContainsKey((type, id));

        Func<int, bool>? weaponQualifies = null;
        if (setup.WeaponAttribute is { } attribute)
        {
            weaponQualifies = id => items.Weapons.TryGetValue(id, out SummonWeapon? w) && w.Attribute == attribute;
        }
        else if (setup.WeaponSkillBehaviour is { } behaviour)
        {
            IReadOnlySet<int> skillWeapons = items.WeaponsWithSkill(behaviour);
            weaponQualifies = skillWeapons.Contains;
        }

        if (setup is { StepUp: true } && weaponQualifies != null)
        {
            // A step of a step-up with its own element: a featured costume is only in it when its weapon is of that element.
            featured = featured.Where(f => f.Key.Item1 != PossessionType.COSTUME || (pairs.WeaponOf(f.Key.Item2) is int w && w != 0 && weaponQualifies(w))).ToDictionary(f => f.Key, f => f.Value);
        }

        List<PoolItem> candidates = [];
        foreach (SummonCostume c in items.PoolCostumes)
        {
            if (!IsAvailableByCutoff(c.Released))
            {
                continue;
            }

            int weaponId = pairs.WeaponOf(c.Id);
            // Out of the general pool (a weapon follows its costume), or not of the banner's element or skill.
            if (!IsFeatured(PossessionType.COSTUME, c.Id) && (pool.IsCostumeOff(c.Id) || (weaponQualifies != null && (weaponId == 0 || !weaponQualifies(weaponId)))))
            {
                continue;
            }

            candidates.Add(new PoolItem((int)PossessionType.COSTUME, c.Id, c.Rarity, c.CharacterId));
        }

        foreach (SummonWeapon w in items.PoolWeapons)
        {
            if (!IsAvailableByCutoff(w.Released) || IsFeatured(PossessionType.WEAPON, w.Id))
            {
                continue;
            }

            // A weapon that comes with a costume only ever drops with it; the weapon tiers hold the weapons without one.
            if (pairs.IsPaired(w.Id) || pool.IsWeaponOff(w.Id) || (weaponQualifies != null && !weaponQualifies(w.Id)))
            {
                continue;
            }

            candidates.Add(new PoolItem((int)PossessionType.WEAPON, w.Id, w.Rarity));
        }

        // A featured item is in its tier whatever its release date or the general pool say.
        foreach (((PossessionType type, int id), _) in featured)
        {
            if (candidates.Any(i => i.PossessionType == (int)type && i.PossessionId == id))
            {
                continue;
            }

            if (type == PossessionType.COSTUME && items.Costumes.TryGetValue(id, out SummonCostume? costume))
            {
                candidates.Add(new PoolItem((int)type, id, costume.Rarity, costume.CharacterId));
            }
            else if (type == PossessionType.WEAPON && items.Weapons.TryGetValue(id, out SummonWeapon? weapon))
            {
                candidates.Add(new PoolItem((int)type, id, weapon.Rarity));
            }
        }

        Dictionary<TierKey, TierPool> tiers = [];
        foreach (IGrouping<TierKey, PoolItem> tier in candidates.GroupBy(i => new TierKey(i.Rarity, i.PossessionType == (int)PossessionType.COSTUME ? TierKind.COSTUME : TierKind.WEAPON)))
        {
            List<PoolItem> rest = [];
            List<(PoolItem Item, double Share)> shares = [];
            foreach (PoolItem item in tier.OrderBy(i => i.PossessionId))
            {
                if (featured.TryGetValue(((PossessionType)item.PossessionType, item.PossessionId), out double share))
                {
                    shares.Add((item, share));
                }
                else
                {
                    rest.Add(item);
                }
            }

            int equal = shares.Count(s => s.Share < 0);
            if (equal > 0)
            {
                // Items that join at the same chance as the rest: each gets what the explicit shares leave, split with the rest.
                double perWeight = Math.Max(0, 1 - shares.Where(s => s.Share >= 0).Sum(s => s.Share)) / (rest.Count + shares.Where(s => s.Share < 0).Sum(s => -s.Share));
                shares = [.. shares.Select(s => s.Share < 0 ? (s.Item, perWeight * -s.Share) : s)];
            }

            if (exclusive.Contains(tier.Key) && shares.Count > 0)
            {
                // The featured items own the whole tier: nothing else can come up, whatever rounding the shares carry.
                double total = shares.Sum(s => s.Share);
                tiers[tier.Key] = new TierPool([], [.. shares.Select(s => (s.Item, s.Share / total))]);
            }
            else
            {
                tiers[tier.Key] = new TierPool(rest, shares);
            }
        }

        return tiers;
    }

    #endregion

    #region Validation

    /// <summary>
    /// Every problem of a banner's setup: the structural ones (<see cref="GachaSeed.CheckBanner"/>) and those against master
    /// data, the general pool and the pairing (items exist, tiers fill, shares fit, pairs).
    /// </summary>
    public static List<GachaProblem> ValidateBanner(SummonItems items, BannerSetup setup, GeneralPoolRules pool, CostumeWeaponPairs.Snapshot pairs, IReadOnlyDictionary<string, RateProfile>? profiles = null)
    {
        List<GachaProblem> problems = [.. GachaSeed.CheckProfile(setup.Profile).Concat(GachaSeed.CheckBanner(setup)).Select(m => new GachaProblem(setup.GachaId, true, m))];
        void AddError(string message) => problems.Add(new GachaProblem(setup.GachaId, true, message));
        void AddWarning(string message) => problems.Add(new GachaProblem(setup.GachaId, false, message));

        long start;
        if (setup.Listing != null)
        {
            start = setup.Listing.Start;
        }
        else if (!items.BannerStart.TryGetValue(setup.GachaId, out start))
        {
            AddWarning("no banner row in master data has this gacha id, and the banner has no listing.");
        }

        foreach (FeaturedItem item in setup.Featured)
        {
            RarityType? rarity = items.RarityOf(item.PossessionType, item.PossessionId);
            if (rarity == null)
            {
                AddError($"featured {item.PossessionType} {item.PossessionId} doesn't exist.");
            }
            else if (rarity < RarityType.S_RARE)
            {
                AddError($"featured {item.PossessionType} {item.PossessionId} is below 3-star.");
            }

            if (item.PossessionType == PossessionType.WEAPON && pairs.IsPaired(item.PossessionId))
            {
                AddError($"featured weapon {item.PossessionId} comes with costume {pairs.WeaponToCostume[item.PossessionId]}: feature the costume instead.");
            }

            if (item.PossessionType == PossessionType.COSTUME && pairs.WeaponOf(item.PossessionId) == 0)
            {
                AddWarning($"featured costume {item.PossessionId} has no paired weapon.");
            }
        }

        int slides = setup.Featured.Count(f => f.PromotionOrder > 0);
        if (slides > MaxSlides)
        {
            AddWarning($"{slides} featured items have a slide and the summon screen shows the first {MaxSlides}; give the others promotion order 0 (shown only in the rates) or order the ones to show first.");
        }

        foreach (FeaturedRule rule in setup.Rules)
        {
            if (ResolveRule(items, rule, start).Count == 0)
            {
                AddError($"a featured rule ({FormatRule(rule)}) matches no costume released by the banner's start.");
            }

            foreach (int id in rule.Includes.Where(id => !items.PoolCostumes.Any(c => c.Id == id && c.Rarity == rule.Rarity)))
            {
                AddError($"a featured rule includes costume {id}, which isn't a summonable costume of its rarity.");
            }
        }

        Dictionary<(PossessionType, int), double> shares = FeaturedShares(items, setup, start);
        IReadOnlySet<TierKey> exclusive = setup.AllExclusiveTiers;
        foreach (IGrouping<TierKey, KeyValuePair<(PossessionType, int), double>> tier in shares
            .Where(s => s.Value >= 0 && items.RarityOf(s.Key.Item1, s.Key.Item2) != null)
            .GroupBy(s => new TierKey(items.RarityOf(s.Key.Item1, s.Key.Item2)!.Value, s.Key.Item1 == PossessionType.COSTUME ? TierKind.COSTUME : TierKind.WEAPON)))
        {
            double total = tier.Sum(s => s.Value);
            if (!exclusive.Contains(tier.Key) && total > 1 + 1e-9)
            {
                AddError($"the featured shares of the {tier.Key} tier add up to {total:0.######}, more than the whole tier (make the tier exclusive if only these items can come up).");
            }
        }

        BannerPools pools = BuildPools(items, setup, start, pool, pairs);
        foreach (TierKey key in exclusive)
        {
            if (pools.PoolForTier(key).Featured.Count == 0)
            {
                AddError($"the exclusive {key} tier has no featured item.");
            }
        }

        foreach (RateTier tier in setup.Profile.Tiers.Where(t => t.Weight > 0))
        {
            if (pools.PoolForTier(tier.Key).IsEmpty)
            {
                bool fallsBack = tier.Kind == TierKind.COSTUME && !pools.PoolForTier(new TierKey(tier.Rarity, TierKind.WEAPON)).IsEmpty;
                if (fallsBack)
                {
                    AddWarning($"the {tier.Key} tier is empty after the banner's filters; its summons give a {tier.Rarity} weapon instead.");
                }
                else
                {
                    AddError($"the {tier.Key} tier has no item: its summons fall back to a 2-star weapon (and are refused when there is none).");
                }
            }
        }

        if (setup.SharesMedalOf is { } shared && !items.MedalByGachaId.ContainsKey(shared))
        {
            AddError($"it hands out the shard of banner {shared}, which has none.");
        }

        foreach (BannerBonus bonus in setup.Phases.SelectMany(p => p.Bonuses).Distinct())
        {
            if (!items.PossessionExists(bonus.PossessionType, bonus.PossessionId))
            {
                AddError($"bonus {bonus.PossessionType} {bonus.PossessionId} doesn't exist.");
            }
        }

        // A held last slot that draws from the featured or rule costumes must not give less than the rarity it promises.
        foreach (PhaseSetup phase in setup.Phases)
        {
            PricePhase priced = PhaseOf(setup.GachaId, phase, setup, profiles ?? new Dictionary<string, RateProfile>());
            BannerPools phasePools = priced.WeaponAttribute != null || priced.FeaturedOnly ? BuildPools(items, ForPhase(setup, priced.WeaponAttribute, priced.FeaturedOnly), start, pool, pairs) : pools;
            if (priced.Guarantee is { } guarantee && phasePools.GuaranteedSlotPool(guarantee) is { } held)
            {
                RarityType promised = guarantee.Rarity;
                foreach (PoolItem item in held.Featured.Select(f => f.Item).Concat(held.Rest).Where(i => i.Rarity < promised).DistinctBy(i => i.PossessionId))
                {
                    AddError($"phase {phase.Slot}: its held last slot can give costume {item.PossessionId} ({item.Rarity}), below the {promised} it promises.");
                }
            }
        }

        return problems;
    }

    public static string FormatRule(FeaturedRule rule)
        => $"{rule.Rarity}{(rule.Series.Count > 0 ? " series " + string.Join("/", rule.Series) : "")}{(rule.Characters.Count > 0 ? " characters " + string.Join("/", rule.Characters) : "")}{(rule.Includes.Count > 0 ? " plus " + string.Join("/", rule.Includes) : "")}{(rule.Excludes.Count > 0 ? " minus " + string.Join("/", rule.Excludes) : "")}{(rule.Exclusive ? ", exclusive" : rule.Share > 0 ? $", share {rule.Share}" : ", the same chance as the rest")}";

    #endregion

    #region Rates

    /// <summary>One item's odds on a banner: per summon, and in the held last slot of a multi-summon.</summary>
    public sealed record ItemRate(TierKey Tier, PossessionType PossessionType, int PossessionId, bool Featured, double PerSummon, double LastSlot);

    /// <summary>A tier's odds and item count on a banner.</summary>
    public sealed record TierRate(TierKey Tier, double PerSummon, double LastSlot, int Items, int FeaturedItems, bool Exclusive);

    /// <summary>
    /// The effective odds of every tier and item of a banner (the admin preview and a rates page): a tier's weight share
    /// times the item's share of the tier. A "featured costume in the last slot" banner's last slot is the featured costumes alone.
    /// </summary>
    public (List<TierRate> Tiers, List<ItemRate> Items) BannerRates(int gachaId, PricePhase? phase = null)
    {
        BannerSetup setup = SetupOf(gachaId);
        BannerPools pools = PoolsFor(gachaId, phase?.WeaponAttribute, phase?.FeaturedOnly ?? false)
            ?? BuildPools(Items, ForPhase(setup, phase?.WeaponAttribute, phase?.FeaturedOnly ?? false), setup.Listing?.Start ?? Items.BannerStart.GetValueOrDefault(gachaId), PoolRules, Pairs);
        return RatesOf(setup, phase, pools);
    }

    /// <summary>
    /// The odds of a banner, or of one of its phases (a step of a step-up: its own profile, element, "featured only" pools and held
    /// slot); <paramref name="pools"/> are the phase's (see <see cref="ForPhase"/>).
    /// </summary>
    public static (List<TierRate> Tiers, List<ItemRate> Items) RatesOf(BannerSetup setup, PricePhase? phase, BannerPools pools)
    {
        RateProfile profile = phase?.Profile ?? setup.Profile;
        SlotGuarantee? guarantee = phase == null ? setup.Guarantee : phase.Guarantee;
        TierPool? held = pools.GuaranteedSlotPool(guarantee);
        Dictionary<TierKey, double> normal = NormalizeTierWeights(profile.EffectiveTiers());
        Dictionary<TierKey, double> last = guarantee is { } g ? NormalizeTierWeights(profile.EffectiveTiers(g.Rarity, g.Kind)) : normal;
        IReadOnlyDictionary<TierKey, TierPool> slotTiers = pools.UnboostedTiers ?? pools.Tiers;
        IReadOnlySet<TierKey> exclusive = setup.AllExclusiveTiers;

        List<TierRate> tiers = [];
        List<ItemRate> rates = [];
        foreach (TierKey key in normal.Keys.Union(last.Keys))
        {
            TierPool tier = slotTiers.GetValueOrDefault(key, TierPool.Empty);
            tiers.Add(new TierRate(key, normal.GetValueOrDefault(key), last.GetValueOrDefault(key), tier.Rest.Count + tier.Featured.Count, tier.Featured.Count, exclusive.Contains(key)));
            foreach ((PoolItem item, double share) in ItemShares(tier))
            {
                double lastSlot = held != null && key.Kind == TierKind.COSTUME ? 0 : last.GetValueOrDefault(key) * share;
                rates.Add(new ItemRate(key, (PossessionType)item.PossessionType, item.PossessionId, tier.Featured.Any(f => f.Item == item), normal.GetValueOrDefault(key) * share, lastSlot));
            }
        }

        if (held != null)
        {
            foreach ((PoolItem item, double share) in ItemShares(held))
            {
                TierKey key = new(item.Rarity, TierKind.COSTUME);
                int index = rates.FindIndex(r => r.PossessionType == PossessionType.COSTUME && r.PossessionId == item.PossessionId);
                double lastSlot = last.Where(t => t.Key.Kind == TierKind.COSTUME).Sum(t => t.Value) * share;
                if (index >= 0)
                {
                    rates[index] = rates[index] with { LastSlot = lastSlot, Featured = true };
                }
                else
                {
                    rates.Add(new ItemRate(key, PossessionType.COSTUME, item.PossessionId, true, 0, lastSlot));
                }
            }
        }

        return (tiers, rates);
    }

    /// <summary>Each item's share of its tier (featured by share, the rest splitting what is left equally).</summary>
    public static IEnumerable<(PoolItem Item, double Share)> ItemShares(TierPool tier)
    {
        double featuredTotal = tier.Featured.Sum(f => f.Share);
        double scale = tier.Rest.Count == 0 && featuredTotal > 0 ? featuredTotal : 1;
        foreach ((PoolItem item, double share) in tier.Featured)
        {
            yield return (item, share / scale);
        }

        double left = tier.Rest.Count == 0 ? 0 : Math.Max(0, 1 - featuredTotal) / tier.Rest.Count;
        foreach (PoolItem item in tier.Rest)
        {
            yield return (item, left);
        }
    }

    private static Dictionary<TierKey, double> NormalizeTierWeights(IReadOnlyList<RateTier> tiers)
    {
        double total = tiers.Sum(t => t.Weight);
        return tiers.ToDictionary(t => t.Key, t => total <= 0 ? 0 : t.Weight / total);
    }

    #endregion
}

/// <summary>
/// The live gacha catalog: rebuilt only when the master data, the banner setups, the general pool or the pairing changed,
/// and handed out as one immutable object, so a draw never sees half an admin edit.
/// </summary>
public sealed class GachaCatalogProvider(GachaBanners banners, GeneralPool pool, CostumeWeaponPairs pairs, ILogger<GachaCatalogProvider>? logger = null)
{
    private readonly Lock _lock = new();
    private (DarkMasterMemoryDatabase Db, BoxSummonTable Boxes, GachaTable Setups, int Pool, int Pairs)? _key;
    private GachaCatalog? _catalog;
    private (DarkMasterMemoryDatabase Db, SummonItems Items)? _items;

    public GachaBanners Banners => banners;

    public GeneralPool GeneralPool => pool;

    public CostumeWeaponPairs Pairs => pairs;

    public GachaCatalog GetCatalog(DarkMasterMemoryDatabase db, BoxSummonTable boxes)
    {
        GachaTable setups = banners.Current;
        GeneralPoolRules rules = pool.Current;
        CostumeWeaponPairs.Snapshot pairing = pairs.Current;
        (DarkMasterMemoryDatabase, BoxSummonTable, GachaTable, int, int) key = (db, boxes, setups, rules.Version, pairing.Version);
        GachaCatalog? catalog = _catalog;
        if (catalog != null && _key is { } current && ReferenceEquals(current.Db, db) && ReferenceEquals(current.Boxes, boxes) && ReferenceEquals(current.Setups, setups)
            && current.Pool == rules.Version && current.Pairs == pairing.Version)
        {
            return catalog;
        }

        lock (_lock)
        {
            if (_catalog != null && _key is { } again && ReferenceEquals(again.Db, db) && ReferenceEquals(again.Boxes, boxes) && ReferenceEquals(again.Setups, setups)
                && again.Pool == rules.Version && again.Pairs == pairing.Version)
            {
                return _catalog;
            }

            SummonItems items = _items is { } cached && ReferenceEquals(cached.Db, db) ? cached.Items : SummonItems.Build(db);
            _items = (db, items);
            catalog = GachaCatalog.Build(items, boxes, setups, rules, pairing);
            foreach (GachaProblem problem in catalog.Problems.Where(p => p.IsError))
            {
                logger?.LogWarning("Gacha setup: {Problem}", problem);
            }

            _catalog = catalog;
            _key = key;
            return catalog;
        }
    }

    /// <summary>The master data part of the catalog (cached per master data).</summary>
    public SummonItems ItemsFor(DarkMasterMemoryDatabase db)
    {
        lock (_lock)
        {
            if (_items is { } cached && ReferenceEquals(cached.Db, db))
            {
                return cached.Items;
            }

            SummonItems items = SummonItems.Build(db);
            _items = (db, items);
            return items;
        }
    }
}

/// <summary>The live banner setups (rate profiles, phases, featured items): immutable, replaced as a whole on an admin save.</summary>
public sealed class GachaBanners(GachaTable initial)
{
    private volatile GachaTable _current = initial;

    public GachaBanners() : this(GachaTable.Empty)
    {
    }

    public GachaTable Current => _current;

    public void ReplaceTable(GachaTable table) => _current = table;
}
