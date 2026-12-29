#if SNAPDECK_RESIDENT_ISOLATION
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace TableClipImg
{
    using W = Win32Native;
    using R = ResidentIsolationTests;

    // No tray or clipboard listener. Drive the real OnClipboardChanged -> OnDebounceTick
    // -> render -> HGLOBAL write path with a virtual clock and an in-memory clipboard.
    internal static class ResidentTableTests
    {
        internal static readonly IntPtr Handle = (IntPtr)321;
        internal static string Owner = "chrome";
        static int now, renders, notices, records;
        static readonly ManualResetEventSlim allowRender = new ManualResetEventSlim(true);
        static string record, notice;
        static readonly SortedList<int, TaskCompletionSource<bool>> waits = new SortedList<int, TaskCompletionSource<bool>>();
        internal static Task Delay(int ms)
        {
            var t = new TaskCompletionSource<bool>();
            waits.Add(now + ms, t);
            return t.Task;
        }
        internal static RenderResult Render(string html, AppSettings cfg, bool manual)
        {
            if (!allowRender.Wait(3000)) throw new TimeoutException("render gate");
            Interlocked.Increment(ref renders);
            return FastGdiTableRenderer.RenderTableHtml(html, cfg, manual);
        }
        internal static void Balloon(int ms, string title, string message, ToolTipIcon icon)
        {
            notices++;
            notice = title + " " + message;
        }
        internal static void Log(string msg) { records++; record = msg; }
        static void Assert(bool ok, string why) { if (!ok) throw new Exception(why); }

        internal static void Run(Action<string, Action> test)
        {
            foreach (string scenario in new[] { "188ms", "188ms-muted", "tsv", "html", "other-text", "other-table",
                "existing-image", "remote", "manual", "pause", "pause-resume", "disable-enable",
                "dispose", "late-change", "change-at-write", "duplicate", "two-html" })
                test("T01 table " + scenario, delegate { Scenario(scenario); });
        }

        static void Scenario(string scenario)
        {
            var old = SynchronizationContext.Current;
            var pump = new R.QueueContext();
            string previous = ResidentFakes.Foreground;
            uint previousSeq = W.Seq;
            W.Reset();
            now = renders = notices = records = 0;
            record = notice = "";
            waits.Clear();
            ResidentFakes.Foreground = Owner = "chrome";
            var tray = (TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
            var cfg = new AppSettings { Enabled = true, AutoMode = true, TableAutoImageEnabled = true,
                PptBridgeEnabled = false, BrowserOnly = true, UseWebView2Engine = false,
                ChatPureImageLock = false, ShowNotification = scenario != "188ms-muted" && scenario != "manual" };
            using (var timer = new Timer())
            using (var imageTimer = new Timer())
            try
            {
                SynchronizationContext.SetSynchronizationContext(pump);
                R.Put(tray, "_settings", cfg);
                R.Put(tray, "_debounceTimer", timer);
                R.Put(tray, "_remoteImagePrefetchDebounceTimer", imageTimer);
                R.Put(tray, "_projection", new TableProjectionCoordinator(() => Handle, () => cfg, () => false, () => false,
                    ResidentFakes.WindowInfo, null, null, null, null, null, null, null));
                R.Put(tray, "_hostFileCoordinator", new LocalHostRemoteFileCoordinator(() => true, () => false, () => false,
                    () => W.Seq, () => false, () => "chrome", ms => {}, () => {}, () => {}, (seq, fg) => 0));

                Action<int> advance = delegate(int time) {
                    Assert(time >= now, "clock moved backwards");
                    now = time;
                    while (waits.Count > 0 && waits.Keys[0] <= now)
                    {
                        var wait = waits.Values[0];
                        waits.RemoveAt(0);
                        wait.SetResult(true);
                    }
                };
                Action tick = delegate {
                    Assert(timer.Enabled, "debounce not scheduled");
                    advance(now + timer.Interval);
                    R.Call(tray, "OnDebounceTick", timer, EventArgs.Empty);
                };
                Action drain = delegate {
                    while ((bool)R.Field(tray, "_isProcessing")) pump.RunNext();
                    while (pump.TryNext(0)) {}
                };

                var originals = new Dictionary<uint, byte[]>();
                int seeds = 0;
                Action<string, string> publish = delegate(string kind, string label) {
                    var text = new StringBuilder();
                    var html = new StringBuilder("<html><body><table>");
                    for (int row = 0; row < 9; ++row)
                    {
                        text.Append(label + row + "\t" + (row + 1) + "\r\n");
                        html.Append("<tr><td style='background-color:#09b76d;font-weight:bold'>" +
                            label + row + "</td><td>" + (row + 1) + "</td></tr>");
                    }
                    html.Append("</table></body></html>");
                    originals.Clear();
                    originals.Add(NativeClipboard.CF_UNICODETEXT, Encoding.Unicode.GetBytes((kind == "other" ? "plain" : text.ToString()) + "\0"));
                    for (int i = 0; i < 3; i++) originals.Add(W.RegisterClipboardFormat("Private" + i), new byte[] { 7, 8, 9, (byte)i });
                    if (kind == "html") originals.Add(NativeClipboard.CF_HTML, Encoding.UTF8.GetBytes(html.ToString() + "\0"));
                    if (kind == "image") originals.Add(NativeClipboard.CF_DIB, new byte[44]);
                    W.OpenClipboard((IntPtr)123);
                    W.EmptyClipboard();
                    seeds++;
                    foreach (var item in originals) Assert(W.SetBytesToClipboard(item.Key, item.Value), "seed");
                    W.CloseClipboard();
                    R.Call(tray, "OnClipboardChanged");
                };

                bool direct = scenario == "html" || scenario == "two-html";
                publish(direct ? "html" : "tsv", "A");
                tick();
                Assert(now == 45, "original GDI debounce");
                if (direct)
                {
                    Assert(waits.Count == 0, "HTML unnecessarily delayed");
                    drain();
                    if (scenario == "two-html") { advance(75); publish("html","B"); tick(); drain(); }
                }
                else
                {
                    if (waits.Count == 0)
                    {
                        // Run both updates even on the unpatched baseline to expose both writes.
                        drain();
                        if (scenario.StartsWith("188ms"))
                        {
                            advance(188); publish("html", "A"); tick(); drain();
                            throw new Exception(string.Format("TSV then HTML: renders={0} writes={1} logs={2} balloons={3}",
                                renders, W.EmptyCalls-seeds, records, notices));
                        }
                    }
                    Assert(waits.Count == 1 && waits.Keys[0] == 295, "TSV grace missing, premature writes=" + (W.EmptyCalls-seeds));
                    advance(188);
                    Assert(W.EmptyCalls == seeds && renders == 0 && records == 0 && notices == 0, "provisional output");
                    switch (scenario)
                    {
                        case "188ms": case "188ms-muted":
                            allowRender.Reset();
                            publish("html", "A"); tick();
                            Assert(now == 233 && waits.Count == 1 && (bool)R.Field(tray, "_isProcessing"), "rich input blocked");
                            // Expire the old wait while the HTML completion is still queued.
                            advance(295);
                            Assert((bool)R.Field(tray, "_isProcessing"), "stale wait released rich render");
                            allowRender.Set();
                            break;
                        case "other-table":
                            publish("tsv", "B"); tick(); advance(295);
                            Assert(renders == 0 && waits.Count == 1, "stale wait consumed new table");
                            break;
                        case "other-text": publish("other", "B"); tick(); break;
                        case "existing-image": publish("image", "B"); Assert(!timer.Enabled, "image scheduled"); break;
                        case "remote": Owner = "ElinkClient"; publish("html", "B"); tick(); break;
                        case "manual": R.Call(tray, "OnManualHotkey"); drain(); Assert(records == 1, "manual waited"); break;
                        case "pause": cfg.Enabled = false; break;
                        case "pause-resume": case "disable-enable":
                            if (scenario == "pause-resume") cfg.Enabled = false;
                            else cfg.TableAutoImageEnabled = cfg.AutoMode = false;
                            R.Call(tray, "ApplyTableSettings");
                            cfg.Enabled = cfg.TableAutoImageEnabled = cfg.AutoMode = true;
                            R.Call(tray, "ApplyTableSettings");
                            break;
                        case "change-at-write": W.AtOpen = delegate { ++W.Seq; }; break;
                        case "dispose": tray.Dispose(); break;
                        case "late-change": ++W.Seq; break; // notification not yet received
                        case "duplicate": R.Call(tray, "OnClipboardChanged"); tick(); break;
                    }
                    advance(600);
                    drain();
                }
                bool skipped = new[] { "other-text", "existing-image", "remote", "pause", "pause-resume",
                    "disable-enable", "dispose", "late-change", "change-at-write" }.Contains(scenario);
                int expected = skipped ? 0 : scenario == "two-html" ? 2 : 1;
                if (!skipped)
                {
                    // Own echo plus a stale timer must not process the result again.
                    R.Call(tray, "OnClipboardChanged");
                    Assert(!timer.Enabled, "echo armed debounce");
                    R.Call(tray, "OnDebounceTick", timer, EventArgs.Empty);
                    drain();
                }
                Assert(renders == (scenario == "change-at-write" ? 1 : expected) && W.EmptyCalls - seeds == expected && records == expected &&
                    (int)R.Field(tray, "_successCount") == expected, string.Format("render/write/log/count={0}/{1}/{2}/{3}",
                    renders, W.EmptyCalls - seeds, records, R.Field(tray, "_successCount")));
                Assert(notices == (scenario == "188ms-muted" ? 0 : expected), "balloon count " + notices);
                if (notices > 0) Assert(notice.Contains("SnapDeck 表格补图完成") && notice.Contains("9行×2列"), notice);
                foreach (var item in originals)
                    Assert(item.Value.SequenceEqual(W.TryReadClipboardHGlobalBytes(item.Key)), "lost format " + item.Key);
                if (skipped) return;
                bool rich = direct || scenario.StartsWith("188ms");
                Assert(record.Contains(rich ? "/HTML/FULL+IMG] 9x2" : "/TSV/FULL+IMG] 9x2"), record);
                Assert(record.Contains(rich ? "fmts=5" : "fmts=4"), record);
                Assert(W.IsClipboardFormatAvailable(NativeClipboard.CF_PNG), "missing PNG");
                using (var bmp = NativeClipboard.DecodeDibToBitmap(W.TryReadClipboardHGlobalBytes(NativeClipboard.CF_DIB)))
                {
                    int green = 0;
                    for (int y = 0; y < bmp.Height; y += 3)
                        for (int x = 0; x < bmp.Width; x += 3)
                            if ((bmp.GetPixel(x, y).ToArgb() & 0xffffff) == 0x09b76d) green++;
                    Assert(rich ? green > 100 : green == 0, "style pixels " + green);
                    if (scenario.StartsWith("188ms")) Console.WriteLine("  " + record + " green=" + green +
                        " renders=" + renders + " writes=" + (W.EmptyCalls-seeds) + " logs=" + records + " balloons=" + notices);
                }
            }
            finally
            {
                allowRender.Set();
                SynchronizationContext.SetSynchronizationContext(old);
                ResidentFakes.Foreground = previous;
                Owner = "chrome";
                W.Reset();
                W.Seq = previousSeq;
            }
        }
    }
}
#endif
