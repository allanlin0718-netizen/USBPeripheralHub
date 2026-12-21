using System.Management;
using System.Runtime.InteropServices;
using USBPeripheralHub.Models;

namespace USBPeripheralHub.Services;

/// <summary>
/// Multi-monitor discovery &amp; DDC/CI + WMI brightness/contrast controller.
/// </summary>
public sealed class MonitorService
{
    private readonly object _lock = new();

    public List<MonitorInfo> DiscoverMonitors()
    {
        lock (_lock)
        {
            var friendlyMap = QueryDisplayConfigInfo();
            var wmiMap = QueryWmiBrightness();
            var result = new List<MonitorInfo>();
            int idx = 0;

            bool EnumCallback(nint hMonitor, nint hdc, ref RECT rect, nint lParam)
            {
                idx++;
                var mi = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
                if (!GetMonitorInfoW(hMonitor, ref mi)) return true;

                string gdiName = mi.szDevice?.TrimEnd('\0') ?? $"DISPLAY{idx}";
                bool isPrimary = (mi.dwFlags & 1) != 0;

                int width = Math.Abs(mi.rcMonitor.Right - mi.rcMonitor.Left);
                int height = Math.Abs(mi.rcMonitor.Bottom - mi.rcMonitor.Top);
                int hz = 0;

                var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                if (EnumDisplaySettingsW(gdiName, ENUM_CURRENT_SETTINGS, ref dm))
                {
                    if (dm.dmPelsWidth > 0) width = (int)dm.dmPelsWidth;
                    if (dm.dmPelsHeight > 0) height = (int)dm.dmPelsHeight;
                    hz = (int)dm.dmDisplayFrequency;
                }

                friendlyMap.TryGetValue(gdiName, out var cfg);
                string name = !string.IsNullOrWhiteSpace(cfg.FriendlyName) ? cfg.FriendlyName : gdiName;
                string conn = !string.IsNullOrWhiteSpace(cfg.Connector) ? cfg.Connector : "DisplayPort";
                bool isInternal = cfg.IsInternal;

                int? brightness = null, contrast = null;
                int bMin = 0, bMax = 100;
                string method = "none";
                string wmiInstance = "";
                string note = "";

                if (TryReadDdcci(hMonitor, out int curB, out int minB, out int maxB, out int? curC))
                {
                    brightness = curB;
                    bMin = minB;
                    bMax = maxB;
                    contrast = curC;
                    method = "ddcci";
                    note = "DDC/CI";
                }
                else if (isInternal && wmiMap.Count > 0)
                {
                    var first = wmiMap.First();
                    brightness = first.Value;
                    wmiInstance = first.Key;
                    method = "wmi";
                    note = "WMI";
                }
                else
                {
                    note = "不可调";
                }

                result.Add(new MonitorInfo
                {
                    Id = $"{gdiName}_{idx}",
                    GdiName = gdiName,
                    Name = name,
                    Connection = conn,
                    IsPrimary = isPrimary,
                    IsInternal = isInternal,
                    Width = width,
                    Height = height,
                    RefreshHz = hz,
                    PositionX = mi.rcMonitor.Left,
                    PositionY = mi.rcMonitor.Top,
                    Brightness = brightness,
                    BrightnessMin = bMin,
                    BrightnessMax = bMax,
                    Contrast = contrast,
                    ControlMethod = method,
                    WmiInstance = wmiInstance,
                    Note = note,
                    HMonitor = hMonitor,
                });
                return true;
            }

            EnumDisplayMonitors(0, 0, EnumCallback, 0);
            return result;
        }
    }

    public (bool Ok, string Message) SetBrightness(MonitorInfo mon, int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        lock (_lock)
        {
            if (mon.ControlMethod == "ddcci")
            {
                nint hMon = FindHMonitorByGdi(mon.GdiName);
                if (hMon == 0) hMon = mon.HMonitor;
                if (hMon == 0) return (false, "未找到显示器句柄");

                uint target = (uint)Math.Round(mon.BrightnessMin + (mon.BrightnessMax - mon.BrightnessMin) * (clamped / 100.0));
                if (WithPhysicalMonitors(hMon, pms =>
                {
                    bool any = false;
                    foreach (var pm in pms)
                        if (SetMonitorBrightness(pm.hPhysicalMonitor, target)) any = true;
                    return any;
                }))
                {
                    mon.Brightness = clamped;
                    return (true, $"已将 {mon.Name} 亮度设置为 {clamped}%");
                }
                return (false, $"{mon.Name} DDC/CI 亮度写入失败");
            }

            if (mon.ControlMethod == "wmi")
            {
                try
                {
                    using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        obj.InvokeMethod("WmiSetBrightness", new object[] { 1u, (byte)clamped });
                        mon.Brightness = clamped;
                        return (true, $"已将 {mon.Name} 亮度设置为 {clamped}%");
                    }
                }
                catch (Exception ex)
                {
                    return (false, $"WMI 亮度设置失败: {ex.Message}");
                }
            }
            return (false, $"{mon.Name} 不支持亮度控制");
        }
    }

    public (bool Ok, string Message) SetContrast(MonitorInfo mon, int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        lock (_lock)
        {
            if (mon.ControlMethod != "ddcci")
                return (false, $"{mon.Name} 不支持对比度调节");

            nint hMon = FindHMonitorByGdi(mon.GdiName);
            if (hMon == 0) hMon = mon.HMonitor;
            if (hMon == 0) return (false, "未找到显示器句柄");

            if (WithPhysicalMonitors(hMon, pms =>
            {
                bool any = false;
                foreach (var pm in pms)
                    if (SetMonitorContrast(pm.hPhysicalMonitor, (uint)clamped)) any = true;
                return any;
            }))
            {
                mon.Contrast = clamped;
                return (true, $"已将 {mon.Name} 对比度设置为 {clamped}%");
            }
            return (false, $"{mon.Name} DDC/CI 对比度写入失败");
        }
    }

    private static nint FindHMonitorByGdi(string gdiName)
    {
        nint found = 0;
        EnumDisplayMonitors(0, 0, (nint hm, nint _, ref RECT _, nint _) =>
        {
            var mi = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
            if (GetMonitorInfoW(hm, ref mi) && string.Equals(mi.szDevice?.TrimEnd('\0'), gdiName, StringComparison.OrdinalIgnoreCase))
            {
                found = hm;
                return false;
            }
            return true;
        }, 0);
        return found;
    }

    private static bool WithPhysicalMonitors(nint hMonitor, Func<PHYSICAL_MONITOR[], bool> action)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
            return false;
        var arr = new PHYSICAL_MONITOR[count];
        if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, arr))
            return false;
        try
        {
            return action(arr);
        }
        finally
        {
            DestroyPhysicalMonitors(count, arr);
        }
    }

    private static bool TryReadDdcci(nint hMonitor, out int curPct, out int minB, out int maxB, out int? contrast)
    {
        curPct = 50; minB = 0; maxB = 100; contrast = null;
        int outCur = 50, outMin = 0, outMax = 100;
        int? outC = null;

        bool ok = false;
        for (int attempt = 0; attempt < 2 && !ok; attempt++)
        {
            if (attempt > 0) Thread.Sleep(65);
            ok = WithPhysicalMonitors(hMonitor, pms =>
            {
                foreach (var pm in pms)
                {
                    if (GetMonitorBrightness(pm.hPhysicalMonitor, out uint bMin, out uint bCur, out uint bMax))
                    {
                        outMin = (int)bMin;
                        outMax = (int)Math.Max(bMax, bMin + 1);
                        outCur = (int)Math.Round((bCur - bMin) * 100.0 / (outMax - outMin));
                        if (GetMonitorContrast(pm.hPhysicalMonitor, out uint cMin, out uint cCur, out uint cMax) && cMax > cMin)
                            outC = (int)Math.Round((cCur - cMin) * 100.0 / (cMax - cMin));
                        return true;
                    }
                }
                return false;
            });
        }

        if (ok)
        {
            curPct = Math.Clamp(outCur, 0, 100);
            minB = outMin;
            maxB = outMax;
            contrast = outC.HasValue ? Math.Clamp(outC.Value, 0, 100) : null;
        }
        return ok;
    }

    private static Dictionary<string, int> QueryWmiBrightness()
    {
        var map = new Dictionary<string, int>();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness");
            foreach (ManagementObject obj in searcher.Get())
            {
                string inst = obj["InstanceName"]?.ToString() ?? "";
                if (!string.IsNullOrEmpty(inst))
                    map[inst] = Convert.ToInt32(obj["CurrentBrightness"]);
            }
        }
        catch { }
        return map;
    }

    private static Dictionary<string, (string FriendlyName, string Connector, bool IsInternal)> QueryDisplayConfigInfo()
    {
        var map = new Dictionary<string, (string, string, bool)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) != 0)
                return map;
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, 0) != 0)
                return map;

            for (int i = 0; i < pathCount; i++)
            {
                var p = paths[i];
                var srcName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = 1, // DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                        adapterId = p.sourceInfo.adapterId,
                        id = p.sourceInfo.id,
                    }
                };
                if (DisplayConfigGetDeviceInfo(ref srcName) != 0) continue;
                string gdi = srcName.viewGdiDeviceName?.TrimEnd('\0') ?? "";
                if (string.IsNullOrEmpty(gdi)) continue;

                var tgtName = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = 2, // DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                        adapterId = p.targetInfo.adapterId,
                        id = p.targetInfo.id,
                    }
                };
                if (DisplayConfigGetDeviceInfo(ref tgtName) != 0) continue;

                string friendly = tgtName.monitorFriendlyDeviceName?.TrimEnd('\0') ?? "";
                (string conn, bool internalPanel) = tgtName.outputTechnology switch
                {
                    5 => ("HDMI", false),
                    10 => ("DisplayPort", false),
                    11 => ("eDP 内置屏", true),
                    6 => ("LVDS 内置屏", true),
                    4 => ("DVI", false),
                    0 => ("VGA", false),
                    -2147483648 => ("内置屏", true),
                    _ => ("显示器", false),
                };
                map[gdi] = (friendly, conn, internalPanel);
            }
        }
        catch { }
        return map;
    }

    private const int ENUM_CURRENT_SETTINGS = -1;
    private const uint QDC_ONLY_ACTIVE_PATHS = 2;

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref RECT lprcMonitor, nint dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public nint hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL { public uint Numerator, Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id, modeInfoIdx, statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id, modeInfoIdx;
        public int outputTechnology;
        public uint rotation, scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public bool targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType, id;
        public LUID adapterId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 12)]
        public uint[] modeData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type, size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public int outputTechnology;
        public ushort edidManufactureId, edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFOEXW lpmi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);
    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathArray, ref uint numModeInfoArrayElements, [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, nint currentTopologyId);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint hMonitor, out uint pdwNumberOfPhysicalMonitors);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetPhysicalMonitorsFromHMONITOR(nint hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, PHYSICAL_MONITOR[] pPhysicalMonitorArray);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetMonitorBrightness(nint hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool SetMonitorBrightness(nint hMonitor, uint dwNewBrightness);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetMonitorContrast(nint hMonitor, out uint pdwMinimumContrast, out uint pdwCurrentContrast, out uint pdwMaximumContrast);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool SetMonitorContrast(nint hMonitor, uint dwNewContrast);
}
