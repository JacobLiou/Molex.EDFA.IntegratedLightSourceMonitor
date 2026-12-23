using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Email;

public interface IEmailService
{
    EmailDeliverySnapshot DeliveryStatus { get; }

    Task SendAlarmEmailAsync(
        AlarmEvent alarm,
        string? channelName = null,
        string? deviceSn = null,
        double? alarmThreshold = null,
        double? specMin = null,
        double? specMax = null);
    Task SendTestEmailAsync();
    Task SendHealthEmailAsync(string subject, string plainTextBody, CancellationToken cancellationToken = default);
}
