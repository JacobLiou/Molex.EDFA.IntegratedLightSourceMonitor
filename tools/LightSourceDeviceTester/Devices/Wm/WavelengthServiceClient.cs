using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace LightSourceDeviceTester.Devices.Wm;

internal static class WavelengthServiceProtocol
{
    public static string BuildRequest(string deviceId, int channelIndex) => $"QUERY {deviceId} {channelIndex}\n";

    public static bool TryParseResponse(string response, out double wavelength, out double power)
    {
        wavelength = 0;
        power = 0;
        if (string.IsNullOrWhiteSpace(response))
            return false;

        foreach (var part in response.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith("wavelength=", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(part.AsSpan(11), NumberStyles.Float, CultureInfo.InvariantCulture, out var wl))
                wavelength = wl;
            else if (part.StartsWith("power=", StringComparison.OrdinalIgnoreCase) &&
                     double.TryParse(part.AsSpan(6), NumberStyles.Float, CultureInfo.InvariantCulture, out var pw))
                power = pw;
        }

        return wavelength > 0;
    }
}

internal sealed record WavelengthServiceResult(
    int ChannelIndex,
    string Request,
    string Response,
    double WavelengthNm,
    double PowerDbm);

internal sealed class WavelengthServiceClient : IDisposable
{
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private TcpClient? _tcpClient;
    private NetworkStream? _stream;
    private bool _disposed;

    public bool IsConnected => _stream is not null && _tcpClient?.Connected == true;

    public async Task ConnectAsync(string host, int port, int timeoutMs)
    {
        Disconnect();
        var client = new TcpClient();
        try
        {
            using var timeout = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(host, port, timeout.Token);
            _tcpClient = client;
            _stream = client.GetStream();
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task<WavelengthServiceResult> QueryAsync(string deviceId, int channelIndex, int timeoutMs)
    {
        await _ioLock.WaitAsync();
        try
        {
            if (_stream is null)
                throw new InvalidOperationException("波长服务未连接");

            var request = WavelengthServiceProtocol.BuildRequest(deviceId, channelIndex);
            var requestBytes = Encoding.UTF8.GetBytes(request);
            using var timeout = new CancellationTokenSource(timeoutMs);
            await _stream.WriteAsync(requestBytes, timeout.Token);
            await _stream.FlushAsync(timeout.Token);

            var buffer = new byte[1024];
            var bytesRead = await _stream.ReadAsync(buffer, timeout.Token);
            if (bytesRead <= 0)
                throw new IOException("波长服务关闭了连接");

            var response = Encoding.UTF8.GetString(buffer, 0, bytesRead).Trim();
            if (!WavelengthServiceProtocol.TryParseResponse(response, out var wavelength, out var power))
                throw new InvalidDataException($"响应解析失败: {response}");

            return new WavelengthServiceResult(channelIndex, request.Trim(), response, wavelength, power);
        }
        catch
        {
            Disconnect();
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public void Disconnect()
    {
        _stream?.Dispose();
        _stream = null;
        _tcpClient?.Dispose();
        _tcpClient = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        Disconnect();
        _ioLock.Dispose();
        _disposed = true;
    }
}
