using System.IO.Ports;

namespace LightSourceDeviceTester;

/// <summary>
/// WBA 串口客户端：收发时序与主工程 WbaDriver.SendCommand 一致
/// （写请求 → 按指令组码等待 → 读取全部可用字节 → 紧凑大写 hex 返回）。
/// 串口占用（主程序正在运行）等异常直接抛出，由调用方呈现。
/// </summary>
public sealed class WbaSerialClient : IDisposable
{
    private readonly object _ioLock = new();
    private SerialPort? _port;
    private bool _disposed;

    public bool IsOpen => _port?.IsOpen == true;
    public string? PortName => _port?.PortName;

    public void Open(string portName, int baudRate, int dataBits, Parity parity, StopBits stopBits)
    {
        lock (_ioLock)
        {
            if (_port?.IsOpen == true)
                Close();

            _port = new SerialPort(portName, baudRate, parity, dataBits, stopBits)
            {
                ReadTimeout = 3000,
                WriteTimeout = 3000
            };
            _port.Open();
        }
    }

    public void Close()
    {
        lock (_ioLock)
        {
            _port?.Close();
            _port?.Dispose();
            _port = null;
        }
    }

    /// <summary>
    /// 发送请求帧并读取响应（紧凑大写 hex）。
    /// 发送前清空残留输入缓冲（可选），发送后 Thread.Sleep(delay) 再读全部可用字节（与主驱动一致）。
    /// </summary>
    public string SendHex(string requestHex, int responseDelayMs, bool discardBeforeSend = true)
    {
        lock (_ioLock)
        {
            var port = _port;
            if (port is not { IsOpen: true })
                throw new InvalidOperationException("串口未打开");

            var bytes = WbaProtocol.HexStringToBytes(requestHex);
            if (bytes.Length == 0)
                throw new ArgumentException("请求帧 hex 无效", nameof(requestHex));

            if (discardBeforeSend)
                port.DiscardInBuffer();

            port.Write(bytes, 0, bytes.Length);
            Thread.Sleep(responseDelayMs);

            var available = port.BytesToRead;
            if (available <= 0)
                throw new TimeoutException($"等待 {responseDelayMs}ms 无响应");

            var buffer = new byte[available];
            port.Read(buffer, 0, available);
            return WbaProtocol.BytesToHexString(buffer);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        Close();
        _disposed = true;
        GC.SuppressFinalize(this);
    }
}
