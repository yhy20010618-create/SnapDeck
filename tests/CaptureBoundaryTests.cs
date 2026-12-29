#if SNAPDECK_TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TableClipImg
{
    // Load the -WithTests assembly in a fresh STA process and call RunCaptureBoundaries().
    // No Program.Main, actual desktop pixels, clipboard, input injection, visible UI, or network.
    internal static partial class SnapDeckSelfTests
    {
        private const BindingFlags PrivateMember = BindingFlags.NonPublic | BindingFlags.Instance;

        private static void RequireCapture(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException(detail);
        }

        private static object CallCapture(object obj, string method, params object[] args)
        {
            return obj.GetType().GetMethod(method, PrivateMember).Invoke(obj, args);
        }

        private static void SetCapture(object obj, string name, object value)
        {
            FieldInfo field = obj.GetType().GetField(name, PrivateMember);
            field.SetValue(obj, field.FieldType.IsEnum ? Enum.Parse(field.FieldType, value.ToString()) : value);
        }

        // Encode absolute row AND column numbers, including both borders. Repeating rows
        // are optional for ambiguity tests. A distinct fixed header/footer never moves.
        private static void FillCaptureRow(byte[] row, int n)
        {
            uint v = unchecked((uint)(n * 2654435761L + 17));
            for (int x = 0; x < row.Length; x += 3)
            {
                v ^= v << 13; v ^= v >> 17; v ^= v << 5;
                row[x] = (byte)v;
                row[x + 1] = (byte)(v >> 8);
                row[x + 2] = (byte)(v >> 16);
            }
            row[0] = (byte)n;
            row[1] = (byte)(n >> 8);
        }

        private static Bitmap CaptureFrame(int w, int h, int offset, int top = 0, int bottom = 0, int period = 0)
        {
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            byte[] row = new byte[w * 3];
            BitmapData d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, bmp.PixelFormat);
            try
            {
                for (int y = 0; y < h; y++)
                {
                    int n = y < top ? y : (y >= h - bottom ? y - h : y + offset);
                    FillCaptureRow(row, period > 0 ? n % period : n);
                    Marshal.Copy(row, 0, IntPtr.Add(d.Scan0, y * d.Stride), row.Length);
                }
            }
            finally { bmp.UnlockBits(d); }
            return bmp;
        }

        private static void CheckCaptureRows(Bitmap bmp, int w, int h, int offset = 0, int footer = 0)
        {
            RequireCapture(bmp != null && bmp.Width == w && bmp.Height == h, "wrong dimensions");
            byte[] expected = new byte[w * 3], actual = new byte[w * 3];
            BitmapData d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < h; y++)
                {
                    FillCaptureRow(expected, y >= h - footer ? y - h : y + offset);
                    Marshal.Copy(IntPtr.Add(d.Scan0, y * d.Stride), actual, 0, actual.Length);
                    for (int x = 0; x < actual.Length; x++)
                        if (expected[x] != actual[x])
                            throw new InvalidOperationException(string.Format("row={0} x={1} got row tag {2}", y + offset, x / 3, actual[0] + 256 * actual[1]));
                }
            }
            finally { bmp.UnlockBits(d); }
        }

        private static void VerifyCaptureSequence(int w, int h, int step, int count, int top = 0, int footer = 0)
        {
            using (var engine = new ScrollCaptureEngine())
            {
                int total = Math.Min(h, ScrollCaptureEngine.MaxStitchedHeight);
                for (int k = 0; k < count; k++)
                using (Bitmap b = CaptureFrame(w, h, k * step, top, footer))
                {
                    ScrollFrameResult r = engine.AddFrame(b);
                    int expected = Math.Min(h + k * step, ScrollCaptureEngine.MaxStitchedHeight);
                    ScrollFrameStatus status = expected == ScrollCaptureEngine.MaxStitchedHeight ? ScrollFrameStatus.ReachedMaxHeight
                        : k == 0 ? ScrollFrameStatus.FirstFrame : ScrollFrameStatus.Stitched;
                    RequireCapture(r.Status == status && r.TotalHeight == expected && r.DeltaY == expected - total,
                        "k=" + k + " " + r.Status + " h=" + r.TotalHeight + " dy=" + r.DeltaY);
                    total = expected;
                }
                using (Bitmap image = engine.BuildFinalImage()) CheckCaptureRows(image, w, total, 0, footer);
                using (Bitmap tail = engine.RenderLivePreviewThumbnail(w, 40)) CheckCaptureRows(tail, w, 40, total - 40, footer);
            }
        }

        private static void VerifyRejectedCapture(bool up)
        {
            using (var engine = new ScrollCaptureEngine())
            using (Bitmap first = CaptureFrame(321, 240, 0))
            using (Bitmap second = CaptureFrame(321, 240, 97))
            using (Bitmap skipped = up ? CaptureFrame(321, 240, 50) : new Bitmap(321, 240))
            using (Bitmap next = CaptureFrame(321, 240, 170))
            {
                engine.AddFrame(first);
                engine.AddFrame(second);
                engine.AddFrame(second);
                for (int i = 0; i < 5; i++)
                {
                    ScrollFrameResult r = engine.AddFrame(skipped);
                    RequireCapture(r.Status == (up ? ScrollFrameStatus.ScrolledUp : ScrollFrameStatus.LowConfidenceSkip)
                        && engine.TotalHeight == 337 && r.UnchangedStreak == 0, "repeat=" + i + " " + r.Status + " streak=" + r.UnchangedStreak);
                }
                RequireCapture(engine.AddFrame(next).DeltaY == 73, "lost anchor");
                for (int i = 1; i <= 3; i++)
                    RequireCapture(engine.AddFrame(next).Status == (i == 3 ? ScrollFrameStatus.ReachedBottom : ScrollFrameStatus.Unchanged), "real bottom");
                using (Bitmap output = engine.BuildFinalImage()) CheckCaptureRows(output, 321, 410);
            }
        }

        private static void VerifyAmbiguousCapture()
        {
            using (var engine = new ScrollCaptureEngine())
            using (Bitmap first = CaptureFrame(320, 256, 0, 0, 0, 16))
            using (Bitmap next = CaptureFrame(320, 256, 73, 0, 0, 16))
            {
                engine.AddFrame(first);
                ScrollFrameResult r = engine.AddFrame(next);
                RequireCapture(r.Status == ScrollFrameStatus.LowConfidenceSkip && engine.TotalHeight == 256,
                    "period=16 offset=73 got " + r.Status + " dy=" + r.DeltaY + " mad=" + r.BestMad + "/" + r.SecondBestMad);
            }
        }

        private static void VerifyCaptureGap()
        {
            using (var e = new ScrollCaptureEngine())
            using (Bitmap a = CaptureFrame(193, 200, 0))
            using (Bitmap b = CaptureFrame(193, 200, 450))
            using (Bitmap c = CaptureFrame(192, 200, 70))
            using (Bitmap d = CaptureFrame(193, 200, 150))
            {
                e.AddFrame(a);
                RequireCapture(e.AddFrame(b).Status == ScrollFrameStatus.LowConfidenceSkip && e.AddFrame(c).Status == ScrollFrameStatus.LowConfidenceSkip, "gap or size mismatch");
                RequireCapture(e.AddFrame(d).DeltaY == 150, "anchor after gap");
                using (Bitmap image = e.BuildFinalImage()) CheckCaptureRows(image, 193, 350);
            }
        }

        private static CaptureOverlayForm HiddenCapture(ScreenSnapshot snap)
        {
            // Fixed bitmap constructor doesn't query the cursor or enumerate any desktop windows.
            var f = (CaptureOverlayForm)Activator.CreateInstance(typeof(CaptureOverlayForm), PrivateMember, null,
                new object[] { snap, null, CaptureLaunchMode.Standard, true, false }, null);
            return f;
        }

        private static void VerifyDragCapture(bool resize)
        {
            using (var snap = ScreenSnapshot.FromRawBgra(new Rectangle(-320, -40, 600, 200), 600, 200, new byte[600 * 200 * 4]))
            using (var form = HiddenCapture(snap))
            {
                if (resize)
                {
                    Rectangle r = (Rectangle)CallCapture(form, "ComputeResizedSelection", new Rectangle(300, 80, 300, 120), 0, new Point(599, 199));
                    RequireCapture(new Rectangle(0, 0, 600, 200).Contains(r) && r.Size == new Size(10, 10), r.ToString());
                    return;
                }
                SetCapture(form, "_phase", "IdleHover");
                CallCapture(form, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 550, 170, 0));
                CallCapture(form, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, 220, 80, 0));
                CallCapture(form, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 100, 20, 0));
                Rectangle selection = (Rectangle)typeof(CaptureOverlayForm).GetField("_selection", PrivateMember).GetValue(form);
                Rectangle screen = (Rectangle)CallCapture(form, "ClientRectToScreen", selection);
                RequireCapture(screen == new Rectangle(-220, -20, 450, 150) &&
                    (Rectangle)CallCapture(form, "ScreenRectToClient", screen) == selection, screen.ToString());
            }
        }

        private static void VerifyCaptureOuterEdges()
        {
            using (var snap = ScreenSnapshot.FromRawBgra(new Rectangle(-320, -40, 600, 200), 600, 200, new byte[600 * 200 * 4]))
            using (var form = HiddenCapture(snap))
            {
                foreach (bool reverse in new bool[] { false, true })
                {
                    SetCapture(form, "_phase", "IdleHover");
                    CallCapture(form, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, reverse ? 599 : 0, reverse ? 199 : 0, 0));
                    CallCapture(form, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, reverse ? 0 : 599, reverse ? 0 : 199, 0));
                    CallCapture(form, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, reverse ? 0 : 599, reverse ? 0 : 199, 0));
                    var rect = (Rectangle)typeof(CaptureOverlayForm).GetField("_selection", PrivateMember).GetValue(form);
                    RequireCapture(rect == new Rectangle(0, 0, 600, 200), rect.ToString());
                }
            }
        }

        private static void VerifyCaptureRedo()
        {
            using (var snap = ScreenSnapshot.FromRawBgra(new Rectangle(0, 0, 320, 180), 320, 180, new byte[320 * 180 * 4]))
            using (var f = HiddenCapture(snap))
            {
                var doc = (AnnotationDocument)typeof(CaptureOverlayForm).GetField("_doc", PrivateMember).GetValue(f);
                doc.AddItem(new StepNumberAnnotation { Center = new PointF(80, 80) });
                doc.AddItem(new StepNumberAnnotation { Center = new PointF(120, 80), Number = 2 });
                CallCapture(f, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Z));
                RequireCapture(doc.Items.Count == 1, "undo");
                CallCapture(f, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Shift | Keys.Z));
                RequireCapture(doc.Items.Count == 2 && doc.NextStepNumber() == 3, "redo items=" + doc.Items.Count);
                doc.Undo();
                CallCapture(f, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 80, 80, 0));
                CallCapture(f, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 80, 80, 0));
                RequireCapture(doc.CanRedo, "selection click erased redo");
                CallCapture(f, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Y));
                RequireCapture(doc.Items.Count == 2, "Ctrl+Y");
                CallCapture(f, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 80, 80, 0));
                CallCapture(f, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, 86, 90, 0));
                CallCapture(f, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 91, 98, 0));
                RequireCapture(((StepNumberAnnotation)doc.Items[0]).Center == new PointF(91, 98), "move end");
                RequireCapture(doc.Undo() && ((StepNumberAnnotation)doc.Items[0]).Center == new PointF(80,80), "undo drag");
            }
        }

        private static void VerifyCaptureEdges(int w, int h)
        {
            byte[] raw = new byte[w * h * 4];
            for (int i = 0; i < raw.Length; i += 4) { raw[i] = (byte)(i / 4); raw[i + 1] = (byte)(i / 4 / w); raw[i + 2] = 31; }
            using (var snap = ScreenSnapshot.FromRawBgra(new Rectangle(-w / 2, -120, w, h), w, h, raw))
            {
                foreach (int y in new int[] { 0, h - 1 })
                foreach (int x in new int[] { 0, w - 1 })
                using (Bitmap b = snap.CropFromRawBgra(new Rectangle(x, y, 1, 1)))
                {
                    Color pixel = Color.FromArgb(255, 31, (byte)y, (byte)(y * w + x));
                    RequireCapture(b.GetPixel(0, 0).ToArgb() == pixel.ToArgb() && snap.GetPixelFast(x,y).ToArgb() == pixel.ToArgb(), "corner");
                }
                using (Bitmap b = snap.CropFromRawBgra(new Rectangle(-1, h - 1, 2, 4)))
                    RequireCapture(b.Size == new Size(1, 1), "clipped");
                RequireCapture(snap.CropFromRawBgra(new Rectangle(w, 0, 1, 1)) == null, "out of bounds");
                using (Bitmap b = snap.CropFromRawBgra(new Rectangle(0, 0, w, h)))
                using (Bitmap export = new AnnotationDocument().RenderComposite(b))
                {
                    BitmapData d = export.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        byte[] row = new byte[4 * w];
                        for (int y = 0; y < h; y++)
                        {
                            Marshal.Copy(IntPtr.Add(d.Scan0, y * d.Stride), row, 0, row.Length);
                            for (int x = 0; x < row.Length; x++)
                                if (row[x] != raw[y * row.Length + x]) throw new Exception("export x=" + x / 4 + " y=" + y);
                        }
                    }
                    finally { export.UnlockBits(d); }
                }
            }
        }

        private static void VerifyCaptureRedaction(bool blur)
        {
            // [1,5) * 1.5 = [1.5,7.5) must cover column 7 and row 7.
            using (var b = new Bitmap(12, 12, PixelFormat.Format24bppRgb))
            {
                b.SetPixel(7, 7, Color.White);
                b.SetPixel(8, 8, Color.Red);
                var doc = new AnnotationDocument();
                doc.AddItem(new MosaicAnnotation { Start = new PointF(5, 5), End = new PointF(1, 1), IsBlur = blur });
                using (var result = doc.RenderCompositeAtFullResolution(b, 1.5, 1.5))
                {
                    RequireCapture(result.GetPixel(7, 7).R < 100 && result.GetPixel(8, 8).ToArgb() == Color.Red.ToArgb(),
                        "edge=" + result.GetPixel(7, 7) + " outside=" + result.GetPixel(8, 8));
                }
            }
        }

        private static void VerifyCaptureOverlay(bool early)
        {
            var area = new Rectangle(-1920, -80, 1920, 1080);
            using (var overlay = new ScrollCaptureOverlay(new Rectangle(-1720, 100, 321, 240), true, false, area))
            using (Bitmap b = CaptureFrame(321, 240, 0))
            {
                if (early) overlay.SimulateClickButtonForTest("confirm");
                overlay.FeedFrameForTest(b);
                overlay.SimulateClickButtonForTest(early ? "confirm" : "cancel");
                overlay.SimulateClickButtonForTest(early ? "cancel" : "confirm");
                using (var result = overlay.Outcome)
                {
                    RequireCapture(!overlay.IsAutoScrollRunning, "timer still running");
                    if (early)
                    {
                        RequireCapture(result.Action == ScrollFinishAction.CopyToClipboard && result.Image != null, "early confirm lost image");
                        CheckCaptureRows(result.Image, 321, 240);
                    }
                    else RequireCapture(result.Action == ScrollFinishAction.Cancelled && result.Image == null, "cancel reentered");
                }
            }
        }

        private static void VerifyCaptureScale()
        {
            Rectangle work = new Rectangle(-2560, -360, 2560, 1440);
            foreach (float dpi in new float[] { 1f, 1.25f, 1.5f, 2f })
            {
                Rectangle box = new Rectangle(-1650, -330, 1350, 900);
                Size size = new Size((int)(490 * dpi), (int)(40 * dpi));
                Rectangle bar = new Rectangle(ScrollCaptureOverlay.ComputeOptimalBarLocation(box, size, work, dpi), size);
                Rectangle preview = ScrollCaptureOverlay.ComputeOptimalPreviewBounds(box, bar, work, dpi);
                RequireCapture(work.Contains(bar) && work.Contains(preview) && !preview.IsEmpty && !bar.IntersectsWith(box)
                    && !preview.IntersectsWith(box) && !preview.IntersectsWith(bar), "placement dpi=" + dpi);
                using (Bitmap bmp = CaptureFrame(231, 171, 0))
                {
                    bmp.SetResolution(96 * dpi, 96 * dpi);
                    try
                    {
                        using (Bitmap output = new AnnotationDocument().RenderCompositeAtFullResolution(bmp, dpi, dpi))
                            CheckCaptureRows(output, 231, 171);
                    }
                    catch (Exception ex) { throw new Exception("scale=" + dpi + " " + ex.Message); }
                }
            }
        }

        // Drive the actual startup, wheel and settle handlers without desktop input or real timers.
        private static Timer ScrollTimer(ScrollCaptureOverlay overlay, string name)
        {
            return (Timer)typeof(ScrollCaptureOverlay).GetField(name, PrivateMember).GetValue(overlay);
        }

        private static void TickScroll(ScrollCaptureOverlay overlay, string timer, string handler)
        {
            Timer target = ScrollTimer(overlay, timer);
            RequireCapture(target.Enabled, "timer not scheduled: " + timer + " (" + overlay.CurrentState + ")");
            CallCapture(overlay, handler, target, EventArgs.Empty);
        }

        private static void VerifyAutoScrollSteps(int h, int pixelsPerNotch, int top, int footer)
        {
            const int w = 321;
            using (var overlay = new ScrollCaptureOverlay(new Rectangle(10, 20, w, h), true, false, new Rectangle(0, 0, 1920, 1200)))
            {
                int y = 0, pulses = 0, largest = 0;
                overlay.ReadFrameForTest = delegate { return CaptureFrame(w, h, y, top, footer); };
                overlay.WheelForTest = delegate(int delta)
                {
                    RequireCapture(delta < 0 && delta % 120 == 0, "wrong wheel delta");
                    int step = -delta / 120;
                    largest = Math.Max(step, largest);
                    y += step * pixelsPerNotch;
                    pulses++;
                };
                CallCapture(overlay, "OnStartupTick", null, EventArgs.Empty);
                for (int i = 0; i < 6; i++)
                {
                    TickScroll(overlay, "_autoScrollTimer", "OnAutoScrollTick");
                    TickScroll(overlay, "_settleTimer", "OnSettleTick");
                    RequireCapture(overlay.CurrentState == ScrollCaptureState.Scrolling && pulses == i + 1
                        && overlay.TotalStitchedHeight == h + y, "missed rows h=" + h + " step=" + i + " y=" + y);
                }
                if (h >= 800) RequireCapture(largest > 1, "no acceleration on tall page");
                overlay.SimulateClickButtonForTest("confirm");
                using (var result = overlay.Outcome) CheckCaptureRows(result.Image, w, h + y, 0, footer);
            }
        }

        private static void VerifyAutoScrollDelay(bool blank, int top = 0, int footer = 0)
        {
            using (var overlay = new ScrollCaptureOverlay(new Rectangle(10, 20, 321, 320), true, false, new Rectangle(0, 0, 1920, 1080)))
            {
                int pulses = 0, pending = blank ? 3 : 1;
                overlay.WheelForTest = delegate { pulses++; };
                overlay.ReadFrameForTest = delegate
                {
                    if (pulses == 0) return CaptureFrame(321, 320, 0, top, footer);
                    if (pending-- > 0) return blank ? new Bitmap(321, 320) : CaptureFrame(321, 320, 0, top, footer);
                    return CaptureFrame(321, 320, 100, top, footer);
                };
                CallCapture(overlay, "OnStartupTick", null, EventArgs.Empty);
                TickScroll(overlay, "_autoScrollTimer", "OnAutoScrollTick");
                while (pending > 0)
                {
                    TickScroll(overlay, "_settleTimer", "OnSettleTick");
                    RequireCapture(!ScrollTimer(overlay, "_autoScrollTimer").Enabled && overlay.IsAutoScrollRunning
                        && overlay.TotalStitchedHeight == 320, "moved or paused while loading, blank=" + blank);
                }
                TickScroll(overlay, "_settleTimer", "OnSettleTick");
                RequireCapture(pulses == 1 && overlay.TotalStitchedHeight == 420, "lost delayed frame");
                for (int i = 0; i < 3; i++)
                {
                    TickScroll(overlay, "_autoScrollTimer", "OnAutoScrollTick");
                    for (int j = 0; j < 3 && ScrollTimer(overlay, "_settleTimer").Enabled; j++)
                        TickScroll(overlay, "_settleTimer", "OnSettleTick");
                }
                RequireCapture(pulses == 4 && overlay.CurrentState == ScrollCaptureState.ReachedBottom
                    && !overlay.IsAutoScrollRunning, "false bottom or extra pulse");
                overlay.SimulateClickButtonForTest("confirm");
                using (var result = overlay.Outcome) CheckCaptureRows(result.Image, 321, 420, 0, footer);
            }
        }

        private static void VerifyStickyRetry()
        {
            using (var engine = new ScrollCaptureEngine())
            using (Bitmap first = CaptureFrame(321, 320, 0, 50, 30))
            using (Bitmap second = CaptureFrame(321, 320, 100, 50, 30))
            using (Bitmap third = CaptureFrame(321, 320, 200, 50, 30))
            using (Bitmap blank = new Bitmap(321, 320))
            {
                engine.AddFrame(first);
                engine.AddFrame(second);
                int votes = engine.StaticWatermarkBinCount;
                for (int i = 0; i < 3; i++)
                {
                    RequireCapture(engine.AddFrame(blank).Status == ScrollFrameStatus.LowConfidenceSkip &&
                        engine.StickyHeaderHeight == 50 && engine.StickyFooterHeight == 30 &&
                        engine.StaticWatermarkBinCount == votes, "loading frame corrupted sticky layout");
                }
                RequireCapture(engine.AddFrame(third).DeltaY == 100, "lost sticky alignment");
                using (var image = engine.BuildFinalImage()) CheckCaptureRows(image, 321, 520, 0, 30);
            }
        }

        private static void VerifyAutoScrollInterruption(bool manual)
        {
            using (var overlay = new ScrollCaptureOverlay(new Rectangle(10, 20, 321, 320), true, false, new Rectangle(0, 0, 1920, 1080)))
            {
                int pulses = 0, reads = 0;
                overlay.WheelForTest = delegate { pulses++; };
                overlay.ReadFrameForTest = delegate
                {
                    reads++;
                    if (reads == 2) return new Bitmap(321, 320);
                    return CaptureFrame(321, 320, pulses * 100);
                };
                CallCapture(overlay, "OnStartupTick", null, EventArgs.Empty);
                TickScroll(overlay, "_autoScrollTimer", "OnAutoScrollTick");
                TickScroll(overlay, "_settleTimer", "OnSettleTick");
                if (manual)
                {
                    overlay.SimulateManualWheelForTest();
                    RequireCapture(overlay.CurrentState == ScrollCaptureState.ManualScrolling && !overlay.IsAutoScrollRunning,
                        "manual wheel did not take over");
                    TickScroll(overlay, "_manualCaptureDebounce", "OnManualCaptureDebounceTick");
                    overlay.SimulateManualIdleEndForTest();
                }
                else overlay.SimulateClickButtonForTest("toggle");
                CallCapture(overlay, "OnSettleTick", null, EventArgs.Empty);
                CallCapture(overlay, "OnAutoScrollTick", null, EventArgs.Empty);
                RequireCapture(overlay.CurrentState == ScrollCaptureState.Paused && !overlay.IsAutoScrollRunning
                    && reads == (manual ? 3 : 2) && pulses == 1, "stale callback after interruption");
                overlay.SimulateClickButtonForTest("toggle");
                TickScroll(overlay, "_settleTimer", "OnSettleTick");
                RequireCapture(overlay.TotalStitchedHeight == 420 && pulses == 1, "resume skipped pending content");
                TickScroll(overlay, "_autoScrollTimer", "OnAutoScrollTick");
                TickScroll(overlay, "_settleTimer", "OnSettleTick");
                RequireCapture(pulses == 2 && overlay.TotalStitchedHeight == 520, "could not continue");
                overlay.SimulateClickButtonForTest("confirm");
                using (var result = overlay.Outcome) CheckCaptureRows(result.Image, 321, 520);
            }
        }

        public static void RunAutoScrollRegression()
        {
            using (var border = HollowRegionFrameForm.CreateBorderRegion(new Size(907,608)))
                RequireCapture(!border.IsVisible(new Rectangle(5,5,907,608)) && border.IsVisible(1,10),
                    "frame paints over selection");
            VerifyAutoScrollSteps(320, 100, 0, 0);
            VerifyAutoScrollSteps(410, 100, 55, 30);
            VerifyAutoScrollSteps(820, 90, 0, 0);
            VerifyAutoScrollSteps(320, 200, 0, 0);
            VerifyAutoScrollDelay(true);
            VerifyAutoScrollDelay(false);
            VerifyAutoScrollDelay(true, 50, 30);
            VerifyStickyRetry();
            VerifyCaptureRecovery();
            VerifyAutoScrollInterruption(false);
            VerifyAutoScrollInterruption(true);
        }

        private static void VerifyCaptureRecovery()
        {
            using (var overlay = new ScrollCaptureOverlay(new Rectangle(10, 20, 321, 240), true, false, new Rectangle(0, 0, 1920, 1080)))
            using (Bitmap b = CaptureFrame(321, 240, 0))
            using (Bitmap blank = new Bitmap(321, 240))
            using (Bitmap next = CaptureFrame(321, 240, 87))
            {
                overlay.FeedFrameForTest(b);
                overlay.FeedFrameForTest(blank);
                overlay.FeedFrameForTest(blank);
                RequireCapture(overlay.IsAutoScrollRunning, "paused on transient blanks");
                for (int i = 0; i < 6 && overlay.IsAutoScrollRunning; i++) overlay.FeedFrameForTest(blank);
                RequireCapture(overlay.CurrentState == ScrollCaptureState.Paused && !overlay.IsAutoScrollRunning, "continued after alignment loss");
                overlay.TogglePauseResume();
                RequireCapture(ScrollTimer(overlay, "_settleTimer").Enabled && !ScrollTimer(overlay, "_autoScrollTimer").Enabled,
                    "resume scrolled past missing rows");
                overlay.FeedFrameForTest(next);
                overlay.SimulateClickButtonForTest("confirm");
                using (var result = overlay.Outcome) CheckCaptureRows(result.Image, 321, 327);
            }
        }

        private static void VerifyScrollOutputRetry(string mode)
        {
            using (var overlay = new ScrollCaptureOverlay(new Rectangle(10, 20, 321, 240), true, false, new Rectangle(0, 0, 1920, 1080)))
            using (Bitmap first = CaptureFrame(321, 240, 0))
            using (Bitmap next = CaptureFrame(321, 240, 87))
            {
                overlay.FeedFrameForTest(first);
                overlay.FeedFrameForTest(next);
                int calls = 0;
                string button = mode == "copy" ? "confirm" : "save";
                ScrollFinishAction expected = mode == "copy" ? ScrollFinishAction.CopyToClipboard : ScrollFinishAction.SavePng;
                Bitmap rejected = null;
                var commit = typeof(ScrollCaptureOverlay).GetProperty("TryCommitOutput", PrivateMember);
                RequireCapture(commit != null, "missing commit-before-close hook");
                Func<ScrollFinishAction, Bitmap, bool> tryCommit = delegate(ScrollFinishAction action, Bitmap image)
                {
                    calls++;
                    RequireCapture(action == expected, "wrong action");
                    CheckCaptureRows(image, 321, 327);
                    overlay.SimulateClickButtonForTest("cancel"); // ignore nested dispatch
                    if (calls > 1) return true;
                    rejected = image;
                    if (mode == "error") throw new IOException("simulated save failure");
                    return false;
                };
                commit.SetValue(overlay, tryCommit, null);
                overlay.SimulateClickButtonForTest(button);
                RequireCapture(calls == 1 && rejected != null && overlay.CurrentState == ScrollCaptureState.Paused &&
                    !overlay.IsAutoScrollRunning && overlay.Outcome.Image == null, "closed or resumed after rejection");
                bool released = false;
                try { int ignored = rejected.Width; } catch (ArgumentException) { released = true; }
                RequireCapture(released, "rejected temporary image retained");
                overlay.SimulateClickButtonForTest(button);
                using (var outcome = overlay.Outcome)
                {
                    RequireCapture(calls == 2 && outcome.Action == expected, "retry lost output");
                    CheckCaptureRows(outcome.Image, 321, 327);
                }
            }
        }

        private static void VerifyCaptureRelease()
        {
            using (var self = Process.GetCurrentProcess())
            {
                int start = (int)Program.GetGuiResources(self.Handle, 0);
                for (int i = 0; i < 32; i++)
                using (var frame = CaptureFrame(257, 128, 0))
                {
                    var snap = ScreenSnapshot.FromRawBgra(new Rectangle(0, 0, 257, 128), 257, 128, new byte[257 * 128 * 4]);
                    using (snap)
                    using (Bitmap b = snap.CropFromRawBgra(new Rectangle(1, 1, 240, 125))) { }
                    snap.Dispose();
                    RequireCapture(snap.RawBgra == null && !snap.HasNativeBlitSurfaces && snap.Image == null, "snapshot retained");
                    var e = new ScrollCaptureEngine();
                    using (e) { e.AddFrame(frame); e.AddFrame(frame); }
                    e.Dispose();
                    RequireCapture(e.TotalHeight == 0 && e.BuildFinalImage() == null && e.RenderLivePreviewThumbnail(50,80) == null, "frame retained");
                    try { e.AddFrame(frame); throw new Exception("disposed add"); }
                    catch (ObjectDisposedException) { }
                }
                int delta = (int)Program.GetGuiResources(self.Handle, 0) - start;
                Console.WriteLine("release=32 gdiDelta=" + delta);
                RequireCapture(delta == 0, "GDI delta=" + delta);
            }
        }

        private static void VerifyCaptureFiles(string root)
        {
            // Test the actual writer via reflection so the very same suite compiles against older snapshots.
            MethodInfo writer = typeof(CaptureOverlayForm).GetMethod("SaveImageAtomically", BindingFlags.Static | BindingFlags.NonPublic);
            RequireCapture(writer != null, "no atomic writer for failure injection; see locked-dialog probe");
            string path = Path.Combine(root, "image.png");
            File.WriteAllText(path, "original");
            using (var bmp = CaptureFrame(121, 120, 0))
            {
                Action<Stream> fail = delegate(Stream s) { s.WriteByte(42); throw new IOException("simulated full volume"); };
                bool failed = false;
                try
                {
                    writer.Invoke(null, new object[] { path, fail });
                }
                catch (Exception ex) { failed = ex.GetBaseException() is IOException; }
                RequireCapture(failed && File.ReadAllText(path) == "original" && Directory.GetFiles(root).Length == 1, "original lost or temp leaked");
                Action<Stream> png = delegate(Stream s) { bmp.Save(s, ImageFormat.Png); };
                using (FileStream held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    failed = false;
                    try { writer.Invoke(null, new object[] { path, png }); }
                    catch (TargetInvocationException ex) { failed = ex.InnerException is IOException || ex.InnerException is UnauthorizedAccessException; }
                    RequireCapture(failed && File.ReadAllText(path) == "original" && Directory.GetFiles(root).Length == 1, "locked destination");
                }
                writer.Invoke(null, new object[] { path, png });
                using (Bitmap saved = new Bitmap(path)) CheckCaptureRows(saved, 121, 120);
                string jpg = Path.Combine(root, "new.jpg");
                Action<Stream> jpeg = delegate(Stream s) { bmp.Save(s, ImageFormat.Jpeg); };
                writer.Invoke(null, new object[] { jpg, jpeg });
                using (Bitmap saved = new Bitmap(jpg)) RequireCapture(saved.Size == bmp.Size && saved.RawFormat.Guid == ImageFormat.Jpeg.Guid, "jpeg");
                RequireCapture(Directory.GetFiles(root).Length == 2, "leftover temporary files");
            }
        }

        public static int RunCaptureBoundaries()
        {
            string root = Path.Combine(Path.GetTempPath(), "CaptureTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var failures = new List<string>();
            var notes = new List<string>();
            int count = 0;
            Action<string, Action> run = delegate(string name, Action body)
            {
                count++;
                try { body(); Console.WriteLine("PASS " + name); }
                catch (Exception ex)
                {
                    string error = name + " " + ex.GetBaseException().Message;
                    Console.WriteLine("FAIL " + error);
                    failures.Add(error);
                }
            };
            try
            {
                run("dpi-layout-export", VerifyCaptureScale);
                run("auto-scroll-wheel-delay-recovery", RunAutoScrollRegression);
                run("reverse-drag", delegate { VerifyDragCapture(false); });
                run("outer-edges", VerifyCaptureOuterEdges);
                run("corner-resize", delegate { VerifyDragCapture(true); });
                run("redo", VerifyCaptureRedo);
                run("mosaic-scale", delegate { VerifyCaptureRedaction(false); });
                run("blur-scale", delegate { VerifyCaptureRedaction(true); });
                run("save-failure", delegate { VerifyCaptureFiles(root); });
                run("cancel-reentry", delegate { VerifyCaptureOverlay(false); });
                run("scroll-save-cancel-retry", delegate { VerifyScrollOutputRetry("cancel"); });
                run("scroll-save-error-retry", delegate { VerifyScrollOutputRetry("error"); });
                run("scroll-copy-failure-retry", delegate { VerifyScrollOutputRetry("copy"); });
                run("early-confirm", delegate { VerifyCaptureOverlay(true); });
                run("repeated-blank", delegate { VerifyRejectedCapture(false); });
                run("repeated-reverse", delegate { VerifyRejectedCapture(true); });
                run("ambiguous-pattern", VerifyAmbiguousCapture);
                run("fast-gap-size", VerifyCaptureGap);
                run("capacity-overflow", delegate { VerifyCaptureSequence(65, 620, 431, 58); });
                run("capacity-exact", delegate { VerifyCaptureSequence(64, 500, 350, 71); });
                run("capacity-oversized-first", delegate { VerifyCaptureSequence(33, 25001, 23, 1); });
                run("sticky", delegate { VerifyCaptureSequence(321, 384, 126, 4, 36, 21); });
                foreach (int w in new int[] { 1920, 3840 })
                {
                    int h = w * 9 / 16;
                    run("crop-export-" + w, delegate { VerifyCaptureEdges(w, h); });
                    run("stitch-" + w, delegate { VerifyCaptureSequence(w, h, h / 2 + 7, 3); });
                }
                run("release", VerifyCaptureRelease);
                run("existing-annotations", delegate { RequireCapture(RunAnnotationsTest(Path.Combine(root, "annotation.txt")) == 0, "annotation suite"); });
                // Explicit allowlist. Never call the suite dispatchers (clipboard / input).
                VerifyWpsWatermarkAndBottomBorderStitch(failures, notes);
                VerifyStickyShrinkScrollbarAndWidget(failures, notes);
                VerifyLowTextureAndUpwardBacktrack(failures, notes);
                VerifyDarkCodeEditorStitch(failures, notes);
                VerifyScrollPerfAndZeroGdiLeak(failures, notes);
                VerifyPreviewPlacementAndZeroOverlap(failures, notes);
                VerifyPreviewGrowthAndBottomAnchoring(failures, notes);
                VerifyPreviewRefreshPerfAndZeroGdiLeak(failures, notes);
                foreach (string note in notes) Console.WriteLine("EXISTING " + note);
                Console.WriteLine("cases={0} existingGroups=8 failures={1} {2}", count, failures.Count, string.Join(" | ", failures.ToArray()));
                return failures.Count;
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
#endif
