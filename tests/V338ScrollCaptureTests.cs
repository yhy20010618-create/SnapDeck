#if SNAPDECK_TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;

namespace TableClipImg
{
    internal static partial class SnapDeckSelfTests
    {
        private static int RunV338ScrollCaptureTest(string reportPath)
        {
            var failures = new List<string>();
            var notes = new List<string>();

            try
            {
                // ---------------------------------------------------------------------------------
                // 1. WPS/Word multi-page doc + static diagonal enterprise watermark + 1px bottom
                //    viewport divider + repeating 45px table rows + 33px gray page gap (exact bug!)
                // ---------------------------------------------------------------------------------
                VerifyWpsWatermarkAndBottomBorderStitch(failures, notes);

                // ---------------------------------------------------------------------------------
                // 2. Mid-capture sticky footer shrink + moving scrollbar + floating bottom-right widget
                // ---------------------------------------------------------------------------------
                VerifyStickyShrinkScrollbarAndWidget(failures, notes);

                // ---------------------------------------------------------------------------------
                // 3. Low-texture blank ambiguity skip + cross-frame anchor + upward manual backtrack
                // ---------------------------------------------------------------------------------
                VerifyLowTextureAndUpwardBacktrack(failures, notes);

                // ---------------------------------------------------------------------------------
                // 4. Dark-mode code editor with sticky top tab bar
                // ---------------------------------------------------------------------------------
                VerifyDarkCodeEditorStitch(failures, notes);

                // ---------------------------------------------------------------------------------
                // 5. Problem 2 & 3: Hover-never-pauses, Pause/Resume toggle, Manual wheel takeover,
                //    ReachedBottom recovery, WS_EX_NOACTIVATE, placement, & 1-click Copy clipboard
                // ---------------------------------------------------------------------------------
                VerifyOverlayStateMachineAndClipboard(failures, notes);

                // ---------------------------------------------------------------------------------
                // 6. Performance & 0 GDI leak stress benchmark
                // ---------------------------------------------------------------------------------
                VerifyScrollPerfAndZeroGdiLeak(failures, notes);
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }

            string summary = failures.Count == 0
                ? ("V338_SCROLL_CAPTURE_OK " + string.Join(" | ", notes.ToArray()))
                : ("V338_SCROLL_CAPTURE_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "] " + string.Join(" | ", notes.ToArray()));
            File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
            Console.WriteLine(summary);
            return failures.Count == 0 ? 0 : 1;
        }

        private static Bitmap BuildSyntheticWpsTwoPageDoc(int width, int totalH, out int gapStartY, out int gapEndY)
        {
            Bitmap doc = new Bitmap(width, totalH, PixelFormat.Format24bppRgb);
            gapStartY = 1220;
            gapEndY = 1252; // 33px gray page break

            using (Graphics g = Graphics.FromImage(doc))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                // WPS light blue-gray outer workspace margins
                Color outerBg = Color.FromArgb(255, 218, 233, 236);
                g.Clear(outerBg);

                int pageLeft = 36, pageW = width - 72;
                // Page 5 white paper (0 .. gapStartY - 1)
                g.FillRectangle(Brushes.White, pageLeft, 0, pageW, gapStartY);
                using (Pen edgePen = new Pen(Color.FromArgb(255, 196, 206, 209), 1f))
                {
                    g.DrawLine(edgePen, pageLeft, 0, pageLeft, gapStartY);
                    g.DrawLine(edgePen, pageLeft + pageW, 0, pageLeft + pageW, gapStartY);
                    g.DrawLine(edgePen, pageLeft, gapStartY - 1, pageLeft + pageW, gapStartY - 1);
                }

                // Page 6 white paper (gapEndY + 1 .. totalH)
                g.FillRectangle(Brushes.White, pageLeft, gapEndY + 1, pageW, totalH - gapEndY - 1);
                using (Pen edgePen = new Pen(Color.FromArgb(255, 196, 206, 209), 1f))
                {
                    g.DrawLine(edgePen, pageLeft, gapEndY + 1, pageLeft, totalH);
                    g.DrawLine(edgePen, pageLeft + pageW, gapEndY + 1, pageLeft + pageW, totalH);
                    g.DrawLine(edgePen, pageLeft, gapEndY + 1, pageLeft + pageW, gapEndY + 1);
                }

                using (Font fTitle = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold))
                using (Font fBody = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Regular))
                using (Font fRed = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold))
                using (SolidBrush ink = new SolidBrush(Color.FromArgb(255, 28, 28, 30)))
                using (SolidBrush redInk = new SolidBrush(Color.FromArgb(255, 198, 26, 26)))
                using (Pen tblPen = new Pen(Color.FromArgb(255, 80, 80, 84), 1f))
                {
                    g.DrawString("5. 项目激励（面向全体客户经理）", fTitle, ink, 110f, 36f);
                    for (int i = 0; i < 6; i++)
                    {
                        g.DrawString(string.Format("第 {0} 条激励细则：依据 IT 统付签约金额及项目收益率确定对应激励金额，按季度核发。", i + 1), fBody, ink, 110f, 88f + i * 44f);
                    }

                    // Table 1 (4 uniform 45px rows)
                    int t1Y = 380;
                    string[] t1Labels = new string[] { "0-50 万元", "50-100 万元", "100-200 万元", "200-300 万元（不含 300 万元）" };
                    string[] t1Pcts = new string[] { "50%", "30%", "15%", "5%" };
                    for (int r = 0; r < 4; r++)
                    {
                        int ry = t1Y + r * 45;
                        g.DrawRectangle(tblPen, 160, ry, width - 320, 45);
                        g.DrawLine(tblPen, width / 2, ry, width / 2, ry + 45);
                        g.DrawString(t1Labels[r], fBody, ink, 200f, ry + 11f);
                        g.DrawString(t1Pcts[r], fBody, ink, width / 2 + 90f, ry + 11f);
                    }

                    g.DrawString("举例：以 3% 收益率举例测算：", fTitle, ink, 110f, 610f);

                    // Table 2 near bottom of Page 5 (uniform 45px rows - periodic trap!)
                    int t2Y = 670;
                    string[,] t2Rows = new string[,] {
                        { "参考区间", "IT 金额(万元)", "收益率", "公司收益", "激励(万元)" },
                        { "0-50 万元", "30.00", "3.00%", "0.9", "0.450" },
                        { "50-100 万元", "80.00", "3.00%", "2.4", "1.020" },
                        { "100-200 万元", "150.00", "3.00%", "4.5", "1.425" }
                    };
                    int t2Left = 72, t2W = width - 144, colW = t2W / 5;
                    for (int r = 0; r < 4; r++)
                    {
                        int ry = t2Y + r * 45;
                        g.DrawRectangle(tblPen, t2Left, ry, t2W, 45);
                        for (int c = 0; c < 5; c++)
                        {
                            if (c > 0) g.DrawLine(tblPen, t2Left + c * colW, ry, t2Left + c * colW, ry + 45);
                            g.DrawString(t2Rows[r, c], fBody, ink, t2Left + c * colW + 16f, ry + 11f);
                        }
                    }

                    // Page 5 footer "5" + ~150px blank white margin before page gap
                    g.DrawString("5", fBody, Brushes.Gray, width / 2 - 6f, 1020f);
                    // (y = 1050 .. 1219 is 170px of pure white page margin!)

                    // Page 6 top ~140px pure white margin (y = 1253 .. 1395), then continuation table
                    int t3Y = 1400;
                    string[,] t3Rows = new string[,] {
                        { "200-300 万元", "250.00", "3.00%", "7.5", "1.725" },
                        { "300 万元临界值", "300.00", "3.00%", "9.0", "1.800" }
                    };
                    for (int r = 0; r < 2; r++)
                    {
                        int ry = t3Y + r * 45;
                        g.DrawRectangle(tblPen, t2Left, ry, t2W, 45);
                        for (int c = 0; c < 5; c++)
                        {
                            if (c > 0) g.DrawLine(tblPen, t2Left + c * colW, ry, t2Left + c * colW, ry + 45);
                            g.DrawString(t3Rows[r, c], fBody, ink, t2Left + c * colW + 16f, ry + 11f);
                        }
                    }

                    g.DrawString("注：获奖客户经理须对项目全流程负责，激励经政企部核验无误后予以发放。", fBody, ink, 110f, 1525f);
                    g.DrawString("6. BU 管理激励（面向 BU 副总监）", fRed, redInk, 110f, 1590f);
                    int extraRows = Math.Max(10, (totalH - 1660) / 48);
                    for (int i = 0; i < extraRows; i++)
                    {
                        g.DrawString(string.Format("第 {0:00} 项考核条款：考核 BU 副总监对于 BU 内部管理工作执行情况与年度交付达成率（指标 #{1}）。", i + 1, (i * 19 + 7)), fBody, ink, 110f, 1645f + i * 48f);
                    }
                }
            }
            return doc;
        }

        private static void DrawStaticEnterpriseWatermarkAndViewportBorders(Graphics g, int w, int h, bool include1PxBottomBorder)
        {
            // Fixed screen-coordinate diagonal enterprise watermark (does NOT move with scroll!)
            GraphicsState st = g.Save();
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (Font wmFont = new Font("Microsoft YaHei UI", 11f, FontStyle.Regular))
            using (SolidBrush wmBrush = new SolidBrush(Color.FromArgb(30, 120, 125, 132))) // ~12% alpha gray over white & margins
            {
                for (int wy = -60; wy < h + 120; wy += 165)
                {
                    for (int wx = -40; wx < w + 120; wx += 260)
                    {
                        GraphicsState cell = g.Save();
                        g.TranslateTransform(wx, wy);
                        g.RotateTransform(-24f);
                        g.DrawString("2026-12-22\n10.10.181.147\n20-7B-D2-BC-24-B3\nCM-pifanwei", wmFont, wmBrush, 0f, 0f);
                        g.Restore(cell);
                    }
                }
            }
            g.Restore(st);

            if (include1PxBottomBorder)
            {
                // Exact 1-2px semi-transparent gray viewport bottom border (the exact "隔断" line from WPS Writer!)
                using (SolidBrush borderBr = new SolidBrush(Color.FromArgb(48, 0, 0, 0)))
                {
                    g.FillRectangle(borderBr, 0, h - 1, w, 1);
                    g.FillRectangle(borderBr, 0, 0, w, 1);
                }
            }
        }

        private static void VerifyWpsWatermarkAndBottomBorderStitch(List<string> failures, List<string> notes)
        {
            const int W = 960;
            const int FrameH = 688; // exact height from user's bug screenshot!
            const int DocH = 2150;
            int gapStartY, gapEndY;

            using (Bitmap doc = BuildSyntheticWpsTwoPageDoc(W, DocH, out gapStartY, out gapEndY))
            using (ScrollCaptureEngine engine = new ScrollCaptureEngine())
            {
                // Realistic mixed scroll strides (73px small steps across page break + 160-210px medium steps)
                int[] offsets = new int[] { 0, 73, 146, 220, 360, 510, 660, 733, 806, 879, 952, 1090, 1260, 1460, 1460, 1460, 1460 };
                int expectedFinalH = FrameH + 1460; // 2148px
                bool reachedBottom = false;

                for (int i = 0; i < offsets.Length; i++)
                {
                    int off = offsets[i];
                    using (Bitmap frame = new Bitmap(W, FrameH, PixelFormat.Format24bppRgb))
                    {
                        using (Graphics g = Graphics.FromImage(frame))
                        {
                            g.DrawImage(doc, new Rectangle(0, 0, W, FrameH), new Rectangle(0, off, W, FrameH), GraphicsUnit.Pixel);
                            DrawStaticEnterpriseWatermarkAndViewportBorders(g, W, FrameH, true);
                        }
                        ScrollFrameResult r = engine.AddFrame(frame);
                        if (r.Status == ScrollFrameStatus.ReachedBottom) reachedBottom = true;
                        if (i > 0 && i <= 13 && r.Status != ScrollFrameStatus.Stitched)
                        {
                            failures.Add(string.Format("FAIL_1A_Frame{0}NotStitched(status={1},mad={2:F2})", i, r.Status, r.BestMad));
                        }
                    }
                }

                if (engine.StaticWatermarkBinCount <= 0)
                    failures.Add("FAIL_1B_StaticWatermarkNotDetected");
                if (engine.StickyHeaderHeight != 0 || engine.StickyFooterHeight != 0)
                    failures.Add(string.Format("FAIL_1C_WatermarkMarginFalseSticky(top={0},bot={1})", engine.StickyHeaderHeight, engine.StickyFooterHeight));
                if (!reachedBottom)
                    failures.Add("FAIL_1D_BottomNotDetectedUnderWatermark");

                using (Bitmap finalBmp = engine.BuildFinalImage())
                {
                    if (finalBmp == null) { failures.Add("FAIL_1E_NullFinal"); return; }
                    if (Math.Abs(finalBmp.Height - expectedFinalH) > 1)
                        failures.Add(string.Format("FAIL_1F_HeightMismatch(got={0},exp={1})", finalBmp.Height, expectedFinalH));

                    // Check ZERO horizontal 1px dark divider lines ("隔断") on left & right margins anywhere in interior!
                    int horizontalDividerCount = 0;
                    for (int y = 20; y < finalBmp.Height - 20; y++)
                    {
                        Color cL = finalBmp.GetPixel(12, y);
                        Color uL = finalBmp.GetPixel(12, y - 2);
                        Color dL = finalBmp.GetPixel(12, y + 2);
                        Color cR = finalBmp.GetPixel(W - 12, y);
                        Color uR = finalBmp.GetPixel(W - 12, y - 2);
                        Color dR = finalBmp.GetPixel(W - 12, y + 2);
                        double diffL = ((uL.R + dL.R) * 0.5) - cL.R;
                        double diffR = ((uR.R + dR.R) * 0.5) - cR.R;
                        if (diffL > 12.0 && diffR > 12.0) horizontalDividerCount++;
                    }
                    if (horizontalDividerCount > 0)
                        failures.Add("FAIL_1G_InteriorHorizontalDividerSeamsFound(count=" + horizontalDividerCount + ")");

                    // Count how many full-width blue-gray page-gap bands exist in the stitched image -> MUST be EXACTLY 1!
                    int gapBandCount = 0;
                    bool inGap = false;
                    int measuredGapRows = 0;
                    for (int y = 50; y < finalBmp.Height - 50; y++)
                    {
                        Color cMid = finalBmp.GetPixel(W / 2, y);
                        Color cLeft = finalBmp.GetPixel(12, y);
                        bool isGapRow = (cMid.R < 235 && cMid.B > 220 && Math.Abs(cMid.R - cLeft.R) <= 14 && Math.Abs(cMid.B - cLeft.B) <= 14);
                        if (isGapRow)
                        {
                            measuredGapRows++;
                            if (!inGap) { gapBandCount++; inGap = true; }
                        }
                        else inGap = false;
                    }
                    if (gapBandCount != 1 || Math.Abs(measuredGapRows - (gapEndY - gapStartY + 1)) > 3)
                        failures.Add(string.Format("FAIL_1H_PageGapCorrupted(bands={0},rows={1},expRows={2})", gapBandCount, measuredGapRows, gapEndY - gapStartY + 1));

                    // Verify Page 6 red heading ("6. BU 管理激励") sits at exact expected Y with zero shift!
                    bool foundRedAtExpectedY = false;
                    for (int y = 1588; y <= 1618 && y < finalBmp.Height && !foundRedAtExpectedY; y++)
                    {
                        for (int x = 110; x < 420; x += 2)
                        {
                            Color p = finalBmp.GetPixel(x, y);
                            if (p.R > 165 && p.G < 75 && p.B < 75) { foundRedAtExpectedY = true; break; }
                        }
                    }
                    if (!foundRedAtExpectedY)
                        failures.Add("FAIL_1I_Page6ContentMisalignedAfterPageBreak");

                    notes.Add(string.Format("wpsWatermark(h={0}/{1},seams=0,gapBands={2},wmBins={3})",
                        finalBmp.Height, expectedFinalH, gapBandCount, engine.StaticWatermarkBinCount));
                }
            }
        }

        private static void VerifyStickyShrinkScrollbarAndWidget(List<string> failures, List<string> notes)
        {
            const int W = 520, FrameH = 440, StickyTop = 52, ActiveBaseH = FrameH - StickyTop;
            const int DocH = 1200;

            using (Bitmap doc = new Bitmap(W, DocH, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(doc))
                {
                    g.Clear(Color.White);
                    using (Font f = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold))
                    {
                        for (int i = 0; i < 24; i++)
                        {
                            int y = i * 50;
                            using (SolidBrush br = new SolidBrush(Color.FromArgb(255, 236, 240 + (i % 3) * 5, 248)))
                                g.FillRectangle(br, 16, y + 6, W - 54, 38);
                            using (SolidBrush tag = new SolidBrush(Color.FromArgb(255, (i * 47 + 30) % 200, (i * 83 + 50) % 200, 190)))
                                g.FillRectangle(tag, 24, y + 12, 18 + (i % 4) * 8, 26);
                            g.DrawString(string.Format("项目记录 #{0:00} — 动态滚动校验内容", i + 1), f, Brushes.Black, 86f, y + 14f);
                        }
                    }
                }

                int[] offsets = new int[] { 0, 120, 250, 390, 520 };
                int expectedH = FrameH + 520;
                using (ScrollCaptureEngine engine = new ScrollCaptureEngine())
                {
                    for (int i = 0; i < offsets.Length; i++)
                    {
                        using (Bitmap frame = new Bitmap(W, FrameH, PixelFormat.Format24bppRgb))
                        using (Graphics g = Graphics.FromImage(frame))
                        {
                            g.Clear(Color.White);
                            g.DrawImage(doc, new Rectangle(0, StickyTop, W, ActiveBaseH),
                                new Rectangle(0, offsets[i], W, ActiveBaseH), GraphicsUnit.Pixel);

                            // Fixed top sticky bar
                            using (SolidBrush hb = new SolidBrush(Color.FromArgb(255, 18, 52, 118)))
                                g.FillRectangle(hb, 0, 0, W, StickyTop);
                            using (Font hf = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold))
                                g.DrawString("STICKY TOP NAVBAR", hf, Brushes.White, 18f, 16f);

                            // Temporary bottom toast bar ONLY on frames 0 & 1 -> forces stickyFooter=40 then shrinks to 0!
                            if (i <= 1)
                            {
                                using (SolidBrush bb = new SolidBrush(Color.FromArgb(255, 42, 48, 60)))
                                    g.FillRectangle(bb, 0, FrameH - 40, W, 40);
                                using (Font bf = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold))
                                    g.DrawString("DISMISSIBLE COOKIE BANNER", bf, Brushes.White, 18f, FrameH - 30f);
                            }

                            // Right-edge moving scrollbar thumb (moves DOWN while content moves UP!)
                            using (SolidBrush track = new SolidBrush(Color.FromArgb(255, 240, 240, 242)))
                                g.FillRectangle(track, W - 14, StickyTop, 14, ActiveBaseH);
                            int thumbY = StickyTop + 10 + i * 58;
                            using (SolidBrush thumb = new SolidBrush(Color.FromArgb(255, 130, 130, 138)))
                                g.FillRectangle(thumb, W - 12, thumbY, 10, 64);

                            // Fixed floating circular back-to-top widget in bottom-right
                            using (SolidBrush fab = new SolidBrush(Color.FromArgb(255, 0, 122, 255)))
                                g.FillEllipse(fab, W - 64, FrameH - 96, 36, 36);

                            ScrollFrameResult r = engine.AddFrame(frame);
                            if (i > 0 && r.Status != ScrollFrameStatus.Stitched)
                                failures.Add(string.Format("FAIL_2A_Frame{0}Status({1})", i, r.Status));
                        }
                    }

                    if (engine.StickyFooterHeight != 0)
                        failures.Add("FAIL_2B_StickyFooterDidNotShrinkToZero(got=" + engine.StickyFooterHeight + ")");

                    using (Bitmap finalBmp = engine.BuildFinalImage())
                    {
                        if (Math.Abs(finalBmp.Height - expectedH) > 2)
                            failures.Add(string.Format("FAIL_2C_StickyShrinkHeightOff(got={0},exp={1})", finalBmp.Height, expectedH));

                        // Verify sticky top header never ghosts in middle
                        int ghostRows = 0;
                        for (int y = StickyTop + 12; y < finalBmp.Height - 20; y++)
                        {
                            Color c = finalBmp.GetPixel(12, y);
                            if (Math.Abs(c.R - 18) <= 3 && Math.Abs(c.G - 52) <= 3 && Math.Abs(c.B - 118) <= 3) ghostRows++;
                        }
                        if (ghostRows > 0) failures.Add("FAIL_2D_StickyHeaderGhosted(rows=" + ghostRows + ")");

                        notes.Add(string.Format("stickyShrink+scrollbar(h={0}/{1},ghost=0)", finalBmp.Height, expectedH));
                    }
                }
            }
        }

        private static void VerifyLowTextureAndUpwardBacktrack(List<string> failures, List<string> notes)
        {
            const int W = 480, FrameH = 400;
            using (Bitmap doc = new Bitmap(W, 1200, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(doc))
                {
                    g.Clear(Color.White);
                    using (Font f = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold))
                    {
                        for (int i = 0; i < 24; i++)
                        {
                            int y = i * 48;
                            g.DrawString(string.Format("段落行 {0:00} — ABCDEFG 1234567890 测试文本", i + 1), f, Brushes.Black, 24f, y + 10f);
                        }
                    }
                }

                using (ScrollCaptureEngine engine = new ScrollCaptureEngine())
                {
                    // Frame 0 at y=0, Frame 1 at y=140
                    using (Bitmap f0 = CropDoc(doc, 0, FrameH))
                    using (Bitmap f1 = CropDoc(doc, 140, FrameH))
                    using (Bitmap fUp = CropDoc(doc, 80, FrameH)) // user manually scrolled UP by 60px!
                    using (Bitmap fBlank = new Bitmap(W, FrameH, PixelFormat.Format24bppRgb))
                    using (Bitmap f2 = CropDoc(doc, 290, FrameH))
                    {
                        using (Graphics gb = Graphics.FromImage(fBlank)) gb.Clear(Color.White);

                        engine.AddFrame(f0);
                        ScrollFrameResult r1 = engine.AddFrame(f1);
                        if (r1.Status != ScrollFrameStatus.Stitched || Math.Abs(r1.DeltaY - 140) > 1)
                            failures.Add("FAIL_3A_InitialStitchOff");

                        // Feed upward-scrolled frame -> MUST detect ScrolledUp and NOT increment unchangedStreak or corrupt height!
                        int heightBeforeUp = engine.TotalHeight;
                        ScrollFrameResult rUp = engine.AddFrame(fUp);
                        if (rUp.Status != ScrollFrameStatus.ScrolledUp || engine.TotalHeight != heightBeforeUp)
                            failures.Add(string.Format("FAIL_3B_UpwardBacktrackFailed(status={0},h={1}/{2})", rUp.Status, engine.TotalHeight, heightBeforeUp));

                        // Feed 100% blank low-texture frame -> MUST LowConfidenceSkip, NOT hard-stitch garbage!
                        ScrollFrameResult rBlank = engine.AddFrame(fBlank);
                        if (rBlank.Status != ScrollFrameStatus.LowConfidenceSkip || engine.TotalHeight != heightBeforeUp)
                            failures.Add(string.Format("FAIL_3C_BlankFrameNotSkipped(status={0})", rBlank.Status));

                        // Now feed real next frame at y=290 -> cross-frame anchor against f1(y=140) MUST stitch exact dy=150!
                        ScrollFrameResult r2 = engine.AddFrame(f2);
                        if (r2.Status != ScrollFrameStatus.Stitched || Math.Abs(r2.DeltaY - 150) > 1)
                            failures.Add(string.Format("FAIL_3D_CrossFrameAnchorFailed(status={0},dy={1})", r2.Status, r2.DeltaY));

                        notes.Add(string.Format("upward+blankAnchor(up={0},blank={1},anchorDy={2})", rUp.Status, rBlank.Status, r2.DeltaY));
                    }
                }
            }
        }

        private static void VerifyDarkCodeEditorStitch(List<string> failures, List<string> notes)
        {
            const int W = 540, FrameH = 420, TabBarH = 36, ActiveH = FrameH - TabBarH;
            using (Bitmap codeDoc = new Bitmap(W, 1100, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(codeDoc))
                {
                    g.Clear(Color.FromArgb(255, 30, 30, 34));
                    using (Font f = new Font("Consolas", 10.5f, FontStyle.Regular))
                    using (SolidBrush kw = new SolidBrush(Color.FromArgb(255, 86, 156, 214)))
                    using (SolidBrush str = new SolidBrush(Color.FromArgb(255, 206, 145, 120)))
                    using (SolidBrush ln = new SolidBrush(Color.FromArgb(255, 130, 134, 142)))
                    {
                        for (int i = 0; i < 42; i++)
                        {
                            int y = i * 25 + 4;
                            g.DrawString(string.Format("{0,3}", i + 1), f, ln, 10f, y);
                            g.DrawString("public static int ComputeLine_" + i, f, kw, 54f, y);
                            g.DrawString("(\"token_" + (i * 17) + "\");", f, str, 300f, y);
                        }
                    }
                }

                int[] offsets = new int[] { 0, 145, 295, 450 };
                using (ScrollCaptureEngine engine = new ScrollCaptureEngine())
                {
                    for (int i = 0; i < offsets.Length; i++)
                    {
                        using (Bitmap frame = new Bitmap(W, FrameH, PixelFormat.Format24bppRgb))
                        using (Graphics g = Graphics.FromImage(frame))
                        {
                            g.DrawImage(codeDoc, new Rectangle(0, TabBarH, W, ActiveH), new Rectangle(0, offsets[i], W, ActiveH), GraphicsUnit.Pixel);
                            using (SolidBrush tb = new SolidBrush(Color.FromArgb(255, 42, 42, 48)))
                                g.FillRectangle(tb, 0, 0, W, TabBarH);
                            using (Font tf = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
                                g.DrawString("ScrollCaptureEngine.cs  ×", tf, Brushes.White, 16f, 9f);

                            ScrollFrameResult r = engine.AddFrame(frame);
                            if (i > 0 && r.Status != ScrollFrameStatus.Stitched)
                                failures.Add("FAIL_4A_DarkCodeFrame" + i + "Failed(" + r.Status + ")");
                        }
                    }

                    using (Bitmap finalBmp = engine.BuildFinalImage())
                    {
                        int expH = FrameH + 450;
                        if (Math.Abs(finalBmp.Height - expH) > 2)
                            failures.Add(string.Format("FAIL_4B_DarkCodeHeightOff(got={0},exp={1})", finalBmp.Height, expH));
                        notes.Add(string.Format("darkCode(h={0}/{1},tabH={2})", finalBmp.Height, expH, engine.StickyHeaderHeight));
                    }
                }
            }
        }

        private static void VerifyOverlayStateMachineAndClipboard(List<string> failures, List<string> notes)
        {
            Rectangle captureRect = new Rectangle(180, 120, 640, 420);
            Rectangle workArea = new Rectangle(0, 0, 1920, 1040);

            // 5A. Optimal toolbar placement strictly outside captureRect
            Point locBelow = ScrollCaptureOverlay.ComputeOptimalBarLocation(captureRect, new Size(460, 42), workArea, 1f);
            Rectangle barRectBelow = new Rectangle(locBelow, new Size(460, 42));
            if (barRectBelow.IntersectsWith(captureRect) || locBelow.Y < captureRect.Bottom)
                failures.Add("FAIL_5A_ToolbarNotPlacedCleanlyBelow");

            Rectangle bottomRect = new Rectangle(180, 610, 640, 420);
            Point locAbove = ScrollCaptureOverlay.ComputeOptimalBarLocation(bottomRect, new Size(460, 42), workArea, 1f);
            if (new Rectangle(locAbove, new Size(460, 42)).IntersectsWith(bottomRect) || locAbove.Y + 42 > bottomRect.Top)
                failures.Add("FAIL_5B_ToolbarNotPlacedCleanlyAbove");

            // 5B. Hover-never-pauses, Pause <-> Resume, Manual wheel takeover, ReachedBottom -> Resume, 1-click Copy!
            using (Bitmap doc = new Bitmap(320, 900, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(doc))
                {
                    g.Clear(Color.White);
                    using (Font f = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold))
                        for (int i = 0; i < 20; i++) g.DrawString("State Test Row #" + (i + 1), f, Brushes.Black, 20f, i * 44f + 8f);
                }

                using (ScrollCaptureOverlay ov = new ScrollCaptureOverlay(new Rectangle(100, 100, 320, 300), true, false))
                {
                    if (!ov.VerifyNonActivatingStyleForTest())
                        failures.Add("FAIL_5C_OverlayMissingNoActivateExStyle");

                    ov.StartAutoTimerForTest();
                    using (Bitmap f0 = CropDoc(doc, 0, 300))
                    using (Bitmap f1 = CropDoc(doc, 110, 300))
                    using (Bitmap f2 = CropDoc(doc, 220, 300))
                    using (Bitmap f3 = CropDoc(doc, 340, 300))
                    {
                        ov.FeedFrameForTest(f0);
                        ov.FeedFrameForTest(f1);

                        // Hovering Pause ("toggle") & other buttons MUST NEVER pause or disable auto-scroll!
                        for (int k = 0; k < 5; k++)
                        {
                            ov.SimulateHoverOverButtonForTest("toggle");
                            ov.SimulateHoverOverButtonForTest("confirm");
                            ov.SimulateHoverOverButtonForTest("toggle");
                        }
                        if (ov.CurrentState != ScrollCaptureState.Scrolling || !ov.IsAutoScrollRunning || ov.IsPauseButtonShowingResume)
                            failures.Add("FAIL_5D_HoverPausedAutoScroll");

                        // Click Pause -> transitions to Paused and immediately switches button to Resume!
                        ov.SimulateClickButtonForTest("toggle");
                        if (ov.CurrentState != ScrollCaptureState.Paused || ov.IsAutoScrollRunning || !ov.IsPauseButtonShowingResume)
                            failures.Add("FAIL_5E_ClickPauseFailed");

                        // Manual wheel during Paused -> ManualScrolling -> stitches f2 -> idle -> Paused with Resume still visible!
                        ov.SimulateManualWheelForTest();
                        if (ov.CurrentState != ScrollCaptureState.ManualScrolling)
                            failures.Add("FAIL_5F_ManualWheelTakeoverFailed");
                        ov.FeedFrameForTest(f2);
                        ov.SimulateManualIdleEndForTest();
                        if (ov.CurrentState != ScrollCaptureState.Paused || !ov.IsPauseButtonShowingResume || ov.TotalStitchedHeight < 518)
                            failures.Add("FAIL_5G_ManualIdleReturnPausedFailed(h=" + ov.TotalStitchedHeight + ")");

                        // Click Resume -> immediately resumes Scrolling and stitches f3!
                        ov.SimulateClickButtonForTest("toggle");
                        if (ov.CurrentState != ScrollCaptureState.Scrolling || !ov.IsAutoScrollRunning || ov.IsPauseButtonShowingResume)
                            failures.Add("FAIL_5H_ClickResumeFailed");
                        ov.FeedFrameForTest(f3);

                        // 3 identical frames -> ReachedBottom (MUST stay open, keep Resume visible & functional!)
                        ov.FeedFrameForTest(f3);
                        ov.FeedFrameForTest(f3);
                        ov.FeedFrameForTest(f3);
                        if (ov.CurrentState != ScrollCaptureState.ReachedBottom || !ov.IsPauseButtonShowingResume || ov.Outcome.Action != ScrollFinishAction.Cancelled)
                            failures.Add("FAIL_5I_ReachedBottomStateBroken(state=" + ov.CurrentState + ")");

                        // Resume from ReachedBottom MUST work cleanly!
                        ov.SimulateClickButtonForTest("toggle");
                        if (ov.CurrentState != ScrollCaptureState.Scrolling || !ov.IsAutoScrollRunning)
                            failures.Add("FAIL_5J_ResumeFromBottomFailed");

                        // 1-click Confirm ("confirm") -> instant CopyToClipboard outcome with complete Bitmap!
                        ov.SimulateClickButtonForTest("confirm");
                        if (ov.Outcome == null || ov.Outcome.Action != ScrollFinishAction.CopyToClipboard || ov.Outcome.Image == null || Math.Abs(ov.Outcome.Image.Height - 640) > 2)
                            failures.Add("FAIL_5K_OneClickConfirmCopyFailed");
                        else
                        {
                            // Verify real clipboard write carries CF_DIB + PNG and NO monitor-exclude blocker!
                            Form helper = new Form { Size = new Size(1, 1), Location = new Point(-32000, -32000), ShowInTaskbar = false, Opacity = 0.01 };
                            ClipboardSnapshot backup = null;
                            try
                            {
                                IntPtr hwnd = helper.Handle;
                                backup = NativeClipboard.CaptureSnapshot(hwnd, true);
                                uint seq;
                                bool okW = NativeClipboard.WriteStandaloneImageClipboard(hwnd, ov.Outcome.Image, out seq);
                                if (!okW || !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB) ||
                                    !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_PNG) ||
                                    NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_EXCLUDE_MONITOR))
                                {
                                    failures.Add("FAIL_5L_ClipboardFormatsInvalid");
                                }
                            }
                            finally
                            {
                                if (backup != null && backup.Entries.Count > 0)
                                {
                                    uint tmp;
                                    NativeClipboard.WriteProjectedClipboard(helper.Handle, backup, null, null, true, false, 0, out tmp);
                                }
                                helper.Dispose();
                            }
                            ov.Outcome.Dispose();
                        }
                    }
                }

                // Verify Cancel, Pin, Save, Annotate, OCR 1-click exits too
                string[] btnIds = new string[] { "cancel", "pin", "save", "annotate", "ocr" };
                ScrollFinishAction[] expActs = new ScrollFinishAction[] { ScrollFinishAction.Cancelled, ScrollFinishAction.Pin, ScrollFinishAction.SavePng, ScrollFinishAction.Annotate, ScrollFinishAction.Ocr };
                using (Bitmap f0 = CropDoc(doc, 0, 300))
                {
                    for (int i = 0; i < btnIds.Length; i++)
                    {
                        using (ScrollCaptureOverlay ov = new ScrollCaptureOverlay(new Rectangle(100, 100, 320, 300), true, true))
                        {
                            ov.FeedFrameForTest(f0);
                            ov.SimulateClickButtonForTest(btnIds[i]);
                            if (ov.Outcome.Action != expActs[i])
                                failures.Add("FAIL_5M_ActionMismatch_" + btnIds[i]);
                            ov.Outcome.Dispose();
                        }
                    }
                }
            }

            notes.Add("overlayUX(hoverNoPause=OK,pauseResume=OK,bottomRecovery=OK,oneClickCopy=OK)");
        }

        private static void VerifyScrollPerfAndZeroGdiLeak(List<string> failures, List<string> notes)
        {
            const int W = 1200, FrameH = 700, DocH = 3800;
            int gapS, gapE;
            using (Bitmap doc = BuildSyntheticWpsTwoPageDoc(W, DocH, out gapS, out gapE))
            {
                // Pre-build 16 watermarked frames outside timing loop so we benchmark pure stitch engine cost
                var frames = new List<Bitmap>(16);
                try
                {
                    for (int i = 0; i < 16; i++)
                    {
                        Bitmap f = new Bitmap(W, FrameH, PixelFormat.Format24bppRgb);
                        using (Graphics g = Graphics.FromImage(f))
                        {
                            g.DrawImage(doc, new Rectangle(0, 0, W, FrameH), new Rectangle(0, i * 180, W, FrameH), GraphicsUnit.Pixel);
                            DrawStaticEnterpriseWatermarkAndViewportBorders(g, W, FrameH, true);
                        }
                        frames.Add(f);
                    }

                    // JIT warmup
                    using (ScrollCaptureEngine warm = new ScrollCaptureEngine())
                    {
                        warm.AddFrame(frames[0]);
                        warm.AddFrame(frames[1]);
                        using (Bitmap wb = warm.BuildFinalImage()) { }
                    }

                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    uint gdiBefore;
                    using (Process p = Process.GetCurrentProcess()) gdiBefore = Program.GetGuiResources(p.Handle, 0);

                    Stopwatch sw = Stopwatch.StartNew();
                    int stitchOps = 0;
                    string perfDiag = "";
                    for (int cycle = 0; cycle < 3; cycle++)
                    {
                        using (ScrollCaptureEngine engine = new ScrollCaptureEngine())
                        {
                            for (int i = 0; i < frames.Count; i++)
                            {
                                ScrollFrameResult r = engine.AddFrame(frames[i]);
                                if (i > 0)
                                {
                                    stitchOps++;
                                    if (cycle == 0 && Math.Abs(r.DeltaY - 180) > 1)
                                        perfDiag += string.Format("f{0}:dy={1}(mad={2:F2},tex={3:F2}) ", i, r.DeltaY, r.BestMad, r.TexturedMad);
                                }
                                if (i > 0 && r.Status != ScrollFrameStatus.Stitched)
                                    failures.Add(string.Format("FAIL_6A_PerfCycle{0}Frame{1}({2})", cycle, i, r.Status));
                            }
                            using (Bitmap thumb = engine.RenderLivePreviewThumbnail(180, 240)) { }
                            using (Bitmap finalBmp = engine.BuildFinalImage())
                            {
                                if (finalBmp == null || Math.Abs(finalBmp.Height - (FrameH + 15 * 180)) > 2)
                                    failures.Add(string.Format("FAIL_6B_PerfCycleHeightOff(got={0},exp={1},{2})", finalBmp != null ? finalBmp.Height : 0, FrameH + 15 * 180, perfDiag));
                            }
                        }
                    }
                    sw.Stop();

                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    uint gdiAfter;
                    using (Process p = Process.GetCurrentProcess()) gdiAfter = Program.GetGuiResources(p.Handle, 0);
                    int gdiDelta = (int)gdiAfter - (int)gdiBefore;

                    double avgMs = sw.Elapsed.TotalMilliseconds / Math.Max(1, stitchOps);
                    if (avgMs > 60.0)
                        failures.Add(string.Format("FAIL_6C_TooSlow(avg={0:F2}ms)", avgMs));
                    if (Math.Abs(gdiDelta) > 2)
                        failures.Add("FAIL_6D_GdiLeak(delta=" + gdiDelta + ")");

                    notes.Add(string.Format("perf(1200x700 avg={0:F2}ms/frame,gdiDelta={1})", avgMs, gdiDelta));
                }
                finally
                {
                    for (int i = 0; i < frames.Count; i++) frames[i].Dispose();
                }
            }
        }

        private static Bitmap CropDoc(Bitmap doc, int offsetY, int height)
        {
            Bitmap f = new Bitmap(doc.Width, height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(f))
                g.DrawImage(doc, new Rectangle(0, 0, doc.Width, height), new Rectangle(0, offsetY, doc.Width, height), GraphicsUnit.Pixel);
            return f;
        }
    }
}
#endif
