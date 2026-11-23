using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MariesWonderland.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddGeneralPool : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "GeneralPoolEntries",
                columns: table => new
                {
                    PossessionType = table.Column<int>(type: "INTEGER", nullable: false),
                    PossessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    InPool = table.Column<bool>(type: "INTEGER", nullable: false),
                    DefaultInPool = table.Column<bool>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", nullable: false),
                    Customized = table.Column<bool>(type: "INTEGER", nullable: false),
                    SeedChanged = table.Column<bool>(type: "INTEGER", nullable: false),
                    SeedHash = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GeneralPoolEntries", x => new { x.PossessionType, x.PossessionId });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GeneralPoolEntries");
        }
    }
}
