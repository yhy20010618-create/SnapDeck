using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace TableClipImg
{
    // Some remote clients relay DIB and Rich Text Format but drop the PNG clipboard
    // format. Offer the same single picture as standard RTF, with no text or links.
    internal static class ScreenshotTransfer
    {
        internal const int MaxPng = 4 * 1024 * 1024;
        internal const int MaxRtf = 2 * MaxPng + 512;
        private const string Prefix = @"{\rtf1\ansi{\*\generator SnapDeck ";
        private const string Hex = "0123456789abcdef";

        internal static void Encode(Bitmap source, out byte[] dib, out byte[] png)
        {
            png = null;
            using (Bitmap converted = source.PixelFormat == PixelFormat.Format24bppRgb ? null :
                new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb))
            {
                Bitmap rgb = converted ?? source;
                if (converted != null)
                {
                    using (Graphics g = Graphics.FromImage(rgb))
                    {
                        g.Clear(Color.White);
                        var rect = new Rectangle(0, 0, source.Width, source.Height);
                        g.DrawImage(source, rect, rect, GraphicsUnit.Pixel);
                    }
                }
                dib = NativeClipboard.ConvertBitmap24ToDib(rgb);
                if ((long)rgb.Width * rgb.Height <= 30000000L)
                    using (var ms = new MemoryStream()) { rgb.Save(ms, ImageFormat.Png); png = ms.ToArray(); }
            }
        }

        private static int BigEndian(byte[] data, int offset)
        {
            return (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];
        }

        private static string Header(byte[] png)
        {
            int w = BigEndian(png, 16), h = BigEndian(png, 20);
            if (w < 1 || h < 1 || w > 30000 || h > 30000 || (long)w * h > 30000000L) return null;
            using (var sha = SHA256.Create())
                return Prefix + BitConverter.ToString(sha.ComputeHash(png)).Replace("-", "") + @";}{\pict\pngblip" +
                    string.Format(CultureInfo.InvariantCulture, @"\picw{0}\pich{1}\picwgoal{2}\pichgoal{3} ",
                        w, h, w * 15, h * 15);
        }

        internal static byte[] PictureRtf(byte[] png)
        {
            if (png == null || png.Length < 45 || png.Length > MaxPng) return null;
            string header = Header(png);
            if (header == null) return null;
            var bytes = new byte[header.Length + png.Length * 2 + 3];
            int p = Encoding.ASCII.GetBytes(header, 0, header.Length, bytes, 0);
            foreach (byte value in png)
            {
                bytes[p++] = (byte)Hex[value >> 4];
                bytes[p++] = (byte)Hex[value & 15];
            }
            bytes[p] = bytes[p + 1] = (byte)'}';
            return bytes;
        }

        private static int Digit(byte b)
        {
            if (b >= '0' && b <= '9') return b - '0';
            return b >= 'a' && b <= 'f' ? b - 'a' + 10 : -1;
        }

        // Accept only our exact one-picture document. Never interpret arbitrary RTF.
        internal static byte[] ReadOriginal(byte[] rtf)
        {
            if (rtf == null || rtf.Length < 180 || rtf.Length > MaxRtf) return null;
            for (int i = 0; i < Prefix.Length; i++) if (rtf[i] != Prefix[i]) return null;
            int start = Array.IndexOf(rtf, (byte)' ', Prefix.Length, Math.Min(256, rtf.Length) - Prefix.Length) + 1;
            int end = rtf.Length;
            while (end > 0 && rtf[end - 1] == 0) end--;
            if (start == 0 || end < start + 92 || rtf[end - 1] != '}' || rtf[end - 2] != '}') return null;
            int length = end - start - 2;
            if ((length & 1) != 0 || length > MaxPng * 2) return null;
            var png = new byte[length / 2];
            for (int i = 0; i < png.Length; i++)
            {
                int hi = Digit(rtf[start + i * 2]), lo = Digit(rtf[start + i * 2 + 1]);
                if (hi < 0 || lo < 0) return null;
                png[i] = (byte)(hi * 16 + lo);
            }
            if (BigEndian(png, 0) != unchecked((int)0x89504E47) || BigEndian(png, 4) != 0x0D0A1A0A ||
                BigEndian(png, 8) != 13 || BigEndian(png, 12) != 0x49484452 || png[24] != 8 || png[25] != 2 ||
                BigEndian(png, png.Length - 8) != 0x49454E44 || Header(png) != Encoding.ASCII.GetString(rtf, 0, start)) return null;
            return png;
        }
    }
}
