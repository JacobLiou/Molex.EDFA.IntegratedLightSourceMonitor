using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LightSourceDeviceTester.Devices.Pd;
using LightSourceDeviceTester.Devices.Wm;

namespace LightSourceDeviceTester;

internal static class SelfTest
{
    public static IReadOnlyList<string> Run()
    {
        var failures = new List<string>();

        if (Environment.Is64BitProcess)
            failures.Add("进程必须以 x86 运行");
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "libusbK.dll")))
            failures.Add("输出目录缺少 libusbK.dll");
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "config", "UDL_WM.xml")))
            failures.Add("输出目录缺少 config/UDL_WM.xml");

        if (WbaCommands.All.Count != 10)
            failures.Add($"WBA 指令数量应为 10，实际 {WbaCommands.All.Count}");
        foreach (var command in WbaCommands.All)
        {
            if (!WbaProtocol.VerifyRequestChecksum(command.RequestHex))
                failures.Add($"WBA 指令校验失败: {command.Name}");
        }

        if (Math.Abs(PdProtocol.RawToDbm(-1234) - -12.34) > 0.000001)
            failures.Add("PD raw → dBm 换算失败");
        if (!PdProtocol.TryParsePdCount("Vendor\r\nPD Count: 32\r\n", out var pdCount) || pdCount != 32)
            failures.Add("PD MFG 通道数解析失败");
        var powers = PdProtocol.ParsePowers(new byte[] { 0x2E, 0xFB, 0x30, 0x00 });
        if (powers.Count != 2 || powers[0].Raw != -1234 || powers[1].Raw != 48 ||
            Math.Abs(powers[0].PowerDbm - -12.34) > 0.000001)
            failures.Add("PD 功率快照解析失败");

        if (WavelengthServiceProtocol.BuildRequest("PD-001", 3) != "QUERY PD-001 3\n")
            failures.Add("WM QUERY 请求格式失败");
        if (!WavelengthServiceProtocol.TryParseResponse(
                "wavelength=1550.12345 power=-9.876", out var wavelength, out var power) ||
            Math.Abs(wavelength - 1550.12345) > 0.000001 || Math.Abs(power - -9.876) > 0.000001)
            failures.Add("WM QUERY 响应解析失败");
        if (WavelengthServiceProtocol.TryParseResponse("invalid response", out _, out _))
            failures.Add("WM 无效响应不应通过解析");

        try
        {
            Task.Run(async () =>
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                try
                {
                    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                    var server = Task.Run(async () =>
                    {
                        using var serverClient = await listener.AcceptTcpClientAsync();
                        await using var stream = serverClient.GetStream();
                        var buffer = new byte[256];
                        var read = await stream.ReadAsync(buffer);
                        var request = Encoding.UTF8.GetString(buffer, 0, read);
                        if (request != "QUERY PD-001 2\n")
                            throw new InvalidDataException($"回环服务收到错误请求: {request}");
                        var response = Encoding.UTF8.GetBytes("wavelength=1310.5 power=-8.25\n");
                        await stream.WriteAsync(response);
                    });

                    using var client = new WavelengthServiceClient();
                    await client.ConnectAsync("127.0.0.1", port, 2000);
                    var result = await client.QueryAsync("PD-001", 2, 2000);
                    await server;
                    if (Math.Abs(result.WavelengthNm - 1310.5) > 0.000001 ||
                        Math.Abs(result.PowerDbm - -8.25) > 0.000001)
                        throw new InvalidDataException("回环 QUERY 结果数值不符");
                }
                finally
                {
                    listener.Stop();
                }
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            failures.Add($"WM Socket 回环收发失败: {ex.Message}");
        }

        try
        {
            using var udl = new UdlWavelengthMeterClient();
            try
            {
                udl.Open(Path.Combine(AppContext.BaseDirectory, "missing-udl-config.xml"));
                failures.Add("UDL 缺失配置应返回错误");
            }
            catch (FileNotFoundException)
            {
            }
        }
        catch (Exception ex)
        {
            failures.Add($"UDL STA 调用/异常回传失败: {ex.Message}");
        }

        try
        {
            var window = new MainWindow();
            if (window.DeviceTabs.Items.Count != 3)
                failures.Add($"设备 Tab 应为 3 个，实际 {window.DeviceTabs.Items.Count}");
            var headers = window.DeviceTabs.Items.Cast<System.Windows.Controls.TabItem>()
                .Select(tab => tab.Header?.ToString() ?? "")
                .ToArray();
            if (!headers.Any(header => header.Contains("WBA", StringComparison.Ordinal)) ||
                !headers.Any(header => header.Contains("PD", StringComparison.Ordinal)) ||
                !headers.Any(header => header.Contains("WM", StringComparison.Ordinal)))
                failures.Add("WBA / PD / WM Tab 标题不完整");
            if (window.WmView.WmModeTabs.Items.Count != 2)
                failures.Add("WM 应包含 Socket 与 UDL COM 两种调试模式");
            window.WbaView.Dispose();
            window.PdView.Dispose();
            window.WmView.Dispose();
        }
        catch (Exception ex)
        {
            failures.Add($"三 Tab 初始化失败: {ex}");
        }

        return failures;
    }
}
