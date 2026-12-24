using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Acquisition;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Health;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Services.Support;
using LightSourceMonitor.Tests.TestHelpers;
using LightSourceMonitor.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.ViewModels;

public class OverviewNavigationTests
{
    [Fact]
    public void ViewAllAlarms_NavigatesToAlarmPageNotTrendPage()
    {
        using var db = new SqliteTestDb();
        using var temp = new TempRuntimeDirectory();
        var driver = new DriverSettings
        {
            Devices =
            [
                new PdDeviceSettings
                {
                    DeviceSN = "SN-A",
                    UsbAddress = "SIM",
                    Channels = [new PdChannelSettings { ChannelIndex = 0, ChannelName = "CH1", SpecPowerMin = -10.5, SpecPowerMax = -9.5 }]
                }
            ]
        };
        var services = new ServiceCollection();
        services.AddSingleton(Options.Create(driver));
        services.AddSingleton(Options.Create(new WavelengthServiceSettings()));
        var catalog = new ChannelCatalog(Options.Create(driver));
        services.AddSingleton<IChannelCatalog>(catalog);
        var acquisition = new FakeAcquisitionService();
        services.AddSingleton<IAcquisitionService>(acquisition);
        var alarmService = new AlarmService(db.Services, NullLogger<AlarmService>.Instance,
            new FakeEmailService(), AlarmTestOptions.Immediate());
        services.AddSingleton<IAlarmService>(alarmService);
        services.AddSingleton<IRuntimeHealthService>(new FakeRuntimeHealthService());
        services.AddSingleton<IBuildInfoService>(new BuildInfoService(temp.Paths, Options.Create(new TopologySettings())));
        services.AddSingleton<ILocalizationService>(new FakeLocalizationService());
        services.AddTransient<AlarmViewModel>();
        var mainVm = new MainViewModel(services.BuildServiceProvider(), Options.Create(driver), new FakeLocalizationService(),
            alarmService, acquisition, new FakeRuntimeHealthService(),
            new BuildInfoService(temp.Paths, Options.Create(new TopologySettings())));
        services.AddSingleton(mainVm);
        var provider = services.BuildServiceProvider();
        var overview = new OverviewViewModel(provider, catalog, acquisition, alarmService,
            Options.Create(driver), Options.Create(new WavelengthServiceSettings()));

        overview.NavigateToAlarmsCommand.Execute(null);

        Assert.IsType<AlarmViewModel>(mainVm.CurrentPage);
        Assert.Equal(MainViewModel.AlarmPageIndex, mainVm.SelectedNavIndex);
        Assert.NotEqual(2, mainVm.SelectedNavIndex);
        overview.Dispose();
        db.Dispose();
        temp.Dispose();
        provider.Dispose();
    }
}
