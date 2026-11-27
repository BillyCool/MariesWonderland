using MariesWonderland.Costumes;
using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;

namespace MariesWonderland.Tests.Costumes;

public class CostumeLevelBonusTests
{
    private const int CostumeA = 10100;
    private const int CostumeB = 10101;
    private const int CharacterId = 1001;

    private static DarkMasterMemoryDatabase Master()
    {
        DarkMasterMemoryDatabase masterDb = new();
        masterDb.EntityMCostume.Add(new EntityMCostume { CostumeId = CostumeA, CharacterId = CharacterId, CostumeLevelBonusId = 101 });
        masterDb.EntityMCostume.Add(new EntityMCostume { CostumeId = CostumeB, CharacterId = CharacterId, CostumeLevelBonusId = 101 });
        masterDb.EntityMCostumeLevelBonus.AddRange(
        [
            new EntityMCostumeLevelBonus { CostumeLevelBonusId = 101, Level = 1, CostumeLevelBonusType = CostumeLevelBonusType.VITALITY_ADD, EffectValue = 40 },
            new EntityMCostumeLevelBonus { CostumeLevelBonusId = 101, Level = 50, CostumeLevelBonusType = CostumeLevelBonusType.HP_ADD, EffectValue = 700 },
            new EntityMCostumeLevelBonus { CostumeLevelBonusId = 101, Level = 55, CostumeLevelBonusType = CostumeLevelBonusType.ATTACK_ADD, EffectValue = 40 }
        ]);
        return masterDb;
    }

    [Fact]
    public void Release_AddsEachTierOnce_ForEveryCostumeOfTheCharacter()
    {
        DarkMasterMemoryDatabase masterDb = Master();
        DarkUserMemoryDatabase userDb = new() { UserId = 1 };

        CostumeLevelBonusHelper.ReleaseReachedTiers(masterDb, userDb, CostumeA, 1, confirmed: true);
        CostumeLevelBonusHelper.ReleaseReachedTiers(masterDb, userDb, CostumeA, 52);
        CostumeLevelBonusHelper.ReleaseReachedTiers(masterDb, userDb, CostumeA, 54);
        CostumeLevelBonusHelper.ReleaseReachedTiers(masterDb, userDb, CostumeB, 60);

        EntityIUserCharacterCostumeLevelBonus add = Assert.Single(userDb.EntityIUserCharacterCostumeLevelBonus, r => r.StatusCalculationType == StatusCalculationType.ADD);
        Assert.Equal((1400, 40, 80), (add.Hp, add.Attack, add.Vitality));
        EntityIUserCharacterCostumeLevelBonus multiply = Assert.Single(userDb.EntityIUserCharacterCostumeLevelBonus, r => r.StatusCalculationType == StatusCalculationType.MULTIPLY);
        Assert.Equal((0, 0, 0), (multiply.Hp, multiply.Attack, multiply.Vitality));

        EntityIUserCostumeLevelBonusReleaseStatus a = Assert.Single(userDb.EntityIUserCostumeLevelBonusReleaseStatus, s => s.CostumeId == CostumeA);
        Assert.Equal((50, 1), (a.LastReleasedBonusLevel, a.ConfirmedBonusLevel));
        Assert.Equal(55, Assert.Single(userDb.EntityIUserCostumeLevelBonusReleaseStatus, s => s.CostumeId == CostumeB).LastReleasedBonusLevel);
    }

    [Fact]
    public void Confirm_RaisesTheConfirmedLevel_UpToWhatWasReleased()
    {
        DarkMasterMemoryDatabase masterDb = Master();
        DarkUserMemoryDatabase userDb = new() { UserId = 1 };
        CostumeLevelBonusHelper.ReleaseReachedTiers(masterDb, userDb, CostumeA, 55);

        CostumeLevelBonusHelper.ConfirmSeenTiers(userDb, CostumeA, 90);

        Assert.Equal(55, Assert.Single(userDb.EntityIUserCostumeLevelBonusReleaseStatus).ConfirmedBonusLevel);
    }
}
