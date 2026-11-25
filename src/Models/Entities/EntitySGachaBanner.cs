using Microsoft.EntityFrameworkCore;

namespace MariesWonderland.Models.Entities;

/// <summary>
/// A summon banner's setup (server-wide, not a user table; Summons/GachaBannerStore). What admins edit most is in columns;
/// the mechanics (phases, featured items, rules, flags) are one JSON document in <see cref="Body"/>, in the seed's banner
/// shape without the columns' fields.
/// </summary>
[PrimaryKey(nameof(GachaId))]
public class EntitySGachaBanner
{
    public int GachaId { get; set; }

    public string Title { get; set; } = "";

    /// <summary>False hides the banner from the summon list and refuses its draws.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The rate preset's key (<see cref="EntitySGachaPreset.Key"/>).</summary>
    public string ProfileKey { get; set; } = "";

    /// <summary>The listing image; null = not listed.</summary>
    public string? ListingAsset { get; set; }

    /// <summary>When the banner opens (Unix millis; 0 = always open).</summary>
    public long StartDatetime { get; set; }

    /// <summary>When the banner closes (Unix millis; 0 = never).</summary>
    public long EndDatetime { get; set; }

    public int SortOrder { get; set; }

    /// <summary>The rest of the setup as JSON.</summary>
    public string Body { get; set; } = "{}";

    /// <summary>
    /// The fingerprint of the seed's version this row was made from; null for a banner the seed doesn't have. The row is
    /// unedited while its own fingerprint equals this one, and then follows the seed.
    /// </summary>
    public string? SeedHash { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string UpdatedBy { get; set; } = "";
}

/// <summary>A gacha rate preset (server-wide; Summons/GachaBannerStore): its tiers and last-slot rule as JSON in <see cref="Body"/>.</summary>
[PrimaryKey(nameof(Key))]
public class EntitySGachaPreset
{
    public string Key { get; set; } = "";

    public string Title { get; set; } = "";

    public string Body { get; set; } = "{}";

    /// <summary>As <see cref="EntitySGachaBanner.SeedHash"/>.</summary>
    public string? SeedHash { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string UpdatedBy { get; set; } = "";
}
