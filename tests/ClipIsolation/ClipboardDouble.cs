using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace TableClipImg
{
    // Only these temporary compilations replace Win32 imports. HGLOBAL allocation/transfer stays real.
    internal static partial class Win32Native
    {
        static readonly List<string> names = new List<string>();
        static readonly Dictionary<uint, IntPtr> data = new Dictionary<uint, IntPtr>();
        static IntPtr opened;
        public static IntPtr Owner;
        public static uint Seq = 1, ReadFailure;
        public static int EmptyCalls, OpenCalls, Reads;
        public static Action AtOpen, AtClose, AtRead;
        public static bool Busy;
        public static int FailAlloc, FailSet, OwnedBlocks;
        public static IntPtr GlobalAlloc(uint flags, UIntPtr bytes)
        {
            if (FailAlloc > 0 && --FailAlloc == 0) return IntPtr.Zero;
            IntPtr ptr = NativeGlobalAlloc(flags, bytes);
            if (ptr != IntPtr.Zero) OwnedBlocks++;
            return ptr;
        }
        public static IntPtr GlobalFree(IntPtr ptr)
        {
            IntPtr result = NativeGlobalFree(ptr);
            if (ptr != IntPtr.Zero && result == IntPtr.Zero) OwnedBlocks--;
            return result;
        }
        public static uint RegisterClipboardFormat(string name)
        {
            int index = names.IndexOf(name);
            if (index < 0) { index = names.Count; names.Add(name); }
            return 0xc000u + (uint)index;
        }
        public static int GetClipboardFormatName(uint format, StringBuilder dest, int max)
        {
            return dest.Append(names[(int)format - 0xc000]).Length;
        }
        public static void Reset()
        {
            foreach (IntPtr h in data.Values) GlobalFree(h);
            data.Clear(); Seq++; ReadFailure = 0; Busy = false;
            AtOpen = AtClose = AtRead = null; Owner = IntPtr.Zero;
            Source = null; OleGets = 0;
            EmptyCalls = OpenCalls = Reads = FailAlloc = FailSet = 0;
            if (OwnedBlocks != 0) throw new InvalidOperationException("unreleased HGLOBAL: " + OwnedBlocks);
        }
        public static uint GetClipboardSequenceNumber() { return Seq; }
        public static IntPtr GetClipboardOwner() { return Owner; }
        public static IntPtr GetForegroundWindow() { return IntPtr.Zero; }
        public static uint GetWindowThreadProcessId(IntPtr h, out uint pid) { pid = 0; return 0; }
        public static int InternalGetWindowText(IntPtr h, StringBuilder s, int max) { return 0; }
        public static bool OpenClipboard(IntPtr h)
        {
            OpenCalls++;
            if (Busy) return false;
            if (AtOpen != null) { Action a = AtOpen; AtOpen = null; a(); }
            opened = h;
            return true;
        }
        public static bool CloseClipboard()
        {
            if (AtClose != null) { Action a = AtClose; AtClose = null; a(); }
            return true;
        }
        public static bool EmptyClipboard()
        {
            foreach (IntPtr h in data.Values) GlobalFree(h);
            data.Clear(); EmptyCalls++; Owner = opened; Seq++;
            return true;
        }
        public static bool IsClipboardFormatAvailable(uint fmt) { return data.ContainsKey(fmt); }
        public static int CountClipboardFormats() { return data.Count; }
        public static uint EnumClipboardFormats(uint prev)
        {
            bool take = prev == 0;
            foreach (uint key in data.Keys) { if (take) return key; take = key == prev; }
            return 0;
        }
        public static IntPtr GetClipboardData(uint fmt)
        {
            Reads++;
            if (AtRead != null) { Action a=AtRead; AtRead=null; a(); }
            IntPtr h;
            return fmt != ReadFailure && data.TryGetValue(fmt, out h) ? h : IntPtr.Zero;
        }
        public static IntPtr SetClipboardData(uint fmt, IntPtr h)
        {
            if (FailSet > 0 && --FailSet == 0) return IntPtr.Zero;
            if (data.ContainsKey(fmt)) GlobalFree(data[fmt]);
            data[fmt] = h; Seq++;
            return h;
        }
        public static void ReleaseStgMedium(ref RawStgMedium x)
        {
            if (x.tymed == TYMED_ISTREAM) { Marshal.Release(x.unionmember); return; }
            if (x.tymed != TYMED_HGLOBAL) throw new NotSupportedException();
            GlobalFree(x.unionmember);
        }
        public static bool AddClipboardFormatListener(IntPtr h) { throw new NotSupportedException(); }
        public static bool RemoveClipboardFormatListener(IntPtr h) { throw new NotSupportedException(); }
        public static bool RegisterHotKey(IntPtr h, int id, uint m, uint k) { throw new NotSupportedException(); }
        public static bool UnregisterHotKey(IntPtr h, int id) { throw new NotSupportedException(); }
        public static System.Runtime.InteropServices.ComTypes.IDataObject Source;
        public static int OleGets;
        public static int OleInitialize(IntPtr p) { return 0; }
        public static void OleUninitialize() { }
        public static int OleGetClipboard(out IntPtr p)
        {
            OleGets++;
            p = Source == null ? IntPtr.Zero : Marshal.GetComInterfaceForObject(Source, typeof(System.Runtime.InteropServices.ComTypes.IDataObject));
            return p == IntPtr.Zero ? unchecked((int)0x800401d0) : 0;
        }
        public static uint DragQueryFile(IntPtr h, uint i, StringBuilder s, uint count)
        {
            if (h == IntPtr.Zero) return 0;
            IntPtr p = GlobalLock(h);
            try
            {
                int size = checked((int)GlobalSize(h).ToUInt64());
                if (size < 24 || Marshal.ReadInt32(p) != 20 || Marshal.ReadInt32(p,16) != 1) return 0;
                string[] paths = Marshal.PtrToStringUni(IntPtr.Add(p,20), (size-20)/2)
                    .Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
                if (i == uint.MaxValue) return (uint)paths.Length;
                if (i >= paths.Length) return 0;
                if (s != null && count > paths[i].Length) s.Append(paths[i]);
                return (uint)paths[i].Length;
            }
            finally { GlobalUnlock(h); }
        }
    }
}
