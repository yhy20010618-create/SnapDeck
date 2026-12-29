using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TableClipImg
{
    public enum CaptureLaunchMode
    {
        Standard,
        OcrSelect,
        SilentOcr
    }

    public enum CaptureOutcomeKind
    {
        Cancelled,
        CopyToClipboard,
        Pin,
        Ocr,
        SilentOcr,
        ScrollCapture,
        SavedToFile
    }

    public sealed class CaptureResult : IDisposable
    {
        public CaptureOutcomeKind Outcome;
        public Bitmap Image;
        public Rectangle ScreenSelectionRect;
        public string SavedPath;

        public void Dispose()
        {
            if (Image != null)
            {
                Image.Dispose();
                Image = null;
            }
        }
    }

    internal sealed class ToolbarButtonSpec
    {
        public string Id;
        public string Tooltip;
        public VectorIcon Icon;
        public bool IsSeparatorAfter;
        public bool IsPrimaryAccent;
        public RectangleF Bounds;
    }

    /// <summary>
    /// Multiline IME-aware TextBox for inline vector text annotations:
    /// tracks WM_IME_STARTCOMPOSITION / WM_IME_ENDCOMPOSITION so pressing Enter during Chinese IME
    /// candidate composition commits IME text rather than prematurely closing the editor.
    /// </summary>
    internal sealed class ImeAwareAnnotationTextBox : TextBox
    {
        private const int WM_IME_STARTCOMPOSITION = 0x010D;
        private const int WM_IME_ENDCOMPOSITION = 0x010E;

        public bool IsImeComposing { get; private set; }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_IME_STARTCOMPOSITION)
            {
                IsImeComposing = true;
            }
            else if (m.Msg == WM_IME_ENDCOMPOSITION)
            {
                IsImeComposing = false;
            }
            base.WndProc(ref m);
        }
    }

    /// <summary>
    /// Ultra-fast multi-monitor high-DPI capture overlay with smart window/control detection,
    /// Apple loupe color picker, pure vector annotations, and self-drawn macOS capsule toolbar.
    /// </summary>
    public sealed class CaptureOverlayForm : Form, IThemedWindow
    {
        private enum OverlayPhase
        {
            IdleHover,
            DraggingNew,
            Selected,
            MovingSelection,
            ResizingSelection,
            DrawingAnnotation,
            MovingAnnotation,
            ResizingAnnotation
        }

        private static readonly Color[] AppleAnnotationColors = new Color[]
        {
            Color.FromArgb(255, 255, 59, 48),   // Apple Red
            Color.FromArgb(255, 255, 149, 0),   // Apple Orange
            Color.FromArgb(255, 255, 204, 0),   // Apple Yellow
            Color.FromArgb(255, 52, 199, 89),   // Apple Green
            Color.FromArgb(255, 0, 122, 255),   // Apple Blue
            Color.FromArgb(255, 29, 29, 31)     // Apple Graphite Black
        };

        private static readonly float[] StrokeSizes = new float[] { 2.2f, 4.0f, 7.0f };
        private static readonly float[] TextSizesPt = new float[] { 13f, 17f, 24f };

        private readonly CaptureLaunchMode _launchMode;
        private readonly ScreenSnapshot _snapshot;
        private readonly WindowDetector _detector;
        void IThemedWindow.ApplyTheme(bool dark)
        {
            if (_pal.IsDark == dark) return;
            _pal = ApplePalette.Create(dark);
            if (_brushToolbarBg == null) return;
            _brushToolbarBg.Color = _pal.ToolbarBg;
            _penToolbarBorder.Color = _pal.ToolbarBorder;
            _penDivider.Color = _pal.Divider;
            _brushAccent.Color = _pal.Accent;
            _brushAccentHover.Color = _pal.AccentHover;
            _brushToolbarHover.Color = _pal.ToolbarHover;
            _brushToolbarActiveBg.Color = _pal.ToolbarActiveBg;
            _brushCapsuleBg.Color = _pal.CapsuleBg;
            _brushCardBg.Color = _pal.CardBg;
            _brushTextPrimary.Color = _pal.TextPrimary;
            _brushTextSecondary.Color = _pal.TextSecondary;
            Invalidate();
        }

        private ApplePalette _pal;
        private readonly AnnotationDocument _doc = new AnnotationDocument();
        private readonly bool _fixedBitmapMode;
        private Bitmap _fullResSourceBitmap;
        private double _fixedScaleX = 1.0;
        private double _fixedScaleY = 1.0;

        // Pre-baked Format32bppPArgb fast blit bases (owned by _snapshot)
        private Bitmap _brightBase;
        private Bitmap _dimmedBase;

        private Bitmap _selectionBaseCrop;
        private Rectangle _selectionBaseRect = Rectangle.Empty;

        // Reusable zero-allocation loupe & GDI+ paint cache (0 per-frame GC / GDI churn)
        private const int LoupeGridN = 11;
        private Bitmap _loupeMiniBmp;
        private readonly byte[] _loupeMiniBytes = new byte[LoupeGridN * LoupeGridN * 4];
        private Font _fontSizePill;
        private Font _fontLoupeTop;
        private Font _fontLoupeSub;
        private Font _fontTooltip;
        private Font _fontSubbar;
        private Pen _penFrameHover;
        private Pen _penFrameSel;
        private SolidBrush _brushHandleFill;
        private Pen _penHandleStroke;
        private SolidBrush _brushPillBg;
        private Pen _penPillBorder;
        private SolidBrush _brushLoupeBg;
        private Pen _penLoupeBorder;
        private Pen _penLoupeGrid;
        private Pen _penLoupeCross;
        private SolidBrush _brushLoupeSwatch;
        private Pen _penLoupeSwatchRim;
        private SolidBrush _brushTooltipBg;
        private SolidBrush _brushToolbarBg;
        private Pen _penToolbarBorder;
        private Pen _penDivider;
        private SolidBrush _brushAccent;
        private SolidBrush _brushAccentHover;
        private SolidBrush _brushToolbarHover;
        private SolidBrush _brushToolbarActiveBg;
        private SolidBrush _brushCapsuleBg;
        private SolidBrush _brushCardBg;
        private SolidBrush _brushTextPrimary;
        private SolidBrush _brushTextSecondary;
        private SolidBrush _brushWhite;
        private SolidBrush _brushLoupeSubText;
        private StringFormat _sfCenter;
        private StringFormat _sfLeftMid;

        // Persistent incremental compose backbuffer (zero per-frame fullscreen redraw -> < 1ms at 1080p/1440p!)
        private IntPtr _composeMemDc = IntPtr.Zero;
        private IntPtr _composeDib = IntPtr.Zero;
        private IntPtr _composeOldObj = IntPtr.Zero;
        private IntPtr _composeBitsPtr = IntPtr.Zero;
        private int _composeW = 0;
        private int _composeH = 0;
        private bool _composeInitialized = false;
        private bool _composeFullDirty = true;
        private bool _composeDynamicDirty = false;
        private bool _suppressFullDirtyOnInvalidate = false;
        private Rectangle _prevComposedActive = Rectangle.Empty;
        private Rectangle _prevComposedPill = Rectangle.Empty;
        private Rectangle _prevComposedLoupe = Rectangle.Empty;
        private bool _prevComposedHadHandles = false;
        private bool _prevComposedHadToolbar = false;
        private readonly List<Rectangle> _frameDirtyRects = new List<Rectangle>(24);

        // Dirty-rect tracking for sub-millisecond drag/hover repaints
        private Rectangle _lastDirtyActive = Rectangle.Empty;
        private Rectangle _lastDirtyLoupe = Rectangle.Empty;
        private Rectangle _lastDirtyPill = Rectangle.Empty;

        private OverlayPhase _phase = OverlayPhase.IdleHover;
        private Rectangle _selection = Rectangle.Empty;
        private Rectangle _hoverCandidate = Rectangle.Empty;
        private List<Rectangle> _hoverStack = new List<Rectangle>();
        private int _hoverStackIndex = 0;

        private Point _cursorClient = Point.Empty;
        private Point _dragStartClient = Point.Empty;
        private Rectangle _dragStartSelection = Rectangle.Empty;
        private int _activeResizeHandle = -1;
        private bool _showRgbFormat = false;

        // Annotation state
        private AnnotationTool _activeTool = AnnotationTool.None;
        private int _colorIndex = 0; // Default Apple Red
        private int _sizeIndex = 1;  // Default Medium
        private bool _mosaicBlurMode = false;
        private AnnotationItem _activeDrawingItem = null;
        private PointF _lastAnnoDragPt = PointF.Empty;
        private bool _annotationDragStarted;
        private int _activeAnnoHandle = -1;

        // Inline text editor
        private ImeAwareAnnotationTextBox _textEditor;
        private TextAnnotation _editingTextAnno;
        private bool _isEditingExistingText;

        // Self-drawn macOS capsule toolbar layout cache
        private readonly List<ToolbarButtonSpec> _toolbarButtons = new List<ToolbarButtonSpec>();
        private RectangleF _toolbarRect = RectangleF.Empty;
        private RectangleF _subbarRect = RectangleF.Empty;
        private readonly RectangleF[] _colorDotRects = new RectangleF[6];
        private readonly RectangleF[] _sizeDotRects = new RectangleF[3];
        private RectangleF _mosaicSegMosaic = RectangleF.Empty;
        private RectangleF _mosaicSegBlur = RectangleF.Empty;
        private string _hoveredBtnId = null;

        private DateTime _lastSelectionClickUtc = DateTime.MinValue;
        private Point _lastSelectionClickPt = Point.Empty;

        public CaptureResult Result { get; private set; }

        public CaptureOverlayForm(ScreenSnapshot snapshot, WindowDetector detector, CaptureLaunchMode launchMode)
            : this(snapshot, detector, launchMode, false, null)
        {
        }

        private CaptureOverlayForm(ScreenSnapshot snapshot, WindowDetector detector, CaptureLaunchMode launchMode, bool fixedBitmapMode, bool? overrideDarkMode = null)
        {
            _snapshot = snapshot;
            _detector = detector;
            _launchMode = launchMode;
            _fixedBitmapMode = fixedBitmapMode;
            _pal = ApplePalette.Create(overrideDarkMode.HasValue ? overrideDarkMode.Value : AppleTheme.IsDarkMode());
            Result = new CaptureResult { Outcome = CaptureOutcomeKind.Cancelled };

            if (_snapshot != null)
            {
                _snapshot.EnsureFastBuffers();
                if (!_snapshot.HasNativeBlitSurfaces)
                {
                    _brightBase = _snapshot.Image;
                    _dimmedBase = _snapshot.DimmedImage;
                }
            }

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = _snapshot.VirtualBounds;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = false; // Uses persistent native incremental _composeMemDc double-buffer
            KeyPreview = true;
            Cursor = Cursors.Cross;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);

            InitPaintCache();
            BuildToolbarSpecs();

            if (_detector != null)
            {
                _detector.UiaCandidatesUpdated += OnUiaCandidatesUpdated;
            }

            if (_fixedBitmapMode)
            {
                _selection = new Rectangle(0, 0, _snapshot.PixelWidth, _snapshot.PixelHeight);
                _phase = OverlayPhase.Selected;
                Cursor = Cursors.Default;
            }
            else
            {
                Point curScreen = Cursor.Position;
                _cursorClient = ScreenToOverlayClient(curScreen);
                RefreshHoverAt(curScreen, true);
            }
        }

        private void InitPaintCache()
        {
            DisposePaintCache();

            _loupeMiniBmp = new Bitmap(LoupeGridN, LoupeGridN, PixelFormat.Format32bppPArgb);
            _fontSizePill = new Font("Segoe UI Semibold", 9.5f);
            _fontLoupeTop = new Font("Segoe UI Semibold", 10f);
            _fontLoupeSub = AppleTheme.CreateFont(8.3f, FontStyle.Regular);
            _fontTooltip = AppleTheme.CreateFont(9.5f, FontStyle.Regular);
            _fontSubbar = AppleTheme.CreateFont(8.2f, FontStyle.Regular);

            Color frameCol = Color.FromArgb(255, 0, 122, 255);
            _penFrameHover = new Pen(frameCol, 2.2f);
            _penFrameSel = new Pen(frameCol, 1.6f);
            _brushHandleFill = new SolidBrush(Color.White);
            _penHandleStroke = new Pen(frameCol, 1.5f);
            _brushPillBg = new SolidBrush(Color.FromArgb(230, 26, 30, 39));
            _penPillBorder = new Pen(Color.FromArgb(48, 255, 255, 255), 1f);
            _brushLoupeBg = new SolidBrush(Color.FromArgb(248, 28, 32, 41));
            _penLoupeBorder = new Pen(Color.FromArgb(52, 255, 255, 255), 1f);
            _penLoupeGrid = new Pen(Color.FromArgb(32, 255, 255, 255), 1f);
            _penLoupeCross = new Pen(Color.FromArgb(230, 0, 122, 255), 1.6f);
            _brushLoupeSwatch = new SolidBrush(Color.Black);
            _penLoupeSwatchRim = new Pen(Color.FromArgb(140, 255, 255, 255), 1f);
            _brushTooltipBg = new SolidBrush(Color.FromArgb(244, 28, 32, 41));

            _brushToolbarBg = new SolidBrush(_pal.ToolbarBg);
            _penToolbarBorder = new Pen(_pal.ToolbarBorder, 1f);
            _penDivider = new Pen(_pal.Divider, 1f);
            _brushAccent = new SolidBrush(_pal.Accent);
            _brushAccentHover = new SolidBrush(_pal.AccentHover);
            _brushToolbarHover = new SolidBrush(_pal.ToolbarHover);
            _brushToolbarActiveBg = new SolidBrush(_pal.ToolbarActiveBg);
            _brushCapsuleBg = new SolidBrush(_pal.CapsuleBg);
            _brushCardBg = new SolidBrush(_pal.CardBg);
            _brushTextPrimary = new SolidBrush(_pal.TextPrimary);
            _brushTextSecondary = new SolidBrush(_pal.TextSecondary);
            _brushWhite = new SolidBrush(Color.FromArgb(245, 245, 247));
            _brushLoupeSubText = new SolidBrush(Color.FromArgb(193, 202, 218));

            _sfCenter = new StringFormat(StringFormatFlags.NoWrap);
            _sfCenter.Alignment = StringAlignment.Center;
            _sfCenter.LineAlignment = StringAlignment.Center;
            _sfCenter.Trimming = StringTrimming.None;

            _sfLeftMid = new StringFormat(StringFormatFlags.NoWrap);
            _sfLeftMid.Alignment = StringAlignment.Near;
            _sfLeftMid.LineAlignment = StringAlignment.Center;
            _sfLeftMid.Trimming = StringTrimming.EllipsisCharacter;
        }

        private void DisposePaintCache()
        {
            if (_loupeMiniBmp != null) { _loupeMiniBmp.Dispose(); _loupeMiniBmp = null; }
            if (_fontSizePill != null) { _fontSizePill.Dispose(); _fontSizePill = null; }
            if (_fontLoupeTop != null) { _fontLoupeTop.Dispose(); _fontLoupeTop = null; }
            if (_fontLoupeSub != null) { _fontLoupeSub.Dispose(); _fontLoupeSub = null; }
            if (_fontTooltip != null) { _fontTooltip.Dispose(); _fontTooltip = null; }
            if (_fontSubbar != null) { _fontSubbar.Dispose(); _fontSubbar = null; }
            if (_penFrameHover != null) { _penFrameHover.Dispose(); _penFrameHover = null; }
            if (_penFrameSel != null) { _penFrameSel.Dispose(); _penFrameSel = null; }
            if (_brushHandleFill != null) { _brushHandleFill.Dispose(); _brushHandleFill = null; }
            if (_penHandleStroke != null) { _penHandleStroke.Dispose(); _penHandleStroke = null; }
            if (_brushPillBg != null) { _brushPillBg.Dispose(); _brushPillBg = null; }
            if (_penPillBorder != null) { _penPillBorder.Dispose(); _penPillBorder = null; }
            if (_brushLoupeBg != null) { _brushLoupeBg.Dispose(); _brushLoupeBg = null; }
            if (_penLoupeBorder != null) { _penLoupeBorder.Dispose(); _penLoupeBorder = null; }
            if (_penLoupeGrid != null) { _penLoupeGrid.Dispose(); _penLoupeGrid = null; }
            if (_penLoupeCross != null) { _penLoupeCross.Dispose(); _penLoupeCross = null; }
            if (_brushLoupeSwatch != null) { _brushLoupeSwatch.Dispose(); _brushLoupeSwatch = null; }
            if (_penLoupeSwatchRim != null) { _penLoupeSwatchRim.Dispose(); _penLoupeSwatchRim = null; }
            if (_brushTooltipBg != null) { _brushTooltipBg.Dispose(); _brushTooltipBg = null; }
            if (_brushToolbarBg != null) { _brushToolbarBg.Dispose(); _brushToolbarBg = null; }
            if (_penToolbarBorder != null) { _penToolbarBorder.Dispose(); _penToolbarBorder = null; }
            if (_penDivider != null) { _penDivider.Dispose(); _penDivider = null; }
            if (_brushAccent != null) { _brushAccent.Dispose(); _brushAccent = null; }
            if (_brushAccentHover != null) { _brushAccentHover.Dispose(); _brushAccentHover = null; }
            if (_brushToolbarHover != null) { _brushToolbarHover.Dispose(); _brushToolbarHover = null; }
            if (_brushToolbarActiveBg != null) { _brushToolbarActiveBg.Dispose(); _brushToolbarActiveBg = null; }
            if (_brushCapsuleBg != null) { _brushCapsuleBg.Dispose(); _brushCapsuleBg = null; }
            if (_brushCardBg != null) { _brushCardBg.Dispose(); _brushCardBg = null; }
            if (_brushTextPrimary != null) { _brushTextPrimary.Dispose(); _brushTextPrimary = null; }
            if (_brushTextSecondary != null) { _brushTextSecondary.Dispose(); _brushTextSecondary = null; }
            if (_brushWhite != null) { _brushWhite.Dispose(); _brushWhite = null; }
            if (_brushLoupeSubText != null) { _brushLoupeSubText.Dispose(); _brushLoupeSubText = null; }
            if (_sfCenter != null) { _sfCenter.Dispose(); _sfCenter = null; }
            if (_sfLeftMid != null) { _sfLeftMid.Dispose(); _sfLeftMid = null; }
        }

        /// <summary>
        /// Opens a standalone Apple annotation editor window for an existing bitmap (Pin secondary edit or ScrollCapture edit).
        /// </summary>
        public static Bitmap EditBitmapDialog(Bitmap inputBitmap, bool allowPinButton, out bool pinRequested)
        {
            pinRequested = false;
            if (inputBitmap == null) return null;

            Screen scr = Screen.FromPoint(Cursor.Position);
            Rectangle wa = scr.WorkingArea;

            // Give breathing room around the image for the floating Apple capsule toolbar
            int padX = 48;
            int padTop = 36;
            int padBottom = 108;
            int canvasW = Math.Min(wa.Width - 20, Math.Max(inputBitmap.Width + padX * 2, 660));
            int canvasH = Math.Min(wa.Height - 20, Math.Max(inputBitmap.Height + padTop + padBottom, 260));
            int winX = wa.X + (wa.Width - canvasW) / 2;
            int winY = wa.Y + (wa.Height - canvasH) / 2;

            // Compose clean dark translucent backdrop with the bitmap centered
            Bitmap backdrop = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppArgb);
            int imgX = (canvasW - Math.Min(inputBitmap.Width, canvasW - padX * 2)) / 2;
            int imgY = padTop;
            int drawW = Math.Min(inputBitmap.Width, canvasW - padX * 2);
            int drawH = Math.Min(inputBitmap.Height, canvasH - padTop - padBottom);
            if (drawW < inputBitmap.Width || drawH < inputBitmap.Height)
            {
                double r = Math.Min((double)drawW / inputBitmap.Width, (double)drawH / inputBitmap.Height);
                drawW = Math.Max(1, (int)Math.Round(inputBitmap.Width * r));
                drawH = Math.Max(1, (int)Math.Round(inputBitmap.Height * r));
                imgX = (canvasW - drawW) / 2;
            }

            using (Graphics g = Graphics.FromImage(backdrop))
            {
                g.Clear(Color.FromArgb(255, 28, 28, 32));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(inputBitmap, imgX, imgY, drawW, drawH);
            }

            using (ScreenSnapshot snap = new ScreenSnapshot { VirtualBounds = new Rectangle(winX, winY, canvasW, canvasH), Image = backdrop })
            using (CaptureOverlayForm form = new CaptureOverlayForm(snap, null, CaptureLaunchMode.Standard, true))
            {
                form._fullResSourceBitmap = inputBitmap;
                form._fixedScaleX = (double)inputBitmap.Width / drawW;
                form._fixedScaleY = (double)inputBitmap.Height / drawH;
                form._selection = new Rectangle(imgX, imgY, drawW, drawH);
                form._phase = OverlayPhase.Selected;
                form.EnsureSelectionCropUpToDate();
                form.ShowDialog();
                if (form.Result.Outcome == CaptureOutcomeKind.CopyToClipboard ||
                    form.Result.Outcome == CaptureOutcomeKind.Pin ||
                    form.Result.Outcome == CaptureOutcomeKind.SavedToFile)
                {
                    pinRequested = form.Result.Outcome == CaptureOutcomeKind.Pin;
                    if (form.Result.Image != null)
                    {
                        Bitmap edited = (Bitmap)form.Result.Image.Clone();
                        form.Result.Dispose();
                        return edited;
                    }
                }
                form.Result.Dispose();
                return null;
            }
        }

        /// <summary>
        /// Automated test helper exercising the exact EditBitmapDialog scaled-display -> full-resolution lossless export path.
        /// </summary>
        public static Bitmap ExportFixedBitmapLosslessForTest(Bitmap fullResInput, IList<AnnotationItem> displaySpaceItems, out double usedDisplayScale)
        {
            const int mockWorkW = 1280;
            const int mockWorkH = 800;
            const int padX = 48;
            const int padTop = 36;
            const int padBottom = 108;

            int availW = mockWorkW - padX * 2;
            int availH = mockWorkH - padTop - padBottom;
            double ratio = Math.Min(1.0, Math.Min((double)availW / fullResInput.Width, (double)availH / fullResInput.Height));
            int drawW = Math.Max(1, (int)Math.Round(fullResInput.Width * ratio));
            int drawH = Math.Max(1, (int)Math.Round(fullResInput.Height * ratio));
            usedDisplayScale = (double)drawW / fullResInput.Width;

            Bitmap scaledDisplay = new Bitmap(drawW, drawH, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(scaledDisplay))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(fullResInput, 0, 0, drawW, drawH);
            }

            using (ScreenSnapshot snap = new ScreenSnapshot { VirtualBounds = new Rectangle(0, 0, drawW, drawH), Image = scaledDisplay })
            using (CaptureOverlayForm form = new CaptureOverlayForm(snap, null, CaptureLaunchMode.Standard, true))
            {
                form._fullResSourceBitmap = fullResInput;
                form._fixedScaleX = (double)fullResInput.Width / drawW;
                form._fixedScaleY = (double)fullResInput.Height / drawH;
                form._selection = new Rectangle(0, 0, drawW, drawH);
                if (displaySpaceItems != null)
                {
                    for (int i = 0; i < displaySpaceItems.Count; i++)
                    {
                        form._doc.AddItem(displaySpaceItems[i]);
                    }
                }
                return form.RenderFinalOutputBitmap();
            }
        }

        private void BuildToolbarSpecs()
        {
            _toolbarButtons.Clear();
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "rect", Tooltip = "矩形", Icon = VectorIcon.Rect });
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "ellipse", Tooltip = "椭圆", Icon = VectorIcon.Ellipse });
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "arrow", Tooltip = "箭头", Icon = VectorIcon.Arrow });
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "brush", Tooltip = "画笔", Icon = VectorIcon.Brush });
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "highlighter", Tooltip = "荧光笔", Icon = VectorIcon.Highlighter });
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "mosaic", Tooltip = "马赛克 / 模糊", Icon = VectorIcon.Mosaic });
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "text", Tooltip = "文字", Icon = VectorIcon.Text });
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "step", Tooltip = "序号标记", Icon = VectorIcon.StepNumber, IsSeparatorAfter = true });
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "undo", Tooltip = "撤销 (Ctrl+Z)", Icon = VectorIcon.Undo });
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "redo", Tooltip = "重做 (Ctrl+Y)", Icon = VectorIcon.Redo, IsSeparatorAfter = true });
            if (!_fixedBitmapMode)
            {
                _toolbarButtons.Add(new ToolbarButtonSpec { Id = "scroll", Tooltip = "滚屏长截图", Icon = VectorIcon.ScrollCapture });
                _toolbarButtons.Add(new ToolbarButtonSpec { Id = "ocr", Tooltip = "识别文字 OCR", Icon = VectorIcon.Ocr });
            }
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "pin", Tooltip = "悬浮贴图", Icon = VectorIcon.Pin });
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "save", Tooltip = "保存 PNG (Ctrl+S)", Icon = VectorIcon.Save, IsSeparatorAfter = true });
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "cancel", Tooltip = "取消 (Esc / 右键)", Icon = VectorIcon.Cancel });
            _toolbarButtons.Add(new ToolbarButtonSpec { Id = "confirm", Tooltip = "复制完成 (Enter / Ctrl+C)", Icon = VectorIcon.Confirm, IsPrimaryAccent = true });
        }

        private Point ScreenToOverlayClient(Point screenPt)
        {
            return new Point(screenPt.X - _snapshot.VirtualBounds.X, screenPt.Y - _snapshot.VirtualBounds.Y);
        }

        private Rectangle ScreenRectToClient(Rectangle screenRect)
        {
            return new Rectangle(
                screenRect.X - _snapshot.VirtualBounds.X,
                screenRect.Y - _snapshot.VirtualBounds.Y,
                screenRect.Width,
                screenRect.Height);
        }

        private Rectangle ClientRectToScreen(Rectangle clientRect)
        {
            return new Rectangle(
                clientRect.X + _snapshot.VirtualBounds.X,
                clientRect.Y + _snapshot.VirtualBounds.Y,
                clientRect.Width,
                clientRect.Height);
        }

        private void OnUiaCandidatesUpdated()
        {
            if (IsDisposed || !IsHandleCreated || _phase != OverlayPhase.IdleHover) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (IsDisposed || _phase != OverlayPhase.IdleHover) return;
                    RefreshHoverAt(Cursor.Position, true);
                    InvalidateDynamicOverlay();
                });
            }
            catch { }
        }

        private void RefreshHoverAt(Point screenPt, bool bypassThrottle = false)
        {
            if (_detector == null) return;
            List<Rectangle> stack = _detector.GetCandidatesAt(screenPt, bypassThrottle);
            _hoverStack = stack;
            if (_hoverStackIndex >= _hoverStack.Count) _hoverStackIndex = 0;
            if (_hoverStack.Count > 0)
            {
                _hoverCandidate = ScreenRectToClient(_hoverStack[_hoverStackIndex]);
            }
            else
            {
                _hoverCandidate = Rectangle.Empty;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            Focus();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_textEditor != null)
            {
                return;
            }

            if (e.KeyCode == Keys.ShiftKey)
            {
                if (_phase == OverlayPhase.IdleHover || _phase == OverlayPhase.DraggingNew)
                {
                    _showRgbFormat = !_showRgbFormat;
                    Invalidate();
                }
                return;
            }

            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                CancelAndClose();
                return;
            }

            if (e.KeyCode == Keys.Tab && _phase == OverlayPhase.IdleHover && _hoverStack.Count > 1)
            {
                e.Handled = true;
                _hoverStackIndex = (_hoverStackIndex + 1) % _hoverStack.Count;
                _hoverCandidate = ScreenRectToClient(_hoverStack[_hoverStackIndex]);
                Invalidate();
                return;
            }

            if (e.KeyCode == Keys.C && !e.Control && (_phase == OverlayPhase.IdleHover || _phase == OverlayPhase.DraggingNew))
            {
                e.Handled = true;
                CopyColorUnderCursor();
                return;
            }

            if (e.Control && e.KeyCode == Keys.C && _selection.Width > 2 && _selection.Height > 2)
            {
                e.Handled = true;
                CompleteWithOutcome(CaptureOutcomeKind.CopyToClipboard);
                return;
            }

            if (e.Control && !e.Shift && e.KeyCode == Keys.Z)
            {
                e.Handled = true;
                if (_doc.Undo()) Invalidate();
                return;
            }

            if (e.Control && (e.KeyCode == Keys.Y || (e.Shift && e.KeyCode == Keys.Z)))
            {
                e.Handled = true;
                if (_doc.Redo()) Invalidate();
                return;
            }

            if (e.Control && e.KeyCode == Keys.S && _selection.Width > 0 && _selection.Height > 0)
            {
                e.Handled = true;
                ExecuteSave();
                return;
            }

            if ((e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back) && _doc.SelectedItem != null)
            {
                e.Handled = true;
                if (_doc.RemoveSelected()) Invalidate();
                return;
            }

            if (e.KeyCode == Keys.Enter && _selection.Width > 2 && _selection.Height > 2)
            {
                e.Handled = true;
                CompleteWithOutcome(CaptureOutcomeKind.CopyToClipboard);
                return;
            }

            // Arrow keys nudge selection 1px (Shift+Arrow = 10px)
            if (_phase == OverlayPhase.Selected && !_fixedBitmapMode &&
                (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right || e.KeyCode == Keys.Up || e.KeyCode == Keys.Down))
            {
                e.Handled = true;
                int step = e.Shift ? 10 : 1;
                int dx = e.KeyCode == Keys.Left ? -step : (e.KeyCode == Keys.Right ? step : 0);
                int dy = e.KeyCode == Keys.Up ? -step : (e.KeyCode == Keys.Down ? step : 0);
                Rectangle moved = new Rectangle(_selection.X + dx, _selection.Y + dy, _selection.Width, _selection.Height);
                moved = ClampRectToCanvas(moved);
                _selection = moved;
                Invalidate();
            }
        }

        private void CopyColorUnderCursor()
        {
            Color c = SampleFrozenPixel(_cursorClient);
            string colorText = _showRgbFormat
                ? string.Format("rgb({0}, {1}, {2})", c.R, c.G, c.B)
                : string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
            uint seq;
            bool copied = NativeClipboard.WritePlainTextClipboard(Handle, colorText, out seq);
            Point screenPos = new Point(_cursorClient.X + _snapshot.VirtualBounds.X, _cursorClient.Y + _snapshot.VirtualBounds.Y);
            AppleHudToast.ShowNear(copied ? "已复制 " + colorText : "复制失败，请重试", screenPos, c);
        }

        private Color SampleFrozenPixel(Point clientPt)
        {
            if (_snapshot == null) return Color.Black;
            return _snapshot.GetPixelFast(clientPt.X, clientPt.Y);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            _cursorClient = e.Location;

            // Single right-click immediately cancels inline text editor if active, otherwise exits capture at once!
            if (e.Button == MouseButtons.Right)
            {
                HandleRightClick();
                return;
            }

            if (_textEditor != null)
            {
                CommitInlineTextEditor();
            }

            if (e.Button != MouseButtons.Left) return;

            // 1. Check toolbar & subbar hits when selection exists
            if (_phase == OverlayPhase.Selected)
            {
                if (HandleToolbarClick(e.Location)) return;
                if (HandleSubbarClick(e.Location)) return;
            }

            // 2. IdleHover -> start drag new selection (click without drag snaps hover candidate)
            if (_phase == OverlayPhase.IdleHover)
            {
                if (_detector != null && (_hoverStackIndex == 0 || !_hoverCandidate.Contains(e.Location)))
                    RefreshHoverAt(new Point(_snapshot.VirtualBounds.X + e.X, _snapshot.VirtualBounds.Y + e.Y), true);
                _dragStartClient = e.Location;
                _phase = OverlayPhase.DraggingNew;
                _selection = new Rectangle(e.Location.X, e.Location.Y, 0, 0);
                Invalidate();
                return;
            }

            // 3. Selected -> check annotation interaction OR resize handles OR move selection
            if (_phase == OverlayPhase.Selected)
            {
                PointF localPt = new PointF(e.Location.X - _selection.X, e.Location.Y - _selection.Y);

                // Check selected annotation handle drag first
                if (_doc.SelectedItem != null)
                {
                    PointF[] aHandles = _doc.SelectedItem.GetControlHandles();
                    for (int h = 0; h < aHandles.Length; h++)
                    {
                        if (Math.Abs(localPt.X - aHandles[h].X) <= 7f && Math.Abs(localPt.Y - aHandles[h].Y) <= 7f)
                        {
                            _annotationDragStarted = false;
                            _lastAnnoDragPt = ClampLocalPoint(localPt);
                            _activeAnnoHandle = h;
                            _phase = OverlayPhase.ResizingAnnotation;
                            return;
                        }
                    }
                }

                // Check 8 selection resize handles (only in non-fixed mode)
                if (!_fixedBitmapMode)
                {
                    int handle = HitTestSelectionHandle(e.Location);
                    if (handle >= 0)
                    {
                        _activeResizeHandle = handle;
                        _dragStartClient = e.Location;
                        _dragStartSelection = _selection;
                        _phase = OverlayPhase.ResizingSelection;
                        InvalidateFullScene();
                        return;
                    }
                }

                if (_selection.Contains(e.Location))
                {
                    // Double-click inside selection with no active annotation tool -> instant copy!
                    if (_activeTool == AnnotationTool.None)
                    {
                        AnnotationItem hitAnno = _doc.HitTestTopMost(localPt, 7f);
                        if (hitAnno != null)
                        {
                            bool isDouble = (DateTime.UtcNow - _lastSelectionClickUtc).TotalMilliseconds < 360 &&
                                            Math.Abs(e.X - _lastSelectionClickPt.X) < 6 && Math.Abs(e.Y - _lastSelectionClickPt.Y) < 6;
                            _lastSelectionClickUtc = DateTime.UtcNow;
                            _lastSelectionClickPt = e.Location;
                            _doc.SelectedItem = hitAnno;
                            if (isDouble && hitAnno is TextAnnotation)
                            {
                                BeginInlineTextEditor((TextAnnotation)hitAnno, true);
                                return;
                            }
                            _annotationDragStarted = false;
                            _lastAnnoDragPt = localPt;
                            _phase = OverlayPhase.MovingAnnotation;
                            Invalidate();
                            return;
                        }

                        bool isDblCopy = (DateTime.UtcNow - _lastSelectionClickUtc).TotalMilliseconds < 360 &&
                                         Math.Abs(e.X - _lastSelectionClickPt.X) < 8 && Math.Abs(e.Y - _lastSelectionClickPt.Y) < 8;
                        _lastSelectionClickUtc = DateTime.UtcNow;
                        _lastSelectionClickPt = e.Location;
                        if (isDblCopy)
                        {
                            CompleteWithOutcome(CaptureOutcomeKind.CopyToClipboard);
                            return;
                        }

                        _doc.SelectedItem = null;
                        if (!_fixedBitmapMode)
                        {
                            _dragStartClient = e.Location;
                            _dragStartSelection = _selection;
                            _phase = OverlayPhase.MovingSelection;
                        }
                        Invalidate();
                        return;
                    }
                    else
                    {
                        // Active annotation tool: check if clicking existing text to re-edit or existing item to move
                        AnnotationItem hitExisting = _doc.HitTestTopMost(localPt, 6f);
                        if (_activeTool == AnnotationTool.Text && hitExisting is TextAnnotation)
                        {
                            _doc.SelectedItem = hitExisting;
                            BeginInlineTextEditor((TextAnnotation)hitExisting, true);
                            return;
                        }

                        BeginDrawingAnnotation(localPt);
                        return;
                    }
                }
            }
        }

        private void HandleRightClick()
        {
            if (_textEditor != null)
            {
                CancelInlineTextEditor();
                return;
            }
            CancelAndClose();
        }

        private void InvalidateFullScene()
        {
            _composeFullDirty = true;
            _composeDynamicDirty = false;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            // No-op: ControlStyles.Opaque + persistent _composeMemDc eliminate background erase flicker completely
        }

        private bool EnsureComposeSurface(int w, int h)
        {
            if (_composeMemDc != IntPtr.Zero && _composeW == w && _composeH == h)
                return true;

            DisposeComposeSurface();
            if (w <= 0 || h <= 0) return false;

            _composeMemDc = Win32Native.CreateCompatibleDC(IntPtr.Zero);
            if (_composeMemDc == IntPtr.Zero) return false;

            Win32Native.BITMAPINFO bmi = new Win32Native.BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(Win32Native.BITMAPINFOHEADER));
            bmi.bmiHeader.biWidth = w;
            bmi.bmiHeader.biHeight = -h;
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = Win32Native.BI_RGB;
            bmi.bmiHeader.biSizeImage = (uint)(w * h * 4);

            _composeDib = Win32Native.CreateDIBSection(_composeMemDc, ref bmi, Win32Native.DIB_RGB_COLORS, out _composeBitsPtr, IntPtr.Zero, 0);
            if (_composeDib == IntPtr.Zero || _composeBitsPtr == IntPtr.Zero)
            {
                DisposeComposeSurface();
                return false;
            }
            _composeOldObj = Win32Native.SelectObject(_composeMemDc, _composeDib);
            _composeW = w;
            _composeH = h;
            _composeInitialized = false;
            _composeFullDirty = true;
            return true;
        }

        private void DisposeComposeSurface()
        {
            if (_composeOldObj != IntPtr.Zero && _composeMemDc != IntPtr.Zero)
            {
                Win32Native.SelectObject(_composeMemDc, _composeOldObj);
                _composeOldObj = IntPtr.Zero;
            }
            if (_composeDib != IntPtr.Zero)
            {
                Win32Native.DeleteObject(_composeDib);
                _composeDib = IntPtr.Zero;
            }
            if (_composeMemDc != IntPtr.Zero)
            {
                Win32Native.DeleteDC(_composeMemDc);
                _composeMemDc = IntPtr.Zero;
            }
            _composeBitsPtr = IntPtr.Zero;
            _composeW = 0;
            _composeH = 0;
            _composeInitialized = false;
            _composeFullDirty = true;
        }

        private static void AddClampedDirtyRect(List<Rectangle> rects, Rectangle r, Rectangle bounds)
        {
            Rectangle c = Rectangle.Intersect(r, bounds);
            if (c.Width > 0 && c.Height > 0) rects.Add(c);
        }

        private static void AddBorderStrips(List<Rectangle> rects, Rectangle r, int pad, Rectangle bounds)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            int thick = pad * 2;
            AddClampedDirtyRect(rects, new Rectangle(r.Left - pad, r.Top - pad, r.Width + thick, thick), bounds);
            AddClampedDirtyRect(rects, new Rectangle(r.Left - pad, r.Bottom - pad, r.Width + thick, thick), bounds);
            AddClampedDirtyRect(rects, new Rectangle(r.Left - pad, r.Top + pad, thick, Math.Max(0, r.Height - thick)), bounds);
            AddClampedDirtyRect(rects, new Rectangle(r.Right - pad, r.Top + pad, thick, Math.Max(0, r.Height - thick)), bounds);
        }

        private static void AddRectDifference(List<Rectangle> rects, Rectangle outer, Rectangle inner, Rectangle bounds)
        {
            if (outer.Width <= 0 || outer.Height <= 0) return;
            Rectangle inter = Rectangle.Intersect(outer, inner);
            if (inter.Width <= 0 || inter.Height <= 0)
            {
                AddClampedDirtyRect(rects, outer, bounds);
                return;
            }
            if (inter.Top > outer.Top)
                AddClampedDirtyRect(rects, new Rectangle(outer.Left, outer.Top, outer.Width, inter.Top - outer.Top), bounds);
            if (outer.Bottom > inter.Bottom)
                AddClampedDirtyRect(rects, new Rectangle(outer.Left, inter.Bottom, outer.Width, outer.Bottom - inter.Bottom), bounds);
            if (inter.Left > outer.Left)
                AddClampedDirtyRect(rects, new Rectangle(outer.Left, inter.Top, inter.Left - outer.Left, inter.Height), bounds);
            if (outer.Right > inter.Right)
                AddClampedDirtyRect(rects, new Rectangle(inter.Right, inter.Top, outer.Right - inter.Right, inter.Height), bounds);
        }

        private void CollectDynamicDeltaRects(
            List<Rectangle> outRects,
            Rectangle prevActive, bool prevHadHandles, Rectangle prevPill, Rectangle prevLoupe,
            Rectangle curActive, Rectangle curPill, Rectangle curLoupe,
            Rectangle canvasBounds)
        {
            outRects.Clear();
            if (!prevPill.IsEmpty) AddClampedDirtyRect(outRects, prevPill, canvasBounds);
            if (!curPill.IsEmpty) AddClampedDirtyRect(outRects, curPill, canvasBounds);
            if (!prevLoupe.IsEmpty) AddClampedDirtyRect(outRects, prevLoupe, canvasBounds);
            if (!curLoupe.IsEmpty) AddClampedDirtyRect(outRects, curLoupe, canvasBounds);

            if (prevActive != curActive)
            {
                // Symmetric difference (prev XOR cur) restores only newly brightened/dimmed strips!
                AddRectDifference(outRects, prevActive, curActive, canvasBounds);
                AddRectDifference(outRects, curActive, prevActive, canvasBounds);
                AddBorderStrips(outRects, prevActive, prevHadHandles ? 12 : 4, canvasBounds);
                AddBorderStrips(outRects, curActive, 4, canvasBounds);
            }
            else if (prevHadHandles)
            {
                AddBorderStrips(outRects, prevActive, 12, canvasBounds);
            }
        }

        private void ComposeFullScene(int canvasW, int canvasH, float dpi)
        {
            Rectangle fullBounds = new Rectangle(0, 0, canvasW, canvasH);
            Rectangle activeRect = (_phase == OverlayPhase.IdleHover) ? _hoverCandidate : _selection;

            _snapshot.BitBltSceneZeroOverdraw(_composeMemDc, fullBounds, activeRect);

            using (Graphics cg = Graphics.FromHdc(_composeMemDc))
            {
                RenderVectorOverlaysOnly(cg, fullBounds, activeRect, canvasW, canvasH, dpi);
            }

            _prevComposedActive = activeRect;
            _prevComposedHadHandles = (_phase == OverlayPhase.Selected && !_fixedBitmapMode && activeRect.Width > 0 && activeRect.Height > 0);
            _prevComposedHadToolbar = (_phase == OverlayPhase.Selected && _selection.Width > 0 && _selection.Height > 0);
            _prevComposedPill = (activeRect.Width > 0 && activeRect.Height > 0)
                ? ComputeSizePillDirtyBounds(activeRect, dpi, canvasW, canvasH)
                : Rectangle.Empty;
            bool showLoupe = !_fixedBitmapMode && (_phase == OverlayPhase.IdleHover || _phase == OverlayPhase.DraggingNew || _phase == OverlayPhase.ResizingSelection);
            _prevComposedLoupe = showLoupe
                ? Rectangle.Inflate(ComputeLoupeCardBounds(_cursorClient, dpi, canvasW, canvasH), 10, 10)
                : Rectangle.Empty;
            _composeInitialized = true;
            _composeFullDirty = false;
            _composeDynamicDirty = false;
        }

        private bool ComposeDynamicDelta(int canvasW, int canvasH, float dpi)
        {
            // Fall back to full compose once if annotations or toolbar are/were present so toolbar/subbar erase cleanly
            if (_phase == OverlayPhase.Selected || _prevComposedHadToolbar || _doc.Items.Count > 0 || _activeDrawingItem != null)
            {
                ComposeFullScene(canvasW, canvasH, dpi);
                return false;
            }

            Rectangle canvasBounds = new Rectangle(0, 0, canvasW, canvasH);
            Rectangle curActive = (_phase == OverlayPhase.IdleHover) ? _hoverCandidate : _selection;
            Rectangle curPill = (curActive.Width > 0 && curActive.Height > 0)
                ? ComputeSizePillDirtyBounds(curActive, dpi, canvasW, canvasH)
                : Rectangle.Empty;
            bool showLoupe = !_fixedBitmapMode && (_phase == OverlayPhase.IdleHover || _phase == OverlayPhase.DraggingNew || _phase == OverlayPhase.ResizingSelection);
            Rectangle curLoupe = showLoupe
                ? Rectangle.Inflate(ComputeLoupeCardBounds(_cursorClient, dpi, canvasW, canvasH), 10, 10)
                : Rectangle.Empty;

            CollectDynamicDeltaRects(
                _frameDirtyRects,
                _prevComposedActive, _prevComposedHadHandles, _prevComposedPill, _prevComposedLoupe,
                curActive, curPill, curLoupe,
                canvasBounds);

            // Restore background ONLY for the tiny changed edge strips + old/new pill + old/new loupe (< 0.15ms at 1440p!)
            for (int i = 0; i < _frameDirtyRects.Count; i++)
            {
                _snapshot.BitBltSceneZeroOverdraw(_composeMemDc, _frameDirtyRects[i], curActive);
            }

            // Draw crisp overlays (border + pill + loupe) directly onto _composeMemDc
            using (Graphics cg = Graphics.FromHdc(_composeMemDc))
            {
                cg.CompositingMode = CompositingMode.SourceOver;
                cg.SmoothingMode = SmoothingMode.AntiAlias;
                cg.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                if (curActive.Width > 0 && curActive.Height > 0)
                {
                    Pen fp = (_phase == OverlayPhase.IdleHover) ? _penFrameHover : _penFrameSel;
                    cg.DrawRectangle(fp, curActive.X - 0.5f, curActive.Y - 0.5f, curActive.Width + 1f, curActive.Height + 1f);
                    DrawSizeCapsule(cg, curActive, dpi, canvasW, canvasH);
                }
                if (showLoupe)
                {
                    DrawPixelLoupe(cg, _cursorClient, dpi, canvasW, canvasH);
                }
            }

            _prevComposedActive = curActive;
            _prevComposedHadHandles = false;
            _prevComposedPill = curPill;
            _prevComposedLoupe = curLoupe;
            _composeDynamicDirty = false;
            return true;
        }

        protected override void OnInvalidated(InvalidateEventArgs e)
        {
            if (!_suppressFullDirtyOnInvalidate)
            {
                _composeFullDirty = true;
                _composeDynamicDirty = false;
            }
            base.OnInvalidated(e);
        }

        private void InvalidateDynamicOverlay()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (_phase == OverlayPhase.Selected || _doc.Items.Count > 0 || _activeDrawingItem != null)
            {
                InvalidateFullScene();
                return;
            }

            _composeDynamicDirty = true;
            float dpi = AppleTheme.GetDpiScale(this);
            Rectangle canvasBounds = new Rectangle(0, 0, Width, Height);
            Rectangle curActive = (_phase == OverlayPhase.IdleHover) ? _hoverCandidate : _selection;
            Rectangle curPill = (curActive.Width > 0 && curActive.Height > 0)
                ? ComputeSizePillDirtyBounds(curActive, dpi, Width, Height)
                : Rectangle.Empty;
            bool showLoupe = !_fixedBitmapMode &&
                (_phase == OverlayPhase.IdleHover || _phase == OverlayPhase.DraggingNew || _phase == OverlayPhase.ResizingSelection);
            Rectangle curLoupe = showLoupe
                ? Rectangle.Inflate(ComputeLoupeCardBounds(_cursorClient, dpi, Width, Height), 10, 10)
                : Rectangle.Empty;

            List<Rectangle> invRects = new List<Rectangle>(16);
            CollectDynamicDeltaRects(
                invRects,
                _lastDirtyActive, false, _lastDirtyPill, _lastDirtyLoupe,
                curActive, curPill, curLoupe,
                canvasBounds);

            _suppressFullDirtyOnInvalidate = true;
            try
            {
                for (int i = 0; i < invRects.Count; i++)
                {
                    Invalidate(invRects[i]);
                }
            }
            finally
            {
                _suppressFullDirtyOnInvalidate = false;
            }

            _lastDirtyActive = curActive;
            _lastDirtyPill = curPill;
            _lastDirtyLoupe = curLoupe;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _cursorClient = e.Location;

            if (_phase == OverlayPhase.IdleHover)
            {
                _hoverStackIndex = 0;
                RefreshHoverAt(Cursor.Position, false);
                InvalidateDynamicOverlay();
                return;
            }

            if (_phase == OverlayPhase.DraggingNew || _phase == OverlayPhase.MovingSelection || _phase == OverlayPhase.ResizingSelection)
            {
                _selection = SelectionAt(e.Location);
                InvalidateDynamicOverlay();
                return;
            }

            if (_phase == OverlayPhase.DrawingAnnotation && _activeDrawingItem != null)
            {
                PointF localPt = ClampLocalPoint(new PointF(e.X - _selection.X, e.Y - _selection.Y));
                UpdateDrawingAnnotation(localPt);
                Invalidate();
                return;
            }

            if (_phase == OverlayPhase.MovingAnnotation || _phase == OverlayPhase.ResizingAnnotation)
            {
                UpdateAnnotationDrag(e.Location);
                return;
            }

            if (_phase == OverlayPhase.Selected)
            {
                UpdateHoverStateInSelected(e.Location);
            }
        }

        private Rectangle SelectionAt(Point pt)
        {
            if (_phase == OverlayPhase.MovingSelection)
                return ClampRectToCanvas(new Rectangle(_dragStartSelection.X + pt.X - _dragStartClient.X,
                    _dragStartSelection.Y + pt.Y - _dragStartClient.Y, _dragStartSelection.Width, _dragStartSelection.Height));
            if (_phase == OverlayPhase.ResizingSelection)
                return pt == _dragStartClient ? _dragStartSelection : ComputeResizedSelection(_dragStartSelection, _activeResizeHandle, pt);

            int w = _snapshot.PixelWidth, h = _snapshot.PixelHeight;
            int x = Math.Max(0, Math.Min(w, pt.X)), y = Math.Max(0, Math.Min(h, pt.Y));
            int right = Math.Max(_dragStartClient.X, x), bottom = Math.Max(_dragStartClient.Y, y);
            // A real pointer cannot reach the exclusive right/bottom edge of the virtual desktop.
            return Rectangle.FromLTRB(Math.Min(_dragStartClient.X, x), Math.Min(_dragStartClient.Y, y),
                right == w - 1 ? w : right, bottom == h - 1 ? h : bottom);
        }

        private void UpdateAnnotationDrag(Point pt)
        {
            if (_doc.SelectedItem == null) return;
            PointF local = new PointF(pt.X - _selection.X, pt.Y - _selection.Y);
            if (_phase == OverlayPhase.ResizingAnnotation) local = ClampLocalPoint(local);
            if (local == _lastAnnoDragPt) return;
            // A selection-only click must not clear redo or duplicate the entire document.
            if (!_annotationDragStarted) { _doc.PushUndoSnapshot(); _annotationDragStarted = true; }
            if (_phase == OverlayPhase.ResizingAnnotation) _doc.SelectedItem.DragHandle(_activeAnnoHandle, local);
            else _doc.SelectedItem.Move(local.X - _lastAnnoDragPt.X, local.Y - _lastAnnoDragPt.Y);
            _lastAnnoDragPt = local;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;

            if (_phase == OverlayPhase.DraggingNew)
            {
                // Mouse move messages can be coalesced. The release point is authoritative.
                _selection = SelectionAt(e.Location);
                int dragDist = Math.Abs(e.X - _dragStartClient.X) + Math.Abs(e.Y - _dragStartClient.Y);
                if (dragDist <= 6 && _hoverCandidate.Width >= 10 && _hoverCandidate.Height >= 10)
                {
                    _selection = _hoverCandidate;
                }

                if (_selection.Width < 6 || _selection.Height < 6)
                {
                    _selection = Rectangle.Empty;
                    _phase = OverlayPhase.IdleHover;
                    Invalidate();
                    return;
                }

                _phase = OverlayPhase.Selected;
                Cursor = Cursors.Default;

                // Fast-path OCR launch modes immediately execute upon region lock!
                if (_launchMode == CaptureLaunchMode.OcrSelect)
                {
                    CompleteWithOutcome(CaptureOutcomeKind.Ocr);
                    return;
                }
                if (_launchMode == CaptureLaunchMode.SilentOcr)
                {
                    CompleteWithOutcome(CaptureOutcomeKind.SilentOcr);
                    return;
                }

                Invalidate();
                return;
            }

            if (_phase == OverlayPhase.MovingSelection || _phase == OverlayPhase.ResizingSelection)
            {
                _selection = SelectionAt(e.Location);
                _phase = OverlayPhase.Selected;
                Invalidate();
                return;
            }

            if (_phase == OverlayPhase.DrawingAnnotation)
            {
                if (_activeDrawingItem != null)
                {
                    UpdateDrawingAnnotation(ClampLocalPoint(new PointF(e.X - _selection.X, e.Y - _selection.Y)));
                    RectangleF b = _activeDrawingItem.GetBounds();
                    bool valid = (_activeDrawingItem is StepNumberAnnotation) ||
                                 (_activeDrawingItem is FreehandAnnotation) ||
                                 (_activeDrawingItem is HighlighterAnnotation) ||
                                 (b.Width >= 4f || b.Height >= 4f);
                    if (valid)
                    {
                        _doc.AddItem(_activeDrawingItem);
                    }
                    _activeDrawingItem = null;
                }
                _phase = OverlayPhase.Selected;
                Invalidate();
                return;
            }

            if (_phase == OverlayPhase.MovingAnnotation || _phase == OverlayPhase.ResizingAnnotation)
            {
                UpdateAnnotationDrag(e.Location);
                _phase = OverlayPhase.Selected;
                _activeAnnoHandle = -1;
                Invalidate();
            }
        }

        private void BeginDrawingAnnotation(PointF localPt)
        {
            Color col = AppleAnnotationColors[_colorIndex];
            float sw = StrokeSizes[_sizeIndex];

            if (_activeTool == AnnotationTool.Text)
            {
                TextAnnotation ta = new TextAnnotation
                {
                    Color = col,
                    StrokeWidth = sw,
                    Position = localPt,
                    FontSizePt = TextSizesPt[_sizeIndex],
                    Text = ""
                };
                BeginInlineTextEditor(ta, false);
                return;
            }

            if (_activeTool == AnnotationTool.StepNumber)
            {
                StepNumberAnnotation sn = new StepNumberAnnotation
                {
                    Color = col,
                    StrokeWidth = sw,
                    Center = localPt,
                    Number = _doc.NextStepNumber(),
                    Radius = 11f + _sizeIndex * 2.5f
                };
                _doc.AddItem(sn);
                Invalidate();
                return;
            }

            switch (_activeTool)
            {
                case AnnotationTool.Rect:
                    _activeDrawingItem = new RectAnnotation { Color = col, StrokeWidth = sw, Start = localPt, End = localPt };
                    break;
                case AnnotationTool.Ellipse:
                    _activeDrawingItem = new EllipseAnnotation { Color = col, StrokeWidth = sw, Start = localPt, End = localPt };
                    break;
                case AnnotationTool.Arrow:
                    _activeDrawingItem = new ArrowAnnotation { Color = col, StrokeWidth = sw, Start = localPt, End = localPt };
                    break;
                case AnnotationTool.Brush:
                    FreehandAnnotation fa = new FreehandAnnotation { Color = col, StrokeWidth = sw };
                    fa.Points.Add(localPt);
                    _activeDrawingItem = fa;
                    break;
                case AnnotationTool.Highlighter:
                    HighlighterAnnotation ha = new HighlighterAnnotation { Color = col, StrokeWidth = sw };
                    ha.Points.Add(localPt);
                    _activeDrawingItem = ha;
                    break;
                case AnnotationTool.Mosaic:
                    _activeDrawingItem = new MosaicAnnotation
                    {
                        Color = col,
                        StrokeWidth = sw,
                        Start = localPt,
                        End = localPt,
                        IsBlur = _mosaicBlurMode,
                        BlockSize = 8 + _sizeIndex * 4
                    };
                    break;
            }

            if (_activeDrawingItem != null)
            {
                _doc.SelectedItem = null;
                _phase = OverlayPhase.DrawingAnnotation;
                Invalidate();
            }
        }

        private void UpdateDrawingAnnotation(PointF localPt)
        {
            if (_activeDrawingItem is RectAnnotation) ((RectAnnotation)_activeDrawingItem).End = localPt;
            else if (_activeDrawingItem is EllipseAnnotation) ((EllipseAnnotation)_activeDrawingItem).End = localPt;
            else if (_activeDrawingItem is ArrowAnnotation) ((ArrowAnnotation)_activeDrawingItem).End = localPt;
            else if (_activeDrawingItem is MosaicAnnotation) ((MosaicAnnotation)_activeDrawingItem).End = localPt;
            else if (_activeDrawingItem is FreehandAnnotation)
            {
                List<PointF> pts = ((FreehandAnnotation)_activeDrawingItem).Points;
                if (pts.Count == 0 || Math.Abs(pts[pts.Count - 1].X - localPt.X) + Math.Abs(pts[pts.Count - 1].Y - localPt.Y) >= 2.5f)
                    pts.Add(localPt);
            }
            else if (_activeDrawingItem is HighlighterAnnotation)
            {
                List<PointF> pts = ((HighlighterAnnotation)_activeDrawingItem).Points;
                if (pts.Count == 0 || Math.Abs(pts[pts.Count - 1].X - localPt.X) + Math.Abs(pts[pts.Count - 1].Y - localPt.Y) >= 2.5f)
                    pts.Add(localPt);
            }
        }

        private void BeginInlineTextEditor(TextAnnotation anno, bool isExisting)
        {
            CommitInlineTextEditor();
            _editingTextAnno = anno;
            _isEditingExistingText = isExisting;

            ImeAwareAnnotationTextBox tb = new ImeAwareAnnotationTextBox();
            tb.BorderStyle = BorderStyle.FixedSingle;
            tb.Multiline = true;
            tb.WordWrap = true;
            tb.AcceptsReturn = true;
            tb.Font = new Font("Microsoft YaHei UI", anno.FontSizePt, FontStyle.Bold, GraphicsUnit.Point);
            tb.ForeColor = anno.Color;
            bool darkInk = (anno.Color.R * 299 + anno.Color.G * 587 + anno.Color.B * 114) / 1000 < 150;
            tb.BackColor = darkInk ? Color.FromArgb(255, 250, 250, 252) : Color.FromArgb(255, 36, 36, 40);
            tb.Text = anno.Text ?? "";

            int x = Math.Max(_selection.X + 2, _selection.X + (int)Math.Round(anno.Position.X));
            int y = Math.Max(_selection.Y + 2, _selection.Y + (int)Math.Round(anno.Position.Y));
            int maxW = Math.Max(80, _selection.Right - x - 4);
            int maxH = Math.Max(34, _selection.Bottom - y - 4);
            if (x + 80 > _selection.Right - 4)
            {
                x = Math.Max(_selection.X + 2, _selection.Right - 84);
                maxW = Math.Max(60, _selection.Right - x - 4);
            }
            if (y + 34 > _selection.Bottom - 4)
            {
                y = Math.Max(_selection.Y + 2, _selection.Bottom - 38);
                maxH = Math.Max(30, _selection.Bottom - y - 4);
            }

            tb.Location = new Point(x, y);
            Action autoResizeEditor = delegate
            {
                if (tb.IsDisposed) return;
                string measureStr = string.IsNullOrEmpty(tb.Text) ? "示例" : (tb.Text.EndsWith("\n") ? tb.Text + " " : tb.Text);
                Size single = TextRenderer.MeasureText(measureStr, tb.Font, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
                int desiredW = Math.Max(140, Math.Min(maxW, single.Width + 24));
                Size wrapped = TextRenderer.MeasureText(measureStr, tb.Font, new Size(Math.Max(60, desiredW - 10), int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
                int lineH = Math.Max(24, (int)Math.Ceiling(tb.Font.Height * 1.25f));
                int desiredH = Math.Max(lineH + 10, Math.Min(maxH, wrapped.Height + 14));
                tb.Size = new Size(Math.Min(maxW, desiredW), Math.Min(maxH, desiredH));
            };
            autoResizeEditor();

            tb.TextChanged += delegate { autoResizeEditor(); };
            tb.KeyDown += delegate(object s, KeyEventArgs ke)
            {
                // Ignore Enter / Escape while Chinese IME is actively composing candidates (WM_IME_STARTCOMPOSITION or VK_PROCESSKEY)
                if (tb.IsImeComposing || ke.KeyCode == Keys.ProcessKey)
                {
                    return;
                }
                if (ke.KeyCode == Keys.Enter && !ke.Shift)
                {
                    ke.SuppressKeyPress = true;
                    ke.Handled = true;
                    CommitInlineTextEditor();
                }
                else if (ke.KeyCode == Keys.Escape)
                {
                    ke.SuppressKeyPress = true;
                    ke.Handled = true;
                    CancelInlineTextEditor();
                }
            };
            tb.LostFocus += delegate { CommitInlineTextEditor(); };

            _textEditor = tb;
            Controls.Add(tb);
            tb.Focus();
            tb.SelectionStart = tb.Text.Length;
        }

        private void CommitInlineTextEditor()
        {
            if (_textEditor == null) return;
            ImeAwareAnnotationTextBox tb = _textEditor;
            TextAnnotation anno = _editingTextAnno;
            bool existing = _isEditingExistingText;
            _textEditor = null;
            _editingTextAnno = null;

            string text = (tb.Text ?? "").Trim();
            Controls.Remove(tb);
            tb.Dispose();

            if (anno != null && !string.IsNullOrEmpty(text))
            {
                if (existing)
                {
                    if (anno.Text != text) { _doc.PushUndoSnapshot(); anno.Text = text; }
                }
                else
                {
                    anno.Text = text;
                    _doc.AddItem(anno);
                }
            }
            Focus();
            Invalidate();
        }

        private void CancelInlineTextEditor()
        {
            if (_textEditor == null) return;
            ImeAwareAnnotationTextBox tb = _textEditor;
            _textEditor = null;
            _editingTextAnno = null;
            Controls.Remove(tb);
            tb.Dispose();
            Focus();
            Invalidate();
        }

        private PointF ClampLocalPoint(PointF p)
        {
            return new PointF(
                Math.Max(0f, Math.Min(_selection.Width, p.X)),
                Math.Max(0f, Math.Min(_selection.Height, p.Y)));
        }

        private Rectangle ClampRectToCanvas(Rectangle r)
        {
            int maxW = _snapshot.PixelWidth > 0 ? _snapshot.PixelWidth : Width;
            int maxH = _snapshot.PixelHeight > 0 ? _snapshot.PixelHeight : Height;
            int w = Math.Min(r.Width, maxW);
            int h = Math.Min(r.Height, maxH);
            int x = Math.Max(0, Math.Min(maxW - w, r.X));
            int y = Math.Max(0, Math.Min(maxH - h, r.Y));
            return new Rectangle(x, y, w, h);
        }

        private Rectangle ComputeResizedSelection(Rectangle orig, int handle, Point pt)
        {
            int maxW = _snapshot.PixelWidth > 0 ? _snapshot.PixelWidth : Width;
            int maxH = _snapshot.PixelHeight > 0 ? _snapshot.PixelHeight : Height;
            int l = orig.Left, t = orig.Top, r = orig.Right, b = orig.Bottom;
            if (handle == 0 || handle == 6 || handle == 7) l = pt.X;
            if (handle == 2 || handle == 3 || handle == 4) r = pt.X;
            if (handle == 0 || handle == 1 || handle == 2) t = pt.Y;
            if (handle == 4 || handle == 5 || handle == 6) b = pt.Y;
            int x = Math.Max(0, Math.Min(l, r));
            int y = Math.Max(0, Math.Min(t, b));
            int x2 = Math.Min(maxW, Math.Max(l, r));
            int y2 = Math.Min(maxH, Math.Max(t, b));
            if (pt.X == maxW - 1 && x2 == pt.X && (handle == 2 || handle == 3 || handle == 4)) x2 = maxW;
            if (pt.Y == maxH - 1 && y2 == pt.Y && (handle == 4 || handle == 5 || handle == 6)) y2 = maxH;
            return ClampRectToCanvas(new Rectangle(x, y, Math.Max(10, x2 - x), Math.Max(10, y2 - y)));
        }

        private Point[] GetSelectionHandleCenters()
        {
            Rectangle s = _selection;
            int mx = s.X + s.Width / 2;
            int my = s.Y + s.Height / 2;
            return new Point[]
            {
                new Point(s.Left, s.Top),
                new Point(mx, s.Top),
                new Point(s.Right, s.Top),
                new Point(s.Right, my),
                new Point(s.Right, s.Bottom),
                new Point(mx, s.Bottom),
                new Point(s.Left, s.Bottom),
                new Point(s.Left, my)
            };
        }

        private int HitTestSelectionHandle(Point pt)
        {
            Point[] centers = GetSelectionHandleCenters();
            for (int i = 0; i < centers.Length; i++)
            {
                if (Math.Abs(pt.X - centers[i].X) <= 7 && Math.Abs(pt.Y - centers[i].Y) <= 7)
                    return i;
            }
            return -1;
        }

        private void UpdateHoverStateInSelected(Point pt)
        {
            string prevHover = _hoveredBtnId;
            _hoveredBtnId = null;

            if (_toolbarRect.Contains(pt))
            {
                for (int i = 0; i < _toolbarButtons.Count; i++)
                {
                    if (_toolbarButtons[i].Bounds.Contains(pt))
                    {
                        _hoveredBtnId = _toolbarButtons[i].Id;
                        break;
                    }
                }
                Cursor = Cursors.Hand;
                if (prevHover != _hoveredBtnId) Invalidate();
                return;
            }

            if (!_subbarRect.IsEmpty && _subbarRect.Contains(pt))
            {
                Cursor = Cursors.Hand;
                if (prevHover != _hoveredBtnId) Invalidate();
                return;
            }

            if (prevHover != null) Invalidate();

            if (!_fixedBitmapMode)
            {
                int h = HitTestSelectionHandle(pt);
                if (h == 0 || h == 4) { Cursor = Cursors.SizeNWSE; return; }
                if (h == 2 || h == 6) { Cursor = Cursors.SizeNESW; return; }
                if (h == 1 || h == 5) { Cursor = Cursors.SizeNS; return; }
                if (h == 3 || h == 7) { Cursor = Cursors.SizeWE; return; }
            }

            if (_selection.Contains(pt))
            {
                Cursor = _activeTool != AnnotationTool.None ? Cursors.Cross : (_fixedBitmapMode ? Cursors.Default : Cursors.SizeAll);
            }
            else
            {
                Cursor = Cursors.Default;
            }
        }

        private bool HandleToolbarClick(Point pt)
        {
            if (!_toolbarRect.Contains(pt)) return false;
            for (int i = 0; i < _toolbarButtons.Count; i++)
            {
                ToolbarButtonSpec btn = _toolbarButtons[i];
                if (!btn.Bounds.Contains(pt)) continue;

                switch (btn.Id)
                {
                    case "rect": ToggleTool(AnnotationTool.Rect); break;
                    case "ellipse": ToggleTool(AnnotationTool.Ellipse); break;
                    case "arrow": ToggleTool(AnnotationTool.Arrow); break;
                    case "brush": ToggleTool(AnnotationTool.Brush); break;
                    case "highlighter": ToggleTool(AnnotationTool.Highlighter); break;
                    case "mosaic": ToggleTool(AnnotationTool.Mosaic); break;
                    case "text": ToggleTool(AnnotationTool.Text); break;
                    case "step": ToggleTool(AnnotationTool.StepNumber); break;
                    case "undo": _doc.Undo(); Invalidate(); break;
                    case "redo": _doc.Redo(); Invalidate(); break;
                    case "scroll": CompleteWithOutcome(CaptureOutcomeKind.ScrollCapture); break;
                    case "ocr": CompleteWithOutcome(CaptureOutcomeKind.Ocr); break;
                    case "pin": CompleteWithOutcome(CaptureOutcomeKind.Pin); break;
                    case "save": ExecuteSave(); break;
                    case "cancel": CancelAndClose(); break;
                    case "confirm": CompleteWithOutcome(CaptureOutcomeKind.CopyToClipboard); break;
                }
                return true;
            }
            return true;
        }

        private bool HandleSubbarClick(Point pt)
        {
            if (_subbarRect.IsEmpty || !_subbarRect.Contains(pt)) return false;

            for (int i = 0; i < _colorDotRects.Length; i++)
            {
                if (_colorDotRects[i].Contains(pt))
                {
                    _colorIndex = i;
                    if (_doc.SelectedItem != null)
                    {
                        _doc.PushUndoSnapshot();
                        _doc.SelectedItem.Color = AppleAnnotationColors[i];
                    }
                    Invalidate();
                    return true;
                }
            }
            for (int i = 0; i < _sizeDotRects.Length; i++)
            {
                if (_sizeDotRects[i].Contains(pt))
                {
                    _sizeIndex = i;
                    if (_doc.SelectedItem != null)
                    {
                        _doc.PushUndoSnapshot();
                        _doc.SelectedItem.StrokeWidth = StrokeSizes[i];
                    }
                    Invalidate();
                    return true;
                }
            }
            if (_activeTool == AnnotationTool.Mosaic)
            {
                if (_mosaicSegMosaic.Contains(pt)) { _mosaicBlurMode = false; Invalidate(); return true; }
                if (_mosaicSegBlur.Contains(pt)) { _mosaicBlurMode = true; Invalidate(); return true; }
            }
            return true;
        }

        private void ToggleTool(AnnotationTool tool)
        {
            _activeTool = (_activeTool == tool) ? AnnotationTool.None : tool;
            _doc.SelectedItem = null;
            Cursor = _activeTool != AnnotationTool.None ? Cursors.Cross : Cursors.Default;
            Invalidate();
        }

        private void EnsureSelectionCropUpToDate()
        {
            if (_selection.Width <= 0 || _selection.Height <= 0 || _snapshot == null)
                return;
            if (_selectionBaseCrop != null && _selectionBaseRect == _selection)
                return;

            if (_selectionBaseCrop != null)
            {
                _selectionBaseCrop.Dispose();
                _selectionBaseCrop = null;
            }

            // Ultra-fast direct crop straight from RawBgra (zero full-screen GDI+ Bitmap allocation!)
            Bitmap crop = _snapshot.CropFromRawBgra(_selection);
            if (crop == null && _brightBase != null)
            {
                Rectangle safe = Rectangle.Intersect(_selection, new Rectangle(0, 0, _brightBase.Width, _brightBase.Height));
                if (safe.Width <= 0 || safe.Height <= 0) return;
                crop = new Bitmap(safe.Width, safe.Height, PixelFormat.Format32bppPArgb);
                using (Graphics g = Graphics.FromImage(crop))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.DrawImage(_brightBase, new Rectangle(0, 0, safe.Width, safe.Height), safe, GraphicsUnit.Pixel);
                }
            }
            _selectionBaseCrop = crop;
            _selectionBaseRect = _selection;
        }

        private Bitmap RenderFinalOutputBitmap()
        {
            if (_fixedBitmapMode && _fullResSourceBitmap != null)
            {
                return _doc.RenderCompositeAtFullResolution(_fullResSourceBitmap, _fixedScaleX, _fixedScaleY);
            }
            EnsureSelectionCropUpToDate();
            if (_selectionBaseCrop == null) return null;
            return _doc.RenderComposite(_selectionBaseCrop);
        }

        // Encode to a unique sibling before replacing an existing file. A failed encoder,
        // locked target or failed rename leaves the original and the editable capture intact.
        internal static void SaveImageAtomically(string path, Action<Stream> encode)
        {
            string target = Path.GetFullPath(path);
            string temp = Path.Combine(Path.GetDirectoryName(target), Path.GetRandomFileName());
            bool created = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    encode(stream);
                    stream.Flush(true);
                }
                if (File.Exists(target)) File.Replace(temp, target, null);
                else File.Move(temp, target);
                created = false;
            }
            finally
            {
                if (created)
                {
                    try { File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private void ExecuteSave()
        {
            CommitInlineTextEditor();
            Bitmap output = null;
            bool restoreTopMost = TopMost;
            try
            {
                TopMost = false;
                using (SaveFileDialog sfd = new SaveFileDialog())
                {
                    sfd.Title = "保存截图 - SnapDeck";
                    sfd.Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg";
                    sfd.FileName = string.Format("SnapDeck_{0:yyyyMMdd_HHmmss}.png", DateTime.Now);
                    if (sfd.ShowDialog(this) != DialogResult.OK) return;
                    output = RenderFinalOutputBitmap();
                    if (output == null) return;
                    ImageFormat fmt = sfd.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                        || sfd.FileName.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ? ImageFormat.Jpeg : ImageFormat.Png;
                    SaveImageAtomically(sfd.FileName, delegate(Stream stream) { output.Save(stream, fmt); });
                    Result = new CaptureResult
                    {
                        Outcome = CaptureOutcomeKind.SavedToFile,
                        Image = output,
                        ScreenSelectionRect = ClientRectToScreen(_selection),
                        SavedPath = sfd.FileName
                    };
                    output = null; // ownership transferred to Result
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存失败，截图和标注已保留。请重试或更换位置。\n" + ex.Message,
                    "SnapDeck", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            finally
            {
                if (output != null) output.Dispose();
                if (!IsDisposed && Result.Outcome != CaptureOutcomeKind.SavedToFile)
                {
                    TopMost = restoreTopMost;
                    Activate();
                }
            }
            Close();
        }

        private void CompleteWithOutcome(CaptureOutcomeKind kind)
        {
            CommitInlineTextEditor();
            if (kind == CaptureOutcomeKind.ScrollCapture)
            {
                Result = new CaptureResult
                {
                    Outcome = CaptureOutcomeKind.ScrollCapture,
                    ScreenSelectionRect = ClientRectToScreen(_selection)
                };
                Close();
                return;
            }

            Bitmap finalBmp = RenderFinalOutputBitmap();
            Result = new CaptureResult
            {
                Outcome = kind,
                Image = finalBmp,
                ScreenSelectionRect = ClientRectToScreen(_selection)
            };
            Close();
        }

        private void CancelAndClose()
        {
            CancelInlineTextEditor();
            Result = new CaptureResult { Outcome = CaptureOutcomeKind.Cancelled };
            Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int w = Width;
            int h = Height;
            if (w <= 0 || h <= 0) return;
            float dpi = AppleTheme.GetDpiScale(this);

            if (_snapshot != null && _snapshot.HasNativeBlitSurfaces && EnsureComposeSurface(w, h))
            {
                if (_composeFullDirty || !_composeInitialized)
                {
                    ComposeFullScene(w, h, dpi);
                }
                else if (_composeDynamicDirty)
                {
                    ComposeDynamicDelta(w, h, dpi);
                }

                IntPtr dstHdc = e.Graphics.GetHdc();
                try
                {
                    // Win32 BeginPaint clips dstHdc to the exact multi-rect HRGN (our dirty strips + any external uncovered region)
                    Rectangle clip = Rectangle.Intersect(e.ClipRectangle, new Rectangle(0, 0, w, h));
                    if (clip.Width > 0 && clip.Height > 0)
                    {
                        Win32Native.BitBlt(dstHdc, clip.X, clip.Y, clip.Width, clip.Height, _composeMemDc, clip.X, clip.Y, Win32Native.SRCCOPY);
                    }
                }
                finally
                {
                    e.Graphics.ReleaseHdc(dstHdc);
                }
                return;
            }

            RenderOverlayScene(e.Graphics, e.ClipRectangle, w, h, dpi);
        }

        private Rectangle ComputeSizePillDirtyBounds(Rectangle r, float dpi, int canvasW, int canvasH)
        {
            float pillW = 210f * dpi;
            float pillH = 26f * dpi;
            float px = r.Left;
            float py = r.Top - pillH - 6f * dpi;
            if (py < 4f) py = r.Top + 6f * dpi;
            if (px + pillW > canvasW - 4f) px = canvasW - pillW - 4f;
            if (px < 4f) px = 4f;
            return Rectangle.Inflate(new Rectangle((int)px, (int)py, (int)Math.Ceiling(pillW), (int)Math.Ceiling(pillH)), 6, 6);
        }

        private Rectangle ComputeLoupeCardBounds(Point pt, float dpi, int canvasW, int canvasH)
        {
            int cellPx = AppleTheme.S(11, dpi);
            int viewW = LoupeGridN * cellPx;
            int viewH = LoupeGridN * cellPx;
            int infoH = AppleTheme.S(46, dpi);
            int pad = AppleTheme.S(6, dpi);
            int cardW = viewW + pad * 2;
            int cardH = viewH + infoH + pad * 2;

            int lx = pt.X + AppleTheme.S(20, dpi);
            int ly = pt.Y + AppleTheme.S(22, dpi);
            if (lx + cardW > canvasW - 8) lx = pt.X - cardW - AppleTheme.S(16, dpi);
            if (ly + cardH > canvasH - 8) ly = pt.Y - cardH - AppleTheme.S(16, dpi);
            if (lx < 8) lx = 8;
            if (ly < 8) ly = 8;
            return new Rectangle(lx, ly, cardW, cardH);
        }

        private void RenderOverlayScene(Graphics g, Rectangle clipRect, int canvasW, int canvasH, float dpi)
        {
            Rectangle fullBounds = new Rectangle(0, 0, canvasW, canvasH);
            Rectangle dirty = (clipRect.IsEmpty || clipRect.Width <= 0 || clipRect.Height <= 0)
                ? fullBounds
                : Rectangle.Intersect(clipRect, fullBounds);
            if (dirty.Width <= 0 || dirty.Height <= 0) return;

            Rectangle activeRect = (_phase == OverlayPhase.IdleHover) ? _hoverCandidate : _selection;

            // 1. Ultra-fast zero-overdraw native GDI BitBlt (or SourceCopy PArgb fallback):
            //    Every pixel in dirty is copied AT MOST ONCE -> < 1.5ms full 1080p/1440p!
            bool blitted = false;
            if (_snapshot != null && _snapshot.HasNativeBlitSurfaces)
            {
                IntPtr dstHdc = IntPtr.Zero;
                try
                {
                    dstHdc = g.GetHdc();
                    blitted = _snapshot.BitBltSceneZeroOverdraw(dstHdc, dirty, activeRect);
                }
                catch
                {
                    blitted = false;
                }
                finally
                {
                    if (dstHdc != IntPtr.Zero) g.ReleaseHdc(dstHdc);
                }
            }

            if (!blitted)
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Default;

                if (_dimmedBase != null)
                {
                    Rectangle bright = (activeRect.Width > 0 && activeRect.Height > 0)
                        ? Rectangle.Intersect(activeRect, dirty)
                        : Rectangle.Empty;
                    if (bright.Width <= 0 || bright.Height <= 0)
                    {
                        g.DrawImage(_dimmedBase, dirty, dirty, GraphicsUnit.Pixel);
                    }
                    else
                    {
                        int topH = bright.Top - dirty.Top;
                        if (topH > 0) { Rectangle r = new Rectangle(dirty.Left, dirty.Top, dirty.Width, topH); g.DrawImage(_dimmedBase, r, r, GraphicsUnit.Pixel); }
                        int botH = dirty.Bottom - bright.Bottom;
                        if (botH > 0) { Rectangle r = new Rectangle(dirty.Left, bright.Bottom, dirty.Width, botH); g.DrawImage(_dimmedBase, r, r, GraphicsUnit.Pixel); }
                        int leftW = bright.Left - dirty.Left;
                        if (leftW > 0) { Rectangle r = new Rectangle(dirty.Left, bright.Top, leftW, bright.Height); g.DrawImage(_dimmedBase, r, r, GraphicsUnit.Pixel); }
                        int rightW = dirty.Right - bright.Right;
                        if (rightW > 0) { Rectangle r = new Rectangle(bright.Right, bright.Top, rightW, bright.Height); g.DrawImage(_dimmedBase, r, r, GraphicsUnit.Pixel); }
                        if (_brightBase != null) g.DrawImage(_brightBase, bright, bright, GraphicsUnit.Pixel);
                    }
                }
            }

            RenderVectorOverlaysOnly(g, dirty, activeRect, canvasW, canvasH, dpi);
        }

        private void RenderVectorOverlaysOnly(Graphics g, Rectangle dirty, Rectangle activeRect, int canvasW, int canvasH, float dpi)
        {
            // Switch back to SourceOver for crisp anti-aliased overlays
            g.CompositingMode = CompositingMode.SourceOver;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // 2. Vector annotations clipped inside selection (ZERO bitmap clone during DraggingNew/MovingSelection/ResizingSelection!)
            if (_phase != OverlayPhase.IdleHover &&
                _selection.Width > 0 && _selection.Height > 0 &&
                (_doc.Items.Count > 0 || _activeDrawingItem != null) &&
                dirty.IntersectsWith(_selection))
            {
                bool isLiveSelectionMove = (_phase == OverlayPhase.DraggingNew ||
                                            _phase == OverlayPhase.MovingSelection ||
                                            _phase == OverlayPhase.ResizingSelection);
                bool needMosaicCrop = !isLiveSelectionMove &&
                    (_doc.HasMosaicAnnotation() || (_activeDrawingItem is MosaicAnnotation));
                if (needMosaicCrop)
                {
                    EnsureSelectionCropUpToDate();
                }

                GraphicsState clipState = g.Save();
                g.SetClip(_selection);
                _doc.RenderOnto(g, _selectionBaseCrop, new PointF(_selection.X, _selection.Y), _phase == OverlayPhase.Selected);
                if (_activeDrawingItem != null)
                {
                    GraphicsState ds = g.Save();
                    g.TranslateTransform(_selection.X, _selection.Y);
                    _activeDrawingItem.Draw(g, _selectionBaseCrop);
                    g.Restore(ds);
                }
                g.Restore(clipState);
            }

            // 3. Crisp Apple Blue selection frame + 8 circular handles + size pill
            if (activeRect.Width > 0 && activeRect.Height > 0)
            {
                Pen fp = (_phase == OverlayPhase.IdleHover) ? _penFrameHover : _penFrameSel;
                g.DrawRectangle(fp, activeRect.X - 0.5f, activeRect.Y - 0.5f, activeRect.Width + 1f, activeRect.Height + 1f);

                if (_phase == OverlayPhase.Selected && !_fixedBitmapMode)
                {
                    Point[] handles = GetSelectionHandleCenters();
                    float r = 4.2f * dpi;
                    for (int i = 0; i < handles.Length; i++)
                    {
                        RectangleF hr = new RectangleF(handles[i].X - r, handles[i].Y - r, r * 2f, r * 2f);
                        g.FillEllipse(_brushHandleFill, hr);
                        g.DrawEllipse(_penHandleStroke, hr);
                    }
                }

                DrawSizeCapsule(g, activeRect, dpi, canvasW, canvasH);
            }

            // 4. Apple pixel magnifier loupe during IdleHover / DraggingNew / ResizingSelection (O(1) RawBgra, 0 GetPixel!)
            if (!_fixedBitmapMode && (_phase == OverlayPhase.IdleHover || _phase == OverlayPhase.DraggingNew || _phase == OverlayPhase.ResizingSelection))
            {
                Rectangle loupeBox = Rectangle.Inflate(ComputeLoupeCardBounds(_cursorClient, dpi, canvasW, canvasH), 10, 10);
                if (dirty.IntersectsWith(loupeBox))
                {
                    DrawPixelLoupe(g, _cursorClient, dpi, canvasW, canvasH);
                }
            }

            // 5. Floating macOS capsule toolbar & secondary style bar when Selected
            if (_phase == OverlayPhase.Selected && _selection.Width > 0 && _selection.Height > 0)
            {
                LayoutAndDrawToolbar(g, dpi, canvasW, canvasH);
            }
        }

        private void DrawSizeCapsule(Graphics g, Rectangle r, float dpi, int canvasW, int canvasH)
        {
            string txt = string.Format("{0} × {1}", r.Width, r.Height);
            if (_launchMode == CaptureLaunchMode.OcrSelect) txt += "  ·  OCR 划选";
            else if (_launchMode == CaptureLaunchMode.SilentOcr) txt += "  ·  静默快识";

            SizeF sz = g.MeasureString(txt, _fontSizePill, 400, _sfCenter);
            float pillW = (float)Math.Ceiling(sz.Width) + 14f * dpi;
            float pillH = 26f * dpi;
            float px = r.Left;
            float py = r.Top - pillH - 8f * dpi;
            if (py < 6f) py = r.Top + 8f * dpi;
            if (px + pillW > canvasW - 6f) px = canvasW - pillW - 6f;
            if (px < 6f) px = 6f;

            RectangleF pill = new RectangleF(px, py, pillW, pillH);
            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(pill, pillH / 2f))
            {
                g.FillPath(_brushPillBg, gp);
                g.DrawPath(_penPillBorder, gp);
            }

            g.DrawString(txt, _fontSizePill, _brushWhite, pill, _sfCenter);
        }

        private void DrawPixelLoupe(Graphics g, Point pt, float dpi, int canvasW, int canvasH)
        {
            if (_snapshot == null || _loupeMiniBmp == null) return;

            int cellPx = AppleTheme.S(11, dpi);
            int viewW = LoupeGridN * cellPx;
            int viewH = LoupeGridN * cellPx;
            int pad = AppleTheme.S(6, dpi);
            Rectangle cardRect = ComputeLoupeCardBounds(pt, dpi, canvasW, canvasH);
            int lx = cardRect.X;
            int ly = cardRect.Y;

            RectangleF card = new RectangleF(cardRect.X, cardRect.Y, cardRect.Width, cardRect.Height);
            AppleTheme.DrawSoftShadow(g, card, 14f * dpi, 2, 2f);

            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(card, 14f * dpi))
            {
                g.FillPath(_brushLoupeBg, gp);
                g.DrawPath(_penLoupeBorder, gp);
            }

            Rectangle viewRect = new Rectangle(lx + pad, ly + pad, viewW, viewH);
            int half = LoupeGridN >> 1;

            // Populate 11x11 mini bitmap directly from flat RawBgra cache (< 0.02ms, zero GetPixel!)
            _snapshot.CopyNeighborhoodBgra(pt.X, pt.Y, LoupeGridN, _loupeMiniBytes);
            BitmapData mbd = _loupeMiniBmp.LockBits(new Rectangle(0, 0, LoupeGridN, LoupeGridN), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                Marshal.Copy(_loupeMiniBytes, 0, mbd.Scan0, _loupeMiniBytes.Length);
            }
            finally
            {
                _loupeMiniBmp.UnlockBits(mbd);
            }

            // Crisp square pixel viewport (no curved GraphicsPath alpha-mask rasterization overhead!)
            SmoothingMode oldSmooth = g.SmoothingMode;
            InterpolationMode oldInterp = g.InterpolationMode;
            PixelOffsetMode oldPix = g.PixelOffsetMode;

            g.SmoothingMode = SmoothingMode.None;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(_loupeMiniBmp, viewRect, new Rectangle(0, 0, LoupeGridN, LoupeGridN), GraphicsUnit.Pixel);

            g.CompositingMode = CompositingMode.SourceOver;
            g.PixelOffsetMode = PixelOffsetMode.Default;

            // Subtle crisp 1px pixel grid + outer frame + center crosshair highlight
            for (int i = 1; i < LoupeGridN; i++)
            {
                g.DrawLine(_penLoupeGrid, viewRect.X + i * cellPx, viewRect.Top, viewRect.X + i * cellPx, viewRect.Bottom);
                g.DrawLine(_penLoupeGrid, viewRect.Left, viewRect.Y + i * cellPx, viewRect.Right, viewRect.Y + i * cellPx);
            }
            g.DrawRectangle(_penLoupeBorder, viewRect.X, viewRect.Y, viewRect.Width - 1, viewRect.Height - 1);

            int midX = viewRect.X + half * cellPx;
            int midY = viewRect.Y + half * cellPx;
            g.DrawRectangle(_penLoupeCross, midX, midY, cellPx, cellPx);

            g.SmoothingMode = oldSmooth;
            g.InterpolationMode = oldInterp;
            g.PixelOffsetMode = oldPix;

            // O(1) color swatch + hex/rgb + coordinates
            Color centerCol = SampleFrozenPixel(pt);
            int infoY = viewRect.Bottom + AppleTheme.S(6, dpi);
            int sw = AppleTheme.S(11, dpi);
            _brushLoupeSwatch.Color = centerCol;
            g.FillEllipse(_brushLoupeSwatch, lx + pad + 2, infoY + AppleTheme.S(3, dpi), sw, sw);
            g.DrawEllipse(_penLoupeSwatchRim, lx + pad + 2, infoY + AppleTheme.S(3, dpi), sw, sw);

            string colStr = _showRgbFormat
                ? string.Format("{0},{1},{2}", centerCol.R, centerCol.G, centerCol.B)
                : string.Format("#{0:X2}{1:X2}{2:X2}", centerCol.R, centerCol.G, centerCol.B);
            string subStr = string.Format("({0}, {1}) · C复制", pt.X + _snapshot.VirtualBounds.X, pt.Y + _snapshot.VirtualBounds.Y);

            RectangleF topR = new RectangleF(lx + pad + sw + AppleTheme.S(7, dpi), infoY - 1, viewW - sw - AppleTheme.S(8, dpi), AppleTheme.S(18, dpi));
            g.DrawString(colStr, _fontLoupeTop, _brushWhite, topR, _sfLeftMid);

            RectangleF subR = new RectangleF(lx + pad, infoY + AppleTheme.S(19, dpi), viewW, AppleTheme.S(18, dpi));
            g.DrawString(subStr, _fontLoupeSub, _brushLoupeSubText, subR, _sfLeftMid);
        }

        private void LayoutAndDrawToolbar(Graphics g, float dpi, int canvasW, int canvasH)
        {
            GraphicsState tbState = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float btnSize = 34f * dpi;
            float btnGap = 3f * dpi;
            float sepW = 11f * dpi;
            float padX = 8f * dpi;
            float padY = 6f * dpi;

            float totalW = padX * 2f;
            for (int i = 0; i < _toolbarButtons.Count; i++)
            {
                totalW += btnSize;
                if (i < _toolbarButtons.Count - 1) totalW += btnGap;
                if (_toolbarButtons[i].IsSeparatorAfter) totalW += sepW;
            }
            float totalH = btnSize + padY * 2f;

            // Clamp within the screen containing the selection's bottom-right corner
            Point anchorScreen = new Point(_selection.Right - 1 + _snapshot.VirtualBounds.X, _selection.Bottom - 1 + _snapshot.VirtualBounds.Y);
            Screen scr = Screen.FromPoint(anchorScreen);
            Rectangle wa = scr != null ? ScreenRectToClient(scr.WorkingArea) : new Rectangle(0, 0, canvasW, canvasH);
            // Clamp wa to actual canvas (important when rendering synthetic showcase canvases)
            wa = Rectangle.Intersect(wa, new Rectangle(0, 0, canvasW, canvasH));
            if (wa.Width < 100 || wa.Height < 100) wa = new Rectangle(0, 0, canvasW, canvasH);

            // Fit the full tool strip on narrow or portrait displays. Use the same
            // transformed bounds for painting, hover feedback and hit testing.
            if (totalW > wa.Width - 16f)
            {
                float fit = (wa.Width - 16f) / totalW;
                btnSize *= fit; btnGap *= fit; sepW *= fit;
                padX *= fit; padY *= fit; totalW *= fit; totalH *= fit;
            }
            float toolScale = btnSize / 34f;
            float tx = _selection.Right - totalW;
            if (tx < wa.Left + 8f) tx = wa.Left + 8f;
            if (tx + totalW > wa.Right - 8f) tx = wa.Right - totalW - 8f;

            float subH = (_activeTool != AnnotationTool.None) ? (34f * dpi + 6f * dpi) : 0f;
            float ty = _selection.Bottom + 10f * dpi;
            bool placeSubBelow = true;

            if (ty + totalH + subH > wa.Bottom - 8f)
            {
                // Try above selection
                float aboveY = _selection.Top - totalH - 10f * dpi;
                if (aboveY - subH >= wa.Top + 8f)
                {
                    ty = aboveY;
                    placeSubBelow = false;
                }
                else
                {
                    // Place inside bottom of selection
                    ty = Math.Min(wa.Bottom - totalH - 10f * dpi, _selection.Bottom - totalH - 10f * dpi);
                    placeSubBelow = false;
                }
            }

            _toolbarRect = new RectangleF(tx, ty, totalW, totalH);
            float barRad = 16f * toolScale;

            AppleTheme.DrawSoftShadow(g, _toolbarRect, barRad, 4, 3f);
            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(_toolbarRect, barRad))
            {
                g.FillPath(_brushToolbarBg, gp);
                g.DrawPath(_penToolbarBorder, gp);
            }

            // Layout & render each vector icon button
            float curX = tx + padX;
            float curY = ty + padY;
            ToolbarButtonSpec hoveredSpec = null;

            for (int i = 0; i < _toolbarButtons.Count; i++)
            {
                ToolbarButtonSpec btn = _toolbarButtons[i];
                btn.Bounds = new RectangleF(curX, curY, btnSize, btnSize);

                bool isSelectedTool = IsToolButtonActive(btn.Id);
                bool isDisabled = (btn.Id == "undo" && !_doc.CanUndo) || (btn.Id == "redo" && !_doc.CanRedo);
                bool isHovered = string.Equals(_hoveredBtnId, btn.Id, StringComparison.Ordinal) && !isDisabled;
                if (isHovered) hoveredSpec = btn;

                if (btn.IsPrimaryAccent)
                {
                    using (GraphicsPath bgp = AppleTheme.BuildRoundedRect(btn.Bounds, btn.IsPrimaryAccent ? btnSize / 2 : 10f * toolScale))
                    {
                        g.FillPath(isHovered ? _brushAccentHover : _brushAccent, bgp);
                    }
                }
                else if (isSelectedTool)
                {
                    using (GraphicsPath bgp = AppleTheme.BuildRoundedRect(btn.Bounds, btn.IsPrimaryAccent ? btnSize / 2 : 10f * toolScale))
                    {
                        g.FillPath(_brushToolbarActiveBg, bgp);
                    }
                }
                else if (isHovered)
                {
                    using (GraphicsPath bgp = AppleTheme.BuildRoundedRect(btn.Bounds, btn.IsPrimaryAccent ? btnSize / 2 : 10f * toolScale))
                    {
                        g.FillPath(_brushToolbarHover, bgp);
                    }
                }

                Color iconColor;
                if (btn.IsPrimaryAccent) iconColor = Color.White;
                else if (isDisabled) iconColor = Color.FromArgb(138, _pal.TextTertiary);
                else if (isSelectedTool) iconColor = _pal.IsDark ? Color.FromArgb(128, 195, 255) : _pal.Accent;
                else if (btn.Id == "cancel" && isHovered) iconColor = _pal.Danger;
                else iconColor = _pal.TextPrimary;

                float iconPad = 7f * toolScale;
                RectangleF iconRect = new RectangleF(
                    btn.Bounds.X + iconPad, btn.Bounds.Y + iconPad,
                    btn.Bounds.Width - iconPad * 2f, btn.Bounds.Height - iconPad * 2f);
                AppleVectorIcons.Draw(g, btn.Icon, iconRect, iconColor, (btn.IsPrimaryAccent ? 2f : 1.65f) * toolScale);

                curX += btnSize + btnGap;
                if (btn.IsSeparatorAfter)
                {
                    float sx = curX + (sepW - btnGap) * 0.5f;
                    g.DrawLine(_penDivider, sx, ty + 11f * toolScale, sx, ty + totalH - 11f * toolScale);
                    curX += sepW;
                }
            }

            // Secondary style pill bar when an annotation tool is active
            if (_activeTool != AnnotationTool.None)
            {
                DrawSecondaryStyleBar(g, dpi, placeSubBelow, wa);
            }
            else
            {
                _subbarRect = RectangleF.Empty;
            }

            // Crisp floating tooltip pill with strict multi-edge anti-overflow & subbar avoidance
            if (hoveredSpec != null)
            {
                SizeF tsz = g.MeasureString(hoveredSpec.Tooltip, _fontTooltip, 400, _sfCenter);
                float tw = (float)Math.Ceiling(tsz.Width) + 14f * dpi;
                float th = 26f * dpi;
                float ttx = hoveredSpec.Bounds.X + (hoveredSpec.Bounds.Width - tw) * 0.5f;
                ttx = Math.Max(wa.Left + 6f, Math.Min(wa.Right - tw - 6f, ttx));

                // Prefer opposite side of subbar so tooltip never covers color/size dots
                float aboveToolbarY = _toolbarRect.Top - th - 6f * dpi;
                float belowToolbarY = _toolbarRect.Bottom + 6f * dpi;
                float tty = placeSubBelow ? aboveToolbarY : belowToolbarY;

                if (tty < wa.Top + 4f)
                {
                    tty = !_subbarRect.IsEmpty && placeSubBelow ? (_subbarRect.Bottom + 6f * dpi) : belowToolbarY;
                }
                if (tty + th > wa.Bottom - 4f)
                {
                    tty = !_subbarRect.IsEmpty && !placeSubBelow ? (_subbarRect.Top - th - 6f * dpi) : aboveToolbarY;
                }
                tty = Math.Max(wa.Top + 4f, Math.Min(wa.Bottom - th - 4f, tty));

                RectangleF tr = new RectangleF(ttx, tty, tw, th);
                using (GraphicsPath tgp = AppleTheme.BuildRoundedRect(tr, 9f * dpi))
                {
                    g.FillPath(_brushTooltipBg, tgp);
                }
                g.DrawString(hoveredSpec.Tooltip, _fontTooltip, _brushWhite, tr, _sfCenter);
            }

            g.Restore(tbState);
        }

        private void DrawSecondaryStyleBar(Graphics g, float dpi, bool placeBelow, Rectangle wa)
        {
            bool isMosaic = _activeTool == AnnotationTool.Mosaic;
            float barH = 34f * dpi;
            float barW = isMosaic ? 216f * dpi : 264f * dpi;

            float sx = _toolbarRect.Left;
            if (sx + barW > wa.Right - 8f) sx = wa.Right - barW - 8f;
            float sy = placeBelow ? (_toolbarRect.Bottom + 6f * dpi) : (_toolbarRect.Top - barH - 6f * dpi);
            if (sy < wa.Top + 6f) sy = _toolbarRect.Bottom + 6f * dpi;
            if (sy + barH > wa.Bottom - 6f) sy = _toolbarRect.Top - barH - 6f * dpi;

            _subbarRect = new RectangleF(sx, sy, barW, barH);
            float rad = 13f * dpi;

            AppleTheme.DrawSoftShadow(g, _subbarRect, rad, 3, 2f);
            using (GraphicsPath gp = AppleTheme.BuildRoundedRect(_subbarRect, rad))
            {
                g.FillPath(_brushToolbarBg, gp);
                g.DrawPath(_penToolbarBorder, gp);
            }

            // 3 stroke/size dots on left
            float cx = sx + 12f * dpi;
            float midY = sy + barH * 0.5f;
            float[] dotDiams = new float[] { 6f * dpi, 9.5f * dpi, 13f * dpi };
            for (int i = 0; i < 3; i++)
            {
                float box = 22f * dpi;
                _sizeDotRects[i] = new RectangleF(cx, midY - box * 0.5f, box, box);
                bool active = (_sizeIndex == i);
                if (active)
                {
                    g.FillEllipse(_brushToolbarActiveBg, _sizeDotRects[i]);
                }
                float d = dotDiams[i];
                g.FillEllipse(active ? _brushAccent : _brushTextSecondary,
                    _sizeDotRects[i].X + (box - d) * 0.5f, _sizeDotRects[i].Y + (box - d) * 0.5f, d, d);
                cx += box + 3f * dpi;
            }

            // Vertical divider
            cx += 4f * dpi;
            g.DrawLine(_penDivider, cx, sy + 7f * dpi, cx, sy + barH - 7f * dpi);
            cx += 9f * dpi;

            if (isMosaic)
            {
                // Zero out color hit rects so clicks don't mis-hit
                for (int i = 0; i < _colorDotRects.Length; i++) _colorDotRects[i] = RectangleF.Empty;

                // Two-segment Apple switch: 马赛克 | 模糊
                float segW = 52f * dpi;
                float segH = 22f * dpi;
                RectangleF container = new RectangleF(cx, midY - segH * 0.5f, segW * 2f + 4f * dpi, segH);
                using (GraphicsPath cgp = AppleTheme.BuildRoundedRect(container, 6f * dpi))
                {
                    g.FillPath(_brushCapsuleBg, cgp);
                }

                _mosaicSegMosaic = new RectangleF(container.X + 2f * dpi, container.Y + 2f * dpi, segW, segH - 4f * dpi);
                _mosaicSegBlur = new RectangleF(_mosaicSegMosaic.Right, container.Y + 2f * dpi, segW, segH - 4f * dpi);

                RectangleF activeSeg = _mosaicBlurMode ? _mosaicSegBlur : _mosaicSegMosaic;
                using (GraphicsPath agp = AppleTheme.BuildRoundedRect(activeSeg, 5f * dpi))
                {
                    g.FillPath(_brushCardBg, agp);
                }

                g.DrawString("马赛克", _fontSubbar, !_mosaicBlurMode ? _brushAccent : _brushTextSecondary, _mosaicSegMosaic, _sfCenter);
                g.DrawString("模糊", _fontSubbar, _mosaicBlurMode ? _brushAccent : _brushTextSecondary, _mosaicSegBlur, _sfCenter);
            }
            else
            {
                _mosaicSegMosaic = RectangleF.Empty;
                _mosaicSegBlur = RectangleF.Empty;

                // 6 curated Apple color dots
                float box = 22f * dpi;
                float dotD = 14f * dpi;
                using (Pen ring = new Pen(_pal.Accent, 1.8f))
                using (Pen rim = new Pen(Color.FromArgb(65, _pal.IsDark ? 255 : 0, _pal.IsDark ? 255 : 0, _pal.IsDark ? 255 : 0), 1f))
                {
                    for (int i = 0; i < AppleAnnotationColors.Length; i++)
                    {
                        _colorDotRects[i] = new RectangleF(cx, midY - box * 0.5f, box, box);
                        bool selected = (_colorIndex == i);
                        float dx = _colorDotRects[i].X + (box - dotD) * 0.5f;
                        float dy = _colorDotRects[i].Y + (box - dotD) * 0.5f;

                        if (selected)
                        {
                            g.DrawEllipse(ring, dx - 2.5f * dpi, dy - 2.5f * dpi, dotD + 5f * dpi, dotD + 5f * dpi);
                        }

                        _brushLoupeSwatch.Color = AppleAnnotationColors[i];
                        g.FillEllipse(_brushLoupeSwatch, dx, dy, dotD, dotD);
                        g.DrawEllipse(rim, dx, dy, dotD, dotD);
                        cx += box + 3f * dpi;
                    }
                }
            }
        }

        private bool IsToolButtonActive(string id)
        {
            if (id == "rect") return _activeTool == AnnotationTool.Rect;
            if (id == "ellipse") return _activeTool == AnnotationTool.Ellipse;
            if (id == "arrow") return _activeTool == AnnotationTool.Arrow;
            if (id == "brush") return _activeTool == AnnotationTool.Brush;
            if (id == "highlighter") return _activeTool == AnnotationTool.Highlighter;
            if (id == "mosaic") return _activeTool == AnnotationTool.Mosaic;
            if (id == "text") return _activeTool == AnnotationTool.Text;
            if (id == "step") return _activeTool == AnnotationTool.StepNumber;
            return false;
        }

        /// <summary>
        /// Automated v3.1 performance & UX verification helper:
        /// - Benchmarks pre-baked dimmed backdrop creation + 60 consecutive simulated drag & O(1) loupe frames
        ///   at both 1920x1080 and 2560x1440 with strict GDI handle leak check.
        /// - Verifies 1-click right-mouse exit in both Selected (tool=None) and Selected (tool=Arrow) states.
        /// </summary>
        public static void RunPerfAndRightClickSelfCheck(
            out double prebakeMs1080, out double avgFrameMs1080,
            out double prebakeMs1440, out double avgFrameMs1440,
            out int gdiDelta,
            out bool rightClickSelectedExited,
            out bool rightClickActiveToolExited,
            out bool zeroCropDuringDrag)
        {
            // 1. 1920x1080 benchmark + GDI handle leak verification
            zeroCropDuringDrag = true;
            BenchmarkResolution(1920, 1080, out prebakeMs1080, out avgFrameMs1080, out gdiDelta, ref zeroCropDuringDrag);

            // 2. 2560x1440 benchmark
            int dummyDelta;
            BenchmarkResolution(2560, 1440, out prebakeMs1440, out avgFrameMs1440, out dummyDelta, ref zeroCropDuringDrag);

            // 3. Right-click 1x immediate exit verification (Selected + tool=None, and Selected + tool=Arrow)
            rightClickSelectedExited = VerifySingleRightClickExit(AnnotationTool.None);
            rightClickActiveToolExited = VerifySingleRightClickExit(AnnotationTool.Arrow);
        }

        private static void BenchmarkResolution(int W, int H, out double prebakeMs, out double avgFrameMs, out int gdiDelta, ref bool zeroCropDuringDrag)
        {
            byte[] syntheticBgra = new byte[W * H * 4];
            for (int y = 0; y < H; y++)
            {
                int row = y * W * 4;
                byte gy = (byte)(y & 0xFF);
                for (int x = 0; x < W; x++)
                {
                    int idx = row + (x << 2);
                    syntheticBgra[idx] = (byte)(x & 0xFF);
                    syntheticBgra[idx + 1] = gy;
                    syntheticBgra[idx + 2] = (byte)((x + y) & 0xFF);
                    syntheticBgra[idx + 3] = 0; // Intentionally 0 like raw BitBlt to verify opaque alpha fix!
                }
            }

            // Warmup JIT once with tiny snapshot
            byte[] warmRaw = new byte[64 * 64 * 4];
            using (ScreenSnapshot ws = ScreenSnapshot.FromRawBgra(new Rectangle(0, 0, 64, 64), 64, 64, warmRaw))
            using (CaptureOverlayForm wf = new CaptureOverlayForm(ws, null, CaptureLaunchMode.Standard, false, false))
            using (Bitmap wb = new Bitmap(64, 64, PixelFormat.Format32bppPArgb))
            using (Graphics wg = Graphics.FromImage(wb))
            {
                wf._phase = OverlayPhase.DraggingNew;
                wf._selection = new Rectangle(4, 4, 40, 40);
                wf._cursorClient = new Point(44, 44);
                wf.RenderOverlayScene(wg, Rectangle.Empty, 64, 64, 1f);
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            uint gdiBefore;
            using (Process curProc = Process.GetCurrentProcess())
            {
                gdiBefore = Program.GetGuiResources(curProc.Handle, 0);
            }

            Stopwatch swPre = Stopwatch.StartNew();
            using (ScreenSnapshot snap = ScreenSnapshot.FromRawBgra(new Rectangle(0, 0, W, H), W, H, syntheticBgra))
            {
                swPre.Stop();
                prebakeMs = swPre.Elapsed.TotalMilliseconds;

                // Benchmark the EXACT real incremental _composeMemDc + BitBlt present pipeline used by Form.OnPaint!
                IntPtr targetDc = Win32Native.CreateCompatibleDC(IntPtr.Zero);
                IntPtr targetDib = IntPtr.Zero;
                IntPtr targetOld = IntPtr.Zero;
                IntPtr targetBits = IntPtr.Zero;
                try
                {
                    Win32Native.BITMAPINFO tbmi = new Win32Native.BITMAPINFO();
                    tbmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(Win32Native.BITMAPINFOHEADER));
                    tbmi.bmiHeader.biWidth = W;
                    tbmi.bmiHeader.biHeight = -H;
                    tbmi.bmiHeader.biPlanes = 1;
                    tbmi.bmiHeader.biBitCount = 32;
                    tbmi.bmiHeader.biCompression = Win32Native.BI_RGB;
                    tbmi.bmiHeader.biSizeImage = (uint)(W * H * 4);
                    targetDib = Win32Native.CreateDIBSection(targetDc, ref tbmi, Win32Native.DIB_RGB_COLORS, out targetBits, IntPtr.Zero, 0);
                    targetOld = Win32Native.SelectObject(targetDc, targetDib);

                    using (CaptureOverlayForm overlay = new CaptureOverlayForm(snap, null, CaptureLaunchMode.Standard, false, false))
                    {
                        overlay.EnsureComposeSurface(W, H);
                        overlay._phase = OverlayPhase.DraggingNew;
                        overlay._dragStartClient = new Point(120, 90);

                        // Frame 0 initial compose
                        overlay._selection = new Rectangle(120, 90, 180, 120);
                        overlay._cursorClient = new Point(300, 210);
                        overlay.ComposeFullScene(W, H, 1f);
                        Win32Native.BitBlt(targetDc, 0, 0, W, H, overlay._composeMemDc, 0, 0, Win32Native.SRCCOPY);

                        const int frames = 60;
                        Stopwatch swFrames = Stopwatch.StartNew();
                        for (int f = 1; f <= frames; f++)
                        {
                            int curW = 180 + f * 18;
                            int curH = 120 + f * 11;
                            Rectangle sel = new Rectangle(120, 90, Math.Min(W - 140, curW), Math.Min(H - 110, curH));
                            overlay._selection = sel;
                            overlay._cursorClient = new Point(sel.Right, sel.Bottom);
                            overlay._composeDynamicDirty = true;
                            overlay.ComposeDynamicDelta(W, H, 1f);
                            for (int di = 0; di < overlay._frameDirtyRects.Count; di++)
                            {
                                Rectangle dr = overlay._frameDirtyRects[di];
                                Win32Native.BitBlt(targetDc, dr.X, dr.Y, dr.Width, dr.Height, overlay._composeMemDc, dr.X, dr.Y, Win32Native.SRCCOPY);
                            }
                            if (overlay._selectionBaseCrop != null)
                            {
                                zeroCropDuringDrag = false;
                            }
                        }
                        swFrames.Stop();
                        avgFrameMs = swFrames.Elapsed.TotalMilliseconds / frames;

                        // Pixel integrity check on final frame: verify ZERO stale border ghosting inside selection!
                        // Frame 59 right edge was at x = 120 + 180 + 59*18 = 1362, which is now strictly INSIDE frame 60 selection (right=1380)!
                        int probeX = 120 + 180 + 59 * 18;
                        int probeY = 260;
                        int off = (probeY * W + probeX) * 4;
                        byte actualB = Marshal.ReadByte(targetBits, off);
                        byte actualG = Marshal.ReadByte(targetBits, off + 1);
                        byte actualR = Marshal.ReadByte(targetBits, off + 2);
                        Color expBright = snap.GetPixelFast(probeX, probeY);
                        if (actualB != expBright.B || actualG != expBright.G || actualR != expBright.R)
                        {
                            throw new InvalidOperationException(string.Format("Incremental compositor ghosting at ({0},{1}): got=({2},{3},{4}) exp=({5},{6},{7})",
                                probeX, probeY, actualR, actualG, actualB, expBright.R, expBright.G, expBright.B));
                        }
                    }
                }
                finally
                {
                    if (targetOld != IntPtr.Zero && targetDc != IntPtr.Zero) Win32Native.SelectObject(targetDc, targetOld);
                    if (targetDib != IntPtr.Zero) Win32Native.DeleteObject(targetDib);
                    if (targetDc != IntPtr.Zero) Win32Native.DeleteDC(targetDc);
                }
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            using (Process curProc = Process.GetCurrentProcess())
            {
                uint gdiAfter = Program.GetGuiResources(curProc.Handle, 0);
                gdiDelta = (int)gdiAfter - (int)gdiBefore;
            }
        }

        private static bool VerifySingleRightClickExit(AnnotationTool activeTool)
        {
            byte[] raw = new byte[320 * 240 * 4];
            using (ScreenSnapshot snap = ScreenSnapshot.FromRawBgra(new Rectangle(0, 0, 320, 240), 320, 240, raw))
            using (CaptureOverlayForm form = new CaptureOverlayForm(snap, null, CaptureLaunchMode.Standard, false, false))
            {
                form.ShowInTaskbar = false;
                form.TopMost = false;
                form.Location = new Point(-20000, -20000);
                form.Opacity = 0.01;
                form.Show();
                form._selection = new Rectangle(40, 30, 180, 120);
                form._phase = OverlayPhase.Selected;
                form._activeTool = activeTool;
                form.Result = new CaptureResult { Outcome = CaptureOutcomeKind.CopyToClipboard }; // sentinel

                form.HandleRightClick();
                return form.Result != null &&
                       form.Result.Outcome == CaptureOutcomeKind.Cancelled &&
                       (form.IsDisposed || !form.Visible);
            }
        }

        /// <summary>
        /// Renders a pixel-accurate high-DPI visual showcase of CaptureOverlayForm (selection, handles,
        /// loupe magnifier, macOS capsule toolbar, secondary style bar, and vector annotations) for automated visual audit.
        /// </summary>
        public static Bitmap RenderVisualShowcaseSample(bool isDark)
        {
            int W = 1040, H = 640;
            Bitmap bg = new Bitmap(W, H, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bg))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                using (LinearGradientBrush desk = new LinearGradientBrush(
                    new Point(0, 0), new Point(W, H),
                    isDark ? Color.FromArgb(255, 22, 28, 42) : Color.FromArgb(255, 224, 236, 248),
                    isDark ? Color.FromArgb(255, 36, 28, 52) : Color.FromArgb(255, 240, 246, 242)))
                {
                    g.FillRectangle(desk, 0, 0, W, H);
                }

                // Mock clean dashboard card inside selection region
                Rectangle cardR = new Rectangle(120, 76, 700, 390);
                using (GraphicsPath gp = AppleTheme.BuildRoundedRect(cardR, 14f))
                using (SolidBrush cb = new SolidBrush(isDark ? Color.FromArgb(255, 36, 36, 40) : Color.White))
                {
                    g.FillPath(cb, gp);
                }
                using (Font fH = AppleTheme.CreateFont(15f, FontStyle.Bold))
                using (Font fB = AppleTheme.CreateFont(10.5f, FontStyle.Regular))
                using (SolidBrush tBr = new SolidBrush(isDark ? Color.FromArgb(245, 245, 247) : Color.FromArgb(29, 29, 31)))
                using (SolidBrush sBr = new SolidBrush(isDark ? Color.FromArgb(152, 152, 157) : Color.FromArgb(110, 110, 115)))
                {
                    g.DrawString("SnapDeck v3.1 · 2026 季度核心指标", fH, tBr, 156f, 108f);
                    g.DrawString("120FPS 极速截图 · 右键一键退出 · 双栏直出 OCR · 抗杀软 OTA", fB, sBr, 156f, 142f);
                    g.DrawString("隐私账号：user_secret_8842@example.com（马赛克保护）", fB, tBr, 156f, 355f);
                }
                // Mini chart bars
                int[] vals = new int[] { 90, 130, 165, 145, 195 };
                Color[] cols = new Color[] {
                    Color.FromArgb(255, 56, 189, 248), Color.FromArgb(255, 14, 165, 233),
                    Color.FromArgb(255, 0, 122, 255), Color.FromArgb(255, 16, 185, 129),
                    Color.FromArgb(255, 52, 199, 89)
                };
                for (int i = 0; i < vals.Length; i++)
                {
                    RectangleF bar = new RectangleF(165 + i * 72, 325 - vals[i] * 0.68f, 44, vals[i] * 0.68f);
                    using (GraphicsPath bp = AppleTheme.BuildRoundedRect(bar, 6f))
                    using (SolidBrush bb = new SolidBrush(cols[i]))
                        g.FillPath(bb, bp);
                }
            }

            using (ScreenSnapshot snap = new ScreenSnapshot { VirtualBounds = new Rectangle(0, 0, W, H), Image = bg })
            using (CaptureOverlayForm overlay = new CaptureOverlayForm(snap, null, CaptureLaunchMode.Standard, false, isDark))
            {
                overlay._selection = new Rectangle(120, 76, 700, 390);
                overlay._phase = OverlayPhase.Selected;
                overlay._activeTool = AnnotationTool.Arrow;
                overlay._hoveredBtnId = "arrow";

                overlay._doc.AddItem(new RectAnnotation { Color = AppleAnnotationColors[0], StrokeWidth = 3f, Start = new PointF(320, 102), End = new PointF(392, 258) });
                overlay._doc.AddItem(new ArrowAnnotation { Color = AppleAnnotationColors[0], StrokeWidth = 4f, Start = new PointF(492, 145), End = new PointF(402, 168) });
                overlay._doc.AddItem(new StepNumberAnnotation { Color = AppleAnnotationColors[4], Center = new PointF(515, 138), Number = 1, Radius = 13f });
                overlay._doc.AddItem(new TextAnnotation { Color = AppleAnnotationColors[4], Position = new PointF(536, 124), FontSizePt = 13f, Text = "重点增长" });
                overlay._doc.AddItem(new MosaicAnnotation { Start = new PointF(108, 276), End = new PointF(336, 304), IsBlur = false, BlockSize = 9 });
                overlay._doc.SelectedItem = null;

                Bitmap result = new Bitmap(W, H, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(result))
                {
                    overlay.RenderOverlayScene(g, Rectangle.Empty, W, H, 1f);
                    overlay.DrawPixelLoupe(g, new Point(820, 118), 1f, W, H);
                }
                return result;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_detector != null)
                {
                    _detector.UiaCandidatesUpdated -= OnUiaCandidatesUpdated;
                }
                if (_selectionBaseCrop != null)
                {
                    _selectionBaseCrop.Dispose();
                    _selectionBaseCrop = null;
                }
                if (_textEditor != null)
                {
                    _textEditor.Dispose();
                    _textEditor = null;
                }
                DisposeComposeSurface();
                DisposePaintCache();
                _brightBase = null;
                _dimmedBase = null;
            }
            base.Dispose(disposing);
        }
    }
}
