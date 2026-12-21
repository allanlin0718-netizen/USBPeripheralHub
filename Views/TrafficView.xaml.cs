using System.Windows;
using System.Windows.Controls;
using USBPeripheralHub.Controls;
using USBPeripheralHub.Services;

namespace USBPeripheralHub.Views;

public sealed class EntityRowVm
{
    public string Name { get; init; } = "";
    public string ProxyDisplay { get; init; } = "";
    public string DirectDisplay { get; init; } = "";
    public string TotalDisplay { get; init; } = "";
}

public partial class TrafficView : UserControl
{
    private ClashTrafficService? _service;
    private int _histTick;

    public TrafficView()
    {
        InitializeComponent();
        CardProxySpd.Tone = MetricTone.Steel;
        CardDirectSpd.Tone = MetricTone.Sage;
        CardPeriodProxy.Tone = MetricTone.Slate;
        CardPeriodDirect.Tone = MetricTone.Sage;
    }

    public void BindService(ClashTrafficService svc)
    {
        _service = svc;
        RefreshUi(forceHistory: true);
    }

    public void RefreshUi(bool forceHistory = false)
    {
        if (_service == null) return;
        var ov = _service.GetOverview();

        // Mode pill & compact telemetry
        (string badge, string pillRes, string fgRes) = ov.Mode switch
        {
            "clash_tun" => ("TUN", "PillGreen", "PillGreenFg"),
            "clash_sysproxy" => ("系统代理", "PillBlue", "PillBlueFg"),
            "nic_only" => ("物理网卡", "PillAmber", "PillAmberFg"),
            _ => ("未连接", "PillGray", "TextBadge"),
        };
        TxtModeBadge.Text = badge;
        PillMode.Style = (Style)FindResource(pillRes);
        TxtModeBadge.SetResourceReference(TextBlock.ForegroundProperty, fgRes);

        if (ov.Connected)
        {
            string mem = ov.MemoryBytes > 0 ? $" · {TrafficFormat.Bytes(ov.MemoryBytes)}" : "";
            string nic = (!ov.TunEnabled && ov.NicAvailable) ? $" · {ov.NicLabel}" : "";
            TxtEndpointInfo.Text = $"Mihomo {ov.Version}{mem}{nic} · 连接 {ov.ActiveTotal}";
        }
        else if (ov.NicAvailable)
        {
            TxtEndpointInfo.Text = ov.NicLabel;
        }
        else
        {
            TxtEndpointInfo.Text = "";
        }

        // KPI Cards
        CardProxySpd.Update(TrafficFormat.Speed(ov.Speed.ProxyDown), $"上传 {TrafficFormat.Speed(ov.Speed.ProxyUp)}");
        CardDirectSpd.Update(TrafficFormat.Speed(ov.Speed.DirectDown), $"上传 {TrafficFormat.Speed(ov.Speed.DirectUp)}");

        (string pLabel, TrafficTotals pTot) = RbPerSession.IsChecked == true ? ("本次", ov.Session)
            : RbPerWeek.IsChecked == true ? ("近 7 天", ov.Week)
            : RbPerAll.IsChecked == true ? ("累计", ov.AllTime)
            : ("今日", ov.Today);

        CardPeriodProxy.Title = $"{pLabel}代理总量";
        CardPeriodDirect.Title = $"{pLabel}直连总量";
        CardPeriodProxy.Update(TrafficFormat.Bytes(pTot.ProxyTotal), $"↓ {TrafficFormat.Bytes(pTot.ProxyDown)} · ↑ {TrafficFormat.Bytes(pTot.ProxyUp)}");
        CardPeriodDirect.Update(TrafficFormat.Bytes(pTot.DirectTotal), $"↓ {TrafficFormat.Bytes(pTot.DirectDown)} · ↑ {TrafficFormat.Bytes(pTot.DirectUp)}");

        long sum = pTot.ProxyTotal + pTot.DirectTotal;
        double pPct = sum > 0 ? pTot.ProxyTotal * 100.0 / sum : 0;
        double dPct = sum > 0 ? 100.0 - pPct : 0;
        TxtSplitSummary.Text = $"代理 {pPct:F1}%  ·  直连 {dPct:F1}%  ·  总计 {TrafficFormat.Bytes(sum)}";
        SplitBar.SetValues(pTot.ProxyTotal, pTot.DirectTotal);

        // Live Speed Chart
        LiveChart.ShowUpload = RbSpdUp.IsChecked == true;
        LiveChart.SetSamples(_service.GetHistory(5));

        // History Bars & Bottom Tables
        _histTick++;
        if (forceHistory || _histTick % 6 == 0)
        {
            HistChart.SetBars(RbHistDay.IsChecked == true ? _service.GetDailySeries(14) : _service.GetHourlySeries());
            if (RbTabRank.IsChecked == true) RefreshRankTable();
        }

        RbTabConns.Content = $"活跃连接 ({ov.ActiveTotal})";
        if (RbTabConns.IsChecked == true) RefreshConnTable();
    }

    private void RefreshConnTable()
    {
        if (_service == null) return;
        string route = RbConnProxy.IsChecked == true ? "proxy" : (RbConnDirect.IsChecked == true ? "direct" : "all");
        var res = _service.GetActiveConnections(route, TxtConnSearch.Text ?? "", "speed");
        string? selId = (GridConns.SelectedItem as ActiveConnectionItem)?.Id;
        GridConns.ItemsSource = res.Items;
        if (!string.IsNullOrEmpty(selId))
        {
            var match = res.Items.FirstOrDefault(x => x.Id == selId);
            if (match != null) GridConns.SelectedItem = match;
        }
    }

    private void RefreshRankTable()
    {
        if (_service == null) return;
        string kind = RbKindHost.IsChecked == true ? "host"
            : RbKindNode.IsChecked == true ? "node"
            : RbKindGroup.IsChecked == true ? "group" : "process";
        int days = RbRankWeek.IsChecked == true ? 7 : 1;
        var list = _service.GetTopEntities(kind, "all", days, 30);
        GridRank.ItemsSource = list.Select(x => new EntityRowVm
        {
            Name = x.Name,
            ProxyDisplay = TrafficFormat.Bytes(x.ProxyTotal),
            DirectDisplay = TrafficFormat.Bytes(x.DirectTotal),
            TotalDisplay = TrafficFormat.Bytes(x.Total),
        }).ToList();
    }

    private void Period_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) RefreshUi(); }
    private void SpdDir_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) RefreshUi(); }
    private void HistMode_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) RefreshUi(forceHistory: true); }
    private void ConnFilter_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) RefreshConnTable(); }
    private void TxtConnSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (TxtConnSearchHint != null) TxtConnSearchHint.Visibility = string.IsNullOrEmpty(TxtConnSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (IsLoaded) RefreshConnTable();
    }
    private void RankFilter_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) RefreshRankTable(); }

    private void BottomTab_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        bool isConn = RbTabConns.IsChecked == true;
        ConnTools.Visibility = isConn ? Visibility.Visible : Visibility.Collapsed;
        GridConns.Visibility = isConn ? Visibility.Visible : Visibility.Collapsed;
        RankTools.Visibility = isConn ? Visibility.Collapsed : Visibility.Visible;
        GridRank.Visibility = isConn ? Visibility.Collapsed : Visibility.Visible;
        if (isConn) RefreshConnTable(); else RefreshRankTable();
    }

    private void BtnCloseConn_Click(object sender, RoutedEventArgs e)
    {
        if (_service != null && GridConns.SelectedItem is ActiveConnectionItem item && !string.IsNullOrEmpty(item.Id))
        {
            Task.Run(() => _service.CloseConnection(item.Id));
            RefreshConnTable();
        }
    }

    private void BtnResetSession_Click(object sender, RoutedEventArgs e)
    {
        _service?.ResetSession();
        RefreshUi();
    }

    private void BtnSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_service == null) return;
        var dlg = new TrafficSettingsWindow(_service.Config) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true && dlg.ResultConfig != null)
        {
            _service.ReconfigureClient(dlg.ResultConfig);
            RefreshUi(forceHistory: true);
        }
    }
}
