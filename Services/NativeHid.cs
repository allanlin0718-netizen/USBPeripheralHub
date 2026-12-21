using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace USBPeripheralHub.Services;

public sealed class NativeHidDeviceInfo
{
    public string Path { get; init; } = "";
    public int VendorId { get; init; }
    public int ProductId { get; init; }
    public int ReleaseNumber { get; init; }
    public int UsagePage { get; init; }
    public int Usage { get; init; }
    public int InterfaceNumber { get; init; } = -1;
    public int InputReportLength { get; init; }
    public int OutputReportLength { get; init; }
    public int FeatureReportLength { get; init; }
    public string ProductString { get; init; } = "";
    public string ManufacturerString { get; init; } = "";
    public string SerialNumber { get; init; } = "";
}

/// <summary>
/// Overlapped Win32 HID transport with GC-safe unmanaged I/O buffers + SetupDi enumerator.
/// Zero blocking hangs on sleeping wireless receivers; exact UsagePage/Usage/ReportLength caps.
/// </summary>
public sealed class NativeHidHandle : IDisposable
{
    private SafeFileHandle _handle;
    private readonly int _inputLen;
    private readonly int _outputLen;
    private nint _readBufPtr;
    private int _readBufSize;
    private nint _writeBufPtr;
    private int _writeBufSize;
    private nint _readOvPtr;
    private nint _writeOvPtr;
    private readonly ManualResetEvent _readEvent = new(false);
    private readonly ManualResetEvent _writeEvent = new(false);
    private bool _readPending;
    private bool _disposed;

    public string Path { get; }
    public int InputReportLength => _inputLen;
    public int OutputReportLength => _outputLen;
    public bool IsValid => !_disposed && !_handle.IsInvalid && !_handle.IsClosed;

    private NativeHidHandle(SafeFileHandle handle, string path, int inputLen, int outputLen)
    {
        _handle = handle;
        Path = path;
        _inputLen = Math.Max(inputLen, 1);
        _outputLen = Math.Max(outputLen, 1);
        _readBufSize = Math.Max(_inputLen, 65);
        _writeBufSize = Math.Max(_outputLen, 65);
        _readBufPtr = Marshal.AllocHGlobal(_readBufSize);
        _writeBufPtr = Marshal.AllocHGlobal(_writeBufSize);
        _readOvPtr = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
        _writeOvPtr = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
    }

    public static NativeHidHandle? Open(string path, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "HID 路径为空";
            return null;
        }
        var h = NativeHid.CreateFileW(
            path,
            NativeHid.GENERIC_READ | NativeHid.GENERIC_WRITE,
            NativeHid.FILE_SHARE_READ | NativeHid.FILE_SHARE_WRITE,
            0,
            NativeHid.OPEN_EXISTING,
            NativeHid.FILE_FLAG_OVERLAPPED,
            0);
        if (h.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            error = $"无法打开 HID 接口 (Win32 {err})";
            h.Dispose();
            return null;
        }

        int inLen = 64, outLen = 64;
        if (NativeHid.HidD_GetPreparsedData(h, out nint ppd))
        {
            try
            {
                if (NativeHid.HidP_GetCaps(ppd, out var caps) == NativeHid.HIDP_STATUS_SUCCESS)
                {
                    inLen = caps.InputReportByteLength;
                    outLen = caps.OutputReportByteLength;
                }
            }
            finally
            {
                NativeHid.HidD_FreePreparsedData(ppd);
            }
        }
        NativeHid.HidD_SetNumInputBuffers(h, 64);
        return new NativeHidHandle(h, path, inLen, outLen);
    }

    public int WriteReport(byte[] data, int timeoutMs = 1000)
    {
        if (!IsValid) return -1;
        int targetLen = Math.Max(data.Length, _outputLen);
        if (targetLen > _writeBufSize)
        {
            Marshal.FreeHGlobal(_writeBufPtr);
            _writeBufSize = targetLen;
            _writeBufPtr = Marshal.AllocHGlobal(_writeBufSize);
        }
        if (targetLen > data.Length)
        {
            byte[] padded = new byte[targetLen];
            Buffer.BlockCopy(data, 0, padded, 0, data.Length);
            Marshal.Copy(padded, 0, _writeBufPtr, targetLen);
        }
        else
        {
            Marshal.Copy(data, 0, _writeBufPtr, targetLen);
        }

        _writeEvent.Reset();
        var ov = new NativeOverlapped { EventHandle = _writeEvent.SafeWaitHandle.DangerousGetHandle() };
        Marshal.StructureToPtr(ov, _writeOvPtr, false);

        bool ok = NativeHid.WriteFile(_handle, _writeBufPtr, (uint)targetLen, out uint written, _writeOvPtr);
        if (!ok)
        {
            int err = Marshal.GetLastWin32Error();
            if (err != NativeHid.ERROR_IO_PENDING) return -1;
            if (!_writeEvent.WaitOne(timeoutMs))
            {
                NativeHid.CancelIoEx(_handle, _writeOvPtr);
                NativeHid.GetOverlappedResult(_handle, _writeOvPtr, out _, true);
                return -1;
            }
            if (!NativeHid.GetOverlappedResult(_handle, _writeOvPtr, out written, true))
                return -1;
        }
        return (int)written;
    }

    public byte[]? ReadReport(int timeoutMs)
    {
        if (!IsValid) return null;
        uint read = 0;

        if (!_readPending)
        {
            _readEvent.Reset();
            var ov = new NativeOverlapped { EventHandle = _readEvent.SafeWaitHandle.DangerousGetHandle() };
            Marshal.StructureToPtr(ov, _readOvPtr, false);

            bool ok = NativeHid.ReadFile(_handle, _readBufPtr, (uint)_inputLen, out read, _readOvPtr);
            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                if (err != NativeHid.ERROR_IO_PENDING)
                    throw new Win32Exception(err);
                _readPending = true;
            }
            else
            {
                return CopyReadBuffer(read);
            }
        }

        // Wait for pending overlapped read (matches hidapi's exact zero-packet-loss pattern!)
        if (_readPending)
        {
            if (timeoutMs == 0)
            {
                if (!_readEvent.WaitOne(0))
                    return null;
            }
            else if (!_readEvent.WaitOne(timeoutMs))
            {
                return null;
            }

            _readPending = false;
            if (!NativeHid.GetOverlappedResult(_handle, _readOvPtr, out read, true))
            {
                int ovErr = Marshal.GetLastWin32Error();
                if (ovErr == NativeHid.ERROR_OPERATION_ABORTED) return null;
                throw new Win32Exception(ovErr);
            }
            return CopyReadBuffer(read);
        }
        return null;
    }

    private byte[]? CopyReadBuffer(uint count)
    {
        if (count == 0) return null;
        var res = new byte[count];
        Marshal.Copy(_readBufPtr, res, 0, (int)count);
        return res;
    }

    public void Drain(int maxReads = 8)
    {
        if (!IsValid) return;
        for (int i = 0; i < maxReads; i++)
        {
            var r = ReadReport(0);
            if (r == null) break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_readPending && !_handle.IsInvalid && !_handle.IsClosed)
        {
            try
            {
                NativeHid.CancelIoEx(_handle, _readOvPtr);
                NativeHid.GetOverlappedResult(_handle, _readOvPtr, out _, true);
            }
            catch { }
            _readPending = false;
        }
        try { _handle.Dispose(); } catch { }
        try { _readEvent.Dispose(); } catch { }
        try { _writeEvent.Dispose(); } catch { }
        if (_readBufPtr != 0) { Marshal.FreeHGlobal(_readBufPtr); _readBufPtr = 0; }
        if (_writeBufPtr != 0) { Marshal.FreeHGlobal(_writeBufPtr); _writeBufPtr = 0; }
        if (_readOvPtr != 0) { Marshal.FreeHGlobal(_readOvPtr); _readOvPtr = 0; }
        if (_writeOvPtr != 0) { Marshal.FreeHGlobal(_writeOvPtr); _writeOvPtr = 0; }
    }
}

public static class NativeHid
{
    internal const uint GENERIC_READ = 0x80000000;
    internal const uint GENERIC_WRITE = 0x40000000;
    internal const uint FILE_SHARE_READ = 0x00000001;
    internal const uint FILE_SHARE_WRITE = 0x00000002;
    internal const uint OPEN_EXISTING = 3;
    internal const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    internal const int ERROR_IO_PENDING = 997;
    internal const int ERROR_OPERATION_ABORTED = 995;
    internal const int HIDP_STATUS_SUCCESS = 0x00110000;

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private static readonly Regex MiRegex = new(@"&mi_([0-9a-fA-F]{2})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<NativeHidDeviceInfo> Enumerate(int vendorId = 0, int productId = 0)
    {
        var list = new List<NativeHidDeviceInfo>();
        HidD_GetHidGuid(out Guid hidGuid);
        nint devInfo = SetupDiGetClassDevsW(ref hidGuid, null, 0, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (devInfo == -1 || devInfo == 0) return list;

        try
        {
            var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            uint index = 0;
            while (SetupDiEnumDeviceInterfaces(devInfo, 0, ref hidGuid, index, ref ifData))
            {
                index++;
                SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifData, 0, 0, out uint reqSize, 0);
                if (reqSize <= 4 || reqSize > 4096) continue;

                nint detailBuf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, nint.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifData, detailBuf, reqSize, out _, 0))
                        continue;

                    string? devPath = Marshal.PtrToStringUni(detailBuf + 4);
                    if (string.IsNullOrWhiteSpace(devPath)) continue;

                    using var h = CreateFileW(devPath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, 0, OPEN_EXISTING, 0, 0);
                    if (h.IsInvalid) continue;

                    var attrs = new HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                    if (!HidD_GetAttributes(h, ref attrs)) continue;

                    if (vendorId != 0 && attrs.VendorID != vendorId) continue;
                    if (productId != 0 && attrs.ProductID != productId) continue;

                    int usagePage = 0, usage = 0, inLen = 0, outLen = 0, featLen = 0;
                    if (HidD_GetPreparsedData(h, out nint ppd))
                    {
                        try
                        {
                            if (HidP_GetCaps(ppd, out var caps) == HIDP_STATUS_SUCCESS)
                            {
                                usagePage = caps.UsagePage;
                                usage = caps.Usage;
                                inLen = caps.InputReportByteLength;
                                outLen = caps.OutputReportByteLength;
                                featLen = caps.FeatureReportByteLength;
                            }
                        }
                        finally
                        {
                            HidD_FreePreparsedData(ppd);
                        }
                    }

                    string prod = ReadHidString(h, HidD_GetProductString);
                    string mfg = ReadHidString(h, HidD_GetManufacturerString);
                    string serial = ReadHidString(h, HidD_GetSerialNumberString);

                    int mi = -1;
                    var m = MiRegex.Match(devPath);
                    if (m.Success && int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, null, out int parsedMi))
                        mi = parsedMi;

                    list.Add(new NativeHidDeviceInfo
                    {
                        Path = devPath,
                        VendorId = attrs.VendorID,
                        ProductId = attrs.ProductID,
                        ReleaseNumber = attrs.VersionNumber,
                        UsagePage = usagePage,
                        Usage = usage,
                        InterfaceNumber = mi,
                        InputReportLength = inLen,
                        OutputReportLength = outLen,
                        FeatureReportLength = featLen,
                        ProductString = prod,
                        ManufacturerString = mfg,
                        SerialNumber = serial,
                    });
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }
        return list;
    }

    private delegate bool HidStringGetter(SafeFileHandle handle, byte[] buffer, uint bufferLen);

    private static string ReadHidString(SafeFileHandle h, HidStringGetter getter)
    {
        try
        {
            byte[] buf = new byte[512];
            if (!getter(h, buf, (uint)buf.Length)) return "";
            string s = Encoding.Unicode.GetString(buf);
            int nul = s.IndexOf('\0');
            return (nul >= 0 ? s[..nul] : s).Trim();
        }
        catch { return ""; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public nint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public uint Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll", SetLastError = true)] private static extern void HidD_GetHidGuid(out Guid hidGuid);
    [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);
    [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out nint preparsedData);
    [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_FreePreparsedData(nint preparsedData);
    [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_SetNumInputBuffers(SafeFileHandle hidDeviceObject, uint numberBuffers);
    [DllImport("hid.dll", SetLastError = true)] internal static extern int HidP_GetCaps(nint preparsedData, out HIDP_CAPS capabilities);
    [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetProductString(SafeFileHandle hidDeviceObject, byte[] buffer, uint bufferLength);
    [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetManufacturerString(SafeFileHandle hidDeviceObject, byte[] buffer, uint bufferLength);
    [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetSerialNumberString(SafeFileHandle hidDeviceObject, byte[] buffer, uint bufferLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, nint hwndParent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInterfaces(nint deviceInfoSet, nint deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInterfaceDetailW(nint deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, nint deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, nint deviceInfoData);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiDestroyDeviceInfoList(nint deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, nint lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool WriteFile(SafeFileHandle hFile, nint lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, nint lpOverlapped);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool ReadFile(SafeFileHandle hFile, nint lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, nint lpOverlapped);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetOverlappedResult(SafeFileHandle hFile, nint lpOverlapped, out uint lpNumberOfBytesTransferred, bool bWait);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool CancelIoEx(SafeFileHandle hFile, nint lpOverlapped);
}
