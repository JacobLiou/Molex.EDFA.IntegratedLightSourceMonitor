namespace LightSourceMonitor.Services.Diagnostics;

public interface IDeviceDiagnosticsService
{
    /// <summary>
    /// 运行完整设备诊断：环境扫描 → 配置预检 → 逐设备探测（枚举→打开→初始化→读取）。
    /// 诊断期间临时暂停采集（设备互斥），结束后在 finally 中自动恢复。
    /// 诊断使用自建驱动实例，不与采集循环共享句柄。
    /// </summary>
    Task<DiagnosticsReport> RunDiagnosticsAsync(CancellationToken cancellationToken = default);

    /// <summary>扫描可发现的设备（PD USB 实例 + 系统 COM 口），只枚举不打开。</summary>
    Task<List<DiscoveredDevice>> DiscoverDevicesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 根据选中的发现设备生成 Driver.Devices JSON 配置片段。
    /// 片段由人工粘贴到 appsettings.json 确认，程序不直接改写配置文件。
    /// </summary>
    string BuildDevicesConfigSnippet(IEnumerable<DiscoveredDevice> selectedDevices);
}
