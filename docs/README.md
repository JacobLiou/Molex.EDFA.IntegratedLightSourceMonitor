# docs/ — 工程知识（Canonical Engineering Knowledge）

工程知识链路：**Intent → Requirement → Architecture → Design → Task → Code → Verification**
（目标：不要求 Agent 从代码反向猜测系统意图。）

| 子目录 | 角色 | 现有文档 |
|---|---|---|
| [intention/](intention/) | WHY：目标、问题、边界、不变量 | [Intension.md](intention/Intension.md) |
| [prd/](prd/) | WHAT：产品需求 | [需求Spec.md](prd/需求Spec.md)（含 UI 假想图） |
| [architecture/](architecture/) | 系统结构与边界 | [集成光源监控工具-技术方案.md](architecture/集成光源监控工具-技术方案.md) |
| [design/](design/) | 实现设计 | [Prototype.md](design/Prototype.md)（UI 原型）、[light_source_monitor_wpf.plan.md](design/light_source_monitor_wpf.plan.md)（实施计划） |
| [verification/](verification/) | 验证策略与证据 | [验证策略.md](verification/验证策略.md) |
| context/（预留） | 项目 / 业务 / 系统背景 | — |
| [spec/](spec/) | 精确行为契约 | [TMS对接-客户端接口需求说明.md](spec/TMS对接-客户端接口需求说明.md)（对外接口契约） |

## 放置规则

> 判断标准：**该信息是否应随 Git Commit 一起回到历史状态？**

- 是 → 本目录（docs/）
- 否，属外部系统动态状态 → 外部 System of Record（经 MCP / API 获取）
- 否，仅当前任务需要 → `.agent/`
- 对未来任务仍有价值 → `decisions/`（ADR）或 `knowledge/`
