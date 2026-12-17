# 真机联调对照 — 同事 "Multi Wave Station Verify" 项目分析

> 对照对象：`legacy/Multi Wave Station Verify old/`（同事的 C# WinForms 工位验收工具，2024-01 真机运行）。
> 对照目的：真机联调（[TASK-001](../../tasks/TASK-001-真实硬件模式联调与稳定性验证.md)）前确认我们的驱动是否缺东西、同事的调通结论可否采信。
> 结论基线：2026-12-16 代码级核实。

---

## 一、同事项目定性（代码核实）

- **性质**：光源工位**验收测试工具**（WinForms + BackgroundWorker，分钟~小时级一次性测试），不是 7×24 监控——与我们监控系统的定位互补而非重复。
- **设备覆盖**：全部走 UDL2_Server COM（`COMReference` + tlbimp 强类型互操作 `UDL2_ServerLib`，GUID `{F318EABB-DCD0-47C1-A93D-AA9AE9440CF0}`）：
  - `UDL2_WM` 波长计（AQ6150，GPIB）——**与我们监控的 WM 对应**
  - `UDL2_OSA` 光谱分析仪、`UDL2_OPM` 光功率计
  - `UDL2_OSW` 四代开关盒（GSW-400：SW1-SW4 光开关 + VOA1，串口 115200）
- **测量路径经开关盒路由**：`SetLDSSelection`（选光源工位 S1-S8）→ `SetLDSToMonPath/DutOut/DutIn` → `SetVOAAttenuation`（20dB 保护）→ 仪器测量；部分步骤需**人工短接 In1/Out1**（MessageBox 现场提示）。
- **真实运行证据（调通可信）**：
  - `bin/*/data/*.csv`：2024-01 真实测量数据（如 OSA 扫描 1565.9076nm / -24.88dBm，量级合理）
  - `bin/*/FSTPLog/FSTPClientLog_*`：UDL 引擎初始化运行日志
  - LoadConfiguration → OpenEngine → SetWMParameters → ExecuteWMSingleSweep → GetWMChResult 完整代码链路

## 二、"三类设备"逐项对照

| 设备 | 我们（LightSourceMonitor） | 同事（Verify old） | 结论 |
|---|---|---|---|
| **PD 阵列** | libusbK USB 全实现（2026-03-31 真机调通，提交 `34353d3`） | **无（零代码）** | 我们独有，同事无参考价值 |
| **WBA** | RS-232 DD 帧全实现（多设备隔离已修复） | **无（零代码）** | 我们独有，同事无参考价值 |
| **WM（UDL COM）** | dynamic + ProgID/CLSID 解析；LoadConfiguration/OpenEngine 已实现但采集循环**不调用**（数据主通道走 Socket 波长服务） | 强类型互操作；全链路真实调用并出数 | 同事证明 UDL COM 路径真机可行；我们接口同源（签名一致），差的是真机验证与调用链路 |

> **"三类设备"错位**：同事调通的三类是 **UDL 仪器族（WM/OSA/OPM + OSW 开关盒）**；我们监控的三类是 **PD/WM/WBA**。交集只有 WM 一类。PD 与 WBA 全公司仅有我们的实现，同事项目对它们没有任何参考价值。

## 三、关键差异与真机行动项

### 1. GPIB 地址不一致（现场必确认）

| 配置 | 波长计 GPIB ComKey2 | 备注 |
|---|---|---|
| 我们 `src/LightSourceMonitor/config/UDL_WM.xml` | **20** | DevTypeCount=1（仅 WM） |
| 同事（调通）`legacy/.../bin/Release/config/UDL_WM.xml` | **6** | DevTypeCount=2（WM + OSW 开关盒 GSW-400，COM 115200） |

两个配置可能对应不同机柜/时期。**真机第一天以现场波长计实际 GPIB 地址为准**（UDL 软件可查/可重新生成配置）。

### 2. 波长数据物理链路（现场必确认）

同事的测量路径必须经 **OSW 开关盒路由选源**（含 VOA 保护、人工短接步骤）——那是台式验收场景。我们的监控架构假设波长数据由**独立波长服务**（Socket `172.16.148.124:8003`）持续提供。真机需确认：
- 独立波长服务是否已在运行（谁维护、怎么启动）？
- 若波长计需要我们经 UDL COM 直接扫频——则需评估：监测点是否直连（不经开关盒），或补 OSW 路由能力（**注意：OSW 的 SetLDSSelection 是切换指令，与本项目"只读监控"红线冲突，须重新审视 [Intension §6](../intention/Intension.md) 边界**）。

### 3. 真实波长计划表（通道 Spec 必须按此填写）

同事 `config/waveplan.csv`（真实机柜配置）：

| 源位置 | 波数 | 波长范围 | 备注 |
|---|---|---|---|
| S1 | 1 | 1565.9 nm | 单波 |
| S2 | 27 | 1527.60 ~ 1568.36 nm | C-band |
| S3 | 23 | 1570.62 ~ 1610.96 nm | L-band |

WM 波长 spec = 0.05nm（与我们波长告警 Warning 阈值同源一致 ✓）。

> ⚠️ **接入向导默认通道模板（1310nm）与真实机柜 C/L-band 完全不符**——真机接入时通道 Spec 必须按 waveplan.csv 填写（或从其中 S 行换算各 PD 通道 Spec），1310nm 仅为开发模拟值。

### 4. WM 调用参数模板（可借鉴）

```
WM_UDL.SetWMParameters(1, 1, firstWave − 5, lastWave + 5, 10.0, 5.0)
```
- `chIndex` 从 **1** 起（1-based）——与我们驱动的调用约定需对齐确认
- `wlUnit=1`、`peakExcursion=10.0`、`peakThreshold=5.0`
- 扫频窗口 = 波长计划 **±5nm**

### 5. 错误处理范式

`Engine.GetLastErrorMessage(out sbyte[1024])` + `Engine.SetDebugLogFile(log.txt)`——我们的 `GetComErrorMessage` 已有等价实现；UDL 调试日志文件机制可按需借鉴。

## 四、结论（回答两问）

**Q1 我们做的缺少什么？**
- **不缺驱动代码**：PD/WBA 为我们独有实现；WM 的 UDL COM 驱动接口同源等价（且我们多一条 Socket 波长服务通道，同事没有）。
- **缺的是 WM 真机验证 + 三个现场确认项**：GPIB 地址（20 vs 6）、波长数据物理链路（独立服务 vs UDL 直扫）、通道 Spec 按真实 C/L-band 波长计划填写。

**Q2 同事的是不是成功的？**
- **是**——UDL 仪器族真机调通证据充分（真实数据 + 引擎日志 + 完整链路）。
- **但他的"三类"≠ 我们的"三类"**：交集仅 WM；对 PD / WBA 无任何参考价值。

## 五、资产索引

| 资产 | 位置 | 用途 |
|---|---|---|
| 真实波长计划表 | `legacy/Multi Wave Station Verify old/WindowsFormsApplication1/bin/Release/config/waveplan.csv` | 真机通道 Spec 填写参考（另见同目录 `WS7波长计划表.xlsx`） |
| 调通版 UDL 配置（WM GPIB=6 + OSW） | 同目录 `UDL_WM.xml`（Release） | GPIB 地址与 OSW 结构参考 |
| WM 调用参数模板 | `Form1.cs` `button_Click_WM` | SetWMParameters 参数取值 |
| 真实测量数据样例 | `bin/*/data/*.csv`（2024-01） | 数据量级参照 |

---

*本文服务于 [TASK-001](../../tasks/TASK-001-真实硬件模式联调与稳定性验证.md) 真机联调；驱动细节矩阵见 [设备通讯与稳定性](../architecture/设备通讯与稳定性.md)。*
