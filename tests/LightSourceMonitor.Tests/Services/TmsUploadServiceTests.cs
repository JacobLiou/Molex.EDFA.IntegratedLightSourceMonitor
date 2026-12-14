using System.Text.Json;
using LightSourceMonitor.Tests.TestHelpers;
using LightSourceMonitor.Services.Tms;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using MeasurementRecord = LightSourceMonitor.Models.MeasurementRecord;

namespace LightSourceMonitor.Tests.Services;

/// <summary>TMS 上传服务（本地回环 HTTP 假服务器，无真实网络依赖）。</summary>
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

    private async Task<int> SeedPendingAsync(int count)
    {
        var timestamp = new DateTime(2026, 12, 14, 12, 0, 0);
        await using var ctx = _db.NewDbContext();
        ctx.MeasurementRecords.AddRange(Enumerable.Range(0, count).Select(i => new MeasurementRecord
        {
            ChannelId = 7, Timestamp = timestamp.AddSeconds(i), Power = -9.5, Wavelength = 1550.1
        }));
        await ctx.SaveChangesAsync();
        return count;
    }

    private async Task<int> CountSyncedAsync()
    {
        await using var ctx = _db.NewDbContext();
        return await ctx.MeasurementRecords.AsNoTracking().CountAsync(r => r.IsSyncedToTms);
    }

    [Fact]
    public async Task DisabledConfig_DoesNotUpload()
    {
        await SeedPendingAsync(3);
        _config.Tms = new() { IsEnabled = false, BaseUrl = _server.BaseUri.ToString() };

        await _service.UploadPendingRecordsAsync();

        Assert.Empty(_server.Requests);
        Assert.Equal(0, await CountSyncedAsync());
    }

    [Fact]
    public async Task MissingBaseUrl_DoesNotUpload()
    {
        await SeedPendingAsync(3);
        _config.Tms = new() { IsEnabled = true, BaseUrl = "" };

        await _service.UploadPendingRecordsAsync();

        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task SuccessfulUpload_MarksRecordsSynced_AndSendsExpectedPayload()
    {
        await SeedPendingAsync(3);
        // 尾部斜杠应被 TrimEnd 处理
        _config.Tms = new() { IsEnabled = true, BaseUrl = _server.BaseUri + "/", ApiKey = "key-123" };

        await _service.UploadPendingRecordsAsync();
        var requests = await _server.WaitRequestsAsync(1);
        var request = Assert.Single(requests);

        Assert.Equal("POST", request.Method);
        Assert.Equal("/measurements", request.Path);
        Assert.Equal("key-123", request.Headers.GetValueOrDefault("X-API-Key"));

        using var doc = JsonDocument.Parse(request.Body);
        var payload = doc.RootElement;
        Assert.Equal(JsonValueKind.Array, payload.ValueKind);
        Assert.Equal(3, payload.GetArrayLength());

        var first = payload[0];
        Assert.Equal(7, first.GetProperty("channelId").GetInt32());
        Assert.Equal(-9.5, first.GetProperty("power").GetDouble());
        Assert.Equal(1550.1, first.GetProperty("wavelength").GetDouble());
        var timestamp = first.GetProperty("timestamp").GetString();
        Assert.False(string.IsNullOrEmpty(timestamp)); // ISO 8601 "o" 格式

        Assert.Equal(3, await CountSyncedAsync());
    }

    [Fact]
    public async Task Upload_CapsAt500RecordsPerBatch()
    {
        await SeedPendingAsync(600);
        _config.Tms = new() { IsEnabled = true, BaseUrl = _server.BaseUri.ToString() };

        await _service.UploadPendingRecordsAsync();
        var requests = await _server.WaitRequestsAsync(1);
        var request = Assert.Single(requests);

        using var doc = JsonDocument.Parse(request.Body);
        Assert.Equal(500, doc.RootElement.GetArrayLength());

        Assert.Equal(500, await CountSyncedAsync());
    }

    [Fact]
    public async Task ServerError_DoesNotMarkSynced()
    {
        await SeedPendingAsync(3);
        _server.ResponseStatus = System.Net.HttpStatusCode.InternalServerError;
        _config.Tms = new() { IsEnabled = true, BaseUrl = _server.BaseUri.ToString() };

        await _service.UploadPendingRecordsAsync(); // 不应抛出

        await _server.WaitRequestsAsync(1);
        Assert.Equal(0, await CountSyncedAsync());
    }

    [Fact]
    public async Task NoPendingRecords_NoRequest()
    {
        _config.Tms = new() { IsEnabled = true, BaseUrl = _server.BaseUri.ToString() };

        await _service.UploadPendingRecordsAsync();

        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task TestConnection_HealthOk_ReturnsTrue()
    {
        _config.Tms = new() { BaseUrl = _server.BaseUri.ToString() };

        Assert.True(await _service.TestConnectionAsync());

        var requests = await _server.WaitRequestsAsync(1);
        Assert.Equal("/health", Assert.Single(requests).Path);
    }

    [Fact]
    public async Task TestConnection_ServerError_ReturnsFalse()
    {
        _server.ResponseStatus = System.Net.HttpStatusCode.InternalServerError;
        _config.Tms = new() { BaseUrl = _server.BaseUri.ToString() };

        Assert.False(await _service.TestConnectionAsync());
    }

    [Fact]
    public async Task TestConnection_NoBaseUrl_ReturnsFalse()
    {
        _config.Tms = new() { BaseUrl = "" };

        Assert.False(await _service.TestConnectionAsync());
    }

    public void Dispose()
    {
        _db.Dispose();
        _server.Dispose();
    }
}
