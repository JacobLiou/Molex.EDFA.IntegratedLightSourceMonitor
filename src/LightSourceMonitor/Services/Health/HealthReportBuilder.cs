using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Localization;

namespace LightSourceMonitor.Services.Health;

public static class HealthReportBuilder
{
    public static string LevelText(ILocalizationService localization, RuntimeHealthLevel level) =>
        localization.GetString(level switch
        {
            RuntimeHealthLevel.Normal => "Health.LevelNormal",
            RuntimeHealthLevel.Warning => "Health.LevelWarning",
            RuntimeHealthLevel.Critical => "Health.LevelCritical",
            RuntimeHealthLevel.Disabled => "Health.LevelDisabled",
            _ => "Health.LevelUnknown"
        });

    public static string SourceKindText(ILocalizationService localization, AcquisitionSourceKind kind) =>
        kind switch
        {
            AcquisitionSourceKind.Pd => "PD",
            AcquisitionSourceKind.Wm => "WM",
            _ => "WBA"
        };

    public static string BuildDailySubject(ILocalizationService localization, RuntimeHealthSnapshot snapshot) =>
        localization.GetFormat("Health.EmailDailySubject", LevelText(localization, snapshot.OverallLevel));

    public static string BuildDailyBody(ILocalizationService localization, RuntimeHealthSnapshot snapshot)
    {
        var lines = new List<string>
        {
            localization.GetString("Health.EmailDailyTitle"),
            localization.GetFormat("Health.EmailGeneratedAt", Format(snapshot.GeneratedAt)),
            localization.GetFormat("Health.EmailOverall", LevelText(localization, snapshot.OverallLevel)),
            localization.GetFormat("Health.EmailTrustedUntil", Format(snapshot.DataTrustedUntil)),
            localization.GetFormat("Health.EmailUptime", FormatUptime(snapshot.Uptime)),
            localization.GetFormat("Health.EmailAlarms24h", snapshot.AlarmCount24h, snapshot.CriticalAlarmCount24h),
            localization.GetString("Health.EmailSourcesHeader")
        };

        foreach (var source in snapshot.Sources)
        {
            lines.Add(localization.GetFormat("Health.EmailSourceLine",
                source.SourceKey, LevelText(localization, source.Level), Format(source.LastSuccessAt),
                source.ConsecutiveFailures));
        }

        lines.Add(localization.GetFormat("Health.EmailStorageLine",
            LevelText(localization, snapshot.Storage.Level), Format(snapshot.Storage.LastSuccessAt),
            snapshot.Storage.Error ?? "--"));
        lines.Add(localization.GetFormat("Health.EmailNotificationLine",
            LevelText(localization, snapshot.Email.Level), Format(snapshot.Email.LastSuccessAt),
            snapshot.Email.Error ?? "--"));
        lines.Add(localization.GetFormat("Health.EmailTmsLine",
            LevelText(localization, snapshot.Tms.Level), snapshot.Tms.Summary,
            snapshot.TmsPendingCount, Format(snapshot.OldestTmsPendingAt)));
        return string.Join(Environment.NewLine, lines);
    }

    public static string BuildAlertSubject(ILocalizationService localization) =>
        localization.GetString("Health.EmailAlertSubject");

    public static string BuildAlertBody(ILocalizationService localization, string issue,
        RuntimeHealthSnapshot snapshot) => string.Join(Environment.NewLine,
        localization.GetString("Health.EmailAlertTitle"),
        localization.GetFormat("Health.EmailAlertIssue", issue),
        localization.GetFormat("Health.EmailGeneratedAt", Format(snapshot.GeneratedAt)),
        localization.GetFormat("Health.EmailTrustedUntil", Format(snapshot.DataTrustedUntil)),
        localization.GetString("Health.EmailAlertHint"));

    public static string Format(DateTimeOffset? value) => value?.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss") ?? "--";

    public static string FormatUptime(TimeSpan uptime) => uptime.Days > 0
        ? $"{uptime.Days}d {uptime.Hours:D2}h {uptime.Minutes:D2}m"
        : $"{uptime.Hours:D2}:{uptime.Minutes:D2}:{uptime.Seconds:D2}";
}
