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

/// <summary>Rate profiles, the seed file, featured items, pools, phases, limits and payment of premium banners.</summary>
public class GachaTableTests(MasterDatabaseFixture fixture) : ServiceTestBase(fixture), IClassFixture<MasterDatabaseFixture>
{
    private const long UserId = 1L;
    private const int PremiumBannerId = 1001;

    private static readonly PhaseSetup TenGem = new(2, PhaseKind.MULTI, PriceType.GEM, 0, 3000, 3000, 10, LastSlot: true);

    [Theory]
    [InlineData(0.00, RarityType.SS_RARE, TierKind.COSTUME)]
    [InlineData(0.019, RarityType.SS_RARE, TierKind.COSTUME)]
    [InlineData(0.021, RarityType.SS_RARE, TierKind.WEAPON)]
    [InlineData(0.049, RarityType.SS_RARE, TierKind.WEAPON)]
    [InlineData(0.051, RarityType.S_RARE, TierKind.COSTUME)]
    [InlineData(0.099, RarityType.S_RARE, TierKind.COSTUME)]
    [InlineData(0.101, RarityType.S_RARE, TierKind.WEAPON)]
    [InlineData(0.199, RarityType.S_RARE, TierKind.WEAPON)]
    [InlineData(0.201, RarityType.RARE, TierKind.WEAPON)]
    [InlineData(0.999, RarityType.RARE, TierKind.WEAPON)]
    public void Standard_RollsTheRegularOdds(double unit, RarityType rarity, TierKind kind)
    {
        RateTier tier = GachaTable.Standard.Roll(unit);

        Assert.Equal((rarity, kind), (tier.Rarity, tier.Kind));
    }

    [Theory]
    [InlineData(0.019, RarityType.SS_RARE, TierKind.COSTUME)]
    [InlineData(0.021, RarityType.SS_RARE, TierKind.WEAPON)]
    [InlineData(0.051, RarityType.S_RARE, TierKind.COSTUME)]
    [InlineData(0.366, RarityType.S_RARE, TierKind.COSTUME)]
    [InlineData(0.367, RarityType.S_RARE, TierKind.WEAPON)]
    [InlineData(0.999, RarityType.S_RARE, TierKind.WEAPON)]
    public void Standard_LastSlot_GivesTheFreedOddsToTheThreeStarTiers(double unit, RarityType rarity, TierKind kind)
    {
        // The real banners' last slot: 4-star stays 2% + 3%, 3-star becomes 31.67% costumes and 63.33% weapons.
        RateTier tier = GachaTable.Standard.Roll(unit, RarityType.S_RARE);

        Assert.Equal((rarity, kind), (tier.Rarity, tier.Kind));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(0.999)]
    public void LastSlotHeldToAKind_AlwaysGivesThatKindAtTheMinimumRarityOrHigher(double unit)
    {
        GachaTable table = GachaSeed.Parse("""{ "profiles": { "sure": { "tiers": [ { "rarity": "SS_RARE", "kind": "COSTUME", "weight": 2 }, { "rarity": "SS_RARE", "kind": "WEAPON", "weight": 3 }, { "rarity": "RARE", "kind": "WEAPON", "weight": 95 } ], "lastSlot": "SS_RARE", "lastSlotKind": "COSTUME" } }, "banners": [ { "gachaId": 7, "profile": "sure" } ] }""");

        RateProfile profile = table.ProfileOf(7);
        RateTier tier = profile.Roll(unit, RarityType.SS_RARE, profile.LastSlotKind);

        Assert.Equal((RarityType.SS_RARE, TierKind.COSTUME), (tier.Rarity, tier.Kind));
    }

    [Fact]
    public void Parse_ReadsProfilesPhasePresetsRulesAndExclusiveTiers()
    {
        GachaTable table = GachaSeed.Parse("""
            {
              "profiles": { "boosted": { "title": "x1.5", "tiers": [ { "rarity": "SS_RARE", "kind": "COSTUME", "weight": 3 }, { "rarity": "RARE", "kind": "WEAPON", "weight": 97 } ], "lastSlot": "SS_RARE" } },
              "phasePresets": { "freeDaily": [ { "slot": 2, "kind": "MULTI", "priceType": "GEM", "price": 0, "draws": 10, "limitScope": "PER_DAY", "limit": 1 } ] },
              "banners": [
                { "gachaId": 7, "profile": "boosted", "phasePreset": "freeDaily", "rules": [ { "series": [ 6 ], "rarity": "SS_RARE", "exclusive": true } ] },
                { "gachaId": 8, "featured": [ { "type": "WEAPON", "id": 1, "share": 0.5 }, { "type": "COSTUME", "id": 2, "share": 0.5 } ], "exclusive": [ { "rarity": "SS_RARE", "kind": "COSTUME" } ] }
              ]
            }
            """);

        BannerSetup seven = table.Find(7)!;
        Assert.Equal("x1.5", seven.Profile.Title);
        PhaseSetup daily = Assert.Single(seven.Phases);
        Assert.Equal((LimitScope.PER_DAY, 1, true), (daily.LimitScope, daily.EffectiveLimit, daily.LastSlot));
        Assert.Contains(new TierKey(RarityType.SS_RARE, TierKind.COSTUME), seven.AllExclusiveTiers);

        BannerSetup eight = table.Find(8)!;
        Assert.Equal(PhasePresets.Regular, eight.Phases);
        // The default slide order: costumes first.
        Assert.Equal([2, 1], eight.Featured.Select(f => f.PromotionOrder));
        Assert.Same(GachaTable.Standard, eight.Profile);
    }

    [Fact]
    public void Parse_RejectsWhatCannotWork()
    {
        static string Banner(string body) => "{\"banners\":[{\"gachaId\":1," + body + "}]}";
        static string Phases(string phases) => Banner("\"phases\":[" + phases + "]");

        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Banner("\"profile\":\"nope\"")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Banner("\"featured\":[{\"type\":\"COSTUME\",\"id\":1,\"share\":1.5}]")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Banner("\"weaponAttribute\":\"FIRE\",\"weaponSkillBehaviour\":\"RECOVERY\"")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Banner("\"guaranteeFeatured\":true,\"featured\":[{\"type\":\"COSTUME\",\"id\":1,\"share\":0.5}]")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Banner("\"rules\":[{\"rarity\":\"SS_RARE\",\"exclusive\":true}]")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Phases("")));                                                                                                 // no phase
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Phases("{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10},{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10}")));    // a slot twice
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Phases("{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10,\"limitScope\":\"TOTAL\"}")));            // a limit of nothing
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Phases("{\"slot\":4,\"kind\":\"MULTI\",\"priceType\":\"CONSUMABLE_ITEM\",\"price\":1,\"draws\":10}")));                    // an item price without the item
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Phases("{\"slot\":5,\"kind\":\"FIRST_FREE\",\"priceType\":\"GEM\",\"price\":100,\"draws\":10,\"limitScope\":\"ONCE\"}")));  // a free 10x that costs
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Phases(
            "{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10,\"limitScope\":\"TOTAL\",\"limit\":5},{\"slot\":4,\"kind\":\"MULTI\",\"priceType\":\"CONSUMABLE_ITEM\",\"priceId\":1003,\"price\":1,\"draws\":10}")));  // one counter, two limits
        string step = "{\"kind\":\"MULTI\",\"priceType\":\"PAID_GEM\",\"price\":3000,\"draws\":10";
        InvalidDataException stepClash = Assert.Throws<InvalidDataException>(() => GachaSeed.Parse("{\"banners\":[{\"gachaId\":10,\"stepUp\":true,\"phases\":[" + step + ",\"slot\":1}," + step + ",\"slot\":2}," + step + ",\"slot\":3}]},{\"gachaId\":12}]}"));
        Assert.Contains("step-up 10", stepClash.Message);                                                                                                                       // 12 is step 3 of step-up 10

        GachaTable ok = GachaSeed.Parse(Phases("{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":0,\"draws\":10,\"limitScope\":\"PER_DAY\",\"limit\":1}"));
        Assert.Equal(1, ok.Find(1)!.Phases.Single().EffectiveLimit);
    }

    [Fact]
    public void Export_RoundTripsABanner()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        foreach (BannerSetup banner in table.All)
        {
            GachaTable back = GachaSeed.Parse(GachaSeed.Export(banner, table));
            Assert.Equal(GachaSeed.Canonical(banner), GachaSeed.Canonical(back.Find(banner.GachaId)!));
        }

        // The whole seed writes back to the same tables.
        GachaTable rewritten = GachaSeed.Parse(GachaSeed.Serialize(GachaSeed.ToFile(table)));
        Assert.Equal(table.All.Select(GachaSeed.Canonical).Order(), rewritten.All.Select(GachaSeed.Canonical).Order());
    }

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
            int id = pool.Pick(random.NextDouble(), random).PossessionId;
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

        TierPool costumes = pools.Tier(new TierKey(RarityType.SS_RARE, TierKind.COSTUME));
        Assert.Empty(costumes.Rest);
        Assert.Equal(1.0, costumes.Featured.Sum(f => f.Share), 12);
        Random random = new(7);
        for (int i = 0; i < 2000; i++)
        {
            Assert.NotEqual(704, costumes.Pick(random.NextDouble(), random).PossessionId);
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

        TierPool costumes = pools.Tier(new TierKey(RarityType.SS_RARE, TierKind.COSTUME));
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

        Assert.Equal([804], pools.Tier(new TierKey(RarityType.SS_RARE, TierKind.WEAPON)).Rest.Select(i => i.PossessionId));
        Assert.Equal([701], pools.Tier(new TierKey(RarityType.SS_RARE, TierKind.COSTUME)).Rest.Select(i => i.PossessionId));
    }

    [Fact]
    public void RealSeed_HasNoValidationErrors()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        SummonItems items = SummonItems.Build(MasterDb);
        GeneralPoolRules pool = GachaTestKit.SeededPool().Current;
        CostumeWeaponPairs.Snapshot pairs = GachaTestKit.SeededPairs().Current;

        List<GachaProblem> errors = [.. table.All.SelectMany(b => GachaCatalog.Validate(items, b, pool, pairs)).Where(p => p.IsError)];

        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
        // The weekly summons' duplicate rank odds (a new field) survive the seed.
        Assert.Equal([2, 2, 2, 2, 1], table.Find(10001)!.DuplicateRankWeights);
        foreach (BannerSetup banner in table.All)
        {
            // A non-exclusive tier's featured shares fit in it exactly (no rounding slack).
            foreach (IGrouping<TierKey, FeaturedItem> tier in banner.Featured.GroupBy(f => new TierKey(items.RarityOf(f.PossessionType, f.PossessionId)!.Value, f.PossessionType == PossessionType.COSTUME ? TierKind.COSTUME : TierKind.WEAPON)))
            {
                Assert.True(banner.AllExclusiveTiers.Contains(tier.Key) || tier.Sum(f => f.Share) <= 1, $"banner {banner.GachaId} tier {tier.Key}");
            }

            // A ticket price names a real consumable (the item ids are not the localization keys).
            foreach (PhaseSetup phase in banner.Phases.Where(p => p.PriceType == PriceType.CONSUMABLE_ITEM))
            {
                Assert.True(MasterDb.EntityMConsumableItem.Any(c => c.ConsumableItemId == phase.PriceId), $"banner {banner.GachaId} charges consumable {phase.PriceId}, which doesn't exist");
            }

            // An awakening grant has materials to send for every costume it can give.
            if (banner.AwakeningGrant > 0)
            {
                BannerPools awakening = GachaCatalog.BuildPools(items, banner, banner.Listing?.Start ?? 0, pool, pairs);
                foreach (int costumeId in awakening.Tiers.Values.SelectMany(t => t.Featured).Where(f => f.Item.PossessionType == (int)PossessionType.COSTUME).Select(f => f.Item.PossessionId))
                {
                    EntityMCostumeAwaken awaken = Assert.Single(MasterDb.EntityMCostumeAwaken, a => a.CostumeId == costumeId);
                    Assert.Contains(MasterDb.EntityMCostumeAwakenStepMaterialGroup, g => g.CostumeAwakenStepMaterialGroupId == awaken.CostumeAwakenStepMaterialGroupId);
                }
            }

            // A rule without a share gives its costumes the same chance as every other costume of the tier.
            foreach (FeaturedRule rule in banner.Rules.Where(r => !r.Exclusive && r.Share == 0 && r.Weight == 1))
            {
                BannerPools equal = GachaCatalog.BuildPools(items, banner, banner.Listing?.Start ?? 0, pool, pairs);
                TierPool tier = (equal.UnboostedTiers ?? equal.Tiers).GetValueOrDefault(rule.Tier) ?? TierPool.Empty;
                // The listed featured keep their shares; the costumes the rule adds split what they leave with the rest of the tier.
                HashSet<int> listed = [.. banner.Featured.Where(f => f.Share > 0).Select(f => f.PossessionId)];
                List<(PoolItem Item, double Share)> added = [.. tier.Featured.Where(f => !listed.Contains(f.Item.PossessionId))];
                double expected = Math.Max(0, 1 - tier.Featured.Where(f => listed.Contains(f.Item.PossessionId)).Sum(f => f.Share)) / (tier.Rest.Count + added.Count);
                Assert.All(added, f => Assert.Equal(expected, f.Share, 9));
            }
        }
    }

    [Fact]
    public void RealSeed_Banner45sFourStarWeaponOnlyTierHas33Weapons()
    {
        // The in-game rates page of banner 45 lists 33 four-star weapons that come without a costume.
        SummonItems items = SummonItems.Build(MasterDb);
        BannerSetup setup = GachaSeed.Load(GachaSeed.DefaultPath).SetupOf(45);
        BannerPools pools = GachaCatalog.BuildPools(items, setup, items.BannerStart[45], GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        TierPool weapons = pools.Tier(new TierKey(RarityType.SS_RARE, TierKind.WEAPON));
        Assert.Equal(33, weapons.Rest.Count + weapons.Featured.Count);
    }

    [Fact]
    public void RealSeed_PairsEveryPlayableCostumeWithOneWeaponAtMost_AndTheGeneralPoolPageUsesTheSamePairs()
    {
        CostumeWeaponPairs pairs = GachaTestKit.SeededPairs();
        Assert.Equal(pairs.Current.CostumeToWeapon.Count, pairs.Current.WeaponToCostume.Count);   // no weapon shared by two costumes
        Assert.All(pairs.Current.CostumeToWeapon, p => Assert.Contains(p.Value, MasterDb.EntityMWeapon.Select(w => w.WeaponId)));

        GeneralPoolCatalog catalog = new(new GameText(Options.Create(new ServerOptions()), NullLogger<GameText>.Instance), pairs);
        List<GeneralPoolItem> listed = catalog.Build(MasterDb);
        Assert.DoesNotContain(listed, i => i.Type == PossessionType.WEAPON && pairs.Current.IsPaired(i.Id));
        Assert.All(listed.Where(i => i.Type == PossessionType.COSTUME && pairs.Current.WeaponOf(i.Id) > 0), i => Assert.NotNull(i.PairedWeaponName));
    }

    [Fact]
    public void RealSeed_OnlyNamesItemsTheGeneralPoolScreenListsAndSwitchesTheFreebiesOff()
    {
        GeneralPoolCatalog catalog = new(new GameText(Options.Create(new ServerOptions()), NullLogger<GameText>.Instance), GachaTestKit.SeededPairs());
        HashSet<(PossessionType, int)> listed = [.. catalog.Build(MasterDb).Select(i => (i.Type, i.Id))];
        GeneralPoolRules pool = GachaTestKit.SeededPool().Current;

        Assert.All(pool.OffCostumes, id => Assert.Contains((PossessionType.COSTUME, id), listed));
        Assert.All(pool.OffWeapons, id => Assert.Contains((PossessionType.WEAPON, id), listed));
        Assert.True(pool.IsWeaponOff(340031));    // Blackbird Dagger, an event shop freebie
        Assert.True(pool.IsWeaponOff(320021));    // Faith, a mission reward
        Assert.True(pool.IsCostumeOff(31013));    // Celebratory Soldier, a freebie without an emblem
        Assert.False(pool.IsWeaponOff(340061));   // Virtuous Dignity stays in
    }

    [Fact]
    public void Rates_AddUpToTheWholeSummon()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddWeapon(masterDb, 202, RarityType.S_RARE, termId: 1);
        AddWeapon(masterDb, 203, RarityType.SS_RARE, termId: 1);
        AddCostume(masterDb, 701, 801, shopItemId: 1);
        AddCostume(masterDb, 711, 811, shopItemId: 2, RarityType.S_RARE);
        GachaCatalog catalog = GachaTestKit.Catalogs(masterDb, new GachaTable([new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.COSTUME, 701, 0.5)] }])).Get(masterDb, BoxSummonTable.Empty);

        (List<GachaCatalog.TierRate> tiers, List<GachaCatalog.ItemRate> rates) = catalog.Rates(PremiumBannerId);

        Assert.Equal(1.0, rates.Sum(r => r.PerSummon), 9);
        Assert.Equal(1.0, rates.Sum(r => r.LastSlot), 9);
        Assert.Equal(0.02, rates.Single(r => r.PossessionId == 701).PerSummon, 9);   // the whole 2% tier: the only 4-star costume
        Assert.Equal(5, tiers.Count);
    }

    [Fact]
    public async Task Draw_TenSummon_LastSlotIsThreeStarOrHigher_AndThePoolIsTheCatalogAsOfTheBannerStart()
    {
        DarkMasterMemoryDatabase masterDb = new();
        AddBanner(masterDb, PremiumBannerId, start: DateTimeOffset.UtcNow.AddDays(-1), end: DateTimeOffset.UtcNow.AddDays(1));
        AddWeapon(masterDb, 201, RarityType.RARE, termId: 1);
        AddWeapon(masterDb, 202, RarityType.S_RARE, termId: 1);
        AddWeapon(masterDb, 203, RarityType.SS_RARE, termId: 1);
        AddWeapon(masterDb, 299, RarityType.SS_RARE, termId: 2);
        masterDb.EntityMCatalogTerm.Add(new EntityMCatalogTerm { CatalogTermId = 1, StartDatetime = DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeMilliseconds() });
        masterDb.EntityMCatalogTerm.Add(new EntityMCatalogTerm { CatalogTermId = 2, StartDatetime = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeMilliseconds() });

        GachaServiceImpl service = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions { FreeGacha = true });
        GetGachaListResponse list = await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId));
        GachaPricePhase tenSummon = Assert.Single(list.Gacha).GachaPricePhase.Single(p => p.DrawCount == 10 && p.PriceType == (int)PriceType.GEM);
        Assert.Equal((int)RarityType.S_RARE, tenSummon.GachaOddsFixedRarity.FixedRarityTypeLowerLimit);

        for (int round = 0; round < 60; round++)
        {
            DrawResponse response = await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = tenSummon.GachaPricePhaseId }, FakeServerCallContext.For(UserId));

            Assert.Equal(10, response.GachaResult.Count);
            Assert.NotEqual(201, response.GachaResult[^1].GachaItem.PossessionId);
            Assert.DoesNotContain(response.GachaResult, r => r.GachaItem.PossessionId == 299);
        }

        // Three 10x tickets at once hold the last summon of each ten.
        GachaPricePhase tenTicket = Assert.Single(list.Gacha).GachaPricePhase.Single(p => p.DrawCount == 10 && p.PriceType == (int)PriceType.CONSUMABLE_ITEM);
        for (int round = 0; round < 20; round++)
        {
            DrawResponse response = await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = tenTicket.GachaPricePhaseId, ExecCount = 3 }, FakeServerCallContext.For(UserId));
            Assert.Equal(30, response.GachaResult.Count);
            Assert.All(new[] { 9, 19, 29 }, i => Assert.NotEqual(201, response.GachaResult[i].GachaItem.PossessionId));
        }

        // A gem button is never repeated: the client always sends one.
        Assert.Empty((await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = tenSummon.GachaPricePhaseId, ExecCount = 3 }, FakeServerCallContext.For(UserId))).GachaResult);
    }

    [Fact]
    public async Task Draw_AnElementBanner_OnlyHandsOutWeaponsOfThatAttribute()
    {
        DarkMasterMemoryDatabase masterDb = new();
        AddBanner(masterDb, PremiumBannerId, start: DateTimeOffset.UtcNow.AddDays(-1), end: DateTimeOffset.UtcNow.AddDays(1));
        foreach (RarityType rarity in new[] { RarityType.RARE, RarityType.S_RARE, RarityType.SS_RARE })
        {
            AddWeapon(masterDb, 300 + (int)rarity, rarity, termId: 1, AttributeType.FIRE);
            AddWeapon(masterDb, 400 + (int)rarity, rarity, termId: 1, AttributeType.WATER);
        }
        masterDb.EntityMCatalogTerm.Add(new EntityMCatalogTerm { CatalogTermId = 1, StartDatetime = DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeMilliseconds() });

        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, WeaponAttribute = AttributeType.FIRE }]);
        GachaServiceImpl service = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions { FreeGacha = true }, gachas);

        for (int round = 0; round < 40; round++)
        {
            DrawResponse response = await service.Draw(TenGemRequest(), FakeServerCallContext.For(UserId));

            Assert.All(response.GachaResult, r => Assert.InRange(r.GachaItem.PossessionId, 300, 399));
        }
    }

    [Fact]
    public async Task Draw_AHealingSkillBanner_OnlyHandsOutWeaponsWithARecoverySkill()
    {
        DarkMasterMemoryDatabase masterDb = new();
        AddBanner(masterDb, PremiumBannerId, start: DateTimeOffset.UtcNow.AddDays(-1), end: DateTimeOffset.UtcNow.AddDays(1));
        foreach (RarityType rarity in new[] { RarityType.RARE, RarityType.S_RARE, RarityType.SS_RARE })
        {
            AddWeapon(masterDb, 500 + (int)rarity, rarity, termId: 1);
            AddWeapon(masterDb, 600 + (int)rarity, rarity, termId: 1);
            masterDb.EntityMWeapon.Single(w => w.WeaponId == 500 + (int)rarity).WeaponSkillGroupId = 1;
            masterDb.EntityMWeapon.Single(w => w.WeaponId == 600 + (int)rarity).WeaponSkillGroupId = 2;
        }
        masterDb.EntityMCatalogTerm.Add(new EntityMCatalogTerm { CatalogTermId = 1, StartDatetime = DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeMilliseconds() });
        masterDb.EntityMWeaponSkillGroup.Add(new EntityMWeaponSkillGroup { WeaponSkillGroupId = 1, SlotNumber = 1, SkillId = 11 });
        masterDb.EntityMWeaponSkillGroup.Add(new EntityMWeaponSkillGroup { WeaponSkillGroupId = 2, SlotNumber = 1, SkillId = 12 });
        masterDb.EntityMSkill.Add(new EntityMSkill { SkillId = 11, SkillLevelGroupId = 21 });
        masterDb.EntityMSkill.Add(new EntityMSkill { SkillId = 12, SkillLevelGroupId = 22 });
        masterDb.EntityMSkillLevelGroup.Add(new EntityMSkillLevelGroup { SkillLevelGroupId = 21, SkillDetailId = 31 });
        masterDb.EntityMSkillLevelGroup.Add(new EntityMSkillLevelGroup { SkillLevelGroupId = 22, SkillDetailId = 32 });
        masterDb.EntityMSkillDetail.Add(new EntityMSkillDetail { SkillDetailId = 31, SkillBehaviourGroupId = 41 });
        masterDb.EntityMSkillDetail.Add(new EntityMSkillDetail { SkillDetailId = 32, SkillBehaviourGroupId = 42 });
        masterDb.EntityMSkillBehaviourGroup.Add(new EntityMSkillBehaviourGroup { SkillBehaviourGroupId = 41, SkillBehaviourId = 51 });
        masterDb.EntityMSkillBehaviourGroup.Add(new EntityMSkillBehaviourGroup { SkillBehaviourGroupId = 42, SkillBehaviourId = 52 });
        masterDb.EntityMSkillBehaviour.Add(new EntityMSkillBehaviour { SkillBehaviourId = 51, SkillBehaviourType = SkillBehaviourType.RECOVERY });
        masterDb.EntityMSkillBehaviour.Add(new EntityMSkillBehaviour { SkillBehaviourId = 52, SkillBehaviourType = SkillBehaviourType.ATTACK });

        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, WeaponSkillBehaviour = SkillBehaviourType.RECOVERY }]);
        GachaServiceImpl service = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions { FreeGacha = true }, gachas);

        for (int round = 0; round < 40; round++)
        {
            DrawResponse response = await service.Draw(TenGemRequest(), FakeServerCallContext.For(UserId));

            Assert.All(response.GachaResult, r => Assert.InRange(r.GachaItem.PossessionId, 500, 599));
        }
    }

    [Fact]
    public async Task Draw_ABannerWithBonusItems_AdvertisesThemAndGivesThemToTheGiftBoxOnEveryTenSummon()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        BannerBonus[] bonus = [new(PossessionType.MATERIAL, 311003, 2)];
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Phases = [PhasePresets.Regular[0], TenGem with { Bonus = bonus }] }]);
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions { FreeGacha = true }, gachas);
        GetGachaListResponse list = await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId));
        GachaPricePhase tenSummon = list.Gacha.Single().GachaPricePhase.Single(p => p.DrawCount == 10);
        GachaPricePhase single = list.Gacha.Single().GachaPricePhase.Single(p => p.DrawCount == 1);

        Assert.Equal((int)PossessionType.MATERIAL, Assert.Single(tenSummon.GachaBonus).PossessionType);
        Assert.Empty(single.GachaBonus);

        for (int round = 1; round <= 2; round++)
        {
            DrawResponse response = await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = tenSummon.GachaPricePhaseId }, FakeServerCallContext.For(UserId));

            GachaBonus given = Assert.Single(response.GachaBonus);
            Assert.Equal((311003, 2), (given.PossessionId, given.Count));
            Assert.Equal(2 * round, userDb.EntitySUserGift.Where(g => g.PossessionId == 311003).Sum(g => g.Count));
        }

        DrawResponse singleDraw = await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = single.GachaPricePhaseId }, FakeServerCallContext.For(UserId));
        Assert.Empty(singleDraw.GachaBonus);
    }

    [Fact]
    public async Task Draw_ABannerWithALimit_ChargesPaidGemsAndStopsAtItsLimit()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Phases = [new(2, PhaseKind.MULTI, PriceType.PAID_GEM, 0, 1500, 1500, 10, LimitScope.TOTAL, 2, true)] }]);
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserGem.Add(new EntityIUserGem { UserId = UserId, FreeGem = 9000, PaidGem = 4000 });
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions(), gachas);

        Gacha banner = (await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Single();
        GachaPricePhase phase = Assert.Single(banner.GachaPricePhase);
        Assert.Equal(((int)PriceType.PAID_GEM, 1500, 2, 0), (phase.PriceType, phase.Price, phase.LimitExecCount, phase.UserExecCount));
        Assert.True(phase.IsEnabled);

        for (int run = 0; run < 2; run++)
        {
            DrawResponse response = await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = phase.GachaPricePhaseId }, FakeServerCallContext.For(UserId));
            Assert.Equal(10, response.GachaResult.Count);
        }

        Assert.Equal((9000, 1000), (userDb.EntityIUserGem.Single().FreeGem, userDb.EntityIUserGem.Single().PaidGem));
        DrawResponse third = await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = phase.GachaPricePhaseId }, FakeServerCallContext.For(UserId));
        Assert.Empty(third.GachaResult);
        Assert.Equal(1000, userDb.EntityIUserGem.Single().PaidGem);

        GachaPricePhase after = (await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Single().GachaPricePhase.Single();
        Assert.Equal(2, after.UserExecCount);
        Assert.False(after.IsEnabled);
    }

    [Fact]
    public async Task Draw_IsRefusedWithoutTheMeans_AndNothingChanges()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Phases = [.. PhasePresets.Regular, new(5, PhaseKind.SINGLE, PriceType.PAID_GEM, 0, 300, 300, 1)] }]);

        async Task<(DrawResponse Response, DarkUserMemoryDatabase User)> Try(int slot, Action<DarkUserMemoryDatabase> give)
        {
            DarkUserMemoryDatabase userDb = new() { UserId = UserId };
            give(userDb);
            GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions(), gachas);
            DrawResponse response = await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = PremiumBannerId * 10 + slot }, FakeServerCallContext.For(UserId));
            return (response, userDb);
        }

        // No gem row at all, too few gems (free and paid together), too few paid gems, too few tickets.
        (DrawResponse none, DarkUserMemoryDatabase noneUser) = await Try(2, _ => { });
        Assert.Empty(none.GachaResult);
        Assert.Empty(noneUser.EntityIUserWeapon);

        (DrawResponse poor, DarkUserMemoryDatabase poorUser) = await Try(2, u => u.EntityIUserGem.Add(new EntityIUserGem { UserId = UserId, FreeGem = 1500, PaidGem = 1499 }));
        Assert.Empty(poor.GachaResult);
        Assert.Equal((1500, 1499), (poorUser.EntityIUserGem.Single().FreeGem, poorUser.EntityIUserGem.Single().PaidGem));
        Assert.Empty(poorUser.EntitySGachaBannerState);

        (DrawResponse paidOnly, _) = await Try(5, u => u.EntityIUserGem.Add(new EntityIUserGem { UserId = UserId, FreeGem = 3000, PaidGem = 299 }));
        Assert.Empty(paidOnly.GachaResult);

        (DrawResponse ticket, DarkUserMemoryDatabase ticketUser) = await Try(4, u => u.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = 1003, Count = 0 }));
        Assert.Empty(ticket.GachaResult);
        Assert.Equal(0, ticketUser.EntityIUserConsumableItem.Single().Count);

        // Enough: free gems first, then paid.
        (DrawResponse rich, DarkUserMemoryDatabase richUser) = await Try(2, u => u.EntityIUserGem.Add(new EntityIUserGem { UserId = UserId, FreeGem = 1500, PaidGem = 1500 }));
        Assert.Equal(10, rich.GachaResult.Count);
        Assert.Equal((0, 0), (richUser.EntityIUserGem.Single().FreeGem, richUser.EntityIUserGem.Single().PaidGem));
    }

    [Fact]
    public async Task Draw_IsRefusedForAnEndedBanner_AnUnknownPhase_AndATierWithNoItem()
    {
        DarkMasterMemoryDatabase ended = new();
        AddBanner(ended, PremiumBannerId, start: DateTimeOffset.UtcNow.AddDays(-60), end: DateTimeOffset.UtcNow.AddDays(-30));
        AddWeapon(ended, 201, RarityType.RARE, termId: 1);
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserGem.Add(new EntityIUserGem { UserId = UserId, FreeGem = 99999 });

        Assert.Empty((await CreateService(ended, userDb, new DevModeOptions()).Draw(TenGemRequest(), FakeServerCallContext.For(UserId))).GachaResult);
        Assert.Equal(10, (await CreateService(ended, userDb, new DevModeOptions { AllBanners = true }).Draw(TenGemRequest(), FakeServerCallContext.For(UserId))).GachaResult.Count);

        DarkMasterMemoryDatabase running = BannerWithOneWeapon();
        GachaServiceImpl service = CreateService(running, userDb, new DevModeOptions());
        Assert.Empty((await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = 999 }, FakeServerCallContext.For(UserId))).GachaResult);

        // A banner with no weapon at all: never a weapon id 0, the draw is refused and nothing is charged.
        DarkMasterMemoryDatabase empty = new();
        AddBanner(empty, PremiumBannerId, start: DateTimeOffset.UtcNow.AddDays(-1), end: DateTimeOffset.UtcNow.AddDays(1));
        int gems = userDb.EntityIUserGem.Single().FreeGem;
        Assert.Empty((await CreateService(empty, userDb, new DevModeOptions()).Draw(TenGemRequest(), FakeServerCallContext.For(UserId))).GachaResult);
        Assert.Equal(gems, userDb.EntityIUserGem.Single().FreeGem);
        Assert.DoesNotContain(userDb.EntityIUserWeapon, w => w.WeaponId == 0);
    }

    [Fact]
    public async Task Draw_TheSingleTicketPaysOneSummonAndTheTenTicketPaysATenSummon()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = 1002, Count = 3 });
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = 1003, Count = 2 });
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions());

        Gacha banner = (await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Single();
        GachaPricePhase single = banner.GachaPricePhase.Single(p => p.PriceType == (int)PriceType.CONSUMABLE_ITEM && p.DrawCount == 1);
        GachaPricePhase ten = banner.GachaPricePhase.Single(p => p.PriceType == (int)PriceType.CONSUMABLE_ITEM && p.DrawCount == 10);
        Assert.Equal((1002, 1003), (single.PriceId, ten.PriceId));
        // The client's two draw buttons are the first two phases: the tickets held come first.
        Assert.Equal([single.GachaPricePhaseId, ten.GachaPricePhaseId], banner.GachaPricePhase.Take(2).Select(p => p.GachaPricePhaseId));

        DrawResponse one = await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = single.GachaPricePhaseId }, FakeServerCallContext.For(UserId));
        DrawResponse tenDraw = await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = ten.GachaPricePhaseId }, FakeServerCallContext.For(UserId));

        // The single ticket never pays a 10-pull (ten tickets), and nothing is taken when it is refused.
        Assert.Empty((await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = single.GachaPricePhaseId, ExecCount = 10 }, FakeServerCallContext.For(UserId))).GachaResult);
        Assert.Equal((1, 10), (one.GachaResult.Count, tenDraw.GachaResult.Count));
        Assert.Equal((2, 1), (userDb.EntityIUserConsumableItem.Single(c => c.ConsumableItemId == 1002).Count, userDb.EntityIUserConsumableItem.Single(c => c.ConsumableItemId == 1003).Count));
    }

    [Fact]
    public async Task Draw_AnElementBanner_CanDropAnyCostumeWhoseWeaponIsOfThatElement()
    {
        DarkMasterMemoryDatabase masterDb = new();
        AddBanner(masterDb, PremiumBannerId, start: DateTimeOffset.UtcNow.AddDays(-1), end: DateTimeOffset.UtcNow.AddDays(1));
        masterDb.EntityMCatalogTerm.Add(new EntityMCatalogTerm { CatalogTermId = 1, StartDatetime = DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeMilliseconds() });
        // Costume 701 comes with the fire weapon 801, costume 702 with the water weapon 802.
        AddCostume(masterDb, 701, 801, shopItemId: 1, attribute: AttributeType.FIRE);
        AddCostume(masterDb, 702, 802, shopItemId: 2, attribute: AttributeType.WATER);
        AddWeapon(masterDb, 803, RarityType.SS_RARE, termId: 1, AttributeType.FIRE);
        AddWeapon(masterDb, 201, RarityType.RARE, termId: 1, AttributeType.FIRE);

        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, WeaponAttribute = AttributeType.FIRE }]);
        GachaServiceImpl service = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions { FreeGacha = true }, gachas);

        HashSet<int> seen = [];
        HashSet<int> alone = [];
        for (int round = 0; round < 400; round++)
        {
            DrawResponse response = await service.Draw(TenGemRequest(), FakeServerCallContext.For(UserId));
            foreach (DrawGachaOddsItem result in response.GachaResult)
            {
                seen.Add(result.GachaItem.PossessionId);
                if (result.GachaItem.PossessionType == (int)PossessionType.WEAPON)
                    alone.Add(result.GachaItem.PossessionId);
            }
        }

        Assert.Contains(701, seen);
        Assert.DoesNotContain(702, seen);
        Assert.DoesNotContain(802, seen);
        Assert.DoesNotContain(801, alone);   // a costume's weapon only ever comes with it
    }

    [Fact]
    public async Task Draw_ACostumeOfAnExcludedSeriesAndItsWeaponAreOnlyHandedOutByTheirOwnBanner()
    {
        async Task<HashSet<int>> DrawAll(GachaTable gachas, GeneralPool pool)
        {
            DarkMasterMemoryDatabase masterDb = new();
            AddBanner(masterDb, PremiumBannerId, start: DateTimeOffset.UtcNow.AddDays(-1), end: DateTimeOffset.UtcNow.AddDays(1));
            masterDb.EntityMCatalogTerm.Add(new EntityMCatalogTerm { CatalogTermId = 1, StartDatetime = DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeMilliseconds() });
            // 701 and 702 are switched off in the general pool, 703 is an ordinary costume.
            AddCostume(masterDb, 701, 801, shopItemId: 1);
            AddCostume(masterDb, 702, 802, shopItemId: 2);
            AddCostume(masterDb, 703, 803, shopItemId: 3);
            AddWeapon(masterDb, 804, RarityType.SS_RARE, termId: 1);
            AddWeapon(masterDb, 201, RarityType.RARE, termId: 1);

            GachaServiceImpl service = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions { FreeGacha = true }, gachas, pool);
            HashSet<int> seen = [];
            for (int round = 0; round < 400; round++)
            {
                DrawResponse response = await service.Draw(TenGemRequest(), FakeServerCallContext.For(UserId));
                foreach (DrawGachaOddsItem result in response.GachaResult)
                {
                    seen.Add(result.GachaItem.PossessionId);
                    if (result.GachaItemBonus.PossessionId != 0)
                        seen.Add(result.GachaItemBonus.PossessionId);
                }
            }

            return seen;
        }

        GeneralPool excluded = new([701, 702], []);

        HashSet<int> general = await DrawAll(new GachaTable([]), excluded);
        Assert.Contains(703, general);
        Assert.Contains(804, general);
        Assert.DoesNotContain(701, general);
        Assert.DoesNotContain(801, general);
        Assert.DoesNotContain(702, general);
        Assert.DoesNotContain(802, general);

        HashSet<int> ownBanner = await DrawAll(new GachaTable([new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.COSTUME, 701, 0.5)] }]), excluded);
        Assert.Contains(701, ownBanner);
        Assert.Contains(801, ownBanner);
        Assert.DoesNotContain(702, ownBanner);
        Assert.DoesNotContain(802, ownBanner);
    }

    [Fact]
    public void GeneralPool_RefreshesEverySixMonthsFromItsFirstDate()
    {
        GeneralPoolRules pool = new GeneralPool([], [], DateTimeOffset.Parse("2021-07-28T22:00:00Z"), 6).Current;
        long At(string iso) => DateTimeOffset.Parse(iso).ToUnixTimeMilliseconds();

        Assert.Equal(At("2021-07-28T22:00:00Z"), pool.CutoffFor(At("2021-12-20T00:00:00Z")));
        Assert.Equal(At("2022-01-28T22:00:00Z"), pool.CutoffFor(At("2022-03-01T00:00:00Z")));
        Assert.Equal(At("2022-07-28T22:00:00Z"), pool.CutoffFor(At("2022-07-28T22:00:00Z")));
        Assert.Equal(At("2021-01-01T00:00:00Z"), pool.CutoffFor(At("2021-01-01T00:00:00Z")));
        Assert.Equal(At("2022-03-01T00:00:00Z"), new GeneralPool().Current.CutoffFor(At("2022-03-01T00:00:00Z")));
    }

    [Fact]
    public async Task Catalog_IsBuiltOnce_AndAnAdminEditTakesEffectWithoutARestart()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddCostume(masterDb, 701, 801, shopItemId: 1);
        GachaBanners banners = new(GachaTable.Empty);
        GachaCatalogProvider provider = new(banners, new GeneralPool(), GachaTestKit.PairsFromShop(masterDb));

        GachaCatalog first = provider.Get(masterDb, BoxSummonTable.Empty);
        Assert.Same(first, provider.Get(masterDb, BoxSummonTable.Empty));

        banners.Apply(new GachaTable([new BannerSetup { GachaId = PremiumBannerId, Listing = new BannerListing($"limited_{PremiumBannerId}"), Featured = [new(PossessionType.COSTUME, 701, 0.5, PromotionOrder: 1)] }]));
        GachaCatalog second = provider.Get(masterDb, BoxSummonTable.Empty);
        Assert.NotSame(first, second);
        Assert.Single(second.Slides(PremiumBannerId));

        provider.GeneralPool.Apply([701], [], null, 0);
        Assert.NotSame(second, provider.Get(masterDb, BoxSummonTable.Empty));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task GetGachaList_ListsABannerOnlyWhileItsDatesRun_UnlessAllBannersIsOn()
    {
        DarkMasterMemoryDatabase masterDb = new();
        AddBanner(masterDb, PremiumBannerId, start: DateTimeOffset.UtcNow.AddDays(-60), end: DateTimeOffset.UtcNow.AddDays(-30));
        AddWeapon(masterDb, 201, RarityType.RARE, termId: 1);

        GachaServiceImpl normal = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions());
        GachaServiceImpl all = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions { AllBanners = true });

        Assert.Empty((await normal.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha);
        Assert.Single((await all.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha);
    }

    [Fact]
    public async Task GetGachaList_ADisabledBannerIsNotListedAndCannotBeDrawn()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Enabled = false }]);
        GachaServiceImpl service = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions { FreeGacha = true }, gachas);

        Assert.Empty((await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha);
        Assert.Empty((await service.Draw(TenGemRequest(), FakeServerCallContext.For(UserId))).GachaResult);
    }

    [Fact]
    public async Task Draw_ABannerWithoutAMedalRow_GivesTheShardOfTheBannerItNames()
    {
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(-1);
        DateTimeOffset end = DateTimeOffset.UtcNow.AddDays(1);
        DarkMasterMemoryDatabase masterDb = new();
        AddBanner(masterDb, 45, start, end);
        AddBanner(masterDb, 46, start, end, withMedal: false);
        AddBanner(masterDb, 47, start.AddDays(-5), end.AddDays(-5), withMedal: false);
        AddWeapon(masterDb, 201, RarityType.RARE, termId: 1);

        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        GachaTable gachas = new([new BannerSetup { GachaId = 46, SharesMedalOf = 45 }]);
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions { FreeGacha = true }, gachas);
        GetGachaListResponse list = await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId));

        Assert.Equal([45, 46], list.Gacha.Select(g => g.GachaId).Order());
        Assert.All(list.Gacha, g => Assert.Equal(1, g.GachaMedalId));

        Gacha volume2 = list.Gacha.Single(g => g.GachaId == 46);
        DrawResponse response = await service.Draw(new DrawRequest { GachaId = 46, GachaPricePhaseId = volume2.GachaPricePhase[0].GachaPricePhaseId }, FakeServerCallContext.For(UserId));

        Assert.All(response.GachaResult, r => Assert.Equal(9001, r.MedalBonus.PossessionId));
        Assert.Equal(response.GachaResult.Count, userDb.EntityIUserConsumableItem.Single(i => i.ConsumableItemId == 9001).Count);
    }

    [Fact]
    public async Task GetGachaList_SendsTheFeaturedItemsAsSlidesWithCostumesFirst_AndTheirPair()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddWeapon(masterDb, 203, RarityType.SS_RARE, termId: 1);
        AddCostume(masterDb, 301, 202, shopItemId: 1);
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Featured = GachaSeed.WithDefaultPromotion([new(PossessionType.WEAPON, 203, 0.2), new(PossessionType.COSTUME, 301, 0.3)]) }]);

        GachaServiceImpl service = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions(), gachas);
        Gacha banner = Assert.Single((await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha);

        Assert.Equal([(int)PossessionType.COSTUME, (int)PossessionType.WEAPON], banner.GachaModeBasic.PromotionGachaOddsItem.Select(i => i.GachaItem.PossessionType));
        Assert.Equal([1, 2], banner.GachaModeBasic.PromotionGachaOddsItem.Select(i => i.GachaItem.PromotionOrder));
        GachaOddsItem costumeSlide = banner.GachaModeBasic.PromotionGachaOddsItem[0];
        Assert.Equal(202, costumeSlide.GachaItemBonus.PossessionId);
        Assert.Equal(1, costumeSlide.GachaItemBonus.PromotionOrder);
    }

    [Fact]
    public async Task Draw_AFreeDailyBanner_AllowsOneTenSummonPerGameDay()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Phases = [new(2, PhaseKind.MULTI, PriceType.GEM, 0, 0, 0, 10, LimitScope.PER_DAY, 1, true)] }]);
        FakeTimeProvider time = new(DateTimeOffset.UtcNow);
        GachaServiceImpl service = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions(), gachas, time: time);

        GachaPricePhase phase = Assert.Single((await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Single().GachaPricePhase);
        Assert.Equal((0, 10, 1, 0, true), (phase.Price, phase.DrawCount, phase.LimitExecCount, phase.UserExecCount, phase.IsEnabled));

        DrawRequest request = new() { GachaId = PremiumBannerId, GachaPricePhaseId = phase.GachaPricePhaseId };
        Assert.Equal(10, (await service.Draw(request, FakeServerCallContext.For(UserId))).GachaResult.Count);
        Assert.Empty((await service.Draw(request, FakeServerCallContext.For(UserId))).GachaResult);
        GachaPricePhase used = Assert.Single((await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Single().GachaPricePhase);
        Assert.Equal((1, false), (used.UserExecCount, used.IsEnabled));

        // The next game day (they turn over at 08:00 UTC) the count is back to zero.
        time.Advance(TimeSpan.FromHours(25));
        GachaPricePhase fresh = Assert.Single((await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Single().GachaPricePhase);
        Assert.Equal((0, true), (fresh.UserExecCount, fresh.IsEnabled));
        Assert.Equal(10, (await service.Draw(request, FakeServerCallContext.For(UserId))).GachaResult.Count);
        Assert.Empty((await service.Draw(request, FakeServerCallContext.For(UserId))).GachaResult);
    }

    [Fact]
    public async Task Draw_AFirstFreeBanner_OffersTheFirstTenSummonForNothingOnceBesideThePaidOne()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Phases = [PhasePresets.Regular[0], new(5, PhaseKind.FIRST_FREE, PriceType.GEM, 0, 0, 3000, 10, LimitScope.ONCE, 1, true), .. PhasePresets.Regular.Skip(1)] }]);
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserGem.Add(new EntityIUserGem { UserId = UserId, FreeGem = 4000, PaidGem = 0 });
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions(), gachas);

        List<GachaPricePhase> phases = [.. (await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Single().GachaPricePhase];
        GachaPricePhase free = phases.Single(p => p.DrawCount == 10 && p.Price == 0);
        GachaPricePhase paid = phases.Single(p => p.DrawCount == 10 && p.PriceType == (int)PriceType.GEM && p.Price == 3000);
        Assert.Equal((1, 3000), (free.LimitExecCount, free.RegularPrice));
        Assert.Equal(free.GachaPricePhaseId, phases[1].GachaPricePhaseId);

        Assert.Equal(10, (await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = free.GachaPricePhaseId }, FakeServerCallContext.For(UserId))).GachaResult.Count);
        Assert.Equal(4000, userDb.EntityIUserGem.Single().FreeGem);
        Assert.Empty((await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = free.GachaPricePhaseId }, FakeServerCallContext.For(UserId))).GachaResult);

        // Using the free one doesn't use up the paid 10x, and paying doesn't give the free one back.
        Assert.Equal(10, (await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = paid.GachaPricePhaseId }, FakeServerCallContext.For(UserId))).GachaResult.Count);
        Assert.Equal(1000, userDb.EntityIUserGem.Single().FreeGem);
        List<GachaPricePhase> after = [.. (await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Single().GachaPricePhase];
        Assert.False(after.Single(p => p.GachaPricePhaseId == free.GachaPricePhaseId).IsEnabled);
        Assert.Equal(paid.GachaPricePhaseId, after[1].GachaPricePhaseId);  // the used free 10x gives way to the paid one on the client's second button
        Assert.True(after.Single(p => p.GachaPricePhaseId == paid.GachaPricePhaseId).IsEnabled);
    }

    [Fact]
    public async Task GetGachaList_ASingleOnlyBannerHasNoTenSummonPhases_AndTheLimitCountsItsSingles()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Phases = [new(1, PhaseKind.SINGLE, PriceType.GEM, 0, 300, 300, 1, LimitScope.TOTAL, 1)] }]);
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserGem.Add(new EntityIUserGem { UserId = UserId, FreeGem = 900, PaidGem = 0 });
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions(), gachas);

        GachaPricePhase phase = Assert.Single((await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Single().GachaPricePhase);
        Assert.Equal((1, 1), (phase.DrawCount, phase.LimitExecCount));
        DrawRequest request = new() { GachaId = PremiumBannerId, GachaPricePhaseId = phase.GachaPricePhaseId };
        Assert.Single((await service.Draw(request, FakeServerCallContext.For(UserId))).GachaResult);
        Assert.Empty((await service.Draw(request, FakeServerCallContext.For(UserId))).GachaResult);
        Assert.Equal(600, userDb.EntityIUserGem.Single().FreeGem);
    }

    [Fact]
    public async Task Draw_AnUnacquiredBanner_OnlyHandsOutCostumesTheUserDoesNotOwn_UnlessTheyOwnThemAll()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddCostume(masterDb, 701, 801, shopItemId: 1);
        AddCostume(masterDb, 702, 802, shopItemId: 2);
        AddCostume(masterDb, 703, 803, shopItemId: 3);

        RateProfile always4StarCostume = new("unowned", [new RateTier(RarityType.SS_RARE, TierKind.COSTUME, 100)], null);
        PhaseSetup[] single = [new(1, PhaseKind.SINGLE, PriceType.GEM, 0, 300, 300, 1)];
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Profile = always4StarCostume, UnownedCostumes = true, Phases = single }]);
        // The same with 702 featured: an owned featured costume is skipped too.
        GachaTable withFeatured = new([new BannerSetup { GachaId = PremiumBannerId, Profile = always4StarCostume, UnownedCostumes = true, Phases = single, Featured = [new(PossessionType.COSTUME, 702, 0.9)] }]);

        async Task<int> FirstCostume(GachaTable table, params int[] owned)
        {
            DarkUserMemoryDatabase userDb = new() { UserId = UserId };
            foreach (int id in owned)
                userDb.EntityIUserCostume.Add(new EntityIUserCostume { UserId = UserId, CostumeId = id });
            GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions { FreeGacha = true }, table);
            DrawResponse response = await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = PremiumBannerId * 10 + 1 }, FakeServerCallContext.For(UserId));
            return Assert.Single(response.GachaResult).GachaItem.PossessionId;
        }

        for (int trial = 0; trial < 30; trial++)
        {
            Assert.Equal(703, await FirstCostume(gachas, 701, 702));
            Assert.Equal(701, await FirstCostume(gachas, 702, 703));
            Assert.NotEqual(702, await FirstCostume(withFeatured, 702));
        }

        HashSet<int> whenOwningAll = [];
        for (int trial = 0; trial < 60; trial++)
            whenOwningAll.Add(await FirstCostume(gachas, 701, 702, 703));
        Assert.Equal(3, whenOwningAll.Count);
    }

    [Fact]
    public async Task Draw_AGuaranteeFeaturedBanner_GivesAFeaturedCostumeInTheLastSlotAndNoBoostInTheOthers()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddCostume(masterDb, 701, 801, shopItemId: 1);
        AddCostume(masterDb, 702, 802, shopItemId: 2);
        AddCostume(masterDb, 703, 803, shopItemId: 3);

        // 701 and 702 are switched off in the general pool; only 701 is featured, and the last summon of a 10x is a featured costume.
        RateProfile profile = new("guaranteed", GachaTable.Standard.Tiers, RarityType.SS_RARE, TierKind.COSTUME);
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Profile = profile, Featured = [new(PossessionType.COSTUME, 701, 0.5)], GuaranteeFeatured = true }]);
        GachaServiceImpl service = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions { FreeGacha = true }, gachas, new GeneralPool([701, 702], []));

        for (int round = 0; round < 100; round++)
        {
            DrawResponse response = await service.Draw(TenGemRequest(), FakeServerCallContext.For(UserId));
            Assert.Equal(701, response.GachaResult[^1].GachaItem.PossessionId);
            Assert.DoesNotContain(response.GachaResult.Take(9), r => r.GachaItem.PossessionId is 701 or 702);
        }
    }

    [Fact]
    public async Task GetGachaList_PutsTheBadgeOfEachPhaseOnItsButton_PaidOnlyAndTheExecutionsLeft()
    {
        PhaseSetup[] unlimited =
        [
            new(1, PhaseKind.SINGLE, PriceType.GEM, 0, 300, 300, 1),
            new(2, PhaseKind.MULTI, PriceType.PAID_GEM, 0, 3000, 3000, 10, LastSlot: true)
        ];
        PhaseSetup[] limited =
        [
            new(1, PhaseKind.SINGLE, PriceType.GEM, 0, 300, 300, 1, LimitScope.TOTAL, 3),
            new(2, PhaseKind.MULTI, PriceType.PAID_GEM, 0, 3000, 3000, 10, LimitScope.TOTAL, 5, LastSlot: true)
        ];

        foreach ((PhaseSetup[] phases, int[] badges) in new[] { (unlimited, new[] { 1, 3 }), (limited, new[] { 2, 4 }) })
        {
            GachaServiceImpl service = CreateService(BannerWithOneWeapon(), new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions(), new GachaTable([new BannerSetup { GachaId = PremiumBannerId, Phases = phases }]));
            GetGachaListResponse list = await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId));
            Assert.Equal(badges, list.Gacha.Single().GachaPricePhase.Select(p => p.GachaBadgeType));
        }
    }

    [Fact]
    public async Task Draw_AStepUpFromTheSeed_PlaysItsStepsInOrderWithTheirOwnBonusAndGuaranteeAndStartsOver()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddCostume(masterDb, 701, 801, shopItemId: 1);
        AddCostume(masterDb, 702, 802, shopItemId: 2);

        // Step 1 is a plain 10x with a bonus; step 2 rolls with a profile whose last slot is a costume, so it is the featured one.
        RateProfile guaranteed = new("guaranteed", GachaTable.Standard.Tiers, RarityType.SS_RARE, TierKind.COSTUME);
        PhaseSetup[] steps =
        [
            new(1, PhaseKind.MULTI, PriceType.PAID_GEM, 0, 1500, 3000, 10, LastSlot: true, Bonus: [new(PossessionType.MATERIAL, 311003, 3)]),
            new(2, PhaseKind.MULTI, PriceType.PAID_GEM, 0, 3000, 3000, 10, LastSlot: true, ProfileKey: "guaranteed")
        ];
        const int stepUpId = 501001;
        GachaTable gachas = new(
            [new BannerSetup { GachaId = stepUpId, StepUp = true, Listing = new BannerListing("step_up_501001"), Featured = [new(PossessionType.COSTUME, 701, 0.5, 1)], GuaranteeFeatured = true, Phases = steps }],
            new Dictionary<string, RateProfile> { [GachaTable.Standard.Name] = GachaTable.Standard, ["guaranteed"] = guaranteed });
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions { FreeGacha = true }, gachas, new GeneralPool([701, 702], []));

        GetGachaListResponse list = await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId));

        // One Gacha per step, each with its own id and phase and the current step; only the current step's phase is enabled.
        List<Gacha> listed = [.. list.Gacha.Where(g => g.GachaModeType == (int)GachaModeType.STEPUP)];
        Assert.Equal([stepUpId, stepUpId + 1], listed.Select(g => g.GachaId));
        Assert.Equal([1, 2], listed.Select(g => g.GachaModeStepupComposition.StepNumber));
        Assert.All(listed, g => Assert.Equal(1, g.GachaModeStepupComposition.CurrentStepNumber));
        Assert.All(listed, g => Assert.Equal(1, g.GachaModeStepupComposition.CurrentLoopCount));
        Assert.Equal("step_up_501001", listed[0].GachaModeStepupComposition.GachaAssetName);
        Assert.Equal([[true], [false]], listed.Select(g => g.GachaPricePhase.Select(p => p.IsEnabled).ToList()));
        Assert.All(listed.SelectMany(g => g.GachaPricePhase), p => Assert.Equal(6, p.GachaBadgeType));
        Assert.Empty(listed[0].GachaModeStepupComposition.PromotionGachaOddsItem);
        Assert.NotEmpty(listed[1].GachaModeStepupComposition.PromotionGachaOddsItem);

        // Step 2 can't be played first.
        DrawRequest Step(int slot) => new() { GachaId = stepUpId + slot - 1, GachaPricePhaseId = stepUpId * 10 + slot };
        Assert.Empty((await service.Draw(Step(2), FakeServerCallContext.For(UserId))).GachaResult);

        for (int round = 1; round <= 30; round++)
        {
            DrawResponse first = await service.Draw(Step(1), FakeServerCallContext.For(UserId));
            Assert.Equal(10, first.GachaResult.Count);
            Assert.Equal((311003, 3), (Assert.Single(first.GachaBonus).PossessionId, first.GachaBonus[0].Count));
            Assert.Equal(2, first.NextGacha.GachaModeStepupComposition.CurrentStepNumber);
            Assert.Equal(stepUpId + 1, first.NextGacha.GachaId);
            Assert.True(Assert.Single(first.NextGacha.GachaPricePhase).IsEnabled);

            DrawResponse second = await service.Draw(Step(2), FakeServerCallContext.For(UserId));
            Assert.Empty(second.GachaBonus);
            Assert.Equal(701, second.GachaResult[^1].GachaItem.PossessionId);
            Assert.DoesNotContain(second.GachaResult.Take(9), r => r.GachaItem.PossessionId is 701 or 702);
            Assert.Equal(1, second.NextGacha.GachaModeStepupComposition.CurrentStepNumber);
            Assert.Equal(round + 1, second.NextGacha.GachaModeStepupComposition.CurrentLoopCount);
        }

        Assert.Equal(90, userDb.EntitySUserGift.Where(g => g.PossessionId == 311003).Sum(g => g.Count));
    }

    [Fact]
    public async Task Draw_AStepUpWithRounds_RefusesTheNextDrawOnceAllRoundsAreUsedAndDisablesItsButtons()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddCostume(masterDb, 701, 801, shopItemId: 1);
        PhaseSetup[] steps =
        [
            new(1, PhaseKind.MULTI, PriceType.PAID_GEM, 0, 1500, 3000, 10, LastSlot: true),
            new(2, PhaseKind.MULTI, PriceType.GEM, 0, 0, 0, 10, LastSlot: true)
        ];
        const int stepUpId = 503001;
        GachaTable gachas = new([new BannerSetup { GachaId = stepUpId, StepUp = true, MaxRounds = 2, Listing = new BannerListing("step_up_503001"), Phases = steps }]);
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions { FreeGacha = true }, gachas, new GeneralPool([701], []));
        DrawRequest Step(int slot) => new() { GachaId = stepUpId + slot - 1, GachaPricePhaseId = stepUpId * 10 + slot };

        // A step is one 10-pull: repeating it (here the free step 2, after step 1) is refused and the step doesn't move.
        Assert.Equal(10, (await service.Draw(Step(1), FakeServerCallContext.For(UserId))).GachaResult.Count);
        DrawRequest repeatedFreeStep = Step(2);
        repeatedFreeStep.ExecCount = 5;
        Assert.Empty((await service.Draw(repeatedFreeStep, FakeServerCallContext.For(UserId))).GachaResult);
        Assert.Equal(2, userDb.EntitySGachaBannerState.Single().StepNumber);
        Assert.Equal(10, (await service.Draw(Step(2), FakeServerCallContext.For(UserId))).GachaResult.Count);

        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(10, (await service.Draw(Step(i % 2 + 1), FakeServerCallContext.For(UserId))).GachaResult.Count);
        }

        Assert.Empty((await service.Draw(Step(1), FakeServerCallContext.For(UserId))).GachaResult);

        GetGachaListResponse list = await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId));
        List<Gacha> listed = [.. list.Gacha.Where(g => g.GachaModeType == (int)GachaModeType.STEPUP)];
        Assert.All(listed.SelectMany(g => g.GachaPricePhase), p => Assert.False(p.IsEnabled));
        Assert.All(listed, g => Assert.Equal(2, g.GachaModeStepupComposition.CurrentLoopCount));
    }

    [Fact]
    public void RealSeed_TheYuletideAndNewYearStepUps_HaveTheirPricesRoundsShardAndBonuses()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        GachaEntry yuletide = catalog.Find(9000035)!;
        Assert.Equal(5, yuletide.MaxRounds);
        Assert.Equal([1500, 1500, 2000, 2500, 3000], yuletide.PricePhases.Select(p => p.Price));
        Assert.Equal(8021, yuletide.Medal?.GachaMedalId);
        Assert.Equal([34018], table.Find(9000035)!.Featured.Select(f => f.PossessionId));

        GachaEntry newYear = catalog.Find(9000041)!;
        Assert.Equal(6, newYear.MaxRounds);
        Assert.Equal([3000, 0, 2000, 0, 5000], newYear.PricePhases.Select(p => p.Price));
        Assert.Equal([18, 0, 0, 0, 3], newYear.PricePhases.Select(p => p.Bonus.Count));
        Assert.Equal(8023, newYear.Medal?.GachaMedalId);
    }

    [Fact]
    public void RealSeed_TheNewChapterAndAnniversaryStepUps_HaveTheirPricesRoundsShardAndFeatured()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        GachaEntry newChapter = catalog.Find(507001)!;
        Assert.Equal(3, newChapter.MaxRounds);
        Assert.All(newChapter.PricePhases, p => Assert.Equal(PriceType.GEM, p.PriceType));
        Assert.Equal(12, table.Find(507001)!.Featured.Count);
        Assert.Equal(8027, newChapter.Medal?.GachaMedalId);

        GachaEntry anniversary = catalog.Find(509001)!;
        Assert.Equal(0, anniversary.MaxRounds);
        Assert.Equal([3000, 0, 2000, 0, 5000], anniversary.PricePhases.Select(p => p.Price));
        Assert.Equal([34021, 32013, 34020], table.Find(509001)!.Featured.Select(f => f.PossessionId));
        Assert.Equal(8031, anniversary.Medal?.GachaMedalId);
    }

    [Fact]
    public void RealSeed_TheFortunesDressAndGuaranteedAnniversaryStepUps_HaveTheirPricesShardAndElements()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        GachaEntry fortune = catalog.Find(510001)!;
        Assert.Equal(0, fortune.MaxRounds);
        Assert.Equal([3000, 1500, 3000, 1500, 3000], fortune.PricePhases.Select(p => p.Price));
        Assert.All(fortune.PricePhases, p => Assert.Equal(PriceType.GEM, p.PriceType));
        Assert.Equal(8030, fortune.Medal?.GachaMedalId);

        GachaEntry guaranteed = catalog.Find(9000086)!;
        Assert.Equal(1, guaranteed.MaxRounds);
        Assert.Equal([AttributeType.FIRE, AttributeType.WIND, AttributeType.DARK, AttributeType.WATER, AttributeType.LIGHT], guaranteed.PricePhases.Select(p => p.WeaponAttribute));
        Assert.All(guaranteed.PricePhases, p => Assert.Equal((int)RarityType.SS_RARE, p.FixedRarityMin));
        foreach (AttributeType element in guaranteed.PricePhases.Select(p => p.WeaponAttribute!.Value))
        {
            BannerPools pools = catalog.Pools(9000086, element)!;
            Assert.All(pools.Tiers.Where(t => t.Key.Kind == TierKind.WEAPON).SelectMany(t => t.Value.Rest), w => Assert.Equal(element, catalog.Items.Weapons[w.PossessionId].Attribute));
        }
    }

    [Fact]
    public void RealSeed_TheAutomataCrossoverStepUps_HoldTheirThreeCostumesAloneAndOneRound()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        foreach (int id in new[] { 512001, 513001, 515001 })
        {
            GachaEntry entry = catalog.Find(id)!;
            Assert.Equal(1, entry.MaxRounds);
            Assert.Contains(entry.Medal?.GachaMedalId, new int?[] { 8033, 8045 });
            Assert.Equal(5, entry.MaxStepNumber);
            Assert.Equal((int)RarityType.SS_RARE, entry.PricePhases[4].FixedRarityMin);
            BannerPools pools = catalog.Pools(id)!;
            Assert.Equal(3, pools.Tiers[new TierKey(RarityType.SS_RARE, TierKind.COSTUME)].Featured.Count);
            Assert.Empty(pools.Tiers[new TierKey(RarityType.SS_RARE, TierKind.COSTUME)].Rest);
        }
    }

    [Fact]
    public void RealSeed_TheArenaUpdateStepUp_HasFourStepsFourRoundsAndItsFeaturedLists()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        GachaEntry entry = catalog.Find(514001)!;
        Assert.Equal(4, entry.MaxStepNumber);
        Assert.Equal(4, entry.MaxRounds);
        Assert.Null(entry.Medal);
        BannerSetup setup = table.Find(514001)!;
        Assert.Equal(6, setup.Featured.Count(f => f.PossessionType == PossessionType.COSTUME));
        Assert.Equal(5, setup.Featured.Count(f => f.PossessionType == PossessionType.WEAPON));
        Assert.Equal([(int)RarityType.SS_RARE, (int)RarityType.S_RARE, (int)RarityType.S_RARE, (int)RarityType.SS_RARE], entry.PricePhases.Select(p => p.FixedRarityMin));

        // The featured take 0.25% (costumes) and 0.3% (weapons) each; the general pool of that day shares the rest of each tier.
        (_, List<GachaCatalog.ItemRate> rates) = catalog.Rates(514001);
        Assert.All(rates.Where(r => r.Featured && r.PossessionType == PossessionType.COSTUME), r => Assert.Equal(0.0025, r.PerSummon, 6));
        Assert.All(rates.Where(r => r.Featured && r.PossessionType == PossessionType.WEAPON), r => Assert.Equal(0.003, r.PerSummon, 6));
        Assert.InRange(rates.Where(r => !r.Featured && r.Tier == new TierKey(RarityType.SS_RARE, TierKind.COSTUME)).Max(r => r.PerSummon), 0.00015, 0.00025);
        Assert.InRange(rates.Where(r => !r.Featured && r.Tier == new TierKey(RarityType.SS_RARE, TierKind.WEAPON)).Max(r => r.PerSummon), 0.00025, 0.00035);
    }

    [Fact]
    public void RealSeed_TheSunAndMoonPhantasmalAndCrossoverStepUps_HaveTheirRoundsShardsAndGuarantees()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        GachaEntry sunMoon = catalog.Find(516001)!;
        Assert.Equal(5, sunMoon.MaxStepNumber);
        Assert.Equal(3, sunMoon.MaxRounds);
        Assert.Equal(8046, sunMoon.Medal?.GachaMedalId);
        Assert.Equal([1500, 3000, 3000, 3000, 3000], sunMoon.PricePhases.Select(p => p.Price));
        Assert.Equal(2, table.Find(516001)!.Featured.Count);

        GachaEntry phantasmal = catalog.Find(517001)!;
        Assert.Equal(0, phantasmal.MaxRounds);
        Assert.Equal(8050, phantasmal.Medal?.GachaMedalId);
        Assert.Equal([PriceType.PAID_GEM, PriceType.GEM, PriceType.PAID_GEM, PriceType.GEM, PriceType.PAID_GEM], phantasmal.PricePhases.Select(p => p.PriceType));
        Assert.Equal([2000, 0, 3000, 0, 5000], phantasmal.PricePhases.Select(p => p.Price));

        // Conquest and Quest Support (its art shows three steps at 3,000 paid gems) hold the last slot of step 1 to a 4-star and step 3 to a 4-star costume.
        GachaEntry conquest = catalog.Find(519001)!;
        Assert.Equal(1, conquest.MaxRounds);
        Assert.Equal([RarityType.SS_RARE, RarityType.S_RARE, RarityType.SS_RARE], conquest.PricePhases.Select(p => (RarityType)p.FixedRarityMin));
        GachaEntry support = catalog.Find(522001)!;
        Assert.Equal(1, support.MaxRounds);
        Assert.Equal([RarityType.SS_RARE, RarityType.S_RARE, RarityType.SS_RARE], support.PricePhases.Select(p => (RarityType)p.FixedRarityMin));
        Assert.Empty(table.Find(522001)!.Featured);
    }

    [Fact]
    public void RealSeed_TheDrakengardMonthlyFiftyDrawAndSupportStepUps_HaveTheirPoolsRoundsAndGuarantees()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        // Drakengard 3: every 4-star is one of the three featured costumes, so they split the whole 4-star rate (5%) three ways.
        GachaEntry drakengard = catalog.Find(523001)!;
        Assert.Equal(5, drakengard.MaxStepNumber);
        Assert.Equal(0, drakengard.MaxRounds);
        Assert.Equal(8064, drakengard.Medal?.GachaMedalId);
        Assert.Equal(RarityType.SS_RARE, (RarityType)drakengard.PricePhases[4].FixedRarityMin);
        (_, List<GachaCatalog.ItemRate> rates) = catalog.Rates(523001);
        Assert.Equal(3, rates.Count(r => r.Featured && r.PossessionType == PossessionType.COSTUME));
        Assert.All(rates.Where(r => r.Featured && r.PossessionType == PossessionType.COSTUME), r => Assert.Equal(0.05 / 3, r.PerSummon, 4));
        Assert.DoesNotContain(rates, r => !r.Featured && r.Tier == new TierKey(RarityType.SS_RARE, TierKind.COSTUME));

        GachaEntry monthly = catalog.Find(524001)!;
        Assert.Equal(3, monthly.MaxRounds);
        Assert.Equal(8069, monthly.Medal?.GachaMedalId);
        Assert.Equal([PriceType.GEM, PriceType.GEM, PriceType.GEM, PriceType.GEM, PriceType.GEM], monthly.PricePhases.Select(p => p.PriceType));
        Assert.Equal([0, 1500, 3000, 3000, 3000], monthly.PricePhases.Select(p => p.Price));
        Assert.Empty(table.Find(524001)!.Featured);

        GachaEntry fifty = catalog.Find(525001)!;
        Assert.Equal(1, fifty.MaxStepNumber);
        Assert.Equal(1, fifty.MaxRounds);
        Assert.Equal(50, fifty.PricePhases[0].DrawCount);
        Assert.Equal(12000, fifty.PricePhases[0].Price);

        GachaEntry support = catalog.Find(527001)!;
        Assert.Equal(3, support.MaxStepNumber);
        Assert.Equal(1, support.MaxRounds);
        Assert.All(support.PricePhases, p => Assert.Equal(PriceType.PAID_GEM, p.PriceType));
        Assert.Equal([RarityType.SS_RARE, RarityType.S_RARE, RarityType.SS_RARE], support.PricePhases.Select(p => (RarityType)p.FixedRarityMin));
        Assert.Empty(table.Find(527001)!.Featured);
    }

    [Fact]
    public void RealSeed_TheBlessedDressAnniversaryAndDuskStepUps_HaveTheirShardsPoolsAndGuarantees()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        GachaEntry monthly = catalog.Find(530001)!;
        Assert.Equal(3, monthly.MaxRounds);
        Assert.Equal(8070, monthly.Medal?.GachaMedalId);
        Assert.Equal([0, 1500, 3000, 3000, 3000], monthly.PricePhases.Select(p => p.Price));
        Assert.Empty(table.Find(530001)!.Featured);

        // The gem version of Blessed Dress shares banner 402's shard; the paid anniversary version has its own.
        GachaEntry gems = catalog.Find(531001)!;
        Assert.Equal(catalog.Find(402)!.Medal?.GachaMedalId, gems.Medal?.GachaMedalId);
        Assert.Equal([3000, 1500, 3000, 1500, 3000], gems.PricePhases.Select(p => p.Price));
        Assert.All(gems.PricePhases, p => Assert.Equal(PriceType.GEM, p.PriceType));
        GachaEntry paid = catalog.Find(532001)!;
        Assert.Equal(8100, paid.Medal?.GachaMedalId);
        Assert.Equal(0, paid.MaxRounds);
        Assert.Equal([2000, 0, 3000, 0, 5000], paid.PricePhases.Select(p => p.Price));
        Assert.Equal(RarityType.SS_RARE, (RarityType)paid.PricePhases[4].FixedRarityMin);
        (_, List<GachaCatalog.ItemRate> paidRates) = catalog.Rates(532001);
        Assert.DoesNotContain(paidRates, r => !r.Featured && r.Tier == new TierKey(RarityType.SS_RARE, TierKind.COSTUME));

        // Dusk: the 4-star costumes and weapons are exactly the 5 and 12 named, one round of three steps.
        GachaEntry dusk = catalog.Find(533001)!;
        Assert.Equal(3, dusk.MaxStepNumber);
        Assert.Equal(1, dusk.MaxRounds);
        Assert.Null(dusk.Medal);
        (_, List<GachaCatalog.ItemRate> duskRates) = catalog.Rates(533001);
        Assert.Equal(5, duskRates.Count(r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.COSTUME)));
        Assert.Equal(12, duskRates.Count(r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.WEAPON)));
        Assert.Equal([RarityType.SS_RARE, RarityType.S_RARE, RarityType.SS_RARE], dusk.PricePhases.Select(p => (RarityType)p.FixedRarityMin));
    }

    [Fact]
    public void RealSeed_ThePaidMonthlyFeaturedAndWovenTalesStepUps_HaveTheirExclusivePoolsAndShards()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        // Paid monthly featured: only the two featured costumes (with their weapons) exist at 4-star, so each takes half of the 5%, the shard is the plain monthly banner's.
        foreach ((int id, int monthly) in new[] { (534001, 414), (536001, 422), (551001, 462) })
        {
            GachaEntry entry = catalog.Find(id)!;
            Assert.Equal(3, entry.MaxStepNumber);
            Assert.Equal(0, entry.MaxRounds);
            Assert.Equal(catalog.Find(monthly)!.Medal?.GachaMedalId, entry.Medal?.GachaMedalId);
            Assert.All(entry.PricePhases, p => Assert.Equal(PriceType.PAID_GEM, p.PriceType));
            Assert.Equal([RarityType.S_RARE, RarityType.S_RARE, RarityType.SS_RARE], entry.PricePhases.Select(p => (RarityType)p.FixedRarityMin));
            (_, List<GachaCatalog.ItemRate> rates) = catalog.Rates(id);
            Assert.Equal(2, rates.Count(r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.COSTUME)));
            Assert.DoesNotContain(rates, r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.WEAPON));
            Assert.All(rates.Where(r => r.Featured), r => Assert.Equal(0.025, r.PerSummon, 6));
        }

        Assert.Equal([50, 50, 200], new[] { 534001, 536001, 551001 }.Select(id => table.Find(id)!.Phases.First(p => p.Slot == 1).Bonus!.Single().Count));

        GachaEntry woven = catalog.Find(535001)!;
        Assert.Equal(0, woven.MaxRounds);
        Assert.Equal(8106, woven.Medal?.GachaMedalId);
        Assert.Equal([2000, 0, 3000, 0, 5000], woven.PricePhases.Select(p => p.Price));
        Assert.Equal(18, woven.PricePhases[0].Bonus.Count);
        Assert.Equal(RarityType.SS_RARE, (RarityType)woven.PricePhases[4].FixedRarityMin);
        Assert.Equal(3, table.Find(535001)!.Featured.Count);
    }

    [Fact]
    public void RealSeed_TheCommemorationExclusiveElementLuckNewChapterAndFestivalStepUps_HaveTheirPoolsShardsAndGuarantees()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);
        TierKey costumes = new(RarityType.SS_RARE, TierKind.COSTUME);

        // Paid monthly-style banners: only the featured costumes at 4-star, sharing the plain banner's medal.
        foreach ((int id, int plain, int featured) in new[] { (537001, 435, 2), (538001, 442, 3) })
        {
            GachaEntry entry = catalog.Find(id)!;
            Assert.Equal(0, entry.MaxRounds);
            Assert.Equal(catalog.Find(plain)!.Medal?.GachaMedalId, entry.Medal?.GachaMedalId);
            (_, List<GachaCatalog.ItemRate> rates) = catalog.Rates(id);
            Assert.Equal(featured, rates.Count(r => r.Tier == costumes));
            Assert.DoesNotContain(rates, r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.WEAPON));
            Assert.Equal([RarityType.S_RARE, RarityType.S_RARE, RarityType.SS_RARE], entry.PricePhases.Select(p => (RarityType)p.FixedRarityMin));
        }

        // Element guarantee: one round, each step its element, and the only costumes in a step's pool are the four the notice lists for it.
        GachaEntry element = catalog.Find(539001)!;
        Assert.Equal(1, element.MaxRounds);
        Assert.Equal([AttributeType.DARK, AttributeType.WATER, AttributeType.FIRE, AttributeType.WIND, AttributeType.LIGHT], element.PricePhases.Select(p => p.WeaponAttribute));
        Assert.All(element.PricePhases, p => Assert.Equal(RarityType.SS_RARE, (RarityType)p.FixedRarityMin));
        int[][] listed = [[35020, 35014, 35013, 35011], [32016, 32014, 32012, 32008], [31015, 31014, 31009, 31010], [33016, 33015, 33014, 33013], [34031, 34028, 34023, 34022]];
        for (int step = 0; step < 5; step++)
        {
            BannerPools pools = catalog.Pools(539001, element.PricePhases[step].WeaponAttribute)!;
            // The costumes of a step are the four the notice names and no others, at equal chances.
            Assert.Empty(pools.Tiers[costumes].Rest);
            Assert.Equal(listed[step].Order(), pools.Tiers[costumes].Featured.Select(f => f.Item.PossessionId).Order());
            Assert.All(pools.Tiers[costumes].Featured, f => Assert.Equal(0.25, f.Share, 6));
        }

        GachaEntry newYear = catalog.Find(540001)!;
        Assert.Equal(0, newYear.MaxRounds);
        Assert.Equal(8141, newYear.Medal?.GachaMedalId);
        Assert.Equal([2000, 0, 3000, 0, 5000], newYear.PricePhases.Select(p => p.Price));
        Assert.Equal(18, newYear.PricePhases[0].Bonus.Count);

        // New Chapter: free first step, 4-star weapons only come with a costume (no standalone 4-star weapon tier).
        GachaEntry chapter = catalog.Find(550001)!;
        Assert.Equal(0, chapter.MaxRounds);
        Assert.Equal(8144, chapter.Medal?.GachaMedalId);
        Assert.Equal([0, 1500, 3000, 3000, 3000], chapter.PricePhases.Select(p => p.Price));
        Assert.DoesNotContain(catalog.Rates(550001).Item2, r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.WEAPON));
        Assert.Empty(table.Find(550001)!.Featured);

        // Festival: step 3's last slot is one of the three Celebratory costumes; the rest of the pool is the general pool plus the series.
        GachaEntry festival = catalog.Find(552001)!;
        Assert.Equal(3, festival.MaxStepNumber);
        Assert.Equal(8149, festival.Medal?.GachaMedalId);
        Assert.Equal([RarityType.S_RARE, RarityType.S_RARE, RarityType.SS_RARE], festival.PricePhases.Select(p => (RarityType)p.FixedRarityMin));
        BannerPools festivalPools = catalog.Pools(552001)!;
        Assert.Equal(3, festivalPools.GuaranteedPool!.Featured.Count);
        Assert.Contains(34026, festivalPools.UnboostedTiers![costumes].Featured.Select(f => f.Item.PossessionId));
    }

    [Fact]
    public void RealSeed_TheCelebratoryAndResoluteDressStepUps_HaveTheirShardsPricesAndGuarantees()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        // The gem versions keep their plain banner's shard (467 and 471 point at them); the paid versions have their own.
        foreach ((int gems, int plain) in new[] { (554001, 467), (556001, 471) })
        {
            GachaEntry entry = catalog.Find(gems)!;
            Assert.Equal(0, entry.MaxRounds);
            Assert.Equal(catalog.Find(plain)!.Medal?.GachaMedalId, entry.Medal?.GachaMedalId);
            Assert.Equal([3000, 1500, 3000, 1500, 3000], entry.PricePhases.Select(p => p.Price));
            Assert.All(entry.PricePhases, p => Assert.Equal(PriceType.GEM, p.PriceType));
            Assert.Equal(table.Find(plain)!.Featured.Select(f => f.PossessionId).Order(), table.Find(gems)!.Featured.Select(f => f.PossessionId).Order());
        }

        foreach ((int paid, int plain, int medal) in new[] { (553001, 467, 8150), (555001, 471, 8152) })
        {
            GachaEntry entry = catalog.Find(paid)!;
            Assert.Equal(0, entry.MaxRounds);
            Assert.Equal(medal, entry.Medal?.GachaMedalId);
            Assert.NotEqual(catalog.Find(plain)!.Medal?.GachaMedalId, entry.Medal?.GachaMedalId);
            Assert.Equal([2000, 0, 3000, 0, 5000], entry.PricePhases.Select(p => p.Price));
            Assert.Equal(19, entry.PricePhases[0].Bonus.Count);
            Assert.Equal(RarityType.SS_RARE, (RarityType)entry.PricePhases[4].FixedRarityMin);
            (_, List<GachaCatalog.ItemRate> rates) = catalog.Rates(paid);
            Assert.Equal(3, rates.Count(r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.COSTUME)));
        }
    }

    [Fact]
    public void RealSeed_TheSpring2023ToYear3StepUps_HoldTheirGuaranteesPoolsRoundsAndShards()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);
        TierKey costumes = new(RarityType.SS_RARE, TierKind.COSTUME);

        // A step whose last slot is "one of the featured": the featured keep their boost elsewhere, the held slot draws from them alone.
        foreach ((int id, int basePlain, int step) in new[] { (557001, 475, 3), (560001, 477, 3), (563001, 495, 3), (566001, 509, 3), (561001, 496, 3), (572001, 532, 3), (585001, 553, 3), (600001, 568, 3), (611001, 594, 3), (565001, 508, 4), (569001, 513, 4), (579001, 544, 4), (601001, 569, 4), (9000073, 0, 4) })
        {
            GachaEntry entry = catalog.Find(id)!;
            BannerSetup setup = table.Find(id)!;
            Assert.True(entry.MaxStepNumber >= step);
            Assert.True(entry.PricePhases[step - 1].LastSlotFeatured, $"banner {id}");
            Assert.Equal(RarityType.SS_RARE, (RarityType)entry.PricePhases[step - 1].FixedRarityMin);
            Assert.Equal(1, entry.PricePhases.Count(p => p.LastSlotFeatured));
            BannerPools pools = catalog.Pools(id)!;
            Assert.Null(pools.UnboostedTiers);
            Assert.Equal(setup.Featured.Count(f => f.PossessionType == PossessionType.COSTUME), pools.GuaranteedPool!.Featured.Count);
            if (basePlain != 0)
            {
                Assert.Equal(table.Find(basePlain)!.Featured.Select(f => (f.PossessionType, f.PossessionId)).Order(), setup.Featured.Select(f => (f.PossessionType, f.PossessionId)).Order());
            }
        }

        Assert.Equal(12, catalog.Find(567001)!.MaxRounds);
        Assert.Equal(5, catalog.Find(568001)!.MaxRounds);
        Assert.Equal(5, catalog.Find(571001)!.MaxRounds);
        Assert.Equal(2, catalog.Find(9000054)!.MaxRounds);
        Assert.Equal(5, catalog.Find(9000073)!.MaxRounds);
        Assert.Equal([500, 1500, 3000], catalog.Find(568001)!.PricePhases.Select(p => p.Price));

        // Fate Boards: two costumes alone at 4-star, none standalone weapons.
        foreach (int id in new[] { 568001, 571001 })
        {
            (_, List<GachaCatalog.ItemRate> rates) = catalog.Rates(id);
            Assert.Equal(2, rates.Count(r => r.Tier == costumes));
            Assert.DoesNotContain(rates, r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.WEAPON));
            Assert.NotNull(catalog.Find(id)!.Medal);
        }

        // Specific attack character: each step's pool holds its listed costumes alone, of the step's element.
        GachaEntry attack = catalog.Find(576001)!;
        Assert.Equal(1, attack.MaxRounds);
        Assert.Equal([AttributeType.LIGHT, AttributeType.DARK, AttributeType.FIRE, AttributeType.WATER, AttributeType.WIND], attack.PricePhases.Select(p => p.WeaponAttribute));
        int[] sizes = [4, 4, 5, 5, 3];
        for (int step = 0; step < 5; step++)
        {
            BannerPools pools = catalog.Pools(576001, attack.PricePhases[step].WeaponAttribute)!;
            Assert.Empty(pools.Tiers[costumes].Rest);
            Assert.Equal(sizes[step], pools.Tiers[costumes].Featured.Count);
        }

        // New-Chapter-like: nothing featured, no standalone 4-star weapon tier, the shard medal is the banner's own.
        foreach (int id in new[] { 559001, 562001 })
        {
            Assert.Empty(table.Find(id)!.Featured);
            Assert.DoesNotContain(catalog.Rates(id).Item2, r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.WEAPON));
            Assert.NotNull(catalog.Find(id)!.Medal);
        }

        // Paid versions that have their own shard and the base banner's featured costumes alone at 4-star.
        foreach (int id in new[] { 567001, 608001, 612001 })
        {
            GachaEntry entry = catalog.Find(id)!;
            Assert.NotNull(entry.Medal);
            Assert.Equal([2000, 0, 3000, 0, 5000], entry.PricePhases.Select(p => p.Price));
            Assert.Equal(3, catalog.Rates(id).Item2.Count(r => r.Tier == costumes));
        }

        // The all-weapons-featured banners: only the featured standalone weapons are in the 4-star weapon tier.
        foreach (int id in new[] { 565001, 569001, 579001, 601001 })
        {
            BannerSetup setup = table.Find(id)!;
            Assert.InRange(catalog.Rates(id).Item2.Count(r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.WEAPON)), 1, setup.Featured.Count(f => f.PossessionType == PossessionType.WEAPON));
            Assert.All(catalog.Rates(id).Item2.Where(r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.WEAPON)), r => Assert.True(r.Featured));
        }
    }

    [Fact]
    public void RealSeed_TheFestiveToRAbyssalStepUps_HoldTheirPastCharacterPoolsWeightsAndFeaturedOnlySteps()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);
        TierKey costumes = new(RarityType.SS_RARE, TierKind.COSTUME);

        // Step 2 of the Festive, Yuletide, Tale of Resistance and Oathbound banners: the featured at their share, the past characters split the rest.
        foreach (int id in new[] { 573001, 574001, 575001, 577001, 578001, 604001, 605001, 606001, 607001, 580001, 581001, 582001, 583001, 586001, 587001, 588001, 589001 })
        {
            BannerSetup setup = table.Find(id)!;
            GachaEntry entry = catalog.Find(id)!;
            Assert.True(entry.PricePhases[1].LastSlotFeatured && entry.PricePhases[1].LastSlotRules, $"banner {id}");
            Assert.True(entry.PricePhases[2].LastSlotFeatured && !entry.PricePhases[2].LastSlotRules, $"banner {id}");
            TierPool step2 = catalog.Pools(id)!.GuaranteedWithRules!;
            double listed = setup.Featured.Where(f => f.Share > 0).Sum(f => f.Share);
            Assert.Equal(1, step2.Featured.Sum(f => f.Share), 6);
            Assert.True(step2.Featured.Count > setup.Featured.Count, $"banner {id} has past characters");
            List<(PoolItem Item, double Share)> past = [.. step2.Featured.Where(f => setup.Featured.All(x => x.PossessionId != f.Item.PossessionId))];
            Assert.All(past, p => Assert.Equal((1 - listed) / past.Count, p.Share, 6));
            Assert.Equal(setup.Featured.Count, catalog.Pools(id)!.GuaranteedPool!.Featured.Count);
        }

        Assert.Equal(14, table.Find(586001)!.Rules.Single().Includes.Count);

        // Abyssal: step 1 holds its last slot to any Abyssal costume, steps 2 to 4 hold the featured costume and weapons alone.
        foreach (int id in new[] { 570001, 584001, 590001, 602001, 603001, 609001 })
        {
            BannerSetup setup = table.Find(id)!;
            GachaEntry entry = catalog.Find(id)!;
            Assert.True(entry.PricePhases[0].LastSlotRules && !entry.PricePhases[0].LastSlotFeatured && !entry.PricePhases[0].FeaturedOnly);
            Assert.All(entry.PricePhases.Skip(1), p => Assert.True(p.FeaturedOnly));
            BannerPools full = catalog.Pools(id)!;
            Assert.Contains(setup.Featured.First(f => f.PossessionType == PossessionType.COSTUME).PossessionId, full.GuaranteedRulesOnly!.Featured.Select(f => f.Item.PossessionId));
            Assert.True(full.GuaranteedRulesOnly.Featured.Count > 5);

            // The past Abyssal costumes have twice the chance of a plain costume of the pool.
            TierPool tier = full.Tiers[costumes];
            List<(PoolItem Item, double Share)> past = [.. tier.Featured.Where(f => setup.Featured.All(x => x.PossessionId != f.Item.PossessionId))];
            double perWeight = (1 - setup.Featured.Where(f => f.PossessionType == PossessionType.COSTUME).Sum(f => f.Share)) / (tier.Rest.Count + 2 * past.Count);
            Assert.All(past, p => Assert.Equal(2 * perWeight, p.Share, 6));

            BannerPools only = catalog.Pools(id, null, true)!;
            Assert.Empty(only.Tiers[costumes].Rest);
            Assert.Equal(setup.Featured.Count(f => f.PossessionType == PossessionType.COSTUME), only.Tiers[costumes].Featured.Count);
            Assert.Empty(only.Tiers[new TierKey(RarityType.SS_RARE, TierKind.WEAPON)].Rest);
        }

        // The last banner: no standalone 4-star weapon tier at all.
        Assert.DoesNotContain(catalog.Rates(613001).Item2, r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.WEAPON));
        Assert.True(catalog.Find(613001)!.PricePhases[3].LastSlotFeatured);
    }

    [Fact]
    public void RealSeed_TheLacrimaSoldierStepUp_HoldsItsFeaturedAloneAndShareBannerEightyTwosShard()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        GachaEntry entry = catalog.Find(900011)!;
        Assert.Equal(5, entry.MaxStepNumber);
        Assert.Equal(1, entry.MaxRounds);
        Assert.Equal(catalog.Find(82)!.Medal?.GachaMedalId, entry.Medal?.GachaMedalId);
        Assert.All(entry.PricePhases, p => Assert.Equal(3000, p.Price));
        Assert.Equal(RarityType.SS_RARE, (RarityType)entry.PricePhases[4].FixedRarityMin);
        (_, List<GachaCatalog.ItemRate> rates) = catalog.Rates(900011);
        Assert.Single(rates, r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.COSTUME));
        Assert.Single(rates, r => r.Tier == new TierKey(RarityType.SS_RARE, TierKind.WEAPON));
    }

    [Fact]
    public void RealSeed_TheSummonListIsTheRecordsAlone_EachOnce_AndMamasPromotionsAddNoBanner()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        // One entry per enabled record: a banner master data promotes twice (49, 58...) is listed once, and a promoted id we
        // never recorded (54, the step_up_500001 art...) is not listed at all.
        List<GachaEntry> listed = [.. catalog.Entries.Where(e => e.BoxSummon == null)];
        Assert.Equal(listed.Count, listed.Select(e => e.GachaId).Distinct().Count());
        Assert.Equal(table.All.Where(b => b.Enabled && b.Listing != null).Select(b => b.GachaId).Order(), listed.Select(e => e.GachaId).Order());
        Assert.Single(listed, e => e.GachaId == 58);
        Assert.DoesNotContain(listed, e => e.GachaId == 54 || e.BannerAssetName == "step_up_500001");

        // Black Friday Multi-Step is recorded under the summon id master data promotes it with (9000016), with its own steps.
        GachaEntry entry = catalog.Find(9000016)!;
        Assert.Equal(GachaModeType.STEPUP, entry.ModeType);
        Assert.Equal("step_up_501001", entry.BannerAssetName);
        Assert.Equal(5, entry.MaxStepNumber);
        Assert.Equal([1500, 2000, 3000, 3000, 3000], entry.PricePhases.Select(p => p.Price));
        Assert.All(entry.PricePhases, p => Assert.Equal(PriceType.PAID_GEM, p.PriceType));
        Assert.Equal([1, 2, 3, 0, 1], entry.PricePhases.Select(p => p.Bonus.Count));

        // Only step 4 holds its last slot to a 4-star costume, and it is one of the three featured.
        Assert.Equal([RarityType.S_RARE, RarityType.S_RARE, RarityType.S_RARE, RarityType.SS_RARE, RarityType.S_RARE], entry.PricePhases.Select(p => (RarityType)p.FixedRarityMin));
        Assert.Equal(3, table.Find(9000016)!.Featured.Count);
    }

    [Fact]
    public void RealSeed_TheRatesOfAStepAreThatStepsOwn_LikeItsDraw()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);
        GachaEntry blackFriday = catalog.Find(9000016)!;
        HashSet<int> featured = [.. table.Find(9000016)!.Featured.Where(f => f.PossessionType == PossessionType.COSTUME).Select(f => f.PossessionId)];

        // Step 4 holds its last slot to one of the three featured costumes: they share the whole slot, nothing else can come up.
        (_, List<GachaCatalog.ItemRate> step4) = catalog.Rates(9000016, blackFriday.PricePhases[3]);
        Assert.Equal(1.0, step4.Sum(r => r.LastSlot), 9);
        Assert.Equal(featured.Order(), step4.Where(r => r.LastSlot > 0).Select(r => r.PossessionId).Order());

        // Step 1 holds its last slot to 3-star or better from the whole pool, as the banner-wide rates did.
        (List<GachaCatalog.TierRate> step1Tiers, List<GachaCatalog.ItemRate> step1) = catalog.Rates(9000016, blackFriday.PricePhases[0]);
        Assert.Equal(1.0, step1.Sum(r => r.LastSlot), 9);
        Assert.Equal(0, step1Tiers.Where(t => t.Tier.Rarity < RarityType.S_RARE).Sum(t => t.LastSlot), 9);
        Assert.Contains(step1, r => r.LastSlot > 0 && !featured.Contains(r.PossessionId));
    }

    [Fact]
    public void RealSeed_BannersWithoutAMasterBannerRowAreListedFromTheirOwnListing()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        SummonItems items = SummonItems.Build(MasterDb);
        GachaCatalog catalog = GachaCatalog.Build(items, BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        // Every banner with a listing is shown with its own banner image and dates (open where it has none), master banner row or not.
        foreach (BannerSetup banner in table.All.Where(b => b.Listing != null))
        {
            GachaEntry entry = catalog.Find(banner.GachaId)!;
            Assert.Equal(banner.Listing!.Asset, entry.BannerAssetName);
            Assert.Equal(banner.Listing.Start == 0 ? BannerListing.OpenStart : banner.Listing.Start, entry.StartDatetime);
            Assert.Equal(banner.Listing.End == 0 ? BannerListing.OpenEnd : banner.Listing.End, entry.EndDatetime);
        }

        // The selective weapons banner features far more than the summon screen is sent (at most MaxSlides).
        Assert.True(catalog.Slides(60003).Count > GachaServiceImpl.MaxSlides);
    }

    [Fact]
    public async Task GetGachaList_PutsBannersOnCooldownAfterThoseThatCanBeDrawn_AndHidesATicketOnlyBannerWithoutItsTicket()
    {
        const int daily = PremiumBannerId, plain = PremiumBannerId + 1, ticketOnly = PremiumBannerId + 2;
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(-1), end = DateTimeOffset.UtcNow.AddDays(10);
        AddBanner(masterDb, plain, start, end, withMedal: false);
        AddBanner(masterDb, ticketOnly, start, end, withMedal: false);
        GachaTable gachas = new(
        [
            new BannerSetup { GachaId = daily, Phases = [new PhaseSetup(1, PhaseKind.SINGLE, PriceType.GEM, 0, 0, 0, 1, LimitScope.PER_DAY, 1, false)] },
            new BannerSetup { GachaId = plain },
            new BannerSetup { GachaId = ticketOnly, Phases = [new PhaseSetup(1, PhaseKind.SINGLE, PriceType.CONSUMABLE_ITEM, 9100, 1, 1, 1)] }
        ]);
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions { AllBanners = true }, gachas);
        async Task<List<int>> Listed() => [.. (await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Select(g => g.GachaId)];

        // No ticket: the ticket-only banner isn't listed.
        Assert.Equal([daily, plain], await Listed());

        // The daily used up: it drops below the banner that can still be drawn.
        await service.Draw(new DrawRequest { GachaId = daily, GachaPricePhaseId = daily * 10 + 1 }, FakeServerCallContext.For(UserId));
        Assert.Equal([plain, daily], await Listed());

        // A ticket brings the ticket-only banner back, ahead of the one on cooldown; with the ticket used up it goes again.
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = 9100, Count = 1 });
        Assert.Equal([plain, ticketOnly, daily], await Listed());
        userDb.EntityIUserConsumableItem.Single(c => c.ConsumableItemId == 9100).Count = 0;
        Assert.Equal([plain, daily], await Listed());
    }

    [Fact]
    public async Task Draw_ABannerWithAnAwakeningGrant_SendsTheMaterialsOfThoseAwakeningsForEveryCostumeToTheGiftBox()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddCostume(masterDb, 701, 801, shopItemId: 1);

        // Awakenings 1 to 3 take material group 10 (material 5001 x2), 4 and up group 11 (material 5002 x5).
        masterDb.EntityMCostumeAwaken.Add(new EntityMCostumeAwaken { CostumeId = 701, CostumeAwakenStepMaterialGroupId = 1 });
        masterDb.EntityMCostumeAwakenStepMaterialGroup.Add(new EntityMCostumeAwakenStepMaterialGroup { CostumeAwakenStepMaterialGroupId = 1, AwakenStepLowerLimit = 1, CostumeAwakenMaterialGroupId = 10 });
        masterDb.EntityMCostumeAwakenStepMaterialGroup.Add(new EntityMCostumeAwakenStepMaterialGroup { CostumeAwakenStepMaterialGroupId = 1, AwakenStepLowerLimit = 4, CostumeAwakenMaterialGroupId = 11 });
        masterDb.EntityMCostumeAwakenMaterialGroup.Add(new EntityMCostumeAwakenMaterialGroup { CostumeAwakenMaterialGroupId = 10, MaterialId = 5001, Count = 2 });
        masterDb.EntityMCostumeAwakenMaterialGroup.Add(new EntityMCostumeAwakenMaterialGroup { CostumeAwakenMaterialGroupId = 11, MaterialId = 5002, Count = 5 });

        RateProfile profile = new("guaranteed", GachaTable.Standard.Tiers, RarityType.SS_RARE, TierKind.COSTUME);
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Profile = profile, Featured = [new(PossessionType.COSTUME, 701, 1)], GuaranteeFeatured = true, AwakeningGrant = 5 }]);
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions { FreeGacha = true }, gachas, new GeneralPool([701], []));

        DrawResponse response = await service.Draw(TenGemRequest(), FakeServerCallContext.For(UserId));
        int costumes = response.GachaResult.Count(r => r.GachaItem.PossessionType == (int)PossessionType.COSTUME);
        Assert.True(costumes >= 1);
        Assert.Equal(costumes * 6, userDb.EntitySUserGift.Where(g => g.PossessionId == 5001).Sum(g => g.Count));   // awakenings 1 to 3
        Assert.Equal(costumes * 10, userDb.EntitySUserGift.Where(g => g.PossessionId == 5002).Sum(g => g.Count));  // awakenings 4 and 5
        Assert.Equal(costumes * 6, response.GachaBonus.Single(b => b.PossessionId == 5001).Count);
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

        List<string> Errors(BannerSetup setup) => [.. GachaCatalog.Validate(items, setup, new GeneralPool().Current, pairs).Where(p => p.IsError).Select(p => p.Message)];

        List<string> paired = Errors(new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.WEAPON, 801, 0.5)] });
        Assert.True(paired.Any(m => m.Contains("feature the costume instead")), string.Join(" | ", paired) + " pairs=" + string.Join(",", pairs.CostumeToWeapon));
        Assert.Contains(Errors(new BannerSetup { GachaId = PremiumBannerId, ExclusiveTiers = [new TierKey(RarityType.S_RARE, TierKind.COSTUME)] }), m => m.Contains("exclusive"));
        Assert.Contains(Errors(new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.WEAPON, 804, 0.6), new(PossessionType.WEAPON, 805, 0.6)] }), m => m.Contains("add up"));
        Assert.Contains(Errors(new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.WEAPON, 99999, 0.5)] }), m => m.Contains("doesn't exist"));
        Assert.DoesNotContain(Errors(new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.COSTUME, 701, 0.5)] }), m => !m.Contains("tier has no item"));
    }

    [Fact]
    public async Task Shards_ConvertOneForOneIntoBookmarks_WhenTheirAutoConvertDateHasPassed()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset convertAt = now.AddDays(3);
        DarkMasterMemoryDatabase masterDb = new();
        AddBanner(masterDb, 45, now.AddDays(-5), now.AddDays(1), autoConvert: convertAt);
        AddWeapon(masterDb, 201, RarityType.RARE, termId: 1);

        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = 9001, Count = 30 });
        FakeTimeProvider time = new(now);
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions { AllBanners = true }, new GachaTable([]), time: time);

        async Task<ConvertedGachaMedal> List() => (await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).ConvertedGachaMedal;
        int Held(int id) => userDb.EntityIUserConsumableItem.SingleOrDefault(c => c.ConsumableItemId == id)?.Count ?? 0;

        // The banner ended, but the shard's own date hasn't come yet.
        time.SetUtcNow(convertAt.AddMinutes(-1));
        Assert.Empty((await List()).ConvertedMedalPossession);
        Assert.Equal(30, Held(9001));

        time.SetUtcNow(convertAt);
        ConvertedGachaMedal converted = await List();
        Assert.Equal((9001, 30), (converted.ConvertedMedalPossession.Single().ConsumableItemId, converted.ConvertedMedalPossession.Single().Count));
        Assert.Equal((GachaServiceImpl.BookmarkConsumableItemId, 30), (converted.ObtainPossession.ConsumableItemId, converted.ObtainPossession.Count));
        Assert.Equal((0, 30), (Held(9001), Held(GachaServiceImpl.BookmarkConsumableItemId)));

        // Converting again finds nothing.
        ConvertedGachaMedal again = await List();
        Assert.Empty(again.ConvertedMedalPossession);
        Assert.Equal(0, again.ObtainPossession.Count);
        Assert.Equal(30, Held(GachaServiceImpl.BookmarkConsumableItemId));
    }

    [Fact]
    public void ShardAutoConvert_IsTheMedalRowsDate_AndTheLaterOneWhenTwoRowsShareAShard()
    {
        DarkMasterMemoryDatabase masterDb = new();
        masterDb.EntityMGachaMedal.Add(new EntityMGachaMedal { GachaMedalId = 1, ConsumableItemId = 9001, AutoConvertDatetime = 1000 });
        masterDb.EntityMGachaMedal.Add(new EntityMGachaMedal { GachaMedalId = 2, ConsumableItemId = 9001, AutoConvertDatetime = 5000 });
        masterDb.EntityMGachaMedal.Add(new EntityMGachaMedal { GachaMedalId = 3, ConsumableItemId = 9002, AutoConvertDatetime = 2000 });

        SummonItems items = SummonItems.Build(masterDb);
        Assert.Equal(5000, items.ShardAutoConvert[9001]);
        Assert.Equal(2000, items.ShardAutoConvert[9002]);
    }

    [Fact]
    public void MergePresets_ReusesAnIdenticalPreset_AndRenamesADifferentOneWithTheSameName()
    {
        RateProfile ours = new("boosted", [new RateTier(RarityType.SS_RARE, TierKind.COSTUME, 3), new RateTier(RarityType.RARE, TierKind.WEAPON, 97)], RarityType.SS_RARE);
        RateProfile oursTaken = ours with { Name = "boosted (1)" };
        Dictionary<string, RateProfile> existing = new() { ["standard"] = GachaTable.Standard, ["boosted"] = ours, ["boosted (1)"] = oursTaken with { Tiers = [new RateTier(RarityType.RARE, TierKind.WEAPON, 1)] } };

        static string File(string weight) => "{\"profiles\":{\"boosted\":{\"tiers\":[{\"rarity\":\"SS_RARE\",\"kind\":\"COSTUME\",\"weight\":" + weight + "},{\"rarity\":\"RARE\",\"kind\":\"WEAPON\",\"weight\":97}],\"lastSlot\":\"SS_RARE\"}},"
            + "\"banners\":[{\"gachaId\":7,\"profile\":\"boosted\"},{\"gachaId\":8}]}";

        (List<RateProfile> same, List<BannerSetup> sameBanners) = GachaSeed.MergePresets(existing, GachaSeed.Parse(File("3")), ["boosted"]);
        Assert.Empty(same);
        Assert.Same(ours, sameBanners.Single(b => b.GachaId == 7).Profile);
        Assert.Same(GachaTable.Standard, sameBanners.Single(b => b.GachaId == 8).Profile);

        (List<RateProfile> different, List<BannerSetup> renamedBanners) = GachaSeed.MergePresets(existing, GachaSeed.Parse(File("5")), ["boosted"]);
        RateProfile renamed = Assert.Single(different);
        Assert.Equal("boosted (2)", renamed.Name);
        Assert.Equal(5, renamed.Tiers[0].Weight);
        Assert.Equal("boosted (2)", renamedBanners.Single(b => b.GachaId == 7).Profile.Name);
    }

    private static DrawRequest TenGemRequest() => new() { GachaId = PremiumBannerId, GachaPricePhaseId = PremiumBannerId * 10 + 2 };

    private static GachaServiceImpl CreateService(DarkMasterMemoryDatabase masterDb, DarkUserMemoryDatabase userDb, DevModeOptions devMode, GachaTable? gachas = null, GeneralPool? generalPool = null, TimeProvider? time = null)
    {
        UserDataStore store = new(time ?? TimeProvider.System);
        store.Set(UserId, userDb);
        return GachaTestKit.Service(masterDb, store, gachas: gachas, pool: generalPool, time: time, devMode: devMode);
    }

    private static DarkMasterMemoryDatabase BannerWithOneWeapon()
    {
        DarkMasterMemoryDatabase masterDb = new();
        AddBanner(masterDb, PremiumBannerId, start: DateTimeOffset.UtcNow.AddDays(-1), end: DateTimeOffset.UtcNow.AddDays(10));
        AddWeapon(masterDb, 201, RarityType.RARE, termId: 1);
        masterDb.EntityMCatalogTerm.Add(new EntityMCatalogTerm { CatalogTermId = 1, StartDatetime = DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeMilliseconds() });
        return masterDb;
    }

    private static void AddBanner(DarkMasterMemoryDatabase masterDb, int gachaId, DateTimeOffset start, DateTimeOffset end, bool withMedal = true, DateTimeOffset? autoConvert = null)
    {
        masterDb.EntityMMomBanner.Add(new EntityMMomBanner
        {
            BannerAssetName = $"limited_{gachaId}",
            DestinationDomainId = gachaId,
            DestinationDomainType = DomainType.GACHA,
            SortOrderDesc = 1,
            StartDatetime = start.ToUnixTimeMilliseconds(),
            EndDatetime = end.ToUnixTimeMilliseconds()
        });
        if (withMedal)
            masterDb.EntityMGachaMedal.Add(new EntityMGachaMedal { GachaMedalId = 1, ShopTransitionGachaId = gachaId, ConsumableItemId = 9001, ConversionRate = 1, AutoConvertDatetime = autoConvert?.ToUnixTimeMilliseconds() ?? 0 });
    }

    private static void AddWeapon(DarkMasterMemoryDatabase masterDb, int weaponId, RarityType rarity, int termId, AttributeType attribute = AttributeType.UNKNOWN)
    {
        masterDb.EntityMWeapon.Add(new EntityMWeapon { WeaponId = weaponId, RarityType = rarity, AttributeType = attribute });
        masterDb.EntityMCatalogWeapon.Add(new EntityMCatalogWeapon { WeaponId = weaponId, CatalogTermId = termId });
    }

    /// <summary>A summonable costume of the catalog term 1 and its weapon, paired by an exchange shop item.</summary>
    private static void AddCostume(DarkMasterMemoryDatabase masterDb, int costumeId, int weaponId, int shopItemId, RarityType rarity = RarityType.SS_RARE, AttributeType attribute = AttributeType.UNKNOWN)
    {
        masterDb.EntityMCostume.Add(new EntityMCostume { CostumeId = costumeId, RarityType = rarity });
        masterDb.EntityMCatalogCostume.Add(new EntityMCatalogCostume { CostumeId = costumeId, CatalogTermId = 1 });
        masterDb.EntityMCostumeDuplicationExchangePossessionGroup.Add(new EntityMCostumeDuplicationExchangePossessionGroup { CostumeId = costumeId });
        AddWeapon(masterDb, weaponId, rarity, termId: 1, attribute);
        masterDb.EntityMShopItem.Add(new EntityMShopItem { ShopItemId = shopItemId, PriceType = PriceType.CONSUMABLE_ITEM, PriceId = 9001 });
        masterDb.EntityMShopItemContentPossession.Add(new EntityMShopItemContentPossession { ShopItemId = shopItemId, PossessionType = PossessionType.COSTUME, PossessionId = costumeId });
        masterDb.EntityMShopItemContentPossession.Add(new EntityMShopItemContentPossession { ShopItemId = shopItemId, PossessionType = PossessionType.WEAPON, PossessionId = weaponId });
    }
}
