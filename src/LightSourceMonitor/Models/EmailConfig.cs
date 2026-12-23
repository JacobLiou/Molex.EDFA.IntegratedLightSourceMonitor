namespace LightSourceMonitor.Models;

/// <summary>邮件 HTTP API 配置，对应 <c>config/EmailConfig.json</c>。</summary>
public class EmailConfig
{
    /// <summary>收件人上限（设置页逐行输入，存储串以 ';' 分隔）。</summary>
    public const int MaxRecipientCount = 8;

    public string ApiUrl { get; set; } = "";
    public string Recipients { get; set; } = "";
    public AlarmLevel MinAlarmLevel { get; set; } = AlarmLevel.Critical;

    /// <summary>每日健康邮件默认关闭，避免部署/演示时在未确认通知策略前自动发信。</summary>
    public bool DailyHealthEnabled { get; set; }
    public int DailyHealthHour { get; set; } = 8;
    public string LastDailyHealthReportDate { get; set; } = "";
    public DateTimeOffset? LastDailyHealthSuccessAt { get; set; }

    /// <summary>模拟模式默认禁止任何真实邮件外发；仅回环/明示验收时允许打开。</summary>
    public bool AllowExternalSendInSimulated { get; set; }

    /// <summary>将收件人存储串拆分为单个地址（容忍 ';' / ',' 混用与空白，忽略空项）。</summary>
    public static List<string> SplitRecipients(string? recipients) =>
        (recipients ?? "")
            .Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
}
