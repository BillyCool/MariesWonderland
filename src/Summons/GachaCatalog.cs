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

    /// <summary>A step whose held last slot is one of the banner's featured costumes, the featured keeping their boost in the other slots.</summary>
    public bool LastSlotFeatured { get; init; }

    /// <summary>With <see cref="LastSlotFeatured"/>: the costumes the banner's rules add have a part of the held slot as well.</summary>
    public bool LastSlotRules { get; init; }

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
    public int StepUpFirstGachaId { get; init; }

    /// <summary>The gacha id the client knows a step of a step-up by: the first step's plus the step number minus one.</summary>
    public int StepGachaId(int step) => (StepUpFirstGachaId != 0 ? StepUpFirstGachaId : GachaId) + step - 1;

    /// <summary>The position of the banner's first <c>m_mom_banner</c> row (the order Mama's banner lists them in).</summary>
    public int MasterIndex { get; init; }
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
/// other slots of a "featured costume in the last slot" banner (no featured boost) and that slot's pool.
/// </summary>
public sealed class BannerPools
{
    public required IReadOnlyDictionary<TierKey, TierPool> Tiers { get; init; }

    /// <summary>For <see cref="BannerSetup.GuaranteeFeatured"/>: the pools of the slots that aren't guaranteed.</summary>
    public IReadOnlyDictionary<TierKey, TierPool>? UnboostedTiers { get; init; }

    /// <summary>For <see cref="BannerSetup.GuaranteeFeatured"/>: the featured costumes, by their shares.</summary>
    public TierPool? GuaranteedPool { get; init; }

    /// <summary>For a step that holds its last slot to the featured costumes and the rules' costumes: the featured by their shares, the rules' costumes sharing what is left.</summary>
    public TierPool? GuaranteedWithRules { get; init; }

    /// <summary>For a step that holds its last slot to the costumes the banner's rules add alone (featured or not, at their weights).</summary>
    public TierPool? GuaranteedRulesOnly { get; init; }

    public TierPool Tier(TierKey key) => Tiers.GetValueOrDefault(key, TierPool.Empty);
}

/// <summary>
/// The summon list with everything precomputed: entries and price phases, each banner's pools and slides, and the
/// problems of each setup. Immutable; built once per (master data, banner setups, general pool, pairing) by
/// <see cref="GachaCatalogProvider"/> and replaced as a whole.
/// </summary>
public sealed class GachaCatalog
{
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
            // Two banner rows can point at one gacha id (and a step-up group id can equal a banner's); the first wins.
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

    public GachaEntry? Find(int gachaId) => _byId.GetValueOrDefault(gachaId);

    /// <summary>The built pools of a premium or step-up banner.</summary>
    public BannerPools? Pools(int gachaId, AttributeType? weaponAttribute = null, bool featuredOnly = false)
    {
        if (Find(gachaId) is not { BoxSummon: null } entry)
        {
            return null;
        }

        return _pools.GetOrAdd((gachaId, weaponAttribute, featuredOnly), key =>
        {
            BannerSetup setup = Setups.SetupOf(key.Item1);
            return new Lazy<BannerPools>(() =>
            {
                BannerSetup built = key.Item2 is { } attribute ? setup with { WeaponAttribute = attribute } : setup;
                if (key.Item3)
                {
                    // Only the listed featured costumes and weapons at 4-star: the rules' costumes are out, both 4-star tiers hold the featured alone.
                    built = built with { Rules = [], ExclusiveTiers = [.. setup.ExclusiveTiers, new TierKey(RarityType.SS_RARE, TierKind.COSTUME), new TierKey(RarityType.SS_RARE, TierKind.WEAPON)], GuaranteeFeatured = false };
                }

                return BuildPools(Items, built, entry.PoolAsOf, PoolRules, Pairs);
            });
        }).Value;
    }

    public IReadOnlyList<PromotionSlide> Slides(int gachaId) => _slides.GetValueOrDefault(gachaId) ?? [];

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
            catalog.Problems.AddRange(Validate(items, setup, pool, pairs));
        }

        return catalog;
    }

    #region Entries

    private const int StepUpGroupDivisor = 1000;
    private const int PhaseIdMultiplier = 10;

    private static List<GachaEntry> BuildEntries(SummonItems items, BoxSummonTable boxes, GachaTable setups)
    {
        DarkMasterMemoryDatabase db = items.Database;
        Dictionary<int, (GachaEntry Entry, int StepCount)> stepUpGroups = [];
        List<GachaEntry> entries = [];

        // A step-up the seed records is listed from its own listing; master data's rows for the same art are not used.
        HashSet<string> recordedStepUps = [.. setups.All.Where(s => s.StepUp && s.Enabled && s.Listing != null).Select(s => s.Listing!.Asset)];
        int index = -1;
        foreach (EntityMMomBanner banner in db.EntityMMomBanner)
        {
            index++;
            if (banner.DestinationDomainType != DomainType.GACHA || boxes.Find(banner.DestinationDomainId) != null
                || banner.BannerAssetName.StartsWith("portal_cage_", StringComparison.Ordinal)
                || banner.BannerAssetName.StartsWith("recycle_", StringComparison.Ordinal))
            {
                continue;
            }

            int gachaId = banner.DestinationDomainId;
            if (banner.BannerAssetName.StartsWith("step_up_", StringComparison.Ordinal))
            {
                if (recordedStepUps.Contains(banner.BannerAssetName))
                {
                    continue;
                }

                int groupId = gachaId / StepUpGroupDivisor;
                if (stepUpGroups.TryGetValue(groupId, out (GachaEntry Entry, int StepCount) group))
                {
                    stepUpGroups[groupId] = (group.Entry, group.StepCount + 1);
                    continue;
                }

                stepUpGroups[groupId] = (new GachaEntry
                {
                    GachaId = groupId,
                    LabelType = GachaLabelType.PREMIUM,
                    ModeType = GachaModeType.STEPUP,
                    StartDatetime = banner.StartDatetime,
                    EndDatetime = banner.EndDatetime,
                    PoolAsOf = banner.StartDatetime,
                    Medal = items.MedalByGachaId.GetValueOrDefault(gachaId),
                    BannerAssetName = banner.BannerAssetName,
                    SortOrder = banner.SortOrderDesc,
                    DecorationType = GachaDecorationType.FESTIVAL,
                    StepUpFirstGachaId = gachaId,
                    MasterIndex = index
                }, 1);
                continue;
            }

            BannerSetup setup = setups.SetupOf(gachaId);
            if (!setup.Enabled)
            {
                continue;
            }

            // A shard is optional: some banners never had one. A banner without a medal row of its own can hand out another banner's shard.
            EntityMGachaMedal? medal = items.MedalByGachaId.GetValueOrDefault(gachaId)
                ?? (setup.SharesMedalOf is { } shared ? items.MedalByGachaId.GetValueOrDefault(shared) : null);
            // The banner's own record (its listing) wins over master data's banner row, which is only the fallback.
            BannerListing? own = setup.Listing;
            long start = own != null ? (own.Start == 0 ? BannerListing.OpenStart : own.Start) : banner.StartDatetime;
            string asset = own?.Asset ?? banner.BannerAssetName;
            entries.Add(new GachaEntry
            {
                GachaId = gachaId,
                LabelType = GachaLabelType.PREMIUM,
                ModeType = GachaModeType.BASIC,
                StartDatetime = start,
                EndDatetime = own != null ? (own.End == 0 ? BannerListing.OpenEnd : own.End) : banner.EndDatetime,
                PoolAsOf = own != null ? own.Start : banner.StartDatetime,
                Medal = medal,
                BannerAssetName = asset,
                SortOrder = own != null ? own.SortOrder : banner.SortOrderDesc,
                DecorationType = own != null || asset.StartsWith("limited_", StringComparison.Ordinal) ? GachaDecorationType.FESTIVAL : GachaDecorationType.NORMAL,
                PricePhases = [.. setup.Phases.Select(p => ToPricePhase(gachaId, p, setup, setups))],
                MasterIndex = index
            });
        }

        // Banners master data has no banner row for are listed from their own seed listing (image, dates, place).
        HashSet<int> listed = [.. entries.Select(e => e.GachaId)];
        foreach (BannerSetup setup in setups.All.Where(s => s.Listing != null && s.Enabled && !listed.Contains(s.GachaId) && boxes.Find(s.GachaId) == null).OrderBy(s => s.GachaId))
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
                Medal = items.MedalByGachaId.GetValueOrDefault(setup.GachaId)
                    ?? (setup.SharesMedalOf is { } shared ? items.MedalByGachaId.GetValueOrDefault(shared) : null),
                BannerAssetName = listing.Asset,
                SortOrder = listing.SortOrder,
                DecorationType = GachaDecorationType.FESTIVAL,
                PricePhases = [.. setup.Phases.Select(p => ToPricePhase(setup.GachaId, p, setup, setups))],
                MaxStepNumber = setup.StepUp ? setup.Phases.Max(p => p.Slot) : 0,
                StepUpFirstGachaId = setup.StepUp ? setup.GachaId : 0,
                MaxRounds = setup.StepUp ? setup.MaxRounds : 0,
                MasterIndex = int.MaxValue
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

        foreach ((int groupId, (GachaEntry entry, int stepCount)) in stepUpGroups)
        {
            List<PricePhase> phases = BuildStepUpPhases(groupId, stepCount);
            entries.Add(entry with { PricePhases = phases, MaxStepNumber = phases.Count == 0 ? 0 : phases.Max(p => p.StepNumber) });
        }

        return entries;
    }

    private static PricePhase ToPricePhase(int gachaId, PhaseSetup phase, BannerSetup setup, GachaTable table)
    {
        // A phase can roll with its own profile (a step of a step-up); the last slot it holds is that profile's.
        RateProfile? own = phase.ProfileKey is { } key ? table.Profiles.GetValueOrDefault(key) : null;
        RateProfile profile = own ?? setup.Profile;
        return ToPricePhase(gachaId, phase, profile, own, setup.StepUp) with { WeaponAttribute = setup.StepUp ? phase.WeaponAttribute : null, LastSlotFeatured = setup.StepUp && phase.LastSlotFeatured, LastSlotRules = setup.StepUp && phase.LastSlotRules, FeaturedOnly = setup.StepUp && phase.FeaturedOnly };
    }

    private static PricePhase ToPricePhase(int gachaId, PhaseSetup phase, RateProfile profile, RateProfile? own, bool stepUp) => new()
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
        FixedRarityMin = phase.LastSlot ? (int)(profile.LastSlot ?? 0) : 0,
        FixedCount = phase.LastSlot && profile.LastSlot != null ? 1 : 0,
        LimitScope = phase.LimitScope,
        Limit = phase.EffectiveLimit,
        Bonus = phase.Bonuses
    };

    /// <summary>Step-up banners (not reviewed yet): made-up prices 2000 / free / 3000 / free / 5000, a 4-star in the last step's last slot.</summary>
    private static List<PricePhase> BuildStepUpPhases(int groupId, int totalSteps)
    {
        int[] stepCosts = [2000, 0, 3000, 0, 5000];
        int count = Math.Min(totalSteps, stepCosts.Length);
        List<PricePhase> phases = new(count);
        for (int i = 0; i < count; i++)
        {
            int step = i + 1;
            bool last = step == count;
            phases.Add(new PricePhase
            {
                PhaseId = groupId * PhaseIdMultiplier + step,
                PriceType = stepCosts[i] == 0 ? PriceType.GEM : PriceType.PAID_GEM,
                Price = stepCosts[i],
                RegularPrice = 3000,
                DrawCount = 10,
                FixedRarityMin = last ? (int)RarityType.SS_RARE : 0,
                FixedCount = last ? 1 : 0,
                LimitScope = LimitScope.NONE,
                StepNumber = step
            });
        }

        return phases;
    }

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
        bool heldLast = setup.Phases.Any(p => p.LastSlotFeatured || p.LastSlotRules);
        if (!setup.GuaranteeFeatured && !heldLast)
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
            UnboostedTiers = setup.GuaranteeFeatured ? BuildTiers(items, setup, poolAsOf, pool, pairs, addedByRules, new HashSet<TierKey>()) : null,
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
            List<int> costumes = ResolveRule(items, rule, poolAsOf);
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
        bool Available(long released) => cutoff <= 0 || released <= cutoff;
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
            if (!Available(c.Released))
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
            if (!Available(w.Released) || IsFeatured(PossessionType.WEAPON, w.Id))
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
    public static List<GachaProblem> Validate(SummonItems items, BannerSetup setup, GeneralPoolRules pool, CostumeWeaponPairs.Snapshot pairs)
    {
        List<GachaProblem> problems = [.. GachaSeed.CheckProfile(setup.Profile).Concat(GachaSeed.CheckBanner(setup)).Select(m => new GachaProblem(setup.GachaId, true, m))];
        void Error(string message) => problems.Add(new GachaProblem(setup.GachaId, true, message));
        void Warn(string message) => problems.Add(new GachaProblem(setup.GachaId, false, message));

        long start;
        if (setup.Listing != null)
        {
            start = setup.Listing.Start;
        }
        else if (!items.BannerStart.TryGetValue(setup.GachaId, out start))
        {
            Warn("no banner row in master data has this gacha id, and the banner has no listing.");
        }

        foreach (FeaturedItem item in setup.Featured)
        {
            RarityType? rarity = items.RarityOf(item.PossessionType, item.PossessionId);
            if (rarity == null)
            {
                Error($"featured {item.PossessionType} {item.PossessionId} doesn't exist.");
            }
            else if (rarity < RarityType.S_RARE)
            {
                Error($"featured {item.PossessionType} {item.PossessionId} is below 3-star.");
            }

            if (item.PossessionType == PossessionType.WEAPON && pairs.IsPaired(item.PossessionId))
            {
                Error($"featured weapon {item.PossessionId} comes with costume {pairs.WeaponToCostume[item.PossessionId]}: feature the costume instead.");
            }

            if (item.PossessionType == PossessionType.COSTUME && pairs.WeaponOf(item.PossessionId) == 0)
            {
                Warn($"featured costume {item.PossessionId} has no paired weapon.");
            }
        }

        foreach (FeaturedRule rule in setup.Rules)
        {
            if (ResolveRule(items, rule, start).Count == 0)
            {
                Error($"a featured rule ({FormatRule(rule)}) matches no costume released by the banner's start.");
            }

            foreach (int id in rule.Includes.Where(id => !items.PoolCostumes.Any(c => c.Id == id && c.Rarity == rule.Rarity)))
            {
                Error($"a featured rule includes costume {id}, which isn't a summonable costume of its rarity.");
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
                Error($"the featured shares of the {tier.Key} tier add up to {total:0.######}, more than the whole tier (make the tier exclusive if only these items can come up).");
            }
        }

        BannerPools pools = BuildPools(items, setup, start, pool, pairs);
        foreach (TierKey key in exclusive)
        {
            if (pools.Tier(key).Featured.Count == 0)
            {
                Error($"the exclusive {key} tier has no featured item.");
            }
        }

        foreach (RateTier tier in setup.Profile.Tiers.Where(t => t.Weight > 0))
        {
            if (pools.Tier(tier.Key).IsEmpty)
            {
                bool fallsBack = tier.Kind == TierKind.COSTUME && !pools.Tier(new TierKey(tier.Rarity, TierKind.WEAPON)).IsEmpty;
                if (fallsBack)
                {
                    Warn($"the {tier.Key} tier is empty after the banner's filters; its summons give a {tier.Rarity} weapon instead.");
                }
                else
                {
                    Error($"the {tier.Key} tier has no item: its summons fall back to a 2-star weapon (and are refused when there is none).");
                }
            }
        }

        if (setup.SharesMedalOf is { } shared && !items.MedalByGachaId.ContainsKey(shared))
        {
            Error($"it hands out the shard of banner {shared}, which has none.");
        }

        foreach (BannerBonus bonus in setup.Phases.SelectMany(p => p.Bonuses).Distinct())
        {
            if (!items.Exists(bonus.PossessionType, bonus.PossessionId))
            {
                Error($"bonus {bonus.PossessionType} {bonus.PossessionId} doesn't exist.");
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
    public (List<TierRate> Tiers, List<ItemRate> Items) Rates(int gachaId)
    {
        BannerSetup setup = SetupOf(gachaId);
        BannerPools pools = Pools(gachaId) ?? BuildPools(Items, setup, setup.Listing?.Start ?? Items.BannerStart.GetValueOrDefault(gachaId), PoolRules, Pairs);
        return RatesOf(setup, pools);
    }

    public static (List<TierRate> Tiers, List<ItemRate> Items) RatesOf(BannerSetup setup, BannerPools pools)
    {
        RateProfile profile = setup.Profile;
        Dictionary<TierKey, double> normal = Normalize(profile.Effective());
        Dictionary<TierKey, double> last = profile.LastSlot is { } minRarity ? Normalize(profile.Effective(minRarity, profile.LastSlotKind)) : normal;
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
                double lastSlot = setup.GuaranteeFeatured && pools.GuaranteedPool != null && key.Kind == TierKind.COSTUME && profile.LastSlotKind == TierKind.COSTUME ? 0 : last.GetValueOrDefault(key) * share;
                rates.Add(new ItemRate(key, (PossessionType)item.PossessionType, item.PossessionId, tier.Featured.Any(f => f.Item == item), normal.GetValueOrDefault(key) * share, lastSlot));
            }
        }

        if (setup.GuaranteeFeatured && pools.GuaranteedPool != null)
        {
            foreach ((PoolItem item, double share) in ItemShares(pools.GuaranteedPool))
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

    private static Dictionary<TierKey, double> Normalize(IReadOnlyList<RateTier> tiers)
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

    public GachaCatalog Get(DarkMasterMemoryDatabase db, BoxSummonTable boxes)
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

    public void Apply(GachaTable table) => _current = table;
}
