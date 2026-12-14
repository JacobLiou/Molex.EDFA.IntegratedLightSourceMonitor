using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Email;

namespace LightSourceMonitor.Tests.TestHelpers;

/// <summary>可脚本化的 IEmailService 假实现：记录调用、可注入异常。</summary>
public sealed class FakeEmailService : IEmailService
{
    public sealed record Call(AlarmEvent Alarm, string? ChannelName, string? DeviceSn, double? AlarmThreshold,
        double? SpecMin, double? SpecMax);

    public List<Call> Calls { get; } = new();
    public Exception? ThrowOnSend { get; set; }

    public Task SendAlarmEmailAsync(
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
        return Task.CompletedTask;
    }

    public Task SendTestEmailAsync() => Task.CompletedTask;
}
