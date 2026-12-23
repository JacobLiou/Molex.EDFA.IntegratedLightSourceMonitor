using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Alarm;

public sealed record AlarmAssessment
{
    public required int ChannelId { get; init; }
    public required DateTime OccurredAt { get; init; }
    public AlarmType? ViolationType { get; init; }
    public AlarmLevel Level { get; init; }
    public double MeasuredValue { get; init; }
    public double SpecValue { get; init; }
    public double Delta { get; init; }
    public string DeviceSn { get; init; } = "";
    public string ChannelName { get; init; } = "";
    public double? SpecMin { get; init; }
    public double? SpecMax { get; init; }
}

public enum AlarmIncidentActionKind
{
    Started,
    Escalated,
    Recovered
}

public sealed record AlarmIncidentAction(
    AlarmIncidentActionKind Kind,
    AlarmEvent Incident,
    AlarmAssessment Assessment);

/// <summary>纯事件状态机：瞬时测量只产生评估，连续 N 次开事件，连续 M 次恢复。</summary>
public sealed class AlarmIncidentLifecycle
{
    private sealed class Candidate
    {
        public required AlarmType Type { get; init; }
        public required DateTime FirstAt { get; init; }
        public int Count { get; set; }
        public AlarmLevel Level { get; set; }
        public double MeasuredValue { get; set; }
        public double SpecValue { get; set; }
        public double PeakDelta { get; set; }
    }

    private sealed class ActiveIncident
    {
        public required AlarmEvent Event { get; init; }
        public int NormalStreak { get; set; }
    }

    private readonly int _activationSamples;
    private readonly int _recoverySamples;
    private readonly Dictionary<int, Candidate> _candidates = new();
    private readonly Dictionary<int, ActiveIncident> _active = new();

    public AlarmIncidentLifecycle(int activationSamples, int recoverySamples)
    {
        _activationSamples = Math.Max(1, activationSamples);
        _recoverySamples = Math.Max(1, recoverySamples);
    }

    public IReadOnlyList<AlarmIncidentAction> Evaluate(AlarmAssessment assessment)
    {
        var actions = new List<AlarmIncidentAction>();
        var hasViolation = assessment.ViolationType.HasValue;
        _active.TryGetValue(assessment.ChannelId, out var active);

        if (active != null)
        {
            if (hasViolation && active.Event.AlarmType == assessment.ViolationType!.Value)
            {
                active.NormalStreak = 0;
                UpdatePeak(active.Event, assessment);
                if (assessment.Level > active.Event.Level)
                {
                    active.Event.Level = assessment.Level;
                    actions.Add(new AlarmIncidentAction(AlarmIncidentActionKind.Escalated, active.Event, assessment));
                }
                return actions;
            }

            active.NormalStreak++;
            if (active.NormalStreak >= _recoverySamples)
            {
                _active.Remove(assessment.ChannelId);
                active.Event.ResolvedAt = assessment.OccurredAt;
                actions.Add(new AlarmIncidentAction(AlarmIncidentActionKind.Recovered, active.Event, assessment));
            }
        }

        if (!hasViolation)
        {
            _candidates.Remove(assessment.ChannelId);
            return actions;
        }

        var type = assessment.ViolationType!.Value;
        if (!_candidates.TryGetValue(assessment.ChannelId, out var candidate) || candidate.Type != type)
        {
            candidate = new Candidate
            {
                Type = type,
                FirstAt = assessment.OccurredAt,
                Count = 0,
                Level = assessment.Level,
                MeasuredValue = assessment.MeasuredValue,
                SpecValue = assessment.SpecValue,
                PeakDelta = 0
            };
            _candidates[assessment.ChannelId] = candidate;
        }

        candidate.Count++;
        candidate.Level = (AlarmLevel)Math.Max((int)candidate.Level, (int)assessment.Level);
        if (assessment.Delta >= candidate.PeakDelta)
        {
            candidate.PeakDelta = assessment.Delta;
            candidate.MeasuredValue = assessment.MeasuredValue;
            candidate.SpecValue = assessment.SpecValue;
        }

        if (candidate.Count < _activationSamples)
            return actions;

        if (_active.TryGetValue(assessment.ChannelId, out var remaining))
        {
            _active.Remove(assessment.ChannelId);
            remaining.Event.ResolvedAt = assessment.OccurredAt;
            actions.Add(new AlarmIncidentAction(AlarmIncidentActionKind.Recovered, remaining.Event, assessment));
        }

        var incident = new AlarmEvent
        {
            ChannelId = assessment.ChannelId,
            OccurredAt = candidate.FirstAt,
            AlarmType = candidate.Type,
            Level = candidate.Level,
            MeasuredValue = candidate.MeasuredValue,
            SpecValue = candidate.SpecValue,
            Delta = candidate.PeakDelta
        };
        _active[assessment.ChannelId] = new ActiveIncident { Event = incident };
        _candidates.Remove(assessment.ChannelId);
        actions.Add(new AlarmIncidentAction(AlarmIncidentActionKind.Started, incident, assessment));
        return actions;
    }

    private static void UpdatePeak(AlarmEvent incident, AlarmAssessment assessment)
    {
        if (assessment.Delta < incident.Delta) return;
        incident.Delta = assessment.Delta;
        incident.MeasuredValue = assessment.MeasuredValue;
        incident.SpecValue = assessment.SpecValue;
    }
}
