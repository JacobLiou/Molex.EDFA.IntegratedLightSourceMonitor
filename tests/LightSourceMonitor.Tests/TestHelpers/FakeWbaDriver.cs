using LightSourceMonitor.Drivers;
using LightSourceMonitor.Models;

namespace LightSourceMonitor.Tests.TestHelpers;

/// <summary>可脚本化的 WBA 驱动假实现（多设备隔离与重连语义测试）。</summary>
public sealed class FakeWbaDriver : IWbaDriver
{
    /// <summary>Open 返回值（模拟串口打开失败）。</summary>
    public bool OpenResult { get; set; } = true;

    /// <summary>ReadTelemetry 返回 null（模拟读失败）。</summary>
    public bool ReadFails { get; set; }

    /// <summary>遥测标记值：用于区分数据来自哪个驱动实例（隔离断言）。</summary>
    public double TelemetryTag { get; set; } = 1.0;

    public int OpenCallCount { get; private set; }
    public int CloseCallCount { get; private set; }
    public string? LastOpenedPort { get; private set; }
    public string? LastReadDeviceSn { get; private set; }

    public bool IsOpen => OpenCallCount > CloseCallCount;

    public bool Open(string comPort)
    {
        OpenCallCount++;
        LastOpenedPort = comPort;
        return OpenResult;
    }

    public WbaTelemetrySnapshot? ReadTelemetry(string deviceSn)
    {
        LastReadDeviceSn = deviceSn;
        if (ReadFails)
            return null;

        return new WbaTelemetrySnapshot
        {
            DeviceSN = deviceSn,
            Timestamp = DateTime.Now,
            Temperatures = [0, 0, 0, 0],
            Voltages = [0, 0, 0, 0],
            AtmospherePressure = TelemetryTag
        };
    }

    /// <summary>模块信息返回值（null = 模拟读取失败）。</summary>
    public WbaModuleInfo? ModuleInfoResult { get; set; } = new("FakeVendor", "PN-001", "SN-FAKE-001", "1.0", "A");

    public WbaModuleInfo? ReadModuleInfo() => ModuleInfoResult;

    public void Close() => CloseCallCount++;

    public void Dispose()
    {
    }
}
