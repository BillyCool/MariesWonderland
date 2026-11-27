using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MariesWonderland.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddOmikuji : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SOmikuji",
                columns: table => new
                {
                    OmikujiId = table.Column<int>(type: "INTEGER", nullable: false),
                    GuaranteedMamaDraw = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SOmikuji", x => x.OmikujiId);
                });

            migrationBuilder.CreateTable(
                name: "SOmikujiFortune",
                columns: table => new
                {
                    OmikujiId = table.Column<int>(type: "INTEGER", nullable: false),
                    ResultAssetId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Weight = table.Column<int>(type: "INTEGER", nullable: false),
                    IsMama = table.Column<bool>(type: "INTEGER", nullable: false),
                    Rewards = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SOmikujiFortune", x => new { x.OmikujiId, x.ResultAssetId });
                });

            migrationBuilder.CreateTable(
                name: "SUserOmikuji",
                columns: table => new
                {
                    UserId = table.Column<long>(type: "INTEGER", nullable: false),
                    OmikujiId = table.Column<int>(type: "INTEGER", nullable: false),
                    DrawCount = table.Column<int>(type: "INTEGER", nullable: false),
                    HasDrawnMama = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SUserOmikuji", x => new { x.UserId, x.OmikujiId });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SOmikuji");

            migrationBuilder.DropTable(
                name: "SOmikujiFortune");

            migrationBuilder.DropTable(
                name: "SUserOmikuji");
        }
    }
}
