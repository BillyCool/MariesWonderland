using MariesWonderland.Models.Type;
using MariesWonderland.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MariesWonderland.Summons;

/// <summary>A part of a banner's setup that can be reset on its own.</summary>
public enum BannerPart
{
    /// <summary>The rate profile.</summary>
    RATES,

    /// <summary>Featured items, rules and exclusive tiers.</summary>
    FEATURED,

    /// <summary>Price phases and their bonuses.</summary>
    PHASES,

    /// <summary>Title, source, flags, the element or skill filter, the shard.</summary>
    FLAGS
}

/// <summary>
/// The banner setups and rate presets in the database (tables <c>GachaPresets</c>, <c>GachaPresetTiers</c>,
/// <c>GachaBanners</c> and their phase, bonus, featured and rule rows). The seed (<c>Data/Custom/Gachas.json</c>) is fixed:
/// <see cref="Seed"/> inserts the presets and banners that have no row and never changes one; whether a banner differs from
/// the seed is worked out by comparing it with the seed's (<see cref="IsCustomized"/>); <see cref="Reset"/> rewrites it
/// from the seed file. Every write replaces a banner's rows in one transaction and swaps the live
/// <see cref="GachaBanners"/> table as a whole.
/// </summary>
public sealed class GachaBannerStore(Func<UserDbContext> createContext, GachaBanners banners, ILogger<GachaBannerStore> logger)
{
    private const int BasicMode = (int)GachaModeType.BASIC;

    private readonly Lock _lock = new();
    private string _seedPath = GachaSeed.DefaultPath;
    private GachaTable _seed = GachaTable.Empty;

    public GachaBanners Banners => banners;

    /// <summary>The seed as last read.</summary>
    public GachaTable SeedTable => _seed;

    /// <summary>Reads the seed, inserts the presets and banners that have no row, and loads the live table.</summary>
    public void Seed(string path)
    {
        lock (_lock)
        {
            _seedPath = path;
            _seed = File.Exists(path) ? GachaSeed.Load(path) : GachaTable.Empty;
            using UserDbContext db = createContext();
            HashSet<string> presets = [.. db.GachaPresets.Select(p => p.Key)];
            HashSet<int> existing = [.. db.GachaBanners.Where(b => b.Mode == BasicMode).Select(b => b.GachaId)];
            int addedPresets = 0, addedBanners = 0;
            foreach (RateProfile profile in _seed.Profiles.Values.Where(p => !presets.Contains(p.Name)))
            {
                AddPreset(db, profile);
                addedPresets++;
            }

            foreach (BannerSetup banner in _seed.All.Where(b => !existing.Contains(b.GachaId)))
            {
                AddBanner(db, banner, "seed");
                addedBanners++;
            }

            db.SaveChanges();
            logger.LogInformation("Gacha seed {Path}: {Presets} presets and {Banners} banners added", path, addedPresets, addedBanners);
            Load();
        }
    }

    /// <summary>Reads every table and replaces the live banner setups.</summary>
    public GachaTable Load()
    {
        lock (_lock)
        {
            using UserDbContext db = createContext();
            Dictionary<string, RateProfile> profiles = ReadPresets(db);
            profiles.TryAdd(GachaTable.Standard.Name, GachaTable.Standard);
            ILookup<int, GachaBannerPhaseRow> phases = db.GachaBannerPhases.Where(p => p.Mode == BasicMode).ToLookup(p => p.GachaId);
            ILookup<(int, int), GachaBannerPhaseBonusRow> bonuses = db.GachaBannerPhaseBonuses.Where(p => p.Mode == BasicMode).ToLookup(b => (b.GachaId, b.Slot));
            ILookup<int, GachaBannerFeaturedRow> featured = db.GachaBannerFeatured.Where(p => p.Mode == BasicMode).ToLookup(f => f.GachaId);
            ILookup<int, GachaBannerRuleRow> rules = db.GachaBannerRules.Where(p => p.Mode == BasicMode).ToLookup(r => r.GachaId);
            List<BannerSetup> setups = [];
            foreach (GachaBannerRow row in db.GachaBanners.Where(b => b.Mode == BasicMode))
            {
                if (!profiles.TryGetValue(row.ProfileKey, out RateProfile? profile))
                {
                    logger.LogWarning("Gacha banner {GachaId} names a missing preset '{Preset}'; it uses the standard one", row.GachaId, row.ProfileKey);
                    profile = profiles[GachaTable.Standard.Name];
                }

                setups.Add(ToSetup(row, profile, phases[row.GachaId], bonuses, featured[row.GachaId], rules[row.GachaId]));
            }

            GachaTable table = new(setups, profiles, _seed.PhasePresetsByName);
            banners.Apply(table);
            return table;
        }
    }

    /// <summary>The seed's setup of a banner, null when the seed doesn't have it.</summary>
    public BannerSetup? SeedOf(int gachaId) => _seed.Find(gachaId);

    /// <summary>Whether a banner differs from the seed (or isn't in it).</summary>
    public bool IsCustomized(BannerSetup setup) => SeedOf(setup.GachaId) is not { } seed || GachaSeed.Canonical(seed) != GachaSeed.Canonical(setup);

    /// <summary>The parts of a banner that differ from the seed's.</summary>
    public List<BannerPart> Differences(BannerSetup setup)
    {
        BannerSetup? seed = SeedOf(setup.GachaId);
        if (seed == null)
        {
            return [.. Enum.GetValues<BannerPart>()];
        }

        return [.. Enum.GetValues<BannerPart>().Where(part => GachaSeed.Canonical(Take(part, seed, setup with { })) != GachaSeed.Canonical(setup))];
    }

    /// <summary>Saves a banner (replacing all its rows); the caller has validated it.</summary>
    public void Save(BannerSetup setup, string by)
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
            using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = db.Database.BeginTransaction();
            if (!db.GachaPresets.Any(p => p.Key == setup.Profile.Name))
            {
                AddPreset(db, setup.Profile);
            }

            RemoveBanner(db, setup.GachaId);
            AddBanner(db, setup, by);
            db.SaveChanges();
            transaction.Commit();
            Load();
        }
    }

    /// <summary>Puts a banner back to the seed (the seed file is read again), or only one part of it. A banner the seed lacks is deleted.</summary>
    public void Reset(int gachaId, BannerPart? part = null)
    {
        lock (_lock)
        {
            _seed = File.Exists(_seedPath) ? GachaSeed.Load(_seedPath) : GachaTable.Empty;
            BannerSetup? seed = _seed.Find(gachaId);
            BannerSetup? current = banners.Current.Find(gachaId);
            if (seed == null)
            {
                Delete(gachaId);
                return;
            }

            BannerSetup result = part is { } only && current != null ? Take(only, seed, current) : seed;
            using UserDbContext db = createContext();
            using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = db.Database.BeginTransaction();
            if (!db.GachaPresets.Any(p => p.Key == result.Profile.Name))
            {
                AddPreset(db, result.Profile);
            }

            RemoveBanner(db, gachaId);
            AddBanner(db, result, "reset");
            db.SaveChanges();
            transaction.Commit();
            Load();
        }
    }

    /// <summary>Deletes a banner the seed doesn't have (a seeded banner can be disabled instead; it would come back at the next start).</summary>
    public void Delete(int gachaId)
    {
        lock (_lock)
        {
            using UserDbContext db = createContext();
            RemoveBanner(db, gachaId);
            db.SaveChanges();
            Load();
        }
    }

    /// <summary>Adds or replaces a rate preset. Every banner that uses it follows.</summary>
    public void SavePreset(RateProfile profile)
    {
        List<string> errors = GachaSeed.CheckProfile(profile);
        if (errors.Count > 0 || string.IsNullOrWhiteSpace(profile.Name))
        {
            throw new InvalidDataException(string.Join(" ", errors.DefaultIfEmpty("A preset needs a name.")));
        }

        lock (_lock)
        {
            using UserDbContext db = createContext();
            db.GachaPresetTiers.RemoveRange(db.GachaPresetTiers.AsTracking().Where(t => t.PresetKey == profile.Name));
            db.GachaPresets.RemoveRange(db.GachaPresets.AsTracking().Where(p => p.Key == profile.Name));
            db.SaveChanges();
            AddPreset(db, profile);
            db.SaveChanges();
            Load();
        }
    }

    /// <summary>Puts a preset back to the seed's.</summary>
    public void ResetPreset(string key)
    {
        _seed = File.Exists(_seedPath) ? GachaSeed.Load(_seedPath) : GachaTable.Empty;
        if (_seed.Profiles.TryGetValue(key, out RateProfile? profile))
        {
            SavePreset(profile);
        }
    }

    /// <summary>Points banners at a preset.</summary>
    public void ApplyPreset(string key, IEnumerable<int> gachaIds, string by)
    {
        if (!banners.Current.Profiles.TryGetValue(key, out RateProfile? profile))
        {
            throw new InvalidDataException($"There is no preset '{key}'.");
        }

        foreach (int gachaId in gachaIds)
        {
            Save(banners.Current.SetupOf(gachaId) with { Profile = profile }, by);
        }
    }

    /// <summary>The <paramref name="part"/> of <paramref name="from"/> put into <paramref name="into"/>.</summary>
    public static BannerSetup Take(BannerPart part, BannerSetup from, BannerSetup into) => part switch
    {
        BannerPart.RATES => into with { Profile = from.Profile },
        BannerPart.FEATURED => into with { Featured = from.Featured, Rules = from.Rules, ExclusiveTiers = from.ExclusiveTiers, GuaranteeFeatured = from.GuaranteeFeatured, UnownedCostumes = from.UnownedCostumes },
        BannerPart.PHASES => into with { Phases = from.Phases },
        _ => into with
        {
            Title = from.Title,
            Source = from.Source,
            SourceRef = from.SourceRef,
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

    private static Dictionary<string, RateProfile> ReadPresets(UserDbContext db)
    {
        ILookup<string, GachaPresetTierRow> tiers = db.GachaPresetTiers.ToLookup(t => t.PresetKey);
        return db.GachaPresets.AsEnumerable().ToDictionary(p => p.Key, p => new RateProfile(
            p.Key,
            [.. tiers[p.Key].OrderByDescending(t => t.Rarity).ThenBy(t => t.Kind).Select(t => new RateTier((RarityType)t.Rarity, (TierKind)t.Kind, t.Weight))],
            p.LastSlot is { } last ? (RarityType)last : null,
            p.LastSlotKind is { } kind ? (TierKind)kind : null,
            p.Title));
    }

    private static void AddPreset(UserDbContext db, RateProfile profile)
    {
        db.GachaPresets.Add(new GachaPresetRow
        {
            Key = profile.Name,
            Title = profile.Title,
            LastSlot = profile.LastSlot is { } last ? (int)last : null,
            LastSlotKind = profile.LastSlotKind is { } kind ? (int)kind : null
        });
        foreach (RateTier tier in profile.Tiers)
        {
            db.GachaPresetTiers.Add(new GachaPresetTierRow { PresetKey = profile.Name, Rarity = (int)tier.Rarity, Kind = (int)tier.Kind, Weight = tier.Weight });
        }
    }

    private static void RemoveBanner(UserDbContext db, int gachaId)
    {
        db.GachaBannerPhaseBonuses.RemoveRange(db.GachaBannerPhaseBonuses.AsTracking().Where(r => r.GachaId == gachaId && r.Mode == BasicMode));
        db.GachaBannerPhases.RemoveRange(db.GachaBannerPhases.AsTracking().Where(r => r.GachaId == gachaId && r.Mode == BasicMode));
        db.GachaBannerFeatured.RemoveRange(db.GachaBannerFeatured.AsTracking().Where(r => r.GachaId == gachaId && r.Mode == BasicMode));
        db.GachaBannerRules.RemoveRange(db.GachaBannerRules.AsTracking().Where(r => r.GachaId == gachaId && r.Mode == BasicMode));
        db.GachaBanners.RemoveRange(db.GachaBanners.AsTracking().Where(r => r.GachaId == gachaId && r.Mode == BasicMode));
        db.SaveChanges();
    }

    private static void AddBanner(UserDbContext db, BannerSetup banner, string by)
    {
        int id = banner.GachaId;
        db.GachaBanners.Add(new GachaBannerRow
        {
            GachaId = id,
            Mode = BasicMode,
            Title = banner.Title,
            Source = (int)banner.Source,
            SourceRef = banner.SourceRef,
            ProfileKey = banner.Profile.Name,
            Enabled = banner.Enabled,
            SharesMedalOf = banner.SharesMedalOf,
            WeaponAttribute = banner.WeaponAttribute is { } attribute ? (int)attribute : null,
            WeaponSkillBehaviour = banner.WeaponSkillBehaviour is { } behaviour ? (int)behaviour : null,
            UnownedCostumes = banner.UnownedCostumes,
            GuaranteeFeatured = banner.GuaranteeFeatured,
            AwakeningGrant = banner.AwakeningGrant,
            DuplicateRankWeights = banner.DuplicateRankWeights is { } weights ? string.Join(',', weights) : null,
            ListingAsset = banner.Listing?.Asset,
            ListingStart = banner.Listing?.Start ?? 0,
            ListingEnd = banner.Listing?.End ?? 0,
            ListingSortOrder = banner.Listing?.SortOrder ?? 0,
            StepUp = banner.StepUp,
            MaxRounds = banner.MaxRounds,
            ExclusiveTiers = [.. banner.ExclusiveTiers.Select(t => $"{t.Rarity}:{t.Kind}")],
            UpdatedAt = DateTimeOffset.UtcNow,
            UpdatedBy = by
        });

        int order = 0;
        foreach (PhaseSetup phase in banner.Phases)
        {
            db.GachaBannerPhases.Add(new GachaBannerPhaseRow
            {
                GachaId = id,
                Mode = BasicMode,
                Slot = phase.Slot,
                SortOrder = order++,
                Kind = (int)phase.Kind,
                PriceType = (int)phase.PriceType,
                PriceId = phase.PriceId,
                Price = phase.Price,
                RegularPrice = phase.RegularPrice,
                Draws = phase.Draws,
                LimitScope = (int)phase.LimitScope,
                Limit = phase.Limit,
                LastSlot = phase.LastSlot,
                ProfileKey = phase.ProfileKey,
                WeaponAttribute = phase.WeaponAttribute is { } element ? (int)element : null,
                LastSlotFeatured = phase.LastSlotFeatured,
                LastSlotRules = phase.LastSlotRules,
                FeaturedOnly = phase.FeaturedOnly
            });
            int bonusOrder = 0;
            foreach (BannerBonus bonus in phase.Bonuses)
            {
                db.GachaBannerPhaseBonuses.Add(new GachaBannerPhaseBonusRow { GachaId = id, Mode = BasicMode, Slot = phase.Slot, SortOrder = bonusOrder++, PossessionType = (int)bonus.PossessionType, PossessionId = bonus.PossessionId, Count = bonus.Count });
            }
        }

        order = 0;
        foreach (FeaturedItem item in banner.Featured)
        {
            db.GachaBannerFeatured.Add(new GachaBannerFeaturedRow { GachaId = id, Mode = BasicMode, PossessionType = (int)item.PossessionType, PossessionId = item.PossessionId, SortOrder = order++, Share = item.Share, PromotionOrder = item.PromotionOrder });
        }

        order = 0;
        foreach (FeaturedRule rule in banner.Rules)
        {
            db.GachaBannerRules.Add(new GachaBannerRuleRow { GachaId = id, Mode = BasicMode, SortOrder = order++, Series = [.. rule.Series], Characters = [.. rule.Characters], Rarity = (int)rule.Rarity, Exclusive = rule.Exclusive, Share = rule.Share, Include = [.. rule.Includes], Exclude = [.. rule.Excludes], Weight = rule.Weight });
        }
    }

    private static BannerSetup ToSetup(GachaBannerRow row, RateProfile profile, IEnumerable<GachaBannerPhaseRow> phases, ILookup<(int, int), GachaBannerPhaseBonusRow> bonuses,
        IEnumerable<GachaBannerFeaturedRow> featured, IEnumerable<GachaBannerRuleRow> rules) => new()
    {
        GachaId = row.GachaId,
        Title = row.Title,
        Source = (BannerSource)row.Source,
        SourceRef = row.SourceRef,
        Profile = profile,
        Enabled = row.Enabled,
        Phases = [.. phases.OrderBy(p => p.SortOrder).Select(p => new PhaseSetup(p.Slot, (PhaseKind)p.Kind, (PriceType)p.PriceType, p.PriceId, p.Price, p.RegularPrice, p.Draws,
            (LimitScope)p.LimitScope, p.Limit, p.LastSlot, [.. bonuses[(row.GachaId, p.Slot)].OrderBy(b => b.SortOrder).Select(b => new BannerBonus((PossessionType)b.PossessionType, b.PossessionId, b.Count))], p.ProfileKey, p.WeaponAttribute is { } element ? (AttributeType)element : null, p.LastSlotFeatured, p.LastSlotRules, p.FeaturedOnly))],
        Featured = [.. featured.OrderBy(f => f.SortOrder).Select(f => new FeaturedItem((PossessionType)f.PossessionType, f.PossessionId, f.Share, f.PromotionOrder))],
        Rules = [.. rules.OrderBy(r => r.SortOrder).Select(r => new FeaturedRule(r.Series, r.Characters, (RarityType)r.Rarity, r.Exclusive, r.Share, r.Include.Count == 0 ? null : r.Include, r.Exclude.Count == 0 ? null : r.Exclude, r.Weight))],
        ExclusiveTiers = [.. row.ExclusiveTiers.Select(ParseTier).OfType<TierKey>()],
        SharesMedalOf = row.SharesMedalOf,
        WeaponAttribute = row.WeaponAttribute is { } attribute ? (AttributeType)attribute : null,
        WeaponSkillBehaviour = row.WeaponSkillBehaviour is { } behaviour ? (SkillBehaviourType)behaviour : null,
        UnownedCostumes = row.UnownedCostumes,
        GuaranteeFeatured = row.GuaranteeFeatured,
        AwakeningGrant = row.AwakeningGrant,
        DuplicateRankWeights = string.IsNullOrWhiteSpace(row.DuplicateRankWeights) ? null : [.. row.DuplicateRankWeights.Split(',').Select(int.Parse)],
        Listing = row.ListingAsset == null ? null : new BannerListing(row.ListingAsset, row.ListingStart, row.ListingEnd, row.ListingSortOrder),
        StepUp = row.StepUp,
        MaxRounds = row.MaxRounds
    };

    private static TierKey? ParseTier(string text)
    {
        string[] parts = text.Split(':');
        return parts.Length == 2 && Enum.TryParse(parts[0], out RarityType rarity) && Enum.TryParse(parts[1], out TierKind kind) ? new TierKey(rarity, kind) : null;
    }

    #endregion
}
