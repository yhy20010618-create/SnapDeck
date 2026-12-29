#if SNAPDECK_TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace TableClipImg
{
    internal static partial class SnapDeckSelfTests
    {
        private static int RunV339ScrollPreviewTest(string reportPath)
        {
            var failures = new List<string>();
            var notes = new List<string>();

            try
            {
                // ---------------------------------------------------------------------------------
                // 1. Smart Placement & Collision-Free Layout (Right default / Left flip / Narrow
                //    shrink / Full-height toolbar avoidance / 100% fullscreen omission)
                // ---------------------------------------------------------------------------------
                VerifyPreviewPlacementAndZeroOverlap(failures, notes);

                // ---------------------------------------------------------------------------------
                // 2. Live Incremental Growth & Automatic Bottom Tail-Anchoring Verification
                // ---------------------------------------------------------------------------------
                VerifyPreviewGrowthAndBottomAnchoring(failures, notes);

                // ---------------------------------------------------------------------------------
                // 3. WDA_EXCLUDEFROMCAPTURE + WS_EX_NOACTIVATE + Hover-on-Preview Never Pauses
                // ---------------------------------------------------------------------------------
                VerifyPreviewSafetyAndHoverNoPause(failures, notes);

                // ---------------------------------------------------------------------------------
                // 4. High-Speed Continuous Preview Refresh Benchmark & Zero GDI Leak
                // ---------------------------------------------------------------------------------
                VerifyPreviewRefreshPerfAndZeroGdiLeak(failures, notes);
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }

            string summary = failures.Count == 0
                ? ("V339_SCROLL_PREVIEW_OK " + string.Join(" | ", notes.ToArray()))
                : ("V339_SCROLL_PREVIEW_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "] " + string.Join(" | ", notes.ToArray()));
            File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
            Console.WriteLine(summary);
            return failures.Count == 0 ? 0 : 1;
        }

        private static void VerifyPreviewPlacementAndZeroOverlap(List<string> failures, List<string> notes)
        {
            Rectangle wa = new Rectangle(0, 0, 1920, 1040);
            Size tbSize = new Size(460, 42);

            // 1A. Default RIGHT outside captureRect
            Rectangle capCenter = new Rectangle(400, 140, 720, 520);
            Point tbLoc1 = ScrollCaptureOverlay.ComputeOptimalBarLocation(capCenter, tbSize, wa, 1f);
            Rectangle tb1 = new Rectangle(tbLoc1, tbSize);
            Rectangle prev1 = ScrollCaptureOverlay.ComputeOptimalPreviewBounds(capCenter, tb1, wa, 1f);
            if (prev1.IsEmpty || prev1.Left < capCenter.Right || prev1.IntersectsWith(capCenter) || prev1.IntersectsWith(tb1) || !wa.Contains(prev1))
                failures.Add("FAIL_1A_DefaultRightPlacement(" + prev1 + ")");

            // 1B. Right space insufficient -> MUST auto-flip LEFT outside captureRect
            Rectangle capRightEdge = new Rectangle(1120, 140, 720, 520); // right=1840, only 72px margin on right!
            Point tbLoc2 = ScrollCaptureOverlay.ComputeOptimalBarLocation(capRightEdge, tbSize, wa, 1f);
            Rectangle tb2 = new Rectangle(tbLoc2, tbSize);
            Rectangle prev2 = ScrollCaptureOverlay.ComputeOptimalPreviewBounds(capRightEdge, tb2, wa, 1f);
            if (prev2.IsEmpty || prev2.Right > capRightEdge.Left || prev2.IntersectsWith(capRightEdge) || prev2.IntersectsWith(tb2) || !wa.Contains(prev2))
                failures.Add("FAIL_1B_AutoFlipLeftPlacement(" + prev2 + ")");

            // 1C. Both sides tight (155px on right, 130px on left) -> adaptively narrow without overlapping capture or toolbar
            Rectangle capTight = new Rectangle(150, 120, 1595, 560); // left=150 (avail~130), right=1745 (avail~155)
            Point tbLoc3 = ScrollCaptureOverlay.ComputeOptimalBarLocation(capTight, tbSize, wa, 1f);
            Rectangle tb3 = new Rectangle(tbLoc3, tbSize);
            Rectangle prev3 = ScrollCaptureOverlay.ComputeOptimalPreviewBounds(capTight, tb3, wa, 1f);
            if (prev3.IsEmpty || prev3.Width >= 224 || prev3.Width < 96 || prev3.IntersectsWith(capTight) || prev3.IntersectsWith(tb3) || !wa.Contains(prev3))
                failures.Add("FAIL_1C_AdaptiveNarrowPlacement(" + prev3 + ")");

            // 1D. Narrow left-aligned selection where bottom toolbar extends past captureRect.Right -> preview avoids toolbar!
            Rectangle capNarrowLeft = new Rectangle(24, 160, 260, 520);
            Point tbLoc4 = ScrollCaptureOverlay.ComputeOptimalBarLocation(capNarrowLeft, tbSize, wa, 1f);
            Rectangle tb4 = new Rectangle(tbLoc4, tbSize);
            Rectangle prev4 = ScrollCaptureOverlay.ComputeOptimalPreviewBounds(capNarrowLeft, tb4, wa, 1f);
            if (prev4.IsEmpty || prev4.IntersectsWith(capNarrowLeft) || prev4.IntersectsWith(tb4) || !wa.Contains(prev4))
                failures.Add("FAIL_1D_ToolbarOverlapAvoidance(" + prev4 + ",tb=" + tb4 + ")");

            // 1E. Full-height selection (toolbar placed on right side) -> preview avoids toolbar cleanly!
            Rectangle capFullH = new Rectangle(280, 10, 880, 1015);
            Point tbLoc5 = ScrollCaptureOverlay.ComputeOptimalBarLocation(capFullH, tbSize, wa, 1f);
            Rectangle tb5 = new Rectangle(tbLoc5, tbSize);
            Rectangle prev5 = ScrollCaptureOverlay.ComputeOptimalPreviewBounds(capFullH, tb5, wa, 1f);
            if (prev5.IsEmpty || prev5.IntersectsWith(capFullH) || prev5.IntersectsWith(tb5) || !wa.Contains(prev5))
                failures.Add("FAIL_1E_FullHeightToolbarAvoidance(" + prev5 + ",tb=" + tb5 + ")");

            // 1F. Near-100% fullscreen selection (<96px outside either side) -> MUST return Empty (never cover captureRect!)
            Rectangle capFullscreen = new Rectangle(20, 10, 1880, 1020);
            Point tbLoc6 = ScrollCaptureOverlay.ComputeOptimalBarLocation(capFullscreen, tbSize, wa, 1f);
            Rectangle tb6 = new Rectangle(tbLoc6, tbSize);
            Rectangle prev6 = ScrollCaptureOverlay.ComputeOptimalPreviewBounds(capFullscreen, tb6, wa, 1f);
            if (!prev6.IsEmpty)
                failures.Add("FAIL_1F_FullscreenMustNotCoverCapture(" + prev6 + ")");

            // 1G. High DPI (150%) placement sanity
            Rectangle prevHiDpi = ScrollCaptureOverlay.ComputeOptimalPreviewBounds(capCenter, tb1, wa, 1.5f);
            if (prevHiDpi.IsEmpty || prevHiDpi.IntersectsWith(capCenter) || prevHiDpi.IntersectsWith(tb1) || !wa.Contains(prevHiDpi))
                failures.Add("FAIL_1G_HiDpiPlacement(" + prevHiDpi + ")");

            notes.Add(string.Format("placement(right={0}x{1},leftFlip={2},narrowW={3},fullScreenEmpty=OK)",
                prev1.Width, prev1.Height, prev2.Right <= capRightEdge.Left, prev3.Width));
        }

        private static void VerifyPreviewGrowthAndBottomAnchoring(List<string> failures, List<string> notes)
        {
            // Build a 3-color banded tall document:
            // Top section (y=0..600): Vivid Red banner
            // Mid section (y=600..1500): Vivid Green banner
            // Bottom section (y=1500..2600): Vivid Blue banner
            const int W = 480, FrameH = 360, DocH = 2600;
            using (Bitmap doc = new Bitmap(W, DocH, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(doc))
                {
                    g.Clear(Color.White);
                    using (Font f = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold))
                    {
                        for (int y = 0; y < DocH; y += 45)
                        {
                            Color bandCol = y < 600
                                ? Color.FromArgb(255, 230, 60, 60)
                                : (y < 1500 ? Color.FromArgb(255, 45, 180, 75) : Color.FromArgb(255, 35, 115, 235));
                            using (SolidBrush br = new SolidBrush(bandCol))
                                g.FillRectangle(br, 16, y + 6, W - 32, 32);
                            g.DrawString(string.Format("Row #{0:00} — Preview Anchor Check", y / 45 + 1), f, Brushes.White, 28f, y + 11f);
                        }
                    }
                }

                // Engine direct tail-anchoring pixel test:
                using (ScrollCaptureEngine engine = new ScrollCaptureEngine())
                {
                    using (Bitmap f0 = CropDoc(doc, 0, FrameH))
                    {
                        engine.AddFrame(f0);
                        bool clipped0; double frac0;
                        // Preview viewport 200x420: scaledH for 480x360 is 150px <= 420 -> MUST NOT clip!
                        using (Bitmap p0 = engine.RenderLivePreviewSlice(200, 420, out clipped0, out frac0))
                        {
                            if (p0 == null || clipped0 || Math.Abs(frac0 - 1.0) > 0.01 || Math.Abs(p0.Height - 150) > 2)
                                failures.Add(string.Format("FAIL_2A_ShortDocNotFullFit(clipped={0},h={1})", clipped0, p0 != null ? p0.Height : 0));
                        }
                    }

                    // Stitch all the way down to bottom (Blue band!)
                    for (int off = 140; off <= DocH - FrameH; off += 140)
                    {
                        using (Bitmap f = CropDoc(doc, off, FrameH))
                            engine.AddFrame(f);
                    }

                    bool clippedLong; double fracLong;
                    using (Bitmap pLong = engine.RenderLivePreviewSlice(200, 420, out clippedLong, out fracLong))
                    {
                        if (pLong == null || !clippedLong || pLong.Height != 420 || fracLong >= 0.85 || fracLong <= 0.1)
                        {
                            failures.Add(string.Format("FAIL_2B_LongDocNotTailClipped(clipped={0},h={1},frac={2:F2})", clippedLong, pLong != null ? pLong.Height : 0, fracLong));
                        }
                        else
                        {
                            // Bottom 50px of pLong MUST contain vivid Blue pixels from bottom section and ZERO Red pixels from top section!
                            int bluePx = 0, redPx = 0;
                            for (int y = pLong.Height - 50; y < pLong.Height; y++)
                            {
                                for (int x = 20; x < pLong.Width - 20; x += 2)
                                {
                                    Color px = pLong.GetPixel(x, y);
                                    if (px.B > px.R + 60 && px.B > 150) bluePx++;
                                    if (px.R > px.B + 60 && px.R > 150) redPx++;
                                }
                            }
                            if (bluePx < 80 || redPx > 0)
                                failures.Add(string.Format("FAIL_2C_PreviewNotAnchoredToBottom(blue={0},red={1})", bluePx, redPx));
                        }
                    }
                }

                // End-to-end overlay preview growth check (Frame 0 -> scrolled frames -> clipped bottom)
                Rectangle wa = new Rectangle(0, 0, 1920, 1040);
                using (ScrollCaptureOverlay ov = new ScrollCaptureOverlay(new Rectangle(200, 140, W, FrameH), true, false, wa))
                {
                    if (!ov.HasPreviewPanelForTest || ov.PreviewBoundsForTest.IsEmpty)
                        failures.Add("FAIL_2D_OverlayMissingSidePreview");

                    using (Bitmap f0 = CropDoc(doc, 0, FrameH))
                        ov.FeedFrameForTest(f0);
                    int hAfterF0 = ov.PreviewBitmapSizeForTest.Height;
                    bool clipF0 = ov.PreviewLastClippedForTest;

                    for (int off = 140; off <= DocH - FrameH; off += 140)
                    {
                        using (Bitmap f = CropDoc(doc, off, FrameH))
                            ov.FeedFrameForTest(f);
                    }

                    int hAfterLong = ov.PreviewBitmapSizeForTest.Height;
                    bool clipLong = ov.PreviewLastClippedForTest;
                    if (clipF0 || !clipLong || hAfterLong <= hAfterF0 || ov.PreviewLastDocSizeForTest.Height < 2200)
                        failures.Add(string.Format("FAIL_2E_OverlayPreviewDidNotGrowAndAnchor(h0={0},clip0={1},hLong={2},clipLong={3},docH={4})",
                            hAfterF0, clipF0, hAfterLong, clipLong, ov.PreviewLastDocSizeForTest.Height));

                    notes.Add(string.Format("growth+anchor(h0={0}->hLong={1},clipped={2},docH={3})",
                        hAfterF0, hAfterLong, clipLong, ov.PreviewLastDocSizeForTest.Height));
                }
            }
        }

        private static void VerifyPreviewSafetyAndHoverNoPause(List<string> failures, List<string> notes)
        {
            Rectangle wa = new Rectangle(0, 0, 1920, 1040);
            Rectangle cap = new Rectangle(240, 140, 520, 380);
            using (ScrollCaptureOverlay ov = new ScrollCaptureOverlay(cap, true, false, wa))
            {
                // 3A. Verify WDA_EXCLUDEFROMCAPTURE + WS_EX_NOACTIVATE + WS_EX_TOOLWINDOW on real preview HWND
                if (!ov.VerifyPreviewNonActivatingAndAffinityForTest())
                    failures.Add("FAIL_3A_PreviewMissingNoActivateOrCaptureAffinity");

                // 3B. Verify hovering cursor over the side preview panel routes auto-scroll via PostMessage(WM_MOUSEWHEEL)
                //     and NEVER pauses or interrupts Scrolling state!
                ov.StartAutoTimerForTest();
                Rectangle pb = ov.PreviewBoundsForTest;
                Point previewCenter = new Point(pb.X + pb.Width / 2, pb.Y + pb.Height / 2);
                Point captureCenter = new Point(cap.X + cap.Width / 2, cap.Y + cap.Height / 2);

                if (!ov.ShouldUsePostMessageForCursor(previewCenter))
                    failures.Add("FAIL_3B_HoverPreviewDidNotRoutePostMessage");
                if (ov.ShouldUsePostMessageForCursor(captureCenter))
                    failures.Add("FAIL_3C_InsideCaptureShouldUseDirectInput");
                if (ov.CurrentState != ScrollCaptureState.Scrolling || !ov.IsAutoScrollRunning || ov.IsPauseButtonShowingResume)
                    failures.Add("FAIL_3D_HoverPreviewPausedScrolling");

                // Pause -> Resume -> Confirm must remain 100% functional with preview panel present
                ov.SimulateClickButtonForTest("toggle");
                if (ov.CurrentState != ScrollCaptureState.Paused || !ov.IsPauseButtonShowingResume)
                    failures.Add("FAIL_3E_PauseBrokenWithPreview");
                ov.SimulateClickButtonForTest("toggle");
                if (ov.CurrentState != ScrollCaptureState.Scrolling || !ov.IsAutoScrollRunning)
                    failures.Add("FAIL_3F_ResumeBrokenWithPreview");

                notes.Add("safety(WDA_EXCLUDE=OK,NoActivate=OK,hoverPreviewPostMsg=OK)");
            }
        }

        private static void VerifyPreviewRefreshPerfAndZeroGdiLeak(List<string> failures, List<string> notes)
        {
            const int W = 1200, FrameH = 700, DocH = 3800;
            int gapS, gapE;
            using (Bitmap doc = BuildSyntheticWpsTwoPageDoc(W, DocH, out gapS, out gapE))
            {
                var frames = new List<Bitmap>(16);
                try
                {
                    for (int i = 0; i < 16; i++)
                    {
                        Bitmap f = new Bitmap(W, FrameH, PixelFormat.Format24bppRgb);
                        using (Graphics g = Graphics.FromImage(f))
                            g.DrawImage(doc, new Rectangle(0, 0, W, FrameH), new Rectangle(0, i * 180, W, FrameH), GraphicsUnit.Pixel);
                        frames.Add(f);
                    }

                    using (ScrollCaptureEngine engine = new ScrollCaptureEngine())
                    {
                        for (int i = 0; i < frames.Count; i++) engine.AddFrame(frames[i]);

                        // Warmup JIT
                        bool c; double vf;
                        using (Bitmap wb = engine.RenderLivePreviewSlice(210, 480, out c, out vf)) { }

                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        uint gdiBefore;
                        using (Process p = Process.GetCurrentProcess()) gdiBefore = Program.GetGuiResources(p.Handle, 0);

                        const int iters = 60;
                        Stopwatch sw = Stopwatch.StartNew();
                        for (int k = 0; k < iters; k++)
                        {
                            using (Bitmap slice = engine.RenderLivePreviewSlice(210, 480, out c, out vf))
                            {
                                if (slice == null || slice.Width != 210 || slice.Height != 480)
                                {
                                    failures.Add(string.Format("FAIL_4A_InvalidPreviewSliceSize(got={0}x{1},totalH={2},clipped={3})",
                                        slice != null ? slice.Width : 0, slice != null ? slice.Height : 0, engine.TotalHeight, c));
                                    break;
                                }
                            }
                        }
                        sw.Stop();

                        // Also test full overlay create+feed+dispose cycle GDI balance
                        Rectangle wa = new Rectangle(0, 0, 1920, 1040);
                        using (ScrollCaptureOverlay ov = new ScrollCaptureOverlay(new Rectangle(100, 100, W, FrameH), true, false, wa))
                        {
                            for (int i = 0; i < 6; i++) ov.FeedFrameForTest(frames[i]);
                            ov.SimulateClickButtonForTest("cancel");
                        }

                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        uint gdiAfter;
                        using (Process p = Process.GetCurrentProcess()) gdiAfter = Program.GetGuiResources(p.Handle, 0);
                        int gdiDelta = (int)gdiAfter - (int)gdiBefore;

                        double avgMs = sw.Elapsed.TotalMilliseconds / iters;
                        if (avgMs > 8.0)
                            failures.Add(string.Format("FAIL_4B_PreviewRefreshTooSlow(avg={0:F2}ms)", avgMs));
                        if (Math.Abs(gdiDelta) > 2)
                            failures.Add("FAIL_4C_PreviewGdiLeak(delta=" + gdiDelta + ")");

                        notes.Add(string.Format("previewPerf(210x480_on_1200x3400 avg={0:F2}ms,gdiDelta={1})", avgMs, gdiDelta));
                    }
                }
                finally
                {
                    for (int i = 0; i < frames.Count; i++) frames[i].Dispose();
                }
            }
        }
    }
}
#endif
