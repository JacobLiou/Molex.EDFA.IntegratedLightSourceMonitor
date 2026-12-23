namespace LightSourceMonitor.Tests.TestHelpers;

public sealed class TestTimeProvider : TimeProvider
{
    public TestTimeProvider(DateTimeOffset? now = null) => Now = now ?? new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    public DateTimeOffset Now { get; private set; }
    public override DateTimeOffset GetUtcNow() => Now;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    public void Advance(TimeSpan interval) => Now += interval;
}
