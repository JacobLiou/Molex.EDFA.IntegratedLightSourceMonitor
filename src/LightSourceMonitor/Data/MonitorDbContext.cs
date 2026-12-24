using Microsoft.EntityFrameworkCore;
using LightSourceMonitor.Models;

namespace LightSourceMonitor.Data;

public class MonitorDbContext : DbContext
{
    public DbSet<MeasurementRecord> MeasurementRecords => Set<MeasurementRecord>();
    public DbSet<WmMeasurementRecord> WmMeasurementRecords => Set<WmMeasurementRecord>();
    public DbSet<WbaMeasurementRecord> WbaMeasurementRecords => Set<WbaMeasurementRecord>();
    public DbSet<AlarmEvent> AlarmEvents => Set<AlarmEvent>();
    public DbSet<ChannelStabilityRecord> ChannelStabilityRecords => Set<ChannelStabilityRecord>();
    public DbSet<AlarmNotificationRecord> AlarmNotificationRecords => Set<AlarmNotificationRecord>();

    public MonitorDbContext(DbContextOptions<MonitorDbContext> options) : base(options)
    {
        Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MeasurementRecord>(entity =>
        {
            entity.HasIndex(e => new { e.ChannelId, e.Timestamp });
            entity.HasIndex(e => e.IsSyncedToTms);
        });

        modelBuilder.Entity<WmMeasurementRecord>(entity =>
        {
            entity.HasIndex(e => new { e.QueryDeviceId, e.ChannelIndex, e.Timestamp });
        });

        modelBuilder.Entity<WbaMeasurementRecord>(entity =>
        {
            entity.HasIndex(e => new { e.DeviceSN, e.Timestamp });
        });

        modelBuilder.Entity<AlarmEvent>(entity =>
        {
            entity.HasIndex(e => new { e.ChannelId, e.OccurredAt });
        });

        modelBuilder.Entity<ChannelStabilityRecord>(entity =>
        {
            entity.HasIndex(e => new { e.ChannelId, e.MetricKind, e.Timestamp });
        });

        modelBuilder.Entity<AlarmNotificationRecord>(entity =>
        {
            entity.HasIndex(e => new { e.AlarmEventId, e.OccurredAt });
            entity.HasIndex(e => e.DigestId);
        });
    }
}
