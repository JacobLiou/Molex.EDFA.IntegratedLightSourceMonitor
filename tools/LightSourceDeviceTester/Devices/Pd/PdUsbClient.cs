using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LightSourceDeviceTester.Devices.Pd;

internal sealed class PdUsbClient : IDisposable
{
    private const int PdVid = 0x05A6;
    private const int PdPid = 0x49A5;
    private const byte VendorRequestIn = 0xC4;

    private readonly object _sync = new();
    private IntPtr _usbHandle;
    private IntPtr _deviceList;
    private IntPtr _deviceInfo;
    private KusbInitDelegate? _kusbInit;
    private KusbFreeDelegate? _kusbFree;
    private KusbControlTransferDelegate? _controlTransfer;
    private int _pdChannelCount = PdProtocol.MaxPdChannel;
    private bool _disposed;

    public bool IsOpen => _usbHandle != IntPtr.Zero;
    public string InstanceId { get; private set; } = "";
    public string UsbSerialNumber { get; private set; } = "";
    public string LastWarning { get; private set; } = "";
    public int PdChannelCount => _pdChannelCount;

    public static IReadOnlyList<PdUsbIdentity> EnumerateDevices()
    {
        var result = new List<PdUsbIdentity>();
        if (!LibUsbK.LstK_Init(out var deviceList, 0))
            throw LastWin32Error("LstK_Init");

        try
        {
            if (!LibUsbK.LstK_Count(deviceList, out var count))
                throw LastWin32Error("LstK_Count");

            LibUsbK.LstK_MoveReset(deviceList);
            for (uint i = 0; i < count; i++)
            {
                if (!LibUsbK.LstK_MoveNext(deviceList, out var devInfoPtr))
                    break;
                var devInfo = Marshal.PtrToStructure<KLST_DEVINFO>(devInfoPtr);
                if (devInfo.Common.Vid != PdVid || devInfo.Common.Pid != PdPid)
                    continue;

                result.Add(new PdUsbIdentity(
                    devInfo.Common.InstanceID ?? "",
                    devInfo.SerialNumber ?? "",
                    devInfo.Mfg ?? "",
                    devInfo.DeviceDesc ?? ""));
            }
        }
        finally
        {
            LibUsbK.LstK_Free(deviceList);
        }

        return result;
    }

    public void Open(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            throw new ArgumentException("PD InstanceID 不能为空", nameof(instanceId));

        lock (_sync)
        {
            CloseCore();
            LastWarning = "";
            _pdChannelCount = PdProtocol.MaxPdChannel;

            if (!LibUsbK.LstK_Init(out _deviceList, 0))
                throw LastWin32Error("LstK_Init");

            if (!LibUsbK.LstK_Count(_deviceList, out var count))
                throw LastWin32Error("LstK_Count");

            LibUsbK.LstK_MoveReset(_deviceList);
            var found = false;
            KLST_DEVINFO selected = default;
            for (uint i = 0; i < count; i++)
            {
                if (!LibUsbK.LstK_MoveNext(_deviceList, out _deviceInfo))
                    break;
                var devInfo = Marshal.PtrToStructure<KLST_DEVINFO>(_deviceInfo);
                if (devInfo.Common.Vid != PdVid || devInfo.Common.Pid != PdPid ||
                    !string.Equals(devInfo.Common.InstanceID, instanceId, StringComparison.OrdinalIgnoreCase))
                    continue;

                selected = devInfo;
                found = true;
                break;
            }

            if (!found)
                throw new InvalidOperationException($"未找到 PD 设备: {instanceId}");

            InstanceId = selected.Common.InstanceID ?? instanceId;
            UsbSerialNumber = selected.SerialNumber ?? "";
            if (!LibUsbK.LibK_LoadDriverAPI(out var driverApi, selected.DriverID))
                throw LastWin32Error($"LibK_LoadDriverAPI(DriverID={selected.DriverID})");

            _kusbInit = Marshal.GetDelegateForFunctionPointer<KusbInitDelegate>(driverApi.Init);
            _kusbFree = Marshal.GetDelegateForFunctionPointer<KusbFreeDelegate>(driverApi.Free);
            _controlTransfer = Marshal.GetDelegateForFunctionPointer<KusbControlTransferDelegate>(driverApi.ControlTransfer);

            if (!_kusbInit(out _usbHandle, _deviceInfo))
                throw LastWin32Error("UsbAPI.Init");

            if (driverApi.ClaimInterface != IntPtr.Zero)
            {
                var claim = Marshal.GetDelegateForFunctionPointer<KusbClaimInterfaceDelegate>(driverApi.ClaimInterface);
                if (!claim(_usbHandle, 0, false))
                    LastWarning = $"ClaimInterface(0) 返回失败，Win32=0x{Marshal.GetLastWin32Error():X8}";
            }
        }
    }

    public PdMfgInfo ReadMfgInformation()
    {
        lock (_sync)
        {
            var packet = new WINUSB_SETUP_PACKET
            {
                RequestType = VendorRequestIn,
                Request = 0xFF,
                Value = 0x0001,
                Index = 0,
                Length = 512
            };
            var payload = ControlTransfer(packet);
            var text = Encoding.UTF8.GetString(payload).TrimEnd('\0');
            if (PdProtocol.TryParsePdCount(text, out var count))
                _pdChannelCount = count;
            return new PdMfgInfo(text, _pdChannelCount, payload.Length);
        }
    }

    public IReadOnlyList<PdPowerReading> ReadPowers()
    {
        lock (_sync)
        {
            var expectedBytes = _pdChannelCount * 2;
            var packet = new WINUSB_SETUP_PACKET
            {
                RequestType = VendorRequestIn,
                Request = 0xFF,
                Value = 0x000A,
                Index = 0,
                Length = (ushort)expectedBytes
            };
            var payload = ControlTransfer(packet);
            if (payload.Length != expectedBytes)
                throw new InvalidDataException($"PD 功率快照长度不符: 实际 {payload.Length}，预期 {expectedBytes} 字节");
            return PdProtocol.ParsePowers(payload);
        }
    }

    private byte[] ControlTransfer(WINUSB_SETUP_PACKET packet)
    {
        if (!IsOpen || _controlTransfer is null)
            throw new InvalidOperationException("PD 设备未打开");

        var buffer = new byte[packet.Length];
        var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        uint transferred;
        bool success;
        try
        {
            success = _controlTransfer(
                _usbHandle, packet, pin.AddrOfPinnedObject(), packet.Length, out transferred, IntPtr.Zero);
        }
        finally
        {
            pin.Free();
        }

        if (!success)
        {
            var error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error,
                $"ControlTransfer 失败: bmRequestType=0x{packet.RequestType:X2}, bRequest=0x{packet.Request:X2}, " +
                $"wValue=0x{packet.Value:X4}, wLength={packet.Length}, Win32=0x{error:X8}");
        }
        if (transferred > buffer.Length)
            throw new InvalidDataException($"ControlTransfer 返回异常长度: {transferred}/{buffer.Length}");

        return buffer.AsSpan(0, (int)transferred).ToArray();
    }

    public void Close()
    {
        lock (_sync)
            CloseCore();
    }

    private void CloseCore()
    {
        if (_usbHandle != IntPtr.Zero && _kusbFree is not null)
            _kusbFree(_usbHandle);
        _usbHandle = IntPtr.Zero;

        if (_deviceList != IntPtr.Zero)
            LibUsbK.LstK_Free(_deviceList);
        _deviceList = IntPtr.Zero;
        _deviceInfo = IntPtr.Zero;
        _kusbInit = null;
        _kusbFree = null;
        _controlTransfer = null;
        InstanceId = "";
        UsbSerialNumber = "";
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        Close();
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    ~PdUsbClient() => CloseCore();

    private static Win32Exception LastWin32Error(string operation)
    {
        var error = Marshal.GetLastWin32Error();
        return new Win32Exception(error, $"{operation} 失败，Win32=0x{error:X8}");
    }
}
