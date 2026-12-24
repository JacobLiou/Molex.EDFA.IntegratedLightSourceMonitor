using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Localization;

namespace LightSourceMonitor.Services.Inspection;

public static class MorningInspectionText
{
    public static string Category(MorningInspectionCategory category, ILocalizationService localization) =>
        localization.GetString(category switch
        {
            MorningInspectionCategory.StabilityDeviation => "Morning.CategoryStability",
            MorningInspectionCategory.SpecApproach => "Morning.CategorySpec",
            MorningInspectionCategory.SourceHealth => "Morning.CategorySource",
            MorningInspectionCategory.StorageHealth => "Morning.CategoryStorage",
            MorningInspectionCategory.EmailHealth => "Morning.CategoryEmail",
            MorningInspectionCategory.TmsHealth => "Morning.CategoryTms",
            MorningInspectionCategory.BackupHealth => "Morning.CategoryBackup",
            _ => "Morning.CategoryDisk"
        });

    public static string Severity(MorningInspectionSeverity severity, ILocalizationService localization) =>
        localization.GetString(severity switch
        {
            MorningInspectionSeverity.Critical => "Morning.SeverityCritical",
            MorningInspectionSeverity.Warning => "Morning.SeverityWarning",
            _ => "Morning.SeverityInfo"
        });
}
