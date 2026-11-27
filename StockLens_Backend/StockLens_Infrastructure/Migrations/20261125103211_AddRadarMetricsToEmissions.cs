using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StockLens_Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRadarMetricsToEmissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "HasValidRadar",
                table: "SatelliteMonthlyEmissions",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<double>(
                name: "MeanRadarVvDb",
                table: "SatelliteMonthlyEmissions",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RadarSampleCount",
                table: "SatelliteMonthlyEmissions",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HasValidRadar",
                table: "SatelliteMonthlyEmissions");

            migrationBuilder.DropColumn(
                name: "MeanRadarVvDb",
                table: "SatelliteMonthlyEmissions");

            migrationBuilder.DropColumn(
                name: "RadarSampleCount",
                table: "SatelliteMonthlyEmissions");
        }
    }
}
