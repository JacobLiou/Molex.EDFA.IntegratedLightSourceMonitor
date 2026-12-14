using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LightSourceMonitor.Tests.TestHelpers;

/// <summary>
/// 本地回环极简 HTTP 服务器（TcpListener, 127.0.0.1:0 随机端口）：
/// 捕获收到的请求（方法/路径/头/体，支持 Content-Length 与 Transfer-Encoding: chunked），
/// 按预设状态码回包。用于 TmsUploadService / EmailService 测试。
/// </summary>
public sealed class LoopbackHttpServer : IDisposable
{
    public sealed record CapturedRequest(string Method, string Path, Dictionary<string, string> Headers, string Body);

    private const int HeaderEndMarker1 = 13, HeaderEndMarker2 = 10;

    private readonly TcpListener _listener;
    private readonly List<CapturedRequest> _requests = new();
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;

    public IReadOnlyList<CapturedRequest> Requests
    {
        get { lock (_lock) return _requests.ToList(); }
    }

    public HttpStatusCode ResponseStatus { get; set; } = HttpStatusCode.OK;
    public string ResponseBody { get; set; } = "{}";
    public Uri BaseUri { get; }

    public LoopbackHttpServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        BaseUri = new Uri($"http://127.0.0.1:{port}/");
        _cts = new CancellationTokenSource();
        _ = AcceptLoopAsync(_cts.Token);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }

            _ = Task.Run(() => HandleAsync(client, ct), ct);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using var clientScope = client;
        client.ReceiveTimeout = 5000;
        client.SendTimeout = 5000;

        var stream = client.GetStream();
        var received = new List<byte>();
        var buf = new byte[8192];

        int headerEnd = -1;
        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        string method = "", path = "/";
        int contentLength = -1;
        bool chunked = false;

        // 循环读入直到完整请求可用（头 + 按 Content-Length / chunked 计算的完整 body）
        while (true)
        {
            headerEnd = FindHeaderEnd(received);
            if (headerEnd >= 0)
            {
                ParseHead(received, headerEnd, ref method, ref path, ref headers, ref contentLength, ref chunked);
            }

            if (headerEnd >= 0)
            {
                var bodyStart = headerEnd + 4;
                var bodyBytes = received.Count - bodyStart;

                if (!chunked && contentLength >= 0 && bodyBytes >= contentLength)
                    break; // Content-Length 完整

                if (chunked && TryDecodeChunks(received, bodyStart, out _))
                    break; // chunked 完整（读到终止块）

                if (!chunked && contentLength < 0)
                    break; // 无 body 声明（如 GET）：头结束即完整
            }

            if (received.Count > 8 * 1024 * 1024)
                return; // 超限防御

            var n = await stream.ReadAsync(buf, 0, buf.Length, ct);
            if (n <= 0)
                return;
            for (var i = 0; i < n; i++)
                received.Add(buf[i]);
        }

        var bodyStartIndex = headerEnd + 4;
        var bodyText = chunked
            ? (TryDecodeChunks(received, bodyStartIndex, out var chunkBody) ? Encoding.UTF8.GetString(chunkBody) : "")
            : Encoding.UTF8.GetString(received.Skip(bodyStartIndex).Take(Math.Max(0, contentLength)).ToArray());

        lock (_lock)
        {
            _requests.Add(new CapturedRequest(method, path, headers, bodyText));
        }

        var status = (int)ResponseStatus;
        var respBody = Encoding.UTF8.GetBytes(ResponseBody);
        var response = $"HTTP/1.1 {status} {ResponseStatus}\r\nContent-Type: application/json\r\nContent-Length: {respBody.Length}\r\nConnection: close\r\n\r\n";
        var respBytes = Encoding.UTF8.GetBytes(response).Concat(respBody).ToArray();
        await stream.WriteAsync(respBytes, 0, respBytes.Length, ct);
        await stream.FlushAsync(ct);
    }

    private static int FindHeaderEnd(List<byte> bytes)
    {
        for (var i = 0; i + 3 < bytes.Count; i++)
        {
            if (bytes[i] == HeaderEndMarker1 && bytes[i + 1] == HeaderEndMarker2 &&
                bytes[i + 2] == HeaderEndMarker1 && bytes[i + 3] == HeaderEndMarker2)
                return i;
        }
        return -1;
    }

    private static void ParseHead(List<byte> received, int headerEnd,
        ref string method, ref string path, ref Dictionary<string, string> headers,
        ref int contentLength, ref bool chunked)
    {
        var headText = Encoding.UTF8.GetString(received.Take(headerEnd).ToArray());
        var lines = headText.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
            return;

        var requestLine = lines[0].Split(' ');
        method = requestLine[0];
        if (requestLine.Length > 1)
            path = requestLine[1];

        foreach (var line in lines.Skip(1))
        {
            var idx = line.IndexOf(':');
            if (idx > 0)
                headers[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }

        if (headers.TryGetValue("Content-Length", out var lenText) && int.TryParse(lenText, out var len))
            contentLength = len;
        if (headers.TryGetValue("Transfer-Encoding", out var te) &&
            te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
            chunked = true;
    }

    /// <summary>解码 chunked body；未完整（缺终止块）返回 false。</summary>
    private static bool TryDecodeChunks(List<byte> received, int start, out byte[] body)
    {
        var result = new List<byte>();
        var pos = start;

        while (true)
        {
            var sizeLine = ReadLine(received, ref pos);
            if (sizeLine == null)
            {
                body = Array.Empty<byte>();
                return false;
            }

            var sizeToken = sizeLine.Split(';')[0].Trim();
            if (!int.TryParse(sizeToken, System.Globalization.NumberStyles.HexNumber, null, out var size))
            {
                body = Array.Empty<byte>();
                return false; // 非法块头
            }

            if (size == 0)
            {
                body = result.ToArray();
                return true; // 终止块
            }

            if (pos + size + 2 > received.Count)
            {
                body = Array.Empty<byte>();
                return false; // 块数据未读全
            }

            result.AddRange(received.GetRange(pos, size));
            pos += size + 2; // 数据 + 尾部 CRLF
        }
    }

    private static string? ReadLine(List<byte> bytes, ref int pos)
    {
        var sb = new StringBuilder();
        var i = pos;
        while (i < bytes.Count)
        {
            if (bytes[i] == 13 && i + 1 < bytes.Count && bytes[i + 1] == 10)
            {
                pos = i + 2;
                return sb.ToString();
            }
            sb.Append((char)bytes[i]);
            i++;
        }
        return null; // 未遇到行结束
    }

    /// <summary>等待捕获到至少 n 个请求（HttpClient 异步发出后立即查询可能尚未到达）。</summary>
    public async Task<IReadOnlyList<CapturedRequest>> WaitRequestsAsync(int count, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < deadline)
        {
            if (Requests.Count >= count)
                return Requests;
            await Task.Delay(20);
        }
        return Requests;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _listener.Stop();
    }
}
