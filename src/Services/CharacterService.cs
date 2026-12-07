using Grpc.Core;
using MariesWonderland.Constants;
using MariesWonderland.Data;
using MariesWonderland.Extensions;
using MariesWonderland.Helpers;
using MariesWonderland.Missions;
using MariesWonderland.Models.Entities;
using MariesWonderland.Proto.Character;

namespace MariesWonderland.Services;

public class CharacterService(DarkMasterMemoryDatabase masterDb, UserDataStore store, GameConfig gameConfig, MissionTracker missions, TimeProvider timeProvider)
    : MariesWonderland.Proto.Character.CharacterService.CharacterServiceBase
{
    private readonly DarkMasterMemoryDatabase _masterDb = masterDb;
    private readonly UserDataStore _store = store;
    private readonly GameConfig _gameConfig = gameConfig;
    private readonly MissionTracker _missions = missions;
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>
    /// Exalts (rebirths) a character <c>RebirthCount</c> more times. Each step costs the configured gold and its material
    /// group; nothing is spent unless every requested step can be paid for.
    /// </summary>
    public override Task<RebirthResponse> Rebirth(RebirthRequest request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);

        EntityMCharacterRebirth rebirthMaster = _masterDb.EntityMCharacterRebirth.FirstOrDefault(r => r.CharacterId == request.CharacterId)
            ?? throw GameError.Refuse(CharacterErrors.CannotBeExalted);

        if (!userDb.EntityIUserCharacter.Any(c => c.CharacterId == request.CharacterId))
        {
            throw GameError.Refuse(CharacterErrors.NotOwned);
        }

        if (request.RebirthCount < 1)
        {
            throw GameError.Refuse(CharacterErrors.InvalidExaltationCount);
        }

        EntityIUserCharacterRebirth? userRebirth = userDb.EntityIUserCharacterRebirth.FirstOrDefault(r => r.CharacterId == request.CharacterId);
        int currentCount = userRebirth?.RebirthCount ?? 0;
        int targetCount = currentCount + request.RebirthCount;

        List<EntityMCharacterRebirthStepGroup> steps = [];
        for (int count = currentCount; count < targetCount; count++)
        {
            EntityMCharacterRebirthStepGroup step = _masterDb.EntityMCharacterRebirthStepGroup.FirstOrDefault(
                s => s.CharacterRebirthStepGroupId == rebirthMaster.CharacterRebirthStepGroupId && s.BeforeRebirthCount == count)
                ?? throw GameError.Refuse(CharacterErrors.NoFurtherExaltation);
            steps.Add(step);
        }

        long totalGold = (long)_gameConfig.CharacterRebirthConsumeGold * steps.Count;
        EntityIUserConsumableItem? gold = userDb.EntityIUserConsumableItem.FirstOrDefault(c => c.ConsumableItemId == _gameConfig.ConsumableItemIdForGold);
        if (totalGold > 0 && (gold == null || gold.Count < totalGold))
        {
            throw GameError.Refuse(CharacterErrors.NotEnoughGold);
        }

        Dictionary<int, long> materialCostById = [];
        foreach (EntityMCharacterRebirthStepGroup step in steps)
        {
            foreach (EntityMCharacterRebirthMaterialGroup material in _masterDb.EntityMCharacterRebirthMaterialGroup.Where(m => m.CharacterRebirthMaterialGroupId == step.CharacterRebirthMaterialGroupId))
            {
                materialCostById[material.MaterialId] = materialCostById.GetValueOrDefault(material.MaterialId) + material.Count;
            }
        }

        foreach ((int materialId, long cost) in materialCostById)
        {
            EntityIUserMaterial? owned = userDb.EntityIUserMaterial.FirstOrDefault(m => m.MaterialId == materialId);
            if (owned == null || owned.Count < cost)
            {
                throw GameError.Refuse(CharacterErrors.NotEnoughMaterials);
            }
        }

        if (gold != null)
        {
            gold.Count -= (int)totalGold;
        }

        foreach ((int materialId, long cost) in materialCostById)
        {
            EntityIUserMaterial owned = userDb.EntityIUserMaterial.First(m => m.MaterialId == materialId);
            owned.Count -= (int)cost;
            if (owned.Count <= 0)
            {
                userDb.EntityIUserMaterial.Remove(owned);
            }
        }

        if (userRebirth == null)
        {
            userRebirth = new EntityIUserCharacterRebirth { UserId = userId, CharacterId = request.CharacterId };
            userDb.EntityIUserCharacterRebirth.Add(userRebirth);
        }

        userRebirth.RebirthCount = targetCount;

        _missions.EvaluateStates(userDb, _timeProvider.GetUtcNow().ToUnixTimeMilliseconds());

        return Task.FromResult(new RebirthResponse());
    }
}
