using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace USBPeripheralHub.Services;

public sealed class TrafficConfig
{
    [JsonPropertyName("mode")] public string Mode { get; set; } = "auto";
    [JsonPropertyName("url")] public string Url { get; set; } = "http://127.0.0.1:9097";
    [JsonPropertyName("pipe")] public string Pipe { get; set; } = "";
    [JsonPropertyName("secret")] public string Secret { get; set; } = "";
}

public sealed record ControllerEndpoint(string Mode, string Target, string Secret = "", string Source = "auto")
{
    public string DisplayLabel()
    {
        if (Mode == "pipe")
        {
            string s = Target.Contains('\\') ? Target[(Target.LastIndexOf('\\') + 1)..] : Target;
            if (s.Length > 34) s = s[..22] + "..." + s[^8..];
            return $"命名管道 ({s})";
        }
        return Target;
    }
}

public sealed class TrafficTotals
{
    public long ProxyUp { get; set; }
    public long ProxyDown { get; set; }
    public long DirectUp { get; set; }
    public long DirectDown { get; set; }
    public long TotalUp { get; set; }
    public long TotalDown { get; set; }
    public long ProxyTotal => ProxyUp + ProxyDown;
    public long DirectTotal => DirectUp + DirectDown;
    public long GrandTotal => Math.Max(TotalUp + TotalDown, ProxyTotal + DirectTotal);
    public TrafficTotals Clone() => new() { ProxyUp = ProxyUp, ProxyDown = ProxyDown, DirectUp = DirectUp, DirectDown = DirectDown, TotalUp = TotalUp, TotalDown = TotalDown };
}

public sealed class SpeedSample
{
    public long TimestampMs { get; set; }
    public double ProxyUp { get; set; }
    public double ProxyDown { get; set; }
    public double DirectUp { get; set; }
    public double DirectDown { get; set; }
    public double TotalUp { get; set; }
    public double TotalDown { get; set; }
}

public sealed class SeriesBarPoint
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public long ProxyUp { get; set; }
    public long ProxyDown { get; set; }
    public long DirectUp { get; set; }
    public long DirectDown { get; set; }
    public long ProxyTotal => ProxyUp + ProxyDown;
    public long DirectTotal => DirectUp + DirectDown;
    public long Total => ProxyTotal + DirectTotal;
}

public sealed class EntityStatItem
{
    public string Name { get; set; } = "";
    public long ProxyUp { get; set; }
    public long ProxyDown { get; set; }
    public long DirectUp { get; set; }
    public long DirectDown { get; set; }
    public long ProxyTotal => ProxyUp + ProxyDown;
    public long DirectTotal => DirectUp + DirectDown;
    public long TotalUp => ProxyUp + DirectUp;
    public long TotalDown => ProxyDown + DirectDown;
    public long Total => ProxyTotal + DirectTotal;
}

public sealed class ActiveConnectionItem
{
    public string Id { get; set; } = "";
    public string Route { get; set; } = "direct";
    public string Process { get; set; } = "";
    public string Host { get; set; } = "";
    public string Port { get; set; } = "";
    public string Network { get; set; } = "";
    public string Outbound { get; set; } = "";
    public string Group { get; set; } = "";
    public string Rule { get; set; } = "";
    public long Upload { get; set; }
    public long Download { get; set; }
    public double UpSpeed { get; set; }
    public double DownSpeed { get; set; }
    public string RouteLabel => Route == "proxy" ? "代理" : (Route == "reject" ? "拦截" : "直连");
    public string TargetDisplay => string.IsNullOrEmpty(Port) ? Host : $"{Host}:{Port}";
    public string SpeedDisplay => $"↓{TrafficFormat.Speed(DownSpeed, true)}  ↑{TrafficFormat.Speed(UpSpeed, true)}";
    public string TotalDisplay => TrafficFormat.Bytes(Upload + Download);
}

public sealed class TrafficOverview
{
    public bool Connected { get; set; }
    public string Mode { get; set; } = "offline"; // clash_tun | clash_sysproxy | nic_only | offline
    public bool TunEnabled { get; set; }
    public bool NicAvailable { get; set; }
    public string NicLabel { get; set; } = "";
    public string Error { get; set; } = "";
    public string Version { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public long MemoryBytes { get; set; }
    public int ActiveProxy { get; set; }
    public int ActiveDirect { get; set; }
    public int ActiveTotal { get; set; }
    public SpeedSample Speed { get; set; } = new();
    public TrafficTotals Session { get; set; } = new();
    public TrafficTotals Today { get; set; } = new();
    public TrafficTotals Week { get; set; } = new();
    public TrafficTotals AllTime { get; set; } = new();
}

public static class TrafficFormat
{
    private static readonly string[] ByteUnits = { "B", "KB", "MB", "GB", "TB" };
    private static readonly string[] SpeedUnits = { "B/s", "KB/s", "MB/s", "GB/s" };

    public static string Bytes(double numBytes)
    {
        double val = Math.Max(0.0, numBytes);
        int i = 0;
        while (val >= 1024.0 && i < ByteUnits.Length - 1) { val /= 1024.0; i++; }
        if (i == 0) return $"{(long)val} B";
        return val >= 100 ? $"{val:F1} {ByteUnits[i]}" : $"{val:F2} {ByteUnits[i]}";
    }

    public static string Speed(double bps, bool compact = false)
    {
        double val = Math.Max(0.0, bps);
        int i = 0;
        while (val >= 1024.0 && i < SpeedUnits.Length - 1) { val /= 1024.0; i++; }
        if (i == 0) return $"{(long)val} B/s";
        if (compact) return val < 100 ? $"{val:F1} {SpeedUnits[i]}" : $"{val:F0} {SpeedUnits[i]}";
        return val >= 100 ? $"{val:F1} {SpeedUnits[i]}" : $"{val:F2} {SpeedUnits[i]}";
    }
}

/// <summary>
/// Mihomo / Clash Verge Rev HTTP-over-NamedPipe &amp; TCP client.
/// </summary>
public sealed class MihomoClient
{
    private static readonly string DefaultVergeDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "io.github.clash-verge-rev.clash-verge-rev");

    public TrafficConfig ManualConfig { get; private set; }
    public ControllerEndpoint? ActiveEndpoint { get; private set; }
    public string Version { get; private set; } = "";
    public string LastError { get; private set; } = "";

    public MihomoClient(TrafficConfig? cfg = null)
    {
        ManualConfig = cfg ?? new TrafficConfig();
    }

    public void UpdateConfig(TrafficConfig cfg)
    {
        ManualConfig = cfg;
        ActiveEndpoint = null;
        Version = "";
        LastError = "";
    }

    private static string ReadYamlValue(string text, string key)
    {
        var m = Regex.Match(text, $@"^{Regex.Escape(key)}:\s*(.*)$", RegexOptions.Multiline);
        if (!m.Success) return "";
        string val = m.Groups[1].Value.Trim();
        if (val.Length >= 2 && ((val[0] == '\'' && val[^1] == '\'') || (val[0] == '"' && val[^1] == '"')))
            val = val[1..^1];
        return val.Trim();
    }

    private static (string Pipe, string ExtCtrl, string Secret) ReadVergeConfig()
    {
        string pipe = "", ec = "", secret = "";
        foreach (string fname in new[] { "clash-verge.yaml", "config.yaml" })
        {
            string p = Path.Combine(DefaultVergeDir, fname);
            if (!File.Exists(p)) continue;
            try
            {
                string content = File.ReadAllText(p, Encoding.UTF8);
                if (string.IsNullOrEmpty(pipe)) pipe = ReadYamlValue(content, "external-controller-pipe");
                if (string.IsNullOrEmpty(ec)) ec = ReadYamlValue(content, "external-controller");
                if (string.IsNullOrEmpty(secret)) secret = ReadYamlValue(content, "secret");
            }
            catch { }
        }
        return (pipe, ec, secret);
    }

    public static List<ControllerEndpoint> DiscoverEndpoints()
    {
        var list = new List<ControllerEndpoint>();
        var (cfgPipe, cfgEc, secret) = ReadVergeConfig();
        var seenPipes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var pipes = Directory.GetFiles(@"\\.\pipe\")
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n) && (n.StartsWith("verge-mihomo", StringComparison.OrdinalIgnoreCase) || n.Contains("mihomo", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(n => n!.Contains("production", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(n => n!.StartsWith("verge-mihomo", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(n => n)
                .ToList();
            foreach (var p in pipes)
            {
                string full = @"\\.\pipe\" + p;
                if (seenPipes.Add(full))
                    list.Add(new ControllerEndpoint("pipe", full, secret, "auto-pipe"));
            }
        }
        catch { }

        if (!string.IsNullOrEmpty(cfgPipe) && seenPipes.Add(cfgPipe))
            list.Add(new ControllerEndpoint("pipe", cfgPipe, secret, "auto-pipe"));

        var httpTargets = new List<string>();
        if (!string.IsNullOrEmpty(cfgEc))
            httpTargets.Add(cfgEc.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? cfgEc : $"http://{cfgEc}");
        foreach (string fb in new[] { "http://127.0.0.1:9097", "http://127.0.0.1:9090" })
            if (!httpTargets.Contains(fb, StringComparer.OrdinalIgnoreCase)) httpTargets.Add(fb);

        foreach (var url in httpTargets)
            list.Add(new ControllerEndpoint("http", url, secret, "auto-http"));

        return list;
    }

    private List<ControllerEndpoint> BuildCandidates()
    {
        string mode = (ManualConfig.Mode ?? "auto").ToLowerInvariant();
        if (mode == "http")
        {
            string url = (ManualConfig.Url ?? "http://127.0.0.1:9097").Trim();
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "http://" + url;
            return new() { new ControllerEndpoint("http", url, (ManualConfig.Secret ?? "").Trim(), "manual") };
        }
        if (mode == "pipe")
            return new() { new ControllerEndpoint("pipe", (ManualConfig.Pipe ?? "").Trim(), (ManualConfig.Secret ?? "").Trim(), "manual") };
        return DiscoverEndpoints();
    }

    private static byte[] DecodeChunked(byte[] body)
    {
        using var ms = new MemoryStream();
        int pos = 0;
        while (pos < body.Length)
        {
            int end = FindCrlf(body, pos);
            if (end < 0) break;
            string line = Encoding.ASCII.GetString(body, pos, end - pos);
            int semi = line.IndexOf(';');
            if (semi >= 0) line = line[..semi];
            if (!int.TryParse(line.Trim(), System.Globalization.NumberStyles.HexNumber, null, out int sz) || sz <= 0) break;
            int start = end + 2;
            if (start + sz > body.Length) sz = Math.Max(0, body.Length - start);
            ms.Write(body, start, sz);
            pos = start + sz + 2;
        }
        return ms.ToArray();
    }

    private static int FindCrlf(byte[] buf, int start)
    {
        for (int i = start; i < buf.Length - 1; i++)
            if (buf[i] == (byte)'\r' && buf[i + 1] == (byte)'\n') return i;
        return -1;
    }

    private static (int Status, byte[] Body) ParseHttpResponse(byte[] raw)
    {
        int sep = -1;
        for (int i = 0; i <= raw.Length - 4; i++)
            if (raw[i] == '\r' && raw[i + 1] == '\n' && raw[i + 2] == '\r' && raw[i + 3] == '\n') { sep = i; break; }
        if (sep < 0) throw new IOException("Invalid HTTP response");

        string headerText = Encoding.UTF8.GetString(raw, 0, sep);
        var lines = headerText.Split("\r\n");
        int status = 500;
        if (lines.Length > 0)
        {
            var parts = lines[0].Split(' ', 3);
            if (parts.Length >= 2 && int.TryParse(parts[1], out int sc)) status = sc;
        }
        bool chunked = lines.Skip(1).Any(l => l.StartsWith("transfer-encoding:", StringComparison.OrdinalIgnoreCase) && l.Contains("chunked", StringComparison.OrdinalIgnoreCase));
        var body = new byte[raw.Length - sep - 4];
        Buffer.BlockCopy(raw, sep + 4, body, 0, body.Length);
        if (chunked) body = DecodeChunked(body);
        return (status, body);
    }

    private static (int Status, byte[] Body) PipeHttpRequest(string pipePath, string method, string path, string secret)
    {
        string shortName = pipePath.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase)
            ? pipePath[9..]
            : pipePath;
        var sb = new StringBuilder();
        sb.Append($"{method} {path} HTTP/1.1\r\nHost: localhost\r\nAccept: application/json\r\nConnection: close\r\n");
        if (!string.IsNullOrEmpty(secret)) sb.Append($"Authorization: Bearer {secret}\r\n");
        sb.Append("\r\n");
        byte[] reqBytes = Encoding.UTF8.GetBytes(sb.ToString());

        using var pipe = new NamedPipeClientStream(".", shortName, PipeDirection.InOut, PipeOptions.None);
        pipe.Connect(1500);
        pipe.Write(reqBytes, 0, reqBytes.Length);
        pipe.Flush();

        using var ms = new MemoryStream();
        var buf = new byte[65536];
        int n;
        while ((n = pipe.Read(buf, 0, buf.Length)) > 0)
            ms.Write(buf, 0, n);
        return ParseHttpResponse(ms.ToArray());
    }

    private static (int Status, byte[] Body) SocketHttpRequest(string baseUrl, string method, string path, string secret)
    {
        var uri = new Uri(baseUrl.Contains("://") ? baseUrl : "http://" + baseUrl);
        string host = string.IsNullOrEmpty(uri.Host) ? "127.0.0.1" : uri.Host;
        int port = uri.Port > 0 ? uri.Port : (uri.Scheme == "https" ? 443 : 80);
        string reqPath = uri.AbsolutePath.TrimEnd('/') + path;

        var sb = new StringBuilder();
        sb.Append($"{method} {reqPath} HTTP/1.1\r\nHost: {host}:{port}\r\nAccept: application/json\r\nConnection: close\r\n");
        if (!string.IsNullOrEmpty(secret)) sb.Append($"Authorization: Bearer {secret}\r\n");
        sb.Append("\r\n");
        byte[] reqBytes = Encoding.UTF8.GetBytes(sb.ToString());

        using var tcp = new TcpClient();
        if (!tcp.ConnectAsync(host, port).Wait(2000)) throw new TimeoutException("HTTP 连接超时");
        tcp.ReceiveTimeout = 2500;
        tcp.SendTimeout = 2000;
        using var ns = tcp.GetStream();
        ns.Write(reqBytes, 0, reqBytes.Length);
        using var ms = new MemoryStream();
        var buf = new byte[65536];
        int n;
        while ((n = ns.Read(buf, 0, buf.Length)) > 0)
            ms.Write(buf, 0, n);
        return ParseHttpResponse(ms.ToArray());
    }

    private (int Status, byte[] Body) Request(ControllerEndpoint ep, string method, string path) =>
        ep.Mode == "pipe" ? PipeHttpRequest(ep.Target, method, path, ep.Secret) : SocketHttpRequest(ep.Target, method, path, ep.Secret);

    public bool EnsureConnected()
    {
        if (ActiveEndpoint != null) return true;
        string lastErr = "未找到可用的 Clash Verge / Mihomo 控制器";
        foreach (var ep in BuildCandidates())
        {
            try
            {
                var (status, body) = Request(ep, "GET", "/version");
                if (status == 200)
                {
                    using var doc = JsonDocument.Parse(body.Length > 0 ? body : "{}"u8.ToArray());
                    ActiveEndpoint = ep;
                    Version = doc.RootElement.TryGetProperty("version", out var vp) ? (vp.GetString() ?? "unknown") : "unknown";
                    LastError = "";
                    return true;
                }
                if (status == 401) lastErr = $"{ep.DisplayLabel()} 鉴权失败 (401)，请检查 Secret";
            }
            catch (Exception ex) { lastErr = $"{ep.DisplayLabel()}: {ex.Message}"; }
        }
        LastError = lastErr;
        return false;
    }

    public JsonDocument GetConnections()
    {
        if (!EnsureConnected() || ActiveEndpoint == null)
            throw new IOException(string.IsNullOrEmpty(LastError) ? "Mihomo 未连接" : LastError);
        try
        {
            var (status, body) = Request(ActiveEndpoint, "GET", "/connections");
            if (status != 200) throw new IOException($"HTTP {status}");
            return JsonDocument.Parse(body);
        }
        catch (Exception ex)
        {
            ActiveEndpoint = null;
            LastError = ex.Message;
            throw;
        }
    }

    public bool CloseConnection(string connId)
    {
        if (!EnsureConnected() || ActiveEndpoint == null) return false;
        try
        {
            var (status, _) = Request(ActiveEndpoint, "DELETE", $"/connections/{connId}");
            return status is 200 or 204;
        }
        catch { return false; }
    }

    public bool? GetTunEnabled()
    {
        if (ActiveEndpoint == null) return null;
        try
        {
            var (status, body) = Request(ActiveEndpoint, "GET", "/configs");
            if (status != 200) return null;
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("tun", out var tun) && tun.ValueKind == JsonValueKind.Object)
                if (tun.TryGetProperty("enable", out var en) && en.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    return en.GetBoolean();
            return false;
        }
        catch { return null; }
    }
}

/// <summary>
/// Zero-dependency Windows physical NIC byte-counter monitor using iphlpapi.dll GetIfTable2.
/// Strictly selects physical non-filter hardware adapters and excludes Wintun/Clash/VPN/Virtual NICs.
/// </summary>
public sealed class WindowsNicMonitor
{
    private static readonly string[] VirtualKeywords =
    {
        "wintun", "meta tunnel", "clash", "mihomo", "hyper-v", "vethernet", "vmware", "virtualbox",
        "vbox", "loopback", "bluetooth", "npcap", "tap-windows", "tailscale", "zerotier", "wireguard",
        "radmin", "hamachi", "sangfor", "easyconnect", "uu ", "vpn"
    };

    private readonly Dictionary<ulong, (ulong InOct, ulong OutOct)> _prev = new();

    public void ResetBaseline() => _prev.Clear();

    public (bool Available, long RxDelta, long TxDelta, string Label) Sample()
    {
        nint ptr = 0;
        try
        {
            if (GetIfTable2(out ptr) != 0 || ptr == 0) return (false, 0, 0, "");
            uint num = (uint)Marshal.ReadInt32(ptr);
            int rowSize = Marshal.SizeOf<MIB_IF_ROW2>();
            nint basePtr = ptr + 8; // NumEntries (4) + padding (4) -> 8-byte aligned MIB_IF_ROW2[0]

            long rxDelta = 0, txDelta = 0;
            var activeLuids = new HashSet<ulong>();
            var labels = new List<string>();

            for (uint i = 0; i < num; i++)
            {
                var row = Marshal.PtrToStructure<MIB_IF_ROW2>(basePtr + (nint)(i * rowSize));
                if (!IsPhysicalNic(in row)) continue;
                if (!activeLuids.Add(row.InterfaceLuid)) continue;

                if (_prev.TryGetValue(row.InterfaceLuid, out var prev))
                {
                    if (row.InOctets >= prev.InOct) rxDelta += (long)(row.InOctets - prev.InOct);
                    if (row.OutOctets >= prev.OutOct) txDelta += (long)(row.OutOctets - prev.OutOct);
                }
                _prev[row.InterfaceLuid] = (row.InOctets, row.OutOctets);

                string alias = (!string.IsNullOrWhiteSpace(row.Alias) ? row.Alias : row.Description).Trim('\0', ' ');
                if (!string.IsNullOrEmpty(alias) && !labels.Contains(alias)) labels.Add(alias);
            }

            foreach (var stale in _prev.Keys.Where(k => !activeLuids.Contains(k)).ToList())
                _prev.Remove(stale);

            if (activeLuids.Count == 0) return (false, 0, 0, "");
            return (true, rxDelta, txDelta, labels.Count > 0 ? string.Join(" + ", labels.Take(2)) : "物理网卡");
        }
        catch { return (false, 0, 0, ""); }
        finally { if (ptr != 0) try { FreeMibTable(ptr); } catch { } }
    }

    private static bool IsPhysicalNic(in MIB_IF_ROW2 row)
    {
        if (row.OperStatus != 1) return false;
        byte flags = row.InterfaceAndOperStatusFlags;
        if ((flags & 0x01) == 0 || (flags & 0x02) != 0 || (flags & 0x04) == 0) return false;
        if (row.Type is 24 or 131) return false;
        string hay = $"{row.Alias} {row.Description}".ToLowerInvariant();
        return !VirtualKeywords.Any(k => hay.Contains(k));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct MIB_IF_ROW2
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string Alias;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string Description;
        public uint PhysicalAddressLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PhysicalAddress;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PermanentPhysicalAddress;
        public uint Mtu, Type, TunnelType, MediaType, PhysicalMediumType, AccessType, DirectionType;
        public byte InterfaceAndOperStatusFlags;
        public uint OperStatus, AdminStatus, MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public ulong TransmitLinkSpeed, ReceiveLinkSpeed;
        public ulong InOctets, InUcastPkts, InNUcastPkts, InDiscards, InErrors, InUnknownProtos, InUcastOctets, InMulticastOctets, InBroadcastOctets;
        public ulong OutOctets, OutUcastPkts, OutNUcastPkts, OutDiscards, OutErrors, OutUcastOctets, OutMulticastOctets, OutBroadcastOctets, OutQLen;
    }

    [DllImport("iphlpapi.dll")] private static extern uint GetIfTable2(out nint table);
    [DllImport("iphlpapi.dll")] private static extern void FreeMibTable(nint memory);
}

/// <summary>
/// 100% schema-compatible atomic JSON persistence for clash_traffic_stats.json.
/// </summary>
public sealed class JsonTrafficStorage
{
    private readonly string _path;
    private readonly object _lock = new();
    private Dictionary<string, long[]> _daily = new();
    private Dictionary<string, long[]> _hourly = new();
    private Dictionary<string, Dictionary<string, Dictionary<string, long[]>>> _entities = new();

    public JsonTrafficStorage(string? statsPath = null)
    {
        _path = statsPath ?? ConfigStorage.TrafficStatsFile;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        Load();
    }

    private void Load()
    {
        if (!File.Exists(_path)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(_path, Encoding.UTF8));
            var root = doc.RootElement;
            if (root.TryGetProperty("daily", out var dObj) && dObj.ValueKind == JsonValueKind.Object)
                foreach (var p in dObj.EnumerateObject())
                    if (ReadLongArray(p.Value, 6) is { } arr) _daily[p.Name] = arr;

            if (root.TryGetProperty("hourly", out var hObj) && hObj.ValueKind == JsonValueKind.Object)
                foreach (var p in hObj.EnumerateObject())
                    if (ReadLongArray(p.Value, 6) is { } arr) _hourly[p.Name] = arr;

            if (root.TryGetProperty("entities", out var eObj) && eObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var dProp in eObj.EnumerateObject())
                {
                    if (dProp.Value.ValueKind != JsonValueKind.Object) continue;
                    var byKind = new Dictionary<string, Dictionary<string, long[]>>();
                    foreach (var kProp in dProp.Value.EnumerateObject())
                    {
                        if (kProp.Value.ValueKind != JsonValueKind.Object) continue;
                        var byName = new Dictionary<string, long[]>();
                        foreach (var nProp in kProp.Value.EnumerateObject())
                            if (ReadLongArray(nProp.Value, 4) is { } arr) byName[nProp.Name] = arr;
                        byKind[kProp.Name] = byName;
                    }
                    _entities[dProp.Name] = byKind;
                }
            }
        }
        catch { }
    }

    private static long[]? ReadLongArray(JsonElement el, int len)
    {
        if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() < len) return null;
        var arr = new long[len];
        for (int i = 0; i < len; i++) arr[i] = el[i].GetInt64();
        return arr;
    }

    private void PruneLocked()
    {
        string cutoffH = DateOnly.FromDateTime(DateTime.Today.AddDays(-14)).ToString("yyyy-MM-dd");
        foreach (var k in _hourly.Keys.Where(k => k.Length >= 10 && string.CompareOrdinal(k[..10], cutoffH) < 0).ToList())
            _hourly.Remove(k);
        string cutoffE = DateOnly.FromDateTime(DateTime.Today.AddDays(-30)).ToString("yyyy-MM-dd");
        foreach (var k in _entities.Keys.Where(k => string.CompareOrdinal(k, cutoffE) < 0).ToList())
            _entities.Remove(k);
    }

    private void SaveLocked()
    {
        PruneLocked();
        var payload = new
        {
            version = 1,
            updatedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            daily = _daily,
            hourly = _hourly,
            entities = _entities,
        };
        string tmp = _path + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(payload), Encoding.UTF8);
            File.Move(tmp, _path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    public void FlushDeltas(
        Dictionary<string, long[]> dailyDeltas,
        Dictionary<string, long[]> hourlyDeltas,
        Dictionary<(string Date, string Kind, string Name, string Route), long[]> entityDeltas)
    {
        if (dailyDeltas.Count == 0 && hourlyDeltas.Count == 0 && entityDeltas.Count == 0) return;
        lock (_lock)
        {
            foreach (var (d, vals) in dailyDeltas)
            {
                if (!_daily.TryGetValue(d, out var cur)) _daily[d] = cur = new long[6];
                for (int i = 0; i < 6; i++) cur[i] += vals[i];
            }
            foreach (var (h, vals) in hourlyDeltas)
            {
                if (!_hourly.TryGetValue(h, out var cur)) _hourly[h] = cur = new long[6];
                for (int i = 0; i < 6; i++) cur[i] += vals[i];
            }
            foreach (var ((d, kind, name, route), vals) in entityDeltas)
            {
                if (vals[0] == 0 && vals[1] == 0) continue;
                if (!_entities.TryGetValue(d, out var byKind)) _entities[d] = byKind = new();
                if (!byKind.TryGetValue(kind, out var byName)) byKind[kind] = byName = new();
                if (!byName.TryGetValue(name, out var arr)) byName[name] = arr = new long[4];
                if (route == "proxy") { arr[0] += vals[0]; arr[1] += vals[1]; }
                else if (route == "direct") { arr[2] += vals[0]; arr[3] += vals[1]; }
            }
            SaveLocked();
        }
    }

    private static TrafficTotals ToTotals(long[]? a) => a == null ? new TrafficTotals() : new TrafficTotals
    {
        ProxyUp = a[0], ProxyDown = a[1], DirectUp = a[2], DirectDown = a[3], TotalUp = a[4], TotalDown = a[5]
    };

    public TrafficTotals GetTotalsForDate(string dateStr) { lock (_lock) return ToTotals(_daily.GetValueOrDefault(dateStr)); }

    public TrafficTotals GetTotalsForRecentDays(int days)
    {
        string start = DateOnly.FromDateTime(DateTime.Today.AddDays(-(days - 1))).ToString("yyyy-MM-dd");
        var acc = new long[6];
        lock (_lock)
            foreach (var (d, vals) in _daily)
                if (string.CompareOrdinal(d, start) >= 0)
                    for (int i = 0; i < 6; i++) acc[i] += vals[i];
        return ToTotals(acc);
    }

    public TrafficTotals GetAllTimeTotals()
    {
        var acc = new long[6];
        lock (_lock)
            foreach (var vals in _daily.Values)
                for (int i = 0; i < 6; i++) acc[i] += vals[i];
        return ToTotals(acc);
    }

    public List<SeriesBarPoint> GetDailySeries(int days = 14)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var dates = Enumerable.Range(0, days).Select(i => today.AddDays(-(days - 1 - i)).ToString("yyyy-MM-dd")).ToList();
        Dictionary<string, long[]> snap;
        lock (_lock) snap = dates.Where(_daily.ContainsKey).ToDictionary(d => d, d => (long[])_daily[d].Clone());
        return dates.Select(d =>
        {
            snap.TryGetValue(d, out var r);
            return new SeriesBarPoint
            {
                Key = d, Label = d[5..],
                ProxyUp = r?[0] ?? 0, ProxyDown = r?[1] ?? 0, DirectUp = r?[2] ?? 0, DirectDown = r?[3] ?? 0
            };
        }).ToList();
    }

    public List<SeriesBarPoint> GetHourlySeries(string dateStr)
    {
        Dictionary<string, long[]> snap;
        lock (_lock) snap = _hourly.Where(kv => kv.Key.StartsWith(dateStr + " ")).ToDictionary(kv => kv.Key, kv => (long[])kv.Value.Clone());
        return Enumerable.Range(0, 24).Select(h =>
        {
            string key = $"{dateStr} {h:D2}";
            snap.TryGetValue(key, out var r);
            return new SeriesBarPoint
            {
                Key = $"{h:D2}:00", Label = $"{h:D2}",
                ProxyUp = r?[0] ?? 0, ProxyDown = r?[1] ?? 0, DirectUp = r?[2] ?? 0, DirectDown = r?[3] ?? 0
            };
        }).ToList();
    }

    public List<EntityStatItem> GetTopEntities(string dateStr, string kind, string route = "all", int limit = 30, int days = 1)
    {
        string start = DateOnly.FromDateTime(DateTime.Today.AddDays(-(days - 1))).ToString("yyyy-MM-dd");
        var merged = new Dictionary<string, long[]>();
        lock (_lock)
        {
            foreach (var (d, byKind) in _entities)
            {
                if (days <= 1 ? d != dateStr : string.CompareOrdinal(d, start) < 0) continue;
                if (!byKind.TryGetValue(kind, out var byName)) continue;
                foreach (var (name, arr) in byName)
                {
                    if (!merged.TryGetValue(name, out var cur)) merged[name] = cur = new long[4];
                    for (int i = 0; i < 4; i++) cur[i] += arr[i];
                }
            }
        }

        var items = new List<EntityStatItem>();
        foreach (var (name, a) in merged)
        {
            long pt = a[0] + a[1], dt = a[2] + a[3];
            if (route == "proxy" && pt <= 0) continue;
            if (route == "direct" && dt <= 0) continue;
            items.Add(new EntityStatItem { Name = name, ProxyUp = a[0], ProxyDown = a[1], DirectUp = a[2], DirectDown = a[3] });
        }

        return (route switch
        {
            "proxy" => items.OrderByDescending(x => x.ProxyTotal),
            "direct" => items.OrderByDescending(x => x.DirectTotal),
            _ => items.OrderByDescending(x => x.Total),
        }).Take(limit).ToList();
    }
}

/// <summary>
/// Background 3-mode (Clash TUN / Clash System Proxy + NIC bypass / Physical NIC Direct) collector.
/// </summary>
public sealed class ClashTrafficService : IDisposable
{
    private static readonly HashSet<string> DirectOutbounds = new(StringComparer.OrdinalIgnoreCase) { "DIRECT", "COMPATIBLE" };
    private static readonly HashSet<string> IgnoredOutbounds = new(StringComparer.OrdinalIgnoreCase) { "REJECT", "REJECT-DROP" };

    public TrafficConfig Config { get; private set; }
    public MihomoClient Client { get; }
    public JsonTrafficStorage Storage { get; }
    public WindowsNicMonitor NicMonitor { get; } = new();

    private readonly object _lock = new();
    private readonly object _syncLock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;

    private readonly Dictionary<string, (long Up, long Down, string Route, double Ts)> _seen = new();
    private bool _seeded;
    private long _lastCoreUp, _lastCoreDown;

    private bool _connected, _tunEnabled, _nicAvailable;
    private string _monitorMode = "offline", _nicLabel = "", _lastError = "";
    private double _lastCfgCheckMono, _nextClashRetryMono;
    private long _memoryBytes;
    private int _activeProxy, _activeDirect, _activeTotal;

    private TrafficTotals _session = new();
    private SpeedSample _speed = new();
    private readonly LinkedList<SpeedSample> _history = new();
    private List<ActiveConnectionItem> _activeConnections = new();

    private Dictionary<string, long[]> _pendingDaily = new();
    private Dictionary<string, long[]> _pendingHourly = new();
    private Dictionary<(string, string, string, string), long[]> _pendingEntities = new();
    private double _lastFlushMono = MonoSec();

    private double _bucketStart = MonoSec();
    private long[] _bucket = new long[6];
    private long _nicBucketRx, _nicBucketTx;
    private bool _nicSupplementInBucket, _nicSkippedLast = true;
    private int _uiActiveCount;

    private static double MonoSec() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public ClashTrafficService()
    {
        Config = LoadTrafficConfig();
        Client = new MihomoClient(Config);
        Storage = new JsonTrafficStorage();
    }

    public static TrafficConfig LoadTrafficConfig()
    {
        try
        {
            if (File.Exists(ConfigStorage.TrafficConfigFile))
            {
                var c = JsonSerializer.Deserialize<TrafficConfig>(File.ReadAllText(ConfigStorage.TrafficConfigFile));
                if (c != null) return c;
            }
        }
        catch { }
        return new TrafficConfig();
    }

    public static void SaveTrafficConfig(TrafficConfig cfg)
    {
        try
        {
            Directory.CreateDirectory(ConfigStorage.ConfigDir);
            string tmp = ConfigStorage.TrafficConfigFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
            File.Move(tmp, ConfigStorage.TrafficConfigFile, overwrite: true);
        }
        catch { }
    }

    public void Start()
    {
        if (_thread != null && _thread.IsAlive) return;
        _thread = new Thread(RunLoop) { IsBackground = true, Name = "ClashTrafficCollector" };
        _thread.Start();
    }

    public void Stop()
    {
        try { _cts.Cancel(); _wake.Set(); } catch { }
        try { _thread?.Join(1500); } catch { }
        FlushNow();
    }

    public void SetUiActive(bool active)
    {
        bool wake = false;
        lock (_lock)
        {
            _uiActiveCount = active ? _uiActiveCount + 1 : Math.Max(0, _uiActiveCount - 1);
            wake = active && _uiActiveCount > 0;
        }
        if (wake) _wake.Set();
    }

    public void ResetSession() { lock (_lock) _session = new TrafficTotals(); }

    public void ReconfigureClient(TrafficConfig cfg)
    {
        SaveTrafficConfig(cfg);
        lock (_lock)
        {
            Config = cfg;
            Client.UpdateConfig(cfg);
            _seeded = false;
            _seen.Clear();
            _connected = false;
            _lastError = "";
            _nextClashRetryMono = 0;
        }
        _wake.Set();
    }

    public bool CloseConnection(string connId) => Client.CloseConnection(connId);

    public void FlushNow()
    {
        lock (_syncLock)
        {
            Dictionary<string, long[]> d, h;
            Dictionary<(string, string, string, string), long[]> e;
            lock (_lock)
            {
                d = _pendingDaily; h = _pendingHourly; e = _pendingEntities;
                _pendingDaily = new(); _pendingHourly = new(); _pendingEntities = new();
                _lastFlushMono = MonoSec();
            }
            if (d.Count > 0 || h.Count > 0 || e.Count > 0) Storage.FlushDeltas(d, h, e);
        }
    }

    private void RunLoop()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            double t0 = MonoSec();
            bool uiActive, needNicNow;
            lock (_lock)
            {
                uiActive = _uiActiveCount > 0;
                needNicNow = !_connected || !_tunEnabled;
            }

            bool nicOk; long nicRx, nicTx; string nicLabel;
            if (needNicNow)
            {
                if (_nicSkippedLast) { NicMonitor.ResetBaseline(); _nicSkippedLast = false; }
                (nicOk, nicRx, nicTx, nicLabel) = NicMonitor.Sample();
            }
            else
            {
                _nicSkippedLast = true;
                lock (_lock) { nicOk = _nicAvailable; nicRx = 0; nicTx = 0; nicLabel = _nicLabel; }
            }

            if (_connected || t0 >= _nextClashRetryMono)
            {
                bool wasConn = _connected;
                try
                {
                    using var doc = Client.GetConnections();
                    double nowM = MonoSec();
                    if (!wasConn || (nowM - _lastCfgCheckMono) >= 10.0)
                    {
                        var tunFlag = Client.GetTunEnabled();
                        if (tunFlag.HasValue)
                        {
                            if (_tunEnabled && !tunFlag.Value)
                            {
                                NicMonitor.ResetBaseline();
                                NicMonitor.Sample();
                                _nicSkippedLast = false;
                            }
                            _tunEnabled = tunFlag.Value;
                        }
                        _lastCfgCheckMono = nowM;
                    }
                    ProcessSnapshot(doc.RootElement, nicOk, nicRx, nicTx, nicLabel, uiActive);
                }
                catch (Exception ex)
                {
                    _nextClashRetryMono = MonoSec() + 2.0;
                    if (_nicSkippedLast)
                    {
                        NicMonitor.ResetBaseline();
                        (nicOk, nicRx, nicTx, nicLabel) = NicMonitor.Sample();
                        _nicSkippedLast = false;
                    }
                    ProcessNicFallback(ex.Message, nicOk, nicRx, nicTx, nicLabel);
                }
            }
            else
            {
                ProcessNicFallback(_lastError, nicOk, nicRx, nicTx, nicLabel);
            }

            if ((MonoSec() - _lastFlushMono) >= 30.0) FlushNow();

            double interval = uiActive ? 0.5 : 1.0;
            int waitMs = Math.Max(50, (int)((interval - (MonoSec() - t0)) * 1000));
            _wake.WaitOne(waitMs);
        }
    }

    private static (string Route, string Outbound, string Group) ClassifyChains(JsonElement chainsEl)
    {
        if (chainsEl.ValueKind != JsonValueKind.Array || chainsEl.GetArrayLength() == 0)
            return ("direct", "DIRECT", "DIRECT");
        string outbound = (chainsEl[0].GetString() ?? "DIRECT").Trim();
        string group = chainsEl.GetArrayLength() > 1 ? (chainsEl[chainsEl.GetArrayLength() - 1].GetString() ?? outbound).Trim() : outbound;
        if (IgnoredOutbounds.Contains(outbound)) return ("reject", outbound, group);
        if (DirectOutbounds.Contains(outbound)) return ("direct", "DIRECT", group);
        return ("proxy", outbound, group);
    }

    private static string ExtractProcess(JsonElement meta)
    {
        if (meta.ValueKind != JsonValueKind.Object) return "系统 / 未知进程";
        if (meta.TryGetProperty("process", out var p) && !string.IsNullOrWhiteSpace(p.GetString()))
            return p.GetString()!.Trim();
        if (meta.TryGetProperty("processPath", out var pp) && !string.IsNullOrWhiteSpace(pp.GetString()))
            return Path.GetFileName(pp.GetString()!.Trim());
        return "系统 / 未知进程";
    }

    private static string ExtractHost(JsonElement meta)
    {
        if (meta.ValueKind != JsonValueKind.Object) return "未知目标";
        foreach (string key in new[] { "host", "sniffHost", "remoteDestination", "destinationIP" })
            if (meta.TryGetProperty(key, out var v) && !string.IsNullOrWhiteSpace(v.GetString()))
                return v.GetString()!.Trim();
        return "未知目标";
    }

    private void AddPendingLocked(string dateStr, string hourKey, long pu, long pd, long du, long dd, long tu, long td,
        List<(string Kind, string Name, string Route, long Up, long Down)> ents)
    {
        if ((pu | pd | du | dd | tu | td) != 0)
        {
            if (!_pendingDaily.TryGetValue(dateStr, out var da)) _pendingDaily[dateStr] = da = new long[6];
            da[0] += pu; da[1] += pd; da[2] += du; da[3] += dd; da[4] += tu; da[5] += td;
            if (!_pendingHourly.TryGetValue(hourKey, out var ha)) _pendingHourly[hourKey] = ha = new long[6];
            ha[0] += pu; ha[1] += pd; ha[2] += du; ha[3] += dd; ha[4] += tu; ha[5] += td;
        }
        foreach (var (kind, name, route, up, down) in ents)
        {
            if (up == 0 && down == 0) continue;
            var k = (dateStr, kind, name, route);
            if (!_pendingEntities.TryGetValue(k, out var ea)) _pendingEntities[k] = ea = new long[2];
            ea[0] += up; ea[1] += down;
        }
    }

    private void ProcessNicFallback(string errStr, bool nicOk, long nicRx, long nicTx, string nicLabel)
    {
        var nowDt = DateTime.Now;
        string dStr = nowDt.ToString("yyyy-MM-dd");
        string hKey = nowDt.ToString("yyyy-MM-dd HH");

        lock (_lock)
        {
            bool wasConn = _connected;
            _connected = false; _tunEnabled = false; _lastError = errStr;
            _seeded = false; _seen.Clear();
            _activeConnections = new(); _activeProxy = _activeDirect = _activeTotal = 0; _memoryBytes = 0;
            _nicBucketRx = _nicBucketTx = 0; _nicSupplementInBucket = false;

            if (wasConn) { _bucketStart = MonoSec(); _bucket = new long[6]; }
            _nicAvailable = nicOk; _nicLabel = nicLabel;

            if (nicOk)
            {
                _monitorMode = "nic_only";
                long du = Math.Max(0, nicTx), dd = Math.Max(0, nicRx);
                _session.DirectUp += du; _session.DirectDown += dd;
                _session.TotalUp += du; _session.TotalDown += dd;
                var ents = new List<(string, string, string, long, long)>();
                if (du > 0 || dd > 0)
                {
                    ents.Add(("process", "物理网卡直连 (Clash 已关闭)", "direct", du, dd));
                    ents.Add(("node", "NIC-DIRECT", "direct", du, dd));
                }
                AddPendingLocked(dStr, hKey, 0, 0, du, dd, du, dd, ents);
                _bucket[2] += du; _bucket[3] += dd; _bucket[4] += du; _bucket[5] += dd;
            }
            else
            {
                _monitorMode = "offline";
                _speed = new SpeedSample();
            }
        }
        EmitTickIfReady(!nicOk);
    }

    private void ProcessSnapshot(JsonElement root, bool nicOk, long nicRx, long nicTx, string nicLabel, bool buildConnList)
    {
        double nowMono = MonoSec();
        var nowDt = DateTime.Now;
        string dStr = nowDt.ToString("yyyy-MM-dd");
        string hKey = nowDt.ToString("yyyy-MM-dd HH");

        long coreUp = root.TryGetProperty("uploadTotal", out var uEl) ? uEl.GetInt64() : 0;
        long coreDown = root.TryGetProperty("downloadTotal", out var dEl) ? dEl.GetInt64() : 0;
        long memory = root.TryGetProperty("memory", out var mEl) ? mEl.GetInt64() : 0;
        bool hasConns = root.TryGetProperty("connections", out var connsEl) && connsEl.ValueKind == JsonValueKind.Array;

        lock (_lock)
        {
            _connected = true; _lastError = "";
            _nicAvailable = nicOk; _nicLabel = nicLabel;
            _monitorMode = _tunEnabled ? "clash_tun" : "clash_sysproxy";
            _memoryBytes = memory;

            if (!_seeded || coreUp < _lastCoreUp || coreDown < _lastCoreDown)
            {
                _seen.Clear();
                var formatted = new List<ActiveConnectionItem>();
                int pCnt = 0, dCnt = 0, totalCnt = 0;
                if (hasConns)
                {
                    foreach (var c in connsEl.EnumerateArray())
                    {
                        totalCnt++;
                        string cid = c.TryGetProperty("id", out var idP) ? (idP.GetString() ?? "") : "";
                        long up = c.TryGetProperty("upload", out var upP) ? upP.GetInt64() : 0;
                        long dn = c.TryGetProperty("download", out var dnP) ? dnP.GetInt64() : 0;
                        var (route, ob, grp) = c.TryGetProperty("chains", out var chP) ? ClassifyChains(chP) : ("direct", "DIRECT", "DIRECT");
                        if (route == "proxy") pCnt++; else if (route == "direct") dCnt++;
                        if (!string.IsNullOrEmpty(cid)) _seen[cid] = (up, dn, route, nowMono);
                        if (buildConnList) formatted.Add(FormatConn(c, route, ob, grp, 0, 0));
                    }
                }
                _lastCoreUp = coreUp; _lastCoreDown = coreDown; _seeded = true;
                _activeProxy = pCnt; _activeDirect = dCnt; _activeTotal = totalCnt;
                _activeConnections = formatted;
                _bucketStart = nowMono; _bucket = new long[6];
                _nicBucketRx = _nicBucketTx = 0; _nicSupplementInBucket = false;
                return;
            }

            long tu = Math.Max(0, coreUp - _lastCoreUp), td = Math.Max(0, coreDown - _lastCoreDown);
            _lastCoreUp = coreUp; _lastCoreDown = coreDown;

            long pu = 0, pd = 0, du = 0, dd = 0;
            int pCnt2 = 0, dCnt2 = 0, totalCnt2 = 0;
            var curIds = new HashSet<string>();
            var ents = new List<(string, string, string, long, long)>();
            var fmt2 = new List<ActiveConnectionItem>();

            if (hasConns)
            {
                foreach (var c in connsEl.EnumerateArray())
                {
                    totalCnt2++;
                    string cid = c.TryGetProperty("id", out var idP) ? (idP.GetString() ?? "") : "";
                    long up = c.TryGetProperty("upload", out var upP) ? upP.GetInt64() : 0;
                    long dn = c.TryGetProperty("download", out var dnP) ? dnP.GetInt64() : 0;
                    var (route, ob, grp) = c.TryGetProperty("chains", out var chP) ? ClassifyChains(chP) : ("direct", "DIRECT", "DIRECT");
                    if (route == "proxy") pCnt2++; else if (route == "direct") dCnt2++;

                    long cu, cd; double dtC;
                    if (!string.IsNullOrEmpty(cid) && _seen.TryGetValue(cid, out var prev))
                    {
                        cu = Math.Max(0, up - prev.Up); cd = Math.Max(0, dn - prev.Down);
                        dtC = Math.Max(0.1, nowMono - prev.Ts);
                    }
                    else { cu = up; cd = dn; dtC = 0.5; }

                    if (!string.IsNullOrEmpty(cid)) { curIds.Add(cid); _seen[cid] = (up, dn, route, nowMono); }

                    if (route == "proxy") { pu += cu; pd += cd; }
                    else if (route == "direct") { du += cu; dd += cd; }

                    if ((route is "proxy" or "direct") && (cu > 0 || cd > 0))
                    {
                        var meta = c.TryGetProperty("metadata", out var mP) ? mP : default;
                        ents.Add(("process", ExtractProcess(meta), route, cu, cd));
                        ents.Add(("host", ExtractHost(meta), route, cu, cd));
                        ents.Add(("node", ob, route, cu, cd));
                        if (!string.IsNullOrEmpty(grp) && grp != ob) ents.Add(("group", grp, route, cu, cd));
                    }
                    if (buildConnList) fmt2.Add(FormatConn(c, route, ob, grp, cu / dtC, cd / dtC));
                }
            }

            foreach (var stale in _seen.Keys.Where(k => !curIds.Contains(k)).ToList()) _seen.Remove(stale);

            _session.ProxyUp += pu; _session.ProxyDown += pd;
            _session.DirectUp += du; _session.DirectDown += dd;
            _session.TotalUp += tu; _session.TotalDown += td;
            _activeProxy = pCnt2; _activeDirect = dCnt2; _activeTotal = totalCnt2;
            if (buildConnList) _activeConnections = fmt2;

            AddPendingLocked(dStr, hKey, pu, pd, du, dd, tu, td, ents);
            _bucket[0] += pu; _bucket[1] += pd; _bucket[2] += du; _bucket[3] += dd; _bucket[4] += tu; _bucket[5] += td;
            if (!_tunEnabled && nicOk)
            {
                _nicBucketRx += Math.Max(0, nicRx);
                _nicBucketTx += Math.Max(0, nicTx);
                _nicSupplementInBucket = true;
            }
            else { _nicBucketRx = _nicBucketTx = 0; _nicSupplementInBucket = false; }
        }

        EmitTickIfReady(false);
    }

    private static ActiveConnectionItem FormatConn(JsonElement c, string route, string ob, string grp, double upSpd, double dnSpd)
    {
        var meta = c.TryGetProperty("metadata", out var mp) ? mp : default;
        string rule = c.TryGetProperty("rule", out var rp) ? (rp.GetString() ?? "") : "";
        string payload = c.TryGetProperty("rulePayload", out var pp) ? (pp.GetString() ?? "") : "";
        return new ActiveConnectionItem
        {
            Id = c.TryGetProperty("id", out var idp) ? (idp.GetString() ?? "") : "",
            Route = route,
            Process = ExtractProcess(meta),
            Host = ExtractHost(meta),
            Port = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("destinationPort", out var dp) ? (dp.GetString() ?? "") : "",
            Network = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("network", out var np) ? (np.GetString() ?? "").ToUpperInvariant() : "",
            Outbound = ob, Group = grp,
            Rule = string.IsNullOrEmpty(payload) ? rule : $"{rule} ({payload})",
            Upload = c.TryGetProperty("upload", out var up) ? up.GetInt64() : 0,
            Download = c.TryGetProperty("download", out var dn) ? dn.GetInt64() : 0,
            UpSpeed = Math.Round(upSpd, 1),
            DownSpeed = Math.Round(dnSpd, 1),
        };
    }

    private void EmitTickIfReady(bool forceZero)
    {
        double nowMono = MonoSec();
        lock (_lock)
        {
            double dtBucket = nowMono - _bucketStart;
            if (!forceZero && dtBucket < 0.95) return;

            double pu = 0, pd = 0, du = 0, dd = 0, tu = 0, td = 0;
            if (!forceZero)
            {
                if (_nicSupplementInBucket && _connected && !_tunEnabled)
                {
                    long clashU = Math.Max(_bucket[4], _bucket[0] + _bucket[2]);
                    long clashD = Math.Max(_bucket[5], _bucket[1] + _bucket[3]);
                    long ovU = clashU > 0 ? (long)(clashU * 0.06) + 512 : 0;
                    long ovD = clashD > 0 ? (long)(clashD * 0.06) + 512 : 0;
                    long byU = Math.Max(0, _nicBucketTx - clashU - ovU);
                    long byD = Math.Max(0, _nicBucketRx - clashD - ovD);
                    if (byU > 0 || byD > 0)
                    {
                        var nowDt = DateTime.Now;
                        _bucket[2] += byU; _bucket[3] += byD; _bucket[4] += byU; _bucket[5] += byD;
                        _session.DirectUp += byU; _session.DirectDown += byD;
                        _session.TotalUp += byU; _session.TotalDown += byD;
                        AddPendingLocked(nowDt.ToString("yyyy-MM-dd"), nowDt.ToString("yyyy-MM-dd HH"),
                            0, 0, byU, byD, byU, byD,
                            new() { ("process", "绕过系统代理 (物理网卡)", "direct", byU, byD), ("node", "NIC-DIRECT", "direct", byU, byD) });
                    }
                }
                double denom = Math.Max(0.5, dtBucket);
                pu = _bucket[0] / denom; pd = _bucket[1] / denom;
                du = _bucket[2] / denom; dd = _bucket[3] / denom;
                tu = Math.Max(_bucket[4] / denom, pu + du);
                td = Math.Max(_bucket[5] / denom, pd + dd);
            }

            _bucketStart = nowMono;
            _bucket = new long[6];
            _nicBucketRx = _nicBucketTx = 0;
            _nicSupplementInBucket = false;

            var sample = new SpeedSample
            {
                TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ProxyUp = Math.Round(pu, 1), ProxyDown = Math.Round(pd, 1),
                DirectUp = Math.Round(du, 1), DirectDown = Math.Round(dd, 1),
                TotalUp = Math.Round(tu, 1), TotalDown = Math.Round(td, 1),
            };
            _speed = sample;
            _history.AddLast(sample);
            while (_history.Count > 1800) _history.RemoveFirst();
        }
    }

    public (string Mode, double ProxyDown, double DirectDown, double ProxyUp, double DirectUp) GetTrayStatus()
    {
        lock (_lock) return (_monitorMode, _speed.ProxyDown, _speed.DirectDown, _speed.ProxyUp, _speed.DirectUp);
    }

    private TrafficTotals MergePendingLocked(TrafficTotals baseT, HashSet<string>? dates)
    {
        var outT = baseT.Clone();
        foreach (var (d, v) in _pendingDaily)
        {
            if (dates != null && !dates.Contains(d)) continue;
            outT.ProxyUp += v[0]; outT.ProxyDown += v[1];
            outT.DirectUp += v[2]; outT.DirectDown += v[3];
            outT.TotalUp += v[4]; outT.TotalDown += v[5];
        }
        return outT;
    }

    public TrafficOverview GetOverview()
    {
        string todayStr = DateTime.Today.ToString("yyyy-MM-dd");
        var recent7 = Enumerable.Range(0, 7).Select(i => DateTime.Today.AddDays(-i).ToString("yyyy-MM-dd")).ToHashSet();
        lock (_syncLock)
        {
            var dbToday = Storage.GetTotalsForDate(todayStr);
            var db7d = Storage.GetTotalsForRecentDays(7);
            var dbAll = Storage.GetAllTimeTotals();
            lock (_lock)
            {
                return new TrafficOverview
                {
                    Connected = _connected, Mode = _monitorMode, TunEnabled = _tunEnabled,
                    NicAvailable = _nicAvailable, NicLabel = _nicLabel, Error = _lastError,
                    Version = Client.Version, Endpoint = Client.ActiveEndpoint?.DisplayLabel() ?? "",
                    MemoryBytes = _memoryBytes,
                    ActiveProxy = _activeProxy, ActiveDirect = _activeDirect, ActiveTotal = _activeTotal,
                    Speed = _speed,
                    Session = _session.Clone(),
                    Today = MergePendingLocked(dbToday, new() { todayStr }),
                    Week = MergePendingLocked(db7d, recent7),
                    AllTime = MergePendingLocked(dbAll, null),
                };
            }
        }
    }

    public List<SpeedSample> GetHistory(int minutes = 5)
    {
        int lim = Math.Clamp(minutes * 60, 60, 1800);
        lock (_lock) return _history.TakeLast(lim).ToList();
    }

    public List<SeriesBarPoint> GetDailySeries(int days = 14) { FlushNow(); return Storage.GetDailySeries(days); }
    public List<SeriesBarPoint> GetHourlySeries(string? dateStr = null) { FlushNow(); return Storage.GetHourlySeries(dateStr ?? DateTime.Today.ToString("yyyy-MM-dd")); }
    public List<EntityStatItem> GetTopEntities(string kind, string route = "all", int days = 1, int limit = 30)
    {
        FlushNow();
        return Storage.GetTopEntities(DateTime.Today.ToString("yyyy-MM-dd"), kind, route, limit, days);
    }

    public (int All, int Proxy, int Direct, List<ActiveConnectionItem> Items) GetActiveConnections(string route = "all", string query = "", string sortBy = "speed")
    {
        string q = (query ?? "").Trim().ToLowerInvariant();
        List<ActiveConnectionItem> snap;
        int pCnt, dCnt;
        lock (_lock) { snap = _activeConnections.ToList(); pCnt = _activeProxy; dCnt = _activeDirect; }

        IEnumerable<ActiveConnectionItem> filtered = snap;
        if (route != "all") filtered = filtered.Where(c => c.Route == route);
        if (!string.IsNullOrEmpty(q))
            filtered = filtered.Where(c => $"{c.Process} {c.Host} {c.Outbound} {c.Group} {c.Rule}".ToLowerInvariant().Contains(q));

        filtered = sortBy switch
        {
            "total" => filtered.OrderByDescending(c => c.Upload + c.Download),
            "download" => filtered.OrderByDescending(c => c.Download),
            "upload" => filtered.OrderByDescending(c => c.Upload),
            _ => filtered.OrderByDescending(c => c.UpSpeed + c.DownSpeed).ThenByDescending(c => c.Upload + c.Download),
        };
        return (snap.Count, pCnt, dCnt, filtered.Take(200).ToList());
    }

    public void Dispose() => Stop();
}
