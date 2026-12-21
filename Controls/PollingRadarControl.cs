using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using USBPeripheralHub.Services;

namespace USBPeripheralHub.Controls;

/// <summary>
/// CoreFan-matched live mouse polling rate radar backed by a dedicated Win32 WM_INPUT
/// (RIM_TYPEMOUSE) Raw Input message-only thread. Measures true USB HID packet rates
/// from 125 Hz up to 8000 Hz without WPF WM_MOUSEMOVE coalescing, and automatically
/// unregisters with zero CPU overhead whenever the Mouse page is hidden or closed.
/// </summary>
public sealed class PollingRadarControl : FrameworkElement
{
    private readonly Queue<(double X, double Y, double T)> _trail = new();
    private readonly DispatcherTimer _renderTimer;
    private readonly RawMouseRateSampler _sampler = new();

    private int _liveHz;
    private int _peakHz;
    private bool _armed;
    private double _lastTrailTs;

    public int PeakHz => _peakHz;
    public event Action<int, int>? RateUpdated;

    public static int RawInputMouseStructSize => Marshal.SizeOf<RawMouseRateSampler.RAWINPUT_MOUSE>();

    public PollingRadarControl()
    {
        MinHeight = 148;
        Cursor = Cursors.Cross;

        _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _renderTimer.Tick += OnRenderTick;

        MouseEnter += (_, _) =>
        {
            _sampler.Start();
            _armed = true;
            _sampler.SetArmed(true);
            EnsureRenderTimer();
        };
        MouseLeave += (_, _) =>
        {
            _armed = false;
            _sampler.SetArmed(false);
        };
        MouseMove += OnPadMouseMove;
        IsVisibleChanged += OnVisibleChanged;
        Unloaded += (_, _) => StopSampler();
        ThemeService.ThemeChanged += _ => InvalidateVisual();
    }

    public void StopSampler()
    {
        _armed = false;
        _sampler.SetArmed(false);
        _sampler.Stop();
        _renderTimer.Stop();
    }

    public void ResetPeak()
    {
        _liveHz = 0;
        _peakHz = 0;
        _trail.Clear();
        _sampler.Reset();
        InvalidateVisual();
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            _sampler.Start();
        }
        else
        {
            _armed = false;
            _sampler.SetArmed(false);
            _sampler.Stop();
            _renderTimer.Stop();
        }
    }

    private void EnsureRenderTimer()
    {
        if (!_renderTimer.IsEnabled && IsVisible)
            _renderTimer.Start();
    }

    private static double MonoSec() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private void OnPadMouseMove(object sender, MouseEventArgs e)
    {
        if (!_armed)
        {
            _armed = true;
            _sampler.SetArmed(true);
        }
        double now = MonoSec();
        _lastTrailTs = now;
        var pt = e.GetPosition(this);
        _trail.Enqueue((pt.X, pt.Y, now));
        while (_trail.Count > 56) _trail.Dequeue();
        EnsureRenderTimer();
    }

    private void OnRenderTick(object? sender, EventArgs e)
    {
        double now = MonoSec();
        var (live, peak) = _sampler.ComputeRates(now);
        bool changed = live != _liveHz || peak != _peakHz;
        _liveHz = live;
        if (peak > _peakHz) _peakHz = peak;
        if (changed) RateUpdated?.Invoke(_liveHz, _peakHz);

        InvalidateVisual();

        // Stop 60fps UI timer automatically once cursor leaves and trail finishes fading
        if (!_armed && _liveHz == 0 && (now - _lastTrailTs) > 0.75)
        {
            _trail.Clear();
            _renderTimer.Stop();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 20 || h <= 20) return;
        bool light = ThemeService.IsLightTheme;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var steel = StudioPalette.ProxyAccent();
        var sage = StudioPalette.DirectAccent();

        var rect = new Rect(0.5, 0.5, w - 1, h - 1);
        var bg = StudioPalette.BrushOf(light ? "#F9FAFC" : "#14171D");
        var bd = StudioPalette.BrushOf(light ? "#E1E6EE" : "#262C36");
        dc.DrawRoundedRectangle(bg, new Pen(bd, 1.0), rect, 6, 6);

        dc.PushClip(new RectangleGeometry(new Rect(1, 1, w - 2, h - 2), 5, 5));

        // Subtle grid dots
        var dotBrush = new SolidColorBrush(light ? Color.FromArgb(26, 100, 116, 139) : Color.FromArgb(18, 148, 163, 184));
        for (double y = 14; y < h - 8; y += 20)
            for (double x = 16; x < w - 8; x += 20)
                dc.DrawEllipse(dotBrush, null, new Point(x, y), 0.85, 0.85);

        // Concentric rings & crosshairs
        double cx = w * 0.5, cy = h * 0.43;
        var ringPen = new Pen(new SolidColorBrush(Color.FromArgb(light ? (byte)42 : (byte)32, steel.R, steel.G, steel.B)), 1.0);
        foreach (double rad in new[] { 28.0, 48.0, 74.0 })
            dc.DrawEllipse(null, ringPen, new Point(cx, cy), rad, rad);

        var axisPen = new Pen(new SolidColorBrush(light ? Color.FromArgb(30, 100, 116, 139) : Color.FromArgb(22, 148, 163, 184)), 1.0);
        dc.DrawLine(axisPen, new Point(cx - 108, cy), new Point(cx + 108, cy));
        dc.DrawLine(axisPen, new Point(cx, cy - 44), new Point(cx, cy + 44));

        // Live cursor trail in mist steel blue
        double now = MonoSec();
        var pts = _trail.Where(p => (now - p.T) < 0.65).ToList();
        if (pts.Count >= 2)
        {
            for (int i = 1; i < pts.Count; i++)
            {
                double age = Math.Max(0, 1.0 - (now - pts[i].T) / 0.65);
                double frac = i / (double)pts.Count;
                byte a = (byte)(200 * age * frac);
                var p = new Pen(new SolidColorBrush(Color.FromArgb(a, steel.R, steel.G, steel.B)), 1.2 + 2.0 * frac)
                {
                    StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
                };
                dc.DrawLine(p, new Point(pts[i - 1].X, pts[i - 1].Y), new Point(pts[i].X, pts[i].Y));
            }
            var last = pts[^1];
            if ((now - last.T) < 0.25)
            {
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(65, steel.R, steel.G, steel.B)), null, new Point(last.X, last.Y), 10, 10);
                dc.DrawEllipse(new SolidColorBrush(steel), null, new Point(last.X, last.Y), 3.2, 3.2);
            }
        }

        // Dynamic scale arc meter (auto-adapts cleanly across 1K / 2K / 4K / 8K)
        int curHz = _liveHz;
        int refHz = Math.Max(curHz, _peakHz);
        double scaleMax = refHz > 4300 ? 8000.0 : (refHz > 2200 ? 4000.0 : (refHz > 1150 ? 2000.0 : 1000.0));
        double arcR = 39.0;
        var trackBrush = StudioPalette.BrushOf(light ? "#E3E8F0" : "#242A34");
        DrawArc(dc, cx, cy, arcR, 135, 270, new Pen(trackBrush, 3.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

        double norm = Math.Min(1.0, (curHz > 0 ? curHz : _peakHz) / scaleMax);
        if (norm > 0.01)
            DrawArc(dc, cx, cy, arcR, 135, 270 * norm, new Pen(new SolidColorBrush(steel), 3.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

        var ff = new FontFamily("Segoe UI, Microsoft YaHei UI");
        var ftHz = new FormattedText($"{curHz} Hz", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(ff, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 20.0,
            curHz > 0 ? new SolidColorBrush(steel) : StudioPalette.BrushOf(light ? "#1E2631" : "#E6ECF2"), dpi);
        dc.DrawText(ftHz, new Point(cx - ftHz.Width / 2, cy - ftHz.Height / 2));

        var ftSub = new FormattedText($"峰值 {_peakHz} Hz", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(ff, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal), 11.0,
            _peakHz > 0 ? new SolidColorBrush(sage) : StudioPalette.BrushOf(light ? "#6D7A8A" : "#8A94A2"), dpi);
        dc.DrawText(ftSub, new Point(cx - ftSub.Width / 2, h - 24));

        dc.Pop();
    }

    private static void DrawArc(DrawingContext dc, double cx, double cy, double r, double startDeg, double sweepDeg, Pen pen)
    {
        if (sweepDeg <= 0.5) return;
        double rad0 = startDeg * Math.PI / 180.0;
        double rad1 = (startDeg + Math.Min(359.5, sweepDeg)) * Math.PI / 180.0;
        var p0 = new Point(cx + r * Math.Cos(rad0), cy + r * Math.Sin(rad0));
        var p1 = new Point(cx + r * Math.Cos(rad1), cy + r * Math.Sin(rad1));
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    /// <summary>
    /// Dedicated high-priority Win32 HWND_MESSAGE Raw Input mouse packet sampler.
    /// Zero allocations per WM_INPUT packet; handles 125 Hz – 8000 Hz cleanly.
    /// </summary>
    private sealed class RawMouseRateSampler
    {
        private const int WM_CLOSE = 0x0010;
        private const int WM_INPUT = 0x00FF;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIM_TYPEMOUSE = 0;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RIDEV_REMOVE = 0x00000001;
        private static readonly nint HWND_MESSAGE = new(-3);

        private const int RingCap = 4096;
        private readonly double[] _ring = new double[RingCap];
        private readonly object _ringLock = new();
        private int _head;
        private int _count;
        private int _peakHz;

        private readonly object _lifeLock = new();
        private Thread? _thread;
        private nint _hwnd;
        private volatile bool _armed;
        private volatile bool _running;
        private WndProcDelegate? _wndProcRef;

        public void SetArmed(bool armed)
        {
            _armed = armed;
            if (!armed)
            {
                lock (_ringLock) { _count = 0; _head = 0; }
            }
        }

        public void Reset()
        {
            lock (_ringLock)
            {
                _count = 0;
                _head = 0;
                _peakHz = 0;
            }
        }

        public void Start()
        {
            lock (_lifeLock)
            {
                if (_running) return;
                _running = true;
                _thread = new Thread(MessageLoop)
                {
                    IsBackground = true,
                    Priority = ThreadPriority.AboveNormal,
                    Name = "RawMousePollingSampler"
                };
                _thread.Start();
            }
        }

        public void Stop()
        {
            Thread? t;
            nint h;
            lock (_lifeLock)
            {
                if (!_running) return;
                _running = false;
                h = _hwnd;
                t = _thread;
                _thread = null;
            }
            if (h != 0)
            {
                try { PostMessageW(h, WM_CLOSE, 0, 0); } catch { }
            }
            try { t?.Join(400); } catch { }
        }

        public (int LiveHz, int PeakHz) ComputeRates(double nowSec)
        {
            lock (_ringLock)
            {
                if (_count < 2) return (0, _peakHz);

                int lastIdx = (_head - 1 + RingCap) % RingCap;
                double lastTs = _ring[lastIdx];
                if ((nowSec - lastTs) > 0.25)
                    return (0, _peakHz);

                // Walk backward through current continuous motion burst (max 0.30s, break on >30ms gap)
                double prevTs = lastTs;
                double firstTs = lastTs;
                int burstCount = 1;
                int maxWalk = Math.Min(_count, RingCap);

                for (int step = 1; step < maxWalk; step++)
                {
                    int idx = (_head - 1 - step + RingCap) % RingCap;
                    double ts = _ring[idx];
                    if ((prevTs - ts) > 0.030) break;
                    if ((lastTs - ts) > 0.300) break;
                    firstTs = ts;
                    prevTs = ts;
                    burstCount++;
                }

                double span = lastTs - firstTs;
                if (burstCount < 6 || span < 0.035)
                    return (0, _peakHz);

                int live = (int)Math.Round((burstCount - 1) / span);
                if (burstCount >= 12 && span >= 0.080 && live > _peakHz)
                    _peakHz = live;

                return (live, _peakHz);
            }
        }

        private void RecordPacket()
        {
            double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            lock (_ringLock)
            {
                _ring[_head] = now;
                _head = (_head + 1) % RingCap;
                if (_count < RingCap) _count++;
            }
        }

        private void MessageLoop()
        {
            string className = $"USBPeripheralHub_RawMouse_{Guid.NewGuid():N}";
            nint hInst = GetModuleHandleW(null);
            _wndProcRef = SamplerWndProc;

            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcRef),
                hInstance = hInst,
                lpszClassName = className,
            };

            ushort atom = RegisterClassExW(ref wc);
            if (atom == 0)
            {
                lock (_lifeLock) { _running = false; }
                return;
            }

            nint hwnd = CreateWindowExW(0, className, "", 0, 0, 0, 0, 0, HWND_MESSAGE, 0, hInst, 0);
            if (hwnd == 0)
            {
                UnregisterClassW(className, hInst);
                lock (_lifeLock) { _running = false; }
                return;
            }

            bool shouldQuitImmediately;
            lock (_lifeLock)
            {
                _hwnd = hwnd;
                shouldQuitImmediately = !_running;
            }

            bool registered = false;
            if (!shouldQuitImmediately)
            {
                var rid = new RAWINPUTDEVICE
                {
                    usUsagePage = 0x01,
                    usUsage = 0x02,
                    dwFlags = RIDEV_INPUTSINK,
                    hwndTarget = hwnd,
                };
                registered = RegisterRawInputDevices(new[] { rid }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());

                while (GetMessageW(out MSG msg, 0, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
            }

            if (registered)
            {
                var rm = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x02, dwFlags = RIDEV_REMOVE, hwndTarget = 0 };
                RegisterRawInputDevices(new[] { rm }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
            }

            if (IsWindow(hwnd))
                DestroyWindow(hwnd);

            UnregisterClassW(className, hInst);
            lock (_lifeLock)
            {
                _hwnd = 0;
                _running = false;
            }
        }

        private nint SamplerWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
        {
            if (msg == WM_INPUT)
            {
                if (_armed && lParam != 0)
                {
                    uint cb = (uint)Marshal.SizeOf<RAWINPUT_MOUSE>();
                    uint hdrSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
                    RAWINPUT_MOUSE raw = default;
                    int ret = GetRawInputData(lParam, RID_INPUT, ref raw, ref cb, hdrSize);
                    if (ret > 0 && raw.header.dwType == RIM_TYPEMOUSE && (raw.mouse.lLastX != 0 || raw.mouse.lLastY != 0))
                    {
                        RecordPacket();
                    }
                }
                return DefWindowProcW(hwnd, msg, wParam, lParam);
            }
            if (msg == WM_CLOSE)
            {
                DestroyWindow(hwnd);
                PostQuitMessage(0);
                return 0;
            }
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public nint lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public nint hInstance;
            public nint hIcon;
            public nint hCursor;
            public nint hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public nint hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public nint hwnd;
            public uint message;
            public nint wParam;
            public nint lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public nint hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public nint hDevice;
            public nint wParam;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct RAWMOUSE
        {
            [FieldOffset(0)] public ushort usFlags;
            [FieldOffset(4)] public uint ulButtons;
            [FieldOffset(8)] public uint ulRawButtons;
            [FieldOffset(12)] public int lLastX;
            [FieldOffset(16)] public int lLastY;
            [FieldOffset(20)] public uint ulExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUT_MOUSE
        {
            public RAWINPUTHEADER header;
            public RAWMOUSE mouse;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern nint GetModuleHandleW(string? lpModuleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool UnregisterClassW(string lpClassName, nint hInstance);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern nint CreateWindowExW(
            uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
            int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(nint hWnd);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(nint hWnd);

        [DllImport("user32.dll")]
        private static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

        [DllImport("user32.dll")]
        private static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern nint DispatchMessageW(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

        [DllImport("user32.dll")]
        private static extern void PostQuitMessage(int nExitCode);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetRawInputData(nint hRawInput, uint uiCommand, ref RAWINPUT_MOUSE pData, ref uint pcbSize, uint cbSizeHeader);
    }
}
