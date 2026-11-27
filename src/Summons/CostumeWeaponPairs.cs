using System.Text.Json;
using MariesWonderland.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MariesWonderland.Summons;

/// <summary>A costume and the weapon it always comes with (<see cref="WeaponId"/> 0 = an administrator removed the pair).</summary>
public sealed class CostumeWeaponPair
{
    public int CostumeId { get; set; }

    public int WeaponId { get; set; }
}

/// <summary>
/// The one costume to weapon pairing every gacha path uses (draws, slides, the general pool page, the validator). The
/// live copy is immutable and replaced as a whole; <see cref="Version"/> changes with every replacement.
/// </summary>
public sealed class CostumeWeaponPairs
{
    private volatile Snapshot _current;

    public CostumeWeaponPairs() : this(new Dictionary<int, int>())
    {
    }

    public CostumeWeaponPairs(IReadOnlyDictionary<int, int> costumeToWeapon)
    {
        _current = new Snapshot(costumeToWeapon, 0);
    }

    public Snapshot Current => _current;

    public int Version => _current.Version;

    public void ReplacePairs(IReadOnlyDictionary<int, int> costumeToWeapon) => _current = new Snapshot(costumeToWeapon, _current.Version + 1);

    /// <summary>An immutable pairing.</summary>
    public sealed class Snapshot
    {
        public Snapshot(IReadOnlyDictionary<int, int> costumeToWeapon, int version)
        {
            CostumeToWeapon = costumeToWeapon.Where(p => p.Value > 0).ToDictionary(p => p.Key, p => p.Value);
            WeaponToCostume = CostumeToWeapon.GroupBy(p => p.Value).ToDictionary(g => g.Key, g => g.Min(p => p.Key));
            Version = version;
        }

        public IReadOnlyDictionary<int, int> CostumeToWeapon { get; }

        public IReadOnlyDictionary<int, int> WeaponToCostume { get; }

        public int Version { get; }

        /// <summary>The costume's weapon, 0 when it has none.</summary>
        public int WeaponOf(int costumeId) => CostumeToWeapon.GetValueOrDefault(costumeId);

        /// <summary>Whether the weapon comes with a costume (then it never drops alone).</summary>
        public bool IsPaired(int weaponId) => WeaponToCostume.ContainsKey(weaponId);
    }
}

/// <summary>
/// The pairing in the database (table <c>CostumeWeaponPairs</c>). The seed (<c>Data/Custom/CostumeWeaponPairs.json</c>) is
/// fixed: <see cref="SeedFromFile"/> inserts the pairs that have no row and never changes a row; a row differs from the seed only
/// when an administrator changed it; <see cref="ResetToSeed"/> puts the seed's pair back.
/// </summary>
public sealed class CostumeWeaponPairStore(Func<UserDbContext> createContext, CostumeWeaponPairs pairs, ILogger<CostumeWeaponPairStore> logger)
{
    public static readonly string DefaultSeedPath = Path.Combine(AppContext.BaseDirectory, "Data", "Custom", "CostumeWeaponPairs.json");

    private readonly Lock _lock = new();
    private string _seedPath = DefaultSeedPath;
    private IReadOnlyDictionary<int, int> _seed = new Dictionary<int, int>();

    public CostumeWeaponPairs Pairs => pairs;

    /// <summary>The seed's pairs (costume to weapon).</summary>
    public IReadOnlyDictionary<int, int> SeedPairs => _seed;

    /// <summary>Reads the seed, inserts the pairs that have no row and reloads the live pairing.</summary>
    public void SeedFromFile(string path)
    {
        lock (_lock)
        {
            _seedPath = path;
            _seed = ReadSeed(path);
            using UserDbContext db = createContext();
            HashSet<int> existing = [.. db.CostumeWeaponPairs.Select(p => p.CostumeId)];
            int added = 0;
            foreach ((int costumeId, int weaponId) in _seed.Where(p => !existing.Contains(p.Key)))
            {
                db.CostumeWeaponPairs.Add(new CostumeWeaponPair { CostumeId = costumeId, WeaponId = weaponId });
                added++;
            }

            db.SaveChanges();
            logger.LogInformation("Costume weapon pairs {Path}: {Added} added", path, added);
            ReloadFromDatabase();
        }
    }

    public void ReloadFromDatabase()
    {
        lock (_lock)
        {
            using UserDbContext db = createContext();
            pairs.ReplacePairs(db.CostumeWeaponPairs.ToDictionary(p => p.CostumeId, p => p.WeaponId));
        }
    }

    /// <summary>Every row.</summary>
    public List<CostumeWeaponPair> ListPairRows()
    {
        using UserDbContext db = createContext();
        return [.. db.CostumeWeaponPairs.OrderBy(p => p.CostumeId)];
    }

    /// <summary>Whether the costume's pair differs from the seed's.</summary>
    public bool IsCustomized(int costumeId, int weaponId) => _seed.GetValueOrDefault(costumeId) != weaponId;

    /// <summary>Sets a costume's weapon (0 = no weapon).</summary>
    public void SetPair(int costumeId, int weaponId)
    {
        lock (_lock)
        {
            using UserDbContext db = createContext();
            CostumeWeaponPair? row = db.CostumeWeaponPairs.AsTracking().FirstOrDefault(p => p.CostumeId == costumeId);
            if (row == null)
            {
                db.CostumeWeaponPairs.Add(new CostumeWeaponPair { CostumeId = costumeId, WeaponId = weaponId });
            }
            else
            {
                row.WeaponId = weaponId;
            }

            db.SaveChanges();
            ReloadFromDatabase();
        }
    }

    /// <summary>Puts one costume's pair back to the seed's, or every pair when <paramref name="costumeId"/> is null.</summary>
    public void ResetToSeed(int? costumeId = null)
    {
        lock (_lock)
        {
            _seed = ReadSeed(_seedPath);
            using UserDbContext db = createContext();
            db.CostumeWeaponPairs.RemoveRange(db.CostumeWeaponPairs.AsTracking().Where(p => costumeId == null || p.CostumeId == costumeId));
            db.SaveChanges();
            foreach ((int id, int weaponId) in _seed.Where(p => costumeId == null || p.Key == costumeId))
            {
                db.CostumeWeaponPairs.Add(new CostumeWeaponPair { CostumeId = id, WeaponId = weaponId });
            }

            db.SaveChanges();
            ReloadFromDatabase();
        }
    }

    /// <summary>The pairs of a seed file.</summary>
    public static Dictionary<int, int> ReadSeed(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        SeedFile? file = JsonSerializer.Deserialize<SeedFile>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        return (file?.Pairs ?? []).Where(p => p.Costume > 0 && p.Weapon > 0).ToDictionary(p => p.Costume, p => p.Weapon);
    }

    private sealed record SeedFile(List<SeedPair>? Pairs);

    private sealed record SeedPair(int Costume, int Weapon, string? Source);
}
