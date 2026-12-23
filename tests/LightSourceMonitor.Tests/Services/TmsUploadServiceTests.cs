using System.Text.Json;
using LightSourceMonitor.Tests.TestHelpers;
using LightSourceMonitor.Services.Tms;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using MeasurementRecord = LightSourceMonitor.Models.MeasurementRecord;
using WmMeasurementRecord = LightSourceMonitor.Models.WmMeasurementRecord;
using WbaMeasurementRecord = LightSourceMonitor.Models.WbaMeasurementRecord;

namespace LightSourceMonitor.Tests.Services;

/// <summary>
/// TMS 上传服务（简单版契约：三流分型端点 + Id 游标 + Simulated/Rest 双模式；本地回环假服务器，无真实网络依赖）。
/// </summary>
public class TmsUploadServiceTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private readonly FakeRuntimeJsonConfigService _config = new();
    private readonly LoopbackHttpServer _server = new();
    private readonly TmsUploadService _service;

    public TmsUploadServiceTests()
    {
        _service = new TmsUploadService(_db.Services, NullLogger<TmsUploadService>.Instance, _config);
    }

    // ── 种子数据 ─────────────────────────────────────────────────────────────

    private async Task SeedPdAsync(int count)
    {
        var timestamp = new DateTime(2026, 12, 14, 12, 0, 0);
        await using var ctx = _db.NewDbContext();
        ctx.MeasurementRecords.AddRange(Enumerable.Range(0, count).Select(i => new MeasurementRecord
        {
            ChannelId = 7, Timestamp = timestamp.AddSeconds(i), Power = -9.5, Wavelength = 1550.1
        }));
        await ctx.SaveChangesAsync();
    }

    private async Task SeedWmAsync(int count)
    {
        var timestamp = new DateTime(2026, 12, 14, 12, 0, 0);
        await using var ctx = _db.NewDbContext();
        ctx.WmMeasurementRecords.AddRange(Enumerable.Range(0, count).Select(i => new WmMeasurementRecord
        {
            ChannelIndex = 1, QueryDeviceId = "PD-001", Timestamp = timestamp.AddSeconds(i),
            WavelengthNm = 1310.5, WmPowerDbm = -8.2, IsValid = true
        }));
        await ctx.SaveChangesAsync();
    }

    private async Task SeedWbaAsync(int count)
    {
        var timestamp = new DateTime(2026, 12, 14, 12, 0, 0);
        await using var ctx = _db.NewDbContext();
        ctx.WbaMeasurementRecords.AddRange(Enumerable.Range(0, count).Select(i => new WbaMeasurementRecord
        {
            DeviceSN = "WBA-001", Timestamp = timestamp.AddSeconds(i),
            Temperature0 = 25.1, Temperature1 = 25.2, Temperature2 = 25.3, Temperature3 = 25.4,
            Voltage0 = 12.0, Voltage1 = 12.1, Voltage2 = 12.2, Voltage3 = 12.3,
            AtmospherePressure = 1013.2
        }));
        await ctx.SaveChangesAsync();
    }

    // ── 上传周期 ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task DisabledConfig_DoesNotUpload()
    {
        await SeedPdAsync(3);
        _config.Tms = new() { IsEnabled = false, Mode = "Simulated" };

        await _service.RunUploadCycleAsync();

        Assert.Empty(_server.Requests);
        Assert.Equal(0, _config.Tms.LastPdSyncedId);
    }

    [Fact]
    public async Task RestMode_WithoutBaseUrl_SkipsCycle()
    {
        await SeedPdAsync(3);
        _config.Tms = new() { IsEnabled = true, Mode = "Rest", BaseUrl = "" };

        await _service.RunUploadCycleAsync();

        Assert.Empty(_server.Requests);
        Assert.Equal(0, _config.Tms.LastPdSyncedId);
        Assert.Contains("未配置 BaseUrl", _service.SyncStatusSummary);
    }

    [Fact]
    public async Task SuccessfulPdUpload_PostsTypedPayload_AndAdvancesCursor()
    {
        await SeedPdAsync(3);
        // 尾部斜杠应被 TrimEnd 处理
        _config.Tms = new() { IsEnabled = true, Mode = "Rest", BaseUrl = _server.BaseUri + "/", ApiKey = "key-123" };

        await _service.RunUploadCycleAsync();
        var request = Assert.Single(await _server.WaitRequestsAsync(1));

        Assert.Equal("POST", request.Method);
        Assert.Equal("/api/measurements/pd", request.Path);
        Assert.Equal("key-123", request.Headers.GetValueOrDefault("X-API-Key"));

        using var doc = JsonDocument.Parse(request.Body);
        var payload = doc.RootElement;
        Assert.Equal(JsonValueKind.Array, payload.ValueKind);
        Assert.Equal(3, payload.GetArrayLength());

        var first = payload[0];
        Assert.Equal(7, first.GetProperty("channelId").GetInt32());
        Assert.Equal(-9.5, first.GetProperty("powerDbm").GetDouble());
        Assert.Equal(1550.1, first.GetProperty("wavelengthNm").GetDouble());
        Assert.False(string.IsNullOrEmpty(first.GetProperty("timestamp").GetString())); // ISO 8601

        // 游标推进：再跑一轮无新请求（不重传）
        Assert.True(_config.Tms.LastPdSyncedId > 0);
        await _service.RunUploadCycleAsync();
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Upload_CapsAt500PerBatch()
    {
        await SeedPdAsync(600);
        _config.Tms = new() { IsEnabled = true, Mode = "Rest", BaseUrl = _server.BaseUri.ToString() };

        await _service.RunUploadCycleAsync();
        var first = Assert.Single(await _server.WaitRequestsAsync(1));

        using var doc = JsonDocument.Parse(first.Body);
        Assert.Equal(500, doc.RootElement.GetArrayLength());

        // 第二轮补传剩余 100 条
        await _service.RunUploadCycleAsync();
        var requests = await _server.WaitRequestsAsync(2);
        Assert.Equal(2, requests.Count);
        using var doc2 = JsonDocument.Parse(requests[1].Body);
        Assert.Equal(100, doc2.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task ServerError_DoesNotAdvanceCursor_RetriesWholeWindow()
    {
        await SeedPdAsync(3);
        _server.ResponseStatus = System.Net.HttpStatusCode.InternalServerError;
        _config.Tms = new() { IsEnabled = true, Mode = "Rest", BaseUrl = _server.BaseUri.ToString() };

        await _service.RunUploadCycleAsync(); // 不应抛出
        await _server.WaitRequestsAsync(1);
        Assert.Equal(0, _config.Tms.LastPdSyncedId); // 游标不推进
        Assert.NotNull(_service.SyncStatus.LastError);
        Assert.Null(_service.SyncStatus.LastSuccessAt);
        Assert.DoesNotContain("无新数据", _service.SyncStatusSummary);

        // 服务恢复后重试整窗（at-least-once）
        _server.ResponseStatus = System.Net.HttpStatusCode.OK;
        await _service.RunUploadCycleAsync();
        var requests = await _server.WaitRequestsAsync(2);
        Assert.Equal(2, requests.Count);
        Assert.True(_config.Tms.LastPdSyncedId > 0);
        Assert.Null(_service.SyncStatus.LastError);
        Assert.NotNull(_service.SyncStatus.LastSuccessAt);
    }

    [Fact]
    public async Task WmAndWba_UploadToTypedEndpoints_WithFullPayload()
    {
        await SeedWmAsync(2);
        await SeedWbaAsync(2);
        _config.Tms = new() { IsEnabled = true, Mode = "Rest", BaseUrl = _server.BaseUri.ToString() };

        await _service.RunUploadCycleAsync();
        var requests = await _server.WaitRequestsAsync(2);
        Assert.Equal(2, requests.Count);

        var wmRequest = requests.Single(r => r.Path == "/api/measurements/wm");
        using (var doc = JsonDocument.Parse(wmRequest.Body))
        {
            var wm = doc.RootElement;
            Assert.Equal(2, wm.GetArrayLength());
            Assert.Equal(1, wm[0].GetProperty("channelIndex").GetInt32());
            Assert.Equal("PD-001", wm[0].GetProperty("queryDeviceId").GetString());
            Assert.Equal(1310.5, wm[0].GetProperty("wavelengthNm").GetDouble());
            Assert.Equal(-8.2, wm[0].GetProperty("wmPowerDbm").GetDouble());
            Assert.True(wm[0].GetProperty("isValid").GetBoolean());
        }

        var wbaRequest = requests.Single(r => r.Path == "/api/measurements/wba");
        using (var doc = JsonDocument.Parse(wbaRequest.Body))
        {
            var wba = doc.RootElement;
            Assert.Equal(2, wba.GetArrayLength());
            Assert.Equal("WBA-001", wba[0].GetProperty("deviceSN").GetString());
            var temps = wba[0].GetProperty("temperatures");
            Assert.Equal(4, temps.GetArrayLength());
            Assert.Equal(25.1, temps[0].GetDouble());
            Assert.Equal(25.4, temps[3].GetDouble());
            Assert.Equal(1013.2, wba[0].GetProperty("atmospherePressure").GetDouble());
        }

        Assert.True(_config.Tms.LastWmSyncedId > 0);
        Assert.True(_config.Tms.LastWbaSyncedId > 0);
    }

    [Fact]
    public async Task SimulatedMode_AdvancesAllCursors_WithoutNetwork()
    {
        await SeedPdAsync(2);
        await SeedWmAsync(2);
        await SeedWbaAsync(2);
        _config.Tms = new() { IsEnabled = true, Mode = "Simulated" };

        await _service.RunUploadCycleAsync();

        // mock：不出网
        Assert.Empty(_server.Requests);
        // 三表游标全部推进（全链路离线可演示）
        Assert.True(_config.Tms.LastPdSyncedId > 0);
        Assert.True(_config.Tms.LastWmSyncedId > 0);
        Assert.True(_config.Tms.LastWbaSyncedId > 0);
        Assert.Contains("Simulated", _service.SyncStatusSummary);
        Assert.Contains("PD 2 / WM 2 / WBA 2", _service.SyncStatusSummary);
    }

    // ── 连通性测试 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task TestConnection_SimulatedMode_ReturnsTrueWithoutNetwork()
    {
        _config.Tms = new() { Mode = "Simulated" }; // 缺省模式即 Simulated

        Assert.True(await _service.TestConnectionAsync());
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task TestConnection_RestMode_HealthOk_ReturnsTrue()
    {
        _config.Tms = new() { Mode = "Rest", BaseUrl = _server.BaseUri.ToString() };

        Assert.True(await _service.TestConnectionAsync());

        var requests = await _server.WaitRequestsAsync(1);
        Assert.Equal("/health", Assert.Single(requests).Path);
    }

    [Fact]
    public async Task TestConnection_RestMode_ServerError_ReturnsFalse()
    {
        _server.ResponseStatus = System.Net.HttpStatusCode.InternalServerError;
        _config.Tms = new() { Mode = "Rest", BaseUrl = _server.BaseUri.ToString() };

        Assert.False(await _service.TestConnectionAsync());
    }

    [Fact]
    public async Task TestConnection_RestMode_NoBaseUrl_ReturnsFalse()
    {
        _config.Tms = new() { Mode = "Rest", BaseUrl = "" };

        Assert.False(await _service.TestConnectionAsync());
    }

    public void Dispose()
    {
        _db.Dispose();
        _server.Dispose();
    }
}
