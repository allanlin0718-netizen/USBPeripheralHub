using System.Diagnostics;
using USBPeripheralHub.Models;

namespace USBPeripheralHub.Services;

/// <summary>
/// Thread-safe HID driver for ATK / VGN / VXE (CompX Nordic 17B, Report 0x08) wireless &amp; wired mice.
/// Verified live against VGN DragonFly F2 Pro Max (3554:FB3E).
/// </summary>
public sealed class CompXMouseService
{
    public const byte ReportId = 0x08;
    public const byte CmdBattery = 0x04;
    public const byte CmdEepromWrite = 0x07;
    public const byte CmdEepromRead = 0x08;
    public const int PacketLen = 17;
    public const int ChecksumTarget = 0x55;

    public const int EepromAddrReportRate = 0x00;
    public const int EepromAddrDpiCount = 0x02;
    public const int EepromAddrDpiActive = 0x04;
    public const int EepromAddrDpiStages = 0x0C;

    private static readonly HashSet<int> CandidateVids = new() { 0x3710, 0x373B, 0x3554, 0x391D };
    private static readonly string[] NameHints = { "atk", "vgn", "vxe", "dragonfly", "compx", "f2 pro", "f1 pro", "mad r" };

    public static readonly Dictionary<int, int> RateCodeToHz = new()
    {
        [8] = 125, [4] = 250, [2] = 500, [1] = 1000, [16] = 2000, [32] = 4000, [64] = 8000
    };

    public static readonly Dictionary<int, int> HzToRateCode = RateCodeToHz.ToDictionary(kv => kv.Value, kv => kv.Key);

    private readonly object _lock = new();
    private readonly Dictionary<(int Vid, int Pid), CompXDeviceState> _lastKnown = new();

    public static byte ComputeChecksum(ReadOnlySpan<byte> withoutChk)
    {
        int sum = 0;
        for (int i = 0; i < withoutChk.Length; i++) sum += withoutChk[i];
        return (byte)((ChecksumTarget - sum) & 0xFF);
    }

    public static byte[] Build17BPacket(byte cmd, ReadOnlySpan<byte> payload)
    {
        var pkt = new byte[PacketLen];
        pkt[0] = ReportId;
        pkt[1] = cmd;
        int copyLen = Math.Min(payload.Length, PacketLen - 3);
        if (copyLen > 0) payload[..copyLen].CopyTo(pkt.AsSpan(2));
        pkt[PacketLen - 1] = ComputeChecksum(pkt.AsSpan(0, PacketLen - 1));
        return pkt;
    }

    public static bool VerifyChecksum(ReadOnlySpan<byte> pkt)
    {
        if (pkt.Length < PacketLen) return false;
        int sum = 0;
        for (int i = 0; i < PacketLen; i++) sum += pkt[i];
        return (sum & 0xFF) == ChecksumTarget;
    }

    public static int? DecodePair(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2) return null;
        return ((data[0] + data[1]) & 0xFF) == ChecksumTarget ? data[0] : null;
    }

    public static byte[] EncodePair(int val)
    {
        byte v = (byte)(val & 0xFF);
        byte chk = (byte)((ChecksumTarget - v) & 0xFF);
        return new[] { v, chk };
    }

    public static int? DecodeDpiEntry(ReadOnlySpan<byte> entry)
    {
        if (entry.Length < 4) return null;
        if (((entry[0] + entry[1] + entry[2] + entry[3]) & 0xFF) != ChecksumTarget) return null;
        int val = entry[0] | ((entry[2] & 0x03) << 8);
        return (val + 1) * 50;
    }

    public static byte[] EncodeDpiEntry(int dpi)
    {
        int clamped = Math.Clamp((int)Math.Round(dpi / 50.0) * 50, 50, 26000);
        int val = Math.Max(0, clamped / 50 - 1);
        byte xLo = (byte)(val & 0xFF);
        byte yLo = xLo;
        int hi = (val >> 8) & 0x03;
        byte xyHi = (byte)((hi << 6) | (hi << 4) | (hi << 2) | hi);
        byte chk = (byte)((ChecksumTarget - (xLo + yLo + xyHi)) & 0xFF);
        return new[] { xLo, yLo, xyHi, chk };
    }

    public static (int Pct, bool Charging, int? VoltageMv, string Status)? ParseBatteryResponse(ReadOnlySpan<byte> pkt)
    {
        if (pkt.Length < PacketLen || pkt[0] != ReportId || pkt[1] != CmdBattery || !VerifyChecksum(pkt))
            return null;
        int pct = pkt[6];
        if (pct > 100) return null;
        bool charging = pkt[7] != 0;
        int rawMv = (pkt[8] << 8) | pkt[9];
        int? mv = (rawMv >= 2500 && rawMv <= 4600) ? rawMv : null;
        string status = charging ? (pct >= 100 ? "充电中（已满）" : "充电中") : "电池供电";
        return (pct, charging, mv, status);
    }

    public static bool IsCandidate(NativeHidDeviceInfo info)
    {
        if (info.UsagePage is not (0xFF02 or 0xFF05 or 0xFF00))
            return false;
        if (CandidateVids.Contains(info.VendorId))
            return true;
        string text = $"{info.ProductString} {info.ManufacturerString}".ToLowerInvariant();
        return NameHints.Any(h => text.Contains(h));
    }

    public List<CompXDeviceState> DiscoverDevices(IReadOnlyList<NativeHidDeviceInfo>? allHid = null)
    {
        lock (_lock)
        {
            var hidList = allHid ?? NativeHid.Enumerate();
            var grouped = new Dictionary<(int Vid, int Pid), List<NativeHidDeviceInfo>>();
            foreach (var d in hidList)
            {
                if (!IsCandidate(d)) continue;
                var key = (d.VendorId, d.ProductId);
                if (!grouped.TryGetValue(key, out var list))
                    grouped[key] = list = new List<NativeHidDeviceInfo>();
                list.Add(d);
            }

            var results = new List<CompXDeviceState>();
            foreach (var (_, candidates) in grouped)
            {
                candidates.Sort((a, b) =>
                {
                    int sa = (a.UsagePage == 0xFF02 ? 0 : 1) * 10 + (a.Usage == 2 ? 0 : 1);
                    int sb = (b.UsagePage == 0xFF02 ? 0 : 1) * 10 + (b.Usage == 2 ? 0 : 1);
                    return sa.CompareTo(sb);
                });

                bool found = false;
                foreach (var info in candidates)
                {
                    var st = ProbeDevice(info);
                    if (st != null)
                    {
                        _lastKnown[(st.Vid, st.Pid)] = st;
                        results.Add(st);
                        found = true;
                        break;
                    }
                }
                if (!found && candidates.Count > 0)
                {
                    var primary = candidates[0];
                    var key = (primary.VendorId, primary.ProductId);
                    if (_lastKnown.TryGetValue(key, out var cached))
                    {
                        cached.BatteryStatus = "休眠中";
                        results.Add(cached);
                    }
                    else if (primary.UsagePage == 0xFF02 && primary.Usage == 2 && primary.InputReportLength == 17 && primary.OutputReportLength == 17)
                    {
                        string name = string.IsNullOrWhiteSpace(primary.ProductString)
                            ? $"ATK/VGN Mouse ({primary.VendorId:X4}:{primary.ProductId:X4})"
                            : primary.ProductString.Trim();
                        results.Add(new CompXDeviceState
                        {
                            Name = name,
                            Vid = primary.VendorId,
                            Pid = primary.ProductId,
                            HidPath = primary.Path,
                            ProtocolVariant = "CompX 17B (0x08)",
                            ConnectionType = "2.4G 无线接收器",
                            BatteryStatus = "休眠中",
                        });
                    }
                }
            }
            return results;
        }
    }

    private CompXDeviceState? ProbeDevice(NativeHidDeviceInfo info)
    {
        using var dev = NativeHidHandle.Open(info.Path, out _);
        if (dev == null) return null;

        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                dev.Drain(6);
                var req = Build17BPacket(CmdBattery, ReadOnlySpan<byte>.Empty);
                if (dev.WriteReport(req) <= 0) return null;

                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 280)
                {
                    int rem = Math.Clamp(280 - (int)sw.ElapsedMilliseconds, 25, 80);
                    var resp = dev.ReadReport(rem);
                    if (resp == null) continue;
                    var parsed = ParseBatteryResponse(resp);
                    if (parsed == null) continue;

                    string name = string.IsNullOrWhiteSpace(info.ProductString)
                        ? $"ATK/VGN Mouse ({info.VendorId:X4}:{info.ProductId:X4})"
                        : info.ProductString.Trim();
                    bool isWired = parsed.Value.Charging || name.Contains("wired", StringComparison.OrdinalIgnoreCase);

                    var state = new CompXDeviceState
                    {
                        Name = name,
                        Vid = info.VendorId,
                        Pid = info.ProductId,
                        HidPath = info.Path,
                        ProtocolVariant = "CompX 17B (0x08)",
                        ConnectionType = isWired ? "USB 有线" : "2.4G 无线接收器",
                        BatteryPercent = parsed.Value.Pct,
                        BatteryVoltageMv = parsed.Value.VoltageMv,
                        BatteryStatus = parsed.Value.Status,
                        Charging = parsed.Value.Charging,
                    };
                    ReadEepromSettings(dev, state);
                    return state;
                }
                if (attempt == 0) Thread.Sleep(40);
            }
        }
        catch { }
        return null;
    }

    private byte[]? EepromRead(NativeHidHandle dev, int addr, int length)
    {
        int len = Math.Clamp(length, 1, 10);
        byte[] payload = { 0x00, (byte)((addr >> 8) & 0xFF), (byte)(addr & 0xFF), (byte)len };
        var pkt = Build17BPacket(CmdEepromRead, payload);
        dev.Drain(6);
        if (dev.WriteReport(pkt) <= 0) return null;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 300)
        {
            var resp = dev.ReadReport(100);
            if (resp == null || resp.Length < PacketLen) continue;
            if (resp[0] != ReportId || resp[1] != CmdEepromRead || !VerifyChecksum(resp)) continue;
            int rAddr = (resp[3] << 8) | resp[4];
            if (rAddr != addr) continue;
            var outData = new byte[len];
            Buffer.BlockCopy(resp, 6, outData, 0, Math.Min(len, resp.Length - 6));
            return outData;
        }
        return null;
    }

    private bool EepromWrite(NativeHidHandle dev, int addr, ReadOnlySpan<byte> data)
    {
        if (data.Length < 1 || data.Length > 10) return false;
        byte[] payload = new byte[4 + data.Length];
        payload[0] = 0x00;
        payload[1] = (byte)((addr >> 8) & 0xFF);
        payload[2] = (byte)(addr & 0xFF);
        payload[3] = (byte)data.Length;
        data.CopyTo(payload.AsSpan(4));

        var pkt = Build17BPacket(CmdEepromWrite, payload);
        dev.Drain(6);
        if (dev.WriteReport(pkt) <= 0) return false;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 350)
        {
            var resp = dev.ReadReport(120);
            if (resp == null || resp.Length < PacketLen) continue;
            if (resp[0] == ReportId && resp[1] == CmdEepromWrite && VerifyChecksum(resp))
                return true;
        }
        return false;
    }

    private void ReadEepromSettings(NativeHidHandle dev, CompXDeviceState state)
    {
        var head = EepromRead(dev, EepromAddrReportRate, 6);
        if (head != null && head.Length >= 6)
        {
            var rateCode = DecodePair(head.AsSpan(0, 2));
            if (rateCode.HasValue && RateCodeToHz.TryGetValue(rateCode.Value, out int hz))
                state.ReportRateHz = hz;

            state.SupportedReportRates = state.Charging
                ? new List<int> { 125, 250, 500, 1000 }
                : new List<int> { 125, 250, 500, 1000, 2000, 4000, 8000 };

            var count = DecodePair(head.AsSpan(2, 2));
            if (count.HasValue && count.Value is >= 1 and <= 8)
                state.DpiStageCount = count.Value;

            var active = DecodePair(head.AsSpan(4, 2));
            if (active.HasValue && active.Value < 8)
                state.ActiveDpiStage = active.Value;
        }

        var stages = new List<int>();
        foreach (int addr in new[] { 12, 20, 28 })
        {
            var chunk = EepromRead(dev, addr, 8);
            if (chunk == null || chunk.Length < 8) continue;
            foreach (int off in new[] { 0, 4 })
            {
                var d = DecodeDpiEntry(chunk.AsSpan(off, 4));
                if (d.HasValue) stages.Add(d.Value);
            }
        }
        if (stages.Count > 0)
        {
            state.DpiStages = stages.Take(Math.Max(1, state.DpiStageCount)).ToList();
            int idx = Math.Clamp(state.ActiveDpiStage, 0, state.DpiStages.Count - 1);
            int cur = state.DpiStages[idx];
            state.Dpi = new DpiState
            {
                CurrentDpi = cur,
                DefaultDpi = cur,
                MinDpi = 100,
                MaxDpi = 12800,
                Step = 50,
                SensorIndex = 0,
            };
        }
    }

    public (bool Ok, string Message) SetDpi(CompXDeviceState state, int targetDpi)
    {
        int clamped = Math.Clamp((int)Math.Round(targetDpi / 50.0) * 50, 100, 12800);
        lock (_lock)
        {
            using var dev = NativeHidHandle.Open(state.HidPath, out string? openErr);
            if (dev == null) return (false, openErr ?? "无法打开 HID 接口");

            int stage = Math.Clamp(state.ActiveDpiStage, 0, 5);
            int addr = EepromAddrDpiStages + stage * 4;
            bool ok = EepromWrite(dev, addr, EncodeDpiEntry(clamped));
            if (!ok) return (false, "CompX 写入 DPI 失败（无确认帧）");

            ReadEepromSettings(dev, state);
            if (state.Dpi != null) state.Dpi.CurrentDpi = clamped;
            return (true, $"已设为 {clamped} DPI");
        }
    }

    public (bool Ok, string Message) SetReportRate(CompXDeviceState state, int hz)
    {
        if (!HzToRateCode.TryGetValue(hz, out int code))
            return (false, $"不支持的回报率: {hz} Hz");

        lock (_lock)
        {
            using var dev = NativeHidHandle.Open(state.HidPath, out string? openErr);
            if (dev == null) return (false, openErr ?? "无法打开 HID 接口");

            bool ok = EepromWrite(dev, EepromAddrReportRate, EncodePair(code));
            if (!ok) return (false, "CompX 写入回报率失败（无确认帧）");

            ReadEepromSettings(dev, state);
            state.ReportRateHz = hz;
            return (true, $"已设为 {hz} Hz");
        }
    }
}
