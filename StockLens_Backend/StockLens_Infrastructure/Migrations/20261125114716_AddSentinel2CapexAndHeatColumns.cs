using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StockLens_Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSentinel2CapexAndHeatColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "BuiltUpPercent",
                table: "SatelliteMonthlyEmissions",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HasValidSentinel2",
                table: "SatelliteMonthlyEmissions",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<double>(
                name: "HeatIntensity",
                table: "SatelliteMonthlyEmissions",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Sentinel2SampleCount",
                table: "SatelliteMonthlyEmissions",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BuiltUpPercent",
                table: "SatelliteMonthlyEmissions");

            migrationBuilder.DropColumn(
                name: "HasValidSentinel2",
                table: "SatelliteMonthlyEmissions");

            migrationBuilder.DropColumn(
                name: "HeatIntensity",
                table: "SatelliteMonthlyEmissions");

            migrationBuilder.DropColumn(
                name: "Sentinel2SampleCount",
                table: "SatelliteMonthlyEmissions");
        }
    }
}
