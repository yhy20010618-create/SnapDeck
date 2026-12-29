#if SNAPDECK_TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TableClipImg
{
    internal static partial class SnapDeckSelfTests
    {
        [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string label);
        [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);

        /// <summary>
        /// Real Win32 delayed-render clipboard owner simulating ElinkVdagent / ElinkClient / WPS.
        /// Counts WM_DESTROYCLIPBOARD (0x0307). No WPS application or remote channel is involved.
        /// </summary>
        private sealed class MockRemoteClipboardOwnerForm : Form
        {
            private const int WM_RENDERFORMAT = 0x0305;
            private const int WM_RENDERALLFORMATS = 0x0306;
            private const int WM_DESTROYCLIPBOARD = 0x0307;

            public readonly Dictionary<uint, byte[]> Payloads = new Dictionary<uint, byte[]>();
            private int _destroyClipboardCount;
            private int _renderCount;

            public int DestroyClipboardCount { get { return Volatile.Read(ref _destroyClipboardCount); } }
            public int RenderCount { get { return Volatile.Read(ref _renderCount); } }

            public MockRemoteClipboardOwnerForm()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                Size = new Size(1, 1);
                Location = new Point(-32000, -32000);
                Opacity = 0.01;
            }

            public void ResetCounters()
            {
                Interlocked.Exchange(ref _destroyClipboardCount, 0);
                Interlocked.Exchange(ref _renderCount, 0);
            }

            public bool OpenClipboardPumping(int maxWaitMs = 1500)
            {
                Stopwatch sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < maxWaitMs)
                {
                    if (OpenClipboard(Handle)) return true;
                    Application.DoEvents();
                    Thread.Sleep(4);
                }
                return false;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_DESTROYCLIPBOARD)
                {
                    Interlocked.Increment(ref _destroyClipboardCount);
                    return;
                }
                if (m.Msg == WM_RENDERFORMAT)
                {
                    uint fmt = (uint)m.WParam.ToInt64();
                    byte[] payload;
                    if (Payloads.TryGetValue(fmt, out payload) && payload != null)
                    {
                        Interlocked.Increment(ref _renderCount);
                        PutRawTestFormat(fmt, payload);
                    }
                    return;
                }
                if (m.Msg == WM_RENDERALLFORMATS)
                {
                    if (OpenClipboard(Handle))
                    {
                        try
                        {
                            foreach (var kv in Payloads)
                                if (kv.Value != null) PutRawTestFormat(kv.Key, kv.Value);
                        }
                        finally { CloseClipboard(); }
                    }
                    return;
                }
                base.WndProc(ref m);
            }
        }

        private static List<ClipboardEntry> CaptureFullClipboardBackup(IntPtr hwnd)
        {
            var entries = new List<ClipboardEntry>();
            if (!Win32Native.OpenClipboardRetry(hwnd, 6, 5)) throw new InvalidOperationException("backup: clipboard busy");
            try
            {
                uint fmt = 0;
                while ((fmt = Win32Native.EnumClipboardFormats(fmt)) != 0)
                {
                    if (fmt == NativeClipboard.CF_BITMAP || fmt == NativeClipboard.CF_METAFILEPICT ||
                        fmt == NativeClipboard.CF_PALETTE || fmt == NativeClipboard.CF_ENHMETAFILE ||
                        (fmt >= 0x0080 && fmt <= 0x008E))
                        continue;
                    byte[] data = Win32Native.TryReadClipboardHGlobalBytes(fmt, 64UL * 1024UL * 1024UL);
                    if (data != null && data.Length > 0)
                        entries.Add(new ClipboardEntry { Format = fmt, Data = data });
                }
            }
            finally { Win32Native.CloseClipboard(); }
            return entries;
        }

        private static bool RestoreFullClipboardBackup(IntPtr hwnd, List<ClipboardEntry> entries)
        {
            if (!Win32Native.OpenClipboardRetry(hwnd, 6, 5)) return false;
            try
            {
                if (!Win32Native.EmptyClipboard()) return false;
                for (int i = 0; i < entries.Count; i++)
                    if (!Win32Native.SetBytesToClipboard(entries[i].Format, entries[i].Data)) return false;
                return true;
            }
            catch { return false; }
            finally { Win32Native.CloseClipboard(); }
        }

        private static void WaitPrewarmAndPump(TableProjectionCoordinator coord, int timeoutMs = 4000)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                Application.DoEvents();
                var t = coord.PrewarmTask;
                if (t == null || t.IsCompleted)
                {
                    // Drain queued UI BeginInvoke callbacks
                    for (int i = 0; i < 12; i++)
                    {
                        Application.DoEvents();
                        Thread.Sleep(5);
                    }
                    return;
                }
                Thread.Sleep(10);
            }
            throw new TimeoutException("prewarm did not finish");
        }

        private static int RunV3311RemoteTableEchoTest(string reportPath)
        {
            int exitCode = 1;
            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new Size(1, 1);
            pumpForm.Location = new Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            pumpForm.Shown += delegate
            {
                var failures = new List<string>();
                var details = new List<string>();
                List<ClipboardEntry> fullBackup = null;
                MockRemoteClipboardOwnerForm mockOwner = null;
                Thread ownerThread = null;

                try
                {
                    IntPtr hwnd = pumpForm.Handle;
                    fullBackup = CaptureFullClipboardBackup(hwnd);

                    // =========================================================================
                    // SUB 1: Single-Source-of-Truth Policy Matrix & Remote-Viewer Source Guard
                    // =========================================================================
                    ProjectionTrigger[] passiveTriggers = {
                        ProjectionTrigger.RemoteArrival,
                        ProjectionTrigger.RemoteTabularReady,
                        ProjectionTrigger.RemotePrewarmReady,
                        ProjectionTrigger.ForegroundSwitch,
                        ProjectionTrigger.TabSwitch,
                        ProjectionTrigger.BusyRetryPassive,
                        ProjectionTrigger.CtrlTabSettled,
                        ProjectionTrigger.ContextMenuPopup,
                        ProjectionTrigger.BusyRetryPasteIntent,
                        ProjectionTrigger.RemotePasteIntentReady
                    };
                    ProjectionTrigger[] pasteTriggers = {
                        ProjectionTrigger.PasteKeyIntent,
                        ProjectionTrigger.MenuPasteCommand
                    };

                    foreach (ProjectionTrigger tr in passiveTriggers)
                    {
                        if (NativeClipboard.IsExplicitPasteIntentTrigger(tr))
                            failures.Add("FAIL_1A_PassiveMarkedAsPasteIntent:" + tr);

                        // Untouched remote table + pure-image target + passive trigger -> NEVER ProjectPureImage!
                        ProjectionAction aUncached = NativeClipboard.EvaluateProjectionAction(true, false, false, true, false, tr);
                        if (aUncached != ProjectionAction.MemoryPrewarmOnly)
                            failures.Add("FAIL_1B_RemotePassiveUncachedWrong(" + tr + "=" + aUncached + ")");

                        ProjectionAction aCached = NativeClipboard.EvaluateProjectionAction(true, true, false, true, false, tr);
                        if (aCached != ProjectionAction.None)
                            failures.Add("FAIL_1C_RemotePassiveCachedMutatedClipboard(" + tr + "=" + aCached + ")");

                        // Untouched remote table + lossless target -> None
                        if (NativeClipboard.EvaluateProjectionAction(true, false, false, false, false, tr) != ProjectionAction.None)
                            failures.Add("FAIL_1D_RemoteLosslessUntouchedWrong:" + tr);

                        // Projected remote table + remote viewer (ElinkClient/RustDesk/CloudDeck/mstsc) -> NEVER reverse bounce!
                        if (NativeClipboard.EvaluateProjectionAction(true, true, true, false, true, tr) != ProjectionAction.None)
                            failures.Add("FAIL_1E_RemoteViewerReverseBounce:" + tr);

                        // Projected remote table + local lossless app (WPS/Excel/Word) -> RestoreFullLossless!
                        if (NativeClipboard.EvaluateProjectionAction(true, true, true, false, false, tr) != ProjectionAction.RestoreFullLossless)
                            failures.Add("FAIL_1F_RemoteLocalOfficeRestoreMissed:" + tr);
                    }

                    foreach (ProjectionTrigger tr in pasteTriggers)
                    {
                        if (!NativeClipboard.IsExplicitPasteIntentTrigger(tr))
                            failures.Add("FAIL_1G_PasteIntentNotRecognized:" + tr);

                        // Untouched remote table + pure-image target + real paste intent -> ProjectPureImage!
                        if (NativeClipboard.EvaluateProjectionAction(true, true, false, true, false, tr) != ProjectionAction.ProjectPureImage ||
                            NativeClipboard.EvaluateProjectionAction(true, false, false, true, false, tr) != ProjectionAction.ProjectPureImage)
                            failures.Add("FAIL_1H_RemotePasteIntentBlocked:" + tr);

                        // Already pure -> None (idempotent)
                        if (NativeClipboard.EvaluateProjectionAction(true, true, true, true, false, tr) != ProjectionAction.None)
                            failures.Add("FAIL_1I_AlreadyPureNotIdempotent:" + tr);

                        // Projected remote table + remote viewer even on Ctrl -> NEVER bounce back into remote viewer!
                        if (NativeClipboard.EvaluateProjectionAction(true, true, true, false, true, tr) != ProjectionAction.None)
                            failures.Add("FAIL_1J_RemoteViewerPasteBounce:" + tr);
                    }

                    // Local table non-regression: local sheet / online table still projects on passive focus into Doubao/WeChat
                    if (NativeClipboard.EvaluateProjectionAction(false, true, false, true, false, ProjectionTrigger.LocalPrewarmReady) != ProjectionAction.ProjectPureImage ||
                        NativeClipboard.EvaluateProjectionAction(false, true, false, true, false, ProjectionTrigger.ForegroundSwitch) != ProjectionAction.ProjectPureImage ||
                        NativeClipboard.EvaluateProjectionAction(false, true, true, false, false, ProjectionTrigger.ForegroundSwitch) != ProjectionAction.RestoreFullLossless)
                    {
                        failures.Add("FAIL_1K_LocalTableProjectionRegressed");
                    }

                    // NULL-owner remote clipboard with XML Spreadsheet / WPS format while fg is a remote viewer MUST NOT be LocalSheet
                    uint cfXmlSheet = RegisterTestFormat("XML Spreadsheet");
                    uint cfWps6 = RegisterTestFormat("WPS Spreadsheets 6.0 Format");
                    if (!OpenTestClipboard(hwnd)) throw new InvalidOperationException("1L: clipboard busy");
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, Encoding.Unicode.GetBytes("A\tB\r\n1\t2\r\n\0"));
                            PutRawTestFormat(cfXmlSheet, Encoding.UTF8.GetBytes("<Workbook/>"));
                            PutRawTestFormat(NativeClipboard.CF_DIB, Build32bppBitfieldsDib(80, 40));
                            byte[] zero = new byte[4];
                            if (NativeClipboard.CF_CAN_INCLUDE_HISTORY != 0) PutRawTestFormat(NativeClipboard.CF_CAN_INCLUDE_HISTORY, zero);
                            if (NativeClipboard.CF_CAN_UPLOAD_CLOUD != 0) PutRawTestFormat(NativeClipboard.CF_CAN_UPLOAD_CLOUD, zero);
                        }
                        finally { CloseClipboard(); }
                    }
                    if (NativeClipboard.IsLocalSpreadsheetCopy("", "ElinkClient") ||
                        NativeClipboard.IsLocalSpreadsheetCopy("", "RustDesk") ||
                        NativeClipboard.IsLocalSpreadsheetCopy("", "CloudDeck") ||
                        NativeClipboard.IsLocalSpreadsheetCopy("", "mstsc"))
                    {
                        failures.Add("FAIL_1L_NullOwnerRemoteViewerMisclassifiedAsLocalSheet");
                    }
                    if (!NativeClipboard.IsLocalSpreadsheetCopy("et", "et"))
                        failures.Add("FAIL_1M_LocalWpsMisclassified");

                    details.Add("SUB1 policy matrix and remote viewer classification");

                    // =========================================================================
                    // Setup Real Win32 Delayed-Render Mock Owner + Production TableProjectionCoordinator
                    // =========================================================================
                    ManualResetEventSlim ownerReady = new ManualResetEventSlim(false);
                    ownerThread = new Thread((ThreadStart)delegate
                    {
                        mockOwner = new MockRemoteClipboardOwnerForm();
                        mockOwner.Shown += delegate { ownerReady.Set(); };
                        Application.Run(mockOwner);
                    }) { IsBackground = true };
                    ownerThread.SetApartmentState(ApartmentState.STA);
                    ownerThread.Start();

                    if (!ownerReady.Wait(5000) || mockOwner == null)
                    {
                        failures.Add("FAIL_INIT_MockOwnerTimeout");
                        return;
                    }

                    uint cfRtf = NativeClipboard.CF_RTF;
                    byte[] dib32 = Build32bppBitfieldsDib(220, 72);
                    Func<int, uint> publishRemoteElinkTable = delegate(int tag)
                    {
                        byte[] txtBytes = Encoding.Unicode.GetBytes(string.Format("部门\t指标{0}\r\n政企部\t{1}.5\r\n\0", tag, 100 + tag));
                        byte[] rtfBytes = Encoding.ASCII.GetBytes(string.Format(@"{{\rtf1\ansi\trowd\cellx1000\cellx2000\intbl 部门\cell 指标{0}\cell\row\trowd\cellx1000\cellx2000\intbl 政企部\cell {1}.5\cell\row}}", tag, 100 + tag));
                        mockOwner.Invoke(new Action(delegate
                        {
                            mockOwner.Payloads.Clear();
                            mockOwner.Payloads[NativeClipboard.CF_UNICODETEXT] = txtBytes;
                            mockOwner.Payloads[cfRtf] = rtfBytes;
                            mockOwner.Payloads[NativeClipboard.CF_DIB] = dib32;
                            if (!mockOwner.OpenClipboardPumping()) throw new InvalidOperationException("OpenClipboardPumping failed");
                            try
                            {
                                EmptyClipboard();
                                Win32Native.WriteMonitorExclusionShield();
                                foreach (uint fmt in mockOwner.Payloads.Keys) SetClipboardData(fmt, IntPtr.Zero);
                            }
                            finally { CloseClipboard(); }
                        }));
                        // Reset AFTER EmptyClipboard (in case mockOwner previously owned clipboard from prior subtest)
                        mockOwner.ResetCounters();
                        return NativeClipboard.GetClipboardSequenceNumber();
                    };

                    AppSettings testSettings = new AppSettings { Enabled = true, TableAutoImageEnabled = true, ChatPureImageLock = true };
                    ForegroundWindowInfo simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x1001), ProcessName = "Orca", WindowTitle = "Orca" };
                    long simClockTicks = new DateTime(2026, 12, 22, 18, 30, 0, DateTimeKind.Utc).Ticks;
                    int coordinatorWriteCount = 0;
                    int retryScheduleCount = 0;
                    Action pendingRetry = null;
                    Action beforeWrite = null;

                    var coordinator = new TableProjectionCoordinator(
                        delegate { return hwnd; },
                        delegate { return testSettings; },
                        delegate { return false; },
                        delegate { return pumpForm.IsDisposed; },
                        delegate { return simFg; },
                        delegate(Action a) { if (!pumpForm.IsDisposed && pumpForm.IsHandleCreated) pumpForm.BeginInvoke((MethodInvoker)delegate { a(); }); },
                        delegate(bool w) { if (w && beforeWrite != null) beforeWrite(); },
                        delegate(uint s) { coordinatorWriteCount++; },
                        delegate(Action retry) { retryScheduleCount++; pendingRetry = retry; },
                        delegate { },
                        delegate(ForegroundWindowInfo f) { },
                        delegate(bool en) { },
                        delegate { return simClockTicks; });

                    // =========================================================================
                    // SUB 2: Incident Reproduction — Remote Table Arrives While Foreground Is Orca/Doubao/WeChat/Chrome(AI)
                    //        MUST perform memory-only prewarm with ZERO EmptyClipboard & ZERO WM_DESTROYCLIPBOARD!
                    // =========================================================================
                    ForegroundWindowInfo[] passivePureTargets = {
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1001), ProcessName = "Orca", WindowTitle = "Orca" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1002), ProcessName = "Doubao", WindowTitle = "豆包" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1003), ProcessName = "Weixin", WindowTitle = "微信" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1004), ProcessName = "WeChat", WindowTitle = "微信" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1005), ProcessName = "chrome", WindowTitle = "豆包 - 字节跳动旗下 AI 智能助手 - Google Chrome" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1006), ProcessName = "chrome", WindowTitle = "Google Gemini - Google Chrome" }
                    };

                    for (int i = 0; i < passivePureTargets.Length; i++)
                    {
                        simFg = passivePureTargets[i];
                        coordinator.Clear();
                        coordinatorWriteCount = 0;
                        uint seq = publishRemoteElinkTable(10 + i);

                        // Test BOTH Express Lane 4 (Cloud PC HandleRemotePrefetchTabularReady) & Express Lane 6 (Local PC HandleRemoteArrival)
                        if ((i & 1) == 0) coordinator.HandleRemotePrefetchTabularReady(seq, seq, "ElinkVdagent");
                        else coordinator.HandleRemoteArrival(seq, "ElinkClient");

                        WaitPrewarmAndPump(coordinator);

                        if (coordinatorWriteCount != 0 ||
                            mockOwner.DestroyClipboardCount != 0 ||
                            NativeClipboard.GetClipboardSequenceNumber() != seq ||
                            Win32Native.GetClipboardOwner() != mockOwner.Handle ||
                            coordinator.ActiveCache == null ||
                            !coordinator.ActiveCache.IsAdoptedRemote ||
                            coordinator.ActiveCache.IsCurrentlyPureImage)
                        {
                            failures.Add(string.Format("FAIL_2_PassiveEchoOnArrival(fg={0},writes={1},destroy={2},seqSame={3},ownerSame={4},cached={5},pure={6})",
                                simFg.ProcessName, coordinatorWriteCount, mockOwner.DestroyClipboardCount,
                                NativeClipboard.GetClipboardSequenceNumber() == seq, Win32Native.GetClipboardOwner() == mockOwner.Handle,
                                coordinator.ActiveCache != null, coordinator.ActiveCache != null && coordinator.ActiveCache.IsCurrentlyPureImage));
                        }
                    }
                    details.Add("SUB2 simulated arrivals, targets=" + passivePureTargets.Length);

                    // =========================================================================
                    // SUB 3: Passive Window Switching & Passive Browser Tab Switching -> ZERO Echo!
                    // =========================================================================
                    coordinator.Clear();
                    coordinatorWriteCount = 0;
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x2001), ProcessName = "ElinkClient", WindowTitle = "移动云电脑" };
                    uint seq3 = publishRemoteElinkTable(30);
                    coordinator.HandleRemoteArrival(seq3, "ElinkClient");

                    ForegroundWindowInfo[] switchSeq = {
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1001), ProcessName = "Orca", WindowTitle = "Orca" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1002), ProcessName = "Doubao", WindowTitle = "豆包" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1003), ProcessName = "Weixin", WindowTitle = "微信" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1005), ProcessName = "chrome", WindowTitle = "Q4报表.xlsx - WPS云文档 - Google Chrome" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1005), ProcessName = "chrome", WindowTitle = "豆包 - 字节跳动旗下 AI 智能助手 - Google Chrome" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1005), ProcessName = "chrome", WindowTitle = "Google Gemini - Google Chrome" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x2002), ProcessName = "et", WindowTitle = "预算表.xlsx - WPS 表格" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x2001), ProcessName = "ElinkClient", WindowTitle = "移动云电脑" },
                        new ForegroundWindowInfo { Hwnd = new IntPtr(0x1001), ProcessName = "Orca", WindowTitle = "Orca" }
                    };
                    for (int i = 0; i < switchSeq.Length; i++)
                    {
                        simFg = switchSeq[i];
                        coordinator.HandleForegroundTargetChanged(simFg);
                        if (simFg.ProcessName == "chrome")
                            coordinator.EnsureProjectedForTargetInfo(simFg, ProjectionTrigger.TabSwitch);
                        WaitPrewarmAndPump(coordinator);
                    }
                    if (coordinatorWriteCount != 0 ||
                        mockOwner.DestroyClipboardCount != 0 ||
                        NativeClipboard.GetClipboardSequenceNumber() != seq3 ||
                        Win32Native.GetClipboardOwner() != mockOwner.Handle ||
                        coordinator.ActiveCache == null ||
                        coordinator.ActiveCache.IsCurrentlyPureImage)
                    {
                        failures.Add(string.Format("FAIL_3_PassiveSwitchEcho(writes={0},destroy={1},seqSame={2})",
                            coordinatorWriteCount, mockOwner.DestroyClipboardCount,
                            NativeClipboard.GetClipboardSequenceNumber() == seq3));
                    }
                    details.Add("SUB3 simulated passive window and tab changes=" + switchSeq.Length);

                    // =========================================================================
                    // SUB 4: Simulated Raw Input + real Win32 clipboard. No keys sent to any chat application.
                    // =========================================================================
                    int pasteChordHits = 0, ctxKeyHits = 0;
                    using (ModifierKeyGuard guard = new ModifierKeyGuard(hwnd) { Enabled = false })
                    {
                        guard.PasteIntentDetected += delegate(PasteIntentKind kind)
                        {
                            if (kind == PasteIntentKind.PasteChord) pasteChordHits++;
                            else if (kind == PasteIntentKind.ContextMenuKey) ctxKeyHits++;
                            coordinator.HandlePasteIntent(kind);
                        };

                        // 4A: Neither a standalone Ctrl nor the Ctrl half of a chord may claim the clipboard.
                        simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x1001), ProcessName = "Orca", WindowTitle = "Orca" };
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x11, 0x1D, 0, 0, 100);
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x11, 0x1D, ModifierKeyGuard.RI_KEY_BREAK, 0, 105);
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x11, 0x1D, 0, 0, 110);
                        if (coordinatorWriteCount != 0 || coordinator.LatchedRemotePasteIntentSeq != 0 ||
                            mockOwner.DestroyClipboardCount != 0 || NativeClipboard.GetClipboardSequenceNumber() != seq3 ||
                            Win32Native.GetClipboardOwner() != mockOwner.Handle || pasteChordHits != 0)
                            failures.Add("FAIL_4A_CtrlAlone(writes=" + coordinatorWriteCount + ")");
                        Stopwatch swPure = Stopwatch.StartNew();
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x56, 0x2F, 0, 0, 120);
                        swPure.Stop();
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x56, 0x2F, ModifierKeyGuard.RI_KEY_BREAK, 0, 130);
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x11, 0x1D, ModifierKeyGuard.RI_KEY_BREAK, 0, 140);

                        bool pureOk = coordinatorWriteCount == 1 && pasteChordHits == 1 && mockOwner.DestroyClipboardCount == 1 &&
                                      coordinator.ActiveCache != null && coordinator.ActiveCache.IsCurrentlyPureImage &&
                                      NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB) &&
                                      NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_PNG) &&
                                      !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_UNICODETEXT) &&
                                      !NativeClipboard.IsClipboardFormatAvailable(cfRtf);
                        if (!pureOk)
                            failures.Add("FAIL_4A_OrcaCtrlVProjectionFailed(writes=" + coordinatorWriteCount + ")");
                        if (!OpenTestClipboard(hwnd)) throw new InvalidOperationException("4A: clipboard busy");
                        try
                        {
                            byte[] dib = Win32Native.TryReadClipboardHGlobalBytes(NativeClipboard.CF_DIB);
                            byte[] png = Win32Native.TryReadClipboardHGlobalBytes(NativeClipboard.CF_PNG);
                            if (dib == null || dib.Length < 40 || BitConverter.ToInt16(dib, 14) != 24 ||
                                png == null || png.Length < 24 || BitConverter.ToUInt32(png, 0) != 0x474E5089)
                                failures.Add("FAIL_4A_InvalidImagePayload");
                        }
                        finally { CloseClipboard(); }

                        // A second chord should reuse the same image without a second projection.
                        guard.SimulateRawKeyboardForTest((IntPtr)1, 0x11, 0x1D, 0, 0, 150);
                        guard.SimulateRawKeyboardForTest((IntPtr)1, 0x56, 0x2F, 0, 0, 160);
                        guard.SimulateRawKeyboardForTest((IntPtr)1, 0x56, 0x2F, ModifierKeyGuard.RI_KEY_BREAK, 0, 170);
                        guard.SimulateRawKeyboardForTest((IntPtr)1, 0x11, 0x1D, ModifierKeyGuard.RI_KEY_BREAK, 0, 180);
                        if (pasteChordHits != 2 || coordinatorWriteCount != 1 || coordinator.LatchedRemotePasteIntentSeq != 0)
                            failures.Add("FAIL_4A_RepeatCtrlV");

                        // 4B: Switching to a simulated remote viewer should not rewrite the clipboard.
                        int writesBeforeViewer = coordinatorWriteCount;
                        string[] viewers = { "ElinkClient", "RustDesk", "CloudDeck", "mstsc" };
                        for (int i = 0; i < viewers.Length; i++)
                        {
                            simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x3000 + i), ProcessName = viewers[i], WindowTitle = viewers[i] };
                            coordinator.HandleForegroundTargetChanged(simFg);
                        }
                        if (coordinatorWriteCount != writesBeforeViewer)
                            failures.Add("FAIL_4B_RemoteViewerBounceAfterPaste");

                        // 4C: Switching to local WPS (et.exe) MUST restore FULL_LOSSLESS (text + RTF + image) for editable paste!
                        simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x3100), ProcessName = "et", WindowTitle = "预算表.xlsx - WPS 表格" };
                        coordinator.HandleForegroundTargetChanged(simFg);
                        if (coordinatorWriteCount != writesBeforeViewer + 1 ||
                            coordinator.ActiveCache == null || coordinator.ActiveCache.IsCurrentlyPureImage ||
                            !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_UNICODETEXT) ||
                            !NativeClipboard.IsClipboardFormatAvailable(cfRtf))
                        {
                            failures.Add("FAIL_4C_WpsRestoreFullLosslessFailed");
                        }
                        for (int read = 0; read < 2; read++)
                        {
                            if (!OpenTestClipboard(hwnd)) throw new InvalidOperationException("4C: clipboard busy");
                            try
                            {
                                byte[] text = Win32Native.TryReadClipboardHGlobalBytes(NativeClipboard.CF_UNICODETEXT);
                                byte[] rtf = Win32Native.TryReadClipboardHGlobalBytes(cfRtf);
                                if (text == null || Encoding.Unicode.GetString(text).TrimEnd('\0') != "部门\t指标30\r\n政企部\t130.5\r\n" ||
                                    !BytesEqual(rtf, mockOwner.Payloads[cfRtf]))
                                    failures.Add("FAIL_4C_OriginalTextOrRtf#" + read);
                            }
                            finally { CloseClipboard(); }
                        }

                        // 4D: Fresh remote table -> typing Shift+punctuation (bare Shift) in Weixin MUST NOT echo,
                        //     then Shift+Insert (PasteChord) MUST immediately project PURE_IMAGE!
                        coordinator.Clear(); coordinatorWriteCount = 0;
                        simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x1003), ProcessName = "Weixin", WindowTitle = "微信" };
                        uint seq4d = publishRemoteElinkTable(41);
                        coordinator.HandleRemoteArrival(seq4d, "ElinkClient");
                        WaitPrewarmAndPump(coordinator);
                        if (coordinatorWriteCount != 0) failures.Add("FAIL_4D_PrewarmWroteBeforeShift");
                        // Bare Shift down + '?' (typing Chinese punctuation) -> ZERO clipboard write!
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x10, 0x2A, 0, 0, 200);
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0xBF, 0x35, 0, 0, 205);
                        if (coordinatorWriteCount != 0 || mockOwner.DestroyClipboardCount != 0)
                            failures.Add("FAIL_4D_BareShiftPunctuationEchoed(writes=" + coordinatorWriteCount + ")");
                        // Completing Shift+Insert -> PasteChord -> immediate PURE_IMAGE!
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x2D, 0x52, ModifierKeyGuard.RI_KEY_E0, 0, 210);
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x2D, 0x52, ModifierKeyGuard.RI_KEY_E0 | ModifierKeyGuard.RI_KEY_BREAK, 0, 215);
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x10, 0x2A, ModifierKeyGuard.RI_KEY_BREAK, 0, 220);
                        if (pasteChordHits != 3 || coordinatorWriteCount != 1 || coordinator.ActiveCache == null || !coordinator.ActiveCache.IsCurrentlyPureImage ||
                            NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_UNICODETEXT))
                            failures.Add("FAIL_4D_ShiftInsertWeixinFailed");

                        // 4E: Opening a popup and leaving it unused cannot grant paste permission.
                        coordinator.Clear(); coordinatorWriteCount = 0;
                        simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x1002), ProcessName = "Doubao", WindowTitle = "豆包" };
                        uint seq4e = publishRemoteElinkTable(42);
                        coordinator.HandleRemoteArrival(seq4e, "ElinkClient");
                        WaitPrewarmAndPump(coordinator);
                        if (coordinatorWriteCount != 0) failures.Add("FAIL_4E_PrewarmWroteBeforeMenu");
                        coordinator.HandleContextMenuPopup();
                        if (coordinatorWriteCount != 0 || coordinator.LatchedRemotePasteIntentSeq != 0 ||
                            mockOwner.DestroyClipboardCount != 0 || NativeClipboard.GetClipboardSequenceNumber() != seq4e)
                            failures.Add("FAIL_4E_MenuOpen(writes=" + coordinatorWriteCount + ")");

                        // Native menu metadata, simulated click. No real browser, IM or physical mouse.
                        IntPtr menu = CreatePopupMenu();
                        if (menu == IntPtr.Zero) throw new InvalidOperationException("4E: CreatePopupMenu failed");
                        try
                        {
                            if (!AppendMenu(menu, 0, (UIntPtr)1, "复制(&C)\tCtrl+C") ||
                                !AppendMenu(menu, 3, (UIntPtr)2, "&Paste\tCtrl+V") ||
                                !AppendMenu(menu, 0, (UIntPtr)3, "粘贴(&P)\tCtrl+V") ||
                                !AppendMenu(menu, 0, (UIntPtr)4, "Paste as plain text"))
                                throw new InvalidOperationException("4E: AppendMenu failed");
                            if (RemotePasteInput.IsNativePasteItem(menu, 0) || RemotePasteInput.IsNativePasteItem(menu, 1) ||
                                RemotePasteInput.IsNativePasteItem(menu, 3) || RemotePasteInput.IsNativePasteItem(menu, 4) ||
                                !RemotePasteInput.IsPasteLabel("贴上") || !RemotePasteInput.IsPasteLabel("&Paste") ||
                                RemotePasteInput.IsPasteLabel("粘贴为纯文本"))
                                failures.Add("FAIL_4E_NonPasteOrDisabledItem");
                            using (var input = new RemotePasteInput(guard, coordinator))
                            {
                                bool paste = RemotePasteInput.IsNativePasteItem(menu, 2);
                                input.BeginGesture(seq4e, simFg, menu);
                                input.EndMenu(menu);
                                input.CompleteMenuClick(paste); // late mouse-up after cancel
                                input.BeginGesture(seq4e, simFg, menu);
                                input.CompleteMenuClick(RemotePasteInput.IsNativePasteItem(menu, 0));
                                input.BeginGesture(seq4e, simFg, menu);
                                simFg = passivePureTargets[0];
                                input.CompleteMenuClick(paste);
                                simFg = passivePureTargets[1];
                                input.BeginGesture(seq4e - 1, simFg, menu);
                                input.CompleteMenuClick(paste);
                                if (coordinatorWriteCount != 0 || mockOwner.DestroyClipboardCount != 0)
                                    failures.Add("FAIL_4E_CancelledOrStaleMenu");
                                coordinator.HandleContextMenuPopup();
                                input.BeginGesture(seq4e, simFg, menu);
                                input.CompleteMenuClick(paste);
                            }
                            if (coordinatorWriteCount != 1 || coordinator.ActiveCache == null || !coordinator.ActiveCache.IsCurrentlyPureImage ||
                                !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB) ||
                                !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_PNG) ||
                                NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_UNICODETEXT))
                                failures.Add("FAIL_4E_MenuPaste");
                        }
                        finally { DestroyMenu(menu); }

                        // 4F: VK_APPS and tab settlement are passive even with Ctrl held.
                        coordinator.Clear(); coordinatorWriteCount = 0;
                        simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x1005), ProcessName = "chrome", WindowTitle = "豆包 - Google Chrome" };
                        uint seq4f = publishRemoteElinkTable(43);
                        coordinator.HandleRemoteArrival(seq4f, "ElinkClient");
                        WaitPrewarmAndPump(coordinator);
                        guard.SimulateRawKeyboardForTest((IntPtr)1, 0x5D, 0x5D, ModifierKeyGuard.RI_KEY_E0, 0, 300); // VK_APPS
                        if (coordinatorWriteCount != 0 || coordinator.LatchedRemotePasteIntentSeq != 0 || ctxKeyHits != 1)
                            failures.Add("FAIL_4F_AppsKey(writes=" + coordinatorWriteCount + ")");

                        coordinator.Clear(); coordinatorWriteCount = 0;
                        uint seqTab = publishRemoteElinkTable(44);
                        coordinator.HandleRemoteArrival(seqTab, "ElinkClient");
                        WaitPrewarmAndPump(coordinator);
                        guard.SimulateRawKeyboardForTest((IntPtr)1, 0x11, 0x1D, 0, 0, 310);
                        guard.SimulateRawKeyboardForTest((IntPtr)1, 0x09, 0x0F, 0, 0, 320);
                        guard.SimulateRawKeyboardForTest((IntPtr)1, 0x09, 0x0F, ModifierKeyGuard.RI_KEY_BREAK, 0, 330);
                        simFg.WindowTitle = "Google Gemini - Google Chrome";
                        coordinator.EnsureProjectedForCurrentTarget(ProjectionTrigger.CtrlTabSettled);
                        guard.SimulateRawKeyboardForTest((IntPtr)1, 0x11, 0x1D, ModifierKeyGuard.RI_KEY_BREAK, 0, 350);
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x11, 0x1D, 0, 0, 360);
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x10, 0x2A, 0, 0, 370);
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x56, 0x2F, 0, 0, 380); // Ctrl+Shift+V
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x10, 0x2A, ModifierKeyGuard.RI_KEY_BREAK, 0, 390);
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x2D, 0x52, ModifierKeyGuard.RI_KEY_E0, 0, 400); // Ctrl+Insert
                        guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x11, 0x1D, ModifierKeyGuard.RI_KEY_BREAK, 0, 410);
                        if (coordinatorWriteCount != 0 || coordinator.LatchedRemotePasteIntentSeq != 0 ||
                            mockOwner.DestroyClipboardCount != 0 || NativeClipboard.GetClipboardSequenceNumber() != seqTab)
                            failures.Add("FAIL_4F_CtrlTab(writes=" + coordinatorWriteCount + ")");

                        // 4G: Simulate the early keyboard callback and its duplicate Raw Input timestamp.
                        using (var input = new RemotePasteInput(guard, coordinator))
                        {
                            guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x11, 0x1D, 0, 0, 420);
                            input.BeginGesture(seqTab, simFg, IntPtr.Zero);
                            input.CompleteKey(0x56, 430);
                            guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x11, 0x1D, ModifierKeyGuard.RI_KEY_BREAK, 0, 440);
                            if (!input.ConsumeObservedChord(430) || input.ConsumeObservedChord(430) ||
                                coordinatorWriteCount != 1 || mockOwner.DestroyClipboardCount != 1)
                                failures.Add("FAIL_4G_DuplicateChord");
                        }

                        details.Add(string.Format("SUB4 simulated Ctrl+V projection={0:F2}ms, Shift+Insert, menu and tab signals, viewer and Office transitions",
                            swPure.Elapsed.TotalMilliseconds));
                    }

                    // =========================================================================
                    // SUB 5: Rapid Continuous Copies (10x Consecutive Remote Copies While fg=Orca) -> 0 Echo, Latest Paste Exact!
                    // =========================================================================
                    coordinator.Clear();
                    coordinatorWriteCount = 0;
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x1001), ProcessName = "Orca", WindowTitle = "Orca" };
                    uint lastRapidSeq = 0;
                    for (int k = 1; k <= 10; k++)
                    {
                        coordinator.Clear();
                        lastRapidSeq = publishRemoteElinkTable(100 + k);
                        coordinator.HandleRemotePrefetchTabularReady(lastRapidSeq, lastRapidSeq, "ElinkVdagent");
                        if (k < 10) Application.DoEvents(); // Simulate rapid back-to-back copies before previous prewarm finishes
                    }
                    WaitPrewarmAndPump(coordinator);

                    if (coordinatorWriteCount != 0 ||
                        mockOwner.DestroyClipboardCount != 0 ||
                        NativeClipboard.GetClipboardSequenceNumber() != lastRapidSeq ||
                        Win32Native.GetClipboardOwner() != mockOwner.Handle)
                    {
                        failures.Add(string.Format("FAIL_5A_RapidCopiesEchoed(writes={0},destroy={1})",
                            coordinatorWriteCount, mockOwner.DestroyClipboardCount));
                    }

                    // Direct coordinator trigger on #10, then simulate WPS and verify the restored text.
                    coordinator.EnsureProjectedForCurrentTarget(ProjectionTrigger.PasteKeyIntent);
                    if (coordinatorWriteCount != 1 || coordinator.ActiveCache == null || !coordinator.ActiveCache.IsCurrentlyPureImage)
                        failures.Add("FAIL_5B_RapidCopy10PasteFailed");
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x2002), ProcessName = "et", WindowTitle = "WPS 表格" };
                    coordinator.HandleForegroundTargetChanged(simFg);
                    string restored10 = NativeClipboard.TryReadClipboardText(hwnd) ?? "";
                    if (restored10.IndexOf("指标110", StringComparison.Ordinal) < 0)
                        failures.Add("FAIL_5C_RapidCopy10RestoredWrongTable");
                    details.Add("SUB5 ten mock copies and restored text tag");

                    // =========================================================================
                    // SUB 6: Delayed Paste-Intent Latch, Window-Change Clear, TTL Expiry & Stale-Seq Guard
                    // =========================================================================
                    // 6A: Paste intent latched BEFORE prefetch finishes -> immediately projects when prefetch completes!
                    coordinator.Clear(); coordinatorWriteCount = 0;
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x1001), ProcessName = "Orca", WindowTitle = "Orca" };
                    uint seq6a = publishRemoteElinkTable(61);
                    coordinator.HandlePasteIntent(PasteIntentKind.PasteChord, seq6a);
                    coordinator.HandleRemotePrefetchTabularReady(seq6a, seq6a, "ElinkVdagent");
                    WaitPrewarmAndPump(coordinator);
                    if (coordinatorWriteCount != 1 || coordinator.ActiveCache == null || !coordinator.ActiveCache.IsCurrentlyPureImage)
                        failures.Add("FAIL_6A_PreLatchedPasteIntentDidNotProject");

                    // 6B: Paste intent latched in Orca, then focus switches to WPS BEFORE prefetch completes -> MUST clear latch & NOT write!
                    coordinator.Clear(); coordinatorWriteCount = 0;
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x1001), ProcessName = "Orca", WindowTitle = "Orca" };
                    uint seq6b = publishRemoteElinkTable(62);
                    coordinator.HandlePasteIntent(PasteIntentKind.PasteChord, seq6b);
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x2002), ProcessName = "et", WindowTitle = "WPS 表格" };
                    coordinator.HandleForegroundTargetChanged(simFg);
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x1001), ProcessName = "Orca", WindowTitle = "Orca" };
                    coordinator.HandleRemotePrefetchTabularReady(seq6b, seq6b, "ElinkVdagent");
                    WaitPrewarmAndPump(coordinator);
                    if (coordinatorWriteCount != 0 || mockOwner.DestroyClipboardCount != 0)
                        failures.Add("FAIL_6B_WindowSwitchDidNotClearLatch");

                    // 6C: Paste intent TTL expiry (>1500ms) -> MUST expire and stay memory-only (0 writes)!
                    coordinator.Clear(); coordinatorWriteCount = 0;
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x1001), ProcessName = "Orca", WindowTitle = "Orca" };
                    uint seq6c = publishRemoteElinkTable(63);
                    coordinator.HandlePasteIntent(PasteIntentKind.PasteChord, seq6c);
                    simClockTicks += 2000L * TimeSpan.TicksPerMillisecond; // Advance virtual clock +2000ms (>1500ms TTL)
                    coordinator.HandleRemotePrefetchTabularReady(seq6c, seq6c, "ElinkVdagent");
                    WaitPrewarmAndPump(coordinator);
                    if (coordinatorWriteCount != 0 || mockOwner.DestroyClipboardCount != 0)
                        failures.Add("FAIL_6C_ExpiredPasteIntentLatchWroteClipboard");

                    // 6D: Stale sequence arrival -> old latch MUST NOT match new sequence!
                    coordinator.Clear(); coordinatorWriteCount = 0;
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x1001), ProcessName = "Orca", WindowTitle = "Orca" };
                    uint seq6dOld = publishRemoteElinkTable(64);
                    coordinator.HandlePasteIntent(PasteIntentKind.PasteChord, seq6dOld);
                    if (coordinator.LatchedRemotePasteIntentSeq != seq6dOld) failures.Add("FAIL_6D_MissingLatch");
                    uint seq6dNew = publishRemoteElinkTable(65);
                    coordinator.HandleRemotePrefetchTabularReady(seq6dOld, seq6dNew, "ElinkVdagent");
                    if (coordinator.HasProjectableTable || coordinatorWriteCount != 0)
                        failures.Add("FAIL_6D_UnverifiedSequenceTransition");
                    coordinator.HandleRemotePrefetchTabularReady(seq6dNew, seq6dNew, "ElinkVdagent");
                    WaitPrewarmAndPump(coordinator);
                    if (coordinatorWriteCount != 0 || mockOwner.DestroyClipboardCount != 0)
                        failures.Add("FAIL_6D_StaleSeqMatchedNewCopy");
                    coordinator.Clear();
                    coordinator.HandlePasteIntent(PasteIntentKind.PasteChord, seq6dOld);
                    if (coordinator.LatchedRemotePasteIntentSeq != 0) failures.Add("FAIL_6D_StalePrefetchScope");
                    simFg.Hwnd = IntPtr.Zero;
                    coordinator.HandlePasteIntent(PasteIntentKind.PasteChord, seq6dNew);
                    if (coordinator.LatchedRemotePasteIntentSeq != 0) failures.Add("FAIL_6D_NullWindow");
                    simFg = passivePureTargets[0];

                    // 6E: Nothing short of a chord may latch while a remote prefetch is pending.
                    foreach (PasteIntentKind kind in new[] { PasteIntentKind.ModifierDown, PasteIntentKind.ContextMenuKey, PasteIntentKind.CtrlTabSwitch })
                    {
                        coordinator.Clear(); coordinatorWriteCount = 0;
                        coordinator.HandlePasteIntent(kind, seq6dNew);
                        if (coordinator.LatchedRemotePasteIntentSeq != 0) failures.Add("FAIL_6E_PrefetchLatched_" + kind);
                    }
                    coordinator.Clear();
                    coordinator.HandleContextMenuPopup();
                    if (coordinator.LatchedRemotePasteIntentSeq != 0) failures.Add("FAIL_6E_PrefetchLatched_Popup");

                    // 6F: Use a real clipboard lock on a different STA. Simulate the 30ms retry callback.
                    foreach (string scenario in new[] { "same", "otherChat", "roundTrip", "tab", "pid", "newCopy", "expired", "noIntent" })
                    {
                        coordinator.Clear(); coordinatorWriteCount = 0;
                        simFg = passivePureTargets[4];
                        uint seqBusy = publishRemoteElinkTable(66);
                        coordinator.HandleRemoteArrival(seqBusy, "ElinkClient");
                        WaitPrewarmAndPump(coordinator);
                        int retries = retryScheduleCount;
                        pendingRetry = null;
                        if (scenario != "noIntent")
                        {
                            mockOwner.Invoke(new Action(delegate
                            {
                                if (!OpenTestClipboard(mockOwner.Handle)) throw new InvalidOperationException("6F: lock failed");
                            }));
                            try { coordinator.HandlePasteIntent(PasteIntentKind.PasteChord); }
                            finally { mockOwner.Invoke(new Action(delegate { CloseClipboard(); })); }
                            if (retryScheduleCount != retries + 1 || pendingRetry == null || coordinatorWriteCount != 0)
                                failures.Add("FAIL_6F_NoBusyRetry_" + scenario);
                        }
                        if (scenario == "otherChat" || scenario == "roundTrip")
                        {
                            simFg = passivePureTargets[2];
                            coordinator.HandleForegroundTargetChanged(simFg);
                            if (scenario == "roundTrip") simFg = passivePureTargets[4];
                        }
                        if (scenario == "tab") simFg.WindowTitle = "Google Gemini - Google Chrome";
                        if (scenario == "pid") simFg.ProcessId++;
                        if (scenario == "newCopy")
                        {
                            seqBusy = publishRemoteElinkTable(67);
                            coordinator.HandleRemoteArrival(seqBusy, "ElinkClient");
                            WaitPrewarmAndPump(coordinator);
                        }
                        simClockTicks += (scenario == "expired" ? 1600L : 30L) * TimeSpan.TicksPerMillisecond;
                        if (pendingRetry != null) pendingRetry();
                        else coordinator.EnsureProjectedForCurrentTarget(ProjectionTrigger.BusyRetryPasteIntent);
                        int expected = scenario == "same" ? 1 : 0;
                        if (coordinatorWriteCount != expected || mockOwner.DestroyClipboardCount != expected ||
                            (expected == 0 && (NativeClipboard.GetClipboardSequenceNumber() != seqBusy || Win32Native.GetClipboardOwner() != mockOwner.Handle)))
                            failures.Add("FAIL_6F_Retry_" + scenario + "(writes=" + coordinatorWriteCount + ")");
                    }

                    // 6G: Simulate a focus change between classification and acquiring the write lock.
                    coordinator.Clear(); coordinatorWriteCount = 0;
                    simFg = passivePureTargets[0];
                    uint seqSwitch = publishRemoteElinkTable(68);
                    coordinator.HandleRemoteArrival(seqSwitch, "ElinkClient");
                    WaitPrewarmAndPump(coordinator);
                    beforeWrite = delegate { simFg = switchSeq[6]; };
                    try { coordinator.HandlePasteIntent(PasteIntentKind.PasteChord); }
                    finally { beforeWrite = null; }
                    if (coordinatorWriteCount != 0 || mockOwner.DestroyClipboardCount != 0 || NativeClipboard.GetClipboardSequenceNumber() != seqSwitch)
                        failures.Add("FAIL_6G_SwitchedBeforeWrite");

                    // 6H: A different image of the same size must never be replaced with an old table on Office return.
                    coordinator.Clear(); coordinatorWriteCount = 0;
                    simFg = passivePureTargets[0];
                    coordinator.HandleRemoteArrival(publishRemoteElinkTable(69), "ElinkClient");
                    WaitPrewarmAndPump(coordinator);
                    coordinator.HandlePasteIntent(PasteIntentKind.PasteChord);
                    if (coordinatorWriteCount != 1 || coordinator.ActiveCache == null) throw new InvalidOperationException("6H: setup");
                    byte[] replacement = (byte[])coordinator.ActiveCache.DibBytes.Clone();
                    replacement[replacement.Length - 1] ^= 1;
                    if (!OpenTestClipboard(hwnd)) throw new InvalidOperationException("6H: clipboard busy");
                    try { EmptyClipboard(); PutRawTestFormat(NativeClipboard.CF_DIB, replacement); }
                    finally { CloseClipboard(); }
                    uint seqReplacement = NativeClipboard.GetClipboardSequenceNumber();
                    simFg = switchSeq[6];
                    coordinator.HandleForegroundTargetChanged(simFg);
                    if (coordinatorWriteCount != 1 || NativeClipboard.GetClipboardSequenceNumber() != seqReplacement ||
                        NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_UNICODETEXT))
                        failures.Add("FAIL_6H_ReplacedSameSizeNewImage");

                    // 6I: A passive prewarm can also hit a lock. Retrying it must only populate memory.
                    coordinator.Clear(); coordinatorWriteCount = 0; pendingRetry = null;
                    simFg = passivePureTargets[1];
                    uint seqPassive = publishRemoteElinkTable(70);
                    mockOwner.Invoke(new Action(delegate
                    {
                        if (!OpenTestClipboard(mockOwner.Handle)) throw new InvalidOperationException("6I: lock failed");
                    }));
                    try
                    {
                        coordinator.HandleRemoteArrival(seqPassive, "ElinkClient");
                        WaitPrewarmAndPump(coordinator);
                    }
                    finally { mockOwner.Invoke(new Action(delegate { CloseClipboard(); })); }
                    if (pendingRetry == null) failures.Add("FAIL_6I_NoPassiveRetry");
                    else pendingRetry();
                    WaitPrewarmAndPump(coordinator);
                    coordinator.EnsureProjectedForCurrentTarget(ProjectionTrigger.RemotePasteIntentReady);
                    simFg = switchSeq[6];
                    coordinator.HandleForegroundTargetChanged(simFg);
                    if (coordinator.ActiveCache == null || coordinatorWriteCount != 0 || mockOwner.DestroyClipboardCount != 0 ||
                        NativeClipboard.GetClipboardSequenceNumber() != seqPassive || Win32Native.GetClipboardOwner() != mockOwner.Handle)
                        failures.Add("FAIL_6I_PassiveRetryOrOfficeReturn");

                    details.Add("SUB6 prefetch, simulated foreground/clock + real clipboard lock, retry and same-size replacement");

                    // =========================================================================
                    // SUB 7: Mock delayed owner, repeated format reads and local projection.
                    // =========================================================================
                    // 7A: Simulate et -> viewer -> et, no reads or writes before two consumer reads.
                    coordinator.Clear(); coordinatorWriteCount = 0;
                    byte[] wps6Payload = Encoding.UTF8.GetBytes("WPS_SPREADSHEET_NATIVE_EDITABLE_v3311");
                    mockOwner.Invoke(new Action(delegate
                    {
                        mockOwner.Payloads.Clear();
                        mockOwner.Payloads[NativeClipboard.CF_UNICODETEXT] = Encoding.Unicode.GetBytes("品名\t数量\r\n云主机\t12\r\n\0");
                        mockOwner.Payloads[cfWps6] = wps6Payload;
                        mockOwner.Payloads[NativeClipboard.CF_DIB] = dib32;
                        if (!OpenTestClipboard(mockOwner.Handle)) throw new InvalidOperationException("OpenTestClipboard failed");
                        try
                        {
                            EmptyClipboard();
                            byte[] zero = new byte[4];
                            if (NativeClipboard.CF_CAN_INCLUDE_HISTORY != 0) PutRawTestFormat(NativeClipboard.CF_CAN_INCLUDE_HISTORY, zero);
                            if (NativeClipboard.CF_CAN_UPLOAD_CLOUD != 0) PutRawTestFormat(NativeClipboard.CF_CAN_UPLOAD_CLOUD, zero);
                            foreach (uint fmt in mockOwner.Payloads.Keys) SetClipboardData(fmt, IntPtr.Zero);
                        }
                        finally { CloseClipboard(); }
                    }));
                    mockOwner.ResetCounters();
                    uint wpsSeq = NativeClipboard.GetClipboardSequenceNumber();
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x2002), ProcessName = "et", WindowTitle = "WPS 表格" };
                    coordinator.HandleLocalSheetCopied(wpsSeq, "et", "et");
                    // Even after switching to ElinkClient (viewing Cloud PC without pasting) and returning to WPS -> 0 reads, 0 writes!
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x2001), ProcessName = "ElinkClient", WindowTitle = "移动云电脑" };
                    coordinator.HandleForegroundTargetChanged(simFg);
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x2002), ProcessName = "et", WindowTitle = "WPS 表格" };
                    coordinator.HandleForegroundTargetChanged(simFg);

                    if (coordinatorWriteCount != 0 ||
                        mockOwner.DestroyClipboardCount != 0 ||
                        mockOwner.RenderCount != 0 ||
                        NativeClipboard.GetClipboardSequenceNumber() != wpsSeq ||
                        Win32Native.GetClipboardOwner() != mockOwner.Handle)
                    {
                        failures.Add(string.Format("FAIL_7A_MockOwnerChanged(writes={0},destroy={1},renders={2})",
                            coordinatorWriteCount, mockOwner.DestroyClipboardCount, mockOwner.RenderCount));
                    }

                    // Read both actual formats twice. This does not test WPS CutCopyMode or formulas.
                    int verifiedReads = 0;
                    for (int paste = 0; paste < 2; paste++)
                    {
                        if (!OpenTestClipboard(hwnd)) { failures.Add("FAIL_7A_ClipboardBusy#" + paste); continue; }
                        try
                        {
                            byte[] gotWps6 = Win32Native.TryReadClipboardHGlobalBytes(cfWps6);
                            byte[] gotText = Win32Native.TryReadClipboardHGlobalBytes(NativeClipboard.CF_UNICODETEXT);
                            if (!BytesEqual(gotWps6, wps6Payload) || gotText == null ||
                                Encoding.Unicode.GetString(gotText).TrimEnd('\0') != "品名\t数量\r\n云主机\t12\r\n")
                                failures.Add("FAIL_7A_OriginalFormatsCorrupted#" + paste);
                            else verifiedReads++;
                        }
                        finally { CloseClipboard(); }
                    }
                    if (verifiedReads != 2) failures.Add("FAIL_7A_VerifiedReads=" + verifiedReads + "/2");
                    if (mockOwner.DestroyClipboardCount != 0 || Win32Native.GetClipboardOwner() != mockOwner.Handle)
                        failures.Add("FAIL_7A_RepeatedReadLostOwner");

                    // 7B: LocalSheet non-regression: switching from Local WPS to Local Doubao still projects PURE_IMAGE cleanly!
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x1002), ProcessName = "Doubao", WindowTitle = "豆包" };
                    coordinator.HandleForegroundTargetChanged(simFg);
                    WaitPrewarmAndPump(coordinator);
                    if (coordinatorWriteCount != 1 || coordinator.ActiveCache == null || !coordinator.ActiveCache.IsCurrentlyPureImage ||
                        NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_UNICODETEXT))
                    {
                        failures.Add("FAIL_7B_LocalSheetToDoubaoRegressed(writes=" + coordinatorWriteCount + ")");
                    }
                    // And returning to Local WPS restores editable WPS6 + text!
                    simFg = new ForegroundWindowInfo { Hwnd = new IntPtr(0x2002), ProcessName = "et", WindowTitle = "WPS 表格" };
                    coordinator.HandleForegroundTargetChanged(simFg);
                    if (coordinator.ActiveCache == null || coordinator.ActiveCache.IsCurrentlyPureImage ||
                        !NativeClipboard.IsClipboardFormatAvailable(cfWps6) ||
                        !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_UNICODETEXT))
                    {
                        failures.Add("FAIL_7B_LocalSheetReturnToWpsRegressed");
                    }

                    details.Add("SUB7 simulated et owner, verified WPS6+Unicode reads=" + verifiedReads + "/2, local chat round trip");

                    // =========================================================================
                    // SUB 8: Microsecond Policy Throughput + Zero GDI Handle Leak
                    // =========================================================================
                    IntPtr curProc = Process.GetCurrentProcess().Handle;
                    GC.Collect(); GC.WaitForPendingFinalizers();
                    uint gdiBefore = Program.GetGuiResources(curProc, 0);

                    Stopwatch swPerf = Stopwatch.StartNew();
                    int sink = 0;
                    for (int i = 0; i < 30000; i++)
                    {
                        ProjectionAction act = NativeClipboard.EvaluateProjectionAction(
                            (i & 1) == 0, (i & 2) != 0, (i & 4) != 0, (i & 8) != 0, (i & 16) != 0,
                            passiveTriggers[i % passiveTriggers.Length]);
                        sink += (int)act;
                    }
                    swPerf.Stop();
                    double usPerEval = (swPerf.Elapsed.TotalMilliseconds * 1000.0) / 30000.0;
                    if (usPerEval > 1.0 || sink < 0)
                        failures.Add(string.Format("FAIL_8A_PolicyEvalTooSlow({0:F3}us)", usPerEval));

                    GC.Collect(); GC.WaitForPendingFinalizers();
                    uint gdiAfter = Program.GetGuiResources(curProc, 0);
                    int gdiDelta = (int)gdiAfter - (int)gdiBefore;
                    if (gdiDelta > 2)
                        failures.Add(string.Format("FAIL_8B_GdiLeak(before={0},after={1},delta={2})", gdiBefore, gdiAfter, gdiDelta));

                    details.Add(string.Format("SUB8 policyEval={0:F4}us gdiDelta={1} retries={2}", usPerEval, gdiDelta, retryScheduleCount));
                }
                catch (Exception ex)
                {
                    failures.Add("EXCEPTION:" + ex.ToString());
                }
                finally
                {
                    if (mockOwner != null)
                    {
                        try { mockOwner.Invoke(new Action(delegate { mockOwner.Close(); })); } catch { }
                    }
                    if (ownerThread != null)
                    {
                        try { ownerThread.Join(1500); } catch { }
                    }
                    if (fullBackup != null && !RestoreFullClipboardBackup(pumpForm.Handle, fullBackup))
                        failures.Add("FAIL_RestoreClipboardBackup");

                    exitCode = failures.Count == 0 ? 0 : 1;
                    string header = failures.Count == 0
                        ? "V3311_REMOTE_TABLE_ECHO_PASS all=8/8"
                        : ("V3311_REMOTE_TABLE_ECHO_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
                    var lines = new List<string> { header, "Real Win32 clipboard and HMENU. Mock owners, foreground, key packets, menu selection and clock. No WPS, chat app or remote connection." };
                    lines.AddRange(details);
                    if (failures.Count > 0) lines.AddRange(failures);
                    try { File.WriteAllLines(reportPath, lines.ToArray(), Encoding.UTF8); } catch { }
                    Console.WriteLine(header);
                    pumpForm.Close();
                }
            };

            Application.Run(pumpForm);
            return exitCode;
        }
    }
}
#endif
