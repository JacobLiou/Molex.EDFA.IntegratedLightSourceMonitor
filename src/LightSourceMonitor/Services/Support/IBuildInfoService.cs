using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Support;

public interface IBuildInfoService
{
    BuildInfoSnapshot Current { get; }
}
