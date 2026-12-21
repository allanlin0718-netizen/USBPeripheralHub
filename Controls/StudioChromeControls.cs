using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using USBPeripheralHub.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace USBPeripheralHub.Controls;

public static class StudioPalette
{
    public static Color Hex(string h) => (Color)System.Windows.Media.ColorConverter.ConvertFromString(h);
    public static SolidColorBrush BrushOf(string h) { var b = new SolidColorBrush(Hex(h)); b.Freeze(); return b; }

    public static Color ProxyAccent() => ThemeService.IsLightTheme ? Hex("#567FA3") : Hex("#7CA1C2");
    public static Color DirectAccent() => ThemeService.IsLightTheme ? Hex("#2E7D60") : Hex("#86B3A0");
    public static Color WarnAccent() => ThemeService.IsLightTheme ? Hex("#B5791E") : Hex("#D4AF73");
    public static Color DangerAccent() => ThemeService.IsLightTheme ? Hex("#C24646") : Hex("#D67E7E");
    public static Color SecondaryAccent() => ThemeService.IsLightTheme ? Hex("#6384A3") : Hex("#849BB3");

    public static string ShortenDeviceName(string? name, string fallback = "外设")
    {
        string s = (name ?? "").Trim();
        string up = s.ToUpperInvariant();
        if (up.Contains("G913")) return "Logitech G913";
        if (up.Contains("G915")) return "Logitech G915";
        if (up.Contains("DRAGONFLY") && up.Contains("F2")) return up.Contains("PRO MAX") ? "VGN F2 Pro Max" : "VGN F2";
        if (s.Length > 20) return s[..19].TrimEnd() + "…";
        return string.IsNullOrEmpty(s) ? fallback : s;
    }

    public static Icon CreateTrayAppIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(System.Drawing.Color.Transparent);

        using var path = RoundedRect(new RectangleF(1, 1, 30, 30), 7);
        using var bg = new SolidBrush(System.Drawing.Color.FromArgb(31, 37, 47));
        g.FillPath(bg, path);
        using var border = new System.Drawing.Pen(System.Drawing.Color.FromArgb(62, 76, 94), 1.4f);
        g.DrawPath(border, path);

        using var linePen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(154, 176, 198), 2.0f)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round
        };
        g.DrawLine(linePen, 10.5f, 11f, 16f, 16f);
        g.DrawLine(linePen, 21.5f, 11f, 16f, 16f);
        g.DrawLine(linePen, 16f, 16f, 16f, 22.5f);

        using var bSteel = new SolidBrush(System.Drawing.Color.FromArgb(124, 161, 194));
        using var bSage = new SolidBrush(System.Drawing.Color.FromArgb(134, 179, 160));
        using var bWarm = new SolidBrush(System.Drawing.Color.FromArgb(212, 175, 115));
        using var bCenter = new SolidBrush(System.Drawing.Color.FromArgb(230, 236, 242));
        g.FillEllipse(bSteel, 8.0f, 8.5f, 5.0f, 5.0f);
        g.FillEllipse(bWarm, 19.0f, 8.5f, 5.0f, 5.0f);
        g.FillEllipse(bSage, 13.5f, 20.0f, 5.0f, 5.0f);
        g.FillEllipse(bCenter, 13.8f, 13.8f, 4.4f, 4.4f);

        nint hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    private static GraphicsPath RoundedRect(RectangleF r, float rad)
    {
        float d = rad * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

/// <summary>
/// CoreFan-matched 30x30 flat graphite/mist-blue brand badge (CornerRadius=7).
/// </summary>
public sealed class BrandEmblemControl : FrameworkElement
{
    public BrandEmblemControl()
    {
        Width = 30;
        Height = 30;
        ThemeService.ThemeChanged += _ => InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        bool light = ThemeService.IsLightTheme;
        var r = new Rect(0.5, 0.5, 29, 29);
        var bg = StudioPalette.BrushOf(light ? "#E8EFF7" : "#1F252F");
        var bd = StudioPalette.BrushOf(light ? "#CEDAE7" : "#2F3846");
        dc.DrawRoundedRectangle(bg, new Pen(bd, 1.0), r, 7, 7);

        var lineCol = StudioPalette.BrushOf(light ? "#4E7090" : "#9AB0C6");
        var linePen = new Pen(lineCol, 1.55) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawLine(linePen, new Point(10.0, 10.8), new Point(15.0, 15.2));
        dc.DrawLine(linePen, new Point(20.0, 10.8), new Point(15.0, 15.2));
        dc.DrawLine(linePen, new Point(15.0, 15.2), new Point(15.0, 20.6));

        dc.DrawEllipse(new SolidColorBrush(StudioPalette.ProxyAccent()), null, new Point(10.0, 10.8), 2.1, 2.1);
        dc.DrawEllipse(new SolidColorBrush(StudioPalette.WarnAccent()), null, new Point(20.0, 10.8), 2.1, 2.1);
        dc.DrawEllipse(new SolidColorBrush(StudioPalette.DirectAccent()), null, new Point(15.0, 20.6), 2.1, 2.1);
        dc.DrawEllipse(StudioPalette.BrushOf(light ? "#1E2631" : "#E6ECF2"), null, new Point(15.0, 15.2), 1.9, 1.9);
    }
}

/// <summary>
/// CoreFan-matched low-saturation sidebar battery gauge row (4px bar, R=2).
/// </summary>
public sealed class SidebarBatteryControl : FrameworkElement
{
    public string Kind { get; set; } = "mouse";
    public string ShortName { get; set; } = "";
    public int Percent { get; set; }
    public bool Charging { get; set; }

    public SidebarBatteryControl()
    {
        Height = 38;
        ThemeService.ThemeChanged += _ => InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        if (w <= 20) return;
        bool light = ThemeService.IsLightTheme;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        Color accent = Percent >= 50 ? StudioPalette.DirectAccent()
            : (Percent >= 20 ? StudioPalette.WarnAccent() : StudioPalette.DangerAccent());

        var iconPen = new Pen(StudioPalette.BrushOf(light ? "#6D7A8A" : "#8A94A2"), 1.3)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        };
        if (Kind == "mouse")
        {
            dc.DrawRoundedRectangle(null, iconPen, new Rect(2.0, 4.0, 7.2, 10.5), 3.6, 3.6);
            dc.DrawLine(iconPen, new Point(5.6, 6.2), new Point(5.6, 8.4));
        }
        else
        {
            dc.DrawRoundedRectangle(null, iconPen, new Rect(1.0, 5.2, 11.2, 7.4), 1.5, 1.5);
            dc.DrawLine(iconPen, new Point(3.6, 10.0), new Point(9.4, 10.0));
        }

        var ff = new System.Windows.Media.FontFamily("Segoe UI, Microsoft YaHei UI");
        var ftName = new FormattedText(ShortName, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(ff, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal), 11.5,
            StudioPalette.BrushOf(light ? "#344152" : "#CBD4DF"), dpi)
        {
            MaxTextWidth = Math.Max(10, w - 60), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
        };
        dc.DrawText(ftName, new Point(17, 2.0));

        string pctTxt = (Charging ? "⚡" : "") + $"{Percent}%";
        var ftPct = new FormattedText(pctTxt, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(ff, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 11.5,
            new SolidColorBrush(accent), dpi);
        dc.DrawText(ftPct, new Point(w - ftPct.Width - 1, 2.0));

        // CoreFan thin 4px progress bar (R=2)
        double barY = 23.0, barH = 4.0;
        dc.DrawRoundedRectangle(StudioPalette.BrushOf(light ? "#E3E8F0" : "#242A34"), null, new Rect(1, barY, Math.Max(8, w - 2), barH), 2.0, 2.0);
        double fillW = Percent > 0 ? Math.Max(4, (w - 2) * (Math.Clamp(Percent, 0, 100) / 100.0)) : 0;
        if (fillW > 0)
            dc.DrawRoundedRectangle(new SolidColorBrush(accent), null, new Rect(1, barY, fillW, barH), 2.0, 2.0);
    }
}

/// <summary>
/// CoreFan-matched compact mini battery icon for TrayFlyoutWindow.
/// </summary>
public sealed class PhoneBatteryIconControl : FrameworkElement
{
    public int Percent { get; set; }
    public bool Charging { get; set; }

    public PhoneBatteryIconControl()
    {
        Width = 24; Height = 12;
        ThemeService.ThemeChanged += _ => InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        bool light = ThemeService.IsLightTheme;
        Color fill = Percent >= 50 ? StudioPalette.DirectAccent()
            : (Percent >= 20 ? StudioPalette.WarnAccent() : StudioPalette.DangerAccent());
        var bg = StudioPalette.BrushOf(light ? "#F4F6FA" : "#14171D");
        var bd = StudioPalette.BrushOf(light ? "#B4C0CE" : "#444F5E");

        dc.DrawRoundedRectangle(bg, new Pen(bd, 1.0), new Rect(0.5, 1.0, 20.0, 10.0), 2.2, 2.2);
        dc.DrawRoundedRectangle(bd, null, new Rect(21.2, 3.6, 2.0, 4.8), 1.0, 1.0);
        double fw = Math.Clamp(Percent, 0, 100) / 100.0 * 16.4;
        if (fw > 0.5)
            dc.DrawRoundedRectangle(new SolidColorBrush(fill), null, new Rect(2.3, 2.8, fw, 6.4), 1.0, 1.0);
    }
}

public enum MetricTone { Steel, Sage, Gold, Slate }

/// <summary>
/// CoreFan flat telemetry KPI card (BgCard, 1px BorderBrushSubtle, R=12, restrained 2px accent indicator).
/// </summary>
public sealed class StudioMetricCard : FrameworkElement
{
    public string Title { get; set; } = "";
    public string Value { get; set; } = "-";
    public string Subtitle { get; set; } = "";
    public MetricTone Tone { get; set; } = MetricTone.Steel;

    public StudioMetricCard()
    {
        Height = 90;
        ThemeService.ThemeChanged += _ => InvalidateVisual();
    }

    public void Update(string value, string? subtitle = null)
    {
        Value = value;
        if (subtitle != null) Subtitle = subtitle;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 10 || h <= 10) return;
        bool light = ThemeService.IsLightTheme;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        Color accent = Tone switch
        {
            MetricTone.Sage => StudioPalette.DirectAccent(),
            MetricTone.Gold => StudioPalette.WarnAccent(),
            MetricTone.Slate => StudioPalette.SecondaryAccent(),
            _ => StudioPalette.ProxyAccent(),
        };

        var r = new Rect(0.5, 0.5, w - 1, h - 1);
        var bg = StudioPalette.BrushOf(light ? "#FFFFFF" : "#1A1E25");
        var bd = StudioPalette.BrushOf(light ? "#E1E6EE" : "#262C36");
        dc.DrawRoundedRectangle(bg, new Pen(bd, 1.0), r, 12, 12);

        // Restrained small status dot beside title (CoreFan minimal telemetry aesthetic)
        dc.DrawEllipse(new SolidColorBrush(accent), null, new Point(17.5, 19.5), 3.0, 3.0);

        var ff = new System.Windows.Media.FontFamily("Segoe UI, Microsoft YaHei UI");
        var ftTitle = new FormattedText(Title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(ff, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 11.5,
            StudioPalette.BrushOf(light ? "#5C6B7D" : "#94A3B8"), dpi);
        dc.DrawText(ftTitle, new Point(26, 12));

        var ftVal = new FormattedText(Value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(ff, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 24.0,
            StudioPalette.BrushOf(light ? "#1E2631" : "#E6ECF2"), dpi)
        {
            MaxTextWidth = Math.Max(20, w - 28), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
        };
        dc.DrawText(ftVal, new Point(14, 31));

        var ftSub = new FormattedText(Subtitle, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 11.5,
            StudioPalette.BrushOf(light ? "#6D7A8A" : "#8A94A2"), dpi)
        {
            MaxTextWidth = Math.Max(20, w - 28), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
        };
        dc.DrawText(ftSub, new Point(14, h - 23));
    }
}
