using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TableClipImg
{
    internal enum WorkbenchSymbol { Capture, Table, Bridge, Remote, Shield, Power }

    internal sealed class WorkbenchTile : Control
    {
        private readonly WorkbenchSymbol _symbol;
        private static readonly int[] TopColors = { 0x41B5FF, 0x39D49E, 0x9093FF, 0x30C6D9, 0xFFA65E, 0x9BA9BD };
        private static readonly int[] BottomColors = { 0x136AEE, 0x0CA36A, 0x5B4DE4, 0x008AB2, 0xF16832, 0x647085 };

        internal WorkbenchTile(WorkbenchSymbol symbol)
        {
            _symbol = symbol;
            TabStop = false;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.ScaleTransform(Width / 36f, Height / 36f);
            int i = (int)_symbol;
            using (var shape = AppleTheme.BuildRoundedRect(new RectangleF(.5f, .5f, 35, 35), 9))
            using (var ink = new LinearGradientBrush(new Point(0, 0), new Point(0, 36),
                Color.FromArgb(TopColors[i] | (255 << 24)), Color.FromArgb(BottomColors[i] | (255 << 24))))
                g.FillPath(ink, shape);

            using (var p = new Pen(Color.White, 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (_symbol)
                {
                    case WorkbenchSymbol.Capture:
                        for (int corner = 0; corner < 4; corner++)
                        {
                            g.DrawLines(p, new[] { new Point(8, 14), new Point(8, 10), new Point(10, 8), new Point(14, 8) });
                            g.TranslateTransform(36, 0);
                            g.RotateTransform(90);
                        }
                        g.DrawEllipse(p, 13, 13, 10, 10);
                        break;
                    case WorkbenchSymbol.Table:
                        Box(g, p, 8, 9, 20, 18);
                        g.DrawLine(p, 8, 15, 28, 15);
                        g.DrawLine(p, 8, 21, 28, 21);
                        g.DrawLine(p, 15, 15, 15, 27);
                        break;
                    case WorkbenchSymbol.Bridge:
                        g.DrawLine(p, 8, 13, 27, 13);
                        g.DrawLines(p, new[] { new Point(22, 8), new Point(27, 13), new Point(22, 18) });
                        g.DrawLine(p, 28, 23, 9, 23);
                        g.DrawLines(p, new[] { new Point(14, 18), new Point(9, 23), new Point(14, 28) });
                        break;
                    case WorkbenchSymbol.Remote:
                        Box(g, p, 7, 10, 22, 16);
                        for (int x = 11; x <= 26; x += 4)
                        {
                            g.FillEllipse(Brushes.White, x, 13, 2, 2);
                            g.FillEllipse(Brushes.White, x, 17, 2, 2);
                        }
                        g.DrawLine(p, 13, 22, 23, 22);
                        break;
                    case WorkbenchSymbol.Shield:
                        using (var shield = new GraphicsPath())
                        {
                            shield.AddLines(new[] { new Point(9, 16), new Point(9, 11), new Point(18, 7), new Point(27, 11), new Point(27, 16) });
                            shield.AddBezier(27, 16, 27, 22, 24, 26, 18, 29);
                            shield.AddBezier(18, 29, 12, 26, 9, 22, 9, 16);
                            g.DrawPath(p, shield);
                        }
                        g.DrawLines(p, new[] { new Point(14, 18), new Point(17, 21), new Point(22, 15) });
                        break;
                    case WorkbenchSymbol.Power:
                        g.DrawArc(p, 8, 9, 20, 20, -55, 290);
                        g.DrawLine(p, 18, 7, 18, 18);
                        break;
                }
            }
        }

        private static void Box(Graphics g, Pen p, int x, int y, int w, int h)
        {
            using (var path = AppleTheme.BuildRoundedRect(new Rectangle(x, y, w, h), 2.5f))
                g.DrawPath(p, path);
        }
    }
}
