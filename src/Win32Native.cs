using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace TableClipImg
{
    /// <summary>
    /// Shared Win32 P/Invoke, Clipboard HGLOBAL, OLE COM, GDI, and Raw Input primitives.
    /// Single source of truth eliminating duplicate DllImport blocks across the codebase.
    /// </summary>
    internal static class Win32Native
    {
        public const uint GMEM_MOVEABLE = 0x0002;
        public const uint GMEM_ZEROINIT = 0x0040;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint TYMED_HGLOBAL = 1;
        public const uint TYMED_ISTREAM = 4;
        public const uint DVASPECT_CONTENT = 1;
        public const int SRCCOPY = 0x00CC0020;
        public const uint BI_RGB = 0;
        public const uint DIB_RGB_COLORS = 0;
        public const uint WDA_NONE = 0x00000000;
        public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
        public const uint WM_MOUSEWHEEL = 0x020A;
        public const int WM_MOUSEACTIVATE = 0x0021;
        public const int MA_NOACTIVATE = 3;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        public static readonly byte[] ZeroDwordBytes = new byte[4] { 0, 0, 0, 0 };
        public static readonly byte[] OneDwordBytes = new byte[4] { 1, 0, 0, 0 };

        [StructLayout(LayoutKind.Sequential)]
        public struct RawFormatEtc
        {
            public ushort cfFormat;
            public IntPtr ptd;
            public uint dwAspect;
            public int lindex;
            public uint tymed;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RawStgMedium
        {
            public uint tymed;
            public IntPtr unionmember;
            public IntPtr pUnkForRelease;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate int DataObjectGetDataDelegate(IntPtr thisPtr, ref RawFormatEtc formatEtc, out RawStgMedium medium);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate int StreamReadDelegate(IntPtr thisPtr, IntPtr pv, uint cb, out uint pcbRead);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate int StreamSeekDelegate(IntPtr thisPtr, long offset, uint origin, out ulong newPosition);

        // OLE can hand out the stream at the end of the provider's last write.
        // Sequential providers can reject Seek and must still be read normally.
        internal static bool RewindClipboardStream(IntPtr stream, IntPtr vtable)
        {
            var seek = (StreamSeekDelegate)Marshal.GetDelegateForFunctionPointer(
                Marshal.ReadIntPtr(vtable, 5 * IntPtr.Size), typeof(StreamSeekDelegate));
            ulong position;
            return seek(stream, 0L, 0, out position) < 0 || position == 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RawInputDevice
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        // --- User32 Clipboard & Window ---
        [DllImport("user32.dll", SetLastError = true)] public static extern bool AddClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] public static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool OpenClipboard(IntPtr hWndNewOwner);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool CloseClipboard();
        [DllImport("user32.dll", SetLastError = true)] public static extern bool EmptyClipboard();
        [DllImport("user32.dll")] public static extern uint EnumClipboardFormats(uint format);
        [DllImport("user32.dll")] public static extern int CountClipboardFormats();
        [DllImport("user32.dll")] public static extern IntPtr GetClipboardData(uint uFormat);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern uint RegisterClipboardFormat(string lpszFormat);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClipboardFormatName(uint format, StringBuilder lpszFormatName, int cchMaxCount);
        [DllImport("user32.dll")] public static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int InternalGetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterRawInputDevices([In] RawInputDevice[] pRawInputDevices, uint uiNumDevices, uint cbSize);
        [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint nInputs, [In] ModifierKeyGuard.NativeInput[] pInputs, int cbSize);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT Point);
        [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] public static extern IntPtr ChildWindowFromPointEx(IntPtr hwndParent, POINT pt, uint uFlags);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);

        // --- Kernel32 Global Memory & Process ---
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr GlobalFree(IntPtr hMem);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr GlobalLock(IntPtr hMem);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GlobalUnlock(IntPtr hMem);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern UIntPtr GlobalSize(IntPtr hMem);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(IntPtr hObject);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        // --- OLE32 & Shell32 ---
        [DllImport("ole32.dll")] public static extern int OleInitialize(IntPtr pvReserved);
        [DllImport("ole32.dll")] public static extern void OleUninitialize();
        [DllImport("ole32.dll")] public static extern int OleGetClipboard(out IntPtr ppDataObj);
        [DllImport("ole32.dll")] public static extern void ReleaseStgMedium(ref RawStgMedium pmedium);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern uint DragQueryFile(IntPtr hDrop, uint iFile, StringBuilder lpszFile, uint cch);

        // --- GDI32 ---
        [DllImport("gdi32.dll", SetLastError = true)] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll", SetLastError = true)] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll", SetLastError = true)] public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);
        [DllImport("gdi32.dll", SetLastError = true)] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
        [DllImport("gdi32.dll", SetLastError = true)] public static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll", SetLastError = true)] public static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);
        [DllImport("gdi32.dll")] public static extern bool GdiFlush();

        // --- Shared Helpers ---
        public static bool OpenClipboardRetry(IntPtr hwnd, int retries, int delayMs)
        {
            for (int i = 0; i < retries; i++)
            {
                if (OpenClipboard(hwnd)) return true;
                if (i + 1 < retries && delayMs > 0) Thread.Sleep(delayMs);
            }
            return false;
        }

        public static byte[] TryReadClipboardHGlobalBytes(uint format, ulong maxBytes = 32UL * 1024UL * 1024UL)
        {
            try
            {
                IntPtr hData = GetClipboardData(format);
                if (hData == IntPtr.Zero) return null;
                ulong size = GlobalSize(hData).ToUInt64();
                if (size == 0 || size > maxBytes) return null;
                IntPtr ptr = GlobalLock(hData);
                if (ptr == IntPtr.Zero) return null;
                try
                {
                    byte[] buf = new byte[(int)size];
                    Marshal.Copy(ptr, buf, 0, (int)size);
                    return buf;
                }
                finally { GlobalUnlock(hData); }
            }
            catch { return null; }
        }

        private static IntPtr AllocateClipboardBytes(byte[] data)
        {
            if (data == null || data.Length == 0) return IntPtr.Zero;
            IntPtr hMem = GlobalAlloc(GMEM_MOVEABLE | GMEM_ZEROINIT, (UIntPtr)data.Length);
            if (hMem == IntPtr.Zero) return IntPtr.Zero;
            IntPtr ptr = GlobalLock(hMem);
            if (ptr == IntPtr.Zero) { GlobalFree(hMem); return IntPtr.Zero; }
            try { Marshal.Copy(data, 0, ptr, data.Length); }
            finally { GlobalUnlock(hMem); }
            return hMem;
        }

        public static bool SetBytesToClipboard(uint format, byte[] data)
        {
            if (format == 0) return false;
            IntPtr hMem = AllocateClipboardBytes(data);
            if (hMem == IntPtr.Zero) return false;
            if (SetClipboardData(format, hMem) == IntPtr.Zero)
            {
                GlobalFree(hMem);
                return false;
            }
            return true;
        }

        // Caller owns the open clipboard and a fresh list. Prepare all handles before destroying
        // the source. SetClipboardData transfers ownership only for the handles it accepts.
        internal static ClipboardWriteStatus ReplaceOpenClipboard(List<ClipboardEntry> entries, bool shield,
            Func<bool> stillValid = null, bool optionalAfterFirst = false, uint expectedSequence = 0)
        {
            if (entries.Count == 0) return ClipboardWriteStatus.Failed;
            if (shield)
            {
                if (NativeClipboard.CF_EXCLUDE_MONITOR != 0) entries.Add(new ClipboardEntry { Format = NativeClipboard.CF_EXCLUDE_MONITOR, Data = ZeroDwordBytes });
                if (NativeClipboard.CF_CAN_INCLUDE_HISTORY != 0) entries.Add(new ClipboardEntry { Format = NativeClipboard.CF_CAN_INCLUDE_HISTORY, Data = ZeroDwordBytes });
                if (NativeClipboard.CF_CAN_UPLOAD_CLOUD != 0) entries.Add(new ClipboardEntry { Format = NativeClipboard.CF_CAN_UPLOAD_CLOUD, Data = ZeroDwordBytes });
            }
            var handles = new IntPtr[entries.Count];
            try
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i] == null || entries[i].Format == 0) return ClipboardWriteStatus.Failed;
                    handles[i] = AllocateClipboardBytes(entries[i].Data);
                    if (handles[i] == IntPtr.Zero) return ClipboardWriteStatus.Failed;
                }
                if (stillValid != null && !stillValid()) return ClipboardWriteStatus.TargetChanged;
                if (expectedSequence != 0 && GetClipboardSequenceNumber() != expectedSequence) return ClipboardWriteStatus.SequenceMismatch;
                if (!EmptyClipboard()) return ClipboardWriteStatus.Failed;
                bool complete = true;
                for (int i = 0; i < entries.Count; i++)
                {
                    if (SetClipboardData(entries[i].Format, handles[i]) != IntPtr.Zero) handles[i] = IntPtr.Zero;
                    else if (i == 0) return ClipboardWriteStatus.Failed;
                    else if (!optionalAfterFirst) complete = false;
                }
                return complete ? ClipboardWriteStatus.Success : ClipboardWriteStatus.Failed;
            }
            finally
            {
                for (int i = 0; i < handles.Length; i++)
                    if (handles[i] != IntPtr.Zero) GlobalFree(handles[i]);
            }
        }

        public static void WriteMonitorExclusionShield()
        {
            if (NativeClipboard.CF_EXCLUDE_MONITOR != 0) SetBytesToClipboard(NativeClipboard.CF_EXCLUDE_MONITOR, ZeroDwordBytes);
            if (NativeClipboard.CF_CAN_INCLUDE_HISTORY != 0) SetBytesToClipboard(NativeClipboard.CF_CAN_INCLUDE_HISTORY, ZeroDwordBytes);
            if (NativeClipboard.CF_CAN_UPLOAD_CLOUD != 0) SetBytesToClipboard(NativeClipboard.CF_CAN_UPLOAD_CLOUD, ZeroDwordBytes);
        }

        public static uint[] RegisterFormatList(params string[] names)
        {
            List<uint> ids = new List<uint>(names.Length);
            for (int i = 0; i < names.Length; i++)
            {
                uint id = RegisterClipboardFormat(names[i]);
                if (id != 0) ids.Add(id);
            }
            return ids.ToArray();
        }

        public static bool AnyFormatAvailable(uint[] formatIds)
        {
            for (int i = 0; i < formatIds.Length; i++)
                if (IsClipboardFormatAvailable(formatIds[i])) return true;
            return false;
        }

        public static byte[] BuildDropFilesPayload(IList<string> filePaths)
        {
            if (filePaths == null || filePaths.Count == 0) throw new ArgumentException("filePaths empty");
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < filePaths.Count; i++) sb.Append(filePaths[i]).Append('\0');
            sb.Append('\0');
            byte[] pathBytes = Encoding.Unicode.GetBytes(sb.ToString());
            byte[] buf = new byte[20 + pathBytes.Length];
            buf[0] = 20; // pFiles = 20
            buf[16] = 1; // fWide = TRUE
            Buffer.BlockCopy(pathBytes, 0, buf, 20, pathBytes.Length);
            return buf;
        }

        public static List<string> ReadDropFilesFromHGlobal(IntPtr hDrop, uint maxFiles = 200)
        {
            var paths = new List<string>();
            if (hDrop == IntPtr.Zero) return paths;
            uint count = DragQueryFile(hDrop, 0xFFFFFFFFu, null, 0);
            if (count == 0 || count > maxFiles) return paths;
            for (uint i = 0; i < count; i++)
            {
                uint len = DragQueryFile(hDrop, i, null, 0);
                if (len == 0 || len > 4096) return new List<string>();
                StringBuilder sb = new StringBuilder((int)len + 2);
                if (DragQueryFile(hDrop, i, sb, (uint)sb.Capacity) != len || sb.Length != len)
                    return new List<string>();
                paths.Add(sb.ToString());
            }
            return paths;
        }

        public static byte[] BuildSingleDropFilesPayload(string filePath)
        {
            return BuildDropFilesPayload(new string[] { filePath });
        }

        public static uint ReadUInt32LE(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        public static int ReadInt32LE(byte[] b, int o) { return unchecked((int)ReadUInt32LE(b, o)); }

        public static void WriteUInt32LE(byte[] b, int o, uint v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
            b[o + 2] = (byte)((v >> 16) & 0xFF);
            b[o + 3] = (byte)((v >> 24) & 0xFF);
        }

        public static void WriteInt32LE(byte[] b, int o, int v) { WriteUInt32LE(b, o, unchecked((uint)v)); }

        public static void WriteInt16LE(byte[] b, int o, short v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
        }

        public static string DecodeUtf8OrUtf16(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "";
            int probe = Math.Min(bytes.Length, 20), zeroOdd = 0;
            for (int i = 1; i < probe; i += 2) if (bytes[i] == 0) zeroOdd++;
            string s = (probe >= 4 && zeroOdd >= (probe / 4))
                ? Encoding.Unicode.GetString(bytes)
                : Encoding.UTF8.GetString(bytes);
            int z = s.IndexOf('\0');
            return z >= 0 ? s.Substring(0, z) : s;
        }
    }
}
