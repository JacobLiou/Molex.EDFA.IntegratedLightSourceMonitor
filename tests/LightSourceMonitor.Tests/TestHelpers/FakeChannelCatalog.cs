using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Channels;

namespace LightSourceMonitor.Tests.TestHelpers;

/// <summary>内存版通道目录（拓扑编辑器/VM 测试用）。</summary>
public sealed class FakeChannelCatalog : IChannelCatalog
{
    private readonly List<LaserChannel> _channels;
    private readonly Dictionary<int, LaserChannel> _map;

    public FakeChannelCatalog(params LaserChannel[] channels)
    {
        _channels = channels.ToList();
        _map = channels.ToDictionary(c => c.Id);
    }

    public IReadOnlyList<LaserChannel> GetAllChannels() => _channels;

    public IReadOnlyList<LaserChannel> GetEnabledChannels() => _channels.Where(c => c.IsEnabled).ToList();

    public LaserChannel? GetById(int channelId) => _map.TryGetValue(channelId, out var ch) ? ch : null;

    public IReadOnlyDictionary<int, LaserChannel> GetChannelMap() => _map;
}
