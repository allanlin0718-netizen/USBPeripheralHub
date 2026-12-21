using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using USBPeripheralHub.Controls;
using USBPeripheralHub.Models;
using USBPeripheralHub.Services;

namespace USBPeripheralHub.Views;

public partial class TrayFlyoutWindow : Window
{
    public event Action? OpenMainRequested;
    public event Action? OpenTrafficRequested;
    public event Action? ExitRequested;
    public event Action<MonitorInfo, int>? BrightnessChanged;
    public event Action<int>? DpiSelected;

    private bool _suppressHideOnDeactivate;

    public TrayFlyoutWindow()
    {
        InitializeComponent();
        Deactivated += (s, e) => { if (!_suppressHideOnDeactivate) Hide(); };
    }

    public void UpdateContent(
        IReadOnlyList<DeviceInfo> devices,
        IReadOnlyList<MonitorInfo> monitors,
        int? currentDpi,
        IReadOnlyList<int> dpiPresets)
    {
        // Devices battery section
        DevicesPanel.Children.Clear();
        var batDevs = devices.Where(d => d.BatteryPercent.HasValue || d.BatteryStatus == "休眠中").Take(4).ToList();
        if (batDevs.Count == 0)
        {
            var emptyTb = new TextBlock { Text = "无无线设备", FontSize = 10.5, Margin = new Thickness(0, 2, 0, 2) };
            emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            DevicesPanel.Children.Add(emptyTb);
        }
        else
        {
            foreach (var d in batDevs)
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var nameTb = new TextBlock
                {
                    Text = StudioPalette.ShortenDeviceName(d.Name, d.Category),
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");
                Grid.SetColumn(nameTb, 0);
                row.Children.Add(nameTb);

                if (d.BatteryPercent.HasValue)
                {
                    bool chg = d.BatteryStatus.Contains("充");
                    var icon = new PhoneBatteryIconControl
                    {
                        Percent = d.BatteryPercent.Value,
                        Charging = chg,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(6, 0, 5, 0)
                    };
                    Grid.SetColumn(icon, 1);

                    string fgKey = d.BatteryPercent.Value >= 50 ? "AccentSage" : (d.BatteryPercent.Value >= 20 ? "AccentWarn" : "AccentDanger");
                    var pctTb = new TextBlock
                    {
                        Text = $"{(chg ? "⚡" : "")}{d.BatteryPercent}%",
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center,
                        MinWidth = 32,
                        TextAlignment = TextAlignment.Right
                    };
                    pctTb.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
                    Grid.SetColumn(pctTb, 2);
                    row.Children.Add(icon);
                    row.Children.Add(pctTb);
                }
                else
                {
                    var sleepTb = new TextBlock { Text = "休眠中", FontSize = 10.5, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
                    sleepTb.SetResourceReference(TextBlock.ForegroundProperty, "AccentWarn");
                    Grid.SetColumn(sleepTb, 2);
                    row.Children.Add(sleepTb);
                }
                DevicesPanel.Children.Add(row);
            }
        }

        // Monitors brightness sliders
        MonitorsPanel.Children.Clear();
        var ctrlMons = monitors.Where(m => m.Brightness.HasValue).Take(2).ToList();
        if (ctrlMons.Count == 0)
        {
            var emptyM = new TextBlock { Text = "无可用显示器", FontSize = 10.5 };
            emptyM.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            MonitorsPanel.Children.Add(emptyM);
        }
        else
        {
            foreach (var m in ctrlMons)
            {
                var panel = new StackPanel { Margin = new Thickness(0, 1, 0, 4) };
                var top = new Grid { Margin = new Thickness(0, 0, 0, 2) };
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var lbl = new TextBlock { Text = $"亮度 · {m.Name}", FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis };
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");
                var valLbl = new TextBlock { Text = $"{m.Brightness}%", FontSize = 11, FontWeight = FontWeights.SemiBold };
                valLbl.SetResourceReference(TextBlock.ForegroundProperty, "AccentWarn");
                Grid.SetColumn(valLbl, 1);
                top.Children.Add(lbl);
                top.Children.Add(valLbl);

                var slider = new Slider
                {
                    Minimum = 0, Maximum = 100, Value = m.Brightness ?? 50,
                    Height = 16, Style = (Style)FindResource("WarmSlider")
                };
                slider.ValueChanged += (s, e) => valLbl.Text = $"{(int)Math.Round(e.NewValue)}%";
                slider.PreviewMouseLeftButtonUp += (s, e) => BrightnessChanged?.Invoke(m, (int)Math.Round(slider.Value));

                panel.Children.Add(top);
                panel.Children.Add(slider);
                MonitorsPanel.Children.Add(panel);
            }
        }

        // CoreFan Concentric DPI Presets (R=6 inside R=7 track)
        DpiButtonsGrid.Children.Clear();
        var showPresets = dpiPresets.Take(4).ToList();
        if (showPresets.Count == 0) showPresets = new() { 800, 1200, 1600, 3200 };
        foreach (int dpi in showPresets)
        {
            bool active = currentDpi.HasValue && currentDpi.Value == dpi;
            var btn = new Button
            {
                Content = dpi.ToString(),
                Style = (Style)FindResource("PresetButton"),
                Tag = active ? "Selected" : null,
                FontSize = 10.5,
                Padding = new Thickness(2, 3.5, 2, 3.5),
            };
            int captured = dpi;
            btn.Click += (s, e) => DpiSelected?.Invoke(captured);
            DpiButtonsGrid.Children.Add(btn);
        }
    }

    public void UpdateTraffic(string mode, double proxyDown, double directDown)
    {
        TxtTrafficHeader.Text = mode switch
        {
            "clash_tun" => "分流实时下载 · TUN",
            "clash_sysproxy" => "分流实时下载 · 系统代理",
            "nic_only" => "分流实时下载 · 物理网卡",
            _ => "分流实时下载 · 未连接",
        };
        BtnProxySpd.Content = mode is "clash_tun" or "clash_sysproxy"
            ? $"代理 ↓ {TrafficFormat.Speed(proxyDown, true)}"
            : "代理 ↓ --";
        BtnDirectSpd.Content = mode != "offline"
            ? $"直连 ↓ {TrafficFormat.Speed(directDown, true)}"
            : "直连 ↓ --";
    }

    public void ShowNearCursor(bool captureMode = false)
    {
        _suppressHideOnDeactivate = captureMode;
        UpdateLayout();
        if (captureMode)
        {
            Left = 100; Top = 100;
            Show();
            return;
        }

        var work = SystemParameters.WorkArea;
        var pt = System.Windows.Forms.Control.MousePosition;
        var src = PresentationSource.FromVisual(this);
        double scaleX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double scaleY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        double mx = pt.X / scaleX;
        double my = pt.Y / scaleY;

        Show();
        UpdateLayout();
        double w = ActualWidth > 0 ? ActualWidth : 286;
        double h = ActualHeight > 0 ? ActualHeight : 280;
        Left = Math.Clamp(mx - w * 0.5, work.Left + 8, work.Right - w - 8);
        Top = Math.Clamp(my - h - 12, work.Top + 8, work.Bottom - h - 8);
        Activate();
    }

    private void BtnOpenMain_Click(object sender, RoutedEventArgs e) { Hide(); OpenMainRequested?.Invoke(); }
    private void BtnOpenTraffic_Click(object sender, RoutedEventArgs e) { Hide(); OpenTrafficRequested?.Invoke(); }
    private void BtnExit_Click(object sender, RoutedEventArgs e) { Hide(); ExitRequested?.Invoke(); }
}
