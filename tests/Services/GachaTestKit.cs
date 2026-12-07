using Grpc.Core;
using MariesWonderland.Configuration;
using MariesWonderland.Data;
using MariesWonderland.Helpers;
using MariesWonderland.Missions;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Gacha;
using MariesWonderland.Tests.Infrastructure;
using MariesWonderland.Summons;
using Microsoft.Extensions.Options;
using GachaServiceImpl = MariesWonderland.Services.GachaService;

namespace MariesWonderland.Tests.Services;

/// <summary>Builds gacha services over a test master database.</summary>
internal static class GachaTestKit
{
    private const long UserId = 1L;

    /// <summary>The pairing a test master database implies: every shop item selling exactly one costume and one weapon.</summary>
    public static CostumeWeaponPairs PairsFromShop(DarkMasterMemoryDatabase db)
    {
        Dictionary<int, int> pairs = [];
        foreach (IGrouping<int, EntityMShopItemContentPossession> item in db.EntityMShopItemContentPossession.GroupBy(p => p.ShopItemId))
        {
            List<int> costumes = [.. item.Where(p => p.PossessionType == PossessionType.COSTUME).Select(p => p.PossessionId)];
            List<int> weapons = [.. item.Where(p => p.PossessionType == PossessionType.WEAPON).Select(p => p.PossessionId)];
            if (costumes.Count == 1 && weapons.Count == 1)
            {
                pairs.TryAdd(costumes[0], weapons[0]);
            }
        }

        return new CostumeWeaponPairs(pairs);
    }

    /// <summary>The catalogs over a test master database; <paramref name="listPromotions"/> lists its promoted summons (see <see cref="ListedLikeTheirPromotions"/>).</summary>
    public static GachaCatalogProvider CreateCatalogs(DarkMasterMemoryDatabase db, GachaTable? gachas = null, GeneralPool? pool = null, CostumeWeaponPairs? pairs = null, bool listPromotions = true)
        => new(new GachaBanners(listPromotions ? ListedLikeTheirPromotions(gachas ?? GachaTable.Empty, db) : gachas ?? GachaTable.Empty), pool ?? new GeneralPool(), pairs ?? PairsFromShop(db));

    /// <summary>
    /// A shorthand for the tests: a summon a test master database promotes (an <c>m_mom_banner</c> row) and the table doesn't
    /// list gets a record listed with that promotion's art, dates and order, so a test can make "a banner running these
    /// days" with one row. The summon list itself only ever lists records.
    /// </summary>
    public static GachaTable ListedLikeTheirPromotions(GachaTable table, DarkMasterMemoryDatabase db)
    {
        Dictionary<int, BannerSetup> setups = table.All.ToDictionary(s => s.GachaId);
        foreach (EntityMMomBanner row in db.EntityMMomBanner.Where(b => b.DestinationDomainType == DomainType.GACHA))
        {
            BannerSetup setup = setups.GetValueOrDefault(row.DestinationDomainId) ?? table.SetupOf(row.DestinationDomainId);
            if (setup.Listing == null)
            {
                setups[row.DestinationDomainId] = setup with { Listing = new BannerListing(row.BannerAssetName, row.StartDatetime, row.EndDatetime, row.SortOrderDesc) };
            }
        }

        return new GachaTable(setups.Values, table.Profiles, table.PhasePresetsByName);
    }

    public static GachaServiceImpl CreateGachaService(DarkMasterMemoryDatabase masterDb, UserDataStore store, GameConfig? config = null, BoxSummonTable? boxes = null, GachaTable? gachas = null,
        GeneralPool? pool = null, TimeProvider? time = null, DevModeOptions? devMode = null, CostumeWeaponPairs? pairs = null)
        => new(masterDb, store, config ?? new GameConfig(), new MissionTracker(masterDb, new MissionCatalog(masterDb, MissionFilterTable.Empty)), boxes ?? BoxSummonTable.Empty,
            CreateCatalogs(masterDb, gachas, pool, pairs), time ?? TimeProvider.System, Options.Create(devMode ?? new DevModeOptions()));

    /// <summary>The general pool the seed file describes (every seeded item out).</summary>
    /// <summary>Asserts a draw is refused with the client's error trailers and changes nothing the caller has not checked.</summary>
    public static async Task AssertDrawRefusedAsync(GachaServiceImpl service, DrawRequest request)
    {
        RpcException error = await Assert.ThrowsAsync<RpcException>(() => service.Draw(request, FakeServerCallContext.For(UserId)));
        Assert.Equal(StatusCode.FailedPrecondition, error.StatusCode);
        Assert.Equal(((int)ScreenTransition.FunctionTop).ToString(), error.Trailers.GetValue("x-apb-screen-transition-type"));
        Assert.Equal(NetworkCode.ProcessFailed.ToString(), error.Trailers.GetValue("x-apb-message-code"));
    }

    public static GeneralPool SeededPool()
    {
        using System.Text.Json.JsonDocument seed = System.Text.Json.JsonDocument.Parse(File.ReadAllText(GeneralPoolStore.DefaultSeedPath));
        List<(string Type, int Id)> rows = [.. seed.RootElement.GetProperty("rows").EnumerateArray().Select(r => (r.GetProperty("type").GetString()!, r.GetProperty("id").GetInt32()))];
        return new GeneralPool(rows.Where(r => r.Type == "COSTUME").Select(r => r.Id), rows.Where(r => r.Type == "WEAPON").Select(r => r.Id));
    }

    /// <summary>The pairing the seed file describes.</summary>
    public static CostumeWeaponPairs SeededPairs() => new(CostumeWeaponPairStore.ReadSeed(CostumeWeaponPairStore.DefaultSeedPath));
}
