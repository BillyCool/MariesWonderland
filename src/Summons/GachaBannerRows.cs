namespace MariesWonderland.Summons;

// The banner tables (GachaBannerStore). A banner is one aggregate: its row and its phase, bonus, featured and rule rows
// are always written and reset together. Banners are keyed by gacha id and mode, so a step-up group can get its own row
// later even where its id equals a basic banner's.

/// <summary>A rate preset (profile): a full table of weights per rarity and kind.</summary>
public sealed class GachaPresetRow
{
    public string Key { get; set; } = "";

    public string Title { get; set; } = "";

    public int? LastSlot { get; set; }

    public int? LastSlotKind { get; set; }
}

public sealed class GachaPresetTierRow
{
    public string PresetKey { get; set; } = "";

    public int Rarity { get; set; }

    public int Kind { get; set; }

    public double Weight { get; set; }
}

public sealed class GachaBannerRow
{
    public int GachaId { get; set; }

    /// <summary>A <see cref="Models.Type.GachaModeType"/>: BASIC for every banner so far.</summary>
    public int Mode { get; set; }

    public string Title { get; set; } = "";

    public int Source { get; set; }

    public string? SourceRef { get; set; }

    public string ProfileKey { get; set; } = "";

    /// <summary>False hides the banner from the summon list and refuses its draws.</summary>
    public bool Enabled { get; set; } = true;

    public int? SharesMedalOf { get; set; }

    public int? WeaponAttribute { get; set; }

    public int? WeaponSkillBehaviour { get; set; }

    public bool UnownedCostumes { get; set; }

    public bool GuaranteeFeatured { get; set; }

    public int AwakeningGrant { get; set; }

    /// <summary>Comma-separated odds of duplicate ranks 1 to 5, null = equal.</summary>
    public string? DuplicateRankWeights { get; set; }

    /// <summary>The listing of a banner with no master banner row: its image (null = none) and dates (0 = open) and place.</summary>
    public string? ListingAsset { get; set; }

    public long ListingStart { get; set; }

    public long ListingEnd { get; set; }

    public int ListingSortOrder { get; set; }

    /// <summary>A step-up banner: its phases are its steps.</summary>
    public bool StepUp { get; set; }

    /// <summary>A step-up's rounds (all steps once = one round); 0 = no limit.</summary>
    public int MaxRounds { get; set; }

    /// <summary>The exclusive tiers, as "RARITY:KIND" (e.g. "SS_RARE:COSTUME").</summary>
    public List<string> ExclusiveTiers { get; set; } = [];

    public DateTimeOffset UpdatedAt { get; set; }

    public string UpdatedBy { get; set; } = "";
}

public sealed class GachaBannerPhaseRow
{
    public int GachaId { get; set; }

    public int Mode { get; set; }

    public int Slot { get; set; }

    public int SortOrder { get; set; }

    public int Kind { get; set; }

    public int PriceType { get; set; }

    public int PriceId { get; set; }

    public int Price { get; set; }

    public int RegularPrice { get; set; }

    public int Draws { get; set; }

    public int LimitScope { get; set; }

    public int Limit { get; set; }

    public bool LastSlot { get; set; }

    /// <summary>The rate preset this phase rolls with; null = the banner's.</summary>
    public string? ProfileKey { get; set; }

    /// <summary>A step-up step that draws only weapons of this element (AttributeType); null = the banner's pool.</summary>
    public int? WeaponAttribute { get; set; }

    /// <summary>A step-up step whose held last slot is a featured costume.</summary>
    public bool LastSlotFeatured { get; set; }

    public bool LastSlotRules { get; set; }

    public bool FeaturedOnly { get; set; }
}

public sealed class GachaBannerPhaseBonusRow
{
    public int GachaId { get; set; }

    public int Mode { get; set; }

    public int Slot { get; set; }

    public int SortOrder { get; set; }

    public int PossessionType { get; set; }

    public int PossessionId { get; set; }

    public int Count { get; set; }
}

public sealed class GachaBannerFeaturedRow
{
    public int GachaId { get; set; }

    public int Mode { get; set; }

    public int PossessionType { get; set; }

    public int PossessionId { get; set; }

    public int SortOrder { get; set; }

    public double Share { get; set; }

    /// <summary>The item's place among the banner's slides; 0 = not shown.</summary>
    public int PromotionOrder { get; set; }
}

public sealed class GachaBannerRuleRow
{
    public int GachaId { get; set; }

    public int Mode { get; set; }

    public int SortOrder { get; set; }

    public List<int> Series { get; set; } = [];

    public List<int> Characters { get; set; } = [];

    public int Rarity { get; set; }

    public bool Exclusive { get; set; }

    public double Share { get; set; }

    public List<int> Include { get; set; } = [];

    public List<int> Exclude { get; set; } = [];

    public double Weight { get; set; } = 1;
}
