using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;

namespace MariesWonderland.Costumes;

/// <summary>
/// Costume level bonuses (<c>m_costume_level_bonus</c>): each tier a costume's level reaches adds a stat to every costume
/// of its character. <c>IUserCostumeLevelBonusReleaseStatus</c> keeps the highest tier level released per costume, and
/// <c>IUserCharacterCostumeLevelBonus</c> the character's totals, one row per calculation type (add and multiply). A
/// released tier stays counted.
/// </summary>
public static class CostumeLevelBonusHelper
{
    /// <summary>
    /// Releases the tiers the costume's level has reached since the last release and adds them to its character.
    /// <paramref name="confirmed"/> marks them as already shown to the player (a costume just acquired).
    /// </summary>
    public static void ReleaseReachedTiers(DarkMasterMemoryDatabase masterDb, DarkUserMemoryDatabase userDb, int costumeId, int level, bool confirmed = false)
    {
        EntityMCostume? costume = masterDb.EntityMCostume.FirstOrDefault(c => c.CostumeId == costumeId);
        if (costume == null || costume.CostumeLevelBonusId == 0)
        {
            return;
        }

        EntityIUserCostumeLevelBonusReleaseStatus? status = userDb.EntityIUserCostumeLevelBonusReleaseStatus.FirstOrDefault(s => s.CostumeId == costumeId);
        int released = status?.LastReleasedBonusLevel ?? 0;
        List<EntityMCostumeLevelBonus> tiers = [.. masterDb.EntityMCostumeLevelBonus
            .Where(t => t.CostumeLevelBonusId == costume.CostumeLevelBonusId && t.Level > released && t.Level <= level)];
        if (tiers.Count == 0)
        {
            return;
        }

        foreach (EntityMCostumeLevelBonus tier in tiers)
        {
            AddBonusToRow(GetOrAddCharacterBonusRow(userDb, costume.CharacterId, GetStatusCalculationType(tier.CostumeLevelBonusType)), tier.CostumeLevelBonusType, tier.EffectValue);
        }
        GetOrAddCharacterBonusRow(userDb, costume.CharacterId, StatusCalculationType.ADD);
        GetOrAddCharacterBonusRow(userDb, costume.CharacterId, StatusCalculationType.MULTIPLY);

        if (status == null)
        {
            status = new EntityIUserCostumeLevelBonusReleaseStatus { UserId = userDb.UserId, CostumeId = costumeId };
            userDb.EntityIUserCostumeLevelBonusReleaseStatus.Add(status);
        }
        status.LastReleasedBonusLevel = tiers.Max(t => t.Level);
        if (confirmed)
        {
            status.ConfirmedBonusLevel = status.LastReleasedBonusLevel;
        }
    }

    /// <summary>The player has seen the costume's released tiers up to <paramref name="level"/>.</summary>
    public static void ConfirmSeenTiers(DarkUserMemoryDatabase userDb, int costumeId, int level)
    {
        EntityIUserCostumeLevelBonusReleaseStatus? status = userDb.EntityIUserCostumeLevelBonusReleaseStatus.FirstOrDefault(s => s.CostumeId == costumeId);
        if (status != null)
        {
            status.ConfirmedBonusLevel = Math.Max(status.ConfirmedBonusLevel, Math.Min(level, status.LastReleasedBonusLevel));
        }
    }

    private static StatusCalculationType GetStatusCalculationType(CostumeLevelBonusType type) => type switch
    {
        CostumeLevelBonusType.AGILITY_MULTIPLY or CostumeLevelBonusType.ATTACK_MULTIPLY
            or CostumeLevelBonusType.HP_MULTIPLY or CostumeLevelBonusType.VITALITY_MULTIPLY => StatusCalculationType.MULTIPLY,
        _ => StatusCalculationType.ADD
    };

    private static EntityIUserCharacterCostumeLevelBonus GetOrAddCharacterBonusRow(DarkUserMemoryDatabase userDb, int characterId, StatusCalculationType type)
    {
        EntityIUserCharacterCostumeLevelBonus? row = userDb.EntityIUserCharacterCostumeLevelBonus
            .FirstOrDefault(r => r.CharacterId == characterId && r.StatusCalculationType == type);
        if (row == null)
        {
            row = new EntityIUserCharacterCostumeLevelBonus { UserId = userDb.UserId, CharacterId = characterId, StatusCalculationType = type };
            userDb.EntityIUserCharacterCostumeLevelBonus.Add(row);
        }
        return row;
    }

    private static void AddBonusToRow(EntityIUserCharacterCostumeLevelBonus row, CostumeLevelBonusType type, int value)
    {
        switch (type)
        {
            case CostumeLevelBonusType.HP_ADD:
            case CostumeLevelBonusType.HP_MULTIPLY:
                row.Hp += value;
                break;
            case CostumeLevelBonusType.ATTACK_ADD:
            case CostumeLevelBonusType.ATTACK_MULTIPLY:
                row.Attack += value;
                break;
            case CostumeLevelBonusType.VITALITY_ADD:
            case CostumeLevelBonusType.VITALITY_MULTIPLY:
                row.Vitality += value;
                break;
            case CostumeLevelBonusType.AGILITY_ADD:
            case CostumeLevelBonusType.AGILITY_MULTIPLY:
                row.Agility += value;
                break;
            case CostumeLevelBonusType.CRITICAL_RATIO_ADD:
                row.CriticalRatio += value;
                break;
            case CostumeLevelBonusType.CRITICAL_ATTACK_ADD:
                row.CriticalAttack += value;
                break;
        }
    }
}
