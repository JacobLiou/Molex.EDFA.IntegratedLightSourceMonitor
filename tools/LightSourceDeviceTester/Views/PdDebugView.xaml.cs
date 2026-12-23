using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LightSourceDeviceTester.Devices.Pd;

namespace LightSourceDeviceTester.Views;

public partial class PdDebugView : UserControl
{
    private readonly PdUsbClient _client = new();
    private readonly ObservableCollection<PdPowerReading> _rows = new();
    private bool _busy;

    public PdDebugView()
    {
        InitializeComponent();
        DgPowers.ItemsSource = _rows;
        SetBusyState(false);
        Log("PD 协议: Vendor IN 0xC4 / Request 0xFF；MFG=0xFF01，功率快照=0xFF0A，raw Int16 LE ÷100 → dBm");
    }

    private async void View_Loaded(object sender, RoutedEventArgs e) => await RefreshDevicesAsync(false);

    private async void BtnRefreshPd_Click(object sender, RoutedEventArgs e) => await RefreshDevicesAsync(true);

    private async Task RefreshDevicesAsync(bool showErrors)
    {
        if (_busy || _client.IsOpen)
            return;

        SetBusyState(true);
        try
        {
            var devices = await Task.Run(PdUsbClient.EnumerateDevices);
            CboPdDevices.ItemsSource = devices;
            CboPdDevices.SelectedIndex = devices.Count > 0 ? 0 : -1;
            TxtPdState.Text = devices.Count > 0 ? $"发现 {devices.Count} 台 PD" : "未发现 PD 设备";
            LedPd.Fill = devices.Count > 0 ? Brushes.DodgerBlue : Brushes.Gray;
            Log($"USB 枚举完成: {devices.Count} 台 PD（VID=05A6, PID=49A5）");
        }
        catch (Exception ex)
        {
            TxtPdState.Text = "USB 枚举失败";
            LedPd.Fill = Brushes.Red;
            Log($"USB 枚举失败: {ex.Message}");
            if (showErrors)
                MessageBox.Show($"PD USB 枚举失败: {ex.Message}\n请确认以 x86 运行且输出目录包含 libusbK.dll。",
                    "PD 调试", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private async void BtnTogglePd_Click(object sender, RoutedEventArgs e)
    {
        if (_client.IsOpen)
        {
            _client.Close();
            LedPd.Fill = Brushes.Gray;
            TxtPdState.Text = "未连接";
            BtnTogglePd.Content = "打开设备";
            SetBusyState(false);
            Log("PD 设备已关闭");
            return;
        }

        if (CboPdDevices.SelectedItem is not PdUsbIdentity device)
        {
            MessageBox.Show("请先枚举并选择 PD 设备。", "PD 调试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetBusyState(true);
        try
        {
            var mfg = await Task.Run(() =>
            {
                _client.Open(device.InstanceId);
                return _client.ReadMfgInformation();
            });
            TxtMfg.Text = mfg.Text;
            BtnTogglePd.Content = "关闭设备";
            LedPd.Fill = Brushes.LimeGreen;
            TxtPdState.Text = $"{_client.UsbSerialNumber} · {mfg.ChannelCount} CH";
            Log($"PD 已打开: {_client.InstanceId}");
            Log($"MFG 读取成功: {mfg.TransferredBytes} 字节，PD Count={mfg.ChannelCount}");
            if (!string.IsNullOrWhiteSpace(_client.LastWarning))
                Log(_client.LastWarning);
        }
        catch (Exception ex)
        {
            _client.Close();
            LedPd.Fill = Brushes.Red;
            TxtPdState.Text = "打开/初始化失败";
            Log($"PD 打开或 MFG 初始化失败: {ex.Message}");
            MessageBox.Show(ex.Message, "PD 打开失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private async void BtnReadMfg_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureOpen())
            return;

        SetBusyState(true);
        try
        {
            var mfg = await Task.Run(() => _client.ReadMfgInformation());
            TxtMfg.Text = mfg.Text;
            TxtPdState.Text = $"{_client.UsbSerialNumber} · {mfg.ChannelCount} CH";
            Log($"MFG 读取成功: {mfg.TransferredBytes} 字节，PD Count={mfg.ChannelCount}");
        }
        catch (Exception ex)
        {
            Log($"MFG 读取失败: {ex.Message}");
            MessageBox.Show(ex.Message, "MFG 读取失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private async void BtnReadPowers_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureOpen())
            return;

        SetBusyState(true);
        var sw = Stopwatch.StartNew();
        try
        {
            var readings = await Task.Run(() => _client.ReadPowers());
            _rows.Clear();
            foreach (var reading in readings)
                _rows.Add(reading);
            TxtPdSummary.Text = $"{readings.Count} 通道 · {sw.ElapsedMilliseconds} ms · {DateTime.Now:HH:mm:ss}";
            Log($"功率快照读取成功: {readings.Count} 通道，{sw.ElapsedMilliseconds}ms");
        }
        catch (Exception ex)
        {
            TxtPdSummary.Text = "读取失败";
            Log($"功率快照读取失败: {ex.Message}");
            MessageBox.Show(ex.Message, "PD 功率读取失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private bool EnsureOpen()
    {
        if (_client.IsOpen)
            return true;
        MessageBox.Show("请先打开 PD 设备。", "PD 调试", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnClearPd_Click(object sender, RoutedEventArgs e)
    {
        _rows.Clear();
        TxtMfg.Clear();
        TxtPdSummary.Text = "";
    }

    private void SetBusyState(bool busy)
    {
        _busy = busy;
        BtnRefreshPd.IsEnabled = !busy && !_client.IsOpen;
        BtnTogglePd.IsEnabled = !busy;
        BtnReadMfg.IsEnabled = !busy && _client.IsOpen;
        BtnReadPowers.IsEnabled = !busy && _client.IsOpen;
        BtnClearPd.IsEnabled = !busy;
        CboPdDevices.IsEnabled = !busy && !_client.IsOpen;
    }

    private void Log(string message) => TxtPdLog.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}\r\n");

    private void TxtPdLog_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtPdLog.CaretIndex = TxtPdLog.Text.Length;
        TxtPdLog.ScrollToEnd();
    }

    public void Dispose() => _client.Dispose();
}
