using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using MariesWonderland.Data;
using MariesWonderland.Extensions;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.CharacterViewer;

namespace MariesWonderland.Services;

public class CharacterViewerService(UserDataStore store, DarkMasterMemoryDatabase masterDb, TimeProvider timeProvider)
    : MariesWonderland.Proto.CharacterViewer.CharacterviewerService.CharacterviewerServiceBase
{
    private readonly UserDataStore _store = store;
    private readonly DarkMasterMemoryDatabase _masterDb = masterDb;
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>
    /// Opens the character viewer: tracks the fields whose quest clear condition is met and answers with the ones released
    /// by this call only. The client shows a "Field Unlocked" notice for every id in the answer, so a field already
    /// tracked must not be sent again (it was sent on every open, with a notice for every field).
    /// </summary>
    public override Task<CharacterViewerTopResponse> CharacterViewerTop(Empty request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);

        Dictionary<int, long> conditionToQuestId = BuildConditionQuestMap();

        // Collect cleared quest IDs to evaluate unlock prerequisites
        HashSet<int> clearedQuests = [];
        foreach (EntityIUserQuest quest in userDb.EntityIUserQuest)
        {
            if (quest.QuestStateType == (int)QuestStateType.CLEARED)
            {
                clearedQuests.Add(quest.QuestId);
            }
        }

        long nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        List<int> newlyReleasedFieldIds = [];

        // Check each field's release condition and track newly unlocked ones
        foreach (EntityMCharacterViewerField field in _masterDb.EntityMCharacterViewerField)
        {
            bool isReleased;
            if (field.ReleaseEvaluateConditionId == 0)
            {
                isReleased = true;
            }
            else if (conditionToQuestId.TryGetValue(field.ReleaseEvaluateConditionId, out long requiredQuestId))
            {
                isReleased = clearedQuests.Contains((int)requiredQuestId);
            }
            else
            {
                isReleased = false;
            }

            if (!isReleased)
            {
                continue;
            }

            bool alreadyTracked = userDb.EntityIUserCharacterViewerField
                .Any(f => f.CharacterViewerFieldId == field.CharacterViewerFieldId);

            if (!alreadyTracked)
            {
                newlyReleasedFieldIds.Add(field.CharacterViewerFieldId);
                userDb.EntityIUserCharacterViewerField.Add(new EntityIUserCharacterViewerField
                {
                    UserId = userId,
                    CharacterViewerFieldId = field.CharacterViewerFieldId,
                    ReleaseDatetime = nowMs
                });
            }
        }

        newlyReleasedFieldIds.Sort();

        CharacterViewerTopResponse response = new();
        response.ReleaseCharacterViewerFieldId.AddRange(newlyReleasedFieldIds);

        return Task.FromResult(response);
    }

    /// <summary>Builds a mapping from EvaluateConditionId to required quest ID for QUEST_CLEAR conditions.</summary>
    private Dictionary<int, long> BuildConditionQuestMap()
    {
        Dictionary<(int GroupId, int GroupIndex), long> vgByKey = [];
        foreach (EntityMEvaluateConditionValueGroup vg in _masterDb.EntityMEvaluateConditionValueGroup)
        {
            vgByKey[(vg.EvaluateConditionValueGroupId, vg.GroupIndex)] = vg.Value;
        }

        Dictionary<int, long> conditionToQuestId = [];
        foreach (EntityMEvaluateCondition cond in _masterDb.EntityMEvaluateCondition)
        {
            if (cond.EvaluateConditionFunctionType != EvaluateConditionFunctionType.QUEST_CLEAR)
            {
                continue;
            }
            if (cond.EvaluateConditionEvaluateType != EvaluateConditionEvaluateType.ID_CONTAIN)
            {
                continue;
            }
            if (vgByKey.TryGetValue((cond.EvaluateConditionValueGroupId, 1), out long questId))
            {
                conditionToQuestId[cond.EvaluateConditionId] = questId;
            }
        }

        return conditionToQuestId;
    }
}

