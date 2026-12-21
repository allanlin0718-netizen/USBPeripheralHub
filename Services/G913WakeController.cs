using System.Diagnostics;
using USBPeripheralHub.Models;

namespace USBPeripheralHub.Services;

/// <summary>
/// Orchestrates Logitech G913 full-size fast wake, 30s auto-sleep blackout, wired 25s keep-off,
/// display-wake guard, unified wired/wireless profile sync, and power-friendly reactive RGB.
/// </summary>
public sealed class G913WakeController : IDisposable
{
    private readonly DeviceScannerService _scanner;
    private readonly AppSettings _settings;
    private readonly Dictionary<string, LightingProfile> _profiles;

    private readonly object _wakeLock = new();
    private readonly object _dedupLock = new();
    private readonly Dictionary<(int Pid, int DevIdx), LogitechDeviceState> _cachedLogi = new();
    private readonly HashSet<(int Pid, int DevIdx)> _wakeInProgress = new();
    private readonly HashSet<(int Pid, int DevIdx)> _sleepInProgress = new();
    private readonly HashSet<(int Pid, int DevIdx)> _idleLightsOff = new();
    private readonly HashSet<string> _restoredRgbKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(int Pid, int DevIdx), double> _lastFullRestore = new();
    private readonly Dictionary<(int Pid, int DevIdx), double> _lastWakeFail = new();
    private readonly Dictionary<string, double> _keyDedup = new(StringComparer.OrdinalIgnoreCase);

    private List<LogitechDeviceState> _liveLogi = new();
    private double _lastKeyActivityMono = MonoSec();
    private double _lastDisplayWakeMono;
    private bool _displayIsOff;
    private int _reactiveBrightness = 50;

    private readonly CancellationTokenSource _watchdogCts = new();
    private readonly Thread _watchdogThread;

    public LogitechReceiverWakeListener WakeListener { get; }
    public ReactiveKeyRgbEngine ReactiveRgb { get; }

    public event Action<Dictionary<string, string>>? UiReactiveDelta;
    public event Action<LogitechDeviceState>? DeviceQuickWoke;
    public event Action? RequestRescan;

    private static double MonoSec() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public G913WakeController(DeviceScannerService scanner, AppSettings settings, Dictionary<string, LightingProfile> profiles)
    {
        _scanner = scanner;
        _settings = settings;
        _profiles = profiles;

        ReactiveRgb = new ReactiveKeyRgbEngine(OnReactiveFrameDelta);
        WakeListener = new LogitechReceiverWakeListener(
            _scanner.Logitech,
            (pid, slot) => TriggerFastWake(pid, slot, fromHardwareEvent: true),
            OnFastDeviceSlept);

        // Unify G913 wired (0xC33E) & wireless (0xC541) profiles on startup
        if (_profiles.TryGetValue(G913Layout.PerKeyProfileKey, out var tpl))
        {
            SyncUnifiedG913Profiles(tpl);
            ConfigureReactiveFromProfile(tpl);
        }

        _watchdogThread = new Thread(WatchdogLoop) { IsBackground = true, Name = "KbIdleSleepWatchdog" };
        _watchdogThread.Start();
    }

    public bool HasIdleLightsOff { get { lock (_wakeLock) return _idleLightsOff.Count > 0; } }
    public double SecondsSinceKeyActivity => MonoSec() - _lastKeyActivityMono;

    public static bool IsG913ProfileKey(string key) =>
        key == G913Layout.PerKeyProfileKey || key.StartsWith("046D:C541:", StringComparison.OrdinalIgnoreCase) || key.StartsWith("046D:C33E:", StringComparison.OrdinalIgnoreCase);

    public void SyncUnifiedG913Profiles(LightingProfile source)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            G913Layout.PerKeyProfileKey, "046D:C541:1", "046D:C33E:255"
        };
        foreach (var k in _profiles.Keys.ToList())
            if (IsG913ProfileKey(k)) keys.Add(k);
        foreach (var k in keys)
            _profiles[k] = source.Clone(k);
        ConfigStorage.SaveLightingProfiles(_profiles);
    }

    public void ConfigureReactiveFromProfile(LightingProfile prof)
    {
        _reactiveBrightness = Math.Clamp(prof.Brightness, 1, 100);
        bool enableReactive = prof.Enabled && prof.Mode == "per_key" && prof.ReactiveEnabled && prof.PerKeyColors.Count > 0;
        ReactiveRgb.Configure(enableReactive, prof.PerKeyColors, prof.ReactiveColorHex, prof.ReactiveFadeMs, wirelessPowerSave: true);
    }

    public (string Key, LightingProfile? Profile) GetSavedProfile(LogitechDeviceState st)
    {
        string key = st.DeviceRgbKey;
        if (LogitechHidppService.G913Pids.Contains(st.Pid) || st.Rgb?.SupportsPerKey == true)
            if (_profiles.TryGetValue(G913Layout.PerKeyProfileKey, out var tpl))
                return (key, tpl);
        _profiles.TryGetValue(key, out var prof);
        return (key, prof);
    }

    public void OnScanCompleted(List<LogitechDeviceState> logiStates)
    {
        _liveLogi = logiStates.ToList();
        var present = new HashSet<(int, int)>(logiStates.Select(s => (s.Pid, s.DeviceIndex)));

        lock (_wakeLock)
        {
            foreach (var st in logiStates)
            {
                var dk = (st.Pid, st.DeviceIndex);
                if (!st.IsSleeping && st.Features.Count > 0)
                    _cachedLogi[dk] = st;
                else if (st.IsSleeping && _cachedLogi.TryGetValue(dk, out var c))
                    c.IsSleeping = true;
            }
            foreach (var dk in _cachedLogi.Keys.ToList())
            {
                if (!LogitechHidppService.IsReceiverPid(dk.Pid) && !present.Contains(dk))
                {
                    _cachedLogi.Remove(dk);
                    _idleLightsOff.Remove(dk);
                }
            }
        }

        WakeListener.UpdateReceivers(logiStates);

        if (_settings.AutoRestoreLighting)
            MaybeAutoRestoreLighting(logiStates);
    }

    private void MaybeAutoRestoreLighting(List<LogitechDeviceState> states)
    {
        double now = MonoSec();
        foreach (var st in states)
        {
            if (st.IsSleeping || st.Rgb == null) continue;
            var dk = (st.Pid, st.DeviceIndex);
            string rgbKey = st.DeviceRgbKey;
            lock (_wakeLock)
            {
                if (_idleLightsOff.Contains(dk) || (now - _lastFullRestore.GetValueOrDefault(dk, 0.0)) < 2.0)
                {
                    _restoredRgbKeys.Add(rgbKey);
                    continue;
                }
                if (_restoredRgbKeys.Contains(rgbKey)) continue;
            }
            var (_, prof) = GetSavedProfile(st);
            if (prof == null || !prof.Enabled) continue;

            _restoredRgbKeys.Add(rgbKey);
            ConfigureReactiveFromProfile(prof);
            Task.Run(() => ApplyProfileToDevice(st, prof, null));
        }
    }

    public void OnUserAppliedLighting(LogitechDeviceState? state, LightingProfile prof)
    {
        _lastKeyActivityMono = MonoSec();
        lock (_wakeLock)
        {
            if (state != null) _idleLightsOff.Remove((state.Pid, state.DeviceIndex));
            else _idleLightsOff.Clear();
        }
        ReactiveRgb.ResetSentCache();
        ConfigureReactiveFromProfile(prof);
        if (state == null || LogitechHidppService.G913Pids.Contains(state.Pid) || LogitechHidppService.IsPerKeyKeyboard(state))
            SyncUnifiedG913Profiles(prof);
        else
        {
            _profiles[state.DeviceRgbKey] = prof.Clone(state.DeviceRgbKey);
            ConfigStorage.SaveLightingProfiles(_profiles);
        }
    }

    public void OnUserReleasedLighting(LogitechDeviceState state)
    {
        _lastKeyActivityMono = MonoSec();
        lock (_wakeLock) _idleLightsOff.Remove((state.Pid, state.DeviceIndex));
        if (_profiles.TryGetValue(state.DeviceRgbKey, out var prof))
        {
            prof.Enabled = false;
            if (LogitechHidppService.G913Pids.Contains(state.Pid) || LogitechHidppService.IsPerKeyKeyboard(state))
                SyncUnifiedG913Profiles(prof);
            else
                ConfigStorage.SaveLightingProfiles(_profiles);
        }
        ReactiveRgb.Configure(false, new Dictionary<string, string>());
    }

    public void OnPowerEvent(PowerEventKind kind)
    {
        if (kind == PowerEventKind.DisplayOff) _displayIsOff = true;
        else if (kind == PowerEventKind.DisplayOn)
        {
            bool wasOff = _displayIsOff;
            _displayIsOff = false;
            if (wasOff) OnDisplayWokeGuard();
        }
        else if (kind == PowerEventKind.SystemResume)
        {
            _displayIsOff = false;
            OnDisplayWokeGuard();
        }
    }

    public void OnKeyDown(string keyCode)
    {
        string upper = (keyCode ?? "").ToUpperInvariant();
        double now = MonoSec();
        lock (_dedupLock)
        {
            string dk = string.IsNullOrEmpty(upper) ? "__ANY__" : upper;
            if ((now - _keyDedup.GetValueOrDefault(dk, 0.0)) < 0.018) return;
            _keyDedup[dk] = now;
        }
        TriggerWakeIfNeeded(upper);
        if (!string.IsNullOrEmpty(upper)) ReactiveRgb.TriggerKey(upper);
    }

    private void TriggerWakeIfNeeded(string keyCode)
    {
        double now = MonoSec();
        double idleGap = now - _lastKeyActivityMono;
        _lastKeyActivityMono = now;
        if (!_settings.AutoRestoreLighting) return;

        Dictionary<string, string>? extra = null;
        if (!string.IsNullOrEmpty(keyCode) && ReactiveRgb.Enabled)
            extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [keyCode] = ReactiveRgb.ReactiveColor };

        var client = _scanner.Logitech;
        var activeWired = _liveLogi.Where(s => !s.IsSleeping && !LogitechHidppService.IsReceiverPid(s.Pid) && LogitechHidppService.IsPerKeyKeyboard(s)).ToList();
        if (activeWired.Count > 0)
        {
            foreach (var st in activeWired)
            {
                var dk = (st.Pid, st.DeviceIndex);
                bool need;
                lock (_wakeLock)
                    need = _idleLightsOff.Contains(dk) || client.HwLightsOff.Contains(dk) || client.WasHwDimmed(st) || !_restoredRgbKeys.Contains(st.DeviceRgbKey);
                if (need) TriggerFastWake(st.Pid, st.DeviceIndex, extra);
            }
            return;
        }

        var cands = new Dictionary<(int Pid, int DevIdx), LogitechDeviceState>();
        lock (_wakeLock)
            foreach (var kv in _cachedLogi)
                if (LogitechHidppService.IsReceiverPid(kv.Key.Pid) && LogitechHidppService.IsPerKeyKeyboard(kv.Value))
                    cands[kv.Key] = kv.Value;
        foreach (var st in _liveLogi)
            if (LogitechHidppService.IsReceiverPid(st.Pid) && LogitechHidppService.IsPerKeyKeyboard(st))
                cands.TryAdd((st.Pid, st.DeviceIndex), st);

        double idleThresh = _settings.KeyboardIdleSleepSec > 0 ? _settings.KeyboardIdleSleepSec : 45.0;
        foreach (var (dk, st) in cands)
        {
            bool isDimmed, notRestored;
            double lastRestore, lastFail;
            lock (_wakeLock)
            {
                isDimmed = _idleLightsOff.Contains(dk) || client.HwLightsOff.Contains(dk) || client.WasHwDimmed(st);
                notRestored = !_restoredRgbKeys.Contains(st.DeviceRgbKey);
                lastRestore = _lastFullRestore.GetValueOrDefault(dk, 0.0);
                lastFail = _lastWakeFail.GetValueOrDefault(dk, 0.0);
            }
            double failCd = (isDimmed || st.IsSleeping || notRestored) ? 0.8 : 3.0;
            if ((now - lastFail) < failCd) continue;

            if (isDimmed || st.IsSleeping || notRestored || (idleGap >= idleThresh && (now - lastRestore) >= 3.0))
                TriggerFastWake(dk.Pid, dk.DevIdx, extra);
        }
    }

    private void OnFastDeviceSlept(int pid, int slot)
    {
        var dk = (pid, slot);
        var client = _scanner.Logitech;
        client.SwRgbReady.Remove(dk);
        lock (_wakeLock)
        {
            _restoredRgbKeys.Remove($"{LogitechHidppService.LogitechVid:X4}:{pid:X4}:{slot}");
            _idleLightsOff.Remove(dk);
            if (_cachedLogi.TryGetValue(dk, out var c)) { c.IsSleeping = true; if (!string.IsNullOrEmpty(c.HidPath)) client.CloseCachedHandle(c.HidPath); }
        }
        foreach (var st in _liveLogi.Where(s => s.Pid == pid && s.DeviceIndex == slot))
        {
            st.IsSleeping = true;
            if (!string.IsNullOrEmpty(st.HidPath)) client.CloseCachedHandle(st.HidPath);
        }
        ReactiveRgb.ResetSentCache();
    }

    private void TriggerFastWake(int pid, int slot, Dictionary<string, string>? extraColors = null, bool fromHardwareEvent = false)
    {
        var dk = (pid, slot);
        double nowW = MonoSec();
        if (fromHardwareEvent && (nowW - _lastDisplayWakeMono) < 2.5 && (nowW - _lastKeyActivityMono) >= 2.0)
        {
            OnDisplayWokeGuard();
            return;
        }
        _lastKeyActivityMono = nowW;

        bool wasIdleOff;
        lock (_wakeLock)
        {
            if (!_wakeInProgress.Add(dk)) return;
            wasIdleOff = _idleLightsOff.Remove(dk);
            if (fromHardwareEvent) _lastWakeFail.Remove(dk);
        }

        Task.Run(() =>
        {
            bool isWireless = LogitechHidppService.IsReceiverPid(pid);
            try
            {
                var client = _scanner.Logitech;
                client.SwRgbReady.Remove(dk);

                LogitechDeviceState? st = _liveLogi.FirstOrDefault(s => s.Pid == pid && s.DeviceIndex == slot && s.Features.Count > 0);
                if (st == null) lock (_wakeLock) _cachedLogi.TryGetValue(dk, out st);

                if ((st == null || st.Features.Count == 0) && isWireless)
                {
                    foreach (int dMs in new[] { 0, 60, 160 })
                    {
                        if (dMs > 0) Thread.Sleep(dMs);
                        var probed = client.ProbeSingleReceiverSlot(pid, slot);
                        if (probed != null)
                        {
                            st = probed;
                            lock (_wakeLock) _cachedLogi[dk] = st;
                            break;
                        }
                    }
                }

                if (st == null)
                {
                    lock (_wakeLock)
                    {
                        if (wasIdleOff) _idleLightsOff.Add(dk);
                        if (!fromHardwareEvent) _lastWakeFail[dk] = MonoSec();
                    }
                    if (fromHardwareEvent) RequestRescan?.Invoke();
                    return;
                }

                bool wasHwSleeping = st.IsSleeping;
                st.IsSleeping = false;

                if (st.Rgb != null && _settings.AutoRestoreLighting)
                {
                    var (rgbKey, prof) = GetSavedProfile(st);
                    if (prof != null && prof.Enabled)
                    {
                        lock (_wakeLock) _restoredRgbKeys.Add(rgbKey);
                        int[] retryMs = (isWireless || fromHardwareEvent || wasIdleOff || wasHwSleeping)
                            ? new[] { 50, 120, 240, 380 } : new[] { 50 };
                        bool ok = false;
                        for (int attempt = 0; attempt <= retryMs.Length; attempt++)
                        {
                            ok = ApplyProfileToDevice(st, prof, extraColors);
                            if (ok) break;
                            if (attempt < retryMs.Length) Thread.Sleep(retryMs[attempt]);
                        }

                        if (ok)
                        {
                            double okTs = MonoSec();
                            _lastKeyActivityMono = okTs;
                            lock (_wakeLock)
                            {
                                _lastFullRestore[dk] = okTs;
                                _lastWakeFail.Remove(dk);
                                _cachedLogi[dk] = st;
                            }
                            ReactiveRgb.ResetSentCache();
                            int idx = _liveLogi.FindIndex(c => c.Pid == pid && c.DeviceIndex == slot);
                            if (idx >= 0) _liveLogi[idx] = st; else _liveLogi.Add(st);
                        }
                        else
                        {
                            lock (_wakeLock)
                            {
                                _restoredRgbKeys.Remove(rgbKey);
                                _lastWakeFail[dk] = MonoSec();
                                if (wasIdleOff || wasHwSleeping || client.WasHwDimmed(st)) _idleLightsOff.Add(dk);
                            }
                            if (wasHwSleeping) st.IsSleeping = true;
                            return;
                        }
                    }
                }

                if (isWireless && (wasHwSleeping || fromHardwareEvent))
                {
                    client.RefreshBatteryOnly(st);
                    st.IsSleeping = false;
                    DeviceQuickWoke?.Invoke(st);
                }
            }
            finally
            {
                lock (_wakeLock) _wakeInProgress.Remove(dk);
            }
        });
    }

    private bool ApplyProfileToDevice(LogitechDeviceState st, LightingProfile prof, Dictionary<string, string>? extraColors)
    {
        var client = _scanner.Logitech;
        if (prof.Mode == "per_key" && prof.PerKeyColors.Count > 0 && st.Rgb?.SupportsPerKey == true)
        {
            var colors = new Dictionary<string, string>(prof.PerKeyColors, StringComparer.OrdinalIgnoreCase);
            if (extraColors != null)
                foreach (var kv in extraColors) colors[kv.Key] = kv.Value;
            return client.ApplyPerKeyLighting(st, colors, prof.Brightness, forceInit: true, keepHandleOpen: true).Ok;
        }
        string mode = prof.Mode;
        if (mode is "wave" or "echo" && st.Rgb?.SupportsWave != true) mode = "cycle";
        return client.ApplyZoneLighting(st, mode, prof.ColorHex, prof.Brightness, prof.PeriodMs, prof.WaveDirection, prof.ZoneIndex, prof.ReactiveColorHex).Ok;
    }

    private void OnDisplayWokeGuard()
    {
        double wakeTs = MonoSec();
        if ((wakeTs - _lastDisplayWakeMono) < 1.2) return;
        _lastDisplayWakeMono = wakeTs;
        double idleSec = _settings.KeyboardIdleSleepSec;
        if (idleSec <= 0 || !_settings.AutoRestoreLighting) return;
        if ((wakeTs - _lastKeyActivityMono) < Math.Min(idleSec, 10.0)) return;

        Task.Run(() =>
        {
            var client = _scanner.Logitech;
            foreach (int delayMs in new[] { 350, 900 })
            {
                if (_watchdogCts.Token.WaitHandle.WaitOne(delayMs)) return;
                if (_lastKeyActivityMono >= (wakeTs - 0.1)) return;
                var seen = new HashSet<(int, int)>();
                List<LogitechDeviceState> targets;
                lock (_wakeLock) targets = _liveLogi.Concat(_cachedLogi.Values).ToList();
                foreach (var st in targets)
                {
                    var dk = (st.Pid, st.DeviceIndex);
                    if (!seen.Add(dk) || !LogitechHidppService.IsPerKeyKeyboard(st)) continue;
                    lock (_wakeLock) if (_wakeInProgress.Contains(dk) || _sleepInProgress.Contains(dk)) continue;
                    if (!LogitechHidppService.IsReceiverPid(st.Pid) || client.CheckIfHwLit(st, 180))
                    {
                        if (_lastKeyActivityMono >= (wakeTs - 0.1)) return;
                        ReactiveRgb.ClearActivePresses();
                        if (client.TurnOffKeyboardLighting(st))
                            lock (_wakeLock) _idleLightsOff.Add(dk);
                    }
                }
            }
        });
    }

    private void OnReactiveFrameDelta(Dictionary<string, string> delta)
    {
        try { UiReactiveDelta?.Invoke(delta); } catch { }
        var client = _scanner.Logitech;
        foreach (var st in _liveLogi.Where(s => !s.IsSleeping && s.Rgb?.SupportsPerKey == true).ToList())
        {
            var dk = (st.Pid, st.DeviceIndex);
            lock (_wakeLock)
                if (_wakeInProgress.Contains(dk) || _sleepInProgress.Contains(dk) || _idleLightsOff.Contains(dk))
                    continue;

            if (client.WasHwDimmed(st) || client.HwLightsOff.Contains(dk) || !client.SwRgbReady.Contains(dk))
            {
                TriggerFastWake(st.Pid, st.DeviceIndex, delta);
                continue;
            }
            var (okD, msgD) = client.ApplyPerKeyLighting(st, delta, _reactiveBrightness, forceInit: false, keepHandleOpen: true);
            if (!okD && (msgD.Contains("0x08") || msgD.Contains("不完整")))
                TriggerFastWake(st.Pid, st.DeviceIndex, delta);
        }
    }

    private void WatchdogLoop()
    {
        var ct = _watchdogCts.Token;
        double prevWall = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        double prevMono = MonoSec();
        var (lastTick, lastPos) = RawInputAndMacroService.GetLastInputTickAndCursor();
        double lastMouseMoveMono = prevMono;
        var lastWiredKeepOff = new Dictionary<(int, int), double>();

        while (!ct.IsCancellationRequested)
        {
            bool hasSleeping;
            lock (_wakeLock) hasSleeping = _idleLightsOff.Count > 0;
            if (ct.WaitHandle.WaitOne(hasSleeping ? 500 : 2000)) break;

            double nowMono = MonoSec();
            double nowWall = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            double wallJump = (nowWall - prevWall) - (nowMono - prevMono);
            double monoJump = nowMono - prevMono;
            prevWall = nowWall; prevMono = nowMono;

            if (wallJump > 8.0 || monoJump > 10.0)
            {
                _scanner.Logitech.CloseCachedHandle(null);
                _scanner.Logitech.SwRgbReady.Clear();
                if (_settings.AutoRestoreLighting) OnDisplayWokeGuard();
                (lastTick, lastPos) = RawInputAndMacroService.GetLastInputTickAndCursor();
                lastMouseMoveMono = nowMono;
                continue;
            }

            var (curTick, curPos) = RawInputAndMacroService.GetLastInputTickAndCursor();
            if (curTick.HasValue && lastTick.HasValue && curTick.Value != lastTick.Value)
            {
                bool moved = curPos.HasValue && lastPos.HasValue &&
                    (Math.Abs(curPos.Value.X - lastPos.Value.X) > 2 || Math.Abs(curPos.Value.Y - lastPos.Value.Y) > 2);
                if (moved)
                {
                    if ((nowMono - lastMouseMoveMono) >= 8.0 && (hasSleeping || (nowMono - _lastKeyActivityMono) >= _settings.KeyboardIdleSleepSec))
                        OnDisplayWokeGuard();
                    lastMouseMoveMono = nowMono;
                }
                else if (RawInputAndMacroService.IsForegroundWindowElevated())
                {
                    _lastKeyActivityMono = nowMono;
                    var wakeKeys = new HashSet<(int Pid, int DevIdx)>();
                    lock (_wakeLock)
                    {
                        wakeKeys.UnionWith(_idleLightsOff);
                        wakeKeys.UnionWith(_scanner.Logitech.HwDimmedByUs);
                        wakeKeys.UnionWith(_scanner.Logitech.HwLightsOff);
                    }
                    foreach (var st in _liveLogi.Where(s => s.IsSleeping && LogitechHidppService.IsPerKeyKeyboard(s)))
                        wakeKeys.Add((st.Pid, st.DeviceIndex));
                    if (_settings.AutoRestoreLighting)
                        foreach (var dk in wakeKeys) TriggerFastWake(dk.Pid, dk.DevIdx);
                }
            }
            if (curTick.HasValue) lastTick = curTick;
            if (curPos.HasValue) lastPos = curPos;

            double idleSec = _settings.KeyboardIdleSleepSec;
            if (idleSec <= 0 || !_settings.AutoRestoreLighting) continue;
            double now = MonoSec();
            if ((now - _lastKeyActivityMono) < idleSec) continue;

            // Wired keep-off pulse every 25s
            foreach (var st in _liveLogi.Where(s => !s.IsSleeping && s.Rgb != null && !LogitechHidppService.IsReceiverPid(s.Pid) && LogitechHidppService.IsPerKeyKeyboard(s)).ToList())
            {
                var dk = (st.Pid, st.DeviceIndex);
                bool inOff, busy;
                lock (_wakeLock) { inOff = _idleLightsOff.Contains(dk); busy = _sleepInProgress.Contains(dk) || _wakeInProgress.Contains(dk); }
                if (inOff && !busy && (now - lastWiredKeepOff.GetValueOrDefault(dk, 0.0)) >= 25.0)
                {
                    lastWiredKeepOff[dk] = now;
                    try { _scanner.Logitech.KeepWiredKeyboardOff(st); } catch { }
                }
            }

            // Trigger 4-step idle blackout for eligible awake keyboards
            var targets = new List<LogitechDeviceState>();
            foreach (var st in _liveLogi.Where(s => !s.IsSleeping && s.Rgb != null && LogitechHidppService.IsPerKeyKeyboard(s)).ToList())
            {
                var dk = (st.Pid, st.DeviceIndex);
                lock (_wakeLock)
                {
                    if (_idleLightsOff.Contains(dk) || _sleepInProgress.Contains(dk) || _wakeInProgress.Contains(dk))
                        continue;
                    _sleepInProgress.Add(dk);
                }
                targets.Add(st);
            }

            foreach (var st in targets)
            {
                var dk = (st.Pid, st.DeviceIndex);
                double sleepStart = MonoSec();
                try
                {
                    var (_, prof) = GetSavedProfile(st);
                    if (prof == null || !prof.Enabled) continue;
                    ReactiveRgb.ClearActivePresses();
                    bool ok = _scanner.Logitech.TurnOffKeyboardLighting(st);

                    if (_lastKeyActivityMono >= (sleepStart - 0.5))
                    {
                        TriggerFastWake(st.Pid, st.DeviceIndex);
                        continue;
                    }
                    if (ok)
                    {
                        lock (_wakeLock) _idleLightsOff.Add(dk);
                        lastWiredKeepOff[dk] = MonoSec();
                        ReactiveRgb.ClearActivePresses();
                    }
                    else if (LogitechHidppService.IsReceiverPid(st.Pid) && _scanner.Logitech.LastOffUnreachable.GetValueOrDefault(dk, false))
                    {
                        st.IsSleeping = true;
                        lock (_wakeLock) _idleLightsOff.Add(dk);
                        if (!string.IsNullOrEmpty(st.HidPath)) _scanner.Logitech.CloseCachedHandle(st.HidPath);
                    }
                }
                catch { }
                finally { lock (_wakeLock) _sleepInProgress.Remove(dk); }
            }
        }
    }

    public void Dispose()
    {
        try { _watchdogCts.Cancel(); } catch { }
        try { WakeListener.Dispose(); } catch { }
        try { ReactiveRgb.Dispose(); } catch { }
        try
        {
            var seen = new HashSet<(int, int)>();
            List<LogitechDeviceState> all;
            lock (_wakeLock) all = _liveLogi.Concat(_cachedLogi.Values).ToList();
            foreach (var st in all)
                if (seen.Add((st.Pid, st.DeviceIndex)) && _scanner.Logitech.WasHwDimmed(st))
                    _scanner.Logitech.RestoreHwBrightnessIfDimmed(st, 220);
        }
        catch { }
        try { _scanner.Logitech.CloseCachedHandle(null); } catch { }
    }
}
