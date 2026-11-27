using MariesWonderland.Models.Type;
using Microsoft.EntityFrameworkCore;

namespace MariesWonderland.Models.Entities;

/// <summary>
/// A fortune draw event's rule (server-wide, not a user table; Omikuji/OmikujiStore): the draw that gives Mama's fortune
/// when it hasn't come up yet. Keyed by <c>m_omikuji</c>'s id.
/// </summary>
[PrimaryKey(nameof(OmikujiId))]
public class EntitySOmikuji
{
    public int OmikujiId { get; set; }

    public int GuaranteedMamaDraw { get; set; }
}

/// <summary>
/// One fortune of a draw event (server-wide; Omikuji/OmikujiStore): its result image
/// (<c>omikuji_result_{ResultAssetId}</c>), its weight among the event's fortunes, whether it is Mama's and its items.
/// </summary>
[PrimaryKey(nameof(OmikujiId), nameof(ResultAssetId))]
public class EntitySOmikujiFortune
{
    public int OmikujiId { get; set; }

    public int ResultAssetId { get; set; }

    public string Name { get; set; } = "";

    public int Weight { get; set; }

    public bool IsMama { get; set; }

    public List<OmikujiReward> Rewards { get; set; } = [];
}

/// <summary>One item a fortune gives.</summary>
public class OmikujiReward
{
    public PossessionType PossessionType { get; set; }

    public int PossessionId { get; set; }

    public int Count { get; set; }
}
