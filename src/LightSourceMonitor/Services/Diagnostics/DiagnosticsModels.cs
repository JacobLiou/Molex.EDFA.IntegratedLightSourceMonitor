using System.Text.Json.Serialization;
using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Diagnostics;

public enum DiagnosticLevel
{
    Pass,
    Warn,
    Fail,
    Skipped
}

public enum DiscoveredDeviceKind
{
    PdUsb,
    ComPort
}

/// <summary>单项诊断结果：一个设备/一项配置的一次探测。</summary>
public sealed class DeviceDiagnosticResult
{
    public string Category { get; init; } = "";
    public string DeviceKey { get; init; } = "";
    public DiagnosticLevel Level { get; init; }
    public string Stage { get; init; } = "";

    [JsonIgnore]
    public TimeSpan Elapsed { get; init; }

    public double ElapsedMs => Math.Round(Elapsed.TotalMilliseconds, 0);
    public string ElapsedText => $"{ElapsedMs:0} ms";
    public string LevelText => Level switch
    {
        DiagnosticLevel.Pass => Services.Localization.L10n.Get("Diag.Level.Pass"),
        DiagnosticLevel.Warn => Services.Localization.L10n.Get("Diag.Level.Warn"),
        DiagnosticLevel.Fail => Services.Localization.L10n.Get("Diag.Level.Fail"),
        _ => Services.Localization.L10n.Get("Diag.Level.Skipped")
    };
    public string Details { get; init; } = "";
}

/// <summary>一次完整设备诊断的报告。</summary>
public sealed class DiagnosticsReport
{
    public DateTime StartedAt { get; init; } = DateTime.Now;
    public bool AcquisitionWasPaused { get; set; }
    public double TotalElapsedMs { get; set; }
    public List<DeviceDiagnosticResult> Results { get; } = new();
    public List<string> ConfigIssues { get; } = new();

    [JsonIgnore]
    public bool HasFailures => Results.Any(r => r.Level == DiagnosticLevel.Fail);

    public string SummaryText
    {
        get
        {
            var pass = Results.Count(r => r.Level == DiagnosticLevel.Pass);
            var warn = Results.Count(r => r.Level == DiagnosticLevel.Warn);
            var fail = Results.Count(r => r.Level == DiagnosticLevel.Fail);
            var skip = Results.Count(r => r.Level == DiagnosticLevel.Skipped);
            return Services.Localization.L10n.GetFormat("Diag.Summary",
                Results.Count, pass, warn, fail, skip, (TotalElapsedMs / 1000.0).ToString("0.0"));
        }
    }
}

/// <summary>自动发现的设备（含识别结果，不长期占用设备）。</summary>
public sealed class DiscoveredDevice
{
    public DiscoveredDeviceKind Kind { get; init; }
    public string KindText => Kind == DiscoveredDeviceKind.PdUsb
        ? Services.Localization.L10n.Get("Diag.KindPd")
        : Services.Localization.L10n.Get("Diag.KindCom");
    public string Key { get; init; } = "";
    public string Description { get; init; } = "";
    public string UsbInstanceId { get; init; } = "";

    /// <summary>WBA 模块信息（识别为 WBA 时读取；读不到为 null）。物理身份锚点：向导配置优先用 SN 作 DeviceSN。</summary>
    public WbaModuleInfo? WbaModuleInfo { get; init; }

    /// <summary>PD USB 描述符身份（扫描枚举免费带出）。</summary>
    public PdUsbIdentity? PdUsbIdentity { get; init; }

    /// <summary>PD 阵列探测到的通道数（来自 MFG 信息；探测失败为 null）。</summary>
    public int? PdChannelCount { get; init; }

    /// <summary>该 COM 口是否识别为 WBA（响应 DD 帧）。</summary>
    public bool IsWba { get; init; }

    public bool IsSelected { get; set; } = true;
}
