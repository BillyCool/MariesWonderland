using System.Text.Json;
using System.Text.Json.Serialization;
using MariesWonderland.Models.Type;

namespace MariesWonderland.Summons;

/// <summary>
/// The JSON shape of the gacha seed (<c>Data/Custom/Gachas.json</c>), also used to export and import banners on the admin
/// site: rate profiles (full tables), phase presets and banners. <see cref="Parse"/> turns it into a <see cref="GachaTable"/>
/// after the structural checks; <see cref="ToFile"/> writes a table back in the same shape.
/// </summary>
public static class GachaSeed
{
    public static readonly string DefaultPath = Path.Combine(AppContext.BaseDirectory, "Data", "Custom", "Gachas.json");

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Reads the seed file; throws <see cref="InvalidDataException"/> when it doesn't hold together.</summary>
    public static GachaTable Load(string path) => Parse(File.ReadAllText(path), path);

    public static GachaTable Parse(string json, string source = "the gacha seed")
    {
        GachaFile file = JsonSerializer.Deserialize<GachaFile>(json, JsonOptions) ?? throw new InvalidDataException($"'{source}' is empty.");
        List<string> errors = [];
        GachaTable table = FromFile(file, errors);
        if (errors.Count > 0)
        {
            throw new InvalidDataException($"'{source}': {string.Join(" ", errors)}");
        }

        return table;
    }

    /// <summary>Builds a table from the file shape; every problem found goes to <paramref name="errors"/>.</summary>
    public static GachaTable FromFile(GachaFile file, List<string> errors)
    {
        Dictionary<string, RateProfile> profiles = [];
        foreach ((string name, ProfileDto dto) in file.Profiles ?? [])
        {
            RateProfile profile = dto.ToProfile(name);
            errors.AddRange(CheckProfile(profile));
            profiles[name] = profile;
        }

        profiles.TryAdd(GachaTable.Standard.Name, GachaTable.Standard);

        Dictionary<string, IReadOnlyList<PhaseSetup>> presets = new() { ["regular"] = PhasePresets.Regular };
        foreach ((string name, List<PhaseDto> phases) in file.PhasePresets ?? [])
        {
            presets[name] = [.. phases.Select(p => p.ToPhase())];
            errors.AddRange(CheckPhases(presets[name]).Select(e => $"Phase preset '{name}': {e}"));
        }

        List<BannerSetup> banners = [];
        foreach (BannerDto dto in file.Banners ?? [])
        {
            BannerSetup? banner = dto.ToSetup(profiles, presets, errors);
            if (banner != null)
            {
                errors.AddRange(CheckBanner(banner).Select(e => $"Banner {banner.GachaId}: {e}"));
                errors.AddRange(CheckPhaseProfiles(banner, profiles.Keys.ToHashSet()).Select(e => $"Banner {banner.GachaId}: {e}"));
                banners.Add(banner);
            }
        }

        errors.AddRange(CheckIds(banners, []).Select(e => e.Message));

        return new GachaTable(banners.DistinctBy(b => b.GachaId), profiles, presets);
    }

    /// <summary>
    /// Summon ids used twice across the banners, the steps of the step-ups (step n is the banner's id + n - 1) and the box
    /// summons: the summon list would keep only one of them, without a word. Each problem names the banner it concerns.
    /// (Price phase ids, id * 10 + slot with slots 1 to 9, are unique once the summon ids are.)
    /// </summary>
    public static List<(int GachaId, string Message)> CheckIds(IEnumerable<BannerSetup> banners, IEnumerable<int> boxSummonIds)
    {
        List<BannerSetup> all = [.. banners];
        List<(int, string)> errors = [];
        foreach (IGrouping<int, BannerSetup> twice in all.GroupBy(b => b.GachaId).Where(g => g.Count() > 1))
        {
            errors.Add((twice.Key, $"Banner {twice.Key} is listed twice."));
        }

        Dictionary<int, int> stepIds = [];
        foreach (BannerSetup banner in all.Where(b => b.StepUp))
        {
            for (int step = 2; step <= banner.Phases.Count; step++)
            {
                stepIds.TryAdd(banner.GachaId + step - 1, banner.GachaId);
            }
        }

        foreach (BannerSetup banner in all.Where(b => stepIds.ContainsKey(b.GachaId)))
        {
            errors.Add((banner.GachaId, $"Banner {banner.GachaId} uses the summon id of a step of step-up {stepIds[banner.GachaId]}."));
            errors.Add((stepIds[banner.GachaId], $"A step of step-up {stepIds[banner.GachaId]} uses the summon id of banner {banner.GachaId}."));
        }

        HashSet<int> boxes = [.. boxSummonIds];
        foreach (BannerSetup banner in all)
        {
            int steps = banner.StepUp ? banner.Phases.Count : 1;
            foreach (int id in Enumerable.Range(banner.GachaId, steps).Where(boxes.Contains))
            {
                errors.Add((banner.GachaId, id == banner.GachaId
                    ? $"Banner {banner.GachaId} uses the summon id of a box summon."
                    : $"Step {id - banner.GachaId + 1} of step-up {banner.GachaId} uses the summon id of box summon {id}."));
            }
        }

        return errors;
    }

    /// <summary>The problems of a rate profile that need no master data.</summary>
    public static List<string> CheckProfile(RateProfile profile)
    {
        List<string> errors = [];
        string at = $"Profile '{profile.Name}':";
        if (profile.Tiers.Count == 0 || profile.Tiers.Any(t => t.Weight < 0 || double.IsNaN(t.Weight)) || profile.Tiers.Sum(t => t.Weight) <= 0)
        {
            errors.Add($"{at} needs at least one tier and no negative weights.");
        }

        if (profile.Tiers.GroupBy(t => t.Key).Any(g => g.Count() > 1))
        {
            errors.Add($"{at} lists a rarity and kind twice.");
        }

        if (profile.Tiers.Any(t => t.Rarity is not (RarityType.RARE or RarityType.S_RARE or RarityType.SS_RARE) || (t.Kind == TierKind.COSTUME && t.Rarity < RarityType.S_RARE)))
        {
            errors.Add($"{at} has a tier no item can fill (costumes are 3-star or 4-star, weapons 2-star to 4-star).");
        }

        return errors;
    }

    /// <summary>The problems of a phase list that need no master data.</summary>
    public static List<string> CheckPhases(IReadOnlyList<PhaseSetup> phases)
    {
        List<string> errors = [];
        if (phases.Count == 0)
        {
            errors.Add("needs at least one price phase.");
        }

        if (phases.Any(p => p.Slot is < 1 or > 9) || phases.GroupBy(p => p.Slot).Any(g => g.Count() > 1))
        {
            errors.Add("phase slots must be 1 to 9 and differ.");
        }

        foreach (PhaseSetup phase in phases)
        {
            string at = $"phase {phase.Slot}:";
            if (phase.Draws <= 0 || phase.Price < 0 || phase.RegularPrice < 0)
            {
                errors.Add($"{at} needs a draw count above 0 and no negative price.");
            }

            if (phase.PriceType is not (PriceType.GEM or PriceType.PAID_GEM or PriceType.CONSUMABLE_ITEM))
            {
                errors.Add($"{at} is paid in gems, paid gems or an item.");
            }

            if (phase.PriceType == PriceType.CONSUMABLE_ITEM && phase.PriceId <= 0)
            {
                errors.Add($"{at} is paid with an item but names none.");
            }

            if ((phase.LimitScope is LimitScope.TOTAL or LimitScope.PER_DAY && phase.Limit <= 0) || (phase.LimitScope == LimitScope.NONE && phase.Limit != 0) || phase.Limit < 0)
            {
                errors.Add($"{at} needs a limit above 0 for a total or daily limit, and none without one.");
            }

            if (phase.Kind == PhaseKind.FIRST_FREE && (phase.Price != 0 || phase.LimitScope != LimitScope.ONCE))
            {
                errors.Add($"{at} a first-free phase costs nothing and can be used once.");
            }

            if (phase.Bonuses.Any(b => b.Count <= 0 || b.PossessionId <= 0))
            {
                errors.Add($"{at} needs every bonus item to have an id and a count above 0.");
            }
        }

        foreach (IGrouping<PhaseKind, PhaseSetup> kind in phases.GroupBy(p => p.Kind))
        {
            if (kind.Select(p => (p.LimitScope, p.EffectiveLimit)).Distinct().Count() > 1)
            {
                errors.Add($"the {kind.Key} phases share one counter, so they need the same limit.");
            }
        }

        return errors;
    }

    /// <summary>The problems of a banner that need no master data.</summary>
    public static List<string> CheckBanner(BannerSetup banner)
    {
        List<string> errors = CheckPhases(banner.Phases);
        if (banner.Featured.Any(f => f.PossessionType is not (PossessionType.COSTUME or PossessionType.WEAPON) || f.Share < 0 || f.Share > 1 || f.PossessionId <= 0))
        {
            errors.Add("every featured item must be a costume or weapon with a share from 0 (shown only) to 1.");
        }

        if (banner.Featured.GroupBy(f => (f.PossessionType, f.PossessionId)).Any(g => g.Count() > 1))
        {
            errors.Add("a featured item is listed twice.");
        }

        foreach (FeaturedRule rule in banner.Rules)
        {
            if (rule.Series.Count == 0 && rule.Characters.Count == 0 && rule.Includes.Count == 0)
            {
                errors.Add("a featured rule needs series, characters or included costumes.");
            }

            if (rule.Rarity is not (RarityType.S_RARE or RarityType.SS_RARE))
            {
                errors.Add("a featured rule is for 3-star or 4-star costumes.");
            }

            if (rule.Exclusive ? rule.Share != 0 : rule.Share is < 0 or > 1)
            {
                errors.Add("an exclusive rule splits its tier equally (no share); any other rule has a share from 0 to 1, where 0 gives its costumes the same chance as every other costume of the tier.");
            }
        }

        if (banner.WeaponAttribute != null && banner.WeaponSkillBehaviour != null)
        {
            errors.Add("a banner limits its weapons by attribute or by skill, not both.");
        }

        if (banner.UnownedCostumes && !banner.Profile.Tiers.Any(t => t.Rarity == RarityType.SS_RARE && t.Kind == TierKind.COSTUME && t.Weight > 0))
        {
            errors.Add("leaving out owned 4-star costumes needs a profile with a 4-star costume tier.");
        }

        // The banner's guarantee (unless it's the default 3-star one, which just rolls normally on a profile without 3-star
        // tiers) and every phase's own: it lands on a tier of the profile, and draws from costumes that exist.
        foreach ((string at, SlotGuarantee guarantee, RateProfile? profile) in new[] { ("the guarantee", banner.Guarantee, (RateProfile?)banner.Profile) }.Where(g => g.Item2 != SlotGuarantee.ThreeStar)
            .Concat(banner.Phases.Where(p => p.Guarantee != null).Select(p => ($"phase {p.Slot}'s guarantee", p.Guarantee!, p.ProfileKey == null ? banner.Profile : null))))
        {
            if (guarantee.Rarity is not (RarityType.RARE or RarityType.S_RARE or RarityType.SS_RARE))
            {
                errors.Add($"{at} is for 2-star to 4-star.");
            }

            if (profile != null && banner.Phases.Any(p => p.LastSlot) && !profile.Tiers.Any(t => t.Weight > 0 && t.Rarity >= guarantee.Rarity && (guarantee.Kind == null || t.Kind == guarantee.Kind)))
            {
                errors.Add($"{at} ({guarantee.Rarity}{(guarantee.Kind == null ? "" : " " + guarantee.Kind)}) has no tier of profile '{profile.Name}' to land on.");
            }

            if (guarantee.From != GuaranteeSource.ANY && guarantee.Kind != TierKind.COSTUME)
            {
                errors.Add($"{at} draws from the featured or rule costumes, so its kind is COSTUME.");
            }

            if (guarantee.From == GuaranteeSource.FEATURED && !banner.Featured.Any(f => f.PossessionType == PossessionType.COSTUME) && banner.Rules.Count == 0)
            {
                errors.Add($"{at} draws from the featured costumes, and the banner features none.");
            }

            if (guarantee.From is GuaranteeSource.RULES or GuaranteeSource.FEATURED_AND_RULES && !banner.Rules.Any(r => !r.Exclusive))
            {
                errors.Add($"{at} draws from the rules' costumes, which needs a rule that only adds costumes.");
            }
        }

        if (banner.Listing is { } listing && (string.IsNullOrWhiteSpace(listing.Asset) || (listing.End != 0 && listing.End <= listing.Start)))
        {
            errors.Add("a listing needs a banner image and an end after its start.");
        }

        if (banner.DuplicateRankWeights is { } weights && (weights.Count != 5 || weights.Any(w => w < 0) || weights.Sum() == 0))
        {
            errors.Add("the duplicate rank odds are 5 weights, none negative and not all 0.");
        }

        if (banner.AwakeningGrant is < 0 or > 5)
        {
            errors.Add("the awakening grant is 0 to 5 awakenings.");
        }

        if (banner.StepUp)
        {
            if (!banner.Phases.Select(p => p.Slot).Order().SequenceEqual(Enumerable.Range(1, banner.Phases.Count)))
            {
                errors.Add("a step-up's phases are its steps: slots 1 to n with none missing.");
            }

            if (banner.Phases.Any(p => p.Kind != PhaseKind.MULTI || p.LimitScope != LimitScope.NONE))
            {
                errors.Add("every step of a step-up is a 10x without a limit.");
            }

            if (banner.Listing == null)
            {
                errors.Add("a step-up banner needs a listing (its image and place).");
            }
        }

        if (!banner.StepUp && banner.Phases.Any(p => p.WeaponAttribute != null))
        {
            errors.Add("a phase's weapon element is only for the steps of a step-up.");
        }

        if (!banner.StepUp && banner.Phases.Any(p => p.FeaturedOnly))
        {
            errors.Add("a featured-only phase is for the steps of a step-up.");
        }

        if (banner.MaxRounds < 0 || (banner.MaxRounds > 0 && !banner.StepUp))
        {
            errors.Add("rounds limit a step-up banner: 0 or more, and only with the step-up flag.");
        }

        return errors;
    }

    /// <summary>Writes a table in the seed shape (phases that match a preset name it).</summary>
    public static GachaFile ToFile(GachaTable table, string? about = null) => new()
    {
        About = about,
        Profiles = table.Profiles.Values.OrderBy(p => p.Name == GachaTable.Standard.Name ? 0 : 1).ThenBy(p => p.Name, StringComparer.Ordinal)
            .ToDictionary(p => p.Name, ProfileDto.From),
        PhasePresets = table.PhasePresetsByName.Where(p => p.Key != "regular").ToDictionary(p => p.Key, p => p.Value.Select(PhaseDto.From).ToList()),
        Banners = [.. table.All.OrderBy(b => b.GachaId).Select(b => BannerDto.From(b, table.PhasePresetsByName))]
    };

    public static string Serialize(GachaFile file) => JsonSerializer.Serialize(file, JsonOptions);

    /// <summary>One banner in the seed shape, as a self-contained file (its profile included), for export.</summary>
    public static string Export(BannerSetup banner, GachaTable table)
    {
        GachaFile file = new()
        {
            Profiles = UsedProfiles(banner).Select(name => table.Profiles.GetValueOrDefault(name) ?? (name == banner.Profile.Name ? banner.Profile : null)).OfType<RateProfile>()
                .ToDictionary(p => p.Name, ProfileDto.From),
            Banners = [BannerDto.From(banner, new Dictionary<string, IReadOnlyList<PhaseSetup>>())]
        };
        return Serialize(file);
    }

    /// <summary>A phase that names a rate preset the server doesn't have (it would roll with the banner's own preset without a word).</summary>
    public static IEnumerable<string> CheckPhaseProfiles(BannerSetup banner, IReadOnlySet<string> presets)
        => banner.Phases.Where(p => p.ProfileKey != null && !presets.Contains(p.ProfileKey)).Select(p => $"Phase {p.Slot} names an unknown rate preset '{p.ProfileKey}'.");

    /// <summary>The names of the rate presets a banner uses: its own and those of its phases.</summary>
    private static IEnumerable<string> UsedProfiles(BannerSetup banner)
        => new[] { banner.Profile.Name }.Concat(banner.Phases.Select(p => p.ProfileKey).OfType<string>()).Distinct();

    /// <summary>
    /// The presets an import brings, matched against the server's: a preset the server has with the same table is reused;
    /// one whose name is taken by a different table gets the first free name "name (1)", "name (2)"...; a new name is kept.
    /// Returns the presets to add and the imported banners pointed at the presets they end up with.
    /// </summary>
    public static (List<RateProfile> NewPresets, List<BannerSetup> Banners) MergePresets(IReadOnlyDictionary<string, RateProfile> existing, GachaTable imported, IReadOnlyCollection<string> defined)
    {
        static string Table(RateProfile profile) => JsonSerializer.Serialize(ProfileDto.From(profile) with { Title = null }, JsonOptions);

        HashSet<string> taken = [.. existing.Keys];
        List<RateProfile> added = [];
        Dictionary<string, RateProfile> resolved = [];
        foreach (RateProfile profile in imported.Profiles.Values.Where(p => imported.All.Any(b => UsedProfiles(b).Contains(p.Name))))
        {
            // A preset the file only names (the built-in standard) is the server's.
            if (!defined.Contains(profile.Name) && existing.TryGetValue(profile.Name, out RateProfile? own))
            {
                resolved[profile.Name] = own;
                continue;
            }

            if (existing.TryGetValue(profile.Name, out RateProfile? same) && Table(same) == Table(profile))
            {
                resolved[profile.Name] = same;
                continue;
            }

            string name = profile.Name;
            for (int n = 1; taken.Contains(name); n++)
            {
                name = $"{profile.Name} ({n})";
            }

            RateProfile renamed = profile with { Name = name };
            taken.Add(name);
            added.Add(renamed);
            resolved[profile.Name] = renamed;
        }

        return (added, [.. imported.All.Select(b => (resolved.TryGetValue(b.Profile.Name, out RateProfile? p) ? b with { Profile = p } : b) with
        {
            Phases = [.. b.Phases.Select(ph => ph.ProfileKey != null && resolved.TryGetValue(ph.ProfileKey, out RateProfile? q) ? ph with { ProfileKey = q.Name } : ph)]
        })]);
    }

    /// <summary>A banner's canonical form: two setups are the same when these strings are equal.</summary>
    public static string Canonical(BannerSetup banner)
        => JsonSerializer.Serialize(BannerDto.From(banner, new Dictionary<string, IReadOnlyList<PhaseSetup>>()) with { Title = null, Source = null, SourceRef = null }, JsonOptions)
           + JsonSerializer.Serialize(ProfileDto.From(banner.Profile), JsonOptions);

    /// <summary>The default promotion order: featured costumes first, then weapons, in list order.</summary>
    public static List<FeaturedItem> WithDefaultPromotion(IEnumerable<FeaturedItem> featured)
    {
        List<FeaturedItem> items = [.. featured];
        if (items.Any(f => f.PromotionOrder != 0))
        {
            return items;
        }

        int order = 0;
        Dictionary<FeaturedItem, int> orders = items.OrderBy(f => f.PossessionType == PossessionType.COSTUME ? 0 : 1).ToDictionary(f => f, _ => ++order);
        return [.. items.Select(f => f with { PromotionOrder = orders[f] })];
    }
}

public sealed record GachaFile
{
    [JsonPropertyName("_about")]
    public string? About { get; init; }

    public Dictionary<string, ProfileDto>? Profiles { get; init; }

    public Dictionary<string, List<PhaseDto>>? PhasePresets { get; init; }

    public List<BannerDto>? Banners { get; init; }
}

public sealed record TierDto(RarityType Rarity, TierKind Kind, double Weight);

public sealed record TierKeyDto(RarityType Rarity, TierKind Kind);

/// <summary>A <see cref="SlotGuarantee"/>: <c>{ "rarity": "SS_RARE", "kind": "COSTUME", "from": "FEATURED" }</c>; kind and from are optional.</summary>
public sealed record GuaranteeDto
{
    public RarityType Rarity { get; init; } = RarityType.S_RARE;

    public TierKind? Kind { get; init; }

    public GuaranteeSource? From { get; init; }

    public SlotGuarantee ToGuarantee() => new(Rarity, Kind, From ?? GuaranteeSource.ANY);

    public static GuaranteeDto Of(SlotGuarantee guarantee) => new() { Rarity = guarantee.Rarity, Kind = guarantee.Kind, From = guarantee.From == GuaranteeSource.ANY ? null : guarantee.From };
}

public sealed record ProfileDto
{
    public string? Title { get; init; }

    public List<TierDto> Tiers { get; init; } = [];

    public RateProfile ToProfile(string name) => new(name, [.. Tiers.Select(t => new RateTier(t.Rarity, t.Kind, t.Weight))], Title ?? "");

    public static ProfileDto From(RateProfile profile) => new()
    {
        Title = profile.Title == "" ? null : profile.Title,
        Tiers = [.. profile.Tiers.Select(t => new TierDto(t.Rarity, t.Kind, t.Weight))]
    };
}

public sealed record BonusDto(PossessionType Type, int Id, int Count);

public sealed record PhaseDto
{
    public int Slot { get; init; }

    public PhaseKind Kind { get; init; }

    public PriceType PriceType { get; init; }

    public int? PriceId { get; init; }

    public int Price { get; init; }

    /// <summary>The price shown struck through; null = the price (no discount).</summary>
    public int? RegularPrice { get; init; }

    public int Draws { get; init; }

    public LimitScope? LimitScope { get; init; }

    public int? Limit { get; init; }

    /// <summary>Whether the last summon is guaranteed; null = for a multi-summon, not for a single one.</summary>
    public bool? LastSlot { get; init; }

    /// <summary>What this phase's last summon is guaranteed to be; null = the banner's guarantee.</summary>
    public GuaranteeDto? Guarantee { get; init; }

    public List<BonusDto>? Bonus { get; init; }

    /// <summary>The rate profile this phase rolls with; null = the banner's.</summary>
    public string? Profile { get; init; }

    /// <summary>A step-up's step that draws only weapons of this element.</summary>
    public AttributeType? WeaponAttribute { get; init; }

    /// <summary>A step-up's step that holds only the featured costumes and weapons at 4-star.</summary>
    public bool? FeaturedOnly { get; init; }

    public PhaseSetup ToPhase() => new(Slot, Kind, PriceType, PriceId ?? 0, Price, RegularPrice ?? Price, Draws, LimitScope ?? Summons.LimitScope.NONE,
        Limit ?? (LimitScope == Summons.LimitScope.ONCE ? 1 : 0), LastSlot ?? Draws > 1, Bonus == null ? null : [.. Bonus.Select(b => new BannerBonus(b.Type, b.Id, b.Count))], Profile, WeaponAttribute, Guarantee?.ToGuarantee(), FeaturedOnly ?? false);

    public static PhaseDto From(PhaseSetup phase) => new()
    {
        Slot = phase.Slot,
        Kind = phase.Kind,
        PriceType = phase.PriceType,
        PriceId = phase.PriceId == 0 ? null : phase.PriceId,
        Price = phase.Price,
        RegularPrice = phase.RegularPrice == phase.Price ? null : phase.RegularPrice,
        Draws = phase.Draws,
        LimitScope = phase.LimitScope == Summons.LimitScope.NONE ? null : phase.LimitScope,
        Limit = phase.LimitScope is Summons.LimitScope.NONE or Summons.LimitScope.ONCE ? null : phase.Limit,
        LastSlot = phase.LastSlot == phase.Draws > 1 ? null : phase.LastSlot,
        Guarantee = phase.Guarantee == null ? null : GuaranteeDto.Of(phase.Guarantee),
        Bonus = phase.Bonuses.Count == 0 ? null : [.. phase.Bonuses.Select(b => new BonusDto(b.PossessionType, b.PossessionId, b.Count))],
        Profile = phase.ProfileKey,
        WeaponAttribute = phase.WeaponAttribute,
        FeaturedOnly = phase.FeaturedOnly ? true : null
    };
}

public sealed record FeaturedDto
{
    public PossessionType Type { get; init; }

    public int Id { get; init; }

    public double Share { get; init; }

    public int? PromotionOrder { get; init; }
}

public sealed record RuleDto
{
    public List<int>? Series { get; init; }

    public List<int>? Characters { get; init; }

    public RarityType Rarity { get; init; } = RarityType.SS_RARE;

    public bool Exclusive { get; init; }

    public double? Share { get; init; }

    /// <summary>Costumes added to the rule's matches whatever their series or release date.</summary>
    public List<int>? Include { get; init; }

    /// <summary>Costumes taken out of the rule's matches.</summary>
    public List<int>? Exclude { get; init; }

    /// <summary>For a rule without a share: how many times the chance of a plain costume of the tier its costumes get (null = 1).</summary>
    public double? Weight { get; init; }
}

public sealed record ListingDto
{
    public string Asset { get; init; } = "";

    public DateTimeOffset? Start { get; init; }

    public DateTimeOffset? End { get; init; }

    public int? SortOrder { get; init; }

    public BannerListing ToListing() => new(Asset, Start?.ToUnixTimeMilliseconds() ?? 0, End?.ToUnixTimeMilliseconds() ?? 0, SortOrder ?? 0);

    public static ListingDto From(BannerListing listing) => new()
    {
        Asset = listing.Asset,
        Start = listing.Start == 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds(listing.Start),
        End = listing.End == 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds(listing.End),
        SortOrder = listing.SortOrder == 0 ? null : listing.SortOrder
    };
}

public sealed record BannerDto
{
    public int GachaId { get; init; }

    public string? Title { get; init; }

    public BannerSource? Source { get; init; }

    public string? SourceRef { get; init; }

    public string? Profile { get; init; }

    /// <summary>A phase preset's name; <see cref="Phases"/> lists them instead. Neither = the regular phases.</summary>
    public string? PhasePreset { get; init; }

    public List<PhaseDto>? Phases { get; init; }

    public List<FeaturedDto>? Featured { get; init; }

    public List<RuleDto>? Rules { get; init; }

    public List<TierKeyDto>? Exclusive { get; init; }

    public int? SharesMedalOf { get; init; }

    public AttributeType? WeaponAttribute { get; init; }

    public SkillBehaviourType? WeaponSkillBehaviour { get; init; }

    public bool? UnownedCostumes { get; init; }

    /// <summary>What the last summon of a held phase is guaranteed to be (null = 3-star or higher, of any kind).</summary>
    public GuaranteeDto? Guarantee { get; init; }

    /// <summary>False: the featured items get no boost in the slots that aren't guaranteed (null = boosted).</summary>
    public bool? BoostOtherSlots { get; init; }

    /// <summary>The awakenings whose materials come with every costume (null = none).</summary>
    public int? AwakeningGrant { get; init; }

    /// <summary>The relative odds of duplicate ranks 1 to 5 (null = equal).</summary>
    public List<int>? DuplicateRankWeights { get; init; }

    public ListingDto? Listing { get; init; }

    /// <summary>True for a step-up banner: the phases are its steps.</summary>
    public bool? StepUp { get; init; }

    /// <summary>A step-up's limit: how many times all the steps can be gone through (null = without a limit).</summary>
    public int? MaxRounds { get; init; }

    /// <summary>False hides the banner (null = shown).</summary>
    public bool? Enabled { get; init; }

    public BannerSetup? ToSetup(Dictionary<string, RateProfile> profiles, Dictionary<string, IReadOnlyList<PhaseSetup>> presets, List<string> errors)
    {
        string profileName = Profile ?? GachaTable.Standard.Name;
        if (!profiles.TryGetValue(profileName, out RateProfile? profile))
        {
            errors.Add($"Banner {GachaId} names an unknown profile '{profileName}'.");
            return null;
        }

        IReadOnlyList<PhaseSetup> phases = PhasesOf(presets, errors);
        return new BannerSetup
        {
            GachaId = GachaId,
            Title = Title ?? "",
            Source = Source ?? BannerSource.ASSUMED,
            SourceRef = SourceRef,
            Profile = profile,
            Phases = phases,
            Featured = GachaSeed.WithDefaultPromotion((Featured ?? []).Select(f => new FeaturedItem(f.Type, f.Id, f.Share, f.PromotionOrder ?? 0))),
            Rules = [.. (Rules ?? []).Select(r => new FeaturedRule(r.Series ?? [], r.Characters ?? [], r.Rarity, r.Exclusive, r.Share ?? 0, r.Include, r.Exclude, r.Weight ?? 1))],
            ExclusiveTiers = [.. (Exclusive ?? []).Select(t => new TierKey(t.Rarity, t.Kind))],
            SharesMedalOf = SharesMedalOf,
            WeaponAttribute = WeaponAttribute,
            WeaponSkillBehaviour = WeaponSkillBehaviour,
            UnownedCostumes = UnownedCostumes ?? false,
            Guarantee = Guarantee?.ToGuarantee() ?? SlotGuarantee.ThreeStar,
            BoostOtherSlots = BoostOtherSlots ?? true,
            AwakeningGrant = AwakeningGrant ?? 0,
            DuplicateRankWeights = DuplicateRankWeights,
            Listing = Listing?.ToListing(),
            StepUp = StepUp ?? false,
            MaxRounds = MaxRounds ?? 0,
            Enabled = Enabled ?? true
        };
    }

    private IReadOnlyList<PhaseSetup> PhasesOf(Dictionary<string, IReadOnlyList<PhaseSetup>> presets, List<string> errors)
    {
        if (PhasePreset != null && Phases != null)
        {
            errors.Add($"Banner {GachaId} names a phase preset and lists phases; use one.");
        }

        if (Phases != null)
        {
            return [.. Phases.Select(p => p.ToPhase())];
        }

        string preset = PhasePreset ?? "regular";
        if (presets.TryGetValue(preset, out IReadOnlyList<PhaseSetup>? phases))
        {
            return phases;
        }

        errors.Add($"Banner {GachaId} names an unknown phase preset '{preset}'.");
        return PhasePresets.Regular;
    }

    public static BannerDto From(BannerSetup banner, IReadOnlyDictionary<string, IReadOnlyList<PhaseSetup>> presets)
    {
        string? preset = presets.FirstOrDefault(p => p.Value.SequenceEqual(banner.Phases, PhaseComparer.Instance)).Key;
        List<FeaturedItem> defaults = GachaSeed.WithDefaultPromotion(banner.Featured.Select(f => f with { PromotionOrder = 0 }));
        bool defaultOrder = defaults.Select(f => f.PromotionOrder).SequenceEqual(banner.Featured.Select(f => f.PromotionOrder));
        return new BannerDto
        {
            GachaId = banner.GachaId,
            Title = banner.Title == "" ? null : banner.Title,
            Source = banner.Source,
            SourceRef = banner.SourceRef,
            Profile = banner.Profile.Name == GachaTable.Standard.Name ? null : banner.Profile.Name,
            PhasePreset = preset == "regular" ? null : preset,
            Phases = preset == null ? [.. banner.Phases.Select(PhaseDto.From)] : null,
            Featured = banner.Featured.Count == 0 ? null : [.. banner.Featured.Select(f => new FeaturedDto { Type = f.PossessionType, Id = f.PossessionId, Share = f.Share, PromotionOrder = defaultOrder ? null : f.PromotionOrder })],
            Rules = banner.Rules.Count == 0 ? null : [.. banner.Rules.Select(r => new RuleDto { Series = r.Series.Count == 0 ? null : [.. r.Series], Characters = r.Characters.Count == 0 ? null : [.. r.Characters], Rarity = r.Rarity, Exclusive = r.Exclusive, Share = r.Exclusive || r.Share == 0 ? null : r.Share, Include = r.Includes.Count == 0 ? null : [.. r.Includes.Order()], Exclude = r.Excludes.Count == 0 ? null : [.. r.Excludes.Order()], Weight = r.Weight == 1 ? null : r.Weight })],
            Exclusive = banner.ExclusiveTiers.Count == 0 ? null : [.. banner.ExclusiveTiers.Distinct().OrderByDescending(t => t.Rarity).ThenBy(t => t.Kind).Select(t => new TierKeyDto(t.Rarity, t.Kind))],
            SharesMedalOf = banner.SharesMedalOf,
            WeaponAttribute = banner.WeaponAttribute,
            WeaponSkillBehaviour = banner.WeaponSkillBehaviour,
            UnownedCostumes = banner.UnownedCostumes ? true : null,
            Guarantee = banner.Guarantee == SlotGuarantee.ThreeStar ? null : GuaranteeDto.Of(banner.Guarantee),
            BoostOtherSlots = banner.BoostOtherSlots ? null : false,
            AwakeningGrant = banner.AwakeningGrant == 0 ? null : banner.AwakeningGrant,
            DuplicateRankWeights = banner.DuplicateRankWeights is { } weights ? [.. weights] : null,
            Listing = banner.Listing == null ? null : ListingDto.From(banner.Listing),
            StepUp = banner.StepUp ? true : null,
            MaxRounds = banner.StepUp && banner.MaxRounds > 0 ? banner.MaxRounds : null,
            Enabled = banner.Enabled ? null : false
        };
    }
}

/// <summary>Compares phases by value (their bonus lists included).</summary>
public sealed class PhaseComparer : IEqualityComparer<PhaseSetup>
{
    public static readonly PhaseComparer Instance = new();

    public bool Equals(PhaseSetup? x, PhaseSetup? y)
        => x != null && y != null && (x with { Bonus = null }) == (y with { Bonus = null }) && x.Bonuses.SequenceEqual(y.Bonuses);

    public int GetHashCode(PhaseSetup obj) => (obj with { Bonus = null }).GetHashCode();
}
