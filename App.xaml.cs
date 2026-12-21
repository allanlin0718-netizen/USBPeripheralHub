using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using USBPeripheralHub.Services;
using USBPeripheralHub.Views;
using Application = System.Windows.Application;

namespace USBPeripheralHub;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        bool isSmokeTest = e.Args.Any(a => string.Equals(a, "--smoke-test", StringComparison.OrdinalIgnoreCase));
        int capIdx = Array.FindIndex(e.Args, a => string.Equals(a, "--capture-ui", StringComparison.OrdinalIgnoreCase));
        string? captureDir = (capIdx >= 0 && capIdx + 1 < e.Args.Length) ? e.Args[capIdx + 1] : null;
        bool startMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        if (!isSmokeTest && captureDir == null)
        {
            _singleInstanceMutex = new Mutex(true, @"Local\USBPeripheralHub_SingleInstance_Mutex", out bool createdNew);
            if (!createdNew)
            {
                // Activate existing instance if possible
                try
                {
                    nint existing = FindWindowW(null, "USB 外设控制中心");
                    if (existing != 0)
                    {
                        ShowWindow(existing, 9 /* SW_RESTORE */);
                        SetForegroundWindow(existing);
                    }
                }
                catch { }
                Shutdown(0);
                return;
            }
        }

        if (isSmokeTest)
        {
            RunSmokeTest();
            return;
        }

        var mainWin = new MainWindow(captureMode: captureDir != null);
        MainWindow = mainWin;

        if (captureDir != null)
        {
            RunUiCapture(mainWin, captureDir);
            return;
        }

        if (!startMinimized)
        {
            mainWin.Show();
            mainWin.Activate();
        }
    }

    private void RunSmokeTest()
    {
        try
        {
            Console.WriteLine("[SMOKE] Starting C# .NET 8 WPF USBPeripheralHub smoke test...");
            int mibSize = Marshal.SizeOf<WindowsNicMonitor.MIB_IF_ROW2>();
            Console.WriteLine($"[SMOKE] MIB_IF_ROW2 size = {mibSize} bytes (expected 1352)");
            if (mibSize != 1352)
                throw new InvalidOperationException($"MIB_IF_ROW2 layout mismatch: {mibSize}");
            int rawMouseSize = Controls.PollingRadarControl.RawInputMouseStructSize;
            Console.WriteLine($"[SMOKE] RAWINPUT_MOUSE size = {rawMouseSize} bytes (expected 48)");
            if (rawMouseSize != 48)
                throw new InvalidOperationException($"RAWINPUT_MOUSE layout mismatch: {rawMouseSize}");

            var scanner = new DeviceScannerService();
            var (devs, logi, compx) = scanner.ScanAll(false);
            Console.WriteLine($"[SMOKE] Devices={devs.Count}, Logitech={logi.Count}, CompX={compx.Count}");
            foreach (var l in logi)
                Console.WriteLine($"  [LOGI] {l.Name} ({l.Vid:X4}:{l.Pid:X4} idx={l.DeviceIndex}) bat={l.BatteryPercent}% ({l.BatteryStatus}) sleep={l.IsSleeping} perKey={l.Rgb?.SupportsPerKey}");
            foreach (var c in compx)
                Console.WriteLine($"  [COMPX] {c.Name} ({c.Vid:X4}:{c.Pid:X4}) bat={c.BatteryPercent}% {c.BatteryVoltageMv}mV dpi={c.Dpi?.CurrentDpi} rate={c.ReportRateHz}Hz");

            var monSvc = new MonitorService();
            var mons = monSvc.DiscoverMonitors();
            Console.WriteLine($"[SMOKE] Monitors={mons.Count}");
            foreach (var m in mons)
                Console.WriteLine($"  [MON] {m.Name} ({m.Connection}) {m.ResolutionText} method={m.ControlMethod} bright={m.Brightness}% contrast={m.Contrast}%");

            using var traffic = new ClashTrafficService();
            var (nicOk, _, _, nicLabel) = traffic.NicMonitor.Sample();
            Console.WriteLine($"[SMOKE] Physical NIC available={nicOk}, label='{nicLabel}'");
            bool clashOk = traffic.Client.EnsureConnected();
            Console.WriteLine($"[SMOKE] Clash connected={clashOk}, ver={traffic.Client.Version}, ep={traffic.Client.ActiveEndpoint?.DisplayLabel()}, tun={traffic.Client.GetTunEnabled()}");
            var hist = traffic.Storage.GetAllTimeTotals();
            Console.WriteLine($"[SMOKE] Preserved history all-time: proxy={TrafficFormat.Bytes(hist.ProxyTotal)}, direct={TrafficFormat.Bytes(hist.DirectTotal)}");

            // Also verify MainWindow instantiates cleanly + RawInput registers
            var win = new MainWindow(captureMode: true);
            win.Show();
            bool rawOk = win.IsRawInputRegistered;
            Console.WriteLine($"[SMOKE] MainWindow constructed & RawInput registered={rawOk}");
            win.ForceShutdownCleanup();
            win.Close();
            scanner.Logitech.Dispose();

            Console.WriteLine("[SMOKE] ALL CHECKS PASSED.");
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[SMOKE] FAILED: {ex}");
            Shutdown(1);
        }
    }

    private async void RunUiCapture(MainWindow win, string outDir)
    {
        try
        {
            Directory.CreateDirectory(outDir);
            win.Width = 1180;
            win.Height = 760;
            win.Left = 60;
            win.Top = 40;
            win.Show();
            win.SetThemeMode(isLight: false, persist: false);

            // Wait for initial live hardware scan + traffic sample to populate
            await Task.Delay(2400);

            string[] pages = { "01_devices", "02_mouse", "03_display", "04_lighting_zone", "05_macro", "06_traffic", "07_settings" };
            int[] navIndices = { 0, 1, 2, 3, 4, 5, 6 };

            for (int i = 0; i < pages.Length; i++)
            {
                win.SwitchToPage(navIndices[i]);
                if (pages[i] == "04_lighting_zone")
                    win.SetLightingSubTab(perKey: false);
                await Task.Delay(320);
                RenderElementToPng(win, Path.Combine(outDir, $"{pages[i]}.png"));
            }

            // Also capture G913 Per-Key subtab
            win.SwitchToPage(3);
            win.SetLightingSubTab(perKey: true);
            await Task.Delay(320);
            RenderElementToPng(win, Path.Combine(outDir, "04b_lighting_perkey.png"));

            // Capture populated TrayFlyoutWindow (Night mode)
            var flyout = win.ShowFlyoutForCapture();
            await Task.Delay(300);
            RenderElementToPng(flyout, Path.Combine(outDir, "08_tray_flyout.png"));
            flyout.Hide();

            // Also capture CoreFan Day Mode (☀ 白天) samples to verify dynamic theme parity!
            win.SetThemeMode(isLight: true, persist: false);
            win.SwitchToPage(0);
            await Task.Delay(260);
            RenderElementToPng(win, Path.Combine(outDir, "09_day_devices.png"));

            win.SwitchToPage(5);
            await Task.Delay(260);
            RenderElementToPng(win, Path.Combine(outDir, "10_day_traffic.png"));

            var dayFlyout = win.ShowFlyoutForCapture();
            await Task.Delay(260);
            RenderElementToPng(dayFlyout, Path.Combine(outDir, "11_day_tray_flyout.png"));
            dayFlyout.Hide();
            win.SetThemeMode(isLight: false, persist: false);

            win.ForceShutdownCleanup();
            win.Close();
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[CAPTURE] FAILED: {ex}");
            Shutdown(1);
        }
    }

    private static void RenderElementToPng(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(element);
        int pw = Math.Max(1, (int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX));
        int ph = Math.Max(1, (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY));
        var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(element);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _singleInstanceMutex?.ReleaseMutex(); _singleInstanceMutex?.Dispose(); } catch { }
        base.OnExit(e);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string? lpClassName, string lpWindowName);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
}
