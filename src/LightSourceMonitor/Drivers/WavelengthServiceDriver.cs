using System.Net.Sockets;
using System.Text;
using LightSourceMonitor.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LightSourceMonitor.Drivers;

/// <summary>
/// WM 波长服务 Socket 驱动。
/// 数据可信性契约：真实模式（IsSimulated=false）下**永不返回模拟数据**——未连接且重连失败、
/// 读失败、解析失败一律返回 null，由上层标记 IsValid=false（UI 显示"—"），防止断线期间假数据
/// 污染趋势与告警评估（设备通讯与稳定性.md 缺口 B）。
/// 断线自愈：检测到未连接时按 <see cref="ReconnectIntervalSeconds"/> 退避自动重连（缺口 C）。
/// </summary>
public class WavelengthServiceDriver : IWavelengthServiceDriver
{
    /// <summary>断线重连退避间隔：失败后该窗口内不再重试，避免每周期（5s）都对故障服务发起连接风暴。</summary>
    private const int ReconnectIntervalSeconds = 30;

    private readonly ILogger<WavelengthServiceDriver> _logger;
    private readonly WavelengthServiceSettings _settings;
    private TcpClient? _tcpClient;
    private NetworkStream? _networkStream;
    private bool _disposed;
    private readonly Random _random = new();
    private readonly object _lockObject = new();

    private string _lastHost = "";
    private int _lastPort;
    private DateTime _nextReconnectAttemptUtc = DateTime.MinValue;

    public bool IsConnected { get; private set; }

    public WavelengthServiceDriver(ILogger<WavelengthServiceDriver> logger, IOptions<WavelengthServiceSettings> options)
    {
        _logger = logger;
        _settings = options.Value;
    }

    public async Task<bool> ConnectAsync(string host, int port)
    {
        _lastHost = host;
        _lastPort = port;

        if (_settings.IsSimulated)
        {
            _logger.LogInformation("WavelengthServiceDriver in SIMULATED mode");
            IsConnected = true;
            return true;
        }

        try
        {
            lock (_lockObject)
            {
                _tcpClient = new TcpClient();
            }

            using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(_settings.GetEffectiveTimeoutMs())))
            {
                try
                {
                    await _tcpClient.ConnectAsync(host, port, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    _tcpClient?.Dispose();
                    _tcpClient = null;
                    _logger.LogError("Connection timeout to {Host}:{Port}", host, port);
                    return false;
                }
            }

            lock (_lockObject)
            {
                _networkStream = _tcpClient?.GetStream();
            }

            IsConnected = true;
            _logger.LogInformation("Connected to WavelengthService at {Host}:{Port}", host, port);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to connect to WavelengthService");
            IsConnected = false;
            return false;
        }
    }

    public async Task<(double Wavelength, double Power)?> GetWavelengthAsync(string deviceId, int channelIndex)
    {
        // 显式模拟模式（IsSimulated=true）仍返回模拟数据——驱动双模式红线；
        // 真实模式的任何失败路径都不允许走到这里（见类注释数据可信性契约）。
        if (_settings.IsSimulated)
            return GenerateSimulatedData();

        if (!IsConnected || _networkStream == null)
        {
            if (!await TryReconnectAsync())
                return null;
        }

        try
        {
            // Build request: format: "QUERY {deviceId} {channelIndex}\n"
            var request = $"QUERY {deviceId} {channelIndex}\n";
            var requestBytes = Encoding.UTF8.GetBytes(request);

            lock (_lockObject)
            {
                _networkStream?.Write(requestBytes, 0, requestBytes.Length);
                _networkStream?.Flush();
            }

            var buffer = new byte[256];
            using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(_settings.GetEffectiveTimeoutMs())))
            {
                var bytesRead = await _networkStream!.ReadAsync(buffer, 0, buffer.Length, cts.Token);
                if (bytesRead <= 0)
                {
                    // 对端关闭连接（FIN）——不是超时，连接已不可用
                    _logger.LogWarning("WavelengthService closed the connection (0 bytes read)");
                    MarkDisconnected();
                    return null;
                }

                var response = Encoding.UTF8.GetString(buffer, 0, bytesRead).Trim();

                if (ParseResponse(response, out var wavelength, out var power))
                    return (wavelength, power);

                _logger.LogWarning("Failed to parse WavelengthService response: {Response}", response);
                return null;
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Read timeout from WavelengthService (device {Device} channel {Channel})", deviceId, channelIndex);
            // 读超时按断线处理（保守）：下轮调用触发退避重连，重连成本低、误判代价小
            MarkDisconnected();
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error querying WavelengthService (device {Device} channel {Channel})", deviceId, channelIndex);
            MarkDisconnected();
            return null;
        }
    }

    public Task<bool> DisconnectAsync()
    {
        try
        {
            lock (_lockObject)
            {
                _networkStream?.Dispose();
                _networkStream = null;
                _tcpClient?.Dispose();
                _tcpClient = null;
            }

            IsConnected = false;
            _logger.LogInformation("Disconnected from WavelengthService");
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error during disconnect");
            return Task.FromResult(false);
        }
    }

    /// <summary>断线自愈：按退避窗口重连（优先最近一次 ConnectAsync 的端点，回退到配置 Host/Port）。</summary>
    private async Task<bool> TryReconnectAsync()
    {
        if (DateTime.UtcNow < _nextReconnectAttemptUtc)
            return false;

        // 先占住退避窗口再尝试：失败后 30s 内不再重试，成功则窗口无意义
        _nextReconnectAttemptUtc = DateTime.UtcNow.AddSeconds(ReconnectIntervalSeconds);

        var host = !string.IsNullOrWhiteSpace(_lastHost) && _lastPort > 0 ? _lastHost : _settings.Host;
        var port = _lastPort > 0 ? _lastPort : _settings.Port;

        _logger.LogWarning(
            "WavelengthService disconnected; attempting reconnect to {Host}:{Port} (retry interval {Interval}s)",
            host, port, ReconnectIntervalSeconds);

        MarkDisconnected();
        return await ConnectAsync(host, port);
    }

    /// <summary>置离线并清理连接句柄（读写失败/对端关闭后调用；连接已被采集循环串行使用，无并发读写竞态）。</summary>
    private void MarkDisconnected()
    {
        lock (_lockObject)
        {
            IsConnected = false;
            try { _networkStream?.Dispose(); } catch { }
            try { _tcpClient?.Dispose(); } catch { }
            _networkStream = null;
            _tcpClient = null;
        }
    }

    private (double wavelength, double power) GenerateSimulatedData()
    {
        lock (_lockObject)
        {
            var wavelength = _settings.SimulatedWavelengthMin +
                (_settings.SimulatedWavelengthMax - _settings.SimulatedWavelengthMin) * _random.NextDouble();
            var power = _settings.SimulatedPowerMin +
                (_settings.SimulatedPowerMax - _settings.SimulatedPowerMin) * _random.NextDouble();

            return (wavelength, power);
        }
    }

    private bool ParseResponse(string response, out double wavelength, out double power)
    {
        wavelength = 0;
        power = 0;

        try
        {
            var parts = response.Split(' ');
            foreach (var part in parts)
            {
                if (part.StartsWith("wavelength=") && double.TryParse(part.Substring(11), out var wl))
                {
                    wavelength = wl;
                }
                else if (part.StartsWith("power=") && double.TryParse(part.Substring(6), out var pw))
                {
                    power = pw;
                }
            }

            return wavelength > 0;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error parsing response");
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;

        try
        {
            DisconnectAsync().Wait(TimeSpan.FromSeconds(2));
        }
        catch { }

        _disposed = true;
        GC.SuppressFinalize(this);
    }
}
