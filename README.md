# 集成光源监控工具（Molex.EDFA.IntegratedLightSourceMonitor）

> 把 EDFA 集中光源机柜当作一座"小机房"，为它建一套 7×24 集中监控平台：
> **传感采集（PD 功率 / WM 波长 / WBA 环境）→ 阈值告警（GUI + 邮件）→ 趋势回溯（SQLite）→ TMS 上报。**
> 只读监控，不控制光源。意图与边界详见 [docs/intention/Intension.md](docs/intention/Intension.md)。

## 快速开始

```bash
dotnet build LightSourceMonitor.sln      # x86，与 32 位原生依赖（libusbK.dll；UDL2_Server.dll 由公司 UDL 安装包部署于固定目录）匹配
dotnet run --project src/LightSourceMonitor  # 默认 Simulated 模式，无需硬件
```

真实硬件模式：将 `src/LightSourceMonitor/appsettings.json` 的 `Driver.Mode` 改为 `Hardware`（完整示例见同目录 `appsettings.real.json`）。

模拟器默认 `Simulation.Scenario=Stable`，可选 `SingleSpike / SustainedAlarm / MultiChannelAlarm / Flapping / StabilityNoise / Recovery / RandomNoise`。Simulated 模式默认禁止所有真实邮件外发；只有明确设置 `EmailConfig.allowExternalSendInSimulated=true` 才允许（建议仅配合回环服务验收）。

发布打包（自包含，目标机免装 .NET 8 运行时）：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1   # 产物 dist\：可运行目录 + 离线部署 zip（含部署说明）
```

完整可重建交付（restore → build → test → publish，与 GitHub Actions 同一路径）：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\ci.ps1 -Version 1.1.0
```

## 技术栈

.NET 8 WPF（x86）· CommunityToolkit.Mvvm · HandyControl · LiveCharts2 · EF Core SQLite · Serilog · System.IO.Ports

## 仓库结构

```text
├── AGENTS.md                # Agent 工作契约与上下文路由（AI 入口）
├── Claude.md                # 转发入口 → AGENTS.md
├── docs/                    # 工程知识（intention / prd / architecture / design / verification）
├── decisions/               # 决策记录（ADR）
├── tasks/                   # 变更意图（演进日志 + TASK-xxx）
├── knowledge/               # 领域与参考资料（domain / references）
├── legacy/                  # C++ MFC 遗留参考实现（multi-wave-monitor-mfc）
├── .agent/                  # Agent 运行时上下文（不入库）
├── tests/                   # 可执行验证（预留）
├── scripts/                 # 发布打包（publish.ps1 自包含打包 + 部署说明模板）
└── src/                     # .NET 8 WPF 实现
```

## 文档导航

| 想了解 | 文档 |
|---|---|
| 为什么做 / 边界 / 不变量 | [docs/intention/Intension.md](docs/intention/Intension.md) |
| 原始需求 | [docs/prd/需求Spec.md](docs/prd/需求Spec.md) |
| 技术方案 | [docs/architecture/集成光源监控工具-技术方案.md](docs/architecture/集成光源监控工具-技术方案.md) |
| UI 原型 / 实施计划 | [docs/design/](docs/design/) |
| 验证策略 | [docs/verification/验证策略.md](docs/verification/验证策略.md) |
| 演进历史 | [tasks/演进日志.md](tasks/演进日志.md) |
| 当前工作 | [tasks/](tasks/) |
| 待办清单 | [TODO.md](TODO.md) |
| 技术栈决策 | [decisions/ADR-001](decisions/ADR-001-技术栈选型-NET8-WPF-x86.md) |
| 监控理论参照系 | [knowledge/references/监控的本质-从SCADA到OpenTelemetry.md](knowledge/references/监控的本质-从SCADA到OpenTelemetry.md) · [监控系统的历史发展探讨](knowledge/references/监控系统的历史发展探讨.md) |

## 当前状态

- ✅ 模拟模式闭环（总览 / 趋势 / 告警 / 设置四页；告警分级与邮件节流、TMS 上传、数据保留框架就绪）
- ✅ 运行守护：单实例保护（Mutex 全模式互斥）、开机自启（设置页开关，HKCU Run）、看门狗（崩溃自动重启 + 心跳挂起检测 + 风暴抑制）—— [tasks/TASK-002](tasks/TASK-002-开机自启看门狗与单实例保护.md)
- ✅ 拓扑双端几何一致：运行态/设计器共享节点尺寸、机柜槽位、锚点与正交路由，多设备机柜和连线数值一致
- ✅ 事件中心与运维闭环：事件时间线、拓扑影响面、同期环境/其他事件、通知历史、Ack/处置备注、维护窗口、单事件报告、规则化分析与建议检查
- ✅ 主动晨检：健康页一键生成 Top N 优先事项，稳定性/Spec/采集/通知/TMS/备份/磁盘检查，支持定位与导出，不自动发日报
- ✅ 通道稳定性分析：采集层 15m/1h 指标、1 分钟聚合（30 天）、7 天稳健基线、稳定性 Warning、独立详情页与 24h/7d/30d 趋势
- ✅ 告警生命周期：N/M 去抖与恢复、开始/升级/恢复通知去重、同设备多通道聚合；Simulated 默认禁止真实外发并提供确定性故障剧本
- ✅ 监控自身健康：顶栏双状态 + 健康详情页，采集/SQLite 静默检测、邮件与 TMS 最近结果、健康异常自告警、每日健康邮件（默认关闭）
- ✅ 数据保护与可重建交付：SQLite 每日在线备份（完整性检查 + 滚动 7 份）、脱敏支持包、版本/提交/配置指纹、统一 CI build/test/publish
- 🔄 真实硬件模式联调与稳定性验证：[tasks/TASK-001](tasks/TASK-001-真实硬件模式联调与稳定性验证.md)
