using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

public class AlarmIncidentLifecycleTests
{
    private static readonly DateTime T0 = new(2026, 12, 23, 12, 0, 0);

    [Fact]
    public void TransientSpikes_DoNotOpenIncident()
    {
        var lifecycle = new AlarmIncidentLifecycle(3, 3);

        Assert.Empty(lifecycle.Evaluate(Alarm(0)));
        Assert.Empty(lifecycle.Evaluate(Alarm(5)));
        Assert.Empty(lifecycle.Evaluate(Normal(10)));
        Assert.Empty(lifecycle.Evaluate(Alarm(15)));
        Assert.Empty(lifecycle.Evaluate(Alarm(20)));
        Assert.Empty(lifecycle.Evaluate(Normal(25)));
    }

    [Fact]
    public void SustainedViolation_OpensOnce_AndRecoversOnlyAfterThreeNormalSamples()
    {
        var lifecycle = new AlarmIncidentLifecycle(3, 3);
        lifecycle.Evaluate(Alarm(0));
        lifecycle.Evaluate(Alarm(5));
        var started = Assert.Single(lifecycle.Evaluate(Alarm(10)));

        Assert.Equal(AlarmIncidentActionKind.Started, started.Kind);
        Assert.Equal(T0, started.Incident.OccurredAt);
        Assert.Empty(lifecycle.Evaluate(Alarm(15)));
        Assert.Empty(lifecycle.Evaluate(Normal(20)));
        Assert.Empty(lifecycle.Evaluate(Normal(25)));
        var recovered = Assert.Single(lifecycle.Evaluate(Normal(30)));
        Assert.Equal(AlarmIncidentActionKind.Recovered, recovered.Kind);
        Assert.Equal(T0.AddSeconds(30), recovered.Incident.ResolvedAt);
    }

    [Fact]
    public void WarningToCritical_EscalatesOnceWithoutOpeningNewIncident()
    {
        var lifecycle = new AlarmIncidentLifecycle(1, 3);
        var started = Assert.Single(lifecycle.Evaluate(Alarm(0, AlarmLevel.Warning)));
        var escalated = Assert.Single(lifecycle.Evaluate(Alarm(5, AlarmLevel.Critical)));

        Assert.Equal(AlarmIncidentActionKind.Started, started.Kind);
        Assert.Equal(AlarmIncidentActionKind.Escalated, escalated.Kind);
        Assert.Same(started.Incident, escalated.Incident);
        Assert.Equal(AlarmLevel.Critical, escalated.Incident.Level);
        Assert.Empty(lifecycle.Evaluate(Alarm(10, AlarmLevel.Warning)));
    }

    [Fact]
    public void TypeSwitch_ResolvesOldIncidentAndStartsNewType()
    {
        var lifecycle = new AlarmIncidentLifecycle(1, 1);
        lifecycle.Evaluate(Alarm(0));

        var actions = lifecycle.Evaluate(Normal(5) with
        {
            ViolationType = AlarmType.WavelengthDrift,
            Level = AlarmLevel.Warning,
            Delta = 0.06
        });

        Assert.Equal(2, actions.Count);
        Assert.Equal(AlarmIncidentActionKind.Recovered, actions[0].Kind);
        Assert.Equal(AlarmIncidentActionKind.Started, actions[1].Kind);
        Assert.Equal(AlarmType.WavelengthDrift, actions[1].Incident.AlarmType);
    }

    private static AlarmAssessment Alarm(int seconds, AlarmLevel level = AlarmLevel.Critical) => Normal(seconds) with
    {
        ViolationType = AlarmType.PowerDrift,
        Level = level,
        Delta = level == AlarmLevel.Critical ? 0.35 : 0.25
    };

    private static AlarmAssessment Normal(int seconds) => new()
    {
        ChannelId = 1,
        OccurredAt = T0.AddSeconds(seconds),
        DeviceSn = "SN-A",
        ChannelName = "CH1",
        MeasuredValue = -10.35,
        SpecValue = -10,
        Delta = 0
    };
}
