using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TableClipImg
{
    // Real radio buttons keep standard Tab, arrow-key and screen-reader behavior.
    internal sealed class AppearancePicker : Panel
    {
        private readonly float _dpi;
        private readonly Choice[] _choices;
        private ApplePalette _palette;
        private bool _syncing;
        internal event Action<string> ModeChanged;

        internal AppearancePicker(ApplePalette palette, string selected, float dpi, Rectangle bounds)
        {
            _dpi = dpi;
            _palette = palette;
            DoubleBuffered = true;
            Bounds = bounds;
            AccessibleName = "外观";
            AccessibleRole = AccessibleRole.Grouping;
            _choices = new[] {
                new Choice(this, AppearanceMode.SystemDefault, "跟随系统"),
                new Choice(this, AppearanceMode.Light, "浅色"),
                new Choice(this, AppearanceMode.Dark, "深色")
            };
            int pad = S(3), width = Width - 2 * pad;
            int[] x = { pad, pad + width * 40 / 100, pad + width * 70 / 100, Width - pad };
            for (int i = 0; i < _choices.Length; i++)
            {
                var choice = _choices[i];
                choice.TabIndex = i;
                choice.Bounds = new Rectangle(x[i], pad, x[i + 1] - x[i], Height - pad * 2);
                choice.CheckedChanged += delegate
                {
                    if (!choice.Checked || _syncing) return;
                    var changed = ModeChanged;
                    if (changed != null) changed(choice.Mode);
                };
                Controls.Add(choice);
            }
            Sync(palette, selected);
        }

        internal void Sync(ApplePalette palette, string selected)
        {
            _palette = palette;
            _syncing = true;
            try
            {
                foreach (Choice choice in _choices)
                {
                    choice.BackColor = Track;
                    choice.Checked = choice.Mode == selected;
                }
            }
            finally { _syncing = false; }
            Invalidate(true);
        }

        private Color Track { get { return _palette.IsDark ? Color.FromArgb(43, 46, 54) : Color.FromArgb(227, 231, 238); } }
        private int S(int value) { return AppleTheme.S(value, _dpi); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = AppleTheme.BuildRoundedRect(new RectangleF(0, 0, Width - .5f, Height - .5f), 12 * _dpi))
            using (var fill = new SolidBrush(Track)) e.Graphics.FillPath(fill, p);
        }

        private sealed class Choice : RadioButton
        {
            private readonly AppearancePicker _owner;
            private bool _hover;
            internal readonly string Mode;

            internal Choice(AppearancePicker owner, string mode, string label)
            {
                _owner = owner;
                Mode = mode;
                Text = AccessibleName = label;
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            }

            protected override void OnMouseEnter(EventArgs e) { _hover = true; base.OnMouseEnter(e); Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; base.OnMouseLeave(e); Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var pal = _owner._palette;
                var g = e.Graphics;
                float d = _owner._dpi;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(_owner.Parent.BackColor);
                using (var track = AppleTheme.BuildRoundedRect(new RectangleF(-Left, -Top, _owner.Width - .5f, _owner.Height - .5f), 12 * d))
                using (var fill = new SolidBrush(_owner.Track)) g.FillPath(fill, track);
                bool focus = Focused && ShowFocusCues;
                Color chip = pal.IsDark ? Color.FromArgb(77, 83, 96) : Color.White;
                if (Checked || _hover || focus)
                {
                    using (var p = AppleTheme.BuildRoundedRect(new RectangleF(1, 1, Width - 2, Height - 2), 9 * d))
                    using (var fill = new SolidBrush(Checked ? chip : Color.FromArgb(28, pal.TextPrimary)))
                    using (var stroke = new Pen(focus ? pal.Accent : Color.FromArgb(16, pal.TextPrimary), focus ? 1.6f * d : 1))
                    {
                        g.FillPath(fill, p);
                        g.DrawPath(stroke, p);
                    }
                }
                bool symbol = _owner.Width >= _owner.S(266);
                float size = 13 * d;
                float icon = symbol ? 21 * d : 0;
                float left = (Width - Text.Length * size - icon) / 2f;
                Color ink = Checked ? pal.TextPrimary : (pal.IsDark ? Color.FromArgb(195, 201, 213) : Color.FromArgb(72, 81, 98));
                if (symbol)
                {
                    var state = g.Save();
                    g.TranslateTransform(left, Height * .5f - 8 * d);
                    g.ScaleTransform(d, d);
                    DrawSymbol(g, Checked ? (pal.IsDark ? Color.FromArgb(148, 210, 255) : pal.Accent) : ink);
                    g.Restore(state);
                }
                using (var font = new Font("Microsoft YaHei UI", size, Checked ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
                    AppleTheme.DrawCaption(g, Text, font, new RectangleF(icon, 0, Width - icon, Height), ink);
            }

            private void DrawSymbol(Graphics g, Color ink)
            {
                using (var pen = new Pen(ink, 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                using (var fill = new SolidBrush(ink))
                {
                    if (Mode == AppearanceMode.SystemDefault)
                    {
                        g.DrawEllipse(pen, 2, 2, 12, 12);
                        g.FillPie(fill, 2, 2, 12, 12, -90, 180);
                    }
                    else if (Mode == AppearanceMode.Light)
                    {
                        g.DrawEllipse(pen, 4.5f, 4.5f, 7, 7);
                        for (int i = 0; i < 8; i++)
                        {
                            double theta = Math.PI * i / 4;
                            float x = (float)Math.Cos(theta), y = (float)Math.Sin(theta);
                            g.DrawLine(pen, 8 + x * 5.9f, 8 + y * 5.9f, 8 + x * 7, 8 + y * 7);
                        }
                    }
                    else
                    {
                        using (var moon = new GraphicsPath())
                        {
                            moon.AddBezier(7, 1.8f, -1, 4, 1, 15, 9, 14);
                            moon.AddBezier(9, 14, 11.5f, 13.8f, 13.5f, 12, 14, 10);
                            moon.AddBezier(14, 10, 9, 11.4f, 5, 7, 7, 1.8f);
                            g.DrawPath(pen, moon);
                        }
                    }
                }
            }
        }
    }
}
