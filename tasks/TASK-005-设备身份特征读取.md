# TASK-005 设备身份特征读取（SN 等）

> 状态：done（真机验证：COM11 实际 WBA 读出 Nistica/SN=Z021E60181/FW=7.10.6，向导配置直接采用物理 SN） ｜ 来源：演进日志 #16

## 目标

精确告诉客户"哪个出问题"——告警可寻址到物理实体。三类设备建立身份特征读取：

| 设备 | 身份来源 | 实现 |
|---|---|---|
| **WBA** | 串口组码 0x06 `read_ModuleInfo`（厂商 2026-12-22 给定）：vendor;PN;SN;FW;HW | `WbaDriver.ReadModuleInfo()`（等 1s，ASCII 长报文） |
| **PD** | USB 描述符（libusbK 枚举免费带出）+ MFG 全文（0xFF01） | `PdArrayDriver.EnumerateIdentities()` / `UsbSerialNumber` / `MfgText` |
| **WM** | 配置身份（QueryDeviceId）——WM↔PD 一一对应（用户确认），无需独立物理身份体系 | 无改动 |

## 设计决策

- **配置身份 = 物理身份**：接入向导生成的配置，DeviceSN 优先用物理 SN（WBA 模块信息 SN / PD USB 序列号），读不到回退编号（PD-001/WBA-001）。收益：换 COM 口/USB 口 SN 不变 → 数据连续性不破坏；配置↔物理一一对应，不再有"配置说 COM3=WBA-001 但接的是另一台"的歧义。
- **MFG 全文存档进诊断报告**：此前只进 30 天滚动日志，追查无据（讨论结论）。
- **模块信息读取失败不阻断**：诊断/扫描的主职责是遥测连通性，身份是增强信息——失败降级为"模块信息读取失败"标注。
- **SN 清洗**：只保留字母数字与 `-_.`，防文件系统/配置不友好字符。

## 接线点

| 场景 | 效果 |
|---|---|
| `--scan` / 设置页扫描 | WBA 描述显示"已识别为 WBA（Nistica，SN=Z021E60181，FW=7.10.6）"；PD 显示"PD 阵列（N 通道，USB SN=xxx）" |
| 生成接入配置 | DeviceSN = 物理 SN（见上） |
| `--diag` 诊断报告 | WBA Details 首行"模块信息: vendor / PN / SN / FW / HW"；PD Details 带 USB 序列号 + MFG 全文 |
| scan-*.json | DiscoveredDevice 序列化含 WbaModuleInfo / PdUsbIdentity 完整字段 |

## 文件清单

- `Models/DeviceIdentity.cs`：`WbaModuleInfo` / `PdUsbIdentity` record
- `Drivers/WbaFrame.cs`：`TryParseModuleInfo`（DD01 头/状态位/ASCII 分号 5 段/尾部 3 字节剥离）
- `Drivers/WbaDriver.cs`：`ReadModuleInfo()`（1s 等待）+ `SendCommand` 支持可变读延迟
- `Drivers/ILightSourceDriver.cs` / `WbaDriver` / `FakeWbaDriver`：`IWbaDriver.ReadModuleInfo()`
- `Drivers/PdArrayDriver.cs`：`EnumerateIdentities()`、`UsbSerialNumber`、`MfgText`
- `Services/Diagnostics/DiagnosticsModels.cs`：`DiscoveredDevice` 增 `WbaModuleInfo` / `PdUsbIdentity`
- `Services/Diagnostics/DeviceDiagnosticsService.cs`：扫描/诊断/向导三处接线 + `SanitizeDeviceSn`
- 词典：`Diag.WbaModuleInfo` / `Diag.IsWbaWithInfo` / `Diag.PdDiscoveredWithIdentity` / `Diag.PdUsbSn` / `Diag.PdMfgText` 等中英各 7 键
- 测试：`WbaFrameTests` +6（模块信息解析：正常/字段 Trim/字段不足/错误状态/帧尾错误/过短）

## 验收证据

- `dotnet test`：235/235 全绿（+6 模块信息解析）
- **真机验证**（2026-12-22，COM11 实际 WBA）：`--scan` 读出 `vendor=Nistica, PN=FFBB-C58L000-4NK, SN=Z021E60181, FW=7.10.6, HW=11.1.0`；向导配置片段 DeviceSN=Z021E60181
- 遥测读取链路不受影响（模块信息失败仅降级标注）

## 后续（登记于 TODO 候选池，按需启动）

- `DeviceAssets` 资产档案表（DB：逻辑 SN ↔ 物理 SN/PN/FW/HW + 绑定/变更历史）——启动校验 SN 变化 = 设备更换检测，为抖动基线学习铺路（基线绑定物理 SN）
- 告警/邮件输出升级为故障工单格式（带设备物理身份）
- WM 的 UDL 引擎侧 IDN 能力确认（真机联调时，TASK-001 清单）
