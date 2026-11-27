using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using MariesWonderland.Data;
using MariesWonderland.Extensions;
using MariesWonderland.Helpers;
using MariesWonderland.Models.Entities;
using MariesWonderland.Proto.LoginBonus;

namespace MariesWonderland.Services;

public class LoginBonusService(UserDataStore store, DarkMasterMemoryDatabase masterDb, TimeProvider timeProvider)
    : MariesWonderland.Proto.LoginBonus.LoginbonusService.LoginbonusServiceBase
{
    private readonly UserDataStore _store = store;
    private readonly DarkMasterMemoryDatabase _masterDb = masterDb;
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>
    /// Stamps every login bonus running now (from its start to its stamp end), once per game day each, and sends each
    /// stamp's reward to the gift box. A bonus whose pages are used up is skipped. A bonus with a start condition runs
    /// only for the players it names (<see cref="IsForUser"/>).
    /// </summary>
    public override Task<ReceiveStampResponse> ReceiveStamp(Empty request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);
        long nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        UserCampaignStatus campaigns = UserCampaignStatus.ForUser(_masterDb, userDb);

        foreach (EntityMLoginBonus bonus in _masterDb.EntityMLoginBonus
            .Where(b => b.StartDatetime <= nowMs && nowMs < b.StampReceiveEndDatetime && IsForUser(b, campaigns, nowMs))
            .OrderBy(b => b.SortOrder)
            .ThenBy(b => b.LoginBonusId))
        {
            StampLoginBonus(userDb, bonus, campaigns, nowMs);
        }

        return Task.FromResult(new ReceiveStampResponse());
    }

    private void StampLoginBonus(DarkUserMemoryDatabase userDb, EntityMLoginBonus bonus, UserCampaignStatus campaigns, long nowMs)
    {
        EntityIUserLoginBonus? loginBonus = userDb.EntityIUserLoginBonus.FirstOrDefault(lb => lb.LoginBonusId == bonus.LoginBonusId);
        if (loginBonus != null && !GameDayHelper.IsBeforeToday(loginBonus.LatestRewardReceiveDatetime, nowMs))
        {
            return;
        }

        // A comeback bonus starts over for each new comeback.
        if (loginBonus != null && IsComebackBonus(bonus) && campaigns.ComebackSinceMs > loginBonus.LatestRewardReceiveDatetime)
        {
            loginBonus.CurrentPageNumber = 1;
            loginBonus.CurrentStampNumber = 0;
        }

        int page = loginBonus?.CurrentPageNumber ?? 1;
        int stampNumber = (loginBonus?.CurrentStampNumber ?? 0) + 1;
        EntityMLoginBonusStamp? stamp = FindStamp(bonus.LoginBonusId, page, stampNumber);
        if (stamp == null)
        {
            page++;
            stampNumber = 1;
            stamp = bonus.TotalPageCount > 0 && page > bonus.TotalPageCount ? null : FindStamp(bonus.LoginBonusId, page, stampNumber);
        }
        if (stamp == null)
        {
            return;
        }

        if (loginBonus == null)
        {
            loginBonus = new EntityIUserLoginBonus { UserId = userDb.UserId, LoginBonusId = bonus.LoginBonusId };
            userDb.EntityIUserLoginBonus.Add(loginBonus);
        }

        GiftBoxHelper.AddGift(userDb, stamp.RewardPossessionType, stamp.RewardPossessionId, stamp.RewardCount, nowMs);
        loginBonus.CurrentPageNumber = page;
        loginBonus.CurrentStampNumber = stampNumber;
        loginBonus.LatestRewardReceiveDatetime = nowMs;
    }

    /// <summary>
    /// Whether a bonus is for this player. Start condition 0 is everyone; 4 and 6 are the welcome back bonuses, for a
    /// player in a comeback period; 5 is for new or returning players (a beginner or comeback period). Other conditions
    /// aren't known, so those bonuses aren't given.
    /// </summary>
    private static bool IsForUser(EntityMLoginBonus bonus, UserCampaignStatus campaigns, long nowMs) => bonus.LoginBonusStartConditionId switch
    {
        0 => true,
        4 or 6 => IsComeback(campaigns, nowMs),
        5 => IsComeback(campaigns, nowMs) || (campaigns.BeginnerSinceMs is long since && since <= nowMs && nowMs < campaigns.BeginnerUntilMs),
        _ => false
    };

    private static bool IsComeback(UserCampaignStatus campaigns, long nowMs)
        => campaigns.ComebackSinceMs is long since && since <= nowMs && nowMs < campaigns.ComebackUntilMs;

    private static bool IsComebackBonus(EntityMLoginBonus bonus) => bonus.LoginBonusStartConditionId is 4 or 6;

    /// <summary>
    /// The stamp's reward. Rewards are listed per range of pages, from <c>LowerPageNumber</c> up to the next listed
    /// page, so the page uses the highest range starting at or below it.
    /// </summary>
    private EntityMLoginBonusStamp? FindStamp(int loginBonusId, int pageNumber, int stampNumber) =>
        _masterDb.EntityMLoginBonusStamp
            .Where(s => s.LoginBonusId == loginBonusId && s.LowerPageNumber <= pageNumber && s.StampNumber == stampNumber)
            .OrderByDescending(s => s.LowerPageNumber)
            .FirstOrDefault();
}
