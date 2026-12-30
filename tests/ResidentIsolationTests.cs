#if SNAPDECK_RESIDENT_ISOLATION
// Run with python tests/run-resident-isolation.py. No app startup or desktop input.
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Foundation;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;

namespace TableClipImg
{
    internal sealed class ResidentMonitor
    {
        internal static Rectangle Area = new Rectangle(-1920, -480, 1920, 1040);
        internal Rectangle WorkingArea { get { return Area; } }
        internal static ResidentMonitor FromPoint(Point p) { return new ResidentMonitor(); }
        internal static ResidentMonitor FromRectangle(Rectangle r) { return new ResidentMonitor(); }
        internal static ResidentMonitor FromControl(Control c) { return new ResidentMonitor(); }
    }

    internal static class ResidentFakes
    {
        internal static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
        internal static readonly string MutexName = "SnapDeckTest_" + Guid.NewGuid().ToString("N");
        internal static int KillAttempts, CancelCalls, Writes, Downloads, Sent;
        internal static bool PackReady = true;
        internal static OcrOverlayForm Window;
        internal static Size WorkSize;
        internal static Bitmap Work(int width, int height)
        {
            WorkSize = new Size(width, height);
            throw new OperationCanceledException();
        }
        internal static bool WriteOK = true, KeyHeld, FailShow;
        internal static string LastStatus, Notice, Written, Foreground = "notepad";
        internal static float Dpi = 1f;
        internal static uint Sequence { get { return Win32Native.Seq; } set { Win32Native.Seq = value; } }
        internal static bool VirtualFile, Guest;
        internal static string LinkEndpoint;
        internal static IntPtr FileOwner = new IntPtr(71);
        internal static IntPtr ForegroundHandle = (IntPtr)77;
        internal static ForegroundWindowInfo WindowInfo()
        {
            return new ForegroundWindowInfo { Hwnd=ForegroundHandle, ProcessId=3, ProcessName=Foreground };
        }
        internal static Action OnEdit;
        internal static readonly ManualResetEventSlim Started = new ManualResetEventSlim();
        internal static readonly ManualResetEventSlim Release = new ManualResetEventSlim();
        internal static void Cleanup(int pid, string path) { }
        internal static void Message(string s, string title, MessageBoxButtons b, MessageBoxIcon i) { }
        internal static short KeyState(int vk) { return (short)(vk == 0xa2 && KeyHeld ? -32768 : 0); }
        internal static uint Input(uint n, ModifierKeyGuard.NativeInput[] keys, int bytes)
        { Sent++; KeyHeld = false; return n; }
        internal static bool RegisterRaw(Win32Native.RawInputDevice[] r, uint n, uint size) { return true; }
        internal static int ToastCount;
        internal static void Toast(string text, Point p, Color? c = null) { ToastCount++; Notice = text; }
        internal static bool CopyWhileOpening;
        internal static int DispatchCalls, DropWriteCalls, DropEmptyCalls, DropBusyRemaining, PptUnpackCalls;
        internal static List<string> PublishedDropPaths;
        internal static Func<bool, Func<bool>, Action, int, int, string, bool, bool, bool, bool, List<RemoteFilePasteBridge.LocalOutgoingPathExpectation>, uint, Task<RemoteVirtualFileDispatchResult>> OnDispatchVirtualFile;
        internal static uint OwnedSequence() { return PublishedDropPaths != null ? Sequence : 0u; }
        internal static Action BeforePptOpen;
        internal static PptUnpackResult CompletePptUnpack(IntPtr h, PptDecodedPacket pkt, Stopwatch sw, uint expectedSeq, Func<bool> beforeEmptyCheck = null)
        {
            if (expectedSeq != 0 && Sequence != expectedSeq) return new PptUnpackResult { Error = "write-clipboard-failed" };
            if (beforeEmptyCheck != null && !beforeEmptyCheck()) return new PptUnpackResult { Error = "target-changed" };
            Action hook = BeforePptOpen;
            if (hook != null) { BeforePptOpen = null; hook(); }
            if (expectedSeq != 0 && Sequence != expectedSeq) return new PptUnpackResult { Error = "write-clipboard-failed" };
            if (beforeEmptyCheck != null && !beforeEmptyCheck()) return new PptUnpackResult { Error = "target-changed" };
            PptUnpackCalls++;
            VirtualFile = false;
            return new PptUnpackResult { Handled = true, NewSequence = ++Sequence, DecodedPacket = pkt, SummaryKind = "PPT矢量元素", FormatCount = 1, RawBytes = 60, ElapsedMs = 1 };
        }
        internal static Task<RemoteVirtualFileDispatchResult> DispatchVirtualFile(
            bool requirePptOnly, Func<bool> isCancelled, Action onSlow, int totalTimeoutMs, int stallTimeoutMs,
            string overrideDropRoot, bool allowNormal, bool bypassOutgoing, bool checkActiveOutgoing,
            bool singleAttemptFileMgrProbe, List<RemoteFilePasteBridge.LocalOutgoingPathExpectation> bounceCandidates, uint expectedSeq)
        {
            DispatchCalls++;
            if (OnDispatchVirtualFile != null)
                return OnDispatchVirtualFile(requirePptOnly, isCancelled, onSlow, totalTimeoutMs, stallTimeoutMs,
                    overrideDropRoot, allowNormal, bypassOutgoing, checkActiveOutgoing, singleAttemptFileMgrProbe, bounceCandidates, expectedSeq);
            return Task.FromResult(new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.Failed, Error = "mock-unused" });
        }
        internal static ClipboardWriteStatus WriteDropFiles(IntPtr h, IList<string> paths, uint expectedSeq, out uint newSeq, Func<bool> preWriteGuard = null)
        {
            newSeq = 0;
            if (expectedSeq != 0 && Sequence != expectedSeq) return ClipboardWriteStatus.SequenceMismatch;
            if (preWriteGuard != null && !preWriteGuard()) return ClipboardWriteStatus.TargetChanged;
            if (DropBusyRemaining > 0) { DropBusyRemaining--; return ClipboardWriteStatus.ClipboardBusy; }
            DropEmptyCalls++;
            DropWriteCalls++;
            PublishedDropPaths = paths != null ? new List<string>(paths) : new List<string>();
            VirtualFile = false;
            newSeq = ++Sequence;
            return ClipboardWriteStatus.Success;
        }
        internal static void ResetDropSimulation()
        {
            DispatchCalls = DropWriteCalls = DropEmptyCalls = DropBusyRemaining = PptUnpackCalls = 0;
            PublishedDropPaths = null;
            OnDispatchVirtualFile = null;
            BeforePptOpen = null;
        }
        internal static bool Write(IntPtr h, string text, out uint seq, uint expectedSequence = 0)
        {
            if (CopyWhileOpening) { CopyWhileOpening = false; Sequence++; }
            if (expectedSequence != 0 && Sequence != expectedSequence) { seq = 0; return false; }
            Writes++; Written = text;
            seq = WriteOK ? ++Sequence : 0;
            return WriteOK;
        }
        internal static bool CopyImage(IntPtr h, Bitmap b, out uint seq, bool transfer = false) { return Write(h, "image", out seq); }
        internal static Bitmap Edit(Bitmap b, bool large, out bool pin)
        {
            pin = false;
            Bitmap result = (Bitmap)b.Clone();
            OnEdit();
            return result;
        }
        internal static void ShowPin(PinWindowForm pin) { if (FailShow) throw new InvalidOperationException("show"); }
        internal static OcrPackInstallResult Download(CancellationToken token)
        {
            Interlocked.Increment(ref Downloads);
            Started.Set();
            if (!Release.Wait(5000)) throw new TimeoutException();
            ResidentIsolationTests.Call(typeof(OcrPackManager), "BroadcastProgress", OcrPackDownloadStage.Ready, 1L, 1L, 100, "ready");
            return new OcrPackInstallResult { Success = !token.IsCancellationRequested };
        }
        internal static OcrRecognitionResult Recognize(Bitmap image)
        {
            int tag = image.Width;
            if (tag == 31) { Started.Set(); if (!Release.Wait(5000)) throw new TimeoutException(); }
            if (tag == 33) return new OcrRecognitionResult { ErrorMessage = "test engine error" };
            if (tag == 34) return new OcrRecognitionResult { MissingLanguagePack = true };
            return new OcrRecognitionResult { Success = true, FullText = tag == 35 ? "" : tag + "字" };
        }
    }

    public static class ResidentIsolationTests
    {
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        static int failures, total;
        static void Check(bool ok, string msg) { if (!ok) throw new Exception(msg); }
        static void Test(string id, Action run)
        {
            ++total;
            try { run(); Console.WriteLine("PASS " + id); }
            catch (Exception e) { ++failures; Console.WriteLine("FAIL " + id + " | " + e.GetBaseException().Message); }
        }
        internal static object Field(object target, string key)
        { return target.GetType().GetField(key, Flags).GetValue(target); }
        internal static void Put(object target, string key, object value)
        { target.GetType().GetField(key, Flags).SetValue(target, value); }
        internal static object Call(object target, string name, params object[] args)
        {
            Type t = target as Type ?? target.GetType();
            return t.GetMethod(name, Flags).Invoke(target is Type ? null : target, args);
        }

        sealed class InlineTestPump : SynchronizationContext
        {
            private readonly ConcurrentQueue<Action> _q = new ConcurrentQueue<Action>();
            public override void Post(SendOrPostCallback d, object state) { _q.Enqueue(delegate { d(state); }); }
            public void DrainAll() { Action a; while (_q.TryDequeue(out a)) a(); }
        }

        sealed class KeysFake : IHotkeyRegistrar
        {
            internal Dictionary<int, uint> held = new Dictionary<int, uint>();
            internal int blocked, registers;
            public bool Register(IntPtr hwnd, int id, uint mods, uint key)
            {
                uint combo = (mods << 16) | key;
                registers++;
                if (id == blocked || held.ContainsValue(combo) || held.ContainsKey(id)) return false;
                held.Add(id, combo);
                return true;
            }
            public bool Unregister(IntPtr hwnd, int id) { return held.Remove(id); }
        }
        static void Hotkeys()
        {
            Test("H01 OEM roundtrip", delegate {
                foreach (var k in new[] { Keys.OemMinus, Keys.Oemplus, Keys.Oemtilde, Keys.D0, Keys.F12, Keys.PrintScreen })
                {
                    string s = HotkeyBinding.Format(2, (uint)k);
                    HotkeyBinding b;
                    Check(HotkeyBinding.TryParse(s, out b) && b.VirtualKey == (uint)k && b.Modifiers == 2, s);
                }
            });
            Test("H02 corrupt bindings never become a different key", delegate {
                HotkeyBinding b;
                foreach (string s in new[] { "BadKey+F3", "Ctrl+A+B", "Ctrl+ShiftKey", "Ctrl+65536", "Ctrl++F4", "Ctrl+A,B", "Ctrl+-1", "F3+" })
                    Check(!HotkeyBinding.TryParse(s, out b), s + " became " + b.RawText);
                Check(HotkeyBinding.TryParse(" Control + F24 ", out b) && b.RawText == "Ctrl+F24", "alias");
            });
            Test("H03 swap F3 and F4", delegate {
                var reg = new KeysFake();
                using (var h = new HotkeyManager(IntPtr.Zero, reg))
                {
                    var s = new AppSettings(); h.ApplySettings(s);
                    s.HotkeyPin = "F4"; s.HotkeyOcr = "F3"; h.ApplySettings(s);
                    Check(reg.held.Count == 6, "registered=" + reg.held.Count);
                }
                Check(reg.held.Count == 0, "leaked");
            });
            foreach (string mode in new[] { "remote", "pause", "conflict", "off", "clear", "record", "disposed" })
            {
                Test("H04 reject queued " + mode, delegate {
                    var reg = new KeysFake();
                    var s = new AppSettings();
                    int calls = 0;
                    using (var h = new HotkeyManager(IntPtr.Zero, reg))
                    {
                        h.HotkeyPressed += delegate { calls++; };
                        h.ApplySettings(s);
                        if (mode == "remote") h.OnForegroundProcessChanged("CloudDeck.EXE");
                        if (mode == "pause") { s.Enabled = false; h.ApplySettings(s); }
                        if (mode == "conflict") { reg.blocked = (int)HotkeyAction.Pin; h.ApplySettings(s); }
                        if (mode == "off") { s.CaptureEnabled = false; h.ApplySettings(s); }
                        if (mode == "clear") { s.HotkeyPin = ""; h.ApplySettings(s); }
                        if (mode == "record") h.SetRecordingPaused(true);
                        if (mode == "disposed") { h.Dispose(); h.ReattachAll(); }
                        Check(!h.HandleWmHotKey((int)HotkeyAction.Pin) && calls == 0, "fired=" + calls);
                        Check(!h.IsRegistered(HotkeyAction.Pin), "remounted after " + mode);
                    }
                    Check(reg.held.Count == 0, "leaked");
                });
            }
            Test("H05 recursion and valid repeats", delegate {
                int calls = 0;
                using (var h = new HotkeyManager(IntPtr.Zero, new KeysFake()))
                {
                    h.ApplySettings(new AppSettings());
                    h.HotkeyPressed += delegate(HotkeyAction a) { if (++calls == 1) h.HandleWmHotKey((int)a); };
                    h.HandleWmHotKey((int)HotkeyAction.Pin); h.HandleWmHotKey((int)HotkeyAction.Pin);
                    Check(calls == 2 && !h.HandleWmHotKey(-1), "dispatches=" + calls);
                }
            });
            Test("H06 resume while remote, local restore, manual action", delegate {
                var reg = new KeysFake();
                using (var h = new HotkeyManager(IntPtr.Zero, reg))
                {
                    h.ApplySettings(new AppSettings());
                    foreach (string name in new[] { " CLOUDDECK.exe ", "mstsc", "ElinkClient", "rustdesk", "AnyDesk" })
                    {
                        h.OnForegroundProcessChanged(name); h.ReattachAll();
                        Check(reg.held.Count == 0 && h.IsSuspendedForRemote, name);
                        h.OnForegroundProcessChanged("Weixin"); Check(reg.held.Count == 6, "restore");
                    }
                    h.ApplySettings(new AppSettings { CaptureEnabled = false });
                    Check(reg.held.Count == 1 && h.HandleWmHotKey((int)HotkeyAction.ManualTable), "manual");
                    h.ApplySettings(new AppSettings { AutoBypassHotkeysInRemote = false });
                    h.OnForegroundProcessChanged("CloudDeck"); Check(reg.held.Count == 6, "opt-out");
                }
            });
            Test("H10 queued key after remap or focus switch", delegate {
                var m = typeof(HotkeyManager).GetMethod("HandleHotkeyMessage", Flags);
                int fired = 0;
                using (var h = new HotkeyManager(IntPtr.Zero, new KeysFake()))
                {
                    h.HotkeyPressed += delegate { fired++; };
                    h.ApplySettings(new AppSettings { HotkeyPin = "Ctrl+F6" });
                    Func<int,bool> message = data => m == null ? h.HandleWmHotKey((int)HotkeyAction.Pin) :
                        (bool)m.Invoke(h, new object[] { (int)HotkeyAction.Pin, new IntPtr(data) });
                    ResidentFakes.Foreground = "notepad";
                    Check(!message((int)Keys.F3 << 16) && !message((int)Keys.F6 << 16), "stale combo");
                    Check(message(((int)Keys.F6 << 16) | 2), "current combo");
                    ResidentFakes.Foreground = "mstsc";
                    Check(!message(((int)Keys.F6 << 16) | 2) && h.IsSuspendedForRemote && fired == 1, "remote race");
                    ResidentFakes.Foreground = "notepad";
                }
            });
            Test("H11 external conflict and recovery", delegate {
                var reg = new KeysFake { blocked = (int)HotkeyAction.Pin };
                using (var h = new HotkeyManager(IntPtr.Zero, reg))
                {
                    h.ApplySettings(new AppSettings());
                    Check(h.GetState(HotkeyAction.Pin) == HotkeyState.Conflict && reg.held.Count == 5, "conflict");
                    reg.blocked = 0; h.ReattachAll(); Check(reg.held.Count == 6, "recovery");
                    h.SetRecordingPaused(true); h.OnForegroundProcessChanged("RustDesk");
                    h.SetRecordingPaused(false); Check(reg.held.Count == 0, "recording bypass");
                    h.OnForegroundProcessChanged("Weixin"); Check(reg.held.Count == 6, "recording restore");
                }
            });
            Test("H12 delayed focus verification after synthetic break lost", delegate {
                using (var g = new ModifierKeyGuard(IntPtr.Zero))
                {
                    g.SimulateRawKeyboardForTest(IntPtr.Zero, 0x11, 0x1d, 0, 0, -5000);
                    g.OnForegroundProcessChanged("mstsc"); g.OnForegroundProcessChanged("notepad");
                    Put(g, "_dueFastMs", 0L); Put(g, "_dueConfirmMs", 0L);
                    Put(g, "_lastNonModPhysicalMakeMs", -5000L);
                    Put(g, "_dueStaleRemoteMs", 1L);
                    var clock = (Stopwatch)Field(g, "_clock");
                    if (clock.ElapsedMilliseconds < 2) Thread.Sleep(3);
                    Call(g, "OnVerifyTimerTick", null, EventArgs.Empty);
                    Check(!g.IsCtrlDown && !g.IsPasteChord(0x56), "timer left Ctrl down");
                }
            });
            Test("H07 remote modifier verification classes", delegate {
                foreach (string s in new[] { "msrdc.exe", "Moonlight", "rustdesk", "CloudDeck" })
                    Check(HotkeyManager.IsRemoteClientProcess(s) && ModifierKeyGuard.IsRemoteDesktopProcess(s), s);
            });
            Test("H08 lost synthetic Ctrl release on leaving remote", delegate {
                using (var g = new ModifierKeyGuard(IntPtr.Zero))
                {
                    g.SimulateRawKeyboardForTest(IntPtr.Zero, 0x11, 0x1d, 0, 0, 5);
                    Check(g.IsCtrlDown, "make");
                    g.OnForegroundProcessChanged("CloudDeck"); g.OnForegroundProcessChanged("notepad");
                    g.AuditAndHealNow("remote-focus-switch", 500, false);
                    Check(!g.IsCtrlDown && !g.IsPasteChord(0x56) && ResidentFakes.Sent == 0, "stale Ctrl+V");
                }
            });
            Test("H09 physical hold, break, resume, no stale timer", delegate {
                using (var g = new ModifierKeyGuard(IntPtr.Zero))
                {
                    ResidentFakes.KeyHeld = true;
                    g.SimulateRawKeyboardForTest((IntPtr)1, 0x11, 0x1d, 0, 0, 10);
                    g.AuditAndHealNow("verify", 500, false);
                    Check(g.IsCtrlDown && ResidentFakes.Sent == 0, "physical hold lost");
                    g.SimulateRawKeyboardForTest((IntPtr)1, 0x11, 0x1d, 1, 0, 550);
                    g.AuditAndHealNow("verify", 600, false);
                    Check(!g.IsCtrlDown && ResidentFakes.Sent == 1, "break");
                    g.OnForegroundProcessChanged("mstsc"); g.OnForegroundProcessChanged("notepad");
                    g.OnSessionOrPowerEvent("resume");
                    Check((long)Field(g, "_dueStaleRemoteMs") == 0L, "stale timer survived");
                }
            });
        }


        static void SettingsAndStartup()
        {
            Test("S01 duplicate launch preserves running session", delegate {
                using (var owner = new Mutex(false, ResidentFakes.MutexName))
                {
                    try
                    {
                        Call(typeof(Program), "RunApp", (object)new string[0]);
                        Check(ResidentFakes.KillAttempts == 0, "attempted process termination");
                        Check(typeof(Program).GetField("_singleInstanceMutex", Flags).GetValue(null) == null, "duplicate retained handle");
                    }
                    finally { Program.ReleaseSingleInstanceMutex(); }
                }
            });
            Test("S02 restart ownership and release x100", delegate {
                for (int i=0; i<100; ++i) { Check(Program.AcquireSingleInstance(false), "acquire"); Program.ReleaseSingleInstanceMutex(); }
            });
            Test("S08 close settings during hotkey recording", delegate {
                var reg = new KeysFake(); var s = new AppSettings();
                using (var h = new HotkeyManager(IntPtr.Zero, reg))
                {
                    h.ApplySettings(s);
                    using (var dlg = new SettingsForm(s, h, null, null, false))
                    {
                        var pills = (Dictionary<HotkeyAction,AppleHotkeyPill>)Field(dlg, "_pills");
                        Call(pills[HotkeyAction.Pin], "BeginRecord");
                        Check(reg.held.Count == 0, "recording");
                    }
                    Check(reg.held.Count == 6, "recording pause stuck");
                }
            });
            foreach (string phase in new[] { "host-debounce", "guest-debounce", "host-stream" })
            {
                string when = phase;
                Test("S10 async file paste feedback " + when, delegate {
                    var tray = (TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                    Put(tray, "_settings", new AppSettings { Enabled = true, PptBridgeEnabled = true });
                    string before = ResidentFakes.Foreground;
                    int sent = ResidentFakes.Sent;
                    uint seq = ResidentFakes.Sequence;
                    using (var timer = new System.Windows.Forms.Timer())
                    try
                    {
                        Put(tray, "_remoteVirtualFileDebounceTimer", timer);
                        Put(tray, when == "host-stream" ? "_readingFileSeq" : "_pendingRemoteVirtualFileSeq", seq);
                        ResidentFakes.Notice = "";
                        ResidentFakes.Foreground = "Weixin";
                        ResidentFakes.Guest = when == "guest-debounce";
                        ResidentFakes.VirtualFile = true;
                        Call(tray, "NotifyPendingFilePaste");
                        Check(ResidentFakes.Notice.Contains("准备中") && ResidentFakes.Notice.Contains("若未贴出") &&
                            ResidentFakes.Notice.Contains("Ctrl+V") && !ResidentFakes.Notice.Contains("已就绪"), "missing actionable preparation notice");
                        ResidentFakes.Notice = "";
                        Call(tray, "NotifyPendingFilePaste");
                        Check(ResidentFakes.Notice == "", "duplicate notice");
                        ResidentFakes.Sequence++;
                        Call(tray, "NotifyFilePasteFailure", seq, 0L);
                        Check(ResidentFakes.Notice == "", "stale failure covered new copy");
                        ResidentFakes.Sequence = seq;
                        Call(tray, "NotifyFilePasteFailure", seq, 0L);
                        Check(ResidentFakes.Notice.Contains("重新复制") && ResidentFakes.Sent == sent && ResidentFakes.Sequence == seq,
                              "no recovery guidance or unexpected input");
                    }
                    finally
                    {
                        ResidentFakes.Sequence = seq;
                        ResidentFakes.Guest = ResidentFakes.VirtualFile = false;
                        ResidentFakes.Foreground = before;
                        ResidentFakes.Notice = "";
                    }
                });
            }
            Test("S11 early file paste only accelerates the same allowed target", delegate {
                var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                uint seq=ResidentFakes.Sequence;
                string target="Weixin", saved=ResidentFakes.Foreground;
                IntPtr handle=ResidentFakes.ForegroundHandle;
                using (var timer=new System.Windows.Forms.Timer())
                try
                {
                    var host=new LocalHostRemoteFileCoordinator(()=>true,()=>true,()=>false,()=>seq,()=>true,()=>target,
                        ms=>timer.Interval=ms,()=>{},()=>{},(s,t)=>1);
                    Put(tray,"_hostFileCoordinator",host); Put(tray,"_hostFileDwellTimer",timer);
                    ResidentFakes.Foreground=target;
                    Put(tray,"_earlyFilePasteSeq",seq); Put(tray,"_earlyFilePasteTarget",ResidentFakes.WindowInfo());
                    Call(tray,"RegisterHostFilePending",seq,null,target);
                    Check(timer.Interval==1 && host.IsDwelling && !host.IsMaterializing,"early intent still waits for full dwell");
                    ResidentFakes.ForegroundHandle=(IntPtr)78;
                    Call(tray,"RegisterHostFilePending",seq,null,target);
                    Check(timer.Interval==200 && !(bool)Call(tray,"IsOriginalFilePasteTarget",seq),"intent crossed windows in one process");
                    ResidentFakes.ForegroundHandle=handle;
                    ResidentFakes.Foreground=target="Chrome";
                    Call(tray,"RegisterHostFilePending",seq,null,target);
                    Check(timer.Interval==200 && host.IsDwelling,"intent followed a different target");
                    Call(tray,"RegisterHostFilePending",seq,null,target="explorer");
                    Check(!host.IsDwelling && !host.IsMaterializing,"file manager started a read");
                }
                finally { ResidentFakes.ForegroundHandle=handle; ResidentFakes.Foreground=saved; }
            });
            Test("F01 duplicate file notification preserves host dwell and early key",delegate {
                var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                uint seq=ResidentFakes.Sequence;
                string saved=ResidentFakes.Foreground;
                IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                var host=new LocalHostRemoteFileCoordinator(()=>true,()=>true,()=>false,()=>seq,()=>true,()=>"Weixin",
                    ms=>{},()=>{},()=>{},(s,t)=>1);
                Put(tray,"_settings",new AppSettings());
                Put(tray,"_hostFileCoordinator",host);
                Put(tray,"_virtualFileOwner",ResidentFakes.FileOwner);
                try
                {
                    ResidentFakes.Foreground="Weixin";
                    ResidentFakes.VirtualFile=true;
                    ResidentFakes.ForegroundHandle=(IntPtr)65;
                    // Observe the key before the notification, then simulate a queued duplicate.
                    Call(tray,"NotifyPendingFilePaste");
                    Check((bool)Call(tray,"IsOriginalFilePasteTarget",seq),"pre-notification paste lost");
                    host.RegisterPending(seq,null,"Weixin");
                    Call(tray,"OnClipboardChanged");
                    Check(host.IsDwelling && host.PendingSeq==seq && (bool)Call(tray,"IsOriginalFilePasteTarget",seq),
                        "same notification discarded pending work");
                    ResidentFakes.ForegroundHandle=(IntPtr)66;
                    Check(!(bool)Call(tray,"IsOriginalFilePasteTarget",seq),"first key leaked to another window");
                }
                finally
                {
                    ResidentFakes.Foreground=saved;
                    ResidentFakes.ForegroundHandle=savedHandle;
                    ResidentFakes.VirtualFile=false;
                    ResidentFakes.Notice="";
                }
            });
            Test("F02 explicit second key binds a new window without replay",delegate {
                var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                uint seq=ResidentFakes.Sequence;
                int sent=ResidentFakes.Sent;
                string saved=ResidentFakes.Foreground;
                IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                Put(tray,"_readingFileSeq",seq);
                try
                {
                    ResidentFakes.Foreground="Weixin";
                    ResidentFakes.VirtualFile=true;
                    ResidentFakes.ForegroundHandle=(IntPtr)61;
                    Call(tray,"NotifyPendingFilePaste");
                    ResidentFakes.ForegroundHandle=(IntPtr)62;
                    Check(!(bool)Call(tray,"IsOriginalFilePasteTarget",seq),"window switch reused intent");
                    Call(tray,"NotifyPendingFilePaste");
                    Check((bool)Call(tray,"IsOriginalFilePasteTarget",seq) && ResidentFakes.Sent==sent &&
                        ResidentFakes.Notice.Contains("准备中"),"second user intent lost");
                }
                finally
                {
                    ResidentFakes.Foreground=saved;
                    ResidentFakes.ForegroundHandle=savedHandle;
                    ResidentFakes.VirtualFile=false;
                    ResidentFakes.Notice="";
                }
            });
            Test("F03 real input chain separates Ctrl prefetch from publish, reuses valid staged copy and cleans on change/pause/TTL/Dispose",delegate {
                foreach (bool guest in new[] { false, true })
                {
                    foreach (string scenario in new[] { "release", "ctrl-a", "ctrl-c-same", "shift-after", "shift-before", "ctrl-alt", "focus-explorer", "new-copy", "pause-after-stage", "ttl-expired", "dispose", "paused", "denied-explorer" })
                    {
                        var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                        var settings=new AppSettings { Enabled=scenario!="paused", PptBridgeEnabled=true };
                        Put(tray,"_settings",settings);
                        uint seq=ResidentFakes.Sequence;
                        string savedFg=ResidentFakes.Foreground;
                        IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                        int hostStarts=0, hostCancels=0;
                        string stagedDir=Directory.CreateDirectory(Path.Combine(ResidentFakes.Root,"staged-"+(guest?"g":"h")+"-"+scenario+"-"+Guid.NewGuid().ToString("N").Substring(0,6))).FullName;
                        string stagedFile=Path.Combine(stagedDir,"pkg.zip");
                        File.WriteAllBytes(stagedFile,new byte[]{1,2,3,4});
                        var savedCtx=SynchronizationContext.Current;
                        var pump=new InlineTestPump();
                        SynchronizationContext.SetSynchronizationContext(pump);
                        ResidentFakes.ResetDropSimulation();
                        using (var guard=new ModifierKeyGuard(IntPtr.Zero))
                        using (var debounce=new System.Windows.Forms.Timer { Interval=120 })
                        using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                        using (var retryTimer=new System.Windows.Forms.Timer { Interval=40 })
                        using (var tableDebounce=new System.Windows.Forms.Timer { Interval=45 })
                        using (var imgDebounce=new System.Windows.Forms.Timer { Interval=50 })
                        using (var hotkeys=new HotkeyManager(IntPtr.Zero,new KeysFake()))
                        try
                        {
                            var proj=new TableProjectionCoordinator(()=>IntPtr.Zero,()=>settings,()=>false,()=>false,
                                ResidentFakes.WindowInfo,null,null,null,null,null,null,null);
                            var rpi=new RemotePasteInput(guard,proj);
                            var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>ResidentFakes.Guest,
                                ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                                ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{ hostCancels++; },
                                (s,t)=>{ hostStarts++; return hostStarts; });
                            Put(tray,"_keyGuard",guard);
                            Put(tray,"_hotkeys",hotkeys);
                            Put(tray,"_projection",proj);
                            Put(tray,"_remotePasteInput",rpi);
                            Put(tray,"_hostFileCoordinator",host);
                            Put(tray,"_remoteVirtualFileDebounceTimer",debounce);
                            Put(tray,"_hostFileDwellTimer",dwell);
                            Put(tray,"_fileWriteRetryTimer",retryTimer);
                            Put(tray,"_debounceTimer",tableDebounce);
                            Put(tray,"_remoteImagePrefetchDebounceTimer",imgDebounce);
                            Put(tray,"_pendingRemoteVirtualFileSeq",seq);
                            Put(tray,"_pendingRemoteVirtualFileGen",1L);
                            Put(tray,"_remoteVirtualFileGen",1L);
                            Put(tray,"_virtualFileOwner",ResidentFakes.FileOwner);
                            guard.PasteIntentDetected+=(Action<PasteIntentKind>)Delegate.CreateDelegate(
                                typeof(Action<PasteIntentKind>),tray,typeof(TrayAppContext).GetMethod("OnPasteIntentDetected",Flags));

                            ResidentFakes.Guest=guest;
                            ResidentFakes.VirtualFile=true;
                            ResidentFakes.Foreground=scenario=="denied-explorer"?"explorer":"Weixin";
                            ResidentFakes.ForegroundHandle=(IntPtr)91;
                            ResidentFakes.Notice="";
                            debounce.Start();

                            ResidentFakes.OnDispatchVirtualFile=(reqPpt,isCancel,onSlow,totMs,stMs,ovRoot,allowN,byp,chkOut,singleMgr,bCand,expSeq)=>
                                Task.FromResult(new RemoteVirtualFileDispatchResult {
                                    Kind=RemoteVirtualFileKind.MaterializedFiles,
                                    FileResult=new RemoteFileMaterializeResult {
                                        Handled=true, BatchDir=stagedDir, TotalBytes=4,
                                        LocalFilePaths=new List<string>{ stagedFile },
                                        Descriptors=new List<RemoteVirtualFileDescriptor>{ new RemoteVirtualFileDescriptor { RawFileName="pkg.zip", HasFileSize=true, ExpectedSize=4 } },
                                        ActualFileSizes=new List<long>{ 4 }, ActualFileSha256s=new List<string>{ "00" }
                                    }
                                });

                            if (scenario=="shift-before")
                                guard.SimulateRawKeyboardForTest((IntPtr)1,0x10,0x2a,0,0,5);

                            // Simulate real Ctrl keydown through ModifierKeyGuard -> OnPasteIntentDetected -> StartSpeculativePrefetchAsync
                            guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,0,0,10);
                            pump.DrainAll();

                            // Plain Ctrl must NEVER stop passive timer, NEVER clear/write clipboard, NEVER show ready toast!
                            Check(debounce.Enabled && hostStarts==0 && ResidentFakes.DropEmptyCalls==0 &&
                                ResidentFakes.DropWriteCalls==0 && ResidentFakes.Notice=="" &&
                                (int)Field(tray,"_remoteFileBridgeCount")==0,
                                "Ctrl mutated passive/visible state in "+scenario+" guest="+guest);

                            bool expectSkipped=scenario=="shift-before" || scenario=="paused" || scenario=="denied-explorer";
                            if (expectSkipped)
                            {
                                Check(ResidentFakes.DispatchCalls==0 && Field(tray,"_stagedFileDispatch")==null,
                                    "unexpected speculative prefetch in "+scenario);
                                RemoteFilePasteBridge.SafeDeleteDirectory(stagedDir);
                                rpi.Dispose();
                                continue;
                            }
                            Check(ResidentFakes.DispatchCalls==1 && Field(tray,"_stagedFileDispatch")!=null,
                                "speculative prefetch did not stage silently in "+scenario);

                            bool expectHardDiscard=scenario=="new-copy" || scenario=="pause-after-stage" || scenario=="ttl-expired" || scenario=="dispose";
                            if (scenario=="release") guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,1,0,20);
                            else if (scenario=="ctrl-a") guard.SimulateRawKeyboardForTest((IntPtr)1,0x41,0x1e,0,0,20);
                            else if (scenario=="ctrl-c-same") guard.SimulateRawKeyboardForTest((IntPtr)1,0x43,0x2e,0,0,20);
                            else if (scenario=="shift-after") guard.SimulateRawKeyboardForTest((IntPtr)1,0x10,0x2a,0,0,20);
                            else if (scenario=="ctrl-alt") guard.SimulateRawKeyboardForTest((IntPtr)1,0x12,0x38,0,0,20);
                            else if (scenario=="focus-explorer")
                            {
                                ResidentFakes.Foreground="explorer";
                                ResidentFakes.ForegroundHandle=(IntPtr)92;
                                Call(tray,"OnForegroundTargetChanged",ResidentFakes.WindowInfo());
                            }
                            else if (scenario=="new-copy")
                            {
                                ResidentFakes.Sequence=seq+1;
                                ResidentFakes.VirtualFile=false;
                                Call(tray,"CancelPendingRemoteVirtualFileDispatch");
                            }
                            else if (scenario=="pause-after-stage")
                            {
                                settings.Enabled=false;
                                Call(tray,"CancelPendingRemoteVirtualFileDispatch");
                            }
                            else if (scenario=="ttl-expired")
                            {
                                Put(tray,"_stagedFileUtcTicks",DateTime.UtcNow.Ticks - 40000L * TimeSpan.TicksPerMillisecond);
                                Check(!(bool)Call(tray,"IsStagedCacheValidFor",seq,ResidentFakes.FileOwner),"expired staged cache remained valid");
                            }
                            else if (scenario=="dispose")
                            {
                                Call(tray,"DiscardSpeculativeCache");
                            }
                            pump.DrainAll();

                            // Regardless of soft revoke or hard discard: 0 clears, 0 publishes, 0 toasts before passive timer!
                            Check(ResidentFakes.DropEmptyCalls==0 && ResidentFakes.DropWriteCalls==0 &&
                                ResidentFakes.Notice=="" && (int)Field(tray,"_remoteFileBridgeCount")==0,
                                "non-paste "+scenario+" prematurely published on guest="+guest);

                            if (expectHardDiscard)
                            {
                                Check(Field(tray,"_stagedFileDispatch")==null && !Directory.Exists(stagedDir),
                                    "hard cleanup "+scenario+" leaked staged dir on guest="+guest);
                            }
                            else
                            {
                                // Same valid source: staged copy is RETAINED for one-shot reuse without burning source!
                                Check(debounce.Enabled && Field(tray,"_stagedFileDispatch")!=null && Directory.Exists(stagedDir),
                                    "soft revoke "+scenario+" destroyed reusable staged copy or passive timer on guest="+guest);
                                // Return to allowed target and paste -> reuses staged copy with DispatchCalls STILL == 1!
                                if (scenario=="focus-explorer")
                                {
                                    ResidentFakes.Foreground="Weixin";
                                    ResidentFakes.ForegroundHandle=(IntPtr)91;
                                    Call(tray,"OnForegroundTargetChanged",ResidentFakes.WindowInfo());
                                }
                                if (scenario=="shift-after") guard.SimulateRawKeyboardForTest((IntPtr)1,0x10,0x2a,1,0,25);
                                if (scenario=="ctrl-alt") guard.SimulateRawKeyboardForTest((IntPtr)1,0x12,0x38,1,0,25);
                                if (scenario!="release") guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,1,0,26);
                                guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,0,0,30);
                                guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,0,0,35);
                                Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.DropEmptyCalls==1 &&
                                    ResidentFakes.DropWriteCalls==1 && ResidentFakes.PublishedDropPaths!=null &&
                                    ResidentFakes.PublishedDropPaths.Count==1 && (int)Field(tray,"_remoteFileBridgeCount")==1,
                                    "re-paste after "+scenario+" did not reuse single staged copy on guest="+guest);
                            }
                            rpi.Dispose();
                        }
                        finally
                        {
                            SynchronizationContext.SetSynchronizationContext(savedCtx);
                            ResidentFakes.ResetDropSimulation();
                            ResidentFakes.Sequence=seq;
                            ResidentFakes.Guest=false;
                            ResidentFakes.VirtualFile=false;
                            ResidentFakes.Foreground=savedFg;
                            ResidentFakes.ForegroundHandle=savedHandle;
                            ResidentFakes.Notice="";
                            RemoteFilePasteBridge.SafeDeleteDirectory(stagedDir);
                        }
                    }
                }
            });
            Test("F04 real input chain lead-time publish, zero-gap & in-flight promotion without duplicate STA",delegate {
                foreach (bool guest in new[] { false, true })
                {
                    foreach (string mode in new[] { "lead-staged", "in-flight" })
                    {
                        var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                        var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                        Put(tray,"_settings",settings);
                        uint seq=ResidentFakes.Sequence;
                        string saved=ResidentFakes.Foreground;
                        IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                        int sent=ResidentFakes.Sent, directStarts=0;
                        string batchDir=Directory.CreateDirectory(Path.Combine(ResidentFakes.Root,"f04-"+(guest?"g":"h")+"-"+mode+"-"+Guid.NewGuid().ToString("N").Substring(0,6))).FullName;
                        string batchFile=Path.Combine(batchDir,"pkg.zip");
                        File.WriteAllBytes(batchFile,new byte[]{9,8,7,6});
                        var savedCtx=SynchronizationContext.Current;
                        var pump=new InlineTestPump();
                        SynchronizationContext.SetSynchronizationContext(pump);
                        ResidentFakes.ResetDropSimulation();
                        using (var guard=new ModifierKeyGuard(IntPtr.Zero))
                        using (var debounce=new System.Windows.Forms.Timer { Interval=120 })
                        using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                        using (var retryTimer=new System.Windows.Forms.Timer { Interval=40 })
                        try
                        {
                            var proj=new TableProjectionCoordinator(()=>IntPtr.Zero,()=>settings,()=>false,()=>false,
                                ResidentFakes.WindowInfo,null,null,null,null,null,null,null);
                            var rpi=new RemotePasteInput(guard,proj);
                            var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>ResidentFakes.Guest,
                                ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                                ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{},
                                (s,t)=>{ directStarts++; return directStarts; });
                            Put(tray,"_keyGuard",guard);
                            Put(tray,"_projection",proj);
                            Put(tray,"_remotePasteInput",rpi);
                            Put(tray,"_hostFileCoordinator",host);
                            Put(tray,"_remoteVirtualFileDebounceTimer",debounce);
                            Put(tray,"_hostFileDwellTimer",dwell);
                            Put(tray,"_fileWriteRetryTimer",retryTimer);
                            Put(tray,"_pendingRemoteVirtualFileSeq",seq);
                            Put(tray,"_pendingRemoteVirtualFileGen",1L);
                            Put(tray,"_remoteVirtualFileGen",1L);
                            Put(tray,"_virtualFileOwner",ResidentFakes.FileOwner);
                            guard.PasteIntentDetected+=(Action<PasteIntentKind>)Delegate.CreateDelegate(
                                typeof(Action<PasteIntentKind>),tray,typeof(TrayAppContext).GetMethod("OnPasteIntentDetected",Flags));

                            ResidentFakes.Guest=guest;
                            ResidentFakes.VirtualFile=true;
                            ResidentFakes.Foreground="Weixin";
                            ResidentFakes.ForegroundHandle=(IntPtr)88;
                            ResidentFakes.Notice="";
                            debounce.Start();

                            var gate=new TaskCompletionSource<RemoteVirtualFileDispatchResult>();
                            var okResult=new RemoteVirtualFileDispatchResult {
                                Kind=RemoteVirtualFileKind.MaterializedFiles,
                                FileResult=new RemoteFileMaterializeResult {
                                    Handled=true, BatchDir=batchDir, TotalBytes=4,
                                    LocalFilePaths=new List<string>{ batchFile },
                                    Descriptors=new List<RemoteVirtualFileDescriptor>{ new RemoteVirtualFileDescriptor { RawFileName="pkg.zip", HasFileSize=true, ExpectedSize=4 } },
                                    ActualFileSizes=new List<long>{ 4 }, ActualFileSha256s=new List<string>{ "11" }
                                }
                            };
                            ResidentFakes.OnDispatchVirtualFile=(reqPpt,isCancel,onSlow,totMs,stMs,ovRoot,allowN,byp,chkOut,singleMgr,bCand,expSeq)=>
                                mode=="lead-staged" ? Task.FromResult(okResult) : gate.Task;

                            // 1. Real Ctrl down -> starts silent speculative prefetch (0 clears, 0 writes, 0 toasts)
                            guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,0,0,10);
                            if (mode=="lead-staged") pump.DrainAll();
                            Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.DropEmptyCalls==0 &&
                                ResidentFakes.DropWriteCalls==0 && ResidentFakes.Notice=="" &&
                                (int)Field(tray,"_remoteFileBridgeCount")==0,"before-V published prematurely: "+mode);

                            // 2. Real V down -> synchronous publish (lead-staged) OR in-place promotion (in-flight)
                            guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,0,0,20);
                            if (mode=="lead-staged")
                            {
                                Check(ResidentFakes.DropEmptyCalls==1 && ResidentFakes.DropWriteCalls==1 &&
                                    ResidentFakes.PublishedDropPaths!=null && ResidentFakes.PublishedDropPaths.Count==1 &&
                                    (int)Field(tray,"_remoteFileBridgeCount")==1 && ResidentFakes.DispatchCalls==1 &&
                                    directStarts==0 && ResidentFakes.Sent==sent && !ResidentFakes.Notice.Contains("准备中"),
                                    "lead-staged Ctrl->V failed single-read delivery on guest="+guest);
                            }
                            else
                            {
                                // Chunk 1 still blocked: immediate single read sees 0 files, 0 clears, 0 duplicate STA, prep notice shown
                                Check(ResidentFakes.PublishedDropPaths==null && ResidentFakes.DropEmptyCalls==0 &&
                                    ResidentFakes.DispatchCalls==1 && directStarts==0 &&
                                    (uint)Field(tray,"_readingFileSeq")==seq && ResidentFakes.Notice.Contains("准备中") &&
                                    ResidentFakes.Sent==sent,"in-flight Ctrl+V premature publish or duplicate on guest="+guest);
                                if (!guest) Check(host.IsMaterializing && host.PendingSeq==seq,"host coordinator did not adopt in-flight");
                                // Releasing V and Ctrl must NOT cancel the promoted paste!
                                guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,1,0,25);
                                guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,1,0,30);
                                gate.SetResult(okResult);
                                pump.DrainAll();
                                Check(ResidentFakes.DropEmptyCalls==1 && ResidentFakes.DropWriteCalls==1 &&
                                    ResidentFakes.PublishedDropPaths!=null && ResidentFakes.PublishedDropPaths.Count==1 &&
                                    (int)Field(tray,"_remoteFileBridgeCount")==1 && ResidentFakes.DispatchCalls==1 &&
                                    ResidentFakes.Sent==sent,"in-flight completion failed or duplicated on guest="+guest);
                            }
                            rpi.Dispose();
                        }
                        finally
                        {
                            SynchronizationContext.SetSynchronizationContext(savedCtx);
                            ResidentFakes.ResetDropSimulation();
                            ResidentFakes.Sequence=seq;
                            ResidentFakes.Guest=false;
                            ResidentFakes.Foreground=saved;
                            ResidentFakes.ForegroundHandle=savedHandle;
                            ResidentFakes.VirtualFile=false;
                            ResidentFakes.Notice="";
                            RemoteFilePasteBridge.SafeDeleteDirectory(batchDir);
                        }
                    }
                }
                // Host & Guest PPT staged across 120ms debounce (both ctrl-hold and ctrl-release) MUST reuse staged packet with DispatchCalls == 1!
                foreach (bool guest in new[] { false, true })
                {
                    foreach (bool releaseCtrl in new[] { false, true })
                    {
                        var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                        var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                        Put(tray,"_settings",settings);
                        uint seq=ResidentFakes.Sequence;
                        string savedFg=ResidentFakes.Foreground;
                        IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                        var savedCtx=SynchronizationContext.Current;
                        var pump=new InlineTestPump();
                        SynchronizationContext.SetSynchronizationContext(pump);
                        ResidentFakes.ResetDropSimulation();
                        using (var guard=new ModifierKeyGuard(IntPtr.Zero))
                        using (var debounce=new System.Windows.Forms.Timer { Interval=120 })
                        using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                        try
                        {
                            var proj=new TableProjectionCoordinator(()=>IntPtr.Zero,()=>settings,()=>false,()=>false,
                                ResidentFakes.WindowInfo,null,null,null,null,null,null,null);
                            var rpi=new RemotePasteInput(guard,proj);
                            var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>ResidentFakes.Guest,
                                ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                                ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{}, (s,t)=>1);
                            Put(tray,"_keyGuard",guard);
                            Put(tray,"_projection",proj);
                            Put(tray,"_remotePasteInput",rpi);
                            Put(tray,"_hostFileCoordinator",host);
                            Put(tray,"_remoteVirtualFileDebounceTimer",debounce);
                            Put(tray,"_hostFileDwellTimer",dwell);
                            Put(tray,"_pendingRemoteVirtualFileSeq",seq);
                            Put(tray,"_pendingRemoteVirtualFileGen",1L);
                            Put(tray,"_remoteVirtualFileGen",1L);
                            Put(tray,"_virtualFileOwner",ResidentFakes.FileOwner);
                            guard.PasteIntentDetected+=(Action<PasteIntentKind>)Delegate.CreateDelegate(
                                typeof(Action<PasteIntentKind>),tray,typeof(TrayAppContext).GetMethod("OnPasteIntentDetected",Flags));

                            ResidentFakes.Guest=guest;
                            ResidentFakes.VirtualFile=true;
                            ResidentFakes.Foreground="Weixin";
                            ResidentFakes.ForegroundHandle=(IntPtr)96;
                            ResidentFakes.Notice="";
                            debounce.Start();

                            ResidentFakes.OnDispatchVirtualFile=(reqPpt,isCancel,onSlow,totMs,stMs,ovRoot,allowN,byp,chkOut,singleMgr,bCand,expSeq)=>
                                Task.FromResult(new RemoteVirtualFileDispatchResult {
                                    Kind=RemoteVirtualFileKind.PptPacket,
                                    PptPacket=new PptDecodedPacket { IsBridgeFile=true, Kind=2 }
                                });

                            guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,0,0,10);
                            pump.DrainAll();
                            Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.PptUnpackCalls==0 && Field(tray,"_stagedFileDispatch")!=null,"PPT not staged silently");
                            if (releaseCtrl) guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,1,0,15);
                            Call(tray,"OnRemoteVirtualFileDebounceTick",null,EventArgs.Empty);
                            pump.DrainAll();
                            Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.PptUnpackCalls==1 && Field(tray,"_stagedFileDispatch")==null,
                                "PPT cross-120ms re-read or failed unpack guest="+guest+" release="+releaseCtrl);
                            rpi.Dispose();
                        }
                        finally
                        {
                            SynchronizationContext.SetSynchronizationContext(savedCtx);
                            ResidentFakes.ResetDropSimulation();
                            ResidentFakes.Sequence=seq;
                            ResidentFakes.Guest=false;
                            ResidentFakes.Foreground=savedFg;
                            ResidentFakes.ForegroundHandle=savedHandle;
                            ResidentFakes.VirtualFile=false;
                            ResidentFakes.Notice="";
                        }
                    }
                }
            });
            Test("F05 leaving target to Explorer clears stale early-paste latch and preserves pending",delegate {
                var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                Put(tray,"_settings",settings);
                uint seq=ResidentFakes.Sequence;
                string saved=ResidentFakes.Foreground;
                IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                int cancels=0;
                using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                using (var guard=new ModifierKeyGuard(IntPtr.Zero))
                using (var hotkeys=new HotkeyManager(IntPtr.Zero,new KeysFake()))
                try
                {
                    var proj=new TableProjectionCoordinator(()=>IntPtr.Zero,()=>settings,()=>false,()=>false,
                        ResidentFakes.WindowInfo,null,null,null,null,null,null,null);
                    var rpi=new RemotePasteInput(guard,proj);
                    var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>false,
                        ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                        ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{ cancels++; },(s,t)=>1);
                    Put(tray,"_hostFileCoordinator",host);
                    Put(tray,"_hostFileDwellTimer",dwell);
                    Put(tray,"_keyGuard",guard);
                    Put(tray,"_hotkeys",hotkeys);
                    Put(tray,"_projection",proj);
                    Put(tray,"_remotePasteInput",rpi);
                    ResidentFakes.VirtualFile=true;
                    ResidentFakes.Foreground="Weixin";
                    ResidentFakes.ForegroundHandle=(IntPtr)91;
                    Check(host.TryStartDirectMaterialize(seq,"Weixin") && host.IsMaterializing,"direct start failed");
                    Put(tray,"_earlyFilePasteSeq",seq);
                    Put(tray,"_earlyFilePasteTarget",ResidentFakes.WindowInfo());
                    ResidentFakes.Foreground="explorer";
                    ResidentFakes.ForegroundHandle=(IntPtr)92;
                    Call(tray,"OnForegroundTargetChanged",ResidentFakes.WindowInfo());
                    Check(cancels==1 && !host.IsMaterializing && host.PendingSeq==seq &&
                        (uint)Field(tray,"_earlyFilePasteSeq")==0,"switch to Explorer leaked early latch or lost pending");
                    rpi.Dispose();
                }
                finally
                {
                    ResidentFakes.Foreground=saved;
                    ResidentFakes.ForegroundHandle=savedHandle;
                    ResidentFakes.VirtualFile=false;
                }
            });
            Test("F06 guest and host busy-write retry ignore plain Ctrl, advance on Ctrl+V and stop timer on success",delegate {
                foreach (bool guest in new[] { true, false })
                {
                    var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                    var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                    Put(tray,"_settings",settings);
                    uint seq=ResidentFakes.Sequence;
                    int sent=ResidentFakes.Sent, attempts=0, successes=0;
                    string saved=ResidentFakes.Foreground;
                    using (var guard=new ModifierKeyGuard(IntPtr.Zero))
                    using (var retryTimer=new System.Windows.Forms.Timer { Interval=40 })
                    using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                    try
                    {
                        var proj=new TableProjectionCoordinator(()=>IntPtr.Zero,()=>settings,()=>false,()=>false,
                            ResidentFakes.WindowInfo,null,null,null,null,null,null,null);
                        var rpi=new RemotePasteInput(guard,proj);
                        var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>ResidentFakes.Guest,
                            ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                            ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{},
                            (s,t)=>1,null,null,200,
                            ms=>{ retryTimer.Interval=ms; retryTimer.Start(); },()=>retryTimer.Stop(),null);
                        Put(tray,"_keyGuard",guard);
                        Put(tray,"_projection",proj);
                        Put(tray,"_remotePasteInput",rpi);
                        Put(tray,"_hostFileCoordinator",host);
                        Put(tray,"_hostFileDwellTimer",dwell);
                        Put(tray,"_fileWriteRetryTimer",retryTimer);
                        Put(tray,"_remoteVirtualFileGen",7L);
                        guard.PasteIntentDetected+=(Action<PasteIntentKind>)Delegate.CreateDelegate(
                            typeof(Action<PasteIntentKind>),tray,typeof(TrayAppContext).GetMethod("OnPasteIntentDetected",Flags));
                        ResidentFakes.Guest=guest;
                        ResidentFakes.VirtualFile=true;
                        ResidentFakes.Foreground=guest?"chrome":"Weixin";
                        ResidentFakes.Notice="";

                        Func<ClipboardWriteStatus> doWrite=delegate {
                            attempts++;
                            ResidentFakes.Sequence++;
                            Put(tray,"_lastOwnSequence",ResidentFakes.Sequence);
                            return ClipboardWriteStatus.Success;
                        };
                        if (guest)
                            Call(tray,"ScheduleGuestFileWriteRetry",seq,7L,doWrite,(Action)(()=>{ successes++; }),(Action)(()=>{}),false,(Action)null);
                        else
                            Check(host.ScheduleBusyWriteRetry(seq,7L,doWrite,()=>{ successes++; },()=>{}),"host busy retry not armed");
                        Check(retryTimer.Enabled && attempts==0,"busy retry timer not started on guest="+guest);

                        // Plain Ctrl MUST NOT execute clipboard write retry!
                        guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,0,0,10);
                        Check(attempts==0 && successes==0 && retryTimer.Enabled,"plain Ctrl prematurely executed write retry on guest="+guest);

                        // Explicit V while Ctrl held -> PasteChord executes retry and STOPS retry timer on Success!
                        guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,0,0,20);
                        Check(attempts==1 && successes==1 && !retryTimer.Enabled && ResidentFakes.Sent==sent,
                            "PasteChord failed to advance retry or left retry timer running on guest="+guest);
                        rpi.Dispose();
                    }
                    finally
                    {
                        ResidentFakes.Sequence=seq;
                        ResidentFakes.Guest=false;
                        ResidentFakes.VirtualFile=false;
                        ResidentFakes.Foreground=saved;
                        ResidentFakes.Notice="";
                    }
                }
            });
            Test("F07 declared-length truncation-risk warning and 7z/length-reject original-preserved notices",delegate {
                var declaredRes=new RemoteFileMaterializeResult { UsedDeclaredLength=true, TotalBytes=15 };
                string n1=(string)Call(typeof(TrayAppContext),"FormatFileReadyNotice",declaredRes,false);
                string n2=(string)Call(typeof(TrayAppContext),"FormatFileReadyNotice",declaredRes,true);
                Check(n1.Contains("按来源声明长度保存") && n1.Contains("截短风险") && n1.Contains("核对原件") &&
                    n1.Contains("ZIP") && !n1.Contains("已就绪"),"missing truncation-risk guidance or falsely said ready: "+n1);
                Check(n2.Contains("按来源声明长度保存") && n2.Contains("截短风险") && n2.Contains("Ctrl+V") &&
                    !n2.Contains("已就绪"),"early declared notice wrong: "+n2);
                string r1=(string)Call(typeof(TrayAppContext),"FormatFileLengthRejectNotice","hglobal-length-unconfirmed");
                string r2=(string)Call(typeof(TrayAppContext),"FormatFileLengthRejectNotice","hglobal-overrun(100/92):7z-end");
                string r3=(string)Call(typeof(TrayAppContext),"FormatFileLengthRejectNotice","hglobal-truncated(86/150):zip-end");
                string r4=(string)Call(typeof(TrayAppContext),"FormatFileLengthRejectNotice","hglobal-invalid-7z-header");
                string r5=(string)Call(typeof(TrayAppContext),"FormatFileLengthRejectNotice","GetData_FileContents[0](0x800401D0)");
                Check(r1.Contains("无法确认") && r1.Contains("保留原剪贴板内容") && r1.Contains("ZIP"),"bad unconfirmed notice: "+r1);
                Check(r2.Contains("校验冲突") && r2.Contains("保留原剪贴板内容"),"bad 7z notice: "+r2);
                Check(r3.Contains("校验冲突") && r3.Contains("保留原剪贴板内容"),"bad zip notice: "+r3);
                Check(r4.Contains("7z") && r4.Contains("校验异常") && r4.Contains("保留原剪贴板内容"),"bad invalid-7z notice: "+r4);
                Check(r5==null,"transient error misclassified as length reject");
            });
            Test("F08 host dwell-yield-V three orders x3 and host PPT cross-120ms single read",delegate {
                for (int round=0; round<3; round++)
                {
                    foreach (string order in new[] { "V-first", "dwell-first", "yield-first" })
                    {
                        var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                        var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                        Put(tray,"_settings",settings);
                        uint seq=ResidentFakes.Sequence;
                        string savedFg=ResidentFakes.Foreground;
                        IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                        string batchDir=Directory.CreateDirectory(Path.Combine(ResidentFakes.Root,"f08-"+order+"-"+round+"-"+Guid.NewGuid().ToString("N").Substring(0,6))).FullName;
                        string batchFile=Path.Combine(batchDir,"pkg.zip");
                        File.WriteAllBytes(batchFile,new byte[]{7,7,7,7});
                        var savedCtx=SynchronizationContext.Current;
                        var pump=new InlineTestPump();
                        SynchronizationContext.SetSynchronizationContext(pump);
                        ResidentFakes.ResetDropSimulation();
                        using (var guard=new ModifierKeyGuard(IntPtr.Zero))
                        using (var debounce=new System.Windows.Forms.Timer { Interval=120 })
                        using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                        using (var retryTimer=new System.Windows.Forms.Timer { Interval=40 })
                        try
                        {
                            var proj=new TableProjectionCoordinator(()=>IntPtr.Zero,()=>settings,()=>false,()=>false,
                                ResidentFakes.WindowInfo,null,null,null,null,null,null,null);
                            var rpi=new RemotePasteInput(guard,proj);
                            var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>false,
                                ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                                ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{},
                                (s,t)=>(long)Call(tray,"StartLocalHostOnDemandMaterialize",s,t));
                            Put(tray,"_keyGuard",guard);
                            Put(tray,"_projection",proj);
                            Put(tray,"_remotePasteInput",rpi);
                            Put(tray,"_hostFileCoordinator",host);
                            Put(tray,"_remoteVirtualFileDebounceTimer",debounce);
                            Put(tray,"_hostFileDwellTimer",dwell);
                            Put(tray,"_fileWriteRetryTimer",retryTimer);
                            Put(tray,"_pendingRemoteVirtualFileSeq",seq);
                            Put(tray,"_pendingRemoteVirtualFileGen",1L);
                            Put(tray,"_remoteVirtualFileGen",1L);
                            Put(tray,"_virtualFileOwner",ResidentFakes.FileOwner);
                            guard.PasteIntentDetected+=(Action<PasteIntentKind>)Delegate.CreateDelegate(
                                typeof(Action<PasteIntentKind>),tray,typeof(TrayAppContext).GetMethod("OnPasteIntentDetected",Flags));

                            ResidentFakes.Guest=false;
                            ResidentFakes.VirtualFile=true;
                            ResidentFakes.Foreground="Weixin";
                            ResidentFakes.ForegroundHandle=(IntPtr)93;
                            ResidentFakes.Notice="";
                            debounce.Start();

                            ResidentFakes.OnDispatchVirtualFile=(reqPpt,isCancel,onSlow,totMs,stMs,ovRoot,allowN,byp,chkOut,singleMgr,bCand,expSeq)=>
                                Task.FromResult(new RemoteVirtualFileDispatchResult {
                                    Kind=RemoteVirtualFileKind.MaterializedFiles,
                                    FileResult=new RemoteFileMaterializeResult {
                                        Handled=true, BatchDir=batchDir, TotalBytes=4,
                                        LocalFilePaths=new List<string>{ batchFile },
                                        Descriptors=new List<RemoteVirtualFileDescriptor>{ new RemoteVirtualFileDescriptor { RawFileName="pkg.zip", HasFileSize=true, ExpectedSize=4 } },
                                        ActualFileSizes=new List<long>{ 4 }, ActualFileSha256s=new List<string>{ "22" }
                                    }
                                });

                            // Ctrl stages silently, then 120ms probe arms host dwell without re-reading
                            guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,0,0,10);
                            pump.DrainAll();
                            Call(tray,"OnRemoteVirtualFileDebounceTick",null,EventArgs.Empty);
                            pump.DrainAll();
                            Check(host.IsDwelling && ResidentFakes.DispatchCalls==1 && ResidentFakes.DropWriteCalls==0,"dwell not armed cleanly");

                            if (order=="V-first")
                            {
                                guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,0,0,20);
                                Check(ResidentFakes.PublishedDropPaths!=null && ResidentFakes.PublishedDropPaths.Count==1,"V-first empty");
                                if (host.IsDwelling) Call(tray,"OnHostFileDwellTick",null,EventArgs.Empty);
                            }
                            else if (order=="dwell-first")
                            {
                                Call(tray,"OnHostFileDwellTick",null,EventArgs.Empty);
                                // Press V BEFORE pump.DrainAll() executes Task.Yield continuation!
                                guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,0,0,20);
                                Check(ResidentFakes.PublishedDropPaths!=null && ResidentFakes.PublishedDropPaths.Count==1,"dwell-first empty paste");
                            }
                            else
                            {
                                Call(tray,"OnHostFileDwellTick",null,EventArgs.Empty);
                                pump.DrainAll();
                                guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,0,0,20);
                                Check(ResidentFakes.PublishedDropPaths!=null && ResidentFakes.PublishedDropPaths.Count==1,"yield-first empty");
                            }
                            pump.DrainAll();
                            Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.DropEmptyCalls==1 &&
                                ResidentFakes.DropWriteCalls==1 && (int)Field(tray,"_remoteFileBridgeCount")==1,
                                "order "+order+" round "+round+" duplicated or missed: writes="+ResidentFakes.DropWriteCalls);
                            rpi.Dispose();
                        }
                        finally
                        {
                            SynchronizationContext.SetSynchronizationContext(savedCtx);
                            ResidentFakes.ResetDropSimulation();
                            ResidentFakes.Sequence=seq;
                            ResidentFakes.Foreground=savedFg;
                            ResidentFakes.ForegroundHandle=savedHandle;
                            ResidentFakes.VirtualFile=false;
                            ResidentFakes.Notice="";
                            RemoteFilePasteBridge.SafeDeleteDirectory(batchDir);
                        }
                    }
                }
                // Host & Guest PPT staged across 120ms debounce (both ctrl-hold and ctrl-release) MUST reuse staged packet with DispatchCalls == 1!
                foreach (bool guest in new[] { false, true })
                {
                    foreach (bool releaseCtrl in new[] { false, true })
                    {
                        var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                        var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                        Put(tray,"_settings",settings);
                        uint seq=ResidentFakes.Sequence;
                        string savedFg=ResidentFakes.Foreground;
                        IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                        var savedCtx=SynchronizationContext.Current;
                        var pump=new InlineTestPump();
                        SynchronizationContext.SetSynchronizationContext(pump);
                        ResidentFakes.ResetDropSimulation();
                        using (var guard=new ModifierKeyGuard(IntPtr.Zero))
                        using (var debounce=new System.Windows.Forms.Timer { Interval=120 })
                        using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                        try
                        {
                            var proj=new TableProjectionCoordinator(()=>IntPtr.Zero,()=>settings,()=>false,()=>false,
                                ResidentFakes.WindowInfo,null,null,null,null,null,null,null);
                            var rpi=new RemotePasteInput(guard,proj);
                            var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>ResidentFakes.Guest,
                                ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                                ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{}, (s,t)=>1);
                            Put(tray,"_keyGuard",guard);
                            Put(tray,"_projection",proj);
                            Put(tray,"_remotePasteInput",rpi);
                            Put(tray,"_hostFileCoordinator",host);
                            Put(tray,"_remoteVirtualFileDebounceTimer",debounce);
                            Put(tray,"_hostFileDwellTimer",dwell);
                            Put(tray,"_pendingRemoteVirtualFileSeq",seq);
                            Put(tray,"_pendingRemoteVirtualFileGen",1L);
                            Put(tray,"_remoteVirtualFileGen",1L);
                            Put(tray,"_virtualFileOwner",ResidentFakes.FileOwner);
                            guard.PasteIntentDetected+=(Action<PasteIntentKind>)Delegate.CreateDelegate(
                                typeof(Action<PasteIntentKind>),tray,typeof(TrayAppContext).GetMethod("OnPasteIntentDetected",Flags));

                            ResidentFakes.Guest=guest;
                            ResidentFakes.VirtualFile=true;
                            ResidentFakes.Foreground="Weixin";
                            ResidentFakes.ForegroundHandle=(IntPtr)96;
                            ResidentFakes.Notice="";
                            debounce.Start();

                            ResidentFakes.OnDispatchVirtualFile=(reqPpt,isCancel,onSlow,totMs,stMs,ovRoot,allowN,byp,chkOut,singleMgr,bCand,expSeq)=>
                                Task.FromResult(new RemoteVirtualFileDispatchResult {
                                    Kind=RemoteVirtualFileKind.PptPacket,
                                    PptPacket=new PptDecodedPacket { IsBridgeFile=true, Kind=2 }
                                });

                            guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,0,0,10);
                            pump.DrainAll();
                            Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.PptUnpackCalls==0 && Field(tray,"_stagedFileDispatch")!=null,"PPT not staged silently");
                            if (releaseCtrl) guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,1,0,15);
                            Call(tray,"OnRemoteVirtualFileDebounceTick",null,EventArgs.Empty);
                            pump.DrainAll();
                            Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.PptUnpackCalls==1 && Field(tray,"_stagedFileDispatch")==null,
                                "PPT cross-120ms re-read or failed unpack guest="+guest+" release="+releaseCtrl);
                            rpi.Dispose();
                        }
                        finally
                        {
                            SynchronizationContext.SetSynchronizationContext(savedCtx);
                            ResidentFakes.ResetDropSimulation();
                            ResidentFakes.Sequence=seq;
                            ResidentFakes.Guest=false;
                            ResidentFakes.Foreground=savedFg;
                            ResidentFakes.ForegroundHandle=savedHandle;
                            ResidentFakes.VirtualFile=false;
                            ResidentFakes.Notice="";
                        }
                    }
                }
            });
            Test("F09 guest Explorer live-target check revokes early publish across lag, in-flight and busy-retry",delegate {
                foreach (string mode in new[] { "lag-V", "focus-then-V", "in-flight-switch", "direct-in-flight-switch", "busy-focus", "busy-lag-tick" })
                {
                    var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                    var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                    Put(tray,"_settings",settings);
                    uint seq=ResidentFakes.Sequence;
                    string savedFg=ResidentFakes.Foreground;
                    IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                    string batchDir=Directory.CreateDirectory(Path.Combine(ResidentFakes.Root,"f09-"+mode+"-"+Guid.NewGuid().ToString("N").Substring(0,6))).FullName;
                    string batchFile=Path.Combine(batchDir,"pkg.zip");
                    File.WriteAllBytes(batchFile,new byte[]{5,4,3,2});
                    var savedCtx=SynchronizationContext.Current;
                    var pump=new InlineTestPump();
                    SynchronizationContext.SetSynchronizationContext(pump);
                    ResidentFakes.ResetDropSimulation();
                    using (var guard=new ModifierKeyGuard(IntPtr.Zero))
                    using (var debounce=new System.Windows.Forms.Timer { Interval=120 })
                    using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                    using (var retryTimer=new System.Windows.Forms.Timer { Interval=40 })
                    using (var hotkeys=new HotkeyManager(IntPtr.Zero,new KeysFake()))
                    try
                    {
                        var proj=new TableProjectionCoordinator(()=>IntPtr.Zero,()=>settings,()=>false,()=>false,
                            ResidentFakes.WindowInfo,null,null,null,null,null,null,null);
                        var rpi=new RemotePasteInput(guard,proj);
                        var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>true,
                            ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                            ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{}, (s,t)=>1);
                        Put(tray,"_keyGuard",guard);
                        Put(tray,"_hotkeys",hotkeys);
                        Put(tray,"_projection",proj);
                        Put(tray,"_remotePasteInput",rpi);
                        Put(tray,"_hostFileCoordinator",host);
                        Put(tray,"_remoteVirtualFileDebounceTimer",debounce);
                        Put(tray,"_hostFileDwellTimer",dwell);
                        Put(tray,"_fileWriteRetryTimer",retryTimer);
                        Put(tray,"_pendingRemoteVirtualFileSeq",seq);
                        Put(tray,"_pendingRemoteVirtualFileGen",1L);
                        Put(tray,"_remoteVirtualFileGen",1L);
                        Put(tray,"_virtualFileOwner",ResidentFakes.FileOwner);
                        guard.PasteIntentDetected+=(Action<PasteIntentKind>)Delegate.CreateDelegate(
                            typeof(Action<PasteIntentKind>),tray,typeof(TrayAppContext).GetMethod("OnPasteIntentDetected",Flags));

                        ResidentFakes.Guest=true;
                        ResidentFakes.VirtualFile=true;
                        ResidentFakes.Foreground="Weixin";
                        ResidentFakes.ForegroundHandle=(IntPtr)94;
                        ResidentFakes.Notice="";
                        debounce.Start();

                        var gate=new TaskCompletionSource<RemoteVirtualFileDispatchResult>();
                        var okResult=new RemoteVirtualFileDispatchResult {
                            Kind=RemoteVirtualFileKind.MaterializedFiles,
                            FileResult=new RemoteFileMaterializeResult {
                                Handled=true, BatchDir=batchDir, TotalBytes=4,
                                LocalFilePaths=new List<string>{ batchFile },
                                Descriptors=new List<RemoteVirtualFileDescriptor>{ new RemoteVirtualFileDescriptor { RawFileName="pkg.zip", HasFileSize=true, ExpectedSize=4 } },
                                ActualFileSizes=new List<long>{ 4 }, ActualFileSha256s=new List<string>{ "33" }
                            }
                        };
                        ResidentFakes.OnDispatchVirtualFile=(reqPpt,isCancel,onSlow,totMs,stMs,ovRoot,allowN,byp,chkOut,singleMgr,bCand,expSeq)=>
                            (mode=="in-flight-switch" || mode=="direct-in-flight-switch") ? gate.Task : Task.FromResult(okResult);

                        if (mode!="direct-in-flight-switch")
                        {
                            guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,0,0,10);
                            if (mode!="in-flight-switch") pump.DrainAll();
                        }

                        if (mode=="lag-V")
                        {
                            ResidentFakes.Foreground="explorer";
                            ResidentFakes.ForegroundHandle=(IntPtr)95;
                            guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,0,0,20);
                        }
                        else if (mode=="focus-then-V")
                        {
                            ResidentFakes.Foreground="explorer";
                            ResidentFakes.ForegroundHandle=(IntPtr)95;
                            Call(tray,"OnForegroundTargetChanged",ResidentFakes.WindowInfo());
                            guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,0,0,20);
                        }
                        else if (mode=="in-flight-switch" || mode=="direct-in-flight-switch")
                        {
                            if (mode=="direct-in-flight-switch")
                            {
                                // Shift+Insert direct paste chord without prior Ctrl prefetch
                                guard.SimulateRawKeyboardForTest((IntPtr)1,0x10,0x2a,0,0,10);
                                guard.SimulateRawKeyboardForTest((IntPtr)1,0x2d,0x52,0,0,20);
                            }
                            else
                            {
                                guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,0,0,20);
                            }
                            ResidentFakes.Foreground="explorer";
                            ResidentFakes.ForegroundHandle=(IntPtr)95;
                            Call(tray,"OnForegroundTargetChanged",ResidentFakes.WindowInfo());
                            gate.SetResult(okResult);
                        }
                        else if (mode=="busy-focus")
                        {
                            ResidentFakes.DropBusyRemaining=1;
                            guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,0,0,20);
                            Check(retryTimer.Enabled,"busy retry not armed");
                            ResidentFakes.Foreground="explorer";
                            ResidentFakes.ForegroundHandle=(IntPtr)95;
                            Call(tray,"OnForegroundTargetChanged",ResidentFakes.WindowInfo());
                            Check(!retryTimer.Enabled,"busy retry not revoked on Explorer focus");
                        }
                        else
                        {
                            ResidentFakes.DropBusyRemaining=1;
                            guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,0,0,20);
                            Check(retryTimer.Enabled,"busy retry not armed");
                            // Focus notification lagged: live fg is already Explorer when retry tick fires!
                            ResidentFakes.Foreground="explorer";
                            ResidentFakes.ForegroundHandle=(IntPtr)95;
                            Call(tray,"OnFileWriteRetryTick",null,EventArgs.Empty);
                            Check(!retryTimer.Enabled,"busy retry tick did not revoke on live Explorer fg");
                        }
                        pump.DrainAll();

                        Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.DropEmptyCalls==0 &&
                            ResidentFakes.DropWriteCalls==0 && (int)Field(tray,"_remoteFileBridgeCount")==0 &&
                            Field(tray,"_stagedFileDispatch")!=null && Directory.Exists(batchDir) && debounce.Enabled,
                            "guest Explorer mode "+mode+" published early or lost reusable staged copy");
                        rpi.Dispose();
                    }
                    finally
                    {
                        SynchronizationContext.SetSynchronizationContext(savedCtx);
                        ResidentFakes.ResetDropSimulation();
                        ResidentFakes.Sequence=seq;
                        ResidentFakes.Guest=false;
                        ResidentFakes.Foreground=savedFg;
                        ResidentFakes.ForegroundHandle=savedHandle;
                        ResidentFakes.VirtualFile=false;
                        ResidentFakes.Notice="";
                        RemoteFilePasteBridge.SafeDeleteDirectory(batchDir);
                    }
                }
            });
            Test("F10 shared in-flight for guest direct Explorer passive expiry and host slow PPT cross-120ms",delegate {
                // (a) Guest Shift+Insert direct read blocked -> Explorer revokes & restores 120ms -> 120ms fires while STILL blocked -> release -> 1 read, 1 delivery
                foreach (bool ppt in new[] { false, true })
                {
                    var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                    var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                    Put(tray,"_settings",settings);
                    uint seq=ResidentFakes.Sequence;
                    string savedFg=ResidentFakes.Foreground;
                    IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                    string batchDir=Directory.CreateDirectory(Path.Combine(ResidentFakes.Root,"f10-g-"+(ppt?"ppt":"zip")+"-"+Guid.NewGuid().ToString("N").Substring(0,6))).FullName;
                    string batchFile=Path.Combine(batchDir,"pkg.zip");
                    File.WriteAllBytes(batchFile,new byte[]{1,2,3,4});
                    var savedCtx=SynchronizationContext.Current;
                    var pump=new InlineTestPump();
                    SynchronizationContext.SetSynchronizationContext(pump);
                    ResidentFakes.ResetDropSimulation();
                    using (var guard=new ModifierKeyGuard(IntPtr.Zero))
                    using (var debounce=new System.Windows.Forms.Timer { Interval=120 })
                    using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                    using (var retryTimer=new System.Windows.Forms.Timer { Interval=40 })
                    using (var hotkeys=new HotkeyManager(IntPtr.Zero,new KeysFake()))
                    try
                    {
                        var proj=new TableProjectionCoordinator(()=>IntPtr.Zero,()=>settings,()=>false,()=>false,
                            ResidentFakes.WindowInfo,null,null,null,null,null,null,null);
                        var rpi=new RemotePasteInput(guard,proj);
                        var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>true,
                            ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                            ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{}, (s,t)=>1);
                        Put(tray,"_keyGuard",guard); Put(tray,"_hotkeys",hotkeys); Put(tray,"_projection",proj);
                        Put(tray,"_remotePasteInput",rpi); Put(tray,"_hostFileCoordinator",host);
                        Put(tray,"_remoteVirtualFileDebounceTimer",debounce); Put(tray,"_hostFileDwellTimer",dwell);
                        Put(tray,"_fileWriteRetryTimer",retryTimer);
                        Put(tray,"_pendingRemoteVirtualFileSeq",seq); Put(tray,"_pendingRemoteVirtualFileGen",1L);
                        Put(tray,"_remoteVirtualFileGen",1L); Put(tray,"_virtualFileOwner",ResidentFakes.FileOwner);
                        guard.PasteIntentDetected+=(Action<PasteIntentKind>)Delegate.CreateDelegate(
                            typeof(Action<PasteIntentKind>),tray,typeof(TrayAppContext).GetMethod("OnPasteIntentDetected",Flags));

                        ResidentFakes.Guest=true; ResidentFakes.VirtualFile=true;
                        ResidentFakes.Foreground="Weixin"; ResidentFakes.ForegroundHandle=(IntPtr)94;
                        debounce.Start();

                        var gate=new TaskCompletionSource<RemoteVirtualFileDispatchResult>();
                        var okResult=ppt
                            ? new RemoteVirtualFileDispatchResult { Kind=RemoteVirtualFileKind.PptPacket, PptPacket=new PptDecodedPacket { IsBridgeFile=true, Kind=2 } }
                            : new RemoteVirtualFileDispatchResult {
                                Kind=RemoteVirtualFileKind.MaterializedFiles,
                                FileResult=new RemoteFileMaterializeResult {
                                    Handled=true, BatchDir=batchDir, TotalBytes=4, LocalFilePaths=new List<string>{ batchFile },
                                    Descriptors=new List<RemoteVirtualFileDescriptor>{ new RemoteVirtualFileDescriptor { RawFileName="pkg.zip", HasFileSize=true, ExpectedSize=4 } },
                                    ActualFileSizes=new List<long>{ 4 }, ActualFileSha256s=new List<string>{ "44" }
                                }
                            };
                        ResidentFakes.OnDispatchVirtualFile=(reqPpt,isCancel,onSlow,totMs,stMs,ovRoot,allowN,byp,chkOut,singleMgr,bCand,expSeq)=>gate.Task;

                        // Shift+Insert starts direct early read, then switch to Explorer while blocked
                        guard.SimulateRawKeyboardForTest((IntPtr)1,0x10,0x2a,0,0,10);
                        guard.SimulateRawKeyboardForTest((IntPtr)1,0x2d,0x52,0,0,20);
                        ResidentFakes.Foreground="explorer"; ResidentFakes.ForegroundHandle=(IntPtr)95;
                        Call(tray,"OnForegroundTargetChanged",ResidentFakes.WindowInfo());
                        Check(debounce.Enabled && ResidentFakes.DispatchCalls==1,"restored debounce not armed");

                        // 120ms passive debounce fires WHILE direct read is still in-flight!
                        Call(tray,"OnRemoteVirtualFileDebounceTick",null,EventArgs.Empty);
                        Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.DropEmptyCalls==0 && ResidentFakes.PptUnpackCalls==0,
                            "restored passive debounce triggered duplicate read on ppt="+ppt);

                        // Unblock single in-flight read -> passive delivery completes once!
                        gate.SetResult(okResult);
                        pump.DrainAll();
                        Check(ResidentFakes.DispatchCalls==1 && (ppt ? ResidentFakes.PptUnpackCalls==1 : ResidentFakes.DropWriteCalls==1),
                            "shared direct-passive did not deliver once on ppt="+ppt);
                        rpi.Dispose();
                    }
                    finally
                    {
                        SynchronizationContext.SetSynchronizationContext(savedCtx);
                        ResidentFakes.ResetDropSimulation();
                        ResidentFakes.Sequence=seq; ResidentFakes.Guest=false;
                        ResidentFakes.Foreground=savedFg; ResidentFakes.ForegroundHandle=savedHandle;
                        ResidentFakes.VirtualFile=false; ResidentFakes.Notice="";
                        RemoteFilePasteBridge.SafeDeleteDirectory(batchDir);
                    }
                }
                // (b) Host slow PPT in-flight crosses 120ms debounce (hold & release) -> 1 read, 1 unpack!
                foreach (bool releaseBeforeProbe in new[] { false, true })
                {
                    var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                    var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                    Put(tray,"_settings",settings);
                    uint seq=ResidentFakes.Sequence;
                    string savedFg=ResidentFakes.Foreground;
                    IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                    var savedCtx=SynchronizationContext.Current;
                    var pump=new InlineTestPump();
                    SynchronizationContext.SetSynchronizationContext(pump);
                    ResidentFakes.ResetDropSimulation();
                    using (var guard=new ModifierKeyGuard(IntPtr.Zero))
                    using (var debounce=new System.Windows.Forms.Timer { Interval=120 })
                    using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                    try
                    {
                        var proj=new TableProjectionCoordinator(()=>IntPtr.Zero,()=>settings,()=>false,()=>false,
                            ResidentFakes.WindowInfo,null,null,null,null,null,null,null);
                        var rpi=new RemotePasteInput(guard,proj);
                        var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>false,
                            ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                            ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{}, (s,t)=>1);
                        Put(tray,"_keyGuard",guard); Put(tray,"_projection",proj);
                        Put(tray,"_remotePasteInput",rpi); Put(tray,"_hostFileCoordinator",host);
                        Put(tray,"_remoteVirtualFileDebounceTimer",debounce); Put(tray,"_hostFileDwellTimer",dwell);
                        Put(tray,"_pendingRemoteVirtualFileSeq",seq); Put(tray,"_pendingRemoteVirtualFileGen",1L);
                        Put(tray,"_remoteVirtualFileGen",1L); Put(tray,"_virtualFileOwner",ResidentFakes.FileOwner);
                        guard.PasteIntentDetected+=(Action<PasteIntentKind>)Delegate.CreateDelegate(
                            typeof(Action<PasteIntentKind>),tray,typeof(TrayAppContext).GetMethod("OnPasteIntentDetected",Flags));

                        ResidentFakes.Guest=false; ResidentFakes.VirtualFile=true;
                        ResidentFakes.Foreground="Weixin"; ResidentFakes.ForegroundHandle=(IntPtr)97;
                        debounce.Start();

                        var gate=new TaskCompletionSource<RemoteVirtualFileDispatchResult>();
                        ResidentFakes.OnDispatchVirtualFile=(reqPpt,isCancel,onSlow,totMs,stMs,ovRoot,allowN,byp,chkOut,singleMgr,bCand,expSeq)=>gate.Task;

                        guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,0,0,10);
                        if (releaseBeforeProbe) guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,1,0,15);
                        Call(tray,"OnRemoteVirtualFileDebounceTick",null,EventArgs.Empty);
                        Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.PptUnpackCalls==0,"host slow PPT re-read at 120ms");

                        gate.SetResult(new RemoteVirtualFileDispatchResult { Kind=RemoteVirtualFileKind.PptPacket, PptPacket=new PptDecodedPacket { IsBridgeFile=true, Kind=2 } });
                        pump.DrainAll();
                        Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.PptUnpackCalls==1,"host slow PPT did not unpack once on completion");
                        rpi.Dispose();
                    }
                    finally
                    {
                        SynchronizationContext.SetSynchronizationContext(savedCtx);
                        ResidentFakes.ResetDropSimulation();
                        ResidentFakes.Sequence=seq; ResidentFakes.Guest=false;
                        ResidentFakes.Foreground=savedFg; ResidentFakes.ForegroundHandle=savedHandle;
                        ResidentFakes.VirtualFile=false; ResidentFakes.Notice="";
                    }
                }
            });
            Test("F11 host dwell-yield passive publish survives Ctrl-up and Ctrl+A while aborting on pause/new/Explorer",delegate {
                foreach (string mode in new[] { "release-between", "ctrl-a-between", "pause-between", "focus-between" })
                {
                    var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                    var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                    Put(tray,"_settings",settings);
                    uint seq=ResidentFakes.Sequence;
                    string savedFg=ResidentFakes.Foreground;
                    IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                    string batchDir=Directory.CreateDirectory(Path.Combine(ResidentFakes.Root,"f11-"+mode+"-"+Guid.NewGuid().ToString("N").Substring(0,6))).FullName;
                    string batchFile=Path.Combine(batchDir,"pkg.zip");
                    File.WriteAllBytes(batchFile,new byte[]{9,9,9,9});
                    var savedCtx=SynchronizationContext.Current;
                    var pump=new InlineTestPump();
                    SynchronizationContext.SetSynchronizationContext(pump);
                    ResidentFakes.ResetDropSimulation();
                    using (var guard=new ModifierKeyGuard(IntPtr.Zero))
                    using (var debounce=new System.Windows.Forms.Timer { Interval=120 })
                    using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                    using (var retryTimer=new System.Windows.Forms.Timer { Interval=40 })
                    using (var hotkeys=new HotkeyManager(IntPtr.Zero,new KeysFake()))
                    try
                    {
                        var proj=new TableProjectionCoordinator(()=>IntPtr.Zero,()=>settings,()=>false,()=>false,
                            ResidentFakes.WindowInfo,null,null,null,null,null,null,null);
                        var rpi=new RemotePasteInput(guard,proj);
                        var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>false,
                            ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                            ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{},
                            (s,t)=>(long)Call(tray,"StartLocalHostOnDemandMaterialize",s,t));
                        Put(tray,"_keyGuard",guard); Put(tray,"_hotkeys",hotkeys); Put(tray,"_projection",proj);
                        Put(tray,"_remotePasteInput",rpi); Put(tray,"_hostFileCoordinator",host);
                        Put(tray,"_remoteVirtualFileDebounceTimer",debounce); Put(tray,"_hostFileDwellTimer",dwell);
                        Put(tray,"_fileWriteRetryTimer",retryTimer);
                        Put(tray,"_pendingRemoteVirtualFileSeq",seq); Put(tray,"_pendingRemoteVirtualFileGen",1L);
                        Put(tray,"_remoteVirtualFileGen",1L); Put(tray,"_virtualFileOwner",ResidentFakes.FileOwner);
                        guard.PasteIntentDetected+=(Action<PasteIntentKind>)Delegate.CreateDelegate(
                            typeof(Action<PasteIntentKind>),tray,typeof(TrayAppContext).GetMethod("OnPasteIntentDetected",Flags));

                        ResidentFakes.Guest=false; ResidentFakes.VirtualFile=true;
                        ResidentFakes.Foreground="Weixin"; ResidentFakes.ForegroundHandle=(IntPtr)98;
                        debounce.Start();

                        ResidentFakes.OnDispatchVirtualFile=(reqPpt,isCancel,onSlow,totMs,stMs,ovRoot,allowN,byp,chkOut,singleMgr,bCand,expSeq)=>
                            Task.FromResult(new RemoteVirtualFileDispatchResult {
                                Kind=RemoteVirtualFileKind.MaterializedFiles,
                                FileResult=new RemoteFileMaterializeResult {
                                    Handled=true, BatchDir=batchDir, TotalBytes=4, LocalFilePaths=new List<string>{ batchFile },
                                    Descriptors=new List<RemoteVirtualFileDescriptor>{ new RemoteVirtualFileDescriptor { RawFileName="pkg.zip", HasFileSize=true, ExpectedSize=4 } },
                                    ActualFileSizes=new List<long>{ 4 }, ActualFileSha256s=new List<string>{ "55" }
                                }
                            });

                        guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,0,0,10);
                        pump.DrainAll();
                        Call(tray,"OnRemoteVirtualFileDebounceTick",null,EventArgs.Empty);
                        pump.DrainAll();
                        Call(tray,"OnHostFileDwellTick",null,EventArgs.Empty);

                        if (mode=="release-between") guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,1,0,20);
                        else if (mode=="ctrl-a-between") guard.SimulateRawKeyboardForTest((IntPtr)1,0x41,0x1e,0,0,20);
                        else if (mode=="pause-between") { settings.Enabled=false; Call(tray,"CancelPendingRemoteVirtualFileDispatch"); }
                        else { ResidentFakes.Foreground="explorer"; ResidentFakes.ForegroundHandle=(IntPtr)99; Call(tray,"OnForegroundTargetChanged",ResidentFakes.WindowInfo()); }

                        pump.DrainAll();
                        bool shouldPublish = mode=="release-between" || mode=="ctrl-a-between";
                        Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.DropWriteCalls==(shouldPublish?1:0),
                            "handoff mode "+mode+" wrong writes="+ResidentFakes.DropWriteCalls);
                        if (mode=="pause-between") Check(!Directory.Exists(batchDir),"pause did not clean dir");
                        rpi.Dispose();
                    }
                    finally
                    {
                        SynchronizationContext.SetSynchronizationContext(savedCtx);
                        ResidentFakes.ResetDropSimulation();
                        ResidentFakes.Sequence=seq; ResidentFakes.Guest=false;
                        ResidentFakes.Foreground=savedFg; ResidentFakes.ForegroundHandle=savedHandle;
                        ResidentFakes.VirtualFile=false; ResidentFakes.Notice="";
                        RemoteFilePasteBridge.SafeDeleteDirectory(batchDir);
                    }
                }
            });
            Test("F12 guest early PPT lock-time switch to Explorer aborts empty, re-stages and delivers passively",delegate {
                var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                Put(tray,"_settings",settings);
                uint seq=ResidentFakes.Sequence;
                string savedFg=ResidentFakes.Foreground;
                IntPtr savedHandle=ResidentFakes.ForegroundHandle;
                var savedCtx=SynchronizationContext.Current;
                var pump=new InlineTestPump();
                SynchronizationContext.SetSynchronizationContext(pump);
                ResidentFakes.ResetDropSimulation();
                using (var guard=new ModifierKeyGuard(IntPtr.Zero))
                using (var debounce=new System.Windows.Forms.Timer { Interval=120 })
                using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                try
                {
                    var proj=new TableProjectionCoordinator(()=>IntPtr.Zero,()=>settings,()=>false,()=>false,
                        ResidentFakes.WindowInfo,null,null,null,null,null,null,null);
                    var rpi=new RemotePasteInput(guard,proj);
                    var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>true,
                        ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                        ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{}, (s,t)=>1);
                    Put(tray,"_keyGuard",guard); Put(tray,"_projection",proj);
                    Put(tray,"_remotePasteInput",rpi); Put(tray,"_hostFileCoordinator",host);
                    Put(tray,"_remoteVirtualFileDebounceTimer",debounce); Put(tray,"_hostFileDwellTimer",dwell);
                    Put(tray,"_pendingRemoteVirtualFileSeq",seq); Put(tray,"_pendingRemoteVirtualFileGen",1L);
                    Put(tray,"_remoteVirtualFileGen",1L); Put(tray,"_virtualFileOwner",ResidentFakes.FileOwner);
                    guard.PasteIntentDetected+=(Action<PasteIntentKind>)Delegate.CreateDelegate(
                        typeof(Action<PasteIntentKind>),tray,typeof(TrayAppContext).GetMethod("OnPasteIntentDetected",Flags));

                    ResidentFakes.Guest=true; ResidentFakes.VirtualFile=true;
                    ResidentFakes.Foreground="Weixin"; ResidentFakes.ForegroundHandle=(IntPtr)94;
                    debounce.Start();
                    ResidentFakes.OnDispatchVirtualFile=(reqPpt,isCancel,onSlow,totMs,stMs,ovRoot,allowN,byp,chkOut,singleMgr,bCand,expSeq)=>
                        Task.FromResult(new RemoteVirtualFileDispatchResult { Kind=RemoteVirtualFileKind.PptPacket, PptPacket=new PptDecodedPacket { IsBridgeFile=true, Kind=2 } });

                    guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,0,0,10);
                    pump.DrainAll();
                    // Switch to Explorer right inside OpenClipboard before EmptyClipboard!
                    ResidentFakes.BeforePptOpen=()=>{ ResidentFakes.Foreground="explorer"; ResidentFakes.ForegroundHandle=(IntPtr)95; };
                    guard.SimulateRawKeyboardForTest((IntPtr)1,0x56,0x2f,0,0,20);
                    pump.DrainAll();
                    Check(ResidentFakes.PptUnpackCalls==0 && ResidentFakes.VirtualFile && Field(tray,"_stagedFileDispatch")!=null && debounce.Enabled,
                        "guest early PPT emptied under Explorer or failed to re-stage/restore passive debounce");
                    // Passive 120ms debounce now delivers once with 0 extra reads!
                    Call(tray,"OnRemoteVirtualFileDebounceTick",null,EventArgs.Empty);
                    pump.DrainAll();
                    Check(ResidentFakes.DispatchCalls==1 && ResidentFakes.PptUnpackCalls==1 && !ResidentFakes.VirtualFile,"passive PPT failed after lock-time revoke");
                    rpi.Dispose();
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(savedCtx);
                    ResidentFakes.ResetDropSimulation();
                    ResidentFakes.Sequence=seq; ResidentFakes.Guest=false;
                    ResidentFakes.Foreground=savedFg; ResidentFakes.ForegroundHandle=savedHandle;
                    ResidentFakes.VirtualFile=false; ResidentFakes.Notice="";
                }
            });
            Test("F13 active idle TTL deletes unclaimed staged dir without keypress and Dispose cleans busy retries but keeps published dir",delegate {
                // (a) Active idle TTL deletes unclaimed staged dir automatically without any keypress/clipboard event
                {
                    var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                    var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                    Put(tray,"_settings",settings);
                    Put(tray,"_stagedFileTtlMs",120);
                    string batchDir=Directory.CreateDirectory(Path.Combine(ResidentFakes.Root,"f13-ttl-"+Guid.NewGuid().ToString("N").Substring(0,6))).FullName;
                    string batchFile=Path.Combine(batchDir,"pkg.zip");
                    File.WriteAllBytes(batchFile,new byte[]{3,3,3,3});
                    var savedCtx=SynchronizationContext.Current;
                    var pump=new InlineTestPump();
                    SynchronizationContext.SetSynchronizationContext(pump);
                    try
                    {
                        var disp=new RemoteVirtualFileDispatchResult {
                            Kind=RemoteVirtualFileKind.MaterializedFiles,
                            FileResult=new RemoteFileMaterializeResult { Handled=true, BatchDir=batchDir, TotalBytes=4, LocalFilePaths=new List<string>{ batchFile } }
                        };
                        Call(tray,"StageDispatchResult",disp,ResidentFakes.Sequence,ResidentFakes.FileOwner,true,DateTime.UtcNow,Stopwatch.StartNew());
                        Check(Directory.Exists(batchDir) && Field(tray,"_stagedFileDispatch")!=null,"staged dir missing");
                        var sw=Stopwatch.StartNew();
                        while (sw.ElapsedMilliseconds<600 && Directory.Exists(batchDir)) { pump.DrainAll(); Thread.Sleep(15); }
                        pump.DrainAll();
                        Check(!Directory.Exists(batchDir) && Field(tray,"_stagedFileDispatch")==null,"active idle TTL did not delete staged dir without keypress");
                        tray.Dispose();
                    }
                    finally
                    {
                        SynchronizationContext.SetSynchronizationContext(savedCtx);
                        RemoteFilePasteBridge.SafeDeleteDirectory(batchDir);
                    }
                }
                // (b) Dispose cleans unpublished Host & Guest busy-write retries, and NEVER deletes an already-published batch directory
                foreach (bool guest in new[] { false, true })
                {
                    var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                    var settings=new AppSettings { Enabled=true, PptBridgeEnabled=true };
                    Put(tray,"_settings",settings);
                    uint seq=ResidentFakes.Sequence;
                    string savedFg=ResidentFakes.Foreground;
                    string busyDir=Directory.CreateDirectory(Path.Combine(ResidentFakes.Root,"f13-busy-"+guest+"-"+Guid.NewGuid().ToString("N").Substring(0,6))).FullName;
                    string busyFile=Path.Combine(busyDir,"busy.zip"); File.WriteAllBytes(busyFile,new byte[]{8,8});
                    string pubDir=Directory.CreateDirectory(Path.Combine(ResidentFakes.Root,"f13-pub-"+guest+"-"+Guid.NewGuid().ToString("N").Substring(0,6))).FullName;
                    string pubFile=Path.Combine(pubDir,"pub.zip"); File.WriteAllBytes(pubFile,new byte[]{9,9});
                    using (var debounce=new System.Windows.Forms.Timer { Interval=120 })
                    using (var dwell=new System.Windows.Forms.Timer { Interval=200 })
                    using (var retryTimer=new System.Windows.Forms.Timer { Interval=40 })
                    try
                    {
                        ResidentFakes.ResetDropSimulation();
                        ResidentFakes.Guest=guest; ResidentFakes.VirtualFile=true; ResidentFakes.Foreground="Weixin";
                        var host=new LocalHostRemoteFileCoordinator(()=>settings.Enabled,()=>settings.PptBridgeEnabled,()=>ResidentFakes.Guest,
                            ()=>ResidentFakes.Sequence,()=>ResidentFakes.VirtualFile,()=>ResidentFakes.Foreground,
                            ms=>{ dwell.Interval=ms; dwell.Start(); },()=>dwell.Stop(),()=>{}, (s,t)=>1,
                            null,null,200,ms=>{ retryTimer.Interval=ms; retryTimer.Start(); },()=>retryTimer.Stop());
                        Put(tray,"_hostFileCoordinator",host);
                        Put(tray,"_remoteVirtualFileDebounceTimer",debounce);
                        Put(tray,"_hostFileDwellTimer",dwell);
                        Put(tray,"_fileWriteRetryTimer",retryTimer);
                        Put(tray,"_remoteVirtualFileGen",1L);

                        // First publish pubDir normally -> MUST survive Dispose!
                        var pubRes=new RemoteFileMaterializeResult { Handled=true, BatchDir=pubDir, TotalBytes=2, LocalFilePaths=new List<string>{ pubFile } };
                        uint newSeq;
                        Check(ResidentFakes.WriteDropFiles(IntPtr.Zero,pubRes.LocalFilePaths,seq,out newSeq)==ClipboardWriteStatus.Success,"pub write");

                        // Now arm an unpublished busy-write retry holding busyDir -> MUST be deleted by Dispose!
                        seq=ResidentFakes.Sequence; ResidentFakes.VirtualFile=true;
                        var busyRes=new RemoteFileMaterializeResult { Handled=true, BatchDir=busyDir, TotalBytes=2, LocalFilePaths=new List<string>{ busyFile } };
                        if (guest)
                            Call(tray,"ScheduleGuestFileWriteRetry",seq,1L,(Func<ClipboardWriteStatus>)(()=>ClipboardWriteStatus.ClipboardBusy),
                                (Action)(()=>{}),(Action)(()=>{ busyRes.Discard(); }),false,(Action)null);
                        else
                            Check(host.ScheduleBusyWriteRetry(seq,1L,()=>ClipboardWriteStatus.ClipboardBusy,()=>{},()=>{ busyRes.Discard(); }),"host busy arm");

                        tray.Dispose();
                        Check(!Directory.Exists(busyDir),"Dispose leaked unpublished busy retry dir guest="+guest);
                        Check(Directory.Exists(pubDir) && File.Exists(pubFile),"Dispose deleted already-published dir guest="+guest);
                    }
                    finally
                    {
                        ResidentFakes.ResetDropSimulation();
                        ResidentFakes.Sequence=seq; ResidentFakes.Guest=false; ResidentFakes.Foreground=savedFg; ResidentFakes.VirtualFile=false;
                        RemoteFilePasteBridge.SafeDeleteDirectory(busyDir);
                        RemoteFilePasteBridge.SafeDeleteDirectory(pubDir);
                    }
                }
            });
            Test("S12 failure feedback after Empty is bound to the exact attempt", delegate {
                var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                Put(tray,"_settings",new AppSettings {Enabled=true,PptBridgeEnabled=true});
                uint seq=ResidentFakes.Sequence;
                Put(tray,"_earlyFilePasteSeq",seq);
                ResidentFakes.Notice="";
                try
                {
                    ResidentFakes.Sequence=seq+2;
                    Call(tray,"FinishPendingFilePaste",seq,0L,seq+1,"old");
                    Check(ResidentFakes.Notice=="","failure covered newer copy");
                    ResidentFakes.Sequence=seq+1;
                    Call(tray,"FinishPendingFilePaste",seq,1L,seq+1,"wrong generation");
                    Check(ResidentFakes.Notice=="","stale attempt notified");
                    Call(tray,"FinishPendingFilePaste",seq,0L,seq+1,"refused");
                    Call(tray,"FinishPendingFilePaste",seq,0L,seq+1,"again");
                    Check(ResidentFakes.Notice=="refused","missing or duplicate terminal notice");
                }
                finally { ResidentFakes.Sequence=seq; ResidentFakes.Notice=""; }
            });
            Test("S09 tray timer disposal exactly once", delegate {
                var tray = (TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                int disposed = 0, count = 0;
                foreach (var f in typeof(TrayAppContext).GetFields(Flags))
                {
                    if (f.FieldType != typeof(System.Windows.Forms.Timer)) continue;
                    var timer = new System.Windows.Forms.Timer();
                    timer.Disposed += delegate { disposed++; };
                    f.SetValue(tray, timer);
                    ++count;
                }
                Call(tray, "DisposeTimersOnce"); tray.Dispose();
                Check(count >= 8 && disposed == count, "timers=" + disposed + "/" + count);
            });
            string file = AppSettings.SettingsPath;
            Test("S03 migration and invalid bounds", delegate {
                File.WriteAllText(file, "{\"ConfigVersion\":5,\"AutoMode\":false,\"RenderScale\":8,\"MaxRows\":0}");
                var s = AppSettings.Load();
                Check(s.ConfigVersion == 6 && !s.TableAutoImageEnabled && s.HotkeyPin == "F3" && s.RenderScale == 1.5 && s.MaxRows == 200, "migration");
                Check(AppSettings.Load().ConfigVersion == 6, "persistence");
            });
            Test("S13 v5 migration refused before tray subscription remains visible", delegate {
                string original="{\"ConfigVersion\":5,\"AutoMode\":false,\"MaxRows\":195}";
                File.WriteAllText(file,original);
                AppSettings s;
                using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    s=AppSettings.Load();
                    Check(s.LoadFailed && s.MigrationSaveFailed && s.MaxRows==195 && !s.TableAutoImageEnabled &&
                        File.ReadAllText(file)==original,"migration silently changed the source");
                    var tray=(TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
                    Put(tray,"_settings",s);
                    ResidentFakes.Notice="";
                    Call(tray,"SubscribeToSettingsWarnings");
                    Check(ResidentFakes.Notice.Contains("升级") && ResidentFakes.Notice.Contains("未能保存"),"missing startup warning");
                    s.Save();
                    Check(ResidentFakes.Notice.Contains("设置未保存"),"subsequent refusal lost");
                }
                s.Save();
                var saved=AppSettings.Load();
                Check(!s.LoadFailed && !s.MigrationSaveFailed && !saved.LoadFailed && saved.MaxRows==195 &&
                    !saved.TableAutoImageEnabled && File.ReadAllText(file).Contains("\"ConfigVersion\":6"),"migration retry failed");
                ResidentFakes.Notice="";
            });
            Test("S14 locked original survives failed toggles and recovers after replace refusal",delegate {
                string original="{\"ConfigVersion\":6,\"HotkeyPin\":\"Ctrl+F7\",\"MaxRows\":195,\"AutoMode\":false}";
                File.WriteAllText(file,original);
                AppSettings s;
                int notices=0, recovered=0;
                using (File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                {
                    s=AppSettings.Load();
                    Check(s.LoadFailed && !s.MigrationSaveFailed,"missing read failure");
                    s.SaveFailed+=delegate { notices++; };
                    s.ReadRecovered+=delegate { recovered++; };
                    s.ShowNotification=true;
                    s.Save();
                    s.BrowserOnly=true;
                    s.Save();
                    Check(notices==2 && recovered==0 && s.LoadFailed,"persistent lock ignored");
                }
                Check(File.ReadAllText(file)==original,"default values overwrote original");
                using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read)) s.Save();
                Check(notices==3 && recovered==0 && s.LoadFailed && File.ReadAllText(file)==original,"failed commit consumed recovery");
                File.WriteAllText(file,original.Replace("195","194"));
                s.Save();
                Check(recovered==1 && !s.LoadFailed && s.HotkeyPin=="Ctrl+F7" && !s.AutoMode && s.MaxRows==194,
                    "in-memory copy missed recovered options");
                s.IncludeSingleCell=true; s.Save();
                var saved=AppSettings.Load();
                Check(saved.HotkeyPin=="Ctrl+F7" && saved.MaxRows==194 && saved.ShowNotification && !saved.AutoMode &&
                    saved.BrowserOnly && saved.IncludeSingleCell && recovered==1 && notices==3 &&
                    Directory.GetFiles(AppSettings.DataDir,"*.tmp").Length==0,"subsequent save reset fields or leaked a temporary file");
            });
            Test("S15 unreadable JSON or lost original never permits fallback overwrite",delegate {
                const string invalid="{\"Enabled\":";
                File.WriteAllText(file,invalid);
                var s=AppSettings.Load();
                int notices=0;
                s.SaveFailed+=delegate {notices++;};
                s.ShowNotification=true; s.Save();
                Check(notices==1 && s.LoadFailed && File.ReadAllText(file)==invalid,"invalid original replaced");
                File.Delete(file);
                s.Save();
                Check(notices==2 && s.LoadFailed && !File.Exists(file),"missing original recreated");
                var fresh=AppSettings.Load();
                Check(!fresh.LoadFailed,"new install reported corruption");
                fresh.Save();
                Check(File.Exists(file) && !AppSettings.Load().LoadFailed,"fresh initial save failed");
            });
            Test("S16 explicit defaults after temporary read failure survive a second refusal", delegate {
                const string original="{\"ConfigVersion\":6,\"HotkeyPin\":\"Ctrl+F7\",\"HotkeyCapture\":\"Ctrl+F8\","+
                    "\"BrowserOnly\":true,\"MaxRows\":195,\"RenderScale\":2,\"Extra\":{\"note\":\"original\"}}";
                File.WriteAllText(file,original);
                AppSettings s;
                using (File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                {
                    s=AppSettings.Load();
                    Check(s.LoadFailed,"missing read failure");
                    s.HotkeyPin="F6";
                    s.BrowserOnly=true;
                    s.RenderScale=2.5;
                    s.Save();
                    s.HotkeyPin="F3";
                    s.BrowserOnly=false;
                    s.RenderScale=1.5;
                }
                using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read)) s.Save();
                Check(s.LoadFailed && File.ReadAllText(file)==original,"write refusal destroyed original or lost edits");
                File.WriteAllText(file,original.Replace("195","194").Replace("original","newer"));
                s.Save();
                var saved=AppSettings.Load();
                Check(!s.LoadFailed && !saved.LoadFailed && saved.HotkeyPin=="F3" && !saved.BrowserOnly &&
                    saved.RenderScale==1.5 && saved.HotkeyCapture=="Ctrl+F8" && saved.MaxRows==194 &&
                    File.ReadAllText(file).Contains("\"note\":\"newer\""),"did not merge explicit defaults into latest options");
                s.ShowNotification=true;
                s.Save();
                Check(File.ReadAllText(file).Contains("\"note\":\"newer\"") && !File.ReadAllText(file).Contains("_recoveryEdits"),
                    "lost extension data or serialized internal recovery state");
            });
            Test("S17 failed migration reloads updated v5 before saving only user edits", delegate {
                const string v5="{\"ConfigVersion\":5,\"AutoMode\":false,\"MaxRows\":195,\"BrowserOnly\":true}";
                File.WriteAllText(file,v5);
                AppSettings s;
                int recovered=0;
                using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    s=AppSettings.Load();
                    s.ReadRecovered+=delegate {recovered++;};
                    s.ShowNotification=true;
                    s.Save();
                    Check(s.LoadFailed && s.MigrationSaveFailed && recovered==0 && File.ReadAllText(file)==v5,"premature migration");
                }
                File.WriteAllText(file,v5.Replace("195","194").Replace("true}","true,\"HotkeyPin\":\"Ctrl+F7\",\"CaptureEnabled\":false}"));
                s.Save();
                var saved=AppSettings.Load();
                Check(!s.LoadFailed && !s.MigrationSaveFailed && recovered==1 && s.HotkeyPin=="Ctrl+F7" &&
                    saved.ConfigVersion==6 && saved.MaxRows==194 && saved.BrowserOnly && saved.ShowNotification &&
                    !saved.TableAutoImageEnabled && !saved.CaptureEnabled && saved.HotkeyPin=="Ctrl+F7","stale migration overwrite");
            });
            Test("S18 failed migration never overwrites a damaged or removed original", delegate {
                const string v5="{\"ConfigVersion\":5,\"MaxRows\":195}";
                File.WriteAllText(file,v5);
                AppSettings s;
                using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read)) s=AppSettings.Load();
                int notices=0;
                s.SaveFailed+=delegate {notices++;};
                s.HotkeyPin="F6";
                File.WriteAllText(file,"{");
                s.Save();
                Check(notices==1 && s.LoadFailed && File.ReadAllText(file)=="{","malformed file overwritten");
                File.Delete(file);
                s.Save();
                Check(notices==2 && s.LoadFailed && !File.Exists(file),"missing file recreated");
                File.WriteAllText(file,"{\"ConfigVersion\":6,\"HotkeyPin\":\"Ctrl+F8\",\"MaxRows\":194}");
                s.Save();
                Check(!s.LoadFailed && s.HotkeyPin=="F6" && AppSettings.Load().MaxRows==194,"updated v6 not honored");
            });
            Test("S19 assigning an unchanged temporary default must not count as an edit", delegate {
                const string text="{\"ConfigVersion\":6,\"HotkeyPin\":\"Ctrl+F7\",\"Enabled\":false,\"MaxRows\":189}";
                File.WriteAllText(file,text);
                AppSettings s;
                using (File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                {
                    s=AppSettings.Load();
                    s.HotkeyPin="F3"; s.Enabled=true;
                    s.ShowNotification=true;
                }
                s.Save();
                Check(!s.LoadFailed && s.HotkeyPin=="Ctrl+F7" && !s.Enabled && s.ShowNotification && s.MaxRows==189,
                    "unchanged defaults replaced original options");
            });
            Test("S04 corrupted JSON with explicit warning", delegate {
                File.WriteAllText(file, "{\"Enabled\":");
                var s = AppSettings.Load();
                Check(s.ConfigVersion == 6 && File.ReadAllText(file) == "{\"Enabled\":", "lost original");
                var f = typeof(AppSettings).GetProperty("LoadFailed", Flags);
                Check(f != null && (bool)f.GetValue(s), "silent default reset");
            });
            Test("S05 reject NaN render scale", delegate {
                File.WriteAllText(file, "{\"RenderScale\":\"NaN\",\"Enabled\":false}");
                var s = AppSettings.Load();
                Check(s.RenderScale == 1.5 && !s.Enabled, "scale=" + s.RenderScale);
            });
            Test("S06 atomic settings snapshot for existing readers", delegate {
                var s = new AppSettings { HotkeyPin = "Ctrl+F2" }; s.Save();
                string first = File.ReadAllText(file);
                using (var f = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(f))
                {
                    s.HotkeyPin = "Ctrl+F7"; s.Save();
                    Check(reader.ReadToEnd() == first, "existing reader sees overwritten file");
                }
                Check(AppSettings.Load().HotkeyPin == "Ctrl+F7", "stale value");
            });
            Test("S07 locked settings preserve data and notify", delegate {
                var s = new AppSettings(); s.Save();
                string saved = File.ReadAllText(file);
                s.Enabled = false;
                var ev = typeof(AppSettings).GetEvent("SaveFailed", Flags);
                int notices = 0;
                if (ev != null) ev.GetAddMethod(true).Invoke(s, new object[] { (Action)delegate { ++notices; } });
                using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) s.Save();
                Check(File.ReadAllText(file) == saved && Directory.GetFiles(AppSettings.DataDir, "*.tmp").Length == 0, "settings damaged or residue");
                Check(notices == 1, "notifications=" + notices);
            });
        }

        static void Pins()
        {
            using (var b = new Bitmap(320, 180))
            {
                Point anchor = new Point(-1700, -210);
                Test("P01 negative monitor, long image and DPI", delegate {
                    using (var tall = new Bitmap(320, 8000))
                    {
                        tall.SetResolution(192f,192f);
                        using (var p = new PinWindowForm(tall, anchor, null, null, null))
                        {
                            Check(p.Left < 0 && p.Top >= ResidentMonitor.Area.Top && p.Top < ResidentMonitor.Area.Bottom && (double)Field(p, "_zoom") >= .20, "placement");
                            Check(((Bitmap)Field(p, "_image")).Size == tall.Size, "lost resolution");
                        }
                    }
                });
                Test("P02 release pin and owned menu twice", delegate {
                    var p = new PinWindowForm(b, anchor, null, null, null);
                    var menu = p.ContextMenuStrip;
                    p.Dispose(); p.Dispose();
                    Check(Field(p, "_image") == null && menu.IsDisposed, "menu disposed=" + menu.IsDisposed);
                });
                Test("P10 menu opens twice without duplicate items", delegate {
                    using (var p = new PinWindowForm(b, anchor, null, null, null))
                    {
                        var menu = p.ContextMenuStrip;
                        for (int i=0; i<2; ++i)
                        {
                            var e = new System.ComponentModel.CancelEventArgs(menu.Items.Count == 0);
                            Call(menu, "OnOpening", e);
                            Check(!e.Cancel && menu.Items.Count == 10 && menu.Items[0].Text == "复制图片" &&
                                menu.Items[9].Text == "关闭全部贴图", "incomplete or canceled menu");
                        }
                    }
                });
                Test("P03 direct disposal removes manager entry", delegate {
                    using (var m = new PinManager(null, null))
                    {
                        m.PinBitmap(b, anchor).Dispose(); Check(m.ActiveCount == 0, "count=" + m.ActiveCount);
                        m.CloseAll(); m.Dispose(); Check(m.PinBitmap(b, anchor) == null, "revived after Dispose");
                    }
                });
                Test("P04 show failure rolls back", delegate {
                    using (var m = new PinManager(null, null))
                    {
                        ResidentFakes.FailShow = true;
                        try { m.PinBitmap(b, anchor); } catch (InvalidOperationException) { }
                        finally { ResidentFakes.FailShow = false; }
                        Check(m.ActiveCount == 0, "count=" + m.ActiveCount);
                    }
                });
                Test("P05 drag loses capture", delegate {
                    using (var p = new PinWindowForm(b, anchor, null, null, null))
                    {
                        Put(p, "_isDragging", true); Call(p, "OnMouseCaptureChanged", EventArgs.Empty);
                        Check(!(bool)Field(p, "_isDragging"), "drag remains active");
                    }
                });
                Test("P06 close while edit callback returns", delegate {
                    int copies = 0;
                    using (var p = new PinWindowForm(b, anchor, delegate { ++copies; }, null, null))
                    {
                        ResidentFakes.OnEdit = p.Dispose;
                        try { Call(p, "LaunchSecondaryAnnotation"); } finally { ResidentFakes.OnEdit = null; }
                        Check(copies == 0 && Field(p, "_image") == null, "late edit copied");
                    }
                });
                Test("P07 failed pin copy never indicates success", delegate {
                    using (var p = new PinWindowForm(b, anchor, null, null, null))
                    {
                        ResidentFakes.WriteOK = false;
                        try { Call(p, "CopyCurrentImage"); } finally { ResidentFakes.WriteOK = true; }
                        Check((string)Field(p, "_hudBadgeText") != "已复制", "misleading success");
                    }
                });
                Test("P08 unplug monitor", delegate {
                    var area = ResidentMonitor.Area;
                    using (var p = new PinWindowForm(b, anchor, null, null, null))
                    {
                        try
                        {
                            ResidentMonitor.Area = new Rectangle(0, 0, 1440, 900);
                            Message msg = Message.Create(IntPtr.Zero, 0x7e, IntPtr.Zero, IntPtr.Zero);
                            Call(p, "WndProc", msg);
                            Check(ResidentMonitor.Area.Contains(p.Bounds), "offscreen " + p.Bounds);
                        }
                        finally { ResidentMonitor.Area = area; }
                    }
                });
                Test("P09 repeated close with pending pins", delegate {
                    using (var m = new PinManager(null, null))
                    {
                        for (int i = 0; i < 20; ++i)
                        {
                            m.PinBitmap(b, anchor); m.PinBitmap(b, anchor); m.CloseAll(); m.CloseAll();
                            Check(m.ActiveCount == 0, "pending pins");
                        }
                    }
                });
            }
        }

        sealed class LateOp : IAsyncOperation<string>
        {
            public AsyncOperationCompletedHandler<string> Completed { get; set; }
            public Exception ErrorCode { get { return null; } }
            public uint Id { get { return 7; } }
            public AsyncStatus Status { get; private set; }
            public void Cancel() { Status = AsyncStatus.Canceled; }
            public void Close() { }
            public string GetResults() { return "ok"; }
        }
        static void Engine()
        {
            Test("O01 WinRT timeout and late completion", delegate {
                var late = new LateOp();
                var m = typeof(NativeOcrEngine).GetMethod("AwaitWinRtOp", Flags).MakeGenericMethod(typeof(string));
                Check(m.Invoke(null, new object[] { late, 1 }) == null && late.Status == AsyncStatus.Canceled, "timeout");
                late.Completed(late, AsyncStatus.Canceled);
            });
            Test("O02 missing engines and tiny images", delegate {
                using (var b = new Bitmap(3840,2160))
                using (var tiny = new Bitmap(1,1))
                {
                    using (var g = Graphics.FromImage(b)) g.Clear(Color.White);
                    var r = NativeOcrEngine.Recognize(b);
                    Check(!r.Success && r.MissingLanguagePack && !string.IsNullOrEmpty(r.ErrorMessage), "missing pack");
                    Check(!NativeOcrEngine.Recognize(tiny).Success && !NativeOcrEngine.Recognize(null).Success, "tiny");
                }
            });
            Test("O12 fallback 50000 by 2 respects engine limit", delegate {
                using (var wide = new Bitmap(50000, 2))
                {
                    ResidentFakes.WorkSize = Size.Empty;
                    try { Call(typeof(NativeOcrEngine), "RecognizeAtScale", null, wide, 1f, 12, 4096u, 0f); }
                    catch (TargetInvocationException ex) { if (!(ex.InnerException is OperationCanceledException)) throw; }
                    Check(ResidentFakes.WorkSize == new Size(4096,25), ResidentFakes.WorkSize.ToString());
                }
            });
            Test("O03 shared download first window canceled", delegate {
                ResidentFakes.Started.Reset(); ResidentFakes.Release.Reset();
                int p1=0, p2=0;
                using (var c = new CancellationTokenSource())
                {
                    var a = OcrPackManager.EnsurePackReadyAsync(delegate { ++p1; }, c.Token);
                    Check(ResidentFakes.Started.Wait(3000), "no start");
                    var b = OcrPackManager.EnsurePackReadyAsync(delegate { ++p2; }, CancellationToken.None);
                    c.Cancel();
                    bool detached = ((IAsyncResult)a).AsyncWaitHandle.WaitOne(500);
                    ResidentFakes.Release.Set();
                    Check(b.Wait(3000) && b.Result.Success && p2 == 1 && p1 == 0 && detached && ResidentFakes.Downloads == 1,
                        "second=" + b.Result.Success + " callbacks=" + p1 + "/" + p2 + " detached=" + detached);
                }
            });
            Test("O04 already canceled does not start download", delegate {
                int before = ResidentFakes.Downloads;
                var t = OcrPackManager.EnsurePackReadyAsync(null, new CancellationToken(true));
                Check(((IAsyncResult)t).AsyncWaitHandle.WaitOne(2000) && ResidentFakes.Downloads == before, "download started");
            });
            Test("O13 single cancel then immediate retry", delegate {
                int before = ResidentFakes.Downloads;
                ResidentFakes.Started.Reset(); ResidentFakes.Release.Reset();
                using (var c = new CancellationTokenSource())
                {
                    var first = OcrPackManager.EnsurePackReadyAsync(null, c.Token);
                    Check(ResidentFakes.Started.Wait(3000), "no start");
                    c.Cancel();
                    bool detached = ((IAsyncResult)first).AsyncWaitHandle.WaitOne(500);
                    var retry = OcrPackManager.EnsurePackReadyAsync(null, CancellationToken.None);
                    ResidentFakes.Release.Set();
                    Check(retry.Wait(3000) && retry.Result.Success && detached && ResidentFakes.Downloads == before + 2,
                        "retry succeeded=" + retry.Result.Success + " detached=" + detached);
                }
            });
            Test("O05 release idle timer immediately", delegate {
                var tm = typeof(OnnxOcrEngine).GetField("_idleTimer", Flags);
                using (var t = new System.Threading.Timer(delegate { },null,-1,-1))
                {
                    tm.SetValue(null, t); OnnxOcrEngine.ReleaseSessions(); OnnxOcrEngine.ReleaseSessions();
                    Check(tm.GetValue(null) == null, "timer retained");
                }
            });
            Test("O14 selection with default spacing and empty words", delegate {
                var words = new List<OcrWordBox>();
                foreach (var s in new[] { "a", "word", ",", "中", "A", "", "1" })
                    words.Add(new OcrWordBox { Text = s, LineIndex = words.Count / 4, WordIndexInLine = words.Count });
                words.Reverse();
                string value = NativeOcrEngine.FormatSelectedWords(words);
                Check(value == "a word,中\r\nA 1" && words[0].Text == "1", value);
            });
            Test("O06 order and separators", delegate {
                var list = Words(1024); string full = NativeOcrEngine.FormatSelectedWords(list);
                list.Reverse(); Check(NativeOcrEngine.FormatSelectedWords(list) == full && full.StartsWith("数据 01  列"), "layout");
                Check(NativeOcrEngine.FormatSelectedWords(null) == "", "empty");
            });
        }


        static void Results()
        {
            using (var b = new Bitmap(320, 180))
            {
                var result = new OcrRecognitionResult { Success = true, FullText = "旧文" };
                Test("O15 text edit clears stale image selection", delegate {
                    using (var o = new OcrOverlayForm(b, result, Rectangle.Empty, null, false))
                    {
                        var set = (HashSet<OcrWordBox>)Field(o, "_selectedWords");
                        set.Add(new OcrWordBox { Text = "旧" });
                        ((TextBox)Field(o, "_txtResult")).Text = "新";
                        Check(set.Count == 0 && (string)Call(o, "GetCurrentFullText") == "新", "stale selection");
                    }
                });
                Test("O07 deleted text must stay deleted", delegate {
                    using (var o = new OcrOverlayForm(b, result, Rectangle.Empty, null, false))
                    {
                        ((TextBox)Field(o, "_txtResult")).Text = "";
                        Check((string)Call(o, "GetCurrentFullText") == "", "restored stale text");
                    }
                });
                Test("O08 late progress after result or disposal", delegate {
                    using (var o = new OcrOverlayForm(b, null, Rectangle.Empty, null, false))
                    {
                        o.ApplyOcrResult(result); o.ApplyDownloadProgress(new OcrPackProgress());
                        Check(!o.IsPendingRecognition && o.ResultText == "旧文", "reverted to downloading");
                        o.Dispose(); o.ApplyOcrResult(result); o.ApplyDownloadProgress(new OcrPackProgress());
                    }
                });
                Test("O09 failed copy keeps OCR available", delegate {
                    using (var o = new OcrOverlayForm(b, result, Rectangle.Empty, null, false))
                    {
                        ResidentFakes.WriteOK = false; ResidentFakes.Notice = "";
                        try { Call(o, "DoCopy", "文字", true); } finally { ResidentFakes.WriteOK = true; }
                        Check(!o.IsDisposed && !ResidentFakes.Notice.Contains("已复制") && ResidentFakes.Notice.Length > 0, "toast=" + ResidentFakes.Notice);
                    }
                });
                Test("O10 narrow negative monitor 175 percent DPI", delegate {
                    var area = ResidentMonitor.Area;
                    try
                    {
                        ResidentMonitor.Area = new Rectangle(-1024, -50, 1024, 768); ResidentFakes.Dpi = 1.75f;
                        using (var o = new OcrOverlayForm(b, result, new Rectangle(-900, 0, 320, 180), null, false))
                            Check(ResidentMonitor.Area.Contains(o.Bounds), "offscreen " + o.Bounds);
                    }
                    finally { ResidentMonitor.Area = area; ResidentFakes.Dpi = 1f; }
                });
            }
        }

        internal sealed class QueueContext : SynchronizationContext
        {
            readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
            public override void Post(SendOrPostCallback cb, object arg) { queue.Add(delegate { cb(arg); }); }
            internal bool TryNext(int ms)
            {
                Action a; if (!queue.TryTake(out a,ms)) return false;
                a(); return true;
            }
            internal void RunNext() { Check(TryNext(3000), "missing continuation"); }
        }
        static void CloseDuringOcr(bool waitDownload)
        {
            var ctx = (TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
            var field = typeof(TrayAppContext).GetField("_ocrWindows", Flags);
            var windows = new HashSet<OcrOverlayForm>();
            if (field != null) field.SetValue(ctx, windows);
            var q = new QueueContext(); var previous = SynchronizationContext.Current;
            ResidentFakes.Window = null; ResidentFakes.PackReady = !waitDownload;
            ResidentFakes.Started.Reset(); ResidentFakes.Release.Reset();
            ResidentFakes.LastStatus = null; ResidentFakes.Writes = 0;
            var image = new Bitmap(31,24);
            try
            {
                SynchronizationContext.SetSynchronizationContext(q);
                Call(ctx, "LaunchOcrOverlayAsync", image, Rectangle.Empty);
                Check(ResidentFakes.Started.Wait(3000), "not started");
                ResidentFakes.Window.Dispose();
                bool detached = !waitDownload || q.TryNext(500);
                ResidentFakes.Release.Set();
                if (!waitDownload || !detached) q.RunNext();
                bool released = false;
                try { int ignored = image.Width; } catch (ArgumentException) { released = true; }
                Check(released && windows.Count == 0 && ResidentFakes.LastStatus == null &&
                    ResidentFakes.Writes == 0 && detached, "released=" + released + " detached=" + detached);
            }
            finally
            {
                ResidentFakes.Release.Set();
                ResidentFakes.PackReady = true; ResidentFakes.Window = null;
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }
        static void Silent(string mode)
        {
            var ctx = (TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
            var settings = new AppSettings { Enabled = mode != "manual" }; Put(ctx, "_settings", settings);
            var q = new QueueContext(); var old = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(q);
            ResidentFakes.WriteOK = mode != "busy"; ResidentFakes.Notice = "";
            ResidentFakes.Started.Reset(); ResidentFakes.Release.Reset(); ResidentFakes.Writes = ResidentFakes.CancelCalls = 0;
            var image = new Bitmap(mode == "engine" ? 33 : mode == "language" ? 34 : mode == "blank" ? 35 : 31, 24);
            try
            {
                Call(ctx, "RunSilentOcrAsync", image, Point.Empty);
                if (mode == "engine" || mode == "language" || mode == "blank")
                {
                    // A fast fake can finish before await yields. The completion notice is
                    // then already on this thread and no callback is queued.
                    if (ResidentFakes.Notice.Length == 0) q.RunNext();
                    Check(ResidentFakes.Writes == 0 && ResidentFakes.Notice.Contains(mode == "engine" ? "失败" : mode == "language" ? "语言包" : "未识别"), ResidentFakes.Notice);
                    return;
                }
                Check(ResidentFakes.Started.Wait(3000), "OCR did not start");
                if (mode == "later-failure" || mode == "repeat")
                {
                    Call(ctx, "RunSilentOcrAsync", new Bitmap(mode == "repeat" ? 32 : 33,24), Point.Empty);
                    if (ResidentFakes.Notice.Length == 0) q.RunNext();
                    Check(ResidentFakes.Notice.Contains(mode == "repeat" ? "已复制" : "失败"), "second OCR did not complete");
                }
                if (mode == "copy") ResidentFakes.Sequence++;
                if (mode == "copy-at-open") ResidentFakes.CopyWhileOpening = true;
                if (mode == "pause") settings.Enabled = false;
                if (mode == "exit") Put(ctx, "_timersDisposed", true);
                ResidentFakes.Release.Set(); q.RunNext();
                if (mode == "repeat") Check(ResidentFakes.Writes == 1 && ResidentFakes.Written == "32字", "wrote " + ResidentFakes.Written);
                else if (mode == "busy") Check(ResidentFakes.Writes == 1 && !ResidentFakes.Notice.Contains("已复制") && ResidentFakes.Notice.Length > 0, ResidentFakes.Notice);
                else if (mode == "normal" || mode == "manual") Check(ResidentFakes.Writes == 1 && ResidentFakes.Notice.Contains("已复制"), "no success");
                else Check(ResidentFakes.Writes == 0 && ResidentFakes.CancelCalls == 0, "stale write=" + ResidentFakes.Writes);
                bool disposed = false;
                try { int ignored = image.Width; } catch (ArgumentException) { disposed = true; }
                Check(disposed, "image retained");
            }
            finally
            {
                ResidentFakes.Release.Set(); ResidentFakes.WriteOK = true; ResidentFakes.CopyWhileOpening = false;
                SynchronizationContext.SetSynchronizationContext(old);
            }
        }
        static List<OcrWordBox> Words(int n)
        {
            var a = new List<OcrWordBox>(n);
            for (int i = 0; i < n; i++)
                a.Add(new OcrWordBox { LineIndex = i/32, WordIndexInLine = i%32, Text = i%3==0 ? "数据" : i%3==1 ? "01" : "列", PrecedingSpace = i%3==2 ? "  " : " " });
            return a;
        }
        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.WriteLine("Suite " + Assembly.GetExecutingAssembly().GetName().Name);
            ResidentFakes.Sequence = 40;
            SettingsAndStartup(); Hotkeys(); Pins(); Engine(); Results();
            ResidentTableTests.Run(Test);
            ResidentFileEchoTests.Run(Test);
            foreach (string m in new[] { "normal", "manual", "repeat", "later-failure", "copy", "copy-at-open", "pause", "exit", "busy", "engine", "language", "blank" })
                Test("O11 silent " + m, delegate { Silent(m); });
            Test("O16 close during recognition", delegate { CloseDuringOcr(false); });
            Test("O17 close during download", delegate { CloseDuringOcr(true); });
            AppLogger.Flush();
            Console.WriteLine("RESULT {0}/{1}", total - failures, total);
            if (args.Length == 1 && failures == 0) Bench(args[0]);
            return failures == 0 ? 0 : 1;
        }

        [DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr process, uint flags);

        // One delegate per version, no reflection inside a timed batch.
        public static Func<int,string> Scenario(string name)
        {
            if (name == "select1024" || name == "reverse1024")
            {
                var words = Words(1024);
                if (name == "reverse1024") words.Reverse();
                return n => {
                    string text = null;
                    for (int i = 0; i < n; i++) text = NativeOcrEngine.FormatSelectedWords(words);
                    return text;
                };
            }
            if (name == "guard")
            {
                var guard = new ModifierKeyGuard(IntPtr.Zero) { Enabled = false };
                return n => {
                    for (int i = 0; i < n; i++) guard.SimulateRawKeyboardForTest((IntPtr)1, 0x41, 0x1e, 0, 0, i);
                    return guard.IsCtrlDown ? "ctrl" : "clear";
                };
            }
            if (name == "settings")
            {
                var s = new AppSettings { HotkeyOcr = "Ctrl+F10" };
                return n => {
                    string value = null;
                    for (int i = 0; i < n; i++) { s.Save(); value = AppSettings.Load().HotkeyOcr; }
                    return value;
                };
            }
            if (name == "pin" || name == "ocr-card" || name == "hd-pin" || name == "menu-pin")
            {
                bool hd = name == "hd-pin";
                var image = hd ? new Bitmap(1920, 1080) : new Bitmap(320, 180);
                using (Graphics g = Graphics.FromImage(image)) g.Clear(Color.AliceBlue);
                Point anchor = new Point(-1640, -390);
                var result = new OcrRecognitionResult { Success = true, FullText = "合成内容\r\n0123456789" };
                return n => {
                    if (n == 0) { image.Dispose(); return ""; }
                    string value = "";
                    for (int i = 0; i < n; ++i)
                    {
                        if (name == "ocr-card")
                        {
                            using (var o = new OcrOverlayForm(image, result, new Rectangle(anchor, image.Size), null, false))
                                value = o.ResultText;
                        }
                        else
                        {
                            using (var p = new PinWindowForm(image, anchor, null, null, null))
                            {
                                if (name == "menu-pin")
                                {
                                    var menu = p.ContextMenuStrip;
                                    Call(menu, "OnOpening", new System.ComponentModel.CancelEventArgs(menu.Items.Count == 0));
                                    value = menu.Items.Count.ToString();
                                }
                                else value = p.Bounds.ToString();
                            }
                        }
                    }
                    return value;
                };
            }
            var reg = new KeysFake();
            var hk = new HotkeyManager(IntPtr.Zero, reg);
            int fired = 0;
            hk.HotkeyPressed += delegate { fired++; };
            hk.ApplySettings(new AppSettings());
            hk.OnForegroundProcessChanged("notepad");
            return n => {
                fired = 0;
                if (name == "same-local") for (int i=0; i<n; ++i) hk.OnForegroundProcessChanged("notepad");
                if (name == "mixed-local") for (int i=0; i<n; ++i) hk.OnForegroundProcessChanged(i % 2 == 0 ? "Weixin" : "notepad");
                if (name == "remote-pair") for (int i=0; i<n; ++i)
                {
                    hk.OnForegroundProcessChanged("CloudDeck");
                    if (reg.held.Count != 0) throw new Exception("remote");
                    hk.OnForegroundProcessChanged("chrome");
                }
                if (name == "dispatch") for (int i=0; i<n; ++i) hk.HandleWmHotKey((int)HotkeyAction.Ocr);
                return reg.held.Count.ToString() + "/" + fired.ToString();
            };
        }

        static long[] Resources()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            using (var p = Process.GetCurrentProcess())
                return new long[] { GetGuiResources(p.Handle,0), GetGuiResources(p.Handle,1), p.HandleCount,
                                    GC.GetTotalMemory(false), p.PrivateMemorySize64 };
        }
        static void Measure(string name, int n, Func<int,string> before, Func<int,string> after)
        {
            const int samples = 60;
            var runs = new[] { before, after };
            var us = new[] { new double[samples], new double[samples] };
            var bytes = new[] { new double[samples], new double[samples] };
            for (int i=0; i<6; ++i) Check(before(n) == after(n), name + " warmup mismatch");
            long[] start = Resources();
            for (int i=0; i<samples; ++i)
            {
                string output = null;
                for (int pass=0; pass<2; pass++)
                {
                    int k = (i + pass) % 2;
                    long mem = GC.GetAllocatedBytesForCurrentThread();
                    long t = Stopwatch.GetTimestamp();
                    string result = runs[k](n);
                    long elapsed = Stopwatch.GetTimestamp() - t;
                    bytes[k][i] = (GC.GetAllocatedBytesForCurrentThread() - mem) / (double)n;
                    us[k][i] = elapsed * (1000000.0 / Stopwatch.Frequency) / n;
                    if (pass == 0) output = result;
                    else Check(output == result, name + " output mismatch");
                }
            }
            long[] end = Resources();
            for (int k=0; k<2; ++k)
            {
                Array.Sort(us[k]); Array.Sort(bytes[k]);
                Console.WriteLine("BENCH {0} {1} samples={2} batch={3} median_us={4:F5} p95_us={5:F5} alloc_B={6:F2}",
                    name, k == 0 ? "old" : "new", samples, n,
                    (us[k][29]+us[k][30])/2, us[k][56], (bytes[k][29]+bytes[k][30])/2);
            }
            Console.WriteLine("PAIR {0} equal=true GDI={1} USER={2} handles={3} managed_B={4} private_B={5}",
                name, end[0]-start[0], end[1]-start[1], end[2]-start[2], end[3]-start[3], end[4]-start[4]);
            if (name == "pin" || name == "ocr-card" || name == "hd-pin" || name == "menu-pin")
            {
                int repeat = name == "hd-pin" ? 30 : 160;
                for (int k=0; k<2; k++)
                {
                    start = Resources();
                    runs[k](repeat);
                    end = Resources();
                    Console.WriteLine("RELEASE {0} {1} count={2} GDI={3} USER={4} handles={5} managed_B={6} private_B={7}",
                        name, k == 0 ? "old" : "new", repeat, end[0]-start[0], end[1]-start[1], end[2]-start[2],
                        end[3]-start[3], end[4]-start[4]);
                    runs[k](0);
                }
            }
        }
        static void Bench(string old)
        {
            var asm = Assembly.LoadFile(Path.GetFullPath(old));
            var method = asm.GetType(typeof(ResidentIsolationTests).FullName).GetMethod("Scenario");
            Console.WriteLine("BENCHMARK .NET=" + Environment.Version + " stopwatch=" + Stopwatch.Frequency + " warmup=6 order=AB/BA");
            string[] cases = { "same-local", "mixed-local", "remote-pair", "dispatch", "guard", "select1024", "reverse1024", "pin", "menu-pin", "hd-pin", "ocr-card", "settings" };
            int[] batch = { 3000, 500, 100, 5000, 20000, 12, 8, 4, 4, 1, 2, 2 };
            for (int i=0; i<cases.Length; ++i)
            {
                string name = cases[i];
                var before = (Func<int,string>)method.Invoke(null, new object[] { name });
                Measure(name, batch[i], before, Scenario(name));
            }
        }
    }
}
#endif
