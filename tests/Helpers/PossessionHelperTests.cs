using MariesWonderland.Data;
using MariesWonderland.Helpers;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;

namespace MariesWonderland.Tests.Helpers;

public class PossessionHelperTests
{
    [Fact]
    public void Debris_IsGranted_OneRowPerItem()
    {
        DarkUserMemoryDatabase userDb = new() { UserId = 1 };

        PossessionHelper.GrantPossession(userDb, PossessionType.THOUGHT, 81100834, 2, new DarkMasterMemoryDatabase(), 5);

        Assert.Equal(2, userDb.EntityIUserThought.Count);
        Assert.All(userDb.EntityIUserThought, t => Assert.Equal((81100834, 5L), (t.ThoughtId, t.AcquisitionDatetime)));
        Assert.Equal(2, userDb.EntityIUserThought.Select(t => t.UserThoughtUuid).Distinct().Count());
    }

    [Fact]
    public void Weapons_AreGranted_OneRowPerItem()
    {
        DarkUserMemoryDatabase userDb = new() { UserId = 1 };

        PossessionHelper.GrantPossession(userDb, PossessionType.WEAPON, 100001, 3, new DarkMasterMemoryDatabase(), 5);

        Assert.Equal(3, userDb.EntityIUserWeapon.Count);
        Assert.Single(userDb.EntityIUserWeaponNote);
    }

    [Fact]
    public void AnEnhancedCompanion_IsItsCompanion_AtTheEnhancedLevel()
    {
        DarkMasterMemoryDatabase masterDb = new();
        masterDb.EntityMCompanionEnhanced.Add(new EntityMCompanionEnhanced { CompanionEnhancedId = 49, CompanionId = 7, Level = 50 });
        DarkUserMemoryDatabase userDb = new() { UserId = 1 };

        PossessionHelper.GrantPossession(userDb, PossessionType.COMPANION_ENHANCED, 49, 1, masterDb, 5);

        EntityIUserCompanion companion = Assert.Single(userDb.EntityIUserCompanion);
        Assert.Equal((7, 50), (companion.CompanionId, companion.Level));
    }

    [Fact]
    public void AnEnhancedCostume_ComesAtItsLevelAndSkillLevel()
    {
        DarkMasterMemoryDatabase masterDb = new();
        masterDb.EntityMCostumeEnhanced.Add(new EntityMCostumeEnhanced { CostumeEnhancedId = 10103, CostumeId = 10103, Level = 15, ActiveSkillLevel = 2 });
        DarkUserMemoryDatabase userDb = new() { UserId = 1 };

        PossessionHelper.GrantPossession(userDb, PossessionType.COSTUME_ENHANCED, 10103, 1, masterDb, 5);

        EntityIUserCostume costume = Assert.Single(userDb.EntityIUserCostume);
        Assert.Equal((10103, 15), (costume.CostumeId, costume.Level));
        Assert.Equal(2, Assert.Single(userDb.EntityIUserCostumeActiveSkill).Level);
    }
}
