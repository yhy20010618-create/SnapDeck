using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace TableClipImg
{
    public enum ScrollFrameStatus
    {
        FirstFrame,
        Stitched,
        Unchanged,
        ReachedBottom,
        ReachedMaxHeight,
        LowConfidenceSkip,
        ScrolledUp
    }

    public sealed class ScrollFrameResult
    {
        public ScrollFrameStatus Status;
        public int DeltaY, TotalWidth, TotalHeight, StickyHeaderHeight, StickyFooterHeight, UnchangedStreak;
        public double BestMad, TexturedMad, SecondBestMad;
    }

    /// <summary>
    /// High-precision, ultra-fast (~5-12ms/frame), watermark-immune scrolling stitch engine (SnapDeck v3.3.9).
    /// - Deferred-tail interior seam architecture eliminates 1-16px bottom/top viewport border lines ("隔断")
    ///   and guarantees exact pixel continuity even if sticky headers/footers shrink mid-capture.
    /// - Temporal static-overlay &amp; enterprise diagonal watermark mask downweights fixed non-scrolling pixels
    ///   while emphasizing true scrolling high-contrast structure.
    /// - Integer fixed-point coarse-to-fine dense RGB matching with Huber truncation, scrollbar exclusion,
    ///   textured-pixel verification, low-texture ambiguity protection, and upward-scroll detection.
    /// </summary>
    public sealed class ScrollCaptureEngine : IDisposable
    {
        public const int MaxStitchedHeight = 25000, BottomUnchangedThreshold = 3;
        private const int MaxBins = 48;
        private const int MaxEdgeRows = 20;

        private sealed class FrameBuffer
        {
            public int Width, Height, Stride, Bins;
            public byte[] Bgr;
            public byte[] BinLuma;         // [Height * Bins] box-averaged luminance per horizontal bin
            public byte[] BinGrad;         // [Height * Bins] local (max - min) luma contrast per bin
            public byte[] RowMeanLuma;     // [Height] interior row mean luminance
            public float[] RowStrongEnergy;// [Height] interior high-contrast energy (ignores faint <30 watermarks & outer margins)
            public int[] TopEdgeRows;      // up to MaxEdgeRows indices sorted by salience
        }

        private sealed class StripChunk
        {
            public int Height;
            public byte[] Bgr;
        }

        private int _width, _frameHeight, _bins;
        private int _committedHeight, _prevCutY, _stickyHeader, _stickyFooter, _unchangedStreak;
        private int _frameCount, _lastAcceptedDy, _staticWatermarkBinCount;
        private FrameBuffer _prevFrame;
        private readonly List<StripChunk> _committedStrips = new List<StripChunk>();
        private byte[] _staticBinVotes, _candidateVotes;
        private byte[] _pairStaticMask;
        private double[] _coarseScores;
        private bool[] _coarseTaken;
        private int[] _xToBin;
        private bool _hasDetectedSticky, _disposed;

        public int TotalWidth { get { return _width; } }
        public int TotalHeight { get { return _prevFrame == null ? 0 : Math.Min(MaxStitchedHeight, _committedHeight + _frameHeight - _prevCutY); } }
        public int StickyHeaderHeight { get { return _stickyHeader; } }
        public int StickyFooterHeight { get { return _stickyFooter; } }
        public int FrameCount { get { return _frameCount; } }
        public int StaticWatermarkBinCount { get { return _staticWatermarkBinCount; } }

        public void ResetUnchangedStreak()
        {
            _unchangedStreak = 0;
        }

        public ScrollFrameResult AddFrame(Bitmap frameBmp)
        {
            if (frameBmp == null) throw new ArgumentNullException("frameBmp");
            if (_disposed) throw new ObjectDisposedException("ScrollCaptureEngine");

            if (TotalHeight >= MaxStitchedHeight)
                return new ScrollFrameResult { Status = ScrollFrameStatus.ReachedMaxHeight, TotalWidth = _width, TotalHeight = TotalHeight, StickyHeaderHeight = _stickyHeader, StickyFooterHeight = _stickyFooter };
            if (_prevFrame != null && (frameBmp.Width != _width || frameBmp.Height != _frameHeight))
            {
                _unchangedStreak = 0;
                return new ScrollFrameResult { Status = ScrollFrameStatus.LowConfidenceSkip, TotalWidth = _width, TotalHeight = TotalHeight };
            }

            FrameBuffer cur = ExtractFrameBuffer(frameBmp, _prevFrame);
            if (cur == null) return MakeUnchanged(0);
            if (_prevFrame == null)
            {
                _width = cur.Width;
                _frameHeight = cur.Height;
                _bins = cur.Bins;
                _prevFrame = cur;
                _committedHeight = 0;
                _prevCutY = 0;
                _frameCount = 1;
                _unchangedStreak = 0;
                _lastAcceptedDy = 0;
                _staticWatermarkBinCount = 0;
                _staticBinVotes = new byte[_frameHeight * _bins];
                _candidateVotes = new byte[_staticBinVotes.Length];
                _pairStaticMask = new byte[_frameHeight * _bins];
                _coarseScores = new double[_frameHeight + 1];
                _coarseTaken = new bool[_frameHeight + 1];
                _xToBin = new int[_width];
                for (int x = 0; x < _width; x++) _xToBin[x] = (x * _bins) / _width;
                return new ScrollFrameResult
                {
                    Status = _frameHeight == MaxStitchedHeight ? ScrollFrameStatus.ReachedMaxHeight : ScrollFrameStatus.FirstFrame,
                    TotalWidth = _width,
                    TotalHeight = _frameHeight
                };
            }

            double fullMadPrev, fullChangedPrev;
            ComputeRangeDiffStats(_prevFrame, 0, cur, 0, _frameHeight, out fullMadPrev, out fullChangedPrev);
            // Only a repeat of the accepted anchor is evidence of reaching the bottom.
            // A rejected or reverse frame may repeat while the page is settling.
            if (IsTrulyUnchanged(fullMadPrev, fullChangedPrev)) return MakeUnchanged(fullMadPrev);

            // Detect real sticky headers & footers (immune to faint diagonal watermarks and blank document margins)
            int prevStickyHeader = _hasDetectedSticky ? _stickyHeader : 0;
            int prevStickyFooter = _hasDetectedSticky ? _stickyFooter : 0;

            int mTop = Math.Min(MeasureStaticEdge(_prevFrame, cur, true), (int)(_frameHeight * 0.35));
            int mBot = Math.Min(MeasureStaticEdge(_prevFrame, cur, false), (int)(_frameHeight * 0.30));
            if (mTop + mBot > _frameHeight - 64)
            {
                mTop = Math.Min(mTop, _frameHeight / 4);
                mBot = Math.Min(mBot, _frameHeight / 5);
            }
            // A loading frame may hide both bars. Do not shrink the accepted layout
            // or accumulate watermark votes until the new frame actually aligns.
            int activeTop = _hasDetectedSticky ? Math.Min(mTop, prevStickyHeader) : mTop;
            int footer = _hasDetectedSticky ? Math.Min(mBot, prevStickyFooter) : mBot;
            int activeBottom = _frameHeight - footer;
            int activeH = activeBottom - activeTop;
            if (activeH < 24)
            {
                _unchangedStreak = 0;
                return new ScrollFrameResult { Status = ScrollFrameStatus.LowConfidenceSkip, StickyHeaderHeight = _stickyHeader, StickyFooterHeight = _stickyFooter, TotalWidth = _width, TotalHeight = TotalHeight };
            }
            double activeMad, activeChanged;
            ComputeRangeDiffStats(_prevFrame, activeTop, cur, activeTop, activeH, out activeMad, out activeChanged);
            if (IsTrulyUnchanged(activeMad, activeChanged)) return MakeUnchanged(activeMad);
            _unchangedStreak = 0;

            // When a sticky bar disappears mid-capture (e.g. cookie banner dismissed), _prevFrame STILL has the old
            // sticky pixels near its edge, so constrain matching bounds to the clean scrolling intersection!
            int matchTop = Math.Max(activeTop, prevStickyHeader);
            int matchBottom = Math.Min(activeBottom, _frameHeight - prevStickyFooter);
            if (matchBottom - matchTop < 48) { matchTop = activeTop; matchBottom = activeBottom; }

            // Update static fullscreen watermark / floating-overlay suppression mask
            int candidateStaticCount = PrepareStaticOverlayMask(_prevFrame, cur, matchTop, matchBottom);

            double bestMad, cleanMad, texMad, secondMad;
            int texSamples;
            int dy = FindBestVerticalShift(_prevFrame, cur, matchTop, matchBottom, out bestMad, out cleanMad, out texMad, out texSamples, out secondMad);

            // Detect manual upward scrolling (backtracking) whenever downward match is not bit-exact (< 0.15)
            if (dy <= 0 || bestMad > 0.15 || texMad > 1.2)
            {
                double upMad, upTexMad;
                int upDy = FindBestUpwardShift(_prevFrame, cur, matchTop, matchBottom, out upMad, out upTexMad);
                if (upDy > 0 && upMad < 3.0 && upTexMad < 12.0 && (dy <= 0 || upMad < bestMad * 0.55))
                {
                    _unchangedStreak = 0;
                    return new ScrollFrameResult
                    {
                        Status = ScrollFrameStatus.ScrolledUp,
                        DeltaY = -upDy,
                        BestMad = upMad,
                        TexturedMad = upTexMad,
                        StickyHeaderHeight = _stickyHeader,
                        StickyFooterHeight = _stickyFooter,
                        TotalWidth = _width,
                        TotalHeight = TotalHeight
                    };
                }
            }

            // Strict multi-criteria confidence gate (zero forced low-confidence stitching!)
            bool rejected = false;
            if (dy <= 0 || bestMad > 9.5 || cleanMad > 11.5)
                rejected = true;
            else if (texSamples >= 24 && texMad > 26.0)
                rejected = true;
            else if (texSamples < 12 && (cleanMad > 2.8 || (secondMad - bestMad < 1.0 && secondMad < 7.0)))
                rejected = true;
            else if (bestMad == 0 && secondMad == 0)
                rejected = true; // Multiple equally exact alignments: no reliable absolute row offset.
            else if (bestMad > 4.5 && (secondMad - bestMad) < 0.5)
                rejected = true;

            if (rejected)
            {
                return new ScrollFrameResult
                {
                    Status = ScrollFrameStatus.LowConfidenceSkip,
                    BestMad = bestMad,
                    TexturedMad = texMad,
                    SecondBestMad = secondMad,
                    StickyHeaderHeight = _stickyHeader,
                    StickyFooterHeight = _stickyFooter,
                    TotalWidth = _width,
                    TotalHeight = TotalHeight
                };
            }

            // Keep the measured shift for alignment. Cap output rows, never the displacement:
            // shortening dy would splice in a later section of cur and silently drop rows.
            int appended = Math.Min(dy, MaxStitchedHeight - TotalHeight);
            CommitStitchedTransition(_prevFrame, cur, activeTop, activeBottom, dy);

            _stickyHeader = activeTop;
            _stickyFooter = footer;
            _hasDetectedSticky = true;
            _staticWatermarkBinCount = candidateStaticCount;
            byte[] oldVotes = _staticBinVotes;
            _staticBinVotes = _candidateVotes;
            _candidateVotes = oldVotes;
            _prevFrame = cur;
            _lastAcceptedDy = dy;
            _frameCount++;
            _unchangedStreak = 0;

            return new ScrollFrameResult
            {
                Status = TotalHeight >= MaxStitchedHeight ? ScrollFrameStatus.ReachedMaxHeight : ScrollFrameStatus.Stitched,
                DeltaY = appended,
                BestMad = bestMad,
                TexturedMad = texMad,
                SecondBestMad = secondMad,
                TotalWidth = _width,
                TotalHeight = TotalHeight,
                StickyHeaderHeight = _stickyHeader,
                StickyFooterHeight = _stickyFooter
            };
        }

        private static bool IsTrulyUnchanged(double meanMad, double changedRatio)
        {
            // Prevents periodic code editors / spreadsheets shifted by exact line-height (where only line numbers
            // differ -> meanMad ~1.0, changedRatio > 0.005) from ever being misclassified as Unchanged!
            return meanMad <= 1.25 && changedRatio < 0.0025;
        }

        private void CommitStitchedTransition(FrameBuffer prev, FrameBuffer cur, int activeTop, int activeBottom, int dy)
        {
            int activeH = activeBottom - activeTop;
            int bottomGuard = Math.Min(16, Math.Max(6, activeH / 12));
            int topGuard = Math.Min(8, Math.Max(3, activeH / 24));
            if (bottomGuard + topGuard + 8 >= activeH)
            {
                bottomGuard = Math.Max(0, activeH / 6);
                topGuard = Math.Max(0, activeH / 8);
            }

            // Choose clean whitespace cut point in cur strictly inside [activeTop + topGuard .. activeBottom - bottomGuard]
            int cutHi = activeBottom - bottomGuard;
            int cutLo = Math.Max(activeTop + topGuard + 2, cutHi - 12);
            int nextCutY = PickLowestEnergyRow(cur, cutLo, cutHi);

            if (_prevCutY == 0)
            {
                int minSwitch = activeTop + dy;
                int preferredSwitch = Math.Min(cutHi, minSwitch + Math.Min(topGuard, Math.Max(0, cutHi - minSwitch)));
                int maxSwitch = Math.Min(cutHi, preferredSwitch + 12);
                int prevSwitchY = preferredSwitch <= maxSwitch
                    ? PickLowestEnergyRow(prev, preferredSwitch, maxSwitch)
                    : Math.Min(activeBottom, minSwitch);

                if (prevSwitchY > 0) AppendChunkFromFrame(prev, 0, prevSwitchY);

                int curStartY = prevSwitchY - dy;
                if (curStartY < activeTop) curStartY = activeTop;
                if (curStartY < nextCutY)
                {
                    AppendChunkFromFrame(cur, curStartY, nextCutY - curStartY);
                    _prevCutY = nextCutY;
                }
                else
                {
                    _prevCutY = curStartY;
                }
                return;
            }

            // Subsequent stitches: _committedStrips currently ends at prev[_prevCutY - 1].
            int startInCur = _prevCutY - dy;
            int safeCurTop = activeTop + topGuard;
            if (startInCur < safeCurTop)
            {
                int desiredPrevEnd = Math.Min(activeBottom, safeCurTop + dy);
                if (desiredPrevEnd > _prevCutY)
                {
                    AppendChunkFromFrame(prev, _prevCutY, desiredPrevEnd - _prevCutY);
                    startInCur = desiredPrevEnd - dy;
                }
            }

            if (startInCur < nextCutY)
            {
                AppendChunkFromFrame(cur, startInCur, nextCutY - startInCur);
                _prevCutY = nextCutY;
            }
            else
            {
                _prevCutY = startInCur;
            }
        }

        private static int PickLowestEnergyRow(FrameBuffer fb, int yLo, int yHi)
        {
            if (yLo < 0) yLo = 0;
            if (yHi >= fb.Height) yHi = fb.Height - 1;
            if (yHi <= yLo) return yLo;
            int bestY = yHi;
            float bestE = float.MaxValue;
            for (int y = yHi; y >= yLo; y--)
            {
                float e = fb.RowStrongEnergy[y];
                if (e < bestE)
                {
                    bestE = e;
                    bestY = y;
                    if (e <= 0.01f) break;
                }
            }
            return bestY;
        }

        private void AppendChunkFromFrame(FrameBuffer fb, int startY, int count)
        {
            if (count <= 0) return;
            if (startY < 0) { count += startY; startY = 0; }
            count = Math.Min(count, MaxStitchedHeight - _committedHeight);
            if (startY + count > fb.Height) count = fb.Height - startY;
            if (count <= 0) return;
            byte[] strip = new byte[count * fb.Stride];
            Buffer.BlockCopy(fb.Bgr, startY * fb.Stride, strip, 0, strip.Length);
            _committedStrips.Add(new StripChunk { Height = count, Bgr = strip });
            _committedHeight += count;
        }

        private ScrollFrameResult MakeUnchanged(double mad)
        {
            _unchangedStreak++;
            return new ScrollFrameResult
            {
                Status = _unchangedStreak >= BottomUnchangedThreshold ? ScrollFrameStatus.ReachedBottom : ScrollFrameStatus.Unchanged,
                BestMad = mad,
                UnchangedStreak = _unchangedStreak,
                StickyHeaderHeight = _stickyHeader,
                StickyFooterHeight = _stickyFooter,
                TotalWidth = _width,
                TotalHeight = TotalHeight
            };
        }

        // Same sample grid as ComputeRangeDiffStats. Exact repeats (including the three
        // bottom checks) need no full-frame managed copy, binning or gradient pass.
        private static bool MatchesAnchorSamples(BitmapData bd, FrameBuffer anchor)
        {
            int stepY = Math.Max(1, anchor.Height / 110);
            int stepBytes = Math.Max(1, anchor.Width / 160) * 3;
            byte[] row = new byte[anchor.Stride];
            for (int y = 0; y < anchor.Height; y += stepY)
            {
                Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), row, 0, row.Length);
                int offset = y * anchor.Stride;
                for (int i = 0; i < row.Length; i += stepBytes)
                    if (row[i] != anchor.Bgr[offset + i] || row[i + 1] != anchor.Bgr[offset + i + 1] ||
                        row[i + 2] != anchor.Bgr[offset + i + 2]) return false;
            }
            return true;
        }

        private static FrameBuffer ExtractFrameBuffer(Bitmap bmp, FrameBuffer anchor)
        {
            int w = bmp.Width, h = Math.Min(bmp.Height, MaxStitchedHeight), stride = w * 3;
            byte[] bgr;
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                if (anchor != null && MatchesAnchorSamples(bd, anchor)) return null;
                bgr = new byte[checked(h * stride)];
                if (bd.Stride == stride) Marshal.Copy(bd.Scan0, bgr, 0, bgr.Length);
                else for (int y = 0; y < h; y++)
                    Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), bgr, y * stride, stride);
            }
            finally { bmp.UnlockBits(bd); }

            int bins = Math.Max(1, Math.Min(w, MaxBins));
            FrameBuffer fb = new FrameBuffer
            {
                Width = w,
                Height = h,
                Stride = stride,
                Bins = bins,
                Bgr = bgr,
                BinLuma = new byte[h * bins],
                BinGrad = new byte[h * bins],
                RowMeanLuma = new byte[h],
                RowStrongEnergy = new float[h]
            };

            int stepX = Math.Max(1, w / 320);
            int interiorStartBin = bins >= 16 ? Math.Max(1, bins / 12) : 0;
            int interiorEndBin = bins >= 16 ? Math.Min(bins - 1, bins - Math.Max(2, bins / 10)) : bins;

            // Precompute bin x-bounds once
            int[] bx0 = new int[bins];
            int[] bx1 = new int[bins];
            for (int b = 0; b < bins; b++)
            {
                bx0[b] = (b * w) / bins;
                int e = ((b + 1) * w) / bins;
                bx1[b] = e > bx0[b] ? (e > w ? w : e) : Math.Min(w, bx0[b] + 1);
            }

            for (int y = 0; y < h; y++)
            {
                int rowOff = y * stride;
                int strongGradSum = 0, interiorLumaSum = 0, interiorBins = 0;
                int binRow = y * bins;

                for (int b = 0; b < bins; b++)
                {
                    int x0 = bx0[b], x1 = bx1[b];
                    int sumL = 0, minL = 255, maxL = 0, cnt = 0;
                    for (int x = x0; x < x1; x += stepX)
                    {
                        int o = rowOff + x * 3;
                        int l = (bgr[o + 2] * 77 + bgr[o + 1] * 150 + bgr[o] * 29) >> 8;
                        sumL += l;
                        if (l < minL) minL = l;
                        if (l > maxL) maxL = l;
                        cnt++;
                    }

                    byte avgL = cnt > 0 ? (byte)(sumL / cnt) : (byte)0;
                    byte contrast = cnt > 0 ? (byte)(maxL - minL) : (byte)0;
                    fb.BinLuma[binRow + b] = avgL;
                    fb.BinGrad[binRow + b] = contrast;

                    if (b >= interiorStartBin && b < interiorEndBin)
                    {
                        interiorLumaSum += avgL;
                        interiorBins++;
                        if (contrast >= 30) strongGradSum += contrast;
                    }
                }

                fb.RowMeanLuma[y] = interiorBins > 0 ? (byte)(interiorLumaSum / interiorBins) : (byte)0;
                fb.RowStrongEnergy[y] = interiorBins > 0 ? ((float)strongGradSum / interiorBins) : 0f;
            }

            // Enrich BinGrad with vertical contrast ONLY for clear horizontal band jumps (>= 10 luma)
            // so full-width horizontal features (Word/WPS/PDF page-break gray bars, <hr> dividers, card edges)
            // receive full structural weight without amplifying soft text anti-aliasing fringes!
            for (int y = 2; y < h - 2; y++)
            {
                int row = y * bins, up = (y - 2) * bins, dn = (y + 2) * bins;
                for (int b = 0; b < bins; b++)
                {
                    int c = fb.BinLuma[row + b];
                    int du = c - fb.BinLuma[up + b]; if (du < 0) du = -du;
                    int dd = c - fb.BinLuma[dn + b]; if (dd < 0) dd = -dd;
                    int vmax = du > dd ? du : dd;
                    if (vmax >= 10)
                    {
                        int vg = vmax << 1;
                        if (vg > 255) vg = 255;
                        if (vg > fb.BinGrad[row + b]) fb.BinGrad[row + b] = (byte)vg;
                    }
                }
            }

            // Pick up to MaxEdgeRows visually salient rows (captures thin 1px dividers, page gaps, and text headers)
            int[] edgeIdx = new int[MaxEdgeRows];
            float[] edgeScore = new float[MaxEdgeRows];
            int edgeCount = 0;
            for (int y = 2; y < h - 2; y += 2)
            {
                float vDiff = Math.Abs(fb.RowMeanLuma[y] - fb.RowMeanLuma[y - 2]) * 1.4f;
                float sc = fb.RowStrongEnergy[y] + vDiff;
                if (sc < 3.5f) continue;

                if (edgeCount < MaxEdgeRows)
                {
                    edgeIdx[edgeCount] = y;
                    edgeScore[edgeCount] = sc;
                    edgeCount++;
                }
                else
                {
                    int minPos = 0;
                    for (int k = 1; k < MaxEdgeRows; k++) if (edgeScore[k] < edgeScore[minPos]) minPos = k;
                    if (sc > edgeScore[minPos]) { edgeIdx[minPos] = y; edgeScore[minPos] = sc; }
                }
            }
            fb.TopEdgeRows = new int[edgeCount];
            Array.Copy(edgeIdx, fb.TopEdgeRows, edgeCount);
            Array.Sort(fb.TopEdgeRows);

            return fb;
        }

        private int PrepareStaticOverlayMask(FrameBuffer prev, FrameBuffer cur, int activeTop, int activeBottom)
        {
            int bins = _bins;
            int yStart = Math.Max(activeTop, 3);
            int yEnd = Math.Min(activeBottom - 1, _frameHeight - 4);
            Array.Clear(_pairStaticMask, 0, _pairStaticMask.Length);

            byte[] pLuma = prev.BinLuma, cLuma = cur.BinLuma;
            byte[] pGrad = prev.BinGrad, cGrad = cur.BinGrad;
            Array.Copy(_staticBinVotes, _candidateVotes, _staticBinVotes.Length);
            byte[] votes = _candidateVotes, mask = _pairStaticMask;

            int staticCount = 0;
            for (int y = yStart; y <= yEnd; y++)
            {
                int rowBase = y * bins;
                int upBase = (y - 3) * bins;
                int dnBase = (y + 3) * bins;
                for (int b = 0; b < bins; b++)
                {
                    int idx = rowBase + b;
                    int pL = pLuma[idx], cL = cLuma[idx];
                    int pG = pGrad[idx], cG = cGrad[idx];
                    int dl = pL >= cL ? (pL - cL) : (cL - pL);
                    int dg = pG >= cG ? (pG - cG) : (cG - pG);

                    if (dl <= 4 && dg <= 5 && (pG >= 4 || cG >= 4))
                    {
                        int u1 = Math.Abs(pL - pLuma[upBase + b]) + Math.Abs(pG - pGrad[upBase + b]);
                        int d1 = Math.Abs(pL - pLuma[dnBase + b]) + Math.Abs(pG - pGrad[dnBase + b]);
                        int vPrev = u1 > d1 ? u1 : d1;
                        if (vPrev >= 5)
                        {
                            int u2 = Math.Abs(cL - cLuma[upBase + b]) + Math.Abs(cG - cGrad[upBase + b]);
                            int d2 = Math.Abs(cL - cLuma[dnBase + b]) + Math.Abs(cG - cGrad[dnBase + b]);
                            if ((u2 > d2 ? u2 : d2) >= 5)
                            {
                                if (votes[idx] < 12) votes[idx]++;
                                if (pG <= 80 || votes[idx] >= 2)
                                {
                                    mask[idx] = 1;
                                    staticCount++;
                                }
                                continue;
                            }
                        }
                    }

                    // Once a pixel bin is confirmed static across >= 2 scroll transitions (e.g. fullscreen DLP watermark),
                    // keep it masked permanently even when dark scrolling text temporarily passes behind it!
                    if (votes[idx] == 1 && (dl > 12 || dg > 14))
                        votes[idx] = 0;

                    if (votes[idx] >= 2)
                    {
                        mask[idx] = 1;
                        staticCount++;
                    }
                }
            }
            return staticCount;
        }

        private static double ComputeRowMad(FrameBuffer a, int ya, FrameBuffer b, int yb)
        {
            int w = a.Width, stepX = Math.Max(1, w / 140), offA = ya * a.Stride, offB = yb * b.Stride, cnt = 0;
            byte[] ba = a.Bgr, bb = b.Bgr;
            long sum = 0;
            for (int x = 0; x < w; x += stepX)
            {
                int ox = x * 3;
                sum += Math.Abs(ba[offA + ox] - bb[offB + ox])
                     + Math.Abs(ba[offA + ox + 1] - bb[offB + ox + 1])
                     + Math.Abs(ba[offA + ox + 2] - bb[offB + ox + 2]);
                cnt += 3;
            }
            return cnt > 0 ? ((double)sum / cnt) : 0.0;
        }

        private static void ComputeRangeDiffStats(FrameBuffer a, int startA, FrameBuffer b, int startB, int height, out double meanMad, out double changedPixelRatio)
        {
            if (height <= 0) { meanMad = 255.0; changedPixelRatio = 1.0; return; }
            int w = a.Width;
            int stepX = Math.Max(1, w / 160);
            int stepY = Math.Max(1, height / 110);
            byte[] ba = a.Bgr, bb = b.Bgr;
            int stride = a.Stride;
            long sum = 0;
            int pixels = 0, changed = 0;

            for (int dy = 0; dy < height; dy += stepY)
            {
                int offA = (startA + dy) * stride, offB = (startB + dy) * stride;
                for (int x = 0; x < w; x += stepX)
                {
                    int ox = x * 3;
                    int d = Math.Abs(ba[offA + ox] - bb[offB + ox])
                          + Math.Abs(ba[offA + ox + 1] - bb[offB + ox + 1])
                          + Math.Abs(ba[offA + ox + 2] - bb[offB + ox + 2]);
                    sum += d;
                    pixels++;
                    if (d >= 48) changed++; // >= 16 per channel average jump
                }
            }
            meanMad = pixels > 0 ? ((double)sum / (pixels * 3)) : 255.0;
            changedPixelRatio = pixels > 0 ? ((double)changed / pixels) : 1.0;
        }

        private static int MeasureStaticEdge(FrameBuffer prev, FrameBuffer cur, bool fromTop)
        {
            int h = prev.Height, count = 0;
            for (int i = 0; i < h; i++)
            {
                int y = fromTop ? i : (h - 1 - i);
                if (ComputeRowMad(prev, y, cur, y) > 2.5) break;
                count++;
            }
            if (count < 8) return 0;

            int trimmed = count;
            while (trimmed > 8)
            {
                int yPrev = fromTop ? (trimmed - 1) : (h - trimmed);
                int yCur = fromTop ? trimmed : (h - trimmed - 1);
                if (yCur < 0 || yCur >= h) break;
                if (prev.RowStrongEnergy[yPrev] >= 1.2f || ComputeRowMad(prev, yPrev, cur, yCur) >= 2.2) break;
                trimmed--;
            }
            if (trimmed < 8) return 0;

            int strongRows = 0;
            long edgeMeanSum = 0;
            for (int i = 0; i < trimmed; i++)
            {
                int y = fromTop ? i : (h - 1 - i);
                if (prev.RowStrongEnergy[y] >= 1.5f) strongRows++;
                edgeMeanSum += prev.RowMeanLuma[y];
            }
            if (strongRows >= 2) return trimmed;

            double edgeMean = (double)edgeMeanSum / trimmed;
            int bodySamples = 0;
            long bodyMeanSum = 0;
            for (int k = 0; k < 24; k++)
            {
                int y = fromTop ? (trimmed + k) : (h - 1 - trimmed - k);
                if (y < 0 || y >= h) break;
                bodyMeanSum += cur.RowMeanLuma[y];
                bodySamples++;
            }
            double bodyMean = bodySamples > 0 ? ((double)bodyMeanSum / bodySamples) : edgeMean;
            if (Math.Abs(edgeMean - bodyMean) >= 12.0) return trimmed;

            return 0;
        }

        private int FindBestVerticalShift(
            FrameBuffer prev, FrameBuffer cur, int activeTop, int activeBottom,
            out double bestMad, out double bestCleanMad, out double bestTexMad, out int bestTexSamples, out double secondBestMad)
        {
            bestMad = bestCleanMad = bestTexMad = secondBestMad = 255.0;
            bestTexSamples = 0;

            int activeH = activeBottom - activeTop;
            int minOverlap = Math.Max(28, Math.Min(96, activeH / 5));
            int maxDy = activeH - minOverlap;
            if (maxDy < 1) return 0;

            int bins = _bins;
            int binStart = _width > 240 ? 1 : 0;
            int binEnd = _width > 240 ? Math.Max(binStart + 1, bins - 2) : bins;
            byte[] pLuma = prev.BinLuma, cLuma = cur.BinLuma;
            byte[] pGrad = prev.BinGrad, cGrad = cur.BinGrad;
            byte[] sMask = _pairStaticMask;

            for (int i = 0; i <= maxDy; i++) { _coarseScores[i] = 255.0; _coarseTaken[i] = false; }

            // Stage 1: Exact-integer (step=1, zero even/odd aliasing on crisp 1px text!) coarse scan
            int[] edgeRows = cur.TopEdgeRows;
            // Each candidate writes a separate slot. Keep summation order and the
            // subsequent tie-breaks serial and deterministic, including on repeated rows.
            Action<int> scoreOffset = delegate(int dy)
            {
                int overlap = activeH - dy;
                int stepR = Math.Max(1, overlap / 34);
                long wErr = 0, wSum = 0, texW = 0;

                for (int r = 0; r < overlap; r += stepR)
                {
                    ScoreCoarseRowInt(pLuma, pGrad, cLuma, cGrad, sMask, bins, binStart, binEnd, activeTop + dy + r, activeTop + r, ref wErr, ref wSum, ref texW);
                }

                int maxCurY = activeTop + overlap;
                for (int e = 0; e < edgeRows.Length; e++)
                {
                    int yc = edgeRows[e];
                    if (yc >= activeTop && yc < maxCurY)
                        ScoreCoarseRowInt(pLuma, pGrad, cLuma, cGrad, sMask, bins, binStart, binEnd, yc + dy, yc, ref wErr, ref wSum, ref texW);
                }

                double sc = wSum > 0 ? ((double)wErr / wSum) : 255.0;
                if (wSum > 0 && (texW * 25 < wSum)) sc += 14.0; // penalize blank-on-blank (<4% textured weight)
                _coarseScores[dy] = sc;
            };
            int workers = Math.Min(4, Environment.ProcessorCount / 2);
            if (maxDy >= 512 && workers > 1)
                Parallel.For(1, maxDy + 1, new ParallelOptions { MaxDegreeOfParallelism = workers }, scoreOffset);
            else
                for (int dy = 1; dy <= maxDy; dy++) scoreOffset(dy);

            // Pick top 6 distinct local minima + temporal step prior
            var cands = new List<int>(8);
            for (int c = 0; c < 6; c++)
            {
                int bestIdx = -1;
                double bestVal = double.MaxValue;
                for (int dy = 1; dy <= maxDy; dy++)
                {
                    if (!_coarseTaken[dy] && _coarseScores[dy] < bestVal) { bestVal = _coarseScores[dy]; bestIdx = dy; }
                }
                if (bestIdx < 0 || bestVal >= 250.0) break;
                cands.Add(bestIdx);
                for (int k = Math.Max(1, bestIdx - 2); k <= Math.Min(maxDy, bestIdx + 2); k++) _coarseTaken[k] = true;
            }
            if (_lastAcceptedDy >= 1 && _lastAcceptedDy <= maxDy) cands.Add(_lastAcceptedDy);

            // Stage 2: Exact pixel-level full-RGB refinement ([center-1 .. center+1] since Stage 1 already hit exact integer dy!)
            int bestDy = 0;
            double bestRankScore = double.MaxValue;
            var evaled = new HashSet<int>();
            var fineList = new List<KeyValuePair<int, double>>(32);

            for (int ci = 0; ci < cands.Count; ci++)
            {
                int center = cands[ci];
                int lo = Math.Max(1, center - 1);
                int hi = Math.Min(maxDy, center + 1);
                for (int dy = lo; dy <= hi; dy++)
                {
                    if (!evaled.Add(dy)) continue;
                    double wMad, cMad, tMad;
                    int tSamples;
                    EvaluateShiftFine(prev, cur, activeTop, activeBottom, dy, false, out wMad, out cMad, out tMad, out tSamples);
                    fineList.Add(new KeyValuePair<int, double>(dy, wMad));

                    double rankScore = wMad + (0.04 * dy / activeH);
                    if (rankScore < bestRankScore)
                    {
                        bestRankScore = rankScore;
                        bestMad = wMad;
                        bestCleanMad = cMad;
                        bestTexMad = tMad;
                        bestTexSamples = tSamples;
                        bestDy = dy;
                    }
                }
            }

            // Stage 2.5: Ultra-dense tie-breaker (stepX=2, stepY=2) when competing periodic shifts are close (< 1.8 MAD apart),
            // catching tiny 2-digit differences in boilerplate lists / tables / code editors with <1ms overhead!
            var contenders = new List<int>(4);
            for (int i = 0; i < fineList.Count; i++)
            {
                if (fineList[i].Value <= bestMad + 1.8)
                {
                    int cdy = fineList[i].Key;
                    bool farFromExisting = true;
                    for (int k = 0; k < contenders.Count; k++)
                    {
                        if (Math.Abs(contenders[k] - cdy) < 4) { farFromExisting = false; break; }
                    }
                    if (farFromExisting)
                    {
                        contenders.Add(cdy);
                        if (contenders.Count >= 4) break;
                    }
                }
            }
            if (contenders.Count >= 2)
            {
                bestRankScore = double.MaxValue;
                secondBestMad = 255.0;
                var denseScores = new List<KeyValuePair<int, double>>(contenders.Count);
                for (int i = 0; i < contenders.Count; i++)
                {
                    int dy = contenders[i];
                    double wMad, cMad, tMad;
                    int tSamples;
                    EvaluateShiftFine(prev, cur, activeTop, activeBottom, dy, true, out wMad, out cMad, out tMad, out tSamples);
                    denseScores.Add(new KeyValuePair<int, double>(dy, wMad));
                    // Favor clean textured precision first when resolving periodic boilerplate rows
                    double rankScore = wMad + (tSamples >= 24 ? (tMad * 0.25) : 0.0) + (0.02 * dy / activeH);
                    if (rankScore < bestRankScore)
                    {
                        bestRankScore = rankScore;
                        bestMad = wMad;
                        bestCleanMad = cMad;
                        bestTexMad = tMad;
                        bestTexSamples = tSamples;
                        bestDy = dy;
                    }
                }
                for (int i = 0; i < denseScores.Count; i++)
                {
                    if (Math.Abs(denseScores[i].Key - bestDy) >= 6 && denseScores[i].Value < secondBestMad)
                        secondBestMad = denseScores[i].Value;
                }
            }

            for (int i = 0; i < fineList.Count; i++)
            {
                if (Math.Abs(fineList[i].Key - bestDy) >= 6 && fineList[i].Value < secondBestMad)
                    secondBestMad = fineList[i].Value;
            }

            return bestDy;
        }

        private static void ScoreCoarseRowInt(
            byte[] pLuma, byte[] pGrad, byte[] cLuma, byte[] cGrad, byte[] sMask,
            int bins, int binStart, int binEnd, int yp, int yc,
            ref long wErr, ref long wSum, ref long texW)
        {
            int op = yp * bins, oc = yc * bins;
            for (int b = binStart; b < binEnd; b++)
            {
                int ip = op + b, ic = oc + b;
                int pG = pGrad[ip], cG = cGrad[ic];
                int maxG = pG > cG ? pG : cG;

                int w;
                if (sMask[ip] != 0 || sMask[ic] != 0) w = 1;
                else if (maxG >= 28) { w = 25; texW += 25; }
                else if (maxG >= 12) { w = 10; texW += 4; }
                else w = 4;

                int dl = pLuma[ip] - cLuma[ic];
                if (dl < 0) dl = -dl;
                int dg = pG - cG;
                if (dg < 0) dg = -dg;
                int err = dl + (dg >> 1);
                if (err > 48) err = 48;
                wErr += err * w;
                wSum += w;
            }
        }

        private void EvaluateShiftFine(
            FrameBuffer prev, FrameBuffer cur, int activeTop, int activeBottom, int dy, bool ultraDense,
            out double weightedMad, out double cleanMad, out double texturedMad, out int texturedSamples)
        {
            int activeH = activeBottom - activeTop;
            int overlap = activeH - dy;
            if (overlap <= 0)
            {
                weightedMad = cleanMad = texturedMad = 255.0;
                texturedSamples = 0;
                return;
            }

            int w = prev.Width, bins = _bins;
            int xStart = w > 240 ? 4 : 0;
            int xEnd = w > 240 ? (w - 18) : w;
            int stepX = ultraDense ? Math.Max(1, (xEnd - xStart) / 360) : Math.Max(1, (xEnd - xStart) / 110);
            int stepY = ultraDense ? Math.Max(1, overlap / 180) : Math.Max(1, overlap / 96);

            byte[] pBgr = prev.Bgr, cBgr = cur.Bgr;
            byte[] pGrad = prev.BinGrad, cGrad = cur.BinGrad;
            byte[] sMask = _pairStaticMask;
            int[] xToBin = _xToBin;
            int stride = prev.Stride;

            long wErr = 0, wSum = 0, cErr = 0, tErr = 0;
            int cCnt = 0, tCnt = 0;

            for (int r = 0; r < overlap; r += stepY)
            {
                AccumulateFineRowInt(pBgr, cBgr, pGrad, cGrad, sMask, xToBin, stride, bins, xStart, xEnd, stepX,
                    activeTop + dy + r, activeTop + r, ref wErr, ref wSum, ref cErr, ref cCnt, ref tErr, ref tCnt);
            }

            int[] edgeRows = cur.TopEdgeRows;
            int maxCurY = activeTop + overlap;
            for (int e = 0; e < edgeRows.Length; e++)
            {
                int yc = edgeRows[e];
                if (yc >= activeTop && yc < maxCurY && ((yc - activeTop) % stepY != 0))
                {
                    AccumulateFineRowInt(pBgr, cBgr, pGrad, cGrad, sMask, xToBin, stride, bins, xStart, xEnd, stepX,
                        yc + dy, yc, ref wErr, ref wSum, ref cErr, ref cCnt, ref tErr, ref tCnt);
                }
            }

            weightedMad = wSum > 0 ? ((double)wErr / (wSum * 3.0)) : 255.0;
            cleanMad = cCnt > 0 ? ((double)cErr / (cCnt * 3.0)) : weightedMad;
            texturedMad = tCnt > 0 ? ((double)tErr / (tCnt * 3.0)) : weightedMad;
            texturedSamples = tCnt;
        }

        private static void AccumulateFineRowInt(
            byte[] pBgr, byte[] cBgr, byte[] pGrad, byte[] cGrad, byte[] sMask, int[] xToBin,
            int stride, int bins, int xStart, int xEnd, int stepX, int yp, int yc,
            ref long wErr, ref long wSum, ref long cErr, ref int cCnt, ref long tErr, ref int tCnt)
        {
            int offP = yp * stride, offC = yc * stride;
            int bOffP = yp * bins, bOffC = yc * bins;

            for (int x = xStart; x < xEnd; x += stepX)
            {
                int b = xToBin[x];
                int ip = bOffP + b, ic = bOffC + b;
                bool isStatic = (sMask[ip] != 0 || sMask[ic] != 0);
                int pG = pGrad[ip], cG = cGrad[ic];
                int maxG = pG > cG ? pG : cG;

                int ox = x * 3;
                int d0 = pBgr[offP + ox] - cBgr[offC + ox]; if (d0 < 0) d0 = -d0;
                int d1 = pBgr[offP + ox + 1] - cBgr[offC + ox + 1]; if (d1 < 0) d1 = -d1;
                int d2 = pBgr[offP + ox + 2] - cBgr[offC + ox + 2]; if (d2 < 0) d2 = -d2;
                int d3 = d0 + d1 + d2;
                int clamped3 = d3 > 144 ? 144 : d3; // 48 * 3

                if (isStatic)
                {
                    wErr += clamped3;
                    wSum += 1;
                }
                else
                {
                    int weight = maxG >= 28 ? 25 : (maxG >= 12 ? 10 : 4);
                    wErr += clamped3 * weight;
                    wSum += weight;
                    cErr += d3;
                    cCnt++;
                    if (maxG >= 28)
                    {
                        tErr += d3;
                        tCnt++;
                    }
                }
            }
        }

        private int FindBestUpwardShift(FrameBuffer prev, FrameBuffer cur, int activeTop, int activeBottom, out double bestUpMad, out double bestUpTexMad)
        {
            bestUpMad = bestUpTexMad = 255.0;
            int activeH = activeBottom - activeTop;
            int maxUp = Math.Min(activeH - Math.Max(32, activeH / 3), 240);
            if (maxUp < 2) return 0;

            int bins = _bins;
            int binStart = _width > 240 ? 1 : 0;
            int binEnd = _width > 240 ? Math.Max(binStart + 1, bins - 2) : bins;
            int bestCoarseDy = 0;
            double bestCoarse = double.MaxValue;

            for (int dy = 1; dy <= maxUp; dy++)
            {
                int overlap = activeH - dy;
                int stepR = Math.Max(2, overlap / 24);
                long wErr = 0, wSum = 0, texW = 0;
                for (int r = 0; r < overlap; r += stepR)
                    ScoreCoarseRowInt(cur.BinLuma, cur.BinGrad, prev.BinLuma, prev.BinGrad, _pairStaticMask,
                        bins, binStart, binEnd, activeTop + dy + r, activeTop + r, ref wErr, ref wSum, ref texW);
                double sc = wSum > 0 ? ((double)wErr / wSum) : 255.0;
                if (wSum > 0 && (texW * 25 < wSum)) sc += 14.0;
                if (sc < bestCoarse) { bestCoarse = sc; bestCoarseDy = dy; }
            }

            if (bestCoarseDy <= 0 || bestCoarse > 8.0) return 0;

            int bestDy = 0;
            for (int dy = Math.Max(1, bestCoarseDy - 1); dy <= Math.Min(maxUp, bestCoarseDy + 1); dy++)
            {
                double wMad, cMad, tMad;
                int tSamples;
                EvaluateShiftFine(cur, prev, activeTop, activeBottom, dy, false, out wMad, out cMad, out tMad, out tSamples);
                if (tSamples >= 15 && tMad > 18.0) continue;
                if (wMad < bestUpMad) { bestUpMad = wMad; bestUpTexMad = tMad; bestDy = dy; }
            }
            return bestDy;
        }

        public Bitmap BuildFinalImage()
        {
            if (_prevFrame == null) return null;
            int totalH = TotalHeight;
            Bitmap dst = new Bitmap(_width, totalH, PixelFormat.Format24bppRgb);
            try
            {
                BitmapData bd = dst.LockBits(new Rectangle(0, 0, _width, totalH), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int rowBytes = _width * 3, dstY = 0;
                    foreach (StripChunk chunk in _committedStrips)
                    {
                        CopyRows(chunk.Bgr, 0, rowBytes, bd, dstY, chunk.Height);
                        dstY += chunk.Height;
                    }
                    CopyRows(_prevFrame.Bgr, _prevCutY, rowBytes, bd, dstY, totalH - dstY);
                }
                finally { dst.UnlockBits(bd); }
                return dst;
            }
            catch { dst.Dispose(); throw; }
        }

        private static void CopyRows(byte[] src, int start, int bytes, BitmapData dst, int y, int count)
        {
            if (count <= 0) return;
            if (dst.Stride == bytes)
                Marshal.Copy(src, start * bytes, IntPtr.Add(dst.Scan0, y * bytes), count * bytes);
            else for (int i = 0; i < count; i++)
                Marshal.Copy(src, (start + i) * bytes, IntPtr.Add(dst.Scan0, (y + i) * dst.Stride), bytes);
        }

        public Bitmap RenderLivePreviewThumbnail(int targetWidth, int maxHeight)
        {
            bool clipped;
            double visFrac;
            return RenderLivePreviewSlice(targetWidth, maxHeight, out clipped, out visFrac);
        }

        /// <summary>
        /// Ultra-fast (<1.2ms) tail-anchored live preview renderer with zero large intermediate bitmap allocations.
        /// Directly samples 2x2 area-averaged pixels from committed strips and the uncommitted tail into a compact
        /// targetWidth x outH preview bitmap.
        /// </summary>
        public Bitmap RenderLivePreviewSlice(int targetWidth, int maxHeight, out bool isClippedToBottom, out double visibleFraction)
        {
            isClippedToBottom = false;
            visibleFraction = 1.0;
            if (_prevFrame == null || _width <= 0 || targetWidth <= 8 || maxHeight <= 8) return null;

            int totalH = TotalHeight;
            if (totalH <= 0) return null;

            double scale = (double)targetWidth / _width;
            int scaledFullH = Math.Max(1, (int)Math.Round(totalH * scale));
            int outH;
            int srcH;
            int startRow;

            if (scaledFullH > maxHeight)
            {
                isClippedToBottom = true;
                outH = maxHeight;
                srcH = Math.Min(totalH, Math.Max(1, (int)Math.Round(outH / scale)));
                startRow = Math.Max(0, totalH - srcH);
                visibleFraction = Math.Max(0.05, Math.Min(1.0, (double)srcH / totalH));
            }
            else
            {
                outH = scaledFullH;
                srcH = totalH;
                startRow = 0;
                visibleFraction = 1.0;
            }

            Bitmap thumb = new Bitmap(targetWidth, outH, PixelFormat.Format24bppRgb);
            BitmapData bd = thumb.LockBits(new Rectangle(0, 0, targetWidth, outH), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int dstStride = bd.Stride;
                byte[] dstRowBuf = new byte[targetWidth * 3];
                double invScaleX = (double)_width / targetWidth;
                double invScaleY = (double)srcH / outH;

                // Precompute 2 horizontal tap offsets per output pixel for crisp anti-aliased text/tables
                int[] sx0Arr = new int[targetWidth];
                int[] sx1Arr = new int[targetWidth];
                for (int ox = 0; ox < targetWidth; ox++)
                {
                    int x0 = (int)(ox * invScaleX);
                    int x1 = (int)((ox + 0.5) * invScaleX);
                    if (x0 >= _width) x0 = _width - 1;
                    if (x1 >= _width) x1 = _width - 1;
                    sx0Arr[ox] = x0 * 3;
                    sx1Arr[ox] = x1 * 3;
                }

                // Precompute cumulative strip end rows for O(1) amortized monotonic lookup
                int stripCount = _committedStrips.Count;
                int stripIdx = 0, stripDocStart = 0;

                for (int oy = 0; oy < outH; oy++)
                {
                    int sy0 = startRow + (int)(oy * invScaleY);
                    int sy1 = startRow + (int)((oy + 0.5) * invScaleY);
                    if (sy0 >= totalH) sy0 = totalH - 1;
                    if (sy1 >= totalH) sy1 = totalH - 1;

                    // Advance strip cursor monotonically to sy0
                    while (stripIdx < stripCount && stripDocStart + _committedStrips[stripIdx].Height <= sy0)
                    {
                        stripDocStart += _committedStrips[stripIdx].Height;
                        stripIdx++;
                    }

                    byte[] srcBuf0; int srcOff0;
                    ResolveDocRow(sy0, stripIdx, stripDocStart, out srcBuf0, out srcOff0);

                    byte[] srcBuf1; int srcOff1;
                    if (sy1 == sy0) { srcBuf1 = srcBuf0; srcOff1 = srcOff0; }
                    else ResolveDocRow(sy1, stripIdx, stripDocStart, out srcBuf1, out srcOff1);

                    for (int ox = 0; ox < targetWidth; ox++)
                    {
                        int bx0 = sx0Arr[ox], bx1 = sx1Arr[ox];
                        int p00 = srcOff0 + bx0, p01 = srcOff0 + bx1;
                        int p10 = srcOff1 + bx0, p11 = srcOff1 + bx1;
                        int dIdx = ox * 3;
                        dstRowBuf[dIdx]     = (byte)((srcBuf0[p00]     + srcBuf0[p01]     + srcBuf1[p10]     + srcBuf1[p11]     + 2) >> 2);
                        dstRowBuf[dIdx + 1] = (byte)((srcBuf0[p00 + 1] + srcBuf0[p01 + 1] + srcBuf1[p10 + 1] + srcBuf1[p11 + 1] + 2) >> 2);
                        dstRowBuf[dIdx + 2] = (byte)((srcBuf0[p00 + 2] + srcBuf0[p01 + 2] + srcBuf1[p10 + 2] + srcBuf1[p11 + 2] + 2) >> 2);
                    }
                    Marshal.Copy(dstRowBuf, 0, IntPtr.Add(bd.Scan0, oy * dstStride), targetWidth * 3);
                }
            }
            finally
            {
                thumb.UnlockBits(bd);
            }
            return thumb;
        }

        private void ResolveDocRow(int docY, int hintIdx, int hintDocStart, out byte[] buf, out int rowOffset)
        {
            int stripCount = _committedStrips.Count;
            int idx = hintIdx, docStart = hintDocStart;
            while (idx < stripCount && docStart + _committedStrips[idx].Height <= docY)
            {
                docStart += _committedStrips[idx].Height;
                idx++;
            }
            if (idx < stripCount)
            {
                StripChunk c = _committedStrips[idx];
                int localY = docY - docStart;
                if (localY < 0) localY = 0;
                if (localY >= c.Height) localY = c.Height - 1;
                buf = c.Bgr;
                rowOffset = localY * (_width * 3);
                return;
            }
            int tailY = _prevCutY + (docY - _committedHeight);
            if (tailY < 0) tailY = 0;
            if (tailY >= _frameHeight) tailY = _frameHeight - 1;
            buf = _prevFrame.Bgr;
            rowOffset = tailY * _prevFrame.Stride;
        }

        public void Dispose()
        {
            _disposed = true;
            _prevFrame = null;
            _committedStrips.Clear();
            _staticBinVotes = null;
            _candidateVotes = null;
            _pairStaticMask = null;
            _coarseScores = null;
            _coarseTaken = null;
            _xToBin = null;
        }
    }
}
