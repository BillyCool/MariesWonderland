using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MariesWonderland.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddGachaPhaseLastSlotFeatured : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "Weight",
                table: "GachaBannerRules",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<bool>(
                name: "FeaturedOnly",
                table: "GachaBannerPhases",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "LastSlotFeatured",
                table: "GachaBannerPhases",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "LastSlotRules",
                table: "GachaBannerPhases",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Weight",
                table: "GachaBannerRules");

            migrationBuilder.DropColumn(
                name: "FeaturedOnly",
                table: "GachaBannerPhases");

            migrationBuilder.DropColumn(
                name: "LastSlotFeatured",
                table: "GachaBannerPhases");

            migrationBuilder.DropColumn(
                name: "LastSlotRules",
                table: "GachaBannerPhases");
        }
    }
}
