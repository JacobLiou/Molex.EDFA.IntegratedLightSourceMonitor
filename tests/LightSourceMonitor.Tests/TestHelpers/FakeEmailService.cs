using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Email;

namespace LightSourceMonitor.Tests.TestHelpers;

public sealed class FakeEmailService : IEmailService
{
    public sealed record Call(AlarmEvent Alarm, string? ChannelName, string? DeviceSn, double? AlarmThreshold,
        double? SpecMin, double? SpecMax);

    public List<Call> Calls { get; } = new();
    public List<AlarmDigest> DigestCalls { get; } = new();
    public List<(string Subject, string Body)> HealthCalls { get; } = new();
    public Exception? ThrowOnSend { get; set; }
    public EmailDeliverySnapshot DeliveryStatus { get; private set; } = new();

    public Task<bool> SendAlarmEmailAsync(
        AlarmEvent alarm,
        string? channelName = null,
        string? deviceSn = null,
        double? alarmThreshold = null,
        double? specMin = null,
        double? specMax = null)
    {
        Calls.Add(new Call(alarm, channelName, deviceSn, alarmThreshold, specMin, specMax));
        if (ThrowOnSend != null)
            throw ThrowOnSend;
        return Task.FromResult(true);
    }

    public Task<bool> SendAlarmDigestAsync(AlarmDigest digest, CancellationToken cancellationToken = default)
    {
        DigestCalls.Add(digest);
        if (ThrowOnSend != null)
            throw ThrowOnSend;
        return Task.FromResult(true);
    }

    public Task<bool> SendTestEmailAsync() => Task.FromResult(true);

    public Task<bool> SendHealthEmailAsync(string subject, string plainTextBody,
        CancellationToken cancellationToken = default)
    {
        HealthCalls.Add((subject, plainTextBody));
        DeliveryStatus = DeliveryStatus with { LastAttemptAt = DateTimeOffset.Now, Operation = "Health" };
        if (ThrowOnSend != null)
        {
            DeliveryStatus = DeliveryStatus with { LastError = ThrowOnSend.Message };
            throw ThrowOnSend;
        }

        DeliveryStatus = DeliveryStatus with { LastSuccessAt = DateTimeOffset.Now, LastError = null };
        return Task.FromResult(true);
    }
}
