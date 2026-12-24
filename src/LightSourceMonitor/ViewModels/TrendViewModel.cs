using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using LightSourceMonitor.Helpers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Services.Trend;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace LightSourceMonitor.ViewModels;

public partial class TrendViewModel : ObservableObject, IDisposable
{
    private static readonly SKColor[] ChannelColors =
    {
        SKColor.Parse("#29B6F6"), SKColor.Parse("#66BB6A"),
        SKColor.Parse("#FFA726"), SKColor.Parse("#EF5350"),
        SKColor.Parse("#AB47BC"), SKColor.Parse("#26C6DA"),
        SKColor.Parse("#D4E157"), SKColor.Parse("#EC407A")
    };

    private readonly ITrendService _trendService;
    private readonly IChannelCatalog _channelCatalog;
    private readonly DriverSettings _driverSettings;
    private readonly WavelengthServiceSettings _wmSettings;
    private readonly ILogger<TrendViewModel> _logger;
    private bool _isLoading;

    [ObservableProperty] private ObservableCollection<ISeries> _series = new();
    [ObservableProperty] private Axis[] _xAxes = Array.Empty<Axis>();
    [ObservableProperty] private Axis[] _yAxes = Array.Empty<Axis>();
    [ObservableProperty] private TimeRangeOption? _selectedTimeRangeOption;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private int _dataPointCount;
    [ObservableProperty] private int _selectedTrendSubTabIndex;
    [ObservableProperty] private bool _wmShowDeviation = true;
    [ObservableProperty] private ObservableCollection<TrendChartGroupViewModel> _wmTrendGroups = new();
    [ObservableProperty] private ObservableCollection<TrendChartGroupViewModel> _wbaTrendGroups = new();
    /// <summary>0=温度四路, 1=电压四路, 2=大气压</summary>
    [ObservableProperty] private int _wbaTrendMetricIndex;

    /// <summary>单通道过滤（拓扑 chip 双击 fly-to）；null = 全部通道。</summary>
    [ObservableProperty] private int? _channelFilterId;
    [ObservableProperty] private string? _channelFilterName;

    public List<TimeRangeOption> TimeRangeOptions { get; } = new()
    {
        new(TimeRangeKind.Hour1),
        new(TimeRangeKind.Day1),
        new(TimeRangeKind.Day7),
        new(TimeRangeKind.Day30)
    };

    /// <summary>WBA 指标下拉的显示标签（VM 随语言切换重建，构造时取词即可）。</summary>
    public string[] WbaMetricOptions { get; } =
    {
        L10n.Get("Trend.WbaMetricTemp"),
        L10n.Get("Trend.WbaMetricVolt"),
        L10n.Get("Trend.WbaMetricPressure")
    };

    public TrendViewModel(
        ITrendService trendService,
        IChannelCatalog channelCatalog,
        IOptions<DriverSettings> driverOptions,
        IOptions<WavelengthServiceSettings> wmOptions,
        ILogger<TrendViewModel> logger)
    {
        _trendService = trendService;
        _channelCatalog = channelCatalog;
        _driverSettings = driverOptions.Value;
        _wmSettings = wmOptions.Value;
        _logger = logger;
        SelectedTimeRangeOption = TimeRangeOptions[0];
        InitializePdAxes();
        LoadDataAsync().SafeFireAndForget("TrendViewModel.InitialLoad");

        // 拓扑 chip 双击 → 单通道过滤（fly-to 落点）
        WeakReferenceMessenger.Default.Register(this, (TrendViewModel r, FocusTrendChannelMessage m) =>
            Helpers.AsyncHelper.SafeDispatcherInvoke(() => r.ApplyChannelFilter(m.ChannelId)));
    }

    /// <summary>应用单通道过滤并切到 PD 页签。</summary>
    private void ApplyChannelFilter(int channelId)
    {
        SelectedTrendSubTabIndex = 0;
        var channel = _channelCatalog.GetById(channelId);
        if (channel is null)
            return;

        ChannelFilterId = channelId;
        ChannelFilterName = $"{channel.DeviceSN} {channel.ChannelName}";
        LoadDataAsync().SafeFireAndForget("TrendVM.ChannelFilter");
    }

    /// <summary>清除单通道过滤（过滤提示条按钮）。</summary>
    [RelayCommand]
    private void ClearChannelFilter()
    {
        ChannelFilterId = null;
        ChannelFilterName = null;
        LoadDataAsync().SafeFireAndForget("TrendVM.ClearChannelFilter");
    }

    private void InitializePdAxes()
    {
        XAxes = new[] { CreateTimeAxis() };
        YAxes = new[]
        {
            new Axis
            {
                Name = L10n.Get("Trend.AxisPower"),
                NamePaint = new SolidColorPaint(SKColor.Parse("#9898B0")),
                LabelsPaint = new SolidColorPaint(SKColor.Parse("#9898B0")),
                SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#2D2D4A")) { StrokeThickness = 1 },
                Labeler = value => $"{value:F1}"
            }
        };
    }

    private static Axis CreateTimeAxis() =>
        new()
        {
            Name = L10n.Get("Trend.AxisTime"),
            NamePaint = new SolidColorPaint(SKColor.Parse("#9898B0")),
            LabelsPaint = new SolidColorPaint(SKColor.Parse("#9898B0")),
            SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#2D2D4A")) { StrokeThickness = 1 },
            Labeler = value =>
            {
                var ticks = (long)value;
                if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
                    return string.Empty;
                return new DateTime(ticks).ToString("MM/dd HH:mm");
            }
        };

    partial void OnSelectedTimeRangeOptionChanged(TimeRangeOption? value)
    {
        LoadDataAsync().SafeFireAndForget("TrendVM.TimeRangeChanged");
    }

    partial void OnSelectedTrendSubTabIndexChanged(int value)
    {
        LoadDataAsync().SafeFireAndForget("TrendVM.SubTabChanged");
    }

    partial void OnWmShowDeviationChanged(bool value)
    {
        if (SelectedTrendSubTabIndex == 1)
            LoadDataAsync().SafeFireAndForget("TrendVM.WmDeviationChanged");
    }

    partial void OnWbaTrendMetricIndexChanged(int value)
    {
        if (SelectedTrendSubTabIndex == 2)
            LoadDataAsync().SafeFireAndForget("TrendVM.WbaMetricChanged");
    }

    [RelayCommand]
    public async Task LoadDataAsync()
    {
        if (_isLoading) return;
        _isLoading = true;

        try
        {
            StatusText = L10n.Get("Trend.Loading");
            switch (SelectedTrendSubTabIndex)
            {
                case 0:
                    await LoadPdTrendAsync();
                    break;
                case 1:
                    await LoadWmTrendAsync();
                    break;
                case 2:
                    await LoadWbaTrendAsync();
                    break;
                default:
                    DisposeWmGroups();
                    WmTrendGroups.Clear();
                    DisposeWbaGroups();
                    WbaTrendGroups.Clear();
                    ClearPdSeries();
                    DataPointCount = 0;
                    StatusText = L10n.Get("Trend.UnknownTab");
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load trend data");
            StatusText = L10n.GetFormat("Common.LoadFailed", ex.Message);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task LoadPdTrendAsync()
    {
        DisposeWmGroups();
        WmTrendGroups.Clear();
        DisposeWbaGroups();
        WbaTrendGroups.Clear();
        InitializePdAxes();

        var (from, to) = GetTimeRange();
        var channels = _channelCatalog.GetEnabledChannels();
        if (ChannelFilterId is { } filterId)
            channels = channels.Where(c => c.Id == filterId).ToList();

        var newSeries = new ObservableCollection<ISeries>();
        var colorIdx = 0;
        var totalPoints = 0;

        foreach (var channel in channels)
        {
            var data = await _trendService.GetTrendDataAsync(channel.Id, from, to);
            if (data.Count == 0) continue;

            var values = data.Select(r => new DateTimePoint(r.Timestamp, r.Power)).ToArray();
            totalPoints += values.Length;

            var color = ChannelColors[colorIdx % ChannelColors.Length];
            newSeries.Add(new LineSeries<DateTimePoint>
            {
                Name = channel.ChannelName,
                Values = values,
                Stroke = new SolidColorPaint(color) { StrokeThickness = 2 },
                Fill = null,
                GeometrySize = 0,
                LineSmoothness = 0.3
            });
            colorIdx++;
        }

        ReplacePdSeries(newSeries);
        DataPointCount = totalPoints;
        StatusText = totalPoints > 0
            ? L10n.GetFormat("Trend.PdLoaded", channels.Count, totalPoints)
            : L10n.Get("Trend.PdEmpty");
    }

    private async Task LoadWmTrendAsync()
    {
        ClearPdSeries();
        DisposeWmGroups();
        WmTrendGroups.Clear();
        DisposeWbaGroups();
        WbaTrendGroups.Clear();

        var (from, to) = GetTimeRange();
        var queryId = ResolveWmQueryDeviceId();
        var n = Math.Clamp(_wmSettings.TableChannelCount, 1, 64);
        var indices = Enumerable.Range(0, n).ToList();

        var wmByChannel = await _trendService.GetWmTrendByChannelsAsync(queryId, indices, from, to);
        if (wmByChannel.Count == 0)
        {
            DataPointCount = 0;
            StatusText = L10n.Get("Trend.WmEmpty");
            return;
        }

        // 分组键保持语言无关（band:1310 / unspecified），显示标题在构造分组时按当前语言取词
        var groups = new Dictionary<string, List<(int Idx, IReadOnlyList<WmMeasurementRecord> Data)>>();
        var titles = new Dictionary<string, string>();
        foreach (var (idx, list) in wmByChannel.OrderBy(kv => kv.Key))
        {
            var (key, title) = ResolveWmGroup(idx);
            if (!groups.TryGetValue(key, out var bucket))
            {
                bucket = new List<(int, IReadOnlyList<WmMeasurementRecord>)>();
                groups[key] = bucket;
                titles[key] = title;
            }

            bucket.Add((idx, list));
        }

        var orderedKeys = groups.Keys
            .OrderBy(k => string.Equals(k, "unspecified", StringComparison.Ordinal) ? 1 : 0)
            .ThenBy(k => k, StringComparer.Ordinal);

        var totalPoints = 0;
        var colorIdx = 0;

        foreach (var key in orderedKeys)
        {
            var bucket = groups[key];
            var groupVm = new TrendChartGroupViewModel { Title = titles[key] };
            var yValues = new List<double>();

            foreach (var (idx, data) in bucket)
            {
                var spec = _wmSettings.ResolveChannelSpec(idx);
                var name = !string.IsNullOrWhiteSpace(spec?.ChannelName)
                    ? spec!.ChannelName
                    : L10n.GetFormat("Common.ChannelIndex", idx);

                var points = new List<DateTimePoint>(data.Count);
                foreach (var r in data)
                {
                    var y = ComputeWmY(r, idx);
                    points.Add(new DateTimePoint(r.Timestamp, y));
                    yValues.Add(y);
                }

                totalPoints += points.Count;

                var color = ChannelColors[colorIdx % ChannelColors.Length];
                colorIdx++;
                groupVm.Series.Add(new LineSeries<DateTimePoint>
                {
                    Name = name,
                    Values = points,
                    Stroke = new SolidColorPaint(color) { StrokeThickness = 2 },
                    Fill = null,
                    GeometrySize = 0,
                    LineSmoothness = 0.3
                });
            }

            var (yMin, yMax) = GetPaddedYRange(yValues);
            var yName = WmShowDeviation ? L10n.Get("Trend.AxisDeviation") : L10n.Get("Trend.AxisWavelength");
            groupVm.XAxes = new[] { CreateTimeAxis() };
            groupVm.YAxes = new[]
            {
                new Axis
                {
                    Name = yName,
                    NamePaint = new SolidColorPaint(SKColor.Parse("#9898B0")),
                    LabelsPaint = new SolidColorPaint(SKColor.Parse("#9898B0")),
                    SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#2D2D4A")) { StrokeThickness = 1 },
                    Labeler = value => WmShowDeviation ? $"{value:F4}" : $"{value:F3}",
                    MinLimit = yMin,
                    MaxLimit = yMax
                }
            };

            WmTrendGroups.Add(groupVm);
        }

        DataPointCount = totalPoints;
        StatusText = L10n.GetFormat("Trend.WmLoaded", queryId, wmByChannel.Count, totalPoints);
    }

    private async Task LoadWbaTrendAsync()
    {
        ClearPdSeries();
        DisposeWmGroups();
        WmTrendGroups.Clear();
        DisposeWbaGroups();
        WbaTrendGroups.Clear();

        var wbaDevices = _driverSettings.GetEffectiveWbaDevices();
        if (wbaDevices.Count == 0)
        {
            DataPointCount = 0;
            StatusText = L10n.Get("Trend.WbaNoDevices");
            return;
        }

        var deviceSns = wbaDevices.Select(d => d.DeviceSN).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        var (from, to) = GetTimeRange();
        var byDevice = await _trendService.GetWbaTrendByDevicesAsync(deviceSns, from, to);
        if (byDevice.Count == 0)
        {
            DataPointCount = 0;
            StatusText = L10n.Get("Trend.WbaEmpty");
            return;
        }

        var metric = Math.Clamp(WbaTrendMetricIndex, 0, 2);
        var totalPoints = 0;
        var colorIdx = 0;

        foreach (var sn in deviceSns.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            if (!byDevice.TryGetValue(sn, out var list) || list.Count == 0)
                continue;

            var groupVm = new TrendChartGroupViewModel { Title = L10n.GetFormat("Trend.WbaGroupTitle", sn) };
            var yValues = new List<double>();

            switch (metric)
            {
                case 0:
                    AddWbaLineSeries(groupVm, list, L10n.GetFormat("Trend.WbaSeriesTemp", 0), r => r.Temperature0, ref colorIdx, ref totalPoints,
                        yValues);
                    AddWbaLineSeries(groupVm, list, L10n.GetFormat("Trend.WbaSeriesTemp", 1), r => r.Temperature1, ref colorIdx, ref totalPoints,
                        yValues);
                    AddWbaLineSeries(groupVm, list, L10n.GetFormat("Trend.WbaSeriesTemp", 2), r => r.Temperature2, ref colorIdx, ref totalPoints,
                        yValues);
                    AddWbaLineSeries(groupVm, list, L10n.GetFormat("Trend.WbaSeriesTemp", 3), r => r.Temperature3, ref colorIdx, ref totalPoints,
                        yValues);
                    break;
                case 1:
                    AddWbaLineSeries(groupVm, list, L10n.GetFormat("Trend.WbaSeriesVolt", 0), r => r.Voltage0, ref colorIdx, ref totalPoints, yValues);
                    AddWbaLineSeries(groupVm, list, L10n.GetFormat("Trend.WbaSeriesVolt", 1), r => r.Voltage1, ref colorIdx, ref totalPoints, yValues);
                    AddWbaLineSeries(groupVm, list, L10n.GetFormat("Trend.WbaSeriesVolt", 2), r => r.Voltage2, ref colorIdx, ref totalPoints, yValues);
                    AddWbaLineSeries(groupVm, list, L10n.GetFormat("Trend.WbaSeriesVolt", 3), r => r.Voltage3, ref colorIdx, ref totalPoints, yValues);
                    break;
                default:
                    AddWbaLineSeries(groupVm, list, L10n.Get("Trend.WbaSeriesPressure"), r => r.AtmospherePressure, ref colorIdx, ref totalPoints,
                        yValues);
                    break;
            }

            var (yMin, yMax) = GetPaddedYRange(yValues);
            var yName = metric switch
            {
                0 => L10n.Get("Trend.AxisWbaTemp"),
                1 => L10n.Get("Trend.AxisWbaVolt"),
                _ => L10n.Get("Trend.AxisWbaPressure")
            };

            groupVm.XAxes = new[] { CreateTimeAxis() };
            groupVm.YAxes = new[]
            {
                new Axis
                {
                    Name = yName,
                    NamePaint = new SolidColorPaint(SKColor.Parse("#9898B0")),
                    LabelsPaint = new SolidColorPaint(SKColor.Parse("#9898B0")),
                    SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#2D2D4A")) { StrokeThickness = 1 },
                    Labeler = value => $"{value:F3}",
                    MinLimit = yMin,
                    MaxLimit = yMax
                }
            };

            WbaTrendGroups.Add(groupVm);
        }

        DataPointCount = totalPoints;
        StatusText = L10n.GetFormat("Trend.WbaLoaded", WbaMetricOptions[metric], byDevice.Count, totalPoints);
    }

    private void AddWbaLineSeries(
        TrendChartGroupViewModel groupVm,
        IReadOnlyList<WbaMeasurementRecord> data,
        string name,
        Func<WbaMeasurementRecord, double> ySelector,
        ref int colorIdx,
        ref int totalPoints,
        List<double> yValues)
    {
        var points = new List<DateTimePoint>(data.Count);
        foreach (var r in data)
        {
            var y = ySelector(r);
            points.Add(new DateTimePoint(r.Timestamp, y));
            yValues.Add(y);
        }

        totalPoints += points.Count;
        var color = ChannelColors[colorIdx % ChannelColors.Length];
        colorIdx++;
        groupVm.Series.Add(new LineSeries<DateTimePoint>
        {
            Name = name,
            Values = points,
            Stroke = new SolidColorPaint(color) { StrokeThickness = 2 },
            Fill = null,
            GeometrySize = 0,
            LineSmoothness = 0.3
        });
    }

    private double ComputeWmY(WmMeasurementRecord r, int channelIndex)
    {
        var spec = _wmSettings.ResolveChannelSpec(channelIndex);
        if (WmShowDeviation && spec is { SpecWavelengthNm: > 0 })
            return r.WavelengthNm - spec.SpecWavelengthNm;
        return r.WavelengthNm;
    }

    /// <summary>WM 分组：返回语言无关的分组键（band:1310 / unspecified）与本地化显示标题。</summary>
    private (string Key, string Title) ResolveWmGroup(int channelIndex)
    {
        var spec = _wmSettings.ResolveChannelSpec(channelIndex);
        if (spec is { SpecWavelengthNm: > 0 })
        {
            var rounded = Math.Round(spec.SpecWavelengthNm, MidpointRounding.AwayFromZero);
            return ($"band:{rounded:0}", L10n.GetFormat("Trend.WmGroupSpecified", rounded.ToString("F0")));
        }

        return ("unspecified", L10n.Get("Trend.WmGroupUnspecified"));
    }

    private string ResolveWmQueryDeviceId()
    {
        var effective = _driverSettings.GetEffectiveDevices();
        return string.IsNullOrWhiteSpace(_wmSettings.QueryDeviceId)
            ? effective.FirstOrDefault()?.DeviceSN ?? "WM"
            : _wmSettings.QueryDeviceId.Trim();
    }

    private static (double Min, double Max) GetPaddedYRange(IReadOnlyList<double> values)
    {
        var list = values.Where(v => !double.IsNaN(v) && !double.IsInfinity(v)).ToList();
        if (list.Count == 0)
            return (-1, 1);

        var min = list.Min();
        var max = list.Max();
        if (Math.Abs(max - min) < 1e-12)
            return (min - 0.02, max + 0.02);

        var pad = (max - min) * 0.12;
        return (min - pad, max + pad);
    }

    private void ClearPdSeries()
    {
        foreach (var s in Series)
        {
            if (s is IDisposable d)
                d.Dispose();
        }

        Series.Clear();
    }

    private void ReplacePdSeries(ObservableCollection<ISeries> newSeries)
    {
        foreach (var s in Series)
        {
            if (s is IDisposable d)
                d.Dispose();
        }

        Series.Clear();
        Series = newSeries;
    }

    private void DisposeWmGroups()
    {
        foreach (var g in WmTrendGroups)
        {
            foreach (var s in g.Series)
            {
                if (s is IDisposable d)
                    d.Dispose();
            }
        }
    }

    private void DisposeWbaGroups()
    {
        foreach (var g in WbaTrendGroups)
        {
            foreach (var s in g.Series)
            {
                if (s is IDisposable d)
                    d.Dispose();
            }
        }
    }

    private (DateTime from, DateTime to) GetTimeRange()
    {
        var to = DateTime.Now;
        var from = (SelectedTimeRangeOption?.Value ?? TimeRangeKind.Day1) switch
        {
            TimeRangeKind.Hour1 => to.AddHours(-1),
            TimeRangeKind.Day7 => to.AddDays(-7),
            TimeRangeKind.Day30 => to.AddDays(-30),
            _ => to.AddDays(-1)
        };
        return (from, to);
    }

    [RelayCommand]
    private async Task ExportCsv()
    {
        try
        {
            switch (SelectedTrendSubTabIndex)
            {
                case 0:
                    await ExportPdCsvAsync();
                    break;
                case 1:
                    await ExportWmCsvAsync();
                    break;
                case 2:
                    await ExportWbaCsvAsync();
                    break;
            }
        }
        catch (Exception ex)
        {
            StatusText = L10n.GetFormat("Trend.CsvExportFailed", ex.Message);
        }
    }

    private async Task ExportPdCsvAsync()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV Files|*.csv",
            DefaultExt = ".csv",
            FileName = $"trend_pd_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };

        if (Views.AppDialog.ShowDialog(dialog) != true) return;

        var (from, to) = GetTimeRange();
        var channels = _channelCatalog.GetEnabledChannels();

        var allRecords = new List<(string chName, MeasurementRecord rec)>();
        foreach (var ch in channels)
        {
            var data = await _trendService.GetTrendDataAsync(ch.Id, from, to, maxPoints: 500_000);
            foreach (var r in data)
                allRecords.Add((ch.ChannelName, r));
        }

        allRecords.Sort((a, b) => a.rec.Timestamp.CompareTo(b.rec.Timestamp));

        await using var writer = new StreamWriter(dialog.FileName, false, System.Text.Encoding.UTF8);
        await writer.WriteLineAsync(L10n.Get("Trend.CsvPdHeader"));
        foreach (var (chName, rec) in allRecords)
        {
            await writer.WriteLineAsync(
                $"{rec.Timestamp:yyyy-MM-dd HH:mm:ss.fff},{chName},{rec.Power:F3},{rec.Wavelength:F4}");
        }

        StatusText = L10n.GetFormat("Trend.PdExported", allRecords.Count, new FileInfo(dialog.FileName).Name);
    }

    private async Task ExportWmCsvAsync()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV Files|*.csv",
            DefaultExt = ".csv",
            FileName = $"trend_wm_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };

        if (Views.AppDialog.ShowDialog(dialog) != true) return;

        var (from, to) = GetTimeRange();
        var queryId = ResolveWmQueryDeviceId();
        var n = Math.Clamp(_wmSettings.TableChannelCount, 1, 64);
        var indices = Enumerable.Range(0, n).ToList();

        var wmByChannel =
            await _trendService.GetWmTrendByChannelsAsync(queryId, indices, from, to, maxPointsPerSeries: 500_000);

        var rows = new List<(DateTime ts, string line)>();
        foreach (var (idx, list) in wmByChannel)
        {
            var spec = _wmSettings.ResolveChannelSpec(idx);
            var specNm = spec is { SpecWavelengthNm: > 0 } ? spec.SpecWavelengthNm : double.NaN;
            foreach (var r in list)
            {
                var delta = !double.IsNaN(specNm) ? r.WavelengthNm - specNm : double.NaN;
                var deltaStr = double.IsNaN(delta) ? "" : delta.ToString("F4");
                var line =
                    $"{r.Timestamp:yyyy-MM-dd HH:mm:ss.fff},{queryId},{idx},{r.WavelengthNm:F4},{deltaStr},{r.WmPowerDbm?.ToString("F3") ?? ""},{r.IsValid}";
                rows.Add((r.Timestamp, line));
            }
        }

        rows.Sort((a, b) => a.ts.CompareTo(b.ts));

        await using var writer = new StreamWriter(dialog.FileName, false, System.Text.Encoding.UTF8);
        await writer.WriteLineAsync(L10n.Get("Trend.CsvWmHeader"));
        foreach (var (_, line) in rows)
            await writer.WriteLineAsync(line);

        StatusText = L10n.GetFormat("Trend.WmExported", rows.Count, new FileInfo(dialog.FileName).Name);
    }

    private async Task ExportWbaCsvAsync()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV Files|*.csv",
            DefaultExt = ".csv",
            FileName = $"trend_wba_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };

        if (Views.AppDialog.ShowDialog(dialog) != true) return;

        var wbaDevices = _driverSettings.GetEffectiveWbaDevices();
        var deviceSns = wbaDevices.Select(d => d.DeviceSN).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        var (from, to) = GetTimeRange();
        var byDevice = await _trendService.GetWbaTrendByDevicesAsync(deviceSns, from, to, maxPointsPerDevice: 500_000);

        var rows = new List<(DateTime ts, string line)>();
        foreach (var (sn, list) in byDevice)
        {
            foreach (var r in list)
            {
                var line =
                    $"{r.Timestamp:yyyy-MM-dd HH:mm:ss.fff},{sn},{r.Temperature0:F3},{r.Temperature1:F3},{r.Temperature2:F3},{r.Temperature3:F3},{r.Voltage0:F4},{r.Voltage1:F4},{r.Voltage2:F4},{r.Voltage3:F4},{r.AtmospherePressure:F4}";
                rows.Add((r.Timestamp, line));
            }
        }

        rows.Sort((a, b) => a.ts.CompareTo(b.ts));

        await using var writer = new StreamWriter(dialog.FileName, false, System.Text.Encoding.UTF8);
        await writer.WriteLineAsync(L10n.Get("Trend.CsvWbaHeader"));
        foreach (var (_, line) in rows)
            await writer.WriteLineAsync(line);

        StatusText = L10n.GetFormat("Trend.WbaExported", rows.Count, new FileInfo(dialog.FileName).Name);
    }

    public static SKColor GetChannelColor(int index) => ChannelColors[index % ChannelColors.Length];

    public void Dispose() =>
        WeakReferenceMessenger.Default.Unregister<FocusTrendChannelMessage>(this);
}
