using Microsoft.EntityFrameworkCore;

namespace MariesWonderland.Models.Entities;

/// <summary>
/// How many times a user ran a banner's phases of one kind (<see cref="Summons.PhaseKind"/>: single, 10x, first-free),
/// for the phase limits. The gem and ticket phases of a kind share the counter. A daily limit counts within the game day
/// that <see cref="WindowStart"/> starts (Unix millis; 0 = not a daily count).
/// </summary>
[PrimaryKey(nameof(UserId), nameof(GachaId), nameof(Kind))]
public class EntitySGachaPhaseState : IUserEntity
{
    public long UserId { get; set; }

    public int GachaId { get; set; }

    public int Kind { get; set; }

    public int Count { get; set; }

    public long WindowStart { get; set; }
}
