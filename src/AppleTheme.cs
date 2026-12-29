using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TableClipImg
{
    public enum VectorIcon
    {
        Rect,
        Ellipse,
        Arrow,
        Brush,
        Highlighter,
        Mosaic,
        Text,
        StepNumber,
        Undo,
        Redo,
        ScrollCapture,
        Ocr,
        Pin,
        Save,
        Cancel,
        Confirm,
        Copy,
        Edit,
        CheckAll,
        Pause,
        Play,
        Settings,
        Refresh
    }

    public sealed class ApplePalette
    {
        public bool IsDark;
        public Color WindowBg;
        public Color CardBg;
        public Color CardBorder;
        public Color Divider;
        public Color TextPrimary;
        public Color TextSecondary;
        public Color TextTertiary;
        public Color Accent;
        public Color AccentHover;
        public Color AccentSoft;
        public Color ToggleOff;
        public Color CapsuleBg;
        public Color CapsuleHover;
        public Color CapsuleBorder;
        public Color ToolbarBg;
        public Color ToolbarBorder;
        public Color ToolbarHover;
        public Color ToolbarActiveBg;
        public Color Success;
        public Color Warning;
        public Color Danger;

        public static ApplePalette Create(bool isDark)
        {
            ApplePalette p = new ApplePalette();
            p.IsDark = isDark;
            if (!isDark)
            {
                p.WindowBg = Color.FromArgb(242, 244, 248);
                p.CardBg = Color.FromArgb(255, 255, 255);            // #FFFFFF
                p.CardBorder = Color.FromArgb(17, 43, 53, 72);
                p.Divider = Color.FromArgb(21, 43, 53, 72);
                p.TextPrimary = Color.FromArgb(25, 31, 42);
                p.TextSecondary = Color.FromArgb(91, 101, 119);
                p.TextTertiary = Color.FromArgb(104, 113, 128);
                p.Accent = Color.FromArgb(0, 105, 225);
                p.AccentHover = Color.FromArgb(0, 86, 197);
                p.AccentSoft = Color.FromArgb(28, 0, 122, 255);
                p.ToggleOff = Color.FromArgb(190, 197, 209);
                p.CapsuleBg = Color.FromArgb(245, 247, 250);
                p.CapsuleHover = Color.FromArgb(229, 229, 234);      // #E5E5EA
                p.CapsuleBorder = Color.FromArgb(24, 0, 0, 0);
                p.ToolbarBg = Color.FromArgb(252, 255, 255, 255);
                p.ToolbarBorder = Color.FromArgb(32, 0, 0, 0);
                p.ToolbarHover = Color.FromArgb(18, 0, 0, 0);
                p.ToolbarActiveBg = Color.FromArgb(30, 0, 122, 255);
                p.Success = Color.FromArgb(52, 199, 89);             // #34C759
                p.Warning = Color.FromArgb(176, 84, 0);
                p.Danger = Color.FromArgb(202, 48, 48);
            }
            else
            {
                p.WindowBg = Color.FromArgb(23, 25, 30);
                p.CardBg = Color.FromArgb(35, 38, 45);
                p.CardBorder = Color.FromArgb(31, 255, 255, 255);    // rgba(255,255,255,0.12)
                p.Divider = Color.FromArgb(22, 255, 255, 255);       // rgba(255,255,255,0.09)
                p.TextPrimary = Color.FromArgb(245, 245, 247);       // #F5F5F7
                p.TextSecondary = Color.FromArgb(176, 184, 198);
                p.TextTertiary = Color.FromArgb(157, 167, 184);
                p.Accent = Color.FromArgb(10, 132, 255);             // #0A84FF
                p.AccentHover = Color.FromArgb(64, 156, 255);
                p.AccentSoft = Color.FromArgb(48, 10, 132, 255);
                p.ToggleOff = Color.FromArgb(79, 85, 96);
                p.CapsuleBg = Color.FromArgb(52, 57, 67);
                p.CapsuleHover = Color.FromArgb(72, 72, 74);         // #48484A
                p.CapsuleBorder = Color.FromArgb(36, 255, 255, 255);
                p.ToolbarBg = Color.FromArgb(250, 34, 37, 45);
                p.ToolbarBorder = Color.FromArgb(46, 255, 255, 255);
                p.ToolbarHover = Color.FromArgb(28, 255, 255, 255);
                p.ToolbarActiveBg = Color.FromArgb(56, 10, 132, 255);
                p.Success = Color.FromArgb(48, 209, 88);             // #30D158
                p.Warning = Color.FromArgb(255, 159, 10);            // #FF9F0A
                p.Danger = Color.FromArgb(255, 121, 114);
            }
            return p;
        }
    }

    internal class AppleLabel : Label
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (AutoSize) { base.OnPaint(e); return; }
            var align = TextAlign == ContentAlignment.MiddleRight ? StringAlignment.Far :
                        TextAlign == ContentAlignment.MiddleCenter ? StringAlignment.Center : StringAlignment.Near;
            AppleTheme.DrawCaption(e.Graphics, Text, Font, ClientRectangle, ForeColor, align);
        }
    }

    internal interface IThemedWindow
    {
        void ApplyTheme(bool dark);
    }

    public static class AppleTheme
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static bool IsSystemDarkMode()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("AppsUseLightTheme");
                        if (val is int)
                        {
                            return ((int)val) == 0;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private static string _appearance = AppearanceMode.SystemDefault;

        internal static bool IsDarkMode()
        {
            return _appearance == AppearanceMode.SystemDefault ? IsSystemDarkMode() : _appearance == AppearanceMode.Dark;
        }

        // Called on the WinForms thread. Repaint existing surfaces without rebuilding their
        // control trees, interrupting a download, or discarding a selection or text edits.
        internal static void ApplyAppearance(string mode)
        {
            _appearance = AppearanceMode.Normalize(mode);
            RefreshWindows(IsDarkMode());
        }

        internal static void RefreshSystemAppearance(bool systemDark)
        {
            if (_appearance == AppearanceMode.SystemDefault) RefreshWindows(systemDark);
        }

        private static void RefreshWindows(bool dark)
        {
            var windows = new System.Collections.Generic.List<Form>();
            foreach (Form form in Application.OpenForms)
                if (form is IThemedWindow) windows.Add(form);
            foreach (Form form in windows)
                if (!form.IsDisposed && !form.Disposing) ((IThemedWindow)form).ApplyTheme(dark);
        }

        public static ApplePalette CurrentPalette()
        {
            return ApplePalette.Create(IsDarkMode());
        }

        internal static Color CardRule(ApplePalette palette)
        {
            Color bg = palette.CardBg, fg = palette.Divider;
            float a = fg.A / 255f;
            return Color.FromArgb((int)Math.Round(fg.R * a + bg.R * (1 - a)),
                (int)Math.Round(fg.G * a + bg.G * (1 - a)), (int)Math.Round(fg.B * a + bg.B * (1 - a)));
        }

        internal static void RecolorDialog(Form form, ApplePalette old, ApplePalette next)
        {
            RecolorControls(form, old, next);
            ApplyWindowChrome(form, next.IsDark);
            form.Invalidate(true);
        }

        private static void RecolorControls(Control control, ApplePalette old, ApplePalette next)
        {
            // Capture inherited colors before changing a parent. Only replace colors
            // assigned by the theme; user images and document colors stay untouched.
            foreach (Control child in control.Controls) RecolorControls(child, old, next);
            var card = control as AppleCardPanel;
            var toggle = control as AppleToggleSwitch;
            var button = control as AppleButton;
            var key = control as AppleHotkeyPill;
            var link = control as LinkLabel;
            if (card != null) card.Palette = next;
            if (toggle != null) toggle.Palette = next;
            if (button != null) button.Palette = next;
            if (key != null) key.Palette = next;
            if (link != null) { link.LinkColor = next.TextSecondary; link.ActiveLinkColor = next.TextPrimary; }

            Color bg = control.BackColor, fg = control.ForeColor;
            if (bg == old.WindowBg) control.BackColor = next.WindowBg;
            else if (bg == old.CardBg) control.BackColor = next.CardBg;
            else if (bg == old.CapsuleBg) control.BackColor = next.CapsuleBg;
            else if (bg == CardRule(old)) control.BackColor = CardRule(next);
            if (fg == old.TextPrimary) control.ForeColor = next.TextPrimary;
            else if (fg == old.TextSecondary) control.ForeColor = next.TextSecondary;
            else if (fg == old.TextTertiary) control.ForeColor = next.TextTertiary;
            else if (fg == old.Accent) control.ForeColor = next.Accent;
            else if (fg == old.Danger) control.ForeColor = next.Danger;
            else if (fg == old.Warning) control.ForeColor = next.Warning;
        }

        public static void ApplyWindowChrome(Form form, bool isDark)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            try
            {
                int darkVal = isDark ? 1 : 0;
                int hr = DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkVal, sizeof(int));
                if (hr != 0)
                {
                    DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref darkVal, sizeof(int));
                }
            }
            catch { }

            try
            {
                int corner = DWMWCP_ROUND;
                DwmSetWindowAttribute(form.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            }
            catch { }
        }

        public static float GetDpiScale(Control c)
        {
            try
            {
                if (c != null && !c.IsDisposed)
                {
                    int dpi = c.DeviceDpi;
                    if (dpi >= 96 && dpi <= 480) return dpi / 96f;
                }
            }
            catch { }
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    if (g.DpiX >= 96f) return g.DpiX / 96f;
                }
            }
            catch { }
            return 1f;
        }

        public static int S(float logicalPx, float dpiScale)
        {
            return (int)Math.Round(logicalPx * dpiScale);
        }

        public static Bitmap CaptureFormBitmap(Form form, bool clientOnly)
        {
            if (form == null) return null;
            FormStartPosition oldPos = form.StartPosition;
            bool oldTaskbar = form.ShowInTaskbar;
            bool oldTop = form.TopMost;
            form.StartPosition = FormStartPosition.Manual;
            form.ShowInTaskbar = false;
            form.TopMost = false;
            form.Location = new Point(-20000, -20000);
            form.Show();
            form.PerformLayout();
            form.Refresh();
            Application.DoEvents();

            try
            {
                if (!clientOnly)
                {
                    Bitmap full = new Bitmap(form.Width, form.Height, PixelFormat.Format24bppRgb);
                    form.DrawToBitmap(full, new Rectangle(0, 0, form.Width, form.Height));
                    return full;
                }
                else
                {
                    Bitmap full = new Bitmap(form.Width, form.Height, PixelFormat.Format24bppRgb);
                    form.DrawToBitmap(full, new Rectangle(0, 0, form.Width, form.Height));
                    Point clientScreen = form.PointToScreen(Point.Empty);
                    int ox = Math.Max(0, clientScreen.X - form.Left);
                    int oy = Math.Max(0, clientScreen.Y - form.Top);
                    int cw = Math.Min(form.ClientSize.Width, full.Width - ox);
                    int ch = Math.Min(form.ClientSize.Height, full.Height - oy);
                    if (cw <= 0 || ch <= 0) return full;
                    Bitmap cropped = new Bitmap(cw, ch, PixelFormat.Format24bppRgb);
                    using (Graphics g = Graphics.FromImage(cropped))
                    {
                        g.DrawImage(full, new Rectangle(0, 0, cw, ch), new Rectangle(ox, oy, cw, ch), GraphicsUnit.Pixel);
                    }
                    full.Dispose();
                    return cropped;
                }
            }
            finally
            {
                form.Hide();
                form.StartPosition = oldPos;
                form.ShowInTaskbar = oldTaskbar;
                form.TopMost = oldTop;
            }
        }

        internal static void DrawCaption(Graphics g, string caption, Font font, RectangleF area, Color ink,
            StringAlignment alignment = StringAlignment.Center)
        {
            var old = g.TextRenderingHint;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var brush = new SolidBrush(ink))
            using (var format = new StringFormat(StringFormat.GenericTypographic))
            {
                format.Alignment = alignment;
                format.LineAlignment = StringAlignment.Center;
                format.Trimming = StringTrimming.EllipsisCharacter;
                format.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(caption, font, brush, area, format);
            }
            g.TextRenderingHint = old;
        }

        public static Font CreateFont(float ptSize, FontStyle style = FontStyle.Regular)
        {
            return new Font("Microsoft YaHei UI", ptSize, style, GraphicsUnit.Point);
        }

        public static GraphicsPath BuildRoundedRect(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            GraphicsPath gp = new GraphicsPath();
            if (d <= 0.5f)
            {
                gp.AddRectangle(r);
                return gp;
            }
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        public static void DrawSoftShadow(Graphics g, RectangleF r, float radius, int layers = 4, float yOffset = 3f)
        {
            for (int i = layers; i >= 1; i--)
            {
                float spread = i * 1.8f;
                RectangleF sh = new RectangleF(
                    r.X - spread * 0.5f,
                    r.Y + yOffset + spread * 0.35f,
                    r.Width + spread,
                    r.Height + spread * 0.7f);
                using (GraphicsPath gp = BuildRoundedRect(sh, radius + spread * 0.4f))
                using (SolidBrush br = new SolidBrush(Color.FromArgb(5 + (layers - i) * 3, 14, 23, 38)))
                {
                    g.FillPath(br, gp);
                }
            }
        }

        public static Bitmap RenderSnapDeckIconBitmap(int targetSize, bool active)
        {
            using (var stream = typeof(AppleTheme).Assembly.GetManifestResourceStream("SnapDeck.png"))
                return SnapDeckArtwork.Render(stream, targetSize, active);
        }

        public static Icon CreateSnapDeckIcon(int targetSize, bool active)
        {
            using (Bitmap bmp = RenderSnapDeckIconBitmap(targetSize, active))
            {
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    Icon tmp = Icon.FromHandle(hIcon);
                    return (Icon)tmp.Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

    }

    /// <summary>
    /// Precision 1.5px monochrome SF-Symbols-inspired vector icons drawn via GDI+ AntiAlias paths.
    /// Zero emoji, zero blurry raster bitmaps.
    /// </summary>
    public static class AppleVectorIcons
    {
        public static void Draw(Graphics g, VectorIcon icon, RectangleF r, Color color, float strokeWidth = 1.55f)
        {
            SmoothingMode oldSmooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float x = r.X;
            float y = r.Y;
            float w = r.Width;
            float h = r.Height;
            float cx = x + w * 0.5f;
            float cy = y + h * 0.5f;

            using (Pen p = new Pen(color, strokeWidth))
            using (SolidBrush br = new SolidBrush(color))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;

                switch (icon)
                {
                    case VectorIcon.Rect:
                    {
                        RectangleF rr = new RectangleF(x + w * 0.14f, y + h * 0.18f, w * 0.72f, h * 0.64f);
                        using (GraphicsPath gp = AppleTheme.BuildRoundedRect(rr, w * 0.12f))
                            g.DrawPath(p, gp);
                        break;
                    }
                    case VectorIcon.Ellipse:
                    {
                        g.DrawEllipse(p, x + w * 0.13f, y + h * 0.17f, w * 0.74f, h * 0.66f);
                        break;
                    }
                    case VectorIcon.Arrow:
                    {
                        float x0 = x + w * 0.18f, y0 = y + h * 0.82f;
                        float x1 = x + w * 0.80f, y1 = y + h * 0.20f;
                        g.DrawLine(p, x0, y0, x1, y1);
                        g.DrawLine(p, x1, y1, x + w * 0.44f, y1);
                        g.DrawLine(p, x1, y1, x1, y + h * 0.56f);
                        break;
                    }
                    case VectorIcon.Brush:
                    {
                        using (GraphicsPath gp = new GraphicsPath())
                        {
                            gp.AddBezier(
                                x + w * 0.16f, y + h * 0.76f,
                                x + w * 0.34f, y + h * 0.22f,
                                x + w * 0.60f, y + h * 0.82f,
                                x + w * 0.84f, y + h * 0.24f);
                            g.DrawPath(p, gp);
                        }
                        break;
                    }
                    case VectorIcon.Highlighter:
                    {
                        // Tilted marker nib + soft highlight bar underneath
                        using (GraphicsPath nib = new GraphicsPath())
                        {
                            nib.AddPolygon(new PointF[] {
                                new PointF(x + w * 0.24f, y + h * 0.62f),
                                new PointF(x + w * 0.60f, y + h * 0.18f),
                                new PointF(x + w * 0.80f, y + h * 0.34f),
                                new PointF(x + w * 0.44f, y + h * 0.78f)
                            });
                            g.DrawPath(p, nib);
                        }
                        g.DrawLine(p, x + w * 0.18f, y + h * 0.84f, x + w * 0.82f, y + h * 0.84f);
                        break;
                    }
                    case VectorIcon.Mosaic:
                    {
                        float s = w * 0.22f;
                        float bx = x + w * 0.17f;
                        float by = y + h * 0.17f;
                        // 3x3 precision checker mosaic
                        for (int row = 0; row < 3; row++)
                        {
                            for (int col = 0; col < 3; col++)
                            {
                                RectangleF cell = new RectangleF(bx + col * s, by + row * s, s - 0.6f, s - 0.6f);
                                if (((row + col) & 1) == 0)
                                    g.FillRectangle(br, cell);
                                else
                                {
                                    using (SolidBrush faint = new SolidBrush(Color.FromArgb(65, color)))
                                        g.FillRectangle(faint, cell);
                                }
                            }
                        }
                        break;
                    }
                    case VectorIcon.Text:
                    {
                        g.DrawLine(p, x + w * 0.20f, y + h * 0.22f, x + w * 0.80f, y + h * 0.22f);
                        g.DrawLine(p, cx, y + h * 0.22f, cx, y + h * 0.82f);
                        g.DrawLine(p, x + w * 0.36f, y + h * 0.82f, x + w * 0.64f, y + h * 0.82f);
                        break;
                    }
                    case VectorIcon.StepNumber:
                    {
                        g.DrawEllipse(p, x + w * 0.13f, y + h * 0.13f, w * 0.74f, h * 0.74f);
                        g.DrawLine(p, cx, y + h * 0.33f, cx, y + h * 0.69f);
                        g.DrawLine(p, cx - w * 0.09f, y + h * 0.40f, cx, y + h * 0.33f);
                        break;
                    }
                    case VectorIcon.Undo:
                    {
                        using (GraphicsPath gp = new GraphicsPath())
                        {
                            gp.AddArc(x + w * 0.22f, y + h * 0.32f, w * 0.60f, h * 0.48f, 225, 195);
                            g.DrawPath(p, gp);
                        }
                        g.DrawLine(p, x + w * 0.20f, y + h * 0.40f, x + w * 0.38f, y + h * 0.22f);
                        g.DrawLine(p, x + w * 0.20f, y + h * 0.40f, x + w * 0.42f, y + h * 0.45f);
                        break;
                    }
                    case VectorIcon.Redo:
                    {
                        using (GraphicsPath gp = new GraphicsPath())
                        {
                            gp.AddArc(x + w * 0.18f, y + h * 0.32f, w * 0.60f, h * 0.48f, -45, -195);
                            g.DrawPath(p, gp);
                        }
                        g.DrawLine(p, x + w * 0.80f, y + h * 0.40f, x + w * 0.62f, y + h * 0.22f);
                        g.DrawLine(p, x + w * 0.80f, y + h * 0.40f, x + w * 0.58f, y + h * 0.45f);
                        break;
                    }
                    case VectorIcon.ScrollCapture:
                    {
                        // Tall frame + downward scroll chevron
                        RectangleF fr = new RectangleF(x + w * 0.22f, y + h * 0.12f, w * 0.56f, h * 0.76f);
                        using (GraphicsPath gp = AppleTheme.BuildRoundedRect(fr, w * 0.10f))
                            g.DrawPath(p, gp);
                        g.DrawLine(p, cx, y + h * 0.32f, cx, y + h * 0.68f);
                        g.DrawLine(p, cx - w * 0.12f, y + h * 0.56f, cx, y + h * 0.68f);
                        g.DrawLine(p, cx + w * 0.12f, y + h * 0.56f, cx, y + h * 0.68f);
                        break;
                    }
                    case VectorIcon.Ocr:
                    {
                        // Four minimalist scan corners + text lines inside
                        float m = w * 0.14f;
                        float a = w * 0.18f;
                        g.DrawLine(p, x + m, y + m + a, x + m, y + m);
                        g.DrawLine(p, x + m, y + m, x + m + a, y + m);
                        g.DrawLine(p, x + w - m - a, y + m, x + w - m, y + m);
                        g.DrawLine(p, x + w - m, y + m, x + w - m, y + m + a);
                        g.DrawLine(p, x + m, y + h - m - a, x + m, y + h - m);
                        g.DrawLine(p, x + m, y + h - m, x + m + a, y + h - m);
                        g.DrawLine(p, x + w - m - a, y + h - m, x + w - m, y + h - m);
                        g.DrawLine(p, x + w - m, y + h - m, x + w - m, y + h - m - a);
                        g.DrawLine(p, x + w * 0.30f, y + h * 0.38f, x + w * 0.70f, y + h * 0.38f);
                        g.DrawLine(p, x + w * 0.30f, y + h * 0.52f, x + w * 0.70f, y + h * 0.52f);
                        g.DrawLine(p, x + w * 0.30f, y + h * 0.66f, x + w * 0.56f, y + h * 0.66f);
                        break;
                    }
                    case VectorIcon.Pin:
                    {
                        // Clean angled pushpin
                        g.DrawLine(p, x + w * 0.52f, y + h * 0.16f, x + w * 0.84f, y + h * 0.48f);
                        g.DrawLine(p, x + w * 0.56f, y + h * 0.22f, x + w * 0.36f, y + h * 0.42f);
                        g.DrawLine(p, x + w * 0.78f, y + h * 0.44f, x + w * 0.58f, y + h * 0.64f);
                        g.DrawLine(p, x + w * 0.28f, y + h * 0.36f, x + w * 0.64f, y + h * 0.72f);
                        g.DrawLine(p, x + w * 0.44f, y + h * 0.56f, x + w * 0.18f, y + h * 0.82f);
                        break;
                    }
                    case VectorIcon.Save:
                    {
                        g.DrawLine(p, cx, y + h * 0.18f, cx, y + h * 0.64f);
                        g.DrawLine(p, cx - w * 0.17f, y + h * 0.48f, cx, y + h * 0.65f);
                        g.DrawLine(p, cx + w * 0.17f, y + h * 0.48f, cx, y + h * 0.65f);
                        g.DrawLine(p, x + w * 0.20f, y + h * 0.66f, x + w * 0.20f, y + h * 0.80f);
                        g.DrawLine(p, x + w * 0.20f, y + h * 0.80f, x + w * 0.80f, y + h * 0.80f);
                        g.DrawLine(p, x + w * 0.80f, y + h * 0.80f, x + w * 0.80f, y + h * 0.66f);
                        break;
                    }
                    case VectorIcon.Cancel:
                    {
                        g.DrawLine(p, x + w * 0.24f, y + h * 0.24f, x + w * 0.76f, y + h * 0.76f);
                        g.DrawLine(p, x + w * 0.76f, y + h * 0.24f, x + w * 0.24f, y + h * 0.76f);
                        break;
                    }
                    case VectorIcon.Confirm:
                    {
                        g.DrawLine(p, x + w * 0.18f, y + h * 0.53f, x + w * 0.40f, y + h * 0.75f);
                        g.DrawLine(p, x + w * 0.40f, y + h * 0.75f, x + w * 0.82f, y + h * 0.27f);
                        break;
                    }
                    case VectorIcon.Copy:
                    {
                        RectangleF back = new RectangleF(x + w * 0.34f, y + h * 0.16f, w * 0.48f, h * 0.54f);
                        RectangleF front = new RectangleF(x + w * 0.18f, y + h * 0.32f, w * 0.48f, h * 0.52f);
                        using (GraphicsPath gp1 = AppleTheme.BuildRoundedRect(back, w * 0.08f))
                        using (GraphicsPath gp2 = AppleTheme.BuildRoundedRect(front, w * 0.08f))
                        {
                            g.DrawPath(p, gp1);
                            g.DrawPath(p, gp2);
                        }
                        break;
                    }
                    case VectorIcon.Edit:
                    {
                        g.DrawLine(p, x + w * 0.24f, y + h * 0.76f, x + w * 0.70f, y + h * 0.20f);
                        g.DrawLine(p, x + w * 0.70f, y + h * 0.20f, x + w * 0.82f, y + h * 0.32f);
                        g.DrawLine(p, x + w * 0.82f, y + h * 0.32f, x + w * 0.36f, y + h * 0.82f);
                        g.DrawLine(p, x + w * 0.24f, y + h * 0.76f, x + w * 0.18f, y + h * 0.84f);
                        g.DrawLine(p, x + w * 0.18f, y + h * 0.84f, x + w * 0.36f, y + h * 0.82f);
                        break;
                    }
                    case VectorIcon.CheckAll:
                    {
                        g.DrawLine(p, x + w * 0.16f, y + h * 0.28f, x + w * 0.84f, y + h * 0.28f);
                        g.DrawLine(p, x + w * 0.16f, y + h * 0.50f, x + w * 0.84f, y + h * 0.50f);
                        g.DrawLine(p, x + w * 0.16f, y + h * 0.72f, x + w * 0.64f, y + h * 0.72f);
                        break;
                    }
                    case VectorIcon.Pause:
                    {
                        g.DrawLine(p, x + w * 0.36f, y + h * 0.24f, x + w * 0.36f, y + h * 0.76f);
                        g.DrawLine(p, x + w * 0.64f, y + h * 0.24f, x + w * 0.64f, y + h * 0.76f);
                        break;
                    }
                    case VectorIcon.Play:
                    {
                        using (GraphicsPath tri = new GraphicsPath())
                        {
                            tri.AddPolygon(new PointF[] {
                                new PointF(x + w * 0.30f, y + h * 0.22f),
                                new PointF(x + w * 0.78f, cy),
                                new PointF(x + w * 0.30f, y + h * 0.78f)
                            });
                            g.DrawPath(p, tri);
                        }
                        break;
                    }
                    case VectorIcon.Settings:
                    {
                        for (int row = 0; row < 2; row++)
                        {
                            float yy = y + h * (row == 0 ? .32f : .68f);
                            float knob = x + w * (row == 0 ? .41f : .63f);
                            g.DrawLine(p, x + .13f * w, yy, knob - .115f * w, yy);
                            g.DrawLine(p, knob + .115f * w, yy, x + .87f * w, yy);
                            g.DrawEllipse(p, knob - .11f * w, yy - .11f * h, .22f * w, .22f * h);
                        }
                        break;
                    }
                    case VectorIcon.Refresh:
                    {
                        using (GraphicsPath gp = new GraphicsPath())
                        {
                            gp.AddArc(x + w * 0.18f, y + h * 0.18f, w * 0.64f, h * 0.64f, 35, 290);
                            g.DrawPath(p, gp);
                        }
                        g.DrawLine(p, x + w * 0.72f, y + h * 0.18f, x + w * 0.80f, y + h * 0.36f);
                        g.DrawLine(p, x + w * 0.62f, y + h * 0.34f, x + w * 0.80f, y + h * 0.36f);
                        break;
                    }
                }
            }

            g.SmoothingMode = oldSmooth;
        }
    }

    /// <summary>
    /// Crisp anti-aliased macOS rounded card panel with 1px translucent hairline border.
    /// </summary>
    public class AppleCardPanel : Panel
    {
        public ApplePalette Palette { get; set; }
        public float CornerRadius { get; set; }

        internal float DesignScale { get; set; }

        public AppleCardPanel()
        {
            CornerRadius = 12f;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            ApplePalette pal = Palette ?? AppleTheme.CurrentPalette();
            using (SolidBrush outer = new SolidBrush(Parent != null ? Parent.BackColor : pal.WindowBg))
            {
                e.Graphics.FillRectangle(outer, ClientRectangle);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            ApplePalette pal = Palette ?? AppleTheme.CurrentPalette();
            float dpi = AppleTheme.GetDpiScale(this);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float rad = CornerRadius * (DesignScale > 0 ? DesignScale : dpi);
            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(r, rad))
            using (SolidBrush bg = new SolidBrush(pal.CardBg))
            using (Pen bd = new Pen(pal.CardBorder, 1f))
            {
                g.FillPath(bg, gp);
                g.DrawPath(bd, gp);
            }
        }
    }

    /// <summary>
    /// Authentic macOS/iOS capsule toggle switch with anti-aliased thumb and soft shadow.
    /// </summary>
    public sealed class AppleToggleSwitch : Control
    {
        private bool _checked;
        private bool _hovered;
        private float _position, _startPosition;
        private int _startTick;
        private Timer _slide;
        public ApplePalette Palette { get; set; }
        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                if (!IsHandleCreated || !Visible || !SystemInformation.IsMenuAnimationEnabled)
                    _position = value ? 1f : 0f;
                else
                {
                    if (_slide == null)
                    {
                        _slide = new Timer { Interval = 15 };
                        _slide.Tick += AdvanceSlide;
                    }
                    _startTick = Environment.TickCount;
                    _startPosition = _position;
                    _slide.Start();
                }
                Invalidate();
                EventHandler h = CheckedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        private void AdvanceSlide(object sender, EventArgs e)
        {
            float t = Math.Min(1, unchecked((uint)(Environment.TickCount - _startTick)) / 145f);
            float ease = 1 - (1 - t) * (1 - t) * (1 - t);
            _position = _startPosition + ((_checked ? 1f : 0f) - _startPosition) * ease;
            if (t >= 1) _slide.Stop();
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _slide != null) { _slide.Dispose(); _slide = null; }
            base.Dispose(disposing);
        }

        public AppleToggleSwitch()
        {
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Size = new Size(40, 22);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            Checked = !Checked;
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                Checked = !Checked;
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            ApplePalette pal = Palette ?? AppleTheme.CurrentPalette();
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using (SolidBrush pbg = new SolidBrush(Parent != null ? Parent.BackColor : pal.CardBg))
            {
                g.FillRectangle(pbg, ClientRectangle);
            }

            if (Focused && ShowFocusCues)
            {
                using (var ring = AppleTheme.BuildRoundedRect(new RectangleF(1, 1, Width - 2, Height - 2), Height / 2f))
                using (var edge = new Pen(pal.Accent, 1.5f)) g.DrawPath(edge, ring);
            }
            float pad = Math.Max(3f, Height * .10f);
            RectangleF track = new RectangleF(pad, pad, Width - pad * 2f, Height - pad * 2f);
            float rad = track.Height * 0.5f;
            Color trackColor = _checked
                ? (_hovered ? pal.AccentHover : pal.Accent)
                : pal.ToggleOff;

            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(track, rad))
            using (SolidBrush br = new SolidBrush(trackColor))
            {
                g.FillPath(br, gp);
            }

            float margin = Math.Max(2f, track.Height * 0.10f);
            float knobD = track.Height - margin * 2f;
            float knobX = track.Left + margin + (track.Width - track.Height) * _position;
            float knobY = track.Top + margin;

            // Soft thumb shadow
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
            {
                g.FillEllipse(sh, knobX, knobY + 1f, knobD, knobD);
            }
            using (SolidBrush kb = new SolidBrush(Color.White))
            {
                g.FillEllipse(kb, knobX, knobY, knobD, knobD);
            }
        }
    }

    public enum AppleButtonVariant
    {
        Primary,
        Secondary,
        Ghost
    }

    public sealed class AppleButton : Control
    {
        private bool _hovered;
        private bool _pressed;
        public ApplePalette Palette { get; set; }
        public AppleButtonVariant Variant { get; set; }
        public float CornerRadius { get; set; }

        internal float DesignScale { get; set; }
        public VectorIcon? Glyph { get; set; }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

        public AppleButton()
        {
            AccessibleRole = AccessibleRole.PushButton;
            Variant = AppleButtonVariant.Secondary;
            CornerRadius = 10f;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override bool IsInputKey(Keys keyData) { return keyData == Keys.Enter || base.IsInputKey(keyData); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyData == Keys.Space || e.KeyData == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
                return;
            }
            base.OnKeyDown(e);
        }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            ApplePalette pal = Palette ?? AppleTheme.CurrentPalette();
            float dpi = AppleTheme.GetDpiScale(this);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            using (SolidBrush pbg = new SolidBrush(Parent != null ? Parent.BackColor : pal.WindowBg))
            {
                g.FillRectangle(pbg, ClientRectangle);
            }

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            if (DesignScale > 0) dpi = DesignScale;
            float rad = CornerRadius * dpi;

            Color bg = Color.Transparent;
            Color fg = pal.TextPrimary;
            Color bd = Color.Transparent;

            if (Variant == AppleButtonVariant.Primary)
            {
                bg = !Enabled ? Color.FromArgb(130, pal.Accent) :
                    pal.IsDark ? (_hovered || _pressed ? Color.FromArgb(0, 91, 203) : Color.FromArgb(0, 106, 228)) :
                    (_hovered || _pressed ? pal.AccentHover : pal.Accent);
                fg = Color.White;
            }
            else if (Variant == AppleButtonVariant.Secondary)
            {
                bg = _pressed ? pal.CapsuleHover : (_hovered ? pal.CapsuleHover : pal.CardBg);
                fg = Enabled ? pal.TextPrimary : pal.TextTertiary;
                bd = pal.CapsuleBorder;
            }
            else
            {
                bg = _hovered ? pal.CapsuleBg : Color.Transparent;
                fg = Enabled ? pal.TextSecondary : pal.TextTertiary;
            }

            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(r, rad))
            {
                if (bg.A > 0)
                {
                    using (SolidBrush br = new SolidBrush(bg)) g.FillPath(br, gp);
                }
                if (bd.A > 0)
                {
                    using (Pen pen = new Pen(bd, 1f)) g.DrawPath(pen, gp);
                }
            }

            if (Focused && ShowFocusCues)
            {
                using (var ring = AppleTheme.BuildRoundedRect(new RectangleF(3, 3, Width - 7, Height - 7), rad - 2))
                using (var edge = new Pen(Variant == AppleButtonVariant.Primary ? Color.White : pal.Accent, 1.5f))
                    g.DrawPath(edge, ring);
            }
            RectangleF label = ClientRectangle;
            if (Glyph.HasValue)
            {
                float side = 18 * dpi, gap = 6 * dpi;
                float width = g.MeasureString(Text, Font, int.MaxValue, StringFormat.GenericTypographic).Width;
                float x = (Width - width - gap - side) * .5f;
                if (x >= 6 * dpi)
                {
                    AppleVectorIcons.Draw(g, Glyph.Value, new RectangleF(x, (Height - side) / 2, side, side), fg, 1.55f * dpi);
                    label.X += side + gap;
                    label.Width -= side + gap;
                }
            }
            AppleTheme.DrawCaption(g, Text, Font, label, fg);
        }
    }

    /// <summary>
    /// Click-to-record Apple hotkey capsule with Backspace clear and gentle conflict badge.
    /// </summary>
    public sealed class AppleHotkeyPill : Control
    {
        private bool _hovered;
        private bool _recording;
        private string _hotkeyText = "";
        private bool _hasConflict;

        public ApplePalette Palette { get; set; }
        public event Action RecordingStarted;
        public event Action RecordingEnded;
        public event Action<string> HotkeyChanged;

        public string HotkeyText
        {
            get { return _hotkeyText; }
            set { _hotkeyText = value ?? ""; Invalidate(); }
        }

        public bool HasConflict
        {
            get { return _hasConflict; }
            set { _hasConflict = value; Invalidate(); }
        }

        public bool IsRecording
        {
            get { return _recording; }
        }

        public AppleHotkeyPill()
        {
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            Focus();
            BeginRecord();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            EndRecord();
            Invalidate();
        }

        private void BeginRecord()
        {
            if (_recording) return;
            _recording = true;
            Invalidate();
            Action h = RecordingStarted;
            if (h != null) h();
        }

        private void EndRecord()
        {
            if (!_recording) return;
            _recording = false;
            Invalidate();
            Action h = RecordingEnded;
            if (h != null) h();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            return _recording || keyData == Keys.Enter || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (!_recording)
            {
                if (e.KeyData == Keys.Enter || e.KeyData == Keys.Space)
                {
                    e.SuppressKeyPress = true;
                    BeginRecord();
                    return;
                }
                base.OnKeyDown(e);
                return;
            }

            e.SuppressKeyPress = true;
            e.Handled = true;

            if (e.KeyCode == Keys.Escape)
            {
                EndRecord();
                return;
            }

            if (e.KeyCode == Keys.Back || e.KeyCode == Keys.Delete)
            {
                _hotkeyText = "";
                EndRecord();
                Action<string> h = HotkeyChanged;
                if (h != null) h("");
                return;
            }

            // Ignore bare modifier presses until an actual main key is pressed
            if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.ShiftKey || e.KeyCode == Keys.Menu ||
                e.KeyCode == Keys.LWin || e.KeyCode == Keys.RWin ||
                e.KeyCode == Keys.LControlKey || e.KeyCode == Keys.RControlKey ||
                e.KeyCode == Keys.LShiftKey || e.KeyCode == Keys.RShiftKey ||
                e.KeyCode == Keys.LMenu || e.KeyCode == Keys.RMenu)
            {
                return;
            }

            uint mods = 0;
            if (e.Control) mods |= HotkeyBinding.MOD_CONTROL;
            if (e.Alt) mods |= HotkeyBinding.MOD_ALT;
            if (e.Shift) mods |= HotkeyBinding.MOD_SHIFT;

            // Allow bare function keys (F1-F12), otherwise require at least one modifier to avoid breaking normal typing
            bool isFunctionKey = e.KeyCode >= Keys.F1 && e.KeyCode <= Keys.F12;
            if (mods == 0 && !isFunctionKey)
            {
                return;
            }

            string formatted = HotkeyBinding.Format(mods, (uint)e.KeyCode);
            if (!string.IsNullOrEmpty(formatted))
            {
                _hotkeyText = formatted;
                EndRecord();
                Action<string> h = HotkeyChanged;
                if (h != null) h(formatted);
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var pal = Palette ?? AppleTheme.CurrentPalette();
            float scale = Height / 37f;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            bool blank = string.IsNullOrWhiteSpace(_hotkeyText), focus = _recording || (Focused && ShowFocusCues);
            string title = _recording ? "请按下快捷键…" : blank ? "未设置" : _hotkeyText;
            string[] keys = title.Split('+');
            float[] widths = new float[keys.Length];
            float gap = 5 * scale;
            float total = gap * (keys.Length - 1);
            for (int i = 0; i < keys.Length; i++)
            {
                widths[i] = Math.Max(34 * scale, g.MeasureString(keys[i], Font, int.MaxValue, StringFormat.GenericTypographic).Width + 19 * scale);
                total += widths[i];
            }
            // Long bindings remain readable as one continuous keycap.
            if (total > Width - 4)
            {
                keys = new[] { title };
                widths = new[] { Width - 4f };
            }
            Color bg = focus ? pal.AccentSoft : _hovered ? pal.CapsuleHover : pal.CapsuleBg;
            Color border = focus ? pal.Accent : _hasConflict ? pal.Warning : pal.CapsuleBorder;
            Color fg = _recording ? (pal.IsDark ? Color.White : pal.Accent) : blank ? pal.TextSecondary : pal.TextPrimary;
            float x = Width - 1f;
            using (var fill = new SolidBrush(bg))
            using (var edge = new Pen(border, focus ? 1.5f : 1f))
            using (var shadow = new SolidBrush(Color.FromArgb(pal.IsDark ? 42 : 24, 25, 32, 47)))
            {
                for (int i = keys.Length - 1; i >= 0; i--)
                {
                    x -= widths[i];
                    var bounds = new RectangleF(x, 3 * scale, widths[i], 30 * scale);
                    var lower = bounds; lower.Offset(0, 1.5f * scale);
                    using (var basePath = AppleTheme.BuildRoundedRect(lower, 8 * scale))
                    using (var path = AppleTheme.BuildRoundedRect(bounds, 8 * scale))
                    {
                        if (!focus) g.FillPath(shadow, basePath);
                        g.FillPath(fill, path);
                        g.DrawPath(edge, path);
                    }
                    float measured = g.MeasureString(keys[i], Font, int.MaxValue, StringFormat.GenericTypographic).Width;
                    if (measured > bounds.Width - 6)
                    {
                        using (var small = new Font(Font.FontFamily, Font.Size * (bounds.Width - 6) / measured, Font.Style, Font.Unit))
                            AppleTheme.DrawCaption(g, keys[i], small, bounds, fg);
                    }
                    else AppleTheme.DrawCaption(g, keys[i], Font, bounds, fg);
                    x -= gap;
                }
            }
        }
    }

    /// <summary>
    /// Clean macOS-inspired ContextMenuStrip renderer supporting light & dark mode automatically.
    /// </summary>
    public sealed class AppleMenuRenderer : ToolStripProfessionalRenderer
    {
        private readonly ApplePalette _pal;

        public AppleMenuRenderer(ApplePalette pal)
            : base(new AppleColorTable(pal))
        {
            _pal = pal;
            RoundedEdges = true;
        }

        internal static void SpaceItems(ToolStripItemCollection items, float dpi)
        {
            foreach (ToolStripItem item in items)
            {
                var option = item as ToolStripMenuItem;
                if (option == null) continue;
                int y = AppleTheme.S(5, dpi);
                option.Padding = new Padding(option.Padding.Left, y, option.Padding.Right, y);
                if (option.HasDropDownItems) SpaceItems(option.DropDownItems, dpi);
            }
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (SolidBrush br = new SolidBrush(_pal.CardBg))
            {
                e.Graphics.FillRectangle(br, e.AffectedBounds);
            }
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            Rectangle r = new Rectangle(0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
            using (Pen pen = new Pen(_pal.CardBorder, 1f))
            {
                e.Graphics.DrawRectangle(pen, r);
            }
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled) return;
            if (e.Item.Selected)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF r = new RectangleF(5, 1, e.Item.Width - 10, e.Item.Height - 2);
                using (GraphicsPath gp = AppleTheme.BuildRoundedRect(r, 8f * g.DpiX / 96f))
                using (SolidBrush br = new SolidBrush(_pal.IsDark ? Color.FromArgb(0, 105, 225) : _pal.Accent))
                {
                    g.FillPath(br, gp);
                }
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (!e.Item.Enabled)
            {
                // Draw the disabled status row ourselves. Native gray text can disappear on a dark menu.
                AppleTheme.DrawCaption(e.Graphics, e.Text, e.TextFont, e.TextRectangle, _pal.TextSecondary, StringAlignment.Near);
                return;
            }
            else if (e.Item.Selected)
            {
                e.TextColor = Color.White;
            }
            else
            {
                e.TextColor = e.Text == e.Item.Text ? _pal.TextPrimary : _pal.TextSecondary;
            }
            if (e.Item.Tag is VectorIcon && e.Text == e.Item.Text)
            {
                float scale = e.Graphics.DpiX / 96f;
                float side = Math.Min(e.TextRectangle.Left - 5f, 18f * scale);
                if (side > 4)
                {
                    float left = (e.TextRectangle.Left - side) * .5f;
                    var box = new RectangleF(left, (e.Item.Height - side) * .5f, side, side);
                    AppleVectorIcons.Draw(e.Graphics, (VectorIcon)e.Item.Tag, box, e.TextColor, 1.55f * scale);
                }
            }
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color col = e.Item.Selected ? Color.White : _pal.Accent;
            Rectangle r = e.ImageRectangle;
            using (Pen pen = new Pen(col, 1.8f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, r.X + 3, r.Y + r.Height * 0.54f, r.X + r.Width * 0.42f, r.Y + r.Height * 0.78f);
                g.DrawLine(pen, r.X + r.Width * 0.42f, r.Y + r.Height * 0.78f, r.Right - 2, r.Y + r.Height * 0.24f);
            }
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (Pen pen = new Pen(_pal.Divider, 1f))
            {
                e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
            }
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item.Selected ? Color.White : _pal.TextSecondary;
            base.OnRenderArrow(e);
        }

        private sealed class AppleColorTable : ProfessionalColorTable
        {
            private readonly ApplePalette _p;
            public AppleColorTable(ApplePalette p) { _p = p; }
            public override Color ToolStripDropDownBackground { get { return _p.CardBg; } }
            public override Color ImageMarginGradientBegin { get { return _p.CardBg; } }
            public override Color ImageMarginGradientMiddle { get { return _p.CardBg; } }
            public override Color ImageMarginGradientEnd { get { return _p.CardBg; } }
            public override Color MenuBorder { get { return _p.CardBorder; } }
            public override Color MenuItemBorder { get { return Color.Transparent; } }
            public override Color MenuItemSelected { get { return _p.Accent; } }
        }
    }

    /// <summary>
    /// Non-activating translucent Apple HUD toast pill near cursor (auto fades out smoothly in ~0.9s).
    /// Used for silent OCR copy feedback and pixel color picker copy feedback.
    /// </summary>
    public sealed class AppleHudToast : Form
    {
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WM_NCHITTEST = 0x0084;
        private static readonly IntPtr HTTRANSPARENT = new IntPtr(-1);

        private readonly string _text;
        private readonly Color? _swatch;
        private readonly Timer _timer;
        private int _tickCount;

        private AppleHudToast(string text, Color? swatch, Point anchorScreen)
        {
            _text = text ?? "";
            _swatch = swatch;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(27, 31, 39);
            Opacity = 0.94;

            float dpi = AppleTheme.GetDpiScale(this);
            using (Font f = AppleTheme.CreateFont(9.5f, FontStyle.Regular))
            {
                Size sz = TextRenderer.MeasureText(_text, f);
                int padX = AppleTheme.S(16, dpi);
                int padY = AppleTheme.S(9, dpi);
                int swatchExtra = _swatch.HasValue ? AppleTheme.S(18, dpi) : 0;
                int w = sz.Width + padX * 2 + swatchExtra;
                int h = Math.Max(AppleTheme.S(34, dpi), sz.Height + padY * 2);
                Size = new Size(w, h);
            }

            // Rounded region
            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(new RectangleF(0, 0, Width, Height), Height * 0.5f))
            {
                Region = new Region(gp);
            }

            Screen scr = Screen.FromPoint(anchorScreen);
            Rectangle wa = scr.WorkingArea;
            int px = anchorScreen.X + 16;
            int py = anchorScreen.Y + 18;
            if (px + Width > wa.Right - 8) px = wa.Right - Width - 8;
            if (py + Height > wa.Bottom - 8) py = anchorScreen.Y - Height - 14;
            if (px < wa.Left + 8) px = wa.Left + 8;
            if (py < wa.Top + 8) py = wa.Top + 8;
            Location = new Point(px, py);

            _timer = new Timer();
            _timer.Interval = 30;
            _timer.Tick += delegate
            {
                _tickCount++;
                // Hold 660ms (22 ticks), fade out over 270ms (9 ticks)
                if (_tickCount > 22)
                {
                    double nextOp = Opacity - 0.11;
                    if (nextOp <= 0.04)
                    {
                        _timer.Stop();
                        Close();
                        Dispose();
                        return;
                    }
                    Opacity = nextOp;
                }
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TRANSPARENT;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                m.Result = HTTRANSPARENT;
                return;
            }
            base.WndProc(ref m);
        }

        /// <summary>
        /// Automated verification helper ensuring the HUD toast never steals focus and stays click-through.
        /// </summary>
        public static bool VerifyNonActivatingClickThroughStyle()
        {
            using (AppleHudToast probe = new AppleHudToast("test", null, new Point(0, 0)))
            {
                int ex = probe.CreateParams.ExStyle;
                int req = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TRANSPARENT;
                return probe.ShowWithoutActivation && ((ex & req) == req);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _timer.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            float dpi = AppleTheme.GetDpiScale(this);

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(r, r.Height * 0.5f))
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(27, 31, 39)))
            using (Pen bd = new Pen(Color.FromArgb(56, 255, 255, 255), 1f))
            {
                g.FillPath(bg, gp);
                g.DrawPath(bd, gp);
            }

            int textX = AppleTheme.S(14, dpi);
            if (_swatch.HasValue)
            {
                int sw = AppleTheme.S(12, dpi);
                int sy = (Height - sw) / 2;
                using (SolidBrush sb = new SolidBrush(_swatch.Value))
                using (Pen sp = new Pen(Color.FromArgb(160, 255, 255, 255), 1f))
                {
                    g.FillEllipse(sb, textX, sy, sw, sw);
                    g.DrawEllipse(sp, textX, sy, sw, sw);
                }
                textX += sw + AppleTheme.S(8, dpi);
            }

            using (Font f = AppleTheme.CreateFont(9.5f, FontStyle.Regular))
            {
                Rectangle tr = new Rectangle(textX, 0, Width - textX - AppleTheme.S(10, dpi), Height);
                AppleTheme.DrawCaption(g, _text, f, tr, Color.FromArgb(248, 249, 251), StringAlignment.Near);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _timer != null)
            {
                _timer.Stop();
                _timer.Dispose();
            }
            base.Dispose(disposing);
        }

        public static void ShowNear(string text, Point screenPos, Color? swatch = null)
        {
            try
            {
                AppleHudToast toast = new AppleHudToast(text, swatch, screenPos);
                toast.Show();
            }
            catch { }
        }
    }
}
