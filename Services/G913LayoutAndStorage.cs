using System.IO;
using System.Text.Json;
using USBPeripheralHub.Models;

namespace USBPeripheralHub.Services;

public static class G913Layout
{
    public const string PerKeyProfileKey = "G913_TKL_PER_KEY";

    public static readonly IReadOnlyList<KeyDef> FullKeys = new KeyDef[]
    {
        new("G_LOGO", "G", 210, -0.82, 0.0, 1.0, 0.62, "top"),
        new("M1", "M1", 185, -0.82, 3.35, 0.92, 0.62, "top"),
        new("M2", "M2", 186, -0.82, 4.35, 0.92, 0.62, "top"),
        new("M3", "M3", 187, -0.82, 5.35, 0.92, 0.62, "top"),
        new("MR", "MR", 188, -0.82, 6.35, 0.92, 0.62, "top"),
        new("LIGHTSPEED", "LS", 158, -0.82, 7.85, 0.92, 0.62, "top"),
        new("BT_KEY", "BT", 159, -0.82, 8.85, 0.92, 0.62, "top"),
        new("GAME_MODE", "游戏", 153, -0.82, 9.85, 0.92, 0.62, "top"),
        new("BRIGHT_KEY", "亮度", 154, -0.82, 10.85, 0.92, 0.62, "top"),
        new("MEDIA_PREV", "⏮", 160, 0.12, 20.05, 0.95, 0.72, "top"),
        new("MEDIA_PLAY", "⏯", 155, 0.12, 21.07, 0.95, 0.72, "top"),
        new("MEDIA_NEXT", "⏭", 157, 0.12, 22.08, 0.95, 0.72, "top"),
        new("MEDIA_MUTE", "🔇", 156, 0.12, 23.1, 0.95, 0.72, "top"),
        new("G1", "G1", 180, 1.0, 0.0, 1.0, 1.0, "gkey"),
        new("G2", "G2", 181, 2.0, 0.0, 1.0, 1.0, "gkey"),
        new("G3", "G3", 182, 3.0, 0.0, 1.0, 1.0, "gkey"),
        new("G4", "G4", 183, 4.0, 0.0, 1.0, 1.0, "gkey"),
        new("G5", "G5", 184, 5.0, 0.0, 1.0, 1.0, "gkey"),
        new("ESC", "Esc", 38, 0.0, 1.35, 1.0, 1.0, "func"),
        new("F1", "F1", 55, 0.0, 3.35, 1.0, 1.0, "func"),
        new("F2", "F2", 56, 0.0, 4.35, 1.0, 1.0, "func"),
        new("F3", "F3", 57, 0.0, 5.35, 1.0, 1.0, "func"),
        new("F4", "F4", 58, 0.0, 6.35, 1.0, 1.0, "func"),
        new("F5", "F5", 59, 0.0, 7.85, 1.0, 1.0, "func"),
        new("F6", "F6", 60, 0.0, 8.85, 1.0, 1.0, "func"),
        new("F7", "F7", 61, 0.0, 9.85, 1.0, 1.0, "func"),
        new("F8", "F8", 62, 0.0, 10.85, 1.0, 1.0, "func"),
        new("F9", "F9", 63, 0.0, 12.35, 1.0, 1.0, "func"),
        new("F10", "F10", 64, 0.0, 13.35, 1.0, 1.0, "func"),
        new("F11", "F11", 65, 0.0, 14.35, 1.0, 1.0, "func"),
        new("F12", "F12", 66, 0.0, 15.35, 1.0, 1.0, "func"),
        new("PRTSC", "Prt", 67, 0.0, 16.7, 1.0, 1.0, "nav"),
        new("SCRLK", "Scr", 68, 0.0, 17.7, 1.0, 1.0, "nav"),
        new("PAUSE", "Pau", 69, 0.0, 18.7, 1.0, 1.0, "nav"),
        new("GRAVE", "`", 50, 1.0, 1.35, 1.0, 1.0, "num"),
        new("1", "1", 27, 1.0, 2.35, 1.0, 1.0, "num"),
        new("2", "2", 28, 1.0, 3.35, 1.0, 1.0, "num"),
        new("3", "3", 29, 1.0, 4.35, 1.0, 1.0, "num"),
        new("4", "4", 30, 1.0, 5.35, 1.0, 1.0, "num"),
        new("5", "5", 31, 1.0, 6.35, 1.0, 1.0, "num"),
        new("6", "6", 32, 1.0, 7.35, 1.0, 1.0, "num"),
        new("7", "7", 33, 1.0, 8.35, 1.0, 1.0, "num"),
        new("8", "8", 34, 1.0, 9.35, 1.0, 1.0, "num"),
        new("9", "9", 35, 1.0, 10.35, 1.0, 1.0, "num"),
        new("0", "0", 36, 1.0, 11.35, 1.0, 1.0, "num"),
        new("MINUS", "-", 42, 1.0, 12.35, 1.0, 1.0, "num"),
        new("EQUALS", "=", 43, 1.0, 13.35, 1.0, 1.0, "num"),
        new("BACKSPACE", "Back", 39, 1.0, 14.35, 2.0, 1.0, "mod"),
        new("INSERT", "Ins", 70, 1.0, 16.7, 1.0, 1.0, "nav"),
        new("HOME", "Hom", 71, 1.0, 17.7, 1.0, 1.0, "nav"),
        new("PAGEUP", "PgU", 72, 1.0, 18.7, 1.0, 1.0, "nav"),
        new("NUMLOCK", "Num", 80, 1.0, 20.05, 1.0, 1.0, "numpad"),
        new("NUM_DIV", "/", 81, 1.0, 21.05, 1.0, 1.0, "numpad"),
        new("NUM_MUL", "*", 82, 1.0, 22.05, 1.0, 1.0, "numpad"),
        new("NUM_MINUS", "-", 83, 1.0, 23.05, 1.0, 1.0, "numpad"),
        new("TAB", "Tab", 40, 2.0, 1.35, 1.5, 1.0, "mod"),
        new("Q", "Q", 17, 2.0, 2.85, 1.0, 1.0, "alpha"),
        new("W", "W", 23, 2.0, 3.85, 1.0, 1.0, "alpha"),
        new("E", "E", 5, 2.0, 4.85, 1.0, 1.0, "alpha"),
        new("R", "R", 18, 2.0, 5.85, 1.0, 1.0, "alpha"),
        new("T", "T", 20, 2.0, 6.85, 1.0, 1.0, "alpha"),
        new("Y", "Y", 25, 2.0, 7.85, 1.0, 1.0, "alpha"),
        new("U", "U", 21, 2.0, 8.85, 1.0, 1.0, "alpha"),
        new("I", "I", 9, 2.0, 9.85, 1.0, 1.0, "alpha"),
        new("O", "O", 15, 2.0, 10.85, 1.0, 1.0, "alpha"),
        new("P", "P", 16, 2.0, 11.85, 1.0, 1.0, "alpha"),
        new("LBRACKET", "[", 44, 2.0, 12.85, 1.0, 1.0, "alpha"),
        new("RBRACKET", "]", 45, 2.0, 13.85, 1.0, 1.0, "alpha"),
        new("BACKSLASH", "\\", 46, 2.0, 14.85, 1.5, 1.0, "alpha"),
        new("DELETE", "Del", 73, 2.0, 16.7, 1.0, 1.0, "nav"),
        new("END", "End", 74, 2.0, 17.7, 1.0, 1.0, "nav"),
        new("PAGEDOWN", "PgD", 75, 2.0, 18.7, 1.0, 1.0, "nav"),
        new("NUM7", "7", 92, 2.0, 20.05, 1.0, 1.0, "numpad"),
        new("NUM8", "8", 93, 2.0, 21.05, 1.0, 1.0, "numpad"),
        new("NUM9", "9", 94, 2.0, 22.05, 1.0, 1.0, "numpad"),
        new("NUM_PLUS", "+", 84, 2.0, 23.05, 1.0, 2.0, "numpad"),
        new("CAPSLOCK", "Caps", 54, 3.0, 1.35, 1.75, 1.0, "mod"),
        new("A", "A", 1, 3.0, 3.1, 1.0, 1.0, "alpha"),
        new("S", "S", 19, 3.0, 4.1, 1.0, 1.0, "alpha"),
        new("D", "D", 4, 3.0, 5.1, 1.0, 1.0, "alpha"),
        new("F", "F", 6, 3.0, 6.1, 1.0, 1.0, "alpha"),
        new("G", "G", 7, 3.0, 7.1, 1.0, 1.0, "alpha"),
        new("H", "H", 8, 3.0, 8.1, 1.0, 1.0, "alpha"),
        new("J", "J", 10, 3.0, 9.1, 1.0, 1.0, "alpha"),
        new("K", "K", 11, 3.0, 10.1, 1.0, 1.0, "alpha"),
        new("L", "L", 12, 3.0, 11.1, 1.0, 1.0, "alpha"),
        new("SEMICOLON", ";", 48, 3.0, 12.1, 1.0, 1.0, "alpha"),
        new("QUOTE", "'", 49, 3.0, 13.1, 1.0, 1.0, "alpha"),
        new("ENTER", "Enter", 37, 3.0, 14.1, 2.25, 1.0, "mod"),
        new("NUM4", "4", 89, 3.0, 20.05, 1.0, 1.0, "numpad"),
        new("NUM5", "5", 90, 3.0, 21.05, 1.0, 1.0, "numpad"),
        new("NUM6", "6", 91, 3.0, 22.05, 1.0, 1.0, "numpad"),
        new("LSHIFT", "Shift", 105, 4.0, 1.35, 2.25, 1.0, "mod"),
        new("Z", "Z", 26, 4.0, 3.6, 1.0, 1.0, "alpha"),
        new("X", "X", 24, 4.0, 4.6, 1.0, 1.0, "alpha"),
        new("C", "C", 3, 4.0, 5.6, 1.0, 1.0, "alpha"),
        new("V", "V", 22, 4.0, 6.6, 1.0, 1.0, "alpha"),
        new("B", "B", 2, 4.0, 7.6, 1.0, 1.0, "alpha"),
        new("N", "N", 14, 4.0, 8.6, 1.0, 1.0, "alpha"),
        new("M", "M", 13, 4.0, 9.6, 1.0, 1.0, "alpha"),
        new("COMMA", ",", 51, 4.0, 10.6, 1.0, 1.0, "alpha"),
        new("PERIOD", ".", 52, 4.0, 11.6, 1.0, 1.0, "alpha"),
        new("SLASH", "/", 53, 4.0, 12.6, 1.0, 1.0, "alpha"),
        new("RSHIFT", "Shift", 109, 4.0, 13.6, 2.75, 1.0, "mod"),
        new("UP", "↑", 79, 4.0, 17.7, 1.0, 1.0, "arrow"),
        new("NUM1", "1", 86, 4.0, 20.05, 1.0, 1.0, "numpad"),
        new("NUM2", "2", 87, 4.0, 21.05, 1.0, 1.0, "numpad"),
        new("NUM3", "3", 88, 4.0, 22.05, 1.0, 1.0, "numpad"),
        new("NUM_ENTER", "Ent", 85, 4.0, 23.05, 1.0, 2.0, "numpad"),
        new("LCTRL", "Ctrl", 104, 5.0, 1.35, 1.25, 1.0, "mod"),
        new("LWIN", "Win", 107, 5.0, 2.6, 1.25, 1.0, "mod"),
        new("LALT", "Alt", 106, 5.0, 3.85, 1.25, 1.0, "mod"),
        new("SPACE", "Space", 41, 5.0, 5.1, 6.25, 1.0, "mod"),
        new("RALT", "Alt", 110, 5.0, 11.35, 1.25, 1.0, "mod"),
        new("RWIN", "Win", 111, 5.0, 12.6, 1.25, 1.0, "mod"),
        new("MENU", "Menu", 98, 5.0, 13.85, 1.25, 1.0, "mod"),
        new("RCTRL", "Ctrl", 108, 5.0, 15.1, 1.25, 1.0, "mod"),
        new("LEFT", "←", 77, 5.0, 16.7, 1.0, 1.0, "arrow"),
        new("DOWN", "↓", 78, 5.0, 17.7, 1.0, 1.0, "arrow"),
        new("RIGHT", "→", 76, 5.0, 18.7, 1.0, 1.0, "arrow"),
        new("NUM0", "0", 95, 5.0, 20.05, 2.0, 1.0, "numpad"),
        new("NUM_DOT", ".", 96, 5.0, 22.05, 1.0, 1.0, "numpad"),
    };

    public static readonly Dictionary<string, byte> KeyCodeToLedId =
        FullKeys.ToDictionary(k => k.Code, k => k.LedId, StringComparer.OrdinalIgnoreCase);

    public static readonly HashSet<byte> InvalidG913LedIds = new()
    {
        0x9A, 0x9F, 0xA0, 0xB9, 0xBA, 0xBB, 0xBC
    };

    public static readonly byte[] AllValidG913BlackLeds =
        FullKeys.Select(k => k.LedId)
            .Concat(new byte[] { 0x2F, 0x61, 0x63, 0x64, 0x65, 0x66, 0x67 })
            .Where(id => !InvalidG913LedIds.Contains(id))
            .Distinct()
            .OrderBy(id => id)
            .ToArray();

    public static Dictionary<string, string> BuildPresetMap(string presetName)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in FullKeys)
        {
            string color = presetName switch
            {
                "sakura" => "#FF6B78",
                "fps" => k.Code is "W" or "A" or "S" or "D" or "LSHIFT" or "LCTRL" or "SPACE"
                    ? "#38BDF8"
                    : (k.Group == "gkey" ? "#FB7185" : (k.Group == "num" ? "#A78BFA" : "#1E293B")),
                "cyber" => k.Col < 8 ? "#FF2E93" : (k.Col < 16 ? "#7C3AED" : "#00E5FF"),
                "office" => "#FFE4B5",
                "ice" => "#38BDF8",
                "off" => "#000000",
                _ => "#FF6B78",
            };
            map[k.Code] = color;
        }
        return map;
    }

    public static (byte R, byte G, byte B) ParseHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return (0x3B, 0x82, 0xF6);
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 6 &&
            byte.TryParse(s[0..2], System.Globalization.NumberStyles.HexNumber, null, out byte r) &&
            byte.TryParse(s[2..4], System.Globalization.NumberStyles.HexNumber, null, out byte g) &&
            byte.TryParse(s[4..6], System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            return (r, g, b);
        }
        return (0x3B, 0x82, 0xF6);
    }

    public static (byte R, byte G, byte B) ScaleBrightness(byte r, byte g, byte b, int brightness)
    {
        double f = Math.Clamp(brightness, 0, 100) / 100.0;
        return (
            (byte)Math.Clamp((int)Math.Round(r * f), 0, 255),
            (byte)Math.Clamp((int)Math.Round(g * f), 0, 255),
            (byte)Math.Clamp((int)Math.Round(b * f), 0, 255)
        );
    }

    public static string LerpHex(string hexA, string hexB, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        var (r1, g1, b1) = ParseHex(hexA);
        var (r2, g2, b2) = ParseHex(hexB);
        byte r = (byte)Math.Clamp((int)Math.Round(r1 + (r2 - r1) * t), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round(g1 + (g2 - g1) * t), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round(b1 + (b2 - b1) * t), 0, 255);
        return $"#{r:X2}{g:X2}{b:X2}";
    }
}

public static class ConfigStorage
{
    public static readonly string ConfigDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".usb_peripheral_hub");

    public static readonly string SettingsFile = Path.Combine(ConfigDir, "settings.json");
    public static readonly string LightingFile = Path.Combine(ConfigDir, "lighting.json");
    public static readonly string MacrosFile = Path.Combine(ConfigDir, "macros.json");
    public static readonly string TrafficStatsFile = Path.Combine(ConfigDir, "clash_traffic_stats.json");
    public static readonly string TrafficConfigFile = Path.Combine(ConfigDir, "clash_traffic_config.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    static ConfigStorage()
    {
        try { Directory.CreateDirectory(ConfigDir); } catch { }
    }

    public static AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile), JsonOpts);
                if (s != null)
                {
                    if (s.DpiPresets == null || s.DpiPresets.Count == 0)
                        s.DpiPresets = new() { 400, 800, 1200, 1600, 2400, 3200 };
                    return s;
                }
            }
        }
        catch { }
        return new AppSettings();
    }

    public static void SaveSettings(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings, JsonOpts));
        }
        catch { }
    }

    public static Dictionary<string, LightingProfile> LoadLightingProfiles()
    {
        try
        {
            if (File.Exists(LightingFile))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, LightingProfile>>(File.ReadAllText(LightingFile), JsonOpts);
                if (d != null) return d;
            }
        }
        catch { }
        return new Dictionary<string, LightingProfile>();
    }

    public static void SaveLightingProfiles(Dictionary<string, LightingProfile> profiles)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(LightingFile, JsonSerializer.Serialize(profiles, JsonOpts));
        }
        catch { }
    }

    public static List<MacroItem> LoadMacros()
    {
        try
        {
            if (File.Exists(MacrosFile))
            {
                var list = JsonSerializer.Deserialize<List<MacroItem>>(File.ReadAllText(MacrosFile), JsonOpts);
                if (list != null) return list;
            }
        }
        catch { }
        return new List<MacroItem>();
    }

    public static void SaveMacros(List<MacroItem> macros)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(MacrosFile, JsonSerializer.Serialize(macros, JsonOpts));
        }
        catch { }
    }
}
