using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Inspection;
using LightSourceMonitor.Services.Localization;

namespace LightSourceMonitor.ViewModels;

public sealed record MorningInspectionItemViewModel
{
    public required MorningInspectionItem Item { get; init; }
    public required string CategoryText { get; init; }
    public required string SeverityText { get; init; }
    public string Title => Item.Title;
    public string Evidence => Item.Evidence;
    public string Recommendation => Item.Recommendation;
    public string StationsText => Item.Stations.Count == 0 ? "--" : string.Join("、", Item.Stations);
}

public partial class MorningInspectionViewModel : ObservableObject
{
    private readonly IMorningInspectionService _inspectionService;
    private readonly ILocalizationService _localization;

    [ObservableProperty] private MorningInspectionReport? _report;
    [ObservableProperty] private string _summaryText = "";
    [ObservableProperty] private string _operationStatus = "";
    [ObservableProperty] private bool _isBusy;

    public ObservableCollection<MorningInspectionItemViewModel> Items { get; } = new();
    public bool HasItems => Items.Count > 0;
    public string NoIssuesText => HasItems ? "" : _localization.GetString("Morning.NoIssues");

    public MorningInspectionViewModel(IMorningInspectionService inspectionService, ILocalizationService localization)
    {
        _inspectionService = inspectionService;
        _localization = localization;
    }

    [RelayCommand]
    private async Task Generate()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            Report = await _inspectionService.GenerateAsync();
            RefreshItems();
            SummaryText = _localization.GetFormat("Morning.Summary", Report.ChannelCount, Report.SourceCount, Report.Items.Count);
            OperationStatus = Report.Items.Count == 0
                ? _localization.GetString("Morning.NoIssues")
                : _localization.GetFormat("Morning.Generated", Report.Items.Count);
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
    private async Task Export()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            if (Report == null)
                Report = await _inspectionService.GenerateAsync();
            RefreshItems();
            var path = await _inspectionService.ExportAsync(Report);
            OperationStatus = _localization.GetFormat("Morning.ExportSucceeded", path);
        }
        catch (Exception ex)
        {
            OperationStatus = _localization.GetFormat("Morning.ExportFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Locate(MorningInspectionItemViewModel item)
    {
        if (item.Item.ChannelId.HasValue)
            WeakReferenceMessenger.Default.Send(new FocusTopologyChannelMessage(item.Item.ChannelId.Value));
    }

    private void RefreshItems()
    {
        Items.Clear();
        if (Report == null) return;
        foreach (var item in Report.Items)
        {
            Items.Add(new MorningInspectionItemViewModel
            {
                Item = item,
                CategoryText = MorningInspectionText.Category(item.Category, _localization),
                SeverityText = MorningInspectionText.Severity(item.Severity, _localization)
            });
        }
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(NoIssuesText));
    }
}
