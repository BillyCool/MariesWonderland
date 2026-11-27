using MariesWonderland.Configuration;
using MariesWonderland.Data;
using MariesWonderland.Missions;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Banner;
using MariesWonderland.Summons;
using MariesWonderland.Tests.Infrastructure;
using Microsoft.Extensions.Options;
using BannerServiceImpl = MariesWonderland.Services.BannerService;

namespace MariesWonderland.Tests.Services;

/// <summary>
/// Mama's banner: the summons master data promotes (<c>m_mom_banner</c>), not every banner of the summon list. A promotion
/// shows while it runs and its summon is listed and running, with the promotion's art, highest sort order first.
/// </summary>
public class BannerServiceTests
{
    private const long UserId = 1L;

    [Fact]
    public async Task GetMamaBanner_ShowsOnlyThePromotedSummons_WithThePromotionsArtAndOrder_AndMamasDreamAsEvent()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        AddPromotion(masterDb, "promo_1001", 1001, sortOrder: 20);
        AddPromotion(masterDb, "promo_1002", 1002, sortOrder: 30);
        AddPromotion(masterDb, "common_200003", 200003, sortOrder: 10);
        AddPromotion(masterDb, "promo_unrecorded", 4444, sortOrder: 40);
        AddPromotion(masterDb, "shop_banner", 1003, sortOrder: 50, DomainType.SHOP);

        // 1003 is a running banner of the summon list that was never promoted.
        GachaTable records = Records(Listed(1001), Listed(1002), Listed(1003));
        BannerServiceImpl service = CreateService(masterDb, records, new BoxSummonTable([Summon(200003, BoxSummonKind.MAMAS_DREAM, "common_200003", 0)]));

        GetMamaBannerResponse response = await service.GetMamaBanner(new GetMamaBannerRequest(), FakeServerCallContext.For(UserId));

        Assert.False(response.IsExistUnreadPop);
        Assert.Equal([(1002, "promo_1002"), (1001, "promo_1001"), (200003, "common_200003")], response.TermLimitedGacha.Select(b => (b.GachaId, b.GachaAssetName)));
        Assert.Equal([(int)GachaLabelType.PREMIUM, (int)GachaLabelType.PREMIUM, (int)GachaLabelType.EVENT], response.TermLimitedGacha.Select(b => b.GachaLabelType));
        Assert.Null(response.LatestChapterGacha);
    }

    [Fact]
    public async Task GetMamaBanner_LatestChapterSummonIsTheFurthestChapterReached()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        AddMainChapter(masterDb, chapterId: 2, questId: 20001);
        AddMainChapter(masterDb, chapterId: 3, questId: 30001);
        AddMainChapter(masterDb, chapterId: 4, questId: 40001);
        BoxSummonTable summons = new(
        [
            Summon(300001, BoxSummonKind.CHAPTER, "chapter_1", 2),
            Summon(300002, BoxSummonKind.CHAPTER, "chapter_2", 3),
            Summon(300003, BoxSummonKind.CHAPTER, "chapter_3", 4),
            Summon(300099, BoxSummonKind.CHAPTER, "chapter_ex", 0)
        ]);
        UserDataStore store = new(TimeProvider.System);
        DarkUserMemoryDatabase userDb = store.GetOrCreate(UserId);
        userDb.EntityIUserQuest.Add(new EntityIUserQuest { UserId = UserId, QuestId = 20001 });
        userDb.EntityIUserQuest.Add(new EntityIUserQuest { UserId = UserId, QuestId = 30001 });

        GetMamaBannerResponse response = await CreateService(masterDb, GachaTable.Empty, summons, store).GetMamaBanner(
            new GetMamaBannerRequest(),
            FakeServerCallContext.For(UserId));

        GachaBanner latestChapter = Assert.IsType<GachaBanner>(response.LatestChapterGacha);
        Assert.Equal("chapter_2", latestChapter.GachaAssetName);
        Assert.Equal(300002, latestChapter.GachaId);
        Assert.Equal((int)GachaLabelType.CHAPTER, latestChapter.GachaLabelType);
        Assert.Empty(response.TermLimitedGacha);
    }

    [Fact]
    public async Task GetMamaBanner_ASummonPromotedTwiceIsShownOnce_AndAStepUpByItsOwnId()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        AddPromotion(masterDb, "promo_low", 1001, sortOrder: 10);
        AddPromotion(masterDb, "promo_high", 1001, sortOrder: 20);
        AddPromotion(masterDb, "step_up_562001", 562001, sortOrder: 5);

        BannerSetup stepUp = Listed(562001) with { StepUp = true, Phases = [new(1, PhaseKind.MULTI, PriceType.PAID_GEM, 0, 3000, 3000, 10), new(2, PhaseKind.MULTI, PriceType.PAID_GEM, 0, 3000, 3000, 10)] };
        GetMamaBannerResponse response = await CreateService(masterDb, Records(Listed(1001), stepUp)).GetMamaBanner(new GetMamaBannerRequest(), FakeServerCallContext.For(UserId));

        Assert.Equal([(1001, "promo_high"), (562001, "step_up_562001")], response.TermLimitedGacha.Select(b => (b.GachaId, b.GachaAssetName)));
    }

    [Fact]
    public async Task GetMamaBanner_ShowsAPromotionOnlyWhileItAndItsBannerRun_UnlessAllBannersIsOn()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        AddPromotion(masterDb, "promo_running", 1001, sortOrder: 30);
        AddPromotion(masterDb, "promo_ended", 1002, sortOrder: 20);
        masterDb.EntityMMomBanner[^1].EndDatetime = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeMilliseconds();
        AddPromotion(masterDb, "promo_of_an_ended_banner", 1003, sortOrder: 10);

        long ended = DateTimeOffset.UtcNow.AddDays(-2).ToUnixTimeMilliseconds();
        GachaTable records = Records(Listed(1001), Listed(1002), Listed(1003) with { Listing = new BannerListing("limited_1003", ended - 86_400_000, ended) });

        GetMamaBannerResponse response = await CreateService(masterDb, records).GetMamaBanner(new GetMamaBannerRequest(), FakeServerCallContext.For(UserId));
        GetMamaBannerResponse all = await CreateService(masterDb, records, devMode: new DevModeOptions { AllBanners = true }).GetMamaBanner(new GetMamaBannerRequest(), FakeServerCallContext.For(UserId));

        Assert.Equal(["promo_running"], response.TermLimitedGacha.Select(b => b.GachaAssetName));
        Assert.Equal(["promo_running", "promo_ended", "promo_of_an_ended_banner"], all.TermLimitedGacha.Select(b => b.GachaAssetName));
    }

    [Fact]
    public async Task GetMamaBanner_HidesATicketOnlySummon_WhileNoTicketIsHeld_LikeTheSummonList()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        AddPromotion(masterDb, "promo_tickets", 1001, sortOrder: 10);
        GachaTable records = Records(Listed(1001) with { Phases = [new(1, PhaseKind.SINGLE, PriceType.CONSUMABLE_ITEM, 1002, 1, 1, 1)] });
        UserDataStore store = new(TimeProvider.System);
        DarkUserMemoryDatabase userDb = store.GetOrCreate(UserId);

        GetMamaBannerResponse none = await CreateService(masterDb, records, store: store).GetMamaBanner(new GetMamaBannerRequest(), FakeServerCallContext.For(UserId));
        GetMamaBannerResponse free = await CreateService(masterDb, records, store: store, devMode: new DevModeOptions { FreeGacha = true }).GetMamaBanner(new GetMamaBannerRequest(), FakeServerCallContext.For(UserId));
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = 1002, Count = 1 });
        GetMamaBannerResponse held = await CreateService(masterDb, records, store: store).GetMamaBanner(new GetMamaBannerRequest(), FakeServerCallContext.For(UserId));

        Assert.Empty(none.TermLimitedGacha);
        Assert.Equal([1001], free.TermLimitedGacha.Select(b => b.GachaId));
        Assert.Equal([1001], held.TermLimitedGacha.Select(b => b.GachaId));
    }

    private static BannerServiceImpl CreateService(DarkMasterMemoryDatabase masterDb, GachaTable records, BoxSummonTable? summons = null, UserDataStore? store = null, DevModeOptions? devMode = null)
        => new(store ?? new UserDataStore(TimeProvider.System), masterDb, new MissionTracker(masterDb, new MissionCatalog(masterDb, MissionFilterTable.Empty)),
            summons ?? BoxSummonTable.Empty, GachaTestKit.CreateCatalogs(masterDb, records, listPromotions: false), TimeProvider.System, Options.Create(devMode ?? new DevModeOptions()));

    private static GachaTable Records(params BannerSetup[] setups) => new(setups);

    /// <summary>A banner of the summon list running from yesterday to tomorrow.</summary>
    private static BannerSetup Listed(int gachaId) => new()
    {
        GachaId = gachaId,
        Listing = new BannerListing($"limited_{gachaId}", DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeMilliseconds(), DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds())
    };

    private static BoxSummon Summon(int gachaId, BoxSummonKind kind, string assetName, int mainQuestChapterId)
        => new(gachaId, kind, assetName, 0, mainQuestChapterId, new BoxSummonPool("pool", [], []));

    private static void AddMainChapter(DarkMasterMemoryDatabase masterDb, int chapterId, int questId)
    {
        masterDb.EntityMMainQuestChapter.Add(new EntityMMainQuestChapter { MainQuestChapterId = chapterId, MainQuestSequenceGroupId = chapterId });
        masterDb.EntityMMainQuestSequenceGroup.Add(new EntityMMainQuestSequenceGroup { MainQuestSequenceGroupId = chapterId, MainQuestSequenceId = chapterId });
        masterDb.EntityMMainQuestSequence.Add(new EntityMMainQuestSequence { MainQuestSequenceId = chapterId, QuestId = questId });
    }

    private static DarkMasterMemoryDatabase CreateMasterDb() => new();

    /// <summary>A promotion on Mama's banner (an <c>m_mom_banner</c> row) running from yesterday to tomorrow.</summary>
    private static void AddPromotion(DarkMasterMemoryDatabase masterDb, string assetName, int gachaId, int sortOrder, DomainType domainType = DomainType.GACHA)
    {
        masterDb.EntityMMomBanner.Add(new EntityMMomBanner
        {
            DestinationDomainType = domainType,
            DestinationDomainId = gachaId,
            BannerAssetName = assetName,
            SortOrderDesc = sortOrder,
            StartDatetime = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeMilliseconds(),
            EndDatetime = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds()
        });
    }
}
