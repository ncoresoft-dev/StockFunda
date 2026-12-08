using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StockLens_Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPortTrafficSnapshotsAndDailySummaries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PortDailySummaries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SiteId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    DateIst = table.Column<DateTime>(type: "date", nullable: false),
                    SnapshotsCount = table.Column<int>(type: "int", nullable: false),
                    TotalUniqueShips = table.Column<int>(type: "int", nullable: false),
                    ArrivedCount = table.Column<int>(type: "int", nullable: false),
                    DepartedCount = table.Column<int>(type: "int", nullable: false),
                    UniqueBerthed = table.Column<int>(type: "int", nullable: false),
                    UniqueAnchored = table.Column<int>(type: "int", nullable: false),
                    UniqueInbound = table.Column<int>(type: "int", nullable: false),
                    UniquePassing = table.Column<int>(type: "int", nullable: false),
                    LastSnapshotUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PortDailySummaries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PortVesselSnapshots",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SiteId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    SnapshotAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SnapshotDateIst = table.Column<DateTime>(type: "date", nullable: false),
                    Mmsi = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Imo = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ShipName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ShipType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Category = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Destination = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SpeedKnots = table.Column<double>(type: "float", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PortVesselSnapshots", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "UX_PortDailySummaries_Site_Date",
                table: "PortDailySummaries",
                columns: new[] { "SiteId", "DateIst" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PortVesselSnapshots_Site_Date_Time",
                table: "PortVesselSnapshots",
                columns: new[] { "SiteId", "SnapshotDateIst", "SnapshotAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PortDailySummaries");

            migrationBuilder.DropTable(
                name: "PortVesselSnapshots");
        }
    }
}
