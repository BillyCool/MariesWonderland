using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Omikuji;
using MariesWonderland.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace MariesWonderland.Tests.Services;

/// <summary>The fortune draw tables: the seed fills missing rows and never changes one; rewards survive the database.</summary>
public sealed class OmikujiStoreTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"mw-omikuji-{Guid.NewGuid():N}.db");
    private readonly Func<UserDbContext> _create;
    private readonly OmikujiTable _table = new();
    private readonly OmikujiStore _store;

    public OmikujiStoreTests()
    {
        DbContextOptions<SqliteUserDbContext> options = SqliteUserDbContext.OptionsFor($"Data Source={_db}");
        _create = () => new SqliteUserDbContext(options);
        new EfUserPersistence(_create).MigrateDatabase();
        _store = new OmikujiStore(_create, _table, NullLogger<OmikujiStore>.Instance);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_db);
    }

    [Fact]
    public void Seed_FillsTheTables_AndTheLiveTableReadsThemBack()
    {
        _store.SeedFromFile(OmikujiStore.DefaultSeedPath);

        Assert.Equal(7, _table.Events.Count);
        EntitySOmikujiFortune mama = _table.FindEvent(6)!.Fortunes[0];
        Assert.Equal(601, mama.ResultAssetId);
        Assert.Contains(mama.Rewards, r => r.PossessionType == PossessionType.CONSUMABLE_ITEM && r.PossessionId == 1006 && r.Count == 3);
        Assert.Equal(15, _table.FindEvent(6)!.GuaranteedMamaDraw);
    }

    [Fact]
    public void Seed_NeverChangesAnExistingRow()
    {
        _store.SeedFromFile(OmikujiStore.DefaultSeedPath);
        using (UserDbContext db = _create())
        {
            db.Omikuji.AsTracking().Single(e => e.OmikujiId == 3).GuaranteedMamaDraw = 2;
            EntitySOmikujiFortune little = db.OmikujiFortunes.AsTracking().Single(f => f.OmikujiId == 3 && f.ResultAssetId == 305);
            little.Weight = 99;
            little.Rewards = [new OmikujiReward { PossessionType = PossessionType.CONSUMABLE_ITEM, PossessionId = 1, Count = 5 }];
            db.SaveChanges();
        }

        _store.SeedFromFile(OmikujiStore.DefaultSeedPath);

        OmikujiEvent newYear = _table.FindEvent(3)!;
        Assert.Equal(2, newYear.GuaranteedMamaDraw);
        EntitySOmikujiFortune edited = newYear.Fortunes.Single(f => f.ResultAssetId == 305);
        Assert.Equal(99, edited.Weight);
        Assert.Equal(5, Assert.Single(edited.Rewards).Count);
    }
}
