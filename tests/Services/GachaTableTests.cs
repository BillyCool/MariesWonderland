using MariesWonderland.Configuration;
using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Gacha;
using MariesWonderland.Summons;
using MariesWonderland.Tests.Infrastructure;
using MariesWonderland.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using GachaServiceImpl = MariesWonderland.Services.GachaService;

namespace MariesWonderland.Tests.Services;

/// <summary>Premium banners (split by topic over the GachaTableTests.*.cs files): the shared constants and builders.</summary>
public partial class GachaTableTests(MasterDatabaseFixture fixture) : ServiceTestBase(fixture), IClassFixture<MasterDatabaseFixture>
{
    private const long UserId = 1L;
    private const int PremiumBannerId = 1001;

    private static readonly PhaseSetup TenGem = new(2, PhaseKind.MULTI, PriceType.GEM, 0, 3000, 3000, 10, LastSlot: true);

    private static DrawRequest TenGemRequest() => new() { GachaId = PremiumBannerId, GachaPricePhaseId = PremiumBannerId * 10 + 2 };

    private static GachaServiceImpl CreateService(DarkMasterMemoryDatabase masterDb, DarkUserMemoryDatabase userDb, DevModeOptions devMode, GachaTable? gachas = null, GeneralPool? generalPool = null, TimeProvider? time = null)
    {
        UserDataStore store = new(time ?? TimeProvider.System);
        store.ReplaceUser(UserId, userDb);
        return GachaTestKit.CreateGachaService(masterDb, store, gachas: gachas, pool: generalPool, time: time, devMode: devMode);
    }

    private static DarkMasterMemoryDatabase BannerWithOneWeapon()
    {
        DarkMasterMemoryDatabase masterDb = new();
        AddBanner(masterDb, PremiumBannerId, start: DateTimeOffset.UtcNow.AddDays(-1), end: DateTimeOffset.UtcNow.AddDays(10));
        AddWeapon(masterDb, 201, RarityType.RARE, termId: 1);
        masterDb.EntityMCatalogTerm.Add(new EntityMCatalogTerm { CatalogTermId = 1, StartDatetime = DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeMilliseconds() });
        return masterDb;
    }

    private static void AddBanner(DarkMasterMemoryDatabase masterDb, int gachaId, DateTimeOffset start, DateTimeOffset end, bool withMedal = true, DateTimeOffset? autoConvert = null)
    {
        masterDb.EntityMMomBanner.Add(new EntityMMomBanner
        {
            BannerAssetName = $"limited_{gachaId}",
            DestinationDomainId = gachaId,
            DestinationDomainType = DomainType.GACHA,
            SortOrderDesc = 1,
            StartDatetime = start.ToUnixTimeMilliseconds(),
            EndDatetime = end.ToUnixTimeMilliseconds()
        });
        if (withMedal)
            masterDb.EntityMGachaMedal.Add(new EntityMGachaMedal { GachaMedalId = 1, ShopTransitionGachaId = gachaId, ConsumableItemId = 9001, ConversionRate = 1, AutoConvertDatetime = autoConvert?.ToUnixTimeMilliseconds() ?? 0 });
    }

    private static void AddWeapon(DarkMasterMemoryDatabase masterDb, int weaponId, RarityType rarity, int termId, AttributeType attribute = AttributeType.UNKNOWN)
    {
        masterDb.EntityMWeapon.Add(new EntityMWeapon { WeaponId = weaponId, RarityType = rarity, AttributeType = attribute });
        masterDb.EntityMCatalogWeapon.Add(new EntityMCatalogWeapon { WeaponId = weaponId, CatalogTermId = termId });
    }

    /// <summary>A summonable costume of the catalog term 1 and its weapon, paired by an exchange shop item.</summary>
    private static void AddCostume(DarkMasterMemoryDatabase masterDb, int costumeId, int weaponId, int shopItemId, RarityType rarity = RarityType.SS_RARE, AttributeType attribute = AttributeType.UNKNOWN)
    {
        masterDb.EntityMCostume.Add(new EntityMCostume { CostumeId = costumeId, RarityType = rarity });
        masterDb.EntityMCatalogCostume.Add(new EntityMCatalogCostume { CostumeId = costumeId, CatalogTermId = 1 });
        masterDb.EntityMCostumeDuplicationExchangePossessionGroup.Add(new EntityMCostumeDuplicationExchangePossessionGroup { CostumeId = costumeId });
        AddWeapon(masterDb, weaponId, rarity, termId: 1, attribute);
        masterDb.EntityMShopItem.Add(new EntityMShopItem { ShopItemId = shopItemId, PriceType = PriceType.CONSUMABLE_ITEM, PriceId = 9001 });
        masterDb.EntityMShopItemContentPossession.Add(new EntityMShopItemContentPossession { ShopItemId = shopItemId, PossessionType = PossessionType.COSTUME, PossessionId = costumeId });
        masterDb.EntityMShopItemContentPossession.Add(new EntityMShopItemContentPossession { ShopItemId = shopItemId, PossessionType = PossessionType.WEAPON, PossessionId = weaponId });
    }
}
