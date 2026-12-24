using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Tests.TestHelpers;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

public class MaintenanceServiceTests
{
    [Fact]
    public async Task MaintenanceWindow_ActivatesExpiresAndCanBeStopped()
    {
        var config = new FakeRuntimeJsonConfigService();
        var time = new TestTimeProvider();
        var service = new MaintenanceService(config, time);

        await service.StartAsync(TimeSpan.FromMinutes(60), "Replace fiber");
        var active = await service.GetStatusAsync();
        Assert.True(active.IsSuppressed);
        Assert.Equal("Replace fiber", active.Reason);
        Assert.True(config.Maintenance?.Enabled);

        time.Advance(TimeSpan.FromMinutes(61));
        var expired = await service.GetStatusAsync();
        Assert.False(expired.IsSuppressed);

        await service.StartAsync(TimeSpan.FromMinutes(30), "Second window");
        await service.StopAsync();
        Assert.False((await service.GetStatusAsync()).IsSuppressed);
        Assert.False(config.Maintenance?.Enabled);
    }
}
