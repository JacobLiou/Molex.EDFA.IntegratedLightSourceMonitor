# 机房物理拓扑 — Phase A 设计（JSON 配置只读渲染）

> **文档定位**：SCADA 风格物理拓扑展示的第一期实施设计。WHY（空间映射 = 认知捷径、状态传播、组态/运行两态分离）见演进日志 #17 与 [Intension](../intention/Intension.md) §2 支柱 1（稳定性可视化）。
> **Phase A 边界（用户确认）**：机房布局图（非光路拓扑）；JSON 手写配置（非图形编辑器）；独立导航页（不替换总览页）。Phase B（拖拽编辑器）/ Phase C（光路连线、公共源指认、ack 确认）另立文档。

## 1. 领域模型：独立的位置域

```
机房 Site (TopologySettings.SiteName)
 └─ 机柜 Rack (Row/Column 网格坐标)
     └─ 槽位 Slot (Position 序号 + Label)
         └─ 设备（以 DeviceSN 外键关联采集域 DriverSettings）
             └─ 通道（复用 LaserChannel，含通道 ID）
```

- **位置域与采集域分离**：`TopologySettings`（`Models/TopologySettings.cs`）不侵入 `DriverSettings`，DeviceSN 是唯一外键。换 USB 口不动布局；删拓扑不动采集。
- **配置文件**：`config/TopologyConfig.json`（PascalCase 键，与 appsettings 约定一致）。加载失败/缺失 → 空配置 + 页面引导文案，**不阻断启动**（拓扑是展示增强层）。
- **校验器**（`TopologySettings.Validate`）：未知 SN / 未放置设备 → Warning（软着陆）；重复占位 / 坐标冲突 / 空 RackId → Error（仅日志，不抛异常）。悬空引用双侧兜底：拓扑外的设备进「未放置」收纳区，采集域外的 SN 黄警示显示。

## 2. 状态源（复用告警域已有判定，不重复计算）

| 数据 | 来源 | 消费方式 |
|---|---|---|
| 通道实时区带 | `IAlarmService.GetLiveChannelStates()`（Phase A 新增只读快照接口） | 每次采集周期 + 30s 陈旧定时器 |
| 全局塔灯 | `GlobalStatusChanged` 事件 | 页头状态文本 |
| 新告警 | `AlarmRaised` 事件 | 通道/机柜闪烁（30s 兜底停止，恢复随区带转绿） |
| PD 设备在线 | `PdDeviceConnectionChanged` | 设备在线灯 |
| WBA 在线+温度 | `WbaTelemetryAcquired` | 在线灯 + 机柜角标温度（15min 静默判离线） |
| WM 波长服务通道 | （Phase A 不上拓扑）通道 ID 为负数编码，塔灯照常计数 | — |

- **区带语义对齐**：TopologyZone = 告警域 LiveChannelZone + None（灰：无数据/离线/陈旧）。no-data 必须显式灰显，而非沿用旧值（方法论文档 no-data alarm 原则）。
- **最坏优先传播**：通道 → 设备 → 机柜（`Services/Topology/TopologyProjection.cs` 纯函数，单测覆盖）。

## 3. 视觉与交互（`Views/TopologyPage.xaml`）

- **平静即正常**（ISA-101）：正常=低刺激暗色；Approach=黄边；Violation=红边 + Storyboard 闪烁；离线/陈旧=灰。
- 三级结构：页头（机房名 + 塔灯 + 图例）→ 机房俯视（Canvas 网格定位，机柜 160×180 色块，含设备微缩块与在线计数）→ 点击机柜右侧下钻（槽位徽标 + 设备卡 + 通道 chips + Tooltip 实时值）。
- 底部「未放置设备」收纳条；WM 波长表通道 Phase A 不进拓扑。

## 4. 关键实现约束

- **单向数据流不变**：拓扑页纯订阅（事件 → Dispatcher marshal → UI），无反向控制流（Intension §7.6）；页面上的任何"编辑"（Phase B）只写配置文件，**永远不触碰硬件**（红线 1）。
- **UI 不被 IO 阻塞**：状态刷新全部来自内存事件（单例服务），无 IO。
- **Simulated 一等公民**：拓扑在 Simulated 模式全流程可验证（本次交付已验证：导航/俯视/下钻/塔灯/WBA 温度角标/未放置区）。

## 5. 验证记录（2026-12-22）

- `dotnet build` 零错误零警告；`dotnet test` 262 全绿（新增：`TopologySettingsTests` ×8、`TopologyProjectionTests` ×6、`AlarmServiceLiveStateSnapshotTests` ×5）。
- Simulated 端到端（UI Automation）：导航至拓扑页 → 3 机柜渲染 → 点击机柜 B1 → 槽位 #1/#2、SIM-PD-002 通道 chips、WBA-002 温度角标、"在线 1/2" 计数、塔灯实时变化（6→7 通道超限）全部正确。
- 已知边界：闪烁动画依赖 Simulated 告警自然触发，逻辑与 XAML 已编译验证，真机复验留给 TASK 级硬件验证。

## 6. Phase B/C 路线（未实施）

- **Phase B — 动态搭建**：拓扑编辑模式（工程态/运行态切换）：拖机柜入网格、槽位绑 DeviceSN、保存 JSON；告警列表 ↔ 拓扑双向联动（点告警 fly-to 高亮）。
- **Phase C — 光路语义**：通道→工位连线层；多通道同步抖高亮公共上游（把 Intension §2.5 相关性"指认"变成视觉事实）；ISA-18.2 ack 确认机制。
