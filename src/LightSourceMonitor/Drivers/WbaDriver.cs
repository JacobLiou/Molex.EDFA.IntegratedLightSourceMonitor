using System.IO.Ports;
using LightSourceMonitor.Models;
using Microsoft.Extensions.Logging;

namespace LightSourceMonitor.Drivers;

/// <summary>
/// WBA (Bridgewater环保监测) 串口驱动
/// 采集温度(4路)、电压(4路)、气压(1路) 共9个参数
/// </summary>
public class WbaDriver : IWbaDriver
{
    private readonly ILogger<WbaDriver> _logger;
    private SerialPort? _port;
    private bool _disposed;
    private readonly object _lockObject = new();

    public bool IsOpen => _port?.IsOpen ?? false;

    public WbaDriver(ILogger<WbaDriver> logger)
    {
        _logger = logger;
    }

    public bool Open(string comPort)
    {
        if (string.IsNullOrWhiteSpace(comPort))
        {
            _logger.LogWarning("WBA COM port not configured");
            return false;
        }

        try
        {
            lock (_lockObject)
            {
                if (_port?.IsOpen == true)
                    Close();

                _port = new SerialPort(comPort, 115200, Parity.None, 8, StopBits.One)
                {
                    ReadTimeout = 3000,
                    WriteTimeout = 3000
                };
                _port.Open();
                _logger.LogInformation("WBA port opened: {Port}", comPort);
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open WBA port: {Port}", comPort);
            _port?.Dispose();
            _port = null;
            return false;
        }
    }

    /// <summary>
    /// 轻量探测指定串口是否挂接 WBA：发送单条只读温度指令并校验 DD 帧结构（即开即关，不占用）。
    /// 用于设备接入向导的 COM 口自动识别。
    /// </summary>
    public bool Probe(string comPort, int readDelayMs = 300)
    {
        try
        {
            using var port = new SerialPort(comPort, 115200, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 800,
                WriteTimeout = 800
            };
            port.Open();
            port.DiscardInBuffer();

            // Case 温度指令（与 ReadTemperatures 同源，只读）
            var bytes = WbaFrame.HexStringToBytes("dd 01 01 05 02 96 03 00 93 dd 02");
            port.Write(bytes, 0, bytes.Length);
            System.Threading.Thread.Sleep(readDelayMs);

            int available = port.BytesToRead;
            if (available <= 0)
                return false;

            var buffer = new byte[available];
            port.Read(buffer, 0, available);
            var response = WbaFrame.BytesToHexString(buffer);

            // WBA 响应特征：DD01 帧头 + DD02 帧尾 + 足够承载 [8:10]状态与[10:14]数值
            return response.Length >= 14
                && response.StartsWith("DD01", StringComparison.OrdinalIgnoreCase)
                && response.EndsWith("DD02", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "WBA probe failed on {Port}", comPort);
            return false;
        }
    }

    public WbaTelemetrySnapshot? ReadTelemetry(string deviceSn)
    {
        if (!IsOpen || _port == null)
        {
            _logger.LogWarning("WBA port not open");
            return null;
        }

        try
        {
            lock (_lockObject)
            {
                var temps = ReadTemperatures();
                if (temps == null)
                    return null;

                var voltages = ReadVoltages();
                if (voltages == null)
                    return null;

                var pressure = ReadPressure();
                if (pressure == null)
                    return null;

                var (caseTemp, switchTemp, boardTemp, lidTemp) = temps.Value;
                var (vol1, vol2, vol3, vol4) = voltages.Value;

                return new WbaTelemetrySnapshot
                {
                    DeviceSN = deviceSn,
                    Timestamp = DateTime.Now,
                    Temperatures = [caseTemp, switchTemp, boardTemp, lidTemp],
                    Voltages = [vol1, vol2, vol3, vol4],
                    AtmospherePressure = pressure.Value
                };
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read WBA telemetry from {Port}", _port?.PortName);
            return null;
        }
    }

    private (double caseTemp, double switchTemp, double boardTemp, double lidTemp)? ReadTemperatures()
    {
        // 按顺序读：Case, Switch, Board, Lid
        var commands = new[]
        {
            "dd 01 01 05 02 96 03 00 93 dd 02",  // Case
            "dd 01 01 05 02 96 01 00 91 dd 02",  // Switch
            "dd 01 01 05 02 96 02 00 92 dd 02",  // Board
            "dd 01 01 05 02 96 04 00 94 dd 02"   // Lid
        };

        var temps = new double[4];
        for (int i = 0; i < 4; i++)
        {
            if (!SendCommand(commands[i], out var response))
            {
                _logger.LogWarning("Failed to read temperature[{Index}]", i);
                return null;
            }

            // 解析响应：[10:14] 位置的16进制有符号整数，乘以0.1
            if (!WbaFrame.TryParseValue(response, out var value))
            {
                _logger.LogWarning("Failed to parse temperature response[{Index}]: {Response}", i, response);
                return null;
            }

            temps[i] = value * 0.1;
        }

        return (temps[0], temps[1], temps[2], temps[3]);
    }

    private (double vol1, double vol2, double vol3, double vol4)? ReadVoltages()
    {
        var commands = new[]
        {
            "dd 01 01 05 02 97 01 00 90 dd 02",
            "dd 01 01 05 02 97 02 00 93 dd 02",
            "dd 01 01 05 02 97 03 00 92 dd 02",
            "dd 01 01 05 02 97 04 00 95 dd 02"
        };

        var vols = new double[4];
        for (int i = 0; i < 4; i++)
        {
            if (!SendCommand(commands[i], out var response))
            {
                _logger.LogWarning("Failed to read voltage[{Index}]", i);
                return null;
            }

            if (!WbaFrame.TryParseValue(response, out var value))
            {
                _logger.LogWarning("Failed to parse voltage response[{Index}]: {Response}", i, response);
                return null;
            }

            vols[i] = value * 0.01;
        }

        return (vols[0], vols[1], vols[2], vols[3]);
    }

    private double? ReadPressure()
    {
        if (!SendCommand("dd 01 01 05 02 98 01 00 9f dd 02", out var response))
        {
            _logger.LogWarning("Failed to read pressure");
            return null;
        }

        // 检查错误状态 [8:10]
        if (!WbaFrame.TryGetStatusOk(response, out var statusOk))
        {
            _logger.LogWarning("Invalid pressure response length: {Response}", response);
            return null;
        }

        if (!statusOk)
        {
            _logger.LogWarning("Pressure error status: {Status}", response.Substring(8, 2));
            return null;
        }

        if (!WbaFrame.TryParseValue(response, out var value))
        {
            _logger.LogWarning("Failed to parse pressure response: {Response}", response);
            return null;
        }

        return value * 0.01;
    }

    /// <summary>
    /// 读取模块信息（组码 0x06，2026-12-22 厂商给定）：vendor;PN;SN;FW;HW。
    /// 响应为 ASCII 长报文，需等待 1s（厂商参考实现同值）。只读指令，不触碰只读红线。
    /// </summary>
    public WbaModuleInfo? ReadModuleInfo()
    {
        if (!IsOpen || _port == null)
        {
            _logger.LogWarning("WBA port not open for module info");
            return null;
        }

        lock (_lockObject)
        {
            if (!SendCommand(WbaModuleInfoCommand, out var response, readDelayMs: 1000))
            {
                _logger.LogWarning("No response for WBA module info");
                return null;
            }

            if (!WbaFrame.TryGetStatusOk(response, out var ok) || !ok)
            {
                _logger.LogWarning("WBA module info error status: {Response}", response);
                return null;
            }

            if (!WbaFrame.TryParseModuleInfo(response, out var info) || info == null)
            {
                _logger.LogWarning("Failed to parse WBA module info: {Response}", response);
                return null;
            }

            _logger.LogInformation(
                "WBA module info: vendor={Vendor}, PN={PN}, SN={SN}, FW={FW}, HW={HW}",
                info.Vendor, info.PartNumber, info.SerialNumber, info.FirmwareVersion, info.HardwareVersion);
            return info;
        }
    }

    private const string WbaModuleInfoCommand = "dd 01 01 05 02 06 01 00 01 dd 02";

    private bool SendCommand(string hexCommand, out string response, int readDelayMs = 200)
    {
        response = "";

        if (!IsOpen || _port == null)
            return false;

        try
        {
            var bytes = WbaFrame.HexStringToBytes(hexCommand);
            _port.Write(bytes, 0, bytes.Length);

            System.Threading.Thread.Sleep(readDelayMs);

            int available = _port.BytesToRead;
            if (available <= 0)
            {
                _logger.LogWarning("No data received from WBA");
                return false;
            }

            byte[] buffer = new byte[available];
            _port.Read(buffer, 0, available);
            response = WbaFrame.BytesToHexString(buffer);

            return true;
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("WBA command timeout");
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "WBA command error");
            return false;
        }
    }

    public void Close()
    {
        try
        {
            lock (_lockObject)
            {
                _port?.Close();
                _port?.Dispose();
                _port = null;
            }
            _logger.LogInformation("WBA port closed");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error closing WBA port");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Close();
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    ~WbaDriver() => Dispose();
}
