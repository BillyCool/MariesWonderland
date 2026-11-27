using Google.Protobuf.WellKnownTypes;
using MariesWonderland.Configuration;
using MariesWonderland.Data;
using MariesWonderland.Missions;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Gacha;
using MariesWonderland.Summons;
using MariesWonderland.Tests.Infrastructure;
using Microsoft.Extensions.Options;
using GachaServiceImpl = MariesWonderland.Services.GachaService;

namespace MariesWonderland.Tests.Services;

public class GachaServiceTests
{
    private const long UserId = 1L;
    private const int StepUpBannerId = 562001;
    private const int PremiumBannerId = 1001;
    private const int ChapterBannerId = 200005;
    private const int MedalConsumableItemId = 9001;

    [Fact]
    public async Task GetGachaList_FiltersCatalogAndReflectsSavedStepUpState()
    {
        DarkMasterMemoryDatabase masterDb = new();
        AddMedal(masterDb, PremiumBannerId, gachaMedalId: 301);
        AddMedal(masterDb, StepUpBannerId, gachaMedalId: 302);

        AddBanner(masterDb, "limited_banner", PremiumBannerId, sortOrder: 20);
        AddBanner(masterDb, "step_up_first", StepUpBannerId, sortOrder: 10);
        AddBanner(masterDb, "common_chapter_5", ChapterBannerId, sortOrder: 30);
        AddBanner(masterDb, "premium_missing_medal", 1111, sortOrder: 40, daysBack: 2);
        AddBanner(masterDb, "shop_banner", 2222, sortOrder: 50, domainType: DomainType.SHOP);

        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntitySGachaBannerState.Add(new EntitySGachaBannerState
        {
            UserId = UserId,
            GachaId = StepUpBannerId,
            StepNumber = 2,
            LoopCount = 3
        });

        GachaServiceImpl service = CreateService(masterDb, userDb);

        GetGachaListResponse response = await service.GetGachaList(
            new GetGachaListRequest(),
            FakeServerCallContext.For(UserId));

        // A shard is optional: the banner without a medal row is listed too, and so is the common_ banner that isn't a box summon.
        // A step-up is listed as one Gacha per step (the first step's id plus the step), the way the client builds it.
        Assert.Equal(5, response.Gacha.Count);
        Gacha noMedal = Assert.Single(response.Gacha, gacha => gacha.GachaId == 1111);
        Assert.Equal(0, noMedal.GachaMedalId);

        List<Gacha> steps = [.. response.Gacha.Where(gacha => gacha.GachaModeType == (int)GachaModeType.STEPUP)];
        Assert.Equal([StepUpBannerId, StepUpBannerId + 1], steps.Select(gacha => gacha.GachaId));
        Assert.Equal([1, 2], steps.Select(gacha => gacha.GachaModeStepupComposition.StepNumber));
        Assert.Equal([StepUpBannerId * 10 + 1, StepUpBannerId * 10 + 2], steps.Select(gacha => Assert.Single(gacha.GachaPricePhase).GachaPricePhaseId));
        Assert.Equal([false, true], steps.Select(gacha => gacha.GachaPricePhase[0].IsEnabled));

        GachaModeStepupComposition stepUpMode = steps[1].GachaModeStepupComposition;
        Assert.Equal(StepUpBannerId, stepUpMode.GachaStepGroupId);
        Assert.Equal(2, stepUpMode.CurrentStepNumber);
        Assert.Equal(4, stepUpMode.CurrentLoopCount);

        Gacha premium = Assert.Single(response.Gacha, gacha => gacha.GachaId == PremiumBannerId);
        Assert.Equal((int)GachaDecorationType.FESTIVAL, premium.GachaDecorationType);
        Assert.Equal(4, premium.GachaPricePhase.Count);

        Assert.DoesNotContain(response.Gacha, gacha => gacha.GachaId == 2222);
    }

    [Fact]
    public async Task GetGachaList_WithFreeGacha_PricesEveryPhaseAtZero()
    {
        DarkMasterMemoryDatabase masterDb = new();
        AddMedal(masterDb, PremiumBannerId, gachaMedalId: 301);
        AddMedal(masterDb, StepUpBannerId, gachaMedalId: 302);
        AddBanner(masterDb, "limited_banner", PremiumBannerId, sortOrder: 20);
        AddBanner(masterDb, "step_up_first", StepUpBannerId, sortOrder: 10);

        GachaServiceImpl paid = CreateService(masterDb, CreateUserDb());
        GachaServiceImpl free = CreateService(masterDb, CreateUserDb(), devMode: new DevModeOptions { FreeGacha = true });

        GetGachaListResponse paidList = await paid.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId));
        GetGachaListResponse freeList = await free.GetGachaList(new GetGachaListRequest(), FakeServerCallContext.For(UserId));

        Assert.Contains(paidList.Gacha.SelectMany(g => g.GachaPricePhase), phase => phase.Price > 0);
        Assert.Equal(paidList.Gacha.Sum(g => g.GachaPricePhase.Count), freeList.Gacha.Sum(g => g.GachaPricePhase.Count));
        Assert.All(freeList.Gacha.SelectMany(g => g.GachaPricePhase), phase => Assert.Equal((0, 0), (phase.Price, phase.RegularPrice)));
    }

    [Fact]
    public async Task Draw_StepUpBanner_ConsumesPaidGemsAndLoopsAfterFinalStep()
    {
        DarkMasterMemoryDatabase masterDb = new();
        AddMedal(masterDb, StepUpBannerId, gachaMedalId: 401);
        AddBanner(masterDb, "step_up_first", StepUpBannerId, sortOrder: 10);

        AddWeaponPoolItem(masterDb, 201, RarityType.RARE);
        AddWeaponPoolItem(masterDb, 202, RarityType.S_RARE);
        AddWeaponPoolItem(masterDb, 203, RarityType.SS_RARE);

        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserGem.Add(new EntityIUserGem
        {
            UserId = UserId,
            PaidGem = 5000,
            FreeGem = 100
        });

        GachaServiceImpl service = CreateService(masterDb, userDb);

        DrawResponse firstResponse = await service.Draw(
            new DrawRequest
            {
                GachaId = StepUpBannerId,
                GachaPricePhaseId = StepUpBannerId * 10 + 1
            },
            FakeServerCallContext.For(UserId));

        Assert.Equal(10, firstResponse.GachaResult.Count);
        Assert.Equal(10, userDb.EntityIUserWeapon.Count);
        Assert.Equal(3000, Assert.Single(userDb.EntityIUserGem).PaidGem);
        Assert.Equal(100, Assert.Single(userDb.EntityIUserGem).FreeGem);
        Assert.Equal(10, Assert.Single(userDb.EntityIUserConsumableItem, item => item.ConsumableItemId == MedalConsumableItemId).Count);

        EntitySGachaBannerState bannerState = Assert.Single(userDb.EntitySGachaBannerState);
        Assert.Equal(StepUpBannerId, bannerState.GachaId);
        Assert.Equal(2, bannerState.StepNumber);
        Assert.Equal(0, bannerState.LoopCount);
        Assert.Equal(10, bannerState.DrawCount);

        Assert.All(firstResponse.GachaResult, result =>
        {
            Assert.Equal((int)PossessionType.WEAPON, result.GachaItem.PossessionType);
            Assert.True(new[] { 201, 202, 203 }.Contains(result.GachaItem.PossessionId));
            Assert.Equal(MedalConsumableItemId, result.MedalBonus.PossessionId);
        });

        GachaModeStepupComposition firstNextMode = firstResponse.NextGacha.GachaModeStepupComposition;
        Assert.Equal(2, firstNextMode.CurrentStepNumber);
        Assert.True(firstResponse.NextGacha.GachaPricePhase.Single(phase => phase.GachaPricePhaseId == StepUpBannerId * 10 + 2).IsEnabled);

        DrawResponse secondResponse = await service.Draw(
            new DrawRequest
            {
                GachaId = StepUpBannerId,
                GachaPricePhaseId = StepUpBannerId * 10 + 2
            },
            FakeServerCallContext.For(UserId));

        Assert.Equal(20, userDb.EntityIUserWeapon.Count);
        Assert.Equal(3000, Assert.Single(userDb.EntityIUserGem).PaidGem);
        Assert.Equal(20, Assert.Single(userDb.EntityIUserConsumableItem, item => item.ConsumableItemId == MedalConsumableItemId).Count);
        Assert.Equal(1, bannerState.StepNumber);
        Assert.Equal(1, bannerState.LoopCount);
        Assert.Equal(20, bannerState.DrawCount);

        GachaModeStepupComposition secondNextMode = secondResponse.NextGacha.GachaModeStepupComposition;
        Assert.Equal(1, secondNextMode.CurrentStepNumber);
    }

    [Fact]
    public async Task GetGacha_AnswersUnderTheIdAskedFor_AndAStepIdWithThatStep()
    {
        DarkMasterMemoryDatabase masterDb = new();
        AddBanner(masterDb, "limited_banner", PremiumBannerId, sortOrder: 20);
        AddBanner(masterDb, "step_up_first", StepUpBannerId, sortOrder: 10);
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntitySGachaBannerState.Add(new EntitySGachaBannerState { UserId = UserId, GachaId = StepUpBannerId, StepNumber = 1 });

        // The user is on step 1; the client asks for step 2's id (and a plain banner, and an id that doesn't exist).
        GetGachaRequest request = new();
        request.GachaId.AddRange([StepUpBannerId + 1, PremiumBannerId, 4444]);
        GetGachaResponse response = await CreateService(masterDb, userDb).GetGacha(request, FakeServerCallContext.For(UserId));

        Assert.Equal([PremiumBannerId, StepUpBannerId + 1], response.Gacha.Keys.Order());
        Gacha step2 = response.Gacha[StepUpBannerId + 1];
        Assert.Equal(StepUpBannerId + 1, step2.GachaId);
        Assert.Equal(2, step2.GachaModeStepupComposition.StepNumber);
        Assert.Equal(StepUpBannerId * 10 + 2, Assert.Single(step2.GachaPricePhase).GachaPricePhaseId);
        Assert.Equal(PremiumBannerId, response.Gacha[PremiumBannerId].GachaId);
    }

    [Fact]
    public async Task Draw_StepUpBanner_RefusesAStepThatIsNotTheCurrentOne()
    {
        DarkMasterMemoryDatabase masterDb = new();
        AddBanner(masterDb, "step_up_first", StepUpBannerId, sortOrder: 10);
        AddWeaponPoolItem(masterDb, 201, RarityType.RARE);
        AddWeaponPoolItem(masterDb, 203, RarityType.SS_RARE);

        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserGem.Add(new EntityIUserGem { UserId = UserId, PaidGem = 5000 });
        GachaServiceImpl service = CreateService(masterDb, userDb);

        // Step 2 is free: it can't be run before step 1, nor twice.
        DrawRequest step2 = new() { GachaId = StepUpBannerId, GachaPricePhaseId = StepUpBannerId * 10 + 2 };
        Assert.Empty((await service.Draw(step2, FakeServerCallContext.For(UserId))).GachaResult);
        Assert.Empty(userDb.EntityIUserWeapon);

        await service.Draw(new DrawRequest { GachaId = StepUpBannerId, GachaPricePhaseId = StepUpBannerId * 10 + 1 }, FakeServerCallContext.For(UserId));
        Assert.Equal(10, (await service.Draw(step2, FakeServerCallContext.For(UserId))).GachaResult.Count);
        Assert.Empty((await service.Draw(step2, FakeServerCallContext.For(UserId))).GachaResult);   // back at step 1 after the last step
    }

    [Fact]
    public async Task RewardDraw_ResetsExpiredDailyStateAndStopsAtConfiguredLimit()
    {
        DarkMasterMemoryDatabase masterDb = new();

        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserGem.Add(new EntityIUserGem { UserId = UserId, FreeGem = 5 });
        userDb.EntitySGachaRewardState.Add(new EntitySGachaRewardState
        {
            UserId = UserId,
            LastRewardDrawDate = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeMilliseconds(),
            TodaysCurrentDrawCount = 3,
            DailyMaxCount = 3,
            RewardAvailable = false
        });

        GachaServiceImpl service = CreateService(
            masterDb,
            userDb,
            new GameConfig
            {
                RewardGachaDailyMaxCount = 1
            });

        GetRewardGachaResponse availabilityResponse = await service.GetRewardGacha(
            new Empty(),
            FakeServerCallContext.For(UserId));

        Assert.True(availabilityResponse.Available);
        Assert.Equal(0, availabilityResponse.TodaysCurrentDrawCount);
        Assert.Equal(1, availabilityResponse.DailyMaxCount);

        RewardDrawResponse firstDraw = await service.RewardDraw(
            new RewardDrawRequest(),
            FakeServerCallContext.For(UserId));

        RewardGachaItem reward = Assert.Single(firstDraw.RewardGachaResult);
        Assert.Equal((int)PossessionType.FREE_GEM, reward.PossessionType);
        int[] rouletteAmounts = [10, 30, 50, 100, 3000];
        Assert.Contains(reward.Count, rouletteAmounts);
        Assert.Equal(5 + reward.Count, userDb.EntityIUserGem[0].FreeGem);

        EntitySGachaRewardState rewardState = Assert.Single(userDb.EntitySGachaRewardState);
        Assert.Equal(1, rewardState.TodaysCurrentDrawCount);
        Assert.Equal(1, rewardState.DailyMaxCount);
        Assert.False(rewardState.RewardAvailable);

        GetRewardGachaResponse exhaustedAvailability = await service.GetRewardGacha(
            new Empty(),
            FakeServerCallContext.For(UserId));

        Assert.False(exhaustedAvailability.Available);
        Assert.Equal(1, exhaustedAvailability.TodaysCurrentDrawCount);

        RewardDrawResponse secondDraw = await service.RewardDraw(
            new RewardDrawRequest(),
            FakeServerCallContext.For(UserId));

        Assert.Empty(secondDraw.RewardGachaResult);
        Assert.Equal(1, rewardState.TodaysCurrentDrawCount);
        Assert.Equal(5 + reward.Count, userDb.EntityIUserGem[0].FreeGem);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(499, 10)]
    [InlineData(500, 30)]
    [InlineData(749, 30)]
    [InlineData(750, 50)]
    [InlineData(899, 50)]
    [InlineData(900, 100)]
    [InlineData(994, 100)]
    [InlineData(995, 3000)]
    [InlineData(999, 3000)]
    public void RollRouletteGems_FollowsTheOdds(int roll, int expectedGems)
    {
        Assert.Equal(expectedGems, GachaServiceImpl.RollRouletteGems(roll));
    }

    private static GachaServiceImpl CreateService(DarkMasterMemoryDatabase masterDb, DarkUserMemoryDatabase userDb, GameConfig? gameConfig = null, DevModeOptions? devMode = null)
    {
        UserDataStore store = new(TimeProvider.System);
        store.ReplaceUser(UserId, userDb);
        return GachaTestKit.CreateGachaService(masterDb, store, gameConfig, gachas: StepUpRecord, devMode: devMode);
    }

    /// <summary>The recorded step-up: step 1 a 10x for 2,000 paid gems, step 2 a free 10x, the last summon of step 2 held to a 4-star.</summary>
    private static readonly GachaTable StepUpRecord = new([new BannerSetup
    {
        GachaId = StepUpBannerId,
        StepUp = true,
        Phases =
        [
            new(1, PhaseKind.MULTI, PriceType.PAID_GEM, 0, 2000, 3000, 10),
            new(2, PhaseKind.MULTI, PriceType.GEM, 0, 0, 0, 10, LastSlot: true)
        ]
    }]);

    private static DarkUserMemoryDatabase CreateUserDb() => new() { UserId = UserId };

    private static void AddBanner(
        DarkMasterMemoryDatabase masterDb,
        string assetName,
        int gachaId,
        int sortOrder,
        DomainType domainType = DomainType.GACHA,
        int daysBack = 1)
    {
        masterDb.EntityMMomBanner.Add(new EntityMMomBanner
        {
            BannerAssetName = assetName,
            DestinationDomainId = gachaId,
            DestinationDomainType = domainType,
            SortOrderDesc = sortOrder,
            StartDatetime = DateTimeOffset.UtcNow.AddDays(-daysBack).ToUnixTimeMilliseconds(),
            EndDatetime = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds()
        });
    }

    private static void AddMedal(DarkMasterMemoryDatabase masterDb, int gachaId, int gachaMedalId)
    {
        masterDb.EntityMGachaMedal.Add(new EntityMGachaMedal
        {
            GachaMedalId = gachaMedalId,
            ShopTransitionGachaId = gachaId,
            ConsumableItemId = MedalConsumableItemId,
            ConversionRate = 1
        });
    }

    private static void AddWeaponPoolItem(DarkMasterMemoryDatabase masterDb, int weaponId, RarityType rarityType)
    {
        masterDb.EntityMWeapon.Add(new EntityMWeapon
        {
            WeaponId = weaponId,
            RarityType = rarityType
        });
        masterDb.EntityMCatalogWeapon.Add(new EntityMCatalogWeapon
        {
            WeaponId = weaponId,
            CatalogTermId = weaponId
        });
    }
}
