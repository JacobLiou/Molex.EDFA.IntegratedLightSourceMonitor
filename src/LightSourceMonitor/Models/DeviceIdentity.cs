namespace LightSourceMonitor.Models;

/// <summary>
/// WBA 模块信息（串口组码 0x06 read_ModuleInfo，2026-12-22 厂商给定指令）。
/// 物理身份锚点：配置 DeviceSN 是人编的，SN/FW 是设备自报的——接入留档、
/// 设备更换检测（SN 变化）、固件审计（FW 变更可能改变噪声特性）都依赖它。
/// </summary>
public sealed record WbaModuleInfo(
    string Vendor,
    string PartNumber,
    string SerialNumber,
    string FirmwareVersion,
    string HardwareVersion);

/// <summary>
/// PD 阵列 USB 描述符身份（libusbK 枚举免费带出，零额外 IO）。
/// InstanceId 为物理唯一键（UsbAddress 匹配即用它）；SerialNumber 为 USB 序列号
/// （设备未提供时为 Windows 生成的唯一 ID）；Mfg/DeviceDesc 来自设备管理器信息。
/// </summary>
public sealed record PdUsbIdentity(
    string InstanceId,
    string SerialNumber,
    string Manufacturer,
    string Description);
