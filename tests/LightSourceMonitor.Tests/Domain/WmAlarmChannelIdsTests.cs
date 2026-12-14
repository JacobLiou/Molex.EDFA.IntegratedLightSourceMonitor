using LightSourceMonitor.Models;
using Xunit;

namespace LightSourceMonitor.Tests.Domain;

public class WmAlarmChannelIdsTests
{
    [Fact]
    public void Encode_MapsIndexToNegativeIds()
    {
        Assert.Equal(-900_000, WmAlarmChannelIds.Encode(0));
        Assert.Equal(-900_005, WmAlarmChannelIds.Encode(5));
        Assert.Equal(-900_063, WmAlarmChannelIds.Encode(63));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(32)]
    [InlineData(63)]
    public void TryDecode_RoundTripsValidIndex(int index)
    {
        var id = WmAlarmChannelIds.Encode(index);

        Assert.True(WmAlarmChannelIds.TryDecode(id, out var decoded));
        Assert.Equal(index, decoded);
    }

    [Theory]
    [InlineData(-900_064)]  // 超出 64 路
    [InlineData(-899_999)]  // 未落入保留区间
    [InlineData(12345)]     // 普通 PD 通道 id
    [InlineData(0)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void TryDecode_RejectsNonReservedIds(int channelId)
    {
        Assert.False(WmAlarmChannelIds.TryDecode(channelId, out _));
    }

    [Fact]
    public void TryDecode_OutputsZero_OnFailure()
    {
        WmAlarmChannelIds.TryDecode(12345, out var decoded);

        Assert.Equal(0, decoded);
    }

    [Theory]
    [InlineData(-900_000, true)]
    [InlineData(-900_063, true)]
    [InlineData(-900_064, false)]
    [InlineData(-899_999, false)]
    [InlineData(42, false)]
    public void IsWavelengthServiceAlarm_MatchesReservedRange(int channelId, bool expected)
    {
        Assert.Equal(expected, WmAlarmChannelIds.IsWavelengthServiceAlarm(channelId));
    }
}
