using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace USBPeripheralHub.Services;

/// <summary>
/// CoreFan-aligned color token &amp; Day/Night theme engine:
/// Night = low-saturation graphite gray (#13161B) + mist steel blue (#7CA1C2) + sage (#86B3A0)
/// Day   = crisp xuan-paper off-white (#F2F4F8) + mist slate blue (#567FA3) + moss (#2E7D60)
/// </summary>
public static class ThemeService
{
    public static bool IsLightTheme { get; private set; }
    public static event Action<bool>? ThemeChanged;

    public static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static void ApplyTheme(bool isLight)
    {
        IsLightTheme = isLight;
        var res = Application.Current?.Resources;
        if (res is null) return;

        if (!isLight)
        {
            // 🌙 夜间模式（CoreFan 清淡低饱和石墨灰 + 雾钢蓝）
            SetBrush(res, "BgPrimary", "#13161B");
            SetBrush(res, "BgCard", "#1A1E25");
            SetBrush(res, "BgCardHover", "#20252E");
            SetBrush(res, "BgSubtle", "#151920");
            SetBrush(res, "BgCardItem", "#191E27");
            SetBrush(res, "BgCardItemHover", "#1F2530");
            SetBrush(res, "BgCardItemSelected", "#202A36");
            SetBrush(res, "BgInput", "#14171D");
            SetBrush(res, "BgPopup", "#1B2028");
            SetBrush(res, "BgBadge", "#20252F");

            SetBrush(res, "BorderBrushSubtle", "#262C36");
            SetBrush(res, "BorderSubtleInner", "#242A34");
            SetBrush(res, "BorderCardItem", "#262D38");
            SetBrush(res, "BorderCardItemHover", "#323B49");
            SetBrush(res, "BorderInput", "#2C3340");
            SetBrush(res, "BorderPopup", "#313947");
            SetBrush(res, "BorderBadge", "#2B323F");
            SetBrush(res, "BorderBrushActive", "#5C7D99");
            SetBrush(res, "WindowOuterBorder", "#282F3A");

            SetBrush(res, "TextPrimary", "#E6ECF2");
            SetBrush(res, "TextBody", "#CBD4DF");
            SetBrush(res, "TextSectionLabel", "#94A3B8");
            SetBrush(res, "TextSubMetric", "#A9BCD0");
            SetBrush(res, "TextSecondary", "#8A94A2");
            SetBrush(res, "TextMuted", "#646F7E");
            SetBrush(res, "TextBadge", "#A0ACB9");

            SetBrush(res, "AccentPrimary", "#7CA1C2");
            SetBrush(res, "AccentSecondary", "#849BB3");
            SetBrush(res, "AccentBar", "#728FA9");
            SetBrush(res, "AccentSage", "#86B3A0");
            SetBrush(res, "AccentWarn", "#D4AF73");
            SetBrush(res, "AccentDanger", "#D67E7E");
            SetBrush(res, "ProgressTrack", "#242A34");

            SetBrush(res, "PillBtnBg", "#20252F");
            SetBrush(res, "PillBtnHover", "#272E3A");
            SetBrush(res, "PillBtnPressed", "#1C212A");
            SetBrush(res, "PillBtnBorder", "#2D3440");
            SetBrush(res, "PillBtnFg", "#C6D0DC");
            SetBrush(res, "PillBtnFgHover", "#E6ECF2");

            // Restrained Mist-Steel Primary CTA (no glaring neon white block)
            SetBrush(res, "PrimaryBtnBg", "#283645");
            SetBrush(res, "PrimaryBtnHover", "#324457");
            SetBrush(res, "PrimaryBtnPressed", "#222E3B");
            SetBrush(res, "PrimaryBtnBorder", "#4C6A85");
            SetBrush(res, "PrimaryBtnFg", "#ECF2F8");

            SetBrush(res, "SuccessBtnBg", "#1E2E29");
            SetBrush(res, "SuccessBtnHover", "#253A33");
            SetBrush(res, "SuccessBtnBorder", "#3B6656");
            SetBrush(res, "SuccessBtnFg", "#9EC8B6");

            SetBrush(res, "DangerBtnBg", "#2E2022");
            SetBrush(res, "DangerBtnHover", "#3B282B");
            SetBrush(res, "DangerBtnBorder", "#6E4246");
            SetBrush(res, "DangerBtnFg", "#E0A0A0");

            SetBrush(res, "PillBlueBg", "#1D2834");
            SetBrush(res, "PillBlueBorder", "#31475C");
            SetBrush(res, "PillBlueFg", "#9EC0DF");

            SetBrush(res, "PillGreenBg", "#1B2A25");
            SetBrush(res, "PillGreenBorder", "#2F5246");
            SetBrush(res, "PillGreenFg", "#95C4B0");

            SetBrush(res, "PillAmberBg", "#2B2418");
            SetBrush(res, "PillAmberBorder", "#594829");
            SetBrush(res, "PillAmberFg", "#DEC18D");

            SetBrush(res, "RadioTrackBg", "#12151A");
            SetBrush(res, "RadioTrackBorder", "#1F242D");
            SetBrush(res, "RadioHoverBg", "#1C2129");
            SetBrush(res, "RadioHoverFg", "#D8E0E8");
            SetBrush(res, "RadioCheckedBg", "#27313E");
            SetBrush(res, "RadioCheckedBorder", "#354354");
            SetBrush(res, "RadioCheckedFg", "#ECF2F8");

            SetBrush(res, "BrandBadgeBg", "#1F252F");
            SetBrush(res, "BrandBadgeBorder", "#2F3846");
            SetBrush(res, "BrandBadgeFg", "#9AB0C6");

            SetBrush(res, "ComboItemHoverBg", "#252C37");
            SetBrush(res, "ComboItemSelectedBg", "#2A3644");
            SetBrush(res, "ComboItemSelectedFg", "#EDF2F7");

            SetBrush(res, "ScrollThumbBrush", "#343D4B");
            SetBrush(res, "ScrollThumbHoverBrush", "#495668");
            SetBrush(res, "CaptionBtnHoverBg", "#232934");
            SetBrush(res, "SliderThumbFill", "#DCE5EE");
            SetBrush(res, "SliderThumbStroke", "#1A1E25");
            SetBrush(res, "GridHeaderBg", "#161A21");
            SetBrush(res, "GridRowHoverBg", "#1E242D");
            SetBrush(res, "GridRowSelectedBg", "#222C38");
            SetBrushKey(res, SystemColors.HighlightBrushKey, "#222C38");
            SetBrushKey(res, SystemColors.HighlightTextBrushKey, "#ECF2F8");
            SetBrushKey(res, SystemColors.InactiveSelectionHighlightBrushKey, "#202A36");
            SetBrushKey(res, SystemColors.InactiveSelectionHighlightTextBrushKey, "#E6ECF2");
        }
        else
        {
            // ☀ 白天模式（CoreFan 清爽宣纸灰白 + 低饱和雾蓝）
            SetBrush(res, "BgPrimary", "#F2F4F8");
            SetBrush(res, "BgCard", "#FFFFFF");
            SetBrush(res, "BgCardHover", "#F7F9FC");
            SetBrush(res, "BgSubtle", "#F4F6FA");
            SetBrush(res, "BgCardItem", "#FFFFFF");
            SetBrush(res, "BgCardItemHover", "#EEF2F7");
            SetBrush(res, "BgCardItemSelected", "#E4EEF8");
            SetBrush(res, "BgInput", "#FFFFFF");
            SetBrush(res, "BgPopup", "#FFFFFF");
            SetBrush(res, "BgBadge", "#EDF1F6");

            SetBrush(res, "BorderBrushSubtle", "#E1E6EE");
            SetBrush(res, "BorderSubtleInner", "#E6ECF2");
            SetBrush(res, "BorderCardItem", "#DCE3EC");
            SetBrush(res, "BorderCardItemHover", "#C2CEDC");
            SetBrush(res, "BorderInput", "#CFD7E2");
            SetBrush(res, "BorderPopup", "#CBD4E0");
            SetBrush(res, "BorderBadge", "#DAE2EC");
            SetBrush(res, "BorderBrushActive", "#5B82A6");
            SetBrush(res, "WindowOuterBorder", "#CFD7E3");

            SetBrush(res, "TextPrimary", "#1E2631");
            SetBrush(res, "TextBody", "#344152");
            SetBrush(res, "TextSectionLabel", "#5C6B7D");
            SetBrush(res, "TextSubMetric", "#47698A");
            SetBrush(res, "TextSecondary", "#6D7A8A");
            SetBrush(res, "TextMuted", "#8894A4");
            SetBrush(res, "TextBadge", "#4F5E70");

            SetBrush(res, "AccentPrimary", "#567FA3");
            SetBrush(res, "AccentSecondary", "#6384A3");
            SetBrush(res, "AccentBar", "#668CAE");
            SetBrush(res, "AccentSage", "#2E7D60");
            SetBrush(res, "AccentWarn", "#B5791E");
            SetBrush(res, "AccentDanger", "#C24646");
            SetBrush(res, "ProgressTrack", "#E3E8F0");

            SetBrush(res, "PillBtnBg", "#F4F6FA");
            SetBrush(res, "PillBtnHover", "#E8EEF5");
            SetBrush(res, "PillBtnPressed", "#DCE4EE");
            SetBrush(res, "PillBtnBorder", "#D2DBE6");
            SetBrush(res, "PillBtnFg", "#384554");
            SetBrush(res, "PillBtnFgHover", "#1B232E");

            SetBrush(res, "PrimaryBtnBg", "#4C7396");
            SetBrush(res, "PrimaryBtnHover", "#426686");
            SetBrush(res, "PrimaryBtnPressed", "#385774");
            SetBrush(res, "PrimaryBtnBorder", "#426686");
            SetBrush(res, "PrimaryBtnFg", "#FFFFFF");

            SetBrush(res, "SuccessBtnBg", "#EAF4EF");
            SetBrush(res, "SuccessBtnHover", "#DCECE4");
            SetBrush(res, "SuccessBtnBorder", "#B4D6C5");
            SetBrush(res, "SuccessBtnFg", "#24664E");

            SetBrush(res, "DangerBtnBg", "#FAEDED");
            SetBrush(res, "DangerBtnHover", "#F4DFDF");
            SetBrush(res, "DangerBtnBorder", "#E4BABA");
            SetBrush(res, "DangerBtnFg", "#A93B3B");

            SetBrush(res, "PillBlueBg", "#E8F0F8");
            SetBrush(res, "PillBlueBorder", "#C7D8EA");
            SetBrush(res, "PillBlueFg", "#3B6285");

            SetBrush(res, "PillGreenBg", "#E7F4EE");
            SetBrush(res, "PillGreenBorder", "#BFE0D0");
            SetBrush(res, "PillGreenFg", "#276B52");

            SetBrush(res, "PillAmberBg", "#FBF3E2");
            SetBrush(res, "PillAmberBorder", "#E6CFA2");
            SetBrush(res, "PillAmberFg", "#8C5E14");

            SetBrush(res, "RadioTrackBg", "#EAEFF5");
            SetBrush(res, "RadioTrackBorder", "#E1E7F0");
            SetBrush(res, "RadioHoverBg", "#E1E8F0");
            SetBrush(res, "RadioHoverFg", "#24303F");
            SetBrush(res, "RadioCheckedBg", "#FFFFFF");
            SetBrush(res, "RadioCheckedBorder", "#D5DEE9");
            SetBrush(res, "RadioCheckedFg", "#1D354E");

            SetBrush(res, "BrandBadgeBg", "#E8EFF7");
            SetBrush(res, "BrandBadgeBorder", "#CEDAE7");
            SetBrush(res, "BrandBadgeFg", "#3B5B7A");

            SetBrush(res, "ComboItemHoverBg", "#EEF2F7");
            SetBrush(res, "ComboItemSelectedBg", "#DCE8F5");
            SetBrush(res, "ComboItemSelectedFg", "#1C354E");

            SetBrush(res, "ScrollThumbBrush", "#CBD4E1");
            SetBrush(res, "ScrollThumbHoverBrush", "#AAB7C8");
            SetBrush(res, "CaptionBtnHoverBg", "#E4EAF1");
            SetBrush(res, "SliderThumbFill", "#FFFFFF");
            SetBrush(res, "SliderThumbStroke", "#5B82A6");
            SetBrush(res, "GridHeaderBg", "#F4F7FB");
            SetBrush(res, "GridRowHoverBg", "#F3F6FA");
            SetBrush(res, "GridRowSelectedBg", "#E6EFF8");
            SetBrushKey(res, SystemColors.HighlightBrushKey, "#E6EFF8");
            SetBrushKey(res, SystemColors.HighlightTextBrushKey, "#1E2631");
            SetBrushKey(res, SystemColors.InactiveSelectionHighlightBrushKey, "#EDF3F9");
            SetBrushKey(res, SystemColors.InactiveSelectionHighlightTextBrushKey, "#1E2631");
        }

        ThemeChanged?.Invoke(isLight);
    }

    public static void ApplyWindowDwmTheme(Window window, bool isLight)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == 0) return;
            int useDark = isLight ? 0 : 1;
            _ = DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int));
        }
        catch { }
    }

    private static void SetBrush(ResourceDictionary dict, string key, string hex) => SetBrushKey(dict, key, hex);

    private static void SetBrushKey(ResourceDictionary dict, object key, string hex)
    {
        var brush = new SolidColorBrush(C(hex));
        brush.Freeze();
        dict[key] = brush;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);
}
