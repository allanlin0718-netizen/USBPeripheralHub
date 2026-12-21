using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using USBPeripheralHub.Controls;
using USBPeripheralHub.Models;
using USBPeripheralHub.Services;
using USBPeripheralHub.Views;
using Forms = System.Windows.Forms;

namespace USBPeripheralHub;

public partial class MainWindow : Window
{
    private readonly DeviceScannerService _scanner = new();
    private readonly MonitorService _monitorSvc = new();
    private readonly RawInputAndMacroService _rawMacro = new();
    private readonly ClashTrafficService _trafficSvc = new();

    private readonly AppSettings _settings;
    private readonly Dictionary<string, LightingProfile> _lightingProfiles;
    private readonly List<MacroItem> _macros;
    private readonly G913WakeController _wakeCtrl;
    private readonly TrayFlyoutWindow _trayFlyout;
    private Forms.NotifyIcon? _trayIcon;

    private List<DeviceInfo> _devices = new();
    private List<LogitechDeviceState> _logiStates = new();
    private List<CompXDeviceState> _compxStates = new();
    private List<MonitorInfo> _monitors = new();

    private readonly DispatcherTimer _pollTimer = new();
    private readonly DispatcherTimer _trafficUiTimer = new();
    private bool _scanning;
    private bool _isShuttingDown;
    private bool _captureMode;
    private bool _trafficPageActive;
    private double _lastDeviceChangeMono;

    public bool IsRawInputRegistered => _rawMacro.RawInputRegistered;

    public MainWindow(bool captureMode = false)
    {
        _captureMode = captureMode;
        _settings = ConfigStorage.LoadSettings();
        ThemeService.ApplyTheme(_settings.IsLightTheme);

        InitializeComponent();

        ThemeDayRadio.IsChecked = _settings.IsLightTheme;
        ThemeNightRadio.IsChecked = !_settings.IsLightTheme;

        _lightingProfiles = ConfigStorage.LoadLightingProfiles();
        _macros = ConfigStorage.LoadMacros();
        _wakeCtrl = new G913WakeController(_scanner, _settings, _lightingProfiles);

        _trayFlyout = new TrayFlyoutWindow();
        WireTrayFlyoutEvents();
        WirePageEvents();
        SetupMacroEngine();

        PageSettings.LoadSettings(_settings);
        PageLighting.LoadProfiles(_lightingProfiles);
        PageMacro.LoadMacros(_macros, _settings.MacroGlobalEnabled);
        PageDevices.UpdateMacroSummary(_settings.MacroGlobalEnabled, _macros.Count, _macros.Count(m => m.Enabled));
        PageTraffic.BindService(_trafficSvc);

        _trafficSvc.Start();

        SourceInitialized += OnSourceInitialized;
        StateChanged += (_, _) => SyncWindowChromeState();
        Loaded += (s, e) =>
        {
            SyncWindowChromeState();
            if (!_captureMode) SetupTrayIcon();
            StartScan(includeVirtual: false, reason: "启动初始化");
        };
        Closing += OnWindowClosing;

        _pollTimer.Interval = TimeSpan.FromSeconds(Math.Max(30, _settings.PollIntervalSec));
        _pollTimer.Tick += (s, e) =>
        {
            if (_wakeCtrl.HasIdleLightsOff && _settings.KeyboardIdleSleepSec > 0 && _wakeCtrl.SecondsSinceKeyActivity >= _settings.KeyboardIdleSleepSec)
                return;
            StartScan(PageDevices.IncludeVirtual, "定时刷新", skipMonitors: _monitors.Count > 0);
        };
        _pollTimer.Start();

        _trafficUiTimer.Interval = TimeSpan.FromMilliseconds(500);
        _trafficUiTimer.Tick += OnTrafficUiTick;
        _trafficUiTimer.Start();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        ThemeService.ApplyWindowDwmTheme(this, _settings.IsLightTheme);
        _rawMacro.RegisterWindowSinks(hwnd);
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    private void SyncWindowChromeState()
    {
        bool maximized = WindowState == WindowState.Maximized;
        WindowRootBorder.Margin = maximized ? new Thickness(7) : new Thickness(0);
        WindowRootBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        MaxRestoreBtn.ToolTip = maximized ? "还原" : "最大化";
        MaxRestoreIcon.Data = Geometry.Parse(maximized
            ? "M 0.6,2.6 H 7.4 V 9.4 H 0.6 Z M 2.6,2.6 V 0.6 H 9.4 V 7.4 H 7.4"
            : "M 0.6,0.6 H 9.4 V 9.4 H 0.6 Z");
    }

    public void SetThemeMode(bool isLight, bool persist = true)
    {
        _settings.IsLightTheme = isLight;
        ThemeNightRadio.IsChecked = !isLight;
        ThemeDayRadio.IsChecked = isLight;
        ThemeService.ApplyTheme(isLight);
        ThemeService.ApplyWindowDwmTheme(this, isLight);
        RefreshSidebarBatteries();
        if (persist) ConfigStorage.SaveSettings(_settings);
    }

    private void OnThemeModeClick(object sender, RoutedEventArgs e)
    {
        bool isLight = (sender as RadioButton)?.Tag?.ToString() == "Day";
        SetThemeMode(isLight, persist: true);
    }

    private void OnMinimizeWindowClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeRestoreWindowClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseWindowClick(object sender, RoutedEventArgs e) => Close();

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == RawInputAndMacroService.WM_INPUT)
        {
            if (RawInputAndMacroService.TryDecodeWmInputKeyDown(lParam, out string keyName))
                _wakeCtrl.OnKeyDown(keyName);
        }
        else if (msg == RawInputAndMacroService.WM_POWERBROADCAST)
        {
            var pk = RawInputAndMacroService.DecodePowerBroadcast(wParam, lParam);
            if (pk != PowerEventKind.None) _wakeCtrl.OnPowerEvent(pk);
        }
        else if (msg == RawInputAndMacroService.WM_DEVICECHANGE)
        {
            int wp = (int)wParam;
            if (wp is 0x0007 or 0x8000 or 0x8004)
            {
                double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                if ((now - _lastDeviceChangeMono) >= 1.8)
                {
                    _lastDeviceChangeMono = now;
                    Dispatcher.BeginInvoke(() => StartScan(PageDevices.IncludeVirtual, "USB 热插拔变化", skipMonitors: true));
                }
            }
        }
        return 0;
    }

    private static System.Drawing.Icon LoadAppTrayIcon()
    {
        try
        {
            var sri = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/USBPeripheralHub.ico"));
            if (sri != null)
            {
                using var stream = sri.Stream;
                return new System.Drawing.Icon(stream, 32, 32);
            }
        }
        catch { }
        return StudioPalette.CreateTrayAppIcon();
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = LoadAppTrayIcon(),
            Text = "USB 外设控制中心",
            Visible = true,
        };
        _trayIcon.MouseClick += (s, e) =>
        {
            if (e.Button == Forms.MouseButtons.Right)
                Dispatcher.BeginInvoke(ShowTrayFlyout);
            else if (e.Button == Forms.MouseButtons.Left)
                Dispatcher.BeginInvoke(ShowMainWindow);
        };
        _trayIcon.DoubleClick += (s, e) => Dispatcher.BeginInvoke(ShowMainWindow);
    }

    private void ShowTrayFlyout()
    {
        int? curDpi = _compxStates.FirstOrDefault()?.Dpi?.CurrentDpi ?? _logiStates.FirstOrDefault(s => s.Dpi != null)?.Dpi?.CurrentDpi;
        _trayFlyout.UpdateContent(_devices, _monitors, curDpi, _settings.DpiPresets);
        var (mode, pDn, dDn, _, _) = _trafficSvc.GetTrayStatus();
        _trayFlyout.UpdateTraffic(mode, pDn, dDn);
        _trayFlyout.ShowNearCursor(captureMode: false);
    }

    public TrayFlyoutWindow ShowFlyoutForCapture()
    {
        int? curDpi = _compxStates.FirstOrDefault()?.Dpi?.CurrentDpi ?? _logiStates.FirstOrDefault(s => s.Dpi != null)?.Dpi?.CurrentDpi;
        _trayFlyout.UpdateContent(_devices, _monitors, curDpi, _settings.DpiPresets);
        var (mode, pDn, dDn, _, _) = _trafficSvc.GetTrayStatus();
        _trayFlyout.UpdateTraffic(mode, pDn, dDn);
        _trayFlyout.ShowNearCursor(captureMode: true);
        return _trayFlyout;
    }

    private void ShowMainWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void WireTrayFlyoutEvents()
    {
        _trayFlyout.OpenMainRequested += ShowMainWindow;
        _trayFlyout.OpenTrafficRequested += () => { ShowMainWindow(); SwitchToPage(5); };
        _trayFlyout.ExitRequested += () =>
        {
            ForceShutdownCleanup();
            Application.Current.Shutdown(0);
        };
        _trayFlyout.BrightnessChanged += (mon, pct) => Task.Run(() =>
        {
            _monitorSvc.SetBrightness(mon, pct);
            Dispatcher.BeginInvoke(() => PageDisplay.UpdateMonitors(_monitors));
        });
        _trayFlyout.DpiSelected += dpi =>
        {
            var cx = _compxStates.FirstOrDefault();
            if (cx != null)
            {
                Task.Run(() =>
                {
                    _scanner.CompX.SetDpi(cx, dpi);
                    Dispatcher.BeginInvoke(() => PageMouse.UpdateMice(_compxStates, _logiStates, _settings.DpiPresets));
                });
                return;
            }
            var lg = _logiStates.FirstOrDefault(s => s.Dpi != null);
            if (lg != null)
            {
                Task.Run(() =>
                {
                    _scanner.Logitech.SetDpi(lg, dpi);
                    Dispatcher.BeginInvoke(() => PageMouse.UpdateMice(_compxStates, _logiStates, _settings.DpiPresets));
                });
            }
        };
    }

    private void SetupMacroEngine()
    {
        _rawMacro.UpdateMacros(_macros);
        _rawMacro.SetGlobalEnabled(_settings.MacroGlobalEnabled);
        _rawMacro.TriggerCaptured += key => Dispatcher.BeginInvoke(() => PageMacro.OnTriggerCaptured(key));
        _rawMacro.RecordedStep += step => Dispatcher.BeginInvoke(() => PageMacro.OnRecordedStep(step));
    }

    private void WirePageEvents()
    {
        _wakeCtrl.UiReactiveDelta += delta =>
        {
            if (IsVisible && WindowState != WindowState.Minimized)
                Dispatcher.BeginInvoke(() => PageLighting.OnReactiveDelta(delta));
        };
        _wakeCtrl.RequestRescan += () => Dispatcher.BeginInvoke(() => StartScan(PageDevices.IncludeVirtual, "无线外设已唤醒", skipMonitors: true));
        _wakeCtrl.DeviceQuickWoke += st => Dispatcher.BeginInvoke(() =>
        {
            int idx = _logiStates.FindIndex(c => c.Pid == st.Pid && c.DeviceIndex == st.DeviceIndex);
            if (idx >= 0) _logiStates[idx] = st; else _logiStates.Add(st);
            var dev = _devices.FirstOrDefault(d => d.Vid == LogitechHidppService.LogitechVid && d.Pid == st.Pid);
            if (dev != null)
            {
                dev.BatteryPercent = st.BatteryPercent;
                dev.BatteryStatus = st.BatteryStatus;
                dev.Note = "0x8081 单键背光";
            }
            RefreshSidebarBatteries();
            UpdateHeaderStatus();
            PageDevices.UpdateDevices(_devices, 55, "无线外设极速唤醒");
            PageLighting.UpdateDevices(_logiStates);
        });

        PageDevices.RefreshRequested += incVirt => StartScan(incVirt, "手动刷新");

        PageMouse.ApplyDpiRequested += (target, dpi) => Task.Run(() =>
        {
            var res = target.CompX != null
                ? _scanner.CompX.SetDpi(target.CompX, dpi)
                : (target.Logitech != null ? _scanner.Logitech.SetDpi(target.Logitech, dpi) : (false, "未选择鼠标"));
            Dispatcher.BeginInvoke(() =>
            {
                PageMouse.SetFeedback(res.Item2, isRate: false);
                PageMouse.UpdateMice(_compxStates, _logiStates, _settings.DpiPresets);
            });
        });

        PageMouse.ApplyRateRequested += (target, hz) => Task.Run(() =>
        {
            var res = target.CompX != null
                ? _scanner.CompX.SetReportRate(target.CompX, hz)
                : (target.Logitech != null ? _scanner.Logitech.SetReportRate(target.Logitech, hz) : (false, "未选择鼠标"));
            Dispatcher.BeginInvoke(() =>
            {
                PageMouse.SetFeedback(res.Item2, isRate: true);
                PageMouse.UpdateMice(_compxStates, _logiStates, _settings.DpiPresets);
            });
        });

        PageDisplay.RescanRequested += () => StartScan(PageDevices.IncludeVirtual, "显示器刷新", skipMonitors: false);
        PageDisplay.SetBrightnessRequested += (mon, pct) => Task.Run(() =>
        {
            var res = _monitorSvc.SetBrightness(mon, pct);
            Dispatcher.BeginInvoke(() => PageDisplay.SetFeedback(res.Message));
        });
        PageDisplay.SetContrastRequested += (mon, pct) => Task.Run(() =>
        {
            var res = _monitorSvc.SetContrast(mon, pct);
            Dispatcher.BeginInvoke(() => PageDisplay.SetFeedback(res.Message));
        });
        PageDisplay.SetAllBrightnessRequested += pct => Task.Run(() =>
        {
            foreach (var m in _monitors.Where(x => x.Brightness.HasValue))
                _monitorSvc.SetBrightness(m, pct);
            Dispatcher.BeginInvoke(() =>
            {
                PageDisplay.UpdateMonitors(_monitors);
                PageDisplay.SetFeedback($"已将全部显示器同步至 {pct}%");
            });
        });

        PageLighting.ApplyZoneRequested += (dev, prof) => Task.Run(() =>
        {
            var res = _scanner.Logitech.ApplyZoneLighting(dev, prof.Mode, prof.ColorHex, prof.Brightness, prof.PeriodMs, prof.WaveDirection, prof.ZoneIndex);
            if (res.Ok) _wakeCtrl.OnUserAppliedLighting(dev, prof);
            Dispatcher.BeginInvoke(() => PageLighting.SetZoneFeedback(res.Message));
        });

        PageLighting.ReleaseLightingRequested += dev => Task.Run(() =>
        {
            var res = _scanner.Logitech.ReleaseLightingControl(dev);
            _wakeCtrl.OnUserReleasedLighting(dev);
            Dispatcher.BeginInvoke(() =>
            {
                PageLighting.SetZoneFeedback(res.Message);
                PageLighting.SetPerKeyFeedback(res.Message);
            });
        });

        PageLighting.ApplyPerKeyRequested += (keyColors, bright, reactive, rHex, fadeMs) =>
        {
            var prof = new LightingProfile
            {
                DeviceKey = G913Layout.PerKeyProfileKey,
                Enabled = true,
                Mode = "per_key",
                ColorHex = keyColors.Values.FirstOrDefault() ?? "#FF6B78",
                Brightness = bright,
                PerKeyColors = keyColors,
                ReactiveEnabled = reactive,
                ReactiveColorHex = rHex,
                ReactiveFadeMs = fadeMs,
            };
            _wakeCtrl.OnUserAppliedLighting(null, prof);

            var kb = _logiStates.FirstOrDefault(LogitechHidppService.IsPerKeyKeyboard);
            if (kb == null)
            {
                PageLighting.SetPerKeyFeedback("已保存");
                return;
            }
            Task.Run(() =>
            {
                var res = _scanner.Logitech.ApplyPerKeyLighting(kb, keyColors, bright, forceInit: true, keepHandleOpen: true);
                Dispatcher.BeginInvoke(() => PageLighting.SetPerKeyFeedback(res.Message));
            });
        };

        PageMacro.GlobalEnabledToggled += en =>
        {
            _settings.MacroGlobalEnabled = en;
            ConfigStorage.SaveSettings(_settings);
            _rawMacro.SetGlobalEnabled(en);
            PageDevices.UpdateMacroSummary(en, _macros.Count, _macros.Count(m => m.Enabled));
        };
        PageMacro.MacrosSaved += list =>
        {
            ConfigStorage.SaveMacros(list);
            _rawMacro.UpdateMacros(list);
            PageDevices.UpdateMacroSummary(_settings.MacroGlobalEnabled, list.Count, list.Count(m => m.Enabled));
        };
        PageMacro.RecordingToggled += rec => { if (rec) _rawMacro.StartRecording(); else _rawMacro.StopRecording(); };
        PageMacro.CaptureTriggerRequested += () => _rawMacro.BeginTriggerCapture();

        PageSettings.SettingsSaved += s =>
        {
            _pollTimer.Interval = TimeSpan.FromSeconds(Math.Max(30, s.PollIntervalSec));
            PageMouse.UpdateMice(_compxStates, _logiStates, s.DpiPresets);
        };
    }

    private void StartScan(bool includeVirtual, string reason, bool skipMonitors = false)
    {
        if (_scanning) return;
        _scanning = true;
        Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            var (devs, logi, compx) = _scanner.ScanAll(includeVirtual);
            var mons = skipMonitors && _monitors.Count > 0 ? _monitors : _monitorSvc.DiscoverMonitors();
            sw.Stop();

            Dispatcher.BeginInvoke(() =>
            {
                _scanning = false;
                _devices = devs;
                _logiStates = logi;
                _compxStates = compx;
                _monitors = mons;

                PageDevices.UpdateDevices(_devices, sw.Elapsed.TotalMilliseconds, reason);
                PageMouse.UpdateMice(_compxStates, _logiStates, _settings.DpiPresets);
                PageDisplay.UpdateMonitors(_monitors);
                PageLighting.UpdateDevices(_logiStates);
                RefreshSidebarBatteries();
                UpdateHeaderStatus();

                _wakeCtrl.OnScanCompleted(_logiStates);
            });
        });
    }

    private void UpdateHeaderStatus()
    {
        int wlCnt = _devices.Count(d => d.BatteryPercent.HasValue || d.BatteryStatus == "休眠中");
        TxtTopStatusPill.Text = wlCnt > 0 ? $"在线 · {wlCnt} 无线" : $"{_devices.Count} 外设";
    }

    private void RefreshSidebarBatteries()
    {
        SidebarBatteryPanel.Children.Clear();
        var batDevs = _devices.Where(d => d.BatteryPercent.HasValue || d.BatteryStatus == "休眠中").Take(3).ToList();
        if (batDevs.Count == 0)
        {
            var emptyTb = new TextBlock { Text = "无无线设备", FontSize = 11, Margin = new Thickness(0, 2, 0, 2) };
            emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            SidebarBatteryPanel.Children.Add(emptyTb);
            return;
        }
        foreach (var d in batDevs)
        {
            if (d.BatteryPercent.HasValue)
            {
                SidebarBatteryPanel.Children.Add(new SidebarBatteryControl
                {
                    Kind = d.Category == "鼠标" ? "mouse" : "keyboard",
                    ShortName = StudioPalette.ShortenDeviceName(d.Name, d.Category),
                    Percent = d.BatteryPercent.Value,
                    Charging = d.BatteryStatus.Contains("充"),
                    ToolTip = $"{d.Name} · {d.BatteryText}",
                });
            }
            else
            {
                var row = new Grid { Margin = new Thickness(1, 3, 1, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var nameTb = new TextBlock
                {
                    Text = StudioPalette.ShortenDeviceName(d.Name, d.Category),
                    FontSize = 11.5, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis
                };
                nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");
                row.Children.Add(nameTb);

                var sl = new TextBlock { Text = "休眠中", FontSize = 10.5, FontWeight = FontWeights.Medium };
                sl.SetResourceReference(TextBlock.ForegroundProperty, "AccentWarn");
                Grid.SetColumn(sl, 1);
                row.Children.Add(sl);
                SidebarBatteryPanel.Children.Add(row);
            }
        }
    }

    private void OnTrafficUiTick(object? sender, EventArgs e)
    {
        if (_trayFlyout.IsVisible)
        {
            var (mode, pDn, dDn, _, _) = _trafficSvc.GetTrayStatus();
            _trayFlyout.UpdateTraffic(mode, pDn, dDn);
        }
        if (IsVisible && WindowState != WindowState.Minimized && PageTraffic.Visibility == Visibility.Visible)
        {
            PageTraffic.RefreshUi();
        }
    }

    public void SwitchToPage(int index)
    {
        RadioButton[] navs = { NavDevices, NavMouse, NavDisplay, NavLighting, NavMacro, NavTraffic, NavSettings };
        if (index >= 0 && index < navs.Length) navs[index].IsChecked = true;
    }

    public void SetLightingSubTab(bool perKey) => PageLighting.SetSubTab(perKey);

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        PageDevices.Visibility = NavDevices.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageMouse.Visibility = NavMouse.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageDisplay.Visibility = NavDisplay.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageLighting.Visibility = NavLighting.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageMacro.Visibility = NavMacro.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageTraffic.Visibility = NavTraffic.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        bool nowTraffic = NavTraffic.IsChecked == true;
        if (nowTraffic != _trafficPageActive)
        {
            _trafficPageActive = nowTraffic;
            _trafficSvc.SetUiActive(nowTraffic);
            if (nowTraffic) PageTraffic.RefreshUi(forceHistory: true);
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_isShuttingDown && !_captureMode && _settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            PageMouse.Shutdown();
            if (_trafficPageActive) { _trafficPageActive = false; _trafficSvc.SetUiActive(false); }
            return;
        }
        ForceShutdownCleanup();
    }

    public void ForceShutdownCleanup()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;
        _pollTimer.Stop();
        _trafficUiTimer.Stop();
        try { _trayFlyout.Close(); } catch { }
        if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); _trayIcon = null; }
        try { PageMouse.Shutdown(); } catch { }
        _rawMacro.Dispose();
        _wakeCtrl.Dispose();
        _trafficSvc.Dispose();
    }
}
