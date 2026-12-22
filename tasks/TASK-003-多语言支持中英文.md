# TASK-003 多语言支持（中文 / 英文）

> 状态：done（Simulated 全链路验证 + 217 项测试全绿；真机场景不涉及语言差异） ｜ 来源：演进日志 #13

## 目标

界面、告警邮件、CLI 诊断输出全面支持 **中文（zh-CN）/ 英文（en-US）** 双语：

1. **运行时即时切换**——设置页「通用设置 → 界面语言」下拉选择，全界面（含主窗口标题 / 状态栏 / 四页 / 对话框 / Toast）立即生效，无需重启。
2. **默认跟随操作系统**——首次运行未配置时，`zh-*` 系统显示中文，其余显示英文；用户手动选择后写入 `config/UiConfig.json` 持久化。
3. **全量范围**——GUI 静态文案、ViewModel 状态文本、图表轴名/系列名、告警邮件主题与正文、`--diag`/`--scan` CLI 控制台输出、配置校验错误消息、诊断报告文本，全部双语。

## 技术方案（经典 WPF 资源字典）

| 部件 | 实现 |
|---|---|
| 词典 | `Resources/Strings/Strings.zh-CN.xaml`（379 键，**回退基线**）+ `Strings.en-US.xaml`（同键集英文） |
| XAML 取词 | `Text="{DynamicResource Key}"`——热切换由 WPF DynamicResource 机制天然支持 |
| 带参格式 | `Converters/LocalizedFormatConverter`（`ConverterParameter` 传 key，`{0}` 占位绑定值） |
| C# 取词 | `ILocalizationService.GetString/GetFormat`（DI 注入）；`L10n` 静态门面（无 DI 路径：模型校验 / CLI / XAML 转换器） |
| 热切换 | `LocalizationService.ApplyLanguage` 替换 `Application.Resources.MergedDictionaries` 中的词典；**zh 恒为基础、目标语言后合并覆盖**（en 缺键自动回退中文，再缺回退 key 本身并记警告日志） |
| 线程安全 | 加载时抽取字符串快照到不可变 Dictionary（引用原子替换）——邮件 / TMS 等后台线程可安全取词 |
| 持久化 | `config/UiConfig.json`（原子写：tmp + replace），与业务配置（Acquisition/Email/Tms）分离 |
| 页面重建 | `MainViewModel` 订阅 `LanguageChanged`：释放旧页面 VM（IDisposable）、清空页面缓存、重新导航——transient VM 重构造时取新词（XAML 侧由 DynamicResource 自更新） |

## 关键设计决策

- **逻辑耦合字符串枚举化**（本地化的前提）：主窗口全局状态 `"正常"/"告警"` → `GlobalStatusKind` 枚举 + 本地化显示文本（XAML 触发器改绑枚举）；趋势/告警页时间范围与等级筛选字符串数组 → `TimeRangeKind`/`AlarmLevelFilter` 枚举 + `Label` 动态取词的选项包装（`FilterOptions.cs`）；趋势 WM 分组键 `"未配置…"` → 语言无关键（`band:1310` / `unspecified`）+ 本地化标题。
- **HandyControl 内置文案不可控**——HC 3.5.1 的语言资源是 resx（`Lang.Culture`），本 NuGet 包**仅内置中文**且无英文卫星包；退出确认框改用应用自有 `Views/AppDialog`（按钮走词典，双语可控），HC MessageBox 弃用。
- **邮件/CLI 与 UI 同语言**——EmailService 注入 `ILocalizationService`，主题/正文/趋势摘要取当前语言；`--diag`/`--scan` 输出同。
- **日志保持双语混合现状**——Serilog 日志面向工程师排障，不做本地化（仅用户可见输出迁移）。
- **布局适配**——英文更长：本地化列宽 `Width` → `MinWidth`（如告警页 60→70、设置页诊断表各列），导航标签（Overview/Settings）在 72px 侧栏内可容纳。
- **词典加载防御**——HC 词典加载失败仅降级（log warning），应用词典失败不影响启动结构；`L10n` 未注入时回退 key 本身（安全降级，测试进程依赖此特性）。
- **启动顺序**——Serilog bootstrap 提前到 `OnStartup` 最前（本地化初始化先于单实例检测，重复实例提示也要取词），日志能捕获最早启动异常。

## 文件清单（新增）

- `Resources/Strings/Strings.zh-CN.xaml` / `Strings.en-US.xaml`：双词典（379 键，键集一致）
- `Services/Localization/ILocalizationService.cs` / `LocalizationService.cs` / `L10n.cs` / `AlarmText.cs`
- `Converters/LocalizedFormatConverter.cs`
- `Views/AppDialog.xaml(.cs)`：应用自有确认/提示对话框
- `ViewModels/FilterOptions.cs`：TimeRangeKind / AlarmLevelFilter 枚举 + 选项包装
- `tests/…/TestHelpers/FakeLocalizationService.cs` + `TestModuleInitializer.cs`：测试用中文词典（ModuleInitializer 注入 L10n 门面，既有断言不变）

## 文件清单（修改，除上述外）

- 全部 6 个 XAML 视图 + code-behind（TrendPage 导出、MainWindow 退出确认）
- 5 个 ViewModel（枚举重构 + 状态文本取词 + 语言选择器接线）
- `App.xaml.cs`（启动顺序 + CLI/对话框文本）、`App.xaml`（LocFormat 转换器注册）
- `EmailService` / `AlarmService` / `TmsUploadService` / `AutoStartService` / `DeviceDiagnosticsService` + `DiagnosticsModels` / `DriverSettings` / `WavelengthServiceSettings`（用户可见文本迁移）
- `AcquisitionService`：新增 `LastWavelengthTable` 快照（语言切换页面重建后即时回放波长表，不等下一次 WM 扫描）
- `EmailServiceTests`（构造参数 + 一处断言跟随本地化）

## 验收证据

- `dotnet build src/LightSourceMonitor.sln`：零错误零警告
- `dotnet test src/LightSourceMonitor.sln`：217/217 全绿
- **键审计**：XAML `DynamicResource`/`ConverterParameter` 与 C# `L10n.Get` 引用的全部键均在词典中（脚本比对，双词典键集一致）
- **`--diag` 实测**（本机，2026-12-22）：默认中文输出完整；写 `config/UiConfig.json → "en-US"` 后同命令输出完整英文（诊断报告 / CLI 文案 / 配置校验），移除配置回中文
- **GUI 冒烟**（Simulated，8s）：窗口正常启动、词典应用日志 `UI language applied: zh-CN`、DB 迁移、采集循环、告警评估、邮件 API 全链路无异常
- **残留扫描**：Views/ViewModels 用户可见中文为零（词典 / 注释 / 日志 / 语言显示名除外）

## 已知边界

- HandyControl 控件库内置文案（如分页控件）仅中文资源可用（NuGet 包未带英文卫星包）；本应用界面未使用带文案的 HC 内置控件，实际不受影响。
- CSV/PNG 导出文件名与 CSV 列头：列头已双语（跟随界面语言），文件名（`trend_pd_*.csv`）保持英文技术命名。
- 语言切换瞬间重建当前页：趋势图数据即时重载（有短暂加载态），属预期。
- 邮件语言 = 发送时界面语言（后台告警线程读取切换时的快照）。
