namespace LightSourceMonitor.Models;

/// <summary>
/// 带时间戳的测量记录（PD / WM / WBA 三表共用），数据保留清理统一按 <see cref="Timestamp"/> 判断。
/// </summary>
public interface ITimestampedMeasurement
{
    long Id { get; }
    DateTime Timestamp { get; }
}
