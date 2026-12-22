namespace LightSourceMonitor.ViewModels;

/// <summary>告警 → 拓扑定位（fly-to）：跨页面弱引用消息（CommunityToolkit.Mvvm Messenger）。</summary>
public sealed record FocusTopologyChannelMessage(int ChannelId);

/// <summary>拓扑 chip → 趋势页单通道（TrendViewModel 过滤该通道曲线）。</summary>
public sealed record FocusTrendChannelMessage(int ChannelId);
