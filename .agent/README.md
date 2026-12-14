# .agent/ — Agent 运行时上下文（Ephemeral）

只服务于当前执行：`memory/`、`plans/`、`sessions/`、`traces/`、`state/`。

生命周期结束后，仅将真正有长期价值的信息提升为 ADR（`decisions/`）、知识文档（`docs/`、`knowledge/`）或经验记忆；其余随会话丢弃。

除本 README 外全部不入库（见根 `.gitignore`）。放置判断：**该信息是否应随 Git Commit 回到历史状态？** 是 → 不属于这里。
