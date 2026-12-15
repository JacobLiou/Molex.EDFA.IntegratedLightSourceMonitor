using LightSourceMonitor.Drivers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

/// <summary>
/// WBA 设备管理器多设备隔离与重连语义测试。
/// 回归背景：多设备曾共享单例 WbaDriver（仅一个串口字段），第二周期起各设备从最后一次
/// Open 的串口读数导致数据互串（见 docs/architecture/设备通讯与稳定性.md 缺口 A）。
/// </summary>
public class WbaDeviceManagerTests
{
    private static WbaDeviceSettings Settings(string sn, string port, bool enabled = true) =>
        new() { DeviceSN = sn, ComPort = port, Enabled = enabled };

    [Fact]
    public void MultiDevice_EachReadsOwnDriver_NoCrossTalk()
    {
        var driverA = new FakeWbaDriver { TelemetryTag = 111 };
        var driverB = new FakeWbaDriver { TelemetryTag = 222 };
        var queue = new Queue<FakeWbaDriver>([driverA, driverB]);
        using var manager = new WbaDeviceManager(() => queue.Dequeue(), NullLogger<WbaDeviceManager>.Instance);

        manager.ConfigureDevices([Settings("WBA-A", "COM3"), Settings("WBA-B", "COM4")]);

        Assert.True(manager.TryReadTelemetry("WBA-A", out var a));
        Assert.True(manager.TryReadTelemetry("WBA-B", out var b));
        Assert.Equal(111, a!.AtmospherePressure);
        Assert.Equal(222, b!.AtmospherePressure);
        Assert.Equal("COM3", driverA.LastOpenedPort);
        Assert.Equal("COM4", driverB.LastOpenedPort);

        // 连续多周期：A 永远读 A 驱动（旧 bug 在第二周期起 A 会从 COM4 读数）
        for (var i = 0; i < 3; i++)
        {
            Assert.True(manager.TryReadTelemetry("WBA-A", out var againA));
            Assert.True(manager.TryReadTelemetry("WBA-B", out var againB));
            Assert.Equal(111, againA!.AtmospherePressure);
            Assert.Equal(222, againB!.AtmospherePressure);
        }

        // 已连接设备不重复 Open
        Assert.Equal(1, driverA.OpenCallCount);
        Assert.Equal(1, driverB.OpenCallCount);
    }

    [Fact]
    public void ReadFailure_MarksDisconnected_RetriesOpenNextRead()
    {
        var driver = new FakeWbaDriver();
        using var manager = new WbaDeviceManager(() => driver, NullLogger<WbaDeviceManager>.Instance);
        manager.ConfigureDevices([Settings("WBA-A", "COM3")]);

        driver.ReadFails = true;
        Assert.False(manager.TryReadTelemetry("WBA-A", out var failed));
        Assert.Null(failed);
        Assert.False(manager.ConnectionStates["WBA-A"]);

        driver.ReadFails = false;
        Assert.True(manager.TryReadTelemetry("WBA-A", out var ok));
        Assert.NotNull(ok);
        Assert.Equal(2, driver.OpenCallCount); // 失败置离线后自动重开
    }

    [Fact]
    public void OpenFailure_ReportsDisconnected()
    {
        var driver = new FakeWbaDriver { OpenResult = false };
        using var manager = new WbaDeviceManager(() => driver, NullLogger<WbaDeviceManager>.Instance);
        manager.ConfigureDevices([Settings("WBA-A", "COM3")]);

        Assert.False(manager.TryReadTelemetry("WBA-A", out _));
        Assert.False(manager.AnyConnected);
    }

    [Fact]
    public void CloseAll_ClosesEveryDriver_AndKeepsContexts()
    {
        var driverA = new FakeWbaDriver();
        var driverB = new FakeWbaDriver();
        var queue = new Queue<FakeWbaDriver>([driverA, driverB]);
        using var manager = new WbaDeviceManager(() => queue.Dequeue(), NullLogger<WbaDeviceManager>.Instance);
        manager.ConfigureDevices([Settings("WBA-A", "COM3"), Settings("WBA-B", "COM4")]);
        manager.TryReadTelemetry("WBA-A", out _);
        manager.TryReadTelemetry("WBA-B", out _);

        manager.CloseAll();

        Assert.Equal(1, driverA.CloseCallCount);
        Assert.Equal(1, driverB.CloseCallCount);
        Assert.False(manager.AnyConnected);
        Assert.Equal(2, manager.ConnectionStates.Count); // 上下文保留，供 Stop→Start 重启采集复用
    }

    [Fact]
    public void TryReconnect_WhileConnected_DoesNotReopen()
    {
        var driver = new FakeWbaDriver();
        using var manager = new WbaDeviceManager(() => driver, NullLogger<WbaDeviceManager>.Instance);
        manager.ConfigureDevices([Settings("WBA-A", "COM3")]);
        manager.TryReadTelemetry("WBA-A", out _);

        Assert.True(manager.TryReconnect("WBA-A"));
        Assert.Equal(1, driver.OpenCallCount);
    }

    [Fact]
    public void DisabledDevices_AreSkipped()
    {
        var driver = new FakeWbaDriver();
        using var manager = new WbaDeviceManager(() => driver, NullLogger<WbaDeviceManager>.Instance);
        manager.ConfigureDevices([Settings("WBA-A", "COM3", enabled: false)]);

        Assert.Empty(manager.ConnectionStates);
        Assert.False(manager.TryReadTelemetry("WBA-A", out _));
    }
}
