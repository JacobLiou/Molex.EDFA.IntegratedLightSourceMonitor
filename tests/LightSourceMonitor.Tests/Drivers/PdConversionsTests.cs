using LightSourceMonitor.Drivers;
using Xunit;

namespace LightSourceMonitor.Tests.Drivers;

/// <summary>PD 阵列数值换算（README 点名「PD raw → dBm 换算」）。</summary>
public class PdConversionsTests
{
    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(100, 1.0)]
    [InlineData(-12345, -123.45)]
    [InlineData(32767, 327.67)]
    [InlineData(-32768, -327.68)]
    public void RawToDbm_DividesBy100(int raw, double expectedDbm)
    {
        Assert.Equal(expectedDbm, PdConversions.RawToDbm((short)raw), 3);
    }

    [Fact]
    public void RawToDbm_MatchesDriverConversionSemantics()
    {
        // 与 PdArrayDriver.GetActualPower 的字节序解析语义一致：
        // buffer 中两个 little-endian 字节组成的有符号 int16 再除以 100
        var buffer = new byte[] { 0xC4, 0xCF }; // 0xCFC4 little-endian → -12348
        var raw = BitConverter.ToInt16(buffer, 0);

        Assert.Equal(-123.48, PdConversions.RawToDbm(raw), 3);
    }

    [Fact]
    public void TryParsePdCount_ParsesCount()
    {
        Assert.True(PdConversions.TryParsePdCountFromMfgText("MFG INFO\nPD Count: 32\nHW v1.2", out var count));
        Assert.Equal(32, count);
    }

    [Theory]
    [InlineData("pd count : 16")]
    [InlineData("PD  Count:16")]
    [InlineData("前缀无关 PD Count: 8 后缀无关")]
    public void TryParsePdCount_ToleratesCaseAndSpacing(string text)
    {
        Assert.True(PdConversions.TryParsePdCountFromMfgText(text, out var count));
        Assert.Equal(text.Contains("16") ? 16 : text.Contains("8") ? 8 : 0, count);
    }

    [Fact]
    public void TryParsePdCount_ClampsTo33()
    {
        Assert.True(PdConversions.TryParsePdCountFromMfgText("PD Count: 64", out var count));
        Assert.Equal(33, count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no pd count here")]
    [InlineData("PD Count: 0")]
    [InlineData("PD Count: -5")]
    [InlineData("PD Count: abc")]
    public void TryParsePdCount_MissingOrInvalid_Fails(string text)
    {
        Assert.False(PdConversions.TryParsePdCountFromMfgText(text, out _));
    }
}
