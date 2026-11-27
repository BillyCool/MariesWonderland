using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MariesWonderland.Accounts;
using MariesWonderland.Models.Type;
using MariesWonderland.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MariesWonderland.Summons;

/// <summary>
/// One costume or weapon whose general pool membership is stored: every seeded item (the seed puts it out) and every item
/// an administrator switched. An item without a row is in. <see cref="PossessionType"/> is COSTUME or WEAPON.
/// </summary>
public sealed class GeneralPoolEntry
{
    public int PossessionType { get; set; }

    public int PossessionId { get; set; }

    public bool InPool { get; set; }

    /// <summary>The administrator's note, if any.</summary>
    public string AdminNote { get; set; } = "";
}

/// <summary>
/// The general pool in the database. The seed (<c>Data/Custom/GeneralPoolSeed.json</c>) is fixed: <see cref="SeedFromFile"/>
/// inserts the seeded rows that are missing and never changes a row, so whatever an administrator set stays. Whether an
/// item differs from its default is worked out against the seed (<see cref="IsCustomized"/>); <see cref="ResetToSeed"/> puts
/// items back to the seed. Every change reloads the live <see cref="GeneralPool"/>.
/// </summary>
public sealed class GeneralPoolStore(Func<UserDbContext> createContext, GeneralPool pool, ILogger<GeneralPoolStore> logger)
{
    public const string RefreshMonthsKey = "GeneralPoolRefreshMonths";
    public const string RefreshFromKey = "GeneralPoolRefreshFrom";

    /// <summary>The launch banner's start; the refresh schedule counts from it unless the setting says otherwise.</summary>
    public static readonly DateTimeOffset DefaultRefreshFrom = DateTimeOffset.Parse("2021-07-28T22:00:00Z", CultureInfo.InvariantCulture);

    public static readonly string DefaultSeedPath = Path.Combine(AppContext.BaseDirectory, "Data", "Custom", "GeneralPoolSeed.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Lock _lock = new();
    private string _seedPath = DefaultSeedPath;
    private IReadOnlyDictionary<(int Type, int Id), string> _seed = new Dictionary<(int, int), string>();

    /// <summary>The live pool the draw code reads.</summary>
    public GeneralPool Pool => pool;

    /// <summary>Reads the seed, inserts its missing rows and reloads the live pool. A missing file seeds nothing.</summary>
    public void SeedFromFile(string path)
    {
        lock (_lock)
        {
            _seedPath = path;
            _seed = ReadSeed(path);
            using UserDbContext db = createContext();
            HashSet<(int, int)> existing = [.. db.GeneralPoolEntries.Select(e => new { e.PossessionType, e.PossessionId }).AsEnumerable().Select(e => (e.PossessionType, e.PossessionId))];
            int added = 0;
            foreach ((int type, int id) in _seed.Keys.Where(k => !existing.Contains(k)))
            {
                db.GeneralPoolEntries.Add(new GeneralPoolEntry { PossessionType = type, PossessionId = id, InPool = false });
                added++;
            }

            db.SaveChanges();
            logger.LogInformation("General pool seed {Path}: {Added} rows added", path, added);
            ReloadFromDatabase();
        }
    }

    /// <summary>Reads the table and the refresh settings and replaces the live pool's rules.</summary>
    public void ReloadFromDatabase()
    {
        lock (_lock)
        {
            using UserDbContext db = createContext();
            List<GeneralPoolEntry> off = [.. db.GeneralPoolEntries.Where(e => !e.InPool)];
            (DateTimeOffset? from, int months) = ReadRefresh(db);
            pool.ReplaceRules(
                off.Where(e => e.PossessionType == (int)PossessionType.COSTUME).Select(e => e.PossessionId),
                off.Where(e => e.PossessionType == (int)PossessionType.WEAPON).Select(e => e.PossessionId),
                from,
                months);
        }
    }

    /// <summary>Every row, for the admin screen.</summary>
    public List<GeneralPoolEntry> ListEntries()
    {
        using UserDbContext db = createContext();
        return [.. db.GeneralPoolEntries.OrderBy(e => e.PossessionType).ThenBy(e => e.PossessionId)];
    }

    /// <summary>Whether the seed puts the item out of the pool, and why.</summary>
    public string? SeedReason(PossessionType type, int id) => _seed.TryGetValue(((int)type, id), out string? reason) ? reason : null;

    /// <summary>Whether the item is in the pool by default (not in the seed).</summary>
    public bool DefaultInPool(PossessionType type, int id) => !_seed.ContainsKey(((int)type, id));

    /// <summary>Whether a row's state differs from the seed's default.</summary>
    public bool IsCustomized(GeneralPoolEntry entry) => entry.InPool != DefaultInPool((PossessionType)entry.PossessionType, entry.PossessionId);

    /// <summary>The refresh settings: the moment they count from and the months between refreshes (0 = off).</summary>
    public (DateTimeOffset From, int Months) Refresh()
    {
        using UserDbContext db = createContext();
        (DateTimeOffset? from, int months) = ReadRefresh(db);
        return (from ?? DefaultRefreshFrom, months);
    }

    /// <summary>Switches one costume or weapon in or out of the pool. A row back at the default of an unseeded item is deleted.</summary>
    public void SetInPool(PossessionType type, int id, bool inPool, string? note = null)
    {
        lock (_lock)
        {
            using UserDbContext db = createContext();
            GeneralPoolEntry? entry = db.GeneralPoolEntries.AsTracking().FirstOrDefault(e => e.PossessionType == (int)type && e.PossessionId == id);
            bool seeded = !DefaultInPool(type, id);
            if (entry == null)
            {
                entry = new GeneralPoolEntry { PossessionType = (int)type, PossessionId = id };
                db.GeneralPoolEntries.Add(entry);
            }

            entry.InPool = inPool;
            entry.AdminNote = note ?? entry.AdminNote;
            if (!seeded && inPool && entry.AdminNote == "")
            {
                db.GeneralPoolEntries.Remove(entry);
            }

            db.SaveChanges();
            ReloadFromDatabase();
        }
    }

    /// <summary>Puts one item back to the seed, or every item when <paramref name="type"/> is null (the seed file is read again).</summary>
    public void ResetToSeed(PossessionType? type = null, int id = 0)
    {
        lock (_lock)
        {
            _seed = ReadSeed(_seedPath);
            using UserDbContext db = createContext();
            db.GeneralPoolEntries.RemoveRange(db.GeneralPoolEntries.AsTracking().Where(e => type == null || (e.PossessionType == (int)type && e.PossessionId == id)));
            db.SaveChanges();
            foreach ((int seedType, int seedId) in _seed.Keys.Where(k => type == null || (k.Type == (int)type && k.Id == id)))
            {
                db.GeneralPoolEntries.Add(new GeneralPoolEntry { PossessionType = seedType, PossessionId = seedId, InPool = false });
            }

            db.SaveChanges();
            ReloadFromDatabase();
        }
    }

    /// <summary>Sets the refresh: every <paramref name="months"/> months (0 = off) counting from <paramref name="from"/>.</summary>
    public void SetRefresh(int months, DateTimeOffset from)
    {
        lock (_lock)
        {
            using UserDbContext db = createContext();
            UpsertSetting(db, RefreshMonthsKey, Math.Max(0, months).ToString(CultureInfo.InvariantCulture));
            UpsertSetting(db, RefreshFromKey, from.ToString("o", CultureInfo.InvariantCulture));
            db.SaveChanges();
            ReloadFromDatabase();
        }
    }

    private static void UpsertSetting(UserDbContext db, string key, string value)
    {
        ServerSetting? row = db.ServerSettings.AsTracking().FirstOrDefault(s => s.Key == key);
        if (row == null)
        {
            db.ServerSettings.Add(new ServerSetting { Key = key, Value = value });
        }
        else
        {
            row.Value = value;
        }
    }

    private static (DateTimeOffset? From, int Months) ReadRefresh(UserDbContext db)
    {
        Dictionary<string, string> settings = db.ServerSettings.Where(s => s.Key == RefreshMonthsKey || s.Key == RefreshFromKey).ToDictionary(s => s.Key, s => s.Value);
        int months = settings.TryGetValue(RefreshMonthsKey, out string? m) && int.TryParse(m, CultureInfo.InvariantCulture, out int parsed) ? Math.Max(0, parsed) : 0;
        DateTimeOffset from = settings.TryGetValue(RefreshFromKey, out string? f) && DateTimeOffset.TryParse(f, CultureInfo.InvariantCulture, out DateTimeOffset parsedFrom) ? parsedFrom : DefaultRefreshFrom;
        return (from, months);
    }

    private static Dictionary<(int Type, int Id), string> ReadSeed(string path)
    {
        Dictionary<(int, int), string> seed = [];
        if (!File.Exists(path))
        {
            return seed;
        }

        SeedFile? file = JsonSerializer.Deserialize<SeedFile>(File.ReadAllText(path), JsonOptions);
        foreach (SeedRow row in file?.Rows ?? [])
        {
            if (row.Type is PossessionType.COSTUME or PossessionType.WEAPON && row.Id > 0)
            {
                seed[((int)row.Type, row.Id)] = row.Reason;
            }
        }

        return seed;
    }

    private sealed record SeedFile(List<SeedRow>? Rows);

    private sealed record SeedRow(PossessionType Type, int Id, string Reason = "");
}
