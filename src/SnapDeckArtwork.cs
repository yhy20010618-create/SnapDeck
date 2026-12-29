using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace TableClipImg
{
    // Shared by the resident UI and the offline preview. No loose files at runtime.
    public static class SnapDeckArtwork
    {
        public static Bitmap Render(Stream png, int size, bool active)
        {
            if (size <= 0) throw new ArgumentOutOfRangeException("size");
            if (png == null) throw new InvalidDataException("SnapDeck.png resource missing");
            using (Bitmap source = new Bitmap(png))
            using (ImageAttributes attributes = new ImageAttributes())
            {
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                if (!active)
                {
                    // Neutralise both coloured corners without changing the tile's alpha.
                    attributes.SetColorMatrix(new ColorMatrix(new float[][] {
                        new float[] { .213f, .213f, .213f, 0, 0 },
                        new float[] { .715f, .715f, .715f, 0, 0 },
                        new float[] { .072f, .072f, .072f, 0, 0 },
                        new float[] { 0, 0, 0, 1, 0 },
                        new float[] { 0, 0, 0, 0, 1 }
                    }));
                }

                Bitmap result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                try
                {
                    using (Graphics g = Graphics.FromImage(result))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(source, new Rectangle(0, 0, size, size),
                            0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
                        if (!active) DrawPause(g, size);
                    }
                    return result;
                }
                catch { result.Dispose(); throw; }
            }
        }

        private static void DrawPause(Graphics g, int size)
        {
            int d = Math.Max(8, (int)Math.Round(size * .46));
            int x = size - d;
            float rim = Math.Max(1, size * .035f);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(Brushes.White, x - rim, x - rim, d + rim, d + rim);
            using (SolidBrush amber = new SolidBrush(Color.FromArgb(243, 138, 13)))
                g.FillEllipse(amber, x, x, d, d);
            // Whole pixel pause bars stay separate down to a 16px icon.
            g.SmoothingMode = SmoothingMode.None;
            int w = Math.Max(1, (int)Math.Round(d * .142));
            int h = d / 2;
            int inset = (int)Math.Round(d * .28);
            g.FillRectangle(Brushes.White, x + inset, x + d / 4, w, h);
            g.FillRectangle(Brushes.White, size - inset - w, x + d / 4, w, h);
        }
    }
}
