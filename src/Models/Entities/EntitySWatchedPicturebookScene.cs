using Microsoft.EntityFrameworkCore;

namespace MariesWonderland.Models.Entities;

/// <summary>
/// A picture-book story scene (<c>QuestSceneType.PICTURE_BOOK</c>) the user has reached at least once. The profile's
/// "Picturebooks Watched" counts these rows, so a replay adds nothing. Never sent to the client.
/// </summary>
[PrimaryKey(nameof(UserId), nameof(QuestSceneId))]
public class EntitySWatchedPicturebookScene : IUserEntity
{
    public long UserId { get; set; }

    public int QuestSceneId { get; set; }
}
