using MariesWonderland.Models.Type;
using MariesWonderland.Persistence;
using MariesWonderland.Summons;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MariesWonderland.Tests.Services;

/// <summary>
/// The seeded admin tables: the general pool, the costume to weapon pairing and the banner setups. The pool and pairing seeds
/// fill missing rows and never change one; unedited banner rows follow their seed. "Customized" is worked out against the seed, and a reset rewrites from it.
/// </summary>
public sealed class GeneralPoolStoreTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"mw-pool-{Guid.NewGuid():N}.db");
    private readonly string _seed = Path.Combine(Path.GetTempPath(), $"mw-pool-seed-{Guid.NewGuid():N}.json");
    private readonly Func<UserDbContext> _create;
    private readonly GeneralPool _pool = new();
    private readonly GeneralPoolStore _store;

    public GeneralPoolStoreTests()
    {
        Microsoft.EntityFrameworkCore.DbContextOptions<SqliteUserDbContext> options = SqliteUserDbContext.OptionsFor($"Data Source={_db}");
        _create = () => new SqliteUserDbContext(options);
        new EfUserPersistence(_create).MigrateDatabase();
        _store = new GeneralPoolStore(_create, _pool, NullLogger<GeneralPoolStore>.Instance);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_db);
        File.Delete(_seed);
    }

    private void WriteSeed(params (string Type, int Id, string Reason)[] rows)
        => File.WriteAllText(_seed, "{\"rows\":[" + string.Join(",", rows.Select(r => $"{{\"type\":\"{r.Type}\",\"id\":{r.Id},\"reason\":\"{r.Reason}\"}}")) + "]}");

    [Fact]
    public void Seed_SwitchesTheSeededItemsOffAndLeavesTheRestIn()
    {
        WriteSeed(("COSTUME", 10, "series: Summer"), ("WEAPON", 20, "freebie"));

        _store.SeedFromFile(_seed);

        Assert.True(_pool.Current.IsCostumeOff(10));
        Assert.True(_pool.Current.IsWeaponOff(20));
        Assert.False(_pool.Current.IsCostumeOff(11));
        Assert.False(_pool.Current.IsWeaponOff(10));
        Assert.Equal(2, _store.ListEntries().Count);
        Assert.Equal("series: Summer", _store.SeedReason(PossessionType.COSTUME, 10));
        Assert.All(_store.ListEntries(), e => Assert.False(_store.IsCustomized(e)));
    }

    [Fact]
    public void Set_CustomizesARow_AndASeedNeverChangesAnExistingRow()
    {
        WriteSeed(("COSTUME", 10, "series: Summer"));
        _store.SeedFromFile(_seed);

        _store.SetInPool(PossessionType.COSTUME, 10, inPool: true);
        _store.SetInPool(PossessionType.WEAPON, 30, inPool: false, note: "event weapon");

        Assert.False(_pool.Current.IsCostumeOff(10));
        Assert.True(_pool.Current.IsWeaponOff(30));
        Assert.True(_store.IsCustomized(_store.ListEntries().Single(e => e.PossessionId == 10)));
        Assert.Equal("event weapon", _store.ListEntries().Single(e => e.PossessionId == 30).AdminNote);

        // A restart, even with a seed that now also lists the administrator's item, keeps every choice.
        WriteSeed(("COSTUME", 10, "series: Summer, renamed"), ("WEAPON", 30, "freebie"));
        _store.SeedFromFile(_seed);
        Assert.False(_pool.Current.IsCostumeOff(10));
        Assert.True(_pool.Current.IsWeaponOff(30));

        // The administrator's out row now matches the seed: it isn't customized any more (no stale flag).
        Assert.False(_store.IsCustomized(_store.ListEntries().Single(e => e.PossessionId == 30)));
        Assert.Equal("series: Summer, renamed", _store.SeedReason(PossessionType.COSTUME, 10));
    }

    [Fact]
    public void Seed_AddsNewSeedRows_AndKeepsARowTheSeedDropped()
    {
        WriteSeed(("COSTUME", 10, "a"), ("COSTUME", 11, "b"));
        _store.SeedFromFile(_seed);

        WriteSeed(("COSTUME", 10, "a"), ("COSTUME", 12, "c"));
        _store.SeedFromFile(_seed);

        Assert.True(_pool.Current.IsCostumeOff(12));
        Assert.True(_pool.Current.IsCostumeOff(11));   // never altered; it now differs from the seed's default
        Assert.True(_store.IsCustomized(_store.ListEntries().Single(e => e.PossessionId == 11)));
    }

    [Fact]
    public void Reset_RewritesFromTheSeedFile()
    {
        WriteSeed(("COSTUME", 10, "series: Summer"));
        _store.SeedFromFile(_seed);
        _store.SetInPool(PossessionType.COSTUME, 10, inPool: true);
        _store.SetInPool(PossessionType.WEAPON, 30, inPool: false);

        _store.ResetToSeed(PossessionType.COSTUME, 10);
        Assert.True(_pool.Current.IsCostumeOff(10));
        Assert.True(_pool.Current.IsWeaponOff(30));

        _store.ResetToSeed();
        Assert.False(_pool.Current.IsWeaponOff(30));
        Assert.Single(_store.ListEntries());

        // Switching an administrator row back on removes it.
        _store.SetInPool(PossessionType.WEAPON, 30, inPool: false);
        _store.SetInPool(PossessionType.WEAPON, 30, inPool: true);
        Assert.Single(_store.ListEntries());
    }

    [Fact]
    public void SetRefresh_IsOffByDefaultAndTheLivePoolFollowsIt()
    {
        _store.SeedFromFile(_seed);
        long start = DateTimeOffset.Parse("2022-03-01T00:00:00Z").ToUnixTimeMilliseconds();
        Assert.Equal(start, _pool.Current.CutoffFor(start));
        int version = _pool.Current.Version;

        _store.SetRefresh(6, DateTimeOffset.Parse("2021-07-28T22:00:00Z"));

        Assert.Equal(DateTimeOffset.Parse("2022-01-28T22:00:00Z").ToUnixTimeMilliseconds(), _pool.Current.CutoffFor(start));
        Assert.Equal(6, _store.Refresh().Months);
        Assert.True(_pool.Current.Version > version);
    }

    [Fact]
    public void Pairs_SeedFillsMissingRows_SetCustomizes_ResetRewrites()
    {
        File.WriteAllText(_seed, "{\"pairs\":[{\"costume\":1,\"weapon\":11},{\"costume\":2,\"weapon\":12}],\"unpaired\":[3]}");
        CostumeWeaponPairs pairs = new();
        CostumeWeaponPairStore store = new(_create, pairs, NullLogger<CostumeWeaponPairStore>.Instance);

        store.SeedFromFile(_seed);
        Assert.Equal(11, pairs.Current.WeaponOf(1));
        Assert.True(pairs.Current.IsPaired(12));

        store.SetPair(1, 13);
        store.SetPair(2, 0);
        store.SeedFromFile(_seed);
        Assert.Equal(13, pairs.Current.WeaponOf(1));
        Assert.Equal(0, pairs.Current.WeaponOf(2));
        Assert.True(store.IsCustomized(1, 13));

        store.ResetToSeed(1);
        Assert.Equal(11, pairs.Current.WeaponOf(1));
        Assert.Equal(0, pairs.Current.WeaponOf(2));
        store.ResetToSeed();
        Assert.Equal(12, pairs.Current.WeaponOf(2));
    }

    [Fact]
    public void Banners_SeedSaveResetAndDifferences()
    {
        File.WriteAllText(_seed, """
            {
              "profiles": { "standard": { "tiers": [ { "rarity": "RARE", "kind": "WEAPON", "weight": 1 } ] },
                            "boosted": { "tiers": [ { "rarity": "SS_RARE", "kind": "WEAPON", "weight": 1 }, { "rarity": "RARE", "kind": "WEAPON", "weight": 9 } ] } },
              "phasePresets": { "freeDaily": [ { "slot": 2, "kind": "MULTI", "priceType": "GEM", "price": 0, "draws": 10, "limitScope": "PER_DAY", "limit": 1 } ] },
              "banners": [
                { "gachaId": 7, "title": "Seven", "featured": [ { "type": "WEAPON", "id": 201, "share": 0.5 } ] },
                { "gachaId": 8, "profile": "boosted", "phasePreset": "freeDaily" }
              ]
            }
            """);
        GachaBanners banners = new();
        GachaBannerStore store = new(_create, banners, NullLogger<GachaBannerStore>.Instance);

        store.SeedFromFile(_seed);
        BannerSetup seven = banners.Current.FindSetup(7)!;
        Assert.Equal("Seven", seven.Title);
        Assert.Equal(4, seven.Phases.Count);
        Assert.Equal(1, banners.Current.FindSetup(8)!.Phases.Single().EffectiveLimit);
        Assert.False(store.IsCustomized(seven));
        Assert.False(store.IsCustomized(banners.Current.FindSetup(8)!));

        // An edit is kept across a restart and differs from the seed in the parts that changed.
        store.SaveBanner(seven with { Featured = [], Profile = banners.Current.Profiles["boosted"], Enabled = false }, "admin");
        store.SeedFromFile(_seed);
        BannerSetup edited = banners.Current.FindSetup(7)!;
        Assert.Empty(edited.Featured);
        Assert.False(edited.Enabled);
        Assert.Equal([BannerPart.RATES, BannerPart.FEATURED, BannerPart.FLAGS], store.PartsDifferingFromSeed(edited));

        // A part reset puts only that part back; a full reset the whole banner (rows replaced together).
        store.ResetBannerToSeed(7, BannerPart.FEATURED);
        Assert.Single(banners.Current.FindSetup(7)!.Featured);
        Assert.Equal("boosted", banners.Current.FindSetup(7)!.Profile.Name);
        store.ResetBannerToSeed(7);
        Assert.False(store.IsCustomized(banners.Current.FindSetup(7)!));

        // A banner the seed doesn't have can be added and deleted.
        store.SaveBanner(new BannerSetup { GachaId = 9, Profile = banners.Current.Profiles["standard"] }, "admin");
        Assert.NotNull(banners.Current.FindSetup(9));
        store.DeleteBanner(9);
        Assert.Null(banners.Current.FindSetup(9));

        // A step that names a rate preset the server doesn't have is refused, and the banner stays as it was; a real one saves.
        BannerSetup eight = banners.Current.FindSetup(8)!;
        PhaseSetup step = eight.Phases.Single();
        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => store.SaveBanner(eight with { Phases = [step with { ProfileKey = "boostd" }] }, "admin"));
        Assert.Contains("'boostd'", refused.Message);
        Assert.Null(banners.Current.FindSetup(8)!.Phases.Single().ProfileKey);
        store.SaveBanner(eight with { Phases = [step with { ProfileKey = "standard" }] }, "admin");
        Assert.Equal("standard", banners.Current.FindSetup(8)!.Phases.Single().ProfileKey);
    }

    [Fact]
    public void Banners_AnUneditedRowFollowsTheSeed_AnEditedOneIsKeptAndFlagged()
    {
        static string SeedJson(string sevenTitle, double boostedRare, bool withEight) => $$"""
            {
              "profiles": { "boosted": { "tiers": [ { "rarity": "SS_RARE", "kind": "WEAPON", "weight": 1 }, { "rarity": "RARE", "kind": "WEAPON", "weight": {{boostedRare}} } ] } },
              "banners": [
                { "gachaId": 7, "title": "{{sevenTitle}}" },
                { "gachaId": 6, "title": "Six" }{{(withEight ? ", { \"gachaId\": 8, \"profile\": \"boosted\" }" : "")}}
              ]
            }
            """;
        File.WriteAllText(_seed, SeedJson("Seven", 9, withEight: true));
        GachaBanners banners = new();
        GachaBannerStore store = new(_create, banners, NullLogger<GachaBannerStore>.Instance);
        store.SeedFromFile(_seed);

        // Banner 6 and preset boosted are edited here; 7 and 8 are not.
        store.SaveBanner(banners.Current.FindSetup(6)! with { Title = "Six (edited)" }, "admin");
        RateProfile boosted = banners.Current.Profiles["boosted"];
        store.SavePreset(boosted with { Tiers = [new RateTier(RarityType.SS_RARE, TierKind.WEAPON, 2), new RateTier(RarityType.RARE, TierKind.WEAPON, 8)] });
        Assert.False(store.SeedIsNewer(6));

        // The seed changes 6 and 7 and the preset, and drops 8.
        File.WriteAllText(_seed, SeedJson("Seven (fixed)", 99, withEight: false).Replace("\"Six\"", "\"Six (fixed)\""));
        store.SeedFromFile(_seed);

        Assert.Equal("Seven (fixed)", banners.Current.FindSetup(7)!.Title);
        Assert.False(store.SeedIsNewer(7));
        Assert.Null(banners.Current.FindSetup(8));
        Assert.Equal("Six (edited)", banners.Current.FindSetup(6)!.Title);
        Assert.True(store.SeedIsNewer(6));
        Assert.Equal(2, banners.Current.Profiles["boosted"].Tiers.Single(t => t.Rarity == RarityType.SS_RARE).Weight);
        Assert.True(store.PresetSeedIsNewer("boosted"));

        // A restart keeps the edit; a reset takes the seed's, and the row follows the seed again.
        store.SeedFromFile(_seed);
        Assert.Equal("Six (edited)", banners.Current.FindSetup(6)!.Title);
        store.ResetBannerToSeed(6);
        store.ResetPreset("boosted");
        Assert.Equal("Six (fixed)", banners.Current.FindSetup(6)!.Title);
        Assert.False(store.SeedIsNewer(6));
        Assert.False(store.PresetSeedIsNewer("boosted"));
        Assert.Equal(99, banners.Current.Profiles["boosted"].Tiers.Single(t => t.Rarity == RarityType.RARE).Weight);
        File.WriteAllText(_seed, SeedJson("Seven", 9, withEight: false).Replace("\"Six\"", "\"Six (again)\""));
        store.SeedFromFile(_seed);
        Assert.Equal("Six (again)", banners.Current.FindSetup(6)!.Title);

        // A banner the seed never had is the admin's: a restart keeps it.
        store.SaveBanner(new BannerSetup { GachaId = 9, Profile = banners.Current.Profiles["standard"] }, "admin");
        store.SeedFromFile(_seed);
        Assert.NotNull(banners.Current.FindSetup(9));
    }

    [Fact]
    public void Banners_TheRealSeedReadsBackFromTheTablesUnchanged()
    {
        GachaBanners banners = new();
        GachaBannerStore store = new(_create, banners, NullLogger<GachaBannerStore>.Instance);
        store.SeedFromFile(GachaSeed.DefaultPath);

        GachaTable seed = GachaSeed.LoadSeedFile(GachaSeed.DefaultPath);
        Assert.Equal(seed.All.Count, banners.Current.All.Count);
        Assert.All(seed.All, b => Assert.Equal(GachaSeed.CanonicalJson(b), GachaSeed.CanonicalJson(banners.Current.FindSetup(b.GachaId)!)));
        Assert.All(banners.Current.All, b => Assert.False(store.IsCustomized(b)));
        Assert.Equal(seed.Profiles.Keys.Order(), banners.Current.Profiles.Keys.Order());
    }
}
