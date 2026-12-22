using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Alarm;

/// <summary>主窗口塔灯级别（物理报警灯语义）：绿=正常，黄=该关注，红=该行动/失明。</summary>
public enum GlobalAlarmLevel
{
    Normal,
    Warning,
    Alarm
}

/// <summary>
/// 全局状态快照：当前各通道活跃区间的计数（由每次评估实时刷新，陈旧条目自动忽略）。
/// CriticalChannels/WarningChannels = 超限通道（按告警等级）；ApproachChannels = 进入接近区（&gt;0.8×阈值，尚未超限）。
/// </summary>
public sealed record GlobalAlarmSnapshot(
    GlobalAlarmLevel Level,
    int CriticalChannels,
    int WarningChannels,
    int ApproachChannels);

public interface IAlarmService
{
    event Action<AlarmEvent>? AlarmRaised;

    /// <summary>当前全局塔灯状态快照（评估线程实时刷新）。</summary>
    GlobalAlarmSnapshot CurrentStatus { get; }

    /// <summary>全局状态变化（评估线程触发，UI 消费方自行 marshal 到 UI 线程）。</summary>
    event Action<GlobalAlarmSnapshot>? GlobalStatusChanged;

    Task EvaluateAsync(MeasurementRecord record, LaserChannel channel);

    /// <summary>WM 波长服务多路表格：与 <see cref="WavelengthServiceChannelSpec"/> 比较并可能产生 <see cref="AlarmType.WavelengthDrift"/>。</summary>
    Task EvaluateWavelengthServiceChannelAsync(
        DateTime occurredAt,
        int wmChannelIndex,
        double measuredWavelengthNm,
        WavelengthServiceChannelSpec spec,
        WavelengthServiceSettings wmSettings,
        string queryDeviceId);
}
