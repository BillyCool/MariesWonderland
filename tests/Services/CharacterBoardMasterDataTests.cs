using Grpc.Core;
using MariesWonderland.Data;
using MariesWonderland.Missions;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.CharacterBoard;
using MariesWonderland.Tests.Infrastructure;
using CharacterBoardService = MariesWonderland.Services.CharacterBoardService;

namespace MariesWonderland.Tests.Services;

public class CharacterBoardMasterDataTests(MasterDatabaseFixture fixture) : ServiceTestBase(fixture), IClassFixture<MasterDatabaseFixture>
{
    private const long UserId = 1L;

    private CharacterBoardService CreateService(UserDataStore store)
        => new(MasterDb, store, new MissionTracker(MasterDb, new MissionCatalog(MasterDb, MissionFilterTable.Empty)), TimeProvider.System);

    private List<EntityMCharacterBoardPanel> PanelsOfBoard(int boardId) => [.. MasterDb.EntityMCharacterBoardPanel.Where(p => p.CharacterBoardId == boardId)];

    [Fact]
    public void NoPanelHasAnUnlockConditionRewardOrCompletionRewardSoNoneIsImplemented()
    {
        MasterDatabaseFixture.SkipIfUnavailable();

        Assert.Empty(MasterDb.EntityMCharacterBoardCondition);
        Assert.Empty(MasterDb.EntityMCharacterBoardCompleteReward);
        Assert.Empty(MasterDb.EntityMCharacterBoardPanelReleaseRewardGroup);
        Assert.All(MasterDb.EntityMCharacterBoardPanel, panel =>
        {
            Assert.Equal(0, panel.CharacterBoardPanelUnlockConditionGroupId);
            Assert.Equal(0, panel.CharacterBoardPanelReleaseRewardGroupId);
        });
        Assert.All(MasterDb.EntityMCharacterBoard, board => Assert.Equal(0, board.CharacterBoardUnlockConditionGroupId));
    }

    [Fact]
    public void EveryPanelHasOneEffectThatResolvesToACharacterAndEveryBoardHasOneEntryPanel()
    {
        MasterDatabaseFixture.SkipIfUnavailable();

        foreach (EntityMCharacterBoardPanel panel in MasterDb.EntityMCharacterBoardPanel)
        {
            EntityMCharacterBoardPanelReleaseEffectGroup effect = Assert.Single(
                MasterDb.EntityMCharacterBoardPanelReleaseEffectGroup, e => e.CharacterBoardPanelReleaseEffectGroupId == panel.CharacterBoardPanelReleaseEffectGroupId);
            int targetGroupId = effect.CharacterBoardEffectType == CharacterBoardEffectType.ABILITY
                ? MasterDb.EntityMCharacterBoardAbility.Single(a => a.CharacterBoardAbilityId == effect.CharacterBoardEffectId).CharacterBoardEffectTargetGroupId
                : MasterDb.EntityMCharacterBoardStatusUp.Single(s => s.CharacterBoardStatusUpId == effect.CharacterBoardEffectId).CharacterBoardEffectTargetGroupId;
            Assert.NotEqual(0, MasterDb.EntityMCharacterBoardEffectTargetGroup.Single(t => t.CharacterBoardEffectTargetGroupId == targetGroupId).TargetValue);
            Assert.InRange(panel.SortOrder, 1, 128);
        }

        Assert.All(MasterDb.EntityMCharacterBoard, board =>
        {
            List<EntityMCharacterBoardPanel> panels = PanelsOfBoard(board.CharacterBoardId);
            HashSet<int> panelIds = [.. panels.Select(p => p.CharacterBoardPanelId)];
            EntityMCharacterBoardPanel entry = Assert.Single(panels, p => !panelIds.Contains(p.ParentCharacterBoardPanelId));
            if (board.ReleaseRank == 1)
            {
                Assert.Equal(0, entry.ParentCharacterBoardPanelId);
                return;
            }

            EntityMCharacterBoard previous = MasterDb.EntityMCharacterBoard.Single(b => b.CharacterBoardGroupId == board.CharacterBoardGroupId && b.ReleaseRank == board.ReleaseRank - 1);
            Assert.Contains(PanelsOfBoard(previous.CharacterBoardId), p => p.CharacterBoardPanelId == entry.ParentCharacterBoardPanelId);
        });
    }

    [Fact]
    public async Task ReleasingEverySlabOfACharacterGivesEachAbilityItsMaxLevelAndTheStatusSumsAndSpendsTheTotalCost()
    {
        MasterDatabaseFixture.SkipIfUnavailable();

        EntityMCharacterBoardGroup group = MasterDb.EntityMCharacterBoardGroup.First(g => g.CharacterBoardGroupType == CharacterBoardGroupType.BASIC);
        List<EntityMCharacterBoard> boards = [.. MasterDb.EntityMCharacterBoard.Where(b => b.CharacterBoardGroupId == group.CharacterBoardGroupId).OrderBy(b => b.ReleaseRank)];
        List<EntityMCharacterBoardPanel> panels = [.. boards.SelectMany(b => PanelsOfBoard(b.CharacterBoardId))];
        List<EntityMCharacterBoardPanelReleasePossessionGroup> costs = [.. panels.SelectMany(p => MasterDb.EntityMCharacterBoardPanelReleasePossessionGroup.Where(c => c.CharacterBoardPanelReleasePossessionGroupId == p.CharacterBoardPanelReleasePossessionGroupId))];

        DarkUserMemoryDatabase userDb = CreateUserDb();
        foreach (IGrouping<(PossessionType PossessionType, int PossessionId), EntityMCharacterBoardPanelReleasePossessionGroup> cost in costs.GroupBy(c => (c.PossessionType, c.PossessionId)))
        {
            if (cost.Key.PossessionType == PossessionType.MATERIAL)
            {
                userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = cost.Key.PossessionId, Count = cost.Sum(c => c.Count) + 5 });
            }
            else
            {
                userDb.EntityIUserConsumableItem.Add(new EntityIUserConsumableItem { UserId = UserId, ConsumableItemId = cost.Key.PossessionId, Count = cost.Sum(c => c.Count) + 5 });
            }
        }

        CharacterBoardService service = CreateService(CreateStore(UserId, userDb));
        ReleasePanelRequest request = new();
        request.CharacterBoardPanelId.AddRange(panels.Select(p => p.CharacterBoardPanelId).Reverse());

        await service.ReleasePanel(request, ContextFor(UserId));

        Assert.All(boards, board =>
        {
            EntityIUserCharacterBoard userBoard = Assert.Single(userDb.EntityIUserCharacterBoard, b => b.CharacterBoardId == board.CharacterBoardId);
            int releasedCount = new[] { userBoard.PanelReleaseBit1, userBoard.PanelReleaseBit2, userBoard.PanelReleaseBit3, userBoard.PanelReleaseBit4 }.Sum(int.PopCount);
            Assert.Equal(PanelsOfBoard(board.CharacterBoardId).Count, releasedCount);
        });
        Assert.All(userDb.EntityIUserMaterial, m => Assert.Equal(5, m.Count));
        Assert.All(userDb.EntityIUserConsumableItem, c => Assert.Equal(5, c.Count));
        Assert.NotEmpty(userDb.EntityIUserCharacterBoardAbility);
        Assert.All(userDb.EntityIUserCharacterBoardAbility, ability =>
            Assert.Equal(MasterDb.EntityMCharacterBoardAbilityMaxLevel.Single(m => m.CharacterId == ability.CharacterId && m.AbilityId == ability.AbilityId).MaxLevel, ability.Level));
        EntityIUserCharacterBoardStatusUp status = Assert.Single(userDb.EntityIUserCharacterBoardStatusUp);
        Assert.Equal(StatusCalculationType.ADD, status.StatusCalculationType);
        Assert.True(status.Hp > 0 && status.Attack > 0 && status.Vitality > 0);
    }

    [Fact]
    public async Task ReleasePanel_TheSecondRealBoardsEntryPanelAloneIsRefusedWhileTheFirstBoardIsOpen()
    {
        MasterDatabaseFixture.SkipIfUnavailable();

        EntityMCharacterBoard secondBoard = MasterDb.EntityMCharacterBoard.First(b => b.ReleaseRank == 2);
        List<EntityMCharacterBoardPanel> panels = PanelsOfBoard(secondBoard.CharacterBoardId);
        HashSet<int> panelIds = [.. panels.Select(p => p.CharacterBoardPanelId)];
        EntityMCharacterBoardPanel entry = panels.Single(p => !panelIds.Contains(p.ParentCharacterBoardPanelId));
        DarkUserMemoryDatabase userDb = CreateUserDb();
        CharacterBoardService service = CreateService(CreateStore(UserId, userDb));

        await Assert.ThrowsAsync<RpcException>(() => service.ReleasePanel(
            new ReleasePanelRequest { CharacterBoardPanelId = { entry.CharacterBoardPanelId } }, ContextFor(UserId)));

        Assert.Empty(userDb.EntityIUserCharacterBoard);
    }
}
