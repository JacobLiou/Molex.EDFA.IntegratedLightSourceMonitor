using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Kernel.Sketches;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LightSourceMonitor.Helpers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Health;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Services.Stability;
using Serilog;
using SkiaSharp;

namespace LightSourceMonitor.ViewModels;

public sealed record StabilityTimeRangeOption(TimeSpan Span, string DisplayName);
public sealed record StabilityMetricOption(string Key, string DisplayName);

public sealed record StabilityChannelItemViewModel
{
    public required ChannelStabilitySnapshot Snapshot { get; init; }
    public required string StatusText { get; init; }
    public required RuntimeHealthLevel Level { get; init; }
    public string Std15mText => Format(Snapshot.StdDev15m);
    public string Std1hText => Format(Snapshot.StdDev1h);
    public string PeakToPeakText => Format(Snapshot.PeakToPeak1h);
    public string DriftRateText => Format(Snapshot.DriftRate1h, "+0.000;-0.000;0.000");
    public string CompletenessText => Snapshot.DataCompleteness1h.ToString("P1");
    public string BaselineRatioText => Snapshot.BaselineRatio.HasValue ? $"{Snapshot.BaselineRatio.Value:F2}×" : "--";
    public string BaselineSamplesText => Snapshot.BaselineSampleCount.ToString();
    private static string Format(double? value, string format = "F3") => value?.ToString(format) ?? "--";
}

public partial class StabilityViewModel : ObservableObject, IDisposable
{
    private readonly IChannelStabilityService _stabilityService;
    private readonly ILocalizationService _localization;
    private bool _disposed;
    private string? _loadedHistoryKey;
    private DateTime _lastHistoryRefreshUtc = DateTime.MinValue;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private StabilityChannelItemViewModel? _selectedChannel;
    [ObservableProperty] private int _selectedTimeRangeIndex;
    [ObservableProperty] private int _selectedMetricIndex;
    [ObservableProperty] private ObservableCollection<ISeries> _series = new();
    [ObservableProperty] private Axis[] _xAxes = [];
    [ObservableProperty] private Axis[] _yAxes = [];
    [ObservableProperty] private string _historyStatus = "";
    [ObservableProperty] private int _normalCount;
    [ObservableProperty] private int _degradedCount;
    [ObservableProperty] private int _learningCount;

    public ObservableCollection<StabilityChannelItemViewModel> Channels { get; } = new();
    public IReadOnlyList<StabilityTimeRangeOption> TimeRanges { get; }
    public IReadOnlyList<StabilityMetricOption> MetricOptions { get; }

    public StabilityViewModel(IChannelStabilityService stabilityService, ILocalizationService localization)
    {
        _stabilityService = stabilityService;
        _localization = localization;
        TimeRanges =
        [
            new StabilityTimeRangeOption(TimeSpan.FromHours(24), _localization.GetString("TimeRange.Day1")),
            new StabilityTimeRangeOption(TimeSpan.FromDays(7), _localization.GetString("TimeRange.Day7")),
            new StabilityTimeRangeOption(TimeSpan.FromDays(30), _localization.GetString("TimeRange.Day30"))
        ];
        MetricOptions =
        [
            new StabilityMetricOption("std", _localization.GetString("Stability.MetricStd")),
            new StabilityMetricOption("p2p", _localization.GetString("Stability.MetricP2p")),
            new StabilityMetricOption("drift", _localization.GetString("Stability.MetricDrift")),
            new StabilityMetricOption("completeness", _localization.GetString("Stability.MetricCompleteness"))
        ];
        _stabilityService.SnapshotsChanged += OnSnapshotsChanged;
        RefreshChannels();
        LoadHistoryAsync().SafeFireAndForget("StabilityViewModel.InitialHistory");
    }

    private void OnSnapshotsChanged() => AsyncHelper.SafeDispatcherInvoke(() =>
    {
        RefreshChannels();
        if (DateTime.UtcNow - _lastHistoryRefreshUtc >= TimeSpan.FromSeconds(30))
        {
            _loadedHistoryKey = null;
            LoadHistoryAsync().SafeFireAndForget("StabilityViewModel.PeriodicHistory");
        }
    });
    partial void OnSearchTextChanged(string value) => RefreshChannels();
    partial void OnSelectedChannelChanged(StabilityChannelItemViewModel? value) => LoadHistoryAsync().SafeFireAndForget("StabilityViewModel.ChannelChanged");
    partial void OnSelectedTimeRangeIndexChanged(int value) => LoadHistoryAsync().SafeFireAndForget("StabilityViewModel.RangeChanged");
    partial void OnSelectedMetricIndexChanged(int value) => LoadHistoryAsync().SafeFireAndForget("StabilityViewModel.MetricChanged");

    private void RefreshChannels()
    {
        if (_disposed) return;
        var selectedId = SelectedChannel?.Snapshot.ChannelId;
        var selectedKind = SelectedChannel?.Snapshot.MetricKind;
        var snapshots = _stabilityService.GetCurrentSnapshots()
            .Where(snapshot => string.IsNullOrWhiteSpace(SearchText)
                || snapshot.DeviceSN.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
                || snapshot.ChannelName.Contains(SearchText, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Channels.Clear();
        foreach (var snapshot in snapshots)
        {
            Channels.Add(new StabilityChannelItemViewModel
            {
                Snapshot = snapshot,
                StatusText = _localization.GetString(snapshot.Status switch
                {
                    ChannelStabilityStatus.Normal => "Stability.StatusNormal",
                    ChannelStabilityStatus.Degraded => "Stability.StatusDegraded",
                    ChannelStabilityStatus.Insufficient => "Stability.StatusInsufficient",
                    _ => "Stability.StatusLearning"
                }),
                Level = snapshot.Status switch
                {
                    ChannelStabilityStatus.Normal => RuntimeHealthLevel.Normal,
                    ChannelStabilityStatus.Degraded => RuntimeHealthLevel.Warning,
                    _ => RuntimeHealthLevel.Unknown
                }
            });
        }

        NormalCount = snapshots.Count(snapshot => snapshot.Status == ChannelStabilityStatus.Normal);
        DegradedCount = snapshots.Count(snapshot => snapshot.Status == ChannelStabilityStatus.Degraded);
        LearningCount = snapshots.Count - NormalCount - DegradedCount;
        SelectedChannel = Channels.FirstOrDefault(item => item.Snapshot.ChannelId == selectedId && item.Snapshot.MetricKind == selectedKind)
            ?? Channels.FirstOrDefault();
    }

    private async Task LoadHistoryAsync()
    {
        var selected = SelectedChannel ?? Channels.FirstOrDefault();
        if (selected != null && SelectedChannel == null)
        {
            SelectedChannel = selected;
            return;
        }
        if (selected == null || TimeRanges.Count == 0 || MetricOptions.Count == 0)
        {
            ReplaceSeries([]);
            HistoryStatus = _localization.GetString("Stability.SelectChannel");
            return;
        }

        var snapshot = selected.Snapshot;
        var timeRange = TimeRanges[Math.Clamp(SelectedTimeRangeIndex, 0, TimeRanges.Count - 1)];
        var metricOption = MetricOptions[Math.Clamp(SelectedMetricIndex, 0, MetricOptions.Count - 1)];
        var range = timeRange.Span;
        var metric = metricOption.Key;
        var historyKey = $"{snapshot.ChannelId}:{snapshot.MetricKind}:{range}:{metric}";
        if (_loadedHistoryKey == historyKey) return;
        _loadedHistoryKey = historyKey;
        _lastHistoryRefreshUtc = DateTime.UtcNow;
        var to = DateTime.Now;
        var from = to - range;
        try
        {
            var records = await _stabilityService.GetHistoryAsync(snapshot.ChannelId, snapshot.MetricKind, from, to);
            if (_loadedHistoryKey != historyKey) return;
            var values = records.Select(record => new DateTimePoint(record.Timestamp, MetricValue(record, metric))).ToArray();
            ReplaceSeries(values.Length == 0
                ? []
                : new ObservableCollection<ISeries>
                {
                    new LineSeries<DateTimePoint>
                    {
                        Name = $"{snapshot.DeviceSN} / {snapshot.ChannelName}",
                        Values = values,
                        GeometrySize = 5,
                        LineSmoothness = 0,
                        Stroke = new SolidColorPaint(SKColors.CornflowerBlue, 2)
                    }
                });
            XAxes =
            [
                new Axis
                {
                    Labeler = value => new DateTime((long)value).ToString("MM-dd HH:mm"),
                    LabelsRotation = 15
                }
            ];
            YAxes = [new Axis { Name = metricOption.DisplayName }];
            HistoryStatus = values.Length == 0
                ? _localization.GetString("Stability.HistoryEmpty")
                : _localization.GetFormat("Stability.HistoryLoaded", values.Length, timeRange.DisplayName);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to load stability history for {ChannelId}", snapshot.ChannelId);
            if (_loadedHistoryKey == historyKey)
                HistoryStatus = _localization.GetFormat("Common.LoadFailed", ex.Message);
        }
    }

    private static double MetricValue(ChannelStabilityRecord record, string metric) => metric switch
    {
        "p2p" => record.PeakToPeak,
        "drift" => record.DriftRatePerHour,
        "completeness" => record.DataCompleteness,
        _ => record.StdDev
    };

    private void ReplaceSeries(ObservableCollection<ISeries> series)
    {
        foreach (var item in Series)
            if (item is IDisposable disposable) disposable.Dispose();
        Series = series;
    }

    public void Dispose()
    {
        _disposed = true;
        _stabilityService.SnapshotsChanged -= OnSnapshotsChanged;
        ReplaceSeries([]);
    }
}
