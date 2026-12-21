using System.Globalization;
using System.Windows;
using System.Windows.Media;
using USBPeripheralHub.Services;

namespace USBPeripheralHub.Controls;

/// <summary>
/// CoreFan thin horizontal split ratio bar (H=6, R=3, Mist Steel Blue vs Calm Sage).
/// </summary>
public sealed class SplitRatioBarControl : FrameworkElement
{
    public double ProxyRatio { get; private set; } = 0.5;
    public bool HasData { get; private set; }

    public SplitRatioBarControl()
    {
        Height = 6;
        ThemeService.ThemeChanged += _ => InvalidateVisual();
    }

    public void SetValues(long proxyBytes, long directBytes)
    {
        long total = proxyBytes + directBytes;
        HasData = total > 0;
        ProxyRatio = HasData ? Math.Clamp(proxyBytes / (double)total, 0.0, 1.0) : 0.5;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 8 || h <= 2) return;
        bool light = ThemeService.IsLightTheme;
        double rad = h * 0.5;
        dc.DrawRoundedRectangle(StudioPalette.BrushOf(light ? "#E3E8F0" : "#242A34"), null, new Rect(0, 0, w, h), rad, rad);
        if (!HasData) return;

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), rad, rad));
        double pw = w * ProxyRatio;
        if (pw > 0.5)
            dc.DrawRectangle(new SolidColorBrush(StudioPalette.ProxyAccent()), null, new Rect(0, 0, pw, h));
        if (w - pw > 0.5)
            dc.DrawRectangle(new SolidColorBrush(StudioPalette.DirectAccent()), null, new Rect(pw, 0, w - pw, h));
        dc.Pop();
    }
}

/// <summary>
/// CoreFan-matched live speed curve chart (R=6 plot, dashed subtle grid, Mist Steel Blue vs Calm Sage).
/// </summary>
public sealed class LiveSpeedChartControl : FrameworkElement
{
    private List<SpeedSample> _samples = new();
    private int _hoverIdx = -1;
    private bool _showUpload;

    public bool ShowUpload { get => _showUpload; set { _showUpload = value; InvalidateVisual(); } }

    public LiveSpeedChartControl()
    {
        MinHeight = 180;
        MouseMove += (s, e) => UpdateHover(e.GetPosition(this));
        MouseLeave += (s, e) => { _hoverIdx = -1; InvalidateVisual(); };
        ThemeService.ThemeChanged += _ => InvalidateVisual();
    }

    public void SetSamples(List<SpeedSample> samples) { _samples = samples; InvalidateVisual(); }

    private void UpdateHover(Point pt)
    {
        if (_samples.Count < 2) { _hoverIdx = -1; return; }
        double left = 64, right = ActualWidth - 16;
        if (pt.X < left || pt.X > right) { _hoverIdx = -1; InvalidateVisual(); return; }
        double frac = (pt.X - left) / Math.Max(1, right - left);
        _hoverIdx = Math.Clamp((int)Math.Round(frac * (_samples.Count - 1)), 0, _samples.Count - 1);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 80 || h <= 60) return;
        bool light = ThemeService.IsLightTheme;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var ff = new FontFamily("Segoe UI, Microsoft YaHei UI");
        var tf = new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var tfBold = new Typeface(ff, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        var proxyCol = StudioPalette.ProxyAccent();
        var directCol = StudioPalette.DirectAccent();

        dc.DrawRoundedRectangle(StudioPalette.BrushOf(light ? "#F9FAFC" : "#14171D"),
            new Pen(StudioPalette.BrushOf(light ? "#E1E6EE" : "#262C36"), 1.0),
            new Rect(0.5, 0.5, w - 1, h - 1), 6, 6);

        double padL = 66, padR = 16, padT = 16, padB = 24;
        double cw = Math.Max(20, w - padL - padR), ch = Math.Max(20, h - padT - padB);

        double maxVal = 1024.0;
        foreach (var s in _samples)
        {
            double pv = _showUpload ? s.ProxyUp : s.ProxyDown;
            double dv = _showUpload ? s.DirectUp : s.DirectDown;
            if (pv > maxVal) maxVal = pv;
            if (dv > maxVal) maxVal = dv;
        }
        maxVal *= 1.15;

        var gridPen = new Pen(new SolidColorBrush(light ? Color.FromArgb(44, 148, 163, 184) : Color.FromArgb(26, 148, 163, 184)), 1.0)
        {
            DashStyle = DashStyles.Dash
        };
        var axisBrush = StudioPalette.BrushOf(light ? "#6D7A8A" : "#8A94A2");
        for (int i = 0; i <= 3; i++)
        {
            double y = padT + ch * (1.0 - i / 3.0);
            dc.DrawLine(gridPen, new Point(padL, y), new Point(w - padR, y));
            var ft = new FormattedText(TrafficFormat.Speed(maxVal * i / 3.0, true), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, 10.5, axisBrush, dpi);
            dc.DrawText(ft, new Point(padL - ft.Width - 7, y - ft.Height * 0.5));
        }

        if (_samples.Count < 2)
        {
            var ftEmpty = new FormattedText("暂无数据", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, 11.5, axisBrush, dpi);
            dc.DrawText(ftEmpty, new Point(padL + (cw - ftEmpty.Width) * 0.5, padT + (ch - ftEmpty.Height) * 0.5));
            return;
        }

        DrawSeries(dc, padL, padT, cw, ch, maxVal, s => _showUpload ? s.DirectUp : s.DirectDown, directCol, light);
        DrawSeries(dc, padL, padT, cw, ch, maxVal, s => _showUpload ? s.ProxyUp : s.ProxyDown, proxyCol, light);

        int[] idxs = { 0, _samples.Count / 2, _samples.Count - 1 };
        foreach (int idx in idxs)
        {
            double x = padL + cw * (idx / (double)(_samples.Count - 1));
            var tStr = DateTimeOffset.FromUnixTimeMilliseconds(_samples[idx].TimestampMs).ToLocalTime().ToString("HH:mm:ss");
            var ft = new FormattedText(tStr, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, 10, axisBrush, dpi);
            dc.DrawText(ft, new Point(Math.Clamp(x - ft.Width * 0.5, padL, w - padR - ft.Width), h - 18));
        }

        if (_hoverIdx >= 0 && _hoverIdx < _samples.Count)
        {
            var s = _samples[_hoverIdx];
            double hx = padL + cw * (_hoverIdx / (double)(_samples.Count - 1));
            dc.DrawLine(new Pen(StudioPalette.BrushOf(light ? "#B4C0CE" : "#444F5E"), 1.0) { DashStyle = DashStyles.Dash }, new Point(hx, padT), new Point(hx, padT + ch));

            double pv = _showUpload ? s.ProxyUp : s.ProxyDown;
            double dv = _showUpload ? s.DirectUp : s.DirectDown;
            double py = padT + ch * (1.0 - Math.Clamp(pv / maxVal, 0, 1));
            double dy = padT + ch * (1.0 - Math.Clamp(dv / maxVal, 0, 1));
            var ring = StudioPalette.BrushOf(light ? "#FFFFFF" : "#14171D");
            dc.DrawEllipse(new SolidColorBrush(proxyCol), new Pen(ring, 1.5), new Point(hx, py), 3.6, 3.6);
            dc.DrawEllipse(new SolidColorBrush(directCol), new Pen(ring, 1.5), new Point(hx, dy), 3.6, 3.6);

            string tStr = DateTimeOffset.FromUnixTimeMilliseconds(s.TimestampMs).ToLocalTime().ToString("HH:mm:ss");
            string tip = $"{tStr}\n代理: {TrafficFormat.Speed(pv)}\n直连: {TrafficFormat.Speed(dv)}";
            var ftTip = new FormattedText(tip, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tfBold, 11,
                StudioPalette.BrushOf(light ? "#1E2631" : "#E6ECF2"), dpi);
            double tw = ftTip.Width + 16, th = ftTip.Height + 10;
            double tx = hx + 12 + tw > w - padR ? hx - tw - 12 : hx + 12;
            dc.DrawRoundedRectangle(StudioPalette.BrushOf(light ? "#FFFFFF" : "#1B2028"),
                new Pen(StudioPalette.BrushOf(light ? "#CBD4E0" : "#313947"), 1.0), new Rect(tx, padT + 4, tw, th), 6, 6);
            dc.DrawText(ftTip, new Point(tx + 8, padT + 9));
        }
    }

    private void DrawSeries(DrawingContext dc, double padL, double padT, double cw, double ch, double maxVal, Func<SpeedSample, double> sel, Color col, bool light)
    {
        var lineGeo = new StreamGeometry();
        var areaGeo = new StreamGeometry();
        int n = _samples.Count;
        using (var lc = lineGeo.Open())
        using (var ac = areaGeo.Open())
        {
            for (int i = 0; i < n; i++)
            {
                double x = padL + cw * (i / (double)(n - 1));
                double y = padT + ch * (1.0 - Math.Clamp(sel(_samples[i]) / maxVal, 0, 1));
                var pt = new Point(x, y);
                if (i == 0)
                {
                    lc.BeginFigure(pt, false, false);
                    ac.BeginFigure(new Point(x, padT + ch), true, true);
                    ac.LineTo(pt, false, false);
                }
                else
                {
                    lc.LineTo(pt, true, true);
                    ac.LineTo(pt, false, false);
                }
            }
            ac.LineTo(new Point(padL + cw, padT + ch), false, false);
        }
        lineGeo.Freeze(); areaGeo.Freeze();

        var fill = new LinearGradientBrush(Color.FromArgb(light ? (byte)42 : (byte)54, col.R, col.G, col.B), Color.FromArgb(2, col.R, col.G, col.B), 90);
        dc.DrawGeometry(fill, null, areaGeo);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(col), 1.8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, lineGeo);
    }
}

/// <summary>
/// CoreFan-matched stacked history bar chart (Mist Steel Blue + Calm Sage).
/// </summary>
public sealed class HistoryBarChartControl : FrameworkElement
{
    private List<SeriesBarPoint> _bars = new();
    private int _hoverIdx = -1;

    public HistoryBarChartControl()
    {
        MinHeight = 180;
        MouseMove += (s, e) => UpdateHover(e.GetPosition(this));
        MouseLeave += (s, e) => { _hoverIdx = -1; InvalidateVisual(); };
        ThemeService.ThemeChanged += _ => InvalidateVisual();
    }

    public void SetBars(List<SeriesBarPoint> bars) { _bars = bars; InvalidateVisual(); }

    private void UpdateHover(Point pt)
    {
        if (_bars.Count == 0) { _hoverIdx = -1; return; }
        double padL = 66, cw = Math.Max(20, ActualWidth - padL - 16);
        if (pt.X < padL || pt.X > padL + cw) { _hoverIdx = -1; InvalidateVisual(); return; }
        _hoverIdx = Math.Clamp((int)((pt.X - padL) / (cw / _bars.Count)), 0, _bars.Count - 1);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 80 || h <= 60) return;
        bool light = ThemeService.IsLightTheme;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var ff = new FontFamily("Segoe UI, Microsoft YaHei UI");
        var tf = new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var tfBold = new Typeface(ff, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        var proxyBrush = new SolidColorBrush(StudioPalette.ProxyAccent());
        var directBrush = new SolidColorBrush(StudioPalette.DirectAccent());

        dc.DrawRoundedRectangle(StudioPalette.BrushOf(light ? "#F9FAFC" : "#14171D"),
            new Pen(StudioPalette.BrushOf(light ? "#E1E6EE" : "#262C36"), 1.0),
            new Rect(0.5, 0.5, w - 1, h - 1), 6, 6);

        double padL = 66, padR = 16, padT = 16, padB = 24;
        double cw = Math.Max(20, w - padL - padR), ch = Math.Max(20, h - padT - padB);

        long maxVal = Math.Max(1024L, _bars.Count > 0 ? _bars.Max(b => b.Total) : 1024L);
        double yMax = maxVal * 1.15;

        var gridPen = new Pen(new SolidColorBrush(light ? Color.FromArgb(44, 148, 163, 184) : Color.FromArgb(26, 148, 163, 184)), 1.0)
        {
            DashStyle = DashStyles.Dash
        };
        var axisBrush = StudioPalette.BrushOf(light ? "#6D7A8A" : "#8A94A2");
        for (int i = 0; i <= 3; i++)
        {
            double y = padT + ch * (1.0 - i / 3.0);
            dc.DrawLine(gridPen, new Point(padL, y), new Point(w - padR, y));
            var ft = new FormattedText(TrafficFormat.Bytes(yMax * i / 3.0), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, 10.5, axisBrush, dpi);
            dc.DrawText(ft, new Point(padL - ft.Width - 7, y - ft.Height * 0.5));
        }

        if (_bars.Count == 0) return;

        double slotW = cw / _bars.Count;
        double barW = Math.Clamp(slotW * 0.56, 5, 24);
        int labelStep = _bars.Count > 16 ? 2 : 1;

        for (int i = 0; i < _bars.Count; i++)
        {
            var b = _bars[i];
            double cx = padL + slotW * (i + 0.5);
            double x = cx - barW * 0.5;
            if (i == _hoverIdx)
                dc.DrawRoundedRectangle(new SolidColorBrush(light ? Color.FromArgb(28, 86, 127, 163) : Color.FromArgb(24, 124, 161, 194)), null, new Rect(padL + slotW * i, padT, slotW, ch), 4, 4);

            double dH = ch * (b.DirectTotal / yMax);
            double pH = ch * (b.ProxyTotal / yMax);
            double curY = padT + ch;

            if (dH > 0.5)
            {
                dc.DrawRoundedRectangle(directBrush, null, new Rect(x, curY - dH, barW, dH), 2.0, 2.0);
                curY -= dH;
            }
            if (pH > 0.5)
                dc.DrawRoundedRectangle(proxyBrush, null, new Rect(x, curY - pH, barW, pH), 2.0, 2.0);

            if (i % labelStep == 0)
            {
                var lblBrush = i == _hoverIdx ? StudioPalette.BrushOf(light ? "#1E2631" : "#E6ECF2") : axisBrush;
                var ft = new FormattedText(b.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, 10, lblBrush, dpi);
                dc.DrawText(ft, new Point(cx - ft.Width * 0.5, h - 18));
            }
        }

        if (_hoverIdx >= 0 && _hoverIdx < _bars.Count)
        {
            var b = _bars[_hoverIdx];
            string tip = $"{b.Key}\n总计: {TrafficFormat.Bytes(b.Total)}\n代理: {TrafficFormat.Bytes(b.ProxyTotal)}\n直连: {TrafficFormat.Bytes(b.DirectTotal)}";
            var ftTip = new FormattedText(tip, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tfBold, 11,
                StudioPalette.BrushOf(light ? "#1E2631" : "#E6ECF2"), dpi);
            double tw = ftTip.Width + 16, th = ftTip.Height + 10;
            double hx = padL + slotW * (_hoverIdx + 0.5);
            double tx = hx + 14 + tw > w - padR ? hx - tw - 14 : hx + 14;
            dc.DrawRoundedRectangle(StudioPalette.BrushOf(light ? "#FFFFFF" : "#1B2028"),
                new Pen(StudioPalette.BrushOf(light ? "#CBD4E0" : "#313947"), 1.0), new Rect(tx, padT + 4, tw, th), 6, 6);
            dc.DrawText(ftTip, new Point(tx + 8, padT + 9));
        }
    }
}
