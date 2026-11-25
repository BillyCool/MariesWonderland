using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MariesWonderland.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class GachaBannersAsJsonRows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GachaBannerFeatured");

            migrationBuilder.DropTable(
                name: "GachaBannerPhaseBonuses");

            migrationBuilder.DropTable(
                name: "GachaBannerPhases");

            migrationBuilder.DropTable(
                name: "GachaBannerRules");

            migrationBuilder.DropTable(
                name: "GachaBanners");

            migrationBuilder.DropTable(
                name: "GachaPresets");

            migrationBuilder.DropTable(
                name: "GachaPresetTiers");

            migrationBuilder.CreateTable(
                name: "SGachaBanner",
                columns: table => new
                {
                    GachaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ProfileKey = table.Column<string>(type: "TEXT", nullable: false),
                    ListingAsset = table.Column<string>(type: "TEXT", nullable: true),
                    StartDatetime = table.Column<long>(type: "INTEGER", nullable: false),
                    EndDatetime = table.Column<long>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Body = table.Column<string>(type: "TEXT", nullable: false),
                    SeedHash = table.Column<string>(type: "TEXT", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SGachaBanner", x => x.GachaId);
                });

            migrationBuilder.CreateTable(
                name: "SGachaPreset",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    Body = table.Column<string>(type: "TEXT", nullable: false),
                    SeedHash = table.Column<string>(type: "TEXT", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SGachaPreset", x => x.Key);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SGachaBanner");

            migrationBuilder.DropTable(
                name: "SGachaPreset");

            migrationBuilder.CreateTable(
                name: "GachaBannerFeatured",
                columns: table => new
                {
                    GachaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    PossessionType = table.Column<int>(type: "INTEGER", nullable: false),
                    PossessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    PromotionOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Share = table.Column<double>(type: "REAL", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GachaBannerFeatured", x => new { x.GachaId, x.Mode, x.PossessionType, x.PossessionId });
                });

            migrationBuilder.CreateTable(
                name: "GachaBannerPhaseBonuses",
                columns: table => new
                {
                    GachaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    Slot = table.Column<int>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Count = table.Column<int>(type: "INTEGER", nullable: false),
                    PossessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    PossessionType = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GachaBannerPhaseBonuses", x => new { x.GachaId, x.Mode, x.Slot, x.SortOrder });
                });

            migrationBuilder.CreateTable(
                name: "GachaBannerPhases",
                columns: table => new
                {
                    GachaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    Slot = table.Column<int>(type: "INTEGER", nullable: false),
                    Draws = table.Column<int>(type: "INTEGER", nullable: false),
                    FeaturedOnly = table.Column<bool>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    LastSlot = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastSlotFeatured = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastSlotRules = table.Column<bool>(type: "INTEGER", nullable: false),
                    Limit = table.Column<int>(type: "INTEGER", nullable: false),
                    LimitScope = table.Column<int>(type: "INTEGER", nullable: false),
                    Price = table.Column<int>(type: "INTEGER", nullable: false),
                    PriceId = table.Column<int>(type: "INTEGER", nullable: false),
                    PriceType = table.Column<int>(type: "INTEGER", nullable: false),
                    ProfileKey = table.Column<string>(type: "TEXT", nullable: true),
                    RegularPrice = table.Column<int>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    WeaponAttribute = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GachaBannerPhases", x => new { x.GachaId, x.Mode, x.Slot });
                });

            migrationBuilder.CreateTable(
                name: "GachaBannerRules",
                columns: table => new
                {
                    GachaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Characters = table.Column<string>(type: "TEXT", nullable: false),
                    Exclude = table.Column<string>(type: "TEXT", nullable: false),
                    Exclusive = table.Column<bool>(type: "INTEGER", nullable: false),
                    Include = table.Column<string>(type: "TEXT", nullable: false),
                    Rarity = table.Column<int>(type: "INTEGER", nullable: false),
                    Series = table.Column<string>(type: "TEXT", nullable: false),
                    Share = table.Column<double>(type: "REAL", nullable: false),
                    Weight = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GachaBannerRules", x => new { x.GachaId, x.Mode, x.SortOrder });
                });

            migrationBuilder.CreateTable(
                name: "GachaBanners",
                columns: table => new
                {
                    GachaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    AwakeningGrant = table.Column<int>(type: "INTEGER", nullable: false),
                    DuplicateRankWeights = table.Column<string>(type: "TEXT", nullable: true),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ExclusiveTiers = table.Column<string>(type: "TEXT", nullable: false),
                    GuaranteeFeatured = table.Column<bool>(type: "INTEGER", nullable: false),
                    ListingAsset = table.Column<string>(type: "TEXT", nullable: true),
                    ListingEnd = table.Column<long>(type: "INTEGER", nullable: false),
                    ListingSortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    ListingStart = table.Column<long>(type: "INTEGER", nullable: false),
                    MaxRounds = table.Column<int>(type: "INTEGER", nullable: false),
                    ProfileKey = table.Column<string>(type: "TEXT", nullable: false),
                    SharesMedalOf = table.Column<int>(type: "INTEGER", nullable: true),
                    Source = table.Column<int>(type: "INTEGER", nullable: false),
                    SourceRef = table.Column<string>(type: "TEXT", nullable: true),
                    StepUp = table.Column<bool>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    UnownedCostumes = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", nullable: false),
                    WeaponAttribute = table.Column<int>(type: "INTEGER", nullable: true),
                    WeaponSkillBehaviour = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GachaBanners", x => new { x.GachaId, x.Mode });
                });

            migrationBuilder.CreateTable(
                name: "GachaPresets",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    LastSlot = table.Column<int>(type: "INTEGER", nullable: true),
                    LastSlotKind = table.Column<int>(type: "INTEGER", nullable: true),
                    Title = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GachaPresets", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "GachaPresetTiers",
                columns: table => new
                {
                    PresetKey = table.Column<string>(type: "TEXT", nullable: false),
                    Rarity = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Weight = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GachaPresetTiers", x => new { x.PresetKey, x.Rarity, x.Kind });
                });
        }
    }
}
