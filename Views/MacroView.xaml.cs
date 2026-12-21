using System.Windows;
using System.Windows.Controls;
using USBPeripheralHub.Controls;
using USBPeripheralHub.Models;

namespace USBPeripheralHub.Views;

public partial class MacroView : UserControl
{
    private List<MacroItem> _macros = new();
    private MacroItem? _current;
    private bool _globalEnabled;
    private bool _recording;
    private bool _loadingItem;

    public event Action<bool>? GlobalEnabledToggled;
    public event Action<List<MacroItem>>? MacrosSaved;
    public event Action<bool>? RecordingToggled;
    public event Action? CaptureTriggerRequested;

    public MacroView() => InitializeComponent();

    public void LoadMacros(List<MacroItem> macros, bool globalEnabled)
    {
        _macros = macros;
        _globalEnabled = globalEnabled;
        UpdateGlobalBanner();
        RefreshMacroList(0);
    }

    public void UpdateGlobalState(bool enabled)
    {
        _globalEnabled = enabled;
        UpdateGlobalBanner();
    }

    public void OnTriggerCaptured(string keyName)
    {
        TxtTriggerKey.Text = keyName;
        BtnCaptureTrigger.Content = "捕获";
    }

    public void OnRecordedStep(MacroStep step)
    {
        if (_current == null) return;
        _current.Steps.Add(step);
        RefreshStepsGrid();
    }

    private void UpdateGlobalBanner()
    {
        if (_globalEnabled)
        {
            TxtEngineState.Text = "运行中";
            PillEngine.Style = (Style)FindResource("PillGreen");
            TxtEngineState.SetResourceReference(TextBlock.ForegroundProperty, "PillGreenFg");
            BtnToggleGlobal.Content = "暂停宏引擎";
            BtnToggleGlobal.Style = (Style)FindResource("DangerButton");
        }
        else
        {
            TxtEngineState.Text = "已暂停";
            PillEngine.Style = (Style)FindResource("PillGray");
            TxtEngineState.SetResourceReference(TextBlock.ForegroundProperty, "TextBadge");
            BtnToggleGlobal.Content = "启用宏引擎";
            BtnToggleGlobal.Style = (Style)FindResource("SuccessButton");
        }
    }

    private void RefreshMacroList(int selectIdx)
    {
        _loadingItem = true;
        ListMacros.ItemsSource = null;
        ListMacros.ItemsSource = _macros.Select(m => $"{(m.Enabled ? "●" : "○")}  {m.Name}  [{m.TriggerKey}]").ToList();
        if (_macros.Count > 0)
            ListMacros.SelectedIndex = Math.Clamp(selectIdx, 0, _macros.Count - 1);
        _loadingItem = false;
        BindSelectedMacro();
    }

    private void BindSelectedMacro()
    {
        int idx = ListMacros.SelectedIndex;
        _current = (idx >= 0 && idx < _macros.Count) ? _macros[idx] : null;
        if (_current == null)
        {
            TxtMacroName.Text = "";
            TxtTriggerKey.Text = "";
            GridSteps.ItemsSource = null;
            return;
        }
        TxtMacroName.Text = _current.Name;
        ChkMacroEnabled.IsChecked = _current.Enabled;
        TxtTriggerKey.Text = _current.TriggerKey;
        TxtRepeatMs.Text = _current.RepeatIntervalMs.ToString();
        ChkSuppress.IsChecked = _current.SuppressTrigger;
        CmbMode.SelectedIndex = _current.Mode switch { "hold" => 1, "toggle" => 2, _ => 0 };
        RefreshStepsGrid();
    }

    private void RefreshStepsGrid()
    {
        GridSteps.ItemsSource = null;
        if (_current != null) GridSteps.ItemsSource = _current.Steps.ToList();
    }

    private void CommitEditorToCurrent()
    {
        if (_current == null) return;
        _current.Name = string.IsNullOrWhiteSpace(TxtMacroName.Text) ? "未命名宏" : TxtMacroName.Text.Trim();
        _current.Enabled = ChkMacroEnabled.IsChecked == true;
        _current.TriggerKey = TxtTriggerKey.Text.Trim().ToUpperInvariant();
        _current.SuppressTrigger = ChkSuppress.IsChecked == true;
        _current.RepeatIntervalMs = int.TryParse(TxtRepeatMs.Text, out int ms) ? Math.Clamp(ms, 15, 10000) : 45;
        _current.Mode = (CmbMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "once";
    }

    private void ListMacros_SelectionChanged(object sender, SelectionChangedEventArgs e)
    { if (!_loadingItem) BindSelectedMacro(); }

    private void BtnToggleGlobal_Click(object sender, RoutedEventArgs e)
    {
        _globalEnabled = !_globalEnabled;
        UpdateGlobalBanner();
        GlobalEnabledToggled?.Invoke(_globalEnabled);
    }

    private void BtnNewMacro_Click(object sender, RoutedEventArgs e)
    {
        var item = new MacroItem { Name = $"宏规则 {_macros.Count + 1}", TriggerKey = "MOUSE_X1", Enabled = false };
        _macros.Add(item);
        RefreshMacroList(_macros.Count - 1);
        MacrosSaved?.Invoke(_macros);
    }

    private void BtnDeleteMacro_Click(object sender, RoutedEventArgs e)
    {
        int idx = ListMacros.SelectedIndex;
        if (idx < 0 || idx >= _macros.Count) return;
        _macros.RemoveAt(idx);
        RefreshMacroList(Math.Max(0, idx - 1));
        MacrosSaved?.Invoke(_macros);
    }

    private void BtnSaveMacro_Click(object sender, RoutedEventArgs e)
    {
        CommitEditorToCurrent();
        RefreshMacroList(ListMacros.SelectedIndex);
        MacrosSaved?.Invoke(_macros);
    }

    private void BtnCaptureTrigger_Click(object sender, RoutedEventArgs e)
    {
        BtnCaptureTrigger.Content = "请按键…";
        CaptureTriggerRequested?.Invoke();
    }

    private void BtnRecord_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        _recording = !_recording;
        BtnRecord.Content = _recording ? "■ 停止录制" : "● 开始录制";
        RecordingToggled?.Invoke(_recording);
    }

    private void BtnAddStep_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        string act = (CmbStepAction.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "key_tap";
        int delay = int.TryParse(TxtStepDelay.Text, out int d) ? Math.Max(0, d) : 0;
        _current.Steps.Add(new MacroStep
        {
            Action = act,
            Key = act == "delay" ? "" : TxtStepKey.Text.Trim().ToUpperInvariant(),
            DelayMs = act == "delay" ? Math.Max(10, delay) : delay,
        });
        RefreshStepsGrid();
    }

    private void BtnDelStep_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        int idx = GridSteps.SelectedIndex;
        if (idx >= 0 && idx < _current.Steps.Count)
        {
            _current.Steps.RemoveAt(idx);
            RefreshStepsGrid();
        }
    }

    private void BtnClearSteps_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        _current.Steps.Clear();
        RefreshStepsGrid();
    }
}
