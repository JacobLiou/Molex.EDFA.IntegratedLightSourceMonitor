# TASK-001 真实硬件模式联调与稳定性验证

> 状态：in-progress ｜ 来源：演进日志 #7 ｜ 验证策略：[docs/verification/验证策略.md](../docs/verification/验证策略.md)

## 目标

1. `Driver.Mode=Hardware` 下三类驱动真实联调：PD 阵列（libusbK USB，VID `0x05A6`/PID `0x49A5`）、波长计（UDL COM）、WBA（RS-232 `DD` 帧协议）。
2. 通盘稳定性与性能验证（7×24 视角）。

## 验收标准

- 三类设备真实模式下稳定采集：断线自动重连、指数退避、连续异常熔断 30s 生效。
- Simulated 模式回归不劣化（四页功能与既有修复不回退）。
- `dotnet build` 零错误。
- 性能：UI 无卡顿（采集 / 落库 / 告警评估不阻塞 UI 线程）、内存长期平稳、SQLite 无膨胀（30/90 天保留清理生效）。

## 验证方式

见 [docs/verification/验证策略.md](../docs/verification/验证策略.md) §3（真实硬件 checklist）。
