using LightSourceMonitor.Services.Localization;

namespace LightSourceMonitor.Tests.TestHelpers;

/// <summary>
/// 测试用本地化服务：内嵌中文词典（与 Resources/Strings/Strings.zh-CN.xaml 同值），
/// 使既有断言（中文文本）在无 WPF Application 的测试进程中保持成立。
/// 经 <see cref="TestModuleInitializer"/> 注入 L10n 门面，供 AlarmService / TMS / DriverSettings 等门面取词路径使用。
/// </summary>
public sealed class FakeLocalizationService : ILocalizationService
{
    private readonly Dictionary<string, string> _strings;

    public FakeLocalizationService() : this(ZhStrings) { }

    public FakeLocalizationService(Dictionary<string, string> strings) => _strings = strings;

    public string CurrentLanguage => "zh-CN";

    public IReadOnlyList<LanguageOption> SupportedLanguages { get; } =
        new[] { new LanguageOption("zh-CN", "中文（简体）"), new LanguageOption("en-US", "English") };

    public event EventHandler? LanguageChanged { add { } remove { } }

    public string GetString(string key) => _strings.TryGetValue(key, out var value) ? value : key;

    public string GetFormat(string key, params object?[] args)
    {
        var format = GetString(key);
        try { return string.Format(format, args); }
        catch (FormatException) { return format; }
    }

    public void Initialize() { }

    public void SetLanguage(string languageCode, bool persist = true) { }

    /// <summary>测试进程共享的中文词典（覆盖被测代码经 L10n 门面取用的全部键）。</summary>
    public static readonly Dictionary<string, string> ZhStrings = new()
    {
        // Common / Level / AlarmType
        ["Common.NotRun"] = "尚未运行",
        ["Common.ChannelIndex"] = "路{0}",
        ["Common.UnknownChannel"] = "未知通道",
        ["Common.UnknownDevice"] = "未知设备",
        ["Level.Critical"] = "严重",
        ["Level.Warning"] = "警告",
        ["LevelFilter.All"] = "全部",
        ["Alarm.Type.PowerDrift"] = "功率偏移",
        ["Alarm.Type.WavelengthDrift"] = "波长偏移",
        ["Alarm.Type.DeviceOffline"] = "设备离线",
        ["Alarm.Type.StabilityDegraded"] = "稳定性偏离",

        // Email
        ["Email.LevelCritical"] = "严重告警",
        ["Email.LevelWarning"] = "警告",
        ["Email.Subject"] = "[{0}] 集成光源监控 - {1}",
        ["Email.Time"] = "时间: {0}",
        ["Email.Level"] = "等级: {0}",
        ["Email.Type"] = "告警类型: {0}",
        ["Email.DeviceSn"] = "设备SN: {0}",
        ["Email.ChannelName"] = "通道名称: {0}",
        ["Email.Threshold"] = "统一告警阈值: {0}",
        ["Email.Measured"] = "测量值: {0}",
        ["Email.Spec"] = "Spec值: {0}",
        ["Email.Delta"] = "Delta值: {0}",
        ["Email.LowerLimit"] = "下限: {0}",
        ["Email.UpperLimit"] = "上限: {0}",
        ["Email.ApiFailed"] = "邮件 API 调用失败: {0}",
        ["Email.TestChannel"] = "测试通道",
        ["Email.MetricWl"] = "波长 (nm)",
        ["Email.MetricPwr"] = "功率 (dBm)",
        ["Email.TrendInsufficient"] = "近1小时趋势: 数据不足（少于 2 个采样点）",
        ["Email.TrendLine"] = "近1小时{0}趋势 ({1} 点): 最小 {2} / 平均 {3} / 最大 {4} / 标准差 {5}",
        ["Email.DriftLine"] = "漂移方向: {0}（前半程均值 {1} → 后半程均值 {2}，差 {3}）",
        ["Email.DriftStable"] = "平稳",
        ["Email.DriftUp"] = "上升",
        ["Email.DriftDown"] = "下降",
        ["Email.PhaseStarted"] = "事件开始",
        ["Email.PhaseEscalated"] = "升级为严重",
        ["Email.PhaseRecovered"] = "事件恢复",
        ["Email.DigestRecoverySubject"] = "[恢复] 集成光源监控 - {0}（{1} 通道）",
        ["Email.DigestPhase"] = "事件阶段: {0}",
        ["Email.DigestCount"] = "涉及通道数: {0}",
        ["Email.DigestChannelLine"] = "通道 {0}：测量 {1} / Spec {2} / 峰值偏差 {3} / 持续 {4}",
        ["Email.DigestMore"] = "另有 {0} 个通道，详见告警页。",

        // TMS
        ["Tms.CycleError"] = "上传周期异常：{0}",
        ["Tms.Disabled"] = "未启用（TmsConfig.IsEnabled=false）",
        ["Tms.NoBaseUrl"] = "Rest 模式未配置 BaseUrl，跳过本轮",
        ["Tms.NoData"] = "{0}：无新数据（游标 PD#{1} / WM#{2} / WBA#{3}）",
        ["Tms.Uploaded"] = "{0}：本轮上传 PD {1} / WM {2} / WBA {3} 条（{4}）",

        ["Email.NotConfigured"] = "邮件 API 或收件人未配置",
        ["Health.LevelNormal"] = "正常",
        ["Health.LevelWarning"] = "降级",
        ["Health.LevelCritical"] = "异常",
        ["Health.LevelDisabled"] = "未启用",
        ["Health.LevelUnknown"] = "未验证",
        ["Health.EmailDailySubject"] = "[{0}] 集成光源监控 - 每日健康报告",
        ["Health.EmailDailyTitle"] = "集成光源监控：每日健康报告",
        ["Health.EmailGeneratedAt"] = "报告时间: {0}",
        ["Health.EmailOverall"] = "监控自身状态: {0}",
        ["Health.EmailTrustedUntil"] = "数据可信截至: {0}",
        ["Health.EmailUptime"] = "本次连续运行: {0}",
        ["Health.EmailAlarms24h"] = "过去 24h 告警: {0}（严重 {1}）",
        ["Health.EmailSourcesHeader"] = "采集数据源:",
        ["Health.EmailSourceLine"] = "{0}: {1}；最后成功 {2}；连续失败 {3}",
        ["Health.EmailStorageLine"] = "SQLite: {0}；最后成功 {1}；最近错误 {2}",
        ["Health.EmailNotificationLine"] = "通知链路: {0}；最后成功 {1}；最近错误 {2}",
        ["Health.EmailTmsLine"] = "TMS: {0}；{1}；待上传 {2}；最老待上传 {3}",
        ["Health.EmailAlertSubject"] = "[异常] 集成光源监控 - 监控自身健康",
        ["Health.EmailAlertTitle"] = "监控自身链路异常：当前光源状态可能不可信。",
        ["Health.EmailAlertIssue"] = "异常项: {0}",
        ["Health.EmailAlertHint"] = "请打开健康页查看明细。",
        ["Health.AlertSourceSilent"] = "{0} 超过 {2} 秒无有效新数据（最后成功 {1}）",
        ["Health.AlertStorage"] = "SQLite 写入异常或静默：{0}",
        ["Health.StorageSilent"] = "有测量数据等待写入，但已超过预期写入周期",

        // Driver config validation
        ["Driver.ErrNoDevices"] = "Driver.Devices 未配置任何启用设备，且旧版回退配置不可用。",
        ["Driver.ErrDupDeviceSn"] = "存在重复 DeviceSN: {0}",
        ["Driver.ErrDupUsbAddress"] = "存在重复 UsbAddress: {0}",
        ["Driver.ErrEmptyDeviceSn"] = "存在空 DeviceSN 配置。每个设备都必须配置 DeviceSN。",
        ["Driver.ErrEmptyUsbAddress"] = "设备 {0} 的 UsbAddress 为空。",
        ["Driver.ErrPlaceholderUsbAddress"] = "设备 {0} 的 UsbAddress 仍为占位符（REPLACE_WITH...），请替换为真实 USB 实例路径（可用设置页「设备诊断 → 扫描设备」生成）。",
        ["Driver.ErrSampleUsbAddress"] = "设备 {0} 的 UsbAddress 为示例值（{1}），Hardware 模式必须使用真实 USB 实例路径。",
        ["Driver.WarnSimPrefixSn"] = "设备 {0} 的 DeviceSN 以 SIM- 开头，疑似模拟配置残留。",
        ["Driver.WarnNoChannels"] = "设备 {0} 未配置任何 Channels。该设备不会显示任何通道。",
        ["Driver.WarnNoEnabledChannels"] = "设备 {0} 没有启用通道。该设备不会参与采集。",
        ["Driver.ErrDupChannelIndex"] = "设备 {0} 存在重复 ChannelIndex: {1}",
        ["Driver.ErrNoEnabledChannelsTotal"] = "所有设备的启用通道数为 0，采集无法启动。",

        // WavelengthService config validation
        ["WmCfg.ErrNoHost"] = "WavelengthService.Mode=Socket 但 Host 未配置。",
        ["WmCfg.ErrBadPort"] = "WavelengthService.Port 未配置或非法。",
        ["WmCfg.WarnSimulatedSocket"] = "WavelengthService.IsSimulated=true 且 Mode=Socket：驱动将模拟连接，不会真正访问波长服务。",
        ["WmCfg.WarnNoComPort"] = "WavelengthService.Mode=SimulatedCom 但 ComPort 未配置。",
        ["WmCfg.WarnUnknownMode"] = "WavelengthService.Mode={0} 非标准值（支持 Socket | SimulatedCom），将按 Socket 驱动处理，请确认 Host/Port 配置正确。",

        // Diagnostics（报告摘要——诊断服务测试若断言）
        ["Diag.Summary"] = "共 {0} 项：通过 {1} / 警告 {2} / 失败 {3} / 跳过 {4}，总耗时 {5}s",
    };
}
