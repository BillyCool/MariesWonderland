using MariesWonderland.Data;
using MariesWonderland.Helpers;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;

namespace MariesWonderland.Costumes;

/// <summary>
/// What one costume awakening step gives (<c>m_costume_awaken_effect_group</c>): a stat boost, an ability (read from
/// the awaken count, nothing to write) or a debris. Used by the Awaken call and by a costume granted already awakened
/// (an enhanced costume reward).
/// </summary>
public static class CostumeAwakenHelper
{
    /// <summary>Applies the effect of awakening step <paramref name="step"/> to the costume (its awaken count is the caller's).</summary>
    public static void ApplyStep(DarkMasterMemoryDatabase masterDb, DarkUserMemoryDatabase userDb, EntityIUserCostume costume, int step, long nowMs)
    {
        EntityMCostumeAwaken? awakenRow = masterDb.EntityMCostumeAwaken.FirstOrDefault(a => a.CostumeId == costume.CostumeId);
        if (awakenRow == null)
        {
            return;
        }

        EntityMCostumeAwakenEffectGroup? effect = masterDb.EntityMCostumeAwakenEffectGroup
            .FirstOrDefault(eg => eg.CostumeAwakenEffectGroupId == awakenRow.CostumeAwakenEffectGroupId && eg.AwakenStep == step);
        switch (effect?.CostumeAwakenEffectType)
        {
            case CostumeAwakenEffectType.STATUS_UP:
                ApplyStatusUp(masterDb, userDb, costume.UserCostumeUuid, effect.CostumeAwakenEffectId);
                break;
            case CostumeAwakenEffectType.ITEM_ACQUIRE:
                ApplyItemAcquire(masterDb, userDb, effect.CostumeAwakenEffectId, nowMs);
                break;
        }
    }

    /// <summary>Adds an awakening's stat bonuses (HP, ATK, VIT, AGI, CRIT...) to the costume's awaken status rows.</summary>
    private static void ApplyStatusUp(DarkMasterMemoryDatabase masterDb, DarkUserMemoryDatabase userDb, string userCostumeUuid, int statusUpGroupId)
    {
        foreach (EntityMCostumeAwakenStatusUpGroup row in masterDb.EntityMCostumeAwakenStatusUpGroup)
        {
            if (row.CostumeAwakenStatusUpGroupId != statusUpGroupId)
            {
                continue;
            }

            EntityIUserCostumeAwakenStatusUp? state = null;
            foreach (EntityIUserCostumeAwakenStatusUp s in userDb.EntityIUserCostumeAwakenStatusUp)
            {
                if (s.UserCostumeUuid == userCostumeUuid && s.StatusCalculationType == row.StatusCalculationType)
                {
                    state = s;
                    break;
                }
            }

            if (state == null)
            {
                state = new EntityIUserCostumeAwakenStatusUp
                {
                    UserId = userDb.UserId,
                    UserCostumeUuid = userCostumeUuid,
                    StatusCalculationType = row.StatusCalculationType,
                };
                userDb.EntityIUserCostumeAwakenStatusUp.Add(state);
            }

            switch (row.StatusKindType)
            {
                case StatusKindType.HP:
                    state.Hp += row.EffectValue;
                    break;
                case StatusKindType.ATTACK:
                    state.Attack += row.EffectValue;
                    break;
                case StatusKindType.VITALITY:
                    state.Vitality += row.EffectValue;
                    break;
                case StatusKindType.AGILITY:
                    state.Agility += row.EffectValue;
                    break;
                case StatusKindType.CRITICAL_RATIO:
                    state.CriticalRatio += row.EffectValue;
                    break;
                case StatusKindType.CRITICAL_ATTACK:
                    state.CriticalAttack += row.EffectValue;
                    break;
            }
        }
    }

    /// <summary>Grants the debris an awakening gives.</summary>
    private static void ApplyItemAcquire(DarkMasterMemoryDatabase masterDb, DarkUserMemoryDatabase userDb, int itemAcquireId, long nowMs)
    {
        EntityMCostumeAwakenItemAcquire? acq = null;
        foreach (EntityMCostumeAwakenItemAcquire a in masterDb.EntityMCostumeAwakenItemAcquire)
        {
            if (a.CostumeAwakenItemAcquireId == itemAcquireId)
            {
                acq = a;
                break;
            }
        }

        if (acq == null)
        {
            return;
        }

        PossessionHelper.GrantPossession(userDb, PossessionType.THOUGHT, acq.PossessionId, 1, masterDb, nowMs);
    }
}
