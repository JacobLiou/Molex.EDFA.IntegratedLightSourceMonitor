using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Localization;

namespace LightSourceMonitor.Services.Incident;

public static class IncidentAnalysisBuilder
{
    public static IncidentAnalysisModel Build(
        IncidentDetailModel detail,
        IncidentAnalysisOptions options,
        ILocalizationService localization)
    {
        var incident = detail.Incident;
        var phenomenon = localization.GetFormat(incident.AlarmType switch
        {
            AlarmType.PowerDrift => "Incident.AnalysisPower",
            AlarmType.WavelengthDrift => "Incident.AnalysisWavelength",
            AlarmType.StabilityDegraded => "Incident.AnalysisStability",
            AlarmType.DeviceOffline => "Incident.AnalysisOffline",
            _ => "Incident.AnalysisGeneric"
        }, incident.MeasuredValue.ToString("F3"), incident.SpecValue.ToString("F3"), incident.Delta.ToString("F3"));

        var evidence = new List<string>
        {
            localization.GetFormat("Incident.EvidencePeak", incident.Delta.ToString("F3"))
        };
        if (detail.StabilityContext != null)
        {
            evidence.Add(localization.GetFormat("Incident.EvidenceStability",
                detail.StabilityContext.StdDev.ToString("F4"),
                detail.StabilityContext.DriftRatePerHour.ToString("+0.0000;-0.0000")));
        }
        else
        {
            evidence.Add(localization.GetString("Incident.EvidenceNoStability"));
        }
        evidence.Add(localization.GetFormat("Incident.EvidenceOtherCount", detail.OtherIncidents.Count));
        evidence.Add(detail.Stations.Count == 0
            ? localization.GetString("Incident.EvidenceNoStations")
            : localization.GetFormat("Incident.EvidenceStations", string.Join("、", detail.Stations)));

        var recommendations = BuildRecommendations(detail, options, localization);
        return new IncidentAnalysisModel
        {
            Phenomenon = phenomenon,
            Evidence = evidence,
            Recommendations = recommendations
        };
    }

    private static IReadOnlyList<string> BuildRecommendations(
        IncidentDetailModel detail,
        IncidentAnalysisOptions options,
        ILocalizationService localization)
    {
        var recommendations = new List<string>();
        if (detail.Incident.AlarmType == AlarmType.StabilityDegraded)
        {
            recommendations.Add(localization.GetString("Incident.RecommendStabilityTrend"));
            recommendations.Add(localization.GetString("Incident.RecommendNoFaultClaim"));
        }
        else if (detail.Incident.AlarmType == AlarmType.DeviceOffline)
        {
            recommendations.Add(localization.GetString("Incident.RecommendOffline"));
        }
        else if (detail.OtherIncidents.Count > 0)
        {
            recommendations.Add(localization.GetString("Incident.RecommendCommonSource"));
        }
        else
        {
            recommendations.Add(localization.GetString("Incident.RecommendSingleChannel"));
        }

        var environment = detail.Environment;
        if (environment != null
            && (Math.Abs(environment.AverageTemperatureDelta) >= options.TemperatureChangeThresholdC
                || Math.Abs(environment.AverageVoltageDelta) >= options.VoltageChangeThresholdV))
        {
            recommendations.Add(localization.GetString("Incident.RecommendEnvironment"));
        }
        return recommendations;
    }
}
