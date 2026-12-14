# TASK-002 开机自启 / 看门狗 / 单实例保护

> 状态：done ｜ 来源：演进日志 #8 ｜ 验证：[docs/verification/验证策略.md](../docs/verification/验证策略.md) §5

## 目标

7×24 无人值守运行加固三件套（对应 TODO P0.5-D 与 P1）：

1. **单实例保护**：命名 Mutex `Local\LightSourceMonitor.SingleInstance`，覆盖 GUI / `--diag` / `--scan` 全模式（防止 CLI 诊断与 GUI 采集并发访问 USB / 串口硬件）；重复启动激活已有主窗口并以退出码 3 退出。
2. **开机自启**：HKCU `Software\Microsoft\Windows\CurrentVersion\Run` 注册表键（当前用户登录后自启，无需管理员），设置页「通用设置 → 开机自启 / 看门狗守护」一键开关。
3. **看门狗守护进程**：`src/LightSourceMonitor.Watchdog`（net8.0 WinExe 无窗口、零 NuGet 依赖），登录后由它拉起并守护主程序。

## 守护语义（看门狗）

| 场景 | 行为 |
|---|---|
| 主程序未运行（看门狗启动时） | 拉起 |
| 主程序崩溃（非 0 退出码） | 自动重启（限流） |
| 主程序正常退出（退出码 0，用户主动退出） | 空闲待命不重启；30s 内出现后继实例则继续接管 |
| 退出码 3（单实例拦截） | 不视为崩溃，下轮轮询接管已存在实例 |
| 心跳超 3 分钟未更新（进程存活但冻结） | 强杀并重启（`Environment.TickCount64` 单调时钟判定，防 NTP 跳变误杀） |
| 1 小时内重启超 6 次 | 进入 30 分钟冷却（防重启风暴） |
| `logs/watchdog.stop` 文件出现 | 自删除并退出（设置页关闭自启时写入） |

心跳由主程序全模式（GUI / CLI）每 30s 覆写 `logs/heartbeat.txt`（`Services/Runtime/AppHeartbeat`，独立定时器不依赖采集循环——GUI 设备诊断暂停采集期间不误杀）。

## 关键设计决策

- **自启注册指向看门狗而非主程序**：主程序崩溃后无人可拉起，Run 键 → 看门狗 → 主程序才是完整守护链。
- **设置页「应用并重启」传 `--handoff`**：新实例等待旧实例释放 Mutex（≤15s）后接管，消除「先 start 后 shutdown」的双开竞态。
- **单实例拦截 CLI 模式**：CLI 诊断无法暂停 GUI 的采集（跨进程），并发运行会互抢 USB / 串口；提示「请先退出主程序」，退出码 3。
- **心跳独立于采集循环**：挂起检测的对象是「进程冻结」而非「采集停止」（后者属 TODO「监控自身心跳自告警」）。

## 文件清单

- `src/LightSourceMonitor.Watchdog/`（csproj + Program.cs）：看门狗守护进程
- `src/LightSourceMonitor/App.xaml.cs`：单实例 Mutex + 激活事件监听 + 心跳启动 + DI 注册
- `src/LightSourceMonitor/Services/Runtime/AppHeartbeat.cs`：心跳写入器
- `src/LightSourceMonitor/Services/Runtime/IAutoStartService.cs` / `AutoStartService.cs`：Run 键 + 看门狗生命周期
- `src/LightSourceMonitor/ViewModels/SettingsViewModel.cs`：自启开关（失败回弹）+ `--handoff` 重启
- `src/LightSourceMonitor/Views/SettingsPage.xaml`：设置页 Expander

## 验收标准

- `dotnet build src/LightSourceMonitor.sln` 零错误（看门狗 exe 自动复制到主程序输出目录）。
- 验证清单见 [验证策略 §5](../docs/verification/验证策略.md)（单实例 / CLI 拦截 / 心跳 / 自启开关 / 崩溃自愈 / 正常退出不重启 / 挂起检测 / 交接重启 / 风暴抑制），全部通过。

## 已知边界

- 自启为「登录后」语义（HKCU Run 需用户会话；工控机通常配自动登录）；系统级开机前监控（Windows 服务）不在范围。
- 看门狗开启时运行 CLI 诊断：全模式心跳保证不误判挂起；诊断以非 0 码结束时看门狗会拉起 GUI（产线语义下为期望行为，联调期间建议关闭自启）。
- 心跳写失败（磁盘满）会触发误杀循环，但同场景下 DB / 日志同样故障，且被风暴抑制限流兜底。
