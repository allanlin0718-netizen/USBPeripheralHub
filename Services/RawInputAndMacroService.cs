using System.Diagnostics;
using System.Runtime.InteropServices;
using USBPeripheralHub.Models;

namespace USBPeripheralHub.Services;

public enum PowerEventKind { None, DisplayOff, DisplayOn, SystemResume }

/// <summary>
/// Kernel-level WM_INPUT (RIDEV_INPUTSINK) keyboard sink (immune to UU Remote / GameViewer WH_KEYBOARD_LL
/// hooks and elevated UIPI), WM_POWERBROADCAST display-wake notifications, and optional low-level
/// Software Macro Engine (WH_KEYBOARD_LL / WH_MOUSE_LL installed ONLY when macros or recording are active).
/// </summary>
public sealed class RawInputAndMacroService : IDisposable
{
    public const int WM_INPUT = 0x00FF;
    public const int WM_POWERBROADCAST = 0x0218;
    public const int WM_DEVICECHANGE = 0x0219;

    private const uint RID_INPUT = 0x10000003;
    private const uint RIM_TYPEKEYBOARD = 1;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint RIDEV_REMOVE = 0x00000001;
    private const ushort RI_KEY_BREAK = 0x01;
    private const ushort RI_KEY_E0 = 0x02;
    private const ushort RI_KEY_E1 = 0x04;

    private const int PBT_APMRESUMESUSPEND = 0x0007;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    private const int PBT_POWERSETTINGCHANGE = 0x8013;

    private static readonly Guid GuidConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    private static readonly Dictionary<int, string> RawVkMap = BuildRawVkMap();
    private static readonly Dictionary<int, (string Nav, string Num)> RawNavOrNum = new()
    {
        [0x2D] = ("INSERT", "NUM0"),
        [0x23] = ("END", "NUM1"),
        [0x28] = ("DOWN", "NUM2"),
        [0x22] = ("PAGEDOWN", "NUM3"),
        [0x25] = ("LEFT", "NUM4"),
        [0x27] = ("RIGHT", "NUM6"),
        [0x24] = ("HOME", "NUM7"),
        [0x26] = ("UP", "NUM8"),
        [0x21] = ("PAGEUP", "NUM9"),
        [0x2E] = ("DELETE", "NUM_DOT"),
    };

    private static readonly Dictionary<string, ushort> KeyNameToVk = BuildKeyNameToVk();

    private nint _powerNotifyHandle;
    private bool _rawRegistered;

    // ---- Macro Engine State ----
    private readonly object _macroLock = new();
    private List<MacroItem> _macros = new();
    private bool _globalEnabled;
    private bool _isRecording;
    private bool _isCapturingTrigger;
    private double _lastRecTs;
    private readonly HashSet<string> _activeHolds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CancellationTokenSource> _activeLoops = new(StringComparer.OrdinalIgnoreCase);

    private Thread? _hookThread;
    private uint _hookThreadId;
    private nint _kbHook;
    private nint _msHook;
    private LowLevelProc? _kbProc;
    private LowLevelProc? _msProc;

    public event Action<string>? RecordedStepKeyDown;
    public event Action<MacroStep>? RecordedStep;
    public event Action<string>? TriggerCaptured;
    public event Action<string>? MacroStatusMessage;

    public bool RawInputRegistered => _rawRegistered;
    public bool GlobalEnabled { get { lock (_macroLock) return _globalEnabled; } }
    public bool IsRecording { get { lock (_macroLock) return _isRecording; } }

    private static Dictionary<int, string> BuildRawVkMap()
    {
        var m = new Dictionary<int, string>
        {
            [0x08] = "BACKSPACE", [0x09] = "TAB", [0x14] = "CAPSLOCK", [0x1B] = "ESC", [0x20] = "SPACE",
            [0x5B] = "LWIN", [0x5C] = "RWIN", [0x5D] = "MENU",
            [0x60] = "NUM0", [0x61] = "NUM1", [0x62] = "NUM2", [0x63] = "NUM3", [0x64] = "NUM4",
            [0x65] = "NUM5", [0x66] = "NUM6", [0x67] = "NUM7", [0x68] = "NUM8", [0x69] = "NUM9",
            [0x6A] = "NUM_MUL", [0x6B] = "NUM_PLUS", [0x6D] = "NUM_MINUS", [0x6E] = "NUM_DOT", [0x6F] = "NUM_DIV",
            [0x90] = "NUMLOCK", [0x91] = "SCRLK",
            [0xA0] = "LSHIFT", [0xA1] = "RSHIFT", [0xA2] = "LCTRL", [0xA3] = "RCTRL", [0xA4] = "LALT", [0xA5] = "RALT",
            [0xAD] = "MEDIA_MUTE", [0xB0] = "MEDIA_NEXT", [0xB1] = "MEDIA_PREV", [0xB3] = "MEDIA_PLAY",
            [0xBA] = "SEMICOLON", [0xBB] = "EQUALS", [0xBC] = "COMMA", [0xBD] = "MINUS", [0xBE] = "PERIOD",
            [0xBF] = "SLASH", [0xC0] = "GRAVE", [0xDB] = "LBRACKET", [0xDC] = "BACKSLASH", [0xDD] = "RBRACKET", [0xDE] = "QUOTE",
        };
        for (int d = 0; d < 10; d++) m[0x30 + d] = d.ToString();
        for (int c = 0; c < 26; c++) m[0x41 + c] = ((char)('A' + c)).ToString();
        for (int f = 1; f <= 12; f++) m[0x6F + f] = $"F{f}";
        return m;
    }

    private static Dictionary<string, ushort> BuildKeyNameToVk()
    {
        var m = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in RawVkMap) m[kv.Value] = (ushort)kv.Key;
        m["ENTER"] = 0x0D; m["NUM_ENTER"] = 0x0D;
        m["SHIFT"] = 0xA0; m["CTRL"] = 0xA2; m["ALT"] = 0xA4;
        m["INSERT"] = 0x2D; m["DELETE"] = 0x2E; m["HOME"] = 0x24; m["END"] = 0x23;
        m["PAGEUP"] = 0x21; m["PAGEDOWN"] = 0x22;
        m["UP"] = 0x26; m["DOWN"] = 0x28; m["LEFT"] = 0x25; m["RIGHT"] = 0x27;
        m["PRTSC"] = 0x2C; m["PAUSE"] = 0x13;
        return m;
    }

    public static string? RawKeyboardToKeyName(int vkey, int makeCode, int flags)
    {
        if (vkey is 0 or 0xFF) return null;
        bool isE0 = (flags & RI_KEY_E0) != 0;
        bool isE1 = (flags & RI_KEY_E1) != 0;
        if (vkey == 0x10) return makeCode == 0x36 ? "RSHIFT" : "LSHIFT";
        if (vkey == 0x11) return isE0 ? "RCTRL" : "LCTRL";
        if (vkey == 0x12) return isE0 ? "RALT" : "LALT";
        if (vkey == 0x0D) return isE0 ? "NUM_ENTER" : "ENTER";
        if (vkey == 0x13 || isE1) return "PAUSE";
        if (vkey == 0x2C) return "PRTSC";
        if (vkey == 0x0C) return "NUM5";
        if (RawNavOrNum.TryGetValue(vkey, out var pair)) return isE0 ? pair.Nav : pair.Num;
        return RawVkMap.GetValueOrDefault(vkey);
    }

    public bool RegisterWindowSinks(nint hwnd)
    {
        if (hwnd == 0) return false;
        try
        {
            var g = GuidConsoleDisplayState;
            _powerNotifyHandle = RegisterPowerSettingNotification(hwnd, ref g, 0);
        }
        catch { }

        try
        {
            var rid = new RAWINPUTDEVICE
            {
                usUsagePage = 0x01,
                usUsage = 0x06,
                dwFlags = RIDEV_INPUTSINK,
                hwndTarget = hwnd,
            };
            _rawRegistered = RegisterRawInputDevices(new[] { rid }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        }
        catch { _rawRegistered = false; }
        return _rawRegistered;
    }

    public void UnregisterWindowSinks()
    {
        if (_rawRegistered)
        {
            try
            {
                var rid = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x06, dwFlags = RIDEV_REMOVE, hwndTarget = 0 };
                RegisterRawInputDevices(new[] { rid }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
            }
            catch { }
            _rawRegistered = false;
        }
        if (_powerNotifyHandle != 0)
        {
            try { UnregisterPowerSettingNotification(_powerNotifyHandle); } catch { }
            _powerNotifyHandle = 0;
        }
    }

    public static bool TryDecodeWmInputKeyDown(nint lParam, out string keyName)
    {
        keyName = "";
        if (lParam == 0) return false;
        uint cb = (uint)Marshal.SizeOf<RAWINPUT_KB>();
        uint hdrSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        var raw = new RAWINPUT_KB();
        uint ret = GetRawInputData(lParam, RID_INPUT, ref raw, ref cb, hdrSize);
        if (ret == 0xFFFFFFFF || ret < hdrSize) return false;
        if (raw.header.dwType != RIM_TYPEKEYBOARD || raw.header.hDevice == 0) return false;
        if ((raw.keyboard.Flags & RI_KEY_BREAK) != 0 || raw.keyboard.VKey == 0xFF) return false;

        keyName = RawKeyboardToKeyName(raw.keyboard.VKey, raw.keyboard.MakeCode, raw.keyboard.Flags) ?? "";
        return true;
    }

    public static PowerEventKind DecodePowerBroadcast(nint wParam, nint lParam)
    {
        int wp = (int)wParam;
        if (wp == PBT_POWERSETTINGCHANGE && lParam != 0)
        {
            var ps = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(lParam);
            if (ps.PowerSetting == GuidConsoleDisplayState && ps.DataLength >= 1)
                return ps.Data == 0 ? PowerEventKind.DisplayOff : PowerEventKind.DisplayOn;
        }
        else if (wp is PBT_APMRESUMEAUTOMATIC or PBT_APMRESUMESUSPEND)
        {
            return PowerEventKind.SystemResume;
        }
        return PowerEventKind.None;
    }

    public static (uint? Tick, (int X, int Y)? Cursor) GetLastInputTickAndCursor()
    {
        uint? tick = null;
        (int, int)? pos = null;
        try
        {
            var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (GetLastInputInfo(ref lii)) tick = lii.dwTime;
            if (GetCursorPos(out var pt)) pos = (pt.X, pt.Y);
        }
        catch { }
        return (tick, pos);
    }

    public static bool IsForegroundWindowElevated()
    {
        try
        {
            nint hwnd = GetForegroundWindow();
            if (hwnd == 0) return false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return false;
            nint hProc = OpenProcess(0x1000, false, pid);
            if (hProc == 0) return Marshal.GetLastWin32Error() == 5;
            try
            {
                if (!OpenProcessToken(hProc, 0x0008, out nint hTok))
                    return Marshal.GetLastWin32Error() == 5;
                try
                {
                    uint elev = 0;
                    if (GetTokenInformation(hTok, 20, out elev, 4, out _))
                        return elev != 0;
                }
                finally { CloseHandle(hTok); }
            }
            finally { CloseHandle(hProc); }
        }
        catch { }
        return false;
    }

    // ---- Software Macro Engine ----
    public void UpdateMacros(IEnumerable<MacroItem> macros)
    {
        lock (_macroLock) _macros = macros.ToList();
    }

    public void SetGlobalEnabled(bool enabled)
    {
        lock (_macroLock)
        {
            _globalEnabled = enabled;
            if (!enabled) StopAllRunningMacrosLocked();
        }
        SyncHookState();
    }

    public void StartRecording()
    {
        lock (_macroLock)
        {
            _isRecording = true;
            _isCapturingTrigger = false;
            _lastRecTs = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        }
        SyncHookState();
    }

    public void StopRecording()
    {
        lock (_macroLock) _isRecording = false;
        SyncHookState();
    }

    public void BeginTriggerCapture()
    {
        lock (_macroLock) { _isCapturingTrigger = true; _isRecording = false; }
        SyncHookState();
    }

    public void CancelTriggerCapture()
    {
        lock (_macroLock) _isCapturingTrigger = false;
        SyncHookState();
    }

    private void SyncHookState()
    {
        bool needHook;
        lock (_macroLock) needHook = _globalEnabled || _isRecording || _isCapturingTrigger;
        if (needHook) StartHookThread();
        else StopHookThread();
    }

    private void StartHookThread()
    {
        lock (_macroLock)
        {
            if (_hookThread != null && _hookThread.IsAlive) return;
            _hookThread = new Thread(HookMessageLoop) { IsBackground = true, Name = "MacroLowLevelHooks" };
            _hookThread.Start();
        }
    }

    private void StopHookThread()
    {
        uint tid;
        lock (_macroLock) tid = _hookThreadId;
        if (tid != 0) PostThreadMessageW(tid, 0x0012 /* WM_QUIT */, 0, 0);
    }

    private void HookMessageLoop()
    {
        _hookThreadId = GetCurrentThreadId();
        _kbProc = KeyboardHookCallback;
        _msProc = MouseHookCallback;
        nint hMod = GetModuleHandleW(null);
        _kbHook = SetWindowsHookExW(13 /* WH_KEYBOARD_LL */, _kbProc, hMod, 0);
        _msHook = SetWindowsHookExW(14 /* WH_MOUSE_LL */, _msProc, hMod, 0);
        try
        {
            while (GetMessageW(out var msg, 0, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        finally
        {
            if (_kbHook != 0) { UnhookWindowsHookEx(_kbHook); _kbHook = 0; }
            if (_msHook != 0) { UnhookWindowsHookEx(_msHook); _msHook = 0; }
            lock (_macroLock) _hookThreadId = 0;
        }
    }

    private nint KeyboardHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            // Ignore our own injected SendInput events (LLMHF_INJECTED / LLKHF_INJECTED = 0x10)
            if ((info.flags & 0x10) == 0)
            {
                int msg = (int)wParam;
                bool isDown = msg is 0x0100 or 0x0104;
                bool isUp = msg is 0x0101 or 0x0105;
                int rawFlags = (info.flags & 0x01) != 0 ? RI_KEY_E0 : 0;
                string? kname = RawKeyboardToKeyName((int)info.vkCode, (int)info.scanCode, rawFlags);
                if (!string.IsNullOrEmpty(kname) && (isDown || isUp))
                {
                    if (HandleHookEvent(kname, isDown)) return (nint)1;
                }
            }
        }
        return CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    private nint MouseHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if ((info.flags & 0x01) == 0) // not injected
            {
                int msg = (int)wParam;
                string? mname = null;
                bool isDown = false;
                if (msg == 0x0207) { mname = "MOUSE_MIDDLE"; isDown = true; }
                else if (msg == 0x0208) { mname = "MOUSE_MIDDLE"; isDown = false; }
                else if (msg == 0x020B)
                {
                    uint btn = (info.mouseData >> 16) & 0xFFFF;
                    mname = btn == 1 ? "MOUSE_X1" : (btn == 2 ? "MOUSE_X2" : null);
                    isDown = true;
                }
                else if (msg == 0x020C)
                {
                    uint btn = (info.mouseData >> 16) & 0xFFFF;
                    mname = btn == 1 ? "MOUSE_X1" : (btn == 2 ? "MOUSE_X2" : null);
                    isDown = false;
                }
                if (mname != null && HandleHookEvent(mname, isDown)) return (nint)1;
            }
        }
        return CallNextHookEx(_msHook, nCode, wParam, lParam);
    }

    private bool HandleHookEvent(string keyName, bool isDown)
    {
        bool capturing, recording, enabled;
        MacroItem? matched = null;
        lock (_macroLock)
        {
            capturing = _isCapturingTrigger;
            recording = _isRecording;
            enabled = _globalEnabled;
            if (capturing && isDown) _isCapturingTrigger = false;
            else if (enabled && !recording)
                matched = _macros.FirstOrDefault(m => m.Enabled && string.Equals(m.TriggerKey, keyName, StringComparison.OrdinalIgnoreCase));
        }

        if (capturing && isDown)
        {
            SyncHookState();
            TriggerCaptured?.Invoke(keyName);
            return true;
        }

        if (recording)
        {
            double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            int dtMs = Math.Clamp((int)Math.Round((now - _lastRecTs) * 1000), 0, 5000);
            _lastRecTs = now;
            if (dtMs >= 15) RecordedStep?.Invoke(new MacroStep { Action = "delay", DelayMs = dtMs });
            bool isMouse = keyName.StartsWith("MOUSE_", StringComparison.OrdinalIgnoreCase);
            RecordedStep?.Invoke(new MacroStep
            {
                Action = isMouse ? (isDown ? "mouse_down" : "mouse_up") : (isDown ? "key_down" : "key_up"),
                Key = keyName,
            });
            if (isDown) RecordedStepKeyDown?.Invoke(keyName);
            return false;
        }

        if (matched != null)
        {
            HandleMacroTrigger(matched, isDown);
            return matched.SuppressTrigger;
        }
        return false;
    }

    private void HandleMacroTrigger(MacroItem macro, bool isDown)
    {
        string mode = (macro.Mode ?? "once").ToLowerInvariant();
        if (mode == "once")
        {
            if (isDown) Task.Run(() => ExecuteSteps(macro.Steps, CancellationToken.None));
            return;
        }
        if (mode == "hold")
        {
            lock (_macroLock)
            {
                if (isDown)
                {
                    if (!_activeHolds.Add(macro.Id)) return;
                    StartRepeatLoopLocked(macro);
                }
                else
                {
                    _activeHolds.Remove(macro.Id);
                    StopLoopLocked(macro.Id);
                }
            }
            return;
        }
        if (mode == "toggle" && isDown)
        {
            lock (_macroLock)
            {
                if (_activeLoops.ContainsKey(macro.Id))
                {
                    StopLoopLocked(macro.Id);
                    MacroStatusMessage?.Invoke($"已停止循环宏：{macro.Name}");
                }
                else
                {
                    StartRepeatLoopLocked(macro);
                    MacroStatusMessage?.Invoke($"已启动循环宏：{macro.Name}");
                }
            }
        }
    }

    private void StartRepeatLoopLocked(MacroItem macro)
    {
        StopLoopLocked(macro.Id);
        var cts = new CancellationTokenSource();
        _activeLoops[macro.Id] = cts;
        int interval = Math.Max(15, macro.RepeatIntervalMs);
        var stepsCopy = macro.Steps.ToList();
        Task.Run(() =>
        {
            while (!cts.Token.IsCancellationRequested)
            {
                ExecuteSteps(stepsCopy, cts.Token);
                if (cts.Token.WaitHandle.WaitOne(interval)) break;
            }
        });
    }

    private void StopLoopLocked(string id)
    {
        if (_activeLoops.TryGetValue(id, out var cts))
        {
            _activeLoops.Remove(id);
            try { cts.Cancel(); cts.Dispose(); } catch { }
        }
    }

    private void StopAllRunningMacrosLocked()
    {
        _activeHolds.Clear();
        foreach (var cts in _activeLoops.Values)
        {
            try { cts.Cancel(); cts.Dispose(); } catch { }
        }
        _activeLoops.Clear();
    }

    public static void ExecuteSteps(IReadOnlyList<MacroStep> steps, CancellationToken ct)
    {
        foreach (var s in steps)
        {
            if (ct.IsCancellationRequested) return;
            string act = (s.Action ?? "").ToLowerInvariant();
            if (act == "delay")
            {
                if (s.DelayMs > 0) ct.WaitHandle.WaitOne(Math.Clamp(s.DelayMs, 1, 30000));
            }
            else if (act == "key_tap")
            {
                SendKey(s.Key, false);
                Thread.Sleep(18);
                SendKey(s.Key, true);
            }
            else if (act == "key_down") SendKey(s.Key, false);
            else if (act == "key_up") SendKey(s.Key, true);
            else if (act == "mouse_click")
            {
                SendMouse(s.Key, false);
                Thread.Sleep(18);
                SendMouse(s.Key, true);
            }
            else if (act == "mouse_down") SendMouse(s.Key, false);
            else if (act == "mouse_up") SendMouse(s.Key, true);
            else if (act == "mouse_wheel")
            {
                int delta = string.Equals(s.Key, "WHEEL_DOWN", StringComparison.OrdinalIgnoreCase) ? -120 : 120;
                SendWheel(delta);
            }
        }
    }

    private static void SendKey(string keyName, bool keyUp)
    {
        if (string.IsNullOrWhiteSpace(keyName)) return;
        if (!KeyNameToVk.TryGetValue(keyName.Trim(), out ushort vk)) return;
        var inp = new INPUT
        {
            type = 1, // INPUT_KEYBOARD
            u = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKeyW(vk, 0),
                    dwFlags = keyUp ? 0x0002u : 0u,
                }
            }
        };
        SendInput(1, new[] { inp }, Marshal.SizeOf<INPUT>());
    }

    private static void SendMouse(string btnName, bool up)
    {
        string k = (btnName ?? "").ToUpperInvariant();
        uint flags = 0, data = 0;
        if (k is "MOUSE_LEFT" or "LEFT") flags = up ? 0x0004u : 0x0002u;
        else if (k is "MOUSE_RIGHT" or "RIGHT") flags = up ? 0x0010u : 0x0008u;
        else if (k is "MOUSE_MIDDLE" or "MIDDLE") flags = up ? 0x0040u : 0x0020u;
        else if (k == "MOUSE_X1") { flags = up ? 0x0100u : 0x0080u; data = 1; }
        else if (k == "MOUSE_X2") { flags = up ? 0x0100u : 0x0080u; data = 2; }
        if (flags == 0) return;

        var inp = new INPUT
        {
            type = 0, // INPUT_MOUSE
            u = new INPUTUNION { mi = new MOUSEINPUT { mouseData = data, dwFlags = flags } }
        };
        SendInput(1, new[] { inp }, Marshal.SizeOf<INPUT>());
    }

    private static void SendWheel(int delta)
    {
        var inp = new INPUT
        {
            type = 0,
            u = new INPUTUNION { mi = new MOUSEINPUT { mouseData = unchecked((uint)delta), dwFlags = 0x0800 } }
        };
        SendInput(1, new[] { inp }, Marshal.SizeOf<INPUT>());
    }

    public void Dispose()
    {
        lock (_macroLock) { _globalEnabled = false; _isRecording = false; _isCapturingTrigger = false; StopAllRunningMacrosLocked(); }
        StopHookThread();
        UnregisterWindowSinks();
    }

    private delegate nint LowLevelProc(int nCode, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public nint hwndTarget; }
    [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTHEADER { public uint dwType, dwSize; public nint hDevice, wParam; }
    [StructLayout(LayoutKind.Sequential)] private struct RAWKEYBOARD { public ushort MakeCode, Flags, Reserved, VKey; public uint Message, ExtraInformation; }
    [StructLayout(LayoutKind.Sequential)] private struct RAWINPUT_KB { public RAWINPUTHEADER header; public RAWKEYBOARD keyboard; }
    [StructLayout(LayoutKind.Sequential)] private struct POWERBROADCAST_SETTING { public Guid PowerSetting; public uint DataLength; public byte Data; }
    [StructLayout(LayoutKind.Sequential)] private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public nint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public nint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public POINT pt; }

    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public INPUTUNION u; }
    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public nint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public nint dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetRawInputData(nint hRawInput, uint uiCommand, ref RAWINPUT_KB pData, ref uint pcbSize, uint cbSizeHeader);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint RegisterPowerSettingNotification(nint hRecipient, ref Guid powerSettingGuid, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterPowerSettingNotification(nint handle);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint hObject);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(nint tokenHandle, int tokenInformationClass, out uint tokenInformation, uint tokenInformationLength, out uint returnLength);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookExW(int idHook, LowLevelProc lpfn, nint hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(nint hhk);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint idThread, uint msg, nint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? lpModuleName);
    [DllImport("user32.dll")] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);
}
