using System.Diagnostics;
using System.Text;
using USBPeripheralHub.Models;

namespace USBPeripheralHub.Services;

/// <summary>
/// Full Logitech HID++ 1.0/2.0 client with G913 full-size 122-key per-key RGB (0x8081),
/// hardware master PWM dimming (0x8040), 4-step blackout, wired keep-off, fast wake,
/// receiver sleeping-slot tracking, battery, DPI, and report rate control.
/// </summary>
public sealed class LogitechHidppService : IDisposable
{
    public const int LogitechVid = 0x046D;
    public const int FeatRoot = 0x0000;
    public const int FeatFeatureSet = 0x0001;
    public const int FeatDeviceName = 0x0005;
    public const int FeatBatteryStatus = 0x1000;
    public const int FeatBatteryVoltage = 0x1001;
    public const int FeatUnifiedBattery = 0x1004;
    public const int FeatAdjustableDpi = 0x2201;
    public const int FeatGKey = 0x8010;
    public const int FeatMKeys = 0x8020;
    public const int FeatBrightnessControl = 0x8040;
    public const int FeatReportRate = 0x8060;
    public const int FeatExtReportRate = 0x8061;
    public const int FeatColorLedEffects = 0x8070;
    public const int FeatRgbEffects = 0x8071;
    public const int FeatPerKeyLightingV2 = 0x8081;
    public const int FeatOnboardProfiles = 0x8100;

    public static readonly HashSet<int> G913Pids = new() { 0xC33E, 0xC541 };

    private static readonly Dictionary<int, string> DeviceTypeMap = new()
    {
        [0] = "keyboard", [1] = "hid", [2] = "keyboard", [3] = "mouse",
        [4] = "hid", [5] = "mouse", [6] = "hid", [7] = "usb", [8] = "hid"
    };

    private static readonly Dictionary<int, string> RgbLocationNames = new()
    {
        [1] = "主灯区 / DPI 指示灯",
        [2] = "尾部 Logo 灯区",
        [3] = "左侧灯带",
        [4] = "右侧灯带",
        [5] = "滚轮灯区"
    };

    private static readonly Dictionary<string, int> ModeTo8070Effect = new()
    {
        ["off"] = 0, ["static"] = 1, ["cycle"] = 3, ["breathing"] = 10
    };

    private static readonly Dictionary<int, int> ExtRateTable = new()
    {
        [0] = 125, [1] = 250, [2] = 500, [3] = 1000, [4] = 2000, [5] = 4000, [6] = 8000
    };

    private static readonly (int Mv, int Pct)[] LipoCurve =
    {
        (4186, 100), (4067, 90), (3989, 80), (3922, 70), (3859, 60),
        (3811, 50), (3778, 40), (3751, 30), (3717, 20), (3671, 10),
        (3646, 5), (3579, 2), (3500, 0)
    };

    private readonly object _swLock = new();
    private int _swCounter = 1;

    private readonly object _inspectGuard = new();
    private readonly HashSet<int> _inspectingPids = new();
    private readonly Dictionary<int, double> _lastInspectEnd = new();
    private readonly Dictionary<int, Dictionary<int, bool>> _lastInspectSlots = new();

    private readonly object _pathGuard = new();
    private readonly Dictionary<string, object> _pathLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, NativeHidHandle> _hidPool = new(StringComparer.OrdinalIgnoreCase);

    public readonly HashSet<(int Pid, int DevIdx)> SwRgbReady = new();
    public readonly HashSet<(int Pid, int DevIdx)> HwDimmedByUs = new();
    public readonly HashSet<(int Pid, int DevIdx)> HwLightsOff = new();
    public readonly Dictionary<(int Pid, int DevIdx), bool> LastOffUnreachable = new();

    private readonly Dictionary<(int Pid, int DevIdx), (string Name, string Type)> _lastKnownAwakeMeta = new();
    private readonly Dictionary<(int Pid, int DevIdx), HashSet<byte>> _invalidLeds = new();
    private readonly Dictionary<(int Pid, int DevIdx), double> _lastCommitTs = new();
    private readonly Dictionary<(int Pid, int DevIdx), int?> _brightnessFeatIdx = new();
    private readonly Dictionary<(int Pid, int DevIdx), int> _savedHwBrightness = new();

    public static bool IsReceiverPid(int pid) => pid >= 0xC500 && pid <= 0xC5FF;
    public static bool IsPerKeyKeyboard(LogitechDeviceState st) => st.DeviceType == "keyboard" || (st.Rgb?.SupportsPerKey == true);

    private static double MonoSec() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private int NextSw()
    {
        lock (_swLock)
        {
            _swCounter = (_swCounter % 14) + 2; // 2..15
            return _swCounter;
        }
    }

    private object GetPathLock(string path)
    {
        lock (_pathGuard)
        {
            if (!_pathLocks.TryGetValue(path, out var lk))
                _pathLocks[path] = lk = new object();
            return lk;
        }
    }

    private (NativeHidHandle? Dev, string? Err, bool Reused) GetHidDevLocked(string path)
    {
        if (_hidPool.TryGetValue(path, out var existing) && existing.IsValid)
            return (existing, null, true);
        var dev = NativeHidHandle.Open(path, out string? err);
        if (dev == null) return (null, err, false);
        _hidPool[path] = dev;
        return (dev, null, false);
    }

    private void CloseHidDevLocked(string path)
    {
        if (_hidPool.TryGetValue(path, out var dev))
        {
            _hidPool.Remove(path);
            try { dev.Dispose(); } catch { }
        }
    }

    public void CloseCachedHandle(string? path = null)
    {
        if (path != null)
        {
            lock (GetPathLock(path)) CloseHidDevLocked(path);
            return;
        }
        List<string> paths;
        lock (_pathGuard) paths = _hidPool.Keys.ToList();
        foreach (var p in paths)
            lock (GetPathLock(p)) CloseHidDevLocked(p);
    }

    public bool IsInspectingPid(int pid, double graceS = 0.22)
    {
        lock (_inspectGuard)
        {
            if (_inspectingPids.Contains(pid)) return true;
            return _lastInspectEnd.TryGetValue(pid, out double ts) && (MonoSec() - ts) < graceS;
        }
    }

    private HashSet<byte> GetInvalidLeds(LogitechDeviceState state)
    {
        var key = (state.Pid, state.DeviceIndex);
        if (!_invalidLeds.TryGetValue(key, out var inv))
        {
            string up = (state.Name ?? "").ToUpperInvariant();
            inv = (G913Pids.Contains(state.Pid) || up.Contains("G913") || up.Contains("G915"))
                ? new HashSet<byte>(G913Layout.InvalidG913LedIds)
                : new HashSet<byte>();
            _invalidLeds[key] = inv;
        }
        return inv;
    }

    public bool WasHwDimmed(LogitechDeviceState state)
    {
        var key = (state.Pid, state.DeviceIndex);
        if (HwDimmedByUs.Contains(key)) return true;
        if (G913Pids.Contains(state.Pid))
            return HwDimmedByUs.Any(k => G913Pids.Contains(k.Pid));
        return false;
    }

    private int SavedBrightnessFor(LogitechDeviceState state)
    {
        var key = (state.Pid, state.DeviceIndex);
        if (_savedHwBrightness.TryGetValue(key, out int v) && v > 0) return v;
        if (G913Pids.Contains(state.Pid))
        {
            foreach (var kv in _savedHwBrightness)
                if (G913Pids.Contains(kv.Key.Pid) && kv.Value > 0) return kv.Value;
        }
        return 100;
    }

    private void ClearHwDimmedFlags(LogitechDeviceState state)
    {
        var key = (state.Pid, state.DeviceIndex);
        HwDimmedByUs.Remove(key);
        HwLightsOff.Remove(key);
        if (G913Pids.Contains(state.Pid))
            HwDimmedByUs.RemoveWhere(k => G913Pids.Contains(k.Pid));
    }

    private (byte[]? Resp, string? Err) XferFast(
        NativeHidHandle dev, int devIdx, int featIdx, int funcId,
        ReadOnlySpan<byte> @params, int timeoutMs = 120, bool drain = false)
    {
        int sw = NextSw();
        byte funcSw = (byte)(((funcId & 0x0F) << 4) | (sw & 0x0F));
        var pkt = new byte[20];
        pkt[0] = 0x11;
        pkt[1] = (byte)(devIdx & 0xFF);
        pkt[2] = (byte)(featIdx & 0xFF);
        pkt[3] = funcSw;
        int copyLen = Math.Min(@params.Length, 16);
        if (copyLen > 0) @params[..copyLen].CopyTo(pkt.AsSpan(4));

        if (drain)
        {
            try { dev.Drain(8); } catch { }
        }

        try
        {
            if (dev.WriteReport(pkt) <= 0)
                return (null, "HID 写入失败");
        }
        catch (Exception ex)
        {
            return (null, $"HID 写入异常: {ex.Message}");
        }

        var swTimer = Stopwatch.StartNew();
        while (swTimer.ElapsedMilliseconds < timeoutMs)
        {
            int rem = Math.Max(5, timeoutMs - (int)swTimer.ElapsedMilliseconds);
            byte[]? resp;
            try
            {
                resp = dev.ReadReport(Math.Min(rem, 40));
            }
            catch (Exception ex)
            {
                return (null, $"HID 读取异常: {ex.Message}");
            }
            if (resp == null || resp.Length < 5) continue;
            if ((resp[0] == 0x10 || resp[0] == 0x11) && resp[1] == (byte)(devIdx & 0xFF))
            {
                if (resp[2] == 0xFF && resp[3] == (byte)(featIdx & 0xFF) && resp[4] == funcSw)
                {
                    byte errCode = resp.Length > 5 ? resp[5] : (byte)0;
                    return (null, $"HID++ 错误码 0x{errCode:X2}");
                }
                if (resp[2] == (byte)(featIdx & 0xFF) && resp[3] == funcSw)
                    return (resp, null);
            }
        }
        return (null, "响应超时");
    }

    private byte[]? XferShort(NativeHidHandle dev, byte devIdx, byte subId, byte addr, ReadOnlySpan<byte> payload, int timeoutMs = 150)
    {
        var pkt = new byte[7];
        pkt[0] = 0x10;
        pkt[1] = devIdx;
        pkt[2] = subId;
        pkt[3] = addr;
        int n = Math.Min(payload.Length, 3);
        if (n > 0) payload[..n].CopyTo(pkt.AsSpan(4));
        if (dev.WriteReport(pkt) <= 0) return null;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var r = dev.ReadReport(Math.Min(40, Math.Max(5, timeoutMs - (int)sw.ElapsedMilliseconds)));
            if (r == null || r.Length < 5) continue;
            if ((r[0] == 0x10 || r[0] == 0x11) && r[1] == devIdx && r[2] == subId && r[3] == addr)
                return r;
        }
        return null;
    }

    public List<LogitechDeviceState> DiscoverDevices(IReadOnlyList<NativeHidDeviceInfo>? allHid = null)
    {
        var hidList = (allHid ?? NativeHid.Enumerate(LogitechVid, 0))
            .Where(d => d.VendorId == LogitechVid)
            .ToList();

        var found = new List<LogitechDeviceState>();
        var activePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Group by PID to locate 0xFF00 Usage 2 (long HID++) and Usage 1 (short HID++)
        var byPid = hidList.GroupBy(d => d.ProductId);
        foreach (var grp in byPid)
        {
            int pid = grp.Key;
            var longIf = grp.FirstOrDefault(d => d.UsagePage == 0xFF00 && d.Usage == 2);
            var shortIf = grp.FirstOrDefault(d => d.UsagePage == 0xFF00 && d.Usage == 1);
            if (longIf == null) continue;

            string fallbackName = grp.Select(d => d.ProductString).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? $"Logitech {pid:X4}";

            if (IsReceiverPid(pid))
            {
                var slots = InspectReceiverSlots(pid, shortIf?.Path, longIf.Path);
                var slotsToTry = slots.Count > 0 ? slots.Keys.OrderBy(k => k).ToList() : new List<int> { 1, 2 };

                lock (GetPathLock(longIf.Path))
                {
                    CloseHidDevLocked(longIf.Path);
                    using var dev = NativeHidHandle.Open(longIf.Path, out _);
                    if (dev != null)
                    {
                        foreach (int slot in slotsToTry)
                        {
                            var st = ProbeDevice(dev, longIf.Path, pid, slot, fallbackName, isReceiver: true);
                            if (st != null)
                            {
                                _lastKnownAwakeMeta[(pid, slot)] = (st.Name, st.DeviceType);
                                found.Add(st);
                                activePaths.Add(longIf.Path);
                            }
                            else if (slots.ContainsKey(slot))
                            {
                                // Sleeping paired slot!
                                (string pName, string pType) = _lastKnownAwakeMeta.TryGetValue((pid, slot), out var cached)
                                    ? cached
                                    : QuerySleepingReceiverPairedName(shortIf?.Path, dev, slot) ?? (fallbackName, "keyboard");
                                found.Add(new LogitechDeviceState
                                {
                                    Name = pName,
                                    Vid = LogitechVid,
                                    Pid = pid,
                                    DeviceIndex = slot,
                                    HidPath = longIf.Path,
                                    DeviceType = pType,
                                    ProtocolVersion = "HID++ 1.0/2.0",
                                    ConnectionType = "Lightspeed 接收器",
                                    BatteryStatus = "休眠中",
                                    IsSleeping = true,
                                });
                                activePaths.Add(longIf.Path);
                            }
                        }
                    }
                }
            }
            else
            {
                lock (GetPathLock(longIf.Path))
                {
                    CloseHidDevLocked(longIf.Path);
                    using var dev = NativeHidHandle.Open(longIf.Path, out _);
                    if (dev != null)
                    {
                        var st = ProbeDevice(dev, longIf.Path, pid, 0xFF, fallbackName, isReceiver: false);
                        if (st != null)
                        {
                            found.Add(st);
                            activePaths.Add(longIf.Path);
                        }
                    }
                }
            }
        }

        // Cleanup stale cached handles
        List<string> stale;
        lock (_pathGuard) stale = _hidPool.Keys.Where(p => !activePaths.Contains(p)).ToList();
        foreach (var p in stale) CloseCachedHandle(p);

        return found;
    }

    private Dictionary<int, bool> InspectReceiverSlots(int pid, string? shortPath, string longPath)
    {
        lock (_inspectGuard) _inspectingPids.Add(pid);
        try
        {
            var slots = new Dictionary<int, bool>();
            if (!string.IsNullOrEmpty(shortPath))
            {
                using var sdev = NativeHidHandle.Open(shortPath, out _);
                if (sdev != null)
                {
                    sdev.Drain(8);
                    // Trigger receiver fake-arrival notification (0x10 FF 80 02 02 00 00) to list paired slots
                    var pkt = new byte[] { 0x10, 0xFF, 0x80, 0x02, 0x02, 0x00, 0x00 };
                    if (sdev.WriteReport(pkt) > 0)
                    {
                        var sw = Stopwatch.StartNew();
                        while (sw.ElapsedMilliseconds < 140)
                        {
                            var r = sdev.ReadReport(35);
                            if (r == null || r.Length < 5) continue;
                            if (r[0] == 0x10 && r[2] == 0x41 && r[1] >= 1 && r[1] <= 6)
                            {
                                bool online = (r[4] & 0x40) == 0;
                                slots[r[1]] = online;
                            }
                        }
                    }
                }
            }
            lock (_inspectGuard) _lastInspectSlots[pid] = new Dictionary<int, bool>(slots);
            return slots;
        }
        finally
        {
            lock (_inspectGuard)
            {
                _inspectingPids.Remove(pid);
                _lastInspectEnd[pid] = MonoSec();
            }
        }
    }

    private (string Name, string Type)? QuerySleepingReceiverPairedName(string? shortPath, NativeHidHandle longDev, int slot)
    {
        if (string.IsNullOrEmpty(shortPath)) return null;
        try
        {
            using var sdev = NativeHidHandle.Open(shortPath, out _);
            if (sdev == null) return null;
            longDev.Drain(6);
            // HID++ 1.0 GET_LONG_REGISTER (0x83) on 0xB5, sub-register 0x40 + (slot - 1)
            // Request is 7B short (0x10) on Usage 1; response is 20B long (0x11) on Usage 2!
            byte subReg = (byte)(0x40 + (slot - 1));
            var req = new byte[] { 0x10, 0xFF, 0x83, 0xB5, subReg, 0x00, 0x00 };
            if (sdev.WriteReport(req) <= 0) return null;

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 220)
            {
                var r = longDev.ReadReport(45);
                if (r == null || r.Length < 8) continue;
                if (r[0] == 0x11 && r[1] == 0xFF && r[2] == 0x83 && r[3] == 0xB5 && r[4] == subReg)
                {
                    int nameLen = Math.Min((int)r[5], Math.Max(0, r.Length - 6));
                    if (nameLen > 0)
                    {
                        string name = Encoding.ASCII.GetString(r, 6, nameLen).Trim('\0', ' ');
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            string up = name.ToUpperInvariant();
                            string devType = (up.Contains("G913") || up.Contains("G915") || up.Contains("KEYBOARD") || up.Contains("KEY"))
                                ? "keyboard" : "mouse";
                            return (name, devType);
                        }
                    }
                }
            }
        }
        catch { }
        return null;
    }

    public LogitechDeviceState? ProbeSingleReceiverSlot(int pid, int slot)
    {
        var hidList = NativeHid.Enumerate(LogitechVid, pid);
        var longIf = hidList.FirstOrDefault(d => d.UsagePage == 0xFF00 && d.Usage == 2);
        if (longIf == null) return null;

        lock (GetPathLock(longIf.Path))
        {
            CloseHidDevLocked(longIf.Path);
            using var dev = NativeHidHandle.Open(longIf.Path, out _);
            if (dev == null) return null;
            var st = ProbeDevice(dev, longIf.Path, pid, slot, longIf.ProductString, isReceiver: true);
            if (st != null)
                _lastKnownAwakeMeta[(pid, slot)] = (st.Name, st.DeviceType);
            return st;
        }
    }

    private LogitechDeviceState? ProbeDevice(NativeHidHandle dev, string path, int pid, int devIdx, string fallbackName, bool isReceiver)
    {
        dev.Drain(8);
        // Root ping (feat 0, func 1, ping data 0x00 0x00 0xAA)
        var (pingResp, _) = XferFast(dev, devIdx, 0, 1, new byte[] { 0x00, 0x00, 0xAA }, timeoutMs: isReceiver ? 180 : 150, drain: false);
        if (pingResp == null || pingResp.Length < 7) return null;

        int protoMajor = pingResp[4];
        int protoMinor = pingResp[5];
        if (protoMajor < 2) return null;

        var state = new LogitechDeviceState
        {
            Name = string.IsNullOrWhiteSpace(fallbackName) ? $"Logitech {pid:X4}" : fallbackName,
            Vid = LogitechVid,
            Pid = pid,
            DeviceIndex = devIdx,
            HidPath = path,
            ProtocolVersion = $"HID++ {protoMajor}.{protoMinor}",
            ConnectionType = isReceiver ? $"Lightspeed 接收器 (槽位 {devIdx})" : "USB 有线",
            IsSleeping = false,
        };

        // Enumerate feature set via 0x0001
        var (fsIdxResp, _) = XferFast(dev, devIdx, 0, 0, new byte[] { 0x00, 0x01 }, 150);
        if (fsIdxResp != null && fsIdxResp.Length >= 5 && fsIdxResp[4] > 0)
        {
            int fsIdx = fsIdxResp[4];
            state.Features[FeatFeatureSet] = fsIdx;
            var (cntResp, _) = XferFast(dev, devIdx, fsIdx, 0, ReadOnlySpan<byte>.Empty, 150);
            int count = (cntResp != null && cntResp.Length >= 5) ? Math.Min((int)cntResp[4], 64) : 0;
            for (int fi = 1; fi <= count; fi++)
            {
                var (idResp, _) = XferFast(dev, devIdx, fsIdx, 1, new[] { (byte)fi }, 120);
                if (idResp != null && idResp.Length >= 6)
                {
                    int fid = (idResp[4] << 8) | idResp[5];
                    if (fid != 0) state.Features[fid] = fi;
                }
            }
        }

        // Fallback direct lookup for key features if feature set was incomplete
        foreach (int wanted in new[] { FeatDeviceName, FeatUnifiedBattery, FeatBatteryStatus, FeatBatteryVoltage, FeatAdjustableDpi, FeatReportRate, FeatExtReportRate, FeatRgbEffects, FeatColorLedEffects, FeatPerKeyLightingV2, FeatBrightnessControl, FeatGKey })
        {
            if (state.Features.ContainsKey(wanted)) continue;
            var (r, _) = XferFast(dev, devIdx, 0, 0, new[] { (byte)(wanted >> 8), (byte)(wanted & 0xFF) }, 120);
            if (r != null && r.Length >= 5 && r[4] > 0)
                state.Features[wanted] = r[4];
        }

        // Device name & type (0x0005)
        if (state.Features.TryGetValue(FeatDeviceName, out int fnIdx))
        {
            var (lenR, _) = XferFast(dev, devIdx, fnIdx, 0, ReadOnlySpan<byte>.Empty, 140);
            int nameLen = (lenR != null && lenR.Length >= 5) ? Math.Min((int)lenR[4], 64) : 0;
            if (nameLen > 0)
            {
                var sb = new StringBuilder();
                for (int off = 0; off < nameLen; off += 16)
                {
                    var (chunkR, _) = XferFast(dev, devIdx, fnIdx, 1, new[] { (byte)off }, 140);
                    if (chunkR == null || chunkR.Length < 5) break;
                    int take = Math.Min(nameLen - off, chunkR.Length - 4);
                    sb.Append(Encoding.UTF8.GetString(chunkR, 4, take));
                }
                string realName = sb.ToString().Trim('\0', ' ');
                if (!string.IsNullOrWhiteSpace(realName)) state.Name = realName;
            }
            var (typeR, _) = XferFast(dev, devIdx, fnIdx, 2, ReadOnlySpan<byte>.Empty, 140);
            if (typeR != null && typeR.Length >= 5 && DeviceTypeMap.TryGetValue(typeR[4], out var dt))
                state.DeviceType = dt;
        }

        string nameUp = state.Name.ToUpperInvariant();
        if (G913Pids.Contains(pid) || nameUp.Contains("G913") || nameUp.Contains("G915") || nameUp.Contains("KEYBOARD"))
            state.DeviceType = "keyboard";
        else if (state.Features.ContainsKey(FeatAdjustableDpi))
            state.DeviceType = "mouse";

        ReadBattery(dev, state);
        ReadDpi(dev, state);
        ReadReportRate(dev, state);
        ReadRgbCapabilities(dev, state);
        if (state.Features.TryGetValue(FeatGKey, out int gkIdx))
        {
            var (gkR, _) = XferFast(dev, devIdx, gkIdx, 0, ReadOnlySpan<byte>.Empty, 140);
            if (gkR != null && gkR.Length >= 5) state.GKeyCount = gkR[4];
        }

        return state;
    }

    private void ReadBattery(NativeHidHandle dev, LogitechDeviceState state)
    {
        if (state.Features.TryGetValue(FeatUnifiedBattery, out int fi1004))
        {
            var (r, _) = XferFast(dev, state.DeviceIndex, fi1004, 1, ReadOnlySpan<byte>.Empty, 160);
            if (r != null && r.Length >= 7)
            {
                int pct = r[4];
                int status = r[6];
                if (pct is >= 0 and <= 100)
                {
                    state.BatteryPercent = pct;
                    state.BatteryStatus = status switch
                    {
                        1 or 2 => "充电中",
                        3 => "已充满",
                        _ => "电池供电",
                    };
                    state.BatteryFeature = "0x1004 Unified Battery";
                    return;
                }
            }
        }
        if (state.Features.TryGetValue(FeatBatteryStatus, out int fi1000))
        {
            var (r, _) = XferFast(dev, state.DeviceIndex, fi1000, 0, ReadOnlySpan<byte>.Empty, 160);
            if (r != null && r.Length >= 7 && r[4] <= 100)
            {
                state.BatteryPercent = r[4];
                state.BatteryStatus = r[6] switch
                {
                    1 or 2 => "充电中",
                    3 => "已充满",
                    _ => "电池供电",
                };
                state.BatteryFeature = "0x1000 Battery Status";
                return;
            }
        }
        if (state.Features.TryGetValue(FeatBatteryVoltage, out int fi1001))
        {
            var (r, _) = XferFast(dev, state.DeviceIndex, fi1001, 0, ReadOnlySpan<byte>.Empty, 160);
            if (r != null && r.Length >= 7)
            {
                int mv = (r[4] << 8) | r[5];
                int flags = r[6];
                if (mv is >= 3000 and <= 4500)
                {
                    state.BatteryVoltageMv = mv;
                    state.BatteryPercent = VoltageToPercent(mv);
                    bool chg = (flags & 0x80) != 0;
                    state.BatteryStatus = chg ? ((flags & 0x07) == 0 ? "已充满" : "充电中") : "电池供电";
                    state.BatteryFeature = "0x1001 Battery Voltage";
                }
            }
        }
    }

    private static int VoltageToPercent(int mv)
    {
        if (mv >= LipoCurve[0].Mv) return 100;
        if (mv <= LipoCurve[^1].Mv) return 0;
        for (int i = 0; i < LipoCurve.Length - 1; i++)
        {
            var (mvHi, pctHi) = LipoCurve[i];
            var (mvLo, pctLo) = LipoCurve[i + 1];
            if (mv <= mvHi && mv >= mvLo)
            {
                double t = (mv - mvLo) / (double)(mvHi - mvLo);
                return (int)Math.Round(pctLo + t * (pctHi - pctLo));
            }
        }
        return 50;
    }

    public bool RefreshBatteryOnly(LogitechDeviceState state)
    {
        if (state.Features.Count == 0 || string.IsNullOrEmpty(state.HidPath)) return false;
        lock (GetPathLock(state.HidPath))
        {
            var (dev, _, reused) = GetHidDevLocked(state.HidPath);
            if (dev == null) return false;
            try
            {
                ReadBattery(dev, state);
                return true;
            }
            finally
            {
                if (!reused) CloseHidDevLocked(state.HidPath);
            }
        }
    }

    private void ReadDpi(NativeHidHandle dev, LogitechDeviceState state)
    {
        if (!state.Features.TryGetValue(FeatAdjustableDpi, out int fi)) return;
        var (curR, _) = XferFast(dev, state.DeviceIndex, fi, 2, new byte[] { 0 }, 150);
        if (curR == null || curR.Length < 9) return;
        int curDpi = (curR[5] << 8) | curR[6];
        int defDpi = (curR[7] << 8) | curR[8];
        int minDpi = 100, maxDpi = 25600, step = 50;
        var (listR, _) = XferFast(dev, state.DeviceIndex, fi, 1, new byte[] { 0 }, 150);
        if (listR != null && listR.Length >= 11)
        {
            int v1 = (listR[5] << 8) | listR[6];
            int v2 = (listR[7] << 8) | listR[8];
            int v3 = (listR[9] << 8) | listR[10];
            if ((v2 & 0xE000) == 0xE000)
            {
                minDpi = v1;
                step = v2 & 0x1FFF;
                maxDpi = v3;
            }
        }
        state.Dpi = new DpiState
        {
            CurrentDpi = curDpi > 0 ? curDpi : 800,
            DefaultDpi = defDpi > 0 ? defDpi : 800,
            MinDpi = Math.Max(50, minDpi),
            MaxDpi = Math.Max(3200, maxDpi),
            Step = Math.Max(50, step),
        };
    }

    private void ReadReportRate(NativeHidHandle dev, LogitechDeviceState state)
    {
        if (state.Features.TryGetValue(FeatExtReportRate, out int fiExt))
        {
            var (rList, _) = XferFast(dev, state.DeviceIndex, fiExt, 1, ReadOnlySpan<byte>.Empty, 150);
            if (rList != null && rList.Length >= 6)
            {
                int mask = (rList[4] << 8) | rList[5];
                foreach (var kv in ExtRateTable)
                    if ((mask & (1 << kv.Key)) != 0) state.SupportedReportRates.Add(kv.Value);
            }
            var (rCur, _) = XferFast(dev, state.DeviceIndex, fiExt, 2, ReadOnlySpan<byte>.Empty, 150);
            if (rCur != null && rCur.Length >= 5 && ExtRateTable.TryGetValue(rCur[4], out int hz))
                state.ReportRateHz = hz;
            return;
        }
        if (state.Features.TryGetValue(FeatReportRate, out int fiStd))
        {
            var (rList, _) = XferFast(dev, state.DeviceIndex, fiStd, 0, ReadOnlySpan<byte>.Empty, 150);
            if (rList != null && rList.Length >= 5)
            {
                int mask = rList[4];
                foreach (int ms in new[] { 8, 4, 2, 1 })
                    if ((mask & (1 << (ms - 1))) != 0) state.SupportedReportRates.Add(1000 / ms);
            }
            var (rCur, _) = XferFast(dev, state.DeviceIndex, fiStd, 1, ReadOnlySpan<byte>.Empty, 150);
            if (rCur != null && rCur.Length >= 5 && rCur[4] > 0)
                state.ReportRateHz = 1000 / rCur[4];
        }
    }

    private void ReadRgbCapabilities(NativeHidHandle dev, LogitechDeviceState state)
    {
        bool supportsPerKey = state.Features.ContainsKey(FeatPerKeyLightingV2);
        if (state.Features.TryGetValue(FeatRgbEffects, out int fi71))
        {
            var cap = new RgbCapabilities { FeatureId = FeatRgbEffects, SupportsWave = true, SupportsPerKey = supportsPerKey };
            var (rCnt, _) = XferFast(dev, state.DeviceIndex, fi71, 0, ReadOnlySpan<byte>.Empty, 150);
            int cnt = (rCnt != null && rCnt.Length >= 5) ? Math.Min((int)rCnt[4], 6) : 2;
            for (int zi = 0; zi < cnt; zi++)
            {
                cap.Zones.Add(new RgbZoneInfo
                {
                    ZoneIndex = zi,
                    Name = zi == 0 ? "主键盘背光区" : (zi == 1 ? "Logo / 顶部功能区" : $"灯区 {zi}"),
                    LocationId = zi + 1,
                });
            }
            state.Rgb = cap;
            return;
        }
        if (state.Features.TryGetValue(FeatColorLedEffects, out int fi70))
        {
            var cap = new RgbCapabilities { FeatureId = FeatColorLedEffects, SupportsWave = false, SupportsPerKey = supportsPerKey };
            var (rCnt, _) = XferFast(dev, state.DeviceIndex, fi70, 0, ReadOnlySpan<byte>.Empty, 150);
            int cnt = (rCnt != null && rCnt.Length >= 5) ? Math.Min((int)rCnt[4], 6) : 1;
            for (int zi = 0; zi < cnt; zi++)
            {
                var (rInfo, _) = XferFast(dev, state.DeviceIndex, fi70, 1, new[] { (byte)zi }, 140);
                int loc = (rInfo != null && rInfo.Length >= 7) ? ((rInfo[5] << 8) | rInfo[6]) : (zi + 1);
                cap.Zones.Add(new RgbZoneInfo
                {
                    ZoneIndex = zi,
                    LocationId = loc,
                    Name = RgbLocationNames.TryGetValue(loc, out var zn) ? zn : $"灯区 {zi}",
                });
            }
            state.Rgb = cap;
        }
    }

    public (bool Ok, string Message) SetDpi(LogitechDeviceState state, int dpi)
    {
        if (!state.Features.TryGetValue(FeatAdjustableDpi, out int fi))
            return (false, $"{state.Name} 不支持 HID++ DPI 调节");
        int clamped = Math.Clamp(dpi, state.Dpi?.MinDpi ?? 100, state.Dpi?.MaxDpi ?? 25600);
        lock (GetPathLock(state.HidPath))
        {
            var (dev, err, reused) = GetHidDevLocked(state.HidPath);
            if (dev == null) return (false, err ?? "无法打开 HID 接口");
            try
            {
                var (r, e) = XferFast(dev, state.DeviceIndex, fi, 3, new byte[] { 0, (byte)(clamped >> 8), (byte)(clamped & 0xFF) }, 220, drain: true);
                if (r == null) return (false, $"DPI 写入失败: {e}");
                if (state.Dpi != null) state.Dpi.CurrentDpi = clamped;
                return (true, $"已将 {state.Name} DPI 设置为 {clamped}");
            }
            finally { if (!reused) CloseHidDevLocked(state.HidPath); }
        }
    }

    public (bool Ok, string Message) SetReportRate(LogitechDeviceState state, int hz)
    {
        lock (GetPathLock(state.HidPath))
        {
            var (dev, err, reused) = GetHidDevLocked(state.HidPath);
            if (dev == null) return (false, err ?? "无法打开 HID 接口");
            try
            {
                if (state.Features.TryGetValue(FeatExtReportRate, out int fiExt))
                {
                    var match = ExtRateTable.FirstOrDefault(kv => kv.Value == hz);
                    if (match.Value != hz) return (false, $"不支持 {hz} Hz");
                    var (r, e) = XferFast(dev, state.DeviceIndex, fiExt, 3, new[] { (byte)match.Key }, 220, drain: true);
                    if (r == null) return (false, $"回报率写入失败: {e}");
                    state.ReportRateHz = hz;
                    return (true, $"已设为 {hz} Hz");
                }
                if (state.Features.TryGetValue(FeatReportRate, out int fiStd))
                {
                    byte ms = (byte)Math.Clamp(1000 / Math.Max(125, hz), 1, 8);
                    var (r, e) = XferFast(dev, state.DeviceIndex, fiStd, 2, new[] { ms }, 220, drain: true);
                    if (r == null) return (false, $"回报率写入失败: {e}");
                    state.ReportRateHz = hz;
                    return (true, $"已设为 {hz} Hz");
                }
                return (false, $"{state.Name} 不支持回报率调节");
            }
            finally { if (!reused) CloseHidDevLocked(state.HidPath); }
        }
    }

    // ---- Hardware Master PWM Brightness (0x8040) ----
    private (int? Fi, bool ConfirmedUnsupported) ResolveBrightnessFeatLocked(NativeHidHandle dev, LogitechDeviceState state)
    {
        var dk = (state.Pid, state.DeviceIndex);
        if (state.Features.TryGetValue(FeatBrightnessControl, out int existing) && existing > 0)
        {
            _brightnessFeatIdx[dk] = existing;
            return (existing, false);
        }
        if (_brightnessFeatIdx.TryGetValue(dk, out var cached))
            return (cached, cached == null);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            var (r, err) = XferFast(dev, state.DeviceIndex, 0, 0, new byte[] { 0x80, 0x40 }, 280);
            if (r != null && r.Length >= 5)
            {
                int fi = r[4];
                if (fi > 0)
                {
                    state.Features[FeatBrightnessControl] = fi;
                    _brightnessFeatIdx[dk] = fi;
                    return (fi, false);
                }
                _brightnessFeatIdx[dk] = null;
                return (null, true);
            }
            if (err != null && (err.Contains("异常") || err.Contains("失败"))) return (null, false);
            if (attempt < 2) Thread.Sleep(25);
        }
        return (null, false);
    }

    private int? GetHwBrightnessLocked(NativeHidHandle dev, LogitechDeviceState state, int fi40, int timeoutMs = 220)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var (r, err) = XferFast(dev, state.DeviceIndex, fi40, 1, ReadOnlySpan<byte>.Empty, timeoutMs);
            if (r != null && r.Length >= 6) return (r[4] << 8) | r[5];
            if (err != null && (err.Contains("异常") || err.Contains("失败"))) return null;
            if (attempt == 0 && (err == "响应超时" || (err?.Contains("0x08") ?? false)))
            {
                Thread.Sleep(15);
                continue;
            }
            break;
        }
        return null;
    }

    private (bool Ok, bool GotReply) SetHwBrightnessLocked(NativeHidHandle dev, LogitechDeviceState state, int fi40, int level, int timeoutMs = 280, int retries = 3)
    {
        int clamped = Math.Clamp(level, 0, 100);
        byte[] payload = { (byte)(clamped >> 8), (byte)(clamped & 0xFF) };
        bool gotReply = false;
        for (int attempt = 0; attempt < Math.Max(1, retries); attempt++)
        {
            var (r, err) = XferFast(dev, state.DeviceIndex, fi40, 2, payload, timeoutMs);
            if (r != null) return (true, true);
            if (err?.Contains("错误码") == true) gotReply = true;
            if (err != null && (err.Contains("异常") || err.Contains("失败"))) return (false, gotReply);
            if (attempt + 1 < retries && (err == "响应超时" || (err?.Contains("0x08") ?? false)))
            {
                Thread.Sleep(18);
                continue;
            }
            break;
        }
        return (false, gotReply);
    }

    public bool RestoreHwBrightnessIfDimmed(LogitechDeviceState state, int timeoutMs = 250)
    {
        if (string.IsNullOrEmpty(state.HidPath) || !WasHwDimmed(state)) return false;
        lock (GetPathLock(state.HidPath))
        {
            var (dev, _, _) = GetHidDevLocked(state.HidPath);
            if (dev == null) return false;
            var (fi40, unsup) = ResolveBrightnessFeatLocked(dev, state);
            if (fi40 == null)
            {
                if (unsup) ClearHwDimmedFlags(state);
                return false;
            }
            var (ok, _) = SetHwBrightnessLocked(dev, state, fi40.Value, SavedBrightnessFor(state), timeoutMs, 3);
            if (ok) ClearHwDimmedFlags(state);
            return ok;
        }
    }

    public bool CheckIfHwLit(LogitechDeviceState state, int timeoutMs = 180)
    {
        if (string.IsNullOrEmpty(state.HidPath)) return false;
        lock (GetPathLock(state.HidPath))
        {
            var (dev, _, reused) = GetHidDevLocked(state.HidPath);
            if (dev == null) return false;
            try
            {
                var (fi40, _) = ResolveBrightnessFeatLocked(dev, state);
                if (fi40 == null) return false;
                int? cur = GetHwBrightnessLocked(dev, state, fi40.Value, timeoutMs);
                return cur.HasValue && cur.Value > 0;
            }
            finally { if (!reused) CloseHidDevLocked(state.HidPath); }
        }
    }

    // ---- 0x8081 Fast Per-Key Frame Builder & Commit ----
    public sealed record PerKeyFrame(int FuncId, byte[] Payload, List<(byte Led, byte R, byte G, byte B)> Items);

    public static List<PerKeyFrame> Build0x8081FastFrames(
        IReadOnlyDictionary<string, string> keyColors, int brightness, HashSet<byte>? invalidLeds)
    {
        var colorGroups = new Dictionary<(byte R, byte G, byte B), List<byte>>();
        var seen = new HashSet<byte>();

        foreach (var kv in keyColors)
        {
            if (!G913Layout.KeyCodeToLedId.TryGetValue(kv.Key, out byte led)) continue;
            if (led is 0x00 or 0xFF || (invalidLeds?.Contains(led) ?? false) || !seen.Add(led)) continue;
            var (r, g, b) = G913Layout.ParseHex(kv.Value);
            var rgb = G913Layout.ScaleBrightness(r, g, b, brightness);
            if (!colorGroups.TryGetValue(rgb, out var list))
                colorGroups[rgb] = list = new List<byte>();
            list.Add(led);
        }

        var frames = new List<PerKeyFrame>();
        var singles = new List<(byte Led, byte R, byte G, byte B)>();

        foreach (var (rgb, leds) in colorGroups)
        {
            leds.Sort();
            if (leds.Count >= 2)
            {
                for (int i = 0; i < leds.Count; i += 13)
                {
                    int take = Math.Min(13, leds.Count - i);
                    var buf = new byte[16];
                    buf[0] = rgb.R; buf[1] = rgb.G; buf[2] = rgb.B;
                    var items = new List<(byte, byte, byte, byte)>(take);
                    for (int j = 0; j < take; j++)
                    {
                        byte lb = leds[i + j];
                        buf[3 + j] = lb;
                        items.Add((lb, rgb.R, rgb.G, rgb.B));
                    }
                    frames.Add(new PerKeyFrame(6, buf, items));
                }
            }
            else
            {
                singles.Add((leds[0], rgb.R, rgb.G, rgb.B));
            }
        }

        for (int i = 0; i < singles.Count; i += 4)
        {
            int take = Math.Min(4, singles.Count - i);
            var buf = new byte[16];
            var items = new List<(byte, byte, byte, byte)>(take);
            for (int j = 0; j < take; j++)
            {
                var it = singles[i + j];
                buf[j * 4] = it.Led;
                buf[j * 4 + 1] = it.R;
                buf[j * 4 + 2] = it.G;
                buf[j * 4 + 3] = it.B;
                items.Add(it);
            }
            frames.Add(new PerKeyFrame(1, buf, items));
        }
        return frames;
    }

    private (bool Ok, string? Err) InitDirectRgbLocked(NativeHidHandle dev, LogitechDeviceState state, bool forceInit)
    {
        var dk = (state.Pid, state.DeviceIndex);
        if (!state.Features.TryGetValue(FeatRgbEffects, out int fi71)) return (true, null);

        byte[]? rMode = null;
        string? errMode = null;
        int maxTries = forceInit ? 3 : 1;
        for (int attempt = 0; attempt < maxTries; attempt++)
        {
            (rMode, errMode) = XferFast(dev, state.DeviceIndex, fi71, 5, new byte[] { 1, 3, 5 }, forceInit ? 320 : 140);
            if (rMode != null) break;
            if (errMode != null && (errMode.Contains("异常") || errMode.Contains("失败")))
            {
                SwRgbReady.Remove(dk);
                return (false, errMode);
            }
            if (attempt + 1 < maxTries) Thread.Sleep(25);
        }
        if (rMode == null)
        {
            SwRgbReady.Remove(dk);
            return (false, errMode ?? "0x8071 模式切换超时");
        }

        if (forceInit || !SwRgbReady.Contains(dk))
        {
            var zones = (state.Rgb?.Zones.Count > 0) ? state.Rgb.Zones.Select(z => z.ZoneIndex) : new[] { 0, 1 };
            foreach (int zi in zones)
            {
                var pDirect = new byte[16];
                pDirect[0] = (byte)zi;
                pDirect[12] = 1;
                for (int t = 0; t < 2; t++)
                {
                    var (rz, ez) = XferFast(dev, state.DeviceIndex, fi71, 1, pDirect, 220);
                    if (rz != null) break;
                    if (ez != null && (ez.Contains("异常") || ez.Contains("失败"))) break;
                    if (t == 0) Thread.Sleep(15);
                }
            }
        }
        SwRgbReady.Add(dk);
        return (true, null);
    }

    private (byte[]? Resp, string? Err) Commit0x8081Locked(NativeHidHandle dev, LogitechDeviceState state, int fi81, int timeoutMs = 160, int retries = 3)
    {
        var dk = (state.Pid, state.DeviceIndex);
        double since = MonoSec() - _lastCommitTs.GetValueOrDefault(dk, 0.0);
        if (since < 0.018) Thread.Sleep((int)Math.Ceiling((0.018 - since) * 1000));

        byte[]? rEnd = null;
        string? errEnd = null;
        var zeros = new byte[16];
        for (int attempt = 0; attempt < Math.Max(1, retries); attempt++)
        {
            (rEnd, errEnd) = XferFast(dev, state.DeviceIndex, fi81, 7, zeros, timeoutMs);
            if (rEnd != null)
            {
                _lastCommitTs[dk] = MonoSec();
                return (rEnd, null);
            }
            if (errEnd != null && (errEnd.Contains("异常") || errEnd.Contains("失败"))) return (null, errEnd);
            if (attempt + 1 < retries && (errEnd == "响应超时" || (errEnd?.Contains("0x08") ?? false)))
            {
                Thread.Sleep(18);
                continue;
            }
            break;
        }
        return (rEnd, errEnd);
    }

    public (bool Ok, string Message) ApplyPerKeyLighting(
        LogitechDeviceState state, IReadOnlyDictionary<string, string> keyColors,
        int brightness = 100, bool forceInit = true, bool keepHandleOpen = true)
    {
        if (!state.Features.TryGetValue(FeatPerKeyLightingV2, out int fi81))
            return (false, $"{state.Name} 不支持 0x8081 单键独立背光");

        var invalidLeds = GetInvalidLeds(state);
        var frames = Build0x8081FastFrames(keyColors, brightness, invalidLeds);
        if (frames.Count == 0) return (false, "没有可下发的键位颜色数据");

        var dk = (state.Pid, state.DeviceIndex);
        int frameTimeout = forceInit ? 200 : 120;
        int maxChunkAttempts = forceInit ? 3 : 2;

        lock (GetPathLock(state.HidPath))
        {
            if (!forceInit && HwLightsOff.Contains(dk))
                return (false, "键盘处于自动熄灯休眠中，忽略残余灯效帧");

            var (dev, openErr, reused) = GetHidDevLocked(state.HidPath);
            if (dev == null) return (false, openErr ?? "无法打开 HID 接口");

            bool ioBroken = false;
            try
            {
                try { dev.Drain(reused && !forceInit ? 4 : 12); }
                catch { ioBroken = true; }

                if (ioBroken)
                {
                    CloseHidDevLocked(state.HidPath);
                    (dev, openErr, _) = GetHidDevLocked(state.HidPath);
                    if (dev == null) return (false, openErr ?? "无法重新打开 HID 接口");
                    ioBroken = false;
                }

                if ((forceInit || !SwRgbReady.Contains(dk)) && state.Features.ContainsKey(FeatRgbEffects))
                {
                    var (okMode, errMode) = InitDirectRgbLocked(dev, state, forceInit);
                    if (!okMode)
                    {
                        if (errMode != null && (errMode.Contains("异常") || errMode.Contains("失败")))
                            ioBroken = true;
                        if (forceInit) return (false, $"灯光模式初始化失败: {errMode}");
                    }
                }

                int sent = 0, failedChunks = 0;
                foreach (var frame in frames)
                {
                    bool chunkDone = false;
                    for (int attempt = 0; attempt < maxChunkAttempts; attempt++)
                    {
                        var (r, err) = XferFast(dev, state.DeviceIndex, fi81, frame.FuncId, frame.Payload, frameTimeout);
                        if (r != null) { sent++; chunkDone = true; break; }
                        if (err != null && (err.Contains("异常") || err.Contains("失败"))) { ioBroken = true; break; }
                        if (err?.Contains("0x08") == true) { Thread.Sleep(15); continue; }
                        if (err?.Contains("错误码") == true)
                        {
                            int subOk = 0;
                            foreach (var it in frame.Items)
                            {
                                var one = new byte[16];
                                one[0] = it.Led; one[1] = it.R; one[2] = it.G; one[3] = it.B;
                                for (int stry = 0; stry < 2; stry++)
                                {
                                    var (r1, e1) = XferFast(dev, state.DeviceIndex, fi81, 1, one, frameTimeout);
                                    if (r1 != null) { sent++; subOk++; break; }
                                    if (e1?.Contains("0x02") == true) { invalidLeds.Add(it.Led); break; }
                                    if (e1 != null && (e1.Contains("异常") || e1.Contains("失败"))) { ioBroken = true; break; }
                                    if (stry == 0 && (e1 == "响应超时" || (e1?.Contains("0x08") ?? false))) { Thread.Sleep(15); continue; }
                                    break;
                                }
                                if (ioBroken) break;
                            }
                            chunkDone = subOk > 0 || !ioBroken;
                            break;
                        }
                        if (attempt + 1 < maxChunkAttempts) Thread.Sleep(15);
                    }
                    if (ioBroken) break;
                    if (!chunkDone)
                    {
                        failedChunks++;
                        if (failedChunks >= 2) { ioBroken = true; break; }
                    }
                }

                if (ioBroken && sent == 0)
                {
                    SwRgbReady.Remove(dk);
                    return (false, "设备无响应或已休眠");
                }

                var (rEnd, errEnd) = Commit0x8081Locked(dev, state, fi81, forceInit ? 180 : 120, forceInit ? 3 : 2);
                if (errEnd != null && (errEnd.Contains("异常") || errEnd.Contains("失败"))) ioBroken = true;

                // Atomic post-commit 0x8040 brightness restore
                bool hwBOk = true;
                if (forceInit && sent > 0 && !ioBroken)
                {
                    var (fi40, unsup) = ResolveBrightnessFeatLocked(dev, state);
                    bool wasDimmed = WasHwDimmed(state) || HwLightsOff.Contains(dk);
                    if (fi40 != null)
                    {
                        if (wasDimmed)
                        {
                            var (okB, _) = SetHwBrightnessLocked(dev, state, fi40.Value, SavedBrightnessFor(state), 350, 4);
                            hwBOk = okB;
                            if (okB) ClearHwDimmedFlags(state);
                        }
                        else if (brightness > 0)
                        {
                            int? curB = GetHwBrightnessLocked(dev, state, fi40.Value, 250);
                            if (curB.HasValue)
                            {
                                if (curB.Value == 0)
                                {
                                    var (okB, _) = SetHwBrightnessLocked(dev, state, fi40.Value, SavedBrightnessFor(state), 350, 4);
                                    hwBOk = okB;
                                    if (okB) ClearHwDimmedFlags(state);
                                }
                                else
                                {
                                    _savedHwBrightness[dk] = curB.Value;
                                }
                            }
                        }
                    }
                    else if (unsup) ClearHwDimmedFlags(state);
                    else if (wasDimmed) hwBOk = false;
                }

                if (sent > 0 && rEnd != null && failedChunks == 0 && hwBOk)
                {
                    SwRgbReady.Add(dk);
                    HwLightsOff.Remove(dk);
                    return (true, $"已向 {state.Name} 下发 {keyColors.Count} 颗按键独立背光（{sent} 帧）");
                }
                if (sent > 0 && !forceInit && rEnd != null)
                {
                    SwRgbReady.Add(dk);
                    return (true, $"已向 {state.Name} 下发 {keyColors.Count} 颗按键独立背光（{sent} 帧）");
                }
                SwRgbReady.Remove(dk);
                return (false, $"单键背光下发不完整（failed={failedChunks}, f7={errEnd}, hw_b={hwBOk}）");
            }
            finally
            {
                if (ioBroken || !keepHandleOpen) CloseHidDevLocked(state.HidPath);
            }
        }
    }

    public bool TurnOffKeyboardLighting(LogitechDeviceState state)
    {
        var dk = (state.Pid, state.DeviceIndex);
        if (string.IsNullOrEmpty(state.HidPath))
        {
            LastOffUnreachable[dk] = true;
            return false;
        }
        var invalidLeds = GetInvalidLeds(state);
        var blackLeds = G913Layout.AllValidG913BlackLeds.Where(id => !invalidLeds.Contains(id)).ToArray();

        lock (GetPathLock(state.HidPath))
        {
            var (dev, _, _) = GetHidDevLocked(state.HidPath);
            if (dev == null) { LastOffUnreachable[dk] = true; return false; }

            bool hwDimOk = false, allChunksOk = false, f7Ok = false, zoneOffOk = false, gotAnyReply = false, ioBroken = false;
            try
            {
                try { dev.Drain(8); } catch { ioBroken = true; }
                if (ioBroken)
                {
                    CloseHidDevLocked(state.HidPath);
                    (dev, _, _) = GetHidDevLocked(state.HidPath);
                    if (dev == null) { LastOffUnreachable[dk] = true; return false; }
                    ioBroken = false;
                }

                // Step 1: 0x8040 setBrightness(0)
                var (fi40, _) = ResolveBrightnessFeatLocked(dev, state);
                if (fi40 != null)
                {
                    int? curB = GetHwBrightnessLocked(dev, state, fi40.Value, 220);
                    if (curB.HasValue)
                    {
                        gotAnyReply = true;
                        if (curB.Value > 0) _savedHwBrightness[dk] = curB.Value;
                        else if (!_savedHwBrightness.ContainsKey(dk)) _savedHwBrightness[dk] = 100;
                    }
                    else if (!_savedHwBrightness.ContainsKey(dk)) _savedHwBrightness[dk] = 100;

                    var (okDim, dimReply) = SetHwBrightnessLocked(dev, state, fi40.Value, 0, 300, 3);
                    if (dimReply) gotAnyReply = true;
                    if (okDim)
                    {
                        hwDimOk = true;
                        HwDimmedByUs.Add(dk);
                        HwLightsOff.Add(dk);
                    }
                }

                // Step 2: 0x8081 all-black zeroing
                if (state.Features.TryGetValue(FeatPerKeyLightingV2, out int fi81) && (hwDimOk || fi40 == null || gotAnyReply))
                {
                    int totalChunks = (blackLeds.Length + 12) / 13;
                    int chunksOk = 0, failedChunks = 0;
                    for (int i = 0; i < blackLeds.Length; i += 13)
                    {
                        int take = Math.Min(13, blackLeds.Length - i);
                        var buf = new byte[16];
                        for (int j = 0; j < take; j++) buf[3 + j] = blackLeds[i + j];
                        bool sent = false;
                        for (int attempt = 0; attempt < 3; attempt++)
                        {
                            var (r, e) = XferFast(dev, state.DeviceIndex, fi81, 6, buf, 180);
                            if (r != null) { gotAnyReply = true; sent = true; break; }
                            if (e?.Contains("错误码") == true) gotAnyReply = true;
                            if (e != null && (e.Contains("异常") || e.Contains("失败"))) { ioBroken = true; break; }
                            if (e?.Contains("0x08") == true) { Thread.Sleep(16); continue; }
                            if (e?.Contains("0x02") == true)
                            {
                                for (int j = 0; j < take; j++)
                                {
                                    var one = new byte[16]; one[0] = blackLeds[i + j];
                                    var (r1, e1) = XferFast(dev, state.DeviceIndex, fi81, 1, one, 160);
                                    if (r1 != null) gotAnyReply = true;
                                    else if (e1?.Contains("0x02") == true) { gotAnyReply = true; invalidLeds.Add(blackLeds[i + j]); }
                                    else if (e1 != null && (e1.Contains("异常") || e1.Contains("失败"))) { ioBroken = true; break; }
                                }
                                sent = !ioBroken;
                                break;
                            }
                            if (attempt < 2) Thread.Sleep(15);
                        }
                        if (ioBroken) break;
                        if (sent) chunksOk++;
                        else if (++failedChunks >= 2) break;
                    }
                    allChunksOk = chunksOk == totalChunks && !ioBroken;
                    if (chunksOk > 0 && !ioBroken)
                    {
                        var (rEnd, errEnd) = Commit0x8081Locked(dev, state, fi81, 180, 3);
                        if (rEnd != null) { gotAnyReply = true; f7Ok = true; }
                        else if (errEnd?.Contains("错误码") == true) gotAnyReply = true;
                    }
                }

                // Step 3: 25ms pause + 0x8071 f1 OFF across zones 0,1,2
                if (!ioBroken && state.Features.TryGetValue(FeatRgbEffects, out int fi71) && (hwDimOk || gotAnyReply))
                {
                    if (f7Ok) Thread.Sleep(25);
                    var zSet = new SortedSet<int> { 0, 1 };
                    if (state.Rgb?.Zones != null) foreach (var z in state.Rgb.Zones) zSet.Add(z.ZoneIndex);
                    if (G913Pids.Contains(state.Pid) || (state.Name ?? "").Contains("G913", StringComparison.OrdinalIgnoreCase))
                        zSet.Add(2);

                    int zOk = 0;
                    foreach (int zi in zSet)
                    {
                        var offBuf = new byte[16]; offBuf[0] = (byte)zi;
                        for (int t = 0; t < 2; t++)
                        {
                            var (rz, ez) = XferFast(dev, state.DeviceIndex, fi71, 1, offBuf, 180);
                            if (rz != null) { gotAnyReply = true; zOk++; break; }
                            if (ez?.Contains("错误码") == true)
                            {
                                gotAnyReply = true;
                                if (ez.Contains("0x08") && t == 0) { Thread.Sleep(16); continue; }
                                break;
                            }
                            if (ez != null && (ez.Contains("异常") || ez.Contains("失败"))) { ioBroken = true; break; }
                            if (t == 0) Thread.Sleep(15);
                        }
                        if (ioBroken) break;
                    }
                    zoneOffOk = zOk > 0;
                }

                // Step 4: Re-confirm 0x8040 setBrightness(0)
                if (fi40 != null && !ioBroken && (hwDimOk || zoneOffOk))
                {
                    var (okB2, _) = SetHwBrightnessLocked(dev, state, fi40.Value, 0, 220, 2);
                    if (okB2)
                    {
                        hwDimOk = true;
                        HwDimmedByUs.Add(dk);
                        HwLightsOff.Add(dk);
                    }
                }

                LastOffUnreachable[dk] = !gotAnyReply;
                bool ok = state.Features.ContainsKey(FeatPerKeyLightingV2)
                    ? (hwDimOk || (allChunksOk && f7Ok))
                    : (hwDimOk || zoneOffOk);
                if (ok)
                {
                    HwLightsOff.Add(dk);
                    SwRgbReady.Remove(dk);
                }
                return ok;
            }
            finally
            {
                CloseHidDevLocked(state.HidPath);
            }
        }
    }

    public bool KeepWiredKeyboardOff(LogitechDeviceState state)
    {
        if (IsReceiverPid(state.Pid) || string.IsNullOrEmpty(state.HidPath)) return false;
        var dk = (state.Pid, state.DeviceIndex);
        lock (GetPathLock(state.HidPath))
        {
            if (!HwLightsOff.Contains(dk)) return false;
            var (dev, _, reused) = GetHidDevLocked(state.HidPath);
            if (dev == null) return false;
            try
            {
                bool okAny = false;
                if (state.Features.TryGetValue(FeatRgbEffects, out int fi71))
                {
                    for (int zi = 0; zi <= 2; zi++)
                    {
                        var buf = new byte[16]; buf[0] = (byte)zi;
                        var (rz, _) = XferFast(dev, state.DeviceIndex, fi71, 1, buf, 140);
                        if (rz != null) okAny = true;
                    }
                }
                var (fi40, _) = ResolveBrightnessFeatLocked(dev, state);
                if (fi40 != null)
                {
                    var (okB, _) = SetHwBrightnessLocked(dev, state, fi40.Value, 0, 180, 1);
                    if (okB) okAny = true;
                }
                return okAny;
            }
            finally { if (!reused) CloseHidDevLocked(state.HidPath); }
        }
    }

    public (bool Ok, string Message) ApplyZoneLighting(
        LogitechDeviceState state, string mode, string colorHex, int brightness,
        int periodMs, int waveDirection, int zoneIndex, string reactiveColorHex = "#FFFFFF")
    {
        var dk = (state.Pid, state.DeviceIndex);
        HwLightsOff.Remove(dk);
        RestoreHwBrightnessIfDimmed(state);

        var (r0, g0, b0) = G913Layout.ParseHex(colorHex);
        var (r, g, b) = G913Layout.ScaleBrightness(r0, g0, b0, brightness);
        int clampedPeriod = Math.Clamp(periodMs, 400, 20000);
        var zones = zoneIndex >= 0
            ? new List<int> { zoneIndex }
            : (state.Rgb?.Zones.Count > 0 ? state.Rgb.Zones.Select(z => z.ZoneIndex).ToList() : new List<int> { 0, 1 });

        lock (GetPathLock(state.HidPath))
        {
            var (dev, err, _) = GetHidDevLocked(state.HidPath);
            if (dev == null) return (false, err ?? "无法打开 HID 接口");
            try
            {
                dev.Drain(6);
                if (state.Features.TryGetValue(FeatRgbEffects, out int fi71))
                {
                    XferFast(dev, state.DeviceIndex, fi71, 5, new byte[] { 1, 3, 5 }, 240);
                    int okCount = 0;
                    foreach (int zi in zones)
                    {
                        var p = new byte[16];
                        p[0] = (byte)zi;
                        switch (mode)
                        {
                            case "off":
                                p[1] = 0;
                                break;
                            case "static":
                                p[1] = 1; p[2] = r; p[3] = g; p[4] = b;
                                break;
                            case "cycle":
                                p[1] = 3;
                                p[7] = (byte)(clampedPeriod >> 8); p[8] = (byte)(clampedPeriod & 0xFF);
                                p[9] = (byte)Math.Clamp(brightness, 1, 100);
                                break;
                            case "wave":
                                p[1] = 4;
                                p[6] = (byte)(clampedPeriod & 0xFF);
                                p[7] = (byte)(waveDirection == 1 ? 1 : (waveDirection == 2 ? 6 : 3));
                                p[8] = (byte)Math.Clamp(brightness, 1, 100);
                                p[9] = (byte)(clampedPeriod >> 8);
                                break;
                            case "breathing":
                                p[1] = 2; p[2] = r; p[3] = g; p[4] = b;
                                p[5] = (byte)(clampedPeriod >> 8); p[6] = (byte)(clampedPeriod & 0xFF);
                                p[8] = (byte)Math.Clamp(brightness, 1, 100);
                                break;
                            default: // echo / fallback static
                                p[1] = 1; p[2] = r; p[3] = g; p[4] = b;
                                break;
                        }
                        var (res, _) = XferFast(dev, state.DeviceIndex, fi71, 1, p, 220);
                        if (res != null) okCount++;
                    }
                    SwRgbReady.Remove(dk);
                    return okCount > 0
                        ? (true, $"已向 {state.Name} 应用分区灯效 ({mode})")
                        : (false, $"{state.Name} 灯效写入无响应");
                }

                if (state.Features.TryGetValue(FeatColorLedEffects, out int fi70))
                {
                    int eff = ModeTo8070Effect.GetValueOrDefault(mode, 1);
                    int okCount = 0;
                    foreach (int zi in zones)
                    {
                        var p = new byte[16];
                        p[0] = (byte)zi; p[1] = (byte)eff; p[2] = r; p[3] = g; p[4] = b;
                        p[5] = (byte)(clampedPeriod >> 8); p[6] = (byte)(clampedPeriod & 0xFF);
                        var (res, _) = XferFast(dev, state.DeviceIndex, fi70, 3, p, 220);
                        if (res != null) okCount++;
                    }
                    return okCount > 0
                        ? (true, $"已向 {state.Name} 应用灯效 ({mode})")
                        : (false, $"{state.Name} 0x8070 灯效写入无响应");
                }
                return (false, $"{state.Name} 不支持 RGB 灯光控制");
            }
            finally { CloseHidDevLocked(state.HidPath); }
        }
    }

    public (bool Ok, string Message) ReleaseLightingControl(LogitechDeviceState state)
    {
        var dk = (state.Pid, state.DeviceIndex);
        SwRgbReady.Remove(dk);
        HwLightsOff.Remove(dk);
        RestoreHwBrightnessIfDimmed(state);

        lock (GetPathLock(state.HidPath))
        {
            var (dev, err, _) = GetHidDevLocked(state.HidPath);
            if (dev == null) return (false, err ?? "无法打开 HID 接口");
            try
            {
                if (state.Features.TryGetValue(FeatRgbEffects, out int fi71))
                    XferFast(dev, state.DeviceIndex, fi71, 5, new byte[] { 0, 3, 5 }, 220);
                return (true, $"已释放 {state.Name} 灯光控制权（恢复板载模式）");
            }
            finally { CloseHidDevLocked(state.HidPath); }
        }
    }

    public void Dispose() => CloseCachedHandle(null);
}

/// <summary>
/// Listens on Lightspeed receiver Col01 (UsagePage 0xFF00 Usage 1) for async 0x41 wake/sleep packets.
/// </summary>
public sealed class LogitechReceiverWakeListener : IDisposable
{
    private readonly LogitechHidppService _client;
    private readonly Action<int, int> _onSlotWoke;
    private readonly Action<int, int> _onSlotSlept;
    private readonly object _lock = new();
    private CancellationTokenSource _cts = new();
    private readonly Dictionary<int, Thread> _threads = new();
    private HashSet<int> _watchedPids = new();
    private readonly Dictionary<(int Pid, int Slot), bool> _slotOnline = new();
    private readonly Dictionary<(int Pid, int Slot), double> _lastWakeEmit = new();

    public LogitechReceiverWakeListener(LogitechHidppService client, Action<int, int> onSlotWoke, Action<int, int> onSlotSlept)
    {
        _client = client;
        _onSlotWoke = onSlotWoke;
        _onSlotSlept = onSlotSlept;
    }

    public void UpdateReceivers(IEnumerable<LogitechDeviceState> states)
    {
        var pids = new HashSet<int>(states.Where(s => LogitechHidppService.IsReceiverPid(s.Pid)).Select(s => s.Pid));
        try
        {
            foreach (var d in NativeHid.Enumerate(LogitechHidppService.LogitechVid, 0))
                if (LogitechHidppService.IsReceiverPid(d.ProductId) && d.UsagePage == 0xFF00 && d.Usage == 1)
                    pids.Add(d.ProductId);
        }
        catch { }

        lock (_lock)
        {
            foreach (var st in states)
                if (LogitechHidppService.IsReceiverPid(st.Pid))
                    _slotOnline[(st.Pid, st.DeviceIndex)] = !st.IsSleeping;

            _watchedPids = pids;
            if (pids.Count == 0) return;

            if (_cts.IsCancellationRequested) _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            foreach (int pid in pids)
            {
                if (_threads.TryGetValue(pid, out var t) && t.IsAlive) continue;
                var nt = new Thread(() => WatchPid(pid, ct)) { IsBackground = true, Name = $"LogiWake-{pid:X4}" };
                _threads[pid] = nt;
                nt.Start();
            }
        }
    }

    private void WatchPid(int pid, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            lock (_lock) { if (!_watchedPids.Contains(pid)) break; }
            var col01 = NativeHid.Enumerate(LogitechHidppService.LogitechVid, pid)
                .FirstOrDefault(d => d.UsagePage == 0xFF00 && d.Usage == 1)?.Path;
            if (string.IsNullOrEmpty(col01)) { ct.WaitHandle.WaitOne(500); continue; }

            using var dev = NativeHidHandle.Open(col01, out _);
            if (dev == null) { ct.WaitHandle.WaitOne(500); continue; }

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    lock (_lock) { if (!_watchedPids.Contains(pid)) return; }
                    byte[]? resp;
                    try { resp = dev.ReadReport(500); }
                    catch { break; }
                    if (resp == null || resp.Length < 5) continue;
                    if (resp[0] != 0x10 || resp[2] != 0x41) continue;
                    int slot = resp[1];
                    if (slot is < 1 or > 6) continue;

                    bool isOnline = (resp[4] & 0x40) == 0;
                    if (_client.IsInspectingPid(pid))
                    {
                        lock (_lock) _slotOnline[(pid, slot)] = isOnline;
                        continue;
                    }

                    if (!isOnline)
                    {
                        bool wasOnline;
                        lock (_lock)
                        {
                            wasOnline = !_slotOnline.TryGetValue((pid, slot), out var prev) || prev;
                            _slotOnline[(pid, slot)] = false;
                        }
                        if (wasOnline)
                        {
                            try { _onSlotSlept(pid, slot); } catch { }
                        }
                    }
                    else
                    {
                        double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                        bool shouldFire = false;
                        lock (_lock)
                        {
                            bool prevOnline = _slotOnline.TryGetValue((pid, slot), out var prev) && prev;
                            _slotOnline[(pid, slot)] = true;
                            double last = _lastWakeEmit.GetValueOrDefault((pid, slot), 0.0);
                            if ((now - last) >= 0.35 && (!prevOnline || (now - last) >= 5.0))
                            {
                                _lastWakeEmit[(pid, slot)] = now;
                                shouldFire = true;
                            }
                        }
                        if (shouldFire)
                        {
                            try { _onSlotWoke(pid, slot); } catch { }
                        }
                    }
                }
            }
            catch { }
            if (!ct.IsCancellationRequested) ct.WaitHandle.WaitOne(250);
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
    }
}

/// <summary>
/// Power-friendly (~14 FPS, max 500ms fade) reactive per-key RGB highlight animator.
/// </summary>
public sealed class ReactiveKeyRgbEngine : IDisposable
{
    private readonly Action<Dictionary<string, string>> _onDelta;
    private readonly object _lock = new();
    private readonly AutoResetEvent _wakeup = new(false);
    private readonly AutoResetEvent _urgent = new(false);
    private readonly CancellationTokenSource _cts = new();
    private Thread? _thread;

    private bool _enabled;
    private Dictionary<string, string> _baseColors = new(StringComparer.OrdinalIgnoreCase);
    private string _reactiveColor = "#FFFFFF";
    private int _fadeMs = 900;
    private bool _wirelessPowerSave = true;

    private readonly Dictionary<string, double> _activePresses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _lastSent = new(StringComparer.OrdinalIgnoreCase);

    public bool Enabled { get { lock (_lock) return _enabled; } }
    public string ReactiveColor { get { lock (_lock) return _reactiveColor; } }

    public ReactiveKeyRgbEngine(Action<Dictionary<string, string>> onDelta)
    {
        _onDelta = onDelta;
    }

    public void Configure(bool enabled, IReadOnlyDictionary<string, string> baseColors, string reactiveColor = "#FFFFFF", int fadeMs = 900, bool wirelessPowerSave = true)
    {
        lock (_lock)
        {
            _enabled = enabled;
            _baseColors = new Dictionary<string, string>(baseColors, StringComparer.OrdinalIgnoreCase);
            _reactiveColor = reactiveColor;
            _fadeMs = Math.Clamp(fadeMs, 150, 3000);
            _wirelessPowerSave = wirelessPowerSave;
            _lastSent.Clear();
            if (!_enabled) _activePresses.Clear();
        }
    }

    public void ResetSentCache() { lock (_lock) _lastSent.Clear(); }
    public void ClearActivePresses() { lock (_lock) { _activePresses.Clear(); _lastSent.Clear(); } }

    public void TriggerKey(string keyCode)
    {
        if (string.IsNullOrWhiteSpace(keyCode)) return;
        string upper = keyCode.ToUpperInvariant();
        if (!G913Layout.KeyCodeToLedId.ContainsKey(upper)) return;

        lock (_lock)
        {
            if (!_enabled) return;
            double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            bool urgent = !_activePresses.TryGetValue(upper, out double prev) || (now - prev) > 0.06;
            _activePresses[upper] = now;
            if (_thread == null || !_thread.IsAlive)
            {
                _thread = new Thread(Loop) { IsBackground = true, Name = "ReactiveKeyRgb" };
                _thread.Start();
            }
            if (urgent) _urgent.Set();
            _wakeup.Set();
        }
    }

    private void Loop()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            _wakeup.WaitOne(1000);
            while (!ct.IsCancellationRequested)
            {
                double frameStart = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                var delta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                bool stillActive = false;
                double frameInterval;

                lock (_lock)
                {
                    if (!_enabled || _activePresses.Count == 0) break;
                    frameInterval = _wirelessPowerSave ? 0.070 : 0.033;
                    int effFadeMs = _wirelessPowerSave ? Math.Min(_fadeMs, 500) : _fadeMs;
                    double fadeS = Math.Max(0.15, effFadeMs / 1000.0);

                    var finished = new List<string>();
                    foreach (var kv in _activePresses)
                    {
                        double elapsed = frameStart - kv.Value;
                        string baseCol = _baseColors.TryGetValue(kv.Key, out var bc) ? bc : "#000000";
                        if (elapsed >= fadeS)
                        {
                            if (!_lastSent.TryGetValue(kv.Key, out var ls) || !string.Equals(ls, baseCol, StringComparison.OrdinalIgnoreCase))
                                delta[kv.Key] = baseCol;
                            _lastSent.Remove(kv.Key);
                            finished.Add(kv.Key);
                        }
                        else
                        {
                            double lin = 1.0 - (elapsed / fadeS);
                            string col = G913Layout.LerpHex(baseCol, _reactiveColor, lin * lin);
                            if (!_lastSent.TryGetValue(kv.Key, out var ls) || !string.Equals(ls, col, StringComparison.OrdinalIgnoreCase))
                            {
                                delta[kv.Key] = col;
                                _lastSent[kv.Key] = col;
                            }
                            stillActive = true;
                        }
                    }
                    foreach (var code in finished) _activePresses.Remove(code);
                }

                if (delta.Count > 0)
                {
                    try { _onDelta(delta); } catch { }
                }
                if (!stillActive) break;

                double rem = frameInterval - (Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - frameStart);
                if (rem > 0.001) _urgent.WaitOne((int)(rem * 1000));
            }
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); _wakeup.Set(); _urgent.Set(); } catch { }
    }
}
