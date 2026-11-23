using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MariesWonderland.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddGachaFreeAndDailyCounters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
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
        }
    }
}
