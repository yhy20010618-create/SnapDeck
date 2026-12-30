using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace TableClipImg
{
    public sealed class SettingsForm : Form, IThemedWindow
    {
        private readonly AppSettings _settings;
        private readonly HotkeyManager _hotkeys;
        private readonly Action _onSettingsChanged, _onCheckUpdates, _onManageWire;
        private readonly Func<string> _getWireLabel;
        private ApplePalette _pal;
        private AppearancePicker _appearancePicker;
        private AppleButton _wireButton;
        private readonly Dictionary<HotkeyAction, AppleHotkeyPill> _pills = new Dictionary<HotkeyAction, AppleHotkeyPill>();
        private readonly Dictionary<HotkeyAction, Label> _conflictLabels = new Dictionary<HotkeyAction, Label>();
        private Bitmap _headerIconBmp;

        private Label _status;
        private readonly float _scale;
        private int S(float value) { return AppleTheme.S(value, _scale); }

        public SettingsForm(AppSettings settings, HotkeyManager hotkeys, Action onSettingsChanged, Action onCheckUpdates, bool? overrideDarkMode = null,
            Action onManageWire = null, Func<string> getWireLabel = null)
            : this(settings, hotkeys, onSettingsChanged, onCheckUpdates, overrideDarkMode, 0, Size.Empty, onManageWire, getWireLabel) { }

        internal SettingsForm(AppSettings settings, HotkeyManager hotkeys, Action onSettingsChanged, Action onCheckUpdates,
            bool? overrideDarkMode, float scale, Size workArea, Action onManageWire = null, Func<string> getWireLabel = null)
        {
            _settings = settings; _hotkeys = hotkeys; _onSettingsChanged = onSettingsChanged; _onCheckUpdates = onCheckUpdates;
            _onManageWire = onManageWire; _getWireLabel = getWireLabel;
            _pal = ApplePalette.Create(overrideDarkMode ?? AppleTheme.IsDarkMode());

            Text = "SnapDeck 工作台";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = DoubleBuffered = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = _pal.WindowBg; ForeColor = _pal.TextPrimary;
            try { Icon = AppleTheme.CreateSnapDeckIcon(32, true); } catch { }

            _scale = scale > 0 ? scale : AppleTheme.GetDpiScale(this);
            BuildLayout(workArea.IsEmpty ? Screen.FromPoint(Cursor.Position).WorkingArea.Size : workArea);
            Activated += delegate { RefreshStatus(); };
            if (_hotkeys != null) { _hotkeys.StatesChanged += OnHotkeyStatesChanged; RefreshConflictIndicators(); }
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); AppleTheme.ApplyWindowChrome(this, _pal.IsDark); }

        internal void RefreshStatus()
        {
            _status.Text = (_settings.Enabled ? "运行中" : "已暂停") + (_status.Width < S(130) ? " · " : "    ·    ") + UpdateManager.FormatShortVersion(UpdateManager.GetCurrentVersion());
            if (_wireButton != null && _getWireLabel != null)
            {
                string next = _getWireLabel();
                if (!string.IsNullOrEmpty(next) && _wireButton.Text != next) _wireButton.Text = next;
            }
            _status.Parent.Invalidate();
        }

        void IThemedWindow.ApplyTheme(bool dark)
        {
            if (_pal.IsDark != dark)
            {
                var previous = _pal;
                _pal = ApplePalette.Create(dark);
                AppleTheme.RecolorDialog(this, previous, _pal);
            }
            _appearancePicker.Sync(_pal, _settings.Appearance);
        }

        private void ChangeAppearance(string mode)
        {
            if (_settings.Appearance == mode) return;
            _settings.Appearance = mode;
            // Appearance alone must not re-register shortcuts or cancel clipboard activity.
            AppleTheme.ApplyAppearance(mode);
            _settings.Save();
        }

        private void BuildLayout(Size screen)
        {
            // Size cards in device pixels. Keep both columns on shorter laptop screens.
            int margin = S(26), gap = S(18), y = S(98), heading = S(52), row = S(65);
            int cardH = heading + 6 * row + S(6);
            int maxW = Math.Max(S(300), screen.Width - S(36));
            int maxH = Math.Max(S(230), screen.Height - S(62));
            int height = y + cardH + margin;
            int bar = SystemInformation.VerticalScrollBarWidth;
            bool stacked = maxW < S(768) + (height > maxH ? bar : 0);
            if (stacked) { y += S(50); height += gap + cardH + S(50); margin = S(16); }
            int reserved = height > maxH ? bar : 0;
            int width = Math.Min(S(stacked ? 462 : 852), maxW - reserved);
            ClientSize = new Size(width + reserved, Math.Min(height, maxH));
            var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, TabIndex = 0 };
            Controls.Add(viewport);
            viewport.SuspendLayout();
            var canvas = new Panel { Size = new Size(width, height), TabIndex = 0 };
            viewport.Controls.Add(canvas);
            int span = width - 2 * margin;
            int left = stacked ? span : (span - gap) * 53 / 100;
            int right = stacked ? span : span - left - gap;
            int secondX = stacked ? margin : margin + left + gap;
            int secondY = stacked ? y + cardH + gap : y;

            int side = S(62);
            _headerIconBmp = AppleTheme.RenderSnapDeckIconBitmap(side, true);
            canvas.Controls.Add(new PictureBox { Image = _headerIconBmp, SizeMode = PictureBoxSizeMode.StretchImage,
                Bounds = new Rectangle(margin - S(2), S(18), side, side), TabStop = false });
            int tx = margin + side + S(11);
            int bw = S(width < S(385) ? 86 : 120), bx = width - margin - bw;
            int pickerWidth = stacked ? Math.Min(span, S(314)) : S(286);
            int pickerX = stacked ? width - margin - pickerWidth : bx - S(16) - pickerWidth;
            int brandEnd = stacked ? bx : pickerX - S(64);
            bool compact = brandEnd - tx < S(150);
            Caption(canvas, "SnapDeck", compact ? 20 : 28, true, _pal.TextPrimary, tx, S(18), brandEnd - tx, S(34), "Segoe UI");
            _status = Caption(canvas, "", compact ? 11 : 13, false, _pal.TextSecondary, tx + S(17), S(54), brandEnd - tx - S(17), S(21));
            RefreshStatus();
            canvas.Paint += delegate(object sender, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(_settings.Enabled ? _pal.Success : _pal.Warning))
                    e.Graphics.FillEllipse(brush, tx + S(2), S(61), S(8), S(8));
            };
            int pickerY = S(stacked ? 91 : 30);
            if (!stacked || span - pickerWidth >= S(52))
                Caption(canvas, "外观", 13, false, _pal.TextSecondary, pickerX - S(42), pickerY, S(36), S(38));
            else { pickerWidth = span; pickerX = margin; }
            _appearancePicker = new AppearancePicker(_pal, _settings.Appearance, _scale,
                new Rectangle(pickerX, pickerY, pickerWidth, S(38))) { TabIndex = 2 };
            _appearancePicker.ModeChanged += ChangeAppearance;
            canvas.Controls.Add(_appearancePicker);
            var update = new AppleButton { Palette = _pal, DesignScale = _scale, CornerRadius = 11f, Text = "检查更新", TabIndex = 3,
                Glyph = bw >= S(100) ? (VectorIcon?)VectorIcon.Refresh : null, Font = UiFont(14, false),
                Bounds = new Rectangle(bx, S(30), bw, S(38)) };
            update.Click += delegate { if (_onCheckUpdates != null) _onCheckUpdates(); };
            canvas.Controls.Add(update);

            var card1 = Card(canvas, "功能", margin, y, left, cardH, 0);
            var card2 = Card(canvas, "快捷键", secondX, secondY, right, cardH, 1);
            AddToggleRow(card1, 0, WorkbenchSymbol.Capture, "截图与贴图", "截取屏幕、标注或悬浮贴图", _settings.CaptureEnabled, v => { _settings.CaptureEnabled = v; NotifyChanged(); });
            AddToggleRow(card1, 1, WorkbenchSymbol.Table, "表格转图片", "复制在线表格，粘贴为图片", _settings.TableAutoImageEnabled, v => { _settings.TableAutoImageEnabled = _settings.AutoMode = v; NotifyChanged(); });
            AddToggleRow(card1, 2, WorkbenchSymbol.Bridge, "跨机直通", "跨电脑复制 PPT 单页和原文件", _settings.PptBridgeEnabled, v => { _settings.PptBridgeEnabled = v; NotifyChanged(); });
            AddToggleRow(card1, 3, WorkbenchSymbol.Remote, "远控快捷键", "让远控窗口接收快捷键", _settings.AutoBypassHotkeysInRemote, v => { _settings.AutoBypassHotkeysInRemote = v; NotifyChanged(); });
            AddToggleRow(card1, 4, WorkbenchSymbol.Shield, "防卡键", "释放卡住的 Ctrl、Alt 等按键", _settings.ModifierKeyGuard, v => { _settings.ModifierKeyGuard = v; NotifyChanged(); });
            AddToggleRow(card1, 5, WorkbenchSymbol.Power, "开机启动", "登录 Windows 时自动运行", AppSettings.IsAutoStartEnabled(), v => { AppSettings.SetAutoStart(v, Application.ExecutablePath); NotifyChanged(); });
            AddHotkeyRow(card2, 0, "区域截图", HotkeyAction.Capture, _settings.HotkeyCapture, hk => { _settings.HotkeyCapture = hk; NotifyChanged(); });
            AddHotkeyRow(card2, 1, "悬浮贴图", HotkeyAction.Pin, _settings.HotkeyPin, hk => { _settings.HotkeyPin = hk; NotifyChanged(); });
            AddHotkeyRow(card2, 2, "显隐全部贴图", HotkeyAction.TogglePins, _settings.HotkeyTogglePins, hk => { _settings.HotkeyTogglePins = hk; NotifyChanged(); });
            AddHotkeyRow(card2, 3, "识别文字", HotkeyAction.Ocr, _settings.HotkeyOcr, hk => { _settings.HotkeyOcr = hk; NotifyChanged(); });
            AddHotkeyRow(card2, 4, "识别并复制", HotkeyAction.SilentOcr, _settings.HotkeySilentOcr, hk => { _settings.HotkeySilentOcr = hk; NotifyChanged(); });
            int hintY = heading + 5 * row;
            Caption(card2, "点击键帽，按下新的组合键", 13, false, _pal.TextSecondary, S(22), hintY + S(11), right - S(42), S(20));
            Caption(card2, "Esc 取消    ·    Backspace 清空", 12, false, _pal.TextSecondary, S(22), hintY + S(33), right - S(42), S(21));
            viewport.ResumeLayout(true);
        }

        private Font UiFont(float px, bool bold, string family = "Microsoft YaHei UI")
        {
            return new Font(family, px * _scale, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private Label Caption(Control parent, string text, float px, bool bold, Color color, int x, int y, int w, int h,
            string family = "Microsoft YaHei UI")
        {
            var label = new AppleLabel { Text = text, Font = UiFont(px, bold, family), ForeColor = color,
                BackColor = parent.BackColor, Bounds = new Rectangle(x, y, w, h), TextAlign = ContentAlignment.MiddleLeft };
            parent.Controls.Add(label);
            return label;
        }

        private AppleCardPanel Card(Control parent, string title, int x, int y, int width, int height, int tab)
        {
            var card = new AppleCardPanel { Palette = _pal, DesignScale = _scale, CornerRadius = 19, BackColor = _pal.CardBg,
                Bounds = new Rectangle(x, y, width, height), TabIndex = tab, AccessibleName = title };
            parent.Controls.Add(card);
            Caption(card, title, 18, true, _pal.TextPrimary, S(21), S(13), width - S(42), S(32));
            return card;
        }

        private void AddToggleRow(AppleCardPanel card, int idx, WorkbenchSymbol symbol, string title, string desc,
            bool init, Action<bool> onChange)
        {
            int rowH = S(65), y = S(52) + idx * rowH;
            int px = S(card.Width < S(326) ? 12 : 21), tile = S(35), tx = px + tile + S(13);
            int swW = S(50), swH = S(31), sx = card.Width - px - swW;
            var sw = new AppleToggleSwitch { Palette = _pal, BackColor = _pal.CardBg, TabIndex = idx,
                AccessibleName = title, AccessibleDescription = desc, AccessibleRole = AccessibleRole.CheckButton,
                Bounds = new Rectangle(sx, y + (rowH - swH) / 2, swW, swH), Checked = init };
            sw.CheckedChanged += delegate { onChange(sw.Checked); };
            card.Controls.Add(sw);
            card.Controls.Add(new WorkbenchTile(symbol) { Bounds = new Rectangle(px, y + (rowH - tile) / 2, tile, tile) });
            int titleW = sx - tx - S(6);
            if (symbol == WorkbenchSymbol.Bridge && sx - tx >= S(168))
            {
                int btnW = S(80), btnH = S(24), btnX = sx - S(8) - btnW;
                titleW = btnX - tx - S(6);
                string initWireText = _getWireLabel != null ? (_getWireLabel() ?? "独立传输") : "独立传输";
                _wireButton = new AppleButton
                {
                    Palette = _pal,
                    Variant = AppleButtonVariant.Secondary,
                    DesignScale = _scale,
                    CornerRadius = 8f,
                    Text = initWireText,
                    Font = UiFont(12, false),
                    Bounds = new Rectangle(btnX, y + S(7), btnW, btnH),
                    TabIndex = 10 + idx
                };
                _wireButton.Click += delegate { if (_onManageWire != null) { _onManageWire(); RefreshStatus(); } };
                card.Controls.Add(_wireButton);
            }
            Caption(card, title, 15, true, _pal.TextPrimary, tx, y + S(8), titleW, S(23));
            if (sx - tx < S(195))
            {
                switch (symbol)
                {
                    case WorkbenchSymbol.Capture: desc = "截图、标注和贴图"; break;
                    case WorkbenchSymbol.Table: desc = "粘贴表格为图片"; break;
                    case WorkbenchSymbol.Bridge: desc = "复制 PPT 单页和文件"; break;
                    case WorkbenchSymbol.Remote: desc = "快捷键交给远端"; break;
                    case WorkbenchSymbol.Shield: desc = "释放卡住的组合键"; break;
                    case WorkbenchSymbol.Power: desc = "登录时自动运行"; break;
                }
            }
            Caption(card, desc, 13, false, _pal.TextSecondary, tx, y + S(33), sx - tx - S(6), S(21));
            if (idx < 5) AddDivider(card, tx, y + rowH - 1, card.Width - px - tx);
        }

        private void AddHotkeyRow(AppleCardPanel card, int idx, string title, HotkeyAction act, string initHk, Action<string> onChange)
        {
            int rowH = S(65), y = S(52) + idx * rowH, px = S(card.Width < S(326) ? 12 : 21);
            int pillW = card.Width - px * 2 - S(112), pillH = S(37);
            var label = Caption(card, title, 15, false, _pal.TextPrimary, px, y + S(20), S(110), S(24));
            var state = Caption(card, "", 12, false, _pal.Warning, px, y + S(33), S(110), S(21));
            state.Visible = false;
            state.TextChanged += delegate
            {
                label.Top = y + S(state.Text.Length == 0 ? 20 : 8);
                state.Visible = state.Text.Length > 0;
            };
            _conflictLabels[act] = state;
            var pill = new AppleHotkeyPill { Palette = _pal, BackColor = _pal.CardBg, TabIndex = idx, AccessibleName = title,
                Font = UiFont(14, false, "Segoe UI Semibold"), AccessibleRole = AccessibleRole.PushButton,
                Bounds = new Rectangle(card.Width - px - pillW, y + (rowH - pillH) / 2, pillW, pillH), HotkeyText = initHk };
            pill.RecordingStarted += delegate { if (_hotkeys != null) _hotkeys.SetRecordingPaused(true); };
            pill.RecordingEnded += delegate { if (_hotkeys != null) _hotkeys.SetRecordingPaused(false); };
            pill.HotkeyChanged += delegate(string hk) { onChange(hk); RefreshConflictIndicators(); };
            card.Controls.Add(pill); _pills[act] = pill;
            AddDivider(card, px, y + rowH - 1, card.Width - px * 2);
        }

        private void AddDivider(AppleCardPanel card, int x, int y, int width)
        {
            card.Controls.Add(new Panel { BackColor = AppleTheme.CardRule(_pal), Bounds = new Rectangle(x, y, width, 1) });
        }

        private void NotifyChanged() { _settings.Save(); if (_onSettingsChanged != null) _onSettingsChanged(); RefreshConflictIndicators(); }
        private void OnHotkeyStatesChanged() { if (!IsDisposed && IsHandleCreated) try { BeginInvoke((Action)RefreshConflictIndicators); } catch { } }

        public void RefreshConflictIndicators()
        {
            if (_hotkeys == null) return;
            foreach (var kv in _pills)
            {
                HotkeyState st = _hotkeys.GetState(kv.Key);
                kv.Value.HasConflict = (st == HotkeyState.Conflict);
                Label cl;
                if (_conflictLabels.TryGetValue(kv.Key, out cl))
                {
                    if (st == HotkeyState.Conflict) { cl.ForeColor = _pal.Warning; cl.Text = "已被占用"; }
                    else if (st == HotkeyState.SuspendedForRemote) { cl.ForeColor = _pal.TextTertiary; cl.Text = "远控已放行"; }
                    else cl.Text = "";
                }
            }
        }

        public static Bitmap RenderShowcaseBitmap(bool isDark)
        {
            using (SettingsForm f = new SettingsForm(new AppSettings(), null, null, null, isDark))
                return AppleTheme.CaptureFormBitmap(f, true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_hotkeys != null) { _hotkeys.StatesChanged -= OnHotkeyStatesChanged; _hotkeys.SetRecordingPaused(false); }
                if (_headerIconBmp != null) { _headerIconBmp.Dispose(); _headerIconBmp = null; }
            }
            base.Dispose(disposing);
        }
    }
}
