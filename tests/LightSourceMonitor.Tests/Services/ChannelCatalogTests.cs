using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Channels;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

/// <summary>通道目录：稳定 Id 生成（FNV）、排序、过滤、默认命名与配置校验。</summary>
public class ChannelCatalogTests
{
    private static DriverSettings MakeSettings(params PdDeviceSettings[] devices) => new() { Devices = devices.ToList() };

    private static PdDeviceSettings MakeDevice(string sn, bool enabled = true, params PdChannelSettings[] channels) =>
        new() { DeviceSN = sn, UsbAddress = $"USB-{sn}", Enabled = enabled, Channels = channels.ToList() };

    private static PdChannelSettings MakeChannel(int index, string name = "", bool enabled = true) => new()
    {
        ChannelIndex = index, ChannelName = name, SpecWavelength = 1550,
        SpecPowerMin = -11, SpecPowerMax = -9, AlarmDelta = 0.15, IsEnabled = enabled
    };

    private static ChannelCatalog Create(DriverSettings settings) =>
        new(Options.Create(settings));

    [Fact]
    public void StableIds_AreDeterministicAcrossInstances()
    {
        var settings = MakeSettings(
            MakeDevice("SN-A", true, MakeChannel(0), MakeChannel(3)),
            MakeDevice("SN-B", true, MakeChannel(1)));

        var ids1 = Create(settings).GetAllChannels().Select(c => c.Id).ToList();
        var ids2 = Create(settings).GetAllChannels().Select(c => c.Id).ToList();

        Assert.Equal(ids1, ids2);
    }

    [Fact]
    public void StableIds_AreUniqueAndPositive()
    {
        var settings = MakeSettings(
            MakeDevice("SN-A", channels: Enumerable.Range(0, 8).Select(i => MakeChannel(i)).ToArray()),
            MakeDevice("SN-B", channels: Enumerable.Range(0, 8).Select(i => MakeChannel(i)).ToArray()));

        var ids = Create(settings).GetAllChannels().Select(c => c.Id).ToList();

        Assert.Equal(16, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(ids, id => Assert.InRange(id, 1, int.MaxValue));
    }

    [Fact]
    public void DisabledDevice_ChannelsExcluded()
    {
        var settings = MakeSettings(
            MakeDevice("SN-A", channels: MakeChannel(0)),
            MakeDevice("SN-B", enabled: false, channels: MakeChannel(1)));

        var channels = Create(settings).GetAllChannels();

        var channel = Assert.Single(channels);
        Assert.Equal("SN-A", channel.DeviceSN);
    }

    [Fact]
    public void GetEnabledChannels_FiltersDisabledChannels()
    {
        var settings = MakeSettings(
            MakeDevice("SN-A", true, MakeChannel(0), MakeChannel(1, enabled: false), MakeChannel(2)));

        var enabled = Create(settings).GetEnabledChannels();

        Assert.Equal(new[] { 0, 2 }, enabled.Select(c => c.ChannelIndex).ToList());
    }

    [Fact]
    public void EmptyChannelName_GetsDefaultName()
    {
        var settings = MakeSettings(MakeDevice("SN-A", channels: MakeChannel(2, name: "")));

        var channel = Assert.Single(Create(settings).GetAllChannels());

        Assert.Equal("CH3", channel.ChannelName); // ChannelIndex 2 → CH3
    }

    [Fact]
    public void Channels_SortedByDeviceSnThenChannelIndex()
    {
        var settings = MakeSettings(
            MakeDevice("SN-B", true, MakeChannel(5), MakeChannel(1)),
            MakeDevice("SN-A", true, MakeChannel(3), MakeChannel(0)));

        var channels = Create(settings).GetAllChannels();

        Assert.Equal(
            new[] { ("SN-A", 0), ("SN-A", 3), ("SN-B", 1), ("SN-B", 5) },
            channels.Select(c => (c.DeviceSN, c.ChannelIndex)).ToList());
    }

    [Fact]
    public void GetById_ResolvesFromMap()
    {
        var settings = MakeSettings(MakeDevice("SN-A", channels: MakeChannel(0)));
        var catalog = Create(settings);
        var channel = Assert.Single(catalog.GetAllChannels());

        var byId = catalog.GetById(channel.Id);

        Assert.NotNull(byId);
        Assert.Equal(channel.Id, byId.Id);
        Assert.Null(catalog.GetById(12345));
    }

    [Fact]
    public void GetChannelMap_MatchesGetAllChannels()
    {
        var settings = MakeSettings(MakeDevice("SN-A", true, MakeChannel(0), MakeChannel(1)));
        var catalog = Create(settings);

        var map = catalog.GetChannelMap();
        var all = catalog.GetAllChannels();

        Assert.Equal(all.Count, map.Count);
        Assert.All(all, c => Assert.Same(c, map[c.Id]));
    }

    [Fact]
    public void InvalidConfig_Throws()
    {
        var settings = MakeSettings(
            MakeDevice("SN-A", channels: MakeChannel(0)),
            MakeDevice("sn-a", channels: MakeChannel(0))); // 重复 DeviceSN

        Assert.Throws<InvalidOperationException>(() => Create(settings));
    }
}
