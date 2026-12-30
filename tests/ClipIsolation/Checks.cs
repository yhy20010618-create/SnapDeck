using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TableClipImg
{
    using N = NativeClipboard;
    using W = Win32Native;
    using P = PptClipboardBridge;
    using F = RemoteFilePasteBridge;
    internal static partial class Checks
    {
        const string Slide = "PowerPoint 14.0 Slides Package", Shape = "Art::GVML ClipFormat", Theme = "PowerPoint 12.0 Internal Theme";
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Static;
        static int failed;
        static readonly IntPtr Window = new IntPtr(71);
        static readonly byte[] Original = { 3, 5, 8, 13, 0, 0, 0, 0 };
        static readonly byte[] Text = Encoding.Unicode.GetBytes("A\tB\r\n1\t2\0");
        static readonly uint Sheet = W.RegisterClipboardFormat("WPS Spreadsheets 6.0 Format");
        static readonly AppSettings Settings = new AppSettings();
        static ForegroundWindowInfo fg;
        static long ticks;
        static Action retry;
        static RenderResult image;
        static string root;
        static void Test(string name, Action run)
        {
            W.Reset(); F.ResetEchoTrackingForTest();
            try { run(); Console.WriteLine("PASS " + name); }
            catch (Exception e)
            {
                failed++;
                Console.WriteLine("FAIL " + name + " -> " + e.GetBaseException().Message);
            }
            finally { W.Reset(); }
        }
        static void Check(bool ok, string failure)
        {
            if (!ok) throw new InvalidOperationException(failure);
        }
        static ForegroundWindowInfo Target(string name)
        {
            return new ForegroundWindowInfo { ProcessName = name, ProcessId = 7, Hwnd = new IntPtr(91), WindowTitle = name };
        }
        static void Put(uint id, byte[] bytes) { Check(W.SetBytesToClipboard(id, bytes), "setup write failed"); }
        static bool Has(uint id, byte[] expected)
        {
            byte[] b = W.TryReadClipboardHGlobalBytes(id);
            return b != null && b.Take(expected.Length).SequenceEqual(expected);
        }
        static TableProjectionCoordinator Coordinator(bool remote)
        {
            ticks = TimeSpan.TicksPerDay; fg = Target("Weixin"); retry = null;
            var c = new TableProjectionCoordinator(() => Window, () => Settings, () => false, () => false,
                () => fg, null, null, null, a => retry = a, null, null, null, () => ticks);
            var snap = new ClipboardSnapshot { SequenceNumber = W.Seq };
            snap.Entries.Add(new ClipboardEntry { Format = Sheet, Data = Original });
            snap.Entries.Add(new ClipboardEntry { Format = N.CF_UNICODETEXT, Data = Text });
            c.SetMaterializedLocalTable(new ActiveTableCache { OwnedSequence = W.Seq, OriginalSnapshot = snap,
                DibBytes = image.DibBytes, PngBytes = image.PngBytes, IsAdoptedRemote = remote, IsLocalSheet = !remote });
            return c;
        }
        static void ConditionalWrites()
        {
            Test("silent OCR cannot overwrite a copy made during lock acquisition", delegate {
                var write = typeof(N).GetMethod("WritePlainTextClipboard", new Type[]{
                    typeof(IntPtr), typeof(string), typeof(uint).MakeByRefType(), typeof(uint) });
                Check(write != null, "missing conditional text write");
                Put(N.CF_UNICODETEXT,Original);
                W.AtOpen = () => Put(N.CF_UNICODETEXT,Text);
                object[] args = { Window, "OCR", 0u, W.Seq };
                Check(!(bool)write.Invoke(null,args) && (uint)args[2]==0 && W.EmptyCalls==0 &&
                    Has(N.CF_UNICODETEXT,Text), "overwrote a later copy");
                args[3] = W.Seq;
                Check((bool)write.Invoke(null,args) && (uint)args[2]==W.Seq &&
                    Has(N.CF_UNICODETEXT,Encoding.Unicode.GetBytes("OCR\0")), "text retry failed");
            });
            Test("plain text allocation failure leaves original intact",delegate {
                Put(N.CF_UNICODETEXT,Text); W.FailAlloc=1; uint seq;
                Check(!N.WritePlainTextClipboard(Window,"OCR",out seq) && W.EmptyCalls==0 && Has(N.CF_UNICODETEXT,Text), "source lost");
            });
            Test("standalone DIB and PNG failures are reported, retry is readable", delegate {
                using (var bmp = new System.Drawing.Bitmap(64,32))
                {
                    uint seq;
                    Put(N.CF_UNICODETEXT,Text); W.FailAlloc=2;
                    Check(!N.WriteStandaloneImageClipboard(Window,bmp,out seq) && W.EmptyCalls==0 && Has(N.CF_UNICODETEXT,Text), "partial allocation cleared the source");
                    W.FailSet=1;
                    Check(!N.WriteStandaloneImageClipboard(Window,bmp,out seq) && seq==0 && !W.IsClipboardFormatAvailable(N.CF_PNG), "failed primary write reported success");
                    W.FailSet=2;
                    Check(!N.WriteStandaloneImageClipboard(Window,bmp,out seq) && seq==0, "failed DIB write reported success");
                    Check(N.WriteStandaloneImageClipboard(Window,bmp,out seq) && seq==W.Seq && W.IsClipboardFormatAvailable(N.CF_DIB) &&
                        W.IsClipboardFormatAvailable(N.CF_PNG) && !W.IsClipboardFormatAvailable(N.CF_EXCLUDE_MONITOR),"failed retry");
                }
            });
#if !COMPARE
            Test("SnapDeck PNG and DIB are exact at odd width and high DPI", delegate {
                Check(N.IsTransientOverlayOrSelfProcess("SnapDeck.exe") && N.IsTransientOverlayOrSelfProcess("TableClipImg.exe"), "self process");
                foreach (var fmt in new[] { System.Drawing.Imaging.PixelFormat.Format24bppRgb, System.Drawing.Imaging.PixelFormat.Format32bppPArgb })
                using (var bmp = new System.Drawing.Bitmap(907,608,fmt))
                {
                    bmp.SetResolution(192,192);
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        g.Clear(System.Drawing.Color.FromArgb(250,250,249));
                        for (int x=1;x<907;x+=4) g.DrawLine(System.Drawing.Pens.Black,x,12,x,580);
                        g.DrawLine(System.Drawing.Pens.Magenta,0,607,906,0);
                    }
                    byte[] expected = N.ConvertBitmap24ToDib(bmp);
                    uint seq;
                    Check(N.WriteStandaloneImageClipboard(Window,bmp,out seq) && W.EnumClipboardFormats(0)==N.CF_PNG, "PNG priority");
                    Check(!W.IsClipboardFormatAvailable(N.CF_RTF) && Has(N.CF_DIB,expected), "local DIB changed");
                    byte[] png = W.TryReadClipboardHGlobalBytes(N.CF_PNG);
                    Check(N.ConvertPngToWhiteBgDib24(png).SequenceEqual(expected), "PNG changed pixels");
                }
            });
            Test("Cloud screenshot survives lost PNG and damaged DIB without altering later copies", delegate {
                using(var bmp=new System.Drawing.Bitmap(907,608,System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (var g=System.Drawing.Graphics.FromImage(bmp))
                    {
                        g.Clear(System.Drawing.Color.White);
                        g.DrawLine(System.Drawing.Pens.Blue,0,0,906,607);
                    }
                    uint seq;
                    Check(N.WriteStandaloneImageClipboard(Window,bmp,out seq,true), "source write");
                    byte[] rtf=W.TryReadClipboardHGlobalBytes(N.CF_RTF), png=ScreenshotTransfer.ReadOriginal(rtf);
                    byte[] dib=N.ConvertBitmap24ToDib(bmp), noisy=(byte[])dib.Clone();
                    Check(png!=null && Has(N.CF_PNG,png), "embedded bytes differ");
                    for(int y=0;y<608;y++)noisy[40+(607-y)*2724+3*(299+y)+1]=0;
                    W.Reset(); Put(N.CF_DIB,noisy); Put(N.CF_RTF,rtf); W.Owner=new IntPtr(512);
                    var entries=N.ReadRemoteScreenshot(W.Seq,W.Owner);
                    Check(entries!=null && Has(N.CF_DIB,noisy), "read changed clipboard");
                    uint before=W.Seq;
                    Check(N.RestoreRemoteScreenshot(Window,before,W.Owner,entries,out seq) && Has(N.CF_DIB,dib) && Has(N.CF_PNG,png), "lossless restore");
                    Check(!N.CanReadRemoteScreenshot(), "self replay");
                    W.Reset(); Put(N.CF_DIB,noisy); Put(N.CF_RTF,rtf); W.Owner=new IntPtr(512);
                    before=W.Seq;
                    W.AtOpen=delegate { W.Seq++; };
                    Check(!N.RestoreRemoteScreenshot(Window,before,W.Owner,entries,out seq) && W.EmptyCalls==0, "overwrote new sequence");
                    Check(!N.RestoreRemoteScreenshot(Window,W.Seq,new IntPtr(513),entries,out seq) && W.EmptyCalls==0, "changed owner");
                    Put(N.CF_EXCLUDE_MONITOR,new byte[4]);
                    Check(N.ReadRemoteScreenshot(W.Seq,W.Owner)==null && !N.RestoreRemoteScreenshot(Window,W.Seq,W.Owner,entries,out seq)
                        && W.EmptyCalls==0, "removed clipboard exclusion marker");
                    Put(N.CF_UNICODETEXT,Text);
                    Check(!N.CanReadRemoteScreenshot() && !N.RestoreRemoteScreenshot(Window,W.Seq,W.Owner,entries,out seq) &&
                        W.EmptyCalls==0 && Has(N.CF_UNICODETEXT,Text), "mixed content");
                    rtf[rtf.Length/2]=rtf[rtf.Length/2]==(byte)'0' ? (byte)'1' : (byte)'0';
                    Check(ScreenshotTransfer.ReadOriginal(rtf)==null && ScreenshotTransfer.ReadOriginal(new byte[40])==null &&
                        ScreenshotTransfer.PictureRtf(new byte[ScreenshotTransfer.MaxPng+1])==null, "corrupt or oversized");
                }
            });
#endif
            Test("file write revalidates sequence after target check",delegate {
                uint seq; int calls=0;
                Put(P.CF_FILEDESCRIPTORW,Original);
                Check(!F.WriteDropFilesToClipboard(Window,new[]{"C:\\synthetic.txt"},W.Seq,out seq,
                    delegate { if (++calls==2) Put(N.CF_UNICODETEXT,Text); return true; }) &&
                    W.EmptyCalls==0 && Has(N.CF_UNICODETEXT,Text), "target check lost newer data");
            });
            Test("PPT busy preserves slide and next pack succeeds",delegate {
                uint fmt = W.RegisterClipboardFormat(Slide);
                Put(fmt,Original); W.Busy=true;
                var busy = P.TryPackLocalPptClipboard(Window,false);
                Check(!busy.Handled && busy.TransientBusy && W.EmptyCalls==0 && Has(fmt,Original),"busy destroyed slide");
                W.Busy=false;
                var retryPack = P.TryPackLocalPptClipboard(Window,false);
                Check(retryPack.Handled && File.Exists(retryPack.BridgeFilePath) && Has(fmt,Original),"PPT retry failed");
            });
            Test("already completed file delivery lost to cancellation still cleans up",delegate {
                string dir=Directory.CreateDirectory(Path.Combine(root,"finished")).FullName;
                var finished=Task.FromResult(new RemoteVirtualFileDispatchResult { Kind=RemoteVirtualFileKind.MaterializedFiles,
                    FileResult=new RemoteFileMaterializeResult { Handled=true,BatchDir=dir } });
                var monitor=(Task<RemoteVirtualFileDispatchResult>)typeof(F).GetMethod("MonitorDispatchWithAdaptiveTimeoutAsync",Private)
                    .Invoke(null,new object[]{finished,(Func<long>)(()=>DateTime.UtcNow.Ticks),(Func<bool>)(()=>true),
                        (Action)(()=>{}),(Func<bool>)(()=>true),null,5000,0});
                Check(monitor.GetAwaiter().GetResult().Kind==RemoteVirtualFileKind.Cancelled && !Directory.Exists(dir),"late result exposed");
            });
        }
        static void Tables()
        {
#if !COMPARE
            Test("RTF strike follows TSV cells only with matching visible text",delegate {
                var snap = new ClipboardSnapshot();
                string rtf = @"{\rtf1\ansi\trowd\cellx100\cellx200\cellx300\intbl {\strike Old99} New66\cell \strike \u26087?\strike0 \cell <1>\cell\row}";
                snap.Entries.Add(new ClipboardEntry { Format=N.CF_RTF, Data=Encoding.ASCII.GetBytes(rtf) });
                const string good="Old99 New66\t旧\t<1>", other="Old88 New66\t旧\t<1>";
                var h=N.TryBuildHtmlFromTsv(good,false,snap);
                Check(h.Contains("<td><s>Old99</s> New66</td><td><s>旧</s></td><td>&lt;1&gt;</td>"),"wrong strike range");
                Check(N.TryBuildHtmlFromTsv(other,false,snap)==N.TryBuildHtmlFromTsv(other,false),"styles leaked to different TSV");
                snap.Entries[0].Data=Encoding.ASCII.GetBytes(rtf.TrimEnd('}'));
                Check(N.TryBuildHtmlFromTsv(good,false,snap)==N.TryBuildHtmlFromTsv(good,false),"incomplete group accepted");
            });
#endif
            Test("ancestor CSS strike does not bleed across cells",delegate {
                string row="<table><tr><td class='old'><span>99</span>66</td><td><span>99</span></td></tr></table>";
                var css=FastGdiTableRenderer.RenderTableHtml("<style>.old span{text-decoration:line-through}</style>"+row,Settings,false);
                var exact=FastGdiTableRenderer.RenderTableHtml(row.Replace("<span>99</span>66","<s>99</s>66"),Settings,false);
                var plain=FastGdiTableRenderer.RenderTableHtml(row,Settings,false);
                Check(css.DibBytes.SequenceEqual(exact.DibBytes) && !css.DibBytes.SequenceEqual(plain.DibBytes),"descendant rule escaped or vanished");
            });
            Test("local table returns exact WPS and Unicode twice", delegate {
                var c = Coordinator(false);
                for (int i=0; i<2; i++)
                {
                    c.HandleForegroundTargetChanged(fg = Target("Weixin"));
                    Check(c.ActiveCache.IsCurrentlyPureImage && !W.IsClipboardFormatAvailable(Sheet), "no pure image");
                    c.HandleForegroundTargetChanged(fg = Target("et"));
                    Check(Has(Sheet, Original) && Has(N.CF_UNICODETEXT, Text), "lost editable format");
                }
            });
            Test("failed restore keeps owned original for next office switch",delegate {
                var c = Coordinator(false);
                c.HandleForegroundTargetChanged(fg);
                W.FailAlloc=1;
                c.HandleForegroundTargetChanged(fg=Target("EXCEL"));
                Check(c.ActiveCache!=null && c.ActiveCache.IsCurrentlyPureImage,"lost recoverable original");
                c.HandleForegroundTargetChanged(fg=Target("et"));
                Check(Has(Sheet,Original) && Has(N.CF_UNICODETEXT,Text),"no recovery");
            });
            Test("local copy A -> same-size external image B -> office", delegate {
                var c = Coordinator(false);
                c.HandleForegroundTargetChanged(fg);
                byte[] other = (byte[])image.DibBytes.Clone();
                other[45] ^= 0xff;
                W.Reset(); Put(N.CF_DIB, other);
                c.HandleForegroundTargetChanged(fg = Target("EXCEL"));
                Check(W.EmptyCalls == 0 && Has(N.CF_DIB, other) && c.ActiveCache == null, "A replaced B, clears=" + W.EmptyCalls);
            });
            Test("local foreground changes while opening", delegate {
                var c = Coordinator(false);
                W.AtOpen = () => fg = Target("EXCEL");
                c.HandleForegroundTargetChanged(fg);
                Check(W.EmptyCalls == 0, "pure image written in office");
            });
            Test("local external copy immediately after close", delegate {
                var c = Coordinator(false);
                W.AtClose = () => { W.Reset(); Put(N.CF_UNICODETEXT, Text); };
                c.HandleForegroundTargetChanged(fg);
                c.HandleForegroundTargetChanged(fg = Target("EXCEL"));
                Check(W.EmptyCalls == 0 && c.ActiveCache == null, "claimed new text as own");
            });
            Test("remote passive, paste, remote viewer, office", delegate {
                var c = Coordinator(true);
                c.HandleForegroundTargetChanged(fg);
                c.HandlePasteIntent(PasteIntentKind.ModifierDown);
                c.HandleContextMenuPopup();
                Check(W.EmptyCalls == 0, "passive remote write");
                c.HandlePasteIntent(PasteIntentKind.PasteChord);
                c.HandleForegroundTargetChanged(fg = Target("CloudDeck.exe"));
                Check(W.EmptyCalls == 1 && c.ActiveCache.IsCurrentlyPureImage, "remote bounce");
                c.HandleForegroundTargetChanged(fg = Target("et"));
                Check(W.EmptyCalls == 2 && Has(Sheet,Original) && Has(N.CF_UNICODETEXT, Text), "missing full restore");
            });
            Test("deferred remote paste expires, page change and new copy cancel", delegate {
                for (int mode=0; mode<4; mode++)
                {
                    W.Reset(); var c = Coordinator(true);
                    W.Busy = true; c.HandlePasteIntent(PasteIntentKind.PasteChord); W.Busy = false;
                    Check(retry != null, "retry not armed");
                    if (mode == 1) ticks += 1501 * TimeSpan.TicksPerMillisecond;
                    if (mode == 2) fg.WindowTitle = "other";
                    if (mode == 3) Put(N.CF_UNICODETEXT, Original);
                    retry();
                    Check(W.EmptyCalls == (mode == 0 ? 1 : 0), "bad delayed write mode=" + mode);
                }
            });
            Test("prefetch host bypass, guest delayed read, competing copy after close", delegate {
                Put(N.CF_DIB,image.DibBytes); Put(N.CF_UNICODETEXT,Text);
                F.SetCloudPcGuestOverrideForTest(false);
                Check(F.PrefetchRemoteDibInPlace(W.Seq,null,null,true).Skipped && W.OpenCalls==0, "host opened");
                F.SetCloudPcGuestOverrideForTest(true);
                uint seq=W.Seq;
                W.AtRead=()=>W.Seq++; W.AtClose=()=>Put(N.CF_UNICODETEXT,Original);
                var read=F.PrefetchRemoteDibInPlace(seq,null,null,true);
                Check(read.Prefetched && read.LooksLikeTabular && read.SequenceAfterRenderLocked==seq+1 &&
                    read.SequenceAfter==seq+2 && W.EmptyCalls==0, "wrong prefetch ownership");
                var c=Coordinator(true); c.Clear();
                c.HandleRemotePrefetchTabularReady(seq,read.SequenceAfter,"ElinkVdagent",read.SequenceAfterRenderLocked);
                Check(!c.HasProjectableTable && Has(N.CF_UNICODETEXT,Original),"post-close race");
                F.SetCloudPcGuestOverrideForTest(false);
            });
            Test("delayed STA completion cannot revive a cancelled table",delegate {
                Put(N.CF_DIB,image.DibBytes); Put(N.CF_UNICODETEXT,Text);
                Action callback=null;
                using (var posted=new ManualResetEvent(false))
                {
                    var c = new TableProjectionCoordinator(()=>Window,()=>Settings,()=>false,()=>false,()=>Target("Weixin"),
                        a=>{callback=a;posted.Set();},null,null,null,null,null,null);
                    c.HandleRemoteArrival(W.Seq,"CloudDeck.exe");
                    Check(posted.WaitOne(4000) && c.PrewarmTask.Result!=null,"STA prewarm did not complete");
                    c.Clear(); Put(N.CF_UNICODETEXT, Original); callback();
                    Check(!c.HasProjectableTable && W.EmptyCalls==0 && Has(N.CF_UNICODETEXT,Original),"revived stale data");
                }
            });
            Test("old prefetch callback ignored across 100 rapid copies", delegate {
                var c = Coordinator(true); c.Clear(); uint old = W.Seq;
                for (int i=0; i<100; i++) { Put(N.CF_UNICODETEXT, Text); c.HandleRemotePrefetchTabularReady(old, W.Seq, "CloudDeck", old); }
                Check(!c.HasProjectableTable && W.EmptyCalls == 0, "adopted stale data");
            });
            Test("mixed virtual file, text, image cannot become a table", delegate {
                Put(P.CF_FILEDESCRIPTORW, Original); Put(P.CF_FILECONTENTS, Original); Put(N.CF_UNICODETEXT,Text);
                Put(N.CF_HTML,Original); Put(Sheet,Original);
                string reason;
                bool taken = N.HasRemoteTextTableCandidate() || N.IsLocalSpreadsheetCopy("et","et") || !N.ShouldSkipBeforeOpen(false, out reason);
                Put(N.CF_DIB,image.DibBytes);
                ClipboardSnapshot snap; byte[] d,p;
                bool adopted = N.TryAdoptOrRenderRemoteTableClipboard(Window,W.Seq,Settings,out snap,out d,out p,out reason);
                Check(!taken && !adopted && !N.HasRemoteTabularDualFormatCandidate() && W.Reads == 0, "virtual file misclassified or consumed");
            });
            Test("table lock wait cannot authorize new content",delegate {
                Put(N.CF_UNICODETEXT,Text); W.AtOpen = () => Put(N.CF_UNICODETEXT,Original);
                Check(N.CaptureSnapshot(Window,false)==null && W.Reads==0, "took snapshot of the next copy");
            });
            Test("table projection validates sequence inside lock",delegate {
                W.AtOpen=()=>Put(N.CF_UNICODETEXT,Text);
                uint seq;
                Check(N.TryWriteProjectedClipboard(Window,null,image.DibBytes,image.PngBytes,false,true,W.Seq,out seq)==ClipboardWriteStatus.SequenceMismatch &&
                    Has(N.CF_UNICODETEXT,Text) && W.EmptyCalls==0,"overwrote a later copy");
            });
            Test("table allocation failure preserves clipboard, next write succeeds",delegate {
                Put(N.CF_UNICODETEXT,Text); W.FailAlloc=2; uint seq;
                var written=N.TryWriteProjectedClipboard(Window,null,image.DibBytes,image.PngBytes,false,true,W.Seq,out seq);
                Check(written!=ClipboardWriteStatus.Success && W.EmptyCalls==0 && Has(N.CF_UNICODETEXT,Text),"partial replaced original");
                Check(N.TryWriteProjectedClipboard(Window,null,image.DibBytes,image.PngBytes,false,true,W.Seq,out seq)==ClipboardWriteStatus.Success,"recovery");
            });
            Test("table OS write failure is not reported successful",delegate {
                W.FailSet=1; uint seq;
                Check(N.TryWriteProjectedClipboard(Window,null,image.DibBytes,image.PngBytes,false,true,W.Seq,out seq)==ClipboardWriteStatus.Failed,"silent failure");
            });
            Test("mixed HDROP text image bypass", delegate {
                Put(N.CF_HDROP,Original); Put(N.CF_UNICODETEXT,Text); Put(N.CF_DIB,image.DibBytes);
                string why;
                Check(!N.HasRemoteTabularDualFormatCandidate() && N.ShouldSkipBeforeOpen(false,out why) && !N.IsLocalSpreadsheetCopy("et","et") && W.OpenCalls == 0, "file consumed");
            });
            Test("unreadable WPS original cancels local projection", delegate {
                Put(Sheet,Original); Put(N.CF_UNICODETEXT,Text); Put(N.CF_PNG,image.PngBytes); W.ReadFailure = Sheet;
                string why; ClipboardSnapshot snap; byte[] d,p; int r,c;
                Check(!N.TryCaptureLocalSheetWhitelist(Window,W.Seq,Settings,out snap,out d,out p,out r,out c,out why), "would drop WPS native data");
                W.ReadFailure = 0;
                Check(N.TryCaptureLocalSheetWhitelist(Window,W.Seq,Settings,out snap,out d,out p,out r,out c,out why) && snap.Entries.Any(e=>e.Format==Sheet),why);
            });
            Test("invalid remote DIB rejected then valid copy adopted", delegate {
                Put(N.CF_DIB,new byte[48]); Put(N.CF_UNICODETEXT,Text);
                string why; ClipboardSnapshot snap; byte[] d,p;
                Check(!N.TryAdoptOrRenderRemoteTableClipboard(Window,W.Seq,Settings,out snap,out d,out p,out why), "returned malformed DIB");
                Put(N.CF_DIB,image.DibBytes);
                Check(N.TryAdoptOrRenderRemoteTableClipboard(Window,W.Seq,Settings,out snap,out d,out p,out why) && d.Length>=40 && W.EmptyCalls==0,why);
            });
            Test("preserve remote unreadable WPS source",delegate {
                Put(Sheet,Original); Put(N.CF_UNICODETEXT,Text); Put(N.CF_DIB,image.DibBytes);
                W.ReadFailure=Sheet; string why; ClipboardSnapshot snap; byte[] d,p;
                Check(!N.TryAdoptOrRenderRemoteTableClipboard(Window,W.Seq,Settings,out snap,out d,out p,out why),"claimed partial sheet");
                W.ReadFailure=0;
                Check(N.TryAdoptOrRenderRemoteTableClipboard(Window,W.Seq,Settings,out snap,out d,out p,out why) && snap.Entries.Any(e=>e.Format==Sheet),why);
            });
            Test("ordinary text, code and blank first column", delegate {
                Put(N.CF_UNICODETEXT,Text);
                Check(!N.HasRemoteTextTableCandidate() && !N.HasRemoteTabularDualFormatCandidate() && W.OpenCalls==0,"text intercepted");
                Check(N.TryBuildHtmlFromTsv("\tint a = 1;\r\n\tfoo\tbar;",false)==null &&
                    N.TryBuildHtmlFromTsv("A\tB\r\n\t100",false)!=null,"TSV classifier regression");
            });
            Test("quoted TSV multiline, escaped quotes and embedded tab", delegate {
                string input = "A\tB\r\n\"One\r\nTwo\t\"\"<x>&\"\"\"\t42\r\n";
                string h = N.TryBuildHtmlFromTsv(input,false);
                Check(h != null && h.Contains("<td>One<br>Two\t&quot;&lt;x&gt;&amp;&quot;</td><td>42</td>"), h??"no table");
                var rr = FastGdiTableRenderer.RenderTableHtml(h, Settings,false);
                Check(!rr.Skipped && rr.Rows==2 && rr.Cols==2, "wrong physical lines");
            });
            Test("quoted text containing only inner tabs and malformed TSV", delegate {
                Check(N.TryBuildHtmlFromTsv("\"a\tb\tc\"",false)==null && N.TryBuildHtmlFromTsv("a\tb\r\n\"abc\tz",false)==null, "split a quoted scalar or incomplete record");
            });
            Test("merged table and explicit line break", delegate {
                var rr = FastGdiTableRenderer.RenderTableHtml("<table><tr><td rowspan='2'>A<br>B</td><td colspan='2'>C</td></tr><tr><td>D</td><td>E</td></tr></table>",Settings,false);
                Check(!rr.Skipped && rr.Rows==2 && rr.Cols==3 && rr.Cells==4 && rr.PngBytes.Length>0,rr.Reason);
            });
            Test("entire middle row covered by merges retains row index", delegate {
                var rr = FastGdiTableRenderer.RenderTableHtml("<table><tr><td rowspan='2'>A</td><td rowspan='2'>B</td></tr><tr></tr><tr><td>C</td><td>D</td></tr></table>",Settings,false);
                Check(!rr.Skipped && rr.Rows==3 && rr.Cols==2, "got "+rr.Rows+"x"+rr.Cols);
            });
            Test("size limits and next valid render", delegate {
                var rr = FastGdiTableRenderer.RenderTableHtml(Grid(100,26), Settings,false);
                Check(rr.Skipped && rr.Reason.StartsWith("too-large") && FastGdiTableRenderer.RenderTableHtml(Grid(201,2),Settings,false).Skipped &&
                    FastGdiTableRenderer.RenderTableHtml(Grid(1,41),Settings,false).Skipped && !FastGdiTableRenderer.RenderTableHtml(Grid(2,2),Settings,false).Skipped,rr.Reason);
            });
        }
        static readonly MethodInfo Encode = typeof(P).GetMethod("EncodePacketV2",Private);
        static readonly MethodInfo Decode = typeof(P).GetMethod("DecodePacketAnyVersion",Private);
        static List<PptFormatPayload> Payload(string name, byte[] bytes)
        {
            return new List<PptFormatPayload> { new PptFormatPayload { FormatName=name, Data=bytes } };
        }
        static byte[] EncodeBytes(byte kind,List<PptFormatPayload> entries)
        {
            return (byte[])Encode.Invoke(null,new object[]{kind,entries,false});
        }
        static List<PptFormatPayload> DecodeBytes(byte[] packet)
        {
            object[] args = {packet, (byte)0, false, 0, null};
            return (List<PptFormatPayload>)Decode.Invoke(null,args);
        }
        static byte[] ZipLike(int n)
        {
            byte[] a = new byte[n]; new Random(137).NextBytes(a);
            a[0]=80; a[1]=75; a[2]=3; a[3]=4; return a;
        }
        static void Slides()
        {
            Test("PPT slides lossless pack/read/write and echo rejection", delegate {
                uint slide = W.RegisterClipboardFormat(Slide);
                byte[] z = ZipLike(8192);
                Put(slide,z); Put(N.CF_DIB,image.DibBytes); Put(W.RegisterClipboardFormat(Theme),Original);
                var r = P.TryPackLocalPptClipboard(Window,false);
                Check(r.Handled && r.FormatCount==2 && !r.UsedCompression && Has(slide,z) && W.IsClipboardFormatAvailable(N.CF_HDROP),"pack failed");
                Check(!P.IsEligibleRemoteBridgeFileName(Path.GetFileName(r.BridgeFilePath),false) && !P.HasRawLocalPptToPack(),"self echo");
                var entries = DecodeBytes(File.ReadAllBytes(r.BridgeFilePath));
                W.Reset();
                var packet = new PptDecodedPacket { Kind=1, IsBridgeFile=true, Entries=entries };
                uint seq;
                Check(P.WriteDecodedPacketToClipboard(Window,packet,out seq) && Has(slide,z) && Has(W.RegisterClipboardFormat(Theme),Original) &&
                    !P.HasRawLocalPptToPack() && !W.IsClipboardFormatAvailable(N.CF_HDROP),"incomplete restore");
            });
            Test("PPT V1/V2 deflate, CRC failure then next packet",delegate {
                byte[] src = new byte[32000];
                byte[] z = EncodeBytes(2,Payload(Shape,src));
                Check(z[9]==1 && DecodeBytes(z)[0].Data.SequenceEqual(src),"deflate");
                byte[] legacy = z.Take(9).Concat(z.Skip(10)).ToArray(); legacy[7]=(byte)'1';
                z[14] ^= 1;
                Check(DecodeBytes(z)==null && DecodeBytes(legacy)[0].Data.SequenceEqual(src),"V1/CRC");
            });
            Test("malformed deflate is rejected without exception", delegate {
                byte[] z=EncodeBytes(2,Payload(Shape,new byte[1024]));
                z[18]=0xff;
                Check(DecodeBytes(z)==null,"accepted invalid deflate");
            });
            Test("PPT valid CRC with incomplete record returns failure, no exception",delegate {
                byte[] bytes = Encoding.ASCII.GetBytes("TCIPPT02").Concat(new byte[14]).ToArray();
                bytes[8]=1; bytes[10]=4; bytes[18]=1;
                W.WriteUInt32LE(bytes,14,0x99f8b879U); // CRC32 of little-endian 1
                Check(DecodeBytes(bytes)==null && DecodeBytes(EncodeBytes(1,Payload(Slide,Original)))!=null,"decoder stuck");
            });
            Test("PPT old packet cannot overwrite new text during OpenClipboard", delegate {
                var packet = new PptDecodedPacket { Kind=1, IsBridgeFile=true, Entries=Payload(Slide,Original) };
                W.AtOpen = () => Put(N.CF_UNICODETEXT, Text);
                uint seq; bool wrote = P.WriteDecodedPacketToClipboard(Window,packet,out seq);
                Check(!wrote && W.EmptyCalls==0 && Has(N.CF_UNICODETEXT,Text), "clears=" + W.EmptyCalls);
            });
            Test("PPT input changed while packing, no takeover",delegate {
                Put(W.RegisterClipboardFormat(Slide),Original);
                W.AtOpen = () => Put(P.CF_FILEDESCRIPTORW,Original);
                Check(!P.TryPackLocalPptClipboard(Window,false).Handled && W.EmptyCalls==0, "replaced virtual file");
            });
            Test("PPT sequence changes during format reads, no empty",delegate {
                Put(W.RegisterClipboardFormat(Slide),Original);
                W.AtRead = () => Put(N.CF_UNICODETEXT,Text);
                Check(!P.TryPackLocalPptClipboard(Window,false).Handled && W.EmptyCalls==0 &&
                    Has(N.CF_UNICODETEXT,Text),"new clipboard was replaced after format read");
            });
            Test("PPT cannot pack theme only after unreadable slides",delegate {
                uint slide=W.RegisterClipboardFormat(Slide);
                Put(slide,Original); Put(W.RegisterClipboardFormat(Theme),Original); W.ReadFailure=slide;
                Check(!P.TryPackLocalPptClipboard(Window,false).Handled && W.EmptyCalls==0,"lost real slide");
            });
            Test("PPT invalid declared length over 64 MiB", delegate {
                byte[] packet=EncodeBytes(1,Payload(Slide,Original));
                W.WriteInt32LE(packet,10,64*1024*1024+1);
                Check(DecodeBytes(packet)==null, "accepted excessive declared size");
            });
#if SCALED_LIMIT
            Test("scaled PPT cap includes all headers", delegate {
                int n=65536-18-4-6-Encoding.UTF8.GetByteCount(Slide);
                byte[] exact=EncodeBytes(1,Payload(Slide,ZipLike(n)));
                Check(exact.Length==65536 && DecodeBytes(exact)[0].Data.Length==n,"limit rejected");
                Check(EncodeBytes(1,Payload(Slide,ZipLike(n+1)))==null,"wire overflow");
            });
            Test("scaled PPT over-budget theme not silently dropped", delegate {
                Put(W.RegisterClipboardFormat(Slide),ZipLike(65520)); Put(W.RegisterClipboardFormat(Theme),ZipLike(128));
                Check(!P.TryPackLocalPptClipboard(Window,false).Handled && W.EmptyCalls==0,"partial packet");
            });
#endif
            Test("PPT failed spool write preserves original, then recovers",delegate {
                string spool = Path.Combine(root,"tci_ppt");
                if (Directory.Exists(spool)) Directory.Move(spool,Path.Combine(root,"previous"));
                File.WriteAllText(spool,"blocked");
                uint slide=W.RegisterClipboardFormat(Slide); Put(slide,Original);
                try { Check(!P.TryPackLocalPptClipboard(Window,false).Handled && W.EmptyCalls==0 && Has(slide,Original),"dirty failure"); }
                finally { File.Delete(spool); }
                Check(P.TryPackLocalPptClipboard(Window,false).Handled, "second copy failed");
            });
            Test("PPT no usable entries cannot clear clipboard", delegate {
                Put(N.CF_UNICODETEXT,Text);
                uint seq;
                var packet = new PptDecodedPacket {Kind=1,IsBridgeFile=true,Entries=Payload(Slide,new byte[0])};
                Check(!P.WriteDecodedPacketToClipboard(Window,packet,out seq) && W.EmptyCalls==0 && Has(N.CF_UNICODETEXT,Text),"emptied original");
            });
            Test("failed PPT allocation keeps original packet", delegate {
                var packet = new PptDecodedPacket { Kind=1, IsBridgeFile=true, Entries=Payload(Slide,Original) };
                Put(P.CF_FILEDESCRIPTORW,Original); W.FailAlloc=1;
                uint seq;
                Check(!P.WriteDecodedPacketToClipboard(Window,packet,out seq) && W.EmptyCalls==0 && Has(P.CF_FILEDESCRIPTORW,Original),"cleared file descriptor");
            });
            Test("ghost heal excludes RTF and raw HTML",delegate {
                Put(N.CF_DIB,image.DibBytes); Put(N.CF_RTF,Original);
                Check(!P.IsFlatImageOnlyGhostClipboard(),"RTF misclassified");
                W.Reset(); Put(N.CF_DIB,image.DibBytes); Put(N.CF_TEXT_HTML,Original);
                Check(!P.IsFlatImageOnlyGhostClipboard(),"text/html misclassified");
            });
            Test("ghost heal excludes mixed text and HTML",delegate {
                Put(N.CF_DIB,image.DibBytes); Check(P.IsFlatImageOnlyGhostClipboard(),"not ghost");
                Put(N.CF_HTML,Original); Check(!P.IsFlatImageOnlyGhostClipboard(),"HTML misclassified");
                W.Reset(); Put(N.CF_DIB,image.DibBytes); Put(N.CF_UNICODETEXT,Text);
                Check(!P.IsFlatImageOnlyGhostClipboard(),"text misclassified");
            });
        }
        static RemoteVirtualFileDescriptor Desc(string name, long bytes)
        {
            return new RemoteVirtualFileDescriptor { RawFileName=name, HasFileSize=true, ExpectedSize=bytes };
        }
        // Invoke the actual batch writer with synthetic TYMED_HGLOBAL data (no OLE).
        static readonly MethodInfo Materialize = typeof(F).GetMethod("StreamMaterializeBatch",Private);
        static RemoteFileMaterializeResult Transfer(byte[][] contents, Func<bool> cancel)
        {
            var descriptors = contents.Select((b,i)=>Desc("chunk"+i+".dat",b.Length)).ToList();
            W.DataObjectGetDataDelegate get = delegate(IntPtr obj, ref W.RawFormatEtc fmt, out W.RawStgMedium med) {
                byte[] b = contents[fmt.lindex];
                IntPtr h = W.GlobalAlloc(W.GMEM_MOVEABLE | W.GMEM_ZEROINIT, (UIntPtr)Math.Max(1,b.Length));
                IntPtr p = W.GlobalLock(h);
                try { Marshal.Copy(b,0,p,b.Length); } finally { W.GlobalUnlock(h); }
                med = new W.RawStgMedium {tymed=W.TYMED_HGLOBAL,unionmember=h};
                return 0;
            };
            return (RemoteFileMaterializeResult)Materialize.Invoke(null,new object[]{IntPtr.Zero,get,descriptors,cancel,null,
                Stopwatch.StartNew(),60000,Path.Combine(Path.GetTempPath(),"stream"),false});
        }
        static byte[][] ReadBatch(RemoteFileMaterializeResult r)
        {
            Check(r.Handled && W.OwnedBlocks==0, r.Error??"unreleased batch");
            byte[][] output = r.LocalFilePaths.Select(File.ReadAllBytes).ToArray();
            Check(F.SafeDeleteDirectory(r.BatchDir),"cleanup failed");
            return output;
        }
        static MockMultiFileDataObject FileSource(byte[] bytes, Action<int> action = null, int declared = 8192)
        {
            return new MockMultiFileDataObject(new List<MockVirtualFileSpec> {
                new MockVirtualFileSpec { Descriptor=Desc("equal.bin",declared), Bytes=bytes,
                    StreamMaxChunk=4096, OnStreamChunkRead=action }
            });
        }

        static void DeclaredLengthCases()
        {
            foreach (long stale in new long[]{0,15,1L<<32}) foreach(bool available in new[]{false,true})
            {
                Test("no FD_FILESIZE raw="+stale+" stream="+available, delegate {
                    byte[] wire=F.BuildFileGroupDescriptorW(new[]{Desc("no-flag.bin",stale)});
                    wire[4]=(byte)F.FD_ATTRIBUTES;
                    string error;
                    var descriptors=F.ParseFileGroupDescriptorW(wire,out error);
                    long declared;
                    Check(!descriptors.Single().HasFileSize && descriptors[0].ExpectedSize==0 &&
                        F.ValidateDescriptorsForMaterialization(descriptors,out error,out declared) && declared==0 &&
                        F.TryMatchRecentOutgoingLocalPaths(descriptors)==null,"unused field affected validation");
                    var items=(List<FileFingerprintItem>)typeof(F).GetMethod("BuildFingerprintItems",Private)
                        .Invoke(null,new object[]{descriptors,null,null});
                    Check(!items[0].HasSize && items[0].Size==0,"unused field affected echo fingerprint");
                    byte[] body=Encoding.ASCII.GetBytes("valid-file-12");
                    var block=body.Concat(new byte[]{204,204}).ToArray();
                    int requests=0;
                    W.DataObjectGetDataDelegate get=delegate(IntPtr obj,ref W.RawFormatEtc fmt,out W.RawStgMedium med){
                        med=new W.RawStgMedium();
                        if(fmt.lindex<0)return unchecked((int)0x80040068);
                        if(fmt.tymed==W.TYMED_ISTREAM)
                        {
                            requests++;
                            if(!available)return unchecked((int)0x80040069);
                            var stream=new MockStreamingSource(body,0,4,null);
                            med.tymed=W.TYMED_ISTREAM;
                            med.unionmember=Marshal.GetComInterfaceForObject(stream,typeof(System.Runtime.InteropServices.ComTypes.IStream));
                        }
                        else
                        {
                            med.tymed=W.TYMED_HGLOBAL;
                            med.unionmember=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)block.Length);
                            var p=W.GlobalLock(med.unionmember);
                            try{Marshal.Copy(block,0,p,block.Length);}finally{W.GlobalUnlock(med.unionmember);}
                        }
                        return 0;
                    };
                    var result=(RemoteFileMaterializeResult)Materialize.Invoke(null,new object[]{IntPtr.Zero,get,
                        descriptors,null,null,Stopwatch.StartNew(),5000,Path.Combine(root,"invalid-size"),false});
                    Check(requests==1 && W.OwnedBlocks==0 && !result.UsedDeclaredLength,"no stream check or unconfirmed length");
                    if(available)Check(ReadBatch(result).Single().SequenceEqual(body),"not the 13 EOF bytes");
                    else Check(!result.Handled && !Directory.Exists(result.BatchDir) && result.Error=="hglobal-length-unconfirmed",
                        "unconfirmed bytes published");
                });
            }
            Test("unknown length alone cannot suppress a new file by name",delegate {
                F.ResetEchoTrackingForTest();
                F.RecordLocalOutgoingFiles(new[]{new FileFingerprintItem {FileName="unknown.bin",HasSize=true,Size=15}});
                byte[] bytes=Encoding.ASCII.GetBytes("valid-file-12");
                var d=new RemoteVirtualFileDescriptor {RawFileName="unknown.bin",Flags=F.FD_ATTRIBUTES};
                W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{
                    new MockVirtualFileSpec {Descriptor=d,Bytes=bytes}});
                var dispatched=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,
                    Path.Combine(root,"unknown-echo"),true).Result;
                Check(dispatched.Kind==RemoteVirtualFileKind.MaterializedFiles &&
                    ReadBatch(dispatched.FileResult).Single().SequenceEqual(bytes),"unconfirmed echo swallowed new bytes");
                F.ResetEchoTrackingForTest();
            });
            Test("reject null storage, retain a real zero-length declaration",delegate {
                var wire=F.BuildFileGroupDescriptorW(new[]{Desc("zero.bin",0)});
                string error;
                var descriptors=F.ParseFileGroupDescriptorW(wire,out error);
                Check(descriptors[0].HasFileSize && descriptors[0].ExpectedSize==0,"explicit zero lost");
                W.DataObjectGetDataDelegate get=delegate(IntPtr obj,ref W.RawFormatEtc fmt,out W.RawStgMedium med){
                    med=new W.RawStgMedium {tymed=W.TYMED_HGLOBAL,unionmember=IntPtr.Zero};
                    return 0;
                };
                var result=(RemoteFileMaterializeResult)Materialize.Invoke(null,new object[]{IntPtr.Zero,get,
                    descriptors,null,null,Stopwatch.StartNew(),5000,Path.Combine(root,"null-handle"),false});
                Check(!result.Handled && result.Error.Contains("80004003") && !Directory.Exists(result.BatchDir) &&
                    W.OwnedBlocks==0,"NULL storage published");
            });
            Test("ignore stale nonzero size fields without FD_FILESIZE",delegate {
                byte[] raw = F.BuildFileGroupDescriptorW(new[]{Desc("a.bin", 1234)});
                raw[4] &= unchecked((byte)~F.FD_FILESIZE);
                string error;
                var item = F.ParseFileGroupDescriptorW(raw,out error).Single();
                Check(!item.HasFileSize && item.ExpectedSize == 0,"unflagged length became a declaration");
            });
            Test("mixed ordinary batch with bounded slack and zero bytes",delegate {
                byte[][] data = { Encoding.UTF8.GetBytes("a,b"), new byte[]{55,122,0,255}, new byte[0], Original };
                int[] pad = {64,48,0,16};
                var list = data.Select((b,i) => new MockVirtualFileSpec {Descriptor=Desc("file"+i+".bin",b.Length),
                    Bytes=b,UseHGlobal=true,HGlobalExtraPaddingBytes=pad[i]}).ToList();
                W.Source = new MockMultiFileDataObject(list);
                var d = F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,Path.Combine(root,"batch-slack"),true).Result;
                Check(d.Kind==RemoteVirtualFileKind.MaterializedFiles && d.FileResult.UsedDeclaredLength &&
                    d.FileResult.TotalBytes==data.Sum(b=>b.Length),"missing declared-length status");
                byte[][] saved = ReadBatch(d.FileResult);
                Check(saved.Length == data.Length && saved.Zip(data,(x,y)=>x.SequenceEqual(y)).All(x=>x),"wrong data or order");
            });

            foreach (string mode in new[]{"declared","zero","exact","no-size","too-large","busy","busy-unsupported",
                "busy-repeat","probe-error","primary-error","read-error","short-stream","different","repeat-conflict",
                "stream","zip-conflict","zero-stream","empty-placeholder","short-global","no-size-stream"})
            {
                Test("file media "+mode,delegate {
                    bool empty = mode=="zero" || mode=="zero-stream" || mode=="empty-placeholder";
                    byte[] body = empty ? new byte[0] : new byte[]{65,0,255};
                    byte[] tail = Enumerable.Repeat((byte)135,mode=="too-large"?65:16).ToArray();
                    if (mode=="exact") tail=new byte[0];
                    if (empty) tail=mode=="zero"?new byte[0]:new byte[]{0};
                    if (mode=="zip-conflict") { body=new byte[21]; body[0]=80;body[1]=75;body[2]=5;body[3]=6;tail=new byte[]{0}; }
                    var desc=Desc("item.bin",body.Length);
                    if(mode.StartsWith("no-size")) { desc.Flags=F.FD_ATTRIBUTES;desc.HasFileSize=false;desc.ExpectedSize=0; }
                    int queries=0, round=0;
                    var required=new HashSet<int>();
                    W.DataObjectGetDataDelegate provider=delegate(IntPtr obj,ref W.RawFormatEtc fmt,out W.RawStgMedium med) {
                        med=new W.RawStgMedium();
                        if(mode=="primary-error")return unchecked((int)0x80004005);
                        if(fmt.lindex<0)return unchecked((int)0x80040068);
                        bool probe=fmt.tymed==W.TYMED_ISTREAM;
                        if(probe)
                        {
                            queries++;
                            if(mode.StartsWith("busy") && round==0)
                                return mode=="busy" ? unchecked((int)0x8000000A) : mode=="busy-repeat" ?
                                    unchecked((int)0x800700AA) : unchecked((int)0x800401D0);
                            if(mode=="probe-error")return unchecked((int)0x80004005);
                            if(mode=="declared" || mode=="zero" || mode=="no-size" || mode=="too-large" ||
                                mode=="empty-placeholder" || mode=="busy-unsupported")return unchecked((int)0x80040069);
                            if(mode!="busy-repeat" && mode!="repeat-conflict")
                            {
                                var bytes=(byte[])body.Clone();
                                if(mode=="different")bytes[0]++;
                                if(mode=="short-stream")bytes=bytes.Take(1).ToArray();
                                var input=new MockStreamingSource(bytes,0,4,delegate(int i) {
                                    if(mode=="read-error")throw new COMException("failed",unchecked((int)0x8003001E));
                                });
                                med=new W.RawStgMedium {tymed=W.TYMED_ISTREAM,
                                    unionmember=Marshal.GetComInterfaceForObject(input,typeof(System.Runtime.InteropServices.ComTypes.IStream))};
                                return 0;
                            }
                        }
                        byte[] block=body.Concat(tail).ToArray();
                        if(mode=="short-global")block=body.Take(1).ToArray();
                        if(probe && mode=="repeat-conflict")block[0]++;
                        IntPtr h=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)block.Length);
                        if(block.Length>0)
                        {
                            IntPtr p=W.GlobalLock(h);
                            try {Marshal.Copy(block,0,p,block.Length);} finally {W.GlobalUnlock(h);}
                        }
                        med=new W.RawStgMedium {tymed=W.TYMED_HGLOBAL,unionmember=h};
                        return 0;
                    };
                    Func<RemoteFileMaterializeResult> take=delegate {
                        object[] args={IntPtr.Zero,provider,new List<RemoteVirtualFileDescriptor>{desc},null,null,Stopwatch.StartNew(),
                            5000,Path.Combine(root,"media"),false,false,required};
                        var value=(RemoteFileMaterializeResult)typeof(F).GetMethod("ReadFileBatch",Private).Invoke(null,args);
                        Check(W.OwnedBlocks==0,"medium leaked");
                        if(round==0 && mode.StartsWith("busy"))
                            Check((bool)args[9] && !value.Handled && required.Contains(0) && !Directory.Exists(value.BatchDir),
                                "temporary stream fault was ignored");
                        return value;
                    };
                    var result=take();
                    if(mode.StartsWith("busy")){round++;result=take();}
                    bool declared=mode=="declared" || mode=="empty-placeholder";
                    if(declared || mode=="exact" || mode=="zero" || mode=="stream" || mode=="no-size-stream" || mode=="zero-stream" || mode=="busy")
                    {
                        Check(result.Handled && result.UsedDeclaredLength==declared &&
                            ReadBatch(result).Single().SequenceEqual(body),"wrong length evidence or payload");
                    }
                    else
                    {
                        string reason=mode=="no-size"?"hglobal-length-unconfirmed":
                            mode=="too-large" || mode=="zip-conflict"?"hglobal-overrun":
                            mode=="short-global"?"hglobal-truncated":mode=="different" || mode=="repeat-conflict"?"file-medium-mismatch":
                            mode.StartsWith("busy")?"istream-unavailable-after-error":mode=="primary-error"?"GetData_FileContents":
                            mode=="probe-error"?"GetData_IStream":mode=="short-stream"?"istream-truncated":"istream-read-failed";
                        Check(!result.Handled && !Directory.Exists(result.BatchDir) && result.Error.StartsWith(reason),
                            "media error masked "+result.Error);
                    }
                    Check(queries==(mode.StartsWith("busy")?2:mode=="primary-error"?0:1),"unexpected stream requests");
                });
            }
        }

        static void EqualCapacityCases()
        {
            foreach(string mode in new[]{"short","exact","inconsistent","busy","unsupported","placeholder","empty","no-stream-zip",
                "zip-comment","zip-padding","zip-overclaim","pk-binary","stream-only","short-with-slack","correct-with-slack"})
            {
                Test("equal capacity checks "+mode,delegate {
                    byte[] body=Encoding.ASCII.GetBytes("valid-file-12");
                    if(mode=="empty" || mode=="placeholder")body=new byte[0];
                    if(mode=="pk-binary")body=new byte[]{80,75,3,4}.Concat(body).ToArray();
                    bool zip=mode.StartsWith("zip-") || mode=="no-stream-zip";
                    if(zip)
                    {
                        // Empty ZIP with an explicit comment. Its bytes belong to the archive.
                        body=new byte[22+64]; body[0]=80;body[1]=75;body[2]=5;body[3]=6;body[20]=64;
                        for(int i=22;i<body.Length;i++)body[i]=(byte)(33+i);
                    }
                    int pad=mode=="short-with-slack"?3:mode=="short" || mode=="correct-with-slack"?2:
                        mode=="placeholder"?1:mode=="zip-overclaim" || mode=="zip-padding"?64:0;
                    byte padByte=mode=="placeholder"?(byte)0:(byte)204;
                    byte[] block=body.Concat(Enumerable.Repeat(padByte,pad)).ToArray();
                    int declared=mode=="short" || mode=="short-with-slack" || mode=="stream-only"?15:
                        mode=="zip-overclaim"?block.Length:body.Length;
                    var meta=Desc("payload.bin",declared);
                    meta.Flags=F.FD_FILESIZE | F.FD_ATTRIBUTES;
                    int requests=0, probes=0, streams=0;
                    W.DataObjectGetDataDelegate get=delegate(IntPtr obj,ref W.RawFormatEtc fmt,out W.RawStgMedium med) {
                        med=new W.RawStgMedium();
                        if(fmt.lindex<0)return unchecked((int)0x80040068);
                        requests++;
                        if(fmt.tymed==W.TYMED_ISTREAM || mode=="stream-only")
                        {
                            if(fmt.tymed==W.TYMED_ISTREAM)probes++;
                            if(mode=="busy")return unchecked((int)0x8000000A);
                            if(mode=="unsupported" || mode=="pk-binary" || mode=="placeholder" ||
                                mode=="zip-overclaim" || mode=="zip-padding" || mode=="no-stream-zip")
                                return unchecked((int)0x80040069);
                            streams++;
                            byte[] value=(byte[])body.Clone();
                            if(mode=="inconsistent")value[0]++;
                            var stream=new MockStreamingSource(value,0,4,null);
                            med.tymed=W.TYMED_ISTREAM;
                            med.unionmember=Marshal.GetComInterfaceForObject(stream,typeof(System.Runtime.InteropServices.ComTypes.IStream));
                            return 0;
                        }
                        med.tymed=W.TYMED_HGLOBAL;
                        med.unionmember=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)block.Length);
                        if(block.Length>0)
                        {
                            var p=W.GlobalLock(med.unionmember);
                            try{Marshal.Copy(block,0,p,block.Length);}finally{W.GlobalUnlock(med.unionmember);}
                        }
                        return 0;
                    };
                    object[] args={IntPtr.Zero,get,new List<RemoteVirtualFileDescriptor>{meta},null,null,Stopwatch.StartNew(),
                        5000,Path.Combine(root,"capacity"),false};
                    var result=(RemoteFileMaterializeResult)Materialize.Invoke(null,args);
                    string reason=mode=="short" || mode=="short-with-slack" || mode=="stream-only"?"istream-truncated":
                        mode=="inconsistent"?"file-medium-mismatch":mode=="busy"?"GetData_IStream":
                        mode=="zip-overclaim"?"hglobal-truncated(86/150):zip-end":null;
                    bool supported=mode!="unsupported" && mode!="pk-binary" && mode!="placeholder" && mode!="zip-overclaim" &&
                        mode!="zip-padding" && mode!="no-stream-zip" && mode!="busy";
                    Check(requests==(mode=="stream-only"?1:2) && probes==(mode=="stream-only"?0:1) &&
                        streams==(supported?1:0) && W.OwnedBlocks==0,"probe count or ownership");
                    if(reason!=null)
                    {
                        Check(!result.Handled && result.Error.StartsWith(reason) && !Directory.Exists(result.BatchDir) &&
                            result.LocalFilePaths.Count==0 && W.EmptyCalls==0,"conflict published or leaked");
                        if(mode=="busy")Check((bool)args[8],"busy must be retried");
                    }
                    else Check(result.Handled && result.UsedDeclaredLength==(mode=="placeholder") &&
                        ReadBatch(result).Single().SequenceEqual(body),"lost bytes or wrong evidence");
                });
            }
        }

        static void FilePublicationBoundaries()
        {
            EqualCapacityCases();
            DeclaredLengthCases();
            foreach (string mode in new[]{"one-render","two-renders","continuous","third-switch"})
            {
                Test("stable file proof required: "+mode, delegate {
                    W.Owner=Window;
                    Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                    string work=Path.Combine(root,"proof-"+mode);
                    int streams=0;
                    var a=new byte[8192]; var b=Enumerable.Repeat((byte)73,a.Length).ToArray();
                    var spec=new MockVirtualFileSpec {Descriptor=Desc("same.bin",a.Length),Bytes=a,StreamMaxChunk=4096};
                    spec.OnStreamChunkRead=delegate(int i){
                        if(i!=1)return;
                        streams++;
                        if(mode=="one-render" && streams>1 || mode=="two-renders" && streams>2)return;
                        W.Seq++;
                        if(mode=="third-switch" && streams==3){spec.Bytes=b;spec.OnStreamChunkRead=null;}
                    };
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{spec});
                    var d=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,work,true,true,false,false,null,W.Seq).Result;
                    if(mode=="one-render" || mode=="two-renders")
                    {
                        Check(d.Kind==RemoteVirtualFileKind.MaterializedFiles && d.DelayedRenderSeqFollowed &&
                            d.ObservedSequenceAfterRead==W.Seq && streams==(mode=="one-render"?2:3) &&
                            W.EmptyCalls==0,"stable delayed rendering lost");
                        W.Reset(); // release the two original simulated format handles
                        Check(ReadBatch(d.FileResult).Single().SequenceEqual(a),"stable bytes changed");
                        return;
                    }
                    Check(d.Kind==RemoteVirtualFileKind.Cancelled && streams==3 && !d.DelayedRenderSeqFollowed &&
                        W.EmptyCalls==0 && !Directory.EnumerateDirectories(work).Any(),"published an unstable stream");
                    if(mode=="third-switch")
                    {
                        var fresh=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,work,true,true,false,false,null,W.Seq).Result;
                        Check(fresh.Kind==RemoteVirtualFileKind.MaterializedFiles && W.EmptyCalls==0,"next copy lost");
                        W.Reset();
                        Check(ReadBatch(fresh.FileResult).Single().SequenceEqual(b),"next copy used stale bytes");
                    }
                });
            }
            foreach(bool busy in new[]{false,true})foreach(bool remove in new[]{false,true})
            {
                Test("delayed HDROP uses incoming snapshot busy="+busy+" remove="+remove,delegate {
                    string path=Path.Combine(root,"equal.bin");
                    byte[] incoming=Enumerable.Repeat((byte)23,8192).ToArray();
                    File.WriteAllBytes(path,incoming);
                    var candidates=new[]{new F.LocalOutgoingPathExpectation {FileName="equal.bin",FullPath=path,Size=incoming.Length}};
                    W.Source=FileSource(incoming);
                    var d=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,
                        Path.Combine(root,"snapshot"),true,true,false,false,candidates,W.Seq).Result;
                    var result=d.FileResult;
                    try
                    {
                        Check(result.RecoveredFromLocalBounce,"echo setup failed");
                        result.UseIncomingSnapshot();
                        uint seq=W.Seq, written;
                        W.Busy=busy;
                        if(busy)Check(F.WriteDropFilesToClipboardWithStatus(Window,result.LocalFilePaths,seq,out written)==
                            ClipboardWriteStatus.ClipboardBusy && W.EmptyCalls==0,"busy publication");
                        W.Busy=false;
                        Check(F.WriteDropFilesToClipboardWithStatus(Window,result.LocalFilePaths,seq,out written)==
                            ClipboardWriteStatus.Success && W.EmptyCalls==1,"not delivered exactly once");
                        if(remove) File.Delete(path); else File.WriteAllBytes(path,new byte[incoming.Length]);
                        string published=result.LocalFilePaths.Single();
                        Check(published!=path && W.TryReadClipboardHGlobalBytes(N.CF_HDROP).SequenceEqual(W.BuildDropFilesPayload(new[]{published})) &&
                            File.ReadAllBytes(published).SequenceEqual(incoming),"late reader lost original bytes");
                    }
                    finally { result.Discard(); }
                });
            }
            foreach(string mode in new[]{"zero","ff","unknown","pk","correct-pad","opaque","different-fill","missing-eof","pk-exact","empty-stream","opaque-empty"})
            {
                Test("length evidence "+mode,delegate {
                    byte[] body=Encoding.ASCII.GetBytes("regular-binary");
                    if(mode=="empty-stream" || mode=="opaque-empty")body=new byte[0];
                    if(mode.StartsWith("pk"))body=new byte[]{80,75,3,4}.Concat(body).ToArray();
                    byte[] tail=mode=="zero"?new byte[]{0}:mode=="ff"?new byte[]{255,255}:
                        Enumerable.Repeat(mode=="different-fill"?(byte)0xd1:(byte)0x87,16).ToArray();
                    if(mode=="pk-exact")tail=new byte[0];
                    if(body.Length==0)tail=new byte[]{0};
                    byte[] block=body.Concat(tail).ToArray();
                    var desc=Desc("data.bin",body.Length);
                    if(mode=="unknown" || mode=="missing-eof"){desc.HasFileSize=false;desc.ExpectedSize=0;desc.Flags=F.FD_ATTRIBUTES;}
                    bool noStream=mode.StartsWith("opaque") || mode=="different-fill" || mode=="missing-eof";
                    bool overlong=mode=="zero" || mode=="ff";
                    int queries=0;
                    W.DataObjectGetDataDelegate get=delegate(IntPtr obj,ref W.RawFormatEtc fmt,out W.RawStgMedium med){
                        if(fmt.tymed==W.TYMED_ISTREAM)
                        {
                            queries++;
                            if(noStream){med=new W.RawStgMedium();return unchecked((int)0x80040069);}
                            var stream=new MockStreamingSource(overlong?block:body,0,4,null);
                            med=new W.RawStgMedium {tymed=W.TYMED_ISTREAM,
                                unionmember=Marshal.GetComInterfaceForObject(stream,typeof(System.Runtime.InteropServices.ComTypes.IStream))};
                        }
                        else
                        {
                            IntPtr h=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)block.Length);
                            IntPtr ptr=W.GlobalLock(h);
                            try {Marshal.Copy(block,0,ptr,block.Length);} finally {W.GlobalUnlock(h);}
                            med=new W.RawStgMedium {tymed=W.TYMED_HGLOBAL,unionmember=h};
                        }
                        return 0;
                    };
                    var result=(RemoteFileMaterializeResult)Materialize.Invoke(null,new object[]{IntPtr.Zero,get,
                        new List<RemoteVirtualFileDescriptor>{desc},null,null,Stopwatch.StartNew(),5000,Path.Combine(root,"lengths"),false});
                    Check(queries>0 && W.OwnedBlocks==0,"stream not requested or medium leaked");
                    bool allowDeclaredPad=mode=="opaque" || mode=="different-fill" || mode=="opaque-empty";
                    if(overlong || (noStream && !allowDeclaredPad))
                        Check(!result.Handled && !Directory.Exists(result.BatchDir) &&
                            result.Error.StartsWith(noStream?"hglobal-length-unconfirmed":"istream-overrun"),"unproved prefix accepted");
                    else Check(result.Handled && result.UsedDeclaredLength==allowDeclaredPad &&
                        ReadBatch(result).Single().SequenceEqual(body),"EOF-verified or valid-padding payload lost");
                });
            }
        }

        static List<string> ReadFileDropOnce()
        {
            var list=new List<string>();
            if(!W.IsClipboardFormatAvailable(N.CF_HDROP))return list;
            byte[] raw=W.TryReadClipboardHGlobalBytes(N.CF_HDROP);
            if(raw==null || raw.Length<24)return list;
            int offset=(int)W.ReadUInt32LE(raw,0);
            if(offset<20 || offset>=raw.Length)return list;
            string joined=Encoding.Unicode.GetString(raw,offset,raw.Length-offset);
            foreach(string part in joined.Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries)) list.Add(part);
            return list;
        }

        static byte[] BuildValidStoreZip(string entryName, byte[] payload)
        {
            byte[] name=Encoding.UTF8.GetBytes(entryName);
            uint crc=P.ComputeCrc32(payload,0,payload.Length);
            using(var ms=new MemoryStream())
            using(var bw=new BinaryWriter(ms))
            {
                bw.Write(0x04034b50u); bw.Write((ushort)20); bw.Write((ushort)0); bw.Write((ushort)0);
                bw.Write((ushort)0); bw.Write((ushort)0); bw.Write(crc);
                bw.Write((uint)payload.Length); bw.Write((uint)payload.Length);
                bw.Write((ushort)name.Length); bw.Write((ushort)0);
                bw.Write(name); bw.Write(payload);
                uint cdOff=(uint)ms.Position;
                bw.Write(0x02014b50u); bw.Write((ushort)20); bw.Write((ushort)20); bw.Write((ushort)0);
                bw.Write((ushort)0); bw.Write((ushort)0); bw.Write((ushort)0); bw.Write(crc);
                bw.Write((uint)payload.Length); bw.Write((uint)payload.Length);
                bw.Write((ushort)name.Length); bw.Write((ushort)0); bw.Write((ushort)0);
                bw.Write((ushort)0); bw.Write((ushort)0); bw.Write(0u); bw.Write(0u);
                bw.Write(name);
                uint cdSize=(uint)ms.Position-cdOff;
                bw.Write(0x06054b50u); bw.Write((ushort)0); bw.Write((ushort)0);
                bw.Write((ushort)1); bw.Write((ushort)1); bw.Write(cdSize); bw.Write(cdOff); bw.Write((ushort)0);
                return ms.ToArray();
            }
        }

        static byte[] BuildValidSevenZip(byte[] packedPayload, byte[] nextHeader, byte minorVersion = 0x04)
        {
            byte[] full=new byte[32+packedPayload.Length+nextHeader.Length];
            full[0]=0x37; full[1]=0x7A; full[2]=0xBC; full[3]=0xAF; full[4]=0x27; full[5]=0x1C;
            full[6]=0x00; full[7]=minorVersion;
            ulong nextOff=(ulong)packedPayload.Length, nextSize=(ulong)nextHeader.Length;
            W.WriteUInt32LE(full,12,(uint)(nextOff & 0xFFFFFFFFUL));
            W.WriteUInt32LE(full,16,(uint)(nextOff >> 32));
            W.WriteUInt32LE(full,20,(uint)(nextSize & 0xFFFFFFFFUL));
            W.WriteUInt32LE(full,24,(uint)(nextSize >> 32));
            W.WriteUInt32LE(full,28,P.ComputeCrc32(nextHeader,0,nextHeader.Length));
            W.WriteUInt32LE(full,8,P.ComputeCrc32(full,12,20));
            Buffer.BlockCopy(packedPayload,0,full,32,packedPayload.Length);
            Buffer.BlockCopy(nextHeader,0,full,32+packedPayload.Length,nextHeader.Length);
            return full;
        }

        static void FirstPasteThreeScenarios()
        {
            byte[] archive=BuildValidStoreZip("report.txt",Encoding.UTF8.GetBytes("SNAPDECK_FIRST_PASTE_ARCHIVE_2026"));

            // Scenario A (Local Host pre-probe): plain Ctrl starts single-pass direct materialize before V -> single read receives 1, duplicates 0.
            // Also verifies zero-gap Ctrl+V (before STA finishes) truthfully yields received=0, duplicates=0, UI trigger <5ms, and new copy cancels cleanly.
            Test("first-paste scenario A host pre-probe: Ctrl-lead single read & zero-gap boundary",delegate {
                F.SetCloudPcGuestOverrideForTest(false);
                string work=Path.Combine(root,"fp-host-preprobe");
                string fgName="Weixin.exe";
                int staStarts=0;
                long gen=0;
                Task<RemoteVirtualFileDispatchResult> active=null;
                Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                uint seq=W.Seq;
                W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{
                    new MockVirtualFileSpec { Descriptor=Desc("pkg.zip",archive.Length), Bytes=archive, StreamMaxChunk=16384 }
                });
                var coord=new LocalHostRemoteFileCoordinator(()=>true,()=>true,()=>false,()=>W.Seq,()=>P.HasIncomingRemoteVirtualFile(),()=>fgName,
                    ms=>{},()=>{},()=>{ Interlocked.Increment(ref gen); },
                    (s,t)=>{
                        staStarts++;
                        long g=Interlocked.Increment(ref gen);
                        active=F.DispatchRemoteVirtualFileStaAsync(false,()=>Interlocked.Read(ref gen)!=g || W.Seq!=s,
                            null,5000,3000,work,true,true,false,false,null,s);
                        return g;
                    });

                // A1: Ctrl down before passive probe completes -> direct materialize starts without passive probe or 200ms dwell
                Stopwatch uiSw=Stopwatch.StartNew();
                bool started=coord.TryStartDirectMaterialize(seq,fgName);
                uiSw.Stop();
                Check(started && staStarts==1 && coord.IsMaterializing && uiSw.ElapsedMilliseconds<50,"direct start slow or failed");
                // Re-triggering (e.g. PasteChord) while in-flight must NEVER start a duplicate download
                Check(coord.TryStartDirectMaterialize(seq,fgName) && staStarts==1,"duplicate host materialize");
                var d=active.GetAwaiter().GetResult();
                Check(d.Kind==RemoteVirtualFileKind.MaterializedFiles && d.FileResult.Handled,"host materialize failed");
                uint writtenSeq;
                var wst=F.WriteDropFilesToClipboardWithStatus(Window,d.FileResult.LocalFilePaths,seq,out writtenSeq,()=>coord.ValidatePreWriteTarget(seq));
                coord.OnMaterializeCompleted(seq,Interlocked.Read(ref gen),wst==ClipboardWriteStatus.Success);
                Check(wst==ClipboardWriteStatus.Success && W.EmptyCalls==1,"host HDROP write count="+W.EmptyCalls);
                // Target app presses V and reads CF_HDROP ONCE -> received=1, duplicate=0
                var pasted=ReadFileDropOnce();
                Check(pasted.Count==1 && File.ReadAllBytes(pasted[0]).SequenceEqual(archive),"A1 single read count="+pasted.Count);
                d.FileResult.Discard();

                // A2: Zero-gap Ctrl+V while STA is still running (chunk blocked) -> synchronous single read MUST see 0 files (honest boundary), 0 duplicates
                W.Reset();
                Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                uint seq2=W.Seq;
                using(var entered=new ManualResetEventSlim(false))
                using(var release=new ManualResetEventSlim(false))
                {
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{
                        new MockVirtualFileSpec { Descriptor=Desc("pkg.zip",archive.Length), Bytes=archive, StreamMaxChunk=16,
                            OnStreamChunkRead=idx=>{ if(idx==1){ entered.Set(); release.Wait(3000); } } }
                    });
                    staStarts=0; active=null;
                    Check(coord.TryStartDirectMaterialize(seq2,fgName) && staStarts==1,"A2 start failed");
                    Check(entered.Wait(3000),"A2 STA did not reach stream");
                    var immediateRead=ReadFileDropOnce();
                    Check(immediateRead.Count==0 && W.EmptyCalls==0 && staStarts==1,"A2 immediate read unexpectedly got files or duplicated");
                    // New copy during flight cancels & cleans temp without overwriting new copy
                    Put(N.CF_UNICODETEXT,Text);
                    release.Set();
                    var cancelled=active.GetAwaiter().GetResult();
                    Check(cancelled.Kind==RemoteVirtualFileKind.Cancelled && W.EmptyCalls==0 &&
                        !Directory.EnumerateDirectories(work).Any() && Has(N.CF_UNICODETEXT,Text),"A2 new copy overwritten or leaked");
                }
            });

            // Scenario B (Guest pre-probe): plain Ctrl immediately dispatches before 120ms debounce -> single read receives 1, duplicates 0.
            Test("first-paste scenario B guest pre-probe: Ctrl-lead single read & zero-gap boundary",delegate {
                F.SetCloudPcGuestOverrideForTest(true);
                try
                {
                    string work=Path.Combine(root,"fp-guest-preprobe");
                    Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                    uint seq=W.Seq;
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{
                        new MockVirtualFileSpec { Descriptor=Desc("pkg.zip",archive.Length), Bytes=archive, StreamMaxChunk=16384 }
                    });
                    Stopwatch uiSw=Stopwatch.StartNew();
                    var task=F.DispatchRemoteVirtualFileStaAsync(false,()=>W.Seq!=seq,null,5000,3000,work,true,false,true,false,null,seq);
                    uiSw.Stop();
                    Check(uiSw.ElapsedMilliseconds<50,"guest dispatch blocked caller");
                    var d=task.GetAwaiter().GetResult();
                    Check(d.Kind==RemoteVirtualFileKind.MaterializedFiles && d.FileResult.Handled,"guest materialize failed");
                    uint writtenSeq;
                    var wst=F.WriteDropFilesToClipboardWithStatus(Window,d.FileResult.LocalFilePaths,seq,out writtenSeq);
                    Check(wst==ClipboardWriteStatus.Success && W.EmptyCalls==1,"guest HDROP write failed");
                    var pasted=ReadFileDropOnce();
                    Check(pasted.Count==1 && File.ReadAllBytes(pasted[0]).SequenceEqual(archive),"B1 guest single read count="+pasted.Count);
                    d.FileResult.Discard();

                    // B2: Zero-gap Ctrl+V before Guest STA finishes -> single read sees 0, new copy cancels without overwrite
                    W.Reset();
                    Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                    uint seq2=W.Seq;
                    using(var entered=new ManualResetEventSlim(false))
                    using(var release=new ManualResetEventSlim(false))
                    {
                        W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{
                            new MockVirtualFileSpec { Descriptor=Desc("pkg.zip",archive.Length), Bytes=archive, StreamMaxChunk=16,
                                OnStreamChunkRead=idx=>{ if(idx==1){ entered.Set(); release.Wait(3000); } } }
                        });
                        var t2=F.DispatchRemoteVirtualFileStaAsync(false,()=>W.Seq!=seq2,null,5000,3000,work,true,false,true,false,null,seq2);
                        Check(entered.Wait(3000),"B2 guest stream did not enter");
                        Check(ReadFileDropOnce().Count==0 && W.EmptyCalls==0,"B2 immediate read got premature files");
                        Put(N.CF_UNICODETEXT,Text);
                        release.Set();
                        var res2=t2.GetAwaiter().GetResult();
                        Check(res2.Kind==RemoteVirtualFileKind.Cancelled && W.EmptyCalls==0 &&
                            !Directory.EnumerateDirectories(work).Any() && Has(N.CF_UNICODETEXT,Text),"B2 cancel leaked or overwrote");
                    }
                }
                finally { F.SetCloudPcGuestOverrideForTest(false); }
            });

            // Scenario C (Host first chunk in-flight): first chunk blocked via ManualResetEventSlim -> single read gets 0, 0 duplicates,
            // clean single write after arrival, and clean cancel+preserve-pending on Explorer switch.
            Test("first-paste scenario C host first-chunk in-flight: honest 0 first read, 0 dup, Explorer cancel",delegate {
                F.SetCloudPcGuestOverrideForTest(false);
                string work=Path.Combine(root,"fp-host-inflight");
                string fgName="Weixin.exe";
                int staStarts=0, cancels=0;
                long gen=0;
                Task<RemoteVirtualFileDispatchResult> active=null;
                Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                uint seq=W.Seq;
                using(var chunk1Entered=new ManualResetEventSlim(false))
                using(var releaseChunk1=new ManualResetEventSlim(false))
                {
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{
                        new MockVirtualFileSpec { Descriptor=Desc("pkg.zip",archive.Length), Bytes=archive, StreamMaxChunk=16,
                            OnStreamChunkRead=idx=>{ if(idx==1){ chunk1Entered.Set(); releaseChunk1.Wait(3000); } } }
                    });
                    var coord=new LocalHostRemoteFileCoordinator(()=>true,()=>true,()=>false,()=>W.Seq,()=>P.HasIncomingRemoteVirtualFile(),()=>fgName,
                        ms=>{},()=>{},()=>{ cancels++; Interlocked.Increment(ref gen); },
                        (s,t)=>{
                            staStarts++;
                            long g=Interlocked.Increment(ref gen);
                            active=F.DispatchRemoteVirtualFileStaAsync(false,()=>Interlocked.Read(ref gen)!=g || W.Seq!=s,
                                null,5000,3000,work,true,true,false,false,null,s);
                            return g;
                        });
                    Check(coord.TryStartDirectMaterialize(seq,fgName) && chunk1Entered.Wait(3000),"C1 chunk1 not reached");
                    // Press Ctrl+V while chunk 1 is still in-flight
                    coord.OnPasteIntentInTarget();
                    Check(staStarts==1,"C1 duplicate download started on paste while in-flight");
                    // Single read on first paste truthfully sees 0 files because first chunk hasn't returned
                    Check(ReadFileDropOnce().Count==0 && W.EmptyCalls==0,"C1 unexpected files before chunk1");
                    // Release chunk 1 -> single clean HDROP write, 0 duplicates
                    releaseChunk1.Set();
                    var done=active.GetAwaiter().GetResult();
                    Check(done.Kind==RemoteVirtualFileKind.MaterializedFiles && done.FileResult.Handled,"C1 completion failed");
                    uint outSeq;
                    var st=F.WriteDropFilesToClipboardWithStatus(Window,done.FileResult.LocalFilePaths,seq,out outSeq,()=>coord.ValidatePreWriteTarget(seq));
                    coord.OnMaterializeCompleted(seq,Interlocked.Read(ref gen),st==ClipboardWriteStatus.Success);
                    Check(st==ClipboardWriteStatus.Success && W.EmptyCalls==1 && ReadFileDropOnce().Count==1,"C1 post-ready write failed");
                    done.FileResult.Discard();
                }

                // C2: Switch to Explorer while chunk 1 is in-flight -> immediate cancel, temp cleaned, pending preserved, 0 EmptyClipboard
                W.Reset();
                Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                uint seqC2=W.Seq;
                using(var chunk1Entered=new ManualResetEventSlim(false))
                using(var releaseChunk1=new ManualResetEventSlim(false))
                {
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{
                        new MockVirtualFileSpec { Descriptor=Desc("pkg.zip",archive.Length), Bytes=archive, StreamMaxChunk=16,
                            OnStreamChunkRead=idx=>{ if(idx==1){ chunk1Entered.Set(); releaseChunk1.Wait(3000); } } }
                    });
                    staStarts=0; cancels=0; active=null;
                    var coord2=new LocalHostRemoteFileCoordinator(()=>true,()=>true,()=>false,()=>W.Seq,()=>P.HasIncomingRemoteVirtualFile(),()=>fgName,
                        ms=>{},()=>{},()=>{ cancels++; Interlocked.Increment(ref gen); },
                        (s,t)=>{
                            staStarts++;
                            long g=Interlocked.Increment(ref gen);
                            active=F.DispatchRemoteVirtualFileStaAsync(false,()=>Interlocked.Read(ref gen)!=g || W.Seq!=s,
                                null,5000,3000,work,true,true,false,false,null,s);
                            return g;
                        });
                    Check(coord2.TryStartDirectMaterialize(seqC2,fgName) && chunk1Entered.Wait(3000),"C2 chunk1 not reached");
                    fgName="explorer.exe";
                    coord2.OnForegroundChanged(fgName);
                    releaseChunk1.Set();
                    var resC2=active.GetAwaiter().GetResult();
                    Check(cancels==1 && resC2.Kind==RemoteVirtualFileKind.Cancelled && coord2.PendingSeq==seqC2 &&
                        !coord2.IsMaterializing && W.EmptyCalls==0 && !Directory.EnumerateDirectories(work).Any(),"C2 explorer cancel failed");
                }

                // C3: New copy while chunk 1 is in-flight -> cancels cleanly, temp deleted, new copy preserved, 0 EmptyClipboard
                W.Reset();
                fgName="Weixin.exe";
                Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                uint seqC3=W.Seq;
                using(var chunk1Entered=new ManualResetEventSlim(false))
                using(var releaseChunk1=new ManualResetEventSlim(false))
                {
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{
                        new MockVirtualFileSpec { Descriptor=Desc("pkg.zip",archive.Length), Bytes=archive, StreamMaxChunk=16,
                            OnStreamChunkRead=idx=>{ if(idx==1){ chunk1Entered.Set(); releaseChunk1.Wait(3000); } } }
                    });
                    active=null;
                    var coord3=new LocalHostRemoteFileCoordinator(()=>true,()=>true,()=>false,()=>W.Seq,()=>P.HasIncomingRemoteVirtualFile(),()=>fgName,
                        ms=>{},()=>{},()=>{ Interlocked.Increment(ref gen); },
                        (s,t)=>{
                            long g=Interlocked.Increment(ref gen);
                            active=F.DispatchRemoteVirtualFileStaAsync(false,()=>Interlocked.Read(ref gen)!=g || W.Seq!=s,
                                null,5000,3000,work,true,true,false,false,null,s);
                            return g;
                        });
                    Check(coord3.TryStartDirectMaterialize(seqC3,fgName) && chunk1Entered.Wait(3000),"C3 chunk1 not reached");
                    Put(N.CF_UNICODETEXT,Text); // new copy arrives mid-transfer!
                    releaseChunk1.Set();
                    var resC3=active.GetAwaiter().GetResult();
                    Check(resC3.Kind==RemoteVirtualFileKind.Cancelled && W.EmptyCalls==0 &&
                        !Directory.EnumerateDirectories(work).Any() && Has(N.CF_UNICODETEXT,Text),"C3 new copy overwritten or temp leaked");
                }
            });
        }

        static void HGlobalUnderReportAndMixedBatchBoundaries()
        {
            byte[] irregularPad = { 0x13, 0x87, 0x42, 0x00, 0xFF };
            byte[] valid7z03 = BuildValidSevenZip(Encoding.ASCII.GetBytes("7Z_PACKED_DATA_PAYLOAD_2026"), Encoding.ASCII.GetBytes("7Z_END_HDR"), 0x03);
            byte[] valid7z04 = BuildValidSevenZip(Encoding.ASCII.GetBytes("7Z_PACKED_DATA_PAYLOAD_2026"), Encoding.ASCII.GetBytes("7Z_END_HDR"), 0x04);
            byte[] badStart7z = (byte[])valid7z03.Clone(); badStart7z[8] ^= 1;
            byte[] badNext7z = (byte[])valid7z03.Clone(); badNext7z[badNext7z.Length - 1] ^= 1;
            byte[] trunc7z = valid7z03.Take(20).ToArray();
            byte[] non7zMagicPrefix = new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0x1D, 0x20, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 };

            // Defect 2: Legitimate irregular heap padding & non-zero empty placeholders MUST succeed without shape guessing,
            // while >64B overrun, missing FD_FILESIZE, and dual-medium IStream conflicts remain strictly rejected.
            foreach(string mode in new[]{
                "legit-pad-CC", "legit-pad-4141", "legit-pad-irregular", "legit-pad-zero17", "legit-pad-over65",
                "empty-pad-00", "empty-pad-CC", "empty-pad-41", "empty-pad-FFFF", "empty-pad-irregular",
                "opaque-under17to15-hglobal-only", "opaque-under17to15-dual-stream",
                "opaque-under1to0-hglobal-only", "opaque-under1to0-dual-stream",
                "non7z-magic-non0x-version"})
            {
                Test("HGLOBAL slack boundary "+mode,delegate {
                    byte[] body;
                    byte[] block;
                    int declared;
                    bool dual=mode.EndsWith("dual-stream");
                    if(mode=="legit-pad-CC") { body=Encoding.ASCII.GetBytes("valid-file-1234"); block=body.Concat(new byte[]{0xCC}).ToArray(); declared=15; }
                    else if(mode=="legit-pad-4141") { body=Encoding.ASCII.GetBytes("valid-file-1234"); block=body.Concat(new byte[]{0x41,0x41}).ToArray(); declared=15; }
                    else if(mode=="legit-pad-irregular") { body=Encoding.ASCII.GetBytes("valid-file-1234"); block=body.Concat(irregularPad).ToArray(); declared=15; }
                    else if(mode=="legit-pad-zero17") { body=Encoding.ASCII.GetBytes("valid-file-1234"); block=body.Concat(new byte[17]).ToArray(); declared=15; }
                    else if(mode=="legit-pad-over65") { body=Encoding.ASCII.GetBytes("valid-file-1234"); block=body.Concat(new byte[65]).ToArray(); declared=15; }
                    else if(mode=="empty-pad-00") { body=new byte[0]; block=new byte[]{0x00}; declared=0; }
                    else if(mode=="empty-pad-CC") { body=new byte[0]; block=new byte[]{0xCC}; declared=0; }
                    else if(mode=="empty-pad-41") { body=new byte[0]; block=new byte[]{0x41}; declared=0; }
                    else if(mode=="empty-pad-FFFF") { body=new byte[0]; block=new byte[]{0xFF,0xFF}; declared=0; }
                    else if(mode=="empty-pad-irregular") { body=new byte[0]; block=irregularPad; declared=0; }
                    else if(mode.StartsWith("opaque-under17to15")) { body=Encoding.ASCII.GetBytes("valid-file-123456"); block=body; declared=15; }
                    else if(mode.StartsWith("opaque-under1to0")) { body=new byte[]{0x41}; block=body; declared=0; }
                    else { body=non7zMagicPrefix; block=non7zMagicPrefix.Concat(irregularPad).ToArray(); declared=non7zMagicPrefix.Length; }

                    Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                    uint origSeq=W.Seq;
                    int blocksBefore=W.OwnedBlocks;
                    var desc=Desc("sample.bin",declared);
                    W.DataObjectGetDataDelegate get=delegate(IntPtr obj,ref W.RawFormatEtc fmt,out W.RawStgMedium med){
                        med=new W.RawStgMedium();
                        if(fmt.lindex<0)return unchecked((int)0x80040068);
                        if(fmt.tymed==W.TYMED_ISTREAM)
                        {
                            if(!dual) return unchecked((int)0x80040069);
                            var stream=new MockStreamingSource(body,0,4,null);
                            med.tymed=W.TYMED_ISTREAM;
                            med.unionmember=Marshal.GetComInterfaceForObject(stream,typeof(System.Runtime.InteropServices.ComTypes.IStream));
                            return 0;
                        }
                        med.tymed=W.TYMED_HGLOBAL;
                        med.unionmember=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)block.Length);
                        var p=W.GlobalLock(med.unionmember);
                        try{Marshal.Copy(block,0,p,block.Length);}finally{W.GlobalUnlock(med.unionmember);}
                        return 0;
                    };
                    var result=(RemoteFileMaterializeResult)Materialize.Invoke(null,new object[]{IntPtr.Zero,get,
                        new List<RemoteVirtualFileDescriptor>{desc},null,null,Stopwatch.StartNew(),5000,Path.Combine(root,"hglobal-d2"),false});
                    Check(W.OwnedBlocks==blocksBefore && W.Seq==origSeq && W.EmptyCalls==0 && Has(P.CF_FILEDESCRIPTORW,Original),"original clipboard disturbed or handle leaked");
                    if(mode=="legit-pad-over65" || dual)
                    {
                        string expectErr=dual?"istream-overrun":"hglobal-overrun";
                        Check(!result.Handled && !Directory.Exists(result.BatchDir) && result.Error.StartsWith(expectErr),
                            "expected "+expectErr+" got "+(result.Error??"handled"));
                    }
                    else
                    {
                        byte[] expectBytes=body.Take(declared).ToArray();
                        W.Reset();
                        Check(result.Handled && result.UsedDeclaredLength && ReadBatch(result).Single().SequenceEqual(expectBytes),
                            "declared-length compatibility failed for "+mode+": "+(result.Error??"mismatch"));
                    }
                });
            }

            // Defect 3: Three-state 7z header probe (NotSevenZip / Valid / InvalidHeader)
            foreach(string mode in new[]{
                "valid7z-v03-irregular-pad", "valid7z-v04-irregular-pad",
                "under7z-2b", "under7z-8b", "over7z-8b", "over7z-16b",
                "bad-start-crc-over8-only", "bad-start-crc-exact-only", "bad-start-crc-pad-only",
                "bad-next-crc-over8-only", "bad-next-crc-exact-only", "bad-next-crc-pad-only",
                "truncated-7z-header-only",
                "bad-start-crc-over8-dual", "bad-next-crc-exact-dual"})
            {
                Test("7z three-state probe "+mode,delegate {
                    byte[] body;
                    byte[] block;
                    int declared;
                    bool dual=mode.EndsWith("-dual");
                    if(mode=="valid7z-v03-irregular-pad") { body=valid7z03; block=valid7z03.Concat(irregularPad).ToArray(); declared=valid7z03.Length; }
                    else if(mode=="valid7z-v04-irregular-pad") { body=valid7z04; block=valid7z04.Concat(irregularPad).ToArray(); declared=valid7z04.Length; }
                    else if(mode=="under7z-2b") { body=valid7z03; block=valid7z03; declared=valid7z03.Length-2; }
                    else if(mode=="under7z-8b") { body=valid7z03; block=valid7z03; declared=valid7z03.Length-8; }
                    else if(mode=="over7z-8b") { body=valid7z03; block=valid7z03.Concat(new byte[8]).ToArray(); declared=valid7z03.Length+8; }
                    else if(mode=="over7z-16b") { body=valid7z04; block=valid7z04.Concat(new byte[16]).ToArray(); declared=valid7z04.Length+16; }
                    else if(mode.StartsWith("bad-start-crc-over8")) { body=badStart7z; block=badStart7z.Concat(new byte[8]).ToArray(); declared=badStart7z.Length+8; }
                    else if(mode=="bad-start-crc-exact-only") { body=badStart7z; block=badStart7z; declared=badStart7z.Length; }
                    else if(mode=="bad-start-crc-pad-only") { body=badStart7z; block=badStart7z.Concat(irregularPad).ToArray(); declared=badStart7z.Length; }
                    else if(mode=="bad-next-crc-over8-only") { body=badNext7z; block=badNext7z.Concat(new byte[8]).ToArray(); declared=badNext7z.Length+8; }
                    else if(mode.StartsWith("bad-next-crc-exact")) { body=badNext7z; block=badNext7z; declared=badNext7z.Length; }
                    else if(mode=="bad-next-crc-pad-only") { body=badNext7z; block=badNext7z.Concat(irregularPad).ToArray(); declared=badNext7z.Length; }
                    else { body=trunc7z; block=trunc7z; declared=trunc7z.Length; }

                    Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                    uint origSeq=W.Seq;
                    int blocksBefore=W.OwnedBlocks;
                    var desc=Desc("archive.7z",declared);
                    W.DataObjectGetDataDelegate get=delegate(IntPtr obj,ref W.RawFormatEtc fmt,out W.RawStgMedium med){
                        med=new W.RawStgMedium();
                        if(fmt.lindex<0)return unchecked((int)0x80040068);
                        if(fmt.tymed==W.TYMED_ISTREAM)
                        {
                            if(!dual) return unchecked((int)0x80040069);
                            var stream=new MockStreamingSource(body,0,16,null);
                            med.tymed=W.TYMED_ISTREAM;
                            med.unionmember=Marshal.GetComInterfaceForObject(stream,typeof(System.Runtime.InteropServices.ComTypes.IStream));
                            return 0;
                        }
                        med.tymed=W.TYMED_HGLOBAL;
                        med.unionmember=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)block.Length);
                        var p=W.GlobalLock(med.unionmember);
                        try{Marshal.Copy(block,0,p,block.Length);}finally{W.GlobalUnlock(med.unionmember);}
                        return 0;
                    };
                    var result=(RemoteFileMaterializeResult)Materialize.Invoke(null,new object[]{IntPtr.Zero,get,
                        new List<RemoteVirtualFileDescriptor>{desc},null,null,Stopwatch.StartNew(),5000,Path.Combine(root,"hglobal-d3"),false});
                    Check(W.OwnedBlocks==blocksBefore && W.Seq==origSeq && W.EmptyCalls==0 && Has(P.CF_FILEDESCRIPTORW,Original),"original clipboard disturbed or handle leaked");

                    if(mode.StartsWith("valid7z") || mode=="bad-next-crc-exact-dual")
                    {
                        W.Reset();
                        Check(result.Handled && !result.UsedDeclaredLength && ReadBatch(result).Single().SequenceEqual(body),
                            "valid 7z or dual-stream exact failed: "+(result.Error??"wrong bytes"));
                    }
                    else
                    {
                        string expectErr=mode.StartsWith("under7z")?"hglobal-overrun":
                            mode.StartsWith("over7z")?"hglobal-truncated":
                            mode=="bad-start-crc-over8-dual"?"istream-truncated":"hglobal-invalid-7z-header";
                        Check(!result.Handled && !Directory.Exists(result.BatchDir) && result.Error.StartsWith(expectErr),
                            "expected "+expectErr+" got "+(result.Error??"handled"));
                    }
                });
            }

            // Defect 2: Legitimate 4-file mixed batch with irregular non-uniform heap padding MUST deliver 4/4 exact
            Test("HGLOBAL-only legal 4-file mixed batch with irregular non-uniform padding succeeds 4/4",delegate {
                byte[] zip=BuildValidStoreZip("a.txt",Encoding.UTF8.GetBytes("MIXED_ZIP_OK"));
                byte[] sz=valid7z03;
                byte[] txt=Encoding.ASCII.GetBytes("valid-file-1234");
                byte[] bin=Encoding.ASCII.GetBytes("valid-file-1234");
                byte[][] payloads={ zip, sz, txt, bin };
                byte[][] blocks={
                    zip.Concat(irregularPad).ToArray(),
                    sz.Concat(irregularPad).ToArray(),
                    txt.Concat(irregularPad).ToArray(),
                    bin.Concat(new byte[]{0x00}).ToArray()
                };
                var descs=new List<RemoteVirtualFileDescriptor>{
                    Desc("a.zip",zip.Length), Desc("b.7z",sz.Length), Desc("c.txt",txt.Length), Desc("d.bin",bin.Length)
                };
                W.DataObjectGetDataDelegate get=delegate(IntPtr obj,ref W.RawFormatEtc fmt,out W.RawStgMedium med){
                    med=new W.RawStgMedium();
                    if(fmt.lindex<0)return unchecked((int)0x80040068);
                    if(fmt.tymed==W.TYMED_ISTREAM)return unchecked((int)0x80040069);
                    byte[] blk=blocks[fmt.lindex];
                    med.tymed=W.TYMED_HGLOBAL;
                    med.unionmember=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)blk.Length);
                    var p=W.GlobalLock(med.unionmember);
                    try{Marshal.Copy(blk,0,p,blk.Length);}finally{W.GlobalUnlock(med.unionmember);}
                    return 0;
                };
                var r=(RemoteFileMaterializeResult)Materialize.Invoke(null,new object[]{IntPtr.Zero,get,descs,null,null,
                    Stopwatch.StartNew(),5000,Path.Combine(root,"mixed-legal-irregular"),false});
                Check(r.Handled && r.UsedDeclaredLength,"legal irregular mixed batch failed: "+(r.Error??"null"));
                byte[][] saved=ReadBatch(r);
                Check(saved.Length==4 && saved.Zip(payloads,(a,b)=>a.SequenceEqual(b)).All(x=>x),"mixed batch bytes mismatch");
            });

            // Defect 3: Mixed batch containing ONE corrupted 7z member MUST atomically reject entire batch & preserve original
            Test("HGLOBAL-only mixed batch atomically rejects corrupted 7z member",delegate {
                byte[] zip=BuildValidStoreZip("a.txt",Encoding.UTF8.GetBytes("MIXED_ZIP_OK"));
                byte[] txt=Encoding.ASCII.GetBytes("valid-file-1234");
                byte[][] blocks={ zip.Concat(irregularPad).ToArray(), badNext7z.Concat(irregularPad).ToArray(), txt.Concat(new byte[]{0}).ToArray() };
                var descs=new List<RemoteVirtualFileDescriptor>{ Desc("a.zip",zip.Length), Desc("b.7z",badNext7z.Length), Desc("c.txt",txt.Length) };
                Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                W.DataObjectGetDataDelegate get=delegate(IntPtr obj,ref W.RawFormatEtc fmt,out W.RawStgMedium med){
                    med=new W.RawStgMedium();
                    if(fmt.lindex<0)return unchecked((int)0x80040068);
                    if(fmt.tymed==W.TYMED_ISTREAM)return unchecked((int)0x80040069);
                    byte[] blk=blocks[fmt.lindex];
                    med.tymed=W.TYMED_HGLOBAL;
                    med.unionmember=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)blk.Length);
                    var p=W.GlobalLock(med.unionmember);
                    try{Marshal.Copy(blk,0,p,blk.Length);}finally{W.GlobalUnlock(med.unionmember);}
                    return 0;
                };
                string work=Path.Combine(root,"mixed-crc-bad");
                var r=(RemoteFileMaterializeResult)Materialize.Invoke(null,new object[]{IntPtr.Zero,get,descs,null,null,
                    Stopwatch.StartNew(),5000,work,false});
                Check(!r.Handled && r.Error=="hglobal-invalid-7z-header" && !Directory.Exists(r.BatchDir) &&
                    W.EmptyCalls==0 && Has(P.CF_FILEDESCRIPTORW,Original),"mixed batch did not reject bad 7z atomically");
            });

            // Real Windows ole32 CClipDataObject lindex=0/-1 fallback, split-index HGLOBAL+IStream, and error retention
            byte[] zipExact=BuildValidStoreZip("report.txt",Encoding.UTF8.GetBytes("OLE32_FALLBACK_ZIP_2026"));
            byte[] zipLong8=BuildValidStoreZip("report.txt",Encoding.UTF8.GetBytes("OLE32_FALLBACK_ZIP_2026_12345678"));
            byte[] zipShort=zipExact.Take(zipExact.Length-16).ToArray();
            byte[] zipOverrun=zipExact.Concat(new byte[128]).ToArray();
            foreach(string mode in new[]{
                "ole32-hglobal0-pad64", "ole32-hglobal0-short", "ole32-hglobal0-longzip8",
                "hglobal-neg1-pad64",
                "split-hglobal0-istream-neg1-exact", "split-hglobal0-istream-neg1-overrun",
                "split-hglobal-neg1-istream0-exact", "split-hglobal-neg1-istream0-overrun",
                "matched0-bad-data-retained", "matched-neg1-bad-data-retained",
                "matched0-busy-retained", "fallback-neg1-busy-retained", "initial-bad-data-retained"})
            {
                Test("ole32 lindex & error retention: "+mode,delegate {
                    var desc=Desc("pkg.zip",zipExact.Length);
                    int blocksBefore=W.OwnedBlocks;
                    W.DataObjectGetDataDelegate get=delegate(IntPtr obj,ref W.RawFormatEtc fmt,out W.RawStgMedium med){
                        med=new W.RawStgMedium();
                        if(mode=="initial-bad-data-retained") return unchecked((int)0x800401D3);
                        bool wantH=(fmt.tymed & W.TYMED_HGLOBAL)!=0;
                        bool wantS=(fmt.tymed & W.TYMED_ISTREAM)!=0;

                        if(mode.StartsWith("ole32-hglobal0-"))
                        {
                            if(fmt.lindex==0 && wantH)
                            {
                                byte[] blk=mode=="ole32-hglobal0-pad64"?zipExact.Concat(new byte[64]).ToArray():
                                    mode=="ole32-hglobal0-short"?zipShort:zipLong8;
                                med.tymed=W.TYMED_HGLOBAL;
                                med.unionmember=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)blk.Length);
                                var p=W.GlobalLock(med.unionmember);
                                try{Marshal.Copy(blk,0,p,blk.Length);}finally{W.GlobalUnlock(med.unionmember);}
                                return 0;
                            }
                            if(fmt.lindex==0) return unchecked((int)0x80040064); // ole32 CClipDataObject DV_E_FORMATETC
                            return unchecked((int)0x800401D3); // ole32 CClipDataObject CLIPBRD_E_BAD_DATA on lindex=-1
                        }
                        if(mode=="hglobal-neg1-pad64")
                        {
                            if(fmt.lindex==0) return unchecked((int)0x80040064);
                            if(wantH)
                            {
                                byte[] blk=zipExact.Concat(new byte[64]).ToArray();
                                med.tymed=W.TYMED_HGLOBAL;
                                med.unionmember=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)blk.Length);
                                var p=W.GlobalLock(med.unionmember);
                                try{Marshal.Copy(blk,0,p,blk.Length);}finally{W.GlobalUnlock(med.unionmember);}
                                return 0;
                            }
                            return unchecked((int)0x80040069); // DV_E_TYMED
                        }
                        if(mode.StartsWith("split-hglobal0-istream-neg1-"))
                        {
                            if(fmt.lindex==0 && wantH)
                            {
                                byte[] blk=zipExact.Concat(new byte[16]).ToArray();
                                med.tymed=W.TYMED_HGLOBAL;
                                med.unionmember=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)blk.Length);
                                var p=W.GlobalLock(med.unionmember);
                                try{Marshal.Copy(blk,0,p,blk.Length);}finally{W.GlobalUnlock(med.unionmember);}
                                return 0;
                            }
                            if(fmt.lindex==0) return unchecked((int)0x80040064);
                            if(fmt.lindex==-1 && wantS)
                            {
                                var stm=new MockStreamingSource(mode.EndsWith("overrun")?zipOverrun:zipExact,0,16,null);
                                med.tymed=W.TYMED_ISTREAM;
                                med.unionmember=Marshal.GetComInterfaceForObject(stm,typeof(System.Runtime.InteropServices.ComTypes.IStream));
                                return 0;
                            }
                            return unchecked((int)0x80040069);
                        }
                        if(mode.StartsWith("split-hglobal-neg1-istream0-"))
                        {
                            if(fmt.lindex==0 && wantS)
                            {
                                var stm=new MockStreamingSource(mode.EndsWith("overrun")?zipOverrun:zipExact,0,16,null);
                                med.tymed=W.TYMED_ISTREAM;
                                med.unionmember=Marshal.GetComInterfaceForObject(stm,typeof(System.Runtime.InteropServices.ComTypes.IStream));
                                return 0;
                            }
                            if(fmt.lindex==-1 && wantH)
                            {
                                byte[] blk=zipExact.Concat(new byte[16]).ToArray();
                                med.tymed=W.TYMED_HGLOBAL;
                                med.unionmember=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)blk.Length);
                                var p=W.GlobalLock(med.unionmember);
                                try{Marshal.Copy(blk,0,p,blk.Length);}finally{W.GlobalUnlock(med.unionmember);}
                                return 0;
                            }
                            return unchecked((int)0x80040069);
                        }
                        // Genuine error retention cases
                        int hIdx=mode=="matched-neg1-bad-data-retained"?-1:0;
                        if(fmt.lindex==hIdx && wantH)
                        {
                            byte[] blk=zipExact.Concat(new byte[16]).ToArray();
                            med.tymed=W.TYMED_HGLOBAL;
                            med.unionmember=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)blk.Length);
                            var p=W.GlobalLock(med.unionmember);
                            try{Marshal.Copy(blk,0,p,blk.Length);}finally{W.GlobalUnlock(med.unionmember);}
                            return 0;
                        }
                        if(mode=="matched0-bad-data-retained" && fmt.lindex==0) return unchecked((int)0x800401D3);
                        if(mode=="matched-neg1-bad-data-retained") return fmt.lindex==-1 ? unchecked((int)0x800401D3) : unchecked((int)0x80040064);
                        if(mode=="matched0-busy-retained" && fmt.lindex==0) return unchecked((int)0x800401D0);
                        if(mode=="fallback-neg1-busy-retained") return fmt.lindex==0 ? unchecked((int)0x80040064) : unchecked((int)0x800401D0);
                        return unchecked((int)0x80040068);
                    };
                    var args=new object[]{IntPtr.Zero,get,new List<RemoteVirtualFileDescriptor>{desc},null,null,
                        Stopwatch.StartNew(),5000,Path.Combine(root,"ole32-"+mode),false};
                    var r=(RemoteFileMaterializeResult)Materialize.Invoke(null,args);
                    bool shouldRetry=(bool)args[8];
                    Check(W.OwnedBlocks==blocksBefore,"HGLOBAL leaked in "+mode);

                    if(mode=="ole32-hglobal0-pad64" || mode=="hglobal-neg1-pad64" ||
                       mode=="split-hglobal0-istream-neg1-exact" || mode=="split-hglobal-neg1-istream0-exact")
                    {
                        bool expectDeclared=false; // valid ZIP structure proves exact end even without stream
                        Check(r.Handled && r.UsedDeclaredLength==expectDeclared &&
                            ReadBatch(r).Single().SequenceEqual(zipExact),"expected exact zip for "+mode+" got "+(r.Error??"mismatch"));
                    }
                    else
                    {
                        Check(!r.Handled && !Directory.Exists(r.BatchDir),"expected failure & cleanup for "+mode);
                        if(mode=="ole32-hglobal0-short") Check(r.Error.StartsWith("hglobal-truncated("),"short err="+r.Error);
                        else if(mode=="ole32-hglobal0-longzip8") Check(r.Error.StartsWith("hglobal-overrun("),"overrun err="+r.Error);
                        else if(mode.EndsWith("overrun")) Check(r.Error.StartsWith("istream-overrun("),"stream overrun err="+r.Error);
                        else if(mode=="initial-bad-data-retained") Check(r.Error=="GetData_FileContents[0](0x800401D3)" && !shouldRetry,"initial err="+r.Error);
                        else if(mode.Contains("bad-data")) Check(r.Error=="GetData_IStream[0](0x800401D3)" && !shouldRetry,"bad-data err="+r.Error);
                        else if(mode.Contains("busy")) Check(r.Error=="GetData_IStream[0](0x800401D0)" && shouldRetry,"busy err="+r.Error+" retry="+shouldRetry);
                    }
                });
            }
        }

        static void Files()
        {
            FirstPasteThreeScenarios();
            HGlobalUnderReportAndMixedBatchBoundaries();
            FilePublicationBoundaries();
            Test("verified bounce paths follow descriptor order, not sort order",delegate {
                string work=Path.Combine(root,"ordered");
                string[] names = { "z.txt", "a.txt" };
                var paths=names.Select(x=>Path.Combine(root,x)).ToArray();
                var candidates=new List<F.LocalOutgoingPathExpectation>();
                var specs=new List<MockVirtualFileSpec>();
                for(int i=0;i<names.Length;i++)
                {
                    byte[] b=Encoding.UTF8.GetBytes(names[i]);
                    File.WriteAllBytes(paths[i],b);
                    candidates.Add(new F.LocalOutgoingPathExpectation {FileName=names[i],FullPath=paths[i],Size=b.Length});
                    specs.Add(new MockVirtualFileSpec {Descriptor=Desc(names[i],b.Length),Bytes=b});
                }
                candidates.Reverse();
                W.Source=new MockMultiFileDataObject(specs);
                var d=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,work,true,true,false,false,candidates).Result;
                Check(d.Kind==RemoteVirtualFileKind.MaterializedFiles && d.FileResult.RecoveredFromLocalBounce &&
                    d.FileResult.LocalFilePaths.SequenceEqual(paths) && !Directory.EnumerateDirectories(work).Any(),"paths no longer line up with descriptors");
            });
            Test("short B then three busy OLE reads cannot recover local A", delegate {
                string work=Path.Combine(root,"short-b"), local=Path.Combine(root,"equal.bin");
                File.WriteAllBytes(local,new byte[8192]);
                var candidates=new[]{new F.LocalOutgoingPathExpectation { FileName="equal.bin", FullPath=local, Size=8192 }};
                W.Source=FileSource(Enumerable.Repeat((byte)71,4096).ToArray(), i=>W.Source=null);
                var d=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,work,true,true,false,false,candidates).Result;
                Check(W.OleGets==4 && d.Kind==RemoteVirtualFileKind.Failed && d.Error.Contains("istream-truncated") &&
                    d.Error.Contains("800401D0") && !Directory.EnumerateDirectories(work).Any(),"fallback delivered wrong file or leaked the batch");
            });
            Test("guest locked sender has no digest, equal-sized B delivered exactly",delegate {
                string path=Path.Combine(root,"equal.bin");
                File.WriteAllBytes(path,new byte[8192]);
                var bytes=Enumerable.Repeat((byte)82,8192).ToArray();
                using(var held=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                {
                    F.RecordLocalOutgoingFiles(new[]{new FileFingerprintItem { FileName="equal.bin", HasSize=true, Size=8192, PendingHashSourcePath=path }});
                    W.Source=FileSource(bytes);
                    var d=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,Path.Combine(root,"missing-sha"),true,false,true).Result;
                    Check(d.Kind==RemoteVirtualFileKind.MaterializedFiles && ReadBatch(d.FileResult).Single().SequenceEqual(bytes),"unverified echo suppressed new B");
                }
            });
            foreach (bool replaced in new[]{false,true})
            {
                bool replace=replaced;
                Test(replace ? "same owner, A changed to B before WM never follows" : "render-only bump follows same IDataObject", delegate {
                    string work=Path.Combine(root,"seq-"+replace);
                    W.Owner=Window;
                    Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                    var b=FileSource(new byte[8192]);
                    bool bumped=false;
                    var a=FileSource(Enumerable.Repeat((byte)63,8192).ToArray(), delegate(int i) {
                        if (i!=1) return;
                        if (replace) W.Source=b;
                        if (!replace && bumped) return;
                        bumped=true;
                        W.Seq++;
                    });
                    W.Source=a;
                    var d=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,work,true).Result;
                    if (replace)
                        Check(d.Kind==RemoteVirtualFileKind.Cancelled && !d.DelayedRenderSeqFollowed &&
                            W.Source==b && W.EmptyCalls==0 && !Directory.EnumerateDirectories(work).Any(),"A followed replacement B");
                    else
                    {
                        Check(d.Kind==RemoteVirtualFileKind.MaterializedFiles && d.DelayedRenderSeqFollowed &&
                            d.ObservedSequenceAfterRead==W.Seq && File.ReadAllBytes(d.FileResult.LocalFilePaths.Single()).All(x=>x==63),"original render was discarded");
                        F.SafeDeleteDirectory(d.FileResult.BatchDir);
                    }
                });
            }
            foreach (string mutation in new[]{"host","guest","rename","during-proof"})
            {
                Test("same mutable IDataObject changed before WM: "+mutation, delegate {
                    W.Owner=Window;
                    Put(P.CF_FILEDESCRIPTORW,Original); Put(P.CF_FILECONTENTS,Original);
                    bool guest=mutation=="guest";
                    string work=Path.Combine(root,"mutable-"+mutation);
                    var b=Enumerable.Repeat((byte)74,8192).ToArray();
                    var spec=new MockVirtualFileSpec { Descriptor=Desc("same.bin",8192), Bytes=new byte[8192], StreamMaxChunk=4096 };
                    int started=0;
                    spec.OnStreamChunkRead=delegate(int chunk) {
                        if (chunk!=1) return;
                        W.Seq++;
                        if (++started==1 && mutation=="during-proof") return;
                        if (mutation=="rename") spec.Descriptor.RawFileName="new.bin";
                        else spec.Bytes=b;
                        spec.OnStreamChunkRead=null;
                    };
                    var source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{spec});
                    W.Source=source;
                    var old=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,work,true,!guest,guest,false,null,W.Seq).Result;
                    Check(old.Kind==RemoteVirtualFileKind.Cancelled && !old.DelayedRenderSeqFollowed && W.Source==source &&
                        W.EmptyCalls==0 && !Directory.EnumerateDirectories(work).Any(),"stale A accepted or batch leaked");
                    var fresh=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,work,true,!guest,guest,false,null,W.Seq).Result;
                    Check(fresh.Kind==RemoteVirtualFileKind.MaterializedFiles &&
                        Path.GetFileName(fresh.FileResult.LocalFilePaths.Single())==spec.Descriptor.RawFileName &&
                        File.ReadAllBytes(fresh.FileResult.LocalFilePaths.Single()).SequenceEqual(spec.Bytes),"new notification lost");
                    fresh.FileResult.Discard();
                });
            }
            Test("file channel holds next copy until prior STA actually releases",delegate {
                W.Owner=Window;
                using (var entered=new ManualResetEventSlim(false))
                using (var release=new ManualResetEventSlim(false))
                {
                    string work=Path.Combine(root,"sta-serial");
                    int cancelled=0;
                    W.Source=FileSource(new byte[8192], chunk=>{ if (chunk==1) {entered.Set(); release.Wait(3000);} });
                    var first=F.DispatchRemoteVirtualFileStaAsync(false,()=>Volatile.Read(ref cancelled)!=0,null,
                        4000,3000,work,true,false,true,false,null,W.Seq);
                    Check(entered.Wait(2000),"first read timed out");
                    Interlocked.Exchange(ref cancelled,1);
                    ++W.Seq;
                    var bytes=Enumerable.Repeat((byte)33,8192).ToArray();
                    W.Source=FileSource(bytes,null);
                    var next=F.DispatchRemoteVirtualFileStaAsync(false,null,null,4000,3000,work,true,false,true,false,null,W.Seq);
                    bool overlapped=next.Wait(150) || W.OleGets!=1;
                    release.Set();
                    Check(!overlapped && first.Result.Kind==RemoteVirtualFileKind.Cancelled &&
                        next.Result.Kind==RemoteVirtualFileKind.MaterializedFiles &&
                        File.ReadAllBytes(next.Result.FileResult.LocalFilePaths.Single()).SequenceEqual(bytes),"concurrent or stale read");
                    next.Result.FileResult.Discard();
                }
            });
            foreach (string mode in new[]{"owner","sequence","descriptor","pause","medium","twice"})
            {
                Test("stalled transfer releases the channel and rejects stale data: "+mode, delegate {
                    W.Owner=Window;
                    string work=Path.Combine(root,"stalled-"+mode);
                    int reads=0, cancelled=0, overlap=0, active=0;
                    var spec=new MockVirtualFileSpec { Descriptor=Desc("B.docx",8192), Bytes=new byte[8192], StreamMaxChunk=4096 };
                    spec.OnStreamChunkRead=delegate(int chunk) {
                        if (chunk!=1) return;
                        if (Interlocked.Increment(ref active)!=1) Interlocked.Increment(ref overlap);
                        int attempt=Interlocked.Increment(ref reads);
                        if (attempt==1 || mode=="twice") Thread.Sleep(430);
                        if (mode=="owner") W.Owner=(IntPtr)991;
                        if (mode=="sequence") ++W.Seq;
                        if (mode=="descriptor") spec.Descriptor.RawFileName="C.docx";
                        if (mode=="pause") Interlocked.Exchange(ref cancelled,1);
                        if (mode=="medium") spec.UseHGlobal=true;
                        Interlocked.Decrement(ref active);
                    };
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{spec});
                    var result=F.DispatchRemoteVirtualFileStaAsync(false,()=>Volatile.Read(ref cancelled)!=0,
                        null,5000,150,work,true,false,true,false,null,W.Seq).Result;
                    if (mode=="twice")
                        Check(reads==2 && result.Kind==RemoteVirtualFileKind.Failed && result.Error.StartsWith("chunk-stall-timeout-"),
                            "stalled channel retry unbounded or not retried: "+reads);
                    else if (mode=="medium")
                        Check(W.OleGets==2 && result.Kind==RemoteVirtualFileKind.Failed && result.Error=="istream-unavailable-after-error",
                            "stream failure downgraded to HGLOBAL");
                    else Check(reads==1 && result.Kind==RemoteVirtualFileKind.Cancelled,"invalidated attempt retried: "+reads);
                    Check(SpinWait.SpinUntil(()=> Volatile.Read(ref active)==0 && !Directory.EnumerateDirectories(work).Any(),3000)
                        && overlap==0 && W.EmptyCalls==0,"overlapping read or stale batch");
                });
            }
            Test("delayed WeChat A behind B needs identical bytes and expires",delegate {
                DateTime now=DateTime.UtcNow;
                var a=Desc("A.pptx",20);
                a.HasWriteTime=true; a.WriteTimeUtc=now.AddSeconds(32);
                string sha=new string('a',64);
                foreach (string name in new[]{"A.pptx","B.docx"})
                    F.RecordWeChatOutgoingFiles(new[]{new FileFingerprintItem { FileName=name, Size=20, HasSize=true,
                        HasWriteTime=true, WriteTimeUtc=now, ContentSha256=sha }},now);
                string reason;
                Func<int,string,bool> match=(age,digest)=>F.ShouldSuppressEchoWithContentHashes(new[]{a},new long[]{20},
                    new[]{digest},out reason,now.AddSeconds(age),false,true);
                Check(match(32,sha) && !match(33,null) && !match(34,new string('b',64)) && !match(181,sha),
                    "blocked edited file or lost late return");
            });
            Test("host file warnings are silent until paste and only shown once",delegate {
                string fgName="explorer"; int notices=0;
                var coord=new LocalHostRemoteFileCoordinator(()=>true,()=>true,()=>false,()=>W.Seq,()=>true,()=>fgName,
                    ms=>{},()=>{},()=>{},null,onSkippedNotice:(r,n)=>notices++);
                coord.RegisterSkippedNotice(W.Seq,"contains-directory","folder",fgName);
                coord.OnForegroundChanged(fgName="Weixin");
                coord.OnDwellTimerElapsed();
                Check(!coord.IsDwelling && notices==0,"foreground change alone prompted");
                coord.OnPasteIntentInTarget();
                coord.OnPasteIntentInTarget();
                Check(notices==1,"lost or duplicate warning");
            });
            foreach (string mode in new[]{"swap","delete","cancel","success"})
            {
                Test("verified local echo pins only first attempt: "+mode,delegate {
                    string work=Path.Combine(root,"bounce-"+mode), path=Path.Combine(root,"equal.bin");
                    byte[] incoming=Enumerable.Repeat((byte)63,8192).ToArray();
                    File.WriteAllBytes(path,incoming);
                    var candidates=new[]{new F.LocalOutgoingPathExpectation {FileName="equal.bin",FullPath=path,Size=incoming.Length}};
                    W.Source=FileSource(incoming);
                    var d=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,work,true,true,false,false,candidates,W.Seq).Result;
                    var r=d.FileResult;
                    try
                    {
                        Check(r.RecoveredFromLocalBounce && r.LocalFilePaths.Single()==path,"valid path not recovered");
                        bool protectedUntilWrite=false;
                        try { using (File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)) {} }
                        catch (IOException) { protectedUntilWrite=true; }
                        Check(protectedUntilWrite,"source could change between hash and publication");
                        if (mode=="cancel") r.Discard();
                        else
                        {
                            uint written;
                            W.Busy=mode!="success";
                            var st=F.WriteDropFilesToClipboardWithStatus(Window,r.LocalFilePaths,W.Seq,out written,()=>true);
                            r.FinishBounceAttempt(st==ClipboardWriteStatus.Success);
                            Check(st==(W.Busy?ClipboardWriteStatus.ClipboardBusy:ClipboardWriteStatus.Success),"unexpected write status");
                        }
                        if (mode=="delete") File.Delete(path);
                        else File.WriteAllBytes(path,new byte[8192]);
                        if (W.Busy)
                            Check(!r.RecoveredFromLocalBounce && r.LocalFilePaths.Single()!=path &&
                                File.ReadAllBytes(r.LocalFilePaths.Single()).SequenceEqual(incoming),"retry references a changed or missing path");
                        else Check(!Directory.EnumerateDirectories(work).Any(),"echo snapshot not released");
                    }
                    finally { r.Discard(); }
                });
            }
            foreach (string mode in new[]{"empty-short","empty-zero","empty-pad","empty-unknown","text-tail","text-tail-dual","text-pad","binary-pad"})
            {
                Test("HGLOBAL declared boundary "+mode,delegate {
                    bool empty=mode.StartsWith("empty"), unknown=mode=="empty-unknown", dualTail=mode=="text-tail-dual";
                    byte[] data=empty ? new byte[22] : Encoding.UTF8.GetBytes("amount=12元");
                    if (empty) { data[0]=80; data[1]=75; data[2]=5; data[3]=6; }
                    bool ok=mode.EndsWith("pad") || unknown;
                    bool declaredTail=mode=="text-tail";
                    int declared=mode=="empty-zero"?0:mode=="empty-short"?21:(declaredTail||dualTail)?9:data.Length;
                    var desc=Desc(empty?"archive.zip":mode=="binary-pad"?"value.dat":"value.txt",declared);
                    if (unknown) { desc.HasFileSize=false; desc.Flags=F.FD_ATTRIBUTES; desc.ExpectedSize=0; }
                    string work=Path.Combine(root,"tail-"+mode);
                    if (dualTail)
                    {
                        W.DataObjectGetDataDelegate get=delegate(IntPtr obj,ref W.RawFormatEtc fmt,out W.RawStgMedium med) {
                            if (fmt.tymed==W.TYMED_ISTREAM)
                            {
                                var stream=new MockStreamingSource(data,0,4,null);
                                med=new W.RawStgMedium {tymed=W.TYMED_ISTREAM,
                                    unionmember=Marshal.GetComInterfaceForObject(stream,typeof(System.Runtime.InteropServices.ComTypes.IStream))};
                            }
                            else
                            {
                                IntPtr h=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)data.Length);
                                IntPtr p=W.GlobalLock(h);
                                try { Marshal.Copy(data,0,p,data.Length); } finally { W.GlobalUnlock(h); }
                                med=new W.RawStgMedium {tymed=W.TYMED_HGLOBAL,unionmember=h};
                            }
                            return 0;
                        };
                        var r=(RemoteFileMaterializeResult)Materialize.Invoke(null,new object[]{IntPtr.Zero,get,
                            new List<RemoteVirtualFileDescriptor>{desc},null,null,Stopwatch.StartNew(),5000,work,false});
                        Check(!r.Handled && r.Error.StartsWith("istream-overrun") && !Directory.Exists(r.BatchDir),"dual stream accepted short declared text tail");
                        return;
                    }
                    var spec=new MockVirtualFileSpec {Descriptor=desc,Bytes=data,UseHGlobal=true,HGlobalExtraPaddingBytes=ok?16:0};
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{spec});
                    var d=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,work,true).Result;
                    if (ok) Check(d.Kind==RemoteVirtualFileKind.MaterializedFiles &&
                        ReadBatch(d.FileResult).Single().SequenceEqual(data),"padding was copied or a valid file was lost");
                    else if (declaredTail) Check(d.Kind==RemoteVirtualFileKind.MaterializedFiles &&
                        d.FileResult.UsedDeclaredLength &&
                        ReadBatch(d.FileResult).Single().SequenceEqual(data.Take(9).ToArray()),"unstructured HGLOBAL declared compatibility or truncation-risk flag missing");
                    else Check(d.Kind==RemoteVirtualFileKind.Failed &&
                        d.Error.StartsWith("hglobal-overrun") &&
                        !Directory.EnumerateDirectories(work).Any(),"ZIP structural conflict published or leaked");
                });
            }
            foreach (bool overlong in new[]{false,true})
            {
                Test("ambiguous binary tail is resolved only by checked stream EOF: "+overlong,delegate {
                    byte[] full={0,1,2,3,4,5};
                    var descriptors=new List<RemoteVirtualFileDescriptor>{Desc("data.bin",5)};
                    int requests=0;
                    W.DataObjectGetDataDelegate get=delegate(IntPtr obj,ref W.RawFormatEtc fmt,out W.RawStgMedium med) {
                        requests++;
                        if (fmt.tymed==W.TYMED_ISTREAM)
                        {
                            var stream=new MockStreamingSource(overlong?full:full.Take(5).ToArray(),0,4,null);
                            med=new W.RawStgMedium {tymed=W.TYMED_ISTREAM,
                                unionmember=Marshal.GetComInterfaceForObject(stream,typeof(System.Runtime.InteropServices.ComTypes.IStream))};
                        }
                        else
                        {
                            IntPtr h=W.GlobalAlloc(W.GMEM_MOVEABLE,(UIntPtr)full.Length);
                            IntPtr p=W.GlobalLock(h);
                            try { Marshal.Copy(full,0,p,full.Length); } finally { W.GlobalUnlock(h); }
                            med=new W.RawStgMedium {tymed=W.TYMED_HGLOBAL,unionmember=h};
                        }
                        return 0;
                    };
                    var r=(RemoteFileMaterializeResult)Materialize.Invoke(null,new object[]{IntPtr.Zero,get,descriptors,null,null,
                        Stopwatch.StartNew(),60000,Path.Combine(root,"fallback"),false});
                    Check(requests==2 && W.OwnedBlocks==0,"missing independent stream check");
                    if (overlong) Check(!r.Handled && r.Error.StartsWith("istream-overrun") && !Directory.Exists(r.BatchDir),"stream overrun published");
                    else Check(ReadBatch(r).Single().SequenceEqual(full.Take(5)),"valid stream dropped");
                });
            }
            Test("128/129 files, exact 100 MiB and +1, directory rejected",delegate {
                var batch=Enumerable.Range(0,128).Select(i=>Desc("sample"+i,0)).ToList();
                string why; long size; batch[0].ExpectedSize=F.MaxBatchTotalBytes;
                Check(F.ParseFileGroupDescriptorW(F.BuildFileGroupDescriptorW(batch),out why).Count==128 &&
                    F.ValidateDescriptorsForMaterialization(batch,out why,out size) && size==F.MaxBatchTotalBytes,"exact limit");
                batch[1].ExpectedSize=1;
                Check(!F.ValidateDescriptorsForMaterialization(batch,out why,out size),"exceeded total");
                batch[1].ExpectedSize=0; batch.Add(Desc("extra",0));
                Check(F.ParseFileGroupDescriptorW(F.BuildFileGroupDescriptorW(batch),out why)==null &&
                    !F.ValidateDescriptorsForMaterialization(batch,out why,out size),"129 files");
                Check(!F.ValidateDescriptorsForMaterialization(new[]{Desc("folder/file",10)},out why,out size),"subdirectory");
            });
            Test("cancel during multi-block write and next 3-file delivery",delegate {
                byte[][] input = { Original, ZipLike(512*1024+8), new byte[0] };
                int calls=0;
                var r = Transfer(input,()=>++calls==5);
                Check(r.Cancelled && !Directory.Exists(r.BatchDir) && W.OwnedBlocks==0,"cancelled batch leaked");
                var output = ReadBatch(Transfer(input,null));
                Check(output.Length==3 && input.Zip(output,(a,b)=>a.SequenceEqual(b)).All(x=>x),"round-trip bytes");
            });
            Test("guest delayed replay needs complete matching content and expires", delegate {
                DateTime now = DateTime.UtcNow; string reason;
                var a = Desc("sample.xlsx", 14009);
                var b = Desc("report.bin", 19);
                a.HasWriteTime = b.HasWriteTime = true;
                a.WriteTimeUtc = b.WriteTimeUtc = now;
                var sizes = new long[] {14009, 19};
                var hashes = new[] {new string('a',64), new string('b',64)};
                F.RecordMaterializedRemoteFiles(new[]{a,b}, sizes, hashes, now);
                a.WriteTimeUtc = now.AddMilliseconds(24523);
                b.WriteTimeUtc = now.AddSeconds(25);
                Func<string[],int,bool> suppress = (sha,sec) =>
                    F.ShouldSuppressEchoWithContentHashes(new[]{a,b}, sizes, sha, out reason, now.AddSeconds(sec), false, true);
                Check(suppress(hashes,25), "guest failed to catch delayed timestamp drift");
                Check(!suppress(new[]{hashes[0],null},26), "unverified second file swallowed");
                Check(!suppress(new[]{hashes[0],new string('c',64)},27), "changed second file swallowed");
                Check(!suppress(hashes,61), "duplicate extended the echo window");
            });
            foreach (bool replaced in new[] { false, true })
                Test("deferred outgoing digest follows original version, replaced=" + replaced, delegate {
                    string path=Path.Combine(root,"reused.bin");
                    File.WriteAllBytes(path,new byte[]{1,2,3,4});
                    var item=new FileFingerprintItem { FileName="reused.bin", HasSize=true, Size=4,
                        HasWriteTime=true, WriteTimeUtc=File.GetLastWriteTimeUtc(path), PendingHashSourcePath=path };
                    F.RecordLocalOutgoingFiles(new[]{item});
                    if (replaced)
                    {
                        File.WriteAllBytes(path,new byte[]{5,6,7,8});
                        File.SetLastWriteTimeUtc(path,item.WriteTimeUtc.AddSeconds(5));
                    }
                    string reason;
                    bool echo=F.ShouldSuppressEchoWithContentHashes(new[]{Desc("reused.bin",4)},new long[]{4},
                        new[]{F.TryComputeFileSha256Hex(path)},out reason,null,false,true);
                    Check(echo!=replaced,"hash from another version treated as original");
                });
            Test("guest outgoing timestamp drift needs verified digest, not just size", delegate {
                DateTime now = DateTime.UtcNow; string reason;
                var d = Desc("out.bin",4);
                d.HasWriteTime = true;
                d.WriteTimeUtc = now.AddMilliseconds(590);
                string hash = new string('a',64);
                var item = new FileFingerprintItem { FileName=d.RawFileName, HasSize=true, Size=4,
                    HasWriteTime=true, WriteTimeUtc=now };
                F.RecordLocalOutgoingFiles(new[]{item},now);
                Check(!F.ShouldSuppressEchoWithContentHashes(new[]{d},new long[]{4},new[]{hash},out reason,now.AddSeconds(1),false,true),
                    "missing digest treated as proof");
                item.ContentSha256 = hash;
                F.RecordLocalOutgoingFiles(new[]{item},now);
                Check(F.ShouldSuppressEchoWithContentHashes(new[]{d},new long[]{4},new[]{hash},out reason,now.AddSeconds(30),false,true),
                    "delayed outgoing replay");
                Check(!F.ShouldSuppressEchoWithContentHashes(new[]{d},new long[]{4},new[]{new string('b',64)},out reason,now.AddSeconds(31),false,true),
                    "new payload swallowed");
            });
            Test("host recovery publishes once, even with an exact local path candidate", delegate {
                string work=Path.Combine(root,"host-replay"), path=Path.Combine(root,"out.bin");
                byte[] bytes={1,2,3,4}; File.WriteAllBytes(path,bytes);
                F.RecordLocalOutgoingPathsForTest(new[]{path});
                var d = Desc("out.bin",bytes.Length);
                var candidates=F.TryMatchRecentOutgoingLocalPaths(new[]{d});
                Check(candidates!=null, "missing host candidate");
                for (int i=0;i<2;i++)
                {
                    ++W.Seq;
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec> {
                        new MockVirtualFileSpec { Descriptor=d, Bytes=bytes } });
                    var result=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,work,true,true,false,false,candidates,W.Seq).Result;
                    var batch=result.FileResult;
                    if (i==0)
                    {
                        Check(result.Kind==RemoteVirtualFileKind.MaterializedFiles && batch.RecoveredFromLocalBounce,"first recovery lost");
                        batch.UseIncomingSnapshot();
                        F.RecordMaterializedRemoteFiles(batch.Descriptors,batch.ActualFileSizes,batch.ActualFileSha256s);
                    }
                    else
                    {
                        Check(result.Kind==RemoteVirtualFileKind.MaterializedFiles && batch.AwaitPaste &&
                            !batch.RecoveredFromLocalBounce && batch.LocalFilePaths.Single()!=path &&
                            ReadBatch(batch).Single().SequenceEqual(bytes), "repeat must wait with fresh bytes");
                        batch.Discard();
                        Check(Directory.GetDirectories(work).Length==1,"repeat leaked or deleted the delivered batch");
                    }
                }
            });
            Test("outbound and materialized echoes expire",delegate {
                DateTime now = DateTime.UtcNow; string why;
                var d = new[]{Desc("a.txt",8)};
                F.RecordLocalOutgoingFiles(new[]{new FileFingerprintItem {FileName="a.txt",HasSize=true,Size=8}},now);
                Check(F.ShouldSuppressEcho(d,out why,now.AddSeconds(15),false,true) && !F.ShouldSuppressEcho(d,out why,now.AddSeconds(181),false,true),"3 min window");
                F.ResetEchoTrackingForTest();
                F.RecordMaterializedRemoteFiles(d,new long[]{8},now);
                Check(F.ShouldSuppressEcho(d,out why,now.AddSeconds(59),false,true) && !F.ShouldSuppressEcho(d,out why,now.AddSeconds(61),false,true),"60s window");
            });
            Test("host dwell cancel and resume, ignore late old completion",delegate {
                string name="explorer"; long gen=0; int cancel=0, delay=0;
                var c = new LocalHostRemoteFileCoordinator(()=>true,()=>true,()=>false,()=>W.Seq,()=>true,()=>name,
                    m=>delay=m, ()=>{},()=>cancel++, (s,t)=>++gen);
                c.RegisterPending(W.Seq,null,name);
                c.OnForegroundChanged(name="Weixin"); c.OnForegroundChanged(name="CloudDeck"); c.OnDwellTimerElapsed();
                Check(gen==0 && delay==200, "dwell gate");
                c.OnForegroundChanged(name="Weixin"); c.OnDwellTimerElapsed(); c.OnForegroundChanged(name="explorer");
                Check(cancel==1 && c.PendingSeq==W.Seq && !c.IsMaterializing,"cancellation");
                c.OnForegroundChanged(name="Weixin"); c.OnDwellTimerElapsed(); c.OnMaterializeCompleted(W.Seq,1,false);
                Check(c.IsMaterializing && gen==2, "stale completion");
                c.OnMaterializeCompleted(W.Seq,2,true);
                Check(c.PendingSeq==0 && !c.IsMaterializing,"unfinished");
            });
            Test("on-demand target validation under lock",delegate {
                int calls=0; uint seq;
                Check(!F.WriteDropFilesToClipboard(Window,new[]{Path.Combine(root,"a.txt")},W.Seq,out seq,()=>++calls==1)
                    && W.EmptyCalls==0 && calls==2,"target recheck");
            });
            Test("PPT unpack validates beforeEmptyCheck under clipboard lock",delegate {
                Put(P.CF_FILEDESCRIPTORW,Original);
                var pkt=new PptDecodedPacket {
                    IsBridgeFile=true, Kind=2, RemoteFileName="__tci_ppt_other_0.tclip", RawBytes=12,
                    Entries=new List<PptFormatPayload>{ new PptFormatPayload { FormatName="Art::GVML ClipFormat", Data=Encoding.UTF8.GetBytes("<gvml/>") } }
                };
                int calls=0;
                uint seq=W.Seq;
                var blocked=P.CompleteUnpackOnCallerThread(Window,pkt,Stopwatch.StartNew(),seq,()=>++calls==1);
                Check(!blocked.Handled && blocked.Error=="target-changed" && W.EmptyCalls==0 && calls==2 && Has(P.CF_FILEDESCRIPTORW,Original),
                    "PPT beforeEmptyCheck did not block under lock: err="+blocked.Error+" empty="+W.EmptyCalls+" calls="+calls);
                var ok=P.CompleteUnpackOnCallerThread(Window,pkt,Stopwatch.StartNew(),seq,null);
                Check(ok.Handled && W.EmptyCalls==1 && ok.NewSequence==W.Seq,"passive PPT unpack failed after target block");
            });
            Test("HDROP allocation failure preserves original and optional failure keeps delivered file", delegate {
                Put(P.CF_FILEDESCRIPTORW,Original); W.FailAlloc=1;
                uint seq;
                var files = new[]{Path.Combine(root,"a.txt")};
                Check(!F.WriteDropFilesToClipboard(Window,files,W.Seq,out seq) && W.EmptyCalls==0 && Has(P.CF_FILEDESCRIPTORW,Original),"emptied before allocation");
                W.FailSet=2;
                Check(F.WriteDropFilesToClipboard(Window,files,W.Seq,out seq) && W.IsClipboardFormatAvailable(N.CF_HDROP),"dropped accepted delivery");
            });
            Test("refused HDROP retains only failure sequence, never claims next copy",delegate {
                Put(P.CF_FILEDESCRIPTORW,Original);
                uint expected=W.Seq, observed=0, returned;
                W.FailSet=1;
                W.AtClose=()=>{observed=W.Seq; W.Owner=IntPtr.Zero; Put(N.CF_UNICODETEXT,Text);};
                var status=F.WriteDropFilesToClipboardWithStatus(Window,new[]{"file.txt"},expected,out returned);
                Check(status==ClipboardWriteStatus.Failed && observed!=expected && returned==observed && returned!=W.Seq &&
                    W.EmptyCalls==1 && !W.IsClipboardFormatAvailable(N.CF_HDROP) && Has(N.CF_UNICODETEXT,Text),"stale refusal or false success");
            });
            Test("file writer cannot report a newer copy under the same owner",delegate {
                uint written;
                W.AtClose=()=>{W.EmptyClipboard();Put(N.CF_UNICODETEXT,Text);};
                var status=F.WriteDropFilesToClipboardWithStatus(Window,new[]{"test.bin"},W.Seq,out written);
                Check(status==ClipboardWriteStatus.SequenceMismatch && written==0 && W.Owner==Window &&
                    Has(N.CF_UNICODETEXT,Text) && !W.IsClipboardFormatAvailable(N.CF_HDROP),"claimed another sequence");
            });
            Test("outbound HDROP cannot claim new text after close", delegate {
                W.AtClose=()=>{ W.Reset(); Put(N.CF_UNICODETEXT,Text); };
                uint seq;
                F.WriteDropFilesToClipboard(Window,new[]{Path.Combine(root,"synthetic.txt")},W.Seq,out seq);
                Check(seq!=W.Seq && Has(N.CF_UNICODETEXT,Text),"claimed external sequence");
            });
            Test("cache keeps newest two only and expires stale",delegate {
                DateTime now=DateTime.UtcNow;
                string dir=Path.Combine(root,"expiry");
                for(int i=0;i<4;i++){
                    string d=Directory.CreateDirectory(Path.Combine(dir,i.ToString())).FullName;
                    File.WriteAllBytes(Path.Combine(d,"x"),Original);
                    Directory.SetLastWriteTimeUtc(d,now.AddHours(-i));
                }
                Check(F.CleanupStaleDropCache(dir,now,16)==2 && Directory.Exists(Path.Combine(dir,"0")) && Directory.Exists(Path.Combine(dir,"1")),"wrong eviction");
            });
            Test("success arriving during cancellation grace period stays cancelled",delegate {
                var worker = new TaskCompletionSource<RemoteVirtualFileDispatchResult>();
                string orphan=Directory.CreateDirectory(Path.Combine(root,"cancel")).FullName;
                Action cancel=()=>worker.SetResult(new RemoteVirtualFileDispatchResult { Kind=RemoteVirtualFileKind.MaterializedFiles,
                    FileResult=new RemoteFileMaterializeResult { Handled=true,BatchDir=orphan } });
                var monitor=(Task<RemoteVirtualFileDispatchResult>)typeof(F).GetMethod("MonitorDispatchWithAdaptiveTimeoutAsync",Private)
                    .Invoke(null,new object[]{worker.Task,(Func<long>)(()=>DateTime.UtcNow.Ticks),(Func<bool>)(()=>true),cancel,(Func<bool>)(()=>true),null,5000,0});
                Check(monitor.GetAwaiter().GetResult().Kind==RemoteVirtualFileKind.Cancelled && !Directory.Exists(orphan),"cancelled batch returned as success");
            });
            Test("late successful delivery after timeout has no orphan files",delegate {
                var tcs = new TaskCompletionSource<RemoteVirtualFileDispatchResult>();
                bool cancelled=false;
                var monitor=(Task<RemoteVirtualFileDispatchResult>)typeof(F).GetMethod("MonitorDispatchWithAdaptiveTimeoutAsync",Private)
                    .Invoke(null,new object[] { tcs.Task,(Func<long>)(()=>DateTime.UtcNow.Ticks),(Func<bool>)(()=>true),(Action)(()=>cancelled=true),null,null,5,0 });
                var timeout=monitor.GetAwaiter().GetResult();
                Check(cancelled && timeout.Kind==RemoteVirtualFileKind.Failed,"no timeout");
                string orphan=Directory.CreateDirectory(Path.Combine(root,"late")).FullName;
                File.WriteAllBytes(Path.Combine(orphan,"pending.txt"),Original);
                tcs.SetResult(new RemoteVirtualFileDispatchResult { Kind=RemoteVirtualFileKind.MaterializedFiles,
                    FileResult=new RemoteFileMaterializeResult { Handled=true,BatchDir=orphan } });
                Check(!Directory.Exists(orphan), "timed-out worker left its batch");
            });
            foreach (int offset in new[] { 87822, 100, -1 })
            {
                Test("PPT stream starts at " + offset + " (-1 is sequential)", delegate {
                    byte[] data = new byte[87822];
                    new Random(3321).NextBytes(data);
                    var stream = new MockStreamingSource(data,0,4096,null);
                    if (offset >= 0) stream.Seek(offset,0,IntPtr.Zero);
                    else stream.Sequential = true;
                    IntPtr ptr = Marshal.GetComInterfaceForObject(stream,typeof(System.Runtime.InteropServices.ComTypes.IStream));
                    try {
                        byte[] read = (byte[])typeof(P).GetMethod("ReadAllFromComStream",Private)
                            .Invoke(null,new object[] {ptr,(long)data.Length,null});
                        Check(read.SequenceEqual(data),"missing PPT bytes");
                    }
                    finally { Marshal.Release(ptr); }
                });
                Test("virtual attachment starts at " + offset + " (-1 is sequential)", delegate {
                    byte[] bytes = new byte[87822];
                    new Random(3320).NextBytes(bytes);
                    var d = Desc("chat.docx",bytes.Length);
                    W.Source = new MockMultiFileDataObject(new List<MockVirtualFileSpec> {
                        new MockVirtualFileSpec {Descriptor=d, Bytes=bytes, StreamStart=offset, Sequential=offset<0} });
                    var result=F.DispatchRemoteVirtualFileStaAsync(false,null,null,5000,3000,root,true).Result;
                    Check(result.Kind == RemoteVirtualFileKind.MaterializedFiles &&
                        ReadBatch(result.FileResult).Single().SequenceEqual(bytes),"stream position: " + result.Error);
                });
            }
            Test("WeChat copy preserves actual bytes without a cloud session", delegate {
                F.SetCloudPcTransferSessionOverrideForTest(false);
                string dir=Directory.CreateDirectory(Path.Combine(root,"WeChat-source")).FullName;
                string work=Path.Combine(root,"WeChat-out");
                string path=Path.Combine(dir,"附件 01 (3).docx"), other=Path.Combine(dir,"空白.txt");
                byte[] data=ZipLike(87822);
                File.WriteAllBytes(path,data);
                File.WriteAllBytes(other,new byte[0]);
                Check(F.IsWeChatFileOwner("WeiXin.EXE") && F.IsWeChatFileOwner("WeChat") && F.IsWeChatFileOwner("WeChatAppEx") &&
                    !F.IsWeChatFileOwner("WeChatBackup") && !F.IsWeChatFileOwner("ElinkClipboard"),"source match");
                Check(!F.CreateShadowCopiesForLockedFiles(new[]{path},0,null,work).Created,"ordinary copy changed");
                var copy=F.CreateShadowCopiesForLockedFiles(new[]{path,other},0,null,work,true);
                Check(copy.Created && copy.FinalPaths.Count==2 && copy.CopiedBytes==data.Length &&
                    Path.GetFileName(copy.FinalPaths[0])==Path.GetFileName(path) && copy.FinalPaths[0]!=path, "not an independent copy");
                File.WriteAllText(path,"edit after copy");
                Check(File.ReadAllBytes(copy.FinalPaths[0]).SequenceEqual(data) && new FileInfo(copy.FinalPaths[1]).Length==0,
                    "source changed after publication");
                uint wrote;
                Check(F.WriteDropFilesToClipboard(Window,copy.FinalPaths,W.Seq,out wrote) && Has(N.CF_HDROP,F.BuildMultiDropFilesPayload(copy.FinalPaths)) &&
                    Has(F.CF_PREFERRED_DROPEFFECT,BitConverter.GetBytes(1u)), "missing Unicode HDROP or COPY effect");
            });
            Test("WeChat cut, folder, cache, missing, empty document and cancellation are atomic", delegate {
                string dir=Directory.CreateDirectory(Path.Combine(root,"WeChat-skip")).FullName;
                string work=Path.Combine(root,"WeChat-skip-out");
                string path=Path.Combine(dir,"doc.PDF"), text=Path.Combine(dir,"a.txt");
                File.WriteAllBytes(path,new byte[0]);
                File.WriteAllText(text,"hello");
                foreach (var item in new[]{dir,path,Path.Combine(dir,"missing"),Path.Combine(work,"cache"),@"\\server\share\a.txt"})
                    Check(!F.CreateShadowCopiesForLockedFiles(new[]{text,item},0,null,work,true).Created,"partial publish: "+item);
                Check(!F.CreateShadowCopiesForLockedFiles(new[]{text},F.DROPEFFECT_MOVE,null,work,true).Created &&
                    F.CreateShadowCopiesForLockedFiles(new[]{text},0,()=>true,work,true).Cancelled && !Directory.Exists(work), "cut/cancelled copy");
            });
            Test("a broken middle HDROP entry must not publish a partial selection",delegate {
                W.SetBytesToClipboard(N.CF_HDROP,F.BuildMultiDropFilesPayload(new[]{"one",new string('x',4097),"three"}));
                Check(W.ReadDropFilesFromHGlobal(W.GetClipboardData(N.CF_HDROP)).Count==0,"selection silently shortened");
            });
            foreach (uint effect in new uint[]{2,4,8})
            {
                Test("local copy rejects unreadable move or unsupported effect " + effect,delegate {
                    string path=Path.Combine(root,"effect.txt");
                    File.WriteAllText(path,"effect");
                    W.SetBytesToClipboard(N.CF_HDROP,W.BuildSingleDropFilesPayload(path));
                    W.SetBytesToClipboard(F.CF_PREFERRED_DROPEFFECT,BitConverter.GetBytes(effect));
                    if (effect==2) W.ReadFailure=F.CF_PREFERRED_DROPEFFECT;
                    List<string> paths; uint actual;
                    F.RecordLocalOutgoingClipboardFiles(Window,out paths,out actual);
                    Check(paths==null || (actual & F.DROPEFFECT_MOVE)!=0,"unsafe shadow enabled");
                });
            }
            Test("WeChat batch detects change to first document while reading second",delegate {
                string work=Path.Combine(root,"batch-change"), first=Path.Combine(root,"one.docx"), last=Path.Combine(root,"two.docx");
                File.WriteAllText(first,"old");
                File.WriteAllText(last,"last");
                bool changed=false;
                var result=F.CreateShadowCopiesForLockedFiles(new[]{first,last},0,delegate {
                    if (!changed && Directory.Exists(work) && Directory.GetFiles(work,"two.docx",SearchOption.AllDirectories).Length!=0)
                    {
                        File.WriteAllText(first,"replacement");
                        changed=true;
                    }
                    return false;
                },work,true);
                Check(changed && !result.Created && result.SkipReason=="source-changing" &&
                    Directory.GetDirectories(work).Length==0,"mixed versions delivered");
            });
            Test("long Unicode attachment names never split a surrogate pair",delegate {
                string name=F.SanitizeFileName(new string('a',154)+"📄资料.docx");
                Check(name.EndsWith(".docx") && Encoding.Unicode.GetString(Encoding.Unicode.GetBytes(name))==name,"broken Unicode name");
            });
            foreach (string mode in new[]{"up","down","retry","bad","late","change","no-peer","truncated","extra","cancel","cutover","same-name","empty","missing-size","traversal","folder","large"})
                Test("mapped link transfer "+mode,delegate { LinkTransfer(mode); });
            foreach (string mode in new[]{"ok","relock","save","replace","missing","cancel","mixed"})
            Test("recheck whole locked presentation "+mode,delegate {
                F.SetCloudPcTransferSessionOverrideForTest(true);
                string work=Path.Combine(root,"shadow-"+mode), file=Path.Combine(root,"open.pptx");
                string other=Path.Combine(root,"other.txt");
                byte[] data=ZipLike(3*1024*1024+43);
                File.WriteAllBytes(file,data);
                File.WriteAllText(other,"abc");
                var paths=new[]{file,other};
                using (var editor=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
                {
                    var copy=F.CreateShadowCopiesForLockedFiles(paths,1,null,work);
                    Check(copy.Created && copy.FinalPaths[1]==other && copy.FinalPaths[0]!=file,"wrong selection");
                    string snapshot=copy.FinalPaths[0];
                    if (mode=="save") { editor.WriteByte((byte)(data[0]^1)); editor.Flush(); }
                    if (mode=="replace") { data[0]^=1; File.WriteAllBytes(snapshot,data); }
                    if (mode=="missing") File.Delete(snapshot);
                    if (mode=="mixed") File.WriteAllText(other,"xyz");
                    using (var busy=mode=="relock"?new FileStream(snapshot,FileMode.Open,FileAccess.ReadWrite,FileShare.Read):null)
                        Check(F.CanTransferShadow(paths,copy,()=>mode=="cancel")==(mode=="ok"),"unsafe transfer: "+mode);
                }
                F.SafeDeleteDirectory(work);
            });
            Test("shadow cut bypass and cancellation cleans partial batch",delegate {
                F.SetCloudPcTransferSessionOverrideForTest(true);
                string work=Path.Combine(root,"shadow"), file=Path.Combine(root,"locked.bin");
                byte[] expected=ZipLike(300000); File.WriteAllBytes(file,expected);
                Check(F.CreateShadowCopiesForLockedFiles(new[]{file},F.DROPEFFECT_MOVE,null,work).Skipped,"cut shadowed");
                using (var hold = new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
                {
                    int n=0;
                    var cancelled=F.CreateShadowCopiesForLockedFiles(new[]{file},0,()=>++n>=6,work);
                    Check(cancelled.Cancelled && Directory.GetDirectories(work).Length==0,"partial batch left");
                    var copied=F.CreateShadowCopiesForLockedFiles(new[]{file},0,null,work);
                    Check(copied.Created && File.ReadAllBytes(copied.FinalPaths[0]).SequenceEqual(expected),"shadow not restored");
                }
            });
        }
        static void LinkTransfer(string mode)
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,"mapped-"+mode)).FullName;
            string stage=Directory.CreateDirectory(Path.Combine(dir,"channel")).FullName;
            string endpoint=Path.Combine(stage,Guid.NewGuid().ToString("N"));
            string received=Directory.CreateDirectory(Path.Combine(dir,"received")).FullName;
            byte[] a=new byte[3*1024*1024+43], b=new byte[mode=="empty"?0:777];
            new Random(334).NextBytes(a);
            new Random(336).NextBytes(b);
            string first=Path.Combine(dir,"材料 (4).bin");
            string second=Path.Combine(Directory.CreateDirectory(Path.Combine(dir,"other")).FullName,
                mode=="same-name"?Path.GetFileName(first):"second.txt");
            File.WriteAllBytes(first,a);
            File.WriteAllBytes(second,b);
            var list=new List<RemoteVirtualFileDescriptor>{Desc(Path.GetFileName(first),a.Length),Desc(Path.GetFileName(second),b.Length)};
            if (mode=="traversal") list[0].RawFileName=@"..\escape.bin";
            if (mode=="folder") {list[0].Flags=F.FD_ATTRIBUTES;list[0].FileAttributes=F.FILE_ATTRIBUTE_DIRECTORY;}
            if (mode=="missing-size") list[0].HasFileSize=false;
            if (mode=="large") list[0].ExpectedSize=F.MaxBatchTotalBytes;
            if (mode=="no-peer" || mode=="traversal" || mode=="folder" || mode=="missing-size" || mode=="large")
            {
                int touched=0;
                var skip=MappedFileTransfer.Receive(endpoint,false,list,()=>{touched++;return false;},()=>{},received,70);
                Check(skip==null && !Directory.EnumerateFiles(stage).Any() &&
                    (mode=="no-peer" || touched==0),"invalid descriptor requested data");
                return;
            }
            bool cloud=mode!="up";
            int stop=0,changed=0;
            Func<bool> stale=()=>Volatile.Read(ref stop)!=0;
            Action tamper=delegate {
                int pass=changed;
                if (pass>1 || (pass>0 && mode!="bad")) return;
                var done=Directory.GetFiles(stage,"*.done"+pass).FirstOrDefault();
                if (done==null) return;
                string path=Path.ChangeExtension(done,"data"+pass);
                if (mode=="cancel") {Interlocked.Exchange(ref stop,1); return;}
                if (mode=="retry" || mode=="bad" || mode=="change" || mode=="truncated" || mode=="extra")
                {
                    using (var data=new FileStream(path,FileMode.Open,FileAccess.Write,FileShare.None))
                    {
                        if(mode=="truncated") data.SetLength(data.Length-1);
                        else if(mode=="extra") data.SetLength(data.Length+1);
                        else data.WriteByte((byte)(a[0]^1));
                    }
                    if(mode=="change") File.WriteAllBytes(second,new byte[b.Length]);
                    changed++;
                }
            };
            using (var hold=new FileStream(first,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
            {
                var send=Task.Run(delegate {
                    if(mode=="late") Thread.Sleep(240);
                    return MappedFileTransfer.Send(endpoint,cloud,new[]{first,second},stale,2600);
                });
                if(mode=="cutover")
                {
                    var obsolete=MappedFileTransfer.Receive(endpoint,cloud,list,()=>false,()=>{},received,50);
                    Check(obsolete==null,"opposite direction consumed");
                }
                var got=MappedFileTransfer.Receive(endpoint,!cloud,list,stale,tamper,received,2600);
                Check(send.Wait(3000),"sender did not exit");
                if (mode=="bad" || mode=="change" || mode=="cancel")
                    Check(got!=null && got.Kind==(mode=="cancel"?RemoteVirtualFileKind.Cancelled:RemoteVirtualFileKind.Failed)
                        && (mode!="bad" || changed==2),"bad data published");
                else
                {
                    Check(send.Result && got!=null && got.Kind==RemoteVirtualFileKind.MaterializedFiles &&
                        got.FileResult.DirectTicket!=null && got.FileResult.LocalFilePaths.Distinct().Count()==2 &&
                        File.ReadAllBytes(got.FileResult.LocalFilePaths[0]).SequenceEqual(a) &&
                        File.ReadAllBytes(got.FileResult.LocalFilePaths[1]).SequenceEqual(b),"wrong file bytes or order");
                    if (mode=="retry" || mode=="truncated" || mode=="extra") Check(changed==1,"retry not exercised");
                    got.FileResult.Discard();
                }
            }
            Check(!Directory.GetFileSystemEntries(stage).Any() && !Directory.GetFileSystemEntries(received).Any(),"orphan request or file");
        }

        static string Grid(int rows,int cols)
        {
            var b = new StringBuilder("<table>");
            for (int r=0;r<rows;r++) {
                b.Append("<tr>");
                for(int c=0;c<cols;c++) b.Append("<td>").Append((r+c)%7).Append("</td>");
                b.Append("</tr>");
            }
            return b.Append("</table>").ToString();
        }
#if COMPARE
        internal static Probe.Job Workload(string name)
        {
            W.Reset();
            if (name=="text-gate-x10000")
            {
                Put(N.CF_UNICODETEXT,Text);
                return new Probe.Job(delegate {
                    string reason;
                    for(int i=0;i<10000;i++)
                        if (N.HasRemoteTextTableCandidate() || N.IsLocalSpreadsheetCopy("notepad","notepad") ||
                            N.ShouldSkipBeforeOpen(false,out reason)) throw new InvalidOperationException();
                    return BitConverter.GetBytes(W.OpenCalls);
                });
            }
            if (name=="file-3x")
            {
                byte[][] bytes={ ZipLike(524288),ZipLike(32768),new byte[0] };
                return new Probe.Job(()=>Transfer(bytes,null),o=>ReadBatch((RemoteFileMaterializeResult)o));
            }
            if (name=="ppt-zip-2MiB" || name=="ppt-deflate-256KiB")
            {
                bool zip=name=="ppt-zip-2MiB";
                var payload=zip ? Payload(Slide,ZipLike(2097152)) : Payload(Shape,new byte[262144]);
                payload.Add(new PptFormatPayload {FormatName=Theme, Data=Original});
                return new Probe.Job(delegate {
                    byte[] packet=EncodeBytes(zip?(byte)1:(byte)2,payload);
                    var decoded=DecodeBytes(packet);
                    return new byte[][] {packet,decoded[0].Data,decoded[1].Data};
                });
            }
            if (name=="tsv-80x12")
            {
                string tsv = string.Concat(Enumerable.Repeat("a\tb\tc\td\te\tf\tg\th\ti\tj\tk\tl\r\n",80));
                return new Probe.Job(()=>N.TryBuildHtmlFromTsv(tsv,false),o=>new[]{Encoding.UTF8.GetBytes((string)o)});
            }
            if (name=="project-20x8")
            {
                RenderResult img=FastGdiTableRenderer.RenderTableHtml(Grid(20,8),Settings,false);
                var snap = new ClipboardSnapshot();
                snap.Entries.Add(new ClipboardEntry { Format=Sheet, Data=Original });
                snap.Entries.Add(new ClipboardEntry { Format=N.CF_UNICODETEXT, Data=Text });
                return new Probe.Job(delegate {
                    uint seq;
                    Check(N.TryWriteProjectedClipboard(Window,snap,img.DibBytes,img.PngBytes,false,true,W.Seq,out seq)==ClipboardWriteStatus.Success,"pure");
                    Check(N.TryWriteProjectedClipboard(Window,snap,img.DibBytes,img.PngBytes,true,true,seq,out seq)==ClipboardWriteStatus.Success,"full");
                    return null;
                }, delegate {
                    byte[][] result = new[]{ W.TryReadClipboardHGlobalBytes(Sheet),W.TryReadClipboardHGlobalBytes(N.CF_UNICODETEXT),
                        W.TryReadClipboardHGlobalBytes(N.CF_DIB),W.TryReadClipboardHGlobalBytes(N.CF_PNG) };
                    W.Reset();
                    return result;
                });
            }
            string html;
            switch(name)
            {
                case "grid-8x6": html=Grid(8,6); break;
                case "grid-50x12": html=Grid(50,12); break;
                case "grid-mixed":
                    var mixed = new StringBuilder("<table>");
                    for(int i=0;i<40;i++) {
                        mixed.Append("<tr>");
                        for(int j=0;j<10;j++) {
                            mixed.Append(((i+j)%3==1)?"<td style='font-size:15px;font-weight:bold'>":"<td>");
                            if(j==1 || j==6) mixed.Append("分组<br>统计");
                            else if(j==3) mixed.Append("合计");
                            else mixed.Append(i*10+j);
                            mixed.Append("</td>");
                        }
                        mixed.Append("</tr>");
                    }
                    html=mixed.Append("</table>").ToString(); break;
                case "grid-partial-strike":
                    string rich = "<td>plain <s>same</s> <b>same</b></td>" +
                        "<td style='font-size:19px'><span style='text-decoration:underline line-through'>same</span> same</td>" +
                        "<td><i>same</i><br>same</td><td colspan='2'><del>same</del> " + new string('W',48) + "</td>";
                    html="<table>"+string.Concat(Enumerable.Repeat("<tr>"+rich+"</tr>",36))+"</table>"; break;
                case "grid-100x25": html=Grid(100,25); break;
                case "merge-100x25":
                    html="<table><tr><td rowspan='100' colspan='24'>first<br>last</td><td>0</td></tr>"+
                        string.Concat(Enumerable.Repeat("<tr><td>1</td></tr>",99))+"</table>"; break;
                case "span-overlimit":
                    html="<table><tr>"+string.Concat(Enumerable.Repeat("<td rowspan='200' colspan='100'>x</td>",4))+"</tr></table>"; break;
                default: throw new ArgumentException(name);
            }
            return new Probe.Job(()=>FastGdiTableRenderer.RenderTableHtml(html,Settings,false),delegate(object result) {
                RenderResult r=(RenderResult)result;
                if (name=="span-overlimit") { Check(r.Skipped && r.Reason.StartsWith("too-large"),"limit"); return new[]{new byte[]{1}}; }
                Check(!r.Skipped && r.DibBytes!=null,"skipped "+r.Reason);
                return new[]{r.DibBytes, r.PngBytes??new byte[0]};
            });
        }
#endif
        public static int Run()
        {
            root=Path.GetTempPath();
            if (!Path.GetFileName(root.TrimEnd('\\')).StartsWith("ClipProbe-")) throw new InvalidOperationException("temporary root required");
            image=FastGdiTableRenderer.RenderTableHtml(Grid(2,3),Settings,false);
            Tables(); Slides(); Files(); ConditionalWrites();
            return failed;
        }
    }
}
