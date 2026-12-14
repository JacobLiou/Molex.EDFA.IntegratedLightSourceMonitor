using LightSourceMonitor.Drivers;
using LightSourceMonitor.Models;

namespace LightSourceMonitor.Tests.TestHelpers;

/// <summary>可脚本化的 IPdArrayDriver 假实现，用于 PdDriverManager 状态机测试。</summary>
public sealed class FakePdArrayDriver : IPdArrayDriver
{
    public bool OpenResult { get; set; } = true;
    public bool InitializeResult { get; set; } = true;
    public double[]? PowersResult { get; set; } = new double[33];

    public string? OpenArgument { get; private set; }
    public int OpenCallCount { get; private set; }
    public int InitializeCallCount { get; private set; }
    public int CloseCallCount { get; private set; }
    public int DisposeCallCount { get; private set; }
    public Exception? ThrowOnOpen { get; set; }

    public bool IsOpen { get; private set; }
    public string DeviceSN { get; private set; } = "";

    public bool Open(string instanceIdSubstring)
    {
        OpenArgument = instanceIdSubstring;
        OpenCallCount++;
        if (ThrowOnOpen != null)
            throw ThrowOnOpen;
        IsOpen = OpenResult;
        DeviceSN = $"FAKE-{instanceIdSubstring}";
        return OpenResult;
    }

    public bool Initialize()
    {
        InitializeCallCount++;
        return InitializeResult;
    }

    public double[]? GetActualPower(int channelCount = 33) => PowersResult;

    public WbaTelemetrySnapshot? GetWbaTelemetry() => null;

    public void Close()
    {
        CloseCallCount++;
        IsOpen = false;
    }

    public void Dispose()
    {
        DisposeCallCount++;
    }
}
