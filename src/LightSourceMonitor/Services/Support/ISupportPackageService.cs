using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Support;

public interface ISupportPackageService
{
    Task<SupportPackageResult> ExportAsync(CancellationToken cancellationToken = default);
}
