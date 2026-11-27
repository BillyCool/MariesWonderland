using Grpc.Core;
using MariesWonderland.Constants;
using MariesWonderland.Data;
using MariesWonderland.Extensions;
using MariesWonderland.Helpers;
using MariesWonderland.Models.Entities;
using MariesWonderland.Omikuji;
using MariesWonderland.Proto.Omikuji;

namespace MariesWonderland.Services;

public class OmikujiService(UserDataStore store, DarkMasterMemoryDatabase masterDb, OmikujiTable omikujiTable, TimeProvider timeProvider) : MariesWonderland.Proto.Omikuji.OmikujiService.OmikujiServiceBase
{
    /// <summary>The gift text under the fortune's items: "Earned from login bonus."</summary>
    private const int LoginBonusGiftTextId = 4;

    private readonly UserDataStore _store = store;
    private readonly DarkMasterMemoryDatabase _masterDb = masterDb;
    private readonly OmikujiTable _omikujiTable = omikujiTable;
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>
    /// Draws the day's fortune: once a game day while the event runs. Mama's fortune comes up by the event's guaranteed
    /// draw at the latest. The items go to the gift box and are listed for the result screen.
    /// </summary>
    public override Task<OmikujiDrawResponse> OmikujiDraw(OmikujiDrawRequest request, ServerCallContext context)
        => Task.FromResult(DrawFortune(context.GetUserId(), request.OmikujiId, Random.Shared));

    public OmikujiDrawResponse DrawFortune(long userId, int omikujiId, Random random)
    {
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);
        long nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        EntityMOmikuji master = _masterDb.EntityMOmikuji.FirstOrDefault(o => o.OmikujiId == omikujiId)
            ?? throw GameError.Refuse(OmikujiErrors.UnknownOmikuji, status: StatusCode.InvalidArgument);
        OmikujiEvent omikujiEvent = _omikujiTable.FindEvent(omikujiId)
            ?? throw GameError.Refuse(OmikujiErrors.UnknownOmikuji, status: StatusCode.InvalidArgument);
        if (nowMs < master.StartDatetime || nowMs > master.EndDatetime)
        {
            throw GameError.Refuse(OmikujiErrors.NotRunning);
        }

        EntityIUserOmikuji? record = userDb.EntityIUserOmikuji.FirstOrDefault(o => o.OmikujiId == omikujiId);
        if (record != null && !GameDayHelper.IsBeforeToday(record.LatestDrawDatetime, nowMs))
        {
            throw GameError.Refuse(OmikujiErrors.AlreadyDrawnToday);
        }

        EntitySUserOmikuji? state = userDb.EntitySUserOmikuji.FirstOrDefault(s => s.OmikujiId == omikujiId);
        if (state == null)
        {
            state = new EntitySUserOmikuji { UserId = userId, OmikujiId = omikujiId };
            userDb.EntitySUserOmikuji.Add(state);
        }

        state.DrawCount++;
        EntitySOmikujiFortune fortune = !state.HasDrawnMama && state.DrawCount >= omikujiEvent.GuaranteedMamaDraw
            ? omikujiEvent.Fortunes.FirstOrDefault(f => f.IsMama) ?? PickWeightedFortune(omikujiEvent.Fortunes, random)
            : PickWeightedFortune(omikujiEvent.Fortunes, random);
        state.HasDrawnMama |= fortune.IsMama;

        if (record == null)
        {
            record = new EntityIUserOmikuji { UserId = userId, OmikujiId = omikujiId };
            userDb.EntityIUserOmikuji.Add(record);
        }
        record.LatestDrawDatetime = nowMs;

        OmikujiDrawResponse response = new() { OmikujiResultAssetId = fortune.ResultAssetId };
        foreach (OmikujiReward reward in fortune.Rewards)
        {
            GiftBoxHelper.AddGift(userDb, reward.PossessionType, reward.PossessionId, reward.Count, nowMs, LoginBonusGiftTextId);
            response.OmikujiItem.Add(new OmikujiItem { PossessionType = (int)reward.PossessionType, PossessionId = reward.PossessionId, Count = reward.Count });
        }
        return response;
    }

    private static EntitySOmikujiFortune PickWeightedFortune(IReadOnlyList<EntitySOmikujiFortune> fortunes, Random random)
    {
        int roll = random.Next(fortunes.Sum(f => f.Weight));
        foreach (EntitySOmikujiFortune fortune in fortunes)
        {
            roll -= fortune.Weight;
            if (roll < 0)
            {
                return fortune;
            }
        }
        return fortunes[^1];
    }
}
