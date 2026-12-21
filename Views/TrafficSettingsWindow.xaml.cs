using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using USBPeripheralHub.Services;

namespace USBPeripheralHub.Views;

public partial class TrafficSettingsWindow : Window
{
    public TrafficConfig? ResultConfig { get; private set; }

    public TrafficSettingsWindow(TrafficConfig current)
    {
        InitializeComponent();
        SourceInitialized += (s, e) => ThemeService.ApplyWindowDwmTheme(this, ThemeService.IsLightTheme);
        TxtUrl.Text = current.Url;
        TxtPipe.Text = current.Pipe;
        TxtSecret.Text = current.Secret;
        CmbMode.SelectedIndex = current.Mode switch { "pipe" => 1, "http" => 2, _ => 0 };
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        ResultConfig = new TrafficConfig
        {
            Mode = (CmbMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto",
            Url = TxtUrl.Text.Trim(),
            Pipe = TxtPipe.Text.Trim(),
            Secret = TxtSecret.Text.Trim(),
        };
        DialogResult = true;
    }
}
