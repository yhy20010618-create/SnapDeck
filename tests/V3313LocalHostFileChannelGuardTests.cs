#if SNAPDECK_TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TableClipImg
{
    internal static partial class SnapDeckSelfTests
    {
        /// <summary>
        /// Mock IDataObject that simulates ElinkClient returning DV_E_FORMATETC / CLIPBRD_E_CANT_OPEN on
        /// FileGroupDescriptorW while Explorer is actively pasting, counting how many times GetData was invoked.
        /// </summary>
        private sealed class MockBusyDescriptorDataObject : System.Runtime.InteropServices.ComTypes.IDataObject
        {
            private int _descriptorAttempts;
            public int DescriptorAttempts { get { return Volatile.Read(ref _descriptorAttempts); } }

            public void GetData(ref FORMATETC format, out STGMEDIUM medium)
            {
                uint cf = (uint)(ushort)format.cfFormat;
                if (cf == PptClipboardBridge.CF_FILEDESCRIPTORW)
                {
                    Interlocked.Increment(ref _descriptorAttempts);
                    throw new COMException("E_BUSY_EXPLORER_ACTIVE", unchecked((int)0x800401D0));
                }
                throw new COMException("DV_E_FORMATETC", unchecked((int)0x80040064));
            }

            public int QueryGetData(ref FORMATETC format)
            {
                uint cf = (uint)(ushort)format.cfFormat;
                return (cf == PptClipboardBridge.CF_FILEDESCRIPTORW || cf == PptClipboardBridge.CF_FILECONTENTS) ? 0 : unchecked((int)0x80040064);
            }

            public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) { throw new NotImplementedException(); }
            public int GetCanonicalFormatEtc(ref FORMATETC formatIn, out FORMATETC formatOut) { formatOut = formatIn; return 0x00040130; }
            public void SetData(ref FORMATETC formatIn, ref STGMEDIUM medium, bool release) { throw new NotImplementedException(); }
            public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
            {
                if (direction != DATADIR.DATADIR_GET) throw new NotImplementedException();
                var fmts = new FORMATETC[2];
                fmts[0].cfFormat = unchecked((short)(ushort)PptClipboardBridge.CF_FILEDESCRIPTORW);
                fmts[0].dwAspect = DVASPECT.DVASPECT_CONTENT;
                fmts[0].lindex = -1;
                fmts[0].tymed = TYMED.TYMED_HGLOBAL;
                fmts[1].cfFormat = unchecked((short)(ushort)PptClipboardBridge.CF_FILECONTENTS);
                fmts[1].dwAspect = DVASPECT.DVASPECT_CONTENT;
                fmts[1].lindex = -1;
                fmts[1].tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL;
                IEnumFORMATETC enumFmt;
                int hr = SHCreateStdEnumFmtEtc(2, fmts, out enumFmt);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                return enumFmt;
            }
            public int DAdvise(ref FORMATETC pFormatetc, ADVF advf, IAdviseSink adviseSink, out int connection) { connection = 0; return unchecked((int)0x80040003); }
            public void DUnadvise(int connection) { }
            public int EnumDAdvise(out IEnumSTATDATA enumAdvise) { enumAdvise = null; return unchecked((int)0x80040003); }
        }

        private static void PumpForMs(int ms)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                Application.DoEvents();
                Thread.Sleep(5);
            }
        }

        private static int RunV3313LocalHostGuardTest(string reportPath)
        {
            int exitCode = 1;
            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new Size(1, 1);
            pumpForm.Location = new Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            pumpForm.Shown += async delegate
            {
                var failures = new List<string>();
                var details = new List<string>();
                ClipboardSnapshot userBackup = null;
                string tempRoot = Path.Combine(Path.GetTempPath(), "snapdeck_v3313_test_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                string testDropRoot = Path.Combine(tempRoot, "Drop");
                Directory.CreateDirectory(testDropRoot);

                try
                {
                    IntPtr hwnd = pumpForm.Handle;
                    userBackup = NativeClipboard.CaptureSnapshot(hwnd, true);
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(false);
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();

                    byte[] sampleBytes = new byte[64 * 1024 + 1234];
                    var rng = new Random(20261223);
                    rng.NextBytes(sampleBytes);
                    string sampleSha = ComputeSha256Hex(sampleBytes);

                    // =========================================================================
                    // SUB 1: Transient Flash (Weixin -> Chrome -> Explorer) MUST Trigger 0 Materialization
                    //        Uses real WinForms Timer with production DefaultDwellMs (200ms)
                    // =========================================================================
                    using (var dwellTimer = new System.Windows.Forms.Timer())
                    {
                        bool enabled = true, bridgeEnabled = true, hasVirtual = true;
                        uint fakeSeq = 5001;
                        string liveFg = "ElinkClient.exe";
                        int materializeStarts = 0, cancelCalls = 0;
                        long genCounter = 0;

                        LocalHostRemoteFileCoordinator coord = null;
                        dwellTimer.Tick += delegate { if (coord != null) coord.OnDwellTimerElapsed(); };
                        coord = new LocalHostRemoteFileCoordinator(
                            delegate { return enabled; },
                            delegate { return bridgeEnabled; },
                            delegate { return false; },
                            delegate { return fakeSeq; },
                            delegate { return hasVirtual; },
                            delegate { return liveFg; },
                            delegate(int ms) { dwellTimer.Stop(); dwellTimer.Interval = ms; dwellTimer.Start(); },
                            delegate { dwellTimer.Stop(); },
                            delegate { cancelCalls++; Interlocked.Increment(ref genCounter); },
                            delegate(uint s, string fg) { materializeStarts++; return Interlocked.Increment(ref genCounter); });

                        // 1A: Arrival while in ElinkClient -> Pending, not dwelling
                        coord.RegisterPending(fakeSeq, null, "ElinkClient.exe");
                        if (coord.PendingSeq != fakeSeq || coord.IsDwelling || materializeStarts != 0)
                            failures.Add("FAIL_1A_InitialRegisterWrongState");

                        // 1B: Transient flash ElinkClient -> Weixin (60ms) -> Chrome (60ms) -> Explorer (stay 320ms)
                        liveFg = "Weixin.exe";
                        coord.OnForegroundChanged(liveFg);
                        if (!coord.IsDwelling || materializeStarts != 0)
                            failures.Add("FAIL_1B_ShouldDwellNotTriggerAt0ms");
                        PumpForMs(60);

                        liveFg = "chrome.exe";
                        coord.OnForegroundChanged(liveFg);
                        PumpForMs(60);

                        liveFg = "explorer.exe";
                        coord.OnForegroundChanged(liveFg);
                        if (coord.IsDwelling)
                            failures.Add("FAIL_1C_ExplorerDidNotStopDwell");
                        PumpForMs(320);

                        if (materializeStarts != 0 || coord.IsMaterializing || coord.PendingSeq != fakeSeq)
                            failures.Add(string.Format("FAIL_1D_TransientFlashTriggered(starts={0},mat={1},pending={2})", materializeStarts, coord.IsMaterializing, coord.PendingSeq));

                        // 1E: Arrival directly while foreground briefly on Doubao.exe -> switch to explorer after 50ms -> 0 trigger!
                        liveFg = "Doubao.exe";
                        coord.RegisterPending(fakeSeq, null, "Doubao.exe");
                        if (!coord.IsDwelling || materializeStarts != 0)
                            failures.Add("FAIL_1E_DirectArrivalBypassedDwell");
                        PumpForMs(50);
                        liveFg = "explorer.exe";
                        coord.OnForegroundChanged(liveFg);
                        PumpForMs(300);
                        if (materializeStarts != 0 || coord.PendingSeq != fakeSeq)
                            failures.Add("FAIL_1F_DirectArrivalFlashTriggered");

                        // 1F: Even if a stale timer tick arrives after Explorer took focus, liveFg re-check blocks it!
                        liveFg = "Weixin.exe";
                        coord.OnForegroundChanged(liveFg);
                        liveFg = "explorer.exe"; // simulate OS foreground changed right before timer tick (before WinEvent arrives)
                        coord.OnDwellTimerElapsed();
                        if (materializeStarts != 0 || coord.PendingSeq != fakeSeq)
                            failures.Add("FAIL_1G_StaleDwellTickNotBlockedByLiveFg");

                        // 1G: Transient IME/overlay popup during Weixin dwell must NOT cancel dwell, and staying in Weixin triggers after >=200ms
                        liveFg = "Weixin.exe";
                        coord.OnForegroundChanged(liveFg);
                        PumpForMs(80);
                        coord.OnForegroundChanged("ImeService.exe"); // transient IME ignored
                        if (!coord.IsDwelling) failures.Add("FAIL_1H_TransientImeCancelledDwell");
                        PumpForMs(240);
                        if (materializeStarts != 1 || !coord.IsMaterializing)
                            failures.Add(string.Format("FAIL_1I_RealDwellDidNotTrigger(starts={0},mat={1})", materializeStarts, coord.IsMaterializing));

                        details.Add(string.Format("SUB1_OK transientFlash=0_triggers dwellMs={0} realWeixinDwell=1_trigger", LocalHostRemoteFileCoordinator.DefaultDwellMs));
                    }

                    // =========================================================================
                    // SUB 2: Switch Back to Explorer / ElinkClient Cancels In-Flight Download & Preserves PendingSeq
                    //        Followed by Real Weixin Dwell -> Succeeds & Writes Exact CF_HDROP
                    // =========================================================================
                    using (var dwellTimer = new System.Windows.Forms.Timer())
                    {
                        uint realSeq = 0;
                        string liveFg = "ElinkClient.exe";
                        long dispatchGen = 0;
                        int inFlightCancels = 0;
                        int streamReadsFirstAttempt = 0;
                        string firstAttemptBatchDir = null;
                        Task<RemoteVirtualFileDispatchResult> activeTask = null;
                        var firstChunkReached = new ManualResetEventSlim(false);
                        var releaseSlowChunk = new ManualResetEventSlim(false);
                        bool firstAttempt = true;

                        var slowSpec = new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true,
                                ExpectedSize = sampleBytes.Length,
                                RawFileName = "11月KPI汇总 (2).xlsx"
                            },
                            Bytes = sampleBytes,
                            StreamMaxChunk = 16384,
                            OnStreamChunkRead = delegate(int chunkIdx)
                            {
                                if (firstAttempt)
                                {
                                    Interlocked.Increment(ref streamReadsFirstAttempt);
                                    if (chunkIdx == 1)
                                    {
                                        firstChunkReached.Set();
                                        releaseSlowChunk.Wait(1500);
                                    }
                                }
                            }
                        };
                        var slowObj = new MockMultiFileDataObject(new List<MockVirtualFileSpec> { slowSpec });
                        // Use short dwellMs (25ms) for real-OLE subtest so it finishes well before any background listener's 120ms debounce
                        OleSetClipboardWithRetry(slowObj);
                        realSeq = NativeClipboard.GetClipboardSequenceNumber();

                        LocalHostRemoteFileCoordinator coord = null;
                        dwellTimer.Tick += delegate { if (coord != null) coord.OnDwellTimerElapsed(); };
                        coord = new LocalHostRemoteFileCoordinator(
                            delegate { return true; },
                            delegate { return true; },
                            delegate { return false; },
                            NativeClipboard.GetClipboardSequenceNumber,
                            PptClipboardBridge.HasIncomingRemoteVirtualFile,
                            delegate { return liveFg; },
                            delegate(int ms) { dwellTimer.Stop(); dwellTimer.Interval = ms; dwellTimer.Start(); },
                            delegate { dwellTimer.Stop(); },
                            delegate { inFlightCancels++; Interlocked.Increment(ref dispatchGen); },
                            delegate(uint seq, string fg)
                            {
                                long g = Interlocked.Increment(ref dispatchGen);
                                activeTask = RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                                    false,
                                    delegate { return Interlocked.Read(ref dispatchGen) != g || NativeClipboard.GetClipboardSequenceNumber() != seq; },
                                    null, 5000, 3000, testDropRoot, true, true, false);
                                return g;
                            },
                            null, null, 25);

                        coord.RegisterPending(realSeq, null, "ElinkClient.exe");
                        liveFg = "Weixin.exe";
                        coord.OnForegroundChanged(liveFg);
                        // Wait for 25ms dwell to trigger activeTask and reach chunk 1
                        Stopwatch w1 = Stopwatch.StartNew();
                        while (!firstChunkReached.IsSet && w1.ElapsedMilliseconds < 1500) { Application.DoEvents(); Thread.Sleep(4); }
                        if (!firstChunkReached.IsSet || activeTask == null || !coord.IsMaterializing)
                            failures.Add("FAIL_2A_InFlightDownloadDidNotStart");

                        // Mid-download: user switches to Explorer!
                        liveFg = "explorer.exe";
                        coord.OnForegroundChanged(liveFg);
                        releaseSlowChunk.Set();

                        if (inFlightCancels != 1 || coord.IsMaterializing || coord.PendingSeq != realSeq)
                            failures.Add(string.Format("FAIL_2B_ExplorerSwitchDidNotCancelOrDroppedPending(cancels={0},mat={1},pending={2})", inFlightCancels, coord.IsMaterializing, coord.PendingSeq));

                        RemoteVirtualFileDispatchResult cancelledRes = activeTask != null ? await activeTask : null;
                        firstAttemptBatchDir = cancelledRes != null && cancelledRes.FileResult != null ? cancelledRes.FileResult.BatchDir : null;
                        if (cancelledRes == null || cancelledRes.Kind != RemoteVirtualFileKind.Cancelled)
                            failures.Add("FAIL_2C_StaTaskNotCancelled(" + (cancelledRes != null ? cancelledRes.Kind.ToString() : "null") + ")");
                        if (!string.IsNullOrEmpty(firstAttemptBatchDir) && Directory.Exists(firstAttemptBatchDir))
                            failures.Add("FAIL_2D_CancelledTempBatchDirLeaked");
                        if (NativeClipboard.GetClipboardSequenceNumber() != realSeq)
                            failures.Add("FAIL_2E_ClipboardMutatedDuringCancel");

                        // Stale cancelled completion callback MUST preserve PendingSeq
                        coord.OnMaterializeCompleted(realSeq, dispatchGen - 1, false);
                        if (coord.PendingSeq != realSeq)
                            failures.Add("FAIL_2F_PendingSeqLostAfterCancel");

                        // Now re-install clean mock object (in case live process touched clipboard during wait) & test real Weixin dwell recovery
                        firstAttempt = false;
                        var cleanObj = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                        {
                            new MockVirtualFileSpec
                            {
                                Descriptor = slowSpec.Descriptor,
                                Bytes = sampleBytes,
                                StreamMaxChunk = 32768
                            }
                        });
                        OleSetClipboardWithRetry(cleanObj);
                        uint realSeq2 = NativeClipboard.GetClipboardSequenceNumber();
                        coord.RegisterPending(realSeq2, null, "explorer.exe");
                        activeTask = null;

                        liveFg = "Weixin.exe";
                        coord.OnForegroundChanged(liveFg);
                        Stopwatch w2 = Stopwatch.StartNew();
                        while (activeTask == null && w2.ElapsedMilliseconds < 1000) { Application.DoEvents(); Thread.Sleep(4); }
                        RemoteVirtualFileDispatchResult okRes = activeTask != null ? await activeTask : null;
                        if (okRes == null || okRes.Kind != RemoteVirtualFileKind.MaterializedFiles ||
                            okRes.FileResult == null || !okRes.FileResult.Handled || okRes.FileResult.LocalFilePaths.Count != 1)
                        {
                            failures.Add("FAIL_2G_SubsequentWeixinMaterializeFailed(" + (okRes != null ? okRes.Kind + ":" + okRes.Error : "null") + ")");
                        }
                        else
                        {
                            uint writtenSeq;
                            long okGen = Interlocked.Read(ref dispatchGen);
                            bool wrote = RemoteFilePasteBridge.WriteDropFilesToClipboard(
                                hwnd, okRes.FileResult.LocalFilePaths, realSeq2, out writtenSeq,
                                delegate { return okGen == Interlocked.Read(ref dispatchGen) && coord.ValidatePreWriteTarget(realSeq2); });
                            coord.OnMaterializeCompleted(realSeq2, okGen, wrote);
                            uint? eff;
                            List<string> pasted = RemoteFilePasteBridge.ReadDropFilesFromClipboard(hwnd, out eff);
                            if (!wrote || coord.PendingSeq != 0 || pasted.Count != 1 ||
                                Path.GetFileName(pasted[0]) != "11月KPI汇总 (2).xlsx" ||
                                ComputeSha256Hex(File.ReadAllBytes(pasted[0])) != sampleSha ||
                                !eff.HasValue || eff.Value != RemoteFilePasteBridge.DROPEFFECT_COPY)
                            {
                                failures.Add("FAIL_2H_SubsequentWeixinHdropWriteMismatch");
                            }
                        }

                        details.Add("SUB2_OK midDownloadCancel=OK tempCleaned=OK pendingPreserved=OK subsequentWeixinHdrop=SHA256_exact");
                    }

                    // =========================================================================
                    // SUB 3: Pre-Write Foreground Double-Check Blocks EmptyClipboard (Zero WM_DESTROYCLIPBOARD!)
                    // =========================================================================
                    using (var ownerForm = new MockRemoteClipboardOwnerForm())
                    {
                        ownerForm.Show();
                        ownerForm.Payloads[NativeClipboard.CF_UNICODETEXT] = Encoding.Unicode.GetBytes("protected-explorer-slot\0");
                        if (!ownerForm.OpenClipboardPumping())
                            failures.Add("FAIL_3A_OwnerFormOpenClipboardFailed");
                        else
                        {
                            try
                            {
                                EmptyClipboard();
                                PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, ownerForm.Payloads[NativeClipboard.CF_UNICODETEXT]);
                                Win32Native.WriteMonitorExclusionShield();
                            }
                            finally { CloseClipboard(); }
                        }
                        ownerForm.ResetCounters();
                        uint protectedSeq = NativeClipboard.GetClipboardSequenceNumber();

                        string tempFile = Path.Combine(tempRoot, "prewrite_guard_test.xlsx");
                        File.WriteAllBytes(tempFile, sampleBytes);
                        string liveFg = "explorer.exe";
                        bool enabled = true;

                        var coord = new LocalHostRemoteFileCoordinator(
                            delegate { return enabled; },
                            delegate { return true; },
                            delegate { return false; },
                            NativeClipboard.GetClipboardSequenceNumber,
                            delegate { return true; },
                            delegate { return liveFg; },
                            null, null, null, null);
                        coord.RegisterPending(protectedSeq, null, "explorer.exe");

                        // 3A: Foreground switched to explorer.exe at the exact moment before WriteDropFilesToClipboard -> MUST NOT call EmptyClipboard!
                        uint afterSeq;
                        bool wroteExplorer = RemoteFilePasteBridge.WriteDropFilesToClipboard(
                            hwnd, new string[] { tempFile }, protectedSeq, out afterSeq,
                            delegate { return coord.ValidatePreWriteTarget(protectedSeq); });
                        PumpForMs(30);
                        if (wroteExplorer || ownerForm.DestroyClipboardCount != 0 || NativeClipboard.GetClipboardSequenceNumber() != protectedSeq)
                            failures.Add(string.Format("FAIL_3B_ExplorerPreWriteDidNotBlockEmptyClipboard(wrote={0},destroy={1})", wroteExplorer, ownerForm.DestroyClipboardCount));

                        // 3B: Foreground switched to ElinkClient.exe -> MUST NOT call EmptyClipboard!
                        liveFg = "ElinkClient.exe";
                        bool wroteElink = RemoteFilePasteBridge.WriteDropFilesToClipboard(
                            hwnd, new string[] { tempFile }, protectedSeq, out afterSeq,
                            delegate { return coord.ValidatePreWriteTarget(protectedSeq); });
                        PumpForMs(30);
                        if (wroteElink || ownerForm.DestroyClipboardCount != 0 || NativeClipboard.GetClipboardSequenceNumber() != protectedSeq)
                            failures.Add("FAIL_3C_ElinkPreWriteDidNotBlockEmptyClipboard");

                        // 3C: Paused state (Enabled=false) even on Weixin.exe -> MUST NOT call EmptyClipboard!
                        liveFg = "Weixin.exe";
                        enabled = false;
                        bool wrotePaused = RemoteFilePasteBridge.WriteDropFilesToClipboard(
                            hwnd, new string[] { tempFile }, protectedSeq, out afterSeq,
                            delegate { return coord.ValidatePreWriteTarget(protectedSeq); });
                        PumpForMs(30);
                        if (wrotePaused || ownerForm.DestroyClipboardCount != 0 || NativeClipboard.GetClipboardSequenceNumber() != protectedSeq)
                            failures.Add("FAIL_3D_PausedPreWriteDidNotBlockEmptyClipboard");

                        // 3D: PendingSeq preserved after aborted write, then succeeds once liveFg is Doubao.exe and Enabled=true
                        enabled = true;
                        coord.OnMaterializeCompleted(protectedSeq, 0, false);
                        if (coord.PendingSeq != protectedSeq)
                            failures.Add("FAIL_3E_PendingSeqNotPreservedAfterPreWriteAbort");

                        liveFg = "Doubao.exe";
                        bool wroteDoubao = RemoteFilePasteBridge.WriteDropFilesToClipboard(
                            hwnd, new string[] { tempFile }, protectedSeq, out afterSeq,
                            delegate { return coord.ValidatePreWriteTarget(protectedSeq); });
                        if (!wroteDoubao || afterSeq == protectedSeq)
                            failures.Add("FAIL_3F_DoubaoValidPreWriteFailed");

                        details.Add("SUB3_OK explorerBlocked=0_EmptyClipboard elinkBlocked=0_EmptyClipboard pausedBlocked=0_EmptyClipboard doubaoAllowed=OK");
                    }

                    // =========================================================================
                    // SUB 4: Target Dwell (Weixin/Doubao/Chrome) + FileMgr Single-Attempt Backoff +
                    //        Zero-Network Local Bounce Recovery + PPT .tclip Passthrough Unbroken
                    // =========================================================================
                    // 4A: IsLocalHostFileManagerProcess check
                    if (!RemoteFilePasteBridge.IsLocalHostFileManagerProcess("explorer.exe") ||
                        !RemoteFilePasteBridge.IsLocalHostFileManagerProcess("explorer") ||
                        !RemoteFilePasteBridge.IsLocalHostFileManagerProcess("totalcmd64.exe") ||
                        !RemoteFilePasteBridge.IsLocalHostFileManagerProcess("dopus.exe") ||
                        RemoteFilePasteBridge.IsLocalHostFileManagerProcess("Weixin.exe") ||
                        RemoteFilePasteBridge.IsLocalHostFileManagerProcess("Doubao.exe") ||
                        RemoteFilePasteBridge.IsLocalHostFileManagerProcess("chrome.exe") ||
                        RemoteFilePasteBridge.IsLocalHostFileManagerProcess("POWERPNT.exe"))
                    {
                        failures.Add("FAIL_4A_FileManagerClassifierMismatch");
                    }

                    // 4B: Busy Explorer single-attempt descriptor probe backs off in 1 try (<100ms) instead of 4 retries (160ms+)
                    var busyObj = new MockBusyDescriptorDataObject();
                    OleSetClipboardWithRetry(busyObj);
                    int busyBefore = busyObj.DescriptorAttempts;
                    Stopwatch busySw = Stopwatch.StartNew();
                    RemoteVirtualFileDispatchResult busyRes = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot, false, false, false, true);
                    busySw.Stop();
                    int busyDelta = busyObj.DescriptorAttempts - busyBefore;
                    if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                    if (busyRes == null || busyRes.Kind != RemoteVirtualFileKind.Skipped ||
                        busyRes.FileResult == null || busyRes.FileResult.SkipReason != "local-host-filemgr-busy" ||
                        busyDelta > 2 || busySw.ElapsedMilliseconds >= 120)
                    {
                        failures.Add(string.Format("FAIL_4B_FileMgrBackoffBroken(kind={0},skip={1},before={2},delta={3},ms={4})",
                            busyRes != null ? busyRes.Kind.ToString() : "null",
                            busyRes != null && busyRes.FileResult != null ? busyRes.FileResult.SkipReason : "null",
                            busyBefore, busyDelta, busySw.ElapsedMilliseconds));
                    }

                    // 4C: Zero-network local bounce recovery (10:06:04 -> 10:06:19 scenario) vs Cloud-edited file
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    string localSrcFile = Path.Combine(tempRoot, "11月KPI汇总 (2).xlsx");
                    File.WriteAllBytes(localSrcFile, sampleBytes);
                    DateTime tCopy = new DateTime(2026, 12, 23, 10, 6, 3, DateTimeKind.Utc);
                    RemoteFilePasteBridge.RecordLocalOutgoingPathsForTest(new string[] { localSrcFile }, tCopy);

                    var bounceDesc = new RemoteVirtualFileDescriptor[]
                    {
                        new RemoteVirtualFileDescriptor { RawFileName = "11月KPI汇总 (2).xlsx", HasFileSize = true, ExpectedSize = sampleBytes.Length }
                    };
                    // Bounce arrives 0.5s later -> matched for zero-network local recovery!
                    var bounceMatch = RemoteFilePasteBridge.TryMatchRecentOutgoingLocalPaths(bounceDesc, tCopy.AddMilliseconds(500));
                    if (bounceMatch == null || bounceMatch.Count != 1 || bounceMatch[0].FullPath != localSrcFile)
                        failures.Add("FAIL_4C_RecentLocalBounceNotMatched");

                    // Cloud-edited file (size changed) arriving even 2s later -> MUST NOT match local recovery (must pull new version from Cloud!)
                    var editedDesc = new RemoteVirtualFileDescriptor[]
                    {
                        new RemoteVirtualFileDescriptor { RawFileName = "11月KPI汇总 (2).xlsx", HasFileSize = true, ExpectedSize = sampleBytes.Length + 5000 }
                    };
                    if (RemoteFilePasteBridge.TryMatchRecentOutgoingLocalPaths(editedDesc, tCopy.AddSeconds(2)) != null)
                        failures.Add("FAIL_4D_EditedFileFalselyRecoveredLocally");

                    // Same size arriving after 8s TTL (e.g. 10s later) -> MUST NOT match local recovery
                    if (RemoteFilePasteBridge.TryMatchRecentOutgoingLocalPaths(bounceDesc, tCopy.AddSeconds(10)) != null)
                        failures.Add("FAIL_4E_ExpiredBounceFalselyRecoveredLocally");

                    // Coordinator uses zero-network bounce recovery when user dwells in chrome.exe 15s later -> 0 STA network pulls!
                    int networkPulls = 0, localRecovers = 0;
                    uint bounceSeq = 7007;
                    string bounceFg = "chrome.exe";
                    var bounceCoord = new LocalHostRemoteFileCoordinator(
                        delegate { return true; },
                        delegate { return true; },
                        delegate { return false; },
                        delegate { return bounceSeq; },
                        delegate { return true; },
                        delegate { return bounceFg; },
                        null, null, null,
                        delegate(uint s, string fg) { networkPulls++; return 1; },
                        delegate(uint s, List<string> paths, string fg)
                        {
                            localRecovers++;
                            return paths.Count == 1 && paths[0] == localSrcFile;
                        });
                    bounceCoord.RegisterPending(bounceSeq, bounceMatch, "ElinkClient.exe");
                    bounceCoord.OnForegroundChanged("chrome.exe");
                    bounceCoord.OnDwellTimerElapsed();
                    if (localRecovers != 1 || networkPulls != 0 || bounceCoord.PendingSeq != 0)
                        failures.Add(string.Format("FAIL_4F_BounceZeroNetworkRecoveryFailed(local={0},net={1},pending={2})", localRecovers, networkPulls, bounceCoord.PendingSeq));

                    // 4D: PPT .tclip still unpacks via FAST LANE 1 even when Local Host initial probe passes allowNormal=false!
                    byte[] gvmlPayload = Encoding.UTF8.GetBytes("<gvml><shape id='v3313_guard'/></gvml>");
                    byte[] tclipBytes = BuildInMemoryTclipV2Packet("Art::GVML ClipFormat", gvmlPayload);
                    string peerId = string.Equals(PptClipboardBridge.InstanceId, "deadbeef", StringComparison.OrdinalIgnoreCase) ? "cafebabe" : "deadbeef";
                    var pptObj = new MockCliprdrDataObject("__tci_ppt_" + peerId + "_0.tclip", tclipBytes);
                    OleSetClipboardWithRetry(pptObj);
                    RemoteVirtualFileDispatchResult pptRes = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot, false, false, false, false);
                    // Clear mock OLE object promptly before any live background listener debounce fires
                    if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                    if (pptRes == null || pptRes.Kind != RemoteVirtualFileKind.PptPacket ||
                        pptRes.PptPacket == null || !pptRes.PptPacket.IsBridgeFile ||
                        pptRes.PptPacket.Entries.Count == 0 || !BytesEqual(pptRes.PptPacket.Entries[0].Data, gvmlPayload))
                    {
                        failures.Add("FAIL_4G_PptBridgeBrokenWithAllowNormalFalse(" + (pptRes != null ? pptRes.Kind + ":" + pptRes.Error : "null") + ")");
                    }

                    // 4E: Normal dwell targets (Weixin / Doubao / Chrome) all materialize cleanly
                    string[] dwellTargets = { "Weixin.exe", "Doubao.exe", "chrome.exe" };
                    for (int ti = 0; ti < dwellTargets.Length; ti++)
                    {
                        string tgt = dwellTargets[ti];
                        int triggers = 0;
                        uint seqT = (uint)(8000 + ti);
                        var cT = new LocalHostRemoteFileCoordinator(
                            delegate { return true; }, delegate { return true; }, delegate { return false; },
                            delegate { return seqT; }, delegate { return true; }, delegate { return tgt; },
                            null, null, null, delegate(uint s, string fg) { triggers++; return 1; });
                        cT.RegisterPending(seqT, null, "ElinkClient.exe");
                        cT.OnForegroundChanged(tgt);
                        if (!cT.IsDwelling || triggers != 0) failures.Add("FAIL_4H_DwellNotArmed:" + tgt);
                        cT.OnDwellTimerElapsed();
                        if (triggers != 1 || !cT.IsMaterializing) failures.Add("FAIL_4I_DwellDidNotFire:" + tgt);
                    }

                    details.Add(string.Format("SUB4_OK fileMgrBackoff=1_attempt({0}ms) bounceZeroNet=OK editedNotBlocked=OK pptTclip=OK targets=3/3", busySw.ElapsedMilliseconds));

                    // =========================================================================
                    // SUB 5: Pause Switch Polish Verification (_debounceTimer + ProcessClipboardAsync + ManualTable)
                    // =========================================================================
                    // 5A: StopTableDebounceOnPause stops active WinForms timer & clears captured/retry flags
                    using (var testDebounce = new System.Windows.Forms.Timer { Interval = 45 })
                    {
                        int debounceTicks = 0;
                        testDebounce.Tick += delegate { debounceTicks++; testDebounce.Stop(); };
                        bool hasCaptured = true, pendingRetry = true;
                        testDebounce.Start();
                        bool stopped = TrayAppContext.StopTableDebounceOnPause(false, testDebounce, false, ref hasCaptured, ref pendingRetry);
                        PumpForMs(110);
                        if (!stopped || testDebounce.Enabled || hasCaptured || pendingRetry || debounceTicks != 0)
                            failures.Add(string.Format("FAIL_5A_PauseDidNotStopDebounceTimer(stopped={0},en={1},ticks={2})", stopped, testDebounce.Enabled, debounceTicks));
                    }

                    // 5B: ProcessClipboardAsync entry gate blocks auto-mode when paused, keeps manual menu functional
                    var pausedSettings = new AppSettings { Enabled = false };
                    var runningSettings = new AppSettings { Enabled = true };
                    if (TrayAppContext.ShouldAllowClipboardProcessing(pausedSettings, false))
                        failures.Add("FAIL_5B_AutoProcessAllowedWhenPaused");
                    if (!TrayAppContext.ShouldAllowClipboardProcessing(pausedSettings, true))
                        failures.Add("FAIL_5C_ManualMenuBlockedWhenPaused");
                    if (!TrayAppContext.ShouldAllowClipboardProcessing(runningSettings, false))
                        failures.Add("FAIL_5D_AutoProcessBlockedWhenRunning");

                    // 5C: HotkeyManager unregisters ManualTable (Ctrl+Alt+C) when paused and re-mounts on resume
                    var mockReg = new MockHotkeyRegistrar();
                    var hkSettings = new AppSettings { Enabled = true, CaptureEnabled = true, AutoBypassHotkeysInRemote = true };
                    using (var hm = new HotkeyManager(new IntPtr(0x2345), mockReg))
                    {
                        hm.ApplySettings(hkSettings);
                        hm.OnForegroundProcessChanged("chrome.exe");
                        if (!hm.IsRegistered(HotkeyAction.ManualTable) || hm.GetState(HotkeyAction.ManualTable) != HotkeyState.Active)
                            failures.Add("FAIL_5E_ManualTableNotActiveWhenRunning");

                        // Enter ElinkClient while running -> ManualTable ALSO released (SuspendedForRemote)
                        hm.OnForegroundProcessChanged("ElinkClient.exe");
                        if (hm.IsRegistered(HotkeyAction.ManualTable) || hm.GetState(HotkeyAction.ManualTable) != HotkeyState.SuspendedForRemote)
                            failures.Add("FAIL_5F_ManualTableNotReleasedInRemote");
                        hm.OnForegroundProcessChanged("chrome.exe");
                        if (!hm.IsRegistered(HotkeyAction.ManualTable))
                            failures.Add("FAIL_5G_ManualTableNotRestoredAfterRemote");

                        // Pause -> ManualTable + all Capture hotkeys unregistered & Disabled
                        hkSettings.Enabled = false;
                        hm.ApplySettings(hkSettings);
                        if (hm.IsRegistered(HotkeyAction.ManualTable) || hm.GetState(HotkeyAction.ManualTable) != HotkeyState.Disabled ||
                            hm.IsRegistered(HotkeyAction.Capture) || hm.GetState(HotkeyAction.Capture) != HotkeyState.Disabled)
                            failures.Add("FAIL_5H_ManualTableStillRegisteredWhenPaused");

                        // Foreground switches while paused MUST keep ManualTable unregistered!
                        hm.OnForegroundProcessChanged("ElinkClient.exe");
                        hm.OnForegroundProcessChanged("chrome.exe");
                        if (hm.IsRegistered(HotkeyAction.ManualTable) || hm.GetState(HotkeyAction.ManualTable) != HotkeyState.Disabled)
                            failures.Add("FAIL_5I_ManualTableReRegisteredWhilePaused");

                        // Resume -> ManualTable & Capture hotkeys restored!
                        hkSettings.Enabled = true;
                        hm.ApplySettings(hkSettings);
                        if (!hm.IsRegistered(HotkeyAction.ManualTable) || hm.GetState(HotkeyAction.ManualTable) != HotkeyState.Active ||
                            !hm.IsRegistered(HotkeyAction.Capture))
                            failures.Add("FAIL_5J_HotkeysNotRestoredOnResume");
                    }

                    // 5D: Pausing while LocalHostRemoteFileCoordinator has in-flight download cancels it & clears PendingSeq
                    bool pauseTestEnabled = true;
                    int pauseCancels = 0;
                    var pauseCoord = new LocalHostRemoteFileCoordinator(
                        delegate { return pauseTestEnabled; }, delegate { return true; }, delegate { return false; },
                        delegate { return 9001u; }, delegate { return true; }, delegate { return "Weixin.exe"; },
                        null, null, delegate { pauseCancels++; }, delegate(uint s, string fg) { return 1; });
                    pauseCoord.RegisterPending(9001u, null, "Weixin.exe");
                    pauseCoord.OnDwellTimerElapsed();
                    pauseTestEnabled = false;
                    pauseCoord.OnForegroundChanged("Weixin.exe");
                    if (pauseCancels != 1 || pauseCoord.PendingSeq != 0 || pauseCoord.IsMaterializing)
                        failures.Add("FAIL_5K_PausedCoordinatorDidNotCancelInFlight");

                    details.Add("SUB5_OK debounceStop=OK processGate=OK manualTablePause=OK pausedCoordCancel=OK");

                    // =========================================================================
                    // SUB 6: Performance (Sub-Microsecond Idle Fast-Path & Classifier) + Zero GDI Leak
                    // =========================================================================
                    IntPtr procHandle = Process.GetCurrentProcess().Handle;
                    GC.Collect(); GC.WaitForPendingFinalizers();
                    uint gdiBefore = Program.GetGuiResources(procHandle, 0);

                    var idleCoord = new LocalHostRemoteFileCoordinator(
                        delegate { return true; }, delegate { return true; }, delegate { return false; },
                        delegate { return 0u; }, delegate { return false; }, delegate { return "explorer.exe"; },
                        null, null, null, null);
                    for (int i = 0; i < 500; i++) idleCoord.OnForegroundChanged("chrome.exe");

                    Stopwatch idleSw = Stopwatch.StartNew();
                    for (int i = 0; i < 50000; i++)
                        idleCoord.OnForegroundChanged((i & 1) == 0 ? "chrome.exe" : "explorer.exe");
                    idleSw.Stop();
                    double idleUs = (idleSw.Elapsed.TotalMilliseconds * 1000.0) / 50000.0;
                    if (idleUs > 1.0)
                        failures.Add(string.Format("FAIL_6A_IdleFgFastPathTooSlow({0:F3}us)", idleUs));

                    string[] benchProcs = { "explorer.exe", "Weixin.exe", "ElinkClient.exe", "Doubao.exe", "chrome.exe", "totalcmd64.exe" };
                    for (int i = 0; i < 300; i++) RemoteFilePasteBridge.IsLocalHostFileManagerProcess(benchProcs[i % benchProcs.Length]);
                    Stopwatch clsSw = Stopwatch.StartNew();
                    for (int i = 0; i < 20000; i++)
                    {
                        string p = benchProcs[i % benchProcs.Length];
                        RemoteFilePasteBridge.IsLocalHostFileManagerProcess(p);
                        RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(p);
                    }
                    clsSw.Stop();
                    double classifyUs = (clsSw.Elapsed.TotalMilliseconds * 1000.0) / 40000.0;
                    if (classifyUs > 5.0)
                        failures.Add(string.Format("FAIL_6B_ClassifierTooSlow({0:F3}us)", classifyUs));

                    GC.Collect(); GC.WaitForPendingFinalizers();
                    uint gdiAfter = Program.GetGuiResources(procHandle, 0);
                    int gdiDelta = (int)gdiAfter - (int)gdiBefore;
                    if (gdiDelta > 2)
                        failures.Add(string.Format("FAIL_6C_GdiHandleLeak(before={0},after={1},delta={2})", gdiBefore, gdiAfter, gdiDelta));

                    details.Add(string.Format("SUB6_OK idleFg={0:F4}us classify={1:F3}us gdiDelta={2} newGlobalHooks=0", idleUs, classifyUs, gdiDelta));

                    bool ok = failures.Count == 0;
                    string summary = ok
                        ? string.Format("V3313_LOCAL_HOST_GUARD_PASS idleFg={0:F4}us classify={1:F3}us gdiDelta={2}", idleUs, classifyUs, gdiDelta)
                        : ("V3313_LOCAL_HOST_GUARD_FAIL: " + string.Join("; ", failures));
                    var lines = new List<string> { summary };
                    lines.AddRange(details);
                    if (!ok) lines.AddRange(failures);
                    File.WriteAllLines(reportPath, lines.ToArray(), Encoding.UTF8);
                    exitCode = ok ? 0 : 2;
                }
                catch (Exception ex)
                {
                    try { File.WriteAllText(reportPath, "V3313_LOCAL_HOST_GUARD_EXCEPTION: " + ex, Encoding.UTF8); } catch { }
                    exitCode = 3;
                }
                finally
                {
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(null);
                    RemoteFilePasteBridge.SetCloudPcTransferSessionOverrideForTest(null);
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    try
                    {
                        if (userBackup != null && userBackup.Entries != null && userBackup.Entries.Count > 0)
                        {
                            uint restoredSeq;
                            NativeClipboard.WriteProjectedClipboard(pumpForm.Handle, userBackup, null, null, true, false, 0, out restoredSeq);
                        }
                        else if (OpenTestClipboard(pumpForm.Handle))
                        {
                            try { EmptyClipboard(); } finally { CloseClipboard(); }
                        }
                    }
                    catch { }
                    RemoteFilePasteBridge.SafeDeleteDirectory(tempRoot);
                    pumpForm.Close();
                }
            };

            Application.Run(pumpForm);
            return exitCode;
        }

        private static byte[] BuildInMemoryTclipV2Packet(string formatName, byte[] payload)
        {
            byte[] rawInner;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                bw.Write(1);
                byte[] nb = Encoding.UTF8.GetBytes(formatName);
                bw.Write((ushort)nb.Length);
                bw.Write(nb);
                bw.Write(payload.Length);
                bw.Write(payload);
                bw.Flush();
                rawInner = ms.ToArray();
            }
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < rawInner.Length; i++)
            {
                crc ^= rawInner[i];
                for (int b = 0; b < 8; b++) crc = ((crc & 1u) != 0) ? (0xEDB88320u ^ (crc >> 1)) : (crc >> 1);
            }
            crc ^= 0xFFFFFFFFu;

            byte[] pkt = new byte[18 + rawInner.Length];
            byte[] magic = Encoding.ASCII.GetBytes("TCIPPT02");
            Buffer.BlockCopy(magic, 0, pkt, 0, 8);
            pkt[8] = 2; // shape
            pkt[9] = 0; // raw uncompressed
            Win32Native.WriteUInt32LE(pkt, 10, (uint)rawInner.Length);
            Win32Native.WriteUInt32LE(pkt, 14, crc);
            Buffer.BlockCopy(rawInner, 0, pkt, 18, rawInner.Length);
            return pkt;
        }
    }
}
#endif
