using MariesWonderland.Configuration;
using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Gacha;
using MariesWonderland.Summons;
using MariesWonderland.Tests.Infrastructure;
using MariesWonderland.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using GachaServiceImpl = MariesWonderland.Services.GachaService;

namespace MariesWonderland.Tests.Services;

/// <summary>Pools and their checks: featured shares, exclusive tiers, rule weights, step pools, the general pool and the catalog.</summary>
public partial class GachaTableTests
{
    [Fact]
    public void TierPool_FeaturedItemsGetTheirShareAndTheRestSplitsTheLeftover()
    {
        PoolItem featuredA = new((int)PossessionType.COSTUME, 1, RarityType.SS_RARE);
        PoolItem featuredB = new((int)PossessionType.COSTUME, 2, RarityType.SS_RARE);
        PoolItem[] rest = [.. Enumerable.Range(10, 4).Select(id => new PoolItem((int)PossessionType.COSTUME, id, RarityType.SS_RARE))];
        TierPool pool = new(rest, [(featuredA, 0.25), (featuredB, 0.5)]);
        Random random = new(1234);

        const int Rolls = 40000;
        Dictionary<int, int> counts = [];
        for (int i = 0; i < Rolls; i++)
        {
            int id = pool.PickItem(random.NextDouble(), random).PossessionId;
            counts[id] = counts.GetValueOrDefault(id) + 1;
        }

        Assert.InRange(counts[1] / (double)Rolls, 0.24, 0.26);
        Assert.InRange(counts[2] / (double)Rolls, 0.49, 0.51);
        Assert.InRange(counts[10] / (double)Rolls, 0.0575, 0.0675);
    }

    [Fact]
    public void ExclusiveTier_HoldsOnlyTheFeaturedItems_WhateverTheRoundingOfTheirShares()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        foreach (int costumeId in new[] { 701, 702, 703, 704 })
        {
            AddCostume(masterDb, costumeId, 800 + costumeId - 700, shopItemId: costumeId);
        }

        BannerSetup setup = new()
        {
            GachaId = PremiumBannerId,
            Featured = [new(PossessionType.COSTUME, 701, 0.333333), new(PossessionType.COSTUME, 702, 0.333333), new(PossessionType.COSTUME, 703, 0.333333)],
            ExclusiveTiers = [new TierKey(RarityType.SS_RARE, TierKind.COSTUME)]
        };
        BannerPools pools = GachaCatalog.BuildPools(SummonItems.Build(masterDb), setup, 0, new GeneralPool().Current, GachaTestKit.PairsFromShop(masterDb).Current);

        TierPool costumes = pools.PoolForTier(new TierKey(RarityType.SS_RARE, TierKind.COSTUME));
        Assert.Empty(costumes.Rest);
        Assert.Equal(1.0, costumes.Featured.Sum(f => f.Share), 12);
        Random random = new(7);
        for (int i = 0; i < 2000; i++)
        {
            Assert.NotEqual(704, costumes.PickItem(random.NextDouble(), random).PossessionId);
        }
    }

    [Fact]
    public void BuildPools_AnExclusiveRuleThatAlsoFindsTheListedCostumes_GivesWhatTheListLeavesToTheCostumesItAdds()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        foreach (int costumeId in new[] { 701, 702, 703, 704, 705 })
        {
            AddCostume(masterDb, costumeId, 800 + costumeId - 700, shopItemId: costumeId);
        }

        // Four listed at 20% each, and an exclusive rule that finds those four and 705: 705 gets the 20% left, not a fifth of it.
        BannerSetup setup = new()
        {
            GachaId = PremiumBannerId,
            Featured = [.. new[] { 701, 702, 703, 704 }.Select(id => new FeaturedItem(PossessionType.COSTUME, id, 0.2))],
            Rules = [new FeaturedRule([], [], RarityType.SS_RARE, true, Include: [701, 702, 703, 704, 705])]
        };
        BannerPools pools = GachaCatalog.BuildPools(SummonItems.Build(masterDb), setup, 0, new GeneralPool().Current, GachaTestKit.PairsFromShop(masterDb).Current);

        TierPool costumes = pools.PoolForTier(new TierKey(RarityType.SS_RARE, TierKind.COSTUME));
        Assert.Empty(costumes.Rest);
        Assert.Equal(5, costumes.Featured.Count);
        Assert.All(costumes.Featured, f => Assert.Equal(0.2, f.Share, 12));
    }

    [Fact]
    public void WeaponTiers_HoldOnlyWeaponsWithoutACostume()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddCostume(masterDb, 701, 801, shopItemId: 1);
        AddWeapon(masterDb, 804, RarityType.SS_RARE, termId: 1);

        BannerPools pools = GachaCatalog.BuildPools(SummonItems.Build(masterDb), new BannerSetup { GachaId = PremiumBannerId }, 0, new GeneralPool().Current, GachaTestKit.PairsFromShop(masterDb).Current);

        Assert.Equal([804], pools.PoolForTier(new TierKey(RarityType.SS_RARE, TierKind.WEAPON)).Rest.Select(i => i.PossessionId));
        Assert.Equal([701], pools.PoolForTier(new TierKey(RarityType.SS_RARE, TierKind.COSTUME)).Rest.Select(i => i.PossessionId));
    }

    [Fact]
    public void GeneralPool_RefreshesEverySixMonthsFromItsFirstDate()
    {
        GeneralPoolRules pool = new GeneralPool([], [], DateTimeOffset.Parse("2021-07-28T22:00:00Z"), 6).Current;
        long UnixMsOf(string iso) => DateTimeOffset.Parse(iso).ToUnixTimeMilliseconds();

        Assert.Equal(UnixMsOf("2021-07-28T22:00:00Z"), pool.CutoffFor(UnixMsOf("2021-12-20T00:00:00Z")));
        Assert.Equal(UnixMsOf("2022-01-28T22:00:00Z"), pool.CutoffFor(UnixMsOf("2022-03-01T00:00:00Z")));
        Assert.Equal(UnixMsOf("2022-07-28T22:00:00Z"), pool.CutoffFor(UnixMsOf("2022-07-28T22:00:00Z")));
        Assert.Equal(UnixMsOf("2021-01-01T00:00:00Z"), pool.CutoffFor(UnixMsOf("2021-01-01T00:00:00Z")));
        Assert.Equal(UnixMsOf("2022-03-01T00:00:00Z"), new GeneralPool().Current.CutoffFor(UnixMsOf("2022-03-01T00:00:00Z")));
    }

    [Fact]
    public async Task Catalog_IsBuiltOnce_AndAnAdminEditTakesEffectWithoutARestart()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddCostume(masterDb, 701, 801, shopItemId: 1);
        GachaBanners banners = new(GachaTable.Empty);
        GachaCatalogProvider provider = new(banners, new GeneralPool(), GachaTestKit.PairsFromShop(masterDb));

        GachaCatalog first = provider.GetCatalog(masterDb, BoxSummonTable.Empty);
        Assert.Same(first, provider.GetCatalog(masterDb, BoxSummonTable.Empty));

        banners.ReplaceTable(new GachaTable([new BannerSetup { GachaId = PremiumBannerId, Listing = new BannerListing($"limited_{PremiumBannerId}"), Featured = [new(PossessionType.COSTUME, 701, 0.5, PromotionOrder: 1)] }]));
        GachaCatalog second = provider.GetCatalog(masterDb, BoxSummonTable.Empty);
        Assert.NotSame(first, second);
        Assert.Single(second.SlidesFor(PremiumBannerId));

        provider.GeneralPool.ReplaceRules([701], [], null, 0);
        Assert.NotSame(second, provider.GetCatalog(masterDb, BoxSummonTable.Empty));
        await Task.CompletedTask;
    }

    [Fact]
    public void Validate_FlagsAPairedFeaturedWeapon_AnEmptyExclusiveTier_AndShareOverflow()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddCostume(masterDb, 701, 801, shopItemId: 1);
        AddWeapon(masterDb, 804, RarityType.SS_RARE, termId: 1);
        AddWeapon(masterDb, 805, RarityType.SS_RARE, termId: 1);
        SummonItems items = SummonItems.Build(masterDb);
        CostumeWeaponPairs.Snapshot pairs = GachaTestKit.PairsFromShop(masterDb).Current;

        List<string> ErrorsOf(BannerSetup setup) => [.. GachaCatalog.ValidateBanner(items, setup, new GeneralPool().Current, pairs).Where(p => p.IsError).Select(p => p.Message)];

        List<string> paired = ErrorsOf(new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.WEAPON, 801, 0.5)] });
        Assert.True(paired.Any(m => m.Contains("feature the costume instead")), string.Join(" | ", paired) + " pairs=" + string.Join(",", pairs.CostumeToWeapon));
        Assert.Contains(ErrorsOf(new BannerSetup { GachaId = PremiumBannerId, ExclusiveTiers = [new TierKey(RarityType.S_RARE, TierKind.COSTUME)] }), m => m.Contains("exclusive"));
        Assert.Contains(ErrorsOf(new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.WEAPON, 804, 0.6), new(PossessionType.WEAPON, 805, 0.6)] }), m => m.Contains("add up"));
        Assert.Contains(ErrorsOf(new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.WEAPON, 99999, 0.5)] }), m => m.Contains("doesn't exist"));
        Assert.DoesNotContain(ErrorsOf(new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.COSTUME, 701, 0.5)] }), m => !m.Contains("tier has no item"));
    }

    [Fact]
    public void Validate_RefusesAHeldLastSlotThatCanGiveLessThanItPromises()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddCostume(masterDb, 701, 801, shopItemId: 1);
        AddCostume(masterDb, 702, 802, shopItemId: 2, rarity: RarityType.S_RARE);
        SummonItems items = SummonItems.Build(masterDb);
        CostumeWeaponPairs.Snapshot pairs = GachaTestKit.PairsFromShop(masterDb).Current;
        RateProfile held = new("held", [new RateTier(RarityType.SS_RARE, TierKind.COSTUME, 5), new RateTier(RarityType.S_RARE, TierKind.COSTUME, 10), new RateTier(RarityType.RARE, TierKind.WEAPON, 85)]);
        PhaseSetup StepPhase(int slot) => new(slot, PhaseKind.MULTI, PriceType.GEM, 0, 3000, 3000, 10, LastSlot: true, Guarantee: new SlotGuarantee(RarityType.SS_RARE, TierKind.COSTUME, GuaranteeSource.FEATURED));
        BannerSetup StepUpBanner(params FeaturedItem[] featured) => new() { GachaId = PremiumBannerId, StepUp = true, Profile = held, Phases = [StepPhase(1), StepPhase(2)], Featured = featured, Listing = new BannerListing("step_up") };

        List<string> ErrorsOf(BannerSetup setup) => [.. GachaCatalog.ValidateBanner(items, setup, new GeneralPool().Current, pairs).Where(p => p.IsError).Select(p => p.Message)];

        // The held slot promises a 4-star costume and draws from the featured costumes: a 3-star one among them is refused.
        Assert.Contains(ErrorsOf(StepUpBanner(new(PossessionType.COSTUME, 701, 0.5), new(PossessionType.COSTUME, 702, 0.5))), m => m.Contains("held last slot can give costume 702"));
        Assert.DoesNotContain(ErrorsOf(StepUpBanner(new FeaturedItem(PossessionType.COSTUME, 701, 0.5))), m => m.Contains("held last slot"));
    }

    [Fact]
    public void StepPools_RuleWeights_HeldSlotsFromTheRules_AndFeaturedOnlySteps()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddCostume(masterDb, 701, 801, shopItemId: 1);   // featured
        AddCostume(masterDb, 702, 802, shopItemId: 2);   // added by the rule
        AddCostume(masterDb, 703, 803, shopItemId: 3);   // added by the rule
        AddCostume(masterDb, 704, 804, shopItemId: 4);   // plain
        AddWeapon(masterDb, 805, RarityType.SS_RARE, termId: 1);   // featured
        AddWeapon(masterDb, 806, RarityType.SS_RARE, termId: 1);
        SummonItems items = SummonItems.Build(masterDb);
        CostumeWeaponPairs.Snapshot pairs = GachaTestKit.PairsFromShop(masterDb).Current;
        GeneralPoolRules pool = new GeneralPool().Current;
        long asOf = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        TierKey costumes = new(RarityType.SS_RARE, TierKind.COSTUME), weapons = new(RarityType.SS_RARE, TierKind.WEAPON);
        RateProfile held = new("held", [new RateTier(RarityType.SS_RARE, TierKind.COSTUME, 5), new RateTier(RarityType.SS_RARE, TierKind.WEAPON, 5), new RateTier(RarityType.RARE, TierKind.WEAPON, 90)]);
        PhaseSetup StepPhase(int slot, GuaranteeSource? from = null, bool featuredOnly = false)
            => new(slot, PhaseKind.MULTI, PriceType.GEM, 0, 3000, 3000, 10, LastSlot: true, Guarantee: from is { } source ? new SlotGuarantee(RarityType.SS_RARE, TierKind.COSTUME, source) : null, FeaturedOnly: featuredOnly);
        BannerSetup setup = new()
        {
            GachaId = PremiumBannerId,
            StepUp = true,
            Profile = held,
            Phases = [StepPhase(1, GuaranteeSource.RULES), StepPhase(2, GuaranteeSource.FEATURED_AND_RULES), StepPhase(3, GuaranteeSource.FEATURED), StepPhase(4, featuredOnly: true)],
            Featured = [new(PossessionType.COSTUME, 701, 0.5), new(PossessionType.WEAPON, 805, 0.5)],
            Rules = [new FeaturedRule([], [], RarityType.SS_RARE, false, 0, [702, 703], null, 2)],
            Listing = new BannerListing("step_up")
        };
        BannerPools pools = GachaCatalog.BuildPools(items, setup, asOf, pool, pairs);
        Dictionary<int, double> FeaturedSharesOf(TierPool tier) => tier.Featured.ToDictionary(f => f.Item.PossessionId, f => f.Share);
        TierPool? HeldPoolForStep(int slot) => pools.GuaranteedSlotPool(GachaCatalog.PhaseOf(setup.GachaId, setup.Phases[slot - 1], setup, new Dictionary<string, RateProfile>()).Guarantee);

        // A rule with weight 2 gives its costumes twice the chance of a plain costume of what the listed ones leave.
        TierPool tier = pools.PoolForTier(costumes);
        double perWeight = 0.5 / (tier.Rest.Count + 2 * 2);
        Assert.Equal(0.5, FeaturedSharesOf(tier)[701], 9);
        Assert.Equal(2 * perWeight, FeaturedSharesOf(tier)[702], 9);
        Assert.Equal(2 * perWeight, FeaturedSharesOf(tier)[703], 9);

        // Held slot from the rules alone: their costumes by weight. Featured and rules: the listed keep their share, the rules' split the rest. Featured alone: the listed.
        Assert.Equal(new Dictionary<int, double> { [702] = 0.5, [703] = 0.5 }, FeaturedSharesOf(HeldPoolForStep(1)!));
        Assert.Equal(new Dictionary<int, double> { [701] = 0.5, [702] = 0.25, [703] = 0.25 }, FeaturedSharesOf(HeldPoolForStep(2)!));
        Assert.Equal([701], FeaturedSharesOf(HeldPoolForStep(3)!).Keys);

        // A featured-only step: both 4-star tiers hold the listed featured alone (the rules' costumes are out).
        BannerPools only = GachaCatalog.BuildPools(items, GachaCatalog.ForPhase(setup, null, featuredOnly: true), asOf, pool, pairs);
        Assert.Empty(only.PoolForTier(costumes).Rest);
        Assert.Equal([701], FeaturedSharesOf(only.PoolForTier(costumes)).Keys);
        Assert.Empty(only.PoolForTier(weapons).Rest);
        Assert.Equal([805], FeaturedSharesOf(only.PoolForTier(weapons)).Keys);
    }
}
