using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TableClipImg
{
    public enum HotkeyAction { Capture = 0x5301, Pin = 0x5302, TogglePins = 0x5303, Ocr = 0x5304, SilentOcr = 0x5305, ManualTable = 0x5443 }
    public enum HotkeyState { Disabled, Active, SuspendedForRemote, Conflict }

    public struct HotkeyBinding
    {
        public const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, MOD_WIN = 0x0008, MOD_NOREPEAT = 0x4000;
        public uint Modifiers, VirtualKey;
        public string RawText;
        public bool IsValid { get { return VirtualKey != 0; } }

        public static bool TryParse(string text, out HotkeyBinding binding)
        {
            binding = new HotkeyBinding();
            if (string.IsNullOrWhiteSpace(text)) return false;
            uint mods = 0, vk = 0;
            foreach (string raw in text.Split(new char[] { '+' }, StringSplitOptions.None))
            {
                string tok = raw.Trim();
                if (tok.Length == 0) return false;
                if (tok.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || tok.Equals("Control", StringComparison.OrdinalIgnoreCase)) mods |= MOD_CONTROL;
                else if (tok.Equals("Alt", StringComparison.OrdinalIgnoreCase)) mods |= MOD_ALT;
                else if (tok.Equals("Shift", StringComparison.OrdinalIgnoreCase)) mods |= MOD_SHIFT;
                else if (tok.Equals("Win", StringComparison.OrdinalIgnoreCase)) mods |= MOD_WIN;
                else
                {
                    if (vk != 0 || tok.IndexOf(',') >= 0) return false;
                    vk = ParseKeyToken(tok);
                    if (vk == 0 || vk >= 0xff || (vk >= 0x10 && vk <= 0x12) ||
                        (vk >= 0xa0 && vk <= 0xa5) || vk == 0x5b || vk == 0x5c) return false;
                }
            }
            if (vk == 0) return false;
            binding.Modifiers = mods; binding.VirtualKey = vk; binding.RawText = Format(mods, vk);
            return true;
        }

        private static uint ParseKeyToken(string tok)
        {
            if (tok.Length == 1) { char ch = char.ToUpperInvariant(tok[0]); if ((ch >= '0' && ch <= '9') || (ch >= 'A' && ch <= 'Z')) return (uint)ch; }
            int fn;
            if (tok.StartsWith("F", StringComparison.OrdinalIgnoreCase) && tok.Length <= 3 && int.TryParse(tok.Substring(1), out fn) && fn >= 1 && fn <= 24) return (uint)(0x70 + fn - 1);
            if (tok.Equals("PrintScreen", StringComparison.OrdinalIgnoreCase) || tok.Equals("PrtSc", StringComparison.OrdinalIgnoreCase)) return (uint)Keys.PrintScreen;
            if (tok == "-") return (uint)Keys.OemMinus;
            if (tok == "=") return (uint)Keys.Oemplus;
            if (tok == "`") return (uint)Keys.Oemtilde;
            Keys parsed;
            return (Enum.TryParse<Keys>(tok, true, out parsed) && parsed != Keys.None) ? (uint)parsed : 0u;
        }

        public static string Format(uint mods, uint vk)
        {
            if (vk == 0) return "";
            List<string> parts = new List<string>(4);
            if ((mods & MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((mods & MOD_ALT) != 0) parts.Add("Alt");
            if ((mods & MOD_SHIFT) != 0) parts.Add("Shift");
            if ((mods & MOD_WIN) != 0) parts.Add("Win");
            parts.Add(FormatVk(vk));
            return string.Join("+", parts.ToArray());
        }

        private static string FormatVk(uint vk)
        {
            if ((vk >= '0' && vk <= '9') || (vk >= 'A' && vk <= 'Z')) return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x70 + 1);
            Keys k = (Keys)vk;
            if (k >= Keys.D0 && k <= Keys.D9) return ((char)('0' + (k - Keys.D0))).ToString();
            if (k == Keys.PrintScreen) return "PrtSc";
            if (k == Keys.Oemtilde) return "`";
            if (k == Keys.OemMinus) return "-";
            if (k == Keys.Oemplus) return "=";
            return k.ToString();
        }
    }

    public interface IHotkeyRegistrar { bool Register(IntPtr hwnd, int id, uint modifiers, uint vk); bool Unregister(IntPtr hwnd, int id); }

    public sealed class Win32HotkeyRegistrar : IHotkeyRegistrar
    {
        public bool Register(IntPtr hwnd, int id, uint modifiers, uint vk) { return hwnd != IntPtr.Zero && NativeClipboard.RegisterHotKey(hwnd, id, modifiers | HotkeyBinding.MOD_NOREPEAT, vk); }
        public bool Unregister(IntPtr hwnd, int id) { return hwnd != IntPtr.Zero && NativeClipboard.UnregisterHotKey(hwnd, id); }
    }

    public sealed class HotkeyManager : IDisposable
    {
        private static readonly string[] RemoteClientProcessNames = {
            "elinkclient", "clouddeck", "mstsc", "msrdc", "vmware-view", "anydesk", "todesk", "sunloginclient",
            "parsec", "moonlight", "rustdesk", "ctyun", "ctyunclient", "ecloud", "cloudcomputer", "teamviewer" };

        private static readonly HotkeyAction[] CaptureActions = {
            HotkeyAction.Capture, HotkeyAction.Pin, HotkeyAction.TogglePins, HotkeyAction.Ocr, HotkeyAction.SilentOcr };

        private readonly IntPtr _hwnd;
        private readonly IHotkeyRegistrar _registrar;
        private readonly Dictionary<HotkeyAction, HotkeyBinding> _bindings = new Dictionary<HotkeyAction, HotkeyBinding>();
        private readonly HashSet<HotkeyAction> _dispatching = new HashSet<HotkeyAction>();
        private string _lastForeground;
        private readonly Dictionary<HotkeyAction, HotkeyState> _states = new Dictionary<HotkeyAction, HotkeyState>();
        private readonly HashSet<HotkeyAction> _currentlyRegistered = new HashSet<HotkeyAction>();
        private bool _captureEnabled = true, _appRunning = true, _autoBypassInRemote = true, _isInRemoteWindow, _isRecordingPaused, _disposed;

        public event Action<HotkeyAction> HotkeyPressed;
        public event Action StatesChanged;
        public bool IsSuspendedForRemote { get { return _autoBypassInRemote && _isInRemoteWindow; } }

        public HotkeyManager(IntPtr hwnd, IHotkeyRegistrar registrar = null)
        {
            _hwnd = hwnd;
            _registrar = registrar ?? new Win32HotkeyRegistrar();
            Configure(HotkeyAction.ManualTable, "Ctrl+Alt+C");
        }

        private void Configure(HotkeyAction act, string raw)
        {
            HotkeyBinding binding;
            HotkeyBinding.TryParse(raw, out binding);
            _bindings[act] = binding;
        }

        public static bool IsRemoteClientProcess(string procName)
        {
            if (string.IsNullOrWhiteSpace(procName)) return false;
            string clean = procName.Trim();
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(0, clean.Length - 4);
            for (int i = 0; i < RemoteClientProcessNames.Length; i++)
                if (clean.IndexOf(RemoteClientProcessNames[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        public HotkeyState GetState(HotkeyAction action) { HotkeyState st; return !_disposed && _states.TryGetValue(action, out st) ? st : HotkeyState.Disabled; }
        public bool IsRegistered(HotkeyAction action) { return _currentlyRegistered.Contains(action); }

        public void ApplySettings(AppSettings s)
        {
            if (s == null || _disposed) return;
            _appRunning = s.Enabled; _captureEnabled = s.CaptureEnabled; _autoBypassInRemote = s.AutoBypassHotkeysInRemote;
            Configure(HotkeyAction.Capture, s.HotkeyCapture);
            Configure(HotkeyAction.Pin, s.HotkeyPin);
            Configure(HotkeyAction.TogglePins, s.HotkeyTogglePins);
            Configure(HotkeyAction.Ocr, s.HotkeyOcr);
            Configure(HotkeyAction.SilentOcr, s.HotkeySilentOcr);
            ReconcileAll("apply-settings");
        }

        public void SetRecordingPaused(bool paused) { if (_isRecordingPaused != paused && !_disposed) { _isRecordingPaused = paused; ReconcileAll(paused ? "rec-start" : "rec-end"); } }

        public void OnForegroundProcessChanged(string fgProc)
        {
            if (_disposed || string.IsNullOrWhiteSpace(fgProc) || fgProc == _lastForeground) return;
            _lastForeground = fgProc;
            bool nowRemote = IsRemoteClientProcess(fgProc);
            if (nowRemote == _isInRemoteWindow) return;
            _isInRemoteWindow = nowRemote;
            if (_autoBypassInRemote) ReconcileAll(nowRemote ? "remote-enter" : "remote-leave");
        }

        public void RefreshCurrentForeground() { OnForegroundProcessChanged(NativeClipboard.GetCurrentForegroundProcessName()); }
        public void ReattachAll() { ReconcileAll("reattach"); }

        internal bool HandleHotkeyMessage(int id, IntPtr data)
        {
            // WM_HOTKEY can predate both a foreground event and a settings rebind.
            if (_disposed) return false;
            if (_autoBypassInRemote) RefreshCurrentForeground();
            HotkeyBinding b;
            uint packed = unchecked((uint)data.ToInt64());
            if (!_bindings.TryGetValue((HotkeyAction)id, out b) || (packed >> 16) != b.VirtualKey ||
                (packed & 0x0f) != b.Modifiers) return false;
            return HandleWmHotKey(id);
        }

        public bool HandleWmHotKey(int hotkeyId)
        {
            HotkeyAction act = (HotkeyAction)hotkeyId;
            if (_disposed || _isRecordingPaused || !_appRunning || IsSuspendedForRemote ||
                !_currentlyRegistered.Contains(act) || !_dispatching.Add(act)) return false;
            try
            {
                Action<HotkeyAction> h = HotkeyPressed;
                if (h != null) h(act);
                return true;
            }
            finally { _dispatching.Remove(act); }
        }

        private void ReconcileAll(string reason)
        {
            if (_disposed) return;
            // Release the old set first so swapping two shortcuts cannot conflict with ourselves.
            UnregisterAllInternal();
            ReconcileSingle(HotkeyAction.ManualTable, _appRunning && !_isRecordingPaused && !IsSuspendedForRemote, reason);
            ReconcileCaptureHotkeys(reason);
        }

        private void ReconcileCaptureHotkeys(string reason)
        {
            bool shouldMount = _appRunning && _captureEnabled && !_isRecordingPaused && !IsSuspendedForRemote;
            for (int i = 0; i < CaptureActions.Length; i++) ReconcileSingle(CaptureActions[i], shouldMount, reason);
            Action ev = StatesChanged; if (ev != null) ev();
        }

        private void ReconcileSingle(HotkeyAction act, bool shouldMount, string reason)
        {
            int id = (int)act;
            HotkeyBinding b;
            if (!_bindings.TryGetValue(act, out b) || !b.IsValid) { _states[act] = HotkeyState.Disabled; return; }
            if (!shouldMount)
            {
                bool suspendedForRemote = (act == HotkeyAction.ManualTable)
                    ? (_appRunning && IsSuspendedForRemote && !_isRecordingPaused)
                    : (_appRunning && _captureEnabled && IsSuspendedForRemote && !_isRecordingPaused);
                _states[act] = suspendedForRemote ? HotkeyState.SuspendedForRemote : HotkeyState.Disabled;
                return;
            }
            if (_registrar.Register(_hwnd, id, b.Modifiers, b.VirtualKey)) { _currentlyRegistered.Add(act); _states[act] = HotkeyState.Active; }
            else { _states[act] = HotkeyState.Conflict; AppLogger.Log(string.Format("Hotkey conflict ({0}): {1} [{2}] err={3}", reason, act, b.RawText, Marshal.GetLastWin32Error())); }
        }

        private void UnregisterAllInternal()
        {
            foreach (HotkeyAction act in _currentlyRegistered) try { _registrar.Unregister(_hwnd, (int)act); } catch { }
            _currentlyRegistered.Clear();
        }

        public void Dispose() { if (!_disposed) { _disposed = true; UnregisterAllInternal(); } }
    }
}
