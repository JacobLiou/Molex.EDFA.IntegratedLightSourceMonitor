using LightSourceMonitor.Services.Localization;

namespace LightSourceMonitor.ViewModels;

/// <summary>时间范围筛选（趋势页 / 告警页共用）。枚举承载逻辑，显示文本由 Label 动态取词。</summary>
public enum TimeRangeKind
{
    Hour1,
    Day1,
    Day7,
    Day30,
    All
}

/// <summary>时间范围下拉选项：Value 参与查询逻辑，Label 按当前语言即时取词。</summary>
public sealed record TimeRangeOption(TimeRangeKind Value)
{
    public string Label => L10n.Get($"TimeRange.{Value}");
}

/// <summary>告警等级筛选（告警页）。全部 / 严重 / 警告。</summary>
public enum AlarmLevelFilter
{
    All,
    Critical,
    Warning
}

/// <summary>告警等级下拉选项：Value 参与查询逻辑，Label 按当前语言即时取词。</summary>
public sealed record AlarmLevelOption(AlarmLevelFilter Value)
{
    public string Label => Value switch
    {
        AlarmLevelFilter.All => L10n.Get("LevelFilter.All"),
        AlarmLevelFilter.Critical => L10n.Get("Level.Critical"),
        _ => L10n.Get("Level.Warning")
    };
}
