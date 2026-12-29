# AGENTS.md — Agent 工作契约与上下文路由

> 本文件告诉 Agent：如何在本仓库工作、去哪里找知识、哪些来源可信、如何验证结果。
> 它不是知识本身——所有工程真知按下表路由到对应位置，本文不展开。

## 1. 仓库定位（30 秒）

- Windows 工控机上的 **7×24 集成光源（EDFA 集中光源）健康监控系统**：.NET 8 WPF（x86）+ SQLite。
- 本质是**只读监控平台**（不控制光源）：传感采集（PD 功率 / WM 波长 / WBA 环境）→ 阈值告警（GUI + 邮件）→ 趋势回溯 → TMS 上报。
- 意图、边界与不变量（WHY）：[docs/intention/Intension.md](docs/intention/Intension.md)

## 2. 上下文路由（需要什么 → 去哪里）

| 需要 | 位置 |
|---|---|
| WHY：意图 / 边界 / 不变量 | [docs/intention/Intension.md](docs/intention/Intension.md) |
| WHAT：原始需求 | [docs/prd/需求Spec.md](docs/prd/需求Spec.md) |
| 架构与系统方案 | [docs/architecture/](docs/architecture/) |
| UI 原型 / 实施设计 | [docs/design/](docs/design/) |
| 验证策略与证据 | [docs/verification/](docs/verification/) |
| 精确行为契约（外部接口对接文档） | [docs/spec/](docs/spec/)（[TMS 对接需求说明](docs/spec/TMS对接-客户端接口需求说明.md)） |
| 决策历史（ADR） | [decisions/](decisions/) |
| 当前工作 / 变更意图 | [tasks/](tasks/)（[演进日志](tasks/演进日志.md) + TASK-xxx） |
| 待办清单与优先级 | [TODO.md](TODO.md) |
| 硬件协议 / 领域知识 / 监控方法论 | [knowledge/](knowledge/)（domain / references；方法论见 [监控的本质](knowledge/references/监控的本质-从SCADA到OpenTelemetry.md) + [监控系统的历史发展探讨](knowledge/references/监控系统的历史发展探讨.md)） |
| C++ MFC 遗留参考实现 | [legacy/multi-wave-monitor-mfc/](legacy/multi-wave-monitor-mfc/) |
| 实现 | [src/LightSourceMonitor/](src/LightSourceMonitor/) |
| 拓扑共享几何库 | [src/LightSourceMonitor.Topology.Core/](src/LightSourceMonitor.Topology.Core/)（运行态/设计器共用节点尺寸、机柜槽位、锚点与正交路由） |
| 光源设备调试工具（独立工程） | [tools/LightSourceDeviceTester/](tools/LightSourceDeviceTester/)（WPF x86，WBA / PD / WM 三 Tab：WBA DD 帧逐条/一键验证，PD USB 枚举/MFG/全通道功率，WM Socket QUERY 与 UDL COM 单扫；已收录根目录 LightSourceMonitor.sln 的 tools 文件夹） |
| 机房拓扑设计器（独立拓扑编辑工具） | [tools/TopologyDesigner/](tools/TopologyDesigner/)（WPF，编辑 config/TopologyConfig.json 的可视化工具：拖放布局/连线/校验/原子写盘；模型为主工程的**刻意复制**，防漂移契约见工具 Contract/TopologyContract.cs 头注；已收录根目录 LightSourceMonitor.sln 的 tools 文件夹） |
| 发布打包（自包含） | [scripts/publish.ps1](scripts/publish.ps1) + [部署说明模板](scripts/部署说明模板.md)（产物 `dist/` 不入库） |
| 运行时临时上下文（不入库） | `.agent/`（见其 README） |

预留（内容出现时再建，勿提前占位）：`docs/context/`（业务背景）、`skills/`、`evals/`。

## 3. 权威优先级（多来源冲突时）

人类当前指令 ＞ 已确认 Spec ＞ 架构 / ADR ＞ 当前 Task ＞ 代码 + 可执行测试 ＞ 外部系统记录 ＞ 知识文档 ＞ Agent 记忆 ＞ 历史会话。

发现冲突必须明确报告，不得静默取舍。

## 4. 工作方式

理解意图 → 检索上下文（按 §2 路由）→ 计划 → 执行 → 验证（§5）→ 沉淀（确有长期价值的更新为 ADR / 知识文档）。

禁止「Prompt → Code → Done」。

## 5. 构建与验证

```bash
dotnet build LightSourceMonitor.sln      # 必须零错误（x86，匹配 32 位原生依赖）
dotnet test LightSourceMonitor.sln        # 单元测试必须全绿（tests/，无需硬件；需 x86 .NET 8 运行时）
dotnet run --project src/LightSourceMonitor   # Simulated 模式启动，无需硬件
```

CLI 工具模式（无窗口、不启动采集、不迁移 DB）：

```bash
LightSourceMonitor.exe --diag   # 设备诊断：报告 logs/diag-*.json，退出码 0/1/2（3=已有实例在运行）
LightSourceMonitor.exe --scan   # 设备扫描：发现+识别（PD/WBA）+ 生成接入配置片段 logs/scan-*.json
```

发布打包（自包含 Self-Contained，win-x86，目标机免装 .NET 8 运行时；产物在 `dist/`，不入库）：

```bash
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1   # -NoZip 只出目录；-CleanAll 清历史 zip
powershell -ExecutionPolicy Bypass -File scripts\ci.ps1 -Version 1.1.0   # 统一 CI：restore → build → test → publish（GitHub Actions 同路径）
```

运行时数据保护产物：`backups/`（SQLite 每日在线备份，滚动 7 份）与 `support-packages/`（脱敏支持包），均不入库、不随发布包分发。

独立 WPF 工具（已收录根目录 LightSourceMonitor.sln 的 tools 文件夹，需 .NET 8 桌面运行时；光源设备调试工具固定 x86，使用前先关闭主监控程序避免硬件并发访问）：

```bash
dotnet run --project tools/LightSourceDeviceTester   # 光源设备调试工具：WBA / PD / WM 三 Tab；WBA DD 帧、PD USB/MFG/功率、WM Socket/UDL 调试
dotnet run --project tools/LightSourceDeviceTester -- --selftest   # 无硬件自测：Tab 初始化、协议解析、Socket 回环收发、x86 与依赖检查
dotnet run --project tools/TopologyDesigner -- src/LightSourceMonitor/config/TopologyConfig.json   # 机房拓扑设计器：可视化编辑拓扑布局（也可窗口内「打开布局…」），产出 camelCase v2 JSON
dotnet run --project tools/TopologyDesigner -- tools/TopologyDesigner/Fixtures/RealScale/TopologyConfig.json --baseline-selftest   # 真实规模基准：38 节点 / 70 连线 / 50 通道，另验证批量创建、撤销、表达式与 108→49→23→11 动作基线
```

- 单实例保护（Mutex）覆盖 GUI 与 CLI 全模式：主程序已在运行时 CLI 以退出码 3 退出（防 USB/串口并发访问）；运行守护（自启/看门狗）见 [tasks/TASK-002](tasks/TASK-002-开机自启看门狗与单实例保护.md)。

- 改动代码后：`dotnet build` 通过；涉及采集 / 告警 / 趋势 / WBA 时，在 Simulated 模式下人工验证对应页面。
- 改动 / 移动文档后：所有 Markdown 相对链接必须可解析；同步更新本文件 §2 路由与相关导航表。
- 真实硬件验证（`Driver.Mode=Hardware`）属 TASK 级工作，入口见 [tasks/](tasks/)；分层验证策略见 [docs/verification/验证策略.md](docs/verification/验证策略.md)。

## 6. 硬性约束（红线）

1. **只读监控**：不向光源硬件下发任何控制指令（Intension §7 不变量）。
2. **UI 永不被 IO 阻塞**；驱动必须保持 Simulated / Hardware 双模式（`Driver.Mode` 切换，不改代码）。
3. **遗留协议复用**：libusbK（VID `0x05A6`/PID `0x49A5`）/ UDL COM / WBA 串口 `DD` 帧协议以 `legacy/` 与 `knowledge/` 为准，不重新发明。
4. `.agent/` 为运行时产物，除 README 外不提交（根 .gitignore 已忽略）。
5. 不主动 push；结构性大改动先出方案征得用户同意；不删除历史记录（失效内容标注而非删除）。
