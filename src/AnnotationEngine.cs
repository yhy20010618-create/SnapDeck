using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace TableClipImg
{
    public enum AnnotationTool
    {
        None,
        Rect,
        Ellipse,
        Arrow,
        Brush,
        Highlighter,
        Mosaic,
        Text,
        StepNumber
    }

    public abstract class AnnotationItem
    {
        public Color Color;
        public float StrokeWidth;
        public abstract AnnotationTool ToolKind { get; }
        public abstract AnnotationItem Clone();
        public abstract RectangleF GetBounds();
        public abstract bool HitTest(PointF pt, float tolerance);
        public abstract void Move(float dx, float dy);
        public abstract void Draw(Graphics g, Bitmap sourceRegion);

        public virtual PointF[] GetControlHandles()
        {
            RectangleF b = GetBounds();
            return new PointF[]
            {
                new PointF(b.Left, b.Top),
                new PointF(b.Right, b.Top),
                new PointF(b.Right, b.Bottom),
                new PointF(b.Left, b.Bottom)
            };
        }

        public virtual void DragHandle(int handleIndex, PointF newPos) { }

        protected static float DistanceToSegment(PointF p, PointF a, PointF b)
        {
            float dx = b.X - a.X;
            float dy = b.Y - a.Y;
            float lenSq = dx * dx + dy * dy;
            if (lenSq < 0.001f)
            {
                float ex = p.X - a.X;
                float ey = p.Y - a.Y;
                return (float)Math.Sqrt(ex * ex + ey * ey);
            }
            float t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq;
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            float px = a.X + t * dx;
            float py = a.Y + t * dy;
            return (float)Math.Sqrt((p.X - px) * (p.X - px) + (p.Y - py) * (p.Y - py));
        }

        protected static RectangleF NormalizeRect(PointF p1, PointF p2)
        {
            float x = Math.Min(p1.X, p2.X);
            float y = Math.Min(p1.Y, p2.Y);
            float w = Math.Abs(p2.X - p1.X);
            float h = Math.Abs(p2.Y - p1.Y);
            return new RectangleF(x, y, w, h);
        }
    }

    public sealed class RectAnnotation : AnnotationItem
    {
        public PointF Start;
        public PointF End;

        public override AnnotationTool ToolKind { get { return AnnotationTool.Rect; } }

        public override AnnotationItem Clone()
        {
            return new RectAnnotation { Color = Color, StrokeWidth = StrokeWidth, Start = Start, End = End };
        }

        public override RectangleF GetBounds() { return NormalizeRect(Start, End); }

        public override bool HitTest(PointF pt, float tolerance)
        {
            RectangleF r = GetBounds();
            RectangleF outer = RectangleF.Inflate(r, tolerance + StrokeWidth * 0.5f, tolerance + StrokeWidth * 0.5f);
            RectangleF inner = RectangleF.Inflate(r, -(tolerance + StrokeWidth * 0.5f), -(tolerance + StrokeWidth * 0.5f));
            if (!outer.Contains(pt)) return false;
            if (inner.Width > 0 && inner.Height > 0 && inner.Contains(pt)) return false;
            return true;
        }

        public override void Move(float dx, float dy)
        {
            Start = new PointF(Start.X + dx, Start.Y + dy);
            End = new PointF(End.X + dx, End.Y + dy);
        }

        public override void DragHandle(int handleIndex, PointF newPos)
        {
            RectangleF b = GetBounds();
            float l = b.Left, t = b.Top, r = b.Right, bt = b.Bottom;
            if (handleIndex == 0) { l = newPos.X; t = newPos.Y; }
            else if (handleIndex == 1) { r = newPos.X; t = newPos.Y; }
            else if (handleIndex == 2) { r = newPos.X; bt = newPos.Y; }
            else if (handleIndex == 3) { l = newPos.X; bt = newPos.Y; }
            Start = new PointF(l, t);
            End = new PointF(r, bt);
        }

        public override void Draw(Graphics g, Bitmap sourceRegion)
        {
            RectangleF r = GetBounds();
            if (r.Width < 1f || r.Height < 1f) return;
            float rad = Math.Min(4f, Math.Min(r.Width, r.Height) * 0.15f);
            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(r, rad))
            using (Pen p = new Pen(Color, StrokeWidth))
            {
                p.LineJoin = LineJoin.Round;
                g.DrawPath(p, gp);
            }
        }
    }

    public sealed class EllipseAnnotation : AnnotationItem
    {
        public PointF Start;
        public PointF End;

        public override AnnotationTool ToolKind { get { return AnnotationTool.Ellipse; } }

        public override AnnotationItem Clone()
        {
            return new EllipseAnnotation { Color = Color, StrokeWidth = StrokeWidth, Start = Start, End = End };
        }

        public override RectangleF GetBounds() { return NormalizeRect(Start, End); }

        public override bool HitTest(PointF pt, float tolerance)
        {
            RectangleF r = GetBounds();
            if (r.Width < 2f || r.Height < 2f) return false;
            float rx = r.Width * 0.5f;
            float ry = r.Height * 0.5f;
            float cx = r.X + rx;
            float cy = r.Y + ry;
            float nx = (pt.X - cx) / rx;
            float ny = (pt.Y - cy) / ry;
            float dist = (float)Math.Sqrt(nx * nx + ny * ny);
            float tolNorm = (tolerance + StrokeWidth * 0.5f) / Math.Max(4f, Math.Min(rx, ry));
            return Math.Abs(dist - 1f) <= Math.Max(0.14f, tolNorm);
        }

        public override void Move(float dx, float dy)
        {
            Start = new PointF(Start.X + dx, Start.Y + dy);
            End = new PointF(End.X + dx, End.Y + dy);
        }

        public override void DragHandle(int handleIndex, PointF newPos)
        {
            RectangleF b = GetBounds();
            float l = b.Left, t = b.Top, r = b.Right, bt = b.Bottom;
            if (handleIndex == 0) { l = newPos.X; t = newPos.Y; }
            else if (handleIndex == 1) { r = newPos.X; t = newPos.Y; }
            else if (handleIndex == 2) { r = newPos.X; bt = newPos.Y; }
            else if (handleIndex == 3) { l = newPos.X; bt = newPos.Y; }
            Start = new PointF(l, t);
            End = new PointF(r, bt);
        }

        public override void Draw(Graphics g, Bitmap sourceRegion)
        {
            RectangleF r = GetBounds();
            if (r.Width < 1f || r.Height < 1f) return;
            using (Pen p = new Pen(Color, StrokeWidth))
            {
                g.DrawEllipse(p, r);
            }
        }
    }

    /// <summary>
    /// Sleek tapered solid-triangle vector arrow (Apple Keynote / Snipaste style, never ugly default LineCap.ArrowAnchor).
    /// </summary>
    public sealed class ArrowAnnotation : AnnotationItem
    {
        public PointF Start;
        public PointF End;

        public override AnnotationTool ToolKind { get { return AnnotationTool.Arrow; } }

        public override AnnotationItem Clone()
        {
            return new ArrowAnnotation { Color = Color, StrokeWidth = StrokeWidth, Start = Start, End = End };
        }

        public override RectangleF GetBounds() { return NormalizeRect(Start, End); }

        public override PointF[] GetControlHandles()
        {
            return new PointF[] { Start, End };
        }

        public override void DragHandle(int handleIndex, PointF newPos)
        {
            if (handleIndex == 0) Start = newPos;
            else if (handleIndex == 1) End = newPos;
        }

        public override bool HitTest(PointF pt, float tolerance)
        {
            return DistanceToSegment(pt, Start, End) <= tolerance + Math.Max(4f, StrokeWidth * 1.5f);
        }

        public override void Move(float dx, float dy)
        {
            Start = new PointF(Start.X + dx, Start.Y + dy);
            End = new PointF(End.X + dx, End.Y + dy);
        }

        public override void Draw(Graphics g, Bitmap sourceRegion)
        {
            float dx = End.X - Start.X;
            float dy = End.Y - Start.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 3f) return;

            float ux = dx / len;
            float uy = dy / len;
            float px = -uy;
            float py = ux;

            float headLen = Math.Min(len * 0.45f, Math.Max(14f, StrokeWidth * 4.4f));
            float headHalfW = Math.Max(6.5f, StrokeWidth * 2.25f);
            float neckHalfW = Math.Max(2.2f, StrokeWidth * 0.80f);
            float tailHalfW = Math.Max(0.9f, StrokeWidth * 0.28f);

            PointF neckCenter = new PointF(End.X - ux * headLen * 0.82f, End.Y - uy * headLen * 0.82f);
            PointF headBase = new PointF(End.X - ux * headLen, End.Y - uy * headLen);

            PointF[] poly = new PointF[]
            {
                new PointF(Start.X + px * tailHalfW, Start.Y + py * tailHalfW),
                new PointF(neckCenter.X + px * neckHalfW, neckCenter.Y + py * neckHalfW),
                new PointF(headBase.X + px * headHalfW, headBase.Y + py * headHalfW),
                End,
                new PointF(headBase.X - px * headHalfW, headBase.Y - py * headHalfW),
                new PointF(neckCenter.X - px * neckHalfW, neckCenter.Y - py * neckHalfW),
                new PointF(Start.X - px * tailHalfW, Start.Y - py * tailHalfW)
            };

            using (GraphicsPath gp = new GraphicsPath())
            {
                gp.AddPolygon(poly);
                using (SolidBrush br = new SolidBrush(Color))
                {
                    g.FillPath(br, gp);
                }
            }
        }
    }

    public sealed class FreehandAnnotation : AnnotationItem
    {
        public List<PointF> Points = new List<PointF>();

        public override AnnotationTool ToolKind { get { return AnnotationTool.Brush; } }

        public override AnnotationItem Clone()
        {
            return new FreehandAnnotation
            {
                Color = Color,
                StrokeWidth = StrokeWidth,
                Points = new List<PointF>(Points)
            };
        }

        public override RectangleF GetBounds()
        {
            if (Points.Count == 0) return RectangleF.Empty;
            float minX = Points[0].X, minY = Points[0].Y, maxX = minX, maxY = minY;
            for (int i = 1; i < Points.Count; i++)
            {
                PointF p = Points[i];
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
            return new RectangleF(minX, minY, Math.Max(1f, maxX - minX), Math.Max(1f, maxY - minY));
        }

        public override PointF[] GetControlHandles() { return new PointF[0]; }

        public override bool HitTest(PointF pt, float tolerance)
        {
            float th = tolerance + StrokeWidth * 0.6f;
            if (Points.Count == 1)
            {
                return DistanceToSegment(pt, Points[0], Points[0]) <= th;
            }
            for (int i = 1; i < Points.Count; i++)
            {
                if (DistanceToSegment(pt, Points[i - 1], Points[i]) <= th) return true;
            }
            return false;
        }

        public override void Move(float dx, float dy)
        {
            for (int i = 0; i < Points.Count; i++)
            {
                Points[i] = new PointF(Points[i].X + dx, Points[i].Y + dy);
            }
        }

        public override void Draw(Graphics g, Bitmap sourceRegion)
        {
            if (Points.Count == 0) return;
            if (Points.Count == 1)
            {
                using (SolidBrush br = new SolidBrush(Color))
                {
                    g.FillEllipse(br, Points[0].X - StrokeWidth * 0.5f, Points[0].Y - StrokeWidth * 0.5f, StrokeWidth, StrokeWidth);
                }
                return;
            }
            using (Pen p = new Pen(Color, StrokeWidth))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                if (Points.Count >= 3)
                {
                    g.DrawCurve(p, Points.ToArray(), 0.35f);
                }
                else
                {
                    g.DrawLines(p, Points.ToArray());
                }
            }
        }
    }

    public sealed class HighlighterAnnotation : AnnotationItem
    {
        public List<PointF> Points = new List<PointF>();

        public override AnnotationTool ToolKind { get { return AnnotationTool.Highlighter; } }

        public override AnnotationItem Clone()
        {
            return new HighlighterAnnotation
            {
                Color = Color,
                StrokeWidth = StrokeWidth,
                Points = new List<PointF>(Points)
            };
        }

        public override RectangleF GetBounds()
        {
            if (Points.Count == 0) return RectangleF.Empty;
            float minX = Points[0].X, minY = Points[0].Y, maxX = minX, maxY = minY;
            for (int i = 1; i < Points.Count; i++)
            {
                PointF p = Points[i];
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
            return new RectangleF(minX, minY, Math.Max(1f, maxX - minX), Math.Max(1f, maxY - minY));
        }

        public override PointF[] GetControlHandles() { return new PointF[0]; }

        public override bool HitTest(PointF pt, float tolerance)
        {
            float th = tolerance + Math.Max(8f, StrokeWidth * 2.2f);
            for (int i = 1; i < Points.Count; i++)
            {
                if (DistanceToSegment(pt, Points[i - 1], Points[i]) <= th) return true;
            }
            return Points.Count == 1 && DistanceToSegment(pt, Points[0], Points[0]) <= th;
        }

        public override void Move(float dx, float dy)
        {
            for (int i = 0; i < Points.Count; i++)
            {
                Points[i] = new PointF(Points[i].X + dx, Points[i].Y + dy);
            }
        }

        public override void Draw(Graphics g, Bitmap sourceRegion)
        {
            if (Points.Count < 2) return;
            float width = Math.Max(12f, StrokeWidth * 4.5f);
            Color hiColor = Color.FromArgb(105, Color.R, Color.G, Color.B);
            using (Pen p = new Pen(hiColor, width))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                g.DrawLines(p, Points.ToArray());
            }
        }
    }

    /// <summary>
    /// Fast LockBits pixel-block Mosaic or separable Gaussian-approximated Box Blur over the frozen capture region.
    /// Zero GDI leaks and crisp privacy redaction.
    /// </summary>
    public sealed class MosaicAnnotation : AnnotationItem
    {
        public PointF Start;
        public PointF End;
        public bool IsBlur;
        public int BlockSize = 10;

        public override AnnotationTool ToolKind { get { return AnnotationTool.Mosaic; } }

        public override AnnotationItem Clone()
        {
            return new MosaicAnnotation
            {
                Color = Color,
                StrokeWidth = StrokeWidth,
                Start = Start,
                End = End,
                IsBlur = IsBlur,
                BlockSize = BlockSize
            };
        }

        public override RectangleF GetBounds() { return NormalizeRect(Start, End); }

        public override bool HitTest(PointF pt, float tolerance)
        {
            return RectangleF.Inflate(GetBounds(), tolerance, tolerance).Contains(pt);
        }

        public override void Move(float dx, float dy)
        {
            Start = new PointF(Start.X + dx, Start.Y + dy);
            End = new PointF(End.X + dx, End.Y + dy);
        }

        public override void DragHandle(int handleIndex, PointF newPos)
        {
            RectangleF b = GetBounds();
            float l = b.Left, t = b.Top, r = b.Right, bt = b.Bottom;
            if (handleIndex == 0) { l = newPos.X; t = newPos.Y; }
            else if (handleIndex == 1) { r = newPos.X; t = newPos.Y; }
            else if (handleIndex == 2) { r = newPos.X; bt = newPos.Y; }
            else if (handleIndex == 3) { l = newPos.X; bt = newPos.Y; }
            Start = new PointF(l, t);
            End = new PointF(r, bt);
        }

        public override void Draw(Graphics g, Bitmap sourceRegion)
        {
            if (sourceRegion == null) return;
            RectangleF rf = GetBounds();
            Rectangle r = Rectangle.Intersect(
                Rectangle.FromLTRB((int)Math.Floor(rf.Left), (int)Math.Floor(rf.Top),
                    (int)Math.Ceiling(rf.Right), (int)Math.Ceiling(rf.Bottom)),
                new Rectangle(0, 0, sourceRegion.Width, sourceRegion.Height));
            if (r.Width < 2 || r.Height < 2) return;

            int block = Math.Max(6, BlockSize > 0 ? BlockSize : (int)(StrokeWidth * 3.5f));
            using (Bitmap patch = IsBlur ? CreateBlurredPatch(sourceRegion, r, block) : CreateMosaicPatch(sourceRegion, r, block))
            {
                if (patch != null)
                {
                    InterpolationMode oldInterp = g.InterpolationMode;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.DrawImage(patch, r.X, r.Y, r.Width, r.Height);
                    g.InterpolationMode = oldInterp;
                }
            }
        }

        private static Bitmap CreateMosaicPatch(Bitmap src, Rectangle r, int blockSize)
        {
            Bitmap dst = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
            using (Graphics gd = Graphics.FromImage(dst))
            {
                gd.DrawImage(src, new Rectangle(0, 0, r.Width, r.Height), r, GraphicsUnit.Pixel);
            }

            BitmapData bd = dst.LockBits(new Rectangle(0, 0, dst.Width, dst.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int stride = bd.Stride;
                int totalBytes = Math.Abs(stride) * dst.Height;
                byte[] buf = new byte[totalBytes];
                Marshal.Copy(bd.Scan0, buf, 0, totalBytes);

                int w = dst.Width;
                int h = dst.Height;
                for (int by = 0; by < h; by += blockSize)
                {
                    int yEnd = Math.Min(h, by + blockSize);
                    for (int bx = 0; bx < w; bx += blockSize)
                    {
                        int xEnd = Math.Min(w, bx + blockSize);
                        long sumB = 0, sumG = 0, sumR = 0;
                        int cnt = 0;
                        for (int y = by; y < yEnd; y++)
                        {
                            int rowOff = y * stride;
                            for (int x = bx; x < xEnd; x++)
                            {
                                int off = rowOff + x * 4;
                                sumB += buf[off];
                                sumG += buf[off + 1];
                                sumR += buf[off + 2];
                                cnt++;
                            }
                        }
                        if (cnt == 0) continue;
                        byte ab = (byte)(sumB / cnt);
                        byte ag = (byte)(sumG / cnt);
                        byte ar = (byte)(sumR / cnt);
                        for (int y = by; y < yEnd; y++)
                        {
                            int rowOff = y * stride;
                            for (int x = bx; x < xEnd; x++)
                            {
                                int off = rowOff + x * 4;
                                buf[off] = ab;
                                buf[off + 1] = ag;
                                buf[off + 2] = ar;
                                buf[off + 3] = 255;
                            }
                        }
                    }
                }

                Marshal.Copy(buf, 0, bd.Scan0, totalBytes);
            }
            finally
            {
                dst.UnlockBits(bd);
            }
            return dst;
        }

        private static Bitmap CreateBlurredPatch(Bitmap src, Rectangle r, int radius)
        {
            // Two-pass separable box blur approximating smooth Gaussian blur at ~O(W*H) speed
            Bitmap dst = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
            using (Graphics gd = Graphics.FromImage(dst))
            {
                gd.DrawImage(src, new Rectangle(0, 0, r.Width, r.Height), r, GraphicsUnit.Pixel);
            }

            int rad = Math.Max(3, Math.Min(18, radius));
            BitmapData bd = dst.LockBits(new Rectangle(0, 0, dst.Width, dst.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int w = dst.Width;
                int h = dst.Height;
                int stride = bd.Stride;
                int total = Math.Abs(stride) * h;
                byte[] buf = new byte[total];
                byte[] tmp = new byte[total];
                Marshal.Copy(bd.Scan0, buf, 0, total);

                for (int pass = 0; pass < 2; pass++)
                {
                    // Horizontal pass: buf -> tmp
                    for (int y = 0; y < h; y++)
                    {
                        int rowOff = y * stride;
                        int sumB = 0, sumG = 0, sumR = 0, cnt = 0;
                        int initEnd = Math.Min(w - 1, rad);
                        for (int x = 0; x <= initEnd; x++)
                        {
                            int o = rowOff + x * 4;
                            sumB += buf[o]; sumG += buf[o + 1]; sumR += buf[o + 2]; cnt++;
                        }
                        for (int x = 0; x < w; x++)
                        {
                            int o = rowOff + x * 4;
                            tmp[o] = (byte)(sumB / cnt);
                            tmp[o + 1] = (byte)(sumG / cnt);
                            tmp[o + 2] = (byte)(sumR / cnt);
                            tmp[o + 3] = 255;

                            int removeX = x - rad;
                            if (removeX >= 0)
                            {
                                int ro = rowOff + removeX * 4;
                                sumB -= buf[ro]; sumG -= buf[ro + 1]; sumR -= buf[ro + 2]; cnt--;
                            }
                            int addX = x + rad + 1;
                            if (addX < w)
                            {
                                int ao = rowOff + addX * 4;
                                sumB += buf[ao]; sumG += buf[ao + 1]; sumR += buf[ao + 2]; cnt++;
                            }
                        }
                    }

                    // Vertical pass: tmp -> buf
                    for (int x = 0; x < w; x++)
                    {
                        int sumB = 0, sumG = 0, sumR = 0, cnt = 0;
                        int initEnd = Math.Min(h - 1, rad);
                        for (int y = 0; y <= initEnd; y++)
                        {
                            int o = y * stride + x * 4;
                            sumB += tmp[o]; sumG += tmp[o + 1]; sumR += tmp[o + 2]; cnt++;
                        }
                        for (int y = 0; y < h; y++)
                        {
                            int o = y * stride + x * 4;
                            buf[o] = (byte)(sumB / cnt);
                            buf[o + 1] = (byte)(sumG / cnt);
                            buf[o + 2] = (byte)(sumR / cnt);
                            buf[o + 3] = 255;

                            int removeY = y - rad;
                            if (removeY >= 0)
                            {
                                int ro = removeY * stride + x * 4;
                                sumB -= tmp[ro]; sumG -= tmp[ro + 1]; sumR -= tmp[ro + 2]; cnt--;
                            }
                            int addY = y + rad + 1;
                            if (addY < h)
                            {
                                int ao = addY * stride + x * 4;
                                sumB += tmp[ao]; sumG += tmp[ao + 1]; sumR += tmp[ao + 2]; cnt++;
                            }
                        }
                    }
                }

                Marshal.Copy(buf, 0, bd.Scan0, total);
            }
            finally
            {
                dst.UnlockBits(bd);
            }
            return dst;
        }
    }

    public sealed class TextAnnotation : AnnotationItem
    {
        public PointF Position;
        public string Text = "";
        public float FontSizePt = 14f;
        public SizeF CachedSize = new SizeF(60, 24);

        public override AnnotationTool ToolKind { get { return AnnotationTool.Text; } }

        public override AnnotationItem Clone()
        {
            return new TextAnnotation
            {
                Color = Color,
                StrokeWidth = StrokeWidth,
                Position = Position,
                Text = Text,
                FontSizePt = FontSizePt,
                CachedSize = CachedSize
            };
        }

        public override RectangleF GetBounds()
        {
            return new RectangleF(Position.X, Position.Y, Math.Max(24f, CachedSize.Width), Math.Max(20f, CachedSize.Height));
        }

        public override PointF[] GetControlHandles() { return new PointF[0]; }

        public override bool HitTest(PointF pt, float tolerance)
        {
            return RectangleF.Inflate(GetBounds(), tolerance, tolerance).Contains(pt);
        }

        public override void Move(float dx, float dy)
        {
            Position = new PointF(Position.X + dx, Position.Y + dy);
        }

        public override void Draw(Graphics g, Bitmap sourceRegion)
        {
            if (string.IsNullOrEmpty(Text)) return;
            using (Font f = new Font("Microsoft YaHei UI", FontSizePt, FontStyle.Bold, GraphicsUnit.Point))
            {
                SizeF sz = g.MeasureString(Text, f);
                CachedSize = new SizeF(sz.Width + 6f, sz.Height + 4f);

                // Subtle crisp readability shadow without washing out saturated Apple colors
                bool veryDarkInk = (Color.R * 299 + Color.G * 587 + Color.B * 114) / 1000 < 60;
                Color shadowCol = veryDarkInk ? Color.FromArgb(80, 255, 255, 255) : Color.FromArgb(75, 0, 0, 0);
                using (SolidBrush sb = new SolidBrush(shadowCol))
                using (SolidBrush fb = new SolidBrush(Color))
                {
                    g.DrawString(Text, f, sb, Position.X + 0.8f, Position.Y + 1.0f);
                    g.DrawString(Text, f, fb, Position.X, Position.Y);
                }
            }
        }
    }

    public sealed class StepNumberAnnotation : AnnotationItem
    {
        public PointF Center;
        public int Number = 1;
        public float Radius = 13f;

        public override AnnotationTool ToolKind { get { return AnnotationTool.StepNumber; } }

        public override AnnotationItem Clone()
        {
            return new StepNumberAnnotation
            {
                Color = Color,
                StrokeWidth = StrokeWidth,
                Center = Center,
                Number = Number,
                Radius = Radius
            };
        }

        public override RectangleF GetBounds()
        {
            return new RectangleF(Center.X - Radius, Center.Y - Radius, Radius * 2f, Radius * 2f);
        }

        public override PointF[] GetControlHandles() { return new PointF[0]; }

        public override bool HitTest(PointF pt, float tolerance)
        {
            float dx = pt.X - Center.X;
            float dy = pt.Y - Center.Y;
            return (dx * dx + dy * dy) <= (Radius + tolerance) * (Radius + tolerance);
        }

        public override void Move(float dx, float dy)
        {
            Center = new PointF(Center.X + dx, Center.Y + dy);
        }

        public override void Draw(Graphics g, Bitmap sourceRegion)
        {
            RectangleF r = GetBounds();
            // Soft outer shadow
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(50, 0, 0, 0)))
            {
                g.FillEllipse(sh, r.X, r.Y + 1.5f, r.Width, r.Height);
            }
            using (SolidBrush br = new SolidBrush(Color))
            using (Pen rim = new Pen(Color.White, 1.8f))
            {
                g.FillEllipse(br, r);
                g.DrawEllipse(rim, r);
            }

            float fontPt = Math.Max(9f, Radius * 0.72f);
            using (Font f = new Font("Microsoft YaHei UI", fontPt, FontStyle.Bold, GraphicsUnit.Point))
            using (SolidBrush tb = new SolidBrush(Color.White))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(Number.ToString(), f, tb, r, sf);
            }
        }
    }

    /// <summary>
    /// Full vector annotation document with unlimited Undo/Redo, selection, move/resize, and anti-aliased compositing.
    /// Shared across CaptureOverlayForm, ScrollCapture post-edit, and PinWindowForm secondary annotation.
    /// </summary>
    public sealed class AnnotationDocument
    {
        private readonly List<AnnotationItem> _items = new List<AnnotationItem>();
        private readonly Stack<List<AnnotationItem>> _undoStack = new Stack<List<AnnotationItem>>();
        private readonly Stack<List<AnnotationItem>> _redoStack = new Stack<List<AnnotationItem>>();

        public IList<AnnotationItem> Items { get { return _items; } }
        public AnnotationItem SelectedItem { get; set; }
        public bool CanUndo { get { return _undoStack.Count > 0; } }
        public bool CanRedo { get { return _redoStack.Count > 0; } }

        public bool HasMosaicAnnotation()
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i] is MosaicAnnotation) return true;
            }
            return false;
        }

        public int NextStepNumber()
        {
            int max = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                StepNumberAnnotation sn = _items[i] as StepNumberAnnotation;
                if (sn != null && sn.Number > max) max = sn.Number;
            }
            return max + 1;
        }

        public void PushUndoSnapshot()
        {
            _undoStack.Push(CloneList(_items));
            _redoStack.Clear();
        }

        public void AddItem(AnnotationItem item)
        {
            if (item == null) return;
            PushUndoSnapshot();
            _items.Add(item);
            SelectedItem = item;
        }

        public bool RemoveSelected()
        {
            if (SelectedItem == null) return false;
            int idx = _items.IndexOf(SelectedItem);
            if (idx < 0) return false;
            PushUndoSnapshot();
            _items.RemoveAt(idx);
            SelectedItem = null;
            return true;
        }

        public bool Undo()
        {
            if (_undoStack.Count == 0) return false;
            _redoStack.Push(CloneList(_items));
            List<AnnotationItem> prev = _undoStack.Pop();
            _items.Clear();
            _items.AddRange(prev);
            SelectedItem = null;
            return true;
        }

        public bool Redo()
        {
            if (_redoStack.Count == 0) return false;
            _undoStack.Push(CloneList(_items));
            List<AnnotationItem> next = _redoStack.Pop();
            _items.Clear();
            _items.AddRange(next);
            SelectedItem = null;
            return true;
        }

        public void Clear()
        {
            if (_items.Count == 0) return;
            PushUndoSnapshot();
            _items.Clear();
            SelectedItem = null;
        }

        public AnnotationItem HitTestTopMost(PointF pt, float tolerance = 6f)
        {
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (_items[i].HitTest(pt, tolerance))
                    return _items[i];
            }
            return null;
        }

        public void RenderOnto(Graphics g, Bitmap sourceRegion, PointF originOffset, bool drawSelectionAdorners)
        {
            SmoothingMode oldSmooth = g.SmoothingMode;
            TextRenderingHint oldText = g.TextRenderingHint;
            PixelOffsetMode oldPix = g.PixelOffsetMode;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            GraphicsState st = g.Save();
            if (originOffset.X != 0f || originOffset.Y != 0f)
            {
                g.TranslateTransform(originOffset.X, originOffset.Y);
            }

            // Draw mosaic/blur items first so crisp arrows/text always sit cleanly on top of redactions,
            // while still preserving insertion order within non-mosaic items.
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i] is MosaicAnnotation)
                {
                    _items[i].Draw(g, sourceRegion);
                }
            }
            for (int i = 0; i < _items.Count; i++)
            {
                if (!(_items[i] is MosaicAnnotation))
                {
                    _items[i].Draw(g, sourceRegion);
                }
            }

            if (drawSelectionAdorners && SelectedItem != null && _items.Contains(SelectedItem))
            {
                RectangleF b = RectangleF.Inflate(SelectedItem.GetBounds(), 4f, 4f);
                using (Pen dash = new Pen(Color.FromArgb(220, 0, 122, 255), 1.2f))
                {
                    dash.DashStyle = DashStyle.Dash;
                    g.DrawRectangle(dash, b.X, b.Y, b.Width, b.Height);
                }
                PointF[] handles = SelectedItem.GetControlHandles();
                for (int h = 0; h < handles.Length; h++)
                {
                    PointF hp = handles[h];
                    RectangleF hr = new RectangleF(hp.X - 4f, hp.Y - 4f, 8f, 8f);
                    using (SolidBrush wb = new SolidBrush(Color.White))
                    using (Pen bp = new Pen(Color.FromArgb(255, 0, 122, 255), 1.5f))
                    {
                        g.FillEllipse(wb, hr);
                        g.DrawEllipse(bp, hr);
                    }
                }
            }

            g.Restore(st);
            g.SmoothingMode = oldSmooth;
            g.TextRenderingHint = oldText;
            g.PixelOffsetMode = oldPix;
        }

        /// <summary>
        /// Renders sourceRegion + all vector annotations into a crisp 24bpp composite bitmap.
        /// Caller owns and must Dispose the returned Bitmap.
        /// </summary>
        public Bitmap RenderComposite(Bitmap sourceRegion)
        {
            return RenderCompositeAtFullResolution(sourceRegion, 1.0, 1.0);
        }

        /// <summary>
        /// Losslessly renders vector annotations authored in scaled display space onto the original
        /// full-resolution source bitmap (zero downscaling blur on 4K pins or tall scrolling captures).
        /// Mosaic/Blur annotations are remapped to exact full-resolution coordinates and sampled directly
        /// from fullResSource; all vector shapes/arrows/text are anti-aliased at full native resolution.
        /// </summary>
        public Bitmap RenderCompositeAtFullResolution(Bitmap fullResSource, double scaleX, double scaleY)
        {
            if (fullResSource == null) return null;
            if (scaleX <= 0.001) scaleX = 1.0;
            if (scaleY <= 0.001) scaleY = 1.0;

            Bitmap outBmp = new Bitmap(fullResSource.Width, fullResSource.Height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(outBmp))
            {
                // DrawImageUnscaled still honors source DPI on GDI+. Map pixels explicitly
                // so a high-DPI screenshot cannot shrink or clip under its annotations.
                if (fullResSource.PixelFormat != PixelFormat.Format24bppRgb &&
                    fullResSource.PixelFormat != PixelFormat.Format32bppRgb) g.Clear(Color.White);
                Rectangle bounds = new Rectangle(0, 0, outBmp.Width, outBmp.Height);
                g.DrawImage(fullResSource, bounds, bounds, GraphicsUnit.Pixel);
                if (_items.Count == 0) return outBmp;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;

                bool isIdentity = Math.Abs(scaleX - 1.0) < 0.0005 && Math.Abs(scaleY - 1.0) < 0.0005;
                if (isIdentity)
                {
                    RenderOnto(g, fullResSource, PointF.Empty, false);
                    return outBmp;
                }

                float avgScale = (float)((scaleX + scaleY) * 0.5);

                // 1. Sample Mosaic/Blur directly from full-resolution pixels at mapped full-res bounds
                for (int i = 0; i < _items.Count; i++)
                {
                    MosaicAnnotation ma = _items[i] as MosaicAnnotation;
                    if (ma == null) continue;
                    MosaicAnnotation scaledMa = new MosaicAnnotation
                    {
                        Color = ma.Color,
                        StrokeWidth = ma.StrokeWidth * avgScale,
                        Start = new PointF((float)(ma.Start.X * scaleX), (float)(ma.Start.Y * scaleY)),
                        End = new PointF((float)(ma.End.X * scaleX), (float)(ma.End.Y * scaleY)),
                        IsBlur = ma.IsBlur,
                        BlockSize = Math.Max(6, (int)Math.Round(ma.BlockSize * avgScale))
                    };
                    scaledMa.Draw(g, fullResSource);
                }

                // 2. Render all crisp vector annotations onto full-resolution canvas via high-precision ScaleTransform
                GraphicsState st = g.Save();
                g.ScaleTransform((float)scaleX, (float)scaleY);
                for (int i = 0; i < _items.Count; i++)
                {
                    if (!(_items[i] is MosaicAnnotation))
                    {
                        _items[i].Draw(g, fullResSource);
                    }
                }
                g.Restore(st);
            }
            return outBmp;
        }

        private static List<AnnotationItem> CloneList(List<AnnotationItem> src)
        {
            List<AnnotationItem> copy = new List<AnnotationItem>(src.Count);
            for (int i = 0; i < src.Count; i++)
            {
                copy.Add(src[i].Clone());
            }
            return copy;
        }
    }
}
