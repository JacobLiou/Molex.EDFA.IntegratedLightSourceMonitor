using System.Collections.Concurrent;
using LightSourceMonitor.Models;
using Microsoft.Extensions.Logging;

namespace LightSourceMonitor.Drivers;

public interface IWbaDeviceManager : IDisposable
{
    IReadOnlyDictionary<string, bool> ConnectionStates { get; }
    bool AnyConnected { get; }
    void ConfigureDevices(IEnumerable<WbaDeviceSettings> devices);
    bool TryReadTelemetry(string deviceSn, out WbaTelemetrySnapshot? telemetry);
    bool TryReconnect(string deviceSn);
    void CloseAll();

    /// <summary>
    /// 并行读取全部设备遥测（每设备独立串口/驱动实例，天然无共享冲突）。
    /// 返回：设备 SN → 遥测快照；读失败/Open 失败的设备值为 null 且被置离线（下轮自动重开）。
    /// 单台失败或超时不影响其他设备；墙钟时间由最慢一台决定，而非台数总和（规模适配，TASK-005）。
    /// </summary>
    IReadOnlyDictionary<string, WbaTelemetrySnapshot?> ReadAllTelemetry();
}

/// <summary>
/// WBA 设备管理器：每设备独立驱动实例（串口互不共享）。
/// 历史缺陷（已修复）：多设备曾共享单例 WbaDriver（仅一个串口字段），第二周期起各设备从
/// 最后一次 Open 的串口读数导致数据互串——见 docs/architecture/设备通讯与稳定性.md 缺口 A。
/// </summary>
public class WbaDeviceManager : IWbaDeviceManager
{
    private readonly Func<IWbaDriver> _driverFactory;
    private readonly ILogger<WbaDeviceManager> _logger;
    private readonly Dictionary<string, WbaDeviceContext> _devices = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public IReadOnlyDictionary<string, bool> ConnectionStates =>
        _devices.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.Connected, StringComparer.OrdinalIgnoreCase);

    public bool AnyConnected => _devices.Values.Any(v => v.Connected);

    public WbaDeviceManager(Func<IWbaDriver> driverFactory, ILogger<WbaDeviceManager> logger)
    {
        _driverFactory = driverFactory;
        _logger = logger;
    }

    public void ConfigureDevices(IEnumerable<WbaDeviceSettings> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        CloseAll();
        _devices.Clear();

        foreach (var device in devices.Where(d => d.Enabled))
        {
            if (string.IsNullOrWhiteSpace(device.DeviceSN) || string.IsNullOrWhiteSpace(device.ComPort))
                continue;

            if (_devices.ContainsKey(device.DeviceSN))
            {
                _logger.LogWarning("Duplicate WBA DeviceSN: {DeviceSN}", device.DeviceSN);
                continue;
            }

            _devices[device.DeviceSN] = new WbaDeviceContext
            {
                Settings = device,
                Driver = _driverFactory(),
                Connected = false
            };
        }

        _logger.LogInformation("Configured WBA devices: {Count}", _devices.Count);
    }

    public bool TryReadTelemetry(string deviceSn, out WbaTelemetrySnapshot? telemetry)
    {
        telemetry = null;
        if (!_devices.TryGetValue(deviceSn, out var ctx))
            return false;

        if (!ctx.Connected && !TryOpenAndInit(ctx))
            return false;

        telemetry = ctx.Driver.ReadTelemetry(deviceSn);
        if (telemetry == null)
        {
            // 读失败置离线：下周期自动重开串口（对齐 PdDriverManager 语义）
            ctx.Connected = false;
            return false;
        }

        return true;
    }

    public bool TryReconnect(string deviceSn)
    {
        if (!_devices.TryGetValue(deviceSn, out var ctx))
            return false;

        if (ctx.Connected)
            return true;

        return TryOpenAndInit(ctx);
    }

    /// <summary>
    /// 并行读取全部设备遥测。每设备独立串口 + 独立驱动实例（缺口 A 修复时确立的架构），
    /// 并行无共享冲突；单台失败隔离在各自的 try/catch 中。
    /// IO 绑定性质（每台 9 指令 × 200ms 串口等待），线程在等待期休眠，并行度设为设备数（上限 64）。
    /// </summary>
    public IReadOnlyDictionary<string, WbaTelemetrySnapshot?> ReadAllTelemetry()
    {
        var results = new ConcurrentDictionary<string, WbaTelemetrySnapshot?>(StringComparer.OrdinalIgnoreCase);
        if (_devices.Count == 0)
            return results;

        var sw = System.Diagnostics.Stopwatch.StartNew();

        Parallel.ForEach(
            _devices.Values,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Min(_devices.Count, 64) },
            ctx =>
            {
                try
                {
                    if (!ctx.Connected && !TryOpenAndInit(ctx))
                    {
                        results[ctx.Settings.DeviceSN] = null;
                        return;
                    }

                    var snapshot = ctx.Driver.ReadTelemetry(ctx.Settings.DeviceSN);
                    if (snapshot == null)
                        ctx.Connected = false; // 读失败置离线：下周期自动重开串口（对齐 PdDriverManager 语义）

                    results[ctx.Settings.DeviceSN] = snapshot;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "WBA parallel read failed for {DeviceSN} on {ComPort}",
                        ctx.Settings.DeviceSN, ctx.Settings.ComPort);
                    ctx.Connected = false;
                    results[ctx.Settings.DeviceSN] = null;
                }
            });

        sw.Stop();
        _logger.LogInformation(
            "WBA sweep (parallel): {Total} devices, {Succeeded} read OK, {ElapsedMs} ms wall time",
            _devices.Count, results.Count(kvp => kvp.Value != null), sw.ElapsedMilliseconds);

        return results;
    }

    public void CloseAll()
    {
        foreach (var ctx in _devices.Values)
        {
            try
            {
                ctx.Driver.Close();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error closing WBA for {DeviceSN}", ctx.Settings.DeviceSN);
            }

            ctx.Connected = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        CloseAll();

        foreach (var ctx in _devices.Values)
        {
            try
            {
                ctx.Driver.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error disposing WBA driver for {DeviceSN}", ctx.Settings.DeviceSN);
            }
        }

        _disposed = true;
        GC.SuppressFinalize(this);
    }

    private bool TryOpenAndInit(WbaDeviceContext ctx)
    {
        try
        {
            if (!ctx.Driver.Open(ctx.Settings.ComPort))
            {
                ctx.Connected = false;
                return false;
            }

            ctx.Connected = true;
            _logger.LogInformation("WBA initialized: {DeviceSN} on {ComPort}", ctx.Settings.DeviceSN, ctx.Settings.ComPort);
            return true;
        }
        catch (Exception ex)
        {
            ctx.Connected = false;
            _logger.LogWarning(ex, "WBA init failed for {DeviceSN}", ctx.Settings.DeviceSN);
            return false;
        }
    }

    private sealed class WbaDeviceContext
    {
        public required WbaDeviceSettings Settings { get; init; }
        public required IWbaDriver Driver { get; init; }
        public bool Connected { get; set; }
    }
}
