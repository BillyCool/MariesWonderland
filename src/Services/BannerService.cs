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
    /// The summons on Mama's banner: the running promotions of master data's <c>m_mom_banner</c> that point at a listed summon
    /// (premium banners, step-ups, Mama's Dream) as term-limited, and the chapter summon of the furthest main chapter the
    /// user has reached. Also takes the Cage values measured since the last report.
    /// </summary>
    public override Task<GetMamaBannerResponse> GetMamaBanner(GetMamaBannerRequest request, ServerCallContext context)
    {
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(context.GetUserId());
        long nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        if (request.CageMeasurableValues is { } cage)
        {
            _missions.RecordCageValues(userDb, cage.RunningDistanceMeters, cage.MamaTappedCount, nowMs);
        }

        // Mama's banner shows the summons master data promotes (m_mom_banner's summon rows) while the promotion runs, with
        // the promotion's own art and order; only a summon the summon list has (and is running) is shown, so a tap always
        // lands on a banner. Not every banner was promoted.
        GachaCatalog catalog = _catalogs.GetCatalog(_masterDb, _boxSummons);
        List<GachaBanner> termLimited = [.. _masterDb.EntityMMomBanner
            .Select((row, index) => (Row: row, Index: index))
            .Where(p => p.Row.DestinationDomainType == DomainType.GACHA
                && (_devMode.IsAllBannersEnabled || (p.Row.StartDatetime <= nowMs && nowMs < p.Row.EndDatetime)))
            .Select(p => (p.Row, p.Index, Entry: catalog.FindEntry(p.Row.DestinationDomainId)))
            .Where(p => p.Entry is { } entry && entry.GachaId == p.Row.DestinationDomainId && entry.LabelType != GachaLabelType.CHAPTER
                && (entry.BoxSummon != null || _devMode.IsAllBannersEnabled || (entry.StartDatetime <= nowMs && nowMs < entry.EndDatetime))
                && !GachaService.IsHiddenWithoutTickets(entry, userDb, _devMode.IsFreeGachaEnabled))
            .OrderByDescending(p => p.Row.SortOrderDesc)
            .ThenBy(p => p.Index)
            .DistinctBy(p => p.Row.DestinationDomainId)
            .Select(p => new GachaBanner { GachaLabelType = (int)p.Entry!.LabelType, GachaAssetName = p.Row.BannerAssetName, GachaId = p.Row.DestinationDomainId })];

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
