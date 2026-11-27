using Microsoft.EntityFrameworkCore;

namespace MariesWonderland.Models.Entities;

/// <summary>
/// Server-side fortune draw state per event: how many draws the user has made and whether Mama's fortune came up,
/// for the guaranteed Mama draw. Never sent to the client.
/// </summary>
[PrimaryKey(nameof(UserId), nameof(OmikujiId))]
public class EntitySUserOmikuji : IUserEntity
{
    public long UserId { get; set; }
    public int OmikujiId { get; set; }
    public int DrawCount { get; set; }
    public bool HasDrawnMama { get; set; }
}
