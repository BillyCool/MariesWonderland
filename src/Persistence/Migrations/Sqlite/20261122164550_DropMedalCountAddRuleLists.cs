using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MariesWonderland.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class DropMedalCountAddRuleLists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MedalCount",
                table: "SGachaBannerState");

            migrationBuilder.AddColumn<string>(
                name: "Exclude",
                table: "GachaBannerRules",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "Include",
                table: "GachaBannerRules",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Exclude",
                table: "GachaBannerRules");

            migrationBuilder.DropColumn(
                name: "Include",
                table: "GachaBannerRules");

            migrationBuilder.AddColumn<int>(
                name: "MedalCount",
                table: "SGachaBannerState",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }
    }
}
