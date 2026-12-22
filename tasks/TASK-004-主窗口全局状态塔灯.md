# TASK-004 主窗口全局状态塔灯

> 状态：done（225 项测试全绿，含新增 8 项塔灯回归；Simulated 冒烟验证评估链路） ｜ 来源：演进日志 #14

## 目标

主窗口顶栏状态灯从"永远绿色常亮"（`UpdateGlobalStatus` 从无调用方）变为**物理塔灯语义**——让人扫一眼就知道系统处于什么状态，无需读任何数值：

| 灯 | 触发条件 | 动画 | 语义（对齐 [Intension §4.2](../docs/intention/Intension.md)） |
|---|---|---|---|
| 🟢 绿 | 全部通道在 Spec 内且设备在线 | 呼吸（1s，"活着"） | 正常 |
| 🟡 黄 | 有通道进入接近区（>0.8×阈值，尚未超限）或有 Warning 级超限 | 常亮 | 该关注了 |
| 🔴 红 | 有 Critical 级超限或 PD 设备离线 | **闪烁**（0.5s） | 该行动了 / 失明 |

悬停状态灯显示明细 tooltip：`严重告警 N · 警告 N · 接近阈值 N`（离线时为 `PD 设备连接中断`）。

## 关键设计决策

- **权威数据源是 AlarmService 而非页面 VM**：告警事件是"越限瞬间"的一次性记录，塔灯需要"当前还在不在限外"的**持续状态**。AlarmService 是单例且每个采集周期对每通道全量评估——在 `EvaluateAsync`/`EvaluateWavelengthServiceChannelAsync` 内同步刷新通道活跃区带（正常/接近/超限），聚合为 `GlobalAlarmSnapshot`。页面 VM 是 transient（语言切换会重建），不能做权威源。
- **区带阈值与总览页通道卡片完全一致**（>1.0×阈值=超限，>0.8×=接近）——两处灯色语义不会互相矛盾。
- **恢复即回绿**：状态随每周期评估刷新，越限恢复后灯立即变化（区别于一次性告警事件与 30min 邮件节流）。
- **设备离线 = 红灯**：监控失明本身就是故障（数据不可得 ≠ 一切正常）；由 `AcquisitionService.PdConnectionChanged` 驱动。
- **陈旧防呆**：停止评估的通道（设备/服务静默）超过 15 分钟不计入塔灯，避免陈旧状态锁死灯色（真正的"数据沉默自告警"仍属 TODO 候选 §4-a）。
- **枚举驱动 + 三语词典**：`GlobalStatusKind` 新增 `Warning`；灯色/动画由 XAML DataTrigger 驱动（红闪经 `BeginStoryboard`/`StopStoryboard` 成对进出，切换状态正确停掉上一个动画）；文本/tooltip 走既有本地化词典（`App.StatusWarning` 等新键）。

## 文件清单

- `Services/Alarm/IAlarmService.cs`：`GlobalAlarmLevel` / `GlobalAlarmSnapshot` / `CurrentStatus` / `GlobalStatusChanged`
- `Services/Alarm/AlarmService.cs`：活跃区带追踪（PD + WM 双字典）+ 快照聚合 + 变化事件
- `ViewModels/MainViewModel.cs`：订阅告警快照与 PD 连接事件（SafeDispatcherInvoke 回 UI 线程）、`GlobalStatusTooltip`、语言切换时重生成文本
- `Views/MainWindow.xaml`：三色触发器 + 红灯闪烁 + tooltip
- `Resources/Strings/Strings.*.xaml`：`App.StatusWarning` / `App.StatusTooltip` / `App.TooltipNormal` / `App.TooltipOffline`
- `tests/…/AlarmServiceGlobalStatusTests.cs`：8 项回归（区带分级 / 恢复回绿 / 事件只在变化时触发 / 多通道取最差 / WM 追踪）

## 验收证据

- `dotnet test`：225/225 全绿（新增 8 项）
- Simulated GUI 冒烟：WM 多通道 Critical 超限持续评估（日志可见 7 通道越限）→ 塔灯红闪路径触发；无异常
- 既有告警行为（事件 / 落库 / 邮件节流）不受影响（AlarmServiceThresholdTests / EmailThrottleTests / WmChannelTests 原样全绿）

## 已知边界

- WBA 设备离线暂不点红（仅 PD 连接参与塔灯）；WM 波长服务静默走 15 分钟陈旧忽略，"沉默显式告警"仍属候选池 §4-a。
- 塔灯不区分具体通道（明细看 tooltip 与总览页卡片）；点击灯跳转告警页为后续可选增强。
- 塔灯级别粒度 = 最差通道（Warning 超限与接近区同为黄灯——语义都是"该关注"）。
