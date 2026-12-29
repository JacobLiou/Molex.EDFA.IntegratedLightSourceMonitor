# TODO — 完成情况与待办

> 基线：2026-12-14 基于 git 历史（49 次提交）与代码核查建立；代码最后活跃 2026-04-07。
> 图例：✅ 已完成（有证据）｜ 🟡 代码就绪但未真机验证 ｜ ❌ 未开始
> 关联：当前任务 [TASK-001](tasks/TASK-001-真实硬件模式联调与稳定性验证.md) ｜ 需求变更史 [演进日志](tasks/演进日志.md) ｜ 意图与边界 [Intension](docs/intention/Intension.md)
>
> **方向（2026-12-14，[演进日志 #9](tasks/演进日志.md)）**：功能开发收敛——现有功能已覆盖核心需求，后续一切功能迭代由用户反馈驱动；唯一主线：**真机验证（TASK-001）→ 正式部署 → 用户反馈收集**。

## 1. 完成情况

### ✅ 已完成（有代码/提交证据）

| 模块 | 内容 | 证据 |
|---|---|---|
| 工程基础 | .NET 8 WPF（x86）、Hosting DI、Serilog、全局异常兜底、EF Core SQLite（WAL）+ 迁移链（PD/WM/WBA 分表） | `src/LightSourceMonitor` |
| 驱动层 | PD（libusbK P/Invoke）、WM（UDL COM + Socket 波长服务）、WBA（串口 `DD` 帧）；全部带 Simulated 孪生 | `Drivers/` |
| 真实 PD | **已调通，能读取数据** | 提交 `34353d3`（03-31） |
| 采集 | 采样/扫频/落库三频率解耦（5s/20/20，可配）、事件驱动、容错退避熔断 | `AcquisitionService` |
| 告警 | 阈值分级（Warning/Critical）、告警页筛选 | `AlarmService` |
| 邮件告警 | HTTP 邮件 API、同 key 节流、并发锁（修复过邮件风暴 bug） | `EmailService`，提交 `6c194ea` |
| 趋势 | 多通道叠加、时间范围、LTTB 降采样、CSV/PNG 导出 | `TrendViewModel` |
| WBA 链路 | 采集→落库→趋势分析 | 提交 `8fb97f4`（04-07） |
| WBA 多设备隔离 | 每设备独立 `IWbaDriver` 实例 + 读失败置离线（曾共享单例串口致多设备数据互串，缺口 A 已修复） | `WbaDeviceManagerTests`（6 项隔离回归），见 [设备通讯与稳定性](docs/architecture/设备通讯与稳定性.md) |
| 数据保留 | PD/WM/WBA 测量 30 天 + 告警 90 天批量清理（WAL 增量 vacuum，三表统一按 `ITimestampedMeasurement`） | `DataRetentionService` + `DataRetentionServiceTests` |
| 运行守护 | 单实例保护（Mutex，GUI/CLI 全模式互斥，重复启动激活已有窗口）、开机自启（设置页开关，HKCU Run 键）、看门狗守护进程（崩溃自动重启 + 心跳挂起检测 + 重启风暴抑制） | `App.xaml.cs`、`Services/Runtime/`、`LightSourceMonitor.Watchdog`，见 [TASK-002](tasks/TASK-002-开机自启看门狗与单实例保护.md) |
| 多语言 | 中/英双语（WPF 资源字典 + DynamicResource 运行时即时切换；GUI/告警邮件/CLI 全量；默认跟随 OS，持久化 `config/UiConfig.json`；逻辑字符串枚举化） | `Resources/Strings/`、`Services/Localization/`，见 [TASK-003](tasks/TASK-003-多语言支持中英文.md) |
| 全局塔灯 | 主窗口状态灯物理塔灯语义（绿呼吸/黄常亮/红闪烁 + tooltip 明细）；AlarmService 活跃区带追踪（每周期评估刷新，恢复即回绿），设备离线=红灯 | `AlarmService` + `MainViewModel`，见 [TASK-004](tasks/TASK-004-主窗口全局状态塔灯.md) |
| 设备身份特征 | WBA 读模块信息（0x06：vendor/PN/SN/FW/HW）、PD 暴露 USB 描述符身份 + MFG 全文存档进诊断报告；**向导配置 DeviceSN 优先用物理 SN**（配置身份=物理身份，换口不丢数据连续性）；WBA 并行批量读取（30 台墙钟 60s→2s） | `WbaDriver.ReadModuleInfo` / `PdArrayDriver.EnumerateIdentities` / `WbaDeviceManager.ReadAllTelemetry`，真机验证 COM11 Nistica SN=Z021E60181，见 [TASK-005](tasks/TASK-005-设备身份特征读取.md) |
| 拓扑双端几何一致 | 新增共享 `LightSourceMonitor.Topology.Core`：统一节点尺寸、机柜槽位/框、锚点和正交路由；设计器落座持久化，运行态只读同一几何；修复组移动二次吸附 | `TopologyLayoutEngine` + 双端 VM 契约测试；330 项全绿 + 设计器完整 selftest PASS，见 [验证策略](docs/verification/验证策略.md) §13 |
| 真实规模建模基准 | S2=27 + S3=23 真实 waveplan，合成 3 机柜 / 6 分光器 / 24 工位拓扑；固定 38 节点 / 70 连线 / 50 通道与 108→49 建模动作基线；明确非现场物理接线事实 | `tools/TopologyDesigner/Fixtures/RealScale` + `--baseline-selftest` PASS，见 [机房拓扑设计](docs/design/机房拓扑设计.md) TD-01 |
| 设计器批量图元 | 机柜 / 分光器 / 工位按前缀、起始编号和数量批量创建；横排 / 纵排 / 自动方阵、整块空闲区域检测、唯一 Id、整批 Undo/Redo；动作基线 49→23 | `BatchCreateDialog` + `BatchCreateNodes`；330 项全绿 + 两个 selftest PASS + UIA A01～A16 创建撤销，见 [机房拓扑设计](docs/design/机房拓扑设计.md) TD-02 |
| 批量向导效率 | 通道表达式与勾选双向同步、字符级错误定位、来源 / 目标多关键字搜索、名称 / 画布 / 手动目标排序、选择计数、预览状态色及输入变化失效 | `ChannelRangeParser` + `BatchNodeQuery` + `BatchLinkDialog`；330 项全绿 + 两个 selftest PASS + UIA 双向同步与手动顺序映射，见 [机房拓扑设计](docs/design/机房拓扑设计.md) TD-03 |
| 校验中心与定位 | 结构问题附节点 / 连线 / SN 元数据；分光器、工位、PD 通道、多下游与循环领域 Warning；全部 / 错误 / 提示过滤，点击滚动定位；保存语义不变 | `DesignerValidationIssue` + 校验中心；330 项全绿 + 两个 selftest PASS + UIA CH3 定位与过滤，见 [机房拓扑设计](docs/design/机房拓扑设计.md) TD-04 |
| 内置业务模板 | 标准机柜、工位组、现有分光器链路、PD 基础光路；参数预览、通道冲突零副作用、整模板一步 Undo/Redo、实例展开为普通 v2 节点连线 | `BusinessTemplateDialog` + `Preview/ApplyBusinessTemplate`；330 项全绿 + 两个 selftest PASS + UIA 光路创建撤销，见 [机房拓扑设计](docs/design/机房拓扑设计.md) TD-05 |
| 设计器批量建模 | 待摆放设备多选入柜；通道范围→单目标、单节点→多目标、通道→有序目标一对一；预览、重复跳过、冲突阻断、整批 Undo/Redo；主监控与 v2 契约不变 | `BatchPlaceDialog` / `BatchLinkDialog` + 批量规划 VM；330 项全绿 + 扩展 selftest PASS + UIA 实际操作，见 [机房拓扑设计](docs/design/机房拓扑设计.md) Designer 1.1 |
| 事件中心与运维闭环 | 事件时间线（开始/升级/确认/恢复）、拓扑影响面、同期 WBA/其他事件、通知历史（DigestId/阶段/结果/原因）、Ack/处置备注、维护窗口、单事件 Markdown 报告；规则化「现象/证据/建议检查」（单通道/公共源/稳定性/离线/环境相关） | `IncidentDetailService` + `IncidentAnalysisBuilder`；320 项全绿 + Simulated Ack/维护/分析/导出验证，见 [验证策略](docs/verification/验证策略.md) §11 |
| 主动晨检 | 健康页一键生成 Top N 优先事项：稳定性偏离、接近 Spec、采集异常、SQLite、通知/TMS、备份/磁盘；证据/建议/工位定位/Markdown 导出，不自动发日报 | `MorningInspectionService` + `MorningInspectionViewModel`；322 项全绿 + Simulated 24 通道/5 数据源晨检与导出，见 [验证策略](docs/verification/验证策略.md) §12 |
| 通道稳定性分析 | 原始 15m/1h 指标 + 1 分钟聚合（30 天）+ 7 天中位数/MAD 基线 + 绝对下限 + StabilityDegraded Warning；独立稳定性页与 24h/7d/30d 趋势 | `ChannelStabilityService` + `StabilityViewModel`；311 项全绿、真实迁移/聚合与 UI 7 聚合点验证，见 [验证策略](docs/verification/验证策略.md) §10 |
| 告警生命周期与通知治理 | 连续 N 次开事件 / M 次恢复；同一事件开始、升级、恢复各通知一次；同设备短窗口多通道聚合；Simulated 默认零真实外发 + Stable/毛刺/持续/多通道/抖动/恢复剧本 | `AlarmIncidentLifecycle` + `AlarmDigest`；304 项全绿 + MultiChannel 6 事件/2 摘要/0 外发，见 [验证策略](docs/verification/验证策略.md) §9 |
| 监控自身健康 | 顶栏「光源 / 自身」双状态 + 数据可信截至；健康页呈现 PD/WM/WBA 新鲜度、SQLite、邮件、TMS；采集/存储静默检测与 30min 节流自告警；每日健康邮件（默认关闭，持久化当日游标，失败 15min 重试） | `Services/Health` + `HealthViewModel`；287 项测试全绿 + Simulated UIA 五数据源验证，见 [验证策略](docs/verification/验证策略.md) §7 |
| 数据保护与发布 | SQLite 每日在线备份（完整性检查 + 滚动 7 份 + 手动备份）、脱敏支持包、版本/提交/构建时间/配置指纹、统一 CI build/test/publish + GitHub Actions 产物归档 | `Services/Backup` / `Services/Support` / `scripts/ci.ps1`；293 项全绿、备份恢复与支持包泄漏测试、Simulated 一键操作、真实自包含 ZIP，见 [验证策略](docs/verification/验证策略.md) §8 |
| 模拟模式 | 四页功能闭环（演进日志 #1–#6 全部验收） | 演进日志 #6 |

### 🟡 代码就绪、未真机验证（**当前核心阻塞**）

| 项 | 现状 |
|---|---|
| TMS 上传 | 批量上传逻辑（500/批、按 `IsSyncedToTms` 断点续传）+ 连接测试已实现；**上传循环未接线**（`UploadPendingRecordsAsync` 无调用方，`UploadIntervalSec` 配置未生效）——**接口已近**（REST 类邮件接口），移入主线 §2-E mock 先行（2026-12-17，原暂缓理由失效） |
| WM 波长计真机 | COM 驱动与 Socket 服务已实现（提交 `276c0c3`），但 03-31 TODO 即"调通波长"，之后无真机验证记录 |
| WBA 真机 | 驱动+落库+趋势全实现，真机联调未闭环 |
| 稳定性/性能 | 局部优化过（内存、异常处理、邮件并发），7×24 通盘验证未做 |

## 2. 主线 — 真机验证 → 部署 → 用户反馈（唯一排期）

### A. TASK-001 真机联调

- [ ] `appsettings.real.json` 替换真实 USB InstanceID / COM 口，切 `Driver.Mode=Hardware`
- [ ] PD 真机回归（03-31 已调通，接入正式机柜后复测）
- [ ] WM 真机联调（UDL COM + `config/UDL_WM.xml`，波长读数合理）
- [ ] WBA 真机联调（温度/电压/气压读数合理）
- [ ] 真机故障注入：拔线→重连→退避→熔断 30s 生效
- [ ] Simulated 模式回归不劣化

### B. 联调当日工具（原 P0.5-A 余项，随 TASK-001 执行）

- [x] WM 断线数据可信修复（缺口 B+C，见 [设备通讯与稳定性](docs/architecture/设备通讯与稳定性.md)）：真实模式任何失败路径返回 null（接口签名契约化）→ UI 波长表显示"—"；未连接时 30s 退避自动重连（读超时/对端关闭置离线下轮自愈）——已修复并回归（`WavelengthServiceDriverTests` 3 项新增，215 项全绿；Simulated 链路回归通过）
- [ ] 真机现场确认（对照同事 Verify 项目，见 [真机联调对照分析](docs/verification/真机联调对照-同事Verify项目分析.md)）：
  - [ ] UDL_WM.xml GPIB 地址：我方配置=20，同事调通=6——以现场波长计实际为准
  - [ ] 波长数据物理链路：独立 Socket 波长服务（172.16.148.124:8003）是否已在运行；若需 UDL COM 直扫，评估监测点直连或 OSW 开关盒路由（注意：OSW 切换指令与只读监控红线冲突）
  - [ ] 通道 Spec 按真实波长计划填写（waveplan.csv：S2=27 波 C-band 1527.6~1568.4nm、S3=23 波 L-band 1570.6~1611nm）——**禁用接入向导 1310nm 默认模板**
- [ ] 驱动层结构化日志：Control Transfer 耗时 / 返回码 / 重试计数（真机当天排障全靠它）
- [ ] WBA 帧级等待增强（低风险，2026-12-17 分析发现）：`WbaDriver.SendCommand` 当前为"固定 `Thread.Sleep(200)` 后读一次缓冲"——若真机响应慢于 200ms 会误判失败（同事 Python 原型同为 0.2s 单次读，说明设备响应快，风险低）。增强方案：循环读至帧尾 `DD02` 或 1s 超时，替代固定等待
- [ ] 模拟器故障注入：Simulated 驱动加「离线 / 漂移 / 毛刺」开关，提前验证告警 → 邮件/Webhook 全链路及节流防风暴

### C. 长稳与部署（TASK-001 验收后）

- [x] 保留清理修复：WM/WBA 测量表纳入 30 天清理——`DataRetentionService` 泛型三表清理（PD/WM/WBA 统一按 `ITimestampedMeasurement`），死代码 `TrendService.CleanupOldDataAsync` 已删除（其测试迁移至 `DataRetentionServiceTests`，194 项全绿）；**不做「只删已同步」约束**（演进日志 #10 决策：TMS 暂不对接，数据到期即删）
- [ ] 长稳测试：连续 ≥72h，观察内存/CPU/DB 体积曲线（自原 P1 移入——属验证而非功能）
- [ ] 正式部署：接入机柜正式运行，设置页开启「开机自启 / 看门狗守护」，首周每日核查 `logs/` 与告警链路投递情况

### D. 用户反馈收集（产出决定 §4 候选池启动项）

- [ ] 告警链路：时效性、误报率（是否出现"狼来了"疲劳）、邮件实际被读情况
- [ ] 消息通道：值班/责任人常驻通道是邮件还是企业微信/钉钉（→ Webhook 取舍）
- [ ] 可视化诉求：是否有"想看一眼曲线形态"的需求（→ Sparkline / 抖动指标展示）
- [ ] 日报：每日健康心跳邮件是否被需要（→ 链路静默失效探针）

### E. TMS 对接（接口已近，mock 先行）

> 2026-12-17 自 §4-c 候选池移入主线：IT 侧 REST 接口临近（范式类邮件接口：内网 JSON POST）。
> 现状：上传逻辑（500/批、`IsSyncedToTms` 断点续传、连接测试）已实现且有回环假服务器测试覆盖（`TmsUploadServiceTests`），仅缺接线。

- [x] **双模式 TmsService**（对齐驱动 Simulated/Hardware 红线）：`TmsConfig.Mode: Simulated | Rest`——Simulated（mock）不出网，模拟上传成功 → 推进游标 → 日志批次摘要；Rest 走真实 POST
- [x] **接线上传循环**：`TmsUploadService : BackgroundService` 周期执行（`UploadIntervalSec` 生效，下限 30s，启动宽限 15s）
- [x] **Payload adapter 隔离层**：三流分型端点契约（见 [技术方案](docs/architecture/集成光源监控工具-技术方案.md) §TMS 对接），真接口契约变化时只改一处
- [x] **设置页 TMS 状态可见**：TMS 区显示最近一轮同步摘要（模式 / 各流条数 / 时间）
- [x] **新增测试**：契约 payload 断言、游标推进/不重传、失败重试整窗、Simulated 零出网全游标推进、分批补传（10 项，217 项全绿）
- [x] **WM/WBA 数据扩展**：采用**同步游标方案**（`LastXxxSyncedId` 按自增 Id 推进，三表不加列不迁移；重启不重传历史，失败下轮重试整窗——at-least-once 简单语义）；保留期交互（滞后超期告警）留待真接口联调时评估
- [ ] **IT 问题清单**（接口到即问，已整理为对外文档 [TMS 对接需求说明](docs/spec/TMS对接-客户端接口需求说明.md) §7，可直接发 TMS 开发）：① 端点路径/方法 ② 鉴权（API key header / 内网免鉴权）③ payload schema（批量数组 or 单条、字段大小写）④ 响应契约（部分成功语义）⑤ **幂等/去重语义**（POST 成功但响应丢失 → 重试不重复入库，断点续传安全关键）⑥ 数据范围（只 PD 测量？含 WM/WBA/告警？）⑦ 频率限制（500/批 × 5min 可否）
- [ ] 真接口就绪后：「只删已同步」保留约束重新评估（演进日志 #10 当时决策前提是"暂不对接"，条件已变）

## 3. P0.5 — 真机前冲刺（已完成，留档）

- [x] 设备诊断模式：`--diag` CLI + 设置页「设备诊断」Expander（逐驱动 枚举→打开→初始化→读值 分层报告，报告写 `logs/diag-*.json`，退出码 0/1/2；自建驱动实例与采集解耦，诊断期间自动暂停/恢复采集）
- [x] USB / COM 自动发现 + 接入向导：扫描即识别（PD 阵列 MFG 通道数探测、WBA 串口 DD 帧识别）→ 生成含通道模板的完整 Driver 配置（可编辑）→「应用并重启」一键写入 `config/DriverConfig.json`（整体覆盖 Driver 节 + 自动重启）→「撤销向导配置」回退；CLI 同步支持 `--scan`
- [x] 启动配置预检：占位符（REPLACE_WITH）/ SIM/REAL 残留 / COM 存在性 / 模式交叉检查（GUI 启动 fail-fast 显式报错；`--diag` 模式报告化不阻断）
- [x] `tests/` xUnit 单测：告警分级判定（1.5× 边界）、LTTB 降采样、WBA 帧解析（XOR）、PD raw→dBm 换算、邮件节流窗口 —— 已建成 192 项测试全绿（`dotnet test LightSourceMonitor.sln`，含回环 HTTP 假服务器与 SQLite 测试库）
- [x] 单实例保护（Mutex）—— GUI / `--diag` / `--scan` 全模式互斥，重复启动激活已有窗口并退出码 3
- [x] 开机自启动 + 崩溃自动重启：独立看门狗进程（登录自启 → 拉起守护 → 崩溃/挂起自动重启 → 风暴抑制），设置页一键开关

**余项分流（2026-12-14 功能收敛）**：告警去抖 / Webhook / 每日健康日报（原 P0.5-C）→ §4-a 候选池；SQLite 每日备份（原 P0.5-D / P1）→ §4-c 候选池；长稳测试（原 P1）→ §2-C 主线。

## 4. 候选池 — 用户反馈驱动（不主动排期）

> 2026-12-14 起（[演进日志 #9](tasks/演进日志.md)）：功能开发收敛，以下候选项仅在 §2-D 反馈证实需求后启动。
> 无人值守 + 关心告警的前提下，若反馈指向告警链路，建议启动顺序：**每日健康日报 → 采集心跳自告警 → 告警去抖 + 恢复通知 → 抖动统计告警 → Webhook**。
>
> **边缘 / 平台分工（2026-12-22，[演进日志 #15](tasks/演进日志.md) → [Intension §6](docs/intention/Intension.md)）**：本工具是近场传感与告警节点，大型数据分析归 TMS——下列候选项中"跨机柜 / 长期聚合 / 良率关联 / 预测 ML / 管理大盘"等已标注 **→ TMS 侧**，不在本工具实现；依赖 5s 原始流的抖动判定（b 组）因数据物理约束必须留在本机。

### a. 告警链路强化（无人值守视角的第一优先候选）

- [x] 每日健康日报（已实现：当前健康 + 全部数据源最后成功点 + 24h 告警数 + 存储/通知/TMS 结果；默认关闭，可在健康页启用并设发送小时，持久化当日游标防重启重发，失败 15min 重试；24h 通知失败计数留待持久统计需求）
- [x] "监控自身心跳"自告警（按 PD/WM/WBA 各自预期周期 3 倍且至少 30s 判静默，SQLite 有待写数据超期或写失败同样判异常；邮件按异常 key 30min 节流，恢复后再次异常可重新通知；看门狗仍负责进程死亡/冻结）
- [x] 告警去抖（连续 N 次超限才触发，滤瞬时毛刺）+ 连续 M 次正常恢复 + 恢复通知（含持续时间/峰值）；开始/升级/恢复阶段去重，恢复后新事件可重新通知
- [x] 同设备短窗口多通道邮件聚合（同类型/同阶段/同设备合并摘要，顺序发送；未确认升级仍属后续）
- [x] 本地告警确认 Ack（确认人/时间/备注，不改变恢复状态）+ 维护窗口（只暂停通知，不暂停采集和事件落库；支持开始/结束/自动到期）
- [ ] Webhook 通知（Teams / 企业微信 / 钉钉，复用现有 HTTP API + 节流架构；通道选择取决于 §2-D 反馈）
- [ ] 车间塔灯 / 蜂鸣器（USB 继电器或串口控制，工业现场最直接）
- [ ] SNMP Trap / MQTT 上报（对接既有网管 / IIoT 平台）
- [ ] Critical 升级链路：短信网关 / 电话（持续未处理逐级升级）
- [ ] Windows Toast + 托盘图标状态（最小化后台运行）

### b. 抖动监控深化（核心作用，见 [Intension §2.5](docs/intention/Intension.md)；反馈指向"形态可见"或"隐性劣化"时启动）
> 本组**必须留在本工具**：依赖 5s 原始采样流，TMS 只拿稀疏化数据（物理约束，见 Intension §6 分工原则）——跨机柜层面的抖动对比 / 良率关联则 → TMS 侧。

- [x] 通道稳定性一等指标：采集层原始窗口计算 std / 峰峰值 / 漂移速率 / MAD 毛刺 / 数据完整率（15m、1h），**先于降采样**；1 分钟聚合落库（30 天），独立稳定性页 + 24h/7d/30d 趋势
- [x] 稳定性告警：Spec 合规但 Std 或漂移超过「7 天基线倍数 + MAD + 绝对下限」→ StabilityDegraded Warning（复用 N/M 生命周期与摘要通知，数据和基线不足不报警）
- [x] 基线自学习：每通道独立 7 天中位数 + MAD（默认至少 60 个有效分钟窗口，15min 刷新），含绝对噪声/漂移下限、完整率门控与基线样本数可见
- [ ] 跨通道相关性诊断：多通道同步抖动 → 指认公共源（供电 / 环境）；单通道抖动 → 指认该激光器
- [ ] 光-温相关性：波长漂移 × WBA 温度相关 → 指认温控系统（而非激光器本身）
- [x] 邮件趋势摘要加标准差（std，样本 n-1）——已实现（纯文本行，兼容公司邮件 API）并含单测断言（`标准差 0.500`）；漂移速率与基线对比仍属抖动深化后续项

### c. 数据与存储

- [x] TMS 上传接线 → 2026-12-17 移入主线 [§2-E](#e-tms-对接接口已近mock-先行)（IT 接口临近，mock 先行；原"暂缓：IT 无资源"理由失效，演进日志 #10 前提已变）
- [x] SQLite 每日备份（SQLite Backup API 在线一致性快照，临时文件 + `integrity_check` 后转正；每天 02:00 后补做当日备份，滚动 7 份；健康页状态/手动备份；临时目录恢复验证通过）
- [ ] 30 天后聚合为小时均值长期保留（趋势可回溯数年，DB 不膨胀）**→ TMS 侧**（平台做长期聚合，本工具 30 天保留即出库）
- [ ] 每日 CSV 自动导出到网络盘（Excel 友好）——若消费方是 TMS/工厂大盘则一并 → TMS 侧，待反馈定
- [x] 告警邮件附纯文本趋势摘要：从 DB 查该通道近 1h min/max/均值 + 漂移方向（公司邮件 API 仅支持文本；已实现并实测发送成功，含 `TrendSummary_WithData_AppendedToBody` 单测；同时移除了 `trendScreenshot` 死参数）

### d. 观测与体验（演示 / 巡检价值为主——无人值守下不排期）

- [ ] 总览通道卡片 Sparkline（最近 1h 迷你趋势）—— **2026-12-14 评估：无人值守部署下无日常受众（真正被消费的是告警，不是屏幕），仅演示/巡检瞬间可见，不排期**；若未来做，数据源须为采集层内存窗口而非 DB（落库点距 100s 会抹掉快抖动，违反 [Intension §2.5-d](docs/intention/Intension.md) 铁律）
- [ ] 机柜数字孪生示意图（通道贴图定位故障）
- [ ] kiosk 大屏模式 / 局域网只读 Web 页（手机查看）——管理大盘归 **→ TMS 侧**；近场巡检页面是否需要待反馈
- [ ] 通道健康评分（0–100）

### e. 工程化

- [x] CI 构建（GitHub Actions Windows x86 + 统一 `scripts/ci.ps1`：restore/build/test/publish，ZIP + SHA256 归档）
- [x] 安装包 / 部署脚本（自包含 win-x86 ZIP + 部署说明 + 构建元数据；非 MSI 安装器）
- [x] `tests/` 测试工程（告警判定 / LTTB / WBA 帧解析 / PD 换算）—— 已建成 192 项全绿

## 5. 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-14 | 初版：基于 git 历史与代码核查建立基线（PD 真机已通、WM/WBA 待真机） |
| 2026-12-14 | 新增 P0.5 真机前冲刺清单（联调准备包 / 回归安全网 / 告警质量 / 加固） |
| 2026-12-14 | 移除声音告警相关 TODO（判定无意义） |
| 2026-12-14 | 告警邮件趋势信息改为纯文本摘要方案（公司邮件 API 不支持附件/图片），移除截图相关 TODO |
| 2026-12-14 | 实现纯文本趋势摘要并实测通过；`tests/` 测试工程建成（192 项全绿） |
| 2026-12-14 | 实现运行守护三件套：单实例保护（Mutex 全模式互斥）、开机自启（HKCU Run + 设置页开关）、看门狗守护进程（崩溃重启 / 心跳挂起检测 / 风暴抑制），见 [TASK-002](tasks/TASK-002-开机自启看门狗与单实例保护.md) |
| 2026-12-14 | 方向收敛（演进日志 #9）：功能开发收尾，主线 = 真机验证 → 部署 → 用户反馈；P0.5-C / P1 余项移入 §4 候选池（反馈驱动），Sparkline 判定不排期（无人值守下无日常受众）；新增用户反馈收集清单（§2-D） |
| 2026-12-15 | 三类设备（PD/WM/WBA）通讯方式与稳定性代码级核实，报告沉淀为 [docs/architecture/设备通讯与稳定性.md](docs/architecture/设备通讯与稳定性.md)；修复多 WBA 设备串口互串 P0 缺陷（新增 `IWbaDriver` 抽象 + 每设备独立驱动实例，212 项测试全绿）；WM 断线假数据与重连缺失登记为 §2-B 缺口（真机联调前必修） |
| 2026-12-14 | 归档链路审查与决策（演进日志 #10）：TMS 上传循环未接线（`UploadPendingRecordsAsync` 无调用方）——决策暂缓（IT 侧无资源），TMS 行从 ✅ 移入 🟡；WM/WBA 测量表清理缺失（死代码 `CleanupOldDataAsync` 从未调用）提入主线 §2-C；决策不做「只删已同步」约束（TMS 暂不对接，数据到期即删） |
| 2026-12-14 | 完成 §2-C 保留清理修复：`DataRetentionService` 三表统一清理（30 天）+ 告警 90 天，`TrendService.CleanupOldDataAsync` 死代码删除（测试迁移），`ITimestampedMeasurement` 抽象，194 项测试全绿 |
| 2026-12-16 | 同事 "Multi Wave Station Verify" 项目对照分析（结论：UDL 仪器族调通可信但与我们仅 WM 交集，PD/WBA 为我方独有），报告沉淀为 [真机联调对照分析](docs/verification/真机联调对照-同事Verify项目分析.md)；登记三个真机现场确认项（GPIB 地址 20 vs 6、波长数据物理链路、C/L-band 通道 Spec 按真实 waveplan.csv） |
| 2026-12-17 | 修复 WM 断线数据可信缺口（B+C）：真实模式失败一律返回 null（接口契约化）+ 30s 退避自动重连 + 读超时/对端关闭置离线下轮自愈；UI 无效行显示"—"（原已支持）；新增 WavelengthServiceDriverTests 3 项，215 项全绿 |
| 2026-12-17 | 邮件趋势摘要加标准差（std 样本 n-1，纯文本兼容公司 API），Intension 零号意图（抖动量化）的最小落地；215 项全绿 |
| 2026-12-17 | TMS 从候选池移入主线 §2-E（IT REST 接口临近）：登记 mock 准备清单——双模式 TmsService（Simulated/Rest）、接线上传循环（UploadIntervalSec 生效）、payload adapter 隔离、设置页同步状态、WM/WBA 同步游标设计（两表无 IsSyncedToTms 字段）、IT 问题清单（含幂等/去重语义与数据范围） |
| 2026-12-17 | TMS 简单版 Mock 实现完成（§2-E 前六项）：三流分型契约（pd/wm/wba 端点 + X-API-Key + 2xx 成功）+ Id 游标（at-least-once，重启不重传）+ Simulated/Rest 双模式 + BackgroundService 接线（UploadIntervalSec 生效）+ 设置页同步状态；契约自设计见技术方案 §TMS；端到端冒烟：Simulated 一轮 PD=500/WM=392/WBA=500 零出网；217 项全绿 |
| 2026-12-22 | 多语言支持（中/英）完成：WPF 资源字典 + DynamicResource 运行时即时切换（设置页下拉，写 `config/UiConfig.json`，默认跟随 OS）；范围含 GUI / 告警邮件 / `--diag`/`--scan` CLI / 配置校验文本；逻辑耦合字符串枚举化（全局状态 / 时间范围 / 等级筛选 / WM 分组键）；HC MessageBox → 应用自有 AppDialog（HC 内置文案不可控）；键审计 + 双语 `--diag` 实测 + GUI 冒烟通过，217 项全绿，见 [TASK-003](tasks/TASK-003-多语言支持中英文.md) |
| 2026-12-22 | 主窗口全局状态塔灯完成（死灯→物理塔灯）：AlarmService 新增活跃区带追踪（每周期评估刷新通道 正常/接近/超限，恢复即回绿，陈旧 15min 防呆）聚合 GlobalAlarmSnapshot；绿呼吸/黄常亮（接近区 0.8×或 Warning 级）/红闪烁（Critical 级或 PD 离线）+ 悬停明细 tooltip；区带阈值与总览卡片一致；新增 AlarmServiceGlobalStatusTests 8 项，225 项全绿，见 [TASK-004](tasks/TASK-004-主窗口全局状态塔灯.md) |
| 2026-12-22 | 边缘/平台分工边界确立（演进日志 #15 → [Intension §6](docs/intention/Intension.md)）：本工具 = 近场传感采集 + 边缘抖动检测 + 告警铃，不做大型数据分析——长期聚合/跨机柜对比/良率关联/预测 ML/管理大盘归 TMS；依赖 5s 原始流的抖动判定因数据物理约束必须留在本机（TMS 只拿稀疏化数据）；候选池 §4 相应标注 → TMS 侧 |
| 2026-12-22 | 设备身份特征读取（TASK-005）：WBA `ReadModuleInfo`（0x06 厂商指令，vendor/PN/SN/FW/HW）、PD USB 描述符身份（`EnumerateIdentities`）+ MFG 全文存档进诊断报告（不再只进 30 天日志）；**向导配置 DeviceSN 优先用物理 SN**（配置身份=物理身份——换 COM/USB 口 SN 不变，数据连续性不破坏）；WBA 并行批量读取（`ReadAllTelemetry`，30 台墙钟 60s→2s，保 5s 采样红线）；真机验证 COM11 Nistica WBA SN=Z021E60181/FW=7.10.6；235 项全绿 |
| 2026-12-23 | 监控自身健康中心落地：采集/存储真实事件驱动内存快照，顶栏双状态与全启用源最旧成功点「数据可信截至」，独立健康页（各源 cadence/最后成功/连续失败/动态静默阈值 + SQLite/邮件/TMS 最近结果）；采集静默与 SQLite 异常邮件自告警（30min/key 节流）；每日健康邮件（默认关闭、当日游标、失败重试）；修正 TMS 失败被汇总成“无数据”的状态缺口；287 项测试全绿 + Simulated UIA 五数据源/刷新/顶栏入口验证，见 [验证策略](docs/verification/验证策略.md) §7 |
| 2026-12-23 | 数据保护与可重建交付：SQLite Backup API 每日在线备份（临时文件 + integrity_check + 滚动 7 份）与健康页手动备份；一键脱敏支持包（配置/日志/诊断/健康/版本，无完整 DB/密钥/收件人）；真实版本/短提交/构建时间/配置指纹；统一 `scripts/ci.ps1` + GitHub Actions 自包含产物；293 项全绿、备份恢复/泄漏测试、Simulated 一键操作与真实 ZIP 验证，见 [验证策略](docs/verification/验证策略.md) §8 |
| 2026-12-23 | 告警生命周期与通知治理：连续 N 次开事件 / M 次恢复、Warning→Critical 升级、开始/升级/恢复通知去重、同设备短窗口多通道聚合且顺序发送；Simulated 默认禁止真实外发（全邮件路径），默认 Stable + 六类确定性场景；304 项全绿；MultiChannel 实测 6 事件 / 2 设备摘要 / 0 外发，Stable 0 新告警，见 [验证策略](docs/verification/验证策略.md) §9 |
| 2026-12-23 | 通道稳定性分析第一版：原始 15m/1h 指标 + 1 分钟聚合落库（30 天）+ 7 天中位数/MAD 基线 + 绝对噪声/漂移下限 + StabilityDegraded Warning；独立稳定性页和 24h/7d/30d 趋势；新增 `StabilityNoise` 场景；311 项全绿；真实迁移、分钟聚合、历史自动刷新与 UI 7 聚合点验证；修复锁内发布导致的 UI 等待及选择绑定/历史去重问题，见 [验证策略](docs/verification/验证策略.md) §10 |
| 2026-12-23 | 事件中心与运维闭环第一版：事件详情（开始/升级/确认/恢复时间线、峰值/级别/持续时长、机柜与下游工位、同期 WBA/其他事件、通知结果与原因）、Ack/处置备注、维护窗口（只暂停通知）与单事件 Markdown 报告；新增 AlarmNotificationRecord 与迁移；315 项全绿；Simulated 实测 Ack 不伪造恢复、维护可开关、报告含影响面/环境/通知原因，见 [验证策略](docs/verification/验证策略.md) §11 |
| 2026-12-23 | 事件分析与建议检查：事件详情及报告新增「现象 / 证据 / 建议检查」三段，规则覆盖单通道、多通道公共源、StabilityDegraded、设备离线及温度/电压相关性提示；同期环境改为数值 + 本地化模板，不宣称黑盒根因；320 项全绿，Simulated 页面与报告实测公共源建议和分钟稳定性证据，见 [验证策略](docs/verification/验证策略.md) §11 |
| 2026-12-23 | 主动晨检第一版：健康页一键生成 Top N 优先事项（稳定性偏离、接近 Spec、采集异常、SQLite、通知/TMS、备份/磁盘），支持证据/建议/工位定位与 Markdown 导出，不自动发日报；322 项全绿，Simulated 实测 24 通道/5 数据源零问题晨检与导出，见 [验证策略](docs/verification/验证策略.md) §12 |
| 2026-12-24 | 拓扑双端几何一致：新增共享 `LightSourceMonitor.Topology.Core`，运行态/设计器统一节点尺寸、机柜槽位/框、锚点与正交路由；设计器落座持久化，运行态只读同一几何；修复组移动二次吸附与自测模态弹框阻塞；330 项全绿 + 设计器完整 selftest PASS，见 [验证策略](docs/verification/验证策略.md) §13 |
| 2026-12-24 | 拓扑机柜实际模板尺寸复核：发现 `DeviceNodeCard` 未绑定 Height 导致 Auto 高度与引擎不一致，统一为 58px 头部 + 30px 芯片行并绑定 Height；B1 双设备专项 336×228，设计器自测改为按当前几何计算参考线与跨槽位距离；330 项全绿 + selftest PASS，见 [验证策略](docs/verification/验证策略.md) §13 |
| 2026-12-29 | 独立设计器新增批量入柜与批量连线向导：三种批量连线模式、预览、重复跳过、同通道跨目标冲突阻断、整批 Undo/Redo；主监控与 v2 JSON 契约不变；330 项全绿 + 扩展 selftest PASS + UIA 实际操作，见 [机房拓扑设计](docs/design/机房拓扑设计.md) Designer 1.1 |
| 2026-12-29 | TD-05 内置业务模板：标准机柜、工位组、现有分光器链路和 PD 基础光路；预览预检、冲突零副作用、整模板一步撤销；真实规模动作基线 23→11；330 项与两个 selftest 全绿 + UIA 光路创建撤销，见 [机房拓扑设计](docs/design/机房拓扑设计.md) TD-05 |
| 2026-12-29 | TD-04 校验中心与定位：结构问题增加节点 / 连线 / SN 元数据，新增分光器、工位、PD 通道、多下游与循环 Warning；支持过滤和点击滚动定位，保存语义不变；330 项与两个 selftest 全绿 + UIA 验证，见 [机房拓扑设计](docs/design/机房拓扑设计.md) TD-04 |
| 2026-12-29 | TD-03 批量向导效率：通道表达式与勾选双向同步、错误位置、来源 / 目标搜索、名称 / 画布 / 手动排序、选择计数与预览状态色；一对一按显示顺序映射，输入变化使旧预览失效；330 项与两个 selftest 全绿 + UIA 验证，见 [机房拓扑设计](docs/design/机房拓扑设计.md) TD-03 |
| 2026-12-29 | TD-02 批量创建基础图元：机柜 / 分光器 / 工位支持前缀、编号、数量与横纵 / 方阵布局，整块不重叠、整批 Undo/Redo；真实规模动作基线 49→23，版本提升 Designer 1.2.0；330 项与两个 selftest 全绿 + UIA 创建 A01～A16 后一步撤销，见 [机房拓扑设计](docs/design/机房拓扑设计.md) TD-02 |
| 2026-12-29 | TD-01 真实规模建模基准：S2=27 + S3=23 waveplan，38 节点 / 70 连线 / 50 通道，108→49 建模动作基线；新增独立 `--baseline-selftest` PASS，拓扑明确为合成用例而非现场物理接线事实，见 [机房拓扑设计](docs/design/机房拓扑设计.md) TD-01 |
