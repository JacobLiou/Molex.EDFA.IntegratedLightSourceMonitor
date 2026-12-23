using LightSourceMonitor.Models;
using Microsoft.Extensions.Options;

namespace LightSourceMonitor.Tests.TestHelpers;

public static class AlarmTestOptions
{
    public static IOptions<AlarmEmailOptions> Immediate() => Options.Create(new AlarmEmailOptions
    {
        ActivationSamples = 1,
        RecoverySamples = 1,
        AggregationWindowSeconds = 0
    });
}
