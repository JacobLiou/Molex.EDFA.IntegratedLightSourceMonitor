using LightSourceMonitor.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LightSourceMonitor.Migrations;

[DbContext(typeof(MonitorDbContext))]
[Migration("20261223170000_AddIncidentWorkflow")]
public partial class AddIncidentWorkflow : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(name: "EscalatedAt", table: "AlarmEvents", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<DateTime>(name: "AcknowledgedAt", table: "AlarmEvents", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>(name: "AcknowledgedBy", table: "AlarmEvents", type: "TEXT", nullable: false, defaultValue: "");
        migrationBuilder.AddColumn<string>(name: "AckNote", table: "AlarmEvents", type: "TEXT", nullable: false, defaultValue: "");

        migrationBuilder.CreateTable(
            name: "AlarmNotificationRecords",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                DigestId = table.Column<string>(type: "TEXT", nullable: false),
                AlarmEventId = table.Column<long>(type: "INTEGER", nullable: false),
                DeviceSN = table.Column<string>(type: "TEXT", nullable: false),
                AlarmType = table.Column<int>(type: "INTEGER", nullable: false),
                Phase = table.Column<int>(type: "INTEGER", nullable: false),
                OccurredAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                Status = table.Column<int>(type: "INTEGER", nullable: false),
                Reason = table.Column<string>(type: "TEXT", nullable: false),
                ChannelCount = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table => { table.PrimaryKey("PK_AlarmNotificationRecords", x => x.Id); });

        migrationBuilder.CreateIndex(
            name: "IX_AlarmNotificationRecords_AlarmEventId_OccurredAt",
            table: "AlarmNotificationRecords",
            columns: new[] { "AlarmEventId", "OccurredAt" });
        migrationBuilder.CreateIndex(
            name: "IX_AlarmNotificationRecords_DigestId",
            table: "AlarmNotificationRecords",
            column: "DigestId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "AlarmNotificationRecords");
        migrationBuilder.DropColumn(name: "EscalatedAt", table: "AlarmEvents");
        migrationBuilder.DropColumn(name: "AcknowledgedAt", table: "AlarmEvents");
        migrationBuilder.DropColumn(name: "AcknowledgedBy", table: "AlarmEvents");
        migrationBuilder.DropColumn(name: "AckNote", table: "AlarmEvents");
    }
}
