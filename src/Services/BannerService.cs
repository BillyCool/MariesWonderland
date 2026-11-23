using Grpc.Core;
using MariesWonderland.Configuration;
using MariesWonderland.Data;
using MariesWonderland.Extensions;
using MariesWonderland.Missions;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Banner;
using MariesWonderland.Summons;
using Microsoft.Extensions.Options;

namespace MariesWonderland.Services;

public class BannerService(UserDataStore store, DarkMasterMemoryDatabase masterDb, MissionTracker missions, BoxSummonTable boxSummons, GachaCatalogProvider catalogs, TimeProvider timeProvider, IOptions<DevModeOptions> devMode)
    : MariesWonderland.Proto.Banner.BannerService.BannerServiceBase
{
    private readonly UserDataStore _store = store;
    private readonly DarkMasterMemoryDatabase _masterDb = masterDb;
    private readonly MissionTracker _missions = missions;
    private readonly BoxSummonTable _boxSummons = boxSummons;
    private readonly GachaCatalogProvider _catalogs = catalogs;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly DevModeOptions _devMode = devMode.Value;

    /// <summary>
    /// The summons on Mama's banner, matching the summon list (the same catalog and dates): the running premium banners
    /// (one per step-up group) and Mama's Dream box summons as term-limited, and the chapter summon of the furthest main
    /// chapter the user has reached. Also takes the Cage values measured since the last report.
    /// </summary>
    public override Task<GetMamaBannerResponse> GetMamaBanner(GetMamaBannerRequest request, ServerCallContext context)
    {
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(context.GetUserId());
        long nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        if (request.CageMeasurableValues is { } cage)
        {
            _missions.RecordCageValues(userDb, cage.RunningDistanceMeters, cage.MamaTappedCount, nowMs);
        }

        GachaCatalog catalog = _catalogs.Get(_masterDb, _boxSummons);
        List<GachaBanner> termLimited = [.. catalog.Entries
            .Where(e => e.BoxSummon == null && (_devMode.IsAllBannersEnabled || (e.StartDatetime <= nowMs && nowMs < e.EndDatetime)))
            .DistinctBy(e => e.GachaId)
            .OrderBy(e => e.MasterIndex)
            .Select(e => new GachaBanner { GachaLabelType = (int)GachaLabelType.PREMIUM, GachaAssetName = e.BannerAssetName, GachaId = e.GachaId })];

        foreach (BoxSummon summon in _boxSummons.All.Where(b => b.Kind == BoxSummonKind.MAMAS_DREAM).OrderBy(b => b.GachaId))
        {
            termLimited.Add(new GachaBanner { GachaLabelType = (int)GachaLabelType.EVENT, GachaAssetName = summon.AssetName, GachaId = summon.GachaId });
        }

        BoxSummon? latestChapter = _boxSummons.All
            .Where(b => b.Kind == BoxSummonKind.CHAPTER && b.MainQuestChapterId > 0 && BoxSummonTable.IsChapterReached(userDb, _masterDb, b))
            .MaxBy(b => b.MainQuestChapterId);

        GetMamaBannerResponse response = new()
        {
            LatestChapterGacha = latestChapter == null
                ? null
                : new GachaBanner { GachaLabelType = (int)GachaLabelType.CHAPTER, GachaAssetName = latestChapter.AssetName, GachaId = latestChapter.GachaId },
            IsExistUnreadPop = false
        };
        response.TermLimitedGacha.AddRange(termLimited);

        return Task.FromResult(response);
    }
}
