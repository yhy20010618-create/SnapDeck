#if SNAPDECK_RESIDENT_ISOLATION
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using Timer = System.Windows.Forms.Timer;

namespace TableClipImg
{
    using W = Win32Native;
    using R = ResidentIsolationTests;
    using F = RemoteFilePasteBridge;
    using Fake = ResidentFakes;

    internal static partial class ResidentFileEchoTests
    {
        internal static void Run(Action<string, Action> test)
        {
            foreach (string mode in new[] { "unchanged", "new-time", "empty", "descriptor", "contents", "mixed", "slow-echo", "new-bytes", "new-copy", "restore",
                "recopy-browser", "recopy-desktop", "recopy-late", "recopy-before-read", "recopy-stale", "recopy-host",
                "recopy-menu", "recopy-ctrl", "recopy-shift", "recopy-timeout", "empty-doc", "wechat-virtual",
                "wechat-drop", "wechat-cut", "wechat-preview", "wechat-change", "wechat-busy", "wechat-delayed", "wechat-image",
                "wechat-mixed", "wechat-mismatch" })
                test("F14 file echo " + mode, delegate { Replay(mode); });
        }

        static void Replay(string mode)
        {
            var old = SynchronizationContext.Current;
            var pump = new R.QueueContext();
            bool guest = Fake.Guest, virtualFile = Fake.VirtualFile;
            string previousOwner = ResidentTableTests.Owner, previousFg = Fake.Foreground;
            var tray = (TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
            var cfg = new AppSettings { Enabled = true, TableAutoImageEnabled = false, PptBridgeEnabled = true };
            string root = Directory.CreateDirectory(Path.Combine(Fake.Root, "echo-" + mode)).FullName;
            using (var table = new Timer())
            using (var image = new Timer())
            using (var file = new Timer())
            using (var guard = new ModifierKeyGuard(IntPtr.Zero))
            try
            {
                SynchronizationContext.SetSynchronizationContext(pump);
                W.Reset();
                F.ResetEchoTrackingForTest();
                Fake.ResetDropSimulation();
                Fake.ToastCount = 0;
                bool wechat = mode.StartsWith("wechat-");
                bool host = mode == "recopy-host";
                bool repeat = mode.StartsWith("recopy-");
                bool paste = repeat && mode != "recopy-stale";
                Fake.Guest = !wechat && !host;
                Fake.Foreground = wechat ? "CloudDeck" : mode == "recopy-desktop" ? "explorer" : "chrome";
                ResidentTableTests.Owner = wechat ? "Weixin" : "ElinkClipboard";
                R.Put(tray, "_settings", cfg);
                R.Put(tray, "_debounceTimer", table);
                R.Put(tray, "_remoteImagePrefetchDebounceTimer", image);
                R.Put(tray, "_remoteVirtualFileDebounceTimer", file);
                R.Put(tray, "_projection", new TableProjectionCoordinator(() => IntPtr.Zero, () => cfg, () => false, () => false,
                    Fake.WindowInfo, null, null, null, null, null, null, null));
                var coordinator = new LocalHostRemoteFileCoordinator(() => true, () => true, () => Fake.Guest,
                    () => W.Seq, () => Fake.VirtualFile, () => Fake.Foreground, ms => {}, () => {}, () => {},
                    (seq, fg) => (long)R.Call(tray, "StartLocalHostOnDemandMaterialize", seq, fg));
                R.Put(tray, "_hostFileCoordinator", coordinator);
                Fake.OnDispatchVirtualFile = (ppt, cancel, slow, total, stall, unused, allow, bypass, active, single, paths, seq) =>
                    F.DispatchRemoteVirtualFileStaAsync(ppt, cancel, slow, total, stall, root, allow, bypass, active, single, paths, seq);

                var start = DateTime.UtcNow.AddMinutes(-1);
                byte[] bytes = new byte[mode == "empty-doc" ? 0 : repeat || wechat ? 87822 : 14009];
                new Random(3320).NextBytes(bytes);
                if (wechat && mode != "wechat-virtual")
                {
                    Fake.VirtualFile = false;
                    string path = Path.Combine(root, mode == "wechat-image" ? "图.png" : "附件 (3).docx");
                    bool mixed = mode == "wechat-mixed" || mode == "wechat-mismatch";
                    File.WriteAllBytes(path, mode == "wechat-delayed" || mixed ? new byte[0] : bytes);
                    W.Owner = Fake.FileOwner;
                    W.SetBytesToClipboard(NativeClipboard.CF_HDROP, W.BuildSingleDropFilesPayload(path));
                    W.SetBytesToClipboard(F.CF_PREFERRED_DROPEFFECT, BitConverter.GetBytes(mode == "wechat-cut" ? 2u : 1u));
                    if (mixed)
                    {
                        W.SetBytesToClipboard(PptClipboardBridge.CF_FILEDESCRIPTORW, new byte[8]);
                        W.SetBytesToClipboard(PptClipboardBridge.CF_FILECONTENTS, new byte[8]);
                        W.Source = new MockMultiFileDataObject(new List<MockVirtualFileSpec>{
                            new MockVirtualFileSpec { Bytes=bytes, Descriptor=new RemoteVirtualFileDescriptor {
                                RawFileName=mode == "wechat-mixed" ? Path.GetFileName(path) : "wrong.docx",
                                HasFileSize=true, ExpectedSize=bytes.Length } } });
                    }
                    if (mode == "wechat-preview" || mode == "wechat-image")
                        W.SetBytesToClipboard(NativeClipboard.CF_DIB, new byte[12]);
                    if (mode == "wechat-busy") Fake.DropBusyRemaining = 2;
                    R.Call(tray, "OnClipboardChanged");
                    if (mode == "wechat-change") ++W.Seq;
                    if (mode == "wechat-delayed") File.WriteAllBytes(path, bytes);
                    while ((uint)R.Field(tray, "_readingFileSeq") != 0) pump.RunNext();
                    while (pump.TryNext(0)) {}
                    bool deliver = mode != "wechat-cut" && mode != "wechat-change" && mode != "wechat-image" && mode != "wechat-mismatch";
                    if (Fake.ToastCount != 0 || Fake.DropWriteCalls != (deliver ? 1 : 0) || Fake.DispatchCalls != (mixed ? 1 : 0))
                        throw new Exception("WeChat file write count or notice incorrect");
                    if (deliver)
                    {
                        string result = Fake.PublishedDropPaths.Single();
                        if (result == path || Path.GetFileName(result) != Path.GetFileName(path) || !File.ReadAllBytes(result).SequenceEqual(bytes))
                            throw new Exception("WeChat snapshot mismatch");
                    }
                    return;
                }
                int arrivals = mode == "restore" ? 3 : mode == "new-time" || mode == "mixed" ? 31 : 2;
                int expected = mode == "restore" ? 3 : mode == "new-bytes" || mode == "new-copy" ? 2 : 1;
                if (wechat || bytes.Length == 0) arrivals = 1;
                if (paste) expected = 2;
                if (bytes.Length == 0) expected = 0;
                for (int i = 0; i < arrivals; ++i)
                {
                    if (i > 0 && (mode == "empty" || mode == "mixed" || mode == "descriptor" || mode == "contents" || mode == "new-copy"))
                    {
                        W.Reset();
                        Fake.VirtualFile = false;
                        uint format = mode == "new-copy" ? NativeClipboard.CF_UNICODETEXT :
                            mode == "descriptor" ? PptClipboardBridge.CF_FILEDESCRIPTORW :
                            mode == "contents" ? PptClipboardBridge.CF_FILECONTENTS : 0u;
                        if (format != 0) W.SetBytesToClipboard(format, new byte[] { 65, 0, 0, 0 });
                        R.Call(tray, "OnClipboardChanged");
                    }
                    W.Reset();
                    W.Owner = Fake.FileOwner;
                    Fake.VirtualFile = true;
                    if (i == 1 && (mode == "new-bytes" || mode == "restore")) bytes[bytes.Length - 1] = 77;
                    if (i == 2 && mode == "restore") bytes[bytes.Length - 1] = 0;
                    bool drift = mode == "new-time" || mode == "mixed" || mode == "new-bytes" || mode == "restore";
                    var d = new RemoteVirtualFileDescriptor {
                        RawFileName = "测试附件 (3).docx", HasFileSize = true, ExpectedSize = bytes.Length,
                        HasWriteTime = true, WriteTimeUtc = start.AddMilliseconds(!drift || i == 0 ? 0 : 24523 + (i-1)*590)
                    };
                    var spec = new MockVirtualFileSpec { Descriptor = d, Bytes = bytes, StreamMaxChunk = 4096 };
                    if (mode == "slow-echo" && i > 0)
                        spec.OnStreamChunkRead = chunk => { if (chunk == 1) Thread.Sleep(F.SlowNoticeThresholdMs + 250); };
                    W.Source = new MockMultiFileDataObject(new List<MockVirtualFileSpec> { spec });
                    if (i == 1 && mode == "recopy-late")
                    {
                        F.ResetEchoTrackingForTest();
                        F.RecordMaterializedRemoteFiles(new[] {d}, new long[]{bytes.Length},
                            new[] {F.TryComputeFileSha256Hex(Fake.PublishedDropPaths.Single())}, DateTime.UtcNow.AddSeconds(-40));
                    }
                    R.Call(tray, "OnClipboardChanged");
                    if (mode == "recopy-before-read" && i == 1)
                        R.Call(tray, "OnPasteIntentDetected", PasteIntentKind.PasteChord);
                    else if (file.Enabled) R.Call(tray, "OnRemoteVirtualFileDebounceTick", file, EventArgs.Empty);
                    else if (!wechat) throw new Exception("missing file debounce");
                    while ((uint)R.Field(tray, "_readingFileSeq") != 0) pump.RunNext();
                    while (pump.TryNext(0)) {}
                    if (host)
                    {
                        coordinator.OnDwellTimerElapsed();
                        while ((uint)R.Field(tray, "_readingFileSeq") != 0) pump.RunNext();
                        while (pump.TryNext(0)) {}
                    }
                }
                if (repeat && mode != "recopy-before-read")
                {
                    if (Fake.DropWriteCalls != 1 || Fake.ToastCount != 1) throw new Exception("passive echo republished");
                    if (mode == "recopy-stale") { W.Reset(); Fake.VirtualFile = false; R.Call(tray, "OnClipboardChanged"); }
                    if (mode == "recopy-ctrl" || mode == "recopy-menu" || mode == "recopy-shift")
                    {
                        using (var input = new RemotePasteInput(guard, (TableProjectionCoordinator)R.Field(tray, "_projection")))
                        {
                            R.Put(tray, "_keyGuard", guard);
                            R.Put(tray, "_remotePasteInput", input);
                            if (mode == "recopy-menu")
                            {
                                R.Call(tray, "OnMenuPopupStarted", (IntPtr)42);
                                input.CompleteMenuClick(false);
                                if (!Fake.VirtualFile) throw new Exception("cancelled menu published");
                                R.Call(tray, "OnMenuPopupStarted", (IntPtr)42);
                                input.CompleteMenuClick(true);
                            }
                            else
                            {
                                bool shift = mode == "recopy-shift";
                                guard.SimulateRawKeyboardForTest((IntPtr)1,(ushort)(shift ? 0x10 : 0x11),(ushort)(shift ? 0x2a : 0x1d),0,0,10);
                                R.Call(tray, "OnPasteIntentDetected", PasteIntentKind.ModifierDown);
                                if (!Fake.VirtualFile) throw new Exception("modifier alone published");
                                input.CompleteKey(shift ? 0x2d : 0x56, 15);
                                if (Fake.VirtualFile) throw new Exception("paste gesture did not publish before key delivery");
                                R.Call(tray, "OnPasteIntentDetected", PasteIntentKind.PasteChord);
                            }
                        }
                    }
                    else
                    {
                        if (mode == "recopy-timeout")
                        {
                            R.Put(tray, "_stagedFileUtcTicks", DateTime.UtcNow.AddMinutes(-1).Ticks);
                            R.Call(tray, "TryStartSpeculativePrefetch");
                            while ((bool)R.Field(tray, "_speculativeFileInFlight")) pump.RunNext();
                            ++arrivals;
                        }
                        R.Call(tray, "OnPasteIntentDetected", PasteIntentKind.PasteChord);
                    }
                    if (paste && Fake.VirtualFile) throw new Exception("browser still sees virtual files after explicit paste");
                }
                R.Call(tray, "DiscardStagedOnly");
                int kept = Directory.GetDirectories(root).Length;
                string counts = string.Format("arrivals={0} writes={1} notices={2} retained={3}",
                    Fake.DispatchCalls, Fake.DropWriteCalls, Fake.ToastCount, kept);
                Console.WriteLine("F14 " + mode + " " + counts);
                int notices = mode == "recopy-before-read" ? 3 : wechat ? 0 : 1;
                if (Fake.DispatchCalls != (host ? 2 * arrivals : arrivals) || Fake.DropEmptyCalls != expected || Fake.DropWriteCalls != expected ||
                    Fake.ToastCount != (repeat || wechat || bytes.Length == 0 ? notices : expected) || kept != expected ||
                    (expected != 0 && (Fake.PublishedDropPaths == null ||
                    !File.ReadAllBytes(Fake.PublishedDropPaths.Single()).SequenceEqual(bytes))))
                    throw new Exception(counts);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(old);
                Fake.Guest = guest;
                Fake.Foreground = previousFg;
                Fake.VirtualFile = virtualFile;
                ResidentTableTests.Owner = previousOwner;
                Fake.ResetDropSimulation();
                F.ResetEchoTrackingForTest();
                W.Reset();
            }
        }
    }
}
#endif
