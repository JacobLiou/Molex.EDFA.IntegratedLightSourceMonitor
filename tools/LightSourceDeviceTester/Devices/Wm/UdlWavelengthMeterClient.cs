using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace LightSourceDeviceTester.Devices.Wm;

internal sealed record WmPeakReading(int PeakIndex, double WavelengthNm, double PowerDbm);
internal sealed record WmSweepResult(IReadOnlyList<WmPeakReading> Peaks, int ResultCount);

internal sealed class UdlWavelengthMeterClient : IDisposable
{
    private static readonly Guid EngineClsid = new("25500971-ceca-4041-b81c-4b500df01c31");
    private static readonly Guid WmClsid = new("3873e640-bf69-4ceb-9a1e-0d9585e4dd17");

    private readonly BlockingCollection<WorkItem> _jobs = new();
    private readonly Thread _comThread;
    private dynamic? _engine;
    private dynamic? _wm;
    private volatile bool _isInitialized;
    private bool _disposed;

    public UdlWavelengthMeterClient()
    {
        _comThread = new Thread(Run)
        {
            IsBackground = true,
            Name = "UDL COM STA"
        };
        _comThread.SetApartmentState(ApartmentState.STA);
        _comThread.Start();
    }

    public bool IsInitialized => _isInitialized;

    public void Open(string configXmlPath) => Invoke(() => OpenCore(configXmlPath));

    public WmSweepResult ExecuteSweep(
        int channelIndex,
        int wavelengthUnit,
        double startWavelength,
        double stopWavelength,
        double peakExcursion,
        double peakThreshold) => Invoke(() => ExecuteSweepCore(
            channelIndex, wavelengthUnit, startWavelength, stopWavelength, peakExcursion, peakThreshold));

    public void Close()
    {
        if (!_disposed)
            Invoke(CloseCore);
    }

    private void OpenCore(string configXmlPath)
    {
        CloseCore();
        var fullPath = Path.GetFullPath(configXmlPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("UDL 配置文件不存在", fullPath);

        var engineType = ResolveComType("UDL2_Server.UDL2_Engine", EngineClsid)
            ?? throw new COMException("无法解析 UDL2_Server.UDL2_Engine；请确认 32 位 UDL 已安装并注册");
        var wmType = ResolveComType("UDL2_Server.UDL2_WM", WmClsid)
            ?? throw new COMException("无法解析 UDL2_Server.UDL2_WM；请确认 32 位 UDL 已安装并注册");

        try
        {
            _engine = Activator.CreateInstance(engineType)
                ?? throw new COMException("UDL2_Engine 创建失败");
            _wm = Activator.CreateInstance(wmType)
                ?? throw new COMException("UDL2_WM 创建失败");

            EnsureSuccess(_engine.LoadConfiguration(fullPath), "LoadConfiguration");
            EnsureSuccess(_engine.OpenEngine(), "OpenEngine");
            _isInitialized = true;
        }
        catch
        {
            CloseCore();
            throw;
        }
    }

    private WmSweepResult ExecuteSweepCore(
        int channelIndex,
        int wavelengthUnit,
        double startWavelength,
        double stopWavelength,
        double peakExcursion,
        double peakThreshold)
    {
        if (!_isInitialized || _wm is null)
            throw new InvalidOperationException("UDL 引擎未打开");

        EnsureSuccess(_wm.SetWMParameters(
            channelIndex, wavelengthUnit, startWavelength, stopWavelength, peakExcursion, peakThreshold),
            "SetWMParameters");
        Thread.Sleep(100);
        EnsureSuccess(_wm.ExecuteWMSingleSweep(channelIndex), "ExecuteWMSingleSweep");
        Thread.Sleep(100);

        var count = 0;
        object? wavelengths = null;
        object? powers = null;
        EnsureSuccess(_wm.GetWMChResult(channelIndex, ref count, ref wavelengths, ref powers), "GetWMChResult");
        if (count <= 0)
            return new WmSweepResult(Array.Empty<WmPeakReading>(), 0);

        var wavelengthArray = ToDoubleArray(wavelengths, "wavelengths");
        var powerArray = ToDoubleArray(powers, "powers");
        if (wavelengthArray.Length < count || powerArray.Length < count)
            throw new InvalidDataException(
                $"GetWMChResult 数组长度不足: count={count}, wavelengths={wavelengthArray.Length}, powers={powerArray.Length}");

        var peaks = new List<WmPeakReading>(count);
        for (var i = 0; i < count; i++)
            peaks.Add(new WmPeakReading(i + 1, wavelengthArray[i], powerArray[i]));
        return new WmSweepResult(peaks, count);
    }

    private static double[] ToDoubleArray(object? value, string name)
    {
        if (value is not Array array)
            throw new InvalidDataException($"GetWMChResult {name} 不是数组");
        return array.Cast<object?>()
            .Select(item => Convert.ToDouble(item, CultureInfo.InvariantCulture))
            .ToArray();
    }

    private void EnsureSuccess(int hresult, string operation)
    {
        if (hresult == 0)
            return;
        var message = GetComErrorMessage();
        throw new COMException(
            $"{operation} 失败，HRESULT=0x{hresult:X8}{(string.IsNullOrWhiteSpace(message) ? "" : $": {message}")}",
            hresult);
    }

    private string? GetComErrorMessage()
    {
        try
        {
            return _engine?.GetLastErrorMessage() as string;
        }
        catch
        {
            return null;
        }
    }

    private static Type? ResolveComType(string progId, Guid clsid)
    {
        try
        {
            var type = Type.GetTypeFromProgID(progId);
            if (type is not null)
                return type;
        }
        catch
        {
        }
        return Type.GetTypeFromCLSID(clsid, throwOnError: false);
    }

    private void Invoke(Action action)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(UdlWavelengthMeterClient));
        var item = new WorkItem(() =>
        {
            action();
            return null;
        });
        _jobs.Add(item);
        item.Wait();
    }

    private T Invoke<T>(Func<T> action)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(UdlWavelengthMeterClient));
        var item = new WorkItem(() => (object?)action());
        _jobs.Add(item);
        return (T)item.Result!;
    }

    private void Run()
    {
        var comResult = CoInitialize(IntPtr.Zero);
        try
        {
            foreach (var job in _jobs.GetConsumingEnumerable())
            {
                if (comResult < 0)
                    job.Fail(new COMException($"CoInitialize 失败，HRESULT=0x{comResult:X8}", comResult));
                else
                    job.Execute();
            }
        }
        finally
        {
            CloseCore();
            if (comResult >= 0)
                CoUninitialize();
        }
    }

    private void CloseCore()
    {
        _isInitialized = false;
        if (_engine is not null)
        {
            try { _engine.CloseEngine(); } catch { }
            try { Marshal.ReleaseComObject(_engine); } catch { }
            _engine = null;
        }
        if (_wm is not null)
        {
            try { Marshal.ReleaseComObject(_wm); } catch { }
            _wm = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _jobs.CompleteAdding();
        if (_comThread.Join(TimeSpan.FromSeconds(5)))
            _jobs.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class WorkItem
    {
        private readonly Func<object?> _action;
        private readonly TaskCompletionSource<object?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public WorkItem(Func<object?> action) => _action = action;
        public object? Result => _completion.Task.GetAwaiter().GetResult();
        public void Wait() => _completion.Task.GetAwaiter().GetResult();

        public void Execute()
        {
            try { _completion.SetResult(_action()); }
            catch (Exception ex) { _completion.SetException(ex); }
        }

        public void Fail(Exception ex) => _completion.SetException(ex);
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitialize(IntPtr reserved);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();
}
