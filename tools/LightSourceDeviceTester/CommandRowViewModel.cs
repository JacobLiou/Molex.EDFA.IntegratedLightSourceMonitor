using System.ComponentModel;
using System.Windows.Media;

namespace LightSourceDeviceTester;

/// <summary>DataGrid 中一条 WBA 指令的执行状态行（UI 线程更新）。</summary>
public sealed class CommandRowViewModel : INotifyPropertyChanged
{
    private string? _responseHex;
    private string _statusText = "—";
    private string? _rawValueText;
    private string? _scaledText;
    private string? _elapsedText;
    private string _verdictText = "未执行";
    private Brush _verdictBrush = Brushes.Gray;

    public CommandRowViewModel(WbaCommandDefinition command)
    {
        Command = command;
        RequestChecksumOk = WbaProtocol.VerifyRequestChecksum(command.RequestHex);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public WbaCommandDefinition Command { get; }
    public string Name => Command.Name;
    public string Group => Command.Group;
    public string RequestHex => Command.RequestHex;
    public string Note => Command.Note;

    /// <summary>指令帧自身的 XOR 校验是否正确（指令表是否有誊抄错误）。</summary>
    public bool RequestChecksumOk { get; }
    public string RequestChecksumText => RequestChecksumOk ? "OK" : "BAD";
    public Brush RequestChecksumBrush => RequestChecksumOk ? Brushes.Green : Brushes.Red;

    public string? ResponseHex { get => _responseHex; set => Set(ref _responseHex, value, nameof(ResponseHex)); }
    public string StatusText { get => _statusText; set => Set(ref _statusText, value, nameof(StatusText)); }
    public string? RawValueText { get => _rawValueText; set => Set(ref _rawValueText, value, nameof(RawValueText)); }
    public string? ScaledText { get => _scaledText; set => Set(ref _scaledText, value, nameof(ScaledText)); }
    public string? ElapsedText { get => _elapsedText; set => Set(ref _elapsedText, value, nameof(ElapsedText)); }
    public string VerdictText { get => _verdictText; private set => Set(ref _verdictText, value, nameof(VerdictText)); }
    public Brush VerdictBrush { get => _verdictBrush; private set => Set(ref _verdictBrush, value, nameof(VerdictBrush)); }

    /// <summary>重置为待执行状态。</summary>
    public void Reset()
    {
        ResponseHex = null;
        StatusText = "—";
        RawValueText = null;
        ScaledText = null;
        ElapsedText = null;
        VerdictText = "未执行";
        VerdictBrush = Brushes.Gray;
    }

    public void MarkRunning()
    {
        VerdictText = "执行中";
        VerdictBrush = Brushes.DodgerBlue;
    }

    public void MarkPass() { VerdictText = "PASS"; VerdictBrush = Brushes.Green; }
    public void MarkFail() { VerdictText = "FAIL"; VerdictBrush = Brushes.Red; }

    private void Set<T>(ref T field, T value, string propertyName)
    {
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
