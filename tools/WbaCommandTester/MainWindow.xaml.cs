using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Ports;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WbaCommandTester;

public partial class MainWindow : Window
{
    private readonly WbaSerialClient _client = new();
    private readonly ObservableCollection<CommandRowViewModel> _rows = new();
    private bool _busy;

    private sealed record CommandExecution(string? ResponseHex, string? Error, long ElapsedMs);

    public MainWindow()
    {
        InitializeComponent();
        InitPortSettings();

        foreach (var command in WbaCommands.All)
            _rows.Add(new CommandRowViewModel(command));
        DgCommands.ItemsSource = _rows;

        Log($"共加载 {WbaCommands.All.Count} 条指令（温度×4 电压×4 气压×1 模块信息×1）");
        Log("协议依据 knowledge/domain/WBA指令.txt；帧格式: DD 01 b2..b7 ck DD 02（11 字节，ck = XOR(b2..b7)）");
    }

    private void InitPortSettings()
    {
        CboBaud.ItemsSource = new[] { "4800", "9600", "19200", "38400", "57600", "115200", "230400" };
        CboBaud.Text = "115200";   // WBA 协议默认

        CboDataBits.ItemsSource = new[] { "7", "8" };
        CboDataBits.SelectedItem = "8";

        CboParity.ItemsSource = new object[] { Parity.None, Parity.Even, Parity.Odd, Parity.Mark, Parity.Space };
        CboParity.SelectedItem = Parity.None;

        CboStopBits.ItemsSource = new object[] { StopBits.One, StopBits.Two };
        CboStopBits.SelectedItem = StopBits.One;

        RefreshPorts();
    }

    private void RefreshPorts()
    {
        CboPort.ItemsSource = SerialPort.GetPortNames()
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (CboPort.Items.Count > 0 && CboPort.SelectedItem is null)
            CboPort.SelectedIndex = 0;
    }

    #region 串口开关

    private void BtnRefreshPorts_Click(object sender, RoutedEventArgs e) => RefreshPorts();

    private void BtnTogglePort_Click(object sender, RoutedEventArgs e)
    {
        if (_client.IsOpen)
        {
            _client.Close();
            BtnTogglePort.Content = "打开串口";
            LedPort.Fill = Brushes.Gray;
            TxtPortState.Text = "未连接";
            Log("串口已关闭");
            return;
        }

        var portName = CboPort.SelectedItem as string ?? CboPort.Text;
        if (string.IsNullOrWhiteSpace(portName))
        {
            MessageBox.Show("请先选择串口号（可点「刷新」重新枚举）。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(CboBaud.Text, out var baud) || baud <= 0)
        {
            MessageBox.Show("波特率无效。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dataBits = int.Parse((string)CboDataBits.SelectedItem!);
        var parity = (Parity)CboParity.SelectedItem!;
        var stopBits = (StopBits)CboStopBits.SelectedItem!;

        try
        {
            _client.Open(portName, baud, dataBits, parity, stopBits);
            BtnTogglePort.Content = "关闭串口";
            LedPort.Fill = Brushes.LimeGreen;
            TxtPortState.Text = $"{portName} 已连接";
            Log($"串口已打开: {portName} @ {baud}, {dataBits}{ParityShort(parity)}{StopBitsShort(stopBits)}");
        }
        catch (UnauthorizedAccessException)
        {
            MessageBox.Show($"串口 {portName} 被占用。\n请确认主程序 LightSourceMonitor 是否正在运行（单实例保护会独占串口）。",
                "打开失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Log($"打开串口失败: {portName} 被占用");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打开串口失败: {ex.Message}", "打开失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Log($"打开串口失败: {ex.Message}");
        }
    }

    private static string ParityShort(Parity parity) => parity switch
    {
        Parity.None => "N", Parity.Even => "E", Parity.Odd => "O",
        Parity.Mark => "M", _ => "S"
    };

    private static string StopBitsShort(StopBits bits) => bits == StopBits.One ? "1" : "2";

    #endregion

    #region 指令执行

    private async void BtnExecuteRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CommandRowViewModel row })
            await ExecuteRowAsync(row);
    }

    private async void BtnRunAll_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        if (!_client.IsOpen)
        {
            MessageBox.Show("请先打开串口。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _busy = true;
        SetBusyState(true);
        foreach (var row in _rows)
            row.Reset();

        try
        {
            foreach (var row in _rows)
            {
                row.MarkRunning();
                Log($"TX [{row.Name}] {row.RequestHex}");
                var exec = await Task.Run(() => ExecuteRowCore(row));
                ApplyResult(row, exec);
            }

            var pass = _rows.Count(r => r.VerdictText == "PASS");
            Log(pass == _rows.Count
                ? $"全部验证完成: {pass}/{_rows.Count} PASS"
                : $"全部验证完成: {pass}/{_rows.Count} PASS，存在失败项，详见表格");
        }
        finally
        {
            _busy = false;
            SetBusyState(false);
            UpdateSummary();
        }
    }

    private async Task ExecuteRowAsync(CommandRowViewModel row)
    {
        if (_busy)
            return;

        if (!_client.IsOpen)
        {
            MessageBox.Show("请先打开串口。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _busy = true;
        SetBusyState(true);
        row.MarkRunning();
        Log($"TX [{row.Name}] {row.RequestHex}");

        try
        {
            var exec = await Task.Run(() => ExecuteRowCore(row));
            ApplyResult(row, exec);
        }
        finally
        {
            _busy = false;
            SetBusyState(false);
            UpdateSummary();
        }
    }

    /// <summary>后台线程执行：串口 IO + 计时，返回结果对象（不在后台线程触碰 UI 绑定属性）。</summary>
    private CommandExecution ExecuteRowCore(CommandRowViewModel row)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var response = _client.SendHex(row.Command.RequestHex, row.Command.ResponseDelayMs);
            return new CommandExecution(response, null, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            return new CommandExecution(null, ex.Message, sw.ElapsedMilliseconds);
        }
    }

    /// <summary>UI 线程：解析响应并更新行（PASS / FAIL 判定）。</summary>
    private void ApplyResult(CommandRowViewModel row, CommandExecution exec)
    {
        row.ElapsedText = $"{exec.ElapsedMs} ms";

        if (exec.Error is not null)
        {
            row.ResponseHex = null;
            row.RawValueText = null;
            row.ScaledText = $"执行失败：{exec.Error}";
            row.MarkFail();
            Log($"ERR [{row.Name}] {exec.Error}");
            return;
        }

        var response = exec.ResponseHex!;
        row.ResponseHex = WbaProtocol.ToSpacedHex(response);
        Log($"RX [{row.Name}] {row.ResponseHex} ({response.Length / 2} 字节, {exec.ElapsedMs}ms)");

        // 1) 帧结构：DD01 帧头 + DD02 帧尾
        if (!WbaProtocol.IsFrameStructureOk(response))
        {
            row.ScaledText = "帧结构不符（非 DD01…DD02 或长度不足）";
            row.MarkFail();
            return;
        }

        // 2) 状态位 [8:10]：00 = 正常
        if (!WbaProtocol.TryGetStatusOk(response, out var statusOk))
        {
            row.ScaledText = "响应过短，无状态位";
            row.MarkFail();
            return;
        }

        var statusHex = response.Substring(8, 2);
        row.StatusText = statusOk ? $"{statusHex} 正常" : $"{statusHex} 异常";
        if (!statusOk)
        {
            row.ScaledText = $"设备返回错误状态 {statusHex}";
            row.MarkFail();
            return;
        }

        // 3) 按响应类型解析
        if (row.Command.ResponseKind == WbaResponseKind.ModuleInfo)
        {
            var fields = WbaProtocol.ParseModuleInfoFields(response);
            row.RawValueText = $"{fields.Length} 个字段";
            row.ScaledText = fields.Length >= 5
                ? $"厂商: {fields[0]}\nPN: {fields[1]}\nSN: {fields[2]}\n固件: {fields[3]}\n硬件: {fields[4]}"
                : $"字段不足（{fields.Length}/5）: {string.Join(";", fields)}";

            if (fields.Length >= 5)
                row.MarkPass();
            else
                row.MarkFail();
            return;
        }

        if (!WbaProtocol.TryParseValue(response, out var rawValue))
        {
            row.ScaledText = "数值解析失败（[10:14] 非有效 hex）";
            row.MarkFail();
            return;
        }

        var rawShort = (short)rawValue;
        row.RawValueText = $"0x{response.Substring(10, 4)} ({rawShort})";
        var scaled = rawValue * row.Command.Scale;
        row.ScaledText = string.IsNullOrEmpty(row.Command.Unit)
            ? scaled.ToString("0.###")
            : $"{scaled:0.###} {row.Command.Unit}";
        row.MarkPass();
    }

    private void BtnClear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows)
            row.Reset();
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var pass = _rows.Count(r => r.VerdictText == "PASS");
        var fail = _rows.Count(r => r.VerdictText == "FAIL");
        var pending = _rows.Count - pass - fail;
        TxtSummary.Text = $"通过 {pass} / 失败 {fail} / 待执行 {pending}（共 {_rows.Count} 条）";
        TxtSummary.Foreground = fail > 0 ? Brushes.Red
            : pass == _rows.Count ? Brushes.Green
            : Brushes.Black;
    }

    private void SetBusyState(bool busy)
    {
        BtnRunAll.IsEnabled = !busy;
        BtnSendCustom.IsEnabled = !busy;
        BtnTogglePort.IsEnabled = !busy;
        BtnRefreshPorts.IsEnabled = !busy;
    }

    #endregion

    #region 自定义指令

    private async void BtnSendCustom_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        if (!_client.IsOpen)
        {
            MessageBox.Show("请先打开串口。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var bytes = WbaProtocol.HexStringToBytes(TxtCustomHex.Text);
        if (bytes.Length == 0)
        {
            MessageBox.Show("hex 无效（仅允许十六进制字符，可带/不带空格）。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(TxtCustomDelay.Text, out var delay) || delay < 0 || delay > 10000)
            delay = 200;

        var hex = WbaProtocol.BytesToHexString(bytes);
        Log($"TX [自定义] {WbaProtocol.ToSpacedHex(hex)}");

        _busy = true;
        SetBusyState(true);
        try
        {
            var exec = await Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    return new CommandExecution(_client.SendHex(hex, delay), null, sw.ElapsedMilliseconds);
                }
                catch (Exception ex)
                {
                    return new CommandExecution(null, ex.Message, sw.ElapsedMilliseconds);
                }
            });

            if (exec.Error is not null)
            {
                TxtCustomResult.Text = $"失败: {exec.Error}";
                TxtCustomResult.Foreground = Brushes.Red;
                Log($"ERR [自定义] {exec.Error}");
                return;
            }

            var resp = exec.ResponseHex!;
            var frameOk = WbaProtocol.IsFrameStructureOk(resp);
            var parts = new List<string> { $"RX {resp.Length / 2}B, {exec.ElapsedMs}ms:" };
            parts.Add(WbaProtocol.ToSpacedHex(resp));
            parts.Add($"帧结构 {(frameOk ? "OK" : "异常")}");
            if (resp.Length >= 10)
                parts.Add($"状态[{resp.Substring(8, 2)}]");
            if (resp.Length >= 14)
                parts.Add($"值[{resp.Substring(10, 4)}]");

            TxtCustomResult.Text = string.Join("  ", parts);
            TxtCustomResult.Foreground = frameOk ? Brushes.Green : Brushes.OrangeRed;
            Log($"RX [自定义] {WbaProtocol.ToSpacedHex(resp)} ({exec.ElapsedMs}ms)");
        }
        finally
        {
            _busy = false;
            SetBusyState(false);
        }
    }

    #endregion

    #region 日志 / 关闭

    private void Log(string message)
    {
        TxtLog.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}\r\n");
    }

    private void TxtLog_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtLog.CaretIndex = TxtLog.Text.Length;
        TxtLog.ScrollToEnd();
    }

    private void Window_Closed(object sender, EventArgs e)
    {
        _client.Dispose();
    }

    #endregion
}
