using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Incident;
using LightSourceMonitor.Tests.TestHelpers;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

public class IncidentAnalysisBuilderTests
{
    [Fact]
    public void SingleChannel_RecommendsIndependentOpticalPath()
    {
        var analysis = Build(AlarmType.PowerDrift, otherIncidents: 0);

        Assert.Contains("single", analysis.Recommendations);
        Assert.DoesNotContain("common", analysis.Recommendations);
    }

    [Fact]
    public void MultipleChannels_RecommendsCommonSourceChecks()
    {
        var analysis = Build(AlarmType.PowerDrift, otherIncidents: 2);

        Assert.Contains("common", analysis.Recommendations);
        Assert.DoesNotContain("single", analysis.Recommendations);
    }

    [Fact]
    public void StabilityDeviation_DoesNotDeclareFailure()
    {
        var analysis = Build(AlarmType.StabilityDegraded, otherIncidents: 0);

        Assert.Equal("stability", analysis.Phenomenon);
        Assert.Contains("no-fault", analysis.Recommendations);
    }

    [Fact]
    public void Offline_RecommendsPhysicalLinkChecks()
    {
        var analysis = Build(AlarmType.DeviceOffline, otherIncidents: 0);

        Assert.Contains("offline", analysis.Recommendations);
    }

    [Fact]
    public void EnvironmentChange_OnlyAddsCorrelationHintAboveThreshold()
    {
        var below = Build(AlarmType.PowerDrift, otherIncidents: 0, temperatureDelta: 0.2);
        var above = Build(AlarmType.PowerDrift, otherIncidents: 0, temperatureDelta: 1.2);

        Assert.DoesNotContain("environment", below.Recommendations);
        Assert.Contains("environment", above.Recommendations);
    }

    private static IncidentAnalysisModel Build(AlarmType type, int otherIncidents, double temperatureDelta = 0)
    {
        var detail = new IncidentDetailModel
        {
            Incident = new AlarmEvent
            {
                AlarmType = type,
                Level = AlarmLevel.Warning,
                MeasuredValue = -10.4,
                SpecValue = -10,
                Delta = 0.4
            },
            OtherIncidents = Enumerable.Range(0, otherIncidents).Select(_ => new AlarmEvent()).ToList(),
            Environment = new EnvironmentChange { AverageTemperatureDelta = temperatureDelta },
            StabilityContext = new ChannelStabilityRecord { StdDev = 0.03, DriftRatePerHour = -0.01 }
        };
        var localization = new FakeLocalizationService(new Dictionary<string, string>
        {
            ["Incident.AnalysisPower"] = "power",
            ["Incident.AnalysisWavelength"] = "wavelength",
            ["Incident.AnalysisStability"] = "stability",
            ["Incident.AnalysisOffline"] = "offline",
            ["Incident.AnalysisGeneric"] = "generic",
            ["Incident.EvidencePeak"] = "peak {0}",
            ["Incident.EvidenceStability"] = "stability {0} {1}",
            ["Incident.EvidenceOtherCount"] = "other {0}",
            ["Incident.EvidenceStations"] = "stations {0}",
            ["Incident.EvidenceNoStations"] = "no-stations",
            ["Incident.RecommendSingleChannel"] = "single",
            ["Incident.RecommendCommonSource"] = "common",
            ["Incident.RecommendStabilityTrend"] = "trend",
            ["Incident.RecommendNoFaultClaim"] = "no-fault",
            ["Incident.RecommendOffline"] = "offline",
            ["Incident.RecommendEnvironment"] = "environment"
        });
        return IncidentAnalysisBuilder.Build(detail, new IncidentAnalysisOptions(), localization);
    }
}
