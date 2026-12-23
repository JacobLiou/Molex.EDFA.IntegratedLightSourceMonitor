using LightSourceMonitor.Data;
using LightSourceMonitor.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LightSourceMonitor.Services.Retention;

public class DataRetentionService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<DataRetentionService> _logger;

    private const int MeasurementRetentionDays = 30;
    private const int AlarmRetentionDays = 90;
    private static readonly TimeSpan RunInterval = TimeSpan.FromHours(1);
    private const int BatchSize = 5000;

    public DataRetentionService(IServiceProvider services, ILogger<DataRetentionService> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("DataRetentionService started (measurements={MeasDays}d, alarms={AlarmDays}d, interval={Interval}h)",
            MeasurementRetentionDays, AlarmRetentionDays, RunInterval.TotalHours);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(RunInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await RunCleanupAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Data retention cleanup failed");
            }
        }

        _logger.LogInformation("DataRetentionService stopped");
    }

    /// <summary>
    /// 清理过期数据：PD / WM / WBA 三张测量表按 {MeasurementRetentionDays} 天，告警按 {AlarmRetentionDays} 天。
    /// 不做「只删已同步」约束（TMS 暂不对接，数据到期即删，演进日志 #10）。
    /// </summary>
    internal async Task RunCleanupAsync(CancellationToken ct)
    {
        var totalPdDeleted = await DeleteExpiredMeasurementsAsync<MeasurementRecord>(ct);
        var totalWmDeleted = await DeleteExpiredMeasurementsAsync<WmMeasurementRecord>(ct);
        var totalWbaDeleted = await DeleteExpiredMeasurementsAsync<WbaMeasurementRecord>(ct);
        var totalStabilityDeleted = await DeleteExpiredMeasurementsAsync<ChannelStabilityRecord>(ct);
        var totalAlarmDeleted = await DeleteExpiredAlarmsAsync(ct);

        if (totalPdDeleted == 0 && totalWmDeleted == 0 && totalWbaDeleted == 0 && totalStabilityDeleted == 0 && totalAlarmDeleted == 0)
            return;

        _logger.LogInformation(
            "Data retention cleanup: deleted {PdCount} PD, {WmCount} WM, {WbaCount} WBA, {StabilityCount} stability measurements (>{MeasDays}d), {AlarmCount} alarms (>{AlarmDays}d)",
            totalPdDeleted, totalWmDeleted, totalWbaDeleted, totalStabilityDeleted, MeasurementRetentionDays, totalAlarmDeleted, AlarmRetentionDays);

        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
            await db.Database.ExecuteSqlRawAsync("PRAGMA incremental_vacuum;", ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PRAGMA incremental_vacuum failed");
        }
    }

    private async Task<int> DeleteExpiredMeasurementsAsync<TRecord>(CancellationToken ct)
        where TRecord : class, ITimestampedMeasurement
    {
        var cutoff = DateTime.Now.AddDays(-MeasurementRetentionDays);
        var totalDeleted = 0;

        while (!ct.IsCancellationRequested)
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();

            var batch = await db.Set<TRecord>()
                .Where(r => r.Timestamp < cutoff)
                .OrderBy(r => r.Id)
                .Take(BatchSize)
                .ToListAsync(ct);

            if (batch.Count == 0)
                break;

            db.Set<TRecord>().RemoveRange(batch);
            await db.SaveChangesAsync(ct);
            totalDeleted += batch.Count;
        }

        return totalDeleted;
    }

    private async Task<int> DeleteExpiredAlarmsAsync(CancellationToken ct)
    {
        var cutoff = DateTime.Now.AddDays(-AlarmRetentionDays);
        var totalDeleted = 0;

        while (!ct.IsCancellationRequested)
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();

            var batch = await db.AlarmEvents
                .Where(a => a.OccurredAt < cutoff)
                .OrderBy(a => a.Id)
                .Take(BatchSize)
                .ToListAsync(ct);

            if (batch.Count == 0)
                break;

            db.AlarmEvents.RemoveRange(batch);
            await db.SaveChangesAsync(ct);
            totalDeleted += batch.Count;
        }

        return totalDeleted;
    }
}
