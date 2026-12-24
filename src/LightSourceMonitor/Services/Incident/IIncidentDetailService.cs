using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Incident;

public interface IIncidentDetailService
{
    Task<IncidentDetailModel> GetAsync(long incidentId, CancellationToken cancellationToken = default);
    Task<IncidentDetailModel> AcknowledgeAsync(long incidentId, string note, CancellationToken cancellationToken = default);
    Task<string> ExportAsync(long incidentId, CancellationToken cancellationToken = default);
}
