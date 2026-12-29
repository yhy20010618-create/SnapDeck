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
            foreach (string mode in new[] { "unchanged", "new-time", "empty", "descriptor", "contents", "mixed", "slow-echo", "new-bytes", "new-copy", "restore" })
                test("F14 file echo " + mode, delegate { Replay(mode); });
        }

        static void Replay(string mode)
        {
            var old = SynchronizationContext.Current;
            var pump = new R.QueueContext();
            bool guest = Fake.Guest, virtualFile = Fake.VirtualFile;
            string previousOwner = ResidentTableTests.Owner;
            var tray = (TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
            var cfg = new AppSettings { Enabled = true, TableAutoImageEnabled = false, PptBridgeEnabled = true };
            string root = Directory.CreateDirectory(Path.Combine(Fake.Root, "echo-" + mode)).FullName;
            using (var table = new Timer())
            using (var image = new Timer())
            using (var file = new Timer())
            try
            {
                SynchronizationContext.SetSynchronizationContext(pump);
                W.Reset();
                F.ResetEchoTrackingForTest();
                Fake.ResetDropSimulation();
                Fake.ToastCount = 0;
                Fake.Guest = true;
                ResidentTableTests.Owner = "ElinkClipboard";
                R.Put(tray, "_settings", cfg);
                R.Put(tray, "_debounceTimer", table);
                R.Put(tray, "_remoteImagePrefetchDebounceTimer", image);
                R.Put(tray, "_remoteVirtualFileDebounceTimer", file);
                R.Put(tray, "_projection", new TableProjectionCoordinator(() => IntPtr.Zero, () => cfg, () => false, () => false,
                    Fake.WindowInfo, null, null, null, null, null, null, null));
                R.Put(tray, "_hostFileCoordinator", new LocalHostRemoteFileCoordinator(() => true, () => true, () => false,
                    () => W.Seq, () => false, () => "chrome", ms => {}, () => {}, () => {}, (seq, fg) => 0));
                Fake.OnDispatchVirtualFile = (ppt, cancel, slow, total, stall, unused, allow, bypass, active, single, paths, seq) =>
                    F.DispatchRemoteVirtualFileStaAsync(ppt, cancel, slow, total, stall, root, allow, bypass, active, single, paths, seq);

                var start = DateTime.UtcNow.AddMinutes(-1);
                byte[] bytes = new byte[14009];
                int arrivals = mode == "restore" ? 3 : mode == "new-time" || mode == "mixed" ? 31 : 2;
                int expected = mode == "restore" ? 3 : mode == "new-bytes" || mode == "new-copy" ? 2 : 1;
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
                        RawFileName = "sample.xlsx", HasFileSize = true, ExpectedSize = bytes.Length,
                        HasWriteTime = true, WriteTimeUtc = start.AddMilliseconds(!drift || i == 0 ? 0 : 24523 + (i-1)*590)
                    };
                    var spec = new MockVirtualFileSpec { Descriptor = d, Bytes = bytes, StreamMaxChunk = 4096 };
                    if (mode == "slow-echo" && i > 0)
                        spec.OnStreamChunkRead = chunk => { if (chunk == 1) Thread.Sleep(F.SlowNoticeThresholdMs + 250); };
                    W.Source = new MockMultiFileDataObject(new List<MockVirtualFileSpec> { spec });
                    R.Call(tray, "OnClipboardChanged");
                    if (!file.Enabled) throw new Exception("missing file debounce");
                    R.Call(tray, "OnRemoteVirtualFileDebounceTick", file, EventArgs.Empty);
                    while ((uint)R.Field(tray, "_readingFileSeq") != 0) pump.RunNext();
                    while (pump.TryNext(0)) {}
                }
                int kept = Directory.GetDirectories(root).Length;
                string counts = string.Format("arrivals={0} writes={1} notices={2} retained={3}",
                    Fake.DispatchCalls, Fake.DropWriteCalls, Fake.ToastCount, kept);
                Console.WriteLine("F14 " + mode + " " + counts);
                if (Fake.DispatchCalls != arrivals || Fake.DropEmptyCalls != expected || Fake.DropWriteCalls != expected ||
                    Fake.ToastCount != expected || kept != expected || Fake.PublishedDropPaths == null ||
                    !File.ReadAllBytes(Fake.PublishedDropPaths.Single()).SequenceEqual(bytes))
                    throw new Exception(counts);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(old);
                Fake.Guest = guest;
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
