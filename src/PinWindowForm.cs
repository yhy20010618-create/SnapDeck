using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace TableClipImg
{
    public static class PinTextCardRenderer
    {
        public static Bitmap RenderTextCard(string text, bool isDark, float dpiScale = 1f)
        {
            string clean = (text ?? "").Replace("\r\n", "\n").TrimEnd();
            if (clean.Length == 0) clean = " ";
            if (clean.Length > 4000) clean = clean.Substring(0, 4000) + "\n…";

            ApplePalette pal = ApplePalette.Create(isDark);
            int padX = AppleTheme.S(22, dpiScale), padY = AppleTheme.S(18, dpiScale);
            int maxW = AppleTheme.S(520, dpiScale), maxH = AppleTheme.S(680, dpiScale);

            using (Font f = AppleTheme.CreateFont(11f, FontStyle.Regular))
            {
                Size measured = TextRenderer.MeasureText(clean, f, new Size(maxW, maxH), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.Left);
                int cardW = Math.Max(AppleTheme.S(200, dpiScale), Math.Min(maxW + padX * 2, measured.Width + padX * 2 + AppleTheme.S(8, dpiScale)));
                int cardH = Math.Max(AppleTheme.S(64, dpiScale), Math.Min(maxH, measured.Height + padY * 2 + AppleTheme.S(6, dpiScale)));

                Bitmap bmp = new Bitmap(cardW, cardH, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(bmp))
                using (SolidBrush accent = new SolidBrush(Color.FromArgb(200, pal.Accent)))
                using (SolidBrush tb = new SolidBrush(pal.TextPrimary))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    g.Clear(pal.CardBg);
                    g.FillRectangle(accent, 0, 0, cardW, Math.Max(2, AppleTheme.S(3, dpiScale)));
                    g.DrawString(clean, f, tb, new RectangleF(padX, padY + AppleTheme.S(2, dpiScale), cardW - padX * 2, cardH - padY * 2));
                }
                return bmp;
            }
        }
    }

    public sealed class PinWindowForm : Form, IThemedWindow
    {
        private const int CS_DROPSHADOW = 0x00020000;
        private Bitmap _image;
        private ApplePalette _pal;
        private readonly Action<Bitmap> _onCopyImage;
        private readonly Action<Bitmap, Rectangle> _onRequestOcr;
        private readonly Action _onCloseAll;
        private double _zoom = 1.0;
        private bool _showBorderAndShadow = true, _isDragging;
        private Point _dragStartMouse, _dragStartLoc;
        private string _hudBadgeText;
        private readonly Timer _hudBadgeTimer;
        private ToolStripMenuItem _miBorder, _miTopMost;
        private Font _menuFont;
        private bool _menuDark;

        public PinWindowForm(Bitmap image, Point? initialLocation, Action<Bitmap> onCopyImage, Action<Bitmap, Rectangle> onRequestOcr, Action onCloseAll)
        {
            _image = (Bitmap)image.Clone();
            _pal = AppleTheme.CurrentPalette();
            _onCopyImage = onCopyImage; _onRequestOcr = onRequestOcr; _onCloseAll = onCloseAll;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = DoubleBuffered = KeyPreview = true;
            BackColor = Color.White;
            Cursor = Cursors.SizeAll;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            Point anchor = initialLocation ?? Cursor.Position;
            Rectangle wa = Screen.FromPoint(anchor).WorkingArea;
            if (_image.Width > wa.Width * 0.85 || _image.Height > wa.Height * 0.85)
                _zoom = Math.Max(0.20, Math.Min((wa.Width * 0.80) / _image.Width, (wa.Height * 0.80) / _image.Height));

            int initW = Math.Max(40, (int)Math.Round(_image.Width * _zoom)) + 2;
            int initH = Math.Max(40, (int)Math.Round(_image.Height * _zoom)) + 2;
            Size = new Size(initW, initH);
            int lx = initialLocation.HasValue ? initialLocation.Value.X : (anchor.X - initW / 2);
            int ly = initialLocation.HasValue ? initialLocation.Value.Y : (anchor.Y - initH / 2);
            Location = new Point(Math.Max(wa.Left + 6, Math.Min(wa.Right - initW - 6, lx)), Math.Max(wa.Top + 6, Math.Min(wa.Bottom - initH - 6, ly)));

            _hudBadgeTimer = new Timer { Interval = 650 };
            _hudBadgeTimer.Tick += delegate { _hudBadgeTimer.Stop(); _hudBadgeText = null; Invalidate(); };
            // Build the menu items and their font only if the user opens the menu.
            ContextMenuStrip = new ContextMenuStrip { ShowImageMargin = true };
            ContextMenuStrip.Opening += OnMenuOpening;
        }

        protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; if (_showBorderAndShadow) cp.ClassStyle |= CS_DROPSHADOW; return cp; } }
        void IThemedWindow.ApplyTheme(bool dark)
        {
            if (_pal.IsDark == dark) return;
            _pal = ApplePalette.Create(dark);
            AppleTheme.ApplyWindowChrome(this, dark);
            if (_menuFont != null)
            {
                _menuDark = dark;
                ContextMenuStrip.Renderer = new AppleMenuRenderer(_pal);
            }
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); AppleTheme.ApplyWindowChrome(this, _pal.IsDark); }

        private void OnMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            var menu = (ContextMenuStrip)sender;
            bool dark = AppleTheme.IsDarkMode();
            if (_menuFont == null || dark != _menuDark)
            {
                _menuDark = dark;
                menu.Renderer = new AppleMenuRenderer(ApplePalette.Create(dark));
            }
            if (_menuFont != null) return;
            _menuFont = AppleTheme.CreateFont(10f, FontStyle.Regular);
            menu.Font = _menuFont;
            _miBorder = new ToolStripMenuItem("显示边框与阴影", null, delegate { _showBorderAndShadow = !_showBorderAndShadow; _miBorder.Checked = _showBorderAndShadow; Invalidate(); }) { Checked = _showBorderAndShadow };
            _miTopMost = new ToolStripMenuItem("窗口置顶", null, delegate { TopMost = !TopMost; _miTopMost.Checked = TopMost; }) { Checked = TopMost };
            menu.Items.AddRange(new ToolStripItem[]
            {
                new ToolStripMenuItem("复制图片", null, delegate { CopyCurrentImage(); }) { ShortcutKeyDisplayString = "Ctrl+C", Tag = VectorIcon.Copy },
                new ToolStripMenuItem("另存为 PNG…", null, delegate { SaveCurrentImage(); }) { ShortcutKeyDisplayString = "Ctrl+S", Tag = VectorIcon.Save },
                new ToolStripMenuItem("识别文字 OCR", null, delegate { if (_onRequestOcr != null && _image != null) _onRequestOcr((Bitmap)_image.Clone(), Bounds); }) { Tag = VectorIcon.Ocr },
                new ToolStripMenuItem("二次标注", null, delegate { LaunchSecondaryAnnotation(); }) { Tag = VectorIcon.Edit },
                new ToolStripSeparator(), _miBorder, _miTopMost, new ToolStripSeparator(),
                new ToolStripMenuItem("关闭贴图", null, delegate { Close(); }) { ShortcutKeyDisplayString = "Esc" },
                new ToolStripMenuItem("关闭全部贴图", null, delegate { if (_onCloseAll != null) _onCloseAll(); })
            });
            AppleMenuRenderer.SpaceItems(menu.Items, AppleTheme.GetDpiScale(this));
            e.Cancel = false; // WinForms initially cancels opening an empty menu.
        }

        private bool TryCopyCurrentImage()
        {
            try
            {
                if (_onCopyImage != null) { _onCopyImage(_image); return true; }
                uint seq;
                return NativeClipboard.WriteStandaloneImageClipboard(Handle, _image, out seq);
            }
            catch (Exception ex) { AppLogger.Log("Pin copy failed: " + ex.Message); return false; }
        }

        private void CopyCurrentImage()
        {
            if (_image != null) ShowHudBadge(TryCopyCurrentImage() ? "已复制" : "复制失败，请重试");
        }

        private void SaveCurrentImage()
        {
            if (_image == null) return;
            bool wasTop = TopMost; TopMost = false;
            try
            {
                using (SaveFileDialog sfd = new SaveFileDialog { Title = "保存贴图 - SnapDeck", Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg", FileName = string.Format("SnapDeck_Pin_{0:yyyyMMdd_HHmmss}.png", DateTime.Now) })
                {
                    if (sfd.ShowDialog(this) == DialogResult.OK && !IsDisposed && _image != null)
                    {
                        _image.Save(sfd.FileName, sfd.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? ImageFormat.Jpeg : ImageFormat.Png);
                        ShowHudBadge("已保存");
                    }
                }
            }
            catch (Exception ex) { AppLogger.Log("Pin save failed: " + ex.Message); ShowHudBadge("保存失败，请重试"); }
            finally { if (!IsDisposed) TopMost = wasTop; }
        }

        private void LaunchSecondaryAnnotation()
        {
            if (_image == null) return;
            bool wasTop = TopMost; Visible = false;
            try
            {
                bool pinReq;
                Bitmap edited = CaptureOverlayForm.EditBitmapDialog(_image, false, out pinReq);
                if (edited != null)
                {
                    if (IsDisposed || Disposing) { edited.Dispose(); return; }
                    Bitmap old = _image; _image = edited; if (old != null) old.Dispose();
                    ShowHudBadge(_onCopyImage == null || TryCopyCurrentImage() ? "标注已更新" : "标注已更新，复制失败");
                }
            }
            finally { if (!IsDisposed && !Disposing) { TopMost = wasTop; Visible = true; Activate(); } }
        }

        private void ShowHudBadge(string text) { if (IsDisposed || Disposing) return; _hudBadgeText = text; _hudBadgeTimer.Stop(); _hudBadgeTimer.Start(); Invalidate(); }

        protected override void OnActivated(EventArgs e) { base.OnActivated(e); Invalidate(); }
        protected override void OnDeactivate(EventArgs e) { _isDragging = false; base.OnDeactivate(e); Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) _isDragging = false;
            base.OnMouseCaptureChanged(e);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if ((m.Msg != 0x007e && m.Msg != 0x02e0) || IsDisposed || Disposing) return; // display or DPI changed
            _isDragging = false;
            Rectangle wa = Screen.FromRectangle(Bounds).WorkingArea;
            Rectangle visible = Rectangle.Intersect(wa, Bounds);
            if (wa.Width > 0 && wa.Height > 0 && (visible.Width < 40 || visible.Height < 40))
                Location = new Point(Math.Max(wa.Left + 6, Math.Min(wa.Right - Width - 6, Left)),
                                     Math.Max(wa.Top + 6, Math.Min(wa.Bottom - Height - 6, Top)));
        }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { _isDragging = true; _dragStartMouse = Cursor.Position; _dragStartLoc = Location; } }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (_isDragging) { Point c = Cursor.Position; Location = new Point(_dragStartLoc.X + c.X - _dragStartMouse.X, _dragStartLoc.Y + c.Y - _dragStartMouse.Y); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _isDragging = false; }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (e.Button == MouseButtons.Left) Close(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_image == null || e.Delta == 0) return;
            if ((ModifierKeys & Keys.Control) != 0)
            {
                Opacity = Math.Max(0.20, Math.Min(1.0, Opacity + (e.Delta > 0 ? 0.10 : -0.10)));
                ShowHudBadge(string.Format("透明度 {0}%", (int)Math.Round(Opacity * 100)));
                return;
            }
            double nextZoom = Math.Max(0.20, Math.Min(5.0, _zoom * (e.Delta > 0 ? 1.10 : (1.0 / 1.10))));
            if (Math.Abs(nextZoom - _zoom) < 0.001) return;
            double ratio = nextZoom / _zoom; _zoom = nextZoom;
            Bounds = new Rectangle((int)Math.Round(Left + e.X - e.X * ratio), (int)Math.Round(Top + e.Y - e.Y * ratio),
                Math.Max(40, (int)Math.Round(_image.Width * _zoom)) + 2, Math.Max(40, (int)Math.Round(_image.Height * _zoom)) + 2);
            ShowHudBadge(string.Format("{0}%", (int)Math.Round(_zoom * 100)));
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { e.Handled = true; Close(); return; }
            if (e.Control && e.KeyCode == Keys.C) { e.Handled = true; CopyCurrentImage(); return; }
            if (e.Control && e.KeyCode == Keys.S) { e.Handled = true; SaveCurrentImage(); return; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            int pad = _showBorderAndShadow ? 1 : 0;
            Rectangle imgRect = new Rectangle(pad, pad, Width - pad * 2, Height - pad * 2);
            if (_image != null && imgRect.Width > 0 && imgRect.Height > 0) g.DrawImage(_image, imgRect);

            if (_showBorderAndShadow)
            {
                Color bc = Focused ? Color.FromArgb(200, _pal.Accent) : Color.FromArgb(115, _pal.IsDark ? 255 : 60, _pal.IsDark ? 255 : 60, _pal.IsDark ? 255 : 68);
                using (Pen p = new Pen(bc, 1f)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            }
            if (!string.IsNullOrEmpty(_hudBadgeText))
            {
                float dpi = AppleTheme.GetDpiScale(this);
                using (Font f = AppleTheme.CreateFont(9.5f, FontStyle.Bold))
                {
                    Size sz = TextRenderer.MeasureText(_hudBadgeText, f);
                    int bw = Math.Min(Width - 4, sz.Width + AppleTheme.S(18, dpi)), bh = AppleTheme.S(27, dpi);
                    if (bw < sz.Width || Height < bh + 8) return;
                    RectangleF pill = new RectangleF(Math.Max(2, Width - bw - AppleTheme.S(8, dpi)), Math.Min(Height - bh - 2, AppleTheme.S(8, dpi)), bw, bh);
                    using (GraphicsPath gp = AppleTheme.BuildRoundedRect(pill, bh * 0.5f))
                    using (SolidBrush bg = new SolidBrush(Color.FromArgb(230, 26, 30, 39))) g.FillPath(bg, gp);
                    AppleTheme.DrawCaption(g, _hudBadgeText, f, pill, Color.White);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ContextMenuStrip menu = ContextMenuStrip;
                if (menu != null)
                {
                    ContextMenuStrip = null;
                    menu.Dispose();
                }
                if (_menuFont != null) { _menuFont.Dispose(); _menuFont = null; }
                if (_hudBadgeTimer != null) { _hudBadgeTimer.Stop(); _hudBadgeTimer.Dispose(); }
                if (_image != null) { _image.Dispose(); _image = null; }
            }
            base.Dispose(disposing);
        }
    }
}
