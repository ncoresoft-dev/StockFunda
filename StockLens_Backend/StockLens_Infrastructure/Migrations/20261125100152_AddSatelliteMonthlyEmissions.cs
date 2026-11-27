using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StockLens_Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSatelliteMonthlyEmissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SatelliteMonthlyEmissions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SiteId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    CompanySymbol = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Month = table.Column<string>(type: "nvarchar(7)", maxLength: 7, nullable: false),
                    MonthLabel = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    FromDateUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ToDateUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    MeanNo2 = table.Column<double>(type: "float", nullable: true),
                    MeanNo2Micromol = table.Column<double>(type: "float", nullable: true),
                    No2SampleCount = table.Column<int>(type: "int", nullable: false),
                    HasValidNo2 = table.Column<bool>(type: "bit", nullable: false),
                    No2Status = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    MeanSo2 = table.Column<double>(type: "float", nullable: true),
                    MeanSo2Micromol = table.Column<double>(type: "float", nullable: true),
                    So2SampleCount = table.Column<int>(type: "int", nullable: false),
                    HasValidSo2 = table.Column<bool>(type: "bit", nullable: false),
                    So2Status = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    IsMonthClosed = table.Column<bool>(type: "bit", nullable: false),
                    FetchedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SatelliteMonthlyEmissions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SatelliteMonthlyEmissions_SiteId_Month",
                table: "SatelliteMonthlyEmissions",
                columns: new[] { "SiteId", "Month" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SatelliteMonthlyEmissions_Symbol_Month",
                table: "SatelliteMonthlyEmissions",
                columns: new[] { "CompanySymbol", "Month" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SatelliteMonthlyEmissions");
        }
    }
}
