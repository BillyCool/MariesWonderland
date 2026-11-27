using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;

namespace MariesWonderland.Helpers;

/// <summary>
/// Central handler for granting possessions to users. Consolidates the PossessionType switch
/// logic that was duplicated across QuestService, GachaService, RewardService, and TutorialService.
/// </summary>
public static class PossessionHelper
{
    /// <summary>
    /// Grants a possession to the user by type, delegating to type-specific handlers.
    /// </summary>
    public static void GrantPossession(DarkUserMemoryDatabase userDb, PossessionType type, int id, int count, DarkMasterMemoryDatabase masterDb, long nowMs)
    {
        switch (type)
        {
            case PossessionType.FREE_GEM:
                userDb.EntityIUserGem[0].FreeGem += count;
                break;
            case PossessionType.PAID_GEM:
                userDb.EntityIUserGem[0].PaidGem += count;
                break;
            case PossessionType.MATERIAL:
                {
                    EntityIUserMaterial? mat = userDb.EntityIUserMaterial.FirstOrDefault(m => m.MaterialId == id);
                    if (mat == null)
                        userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = userDb.UserId, MaterialId = id, Count = count, FirstAcquisitionDatetime = nowMs });
                    else
                        mat.Count += count;
                    PieceConversionHelper.ConvertIfEnough(userDb, id, nowMs);
                    break;
                }
            case PossessionType.CONSUMABLE_ITEM:
                {
                    EntityIUserConsumableItem? item = userDb.EntityIUserConsumableItem.FirstOrDefault(c => c.ConsumableItemId == id);
                    if (item == null)
                        userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = userDb.UserId, ConsumableItemId = id, Count = count, FirstAcquisitionDatetime = nowMs });
                    else
                        item.Count += count;
                    break;
                }
            case PossessionType.IMPORTANT_ITEM:
                {
                    EntityIUserImportantItem? item = userDb.EntityIUserImportantItem.FirstOrDefault(c => c.ImportantItemId == id);
                    if (item == null)
                        userDb.EntityIUserImportantItem.Add(new EntityIUserImportantItem { UserId = userDb.UserId, ImportantItemId = id, Count = count, FirstAcquisitionDatetime = nowMs });
                    else
                        item.Count += count;
                    break;
                }
            // Mission pass points: the possession id is the pass. Points keep counting past the last level.
            case PossessionType.MISSION_PASS_POINT:
                {
                    EntityIUserMissionPassPoint? pass = userDb.EntityIUserMissionPassPoint.FirstOrDefault(p => p.MissionPassId == id);
                    if (pass == null)
                        userDb.EntityIUserMissionPassPoint.Add(new EntityIUserMissionPassPoint { UserId = userDb.UserId, MissionPassId = id, Point = count });
                    else
                        pass.Point += count;
                    break;
                }
            case PossessionType.PREMIUM_ITEM:
                {
                    EntityIUserPremiumItem? item = userDb.EntityIUserPremiumItem.FirstOrDefault(p => p.PremiumItemId == id);
                    if (item == null)
                        userDb.EntityIUserPremiumItem.Add(new EntityIUserPremiumItem { UserId = userDb.UserId, PremiumItemId = id, AcquisitionDatetime = nowMs });
                    else
                        item.AcquisitionDatetime = nowMs;
                    break;
                }
            case PossessionType.WEAPON:
            case PossessionType.WEAPON_ENHANCED:
                for (int i = 0; i < count; i++)
                {
                    WeaponHelper.GrantWeapon(userDb, id, masterDb, nowMs);
                }
                break;
            case PossessionType.COSTUME:
                GrantCostume(userDb, id, masterDb, nowMs);
                break;
            // An enhanced costume or companion: the id is an m_*_enhanced row, naming the item and the state it comes in.
            case PossessionType.COSTUME_ENHANCED:
                GrantEnhancedCostume(userDb, id, masterDb, nowMs);
                break;
            case PossessionType.COMPANION:
                GrantCompanion(userDb, id, nowMs);
                break;
            case PossessionType.COMPANION_ENHANCED:
                EntityMCompanionEnhanced? enhancedCompanion = masterDb.EntityMCompanionEnhanced.FirstOrDefault(c => c.CompanionEnhancedId == id);
                GrantCompanion(userDb, enhancedCompanion?.CompanionId ?? id, nowMs, enhancedCompanion?.Level ?? 1);
                break;
            case PossessionType.PARTS:
            case PossessionType.PARTS_ENHANCED:
                for (int i = 0; i < count; i++)
                {
                    GrantParts(userDb, id, masterDb, nowMs);
                }
                break;
            case PossessionType.THOUGHT:
                for (int i = 0; i < count; i++)
                {
                    userDb.EntityIUserThought.Add(new EntityIUserThought { UserId = userDb.UserId, UserThoughtUuid = Guid.NewGuid().ToString(), ThoughtId = id, AcquisitionDatetime = nowMs });
                }
                break;
        }
    }

    /// <summary>
    /// Grants a costume to the user, unlocking the associated character if not already owned.
    /// Skips if the costume is already owned.
    /// </summary>
    public static void GrantCostume(DarkUserMemoryDatabase userDb, int costumeId, DarkMasterMemoryDatabase masterDb, long nowMs)
    {
        if (userDb.EntityIUserCostume.Any(c => c.CostumeId == costumeId))
        {
            return;
        }

        string uuid = Guid.NewGuid().ToString();

        userDb.EntityIUserCostume.Add(new EntityIUserCostume
        {
            UserId = userDb.UserId,
            UserCostumeUuid = uuid,
            CostumeId = costumeId,
            Level = 1,
            HeadupDisplayViewId = 1,
            AcquisitionDatetime = nowMs
        });

        // Auto-unlock the character tied to this costume if not already owned
        EntityMCostume? masterCostume = masterDb.EntityMCostume.FirstOrDefault(c => c.CostumeId == costumeId);
        if (masterCostume != null && !userDb.EntityIUserCharacter.Any(c => c.CharacterId == masterCostume.CharacterId))
            userDb.EntityIUserCharacter.Add(new EntityIUserCharacter { UserId = userDb.UserId, CharacterId = masterCostume.CharacterId, Level = 1 });

        userDb.EntityIUserCostumeActiveSkill.Add(new EntityIUserCostumeActiveSkill { UserId = userDb.UserId, UserCostumeUuid = uuid, Level = 1, AcquisitionDatetime = nowMs });
        Costumes.CostumeLevelBonusHelper.ReleaseReachedTiers(masterDb, userDb, costumeId, 1, confirmed: true);
    }

    /// <summary>
    /// Grants an enhanced costume (<c>m_costume_enhanced</c>): the costume at the row's level, limit breaks, skill level
    /// and awakening (each awakening step's effect applied). An owned costume is left as it is, like a plain grant.
    /// </summary>
    public static void GrantEnhancedCostume(DarkUserMemoryDatabase userDb, int costumeEnhancedId, DarkMasterMemoryDatabase masterDb, long nowMs)
    {
        EntityMCostumeEnhanced? enhanced = masterDb.EntityMCostumeEnhanced.FirstOrDefault(c => c.CostumeEnhancedId == costumeEnhancedId);
        int costumeId = enhanced?.CostumeId ?? costumeEnhancedId;
        if (enhanced == null || userDb.EntityIUserCostume.Any(c => c.CostumeId == costumeId))
        {
            GrantCostume(userDb, costumeId, masterDb, nowMs);
            return;
        }

        GrantCostume(userDb, costumeId, masterDb, nowMs);
        EntityIUserCostume costume = userDb.EntityIUserCostume.First(c => c.CostumeId == costumeId);
        costume.LimitBreakCount = enhanced.LimitBreakCount;
        costume.Level = Math.Max(enhanced.Level, 1);
        costume.Exp = CostumeExpForLevel(masterDb, costumeId, costume.Level);
        Costumes.CostumeLevelBonusHelper.ReleaseReachedTiers(masterDb, userDb, costumeId, costume.Level, confirmed: true);
        EntityIUserCostumeActiveSkill? skill = userDb.EntityIUserCostumeActiveSkill.FirstOrDefault(s => s.UserCostumeUuid == costume.UserCostumeUuid);
        if (skill != null)
        {
            skill.Level = Math.Max(enhanced.ActiveSkillLevel, 1);
        }

        for (int step = 1; step <= enhanced.AwakenCount; step++)
        {
            costume.AwakenCount = step;
            Costumes.CostumeAwakenHelper.ApplyStep(masterDb, userDb, costume, step, nowMs);
        }
    }

    /// <summary>The EXP a costume of its rarity needs to be at <paramref name="level"/> (0 at level 1 or when unknown).</summary>
    private static int CostumeExpForLevel(DarkMasterMemoryDatabase masterDb, int costumeId, int level)
    {
        EntityMCostume? costume = masterDb.EntityMCostume.FirstOrDefault(c => c.CostumeId == costumeId);
        EntityMCostumeRarity? rarity = costume == null ? null : masterDb.EntityMCostumeRarity.FirstOrDefault(r => r.RarityType == costume.RarityType);
        if (rarity == null || level <= 1)
        {
            return 0;
        }

        return masterDb.EntityMNumericalParameterMap
            .FirstOrDefault(p => p.NumericalParameterMapId == rarity.RequiredExpForLevelUpNumericalParameterMapId && p.ParameterKey == level)?.ParameterValue ?? 0;
    }

    /// <summary>
    /// Grants a companion to the user. Skips if the companion is already owned.
    /// </summary>
    public static void GrantCompanion(DarkUserMemoryDatabase userDb, int companionId, long nowMs, int level = 1)
    {
        if (userDb.EntityIUserCompanion.Any(c => c.CompanionId == companionId)) return;

        userDb.EntityIUserCompanion.Add(new EntityIUserCompanion
        {
            UserId = userDb.UserId,
            UserCompanionUuid = Guid.NewGuid().ToString(),
            CompanionId = companionId,
            Level = level,
            HeadupDisplayViewId = 1,
            AcquisitionDatetime = nowMs
        });
    }

    /// <summary>
    /// Grants a single Parts item to the user.
    /// </summary>
    public static void GrantParts(DarkUserMemoryDatabase userDb, int partsId, DarkMasterMemoryDatabase masterDb, long nowMs, MemoirTable? memoirs = null, Random? random = null)
    {
        EntityMParts? partsDef = masterDb.EntityMParts.FirstOrDefault(p => p.PartsId == partsId);
        CreateGrantedParts(userDb, partsDef, partsId, nowMs, memoirs ?? MemoirTable.Default, random ?? Random.Shared);
    }

    /// <summary>
    /// Grants a quest-drop memoir or auto-sells it into gold when the user's rules match the rolled rarity and rank.
    /// The drop rolls its grade (the "rank") by its rarity's odds, whatever grade the drop table names.
    /// </summary>
    public static (int GrantedPartsId, bool IsAutoSold, EntityIUserParts? Granted) GrantOrSellPartsDrop(
        DarkUserMemoryDatabase userDb,
        int requestedPartsId,
        DarkMasterMemoryDatabase masterDb,
        int goldConsumableItemId,
        ISet<int> autoSaleRaritySet,
        ISet<int> autoSaleRankSet,
        long nowMs,
        MemoirTable? memoirs = null,
        Random? random = null)
    {
        memoirs ??= MemoirTable.Default;
        random ??= Random.Shared;
        EntityMParts? grantedParts = ResolveDroppedGrade(requestedPartsId, masterDb, memoirs, random);
        if (grantedParts == null)
        {
            return (requestedPartsId, false, CreateGrantedParts(userDb, null, requestedPartsId, nowMs, memoirs, random));
        }

        bool shouldAutoSell = autoSaleRaritySet.Contains((int)grantedParts.RarityType)
            && autoSaleRankSet.Contains(grantedParts.PartsInitialLotteryId);

        int sellPrice = shouldAutoSell ? ResolvePartsSellPrice(masterDb, grantedParts.RarityType, 1) : 0;
        if (sellPrice > 0)
        {
            GrantPossession(userDb, PossessionType.CONSUMABLE_ITEM, goldConsumableItemId, sellPrice, masterDb, nowMs);
            return (grantedParts.PartsId, true, null);
        }

        return (grantedParts.PartsId, false, CreateGrantedParts(userDb, grantedParts, grantedParts.PartsId, nowMs, memoirs, random));
    }

    /// <summary>
    /// The memoir variant a drop turns into: the same memoir and rarity, at a grade rolled by the rarity's odds. A rarity
    /// with no odds, or a memoir without that grade, keeps the dropped one.
    /// </summary>
    private static EntityMParts? ResolveDroppedGrade(int requestedPartsId, DarkMasterMemoryDatabase masterDb, MemoirTable memoirs, Random random)
    {
        EntityMParts? requested = masterDb.EntityMParts.FirstOrDefault(p => p.PartsId == requestedPartsId);
        if (requested == null)
        {
            return null;
        }

        int grade = memoirs.RollGrade(requested.RarityType, random);
        if (grade == 0)
        {
            return requested;
        }

        return masterDb.EntityMParts.FirstOrDefault(p => p.PartsGroupId == requested.PartsGroupId
            && p.RarityType == requested.RarityType && p.PartsInitialLotteryId == grade) ?? requested;
    }

    private static EntityIUserParts CreateGrantedParts(DarkUserMemoryDatabase userDb, EntityMParts? partsDef, int partsId, long nowMs, MemoirTable memoirs, Random random)
    {
        int mainStatId = 0;
        if (partsDef != null)
        {
            int groupId = partsDef.PartsStatusMainLotteryGroupId;
            if (groupId > 0)
            {
                int tier = groupId / 10;
                int category = groupId % 10;
                mainStatId = (category - 1) * 4 + tier;
            }

            if (!userDb.EntityIUserPartsGroupNote.Any(n => n.PartsGroupId == partsDef.PartsGroupId))
            {
                userDb.EntityIUserPartsGroupNote.Add(new EntityIUserPartsGroupNote
                {
                    UserId = userDb.UserId,
                    PartsGroupId = partsDef.PartsGroupId,
                    FirstAcquisitionDatetime = nowMs
                });
            }
        }

        EntityIUserParts parts = new()
        {
            UserId = userDb.UserId,
            UserPartsUuid = Guid.NewGuid().ToString(),
            PartsId = partsId,
            Level = 1,
            PartsStatusMainId = mainStatId,
            AcquisitionDatetime = nowMs
        };
        userDb.EntityIUserParts.Add(parts);

        if (partsDef != null)
        {
            MemoirSubStatusHelper.AddStartingSubStatuses(userDb, parts, partsDef, memoirs, random);
        }

        return parts;
    }

    private static int ResolvePartsSellPrice(DarkMasterMemoryDatabase masterDb, RarityType rarityType, int level)
    {
        EntityMPartsRarity? rarityRow = masterDb.EntityMPartsRarity.FirstOrDefault(r => r.RarityType == rarityType);
        if (rarityRow == null || rarityRow.SellPriceNumericalFunctionId == 0)
        {
            return 0;
        }

        return NumericalFunctionHelper.EvaluateFunction(masterDb, rarityRow.SellPriceNumericalFunctionId, level);
    }
}
