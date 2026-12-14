namespace LightSourceMonitor.Services.Diagnostics;

public interface IDeviceDiagnosticsService
{
    /// <summary>
    /// 运行完整设备诊断：环境扫描 → 配置预检 → 逐设备探测（枚举→打开→初始化→读取）。
    /// 诊断期间临时暂停采集（设备互斥），结束后在 finally 中自动恢复。
    /// 诊断使用自建驱动实例，不与采集循环共享句柄。
    /// </summary>
    Task<DiagnosticsReport> RunDiagnosticsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 扫描并识别设备：PD USB 枚举（含 MFG 通道数探测）+ COM 口 WBA 识别。
    /// 全程只读探测、即开即关，不长期占用设备。
    /// </summary>
    Task<List<DiscoveredDevice>> DiscoverDevicesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 根据选中的发现设备生成完整 Driver 节 JSON（Hardware 模式 + PD 设备含通道模板 + WBA 设备）。
    /// 生成后可直接编辑，再经 TryApplyDriverConfig 应用。
    /// </summary>
    string BuildDriverConfigSnippet(IEnumerable<DiscoveredDevice> selectedDevices);

    /// <summary>
    /// 应用接入配置：校验后写入 appsettings.Production.json（运行时覆盖 appsettings.json 的 Driver 节，
    /// 不改动手工维护的 appsettings.json），程序重启后生效。
    /// </summary>
    bool TryApplyDriverConfig(string driverConfigJson, out string error);

    /// <summary>是否存在向导生成的配置文件（appsettings.Production.json）。</summary>
    bool HasGeneratedConfig();

    /// <summary>撤销向导配置：删除 appsettings.Production.json，程序重启后恢复 appsettings.json 原配置。</summary>
    bool TryRemoveGeneratedConfig(out string message);
}
