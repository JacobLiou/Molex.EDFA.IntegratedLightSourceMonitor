using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Text.Encodings.Web;
using System.Text.Json;
using LightSourceMonitor.Drivers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Acquisition;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LightSourceMonitor.Services.Diagnostics;

/// <summary>
/// 设备诊断服务：自建驱动实例（new，不走 DI 采集单例）逐设备探测，与采集循环解耦。
/// 通过 IServiceProvider 惰性解析采集服务做 Stop/Start 互斥；带病配置（如占位符未替换导致
/// ChannelCatalog 拒绝构造）下解析失败时降级为无互斥运行——诊断的职责正是报告这类问题。
/// </summary>
public class DeviceDiagnosticsService : IDeviceDiagnosticsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly IServiceProvider _services;
    private readonly DriverSettings _driverSettings;
    private readonly WavelengthServiceSettings _wmServiceSettings;
    private readonly IOptions<WavelengthServiceSettings> _wmServiceOptions;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<DeviceDiagnosticsService> _logger;

    public DeviceDiagnosticsService(
        IServiceProvider services,
        IOptions<DriverSettings> driverOptions,
        IOptions<WavelengthServiceSettings> wmServiceOptions,
        ILoggerFactory loggerFactory,
        ILogger<DeviceDiagnosticsService> logger)
    {
        _services = services;
        _driverSettings = driverOptions.Value;
        _wmServiceSettings = wmServiceOptions.Value;
        _wmServiceOptions = wmServiceOptions;
        _loggerFactory = loggerFactory;
        _logger = logger;
    }

    public async Task<DiagnosticsReport> RunDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        var report = new DiagnosticsReport { StartedAt = DateTime.Now };
        var totalSw = Stopwatch.StartNew();

        var isHardware = string.Equals(_driverSettings.Mode, "Hardware", StringComparison.OrdinalIgnoreCase);

        // ── 1. 环境扫描（只枚举，不打开设备）────────────────────────────
        var usbPd = TryScan(() => PdArrayDriver.EnumerateDevices(), "PD USB 枚举");
        var comPorts = TryScan(() => SerialPort.GetPortNames()
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList(), "COM 口枚举");

        report.Results.Add(usbPd == null
            ? Warn("环境", "USB 总线", "枚举", "PD USB 枚举失败（libusbK.dll 缺失或加载异常），PD 探测不可用")
            : Result("环境", "USB 总线", DiagnosticLevel.Pass, "枚举",
                usbPd.Count == 0
                    ? "未发现 PD 阵列 (VID 05A6 / PID 49A5)"
                    : $"发现 {usbPd.Count} 个 PD 阵列：{string.Join(" | ", usbPd)}"));

        report.Results.Add(comPorts == null
            ? Warn("环境", "串口", "枚举", "COM 口枚举失败（请检查系统串口驱动）")
            : Result("环境", "串口", DiagnosticLevel.Pass, "枚举",
                comPorts.Count == 0 ? "系统无可用 COM 口" : $"{comPorts.Count} 个：{string.Join(", ", comPorts)}"));

        var usbList = usbPd ?? new List<string>();
        var comList = comPorts ?? new List<string>();

        // ── 2. 配置预检（配置校验 + 环境交叉检查）───────────────────────
        RunConfigPreflight(report, isHardware, usbList, comList);

        // ── 3. 设备互斥：诊断期间暂停采集，结束后恢复 ─────────────────────
        // 惰性解析并容错：带病配置下采集服务图可能拒绝构造（ChannelCatalog fail-fast），
        // 此时采集必然未运行，降级为无互斥诊断——配置问题会出现在下方预检结果中。
        IAcquisitionService? acquisition = null;
        try
        {
            acquisition = _services.GetService<IAcquisitionService>();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Acquisition service unavailable (invalid config?); running diagnostics without acquisition mutex");
        }

        var wasRunning = acquisition?.IsRunning == true;
        if (wasRunning)
        {
            await acquisition!.StopAsync(cancellationToken);
            report.AcquisitionWasPaused = true;
            report.Results.Add(Result("互斥", "采集服务", DiagnosticLevel.Pass, "预检", "采集已临时暂停，诊断结束后自动恢复"));
        }

        try
        {
            // ── 4. PD 阵列逐设备探测（自建实例，不与采集共享句柄）──────────
            if (isHardware)
            {
                foreach (var device in _driverSettings.GetEffectiveDevices())
                    report.Results.Add(DiagnosePdDevice(device));
            }
            else
            {
                report.Results.Add(Result("PD", "(全部)", DiagnosticLevel.Skipped, "探测",
                    "Simulated 模式：PD 配置为模拟占位（SIM-*），跳过真机探测。真实联调请将 Driver.Mode 切换为 Hardware"));
            }

            // ── 5. WBA 逐设备探测（串口直连，与运行模式无关）──────────────
            foreach (var device in _driverSettings.GetEffectiveWbaDevices())
                report.Results.Add(DiagnoseWbaDevice(device));

            // ── 6. 波长服务探测 ──────────────────────────────────────────
            report.Results.Add(await DiagnoseWavelengthServiceAsync());

            // ── 7. WM (UDL COM)：默认跳过，仅做配置文件存在性检查 ─────────
            report.Results.Add(CheckWmComEngine());
        }
        finally
        {
            if (wasRunning)
            {
                await acquisition!.StartAsync(cancellationToken);
                report.Results.Add(Result("互斥", "采集服务", DiagnosticLevel.Pass, "恢复", "采集已恢复运行"));
            }
        }

        totalSw.Stop();
        report.TotalElapsedMs = totalSw.Elapsed.TotalMilliseconds;
        _logger.LogInformation("Device diagnostics completed: {Summary}", report.SummaryText);
        return report;
    }

    public Task<List<DiscoveredDevice>> DiscoverDevicesAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var devices = new List<DiscoveredDevice>();

            // PD USB：枚举 + 短暂打开读 MFG 通道数（即开即关，不长期占用）
            foreach (var instance in PdArrayDriver.EnumerateDevices())
            {
                int? channelCount = null;
                try
                {
                    using var driver = new PdArrayDriver(_loggerFactory.CreateLogger<PdArrayDriver>());
                    if (driver.Open(instance) && driver.Initialize())
                        channelCount = driver.PdChannelCount;
                }
                catch
                {
                    // 通道数探测失败不影响发现结果
                }

                devices.Add(new DiscoveredDevice
                {
                    Kind = DiscoveredDeviceKind.PdUsb,
                    Key = instance,
                    Description = channelCount is int n
                        ? $"PD 阵列（探测到 {n} 通道）"
                        : "PD 阵列（通道数未能读取，模板按 8 通道生成）",
                    UsbInstanceId = instance,
                    PdChannelCount = channelCount
                });
            }

            // COM 口：WBA 识别（单条只读温度指令 + DD 帧校验，即开即关）
            using (var wba = new WbaDriver(_loggerFactory.CreateLogger<WbaDriver>()))
            {
                foreach (var port in SerialPort.GetPortNames().OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    bool isWba;
                    try
                    {
                        isWba = wba.Probe(port);
                    }
                    catch
                    {
                        isWba = false;
                    }

                    devices.Add(new DiscoveredDevice
                    {
                        Kind = DiscoveredDeviceKind.ComPort,
                        Key = port,
                        Description = isWba ? "已识别为 WBA（响应 DD 帧）" : "无 WBA 响应（其他串口设备）",
                        IsWba = isWba,
                        IsSelected = isWba
                    });
                }
            }

            return devices;
        }, cancellationToken);
    }

    public string BuildDriverConfigSnippet(IEnumerable<DiscoveredDevice> selectedDevices)
    {
        var selected = (selectedDevices ?? Enumerable.Empty<DiscoveredDevice>()).ToList();
        var pdDevices = selected
            .Where(d => d.Kind == DiscoveredDeviceKind.PdUsb && !string.IsNullOrWhiteSpace(d.UsbInstanceId))
            .ToList();
        var wbaPorts = selected
            .Where(d => d.Kind == DiscoveredDeviceKind.ComPort && d.IsWba)
            .Select(d => d.Key)
            .ToList();

        if (pdDevices.Count == 0 && wbaPorts.Count == 0)
            return string.Empty;

        var driver = new DriverSettings
        {
            Mode = "Hardware",
            PdOpenArgument = "REAL",
            WmConfigXmlPath = _driverSettings.WmConfigXmlPath,
            Devices = pdDevices.Select((d, i) => new PdDeviceSettings
            {
                DeviceSN = $"PD-{i + 1:000}",
                UsbAddress = d.UsbInstanceId,
                WmConfigXmlPath = "",
                Enabled = true,
                Channels = BuildDefaultChannels(d.PdChannelCount ?? 8)
            }).ToList(),
            WbaDevices = wbaPorts.Select((p, i) => new WbaDeviceSettings
            {
                DeviceSN = $"WBA-{i + 1:000}",
                ComPort = p,
                Enabled = true
            }).ToList()
        };

        return JsonSerializer.Serialize(driver, JsonOptions);
    }

    public bool TryApplyDriverConfig(string driverConfigJson, out string error)
    {
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(driverConfigJson))
        {
            error = "配置内容为空，请先扫描并生成接入配置";
            return false;
        }

        DriverSettings driver;
        try
        {
            driver = JsonSerializer.Deserialize<DriverSettings>(driverConfigJson, JsonOptions) ?? new DriverSettings();
        }
        catch (JsonException ex)
        {
            error = "JSON 解析失败: " + ex.Message;
            return false;
        }

        var validation = driver.ValidateConfiguration();
        if (!validation.IsValid)
        {
            error = "配置校验未通过：" + string.Join("；", validation.Errors);
            return false;
        }

        try
        {
            // 专用文件整体覆盖（config/DriverConfig.json），不写入 appsettings：
            // .NET 配置层按键合并会把 appsettings.json 的 Driver 数组残留混入（数组按下标合并），专用文件则无此污染
            var path = GetGeneratedConfigPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, driverConfigJson);
            _logger.LogInformation("Wizard driver config applied to {Path}", path);
            return true;
        }
        catch (Exception ex)
        {
            error = "写入失败: " + ex.Message;
            return false;
        }
    }

    public bool HasGeneratedConfig() => File.Exists(GetGeneratedConfigPath());

    public bool TryRemoveGeneratedConfig(out string message)
    {
        var path = GetGeneratedConfigPath();
        if (!File.Exists(path))
        {
            message = "未发现向导生成的配置（config/DriverConfig.json）";
            return false;
        }

        File.Delete(path);
        message = "已删除 config/DriverConfig.json，重启后恢复 appsettings.json 原配置";
        _logger.LogInformation("Wizard driver config removed: {Path}", path);
        return true;
    }

    private static string GetGeneratedConfigPath() =>
        Path.Combine(AppContext.BaseDirectory, "config", "DriverConfig.json");

    private static List<PdChannelSettings> BuildDefaultChannels(int count)
    {
        if (count < 1) count = 1;
        if (count > 33) count = 33;

        // 通道模板：1310nm / -12~-8 dBm / Δ0.15 全启用 — 接入后按机柜实际修改
        return Enumerable.Range(0, count).Select(i => new PdChannelSettings
        {
            ChannelIndex = i,
            ChannelName = $"CH{i + 1:00}",
            SpecWavelength = 1310.0,
            SpecPowerMin = -12.0,
            SpecPowerMax = -8.0,
            AlarmDelta = 0.15,
            IsEnabled = true
        }).ToList();
    }

    // ── 逐设备探测 ────────────────────────────────────────────────────

    private DeviceDiagnosticResult DiagnosePdDevice(PdDeviceSettings device)
    {
        var sw = Stopwatch.StartNew();
        using var driver = new PdArrayDriver(_loggerFactory.CreateLogger<PdArrayDriver>());
        try
        {
            if (!driver.Open(device.UsbAddress))
                return Fail("PD", device.DeviceSN, "打开", $"Open({device.UsbAddress}) 失败：未枚举到匹配设备或被其他进程占用");

            if (!driver.Initialize())
                return Fail("PD", device.DeviceSN, "初始化", "MFG 信息读取 (0xFF01) 失败（详见日志）");

            var powers = driver.GetActualPower();
            if (powers is not { Length: > 0 })
                return Fail("PD", device.DeviceSN, "读取", "功率快照 (0xFF0A) 读取失败（详见日志）");

            return new DeviceDiagnosticResult
            {
                Category = "PD",
                DeviceKey = device.DeviceSN,
                Level = DiagnosticLevel.Pass,
                Stage = "读取",
                Elapsed = sw.Elapsed,
                Details = $"读取成功：{powers.Length} 通道，CH1={powers[0]:F2} dBm，CH{powers.Length}={powers[^1]:F2} dBm（MFG 信息见日志）"
            };
        }
        catch (Exception ex)
        {
            return Fail("PD", device.DeviceSN, "异常", ex.Message);
        }
    }

    private DeviceDiagnosticResult DiagnoseWbaDevice(WbaDeviceSettings device)
    {
        var sw = Stopwatch.StartNew();
        using var driver = new WbaDriver(_loggerFactory.CreateLogger<WbaDriver>());
        try
        {
            if (!driver.Open(device.ComPort))
                return Fail("WBA", device.DeviceSN, "打开", $"打开 {device.ComPort} 失败：端口不存在或被占用");

            var telemetry = driver.ReadTelemetry(device.DeviceSN);
            if (telemetry == null)
                return Fail("WBA", device.DeviceSN, "读取", $"读取 {device.ComPort} 遥测失败（帧无响应或校验失败，详见日志）");

            return new DeviceDiagnosticResult
            {
                Category = "WBA",
                DeviceKey = $"{device.DeviceSN} ({device.ComPort})",
                Level = DiagnosticLevel.Pass,
                Stage = "读取",
                Elapsed = sw.Elapsed,
                Details = $"温度[{string.Join("/", telemetry.Temperatures.Select(v => v.ToString("F1")))}]°C " +
                          $"电压[{string.Join("/", telemetry.Voltages.Select(v => v.ToString("F2")))}]V " +
                          $"气压 {telemetry.AtmospherePressure:F1}"
            };
        }
        catch (Exception ex)
        {
            return Fail("WBA", device.DeviceSN, "异常", ex.Message);
        }
    }

    private async Task<DeviceDiagnosticResult> DiagnoseWavelengthServiceAsync()
    {
        var sw = Stopwatch.StartNew();
        var mode = string.IsNullOrWhiteSpace(_wmServiceSettings.Mode) ? "Socket" : _wmServiceSettings.Mode;

        if (string.Equals(mode, "SimulatedCom", StringComparison.OrdinalIgnoreCase) || _wmServiceSettings.IsSimulated)
            return Result("波长服务", mode, DiagnosticLevel.Skipped, "探测",
                "波长服务为模拟配置（SimulatedCom / IsSimulated），跳过真机探测");

        var endpoint = $"{_wmServiceSettings.Host}:{_wmServiceSettings.Port}";
        if (string.IsNullOrWhiteSpace(_wmServiceSettings.Host) || _wmServiceSettings.Port <= 0)
            return Fail("波长服务", endpoint, "配置", "Host/Port 未配置，无法连接波长服务");

        using var driver = new WavelengthServiceDriver(_loggerFactory.CreateLogger<WavelengthServiceDriver>(), _wmServiceOptions);
        try
        {
            if (!await driver.ConnectAsync(_wmServiceSettings.Host, _wmServiceSettings.Port))
                return Fail("波长服务", endpoint, "连接", "Socket 连接失败（服务未启动或网络不通）");

            var deviceId = string.IsNullOrWhiteSpace(_wmServiceSettings.QueryDeviceId)
                ? _driverSettings.GetEffectiveDevices().FirstOrDefault()?.DeviceSN ?? ""
                : _wmServiceSettings.QueryDeviceId;

            var result = await driver.GetWavelengthAsync(deviceId, 0);
            return result is { Wavelength: > 0 }
                ? new DeviceDiagnosticResult
                {
                    Category = "波长服务",
                    DeviceKey = endpoint,
                    Level = DiagnosticLevel.Pass,
                    Stage = "读取",
                    Elapsed = sw.Elapsed,
                    Details = $"CH0 读取成功：{result.Value.Wavelength:F4} nm / {result.Value.Power:F2} dBm（查询设备 {deviceId}）"
                }
                : new DeviceDiagnosticResult
                {
                    Category = "波长服务",
                    DeviceKey = endpoint,
                    Level = DiagnosticLevel.Warn,
                    Stage = "读取",
                    Elapsed = sw.Elapsed,
                    Details = $"已连接但未读到有效波长（查询设备 {deviceId}，详见日志）"
                };
        }
        catch (Exception ex)
        {
            return Fail("波长服务", endpoint, "异常", ex.Message);
        }
    }

    private DeviceDiagnosticResult CheckWmComEngine()
    {
        var sw = Stopwatch.StartNew();
        var path = _driverSettings.WmConfigXmlPath ?? string.Empty;

        // UDL 环境：公司 UDL 安装包部署于每台工控机固定目录 C:\Public-T\Software\UDL（COM 由安装包注册）。
        // ProgID 解析是纯注册表查询，不创建引擎、不干扰采集。
        var udlRegistered = false;
        try { udlRegistered = Type.GetTypeFromProgID("UDL2_Server.UDL2_Engine") != null; }
        catch { udlRegistered = false; }
        var udlDirExists = Directory.Exists(@"C:\Public-T\Software\UDL");

        var udlText = udlRegistered
            ? "UDL COM 已注册（ProgID 解析成功）"
            : $"UDL COM 未注册——检查公司 UDL 安装包（C:\\Public-T\\Software\\UDL 目录{(udlDirExists ? "存在" : "不存在")}）";

        if (string.IsNullOrWhiteSpace(path))
            return new DeviceDiagnosticResult
            {
                Category = "波长计COM",
                DeviceKey = "UDL 引擎",
                Level = DiagnosticLevel.Skipped,
                Stage = "探测",
                Elapsed = sw.Elapsed,
                Details = $"{udlText}；未配置 WmConfigXmlPath"
            };

        var exists = File.Exists(path) || File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path));
        return new DeviceDiagnosticResult
        {
            Category = "波长计COM",
            DeviceKey = "UDL 引擎",
            Level = !udlRegistered || !exists ? DiagnosticLevel.Warn : DiagnosticLevel.Skipped,
            Stage = "探测",
            Elapsed = sw.Elapsed,
            Details = $"{udlText}；WmConfigXmlPath {(exists ? $"存在（{path}）" : $"指向的文件不存在：{path}")}。UDL 引擎探测默认跳过，避免干扰正式采集"
        };
    }

    // ── 配置预检 ──────────────────────────────────────────────────────

    private void RunConfigPreflight(DiagnosticsReport report, bool isHardware, List<string> usbPd, List<string> comPorts)
    {
        var validation = _driverSettings.ValidateConfiguration();
        foreach (var error in validation.Errors)
        {
            report.ConfigIssues.Add(error);
            report.Results.Add(Fail("配置", "Driver", "预检", error));
        }

        foreach (var warning in validation.Warnings)
        {
            report.ConfigIssues.Add(warning);
            report.Results.Add(Warn("配置", "Driver", "预检", warning));
        }

        if (isHardware)
        {
            foreach (var device in _driverSettings.GetEffectiveDevices())
            {
                // PdArrayDriver.Open 按子串双向匹配 InstanceID，预检沿用同一规则
                var matched = usbPd.Any(usb =>
                    usb.Contains(device.UsbAddress, StringComparison.OrdinalIgnoreCase) ||
                    device.UsbAddress.Contains(usb, StringComparison.OrdinalIgnoreCase));
                if (!matched)
                    report.Results.Add(Warn("配置", device.DeviceSN, "预检",
                        $"UsbAddress 未在 USB 枚举中匹配到：{device.UsbAddress}（设备未上电 / 未插入 / 地址已过期）"));
            }
        }

        foreach (var wba in _driverSettings.GetEffectiveWbaDevices())
        {
            if (!comPorts.Contains(wba.ComPort, StringComparer.OrdinalIgnoreCase))
                report.Results.Add(Warn("配置", wba.DeviceSN, "预检",
                    $"配置的 {wba.ComPort} 不在当前系统 COM 口列表中（设备未上电或串口驱动未装）"));
        }

        var wmValidation = _wmServiceSettings.ValidateConfiguration();
        foreach (var error in wmValidation.Errors)
            report.Results.Add(Fail("配置", "WavelengthService", "预检", error));
        foreach (var warning in wmValidation.Warnings)
            report.Results.Add(Warn("配置", "WavelengthService", "预检", warning));
    }

    // ── 辅助 ──────────────────────────────────────────────────────────

    private List<string>? TryScan(Func<List<string>> scan, string what)
    {
        try
        {
            return scan();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Diagnostics scan failed: {What}", what);
            return null;
        }
    }

    private static DeviceDiagnosticResult Result(string category, string key, DiagnosticLevel level, string stage, string details) =>
        new() { Category = category, DeviceKey = key, Level = level, Stage = stage, Details = details };

    private static DeviceDiagnosticResult Warn(string category, string key, string stage, string details) =>
        Result(category, key, DiagnosticLevel.Warn, stage, details);

    private static DeviceDiagnosticResult Fail(string category, string key, string stage, string details) =>
        Result(category, key, DiagnosticLevel.Fail, stage, details);
}
