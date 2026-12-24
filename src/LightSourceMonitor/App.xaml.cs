using System.IO;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Serilog;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LightSourceMonitor.Data;
using LightSourceMonitor.Drivers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Acquisition;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Backup;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Config;
using LightSourceMonitor.Services.Diagnostics;
using LightSourceMonitor.Services.Email;
using LightSourceMonitor.Services.Health;
using LightSourceMonitor.Services.Incident;
using LightSourceMonitor.Services.Inspection;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Services.Retention;
using LightSourceMonitor.Services.Runtime;
using LightSourceMonitor.Services.Support;
using LightSourceMonitor.Services.Stability;
using LightSourceMonitor.Services.Tms;
using LightSourceMonitor.Services.Trend;
using LightSourceMonitor.ViewModels;
using LightSourceMonitor.Views;

namespace LightSourceMonitor;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\LightSourceMonitor.SingleInstance";
    private const string ActivateEventName = @"Local\LightSourceMonitor.Activate";
    private const int HandoffWaitMs = 15_000;

    /// <summary>重复实例退出码：已有实例在运行（GUI 与 --diag/--scan 全模式互斥）。</summary>
    public const int ExitCodeAlreadyRunning = 3;

    private static readonly JsonSerializerOptions CliJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private IHost _host = null!;
    private string[] _startupArgs = Array.Empty<string>();
    private bool _diagMode;
    private bool _scanMode;
    private LocalizationService _localization = new();

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateSignal;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _startupArgs = e.Args ?? Array.Empty<string>();
        _diagMode = _startupArgs.Contains("--diag", StringComparer.OrdinalIgnoreCase);
        _scanMode = _startupArgs.Contains("--scan", StringComparer.OrdinalIgnoreCase);

        // ── Serilog bootstrap（最早配置：单实例 / 本地化初始化的异常也能留痕）──
        ConfigureBootstrapLogging();
        Log.Information("=== LightSourceMonitor starting ===");

        // ── 本地化（先于单实例检测初始化：重复实例提示 / CLI 输出 / 早期异常框都需取词）──
        // 资源词典在此合并进 Application.Resources，语言选择读取 config/UiConfig.json（缺省跟随 OS）
        _localization.Initialize();
        L10n.Configure(_localization);

        // ── 单实例保护（全模式互斥：防止 CLI 诊断与 GUI 采集并发访问 USB/串口硬件）──
        var handoff = _startupArgs.Contains("--handoff", StringComparer.OrdinalIgnoreCase);
        if (!TryAcquireSingleInstance(handoff))
        {
            Shutdown(ExitCodeAlreadyRunning);
            return;
        }

        // ── 进程存活心跳（全模式，供看门狗挂起检测）─────────────────────
        AppHeartbeat.Start();

        // ── Global exception handlers ──────────────────────────────────
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            await InitializeApplicationAsync();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Application startup failed");
            Views.AppDialog.Alert(L10n.Get("App.StartupFailedTitle"),
                L10n.GetFormat("App.StartupFailedText", ex.Message));
            Shutdown(1);
        }
    }

    private static void ConfigureBootstrapLogging()
    {
        var logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
        Directory.CreateDirectory(logDir);

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.WithProperty("App", "LightSourceMonitor")
            .WriteTo.Console()
            .WriteTo.File(
                Path.Combine(logDir, "log-.txt"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    private async Task InitializeApplicationAsync()
    {
        LiveCharts.Configure(config => config
            .AddSkiaSharp()
            .AddDarkTheme());

        _host = Host.CreateDefaultBuilder()
            .UseContentRoot(AppContext.BaseDirectory) // 配置根固定为 exe 目录，避免从任意 cwd 启动时静默回退默认配置
            .UseSerilog()
            .ConfigureServices((context, services) =>
            {
                // Driver 配置来源：appsettings.json 的 Driver 节为基线；
                // config/DriverConfig.json（设备接入向导产物）存在时【整体覆盖】——专用文件而非
                // appsettings 叠加层，避免 .NET 配置按键合并导致基础 Driver 数组残留污染
                var driverSettings = context.Configuration.GetSection("Driver").Get<DriverSettings>() ?? new DriverSettings();
                var wizardConfigPath = Path.Combine(AppContext.BaseDirectory, "config", "DriverConfig.json");
                if (File.Exists(wizardConfigPath))
                {
                    try
                    {
                        var wizardSettings = JsonSerializer.Deserialize<DriverSettings>(
                            File.ReadAllText(wizardConfigPath), CliJsonOptions);
                        if (wizardSettings != null)
                        {
                            driverSettings = wizardSettings;
                            Log.Information("Driver config overridden by wizard file: {Path}", wizardConfigPath);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Failed to load config/DriverConfig.json; falling back to appsettings.json Driver section");
                    }
                }

                services.AddSingleton<IOptions<DriverSettings>>(Options.Create(driverSettings));
                services.AddSingleton<IOptions<TopologySettings>>(Options.Create(LoadTopologySettings()));
                services.AddSingleton<ILocalizationService>(_localization);
                services.Configure<WavelengthServiceSettings>(context.Configuration.GetSection("WavelengthService"));
                services.Configure<SimulationSettings>(context.Configuration.GetSection("Simulation"));
                services.Configure<StabilityOptions>(context.Configuration.GetSection("Stability"));
                services.Configure<IncidentAnalysisOptions>(context.Configuration.GetSection("IncidentAnalysis"));
                services.Configure<MorningInspectionOptions>(context.Configuration.GetSection("MorningInspection"));
                services.Configure<AlarmEmailOptions>(context.Configuration.GetSection("AlarmEmail"));
                services.AddHttpClient(nameof(EmailService));

                var dbPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "monitor.db");
                services.AddDbContext<MonitorDbContext>(opts =>
                    opts.UseSqlite($"Data Source={dbPath}"),
                    ServiceLifetime.Transient);

                var wmServiceSettings = context.Configuration.GetSection("WavelengthService").Get<WavelengthServiceSettings>() ?? new WavelengthServiceSettings();
                var validation = driverSettings.ValidateConfiguration();
                var effectiveDevices = driverSettings.GetEffectiveDevices();
                var enabledChannelCount = effectiveDevices.Sum(d => d.Channels.Count(c => c.IsEnabled));

                Log.Information("Driver config loaded: mode={Mode}, devices={DeviceCount}, enabledChannels={ChannelCount}",
                    driverSettings.Mode,
                    effectiveDevices.Count,
                    enabledChannelCount);

                foreach (var warning in validation.Warnings)
                    Log.Warning("Driver config warning: {Warning}", warning);

                foreach (var error in validation.Errors)
                    Log.Error("Driver config error: {Error}", error);

                if (!validation.IsValid)
                {
                    if (!_diagMode && !_scanMode)
                    {
                        throw new InvalidOperationException(L10n.Get("App.DriverConfigInvalid"));
                    }

                    // 诊断/扫描模式下不阻断启动：配置问题由诊断报告逐项列出
                    Log.Warning("Driver 配置无效 — CLI 工具模式（--diag/--scan）继续运行，将在报告中列出全部配置问题");
                }

                var useSimulated = string.Equals(driverSettings.Mode, "Simulated", StringComparison.OrdinalIgnoreCase);
                if (useSimulated)
                {
                    services.AddTransient<IPdArrayDriver, SimulatedPdArrayDriver>();
                    services.AddSingleton<IWavelengthMeterDriver, SimulatedWavelengthMeterDriver>();
                    services.AddSingleton<IWbaDeviceManager, SimulatedWbaDeviceManager>();
                    Log.Information("Driver mode: Simulated");
                }
                else
                {
                    services.AddTransient<IPdArrayDriver, PdArrayDriver>();
                    services.AddSingleton<IWavelengthMeterDriver, WavelengthMeterDriver>();
                    services.AddTransient<IWbaDriver, WbaDriver>();
                    services.AddSingleton<Func<IWbaDriver>>(sp => () => sp.GetRequiredService<IWbaDriver>());
                    services.AddSingleton<IWbaDeviceManager, WbaDeviceManager>();
                    Log.Information("Driver mode: Hardware");
                }

                services.AddSingleton<Func<IPdArrayDriver>>(sp => () => sp.GetRequiredService<IPdArrayDriver>());
                services.AddSingleton<IPdDriverManager, PdDriverManager>();
                services.AddSingleton<IDeviceDiagnosticsService, DeviceDiagnosticsService>();

                if (string.Equals(wmServiceSettings.Mode, "SimulatedCom", StringComparison.OrdinalIgnoreCase))
                {
                    services.AddSingleton<IWavelengthServiceDriver, SimulatedComWavelengthServiceDriver>();
                    Log.Information("Wavelength service mode: SimulatedCom ({ComPort}@{BaudRate})", wmServiceSettings.ComPort, wmServiceSettings.BaudRate);
                }
                else
                {
                    services.AddSingleton<IWavelengthServiceDriver, WavelengthServiceDriver>();
                    Log.Information("Wavelength service mode: Socket ({Host}:{Port})", wmServiceSettings.Host, wmServiceSettings.Port);
                }
                services.AddSingleton<IAlarmService, AlarmService>();
                services.AddSingleton<IChannelStabilityService, ChannelStabilityService>();
                services.AddSingleton<IChannelCatalog, ChannelCatalog>();
                services.AddSingleton<IRuntimeJsonConfigService, RuntimeJsonConfigService>();
                services.AddSingleton<IAutoStartService, AutoStartService>();
                services.AddSingleton<IMaintenanceService, MaintenanceService>();
                services.AddSingleton<IEmailService, EmailService>();
                services.AddSingleton<IAcquisitionService, AcquisitionService>();
                services.AddSingleton<ITmsService, TmsUploadService>();
                services.AddHostedService(sp => (TmsUploadService)sp.GetRequiredService<ITmsService>()); // 上传循环接线：同单例实例周期执行
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton<IRuntimePaths, RuntimePaths>();
                services.AddSingleton<IBuildInfoService, BuildInfoService>();
                services.AddSingleton<IDatabaseBackupService, DatabaseBackupService>();
                services.AddHostedService(sp => (DatabaseBackupService)sp.GetRequiredService<IDatabaseBackupService>());
                services.AddSingleton<ISupportPackageService, SupportPackageService>();
                services.AddSingleton<IIncidentDetailService, IncidentDetailService>();
                services.AddSingleton<IMorningInspectionService, MorningInspectionService>();
                services.AddSingleton<IRuntimeHealthService, RuntimeHealthService>();
                services.AddHostedService(sp => (RuntimeHealthService)sp.GetRequiredService<IRuntimeHealthService>());
                services.AddSingleton<ITrendService, TrendService>();
                services.AddHostedService<DataRetentionService>();

                services.AddSingleton<MainViewModel>();
                services.AddTransient<OverviewViewModel>();
                services.AddTransient<TopologyViewModel>();
                services.AddTransient<TrendViewModel>();
                services.AddTransient<AlarmViewModel>();
                services.AddTransient<IncidentDetailViewModel>();
                services.AddTransient<MorningInspectionViewModel>();
                services.AddTransient<HealthViewModel>();
                services.AddTransient<StabilityViewModel>();
                services.AddTransient<SettingsViewModel>();

                services.AddSingleton<MainWindow>();
            })
            .Build();

        // --diag：CLI 诊断模式（不显示主窗、不迁移 DB、不启动采集），跑完直接退出
        if (_startupArgs.Contains("--diag", StringComparer.OrdinalIgnoreCase))
        {
            await RunDiagnosticsCliAsync();
            return;
        }

        // --scan：CLI 设备扫描模式（发现 + WBA 识别 + 生成接入配置片段），跑完直接退出
        if (_scanMode)
        {
            await RunScanCliAsync();
            return;
        }

        var mainWindow = _host.Services.GetRequiredService<MainWindow>();
        mainWindow.Show();

        // Apply any pending EF Core migrations (creates / upgrades the DB schema)
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
            await db.Database.MigrateAsync();
            var repaired = await LegacySchemaRepair.EnsureNoLegacyLaserChannelForeignKeysAsync(db);
            if (repaired)
                Log.Warning("Detected legacy LaserChannels FK constraints in existing DB; schema was repaired automatically.");
            Log.Information("Database migrated successfully");
        }

        await _host.StartAsync();

        var acq = _host.Services.GetRequiredService<IAcquisitionService>();
        await acq.StartAsync();
        Log.Information("Acquisition service started");
    }

    // ── 单实例保护 ──────────────────────────────────────────────────

    /// <summary>
    /// 加载机房拓扑配置（config/TopologyConfig.json，缺失或损坏时空配置——拓扑页显示引导文案，不阻断启动）。
    /// v1（层级树）自动迁移 v2（统一图模型）；与采集域（DriverSettings）通过 DeviceSN 弱关联。
    /// </summary>
    private static TopologySettings LoadTopologySettings()
    {
        try
        {
            var topologyPath = Path.Combine(AppContext.BaseDirectory, "config", "TopologyConfig.json");
            if (!File.Exists(topologyPath))
                return new TopologySettings();

            // 与 RuntimeJsonConfigService 的拓扑读写口径一致（camelCase 写 / 大小写不敏感读 / 枚举字符串），
            // 保证编辑器保存的文件与启动加载互通
            var topologyJsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
            };

            var settings = JsonSerializer.Deserialize<TopologySettings>(
                File.ReadAllText(topologyPath), topologyJsonOptions);
            if (settings != null)
            {
                settings.NormalizeToV2();
                Log.Information("Topology config loaded (v{Version}): site='{SiteName}', nodes={NodeCount}, links={LinkCount}",
                    settings.Version, settings.SiteName, settings.Nodes.Count, settings.Links.Count);
                return settings;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to load config/TopologyConfig.json; topology view starts empty");
        }

        return new TopologySettings();
    }

    /// <summary>
    /// 获取全局单实例 Mutex。失败时：--handoff（「应用并重启」交接）等待旧实例释放后接管；
    /// 否则通知首实例激活主窗口并以退出码 3 退出。进程崩溃时 OS 自动回收 Mutex，不会死锁。
    /// </summary>
    private bool TryAcquireSingleInstance(bool handoff)
    {
        var deadline = Environment.TickCount64 + HandoffWaitMs;

        while (true)
        {
            _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
            if (createdNew)
            {
                StartActivateListener();
                return true;
            }

            // 未获得所有权：关闭本次句柄后重试（或退出）
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;

            if (!handoff || Environment.TickCount64 >= deadline)
            {
                HandleDuplicateInstance();
                return false;
            }

            Thread.Sleep(200);
        }
    }

    /// <summary>通知首实例（激活主窗口）并向用户说明，然后退出。</summary>
    private void HandleDuplicateInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ActivateEventName, out var handle))
            {
                handle.Set();
                handle.Dispose();
            }
        }
        catch
        {
            // 首实例可能正处于退出过程中
        }

        var message = _diagMode || _scanMode
            ? L10n.Get("App.DupCliText")
            : L10n.Get("App.DupGuiText");

        if (_diagMode || _scanMode)
        {
            // CLI 模式：写父控制台（无父控制台时静默），不弹窗阻塞脚本
            WriteLinesToParentConsole([L10n.Get("App.DupConsole"), message]);
        }
        else
        {
            Views.AppDialog.Alert(L10n.Get("App.DupTitle"), message);
        }
    }

    /// <summary>监听后续实例的激活请求，把主窗口带到前台。</summary>
    private void StartActivateListener()
    {
        _activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);

        var thread = new Thread(() =>
        {
            try
            {
                while (_activateSignal.WaitOne())
                {
                    Current?.Dispatcher?.Invoke(() =>
                    {
                        try
                        {
                            if (MainWindow is { } window)
                            {
                                if (window.WindowState == WindowState.Minimized)
                                    window.WindowState = WindowState.Normal;
                                window.Activate();
                            }
                        }
                        catch
                        {
                            // 关闭竞态：窗口可能已销毁
                        }
                    });
                }
            }
            catch (ObjectDisposedException)
            {
                // 进程退出中
            }
            catch (OperationCanceledException)
            {
                // Dispatcher 关闭中，Invoke 被取消（GUI/CLI 退出路径的正常竞态）
            }
        })
        {
            IsBackground = true,
            Name = "SingleInstanceActivateListener"
        };
        thread.Start();
    }

    // ── Exception handlers ──────────────────────────────────────────

    private async Task RunDiagnosticsCliAsync()
    {
        var diagnostics = _host.Services.GetRequiredService<IDeviceDiagnosticsService>();
        Log.Information("Diagnostics CLI mode (--diag): running device diagnostics...");

        DiagnosticsReport report;
        try
        {
            report = await diagnostics.RunDiagnosticsAsync();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Diagnostics failed with unexpected error");
            Shutdown(2);
            return;
        }

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new JsonStringEnumConverter() }
        };

        var logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
        Directory.CreateDirectory(logDir);
        var reportPath = Path.Combine(logDir, $"diag-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, options));

        Log.Information("Diagnostics summary: {Summary}. Report written to {ReportPath}", report.SummaryText, reportPath);
        TryWriteToParentConsole(report, reportPath);

        Shutdown(report.HasFailures ? 1 : 0);
    }

    private static void TryWriteToParentConsole(DiagnosticsReport report, string reportPath)
    {
        try
        {
            if (!AttachConsole(ATTACH_PARENT_PROCESS))
                return;

            Console.WriteLine();
            Console.WriteLine(L10n.Get("Cli.DiagHeader"));
            foreach (var r in report.Results)
                Console.WriteLine($"[{r.LevelText}] {r.Category} / {r.DeviceKey} / {r.Stage} ({r.ElapsedText}) — {r.Details}");
            Console.WriteLine(report.SummaryText);
            Console.WriteLine(L10n.GetFormat("Cli.ReportJsonPath", reportPath));
        }
        catch
        {
            // 无父控制台（双击启动等）时静默，报告已写入日志目录
        }
    }

    private async Task RunScanCliAsync()
    {
        var diagnostics = _host.Services.GetRequiredService<IDeviceDiagnosticsService>();
        Log.Information("Scan CLI mode (--scan): discovering and identifying devices...");

        List<DiscoveredDevice> devices;
        try
        {
            devices = await diagnostics.DiscoverDevicesAsync();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Device scan failed with unexpected error");
            Shutdown(2);
            return;
        }

        foreach (var device in devices)
            Log.Information("Discovered: [{Kind}] {Key} — {Description}", device.KindText, device.Key, device.Description);

        var snippet = diagnostics.BuildDriverConfigSnippet(devices.Where(d => d.IsSelected));
        var logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
        Directory.CreateDirectory(logDir);
        var scanPath = Path.Combine(logDir, $"scan-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        await File.WriteAllTextAsync(scanPath, string.IsNullOrEmpty(snippet)
            ? L10n.Get("Diag.NoDevicesComment")
            : snippet);

        Log.Information("Scan completed: {Count} devices. Driver config snippet written to {Path}", devices.Count, scanPath);
        string[] lines =
        [
            L10n.Get("Cli.ScanHeader"),
            .. devices.Select(d => $"[{d.KindText}] {d.Key} — {d.Description}"),
            string.IsNullOrEmpty(snippet) ? L10n.Get("Cli.NoDevices") : L10n.GetFormat("Cli.SnippetPath", scanPath)
        ];
        WriteLinesToParentConsole(lines);

        Shutdown(0);
    }

    private static void WriteLinesToParentConsole(IEnumerable<string> lines)
    {
        try
        {
            if (!AttachConsole(ATTACH_PARENT_PROCESS))
                return;

            Console.WriteLine();
            foreach (var line in lines)
                Console.WriteLine(line);
        }
        catch
        {
            // 无父控制台（双击启动等）时静默
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint dwProcessId);

    private const uint ATTACH_PARENT_PROCESS = 0xFFFFFFFF;


    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unhandled UI thread exception: {Message}", e.Exception.Message);
        e.Handled = true;

        try
        {
            Views.AppDialog.Alert(
                L10n.Get("App.RuntimeErrorTitle"),
                L10n.GetFormat("App.RuntimeErrorText", e.Exception.Message));
        }
        catch { /* dialog itself could fail during shutdown */ }
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            Log.Fatal(ex, "Fatal domain exception (IsTerminating={IsTerminating})", e.IsTerminating);
        else
            Log.Fatal("Fatal domain exception (non-Exception object): {Obj}", e.ExceptionObject);

        Log.CloseAndFlush();
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unobserved task exception ({Count} inner exceptions)",
            e.Exception?.InnerExceptions.Count ?? 0);
        e.SetObserved();
    }

    // ── Shutdown ────────────────────────────────────────────────────

    protected override async void OnExit(ExitEventArgs e)
    {
        Log.Information("=== LightSourceMonitor shutting down ===");

        // 单实例资源：释放（--handoff 交接的后继实例在等待此 Mutex 释放）
        AppHeartbeat.Stop();
        try
        {
            _activateSignal?.Set();
            _activateSignal?.Dispose();
            _activateSignal = null;
        }
        catch
        {
            // 监听线程可能正在等待
        }

        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch
        {
            // 崩溃路径 / 未持有时忽略
        }
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;

        try
        {
            if (_host != null)
            {
                if (!_diagMode && !_scanMode)
                {
                    var acq = _host.Services.GetService<IAcquisitionService>();
                    if (acq?.IsRunning == true)
                    {
                        await acq.StopAsync();
                        Log.Information("Acquisition service stopped");
                    }
                }

                await _host.StopAsync(TimeSpan.FromSeconds(5));
                _host.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error during shutdown");
        }
        finally
        {
            Log.CloseAndFlush();
        }

        base.OnExit(e);
    }
}
