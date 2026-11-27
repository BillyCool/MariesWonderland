using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MariesWonderland.Models.Entities;
using MariesWonderland.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MariesWonderland.Summons;

/// <summary>A part of a banner's setup that can be reset on its own.</summary>
public enum BannerPart
{
    /// <summary>The rate profile and the last-slot guarantee.</summary>
    RATES,

    /// <summary>Featured items, rules and exclusive tiers.</summary>
    FEATURED,

    /// <summary>Price phases and their bonuses.</summary>
    PHASES,

    /// <summary>Title, source, flags, the element or skill filter, the shard.</summary>
    FLAGS
}

/// <summary>
/// The banner setups and rate presets in the database (<see cref="EntitySGachaBanner"/>, <see cref="EntitySGachaPreset"/>),
/// seeded from <c>Data/Custom/Gachas.json</c>. Each row keeps the fingerprint of the seed version it was made from
/// (<c>SeedHash</c>). At startup (<see cref="SeedFromFile"/>) a missing row is added, and an unedited row (its own fingerprint is
/// still its <c>SeedHash</c>) follows the seed: it is rewritten when the seed changed and deleted when the seed dropped it.
/// An edited row is kept; <see cref="SeedIsNewer"/> tells the admin pages the seed has moved on since. <see cref="ResetBannerToSeed"/>
/// rewrites a row from the seed file. Every write swaps the live <see cref="GachaBanners"/> table as a whole.
/// </summary>
public sealed class GachaBannerStore(Func<UserDbContext> createContext, GachaBanners banners, ILogger<GachaBannerStore> logger)
{
    private static readonly JsonSerializerOptions BodyOptions = new(GachaSeed.JsonOptions) { WriteIndented = false };

    private readonly Lock _lock = new();
    private string _seedPath = GachaSeed.DefaultPath;
    private GachaTable _seed = GachaTable.Empty;
    private Dictionary<int, RowState> _bannerRows = [];
    private Dictionary<string, RowState> _presetRows = [];

    public GachaBanners Banners => banners;

    /// <summary>The seed as last read.</summary>
    public GachaTable SeedTable => _seed;

    /// <summary>Reads the seed, brings the rows in line with it (see the class summary) and loads the live table.</summary>
    public void SeedFromFile(string path)
    {
        lock (_lock)
        {
            _seedPath = path;
            _seed = File.Exists(path) ? GachaSeed.LoadSeedFile(path) : GachaTable.Empty;
            using UserDbContext db = createContext();
            // Banners first: a preset the seed dropped can go once no banner row names it.
            SyncCounts banners = SyncBanners(db);
            db.SaveChanges();
            SyncCounts presets = SyncPresets(db);
            db.SaveChanges();
            logger.LogInformation("Gacha seed {Path}: presets {Presets}; banners {Banners}", path, presets, banners);
            LoadFromDatabase();
        }
    }

    /// <summary>Reads both tables and replaces the live banner setups.</summary>
    public GachaTable LoadFromDatabase()
    {
        lock (_lock)
        {
            using UserDbContext db = createContext();
            List<EntitySGachaPreset> presetRows = [.. db.GachaPresets];
            Dictionary<string, RateProfile> profiles = presetRows.Select(ToProfile).OfType<RateProfile>().ToDictionary(p => p.Name);
            profiles.TryAdd(GachaTable.Standard.Name, GachaTable.Standard);
            Dictionary<string, IReadOnlyList<PhaseSetup>> phasePresets = _seed.PhasePresetsByName.ToDictionary(p => p.Key, p => p.Value);
            List<EntitySGachaBanner> bannerRows = [.. db.GachaBanners];
            List<BannerSetup> setups = [.. bannerRows.Select(row => ToSetup(row, profiles, phasePresets)).OfType<BannerSetup>()];
            _presetRows = presetRows.ToDictionary(p => p.Key, p => new RowState(p.SeedHash, FingerprintOf(p)));
            _bannerRows = bannerRows.ToDictionary(b => b.GachaId, b => new RowState(b.SeedHash, FingerprintOf(b)));
            GachaTable table = new(setups, profiles, _seed.PhasePresetsByName);
            banners.ReplaceTable(table);
            return table;
        }
    }

    /// <summary>The seed's setup of a banner, null when the seed doesn't have it.</summary>
    public BannerSetup? SeedOf(int gachaId) => _seed.FindSetup(gachaId);

    /// <summary>Whether a banner differs from the seed (or isn't in it).</summary>
    public bool IsCustomized(BannerSetup setup) => SeedOf(setup.GachaId) is not { } seed || GachaSeed.CanonicalJson(seed) != GachaSeed.CanonicalJson(setup);

    /// <summary>Whether a banner was edited here and the seed has changed it since (startup kept the edit; Reset takes the seed's).</summary>
    public bool SeedIsNewer(int gachaId)
        => _bannerRows.TryGetValue(gachaId, out RowState? row) && row.Edited && SeedOf(gachaId) is { } seed && SeedHash(seed) != row.SeedHash;

    /// <summary>As <see cref="SeedIsNewer"/>, for a rate preset.</summary>
    public bool PresetSeedIsNewer(string key)
        => _presetRows.TryGetValue(key, out RowState? row) && row.Edited && _seed.Profiles.TryGetValue(key, out RateProfile? seed) && SeedHash(seed) != row.SeedHash;

    /// <summary>The parts of a banner that differ from the seed's.</summary>
    public List<BannerPart> PartsDifferingFromSeed(BannerSetup setup)
    {
        BannerSetup? seed = SeedOf(setup.GachaId);
        if (seed == null)
        {
            return [.. Enum.GetValues<BannerPart>()];
        }

        return [.. Enum.GetValues<BannerPart>().Where(part => GachaSeed.CanonicalJson(CopyPart(part, seed, setup with { })) != GachaSeed.CanonicalJson(setup))];
    }

    /// <summary>Saves a banner (its preset too when the server doesn't have it); the caller has validated it.</summary>
    public void SaveBanner(BannerSetup setup, string editedBy)
    {
        HashSet<string> presets = [.. banners.Current.Profiles.Keys, setup.Profile.Name];
        List<string> errors = [.. GachaSeed.CheckProfile(setup.Profile), .. GachaSeed.CheckBanner(setup), .. GachaSeed.CheckPhaseProfiles(setup, presets)];
        if (errors.Count > 0)
        {
            throw new InvalidDataException(string.Join(" ", errors));
        }

        lock (_lock)
        {
            using UserDbContext db = createContext();
            UpsertBannerRow(db, setup, editedBy);
            db.SaveChanges();
            LoadFromDatabase();
        }
    }

    /// <summary>Puts a banner back to the seed (the seed file is read again), or only one part of it. A banner the seed lacks is deleted.</summary>
    public void ResetBannerToSeed(int gachaId, BannerPart? part = null)
    {
        lock (_lock)
        {
            _seed = File.Exists(_seedPath) ? GachaSeed.LoadSeedFile(_seedPath) : GachaTable.Empty;
            BannerSetup? seed = _seed.FindSetup(gachaId);
            BannerSetup? current = banners.Current.FindSetup(gachaId);
            if (seed == null)
            {
                DeleteBanner(gachaId);
                return;
            }

            BannerSetup result = part is { } only && current != null ? CopyPart(only, seed, current) : seed;
            using UserDbContext db = createContext();
            UpsertBannerRow(db, result, "reset");
            db.SaveChanges();
            LoadFromDatabase();
        }
    }

    /// <summary>Deletes a banner. A seeded one comes back at the next start; disable it instead to keep it out.</summary>
    public void DeleteBanner(int gachaId)
    {
        lock (_lock)
        {
            using UserDbContext db = createContext();
            db.GachaBanners.RemoveRange(db.GachaBanners.AsTracking().Where(b => b.GachaId == gachaId));
            db.SaveChanges();
            LoadFromDatabase();
        }
    }

    /// <summary>Adds or replaces a rate preset. Every banner that uses it follows.</summary>
    public void SavePreset(RateProfile profile, string editedBy = "admin")
    {
        List<string> errors = GachaSeed.CheckProfile(profile);
        if (errors.Count > 0 || string.IsNullOrWhiteSpace(profile.Name))
        {
            throw new InvalidDataException(string.Join(" ", errors.DefaultIfEmpty("A preset needs a name.")));
        }

        lock (_lock)
        {
            using UserDbContext db = createContext();
            WritePreset(db, profile, editedBy);
            db.SaveChanges();
            LoadFromDatabase();
        }
    }

    /// <summary>Puts a preset back to the seed's (the seed file is read again).</summary>
    public void ResetPreset(string key)
    {
        lock (_lock)
        {
            _seed = File.Exists(_seedPath) ? GachaSeed.LoadSeedFile(_seedPath) : GachaTable.Empty;
            if (_seed.Profiles.TryGetValue(key, out RateProfile? profile))
            {
                SavePreset(profile, "reset");
            }
        }
    }

    /// <summary>Points banners at a preset.</summary>
    public void ApplyPreset(string key, IEnumerable<int> gachaIds, string editedBy)
    {
        if (!banners.Current.Profiles.TryGetValue(key, out RateProfile? profile))
        {
            throw new InvalidDataException($"There is no preset '{key}'.");
        }

        foreach (int gachaId in gachaIds)
        {
            SaveBanner(banners.Current.SetupOf(gachaId) with { Profile = profile }, editedBy);
        }
    }

    /// <summary>The <paramref name="part"/> of <paramref name="from"/> put into <paramref name="into"/>.</summary>
    public static BannerSetup CopyPart(BannerPart part, BannerSetup from, BannerSetup into) => part switch
    {
        BannerPart.RATES => into with { Profile = from.Profile, Guarantee = from.Guarantee, BoostOtherSlots = from.BoostOtherSlots },
        BannerPart.FEATURED => into with { Featured = from.Featured, Rules = from.Rules, ExclusiveTiers = from.ExclusiveTiers, UnownedCostumes = from.UnownedCostumes },
        BannerPart.PHASES => into with { Phases = from.Phases },
        _ => into with
        {
            Title = from.Title,
            Source = from.Source,
            Enabled = from.Enabled,
            SharesMedalOf = from.SharesMedalOf,
            WeaponAttribute = from.WeaponAttribute,
            WeaponSkillBehaviour = from.WeaponSkillBehaviour,
            AwakeningGrant = from.AwakeningGrant,
            DuplicateRankWeights = from.DuplicateRankWeights,
            Listing = from.Listing,
            StepUp = from.StepUp,
            MaxRounds = from.MaxRounds
        }
    };

    #region Rows

    /// <summary>A row's seed fingerprint and its own; equal = not edited here.</summary>
    private sealed record RowState(string? SeedHash, string Own)
    {
        public bool Edited => SeedHash != Own;
    }

    /// <summary>What a seed sync did, for the log.</summary>
    private sealed record SyncCounts(int Added, int Updated, int Removed, int KeptEdited)
    {
        public override string ToString() => $"{Added} added, {Updated} updated, {Removed} removed, {KeptEdited} edited and kept";
    }

    private SyncCounts SyncPresets(UserDbContext db)
    {
        Dictionary<string, EntitySGachaPreset> rows = db.GachaPresets.AsTracking().ToDictionary(p => p.Key);
        int added = 0, updated = 0, removed = 0, kept = 0;
        foreach (RateProfile profile in _seed.Profiles.Values)
        {
            EntitySGachaPreset seeded = ToRow(profile, SeedHash(profile), "seed");
            if (!rows.TryGetValue(profile.Name, out EntitySGachaPreset? row))
            {
                db.GachaPresets.Add(seeded);
                added++;
            }
            else if (row.SeedHash != seeded.SeedHash)
            {
                if (FingerprintOf(row) == row.SeedHash)
                {
                    db.Entry(row).CurrentValues.SetValues(seeded);
                    updated++;
                }
                else
                {
                    logger.LogInformation("Gacha preset {Key} was edited here and the seed changed it since; the edit is kept", profile.Name);
                    kept++;
                }
            }
        }

        HashSet<string> used = [.. db.GachaBanners.Select(b => b.ProfileKey)];
        foreach (EntitySGachaPreset row in rows.Values.Where(r => r.SeedHash != null && !_seed.Profiles.ContainsKey(r.Key) && FingerprintOf(r) == r.SeedHash && !used.Contains(r.Key)))
        {
            db.GachaPresets.Remove(row);
            removed++;
        }

        return new SyncCounts(added, updated, removed, kept);
    }

    private SyncCounts SyncBanners(UserDbContext db)
    {
        Dictionary<int, EntitySGachaBanner> rows = db.GachaBanners.AsTracking().ToDictionary(b => b.GachaId);
        int added = 0, updated = 0, removed = 0, kept = 0;
        foreach (BannerSetup banner in _seed.All)
        {
            EntitySGachaBanner seeded = ToRow(banner, SeedHash(banner), "seed");
            if (!rows.TryGetValue(banner.GachaId, out EntitySGachaBanner? row))
            {
                db.GachaBanners.Add(seeded);
                added++;
            }
            else if (row.SeedHash != seeded.SeedHash)
            {
                if (FingerprintOf(row) == row.SeedHash)
                {
                    db.Entry(row).CurrentValues.SetValues(seeded);
                    updated++;
                }
                else
                {
                    logger.LogInformation("Gacha banner {GachaId} was edited here and the seed changed it since; the edit is kept", banner.GachaId);
                    kept++;
                }
            }
        }

        HashSet<int> inSeed = [.. _seed.All.Select(b => b.GachaId)];
        foreach (EntitySGachaBanner row in rows.Values.Where(r => r.SeedHash != null && !inSeed.Contains(r.GachaId) && FingerprintOf(r) == r.SeedHash))
        {
            db.GachaBanners.Remove(row);
            removed++;
        }

        return new SyncCounts(added, updated, removed, kept);
    }

    /// <summary>Upserts a banner's row (and its preset's when missing), stamped with the seed's current fingerprint.</summary>
    private void UpsertBannerRow(UserDbContext db, BannerSetup setup, string editedBy)
    {
        if (!db.GachaPresets.Any(p => p.Key == setup.Profile.Name))
        {
            WritePreset(db, setup.Profile, editedBy);
        }

        EntitySGachaBanner fresh = ToRow(setup, SeedOf(setup.GachaId) is { } seed ? SeedHash(seed) : null, editedBy);
        EntitySGachaBanner? row = db.GachaBanners.AsTracking().FirstOrDefault(b => b.GachaId == setup.GachaId);
        if (row == null)
        {
            db.GachaBanners.Add(fresh);
        }
        else
        {
            db.Entry(row).CurrentValues.SetValues(fresh);
        }
    }

    private void WritePreset(UserDbContext db, RateProfile profile, string by)
    {
        EntitySGachaPreset fresh = ToRow(profile, _seed.Profiles.TryGetValue(profile.Name, out RateProfile? seed) ? SeedHash(seed) : null, by);
        EntitySGachaPreset? row = db.GachaPresets.AsTracking().FirstOrDefault(p => p.Key == profile.Name);
        if (row == null)
        {
            db.GachaPresets.Add(fresh);
        }
        else
        {
            db.Entry(row).CurrentValues.SetValues(fresh);
        }
    }

    private static EntitySGachaBanner ToRow(BannerSetup banner, string? seedHash, string editedBy)
    {
        // The body is the seed's banner shape without the key and the columns' fields; phases are always listed.
        BannerDto dto = BannerDto.From(banner, new Dictionary<string, IReadOnlyList<PhaseSetup>>()) with { Title = null, Profile = null, Enabled = null, Listing = null };
        JsonObject body = JsonSerializer.SerializeToNode(dto, BodyOptions)!.AsObject();
        body.Remove("gachaId");
        return new EntitySGachaBanner
        {
            GachaId = banner.GachaId,
            Title = banner.Title,
            Enabled = banner.Enabled,
            ProfileKey = banner.Profile.Name,
            ListingAsset = banner.Listing?.Asset,
            StartDatetime = banner.Listing?.Start ?? 0,
            EndDatetime = banner.Listing?.End ?? 0,
            SortOrder = banner.Listing?.SortOrder ?? 0,
            Body = body.ToJsonString(BodyOptions),
            SeedHash = seedHash,
            UpdatedAt = DateTimeOffset.UtcNow,
            UpdatedBy = editedBy
        };
    }

    private static EntitySGachaPreset ToRow(RateProfile profile, string? seedHash, string by) => new()
    {
        Key = profile.Name,
        Title = profile.Title,
        Body = JsonSerializer.Serialize(ProfileDto.From(profile) with { Title = null }, BodyOptions),
        SeedHash = seedHash,
        UpdatedAt = DateTimeOffset.UtcNow,
        UpdatedBy = by
    };

    private BannerSetup? ToSetup(EntitySGachaBanner row, Dictionary<string, RateProfile> profiles, Dictionary<string, IReadOnlyList<PhaseSetup>> phasePresets)
    {
        string profile = row.ProfileKey;
        if (!profiles.ContainsKey(profile))
        {
            logger.LogWarning("Gacha banner {GachaId} names a missing preset '{Preset}'; it uses the standard one", row.GachaId, profile);
            profile = GachaTable.Standard.Name;
        }

        List<string> errors = [];
        BannerSetup? setup = null;
        try
        {
            BannerDto body = JsonSerializer.Deserialize<BannerDto>(row.Body, BodyOptions) ?? new BannerDto();
            setup = (body with
            {
                GachaId = row.GachaId,
                Title = row.Title,
                Profile = profile,
                Enabled = row.Enabled,
                Listing = row.ListingAsset == null ? null : ListingDto.From(new BannerListing(row.ListingAsset, row.StartDatetime, row.EndDatetime, row.SortOrder))
            }).ToSetup(profiles, phasePresets, errors);
        }
        catch (JsonException e)
        {
            errors.Add(e.Message);
        }

        if (errors.Count > 0 || setup == null)
        {
            logger.LogWarning("Gacha banner {GachaId} can't be read and is left out: {Errors}", row.GachaId, string.Join(" ", errors));
            return null;
        }

        return setup;
    }

    private RateProfile? ToProfile(EntitySGachaPreset row)
    {
        try
        {
            return (JsonSerializer.Deserialize<ProfileDto>(row.Body, BodyOptions) ?? new ProfileDto()).ToProfile(row.Key) with { Title = row.Title };
        }
        catch (JsonException e)
        {
            logger.LogWarning("Gacha preset {Key} can't be read and is left out: {Error}", row.Key, e.Message);
            return null;
        }
    }

    /// <summary>The fingerprint of the seed's version of a banner.</summary>
    private static string SeedHash(BannerSetup seed) => FingerprintOf(ToRow(seed, null, ""));

    private static string SeedHash(RateProfile seed) => FingerprintOf(ToRow(seed, null, ""));

    /// <summary>A row's fingerprint: everything an edit can change, not who or when.</summary>
    private static string FingerprintOf(EntitySGachaBanner row)
        => Sha256Hex($"{row.Title}\n{row.Enabled}\n{row.ProfileKey}\n{row.ListingAsset}\n{row.StartDatetime}\n{row.EndDatetime}\n{row.SortOrder}\n{row.Body}");

    private static string FingerprintOf(EntitySGachaPreset row) => Sha256Hex($"{row.Title}\n{row.Body}");

    private static string Sha256Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    #endregion
}
