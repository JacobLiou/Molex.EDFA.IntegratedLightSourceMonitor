using LightSourceMonitor.Drivers;
using LightSourceMonitor.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Drivers;

/// <summary>WavelengthServiceDriver 模拟模式：不触网即可连接/读取（Driver 双模式红线守护）。</summary>
public class WavelengthServiceDriverSimulatedTests
{
    private static WavelengthServiceDriver CreateDriver(WavelengthServiceSettings settings) =>
        new(NullLogger<WavelengthServiceDriver>.Instance, Options.Create(settings));

    [Fact]
    public async Task ConnectAsync_SimulatedMode_SucceedsWithoutNetwork()
    {
        var driver = CreateDriver(new WavelengthServiceSettings { IsSimulated = true });

        var connected = await driver.ConnectAsync("10.255.255.1", 1);

        Assert.True(connected);
        Assert.True(driver.IsConnected);
    }

    [Fact]
    public async Task GetWavelengthAsync_SimulatedMode_ReturnsValuesWithinConfiguredRanges()
    {
        var settings = new WavelengthServiceSettings
        {
            IsSimulated = true,
            SimulatedWavelengthMin = 1310.0,
            SimulatedWavelengthMax = 1310.5,
            SimulatedPowerMin = -10.0,
            SimulatedPowerMax = -9.5
        };
        var driver = CreateDriver(settings);
        await driver.ConnectAsync("any", 8003);

        for (var i = 0; i < 50; i++)
        {
            var result = await driver.GetWavelengthAsync("DEV", i % 8);
            Assert.True(result.HasValue);
            Assert.InRange(result!.Value.Wavelength, settings.SimulatedWavelengthMin, settings.SimulatedWavelengthMax);
            Assert.InRange(result.Value.Power, settings.SimulatedPowerMin, settings.SimulatedPowerMax);
        }
    }

    [Fact]
    public async Task DisconnectAsync_ResetsConnection()
    {
        var driver = CreateDriver(new WavelengthServiceSettings { IsSimulated = true });
        await driver.ConnectAsync("any", 8003);

        var disconnected = await driver.DisconnectAsync();

        Assert.True(disconnected);
        Assert.False(driver.IsConnected);
    }
}
