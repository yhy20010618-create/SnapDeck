using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace TableClipImg
{
    /// <summary>
    /// Unified Apple HIG interactive OCR result window (SnapDeck v3.1):
    /// - Opens instantaneously with zero blank-desktop wait (displays subtle "正在识别文字…" while async OCR runs).
    /// - Always reveals full formatted recognition text immediately by default in an editable Apple result card,
    ///   paired with the interactive original-image word-selection canvas.
    /// - Automatically switches between Side-by-Side (normal captures) and Top/Bottom Stacked layout (wide banners aspect > 1.9).
    /// - Supports one-click collapse/expand of original image, synchronized Copy Selected / Copy All, Enter quick-copy-close,
    ///   and strict current-monitor WorkingArea clamping.
    /// </summary>
    public sealed class OcrOverlayForm : Form, IThemedWindow
    {
        private sealed class OcrImageCanvasControl : Control
        {
            public OcrImageCanvasControl()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            }
        }

        private readonly Bitmap _sourceImage;
        private OcrRecognitionResult _ocr;
        private bool _isPendingRecognition;
        private ApplePalette _pal;
        private readonly Action<string> _onCopyText;
        private readonly Rectangle? _anchorScreenRect;
        private bool _isStackedLayout;

        private bool _showImagePane = true;
        private readonly HashSet<OcrWordBox> _selectedWords = new HashSet<OcrWordBox>();
        private bool _isSelecting = false;
        private PointF _dragStartImg = PointF.Empty;
        private PointF _dragEndImg = PointF.Empty;
        private bool _isMovingWindow = false;
        private Point _winMoveStartScreen = Point.Empty;
        private Point _winStartLoc = Point.Empty;

        private Rectangle _imageDrawRect = Rectangle.Empty; // Relative to _imageCanvas
        private float _imgScale = 1f;
        private float _dpi = 1f;

        private Bitmap _headerIconBmp;
        private Panel _headerBar;
        private Label _lblTitle;
        private Label _lblStatusBadge;
        private AppleButton _btnHeaderClose;

        private OcrImageCanvasControl _imageCanvas;
        private AppleCardPanel _resultCard;
        private Label _lblResultTitle;
        private Label _lblResultMeta;
        private Panel _resultDivider;
        private TextBox _txtResult;
        private Label _lblStateNotice;
        private Panel _downloadPanel;
        private Label _lblDownloadTitle;
        private Panel _downloadProgressBar;
        private Label _lblDownloadDetail;
        private int _downloadPercent = 0;
        private bool _isDownloadingEngine = false;
        private Label _lblFallbackBanner;

        private Panel _footerBar;
        private AppleButton _btnToggleImage;
        private AppleButton _btnCopySel;
        private AppleButton _btnClose;
        private AppleButton _btnCopyAll;
        private Timer _copiedFeedbackTimer;

        public bool IsStackedLayout { get { return _isStackedLayout; } }
        public bool IsResultCardVisible { get { return _resultCard != null && _resultCard.Visible; } }
        public bool IsImagePaneVisible { get { return _showImagePane; } }
        public bool IsPendingRecognition { get { return _isPendingRecognition; } }
        public string ResultText { get { return _txtResult != null ? _txtResult.Text : ""; } }

        public OcrOverlayForm(
            Bitmap sourceImage,
            OcrRecognitionResult ocr,
            Rectangle? anchorScreenRect,
            Action<string> onCopyText,
            bool? overrideDarkMode = null)
        {
            if (sourceImage == null) throw new ArgumentNullException("sourceImage");
            _sourceImage = (Bitmap)sourceImage.Clone();
            _ocr = ocr;
            _isPendingRecognition = (ocr == null);
            _anchorScreenRect = anchorScreenRect;
            _onCopyText = onCopyText;
            _pal = ApplePalette.Create(overrideDarkMode.HasValue ? overrideDarkMode.Value : AppleTheme.IsDarkMode());

            Text = "SnapDeck 文字识别";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = true;
            DoubleBuffered = true;
            KeyPreview = true;
            BackColor = _pal.WindowBg;
            ForeColor = _pal.TextPrimary;

            _dpi = AppleTheme.GetDpiScale(this);

            BuildControls();
            ApplyLayout(true);
            RefreshOcrContent();
        }

        private void BuildControls()
        {
            // 1. Minimalist Apple drag header
            _headerBar = new Panel();
            _headerBar.BackColor = _pal.WindowBg;
            _headerBar.MouseDown += OnHeaderMouseDown;
            _headerBar.MouseMove += OnHeaderMouseMove;
            _headerBar.MouseUp += OnHeaderMouseUp;
            Controls.Add(_headerBar);

            int iconSz = AppleTheme.S(32, _dpi);
            _headerIconBmp = AppleTheme.RenderSnapDeckIconBitmap(iconSz, true);
            PictureBox pic = new PictureBox();
            pic.Image = _headerIconBmp;
            pic.SizeMode = PictureBoxSizeMode.StretchImage;
            pic.BackColor = Color.Transparent;
            pic.Bounds = new Rectangle(AppleTheme.S(19, _dpi), AppleTheme.S(14, _dpi), iconSz, iconSz);
            pic.MouseDown += OnHeaderMouseDown;
            pic.MouseMove += OnHeaderMouseMove;
            pic.MouseUp += OnHeaderMouseUp;
            _headerBar.Controls.Add(pic);

            _lblTitle = new AppleLabel();
            _lblTitle.Text = "文字识别";
            _lblTitle.Font = AppleTheme.CreateFont(13f, FontStyle.Bold);
            _lblTitle.ForeColor = _pal.TextPrimary;
            _lblTitle.BackColor = Color.Transparent;
            _lblTitle.Bounds = new Rectangle(AppleTheme.S(61, _dpi), 0, AppleTheme.S(76, _dpi), AppleTheme.S(60, _dpi));
            _lblTitle.MouseDown += OnHeaderMouseDown;
            _lblTitle.MouseMove += OnHeaderMouseMove;
            _lblTitle.MouseUp += OnHeaderMouseUp;
            _headerBar.Controls.Add(_lblTitle);

            _lblStatusBadge = new AppleLabel();
            _lblStatusBadge.Text = "";
            _lblStatusBadge.Font = AppleTheme.CreateFont(9.5f, FontStyle.Regular);
            _lblStatusBadge.ForeColor = _pal.TextSecondary;
            _lblStatusBadge.BackColor = Color.Transparent;
            _lblStatusBadge.AutoSize = false;
            _lblStatusBadge.MouseDown += OnHeaderMouseDown;
            _lblStatusBadge.MouseMove += OnHeaderMouseMove;
            _lblStatusBadge.MouseUp += OnHeaderMouseUp;
            _headerBar.Controls.Add(_lblStatusBadge);

            _btnHeaderClose = new AppleButton();
            _btnHeaderClose.Palette = _pal;
            _btnHeaderClose.Variant = AppleButtonVariant.Ghost;
            _btnHeaderClose.CornerRadius = 16f;
            _btnHeaderClose.AccessibleName = "关闭";
            _btnHeaderClose.Font = AppleTheme.CreateFont(14f, FontStyle.Regular);
            _btnHeaderClose.Text = "×";
            _btnHeaderClose.Size = new Size(AppleTheme.S(32, _dpi), AppleTheme.S(32, _dpi));
            _btnHeaderClose.TabStop = false;
            _btnHeaderClose.Click += delegate { Close(); };
            _headerBar.Controls.Add(_btnHeaderClose);

            // 2. Interactive original image canvas card (word-box highlight & drag-select)
            _imageCanvas = new OcrImageCanvasControl();
            _imageCanvas.BackColor = _pal.WindowBg;
            _imageCanvas.Paint += OnImageCanvasPaint;
            _imageCanvas.MouseDown += OnImageCanvasMouseDown;
            _imageCanvas.MouseMove += OnImageCanvasMouseMove;
            _imageCanvas.MouseUp += OnImageCanvasMouseUp;
            _imageCanvas.MouseDoubleClick += OnImageCanvasDoubleClick;
            Controls.Add(_imageCanvas);

            // 3. Default-visible Apple HIG recognition result card (direct editable/selectable text)
            _resultCard = new AppleCardPanel();
            _resultCard.Palette = _pal;
            _resultCard.CornerRadius = 16f;
            Controls.Add(_resultCard);

            _lblResultTitle = new AppleLabel();
            _lblResultTitle.Text = "识别结果";
            _lblResultTitle.Font = AppleTheme.CreateFont(11f, FontStyle.Bold);
            _lblResultTitle.ForeColor = _pal.TextPrimary;
            _lblResultTitle.BackColor = _pal.CardBg;
            _lblResultTitle.AutoSize = false;
            _resultCard.Controls.Add(_lblResultTitle);

            _lblResultMeta = new AppleLabel();
            _lblResultMeta.Text = "";
            _lblResultMeta.Font = AppleTheme.CreateFont(9.3f, FontStyle.Regular);
            _lblResultMeta.ForeColor = _pal.TextSecondary;
            _lblResultMeta.BackColor = _pal.CardBg;
            _lblResultMeta.AutoSize = false;
            _lblResultMeta.TextAlign = ContentAlignment.MiddleRight;
            _resultCard.Controls.Add(_lblResultMeta);

            _resultDivider = new Panel();
            _resultDivider.BackColor = BlendOver(_pal.CardBg, _pal.Divider);
            _resultCard.Controls.Add(_resultDivider);

            _txtResult = new TextBox();
            _txtResult.Multiline = true;
            _txtResult.WordWrap = true;
            _txtResult.BorderStyle = BorderStyle.None;
            _txtResult.HideSelection = false;
            _txtResult.AcceptsReturn = true;
            _txtResult.Font = AppleTheme.CreateFont(11f, FontStyle.Regular);
            _txtResult.BackColor = _pal.CardBg;
            _txtResult.ForeColor = _pal.TextPrimary;
            _txtResult.MouseUp += delegate { UpdateActionButtons(); };
            _txtResult.KeyUp += delegate { UpdateActionButtons(); };
            _txtResult.TextChanged += delegate
            {
                if (_selectedWords.Count != 0)
                {
                    _selectedWords.Clear();
                    _imageCanvas.Invalidate();
                }
                UpdateResultScrollbar();
                UpdateActionButtons();
            };
            _resultCard.Controls.Add(_txtResult);

            _lblStateNotice = new Label();
            _lblStateNotice.AutoSize = false;
            _lblStateNotice.TextAlign = ContentAlignment.MiddleCenter;
            _lblStateNotice.Font = AppleTheme.CreateFont(9.2f, FontStyle.Regular);
            _lblStateNotice.ForeColor = _pal.TextSecondary;
            _lblStateNotice.BackColor = _pal.CardBg;
            _lblStateNotice.Visible = false;
            _resultCard.Controls.Add(_lblStateNotice);

            // Elegant Apple HIG on-demand PP-OCRv5 pack download progress panel (shown only on first-time download)
            _downloadPanel = new Panel();
            _downloadPanel.BackColor = _pal.CardBg;
            _downloadPanel.Visible = false;
            _resultCard.Controls.Add(_downloadPanel);

            _lblDownloadTitle = new Label();
            _lblDownloadTitle.Text = "首次使用正在下载 PP-OCRv5 离线高精度引擎…";
            _lblDownloadTitle.AutoSize = false;
            _lblDownloadTitle.TextAlign = ContentAlignment.MiddleCenter;
            _lblDownloadTitle.Font = AppleTheme.CreateFont(9.2f, FontStyle.Bold);
            _lblDownloadTitle.ForeColor = _pal.TextPrimary;
            _lblDownloadTitle.BackColor = _pal.CardBg;
            _downloadPanel.Controls.Add(_lblDownloadTitle);

            _downloadProgressBar = new Panel();
            _downloadProgressBar.BackColor = _pal.CardBg;
            _downloadProgressBar.Paint += delegate(object s, PaintEventArgs pe)
            {
                Graphics g = pe.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF track = new RectangleF(0, 0, _downloadProgressBar.Width - 1, _downloadProgressBar.Height - 1);
                if (track.Width <= 2 || track.Height <= 2) return;
                using (GraphicsPath tgp = AppleTheme.BuildRoundedRect(track, track.Height * 0.5f))
                using (SolidBrush tb = new SolidBrush(_pal.CapsuleBg))
                {
                    g.FillPath(tb, tgp);
                }
                if (_downloadPercent > 0)
                {
                    float fw = Math.Max(track.Height, track.Width * (_downloadPercent / 100f));
                    RectangleF fill = new RectangleF(0, 0, Math.Min(track.Width, fw), track.Height);
                    using (GraphicsPath fgp = AppleTheme.BuildRoundedRect(fill, track.Height * 0.5f))
                    using (SolidBrush fb = new SolidBrush(_pal.Accent))
                    {
                        g.FillPath(fb, fgp);
                    }
                }
            };
            _downloadPanel.Controls.Add(_downloadProgressBar);

            _lblDownloadDetail = new Label();
            _lblDownloadDetail.Text = "仅需下载一次（约 23.8 MB），完成后将永久本地离线极速识别";
            _lblDownloadDetail.AutoSize = false;
            _lblDownloadDetail.TextAlign = ContentAlignment.MiddleCenter;
            _lblDownloadDetail.Font = AppleTheme.CreateFont(8.2f, FontStyle.Regular);
            _lblDownloadDetail.ForeColor = _pal.TextSecondary;
            _lblDownloadDetail.BackColor = _pal.CardBg;
            _downloadPanel.Controls.Add(_lblDownloadDetail);

            // Subtle Apple notice banner shown only when offline fallback engine is active
            _lblFallbackBanner = new Label();
            _lblFallbackBanner.AutoSize = false;
            _lblFallbackBanner.TextAlign = ContentAlignment.MiddleLeft;
            _lblFallbackBanner.Font = AppleTheme.CreateFont(8f, FontStyle.Regular);
            _lblFallbackBanner.ForeColor = _pal.TextSecondary;
            _lblFallbackBanner.BackColor = BlendOver(_pal.CardBg, _pal.CapsuleBg);
            _lblFallbackBanner.Padding = new Padding(AppleTheme.S(8, _dpi), 0, AppleTheme.S(8, _dpi), 0);
            _lblFallbackBanner.Visible = false;
            _resultCard.Controls.Add(_lblFallbackBanner);

            // 4. Minimalist Apple bottom action bar
            _footerBar = new Panel();
            _footerBar.BackColor = _pal.WindowBg;
            _footerBar.MouseDown += OnHeaderMouseDown;
            _footerBar.MouseMove += OnHeaderMouseMove;
            _footerBar.MouseUp += OnHeaderMouseUp;
            Controls.Add(_footerBar);

            int btnH = AppleTheme.S(38, _dpi);

            _btnToggleImage = new AppleButton
            {
                Palette = _pal,
                Variant = AppleButtonVariant.Secondary,
                CornerRadius = 11f,
                Font = AppleTheme.CreateFont(10f, FontStyle.Regular),
                Text = "收起原图",
                Size = new Size(AppleTheme.S(92, _dpi), btnH),
                TabStop = false
            };
            _btnToggleImage.Click += delegate { ToggleImagePane(); };
            _footerBar.Controls.Add(_btnToggleImage);

            _btnCopySel = new AppleButton
            {
                Palette = _pal,
                Variant = AppleButtonVariant.Secondary,
                CornerRadius = 11f,
                Font = AppleTheme.CreateFont(10f, FontStyle.Regular),
                Text = "复制选中",
                Size = new Size(AppleTheme.S(122, _dpi), btnH),
                TabStop = false
            };
            _btnCopySel.Click += delegate { CopySelectionOnly(); };
            _footerBar.Controls.Add(_btnCopySel);

            _btnClose = new AppleButton
            {
                Palette = _pal,
                Variant = AppleButtonVariant.Ghost,
                CornerRadius = 11f,
                Font = AppleTheme.CreateFont(10f, FontStyle.Regular),
                Text = "关闭 (Esc)",
                Size = new Size(AppleTheme.S(78, _dpi), btnH),
                TabStop = false
            };
            _btnClose.Click += delegate { Close(); };
            _footerBar.Controls.Add(_btnClose);

            _btnCopyAll = new AppleButton
            {
                Palette = _pal,
                Variant = AppleButtonVariant.Primary,
                CornerRadius = 11f,
                Font = AppleTheme.CreateFont(10f, FontStyle.Bold),
                Glyph = VectorIcon.Copy,
                Text = "复制全部 (Enter)",
                Size = new Size(AppleTheme.S(166, _dpi), btnH),
                TabStop = false
            };
            _btnCopyAll.Click += delegate { CopyAllText(false); };
            _footerBar.Controls.Add(_btnCopyAll);

            _copiedFeedbackTimer = new Timer();
            _copiedFeedbackTimer.Interval = 1100;
            _copiedFeedbackTimer.Tick += delegate
            {
                _copiedFeedbackTimer.Stop();
                if (!IsDisposed && _btnCopyAll != null)
                {
                    _btnCopyAll.Glyph = VectorIcon.Copy;
                    _btnCopyAll.Text = "复制全部 (Enter)";
                }
            };
        }

        /// <summary>
        /// Updates the in-card Apple HIG progress bar while the PP-OCRv5 engine pack is downloading/installing.
        /// </summary>
        public void ApplyDownloadProgress(OcrPackProgress progress)
        {
            if (IsDisposed || Disposing || !_isPendingRecognition || progress == null) return;
            _isDownloadingEngine = true;
            _downloadPercent = Math.Max(0, Math.Min(100, progress.Percent));

            _lblStatusBadge.Text = string.Format("下载高精度引擎 {0}%", _downloadPercent);
            _lblResultMeta.Text = "首次自动配置 · 永久离线缓存";
            _txtResult.Visible = false;
            _lblStateNotice.Visible = false;
            _lblFallbackBanner.Visible = false;
            _downloadPanel.Visible = true;
            _lblDownloadTitle.Text = string.IsNullOrEmpty(progress.StatusText)
                ? "正在准备 PP-OCRv5 离线高精度引擎…"
                : progress.StatusText;

            if (progress.Stage == OcrPackDownloadStage.Downloading && progress.TotalBytes > 0)
            {
                _lblDownloadDetail.Text = string.Format("已完成 {0}% · 下载校验后将自动使用 PP-OCRv5 立即识别", _downloadPercent);
            }
            else if (progress.Stage == OcrPackDownloadStage.Verifying)
            {
                _lblDownloadDetail.Text = "正在进行 SHA-256 完整性校验，确保运行时安全无篡改…";
            }
            else if (progress.Stage == OcrPackDownloadStage.Extracting)
            {
                _lblDownloadDetail.Text = "正在解压模型与微软签名运行时，即将开始识别…";
            }
            else
            {
                _lblDownloadDetail.Text = "仅需下载一次（约 23.8 MB），完成后将永久本地离线极速识别";
            }

            _downloadProgressBar.Invalidate();
            PositionHeaderBadge();
            UpdateActionButtons();
        }

        /// <summary>
        /// Seamlessly applies completed asynchronous OCR recognition results onto the already-visible window.
        /// </summary>
        public void ApplyOcrResult(OcrRecognitionResult result)
        {
            if (IsDisposed) return;
            _ocr = result ?? new OcrRecognitionResult { ErrorMessage = "文字识别未返回结果。" };
            _isPendingRecognition = false;
            _isDownloadingEngine = false;
            _selectedWords.Clear();
            RefreshOcrContent();
            LayoutResultCardInner();
            if (_imageCanvas != null) _imageCanvas.Invalidate();
            Invalidate();
        }

        private void RefreshOcrContent()
        {
            if (_isPendingRecognition)
            {
                _lblFallbackBanner.Visible = false;
                if (_isDownloadingEngine)
                {
                    _downloadPanel.Visible = true;
                    _txtResult.Visible = false;
                    _lblStateNotice.Visible = false;
                }
                else
                {
                    _downloadPanel.Visible = false;
                    _lblStatusBadge.Text = "正在识别文字…";
                    _lblResultMeta.Text = OcrPackManager.IsPackReady() ? "PP-OCRv5 离线高精度识别中…" : "离线引擎准备中…";
                    _txtResult.Visible = false;
                    _lblStateNotice.Text = "正在识别文字…";
                    _lblStateNotice.Visible = true;
                }
                PositionHeaderBadge();
                UpdateActionButtons();
                return;
            }

            _downloadPanel.Visible = false;

            if (_ocr == null || !_ocr.Success)
            {
                string err = (_ocr != null && !string.IsNullOrWhiteSpace(_ocr.ErrorMessage))
                    ? _ocr.ErrorMessage
                    : "当前选区暂无法识别文字。";
                _lblStatusBadge.Text = (_ocr != null && _ocr.MissingLanguagePack) ? "缺少 OCR 语言包" : "识别提示";
                _lblResultMeta.Text = "离线文字识别";
                _txtResult.Text = "";
                _txtResult.Visible = false;
                _lblFallbackBanner.Visible = false;
                _lblStateNotice.Text = err;
                _lblStateNotice.Visible = true;
                PositionHeaderBadge();
                UpdateActionButtons();
                return;
            }

            string full = _ocr.FullText ?? "";
            int charCount = CountVisibleChars(full);
            string engineDisp = !string.IsNullOrWhiteSpace(_ocr.EngineDisplayLabel)
                ? _ocr.EngineDisplayLabel
                : FormatLangShort(_ocr.LanguageTag);

            bool showFallback = _ocr.UsedFallbackEngine && !string.IsNullOrWhiteSpace(_ocr.FallbackNotice);
            _lblFallbackBanner.Visible = showFallback;
            if (showFallback)
            {
                _lblFallbackBanner.Text = _ocr.FallbackNotice;
            }

            if (charCount == 0)
            {
                _lblStatusBadge.Text = string.IsNullOrEmpty(engineDisp)
                    ? "未识别到文字"
                    : string.Format("未识别到文字 · {0}", engineDisp);
                _lblResultMeta.Text = engineDisp;
                _txtResult.Text = "";
                _txtResult.Visible = false;
                _lblStateNotice.Text = "未在选区内识别到文字";
                _lblStateNotice.Visible = true;
            }
            else
            {
                _lblStatusBadge.Text = string.IsNullOrEmpty(engineDisp)
                    ? string.Format("共 {0} 字", charCount)
                    : string.Format("共 {0} 字 · {1}", charCount, engineDisp);
                _lblResultMeta.Text = string.Format("{0} 行   ·   可编辑", _ocr.Lines.Count);
                _lblStateNotice.Visible = false;
                _txtResult.Visible = true;
                _txtResult.Text = full.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
                _txtResult.SelectionStart = 0;
                _txtResult.SelectionLength = 0;
                UpdateResultScrollbar();
            }

            PositionHeaderBadge();
            UpdateActionButtons();
        }

        private void PositionHeaderBadge()
        {
            if (_lblTitle == null || _lblStatusBadge == null) return;
            int start = _lblTitle.Right + AppleTheme.S(10, _dpi);
            _lblStatusBadge.Bounds = new Rectangle(start, 0, Math.Max(1, _btnHeaderClose.Left - start - AppleTheme.S(8, _dpi)), _headerBar.Height);
        }

        private void ApplyLayout(bool initialPosition)
        {
            Screen scr = initialPosition && _anchorScreenRect.HasValue
                ? Screen.FromRectangle(_anchorScreenRect.Value)
                : (IsHandleCreated ? Screen.FromControl(this) : Screen.FromPoint(Cursor.Position));
            Rectangle wa = scr.WorkingArea;

            int pad = AppleTheme.S(20, _dpi);
            int paneGap = AppleTheme.S(14, _dpi);
            int headerH = AppleTheme.S(60, _dpi);
            int footerH = AppleTheme.S(70, _dpi);
            int imgPad = AppleTheme.S(16, _dpi);
            int imgHintH = AppleTheme.S(26, _dpi);

            int maxWinW = Math.Max(AppleTheme.S(480, _dpi), Math.Min(wa.Width - AppleTheme.S(28, _dpi), AppleTheme.S(1120, _dpi)));
            int maxWinH = Math.Max(AppleTheme.S(340, _dpi), Math.Min(wa.Height - AppleTheme.S(28, _dpi), AppleTheme.S(760, _dpi)));

            // A side-by-side card requires 310 + 340 logical pixels plus the gap and margins.
            _isStackedLayout = (double)_sourceImage.Width / _sourceImage.Height > 1.9 ||
                maxWinW < pad * 2 + paneGap + AppleTheme.S(310, _dpi) + AppleTheme.S(340, _dpi);
            int formW;
            int formH;

            if (!_showImagePane)
            {
                // Pure text focus mode
                _imageCanvas.Visible = false;
                int cardW = Math.Max(AppleTheme.S(444, _dpi), Math.Min(maxWinW - pad * 2, _isStackedLayout ? AppleTheme.S(640, _dpi) : AppleTheme.S(480, _dpi)));
                int cardH = Math.Max(AppleTheme.S(260, _dpi), Math.Min(maxWinH - headerH - footerH, AppleTheme.S(380, _dpi)));
                _resultCard.Bounds = new Rectangle(pad, headerH, cardW, cardH);
                formW = cardW + pad * 2;
                formH = headerH + cardH + footerH;
            }
            else if (_isStackedLayout)
            {
                // Adaptive Top/Bottom stacked layout for wide horizontal banners / single-line strips
                _imageCanvas.Visible = true;
                int minStackedW = AppleTheme.S(540, _dpi);
                int desiredW = Math.Max(minStackedW, Math.Min(AppleTheme.S(860, _dpi), _sourceImage.Width + imgPad * 2));
                int contentW = Math.Min(maxWinW - pad * 2, desiredW);

                int maxImgDispW = Math.Max(AppleTheme.S(260, _dpi), contentW - imgPad * 2);
                int available = maxWinH - headerH - footerH - paneGap;
                int minImgCardH = AppleTheme.S(96, _dpi);
                int minResH = Math.Min(AppleTheme.S(165, _dpi), available - minImgCardH);
                int maxImgDispH = Math.Min(available - minResH - imgPad * 2 - imgHintH,
                    Math.Min(AppleTheme.S(200, _dpi), (int)(wa.Height * 0.28)));
                _imgScale = Math.Min(1f, Math.Min((float)maxImgDispW / _sourceImage.Width, (float)maxImgDispH / _sourceImage.Height));
                int dispW = Math.Max(1, (int)Math.Round(_sourceImage.Width * _imgScale));
                int dispH = Math.Max(1, (int)Math.Round(_sourceImage.Height * _imgScale));

                int imgCardH = Math.Max(minImgCardH, dispH + imgPad * 2 + imgHintH);
                int maxResH = available - imgCardH;
                int resCardH = Math.Min(maxResH, AppleTheme.S(230, _dpi));

                _imageCanvas.Bounds = new Rectangle(pad, headerH, contentW, imgCardH);
                _imageDrawRect = new Rectangle(
                    (contentW - dispW) / 2,
                    imgPad + Math.Max(0, (imgCardH - imgPad * 2 - imgHintH - dispH) / 2),
                    dispW, dispH);

                _resultCard.Bounds = new Rectangle(pad, headerH + imgCardH + paneGap, contentW, resCardH);
                formW = contentW + pad * 2;
                formH = headerH + imgCardH + paneGap + resCardH + footerH;
            }
            else
            {
                // Side-by-Side Apple dual-pane layout: Original Image (Left) + Full Recognized Text Card (Right)
                _imageCanvas.Visible = true;
                int resultW = Math.Max(AppleTheme.S(340, _dpi), Math.Min(AppleTheme.S(410, _dpi), (int)((maxWinW - pad * 2 - paneGap) * 0.45)));
                int maxImgCardW = Math.Max(AppleTheme.S(280, _dpi), maxWinW - pad * 2 - paneGap - resultW);
                int maxBodyH = Math.Max(AppleTheme.S(260, _dpi), maxWinH - headerH - footerH);

                int maxImgDispW = Math.Max(AppleTheme.S(220, _dpi), maxImgCardW - imgPad * 2);
                int maxImgDispH = Math.Max(AppleTheme.S(180, _dpi), maxBodyH - imgPad * 2 - imgHintH);
                _imgScale = Math.Min(1f, Math.Min((float)maxImgDispW / _sourceImage.Width, (float)maxImgDispH / _sourceImage.Height));
                int dispW = Math.Max(1, (int)Math.Round(_sourceImage.Width * _imgScale));
                int dispH = Math.Max(1, (int)Math.Round(_sourceImage.Height * _imgScale));

                int imgCardW = Math.Max(AppleTheme.S(310, _dpi), Math.Min(maxImgCardW, dispW + imgPad * 2));
                int bodyH = Math.Max(AppleTheme.S(300, _dpi), Math.Min(maxBodyH, Math.Max(dispH + imgPad * 2 + imgHintH, AppleTheme.S(320, _dpi))));

                _imageCanvas.Bounds = new Rectangle(pad, headerH, imgCardW, bodyH);
                int imgAreaH = bodyH - imgPad * 2 - imgHintH;
                _imageDrawRect = new Rectangle(
                    (imgCardW - dispW) / 2,
                    imgPad + Math.Max(0, (imgAreaH - dispH) / 2),
                    dispW, dispH);

                _resultCard.Bounds = new Rectangle(pad + imgCardW + paneGap, headerH, resultW, bodyH);
                formW = pad * 2 + imgCardW + paneGap + resultW;
                formH = headerH + bodyH + footerH;
            }

            Size = new Size(formW, formH);

            // Layout header bar
            _headerBar.Bounds = new Rectangle(0, 0, formW, headerH);
            _btnHeaderClose.Location = new Point(formW - pad - _btnHeaderClose.Width + AppleTheme.S(4, _dpi), (headerH - _btnHeaderClose.Height) / 2);
            PositionHeaderBadge();

            // Layout inner controls inside Result Card
            LayoutResultCardInner();

            // Layout footer bar
            _footerBar.Bounds = new Rectangle(0, formH - footerH, formW, footerH);
            int btnY = (footerH - _btnCopyAll.Height) / 2;
            int gap = AppleTheme.S(8, _dpi);

            _btnToggleImage.Location = new Point(pad, btnY);
            _btnCopySel.Location = new Point(_btnToggleImage.Right + gap, btnY);
            _btnCopyAll.Location = new Point(formW - pad - _btnCopyAll.Width, btnY);
            _btnClose.Location = new Point(_btnCopyAll.Left - gap - _btnClose.Width, btnY);
            // The title bar and Esc remain available in text-only and narrow layouts.
            _btnClose.Visible = _btnClose.Left >= _btnCopySel.Right + gap;

            // Position cleanly inside current monitor working area
            int fx, fy;
            if (initialPosition)
            {
                if (_anchorScreenRect.HasValue)
                {
                    fx = _anchorScreenRect.Value.X + (_anchorScreenRect.Value.Width - Width) / 2;
                    fy = _anchorScreenRect.Value.Y + (_anchorScreenRect.Value.Height - Height) / 2;
                }
                else
                {
                    fx = wa.X + (wa.Width - Width) / 2;
                    fy = wa.Y + (wa.Height - Height) / 2;
                }
            }
            else
            {
                fx = Left;
                fy = Top;
            }

            fx = Math.Max(wa.Left + 10, Math.Min(wa.Right - Width - 10, fx));
            fy = Math.Max(wa.Top + 10, Math.Min(wa.Bottom - Height - 10, fy));
            Location = new Point(fx, fy);

            if (_imageCanvas != null) _imageCanvas.Invalidate();
            Invalidate();
        }

        private void LayoutResultCardInner()
        {
            if (_resultCard == null) return;
            int rPadX = AppleTheme.S(18, _dpi);
            int rHeaderH = AppleTheme.S(46, _dpi);
            _lblResultTitle.Bounds = new Rectangle(rPadX, 0, AppleTheme.S(74, _dpi), rHeaderH);
            _lblResultMeta.Bounds = new Rectangle(
                rPadX + AppleTheme.S(76, _dpi),
                0,
                Math.Max(40, _resultCard.Width - rPadX * 2 - AppleTheme.S(76, _dpi)), rHeaderH);
            _resultDivider.Bounds = new Rectangle(rPadX, rHeaderH, Math.Max(10, _resultCard.Width - rPadX * 2), 1);

            int txtTop = rHeaderH + AppleTheme.S(13, _dpi);
            int innerW = Math.Max(60, _resultCard.Width - rPadX * 2);
            int bottomPad = AppleTheme.S(12, _dpi);
            int bannerReserve = 0;

            if (_lblFallbackBanner != null && _lblFallbackBanner.Visible)
            {
                int bannerH = AppleTheme.S(26, _dpi);
                _lblFallbackBanner.Bounds = new Rectangle(rPadX, _resultCard.Height - bottomPad - bannerH, innerW, bannerH);
                bannerReserve = bannerH + AppleTheme.S(8, _dpi);
            }

            int txtH = Math.Max(40, _resultCard.Height - txtTop - bottomPad - bannerReserve);
            Rectangle bodyRect = new Rectangle(rPadX, txtTop, innerW, txtH);
            _txtResult.Bounds = bodyRect;
            _lblStateNotice.Bounds = bodyRect;

            if (_downloadPanel != null)
            {
                _downloadPanel.Bounds = bodyRect;
                int centerY = Math.Max(AppleTheme.S(12, _dpi), (bodyRect.Height - AppleTheme.S(78, _dpi)) / 2);
                int barMargin = AppleTheme.S(12, _dpi);
                int barW = Math.Max(AppleTheme.S(120, _dpi), bodyRect.Width - barMargin * 2);
                _lblDownloadTitle.Bounds = new Rectangle(0, centerY, bodyRect.Width, AppleTheme.S(24, _dpi));
                _downloadProgressBar.Bounds = new Rectangle(barMargin, centerY + AppleTheme.S(32, _dpi), barW, AppleTheme.S(7, _dpi));
                _lblDownloadDetail.Bounds = new Rectangle(0, centerY + AppleTheme.S(48, _dpi), bodyRect.Width, AppleTheme.S(22, _dpi));
            }

            UpdateResultScrollbar();
        }

        private void ToggleImagePane()
        {
            _showImagePane = !_showImagePane;
            _btnToggleImage.Text = _showImagePane ? "收起原图" : "显示原图";
            ApplyLayout(false);
        }

        private void UpdateResultScrollbar()
        {
            if (_txtResult == null || !_txtResult.Visible) return;
            string txt = _txtResult.Text ?? "";
            if (txt.Length == 0)
            {
                _txtResult.ScrollBars = ScrollBars.None;
                return;
            }
            Size measured = TextRenderer.MeasureText(
                txt,
                _txtResult.Font,
                new Size(Math.Max(40, _txtResult.Width - 6), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            _txtResult.ScrollBars = measured.Height > _txtResult.Height ? ScrollBars.Vertical : ScrollBars.None;
        }

        private void UpdateActionButtons()
        {
            bool hasTextBoxSel = _txtResult != null && _txtResult.Visible && _txtResult.SelectionLength > 0;
            bool hasImgSel = _selectedWords.Count > 0;
            bool hasAnySel = hasTextBoxSel || hasImgSel;

            _btnCopySel.Enabled = !_isPendingRecognition && hasAnySel;
            if (hasImgSel && !hasTextBoxSel)
            {
                _btnCopySel.Text = string.Format("复制选中 ({0})", _selectedWords.Count);
            }
            else
            {
                _btnCopySel.Text = "复制选中";
            }

            bool hasFullText = !_isPendingRecognition && !string.IsNullOrWhiteSpace(GetCurrentFullText());
            _btnCopyAll.Enabled = hasFullText;
            if (_isPendingRecognition)
            {
                _btnCopyAll.Text = "识别中…";
            }
            else if (!_copiedFeedbackTimer.Enabled)
            {
                _btnCopyAll.Text = "复制全部 (Enter)";
            }
        }

        private string GetCurrentFullText()
        {
            // Empty text is a valid edit. Never resurrect the original OCR response.
            return _txtResult == null || _isPendingRecognition ? "" : _txtResult.Text;
        }

        private void CopySelectionOnly()
        {
            string txt = null;
            if (_txtResult != null && _txtResult.Visible && _txtResult.SelectionLength > 0)
            {
                txt = _txtResult.SelectedText;
            }
            else if (_selectedWords.Count > 0)
            {
                txt = NativeOcrEngine.FormatSelectedWords(new List<OcrWordBox>(_selectedWords));
            }
            if (string.IsNullOrWhiteSpace(txt)) return;
            DoCopy(txt, false);
        }

        private void CopyAllText(bool closeAfterCopy)
        {
            string txt = GetCurrentFullText();
            if (string.IsNullOrWhiteSpace(txt)) return;
            DoCopy(txt, closeAfterCopy);
        }

        private void DoCopy(string text, bool closeAfterCopy)
        {
            if (IsDisposed || Disposing || _isPendingRecognition) return;
            try
            {
                if (_onCopyText != null) _onCopyText(text);
                else
                {
                    uint seq;
                    if (!NativeClipboard.WritePlainTextClipboard(Handle, text, out seq))
                    {
                        AppleHudToast.ShowNear("复制失败，请重试", Cursor.Position);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("OCR copy failed: " + ex.Message);
                AppleHudToast.ShowNear("复制失败，请重试", Cursor.Position);
                return;
            }
            if (IsDisposed || Disposing) return;
            int charCount = CountVisibleChars(text);
            AppleHudToast.ShowNear(string.Format("已复制 {0} 字", charCount), Cursor.Position);

            if (closeAfterCopy)
            {
                Close();
                return;
            }

            if (_btnCopyAll != null && !IsDisposed)
            {
                _btnCopyAll.Glyph = VectorIcon.Confirm;
                _btnCopyAll.Text = "已复制";
                _copiedFeedbackTimer.Stop();
                _copiedFeedbackTimer.Start();
            }
        }

        internal static int CountVisibleChars(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int cnt = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c != '\r' && c != '\n') cnt++;
            }
            return cnt;
        }

        private static string FormatLangShort(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return "";
            if (tag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase)) return "简体中文";
            if (tag.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase)) return "繁体中文";
            if (tag.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return "English";
            return tag;
        }

        private static Color BlendOver(Color bg, Color fg)
        {
            float a = fg.A / 255f;
            int r = (int)Math.Round(fg.R * a + bg.R * (1f - a));
            int g = (int)Math.Round(fg.G * a + bg.G * (1f - a));
            int b = (int)Math.Round(fg.B * a + bg.B * (1f - a));
            return Color.FromArgb(255, Math.Min(255, r), Math.Min(255, g), Math.Min(255, b));
        }

        void IThemedWindow.ApplyTheme(bool dark)
        {
            if (_pal.IsDark == dark) return;
            var previous = _pal;
            _pal = ApplePalette.Create(dark);
            AppleTheme.RecolorDialog(this, previous, _pal);
            _resultDivider.BackColor = BlendOver(_pal.CardBg, _pal.Divider);
            _lblFallbackBanner.BackColor = BlendOver(_pal.CardBg, _pal.CapsuleBg);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppleTheme.ApplyWindowChrome(this, _pal.IsDark);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if ((m.Msg == 0x007e || m.Msg == 0x02e0) && !IsDisposed && !Disposing && _footerBar != null)
                ApplyLayout(false);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // Keep initial focus on Form (not inside TextBox) so pressing Enter or Ctrl+C immediately copies full result!
            ActiveControl = null;
            Focus();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                Close();
                return;
            }

            bool inTextBox = (_txtResult != null && _txtResult.Focused);

            if (e.KeyCode == Keys.Enter && (!inTextBox || e.Control))
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (_selectedWords.Count > 0 && !inTextBox)
                {
                    string selTxt = NativeOcrEngine.FormatSelectedWords(new List<OcrWordBox>(_selectedWords));
                    if (!string.IsNullOrWhiteSpace(selTxt)) DoCopy(selTxt, true);
                }
                else
                {
                    CopyAllText(true);
                }
                return;
            }

            if (e.Control && e.KeyCode == Keys.C)
            {
                if (inTextBox && _txtResult.SelectionLength > 0)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    DoCopy(_txtResult.SelectedText, false);
                    return;
                }
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (_selectedWords.Count > 0)
                {
                    CopySelectionOnly();
                }
                else
                {
                    CopyAllText(false);
                }
                return;
            }

            if (!inTextBox && e.Control && e.KeyCode == Keys.A && _ocr != null && _ocr.AllWords.Count > 0)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                _selectedWords.Clear();
                for (int i = 0; i < _ocr.AllWords.Count; i++) _selectedWords.Add(_ocr.AllWords[i]);
                UpdateActionButtons();
                if (_imageCanvas != null) _imageCanvas.Invalidate();
                return;
            }

            base.OnKeyDown(e);
        }

        private void OnHeaderMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            _isMovingWindow = true;
            _winMoveStartScreen = Cursor.Position;
            _winStartLoc = Location;
        }

        private void OnHeaderMouseMove(object sender, MouseEventArgs e)
        {
            if (!_isMovingWindow) return;
            Point cur = Cursor.Position;
            Location = new Point(_winStartLoc.X + (cur.X - _winMoveStartScreen.X), _winStartLoc.Y + (cur.Y - _winMoveStartScreen.Y));
        }

        private void OnHeaderMouseUp(object sender, MouseEventArgs e)
        {
            _isMovingWindow = false;
        }

        private PointF CanvasToImage(Point canvasPt)
        {
            return new PointF(
                (canvasPt.X - _imageDrawRect.X) / _imgScale,
                (canvasPt.Y - _imageDrawRect.Y) / _imgScale);
        }

        private RectangleF ImageRectToCanvas(RectangleF imgRect)
        {
            return new RectangleF(
                _imageDrawRect.X + imgRect.X * _imgScale,
                _imageDrawRect.Y + imgRect.Y * _imgScale,
                imgRect.Width * _imgScale,
                imgRect.Height * _imgScale);
        }

        private void OnImageCanvasMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ActiveControl = null;
            Focus();

            if (_imageDrawRect.Contains(e.Location) && _ocr != null && _ocr.AllWords.Count > 0)
            {
                if (_txtResult != null && _txtResult.SelectionLength > 0)
                {
                    _txtResult.SelectionLength = 0;
                }
                _isSelecting = true;
                _dragStartImg = CanvasToImage(e.Location);
                _dragEndImg = _dragStartImg;
                UpdateWordSelectionFromDrag();
                _imageCanvas.Invalidate();
            }
            else
            {
                _isMovingWindow = true;
                _winMoveStartScreen = Cursor.Position;
                _winStartLoc = Location;
            }
        }

        private void OnImageCanvasDoubleClick(object sender, MouseEventArgs e)
        {
            if (!_imageDrawRect.Contains(e.Location) || _ocr == null) return;
            PointF imgPt = CanvasToImage(e.Location);
            for (int i = 0; i < _ocr.Lines.Count; i++)
            {
                if (RectangleF.Inflate(_ocr.Lines[i].Bounds, 6f, 6f).Contains(imgPt))
                {
                    _selectedWords.Clear();
                    for (int w = 0; w < _ocr.Lines[i].Words.Count; w++)
                        _selectedWords.Add(_ocr.Lines[i].Words[w]);
                    UpdateActionButtons();
                    _imageCanvas.Invalidate();
                    break;
                }
            }
        }

        private void OnImageCanvasMouseMove(object sender, MouseEventArgs e)
        {
            if (_isSelecting)
            {
                _dragEndImg = CanvasToImage(e.Location);
                UpdateWordSelectionFromDrag();
                _imageCanvas.Invalidate();
                return;
            }
            if (_isMovingWindow)
            {
                Point cur = Cursor.Position;
                Location = new Point(_winStartLoc.X + (cur.X - _winMoveStartScreen.X), _winStartLoc.Y + (cur.Y - _winMoveStartScreen.Y));
                return;
            }

            if (_imageDrawRect.Contains(e.Location) && _ocr != null && _ocr.Lines.Count > 0)
            {
                PointF imgPt = CanvasToImage(e.Location);
                bool overText = false;
                for (int i = 0; i < _ocr.Lines.Count; i++)
                {
                    if (RectangleF.Inflate(_ocr.Lines[i].Bounds, 5f, 5f).Contains(imgPt))
                    {
                        overText = true;
                        break;
                    }
                }
                _imageCanvas.Cursor = overText ? Cursors.IBeam : Cursors.Default;
            }
            else
            {
                _imageCanvas.Cursor = Cursors.Default;
            }
        }

        private void OnImageCanvasMouseUp(object sender, MouseEventArgs e)
        {
            _isSelecting = false;
            _isMovingWindow = false;
            if (_imageCanvas != null) _imageCanvas.Invalidate();
        }

        private void UpdateWordSelectionFromDrag()
        {
            _selectedWords.Clear();
            if (_ocr == null || _ocr.AllWords.Count == 0)
            {
                UpdateActionButtons();
                return;
            }

            float x1 = Math.Min(_dragStartImg.X, _dragEndImg.X);
            float y1 = Math.Min(_dragStartImg.Y, _dragEndImg.Y);
            float x2 = Math.Max(_dragStartImg.X, _dragEndImg.X);
            float y2 = Math.Max(_dragStartImg.Y, _dragEndImg.Y);
            RectangleF selRect = new RectangleF(x1 - 2f, y1 - 2f, Math.Max(4f, x2 - x1 + 4f), Math.Max(4f, y2 - y1 + 4f));

            for (int i = 0; i < _ocr.AllWords.Count; i++)
            {
                OcrWordBox wb = _ocr.AllWords[i];
                if (wb.Bounds.IntersectsWith(selRect))
                {
                    _selectedWords.Add(wb);
                }
            }
            UpdateActionButtons();
        }

        private void OnImageCanvasPaint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // Outer Apple rounded card
            RectangleF cardRect = new RectangleF(0.5f, 0.5f, _imageCanvas.Width - 1.5f, _imageCanvas.Height - 1.5f);
            using (GraphicsPath cardPath = AppleTheme.BuildRoundedRect(cardRect, 16f * _dpi))
            using (SolidBrush cardBg = new SolidBrush(_pal.CardBg))
            using (Pen cardBd = new Pen(_pal.CardBorder, 1f))
            {
                g.FillPath(cardBg, cardPath);
                g.DrawPath(cardBd, cardPath);
            }

            // Source image + interactive word bounding highlights
            using (GraphicsPath clip = AppleTheme.BuildRoundedRect(_imageDrawRect, 6f * _dpi))
            {
                GraphicsState st = g.Save();
                g.SetClip(clip);
                g.DrawImage(_sourceImage, _imageDrawRect);

                if (_ocr != null && _ocr.AllWords.Count > 0)
                {
                    using (SolidBrush faint = new SolidBrush(Color.FromArgb(7, 0, 122, 255)))
                    using (SolidBrush selBrush = new SolidBrush(Color.FromArgb(72, 0, 122, 255))) // rgba(0,122,255,0.28)
                    using (Pen selEdge = new Pen(Color.FromArgb(82, 0, 122, 255), 1f))
                    {
                        for (int i = 0; i < _ocr.AllWords.Count; i++)
                        {
                            OcrWordBox wb = _ocr.AllWords[i];
                            RectangleF cr = ImageRectToCanvas(wb.Bounds);
                            cr.Inflate(1.5f, 1.5f);
                            bool isSel = _selectedWords.Contains(wb);
                            using (GraphicsPath wp = AppleTheme.BuildRoundedRect(cr, 3f * _dpi))
                            {
                                g.FillPath(isSel ? selBrush : faint, wp);
                                if (isSel) g.DrawPath(selEdge, wp);
                            }
                        }
                    }
                }

                // Active drag-selection lasso feedback
                if (_isSelecting)
                {
                    PointF c1 = new PointF(_imageDrawRect.X + _dragStartImg.X * _imgScale, _imageDrawRect.Y + _dragStartImg.Y * _imgScale);
                    PointF c2 = new PointF(_imageDrawRect.X + _dragEndImg.X * _imgScale, _imageDrawRect.Y + _dragEndImg.Y * _imgScale);
                    RectangleF lasso = new RectangleF(Math.Min(c1.X, c2.X), Math.Min(c1.Y, c2.Y), Math.Abs(c2.X - c1.X), Math.Abs(c2.Y - c1.Y));
                    if (lasso.Width > 2f || lasso.Height > 2f)
                    {
                        using (SolidBrush lb = new SolidBrush(Color.FromArgb(30, 0, 122, 255)))
                        using (Pen lp = new Pen(Color.FromArgb(170, 0, 122, 255), 1f))
                        {
                            g.FillRectangle(lb, lasso);
                            g.DrawRectangle(lp, lasso.X, lasso.Y, lasso.Width, lasso.Height);
                        }
                    }
                }

                g.Restore(st);

                using (Pen imgBd = new Pen(_pal.CardBorder, 1f))
                {
                    g.DrawPath(imgBd, clip);
                }
            }

            // Subtle Apple hint caption at bottom of image card
            int hintH = AppleTheme.S(22, _dpi);
            Rectangle hintRect = new Rectangle(AppleTheme.S(12, _dpi), _imageCanvas.Height - hintH - AppleTheme.S(9, _dpi), _imageCanvas.Width - AppleTheme.S(24, _dpi), hintH);
            string hintText = _isPendingRecognition
                ? "正在分析原图文字区域…"
                : (_ocr != null && _ocr.AllWords.Count > 0 ? "在原图上拖动选字，双击选中整行" : "原图预览");
            using (Font hf = AppleTheme.CreateFont(9.3f, FontStyle.Regular))
                AppleTheme.DrawCaption(g, hintText, hf, hintRect, _pal.TextSecondary);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen bd = new Pen(_pal.CardBorder, 1f))
            {
                e.Graphics.DrawRectangle(bd, 0, 0, Width - 1, Height - 1);
            }
        }

        /// <summary>
        /// Renders a high-DPI visual showcase screenshot of the unified OCR result window (side-by-side or stacked, light or dark).
        /// </summary>
        public static Bitmap RenderVisualShowcaseSample(Bitmap sampleImg, OcrRecognitionResult ocr, bool isDark, bool preselectFirstLine = true)
        {
            using (OcrOverlayForm f = new OcrOverlayForm(sampleImg, ocr, null, null, isDark))
            {
                if (preselectFirstLine && ocr != null && ocr.AllWords.Count > 0)
                {
                    for (int i = 0; i < ocr.AllWords.Count; i++)
                    {
                        if (ocr.AllWords[i].LineIndex == 0) f._selectedWords.Add(ocr.AllWords[i]);
                    }
                    f.UpdateActionButtons();
                }
                return AppleTheme.CaptureFormBitmap(f, true);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_copiedFeedbackTimer != null)
                {
                    _copiedFeedbackTimer.Stop();
                    _copiedFeedbackTimer.Dispose();
                    _copiedFeedbackTimer = null;
                }
                if (_headerIconBmp != null)
                {
                    _headerIconBmp.Dispose();
                    _headerIconBmp = null;
                }
                if (_sourceImage != null)
                {
                    _sourceImage.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }
}
