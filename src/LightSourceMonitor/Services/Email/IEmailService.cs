using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Email;

public interface IEmailService
{
    EmailDeliverySnapshot DeliveryStatus { get; }

    Task<bool> SendAlarmEmailAsync(
        AlarmEvent alarm,
        string? channelName = null,
        string? deviceSn = null,
        double? alarmThreshold = null,
        double? specMin = null,
        double? specMax = null);
    Task<bool> SendAlarmDigestAsync(AlarmDigest digest, CancellationToken cancellationToken = default);
    Task<bool> SendTestEmailAsync();
    Task<bool> SendHealthEmailAsync(string subject, string plainTextBody, CancellationToken cancellationToken = default);
}
