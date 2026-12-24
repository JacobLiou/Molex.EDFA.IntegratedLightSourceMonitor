using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using LightSourceMonitor.Data;
using LightSourceMonitor.Helpers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace LightSourceMonitor.ViewModels;

public partial class AlarmRecordViewModel : ObservableObject
{
    public long Id { get; set; }
    /// <summary>通道 ID（拓扑定位 fly-to 用；WM 波长服务为负数编码）。</summary>
    public int ChannelId { get; set; }
    [ObservableProperty] private DateTime _occurredAt;
    [ObservableProperty] private string _level = "";
    [ObservableProperty] private string _levelColor = "#FF1744";
    [ObservableProperty] private string _channelName = "";
    [ObservableProperty] private double _measuredValue;
    [ObservableProperty] private double _specValue;
    [ObservableProperty] private double _delta;
    [ObservableProperty] private bool _emailSent;
}

public partial class AlarmViewModel : ObservableObject, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly IAlarmService _alarmService;
    private readonly IChannelCatalog _channelCatalog;
    private bool _disposed;

    [ObservableProperty] private ObservableCollection<AlarmRecordViewModel> _alarms = new();
    [ObservableProperty] private AlarmLevelOption? _selectedLevelOption;
    [ObservableProperty] private TimeRangeOption? _selectedTimeRangeOption;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isMuted;
    [ObservableProperty] private int _totalAlarmCount;
    [ObservableProperty] private IncidentDetailViewModel? _selectedIncident;
    [ObservableProperty] private bool _isDetailVisible;

    public List<AlarmLevelOption> LevelOptions { get; } = new()
    {
        new(AlarmLevelFilter.All),
        new(AlarmLevelFilter.Critical),
        new(AlarmLevelFilter.Warning)
    };

    public List<TimeRangeOption> TimeRangeOptions { get; } = new()
    {
        new(TimeRangeKind.Hour1),
        new(TimeRangeKind.Day1),
        new(TimeRangeKind.Day7),
        new(TimeRangeKind.All)
    };

    public AlarmViewModel(IServiceProvider services, IAlarmService alarmService, IChannelCatalog channelCatalog)
    {
        _services = services;
        _alarmService = alarmService;
        _channelCatalog = channelCatalog;

        SelectedLevelOption = LevelOptions[0];
        SelectedTimeRangeOption = TimeRangeOptions[1]; // 最近24小时

        _alarmService.AlarmRaised += OnAlarmRaised;
        LoadAlarmsAsync().SafeFireAndForget("AlarmViewModel.LoadAlarms");
    }

    partial void OnSelectedLevelOptionChanged(AlarmLevelOption? value) => LoadAlarmsAsync().SafeFireAndForget("AlarmVM.FilterLevel");
    partial void OnSelectedTimeRangeOptionChanged(TimeRangeOption? value) => LoadAlarmsAsync().SafeFireAndForget("AlarmVM.FilterTime");
    partial void OnSearchTextChanged(string value) => LoadAlarmsAsync().SafeFireAndForget("AlarmVM.FilterSearch");

    private async Task LoadAlarmsAsync()
    {
        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();

            IQueryable<AlarmEvent> query = db.AlarmEvents.AsQueryable();

            var cutoff = (SelectedTimeRangeOption?.Value ?? TimeRangeKind.Day1) switch
            {
                TimeRangeKind.Hour1 => DateTime.Now.AddHours(-1),
                TimeRangeKind.Day1 => DateTime.Now.AddHours(-24),
                TimeRangeKind.Day7 => DateTime.Now.AddDays(-7),
                _ => (DateTime?)null
            };
            if (cutoff.HasValue)
                query = query.Where(a => a.OccurredAt >= cutoff.Value);

            switch (SelectedLevelOption?.Value)
            {
                case AlarmLevelFilter.Critical:
                    query = query.Where(a => a.Level == AlarmLevel.Critical);
                    break;
                case AlarmLevelFilter.Warning:
                    query = query.Where(a => a.Level == AlarmLevel.Warning);
                    break;
            }

            var alarmList = await query.OrderByDescending(a => a.OccurredAt).Take(500).ToListAsync();

            var records = alarmList.Select(a => ToViewModel(a)).ToList();

            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                var search = SearchText.Trim();
                records = records.Where(r =>
                    r.ChannelName.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            AsyncHelper.SafeDispatcherInvoke(() =>
            {
                Alarms.Clear();
                foreach (var r in records)
                    Alarms.Add(r);
                TotalAlarmCount = Alarms.Count;
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to load alarm records");
        }
    }

    private void OnAlarmRaised(AlarmEvent alarm)
    {
        AsyncHelper.SafeDispatcherInvoke(() =>
        {
            var vm = ToViewModel(alarm);
            Alarms.Insert(0, vm);
            while (Alarms.Count > 500)
                Alarms.RemoveAt(Alarms.Count - 1);
            TotalAlarmCount = Alarms.Count;
        });
    }

    private AlarmRecordViewModel ToViewModel(AlarmEvent a)
    {
        string channelDisplay;
        if (WmAlarmChannelIds.IsWavelengthServiceAlarm(a.ChannelId)
            && WmAlarmChannelIds.TryDecode(a.ChannelId, out var wmIdx))
        {
            channelDisplay = L10n.GetFormat("Alarm.WmChannelLabel", wmIdx);
        }
        else
        {
            var ch = _channelCatalog.GetById(a.ChannelId);
            channelDisplay = ch != null
                ? $"{ch.DeviceSN}-{ch.ChannelName}"
                : L10n.Get("Common.UnknownChannel");
        }

        return new AlarmRecordViewModel
        {
            Id = a.Id,
            ChannelId = a.ChannelId,
            OccurredAt = a.OccurredAt,
            Level = AlarmText.Level(a.Level),
            LevelColor = a.Level == AlarmLevel.Critical ? "#FF1744" : "#FFAB00",
            ChannelName = channelDisplay,
            MeasuredValue = a.MeasuredValue,
            SpecValue = a.SpecValue,
            Delta = a.Delta,
            EmailSent = a.EmailSent
        };
    }

    [RelayCommand]
    private async Task ShowDetails(AlarmRecordViewModel record)
    {
        if (SelectedIncident == null)
            SelectedIncident = _services.GetRequiredService<IncidentDetailViewModel>();
        IsDetailVisible = true;
        await SelectedIncident.LoadAsync(record.Id);
    }

    [RelayCommand]
    private void CloseDetails()
    {
        IsDetailVisible = false;
        SelectedIncident = null;
    }

    /// <summary>定位到拓扑：广播 fly-to 消息（MainViewModel 切页 + TopologyViewModel 高亮通道）。</summary>
    [RelayCommand]
    private void LocateOnTopology(AlarmRecordViewModel record) =>
        WeakReferenceMessenger.Default.Send(new FocusTopologyChannelMessage(record.ChannelId));
    [RelayCommand]
    private void ToggleMute()
    {
        IsMuted = !IsMuted;
    }

    [RelayCommand]
    private void ClearFilters()
    {
        SelectedLevelOption = LevelOptions[0];
        SelectedTimeRangeOption = TimeRangeOptions[1];
        SearchText = "";
    }

    [RelayCommand]
    private async Task Refresh()
    {
        await LoadAlarmsAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _alarmService.AlarmRaised -= OnAlarmRaised;
    }
}
