using Grpc.Core;
using MariesWonderland.Data;
using MariesWonderland.Missions;
using MariesWonderland.Models.Entities;
using MariesWonderland.Proto.Character;
using MariesWonderland.Tests.Infrastructure;
using CharacterServiceImpl = MariesWonderland.Services.CharacterService;

namespace MariesWonderland.Tests.Services;

public class CharacterServiceTests
{
    private const long UserId = 1L;
    private const int CharacterId = 1001;
    private const int GoldItemId = 900;
    private const int MaterialAId = 501;
    private const int MaterialBId = 502;
    private const int RebirthConsumeGold = 100;

    [Fact]
    public async Task Rebirth_WithoutMasterConfiguration_RefusesAndLeavesUserDataUntouched()
    {
        DarkMasterMemoryDatabase masterDb = new();
        DarkUserMemoryDatabase userDb = CreateUserDbWithGold(250);

        CharacterServiceImpl service = CreateService(masterDb, userDb);

        await AssertRefusedAsync(service, characterId: CharacterId, rebirthCount: 1);

        Assert.Empty(userDb.EntityIUserCharacterRebirth);
        Assert.Equal(250, Assert.Single(userDb.EntityIUserConsumableItem).Count);
    }

    [Fact]
    public async Task Rebirth_ForACharacterTheUserDoesNotOwn_RefusesAndSpendsNothing()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigureCharacterRebirth(masterDb, stepGroupId: 10);
        AddStep(masterDb, stepGroupId: 10, beforeRebirthCount: 0, materialGroupId: 100);
        AddMaterial(masterDb, materialGroupId: 100, materialId: MaterialAId, count: 1);
        DarkUserMemoryDatabase userDb = CreateUserDbWithGold(500, ownsCharacter: false);
        userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = MaterialAId, Count = 5 });

        await AssertRefusedAsync(CreateService(masterDb, userDb), CharacterId, 1);

        Assert.Empty(userDb.EntityIUserCharacterRebirth);
        Assert.Equal(500, Assert.Single(userDb.EntityIUserConsumableItem).Count);
        Assert.Equal(5, Assert.Single(userDb.EntityIUserMaterial).Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Rebirth_WithACountBelowOne_Refuses(int rebirthCount)
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigureCharacterRebirth(masterDb, stepGroupId: 10);
        AddStep(masterDb, stepGroupId: 10, beforeRebirthCount: 0, materialGroupId: 100);
        DarkUserMemoryDatabase userDb = CreateUserDbWithGold(500);

        await AssertRefusedAsync(CreateService(masterDb, userDb), CharacterId, rebirthCount);

        Assert.Empty(userDb.EntityIUserCharacterRebirth);
        Assert.Equal(500, Assert.Single(userDb.EntityIUserConsumableItem).Count);
    }

    [Fact]
    public async Task Rebirth_WithNewRecord_ConsumesConfiguredResourcesAcrossMultipleSteps()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigureCharacterRebirth(masterDb, stepGroupId: 10);
        AddStep(masterDb, stepGroupId: 10, beforeRebirthCount: 0, materialGroupId: 100);
        AddStep(masterDb, stepGroupId: 10, beforeRebirthCount: 1, materialGroupId: 101);
        AddMaterial(masterDb, materialGroupId: 100, materialId: MaterialAId, count: 2);
        AddMaterial(masterDb, materialGroupId: 100, materialId: MaterialBId, count: 1);
        AddMaterial(masterDb, materialGroupId: 101, materialId: MaterialAId, count: 3);

        DarkUserMemoryDatabase userDb = CreateUserDbWithGold(500);
        userDb.EntityIUserMaterial.AddRange(
        [
            new EntityIUserMaterial { UserId = UserId, MaterialId = MaterialAId, Count = 10 },
            new EntityIUserMaterial { UserId = UserId, MaterialId = MaterialBId, Count = 1 }
        ]);

        CharacterServiceImpl service = CreateService(masterDb, userDb);

        RebirthResponse response = await service.Rebirth(
            new RebirthRequest { CharacterId = CharacterId, RebirthCount = 2 },
            FakeServerCallContext.For(UserId));

        EntityIUserCharacterRebirth rebirth = Assert.Single(userDb.EntityIUserCharacterRebirth);
        Assert.NotNull(response);
        Assert.Equal(UserId, rebirth.UserId);
        Assert.Equal(CharacterId, rebirth.CharacterId);
        Assert.Equal(2, rebirth.RebirthCount);
        Assert.Equal(300, Assert.Single(userDb.EntityIUserConsumableItem).Count);
        Assert.Equal(5, Assert.Single(userDb.EntityIUserMaterial, material => material.MaterialId == MaterialAId).Count);
        Assert.DoesNotContain(userDb.EntityIUserMaterial, material => material.MaterialId == MaterialBId);
    }

    [Fact]
    public async Task Rebirth_AddsToTheCharactersExistingRebirthCount()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigureCharacterRebirth(masterDb, stepGroupId: 20);
        AddStep(masterDb, stepGroupId: 20, beforeRebirthCount: 0, materialGroupId: 200);
        AddStep(masterDb, stepGroupId: 20, beforeRebirthCount: 1, materialGroupId: 200);
        AddMaterial(masterDb, materialGroupId: 200, materialId: MaterialAId, count: 2);

        DarkUserMemoryDatabase userDb = CreateUserDbWithGold(500);
        userDb.EntityIUserCharacterRebirth.Add(new EntityIUserCharacterRebirth { UserId = UserId, CharacterId = CharacterId, RebirthCount = 1 });
        userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = MaterialAId, Count = 4 });

        await CreateService(masterDb, userDb).Rebirth(
            new RebirthRequest { CharacterId = CharacterId, RebirthCount = 1 },
            FakeServerCallContext.For(UserId));

        Assert.Equal(2, Assert.Single(userDb.EntityIUserCharacterRebirth).RebirthCount);
        Assert.Equal(400, Assert.Single(userDb.EntityIUserConsumableItem).Count);
        Assert.Equal(2, Assert.Single(userDb.EntityIUserMaterial).Count);
    }

    [Fact]
    public async Task Rebirth_PastTheLastConfiguredStep_RefusesAndSpendsNothing()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigureCharacterRebirth(masterDb, stepGroupId: 20);
        AddStep(masterDb, stepGroupId: 20, beforeRebirthCount: 1, materialGroupId: 200);
        AddMaterial(masterDb, materialGroupId: 200, materialId: MaterialAId, count: 2);

        DarkUserMemoryDatabase userDb = CreateUserDbWithGold(500);
        userDb.EntityIUserCharacterRebirth.Add(new EntityIUserCharacterRebirth { UserId = UserId, CharacterId = CharacterId, RebirthCount = 1 });
        userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = MaterialAId, Count = 4 });

        await AssertRefusedAsync(CreateService(masterDb, userDb), CharacterId, 3);

        Assert.Equal(1, Assert.Single(userDb.EntityIUserCharacterRebirth).RebirthCount);
        Assert.Equal(500, Assert.Single(userDb.EntityIUserConsumableItem).Count);
        Assert.Equal(4, Assert.Single(userDb.EntityIUserMaterial).Count);
    }

    [Fact]
    public async Task Rebirth_WithoutEnoughGold_RefusesAndSpendsNothing()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigureCharacterRebirth(masterDb, stepGroupId: 30);
        AddStep(masterDb, stepGroupId: 30, beforeRebirthCount: 0, materialGroupId: 300);
        AddStep(masterDb, stepGroupId: 30, beforeRebirthCount: 1, materialGroupId: 300);
        AddMaterial(masterDb, materialGroupId: 300, materialId: MaterialAId, count: 1);

        DarkUserMemoryDatabase userDb = CreateUserDbWithGold(RebirthConsumeGold * 2 - 1);
        userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = MaterialAId, Count = 5 });

        await AssertRefusedAsync(CreateService(masterDb, userDb), CharacterId, 2);

        Assert.Empty(userDb.EntityIUserCharacterRebirth);
        Assert.Equal(RebirthConsumeGold * 2 - 1, Assert.Single(userDb.EntityIUserConsumableItem).Count);
        Assert.Equal(5, Assert.Single(userDb.EntityIUserMaterial).Count);
    }

    [Fact]
    public async Task Rebirth_WithoutEnoughMaterialsForEveryStep_RefusesAndSpendsNothing()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigureCharacterRebirth(masterDb, stepGroupId: 30);
        AddStep(masterDb, stepGroupId: 30, beforeRebirthCount: 0, materialGroupId: 300);
        AddStep(masterDb, stepGroupId: 30, beforeRebirthCount: 1, materialGroupId: 300);
        AddMaterial(masterDb, materialGroupId: 300, materialId: MaterialAId, count: 3);

        DarkUserMemoryDatabase userDb = CreateUserDbWithGold(1000);
        userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = MaterialAId, Count = 5 });

        await AssertRefusedAsync(CreateService(masterDb, userDb), CharacterId, 2);

        Assert.Empty(userDb.EntityIUserCharacterRebirth);
        Assert.Equal(1000, Assert.Single(userDb.EntityIUserConsumableItem).Count);
        Assert.Equal(5, Assert.Single(userDb.EntityIUserMaterial).Count);
    }

    [Fact]
    public async Task Rebirth_WithExactlyTheGoldAndMaterialsNeeded_SpendsThemAll()
    {
        DarkMasterMemoryDatabase masterDb = CreateMasterDb();
        ConfigureCharacterRebirth(masterDb, stepGroupId: 30);
        AddStep(masterDb, stepGroupId: 30, beforeRebirthCount: 0, materialGroupId: 300);
        AddMaterial(masterDb, materialGroupId: 300, materialId: MaterialAId, count: 3);

        DarkUserMemoryDatabase userDb = CreateUserDbWithGold(RebirthConsumeGold);
        userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = MaterialAId, Count = 3 });

        await CreateService(masterDb, userDb).Rebirth(
            new RebirthRequest { CharacterId = CharacterId, RebirthCount = 1 },
            FakeServerCallContext.For(UserId));

        Assert.Equal(1, Assert.Single(userDb.EntityIUserCharacterRebirth).RebirthCount);
        Assert.Equal(0, Assert.Single(userDb.EntityIUserConsumableItem).Count);
        Assert.Empty(userDb.EntityIUserMaterial);
    }

    private static CharacterServiceImpl CreateService(DarkMasterMemoryDatabase masterDb, DarkUserMemoryDatabase userDb)
    {
        UserDataStore store = new(TimeProvider.System);
        store.ReplaceUser(UserId, userDb);
        return new CharacterServiceImpl(
            masterDb,
            store,
            new GameConfig
            {
                ConsumableItemIdForGold = GoldItemId,
                CharacterRebirthConsumeGold = RebirthConsumeGold
            },
            new MissionTracker(masterDb, new MissionCatalog(masterDb, MissionFilterTable.Empty)),
            TimeProvider.System);
    }

    private static async Task AssertRefusedAsync(CharacterServiceImpl service, int characterId, int rebirthCount)
    {
        await Assert.ThrowsAsync<RpcException>(() => service.Rebirth(
            new RebirthRequest { CharacterId = characterId, RebirthCount = rebirthCount },
            FakeServerCallContext.For(UserId)));
    }

    private static DarkUserMemoryDatabase CreateUserDbWithGold(int gold, bool ownsCharacter = true)
    {
        DarkUserMemoryDatabase userDb = CreateUserDb();
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = GoldItemId, Count = gold });
        if (ownsCharacter)
        {
            userDb.EntityIUserCharacter.Add(new EntityIUserCharacter { UserId = UserId, CharacterId = CharacterId, Level = 1 });
        }

        return userDb;
    }

    private static DarkMasterMemoryDatabase CreateMasterDb() => new();

    private static DarkUserMemoryDatabase CreateUserDb() => new() { UserId = UserId };

    private static void ConfigureCharacterRebirth(DarkMasterMemoryDatabase masterDb, int stepGroupId)
    {
        masterDb.EntityMCharacterRebirth.Add(new EntityMCharacterRebirth
        {
            CharacterId = CharacterId,
            CharacterRebirthStepGroupId = stepGroupId
        });
    }

    private static void AddStep(DarkMasterMemoryDatabase masterDb, int stepGroupId, int beforeRebirthCount, int materialGroupId)
    {
        masterDb.EntityMCharacterRebirthStepGroup.Add(new EntityMCharacterRebirthStepGroup
        {
            CharacterRebirthStepGroupId = stepGroupId,
            BeforeRebirthCount = beforeRebirthCount,
            CharacterRebirthMaterialGroupId = materialGroupId
        });
    }

    private static void AddMaterial(DarkMasterMemoryDatabase masterDb, int materialGroupId, int materialId, int count)
    {
        masterDb.EntityMCharacterRebirthMaterialGroup.Add(new EntityMCharacterRebirthMaterialGroup
        {
            CharacterRebirthMaterialGroupId = materialGroupId,
            MaterialId = materialId,
            Count = count
        });
    }
}
