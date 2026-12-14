using LightSourceMonitor.Drivers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LightSourceMonitor.Tests.Drivers;

/// <summary>PdDriverManager 状态机（通过 IPdArrayDriver 假实现驱动，无 USB 依赖）。</summary>
public class PdDriverManagerTests
{
    private static PdDriverManager CreateManager(out FakePdArrayDriver driver)
    {
        driver = new FakePdArrayDriver();
        var factoryDriver = driver;
        return new PdDriverManager(() => factoryDriver, NullLogger<PdDriverManager>.Instance);
    }

    private static PdDeviceSettings MakeDevice(string sn, string usb, bool enabled = true) =>
        new() { DeviceSN = sn, UsbAddress = usb, Enabled = enabled };

    [Fact]
    public void ConfigureDevices_RegistersEnabledDevices_SkipsInvalidOnes()
    {
        var manager = CreateManager(out _);

        manager.ConfigureDevices(new[]
        {
            MakeDevice("SN-A", "USB-A"),
            MakeDevice("SN-B", "USB-B", enabled: false), // 禁用
            MakeDevice("", "USB-C"),                       // 空 SN
            MakeDevice("SN-D", ""),                       // 空 USB
            MakeDevice("SN-A", "USB-E")                    // 重复 SN
        });

        var states = manager.ConnectionStates;
        Assert.Single(states);
        Assert.Contains("SN-A", states.Keys);
    }

    [Fact]
    public void TryReadPower_UnknownDeviceSn_ReturnsFalse()
    {
        var manager = CreateManager(out _);
        manager.ConfigureDevices(new[] { MakeDevice("SN-A", "USB-A") });

        Assert.False(manager.TryReadPower("NOPE", 4, out _));
    }

    [Fact]
    public void TryReadPower_OpenFails_ReturnsFalseAndNotConnected()
    {
        var manager = CreateManager(out var driver);
        driver.OpenResult = false;
        manager.ConfigureDevices(new[] { MakeDevice("SN-A", "USB-A") });

        Assert.False(manager.TryReadPower("SN-A", 4, out _));
        Assert.False(manager.AnyConnected);
        Assert.False(manager.ConnectionStates["SN-A"]);
    }

    [Fact]
    public void TryReadPower_Success_ReturnsPowersAndMarksConnected()
    {
        var manager = CreateManager(out var driver);
        driver.PowersResult = new[] { -9.9, -10.1, -10.0, -9.8 };
        manager.ConfigureDevices(new[] { MakeDevice("SN-A", "USB-A") });

        Assert.True(manager.TryReadPower("SN-A", 4, out var powers));

        Assert.Equal(driver.PowersResult, powers);
        Assert.True(manager.ConnectionStates["SN-A"]);
        Assert.True(manager.AnyConnected);
        Assert.Equal("USB-A", driver.OpenArgument);
    }

    [Fact]
    public void TryReadPower_NullPowers_MarksDisconnected()
    {
        var manager = CreateManager(out var driver);
        driver.PowersResult = new[] { -9.9 };
        manager.ConfigureDevices(new[] { MakeDevice("SN-A", "USB-A") });
        Assert.True(manager.TryReadPower("SN-A", 1, out _));

        driver.PowersResult = null; // 模拟读数失败

        Assert.False(manager.TryReadPower("SN-A", 1, out _));
        Assert.False(manager.ConnectionStates["SN-A"]);
    }

    [Fact]
    public void TryReadPower_AfterFailure_RecoversOnNextCycle()
    {
        var manager = CreateManager(out var driver);
        manager.ConfigureDevices(new[] { MakeDevice("SN-A", "USB-A") });
        driver.PowersResult = null;
        Assert.False(manager.TryReadPower("SN-A", 4, out _));

        driver.PowersResult = new[] { -9.9, -9.9, -9.9, -9.9 };

        Assert.True(manager.TryReadPower("SN-A", 4, out _));
        Assert.True(manager.ConnectionStates["SN-A"]);
    }

    [Fact]
    public void TryReconnect_AlreadyConnected_ShortCircuits()
    {
        var manager = CreateManager(out var driver);
        manager.ConfigureDevices(new[] { MakeDevice("SN-A", "USB-A") });
        Assert.True(manager.TryReadPower("SN-A", 4, out _));
        var openCallsAfterFirst = driver.OpenCallCount;

        Assert.True(manager.TryReconnect("SN-A"));

        Assert.Equal(openCallsAfterFirst, driver.OpenCallCount);
    }

    [Fact]
    public void TryReconnect_UnknownDeviceSn_ReturnsFalse()
    {
        var manager = CreateManager(out _);

        Assert.False(manager.TryReconnect("NOPE"));
    }

    [Fact]
    public void CloseAll_DisposesAllDrivers()
    {
        var manager = CreateManager(out var driver);
        manager.ConfigureDevices(new[] { MakeDevice("SN-A", "USB-A") });
        Assert.True(manager.TryReadPower("SN-A", 4, out _));

        manager.CloseAll();

        Assert.Equal(1, driver.DisposeCallCount);
        Assert.Equal(1, driver.CloseCallCount);
        Assert.False(manager.AnyConnected);
    }

    [Fact]
    public void Initialize_Fails_MarksNotConnected()
    {
        var manager = CreateManager(out var driver);
        driver.InitializeResult = false;
        manager.ConfigureDevices(new[] { MakeDevice("SN-A", "USB-A") });

        Assert.False(manager.TryReadPower("SN-A", 4, out _));
        Assert.False(manager.ConnectionStates["SN-A"]);
    }
}
