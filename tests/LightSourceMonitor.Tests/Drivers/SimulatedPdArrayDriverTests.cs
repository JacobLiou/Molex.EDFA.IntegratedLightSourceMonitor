using LightSourceMonitor.Drivers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Drivers;

/// <summary>Simulated PD 阵列驱动（Simulated 模式红线守护：无需硬件即可完整走通）。</summary>
public class SimulatedPdArrayDriverTests
{
    private static SimulatedPdArrayDriver CreateDriver(string scenario = "Stable")
    {
        var driverSettings = new DriverSettings
        {
            Devices =
            {
                new PdDeviceSettings
                {
                    DeviceSN = "SN-A", UsbAddress = "SIM-PD-001", Enabled = true,
                    Channels = Enumerable.Range(0, 4).Select(i => new PdChannelSettings
                    {
                        ChannelIndex = i, ChannelName = $"CH{i + 1}",
                        SpecWavelength = 1550, SpecPowerMin = -11, SpecPowerMax = -9, IsEnabled = true
                    }).ToList()
                }
            }
        };
        var catalog = new ChannelCatalog(Options.Create(driverSettings));
        return new SimulatedPdArrayDriver(
            NullLogger<SimulatedPdArrayDriver>.Instance, catalog, Options.Create(driverSettings),
            Options.Create(new SimulationSettings { Scenario = scenario }));
    }

    [Fact]
    public void Open_WithDeviceSn_OpensAndResolvesDevice()
    {
        var driver = CreateDriver();

        var opened = driver.Open("SN-A");

        Assert.True(opened);
        Assert.True(driver.IsOpen);
        Assert.Equal("SN-A", driver.DeviceSN);
    }

    [Fact]
    public void Open_WithUnknownId_StillOpensUsingIdAsSn()
    {
        var driver = CreateDriver();

        var opened = driver.Open("UNKNOWN-XYZ");

        Assert.True(opened);
        Assert.Equal("UNKNOWN-XYZ", driver.DeviceSN);
    }

    [Fact]
    public void GetActualPower_WithoutInitialize_ReturnsNull()
    {
        var driver = CreateDriver();
        driver.Open("SN-A");

        Assert.Null(driver.GetActualPower(4));
    }

    [Fact]
    public void GetActualPower_AfterInitialize_ReturnsValuesAroundSpecCenter()
    {
        var driver = CreateDriver();
        driver.Open("SN-A");
        Assert.True(driver.Initialize());

        var powers = driver.GetActualPower(4);

        Assert.NotNull(powers);
        Assert.Equal(4, powers!.Length);
        // 慢漂移+快漂移+噪声+偶发尖峰的总幅度 < 0.5 dBm
        Assert.All(powers, p =>
        {
            Assert.True(double.IsFinite(p));
            Assert.InRange(p, -10.5, -9.5);
        });
    }

    [Fact]
    public void GetWbaTelemetry_ReturnsPlausibleValues()
    {
        var driver = CreateDriver();
        driver.Open("SN-A");
        driver.Initialize();

        var telemetry = driver.GetWbaTelemetry();

        Assert.NotNull(telemetry);
        Assert.Equal("SN-A", telemetry!.DeviceSN);
        Assert.Equal(4, telemetry.Temperatures.Length);
        Assert.Equal(4, telemetry.Voltages.Length);
        Assert.All(telemetry.Temperatures, t => Assert.InRange(t, 25, 40));
        Assert.All(telemetry.Voltages, v => Assert.InRange(v, 2.5, 4.5));
        Assert.InRange(telemetry.AtmospherePressure, 99, 104);
    }

    [Fact]
    public void Close_ResetsState()
    {
        var driver = CreateDriver();
        driver.Open("SN-A");
        driver.Initialize();

        driver.Close();

        Assert.False(driver.IsOpen);
        Assert.Equal(string.Empty, driver.DeviceSN);
        Assert.Null(driver.GetActualPower(4));
    }

    [Fact]
    public void SingleSpike_ScenarioProducesOnlyOneAbnormalRead()
    {
        var driver = CreateDriver("SingleSpike");
        driver.Open("SN-A");
        driver.Initialize();

        var first = driver.GetActualPower(4)!;
        var second = driver.GetActualPower(4)!;
        var spike = driver.GetActualPower(4)!;
        var recovered = driver.GetActualPower(4)!;

        Assert.True(first[0] < -9.75 && second[0] < -9.75);
        Assert.True(spike[0] > -9.75);
        Assert.True(recovered[0] < -9.75);
    }

    [Fact]
    public void MultiChannelAlarm_ScenarioRaisesExactlyFirstThreeChannels()
    {
        var driver = CreateDriver("MultiChannelAlarm");
        driver.Open("SN-A");
        driver.Initialize();
        driver.GetActualPower(4);
        driver.GetActualPower(4);

        var values = driver.GetActualPower(4)!;

        Assert.True(values[0] > -9.75 && values[1] > -9.75 && values[2] > -9.75);
        Assert.True(values[3] < -9.75);
    }

    [Fact]
    public void FlappingAndRecovery_ScenariosAreDeterministic()
    {
        var flapping = CreateDriver("Flapping");
        flapping.Open("SN-A");
        flapping.Initialize();
        flapping.GetActualPower(4);
        flapping.GetActualPower(4);
        var abnormal = flapping.GetActualPower(4)!;
        var normal = flapping.GetActualPower(4)!;
        Assert.True(abnormal[0] > -9.75);
        Assert.True(normal[0] < -9.75);

        var recovery = CreateDriver("Recovery");
        recovery.Open("SN-A");
        recovery.Initialize();
        recovery.GetActualPower(4);
        recovery.GetActualPower(4);
        recovery.GetActualPower(4);
        recovery.GetActualPower(4);
        recovery.GetActualPower(4);
        recovery.GetActualPower(4);
        var recovered = recovery.GetActualPower(4)!;
        Assert.True(recovered[0] < -9.75);
    }

    [Fact]
    public void StabilityNoise_ScenarioAlternatesPowerAroundBaseline()
    {
        var driver = CreateDriver("StabilityNoise");
        driver.Open("SN-A");
        driver.Initialize();
        driver.GetActualPower(4);
        driver.GetActualPower(4);

        var low = driver.GetActualPower(4)!;
        var high = driver.GetActualPower(4)!;

        Assert.True(low[0] < -10.25);
        Assert.True(high[0] > -9.75);
    }
}
