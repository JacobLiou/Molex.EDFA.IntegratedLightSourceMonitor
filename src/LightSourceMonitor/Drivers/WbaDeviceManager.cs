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
