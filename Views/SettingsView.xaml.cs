using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using USBPeripheralHub.Models;
using USBPeripheralHub.Services;

namespace USBPeripheralHub.Views;

public partial class SettingsView : UserControl
{
    private AppSettings _settings = new();
    public event Action<AppSettings>? SettingsSaved;

    public SettingsView()
    {
        InitializeComponent();
        TxtDataPath.Text = ConfigStorage.ConfigDir;
    }

    public void LoadSettings(AppSettings s)
    {
        _settings = s;
        ChkAutoRestore.IsChecked = s.AutoRestoreLighting;
        ChkMinTray.IsChecked = s.MinimizeToTray;
        TxtDpiPresets.Text = string.Join(", ", s.DpiPresets);

        SelectComboByTag(CmbIdleSleep, ((int)Math.Round(s.KeyboardIdleSleepSec)).ToString(), 1);
        SelectComboByTag(CmbPollInterval, s.PollIntervalSec.ToString(), 2);
    }

    private static void SelectComboByTag(ComboBox cmb, string tag, int fallbackIdx)
    {
        for (int i = 0; i < cmb.Items.Count; i++)
            if (cmb.Items[i] is ComboBoxItem item && string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            { cmb.SelectedIndex = i; return; }
        cmb.SelectedIndex = fallbackIdx;
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoRestoreLighting = ChkAutoRestore.IsChecked == true;
        _settings.MinimizeToTray = ChkMinTray.IsChecked == true;
        if (CmbIdleSleep.SelectedItem is ComboBoxItem sleepItem && double.TryParse(sleepItem.Tag?.ToString(), out double sec))
            _settings.KeyboardIdleSleepSec = sec;
        if (CmbPollInterval.SelectedItem is ComboBoxItem pollItem && int.TryParse(pollItem.Tag?.ToString(), out int pSec))
            _settings.PollIntervalSec = pSec;

        var parsed = TxtDpiPresets.Text.Split(new[] { ',', ' ', '，' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => int.TryParse(x, out int v) ? v : -1)
            .Where(v => v is >= 100 and <= 25600)
            .Distinct()
            .OrderBy(v => v)
            .ToList();
        if (parsed.Count > 0) _settings.DpiPresets = parsed;

        ConfigStorage.SaveSettings(_settings);
        SettingsSaved?.Invoke(_settings);
        TxtSettingsFeedback.Text = $"已保存 · {DateTime.Now:HH:mm:ss}";
    }

    private void BtnOpenDir_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start("explorer.exe", ConfigStorage.ConfigDir); } catch { }
    }
}
