using System.Runtime.InteropServices;

namespace LightSourceDeviceTester.Devices.Pd;

internal static class LibUsbK
{
    private const string DllName = "libusbK.dll";

    [DllImport(DllName, SetLastError = true)]
    public static extern bool LstK_Init(out IntPtr deviceList, int flags);

    [DllImport(DllName, SetLastError = true)]
    public static extern bool LstK_Free(IntPtr deviceList);

    [DllImport(DllName, SetLastError = true)]
    public static extern bool LstK_Count(IntPtr deviceList, out uint count);

    [DllImport(DllName, SetLastError = true)]
    public static extern bool LstK_MoveReset(IntPtr deviceList);

    [DllImport(DllName, SetLastError = true)]
    public static extern bool LstK_MoveNext(IntPtr deviceList, out IntPtr deviceInfo);

    [DllImport(DllName, SetLastError = true)]
    public static extern bool LibK_LoadDriverAPI(out KUSB_DRIVER_API driverApi, int driverId);
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
internal struct KLST_DEV_COMMON_INFO
{
    public int Vid;
    public int Pid;
    public int MI;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string InstanceID;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
internal struct KLST_DEVINFO
{
    public KLST_DEV_COMMON_INFO Common;
    public int DriverID;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string DeviceInterfaceGUID;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string DeviceID;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string ClassGUID;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string Mfg;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string DeviceDesc;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string Service;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string SymbolicLink;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string DevicePath;
    public int LUsb0FilterIndex;
    [MarshalAs(UnmanagedType.Bool)]
    public bool Connected;
    public int SyncFlags;
    public int BusNumber;
    public int DeviceAddress;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string SerialNumber;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct WINUSB_SETUP_PACKET
{
    public byte RequestType;
    public byte Request;
    public ushort Value;
    public ushort Index;
    public ushort Length;
}

[StructLayout(LayoutKind.Sequential)]
internal struct KUSB_DRIVER_API_INFO
{
    public int DriverID;
    public int FunctionCount;
}

[StructLayout(LayoutKind.Sequential, Size = 512)]
internal struct KUSB_DRIVER_API
{
    public KUSB_DRIVER_API_INFO Info;
    public IntPtr Init;
    public IntPtr Free;
    public IntPtr ClaimInterface;
    public IntPtr ReleaseInterface;
    public IntPtr SetAltInterface;
    public IntPtr GetAltInterface;
    public IntPtr GetDescriptor;
    public IntPtr ControlTransfer;
}

[UnmanagedFunctionPointer(CallingConvention.StdCall, SetLastError = true)]
internal delegate bool KusbInitDelegate(out IntPtr interfaceHandle, IntPtr devInfo);

[UnmanagedFunctionPointer(CallingConvention.StdCall, SetLastError = true)]
internal delegate bool KusbFreeDelegate(IntPtr interfaceHandle);

[UnmanagedFunctionPointer(CallingConvention.StdCall, SetLastError = true)]
internal delegate bool KusbClaimInterfaceDelegate(
    IntPtr interfaceHandle,
    byte numberOrIndex,
    [MarshalAs(UnmanagedType.Bool)] bool isIndex);

[UnmanagedFunctionPointer(CallingConvention.StdCall, SetLastError = true)]
internal delegate bool KusbControlTransferDelegate(
    IntPtr interfaceHandle,
    WINUSB_SETUP_PACKET setupPacket,
    IntPtr buffer,
    uint bufferLength,
    out uint lengthTransferred,
    IntPtr overlapped);
