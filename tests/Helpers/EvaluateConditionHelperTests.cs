using MariesWonderland.Data;
using MariesWonderland.Helpers;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;

namespace MariesWonderland.Tests.Helpers;

public class EvaluateConditionHelperTests
{
    private const int ClearedQuest = 10;
    private const int Unsupported = 2;
    private const int QuestCleared = 1;
    private const int QuestNotCleared = 3;

    private static DarkMasterMemoryDatabase Master()
    {
        DarkMasterMemoryDatabase masterDb = new();
        Condition(masterDb, QuestCleared, EvaluateConditionFunctionType.QUEST_CLEAR, EvaluateConditionEvaluateType.ID_CONTAIN, ClearedQuest);
        Condition(masterDb, Unsupported, (EvaluateConditionFunctionType)999, EvaluateConditionEvaluateType.ID_CONTAIN, 1);
        Condition(masterDb, QuestNotCleared, EvaluateConditionFunctionType.QUEST_CLEAR, EvaluateConditionEvaluateType.ID_CONTAIN, 11);
        Condition(masterDb, 100, EvaluateConditionFunctionType.RECURSION, EvaluateConditionEvaluateType.AND, QuestNotCleared, Unsupported);
        Condition(masterDb, 101, EvaluateConditionFunctionType.RECURSION, EvaluateConditionEvaluateType.OR, QuestCleared, Unsupported);
        Condition(masterDb, 102, EvaluateConditionFunctionType.RECURSION, EvaluateConditionEvaluateType.AND, QuestCleared, Unsupported);
        Condition(masterDb, 103, EvaluateConditionFunctionType.RECURSION, EvaluateConditionEvaluateType.OR, QuestNotCleared, Unsupported);
        return masterDb;
    }

    private static void Condition(DarkMasterMemoryDatabase masterDb, int id, EvaluateConditionFunctionType function, EvaluateConditionEvaluateType evaluate, params long[] values)
    {
        masterDb.EntityMEvaluateCondition.Add(new EntityMEvaluateCondition
        {
            EvaluateConditionId = id,
            EvaluateConditionFunctionType = function,
            EvaluateConditionEvaluateType = evaluate,
            EvaluateConditionValueGroupId = id
        });
        for (int i = 0; i < values.Length; i++)
        {
            masterDb.EntityMEvaluateConditionValueGroup.Add(new EntityMEvaluateConditionValueGroup { EvaluateConditionValueGroupId = id, GroupIndex = i + 1, Value = values[i] });
        }
    }

    [Theory]
    [InlineData(100, false)] // AND with a known false is false, whatever the unknown is
    [InlineData(101, true)]  // OR with a known true is true
    [InlineData(102, null)]  // AND(true, unknown) can't be decided
    [InlineData(103, null)]  // OR(false, unknown) can't be decided
    public void Combine_DecidesWhenAKnownResultSettlesIt(int conditionId, bool? expected)
    {
        DarkUserMemoryDatabase userDb = new() { UserId = 1 };
        userDb.EntityIUserQuest.Add(new EntityIUserQuest { UserId = 1, QuestId = ClearedQuest, ClearCount = 1 });

        Assert.Equal(expected, EvaluateConditionHelper.EvaluateCondition(conditionId, userDb, Master()));
    }
}
