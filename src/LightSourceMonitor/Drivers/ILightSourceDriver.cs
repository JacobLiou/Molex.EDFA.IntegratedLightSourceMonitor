using LightSourceMonitor.Models;

namespace LightSourceMonitor.Drivers;

public interface IPdArrayDriver : IDisposable
{
    bool IsOpen { get; }
    string DeviceSN { get; }
    bool Open(string instanceIdSubstring);
    bool Initialize();
    double[]? GetActualPower(int channelCount = 33);
    WbaTelemetrySnapshot? GetWbaTelemetry();
    void Close();
}

/// <summary>WBA 串口驱动抽象：使 WbaDeviceManager 可按设备持有独立实例并可测试（对齐 IPdArrayDriver 模式）。</summary>
public interface IWbaDriver : IDisposable
{
    bool IsOpen { get; }
    bool Open(string comPort);
    WbaTelemetrySnapshot? ReadTelemetry(string deviceSn);

    /// <summary>读取模块信息（组码 0x06：vendor;PN;SN;FW;HW）——物理身份锚点。失败返回 null 不抛异常。</summary>
    WbaModuleInfo? ReadModuleInfo();

    void Close();
}

public interface IWavelengthMeterDriver : IDisposable
{
    bool IsInitialized { get; }
    bool Init(string configXmlPath);
    bool SetParameters(int chIndex, int wlUnit, double startWl, double stopWl, double peakExcursion, double peakThreshold);
    bool ExecuteSingleSweep(int chIndex);
    (double[] wavelengths, double[] powers, int count)? GetResult(int chIndex);
    void Close();
}

public interface IWavelengthServiceDriver : IDisposable
{
    bool IsConnected { get; }
    Task<bool> ConnectAsync(string host, int port);
    Task<bool> DisconnectAsync();

    /// <summary>
    /// 查询一路波长。返回 null = 本次无有效读数（真实驱动断线且重连失败 / 读失败 / 解析失败）——
    /// 上层必须标记 IsValid=false，不得以任何默认值或模拟数据替代（数据可信红线）。
    /// 显式模拟模式（SimulatedCom / IsSimulated）返回模拟数据。
    /// </summary>
    Task<(double Wavelength, double Power)?> GetWavelengthAsync(string deviceId, int channelIndex);
}
