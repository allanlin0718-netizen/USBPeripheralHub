using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using USBPeripheralHub.Controls;
using USBPeripheralHub.Models;
using USBPeripheralHub.Services;

namespace USBPeripheralHub.Views;

public sealed class DeviceRowVm
{
    public DeviceInfo Source { get; }
    public string Category => Source.Category;
    public string Name => Source.Name;
    public string VidPidText => Source.VidPidText;
    public string Connection => Source.Connection;
    public string ProtocolOrNote => Source.ProtocolOrNote;
    public Visibility HasBatteryVisibility => Source.BatteryPercent.HasValue ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NoBatteryVisibility => Source.BatteryPercent.HasValue ? Visibility.Collapsed : Visibility.Visible;
    public double BatteryBarWidth => Math.Clamp(Source.BatteryPercent ?? 0, 0, 100) / 100.0 * 126.0;
    public string BatteryLabel => Source.BatteryPercent.HasValue
        ? $"{Source.BatteryPercent}% · {(string.IsNullOrEmpty(Source.BatteryStatus) ? "电池供电" : Source.BatteryStatus)}"
        : "";
    public string NoBatteryText => string.IsNullOrWhiteSpace(Source.BatteryStatus) ? "--" : Source.BatteryStatus;
    public Brush BatteryBrush
    {
        get
        {
            int p = Source.BatteryPercent ?? 0;
            var col = p >= 50 ? StudioPalette.DirectAccent() : (p >= 20 ? StudioPalette.WarnAccent() : StudioPalette.DangerAccent());
            return new SolidColorBrush(col);
        }
    }
    public Brush BatteryTextBrush => BatteryBrush;

    public DeviceRowVm(DeviceInfo d) => Source = d;
}

public partial class DevicesView : UserControl
{
    private List<DeviceInfo> _allDevices = new();
    public event Action<bool>? RefreshRequested;

    public DevicesView()
    {
        InitializeComponent();
        CardTotal.Tone = MetricTone.Steel;
        CardBatCount.Tone = MetricTone.Sage;
        CardPrimaryBat.Tone = MetricTone.Steel;
        CardMacroState.Tone = MetricTone.Slate;
        ThemeService.ThemeChanged += _ => { if (IsLoaded) RebuildTable(); };
    }

    public bool IncludeVirtual => ChkVirtual.IsChecked == true;

    public void UpdateDevices(List<DeviceInfo> devices, double elapsedMs, string reason)
    {
        _allDevices = devices;
        TxtSubStatus.Text = $"{DateTime.Now:HH:mm:ss} · {devices.Count} 台";

        var batDevs = devices.Where(d => d.BatteryPercent.HasValue).ToList();
        CardTotal.Update(devices.Count.ToString(), $"无线 {batDevs.Count} · 有线/HID {devices.Count - batDevs.Count}");
        CardBatCount.Update(batDevs.Count.ToString(), batDevs.Count > 0 ? "在线" : "休眠中");

        if (batDevs.Count > 0)
        {
            var first = batDevs[0];
            CardPrimaryBat.Update($"{first.BatteryPercent}%", StudioPalette.ShortenDeviceName(first.Name, first.Category));
        }
        else
        {
            CardPrimaryBat.Update("-", "无无线设备");
        }

        RebuildTable();
    }

    public void UpdateMacroSummary(bool globalEnabled, int totalMacros, int enabledMacros)
    {
        CardMacroState.Update(globalEnabled ? "运行中" : "已暂停", $"共 {totalMacros} 条 · 启用 {enabledMacros} 条");
    }

    private void RebuildTable()
    {
        string cat = RbMouse.IsChecked == true ? "鼠标" : (RbKeyboard.IsChecked == true ? "键盘" : (RbHid.IsChecked == true ? "HID" : "全部"));
        string q = (TxtSearch.Text ?? "").Trim().ToLowerInvariant();

        var filtered = _allDevices.Where(d =>
        {
            if (cat != "全部" && d.Category != cat) return false;
            if (!string.IsNullOrEmpty(q))
            {
                string hay = $"{d.Name} {d.Manufacturer} {d.VidPidText} {d.Protocol} {d.Note}".ToLowerInvariant();
                if (!hay.Contains(q)) return false;
            }
            return true;
        }).Select(d => new DeviceRowVm(d)).ToList();

        GridDevices.ItemsSource = filtered;
        if (filtered.Count > 0 && GridDevices.SelectedItem == null)
            GridDevices.SelectedIndex = 0;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) RebuildTable(); }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtSearchHint.Visibility = string.IsNullOrEmpty(TxtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        RebuildTable();
    }

    private void ChkVirtual_Changed(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(IncludeVirtual);
    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(IncludeVirtual);
}
