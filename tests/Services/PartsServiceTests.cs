using Grpc.Core;
using MariesWonderland.Data;
using MariesWonderland.Missions;
using MariesWonderland.Helpers;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Parts;
using MariesWonderland.Tests.Infrastructure;
using PartsService = MariesWonderland.Services.PartsService;

namespace MariesWonderland.Tests.Services;

public class PartsServiceTests
{
    private const long UserId = 1L;
    private const int GoldItemId = 900;
    private const int PartsId = 1001;

    [Fact]
    public async Task Enhance_ToAnUpgradeLevel_FillsAnEmptySlotOnly()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigurePartsMaster(masterDb, sellFunctionId: 0);
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = GoldItemId, Count = 100 });
        userDb.EntityIUserParts.Add(new EntityIUserParts { UserId = UserId, UserPartsUuid = "parts-1", PartsId = PartsId, Level = 2 });
        PartsService service = CreateService(masterDb, userDb);

        EnhanceResponse toLevel3 = await service.Enhance(new EnhanceRequest { UserPartsUuid = "parts-1" }, FakeServerCallContext.For(UserId));
        EnhanceResponse toLevel4 = await service.Enhance(new EnhanceRequest { UserPartsUuid = "parts-1" }, FakeServerCallContext.For(UserId));

        Assert.True(toLevel3.IsSuccess);
        Assert.True(toLevel4.IsSuccess);
        Assert.Equal(4, userDb.EntityIUserParts.Single().Level);
        EntityIUserPartsStatusSub subStatus = Assert.Single(userDb.EntityIUserPartsStatusSub);
        Assert.Equal(("parts-1", 1, 1), (subStatus.UserPartsUuid, subStatus.StatusIndex, subStatus.Level));
    }

    [Fact]
    public async Task Enhance_ToAnUpgradeLevel_UpgradesAFilledSlotWhenAllAreFull()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigurePartsMaster(masterDb, sellFunctionId: 0);
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = GoldItemId, Count = 100 });
        userDb.EntityIUserParts.Add(new EntityIUserParts { UserId = UserId, UserPartsUuid = "parts-1", PartsId = PartsId, Level = 5 });
        // Rarity 20 (the test memoir's) lottery ids are 10 to 18.
        (int Id, StatusKindType Kind, int Value)[] slots = [(16, StatusKindType.CRITICAL_RATIO, 15), (17, StatusKindType.CRITICAL_ATTACK, 20), (18, StatusKindType.AGILITY, 5), (10, StatusKindType.ATTACK, 17)];
        for (int i = 0; i < slots.Length; i++)
        {
            userDb.EntityIUserPartsStatusSub.Add(new EntityIUserPartsStatusSub
            {
                UserId = UserId,
                UserPartsUuid = "parts-1",
                StatusIndex = i + 1,
                PartsStatusSubLotteryId = slots[i].Id,
                Level = 1,
                StatusKindType = slots[i].Kind,
                StatusCalculationType = StatusCalculationType.ADD,
                StatusChangeValue = slots[i].Value
            });
        }

        PartsService service = CreateService(masterDb, userDb);

        EnhanceResponse response = await service.Enhance(new EnhanceRequest { UserPartsUuid = "parts-1" }, FakeServerCallContext.For(UserId));

        Assert.True(response.IsSuccess);
        Assert.Equal(4, userDb.EntityIUserPartsStatusSub.Count);
        Assert.Equal(5, userDb.EntityIUserPartsStatusSub.Sum(s => s.Level));
        EntityIUserPartsStatusSub upgraded = Assert.Single(userDb.EntityIUserPartsStatusSub, s => s.Level == 2);
        Assert.True(upgraded.StatusChangeValue > slots.Single(x => x.Id == upgraded.PartsStatusSubLotteryId).Value);
    }

    [Fact]
    public async Task Sell_AMemoirADeckHolds_IsRefusedAndNothingIsSold()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigurePartsMaster(masterDb, sellFunctionId: 11);

        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserParts.AddRange(
        [
            new EntityIUserParts { UserId = UserId, UserPartsUuid = "worn-part", PartsId = 1 },
            new EntityIUserParts { UserId = UserId, UserPartsUuid = "spare-part", PartsId = 1 },
        ]);
        userDb.EntityIUserDeckPartsGroup.Add(new EntityIUserDeckPartsGroup { UserId = UserId, UserDeckCharacterUuid = "character", UserPartsUuid = "worn-part", SortOrder = 1 });

        PartsService service = CreateService(masterDb, userDb);

        RpcException error = await Assert.ThrowsAsync<RpcException>(() => service.Sell(
            new SellRequest { UserPartsUuid = { "spare-part", "worn-part" } },
            FakeServerCallContext.For(UserId)));

        Assert.Equal(StatusCode.FailedPrecondition, error.StatusCode);
        Assert.Equal(2, userDb.EntityIUserParts.Count);
    }

    [Fact]
    public async Task Sell_AMemoirAMemoirSetHolds_IsRefusedAndNothingIsSold()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigurePartsMaster(masterDb, sellFunctionId: 11);

        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserParts.AddRange(
        [
            new EntityIUserParts { UserId = UserId, UserPartsUuid = "set-part", PartsId = 1 },
            new EntityIUserParts { UserId = UserId, UserPartsUuid = "spare-part", PartsId = 1 },
        ]);
        userDb.EntityIUserPartsPreset.Add(new EntityIUserPartsPreset { UserId = UserId, UserPartsPresetNumber = 19, UserPartsUuid03 = "set-part" });

        PartsService service = CreateService(masterDb, userDb);

        RpcException error = await Assert.ThrowsAsync<RpcException>(() => service.Sell(
            new SellRequest { UserPartsUuid = { "spare-part", "set-part" } },
            FakeServerCallContext.For(UserId)));

        Assert.Equal(StatusCode.FailedPrecondition, error.StatusCode);
        Assert.Equal(2, userDb.EntityIUserParts.Count);
        Assert.Equal("set-part", Assert.Single(userDb.EntityIUserPartsPreset).UserPartsUuid03);
    }

    [Fact]
    public async Task Sell_RemovesAttachedSubStatusesForSoldPartsOnly()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigurePartsMaster(masterDb, sellFunctionId: 11);
        masterDb.EntityMNumericalFunction.Add(new EntityMNumericalFunction
        {
            NumericalFunctionId = 11,
            NumericalFunctionType = NumericalFunctionType.LINEAR,
            NumericalFunctionParameterGroupId = 21
        });
        masterDb.EntityMNumericalFunctionParameterGroup.AddRange(
        [
            new EntityMNumericalFunctionParameterGroup
            {
                NumericalFunctionParameterGroupId = 21,
                ParameterIndex = 0,
                ParameterValue = 0
            },
            new EntityMNumericalFunctionParameterGroup
            {
                NumericalFunctionParameterGroupId = 21,
                ParameterIndex = 1,
                ParameterValue = 100
            }
        ]);

        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem
        {
            UserId = UserId,
            ConsumableItemId = GoldItemId,
            Count = 5
        });
        userDb.EntityIUserParts.AddRange(
        [
            new EntityIUserParts
            {
                UserId = UserId,
                UserPartsUuid = "sold-part",
                PartsId = PartsId,
                Level = 4
            },
            new EntityIUserParts
            {
                UserId = UserId,
                UserPartsUuid = "kept-part",
                PartsId = PartsId,
                Level = 1
            }
        ]);
        userDb.EntityIUserPartsStatusSub.AddRange(
        [
            new EntityIUserPartsStatusSub
            {
                UserId = UserId,
                UserPartsUuid = "sold-part",
                StatusIndex = 1
            },
            new EntityIUserPartsStatusSub
            {
                UserId = UserId,
                UserPartsUuid = "sold-part",
                StatusIndex = 2
            },
            new EntityIUserPartsStatusSub
            {
                UserId = UserId,
                UserPartsUuid = "kept-part",
                StatusIndex = 1
            }
        ]);

        PartsService service = CreateService(masterDb, userDb);

        await service.Sell(
            new SellRequest { UserPartsUuid = { "sold-part" } },
            FakeServerCallContext.For(UserId));

        Assert.Single(userDb.EntityIUserParts);
        Assert.Equal("kept-part", userDb.EntityIUserParts.Single().UserPartsUuid);
        Assert.Single(userDb.EntityIUserPartsStatusSub);
        Assert.Equal("kept-part", userDb.EntityIUserPartsStatusSub.Single().UserPartsUuid);
        Assert.Equal(105, userDb.EntityIUserConsumableItem.Single().Count);
    }

    [Theory]
    [InlineData(1, 920)]
    [InlineData(2, 1080)]
    [InlineData(8, 1080)]
    [InlineData(9, 5500)]
    [InlineData(14, 5500)]
    public async Task Enhance_CostsTheGoldOfTheHighestPriceRowAtOrBelowTheLevel(int level, int expectedGold)
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigurePartsMaster(masterDb, sellFunctionId: 0);
        masterDb.EntityMPartsLevelUpPriceGroup.Clear();
        masterDb.EntityMPartsLevelUpPriceGroup.AddRange(
        [
            new EntityMPartsLevelUpPriceGroup { PartsLevelUpPriceGroupId = 1, LevelLowerLimit = 1, Gold = 920 },
            new EntityMPartsLevelUpPriceGroup { PartsLevelUpPriceGroupId = 1, LevelLowerLimit = 2, Gold = 1080 },
            new EntityMPartsLevelUpPriceGroup { PartsLevelUpPriceGroupId = 1, LevelLowerLimit = 9, Gold = 5500 }
        ]);
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = GoldItemId, Count = 10_000 });
        userDb.EntityIUserParts.Add(new EntityIUserParts { UserId = UserId, UserPartsUuid = "parts-1", PartsId = PartsId, Level = level });
        PartsService service = CreateService(masterDb, userDb);

        await service.Enhance(new EnhanceRequest { UserPartsUuid = "parts-1" }, FakeServerCallContext.For(UserId));

        Assert.Equal(10_000 - expectedGold, userDb.EntityIUserConsumableItem.Single().Count);
    }

    [Fact]
    public async Task UpdatePresetTagName_RenamesATagOrCreatesItWhenItHasNoRowYet()
    {
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserPartsPresetTag.Add(new EntityIUserPartsPresetTag { UserId = UserId, UserPartsPresetTagNumber = 1, Name = "Quests" });
        PartsService service = CreateService(CreateMasterDb(), userDb);

        await service.UpdatePresetTagName(new UpdatePresetTagNameRequest { UserPartsPresetTagNumber = 1, Name = "Boss" }, FakeServerCallContext.For(UserId));
        await service.UpdatePresetTagName(new UpdatePresetTagNameRequest { UserPartsPresetTagNumber = 5, Name = "New" }, FakeServerCallContext.For(UserId));

        Assert.Equal(
            ["1:Boss", "5:New"],
            userDb.EntityIUserPartsPresetTag.OrderBy(t => t.UserPartsPresetTagNumber).Select(t => $"{t.UserPartsPresetTagNumber}:{t.Name}"));
    }

    private static PartsService CreateService(DarkMasterMemoryDatabase masterDb, DarkUserMemoryDatabase userDb)
    {
        userDb.UserId = UserId;
        UserDataStore store = new(TimeProvider.System);
        store.ReplaceUser(UserId, userDb);
        return new PartsService(masterDb, store, new GameConfig { ConsumableItemIdForGold = GoldItemId }, new EnhanceCampaignHelper(masterDb), new MissionTracker(masterDb, new MissionCatalog(masterDb, MissionFilterTable.Empty)), TimeProvider.System);
    }

    private static DarkMasterMemoryDatabase CreateMasterDb() => new();

    private static DarkUserMemoryDatabase CreateUserDb() => new() { UserId = UserId };

    private static void ConfigurePartsMaster(DarkMasterMemoryDatabase masterDb, int sellFunctionId)
    {
        masterDb.EntityMParts.Add(new EntityMParts
        {
            PartsId = PartsId,
            RarityType = RarityType.RARE
        });
        masterDb.EntityMPartsRarity.Add(new EntityMPartsRarity
        {
            RarityType = RarityType.RARE,
            PartsLevelUpRateGroupId = 1,
            PartsLevelUpPriceGroupId = 1,
            SellPriceNumericalFunctionId = sellFunctionId
        });
        masterDb.EntityMPartsLevelUpRateGroup.Add(new EntityMPartsLevelUpRateGroup
        {
            PartsLevelUpRateGroupId = 1,
            LevelLowerLimit = 2,
            SuccessRatePermil = 1000
        });
        masterDb.EntityMPartsLevelUpPriceGroup.Add(new EntityMPartsLevelUpPriceGroup
        {
            PartsLevelUpPriceGroupId = 1,
            LevelLowerLimit = 2,
            Gold = 10
        });
    }
}
