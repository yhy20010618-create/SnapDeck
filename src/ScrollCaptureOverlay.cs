using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TableClipImg
{
    public enum ScrollFinishAction
    {
        Cancelled,
        CopyToClipboard,
        SavePng,
        Pin,
        Annotate,
        Ocr
    }

    public enum ScrollCaptureState
    {
        Scrolling,
        ManualScrolling,
        Paused,
        ReachedBottom,
        ReachedMaxHeight
    }

    public sealed class ScrollCaptureOutcome : IDisposable
    {
        public ScrollFinishAction Action;
        public Bitmap Image;

        public void Dispose()
        {
            if (Image != null)
            {
                Image.Dispose();
                Image = null;
            }
        }
    }

    /// <summary>
    /// Click-through hollow Apple-blue frame placed 5px OUTSIDE the capture region
    /// A physical window region keeps the capture rectangle out of the compositor.
    /// </summary>
    internal sealed class HollowRegionFrameForm : Form
    {
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int BorderPad = 5;

        public HollowRegionFrameForm(Rectangle captureScreenRect)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(0, 122, 255);
            Bounds = new Rectangle(
                captureScreenRect.X - BorderPad,
                captureScreenRect.Y - BorderPad,
                captureScreenRect.Width + BorderPad * 2,
                captureScreenRect.Height + BorderPad * 2);
            // Do not paint a chroma-key surface over the document. A remote desktop
            // or compositor can sample that surface even when the key is transparent.
            Region = CreateBorderRegion(captureScreenRect.Size);
        }

        internal static Region CreateBorderRegion(Size selection)
        {
            var r = new Region(new Rectangle(1, 1, selection.Width + 2 * BorderPad - 2, selection.Height + 2 * BorderPad - 2));
            r.Exclude(new Rectangle(3, 3, selection.Width + 2 * BorderPad - 6, selection.Height + 2 * BorderPad - 6));
            return r;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { Win32Native.SetWindowDisplayAffinity(Handle, Win32Native.WDA_EXCLUDEFROMCAPTURE); } catch { }
        }

    }

    /// <summary>
    /// Lightweight non-activating, click-through dark pill tooltip matching CaptureOverlayForm's tooltip style.
    /// Excluded from screen capture via WDA_EXCLUDEFROMCAPTURE so it can never leak into stitched frames.
    /// </summary>
    internal sealed class AppleFloatingTooltipForm : Form
    {
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WM_NCHITTEST = 0x0084;
        private static readonly IntPtr HTTRANSPARENT = new IntPtr(-1);

        private string _text = "";
        private float _dpi = 1f;
        private Font _font;

        public AppleFloatingTooltipForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(28, 28, 32);
            Opacity = 0.94;
            _font = AppleTheme.CreateFont(9.5f, FontStyle.Regular);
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

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { Win32Native.SetWindowDisplayAffinity(Handle, Win32Native.WDA_EXCLUDEFROMCAPTURE); } catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST) { m.Result = HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }

        public void ShowForButton(string text, Rectangle buttonScreenRect, Rectangle workArea, float dpi)
        {
            if (IsDisposed || string.IsNullOrEmpty(text)) { HideTooltip(); return; }
            _text = text;
            _dpi = dpi;

            Size sz = TextRenderer.MeasureText(text, _font);
            int w = sz.Width + AppleTheme.S(12, dpi);
            int h = Math.Max(AppleTheme.S(26, dpi), sz.Height + AppleTheme.S(6, dpi));

            int tx = buttonScreenRect.X + (buttonScreenRect.Width - w) / 2;
            tx = Math.Max(workArea.Left + 6, Math.Min(workArea.Right - w - 6, tx));
            int gap = AppleTheme.S(6, dpi);
            int ty = buttonScreenRect.Top - h - gap;
            if (ty < workArea.Top + 4) ty = buttonScreenRect.Bottom + gap;
            ty = Math.Max(workArea.Top + 4, Math.Min(workArea.Bottom - h - 4, ty));

            if (Width != w || Height != h)
            {
                Size = new Size(w, h);
                using (GraphicsPath gp = AppleTheme.BuildRoundedRect(new RectangleF(0, 0, w, h), 9f * dpi))
                {
                    Region old = Region;
                    Region = new Region(gp);
                    if (old != null) old.Dispose();
                }
            }
            Location = new Point(tx, ty);
            if (!Visible) Show();
            Invalidate();
        }

        public void HideTooltip()
        {
            if (!IsDisposed && Visible) Hide();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(r, 9f * _dpi))
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(28, 28, 32)))
            using (Pen bd = new Pen(Color.FromArgb(42, 255, 255, 255), 1f))
            {
                g.FillPath(bg, gp);
                g.DrawPath(bd, gp);
            }
            TextRenderer.DrawText(g, _text, _font, ClientRectangle, Color.FromArgb(245, 245, 247),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _font != null) { _font.Dispose(); _font = null; }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Compact Apple HIG side live-preview panel placed cleanly outside the capture region (SnapDeck v3.3.9).
    /// - Strictly non-activating (WS_EX_NOACTIVATE + MA_NOACTIVATE) and capture-excluded (WDA_EXCLUDEFROMCAPTURE).
    /// - Displays full stitched image when fitting, or automatically tail-anchors to the newest bottom slice
    ///   with a soft top fade gradient and minimalist macOS scroll indicator when taller than the viewport.
    /// - Hovering never pauses scrolling or steals focus; zero large intermediate bitmap copies.
    /// </summary>
    internal sealed class ScrollPreviewPanelForm : Form, IThemedWindow
    {
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private ApplePalette _pal;
        private readonly bool _headlessTestMode;
        private float _dpi;
        private Font _fontTitle;
        private Font _fontMeta;
        private StringFormat _sfLeftMid;
        private StringFormat _sfRightMid;

        private Bitmap _previewBmp;
        private int _docW;
        private int _docH;
        private bool _isClippedToBottom;
        private double _visibleFraction = 1.0;
        private ScrollCaptureState _state = ScrollCaptureState.Scrolling;
        private bool _displayAffinityApplied;

        public bool IsClippedToBottom { get { return _isClippedToBottom; } }
        public double VisibleFraction { get { return _visibleFraction; } }
        public Size LastDocSize { get { return new Size(_docW, _docH); } }
        public Size PreviewBitmapSize { get { return _previewBmp != null ? _previewBmp.Size : Size.Empty; } }
        public bool DisplayAffinityApplied { get { return _displayAffinityApplied; } }

        public ScrollPreviewPanelForm(Rectangle bounds, ApplePalette palette, float dpi, bool headlessTestMode)
        {
            _pal = palette ?? AppleTheme.CurrentPalette();
            _dpi = dpi <= 0f ? 1f : dpi;
            _headlessTestMode = headlessTestMode;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = !headlessTestMode;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(255, _pal.ToolbarBg.R, _pal.ToolbarBg.G, _pal.ToolbarBg.B);
            Bounds = bounds;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

            _fontTitle = AppleTheme.CreateFont(9f, FontStyle.Bold);
            _fontMeta = new Font("Segoe UI Semibold", 9f);
            _sfLeftMid = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.None };
            _sfRightMid = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.None };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                if (!_headlessTestMode) cp.ExStyle |= WS_EX_TOPMOST;
                return cp;
            }
        }

        void IThemedWindow.ApplyTheme(bool dark)
        {
            if (_pal.IsDark == dark) return;
            _pal = ApplePalette.Create(dark);
            BackColor = Color.FromArgb(255, _pal.ToolbarBg);
            AppleTheme.ApplyWindowChrome(this, dark);
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppleTheme.ApplyWindowChrome(this, _pal.IsDark);
            try
            {
                _displayAffinityApplied = Win32Native.SetWindowDisplayAffinity(Handle, Win32Native.WDA_EXCLUDEFROMCAPTURE);
            }
            catch { _displayAffinityApplied = false; }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Win32Native.WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(Win32Native.MA_NOACTIVATE);
                return;
            }
            base.WndProc(ref m);
        }

        public Size GetImageViewportPixelSize()
        {
            int pad = AppleTheme.S(8, _dpi);
            int headerH = AppleTheme.S(30, _dpi);
            int vw = Math.Max(16, Width - pad * 2);
            int vh = Math.Max(16, Height - headerH - pad * 2);
            return new Size(vw, vh);
        }

        public void SetPreviewContent(Bitmap newBitmapOwned, int docW, int docH, bool isClippedToBottom, double visibleFraction, ScrollCaptureState state)
        {
            Bitmap old = _previewBmp;
            _previewBmp = newBitmapOwned;
            _docW = docW;
            _docH = docH;
            _isClippedToBottom = isClippedToBottom;
            _visibleFraction = visibleFraction;
            _state = state;
            if (old != null && !ReferenceEquals(old, newBitmapOwned)) old.Dispose();
            if (!IsDisposed && Visible) Invalidate();
        }

        public void SetStateOnly(ScrollCaptureState state)
        {
            if (_state == state) return;
            _state = state;
            if (!IsDisposed && Visible) Invalidate();
        }

        public bool VerifyNonActivatingStyle()
        {
            int ex = CreateParams.ExStyle;
            return ShowWithoutActivation && ((ex & (WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW)) == (WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            RenderPreviewCardSurface(
                e.Graphics, new RectangleF(0, 0, Width, Height), _dpi, _pal,
                _fontTitle, _fontMeta, _sfLeftMid, _sfRightMid,
                _previewBmp, _docW, _docH, _isClippedToBottom, _visibleFraction, _state, false);
        }

        internal static void RenderPreviewCardSurface(
            Graphics g, RectangleF cardRect, float dpi, ApplePalette pal,
            Font fontTitle, Font fontMeta, StringFormat sfLeftMid, StringFormat sfRightMid,
            Bitmap previewBmp, int docW, int docH, bool isClippedToBottom, double visibleFraction,
            ScrollCaptureState state, bool drawOuterShadow)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float rad = 15f * dpi;
            if (drawOuterShadow) AppleTheme.DrawSoftShadow(g, cardRect, rad, 4, 3f);

            RectangleF frame = new RectangleF(cardRect.X + 0.5f, cardRect.Y + 0.5f, cardRect.Width - 1f, cardRect.Height - 1f);
            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(frame, rad))
            using (SolidBrush bg = new SolidBrush(pal.ToolbarBg))
            using (Pen bd = new Pen(pal.ToolbarBorder, 1f))
            {
                g.FillPath(bg, gp);
                g.DrawPath(bd, gp);
            }

            // 1. Compact Apple header: status dot + title on left, W×H dimensions on right
            float headerH = 30f * dpi;
            float padX = 9f * dpi;
            float midY = cardRect.Y + headerH * 0.5f;
            float dotD = 6.5f * dpi;
            Color dotColor = state == ScrollCaptureState.Scrolling ? pal.Success
                           : (state == ScrollCaptureState.ManualScrolling || state == ScrollCaptureState.ReachedBottom ? pal.Accent : pal.Warning);

            using (SolidBrush dotBr = new SolidBrush(dotColor))
                g.FillEllipse(dotBr, cardRect.X + padX, midY - dotD * 0.5f, dotD, dotD);

            bool compactHeader = cardRect.Width < 174f * dpi;
            string titleText = compactHeader ? "预览" : "实时预览";
            string dimText = (docW > 0 && docH > 0) ? string.Format("{0}×{1}", docW, docH) : "";

            float titleX = cardRect.X + padX + dotD + 5.5f * dpi;
            float titleW = (compactHeader ? 35f : 59f) * dpi;
            using (SolidBrush priBr = new SolidBrush(pal.TextPrimary))
            using (SolidBrush secBr = new SolidBrush(pal.TextSecondary))
            {
                g.DrawString(titleText, fontTitle, priBr, new RectangleF(titleX, cardRect.Y, titleW, headerH), sfLeftMid);
                if (!string.IsNullOrEmpty(dimText))
                {
                    float metaX = titleX + titleW + 2f * dpi;
                    float metaW = cardRect.Right - padX - metaX;
                    if (metaW >= g.MeasureString(dimText, fontMeta, 400, sfRightMid).Width)
                        g.DrawString(dimText, fontMeta, secBr, new RectangleF(metaX, cardRect.Y, metaW, headerH), sfRightMid);
                }
            }

            using (Pen divPen = new Pen(pal.Divider, 1f))
                g.DrawLine(divPen, cardRect.X + 8f * dpi, cardRect.Y + headerH, cardRect.Right - 8f * dpi, cardRect.Y + headerH);

            // 2. Inner preview viewport
            float pad = 8f * dpi;
            RectangleF viewRect = new RectangleF(
                cardRect.X + pad,
                cardRect.Y + headerH + pad,
                Math.Max(12f, cardRect.Width - pad * 2f),
                Math.Max(12f, cardRect.Height - headerH - pad * 2f));
            float viewRad = 6f * dpi;

            using (GraphicsPath vgp = AppleTheme.BuildRoundedRect(viewRect, viewRad))
            {
                using (SolidBrush vbg = new SolidBrush(pal.WindowBg))
                    g.FillPath(vbg, vgp);

                GraphicsState clipSt = g.Save();
                g.SetClip(vgp);

                if (previewBmp != null && previewBmp.Width > 0 && previewBmp.Height > 0)
                {
                    float drawW, drawH, drawX, drawY;
                    if (isClippedToBottom)
                    {
                        drawW = viewRect.Width;
                        drawH = viewRect.Height;
                        drawX = viewRect.X;
                        drawY = viewRect.Y;
                    }
                    else
                    {
                        float sx = viewRect.Width / previewBmp.Width;
                        float sy = viewRect.Height / previewBmp.Height;
                        float sc = Math.Min(1f, Math.Min(sx, sy));
                        if (Math.Abs(previewBmp.Width - viewRect.Width) <= 2f && previewBmp.Height <= viewRect.Height + 1f)
                            sc = 1f;
                        drawW = Math.Min(viewRect.Width, previewBmp.Width * sc);
                        drawH = Math.Min(viewRect.Height, previewBmp.Height * sc);
                        drawX = viewRect.X + (viewRect.Width - drawW) * 0.5f;
                        drawY = viewRect.Y;
                    }

                    InterpolationMode oldInterp = g.InterpolationMode;
                    PixelOffsetMode oldPix = g.PixelOffsetMode;
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(previewBmp, new RectangleF(drawX, drawY, drawW, drawH));
                    g.InterpolationMode = oldInterp;
                    g.PixelOffsetMode = oldPix;

                    if (isClippedToBottom)
                    {
                        // Soft top fade gradient hinting additional captured content above
                        float fadeH = Math.Min(26f * dpi, viewRect.Height * 0.14f);
                        RectangleF fadeRect = new RectangleF(viewRect.X, viewRect.Y, viewRect.Width, fadeH);
                        using (LinearGradientBrush fadeBr = new LinearGradientBrush(
                            new PointF(fadeRect.X, fadeRect.Top),
                            new PointF(fadeRect.X, fadeRect.Bottom),
                            Color.FromArgb(pal.IsDark ? 175 : 155, pal.WindowBg),
                            Color.FromArgb(0, pal.WindowBg)))
                        {
                            g.FillRectangle(fadeBr, fadeRect);
                        }

                        // Minimalist macOS overlay scroll-position indicator anchored cleanly to bottom
                        float trackW = Math.Max(3f, 3.5f * dpi);
                        float trackPad = 4f * dpi;
                        float trackX = viewRect.Right - trackW - 3f * dpi;
                        float trackY = viewRect.Top + trackPad;
                        float trackH = Math.Max(20f, viewRect.Height - trackPad * 2f);
                        RectangleF trackR = new RectangleF(trackX, trackY, trackW, trackH);
                        using (GraphicsPath tgp = AppleTheme.BuildRoundedRect(trackR, trackW * 0.5f))
                        using (SolidBrush tbr = new SolidBrush(Color.FromArgb(pal.IsDark ? 45 : 26, pal.TextPrimary)))
                            g.FillPath(tbr, tgp);

                        double frac = Math.Max(0.06, Math.Min(0.92, visibleFraction));
                        float thumbH = Math.Max(18f * dpi, (float)(trackH * frac));
                        RectangleF thumbR = new RectangleF(trackX, trackY + trackH - thumbH, trackW, thumbH);
                        Color thumbCol = state == ScrollCaptureState.Scrolling
                            ? Color.FromArgb(200, pal.Accent)
                            : Color.FromArgb(pal.IsDark ? 175 : 140, pal.TextSecondary);
                        using (GraphicsPath thgp = AppleTheme.BuildRoundedRect(thumbR, trackW * 0.5f))
                        using (SolidBrush thbr = new SolidBrush(thumbCol))
                            g.FillPath(thbr, thgp);
                    }
                }

                g.Restore(clipSt);

                using (Pen vbd = new Pen(pal.CardBorder, 1f))
                    g.DrawPath(vbd, vgp);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_previewBmp != null) { _previewBmp.Dispose(); _previewBmp = null; }
                if (_fontTitle != null) { _fontTitle.Dispose(); _fontTitle = null; }
                if (_fontMeta != null) { _fontMeta.Dispose(); _fontMeta = null; }
                if (_sfLeftMid != null) { _sfLeftMid.Dispose(); _sfLeftMid = null; }
                if (_sfRightMid != null) { _sfRightMid.Dispose(); _sfRightMid = null; }
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class ScrollBarButtonSpec
    {
        public string Id;
        public string Tooltip;
        public string Label;
        public VectorIcon Icon;
        public bool IsPrimaryAccent;
        public bool IsTogglePill;
        public bool IsDangerHover;
        public bool IsSeparatorAfter;
        public RectangleF Bounds;
    }

    /// <summary>
    /// Compact Apple HIG floating capsule toolbar + live side preview panel for scrolling long screenshots (SnapDeck v3.3.9).
    /// - Aligned 1:1 with CaptureOverlayForm's toolbar language (light/dark auto, crisp vector icons,
    ///   prominent rightmost Apple-Blue Confirm/Copy button for instant 1-click copy).
    /// - Strictly non-activating (WS_EX_NOACTIVATE + WM_MOUSEACTIVATE=MA_NOACTIVATE) and capture-excluded
    ///   (WDA_EXCLUDEFROMCAPTURE) so clicking or hovering never steals target focus or leaks into frames.
    /// - Hovering either the toolbar or the side preview panel NEVER pauses scrolling: wheel pulses are delivered
    ///   directly to the target window via PostMessage(WM_MOUSEWHEEL) when cursor is outside the capture rect.
    /// - Explicit Pause / Resume state machine: ReachedBottom keeps Resume &amp; all export actions live.
    /// </summary>
    public sealed class ScrollCaptureOverlay : Form, IThemedWindow
    {
        private const int WM_INPUT = 0x00FF;
        private const int WM_HOTKEY = 0x0312;
        public const int HOTKEY_SCROLL_FINISH = 0x5901;
        public const int HOTKEY_SCROLL_CANCEL = 0x5902;
        public const int HOTKEY_SCROLL_COPY = 0x5903;
        public const int HOTKEY_SCROLL_SAVE = 0x5904;

        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_NOREPEAT = 0x4000;
        private const uint VK_RETURN = 0x0D;
        private const uint VK_ESCAPE = 0x1B;
        private const uint VK_C = 0x43;
        private const uint VK_S = 0x53;

        private const uint RIM_TYPEMOUSE = 0;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RIDEV_REMOVE = 0x00000001;
        private const ushort RI_MOUSE_WHEEL = 0x0400;
        private const uint INPUT_MOUSE = 0;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;
        private const uint SNAPDECK_SCROLL_EXTRA = 0x53445343u; // 'SDSC'
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWMOUSE
        {
            public ushort usFlags;
            public ushort usPadding;
            public ushort usButtonFlags;
            public ushort usButtonData;
            public uint ulRawButtons;
            public int lLastX;
            public int lLastY;
            public uint ulExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTMOUSEPACKET
        {
            public RAWINPUTHEADER Header;
            public RAWMOUSE Mouse;
            public long Pad0;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct MOUSEINPUT_WRAPPER
        {
            [FieldOffset(0)] public uint type;
            [FieldOffset(8)] public int dx;
            [FieldOffset(12)] public int dy;
            [FieldOffset(16)] public uint mouseData;
            [FieldOffset(20)] public uint dwFlags;
            [FieldOffset(24)] public uint time;
            [FieldOffset(32)] public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, out RAWINPUTMOUSEPACKET pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, [In] MOUSEINPUT_WRAPPER[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        private readonly Rectangle _captureRect;
        private readonly ScrollCaptureEngine _engine = new ScrollCaptureEngine();
        private readonly HollowRegionFrameForm _frameForm;
        private readonly AppleFloatingTooltipForm _tooltipForm;
        private readonly ScrollPreviewPanelForm _previewForm;
        private ApplePalette _pal;
        private readonly bool _headlessTestMode;

        private readonly Timer _startupTimer;
        private readonly Timer _autoScrollTimer;
        private readonly Timer _settleTimer;
        private readonly Timer _manualCaptureDebounce;
        private readonly Timer _manualIdleTimer;

        private readonly List<ScrollBarButtonSpec> _buttons = new List<ScrollBarButtonSpec>();
        private Font _fontStatus;
        private Font _fontToggle;
        private Font _fontToggleBold;
        private StringFormat _sfLeftMid;
        private StringFormat _sfCenter;
        private float _dpi = 1f;
        private float _statusColWidth = 138f;
        private float _togglePillWidth = 70f;
        private Rectangle _workArea;

        private ScrollCaptureState _state = ScrollCaptureState.Scrolling;
        private bool _isClosing = false;
        private bool _rawMouseRegistered = false;
        private bool _scrollHotkeysRegistered = false;
        private bool _suppressHoverLeave = false;
        private bool _lastPulseUsedPostMessage = false;
        private int _postMsgProbeCount = 0;
        // Wheel distance varies with the app, zoom and Windows settings. Measure before accelerating.
        private int _adaptiveNotches = 1;
        private static readonly int[] SettleRetryMs = { 120, 200, 320, 480 };
        private int _lowConfRetries;
        private bool _awaitingMotion;
        private int _displayHeightPx;
        private IntPtr _targetScrollHwnd = IntPtr.Zero;
        private uint _ownPid;

        private string _hoveredBtnId = null;
        private string _pressedBtnId = null;

        public ScrollCaptureOutcome Outcome { get; private set; }
        public ScrollCaptureState CurrentState { get { return _state; } }
        public int TotalStitchedHeight { get { return _displayHeightPx; } }
        public bool IsPauseButtonShowingResume { get { return _state != ScrollCaptureState.Scrolling; } }
        public bool IsAutoScrollRunning { get { return !_isClosing && _state == ScrollCaptureState.Scrolling && (_autoScrollTimer.Enabled || _settleTimer.Enabled || _startupTimer.Enabled); } }

        internal Rectangle PreviewBoundsForTest { get { return _previewForm != null ? _previewForm.Bounds : Rectangle.Empty; } }
        internal bool HasPreviewPanelForTest { get { return _previewForm != null && !_previewForm.IsDisposed; } }
        internal bool PreviewLastClippedForTest { get { return _previewForm != null && _previewForm.IsClippedToBottom; } }
        internal double PreviewLastVisibleFractionForTest { get { return _previewForm != null ? _previewForm.VisibleFraction : 1.0; } }
        internal Size PreviewLastDocSizeForTest { get { return _previewForm != null ? _previewForm.LastDocSize : Size.Empty; } }
        internal Size PreviewBitmapSizeForTest { get { return _previewForm != null ? _previewForm.PreviewBitmapSize : Size.Empty; } }

        public ScrollCaptureOverlay(Rectangle captureScreenRect)
            : this(captureScreenRect, false, null, null)
        {
        }

        internal ScrollCaptureOverlay(Rectangle captureScreenRect, bool headlessTestMode, bool? overrideDarkMode, Rectangle? overrideWorkArea = null)
        {
            _captureRect = captureScreenRect;
            _headlessTestMode = headlessTestMode;
            _displayHeightPx = Math.Max(0, captureScreenRect.Height);
            _pal = ApplePalette.Create(overrideDarkMode.HasValue ? overrideDarkMode.Value : AppleTheme.IsDarkMode());
            _ownPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            Outcome = new ScrollCaptureOutcome { Action = ScrollFinishAction.Cancelled };

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = !headlessTestMode;
            DoubleBuffered = true;
            KeyPreview = true;
            BackColor = Color.FromArgb(255, _pal.ToolbarBg.R, _pal.ToolbarBg.G, _pal.ToolbarBg.B);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

            _dpi = AppleTheme.GetDpiScale(this);
            InitResources(_dpi);
            BuildButtonSpecs();

            Size barSize = ComputeBarSize(_dpi);
            if (overrideWorkArea.HasValue)
            {
                _workArea = overrideWorkArea.Value;
            }
            else
            {
                Screen scr = Screen.FromRectangle(_captureRect);
                _workArea = scr != null ? scr.WorkingArea : Screen.PrimaryScreen.WorkingArea;
            }
            Point barLoc = ComputeOptimalBarLocation(_captureRect, barSize, _workArea, _dpi);
            Bounds = new Rectangle(barLoc.X, barLoc.Y, barSize.Width, barSize.Height);
            LayoutButtons(_dpi);

            Rectangle previewBounds = ComputeOptimalPreviewBounds(_captureRect, Bounds, _workArea, _dpi);
            if (!previewBounds.IsEmpty)
            {
                _previewForm = new ScrollPreviewPanelForm(previewBounds, _pal, _dpi, headlessTestMode);
            }

            if (!headlessTestMode)
            {
                _frameForm = new HollowRegionFrameForm(_captureRect);
                _tooltipForm = new AppleFloatingTooltipForm();
            }

            _startupTimer = new Timer { Interval = 45 };
            _startupTimer.Tick += OnStartupTick;

            _autoScrollTimer = new Timer { Interval = 135 };
            _autoScrollTimer.Tick += OnAutoScrollTick;

            _settleTimer = new Timer { Interval = 185 };
            _settleTimer.Tick += OnSettleTick;

            _manualCaptureDebounce = new Timer { Interval = 115 };
            _manualCaptureDebounce.Tick += OnManualCaptureDebounceTick;

            _manualIdleTimer = new Timer { Interval = 650 };
            _manualIdleTimer.Tick += OnManualIdleTick;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                if (!_headlessTestMode) cp.ExStyle |= WS_EX_TOPMOST;
                return cp;
            }
        }

        private void InitResources(float dpi)
        {
            _fontStatus = AppleTheme.CreateFont(9.4f, FontStyle.Regular);
            _fontToggle = AppleTheme.CreateFont(9.4f, FontStyle.Regular);
            _fontToggleBold = AppleTheme.CreateFont(9.4f, FontStyle.Bold);
            _sfLeftMid = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.None
            };
            _sfCenter = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.None
            };
        }

        private void BuildButtonSpecs()
        {
            _buttons.Clear();
            _buttons.Add(new ScrollBarButtonSpec { Id = "toggle", Label = "暂停", Tooltip = "暂停自动滚动 (Space)", Icon = VectorIcon.Pause, IsTogglePill = true, IsSeparatorAfter = true });
            _buttons.Add(new ScrollBarButtonSpec { Id = "ocr", Tooltip = "识别文字 OCR", Icon = VectorIcon.Ocr });
            _buttons.Add(new ScrollBarButtonSpec { Id = "annotate", Tooltip = "标注编辑", Icon = VectorIcon.Edit });
            _buttons.Add(new ScrollBarButtonSpec { Id = "pin", Tooltip = "悬浮贴图", Icon = VectorIcon.Pin });
            _buttons.Add(new ScrollBarButtonSpec { Id = "save", Tooltip = "保存 PNG (Ctrl+S)", Icon = VectorIcon.Save, IsSeparatorAfter = true });
            _buttons.Add(new ScrollBarButtonSpec { Id = "cancel", Tooltip = "取消 (Esc)", Icon = VectorIcon.Cancel, IsDangerHover = true });
            _buttons.Add(new ScrollBarButtonSpec { Id = "confirm", Tooltip = "完成并复制 (Enter / Ctrl+C)", Icon = VectorIcon.Confirm, IsPrimaryAccent = true });
        }

        private Size ComputeBarSize(float dpi)
        {
            using (Bitmap probe = new Bitmap(4, 4))
            {
                probe.SetResolution(96f * dpi, 96f * dpi);
                using (Graphics g = Graphics.FromImage(probe))
                {
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    SizeF sMax = g.MeasureString("已到底部   25000 px", _fontStatus, 400, _sfLeftMid);
                    _statusColWidth = (float)Math.Ceiling(Math.Max(126f * dpi, 8f * dpi + 7f * dpi + sMax.Width + 6f * dpi));

                    SizeF tMax = g.MeasureString("已上限", _fontToggleBold, 200, _sfCenter);
                    _togglePillWidth = (float)Math.Ceiling(Math.Max(68f * dpi, 10f * dpi + 13f * dpi + 4f * dpi + tMax.Width + 10f * dpi));
                }
            }

            float padX = 10f * dpi;
            float padY = 6f * dpi;
            float btnH = 34f * dpi;
            float btnW = 33f * dpi;
            float confirmW = 34f * dpi;
            float btnGap = 3f * dpi;
            float sepW = 13f * dpi;

            float totalW = padX + _statusColWidth + sepW;
            for (int i = 0; i < _buttons.Count; i++)
            {
                ScrollBarButtonSpec b = _buttons[i];
                totalW += b.IsTogglePill ? _togglePillWidth : (b.IsPrimaryAccent ? confirmW : btnW);
                if (i < _buttons.Count - 1) totalW += btnGap;
                if (b.IsSeparatorAfter) totalW += sepW;
            }
            totalW += padX;

            return new Size((int)Math.Ceiling(totalW), (int)Math.Ceiling(btnH + padY * 2f));
        }

        private void LayoutButtons(float dpi)
        {
            float padX = 10f * dpi;
            float padY = (Height - 34f * dpi) * 0.5f;
            float btnH = 34f * dpi;
            float btnW = 33f * dpi;
            float confirmW = 34f * dpi;
            float btnGap = 3f * dpi;
            float sepW = 13f * dpi;

            float curX = padX + _statusColWidth + sepW;
            for (int i = 0; i < _buttons.Count; i++)
            {
                ScrollBarButtonSpec b = _buttons[i];
                float w = b.IsTogglePill ? _togglePillWidth : (b.IsPrimaryAccent ? confirmW : btnW);
                b.Bounds = new RectangleF(curX, padY, w, btnH);
                curX += w + btnGap;
                if (b.IsSeparatorAfter) curX += sepW;
            }
        }

        internal static Point ComputeOptimalBarLocation(Rectangle captureRect, Size barSize, Rectangle wa, float dpi)
        {
            int gap = AppleTheme.S(10, dpi);

            // 1. Preferred: directly BELOW selection, right-aligned (identical to CaptureOverlayForm toolbar!)
            int belowY = captureRect.Bottom + gap;
            if (belowY + barSize.Height <= wa.Bottom - 6)
            {
                int tx = Math.Max(wa.Left + 8, Math.Min(wa.Right - barSize.Width - 8, captureRect.Right - barSize.Width));
                return new Point(tx, belowY);
            }

            // 2. Fallback 1: directly ABOVE selection, right-aligned
            int aboveY = captureRect.Top - barSize.Height - gap;
            if (aboveY >= wa.Top + 6)
            {
                int tx = Math.Max(wa.Left + 8, Math.Min(wa.Right - barSize.Width - 8, captureRect.Right - barSize.Width));
                return new Point(tx, aboveY);
            }

            // 3. Fallback 2: to the RIGHT or LEFT outside selection
            if (captureRect.Right + gap + barSize.Width <= wa.Right - 6)
            {
                int ty = Math.Max(wa.Top + 8, Math.Min(wa.Bottom - barSize.Height - 8, captureRect.Bottom - barSize.Height));
                return new Point(captureRect.Right + gap, ty);
            }
            if (captureRect.Left - gap - barSize.Width >= wa.Left + 6)
            {
                int ty = Math.Max(wa.Top + 8, Math.Min(wa.Bottom - barSize.Height - 8, captureRect.Bottom - barSize.Height));
                return new Point(captureRect.Left - gap - barSize.Width, ty);
            }

            // 4. Last resort (fullscreen capture): bottom-right of work area (WDA_EXCLUDEFROMCAPTURE prevents capture bleed)
            return new Point(
                Math.Max(wa.Left + 8, wa.Right - barSize.Width - 12),
                Math.Max(wa.Top + 8, wa.Bottom - barSize.Height - 12));
        }

        /// <summary>
        /// Computes collision-free side live-preview panel bounds strictly outside captureRect and toolbarBounds:
        /// - Defaults to RIGHT outside captureRect (ideal width ~224px @ 100% DPI);
        /// - Auto-flips LEFT when right lacks full ideal width and left has sufficient/larger space;
        /// - Adaptively narrows down to minUsableW (96px @ 100% DPI) when both sides are tight;
        /// - Guarantees ZERO intersection with captureRect and toolbarBounds and full containment in workArea.
        /// Returns Rectangle.Empty only when neither side has >= minUsableW (e.g. near-100% fullscreen capture).
        /// </summary>
        internal static Rectangle ComputeOptimalPreviewBounds(Rectangle captureRect, Rectangle toolbarBounds, Rectangle wa, float dpi)
        {
            int idealW = AppleTheme.S(224, dpi);
            int minUsableW = AppleTheme.S(96, dpi);
            int minUsableH = AppleTheme.S(140, dpi);
            int gap = AppleTheme.S(12, dpi);
            int margin = AppleTheme.S(8, dpi);
            int idealH = Math.Min(AppleTheme.S(540, dpi), Math.Max(AppleTheme.S(300, dpi), captureRect.Height));

            int availRight = (wa.Right - margin) - (captureRect.Right + gap);
            int availLeft = (captureRect.Left - gap) - (wa.Left + margin);

            // Order candidate sides: Right preferred when >= idealW; else Left if >= idealW; else wider side first
            bool[] tryRightOrder;
            if (availRight >= idealW) tryRightOrder = new bool[] { true, false };
            else if (availLeft >= idealW) tryRightOrder = new bool[] { false, true };
            else if (availRight >= availLeft) tryRightOrder = new bool[] { true, false };
            else tryRightOrder = new bool[] { false, true };

            Rectangle bestFallback = Rectangle.Empty;
            long bestFallbackArea = 0;

            for (int si = 0; si < tryRightOrder.Length; si++)
            {
                bool onRight = tryRightOrder[si];
                int availW = onRight ? availRight : availLeft;
                if (availW < minUsableW) continue;

                int pw = Math.Min(idealW, availW);
                int px = onRight ? (captureRect.Right + gap) : (captureRect.Left - gap - pw);

                int minY = wa.Top + margin;
                int maxY = wa.Bottom - margin;

                // Resolve vertical clearance if horizontally overlapping the floating capsule toolbar
                int tbGap = AppleTheme.S(8, dpi);
                bool horizHitsToolbar = !toolbarBounds.IsEmpty &&
                    px < toolbarBounds.Right + tbGap && (px + pw) > toolbarBounds.Left - tbGap;
                if (horizHitsToolbar)
                {
                    int spaceAbove = (toolbarBounds.Top - tbGap) - minY;
                    int spaceBelow = maxY - (toolbarBounds.Bottom + tbGap);
                    if (spaceAbove >= spaceBelow) maxY = toolbarBounds.Top - tbGap;
                    else minY = toolbarBounds.Bottom + tbGap;
                }

                int availH = maxY - minY;
                if (availH < minUsableH) continue;

                int ph = Math.Min(idealH, availH);
                int py = Math.Max(minY, Math.Min(maxY - ph, captureRect.Top));

                Rectangle cand = new Rectangle(px, py, pw, ph);
                if (cand.IntersectsWith(captureRect) || (!toolbarBounds.IsEmpty && cand.IntersectsWith(toolbarBounds)))
                    continue;

                // Full ideal width & comfortable height -> accept immediately!
                if (pw >= idealW && ph >= Math.Min(idealH, AppleTheme.S(260, dpi)))
                    return cand;

                long area = (long)pw * ph;
                if (area > bestFallbackArea)
                {
                    bestFallbackArea = area;
                    bestFallback = cand;
                }
            }

            return bestFallback;
        }

        void IThemedWindow.ApplyTheme(bool dark)
        {
            if (_pal.IsDark == dark) return;
            _pal = ApplePalette.Create(dark);
            BackColor = Color.FromArgb(255, _pal.ToolbarBg);
            AppleTheme.ApplyWindowChrome(this, dark);
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppleTheme.ApplyWindowChrome(this, _pal.IsDark);
            if (!_headlessTestMode)
            {
                try { Win32Native.SetWindowDisplayAffinity(Handle, Win32Native.WDA_EXCLUDEFROMCAPTURE); } catch { }
                RegisterRawMouse(true);
                RegisterScrollHotkeys();
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_headlessTestMode) return;
            if (_frameForm != null) _frameForm.Show();
            if (_previewForm != null) _previewForm.Show();

            Point center = new Point(_captureRect.X + _captureRect.Width / 2, _captureRect.Y + _captureRect.Height / 2);
            if (!_captureRect.Contains(Cursor.Position))
            {
                SetCursorPos(center.X, center.Y);
            }
            _startupTimer.Start();
        }

        private void OnStartupTick(object sender, EventArgs e)
        {
            _startupTimer.Stop();
            if (IsDisposed || _isClosing) return;

            if (!_headlessTestMode) ResolveTargetScrollHwnd();
            ScrollFrameResult first = CaptureAndStitchFrame();
            if (first != null && first.Status == ScrollFrameStatus.ReachedMaxHeight)
                TransitionToState(ScrollCaptureState.ReachedMaxHeight);

            if (!_isClosing && _state == ScrollCaptureState.Scrolling)
            {
                _autoScrollTimer.Interval = 90;
                _autoScrollTimer.Start();
            }
        }

        private void ResolveTargetScrollHwnd()
        {
            Point center = new Point(_captureRect.X + _captureRect.Width / 2, _captureRect.Y + _captureRect.Height / 2);
            IntPtr h = Win32Native.WindowFromPoint(new Win32Native.POINT { X = center.X, Y = center.Y });
            if (h != IntPtr.Zero)
            {
                uint pid;
                Win32Native.GetWindowThreadProcessId(h, out pid);
                if (pid != _ownPid)
                {
                    _targetScrollHwnd = h;
                }
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Win32Native.WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(Win32Native.MA_NOACTIVATE);
                return;
            }
            if (m.Msg == WM_HOTKEY && !_isClosing)
            {
                int id = m.WParam.ToInt32();
                if (id == HOTKEY_SCROLL_FINISH || id == HOTKEY_SCROLL_COPY)
                {
                    FinishWith(ScrollFinishAction.CopyToClipboard);
                    return;
                }
                if (id == HOTKEY_SCROLL_SAVE)
                {
                    FinishWith(ScrollFinishAction.SavePng);
                    return;
                }
                if (id == HOTKEY_SCROLL_CANCEL)
                {
                    UnregisterScrollHotkeys();
                    CancelCapture();
                    return;
                }
            }
            if (m.Msg == WM_INPUT && !_isClosing)
            {
                HandleRawMouseInput(m.LParam);
            }
            base.WndProc(ref m);
        }

        private void RegisterScrollHotkeys()
        {
            if (_scrollHotkeysRegistered || _isClosing || !IsHandleCreated) return;
            bool ok1 = NativeClipboard.RegisterHotKey(Handle, HOTKEY_SCROLL_FINISH, MOD_NOREPEAT, VK_RETURN);
            bool ok2 = NativeClipboard.RegisterHotKey(Handle, HOTKEY_SCROLL_CANCEL, MOD_NOREPEAT, VK_ESCAPE);
            bool ok3 = NativeClipboard.RegisterHotKey(Handle, HOTKEY_SCROLL_COPY, MOD_CONTROL | MOD_NOREPEAT, VK_C);
            bool ok4 = NativeClipboard.RegisterHotKey(Handle, HOTKEY_SCROLL_SAVE, MOD_CONTROL | MOD_NOREPEAT, VK_S);
            _scrollHotkeysRegistered = ok1 || ok2 || ok3 || ok4;
        }

        private void UnregisterScrollHotkeys()
        {
            if (!_scrollHotkeysRegistered || !IsHandleCreated) return;
            _scrollHotkeysRegistered = false;
            try { NativeClipboard.UnregisterHotKey(Handle, HOTKEY_SCROLL_FINISH); } catch { }
            try { NativeClipboard.UnregisterHotKey(Handle, HOTKEY_SCROLL_CANCEL); } catch { }
            try { NativeClipboard.UnregisterHotKey(Handle, HOTKEY_SCROLL_COPY); } catch { }
            try { NativeClipboard.UnregisterHotKey(Handle, HOTKEY_SCROLL_SAVE); } catch { }
        }

        public static bool VerifyTempHotkeyIsolationAndCleanup(IntPtr testHwnd, out string detail)
        {
            int[] ids = new int[] { HOTKEY_SCROLL_FINISH, HOTKEY_SCROLL_CANCEL, HOTKEY_SCROLL_COPY, HOTKEY_SCROLL_SAVE };
            foreach (int mainId in Enum.GetValues(typeof(HotkeyAction)))
            {
                for (int i = 0; i < ids.Length; i++)
                {
                    if (mainId == ids[i]) { detail = "id-collision-with-" + mainId; return false; }
                }
            }

            if (testHwnd == IntPtr.Zero) { detail = "invalid-hwnd"; return false; }

            bool r1 = NativeClipboard.RegisterHotKey(testHwnd, HOTKEY_SCROLL_FINISH, MOD_NOREPEAT, VK_RETURN);
            bool r2 = NativeClipboard.RegisterHotKey(testHwnd, HOTKEY_SCROLL_CANCEL, MOD_NOREPEAT, VK_ESCAPE);
            bool u1 = NativeClipboard.UnregisterHotKey(testHwnd, HOTKEY_SCROLL_FINISH);
            bool u2 = NativeClipboard.UnregisterHotKey(testHwnd, HOTKEY_SCROLL_CANCEL);

            bool re1 = NativeClipboard.RegisterHotKey(testHwnd, HOTKEY_SCROLL_FINISH, MOD_NOREPEAT, VK_RETURN);
            bool re2 = NativeClipboard.RegisterHotKey(testHwnd, HOTKEY_SCROLL_CANCEL, MOD_NOREPEAT, VK_ESCAPE);
            if (re1) NativeClipboard.UnregisterHotKey(testHwnd, HOTKEY_SCROLL_FINISH);
            if (re2) NativeClipboard.UnregisterHotKey(testHwnd, HOTKEY_SCROLL_CANCEL);

            detail = string.Format("ids=0x5901..0x5904 isolated=True reg=({0},{1}) unreg=({2},{3}) reregAfterClean=({4},{5})",
                r1, r2, u1, u2, re1, re2);
            return r1 && r2 && u1 && u2 && re1 && re2;
        }

        private void RegisterRawMouse(bool enable)
        {
            try
            {
                Win32Native.RawInputDevice[] rid = new Win32Native.RawInputDevice[1];
                rid[0].usUsagePage = 0x01;
                rid[0].usUsage = 0x02;
                rid[0].dwFlags = enable ? RIDEV_INPUTSINK : RIDEV_REMOVE;
                rid[0].hwndTarget = enable ? Handle : IntPtr.Zero;
                bool ok = Win32Native.RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(Win32Native.RawInputDevice)));
                _rawMouseRegistered = enable && ok;
            }
            catch { }
        }

        private void HandleRawMouseInput(IntPtr hRawInput)
        {
            RAWINPUTMOUSEPACKET pkt;
            uint cbSize = (uint)Marshal.SizeOf(typeof(RAWINPUTMOUSEPACKET));
            uint hdrSize = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));
            uint res = GetRawInputData(hRawInput, RID_INPUT, out pkt, ref cbSize, hdrSize);
            if (res == unchecked((uint)-1) || pkt.Header.dwType != RIM_TYPEMOUSE) return;

            if ((pkt.Mouse.usButtonFlags & RI_MOUSE_WHEEL) != 0)
            {
                if (pkt.Mouse.ulExtraInformation == SNAPDECK_SCROLL_EXTRA) return;
                if (!_captureRect.Contains(Cursor.Position)) return;
                OnManualWheelDetected();
            }
        }

        private void OnManualWheelDetected()
        {
            if (_isClosing || _state == ScrollCaptureState.ReachedMaxHeight) return;
            _autoScrollTimer.Stop();
            _settleTimer.Stop();
            _awaitingMotion = false;
            _lowConfRetries = 0;
            _engine.ResetUnchangedStreak();
            _state = ScrollCaptureState.ManualScrolling;
            UpdateToggleButtonSpec();
            if (_previewForm != null && !_previewForm.IsDisposed) _previewForm.SetStateOnly(_state);
            Invalidate();

            _manualCaptureDebounce.Stop();
            _manualCaptureDebounce.Start();
            _manualIdleTimer.Stop();
            _manualIdleTimer.Start();
        }

        private void OnAutoScrollTick(object sender, EventArgs e)
        {
            if (_isClosing || _state != ScrollCaptureState.Scrolling)
            {
                _autoScrollTimer.Stop();
                return;
            }
            _autoScrollTimer.Stop();
            SendScrollPulseToTarget();
            if (_isClosing || _state != ScrollCaptureState.Scrolling) return;
            _awaitingMotion = true;
            ScheduleSettle(185);
        }

        private void ScheduleSettle(int delayMs)
        {
            _autoScrollTimer.Stop();
            _settleTimer.Interval = delayMs;
            _settleTimer.Start();
        }

        private void OnSettleTick(object sender, EventArgs e)
        {
            _settleTimer.Stop();
            if (IsDisposed || _isClosing || _state != ScrollCaptureState.Scrolling) return;

            ScrollFrameResult r = CaptureAndStitchFrame();
            HandleAutoFrameResult(r);
        }

        private void HandleAutoFrameResult(ScrollFrameResult r)
        {
            if (_isClosing || _state != ScrollCaptureState.Scrolling) return;
            bool firstRead = _awaitingMotion;
            _awaitingMotion = false;
            if (r == null)
            {
                _autoScrollTimer.Interval = 140;
                _autoScrollTimer.Start();
                return;
            }

            if (r.Status == ScrollFrameStatus.ReachedMaxHeight)
            {
                TransitionToState(ScrollCaptureState.ReachedMaxHeight);
                return;
            }

            if (r.Status == ScrollFrameStatus.ReachedBottom)
            {
                TransitionToState(ScrollCaptureState.ReachedBottom);
                return;
            }

            if (r.Status == ScrollFrameStatus.Stitched)
            {
                _postMsgProbeCount = 0;
                // Leave ample overlap, excluding fixed bars. Accelerate by at most one notch
                // per clean pulse, but slow down immediately if the measured shift grows.
                int activeH = _captureRect.Height - r.StickyHeaderHeight - r.StickyFooterHeight;
                int target = (int)(0.45 * activeH * _adaptiveNotches / Math.Max(1, r.DeltaY));
                int limit = firstRead ? Math.Min(10, _adaptiveNotches + 1) : _adaptiveNotches;
                _adaptiveNotches = Math.Max(1, Math.Min(limit, target));
                _lowConfRetries = 0;

                _autoScrollTimer.Interval = 125;
                _autoScrollTimer.Start();
                return;
            }

            if (r.Status == ScrollFrameStatus.LowConfidenceSkip || r.Status == ScrollFrameStatus.ScrolledUp)
            {
                // Loading placeholders and animations can outlast the first two reads.
                // Re-read in place without advancing the wheel or replacing the accepted anchor.
                if (_lowConfRetries < SettleRetryMs.Length)
                {
                    ScheduleSettle(SettleRetryMs[_lowConfRetries++]);
                    return;
                }
                _adaptiveNotches = 1;
                TransitionToState(ScrollCaptureState.Paused);
                return;
            }

            _lowConfRetries = 0;
            if (firstRead && r.Status == ScrollFrameStatus.Unchanged && r.UnchangedStreak == 1)
            {
                // A slow app can still show the previous page. Give this pulse extra time,
                // counting its two reads as only one attempt towards the bottom.
                _engine.ResetUnchangedStreak();
                ScheduleSettle(350);
                return;
            }

            if (r.Status == ScrollFrameStatus.Unchanged && _lastPulseUsedPostMessage && r.UnchangedStreak == 2 && _postMsgProbeCount == 0)
            {
                bool leftDown = (Win32Native.GetAsyncKeyState(0x01) & 0x8000) != 0;
                if (!leftDown && !_headlessTestMode)
                {
                    _postMsgProbeCount = 1;
                    SendAtomicCursorBounceWheel(-120 * _adaptiveNotches);
                    ScheduleSettle(350);
                    return;
                }
            }

            _autoScrollTimer.Interval = 145;
            _autoScrollTimer.Start();
        }

        private void OnManualCaptureDebounceTick(object sender, EventArgs e)
        {
            _manualCaptureDebounce.Stop();
            if (_isClosing || _state != ScrollCaptureState.ManualScrolling) return;
            ScrollFrameResult r = CaptureAndStitchFrame();
            if (r != null && r.Status == ScrollFrameStatus.ReachedMaxHeight)
            {
                TransitionToState(ScrollCaptureState.ReachedMaxHeight);
            }
        }

        private void OnManualIdleTick(object sender, EventArgs e)
        {
            _manualIdleTimer.Stop();
            if (!_isClosing && _state == ScrollCaptureState.ManualScrolling)
            {
                TransitionToState(ScrollCaptureState.Paused);
            }
        }

        internal bool ShouldUsePostMessageForCursor(Point cursorScreenPos)
        {
            bool overToolbar = Bounds.Contains(cursorScreenPos);
            bool overPreview = (_previewForm != null && !_previewForm.IsDisposed && _previewForm.Bounds.Contains(cursorScreenPos));
            bool cursorInsideTarget = _captureRect.Contains(cursorScreenPos) && !overToolbar && !overPreview;
            return !cursorInsideTarget;
        }

        private void SendScrollPulseToTarget()
        {
            int wheelDelta = -120 * _adaptiveNotches;
#if SNAPDECK_TESTS
            if (_headlessTestMode && WheelForTest != null) WheelForTest(wheelDelta);
#endif
            if (_headlessTestMode) return;

            if (!ShouldUsePostMessageForCursor(Cursor.Position))
            {
                _lastPulseUsedPostMessage = false;
                SendSyntheticWheel(wheelDelta);
                return;
            }

            // Cursor is hovering our floating toolbar, side preview panel, or outside capture region:
            // Deliver WM_MOUSEWHEEL directly to the target document HWND so hovering NEVER pauses scrolling!
            _lastPulseUsedPostMessage = true;
            if (_targetScrollHwnd == IntPtr.Zero || !Win32Native.IsWindow(_targetScrollHwnd))
            {
                ResolveTargetScrollHwnd();
            }
            if (_targetScrollHwnd != IntPtr.Zero)
            {
                int cx = _captureRect.X + _captureRect.Width / 2;
                int cy = _captureRect.Y + _captureRect.Height / 2;
                IntPtr wParam = new IntPtr((wheelDelta << 16) & unchecked((int)0xFFFF0000));
                IntPtr lParam = new IntPtr(((cy & 0xFFFF) << 16) | (cx & 0xFFFF));
                Win32Native.PostMessage(_targetScrollHwnd, Win32Native.WM_MOUSEWHEEL, wParam, lParam);
            }
        }

        private void SendAtomicCursorBounceWheel(int wheelDelta)
        {
            Point saved = Cursor.Position;
            int cx = _captureRect.X + _captureRect.Width / 2;
            int cy = _captureRect.Y + _captureRect.Height / 2;
            _suppressHoverLeave = true;
            try
            {
                SetCursorPos(cx, cy);
                SendSyntheticWheel(wheelDelta);
                SetCursorPos(saved.X, saved.Y);
            }
            finally
            {
                _suppressHoverLeave = false;
            }
        }

        private void SendSyntheticWheel(int wheelDelta)
        {
            MOUSEINPUT_WRAPPER[] inputs = new MOUSEINPUT_WRAPPER[1];
            inputs[0].type = INPUT_MOUSE;
            inputs[0].mouseData = unchecked((uint)wheelDelta);
            inputs[0].dwFlags = MOUSEEVENTF_WHEEL;
            inputs[0].dwExtraInfo = new IntPtr(unchecked((int)SNAPDECK_SCROLL_EXTRA));
            SendInput(1, inputs, Marshal.SizeOf(typeof(MOUSEINPUT_WRAPPER)));
        }

#if SNAPDECK_TESTS
        internal Func<Bitmap> ReadFrameForTest;
        internal Action<int> WheelForTest;
#endif

        private ScrollFrameResult CaptureAndStitchFrame()
        {
            using (Bitmap frame =
#if SNAPDECK_TESTS
                _headlessTestMode ? (ReadFrameForTest == null ? null : ReadFrameForTest()) :
#endif
                ScreenCaptureHelper.CaptureScreenRegion(_captureRect))
            {
                if (frame == null)
                {
                    TransitionToState(ScrollCaptureState.Paused);
                    if (!_headlessTestMode) AppleHudToast.ShowNear("未能完整读取画面，已暂停。请点击继续重试。", Location);
                    return null;
                }
                ScrollFrameResult res = _engine.AddFrame(frame);
                if (res != null && res.TotalHeight > 0)
                {
                    _displayHeightPx = res.TotalHeight;
                    if (res.Status == ScrollFrameStatus.FirstFrame || res.Status == ScrollFrameStatus.Stitched || res.Status == ScrollFrameStatus.ReachedMaxHeight)
                    {
                        UpdateLivePreview();
                    }
                    Invalidate();
                }
                return res;
            }
        }

        private void UpdateLivePreview()
        {
            if (_previewForm == null || _previewForm.IsDisposed || _engine.TotalHeight <= 0) return;
            Size vp = _previewForm.GetImageViewportPixelSize();
            if (vp.Width < 16 || vp.Height < 16) return;

            bool clipped;
            double visFrac;
            Bitmap slice = _engine.RenderLivePreviewSlice(vp.Width, vp.Height, out clipped, out visFrac);
            if (slice != null)
            {
                _previewForm.SetPreviewContent(slice, _engine.TotalWidth, _engine.TotalHeight, clipped, visFrac, _state);
            }
        }

        private void TransitionToState(ScrollCaptureState nextState)
        {
            if (_isClosing) return;
            _state = nextState;
            if (nextState != ScrollCaptureState.Scrolling)
            {
                _autoScrollTimer.Stop();
                _settleTimer.Stop();
            }
            if (nextState != ScrollCaptureState.ManualScrolling)
            {
                _manualIdleTimer.Stop();
                _manualCaptureDebounce.Stop();
            }
            UpdateToggleButtonSpec();
            if (_previewForm != null && !_previewForm.IsDisposed) _previewForm.SetStateOnly(_state);
            Invalidate();
            RefreshHoveredTooltip();
        }

        private void UpdateToggleButtonSpec()
        {
            for (int i = 0; i < _buttons.Count; i++)
            {
                if (_buttons[i].Id != "toggle") continue;
                ScrollBarButtonSpec b = _buttons[i];
                if (_state == ScrollCaptureState.Scrolling)
                {
                    b.Icon = VectorIcon.Pause;
                    b.Label = "暂停";
                    b.Tooltip = "暂停自动滚动 (Space)";
                }
                else if (_state == ScrollCaptureState.ReachedMaxHeight)
                {
                    b.Icon = VectorIcon.Play;
                    b.Label = "已上限";
                    b.Tooltip = "已达 25,000px 高度上限";
                }
                else
                {
                    b.Icon = VectorIcon.Play;
                    b.Label = "继续";
                    b.Tooltip = _state == ScrollCaptureState.ReachedBottom ? "继续尝试自动滚动 (Space)"
                        : _lowConfRetries >= SettleRetryMs.Length ? "画面未对齐，请稍向上滚动后继续" : "继续自动滚动 (Space)";
                }
                break;
            }
        }

        public void TogglePauseResume()
        {
            if (_isClosing || _state == ScrollCaptureState.ReachedMaxHeight) return;
            if (_state == ScrollCaptureState.Scrolling)
            {
                TransitionToState(ScrollCaptureState.Paused);
            }
            else
            {
                bool recheck = _state != ScrollCaptureState.ReachedBottom;
                _engine.ResetUnchangedStreak();
                _postMsgProbeCount = 0;
                _lowConfRetries = 0;
                _adaptiveNotches = 1;
                _awaitingMotion = false;
                TransitionToState(ScrollCaptureState.Scrolling);
                if (_engine.TotalHeight == 0) _startupTimer.Start();
                else if (recheck) ScheduleSettle(115);
                else
                {
                    _autoScrollTimer.Interval = 35;
                    _autoScrollTimer.Start();
                }
            }
        }

        private void ExecuteButtonAction(string btnId)
        {
            if (_isClosing || string.IsNullOrEmpty(btnId)) return;
            if (btnId == "toggle") { TogglePauseResume(); return; }
            if (btnId == "confirm") { FinishWith(ScrollFinishAction.CopyToClipboard); return; }
            if (btnId == "cancel") { CancelCapture(); return; }
            if (btnId == "pin") { FinishWith(ScrollFinishAction.Pin); return; }
            if (btnId == "save") { FinishWith(ScrollFinishAction.SavePng); return; }
            if (btnId == "annotate") { FinishWith(ScrollFinishAction.Annotate); return; }
            if (btnId == "ocr") { FinishWith(ScrollFinishAction.Ocr); return; }
        }

        private ScrollBarButtonSpec HitTestButton(Point clientPt)
        {
            for (int i = 0; i < _buttons.Count; i++)
            {
                if (_buttons[i].Bounds.Contains(clientPt)) return _buttons[i];
            }
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            ScrollBarButtonSpec hit = HitTestButton(e.Location);
            string nextHover = hit != null ? hit.Id : null;
            if (!string.Equals(_hoveredBtnId, nextHover, StringComparison.Ordinal))
            {
                _hoveredBtnId = nextHover;
                Cursor = hit != null && !(hit.Id == "toggle" && _state == ScrollCaptureState.ReachedMaxHeight) ? Cursors.Hand : Cursors.Default;
                Invalidate();
                RefreshHoveredTooltip();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_suppressHoverLeave) return;
            if (_hoveredBtnId != null || _pressedBtnId != null)
            {
                _hoveredBtnId = null;
                _pressedBtnId = null;
                Cursor = Cursors.Default;
                Invalidate();
            }
            if (_tooltipForm != null) _tooltipForm.HideTooltip();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            ScrollBarButtonSpec hit = HitTestButton(e.Location);
            _pressedBtnId = hit != null ? hit.Id : null;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            string pressed = _pressedBtnId;
            _pressedBtnId = null;
            Invalidate();
            ScrollBarButtonSpec hit = HitTestButton(e.Location);
            if (hit != null && string.Equals(hit.Id, pressed, StringComparison.Ordinal))
            {
                ExecuteButtonAction(hit.Id);
            }
        }

        private void RefreshHoveredTooltip()
        {
            if (_tooltipForm == null || _tooltipForm.IsDisposed || !Visible) return;
            if (string.IsNullOrEmpty(_hoveredBtnId)) { _tooltipForm.HideTooltip(); return; }
            for (int i = 0; i < _buttons.Count; i++)
            {
                ScrollBarButtonSpec b = _buttons[i];
                if (string.Equals(b.Id, _hoveredBtnId, StringComparison.Ordinal))
                {
                    Rectangle btnScreen = new Rectangle(
                        Left + (int)Math.Round(b.Bounds.X),
                        Top + (int)Math.Round(b.Bounds.Y),
                        (int)Math.Round(b.Bounds.Width),
                        (int)Math.Round(b.Bounds.Height));
                    _tooltipForm.ShowForButton(b.Tooltip, btnScreen, _workArea, _dpi);
                    return;
                }
            }
            _tooltipForm.HideTooltip();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                CancelCapture();
                return;
            }
            if (e.KeyCode == Keys.Enter || (e.Control && e.KeyCode == Keys.C))
            {
                e.Handled = true;
                FinishWith(ScrollFinishAction.CopyToClipboard);
                return;
            }
            if (e.Control && e.KeyCode == Keys.S)
            {
                e.Handled = true;
                FinishWith(ScrollFinishAction.SavePng);
                return;
            }
            if (e.KeyCode == Keys.Space)
            {
                e.Handled = true;
                TogglePauseResume();
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            RenderToolbarSurface(e.Graphics, new RectangleF(0, 0, Width, Height), _dpi, _state, _displayHeightPx, _hoveredBtnId, _pressedBtnId, false);
        }

        private void RenderToolbarSurface(
            Graphics g, RectangleF barRect, float dpi, ScrollCaptureState state, int heightPx,
            string hoveredId, string pressedId, bool drawOuterShadow)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float rad = 15f * dpi;
            if (drawOuterShadow) AppleTheme.DrawSoftShadow(g, barRect, rad, 4, 3f);

            RectangleF frame = new RectangleF(barRect.X + 0.5f, barRect.Y + 0.5f, barRect.Width - 1f, barRect.Height - 1f);
            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(frame, rad))
            using (SolidBrush bg = new SolidBrush(_pal.ToolbarBg))
            using (Pen bd = new Pen(_pal.ToolbarBorder, 1f))
            {
                g.FillPath(bg, gp);
                g.DrawPath(bd, gp);
            }

            float padX = 10f * dpi;
            float midY = barRect.Y + barRect.Height * 0.5f;
            float dotD = 8f * dpi;
            Color dotColor;
            string stateLabel;
            switch (state)
            {
                case ScrollCaptureState.Scrolling:
                    dotColor = _pal.Success; stateLabel = "滚动中"; break;
                case ScrollCaptureState.ManualScrolling:
                    dotColor = _pal.Accent; stateLabel = "手动滚动"; break;
                case ScrollCaptureState.ReachedBottom:
                    dotColor = _pal.Accent; stateLabel = "已到底部"; break;
                case ScrollCaptureState.ReachedMaxHeight:
                    dotColor = _pal.Warning; stateLabel = "已达上限"; break;
                default:
                    dotColor = _pal.Warning; stateLabel = "已暂停"; break;
            }

            float dotX = barRect.X + padX;
            using (var halo = new SolidBrush(Color.FromArgb(32, dotColor)))
                g.FillEllipse(halo, dotX - 3f * dpi, midY - dotD * .5f - 3f * dpi, dotD + 6f * dpi, dotD + 6f * dpi);
            using (SolidBrush dotBr = new SolidBrush(dotColor))
            {
                g.FillEllipse(dotBr, dotX, midY - dotD * 0.5f, dotD, dotD);
            }

            string heightSuffix = string.Format("  {0} px", Math.Max(0, heightPx));
            float textX = dotX + dotD + 8f * dpi;
            SizeF stateSz = g.MeasureString(stateLabel, _fontStatus, 200, _sfLeftMid);
            using (SolidBrush primaryBr = new SolidBrush(_pal.TextPrimary))
            using (SolidBrush secondaryBr = new SolidBrush(_pal.TextSecondary))
            {
                RectangleF stateRect = new RectangleF(textX, barRect.Y, stateSz.Width + 2f, barRect.Height);
                g.DrawString(stateLabel, _fontStatus, primaryBr, stateRect, _sfLeftMid);

                RectangleF heightRect = new RectangleF(textX + stateSz.Width - 2f * dpi, barRect.Y, Math.Max(10f, _statusColWidth - (textX - barRect.X - padX) - stateSz.Width + 6f * dpi), barRect.Height);
                g.DrawString(heightSuffix, _fontStatus, secondaryBr, heightRect, _sfLeftMid);
            }

            float sepW = 13f * dpi;
            using (Pen divPen = new Pen(_pal.Divider, 1f))
            {
                float firstDivX = barRect.X + padX + _statusColWidth + sepW * 0.5f;
                g.DrawLine(divPen, firstDivX, barRect.Y + 9f * dpi, firstDivX, barRect.Bottom - 9f * dpi);

                for (int i = 0; i < _buttons.Count; i++)
                {
                    ScrollBarButtonSpec btn = _buttons[i];
                    RectangleF r = new RectangleF(barRect.X + btn.Bounds.X, barRect.Y + btn.Bounds.Y, btn.Bounds.Width, btn.Bounds.Height);
                    bool isHovered = string.Equals(hoveredId, btn.Id, StringComparison.Ordinal);
                    bool isPressed = string.Equals(pressedId, btn.Id, StringComparison.Ordinal);

                    if (btn.IsTogglePill)
                    {
                        bool isResume = (state != ScrollCaptureState.Scrolling && state != ScrollCaptureState.ReachedMaxHeight);
                        bool isDisabled = (state == ScrollCaptureState.ReachedMaxHeight);
                        Color pillFill;
                        Color pillBorder;
                        Color fgColor;

                        if (isDisabled)
                        {
                            pillFill = _pal.CapsuleBg;
                            pillBorder = _pal.CapsuleBorder;
                            fgColor = _pal.TextTertiary;
                        }
                        else if (isResume)
                        {
                            pillFill = (isPressed || isHovered)
                                ? Color.FromArgb(_pal.IsDark ? 84 : 46, _pal.Accent)
                                : _pal.AccentSoft;
                            pillBorder = Color.FromArgb(_pal.IsDark ? 74 : 42, _pal.Accent);
                            fgColor = _pal.IsDark ? Color.FromArgb(143, 203, 255) : _pal.Accent;
                        }
                        else
                        {
                            pillFill = (isPressed || isHovered) ? _pal.CapsuleHover : _pal.CapsuleBg;
                            pillBorder = _pal.CapsuleBorder;
                            fgColor = _pal.TextPrimary;
                        }

                        using (GraphicsPath bgp = AppleTheme.BuildRoundedRect(r, (btn.IsPrimaryAccent ? 17f : 10f) * dpi))
                        using (SolidBrush br = new SolidBrush(pillFill))
                        using (Pen bp = new Pen(pillBorder, 1f))
                        {
                            g.FillPath(br, bgp);
                            g.DrawPath(bp, bgp);
                        }

                        float iconSz = 13f * dpi;
                        Font lblFont = isResume ? _fontToggleBold : _fontToggle;
                        string lbl = btn.Label ?? "";
                        SizeF lblSz = g.MeasureString(lbl, lblFont, 120, _sfCenter);
                        float gap = 3.5f * dpi;
                        float contentW = iconSz + gap + lblSz.Width;
                        float startX = r.X + (r.Width - contentW) * 0.5f;
                        RectangleF iconRect = new RectangleF(startX, r.Y + (r.Height - iconSz) * 0.5f, iconSz, iconSz);
                        AppleVectorIcons.Draw(g, btn.Icon, iconRect, fgColor, 1.55f * dpi);

                        using (SolidBrush tBr = new SolidBrush(fgColor))
                        {
                            RectangleF txtRect = new RectangleF(startX + iconSz + gap - 1f * dpi, r.Y, lblSz.Width + 2f, r.Height);
                            g.DrawString(lbl, lblFont, tBr, txtRect, _sfCenter);
                        }
                    }
                    else
                    {
                        if (btn.IsPrimaryAccent)
                        {
                            using (GraphicsPath bgp = AppleTheme.BuildRoundedRect(r, (btn.IsPrimaryAccent ? 17f : 10f) * dpi))
                            using (SolidBrush br = new SolidBrush((isHovered || isPressed) ? _pal.AccentHover : _pal.Accent))
                            {
                                g.FillPath(br, bgp);
                            }
                        }
                        else if (isPressed)
                        {
                            using (GraphicsPath bgp = AppleTheme.BuildRoundedRect(r, (btn.IsPrimaryAccent ? 17f : 10f) * dpi))
                            using (SolidBrush br = new SolidBrush(_pal.CapsuleHover))
                            {
                                g.FillPath(br, bgp);
                            }
                        }
                        else if (isHovered)
                        {
                            using (GraphicsPath bgp = AppleTheme.BuildRoundedRect(r, (btn.IsPrimaryAccent ? 17f : 10f) * dpi))
                            using (SolidBrush br = new SolidBrush(_pal.ToolbarHover))
                            {
                                g.FillPath(br, bgp);
                            }
                        }

                        Color iconColor = btn.IsPrimaryAccent
                            ? Color.White
                            : (btn.IsDangerHover && isHovered ? _pal.Danger : _pal.TextPrimary);
                        float iconSide = 20f * dpi;
                        RectangleF iconRect = new RectangleF(
                            r.X + (r.Width - iconSide) * 0.5f,
                            r.Y + (r.Height - iconSide) * 0.5f,
                            iconSide, iconSide);
                        AppleVectorIcons.Draw(g, btn.Icon, iconRect, iconColor, (btn.IsPrimaryAccent ? 1.85f : 1.55f) * dpi);
                    }

                    if (btn.IsSeparatorAfter)
                    {
                        float sx = r.Right + 3f * dpi + (sepW - 3f * dpi) * 0.5f;
                        g.DrawLine(divPen, sx, barRect.Y + 9f * dpi, sx, barRect.Bottom - 9f * dpi);
                    }
                }
            }
        }

        // Keep the engine alive while saving/copying. A cancelled dialog or rejected copy
        // must not discard the only stitched image. The caller borrows the bitmap.
        internal Func<ScrollFinishAction, Bitmap, bool> TryCommitOutput { get; set; }

        private void FinishWith(ScrollFinishAction action)
        {
            // The first frame arrives on the startup timer. Do not close with a null image
            // or unregister the session keys if confirm arrives before that tick.
            if (_isClosing || _engine.TotalHeight == 0) return;
            _isClosing = true;
            StopAllTimersAndInputs();
            Bitmap finalImg = null;
            bool committed = false;
            try
            {
                finalImg = _engine.BuildFinalImage();
                if (finalImg == null) throw new InvalidOperationException("没有可用的长图");
                if ((action == ScrollFinishAction.SavePng || action == ScrollFinishAction.CopyToClipboard) &&
                    TryCommitOutput != null && !TryCommitOutput(action, finalImg)) return;
                Outcome = new ScrollCaptureOutcome { Action = action, Image = finalImg };
                committed = true;
            }
            catch (Exception ex)
            {
                if (!_headlessTestMode)
                    MessageBox.Show(this, "长图处理失败，已保留拼接结果。请重试。\n" + ex.Message,
                        "SnapDeck", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                if (!committed)
                {
                    if (finalImg != null) finalImg.Dispose();
                    if (!IsDisposed && !Disposing)
                    {
                        _isClosing = false;
                        if (_state != ScrollCaptureState.ReachedMaxHeight) TransitionToState(ScrollCaptureState.Paused);
                        if (!_headlessTestMode)
                        {
                            if (_frameForm != null) _frameForm.Show();
                            if (_previewForm != null) _previewForm.Show();
                            RegisterRawMouse(true);
                            RegisterScrollHotkeys();
                        }
                    }
                }
            }
            if (!committed) return;
            if (!_headlessTestMode) Close();
        }

        private void CancelCapture()
        {
            if (_isClosing) return;
            _isClosing = true;
            StopAllTimersAndInputs();
            Outcome = new ScrollCaptureOutcome { Action = ScrollFinishAction.Cancelled };
            if (!_headlessTestMode) Close();
        }

        private void StopAllTimersAndInputs()
        {
            _startupTimer.Stop();
            _autoScrollTimer.Stop();
            _settleTimer.Stop();
            _manualCaptureDebounce.Stop();
            _manualIdleTimer.Stop();
            UnregisterScrollHotkeys();
            if (_rawMouseRegistered) RegisterRawMouse(false);
            if (_tooltipForm != null) _tooltipForm.HideTooltip();
            if (_previewForm != null && !_previewForm.IsDisposed) _previewForm.Hide();
            if (_frameForm != null && !_frameForm.IsDisposed) _frameForm.Hide();
        }

        // --- Headless Test & Visual Showcase Verification Helpers ---

        internal void FeedFrameForTest(Bitmap frame)
        {
            ScrollFrameResult r = _engine.AddFrame(frame);
            if (r != null && r.TotalHeight > 0)
            {
                _displayHeightPx = r.TotalHeight;
                if (r.Status == ScrollFrameStatus.FirstFrame || r.Status == ScrollFrameStatus.Stitched || r.Status == ScrollFrameStatus.ReachedMaxHeight)
                    UpdateLivePreview();
            }
            if (_state == ScrollCaptureState.Scrolling) HandleAutoFrameResult(r);
            else if (r != null && r.Status == ScrollFrameStatus.ReachedMaxHeight) TransitionToState(ScrollCaptureState.ReachedMaxHeight);
        }

        internal void SimulateHoverOverButtonForTest(string btnId)
        {
            for (int i = 0; i < _buttons.Count; i++)
            {
                if (_buttons[i].Id == btnId)
                {
                    Point center = new Point((int)Math.Round(_buttons[i].Bounds.X + _buttons[i].Bounds.Width * 0.5f),
                                             (int)Math.Round(_buttons[i].Bounds.Y + _buttons[i].Bounds.Height * 0.5f));
                    OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, center.X, center.Y, 0));
                    return;
                }
            }
        }

        internal void SimulateClickButtonForTest(string btnId)
        {
            for (int i = 0; i < _buttons.Count; i++)
            {
                if (_buttons[i].Id == btnId)
                {
                    Point center = new Point((int)Math.Round(_buttons[i].Bounds.X + _buttons[i].Bounds.Width * 0.5f),
                                             (int)Math.Round(_buttons[i].Bounds.Y + _buttons[i].Bounds.Height * 0.5f));
                    OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, center.X, center.Y, 0));
                    OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, center.X, center.Y, 0));
                    return;
                }
            }
        }

        internal void SimulateManualWheelForTest()
        {
            OnManualWheelDetected();
        }

        internal void SimulateManualIdleEndForTest()
        {
            OnManualIdleTick(this, EventArgs.Empty);
        }

        internal void StartAutoTimerForTest()
        {
            _state = ScrollCaptureState.Scrolling;
            UpdateToggleButtonSpec();
            _autoScrollTimer.Start();
        }

        internal bool VerifyNonActivatingStyleForTest()
        {
            int ex = CreateParams.ExStyle;
            return ShowWithoutActivation && ((ex & (WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW)) == (WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        }

        internal bool VerifyPreviewNonActivatingAndAffinityForTest()
        {
            if (_previewForm == null || _previewForm.IsDisposed) return false;
            if (!_previewForm.VerifyNonActivatingStyle()) return false;
            // Trigger handle creation offscreen to verify real Win32 WDA_EXCLUDEFROMCAPTURE call succeeds
            IntPtr h = _previewForm.Handle;
            return h != IntPtr.Zero && _previewForm.DisplayAffinityApplied;
        }

        /// <summary>
        /// Renders a crisp high-DPI visual showcase image of all 3 core states ("自动滚动中", "已暂停", "已到底部")
        /// in both Light &amp; Dark mode for pixel-level visual quality verification.
        /// </summary>
        public static Bitmap RenderThreeStateShowcaseBitmap(bool isDark, float dpiScale)
        {
            float dpi = dpiScale <= 0f ? 1.5f : dpiScale;
            using (ScrollCaptureOverlay probe = new ScrollCaptureOverlay(new Rectangle(100, 100, 800, 600), true, isDark))
            {
                probe._dpi = dpi;
                Size barSz = probe.ComputeBarSize(dpi);
                probe.Size = barSz;
                probe.LayoutButtons(dpi);

                int padX = AppleTheme.S(28, dpi);
                int padY = AppleTheme.S(24, dpi);
                int titleH = AppleTheme.S(28, dpi);
                int rowLabelH = AppleTheme.S(20, dpi);
                int tooltipRoom = AppleTheme.S(30, dpi);
                int rowGap = AppleTheme.S(18, dpi);

                int canvasW = barSz.Width + padX * 2;
                int rowH = rowLabelH + tooltipRoom + barSz.Height + rowGap;
                int canvasH = padY * 2 + titleH + rowH * 3;

                Bitmap bmp = new Bitmap(canvasW, canvasH, PixelFormat.Format24bppRgb);
                bmp.SetResolution(96f * dpi, 96f * dpi);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    g.Clear(isDark ? Color.FromArgb(255, 22, 24, 30) : Color.FromArgb(255, 236, 240, 246));

                    using (Font fHeader = AppleTheme.CreateFont(10.5f, FontStyle.Bold))
                    using (Font fRow = AppleTheme.CreateFont(8.5f, FontStyle.Regular))
                    using (Font fTip = AppleTheme.CreateFont(8.3f, FontStyle.Regular))
                    using (SolidBrush tPri = new SolidBrush(isDark ? Color.FromArgb(245, 245, 247) : Color.FromArgb(29, 29, 31)))
                    using (SolidBrush tSec = new SolidBrush(isDark ? Color.FromArgb(158, 158, 165) : Color.FromArgb(95, 95, 102)))
                    using (SolidBrush tipBg = new SolidBrush(Color.FromArgb(236, 28, 28, 32)))
                    using (SolidBrush tipFg = new SolidBrush(Color.FromArgb(245, 245, 247)))
                    {
                        string hdr = string.Format("SnapDeck v3.3.9 长截图悬浮控制条 · {0} · {1:0}% DPI", isDark ? "深色模式" : "浅色模式", dpi * 100f);
                        g.DrawString(hdr, fHeader, tPri, padX, padY - 4);

                        ScrollCaptureState[] states = new ScrollCaptureState[]
                        {
                            ScrollCaptureState.Scrolling,
                            ScrollCaptureState.Paused,
                            ScrollCaptureState.ReachedBottom
                        };
                        string[] captions = new string[]
                        {
                            "状态 1：自动滚动中（悬停「暂停」不锁死、右端蓝色 ✓ 一键复制）",
                            "状态 2：已暂停 / 手动微调态（高亮「▶ 继续」按钮，随时点击恢复滚动）",
                            "状态 3：已到底部待确认态（保留「▶ 继续」与全部出口，悬停 ✓ 展示提示）"
                        };
                        int[] heights = new int[] { 2480, 3620, 5140 };
                        string[] hovers = new string[] { "toggle", null, "confirm" };

                        for (int idx = 0; idx < 3; idx++)
                        {
                            float y0 = padY + titleH + idx * rowH;
                            g.DrawString(captions[idx], fRow, tSec, padX, y0);

                            probe._state = states[idx];
                            probe.UpdateToggleButtonSpec();

                            RectangleF barRect = new RectangleF(padX, y0 + rowLabelH + tooltipRoom, barSz.Width, barSz.Height);
                            probe.RenderToolbarSurface(g, barRect, dpi, states[idx], heights[idx], hovers[idx], null, true);

                            if (!string.IsNullOrEmpty(hovers[idx]))
                            {
                                for (int bi = 0; bi < probe._buttons.Count; bi++)
                                {
                                    ScrollBarButtonSpec btn = probe._buttons[bi];
                                    if (btn.Id != hovers[idx]) continue;
                                    SizeF tsz = g.MeasureString(btn.Tooltip, fTip, 400, probe._sfCenter);
                                    float tw = (float)Math.Ceiling(tsz.Width) + 14f * dpi;
                                    float th = 22f * dpi;
                                    float bx = barRect.X + btn.Bounds.X + (btn.Bounds.Width - tw) * 0.5f;
                                    bx = Math.Max(8f, Math.Min(canvasW - tw - 8f, bx));
                                    float by = barRect.Top - th - 6f * dpi;
                                    RectangleF tr = new RectangleF(bx, by, tw, th);
                                    using (GraphicsPath tgp = AppleTheme.BuildRoundedRect(tr, 6f * dpi))
                                        g.FillPath(tipBg, tgp);
                                    g.DrawString(btn.Tooltip, fTip, tipFg, tr, probe._sfCenter);
                                    break;
                                }
                            }
                        }
                    }
                }
                return bmp;
            }
        }

        /// <summary>
        /// Renders a pixel-accurate combined UI showcase of the full v3.3.9 scrolling capture workspace:
        /// hollow Apple-blue selection frame + real stitched side live-preview panel (bottom-anchored with fade
        /// &amp; scroll indicator) + floating capsule toolbar, at arbitrary DPI scale &amp; light/dark theme.
        /// </summary>
        public static Bitmap RenderCombinedShowcaseBitmap(bool isDark, float dpiScale, ScrollCaptureState state, bool flipLeftDemo = false)
        {
            float dpi = dpiScale <= 0f ? 1.5f : dpiScale;
            int canvasW = AppleTheme.S(960, dpi);
            int canvasH = AppleTheme.S(580, dpi);
            Rectangle workArea = new Rectangle(0, 0, canvasW, canvasH);

            int selW = AppleTheme.S(560, dpi);
            int selH = AppleTheme.S(410, dpi);
            int selX = flipLeftDemo ? (canvasW - selW - AppleTheme.S(26, dpi)) : AppleTheme.S(44, dpi);
            int selY = AppleTheme.S(64, dpi);
            Rectangle captureRect = new Rectangle(selX, selY, selW, selH);

            // Build a rich multi-section mock document (tall enough to demonstrate tail-anchored live preview!)
            int mockDocH = selH * 4;
            using (Bitmap mockDoc = new Bitmap(selW, mockDocH, PixelFormat.Format24bppRgb))
            {
                mockDoc.SetResolution(96f * dpi, 96f * dpi);
                using (Graphics dg = Graphics.FromImage(mockDoc))
                {
                    dg.SmoothingMode = SmoothingMode.AntiAlias;
                    dg.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    dg.Clear(isDark ? Color.FromArgb(255, 32, 34, 40) : Color.White);

                    using (Font fH = AppleTheme.CreateFont(11f, FontStyle.Bold))
                    using (Font fB = AppleTheme.CreateFont(8.8f, FontStyle.Regular))
                    using (SolidBrush tPri = new SolidBrush(isDark ? Color.FromArgb(242, 242, 246) : Color.FromArgb(29, 29, 31)))
                    using (SolidBrush tSec = new SolidBrush(isDark ? Color.FromArgb(156, 160, 170) : Color.FromArgb(100, 102, 110)))
                    using (SolidBrush cardBg = new SolidBrush(isDark ? Color.FromArgb(255, 44, 46, 54) : Color.FromArgb(255, 245, 247, 250)))
                    using (Pen gridPen = new Pen(isDark ? Color.FromArgb(255, 72, 76, 88) : Color.FromArgb(255, 210, 216, 224), 1f))
                    {
                        int pad = AppleTheme.S(22, dpi);
                        int rowStep = AppleTheme.S(52, dpi);
                        int rows = (mockDocH - pad * 2) / rowStep;
                        for (int i = 0; i < rows; i++)
                        {
                            int y = pad + i * rowStep;
                            if (i % 6 == 0)
                            {
                                using (SolidBrush bar = new SolidBrush(Color.FromArgb(255, 0, 122, 255)))
                                    dg.FillRectangle(bar, pad, y + AppleTheme.S(4, dpi), AppleTheme.S(4, dpi), AppleTheme.S(20, dpi));
                                dg.DrawString(string.Format("第 {0} 章节 · 季度核心业务指标明细", (i / 6) + 1), fH, tPri, pad + AppleTheme.S(12, dpi), y + AppleTheme.S(2, dpi));
                            }
                            else
                            {
                                Rectangle r = new Rectangle(pad, y, selW - pad * 2, rowStep - AppleTheme.S(8, dpi));
                                dg.FillRectangle(cardBg, r);
                                dg.DrawRectangle(gridPen, r);
                                int c1 = r.X + (int)(r.Width * 0.44f);
                                int c2 = r.X + (int)(r.Width * 0.72f);
                                dg.DrawLine(gridPen, c1, r.Top, c1, r.Bottom);
                                dg.DrawLine(gridPen, c2, r.Top, c2, r.Bottom);
                                dg.DrawString(string.Format("项目条目 #{0:00}（无隔断拼接）", i), fB, tPri, r.X + AppleTheme.S(10, dpi), r.Y + AppleTheme.S(11, dpi));
                                dg.DrawString(string.Format("¥{0:N0}.00", 1200 + i * 350), fB, tSec, c1 + AppleTheme.S(10, dpi), r.Y + AppleTheme.S(11, dpi));
                                dg.DrawString(string.Format("+{0:F1}%", 8.5 + (i % 9) * 1.7), fB, Brushes.SeaGreen, c2 + AppleTheme.S(10, dpi), r.Y + AppleTheme.S(11, dpi));
                            }
                        }
                    }
                }

                using (ScrollCaptureOverlay probe = new ScrollCaptureOverlay(captureRect, true, isDark, workArea))
                {
                    probe._dpi = dpi;
                    Size barSz = probe.ComputeBarSize(dpi);
                    Point barLoc = ComputeOptimalBarLocation(captureRect, barSz, workArea, dpi);
                    probe.Bounds = new Rectangle(barLoc, barSz);
                    probe.LayoutButtons(dpi);

                    Rectangle prevBounds = ComputeOptimalPreviewBounds(captureRect, probe.Bounds, workArea, dpi);

                    // Feed real stitched frames into engine to generate an authentic tail-anchored preview slice!
                    using (ScrollCaptureEngine simEngine = new ScrollCaptureEngine())
                    {
                        int stride = Math.Max(60, selH / 3);
                        for (int off = 0; off <= mockDocH - selH; off += stride)
                        {
                            using (Bitmap f = new Bitmap(selW, selH, PixelFormat.Format24bppRgb))
                            {
                                using (Graphics fg = Graphics.FromImage(f))
                                    fg.DrawImage(mockDoc, new Rectangle(0, 0, selW, selH), new Rectangle(0, off, selW, selH), GraphicsUnit.Pixel);
                                simEngine.AddFrame(f);
                            }
                        }

                        int vpPad = AppleTheme.S(8, dpi);
                        int vpHdr = AppleTheme.S(30, dpi);
                        int vpW = Math.Max(16, prevBounds.Width - vpPad * 2);
                        int vpH = Math.Max(16, prevBounds.Height - vpHdr - vpPad * 2);
                        bool clipped;
                        double visFrac;
                        using (Bitmap slice = simEngine.RenderLivePreviewSlice(vpW, vpH, out clipped, out visFrac))
                        {
                            Bitmap canvas = new Bitmap(canvasW, canvasH, PixelFormat.Format24bppRgb);
                            canvas.SetResolution(96f * dpi, 96f * dpi);
                            using (Graphics g = Graphics.FromImage(canvas))
                            {
                                g.SmoothingMode = SmoothingMode.AntiAlias;
                                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                                g.Clear(isDark ? Color.FromArgb(255, 20, 22, 28) : Color.FromArgb(255, 228, 234, 242));

                                using (Font fTitle = AppleTheme.CreateFont(9.6f, FontStyle.Bold))
                                using (Font fPTitle = AppleTheme.CreateFont(8.2f, FontStyle.Bold))
                                using (Font fPMeta = AppleTheme.CreateFont(7.8f, FontStyle.Regular))
                                using (SolidBrush tPri = new SolidBrush(isDark ? Color.FromArgb(245, 245, 247) : Color.FromArgb(29, 29, 31)))
                                using (StringFormat sfL = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                                using (StringFormat sfR = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
                                {
                                    string caption = string.Format("SnapDeck v3.3.9 完整组合验收 · {0} · {1:0}% DPI · {2}",
                                        isDark ? "深色" : "浅色", dpi * 100f, flipLeftDemo ? "右侧空间不足自动左翻" : "默认右侧实时预览");
                                    g.DrawString(caption, fTitle, tPri, AppleTheme.S(24, dpi), AppleTheme.S(18, dpi));

                                    // 1. Current document viewport inside captureRect + outer hollow Apple-Blue border
                                    g.DrawImage(mockDoc, captureRect, new Rectangle(0, mockDocH - selH, selW, selH), GraphicsUnit.Pixel);
                                    int padFrame = AppleTheme.S(4, dpi);
                                    using (Pen bp = new Pen(Color.FromArgb(255, 0, 122, 255), 2.2f * dpi))
                                        g.DrawRectangle(bp, captureRect.X - padFrame, captureRect.Y - padFrame, captureRect.Width + padFrame * 2, captureRect.Height + padFrame * 2);

                                    // 2. Side Live Preview Card
                                    if (!prevBounds.IsEmpty)
                                    {
                                        ScrollPreviewPanelForm.RenderPreviewCardSurface(
                                            g, prevBounds, dpi, probe._pal, fPTitle, fPMeta, sfL, sfR,
                                            slice, simEngine.TotalWidth, simEngine.TotalHeight, clipped, visFrac, state, true);
                                    }

                                    // 3. Floating Capsule Toolbar
                                    probe._state = state;
                                    probe.UpdateToggleButtonSpec();
                                    probe.RenderToolbarSurface(g, probe.Bounds, dpi, state, simEngine.TotalHeight, null, null, true);
                                }
                            }
                            return canvas;
                        }
                    }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _isClosing = true;
                StopAllTimersAndInputs();
                if (_startupTimer != null) _startupTimer.Dispose();
                if (_autoScrollTimer != null) _autoScrollTimer.Dispose();
                if (_settleTimer != null) _settleTimer.Dispose();
                if (_manualCaptureDebounce != null) _manualCaptureDebounce.Dispose();
                if (_manualIdleTimer != null) _manualIdleTimer.Dispose();
                if (_frameForm != null && !_frameForm.IsDisposed) { _frameForm.Close(); _frameForm.Dispose(); }
                if (_previewForm != null && !_previewForm.IsDisposed) { _previewForm.Close(); _previewForm.Dispose(); }
                if (_tooltipForm != null && !_tooltipForm.IsDisposed) { _tooltipForm.Close(); _tooltipForm.Dispose(); }
                if (_fontStatus != null) { _fontStatus.Dispose(); _fontStatus = null; }
                if (_fontToggle != null) { _fontToggle.Dispose(); _fontToggle = null; }
                if (_fontToggleBold != null) { _fontToggleBold.Dispose(); _fontToggleBold = null; }
                if (_sfLeftMid != null) { _sfLeftMid.Dispose(); _sfLeftMid = null; }
                if (_sfCenter != null) { _sfCenter.Dispose(); _sfCenter = null; }
                _engine.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
