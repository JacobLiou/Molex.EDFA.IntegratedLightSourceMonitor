using LightSourceMonitor.Drivers.Native;
using LightSourceMonitor.Models;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;
using System.Text;

namespace LightSourceMonitor.Drivers;

public class PdArrayDriver : IPdArrayDriver
{
    private const int PdVid = 0x05A6;
    private const int PdPid = 0x49A5;
    private const int MaxPdChannel = PdConversions.MaxPdChannel;

    // Vendor IN (0xC4): same as legacy GetActualPower / OEM 0xFFxx commands (bRequest=0xFF, wValue low byte = sub-command).
    private const byte VendorRequestIn = 0xC4;

    private readonly ILogger<PdArrayDriver> _logger;
    private IntPtr _usbHandle;
    private IntPtr _deviceList;
    private IntPtr _deviceInfo;
    private KusbInitDelegate? _kusbInit;
    private KusbFreeDelegate? _kusbFree;
    private KusbControlTransferDelegate? _controlTransfer;
    private bool _disposed;

    /// <summary>PD channel count from MFG string (e.g. &quot;PD Count: 32&quot;). USB 0xFF0A wLength must not exceed this.</summary>
    private int _pdChannelCount = MaxPdChannel;

    public bool IsOpen => _usbHandle != IntPtr.Zero;
    public string DeviceSN { get; private set; } = "";

    /// <summary>USB 序列号（设备自报；未烧写时为 Windows 生成的唯一 ID）——Open 后有效，物理身份锚点。</summary>
    public string UsbSerialNumber { get; private set; } = "";

    /// <summary>MFG 信息全文（0xFF01）——Initialize 后有效，随诊断报告存档（不再只进 30 天滚动日志）。</summary>
    public string MfgText { get; private set; } = "";

    /// <summary>PD 通道数（Initialize 后来自 MFG 信息，未解析时为默认 33）。用于接入向导的通道模板生成。</summary>
    public int PdChannelCount => _pdChannelCount;

    public PdArrayDriver(ILogger<PdArrayDriver> logger)
    {
        _logger = logger;
    }

    public static List<string> EnumerateDevices()
    {
        var result = new List<string>();
        if (!LibUsbK.LstK_Init(out var deviceList, 0))
            return result;

        try
        {
            LibUsbK.LstK_Count(deviceList, out var count);
            if (count == 0) return result;

            LibUsbK.LstK_MoveReset(deviceList);
            for (uint i = 0; i < count; i++)
            {
                if (!LibUsbK.LstK_MoveNext(deviceList, out var devInfoPtr)) break;
                var devInfo = Marshal.PtrToStructure<KLST_DEVINFO>(devInfoPtr);
                if (devInfo.Common.Vid == PdVid && devInfo.Common.Pid == PdPid)
                    result.Add(devInfo.Common.InstanceID);
            }
        }
        finally
        {
            LibUsbK.LstK_Free(deviceList);
        }
        return result;
    }

    /// <summary>
    /// 枚举 PD 阵列并带出 USB 描述符身份（SerialNumber / Mfg / DeviceDesc，libusbK 免费提供，零额外 IO）。
    /// 设备未烧写序列号时 SerialNumber 为 Windows 生成的唯一 ID——仍是物理可追溯标识。
    /// </summary>
    public static List<PdUsbIdentity> EnumerateIdentities()
    {
        var result = new List<PdUsbIdentity>();
        if (!LibUsbK.LstK_Init(out var deviceList, 0))
            return result;

        try
        {
            LibUsbK.LstK_Count(deviceList, out var count);
            if (count == 0) return result;

            LibUsbK.LstK_MoveReset(deviceList);
            for (uint i = 0; i < count; i++)
            {
                if (!LibUsbK.LstK_MoveNext(deviceList, out var devInfoPtr)) break;
                var devInfo = Marshal.PtrToStructure<KLST_DEVINFO>(devInfoPtr);
                if (devInfo.Common.Vid == PdVid && devInfo.Common.Pid == PdPid)
                    result.Add(new PdUsbIdentity(
                        InstanceId: devInfo.Common.InstanceID,
                        SerialNumber: devInfo.SerialNumber,
                        Manufacturer: devInfo.Mfg,
                        Description: devInfo.DeviceDesc));
            }
        }
        finally
        {
            LibUsbK.LstK_Free(deviceList);
        }
        return result;
    }

    public bool Open(string instanceIdSubstring)
    {
        Close();
        _pdChannelCount = MaxPdChannel;

        if (!LibUsbK.LstK_Init(out _deviceList, 0))
        {
            _logger.LogError("Failed to initialize device list. Error: 0x{Error:X8}", Marshal.GetLastWin32Error());
            return false;
        }

        LibUsbK.LstK_Count(_deviceList, out var count);
        if (count == 0)
        {
            _logger.LogWarning("No USB devices connected");
            LibUsbK.LstK_Free(_deviceList);
            _deviceList = IntPtr.Zero;
            return false;
        }

        LibUsbK.LstK_MoveReset(_deviceList);
        bool found = false;
        KLST_DEVINFO devInfo = default;

        for (uint i = 0; i < count; i++)
        {
            if (!LibUsbK.LstK_MoveNext(_deviceList, out _deviceInfo)) break;
            devInfo = Marshal.PtrToStructure<KLST_DEVINFO>(_deviceInfo);

            if (devInfo.Common.Vid == PdVid && devInfo.Common.Pid == PdPid &&
                (devInfo.Common.InstanceID.Contains(instanceIdSubstring, StringComparison.OrdinalIgnoreCase) || instanceIdSubstring.Contains(devInfo.Common.InstanceID, StringComparison.OrdinalIgnoreCase)))
            {
                found = true;
                DeviceSN = devInfo.Common.InstanceID;
                UsbSerialNumber = devInfo.SerialNumber;
                break;
            }
        }

        if (!found)
        {
            _logger.LogWarning("Device not found: {SN}", instanceIdSubstring);
            LibUsbK.LstK_Free(_deviceList);
            _deviceList = IntPtr.Zero;
            return false;
        }

        if (!LibUsbK.LibK_LoadDriverAPI(out var driverApi, devInfo.DriverID))
        {
            _logger.LogError("Failed to load driver API for DriverID={DriverID}", devInfo.DriverID);

            Close();
            return false;
        }

        _kusbInit = Marshal.GetDelegateForFunctionPointer<KusbInitDelegate>(driverApi.Init);
        _kusbFree = Marshal.GetDelegateForFunctionPointer<KusbFreeDelegate>(driverApi.Free);
        _controlTransfer = Marshal.GetDelegateForFunctionPointer<KusbControlTransferDelegate>(driverApi.ControlTransfer);

        if (!_kusbInit(out _usbHandle, _deviceInfo))
        {
            var le = Marshal.GetLastWin32Error();
            _logger.LogError("UsbAPI.Init failed. Error: 0x{Error:X8}", le);

            Close();
            return false;
        }

        if (driverApi.ClaimInterface != IntPtr.Zero)
        {
            var claim = Marshal.GetDelegateForFunctionPointer<KusbClaimInterfaceDelegate>(driverApi.ClaimInterface);
            var claimed = claim(_usbHandle, 0, false);

            if (!claimed)
                _logger.LogWarning("UsbAPI.ClaimInterface(0) failed. Error: 0x{Error:X8}", Marshal.GetLastWin32Error());
        }

        _logger.LogInformation("PD Array opened: {SN}", DeviceSN);
        return true;
    }

    public bool Initialize()
    {
        if (!IsOpen) return false;

        // NCS1K OEM: only 0xFF01 Get Mfg Information is required for init (no 0xFF00 MFG mode, no power-mode sequence).
        if (!TryGetMfgInformation(out var transferred, out var mfgText))
        {
            _logger.LogError("Get Mfg Information (0xFF01) failed for {DeviceSN}", DeviceSN);
            return false;
        }

        // MFG 全文存档（诊断报告用）：此前只进 30 天滚动日志，追查无据（讨论结论 2026-12-22）
        MfgText = mfgText;
        _logger.LogInformation("PD MFG information ({Bytes} bytes) for {DeviceSN}:\n{Text}", transferred, DeviceSN, mfgText);

        if (PdConversions.TryParsePdCountFromMfgText(mfgText, out var parsedPd))
        {
            _pdChannelCount = parsedPd;
            _logger.LogInformation("PD channel count from MFG for {DeviceSN}: {PdCount}", DeviceSN, _pdChannelCount);
        }
        else
            _logger.LogDebug("PD Count not parsed from MFG for {DeviceSN}; using default {Default}", DeviceSN, _pdChannelCount);

        return true;
    }

    public double[]? GetActualPower(int channelCount = MaxPdChannel)
    {
        if (!IsOpen) return null;
        if (channelCount < 1) channelCount = 1;
        if (channelCount > MaxPdChannel) channelCount = MaxPdChannel;

        // Firmware expects a full PD snapshot (wLength = _pdChannelCount*2); partial reads fail with ERROR_GEN_FAILURE.
        // Callers index by ChannelIndex into the returned array (same pattern as OEM/MFC).
        int xferPd = _pdChannelCount;
        if (xferPd < 1) xferPd = 1;
        if (xferPd > MaxPdChannel) xferPd = MaxPdChannel;

        var pkt = new WINUSB_SETUP_PACKET
        {
            RequestType = VendorRequestIn,
            Request = 0xFF,
            Value = 0x000A,
            Index = 0x0000,
            Length = (ushort)(xferPd * 2)
        };

        var buffer = new byte[xferPd * 2];
        if (!SendControlTransfer("GetActualPower", pkt, buffer, out _))
            return null;

        var powers = new double[xferPd];
        for (int i = 0; i < xferPd; i++)
        {
            powers[i] = PdConversions.RawToDbm(BitConverter.ToInt16(buffer, i * 2));
        }
        return powers;
    }

    public WbaTelemetrySnapshot? GetWbaTelemetry()
    {
        // WBA is handled by independent WbaDeviceManager
        return null;
    }

    /// <summary>0xFF01 Get Mfg Information — same vendor pattern as 0xFF0A: Request=0xFF, wValue low byte = command index.</summary>
    private bool TryGetMfgInformation(out uint transferredLength, out string text)
    {
        transferredLength = 0;
        text = "";

        const int bufLen = 512;
        var pkt = new WINUSB_SETUP_PACKET
        {
            RequestType = VendorRequestIn,
            Request = 0xFF,
            Value = 0x0001,
            Index = 0x0000,
            Length = bufLen
        };

        var buffer = new byte[bufLen];
        if (!SendControlTransfer("GetMfgInformation", pkt, buffer, out transferredLength))
            return false;

        var n = (int)Math.Min(transferredLength, buffer.Length);
        while (n > 0 && buffer[n - 1] == 0)
            n--;

        if (n <= 0)
            return true;

        try
        {
            text = Encoding.UTF8.GetString(buffer, 0, n);
        }
        catch
        {
            text = Encoding.ASCII.GetString(buffer, 0, n);
        }

        return true;
    }

    private bool SendControlTransfer(string operation, WINUSB_SETUP_PACKET setupPacket, byte[] buffer, out uint transferredLength)
    {
        transferredLength = 0;

        if (!IsOpen || _controlTransfer == null)
        {
            _logger.LogWarning("{Operation} skipped because device is not open", operation);
            return false;
        }

        if (buffer.Length < setupPacket.Length)
        {
            _logger.LogError(
                "{Operation} buffer is shorter than setup packet length. BufferLength={BufferLength}, ExpectedLength={ExpectedLength}",
                operation,
                buffer.Length,
                setupPacket.Length);
            return false;
        }

        GCHandle pin = default;
        IntPtr bufferPtr;
        if (setupPacket.Length == 0)
        {
            bufferPtr = IntPtr.Zero;
        }
        else
        {
            pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            bufferPtr = pin.AddrOfPinnedObject();
        }

        bool success;
        try
        {
            success = _controlTransfer(_usbHandle, setupPacket, bufferPtr, setupPacket.Length, out transferredLength, IntPtr.Zero);
        }
        finally
        {
            if (pin.IsAllocated)
                pin.Free();
        }

        if (!success)
        {
            var err = Marshal.GetLastWin32Error();
            _logger.LogWarning(
                "{Operation} ControlTransfer failed. RequestType=0x{RequestType:X2}, Request=0x{Request:X2}, Value=0x{Value:X4}, Index=0x{Index:X4}, Length={Length}, LastError=0x{Error:X8}",
                operation,
                setupPacket.RequestType,
                setupPacket.Request,
                setupPacket.Value,
                setupPacket.Index,
                setupPacket.Length,
                err);

            return false;
        }

        if (setupPacket.Length > 0 && transferredLength != setupPacket.Length)
        {
            _logger.LogDebug(
                "{Operation} completed with partial transfer. Transferred={TransferredLength}, Expected={ExpectedLength}",
                operation,
                transferredLength,
                setupPacket.Length);
        }

        return true;
    }

    public void Close()
    {
        if (_usbHandle != IntPtr.Zero && _kusbFree != null)
        {
            _kusbFree(_usbHandle);
            _usbHandle = IntPtr.Zero;
        }
        if (_deviceList != IntPtr.Zero)
        {
            LibUsbK.LstK_Free(_deviceList);
            _deviceList = IntPtr.Zero;
        }
        _deviceInfo = IntPtr.Zero;
        _kusbInit = null;
        _kusbFree = null;
        _controlTransfer = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Close();
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    ~PdArrayDriver() => Dispose();
}
