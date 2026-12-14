using LightSourceMonitor.Models;
using Xunit;

namespace LightSourceMonitor.Tests.Domain;

public class DriverSettingsTests
{
    private static PdDeviceSettings MakeDevice(string sn, string usb, bool enabled = true,
        params PdChannelSettings[] channels) =>
        new()
        {
            DeviceSN = sn,
            UsbAddress = usb,
            Enabled = enabled,
            Channels = channels.ToList()
        };

    private static PdChannelSettings MakeChannel(int index, bool enabled = true) =>
        new() { ChannelIndex = index, SpecWavelength = 1550, SpecPowerMin = -11, SpecPowerMax = -9, IsEnabled = enabled };

    [Fact]
    public void GetEffectiveDevices_ReturnsEnabledConfiguredDevices_WhenPresent()
    {
        var enabled = MakeDevice("SN-A", "USB-A");
        var disabled = MakeDevice("SN-B", "USB-B", enabled: false);
        var settings = new DriverSettings { Mode = "Hardware", Devices = { enabled, disabled } };

        var effective = settings.GetEffectiveDevices();

        var device = Assert.Single(effective);
        Assert.Equal("SN-A", device.DeviceSN);
        Assert.Equal("USB-A", device.UsbAddress);
    }

    [Fact]
    public void GetEffectiveDevices_SimulatedFallback_WhenNoConfiguredDevices()
    {
        var settings = new DriverSettings { Mode = "Simulated", PdOpenArgument = "SIM" };

        var device = Assert.Single(settings.GetEffectiveDevices());

        Assert.Equal("SIM-PD-001", device.DeviceSN);
        Assert.Equal("SIM", device.UsbAddress);
        Assert.True(device.Enabled);
    }

    [Fact]
    public void GetEffectiveDevices_HardwareFallback_UsesRealPrefix()
    {
        var settings = new DriverSettings { Mode = "Hardware", PdOpenArgument = "" };

        var device = Assert.Single(settings.GetEffectiveDevices());

        Assert.Equal("PD-001", device.DeviceSN);
        Assert.Equal("SIM", device.UsbAddress); // PdOpenArgument 为空时回退 SIM
    }

    [Fact]
    public void GetEffectiveDevices_AllDevicesDisabled_FallsBackToSimulatedDevice()
    {
        var settings = new DriverSettings { Devices = { MakeDevice("SN-A", "USB-A", enabled: false) } };

        var device = Assert.Single(settings.GetEffectiveDevices());

        Assert.Equal("SIM-PD-001", device.DeviceSN);
    }

    [Fact]
    public void GetEffectiveWbaDevices_FiltersDisabled()
    {
        var settings = new DriverSettings
        {
            WbaDevices =
            {
                new WbaDeviceSettings { DeviceSN = "WBA-1", ComPort = "COM3", Enabled = true },
                new WbaDeviceSettings { DeviceSN = "WBA-2", ComPort = "COM4", Enabled = false }
            }
        };

        var effective = settings.GetEffectiveWbaDevices();

        Assert.Equal("WBA-1", Assert.Single(effective).DeviceSN);
    }

    [Fact]
    public void ValidateConfiguration_ValidConfig_Passes()
    {
        var settings = new DriverSettings
        {
            Mode = "Hardware",
            Devices = { MakeDevice("SN-A", @"USB\VID_05A6&PID_49A5\123", channels: MakeChannel(0)) }
        };

        var result = settings.ValidateConfiguration();

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void ValidateConfiguration_DuplicateDeviceSn_ReportsError()
    {
        var settings = new DriverSettings
        {
            Devices =
            {
                MakeDevice("SN-A", "USB-1", channels: MakeChannel(0)),
                MakeDevice("sn-a", "USB-2", channels: MakeChannel(0))
            }
        };

        var result = settings.ValidateConfiguration();

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("重复 DeviceSN"));
    }

    [Fact]
    public void ValidateConfiguration_DuplicateUsbAddress_ReportsError()
    {
        var settings = new DriverSettings
        {
            Devices =
            {
                MakeDevice("SN-A", "USB-1", channels: MakeChannel(0)),
                MakeDevice("SN-B", "USB-1", channels: MakeChannel(0))
            }
        };

        var result = settings.ValidateConfiguration();

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("重复 UsbAddress"));
    }

    [Fact]
    public void ValidateConfiguration_EmptyDeviceSn_ReportsError()
    {
        var settings = new DriverSettings
        {
            Devices = { MakeDevice("", "USB-1", channels: MakeChannel(0)) }
        };

        var result = settings.ValidateConfiguration();

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("空 DeviceSN"));
    }

    [Fact]
    public void ValidateConfiguration_PlaceholderUsbAddress_ReportsError()
    {
        var settings = new DriverSettings
        {
            Devices = { MakeDevice("SN-A", "REPLACE_WITH_INSTANCE_ID", channels: MakeChannel(0)) }
        };

        var result = settings.ValidateConfiguration();

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("REPLACE_WITH"));
    }

    [Fact]
    public void ValidateConfiguration_HardwareModeWithSimUsbAddress_ReportsError()
    {
        var settings = new DriverSettings
        {
            Mode = "Hardware",
            Devices = { MakeDevice("SN-A", "SIM", channels: MakeChannel(0)) }
        };

        var result = settings.ValidateConfiguration();

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("示例值"));
    }

    [Fact]
    public void ValidateConfiguration_HardwareModeWithSimPrefixSn_ReportsWarningOnly()
    {
        var settings = new DriverSettings
        {
            Mode = "Hardware",
            Devices = { MakeDevice("SIM-LEFT", "USB-1", channels: MakeChannel(0)) }
        };

        var result = settings.ValidateConfiguration();

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("SIM-"));
    }

    [Fact]
    public void ValidateConfiguration_DuplicateChannelIndex_ReportsError()
    {
        var settings = new DriverSettings
        {
            Devices = { MakeDevice("SN-A", "USB-1", true, MakeChannel(0), MakeChannel(0)) }
        };

        var result = settings.ValidateConfiguration();

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("重复 ChannelIndex"));
    }

    [Fact]
    public void ValidateConfiguration_NoEnabledChannels_ReportsError()
    {
        var settings = new DriverSettings
        {
            Devices = { MakeDevice("SN-A", "USB-1", channels: MakeChannel(0, enabled: false)) }
        };

        var result = settings.ValidateConfiguration();

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("启用通道数为 0"));
    }

    [Fact]
    public void ValidateConfiguration_DeviceWithoutChannels_ReportsWarning()
    {
        var settings = new DriverSettings
        {
            Devices =
            {
                MakeDevice("SN-A", "USB-1"),
                MakeDevice("SN-B", "USB-2", channels: MakeChannel(0))
            }
        };

        var result = settings.ValidateConfiguration();

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("未配置任何 Channels"));
    }

    [Fact]
    public void ValidateConfiguration_EmptyUsbAddress_ReportsError()
    {
        var settings = new DriverSettings
        {
            Devices = { MakeDevice("SN-A", "", channels: MakeChannel(0)) }
        };

        var result = settings.ValidateConfiguration();

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("UsbAddress 为空"));
    }
}
