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
using L10n = LightSourceMonitor.Services.Localization.L10n;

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
            ? Warn(L10n.Get("Diag.Cat.Env"), L10n.Get("Diag.UsbBusKey"), L10n.Get("Diag.Stage.Enum"), L10n.Get("Diag.UsbEnumFailed"))
            : Result(L10n.Get("Diag.Cat.Env"), L10n.Get("Diag.UsbBusKey"), DiagnosticLevel.Pass, L10n.Get("Diag.Stage.Enum"),
                usbPd.Count == 0
                    ? L10n.Get("Diag.NoPdArrays")
                    : L10n.GetFormat("Diag.FoundPdArrays", usbPd.Count, string.Join(" | ", usbPd))));

        report.Results.Add(comPorts == null
            ? Warn(L10n.Get("Diag.Cat.Env"), L10n.Get("Diag.SerialKey"), L10n.Get("Diag.Stage.Enum"), L10n.Get("Diag.ComEnumFailed"))
            : Result(L10n.Get("Diag.Cat.Env"), L10n.Get("Diag.SerialKey"), DiagnosticLevel.Pass, L10n.Get("Diag.Stage.Enum"),
                comPorts.Count == 0 ? L10n.Get("Diag.NoComPorts") : L10n.GetFormat("Diag.ComPortCount", comPorts.Count, string.Join(", ", comPorts))));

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
            report.Results.Add(Result(L10n.Get("Diag.Cat.Mutex"), L10n.Get("Diag.Cat.Pd"), DiagnosticLevel.Pass, L10n.Get("Diag.Stage.Preflight"), L10n.Get("Diag.AcqPaused")));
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
                report.Results.Add(Result(L10n.Get("Diag.Cat.Pd"), L10n.Get("Diag.AllDevicesKey"), DiagnosticLevel.Skipped, L10n.Get("Diag.Stage.Probe"),
                    L10n.Get("Diag.SimulatedSkipped")));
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
                report.Results.Add(Result(L10n.Get("Diag.Cat.Mutex"), L10n.Get("Diag.Cat.Pd"), DiagnosticLevel.Pass, L10n.Get("Diag.Stage.Resume"), L10n.Get("Diag.AcqResumed")));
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

            // PD USB：枚举（带描述符身份）+ 短暂打开读 MFG 通道数（即开即关，不长期占用）
            foreach (var identity in PdArrayDriver.EnumerateIdentities())
            {
                var instance = identity.InstanceId;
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
                        ? (string.IsNullOrWhiteSpace(identity.SerialNumber)
                            ? L10n.GetFormat("Diag.PdDiscoveredWithChannels", n)
                            : L10n.GetFormat("Diag.PdDiscoveredWithIdentity", n, identity.SerialNumber))
                        : L10n.Get("Diag.PdDiscoveredNoChannels"),
                    UsbInstanceId = instance,
                    PdUsbIdentity = identity,
                    PdChannelCount = channelCount
                });
            }

            // COM 口：WBA 识别（单条只读温度指令 + DD 帧校验，即开即关）+ 模块信息读取（身份锚点）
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

                    WbaModuleInfo? moduleInfo = null;
                    if (isWba)
                    {
                        // 识别成功后同口短连读一次模块信息（SN/PN/FW/HW），失败不阻断发现
                        try
                        {
                            if (wba.Open(port))
                            {
                                moduleInfo = wba.ReadModuleInfo();
                                wba.Close();
                            }
                        }
                        catch
                        {
                            // 模块信息读取失败不影响 WBA 识别
                        }
                    }

                    var description = isWba
                        ? (moduleInfo != null
                            ? L10n.GetFormat("Diag.IsWbaWithInfo",
                                moduleInfo.Vendor, moduleInfo.SerialNumber, moduleInfo.FirmwareVersion)
                            : L10n.Get("Diag.IsWba"))
                        : L10n.Get("Diag.NotWba");

                    devices.Add(new DiscoveredDevice
                    {
                        Kind = DiscoveredDeviceKind.ComPort,
                        Key = port,
                        Description = description,
                        IsWba = isWba,
                        IsSelected = isWba,
                        WbaModuleInfo = moduleInfo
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
        var wbaDevices = selected
            .Where(d => d.Kind == DiscoveredDeviceKind.ComPort && d.IsWba)
            .ToList();

        if (pdDevices.Count == 0 && wbaDevices.Count == 0)
            return string.Empty;

        var driver = new DriverSettings
        {
            Mode = "Hardware",
            PdOpenArgument = "REAL",
            WmConfigXmlPath = _driverSettings.WmConfigXmlPath,
            Devices = pdDevices.Select((d, i) => new PdDeviceSettings
            {
                // 优先用 USB 序列号作 DeviceSN（配置身份=物理身份：换 USB 口不变 SN → 数据连续）；读不到回退编号
                DeviceSN = SanitizeDeviceSn(d.PdUsbIdentity?.SerialNumber) ?? $"PD-{i + 1:000}",
                UsbAddress = d.UsbInstanceId,
                WmConfigXmlPath = "",
                Enabled = true,
                Channels = BuildDefaultChannels(d.PdChannelCount ?? 8)
            }).ToList(),
            WbaDevices = wbaDevices.Select((d, i) => new WbaDeviceSettings
            {
                // 优先用模块信息物理 SN（读不到回退编号）：配置↔物理一一对应，换 COM 口 SN 不变
                DeviceSN = SanitizeDeviceSn(d.WbaModuleInfo?.SerialNumber) ?? $"WBA-{i + 1:000}",
                ComPort = d.Key,
                Enabled = true
            }).ToList()
        };

        return JsonSerializer.Serialize(driver, JsonOptions);
    }

    /// <summary>SN 清洗：只保留字母数字与 -_．（防文件系统/配置不友好字符），空结果返回 null（回退编号命名）。</summary>
    private static string? SanitizeDeviceSn(string? sn)
    {
        if (string.IsNullOrWhiteSpace(sn))
            return null;

        var cleaned = new string(sn.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.').ToArray());
        return cleaned.Length > 0 ? cleaned : null;
    }

    public bool TryApplyDriverConfig(string driverConfigJson, out string error)
    {
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(driverConfigJson))
        {
            error = L10n.Get("Diag.SnippetEmpty");
            return false;
        }

        DriverSettings driver;
        try
        {
            driver = JsonSerializer.Deserialize<DriverSettings>(driverConfigJson, JsonOptions) ?? new DriverSettings();
        }
        catch (JsonException ex)
        {
            error = L10n.GetFormat("Diag.JsonParseFailed", ex.Message);
            return false;
        }

        var validation = driver.ValidateConfiguration();
        if (!validation.IsValid)
        {
            error = L10n.GetFormat("Diag.ConfigInvalid", string.Join("；", validation.Errors));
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
            error = L10n.GetFormat("Diag.WriteFailed", ex.Message);
            return false;
        }
    }

    public bool HasGeneratedConfig() => File.Exists(GetGeneratedConfigPath());

    public bool TryRemoveGeneratedConfig(out string message)
    {
        var path = GetGeneratedConfigPath();
        if (!File.Exists(path))
        {
            message = L10n.Get("Diag.NoWizardConfig");
            return false;
        }

        File.Delete(path);
        message = L10n.Get("Diag.WizardRemoved");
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
                return Fail(L10n.Get("Diag.Cat.Pd"), device.DeviceSN, L10n.Get("Diag.Stage.Open"), L10n.GetFormat("Diag.PdOpenFailed", device.UsbAddress));

            if (!driver.Initialize())
                return Fail(L10n.Get("Diag.Cat.Pd"), device.DeviceSN, L10n.Get("Diag.Stage.Init"), L10n.Get("Diag.PdInitFailed"));

            var powers = driver.GetActualPower();
            if (powers is not { Length: > 0 })
                return Fail(L10n.Get("Diag.Cat.Pd"), device.DeviceSN, L10n.Get("Diag.Stage.Read"), L10n.Get("Diag.PdReadFailed"));

            return new DeviceDiagnosticResult
            {
                Category = L10n.Get("Diag.Cat.Pd"),
                DeviceKey = device.DeviceSN,
                Level = DiagnosticLevel.Pass,
                Stage = L10n.Get("Diag.Stage.Read"),
                Elapsed = sw.Elapsed,
                Details = L10n.GetFormat("Diag.PdReadOk", powers.Length, powers[0].ToString("F2"), powers.Length, powers[^1].ToString("F2"))
                    + "\n" + L10n.GetFormat("Diag.PdUsbSn", driver.UsbSerialNumber)
                    + "\n" + L10n.GetFormat("Diag.PdMfgText", driver.MfgText)
            };
        }
        catch (Exception ex)
        {
            return Fail(L10n.Get("Diag.Cat.Pd"), device.DeviceSN, L10n.Get("Diag.Stage.Error"), ex.Message);
        }
    }

    private DeviceDiagnosticResult DiagnoseWbaDevice(WbaDeviceSettings device)
    {
        var sw = Stopwatch.StartNew();
        using var driver = new WbaDriver(_loggerFactory.CreateLogger<WbaDriver>());
        try
        {
            if (!driver.Open(device.ComPort))
                return Fail(L10n.Get("Diag.Cat.Wba"), device.DeviceSN, L10n.Get("Diag.Stage.Open"), L10n.GetFormat("Diag.WbaOpenFailed", device.ComPort));

            var telemetry = driver.ReadTelemetry(device.DeviceSN);
            if (telemetry == null)
                return Fail(L10n.Get("Diag.Cat.Wba"), device.DeviceSN, L10n.Get("Diag.Stage.Read"), L10n.GetFormat("Diag.WbaReadFailed", device.ComPort));

            // 模块信息（身份锚点：SN/PN/FW/HW 进报告留档；读取失败不阻断遥测诊断）
            var moduleInfo = driver.ReadModuleInfo();
            var moduleText = moduleInfo != null
                ? L10n.GetFormat("Diag.WbaModuleInfo",
                    moduleInfo.Vendor, moduleInfo.PartNumber, moduleInfo.SerialNumber,
                    moduleInfo.FirmwareVersion, moduleInfo.HardwareVersion)
                : L10n.Get("Diag.WbaModuleInfoFailed");

            return new DeviceDiagnosticResult
            {
                Category = L10n.Get("Diag.Cat.Wba"),
                DeviceKey = $"{device.DeviceSN} ({device.ComPort})",
                Level = DiagnosticLevel.Pass,
                Stage = L10n.Get("Diag.Stage.Read"),
                Elapsed = sw.Elapsed,
                Details = $"{moduleText}\n" + L10n.GetFormat("Diag.WbaTelemetry",
                    string.Join("/", telemetry.Temperatures.Select(v => v.ToString("F1"))),
                    string.Join("/", telemetry.Voltages.Select(v => v.ToString("F2"))),
                    telemetry.AtmospherePressure.ToString("F1"))
            };
        }
        catch (Exception ex)
        {
            return Fail(L10n.Get("Diag.Cat.Wba"), device.DeviceSN, L10n.Get("Diag.Stage.Error"), ex.Message);
        }
    }

    private async Task<DeviceDiagnosticResult> DiagnoseWavelengthServiceAsync()
    {
        var sw = Stopwatch.StartNew();
        var mode = string.IsNullOrWhiteSpace(_wmServiceSettings.Mode) ? "Socket" : _wmServiceSettings.Mode;

        if (string.Equals(mode, "SimulatedCom", StringComparison.OrdinalIgnoreCase) || _wmServiceSettings.IsSimulated)
            return Result(L10n.Get("Diag.Cat.Wm"), mode, DiagnosticLevel.Skipped, L10n.Get("Diag.Stage.Probe"),
                L10n.Get("Diag.WmSimSkipped"));

        var endpoint = $"{_wmServiceSettings.Host}:{_wmServiceSettings.Port}";
        if (string.IsNullOrWhiteSpace(_wmServiceSettings.Host) || _wmServiceSettings.Port <= 0)
            return Fail(L10n.Get("Diag.Cat.Wm"), endpoint, L10n.Get("Diag.Stage.Config"), L10n.Get("Diag.WmHostMissing"));

        using var driver = new WavelengthServiceDriver(_loggerFactory.CreateLogger<WavelengthServiceDriver>(), _wmServiceOptions);
        try
        {
            if (!await driver.ConnectAsync(_wmServiceSettings.Host, _wmServiceSettings.Port))
                return Fail(L10n.Get("Diag.Cat.Wm"), endpoint, L10n.Get("Diag.Stage.Connect"), L10n.Get("Diag.WmConnectFailed"));

            var deviceId = string.IsNullOrWhiteSpace(_wmServiceSettings.QueryDeviceId)
                ? _driverSettings.GetEffectiveDevices().FirstOrDefault()?.DeviceSN ?? ""
                : _wmServiceSettings.QueryDeviceId;

            var result = await driver.GetWavelengthAsync(deviceId, 0);
            return result is { Wavelength: > 0 }
                ? new DeviceDiagnosticResult
                {
                    Category = L10n.Get("Diag.Cat.Wm"),
                    DeviceKey = endpoint,
                    Level = DiagnosticLevel.Pass,
                    Stage = L10n.Get("Diag.Stage.Read"),
                    Elapsed = sw.Elapsed,
                    Details = L10n.GetFormat("Diag.WmCh0Read", result.Value.Wavelength.ToString("F4"), result.Value.Power.ToString("F2"), deviceId)
                }
                : new DeviceDiagnosticResult
                {
                    Category = L10n.Get("Diag.Cat.Wm"),
                    DeviceKey = endpoint,
                    Level = DiagnosticLevel.Warn,
                    Stage = L10n.Get("Diag.Stage.Read"),
                    Elapsed = sw.Elapsed,
                    Details = L10n.GetFormat("Diag.WmNoValidRead", deviceId)
                };
        }
        catch (Exception ex)
        {
            return Fail(L10n.Get("Diag.Cat.Wm"), endpoint, L10n.Get("Diag.Stage.Error"), ex.Message);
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
            ? L10n.Get("Diag.UdlRegistered")
            : L10n.GetFormat("Diag.UdlNotRegistered", udlDirExists ? L10n.Get("Diag.DirExists") : L10n.Get("Diag.DirMissing"));

        if (string.IsNullOrWhiteSpace(path))
            return new DeviceDiagnosticResult
            {
                Category = L10n.Get("Diag.Cat.WmCom"),
                DeviceKey = L10n.Get("Diag.WmComDeviceKey"),
                Level = DiagnosticLevel.Skipped,
                Stage = L10n.Get("Diag.Stage.Probe"),
                Elapsed = sw.Elapsed,
                Details = L10n.GetFormat("Diag.UdlNoXml", udlText)
            };

        var exists = File.Exists(path) || File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path));
        return new DeviceDiagnosticResult
        {
            Category = L10n.Get("Diag.Cat.WmCom"),
            DeviceKey = L10n.Get("Diag.WmComDeviceKey"),
            Level = !udlRegistered || !exists ? DiagnosticLevel.Warn : DiagnosticLevel.Skipped,
            Stage = L10n.Get("Diag.Stage.Probe"),
            Elapsed = sw.Elapsed,
            Details = L10n.GetFormat("Diag.UdlWithXml", udlText,
                exists ? L10n.GetFormat("Diag.XmlExists", path) : L10n.GetFormat("Diag.XmlMissing", path))
        };
    }

    // ── 配置预检 ──────────────────────────────────────────────────────

    private void RunConfigPreflight(DiagnosticsReport report, bool isHardware, List<string> usbPd, List<string> comPorts)
    {
        var validation = _driverSettings.ValidateConfiguration();
        foreach (var error in validation.Errors)
        {
            report.ConfigIssues.Add(error);
            report.Results.Add(Fail(L10n.Get("Diag.Cat.Config"), "Driver", L10n.Get("Diag.Stage.Preflight"), error));
        }

        foreach (var warning in validation.Warnings)
        {
            report.ConfigIssues.Add(warning);
            report.Results.Add(Warn(L10n.Get("Diag.Cat.Config"), "Driver", L10n.Get("Diag.Stage.Preflight"), warning));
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
                    report.Results.Add(Warn(L10n.Get("Diag.Cat.Config"), device.DeviceSN, L10n.Get("Diag.Stage.Preflight"),
                        L10n.GetFormat("Diag.UsbNoMatch", device.UsbAddress)));
            }
        }

        foreach (var wba in _driverSettings.GetEffectiveWbaDevices())
        {
            if (!comPorts.Contains(wba.ComPort, StringComparer.OrdinalIgnoreCase))
                report.Results.Add(Warn(L10n.Get("Diag.Cat.Config"), wba.DeviceSN, L10n.Get("Diag.Stage.Preflight"),
                    L10n.GetFormat("Diag.ComNoMatch", wba.ComPort)));
        }

        var wmValidation = _wmServiceSettings.ValidateConfiguration();
        foreach (var error in wmValidation.Errors)
            report.Results.Add(Fail(L10n.Get("Diag.Cat.Config"), "WavelengthService", L10n.Get("Diag.Stage.Preflight"), error));
        foreach (var warning in wmValidation.Warnings)
            report.Results.Add(Warn(L10n.Get("Diag.Cat.Config"), "WavelengthService", L10n.Get("Diag.Stage.Preflight"), warning));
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
