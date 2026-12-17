using System.Net;
using System.Net.Sockets;
using LightSourceMonitor.Drivers;
using LightSourceMonitor.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Drivers;

/// <summary>
/// WavelengthServiceDriver 真实模式（IsSimulated=false）的数据可信性契约（设备通讯与稳定性.md 缺口 B）：
/// 断线且重连失败时返回 null（不返回随机模拟数据），并按退避窗口自愈重连（缺口 C）。
/// </summary>
public class WavelengthServiceDriverTests
{
    /// <summary>取一个当前无监听的回环端口（连接将被立即拒绝，快速失败不依赖超时）。</summary>
    private static int GetUnusedLoopbackPort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static WavelengthServiceDriver CreateDriver(int port) =>
        new(NullLogger<WavelengthServiceDriver>.Instance,
            Options.Create(new WavelengthServiceSettings
            {
                IsSimulated = false,
                Host = "127.0.0.1",
                Port = port,
                TimeoutMs = 500
            }));

    [Fact]
    public async Task HardwareMode_NotConnected_ReturnsNull_NotFakeData()
    {
        using var driver = CreateDriver(GetUnusedLoopbackPort());

        var result = await driver.GetWavelengthAsync("DEV", 0);

        // 断线不出假数据：null 而非随机波长
        Assert.Null(result);
        Assert.False(driver.IsConnected);
    }

    [Fact]
    public async Task ReconnectFailure_BackoffWindow_SecondCallStillNullWithoutThrowing()
    {
        using var driver = CreateDriver(GetUnusedLoopbackPort());

        // 第一次调用：发起重连尝试（失败，进入退避窗口）
        Assert.Null(await driver.GetWavelengthAsync("DEV", 0));
        // 窗口内第二次调用：直接返回 null，不再发起连接（退避），也不抛异常
        Assert.Null(await driver.GetWavelengthAsync("DEV", 1));
        Assert.False(driver.IsConnected);
    }

    [Fact]
    public async Task SimulatedMode_StillReturnsData_AfterRealModeContract()
    {
        // 显式模拟模式不受影响（驱动双模式红线）
        using var driver = new WavelengthServiceDriver(
            NullLogger<WavelengthServiceDriver>.Instance,
            Options.Create(new WavelengthServiceSettings { IsSimulated = true }));

        await driver.ConnectAsync("any", 8003);
        var result = await driver.GetWavelengthAsync("DEV", 0);

        Assert.NotNull(result);
    }
}
