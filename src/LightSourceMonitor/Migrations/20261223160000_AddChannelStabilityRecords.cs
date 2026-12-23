using LightSourceMonitor.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LightSourceMonitor.Migrations;

[DbContext(typeof(MonitorDbContext))]
[Migration("20261223160000_AddChannelStabilityRecords")]
public partial class AddChannelStabilityRecords : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ChannelStabilityRecords",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ChannelId = table.Column<int>(type: "INTEGER", nullable: false),
                MetricKind = table.Column<int>(type: "INTEGER", nullable: false),
                DeviceSN = table.Column<string>(type: "TEXT", nullable: false),
                ChannelName = table.Column<string>(type: "TEXT", nullable: false),
                Timestamp = table.Column<DateTime>(type: "TEXT", nullable: false),
                ExpectedSampleCount = table.Column<int>(type: "INTEGER", nullable: false),
                ValidSampleCount = table.Column<int>(type: "INTEGER", nullable: false),
                DataCompleteness = table.Column<double>(type: "REAL", nullable: false),
                Mean = table.Column<double>(type: "REAL", nullable: false),
                StdDev = table.Column<double>(type: "REAL", nullable: false),
                Min = table.Column<double>(type: "REAL", nullable: false),
                Max = table.Column<double>(type: "REAL", nullable: false),
                PeakToPeak = table.Column<double>(type: "REAL", nullable: false),
                DriftRatePerHour = table.Column<double>(type: "REAL", nullable: false),
                SpikeCount = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table => { table.PrimaryKey("PK_ChannelStabilityRecords", x => x.Id); });

        migrationBuilder.CreateIndex(
            name: "IX_ChannelStabilityRecords_ChannelId_MetricKind_Timestamp",
            table: "ChannelStabilityRecords",
            columns: new[] { "ChannelId", "MetricKind", "Timestamp" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ChannelStabilityRecords");
    }
}
