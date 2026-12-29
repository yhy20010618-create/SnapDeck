using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;
using Rect = System.Windows.Rect;

namespace TableClipImg
{
    // Raw Input is passive: the receiving application can read the clipboard before WM_INPUT is dispatched.
    // For a remote table or a verified repeat file, observe the next key after Ctrl/Shift or the click inside an open popup
    // before delivery. Never swallow, synthesize or replay input. No hook remains installed at idle.
    internal sealed class RemotePasteInput : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
        private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202;
        private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern int GetMessageTime();
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);

        [StructLayout(LayoutKind.Sequential)]
        private struct MenuBarInfo
        {
            public int Size, Left, Top, Right, Bottom;
            public IntPtr Menu, Window;
            public uint Flags;
        }

        [DllImport("user32.dll")] private static extern bool GetMenuBarInfo(IntPtr hwnd, int obj, int item, ref MenuBarInfo info);
        [DllImport("user32.dll")] private static extern int MenuItemFromPoint(IntPtr hwnd, IntPtr menu, Win32Native.POINT point);
        [DllImport("user32.dll")] private static extern uint GetMenuState(IntPtr menu, uint item, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetMenuString(IntPtr menu, uint item, StringBuilder text, int size, uint flags);

        private readonly Timer _expiry = new Timer();
        private readonly HookProc _keyboard, _mouse;
        private readonly ModifierKeyGuard _guard;
        private readonly TableProjectionCoordinator _projection;
        private IntPtr _hook, _popup, _pressedWindow;
        private ForegroundWindowInfo _target;
        private uint _seq;
        private int? _observedChordTime;
        private int _nativeItem = -1;
        private Task<Rect> _customItem;
        private Action _filePaste;

        internal RemotePasteInput(ModifierKeyGuard guard, TableProjectionCoordinator projection)
        {
            _guard = guard;
            _projection = projection;
            _keyboard = OnKeyboard;
            _mouse = OnMouse;
            _expiry.Tick += delegate { Cancel(); };
        }

        internal void Arm(IntPtr popup)
        {
            Cancel();
            if (!_projection.IsRemoteTable || (_projection.ActiveCache != null && _projection.ActiveCache.IsCurrentlyPureImage)) return;
            ForegroundWindowInfo target = NativeClipboard.GetCurrentForegroundWindowInfo();
            if (target.ProcessId == 0 || !NativeClipboard.ShouldProjectPureImageForTarget(target.ProcessName, target.WindowTitle)) return;
            uint seq = NativeClipboard.GetClipboardSequenceNumber();
            if (seq == 0) return;
            ArmGesture(seq, target, popup);
        }

        internal void ArmFile(uint seq, ForegroundWindowInfo target, IntPtr popup, Action paste)
        {
            Cancel();
            if (seq == 0 || target.ProcessId == 0 || paste == null) return;
            _filePaste = paste;
            ArmGesture(seq, target, popup);
        }

        private void ArmGesture(uint seq, ForegroundWindowInfo target, IntPtr popup)
        {
            bool menu = popup != IntPtr.Zero;
            if (menu && !InProcess(popup, target.ProcessId)) { Cancel(); return; }
            BeginGesture(seq, target, popup);
            _hook = SetWindowsHookEx(menu ? WH_MOUSE_LL : WH_KEYBOARD_LL, menu ? _mouse : _keyboard, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero) { Cancel(); return; }
            _expiry.Interval = menu ? 30000 : 1500;
            _expiry.Start();
        }

        internal void BeginGesture(uint seq, ForegroundWindowInfo target, IntPtr popup)
        {
            _target = target;
            _seq = seq;
            _popup = popup;
        }

        internal void CompleteMenuClick(bool paste)
        {
            bool active = _popup != IntPtr.Zero;
            Action file = _filePaste;
            Cancel();
            if (file != null) { if (active && paste) file(); return; }
            if (active && paste) _projection.HandleRemoteCommand(_seq, _target, ProjectionTrigger.MenuPasteCommand);
        }

        internal void CompleteKey(int key, int time)
        {
            Action file = _filePaste;
            Cancel();
            if (!_guard.IsPasteChord(key)) return;
            if (file != null) { file(); return; }
            _observedChordTime = time;
            _projection.HandleRemoteCommand(_seq, _target, ProjectionTrigger.PasteKeyIntent);
        }

        // The same physical key can also produce WM_INPUT. Do not reauthorize a delayed packet
        // against another foreground window or refresh the deadline after a busy first attempt.
        internal bool ConsumeObservedChord(int? messageTime = null)
        {
            int? observed = _observedChordTime;
            _observedChordTime = null;
            return observed.HasValue && observed.Value == (messageTime ?? GetMessageTime());
        }

        private static bool InProcess(IntPtr window, uint processId)
        {
            uint pid;
            return window != IntPtr.Zero && Win32Native.GetWindowThreadProcessId(window, out pid) != 0 && pid == processId;
        }

        internal void EndMenu(IntPtr popup)
        {
            if (_popup != IntPtr.Zero && (_popup == popup || popup == IntPtr.Zero)) Cancel();
        }

        internal void Cancel()
        {
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            _hook = _popup = _pressedWindow = IntPtr.Zero;
            _filePaste = null;
            _nativeItem = -1;
            _customItem = null;
            _expiry.Stop();
        }

        public void Dispose() { Cancel(); _expiry.Dispose(); }

        private IntPtr OnKeyboard(int code, IntPtr message, IntPtr data)
        {
            try
            {
                if (code == 0 && _hook != IntPtr.Zero && _popup == IntPtr.Zero)
                {
                    int key = Marshal.ReadInt32(data);
                    bool modifier = key >= 0xA0 && key <= 0xA3;
                    if (message.ToInt32() == WM_KEYUP && modifier) Cancel();
                    else if (message.ToInt32() == WM_KEYDOWN && !modifier)
                        CompleteKey(key, Marshal.ReadInt32(data, 12)); // KBDLLHOOKSTRUCT.time
                }
            }
            catch { Cancel(); }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
        {
            try
            {
                int msg = message.ToInt32();
                if (code == 0 && _popup != IntPtr.Zero && (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP))
                {
                    Win32Native.POINT point = new Win32Native.POINT { X = Marshal.ReadInt32(data), Y = Marshal.ReadInt32(data, 4) };
                    IntPtr window = Win32Native.WindowFromPoint(point);
                    if (!InProcess(window, _target.ProcessId) || (_popup != _target.Hwnd && window != _popup)) Cancel();
                    else if (msg == WM_LBUTTONDOWN)
                    {
                        _pressedWindow = window;
                        _nativeItem = NativePasteItem(window, point);
                        if (_nativeItem == -1)
                        {
                            // One bounded, off-UI-thread hit test for custom menus. Never walk a browser document.
                            uint pid = _target.ProcessId;
                            _customItem = Task.Run(delegate { return CustomPasteBounds(point, pid); });
                        }
                    }
                    else
                    {
                        bool paste = window == _pressedWindow && (_nativeItem >= 0
                            ? NativePasteItem(window, point) == _nativeItem
                            : _customItem != null && _customItem.Wait(16) && _customItem.Result.Contains(point.X, point.Y));
                        CompleteMenuClick(paste);
                    }
                }
            }
            catch { Cancel(); }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        // Match the whole command, allowing mnemonic and shortcut decorations but not "Paste as text" etc.
        internal static bool IsPasteLabel(string name)
        {
            return !string.IsNullOrEmpty(name) && Regex.IsMatch(name.Replace("&", "").Trim(),
                @"^(?:粘贴|黏贴|貼上|贴上|粘貼|Paste)(?:\s*[(（][PV][)）])?(?:\s+(?:Ctrl\s*\+\s*V|Shift\s*\+\s*Insert))?$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static int NativePasteItem(IntPtr window, Win32Native.POINT point)
        {
            MenuBarInfo info = new MenuBarInfo { Size = Marshal.SizeOf(typeof(MenuBarInfo)) };
            if (!GetMenuBarInfo(window, -4 /* OBJID_CLIENT */, 0, ref info) || info.Menu == IntPtr.Zero) return -1;
            int index = MenuItemFromPoint(IntPtr.Zero, info.Menu, point);
            return index >= 0 && IsNativePasteItem(info.Menu, (uint)index) ? index : -2;
        }

        internal static bool IsNativePasteItem(IntPtr menu, uint index)
        {
            const uint byPosition = 0x400, disabledOrSubmenu = 0x1 | 0x2 | 0x10;
            if ((GetMenuState(menu, index, byPosition) & disabledOrSubmenu) != 0) return false;
            StringBuilder text = new StringBuilder(128);
            return GetMenuString(menu, index, text, text.Capacity, byPosition) > 0 && IsPasteLabel(text.ToString());
        }

        private static Rect CustomPasteBounds(Win32Native.POINT point, uint pid)
        {
            try
            {
                AutomationElement item = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
                for (int i = 0; item != null && i < 3; i++, item = TreeWalker.ControlViewWalker.GetParent(item))
                {
                    var info = item.Current;
                    if (info.ProcessId != pid) break;
                    if (info.ControlType != ControlType.MenuItem) continue;
                    if (info.IsEnabled && !info.IsOffscreen && IsPasteLabel(info.Name) && info.BoundingRectangle.Contains(point.X, point.Y))
                        return info.BoundingRectangle;
                    break;
                }
            }
            catch { } // Menu closed, inaccessible or unsupported. Leave the original clipboard intact.
            return Rect.Empty;
        }
    }
}
