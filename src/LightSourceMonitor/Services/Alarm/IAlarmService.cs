using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Alarm;

/// <summary>主窗口塔灯级别（物理报警灯语义）：绿=正常，黄=该关注，红=该行动/失明。</summary>
public enum GlobalAlarmLevel
{
    Normal,
    Warning,
    Alarm
}

/// <summary>通道实时区带（每次评估刷新）：Normal=正常，Approach=接近（&gt;0.8×阈值），Violation=超限。</summary>
public enum LiveChannelZone
{
    Normal,
    Approach,
    Violation
}

/// <summary>通道级实时状态快照（UI 投影用：拓扑/总览等按通道着色）。</summary>
/// <param name="Zone">当前区带。</param>
/// <param name="Level">超限时的告警等级。</param>
/// <param name="UpdatedAt">最近一次评估时间（消费方结合 <c>LiveStateStaleAfter</c> 判定陈旧）。</param>
public sealed record ChannelLiveStateSnapshot(LiveChannelZone Zone, AlarmLevel Level, DateTime UpdatedAt);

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

    /// <summary>
    /// 通道级实时区带快照（每次评估刷新，返回值拷贝；陈旧条目由消费方按 <see cref="LiveStateStaleAfter"/> 判定）。
    /// key：PD 通道 = LaserChannel.Id；WM 波长服务通道 = WmAlarmChannelIds.Encode(index)。
    /// </summary>
    IReadOnlyDictionary<int, ChannelLiveStateSnapshot> GetLiveChannelStates();

    /// <summary>超过此时长未评估的通道视为陈旧（灰显），不计入塔灯。</summary>
    TimeSpan LiveStateStaleAfter { get; }

    Task EvaluateAsync(MeasurementRecord record, LaserChannel channel);
    Task EvaluateStabilityAsync(AlarmAssessment assessment);

    /// <summary>WM 波长服务多路表格：与 <see cref="WavelengthServiceChannelSpec"/> 比较并可能产生 <see cref="AlarmType.WavelengthDrift"/>。</summary>
    Task EvaluateWavelengthServiceChannelAsync(
        DateTime occurredAt,
        int wmChannelIndex,
        double measuredWavelengthNm,
        WavelengthServiceChannelSpec spec,
        WavelengthServiceSettings wmSettings,
        string queryDeviceId);
}
