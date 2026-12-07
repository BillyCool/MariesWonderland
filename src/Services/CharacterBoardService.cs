using Grpc.Core;
using MariesWonderland.Constants;
using MariesWonderland.Data;
using MariesWonderland.Extensions;
using MariesWonderland.Helpers;
using MariesWonderland.Missions;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.CharacterBoard;

namespace MariesWonderland.Services;

public class CharacterBoardService(DarkMasterMemoryDatabase masterDb, UserDataStore store, MissionTracker missions, TimeProvider timeProvider)
    : MariesWonderland.Proto.CharacterBoard.CharacterboardService.CharacterboardServiceBase
{
    private readonly DarkMasterMemoryDatabase _masterDb = masterDb;
    private readonly UserDataStore _store = store;
    private readonly MissionTracker _missions = missions;
    private readonly TimeProvider _timeProvider = timeProvider;

    private const int FirstReleaseRank = 1;

    /// <summary>
    /// Unlocks character board panels: deducts material costs, sets release bits, and applies stat/ability effects.
    /// A panel needs its parent panel released (before or in the same request), a board after the first needs the
    /// previous board of its slab fully released, and the whole request must be affordable; otherwise nothing changes.
    /// </summary>
    public override Task<ReleasePanelResponse> ReleasePanel(ReleasePanelRequest request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);

        List<EntityMCharacterBoardPanel> panelsToRelease = [];
        foreach (int panelId in request.CharacterBoardPanelId.Distinct())
        {
            EntityMCharacterBoardPanel panel = FindPanel(panelId) ?? throw GameError.Refuse(CharacterBoardErrors.UnknownPanel);
            if (!IsPanelReleased(userDb, panel))
            {
                panelsToRelease.Add(panel);
            }
        }

        HashSet<int> panelIdsToRelease = [.. panelsToRelease.Select(p => p.CharacterBoardPanelId)];
        foreach (EntityMCharacterBoardPanel panel in panelsToRelease)
        {
            EnsureBoardAndParentAreReleased(userDb, panel, panelIdsToRelease);
        }

        EnsureCostsAreAffordable(userDb, panelsToRelease);

        Dictionary<int, int> newPanelsByGroup = [];
        foreach (EntityMCharacterBoardPanel panel in panelsToRelease)
        {
            SetReleaseBit(userDb, panel);
            ConsumeCosts(userDb, panel);
            ApplyEffects(userDb, panel);

            int groupId = _masterDb.EntityMCharacterBoard.FirstOrDefault(b => b.CharacterBoardId == panel.CharacterBoardId)?.CharacterBoardGroupId ?? 0;
            if (groupId != 0)
            {
                newPanelsByGroup[groupId] = newPanelsByGroup.GetValueOrDefault(groupId) + 1;
            }
        }

        long nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        foreach ((int groupId, int panels) in newPanelsByGroup)
        {
            _missions.RecordBoardPanels(userDb, groupId, panels, nowMs);
        }

        return Task.FromResult(new ReleasePanelResponse());
    }

    private EntityMCharacterBoardPanel? FindPanel(int panelId)
    {
        foreach (EntityMCharacterBoardPanel panel in _masterDb.EntityMCharacterBoardPanel)
        {
            if (panel.CharacterBoardPanelId == panelId)
            {
                return panel;
            }
        }

        return null;
    }

    /// <summary>Whether the panel's release bit is set on the user's board.</summary>
    private static bool IsPanelReleased(DarkUserMemoryDatabase userDb, EntityMCharacterBoardPanel panel)
    {
        EntityIUserCharacterBoard? board = userDb.EntityIUserCharacterBoard.FirstOrDefault(b => b.CharacterBoardId == panel.CharacterBoardId);
        return board != null && ReadReleaseBit(board, panel) != 0;
    }

    /// <summary>The panel's own bit (0 when clear) from the four packed release fields, 32 panels each.</summary>
    private static int ReadReleaseBit(EntityIUserCharacterBoard board, EntityMCharacterBoardPanel panel)
    {
        int mask = 1 << ((panel.SortOrder - 1) % 32);
        int field = ((panel.SortOrder - 1) / 32) switch
        {
            0 => board.PanelReleaseBit1,
            1 => board.PanelReleaseBit2,
            2 => board.PanelReleaseBit3,
            3 => board.PanelReleaseBit4,
            _ => 0
        };

        return field & mask;
    }

    /// <summary>
    /// A panel's parent must be released or released in the same request. A board of rank 2 or 3 opens only once every
    /// panel of the slab's previous board is released (or the user already has a row for it).
    /// </summary>
    private void EnsureBoardAndParentAreReleased(DarkUserMemoryDatabase userDb, EntityMCharacterBoardPanel panel, HashSet<int> panelIdsToRelease)
    {
        if (panel.ParentCharacterBoardPanelId != 0 && !panelIdsToRelease.Contains(panel.ParentCharacterBoardPanelId))
        {
            EntityMCharacterBoardPanel parent = FindPanel(panel.ParentCharacterBoardPanelId) ?? throw GameError.Refuse(CharacterBoardErrors.ParentPanelNotReleased);
            if (!IsPanelReleased(userDb, parent))
            {
                throw GameError.Refuse(CharacterBoardErrors.ParentPanelNotReleased);
            }
        }

        EntityMCharacterBoard? board = _masterDb.EntityMCharacterBoard.FirstOrDefault(b => b.CharacterBoardId == panel.CharacterBoardId);
        if (board == null || board.ReleaseRank <= FirstReleaseRank || userDb.EntityIUserCharacterBoard.Any(b => b.CharacterBoardId == board.CharacterBoardId))
        {
            return;
        }

        EntityMCharacterBoard previousBoard = _masterDb.EntityMCharacterBoard.FirstOrDefault(
            b => b.CharacterBoardGroupId == board.CharacterBoardGroupId && b.ReleaseRank == board.ReleaseRank - 1)
            ?? throw GameError.Refuse(CharacterBoardErrors.PreviousBoardNotComplete);
        foreach (EntityMCharacterBoardPanel previousPanel in _masterDb.EntityMCharacterBoardPanel)
        {
            if (previousPanel.CharacterBoardId == previousBoard.CharacterBoardId
                && !panelIdsToRelease.Contains(previousPanel.CharacterBoardPanelId)
                && !IsPanelReleased(userDb, previousPanel))
            {
                throw GameError.Refuse(CharacterBoardErrors.PreviousBoardNotComplete);
            }
        }
    }

    /// <summary>The sum of every requested panel's costs must be held; the client checks the same total.</summary>
    private void EnsureCostsAreAffordable(DarkUserMemoryDatabase userDb, List<EntityMCharacterBoardPanel> panels)
    {
        Dictionary<(PossessionType PossessionType, int PossessionId), long> totalCostByPossession = [];
        foreach (EntityMCharacterBoardPanel panel in panels)
        {
            foreach (EntityMCharacterBoardPanelReleasePossessionGroup cost in _masterDb.EntityMCharacterBoardPanelReleasePossessionGroup)
            {
                if (cost.CharacterBoardPanelReleasePossessionGroupId == panel.CharacterBoardPanelReleasePossessionGroupId)
                {
                    (PossessionType, int) key = (cost.PossessionType, cost.PossessionId);
                    totalCostByPossession[key] = totalCostByPossession.GetValueOrDefault(key) + cost.Count;
                }
            }
        }

        foreach (((PossessionType possessionType, int possessionId), long totalCost) in totalCostByPossession)
        {
            long held = possessionType switch
            {
                PossessionType.MATERIAL => userDb.EntityIUserMaterial.FirstOrDefault(m => m.MaterialId == possessionId)?.Count ?? 0,
                PossessionType.CONSUMABLE_ITEM => userDb.EntityIUserConsumableItem.FirstOrDefault(c => c.ConsumableItemId == possessionId)?.Count ?? 0,
                PossessionType.PAID_GEM => userDb.EntityIUserGem.FirstOrDefault()?.PaidGem ?? 0,
                PossessionType.FREE_GEM => userDb.EntityIUserGem.FirstOrDefault()?.FreeGem ?? 0,
                _ => long.MaxValue
            };

            if (held < totalCost)
            {
                throw GameError.Refuse(CharacterBoardErrors.NotEnoughToRelease);
            }
        }
    }

    /// <summary>Deducts the material/gem costs required to release a character board panel.</summary>
    private void ConsumeCosts(DarkUserMemoryDatabase userDb, EntityMCharacterBoardPanel panel)
    {
        foreach (EntityMCharacterBoardPanelReleasePossessionGroup cost in _masterDb.EntityMCharacterBoardPanelReleasePossessionGroup)
        {
            if (cost.CharacterBoardPanelReleasePossessionGroupId != panel.CharacterBoardPanelReleasePossessionGroupId)
            {
                continue;
            }

            DeductPossession(userDb, cost.PossessionType, cost.PossessionId, cost.Count);
        }
    }

    /// <summary>Subtracts a possession (material, consumable, or gem) from the user's inventory.</summary>
    private static void DeductPossession(DarkUserMemoryDatabase userDb, PossessionType possessionType, int possessionId, int count)
    {
        switch (possessionType)
        {
            case PossessionType.MATERIAL:
            {
                EntityIUserMaterial? mat = null;
                foreach (EntityIUserMaterial m in userDb.EntityIUserMaterial)
                {
                    if (m.MaterialId == possessionId)
                    {
                        mat = m;
                        break;
                    }
                }

                if (mat != null)
                {
                    mat.Count -= count;
                    if (mat.Count <= 0)
                    {
                        userDb.EntityIUserMaterial.Remove(mat);
                    }
                }
                break;
            }
            case PossessionType.CONSUMABLE_ITEM:
            {
                EntityIUserConsumableItem? item = null;
                foreach (EntityIUserConsumableItem ci in userDb.EntityIUserConsumableItem)
                {
                    if (ci.ConsumableItemId == possessionId)
                    {
                        item = ci;
                        break;
                    }
                }

                if (item != null)
                {
                    item.Count -= count;
                    if (item.Count <= 0)
                    {
                        userDb.EntityIUserConsumableItem.Remove(item);
                    }
                }
                break;
            }
            case PossessionType.PAID_GEM:
            {
                EntityIUserGem? gem = userDb.EntityIUserGem.Count > 0 ? userDb.EntityIUserGem[0] : null;
                if (gem != null)
                {
                    gem.PaidGem -= count;
                }
                break;
            }
            case PossessionType.FREE_GEM:
            {
                EntityIUserGem? gem = userDb.EntityIUserGem.Count > 0 ? userDb.EntityIUserGem[0] : null;
                if (gem != null)
                {
                    gem.FreeGem -= count;
                }
                break;
            }
        }
    }

    /// <summary>Sets the panel's release bit on the user's board (a board row is created on the first release).</summary>
    private static void SetReleaseBit(DarkUserMemoryDatabase userDb, EntityMCharacterBoardPanel panel)
    {
        EntityIUserCharacterBoard? board = userDb.EntityIUserCharacterBoard.FirstOrDefault(b => b.CharacterBoardId == panel.CharacterBoardId);
        if (board == null)
        {
            board = new EntityIUserCharacterBoard
            {
                UserId = userDb.UserId,
                CharacterBoardId = panel.CharacterBoardId
            };
            userDb.EntityIUserCharacterBoard.Add(board);
        }

        int mask = 1 << ((panel.SortOrder - 1) % 32);
        switch ((panel.SortOrder - 1) / 32)
        {
            case 0:
                board.PanelReleaseBit1 |= mask;
                break;
            case 1:
                board.PanelReleaseBit2 |= mask;
                break;
            case 2:
                board.PanelReleaseBit3 |= mask;
                break;
            case 3:
                board.PanelReleaseBit4 |= mask;
                break;
        }
    }

    /// <summary>Applies the panel's release effects (ability unlocks or stat boosts) to the character.</summary>
    private void ApplyEffects(DarkUserMemoryDatabase userDb, EntityMCharacterBoardPanel panel)
    {
        foreach (EntityMCharacterBoardPanelReleaseEffectGroup eff in _masterDb.EntityMCharacterBoardPanelReleaseEffectGroup)
        {
            if (eff.CharacterBoardPanelReleaseEffectGroupId != panel.CharacterBoardPanelReleaseEffectGroupId)
            {
                continue;
            }

            switch (eff.CharacterBoardEffectType)
            {
                case CharacterBoardEffectType.ABILITY:
                    ApplyAbilityEffect(userDb, eff);
                    break;
                case CharacterBoardEffectType.STATUS_UP:
                    ApplyStatusUpEffect(userDb, eff);
                    break;
            }
        }
    }

    /// <summary>Grants or levels up a character ability from a board panel release, capped by the master-defined max level.</summary>
    private void ApplyAbilityEffect(DarkUserMemoryDatabase userDb, EntityMCharacterBoardPanelReleaseEffectGroup eff)
    {
        EntityMCharacterBoardAbility? ability = null;
        foreach (EntityMCharacterBoardAbility a in _masterDb.EntityMCharacterBoardAbility)
        {
            if (a.CharacterBoardAbilityId == eff.CharacterBoardEffectId)
            {
                ability = a;
                break;
            }
        }

        if (ability == null)
        {
            return;
        }

        int characterId = ResolveCharacterId(ability.CharacterBoardEffectTargetGroupId);
        if (characterId == 0)
        {
            return;
        }

        // Find or create ability state
        EntityIUserCharacterBoardAbility? state = null;
        foreach (EntityIUserCharacterBoardAbility a in userDb.EntityIUserCharacterBoardAbility)
        {
            if (a.CharacterId == characterId && a.AbilityId == ability.AbilityId)
            {
                state = a;
                break;
            }
        }

        if (state == null)
        {
            state = new EntityIUserCharacterBoardAbility
            {
                UserId = userDb.UserId,
                CharacterId = characterId,
                AbilityId = ability.AbilityId,
                Level = 0
            };
            userDb.EntityIUserCharacterBoardAbility.Add(state);
        }

        state.Level += eff.EffectValue;

        // Clamp to max level if defined
        foreach (EntityMCharacterBoardAbilityMaxLevel maxLvl in _masterDb.EntityMCharacterBoardAbilityMaxLevel)
        {
            if (maxLvl.CharacterId == characterId && maxLvl.AbilityId == ability.AbilityId)
            {
                if (state.Level > maxLvl.MaxLevel)
                {
                    state.Level = maxLvl.MaxLevel;
                }
                break;
            }
        }
    }

    /// <summary>Applies a stat increase (HP, ATK, AGI, VIT, CRIT) to a character from a board panel release.</summary>
    private void ApplyStatusUpEffect(DarkUserMemoryDatabase userDb, EntityMCharacterBoardPanelReleaseEffectGroup eff)
    {
        EntityMCharacterBoardStatusUp? statusUp = null;
        foreach (EntityMCharacterBoardStatusUp s in _masterDb.EntityMCharacterBoardStatusUp)
        {
            if (s.CharacterBoardStatusUpId == eff.CharacterBoardEffectId)
            {
                statusUp = s;
                break;
            }
        }

        if (statusUp == null)
        {
            return;
        }

        int characterId = ResolveCharacterId(statusUp.CharacterBoardEffectTargetGroupId);
        if (characterId == 0)
        {
            return;
        }

        StatusCalculationType calcType = StatusUpTypeToCalcType(statusUp.CharacterBoardStatusUpType);

        // Find or create status up state
        EntityIUserCharacterBoardStatusUp? state = null;
        foreach (EntityIUserCharacterBoardStatusUp s in userDb.EntityIUserCharacterBoardStatusUp)
        {
            if (s.CharacterId == characterId && s.StatusCalculationType == calcType)
            {
                state = s;
                break;
            }
        }

        if (state == null)
        {
            state = new EntityIUserCharacterBoardStatusUp
            {
                UserId = userDb.UserId,
                CharacterId = characterId,
                StatusCalculationType = calcType
            };
            userDb.EntityIUserCharacterBoardStatusUp.Add(state);
        }

        switch (statusUp.CharacterBoardStatusUpType)
        {
            case CharacterBoardStatusUpType.AGILITY_ADD:
            case CharacterBoardStatusUpType.AGILITY_MULTIPLY:
                state.Agility += eff.EffectValue;
                break;
            case CharacterBoardStatusUpType.ATTACK_ADD:
            case CharacterBoardStatusUpType.ATTACK_MULTIPLY:
                state.Attack += eff.EffectValue;
                break;
            case CharacterBoardStatusUpType.CRITICAL_ATTACK_ADD:
                state.CriticalAttack += eff.EffectValue;
                break;
            case CharacterBoardStatusUpType.CRITICAL_RATIO_ADD:
                state.CriticalRatio += eff.EffectValue;
                break;
            case CharacterBoardStatusUpType.HP_ADD:
            case CharacterBoardStatusUpType.HP_MULTIPLY:
                state.Hp += eff.EffectValue;
                break;
            case CharacterBoardStatusUpType.VITALITY_ADD:
            case CharacterBoardStatusUpType.VITALITY_MULTIPLY:
                state.Vitality += eff.EffectValue;
                break;
        }
    }

    /// <summary>Resolves a CharacterBoardEffectTargetGroupId to its target character ID.</summary>
    private int ResolveCharacterId(int targetGroupId)
    {
        foreach (EntityMCharacterBoardEffectTargetGroup t in _masterDb.EntityMCharacterBoardEffectTargetGroup)
        {
            if (t.CharacterBoardEffectTargetGroupId == targetGroupId && t.TargetValue != 0)
            {
                return t.TargetValue;
            }
        }
        return 0;
    }

    /// <summary>Maps a CharacterBoardStatusUpType to its calculation type (ADD or MULTIPLY).</summary>
    private static StatusCalculationType StatusUpTypeToCalcType(CharacterBoardStatusUpType statusUpType)
    {
        return statusUpType switch
        {
            CharacterBoardStatusUpType.AGILITY_MULTIPLY or
            CharacterBoardStatusUpType.ATTACK_MULTIPLY or
            CharacterBoardStatusUpType.HP_MULTIPLY or
            CharacterBoardStatusUpType.VITALITY_MULTIPLY => StatusCalculationType.MULTIPLY,
            _ => StatusCalculationType.ADD
        };
    }
}
