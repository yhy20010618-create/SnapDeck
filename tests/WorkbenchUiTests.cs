#if SNAPDECK_TESTS
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace TableClipImg
{
    internal static partial class SnapDeckSelfTests
    {
        private static void CheckUi(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        private static IEnumerable<T> UiChildren<T>(Control parent) where T : Control
        {
            foreach (Control child in parent.Controls)
            {
                if (child is T) yield return (T)child;
                foreach (var nested in UiChildren<T>(child)) yield return nested;
            }
        }

        private static void CheckVisibleRows(Control parent)
        {
            foreach (Control a in parent.Controls)
            {
                if (!a.Visible) continue;
                CheckUi(parent.ClientRectangle.Contains(a.Bounds), "Outside " + parent.AccessibleName + " " + a.Text + " " + a.Bounds);
                foreach (Control b in parent.Controls)
                    if (a != b && b.Visible) CheckUi(!a.Bounds.IntersectsWith(b.Bounds), "Overlap " + a.Text + " " + b.Text);
            }
        }

        private static void VerifyOffscreen(Form form, Action verify)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-20000, -20000);
            form.ShowInTaskbar = false;
            form.TopMost = false;
            form.Show();
            try { form.PerformLayout(); Application.DoEvents(); verify(); }
            finally { form.Hide(); }
        }

        private static void VerifyAppearance(string dir)
        {
            // Exercise real radio-button events and persistence only in an isolated directory.
            var data = typeof(AppSettings).GetField("_cachedDataDir", BindingFlags.NonPublic | BindingFlags.Static);
            var old = data.GetValue(null);
            string sandbox = Path.Combine(Path.GetTempPath(), "SnapDeck-theme-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sandbox);
            try
            {
                data.SetValue(null, sandbox);
                CheckUi(AppSettings.DataDir == sandbox, "invalid test directory");
                File.WriteAllText(AppSettings.SettingsPath, "{\"ConfigVersion\":6,\"Appearance\":\"unknown\"}");
                CheckUi(AppSettings.Load().Appearance == AppearanceMode.SystemDefault, "unknown mode fallback");
                File.WriteAllText(AppSettings.SettingsPath, "{\"ConfigVersion\":6,\"HotkeyPin\":\"F9\",\"Extra\":91}");
                var settings = AppSettings.Load();
                CheckUi(settings.Appearance == AppearanceMode.SystemDefault && settings.HotkeyPin == "F9", "legacy preferences");
                int runtimeResets = 0;
                using (var form = new SettingsForm(settings, null, delegate { runtimeResets++; }, null))
                using (var sample = GenerateOcrSideBySideSampleBitmap())
                using (var ocr = new OcrOverlayForm(sample, new OcrRecognitionResult { Success = true, FullText = "Original" }, null, null))
                using (var prompt = new UpdatePromptForm(new UpdateManifest { notes = "测试说明" },
                    new Version(3, 3, 14, 0), new Version(3, 3, 15, 0), null, null, null))
                {
                    VerifyOffscreen(ocr, delegate {
                        VerifyOffscreen(prompt, delegate {
                            VerifyOffscreen(form, delegate
                            {
                                var editor = new List<TextBox>(UiChildren<TextBox>(ocr))[0];
                                editor.Text = "用户修改后的文字";
                                editor.Select(1, 3);
                                var buttons = new List<RadioButton>(UiChildren<RadioButton>(form));
                                CheckUi(buttons.Count == 3 && buttons[0].Checked, "initial system selection");
                                var handle = form.Handle;
                                Action<bool> assertMode = dark =>
                                {
                                    var pal = ApplePalette.Create(dark);
                                    CheckUi(form.Handle == handle && form.BackColor == pal.WindowBg, "workbench recreated or wrong theme");
                                    CheckUi(ocr.BackColor == pal.WindowBg && editor.BackColor == pal.CardBg, "OCR theme");
                                    CheckUi(editor.Text == "用户修改后的文字" && editor.SelectionStart == 1 && editor.SelectionLength == 3, "OCR edit lost");
                                    CheckUi(prompt.BackColor == pal.WindowBg, "update prompt theme");
                                    foreach (var sw in UiChildren<AppleToggleSwitch>(form))
                                        CheckUi(sw.Palette.IsDark == dark && sw.BackColor == pal.CardBg, "stale toggle");
                                    foreach (var cap in UiChildren<AppleHotkeyPill>(form))
                                        CheckUi(cap.Palette.IsDark == dark && cap.BackColor == pal.CardBg, "stale shortcut");
                                };
                                foreach (int index in new[] { 2, 1, 0 })
                                {
                                    buttons[index].PerformClick();
                                    var loaded = AppSettings.Load();
                                    string expected = new[] { "System", "Light", "Dark" }[index];
                                    CheckUi(buttons[index].Checked && loaded.Appearance == expected && loaded.HotkeyPin == "F9", "selection persistence");
                                    CheckUi(File.ReadAllText(AppSettings.SettingsPath).Contains("\"Extra\":91"), "future setting lost");
                                    if (index == 0) { assertMode(AppleTheme.IsSystemDarkMode()); continue; }
                                    bool dark = index == 2;
                                    assertMode(dark);
                                    AppleTheme.RefreshSystemAppearance(!dark);
                                    assertMode(dark);
                                    using (var reopened = new SettingsForm(loaded, null, null, null))
                                        CheckUi(reopened.BackColor == ApplePalette.Create(dark).WindowBg, "new windows wrong theme");
                                    using (var bmp = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
                                    {
                                        var client = form.Controls[0];
                                        client.DrawToBitmap(bmp, client.ClientRectangle);
                                        bmp.Save(Path.Combine(dir, dark ? "21_manual_dark.png" : "22_manual_light.png"), ImageFormat.Png);
                                    }
                                }
                                AppleTheme.RefreshSystemAppearance(true);
                                assertMode(true);
                                AppleTheme.RefreshSystemAppearance(false);
                                assertMode(false);
                                CheckUi(runtimeResets == 0, "appearance reset runtime settings");
                            });
                        });
                    });
                }
            }
            finally
            {
                data.SetValue(null, old);
                AppleTheme.ApplyAppearance(AppearanceMode.SystemDefault);
                Directory.Delete(sandbox, true);
            }
        }

        private static void VerifyWorkbenchUi(string dir)
        {
            // Deliver key events to isolated controls, never to the OS input queue.
            using (var pill = new AppleHotkeyPill { HotkeyText = "F3" })
            using (var toggle = new AppleToggleSwitch())
            {
                int starts = 0, stops = 0, changes = 0, toggles = 0;
                pill.RecordingStarted += delegate { starts++; };
                pill.RecordingEnded += delegate { stops++; };
                pill.HotkeyChanged += delegate { changes++; };
                toggle.CheckedChanged += delegate { toggles++; };
                var flags = BindingFlags.NonPublic | BindingFlags.Instance;
                Action<Control, Keys> keyDown = (item, keys) => item.GetType().GetMethod("OnKeyDown", flags)
                    .Invoke(item, new object[] { new KeyEventArgs(keys) });
                keyDown(pill, Keys.Enter);
                CheckUi(pill.IsRecording, "recording unavailable");
                keyDown(pill, Keys.Escape);
                CheckUi(!pill.IsRecording && pill.HotkeyText == "F3" && changes == 0, "cancel modified binding");
                keyDown(pill, Keys.Space);
                keyDown(pill, Keys.Control | Keys.Shift | Keys.F10);
                CheckUi(pill.HotkeyText == "Ctrl+Shift+F10" && changes == 1, "recording incorrect");
                keyDown(pill, Keys.Enter);
                keyDown(pill, Keys.Back);
                CheckUi(pill.HotkeyText == "" && changes == 2 && starts == 3 && stops == 3, "clear did not finish");
                keyDown(toggle, Keys.Space);
                CheckUi(toggle.Checked && toggles == 1, "toggle event count");
            }
            VerifyAppearance(dir);
            // Synthetic settings only. Never register a system shortcut or change startup/configuration.
            var cases = new[] {
                new { scale = 1f, area = new Size(1366, 728), single = false },
                new { scale = 1.25f, area = new Size(1366, 728), single = false },
                new { scale = 1.5f, area = new Size(1920, 1020), single = false },
                new { scale = 1.75f, area = new Size(1024, 720), single = true },
                new { scale = 2f, area = new Size(1920, 1040), single = false },
                new { scale = 2f, area = new Size(800, 1050), single = true }
            };
            foreach (var c in cases)
            {
                var settings = new AppSettings { Enabled = false, ModifierKeyGuard = false, HotkeyOcr = "Ctrl+Alt+Shift+F10" };
                using (var f = new SettingsForm(settings, null, null, null, c.single, c.scale, c.area))
                {
                    string key = "UI " + c.area + " " + c.scale;
                    var viewport = (Panel)f.Controls[0];
                    var canvas = viewport.Controls[0];
                    var cards = new List<AppleCardPanel>(UiChildren<AppleCardPanel>(f));
                    var switches = new List<AppleToggleSwitch>(UiChildren<AppleToggleSwitch>(f));
                    var pills = new List<AppleHotkeyPill>(UiChildren<AppleHotkeyPill>(f));
                    CheckUi(cards.Count == 2 && switches.Count == 6 && pills.Count == 5, key + " missing controls");
                    CheckUi((cards[1].Top > cards[0].Top) == c.single, key + " column layout");
                    foreach (Label label in UiChildren<Label>(cards[1]))
                    {
                        if (label.Text.Length == 0) { label.Text = "已被占用"; break; }
                    }
                    pills[0].HasConflict = true;
                    pills[1].HotkeyText = "";
                    VerifyOffscreen(f, delegate
                    {
                        CheckUi(f.Width <= c.area.Width && f.Height <= c.area.Height, key + " window outside screen");
                        CheckUi(!viewport.HorizontalScroll.Visible, key + " horizontal overflow");
                        CheckVisibleRows(canvas);
                        foreach (var picker in UiChildren<AppearancePicker>(canvas)) CheckVisibleRows(picker);
                        foreach (var card in cards) CheckVisibleRows(card);
                        if (canvas.Height > viewport.ClientSize.Height)
                        {
                            CheckUi(viewport.VerticalScroll.Visible, key + " missing scroll");
                            viewport.ScrollControlIntoView(pills[4]);
                            var last = viewport.RectangleToClient(pills[4].RectangleToScreen(pills[4].ClientRectangle));
                            CheckUi(viewport.ClientRectangle.Contains(last), key + " shortcut unreachable " + last);
                            viewport.AutoScrollPosition = Point.Empty;
                        }
                    });
                    using (var image = AppleTheme.CaptureFormBitmap(f, true))
                    {
                        if (c.scale == 1.5f) image.Save(Path.Combine(dir, "17_workbench_states.png"), ImageFormat.Png);
                        if (c.single && c.scale == 2f) image.Save(Path.Combine(dir, "18_workbench_narrow.png"), ImageFormat.Png);
                    }
                }
            }
            using (var image = UpdatePromptForm.RenderShowcaseBitmap(true))
                image.Save(Path.Combine(dir, "19_update_dark.png"), ImageFormat.Png);

            using (var sample = GenerateOcrSideBySideSampleBitmap())
            using (var ocr = new OcrOverlayForm(sample, new OcrRecognitionResult { Success = true, FullText = "SnapDeck", Lines = { new OcrLineBox { FormattedText = "SnapDeck" } } }, null, null, false))
            {
                typeof(OcrOverlayForm).GetMethod("ToggleImagePane", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(ocr, null);
                VerifyOffscreen(ocr, delegate
                {
                    CheckUi(!ocr.IsImagePaneVisible, "OCR text-only layout");
                    foreach (var btn in UiChildren<AppleButton>(ocr)) if (btn.Visible) CheckVisibleRows(btn.Parent);
                });
                using (var image = AppleTheme.CaptureFormBitmap(ocr, true))
                    image.Save(Path.Combine(dir, "20_ocr_text_only.png"), ImageFormat.Png);
            }
        }
    }
}
#endif
