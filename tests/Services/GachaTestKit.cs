using MariesWonderland.Configuration;
using MariesWonderland.Data;
using MariesWonderland.Missions;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Summons;
using Microsoft.Extensions.Options;
using GachaServiceImpl = MariesWonderland.Services.GachaService;

namespace MariesWonderland.Tests.Services;

/// <summary>Builds gacha services over a test master database.</summary>
internal static class GachaTestKit
{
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

    public static GachaCatalogProvider Catalogs(DarkMasterMemoryDatabase db, GachaTable? gachas = null, GeneralPool? pool = null, CostumeWeaponPairs? pairs = null)
        => new(new GachaBanners(gachas ?? GachaTable.Empty), pool ?? new GeneralPool(), pairs ?? PairsFromShop(db));

    public static GachaServiceImpl Service(DarkMasterMemoryDatabase masterDb, UserDataStore store, GameConfig? config = null, BoxSummonTable? boxes = null, GachaTable? gachas = null,
        GeneralPool? pool = null, TimeProvider? time = null, DevModeOptions? devMode = null, CostumeWeaponPairs? pairs = null)
        => new(masterDb, store, config ?? new GameConfig(), new MissionTracker(masterDb, new MissionCatalog(masterDb, MissionFilterTable.Empty)), boxes ?? BoxSummonTable.Empty,
            Catalogs(masterDb, gachas, pool, pairs), time ?? TimeProvider.System, Options.Create(devMode ?? new DevModeOptions()));

    /// <summary>The general pool the seed file describes (every seeded item out).</summary>
    public static GeneralPool SeededPool()
    {
        using System.Text.Json.JsonDocument seed = System.Text.Json.JsonDocument.Parse(File.ReadAllText(GeneralPoolStore.DefaultSeedPath));
        List<(string Type, int Id)> rows = [.. seed.RootElement.GetProperty("rows").EnumerateArray().Select(r => (r.GetProperty("type").GetString()!, r.GetProperty("id").GetInt32()))];
        return new GeneralPool(rows.Where(r => r.Type == "COSTUME").Select(r => r.Id), rows.Where(r => r.Type == "WEAPON").Select(r => r.Id));
    }

    /// <summary>The pairing the seed file describes.</summary>
    public static CostumeWeaponPairs SeededPairs() => new(CostumeWeaponPairStore.ReadSeed(CostumeWeaponPairStore.DefaultSeedPath));
}
