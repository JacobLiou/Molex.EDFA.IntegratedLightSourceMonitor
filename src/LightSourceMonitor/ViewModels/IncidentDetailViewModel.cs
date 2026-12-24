using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Incident;
using LightSourceMonitor.Services.Localization;

namespace LightSourceMonitor.ViewModels;

public sealed record IncidentNotificationItemViewModel
{
    public DateTime OccurredAt { get; init; }
    public string PhaseText { get; init; } = "";
    public string StatusText { get; init; } = "";
    public string ReasonText { get; init; } = "";
    public int ChannelCount { get; init; }
}

public partial class IncidentDetailViewModel : ObservableObject
{
    private readonly IIncidentDetailService _incidentService;
    private readonly IMaintenanceService _maintenanceService;
    private readonly ILocalizationService _localization;

    [ObservableProperty] private IncidentDetailModel? _detail;
    [ObservableProperty] private string _ackNote = "";
    [ObservableProperty] private string _maintenanceReason = "";
    [ObservableProperty] private int _maintenanceMinutes = 60;
    [ObservableProperty] private string _maintenanceStatusText = "";
    [ObservableProperty] private string _operationStatus = "";
    [ObservableProperty] private bool _isBusy;

    public ObservableCollection<IncidentNotificationItemViewModel> Notifications { get; } = new();

    public IncidentDetailViewModel(
        IIncidentDetailService incidentService,
        IMaintenanceService maintenanceService,
        ILocalizationService localization)
    {
        _incidentService = incidentService;
        _maintenanceService = maintenanceService;
        _localization = localization;
    }

    public string Title => Detail == null ? "" : _localization.GetFormat("Incident.Title", Detail.Incident.Id);
    public string DeviceChannelText => Detail == null ? "" : $"{Detail.DeviceSn} / {Detail.ChannelName}";
    public string LevelText => Detail == null ? "" : AlarmText.Level(Detail.Incident.Level);
    public string PeakText => Detail == null ? "" : Detail.Incident.Delta.ToString("F3");
    public string DurationText => Detail == null ? "" : Detail.Duration.ToString();
    public string StatusText => Detail == null ? "" : _localization.GetString(
        Detail.Incident.ResolvedAt.HasValue ? "Incident.StatusRecovered"
            : Detail.Incident.AcknowledgedAt.HasValue ? "Incident.StatusAcknowledged"
            : "Incident.StatusActive");
    public string RackText => string.IsNullOrWhiteSpace(Detail?.RackName)
        ? _localization.GetString("Incident.Unassigned") : Detail!.RackName;
    public string StationsText => Detail == null || Detail.Stations.Count == 0
        ? _localization.GetString("Incident.Unassigned") : string.Join("、", Detail.Stations);
    public string EnvironmentText => Detail?.EnvironmentSummary ?? "";
    public string OtherIncidentsText => Detail == null || Detail.OtherIncidents.Count == 0
        ? _localization.GetString("Incident.NoOtherIncidents")
        : string.Join(Environment.NewLine, Detail.OtherIncidents.Select(item =>
            $"{item.OccurredAt:MM-dd HH:mm:ss} · {item.AlarmType} · {item.Level} · CH {item.ChannelId}"));
    public string AckInfoText => Detail?.Incident.AcknowledgedAt.HasValue == true
        ? _localization.GetFormat("Incident.AckInfo", Detail.Incident.AcknowledgedAt, Detail.Incident.AcknowledgedBy)
        : _localization.GetString("Incident.NotAcknowledged");
    public string NotificationEmptyText => Notifications.Count == 0
        ? _localization.GetString("Incident.NoNotifications") : "";
    public bool HasNotifications => Notifications.Count > 0;

    public async Task LoadAsync(long incidentId)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            Detail = await _incidentService.GetAsync(incidentId);
            AckNote = Detail.Incident.AckNote;
            RefreshNotifications();
            await RefreshMaintenanceStatus();
            OnPropertyChanged(string.Empty);
        }
        catch (Exception ex)
        {
            OperationStatus = _localization.GetFormat("Common.LoadFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task Acknowledge()
    {
        if (Detail == null || IsBusy) return;
        IsBusy = true;
        try
        {
            Detail = await _incidentService.AcknowledgeAsync(Detail.Incident.Id, AckNote);
            OperationStatus = _localization.GetString(Detail.Incident.ResolvedAt.HasValue
                ? "Incident.AckSavedResolved" : "Incident.AckSavedActive");
            OnPropertyChanged(string.Empty);
        }
        catch (Exception ex)
        {
            OperationStatus = _localization.GetFormat("Common.SaveFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task StartMaintenance()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await _maintenanceService.StartAsync(TimeSpan.FromMinutes(MaintenanceMinutes), MaintenanceReason);
            await RefreshMaintenanceStatus();
            OperationStatus = _localization.GetString("Incident.MaintenanceStarted");
        }
        catch (Exception ex)
        {
            OperationStatus = _localization.GetFormat("Common.SaveFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task StopMaintenance()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await _maintenanceService.StopAsync();
            await RefreshMaintenanceStatus();
            OperationStatus = _localization.GetString("Incident.MaintenanceStopped");
        }
        catch (Exception ex)
        {
            OperationStatus = _localization.GetFormat("Common.SaveFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task Export()
    {
        if (Detail == null || IsBusy) return;
        IsBusy = true;
        try
        {
            var path = await _incidentService.ExportAsync(Detail.Incident.Id);
            OperationStatus = _localization.GetFormat("Incident.ExportSucceeded", path);
        }
        catch (Exception ex)
        {
            OperationStatus = _localization.GetFormat("Incident.ExportFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshMaintenanceStatus()
    {
        var status = await _maintenanceService.GetStatusAsync();
        MaintenanceStatusText = status.IsSuppressed
            ? _localization.GetFormat("Incident.MaintenanceActive", status.Reason, status.EndAt, status.Remaining)
            : _localization.GetString("Incident.MaintenanceInactive");
    }

    private void RefreshNotifications()
    {
        Notifications.Clear();
        if (Detail == null) return;
        foreach (var item in Detail.Notifications)
        {
            Notifications.Add(new IncidentNotificationItemViewModel
            {
                OccurredAt = item.OccurredAt,
                PhaseText = _localization.GetString(item.Phase switch
                {
                    AlarmNotificationPhase.Started => "Email.PhaseStarted",
                    AlarmNotificationPhase.Escalated => "Email.PhaseEscalated",
                    _ => "Email.PhaseRecovered"
                }),
                StatusText = _localization.GetString(item.Status switch
                {
                    AlarmNotificationStatus.Success => "Incident.NotificationSuccess",
                    AlarmNotificationStatus.Failed => "Incident.NotificationFailed",
                    _ => "Incident.NotificationSkipped"
                }),
                ReasonText = item.Reason,
                ChannelCount = item.ChannelCount
            });
        }
        OnPropertyChanged(nameof(HasNotifications));
        OnPropertyChanged(nameof(NotificationEmptyText));
    }
}
