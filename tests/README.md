# tests/ — 可执行验证（预留）

当前验证依赖构建 + Simulated 模式人工检查（见 [docs/verification/验证策略.md](../docs/verification/验证策略.md)）。

建立测试工程时（建议 `LightSourceMonitor.Tests`，xUnit）优先覆盖：

- 告警阈值分级判定（Warning / Critical 边界）
- LTTB 降采样
- WBA 串口帧解析与 XOR 校验
- PD raw → dBm 换算
