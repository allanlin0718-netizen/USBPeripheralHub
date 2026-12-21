using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using USBPeripheralHub.Controls;
using USBPeripheralHub.Models;
using USBPeripheralHub.Services;

namespace USBPeripheralHub.Views;

public partial class LightingView : UserControl
{
    private static readonly string[] Swatches = { "#FF6B78", "#38BDF8", "#34D399", "#A78BFA", "#FBBF24", "#FB7185", "#FFFFFF", "#FFE4B5", "#00E5FF", "#000000" };
    private List<LogitechDeviceState> _rgbDevices = new();
    private Dictionary<string, LightingProfile> _profiles = new();

    public event Action<LogitechDeviceState, LightingProfile>? ApplyZoneRequested;
    public event Action<LogitechDeviceState>? ReleaseLightingRequested;
    public event Action<Dictionary<string, string>, int, bool, string, int>? ApplyPerKeyRequested;

    public LightingView()
    {
        InitializeComponent();
        BuildSwatches(ZoneSwatchPanel, hex => TxtZoneHex.Text = hex);
        BuildSwatches(PkSwatchPanel, hex => TxtPkHex.Text = hex);
        KbMatrix.SelectionChanged += sel => TxtSelCount.Text = $"已选 {sel.Count} 键";
    }

    private static void BuildSwatches(Panel panel, Action<string> onPick)
    {
        foreach (string hex in Swatches)
        {
            var btn = new Button
            {
                Width = 22, Height = 22, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(0),
                Background = StudioPalette.BrushOf(hex),
                BorderBrush = StudioPalette.BrushOf(hex == "#000000" ? "#3B4159" : "#2B3042"),
                ToolTip = hex,
            };
            string captured = hex;
            btn.Click += (s, e) => onPick(captured);
            panel.Children.Add(btn);
        }
    }

    public void SetSubTab(bool perKey)
    {
        RbPerKeyTab.IsChecked = perKey;
        RbZoneTab.IsChecked = !perKey;
        ZonePanel.Visibility = perKey ? Visibility.Collapsed : Visibility.Visible;
        PerKeyPanel.Visibility = perKey ? Visibility.Visible : Visibility.Collapsed;
    }

    public void LoadProfiles(Dictionary<string, LightingProfile> profiles)
    {
        _profiles = profiles;
        if (profiles.TryGetValue(G913Layout.PerKeyProfileKey, out var pk))
        {
            if (pk.PerKeyColors.Count > 0) KbMatrix.SetAllColors(pk.PerKeyColors);
            SliderPkBright.Value = Math.Clamp(pk.Brightness, 5, 100);
            TxtPkBright.Text = $"{(int)SliderPkBright.Value}%";
            ChkReactive.IsChecked = pk.ReactiveEnabled;
            TxtReactiveHex.Text = string.IsNullOrWhiteSpace(pk.ReactiveColorHex) ? "#FFFFFF" : pk.ReactiveColorHex;
            TxtFadeMs.Text = Math.Clamp(pk.ReactiveFadeMs, 150, 3000).ToString();
            TxtZoneHex.Text = string.IsNullOrWhiteSpace(pk.ColorHex) ? "#FF6B78" : pk.ColorHex;
            SliderZoneBright.Value = Math.Clamp(pk.Brightness, 5, 100);
            TxtZoneBright.Text = $"{(int)SliderZoneBright.Value}%";
        }
    }

    public void UpdateDevices(List<LogitechDeviceState> logiStates)
    {
        _rgbDevices = logiStates.Where(s => s.Rgb != null || LogitechHidppService.IsPerKeyKeyboard(s)).ToList();
        CmbRgbDevice.ItemsSource = _rgbDevices.Select(s => $"{StudioPalette.ShortenDeviceName(s.Name)} ({s.ConnectionType})").ToList();
        if (_rgbDevices.Count > 0 && CmbRgbDevice.SelectedIndex < 0)
            CmbRgbDevice.SelectedIndex = 0;

        var kb = _rgbDevices.FirstOrDefault(LogitechHidppService.IsPerKeyKeyboard);
        if (kb != null)
        {
            string shortName = StudioPalette.ShortenDeviceName(kb.Name, "Logitech G913");
            TxtKbState.Text = kb.IsSleeping ? $"{shortName} · 休眠中" : $"{shortName} · 已连接";
            PillKbState.Style = (Style)FindResource(kb.IsSleeping ? "PillAmber" : "PillGreen");
            TxtKbState.SetResourceReference(TextBlock.ForegroundProperty, kb.IsSleeping ? "PillAmberFg" : "PillGreenFg");
        }
        else
        {
            TxtKbState.Text = "离线";
            PillKbState.Style = (Style)FindResource("PillGray");
            TxtKbState.SetResourceReference(TextBlock.ForegroundProperty, "TextBadge");
        }
    }

    public void OnReactiveDelta(Dictionary<string, string> delta) => KbMatrix.SetReactiveDelta(delta);
    public void SetZoneFeedback(string msg) => TxtZoneFeedback.Text = msg;
    public void SetPerKeyFeedback(string msg) => TxtPkFeedback.Text = msg;

    private LogitechDeviceState? SelectedRgbDevice =>
        CmbRgbDevice.SelectedIndex >= 0 && CmbRgbDevice.SelectedIndex < _rgbDevices.Count
            ? _rgbDevices[CmbRgbDevice.SelectedIndex] : _rgbDevices.FirstOrDefault();

    private void SubTab_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        bool pk = RbPerKeyTab.IsChecked == true;
        ZonePanel.Visibility = pk ? Visibility.Collapsed : Visibility.Visible;
        PerKeyPanel.Visibility = pk ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TxtZoneHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ZoneColorPreview == null) return;
        try { ZoneColorPreview.Background = StudioPalette.BrushOf(TxtZoneHex.Text); } catch { }
    }

    private void TxtPkHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (PkColorPreview == null) return;
        try { PkColorPreview.Background = StudioPalette.BrushOf(TxtPkHex.Text); } catch { }
    }

    private void TxtReactiveHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ReactiveColorBox == null) return;
        try { ReactiveColorBox.Background = StudioPalette.BrushOf(TxtReactiveHex.Text); } catch { }
    }

    private void SliderZoneBright_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    { if (TxtZoneBright != null) TxtZoneBright.Text = $"{(int)Math.Round(e.NewValue)}%"; }

    private void SliderZonePeriod_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    { if (TxtZonePeriod != null) TxtZonePeriod.Text = $"{e.NewValue / 1000.0:F1}s"; }

    private void SliderPkBright_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    { if (TxtPkBright != null) TxtPkBright.Text = $"{(int)Math.Round(e.NewValue)}%"; }

    private void BtnApplyZone_Click(object sender, RoutedEventArgs e)
    {
        var dev = SelectedRgbDevice;
        if (dev == null) { TxtZoneFeedback.Text = "无 RGB 设备"; return; }
        string mode = RbModeBreath.IsChecked == true ? "breathing"
            : RbModeCycle.IsChecked == true ? "cycle"
            : RbModeWave.IsChecked == true ? "wave"
            : RbModeOff.IsChecked == true ? "off" : "static";
        var prof = new LightingProfile
        {
            DeviceKey = dev.DeviceRgbKey,
            Enabled = mode != "off",
            Mode = mode,
            ColorHex = TxtZoneHex.Text.Trim(),
            Brightness = (int)Math.Round(SliderZoneBright.Value),
            PeriodMs = (int)Math.Round(SliderZonePeriod.Value),
            ZoneIndex = -1,
        };
        ApplyZoneRequested?.Invoke(dev, prof);
    }

    private void BtnReleaseZone_Click(object sender, RoutedEventArgs e)
    {
        var dev = SelectedRgbDevice;
        if (dev != null) ReleaseLightingRequested?.Invoke(dev);
    }

    private void BtnReleasePk_Click(object sender, RoutedEventArgs e)
    {
        var kb = _rgbDevices.FirstOrDefault(LogitechHidppService.IsPerKeyKeyboard);
        if (kb != null) ReleaseLightingRequested?.Invoke(kb);
    }

    private void SelAll_Click(object sender, RoutedEventArgs e) => KbMatrix.SelectAll();
    private void SelClear_Click(object sender, RoutedEventArgs e) => KbMatrix.ClearSelection();
    private void SelWasd_Click(object sender, RoutedEventArgs e) => KbMatrix.SelectGroup(k => k.Code is "W" or "A" or "S" or "D");
    private void SelGKey_Click(object sender, RoutedEventArgs e) => KbMatrix.SelectGroup(k => k.Group == "gkey");
    private void SelNumpad_Click(object sender, RoutedEventArgs e) => KbMatrix.SelectGroup(k => k.Group == "numpad");

    private void PresetPerKey_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string preset)
            KbMatrix.SetAllColors(G913Layout.BuildPresetMap(preset));
    }

    private void BtnPaintSelected_Click(object sender, RoutedEventArgs e) => KbMatrix.PaintSelected(TxtPkHex.Text.Trim());
    private void BtnPaintAll_Click(object sender, RoutedEventArgs e) => KbMatrix.PaintAll(TxtPkHex.Text.Trim());

    private void BtnApplyPerKey_Click(object sender, RoutedEventArgs e)
    {
        var map = new Dictionary<string, string>(KbMatrix.KeyColors, StringComparer.OrdinalIgnoreCase);
        int bright = (int)Math.Round(SliderPkBright.Value);
        bool reactive = ChkReactive.IsChecked == true;
        string rHex = TxtReactiveHex.Text.Trim();
        int fadeMs = int.TryParse(TxtFadeMs.Text.Trim(), out int fm) ? Math.Clamp(fm, 150, 3000) : 500;
        ApplyPerKeyRequested?.Invoke(map, bright, reactive, rHex, fadeMs);
    }
}
