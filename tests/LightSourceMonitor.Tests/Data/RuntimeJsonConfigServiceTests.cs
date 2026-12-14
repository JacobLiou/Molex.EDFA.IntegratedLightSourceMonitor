using System.IO;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Config;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LightSourceMonitor.Tests.Data;

/// <summary>
/// RuntimeJsonConfigService 读写 BaseDirectory/config 下三个 JSON 文件。
/// 注意：所有用例收敛在同一个测试类（xUnit 类内串行），避免并行访问同一配置目录。
/// </summary>
public class RuntimeJsonConfigServiceTests : IDisposable
{
    private static string ConfigDir => Path.Combine(AppContext.BaseDirectory, "config");
    private static string AcquisitionPath => Path.Combine(ConfigDir, RuntimeJsonConfigService.AcquisitionFileName);
    private static string EmailPath => Path.Combine(ConfigDir, RuntimeJsonConfigService.EmailFileName);
    private static string TmsPath => Path.Combine(ConfigDir, RuntimeJsonConfigService.TmsFileName);

    private readonly RuntimeJsonConfigService _service = new(NullLogger<RuntimeJsonConfigService>.Instance);

    public RuntimeJsonConfigServiceTests()
    {
        Directory.CreateDirectory(ConfigDir);
        foreach (var path in new[] { AcquisitionPath, EmailPath, TmsPath })
        {
            if (File.Exists(path))
                File.Delete(path);
            var tmp = path + ".tmp";
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }

    [Fact]
    public async Task LoadAcquisition_MissingFile_ReturnsDefaults()
    {
        var config = await _service.LoadAcquisitionAsync();

        Assert.Equal(5000, config.SamplingIntervalMs);
        Assert.Equal(20, config.WmSweepEveryN);
        Assert.Equal(1, config.WbaSweepEveryN);
        Assert.Equal(20, config.DbWriteEveryN);
    }

    [Fact]
    public async Task LoadEmail_MissingFile_ReturnsDefaults()
    {
        var config = await _service.LoadEmailAsync();

        Assert.Equal(string.Empty, config.ApiUrl);
        Assert.Equal(string.Empty, config.Recipients);
        Assert.Equal(AlarmLevel.Critical, config.MinAlarmLevel);
    }

    [Fact]
    public async Task LoadTms_MissingFile_ReturnsDefaults()
    {
        var config = await _service.LoadTmsAsync();

        Assert.False(config.IsEnabled);
        Assert.Equal(string.Empty, config.BaseUrl);
        Assert.Equal(300, config.UploadIntervalSec);
    }

    [Fact]
    public async Task SaveThenLoad_Acquisition_RoundTrip()
    {
        var saved = new AcquisitionConfig { SamplingIntervalMs = 1000, WmSweepEveryN = 5, WbaSweepEveryN = 3, DbWriteEveryN = 10 };

        await _service.SaveAcquisitionAsync(saved);
        var loaded = await _service.LoadAcquisitionAsync();

        Assert.Equal(1000, loaded.SamplingIntervalMs);
        Assert.Equal(5, loaded.WmSweepEveryN);
        Assert.Equal(3, loaded.WbaSweepEveryN);
        Assert.Equal(10, loaded.DbWriteEveryN);
    }

    [Fact]
    public async Task SaveThenLoad_Email_RoundTripWithEnumAsString()
    {
        var saved = new EmailConfig { ApiUrl = "http://mail.api/send", Recipients = "a@x.com; b@x.com", MinAlarmLevel = AlarmLevel.Warning };

        await _service.SaveEmailAsync(saved);

        // 枚举按 camelCase 字符串序列化
        var json = await File.ReadAllTextAsync(EmailPath);
        Assert.Contains("\"warning\"", json);
        Assert.Contains("\"minAlarmLevel\"", json); // camelCase 属性名

        var loaded = await _service.LoadEmailAsync();
        Assert.Equal(AlarmLevel.Warning, loaded.MinAlarmLevel);
        Assert.Equal(saved.ApiUrl, loaded.ApiUrl);
        Assert.Equal(saved.Recipients, loaded.Recipients);
    }

    [Fact]
    public async Task SaveThenLoad_Tms_RoundTrip()
    {
        var saved = new TmsConfig { BaseUrl = "http://tms/", ApiKey = "key-123", UploadIntervalSec = 60, IsEnabled = true };

        await _service.SaveTmsAsync(saved);
        var loaded = await _service.LoadTmsAsync();

        Assert.True(loaded.IsEnabled);
        Assert.Equal("http://tms/", loaded.BaseUrl);
        Assert.Equal("key-123", loaded.ApiKey);
        Assert.Equal(60, loaded.UploadIntervalSec);
    }

    [Fact]
    public async Task LoadAcquisition_ToleratesCommentsAndTrailingCommas()
    {
        await File.WriteAllTextAsync(AcquisitionPath,
            """
            // 运行采集配置
            {
                "samplingIntervalMs": 2000, /* 2s */
                "wmSweepEveryN": 10,
                "wbaSweepEveryN": 2,
                "dbWriteEveryN": 4,
            }
            """);

        var config = await _service.LoadAcquisitionAsync();

        Assert.Equal(2000, config.SamplingIntervalMs);
        Assert.Equal(10, config.WmSweepEveryN);
        Assert.Equal(2, config.WbaSweepEveryN);
        Assert.Equal(4, config.DbWriteEveryN);
    }

    [Fact]
    public async Task LoadAcquisition_CorruptedJson_FallsBackToDefaults()
    {
        await File.WriteAllTextAsync(AcquisitionPath, "{ this is not valid json !!!");

        var config = await _service.LoadAcquisitionAsync();

        Assert.Equal(5000, config.SamplingIntervalMs);
    }

    [Fact]
    public async Task SaveAcquisition_LeavesNoTmpFile()
    {
        await _service.SaveAcquisitionAsync(new AcquisitionConfig { SamplingIntervalMs = 1234 });

        Assert.True(File.Exists(AcquisitionPath));
        Assert.False(File.Exists(AcquisitionPath + ".tmp"));
    }

    public void Dispose()
    {
        foreach (var path in new[] { AcquisitionPath, EmailPath, TmsPath })
        {
            if (File.Exists(path))
                File.Delete(path);
            var tmp = path + ".tmp";
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }
}
