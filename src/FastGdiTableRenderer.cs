using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TableClipImg
{
    /// <summary>
    /// Ultra-fast native GDI+ HTML table renderer (~5-20ms) supporting web spreadsheets (WPS Cloud / Tencent Docs /
    /// Google Sheets / Excel Online / Feishu) and desktop Word / WPS Writer tables:
    /// - Full inline rich-text run stack (partial/whole-cell strikethrough, underline, bold, italic, color, inline bg,
    ///   font-size, propagated and colored line-through, multi-line wrapping with zero cross-cell bleed);
    /// - CSS &amp; MSO style parsing (scoped tags, classes and inline styles, split border-width/style/color, dashed/dotted,
    ///   #RGBA/#RRGGBBAA &amp; rgba() alpha compositing, horizontal &amp; vertical alignment, rowspan/colspan);
    /// - Zero GDI handle leaks.
    /// </summary>
    public static class FastGdiTableRenderer
    {
        private const long MaxPngPixels = 2500000L;
        private static readonly Color WindowTextBorderColor = Color.FromArgb(45, 51, 59);
        private static readonly Color DefaultGridColor = Color.FromArgb(212, 216, 223);
        private static readonly Color OuterFallbackBorderColor = Color.FromArgb(196, 203, 214);
        private static readonly Color HeaderBgColor = Color.FromArgb(246, 248, 250);
        private static readonly Color DefaultFgColor = Color.FromArgb(31, 35, 41);
        private static readonly Color DefaultMarkBgColor = Color.FromArgb(254, 240, 138);

        private enum BorderStyleKind { None = 0, Solid = 1, Dashed = 2, Dotted = 3, Double = 4 }

        private struct BorderEdge
        {
            public bool Specified, Visible;
            public Color Color;
            public int WidthPx;
            public BorderStyleKind Style;
            public static BorderEdge None() { return new BorderEdge { Specified = true, Style = BorderStyleKind.None }; }
            public static BorderEdge Solid(Color c, int w, BorderStyleKind style = BorderStyleKind.Solid)
            {
                return new BorderEdge
                {
                    Specified = true, Visible = true, Color = c,
                    WidthPx = Math.Max(1, w),
                    Style = style == BorderStyleKind.None ? BorderStyleKind.Solid : style
                };
            }
        }

        private struct BorderPatch
        {
            public bool HasStyle, HasWidth, HasColor;
            public BorderStyleKind Style;
            public int WidthPx;
            public Color Color;

            public bool Any { get { return HasStyle || HasWidth || HasColor; } }

            public static BorderPatch FromEdge(BorderEdge e)
            {
                if (!e.Specified) return default(BorderPatch);
                if (!e.Visible) return new BorderPatch { HasStyle = true, Style = BorderStyleKind.None, HasWidth = true, WidthPx = 0 };
                return new BorderPatch
                {
                    HasStyle = true, Style = e.Style == BorderStyleKind.None ? BorderStyleKind.Solid : e.Style,
                    HasWidth = true, WidthPx = e.WidthPx,
                    HasColor = !e.Color.IsEmpty, Color = e.Color
                };
            }

            public void MergeFrom(BorderPatch o)
            {
                if (!o.Any) return;
                if (o.HasStyle) { HasStyle = true; Style = o.Style; }
                if (o.HasWidth) { HasWidth = true; WidthPx = o.WidthPx; }
                if (o.HasColor) { HasColor = true; Color = o.Color; }
            }

            public BorderEdge Resolve(BorderEdge baseEdge)
            {
                if (!Any) return baseEdge;
                if (HasStyle && Style == BorderStyleKind.None) return BorderEdge.None();
                if (HasWidth && WidthPx <= 0) return BorderEdge.None();
                if (!HasStyle && !HasWidth && baseEdge.Specified && !baseEdge.Visible) return baseEdge;

                BorderStyleKind st = HasStyle ? Style : (baseEdge.Visible ? baseEdge.Style : BorderStyleKind.Solid);
                int w = HasWidth ? WidthPx : (baseEdge.Visible ? baseEdge.WidthPx : 1);
                Color c = HasColor ? Color : (baseEdge.Visible && !baseEdge.Color.IsEmpty ? baseEdge.Color : WindowTextBorderColor);
                return BorderEdge.Solid(c, w, st);
            }
        }

        private struct RunStyle : IEquatable<RunStyle>
        {
            public bool Bold, Italic, Underline, Strikeout;
            public Color? FgColor, InlineBgColor, StrikeColor;
            public float FontSizePx;

            public bool Equals(RunStyle o)
            {
                return Bold == o.Bold && Italic == o.Italic && Underline == o.Underline && Strikeout == o.Strikeout &&
                       Nullable.Equals(FgColor, o.FgColor) && Nullable.Equals(InlineBgColor, o.InlineBgColor) &&
                       Nullable.Equals(StrikeColor, o.StrikeColor) &&
                       Math.Abs(FontSizePx - o.FontSizePx) < 0.01f;
            }
        }

        private sealed class TextRun
        {
            public string Text;
            public RunStyle Style;
            public bool IsLineBreak;
        }

        private sealed class RunSlice
        {
            public string Text;
            public RunStyle Style;
            public float Width, Ascent, LineHeight;
        }

        private sealed class VisualLine
        {
            public List<RunSlice> Slices = new List<RunSlice>(2);
            public float TotalWidth, LineHeight, MaxAscent;
        }

        private class CellInfo
        {
            public string Text = "";
            public List<TextRun> Runs = new List<TextRun>(2);
            public RunStyle BaseStyle;
            public bool IsHeader, NoWrap;
            public int ColSpan = 1, RowSpan = 1;
            public float WidthHint, HeightHint, RowHeightHint;
            public Color? BgColor;
            public BorderEdge BorderTop, BorderRight, BorderBottom, BorderLeft;
            public BorderEdge MsoFallbackTop, MsoFallbackRight, MsoFallbackBottom, MsoFallbackLeft;
            public StringAlignment HAlign = StringAlignment.Near;
            public StringAlignment VAlign = StringAlignment.Center;
        }

        private class PlacedCell
        {
            public CellInfo Cell;
            public int Row, Col;
            public List<VisualLine> Lines;
            public float TotalLinesHeight;
        }

        private class TableSlice { public string Attrs, InnerHtml, Tag; public TableSlice Section; }
        private class CellToken { public string TagName, Attrs, InnerHtml; }

        private class TableModel
        {
            public List<PlacedCell> Placed = new List<PlacedCell>();
            public int TotalRows, MaxCols, WidthPx, HeightPx;
            public bool HasAnyExplicitBorder, FixedLayout;
            public float WidthHint;
            public float[] ColWidths, RowHeights;
            public int[] ColX, RowY;
        }

        private class StyleProps
        {
            public Color? BgColor, FgColor;
            public float WidthHint, HeightHint;
            public bool? FixedLayout, AtomicInline, NoWrap;
            public bool HasDecorationColor;
            public Color? DecorationColor;
            public BorderPatch BorderTop, BorderRight, BorderBottom, BorderLeft;
            public BorderEdge MsoBorderTop, MsoBorderRight, MsoBorderBottom, MsoBorderLeft, MsoInsideBorder;
            public float FontSizePx;
            public bool? Bold, Italic, Underline, Strikeout;
            public bool TextDecorationNone, Hidden;
            public StringAlignment? HAlign, VAlign;
        }

        private struct InlineFrame
        {
            public string TagName;
            public RunStyle Style;
            public CssElement Element;
            public bool SkipContent;
        }

        private static readonly Regex RxUnsafeBlocks = new Regex(@"<(script|iframe|object|embed|noscript|template|xml|title)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxStyleBlock = new Regex(@"<style\b[^>]*>([\s\S]*?)</style>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxHtmlComments = new Regex(@"<!--[\s\S]*?-->", RegexOptions.Compiled);
        private static readonly Regex RxHeadBlock = new Regex(@"<head\b[^>]*>[\s\S]*?</head>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxCssComments = new Regex(@"/\*[\s\S]*?\*/", RegexOptions.Compiled);
        private static readonly Regex RxTags = new Regex(@"<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex RxWhitespace = new Regex(@"\s+", RegexOptions.Compiled);
        private static readonly Regex RxAttrStyle = new Regex(@"(?:^|\s)style\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttrClass = new Regex(@"(?:^|\s)class\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttrColSpan = new Regex(@"\bcolspan\s*=\s*[""']?(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttrRowSpan = new Regex(@"\browspan\s*=\s*[""']?(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttrBgColor = new Regex(@"\bbgcolor\s*=\s*[""']?([^""'\s>]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttrColor = new Regex(@"\bcolor\s*=\s*[""']?([^""'\s>]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttrAlign = new Regex(@"\balign\s*=\s*[""']?(left|center|right)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttrValign = new Regex(@"\bvalign\s*=\s*[""']?(top|middle|bottom|baseline)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttrBorder = new Regex(@"\bborder\s*=\s*[""']?(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttrFontSize = new Regex(@"\bsize\s*=\s*[""']?(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttrDimension = new Regex(@"(?:^|\s)(width|height)\s*=\s*[""']?([^""'\s>]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttrNoWrap = new Regex(@"(?:^|\s)nowrap(?:\s*=|\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttrHidden = new Regex(@"(?:^|\s)hidden(?:\s*=|\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Dictionary<string, Color> NamedColors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
        {
            { "windowtext", WindowTextBorderColor }, { "window", Color.White }, { "white", Color.White }, { "black", DefaultFgColor },
            { "red", Color.FromArgb(220, 38, 38) }, { "darkred", Color.FromArgb(153, 27, 27) }, { "crimson", Color.FromArgb(220, 20, 60) },
            { "tomato", Color.FromArgb(255, 99, 71) }, { "coral", Color.FromArgb(255, 127, 80) }, { "salmon", Color.FromArgb(250, 128, 114) },
            { "orangered", Color.FromArgb(255, 69, 0) }, { "pink", Color.FromArgb(255, 192, 203) }, { "lightpink", Color.FromArgb(255, 182, 193) },
            { "blue", Color.FromArgb(29, 78, 216) }, { "darkblue", Color.FromArgb(30, 58, 138) }, { "navy", Color.FromArgb(0, 32, 96) },
            { "royalblue", Color.FromArgb(65, 105, 225) }, { "midnightblue", Color.FromArgb(25, 25, 112) }, { "skyblue", Color.FromArgb(135, 206, 235) },
            { "lightblue", Color.FromArgb(173, 216, 230) }, { "deepskyblue", Color.FromArgb(0, 191, 255) }, { "aliceblue", Color.FromArgb(240, 248, 255) },
            { "steelblue", Color.FromArgb(70, 130, 180) }, { "cornflowerblue", Color.FromArgb(100, 149, 237) }, { "dodgerblue", Color.FromArgb(30, 144, 255) },
            { "cyan", Color.FromArgb(0, 255, 255) }, { "aqua", Color.FromArgb(0, 255, 255) },
            { "green", Color.FromArgb(21, 128, 61) }, { "darkgreen", Color.FromArgb(0, 100, 0) }, { "forestgreen", Color.FromArgb(34, 139, 34) },
            { "seagreen", Color.FromArgb(46, 139, 87) }, { "mediumseagreen", Color.FromArgb(60, 179, 113) }, { "lightgreen", Color.FromArgb(144, 238, 144) },
            { "lime", Color.FromArgb(0, 200, 0) }, { "teal", Color.FromArgb(15, 118, 110) }, { "olive", Color.FromArgb(128, 128, 0) },
            { "yellow", Color.FromArgb(254, 249, 195) }, { "lightyellow", Color.FromArgb(255, 255, 224) }, { "gold", Color.FromArgb(255, 215, 0) },
            { "goldenrod", Color.FromArgb(218, 165, 32) }, { "khaki", Color.FromArgb(240, 230, 140) }, { "beige", Color.FromArgb(245, 245, 220) },
            { "orange", Color.FromArgb(234, 88, 12) }, { "darkorange", Color.FromArgb(255, 140, 0) }, { "brown", Color.FromArgb(165, 42, 42) },
            { "chocolate", Color.FromArgb(210, 105, 30) }, { "tan", Color.FromArgb(210, 180, 140) }, { "wheat", Color.FromArgb(245, 222, 179) },
            { "purple", Color.FromArgb(126, 34, 206) }, { "indigo", Color.FromArgb(75, 0, 130) }, { "violet", Color.FromArgb(238, 130, 238) },
            { "magenta", Color.FromArgb(255, 0, 255) }, { "fuchsia", Color.FromArgb(255, 0, 255) }, { "plum", Color.FromArgb(221, 160, 221) },
            { "lavender", Color.FromArgb(230, 230, 250) }, { "maroon", Color.FromArgb(128, 0, 0) },
            { "gray", Color.FromArgb(107, 114, 128) }, { "grey", Color.FromArgb(107, 114, 128) }, { "slategray", Color.FromArgb(112, 128, 144) },
            { "darkgray", Color.FromArgb(75, 85, 99) }, { "darkgrey", Color.FromArgb(75, 85, 99) }, { "dimgray", Color.FromArgb(105, 105, 105) },
            { "dimgrey", Color.FromArgb(105, 105, 105) }, { "silver", Color.FromArgb(192, 192, 192) }, { "lightgray", Color.FromArgb(211, 211, 211) },
            { "lightgrey", Color.FromArgb(211, 211, 211) }, { "gainsboro", Color.FromArgb(220, 220, 220) }, { "whitesmoke", Color.FromArgb(245, 245, 245) },
            { "ivory", Color.FromArgb(255, 255, 240) }, { "snow", Color.FromArgb(255, 250, 250) }
        };

        public static void PreWarm()
        {
            try
            {
                RenderTableHtml("<html><head><style>table.MsoTableGrid{border:1pt solid windowtext;}.h{background:#eff6ff;font-weight:700;font-size:14px;}</style></head><body>" +
                    "<table class=\"MsoTableGrid\"><tr><th class=\"h\">预热</th><th class=\"h\">数值</th></tr><tr><td><p align=\"center\"><span style=\"color:#15803d;font-weight:700;\">中文</span> <del>旧</del></p></td><td style=\"text-align:right;\">123</td></tr></table></body></html>",
                    new AppSettings(), true);
            }
            catch { }
        }

        public static RenderResult RenderTableHtml(string rawHtml, AppSettings settings, bool forceManual)
        {
            float scale = (float)settings.RenderScale;
            if (!(scale >= 1f && scale <= 2.5f)) scale = 1.5f;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            RenderResult result = RenderAtScale(rawHtml, settings, forceManual, scale);
            // Release the first layout and font pool before a single retry at native size.
            if (scale > 1f && result.Skipped && result.Reason == "pixel-too-large")
                result = RenderAtScale(rawHtml, settings, forceManual, 1f);
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }

        private static RenderResult RenderAtScale(string rawHtml, AppSettings settings, bool forceManual, float scale)
        {
            RenderResult res = new RenderResult();
            try
            {
                if (string.IsNullOrEmpty(rawHtml)) { res.Skipped = true; res.Reason = "empty-html"; return res; }
                string cleaned = RxUnsafeBlocks.Replace(rawHtml, "");
                var sheet = new StyleSheet();
                foreach (Match sm in RxStyleBlock.Matches(cleaned)) ParseStyleSheet(sm.Groups[1].Value, sheet);
                cleaned = RxHtmlComments.Replace(RxStyleBlock.Replace(cleaned, ""), "");

                int bodyStart = cleaned.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
                if (bodyStart >= 0)
                {
                    int bodyTagEnd = cleaned.IndexOf('>', bodyStart);
                    if (bodyTagEnd > bodyStart)
                    {
                        int bodyClose = cleaned.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
                        cleaned = bodyClose > bodyTagEnd ? cleaned.Substring(bodyTagEnd + 1, bodyClose - bodyTagEnd - 1) : cleaned.Substring(bodyTagEnd + 1);
                    }
                }
                else cleaned = RxHeadBlock.Replace(cleaned, "");

                string withoutTables;
                List<TableSlice> tableSlices = ExtractTopLevelTables(cleaned, out withoutTables);
                if (tableSlices.Count == 0) { res.Skipped = true; res.Reason = "no-table"; return res; }

                int tableTextLen = 0;
                for (int i = 0; i < tableSlices.Count; i++)
                    tableTextLen += RxWhitespace.Replace(DecodeEntities(RxTags.Replace(tableSlices[i].InnerHtml, "")), "").Length;
                int outsideLen = RxWhitespace.Replace(DecodeEntities(RxTags.Replace(withoutTables, "")), "").Length;
                if (!forceManual && (outsideLen > 120 || (outsideLen > 60 && outsideLen * 2 > tableTextLen)))
                { res.Skipped = true; res.Reason = string.Format("mixed-article({0}/{1})", outsideLen, tableTextLen); return res; }

                int maxRows = forceManual ? 400 : settings.MaxRows, maxCols = forceManual ? 80 : settings.MaxCols, maxCells = forceManual ? 5000 : settings.MaxCells;
                var models = new List<TableModel>(tableSlices.Count);
                int grandRows = 0, grandCols = 0, grandCells = 0;

                for (int ti = 0; ti < tableSlices.Count; ti++)
                {
                    TableSlice slice = tableSlices[ti];
                    var table = new CssElement("table", slice.Attrs, null, sheet);
                    StyleProps tableStyle = table.Style;
                    CssElement section = null;
                    TableSlice lastSection = null;
                    Match mb = RxAttrBorder.Match(slice.Attrs ?? "");
                    int bv;
                    if (mb.Success && int.TryParse(mb.Groups[1].Value, out bv) && bv > 0 && !tableStyle.MsoInsideBorder.Specified)
                        tableStyle.MsoInsideBorder = BorderEdge.Solid(WindowTextBorderColor, 1);

                    TableModel model = new TableModel { WidthHint = tableStyle.WidthHint, FixedLayout = tableStyle.FixedLayout == true };
                    // Each column only needs the first row after its current vertical merge.
                    var occupiedUntil = new List<int>();
                    int rowIndex = 0, lastSpanEnd = 0;
                    foreach (TableSlice row in ExtractRows(slice.InnerHtml))
                    {
                        List<CellToken> cells = ExtractTopLevelCells(row.InnerHtml);
                        if (cells.Count == 0 && rowIndex >= lastSpanEnd) continue;
                        if (section == null || row.Section != lastSection)
                        {
                            lastSection = row.Section;
                            section = new CssElement(row.Section.Tag, row.Section.Attrs, table, sheet);
                        }
                        var rowElement = new CssElement("tr", row.Attrs, section, sheet);
                        int colIndex = 0;
                        for (int ci = 0; ci < cells.Count; ci++)
                        {
                            while (colIndex < occupiedUntil.Count && rowIndex < occupiedUntil[colIndex]) colIndex++;
                            CellToken ct = cells[ci];
                            CellInfo info = ParseCell(ct.TagName, ct.Attrs, ct.InnerHtml, rowElement, sheet);
                            if (colIndex + info.ColSpan > maxCols || grandCells >= maxCells)
                            { res.Skipped = true; res.Reason = string.Format("too-large({0}x{1})", grandRows + 1, colIndex + info.ColSpan); return res; }
                            model.Placed.Add(new PlacedCell { Cell = info, Row = rowIndex, Col = colIndex });
                            grandCells++;
                            if (info.BorderTop.Visible || info.BorderRight.Visible || info.BorderBottom.Visible || info.BorderLeft.Visible)
                                model.HasAnyExplicitBorder = true;
                            if (info.RowSpan > 1)
                            {
                                int end = rowIndex + info.RowSpan;
                                lastSpanEnd = Math.Max(lastSpanEnd, end);
                                while (occupiedUntil.Count < colIndex + info.ColSpan) occupiedUntil.Add(0);
                                for (int c = colIndex; c < colIndex + info.ColSpan; c++) occupiedUntil[c] = Math.Max(occupiedUntil[c], end);
                            }
                            colIndex += info.ColSpan;
                            if (colIndex > model.MaxCols) model.MaxCols = colIndex;
                        }
                        rowIndex++; grandRows++;
                        if (model.MaxCols > grandCols) grandCols = model.MaxCols;
                        if (grandRows > maxRows)
                        { res.Skipped = true; res.Reason = string.Format("too-large({0}x{1})", grandRows, grandCols); return res; }
                    }
                    model.TotalRows = rowIndex;
                    if (model.Placed.Count > 0 && model.TotalRows > 0 && model.MaxCols > 0)
                    {
                        BorderEdge tblTop = tableStyle.BorderTop.Resolve(default(BorderEdge));
                        if (!model.HasAnyExplicitBorder && (tblTop.Visible || tableStyle.MsoInsideBorder.Visible))
                        {
                            BorderEdge inh = tblTop.Visible ? tblTop : tableStyle.MsoInsideBorder;
                            bool anyNone = false;
                            for (int pi = 0; pi < model.Placed.Count && !anyNone; pi++)
                            {
                                CellInfo c = model.Placed[pi].Cell;
                                if ((c.BorderTop.Specified && !c.BorderTop.Visible) || (c.BorderLeft.Specified && !c.BorderLeft.Visible) ||
                                    (c.BorderBottom.Specified && !c.BorderBottom.Visible) || (c.BorderRight.Specified && !c.BorderRight.Visible))
                                    anyNone = true;
                            }
                            if (!anyNone)
                            {
                                for (int pi = 0; pi < model.Placed.Count; pi++)
                                {
                                    CellInfo c = model.Placed[pi].Cell;
                                    c.BorderTop = c.BorderRight = c.BorderBottom = c.BorderLeft = inh;
                                }
                                model.HasAnyExplicitBorder = true;
                            }
                        }
                        models.Add(model);
                    }
                }

                if (grandCells == 0 || grandRows == 0 || grandCols == 0 || models.Count == 0) { res.Skipped = true; res.Reason = "empty-cells"; return res; }
                if (!forceManual && !settings.IncludeSingleCell && grandCells <= 1) { res.Skipped = true; res.Reason = "single-cell"; return res; }

                float baseFontPx = 13f * scale, padX = (float)Math.Round(9f * scale), padY = (float)Math.Round(6f * scale);
                float outerPad = (float)Math.Round(12f * scale), minColW = (float)Math.Round(42f * scale), maxColW = (float)Math.Round(360f * scale), minRowH = (float)Math.Round(28f * scale);
                int tableGap = (int)Math.Round(14f * scale);

                var fontPool = new Dictionary<int, Font>();
                var brushPool = new Dictionary<int, SolidBrush>();
                var penPool = new Dictionary<long, Pen>();
                try
                {
                    using (Bitmap mBmp = new Bitmap(16, 16, PixelFormat.Format24bppRgb))
                    using (Graphics mg = Graphics.FromImage(mBmp))
                    using (StringFormat sfMeasure = new StringFormat(StringFormat.GenericTypographic))
                    {
                        mg.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                        sfMeasure.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                        var measurements = grandCells >= 128 ? new Dictionary<MeasureKey, float>() : null;
                        int maxTableW = 0, totalContentH = 0;

                        for (int mi = 0; mi < models.Count; mi++)
                        {
                            TableModel m = models[mi];
                            m.ColWidths = new float[m.MaxCols]; for (int c = 0; c < m.MaxCols; c++) m.ColWidths[c] = minColW;
                            m.RowHeights = new float[m.TotalRows]; for (int r = 0; r < m.TotalRows; r++) m.RowHeights[r] = minRowH;

                            // Absolute row and column dimensions take priority over the natural width of long text.
                            float[] requested = new float[m.MaxCols];
                            float width = (float)Math.Round(m.WidthHint * scale);
                            bool fixedWidth = width > 0f && m.FixedLayout;
                            for (int i = 0; i < m.Placed.Count; i++)
                            {
                                PlacedCell pc = m.Placed[i];
                                m.RowHeights[pc.Row] = Math.Max(m.RowHeights[pc.Row], pc.Cell.RowHeightHint * scale);
                                if (pc.Cell.ColSpan != 1 || (fixedWidth && pc.Row > 0)) continue;
                                requested[pc.Col] = Math.Max(requested[pc.Col], pc.Cell.WidthHint * scale);
                            }
                            // In auto layout, a nowrap cell can raise the minimum of a specified column.
                            for (int i = 0; i < m.Placed.Count; i++)
                            {
                                PlacedCell pc = m.Placed[i];
                                bool specified = requested[pc.Col] > 0f;
                                if (pc.Cell.ColSpan != 1 || fixedWidth || (specified && !pc.Cell.NoWrap)) continue;
                                float naturalW = MeasureUnwrappedMaxWidth(mg, pc.Cell, fontPool, baseFontPx, scale, sfMeasure, measurements);
                                float nw = Math.Min(maxColW, (float)Math.Ceiling(naturalW) + padX * 2f + (float)Math.Round(10f * scale));
                                if (specified) requested[pc.Col] = Math.Max(requested[pc.Col], nw);
                                else if (nw > m.ColWidths[pc.Col]) m.ColWidths[pc.Col] = nw;
                            }
                            // Pass 2: Size the span once, then wrap to it. Long merged text must not
                            // enlarge a fixed table or override a width on one of its columns.
                            for (int c = 0; c < m.MaxCols; c++)
                                if (requested[c] > 0f) m.ColWidths[c] = Math.Max(minColW, requested[c]);
                            for (int i = 0; i < m.Placed.Count; i++)
                            {
                                PlacedCell pc = m.Placed[i];
                                if (pc.Cell.ColSpan <= 1 || (fixedWidth && pc.Row > 0)) continue;
                                int endC = Math.Min(m.MaxCols, pc.Col + pc.Cell.ColSpan), free = 0;
                                float spanW = 0f;
                                for (int c = pc.Col; c < endC; c++)
                                {
                                    spanW += m.ColWidths[c];
                                    if (requested[c] == 0f) free++;
                                }
                                if (free == 0) continue;
                                float needed = pc.Cell.WidthHint * scale;
                                if (needed == 0f)
                                {
                                    if (width > 0f || free != endC - pc.Col) continue;
                                    float natural = MeasureUnwrappedMaxWidth(mg, pc.Cell, fontPool, baseFontPx, scale, sfMeasure, measurements);
                                    needed = Math.Min(maxColW * 3f, natural) + padX * 2f + (float)Math.Round(12f * scale);
                                }
                                if (needed <= spanW) continue;
                                float extra = (float)Math.Ceiling((needed - spanW) / free);
                                for (int c = pc.Col; c < endC; c++)
                                    if (requested[c] == 0f) m.ColWidths[c] += extra;
                            }
                            if (width > 0f) FitColumns(m.ColWidths, requested, width, minColW);
                            for (int c = 0; c < m.MaxCols; c++) m.ColWidths[c] = (float)Math.Ceiling(m.ColWidths[c]);

                            // Pass 3: Wrap rich-text lines to final cell widths and compute exact row heights
                            for (int i = 0; i < m.Placed.Count; i++)
                            {
                                PlacedCell pc = m.Placed[i];
                                int endC = Math.Min(m.MaxCols, pc.Col + pc.Cell.ColSpan), endR = Math.Min(m.TotalRows, pc.Row + pc.Cell.RowSpan);
                                float spanW = 0f; for (int c = pc.Col; c < endC; c++) spanW += m.ColWidths[c];
                                float availW = Math.Max(20f, spanW - padX * 2f);
                                float totalH;
                                pc.Lines = LayoutCellLines(mg, pc.Cell, availW, fontPool, baseFontPx, scale, sfMeasure, measurements, out totalH);
                                pc.TotalLinesHeight = totalH;
                                float nh = Math.Max(Math.Max(minRowH, pc.Cell.HeightHint * scale), (float)Math.Ceiling(totalH) + padY * 2f + (float)Math.Round(4f * scale));
                                float spanH = 0f; for (int r = pc.Row; r < endR; r++) spanH += m.RowHeights[r];
                                if (nh > spanH && endR > pc.Row)
                                {
                                    float ex = (float)Math.Ceiling((nh - spanH) / (endR - pc.Row));
                                    for (int r = pc.Row; r < endR; r++) m.RowHeights[r] += ex;
                                }
                            }
                            for (int r = 0; r < m.TotalRows; r++) m.RowHeights[r] = (float)Math.Ceiling(m.RowHeights[r]);

                            m.ColX = new int[m.MaxCols + 1]; int cx = (int)outerPad;
                            for (int c = 0; c < m.MaxCols; c++) { m.ColX[c] = cx; cx += (int)m.ColWidths[c]; }
                            m.ColX[m.MaxCols] = cx; m.WidthPx = cx - (int)outerPad;
                            if (m.WidthPx > maxTableW) maxTableW = m.WidthPx;

                            int topY = (int)outerPad + totalContentH, cy = topY;
                            m.RowY = new int[m.TotalRows + 1];
                            for (int r = 0; r < m.TotalRows; r++) { m.RowY[r] = cy; cy += (int)m.RowHeights[r]; }
                            m.RowY[m.TotalRows] = cy; m.HeightPx = cy - topY;
                            totalContentH += m.HeightPx + (mi + 1 < models.Count ? tableGap : 0);
                        }

                        int imgW = maxTableW + (int)outerPad * 2 + 1, imgH = totalContentH + (int)outerPad * 2 + 1;
                        if (imgW > 6000 || imgH > 10000) { res.Skipped = true; res.Reason = "pixel-too-large"; return res; }

                        using (Bitmap bmp = new Bitmap(imgW, imgH, PixelFormat.Format24bppRgb))
                        using (Graphics g = Graphics.FromImage(bmp))
                        using (StringFormat sfDraw = new StringFormat(StringFormat.GenericTypographic))
                        {
                            g.Clear(Color.White);
                            g.SmoothingMode = SmoothingMode.None;
                            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                            sfDraw.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                            sfDraw.Trimming = StringTrimming.None;

                            Pen defaultGridPen = GetPooledPen(penPool, DefaultGridColor, 1, BorderStyleKind.Solid);
                            Pen outerPen = GetPooledPen(penPool, OuterFallbackBorderColor, 1, BorderStyleKind.Solid);
                            SolidBrush headerBg = GetPooledBrush(brushPool, HeaderBgColor);

                            for (int mi = 0; mi < models.Count; mi++)
                            {
                                TableModel m = models[mi];
                                // 1. Backgrounds
                                for (int i = 0; i < m.Placed.Count; i++)
                                {
                                    PlacedCell pc = m.Placed[i];
                                    int x = m.ColX[pc.Col], y = m.RowY[pc.Row];
                                    int w = m.ColX[Math.Min(m.MaxCols, pc.Col + pc.Cell.ColSpan)] - x;
                                    int h = m.RowY[Math.Min(m.TotalRows, pc.Row + pc.Cell.RowSpan)] - y;
                                    if (pc.Cell.BgColor.HasValue)
                                    {
                                        Color solidBg = CompositeOver(pc.Cell.BgColor.Value, Color.White);
                                        g.FillRectangle(GetPooledBrush(brushPool, solidBg), x, y, w, h);
                                    }
                                    else if (pc.Cell.IsHeader) g.FillRectangle(headerBg, x, y, w, h);
                                }
                                // 2. Borders (thin 1px pass first, then thick >=2px pass so accent/three-line borders are never overwritten!)
                                if (!m.HasAnyExplicitBorder)
                                {
                                    for (int i = 0; i < m.Placed.Count; i++)
                                    {
                                        PlacedCell pc = m.Placed[i];
                                        int x = m.ColX[pc.Col], y = m.RowY[pc.Row];
                                        g.DrawRectangle(defaultGridPen, x, y, m.ColX[Math.Min(m.MaxCols, pc.Col + pc.Cell.ColSpan)] - x, m.RowY[Math.Min(m.TotalRows, pc.Row + pc.Cell.RowSpan)] - y);
                                    }
                                    g.DrawRectangle(outerPen, m.ColX[0], m.RowY[0], m.ColX[m.MaxCols] - m.ColX[0], m.RowY[m.TotalRows] - m.RowY[0]);
                                }
                                else
                                {
                                    for (int pass = 0; pass < 2; pass++)
                                    {
                                        bool thickPass = (pass == 1);
                                        for (int i = 0; i < m.Placed.Count; i++)
                                        {
                                            PlacedCell pc = m.Placed[i];
                                            int endC = Math.Min(m.MaxCols, pc.Col + pc.Cell.ColSpan), endR = Math.Min(m.TotalRows, pc.Row + pc.Cell.RowSpan);
                                            int x1 = m.ColX[pc.Col], y1 = m.RowY[pc.Row], x2 = m.ColX[endC], y2 = m.RowY[endR];
                                            DrawEdgePass(g, penPool, ResolveSide(pc.Cell.BorderTop, pc.Cell.MsoFallbackTop, pc.Row == 0), x1, y1, x2, y1, thickPass, scale);
                                            DrawEdgePass(g, penPool, ResolveSide(pc.Cell.BorderBottom, pc.Cell.MsoFallbackBottom, endR == m.TotalRows), x1, y2, x2, y2, thickPass, scale);
                                            DrawEdgePass(g, penPool, ResolveSide(pc.Cell.BorderLeft, pc.Cell.MsoFallbackLeft, pc.Col == 0), x1, y1, x1, y2, thickPass, scale);
                                            DrawEdgePass(g, penPool, ResolveSide(pc.Cell.BorderRight, pc.Cell.MsoFallbackRight, endC == m.MaxCols), x2, y1, x2, y2, thickPass, scale);
                                        }
                                    }
                                }
                                // 3. Rich-text runs (clipped strictly inside cell bounds to guarantee zero cross-cell bleed!)
                                for (int i = 0; i < m.Placed.Count; i++)
                                {
                                    PlacedCell pc = m.Placed[i];
                                    if (pc.Lines == null || pc.Lines.Count == 0) continue;
                                    int x = m.ColX[pc.Col], y = m.RowY[pc.Row];
                                    int w = m.ColX[Math.Min(m.MaxCols, pc.Col + pc.Cell.ColSpan)] - x;
                                    int h = m.RowY[Math.Min(m.TotalRows, pc.Row + pc.Cell.RowSpan)] - y;
                                    Color cellBg = pc.Cell.BgColor.HasValue
                                        ? CompositeOver(pc.Cell.BgColor.Value, Color.White)
                                        : (pc.Cell.IsHeader ? HeaderBgColor : Color.White);
                                    DrawCellLines(g, pc, x, y, w, h, padX, padY, cellBg, fontPool, brushPool, baseFontPx, scale, sfDraw);
                                }
                            }

                            res.DibBytes = NativeClipboard.ConvertBitmap24ToDib(bmp);
                            if ((long)imgW * imgH <= MaxPngPixels)
                            {
                                using (MemoryStream ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); res.PngBytes = ms.ToArray(); }
                            }
                        }

                        res.Rows = grandRows; res.Cols = grandCols; res.Cells = grandCells;
                        res.PixelWidth = imgW; res.PixelHeight = imgH;
                        return res;
                    }
                }
                finally
                {
                    foreach (Font f in fontPool.Values) f.Dispose();
                    foreach (SolidBrush b in brushPool.Values) b.Dispose();
                    foreach (Pen p in penPool.Values) p.Dispose();
                }
            }
            catch (Exception ex) { AppLogger.Log("FastGdiTableRenderer error: " + ex.Message); res.Skipped = true; res.Reason = "gdi-exception:" + ex.Message; return res; }
        }

        private static void FitColumns(float[] widths, float[] requested, float target, float minWidth)
        {
            float budget = target, weight = 0f;
            int flexible = 0;
            for (int c = 0; c < widths.Length; c++)
            {
                if (requested[c] > 0f) { widths[c] = (float)Math.Round(widths[c]); budget -= widths[c]; }
                else { budget -= minWidth; flexible++; weight += widths[c] - minWidth; }
            }
            // Divide remaining space cumulatively to avoid one rounding error per column.
            if (flexible == 0 && budget <= 0f) return;
            float total = weight > 0f ? weight : flexible > 0 ? flexible : widths.Length;
            float cumulative = 0f, allocated = 0f;
            for (int c = 0; c < widths.Length; c++)
            {
                if (flexible > 0 && requested[c] > 0f) continue;
                cumulative += weight > 0f ? widths[c] - minWidth : 1f;
                float next = (float)Math.Round(Math.Max(0f, budget) * cumulative / total);
                widths[c] = (flexible > 0 ? minWidth : widths[c]) + next - allocated;
                allocated = next;
            }
        }

        private static float MeasureUnwrappedMaxWidth(Graphics g, CellInfo cell, Dictionary<int, Font> fontPool, float baseFontPx, float scale, StringFormat sfMeasure, Dictionary<MeasureKey, float> measurements)
        {
            if (cell.Runs == null || cell.Runs.Count == 0) return 0f;
            float maxW = 0f, curW = 0f;
            for (int i = 0; i < cell.Runs.Count; i++)
            {
                TextRun run = cell.Runs[i];
                if (run.IsLineBreak) { if (curW > maxW) maxW = curW; curW = 0f; continue; }
                if (string.IsNullOrEmpty(run.Text)) continue;
                Font f = GetPooledFont(fontPool, run.Style, baseFontPx, scale);
                float w = MeasureRunWidth(g, run.Text, f, sfMeasure, measurements);
                if (run.Style.Italic) w += 1.5f * scale;
                curW += w;
            }
            return curW > maxW ? curW : maxW;
        }

        // A short price often repeats in several styles. Keep each pooled font's advance
        // separately within the existing 128-entry per-render budget, never a wrapped line.
        private struct MeasureKey : IEquatable<MeasureKey>
        {
            public Font Font;
            public string Text;
            public bool Equals(MeasureKey other) { return ReferenceEquals(Font, other.Font) && Text == other.Text; }
            public override bool Equals(object obj) { return obj is MeasureKey && Equals((MeasureKey)obj); }
            public override int GetHashCode()
            {
                return Text.GetHashCode() ^ System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Font);
            }
        }

        private static float MeasureRunWidth(Graphics g, string text, Font font, StringFormat sfMeasure,
            Dictionary<MeasureKey, float> measurements = null)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            if (measurements == null || text.Length > 64) return g.MeasureString(text, font, 100000, sfMeasure).Width;
            var key = new MeasureKey { Text = text, Font = font };
            float width;
            if (measurements.TryGetValue(key, out width)) return width;
            width = g.MeasureString(text, font, 100000, sfMeasure).Width;
            if (measurements.Count < 128) measurements.Add(key, width);
            return width;
        }

        private static void GetFontMetrics(Graphics g, Font f, out float ascent, out float lineH)
        {
            float em = f.FontFamily.GetEmHeight(f.Style);
            ascent = f.Size * f.FontFamily.GetCellAscent(f.Style) / Math.Max(1f, em);
            lineH = Math.Max(f.GetHeight(g), f.Size * 1.32f);
        }

        private static List<VisualLine> LayoutCellLines(
            Graphics g, CellInfo cell, float maxWidthPx, Dictionary<int, Font> fontPool,
            float baseFontPx, float scale, StringFormat sfMeasure, Dictionary<MeasureKey, float> measurements, out float totalHeight)
        {
            var lines = new List<VisualLine>(2);
            totalHeight = 0f;
            if (cell.Runs == null || cell.Runs.Count == 0) return lines;

            float defaultAscent, defaultLineH;
            Font defaultFont = GetPooledFont(fontPool, cell.BaseStyle, baseFontPx, scale);
            GetFontMetrics(g, defaultFont, out defaultAscent, out defaultLineH);

            VisualLine cur = new VisualLine();
            for (int ri = 0; ri < cell.Runs.Count; ri++)
            {
                TextRun run = cell.Runs[ri];
                if (run.IsLineBreak)
                {
                    FinalizeLine(cur, defaultAscent, defaultLineH);
                    lines.Add(cur);
                    cur = new VisualLine();
                    continue;
                }
                if (string.IsNullOrEmpty(run.Text)) continue;

                Font f = GetPooledFont(fontPool, run.Style, baseFontPx, scale);
                float ascent = defaultAscent, lineH = defaultLineH;
                if (!ReferenceEquals(f, defaultFont)) GetFontMetrics(g, f, out ascent, out lineH);
                string rem = run.Text;

                while (rem.Length > 0)
                {
                    if (cur.Slices.Count == 0 && rem[0] == ' ' && lines.Count > 0)
                    {
                        rem = rem.TrimStart(' ');
                        if (rem.Length == 0) break;
                    }
                    float avail = maxWidthPx - cur.TotalWidth;
                    float fullW = MeasureRunWidth(g, rem, f, sfMeasure, measurements);
                    if (run.Style.Italic) fullW += 1.5f * scale;
                    if (fullW <= avail + 0.5f)
                    {
                        AppendSlice(cur, rem, run.Style, fullW, ascent, lineH);
                        break;
                    }

                    // Find largest fitting prefix via binary search
                    int fit = FindFittingPrefixLen(g, rem, f, sfMeasure, avail);
                    if (fit <= 0)
                    {
                        if (cur.Slices.Count > 0)
                        {
                            FinalizeLine(cur, defaultAscent, defaultLineH);
                            lines.Add(cur);
                            cur = new VisualLine();
                            continue;
                        }
                        fit = 1;
                    }
                    else if (fit < rem.Length)
                    {
                        int brk = FindPreferredBreakIndex(rem, fit);
                        if (brk > 0) fit = brk;
                        else if (cur.Slices.Count > 0 && !IsBreakableChar(rem[fit]) && !IsBreakableChar(rem[fit - 1]))
                        {
                            // Keep ASCII word intact on next line if it fits there
                            FinalizeLine(cur, defaultAscent, defaultLineH);
                            lines.Add(cur);
                            cur = new VisualLine();
                            continue;
                        }
                    }

                    string head = rem.Substring(0, fit);
                    float headW = MeasureRunWidth(g, head, f, sfMeasure, measurements);
                    AppendSlice(cur, head, run.Style, headW, ascent, lineH);
                    rem = rem.Substring(fit);
                    if (rem.Length > 0)
                    {
                        FinalizeLine(cur, defaultAscent, defaultLineH);
                        lines.Add(cur);
                        cur = new VisualLine();
                    }
                }
            }

            if (cur.Slices.Count > 0)
            {
                FinalizeLine(cur, defaultAscent, defaultLineH);
                lines.Add(cur);
            }

            for (int i = 0; i < lines.Count; i++) totalHeight += lines[i].LineHeight;
            return lines;
        }

        private static void AppendSlice(VisualLine line, string text, RunStyle style, float width, float ascent, float lineH)
        {
            line.Slices.Add(new RunSlice { Text = text, Style = style, Width = width, Ascent = ascent, LineHeight = lineH });
            line.TotalWidth += width;
            if (ascent > line.MaxAscent) line.MaxAscent = ascent;
            if (lineH > line.LineHeight) line.LineHeight = lineH;
        }

        private static void FinalizeLine(VisualLine line, float defaultAscent, float defaultLineH)
        {
            if (line.LineHeight <= 0f) { line.LineHeight = defaultLineH; line.MaxAscent = defaultAscent; }
        }

        private static int FindFittingPrefixLen(Graphics g, string text, Font f, StringFormat sf, float maxW)
        {
            if (maxW <= 0f || string.IsNullOrEmpty(text)) return 0;
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                if (MeasureRunWidth(g, text.Substring(0, mid), f, sf) <= maxW + 0.5f) lo = mid;
                else hi = mid - 1;
            }
            return lo;
        }

        private static int FindPreferredBreakIndex(string text, int fit)
        {
            if (fit <= 0 || fit >= text.Length) return fit;
            if (IsBreakableChar(text[fit]) || IsBreakableChar(text[fit - 1])) return fit;
            for (int i = fit; i >= 1; i--)
            {
                char prev = text[i - 1];
                if (prev == ' ' || prev == '-' || prev == '/' || prev == '、' || prev == '，' || prev == '。' || prev == '；' || prev >= '\u2E80')
                    return i;
            }
            return 0;
        }

        private static bool IsBreakableChar(char ch)
        {
            return ch == ' ' || ch == '-' || ch == '/' || ch >= '\u2E80';
        }

        private static void DrawCellLines(
            Graphics g, PlacedCell pc, int x, int y, int w, int h, float padX, float padY, Color cellBg,
            Dictionary<int, Font> fontPool, Dictionary<int, SolidBrush> brushPool, float baseFontPx, float scale, StringFormat sfDraw)
        {
            float availW = Math.Max(1f, w - padX * 2f);
            float availH = Math.Max(1f, h - padY * 2f);
            float startY;
            if (pc.Cell.VAlign == StringAlignment.Near) startY = y + padY;
            else if (pc.Cell.VAlign == StringAlignment.Far) startY = y + padY + Math.Max(0f, availH - pc.TotalLinesHeight);
            else startY = y + padY + Math.Max(0f, (availH - pc.TotalLinesHeight) * 0.5f);

            GraphicsState saved = g.Save();
            try
            {
                g.SetClip(new Rectangle(x + 1, y + 1, Math.Max(1, w - 2), Math.Max(1, h - 2)));
                float lineY = startY;
                for (int li = 0; li < pc.Lines.Count; li++)
                {
                    VisualLine line = pc.Lines[li];
                    float curX;
                    if (pc.Cell.HAlign == StringAlignment.Center) curX = x + padX + Math.Max(0f, (availW - line.TotalWidth) * 0.5f);
                    else if (pc.Cell.HAlign == StringAlignment.Far) curX = x + padX + Math.Max(0f, availW - line.TotalWidth);
                    else curX = x + padX;

                    for (int si = 0; si < line.Slices.Count; si++)
                    {
                        RunSlice slice = line.Slices[si];
                        Color effBg = cellBg;
                        if (slice.Style.InlineBgColor.HasValue)
                        {
                            effBg = CompositeOver(slice.Style.InlineBgColor.Value, cellBg);
                            g.FillRectangle(GetPooledBrush(brushPool, effBg), curX, lineY, slice.Width, line.LineHeight);
                        }
                        Color fg = slice.Style.FgColor.HasValue ? CompositeOver(slice.Style.FgColor.Value, effBg) : DefaultFgColor;
                        if (IsLowContrast(fg, effBg)) fg = IsDarkColor(effBg) ? Color.White : DefaultFgColor;
                        Font f = GetPooledFont(fontPool, slice.Style, baseFontPx, scale);
                        float drawY = lineY + Math.Max(0f, line.MaxAscent - slice.Ascent);
                        g.DrawString(slice.Text, f, GetPooledBrush(brushPool, fg), curX, drawY, sfDraw);
                        // GDI+ ties a font strike to the glyph brush. Paint a separately colored line only once.
                        if (slice.Style.Strikeout && slice.Style.StrikeColor.HasValue)
                        {
                            float barY = (float)Math.Round(drawY + slice.Ascent - f.Size * .32f);
                            float thickness = Math.Max(1f, (float)Math.Round(f.Size * .06f));
                            g.FillRectangle(GetPooledBrush(brushPool, slice.Style.StrikeColor.Value), curX, barY, slice.Width, thickness);
                        }
                        curX += slice.Width;
                    }
                    lineY += line.LineHeight;
                }
            }
            finally { g.Restore(saved); }
        }

        private static BorderEdge ResolveSide(BorderEdge primary, BorderEdge msoFallback, bool isOuter) { return primary.Visible ? primary : (isOuter && msoFallback.Visible ? msoFallback : primary); }

        private static void DrawEdgePass(Graphics g, Dictionary<long, Pen> pool, BorderEdge e, int x1, int y1, int x2, int y2, bool thickPass, float scale)
        {
            if (!e.Visible) return;
            bool isThick = e.WidthPx >= 2 || e.Style == BorderStyleKind.Double;
            if (isThick != thickPass) return;
            Color c = e.Color.IsEmpty ? WindowTextBorderColor : CompositeOver(e.Color, Color.White);
            if (e.Style == BorderStyleKind.Double)
            {
                Pen p = GetPooledPen(pool, c, 1, BorderStyleKind.Solid);
                g.DrawLine(p, x1, y1, x2, y2);
                if (y1 == y2) g.DrawLine(p, x1, y1 + 2, x2, y2 + 2);
                else g.DrawLine(p, x1 + 2, y1, x2 + 2, y2);
                return;
            }
            int width = isThick ? (int)Math.Round(e.WidthPx * scale) : 1;
            g.DrawLine(GetPooledPen(pool, c, width, e.Style), x1, y1, x2, y2);
        }

        private static bool IsTagBoundary(char c) { return c == '>' || c == '/' || c == ' ' || c == '\t' || c == '\r' || c == '\n'; }
        private static bool MatchesTagAt(string html, int pos, string tag)
        {
            return pos + tag.Length <= html.Length &&
                   string.Compare(html, pos, tag, 0, tag.Length, StringComparison.OrdinalIgnoreCase) == 0 &&
                   (pos + tag.Length == html.Length || IsTagBoundary(html[pos + tag.Length]));
        }

        private static int FindTagClose(string html, int start)
        {
            char q = '\0';
            for (int i = start; i < html.Length; i++)
            {
                char c = html[i];
                if (q != '\0') { if (c == q) q = '\0'; }
                else if (c == '"' || c == '\'') q = c;
                else if (c == '>') return i;
            }
            return -1;
        }

        private static List<TableSlice> ExtractTopLevelTables(string html, out string outsideHtml)
        {
            var list = new List<TableSlice>();
            StringBuilder outside = new StringBuilder(html.Length);
            int len = html.Length, pos = 0, depth = 0, aStart = -1, aEnd = -1, iStart = -1, lastOut = 0;
            while (pos < len)
            {
                int lt = html.IndexOf('<', pos);
                if (lt < 0) break;
                bool isClose = lt + 1 < len && html[lt + 1] == '/';
                int ns = isClose ? lt + 2 : lt + 1;
                if (MatchesTagAt(html, ns, "table"))
                {
                    int gt = FindTagClose(html, ns + 5);
                    if (gt < 0) break;
                    if (!isClose)
                    {
                        if (!(gt > lt && html[gt - 1] == '/'))
                        {
                            if (depth == 0) { if (lt > lastOut) outside.Append(html, lastOut, lt - lastOut); aStart = ns + 5; aEnd = gt; iStart = gt + 1; }
                            depth++;
                        }
                    }
                    else if (depth > 0 && --depth == 0)
                    {
                        list.Add(new TableSlice { Attrs = aEnd > aStart ? html.Substring(aStart, aEnd - aStart) : "", InnerHtml = lt > iStart ? html.Substring(iStart, lt - iStart) : "" });
                        lastOut = gt + 1;
                    }
                    pos = gt + 1;
                }
                else pos = lt + 1;
            }
            if (depth == 0 && lastOut < len) outside.Append(html, lastOut, len - lastOut);
            outsideHtml = outside.ToString();
            return list;
        }

        private static List<TableSlice> ExtractRows(string html)
        {
            var list = new List<TableSlice>();
            if (string.IsNullOrEmpty(html)) return list;
            const string tagName = "tr";
            // DOMParser inserts tbody around bare rows. Nested tables must not change the current section.
            var section = new TableSlice { Tag = "tbody" };
            int len = html.Length, tl = tagName.Length, pos = 0, tDepth = 0, cStart = -1, aStart = -1, aEnd = -1;
            while (pos < len)
            {
                int lt = html.IndexOf('<', pos);
                if (lt < 0) break;
                bool isClose = lt + 1 < len && html[lt + 1] == '/';
                int ns = isClose ? lt + 2 : lt + 1;
                if (MatchesTagAt(html, ns, "table"))
                {
                    int gt = FindTagClose(html, ns + 5); if (gt < 0) break;
                    if (!isClose) { if (!(gt > lt && html[gt - 1] == '/')) tDepth++; } else if (tDepth > 0) tDepth--;
                    pos = gt + 1; continue;
                }
                if (tDepth == 0 && (MatchesTagAt(html, ns, "thead") || MatchesTagAt(html, ns, "tbody") || MatchesTagAt(html, ns, "tfoot")))
                {
                    int gt = FindTagClose(html, ns + 5); if (gt < 0) break;
                    if (cStart >= 0)
                    {
                        list.Add(new TableSlice { Section = section, Attrs = html.Substring(aStart, aEnd - aStart), InnerHtml = html.Substring(cStart, lt - cStart) });
                        cStart = -1;
                    }
                    section = isClose ? new TableSlice { Tag = "tbody" } :
                        new TableSlice { Tag = html.Substring(ns, 5).ToLowerInvariant(), Attrs = html.Substring(ns + 5, gt - ns - 5) };
                    pos = gt + 1;
                    continue;
                }
                if (tDepth == 0 && MatchesTagAt(html, ns, tagName))
                {
                    int gt = FindTagClose(html, ns + tl); if (gt < 0) break;
                    if (!isClose)
                    {
                        if (cStart >= 0) list.Add(new TableSlice { Section = section, Attrs = aEnd > aStart ? html.Substring(aStart, aEnd - aStart) : "", InnerHtml = lt > cStart ? html.Substring(cStart, lt - cStart) : "" });
                        aStart = ns + tl; aEnd = gt; cStart = gt + 1;
                    }
                    else if (cStart >= 0)
                    {
                        list.Add(new TableSlice { Section = section, Attrs = aEnd > aStart ? html.Substring(aStart, aEnd - aStart) : "", InnerHtml = lt > cStart ? html.Substring(cStart, lt - cStart) : "" });
                        cStart = -1;
                    }
                    pos = gt + 1;
                }
                else pos = lt + 1;
            }
            if (cStart >= 0 && cStart < len) list.Add(new TableSlice { Section = section, Attrs = aEnd > aStart ? html.Substring(aStart, aEnd - aStart) : "", InnerHtml = html.Substring(cStart) });
            return list;
        }

        private static List<CellToken> ExtractTopLevelCells(string trInner)
        {
            var list = new List<CellToken>();
            if (string.IsNullOrEmpty(trInner)) return list;
            int len = trInner.Length, pos = 0, tDepth = 0, aStart = -1, aEnd = -1, iStart = -1;
            string curTag = null;
            while (pos < len)
            {
                int lt = trInner.IndexOf('<', pos);
                if (lt < 0) break;
                bool isClose = lt + 1 < len && trInner[lt + 1] == '/';
                int ns = isClose ? lt + 2 : lt + 1;
                if (MatchesTagAt(trInner, ns, "table"))
                {
                    int gt = FindTagClose(trInner, ns + 5); if (gt < 0) break;
                    if (!isClose) { if (!(gt > lt && trInner[gt - 1] == '/')) tDepth++; } else if (tDepth > 0) tDepth--;
                    pos = gt + 1; continue;
                }
                if (tDepth == 0 && (MatchesTagAt(trInner, ns, "td") || MatchesTagAt(trInner, ns, "th")))
                {
                    int gt = FindTagClose(trInner, ns + 2); if (gt < 0) break;
                    string tag = (trInner[ns + 1] == 'h' || trInner[ns + 1] == 'H') ? "th" : "td";
                    if (!isClose)
                    {
                        if (iStart >= 0) list.Add(new CellToken { TagName = curTag, Attrs = aEnd > aStart ? trInner.Substring(aStart, aEnd - aStart) : "", InnerHtml = lt > iStart ? trInner.Substring(iStart, lt - iStart) : "" });
                        curTag = tag; aStart = ns + 2; aEnd = gt; iStart = gt + 1;
                    }
                    else if (iStart >= 0)
                    {
                        list.Add(new CellToken { TagName = curTag, Attrs = aEnd > aStart ? trInner.Substring(aStart, aEnd - aStart) : "", InnerHtml = lt > iStart ? trInner.Substring(iStart, lt - iStart) : "" });
                        iStart = -1; curTag = null;
                    }
                    pos = gt + 1;
                }
                else pos = lt + 1;
            }
            if (iStart >= 0 && iStart < len) list.Add(new CellToken { TagName = curTag, Attrs = aEnd > aStart ? trInner.Substring(aStart, aEnd - aStart) : "", InnerHtml = trInner.Substring(iStart) });
            return list;
        }

        private static Font GetPooledFont(Dictionary<int, Font> pool, RunStyle st, float baseFontPx, float scale)
        {
            FontStyle fs = FontStyle.Regular;
            if (st.Bold) fs |= FontStyle.Bold;
            if (st.Italic) fs |= FontStyle.Italic;
            if (st.Underline) fs |= FontStyle.Underline;
            if (st.Strikeout && !st.StrikeColor.HasValue) fs |= FontStyle.Strikeout;
            int px = (int)Math.Round(st.FontSizePx > 0f ? Math.Max(10f, Math.Min(24f, st.FontSizePx)) * scale : baseFontPx);
            int key = (px << 4) | ((int)fs & 0x0F);
            Font f;
            if (!pool.TryGetValue(key, out f)) pool[key] = f = new Font("Microsoft YaHei", px, fs, GraphicsUnit.Pixel);
            return f;
        }

        private static SolidBrush GetPooledBrush(Dictionary<int, SolidBrush> pool, Color c)
        {
            int key = c.ToArgb();
            SolidBrush b;
            if (!pool.TryGetValue(key, out b)) pool[key] = b = new SolidBrush(c);
            return b;
        }

        private static Pen GetPooledPen(Dictionary<long, Pen> pool, Color c, int w, BorderStyleKind style)
        {
            int nw = Math.Max(1, Math.Min(15, w)); // Four width bits in the pen key.
            long key = ((long)(uint)c.ToArgb() << 8) | ((uint)nw << 4) | (uint)style;
            Pen p;
            if (!pool.TryGetValue(key, out p))
            {
                p = new Pen(c, nw);
                if (style == BorderStyleKind.Dashed) p.DashStyle = DashStyle.Dash;
                else if (style == BorderStyleKind.Dotted) p.DashStyle = DashStyle.Dot;
                pool[key] = p;
            }
            return p;
        }

        private static Color CompositeOver(Color top, Color bottom)
        {
            if (top.A >= 255) return top;
            if (top.A <= 0) return bottom;
            int a = top.A, inv = 255 - a;
            return Color.FromArgb(255,
                (top.R * a + bottom.R * inv + 127) / 255,
                (top.G * a + bottom.G * inv + 127) / 255,
                (top.B * a + bottom.B * inv + 127) / 255);
        }

        private static double Lum(Color c) { return 0.299 * c.R + 0.587 * c.G + 0.114 * c.B; }
        private static bool IsDarkColor(Color c) { return Lum(c) < 120.0; }
        private static bool IsLowContrast(Color fg, Color bg)
        {
            // A small luminance difference alone does not imply identical colors.
            return Math.Abs(fg.R - bg.R) < 28 && Math.Abs(fg.G - bg.G) < 28 && Math.Abs(fg.B - bg.B) < 28;
        }

        private static readonly char[] Spaces = { ' ', '\t', '\r', '\n', '\f' };

        private sealed class CssElement
        {
            public readonly CssElement Parent;
            public readonly string Tag;
            public readonly string[] Classes;
            // Do not allocate a large StyleProps for every unstyled grid cell.
            public static readonly StyleProps Empty = new StyleProps();
            public readonly StyleProps Style;

            public CssElement(string tag, string attrs, CssElement parent, StyleSheet sheet)
            {
                Parent = parent;
                Tag = tag;
                bool hasAttrs = !string.IsNullOrEmpty(attrs);
                if (!hasAttrs && parent != null && !sheet.MayMatchTag(tag)) { Style = Empty; return; }
                Style = new StyleProps();
                Match sm = hasAttrs ? RxAttrStyle.Match(attrs) : Match.Empty;
                if (hasAttrs && sm.Length != attrs.Length)
                {
                    Match cm = RxAttrClass.Match(attrs);
                    if (cm.Success)
                    {
                        string cv = cm.Groups[1].Success ? cm.Groups[1].Value : cm.Groups[2].Success ? cm.Groups[2].Value : cm.Groups[3].Value;
                        Classes = cv.Split(Spaces, StringSplitOptions.RemoveEmptyEntries);
                    }
                    ApplyHtmlAttributes(tag, attrs, Style);
                }
                sheet.Apply(this);
                if (sm.Success) MergeStyleProps(Style, ParseDeclarationBlock(sm.Groups[1].Success ? sm.Groups[1].Value : sm.Groups[2].Value));
            }
        }

        private static void ApplyHtmlAttributes(string tagName, string attrs, StyleProps m)
        {
            if (RxAttrHidden.IsMatch(attrs)) m.Hidden = true;
            if (RxAttrNoWrap.IsMatch(attrs)) m.NoWrap = true;
            foreach (Match size in RxAttrDimension.Matches(attrs))
            {
                float px = ParseDimension(size.Groups[2].Value, true);
                if (size.Groups[1].Value.Equals("width", StringComparison.OrdinalIgnoreCase)) m.WidthHint = px;
                else m.HeightHint = px;
            }
            Match mBg = RxAttrBgColor.Match(attrs); if (mBg.Success) { Color? c = ParseColor(mBg.Groups[1].Value); if (c.HasValue) m.BgColor = c; }
            Match mCol = RxAttrColor.Match(attrs); if (mCol.Success) { Color? c = ParseColor(mCol.Groups[1].Value); if (c.HasValue) m.FgColor = c; }
            Match mAl = RxAttrAlign.Match(attrs); if (mAl.Success) { StringAlignment? al = ParseAlign(mAl.Groups[1].Value); if (al.HasValue) m.HAlign = al; }
            Match mVa = RxAttrValign.Match(attrs); if (mVa.Success) { StringAlignment? va = ParseVAlign(mVa.Groups[1].Value); if (va.HasValue) m.VAlign = va; }
            if (string.Equals(tagName, "font", StringComparison.OrdinalIgnoreCase))
            {
                Match mFs = RxAttrFontSize.Match(attrs);
                int fsv;
                if (mFs.Success && int.TryParse(mFs.Groups[1].Value, out fsv))
                {
                    float[] map = { 10f, 10f, 12f, 13f, 15f, 18f, 21f, 24f };
                    m.FontSizePx = map[Math.Max(0, Math.Min(map.Length - 1, fsv))];
                }
            }
        }

        private static void MergeStyleProps(StyleProps d, StyleProps s)
        {
            if (s == null) return;
            if (s.BgColor.HasValue) d.BgColor = s.BgColor;
            if (s.FgColor.HasValue) d.FgColor = s.FgColor;
            d.BorderTop.MergeFrom(s.BorderTop);
            d.BorderRight.MergeFrom(s.BorderRight);
            d.BorderBottom.MergeFrom(s.BorderBottom);
            d.BorderLeft.MergeFrom(s.BorderLeft);
            if (s.MsoBorderTop.Specified) d.MsoBorderTop = s.MsoBorderTop;
            if (s.MsoBorderRight.Specified) d.MsoBorderRight = s.MsoBorderRight;
            if (s.MsoBorderBottom.Specified) d.MsoBorderBottom = s.MsoBorderBottom;
            if (s.MsoBorderLeft.Specified) d.MsoBorderLeft = s.MsoBorderLeft;
            if (s.MsoInsideBorder.Specified) d.MsoInsideBorder = s.MsoInsideBorder;
            if (s.FontSizePx > 0f) d.FontSizePx = s.FontSizePx;
            if (s.WidthHint > 0f) d.WidthHint = s.WidthHint;
            if (s.HeightHint > 0f) d.HeightHint = s.HeightHint;
            if (s.FixedLayout.HasValue) d.FixedLayout = s.FixedLayout;
            if (s.AtomicInline.HasValue) d.AtomicInline = s.AtomicInline;
            if (s.NoWrap.HasValue) d.NoWrap = s.NoWrap;
            if (s.HasDecorationColor) { d.HasDecorationColor = true; d.DecorationColor = s.DecorationColor; }
            if (s.Bold.HasValue) d.Bold = s.Bold;
            if (s.Italic.HasValue) d.Italic = s.Italic;
            if (s.TextDecorationNone) { d.TextDecorationNone = true; d.Strikeout = false; d.Underline = false; }
            else if (s.Strikeout.HasValue || s.Underline.HasValue)
            {
                d.TextDecorationNone = false;
                if (s.Strikeout.HasValue) d.Strikeout = s.Strikeout;
                if (s.Underline.HasValue) d.Underline = s.Underline;
            }
            if (s.Hidden) d.Hidden = true;
            if (s.HAlign.HasValue) d.HAlign = s.HAlign;
            if (s.VAlign.HasValue) d.VAlign = s.VAlign;
        }

        private static CellInfo ParseCell(string tagName, string attrs, string innerHtml, CssElement row, StyleSheet sheet)
        {
            var cell = new CssElement(tagName, attrs, row, sheet);
            var info = new CellInfo { IsHeader = tagName.Equals("th", StringComparison.OrdinalIgnoreCase) };
            if (info.IsHeader) { info.BaseStyle.Bold = true; info.HAlign = StringAlignment.Center; }
            // Compute the two outer layers before the row and cell. Do not inherit table borders.
            ApplyStyleProps(info, row.Parent.Parent.Style, false);
            ApplyStyleProps(info, row.Parent.Style, false);
            ApplyStyleProps(info, row.Style, true);
            ApplyStyleProps(info, cell.Style, true);
            info.WidthHint = cell.Style.WidthHint;
            info.HeightHint = cell.Style.HeightHint;
            info.RowHeightHint = row.Style.HeightHint;

            int v;
            Match mCol = RxAttrColSpan.Match(attrs ?? ""); if (mCol.Success && int.TryParse(mCol.Groups[1].Value, out v) && v >= 1 && v <= 100) info.ColSpan = v;
            Match mRow = RxAttrRowSpan.Match(attrs ?? ""); if (mRow.Success && int.TryParse(mRow.Groups[1].Value, out v) && v >= 1 && v <= 200) info.RowSpan = v;

            ParseCellRuns(info, innerHtml ?? "", cell, sheet);
            return info;
        }

        private static void ParseCellRuns(
            CellInfo info, string innerHtml, CssElement cell, StyleSheet sheet)
        {
            // Plain cells need the same whitespace normalization but no inline stack.
            if (innerHtml.IndexOf('<') < 0)
            {
                info.Text = NormalizeHtmlTextChunk(innerHtml, true).TrimEnd(' ');
                if (info.Text.Length != 0) AppendOrCoalesceRun(info.Runs, info.Text, info.BaseStyle);
                return;
            }
            var stack = new List<InlineFrame>(4);
            stack.Add(new InlineFrame { TagName = "#cell", Element = cell, Style = info.BaseStyle, SkipContent = false });
            var runs = new List<TextRun>(4);
            bool hasEmittedAnyText = false;
            bool hasTextOnCurrentLine = false;
            bool pendingBlockBreak = false;
            bool adoptedBlockAlign = cell.Style.HAlign.HasValue;
            bool prevEndedWithSpace = false;

            int pos = 0, len = innerHtml.Length;
            while (pos < len)
            {
                int lt = innerHtml.IndexOf('<', pos);
                if (lt < 0) lt = len;
                if (lt > pos)
                {
                    InlineFrame top = stack[stack.Count - 1];
                    if (!top.SkipContent)
                    {
                        string rawText = innerHtml.Substring(pos, lt - pos);
                        string norm = NormalizeHtmlTextChunk(rawText, !hasTextOnCurrentLine || prevEndedWithSpace);
                        if (norm.Length > 0)
                        {
                            if (pendingBlockBreak && hasEmittedAnyText)
                            {
                                TrimTrailingSpaceOnLastRun(runs);
                                runs.Add(new TextRun { IsLineBreak = true });
                                hasTextOnCurrentLine = false;
                                prevEndedWithSpace = false;
                                norm = norm.TrimStart(' ');
                            }
                            pendingBlockBreak = false;
                            if (norm.Length > 0)
                            {
                                AppendOrCoalesceRun(runs, norm, top.Style);
                                hasEmittedAnyText = true;
                                hasTextOnCurrentLine = true;
                                prevEndedWithSpace = norm[norm.Length - 1] == ' ';
                            }
                        }
                    }
                }
                if (lt >= len) break;

                int gt = FindTagClose(innerHtml, lt + 1);
                if (gt < 0) break;
                pos = gt + 1;

                if (lt + 1 >= gt) continue;
                char first = innerHtml[lt + 1];
                if (first == '!' || first == '?') continue;

                bool isClose = first == '/';
                int ns = isClose ? lt + 2 : lt + 1;
                while (ns < gt && char.IsWhiteSpace(innerHtml[ns])) ns++;
                int ne = ns;
                while (ne < gt && !IsTagBoundary(innerHtml[ne])) ne++;
                if (ne <= ns) continue;
                string tag = innerHtml.Substring(ns, ne - ns).ToLowerInvariant();
                bool selfClosing = !isClose && gt > lt && innerHtml[gt - 1] == '/';

                if (tag == "br")
                {
                    if (!stack[stack.Count - 1].SkipContent)
                    {
                        TrimTrailingSpaceOnLastRun(runs);
                        runs.Add(new TextRun { IsLineBreak = true });
                        hasTextOnCurrentLine = false;
                        pendingBlockBreak = false;
                        prevEndedWithSpace = false;
                    }
                    continue;
                }

                if (isClose)
                {
                    if (IsBlockTag(tag) && hasTextOnCurrentLine) pendingBlockBreak = true;
                    for (int si = stack.Count - 1; si >= 1; si--)
                    {
                        if (stack[si].TagName == tag)
                        {
                            stack.RemoveRange(si, stack.Count - si);
                            break;
                        }
                    }
                    continue;
                }

                bool isVoid = selfClosing || tag == "img" || tag == "hr" || tag == "input" || tag == "meta" || tag == "link" || tag == "col" || tag == "wbr";
                string tagAttrs = ne < gt ? innerHtml.Substring(ne, (selfClosing ? gt - 1 : gt) - ne) : "";

                if (IsBlockTag(tag) && hasTextOnCurrentLine) pendingBlockBreak = true;

                InlineFrame parent = stack[stack.Count - 1];
                RunStyle child = parent.Style;
                CssElement element = null;
                bool skipChild = parent.SkipContent || tag == "o:p" || tag == "style" || tag == "script";

                if (!skipChild)
                {
                    // Semantic defaults for decorations are resolved after matching this element's CSS.
                    switch (tag)
                    {
                        case "b": case "strong": child.Bold = true; break;
                        case "i": case "em": child.Italic = true; break;
                        case "mark": child.InlineBgColor = DefaultMarkBgColor; break;
                    }

                    element = new CssElement(tag, tagAttrs, parent.Element, sheet);
                    StyleProps isp = element.Style;
                    if (isp.Hidden) skipChild = true;
                    else
                    {
                        if (isp.Bold.HasValue) child.Bold = isp.Bold.Value;
                        if (isp.Italic.HasValue) child.Italic = isp.Italic.Value;
                        if (isp.FgColor.HasValue) child.FgColor = isp.FgColor;
                        if (isp.BgColor.HasValue && !IsBlockTag(tag)) child.InlineBgColor = isp.BgColor;
                        if (isp.FontSizePx > 0f) child.FontSizePx = isp.FontSizePx;
                        // Decorations propagate through ordinary inlines even when their own line is none.
                        // An atomic inline starts a separate formatting context.
                        bool inherit = isp.AtomicInline != true;
                        bool ownStrike = isp.Strikeout ?? (tag == "s" || tag == "del" || tag == "strike");
                        bool ownUnderline = isp.Underline ?? (tag == "u" || tag == "ins");
                        child.Strikeout = ownStrike || (inherit && parent.Style.Strikeout);
                        child.Underline = ownUnderline || (inherit && parent.Style.Underline);
                        if (ownStrike) child.StrikeColor = isp.DecorationColor;
                        else if (!child.Strikeout) child.StrikeColor = null;
                        else if (isp.FgColor.HasValue && !child.StrikeColor.HasValue)
                            child.StrikeColor = parent.Style.FgColor ?? DefaultFgColor;
                        if (!adoptedBlockAlign && IsBlockTag(tag) && isp.HAlign.HasValue)
                        {
                            info.HAlign = isp.HAlign.Value;
                            adoptedBlockAlign = true;
                        }
                    }
                }

                if (!isVoid) stack.Add(new InlineFrame { TagName = tag, Element = element, Style = child, SkipContent = skipChild });
            }

            // Trim leading & trailing empty line breaks and trailing spaces
            while (runs.Count > 0 && runs[0].IsLineBreak) runs.RemoveAt(0);
            TrimTrailingSpaceOnLastRun(runs);
            while (runs.Count > 0 && runs[runs.Count - 1].IsLineBreak) runs.RemoveAt(runs.Count - 1);
            TrimTrailingSpaceOnLastRun(runs);

            info.Runs = runs;
            StringBuilder plain = new StringBuilder();
            for (int i = 0; i < runs.Count; i++)
                plain.Append(runs[i].IsLineBreak ? "\n" : runs[i].Text);
            info.Text = plain.ToString();
        }

        private static bool IsBlockTag(string tag)
        {
            return tag == "p" || tag == "div" || tag == "li" || tag == "tr" ||
                   tag == "h1" || tag == "h2" || tag == "h3" || tag == "h4" || tag == "h5" || tag == "h6";
        }

        private static string NormalizeHtmlTextChunk(string raw, bool collapseLeadingSpace)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            // Preserve &nbsp; as non-collapsible space while collapsing ordinary HTML whitespace
            string decoded = DecodeEntitiesPreserveNbsp(raw);
            StringBuilder sb = new StringBuilder(decoded.Length);
            bool inSpace = collapseLeadingSpace;
            for (int i = 0; i < decoded.Length; i++)
            {
                char ch = decoded[i];
                if (ch == '\u00A0')
                {
                    sb.Append(' ');
                    inSpace = false;
                }
                else if (ch == ' ' || ch == '\t' || ch == '\r' || ch == '\n')
                {
                    if (!inSpace) { sb.Append(' '); inSpace = true; }
                }
                else
                {
                    sb.Append(ch);
                    inSpace = false;
                }
            }
            return sb.ToString();
        }

        private static void AppendOrCoalesceRun(List<TextRun> runs, string text, RunStyle style)
        {
            if (runs.Count > 0)
            {
                TextRun last = runs[runs.Count - 1];
                if (!last.IsLineBreak && last.Style.Equals(style))
                {
                    last.Text += text;
                    return;
                }
            }
            runs.Add(new TextRun { Text = text, Style = style });
        }

        private static void TrimTrailingSpaceOnLastRun(List<TextRun> runs)
        {
            while (runs.Count > 0 && !runs[runs.Count - 1].IsLineBreak)
            {
                string trimmed = runs[runs.Count - 1].Text.TrimEnd(' ');
                if (trimmed.Length == 0) { runs.RemoveAt(runs.Count - 1); continue; }
                runs[runs.Count - 1].Text = trimmed;
                break;
            }
        }

        private static void ApplyStyleProps(CellInfo info, StyleProps sp, bool includeEdges)
        {
            if (sp == CssElement.Empty) return;
            if (sp.NoWrap.HasValue) info.NoWrap = sp.NoWrap.Value;
            if (sp.BgColor.HasValue) info.BgColor = CompositeOver(sp.BgColor.Value, info.BgColor ?? Color.White);
            if (sp.FgColor.HasValue) info.BaseStyle.FgColor = sp.FgColor;
            if (includeEdges)
            {
                info.BorderTop = sp.BorderTop.Resolve(info.BorderTop);
                info.BorderRight = sp.BorderRight.Resolve(info.BorderRight);
                info.BorderBottom = sp.BorderBottom.Resolve(info.BorderBottom);
                info.BorderLeft = sp.BorderLeft.Resolve(info.BorderLeft);
                if (sp.MsoBorderTop.Specified) info.MsoFallbackTop = sp.MsoBorderTop;
                if (sp.MsoBorderRight.Specified) info.MsoFallbackRight = sp.MsoBorderRight;
                if (sp.MsoBorderBottom.Specified) info.MsoFallbackBottom = sp.MsoBorderBottom;
                if (sp.MsoBorderLeft.Specified) info.MsoFallbackLeft = sp.MsoBorderLeft;
            }
            if (sp.FontSizePx > 0f) info.BaseStyle.FontSizePx = sp.FontSizePx;
            if (sp.Bold.HasValue) info.BaseStyle.Bold = sp.Bold.Value;
            if (sp.Italic.HasValue) info.BaseStyle.Italic = sp.Italic.Value;
            if (sp.TextDecorationNone)
            {
                info.BaseStyle.Strikeout = false;
                info.BaseStyle.StrikeColor = null;
                info.BaseStyle.Underline = false;
            }
            else
            {
                if (sp.Strikeout.HasValue)
                {
                    info.BaseStyle.Strikeout = sp.Strikeout.Value;
                    info.BaseStyle.StrikeColor = sp.Strikeout.Value ? sp.DecorationColor : null;
                }
                if (sp.Underline.HasValue) info.BaseStyle.Underline = sp.Underline.Value;
            }
            if (sp.HAlign.HasValue) info.HAlign = sp.HAlign.Value;
            if (sp.VAlign.HasValue) info.VAlign = sp.VAlign.Value;
        }

        // Never turn an unsupported compound selector into a global rule for its last tag.
        private sealed class SelectorPart
        {
            public string[] Names;
            public bool Direct;
            public bool Matches(CssElement node)
            {
                if (node == null || (Names[0] != "" && Names[0] != "*" && Names[0] != node.Tag)) return false;
                for (int i = 1; i < Names.Length; i++)
                    if (node.Classes == null || Array.IndexOf(node.Classes, Names[i]) < 0) return false;
                return true;
            }
        }

        private sealed class CssRule
        {
            public readonly List<SelectorPart> Parts = new List<SelectorPart>();
            public int ClassCount, TagCount, Order;
            public StyleProps Style;

            public bool Matches(CssElement node)
            {
                // A '>' chain must match without gaps. A space can skip unmatched ancestors,
                // but the rightmost compound always has to match the actual subject.
                int end = Parts.Count - 1;
                while (end >= 0)
                {
                    int start = end;
                    while (start > 0 && Parts[start].Direct) start--;
                    while (true)
                    {
                        if (node == null) return false;
                        CssElement cursor = node;
                        int i = end;
                        for (; i >= start && Parts[i].Matches(cursor); i--) cursor = cursor.Parent;
                        if (i < start) { node = cursor; break; }
                        if (end == Parts.Count - 1) return false;
                        node = node.Parent;
                    }
                    end = start - 1;
                }
                return true;
            }

            public static int Compare(CssRule a, CssRule b)
            {
                int c = a.ClassCount.CompareTo(b.ClassCount);
                if (c == 0) c = a.TagCount.CompareTo(b.TagCount);
                return c != 0 ? c : a.Order.CompareTo(b.Order);
            }
        }

        private sealed class StyleSheet
        {
            private readonly Dictionary<string, List<CssRule>> _rules = new Dictionary<string, List<CssRule>>();
            private int _order;
            private static readonly Regex Compound = new Regex(@"^(?:\*|[\w-]+)?(?:\.[\w-]+)*\z", RegexOptions.Compiled);

            public bool MayMatchTag(string tag)
            {
                return _rules.Count != 0 && (_rules.ContainsKey(tag) || _rules.ContainsKey("*"));
            }

            public void Add(string selector, StyleProps style)
            {
                var rule = new CssRule { Style = style, Order = _order++ };
                bool direct = false;
                foreach (string token in selector.Replace(">", " > ").Split(Spaces, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (token == ">")
                    {
                        if (direct || rule.Parts.Count == 0) return;
                        direct = true;
                        continue;
                    }
                    if (!Compound.IsMatch(token)) return;
                    var names = token.Split('.');
                    names[0] = names[0].ToLowerInvariant();
                    if (names[0] != "" && names[0] != "*") rule.TagCount++;
                    rule.ClassCount += names.Length - 1;
                    rule.Parts.Add(new SelectorPart { Names = names, Direct = direct });
                    direct = false;
                }
                if (direct || rule.Parts.Count == 0) return;
                string[] last = rule.Parts[rule.Parts.Count - 1].Names;
                string key = last.Length > 1 ? "." + last[1] : last[0];
                List<CssRule> bucket;
                if (!_rules.TryGetValue(key, out bucket)) _rules.Add(key, bucket = new List<CssRule>());
                bucket.Add(rule);
            }

            private void Collect(string key, CssElement node, ref List<CssRule> matches)
            {
                List<CssRule> bucket;
                if (!_rules.TryGetValue(key, out bucket)) return;
                foreach (var rule in bucket)
                {
                    if (!rule.Matches(node)) continue;
                    if (matches == null) matches = new List<CssRule>(2);
                    matches.Add(rule);
                }
            }

            public void Apply(CssElement node)
            {
                if (_rules.Count == 0) return;
                List<CssRule> matches = null;
                Collect("*", node, ref matches);
                Collect(node.Tag, node, ref matches);
                if (node.Classes != null)
                    foreach (string cls in node.Classes) Collect("." + cls, node, ref matches);
                if (matches == null) return;
                if (matches.Count > 1) matches.Sort(CssRule.Compare);
                foreach (var rule in matches) MergeStyleProps(node.Style, rule.Style);
            }
        }

        private static void ParseStyleSheet(string css, StyleSheet sheet)
        {
            if (string.IsNullOrEmpty(css)) return;
            string cleanCss = RxCssComments.Replace(css.Replace("<!--", " ").Replace("-->", " "), " ");
            // Only ordinary top-level rules are supported. Never promote rules out of a
            // conditional block or split a functional selector into independent selectors.
            int start = 0, open = -1, depth = 0, group = 0;
            char quote = '\0';
            bool nested = false;
            var selectors = new List<string>();
            for (int i = 0; i < cleanCss.Length; i++)
            {
                char c = cleanCss[i];
                if (c == '\\') { i++; continue; }
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c == '"' || c == '\'') { quote = c; continue; }
                if (c == '(' || c == '[') { group++; continue; }
                if (c == ')' || c == ']') { if (group > 0) group--; continue; }
                if (group > 0) continue;
                if (c == '{')
                {
                    if (depth++ == 0) { open = i; nested = false; }
                    else nested = true;
                }
                else if (c == '}' && depth > 0 && --depth == 0)
                {
                    if (!nested)
                    {
                        selectors.Add(cleanCss.Substring(start, open - start).Trim());
                        if (!selectors[0].StartsWith("@", StringComparison.Ordinal))
                        {
                            StyleProps props = ParseDeclarationBlock(cleanCss.Substring(open + 1, i - open - 1));
                            foreach (string selector in selectors) sheet.Add(selector, props);
                        }
                    }
                    selectors.Clear();
                    start = i + 1;
                }
                else if (depth == 0 && (c == ',' || c == ';'))
                {
                    if (c == ',') selectors.Add(cleanCss.Substring(start, i - start).Trim());
                    else selectors.Clear();
                    start = i + 1;
                }
            }
        }

        private static StyleProps ParseDeclarationBlock(string decls)
        {
            StyleProps sp = new StyleProps();
            if (string.IsNullOrEmpty(decls)) return sp;
            foreach (string item in decls.Split(';'))
            {
                int colon = item.IndexOf(':');
                if (colon <= 0) continue;
                string key = item.Substring(0, colon).Trim().ToLowerInvariant();
                string val = item.Substring(colon + 1).Replace("!important", "").Trim();
                if (val.Length == 0) continue;

                BorderEdge edge; Color? c; int w; float sz; BorderStyleKind bsk;
                switch (key)
                {
                    case "width": sp.WidthHint = ParseDimension(val, false); break;
                    case "height": sp.HeightHint = ParseDimension(val, false); break;
                    case "table-layout": sp.FixedLayout = string.Equals(val, "fixed", StringComparison.OrdinalIgnoreCase); break;
                    case "display":
                        if (string.Equals(val, "none", StringComparison.OrdinalIgnoreCase)) sp.Hidden = true;
                        string display = val.ToLowerInvariant();
                        sp.AtomicInline = display == "inline-block" || display == "inline-flex" ||
                            display == "inline-grid" || display == "inline-table";
                        break;
                    case "visibility":
                        if (string.Equals(val, "hidden", StringComparison.OrdinalIgnoreCase)) sp.Hidden = true;
                        break;
                    case "background-color": case "background":
                        c = ParseColor(val);
                        if (c.HasValue) sp.BgColor = c;
                        else if (string.Equals(val, "transparent", StringComparison.OrdinalIgnoreCase)) sp.BgColor = Color.Transparent;
                        break;
                    case "color":
                        c = ParseColor(val);
                        if (c.HasValue) sp.FgColor = c;
                        break;
                    case "font-weight":
                        if (string.Equals(val, "bold", StringComparison.OrdinalIgnoreCase) || string.Equals(val, "bolder", StringComparison.OrdinalIgnoreCase) || (int.TryParse(val, out w) && w >= 600)) sp.Bold = true;
                        else if (string.Equals(val, "normal", StringComparison.OrdinalIgnoreCase) || (int.TryParse(val, out w) && w > 0 && w < 600)) sp.Bold = false;
                        break;
                    case "font-style":
                        if (val.IndexOf("italic", StringComparison.OrdinalIgnoreCase) >= 0 || val.IndexOf("oblique", StringComparison.OrdinalIgnoreCase) >= 0) sp.Italic = true;
                        else if (string.Equals(val, "normal", StringComparison.OrdinalIgnoreCase)) sp.Italic = false;
                        break;
                    case "white-space": sp.NoWrap = val.Equals("nowrap", StringComparison.OrdinalIgnoreCase); break;
                    case "text-decoration-color": sp.HasDecorationColor = true; sp.DecorationColor = ParseColor(val); break;
                    case "text-decoration":
                    case "text-decoration-line":
                    {
                        // Shorthand without a color resets a previous color to currentColor. Longhand keeps it.
                        if (key == "text-decoration") { sp.HasDecorationColor = true; sp.DecorationColor = ParseColor(val); }
                        bool hasNone = false, hasLineThrough = false, hasUnderline = false, hasOverline = false;
                        foreach (string tk in val.ToLowerInvariant().Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (tk == "none") hasNone = true;
                            else if (tk == "line-through") hasLineThrough = true;
                            else if (tk == "underline") hasUnderline = true;
                            else if (tk == "overline") hasOverline = true;
                        }
                        if (hasNone) { sp.TextDecorationNone = true; sp.Strikeout = false; sp.Underline = false; }
                        else if (hasLineThrough || hasUnderline || hasOverline) { sp.TextDecorationNone = false; sp.Strikeout = hasLineThrough; sp.Underline = hasUnderline; }
                        break;
                    }
                    case "text-align": { StringAlignment? al = ParseAlign(val); if (al.HasValue) sp.HAlign = al; } break;
                    case "vertical-align": { StringAlignment? va = ParseVAlign(val); if (va.HasValue) sp.VAlign = va; } break;
                    case "font-size": sz = ParseFontSizePx(val); if (sz > 0f) sp.FontSizePx = sz; break;

                    case "border":
                        if (TryParseBorderEdge(val, out edge))
                        {
                            BorderPatch bp = BorderPatch.FromEdge(edge);
                            sp.BorderTop.MergeFrom(bp); sp.BorderRight.MergeFrom(bp); sp.BorderBottom.MergeFrom(bp); sp.BorderLeft.MergeFrom(bp);
                        }
                        break;
                    case "border-top": if (TryParseBorderEdge(val, out edge)) sp.BorderTop.MergeFrom(BorderPatch.FromEdge(edge)); break;
                    case "border-right": if (TryParseBorderEdge(val, out edge)) sp.BorderRight.MergeFrom(BorderPatch.FromEdge(edge)); break;
                    case "border-bottom": if (TryParseBorderEdge(val, out edge)) sp.BorderBottom.MergeFrom(BorderPatch.FromEdge(edge)); break;
                    case "border-left": if (TryParseBorderEdge(val, out edge)) sp.BorderLeft.MergeFrom(BorderPatch.FromEdge(edge)); break;

                    case "border-style":
                        if (TryParseBorderStyleToken(val, out bsk))
                        {
                            var bp = new BorderPatch { HasStyle = true, Style = bsk };
                            sp.BorderTop.MergeFrom(bp); sp.BorderRight.MergeFrom(bp); sp.BorderBottom.MergeFrom(bp); sp.BorderLeft.MergeFrom(bp);
                        }
                        break;
                    case "border-top-style": if (TryParseBorderStyleToken(val, out bsk)) sp.BorderTop.MergeFrom(new BorderPatch { HasStyle = true, Style = bsk }); break;
                    case "border-right-style": if (TryParseBorderStyleToken(val, out bsk)) sp.BorderRight.MergeFrom(new BorderPatch { HasStyle = true, Style = bsk }); break;
                    case "border-bottom-style": if (TryParseBorderStyleToken(val, out bsk)) sp.BorderBottom.MergeFrom(new BorderPatch { HasStyle = true, Style = bsk }); break;
                    case "border-left-style": if (TryParseBorderStyleToken(val, out bsk)) sp.BorderLeft.MergeFrom(new BorderPatch { HasStyle = true, Style = bsk }); break;

                    case "border-width":
                        if (TryParseBorderWidthToken(val, out w))
                        {
                            var bp = new BorderPatch { HasWidth = true, WidthPx = w };
                            sp.BorderTop.MergeFrom(bp); sp.BorderRight.MergeFrom(bp); sp.BorderBottom.MergeFrom(bp); sp.BorderLeft.MergeFrom(bp);
                        }
                        break;
                    case "border-top-width": if (TryParseBorderWidthToken(val, out w)) sp.BorderTop.MergeFrom(new BorderPatch { HasWidth = true, WidthPx = w }); break;
                    case "border-right-width": if (TryParseBorderWidthToken(val, out w)) sp.BorderRight.MergeFrom(new BorderPatch { HasWidth = true, WidthPx = w }); break;
                    case "border-bottom-width": if (TryParseBorderWidthToken(val, out w)) sp.BorderBottom.MergeFrom(new BorderPatch { HasWidth = true, WidthPx = w }); break;
                    case "border-left-width": if (TryParseBorderWidthToken(val, out w)) sp.BorderLeft.MergeFrom(new BorderPatch { HasWidth = true, WidthPx = w }); break;

                    case "border-color":
                        c = ParseColor(val);
                        if (c.HasValue)
                        {
                            var bp = new BorderPatch { HasColor = true, Color = c.Value };
                            sp.BorderTop.MergeFrom(bp); sp.BorderRight.MergeFrom(bp); sp.BorderBottom.MergeFrom(bp); sp.BorderLeft.MergeFrom(bp);
                        }
                        break;
                    case "border-top-color": c = ParseColor(val); if (c.HasValue) sp.BorderTop.MergeFrom(new BorderPatch { HasColor = true, Color = c.Value }); break;
                    case "border-right-color": c = ParseColor(val); if (c.HasValue) sp.BorderRight.MergeFrom(new BorderPatch { HasColor = true, Color = c.Value }); break;
                    case "border-bottom-color": c = ParseColor(val); if (c.HasValue) sp.BorderBottom.MergeFrom(new BorderPatch { HasColor = true, Color = c.Value }); break;
                    case "border-left-color": c = ParseColor(val); if (c.HasValue) sp.BorderLeft.MergeFrom(new BorderPatch { HasColor = true, Color = c.Value }); break;

                    case "mso-border-alt":
                        if (TryParseBorderEdge(val, out edge)) { sp.MsoBorderTop = sp.MsoBorderRight = sp.MsoBorderBottom = sp.MsoBorderLeft = edge; if (edge.Visible) sp.MsoInsideBorder = edge; }
                        break;
                    case "mso-border-top-alt": if (TryParseBorderEdge(val, out edge)) sp.MsoBorderTop = edge; break;
                    case "mso-border-right-alt": if (TryParseBorderEdge(val, out edge)) sp.MsoBorderRight = edge; break;
                    case "mso-border-bottom-alt": if (TryParseBorderEdge(val, out edge)) sp.MsoBorderBottom = edge; break;
                    case "mso-border-left-alt": if (TryParseBorderEdge(val, out edge)) sp.MsoBorderLeft = edge; break;
                    case "mso-border-insideh": case "mso-border-insidev": if (TryParseBorderEdge(val, out edge) && edge.Visible) sp.MsoInsideBorder = edge; break;
                }
            }
            return sp;
        }

        private static bool TryParseBorderStyleToken(string raw, out BorderStyleKind kind)
        {
            kind = BorderStyleKind.None;
            if (string.IsNullOrEmpty(raw)) return false;
            string low = raw.Trim().ToLowerInvariant();
            string[] tks = low.Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (tks.Length == 0) return false;
            string tk = tks[0];
            if (tk == "none" || tk == "hidden") { kind = BorderStyleKind.None; return true; }
            if (tk == "dashed") { kind = BorderStyleKind.Dashed; return true; }
            if (tk == "dotted") { kind = BorderStyleKind.Dotted; return true; }
            if (tk == "double") { kind = BorderStyleKind.Double; return true; }
            if (tk == "solid" || tk == "groove" || tk == "ridge" || tk == "inset" || tk == "outset") { kind = BorderStyleKind.Solid; return true; }
            return false;
        }

        // Keep distinct 2px and 3px rules until drawing at the requested scale.
        private static int BorderPixels(double px)
        {
            if (!(px > 0.01)) return 0;
            return px < 1.9 ? 1 : (int)Math.Round(Math.Min(px, 6.0));
        }

        private static bool TryParseBorderWidthToken(string raw, out int widthPx)
        {
            widthPx = 1;
            if (string.IsNullOrEmpty(raw)) return false;
            string[] tks = raw.Trim().ToLowerInvariant().Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (tks.Length == 0) return false;
            string tk = tks[0];
            if (tk == "0" || tk == "0px" || tk == "0pt") { widthPx = 0; return true; }
            if (tk == "thin") { widthPx = 1; return true; }
            if (tk == "medium" || tk == "thick") { widthPx = tk == "thick" ? 3 : 2; return true; }
            double num;
            if (tk.EndsWith("pt") && double.TryParse(tk.Substring(0, tk.Length - 2), NumberStyles.Any, CultureInfo.InvariantCulture, out num))
            { widthPx = BorderPixels(num / 0.75); return true; }
            if (tk.EndsWith("px") && double.TryParse(tk.Substring(0, tk.Length - 2), NumberStyles.Any, CultureInfo.InvariantCulture, out num))
            { widthPx = BorderPixels(num); return true; }
            return false;
        }

        private static bool TryParseBorderEdge(string rawVal, out BorderEdge edge)
        {
            edge = default(BorderEdge);
            if (string.IsNullOrEmpty(rawVal)) return false;
            string low = rawVal.Trim().ToLowerInvariant();
            if (low == "0" || low == "0px" || low == "0pt" || low.IndexOf("none", StringComparison.Ordinal) >= 0 || low.IndexOf("hidden", StringComparison.Ordinal) >= 0)
            { edge = BorderEdge.None(); return true; }

            double widthPt = 0.75; bool sawWidth = false, sawStyle = false;
            BorderStyleKind style = BorderStyleKind.Solid;
            foreach (string tk in low.Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (tk == "solid" || tk == "groove" || tk == "ridge" || tk == "inset" || tk == "outset") { sawStyle = true; style = BorderStyleKind.Solid; continue; }
                if (tk == "dashed") { sawStyle = true; style = BorderStyleKind.Dashed; continue; }
                if (tk == "dotted") { sawStyle = true; style = BorderStyleKind.Dotted; continue; }
                if (tk == "double") { sawStyle = true; style = BorderStyleKind.Double; continue; }
                if (tk == "0" || tk == "0px" || tk == "0pt") { edge = BorderEdge.None(); return true; }
                double num;
                if (tk.EndsWith("pt") && double.TryParse(tk.Substring(0, tk.Length - 2), NumberStyles.Any, CultureInfo.InvariantCulture, out num)) { sawWidth = true; widthPt = num; }
                else if (tk.EndsWith("px") && double.TryParse(tk.Substring(0, tk.Length - 2), NumberStyles.Any, CultureInfo.InvariantCulture, out num)) { sawWidth = true; widthPt = num * 0.75; }
                else if (tk == "thin") { sawWidth = true; widthPt = 0.75; }
                else if (tk == "medium" || tk == "thick") { sawWidth = true; widthPt = tk == "thick" ? 2.0 : 1.5; }
            }
            if (sawWidth && widthPt <= 0.01) { edge = BorderEdge.None(); return true; }
            Color? c = ParseColor(rawVal);
            if (!sawStyle && !sawWidth && !c.HasValue) return false;
            edge = BorderEdge.Solid(c ?? WindowTextBorderColor, BorderPixels(widthPt / 0.75), style);
            return true;
        }

        // Only absolute CSS lengths and unitless HTML width/height hints have a known pixel scale here.
        private static float ParseDimension(string value, bool html)
        {
            bool points = value.EndsWith("pt", StringComparison.OrdinalIgnoreCase);
            if (points || value.EndsWith("px", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(0, value.Length - 2);
            else if (!html) return 0f;
            float n;
            if (!float.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n) || !(n > 0f)) return 0f;
            return Math.Min(10001f, points ? n * 96f / 72f : n);
        }

        private static float ParseFontSizePx(string val)
        {
            string s = (val ?? "").Trim().ToLowerInvariant();
            double n;
            if (s.EndsWith("pt") && double.TryParse(s.Substring(0, s.Length - 2).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out n)) return (float)Math.Max(10.0, Math.Min(24.0, n * 1.333));
            if (s.EndsWith("px") && double.TryParse(s.Substring(0, s.Length - 2).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out n)) return (float)Math.Max(10.0, Math.Min(24.0, n));
            return 0f;
        }

        private static StringAlignment? ParseAlign(string val)
        {
            string v = (val ?? "").Trim();
            if (string.Equals(v, "center", StringComparison.OrdinalIgnoreCase)) return StringAlignment.Center;
            if (string.Equals(v, "right", StringComparison.OrdinalIgnoreCase) || string.Equals(v, "end", StringComparison.OrdinalIgnoreCase)) return StringAlignment.Far;
            if (string.Equals(v, "left", StringComparison.OrdinalIgnoreCase) || string.Equals(v, "start", StringComparison.OrdinalIgnoreCase)) return StringAlignment.Near;
            return null;
        }

        private static StringAlignment? ParseVAlign(string val)
        {
            string v = (val ?? "").Trim().ToLowerInvariant();
            if (v == "top" || v == "text-top" || v == "super") return StringAlignment.Near;
            if (v == "bottom" || v == "text-bottom" || v == "sub") return StringAlignment.Far;
            if (v == "middle" || v == "center" || v == "baseline") return StringAlignment.Center;
            return null;
        }

        private static Color? ParseColor(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            string s = raw.Trim();
            if (s.Equals("transparent", StringComparison.OrdinalIgnoreCase) || s.Equals("none", StringComparison.OrdinalIgnoreCase) || s.Equals("auto", StringComparison.OrdinalIgnoreCase)) return null;

            int hash = s.IndexOf('#');
            if (hash >= 0)
            {
                int end = hash + 1;
                while (end < s.Length && ((s[end] >= '0' && s[end] <= '9') || (s[end] >= 'a' && s[end] <= 'f') || (s[end] >= 'A' && s[end] <= 'F'))) end++;
                string hex = s.Substring(hash + 1, end - hash - 1);
                if (hex.Length == 3) return Color.FromArgb(255, Convert.ToInt32(new string(hex[0], 2), 16), Convert.ToInt32(new string(hex[1], 2), 16), Convert.ToInt32(new string(hex[2], 2), 16));
                if (hex.Length == 4)
                {
                    int a = Convert.ToInt32(new string(hex[3], 2), 16);
                    if (a < 3) return null;
                    return Color.FromArgb(a, Convert.ToInt32(new string(hex[0], 2), 16), Convert.ToInt32(new string(hex[1], 2), 16), Convert.ToInt32(new string(hex[2], 2), 16));
                }
                if (hex.Length == 6) return Color.FromArgb(255, Convert.ToInt32(hex.Substring(0, 2), 16), Convert.ToInt32(hex.Substring(2, 2), 16), Convert.ToInt32(hex.Substring(4, 2), 16));
                if (hex.Length == 8)
                {
                    int a = Convert.ToInt32(hex.Substring(6, 2), 16);
                    if (a < 3) return null;
                    return Color.FromArgb(a, Convert.ToInt32(hex.Substring(0, 2), 16), Convert.ToInt32(hex.Substring(2, 2), 16), Convert.ToInt32(hex.Substring(4, 2), 16));
                }
            }
            int rgb = s.IndexOf("rgb", StringComparison.OrdinalIgnoreCase);
            if (rgb >= 0)
            {
                int lp = s.IndexOf('(', rgb), rp = lp > 0 ? s.IndexOf(')', lp + 1) : -1;
                if (lp > 0 && rp > lp)
                {
                    string inner = s.Substring(lp + 1, rp - lp - 1);
                    string[] nums = inner.Split(new char[] { ',', '/', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    int r, g, b;
                    if (nums.Length >= 3 && TryParseRgbChannel(nums[0], out r) && TryParseRgbChannel(nums[1], out g) && TryParseRgbChannel(nums[2], out b))
                    {
                        int alphaByte = 255;
                        if (nums.Length >= 4)
                        {
                            double aVal;
                            string aStr = nums[3].Trim();
                            if (aStr.EndsWith("%") && double.TryParse(aStr.Substring(0, aStr.Length - 1), NumberStyles.Any, CultureInfo.InvariantCulture, out aVal))
                                aVal /= 100.0;
                            else if (!double.TryParse(aStr, NumberStyles.Any, CultureInfo.InvariantCulture, out aVal))
                                aVal = 1.0;
                            if (aVal < 0.01) return null;
                            alphaByte = Math.Max(0, Math.Min(255, (int)Math.Round(aVal * 255.0)));
                        }
                        return Color.FromArgb(alphaByte, Math.Max(0, Math.Min(255, r)), Math.Max(0, Math.Min(255, g)), Math.Max(0, Math.Min(255, b)));
                    }
                }
            }
            foreach (string tk in s.Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            { Color named; if (NamedColors.TryGetValue(tk, out named)) return named; }
            return null;
        }

        private static bool TryParseRgbChannel(string token, out int val)
        {
            val = 0;
            string t = (token ?? "").Trim();
            double d;
            if (t.EndsWith("%") && double.TryParse(t.Substring(0, t.Length - 1), NumberStyles.Any, CultureInfo.InvariantCulture, out d))
            { val = (int)Math.Round(d * 2.55); return true; }
            if (double.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out d))
            { val = (int)Math.Round(d); return true; }
            return false;
        }

        private static string DecodeEntities(string s)
        {
            return DecodeEntitiesPreserveNbsp(s).Replace('\u00A0', ' ');
        }

        private static string DecodeEntitiesPreserveNbsp(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("&nbsp;", "\u00A0").Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&#39;", "'").Replace("&apos;", "'");
            if (s.IndexOf("&#", StringComparison.Ordinal) >= 0)
            {
                s = Regex.Replace(s, @"&#(\d+);", delegate(Match m) { int code; return (int.TryParse(m.Groups[1].Value, out code) && code > 0 && code < 0x10000) ? ((char)code).ToString() : m.Value; });
                s = Regex.Replace(s, @"&#x([0-9a-fA-F]+);", delegate(Match m) { int code; return (int.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code) && code > 0 && code < 0x10000) ? ((char)code).ToString() : m.Value; });
            }
            return s;
        }
    }
}
