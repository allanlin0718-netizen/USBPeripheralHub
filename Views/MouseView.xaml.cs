using System.Windows;
using System.Windows.Controls;
using USBPeripheralHub.Models;

namespace USBPeripheralHub.Views;

public sealed class MouseTargetEntry
{
    public string DisplayName { get; init; } = "";
    public CompXDeviceState? CompX { get; init; }
    public LogitechDeviceState? Logitech { get; init; }
    public override string ToString() => DisplayName;
}

public partial class MouseView : UserControl
{
    private List<MouseTargetEntry> _entries = new();
    private List<int> _dpiPresets = new() { 400, 800, 1200, 1600, 2400, 3200 };
    private bool _updating;

    public event Action<MouseTargetEntry, int>? ApplyDpiRequested;
    public event Action<MouseTargetEntry, int>? ApplyRateRequested;

    public MouseView()
    {
        InitializeComponent();
        RebuildDpiPresetButtons(1200);
    }

    public MouseTargetEntry? SelectedMouse => CmbMouse.SelectedItem as MouseTargetEntry;

    public void UpdateMice(List<CompXDeviceState> compx, List<LogitechDeviceState> logi, List<int> dpiPresets)
    {
        _dpiPresets = dpiPresets.Count > 0 ? dpiPresets : new() { 400, 800, 1200, 1600, 2400, 3200 };
        var list = new List<MouseTargetEntry>();
        foreach (var c in compx)
            list.Add(new MouseTargetEntry { DisplayName = $"{c.Name} ({c.ProtocolVariant})", CompX = c });
        foreach (var l in logi.Where(s => s.Dpi != null || s.DeviceType == "mouse"))
            list.Add(new MouseTargetEntry { DisplayName = $"{l.Name} ({l.ProtocolVersion})", Logitech = l });

        _entries = list;
        int prevIdx = CmbMouse.SelectedIndex;
        _updating = true;
        CmbMouse.ItemsSource = _entries;
        if (_entries.Count > 0)
            CmbMouse.SelectedIndex = (prevIdx >= 0 && prevIdx < _entries.Count) ? prevIdx : 0;
        _updating = false;
        RefreshSelectedUi();
    }

    public void SetFeedback(string dpiMsg, bool isRate = false)
    {
        if (isRate) TxtRateFeedback.Text = dpiMsg;
        else TxtDpiFeedback.Text = dpiMsg;
    }

    private void RefreshSelectedUi()
    {
        var cur = SelectedMouse;
        if (cur == null)
        {
            TxtMouseName.Text = "无鼠标";
            TxtProto.Text = "未连接";
            TxtMouseMeta.Text = "";
            TxtMouseBat.Text = "-";
            BatFill.Width = 0;
            BtnApplyDpi.IsEnabled = false;
            RebuildRateButtons(new List<int> { 125, 250, 500, 1000 }, null);
            return;
        }

        BtnApplyDpi.IsEnabled = true;
        _updating = true;
        if (cur.CompX != null)
        {
            var c = cur.CompX;
            TxtMouseName.Text = c.Name;
            TxtProto.Text = c.ProtocolVariant;
            string mv = c.BatteryVoltageMv.HasValue ? $" · {c.BatteryVoltageMv} mV" : "";
            TxtMouseMeta.Text = $"{c.ConnectionType}{mv} · 档位 {c.ActiveDpiStage + 1}/{c.DpiStageCount}";
            int pct = c.BatteryPercent ?? 0;
            TxtMouseBat.Text = c.BatteryPercent.HasValue ? $"{pct}% ({c.BatteryStatus})" : "-";
            BatFill.Width = Math.Clamp(pct, 0, 100) / 100.0 * 176.0;

            int dpi = c.Dpi?.CurrentDpi ?? 1200;
            SliderDpi.Minimum = c.Dpi?.MinDpi ?? 100;
            SliderDpi.Maximum = c.Dpi?.MaxDpi ?? 12800;
            SliderDpi.Value = dpi;
            TxtDpiBig.Text = dpi.ToString();
            TxtRateBig.Text = c.ReportRateHz.HasValue ? $"{c.ReportRateHz} Hz" : "-";
            RebuildDpiPresetButtons(dpi);
            RebuildRateButtons(c.SupportedReportRates, c.ReportRateHz);
        }
        else if (cur.Logitech != null)
        {
            var l = cur.Logitech;
            TxtMouseName.Text = l.Name;
            TxtProto.Text = l.ProtocolVersion;
            TxtMouseMeta.Text = l.ConnectionType;
            int pct = l.BatteryPercent ?? 0;
            TxtMouseBat.Text = l.BatteryPercent.HasValue ? $"{pct}% ({l.BatteryStatus})" : "-";
            BatFill.Width = Math.Clamp(pct, 0, 100) / 100.0 * 176.0;

            int dpi = l.Dpi?.CurrentDpi ?? 800;
            SliderDpi.Minimum = l.Dpi?.MinDpi ?? 100;
            SliderDpi.Maximum = l.Dpi?.MaxDpi ?? 25600;
            SliderDpi.Value = dpi;
            TxtDpiBig.Text = dpi.ToString();
            TxtRateBig.Text = l.ReportRateHz.HasValue ? $"{l.ReportRateHz} Hz" : "-";
            RebuildDpiPresetButtons(dpi);
            RebuildRateButtons(l.SupportedReportRates.Count > 0 ? l.SupportedReportRates : new() { 125, 250, 500, 1000 }, l.ReportRateHz);
        }
        _updating = false;
    }

    private void RebuildDpiPresetButtons(int activeDpi)
    {
        DpiPresetPanel.Children.Clear();
        foreach (int p in _dpiPresets)
        {
            var btn = new Button
            {
                Content = p.ToString(),
                Style = (Style)FindResource("PresetButton"),
                Tag = p == activeDpi ? "Selected" : null,
                Margin = new Thickness(2),
            };
            int captured = p;
            btn.Click += (s, e) =>
            {
                SliderDpi.Value = captured;
                TxtDpiBig.Text = captured.ToString();
                if (SelectedMouse != null) ApplyDpiRequested?.Invoke(SelectedMouse, captured);
            };
            DpiPresetPanel.Children.Add(btn);
        }
    }

    private void RebuildRateButtons(List<int> rates, int? activeHz)
    {
        RatePresetPanel.Children.Clear();
        foreach (int hz in rates)
        {
            var btn = new Button
            {
                Content = hz >= 1000 ? $"{hz / 1000}K" : $"{hz}",
                Style = (Style)FindResource("PresetButton"),
                Tag = activeHz.HasValue && activeHz.Value == hz ? "Selected" : null,
                Margin = new Thickness(2),
                MinWidth = 48,
            };
            int captured = hz;
            btn.Click += (s, e) =>
            {
                if (SelectedMouse != null) ApplyRateRequested?.Invoke(SelectedMouse, captured);
            };
            RatePresetPanel.Children.Add(btn);
        }
    }

    private void CmbMouse_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating) RefreshSelectedUi();
    }

    private void SliderDpi_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtDpiBig != null) TxtDpiBig.Text = ((int)Math.Round(e.NewValue)).ToString();
    }

    private void BtnApplyDpi_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedMouse != null)
            ApplyDpiRequested?.Invoke(SelectedMouse, (int)Math.Round(SliderDpi.Value));
    }

    private void BtnResetRadar_Click(object sender, RoutedEventArgs e) => RadarPad.ResetPeak();
    public void Shutdown() => RadarPad.StopSampler();
}
