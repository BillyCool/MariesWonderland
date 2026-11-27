using Google.Protobuf.WellKnownTypes;
using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Gift;
using MariesWonderland.Tests.Infrastructure;
using GiftServiceImpl = MariesWonderland.Services.GiftService;

namespace MariesWonderland.Tests.Services;

public class GiftServiceTests
{
    private const long UserId = 1L;

    // A time far ahead (2096), for gifts that must not have expired.
    private const long Far = 4_000_000_000_000;

    [Fact]
    public async Task ReceiveGift_MarksOnlyRequestedPendingGiftsForCurrentUser()
    {
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntitySUserGift.AddRange(
        [
            CreateGift("claim-me", expirationDatetime: Far + 300, receivedDatetime: 0),
            CreateGift("already-claimed", expirationDatetime: Far + 200, receivedDatetime: 12345),
            CreateGift("leave-alone", expirationDatetime: Far + 100, receivedDatetime: 0),
            CreateGift("other-user", userId: 999L, expirationDatetime: Far + 400, receivedDatetime: 0)
        ]);

        GiftServiceImpl service = CreateService(userDb);
        long beforeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        ReceiveGiftResponse response = await service.ReceiveGift(
            new ReceiveGiftRequest
            {
                UserGiftUuid = { "claim-me", "already-claimed", "other-user", "missing", "claim-me" }
            },
            FakeServerCallContext.For(UserId));

        long afterMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        Assert.Equal(["claim-me"], response.ReceivedGiftUuid);
        Assert.Empty(response.ExpiredGiftUuid);
        Assert.Empty(response.OverflowGiftUuid);

        EntitySUserGift claimedGift = Assert.Single(userDb.EntitySUserGift, gift => gift.UserGiftUuid == "claim-me");
        Assert.InRange(claimedGift.ReceivedDatetime, beforeMs, afterMs);

        EntitySUserGift alreadyClaimedGift = Assert.Single(userDb.EntitySUserGift, gift => gift.UserGiftUuid == "already-claimed");
        Assert.Equal(12345, alreadyClaimedGift.ReceivedDatetime);

        EntitySUserGift untouchedGift = Assert.Single(userDb.EntitySUserGift, gift => gift.UserGiftUuid == "leave-alone");
        Assert.Equal(0, untouchedGift.ReceivedDatetime);

        EntitySUserGift otherUserGift = Assert.Single(userDb.EntitySUserGift, gift => gift.UserGiftUuid == "other-user");
        Assert.Equal(0, otherUserGift.ReceivedDatetime);
    }

    [Fact]
    public async Task ReceiveGift_GiftPastTheMaterialLimit_IsLeftUnclaimedAndReportedAsOverflow()
    {
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = 100, Count = 99_999 });
        userDb.EntitySUserGift.AddRange(
        [
            CreateGift("full", possessionType: (int)PossessionType.MATERIAL, possessionId: 100, count: 1),
            CreateGift("room", possessionType: (int)PossessionType.MATERIAL, possessionId: 200, count: 5)
        ]);

        GiftServiceImpl service = CreateService(userDb, new GameConfig { MaterialCountLimit = 99_999 });

        ReceiveGiftResponse response = await service.ReceiveGift(
            new ReceiveGiftRequest { UserGiftUuid = { "full", "room" } },
            FakeServerCallContext.For(UserId));

        Assert.Equal(["room"], response.ReceivedGiftUuid);
        Assert.Equal(["full"], response.OverflowGiftUuid);
        Assert.Equal(0, userDb.EntitySUserGift.Single(g => g.UserGiftUuid == "full").ReceivedDatetime);
        Assert.Equal(99_999, userDb.EntityIUserMaterial.Single(m => m.MaterialId == 100).Count);
        Assert.Equal(5, userDb.EntityIUserMaterial.Single(m => m.MaterialId == 200).Count);
    }

    [Fact]
    public async Task ReceiveGift_TwoGiftsOfTheSameItem_SecondOneOverflowsOnceTheFirstFillsTheLimit()
    {
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = 100, Count = 99_990 });
        userDb.EntitySUserGift.AddRange(
        [
            CreateGift("first", possessionType: (int)PossessionType.MATERIAL, possessionId: 100, count: 9),
            CreateGift("second", possessionType: (int)PossessionType.MATERIAL, possessionId: 100, count: 9)
        ]);

        GiftServiceImpl service = CreateService(userDb, new GameConfig { MaterialCountLimit = 99_999 });

        ReceiveGiftResponse response = await service.ReceiveGift(
            new ReceiveGiftRequest { UserGiftUuid = { "first", "second" } },
            FakeServerCallContext.For(UserId));

        Assert.Equal(["first"], response.ReceivedGiftUuid);
        Assert.Equal(["second"], response.OverflowGiftUuid);
        Assert.Equal(99_999, userDb.EntityIUserMaterial.Single(m => m.MaterialId == 100).Count);
    }

    [Fact]
    public async Task ReceiveGift_PieceGift_ConvertsAndRecordsTheConversion()
    {
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = 501001, Count = 8 });
        userDb.EntitySUserGift.Add(CreateGift("pieces", possessionType: (int)PossessionType.MATERIAL, possessionId: 501001, count: 3));

        GiftServiceImpl service = CreateService(userDb, new GameConfig { MaterialCountLimit = 99_999 });

        ReceiveGiftResponse response = await service.ReceiveGift(
            new ReceiveGiftRequest { UserGiftUuid = { "pieces" } },
            FakeServerCallContext.For(UserId));

        Assert.Equal(["pieces"], response.ReceivedGiftUuid);
        Assert.Equal(1, userDb.EntityIUserMaterial.Single(m => m.MaterialId == 501001).Count);
        Assert.Equal(1, userDb.EntityIUserMaterial.Single(m => m.MaterialId == 322002).Count);

        EntityIUserPossessionAutoConvert conversion = Assert.Single(userDb.EntityIUserPossessionAutoConvert);
        Assert.Equal(501001, conversion.PossessionId);
        Assert.Equal(10, conversion.FromCount);
        Assert.Equal(322002, conversion.ToPossessionId);
        Assert.Equal(1, conversion.ToCount);
        Assert.True(conversion.ConvertDatetime > 0);
    }

    [Fact]
    public async Task GetGiftList_ReturnsUnreceivedGiftsSortedPagedAndMapped()
    {
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntitySUserGift.AddRange(
        [
            CreateGift(
                "latest",
                possessionType: 30,
                possessionId: 300,
                count: 3,
                grantDatetime: 3000,
                expirationDatetime: Far + 30000,
                descriptionGiftTextId: 3000,
                equipmentData: [9, 8]),
            CreateGift(
                "first",
                possessionType: 10,
                possessionId: 100,
                count: 1,
                grantDatetime: 1000,
                expirationDatetime: Far + 10000,
                descriptionGiftTextId: 1000),
            CreateGift(
                "middle",
                possessionType: 20,
                possessionId: 200,
                count: 2,
                grantDatetime: 2000,
                expirationDatetime: Far + 20000,
                descriptionGiftTextId: 2000,
                equipmentData: [1, 2, 3]),
            CreateGift("received", expirationDatetime: Far + 40000, receivedDatetime: 444),
            CreateGift("other-user", userId: 999L, expirationDatetime: Far + 5000, receivedDatetime: 0)
        ]);

        GiftServiceImpl service = CreateService(userDb);

        GetGiftListResponse response = await service.GetGiftList(
            new GetGiftListRequest
            {
                IsAscendingSort = true,
                GetCount = 2
            },
            FakeServerCallContext.For(UserId));

        Assert.Equal(2, response.TotalPageCount);
        Assert.Equal(3, response.NextCursor);
        Assert.Equal(0, response.PreviousCursor);
        Assert.Equal(2, response.Gift.Count);

        NotReceivedGift firstGift = response.Gift[0];
        Assert.Equal("first", firstGift.UserGiftUuid);
        Assert.Equal(10, firstGift.GiftCommon.PossessionType);
        Assert.Equal(100, firstGift.GiftCommon.PossessionId);
        Assert.Equal(1, firstGift.GiftCommon.Count);
        Assert.Equal(1000, firstGift.GiftCommon.DescriptionGiftTextId);
        Assert.Equal(1000, firstGift.GiftCommon.GrantDatetime.ToDateTimeOffset().ToUnixTimeMilliseconds());
        Assert.Equal(Far + 10000, firstGift.ExpirationDatetime.ToDateTimeOffset().ToUnixTimeMilliseconds());
        Assert.Empty(firstGift.GiftCommon.EquipmentData.ToByteArray());

        NotReceivedGift secondGift = response.Gift[1];
        Assert.Equal("middle", secondGift.UserGiftUuid);
        Assert.Equal(20, secondGift.GiftCommon.PossessionType);
        Assert.Equal(200, secondGift.GiftCommon.PossessionId);
        Assert.Equal(2, secondGift.GiftCommon.Count);
        Assert.Equal(2000, secondGift.GiftCommon.DescriptionGiftTextId);
        Assert.Equal(2000, secondGift.GiftCommon.GrantDatetime.ToDateTimeOffset().ToUnixTimeMilliseconds());
        Assert.Equal(Far + 20000, secondGift.ExpirationDatetime.ToDateTimeOffset().ToUnixTimeMilliseconds());
        Assert.Equal([1, 2, 3], secondGift.GiftCommon.EquipmentData.ToByteArray());
    }

    [Fact]
    public async Task GetGiftList_NextCursor_ReachesTheSecondPage_AndPreviousCursorComesBack()
    {
        DarkUserMemoryDatabase userDb = CreateUserDb();
        for (int i = 1; i <= 5; i++)
        {
            userDb.EntitySUserGift.Add(CreateGift($"g{i}", grantDatetime: i, expirationDatetime: Far + i));
        }
        GiftServiceImpl service = CreateService(userDb);

        GetGiftListResponse first = await service.GetGiftList(new GetGiftListRequest { IsAscendingSort = false, GetCount = 2 }, FakeServerCallContext.For(UserId));
        GetGiftListResponse second = await service.GetGiftList(new GetGiftListRequest { IsAscendingSort = false, GetCount = 2, NextCursor = first.NextCursor }, FakeServerCallContext.For(UserId));
        GetGiftListResponse third = await service.GetGiftList(new GetGiftListRequest { IsAscendingSort = false, GetCount = 2, NextCursor = second.NextCursor }, FakeServerCallContext.For(UserId));
        GetGiftListResponse back = await service.GetGiftList(new GetGiftListRequest { IsAscendingSort = false, GetCount = 2, PreviousCursor = third.PreviousCursor }, FakeServerCallContext.For(UserId));

        Assert.Equal(["g5", "g4"], first.Gift.Select(g => g.UserGiftUuid));
        Assert.Equal(["g3", "g2"], second.Gift.Select(g => g.UserGiftUuid));
        Assert.Equal(["g1"], third.Gift.Select(g => g.UserGiftUuid));
        Assert.Equal(0, third.NextCursor);
        Assert.Equal(["g3", "g2"], back.Gift.Select(g => g.UserGiftUuid));
        Assert.Equal(3, first.TotalPageCount);
    }

    [Fact]
    public async Task ExpiredGifts_AreNotListedOrCounted_AndComeBackAsExpiredWhenClaimed()
    {
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntitySUserGift.AddRange(
        [
            CreateGift("expired", possessionType: (int)PossessionType.MATERIAL, possessionId: 100, count: 1, expirationDatetime: 1000),
            CreateGift("live", possessionType: (int)PossessionType.MATERIAL, possessionId: 100, count: 2, expirationDatetime: Far)
        ]);
        GiftServiceImpl service = CreateService(userDb);

        GetGiftListResponse list = await service.GetGiftList(new GetGiftListRequest { GetCount = 10 }, FakeServerCallContext.For(UserId));
        ReceiveGiftResponse received = await service.ReceiveGift(new ReceiveGiftRequest { UserGiftUuid = { "expired", "live" } }, FakeServerCallContext.For(UserId));

        Assert.Equal(["live"], list.Gift.Select(g => g.UserGiftUuid));
        Assert.Equal(["live"], received.ReceivedGiftUuid);
        Assert.Equal(["expired"], received.ExpiredGiftUuid);
        Assert.Equal(2, Assert.Single(userDb.EntityIUserMaterial).Count);
    }

    [Fact]
    public async Task GetGiftList_FiltersByRewardKindAndTimeLimit()
    {
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntitySUserGift.AddRange(
        [
            CreateGift("gems", possessionType: (int)PossessionType.FREE_GEM, possessionId: 0, count: 10, expirationDatetime: Far),
            CreateGift("material", possessionType: (int)PossessionType.MATERIAL, possessionId: 100, count: 1, expirationDatetime: Far),
            CreateGift("forever", possessionType: (int)PossessionType.MATERIAL, possessionId: 100, count: 1, expirationDatetime: 0)
        ]);
        GiftServiceImpl service = CreateService(userDb);

        GetGiftListResponse materials = await service.GetGiftList(new GetGiftListRequest { GetCount = 10, RewardKindType = { (int)GiftRewardKindFilterType.MATERIAL } }, FakeServerCallContext.For(UserId));
        GetGiftListResponse noLimit = await service.GetGiftList(new GetGiftListRequest { GetCount = 10, ExpirationType = (int)GiftExpirationFilterType.ONLY_NOT_EXPIRE }, FakeServerCallContext.For(UserId));

        Assert.Equal(["forever", "material"], materials.Gift.Select(g => g.UserGiftUuid).Order());
        Assert.Equal(["forever"], noLimit.Gift.Select(g => g.UserGiftUuid));
    }

    [Fact]
    public async Task GetGiftList_ForNewUser_ReturnsEmptyResponseAndCreatesDatabase()
    {
        UserDataStore store = new(TimeProvider.System);
        GiftServiceImpl service = new(store, new DarkMasterMemoryDatabase(), new GameConfig(), TimeProvider.System);

        GetGiftListResponse response = await service.GetGiftList(
            new GetGiftListRequest { IsAscendingSort = false, GetCount = 0 },
            FakeServerCallContext.For(UserId));

        Assert.Empty(response.Gift);
        Assert.Equal(0, response.TotalPageCount);
        Assert.Equal(0, response.NextCursor);
        Assert.Equal(0, response.PreviousCursor);
        Assert.True(store.TryGet(UserId, out DarkUserMemoryDatabase? createdDb));
        Assert.NotNull(createdDb);
        Assert.Empty(createdDb.EntitySUserGift);
    }

    [Fact]
    public async Task GetGiftReceiveHistoryList_ReturnsOnlyReceivedGiftsForCurrentUser()
    {
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntitySUserGift.AddRange(
        [
            CreateGift(
                "received-first",
                possessionType: 11,
                possessionId: 101,
                count: 1,
                grantDatetime: 1111,
                expirationDatetime: Far + 2222,
                descriptionGiftTextId: 3333,
                equipmentData: [5],
                receivedDatetime: 4444),
            CreateGift("pending", possessionType: 22, possessionId: 202, count: 2, receivedDatetime: 0),
            CreateGift(
                "received-second",
                possessionType: 33,
                possessionId: 303,
                count: 3,
                grantDatetime: 5555,
                expirationDatetime: Far + 6666,
                descriptionGiftTextId: 7777,
                equipmentData: [7, 8],
                receivedDatetime: 8888),
            CreateGift("other-user", userId: 999L, possessionType: 44, possessionId: 404, count: 4, receivedDatetime: 9999)
        ]);

        GiftServiceImpl service = CreateService(userDb);

        GetGiftReceiveHistoryListResponse response = await service.GetGiftReceiveHistoryList(
            new Empty(),
            FakeServerCallContext.For(UserId));

        Assert.Equal(2, response.Gift.Count);

        ReceivedGift firstGift = response.Gift[0];
        Assert.Equal(11, firstGift.GiftCommon.PossessionType);
        Assert.Equal(101, firstGift.GiftCommon.PossessionId);
        Assert.Equal(1, firstGift.GiftCommon.Count);
        Assert.Equal(3333, firstGift.GiftCommon.DescriptionGiftTextId);
        Assert.Equal(1111, firstGift.GiftCommon.GrantDatetime.ToDateTimeOffset().ToUnixTimeMilliseconds());
        Assert.Equal([5], firstGift.GiftCommon.EquipmentData.ToByteArray());
        Assert.Equal(4444, firstGift.ReceivedDatetime.ToDateTimeOffset().ToUnixTimeMilliseconds());

        ReceivedGift secondGift = response.Gift[1];
        Assert.Equal(33, secondGift.GiftCommon.PossessionType);
        Assert.Equal(303, secondGift.GiftCommon.PossessionId);
        Assert.Equal(3, secondGift.GiftCommon.Count);
        Assert.Equal(7777, secondGift.GiftCommon.DescriptionGiftTextId);
        Assert.Equal(5555, secondGift.GiftCommon.GrantDatetime.ToDateTimeOffset().ToUnixTimeMilliseconds());
        Assert.Equal([7, 8], secondGift.GiftCommon.EquipmentData.ToByteArray());
        Assert.Equal(8888, secondGift.ReceivedDatetime.ToDateTimeOffset().ToUnixTimeMilliseconds());
    }

    private static GiftServiceImpl CreateService(DarkUserMemoryDatabase userDb, GameConfig? gameConfig = null)
    {
        UserDataStore store = new(TimeProvider.System);
        store.ReplaceUser(UserId, userDb);
        return new GiftServiceImpl(store, new DarkMasterMemoryDatabase(), gameConfig ?? new GameConfig(), TimeProvider.System);
    }

    private static DarkUserMemoryDatabase CreateUserDb() => new() { UserId = UserId };

    private static EntitySUserGift CreateGift(
        string userGiftUuid,
        long userId = UserId,
        int possessionType = 1,
        int possessionId = 2,
        int count = 3,
        long grantDatetime = 0,
        long expirationDatetime = 0,
        int descriptionGiftTextId = 4,
        byte[]? equipmentData = null,
        long receivedDatetime = 0)
        => new()
        {
            UserId = userId,
            UserGiftUuid = userGiftUuid,
            PossessionType = possessionType,
            PossessionId = possessionId,
            Count = count,
            GrantDatetime = grantDatetime,
            ExpirationDatetime = expirationDatetime,
            DescriptionGiftTextId = descriptionGiftTextId,
            EquipmentData = equipmentData ?? [],
            ReceivedDatetime = receivedDatetime
        };
}
