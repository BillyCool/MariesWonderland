using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MariesWonderland.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class GachaBannerTablesAndPairs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FreeExecCount",
                table: "SGachaBannerState");

            migrationBuilder.DropColumn(
                name: "TodayDatetime",
                table: "SGachaBannerState");

            migrationBuilder.DropColumn(
                name: "TodayExecCount",
                table: "SGachaBannerState");

            migrationBuilder.DropColumn(
                name: "Customized",
                table: "GeneralPoolEntries");

            migrationBuilder.DropColumn(
                name: "DefaultInPool",
                table: "GeneralPoolEntries");

            migrationBuilder.DropColumn(
                name: "Reason",
                table: "GeneralPoolEntries");

            migrationBuilder.DropColumn(
                name: "SeedChanged",
                table: "GeneralPoolEntries");

            // The seed hash isn't an administrator's note: drop it and start the notes empty.
            migrationBuilder.DropColumn(
                name: "SeedHash",
                table: "GeneralPoolEntries");

            migrationBuilder.AddColumn<string>(
                name: "AdminNote",
                table: "GeneralPoolEntries",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "CostumeWeaponPairs",
                columns: table => new
                {
                    CostumeId = table.Column<int>(type: "INTEGER", nullable: false),
                    WeaponId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CostumeWeaponPairs", x => x.CostumeId);
                });

            migrationBuilder.CreateTable(
                name: "GachaBannerFeatured",
                columns: table => new
                {
                    GachaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    PossessionType = table.Column<int>(type: "INTEGER", nullable: false),
                    PossessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Share = table.Column<double>(type: "REAL", nullable: false),
                    PromotionOrder = table.Column<int>(type: "INTEGER", nullable: false)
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
                    PossessionType = table.Column<int>(type: "INTEGER", nullable: false),
                    PossessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Count = table.Column<int>(type: "INTEGER", nullable: false)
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
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    PriceType = table.Column<int>(type: "INTEGER", nullable: false),
                    PriceId = table.Column<int>(type: "INTEGER", nullable: false),
                    Price = table.Column<int>(type: "INTEGER", nullable: false),
                    RegularPrice = table.Column<int>(type: "INTEGER", nullable: false),
                    Draws = table.Column<int>(type: "INTEGER", nullable: false),
                    LimitScope = table.Column<int>(type: "INTEGER", nullable: false),
                    Limit = table.Column<int>(type: "INTEGER", nullable: false),
                    LastSlot = table.Column<bool>(type: "INTEGER", nullable: false)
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
                    Series = table.Column<string>(type: "TEXT", nullable: false),
                    Characters = table.Column<string>(type: "TEXT", nullable: false),
                    Rarity = table.Column<int>(type: "INTEGER", nullable: false),
                    Exclusive = table.Column<bool>(type: "INTEGER", nullable: false),
                    Share = table.Column<double>(type: "REAL", nullable: false)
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
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    Source = table.Column<int>(type: "INTEGER", nullable: false),
                    SourceRef = table.Column<string>(type: "TEXT", nullable: true),
                    ProfileKey = table.Column<string>(type: "TEXT", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    SharesMedalOf = table.Column<int>(type: "INTEGER", nullable: true),
                    WeaponAttribute = table.Column<int>(type: "INTEGER", nullable: true),
                    WeaponSkillBehaviour = table.Column<int>(type: "INTEGER", nullable: true),
                    UnownedCostumes = table.Column<bool>(type: "INTEGER", nullable: false),
                    GuaranteeFeatured = table.Column<bool>(type: "INTEGER", nullable: false),
                    ExclusiveTiers = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", nullable: false)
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
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    LastSlot = table.Column<int>(type: "INTEGER", nullable: true),
                    LastSlotKind = table.Column<int>(type: "INTEGER", nullable: true)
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

            migrationBuilder.CreateTable(
                name: "SGachaPhaseState",
                columns: table => new
                {
                    UserId = table.Column<long>(type: "INTEGER", nullable: false),
                    GachaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Count = table.Column<int>(type: "INTEGER", nullable: false),
                    WindowStart = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SGachaPhaseState", x => new { x.UserId, x.GachaId, x.Kind });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CostumeWeaponPairs");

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

            migrationBuilder.DropTable(
                name: "SGachaPhaseState");

            migrationBuilder.DropColumn(
                name: "AdminNote",
                table: "GeneralPoolEntries");

            migrationBuilder.AddColumn<string>(
                name: "SeedHash",
                table: "GeneralPoolEntries",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "FreeExecCount",
                table: "SGachaBannerState",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "TodayDatetime",
                table: "SGachaBannerState",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "TodayExecCount",
                table: "SGachaBannerState",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "Customized",
                table: "GeneralPoolEntries",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "DefaultInPool",
                table: "GeneralPoolEntries",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                table: "GeneralPoolEntries",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "SeedChanged",
                table: "GeneralPoolEntries",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }
    }
}
