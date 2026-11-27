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

/// <summary>Rate profiles: the regular odds, the held last slot, and the rates of a banner adding up.</summary>
public partial class GachaTableTests
{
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
        RateTier tier = GachaTable.Standard.RollTier(unit);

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
        RateTier tier = GachaTable.Standard.RollTier(unit, RarityType.S_RARE);

        Assert.Equal((rarity, kind), (tier.Rarity, tier.Kind));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(0.999)]
    public void LastSlotHeldToAKind_AlwaysGivesThatKindAtTheMinimumRarityOrHigher(double unit)
    {
        GachaTable table = GachaSeed.ParseSeedJson("""{ "profiles": { "sure": { "tiers": [ { "rarity": "SS_RARE", "kind": "COSTUME", "weight": 2 }, { "rarity": "SS_RARE", "kind": "WEAPON", "weight": 3 }, { "rarity": "RARE", "kind": "WEAPON", "weight": 95 } ] } }, "banners": [ { "gachaId": 7, "profile": "sure", "guarantee": { "rarity": "SS_RARE", "kind": "COSTUME" } } ] }""");

        RateProfile profile = table.FindSetup(7)!.Profile;
        RateTier tier = profile.RollTier(unit, RarityType.SS_RARE, table.FindSetup(7)!.Guarantee.Kind);

        Assert.Equal((RarityType.SS_RARE, TierKind.COSTUME), (tier.Rarity, tier.Kind));
    }

    [Fact]
    public void Rates_AddUpToTheWholeSummon()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddWeapon(masterDb, 202, RarityType.S_RARE, termId: 1);
        AddWeapon(masterDb, 203, RarityType.SS_RARE, termId: 1);
        AddCostume(masterDb, 701, 801, shopItemId: 1);
        AddCostume(masterDb, 711, 811, shopItemId: 2, RarityType.S_RARE);
        GachaCatalog catalog = GachaTestKit.CreateCatalogs(masterDb, new GachaTable([new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.COSTUME, 701, 0.5)] }])).GetCatalog(masterDb, BoxSummonTable.Empty);

        (List<GachaCatalog.TierRate> tiers, List<GachaCatalog.ItemRate> rates) = catalog.BannerRates(PremiumBannerId);

        Assert.Equal(1.0, rates.Sum(r => r.PerSummon), 9);
        Assert.Equal(1.0, rates.Sum(r => r.LastSlot), 9);
        Assert.Equal(0.02, rates.Single(r => r.PossessionId == 701).PerSummon, 9);   // the whole 2% tier: the only 4-star costume
        Assert.Equal(5, tiers.Count);
    }
}
