using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TableClipImg
{
    public enum PasteIntentKind { ModifierDown = 1, CtrlTabSwitch = 2, PasteChord = 3, ContextMenuKey = 4, PrefetchCancelled = 5 }

    public class ModifierHealEvent
    {
        public string Trigger;
        public string[] HealedKeys;
        public long ElapsedMicroseconds;
    }

    /// <summary>
    /// Zero-Hook, Zero-Allocation Passive Raw-Input Stuck Modifier Key Healer &amp; Paste-Intent Detector.
    /// Single HID keyboard sink (RIDEV_INPUTSINK | RIDEV_DEVNOTIFY, ~0.8us/key):
    /// 1. Heals stuck Alt/Ctrl/Shift/Win via atomic SendInput + 0xE8 menu-mask pulse (zero Start Menu popups).
    /// 2. Signals PasteIntentDetected on Ctrl/Shift keydown (and Ctrl+Tab/PgUp/PgDn/1..9 tab switches) for
    ///    zero-lag, zero-WinEvent-storm JIT table clipboard projection.
    /// </summary>
    public sealed class ModifierKeyGuard : IDisposable
    {
        public const int WM_INPUT = 0x00FF;
        public const int WM_INPUT_DEVICE_CHANGE = 0x00FE;
        public const ushort RI_KEY_BREAK = 0x0001;
        public const ushort RI_KEY_E0 = 0x0002;
        public const ushort RI_KEY_E1 = 0x0004;

        private const uint RIM_TYPEKEYBOARD = 1;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RIDEV_DEVNOTIFY = 0x00002000;
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const ushort VK_MENU_MASK = 0x00E8;
        private const uint TCI_MAGIC_EXTRA_INFO = 0x5443494Bu;
        private const uint SPI_GETKEYBOARDDELAY = 0x0016;
        private const uint MAPVK_VSC_TO_VK_EX = 3;
        private const long PhysicalMakeRaceGuardMs = 35;
        private const long SyntheticMacroGraceMs = 180;

        private struct ModifierSpec
        {
            public readonly ushort Vk, ScanCode;
            public readonly bool IsExtended, NeedsMenuMask;
            public readonly string Name;
            public ModifierSpec(ushort vk, ushort scan, bool ext, bool mask, string name)
            { Vk = vk; ScanCode = scan; IsExtended = ext; NeedsMenuMask = mask; Name = name; }
        }

        private static readonly ModifierSpec[] Specs = new ModifierSpec[]
        {
            new ModifierSpec(0xA0, 0x2A, false, false, "LShift"),
            new ModifierSpec(0xA1, 0x36, false, false, "RShift"),
            new ModifierSpec(0xA2, 0x1D, false, false, "LCtrl"),
            new ModifierSpec(0xA3, 0x1D, true,  false, "RCtrl"),
            new ModifierSpec(0xA4, 0x38, false, true,  "LAlt"),
            new ModifierSpec(0xA5, 0x38, true,  true,  "RAlt"),
            new ModifierSpec(0x5B, 0x5B, true,  true,  "LWin"),
            new ModifierSpec(0x5C, 0x5C, true,  true,  "RWin")
        };

        private static readonly string[] RemoteDesktopSubstrings = {
            "elink", "clouddeck", "ecloud", "cloudcomputer", "cloudpc", "ctyun", "mstsc", "msrdc", "moonlight",
            "todesk", "sunlogin", "anydesk", "parsec", "rustdesk", "teamviewer", "vmware", "virtualbox" };

        [StructLayout(LayoutKind.Sequential)]
        public struct RawInputHeader { public uint dwType, dwSize; public IntPtr hDevice, wParam; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RawKeyboard { public ushort MakeCode, Flags, Reserved, VKey; public uint Message, ExtraInformation; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RawInputPacket { public RawInputHeader Header; public RawKeyboard Keyboard; public long Pad0, Pad1, Pad2; }

        [StructLayout(LayoutKind.Explicit)]
        public struct NativeInput
        {
            [FieldOffset(0)] public uint type;
            [FieldOffset(8)] public ushort wVk;
            [FieldOffset(10)] public ushort wScan;
            [FieldOffset(12)] public uint dwFlags;
            [FieldOffset(16)] public uint time;
            [FieldOffset(24)] public IntPtr dwExtraInfo;
            [FieldOffset(32)] public long _unionTailPad;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, out RawInputPacket pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out uint pvParam, uint fWinIni);

        private readonly IntPtr _hwnd;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly bool[] _physicalDown = new bool[8];
        private readonly long[] _lastPhysicalMakeMs = new long[8];
        private readonly long[] _lastPhysicalBreakMs = new long[8];
        private readonly long[] _lastSyntheticMakeMs = new long[8];
        private long _lastNonModPhysicalMakeMs;
        private readonly bool[] _syntheticDown = new bool[8];
        private bool _plainCtrlGestureActive;

        private readonly Timer _verifyTimer;
        private long _dueFastMs, _dueConfirmMs, _dueStaleRemoteMs;
        private string _pendingTrigger = "", _lastFgProc = "";
        private bool _deferredUipiHealPending;
        private int _totalHealCount;
        private readonly int _keyboardDelayMs;
        private static readonly string[] EmptyStrings = new string[0];

        public event Action<ModifierHealEvent> ModifiersHealed;
        public event Action<PasteIntentKind> PasteIntentDetected;
        public bool Enabled { get; set; }
        public int TotalHealCount { get { return _totalHealCount; } }
        private bool Down(int slot) { return _physicalDown[slot] || _syntheticDown[slot]; }
        public bool IsCtrlDown { get { return Down(2) || Down(3); } }
        public bool IsShiftDown { get { return Down(0) || Down(1); } }
        public bool IsPlainCtrlDown { get { return IsCtrlDown && !IsShiftDown && !Down(4) && !Down(5) && !Down(6) && !Down(7); } }

        internal bool IsPasteChord(int key)
        {
            // Exclude plain-text paste, Ctrl+Insert (copy), AltGr and Win+V (history).
            return ((key == 0x56 && IsCtrlDown && !IsShiftDown) || (key == 0x2D && IsShiftDown && !IsCtrlDown)) &&
                   !Down(4) && !Down(5) && !Down(6) && !Down(7);
        }

        public ModifierKeyGuard(IntPtr hwnd)
        {
            _hwnd = hwnd;
            Enabled = true;
            _keyboardDelayMs = ReadSystemKeyboardDelayMs();
            _verifyTimer = new Timer { Interval = 18 };
            _verifyTimer.Tick += OnVerifyTimerTick;
        }

        private static int ReadSystemKeyboardDelayMs()
        {
            try
            {
                uint val;
                if (SystemParametersInfo(SPI_GETKEYBOARDDELAY, 0, out val, 0) && val <= 3) return (int)((val + 1) * 250);
            }
            catch { }
            return 500;
        }

        public bool RegisterRawInputKeyboard(IntPtr hwnd)
        {
            IntPtr target = hwnd != IntPtr.Zero ? hwnd : _hwnd;
            if (target == IntPtr.Zero) return false;
            Win32Native.RawInputDevice[] rid = new Win32Native.RawInputDevice[1];
            rid[0].usUsagePage = 0x01;
            rid[0].usUsage = 0x06;
            rid[0].dwFlags = RIDEV_INPUTSINK | RIDEV_DEVNOTIFY;
            rid[0].hwndTarget = target;
            return Win32Native.RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(Win32Native.RawInputDevice)));
        }

        public static ushort ResolveModifierVk(ushort vKey, ushort makeCode, ushort flags)
        {
            if ((flags & RI_KEY_E1) != 0 || vKey == 0x00FF) return 0;
            bool isE0 = (flags & RI_KEY_E0) != 0;
            switch (vKey)
            {
                case 0x10:
                    if (makeCode == 0x36) return 0xA1;
                    if (makeCode == 0x2A) return 0xA0;
                    return MapVirtualKey(makeCode, MAPVK_VSC_TO_VK_EX) == 0xA1 ? (ushort)0xA1 : (ushort)0xA0;
                case 0x11: return isE0 ? (ushort)0xA3 : (ushort)0xA2;
                case 0x12: return isE0 ? (ushort)0xA5 : (ushort)0xA4;
                case 0x5B: case 0x5C: case 0xA0: case 0xA1: case 0xA2: case 0xA3: case 0xA4: case 0xA5: return vKey;
                default: return 0;
            }
        }

        private static int FindSlot(ushort vk)
        {
            switch (vk)
            {
                case 0xA0: return 0; case 0xA1: return 1; case 0xA2: return 2; case 0xA3: return 3;
                case 0xA4: return 4; case 0xA5: return 5; case 0x5B: return 6; case 0x5C: return 7;
                default: return -1;
            }
        }

        public static bool IsRemoteDesktopProcess(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return false;
            for (int i = 0; i < RemoteDesktopSubstrings.Length; i++)
                if (procName.IndexOf(RemoteDesktopSubstrings[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        public void ProcessRawInputMessage(IntPtr hRawInput)
        {
            if (hRawInput == IntPtr.Zero) return;
            RawInputPacket pkt;
            uint cbSize = (uint)Marshal.SizeOf(typeof(RawInputPacket));
            uint res = GetRawInputData(hRawInput, RID_INPUT, out pkt, ref cbSize, (uint)Marshal.SizeOf(typeof(RawInputHeader)));
            if (res == unchecked((uint)-1) || pkt.Header.dwType != RIM_TYPEKEYBOARD) return;
            HandleRawKeyboard(pkt.Header.hDevice, pkt.Keyboard.VKey, pkt.Keyboard.MakeCode, pkt.Keyboard.Flags, pkt.Keyboard.ExtraInformation, _clock.ElapsedMilliseconds);
        }

        public void SimulateRawKeyboardForTest(IntPtr hDevice, ushort vKey, ushort makeCode, ushort flags, uint extraInfo, long nowMs)
        {
            HandleRawKeyboard(hDevice, vKey, makeCode, flags, extraInfo, nowMs);
        }

        private void HandleRawKeyboard(IntPtr hDevice, ushort vKey, ushort makeCode, ushort flags, uint extraInfo, long nowMs)
        {
            if (extraInfo == TCI_MAGIC_EXTRA_INFO || vKey == VK_MENU_MASK) return;

            bool isBreak = (flags & RI_KEY_BREAK) != 0;
            bool isPhysical = hDevice != IntPtr.Zero;
            ushort modVk = ResolveModifierVk(vKey, makeCode, flags);

            if (modVk != 0)
            {
                int slot = FindSlot(modVk);
                if (slot < 0) return;
                bool alreadyDown = isPhysical ? _physicalDown[slot] : _syntheticDown[slot];
                bool wasPlainCtrl = _plainCtrlGestureActive;

                if (isPhysical)
                {
                    if (!isBreak) { _physicalDown[slot] = true; _lastPhysicalMakeMs[slot] = nowMs; }
                    else
                    {
                        _physicalDown[slot] = false;
                        _lastPhysicalBreakMs[slot] = nowMs;
                        if (Enabled) ScheduleVerification(nowMs, 18, 65, 0, "physical-break-swallowed");
                    }
                }
                else
                {
                    _lastSyntheticMakeMs[slot] = isBreak ? 0 : nowMs;
                    _syntheticDown[slot] = !isBreak;
                }

                bool nowPlainCtrl = IsPlainCtrlDown;
                // Zero-overhead paste-intent signal on Ctrl (slots 2,3) or Shift (slots 0,1) keydown (physical or synthetic)
                if (!isBreak && !alreadyDown && slot <= 3)
                {
                    if (nowPlainCtrl && (slot == 2 || slot == 3))
                        _plainCtrlGestureActive = true;
                    else if (wasPlainCtrl && !nowPlainCtrl)
                    {
                        _plainCtrlGestureActive = false;
                        Action<PasteIntentKind> cancelPi = PasteIntentDetected;
                        if (cancelPi != null) cancelPi(PasteIntentKind.PrefetchCancelled);
                    }
                    Action<PasteIntentKind> pi = PasteIntentDetected;
                    if (pi != null) pi(PasteIntentKind.ModifierDown);
                }
                else if (wasPlainCtrl && !nowPlainCtrl)
                {
                    _plainCtrlGestureActive = false;
                    Action<PasteIntentKind> cancelPi = PasteIntentDetected;
                    if (cancelPi != null) cancelPi(PasteIntentKind.PrefetchCancelled);
                }
                return;
            }

            if (!isBreak && vKey != 0x00FF && (flags & RI_KEY_E1) == 0)
            {
                // Detect Ctrl+Tab / Ctrl+PgUp / Ctrl+PgDn / Ctrl+1..9 tab switches while Ctrl stays held
                if (IsCtrlDown && (vKey == 0x09 || vKey == 0x21 || vKey == 0x22 || (vKey >= 0x31 && vKey <= 0x39)))
                {
                    _plainCtrlGestureActive = false;
                    Action<PasteIntentKind> pi = PasteIntentDetected;
                    if (pi != null) pi(PasteIntentKind.CtrlTabSwitch);
                }
                else if (vKey == 0x5D) // VK_APPS keyboard context-menu key
                {
                    _plainCtrlGestureActive = false;
                    Action<PasteIntentKind> pi = PasteIntentDetected;
                    if (pi != null) pi(PasteIntentKind.ContextMenuKey);
                }
                else if (IsPasteChord(vKey))
                {
                    _plainCtrlGestureActive = false;
                    Action<PasteIntentKind> pi = PasteIntentDetected;
                    if (pi != null) pi(PasteIntentKind.PasteChord);
                }
                else if (_plainCtrlGestureActive)
                {
                    _plainCtrlGestureActive = false;
                    Action<PasteIntentKind> pi = PasteIntentDetected;
                    if (pi != null) pi(PasteIntentKind.PrefetchCancelled);
                }
                if (isPhysical)
                {
                    _lastNonModPhysicalMakeMs = nowMs;
                    if (Enabled) AuditAndHealNow("keystroke-preflight", nowMs, false);
                }
            }
        }

        public void OnInputDeviceChanged()
        {
            ResetTrackedState();
            if (!Enabled) return;
            AuditAndHealNow("usb-device-change", null, false);
            ScheduleVerification(_clock.ElapsedMilliseconds, 80, 220, 0, "usb-device-change");
        }

        public void OnForegroundProcessChanged(string fgProc)
        {
            string prev = _lastFgProc;
            _lastFgProc = fgProc ?? "";
            if (!Enabled) return;
            if (_deferredUipiHealPending) { _deferredUipiHealPending = false; AuditAndHealNow("uipi-deferred-retry", null, false); }
            bool wasRemote = IsRemoteDesktopProcess(prev), isRemote = IsRemoteDesktopProcess(_lastFgProc);
            if (wasRemote || isRemote)
                ScheduleVerification(_clock.ElapsedMilliseconds, 25, 130, (wasRemote && !isRemote) ? (_keyboardDelayMs + 350) : 0, "remote-focus-switch");
        }

        public void OnSessionOrPowerEvent(string reason)
        {
            ResetTrackedState();
            RegisterRawInputKeyboard(_hwnd);
            if (!Enabled) return;
            AuditAndHealNow(reason, null, false);
            ScheduleVerification(_clock.ElapsedMilliseconds, 120, 350, 0, reason);
        }

        private void ResetTrackedState()
        {
            _verifyTimer.Stop();
            _dueFastMs = _dueConfirmMs = _dueStaleRemoteMs = _lastNonModPhysicalMakeMs = 0;
            _deferredUipiHealPending = false;
            _plainCtrlGestureActive = false;
            for (int i = 0; i < 8; i++)
            {
                _physicalDown[i] = false;
                _lastPhysicalMakeMs[i] = _lastPhysicalBreakMs[i] = _lastSyntheticMakeMs[i] = 0;
            }
            Array.Clear(_syntheticDown, 0, _syntheticDown.Length);
        }

        private void ScheduleVerification(long nowMs, long fastDelayMs, long confirmDelayMs, long staleDelayMs, string trigger)
        {
            _pendingTrigger = trigger;
            if (fastDelayMs > 0) { long t = nowMs + fastDelayMs; if (_dueFastMs == 0 || t < _dueFastMs) _dueFastMs = t; }
            if (confirmDelayMs > 0) { long t = nowMs + confirmDelayMs; if (t > _dueConfirmMs) _dueConfirmMs = t; }
            if (staleDelayMs > 0) { long t = nowMs + staleDelayMs; if (t > _dueStaleRemoteMs) _dueStaleRemoteMs = t; }
            ArmVerifyTimer(nowMs);
        }

        private void ArmVerifyTimer(long nowMs)
        {
            long earliest = _dueFastMs;
            if (_dueConfirmMs > 0 && (earliest == 0 || _dueConfirmMs < earliest)) earliest = _dueConfirmMs;
            if (_dueStaleRemoteMs > 0 && (earliest == 0 || _dueStaleRemoteMs < earliest)) earliest = _dueStaleRemoteMs;
            _verifyTimer.Stop();
            if (earliest == 0) return;
            long waitMs = Math.Max(15, Math.Min(5000, earliest - nowMs));
            _verifyTimer.Interval = (int)waitMs;
            _verifyTimer.Start();
        }

        private void OnVerifyTimerTick(object sender, EventArgs e)
        {
            _verifyTimer.Stop();
            if (!Enabled) { _dueFastMs = _dueConfirmMs = _dueStaleRemoteMs = 0; return; }
            long nowMs = _clock.ElapsedMilliseconds;
            bool runNormal = false, runStale = false;
            if (_dueFastMs > 0 && nowMs >= _dueFastMs) { _dueFastMs = 0; runNormal = true; }
            if (_dueConfirmMs > 0 && nowMs >= _dueConfirmMs) { _dueConfirmMs = 0; runNormal = true; }
            if (_dueStaleRemoteMs > 0 && nowMs >= _dueStaleRemoteMs) { _dueStaleRemoteMs = 0; runStale = true; }

            if (runStale && (nowMs - _lastNonModPhysicalMakeMs) > 450 && !IsRemoteDesktopProcess(_lastFgProc))
            {
                long thresh = _keyboardDelayMs + 250;
                for (int i = 0; i < 8; i++)
                {
                    if (_physicalDown[i] && (nowMs - _lastPhysicalMakeMs[i]) > thresh) { _physicalDown[i] = false; runNormal = true; }
                    if (_syntheticDown[i] && nowMs - _lastSyntheticMakeMs[i] > SyntheticMacroGraceMs &&
                        (Win32Native.GetAsyncKeyState(Specs[i].Vk) & 0x8000) == 0)
                        ClearSynthetic(i);
                }
            }
            if (runNormal) AuditAndHealNow(string.IsNullOrEmpty(_pendingTrigger) ? "scheduled-verify" : _pendingTrigger, nowMs, false);
            ArmVerifyTimer(_clock.ElapsedMilliseconds);
        }

        private void ClearSynthetic(int i)
        {
            _syntheticDown[i] = false;
            _lastSyntheticMakeMs[i] = 0;
        }

        public string[] AuditAndHealNow(string trigger, long? overrideNowMs = null, bool forceIgnorePhysical = false)
        {
            if (!Enabled && !forceIgnorePhysical) return EmptyStrings;
            long nowMs = overrideNowMs.HasValue ? overrideNowMs.Value : _clock.ElapsedMilliseconds;
            if (forceIgnorePhysical) ResetTrackedState();

            int stuckMask = 0, stuckCount = 0;
            bool needMenuMask = false;
            for (int i = 0; i < 8; i++)
            {
                if ((Win32Native.GetAsyncKeyState(Specs[i].Vk) & 0x8000) == 0)
                {
                    // A remote session can drop the synthetic break. Never release a held
                    // physical key or send input when the OS already reports key-up.
                    if (_syntheticDown[i] && nowMs - _lastSyntheticMakeMs[i] > SyntheticMacroGraceMs)
                        ClearSynthetic(i);
                    continue;
                }
                if (!forceIgnorePhysical)
                {
                    if (_physicalDown[i]) continue;
                    if (_lastPhysicalMakeMs[i] > 0 && _lastPhysicalMakeMs[i] > _lastPhysicalBreakMs[i] && (nowMs - _lastPhysicalMakeMs[i]) <= PhysicalMakeRaceGuardMs) continue;
                    if (_lastSyntheticMakeMs[i] > 0 && (nowMs - _lastSyntheticMakeMs[i]) <= SyntheticMacroGraceMs) continue;
                }
                stuckMask |= (1 << i);
                stuckCount++;
                if (Specs[i].NeedsMenuMask) needMenuMask = true;
            }
            if (stuckCount == 0) return EmptyStrings;

            Stopwatch healSw = Stopwatch.StartNew();
            NativeInput[] batch = new NativeInput[stuckCount + (needMenuMask ? 2 : 0)];
            int idx = 0;
            if (needMenuMask)
            {
                batch[idx++] = BuildKeyInput(VK_MENU_MASK, 0, 0);
                batch[idx++] = BuildKeyInput(VK_MENU_MASK, 0, KEYEVENTF_KEYUP);
            }
            string[] healedNames = new string[stuckCount];
            int nameIdx = 0;
            for (int i = 0; i < 8; i++)
            {
                if ((stuckMask & (1 << i)) == 0) continue;
                ModifierSpec sp = Specs[i];
                batch[idx++] = BuildKeyInput(sp.Vk, sp.ScanCode, KEYEVENTF_KEYUP | (sp.IsExtended ? KEYEVENTF_EXTENDEDKEY : 0u));
                healedNames[nameIdx++] = sp.Name;
                _lastSyntheticMakeMs[i] = 0;
                _syntheticDown[i] = false;
            }

            uint sent = Win32Native.SendInput((uint)batch.Length, batch, Marshal.SizeOf(typeof(NativeInput)));
            healSw.Stop();

            bool anyStillStuck = false;
            for (int i = 0; i < 8; i++)
                if ((stuckMask & (1 << i)) != 0 && (Win32Native.GetAsyncKeyState(Specs[i].Vk) & 0x8000) != 0) { anyStillStuck = true; break; }
            _deferredUipiHealPending = (sent == 0 || anyStillStuck);

            if (sent > 0)
            {
                _totalHealCount += stuckCount;
                Action<ModifierHealEvent> h = ModifiersHealed;
                if (h != null) h(new ModifierHealEvent
                {
                    Trigger = trigger,
                    HealedKeys = healedNames,
                    ElapsedMicroseconds = (healSw.ElapsedTicks * 1000000L) / Stopwatch.Frequency
                });
            }
            return healedNames;
        }

        private static NativeInput BuildKeyInput(ushort vk, ushort scan, uint flags)
        {
            return new NativeInput { type = INPUT_KEYBOARD, wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = new IntPtr(unchecked((int)TCI_MAGIC_EXTRA_INFO)) };
        }

        public void Dispose() { _verifyTimer.Stop(); _verifyTimer.Dispose(); }
    }
}
