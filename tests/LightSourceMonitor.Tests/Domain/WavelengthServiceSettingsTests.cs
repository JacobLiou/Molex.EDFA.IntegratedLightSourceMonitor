using LightSourceMonitor.Models;
using Xunit;

namespace LightSourceMonitor.Tests.Domain;

public class WavelengthServiceSettingsTests
{
    [Fact]
    public void GetEffectiveTimeoutMs_PrefersTimeoutMs_WhenPositive()
    {
        var settings = new WavelengthServiceSettings { TimeoutMs = 5000, Timeout = 3000 };

        Assert.Equal(5000, settings.GetEffectiveTimeoutMs());
    }

    [Fact]
    public void GetEffectiveTimeoutMs_FallsBackToLegacyTimeout_WhenTimeoutMsNotPositive()
    {
        var settings = new WavelengthServiceSettings { TimeoutMs = 0, Timeout = 3000 };

        Assert.Equal(3000, settings.GetEffectiveTimeoutMs());
    }

    [Fact]
    public void ResolveChannelSpec_ExactChannelIndexWins()
    {
        var settings = new WavelengthServiceSettings
        {
            ChannelSpecs =
            {
                new WavelengthServiceChannelSpec { ChannelIndex = 0, ChannelName = "CH1", SpecWavelengthNm = 1310 },
                new WavelengthServiceChannelSpec { ChannelIndex = 2, ChannelName = "CH3", SpecWavelengthNm = 1550 },
                new WavelengthServiceChannelSpec { ChannelIndex = 4, ChannelName = "CH5", SpecWavelengthNm = 1570 }
            }
        };

        var spec = settings.ResolveChannelSpec(2);

        Assert.NotNull(spec);
        Assert.Equal("CH3", spec.ChannelName);
        Assert.Equal(1550, spec.SpecWavelengthNm);
    }

    [Fact]
    public void ResolveChannelSpec_PositionalFallback_WhenNoExactMatch()
    {
        var settings = new WavelengthServiceSettings
        {
            ChannelSpecs =
            {
                new WavelengthServiceChannelSpec { ChannelIndex = 0, ChannelName = "CH1", SpecWavelengthNm = 1310 },
                new WavelengthServiceChannelSpec { ChannelIndex = 2, ChannelName = "CH3", SpecWavelengthNm = 1550 },
                new WavelengthServiceChannelSpec { ChannelIndex = 4, ChannelName = "CH5", SpecWavelengthNm = 1570 }
            }
        };

        // 无 ChannelIndex==1 的 spec，按位置回退到 list[1]（即 ChannelIndex=2 的 CH3）
        var spec = settings.ResolveChannelSpec(1);

        Assert.NotNull(spec);
        Assert.Equal("CH3", spec.ChannelName);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public void ResolveChannelSpec_OutOfRange_ReturnsNull(int channelIndex)
    {
        var settings = new WavelengthServiceSettings
        {
            ChannelSpecs =
            {
                new WavelengthServiceChannelSpec { ChannelIndex = 0 },
                new WavelengthServiceChannelSpec { ChannelIndex = 2 }
            }
        };

        Assert.Null(settings.ResolveChannelSpec(channelIndex));
    }

    [Fact]
    public void ResolveChannelSpec_EmptyList_ReturnsNull()
    {
        var settings = new WavelengthServiceSettings();

        Assert.Null(settings.ResolveChannelSpec(0));
    }

    [Fact]
    public void GetEffectiveAlarmDeltaNm_UsesSpecValue_WhenPositive()
    {
        var settings = new WavelengthServiceSettings { DefaultWavelengthAlarmDeltaNm = 0.08 };
        var spec = new WavelengthServiceChannelSpec { AlarmDeltaNm = 0.1 };

        Assert.Equal(0.1, settings.GetEffectiveAlarmDeltaNm(spec));
    }

    [Fact]
    public void GetEffectiveAlarmDeltaNm_FallsBackToDefault_WhenSpecZero()
    {
        var settings = new WavelengthServiceSettings { DefaultWavelengthAlarmDeltaNm = 0.08 };
        var spec = new WavelengthServiceChannelSpec { AlarmDeltaNm = 0 };

        Assert.Equal(0.08, settings.GetEffectiveAlarmDeltaNm(spec));
    }

    [Fact]
    public void GetEffectiveAlarmDeltaNm_FallsBackTo005_WhenBothUnset()
    {
        var settings = new WavelengthServiceSettings { DefaultWavelengthAlarmDeltaNm = 0 };
        var spec = new WavelengthServiceChannelSpec { AlarmDeltaNm = 0 };

        Assert.Equal(0.05, settings.GetEffectiveAlarmDeltaNm(spec));
    }

    [Fact]
    public void ValidateConfiguration_SocketWithoutHost_ReportsError()
    {
        var settings = new WavelengthServiceSettings { Mode = "Socket", Host = "", Port = 8003, IsSimulated = false };

        var result = settings.ValidateConfiguration();

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Host"));
    }

    [Fact]
    public void ValidateConfiguration_SocketWithoutPort_ReportsError()
    {
        var settings = new WavelengthServiceSettings { Mode = "Socket", Host = "172.16.148.124", Port = 0, IsSimulated = false };

        var result = settings.ValidateConfiguration();

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Port"));
    }

    [Fact]
    public void ValidateConfiguration_SocketWithSimulatedFlag_ReportsWarningButValid()
    {
        var settings = new WavelengthServiceSettings { Mode = "Socket", Host = "172.16.148.124", Port = 8003, IsSimulated = true };

        var result = settings.ValidateConfiguration();

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("IsSimulated"));
    }

    [Fact]
    public void ValidateConfiguration_SimulatedComWithoutComPort_ReportsWarning()
    {
        var settings = new WavelengthServiceSettings { Mode = "SimulatedCom", ComPort = "" };

        var result = settings.ValidateConfiguration();

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("ComPort"));
    }

    [Fact]
    public void ValidateConfiguration_UnknownMode_ReportsWarning()
    {
        var settings = new WavelengthServiceSettings { Mode = "COM" };

        var result = settings.ValidateConfiguration();

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("非标准值"));
    }

    [Fact]
    public void ValidateConfiguration_ValidSocket_NoIssues()
    {
        var settings = new WavelengthServiceSettings { Mode = "Socket", Host = "172.16.148.124", Port = 8003, IsSimulated = false };

        var result = settings.ValidateConfiguration();

        Assert.True(result.IsValid);
        Assert.Empty(result.Warnings);
    }
}
