using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Inspection;

public interface IMorningInspectionService
{
    Task<MorningInspectionReport> GenerateAsync(CancellationToken cancellationToken = default);
    Task<string> ExportAsync(MorningInspectionReport report, CancellationToken cancellationToken = default);
}
