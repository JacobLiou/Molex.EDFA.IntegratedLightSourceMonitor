using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LightSourceDeviceTester.Devices.Wm;
using Microsoft.Win32;

namespace LightSourceDeviceTester.Views;

public partial class WmDebugView : UserControl
{
    private readonly WavelengthServiceClient _socketClient = new();
    private readonly UdlWavelengthMeterClient _udlClient = new();
    private readonly ObservableCollection<WmQueryRow> _socketRows = new();
    private readonly ObservableCollection<WmPeakReading> _peakRows = new();
    private bool _socketBusy;

    public WmDebugView()
    {
        InitializeComponent();
        DgSocketResults.ItemsSource = _socketRows;
        DgUdlPeaks.ItemsSource = _peakRows;
        TxtWmConfigPath.Text = Path.Combine(AppContext.BaseDirectory, "config", "UDL_WM.xml");
        TxtUdlEnvironment.Text = GetUdlEnvironmentText();
        SetSocketBusyState(false);
        SetUdlBusyState(false);
        UpdateSocketSummary();
        Log("Socket 是主监控实际波长数据通道；UDL COM 用于 AQ6150 底层扫描验证。两条链路均不控制光源");
    }

    private async void BtnToggleSocket_Click(object sender, RoutedEventArgs e)
    {
        if (_socketClient.IsConnected)
        {
            _socketClient.Disconnect();
            UpdateSocketConnectionState();
            SetSocketBusyState(false);
            Log("Socket 已断开");
            return;
        }

        var host = TxtSocketHost.Text.Trim();
        if (host.Length == 0 || !int.TryParse(TxtSocketPort.Text, out var port) || port is < 1 or > 65535 ||
            !int.TryParse(TxtSocketTimeout.Text, out var timeoutMs) || timeoutMs is < 100 or > 60000)
        {
            MessageBox.Show("请输入有效主机、端口（1-65535）和超时（100-60000ms）。", "WM Socket",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetSocketBusyState(true);
        try
        {
            await _socketClient.ConnectAsync(host, port, timeoutMs);
            Log($"Socket 已连接: {host}:{port}");
        }
        catch (Exception ex)
        {
            Log($"Socket 连接失败: {ex.Message}");
            MessageBox.Show(ex.Message, "WM Socket 连接失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UpdateSocketConnectionState();
            SetSocketBusyState(false);
        }
    }

    private async void BtnSocketQuery_Click(object sender, RoutedEventArgs e)
    {
        if (TryReadSocketQueryInput(out var deviceId, out var channel, out _, out var timeoutMs))
            await RunSocketQueriesAsync(deviceId, channel, 1, timeoutMs, false);
    }

    private async void BtnSocketBatch_Click(object sender, RoutedEventArgs e)
    {
        if (TryReadSocketQueryInput(out var deviceId, out var channel, out var count, out var timeoutMs))
            await RunSocketQueriesAsync(deviceId, channel, count, timeoutMs, true);
    }

    private bool TryReadSocketQueryInput(out string deviceId, out int channel, out int count, out int timeoutMs)
    {
        deviceId = TxtSocketDeviceId.Text.Trim();
        channel = 0;
        count = 1;
        timeoutMs = 0;
        if (!_socketClient.IsConnected)
        {
            MessageBox.Show("请先连接 Socket 波长服务。", "WM Socket", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (deviceId.Length == 0 || deviceId.Any(char.IsWhiteSpace) ||
            !int.TryParse(TxtSocketChannel.Text, out channel) || channel is < 0 or > 1023 ||
            !int.TryParse(TxtSocketCount.Text, out count) || count is < 1 or > 256 ||
            !int.TryParse(TxtSocketTimeout.Text, out timeoutMs) || timeoutMs is < 100 or > 60000)
        {
            MessageBox.Show("设备 ID 不可为空或包含空白；通道为 0-1023，批量数量为 1-256。",
                "WM Socket", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return true;
    }

    private async Task RunSocketQueriesAsync(string deviceId, int startChannel, int count, int timeoutMs, bool clearExisting)
    {
        if (_socketBusy)
            return;

        if (clearExisting)
            _socketRows.Clear();
        SetSocketBusyState(true);
        try
        {
            for (var offset = 0; offset < count; offset++)
            {
                var channel = startChannel + offset;
                var request = WavelengthServiceProtocol.BuildRequest(deviceId, channel).Trim();
                var sw = Stopwatch.StartNew();
                try
                {
                    var result = await _socketClient.QueryAsync(deviceId, channel, timeoutMs);
                    _socketRows.Add(WmQueryRow.Pass(result, sw.ElapsedMilliseconds));
                    Log($"RX Socket CH{channel}: {result.Response} ({sw.ElapsedMilliseconds}ms)");
                }
                catch (Exception ex)
                {
                    _socketRows.Add(WmQueryRow.Fail(channel, request, ex.Message, sw.ElapsedMilliseconds));
                    Log($"ERR Socket CH{channel}: {ex.Message}");
                    UpdateSocketConnectionState();
                    UpdateSocketSummary();
                    break;
                }
                UpdateSocketSummary();
            }
        }
        finally
        {
            UpdateSocketConnectionState();
            SetSocketBusyState(false);
            UpdateSocketSummary();
        }
    }

    private void UpdateSocketConnectionState()
    {
        var connected = _socketClient.IsConnected;
        LedSocket.Fill = connected ? Brushes.LimeGreen : Brushes.Gray;
        TxtSocketState.Text = connected ? $"{TxtSocketHost.Text.Trim()}:{TxtSocketPort.Text.Trim()} 已连接" : "未连接";
        BtnToggleSocket.Content = connected ? "断开连接" : "连接";
    }

    private void UpdateSocketSummary()
    {
        var pass = _socketRows.Count(row => row.VerdictText == "PASS");
        var fail = _socketRows.Count(row => row.VerdictText == "FAIL");
        TxtSocketSummary.Text = $"通过 {pass} / 失败 {fail} / 共 {_socketRows.Count}";
        TxtSocketSummary.Foreground = fail > 0 ? Brushes.Red : Brushes.Green;
    }

    private void SetSocketBusyState(bool busy)
    {
        _socketBusy = busy;
        var connected = _socketClient.IsConnected;
        BtnToggleSocket.IsEnabled = !busy;
        BtnSocketQuery.IsEnabled = !busy && connected;
        BtnSocketBatch.IsEnabled = !busy && connected;
        BtnClearSocket.IsEnabled = !busy;
        TxtSocketHost.IsEnabled = !busy && !connected;
        TxtSocketPort.IsEnabled = !busy && !connected;
    }

    private void BtnClearSocket_Click(object sender, RoutedEventArgs e)
    {
        _socketRows.Clear();
        UpdateSocketSummary();
    }

    private void BtnBrowseWmConfig_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "UDL XML 配置 (*.xml)|*.xml|所有文件 (*.*)|*.*",
            FileName = TxtWmConfigPath.Text
        };
        if (dialog.ShowDialog() == true)
            TxtWmConfigPath.Text = dialog.FileName;
    }

    private async void BtnToggleUdl_Click(object sender, RoutedEventArgs e)
    {
        if (_udlClient.IsInitialized)
        {
            SetUdlBusyState(true);
            try
            {
                await Task.Run(() => _udlClient.Close());
                Log("UDL 引擎已关闭");
            }
            finally
            {
                UpdateUdlConnectionState();
                SetUdlBusyState(false);
            }
            return;
        }

        var path = TxtWmConfigPath.Text.Trim();
        if (path.Length == 0)
        {
            MessageBox.Show("请选择 UDL XML 配置文件。", "WM UDL", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetUdlBusyState(true);
        try
        {
            await Task.Run(() => _udlClient.Open(path));
            Log($"UDL 引擎已打开: {path}");
        }
        catch (Exception ex)
        {
            Log($"UDL 打开失败: {ex.Message}");
            MessageBox.Show(ex.Message, "UDL 打开失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UpdateUdlConnectionState();
            SetUdlBusyState(false);
        }
    }

    private async void BtnUdlSweep_Click(object sender, RoutedEventArgs e)
    {
        if (!_udlClient.IsInitialized)
        {
            MessageBox.Show("请先打开 UDL 引擎。", "WM UDL", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!int.TryParse(TxtUdlChannel.Text, out var channel) || channel < 1 ||
            !int.TryParse(TxtUdlUnit.Text, out var unit) || unit < 0 ||
            !TryDouble(TxtUdlStart.Text, out var start) ||
            !TryDouble(TxtUdlStop.Text, out var stop) || start >= stop ||
            !TryDouble(TxtUdlExcursion.Text, out var excursion) || excursion < 0 ||
            !TryDouble(TxtUdlThreshold.Text, out var threshold) || threshold < 0)
        {
            MessageBox.Show("扫描参数无效：通道从 1 开始，起始波长必须小于结束波长，峰值参数不可为负。",
                "WM UDL", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetUdlBusyState(true);
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await Task.Run(() => _udlClient.ExecuteSweep(channel, unit, start, stop, excursion, threshold));
            _peakRows.Clear();
            foreach (var peak in result.Peaks)
                _peakRows.Add(peak);
            TxtUdlSummary.Text = $"{result.ResultCount} 个峰值 · {sw.ElapsedMilliseconds} ms · {DateTime.Now:HH:mm:ss}";
            Log($"UDL 单扫完成: CH{channel}, {start}-{stop}nm, {result.ResultCount} 个峰值, {sw.ElapsedMilliseconds}ms");
        }
        catch (Exception ex)
        {
            TxtUdlSummary.Text = "扫描失败";
            Log($"UDL 单扫失败: {ex.Message}");
            MessageBox.Show(ex.Message, "UDL 单扫失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UpdateUdlConnectionState();
            SetUdlBusyState(false);
        }
    }

    private void UpdateUdlConnectionState()
    {
        var connected = _udlClient.IsInitialized;
        LedUdl.Fill = connected ? Brushes.LimeGreen : Brushes.Gray;
        TxtUdlState.Text = connected ? "引擎已打开" : "未连接";
        BtnToggleUdl.Content = connected ? "关闭引擎" : "打开引擎";
    }

    private void SetUdlBusyState(bool busy)
    {
        var connected = _udlClient.IsInitialized;
        BtnToggleUdl.IsEnabled = !busy;
        BtnUdlSweep.IsEnabled = !busy && connected;
        BtnClearUdl.IsEnabled = !busy;
        BtnBrowseWmConfig.IsEnabled = !busy && !connected;
        TxtWmConfigPath.IsEnabled = !busy && !connected;
    }

    private void BtnClearUdl_Click(object sender, RoutedEventArgs e)
    {
        _peakRows.Clear();
        TxtUdlSummary.Text = "";
    }

    private static string GetUdlEnvironmentText()
    {
        var registered = false;
        try { registered = Type.GetTypeFromProgID("UDL2_Server.UDL2_Engine") is not null; }
        catch { }
        return $"UDL2_Engine: {(registered ? "已注册" : "未注册")}；要求 32 位 UDL 安装包（通常位于 C:\\Public-T\\Software\\UDL），UDL2_Server.dll 不随本工具分发";
    }

    private static bool TryDouble(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private void Log(string message) => TxtWmLog.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}\r\n");

    private void TxtWmLog_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtWmLog.CaretIndex = TxtWmLog.Text.Length;
        TxtWmLog.ScrollToEnd();
    }

    public void Dispose()
    {
        _socketClient.Dispose();
        _udlClient.Dispose();
    }
}

internal sealed class WmQueryRow
{
    public required int ChannelIndex { get; init; }
    public required string Request { get; init; }
    public required string RawResponse { get; init; }
    public required string WavelengthText { get; init; }
    public required string PowerText { get; init; }
    public required string ElapsedText { get; init; }
    public required string VerdictText { get; init; }
    public required Brush VerdictBrush { get; init; }

    public static WmQueryRow Pass(WavelengthServiceResult result, long elapsedMs) => new()
    {
        ChannelIndex = result.ChannelIndex,
        Request = result.Request,
        RawResponse = result.Response,
        WavelengthText = result.WavelengthNm.ToString("F5", CultureInfo.InvariantCulture),
        PowerText = result.PowerDbm.ToString("F3", CultureInfo.InvariantCulture),
        ElapsedText = $"{elapsedMs} ms",
        VerdictText = "PASS",
        VerdictBrush = Brushes.Green
    };

    public static WmQueryRow Fail(int channelIndex, string request, string error, long elapsedMs) => new()
    {
        ChannelIndex = channelIndex,
        Request = request,
        RawResponse = error,
        WavelengthText = "—",
        PowerText = "—",
        ElapsedText = $"{elapsedMs} ms",
        VerdictText = "FAIL",
        VerdictBrush = Brushes.Red
    };
}
