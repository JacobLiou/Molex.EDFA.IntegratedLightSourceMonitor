using LightSourceMonitor.Drivers;
using LightSourceMonitor.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Drivers;

public class SimulatedComWavelengthServiceDriverTests
{
    [Fact]
    public async Task StableSimulation_CentersEachChannelOnItsOwnSpec()
    {
        var settings = new WavelengthServiceSettings
        {
            SimulatedWavelengthMin = 1310.0,
            SimulatedWavelengthMax = 1312.0,
            SimulatedChannelSpacingNm = 0.05,
            SimulatedComNoiseNm = 0.01,
            SimulatedComReadDelayMs = 0,
            ChannelSpecs = Enumerable.Range(0, 8).Select(index => new WavelengthServiceChannelSpec
            {
                ChannelIndex = index,
                ChannelName = $"WM-CH{index}",
                SpecWavelengthNm = 1310.0 + (index % 4) * 0.5,
                AlarmDeltaNm = 0.2,
                IsEnabled = true
            }).ToList()
        };
        var driver = new SimulatedComWavelengthServiceDriver(
            NullLogger<SimulatedComWavelengthServiceDriver>.Instance, Options.Create(settings));
        await driver.ConnectAsync("COM9", 115200);

        foreach (var spec in settings.ChannelSpecs)
        {
            var result = await driver.GetWavelengthAsync("DEV", spec.ChannelIndex);
            Assert.True(result.HasValue);
            Assert.InRange(Math.Abs(result!.Value.Wavelength - spec.SpecWavelengthNm), 0, 0.03);
        }
    }
}
