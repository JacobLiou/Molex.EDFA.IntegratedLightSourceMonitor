using LightSourceMonitor.Drivers;
using Xunit;

namespace LightSourceMonitor.Tests.Drivers;

/// <summary>
/// WBA `DD` 帧解析与 XOR 校验（README / 验证策略点名优先覆盖项）。
/// 指令基准来自 knowledge/domain/WBA指令.txt（Bridgewater 参考实现）：
/// 请求帧 dd 01 b2..b7 ck dd 02，ck = XOR(b2..b7)。
/// </summary>
public class WbaFrameTests
{
    public static readonly string[] AllRequestCommands =
    [
        // 4 路温度（Case / Switch / Board / Lid）
        "dd 01 01 05 02 96 03 00 93 dd 02",
        "dd 01 01 05 02 96 01 00 91 dd 02",
        "dd 01 01 05 02 96 02 00 92 dd 02",
        "dd 01 01 05 02 96 04 00 94 dd 02",
        // 4 路电压
        "dd 01 01 05 02 97 01 00 90 dd 02",
        "dd 01 01 05 02 97 02 00 93 dd 02",
        "dd 01 01 05 02 97 03 00 92 dd 02",
        "dd 01 01 05 02 97 04 00 95 dd 02",
        // 大气压
        "dd 01 01 05 02 98 01 00 9f dd 02"
    ];

    [Fact]
    public void AllNineBuiltInCommands_PassChecksum()
    {
        Assert.All(AllRequestCommands, cmd => Assert.True(WbaFrame.VerifyRequestChecksum(cmd), $"指令校验失败: {cmd}"));
    }

    [Fact]
    public void VerifyChecksum_CorruptedChecksumByte_Fails()
    {
        // 篡改校验字节：93 → 94
        Assert.False(WbaFrame.VerifyRequestChecksum("dd 01 01 05 02 96 03 00 94 dd 02"));
    }

    [Fact]
    public void VerifyChecksum_CorruptedPayloadByte_Fails()
    {
        // 篡改子命令字节：96 → 97（校验和不再匹配）
        Assert.False(WbaFrame.VerifyRequestChecksum("dd 01 01 05 02 97 03 00 93 dd 02"));
    }

    [Theory]
    [InlineData("dd 01 01 05 02 96 03 00 93 dd")]        // 缺尾
    [InlineData("01 01 05 02 96 03 00 93 dd 02")]        // 缺帧头
    [InlineData("dd 01 01 05 02 96 03 00 93 dd 03")]      // 尾字节错误
    [InlineData("dd 01 01 05 02 96 03 93 dd 02")]        // 长度不对
    [InlineData("")]                                       // 空串
    public void VerifyChecksum_MalformedFrame_Fails(string command)
    {
        Assert.False(WbaFrame.VerifyRequestChecksum(command));
    }

    [Fact]
    public void HexStringToBytes_ParsesSpaceSeparatedHex()
    {
        var bytes = WbaFrame.HexStringToBytes("dd 01 0A");

        Assert.Equal(new byte[] { 0xDD, 0x01, 0x0A }, bytes);
    }

    [Fact]
    public void HexStringToBytes_InvalidToken_ReturnsEmpty()
    {
        Assert.Empty(WbaFrame.HexStringToBytes("dd zz 02"));
    }

    [Fact]
    public void BytesToHexString_RoundTripsWithHexStringToBytes()
    {
        var bytes = WbaFrame.HexStringToBytes(AllRequestCommands[0]);

        Assert.Equal("DD0101050296030093DD02", WbaFrame.BytesToHexString(bytes));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0x7FFF, 32767)]
    [InlineData(0x8000, -32768)]
    [InlineData(0xFFFF, -1)]
    [InlineData(0xFF9C, -100)]
    public void ToSignedInt16_ConvertsUnsignedToSigned(int value, short expected)
    {
        Assert.Equal(expected, WbaFrame.ToSignedInt16(value));
    }

    [Fact]
    public void TryParseValue_ExtractsSignedInt16AtPosition1014()
    {
        // 响应格式：DD 01 01 05 [状态:1字节] [数值:2字节] DD 02（十六进制串 [8:10]=状态、[10:14]=数值）
        // FF9C → -100（温度 ×0.1 → -10.0℃，对齐 legacy Python: 0.1 * toyoufuhao(int("FF9C",16),16)）
        var response = "DD01010500FF9CDD02";

        Assert.True(WbaFrame.TryParseValue(response, out var value));
        Assert.Equal(-100, value);
    }

    [Fact]
    public void TryParseValue_PositiveValue()
    {
        var response = "DD0101050000C8DD02"; // 00C8 = 200 → 电压 ×0.01 → 2.00V

        Assert.True(WbaFrame.TryParseValue(response, out var value));
        Assert.Equal(200, value);
    }

    [Theory]
    [InlineData("DD0101")]            // 过短
    [InlineData("DD01010500ZZFFDD")]  // [10:14] 非法十六进制
    public void TryParseValue_MalformedResponse_Fails(string response)
    {
        Assert.False(WbaFrame.TryParseValue(response, out _));
    }

    [Fact]
    public void TryGetStatusOk_ZeroMeansOk()
    {
        Assert.True(WbaFrame.TryGetStatusOk("DD01010500FF9CDD02", out var ok));
        Assert.True(ok);
    }

    [Fact]
    public void TryGetStatusOk_NonZeroMeansError()
    {
        Assert.True(WbaFrame.TryGetStatusOk("DD01010501FF9CDD02", out var ok));
        Assert.False(ok);
    }

    [Fact]
    public void TryGetStatusOk_TooShort_ReturnsFalse()
    {
        Assert.False(WbaFrame.TryGetStatusOk("DD01", out _));
    }

    // ── 模块信息解析（组码 0x06，2026-12-22 厂商给定：vendor;PN;SN;FW;HW ASCII 分号分隔）──

    /// <summary>构造模拟模块信息响应：DD01 + 3 字节头 + 状态 00 + ASCII 负载 + 校验 + DD02。</summary>
    private static string BuildModuleInfoResponse(string payloadText)
    {
        var payloadHex = string.Concat(System.Text.Encoding.ASCII.GetBytes(payloadText).Select(b => b.ToString("X2")));
        return "DD01" + "0105" + "00" + payloadHex + "FF" + "DD02";
    }

    [Fact]
    public void TryParseModuleInfo_ValidResponse_ParsesFiveFields()
    {
        var response = BuildModuleInfoResponse("Bridgewater;WBA-2000;SN-2024-0117;1.2.3;HW-B");

        Assert.True(WbaFrame.TryParseModuleInfo(response, out var info));
        Assert.NotNull(info);
        Assert.Equal("Bridgewater", info.Vendor);
        Assert.Equal("WBA-2000", info.PartNumber);
        Assert.Equal("SN-2024-0117", info.SerialNumber);
        Assert.Equal("1.2.3", info.FirmwareVersion);
        Assert.Equal("HW-B", info.HardwareVersion);
    }

    [Fact]
    public void TryParseModuleInfo_TrimsWhitespaceInFields()
    {
        var response = BuildModuleInfoResponse(" Vendor ;PN-1; SN-9 ; FW1 ; HW-A ");

        Assert.True(WbaFrame.TryParseModuleInfo(response, out var info));
        Assert.Equal("Vendor", info!.Vendor);
        Assert.Equal("SN-9", info.SerialNumber);
    }

    [Fact]
    public void TryParseModuleInfo_TooFewFields_ReturnsFalse()
    {
        Assert.False(WbaFrame.TryParseModuleInfo(BuildModuleInfoResponse("only;three;fields"), out _));
    }

    [Fact]
    public void TryParseModuleInfo_ErrorStatus_ReturnsFalse()
    {
        var payloadHex = string.Concat(System.Text.Encoding.ASCII.GetBytes("a;b;c;d;e").Select(b => b.ToString("X2")));
        var response = "DD01" + "0105" + "01" + payloadHex + "FF" + "DD02";

        Assert.False(WbaFrame.TryParseModuleInfo(response, out _));
    }

    [Fact]
    public void TryParseModuleInfo_WrongFrameTail_ReturnsFalse()
    {
        var response = BuildModuleInfoResponse("a;b;c;d;e").Replace("DD02", "EE02");

        Assert.False(WbaFrame.TryParseModuleInfo(response, out _));
    }

    [Fact]
    public void TryParseModuleInfo_TooShort_ReturnsFalse()
    {
        Assert.False(WbaFrame.TryParseModuleInfo("DD0101050100", out _));
    }
}
