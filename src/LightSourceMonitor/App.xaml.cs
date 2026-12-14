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
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Config;
using LightSourceMonitor.Services.Diagnostics;
using LightSourceMonitor.Services.Email;
using LightSourceMonitor.Services.Retention;
using LightSourceMonitor.Services.Tms;
using LightSourceMonitor.Services.Trend;
using LightSourceMonitor.ViewModels;
using LightSourceMonitor.Views;

namespace LightSourceMonitor;

public partial class App : Application
{
    private static readonly JsonSerializerOptions CliJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private IHost _host = null!;
    private string[] _startupArgs = Array.Empty<string>();
    private bool _diagMode;
    private bool _scanMode;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _startupArgs = e.Args ?? Array.Empty<string>();
        _diagMode = _startupArgs.Contains("--diag", StringComparer.OrdinalIgnoreCase);
        _scanMode = _startupArgs.Contains("--scan", StringComparer.OrdinalIgnoreCase);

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
            MessageBox.Show($"应用程序启动失败:\n{ex.Message}\n\n详情请查看日志文件。",
                "启动错误", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private async Task InitializeApplicationAsync()
    {
        // Serilog bootstrap (before host, so early errors are captured)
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

        Log.Information("=== LightSourceMonitor starting ===");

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
                services.Configure<WavelengthServiceSettings>(context.Configuration.GetSection("WavelengthService"));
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
                        throw new InvalidOperationException(
                            "appsettings Driver 配置无效。请修正重复 DeviceSN、重复 ChannelIndex、空 UsbAddress 等错误后再启动。详细信息见日志。");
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
                    services.AddSingleton<WbaDriver>();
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
                services.AddSingleton<IChannelCatalog, ChannelCatalog>();
                services.AddSingleton<IRuntimeJsonConfigService, RuntimeJsonConfigService>();
                services.AddSingleton<IEmailService, EmailService>();
                services.AddSingleton<IAcquisitionService, AcquisitionService>();
                services.AddSingleton<ITmsService, TmsUploadService>();
                services.AddSingleton<ITrendService, TrendService>();
                services.AddHostedService<DataRetentionService>();

                services.AddSingleton<MainViewModel>();
                services.AddTransient<OverviewViewModel>();
                services.AddTransient<TrendViewModel>();
                services.AddTransient<AlarmViewModel>();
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
        var mainVm = _host.Services.GetRequiredService<MainViewModel>();
        acq.DataAcquired += _ =>
        {
            try
            {
                Current?.Dispatcher?.Invoke(() => mainVm.UpdateLastAcquisitionTime());
            }
            catch (Exception) { /* shutdown race */ }
        };
        await acq.StartAsync();
        Log.Information("Acquisition service started");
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
            Console.WriteLine("=== 设备诊断报告 ===");
            foreach (var r in report.Results)
                Console.WriteLine($"[{r.LevelText}] {r.Category} / {r.DeviceKey} / {r.Stage} ({r.ElapsedText}) — {r.Details}");
            Console.WriteLine(report.SummaryText);
            Console.WriteLine($"报告 JSON: {reportPath}");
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
            ? "// 未发现可接入设备（无 PD USB 设备且无 WBA 串口响应）"
            : snippet);

        Log.Information("Scan completed: {Count} devices. Driver config snippet written to {Path}", devices.Count, scanPath);
        string[] lines =
        [
            "=== 设备扫描结果 ===",
            .. devices.Select(d => $"[{d.KindText}] {d.Key} — {d.Description}"),
            string.IsNullOrEmpty(snippet) ? "未发现可接入设备" : "接入配置片段: " + scanPath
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
            MessageBox.Show(
                $"发生未处理的错误:\n{e.Exception.Message}\n\n详情请查看日志文件。",
                "运行时错误", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch { /* MessageBox itself could fail during shutdown */ }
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
