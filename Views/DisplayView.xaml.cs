using System.Windows;
using System.Windows.Controls;
using USBPeripheralHub.Controls;
using USBPeripheralHub.Models;

namespace USBPeripheralHub.Views;

public partial class DisplayView : UserControl
{
    private List<MonitorInfo> _monitors = new();
    private bool _updating;

    public event Action? RescanRequested;
    public event Action<MonitorInfo, int>? SetBrightnessRequested;
    public event Action<MonitorInfo, int>? SetContrastRequested;
    public event Action<int>? SetAllBrightnessRequested;

    public DisplayView() => InitializeComponent();

    public void UpdateMonitors(List<MonitorInfo> monitors)
    {
        _monitors = monitors;
        _updating = true;
        var ctrl = monitors.Where(m => m.Brightness.HasValue).ToList();
        if (ctrl.Count > 0)
        {
            int avg = (int)Math.Round(ctrl.Average(m => m.Brightness!.Value));
            SliderMaster.Value = avg;
            TxtMasterVal.Text = $"{avg}%";
        }
        _updating = false;

        MonitorsListPanel.Children.Clear();
        if (monitors.Count == 0)
        {
            var emptyTb = new TextBlock { Text = "无显示器" };
            emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            MonitorsListPanel.Children.Add(new Border
            {
                Style = (Style)FindResource("StudioCard"),
                Child = emptyTb
            });
            return;
        }

        foreach (var mon in monitors)
            MonitorsListPanel.Children.Add(BuildMonitorCard(mon));
    }

    public void SetFeedback(string msg) => TxtDisplayFeedback.Text = msg;

    private Border BuildMonitorCard(MonitorInfo mon)
    {
        var card = new Border { Style = (Style)FindResource("StudioCard"), Margin = new Thickness(0, 0, 0, 12) };
        var root = new StackPanel();

        // Top info row
        var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftInfo = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        var nameTb = new TextBlock { Text = mon.Name, FontSize = 14.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        titleRow.Children.Add(nameTb);
        if (mon.IsPrimary)
        {
            var pTxt = new TextBlock { Text = "主显示器", FontSize = 10.5, FontWeight = FontWeights.Medium };
            pTxt.SetResourceReference(TextBlock.ForegroundProperty, "PillBlueFg");
            titleRow.Children.Add(new Border { Style = (Style)FindResource("PillBlue"), Margin = new Thickness(8, 0, 0, 0), Child = pTxt });
        }
        var cTxt = new TextBlock { Text = mon.Connection, FontSize = 10.5, FontWeight = FontWeights.Medium };
        cTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextBadge");
        titleRow.Children.Add(new Border { Style = (Style)FindResource("PillGray"), Margin = new Thickness(6, 0, 0, 0), Child = cTxt });
        leftInfo.Children.Add(titleRow);
        leftInfo.Children.Add(new TextBlock
        {
            Text = $"{mon.ResolutionText}  ·  {mon.GdiName}  ·  {mon.Note}",
            Style = (Style)FindResource("MutedText"), Margin = new Thickness(0, 4, 0, 0)
        });

        var bValLbl = new TextBlock
        {
            Text = mon.Brightness.HasValue ? $"{mon.Brightness}%" : "不可调",
            FontSize = 20, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        bValLbl.SetResourceReference(TextBlock.ForegroundProperty, mon.Brightness.HasValue ? "AccentWarn" : "TextMuted");
        Grid.SetColumn(bValLbl, 1);
        head.Children.Add(leftInfo);
        head.Children.Add(bValLbl);
        root.Children.Add(head);

        // Brightness slider
        var bRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        bRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
        bRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var bTitle = new TextBlock { Text = "背光亮度", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        bTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");
        bRow.Children.Add(bTitle);

        var bSlider = new Slider
        {
            Minimum = 0, Maximum = 100, Value = mon.Brightness ?? 50,
            IsEnabled = mon.Brightness.HasValue, Style = (Style)FindResource("WarmSlider")
        };
        bSlider.ValueChanged += (s, e) => { bValLbl.Text = $"{(int)Math.Round(e.NewValue)}%"; };
        bSlider.PreviewMouseLeftButtonUp += (s, e) => SetBrightnessRequested?.Invoke(mon, (int)Math.Round(bSlider.Value));
        Grid.SetColumn(bSlider, 1);
        bRow.Children.Add(bSlider);
        root.Children.Add(bRow);

        // Contrast slider (if supported)
        if (mon.Contrast.HasValue)
        {
            var cRow = new Grid();
            cRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
            cRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            var cTitle = new TextBlock { Text = "对比度", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            cTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");
            cRow.Children.Add(cTitle);

            var cVal = new TextBlock
            {
                Text = $"{mon.Contrast}%", FontSize = 12, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
            cVal.SetResourceReference(TextBlock.ForegroundProperty, "TextSubMetric");
            var cSlider = new Slider { Minimum = 0, Maximum = 100, Value = mon.Contrast.Value, Style = (Style)FindResource("SilverSlider") };
            cSlider.ValueChanged += (s, e) => cVal.Text = $"{(int)Math.Round(e.NewValue)}%";
            cSlider.PreviewMouseLeftButtonUp += (s, e) => SetContrastRequested?.Invoke(mon, (int)Math.Round(cSlider.Value));
            Grid.SetColumn(cSlider, 1);
            Grid.SetColumn(cVal, 2);
            cRow.Children.Add(cSlider);
            cRow.Children.Add(cVal);
            root.Children.Add(cRow);
        }

        card.Child = root;
        return card;
    }

    private void SliderMaster_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtMasterVal != null) TxtMasterVal.Text = $"{(int)Math.Round(e.NewValue)}%";
    }

    private void SliderMaster_Up(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (!_updating) SetAllBrightnessRequested?.Invoke((int)Math.Round(SliderMaster.Value));
    }

    private void PresetMaster_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int pct))
        {
            SliderMaster.Value = pct;
            SetAllBrightnessRequested?.Invoke(pct);
        }
    }

    private void BtnRescan_Click(object sender, RoutedEventArgs e) => RescanRequested?.Invoke();
}
