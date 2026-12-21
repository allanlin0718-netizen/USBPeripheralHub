using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using USBPeripheralHub.Models;
using USBPeripheralHub.Services;

namespace USBPeripheralHub.Controls;

/// <summary>
/// CoreFan-matched interactive 122-key full-size Logitech G913 visual RGB matrix (Night &amp; Day aware).
/// </summary>
public sealed class G913KeyboardMatrixControl : FrameworkElement
{
    private readonly Dictionary<string, string> _colors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _reactiveOverlay = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Rect> _keyRects = new(StringComparer.OrdinalIgnoreCase);

    private bool _dragging;
    private Point _dragStart;
    private Point _dragCurrent;

    public event Action<IReadOnlyCollection<string>>? SelectionChanged;

    public IReadOnlyDictionary<string, string> KeyColors => _colors;
    public IReadOnlyCollection<string> SelectedKeys => _selected;

    public G913KeyboardMatrixControl()
    {
        MinHeight = 250;
        Cursor = Cursors.Hand;
        foreach (var k in G913Layout.FullKeys) _colors[k.Code] = "#FF6B78";

        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        ThemeService.ThemeChanged += _ => InvalidateVisual();
    }

    public void SetAllColors(IReadOnlyDictionary<string, string> map)
    {
        foreach (var k in G913Layout.FullKeys)
            _colors[k.Code] = map.TryGetValue(k.Code, out var c) ? c : "#000000";
        InvalidateVisual();
    }

    public void SetReactiveDelta(IReadOnlyDictionary<string, string> delta)
    {
        foreach (var kv in delta)
        {
            if (_colors.TryGetValue(kv.Key, out var baseC) && string.Equals(baseC, kv.Value, StringComparison.OrdinalIgnoreCase))
                _reactiveOverlay.Remove(kv.Key);
            else
                _reactiveOverlay[kv.Key] = kv.Value;
        }
        InvalidateVisual();
    }

    public void PaintSelected(string hex)
    {
        if (_selected.Count == 0) return;
        foreach (var code in _selected) _colors[code] = hex;
        InvalidateVisual();
    }

    public void PaintAll(string hex)
    {
        foreach (var k in G913Layout.FullKeys) _colors[k.Code] = hex;
        InvalidateVisual();
    }

    public void SelectAll()
    {
        _selected.Clear();
        foreach (var k in G913Layout.FullKeys) _selected.Add(k.Code);
        SelectionChanged?.Invoke(_selected);
        InvalidateVisual();
    }

    public void ClearSelection()
    {
        _selected.Clear();
        SelectionChanged?.Invoke(_selected);
        InvalidateVisual();
    }

    public void SelectGroup(Func<KeyDef, bool> predicate)
    {
        _selected.Clear();
        foreach (var k in G913Layout.FullKeys)
            if (predicate(k)) _selected.Add(k.Code);
        SelectionChanged?.Invoke(_selected);
        InvalidateVisual();
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        CaptureMouse();
        _dragStart = _dragCurrent = e.GetPosition(this);
        _dragging = true;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        string? hit = HitTest(_dragStart);
        if (!ctrl) _selected.Clear();
        if (hit != null)
        {
            if (ctrl && _selected.Contains(hit)) _selected.Remove(hit);
            else _selected.Add(hit);
        }
        SelectionChanged?.Invoke(_selected);
        InvalidateVisual();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragCurrent = e.GetPosition(this);
        if ((_dragCurrent - _dragStart).Length > 6)
        {
            var box = new Rect(_dragStart, _dragCurrent);
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (!ctrl) _selected.Clear();
            foreach (var (code, r) in _keyRects)
                if (box.IntersectsWith(r)) _selected.Add(code);
            SelectionChanged?.Invoke(_selected);
        }
        InvalidateVisual();
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        InvalidateVisual();
    }

    private string? HitTest(Point p)
    {
        foreach (var (code, r) in _keyRects)
            if (r.Contains(p)) return code;
        return null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 40 || h <= 40) return;
        bool light = ThemeService.IsLightTheme;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // CoreFan flat graphite/paper keyboard deck chassis (R=6 concentric inside R=12 card)
        var chassis = new Rect(0.5, 0.5, w - 1, h - 1);
        var bg = StudioPalette.BrushOf(light ? "#F4F6FA" : "#14171D");
        var bd = StudioPalette.BrushOf(light ? "#DCE3EC" : "#262C36");
        dc.DrawRoundedRectangle(bg, new Pen(bd, 1.0), chassis, 6, 6);

        double minX = G913Layout.FullKeys.Min(k => k.Col);
        double maxX = G913Layout.FullKeys.Max(k => k.Col + k.Width);
        double minY = G913Layout.FullKeys.Min(k => k.Row);
        double maxY = G913Layout.FullKeys.Max(k => k.Row + k.Height);

        double padX = 14, padY = 12;
        double unit = Math.Min((w - padX * 2) / (maxX - minX), (h - padY * 2) / (maxY - minY));
        double totalW = (maxX - minX) * unit;
        double totalH = (maxY - minY) * unit;
        double offX = (w - totalW) * 0.5 - minX * unit;
        double offY = (h - totalH) * 0.5 - minY * unit;
        double gap = Math.Max(2.2, unit * 0.09);

        _keyRects.Clear();
        var ff = new FontFamily("Segoe UI, Microsoft YaHei UI");
        var tf = new Typeface(ff, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var steel = StudioPalette.ProxyAccent();

        foreach (var k in G913Layout.FullKeys)
        {
            double x = offX + k.Col * unit + gap * 0.5;
            double y = offY + k.Row * unit + gap * 0.5;
            double kw = Math.Max(8, k.Width * unit - gap);
            double kh = Math.Max(8, k.Height * unit - gap);
            var kr = new Rect(x, y, kw, kh);
            _keyRects[k.Code] = kr;

            string hex = _reactiveOverlay.TryGetValue(k.Code, out var rc) ? rc : (_colors.TryGetValue(k.Code, out var bc) ? bc : "#000000");
            var (cr, cg, cb) = G913Layout.ParseHex(hex);
            bool isLit = (cr + cg + cb) > 15;
            bool isSel = _selected.Contains(k.Code);
            double rad = k.Group == "top" ? Math.Min(kw, kh) * 0.35 : 4.5;

            Color capFill;
            if (light)
            {
                capFill = isLit
                    ? Color.FromRgb((byte)(242 - (255 - cr) * 0.14), (byte)(245 - (255 - cg) * 0.14), (byte)(250 - (255 - cb) * 0.14))
                    : Color.FromRgb(255, 255, 255);
            }
            else
            {
                capFill = isLit
                    ? Color.FromRgb((byte)(25 + cr * 0.18), (byte)(29 + cg * 0.18), (byte)(37 + cb * 0.18))
                    : Color.FromRgb(26, 30, 37);
            }

            Pen borderPen;
            if (isSel)
                borderPen = new Pen(new SolidColorBrush(steel), 1.8);
            else if (isLit)
                borderPen = new Pen(new SolidColorBrush(Color.FromArgb(light ? (byte)210 : (byte)170, cr, cg, cb)), 1.15);
            else
                borderPen = new Pen(StudioPalette.BrushOf(light ? "#D2DBE6" : "#2C3340"), 1.0);

            dc.DrawRoundedRectangle(new SolidColorBrush(capFill), borderPen, kr, rad, rad);

            double fontSize = Math.Clamp(unit * (k.Label.Length > 3 ? 0.23 : 0.28), 7.5, 11.0);
            Color legCol;
            if (light)
            {
                legCol = isLit
                    ? Color.FromRgb((byte)(cr * 0.65), (byte)(cg * 0.65), (byte)(cb * 0.65))
                    : Color.FromRgb(92, 107, 125);
            }
            else
            {
                legCol = isLit
                    ? Color.FromRgb((byte)Math.Min(245, cr + 55), (byte)Math.Min(245, cg + 55), (byte)Math.Min(245, cb + 55))
                    : Color.FromRgb(138, 148, 162);
            }
            var ft = new FormattedText(k.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, fontSize, new SolidColorBrush(legCol), dpi);
            dc.DrawText(ft, new Point(kr.X + (kr.Width - ft.Width) * 0.5, kr.Y + (kr.Height - ft.Height) * 0.5));
        }

        if (_dragging && (_dragCurrent - _dragStart).Length > 6)
        {
            var box = new Rect(_dragStart, _dragCurrent);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(35, steel.R, steel.G, steel.B)),
                new Pen(new SolidColorBrush(steel), 1.2) { DashStyle = DashStyles.Dash }, box);
        }
    }
}
