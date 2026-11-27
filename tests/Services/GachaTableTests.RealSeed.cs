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

/// <summary>The real seed (Data/Custom/Gachas.json) against the real master data: checks that hold for every banner, and a few listing cases.</summary>
public partial class GachaTableTests
{
    [Fact]
    public void RealSeed_HasNoValidationErrors()
    {
        GachaTable table = GachaSeed.LoadSeedFile(GachaSeed.DefaultPath);
        SummonItems items = SummonItems.Build(MasterDb);
        GeneralPoolRules pool = GachaTestKit.SeededPool().Current;
        CostumeWeaponPairs.Snapshot pairs = GachaTestKit.SeededPairs().Current;

        // The whole catalog's checks: every banner (its steps with their own presets), and the summon ids against the box summons.
        BoxSummonTable boxes = BoxSummonTable.Load(BoxSummonTable.DefaultPath);
        List<GachaProblem> errors = [.. GachaCatalog.Build(items, boxes, table, pool, pairs).Problems.Where(p => p.IsError)];

        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
        // The weekly summons' duplicate rank odds (a new field) survive the seed.
        Assert.Equal([2, 2, 2, 2, 1], table.FindSetup(10001)!.DuplicateRankWeights);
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
        BannerSetup setup = GachaSeed.LoadSeedFile(GachaSeed.DefaultPath).SetupOf(45);
        BannerPools pools = GachaCatalog.BuildPools(items, setup, items.BannerStart[45], GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        TierPool weapons = pools.PoolForTier(new TierKey(RarityType.SS_RARE, TierKind.WEAPON));
        Assert.Equal(33, weapons.Rest.Count + weapons.Featured.Count);
    }

    [Fact]
    public void RealSeed_PairsEveryPlayableCostumeWithOneWeaponAtMost_AndTheGeneralPoolPageUsesTheSamePairs()
    {
        CostumeWeaponPairs pairs = GachaTestKit.SeededPairs();
        Assert.Equal(pairs.Current.CostumeToWeapon.Count, pairs.Current.WeaponToCostume.Count);   // no weapon shared by two costumes
        Assert.All(pairs.Current.CostumeToWeapon, p => Assert.Contains(p.Value, MasterDb.EntityMWeapon.Select(w => w.WeaponId)));

        GeneralPoolCatalog catalog = new(new GameText(Options.Create(new ServerOptions()), NullLogger<GameText>.Instance), pairs);
        List<GeneralPoolItem> listed = catalog.BuildItems(MasterDb);
        Assert.DoesNotContain(listed, i => i.Type == PossessionType.WEAPON && pairs.Current.IsPaired(i.Id));
        Assert.All(listed.Where(i => i.Type == PossessionType.COSTUME && pairs.Current.WeaponOf(i.Id) > 0), i => Assert.NotNull(i.PairedWeaponName));
    }

    [Fact]
    public void RealSeed_OnlyNamesItemsTheGeneralPoolScreenListsAndSwitchesTheFreebiesOff()
    {
        GeneralPoolCatalog catalog = new(new GameText(Options.Create(new ServerOptions()), NullLogger<GameText>.Instance), GachaTestKit.SeededPairs());
        HashSet<(PossessionType, int)> listed = [.. catalog.BuildItems(MasterDb).Select(i => (i.Type, i.Id))];
        GeneralPoolRules pool = GachaTestKit.SeededPool().Current;

        Assert.All(pool.OffCostumes, id => Assert.Contains((PossessionType.COSTUME, id), listed));
        Assert.All(pool.OffWeapons, id => Assert.Contains((PossessionType.WEAPON, id), listed));
        Assert.True(pool.IsWeaponOff(340031));    // Blackbird Dagger, an event shop freebie
        Assert.True(pool.IsWeaponOff(320021));    // Faith, a mission reward
        Assert.True(pool.IsCostumeOff(31013));    // Celebratory Soldier, a freebie without an emblem
        Assert.False(pool.IsWeaponOff(340061));   // Virtuous Dignity stays in
    }

    [Fact]
    public void RealSeed_TheSummonListIsTheRecordsAlone_EachOnce_AndMamasPromotionsAddNoBanner()
    {
        GachaTable table = GachaSeed.LoadSeedFile(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        // One entry per enabled record: a banner master data promotes twice (49, 58...) is listed once, and a promoted id we
        // never recorded (54, the step_up_500001 art...) is not listed at all.
        List<GachaEntry> listed = [.. catalog.Entries.Where(e => e.BoxSummon == null)];
        Assert.Equal(listed.Count, listed.Select(e => e.GachaId).Distinct().Count());
        Assert.Equal(table.All.Where(b => b.Enabled && b.Listing != null).Select(b => b.GachaId).Order(), listed.Select(e => e.GachaId).Order());
        Assert.Single(listed, e => e.GachaId == 58);
        Assert.DoesNotContain(listed, e => e.GachaId == 54 || e.BannerAssetName == "step_up_500001");

        // Black Friday Multi-Step is recorded under the summon id master data promotes it with (9000016), with its own steps.
        GachaEntry entry = catalog.FindEntry(9000016)!;
        Assert.Equal(GachaModeType.STEPUP, entry.ModeType);
        Assert.Equal("step_up_501001", entry.BannerAssetName);
        Assert.Equal(5, entry.MaxStepNumber);
        Assert.Equal([1500, 2000, 3000, 3000, 3000], entry.PricePhases.Select(p => p.Price));
        Assert.All(entry.PricePhases, p => Assert.Equal(PriceType.PAID_GEM, p.PriceType));
        Assert.Equal([1, 2, 3, 0, 1], entry.PricePhases.Select(p => p.Bonus.Count));

        // Only step 4 holds its last slot to a 4-star costume, and it is one of the three featured.
        Assert.Equal([RarityType.S_RARE, RarityType.S_RARE, RarityType.S_RARE, RarityType.SS_RARE, RarityType.S_RARE], entry.PricePhases.Select(p => (RarityType)p.FixedRarityMin));
        Assert.Equal(3, table.FindSetup(9000016)!.Featured.Count);
    }

    [Fact]
    public void RealSeed_TheRatesOfAStepAreThatStepsOwn_LikeItsDraw()
    {
        GachaTable table = GachaSeed.LoadSeedFile(GachaSeed.DefaultPath);
        GachaCatalog catalog = GachaCatalog.Build(SummonItems.Build(MasterDb), BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);
        GachaEntry blackFriday = catalog.FindEntry(9000016)!;
        HashSet<int> featured = [.. table.FindSetup(9000016)!.Featured.Where(f => f.PossessionType == PossessionType.COSTUME).Select(f => f.PossessionId)];

        // Step 4 holds its last slot to one of the three featured costumes: they share the whole slot, nothing else can come up.
        (_, List<GachaCatalog.ItemRate> step4) = catalog.BannerRates(9000016, blackFriday.PricePhases[3]);
        Assert.Equal(1.0, step4.Sum(r => r.LastSlot), 9);
        Assert.Equal(featured.Order(), step4.Where(r => r.LastSlot > 0).Select(r => r.PossessionId).Order());

        // Step 1 holds its last slot to 3-star or better from the whole pool, as the banner-wide rates did.
        (List<GachaCatalog.TierRate> step1Tiers, List<GachaCatalog.ItemRate> step1) = catalog.BannerRates(9000016, blackFriday.PricePhases[0]);
        Assert.Equal(1.0, step1.Sum(r => r.LastSlot), 9);
        Assert.Equal(0, step1Tiers.Where(t => t.Tier.Rarity < RarityType.S_RARE).Sum(t => t.LastSlot), 9);
        Assert.Contains(step1, r => r.LastSlot > 0 && !featured.Contains(r.PossessionId));
    }

    [Fact]
    public void RealSeed_BannersWithoutAMasterBannerRowAreListedFromTheirOwnListing()
    {
        GachaTable table = GachaSeed.LoadSeedFile(GachaSeed.DefaultPath);
        SummonItems items = SummonItems.Build(MasterDb);
        GachaCatalog catalog = GachaCatalog.Build(items, BoxSummonTable.Empty, table, GachaTestKit.SeededPool().Current, GachaTestKit.SeededPairs().Current);

        // Every banner with a listing is shown with its own banner image and dates (open where it has none), master banner row or not.
        foreach (BannerSetup banner in table.All.Where(b => b.Listing != null))
        {
            GachaEntry entry = catalog.FindEntry(banner.GachaId)!;
            Assert.Equal(banner.Listing!.Asset, entry.BannerAssetName);
            Assert.Equal(banner.Listing.Start == 0 ? BannerListing.OpenStart : banner.Listing.Start, entry.StartDatetime);
            Assert.Equal(banner.Listing.End == 0 ? BannerListing.OpenEnd : banner.Listing.End, entry.EndDatetime);
        }

        // The selective weapons banner features far more than the summon screen is sent (at most MaxSlides), and the check warns about it.
        Assert.True(catalog.SlidesFor(60003).Count > GachaCatalog.MaxSlides);
        Assert.Contains(catalog.Problems, p => p.GachaId == 60003 && !p.IsError && p.Message.Contains("shows the first 20"));
    }
}
