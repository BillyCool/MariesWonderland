using MariesWonderland.Data;
using MariesWonderland.Helpers;
using MariesWonderland.Missions;
using MariesWonderland.Models.Entities;
using MariesWonderland.Proto.Character;
using MariesWonderland.Tests.Infrastructure;
using CharacterServiceImpl = MariesWonderland.Services.CharacterService;

namespace MariesWonderland.Tests.Services;

public class CharacterRebirthMasterDataTests(MasterDatabaseFixture fixture) : ServiceTestBase(fixture), IClassFixture<MasterDatabaseFixture>
{
    private const long UserId = 1L;

    [Fact]
    public void EveryExaltableCharacterHasFiveStepsEachCostingOneOfTheSameMaterial()
    {
        Assert.Equal(5, GameConfig.CharacterRebirthAvailableCount);

        Assert.All(MasterDb.EntityMCharacterRebirth, character =>
        {
            List<EntityMCharacterRebirthStepGroup> steps = [.. MasterDb.EntityMCharacterRebirthStepGroup.Where(s => s.CharacterRebirthStepGroupId == character.CharacterRebirthStepGroupId)];
            Assert.Equal([0, 1, 2, 3, 4], steps.Select(s => s.BeforeRebirthCount).Order());
            Assert.All(steps, step =>
            {
                Assert.Equal(2, step.CostumeLevelLimitUp);
                EntityMCharacterRebirthMaterialGroup material = Assert.Single(MasterDb.EntityMCharacterRebirthMaterialGroup, m => m.CharacterRebirthMaterialGroupId == step.CharacterRebirthMaterialGroupId);
                Assert.Equal(314001, material.MaterialId);
                Assert.Equal(1, material.Count);
            });
        });
    }

    [Fact]
    public async Task Rebirth_FromThreeToFour_SpendsTheConfiguredGoldAndOneItemAndRaisesEveryCostumeCapByTwo()
    {
        EntityMCharacterRebirth character = MasterDb.EntityMCharacterRebirth[0];
        EntityMCostume costumeMaster = MasterDb.EntityMCostume.First(c => c.CharacterId == character.CharacterId);
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUserCharacter.Add(new EntityIUserCharacter { UserId = UserId, CharacterId = character.CharacterId, Level = 1 });
        userDb.EntityIUserCharacterRebirth.Add(new EntityIUserCharacterRebirth { UserId = UserId, CharacterId = character.CharacterId, RebirthCount = 3 });
        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = GameConfig.ConsumableItemIdForGold, Count = GameConfig.CharacterRebirthConsumeGold + 7 });
        userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = 314001, Count = 3 });
        EntityIUserCostume costume = new() { UserId = UserId, UserCostumeUuid = "costume", CostumeId = costumeMaster.CostumeId };
        int capBefore = LevelHelper.CostumeMaxLevel(MasterDb, userDb, costume, costumeMaster);

        UserDataStore store = CreateStore(UserId, userDb);
        CharacterServiceImpl service = new(MasterDb, store, GameConfig, new MissionTracker(MasterDb, new MissionCatalog(MasterDb, MissionFilterTable.Empty)), TimeProvider.System);

        await service.Rebirth(new RebirthRequest { CharacterId = character.CharacterId, RebirthCount = 1 }, ContextFor(UserId));

        Assert.Equal(4, Assert.Single(userDb.EntityIUserCharacterRebirth).RebirthCount);
        Assert.Equal(7, Assert.Single(userDb.EntityIUserConsumableItem).Count);
        Assert.Equal(2, Assert.Single(userDb.EntityIUserMaterial).Count);
        Assert.Equal(capBefore + 2, LevelHelper.CostumeMaxLevel(MasterDb, userDb, costume, costumeMaster));
    }
}
