using System.Text;
using USBPeripheralHub.Models;

namespace USBPeripheralHub.Services;

/// <summary>
/// Unified peripheral scanner merging raw HID interfaces, Logitech HID++ 2.0 devices,
/// and CompX / VGN / ATK wireless mice while filtering motherboard RGB noise.
/// </summary>
public sealed class DeviceScannerService
{
    public LogitechHidppService Logitech { get; } = new();
    public CompXMouseService CompX { get; } = new();

    private static readonly HashSet<(int Vid, int Pid)> IgnoredBatteryDevices = new()
    {
        (0x0B05, 0x1939), // ASUS AURA LED Controller motherboard header (false 99% battery on some systems)
    };

    private static readonly string[] VirtualKeywords =
    {
        "virtual", "uinput", "vigem", "vjoy", "remote desktop", "hid-compliant vendor",
        "system control", "consumer control", "aurasync"
    };

    public (List<DeviceInfo> Devices, List<LogitechDeviceState> LogiStates, List<CompXDeviceState> CompXStates)
        ScanAll(bool includeVirtual = false)
    {
        var rawHid = NativeHid.Enumerate();
        var logiStates = Logitech.DiscoverDevices(rawHid);
        var compxStates = CompX.DiscoverDevices(rawHid);

        var logiByPid = logiStates.GroupBy(s => s.Pid).ToDictionary(g => g.Key, g => g.ToList());
        var compxByVidPid = compxStates.ToDictionary(s => (s.Vid, s.Pid));

        // Group raw HID interfaces by (VID, PID)
        var groups = rawHid
            .Where(d => d.VendorId != 0 && d.ProductId != 0)
            .GroupBy(d => (d.VendorId, d.ProductId));

        var devices = new List<DeviceInfo>();
        var seenLogiPids = new HashSet<int>();

        foreach (var grp in groups)
        {
            int vid = grp.Key.VendorId;
            int pid = grp.Key.ProductId;
            var ifaces = grp.ToList();

            string prod = ifaces.Select(i => i.ProductString).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "";
            string mfg = ifaces.Select(i => i.ManufacturerString).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "";

            bool isMouseIf = ifaces.Any(i => i.UsagePage == 0x01 && i.Usage == 0x02);
            bool isKbIf = ifaces.Any(i => i.UsagePage == 0x01 && i.Usage == 0x06);

            bool hasLogi = vid == LogitechHidppService.LogitechVid && logiByPid.TryGetValue(pid, out var lList);
            bool hasCompX = compxByVidPid.TryGetValue((vid, pid), out var cxState);

            if (!includeVirtual && !hasLogi && !hasCompX)
            {
                string hay = $"{prod} {mfg}".ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(prod) && !isMouseIf && !isKbIf) continue;
                if (VirtualKeywords.Any(k => hay.Contains(k))) continue;
                // Filter motherboard internal LED controllers (like AURA LED Controller) unless includeVirtual
                if (IgnoredBatteryDevices.Contains((vid, pid)) || hay.Contains("aura led")) continue;
            }

            var hidInfos = ifaces.Select(i => new HidInterfaceInfo
            {
                Path = i.Path,
                InterfaceNumber = i.InterfaceNumber,
                UsagePage = i.UsagePage,
                Usage = i.Usage,
                ReleaseNumber = i.ReleaseNumber,
                ProductString = i.ProductString,
                ManufacturerString = i.ManufacturerString,
                SerialNumber = i.SerialNumber,
            }).ToList();

            if (hasLogi && logiByPid.TryGetValue(pid, out var matchedLogi))
            {
                seenLogiPids.Add(pid);
                foreach (var ls in matchedLogi)
                {
                    devices.Add(new DeviceInfo
                    {
                        Id = $"logi_{vid:X4}_{pid:X4}_{ls.DeviceIndex}",
                        Name = ls.Name,
                        Manufacturer = string.IsNullOrWhiteSpace(mfg) ? "Logitech" : mfg,
                        Category = ls.DeviceType == "keyboard" ? "键盘" : (ls.DeviceType == "mouse" ? "鼠标" : "HID"),
                        Connection = ls.ConnectionType,
                        Vid = vid,
                        Pid = pid,
                        Interfaces = hidInfos,
                        BatteryPercent = ls.BatteryPercent,
                        BatteryStatus = ls.BatteryStatus,
                        BatteryVoltageMv = ls.BatteryVoltageMv,
                        BatterySource = ls.BatteryFeature,
                        Protocol = ls.ProtocolVersion,
                        Note = ls.IsSleeping ? "休眠中" : (ls.Rgb?.SupportsPerKey == true ? "0x8081 单键背光" : ""),
                    });
                }
                continue;
            }

            if (hasCompX && cxState != null)
            {
                devices.Add(new DeviceInfo
                {
                    Id = $"compx_{vid:X4}_{pid:X4}",
                    Name = cxState.Name,
                    Manufacturer = string.IsNullOrWhiteSpace(mfg) ? "VGN / ATK" : mfg,
                    Category = "鼠标",
                    Connection = cxState.ConnectionType,
                    Vid = vid,
                    Pid = pid,
                    Interfaces = hidInfos,
                    BatteryPercent = cxState.BatteryPercent,
                    BatteryStatus = cxState.BatteryStatus,
                    BatteryVoltageMv = cxState.BatteryVoltageMv,
                    BatterySource = cxState.ProtocolVariant,
                    Protocol = cxState.ProtocolVariant,
                    Note = cxState.Dpi != null
                        ? $"DPI {cxState.Dpi.CurrentDpi} · {cxState.ReportRateHz ?? 1000} Hz" + (cxState.BatteryVoltageMv.HasValue ? $" · {cxState.BatteryVoltageMv} mV" : "")
                        : "",
                });
                continue;
            }

            string prodLower = prod.ToLowerInvariant();
            bool looksLikeMouse = prodLower.Contains("mouse") || prodLower.Contains("dragonfly") || prodLower.Contains("vgn") || prodLower.Contains("atk") || prodLower.Contains("viper") || prodLower.Contains("superlight");
            string cat = (isMouseIf && (!isKbIf || looksLikeMouse)) ? "鼠标" : (isKbIf ? "键盘" : "HID");
            devices.Add(new DeviceInfo
            {
                Id = $"hid_{vid:X4}_{pid:X4}",
                Name = string.IsNullOrWhiteSpace(prod) ? $"USB HID 设备 ({vid:X4}:{pid:X4})" : prod,
                Manufacturer = string.IsNullOrWhiteSpace(mfg) ? "-" : mfg,
                Category = cat,
                Connection = "USB HID",
                Vid = vid,
                Pid = pid,
                Interfaces = hidInfos,
                Protocol = "Standard HID",
            });
        }

        // Order: devices with battery or Logitech/CompX first, then keyboards/mice, then generic HID
        devices.Sort((a, b) =>
        {
            int Score(DeviceInfo d) =>
                (d.BatteryPercent.HasValue ? 0 : 10)
                + (d.Category is "鼠标" or "键盘" ? 0 : 5);
            int cmp = Score(a).CompareTo(Score(b));
            return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        return (devices, logiStates, compxStates);
    }

    public static string FormatDeviceInspector(DeviceInfo d)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"设备名称: {d.Name}   |   厂商: {d.Manufacturer}");
        sb.AppendLine($"连接方式: {d.Connection}   |   协议: {(string.IsNullOrEmpty(d.Protocol) ? "-" : d.Protocol)}   |   电量: {d.BatteryText}{(d.BatteryVoltageMv.HasValue ? $" ({d.BatteryVoltageMv} mV)" : "")}");
        if (!string.IsNullOrWhiteSpace(d.Note))
            sb.AppendLine($"状态说明: {d.Note}");
        sb.AppendLine($"HID 接口数: {d.Interfaces.Count}");
        foreach (var iface in d.Interfaces.Take(8))
        {
            sb.AppendLine($"  • MI_{iface.InterfaceNumber:X2}  UsagePage=0x{iface.UsagePage:X4}  Usage=0x{iface.Usage:X4}  Path={iface.Path}");
        }
        if (d.Interfaces.Count > 8)
            sb.AppendLine($"  … 另有 {d.Interfaces.Count - 8} 个接口");
        return sb.ToString().TrimEnd();
    }
}
