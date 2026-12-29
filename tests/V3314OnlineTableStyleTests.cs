#if SNAPDECK_TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;

namespace TableClipImg
{
    internal static partial class SnapDeckSelfTests
    {
        private static Bitmap RenderHtmlToBitmap(string html, double scale = 1.5)
        {
            var cfg = new AppSettings { RenderScale = scale, IncludeSingleCell = true };
            RenderResult r = FastGdiTableRenderer.RenderTableHtml(html, cfg, true);
            if (r == null || r.Skipped || r.PngBytes == null)
                throw new InvalidOperationException("RenderTableHtml failed: " + (r != null ? r.Reason : "null"));
            using (var ms = new MemoryStream(r.PngBytes))
            using (var tmp = new Bitmap(ms))
                return new Bitmap(tmp);
        }

        private static int CountPixelDiffInRect(Bitmap a, Bitmap b, Rectangle rect)
        {
            if (a.Width != b.Width || a.Height != b.Height) return -1;
            int x0 = Math.Max(0, rect.Left), x1 = Math.Min(a.Width, rect.Right);
            int y0 = Math.Max(0, rect.Top), y1 = Math.Min(a.Height, rect.Bottom);
            int diff = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                    if (a.GetPixel(x, y).ToArgb() != b.GetPixel(x, y).ToArgb()) diff++;
            return diff;
        }

        private static int CountRedPixelsInRect(Bitmap bmp, Rectangle rect)
        {
            int x0 = Math.Max(0, rect.Left), x1 = Math.Min(bmp.Width, rect.Right);
            int y0 = Math.Max(0, rect.Top), y1 = Math.Min(bmp.Height, rect.Bottom);
            int cnt = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    Color c = bmp.GetPixel(x, y);
                    if (c.R >= 180 && c.R - c.G >= 90 && c.R - c.B >= 90) cnt++;
                }
            return cnt;
        }

        private static void MeasureDarkInkCentroid(Bitmap bmp, Rectangle rect, out double avgX, out double avgY, out int count)
        {
            int x0 = Math.Max(0, rect.Left), x1 = Math.Min(bmp.Width, rect.Right);
            int y0 = Math.Max(0, rect.Top), y1 = Math.Min(bmp.Height, rect.Bottom);
            double sx = 0, sy = 0; count = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    Color c = bmp.GetPixel(x, y);
                    double lum = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
                    if (lum < 160.0) { sx += x; sy += y; count++; }
                }
            avgX = count > 0 ? sx / count : -1;
            avgY = count > 0 ? sy / count : -1;
        }

        private static int CountDarkInkPixels(Bitmap bmp, Rectangle rect)
        {
            int x0 = Math.Max(0, rect.Left), x1 = Math.Min(bmp.Width, rect.Right);
            int y0 = Math.Max(0, rect.Top), y1 = Math.Min(bmp.Height, rect.Bottom);
            int cnt = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    Color c = bmp.GetPixel(x, y);
                    if (0.299 * c.R + 0.587 * c.G + 0.114 * c.B < 180.0) cnt++;
                }
            return cnt;
        }

        private static int MaxHorizontalDarkRunInMiddleBand(Bitmap bmp, Rectangle rect)
        {
            int x0 = Math.Max(0, rect.Left), x1 = Math.Min(bmp.Width, rect.Right);
            int y0 = Math.Max(0, rect.Top + rect.Height / 3), y1 = Math.Min(bmp.Height, rect.Bottom - rect.Height / 3);
            int best = 0;
            for (int y = y0; y < y1; y++)
            {
                int cur = 0;
                for (int x = x0; x < x1; x++)
                {
                    Color c = bmp.GetPixel(x, y);
                    if (0.299 * c.R + 0.587 * c.G + 0.114 * c.B < 190.0) { cur++; if (cur > best) best = cur; }
                    else cur = 0;
                }
            }
            return best;
        }

        private static int RunV3314OnlineTableStyleTest(string reportPath)
        {
            var failures = new List<string>();
            var details = new List<string>();
            try
            {
                FastGdiTableRenderer.PreWarm();

                // =========================================================================
                // SUB 1: Strikethrough (Whole-cell inline/class/text-decoration-line/semantic,
                //        Partial-cell isolation, inline propagation and inline-block isolation, Multi-line wrap)
                // =========================================================================
                string htmlPlain = "<html><body><table><tr><td>1 1 1   2 2 2   3 3 3</td><td>对照无样式</td></tr></table></body></html>";
                string htmlTdInline = "<html><body><table><tr><td style=\"text-decoration:line-through\">1 1 1   2 2 2   3 3 3</td><td>对照无样式</td></tr></table></body></html>";
                string htmlTdLine = "<html><body><table><tr><td style=\"text-decoration-line:line-through\">1 1 1   2 2 2   3 3 3</td><td>对照无样式</td></tr></table></body></html>";
                string htmlClsDec = "<html><head><style>.d1{text-decoration:line-through;}</style></head><body><table><tr><td class=\"d1\">1 1 1   2 2 2   3 3 3</td><td>对照无样式</td></tr></table></body></html>";
                string htmlClsLine = "<html><head><style>.d2{text-decoration-line:line-through;}</style></head><body><table><tr><td class=\"d2\">1 1 1   2 2 2   3 3 3</td><td>对照无样式</td></tr></table></body></html>";
                string htmlSemS = "<html><body><table><tr><td><s>1 1 1   2 2 2   3 3 3</s></td><td>对照无样式</td></tr></table></body></html>";
                string htmlSemDel = "<html><body><table><tr><td><del>1 1 1   2 2 2   3 3 3</del></td><td>对照无样式</td></tr></table></body></html>";
                string htmlSemStrike = "<html><body><table><tr><td><strike>1 1 1   2 2 2   3 3 3</strike></td><td>对照无样式</td></tr></table></body></html>";
                string htmlPartialDel = "<html><body><table><tr><td>1 1 1   <del>2 2 2</del>   3 3 3</td><td>对照无样式</td></tr></table></body></html>";
                string htmlChildNone = "<html><body><table><tr><td style=\"text-decoration:line-through\">1 1 1   <span style=\"text-decoration:none\">2 2 2</span>   3 3 3</td><td>对照无样式</td></tr></table></body></html>";
                string htmlChildBlock = htmlChildNone.Replace("<span style=\"", "<span style=\"display:inline-block;");
                string htmlChildLineNone = "<html><body><table><tr><td style=\"text-decoration-line:line-through\">1 1 1   <span style=\"text-decoration-line:none\">2 2 2</span>   3 3 3</td><td>对照无样式</td></tr></table></body></html>";

                using (Bitmap bPlain = RenderHtmlToBitmap(htmlPlain))
                using (Bitmap bTdInline = RenderHtmlToBitmap(htmlTdInline))
                using (Bitmap bTdLine = RenderHtmlToBitmap(htmlTdLine))
                using (Bitmap bClsDec = RenderHtmlToBitmap(htmlClsDec))
                using (Bitmap bClsLine = RenderHtmlToBitmap(htmlClsLine))
                using (Bitmap bSemS = RenderHtmlToBitmap(htmlSemS))
                using (Bitmap bSemDel = RenderHtmlToBitmap(htmlSemDel))
                using (Bitmap bSemStrike = RenderHtmlToBitmap(htmlSemStrike))
                using (Bitmap bPartial = RenderHtmlToBitmap(htmlPartialDel))
                using (Bitmap bChildNone = RenderHtmlToBitmap(htmlChildNone))
                using (Bitmap bChildLineNone = RenderHtmlToBitmap(htmlChildLineNone))
                using (Bitmap bChildBlock = RenderHtmlToBitmap(htmlChildBlock))
                {
                    Rectangle fullRect = new Rectangle(0, 0, bPlain.Width, bPlain.Height);
                    int dTd = CountPixelDiffInRect(bPlain, bTdInline, fullRect);
                    int dTdLine = CountPixelDiffInRect(bPlain, bTdLine, fullRect);
                    int dCls = CountPixelDiffInRect(bPlain, bClsDec, fullRect);
                    int dClsLine = CountPixelDiffInRect(bPlain, bClsLine, fullRect);
                    int dS = CountPixelDiffInRect(bPlain, bSemS, fullRect);
                    int dDel = CountPixelDiffInRect(bPlain, bSemDel, fullRect);
                    int dStrike = CountPixelDiffInRect(bPlain, bSemStrike, fullRect);
                    int dPart = CountPixelDiffInRect(bPlain, bPartial, fullRect);
                    int dPartVsWhole = CountPixelDiffInRect(bTdInline, bPartial, fullRect);

                    if (dTd <= 50) failures.Add("FAIL_1A_TdInlineLineThroughLost(" + dTd + ")");
                    if (dTdLine != dTd) failures.Add("FAIL_1B_TextDecorationLineMismatch(" + dTdLine + "!=" + dTd + ")");
                    if (dCls != dTd) failures.Add("FAIL_1C_CssClassLineThroughMismatch(" + dCls + "!=" + dTd + ")");
                    if (dClsLine != dTd) failures.Add("FAIL_1D_CssClassTextDecLineMismatch(" + dClsLine + "!=" + dTd + ")");
                    if (dS != dTd || dDel != dTd || dStrike != dTd) failures.Add("FAIL_1E_SemanticStrikeTagsMismatch");
                    if (dPart <= 20 || dPartVsWhole <= 50) failures.Add(string.Format("FAIL_1F_PartialDelNotScoped(part={0},vsWhole={1},whole={2})", dPart, dPartVsWhole, dTd));

                    // Spatial isolation inside cell 0 ("1 1 1" | "2 2 2" | "3 3 3") + adjacent cell 1 ("对照无样式")
                    // Plain spaced digits have ZERO continuous horizontal bar > 14px in middle band;
                    // strikethrough draws a continuous horizontal bar >= 25px right across the gaps!
                    int cell0Right = -1;
                    for (int x = 30; x < bPlain.Width - 20; x++)
                    {
                        Color c = bPlain.GetPixel(x, 20);
                        if (Math.Abs(c.R - 212) <= 4 && Math.Abs(c.G - 216) <= 4 && Math.Abs(c.B - 223) <= 4)
                        {
                            Color c2 = bPlain.GetPixel(x, bPlain.Height - 22);
                            if (Math.Abs(c2.R - 212) <= 4 && Math.Abs(c2.G - 216) <= 4 && Math.Abs(c2.B - 223) <= 4)
                            { cell0Right = x; break; }
                        }
                    }
                    if (cell0Right <= 40) failures.Add("FAIL_1G_CouldNotLocateCellDivider");
                    else
                    {
                        int cell0Left = 18;
                        int cw = cell0Right - cell0Left;
                        Rectangle leftRun = new Rectangle(cell0Left + 2, 18, cw / 3 - 4, bPlain.Height - 36);
                        Rectangle midRun = new Rectangle(cell0Left + cw / 3, 18, cw / 3, bPlain.Height - 36);
                        Rectangle rightRun = new Rectangle(cell0Left + (cw * 2) / 3 + 2, 18, cw / 3 - 4, bPlain.Height - 36);
                        Rectangle cell1Rect = new Rectangle(cell0Right + 2, 18, bPlain.Width - cell0Right - 20, bPlain.Height - 36);

                        int plainBarM = MaxHorizontalDarkRunInMiddleBand(bPlain, midRun);
                        int wholeBarL = MaxHorizontalDarkRunInMiddleBand(bTdInline, leftRun);
                        int wholeBarM = MaxHorizontalDarkRunInMiddleBand(bTdInline, midRun);
                        int wholeBarR = MaxHorizontalDarkRunInMiddleBand(bTdInline, rightRun);
                        int partBarL = MaxHorizontalDarkRunInMiddleBand(bPartial, leftRun);
                        int partBarM = MaxHorizontalDarkRunInMiddleBand(bPartial, midRun);
                        int partBarR = MaxHorizontalDarkRunInMiddleBand(bPartial, rightRun);
                        int diffLeft = CountPixelDiffInRect(bPlain, bPartial, leftRun);
                        int diffAdjCell = CountPixelDiffInRect(bPlain, bPartial, cell1Rect);
                        int diffAdjWhole = CountPixelDiffInRect(bPlain, bTdInline, cell1Rect);

                        if (plainBarM >= 14 || wholeBarL < 22 || wholeBarM < 22 || wholeBarR < 22)
                            failures.Add(string.Format("FAIL_1H_StrikeBarDetectorBaselineUnexpected(plainM={0},wL={1},wM={2},wR={3})", plainBarM, wholeBarL, wholeBarM, wholeBarR));
                        if (partBarM < 22 || partBarL >= 14 || partBarR >= 14 || diffLeft != 0)
                            failures.Add(string.Format("FAIL_1I_PartialDelLeakedInSameCell(barL={0},barM={1},barR={2},diffL={3})", partBarL, partBarM, partBarR, diffLeft));
                        if (diffAdjCell != 0 || diffAdjWhole != 0)
                            failures.Add(string.Format("FAIL_1J_StrikethroughLeakedToAdjacentCell(part={0},whole={1})", diffAdjCell, diffAdjWhole));

                        // Chromium propagates a parent decoration through ordinary spans, but not through inline-block.
                        int childBarL = MaxHorizontalDarkRunInMiddleBand(bChildNone, leftRun);
                        int childBarM = MaxHorizontalDarkRunInMiddleBand(bChildNone, midRun);
                        int childBarR = MaxHorizontalDarkRunInMiddleBand(bChildNone, rightRun);
                        int childLineMatch = CountPixelDiffInRect(bChildNone, bChildLineNone, fullRect);
                        int fullDiff = CountPixelDiffInRect(bTdInline, bChildNone, fullRect);
                        if (childBarL < 22 || childBarM < 22 || childBarR < 22 || childLineMatch != 0 || fullDiff != 0)
                            failures.Add(string.Format("FAIL_1K_ChildTextDecorationNoneBroken(barL={0},barM={1},barR={2},lineEq={3},fullDiff={4})",
                                childBarL, childBarM, childBarR, childLineMatch, fullDiff));
                        int blockL = MaxHorizontalDarkRunInMiddleBand(bChildBlock, leftRun);
                        int blockM = MaxHorizontalDarkRunInMiddleBand(bChildBlock, midRun);
                        int blockR = MaxHorizontalDarkRunInMiddleBand(bChildBlock, rightRun);
                        if (blockL < 22 || blockM >= 14 || blockR < 22 || CountPixelDiffInRect(bPlain, bChildBlock, cell1Rect) != 0)
                            failures.Add(string.Format("FAIL_1K_InlineBlockDecoration(barL={0},barM={1},barR={2})", blockL, blockM, blockR));
                    }

                    // Multi-line wrapped partial strikethrough
                    string wrapPlain = "<html><body><table><tr><td>第一段普通前缀文字说明，然后第二段超长价格和历史备注信息会自动换行显示，最后恢复普通后缀文字。</td><td>短列</td></tr></table></body></html>";
                    string wrapDel = "<html><body><table><tr><td>第一段普通前缀文字说明，然后<del>第二段超长价格和历史备注信息会自动换行显示</del>，最后恢复普通后缀文字。</td><td>短列</td></tr></table></body></html>";
                    using (Bitmap bWrapP = RenderHtmlToBitmap(wrapPlain))
                    using (Bitmap bWrapD = RenderHtmlToBitmap(wrapDel))
                    {
                        int dWrap = CountPixelDiffInRect(bWrapP, bWrapD, new Rectangle(0, 0, bWrapP.Width, bWrapP.Height));
                        if (bWrapD.Height <= bPlain.Height + 18 || dWrap <= 60)
                            failures.Add(string.Format("FAIL_1L_MultiLineWrapPartialDelFailed(h={0},plainH={1},diff={2})", bWrapD.Height, bPlain.Height, dWrap));
                    }

                    details.Add(string.Format("SUB1_OK wholeDel={0}px partialDel={1}px isolated(L=0,R=0,adj=0) inlinePropagation=OK inlineBlock=OK multiLineWrap=OK", dTd, dPart));
                }

                // =========================================================================
                // SUB 2: Underline (<u>, <ins>, text-decoration, text-decoration-line) & Combined underline + line-through
                // =========================================================================
                string htmlUPlain = "<html><body><table><tr><td>价格指标说明</td><td>B</td></tr></table></body></html>";
                string htmlUInline = "<html><body><table><tr><td style=\"text-decoration:underline\">价格指标说明</td><td>B</td></tr></table></body></html>";
                string htmlULine = "<html><body><table><tr><td style=\"text-decoration-line:underline\">价格指标说明</td><td>B</td></tr></table></body></html>";
                string htmlUTag = "<html><body><table><tr><td><u>价格指标说明</u></td><td>B</td></tr></table></body></html>";
                string htmlInsTag = "<html><body><table><tr><td><ins>价格指标说明</ins></td><td>B</td></tr></table></body></html>";
                string htmlStrikeOnly = "<html><body><table><tr><td style=\"text-decoration:line-through\">价格指标说明</td><td>B</td></tr></table></body></html>";
                string htmlBothCss = "<html><body><table><tr><td style=\"text-decoration:underline line-through\">价格指标说明</td><td>B</td></tr></table></body></html>";
                string htmlBothNest = "<html><body><table><tr><td><u><s>价格指标说明</s></u></td><td>B</td></tr></table></body></html>";

                using (Bitmap bUP = RenderHtmlToBitmap(htmlUPlain))
                using (Bitmap bUI = RenderHtmlToBitmap(htmlUInline))
                using (Bitmap bUL = RenderHtmlToBitmap(htmlULine))
                using (Bitmap bUT = RenderHtmlToBitmap(htmlUTag))
                using (Bitmap bIns = RenderHtmlToBitmap(htmlInsTag))
                using (Bitmap bSO = RenderHtmlToBitmap(htmlStrikeOnly))
                using (Bitmap bBC = RenderHtmlToBitmap(htmlBothCss))
                using (Bitmap bBN = RenderHtmlToBitmap(htmlBothNest))
                {
                    Rectangle rU = new Rectangle(0, 0, bUP.Width, bUP.Height);
                    int dU = CountPixelDiffInRect(bUP, bUI, rU);
                    if (dU <= 40 || CountPixelDiffInRect(bUI, bUL, rU) != 0 ||
                        CountPixelDiffInRect(bUI, bUT, rU) != 0 || CountPixelDiffInRect(bUI, bIns, rU) != 0)
                        failures.Add("FAIL_2A_UnderlineVariantsMismatch(" + dU + ")");

                    int dBothVsPlain = CountPixelDiffInRect(bUP, bBC, rU);
                    int dBothVsU = CountPixelDiffInRect(bUI, bBC, rU);
                    int dBothVsS = CountPixelDiffInRect(bSO, bBC, rU);
                    int dBothNest = CountPixelDiffInRect(bBC, bBN, rU);
                    if (dBothVsPlain <= 80 || dBothVsU <= 40 || dBothVsS <= 40 || dBothNest != 0)
                        failures.Add(string.Format("FAIL_2B_CombinedUnderlineStrikeFailed(vsP={0},vsU={1},vsS={2},nest={3})",
                            dBothVsPlain, dBothVsU, dBothVsS, dBothNest));
                    details.Add(string.Format("SUB2_OK underline={0}px combined={1}px(vsU={2},vsS={3})", dU, dBothVsPlain, dBothVsU, dBothVsS));
                }

                // =========================================================================
                // SUB 3: Partial Bold / Italic / Color Isolation + RGBA Alpha Compositing + Hex/Named Colors
                // =========================================================================
                string htmlPBPlain = "<html><body><table><tr><td>普通文字 重点词 普通文字</td><td>对照</td></tr></table></body></html>";
                string htmlPBPart = "<html><body><table><tr><td>普通文字 <b>重点词</b> 普通文字</td><td>对照</td></tr></table></body></html>";
                string htmlPBAll = "<html><body><table><tr><td style=\"font-weight:bold\">普通文字 重点词 普通文字</td><td>对照</td></tr></table></body></html>";
                string htmlPIPart = "<html><body><table><tr><td>普通文字 <i>重点词</i> 普通文字</td><td>对照</td></tr></table></body></html>";
                string htmlPCPart = "<html><body><table><tr><td>普通文字 <span style=\"color:#dc2626\">重点词</span> 普通文字</td><td>对照</td></tr></table></body></html>";
                string htmlPCAll = "<html><body><table><tr><td style=\"color:#dc2626\">普通文字 重点词 普通文字</td><td>对照</td></tr></table></body></html>";

                using (Bitmap bP = RenderHtmlToBitmap(htmlPBPlain))
                using (Bitmap bBP = RenderHtmlToBitmap(htmlPBPart))
                using (Bitmap bBA = RenderHtmlToBitmap(htmlPBAll))
                using (Bitmap bIP = RenderHtmlToBitmap(htmlPIPart))
                using (Bitmap bCP = RenderHtmlToBitmap(htmlPCPart))
                using (Bitmap bCA = RenderHtmlToBitmap(htmlPCAll))
                {
                    // Partial bold MUST differ from BOTH plain AND whole-cell bold!
                    if (bBP.Width == bBA.Width && bBP.Height == bBA.Height &&
                        CountPixelDiffInRect(bBP, bBA, new Rectangle(0, 0, bBP.Width, bBP.Height)) <= 50)
                        failures.Add("FAIL_3A_PartialBoldPollutedWholeCell");
                    if (bBP.Width == bP.Width && bBP.Height == bP.Height &&
                        CountPixelDiffInRect(bBP, bP, new Rectangle(0, 0, bBP.Width, bBP.Height)) <= 30)
                        failures.Add("FAIL_3B_PartialBoldNotRendered");
                    if (bIP.Width == bP.Width && bIP.Height == bP.Height &&
                        CountPixelDiffInRect(bIP, bP, new Rectangle(0, 0, bIP.Width, bIP.Height)) <= 20)
                        failures.Add("FAIL_3C_PartialItalicNotRendered");

                    // Partial red color: red pixels MUST exist ONLY in middle section of cell 0, NEVER in left/right/cell 1!
                    int dPartVsAllRed = CountPixelDiffInRect(bCP, bCA, new Rectangle(0, 0, bCP.Width, bCP.Height));
                    if (dPartVsAllRed <= 100) failures.Add("FAIL_3D_PartialColorPollutedWholeCell(" + dPartVsAllRed + ")");

                    int cw3 = 200;
                    for (int x = 30; x < bCP.Width - 20; x++)
                    {
                        Color c = bCP.GetPixel(x, 20);
                        if (Math.Abs(c.R - 212) <= 4 && Math.Abs(c.G - 216) <= 4 && Math.Abs(c.B - 223) <= 4) { cw3 = x - 18; break; }
                    }
                    int redLeft = CountRedPixelsInRect(bCP, new Rectangle(20, 18, cw3 / 3 - 4, bCP.Height - 36));
                    int redMid = CountRedPixelsInRect(bCP, new Rectangle(18 + cw3 / 3, 18, cw3 / 3, bCP.Height - 36));
                    int redRight = CountRedPixelsInRect(bCP, new Rectangle(18 + (cw3 * 2) / 3 + 4, 18, cw3 / 3 - 6, bCP.Height - 36));
                    int redAdj = CountRedPixelsInRect(bCP, new Rectangle(18 + cw3 + 4, 18, bCP.Width - (18 + cw3 + 22), bCP.Height - 36));
                    if (redMid <= 30 || redLeft != 0 || redRight != 0 || redAdj != 0)
                        failures.Add(string.Format("FAIL_3E_PartialRedSpatialLeak(L={0},M={1},R={2},Adj={3})", redLeft, redMid, redRight, redAdj));
                }

                // Alpha rgba() background compositing: rgba(0,0,0,0.08) -> light gray (~235), NEVER pitch black!
                string htmlRgba = "<html><body><table><tr><td style=\"background-color:rgba(0,0,0,0.08)\">浅灰背景</td><td style=\"background-color:rgba(234,88,12,0.15)\">淡橙背景</td></tr></table></body></html>";
                using (Bitmap bRgba = RenderHtmlToBitmap(htmlRgba))
                {
                    Color cGray = bRgba.GetPixel(22, 22);
                    Color cPeach = bRgba.GetPixel(bRgba.Width - 25, 22);
                    if (cGray.R < 215 || cGray.R > 248 || Math.Abs(cGray.R - cGray.G) > 3)
                        failures.Add(string.Format("FAIL_3F_RgbaLightGrayWrong({0},{1},{2})", cGray.R, cGray.G, cGray.B));
                    if (cPeach.R < 240 || cPeach.G < 215 || cPeach.B < 200)
                        failures.Add(string.Format("FAIL_3G_RgbaSoftPeachWrong({0},{1},{2})", cPeach.R, cPeach.G, cPeach.B));
                }
                details.Add("SUB3_OK partialBold=isolated partialItalic=OK partialRed(L=0,R=0,Adj=0)=isolated rgbaAlphaComposite=OK");

                // =========================================================================
                // SUB 4: Alignment Precision (Horizontal left/center/right + Vertical top/middle/bottom)
                // =========================================================================
                string htmlVAlign =
                    "<html><body><table><tr>" +
                    "<td>第一行<br/>第二行<br/>第三行<br/>第四行</td>" +
                    "<td style=\"vertical-align:top\">顶</td>" +
                    "<td style=\"vertical-align:middle\">中</td>" +
                    "<td style=\"vertical-align:bottom\">底</td>" +
                    "</tr></table></body></html>";
                using (Bitmap bVA = RenderHtmlToBitmap(htmlVAlign))
                {
                    // Find vertical gridline x positions
                    var colsX = new List<int>();
                    for (int x = 10; x < bVA.Width - 10; x++)
                    {
                        Color c1 = bVA.GetPixel(x, 22), c2 = bVA.GetPixel(x, bVA.Height - 22);
                        if ((Math.Abs(c1.R - 212) <= 4 || Math.Abs(c1.R - 196) <= 4) && c1.ToArgb() == c2.ToArgb())
                        {
                            if (colsX.Count == 0 || x - colsX[colsX.Count - 1] > 20) colsX.Add(x);
                        }
                    }
                    if (colsX.Count < 5) failures.Add("FAIL_4A_VAlignColsNotFound(" + colsX.Count + ")");
                    else
                    {
                        double xT, yT, xM, yM, xB, yB; int cT, cM, cB;
                        MeasureDarkInkCentroid(bVA, new Rectangle(colsX[1] + 3, 20, colsX[2] - colsX[1] - 6, bVA.Height - 40), out xT, out yT, out cT);
                        MeasureDarkInkCentroid(bVA, new Rectangle(colsX[2] + 3, 20, colsX[3] - colsX[2] - 6, bVA.Height - 40), out xM, out yM, out cM);
                        MeasureDarkInkCentroid(bVA, new Rectangle(colsX[3] + 3, 20, colsX[4] - colsX[3] - 6, bVA.Height - 40), out xB, out yB, out cB);
                        if (cT < 10 || cM < 10 || cB < 10 || !(yT + 15 < yM && yM + 15 < yB))
                            failures.Add(string.Format("FAIL_4B_VAlignOrderBroken(yT={0:F1},yM={1:F1},yB={2:F1})", yT, yM, yB));
                    }
                }

                string htmlHAlign =
                    "<html><body><table>" +
                    "<tr><td>这是一段用于撑宽整列以便观察对齐效果的基准标尺文字内容</td></tr>" +
                    "<tr><td style=\"text-align:left\">原价 <del>99</del></td></tr>" +
                    "<tr><td style=\"text-align:center\">原价 <del>99</del></td></tr>" +
                    "<tr><td style=\"text-align:right\">原价 <del>99</del></td></tr>" +
                    "</table></body></html>";
                using (Bitmap bHA = RenderHtmlToBitmap(htmlHAlign))
                {
                    var rowsY = new List<int>();
                    for (int y = 10; y < bHA.Height - 10; y++)
                    {
                        Color c1 = bHA.GetPixel(24, y), c2 = bHA.GetPixel(bHA.Width - 24, y);
                        if ((Math.Abs(c1.R - 212) <= 4 || Math.Abs(c1.R - 196) <= 4) && c1.ToArgb() == c2.ToArgb())
                        {
                            if (rowsY.Count == 0 || y - rowsY[rowsY.Count - 1] > 15) rowsY.Add(y);
                        }
                    }
                    if (rowsY.Count < 5) failures.Add("FAIL_4C_HAlignRowsNotFound(" + rowsY.Count + ")");
                    else
                    {
                        double xL, yL, xC, yC, xR, yR; int cL, cC, cR;
                        MeasureDarkInkCentroid(bHA, new Rectangle(20, rowsY[1] + 2, bHA.Width - 40, rowsY[2] - rowsY[1] - 4), out xL, out yL, out cL);
                        MeasureDarkInkCentroid(bHA, new Rectangle(20, rowsY[2] + 2, bHA.Width - 40, rowsY[3] - rowsY[2] - 4), out xC, out yC, out cC);
                        MeasureDarkInkCentroid(bHA, new Rectangle(20, rowsY[3] + 2, bHA.Width - 40, rowsY[4] - rowsY[3] - 4), out xR, out yR, out cR);
                        if (cL < 20 || cC < 20 || cR < 20 || !(xL + 40 < xC && xC + 40 < xR))
                            failures.Add(string.Format("FAIL_4D_HAlignRichTextOrderBroken(xL={0:F1},xC={1:F1},xR={2:F1})", xL, xC, xR));
                    }
                }
                details.Add("SUB4_OK vAlign(top<mid<bottom)=OK hAlignRichText(left<center<right)=OK");

                // =========================================================================
                // SUB 5: Borders (Tag CSS td{}, Split border-bottom-width/style/color, Thick-over-Thin)
                //        & Merged Cells (rowspan/colspan interior clean + partial strikethrough)
                // =========================================================================
                string htmlBordersMerge =
                    "<html><head><style><!--td { border: 1px solid #3b82f6; }--></style></head><body><table>" +
                    "<tr><td colspan=\"2\" style=\"border-bottom-width:2px;border-bottom-style:solid;border-bottom-color:#dc2626;background:#eff6ff;text-align:center\">合并表头</td></tr>" +
                    "<tr><td rowspan=\"2\" style=\"background:#f0fdf4;vertical-align:middle\">合并两行 <del>旧值</del></td><td>行1</td></tr>" +
                    "<tr><td>行2</td></tr>" +
                    "</table></body></html>";
                string htmlBordersMergePlain = htmlBordersMerge.Replace("<del>旧值</del>", "旧值");
                using (Bitmap bBM = RenderHtmlToBitmap(htmlBordersMerge))
                using (Bitmap bBMP = RenderHtmlToBitmap(htmlBordersMergePlain))
                {
                    if (!HasColorNear(bBM, 0x3B, 0x82, 0xF6, 6)) failures.Add("FAIL_5A_TagCssBorderBlueLost");
                    if (!HasColorNear(bBM, 0xDC, 0x26, 0x26, 6)) failures.Add("FAIL_5B_SplitThickRedBorderLostOrOverwritten");
                    if (!HasColorNear(bBM, 0xF0, 0xFD, 0xF4, 4)) failures.Add("FAIL_5C_RowspanGreenBgLost");
                    int dMergeDel = CountPixelDiffInRect(bBM, bBMP, new Rectangle(0, 0, bBM.Width, bBM.Height));
                    if (dMergeDel <= 15) failures.Add("FAIL_5D_MergedCellPartialDelLost(" + dMergeDel + ")");
                }
                details.Add("SUB5_OK tagCssBorder=OK splitThickRedBorder=OK mergedBg+PartialDel=OK");

                // =========================================================================
                // SUB 6: Performance & Zero GDI Handle Leak under Rich-Text Rendering
                // =========================================================================
                IntPtr procHandle = Process.GetCurrentProcess().Handle;
                GC.Collect(); GC.WaitForPendingFinalizers();
                uint gdiBefore = Program.GetGuiResources(procHandle, 0);
                var cfg = new AppSettings { RenderScale = 1.5 };
                Stopwatch sw = Stopwatch.StartNew();
                for (int i = 0; i < 50; i++)
                {
                    RenderResult r = FastGdiTableRenderer.RenderTableHtml(htmlBordersMerge, cfg, true);
                    if (r == null || r.Skipped || r.DibBytes == null) { failures.Add("FAIL_6A_StressIterFailed"); break; }
                }
                sw.Stop();
                GC.Collect(); GC.WaitForPendingFinalizers();
                uint gdiAfter = Program.GetGuiResources(procHandle, 0);
                int gdiDelta = (int)gdiAfter - (int)gdiBefore;
                double avgMs = sw.Elapsed.TotalMilliseconds / 50.0;
                if (gdiDelta > 2) failures.Add(string.Format("FAIL_6B_GdiHandleLeak(before={0},after={1},delta={2})", gdiBefore, gdiAfter, gdiDelta));
                details.Add(string.Format("SUB6_OK richRenderAvg={0:F2}ms gdiDelta={1}", avgMs, gdiDelta));

                bool ok = failures.Count == 0;
                string summary = ok
                    ? string.Format("V3314_ONLINE_TABLE_STYLE_PASS all=6/6 avgMs={0:F2} gdiDelta={1}", avgMs, gdiDelta)
                    : ("V3314_ONLINE_TABLE_STYLE_FAIL count=" + failures.Count + " [" + string.Join("; ", failures.ToArray()) + "]");
                var lines = new List<string> { summary };
                lines.AddRange(details);
                if (!ok) lines.AddRange(failures);
                File.WriteAllLines(reportPath, lines.ToArray(), Encoding.UTF8);
                return ok ? 0 : 2;
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(reportPath, "V3314_ONLINE_TABLE_STYLE_EXCEPTION: " + ex, Encoding.UTF8); } catch { }
                return 3;
            }
        }
    }
}
#endif
