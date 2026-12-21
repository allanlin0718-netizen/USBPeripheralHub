using System.Text.Json.Serialization;

namespace USBPeripheralHub.Models;

public sealed class HidInterfaceInfo
{
    public string Path { get; set; } = "";
    public int InterfaceNumber { get; set; } = -1;
    public int UsagePage { get; set; }
    public int Usage { get; set; }
    public int ReleaseNumber { get; set; }
    public string ProductString { get; set; } = "";
    public string ManufacturerString { get; set; } = "";
    public string SerialNumber { get; set; } = "";
}

public sealed class DeviceInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Category { get; set; } = "HID"; // 鼠标 / 键盘 / 蓝牙 / HID / USB
    public string Connection { get; set; } = "USB HID";
    public int? Vid { get; set; }
    public int? Pid { get; set; }
    public string InstanceId { get; set; } = "";
    public List<HidInterfaceInfo> Interfaces { get; set; } = new();
    public int? BatteryPercent { get; set; }
    public string BatteryStatus { get; set; } = "";
    public int? BatteryVoltageMv { get; set; }
    public string BatterySource { get; set; } = "";
    public string Protocol { get; set; } = "";
    public string Note { get; set; } = "";

    public string VidPidText => (Vid.HasValue && Pid.HasValue) ? $"{Vid.Value:X4}:{Pid.Value:X4}" : "-";
    public string BatteryText => BatteryPercent.HasValue
        ? $"{BatteryPercent.Value}% {(string.IsNullOrEmpty(BatteryStatus) ? "电池供电" : BatteryStatus)}"
        : "--";
    public string ProtocolOrNote => !string.IsNullOrWhiteSpace(Note) ? Note : (!string.IsNullOrWhiteSpace(Protocol) ? Protocol : Manufacturer);
}

public sealed class DpiState
{
    public int CurrentDpi { get; set; } = 800;
    public int DefaultDpi { get; set; } = 800;
    public int MinDpi { get; set; } = 100;
    public int MaxDpi { get; set; } = 12800;
    public int Step { get; set; } = 50;
    public List<int> SupportedList { get; set; } = new();
    public int SensorIndex { get; set; }
}

public sealed class RgbZoneInfo
{
    public int ZoneIndex { get; set; }
    public string Name { get; set; } = "";
    public int LocationId { get; set; }
    public Dictionary<int, int> EffectMap { get; set; } = new();
}

public sealed class RgbCapabilities
{
    public int FeatureId { get; set; }
    public List<RgbZoneInfo> Zones { get; set; } = new();
    public bool SupportsWave { get; set; }
    public bool SupportsPerKey { get; set; }
}

public sealed class LightingProfile
{
    [JsonPropertyName("device_key")] public string DeviceKey { get; set; } = "";
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("mode")] public string Mode { get; set; } = "static";
    [JsonPropertyName("color_hex")] public string ColorHex { get; set; } = "#FF6B78";
    [JsonPropertyName("brightness")] public int Brightness { get; set; } = 50;
    [JsonPropertyName("period_ms")] public int PeriodMs { get; set; } = 3000;
    [JsonPropertyName("wave_direction")] public int WaveDirection { get; set; } = 1;
    [JsonPropertyName("zone_index")] public int ZoneIndex { get; set; } = -1;
    [JsonPropertyName("per_key_colors")] public Dictionary<string, string> PerKeyColors { get; set; } = new();
    [JsonPropertyName("reactive_enabled")] public bool ReactiveEnabled { get; set; } = true;
    [JsonPropertyName("reactive_color_hex")] public string ReactiveColorHex { get; set; } = "#FFFFFF";
    [JsonPropertyName("reactive_fade_ms")] public int ReactiveFadeMs { get; set; } = 900;

    public LightingProfile Clone(string? newKey = null) => new()
    {
        DeviceKey = newKey ?? DeviceKey,
        Enabled = Enabled,
        Mode = Mode,
        ColorHex = ColorHex,
        Brightness = Brightness,
        PeriodMs = PeriodMs,
        WaveDirection = WaveDirection,
        ZoneIndex = ZoneIndex,
        PerKeyColors = new Dictionary<string, string>(PerKeyColors),
        ReactiveEnabled = ReactiveEnabled,
        ReactiveColorHex = ReactiveColorHex,
        ReactiveFadeMs = ReactiveFadeMs,
    };
}

public sealed class LogitechDeviceState
{
    public string Name { get; set; } = "";
    public int Vid { get; set; } = 0x046D;
    public int Pid { get; set; }
    public int DeviceIndex { get; set; } = 0xFF;
    public string HidPath { get; set; } = "";
    public string DeviceType { get; set; } = "hid"; // mouse / keyboard / hid
    public string ProtocolVersion { get; set; } = "HID++ 2.0";
    public string ConnectionType { get; set; } = "USB";
    public int? BatteryPercent { get; set; }
    public int? BatteryVoltageMv { get; set; }
    public string BatteryStatus { get; set; } = "";
    public string BatteryFeature { get; set; } = "";
    public DpiState? Dpi { get; set; }
    public int? ReportRateHz { get; set; }
    public List<int> SupportedReportRates { get; set; } = new();
    public string OnboardMode { get; set; } = "";
    public RgbCapabilities? Rgb { get; set; }
    public int GKeyCount { get; set; }
    public bool IsSleeping { get; set; }
    public Dictionary<int, int> Features { get; set; } = new();

    public string DeviceRgbKey => $"{Vid:X4}:{Pid:X4}:{DeviceIndex}";
    public bool IsReceiver => Pid >= 0xC500 && Pid <= 0xC5FF;
    public bool IsPerKeyKeyboard => DeviceType == "keyboard" || (Rgb?.SupportsPerKey == true);
}

public sealed class CompXDeviceState
{
    public string Name { get; set; } = "";
    public int Vid { get; set; }
    public int Pid { get; set; }
    public string HidPath { get; set; } = "";
    public string ProtocolVariant { get; set; } = "CompX 17B (0x08)";
    public string ConnectionType { get; set; } = "2.4G 无线接收器";
    public int? BatteryPercent { get; set; }
    public int? BatteryVoltageMv { get; set; }
    public string BatteryStatus { get; set; } = "";
    public bool Charging { get; set; }
    public DpiState? Dpi { get; set; }
    public int ActiveDpiStage { get; set; }
    public int DpiStageCount { get; set; } = 4;
    public List<int> DpiStages { get; set; } = new();
    public int? ReportRateHz { get; set; }
    public List<int> SupportedReportRates { get; set; } = new() { 125, 250, 500, 1000, 2000, 4000, 8000 };
}

public sealed class MonitorInfo
{
    public string Id { get; set; } = "";
    public string GdiName { get; set; } = "";
    public string Name { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string ProductCode { get; set; } = "";
    public string Connection { get; set; } = "DisplayPort";
    public bool IsPrimary { get; set; }
    public bool IsInternal { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int RefreshHz { get; set; }
    public int PositionX { get; set; }
    public int PositionY { get; set; }
    public int? Brightness { get; set; }
    public int BrightnessMin { get; set; }
    public int BrightnessMax { get; set; } = 100;
    public int? Contrast { get; set; }
    public string ControlMethod { get; set; } = ""; // ddcci / wmi / none
    public string WmiInstance { get; set; } = "";
    public string Note { get; set; } = "";
    public nint HMonitor { get; set; }

    public string ResolutionText => (Width > 0 && Height > 0)
        ? (RefreshHz > 0 ? $"{Width} × {Height} @ {RefreshHz} Hz" : $"{Width} × {Height}")
        : "-";
}

public sealed class MacroStep
{
    [JsonPropertyName("action")] public string Action { get; set; } = "key_tap";
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("delay_ms")] public int DelayMs { get; set; }
}

public sealed class MacroItem
{
    [JsonPropertyName("id")] public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    [JsonPropertyName("name")] public string Name { get; set; } = "新建宏";
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("trigger_key")] public string TriggerKey { get; set; } = "MOUSE_X1";
    [JsonPropertyName("mode")] public string Mode { get; set; } = "once"; // once / hold / toggle
    [JsonPropertyName("suppress_trigger")] public bool SuppressTrigger { get; set; } = true;
    [JsonPropertyName("repeat_interval_ms")] public int RepeatIntervalMs { get; set; } = 45;
    [JsonPropertyName("steps")] public List<MacroStep> Steps { get; set; } = new();
}

public sealed class AppSettings
{
    [JsonPropertyName("macro_global_enabled")] public bool MacroGlobalEnabled { get; set; }
    [JsonPropertyName("dpi_presets")] public List<int> DpiPresets { get; set; } = new() { 400, 800, 1200, 1600, 2400, 3200 };
    [JsonPropertyName("poll_interval_sec")] public int PollIntervalSec { get; set; } = 300;
    [JsonPropertyName("minimize_to_tray")] public bool MinimizeToTray { get; set; } = true;
    [JsonPropertyName("auto_restore_lighting")] public bool AutoRestoreLighting { get; set; } = true;
    [JsonPropertyName("keyboard_idle_sleep_sec")] public double KeyboardIdleSleepSec { get; set; } = 30.0;
    [JsonPropertyName("is_light_theme")] public bool IsLightTheme { get; set; } = false;
}

public sealed record KeyDef(
    string Code,
    string Label,
    byte LedId,
    double Row,
    double Col,
    double Width = 1.0,
    double Height = 1.0,
    string Group = "alpha"
);
