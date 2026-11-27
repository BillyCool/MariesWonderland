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

/// <summary>The summon list: dates, slides, badges, cooldown and ticket-only banners.</summary>
public partial class GachaTableTests
{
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
        async Task<List<int>> ListedGachaIds() => [.. (await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Select(g => g.GachaId)];

        // No ticket: the ticket-only banner isn't listed.
        Assert.Equal([daily, plain], await ListedGachaIds());

        // The daily used up: it drops below the banner that can still be drawn.
        await service.Draw(new DrawRequest { GachaId = daily, GachaPricePhaseId = daily * 10 + 1 }, FakeServerCallContext.For(UserId));
        Assert.Equal([plain, daily], await ListedGachaIds());

        // A ticket brings the ticket-only banner back, ahead of the one on cooldown; with the ticket used up it goes again.
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = 9100, Count = 1 });
        Assert.Equal([plain, ticketOnly, daily], await ListedGachaIds());
        userDb.EntityIUserConsumableItem.Single(c => c.ConsumableItemId == 9100).Count = 0;
        Assert.Equal([plain, daily], await ListedGachaIds());
    }
}
