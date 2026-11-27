using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.LoginBonus;
using MariesWonderland.Tests.Infrastructure;
using Microsoft.Extensions.Time.Testing;
using LoginBonusServiceImpl = MariesWonderland.Services.LoginBonusService;

namespace MariesWonderland.Tests.Services;

public class LoginBonusServiceTests
{
    private const long UserId = 1L;
    private const long ThirtyDaysInMilliseconds = GameConfig.GiftExpirationDays * 24L * 60 * 60 * 1000;

    [Fact]
    public async Task ReceiveStamp_ForNewUser_CreatesTrackerAndDeliversFirstStampReward()
    {
        DarkMasterMemoryDatabase masterDb = new();
        Bonus(masterDb, 1, pages: 1000);
        masterDb.EntityMLoginBonusStamp.Add(new EntityMLoginBonusStamp
        {
            LoginBonusId = 1,
            LowerPageNumber = 1,
            StampNumber = 1,
            RewardPossessionType = PossessionType.FREE_GEM,
            RewardPossessionId = 100,
            RewardCount = 5
        });

        UserDataStore store = CreateStore(masterDb);
        LoginBonusServiceImpl service = new(store, masterDb, TimeProvider.System);
        long beforeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        ReceiveStampResponse response = await service.ReceiveStamp(new Empty(), FakeServerCallContext.For(UserId));

        long afterMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        Assert.NotNull(response);
        Assert.True(store.TryGet(UserId, out DarkUserMemoryDatabase? userDb));
        Assert.NotNull(userDb);

        EntityIUserLoginBonus tracker = Assert.Single(userDb.EntityIUserLoginBonus);
        Assert.Equal(UserId, tracker.UserId);
        Assert.Equal(1, tracker.LoginBonusId);
        Assert.Equal(1, tracker.CurrentPageNumber);
        Assert.Equal(1, tracker.CurrentStampNumber);
        Assert.InRange(tracker.LatestRewardReceiveDatetime, beforeMs, afterMs);

        EntitySUserGift gift = Assert.Single(userDb.EntitySUserGift);
        Assert.Equal(UserId, gift.UserId);
        Assert.True(Guid.TryParse(gift.UserGiftUuid, out _));
        Assert.Equal((int)PossessionType.FREE_GEM, gift.PossessionType);
        Assert.Equal(100, gift.PossessionId);
        Assert.Equal(5, gift.Count);
        Assert.Equal(0, gift.ReceivedDatetime);
        Assert.InRange(gift.GrantDatetime, beforeMs, afterMs);
        Assert.Equal(ThirtyDaysInMilliseconds, gift.ExpirationDatetime - gift.GrantDatetime);
        Assert.Equal(tracker.LatestRewardReceiveDatetime, gift.GrantDatetime);
    }

    [Fact]
    public async Task ReceiveStamp_WithExistingTracker_UsesMatchingBonusPageAndNextStampWithoutDuplicatingTracker()
    {
        DarkMasterMemoryDatabase masterDb = new();
        Bonus(masterDb, 7, pages: 5);
        masterDb.EntityMLoginBonusStamp.AddRange(
        [
            new EntityMLoginBonusStamp
            {
                LoginBonusId = 7,
                LowerPageNumber = 2,
                StampNumber = 4,
                RewardPossessionType = PossessionType.MATERIAL,
                RewardPossessionId = 300,
                RewardCount = 7
            },
            new EntityMLoginBonusStamp
            {
                LoginBonusId = 7,
                LowerPageNumber = 1,
                StampNumber = 4,
                RewardPossessionType = PossessionType.FREE_GEM,
                RewardPossessionId = 999,
                RewardCount = 99
            },
            new EntityMLoginBonusStamp
            {
                LoginBonusId = 1,
                LowerPageNumber = 2,
                StampNumber = 4,
                RewardPossessionType = PossessionType.PAID_GEM,
                RewardPossessionId = 888,
                RewardCount = 88
            }
        ]);

        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserLoginBonus.AddRange(
        [
            new EntityIUserLoginBonus
            {
                UserId = UserId,
                LoginBonusId = 7,
                CurrentPageNumber = 2,
                CurrentStampNumber = 3
            },
            new EntityIUserLoginBonus
            {
                UserId = 999L,
                LoginBonusId = 7,
                CurrentPageNumber = 2,
                CurrentStampNumber = 9
            }
        ]);

        UserDataStore store = CreateStore(masterDb, userDb);
        LoginBonusServiceImpl service = new(store, masterDb, TimeProvider.System);

        await service.ReceiveStamp(new Empty(), FakeServerCallContext.For(UserId));

        EntityIUserLoginBonus tracker = Assert.Single(userDb.EntityIUserLoginBonus, lb => lb.UserId == UserId);
        Assert.Equal(7, tracker.LoginBonusId);
        Assert.Equal(2, tracker.CurrentPageNumber);
        Assert.Equal(4, tracker.CurrentStampNumber);
        Assert.True(tracker.LatestRewardReceiveDatetime > 0);

        EntitySUserGift gift = Assert.Single(userDb.EntitySUserGift);
        Assert.Equal((int)PossessionType.MATERIAL, gift.PossessionType);
        Assert.Equal(300, gift.PossessionId);
        Assert.Equal(7, gift.Count);
    }

    [Fact]
    public async Task ReceiveStamp_WhenCurrentPageIsExhausted_AdvancesToNextPageFirstStamp()
    {
        DarkMasterMemoryDatabase masterDb = new();
        Bonus(masterDb, 3, pages: 2);
        masterDb.EntityMLoginBonusStamp.AddRange(
        [
            new EntityMLoginBonusStamp
            {
                LoginBonusId = 3,
                LowerPageNumber = 1,
                StampNumber = 1,
                RewardPossessionType = PossessionType.MATERIAL,
                RewardPossessionId = 111,
                RewardCount = 2
            },
            new EntityMLoginBonusStamp
            {
                LoginBonusId = 3,
                LowerPageNumber = 2,
                StampNumber = 1,
                RewardPossessionType = PossessionType.IMPORTANT_ITEM,
                RewardPossessionId = 222,
                RewardCount = 1
            }
        ]);

        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserLoginBonus.Add(new EntityIUserLoginBonus
        {
            UserId = UserId,
            LoginBonusId = 3,
            CurrentPageNumber = 1,
            CurrentStampNumber = 1
        });

        UserDataStore store = CreateStore(masterDb, userDb);
        LoginBonusServiceImpl service = new(store, masterDb, TimeProvider.System);

        await service.ReceiveStamp(new Empty(), FakeServerCallContext.For(UserId));

        EntityIUserLoginBonus tracker = Assert.Single(userDb.EntityIUserLoginBonus);
        Assert.Equal(2, tracker.CurrentPageNumber);
        Assert.Equal(1, tracker.CurrentStampNumber);

        EntitySUserGift gift = Assert.Single(userDb.EntitySUserGift);
        Assert.Equal((int)PossessionType.IMPORTANT_ITEM, gift.PossessionType);
        Assert.Equal(222, gift.PossessionId);
        Assert.Equal(1, gift.Count);
    }

    [Fact]
    public async Task ReceiveStamp_PageInsideARange_UsesTheRangeStartingBelowIt()
    {
        DarkMasterMemoryDatabase masterDb = new();
        Bonus(masterDb, 5, pages: 100);
        masterDb.EntityMLoginBonusStamp.AddRange(
        [
            new EntityMLoginBonusStamp
            {
                LoginBonusId = 5,
                LowerPageNumber = 1,
                StampNumber = 1,
                RewardPossessionType = PossessionType.FREE_GEM,
                RewardPossessionId = 1,
                RewardCount = 1
            },
            new EntityMLoginBonusStamp
            {
                LoginBonusId = 5,
                LowerPageNumber = 4,
                StampNumber = 1,
                RewardPossessionType = PossessionType.MATERIAL,
                RewardPossessionId = 400,
                RewardCount = 4
            },
            new EntityMLoginBonusStamp
            {
                LoginBonusId = 5,
                LowerPageNumber = 4,
                StampNumber = 2,
                RewardPossessionType = PossessionType.MATERIAL,
                RewardPossessionId = 401,
                RewardCount = 5
            }
        ]);

        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserLoginBonus.Add(new EntityIUserLoginBonus
        {
            UserId = UserId,
            LoginBonusId = 5,
            CurrentPageNumber = 6,
            CurrentStampNumber = 1
        });

        UserDataStore store = CreateStore(masterDb, userDb);
        LoginBonusServiceImpl service = new(store, masterDb, TimeProvider.System);

        await service.ReceiveStamp(new Empty(), FakeServerCallContext.For(UserId));

        EntityIUserLoginBonus tracker = Assert.Single(userDb.EntityIUserLoginBonus);
        Assert.Equal(6, tracker.CurrentPageNumber);
        Assert.Equal(2, tracker.CurrentStampNumber);

        EntitySUserGift gift = Assert.Single(userDb.EntitySUserGift);
        Assert.Equal(401, gift.PossessionId);
        Assert.Equal(5, gift.Count);
    }

    [Fact]
    public async Task ReceiveStamp_WhenLoginBonusIsExhausted_SkipsItWithoutChangingIt()
    {
        DarkMasterMemoryDatabase masterDb = new();
        Bonus(masterDb, 4, pages: 1);
        masterDb.EntityMLoginBonusStamp.Add(new EntityMLoginBonusStamp
        {
            LoginBonusId = 4,
            LowerPageNumber = 1,
            StampNumber = 1,
            RewardPossessionType = PossessionType.FREE_GEM,
            RewardPossessionId = 999,
            RewardCount = 10
        });

        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserLoginBonus.Add(new EntityIUserLoginBonus
        {
            UserId = UserId,
            LoginBonusId = 4,
            CurrentPageNumber = 1,
            CurrentStampNumber = 1
        });

        UserDataStore store = CreateStore(masterDb, userDb);
        LoginBonusServiceImpl service = new(store, masterDb, TimeProvider.System);

        await service.ReceiveStamp(new Empty(), FakeServerCallContext.For(UserId));

        EntityIUserLoginBonus tracker = Assert.Single(userDb.EntityIUserLoginBonus);
        Assert.Equal(1, tracker.CurrentPageNumber);
        Assert.Equal(1, tracker.CurrentStampNumber);
        Assert.Equal(0, tracker.LatestRewardReceiveDatetime);
        Assert.Empty(userDb.EntitySUserGift);
    }

    [Fact]
    public async Task ReceiveStamp_AgainOnTheSameGameDay_ChangesNothing_AndTheNextDayGivesTheNextStamp()
    {
        DarkMasterMemoryDatabase masterDb = new();
        Bonus(masterDb, 1, pages: 1000);
        masterDb.EntityMLoginBonusStamp.AddRange(
        [
            new EntityMLoginBonusStamp { LoginBonusId = 1, LowerPageNumber = 1, StampNumber = 1, RewardPossessionType = PossessionType.FREE_GEM, RewardPossessionId = 0, RewardCount = 5 },
            new EntityMLoginBonusStamp { LoginBonusId = 1, LowerPageNumber = 1, StampNumber = 2, RewardPossessionType = PossessionType.FREE_GEM, RewardPossessionId = 0, RewardCount = 6 }
        ]);
        UserDataStore store = CreateStore(masterDb);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 10, 24, 5, 0, 0, TimeSpan.Zero));
        LoginBonusServiceImpl service = new(store, masterDb, time);

        await service.ReceiveStamp(new Empty(), FakeServerCallContext.For(UserId));
        time.Advance(TimeSpan.FromHours(2));
        await service.ReceiveStamp(new Empty(), FakeServerCallContext.For(UserId));

        Assert.True(store.TryGet(UserId, out DarkUserMemoryDatabase? userDb));
        Assert.Equal(1, Assert.Single(userDb.EntityIUserLoginBonus).CurrentStampNumber);
        Assert.Single(userDb.EntitySUserGift);

        // The game day turns over at 08:00 UTC.
        time.Advance(TimeSpan.FromHours(4));
        await service.ReceiveStamp(new Empty(), FakeServerCallContext.For(UserId));

        Assert.Equal(2, Assert.Single(userDb.EntityIUserLoginBonus).CurrentStampNumber);
        Assert.Equal(2, userDb.EntitySUserGift.Count);
    }

    [Fact]
    public async Task ReceiveStamp_StampsEveryRunningBonus_AndLeavesOutEndedAndUnknownConditionOnes()
    {
        DarkMasterMemoryDatabase masterDb = new();
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Bonus(masterDb, 1, pages: 1000);
        Bonus(masterDb, 91, pages: 1, startMs: nowMs - 1000, endMs: nowMs + 86_400_000);
        Bonus(masterDb, 2, pages: 1, startMs: 1, endMs: 2);
        Bonus(masterDb, 97, pages: 1, condition: 9);
        foreach (int id in new[] { 1, 91, 2, 97 })
        {
            masterDb.EntityMLoginBonusStamp.Add(new EntityMLoginBonusStamp { LoginBonusId = id, LowerPageNumber = 1, StampNumber = 1, RewardPossessionType = PossessionType.FREE_GEM, RewardCount = id });
        }
        UserDataStore store = CreateStore(masterDb);
        LoginBonusServiceImpl service = new(store, masterDb, TimeProvider.System);

        await service.ReceiveStamp(new Empty(), FakeServerCallContext.For(UserId));

        Assert.True(store.TryGet(UserId, out DarkUserMemoryDatabase? userDb));
        Assert.Equal([1, 91], userDb.EntityIUserLoginBonus.Select(b => b.LoginBonusId).Order());
        Assert.Equal([1, 91], userDb.EntitySUserGift.Select(g => g.Count).Order());
    }

    [Fact]
    public async Task ReceiveStamp_WelcomeBackBonus_RunsOnlyInAComebackPeriod_AndStartsOverForTheNextComeback()
    {
        DarkMasterMemoryDatabase masterDb = new();
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Bonus(masterDb, 24, pages: 1, condition: 4);
        masterDb.EntityMLoginBonusStamp.Add(new EntityMLoginBonusStamp { LoginBonusId = 24, LowerPageNumber = 1, StampNumber = 1, RewardPossessionType = PossessionType.FREE_GEM, RewardCount = 50 });
        masterDb.EntityMComebackCampaign.Add(new EntityMComebackCampaign { ComebackCampaignId = 1, GrantCampaignTermDayCount = 7 });
        LoginBonusServiceImpl ServiceFor(DarkUserMemoryDatabase db) => new(CreateStore(masterDb, db), masterDb, TimeProvider.System);

        DarkUserMemoryDatabase regular = new() { UserId = UserId };
        await ServiceFor(regular).ReceiveStamp(new Empty(), FakeServerCallContext.For(UserId));
        Assert.Empty(regular.EntityIUserLoginBonus);

        // Back again after finishing the board on an earlier comeback.
        DarkUserMemoryDatabase returning = new() { UserId = UserId };
        returning.EntityIUserComebackCampaign.Add(new EntityIUserComebackCampaign { UserId = UserId, ComebackCampaignId = 1, ComebackDatetime = nowMs - 1000 });
        returning.EntityIUserLoginBonus.Add(new EntityIUserLoginBonus { UserId = UserId, LoginBonusId = 24, CurrentPageNumber = 1, CurrentStampNumber = 1, LatestRewardReceiveDatetime = nowMs - 100L * 86_400_000 });
        await ServiceFor(returning).ReceiveStamp(new Empty(), FakeServerCallContext.For(UserId));

        Assert.Equal(1, Assert.Single(returning.EntityIUserLoginBonus).CurrentStampNumber);
        Assert.Equal(50, Assert.Single(returning.EntitySUserGift).Count);
    }

    [Theory]
    [InlineData("new", true)]
    [InlineData("returning", true)]
    [InlineData("regular", false)]
    public async Task ReceiveStamp_NewOrReturningPlayerBonus_GoesOnlyToThem(string player, bool stamped)
    {
        DarkMasterMemoryDatabase masterDb = new();
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Bonus(masterDb, 97, pages: 1, condition: 5);
        masterDb.EntityMLoginBonusStamp.Add(new EntityMLoginBonusStamp { LoginBonusId = 97, LowerPageNumber = 1, StampNumber = 1, RewardPossessionType = PossessionType.FREE_GEM, RewardCount = 28000 });
        masterDb.EntityMBeginnerCampaign.Add(new EntityMBeginnerCampaign { BeginnerCampaignId = 1, GrantCampaignTermDayCount = 14 });
        masterDb.EntityMComebackCampaign.Add(new EntityMComebackCampaign { ComebackCampaignId = 1, GrantCampaignTermDayCount = 7 });
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        if (player == "new")
        {
            userDb.EntityIUserBeginnerCampaign.Add(new EntityIUserBeginnerCampaign { UserId = UserId, BeginnerCampaignId = 1, CampaignRegisterDatetime = nowMs - 1000 });
        }
        if (player == "returning")
        {
            userDb.EntityIUserComebackCampaign.Add(new EntityIUserComebackCampaign { UserId = UserId, ComebackCampaignId = 1, ComebackDatetime = nowMs - 1000 });
        }
        LoginBonusServiceImpl service = new(CreateStore(masterDb, userDb), masterDb, TimeProvider.System);

        await service.ReceiveStamp(new Empty(), FakeServerCallContext.For(UserId));

        Assert.Equal(stamped, userDb.EntitySUserGift.Any(g => g.Count == 28000));
    }

        private static void Bonus(DarkMasterMemoryDatabase masterDb, int id, int pages, long startMs = 0, long endMs = long.MaxValue, int condition = 0)
        => masterDb.EntityMLoginBonus.Add(new EntityMLoginBonus
        {
            LoginBonusId = id,
            TotalPageCount = pages,
            LoginBonusStartConditionId = condition,
            StartDatetime = startMs,
            EndDatetime = endMs,
            StampReceiveEndDatetime = endMs
        });

    private static UserDataStore CreateStore(DarkMasterMemoryDatabase masterDb, DarkUserMemoryDatabase? userDb = null)
    {
        UserDataStore store = new(TimeProvider.System);
        if (userDb is not null)
            store.ReplaceUser(UserId, userDb);

        return store;
    }
}
