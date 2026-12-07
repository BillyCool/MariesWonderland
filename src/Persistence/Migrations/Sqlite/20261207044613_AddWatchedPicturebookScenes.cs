using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MariesWonderland.Persistence.Migrations.Sqlite;

/// <inheritdoc />
public partial class AddWatchedPicturebookScenes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SWatchedPicturebookScene",
            columns: table => new
            {
                UserId = table.Column<long>(type: "INTEGER", nullable: false),
                QuestSceneId = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SWatchedPicturebookScene", x => new { x.UserId, x.QuestSceneId });
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SWatchedPicturebookScene");
    }
}
