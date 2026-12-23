using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Localization;

/// <summary>告警枚举 → 本地化文本（Overview 最新告警行 / 告警邮件共用）。</summary>
public static class AlarmText
{
    public static string Type(AlarmType type) => type switch
    {
        AlarmType.PowerDrift => L10n.Get("Alarm.Type.PowerDrift"),
        AlarmType.WavelengthDrift => L10n.Get("Alarm.Type.WavelengthDrift"),
        AlarmType.DeviceOffline => L10n.Get("Alarm.Type.DeviceOffline"),
        AlarmType.StabilityDegraded => L10n.Get("Alarm.Type.StabilityDegraded"),
        _ => type.ToString()
    };

    public static string Level(AlarmLevel level) =>
        L10n.Get(level == AlarmLevel.Critical ? "Level.Critical" : "Level.Warning");
}
