using Grpc.Core;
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

/// <summary>Draws: payment, limits, phases, bonuses, step-ups, shards and filters of premium banners.</summary>
public partial class GachaTableTests
{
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
        await GachaTestKit.AssertDrawRefusedAsync(service, new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = tenSummon.GachaPricePhaseId, ExecCount = 3 });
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
        await GachaTestKit.AssertDrawRefusedAsync(service, new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = phase.GachaPricePhaseId });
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

        async Task<DarkUserMemoryDatabase> TryDrawRefusedWith(int slot, Action<DarkUserMemoryDatabase> give)
        {
            DarkUserMemoryDatabase userDb = new() { UserId = UserId };
            give(userDb);
            GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions(), gachas);
            await GachaTestKit.AssertDrawRefusedAsync(service, new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = PremiumBannerId * 10 + slot });
            return userDb;
        }

        async Task<(DrawResponse Response, DarkUserMemoryDatabase User)> TryDrawWith(int slot, Action<DarkUserMemoryDatabase> give)
        {
            DarkUserMemoryDatabase userDb = new() { UserId = UserId };
            give(userDb);
            GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions(), gachas);
            DrawResponse response = await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = PremiumBannerId * 10 + slot }, FakeServerCallContext.For(UserId));
            return (response, userDb);
        }

        // No gem row at all, too few gems (free and paid together), too few paid gems, too few tickets.
        DarkUserMemoryDatabase noneUser = await TryDrawRefusedWith(2, _ => { });
        Assert.Empty(noneUser.EntityIUserWeapon);

        DarkUserMemoryDatabase poorUser = await TryDrawRefusedWith(2, u => u.EntityIUserGem.Add(new EntityIUserGem { UserId = UserId, FreeGem = 1500, PaidGem = 1499 }));
        Assert.Equal((1500, 1499), (poorUser.EntityIUserGem.Single().FreeGem, poorUser.EntityIUserGem.Single().PaidGem));
        Assert.Empty(poorUser.EntitySGachaBannerState);

        await TryDrawRefusedWith(5, u => u.EntityIUserGem.Add(new EntityIUserGem { UserId = UserId, FreeGem = 3000, PaidGem = 299 }));

        DarkUserMemoryDatabase ticketUser = await TryDrawRefusedWith(4, u => u.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = 1003, Count = 0 }));
        Assert.Equal(0, ticketUser.EntityIUserConsumableItem.Single().Count);

        // Enough: free gems first, then paid.
        (DrawResponse rich, DarkUserMemoryDatabase richUser) = await TryDrawWith(2, u => u.EntityIUserGem.Add(new EntityIUserGem { UserId = UserId, FreeGem = 1500, PaidGem = 1500 }));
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

        await GachaTestKit.AssertDrawRefusedAsync(CreateService(ended, userDb, new DevModeOptions()), TenGemRequest());
        Assert.Equal(10, (await CreateService(ended, userDb, new DevModeOptions { AllBanners = true }).Draw(TenGemRequest(), FakeServerCallContext.For(UserId))).GachaResult.Count);

        DarkMasterMemoryDatabase running = BannerWithOneWeapon();
        GachaServiceImpl service = CreateService(running, userDb, new DevModeOptions());
        await GachaTestKit.AssertDrawRefusedAsync(service, new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = 999 });

        // A banner with no weapon at all: never a weapon id 0, the draw is refused and nothing is charged.
        DarkMasterMemoryDatabase empty = new();
        AddBanner(empty, PremiumBannerId, start: DateTimeOffset.UtcNow.AddDays(-1), end: DateTimeOffset.UtcNow.AddDays(1));
        int gems = userDb.EntityIUserGem.Single().FreeGem;
        await GachaTestKit.AssertDrawRefusedAsync(CreateService(empty, userDb, new DevModeOptions()), TenGemRequest());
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
        await GachaTestKit.AssertDrawRefusedAsync(service, new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = single.GachaPricePhaseId, ExecCount = 10 });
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
        async Task<HashSet<int>> DrawHandedOutIds(GachaTable gachas, GeneralPool pool)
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

        HashSet<int> general = await DrawHandedOutIds(new GachaTable([]), excluded);
        Assert.Contains(703, general);
        Assert.Contains(804, general);
        Assert.DoesNotContain(701, general);
        Assert.DoesNotContain(801, general);
        Assert.DoesNotContain(702, general);
        Assert.DoesNotContain(802, general);

        HashSet<int> ownBanner = await DrawHandedOutIds(new GachaTable([new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.COSTUME, 701, 0.5)] }]), excluded);
        Assert.Contains(701, ownBanner);
        Assert.Contains(801, ownBanner);
        Assert.DoesNotContain(702, ownBanner);
        Assert.DoesNotContain(802, ownBanner);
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
        await GachaTestKit.AssertDrawRefusedAsync(service, request);
        GachaPricePhase used = Assert.Single((await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Single().GachaPricePhase);
        Assert.Equal((1, false), (used.UserExecCount, used.IsEnabled));

        // The next game day (they turn over at 08:00 UTC) the count is back to zero.
        time.Advance(TimeSpan.FromHours(25));
        GachaPricePhase fresh = Assert.Single((await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Single().GachaPricePhase);
        Assert.Equal((0, true), (fresh.UserExecCount, fresh.IsEnabled));
        Assert.Equal(10, (await service.Draw(request, FakeServerCallContext.For(UserId))).GachaResult.Count);
        await GachaTestKit.AssertDrawRefusedAsync(service, request);
    }

    [Fact]
    public async Task Draw_ALimitCountsEveryExecutionOfOneDraw_AndADrawThatWouldPassItIsRefusedWithoutCharging()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Phases = [new(4, PhaseKind.MULTI, PriceType.CONSUMABLE_ITEM, PhasePresets.PremiumTicketX10Id, 1, 1, 10, LimitScope.TOTAL, 3, true)] }]);
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = PhasePresets.PremiumTicketX10Id, Count = 10 });
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions(), gachas);
        DrawRequest DrawRequestFor(int executions) => new() { GachaId = PremiumBannerId, GachaPricePhaseId = PremiumBannerId * 10 + 4, ExecCount = executions };
        int TicketsHeld() => userDb.EntityIUserConsumableItem.Single(c => c.ConsumableItemId == PhasePresets.PremiumTicketX10Id).Count;

        Assert.Equal(20, (await service.Draw(DrawRequestFor(2), FakeServerCallContext.For(UserId))).GachaResult.Count);
        Assert.Equal(8, TicketsHeld());

        // 2 used + 2 asked passes the limit of 3: refused, nothing charged; 1 more still fits.
        await GachaTestKit.AssertDrawRefusedAsync(service, DrawRequestFor(2));
        Assert.Equal(8, TicketsHeld());
        Assert.Equal(10, (await service.Draw(DrawRequestFor(1), FakeServerCallContext.For(UserId))).GachaResult.Count);
        Assert.Equal(7, TicketsHeld());
        await GachaTestKit.AssertDrawRefusedAsync(service, DrawRequestFor(1));
    }

    [Fact]
    public async Task Draw_ADailyLimitTurnsOverAt0800Utc_NotAtMidnight()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Phases = [new(2, PhaseKind.MULTI, PriceType.GEM, 0, 0, 0, 10, LimitScope.PER_DAY, 1, true)] }]);
        FakeTimeProvider time = new(new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.Date, TimeSpan.Zero).AddHours(7).AddMinutes(59));
        GachaServiceImpl service = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions(), gachas, time: time);
        DrawRequest request = new() { GachaId = PremiumBannerId, GachaPricePhaseId = PremiumBannerId * 10 + 2 };
        async Task<int> DrawAndCountResults()
        {
            try
            {
                return (await service.Draw(request, FakeServerCallContext.For(UserId))).GachaResult.Count;
            }
            catch (RpcException)
            {
                return 0;
            }
        }

        Assert.Equal(10, await DrawAndCountResults());      // 07:59
        Assert.Equal(0, await DrawAndCountResults());
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(10, await DrawAndCountResults());      // 08:00: a new game day
        time.Advance(TimeSpan.FromHours(16));
        Assert.Equal(0, await DrawAndCountResults());       // midnight: still the same game day
        time.Advance(TimeSpan.FromHours(8) - TimeSpan.FromMinutes(1));
        Assert.Equal(0, await DrawAndCountResults());       // 07:59 the next day
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(10, await DrawAndCountResults());      // 08:00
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
        await GachaTestKit.AssertDrawRefusedAsync(service, new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = free.GachaPricePhaseId });

        // Using the free one doesn't use up the paid 10x, and paying doesn't give the free one back.
        Assert.Equal(10, (await service.Draw(new DrawRequest { GachaId = PremiumBannerId, GachaPricePhaseId = paid.GachaPricePhaseId }, FakeServerCallContext.For(UserId))).GachaResult.Count);
        Assert.Equal(1000, userDb.EntityIUserGem.Single().FreeGem);
        List<GachaPricePhase> after = [.. (await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).Gacha.Single().GachaPricePhase];
        Assert.False(after.Single(p => p.GachaPricePhaseId == free.GachaPricePhaseId).IsEnabled);
        Assert.Equal(paid.GachaPricePhaseId, after[1].GachaPricePhaseId);  // the used free 10x gives way to the paid one on the client's second button
        Assert.True(after.Single(p => p.GachaPricePhaseId == paid.GachaPricePhaseId).IsEnabled);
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

        async Task<int> FirstDrawnCostume(GachaTable table, params int[] owned)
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
            Assert.Equal(703, await FirstDrawnCostume(gachas, 701, 702));
            Assert.Equal(701, await FirstDrawnCostume(gachas, 702, 703));
            Assert.NotEqual(702, await FirstDrawnCostume(withFeatured, 702));
        }

        HashSet<int> whenOwningAll = [];
        for (int trial = 0; trial < 60; trial++)
            whenOwningAll.Add(await FirstDrawnCostume(gachas, 701, 702, 703));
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
        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.COSTUME, 701, 0.5)], Guarantee = new SlotGuarantee(RarityType.SS_RARE, TierKind.COSTUME, GuaranteeSource.FEATURED), BoostOtherSlots = false }]);
        GachaServiceImpl service = CreateService(masterDb, new DarkUserMemoryDatabase { UserId = UserId }, new DevModeOptions { FreeGacha = true }, gachas, new GeneralPool([701, 702], []));

        for (int round = 0; round < 100; round++)
        {
            DrawResponse response = await service.Draw(TenGemRequest(), FakeServerCallContext.For(UserId));
            Assert.Equal(701, response.GachaResult[^1].GachaItem.PossessionId);
            Assert.DoesNotContain(response.GachaResult.Take(9), r => r.GachaItem.PossessionId is 701 or 702);
        }
    }

    [Fact]
    public async Task Draw_AStepUpFromTheSeed_PlaysItsStepsInOrderWithTheirOwnBonusAndGuaranteeAndStartsOver()
    {
        DarkMasterMemoryDatabase masterDb = BannerWithOneWeapon();
        AddCostume(masterDb, 701, 801, shopItemId: 1);
        AddCostume(masterDb, 702, 802, shopItemId: 2);

        // Step 1 is a plain 10x with a bonus; step 2 guarantees a featured costume.
        PhaseSetup[] steps =
        [
            new(1, PhaseKind.MULTI, PriceType.PAID_GEM, 0, 1500, 3000, 10, LastSlot: true, Bonus: [new(PossessionType.MATERIAL, 311003, 3)]),
            new(2, PhaseKind.MULTI, PriceType.PAID_GEM, 0, 3000, 3000, 10, LastSlot: true, Guarantee: new SlotGuarantee(RarityType.SS_RARE, TierKind.COSTUME, GuaranteeSource.FEATURED))
        ];
        const int stepUpId = 501001;
        GachaTable gachas = new(
            [new BannerSetup { GachaId = stepUpId, StepUp = true, Listing = new BannerListing("step_up_501001"), Featured = [new(PossessionType.COSTUME, 701, 0.5, 1)], BoostOtherSlots = false, Phases = steps }]);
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
        DrawRequest StepRequest(int slot) => new() { GachaId = stepUpId + slot - 1, GachaPricePhaseId = stepUpId * 10 + slot };
        await GachaTestKit.AssertDrawRefusedAsync(service, StepRequest(2));

        for (int round = 1; round <= 30; round++)
        {
            DrawResponse first = await service.Draw(StepRequest(1), FakeServerCallContext.For(UserId));
            Assert.Equal(10, first.GachaResult.Count);
            Assert.Equal((311003, 3), (Assert.Single(first.GachaBonus).PossessionId, first.GachaBonus[0].Count));
            Assert.Equal(2, first.NextGacha.GachaModeStepupComposition.CurrentStepNumber);
            Assert.Equal(stepUpId + 1, first.NextGacha.GachaId);
            Assert.True(Assert.Single(first.NextGacha.GachaPricePhase).IsEnabled);

            DrawResponse second = await service.Draw(StepRequest(2), FakeServerCallContext.For(UserId));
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
        DrawRequest StepRequest(int slot) => new() { GachaId = stepUpId + slot - 1, GachaPricePhaseId = stepUpId * 10 + slot };

        // A step is one 10-pull: repeating it (here the free step 2, after step 1) is refused and the step doesn't move.
        Assert.Equal(10, (await service.Draw(StepRequest(1), FakeServerCallContext.For(UserId))).GachaResult.Count);
        DrawRequest repeatedFreeStep = StepRequest(2);
        repeatedFreeStep.ExecCount = 5;
        await GachaTestKit.AssertDrawRefusedAsync(service, repeatedFreeStep);
        Assert.Equal(2, userDb.EntitySGachaBannerState.Single().StepNumber);
        Assert.Equal(10, (await service.Draw(StepRequest(2), FakeServerCallContext.For(UserId))).GachaResult.Count);

        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(10, (await service.Draw(StepRequest(i % 2 + 1), FakeServerCallContext.For(UserId))).GachaResult.Count);
        }

        await GachaTestKit.AssertDrawRefusedAsync(service, StepRequest(1));

        GetGachaListResponse list = await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId));
        List<Gacha> listed = [.. list.Gacha.Where(g => g.GachaModeType == (int)GachaModeType.STEPUP)];
        Assert.All(listed.SelectMany(g => g.GachaPricePhase), p => Assert.False(p.IsEnabled));
        Assert.All(listed, g => Assert.Equal(2, g.GachaModeStepupComposition.CurrentLoopCount));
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

        GachaTable gachas = new([new BannerSetup { GachaId = PremiumBannerId, Featured = [new(PossessionType.COSTUME, 701, 1)], Guarantee = new SlotGuarantee(RarityType.SS_RARE, TierKind.COSTUME, GuaranteeSource.FEATURED), BoostOtherSlots = false, AwakeningGrant = 5 }]);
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

        async Task<ConvertedGachaMedal> ConvertedMedalsAfterListing() => (await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).ConvertedGachaMedal;
        int CountHeld(int id) => userDb.EntityIUserConsumableItem.SingleOrDefault(c => c.ConsumableItemId == id)?.Count ?? 0;

        // The banner ended, but the shard's own date hasn't come yet.
        time.SetUtcNow(convertAt.AddMinutes(-1));
        Assert.Empty((await ConvertedMedalsAfterListing()).ConvertedMedalPossession);
        Assert.Equal(30, CountHeld(9001));

        time.SetUtcNow(convertAt);
        ConvertedGachaMedal converted = await ConvertedMedalsAfterListing();
        Assert.Equal((9001, 30), (converted.ConvertedMedalPossession.Single().ConsumableItemId, converted.ConvertedMedalPossession.Single().Count));
        Assert.Equal((GachaServiceImpl.BookmarkConsumableItemId, 30), (converted.ObtainPossession.ConsumableItemId, converted.ObtainPossession.Count));
        Assert.Equal((0, 30), (CountHeld(9001), CountHeld(GachaServiceImpl.BookmarkConsumableItemId)));

        // Converting again finds nothing.
        ConvertedGachaMedal again = await ConvertedMedalsAfterListing();
        Assert.Empty(again.ConvertedMedalPossession);
        Assert.Equal(0, again.ObtainPossession.Count);
        Assert.Equal(30, CountHeld(GachaServiceImpl.BookmarkConsumableItemId));
    }

    [Fact]
    public async Task Shards_OfABannerNotInTheList_StillConvert()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DarkMasterMemoryDatabase masterDb = new();
        masterDb.EntityMGachaMedal.Add(new EntityMGachaMedal { GachaMedalId = 77, ConsumableItemId = 9077, AutoConvertDatetime = now.AddDays(-1).ToUnixTimeMilliseconds(), ConversionRate = 1 });

        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = 9077, Count = 12 });
        GachaServiceImpl service = CreateService(masterDb, userDb, new DevModeOptions(), new GachaTable([]), time: new FakeTimeProvider(now));

        ConvertedGachaMedal converted = (await service.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId))).ConvertedGachaMedal;

        Assert.Equal((9077, 12), (converted.ConvertedMedalPossession.Single().ConsumableItemId, converted.ConvertedMedalPossession.Single().Count));
        Assert.Equal(12, converted.ObtainPossession.Count);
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
}
