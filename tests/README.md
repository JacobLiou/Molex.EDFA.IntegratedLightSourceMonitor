# tests/ — 可执行验证（xUnit 单元测试）

```bash
dotnet test src/LightSourceMonitor.sln   # 192 项，全部不依赖真实硬件
```

工程：[LightSourceMonitor.Tests/LightSourceMonitor.Tests.csproj](LightSourceMonitor.Tests/LightSourceMonitor.Tests.csproj)
（xUnit，net8.0-windows10.0.19041 + `UseWPF` + `PlatformTarget=x86`，已加入 [src/LightSourceMonitor.sln](../src/LightSourceMonitor.sln)，
经 `InternalsVisibleTo` 访问主工程 internal 成员）。

> 运行前提：本机安装 **x86 .NET 8 运行时**（主工程为 x86 WPF exe，测试宿主须同为 x86）。

## 覆盖范围

| 层 | 测试类 | 覆盖点 |
|---|---|---|
| Domain | DriverSettingsTests、WavelengthServiceSettingsTests、WmAlarmChannelIdsTests、AsyncHelperTests | 驱动配置校验与回退、WM 有效容差解析、WM 告警通道 ID 编解码、事件安全触发 |
| Data / Infra | MonitorDbContextTests、LegacySchemaRepairTests、RuntimeJsonConfigServiceTests | 表与索引完整性、旧库无损修复（幂等）、JSON 配置读写（camelCase / 注释容忍 / 原子写） |
| Services | AlarmServiceThresholdTests、AlarmServiceWmChannelTests、AlarmServiceEmailThrottleTests、TrendServiceLttbTests、TrendServiceQueryTests、ChannelCatalogTests、TmsUploadServiceTests、EmailServiceTests | 告警阈值分级（Warning / Critical 1.5× 边界）、WM 波长告警、邮件节流、LTTB 降采样、趋势查询与 30 天清理、通道目录稳定 ID、TMS 上报（回环假服务器）、告警邮件载荷与趋势摘要 |
| Drivers | WbaFrameTests、PdConversionsTests、WavelengthServiceDriverSimulatedTests、SimulatedPdArrayDriverTests、PdDriverManagerTests | WBA `DD` 帧解析与 XOR 校验、PD raw→dBm 换算、模拟驱动行为（双模式红线）、PD 设备管理状态机 |

配套的最小可测性重构（行为不变）：`Drivers/WbaFrame.cs`、`Drivers/PdConversions.cs`（internal 静态纯函数类，
指令基准来自 [knowledge/domain/WBA指令.txt](../knowledge/domain/WBA指令.txt)）。

## 测试基础设施（TestHelpers/）

- `SqliteTestDb`：内存 / 临时文件 SQLite + scoped `MonitorDbContext` 的 ServiceProvider
- `LoopbackHttpServer`：127.0.0.1 回环极简 HTTP 服务器（支持 Content-Length 与 chunked 请求体）
- `FakeEmailService` / `FakeRuntimeJsonConfigService` / `FakePdArrayDriver`：可脚本化假实现

## 明确不覆盖（由其他验证层负责）

- AcquisitionService 采集主循环、DataRetentionService 小时级清理（宿主循环依赖时间注入重构后才可测）
- WbaDriver / PdArrayDriver 真实硬件 IO（libusbK / 串口，见 [TASK-001](../tasks/TASK-001-真实硬件模式联调与稳定性验证.md)）
- ViewModel / View（WPF 表现层，Simulated 模式人工检查）
- WbaDeviceManager（`WbaDriver` 为具体类未抽接口，待后续重构）
