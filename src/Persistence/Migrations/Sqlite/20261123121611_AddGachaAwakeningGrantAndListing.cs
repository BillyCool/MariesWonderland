using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MariesWonderland.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddGachaAwakeningGrantAndListing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AwakeningGrant",
                table: "GachaBanners",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ListingAsset",
                table: "GachaBanners",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ListingEnd",
                table: "GachaBanners",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "ListingSortOrder",
                table: "GachaBanners",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "ListingStart",
                table: "GachaBanners",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AwakeningGrant",
                table: "GachaBanners");

            migrationBuilder.DropColumn(
                name: "ListingAsset",
                table: "GachaBanners");

            migrationBuilder.DropColumn(
                name: "ListingEnd",
                table: "GachaBanners");

            migrationBuilder.DropColumn(
                name: "ListingSortOrder",
                table: "GachaBanners");

            migrationBuilder.DropColumn(
                name: "ListingStart",
                table: "GachaBanners");
        }
    }
}
