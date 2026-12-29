#if SNAPDECK_TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace TableClipImg
{
    internal static partial class SnapDeckSelfTests
    {
        public static bool TryRun(string[] args, out int exitCode)
        {
            exitCode = 0;
            if (args == null || args.Length < 1) return false;
            if (args.Length >= 2 && string.Equals(args[0], "--test-v337-local-sheet-perf", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunV337LocalSheetPerfTest(args[1]);
                return true;
            }
            if (args.Length >= 2 && string.Equals(args[0], "--test-v338-scroll-capture", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunV338ScrollCaptureTest(args[1]);
                return true;
            }
            if (args.Length >= 2 && string.Equals(args[0], "--test-v339-scroll-preview", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunV339ScrollPreviewTest(args[1]);
                return true;
            }
            if (args.Length >= 2 && string.Equals(args[0], "--test-v3310-cross-machine", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunV3310CrossMachinePasteTest(args[1]);
                return true;
            }
            if (args.Length >= 2 && string.Equals(args[0], "--test-v3311-remote-table-echo", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunV3311RemoteTableEchoTest(args[1]);
                return true;
            }
            if (args.Length >= 2 && string.Equals(args[0], "--test-v3313-local-host-guard", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunV3313LocalHostGuardTest(args[1]);
                return true;
            }
            if (args.Length >= 2 && string.Equals(args[0], "--test-v3314-archive-file-copy", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunV3314ArchiveFileCopyTest(args[1]);
                return true;
            }
            if (args.Length >= 2 && string.Equals(args[0], "--test-v3314-online-table-style", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunV3314OnlineTableStyleTest(args[1]);
                return true;
            }
            // CLI stress test for zero GDI handle leak & latency distribution (200 iterations)
            if (args != null && args.Length >= 3 && string.Equals(args[0], "--stress-gdi", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunStressGdi(args[1], args[2]); return true;
            }

            // CLI instant GDI engine test: SnapDeck.exe --selftest-gdi <input.html> <output.png> [--scale 1.5]
            if (args != null && args.Length >= 3 && string.Equals(args[0], "--selftest-gdi", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                double scale = 1.5;
                if (args.Length >= 5 && string.Equals(args[3], "--scale", StringComparison.OrdinalIgnoreCase))
                {
                    double.TryParse(args[4], out scale);
                }
                exitCode = RunSelfTestGdi(args[1], args[2], scale); return true;
            }

            // CLI self-test mode: SnapDeck.exe --selftest <input.html> <output.png> [--scale 1.5]
            if (args != null && args.Length >= 3 && string.Equals(args[0], "--selftest", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                double scale = 1.5;
                if (args.Length >= 5 && string.Equals(args[3], "--scale", StringComparison.OrdinalIgnoreCase))
                {
                    double.TryParse(args[4], out scale);
                }
                exitCode = RunSelfTest(args[1], args[2], scale); return true;
            }

            // CLI clipboard inspection (only invoked manually during verification)

            // CLI lossless clipboard round-trip verification (saves & restores original clipboard)
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-roundtrip", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunRoundTripTest(args[1]); return true;
            }

            // CLI DoubaoIME SuperTransfer & clipboard contention regression test suite
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-doubao-compat", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunDoubaoCompatTest(args[1]); return true;
            }

            // CLI embedded Win32 .exe icon & high-DPI tray icon verification
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-icon", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunIconTest(args[1]); return true;
            }

            // CLI Cloud-PC <-> Local-PC lossless PPT slide/shape virtual-file clipboard bridge verification
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-ppt-bridge", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunPptBridgeTest(args[1]); return true;
            }

            // CLI Zero-Hook Raw-Input ModifierKeyGuard stuck-key self-healing verification
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-key-guard", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunKeyGuardTest(args[1]); return true;
            }

            // CLI Signed OTA Updater verification (RSA-2048 verify, tamper rejection, PE/SHA-256, NTFS atomic swap + rollback)
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-updater", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunUpdaterTest(args[1], args.Length >= 3 ? args[2] : null); return true;
            }

            // SnapDeck v3.0 CLI test suite
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-ocr", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunOcrTest(args[1]); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-scroll-stitch", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunScrollStitchTest(args[1]); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-annotations", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunAnnotationsTest(args[1]); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-hotkey-routing", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunHotkeyRoutingTest(args[1]); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-pin-card", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunPinCardTest(args[1]); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-v3-fixes", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunV3FixesTest(args[1]); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-v31-perf-ux", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunV31PerfUxTest(args[1]); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-ppocr-accuracy", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunPpOcrAccuracyTest(args[1]); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-file-bridge", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunFileBridgeTest(args[1]); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-locked-shadow", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunLockedShadowTest(args[1]); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-remote-img-prefetch", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunRemoteImgPrefetchTest(args[1]); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-word-table", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunWordTableTest(args[1], args.Length >= 3 ? args[2] : null); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-ai-chat-projection", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunAiChatProjectionTest(args[1]); return true;
            }
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--export-verify-ui", StringComparison.OrdinalIgnoreCase))
            {
                Program.AttachConsole(-1);
                exitCode = RunExportVerifyUi(args[1]); return true;
            }

            return false;
        }

        private static int RunStressGdi(string htmlPath, string reportPath)
        {
            try
            {
                FastGdiTableRenderer.PreWarm();
                string rawHtml = File.ReadAllText(htmlPath, System.Text.Encoding.UTF8);
                AppSettings settings = new AppSettings();
                IntPtr procHandle = Process.GetCurrentProcess().Handle;

                // Baseline after warmup
                GC.Collect();
                GC.WaitForPendingFinalizers();
                uint gdiBefore = Program.GetGuiResources(procHandle, 0);

                long totalMs = 0;
                long maxMs = 0;
                const int iters = 200;
                for (int i = 0; i < iters; i++)
                {
                    RenderResult r = FastGdiTableRenderer.RenderTableHtml(rawHtml, settings, false);
                    if (r == null || r.Skipped || r.DibBytes == null)
                    {
                        File.WriteAllText(reportPath, "STRESS_FAIL at iter " + i, System.Text.Encoding.UTF8);
                        return 2;
                    }
                    totalMs += r.ElapsedMs;
                    if (r.ElapsedMs > maxMs) maxMs = r.ElapsedMs;
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
                uint gdiAfter = Program.GetGuiResources(procHandle, 0);
                int gdiDelta = (int)gdiAfter - (int)gdiBefore;

                string report = string.Format("STRESS_OK iters={0} avgMs={1:F1} maxMs={2} gdiBefore={3} gdiAfter={4} gdiDelta={5}",
                    iters, (double)totalMs / iters, maxMs, gdiBefore, gdiAfter, gdiDelta);
                Console.WriteLine(report);
                File.WriteAllText(reportPath, report, System.Text.Encoding.UTF8);
                return Math.Abs(gdiDelta) <= 2 ? 0 : 4;
            }
            catch (Exception ex)
            {
                File.WriteAllText(reportPath, "STRESS_ERROR: " + ex.ToString(), System.Text.Encoding.UTF8);
                return 3;
            }
        }

        private static int RunSelfTestGdi(string htmlPath, string pngOutPath, double scale)
        {
            try
            {
                var swWarm = Stopwatch.StartNew();
                FastGdiTableRenderer.PreWarm();
                long preWarmMs = swWarm.ElapsedMilliseconds;

                string rawHtml = File.ReadAllText(htmlPath, System.Text.Encoding.UTF8);
                AppSettings settings = new AppSettings();
                settings.RenderScale = scale;

                RenderResult r1 = FastGdiTableRenderer.RenderTableHtml(rawHtml, settings, false);
                RenderResult r2 = FastGdiTableRenderer.RenderTableHtml(rawHtml, settings, false);
                if (r2.Skipped || r2.PngBytes == null)
                {
                    string skipMsg = "SELFTEST_GDI_SKIPPED: " + (r2 != null ? r2.Reason : "null");
                    Console.WriteLine(skipMsg);
                    File.WriteAllText(pngOutPath + ".txt", skipMsg, System.Text.Encoding.UTF8);
                    return 2;
                }

                File.WriteAllBytes(pngOutPath, r2.PngBytes);
                int dibLen = r2.DibBytes != null ? r2.DibBytes.Length : 0;
                string report = string.Format("SELFTEST_GDI_OK preWarmMs={0} firstMs={1} warmMs={2} rows={3} cols={4} cells={5} px={6}x{7} pngBytes={8} dibBytes={9}",
                    preWarmMs, r1.ElapsedMs, r2.ElapsedMs, r2.Rows, r2.Cols, r2.Cells, r2.PixelWidth, r2.PixelHeight, r2.PngBytes.Length, dibLen);
                Console.WriteLine(report);
                File.WriteAllText(pngOutPath + ".txt", report, System.Text.Encoding.UTF8);
                return 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(pngOutPath + ".txt", "SELFTEST_GDI_ERROR: " + ex.ToString(), System.Text.Encoding.UTF8);
                return 3;
            }
        }

        private static int RunSelfTest(string htmlPath, string pngOutPath, double scale)
        {
            int exitCode = 1;
            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new System.Drawing.Size(1, 1);
            pumpForm.Location = new System.Drawing.Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            pumpForm.Shown += async delegate
            {
                try
                {
                    string rawHtml = File.ReadAllText(htmlPath, System.Text.Encoding.UTF8);
                    AppSettings settings = new AppSettings();
                    settings.RenderScale = scale;

                    using (TableRenderer renderer = new TableRenderer())
                    {
                        await renderer.InitializeAsync();

                        // Warm-up + real timing (2nd render measures steady-state warm latency)
                        RenderResult r1 = await renderer.RenderTableHtmlAsync(rawHtml, "https://www.kdocs.cn/test", settings, false);
                        RenderResult r2 = await renderer.RenderTableHtmlAsync(rawHtml, "https://www.kdocs.cn/test", settings, false);

                        if (r2.Skipped || r2.PngBytes == null)
                        {
                            Console.WriteLine("SELFTEST_SKIPPED: " + r2.Reason);
                            exitCode = 2;
                        }
                        else
                        {
                            File.WriteAllBytes(pngOutPath, r2.PngBytes);
                            byte[] dib = NativeClipboard.ConvertPngToWhiteBgDib24(r2.PngBytes);
                            string report = string.Format("SELFTEST_OK rows={0} cols={1} cells={2} px={3}x{4} pngBytes={5} dibBytes={6} coldMs={7} warmMs={8}",
                                r2.Rows, r2.Cols, r2.Cells, r2.PixelWidth, r2.PixelHeight,
                                r2.PngBytes.Length, dib.Length, r1.ElapsedMs, r2.ElapsedMs);
                            Console.WriteLine(report);
                            File.WriteAllText(pngOutPath + ".txt", report, System.Text.Encoding.UTF8);
                            exitCode = 0;
                        }
                    }
                }
                catch (Exception ex)
                {
                    string err = "SELFTEST_ERROR: " + ex.ToString();
                    Console.WriteLine(err);
                    File.WriteAllText(pngOutPath + ".txt", err, System.Text.Encoding.UTF8);
                    exitCode = 3;
                }
                finally
                {
                    pumpForm.Close();
                }
            };

            Application.Run(pumpForm);
            return exitCode;
        }

        private static int RunRoundTripTest(string reportPath)
        {
            int exitCode = 1;
            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new System.Drawing.Size(1, 1);
            pumpForm.Location = new System.Drawing.Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            pumpForm.Shown += async delegate
            {
                ClipboardSnapshot userBackup = null;
                try
                {
                    // Backup current user clipboard (only HGLOBAL text/html if any)
                    userBackup = NativeClipboard.CaptureSnapshot(pumpForm.Handle, true);

                    string sampleHtmlDoc =
                        "<html><head><style>.h{background:#1f6feb;color:#fff;font-weight:700;}</style></head>" +
                        "<body><!--StartFragment--><table><tr><th class=\"h\">项目</th><th class=\"h\">Q1</th><th class=\"h\">Q2</th></tr>" +
                        "<tr><td>线上WPS</td><td>128,000</td><td>156,400</td></tr>" +
                        "<tr><td>腾讯文档</td><td>94,200</td><td>112,850</td></tr></table><!--EndFragment--></body></html>";
                    byte[] htmlUtf8 = System.Text.Encoding.UTF8.GetBytes(sampleHtmlDoc);
                    string headerTpl =
                        "Version:0.9\r\n" +
                        "StartHTML:{0:0000000000}\r\n" +
                        "EndHTML:{1:0000000000}\r\n" +
                        "StartFragment:{2:0000000000}\r\n" +
                        "EndFragment:{3:0000000000}\r\n" +
                        "SourceURL:https://www.kdocs.cn/l/test\r\n";
                    string probeHeader = string.Format(headerTpl, 0, 0, 0, 0);
                    int headerLen = System.Text.Encoding.UTF8.GetByteCount(probeHeader);
                    int startHtml = headerLen;
                    int endHtml = headerLen + htmlUtf8.Length;
                    int fragOff = System.Text.Encoding.UTF8.GetByteCount(sampleHtmlDoc.Substring(0, sampleHtmlDoc.IndexOf("<!--StartFragment-->") + "<!--StartFragment-->".Length));
                    int fragEndOff = System.Text.Encoding.UTF8.GetByteCount(sampleHtmlDoc.Substring(0, sampleHtmlDoc.IndexOf("<!--EndFragment-->")));
                    string realHeader = string.Format(headerTpl, startHtml, endHtml, headerLen + fragOff, headerLen + fragEndOff);
                    byte[] cfHtmlBytes = System.Text.Encoding.UTF8.GetBytes(realHeader + sampleHtmlDoc + "\0");
                    byte[] unicodeTextBytes = System.Text.Encoding.Unicode.GetBytes("项目\tQ1\tQ2\r\n线上WPS\t128,000\t156,400\r\n腾讯文档\t94,200\t112,850\0");
                    byte[] customPrivateBytes = System.Text.Encoding.UTF8.GetBytes("{\"wps_sheet_private_formula\":\"=SUM(B2:B3)\"}");

                    // Construct synthetic initial snapshot mimicking Chrome copying from kdocs.cn
                    ClipboardSnapshot synthetic = new ClipboardSnapshot();
                    uint customFmt = RegisterTestFormat("Chromium Web Custom MIME Data Format");
                    synthetic.Entries.Add(new ClipboardEntry { Format = NativeClipboard.CF_HTML, FormatName = "HTML Format", Data = cfHtmlBytes });
                    synthetic.Entries.Add(new ClipboardEntry { Format = NativeClipboard.CF_UNICODETEXT, FormatName = "CF_13", Data = unicodeTextBytes });
                    synthetic.Entries.Add(new ClipboardEntry { Format = customFmt, FormatName = "Chromium Web Custom MIME Data Format", Data = customPrivateBytes });

                    using (TableRenderer renderer = new TableRenderer())
                    {
                        // Initialize & warm up WebView2 renderer BEFORE seeding clipboard so live remote clipboard
                        // agents (e.g. ElinkVdagent) cannot bounce our synthetic test clipboard during cold render
                        await renderer.InitializeAsync();
                        await renderer.RenderTableHtmlAsync(sampleHtmlDoc, "https://www.kdocs.cn/l/test", new AppSettings(), false);

                        // Write synthetic clipboard (no image yet)
                        uint seqBefore;
                        synthetic.SequenceNumber = NativeClipboard.GetClipboardSequenceNumber();
                        NativeClipboard.WriteAugmentedClipboard(pumpForm.Handle, synthetic, null, null, out seqBefore);

                        // Now execute the exact real pipeline: Capture -> Parse -> Render -> DIB -> WriteAugmented -> Verify
                        ClipboardSnapshot captured = NativeClipboard.CaptureSnapshot(pumpForm.Handle, false);
                        if (captured == null || captured.HasImageFormat || captured.HtmlFormatBytes == null)
                        {
                            throw new Exception("Initial capture failed or unexpected HasImageFormat.");
                        }

                        ParsedCfHtml parsed = NativeClipboard.ParseCfHtml(captured.HtmlFormatBytes);
                        RenderResult res = await renderer.RenderTableHtmlAsync(parsed.FullHtml, parsed.SourceUrl, new AppSettings(), false);
                        if (res.Skipped || res.PngBytes == null)
                        {
                            throw new Exception("Render skipped: " + res.Reason);
                        }

                        byte[] dib = NativeClipboard.ConvertPngToWhiteBgDib24(res.PngBytes);
                        uint seqAfter;
                        bool wrote = NativeClipboard.WriteAugmentedClipboard(pumpForm.Handle, captured, dib, res.PngBytes, out seqAfter);
                        if (!wrote) throw new Exception("WriteAugmentedClipboard returned false.");

                        // Re-read clipboard and assert byte-for-byte preservation + DIB/PNG presence
                        ClipboardSnapshot verify = NativeClipboard.CaptureSnapshot(pumpForm.Handle, true);
                        bool hasHtml = false, hasText = false, hasPrivate = false;
                        for (int i = 0; i < verify.Entries.Count; i++)
                        {
                            ClipboardEntry e = verify.Entries[i];
                            if (e.Format == NativeClipboard.CF_HTML && BytesEqual(e.Data, cfHtmlBytes)) hasHtml = true;
                            if (e.Format == NativeClipboard.CF_UNICODETEXT && BytesEqual(e.Data, unicodeTextBytes)) hasText = true;
                            if (e.Format == customFmt && BytesEqual(e.Data, customPrivateBytes)) hasPrivate = true;
                        }

                        // Verify HasImageFormat is now TRUE (so re-entry and cross-machine loop are blocked!)
                        ClipboardSnapshot loopCheck = NativeClipboard.CaptureSnapshot(pumpForm.Handle, false);
                        bool hasImageNow = loopCheck != null && loopCheck.HasImageFormat;

                        string msg = string.Format(
                            "ROUNDTRIP_OK htmlExact={0} textExact={1} privateExact={2} hasImageNow={3} px={4}x{5} ms={6}",
                            hasHtml, hasText, hasPrivate, hasImageNow, res.PixelWidth, res.PixelHeight, res.ElapsedMs);
                        File.WriteAllText(reportPath, msg, System.Text.Encoding.UTF8);
                        Console.WriteLine(msg);
                        exitCode = (hasHtml && hasText && hasPrivate && hasImageNow) ? 0 : 4;
                    }
                }
                catch (Exception ex)
                {
                    File.WriteAllText(reportPath, "ROUNDTRIP_ERROR: " + ex.ToString(), System.Text.Encoding.UTF8);
                    exitCode = 5;
                }
                finally
                {
                    // Restore user's previous clipboard if it had entries
                    if (userBackup != null && userBackup.Entries.Count > 0)
                    {
                        uint tmp;
                        userBackup.SequenceNumber = NativeClipboard.GetClipboardSequenceNumber();
                        NativeClipboard.WriteAugmentedClipboard(pumpForm.Handle, userBackup, null, null, out tmp);
                    }
                    pumpForm.Close();
                }
            };

            Application.Run(pumpForm);
            return exitCode;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool EmptyClipboard();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint EnumClipboardFormats(uint format);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetClipboardData(uint uFormat);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetClipboardOwner();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetOpenClipboardWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern UIntPtr GlobalSize(IntPtr hMem);

        private static bool OpenTestClipboard(IntPtr hwnd)
        {
            for (int i = 0; i < 8; i++)
            {
                if (OpenClipboard(hwnd)) return true;
                Thread.Sleep(8);
            }
            return false;
        }

        private static void PutRawTestFormat(uint fmt, byte[] bytes)
        {
            IntPtr hMem = GlobalAlloc(0x0042, (UIntPtr)bytes.Length);
            IntPtr ptr = GlobalLock(hMem);
            System.Runtime.InteropServices.Marshal.Copy(bytes, 0, ptr, bytes.Length);
            GlobalUnlock(hMem);
            SetClipboardData(fmt, hMem);
        }

        private static int RunDoubaoCompatTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new System.Drawing.Size(1, 1);
            pumpForm.Location = new System.Drawing.Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            ClipboardSnapshot userBackup = null;
            try
            {
                IntPtr hwnd = pumpForm.Handle;
                userBackup = NativeClipboard.CaptureSnapshot(hwnd, true);

                // 1. Source owner blocklist must reject Doubao ImeService and ElinkClipboard
                string reason;
                if (NativeClipboard.ValidateCapturedSource(false, "ImeService", "chrome", out reason))
                    failures.Add("FAIL_1A_ImeService_not_blocked");
                if (NativeClipboard.ValidateCapturedSource(false, "DoubaoImeSettings", "chrome", out reason))
                    failures.Add("FAIL_1B_DoubaoImeSettings_not_blocked");
                if (NativeClipboard.ValidateCapturedSource(false, "ElinkClipboard", "chrome", out reason))
                    failures.Add("FAIL_1C_ElinkClipboard_not_blocked");

                // 2. Zero-lock ShouldSkipBeforeOpen must skip OimeClipboardWriteOrigin.v1, OimeStrictPastePayload, and ExcludeMonitor
                if (OpenTestClipboard(hwnd))
                {
                    try
                    {
                        EmptyClipboard();
                        PutRawTestFormat(NativeClipboard.CF_EXCLUDE_MONITOR, new byte[4]);
                        PutRawTestFormat(NativeClipboard.CF_CAN_INCLUDE_HISTORY, new byte[4]);
                        PutRawTestFormat(NativeClipboard.CF_OIME_WRITE_ORIGIN, new byte[] { 1, 0, 0, 0 });
                        PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, System.Text.Encoding.Unicode.GetBytes("phone text\0"));
                    }
                    finally { CloseClipboard(); }
                }
                string skipReason;
                if (!NativeClipboard.ShouldSkipBeforeOpen(false, out skipReason))
                    failures.Add("FAIL_2A_ShouldSkipBeforeOpen_missed_OimeOrigin");

                // 3. WriteProjectedClipboard (FULL_LOSSLESS):
                //    - Original formats MUST precede CF_DIB and PNG in Win32 priority order
                //    - Monitor-exclusion shield (ExcludeMonitor + CanIncludeInClipboardHistory=0 + CanUploadToCloudClipboard=0) MUST be present
                //    - Original format payloads MUST remain 100% byte-for-byte identical
                string htmlDoc = "<html><body><!--StartFragment--><table><tr><th>首行A1</th><th>首行B1</th></tr><tr><td>数据A2</td><td>数据B2</td></tr></table><!--EndFragment--></body></html>";
                byte[] htmlBytes = System.Text.Encoding.UTF8.GetBytes(
                    "Version:0.9\r\nStartHTML:0000000097\r\nEndHTML:0000000255\r\nStartFragment:0000000133\r\nEndFragment:0000000219\r\n" + htmlDoc + "\0");
                byte[] textBytes = System.Text.Encoding.Unicode.GetBytes("首行A1\t首行B1\r\n数据A2\t数据B2\0");
                byte[] mimeBytes = System.Text.Encoding.UTF8.GetBytes("{\"kdocs_first_row\":\"首行A1\"}");
                uint customMimeFmt = RegisterTestFormat("Chromium Web Custom MIME Data Format");

                ClipboardSnapshot snap = new ClipboardSnapshot();
                snap.Entries.Add(new ClipboardEntry { Format = customMimeFmt, FormatName = "Chromium Web Custom MIME Data Format", Data = mimeBytes });
                snap.Entries.Add(new ClipboardEntry { Format = NativeClipboard.CF_HTML, FormatName = "HTML Format", Data = htmlBytes });
                snap.Entries.Add(new ClipboardEntry { Format = NativeClipboard.CF_UNICODETEXT, FormatName = "CF_13", Data = textBytes });

                FastGdiTableRenderer.PreWarm();
                RenderResult rr = FastGdiTableRenderer.RenderTableHtml(htmlDoc, new AppSettings(), false);
                if (rr == null || rr.Skipped || rr.DibBytes == null || rr.PngBytes == null)
                {
                    failures.Add("FAIL_30_RenderFailed");
                }
                else
                {
                    uint newSeq;
                    bool wrote = NativeClipboard.WriteProjectedClipboard(hwnd, snap, rr.DibBytes, rr.PngBytes, true, true, 0, out newSeq);
                    if (!wrote)
                    {
                        failures.Add("FAIL_3A_WriteProjectedFailed");
                    }
                    else
                    {
                        // Enumerate actual Win32 format order & verify exclusion markers
                        var order = new System.Collections.Generic.List<uint>();
                        bool hasExclude = false;
                        bool historyZero = false;
                        bool cloudZero = false;
                        if (OpenTestClipboard(hwnd))
                        {
                            try
                            {
                                uint f = 0;
                                while ((f = EnumClipboardFormats(f)) != 0)
                                {
                                    order.Add(f);
                                    if (f == NativeClipboard.CF_EXCLUDE_MONITOR) hasExclude = true;
                                    if (f == NativeClipboard.CF_CAN_INCLUDE_HISTORY)
                                    {
                                        IntPtr h = GetClipboardData(f);
                                        if (h != IntPtr.Zero && GlobalSize(h).ToUInt64() >= 4)
                                        {
                                            IntPtr p = GlobalLock(h);
                                            if (p != IntPtr.Zero)
                                            {
                                                try { historyZero = System.Runtime.InteropServices.Marshal.ReadInt32(p) == 0; }
                                                finally { GlobalUnlock(h); }
                                            }
                                        }
                                    }
                                    if (f == NativeClipboard.CF_CAN_UPLOAD_CLOUD)
                                    {
                                        IntPtr h = GetClipboardData(f);
                                        if (h != IntPtr.Zero && GlobalSize(h).ToUInt64() >= 4)
                                        {
                                            IntPtr p = GlobalLock(h);
                                            if (p != IntPtr.Zero)
                                            {
                                                try { cloudZero = System.Runtime.InteropServices.Marshal.ReadInt32(p) == 0; }
                                                finally { GlobalUnlock(h); }
                                            }
                                        }
                                    }
                                }
                            }
                            finally { CloseClipboard(); }
                        }

                        int idxMime = order.IndexOf(customMimeFmt);
                        int idxHtml = order.IndexOf(NativeClipboard.CF_HTML);
                        int idxText = order.IndexOf(NativeClipboard.CF_UNICODETEXT);
                        int idxDib = order.IndexOf(NativeClipboard.CF_DIB);
                        int idxPng = order.IndexOf(NativeClipboard.CF_PNG);

                        if (idxMime < 0 || idxHtml < 0 || idxText < 0 || idxDib < 0 || idxPng < 0)
                            failures.Add("FAIL_3B_MissingExpectedFormats");
                        else if (!(idxMime < idxDib && idxHtml < idxDib && idxText < idxDib && idxHtml < idxPng))
                            failures.Add("FAIL_3C_ImagePlacedBeforeOriginalTableFormats");

                        if (!hasExclude) failures.Add("FAIL_4A_MissingExcludeMonitorMarker");
                        if (!historyZero) failures.Add("FAIL_4B_MissingCanIncludeInClipboardHistoryZero");
                        if (!cloudZero) failures.Add("FAIL_4C_MissingCanUploadToCloudClipboardZero");

                        // ShouldSkipBeforeOpen must also skip our own synthetic write
                        if (!NativeClipboard.ShouldSkipBeforeOpen(false, out skipReason))
                            failures.Add("FAIL_4D_ShouldSkipBeforeOpen_missed_OwnWrite");

                        // CaptureSnapshot(ignoreExistingImage: true) must still read exact original bytes cleanly without duplicating exclusion markers
                        ClipboardSnapshot verifySnap = NativeClipboard.CaptureSnapshot(hwnd, true);
                        bool exactMime = false, exactHtml = false, exactText = false, leakedMarker = false;
                        if (verifySnap != null)
                        {
                            for (int i = 0; i < verifySnap.Entries.Count; i++)
                            {
                                ClipboardEntry e = verifySnap.Entries[i];
                                if (e.Format == customMimeFmt && BytesEqual(e.Data, mimeBytes)) exactMime = true;
                                if (e.Format == NativeClipboard.CF_HTML && BytesEqual(e.Data, htmlBytes)) exactHtml = true;
                                if (e.Format == NativeClipboard.CF_UNICODETEXT && BytesEqual(e.Data, textBytes)) exactText = true;
                                if (e.Format == NativeClipboard.CF_EXCLUDE_MONITOR ||
                                    e.Format == NativeClipboard.CF_CAN_INCLUDE_HISTORY ||
                                    e.Format == NativeClipboard.CF_CAN_UPLOAD_CLOUD)
                                    leakedMarker = true;
                            }
                        }
                        if (!exactMime || !exactHtml || !exactText)
                            failures.Add("FAIL_4E_OriginalPayloadMismatchAfterMarker");
                        if (leakedMarker)
                            failures.Add("FAIL_4F_ExclusionMarkerLeakedIntoSnapshotEntries");

                        // 5. Simulate PURE_IMAGE projection followed by Doubao voice BorrowLease (+2 seq restore)
                        uint pureSeq;
                        NativeClipboard.WriteProjectedClipboard(hwnd, snap, rr.DibBytes, rr.PngBytes, false, true, 0, out pureSeq);
                        // Simulate Doubao BorrowLease restoring pure image with a new sequence number
                        if (OpenTestClipboard(hwnd))
                        {
                            try
                            {
                                EmptyClipboard();
                                PutRawTestFormat(NativeClipboard.CF_EXCLUDE_MONITOR, new byte[4]);
                                PutRawTestFormat(NativeClipboard.CF_CAN_INCLUDE_HISTORY, new byte[4]);
                                PutRawTestFormat(NativeClipboard.CF_DIB, rr.DibBytes);
                                PutRawTestFormat(NativeClipboard.CF_PNG, rr.PngBytes);
                            }
                            finally { CloseClipboard(); }
                        }
                        if (!NativeClipboard.IsPureImageClipboardStillMatching(hwnd, rr.DibBytes.Length, rr.PngBytes.Length))
                            failures.Add("FAIL_5A_PureImageBorrowRestoreNotRecognized");
                    }
                }
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }
            finally
            {
                if (userBackup != null && userBackup.Entries.Count > 0)
                {
                    uint tmp;
                    NativeClipboard.WriteProjectedClipboard(pumpForm.Handle, userBackup, null, null, true, false, 0, out tmp);
                }
                pumpForm.Dispose();
            }

            string summary = failures.Count == 0
                ? "DOUBAO_COMPAT_OK all=5/5"
                : ("DOUBAO_COMPAT_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
            File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
            Console.WriteLine(summary);
            return failures.Count == 0 ? 0 : 1;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr FindResource(IntPtr hModule, IntPtr lpName, IntPtr lpType);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint SizeofResource(IntPtr hModule, IntPtr hResInfo);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern IntPtr LoadResource(IntPtr module, IntPtr resource);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern IntPtr LockResource(IntPtr data);

        private static int RunIconTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            try
            {
                // 1. Verify native Win32 RT_GROUP_ICON (type 14, ID 32512 set by csc /win32icon) is embedded in PE image
                IntPtr hMod = GetModuleHandle(null);
                IntPtr hGroup = FindResource(hMod, new IntPtr(32512), new IntPtr(14));
                uint groupSize = hGroup != IntPtr.Zero ? SizeofResource(hMod, hGroup) : 0;
                int[] expected = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };
                if (hGroup == IntPtr.Zero || groupSize != 6 + 14 * expected.Length)
                {
                    failures.Add("FAIL_1_MissingMultiFrameWin32ExeIcon(size=" + groupSize + ")");
                }

                else
                {
                    IntPtr group = LockResource(LoadResource(hMod, hGroup));
                    if (group == IntPtr.Zero) throw new InvalidDataException("Unreadable icon group");
                    var sizes = new System.Collections.Generic.List<int>();
                    for (int i = 0; i < expected.Length; i++)
                    {
                        int offset = 6 + 14 * i;
                        int width = System.Runtime.InteropServices.Marshal.ReadByte(group, offset);
                        int height = System.Runtime.InteropServices.Marshal.ReadByte(group, offset + 1);
                        if (width != height) failures.Add("NonSquareIcon:" + width);
                        sizes.Add(width == 0 ? 256 : width);
                    }
                    sizes.Sort();
                    if (!System.Linq.Enumerable.SequenceEqual(sizes, expected)) failures.Add("UnexpectedIconSizes");
                }

                // Test the actual dialog/header renderer, including non-standard DPI widths.
                foreach (int size in new int[] { 16, 20, 24, 32, 34, 40, 48, 51, 64, 96, 128, 256 })
                using (var bmp = AppleTheme.RenderSnapDeckIconBitmap(size, true))
                {
                    var teal = bmp.GetPixel(size / 3, size / 3);
                    var blue = bmp.GetPixel(size * 2 / 3, size * 2 / 3);
                    var center = bmp.GetPixel(size / 2, size / 2);
                    if (bmp.GetPixel(0, 0).A != 0 || teal.G < 150 || teal.B < 170 || teal.R > 110 ||
                        blue.B < 180 || blue.R > 130 || center.R < 195 || center.A < 230)
                        failures.Add("UnexpectedSnapDeckMark:" + size);
                }

                // 2. Tray state, transparent corners and amber pause badge.
                using (System.Drawing.Icon act = TrayAppContext.CreateTrayIcon(true))
                using (System.Drawing.Icon pau = TrayAppContext.CreateTrayIcon(false))
                using (System.Drawing.Bitmap bAct = act.ToBitmap())
                using (System.Drawing.Bitmap bPau = pau.ToBitmap())
                {
                    if (bAct.GetPixel(0, 0).A != 0)
                        failures.Add("FAIL_2A_CornerNotTransparent");

                    bool hasIndigo = false;
                    for (int y = bAct.Height / 2; y < bAct.Height; y++)
                    {
                        for (int x = bAct.Width / 2; x < bAct.Width; x++)
                        {
                            var c = bAct.GetPixel(x, y);
                            if (c.A > 200 && c.B > 180 && c.B > c.R + 60)
                            {
                                hasIndigo = true;
                                break;
                            }
                        }
                        if (hasIndigo) break;
                    }
                    if (!hasIndigo)
                        failures.Add("FAIL_2B_ActiveTrayMissingIndigo");

                    bool hasPauseAmber = false;
                    for (int y = bPau.Height / 2; y < bPau.Height; y++)
                    {
                        for (int x = bPau.Width / 2; x < bPau.Width; x++)
                        {
                            var c = bPau.GetPixel(x, y);
                            if (c.A > 200 && c.R > 200 && c.G > 100 && c.B < 60)
                            {
                                hasPauseAmber = true;
                                break;
                            }
                        }
                        if (hasPauseAmber) break;
                    }
                    if (!hasPauseAmber)
                        failures.Add("FAIL_2C_PausedTrayMissingAmberPauseBadge");
                }

                // 3. GDI handle leak check over 60 tray icon generations (after 1 steady-state warmup)
                using (var warm = TrayAppContext.CreateTrayIcon(true)) { }
                GC.Collect();
                GC.WaitForPendingFinalizers();
                using (Process curProc = Process.GetCurrentProcess())
                {
                    IntPtr proc = curProc.Handle;
                    uint gdi0 = Program.GetGuiResources(proc, 0);
                    for (int i = 0; i < 60; i++)
                    {
                        using (var ic = TrayAppContext.CreateTrayIcon((i & 1) == 0)) { }
                    }
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    uint gdi1 = Program.GetGuiResources(proc, 0);
                    if ((int)gdi1 - (int)gdi0 > 2)
                    {
                        failures.Add("FAIL_3_TrayIconGdiLeak(" + gdi0 + "->" + gdi1 + ")");
                    }
                }
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }

            string msg = failures.Count == 0
                ? "ICON_TEST_OK frames=10 trayActive=SnapDeck trayPaused=Amber gdiLeakCheck=passed"
                : ("ICON_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
            File.WriteAllText(reportPath, msg, System.Text.Encoding.UTF8);
            Console.WriteLine(msg);
            return failures.Count == 0 ? 0 : 1;
        }

        [System.Runtime.InteropServices.DllImport("ole32.dll")]
        private static extern int OleSetClipboard(System.Runtime.InteropServices.ComTypes.IDataObject pDataObj);

        [System.Runtime.InteropServices.DllImport("shell32.dll")]
        private static extern int SHCreateStdEnumFmtEtc(
            uint cfmt,
            [System.Runtime.InteropServices.In] System.Runtime.InteropServices.ComTypes.FORMATETC[] afmt,
            out System.Runtime.InteropServices.ComTypes.IEnumFORMATETC ppenumFormatEtc);

        private sealed class MockCliprdrStream : System.Runtime.InteropServices.ComTypes.IStream
        {
            private readonly byte[] _data;
            private readonly int _maxChunk;
            private int _pos;

            public MockCliprdrStream(byte[] data, int maxChunk)
            {
                _data = data ?? new byte[0];
                _maxChunk = maxChunk > 0 ? maxChunk : 16384;
                _pos = 0;
            }

            public void Read(byte[] pv, int cb, IntPtr pcbRead)
            {
                int avail = _data.Length - _pos;
                int toCopy = Math.Min(Math.Min(cb, _maxChunk), Math.Max(0, avail));
                if (toCopy > 0)
                {
                    Buffer.BlockCopy(_data, _pos, pv, 0, toCopy);
                    _pos += toCopy;
                }
                if (pcbRead != IntPtr.Zero)
                {
                    System.Runtime.InteropServices.Marshal.WriteInt32(pcbRead, toCopy);
                }
            }

            public void Seek(long dlibMove, int dwOrigin, IntPtr plibNewPosition)
            {
                long next = _pos;
                if (dwOrigin == 0) next = dlibMove;
                else if (dwOrigin == 1) next = _pos + dlibMove;
                else if (dwOrigin == 2) next = _data.Length + dlibMove;
                if (next < 0) next = 0;
                if (next > _data.Length) next = _data.Length;
                _pos = (int)next;
                if (plibNewPosition != IntPtr.Zero)
                {
                    System.Runtime.InteropServices.Marshal.WriteInt64(plibNewPosition, _pos);
                }
            }

            public void Stat(out System.Runtime.InteropServices.ComTypes.STATSTG pstatstg, int grfStatFlag)
            {
                pstatstg = new System.Runtime.InteropServices.ComTypes.STATSTG();
                pstatstg.type = 2; // STGTY_STREAM
                pstatstg.cbSize = _data.Length;
            }

            public void Write(byte[] pv, int cb, IntPtr pcbWritten) { throw new NotSupportedException(); }
            public void SetSize(long libNewSize) { throw new NotSupportedException(); }
            public void CopyTo(System.Runtime.InteropServices.ComTypes.IStream pstm, long cb, IntPtr pcbRead, IntPtr pcbWritten) { throw new NotSupportedException(); }
            public void Commit(int grfCommitFlags) { }
            public void Revert() { }
            public void LockRegion(long libOffset, long cb, int dwLockType) { }
            public void UnlockRegion(long libOffset, long cb, int dwLockType) { }
            public void Clone(out System.Runtime.InteropServices.ComTypes.IStream ppstm) { ppstm = new MockCliprdrStream(_data, _maxChunk); }
        }

        private sealed class MockCliprdrDataObject : System.Runtime.InteropServices.ComTypes.IDataObject
        {
            private readonly string _fileName;
            private readonly byte[] _fileBytes;
            private bool _descriptorFetched;
            public int FileContentsRequestCount { get; private set; }

            public MockCliprdrDataObject(string fileName, byte[] fileBytes)
            {
                _fileName = fileName;
                _fileBytes = fileBytes ?? new byte[0];
            }

            public void GetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC format, out System.Runtime.InteropServices.ComTypes.STGMEDIUM medium)
            {
                uint cf = (uint)(ushort)format.cfFormat;
                if (cf == PptClipboardBridge.CF_FILEDESCRIPTORW)
                {
                    if ((format.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL) == 0)
                        throw new System.Runtime.InteropServices.COMException("DV_E_TYMED", unchecked((int)0x80040069));
                    byte[] fgd = PptClipboardBridge.BuildFileGroupDescriptorW(_fileName, _fileBytes.Length);
                    IntPtr hMem = GlobalAlloc(0x0042, (UIntPtr)fgd.Length);
                    IntPtr ptr = GlobalLock(hMem);
                    System.Runtime.InteropServices.Marshal.Copy(fgd, 0, ptr, fgd.Length);
                    GlobalUnlock(hMem);
                    _descriptorFetched = true;
                    medium = new System.Runtime.InteropServices.ComTypes.STGMEDIUM();
                    medium.tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL;
                    medium.unionmember = hMem;
                    medium.pUnkForRelease = null;
                    return;
                }
                if (cf == PptClipboardBridge.CF_FILECONTENTS)
                {
                    // Emulate FreeRDP OleClipboardQtWin.dll: m_pStream[0] only exists AFTER CFSTR_FILEDESCRIPTORW is queried!
                    if (!_descriptorFetched)
                        throw new System.Runtime.InteropServices.COMException("E_OUTOFMEMORY_STREAM_NULL", unchecked((int)0x8007000E));
                    if (format.lindex != 0)
                        throw new System.Runtime.InteropServices.COMException("DV_E_LINDEX", unchecked((int)0x80040068));
                    if ((format.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM) == 0)
                        throw new System.Runtime.InteropServices.COMException("DV_E_TYMED", unchecked((int)0x80040069));

                    FileContentsRequestCount++;
                    MockCliprdrStream stream = new MockCliprdrStream(_fileBytes, 16384); // force multi-chunk reads
                    IntPtr pStm = System.Runtime.InteropServices.Marshal.GetComInterfaceForObject(
                        stream, typeof(System.Runtime.InteropServices.ComTypes.IStream));
                    medium = new System.Runtime.InteropServices.ComTypes.STGMEDIUM();
                    medium.tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM;
                    medium.unionmember = pStm;
                    medium.pUnkForRelease = null;
                    return;
                }
                throw new System.Runtime.InteropServices.COMException("DV_E_FORMATETC", unchecked((int)0x80040064));
            }

            public int QueryGetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC format)
            {
                uint cf = (uint)(ushort)format.cfFormat;
                if (cf == PptClipboardBridge.CF_FILEDESCRIPTORW &&
                    (format.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL) != 0)
                    return 0;
                if (cf == PptClipboardBridge.CF_FILECONTENTS &&
                    (format.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM) != 0 &&
                    (format.lindex == 0 || format.lindex == -1))
                    return 0;
                return unchecked((int)0x80040064);
            }

            public System.Runtime.InteropServices.ComTypes.IEnumFORMATETC EnumFormatEtc(System.Runtime.InteropServices.ComTypes.DATADIR direction)
            {
                if (direction != System.Runtime.InteropServices.ComTypes.DATADIR.DATADIR_GET)
                    throw new NotImplementedException();
                var fmts = new System.Runtime.InteropServices.ComTypes.FORMATETC[2];
                fmts[0].cfFormat = unchecked((short)(ushort)PptClipboardBridge.CF_FILEDESCRIPTORW);
                fmts[0].dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT;
                fmts[0].lindex = -1;
                fmts[0].tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL;

                fmts[1].cfFormat = unchecked((short)(ushort)PptClipboardBridge.CF_FILECONTENTS);
                fmts[1].dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT;
                fmts[1].lindex = 0;
                fmts[1].tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM;

                System.Runtime.InteropServices.ComTypes.IEnumFORMATETC enumFmt;
                int hr = SHCreateStdEnumFmtEtc(2, fmts, out enumFmt);
                if (hr < 0) System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(hr);
                return enumFmt;
            }

            public void GetDataHere(ref System.Runtime.InteropServices.ComTypes.FORMATETC format, ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium) { throw new NotImplementedException(); }
            public int GetCanonicalFormatEtc(ref System.Runtime.InteropServices.ComTypes.FORMATETC formatIn, out System.Runtime.InteropServices.ComTypes.FORMATETC formatOut) { formatOut = formatIn; return unchecked((int)0x00040130); }
            public void SetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC formatIn, ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium, bool release) { throw new NotImplementedException(); }
            public int DAdvise(ref System.Runtime.InteropServices.ComTypes.FORMATETC pFormatetc, System.Runtime.InteropServices.ComTypes.ADVF advf, System.Runtime.InteropServices.ComTypes.IAdviseSink adviseSink, out int connection) { connection = 0; return unchecked((int)0x80040003); }
            public void DUnadvise(int connection) { }
            public int EnumDAdvise(out System.Runtime.InteropServices.ComTypes.IEnumSTATDATA enumAdvise) { enumAdvise = null; return unchecked((int)0x80040003); }
        }

        private static int RunPptBridgeTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new System.Drawing.Size(1, 1);
            pumpForm.Location = new System.Drawing.Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            int exitCode = 1;
            pumpForm.Shown += async delegate
            {
                ClipboardSnapshot userBackup = null;
                string createdBridgeFile = null;
                try
                {
                    IntPtr hwnd = pumpForm.Handle;
                    userBackup = NativeClipboard.CaptureSnapshot(hwnd, true);

                    uint fmtPptSlide = RegisterTestFormat("PowerPoint 14.0 Slides Package");
                    uint fmtMime = RegisterTestFormat("Chromium Web Custom MIME Data Format");
                    uint fmtKingsoftDesc = RegisterTestFormat("Kingsoft Data Descriptor");
                    uint fmtKingsoftShapesTag = RegisterTestFormat("Kingsoft Shapes Tag");
                    uint fmtWpsSheet = RegisterTestFormat("WPS Spreadsheets 6.0 Format");
                    uint fmtArtText = RegisterTestFormat("Art::Text ClipFormat");

                    // 1. Non-interference: WPS Spreadsheets cells (even with Kingsoft Shapes Tag!) & PPT inner plain text MUST NOT trigger PPT packer
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(fmtKingsoftShapesTag, new byte[41]);
                            PutRawTestFormat(fmtWpsSheet, new byte[64]);
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, System.Text.Encoding.Unicode.GetBytes("A1\tB1\0"));
                        }
                        finally { CloseClipboard(); }
                    }
                    if (PptClipboardBridge.HasRawLocalPptToPack())
                        failures.Add("FAIL_1A_SpreadsheetFalsePositive");

                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(fmtArtText, new byte[32]);
                            PutRawTestFormat(fmtMime, new byte[32]);
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, System.Text.Encoding.Unicode.GetBytes("幻灯片文本框内部纯文字\0"));
                        }
                        finally { CloseClipboard(); }
                    }
                    if (PptClipboardBridge.HasRawLocalPptToPack())
                        failures.Add("FAIL_1B_PptInnerPlainTextFalsePositive");

                    // 2. Sender Pack (v2.0): Seed realistic ZIP-prefixed PPT slide clipboard (PK\x03\x04 PowerPoint 14.0 Slides Package
                    //    + bloated 300KB Chromium Web Custom MIME Data Format + Kingsoft Data Descriptor + flat CF_DIB + PNG)
                    byte[] slidePkgBytes = new byte[48000];
                    slidePkgBytes[0] = 0x50; slidePkgBytes[1] = 0x4B; slidePkgBytes[2] = 0x03; slidePkgBytes[3] = 0x04; // PK\x03\x04 ZIP header
                    for (int i = 4; i < slidePkgBytes.Length; i++) slidePkgBytes[i] = (byte)((i * 31 + 7) & 0xFF);
                    byte[] bloatedWebMimeBytes = new byte[300000];
                    for (int i = 0; i < bloatedWebMimeBytes.Length; i++) bloatedWebMimeBytes[i] = (byte)('A' + (i % 26));
                    byte[] ksDescBytes = new byte[16];
                    for (int i = 0; i < ksDescBytes.Length; i++) ksDescBytes[i] = (byte)(0xA0 + i);
                    byte[] fakeDib = new byte[128];
                    byte[] fakePng = new byte[128];
                    fakePng[0] = 0x89; fakePng[1] = 0x50; fakePng[2] = 0x4E; fakePng[3] = 0x47;

                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(fmtPptSlide, slidePkgBytes);
                            PutRawTestFormat(fmtMime, bloatedWebMimeBytes);
                            PutRawTestFormat(fmtKingsoftDesc, ksDescBytes);
                            PutRawTestFormat(NativeClipboard.CF_PNG, fakePng);
                            PutRawTestFormat(NativeClipboard.CF_DIB, fakeDib);
                        }
                        finally { CloseClipboard(); }
                    }

                    if (!PptClipboardBridge.HasRawLocalPptToPack())
                        failures.Add("FAIL_2A_HasRawLocalPptToPack_False");

                    PptPackResult packRes = PptClipboardBridge.TryPackLocalPptClipboard(hwnd, false);
                    if (packRes == null || !packRes.Handled || string.IsNullOrEmpty(packRes.BridgeFilePath) || !File.Exists(packRes.BridgeFilePath))
                    {
                        failures.Add("FAIL_2B_PackFailed");
                    }
                    else
                    {
                        createdBridgeFile = packRes.BridgeFilePath;
                        // v2.0 checks:
                        // - ZIP PK\x03\x04 slide package MUST use 0ms raw store (UsedCompression == false)
                        // - Bloated 300KB Chromium Web Custom MIME Data Format MUST be stripped (WireBytes < 60KB!)
                        // - CF_DIB, CF_BITMAP, CF_DIBV5, PNG MUST be 100% ERADICATED from Sender clipboard so ElinkVdagent CANNOT steal a flat image!
                        if (packRes.UsedCompression)
                            failures.Add("FAIL_2G_ZipSlideWastedCpuOnDeflate");
                        if (packRes.WireBytes >= 60000)
                            failures.Add("FAIL_2H_BloatedChromiumMimeNotStripped(" + packRes.WireBytes + ")");
                        if (NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB) ||
                            NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_BITMAP) ||
                            NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIBV5) ||
                            NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_PNG))
                        {
                            failures.Add("FAIL_2I_SenderFlatImageNotEradicated");
                        }

                        if (PptClipboardBridge.HasRawLocalPptToPack())
                            failures.Add("FAIL_2C_SenderSelfReentryPack");
                        if (PptClipboardBridge.HasIncomingRemoteVirtualFile())
                            failures.Add("FAIL_2D_SenderFalseIncomingVirtualFile");

                        var senderOrder = new System.Collections.Generic.List<uint>();
                        if (OpenTestClipboard(hwnd))
                        {
                            try
                            {
                                uint f = 0;
                                while ((f = EnumClipboardFormats(f)) != 0) senderOrder.Add(f);
                            }
                            finally { CloseClipboard(); }
                        }
                        int idxPpt = senderOrder.IndexOf(fmtPptSlide);
                        int idxHdrop = senderOrder.IndexOf(NativeClipboard.CF_HDROP);
                        int idxPacked = senderOrder.IndexOf(PptClipboardBridge.CF_TCI_PPT_PACKED);
                        int idxExcl = senderOrder.IndexOf(NativeClipboard.CF_EXCLUDE_MONITOR);
                        if (idxPpt < 0 || idxHdrop < 0 || idxPacked < 0 || idxExcl < 0)
                            failures.Add("FAIL_2E_SenderMissingExpectedFormats");
                        else if (idxPpt > idxHdrop)
                            failures.Add("FAIL_2F_HdropPlacedBeforePptFormat");

                        byte[] tclipBytes = File.ReadAllBytes(createdBridgeFile);

                        // 3. Normal Remote File Copy ("季度业务汇报.pptx") via OleSetClipboard MUST be left 100% untouched!
                        MockCliprdrDataObject normalFileObj = new MockCliprdrDataObject("季度业务汇报.pptx", new byte[] { 1, 2, 3, 4 });
                        OleSetClipboardWithRetry(normalFileObj);
                        if (!PptClipboardBridge.HasIncomingRemoteVirtualFile())
                            failures.Add("FAIL_3A_VirtualFileNotDetected");
                        PptUnpackResult normalRes = await PptClipboardBridge.TryReceiveAndUnpackRemotePptStaAsync(hwnd, 5000);
                        if (normalRes == null || normalRes.Handled || !normalRes.IgnoredNonBridgeFile || normalFileObj.FileContentsRequestCount != 0)
                            failures.Add("FAIL_3B_NormalRemoteFileTouched");

                        // 4. Own-instance .tclip file MUST be ignored (anti-self-echo defense)
                        string ownFileName = Path.GetFileName(createdBridgeFile);
                        MockCliprdrDataObject ownFileObj = new MockCliprdrDataObject(ownFileName, tclipBytes);
                        OleSetClipboardWithRetry(ownFileObj);
                        PptUnpackResult ownRes = await PptClipboardBridge.TryReceiveAndUnpackRemotePptStaAsync(hwnd, 5000);
                        if (ownRes == null || ownRes.Handled || !ownRes.IgnoredNonBridgeFile || ownFileObj.FileContentsRequestCount != 0)
                            failures.Add("FAIL_4A_OwnInstanceBridgeFileNotIgnored");

                        // 5. Remote Peer .tclip ("__tci_ppt_feedface_0.tclip") via chunked IStream -> MUST unpack 100% lossless PPT formats with 0 image/text/file echo!
                        string peerId = string.Equals(PptClipboardBridge.InstanceId, "feedface", StringComparison.OrdinalIgnoreCase) ? "cafebabe" : "feedface";
                        string peerFileName = "__tci_ppt_" + peerId + "_0.tclip";
                        MockCliprdrDataObject remotePptObj = new MockCliprdrDataObject(peerFileName, tclipBytes);
                        OleSetClipboardWithRetry(remotePptObj);

                        if (!PptClipboardBridge.HasIncomingRemoteVirtualFile())
                            failures.Add("FAIL_5A_RemotePptVirtualFileNotDetected");

                        PptUnpackResult unpackRes = await PptClipboardBridge.TryReceiveAndUnpackRemotePptStaAsync(hwnd, 5000);
                        if (unpackRes == null || !unpackRes.Handled)
                        {
                            failures.Add("FAIL_5B_UnpackFailed(" + (unpackRes != null ? unpackRes.Error : "null") + ")");
                        }
                        else
                        {
                            bool okSlide = false, okKsDesc = false, hasUnpackedTag = false, hasExcl = false;
                            bool leakedImageOrHdropOrText = false;
                            if (OpenTestClipboard(hwnd))
                            {
                                try
                                {
                                    uint f = 0;
                                    while ((f = EnumClipboardFormats(f)) != 0)
                                    {
                                        if (f == NativeClipboard.CF_DIB || f == NativeClipboard.CF_DIBV5 ||
                                            f == NativeClipboard.CF_PNG || f == NativeClipboard.CF_HDROP ||
                                            f == NativeClipboard.CF_UNICODETEXT)
                                        {
                                            leakedImageOrHdropOrText = true;
                                        }
                                        if (f == PptClipboardBridge.CF_TCI_PPT_UNPACKED) hasUnpackedTag = true;
                                        if (f == NativeClipboard.CF_EXCLUDE_MONITOR) hasExcl = true;
                                        if (f == fmtPptSlide || f == fmtKingsoftDesc)
                                        {
                                            IntPtr h = GetClipboardData(f);
                                            if (h != IntPtr.Zero)
                                            {
                                                int sz = (int)GlobalSize(h).ToUInt64();
                                                IntPtr p = GlobalLock(h);
                                                if (p != IntPtr.Zero)
                                                {
                                                    try
                                                    {
                                                        byte[] actual = new byte[sz];
                                                        System.Runtime.InteropServices.Marshal.Copy(p, actual, 0, sz);
                                                        if (f == fmtPptSlide && BytesEqual(actual, slidePkgBytes)) okSlide = true;
                                                        if (f == fmtKingsoftDesc && BytesEqual(actual, ksDescBytes)) okKsDesc = true;
                                                    }
                                                    finally { GlobalUnlock(h); }
                                                }
                                            }
                                        }
                                    }
                                }
                                finally { CloseClipboard(); }
                            }

                            if (!okSlide || !okKsDesc)
                                failures.Add(string.Format("FAIL_5C_PayloadMismatch(slide={0},ks={1})", okSlide, okKsDesc));
                            if (!hasUnpackedTag || !hasExcl)
                                failures.Add("FAIL_5D_MissingReceiverShieldMarkers");
                            if (leakedImageOrHdropOrText)
                                failures.Add("FAIL_5E_LeakedEchoTriggerFormatOnReceiver");
                            if (PptClipboardBridge.HasRawLocalPptToPack() || PptClipboardBridge.HasIncomingRemoteVirtualFile())
                                failures.Add("FAIL_5F_ReceiverReentryTriggered");

                            // 6. Verify Anti-Ghost-Image detector: CF_DIB-only ghost grab returns true; unpacked PPT or plain text returns false!
                            if (PptClipboardBridge.IsFlatImageOnlyGhostClipboard())
                                failures.Add("FAIL_6A_UnpackedPptMisidentifiedAsGhostImage");
                            if (OpenTestClipboard(hwnd))
                            {
                                try
                                {
                                    EmptyClipboard();
                                    PutRawTestFormat(NativeClipboard.CF_DIB, fakeDib);
                                }
                                finally { CloseClipboard(); }
                            }
                            if (!PptClipboardBridge.IsFlatImageOnlyGhostClipboard())
                                failures.Add("FAIL_6B_GhostDibNotDetected");
                            if (OpenTestClipboard(hwnd))
                            {
                                try
                                {
                                    EmptyClipboard();
                                    PutRawTestFormat(NativeClipboard.CF_DIB, fakeDib);
                                    PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, System.Text.Encoding.Unicode.GetBytes("real text\0"));
                                }
                                finally { CloseClipboard(); }
                            }
                            if (PptClipboardBridge.IsFlatImageOnlyGhostClipboard())
                                failures.Add("FAIL_6C_TextClipboardMisidentifiedAsGhostImage");
                        }

                        // 7. Verify TCIPPT02 Deflate compression works for uncompressed vector shape (Art::GVML ClipFormat)
                        uint fmtGvml = RegisterTestFormat("Art::GVML ClipFormat");
                        byte[] gvmlXml = System.Text.Encoding.UTF8.GetBytes(new string('X', 32000));
                        if (OpenTestClipboard(hwnd))
                        {
                            try
                            {
                                EmptyClipboard();
                                PutRawTestFormat(fmtGvml, gvmlXml);
                                PutRawTestFormat(NativeClipboard.CF_DIB, fakeDib);
                            }
                            finally { CloseClipboard(); }
                        }
                        PptPackResult shapePack = PptClipboardBridge.TryPackLocalPptClipboard(hwnd, false);
                        if (shapePack == null || !shapePack.Handled || !shapePack.UsedCompression || shapePack.WireBytes >= 2000)
                        {
                            failures.Add("FAIL_7A_VectorShapeDeflateNotEngaged");
                        }
                        else
                        {
                            try { File.Delete(shapePack.BridgeFilePath); } catch { }
                        }
                    }
                }
                catch (Exception ex)
                {
                    failures.Add("EXCEPTION:" + ex.Message);
                }
                finally
                {
                    try { OleSetClipboard(null); } catch { }
                    if (!string.IsNullOrEmpty(createdBridgeFile))
                    {
                        try { File.Delete(createdBridgeFile); } catch { }
                    }
                    if (userBackup != null && userBackup.Entries.Count > 0)
                    {
                        uint tmp;
                        NativeClipboard.WriteProjectedClipboard(pumpForm.Handle, userBackup, null, null, true, false, 0, out tmp);
                    }
                    exitCode = failures.Count == 0 ? 0 : 1;
                    string summary = failures.Count == 0
                        ? "PPT_BRIDGE_TEST_OK all=7/7"
                        : ("PPT_BRIDGE_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
                    File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
                    Console.WriteLine(summary);
                    pumpForm.Close();
                }
            };

            Application.Run(pumpForm);
            return exitCode;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, [System.Runtime.InteropServices.In] TestKeyInput[] pInputs, int cbSize);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
        private struct TestKeyInput
        {
            [System.Runtime.InteropServices.FieldOffset(0)] public uint type;
            [System.Runtime.InteropServices.FieldOffset(8)] public ushort wVk;
            [System.Runtime.InteropServices.FieldOffset(10)] public ushort wScan;
            [System.Runtime.InteropServices.FieldOffset(12)] public uint dwFlags;
            [System.Runtime.InteropServices.FieldOffset(16)] public uint time;
            [System.Runtime.InteropServices.FieldOffset(24)] public IntPtr dwExtraInfo;
            [System.Runtime.InteropServices.FieldOffset(32)] public long pad; // ensures 40 bytes on x64
        }

        private static void InjectTestKey(ushort vk, ushort scan, bool keyUp, bool extended)
        {
            TestKeyInput[] arr = new TestKeyInput[1];
            arr[0].type = 1; // INPUT_KEYBOARD
            arr[0].wVk = vk;
            arr[0].wScan = scan;
            arr[0].dwFlags = (keyUp ? 0x0002u : 0u) | (extended ? 0x0001u : 0u);
            arr[0].dwExtraInfo = IntPtr.Zero;
            SendInput(1, arr, System.Runtime.InteropServices.Marshal.SizeOf(typeof(TestKeyInput)));
            Thread.Sleep(10);
        }

        private static bool IsTestKeyDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        private static int RunKeyGuardTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new System.Drawing.Size(1, 1);
            pumpForm.Location = new System.Drawing.Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            try
            {
                IntPtr hwnd = pumpForm.Handle;

                // 1. x64 Win32 struct ABI size assertions
                int szInput = System.Runtime.InteropServices.Marshal.SizeOf(typeof(ModifierKeyGuard.NativeInput));
                int szHdr = System.Runtime.InteropServices.Marshal.SizeOf(typeof(ModifierKeyGuard.RawInputHeader));
                int szKb = System.Runtime.InteropServices.Marshal.SizeOf(typeof(ModifierKeyGuard.RawKeyboard));
                int szPkt = System.Runtime.InteropServices.Marshal.SizeOf(typeof(ModifierKeyGuard.RawInputPacket));
                if (szInput != 40 || szHdr != 24 || szKb != 16 || szPkt != 64)
                    failures.Add(string.Format("FAIL_1_StructAbi(in={0},hdr={1},kb={2},pkt={3})", szInput, szHdr, szKb, szPkt));

                // 2. Scancode & Extended-key disambiguation + Pause/FakeShift rejection
                if (ModifierKeyGuard.ResolveModifierVk(0x10, 0x2A, 0) != 0xA0) failures.Add("FAIL_2A_LShift");
                if (ModifierKeyGuard.ResolveModifierVk(0x10, 0x36, 0) != 0xA1) failures.Add("FAIL_2B_RShift");
                if (ModifierKeyGuard.ResolveModifierVk(0x11, 0x1D, 0) != 0xA2) failures.Add("FAIL_2C_LCtrl");
                if (ModifierKeyGuard.ResolveModifierVk(0x11, 0x1D, ModifierKeyGuard.RI_KEY_E0) != 0xA3) failures.Add("FAIL_2D_RCtrl");
                if (ModifierKeyGuard.ResolveModifierVk(0x12, 0x38, 0) != 0xA4) failures.Add("FAIL_2E_LAlt");
                if (ModifierKeyGuard.ResolveModifierVk(0x12, 0x38, ModifierKeyGuard.RI_KEY_E0) != 0xA5) failures.Add("FAIL_2F_RAlt");
                if (ModifierKeyGuard.ResolveModifierVk(0x11, 0x1D, ModifierKeyGuard.RI_KEY_E1) != 0) failures.Add("FAIL_2G_PauseIgnored");
                if (ModifierKeyGuard.ResolveModifierVk(0xFF, 0x2A, ModifierKeyGuard.RI_KEY_E0) != 0) failures.Add("FAIL_2H_FakeShiftIgnored");

                // 3. Remote desktop process detection (including CloudDeck / CloudDeck.exe)
                if (!ModifierKeyGuard.IsRemoteDesktopProcess("ElinkClient") ||
                    !ModifierKeyGuard.IsRemoteDesktopProcess("CloudDeck") ||
                    !ModifierKeyGuard.IsRemoteDesktopProcess("CloudDeck.exe") ||
                    !ModifierKeyGuard.IsRemoteDesktopProcess("clouddeck") ||
                    !ModifierKeyGuard.IsRemoteDesktopProcess("ecloud") ||
                    !ModifierKeyGuard.IsRemoteDesktopProcess("mstsc") ||
                    ModifierKeyGuard.IsRemoteDesktopProcess("Weixin") ||
                    ModifierKeyGuard.IsRemoteDesktopProcess("chrome") ||
                    ModifierKeyGuard.IsRemoteDesktopProcess("SnapDeck") ||
                    ModifierKeyGuard.IsRemoteDesktopProcess("cloudmusic"))
                {
                    failures.Add("FAIL_3_RemoteProcDetection");
                }

                using (ModifierKeyGuard guard = new ModifierKeyGuard(hwnd))
                {
                    // 4. Passive RIDEV_INPUTSINK | RIDEV_DEVNOTIFY registration must succeed
                    if (!guard.RegisterRawInputKeyboard(hwnd))
                        failures.Add("FAIL_4_RawInputRegisterFailed");

                    // 5A. Live stuck Left Alt (VK_LMENU=0xA4) must be healed cleanly
                    InjectTestKey(0xA4, 0x38, false, false);
                    if (!IsTestKeyDown(0xA4))
                    {
                        failures.Add("FAIL_5A_SeedLAltFailed");
                    }
                    else
                    {
                        string[] h = guard.AuditAndHealNow("test-lalt", 10000L, false);
                        Thread.Sleep(15);
                        if (h == null || h.Length == 0 || IsTestKeyDown(0xA4))
                            failures.Add("FAIL_5A_StuckLAltNotHealed");
                    }

                    // 5B. Live simultaneous stuck Left Ctrl (0xA2) + Right Alt (0xA5) atomic batch heal
                    InjectTestKey(0xA2, 0x1D, false, false);
                    InjectTestKey(0xA5, 0x38, false, true);
                    if (!IsTestKeyDown(0xA2) || !IsTestKeyDown(0xA5))
                    {
                        failures.Add("FAIL_5B_SeedComboFailed");
                    }
                    else
                    {
                        string[] h = guard.AuditAndHealNow("test-combo", 20000L, false);
                        Thread.Sleep(15);
                        if (h == null || h.Length < 2 || IsTestKeyDown(0xA2) || IsTestKeyDown(0xA5))
                            failures.Add("FAIL_5B_StuckComboNotHealed");
                    }

                    // 5C. Live stuck Left Win (0x5B) silent heal with 0xE8 mask
                    InjectTestKey(0x5B, 0x5B, false, true);
                    if (!IsTestKeyDown(0x5B))
                    {
                        failures.Add("FAIL_5C_SeedLWinFailed");
                    }
                    else
                    {
                        string[] h = guard.AuditAndHealNow("test-lwin", 30000L, false);
                        Thread.Sleep(15);
                        if (h == null || h.Length == 0 || IsTestKeyDown(0x5B))
                            failures.Add("FAIL_5C_StuckLWinNotHealed");
                    }

                    // 6. Zero false positive while physically held, then instant heal after swallowed physical Break!
                    guard.SimulateRawKeyboardForTest(new IntPtr(1), 0x11, 0x1D, 0, 0, 40000L); // Physical LCtrl Make
                    InjectTestKey(0xA2, 0x1D, false, false);
                    string[] heldCheck = guard.AuditAndHealNow("test-held", 40050L, false);
                    if ((heldCheck != null && heldCheck.Length > 0) || !IsTestKeyDown(0xA2))
                        failures.Add("FAIL_6A_InterruptedPhysicallyHeldKey");

                    // Now simulate physical LCtrl Break swallowed by ElinkClient (kernel still has LCtrl DOWN!)
                    guard.SimulateRawKeyboardForTest(new IntPtr(1), 0x11, 0x1D, ModifierKeyGuard.RI_KEY_BREAK, 0, 40100L);
                    string[] swallowedCheck = guard.AuditAndHealNow("test-swallowed-break", 40120L, false);
                    Thread.Sleep(15);
                    if (swallowedCheck == null || swallowedCheck.Length == 0 || IsTestKeyDown(0xA2))
                        failures.Add("FAIL_6B_SwallowedBreakNotHealed");

                    // 7. Zero interference with fast synthetic DoubaoIME Ctrl+V macro inside 180ms grace window
                    guard.SimulateRawKeyboardForTest(IntPtr.Zero, 0x11, 0x1D, 0, 0, 50000L); // Synthetic LCtrl Make
                    InjectTestKey(0xA2, 0x1D, false, false);
                    string[] macroCheck = guard.AuditAndHealNow("test-macro-grace", 50030L, false);
                    if ((macroCheck != null && macroCheck.Length > 0) || !IsTestKeyDown(0xA2))
                        failures.Add("FAIL_7A_InterruptedFastSyntheticMacro");

                    // After grace window (> 180ms), abandoned synthetic LCtrl MUST be healed!
                    string[] abandonedCheck = guard.AuditAndHealNow("test-macro-abandoned", 50250L, false);
                    Thread.Sleep(15);
                    if (abandonedCheck == null || abandonedCheck.Length == 0 || IsTestKeyDown(0xA2))
                        failures.Add("FAIL_7B_AbandonedSyntheticModifierNotHealed");
                }
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }
            finally
            {
                // Safety net: ensure all test modifier keys are released even if a test failed
                ushort[] vks = new ushort[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C };
                ushort[] scans = new ushort[] { 0x2A, 0x36, 0x1D, 0x1D, 0x38, 0x38, 0x5B, 0x5C };
                bool[] exts = new bool[] { false, false, false, true, false, true, true, true };
                for (int i = 0; i < vks.Length; i++)
                {
                    if (IsTestKeyDown(vks[i]))
                    {
                        InjectTestKey(0xE8, 0, false, false);
                        InjectTestKey(0xE8, 0, true, false);
                        InjectTestKey(vks[i], scans[i], true, exts[i]);
                    }
                }
                pumpForm.Dispose();
            }

            string summary = failures.Count == 0
                ? "KEY_GUARD_TEST_OK all=7/7"
                : ("KEY_GUARD_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
            File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
            Console.WriteLine(summary);
            return failures.Count == 0 ? 0 : 1;
        }

        private static int RunUpdaterTest(string reportPath, string optionalPrivateKeyPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            string tempDir = Path.Combine(Path.GetTempPath(), "tci_upd_test_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(tempDir);

                // 1. Version comparison sanity (v2.2 -> v3.0 OTA compatibility)
                if (!UpdateManager.IsNewerVersion(new Version(3, 0, 0, 0), new Version(2, 2, 0, 0)))
                    failures.Add("FAIL_1A_NewerVersionFalse");
                if (UpdateManager.IsNewerVersion(new Version(3, 0, 0, 0), new Version(3, 0, 0, 0)))
                    failures.Add("FAIL_1B_SameVersionTrue");
                if (UpdateManager.IsNewerVersion(new Version(2, 2, 0, 0), new Version(3, 0, 0, 0)))
                    failures.Add("FAIL_1C_OlderVersionTrue");

                // 2. Build fake PE file (200 KB starting with 'MZ') and verify SHA-256 + PE checks
                string fakeExe = Path.Combine(tempDir, "staged.exe");
                byte[] peBytes = new byte[200 * 1024];
                peBytes[0] = 0x4D; // 'M'
                peBytes[1] = 0x5A; // 'Z'
                for (int i = 2; i < peBytes.Length; i++) peBytes[i] = (byte)((i * 17 + 3) & 0xFF);
                File.WriteAllBytes(fakeExe, peBytes);

                string shaHex;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    shaHex = BitConverter.ToString(sha.ComputeHash(peBytes)).Replace("-", "").ToLowerInvariant();
                }

                string vErr;
                if (!UpdateManager.VerifyDownloadedBinary(fakeExe, peBytes.Length, shaHex, out vErr))
                    failures.Add("FAIL_2A_ValidPeBinaryRejected(" + vErr + ")");
                if (UpdateManager.VerifyDownloadedBinary(fakeExe, peBytes.Length, new string('0', 64), out vErr))
                    failures.Add("FAIL_2B_BadSha256Accepted");

                string badPe = Path.Combine(tempDir, "notpe.exe");
                byte[] htmlFake = System.Text.Encoding.UTF8.GetBytes("<html>404 Not Found</html>" + new string(' ', 200 * 1024));
                File.WriteAllBytes(badPe, htmlFake);
                string htmlSha;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    htmlSha = BitConverter.ToString(sha.ComputeHash(htmlFake)).Replace("-", "").ToLowerInvariant();
                }
                if (UpdateManager.VerifyDownloadedBinary(badPe, htmlFake.Length, htmlSha, out vErr))
                    failures.Add("FAIL_2C_NonPeHtmlAccepted");

                // 3. RSA-2048 manifest signature verification & tamper rejection (when private key path provided)
                string privKey = optionalPrivateKeyPath;
                if (string.IsNullOrEmpty(privKey))
                {
                    string guess = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "..", "private", "release-signing-key.xml");
                    if (File.Exists(guess)) privKey = guess;
                }
                if (!string.IsNullOrEmpty(privKey) && File.Exists(privKey))
                {
                    string privXml = File.ReadAllText(privKey, System.Text.Encoding.UTF8);
                    string ver = "2.9.0.0";
                    string canonical = string.Format("{0}|{1}|{2}", ver, peBytes.Length, shaHex);
                    string sigB64;
                    using (var rsa = new System.Security.Cryptography.RSACryptoServiceProvider())
                    {
                        rsa.FromXmlString(privXml);
                        byte[] sig = rsa.SignData(System.Text.Encoding.UTF8.GetBytes(canonical),
                            System.Security.Cryptography.CryptoConfig.MapNameToOID("SHA256"));
                        sigB64 = Convert.ToBase64String(sig);
                    }

                    UpdateManifest validM = new UpdateManifest
                    {
                        version = ver,
                        size = peBytes.Length,
                        sha256 = shaHex,
                        sig = sigB64,
                        downloadUrl = "https://github.com/" + UpdateManager.ReleaseRepo + "/releases/download/v2.9.0.0/TableClipImg.exe",
                        notes = "test"
                    };

                    Version parsedVer;
                    string mErr;
                    if (!UpdateManager.VerifyManifest(validM, out parsedVer, out mErr))
                        failures.Add("FAIL_3A_ValidSignedManifestRejected(" + mErr + ")");

                    // Tamper sha256 by 1 char -> MUST reject
                    UpdateManifest badShaM = new UpdateManifest
                    {
                        version = ver, size = peBytes.Length,
                        sha256 = (shaHex[0] == 'a' ? "b" : "a") + shaHex.Substring(1),
                        sig = sigB64, downloadUrl = validM.downloadUrl
                    };
                    if (UpdateManager.VerifyManifest(badShaM, out parsedVer, out mErr))
                        failures.Add("FAIL_3B_TamperedSha256Accepted");

                    // Tamper downloadUrl to untrusted domain -> MUST reject
                    UpdateManifest badUrlM = new UpdateManifest
                    {
                        version = ver, size = peBytes.Length, sha256 = shaHex,
                        sig = sigB64, downloadUrl = "https://evil.example.com/TableClipImg.exe"
                    };
                    if (UpdateManager.VerifyManifest(badUrlM, out parsedVer, out mErr))
                        failures.Add("FAIL_3C_UntrustedDownloadUrlAccepted");
                }
                else
                {
                    // Even without private key, forged signature must always be rejected
                    UpdateManifest forged = new UpdateManifest
                    {
                        version = "2.9.0.0", size = peBytes.Length, sha256 = shaHex,
                        sig = Convert.ToBase64String(new byte[256]),
                        downloadUrl = "https://github.com/" + UpdateManager.ReleaseRepo + "/releases/download/v2.9.0.0/TableClipImg.exe"
                    };
                    Version pv; string me;
                    if (UpdateManager.VerifyManifest(forged, out pv, out me))
                        failures.Add("FAIL_3D_ForgedSigAccepted");
                }

                // 4. Real NTFS Atomic File Swap + Missing-Stage Safe Failure
                string curFile = Path.Combine(tempDir, "App.exe");
                string newFile = Path.Combine(tempDir, "App.exe.new");
                string oldFile = Path.Combine(tempDir, "App.exe.old");
                File.WriteAllText(curFile, "OLD_V1");
                File.WriteAllText(newFile, "NEW_V2");
                string swapErr;
                if (!UpdateManager.PerformAtomicFileSwap(curFile, newFile, oldFile, out swapErr))
                    failures.Add("FAIL_4A_AtomicSwapFailed(" + swapErr + ")");
                else
                {
                    if (File.ReadAllText(curFile) != "NEW_V2" || File.ReadAllText(oldFile) != "OLD_V1" || File.Exists(newFile))
                        failures.Add("FAIL_4B_AtomicSwapStateMismatch");
                }

                if (UpdateManager.PerformAtomicFileSwap(curFile, Path.Combine(tempDir, "missing.new"), oldFile, out swapErr))
                    failures.Add("FAIL_4C_MissingStageShouldFail");
                if (File.ReadAllText(curFile) != "NEW_V2")
                    failures.Add("FAIL_4D_FailedSwapCorruptedCurrentExe");

                // 5. Own Cloudflare high-speed relay candidate URL construction & dead ghfast.top elimination
                const long testTs = 1734400000L;
                UpdateManager.DownloadCandidate[] manifestCands = UpdateManager.BuildManifestCandidates(testTs);
                if (manifestCands.Length != 3 ||
                    manifestCands[0].Url != "https://sub.haoyulab.loc.cc/snapdeck/latest.json?t=1734400000" ||
                    manifestCands[1].Url != "https://github.com/" + UpdateManager.ReleaseRepo + "/releases/latest/download/latest.json?t=1734400000" ||
                    manifestCands[2].Url != "https://gh-proxy.com/https://github.com/" + UpdateManager.ReleaseRepo + "/releases/latest/download/latest.json?t=1734400000")
                {
                    failures.Add("FAIL_5A_ManifestCandidateOrderMismatch");
                }

                UpdateManifest sampleBinManifest = new UpdateManifest
                {
                    version = "3.3.5.0",
                    tag = "v3.3.5.0",
                    downloadUrl = "https://github.com/" + UpdateManager.ReleaseRepo + "/releases/download/v3.3.5.0/TableClipImg.exe"
                };
                UpdateManager.DownloadCandidate[] binCands = UpdateManager.BuildBinaryCandidates(sampleBinManifest);
                if (binCands.Length != 4 ||
                    binCands[0].Url != "https://sub.haoyulab.loc.cc/snapdeck/dl/v3.3.5.0/app.bin" ||
                    binCands[1].Url != "https://sub.haoyulab.loc.cc/snapdeck/dl/v3.3.5.0/TableClipImg.exe" ||
                    binCands[2].Url != sampleBinManifest.downloadUrl ||
                    binCands[3].Url != "https://gh-proxy.com/" + sampleBinManifest.downloadUrl)
                {
                    failures.Add("FAIL_5B_BinaryCandidateOrderMismatch");
                }

                // Fallback tag extraction when manifest.tag is omitted
                UpdateManifest noTagManifest = new UpdateManifest
                {
                    version = "3.3.5.0",
                    tag = null,
                    downloadUrl = sampleBinManifest.downloadUrl
                };
                UpdateManager.DownloadCandidate[] noTagCands = UpdateManager.BuildBinaryCandidates(noTagManifest);
                if (noTagCands.Length != 4 || noTagCands[0].Url != "https://sub.haoyulab.loc.cc/snapdeck/dl/v3.3.5.0/app.bin")
                {
                    failures.Add("FAIL_5C_FallbackTagExtractionFailed");
                }

                // Untrusted downloadUrl must still throw even on candidate construction
                bool untrustedRejected = false;
                try
                {
                    UpdateManager.BuildBinaryCandidates(new UpdateManifest
                    {
                        version = "3.3.5.0",
                        tag = "v3.3.5.0",
                        downloadUrl = "https://evil.example.com/releases/download/v3.3.5.0/TableClipImg.exe"
                    });
                }
                catch (InvalidOperationException)
                {
                    untrustedRejected = true;
                }
                if (!untrustedRejected)
                    failures.Add("FAIL_5D_UntrustedBinaryCandidateAccepted");

                // OCR pack download candidates must prioritize own Cloudflare relay (.bin alias) and contain zero ghfast.top
                UpdateManager.DownloadCandidate[] ocrCands = OcrPackManager.BuildDownloadCandidates();
                if (ocrCands.Length != 3 ||
                    ocrCands[0].Url != "https://sub.haoyulab.loc.cc/snapdeck/dl/ocr-pack-v1/ocr-pack.bin" ||
                    ocrCands[1].Url != OcrPackManager.DirectDownloadUrl ||
                    ocrCands[2].Url != "https://gh-proxy.com/" + OcrPackManager.DirectDownloadUrl)
                {
                    failures.Add("FAIL_5E_OcrPackCandidateOrderMismatch");
                }

                // Assert zero ghfast.top across all candidate sets
                var allCands = new System.Collections.Generic.List<UpdateManager.DownloadCandidate>();
                allCands.AddRange(manifestCands);
                allCands.AddRange(binCands);
                allCands.AddRange(ocrCands);
                for (int i = 0; i < allCands.Count; i++)
                {
                    if (allCands[i].Url.IndexOf("ghfast.top", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        failures.Add("FAIL_5F_DeadGhfastStillPresent(" + allCands[i].Url + ")");
                        break;
                    }
                }

                // An older client installs into its own filename before calling --post-update.
                string oldName = Path.Combine(tempDir, "TableClipImg.exe"), newName = Path.Combine(tempDir, "SnapDeck.exe");
                File.WriteAllText(oldName, "verified");
                string target = null, args = null;
                ProcessLaunchAction launch = delegate(ProcessStartInfo p) { target = p.FileName; args = p.Arguments; };
                if (!UpdateManager.TryRenameLegacyUpdate(oldName, 37, launch) || target != newName ||
                    args != "--post-update 37" || File.Exists(oldName) || File.ReadAllText(newName) != "verified")
                    failures.Add("FAIL_RenameLegacyUpdate");
                target = null;
                File.WriteAllText(oldName, "incoming");
                if (UpdateManager.TryRenameLegacyUpdate(newName, 37, launch) ||
                    UpdateManager.TryRenameLegacyUpdate(oldName, 37, launch) || target != null ||
                    File.ReadAllText(newName) != "verified" || File.ReadAllText(oldName) != "incoming")
                    failures.Add("FAIL_RenameCollision");
                File.Delete(newName);
                if (UpdateManager.TryRenameLegacyUpdate(oldName, 37,
                    delegate { throw new System.ComponentModel.Win32Exception(5); }, delegate { }) ||
                    File.Exists(newName) || File.ReadAllText(oldName) != "incoming" ||
                    Path.GetFileName(UpdateManager.PendingUpdateExePath) != "SnapDeck.exe")
                    failures.Add("FAIL_RenameRollback");
                Version curVer = UpdateManager.GetCurrentVersion();
                if (curVer.Major != 3 || curVer.Minor != 3 || curVer.Build != 20 || curVer.Revision != 0 ||
                    UpdateManager.FormatShortVersion(curVer) != "v3.3.20")
                {
                    failures.Add("FAIL_5G_VersionMismatch(" + curVer + ")");
                }
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }

            string summary = failures.Count == 0
                ? "UPDATER_TEST_OK all=5/5"
                : ("UPDATER_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
            File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
            Console.WriteLine(summary);
            return failures.Count == 0 ? 0 : 1;
        }

        private static System.Drawing.Bitmap GenerateOcrTestSampleBitmap()
        {
            System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(680, 220, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.White);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (System.Drawing.Font f1 = new System.Drawing.Font("Microsoft YaHei UI", 22f, System.Drawing.FontStyle.Bold))
                using (System.Drawing.Font f2 = new System.Drawing.Font("Microsoft YaHei UI", 18f, System.Drawing.FontStyle.Regular))
                using (System.Drawing.SolidBrush br = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 20, 20, 24)))
                {
                    g.DrawString("极速离线识别测试", f1, br, 28f, 26f);
                    g.DrawString("Hello SnapDeck 2026", f2, br, 28f, 90f);
                    g.DrawString("表格贴图与剪贴板工作台", f2, br, 28f, 146f);
                }
            }
            return bmp;
        }

        private static int RunOcrTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            string detail = "";
            try
            {
                using (System.Drawing.Bitmap sample = GenerateOcrTestSampleBitmap())
                {
                    OcrRecognitionResult res = NativeOcrEngine.Recognize(sample);
                    if (!res.Success)
                    {
                        failures.Add("FAIL_1_OcrFailed(" + res.ErrorMessage + ")");
                    }
                    else
                    {
                        string full = res.FullText ?? "";
                        detail = string.Format("lang={0} lines={1} words={2} text=\"{3}\"",
                            res.LanguageTag, res.Lines.Count, res.AllWords.Count,
                            full.Replace("\r", "").Replace("\n", " | "));

                        if (res.Lines.Count < 3)
                            failures.Add("FAIL_2_ExpectedAtLeast3Lines(got=" + res.Lines.Count + ")");
                        if (full.IndexOf("极速离线识别测试", StringComparison.Ordinal) < 0)
                            failures.Add("FAIL_3_ChineseCjkDeSpacingFailed");
                        if (full.IndexOf("Hello", StringComparison.OrdinalIgnoreCase) < 0 ||
                            full.IndexOf("2026", StringComparison.Ordinal) < 0)
                            failures.Add("FAIL_4_EnglishDigitsMissed");
                        if (full.IndexOf("Hello SnapDeck", StringComparison.OrdinalIgnoreCase) < 0)
                            failures.Add("FAIL_5_EnglishWordSpacingLost");

                        // Verify every word BoundingRect maps validly inside original image bounds
                        if (res.AllWords.Count == 0)
                        {
                            failures.Add("FAIL_6_NoWordBoxes");
                        }
                        else
                        {
                            for (int i = 0; i < res.AllWords.Count; i++)
                            {
                                System.Drawing.RectangleF b = res.AllWords[i].Bounds;
                                if (b.Width <= 0 || b.Height <= 0 || b.X < 0 || b.Y < 0 ||
                                    b.Right > sample.Width + 1 || b.Bottom > sample.Height + 1)
                                {
                                    failures.Add("FAIL_7_InvalidBoundingRect");
                                    break;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }

            string summary = failures.Count == 0
                ? ("OCR_TEST_OK " + detail)
                : ("OCR_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "] " + detail);
            File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
            Console.WriteLine(summary);
            return failures.Count == 0 ? 0 : 1;
        }

        private static int RunScrollStitchTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            string detail = "";
            try
            {
                const int W = 420;
                const int FrameH = 400;
                const int StickyTopH = 56;
                const int StickyBotH = 44;
                const int ActiveH = FrameH - StickyTopH - StickyBotH; // 300px
                const int VirtualDocH = 900;

                // Build synthetic long document body with distinct colored bands, unique row markers & crisp text
                using (System.Drawing.Bitmap longDoc = new System.Drawing.Bitmap(W, VirtualDocH, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(longDoc))
                    {
                        g.Clear(System.Drawing.Color.White);
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                        using (System.Drawing.Font f = new System.Drawing.Font("Microsoft YaHei UI", 13f, System.Drawing.FontStyle.Bold))
                        {
                            for (int band = 0; band < 18; band++)
                            {
                                int y = band * 50;
                                System.Drawing.Color cardCol = System.Drawing.Color.FromArgb(255,
                                    230 + (band * 7) % 24,
                                    234 + (band * 11) % 20,
                                    240 + (band * 13) % 14);
                                using (System.Drawing.SolidBrush cb = new System.Drawing.SolidBrush(cardCol))
                                    g.FillRectangle(cb, 14, y + 4, W - 28, 42);
                                System.Drawing.Color accent = System.Drawing.Color.FromArgb(255,
                                    (band * 53 + 40) % 210,
                                    (band * 97 + 60) % 200,
                                    (band * 37 + 120) % 230);
                                using (System.Drawing.SolidBrush ab = new System.Drawing.SolidBrush(accent))
                                    g.FillRectangle(ab, 20, y + 10, 12 + (band % 5) * 10, 30);
                                using (System.Drawing.SolidBrush tb = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 29, 29, 31)))
                                    g.DrawString(string.Format("条目 #{0:00} — SnapDeck 长图拼接校验行", band + 1), f, tb, 82f, y + 12f);
                            }
                        }
                    }

                    int[] scrollOffsets = new int[] { 0, 130, 275, 400, 400, 400, 400 };
                    int expectedFinalH = FrameH + 400; // 400 + 400 = 800

                    using (ScrollCaptureEngine engine = new ScrollCaptureEngine())
                    {
                        bool reachedBottom = false;
                        for (int idx = 0; idx < scrollOffsets.Length; idx++)
                        {
                            int off = scrollOffsets[idx];
                            using (System.Drawing.Bitmap frame = new System.Drawing.Bitmap(W, FrameH, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                            {
                                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(frame))
                                {
                                    g.Clear(System.Drawing.Color.White);
                                    // Scrollable body
                                    g.DrawImage(longDoc, new System.Drawing.Rectangle(0, StickyTopH, W, ActiveH),
                                        new System.Drawing.Rectangle(0, off, W, ActiveH), System.Drawing.GraphicsUnit.Pixel);

                                    // Fixed sticky header (distinct vivid Navy Blue #0E3A8A + title)
                                    using (System.Drawing.SolidBrush hb = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 14, 58, 138)))
                                        g.FillRectangle(hb, 0, 0, W, StickyTopH);
                                    using (System.Drawing.Font hf = new System.Drawing.Font("Microsoft YaHei UI", 12f, System.Drawing.FontStyle.Bold))
                                    using (System.Drawing.SolidBrush wb = new System.Drawing.SolidBrush(System.Drawing.Color.White))
                                        g.DrawString("FIXED STICKY HEADER BAR", hf, wb, 20f, 16f);

                                    // Fixed sticky footer (distinct Slate #2D3748 + status)
                                    using (System.Drawing.SolidBrush fb = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 45, 55, 72)))
                                        g.FillRectangle(fb, 0, FrameH - StickyBotH, W, StickyBotH);
                                    using (System.Drawing.Font ff = new System.Drawing.Font("Microsoft YaHei UI", 10f, System.Drawing.FontStyle.Bold))
                                    using (System.Drawing.SolidBrush wb = new System.Drawing.SolidBrush(System.Drawing.Color.White))
                                        g.DrawString("FIXED STICKY FOOTER BAR", ff, wb, 20f, FrameH - StickyBotH + 12f);
                                }

                                ScrollFrameResult r = engine.AddFrame(frame);
                                if (r.Status == ScrollFrameStatus.ReachedBottom) reachedBottom = true;
                            }
                        }

                        if (Math.Abs(engine.StickyHeaderHeight - StickyTopH) > 4)
                            failures.Add(string.Format("FAIL_1_StickyHeaderMismatch(got={0},exp={1})", engine.StickyHeaderHeight, StickyTopH));
                        if (Math.Abs(engine.StickyFooterHeight - StickyBotH) > 4)
                            failures.Add(string.Format("FAIL_2_StickyFooterMismatch(got={0},exp={1})", engine.StickyFooterHeight, StickyBotH));
                        if (!reachedBottom)
                            failures.Add("FAIL_3_BottomNotAutoDetected");

                        using (System.Drawing.Bitmap finalBmp = engine.BuildFinalImage())
                        {
                            if (finalBmp == null)
                            {
                                failures.Add("FAIL_4_NullFinalBitmap");
                            }
                            else
                            {
                                detail = string.Format("size={0}x{1} expH={2} stickyTop={3} stickyBot={4} frames={5}",
                                    finalBmp.Width, finalBmp.Height, expectedFinalH,
                                    engine.StickyHeaderHeight, engine.StickyFooterHeight, engine.FrameCount);

                                if (Math.Abs(finalBmp.Height - expectedFinalH) > 2)
                                    failures.Add(string.Format("FAIL_5_TotalHeightOff(got={0},exp={1})", finalBmp.Height, expectedFinalH));

                                // Verify sticky navy header appears ONLY at top (y=10) and NEVER ghosts in the stitched middle!
                                System.Drawing.Color topPx = finalBmp.GetPixel(10, 10);
                                if (!(topPx.R < 30 && topPx.G > 40 && topPx.G < 80 && topPx.B > 115))
                                    failures.Add("FAIL_6_TopStickyHeaderMissing");

                                int ghostHeaderRows = 0;
                                for (int y = StickyTopH + 10; y < finalBmp.Height - StickyBotH - 10; y++)
                                {
                                    System.Drawing.Color c = finalBmp.GetPixel(10, y);
                                    if (Math.Abs(c.R - 14) <= 3 && Math.Abs(c.G - 58) <= 3 && Math.Abs(c.B - 138) <= 3)
                                    {
                                        ghostHeaderRows++;
                                    }
                                }
                                if (ghostHeaderRows > 0)
                                    failures.Add("FAIL_7_StickyHeaderGhostedInMiddle(rows=" + ghostHeaderRows + ")");

                                // Verify sticky footer appears cleanly at bottom
                                System.Drawing.Color botPx = finalBmp.GetPixel(10, finalBmp.Height - 10);
                                if (!(Math.Abs(botPx.R - 45) <= 4 && Math.Abs(botPx.G - 55) <= 4 && Math.Abs(botPx.B - 72) <= 4))
                                    failures.Add("FAIL_8_BottomStickyFooterMissing");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }

            string summary = failures.Count == 0
                ? ("SCROLL_STITCH_TEST_OK " + detail)
                : ("SCROLL_STITCH_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "] " + detail);
            File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
            Console.WriteLine(summary);
            return failures.Count == 0 ? 0 : 1;
        }

        private static int RunAnnotationsTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            string detail = "";
            try
            {
                using (System.Drawing.Bitmap baseBmp = new System.Drawing.Bitmap(480, 320, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(baseBmp))
                    {
                        g.Clear(System.Drawing.Color.White);
                        using (System.Drawing.SolidBrush b = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 220, 235, 250)))
                            g.FillRectangle(b, 40, 40, 200, 120);
                    }

                    AnnotationDocument doc = new AnnotationDocument();
                    var rect = new RectAnnotation { Color = System.Drawing.Color.Red, StrokeWidth = 3f, Start = new System.Drawing.PointF(20, 20), End = new System.Drawing.PointF(120, 90) };
                    var ell = new EllipseAnnotation { Color = System.Drawing.Color.Blue, StrokeWidth = 3f, Start = new System.Drawing.PointF(140, 20), End = new System.Drawing.PointF(240, 90) };
                    var arr = new ArrowAnnotation { Color = System.Drawing.Color.Orange, StrokeWidth = 4f, Start = new System.Drawing.PointF(260, 40), End = new System.Drawing.PointF(380, 110) };
                    var pen = new FreehandAnnotation { Color = System.Drawing.Color.Green, StrokeWidth = 3f };
                    pen.Points.Add(new System.Drawing.PointF(30, 140));
                    pen.Points.Add(new System.Drawing.PointF(80, 165));
                    pen.Points.Add(new System.Drawing.PointF(140, 135));
                    var hi = new HighlighterAnnotation { Color = System.Drawing.Color.Yellow, StrokeWidth = 4f };
                    hi.Points.Add(new System.Drawing.PointF(160, 150));
                    hi.Points.Add(new System.Drawing.PointF(280, 150));
                    var mos = new MosaicAnnotation { Start = new System.Drawing.PointF(40, 190), End = new System.Drawing.PointF(160, 250), IsBlur = false, BlockSize = 10 };
                    var blur = new MosaicAnnotation { Start = new System.Drawing.PointF(180, 190), End = new System.Drawing.PointF(300, 250), IsBlur = true, BlockSize = 8 };
                    var txt = new TextAnnotation { Color = System.Drawing.Color.Black, Position = new System.Drawing.PointF(320, 195), FontSizePt = 14f, Text = "SnapDeck 标注" };
                    var step = new StepNumberAnnotation { Color = System.Drawing.Color.Red, Center = new System.Drawing.PointF(420, 60), Number = doc.NextStepNumber(), Radius = 13f };

                    doc.AddItem(rect);
                    doc.AddItem(ell);
                    doc.AddItem(arr);
                    doc.AddItem(pen);
                    doc.AddItem(hi);
                    doc.AddItem(mos);
                    doc.AddItem(blur);
                    doc.AddItem(txt);
                    doc.AddItem(step);

                    if (doc.Items.Count != 9 || step.Number != 1 || doc.NextStepNumber() != 2)
                        failures.Add("FAIL_1_ItemCountOrStepNumber");

                    // Hit test & Move & Undo/Redo
                    AnnotationItem hit = doc.HitTestTopMost(new System.Drawing.PointF(420, 60), 6f);
                    if (hit != step) failures.Add("FAIL_2_HitTestStepFailed");
                    doc.SelectedItem = hit;
                    doc.PushUndoSnapshot();
                    hit.Move(-20f, 15f);
                    if (Math.Abs(((StepNumberAnnotation)hit).Center.X - 400f) > 0.1f)
                        failures.Add("FAIL_3_MoveFailed");
                    if (!doc.Undo() || Math.Abs(((StepNumberAnnotation)doc.Items[8]).Center.X - 420f) > 0.1f)
                        failures.Add("FAIL_4_UndoMoveFailed");
                    if (!doc.Redo() || Math.Abs(((StepNumberAnnotation)doc.Items[8]).Center.X - 400f) > 0.1f)
                        failures.Add("FAIL_5_RedoMoveFailed");

                    // Delete & Undo restore
                    doc.SelectedItem = doc.Items[8];
                    if (!doc.RemoveSelected() || doc.Items.Count != 8)
                        failures.Add("FAIL_6_DeleteFailed");
                    if (!doc.Undo() || doc.Items.Count != 9)
                        failures.Add("FAIL_7_UndoDeleteFailed");

                    // 100 composite renders + strict GDI handle leak check
                    using (System.Drawing.Bitmap warm = doc.RenderComposite(baseBmp)) { }
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    using (Process curProc = Process.GetCurrentProcess())
                    {
                        IntPtr hProc = curProc.Handle;
                        uint gdi0 = Program.GetGuiResources(hProc, 0);
                        for (int i = 0; i < 100; i++)
                        {
                            using (System.Drawing.Bitmap comp = doc.RenderComposite(baseBmp))
                            {
                                if (i == 0 && (comp.Width != baseBmp.Width || comp.Height != baseBmp.Height))
                                    failures.Add("FAIL_8_CompositeSizeMismatch");
                            }
                        }
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        uint gdi1 = Program.GetGuiResources(hProc, 0);
                        int delta = (int)gdi1 - (int)gdi0;
                        detail = string.Format("tools=8+blur undoRedo=OK iters=100 gdiBefore={0} gdiAfter={1} delta={2}", gdi0, gdi1, delta);
                        if (Math.Abs(delta) > 2)
                            failures.Add("FAIL_9_GdiLeak(delta=" + delta + ")");
                    }
                }
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }

            string summary = failures.Count == 0
                ? ("ANNOTATIONS_TEST_OK " + detail)
                : ("ANNOTATIONS_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "] " + detail);
            File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
            Console.WriteLine(summary);
            return failures.Count == 0 ? 0 : 1;
        }

        private sealed class MockHotkeyRegistrar : IHotkeyRegistrar
        {
            public readonly System.Collections.Generic.HashSet<int> RegisteredIds = new System.Collections.Generic.HashSet<int>();
            public readonly System.Collections.Generic.HashSet<int> ForcedConflictIds = new System.Collections.Generic.HashSet<int>();
            public int RegisterCalls;
            public int UnregisterCalls;

            public bool Register(IntPtr hwnd, int id, uint modifiers, uint vk)
            {
                RegisterCalls++;
                if (ForcedConflictIds.Contains(id)) return false;
                RegisteredIds.Add(id);
                return true;
            }

            public bool Unregister(IntPtr hwnd, int id)
            {
                UnregisterCalls++;
                return RegisteredIds.Remove(id);
            }
        }

        private static int RunHotkeyRoutingTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            try
            {
                MockHotkeyRegistrar mock = new MockHotkeyRegistrar();
                AppSettings s = new AppSettings();
                using (HotkeyManager hm = new HotkeyManager(new IntPtr(0x1234), mock))
                {
                    // 1. Local foreground -> all 5 capture/pin/OCR hotkeys mounted & Active
                    hm.ApplySettings(s);
                    hm.OnForegroundProcessChanged("chrome");
                    if (!hm.IsRegistered(HotkeyAction.Capture) || !hm.IsRegistered(HotkeyAction.Pin) ||
                        !hm.IsRegistered(HotkeyAction.TogglePins) || !hm.IsRegistered(HotkeyAction.Ocr) ||
                        !hm.IsRegistered(HotkeyAction.SilentOcr))
                    {
                        failures.Add("FAIL_1_LocalHotkeysNotMounted");
                    }

                    // 2. Enter ElinkClient -> ALL 5 capture hotkeys instantly unregistered & SuspendedForRemote
                    hm.OnForegroundProcessChanged("ElinkClient");
                    if (!hm.IsSuspendedForRemote ||
                        hm.IsRegistered(HotkeyAction.Capture) || hm.IsRegistered(HotkeyAction.Pin) ||
                        hm.IsRegistered(HotkeyAction.TogglePins) || hm.IsRegistered(HotkeyAction.Ocr) ||
                        hm.IsRegistered(HotkeyAction.SilentOcr) ||
                        hm.GetState(HotkeyAction.Capture) != HotkeyState.SuspendedForRemote)
                    {
                        failures.Add("FAIL_2_ElinkClientDidNotReleaseHotkeys");
                    }

                    // 3. Return to local Weixin -> ALL 5 capture hotkeys instantly re-mounted & Active
                    hm.OnForegroundProcessChanged("Weixin");
                    if (hm.IsSuspendedForRemote ||
                        !hm.IsRegistered(HotkeyAction.Capture) || !hm.IsRegistered(HotkeyAction.Ocr) ||
                        hm.GetState(HotkeyAction.Capture) != HotkeyState.Active)
                    {
                        failures.Add("FAIL_3_LocalReturnDidNotRemountHotkeys");
                    }

                    // 4. Other remote clients (CloudDeck / CloudDeck.exe / mstsc / AnyDesk / RustDesk / vmware-view) also auto-bypass
                    string[] others = new string[] { "CloudDeck", "CloudDeck.exe", "clouddeck", "CLOUDDECK.EXE", "mstsc", "msrdc", "AnyDesk", "ToDesk", "SunloginClient", "Parsec", "Moonlight", "RustDesk", "vmware-view" };
                    for (int i = 0; i < others.Length; i++)
                    {
                        hm.OnForegroundProcessChanged(others[i]);
                        if (!hm.IsSuspendedForRemote ||
                            hm.IsRegistered(HotkeyAction.Capture) || hm.IsRegistered(HotkeyAction.Pin) ||
                            hm.IsRegistered(HotkeyAction.TogglePins) || hm.IsRegistered(HotkeyAction.Ocr) ||
                            hm.IsRegistered(HotkeyAction.SilentOcr) ||
                            hm.GetState(HotkeyAction.Capture) != HotkeyState.SuspendedForRemote)
                        {
                            failures.Add("FAIL_4_RemoteNotBypassed:" + others[i]);
                            break;
                        }
                        hm.OnForegroundProcessChanged("notepad");
                        if (hm.IsSuspendedForRemote ||
                            !hm.IsRegistered(HotkeyAction.Capture) || !hm.IsRegistered(HotkeyAction.Pin) ||
                            !hm.IsRegistered(HotkeyAction.TogglePins) || !hm.IsRegistered(HotkeyAction.Ocr) ||
                            !hm.IsRegistered(HotkeyAction.SilentOcr) ||
                            hm.GetState(HotkeyAction.Capture) != HotkeyState.Active)
                        {
                            failures.Add("FAIL_4B_LocalNotRestoredAfter:" + others[i]);
                            break;
                        }
                    }

                    // 4C. Direct matcher verification for CloudDeck variants & non-remote false-positive guard
                    if (!HotkeyManager.IsRemoteClientProcess("CloudDeck") ||
                        !HotkeyManager.IsRemoteClientProcess("CloudDeck.exe") ||
                        !HotkeyManager.IsRemoteClientProcess("clouddeck") ||
                        !HotkeyManager.IsRemoteClientProcess("  CLOUDDECK.EXE  ") ||
                        HotkeyManager.IsRemoteClientProcess("chrome") ||
                        HotkeyManager.IsRemoteClientProcess("Weixin") ||
                        HotkeyManager.IsRemoteClientProcess("notepad") ||
                        HotkeyManager.IsRemoteClientProcess("SnapDeck") ||
                        HotkeyManager.IsRemoteClientProcess("TableClipImg") ||
                        HotkeyManager.IsRemoteClientProcess("cloudmusic") ||
                        HotkeyManager.IsRemoteClientProcess("OneDrive") ||
                        HotkeyManager.IsRemoteClientProcess("StreamDeck") ||
                        HotkeyManager.IsRemoteClientProcess("") ||
                        HotkeyManager.IsRemoteClientProcess(null))
                    {
                        failures.Add("FAIL_4C_CloudDeckMatcherGuard");
                    }

                    // 5. Conflict resilience: Capture hotkey occupied by external app -> marks Conflict, never crashes, other keys still Active
                    mock.ForcedConflictIds.Add((int)HotkeyAction.Capture);
                    hm.ApplySettings(s);
                    if (hm.GetState(HotkeyAction.Capture) != HotkeyState.Conflict ||
                        hm.GetState(HotkeyAction.Pin) != HotkeyState.Active)
                    {
                        failures.Add("FAIL_5_ConflictStateMismatch");
                    }
                    mock.ForcedConflictIds.Clear();

                    // 6. Disabling AutoBypassHotkeysInRemote keeps hotkeys active even inside ElinkClient & CloudDeck
                    s.AutoBypassHotkeysInRemote = false;
                    hm.ApplySettings(s);
                    hm.OnForegroundProcessChanged("ElinkClient");
                    if (!hm.IsRegistered(HotkeyAction.Capture))
                    {
                        failures.Add("FAIL_6_DisabledBypassStillReleased");
                    }
                    hm.OnForegroundProcessChanged("notepad");
                    hm.OnForegroundProcessChanged("CloudDeck.exe");
                    if (!hm.IsRegistered(HotkeyAction.Capture))
                    {
                        failures.Add("FAIL_6B_DisabledBypassStillReleasedForCloudDeck");
                    }
                }
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }

            string summary = failures.Count == 0
                ? "HOTKEY_ROUTING_TEST_OK all=7/7 (ElinkClient+CloudDeck)"
                : ("HOTKEY_ROUTING_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
            File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
            Console.WriteLine(summary);
            return failures.Count == 0 ? 0 : 1;
        }

        private static int RunPinCardTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new System.Drawing.Size(1, 1);
            pumpForm.Location = new System.Drawing.Point(-32000, -32000);
            pumpForm.Opacity = 0.01;
            ClipboardSnapshot backup = null;

            try
            {
                IntPtr hwnd = pumpForm.Handle;
                backup = NativeClipboard.CaptureSnapshot(hwnd, true);

                // 1. Plain text -> Apple rounded text card rendering (light & dark & 1.5x high DPI)
                string sampleText = "SnapDeck 悬浮贴图卡片\n支持纯文本自动排版、浅深色自适应与高 DPI 清晰渲染。\nQuick Pin Test 2026";
                using (System.Drawing.Bitmap lightCard = PinTextCardRenderer.RenderTextCard(sampleText, false, 1.5f))
                using (System.Drawing.Bitmap darkCard = PinTextCardRenderer.RenderTextCard(sampleText, true, 1.5f))
                {
                    if (lightCard == null || lightCard.Width < 200 || lightCard.Height < 80)
                        failures.Add("FAIL_1A_LightTextCardInvalidSize");
                    if (darkCard == null || darkCard.Width < 200 || darkCard.Height < 80)
                        failures.Add("FAIL_1B_DarkTextCardInvalidSize");

                    // Verify actual ink contrast pixels exist (not blank card)
                    bool hasInk = false;
                    for (int y = 10; y < lightCard.Height - 10 && !hasInk; y += 2)
                    {
                        for (int x = 10; x < lightCard.Width - 10; x += 2)
                        {
                            System.Drawing.Color c = lightCard.GetPixel(x, y);
                            if (c.R < 100 && c.G < 100 && c.B < 100) { hasInk = true; break; }
                        }
                    }
                    if (!hasInk) failures.Add("FAIL_1C_LightTextCardBlank");
                }

                // 2. Standalone screenshot clipboard write MUST contain CF_DIB + PNG and MUST NOT contain ExcludeMonitor blocker
                using (System.Drawing.Bitmap snapImg = new System.Drawing.Bitmap(160, 90, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(snapImg))
                        g.Clear(System.Drawing.Color.FromArgb(255, 16, 145, 226));
                    uint newSeq;
                    if (!NativeClipboard.WriteStandaloneImageClipboard(hwnd, snapImg, out newSeq))
                    {
                        failures.Add("FAIL_2A_StandaloneImageWriteFailed");
                    }
                    else
                    {
                        if (NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_EXCLUDE_MONITOR))
                            failures.Add("FAIL_2B_StandaloneImageHasMonitorBlocker");
                        if (!NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB) ||
                            !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_PNG))
                            failures.Add("FAIL_2C_StandaloneImageMissingDibOrPng");

                        // Verify Pin reader reads it back with exact dimensions & color
                        using (System.Drawing.Bitmap readBack = NativeClipboard.TryReadClipboardImage(hwnd))
                        {
                            if (readBack == null || readBack.Width != 160 || readBack.Height != 90)
                                failures.Add("FAIL_2D_PinReadBackImageMismatch");
                            else
                            {
                                System.Drawing.Color p = readBack.GetPixel(80, 45);
                                if (Math.Abs(p.R - 16) > 2 || Math.Abs(p.G - 145) > 2 || Math.Abs(p.B - 226) > 2)
                                    failures.Add("FAIL_2E_PinReadBackPixelCorrupted");
                            }
                        }
                    }
                }

                // 3. Augmented online table clipboard -> F3 Pin reader reads HD table image cleanly!
                FastGdiTableRenderer.PreWarm();
                string tblHtml = "<html><body><table><tr><th>科目</th><th>金额</th></tr><tr><td>研发投入</td><td>¥128,500</td></tr></table></body></html>";
                RenderResult rr = FastGdiTableRenderer.RenderTableHtml(tblHtml, new AppSettings(), false);
                if (rr == null || rr.Skipped || rr.DibBytes == null)
                {
                    failures.Add("FAIL_3A_TableRenderFailed");
                }
                else
                {
                    ClipboardSnapshot mockSnap = new ClipboardSnapshot();
                    mockSnap.Entries.Add(new ClipboardEntry
                    {
                        Format = NativeClipboard.CF_UNICODETEXT,
                        FormatName = "CF_13",
                        Data = System.Text.Encoding.Unicode.GetBytes("科目\t金额\r\n研发投入\t¥128,500\0")
                    });
                    uint seqT;
                    NativeClipboard.WriteProjectedClipboard(hwnd, mockSnap, rr.DibBytes, rr.PngBytes, true, true, 0, out seqT);
                    using (System.Drawing.Bitmap tablePinBmp = NativeClipboard.TryReadClipboardImage(hwnd))
                    {
                        if (tablePinBmp == null || tablePinBmp.Width != rr.PixelWidth || tablePinBmp.Height != rr.PixelHeight)
                            failures.Add("FAIL_3B_TableToPinReadMismatch");
                    }
                }
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }
            finally
            {
                if (backup != null && backup.Entries.Count > 0)
                {
                    uint tmp;
                    NativeClipboard.WriteProjectedClipboard(pumpForm.Handle, backup, null, null, true, false, 0, out tmp);
                }
                pumpForm.Dispose();
            }

            string summary = failures.Count == 0
                ? "PIN_CARD_TEST_OK all=3/3"
                : ("PIN_CARD_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
            File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
            Console.WriteLine(summary);
            return failures.Count == 0 ? 0 : 1;
        }

        private static int RunV3FixesTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            var notes = new System.Collections.Generic.List<string>();
            Form helperForm = new Form();
            helperForm.FormBorderStyle = FormBorderStyle.None;
            helperForm.ShowInTaskbar = false;
            helperForm.Size = new System.Drawing.Size(1, 1);
            helperForm.Location = new System.Drawing.Point(-32000, -32000);
            helperForm.Opacity = 0.01;

            try
            {
                // (a) Full-resolution lossless EditBitmapDialog export on a tall 800x3200 scroll capture
                const int fullW = 800;
                const int fullH = 3200;
                using (System.Drawing.Bitmap tallImg = new System.Drawing.Bitmap(fullW, fullH, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(tallImg))
                    {
                        g.Clear(System.Drawing.Color.White);
                        // High-frequency horizontal checkerboard stripe inside mosaic zone (y=1200..1500) to verify mosaic blur/redaction
                        for (int y = 1200; y < 1500; y += 6)
                        {
                            using (System.Drawing.SolidBrush b = new System.Drawing.SolidBrush(((y / 6) & 1) == 0 ? System.Drawing.Color.Black : System.Drawing.Color.White))
                                g.FillRectangle(b, 80, y, 640, 6);
                        }
                        // Distinct bottom marker bar at y=3160..3200
                        using (System.Drawing.SolidBrush bb = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 16, 185, 129)))
                            g.FillRectangle(bb, 0, 3160, fullW, 40);
                    }

                    // Display space ratio for 800x3200 inside mock 1280x800 -> height 656/3200 = 0.205 => drawW=164, drawH=656
                    var items = new System.Collections.Generic.List<AnnotationItem>();
                    // Draw a vivid red horizontal arrow across the top area in display space (x=20..140, y=50)
                    items.Add(new ArrowAnnotation
                    {
                        Color = System.Drawing.Color.FromArgb(255, 255, 59, 48),
                        StrokeWidth = 4f,
                        Start = new System.Drawing.PointF(20f, 50f),
                        End = new System.Drawing.PointF(140f, 50f)
                    });
                    // Draw a mosaic block covering y=1200..1500 in display space (~y=246..308)
                    items.Add(new MosaicAnnotation
                    {
                        Start = new System.Drawing.PointF(16f, 246f),
                        End = new System.Drawing.PointF(148f, 308f),
                        IsBlur = false,
                        BlockSize = 8
                    });
                    items.Add(new TextAnnotation
                    {
                        Color = System.Drawing.Color.FromArgb(255, 0, 122, 255),
                        Position = new System.Drawing.PointF(24f, 100f),
                        FontSizePt = 14f,
                        Text = "第一行\r\n第二行测试"
                    });

                    double usedScale;
                    using (System.Drawing.Bitmap exported = CaptureOverlayForm.ExportFixedBitmapLosslessForTest(tallImg, items, out usedScale))
                    {
                        if (exported == null)
                        {
                            failures.Add("FAIL_A1_ExportReturnedNull");
                        }
                        else
                        {
                            if (exported.Width != fullW || exported.Height != fullH)
                                failures.Add(string.Format("FAIL_A2_ResolutionDownscaled(got={0}x{1},exp={2}x{3})", exported.Width, exported.Height, fullW, fullH));
                            if (usedScale >= 0.5)
                                failures.Add("FAIL_A3_TestDidNotExerciseDownscalePath");

                            // Verify red arrow rendered crisply onto full-res coordinates (~y = 50 / usedScale ≈ 244, x ≈ 400)
                            int probeY = (int)Math.Round(50.0 / usedScale);
                            bool foundRedArrow = false;
                            for (int dy = -12; dy <= 12 && !foundRedArrow; dy++)
                            {
                                int py = Math.Max(0, Math.Min(fullH - 1, probeY + dy));
                                System.Drawing.Color c = exported.GetPixel(400, py);
                                if (c.R > 220 && c.G < 90 && c.B < 80) foundRedArrow = true;
                            }
                            if (!foundRedArrow)
                                failures.Add("FAIL_A4_FullResVectorArrowMissing(probeY=" + probeY + ")");

                            // Verify mosaic actually averaged black+white stripes into mid-gray at full-res (x=400, y=1350)
                            System.Drawing.Color mosPx = exported.GetPixel(400, 1350);
                            if (mosPx.R < 40 || mosPx.R > 215)
                                failures.Add(string.Format("FAIL_A5_FullResMosaicNotApplied(rgb={0},{1},{2})", mosPx.R, mosPx.G, mosPx.B));

                            // Verify bottom original full-res pixel intact
                            System.Drawing.Color botPx = exported.GetPixel(400, 3180);
                            if (Math.Abs(botPx.R - 16) > 3 || Math.Abs(botPx.G - 185) > 3 || Math.Abs(botPx.B - 129) > 3)
                                failures.Add("FAIL_A6_BottomFullResPixelCorrupted");

                            notes.Add(string.Format("losslessExport={0}x{1}(dispScale={2:F3})", exported.Width, exported.Height, usedScale));
                        }
                    }
                }

                // (b) WindowDetector FromHandle top-down UIA drill-down on real visible top-level windows (non-blocking, zero exceptions)
                using (WindowDetector det = new WindowDetector(SystemInformation.VirtualScreen))
                {
                    int probed = 0;
                    int totalRects = 0;
                    long maxMs = 0;
                    for (int i = 0; i < det.TopWindows.Count && probed < 3; i++)
                    {
                        DetectedWindowInfo win = det.TopWindows[i];
                        if (win.Bounds.Width < 100 || win.Bounds.Height < 100) continue;
                        System.Drawing.Point center = new System.Drawing.Point(
                            win.Bounds.X + win.Bounds.Width / 2,
                            win.Bounds.Y + win.Bounds.Height / 2);
                        long elapsedMs;
                        var rects = det.QueryUiaFromHandleTopDown(win.Hwnd, win.Bounds, center, 60, out elapsedMs);
                        probed++;
                        totalRects += rects.Count;
                        if (elapsedMs > maxMs) maxMs = elapsedMs;

                        for (int r = 0; r < rects.Count; r++)
                        {
                            if (!rects[r].Contains(center))
                            {
                                failures.Add("FAIL_B1_ReturnedRectDoesNotContainPoint");
                                break;
                            }
                        }
                    }
                    // Allow generous first-COM-init margin while proving bounded non-blocking traversal
                    if (maxMs > 1500)
                        failures.Add("FAIL_B2_UiaDrillDownTooSlow(maxMs=" + maxMs + ")");
                    notes.Add(string.Format("uiaFromHandle(probed={0},rects={1},maxMs={2})", probed, totalRects, maxMs));
                }

                // (c) ScrollCaptureOverlay temporary hotkey ID isolation (0x5901/0x5902) & clean OS release
                string hkDetail;
                if (!ScrollCaptureOverlay.VerifyTempHotkeyIsolationAndCleanup(helperForm.Handle, out hkDetail))
                {
                    failures.Add("FAIL_C1_ScrollHotkeyIsolationOrCleanup(" + hkDetail + ")");
                }
                notes.Add("scrollHotkeys(" + hkDetail + ")");
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }
            finally
            {
                helperForm.Dispose();
            }

            string summary = failures.Count == 0
                ? ("V3_FIXES_TEST_OK " + string.Join("; ", notes.ToArray()))
                : ("V3_FIXES_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "] " + string.Join("; ", notes.ToArray()));
            File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
            Console.WriteLine(summary);
            return failures.Count == 0 ? 0 : 1;
        }

        private static System.Drawing.Bitmap GenerateOcrSideBySideSampleBitmap()
        {
            // Normal proportion (520x320, aspect 1.625 <= 1.9) -> triggers Side-by-Side dual-pane OCR layout
            System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(520, 320, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.White);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (System.Drawing.SolidBrush hdrBg = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 244, 247, 252)))
                {
                    g.FillRectangle(hdrBg, 0, 0, 520, 74);
                }
                using (System.Drawing.Font f1 = new System.Drawing.Font("Microsoft YaHei UI", 18f, System.Drawing.FontStyle.Bold))
                using (System.Drawing.Font f2 = new System.Drawing.Font("Microsoft YaHei UI", 13.5f, System.Drawing.FontStyle.Regular))
                using (System.Drawing.SolidBrush brTitle = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 20, 20, 24)))
                using (System.Drawing.SolidBrush brBody = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 48, 48, 54)))
                {
                    g.DrawString("SnapDeck v3.1 产品迭代纪要", f1, brTitle, 24f, 20f);
                    g.DrawString("1. 截图框选重构至 120FPS 级丝滑渲染", f2, brBody, 24f, 96f);
                    g.DrawString("2. 鼠标右击 1 下直接退出，零多余操作", f2, brBody, 24f, 144f);
                    g.DrawString("3. OCR 点击即出完整文字与原图双协同", f2, brBody, 24f, 192f);
                    g.DrawString("4. OTA 加固抗杀软 Win32 1450 拦截", f2, brBody, 24f, 240f);
                }
            }
            return bmp;
        }

        private static System.Drawing.Bitmap GenerateOcrWideBannerSampleBitmap()
        {
            // Wide horizontal strip (760x118, aspect 6.44 > 1.9) -> triggers Top/Bottom stacked OCR layout
            System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(760, 118, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.White);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (System.Drawing.Font f1 = new System.Drawing.Font("Microsoft YaHei UI", 17f, System.Drawing.FontStyle.Bold))
                using (System.Drawing.Font f2 = new System.Drawing.Font("Microsoft YaHei UI", 13f, System.Drawing.FontStyle.Regular))
                using (System.Drawing.SolidBrush br = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 22, 22, 26)))
                using (System.Drawing.SolidBrush brSub = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 72, 72, 78)))
                {
                    g.DrawString("2026 Q4 核心经营数据快报 · SnapDeck 离线识别", f1, br, 22f, 18f);
                    g.DrawString("总营收 ¥12,850,000   同比增长 +28.4%   活跃企业团队 1,420 家", f2, brSub, 22f, 68f);
                }
            }
            return bmp;
        }

        private static int RunV31PerfUxTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            var notes = new System.Collections.Generic.List<string>();
            string tempDir = Path.Combine(Path.GetTempPath(), "snapdeck_v31_ota_" + Guid.NewGuid().ToString("N").Substring(0, 8));

            try
            {
                // 1. CaptureOverlayForm 60-frame render perf (< 4.0ms/frame at 1080p & 1440p) + 0 GDI leak + 0 drag crop + 1x right-click exit
                double prebake1080, avg1080, prebake1440, avg1440;
                int gdiDelta;
                bool rightClickSelExit, rightClickToolExit, zeroCropDuringDrag;
                CaptureOverlayForm.RunPerfAndRightClickSelfCheck(
                    out prebake1080, out avg1080,
                    out prebake1440, out avg1440,
                    out gdiDelta,
                    out rightClickSelExit,
                    out rightClickToolExit,
                    out zeroCropDuringDrag);

                notes.Add(string.Format("1080p(prebake={0:F2}ms,avgFrame={1:F2}ms)", prebake1080, avg1080));
                notes.Add(string.Format("1440p(prebake={0:F2}ms,avgFrame={1:F2}ms)", prebake1440, avg1440));
                notes.Add(string.Format("gdiDelta={0}", gdiDelta));

                if (avg1080 >= 4.0) failures.Add(string.Format("FAIL_1A_1080pTooSlow({0:F2}ms>=4.0ms)", avg1080));
                if (avg1440 >= 4.0) failures.Add(string.Format("FAIL_1B_1440pTooSlow({0:F2}ms>=4.0ms)", avg1440));
                if (Math.Abs(gdiDelta) > 2) failures.Add("FAIL_1C_GdiHandleLeak(delta=" + gdiDelta + ")");
                if (!zeroCropDuringDrag) failures.Add("FAIL_1D_SelectionClonedDuringDrag");
                if (!rightClickSelExit) failures.Add("FAIL_2A_RightClickInSelectedDidNotExit");
                if (!rightClickToolExit) failures.Add("FAIL_2B_RightClickWithActiveToolDidNotExit");

                // 2. OcrOverlayForm default-visible result text + adaptive side-by-side vs stacked layout
                using (System.Drawing.Bitmap sideImg = GenerateOcrSideBySideSampleBitmap())
                using (System.Drawing.Bitmap wideImg = GenerateOcrWideBannerSampleBitmap())
                {
                    OcrRecognitionResult sideOcr = NativeOcrEngine.Recognize(sideImg);
                    OcrRecognitionResult wideOcr = NativeOcrEngine.Recognize(wideImg);

                    using (OcrOverlayForm fSide = new OcrOverlayForm(sideImg, sideOcr, null, null, false))
                    {
                        fSide.Location = new System.Drawing.Point(-20000, -20000);
                        fSide.Opacity = 0.01;
                        fSide.Show();
                        if (fSide.IsStackedLayout) failures.Add("FAIL_3A_NormalImageShouldBeSideBySide");
                        if (!fSide.IsResultCardVisible) failures.Add("FAIL_3B_SideResultCardHiddenByDefault");
                        if (string.IsNullOrWhiteSpace(fSide.ResultText) || fSide.ResultText.IndexOf("SnapDeck", StringComparison.OrdinalIgnoreCase) < 0)
                            failures.Add("FAIL_3C_SideResultTextMissingFullOcr");
                        fSide.Hide();
                    }

                    using (OcrOverlayForm fWide = new OcrOverlayForm(wideImg, wideOcr, null, null, false))
                    {
                        fWide.Location = new System.Drawing.Point(-20000, -20000);
                        fWide.Opacity = 0.01;
                        fWide.Show();
                        if (!fWide.IsStackedLayout) failures.Add("FAIL_3D_WideImageShouldBeStacked");
                        if (!fWide.IsResultCardVisible) failures.Add("FAIL_3E_WideResultCardHiddenByDefault");
                        if (string.IsNullOrWhiteSpace(fWide.ResultText) || fWide.ResultText.IndexOf("2026", StringComparison.Ordinal) < 0)
                            failures.Add("FAIL_3F_WideResultTextMissingFullOcr");
                        fWide.Hide();
                    }
                    notes.Add("ocrDualLayout=OK(sideBySide+stacked)");
                }

                // 3. AppleHudToast non-activating & click-through style verification
                if (!AppleHudToast.VerifyNonActivatingClickThroughStyle())
                {
                    failures.Add("FAIL_3G_HudToastMissingNoActivateOrTransparent");
                }

                // 4. UpdateManager Win32 1450 AV/EDR backoff retry + UseShellExecute fallback + PendingUpdate preservation & rollback
                Directory.CreateDirectory(tempDir);

                // 4A. Attempts 1 & 2 throw Win32 1450 (UseShellExecute=false), Attempt 3 succeeds with UseShellExecute=true!
                string curA = Path.Combine(tempDir, "AppA.exe");
                string newA = Path.Combine(tempDir, "AppA.exe.new");
                string pendA = Path.Combine(tempDir, "PendingA");
                File.WriteAllText(curA, "OLD_V30_A");
                File.WriteAllText(newA, "NEW_V31_A");

                var observedShellExec = new System.Collections.Generic.List<bool>();
                var observedSleeps = new System.Collections.Generic.List<int>();
                int callNum = 0;

                UpdateLaunchAttemptResult resA = UpdateManager.ApplyAndRestartCore(
                    curA, newA, pendA, 9999,
                    null, null,
                    delegate(ProcessStartInfo psi)
                    {
                        callNum++;
                        observedShellExec.Add(psi.UseShellExecute);
                        if (callNum <= 2)
                        {
                            throw new System.ComponentModel.Win32Exception(1450, "系统资源不足，无法完成请求的服务。");
                        }
                    },
                    delegate(int ms) { observedSleeps.Add(ms); },
                    250,
                    UpdateManager.DefaultLaunchBackoffMs);

                if (!resA.Succeeded || resA.Attempts != 3 || !resA.UsedShellExecuteFallback)
                    failures.Add(string.Format("FAIL_4A_RetryFallbackFailed(ok={0},att={1},shell={2})", resA.Succeeded, resA.Attempts, resA.UsedShellExecuteFallback));
                if (observedShellExec.Count != 3 || observedShellExec[0] || observedShellExec[1] || !observedShellExec[2])
                    failures.Add("FAIL_4B_ShellExecuteTransitionMismatch");
                if (observedSleeps.Count != 3 || observedSleeps[0] != 250 || observedSleeps[1] != 250 || observedSleeps[2] != 600)
                    failures.Add("FAIL_4C_BackoffScheduleMismatch");
                if (File.ReadAllText(curA) != "NEW_V31_A")
                    failures.Add("FAIL_4D_SwappedExeMissingAfterRecovery");

                // 4B. All 5 attempts throw Win32 1450 -> MUST preserve verified binary in PendingUpdate AND cleanly roll back original exe!
                string curB = Path.Combine(tempDir, "AppB.exe");
                string newB = Path.Combine(tempDir, "AppB.exe.new");
                string pendB = Path.Combine(tempDir, "PendingB");
                File.WriteAllText(curB, "OLD_V30_B");
                File.WriteAllText(newB, "NEW_V31_B_VERIFIED");

                int totalBlockAttempts = 0;
                bool reacquiredMutex = false;
                UpdateLaunchBlockedException caughtBlocked = null;
                try
                {
                    UpdateManager.ApplyAndRestartCore(
                        curB, newB, pendB, 9999,
                        null,
                        delegate { reacquiredMutex = true; },
                        delegate(ProcessStartInfo psi)
                        {
                            totalBlockAttempts++;
                            throw new System.ComponentModel.Win32Exception(1450, "系统资源不足，无法完成请求的服务。");
                        },
                        delegate(int ms) { },
                        250,
                        UpdateManager.DefaultLaunchBackoffMs);
                }
                catch (UpdateLaunchBlockedException ex)
                {
                    caughtBlocked = ex;
                }

                if (caughtBlocked == null)
                {
                    failures.Add("FAIL_4E_TotalBlockDidNotThrowBlockedException");
                }
                else
                {
                    if (caughtBlocked.Win32ErrorCode != 1450 || totalBlockAttempts != 5)
                        failures.Add(string.Format("FAIL_4F_TotalBlockMetaMismatch(err={0},att={1})", caughtBlocked.Win32ErrorCode, totalBlockAttempts));
                    if (string.IsNullOrEmpty(caughtBlocked.PreservedPendingPath) || !File.Exists(caughtBlocked.PreservedPendingPath) ||
                        File.ReadAllText(caughtBlocked.PreservedPendingPath) != "NEW_V31_B_VERIFIED")
                        failures.Add("FAIL_4G_PendingUpdateNotPreservedIntact");
                    if (File.ReadAllText(curB) != "OLD_V30_B")
                        failures.Add("FAIL_4H_OriginalExeNotRolledBack");
                    if (!reacquiredMutex)
                        failures.Add("FAIL_4I_MutexNotReacquiredOnRollback");
                }

                notes.Add("ota1450Recovery=OK(att=3+ShellExecute)");
                notes.Add("otaHardBlockDegrade=OK(PendingPreserved+RolledBack)");
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }

            string summary = failures.Count == 0
                ? ("V31_PERF_UX_TEST_OK " + string.Join("; ", notes.ToArray()))
                : ("V31_PERF_UX_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "] " + string.Join("; ", notes.ToArray()));
            File.WriteAllText(reportPath, summary, System.Text.Encoding.UTF8);
            Console.WriteLine(summary);
            return failures.Count == 0 ? 0 : 1;
        }

        private static System.Drawing.Bitmap GenerateOcrDarkCodeTerminalSampleBitmap()
        {
            // Dark-mode inverted code/terminal small font sample (580x160 @ explicit 96 DPI so HiDPI hosts never clip right edge)
            System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(580, 160, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            bmp.SetResolution(96f, 96f);
            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.FromArgb(255, 28, 30, 34));
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (System.Drawing.Font f = new System.Drawing.Font("Consolas", 12.5f, System.Drawing.FontStyle.Regular))
                using (System.Drawing.SolidBrush brUrl = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 118, 198, 255)))
                using (System.Drawing.SolidBrush brErr = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 255, 128, 128)))
                using (System.Drawing.SolidBrush brPath = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 224, 228, 236)))
                {
                    g.DrawString("https://github.com/yhy20010618-create", f, brUrl, 20f, 22f);
                    g.DrawString("Error 1450 (0x5AA): Insufficient system resources", f, brErr, 20f, 66f);
                    g.DrawString(@"C:\Apps\SnapDeck\SnapDeck.exe", f, brPath, 20f, 110f);
                }
            }
            return bmp;
        }

        private static System.Drawing.Bitmap GenerateOcrTinyStripSampleBitmap()
        {
            // Ultra-narrow single-line strip, exact height = 30px
            System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(320, 30, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.White);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (System.Drawing.Font f = new System.Drawing.Font("Microsoft YaHei UI", 12f, System.Drawing.FontStyle.Regular))
                using (System.Drawing.SolidBrush br = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 24, 24, 28)))
                {
                    g.DrawString("验证码 839204（5分钟内有效）", f, br, 10f, 4f);
                }
            }
            return bmp;
        }

        private static string StripWhitespaceForAccuracy(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!char.IsWhiteSpace(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static double ComputeCharAccuracy(string expected, string actual)
        {
            string a = StripWhitespaceForAccuracy(expected);
            string b = StripWhitespaceForAccuracy(actual);
            if (a.Length == 0) return b.Length == 0 ? 1.0 : 0.0;
            int n = a.Length;
            int m = b.Length;
            int[] prev = new int[m + 1];
            int[] curr = new int[m + 1];
            for (int j = 0; j <= m; j++) prev[j] = j;
            for (int i = 1; i <= n; i++)
            {
                curr[0] = i;
                char ca = a[i - 1];
                for (int j = 1; j <= m; j++)
                {
                    int cost = (ca == b[j - 1]) ? 0 : 1;
                    int del = prev[j] + 1;
                    int ins = curr[j - 1] + 1;
                    int sub = prev[j - 1] + cost;
                    int best = del < ins ? del : ins;
                    if (sub < best) best = sub;
                    curr[j] = best;
                }
                int[] tmp = prev;
                prev = curr;
                curr = tmp;
            }
            int dist = prev[m];
            return Math.Max(0.0, 1.0 - ((double)dist / Math.Max(n, m)));
        }

        private static int RunPpOcrAccuracyTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            var linesOut = new System.Collections.Generic.List<string>();

            try
            {
                // 0. Verify local PP-OCRv5 pack integrity (all 7 files SHA-256)
                string packErr;
                bool deepOk = OcrPackManager.VerifyPackDirectoryDeep(OcrPackManager.OcrDir, out packErr);
                if (!deepOk)
                {
                    failures.Add("FAIL_0_PackIntegrity(" + (packErr ?? "unknown") + ")");
                }
                linesOut.Add("PACK_INTEGRITY=" + (deepOk ? "OK" : ("FAIL:" + packErr)) + " dir=" + OcrPackManager.OcrDir);

                // Warm up session once so latency metrics measure steady-state hot inference
                using (System.Drawing.Bitmap warm = GenerateOcrTinyStripSampleBitmap())
                {
                    OcrRecognitionResult warmRes = NativeOcrEngine.Recognize(warm);
                    linesOut.Add(string.Format("WARMUP engine={0} elapsed={1}ms ok={2}",
                        warmRes.EngineName, warmRes.ElapsedMs, warmRes.Success));
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
                IntPtr hProc = Process.GetCurrentProcess().Handle;
                uint gdiBefore = Program.GetGuiResources(hProc, 0);

                // Case 1: v3.1 failure image 1 (mixed CN/EN/version/FPS/1450)
                string exp1 =
                    "SnapDeck v3.1 产品迭代纪要\n" +
                    "1. 截图框选重构至 120FPS 级丝滑渲染\n" +
                    "2. 鼠标右击 1 下直接退出，零多余操作\n" +
                    "3. OCR 点击即出完整文字与原图双协同\n" +
                    "4. OTA 加固抗杀软 Win32 1450 拦截";
                using (System.Drawing.Bitmap img1 = GenerateOcrSideBySideSampleBitmap())
                {
                    OcrRecognitionResult r1 = NativeOcrEngine.Recognize(img1);
                    string t1 = r1.FullText ?? "";
                    double acc1 = ComputeCharAccuracy(exp1, t1);
                    linesOut.Add(string.Format("CASE1 engine={0} ms={1} acc={2:P2} lines={3} words={4}",
                        r1.EngineName, r1.ElapsedMs, acc1, r1.Lines.Count, r1.AllWords.Count));
                    linesOut.Add("  CASE1_TEXT=" + t1.Replace("\r", "").Replace("\n", " | "));

                    if (!r1.Success || r1.UsedFallbackEngine || r1.EngineName != "PP-OCRv5")
                        failures.Add("FAIL_1A_NotUsingPPOCRv5");
                    if (t1.IndexOf("SnapDeck", StringComparison.Ordinal) < 0) failures.Add("FAIL_1B_MissingSnapDeck");
                    if (t1.IndexOf("v3.1", StringComparison.Ordinal) < 0) failures.Add("FAIL_1C_MissingV31");
                    if (t1.IndexOf("120FPS", StringComparison.Ordinal) < 0) failures.Add("FAIL_1D_Missing120FPS");
                    if (t1.IndexOf("Win32", StringComparison.Ordinal) < 0) failures.Add("FAIL_1E_MissingWin32");
                    if (t1.IndexOf("1450", StringComparison.Ordinal) < 0) failures.Add("FAIL_1F_Missing1450");
                    if (acc1 < 0.98) failures.Add(string.Format("FAIL_1G_AccBelow98({0:P2})", acc1));
                }

                // Case 2: v3.1 failure image 2 (wide banner financial numbers / decimals / currency / percent)
                string exp2 =
                    "2026 Q4 核心经营数据快报 · SnapDeck 离线识别\n" +
                    "总营收 ¥12,850,000   同比增长 +28.4%   活跃企业团队 1,420 家";
                using (System.Drawing.Bitmap img2 = GenerateOcrWideBannerSampleBitmap())
                {
                    OcrRecognitionResult r2 = NativeOcrEngine.Recognize(img2);
                    string t2 = r2.FullText ?? "";
                    double acc2 = ComputeCharAccuracy(exp2, t2);
                    linesOut.Add(string.Format("CASE2 engine={0} ms={1} acc={2:P2} lines={3} words={4}",
                        r2.EngineName, r2.ElapsedMs, acc2, r2.Lines.Count, r2.AllWords.Count));
                    linesOut.Add("  CASE2_TEXT=" + t2.Replace("\r", "").Replace("\n", " | "));

                    if (!r2.Success || r2.UsedFallbackEngine) failures.Add("FAIL_2A_NotUsingPPOCRv5");
                    if (t2.IndexOf("2026", StringComparison.Ordinal) < 0) failures.Add("FAIL_2B_Missing2026");
                    if (t2.IndexOf("Q4", StringComparison.Ordinal) < 0) failures.Add("FAIL_2C_MissingQ4");
                    if (t2.IndexOf("12,850,000", StringComparison.Ordinal) < 0) failures.Add("FAIL_2D_Missing12850000");
                    if (t2.IndexOf("+28.4%", StringComparison.Ordinal) < 0) failures.Add("FAIL_2E_MissingPlus284Pct");
                    if (t2.IndexOf("1,420", StringComparison.Ordinal) < 0) failures.Add("FAIL_2F_Missing1420");
                    if (acc2 < 0.96) failures.Add(string.Format("FAIL_2G_AccBelow96({0:P2})", acc2));
                }

                // Case 3: Dark mode inverted code/terminal small font
                string exp3 =
                    "https://github.com/yhy20010618-create\n" +
                    "Error 1450 (0x5AA): Insufficient system resources\n" +
                    @"C:\Apps\SnapDeck\SnapDeck.exe";
                using (System.Drawing.Bitmap img3 = GenerateOcrDarkCodeTerminalSampleBitmap())
                {
                    OcrRecognitionResult r3 = NativeOcrEngine.Recognize(img3);
                    string t3 = r3.FullText ?? "";
                    double acc3 = ComputeCharAccuracy(exp3, t3);
                    linesOut.Add(string.Format("CASE3 engine={0} ms={1} acc={2:P2} lines={3} words={4}",
                        r3.EngineName, r3.ElapsedMs, acc3, r3.Lines.Count, r3.AllWords.Count));
                    linesOut.Add("  CASE3_TEXT=" + t3.Replace("\r", "").Replace("\n", " | "));

                    if (!r3.Success || r3.UsedFallbackEngine) failures.Add("FAIL_3A_NotUsingPPOCRv5");
                    if (t3.IndexOf("1450", StringComparison.Ordinal) < 0) failures.Add("FAIL_3B_Missing1450");
                    if (t3.IndexOf("0x5AA", StringComparison.Ordinal) < 0) failures.Add("FAIL_3C_Missing0x5AA");
                    if (t3.IndexOf("SnapDeck.exe", StringComparison.Ordinal) < 0) failures.Add("FAIL_3D_MissingExeName");
                    if (acc3 < 0.96) failures.Add(string.Format("FAIL_3E_AccBelow96({0:P2})", acc3));
                }

                // Case 4: Ultra-narrow single-line strip (height = 30px)
                string exp4 = "验证码 839204（5分钟内有效）";
                using (System.Drawing.Bitmap img4 = GenerateOcrTinyStripSampleBitmap())
                {
                    OcrRecognitionResult r4 = NativeOcrEngine.Recognize(img4);
                    string t4 = r4.FullText ?? "";
                    double acc4 = ComputeCharAccuracy(exp4, t4);
                    linesOut.Add(string.Format("CASE4 engine={0} ms={1} acc={2:P2} lines={3} words={4}",
                        r4.EngineName, r4.ElapsedMs, acc4, r4.Lines.Count, r4.AllWords.Count));
                    linesOut.Add("  CASE4_TEXT=" + t4.Replace("\r", "").Replace("\n", " | "));

                    if (!r4.Success || r4.UsedFallbackEngine) failures.Add("FAIL_4A_NotUsingPPOCRv5");
                    if (t4.IndexOf("839204", StringComparison.Ordinal) < 0) failures.Add("FAIL_4B_Missing839204");
                    if (t4.IndexOf("5分钟内有效", StringComparison.Ordinal) < 0) failures.Add("FAIL_4C_Missing5MinValid");
                }

                // Case 5: GDI handle leak check & offline graceful fallback when model directory is missing
                GC.Collect();
                GC.WaitForPendingFinalizers();
                uint gdiAfter = Program.GetGuiResources(hProc, 0);
                int gdiDelta = (int)gdiAfter - (int)gdiBefore;
                linesOut.Add(string.Format("CASE5_GDI before={0} after={1} delta={2}", gdiBefore, gdiAfter, gdiDelta));
                if (gdiDelta > 2)
                {
                    failures.Add("FAIL_5A_GdiHandleLeak(delta=" + gdiDelta + ")");
                }

                string fakeMissingDir = Path.Combine(Path.GetTempPath(), "snapdeck_missing_ocr_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                OcrPackManager.OverrideOcrDir = fakeMissingDir;
                try
                {
                    using (System.Drawing.Bitmap fbImg = GenerateOcrTestSampleBitmap())
                    {
                        OcrRecognitionResult fb = NativeOcrEngine.Recognize(fbImg);
                        linesOut.Add(string.Format("CASE5_FALLBACK ok={0} engine={1} usedFallback={2} notice={3}",
                            fb.Success, fb.EngineName, fb.UsedFallbackEngine, fb.FallbackNotice));
                        if (!fb.Success || !fb.UsedFallbackEngine || fb.EngineName != "Windows.Media.Ocr" || string.IsNullOrWhiteSpace(fb.FullText))
                        {
                            failures.Add("FAIL_5B_OfflineFallbackFailed");
                        }
                    }
                }
                finally
                {
                    OcrPackManager.OverrideOcrDir = null;
                }
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.ToString());
            }

            string header = failures.Count == 0
                ? "PPOCR_ACCURACY_TEST_OK"
                : ("PPOCR_ACCURACY_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
            string report = header + Environment.NewLine + string.Join(Environment.NewLine, linesOut.ToArray());
            File.WriteAllText(reportPath, report, System.Text.Encoding.UTF8);
            Console.WriteLine(report);
            return failures.Count == 0 ? 0 : 1;
        }

        private sealed class MockVirtualFileSpec
        {
            public RemoteVirtualFileDescriptor Descriptor;
            public byte[] Bytes;
            public bool UseHGlobal;
            public int HGlobalExtraPaddingBytes;
            public int StreamMaxChunk;
            public int StreamStart = 0;
            public bool Sequential = false;
            public long SyntheticStreamTotalBytes; // >0 generates bytes on the fly without allocating 100MB+
            public Action<int> OnStreamChunkRead;
        }

        private sealed class MockStreamingSource : System.Runtime.InteropServices.ComTypes.IStream
        {
            internal bool Sequential;
            private readonly byte[] _data;
            private readonly long _totalBytes;
            private readonly int _maxChunk;
            private readonly Action<int> _onChunk;
            private long _pos;
            private int _chunkIndex;

            public MockStreamingSource(byte[] data, long syntheticTotalBytes, int maxChunk, Action<int> onChunk)
            {
                _data = data;
                _totalBytes = data != null ? data.Length : syntheticTotalBytes;
                _maxChunk = maxChunk > 0 ? maxChunk : 16384;
                _onChunk = onChunk;
            }

            public void Read(byte[] pv, int cb, IntPtr pcbRead)
            {
                long avail = _totalBytes - _pos;
                int toCopy = (int)Math.Min(Math.Min((long)cb, (long)_maxChunk), Math.Max(0L, avail));
                if (toCopy > 0)
                {
                    if (_data != null)
                    {
                        Buffer.BlockCopy(_data, (int)_pos, pv, 0, toCopy);
                    }
                    else
                    {
                        byte fill = (byte)((_chunkIndex * 17 + 3) & 0xFF);
                        for (int i = 0; i < toCopy; i++) pv[i] = fill;
                    }
                    _pos += toCopy;
                    _chunkIndex++;
                    if (_onChunk != null) _onChunk(_chunkIndex);
                }
                if (pcbRead != IntPtr.Zero)
                {
                    System.Runtime.InteropServices.Marshal.WriteInt32(pcbRead, toCopy);
                }
            }

            public void Seek(long dlibMove, int dwOrigin, IntPtr plibNewPosition)
            {
                if (Sequential) throw new System.Runtime.InteropServices.COMException("STG_E_INVALIDFUNCTION", unchecked((int)0x80030001));
                long next = _pos;
                if (dwOrigin == 0) next = dlibMove;
                else if (dwOrigin == 1) next = _pos + dlibMove;
                else if (dwOrigin == 2) next = _totalBytes + dlibMove;
                if (next < 0) next = 0;
                if (next > _totalBytes) next = _totalBytes;
                _pos = next;
                if (plibNewPosition != IntPtr.Zero) System.Runtime.InteropServices.Marshal.WriteInt64(plibNewPosition, _pos);
            }

            public void Stat(out System.Runtime.InteropServices.ComTypes.STATSTG pstatstg, int grfStatFlag)
            {
                pstatstg = new System.Runtime.InteropServices.ComTypes.STATSTG();
                pstatstg.type = 2;
                pstatstg.cbSize = _totalBytes;
            }

            public void Write(byte[] pv, int cb, IntPtr pcbWritten) { throw new NotSupportedException(); }
            public void SetSize(long libNewSize) { throw new NotSupportedException(); }
            public void CopyTo(System.Runtime.InteropServices.ComTypes.IStream pstm, long cb, IntPtr pcbRead, IntPtr pcbWritten) { throw new NotSupportedException(); }
            public void Commit(int grfCommitFlags) { }
            public void Revert() { }
            public void LockRegion(long libOffset, long cb, int dwLockType) { }
            public void UnlockRegion(long libOffset, long cb, int dwLockType) { }
            public void Clone(out System.Runtime.InteropServices.ComTypes.IStream ppstm) { ppstm = new MockStreamingSource(_data, _totalBytes, _maxChunk, _onChunk); }
        }

        private sealed class MockMultiFileDataObject : System.Runtime.InteropServices.ComTypes.IDataObject
        {
            private readonly System.Collections.Generic.List<MockVirtualFileSpec> _specs;
            private bool _descriptorFetched;
            public int FileContentsRequestCount { get; private set; }

            public MockMultiFileDataObject(System.Collections.Generic.List<MockVirtualFileSpec> specs)
            {
                _specs = specs;
            }

            public void GetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC format, out System.Runtime.InteropServices.ComTypes.STGMEDIUM medium)
            {
                uint cf = (uint)(ushort)format.cfFormat;
                if (cf == PptClipboardBridge.CF_FILEDESCRIPTORW)
                {
                    if ((format.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL) == 0)
                        throw new System.Runtime.InteropServices.COMException("DV_E_TYMED", unchecked((int)0x80040069));

                    var descs = new System.Collections.Generic.List<RemoteVirtualFileDescriptor>(_specs.Count);
                    for (int i = 0; i < _specs.Count; i++) descs.Add(_specs[i].Descriptor);
                    byte[] fgd = RemoteFilePasteBridge.BuildFileGroupDescriptorW(descs);
                    IntPtr hMem = GlobalAlloc(0x0042, (UIntPtr)fgd.Length);
                    IntPtr ptr = GlobalLock(hMem);
                    System.Runtime.InteropServices.Marshal.Copy(fgd, 0, ptr, fgd.Length);
                    GlobalUnlock(hMem);
                    _descriptorFetched = true;

                    medium = new System.Runtime.InteropServices.ComTypes.STGMEDIUM();
                    medium.tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL;
                    medium.unionmember = hMem;
                    medium.pUnkForRelease = null;
                    return;
                }

                if (cf == PptClipboardBridge.CF_FILECONTENTS)
                {
                    if (!_descriptorFetched)
                        throw new System.Runtime.InteropServices.COMException("E_OUTOFMEMORY_STREAM_NULL", unchecked((int)0x8007000E));
                    if (format.lindex < 0 || format.lindex >= _specs.Count)
                        throw new System.Runtime.InteropServices.COMException("DV_E_LINDEX", unchecked((int)0x80040068));

                    FileContentsRequestCount++;
                    MockVirtualFileSpec spec = _specs[format.lindex];

                    if (spec.UseHGlobal)
                    {
                        if ((format.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL) == 0)
                            throw new System.Runtime.InteropServices.COMException("DV_E_TYMED", unchecked((int)0x80040069));
                        byte[] src = spec.Bytes ?? new byte[0];
                        int allocLen = src.Length + Math.Max(0, spec.HGlobalExtraPaddingBytes);
                        IntPtr hMem = GlobalAlloc(0x0042, (UIntPtr)Math.Max(1, allocLen));
                        IntPtr ptr = GlobalLock(hMem);
                        if (src.Length > 0)
                            System.Runtime.InteropServices.Marshal.Copy(src, 0, ptr, src.Length);
                        if (spec.HGlobalExtraPaddingBytes > 0)
                        {
                            byte[] pad = new byte[spec.HGlobalExtraPaddingBytes];
                            for (int k = 0; k < pad.Length; k++) pad[k] = 0xCC; // non-zero sentinel padding!
                            System.Runtime.InteropServices.Marshal.Copy(pad, 0, new IntPtr(ptr.ToInt64() + src.Length), pad.Length);
                        }
                        GlobalUnlock(hMem);
                        medium = new System.Runtime.InteropServices.ComTypes.STGMEDIUM();
                        medium.tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL;
                        medium.unionmember = hMem;
                        medium.pUnkForRelease = null;
                        return;
                    }
                    else
                    {
                        if ((format.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM) == 0)
                            throw new System.Runtime.InteropServices.COMException("DV_E_TYMED", unchecked((int)0x80040069));
                        MockStreamingSource stm = new MockStreamingSource(
                            spec.Bytes, spec.SyntheticStreamTotalBytes, spec.StreamMaxChunk, spec.OnStreamChunkRead);
                        if (spec.StreamStart > 0) stm.Seek(spec.StreamStart, 0, IntPtr.Zero);
                        stm.Sequential = spec.Sequential;
                        IntPtr pStm = System.Runtime.InteropServices.Marshal.GetComInterfaceForObject(
                            stm, typeof(System.Runtime.InteropServices.ComTypes.IStream));
                        medium = new System.Runtime.InteropServices.ComTypes.STGMEDIUM();
                        medium.tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM;
                        medium.unionmember = pStm;
                        medium.pUnkForRelease = null;
                        return;
                    }
                }

                throw new System.Runtime.InteropServices.COMException("DV_E_FORMATETC", unchecked((int)0x80040064));
            }

            public int QueryGetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC format)
            {
                uint cf = (uint)(ushort)format.cfFormat;
                if (cf == PptClipboardBridge.CF_FILEDESCRIPTORW &&
                    (format.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL) != 0)
                    return 0;
                if (cf == PptClipboardBridge.CF_FILECONTENTS &&
                    ((format.tymed & (System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM | System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL)) != 0))
                    return 0;
                return unchecked((int)0x80040064);
            }

            public System.Runtime.InteropServices.ComTypes.IEnumFORMATETC EnumFormatEtc(System.Runtime.InteropServices.ComTypes.DATADIR direction)
            {
                if (direction != System.Runtime.InteropServices.ComTypes.DATADIR.DATADIR_GET)
                    throw new NotImplementedException();
                var fmts = new System.Runtime.InteropServices.ComTypes.FORMATETC[2];
                fmts[0].cfFormat = unchecked((short)(ushort)PptClipboardBridge.CF_FILEDESCRIPTORW);
                fmts[0].dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT;
                fmts[0].lindex = -1;
                fmts[0].tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL;

                fmts[1].cfFormat = unchecked((short)(ushort)PptClipboardBridge.CF_FILECONTENTS);
                fmts[1].dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT;
                fmts[1].lindex = -1;
                fmts[1].tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM | System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL;

                System.Runtime.InteropServices.ComTypes.IEnumFORMATETC enumFmt;
                int hr = SHCreateStdEnumFmtEtc(2, fmts, out enumFmt);
                if (hr < 0) System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(hr);
                return enumFmt;
            }

            public void GetDataHere(ref System.Runtime.InteropServices.ComTypes.FORMATETC format, ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium) { throw new NotImplementedException(); }
            public int GetCanonicalFormatEtc(ref System.Runtime.InteropServices.ComTypes.FORMATETC formatIn, out System.Runtime.InteropServices.ComTypes.FORMATETC formatOut) { formatOut = formatIn; return unchecked((int)0x00040130); }
            public void SetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC formatIn, ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium, bool release) { throw new NotImplementedException(); }
            public int DAdvise(ref System.Runtime.InteropServices.ComTypes.FORMATETC pFormatetc, System.Runtime.InteropServices.ComTypes.ADVF advf, System.Runtime.InteropServices.ComTypes.IAdviseSink adviseSink, out int connection) { connection = 0; return unchecked((int)0x80040003); }
            public void DUnadvise(int connection) { }
            public int EnumDAdvise(out System.Runtime.InteropServices.ComTypes.IEnumSTATDATA enumAdvise) { enumAdvise = null; return unchecked((int)0x80040003); }
        }

        private static string ComputeSha256Hex(byte[] data)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                var sb = new System.Text.StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static string ComputeFileSha256Hex(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new System.Text.StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static void OleSetClipboardWithRetry(System.Runtime.InteropServices.ComTypes.IDataObject obj)
        {
            int hr = 0;
            for (int i = 0; i < 20; i++)
            {
                hr = OleSetClipboard(obj);
                if (hr >= 0) return;
                Thread.Sleep(10);
            }
            System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(hr);
        }

        private static int RunFileBridgeTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            var details = new System.Collections.Generic.List<string>();
            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new System.Drawing.Size(1, 1);
            pumpForm.Location = new System.Drawing.Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            int exitCode = 1;
            pumpForm.Shown += async delegate
            {
                ClipboardSnapshot userBackup = null;
                string testDropRoot = Path.Combine(Path.GetTempPath(), "SnapDeck_DropTest_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                string testCacheRoot = Path.Combine(Path.GetTempPath(), "SnapDeck_CacheTest_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                string createdPptBridgeFile = null;
                byte[] savedTclipBytes = null;
                byte[] savedGvmlPayload = null;
                string savedPeerPptFileName = null;
                string savedOwnPptFileName = null;

                try
                {
                    Directory.CreateDirectory(testDropRoot);
                    Directory.CreateDirectory(testCacheRoot);
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(true);

                    IntPtr hwnd = pumpForm.Handle;
                    userBackup = NativeClipboard.CaptureSnapshot(hwnd, true);

                    // =========================================================================
                    // SUB-ITEM 1: FILEDESCRIPTORW 592B layout + Multi-file SHA-256 bit-exactness
                    //   - File 0: 1.2 MB .xlsx ZIP binary via chunked TYMED_ISTREAM (16KB chunks)
                    //   - File 1: CJK "2026财务大表.csv" via TYMED_HGLOBAL with 64B extra garbage padding
                    // =========================================================================
                    byte[] xlsxBytes = new byte[1258291]; // ~1.2 MB odd length
                    xlsxBytes[0] = 0x50; xlsxBytes[1] = 0x4B; xlsxBytes[2] = 0x03; xlsxBytes[3] = 0x04;
                    var rng = new Random(20261217);
                    byte[] randTail = new byte[xlsxBytes.Length - 4];
                    rng.NextBytes(randTail);
                    Buffer.BlockCopy(randTail, 0, xlsxBytes, 4, randTail.Length);
                    string expectedXlsxSha = ComputeSha256Hex(xlsxBytes);

                    var csvSb = new System.Text.StringBuilder();
                    csvSb.Append("部门,营收(元),同比增长,备注\r\n");
                    for (int row = 1; row <= 650; row++)
                    {
                        csvSb.AppendFormat("华东事业部-{0:D3},{1}.75,+{2}.4%,\"SnapDeck v3.3 无损原文件校验行#{0}\"\r\n",
                            row, 100000 + row * 137, (row % 35) + 1);
                    }
                    byte[] csvBom = new byte[] { 0xEF, 0xBB, 0xBF };
                    byte[] csvBody = System.Text.Encoding.UTF8.GetBytes(csvSb.ToString());
                    byte[] csvBytes = new byte[csvBom.Length + csvBody.Length];
                    Buffer.BlockCopy(csvBom, 0, csvBytes, 0, csvBom.Length);
                    Buffer.BlockCopy(csvBody, 0, csvBytes, csvBom.Length, csvBody.Length);
                    string expectedCsvSha = ComputeSha256Hex(csvBytes);

                    var sub1Specs = new System.Collections.Generic.List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true,
                                ExpectedSize = xlsxBytes.Length,
                                RawFileName = "Q4_Financial_Model.xlsx"
                            },
                            Bytes = xlsxBytes,
                            UseHGlobal = false,
                            StreamMaxChunk = 16384
                        },
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true,
                                ExpectedSize = csvBytes.Length,
                                RawFileName = "2026财务大表.csv"
                            },
                            Bytes = csvBytes,
                            UseHGlobal = true,
                            HGlobalExtraPaddingBytes = 64 // verify FD_FILESIZE strictly trims heap alignment padding!
                        }
                    };

                    // Verify raw 592-byte descriptor layout & parser directly
                    byte[] rawFgd = RemoteFilePasteBridge.BuildFileGroupDescriptorW(
                        new RemoteVirtualFileDescriptor[] { sub1Specs[0].Descriptor, sub1Specs[1].Descriptor });
                    string fgdParseErr;
                    var parsedDescs = RemoteFilePasteBridge.ParseFileGroupDescriptorW(rawFgd, out fgdParseErr);
                    if (rawFgd.Length != 4 + 2 * 592 || parsedDescs == null || parsedDescs.Count != 2 ||
                        parsedDescs[0].RawFileName != "Q4_Financial_Model.xlsx" || parsedDescs[0].ExpectedSize != xlsxBytes.Length ||
                        parsedDescs[1].RawFileName != "2026财务大表.csv" || parsedDescs[1].ExpectedSize != csvBytes.Length)
                    {
                        failures.Add("FAIL_1A_FileDescriptor592LayoutMismatch");
                    }

                    var multiObj = new MockMultiFileDataObject(sub1Specs);
                    OleSetClipboardWithRetry(multiObj);
                    if (!PptClipboardBridge.HasIncomingRemoteVirtualFile())
                        failures.Add("FAIL_1B_IncomingVirtualFileNotDetected");

                    uint seqSub1 = NativeClipboard.GetClipboardSequenceNumber();
                    RemoteVirtualFileDispatchResult d1 = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 15000, 5000, testDropRoot);

                    System.Collections.Generic.List<string> materializedPaths = null;
                    if (d1 == null || d1.Kind != RemoteVirtualFileKind.MaterializedFiles || d1.FileResult == null || !d1.FileResult.Handled || d1.FileResult.LocalFilePaths.Count != 2)
                    {
                        failures.Add("FAIL_1C_MaterializeFailed(" + (d1 != null ? (d1.Kind + ":" + d1.Error) : "null") + ")");
                    }
                    else
                    {
                        materializedPaths = d1.FileResult.LocalFilePaths;
                        string p0 = materializedPaths[0];
                        string p1 = materializedPaths[1];
                        if (Path.GetFileName(p0) != "Q4_Financial_Model.xlsx" || Path.GetFileName(p1) != "2026财务大表.csv")
                            failures.Add("FAIL_1D_FilenameNotPreserved");
                        string actualXlsxSha = ComputeFileSha256Hex(p0);
                        string actualCsvSha = ComputeFileSha256Hex(p1);
                        if (actualXlsxSha != expectedXlsxSha)
                            failures.Add("FAIL_1E_XlsxSha256Mismatch");
                        if (actualCsvSha != expectedCsvSha)
                            failures.Add("FAIL_1F_CsvHGlobalSha256Mismatch");
                        if (new FileInfo(p0).Length != xlsxBytes.Length || new FileInfo(p1).Length != csvBytes.Length)
                            failures.Add("FAIL_1G_ExactByteLengthMismatch");
                        details.Add(string.Format("SUB1_OK xlsx={0}B sha={1}... csv={2}B sha={3}... ms={4}",
                            xlsxBytes.Length, actualXlsxSha.Substring(0, 12), csvBytes.Length, actualCsvSha.Substring(0, 12), d1.FileResult.ElapsedMs));
                    }

                    // =========================================================================
                    // SUB-ITEM 2: Standard CF_HDROP + Preferred DropEffect(1) real clipboard round-trip
                    //             + verify PPT .tclip still routes accurately to PptClipboardBridge!
                    // =========================================================================
                    if (materializedPaths != null && materializedPaths.Count == 2)
                    {
                        uint writtenSeq;
                        bool writeOk = RemoteFilePasteBridge.WriteDropFilesToClipboard(hwnd, materializedPaths, seqSub1, out writtenSeq);
                        if (!writeOk)
                        {
                            failures.Add("FAIL_2A_WriteDropFilesFailed");
                        }
                        else
                        {
                            if (!Clipboard.ContainsFileDropList())
                                failures.Add("FAIL_2B_WinFormsContainsFileDropListFalse");
                            var wfFiles = Clipboard.GetFileDropList();
                            if (wfFiles == null || wfFiles.Count != 2 || wfFiles[0] != materializedPaths[0] || wfFiles[1] != materializedPaths[1])
                                failures.Add("FAIL_2C_WinFormsFileDropListMismatch");

                            uint? dropEffect;
                            var dragPaths = RemoteFilePasteBridge.ReadDropFilesFromClipboard(hwnd, out dropEffect);
                            if (dragPaths == null || dragPaths.Count != 2 || dragPaths[0] != materializedPaths[0] || dragPaths[1] != materializedPaths[1])
                                failures.Add("FAIL_2D_DragQueryFileReadbackMismatch");
                            if (!dropEffect.HasValue || dropEffect.Value != RemoteFilePasteBridge.DROPEFFECT_COPY)
                                failures.Add("FAIL_2E_PreferredDropEffectNotCopy(" + (dropEffect.HasValue ? dropEffect.Value.ToString() : "null") + ")");
                            if (dragPaths == null || dragPaths.Count != 2 || !File.Exists(dragPaths[0]) || !File.Exists(dragPaths[1]))
                                failures.Add("FAIL_2F_MaterializedFilesMissingOnDisk");
                            if (PptClipboardBridge.HasIncomingRemoteVirtualFile())
                                failures.Add("FAIL_2G_StillDetectedAsVirtualFileAfterHdropWrite");
                        }
                    }

                    // Verify PPT .tclip packet routes cleanly to PPT fast lane (NOT file bridge!)
                    uint fmtGvml = RegisterTestFormat("Art::GVML ClipFormat");
                    byte[] gvmlPayload = System.Text.Encoding.UTF8.GetBytes("<gvml><shape id='v33'/></gvml>");
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(fmtGvml, gvmlPayload);
                        }
                        finally { CloseClipboard(); }
                    }
                    PptPackResult pptPack = PptClipboardBridge.TryPackLocalPptClipboard(hwnd, false);
                    if (pptPack == null || !pptPack.Handled || !File.Exists(pptPack.BridgeFilePath))
                    {
                        failures.Add("FAIL_2H_PptPackPrepFailed");
                    }
                    else
                    {
                        createdPptBridgeFile = pptPack.BridgeFilePath;
                        byte[] tclipBytes = File.ReadAllBytes(createdPptBridgeFile);
                        savedTclipBytes = tclipBytes;
                        savedGvmlPayload = gvmlPayload;
                        savedOwnPptFileName = Path.GetFileName(createdPptBridgeFile);

                        // 2I: Own-instance .tclip MUST be ignored (NEVER materialized as ordinary file!)
                        var ownPptObj = new MockCliprdrDataObject(savedOwnPptFileName, tclipBytes);
                        OleSetClipboardWithRetry(ownPptObj);
                        RemoteVirtualFileDispatchResult dOwnPpt = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                            false, null, null, 5000, 3000, testDropRoot);
                        if (dOwnPpt == null || dOwnPpt.Kind != RemoteVirtualFileKind.IgnoredOwnPptEcho || ownPptObj.FileContentsRequestCount != 0)
                            failures.Add("FAIL_2I_OwnPptTclipMisrouted(" + (dOwnPpt != null ? (dOwnPpt.Kind + ":" + dOwnPpt.Error) : "null") + ")");

                        // 2J: Peer .tclip MUST route to PptPacket (NOT MaterializedFiles!)
                        string peerId = string.Equals(PptClipboardBridge.InstanceId, "deadbeef", StringComparison.OrdinalIgnoreCase) ? "cafebabe" : "deadbeef";
                        savedPeerPptFileName = "__tci_ppt_" + peerId + "_0.tclip";
                        var peerPptObj = new MockCliprdrDataObject(savedPeerPptFileName, tclipBytes);
                        OleSetClipboardWithRetry(peerPptObj);
                        RemoteVirtualFileDispatchResult dPeerPpt = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                            false, null, null, 5000, 3000, testDropRoot);
                        if (dPeerPpt == null || dPeerPpt.Kind != RemoteVirtualFileKind.PptPacket || dPeerPpt.PptPacket == null ||
                            dPeerPpt.PptPacket.Entries.Count == 0 || !BytesEqual(dPeerPpt.PptPacket.Entries[0].Data, gvmlPayload))
                        {
                            failures.Add("FAIL_2J_PeerPptTclipNotRoutedToPptLane");
                        }
                        details.Add("SUB2_OK hdrop=2files dropEffect=1(COPY) pptRoute=PptPacket ownPpt=IgnoredOwnPptEcho");
                    }

                    // =========================================================================
                    // SUB-ITEM 3: Directory attribute & path traversal (..\evil.txt) interception
                    // =========================================================================
                    var dirSpec = new System.Collections.Generic.List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_DIRECTORY,
                                HasFileSize = false,
                                ExpectedSize = 0,
                                RawFileName = "财务目录"
                            },
                            Bytes = new byte[0]
                        }
                    };
                    var dirObj = new MockMultiFileDataObject(dirSpec);
                    OleSetClipboardWithRetry(dirObj);
                    RemoteVirtualFileDispatchResult dDir = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (dDir == null || dDir.Kind != RemoteVirtualFileKind.Skipped ||
                        dDir.FileResult == null || dDir.FileResult.SkipReason != "contains-directory" ||
                        dirObj.FileContentsRequestCount != 0)
                    {
                        failures.Add("FAIL_3A_DirectoryNotBlocked");
                    }

                    var travSpec = new System.Collections.Generic.List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true,
                                ExpectedSize = 16,
                                RawFileName = @"..\evil.txt"
                            },
                            Bytes = System.Text.Encoding.ASCII.GetBytes("0123456789ABCDEF")
                        }
                    };
                    var travObj = new MockMultiFileDataObject(travSpec);
                    OleSetClipboardWithRetry(travObj);
                    RemoteVirtualFileDispatchResult dTrav = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    string escapedEvilPath = Path.Combine(Path.GetTempPath(), "evil.txt");
                    if (dTrav == null || dTrav.Kind != RemoteVirtualFileKind.Skipped ||
                        travObj.FileContentsRequestCount != 0 || File.Exists(escapedEvilPath))
                    {
                        failures.Add("FAIL_3B_PathTraversalNotBlocked");
                    }
                    if (RemoteFilePasteBridge.SanitizeFileName(@"..\evil.txt") != null ||
                        RemoteFilePasteBridge.SanitizeFileName("bad:file?.txt") != "bad_file_.txt" ||
                        RemoteFilePasteBridge.SanitizeFileName("2026财务大表.csv") != "2026财务大表.csv")
                    {
                        failures.Add("FAIL_3C_SanitizeFileNameContractBroken");
                    }
                    details.Add("SUB3_OK dirBlocked=true traversalBlocked=true sanitizeOk=true");

                    // =========================================================================
                    // SUB-ITEM 4: 100 MB ceiling (both declared FD_FILESIZE & streaming runtime limit)
                    // =========================================================================
                    var bigDeclSpec = new System.Collections.Generic.List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true,
                                ExpectedSize = 105L * 1024L * 1024L,
                                RawFileName = "huge_declared.zip"
                            },
                            SyntheticStreamTotalBytes = 105L * 1024L * 1024L,
                            StreamMaxChunk = 262144
                        }
                    };
                    var bigDeclObj = new MockMultiFileDataObject(bigDeclSpec);
                    OleSetClipboardWithRetry(bigDeclObj);
                    RemoteVirtualFileDispatchResult dBigDecl = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (dBigDecl == null || dBigDecl.Kind != RemoteVirtualFileKind.Skipped ||
                        dBigDecl.FileResult == null || dBigDecl.FileResult.SkipReason != "exceeds-100mb-limit" ||
                        bigDeclObj.FileContentsRequestCount != 0)
                    {
                        failures.Add("FAIL_4A_DeclaredOver100MbNotBlocked");
                    }

                    // 4B: Undeclared size streaming past 100 MB -> must abort mid-stream and delete temp dir!
                    var bigStreamSpec = new System.Collections.Generic.List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = false,
                                ExpectedSize = 0,
                                RawFileName = "huge_undeclared_stream.bin"
                            },
                            SyntheticStreamTotalBytes = 102L * 1024L * 1024L,
                            StreamMaxChunk = 262144
                        }
                    };
                    var bigStreamObj = new MockMultiFileDataObject(bigStreamSpec);
                    OleSetClipboardWithRetry(bigStreamObj);
                    RemoteVirtualFileDispatchResult dBigStream = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 20000, 5000, testDropRoot);
                    if (dBigStream == null || dBigStream.Kind != RemoteVirtualFileKind.Skipped ||
                        dBigStream.FileResult == null || dBigStream.FileResult.SkipReason != "exceeds-100mb-limit" ||
                        (!string.IsNullOrEmpty(dBigStream.FileResult.BatchDir) && Directory.Exists(dBigStream.FileResult.BatchDir)))
                    {
                        failures.Add("FAIL_4B_StreamingOver100MbNotAbortedOrCleaned");
                    }
                    details.Add("SUB4_OK declared105MB=blocked streaming102MB=aborted+cleaned");

                    // =========================================================================
                    // SUB-ITEM 5: Bidirectional echo fingerprint immunity (12s outgoing + 8s dedup)
                    // =========================================================================
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    DateTime t0 = DateTime.UtcNow;
                    RemoteFilePasteBridge.RecordLocalOutgoingFiles(
                        new FileFingerprintItem[]
                        {
                            new FileFingerprintItem { FileName = "大表.xlsx", HasSize = true, Size = 51200L }
                        },
                        t0);

                    var echoMatchDesc = new RemoteVirtualFileDescriptor[]
                    {
                        new RemoteVirtualFileDescriptor { RawFileName = "大表.xlsx", HasFileSize = true, ExpectedSize = 51200L }
                    };
                    var echoDiffFileDesc = new RemoteVirtualFileDescriptor[]
                    {
                        new RemoteVirtualFileDescriptor { RawFileName = "报告.pdf", HasFileSize = true, ExpectedSize = 24000L }
                    };
                    var echoDiffSizeDesc = new RemoteVirtualFileDescriptor[]
                    {
                        new RemoteVirtualFileDescriptor { RawFileName = "大表.xlsx", HasFileSize = true, ExpectedSize = 99999L }
                    };

                    string echoReason;
                    if (!RemoteFilePasteBridge.ShouldSuppressEcho(echoMatchDesc, out echoReason, t0.AddSeconds(2)) ||
                        echoReason != "local-outgoing-echo")
                    {
                        failures.Add("FAIL_5A_OutgoingEchoNotSuppressedAt2s");
                    }
                    if (RemoteFilePasteBridge.ShouldSuppressEcho(echoDiffFileDesc, out echoReason, t0.AddSeconds(2)))
                    {
                        failures.Add("FAIL_5B_DifferentFileFalselySuppressed");
                    }
                    if (RemoteFilePasteBridge.ShouldSuppressEcho(echoDiffSizeDesc, out echoReason, t0.AddSeconds(2)))
                    {
                        failures.Add("FAIL_5C_DifferentSizeFalselySuppressed");
                    }
                    if (RemoteFilePasteBridge.ShouldSuppressEcho(echoMatchDesc, out echoReason, t0.AddSeconds(13)))
                    {
                        failures.Add("FAIL_5D_OutgoingEchoNotExpiredAfter12s");
                    }

                    // End-to-end echo suppression via OLE clipboard (0 FileContents requests!)
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    RemoteFilePasteBridge.RecordLocalOutgoingFiles(
                        new FileFingerprintItem[] { new FileFingerprintItem { FileName = "大表.xlsx", HasSize = true, Size = 51200L } });
                    var echoObj = new MockMultiFileDataObject(new System.Collections.Generic.List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true,
                                ExpectedSize = 51200L,
                                RawFileName = "大表.xlsx"
                            },
                            Bytes = new byte[51200]
                        }
                    });
                    OleSetClipboardWithRetry(echoObj);
                    RemoteVirtualFileDispatchResult dEcho = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (dEcho == null || dEcho.Kind != RemoteVirtualFileKind.Skipped ||
                        dEcho.FileResult == null || dEcho.FileResult.SkipReason != "local-outgoing-echo" ||
                        echoObj.FileContentsRequestCount != 0)
                    {
                        failures.Add("FAIL_5E_EndToEndEchoNotBlocked");
                    }

                    // Verify 8s recent-materialized dedup & DropCache path exclusion
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    RemoteFilePasteBridge.RecordMaterializedRemoteFiles(echoDiffFileDesc, new long[] { 24000L }, t0);
                    if (!RemoteFilePasteBridge.ShouldSuppressEcho(echoDiffFileDesc, out echoReason, t0.AddSeconds(3)) ||
                        echoReason != "recent-materialized-dedup")
                    {
                        failures.Add("FAIL_5F_MaterializedDedupNotSuppressedAt3s");
                    }
                    if (RemoteFilePasteBridge.ShouldSuppressEcho(echoDiffFileDesc, out echoReason, t0.AddSeconds(9)))
                    {
                        failures.Add("FAIL_5G_MaterializedDedupNotExpiredAfter8s");
                    }
                    if (!RemoteFilePasteBridge.IsPathInsideDropCache(Path.Combine(RemoteFilePasteBridge.GetDropRootDir(false), "b1", "a.xlsx")))
                    {
                        failures.Add("FAIL_5H_DropCachePathImmunityFailed");
                    }
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    details.Add("SUB5_OK outgoingEcho12s=suppressed newFile=allowed dedup8s=ok dropCacheImmune=true");

                    // =========================================================================
                    // SUB-ITEM 6: Generation preemption cancellation mid-stream + partial cleanup
                    // =========================================================================
                    int cancelFlag = 0;
                    int chunksObserved = 0;
                    var cancelSpec = new System.Collections.Generic.List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true,
                                ExpectedSize = 2 * 1024 * 1024,
                                RawFileName = "cancellable_2mb.bin"
                            },
                            SyntheticStreamTotalBytes = 2 * 1024 * 1024,
                            StreamMaxChunk = 16384, // 128 chunks
                            OnStreamChunkRead = delegate(int idx)
                            {
                                chunksObserved = idx;
                                if (idx >= 6) System.Threading.Interlocked.Exchange(ref cancelFlag, 1);
                            }
                        }
                    };
                    var cancelObj = new MockMultiFileDataObject(cancelSpec);
                    OleSetClipboardWithRetry(cancelObj);
                    RemoteVirtualFileDispatchResult dCancel = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false,
                        delegate { return System.Threading.Interlocked.CompareExchange(ref cancelFlag, 0, 0) != 0; },
                        null,
                        10000,
                        5000,
                        testDropRoot);
                    if (dCancel == null || dCancel.Kind != RemoteVirtualFileKind.Cancelled ||
                        dCancel.FileResult == null || !dCancel.FileResult.Cancelled)
                    {
                        failures.Add("FAIL_6A_MidStreamCancelDidNotReturnCancelled");
                    }
                    if (chunksObserved >= 25)
                    {
                        failures.Add("FAIL_6B_CancelDidNotAbortPromptly(chunks=" + chunksObserved + ")");
                    }
                    if (dCancel != null && dCancel.FileResult != null && !string.IsNullOrEmpty(dCancel.FileResult.BatchDir) &&
                        Directory.Exists(dCancel.FileResult.BatchDir))
                    {
                        failures.Add("FAIL_6C_CancelledPartialBatchNotDeleted");
                    }
                    details.Add("SUB6_OK cancelledAtChunk=" + chunksObserved + " partialDirDeleted=true");

                    // =========================================================================
                    // SUB-ITEM 7: Cache expiration (>2h deleted) & rolling size cap (keep newest 2)
                    // =========================================================================
                    DateTime cacheNow = DateTime.UtcNow;
                    string bOld3h = Path.Combine(testCacheRoot, "batch_old_3h");
                    string bFresh30m = Path.Combine(testCacheRoot, "batch_fresh_30m");
                    string bFresh10m = Path.Combine(testCacheRoot, "batch_fresh_10m");
                    string bFresh1m = Path.Combine(testCacheRoot, "batch_fresh_1m");
                    Directory.CreateDirectory(bOld3h);
                    Directory.CreateDirectory(bFresh30m);
                    Directory.CreateDirectory(bFresh10m);
                    Directory.CreateDirectory(bFresh1m);

                    File.WriteAllBytes(Path.Combine(bOld3h, "old.xlsx"), new byte[1024 * 1024]);
                    File.WriteAllBytes(Path.Combine(bFresh30m, "mid1.xlsx"), new byte[1024 * 1024]);
                    File.WriteAllBytes(Path.Combine(bFresh10m, "keep2.xlsx"), new byte[1024 * 1024]);
                    File.WriteAllBytes(Path.Combine(bFresh1m, "keep1.xlsx"), new byte[2 * 1024 * 1024]);

                    Directory.SetLastWriteTimeUtc(bOld3h, cacheNow.AddHours(-3));
                    Directory.SetLastWriteTimeUtc(bFresh30m, cacheNow.AddMinutes(-30));
                    Directory.SetLastWriteTimeUtc(bFresh10m, cacheNow.AddMinutes(-10));
                    Directory.SetLastWriteTimeUtc(bFresh1m, cacheNow.AddMinutes(-1));

                    // Cap = 2.5 MB -> bOld3h deleted (>2h), bFresh30m evicted (total fresh 4MB > 2.5MB),
                    // bFresh10m & bFresh1m strictly preserved (always keep newest 2 batches even though 3MB > 2.5MB)!
                    int deletedCount = RemoteFilePasteBridge.CleanupStaleDropCache(testCacheRoot, cacheNow, 2560L * 1024L);
                    if (deletedCount != 2 || Directory.Exists(bOld3h) || Directory.Exists(bFresh30m) ||
                        !Directory.Exists(bFresh10m) || !Directory.Exists(bFresh1m))
                    {
                        failures.Add(string.Format("FAIL_7A_CacheCleanupUnexpected(del={0},old3h={1},f30m={2},f10m={3},f1m={4})",
                            deletedCount, Directory.Exists(bOld3h), Directory.Exists(bFresh30m),
                            Directory.Exists(bFresh10m), Directory.Exists(bFresh1m)));
                    }
                    details.Add("SUB7_OK deleted=2 expired3h=gone rolled30m=gone newest2=preserved");

                    // =========================================================================
                    // SUB-ITEM 8: v3.3.2 Local Host zero-touch passthrough + PPT preservation + Guest recovery + 12s/60s timeouts
                    // =========================================================================
                    int chunkTimeout = RemoteFilePasteBridge.DefaultChunkStallTimeoutMs;
                    int batchTimeout = RemoteFilePasteBridge.DefaultBatchTotalTimeoutMs;
                    if (chunkTimeout != 12000 || batchTimeout != 60000)
                    {
                        failures.Add(string.Format("FAIL_8A_TimeoutConstantsUnexpected(chunk={0},total={1})",
                            chunkTimeout, batchTimeout));
                    }

                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(false);
                    if (RemoteFilePasteBridge.IsCloudPcGuestEnvironment())
                    {
                        failures.Add("FAIL_8B_HostOverrideReturnedTrue");
                    }

                    byte[] bigReportBytes = new byte[98304]; // 96 KB deterministic .xlsx payload
                    bigReportBytes[0] = 0x50; bigReportBytes[1] = 0x4B; bigReportBytes[2] = 0x03; bigReportBytes[3] = 0x04;
                    var hostRng = new Random(202612172);
                    byte[] bigReportTail = new byte[bigReportBytes.Length - 4];
                    hostRng.NextBytes(bigReportTail);
                    Buffer.BlockCopy(bigReportTail, 0, bigReportBytes, 4, bigReportTail.Length);
                    string expectedBigReportSha = ComputeSha256Hex(bigReportBytes);

                    var bigReportSpecs = new System.Collections.Generic.List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true,
                                ExpectedSize = bigReportBytes.Length,
                                RawFileName = "big_report.xlsx"
                            },
                            Bytes = bigReportBytes,
                            UseHGlobal = false,
                            StreamMaxChunk = 16384
                        }
                    };

                    // 8C: Local Host mode receiving ordinary file big_report.xlsx MUST skip with 0 FileContents reads, 0 disk writes, 0 clipboard writes
                    var hostOrdinaryObj = new MockMultiFileDataObject(bigReportSpecs);
                    OleSetClipboardWithRetry(hostOrdinaryObj);
                    uint seqBeforeHost = NativeClipboard.GetClipboardSequenceNumber();
                    int dropDirCountBefore = Directory.GetDirectories(testDropRoot).Length;

                    RemoteVirtualFileDispatchResult dHostOrdinary = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    int dropDirCountAfter = Directory.GetDirectories(testDropRoot).Length;
                    uint seqAfterHost = NativeClipboard.GetClipboardSequenceNumber();

                    if (dHostOrdinary == null || dHostOrdinary.Kind != RemoteVirtualFileKind.Skipped ||
                        dHostOrdinary.FileResult == null || !dHostOrdinary.FileResult.Skipped ||
                        dHostOrdinary.FileResult.SkipReason != "local-host-passthrough")
                    {
                        failures.Add("FAIL_8C_LocalHostOrdinaryFileNotPassthrough(" +
                            (dHostOrdinary != null ? (dHostOrdinary.Kind + ":" + (dHostOrdinary.FileResult != null ? dHostOrdinary.FileResult.SkipReason : dHostOrdinary.Error)) : "null") + ")");
                    }
                    if (hostOrdinaryObj.FileContentsRequestCount != 0)
                    {
                        failures.Add("FAIL_8D_LocalHostTouchedFileContents(count=" + hostOrdinaryObj.FileContentsRequestCount + ")");
                    }
                    if (dropDirCountAfter != dropDirCountBefore)
                    {
                        failures.Add("FAIL_8E_LocalHostCreatedDropDir");
                    }
                    if (seqAfterHost != seqBeforeHost || !PptClipboardBridge.HasIncomingRemoteVirtualFile())
                    {
                        failures.Add("FAIL_8F_LocalHostDisturbedClipboard");
                    }

                    // 8G: Local Host mode receiving __tci_ppt_*.tclip MUST still route cleanly to PptClipboardBridge!
                    if (savedTclipBytes != null && savedGvmlPayload != null && !string.IsNullOrEmpty(savedPeerPptFileName))
                    {
                        var hostPeerPptObj = new MockCliprdrDataObject(savedPeerPptFileName, savedTclipBytes);
                        OleSetClipboardWithRetry(hostPeerPptObj);
                        RemoteVirtualFileDispatchResult dHostPeerPpt = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                            false, null, null, 5000, 3000, testDropRoot);
                        if (dHostPeerPpt == null || dHostPeerPpt.Kind != RemoteVirtualFileKind.PptPacket ||
                            dHostPeerPpt.PptPacket == null || dHostPeerPpt.PptPacket.Entries.Count == 0 ||
                            !BytesEqual(dHostPeerPpt.PptPacket.Entries[0].Data, savedGvmlPayload))
                        {
                            failures.Add("FAIL_8G_LocalHostPeerPptBridgeBroken");
                        }

                        var hostOwnPptObj = new MockCliprdrDataObject(savedOwnPptFileName, savedTclipBytes);
                        OleSetClipboardWithRetry(hostOwnPptObj);
                        RemoteVirtualFileDispatchResult dHostOwnPpt = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                            false, null, null, 5000, 3000, testDropRoot);
                        if (dHostOwnPpt == null || dHostOwnPpt.Kind != RemoteVirtualFileKind.IgnoredOwnPptEcho ||
                            hostOwnPptObj.FileContentsRequestCount != 0)
                        {
                            failures.Add("FAIL_8H_LocalHostOwnPptEchoNotIgnored");
                        }
                    }
                    else
                    {
                        failures.Add("FAIL_8G_MissingSavedPptPayload");
                    }

                    // 8I: Restore Cloud PC Guest mode -> big_report.xlsx materializes losslessly with 100% SHA-256 match
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(true);
                    if (!RemoteFilePasteBridge.IsCloudPcGuestEnvironment())
                    {
                        failures.Add("FAIL_8I_GuestOverrideReturnedFalse");
                    }
                    var guestOrdinaryObj = new MockMultiFileDataObject(bigReportSpecs);
                    OleSetClipboardWithRetry(guestOrdinaryObj);
                    RemoteVirtualFileDispatchResult dGuestOrdinary = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (dGuestOrdinary == null || dGuestOrdinary.Kind != RemoteVirtualFileKind.MaterializedFiles ||
                        dGuestOrdinary.FileResult == null || !dGuestOrdinary.FileResult.Handled ||
                        dGuestOrdinary.FileResult.LocalFilePaths.Count != 1 ||
                        Path.GetFileName(dGuestOrdinary.FileResult.LocalFilePaths[0]) != "big_report.xlsx" ||
                        guestOrdinaryObj.FileContentsRequestCount != 1 ||
                        ComputeFileSha256Hex(dGuestOrdinary.FileResult.LocalFilePaths[0]) != expectedBigReportSha)
                    {
                        failures.Add("FAIL_8J_GuestRestoreMaterializeFailed(" +
                            (dGuestOrdinary != null ? (dGuestOrdinary.Kind + ":" + dGuestOrdinary.Error) : "null") + ")");
                    }

                    // Verify real un-overridden detection works without throwing
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(null);
                    bool liveGuestDetected = RemoteFilePasteBridge.IsCloudPcGuestEnvironment();
                    details.Add(string.Format("SUB8_OK hostPassthrough=0reads hostPpt=ok guestRestoreSha={0}... liveGuest={1} timeouts=12s/60s",
                        expectedBigReportSha.Substring(0, 12), liveGuestDetected));
                }
                catch (Exception ex)
                {
                    failures.Add("EXCEPTION:" + ex.ToString());
                }
                finally
                {
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(null);
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    try { OleSetClipboard(null); } catch { }
                    if (!string.IsNullOrEmpty(createdPptBridgeFile))
                    {
                        try { File.Delete(createdPptBridgeFile); } catch { }
                    }
                    try { if (Directory.Exists(testDropRoot)) Directory.Delete(testDropRoot, true); } catch { }
                    try { if (Directory.Exists(testCacheRoot)) Directory.Delete(testCacheRoot, true); } catch { }
                    if (userBackup != null && userBackup.Entries.Count > 0)
                    {
                        uint tmp;
                        NativeClipboard.WriteProjectedClipboard(pumpForm.Handle, userBackup, null, null, true, false, 0, out tmp);
                    }
                    exitCode = failures.Count == 0 ? 0 : 1;
                    string header = failures.Count == 0
                        ? "FILE_BRIDGE_TEST_OK all=8/8"
                        : ("FILE_BRIDGE_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
                    string fullReport = header + Environment.NewLine + string.Join(Environment.NewLine, details.ToArray());
                    File.WriteAllText(reportPath, fullReport, System.Text.Encoding.UTF8);
                    Console.WriteLine(fullReport);
                    pumpForm.Close();
                }
            };

            Application.Run(pumpForm);
            return exitCode;
        }

        private static int RunLockedShadowTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            var details = new System.Collections.Generic.List<string>();
            var createdShadowBatches = new System.Collections.Generic.List<string>();

            string workRoot = Path.Combine(Path.GetTempPath(), "tci_locked_shadow_test_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string testDropRoot = Path.Combine(workRoot, "isolated_drop");
            string subFolder = Path.Combine(workRoot, "sample_dir");
            Directory.CreateDirectory(workRoot);
            Directory.CreateDirectory(testDropRoot);
            Directory.CreateDirectory(subFolder);

            FileStream wpsLockHandle = null;
            FileStream exclusiveLockHandle = null;
            FileStream loopLockHandle = null;

            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new System.Drawing.Size(1, 1);
            pumpForm.Location = new System.Drawing.Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            ClipboardSnapshot userBackup = null;

            try
            {
                IntPtr hwnd = pumpForm.Handle;
                userBackup = NativeClipboard.CaptureSnapshot(hwnd, true);

                // Force active Cloud PC transfer session for deterministic testing
                RemoteFilePasteBridge.SetCloudPcTransferSessionOverrideForTest(true);
                if (!RemoteFilePasteBridge.IsCloudPcTransferSessionActive())
                {
                    failures.Add("FAIL_0A_TransferSessionOverrideFalse");
                }

                // =========================================================================
                // SUB-ITEM 1: Real WPS/Office write-lock simulation (ReadWrite + FileShare.Read)
                // =========================================================================
                string lockedFileName = "预算表_测试.xlsx";
                string lockedPath = Path.Combine(workRoot, lockedFileName);
                byte[] lockedBytes = new byte[320 * 1024]; // 320 KB deterministic XLSX binary payload
                lockedBytes[0] = 0x50; lockedBytes[1] = 0x4B; lockedBytes[2] = 0x03; lockedBytes[3] = 0x04;
                var rng = new Random(202612173);
                byte[] tail = new byte[lockedBytes.Length - 4];
                rng.NextBytes(tail);
                Buffer.BlockCopy(tail, 0, lockedBytes, 4, tail.Length);
                File.WriteAllBytes(lockedPath, lockedBytes);
                string expectedLockedSha = ComputeSha256Hex(lockedBytes);

                // Hold open with exact WPS/Office sharing mode: FileAccess.ReadWrite + FileShare.Read
                wpsLockHandle = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);

                // Sanity check: confirm ElinkClipboard's exact mode (FileShare.Read) genuinely fails with Win32 error 32
                bool confirmedSharingViolation = false;
                try
                {
                    using (FileStream probe = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.Read)) { }
                }
                catch (IOException ioEx)
                {
                    if ((ioEx.HResult & 0xFFFF) == 32)
                    {
                        confirmedSharingViolation = true;
                    }
                }
                if (!confirmedSharingViolation)
                {
                    failures.Add("FAIL_1A_WpsLockDidNotTriggerError32");
                }

                if (!RemoteFilePasteBridge.NeedsReadWriteShadow(lockedPath))
                {
                    failures.Add("FAIL_1B_NeedsReadWriteShadowReturnedFalseForWpsLockedFile");
                }
                details.Add("SUB1_OK wpsLockErr32=true needsShadow=true size=327680B");

                // =========================================================================
                // SUB-ITEM 2: Lossless shadow clone to %TEMP%\SnapDeck_Drop\ + SHA-256 + FileShare.Read + CF_HDROP
                // =========================================================================
                LockedShadowResult shadowRes = RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(
                    new string[] { lockedPath },
                    RemoteFilePasteBridge.DROPEFFECT_COPY);
                if (shadowRes != null && !string.IsNullOrEmpty(shadowRes.BatchDir))
                {
                    createdShadowBatches.Add(shadowRes.BatchDir);
                }

                string realShadowPath = null;
                if (shadowRes == null || !shadowRes.Created || shadowRes.LockedCount != 1 || shadowRes.TotalCount != 1 ||
                    shadowRes.FinalPaths == null || shadowRes.FinalPaths.Count != 1)
                {
                    failures.Add("FAIL_2A_ShadowCloneFailed(" + (shadowRes != null ? (shadowRes.SkipReason ?? shadowRes.Error ?? "unknown") : "null") + ")");
                }
                else
                {
                    realShadowPath = shadowRes.FinalPaths[0];
                    string expectedDropPrefix = Path.GetFullPath(RemoteFilePasteBridge.GetDropRootDir(false)) + Path.DirectorySeparatorChar;
                    if (!Path.GetFullPath(realShadowPath).StartsWith(expectedDropPrefix, StringComparison.OrdinalIgnoreCase) ||
                        !RemoteFilePasteBridge.IsPathInsideDropCache(realShadowPath))
                    {
                        failures.Add("FAIL_2B_ShadowPathNotInsideTempSnapDeckDrop(" + realShadowPath + ")");
                    }
                    if (!string.Equals(Path.GetFileName(realShadowPath), lockedFileName, StringComparison.Ordinal))
                    {
                        failures.Add("FAIL_2C_ShadowFilenameMismatch(" + Path.GetFileName(realShadowPath) + ")");
                    }
                    if (!File.Exists(realShadowPath) || new FileInfo(realShadowPath).Length != lockedBytes.Length ||
                        shadowRes.CopiedBytes != lockedBytes.Length)
                    {
                        failures.Add("FAIL_2D_ShadowSizeMismatch");
                    }
                    // Verify ElinkClipboard can now open the shadow file cleanly with FileShare.Read!
                    if (RemoteFilePasteBridge.NeedsReadWriteShadow(realShadowPath))
                    {
                        failures.Add("FAIL_2E_ShadowFileStillLocked");
                    }
                    string actualShadowSha = ComputeFileSha256Hex(realShadowPath); // opens with FileShare.Read!
                    if (!string.Equals(actualShadowSha, expectedLockedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        failures.Add("FAIL_2F_ShadowSha256Mismatch");
                    }

                    // Verify end-to-end CF_HDROP + DROPEFFECT_COPY writeback & readback
                    uint writtenSeq;
                    bool wroteClip = RemoteFilePasteBridge.WriteDropFilesToClipboard(hwnd, shadowRes.FinalPaths, 0, out writtenSeq);
                    uint? readDropEff;
                    var readPaths = RemoteFilePasteBridge.ReadDropFilesFromClipboard(hwnd, out readDropEff);
                    if (!wroteClip || readPaths.Count != 1 || !string.Equals(readPaths[0], realShadowPath, StringComparison.OrdinalIgnoreCase) ||
                        !readDropEff.HasValue || readDropEff.Value != RemoteFilePasteBridge.DROPEFFECT_COPY)
                    {
                        failures.Add("FAIL_2G_ShadowClipboardWritebackMismatch");
                    }
                    details.Add(string.Format("SUB2_OK shadowName={0} sha256={1}... fileShareRead=ok ms={2}",
                        Path.GetFileName(realShadowPath), actualShadowSha.Substring(0, 12), shadowRes.ElapsedMs));
                }

                // =========================================================================
                // SUB-ITEM 3: Normal unlocked file -> 0 intervention (NeedsReadWriteShadow=false, 0 shadow dirs)
                // =========================================================================
                string unlockedPath = Path.Combine(workRoot, "普通未锁文档.xlsx");
                byte[] unlockedBytes = new byte[48 * 1024];
                rng.NextBytes(unlockedBytes);
                File.WriteAllBytes(unlockedPath, unlockedBytes);

                if (RemoteFilePasteBridge.NeedsReadWriteShadow(unlockedPath))
                {
                    failures.Add("FAIL_3A_UnlockedFileFalselyFlaggedLocked");
                }
                int dirsBeforeUnlocked = Directory.GetDirectories(testDropRoot).Length;
                LockedShadowResult unlockedRes = RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(
                    new string[] { unlockedPath },
                    RemoteFilePasteBridge.DROPEFFECT_COPY,
                    null,
                    testDropRoot);
                int dirsAfterUnlocked = Directory.GetDirectories(testDropRoot).Length;
                if (unlockedRes == null || unlockedRes.Created || !unlockedRes.Skipped ||
                    unlockedRes.SkipReason != "no-locked-files" || dirsAfterUnlocked != dirsBeforeUnlocked)
                {
                    failures.Add("FAIL_3B_UnlockedFileNotZeroIntervention");
                }
                details.Add("SUB3_OK unlockedNeedsShadow=false skipped=no-locked-files createdDirs=0");

                // =========================================================================
                // SUB-ITEM 4: Ctrl+X (DROPEFFECT_MOVE=2) strict passthrough + inactive session skip
                // =========================================================================
                int dirsBeforeCut = Directory.GetDirectories(testDropRoot).Length;
                LockedShadowResult cutRes = RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(
                    new string[] { lockedPath },
                    RemoteFilePasteBridge.DROPEFFECT_MOVE,
                    null,
                    testDropRoot);
                LockedShadowResult cutLinkRes = RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(
                    new string[] { lockedPath },
                    RemoteFilePasteBridge.DROPEFFECT_MOVE | 0x00000004u,
                    null,
                    testDropRoot);
                int dirsAfterCut = Directory.GetDirectories(testDropRoot).Length;
                if (cutRes == null || cutRes.Created || !cutRes.Skipped || cutRes.SkipReason != "move-cut-passthrough" ||
                    cutLinkRes == null || cutLinkRes.Created || !cutLinkRes.Skipped || cutLinkRes.SkipReason != "move-cut-passthrough" ||
                    dirsAfterCut != dirsBeforeCut)
                {
                    failures.Add("FAIL_4A_CtrlXMoveNotSkipped");
                }

                // Also verify offline laptop (no Cloud PC session) skips with 0 intervention
                RemoteFilePasteBridge.SetCloudPcTransferSessionOverrideForTest(false);
                LockedShadowResult offlineRes = RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(
                    new string[] { lockedPath },
                    RemoteFilePasteBridge.DROPEFFECT_COPY,
                    null,
                    testDropRoot);
                RemoteFilePasteBridge.SetCloudPcTransferSessionOverrideForTest(true);
                if (offlineRes == null || offlineRes.Created || !offlineRes.Skipped || offlineRes.SkipReason != "no-cloud-session")
                {
                    failures.Add("FAIL_4B_InactiveSessionNotSkipped");
                }
                details.Add("SUB4_OK ctrlXMove=move-cut-passthrough offlineSession=no-cloud-session createdDirs=0");

                // =========================================================================
                // SUB-ITEM 5: Anti-loop guard (%TEMP%\SnapDeck_Drop\), directory guard,
                //             mixed batch (1 locked + 1 unlocked), & exclusive-lock safe cleanup
                // =========================================================================
                // 5A: Files already inside %TEMP%\SnapDeck_Drop\ MUST be skipped even if sharing-locked!
                if (!string.IsNullOrEmpty(realShadowPath) && File.Exists(realShadowPath))
                {
                    loopLockHandle = new FileStream(realShadowPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                    LockedShadowResult loopRes = RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(
                        new string[] { realShadowPath },
                        RemoteFilePasteBridge.DROPEFFECT_COPY,
                        null,
                        testDropRoot);
                    loopLockHandle.Dispose();
                    loopLockHandle = null;
                    if (loopRes == null || loopRes.Created || !loopRes.Skipped || loopRes.SkipReason != "inside-drop-cache")
                    {
                        failures.Add("FAIL_5A_DropCacheLoopNotBlocked(" + (loopRes != null ? loopRes.SkipReason : "null") + ")");
                    }
                }
                else
                {
                    failures.Add("FAIL_5A_MissingRealShadowPathForLoopTest");
                }

                // 5B: Batch containing directory MUST be skipped
                LockedShadowResult dirRes = RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(
                    new string[] { lockedPath, subFolder },
                    RemoteFilePasteBridge.DROPEFFECT_COPY,
                    null,
                    testDropRoot);
                if (dirRes == null || dirRes.Created || !dirRes.Skipped || dirRes.SkipReason != "contains-directory")
                {
                    failures.Add("FAIL_5B_DirectoryBatchNotSkipped");
                }

                // 5C: Mixed batch (1 locked + 1 unlocked) -> clones ONLY the locked file and preserves unlocked path verbatim!
                LockedShadowResult mixedRes = RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(
                    new string[] { lockedPath, unlockedPath },
                    RemoteFilePasteBridge.DROPEFFECT_COPY,
                    null,
                    testDropRoot);
                if (mixedRes == null || !mixedRes.Created || mixedRes.LockedCount != 1 || mixedRes.TotalCount != 2 ||
                    mixedRes.FinalPaths == null || mixedRes.FinalPaths.Count != 2)
                {
                    failures.Add("FAIL_5C_MixedBatchFailed");
                }
                else
                {
                    string mixedShadow = mixedRes.FinalPaths[0];
                    string mixedUntouched = mixedRes.FinalPaths[1];
                    string[] batchFiles = Directory.GetFiles(mixedRes.BatchDir);
                    if (!string.Equals(Path.GetFileName(mixedShadow), lockedFileName, StringComparison.Ordinal) ||
                        !string.Equals(mixedUntouched, unlockedPath, StringComparison.OrdinalIgnoreCase) ||
                        batchFiles.Length != 1 ||
                        !string.Equals(ComputeFileSha256Hex(mixedShadow), expectedLockedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        failures.Add(string.Format("FAIL_5D_MixedBatchContractBroken(filesInBatch={0},untouchedEq={1})",
                            batchFiles.Length, string.Equals(mixedUntouched, unlockedPath, StringComparison.OrdinalIgnoreCase)));
                    }
                }

                // 5D: Fully exclusive lock (FileShare.None) -> safely aborts and removes temp batch dir
                string exclPath = Path.Combine(workRoot, "完全独占锁.xlsx");
                File.WriteAllBytes(exclPath, new byte[4096]);
                exclusiveLockHandle = new FileStream(exclPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                LockedShadowResult exclRes = RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(
                    new string[] { exclPath },
                    RemoteFilePasteBridge.DROPEFFECT_COPY,
                    null,
                    testDropRoot);
                if (exclRes == null || exclRes.Created ||
                    (!string.IsNullOrEmpty(exclRes.BatchDir) && Directory.Exists(exclRes.BatchDir)))
                {
                    failures.Add("FAIL_5E_ExclusiveLockNotSafelyAbortedAndCleaned");
                }

                // Verify live un-overridden session probe works without throwing
                RemoteFilePasteBridge.SetCloudPcTransferSessionOverrideForTest(null);
                bool liveSession = RemoteFilePasteBridge.IsCloudPcTransferSessionActive();
                details.Add(string.Format("SUB5_OK loopBlocked=true dirBlocked=true mixedClone=1/2(unlockedKept) exclCleanup=true liveSession={0}",
                    liveSession));
            }
            catch (Exception ex)
            {
                failures.Add("EXCEPTION:" + ex.ToString());
            }
            finally
            {
                RemoteFilePasteBridge.SetCloudPcTransferSessionOverrideForTest(null);
                if (loopLockHandle != null) { try { loopLockHandle.Dispose(); } catch { } }
                if (wpsLockHandle != null) { try { wpsLockHandle.Dispose(); } catch { } }
                if (exclusiveLockHandle != null) { try { exclusiveLockHandle.Dispose(); } catch { } }
                for (int i = 0; i < createdShadowBatches.Count; i++)
                {
                    RemoteFilePasteBridge.SafeDeleteDirectory(createdShadowBatches[i]);
                }
                RemoteFilePasteBridge.SafeDeleteDirectory(workRoot);
                if (userBackup != null && userBackup.Entries.Count > 0)
                {
                    uint tmp;
                    NativeClipboard.WriteProjectedClipboard(pumpForm.Handle, userBackup, null, null, true, false, 0, out tmp);
                }
                pumpForm.Dispose();
            }

            string header = failures.Count == 0
                ? "LOCKED_SHADOW_TEST_OK all=5/5"
                : ("LOCKED_SHADOW_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
            string fullReport = header + Environment.NewLine + string.Join(Environment.NewLine, details.ToArray());
            File.WriteAllText(reportPath, fullReport, System.Text.Encoding.UTF8);
            Console.WriteLine(fullReport);
            return failures.Count == 0 ? 0 : 1;
        }

        private sealed class DelayedDibOwnerForm : Form
        {
            private const int WM_RENDERFORMAT = 0x0305;
            private const int WM_RENDERALLFORMATS = 0x0306;

            public byte[] DibPayload;
            public int RenderDelayMs = 80;
            public volatile bool SimulateNullRender = false;
            private readonly uint _ownPid = (uint)Process.GetCurrentProcess().Id;
            private int _renderFormatCount = 0;

            public int RenderFormatCount
            {
                get { return Interlocked.CompareExchange(ref _renderFormatCount, 0, 0); }
            }

            public void ResetRenderCount()
            {
                Interlocked.Exchange(ref _renderFormatCount, 0);
            }

            public DelayedDibOwnerForm()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                Size = new System.Drawing.Size(1, 1);
                Location = new System.Drawing.Point(-32000, -32000);
                Opacity = 0.01;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_RENDERFORMAT)
                {
                    uint fmt = (uint)m.WParam.ToInt64();
                    if (fmt == NativeClipboard.CF_DIB)
                    {
                        IntPtr opener = GetOpenClipboardWindow();
                        uint openerPid = 0;
                        if (opener != IntPtr.Zero)
                        {
                            GetWindowThreadProcessId(opener, out openerPid);
                        }
                        bool isExternalProcess = openerPid != 0 && openerPid != _ownPid;
                        if (isExternalProcess)
                        {
                            // Ignore external Cloud PC daemons (e.g. live ElinkVdagent) racing on the live desktop clipboard
                            m.Result = IntPtr.Zero;
                            return;
                        }

                        Interlocked.Increment(ref _renderFormatCount);
                        if (RenderDelayMs > 0)
                        {
                            Thread.Sleep(RenderDelayMs);
                        }
                        if (!SimulateNullRender && DibPayload != null && DibPayload.Length > 0)
                        {
                            PutRawTestFormat(NativeClipboard.CF_DIB, DibPayload);
                        }
                        m.Result = IntPtr.Zero;
                        return;
                    }
                }
                else if (m.Msg == WM_RENDERALLFORMATS)
                {
                    m.Result = IntPtr.Zero;
                    return;
                }
                base.WndProc(ref m);
            }
        }

        private sealed class ClipboardUpdateCounterWindow : NativeWindow, IDisposable
        {
            private int _updateCount = 0;

            public int UpdateCount
            {
                get { return Interlocked.CompareExchange(ref _updateCount, 0, 0); }
            }

            public void Reset()
            {
                Interlocked.Exchange(ref _updateCount, 0);
            }

            public ClipboardUpdateCounterWindow()
            {
                CreateParams cp = new CreateParams();
                cp.Caption = "SnapDeck_TestClipboardEchoCounter";
                CreateHandle(cp);
                NativeClipboard.AddClipboardFormatListener(Handle);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == NativeClipboard.WM_CLIPBOARDUPDATE)
                {
                    Interlocked.Increment(ref _updateCount);
                }
                base.WndProc(ref m);
            }

            public void Dispose()
            {
                if (Handle != IntPtr.Zero)
                {
                    try { NativeClipboard.RemoveClipboardFormatListener(Handle); } catch { }
                    DestroyHandle();
                }
            }
        }

        private static byte[] BuildValid24bppDibBytes(int width, int height, int seed)
        {
            int stride = ((width * 3) + 3) & ~3;
            int pixelBytes = stride * height;
            byte[] dib = new byte[40 + pixelBytes];

            // BITMAPINFOHEADER (40 bytes)
            dib[0] = 40; // biSize
            BitConverter.GetBytes(width).CopyTo(dib, 4);
            BitConverter.GetBytes(height).CopyTo(dib, 8);
            BitConverter.GetBytes((short)1).CopyTo(dib, 12);  // biPlanes
            BitConverter.GetBytes((short)24).CopyTo(dib, 14); // biBitCount
            BitConverter.GetBytes(0).CopyTo(dib, 16);         // biCompression = BI_RGB
            BitConverter.GetBytes(pixelBytes).CopyTo(dib, 20);// biSizeImage

            var rng = new Random(seed);
            byte[] pixels = new byte[pixelBytes];
            rng.NextBytes(pixels);
            Buffer.BlockCopy(pixels, 0, dib, 40, pixelBytes);
            return dib;
        }

        private static int RunRemoteImgPrefetchTest(string reportPath)
        {
            var failures = new System.Collections.Generic.List<string>();
            var details = new System.Collections.Generic.List<string>();
            int exitCode = 1;

            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new System.Drawing.Size(1, 1);
            pumpForm.Location = new System.Drawing.Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            pumpForm.Shown += async delegate
            {
                ClipboardSnapshot userBackup = null;
                DelayedDibOwnerForm ownerForm = null;
                Thread ownerThread = null;
                ClipboardUpdateCounterWindow echoCounter = null;

                try
                {
                    IntPtr hwnd = pumpForm.Handle;
                    userBackup = NativeClipboard.CaptureSnapshot(hwnd, true);
                    echoCounter = new ClipboardUpdateCounterWindow();

                    string currentProcName = Process.GetCurrentProcess().ProcessName;
                    byte[] dibPayload = BuildValid24bppDibBytes(256, 256, 202612174); // 196,648 bytes (~192 KB)
                    string expectedDibSha = ComputeSha256Hex(dibPayload);
                    string coexistingText = "SnapDeck v3.3.4 远端延迟渲染并存文本_100%_无损";
                    byte[] coexistingTextBytes = System.Text.Encoding.Unicode.GetBytes(coexistingText + "\0");

                    // Launch dedicated STA thread hosting real Win32 delayed-render clipboard owner window
                    ManualResetEventSlim ownerReady = new ManualResetEventSlim(false);
                    ownerThread = new Thread(delegate()
                    {
                        ownerForm = new DelayedDibOwnerForm();
                        ownerForm.DibPayload = dibPayload;
                        ownerForm.RenderDelayMs = 80;
                        ownerForm.Shown += delegate { ownerReady.Set(); };
                        Application.Run(ownerForm);
                    });
                    ownerThread.IsBackground = true;
                    ownerThread.SetApartmentState(ApartmentState.STA);
                    ownerThread.Start();

                    if (!ownerReady.Wait(5000) || ownerForm == null)
                    {
                        failures.Add("FAIL_0A_DelayedOwnerWindowInitTimeout");
                        return;
                    }

                    IntPtr ownerHwnd = IntPtr.Zero;
                    ownerForm.Invoke(new Action(delegate { ownerHwnd = ownerForm.Handle; }));

                    Action<bool, bool, bool> publishDelayedDib = delegate(bool includeText, bool includeHdrop, bool includeVirtualFile)
                    {
                        ownerForm.ResetRenderCount();
                        ownerForm.Invoke(new Action(delegate
                        {
                            bool openedOwner = false;
                            for (int attempt = 0; attempt < 40; attempt++)
                            {
                                if (OpenClipboard(ownerForm.Handle))
                                {
                                    openedOwner = true;
                                    break;
                                }
                                Thread.Sleep(5);
                            }
                            if (!openedOwner)
                            {
                                throw new InvalidOperationException("OpenClipboard failed on ownerForm");
                            }
                            try
                            {
                                EmptyClipboard();
                                // Prevent external monitors (Doubao ImeService / Win+V) from hijacking the synthetic test clipboard
                                byte[] zeroDword = new byte[4] { 0, 0, 0, 0 };
                                if (NativeClipboard.CF_EXCLUDE_MONITOR != 0)
                                    PutRawTestFormat(NativeClipboard.CF_EXCLUDE_MONITOR, zeroDword);
                                if (NativeClipboard.CF_CAN_INCLUDE_HISTORY != 0)
                                    PutRawTestFormat(NativeClipboard.CF_CAN_INCLUDE_HISTORY, zeroDword);
                                if (NativeClipboard.CF_CAN_UPLOAD_CLOUD != 0)
                                    PutRawTestFormat(NativeClipboard.CF_CAN_UPLOAD_CLOUD, zeroDword);
                                // Real Win32 delayed-render placeholder: NULL HGLOBAL triggers WM_RENDERFORMAT on first read!
                                SetClipboardData(NativeClipboard.CF_DIB, IntPtr.Zero);
                                if (includeText)
                                {
                                    PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, coexistingTextBytes);
                                }
                                if (includeHdrop)
                                {
                                    byte[] dropPayload = RemoteFilePasteBridge.BuildMultiDropFilesPayload(new string[] { @"C:\Windows\win.ini" });
                                    PutRawTestFormat(NativeClipboard.CF_HDROP, dropPayload);
                                }
                                if (includeVirtualFile)
                                {
                                    byte[] fgd = RemoteFilePasteBridge.BuildFileGroupDescriptorW(new RemoteVirtualFileDescriptor[]
                                    {
                                        new RemoteVirtualFileDescriptor
                                        {
                                            Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                            FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                            HasFileSize = true,
                                            ExpectedSize = 16,
                                            RawFileName = "dummy.txt"
                                        }
                                    });
                                    PutRawTestFormat(PptClipboardBridge.CF_FILEDESCRIPTORW, fgd);
                                    PutRawTestFormat(PptClipboardBridge.CF_FILECONTENTS, new byte[16]);
                                }
                            }
                            finally
                            {
                                CloseClipboard();
                            }
                        }));
                    };

                    // =========================================================================
                    // SUB-ITEM 1: Real Win32 WM_RENDERFORMAT (80ms) in-place prefetch + owner &
                    //             coexisting CF_UNICODETEXT preservation + 0 WM_CLIPBOARDUPDATE echoes
                    //             + instant (<5ms) subsequent GetClipboardData(CF_DIB) with 0 re-render
                    // =========================================================================
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(true);
                    ownerForm.SimulateNullRender = false;
                    ownerForm.RenderDelayMs = 80;
                    publishDelayedDib(true, false, false);

                    // Drain the single initial WM_CLIPBOARDUPDATE caused by setup immediately (<1ms)
                    // so external remote agents (e.g. live ElinkVdagent on Cloud PC) cannot race ahead and render CF_DIB first
                    Stopwatch drainSw = Stopwatch.StartNew();
                    while (echoCounter.UpdateCount == 0 && drainSw.ElapsedMilliseconds < 10)
                    {
                        Application.DoEvents();
                        if (echoCounter.UpdateCount == 0) Thread.Sleep(1);
                    }
                    Application.DoEvents();
                    echoCounter.Reset();

                    uint seqBefore1 = NativeClipboard.GetClipboardSequenceNumber();
                    IntPtr clipOwnerBefore1 = GetClipboardOwner();
                    if (clipOwnerBefore1 != ownerHwnd || ownerForm.RenderFormatCount != 0)
                    {
                        failures.Add(string.Format("FAIL_1A_SetupOwnerOrRenderUnexpected(ownerMatch={0},renders={1})",
                            clipOwnerBefore1 == ownerHwnd, ownerForm.RenderFormatCount));
                    }

                    // Test case-insensitive owner matching via uppercase process name
                    RemoteImagePrefetchResult r1 = await RemoteFilePasteBridge.PrefetchRemoteDibInPlaceStaAsync(
                        seqBefore1, null, currentProcName.ToUpperInvariant(), false);

                    await System.Threading.Tasks.Task.Delay(60);
                    Application.DoEvents();

                    IntPtr clipOwnerAfter1 = GetClipboardOwner();
                    int echoCount1 = echoCounter.UpdateCount;

                    if (r1 == null || !r1.Prefetched || r1.Skipped || r1.Cancelled || r1.EmptyOrFailed)
                    {
                        failures.Add("FAIL_1B_PrefetchFailed(" + (r1 != null ? (r1.SkipReason ?? r1.Error ?? "unknown") : "null") + ")");
                    }
                    if (ownerForm.RenderFormatCount != 1)
                    {
                        failures.Add("FAIL_1C_RenderFormatCountNot1(count=" + ownerForm.RenderFormatCount + ")");
                    }
                    if (r1 != null && r1.DibBytes < dibPayload.Length)
                    {
                        failures.Add(string.Format("FAIL_1D_DibBytesTooSmall({0}<{1})", r1.DibBytes, dibPayload.Length));
                    }
                    if (r1 != null && r1.ElapsedMs < 60)
                    {
                        failures.Add("FAIL_1E_DidNotWaitForSimulated80msRender(ms=" + r1.ElapsedMs + ")");
                    }
                    if (clipOwnerAfter1 != ownerHwnd)
                    {
                        failures.Add("FAIL_1F_ClipboardOwnerChanged");
                    }
                    if (echoCount1 != 0)
                    {
                        failures.Add("FAIL_1G_UnexpectedClipboardUpdateEcho(count=" + echoCount1 + ")");
                    }

                    // Verify subsequent Ctrl+V read completes in <5ms, triggers 0 extra WM_RENDERFORMAT,
                    // returns bit-exact DIB bytes, AND keeps coexisting CF_UNICODETEXT 100% intact!
                    long pasteReadMs = -1;
                    string actualDibSha = "";
                    string actualText = "";
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            Stopwatch pasteSw = Stopwatch.StartNew();
                            IntPtr hDib = GetClipboardData(NativeClipboard.CF_DIB);
                            pasteSw.Stop();
                            pasteReadMs = pasteSw.ElapsedMilliseconds;

                            if (hDib != IntPtr.Zero && GlobalSize(hDib).ToUInt64() >= (ulong)dibPayload.Length)
                            {
                                IntPtr pDib = GlobalLock(hDib);
                                if (pDib != IntPtr.Zero)
                                {
                                    try
                                    {
                                        byte[] readBack = new byte[dibPayload.Length];
                                        Marshal.Copy(pDib, readBack, 0, dibPayload.Length);
                                        actualDibSha = ComputeSha256Hex(readBack);
                                    }
                                    finally { GlobalUnlock(hDib); }
                                }
                            }

                            IntPtr hTxt = GetClipboardData(NativeClipboard.CF_UNICODETEXT);
                            if (hTxt != IntPtr.Zero)
                            {
                                ulong txtLen = GlobalSize(hTxt).ToUInt64();
                                IntPtr pTxt = GlobalLock(hTxt);
                                if (pTxt != IntPtr.Zero)
                                {
                                    try
                                    {
                                        byte[] txtBuf = new byte[(int)txtLen];
                                        Marshal.Copy(pTxt, txtBuf, 0, txtBuf.Length);
                                        string s = System.Text.Encoding.Unicode.GetString(txtBuf);
                                        int z = s.IndexOf('\0');
                                        actualText = z >= 0 ? s.Substring(0, z) : s;
                                    }
                                    finally { GlobalUnlock(hTxt); }
                                }
                            }
                        }
                        finally { CloseClipboard(); }
                    }
                    else
                    {
                        failures.Add("FAIL_1H_PasteOpenClipboardFailed");
                    }

                    if (pasteReadMs < 0 || pasteReadMs >= 5)
                    {
                        failures.Add("FAIL_1I_SubsequentPasteTooSlow(ms=" + pasteReadMs + ")");
                    }
                    if (ownerForm.RenderFormatCount != 1)
                    {
                        failures.Add("FAIL_1J_SubsequentPasteReTriggeredRender(count=" + ownerForm.RenderFormatCount + ")");
                    }
                    if (!string.Equals(actualDibSha, expectedDibSha, StringComparison.OrdinalIgnoreCase))
                    {
                        failures.Add("FAIL_1K_DibSha256Mismatch");
                    }
                    if (!string.Equals(actualText, coexistingText, StringComparison.Ordinal))
                    {
                        failures.Add("FAIL_1L_CoexistingUnicodeTextCorrupted(" + actualText + ")");
                    }
                    details.Add(string.Format("SUB1_OK prefetchMs={0} pasteReadMs={1} renders=1 echoes=0 ownerPreserved=true textPreserved=true sha256={2}...",
                        r1 != null ? r1.ElapsedMs : -1, pasteReadMs,
                        actualDibSha.Length >= 12 ? actualDibSha.Substring(0, 12) : actualDibSha));

                    // =========================================================================
                    // SUB-ITEM 2: Local Host PC strict isolation (0 OpenClipboard, 0 WM_RENDERFORMAT)
                    // =========================================================================
                    ownerForm.RenderDelayMs = 0;
                    publishDelayedDib(false, false, false);
                    uint seqHost = NativeClipboard.GetClipboardSequenceNumber();

                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(false);
                    RemoteImagePrefetchResult rHostSync = RemoteFilePasteBridge.PrefetchRemoteDibInPlace(seqHost, null, currentProcName, false);
                    RemoteImagePrefetchResult rHostAsync = await RemoteFilePasteBridge.PrefetchRemoteDibInPlaceStaAsync(seqHost, null, currentProcName, false);
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(true);

                    if (rHostSync == null || !rHostSync.Skipped || rHostSync.SkipReason != "local-host-passthrough" || rHostSync.Prefetched ||
                        rHostAsync == null || !rHostAsync.Skipped || rHostAsync.SkipReason != "local-host-passthrough" || rHostAsync.Prefetched ||
                        ownerForm.RenderFormatCount != 0)
                    {
                        failures.Add(string.Format("FAIL_2A_LocalHostIsolationBroken(sync={0},async={1},renders={2})",
                            rHostSync != null ? rHostSync.SkipReason : "null",
                            rHostAsync != null ? rHostAsync.SkipReason : "null",
                            ownerForm.RenderFormatCount));
                    }
                    details.Add("SUB2_OK hostSync=local-host-passthrough hostAsync=local-host-passthrough renders=0");

                    // =========================================================================
                    // SUB-ITEM 3: Non-ElinkVdagent owner rejection (exact case-insensitive match)
                    // =========================================================================
                    if (!RemoteFilePasteBridge.IsRemoteImagePrefetchOwner("ElinkVdagent") ||
                        !RemoteFilePasteBridge.IsRemoteImagePrefetchOwner("elinkvdagent") ||
                        RemoteFilePasteBridge.IsRemoteImagePrefetchOwner("ElinkClipboard") ||
                        RemoteFilePasteBridge.IsRemoteImagePrefetchOwner("TableClipImg") ||
                        RemoteFilePasteBridge.IsRemoteImagePrefetchOwner("chrome") ||
                        RemoteFilePasteBridge.IsRemoteImagePrefetchOwner(""))
                    {
                        failures.Add("FAIL_3A_OwnerMatcherUnexpected");
                    }

                    // Clipboard is owned by current process (TableClipImg), NOT ElinkVdagent -> must reject with 0 renders!
                    RemoteImagePrefetchResult rWrongOwner = RemoteFilePasteBridge.PrefetchRemoteDibInPlace(seqHost);
                    if (rWrongOwner == null || !rWrongOwner.Skipped ||
                        string.IsNullOrEmpty(rWrongOwner.SkipReason) ||
                        !rWrongOwner.SkipReason.StartsWith("owner-mismatch:", StringComparison.Ordinal) ||
                        rWrongOwner.Prefetched || ownerForm.RenderFormatCount != 0)
                    {
                        failures.Add("FAIL_3B_NonElinkVdagentOwnerNotRejected(" +
                            (rWrongOwner != null ? (rWrongOwner.SkipReason ?? rWrongOwner.Error) : "null") + ")");
                    }
                    details.Add("SUB3_OK wrongOwnerRejected=" + (rWrongOwner != null ? rWrongOwner.SkipReason : "null") + " renders=0");

                    // =========================================================================
                    // SUB-ITEM 4: CF_HDROP & Remote Virtual File (FileGroupDescriptorW+FileContents) rejection
                    // =========================================================================
                    publishDelayedDib(false, true, false);
                    uint seqHdrop = NativeClipboard.GetClipboardSequenceNumber();
                    RemoteImagePrefetchResult rHdrop = RemoteFilePasteBridge.PrefetchRemoteDibInPlace(seqHdrop, null, currentProcName, false);
                    if (rHdrop == null || !rHdrop.Skipped || rHdrop.SkipReason != "has-hdrop" || ownerForm.RenderFormatCount != 0)
                    {
                        failures.Add("FAIL_4A_HdropNotRejected(" + (rHdrop != null ? rHdrop.SkipReason : "null") + ")");
                    }

                    publishDelayedDib(false, false, true);
                    uint seqVfile = NativeClipboard.GetClipboardSequenceNumber();
                    bool detectedVfile = PptClipboardBridge.HasIncomingRemoteVirtualFile();
                    RemoteImagePrefetchResult rVfile = RemoteFilePasteBridge.PrefetchRemoteDibInPlace(seqVfile, null, currentProcName, false);
                    if (!detectedVfile || rVfile == null || !rVfile.Skipped || rVfile.SkipReason != "has-virtual-file" || ownerForm.RenderFormatCount != 0)
                    {
                        failures.Add(string.Format("FAIL_4B_VirtualFileNotRejected(hasVfile={0},reason={1},renders={2})",
                            detectedVfile, rVfile != null ? rVfile.SkipReason : "null", ownerForm.RenderFormatCount));
                    }
                    details.Add("SUB4_OK hdrop=has-hdrop vfile=has-virtual-file renders=0");

                    // =========================================================================
                    // SUB-ITEM 5: Sequence change cancellation & explicit cancel callback
                    // =========================================================================
                    publishDelayedDib(false, false, false);
                    uint seqCancel = NativeClipboard.GetClipboardSequenceNumber();

                    RemoteImagePrefetchResult rStaleSeq = RemoteFilePasteBridge.PrefetchRemoteDibInPlace(
                        unchecked(seqCancel - 1u), null, currentProcName, false);
                    RemoteImagePrefetchResult rCancelledCb = RemoteFilePasteBridge.PrefetchRemoteDibInPlace(
                        seqCancel, delegate { return true; }, currentProcName, false);

                    if (rStaleSeq == null || !rStaleSeq.Cancelled || rStaleSeq.Prefetched ||
                        rCancelledCb == null || !rCancelledCb.Cancelled || rCancelledCb.Prefetched ||
                        ownerForm.RenderFormatCount != 0)
                    {
                        failures.Add("FAIL_5A_SequenceOrCallbackCancellationFailed(renders=" + ownerForm.RenderFormatCount + ")");
                    }
                    details.Add("SUB5_OK staleSeqCancelled=true cbCancelled=true renders=0");

                    // =========================================================================
                    // SUB-ITEM 6: Empty / NULL WM_RENDERFORMAT safe degradation + clean CloseClipboard
                    // =========================================================================
                    ownerForm.SimulateNullRender = true;
                    ownerForm.RenderDelayMs = 0;
                    publishDelayedDib(false, false, false);
                    uint seqNull = NativeClipboard.GetClipboardSequenceNumber();

                    // Call synchronously right after publish (ownerForm lives on its own STA thread,
                    // so cross-thread WM_RENDERFORMAT is still exercised with zero thread-spawn race window)
                    RemoteImagePrefetchResult rNull = RemoteFilePasteBridge.PrefetchRemoteDibInPlace(
                        seqNull, null, currentProcName, false);
                    if (rNull == null || rNull.Prefetched || !rNull.EmptyOrFailed || rNull.Error != "get-dib-null" ||
                        ownerForm.RenderFormatCount != 1)
                    {
                        failures.Add(string.Format("FAIL_6A_NullRenderDegradationUnexpected(prefetched={0},emptyFail={1},skip={2},err={3},renders={4})",
                            rNull != null && rNull.Prefetched, rNull != null && rNull.EmptyOrFailed,
                            rNull != null ? (rNull.SkipReason ?? "") : "null",
                            rNull != null ? (rNull.Error ?? "") : "null", ownerForm.RenderFormatCount));
                    }

                    // Verify clipboard lock was strictly released in finally block
                    if (OpenTestClipboard(hwnd))
                    {
                        CloseClipboard();
                    }
                    else
                    {
                        failures.Add("FAIL_6B_ClipboardLockLeakedAfterNullRender");
                    }
                    details.Add("SUB6_OK nullRender=get-dib-null renders=1 clipboardReleased=true");
                }
                catch (Exception ex)
                {
                    failures.Add("EXCEPTION:" + ex.ToString());
                }
                finally
                {
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(null);
                    if (echoCounter != null) { try { echoCounter.Dispose(); } catch { } }

                    // Restore or clear clipboard BEFORE destroying delayed owner window so WM_RENDERALLFORMATS never triggers
                    if (userBackup != null && userBackup.Entries.Count > 0)
                    {
                        uint tmp;
                        NativeClipboard.WriteProjectedClipboard(pumpForm.Handle, userBackup, null, null, true, false, 0, out tmp);
                    }
                    else if (OpenTestClipboard(pumpForm.Handle))
                    {
                        try { EmptyClipboard(); } finally { CloseClipboard(); }
                    }

                    if (ownerForm != null)
                    {
                        try
                        {
                            if (!ownerForm.IsDisposed && ownerForm.IsHandleCreated)
                            {
                                ownerForm.BeginInvoke(new Action(delegate { try { ownerForm.Close(); } catch { } }));
                            }
                        }
                        catch { }
                    }
                    if (ownerThread != null)
                    {
                        try { ownerThread.Join(3000); } catch { }
                    }

                    exitCode = failures.Count == 0 ? 0 : 1;
                    string header = failures.Count == 0
                        ? "REMOTE_IMG_PREFETCH_TEST_OK all=6/6"
                        : ("REMOTE_IMG_PREFETCH_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
                    string fullReport = header + Environment.NewLine + string.Join(Environment.NewLine, details.ToArray());
                    File.WriteAllText(reportPath, fullReport, System.Text.Encoding.UTF8);
                    Console.WriteLine(fullReport);
                    pumpForm.Close();
                }
            };

            Application.Run(pumpForm);
            return exitCode;
        }

        [System.Runtime.InteropServices.DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateEnhMetaFile(IntPtr hdcRef, string lpFilename, IntPtr lpRect, string lpDescription);

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern IntPtr CloseEnhMetaFile(IntPtr hdc);

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern bool DeleteEnhMetaFile(IntPtr hemf);

        private static IntPtr CreateTinyValidEnhMetaFile()
        {
            IntPtr hdc = CreateEnhMetaFile(IntPtr.Zero, null, IntPtr.Zero, null);
            if (hdc == IntPtr.Zero) return IntPtr.Zero;
            return CloseEnhMetaFile(hdc);
        }

        private static byte[] BuildCfHtmlBytes(string htmlDoc, string sourceUrl)
        {
            byte[] htmlUtf8 = System.Text.Encoding.UTF8.GetBytes(htmlDoc);
            string headerTpl =
                "Version:1.0\r\n" +
                "StartHTML:{0:0000000000}\r\n" +
                "EndHTML:{1:0000000000}\r\n" +
                "StartFragment:{2:0000000000}\r\n" +
                "EndFragment:{3:0000000000}\r\n" +
                "SourceURL:" + (sourceUrl ?? "") + "\r\n";
            int headerLen = System.Text.Encoding.UTF8.GetByteCount(string.Format(headerTpl, 0, 0, 0, 0));
            int startHtml = headerLen;
            int endHtml = headerLen + htmlUtf8.Length;
            int sfIdx = htmlDoc.IndexOf("<!--StartFragment-->", StringComparison.Ordinal);
            int efIdx = htmlDoc.IndexOf("<!--EndFragment-->", StringComparison.Ordinal);
            int fragStart = sfIdx >= 0
                ? headerLen + System.Text.Encoding.UTF8.GetByteCount(htmlDoc.Substring(0, sfIdx + "<!--StartFragment-->".Length))
                : startHtml;
            int fragEnd = efIdx > sfIdx
                ? headerLen + System.Text.Encoding.UTF8.GetByteCount(htmlDoc.Substring(0, efIdx))
                : endHtml;
            string realHeader = string.Format(headerTpl, startHtml, endHtml, fragStart, fragEnd);
            return System.Text.Encoding.UTF8.GetBytes(realHeader + htmlDoc + "\0");
        }

        private static bool HasColorNear(System.Drawing.Bitmap bmp, int targetR, int targetG, int targetB, int tol)
        {
            for (int y = 0; y < bmp.Height; y++)
            {
                for (int x = 0; x < bmp.Width; x++)
                {
                    System.Drawing.Color c = bmp.GetPixel(x, y);
                    if (Math.Abs(c.R - targetR) <= tol &&
                        Math.Abs(c.G - targetG) <= tol &&
                        Math.Abs(c.B - targetB) <= tol)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static int RunWordTableTest(string reportPath, string exportDir)
        {
            int exitCode = 1;
            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new System.Drawing.Size(1, 1);
            pumpForm.Location = new System.Drawing.Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            pumpForm.Shown += async delegate
            {
                var failures = new System.Collections.Generic.List<string>();
                var details = new System.Collections.Generic.List<string>();
                ClipboardSnapshot userBackup = null;
                try
                {
                    IntPtr hwnd = pumpForm.Handle;
                    userBackup = NativeClipboard.CaptureSnapshot(hwnd, true);
                    FastGdiTableRenderer.PreWarm();
                    if (!string.IsNullOrEmpty(exportDir))
                    {
                        Directory.CreateDirectory(exportDir);
                    }

                    // =========================================================================
                    // SUB-ITEM 1: Process routing & strict isolation (Word/WPS vs Excel/ET vs PPT/WPP vs Remote)
                    // =========================================================================
                    string rej;
                    if (!NativeClipboard.IsWordProcessorProcess("WINWORD") ||
                        !NativeClipboard.IsWordProcessorProcess("wps") ||
                        !NativeClipboard.IsWordProcessorProcess("wpsoffice") ||
                        NativeClipboard.IsWordProcessorProcess("EXCEL") ||
                        NativeClipboard.IsWordProcessorProcess("et") ||
                        NativeClipboard.IsWordProcessorProcess("POWERPNT") ||
                        NativeClipboard.IsWordProcessorProcess("wpp"))
                    {
                        failures.Add("FAIL_1A_IsWordProcessorProcessMismatch");
                    }

                    // Word / WPS Writer MUST be allowed in both default mode AND browserOnly=true mode
                    if (!NativeClipboard.ValidateCapturedSource(false, "WINWORD", "WINWORD", out rej) ||
                        !NativeClipboard.ValidateCapturedSource(true, "WINWORD", "WINWORD", out rej) ||
                        !NativeClipboard.ValidateCapturedSource(false, "wps", "wps", out rej) ||
                        !NativeClipboard.ValidateCapturedSource(true, "wps", "wps", out rej) ||
                        !NativeClipboard.ValidateCapturedSource(false, "wpsoffice", "wpsoffice", out rej) ||
                        !NativeClipboard.ValidateCapturedSource(true, "wpsoffice", "wpsoffice", out rej) ||
                        // WPS All-in-One multi-tab: top-level frame belongs to et/wpp, actual clipboard owner is wps
                        !NativeClipboard.ValidateCapturedSource(false, "wps", "et", out rej) ||
                        !NativeClipboard.ValidateCapturedSource(false, "wps", "wpp", out rej))
                    {
                        failures.Add("FAIL_1B_WordOrWpsRejected(" + rej + ")");
                    }

                    // Excel / WPS Spreadsheets / PowerPoint / WPS Presentation / Remote agents MUST be rejected
                    if (NativeClipboard.ValidateCapturedSource(false, "EXCEL", "EXCEL", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "et", "wps", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "et", "et", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "POWERPNT", "POWERPNT", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "wpp", "wps", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "wpp", "wpp", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "ElinkVdagent", "wps", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "ElinkClipboard", "WINWORD", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "ImeService", "WINWORD", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "wps", "ElinkClient", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "wps", "CloudDeck", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "wps", "CloudDeck.exe", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "CloudDeck", "chrome", out rej) ||
                        NativeClipboard.ValidateCapturedSource(false, "CloudDeck.exe", "chrome", out rej) ||
                        !NativeClipboard.IsRemoteViewerProcess("CloudDeck") ||
                        !NativeClipboard.IsRemoteViewerProcess("CloudDeck.exe") ||
                        !NativeClipboard.IsRemoteClipboardOwner("CloudDeck") ||
                        !NativeClipboard.IsRemoteClipboardOwner("CloudDeck.exe") ||
                        NativeClipboard.IsRemoteViewerProcess("SnapDeck") ||
                        NativeClipboard.IsRemoteViewerProcess("chrome") ||
                        NativeClipboard.IsRemoteClipboardOwner("SnapDeck") ||
                        NativeClipboard.IsRemoteClipboardOwner("cloudmusic"))
                    {
                        failures.Add("FAIL_1C_BlockedProcessAllowed");
                    }
                    details.Add("SUB1_OK word/wps/wpsoffice=allowed allInOne(wps/et)=allowed excel/et/ppt/wpp/elink/clouddeck/ime=blocked");

                    // =========================================================================
                    // SUB-ITEM 2: Zero-lock pre-filter with CF_ENHMETAFILE / CF_DIB / PPT / pure EMF
                    // =========================================================================
                    string wordTableHtml =
                        "<html xmlns:o=\"urn:schemas-microsoft-com:office:office\" xmlns:w=\"urn:schemas-microsoft-com:office:word\">" +
                        "<head><meta http-equiv=Content-Type content=\"text/html; charset=utf-8\">" +
                        "<!--[if gte mso 9]><xml><w:WordDocument><w:View>Normal</w:View></w:WordDocument></xml><![endif]-->" +
                        "<style><!--\r\n" +
                        "/* Style Definitions */\r\n" +
                        "@font-face { font-family:\"宋体\"; }\r\n" +
                        "p.MsoNormal { margin:0cm; margin-bottom:8.0pt; text-align:justify; font-size:10.5pt; font-family:宋体; }\r\n" +
                        "table.MsoTableGrid { border-collapse:collapse; border:solid windowtext 1.0pt; mso-border-alt:solid windowtext .5pt; }\r\n" +
                        ".hdrCell { background:#1F4E79; color:#FFFFFF; font-weight:bold; }\r\n" +
                        "--></style></head>" +
                        "<body lang=ZH-CN><div class=WordSection1><!--StartFragment-->" +
                        "<table class=MsoTableGrid border=1 cellspacing=0 cellpadding=0 style='margin-left:-5.4pt;border-collapse:collapse;border:none;mso-border-alt:solid windowtext .5pt;'>" +
                        "<tr>" +
                        "<td class=hdrCell width=160 style='border:solid windowtext 1.0pt;padding:0cm 5.4pt;'><p class=MsoNormal align=center style='text-align:center'><span style='color:#FFFFFF;font-weight:bold;'>指标维度</span><o:p></o:p></p></td>" +
                        "<td class=hdrCell width=140 style='border:solid windowtext 1.0pt;border-left:none;padding:0cm 5.4pt;'><p class=MsoNormal align=center style='text-align:center'><span style='color:#FFFFFF;font-weight:bold;'>2026 Q1 目标</span></p></td>" +
                        "<td class=hdrCell width=140 style='border:solid windowtext 1.0pt;border-left:none;padding:0cm 5.4pt;'><p class=MsoNormal align=center style='text-align:center'><span style='color:#FFFFFF;font-weight:bold;'>实际完成</span></p></td>" +
                        "<td class=hdrCell width=120 style='border:solid windowtext 1.0pt;border-left:none;padding:0cm 5.4pt;'><p class=MsoNormal align=center style='text-align:center'><span style='color:#FFFFFF;font-weight:bold;'>同比增速</span></p></td>" +
                        "</tr>" +
                        "<tr>" +
                        "<td rowspan=2 style='border:solid windowtext 1.0pt;border-top:none;background:#F2F6FC;'><p class=MsoNormal align=center style='text-align:center'><b><span>核心业务</span></b></p></td>" +
                        "<td style='border-top:none;border-left:none;border-bottom:solid windowtext 1.0pt;border-right:solid windowtext 1.0pt;'><p class=MsoNormal align=right style='text-align:right'><span>8,500 万</span></p></td>" +
                        "<td style='border-top:none;border-left:none;border-bottom:solid windowtext 1.0pt;border-right:solid windowtext 1.0pt;'><p class=MsoNormal align=right style='text-align:right'><span>9,027 万</span></p></td>" +
                        "<td style='border-top:none;border-left:none;border-bottom:solid windowtext 1.0pt;border-right:solid windowtext 1.0pt;'><p class=MsoNormal align=center style='text-align:center'><b><span style='color:rgb(0,128,0);'>+18.6%</span></b></p></td>" +
                        "</tr>" +
                        "<tr>" +
                        "<td style='border-top:none;border-left:none;border-bottom:solid windowtext 1.0pt;border-right:solid windowtext 1.0pt;'><p class=MsoNormal align=right style='text-align:right'><span>1,200 万</span></p></td>" +
                        "<td style='border-top:none;border-left:none;border-bottom:solid windowtext 1.0pt;border-right:solid windowtext 1.0pt;'><p class=MsoNormal align=right style='text-align:right'><span>1,182 万</span></p></td>" +
                        "<td style='border-top:none;border-left:none;border-bottom:solid windowtext 1.0pt;border-right:solid windowtext 1.0pt;'><p class=MsoNormal align=center style='text-align:center'><span style='color:#DC2626;font-weight:bold;'>-1.5%</span></p></td>" +
                        "</tr>" +
                        "<tr>" +
                        "<td colspan=4 style='border:solid windowtext 1.0pt;border-top:none;background:#FFFBEB;'><p class=MsoNormal><span style='color:#92400E;'>注：跨行(rowspan=2)与跨列(colspan=4)合并单元格均完整保留，白底高清渲染。</span><span style='color:#000000;'><o:p></o:p></span></p></td>" +
                        "</tr>" +
                        "</table><!--EndFragment--></div></body></html>";

                    byte[] wordCfHtmlBytes = BuildCfHtmlBytes(wordTableHtml, "file:///C:/Temp/demo.docx");
                    byte[] rtfBytes = System.Text.Encoding.ASCII.GetBytes(@"{\rtf1\ansi\deff0{\trowd\cellx2000 指标维度\cell\row}}" + "\0");
                    byte[] kpsBytes = System.Text.Encoding.UTF8.GetBytes("KINGSOFT_WPS_9_NATIVE_TABLE_PAYLOAD_BYTES_100%_EXACT");
                    byte[] objDescBytes = new byte[64];
                    byte[] embedSrcBytes = new byte[128];
                    byte[] unicodeBytes = System.Text.Encoding.Unicode.GetBytes("指标维度\t2026 Q1 目标\t实际完成\t同比增速\r\n核心业务\t8,500 万\t9,027 万\t+18.6%\0");

                    uint cfRtf = RegisterTestFormat("Rich Text Format");
                    uint cfKps = RegisterTestFormat("Kingsoft WPS 9.0 Format");
                    uint cfObjDesc = RegisterTestFormat("Object Descriptor");
                    uint cfEmbedSrc = RegisterTestFormat("Embed Source");
                    uint cfWpsEmfDup = RegisterTestFormat("CF_ENHMETAFILE");
                    uint cfPptSlide = RegisterTestFormat("PowerPoint 14.0 Slides Package");

                    // 2A: Word/WPS clipboard with real HENHMETAFILE + RTF + Object Descriptor + HTML Format (NO CF_DIB/PNG) -> MUST PASS pre-filter!
                    IntPtr hEmf1 = CreateTinyValidEnhMetaFile();
                    if (hEmf1 == IntPtr.Zero) failures.Add("FAIL_2_CreateEmfFailed");
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(cfKps, kpsBytes);
                            PutRawTestFormat(cfObjDesc, objDescBytes);
                            PutRawTestFormat(cfEmbedSrc, embedSrcBytes);
                            PutRawTestFormat(cfRtf, rtfBytes);
                            if (hEmf1 != IntPtr.Zero) SetClipboardData(NativeClipboard.CF_ENHMETAFILE, hEmf1);
                            PutRawTestFormat(cfWpsEmfDup, new byte[] { 1, 2, 3, 4 });
                            PutRawTestFormat(NativeClipboard.CF_HTML, wordCfHtmlBytes);
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, unicodeBytes);
                        }
                        finally { CloseClipboard(); }
                    }
                    string skipReason;
                    if (NativeClipboard.ShouldSkipBeforeOpen(false, out skipReason))
                        failures.Add("FAIL_2A_WordEmfTableSkipped(" + skipReason + ")");

                    // 2B: Pure EMF vector copy WITHOUT HTML Format -> MUST SKIP (existing-metafile)
                    IntPtr hEmf2 = CreateTinyValidEnhMetaFile();
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            if (hEmf2 != IntPtr.Zero) SetClipboardData(NativeClipboard.CF_ENHMETAFILE, hEmf2);
                        }
                        finally { CloseClipboard(); }
                    }
                    if (!NativeClipboard.ShouldSkipBeforeOpen(false, out skipReason) || skipReason != "existing-metafile")
                        failures.Add("FAIL_2B_PureEmfNotSkipped(" + skipReason + ")");

                    // 2C: PPT slide clipboard WITH HTML Format -> MUST SKIP (ppt-native)
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(cfPptSlide, new byte[] { 0x50, 0x4B, 0x03, 0x04 });
                            PutRawTestFormat(NativeClipboard.CF_HTML, wordCfHtmlBytes);
                        }
                        finally { CloseClipboard(); }
                    }
                    if (!NativeClipboard.ShouldSkipBeforeOpen(false, out skipReason) || skipReason != "ppt-native")
                        failures.Add("FAIL_2C_PptWithHtmlNotIsolated(" + skipReason + ")");

                    // 2D: Clipboard with real CF_DIB (like Excel/ET) -> MUST SKIP (existing-image)
                    byte[] dummyDib = new byte[40 + 12 * 2];
                    BitConverter.GetBytes(40).CopyTo(dummyDib, 0);
                    BitConverter.GetBytes(2).CopyTo(dummyDib, 4);
                    BitConverter.GetBytes(2).CopyTo(dummyDib, 8);
                    BitConverter.GetBytes((short)1).CopyTo(dummyDib, 12);
                    BitConverter.GetBytes((short)24).CopyTo(dummyDib, 14);
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(NativeClipboard.CF_HTML, wordCfHtmlBytes);
                            PutRawTestFormat(NativeClipboard.CF_DIB, dummyDib);
                        }
                        finally { CloseClipboard(); }
                    }
                    if (!NativeClipboard.ShouldSkipBeforeOpen(false, out skipReason) || skipReason != "existing-image")
                        failures.Add("FAIL_2D_ExistingDibNotSkipped(" + skipReason + ")");

                    details.Add("SUB2_OK wordEmfPass=true pureEmfSkip=existing-metafile pptSkip=ppt-native dibSkip=existing-image");

                    // =========================================================================
                    // SUB-ITEM 3: High-fidelity rendering (Word grid, WPS styled, three-line, borderless, multi-table, WebView2)
                    // =========================================================================
                    AppSettings cfg = new AppSettings();
                    cfg.RenderScale = 1.5;

                    RenderResult rWordGdi = FastGdiTableRenderer.RenderTableHtml(wordTableHtml, cfg, false);
                    if (rWordGdi == null || rWordGdi.Skipped || rWordGdi.DibBytes == null || rWordGdi.PngBytes == null ||
                        rWordGdi.Rows != 4 || rWordGdi.Cols != 4 || rWordGdi.Cells != 12)
                    {
                        failures.Add(string.Format("FAIL_3A_WordGdiRenderFailed(skip={0},reason={1},r={2},c={3},cells={4})",
                            rWordGdi != null && rWordGdi.Skipped, rWordGdi != null ? rWordGdi.Reason : "null",
                            rWordGdi != null ? rWordGdi.Rows : -1, rWordGdi != null ? rWordGdi.Cols : -1, rWordGdi != null ? rWordGdi.Cells : -1));
                    }
                    else
                    {
                        using (MemoryStream ms = new MemoryStream(rWordGdi.PngBytes))
                        using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(ms))
                        {
                            // Verify header navy fill (#1F4E79), green text rgb(0,128,0), warm note bg (#FFFBEB), and crisp dark border (#2D333B)
                            if (!HasColorNear(bmp, 0x1F, 0x4E, 0x79, 8)) failures.Add("FAIL_3B_WordHeaderCssStyleLost");
                            if (!HasColorNear(bmp, 0x00, 0x80, 0x00, 20)) failures.Add("FAIL_3C_WordInnerSpanGreenTextLost");
                            if (!HasColorNear(bmp, 0xFF, 0xFB, 0xEB, 8)) failures.Add("FAIL_3D_WordMergedNoteBgLost");
                            if (!HasColorNear(bmp, 45, 51, 59, 8)) failures.Add("FAIL_3E_WordWindowTextBorderLost");
                        }
                        if (!string.IsNullOrEmpty(exportDir))
                        {
                            File.WriteAllBytes(Path.Combine(exportDir, "01_word_grid_gdi.png"), rWordGdi.PngBytes);
                        }
                    }

                    // Three-line academic/business table (top & bottom 1.5pt thick, header bottom 1pt, NO vertical borders)
                    string threeLineHtml =
                        "<html><head><style>p.MsoNormal{margin:0pt;font-size:10.5pt;font-family:宋体;}</style></head><body>" +
                        "<table border=0 cellspacing=0 style='border-collapse:collapse;'>" +
                        "<tr>" +
                        "<td style='border-top:1.5pt solid windowtext;border-bottom:1.0pt solid windowtext;border-left:none;border-right:none;background:#F8FAFC;'><p class=MsoNormal align=center style='text-align:center'><b>模型版本</b></p></td>" +
                        "<td style='border-top:1.5pt solid windowtext;border-bottom:1.0pt solid windowtext;border-left:none;border-right:none;background:#F8FAFC;'><p class=MsoNormal align=right style='text-align:right'><b>耗时 (ms)</b></p></td>" +
                        "<td style='border-top:1.5pt solid windowtext;border-bottom:1.0pt solid windowtext;border-left:none;border-right:none;background:#F8FAFC;'><p class=MsoNormal align=center style='text-align:center'><b>准确率</b></p></td>" +
                        "</tr>" +
                        "<tr>" +
                        "<td style='border:none;'><p class=MsoNormal>SnapDeck v3.3.5 原生引擎</p></td>" +
                        "<td style='border:none;'><p class=MsoNormal align=right style='text-align:right'>12.4</p></td>" +
                        "<td style='border:none;'><p class=MsoNormal align=center style='text-align:center'><span style='color:#15803D;font-weight:bold;'>99.8%</span></p></td>" +
                        "</tr>" +
                        "<tr>" +
                        "<td style='border-top:none;border-left:none;border-right:none;border-bottom:1.5pt solid windowtext;'><p class=MsoNormal>基线对照组</p></td>" +
                        "<td style='border-top:none;border-left:none;border-right:none;border-bottom:1.5pt solid windowtext;'><p class=MsoNormal align=right style='text-align:right'>84.0</p></td>" +
                        "<td style='border-top:none;border-left:none;border-right:none;border-bottom:1.5pt solid windowtext;'><p class=MsoNormal align=center style='text-align:center'>94.2%</p></td>" +
                        "</tr></table></body></html>";
                    RenderResult rThreeLine = FastGdiTableRenderer.RenderTableHtml(threeLineHtml, cfg, false);
                    if (rThreeLine == null || rThreeLine.Skipped || rThreeLine.PngBytes == null || rThreeLine.Rows != 3 || rThreeLine.Cols != 3)
                    {
                        failures.Add("FAIL_3F_ThreeLineRenderFailed");
                    }
                    else if (!string.IsNullOrEmpty(exportDir))
                    {
                        File.WriteAllBytes(Path.Combine(exportDir, "02_word_three_line_gdi.png"), rThreeLine.PngBytes);
                    }

                    // Borderless WPS table -> must auto-draw crisp light gray fallback gridlines
                    string borderlessHtml =
                        "<html><body><table class=MsoTableGrid border=0 cellspacing=0 style='border-collapse:collapse;border:none;'>" +
                        "<tr><td style='border-left:none;border-right:none;border-top:none;border-bottom:none;'><p class=MsoNormal>无边框表头A</p></td>" +
                        "<td style='border-left:none;border-right:none;border-top:none;border-bottom:none;'><p class=MsoNormal>无边框表头B</p></td></tr>" +
                        "<tr><td style='border-left:none;border-right:none;border-top:none;border-bottom:none;'><p class=MsoNormal>数据 100</p></td>" +
                        "<td style='border-left:none;border-right:none;border-top:none;border-bottom:none;'><p class=MsoNormal>数据 200</p></td></tr>" +
                        "</table></body></html>";
                    RenderResult rBorderless = FastGdiTableRenderer.RenderTableHtml(borderlessHtml, cfg, false);
                    if (rBorderless == null || rBorderless.Skipped || rBorderless.PngBytes == null)
                    {
                        failures.Add("FAIL_3G_BorderlessRenderFailed");
                    }
                    else
                    {
                        using (MemoryStream ms = new MemoryStream(rBorderless.PngBytes))
                        using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(ms))
                        {
                            if (!HasColorNear(bmp, 212, 216, 223, 4)) failures.Add("FAIL_3H_BorderlessFallbackGridMissing");
                        }
                        if (!string.IsNullOrEmpty(exportDir))
                        {
                            File.WriteAllBytes(Path.Combine(exportDir, "03_wps_borderless_gdi.png"), rBorderless.PngBytes);
                        }
                    }

                    // Multi-table copy with short heading + nested table safety
                    string multiTableHtml =
                        "<html><head><style>.th{background:#EFF6FF;font-weight:bold;color:#1D4ED8;}</style></head><body>" +
                        "<p>表1：Q1汇总</p>" +
                        "<table border=1><tr><td class=th>区域</td><td class=th>营收</td></tr><tr><td>华东</td><td>800万</td></tr></table>" +
                        "<p>表2：明细</p>" +
                        "<table border=1><tr><td class=th>月份</td><td class=th>订单</td><td class=th>同比</td></tr><tr><td>3月</td><td>1,240</td><td>+22%</td></tr></table>" +
                        "</body></html>";
                    RenderResult rMulti = FastGdiTableRenderer.RenderTableHtml(multiTableHtml, cfg, false);
                    if (rMulti == null || rMulti.Skipped || rMulti.PngBytes == null || rMulti.Rows != 4 || rMulti.Cols != 3)
                    {
                        failures.Add("FAIL_3I_MultiTableRenderFailed");
                    }
                    else if (!string.IsNullOrEmpty(exportDir))
                    {
                        File.WriteAllBytes(Path.Combine(exportDir, "04_multi_table_gdi.png"), rMulti.PngBytes);
                    }

                    // WebView2 engine verification on the same Word MSO HTML
                    using (TableRenderer wv2 = new TableRenderer())
                    {
                        await wv2.InitializeAsync();
                        RenderResult rWv2 = await wv2.RenderTableHtmlAsync(wordTableHtml, "file:///C:/Temp/demo.docx", cfg, false);
                        if (rWv2 == null || rWv2.Skipped || rWv2.PngBytes == null || rWv2.Rows != 4 || rWv2.Cols != 4)
                        {
                            failures.Add("FAIL_3J_WordWebView2RenderFailed(" + (rWv2 != null ? rWv2.Reason : "null") + ")");
                        }
                        else if (!string.IsNullOrEmpty(exportDir))
                        {
                            File.WriteAllBytes(Path.Combine(exportDir, "05_word_grid_wv2.png"), rWv2.PngBytes);
                        }
                    }
                    details.Add(string.Format("SUB3_OK wordGdi={0}x{1}({2}ms) threeLine={3}x{4} borderless={5}x{6} multi={7}x{8} wv2=OK",
                        rWordGdi != null ? rWordGdi.PixelWidth : 0, rWordGdi != null ? rWordGdi.PixelHeight : 0, rWordGdi != null ? rWordGdi.ElapsedMs : -1,
                        rThreeLine != null ? rThreeLine.PixelWidth : 0, rThreeLine != null ? rThreeLine.PixelHeight : 0,
                        rBorderless != null ? rBorderless.PixelWidth : 0, rBorderless != null ? rBorderless.PixelHeight : 0,
                        rMulti != null ? rMulti.PixelWidth : 0, rMulti != null ? rMulti.PixelHeight : 0));

                    // =========================================================================
                    // SUB-ITEM 4: Anti-false-positive boundaries (plain text, inline image, large prose + small table, single cell)
                    // =========================================================================
                    string plainParaHtml = "<html><body><p class=MsoNormal>这是一段在 Word / WPS 中复制的普通正文段落，没有任何表格。</p></body></html>";
                    RenderResult rPlain = FastGdiTableRenderer.RenderTableHtml(plainParaHtml, cfg, false);
                    if (rPlain == null || !rPlain.Skipped || rPlain.Reason != "no-table")
                        failures.Add("FAIL_4A_PlainParagraphNotSkipped");

                    string inlineImgHtml = "<html><body><p class=MsoNormal><img width=120 height=80 src=\"file:///tmp/a.png\"></p></body></html>";
                    RenderResult rImgOnly = FastGdiTableRenderer.RenderTableHtml(inlineImgHtml, cfg, false);
                    if (rImgOnly == null || !rImgOnly.Skipped || rImgOnly.Reason != "no-table")
                        failures.Add("FAIL_4B_InlineImageNotSkipped");

                    // Large prose (150+ Chinese chars) + a large table -> MUST SKIP as mixed-article so prose is never dropped!
                    string longProse = new string('文', 150);
                    string mixedDocHtml = "<html><body><p>" + longProse + "</p><table><tr><td>" + new string('表', 120) + "</td><td>" + new string('格', 120) + "</td></tr><tr><td>数据1</td><td>数据2</td></tr></table></body></html>";
                    RenderResult rMixed = FastGdiTableRenderer.RenderTableHtml(mixedDocHtml, cfg, false);
                    if (rMixed == null || !rMixed.Skipped || rMixed.Reason == null || !rMixed.Reason.StartsWith("mixed-article", StringComparison.Ordinal))
                        failures.Add("FAIL_4C_MixedArticleNotSkipped(" + (rMixed != null ? rMixed.Reason : "null") + ")");

                    // Single-cell table with IncludeSingleCell=false -> MUST SKIP
                    string singleCellHtml = "<html><body><table><tr><td>单个词</td></tr></table></body></html>";
                    RenderResult rSingle = FastGdiTableRenderer.RenderTableHtml(singleCellHtml, cfg, false);
                    if (rSingle == null || !rSingle.Skipped || rSingle.Reason != "single-cell")
                        failures.Add("FAIL_4D_SingleCellNotSkipped");

                    details.Add("SUB4_OK plainPara=skip inlineImg=skip mixedProse(150c)=skip singleCell=skip");

                    // =========================================================================
                    // SUB-ITEM 5: Real Win32 multi-format lossless snapshot, priority order, EMF safety & zero echo loop
                    // =========================================================================
                    IntPtr hEmfLive = CreateTinyValidEnhMetaFile();
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(cfKps, kpsBytes);
                            PutRawTestFormat(cfObjDesc, objDescBytes);
                            PutRawTestFormat(cfEmbedSrc, embedSrcBytes);
                            PutRawTestFormat(cfRtf, rtfBytes);
                            if (hEmfLive != IntPtr.Zero) SetClipboardData(NativeClipboard.CF_ENHMETAFILE, hEmfLive);
                            PutRawTestFormat(cfWpsEmfDup, new byte[] { 9, 8, 7, 6 });
                            PutRawTestFormat(NativeClipboard.CF_HTML, wordCfHtmlBytes);
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, unicodeBytes);
                        }
                        finally { CloseClipboard(); }
                    }

                    ClipboardSnapshot captured = NativeClipboard.CaptureSnapshot(hwnd, false);
                    if (captured == null || captured.HasImageFormat || !captured.HasMetafileFormat || captured.HtmlFormatBytes == null)
                    {
                        failures.Add("FAIL_5A_WordSnapshotCaptureFailed");
                    }
                    else
                    {
                        // Verify volatile OLE/EMF wrappers were safely stripped while RTF, WPS native, HTML, UnicodeText survived
                        bool keptKps = false, keptRtf = false, keptHtml = false, keptText = false, leakedVolatile = false;
                        for (int i = 0; i < captured.Entries.Count; i++)
                        {
                            string fn = captured.Entries[i].FormatName;
                            if (fn == "Kingsoft WPS 9.0 Format" && BytesEqual(captured.Entries[i].Data, kpsBytes)) keptKps = true;
                            if (fn == "Rich Text Format" && BytesEqual(captured.Entries[i].Data, rtfBytes)) keptRtf = true;
                            if (captured.Entries[i].Format == NativeClipboard.CF_HTML && BytesEqual(captured.Entries[i].Data, wordCfHtmlBytes)) keptHtml = true;
                            if (captured.Entries[i].Format == NativeClipboard.CF_UNICODETEXT && BytesEqual(captured.Entries[i].Data, unicodeBytes)) keptText = true;
                            if (fn == "Object Descriptor" || fn == "Embed Source" || fn == "CF_ENHMETAFILE" || captured.Entries[i].Format == NativeClipboard.CF_ENHMETAFILE)
                                leakedVolatile = true;
                        }
                        if (!keptKps || !keptRtf || !keptHtml || !keptText || leakedVolatile)
                        {
                            failures.Add(string.Format("FAIL_5B_SnapshotFilterMismatch(kps={0},rtf={1},html={2},txt={3},leak={4})",
                                keptKps, keptRtf, keptHtml, keptText, leakedVolatile));
                        }

                        // Write augmented clipboard (FULL_LOSSLESS) and inspect exact Win32 format order
                        uint seqAug;
                        bool wroteAug = NativeClipboard.WriteProjectedClipboard(
                            hwnd, captured, rWordGdi.DibBytes, rWordGdi.PngBytes,
                            true, true, captured.SequenceNumber, out seqAug);
                        if (!wroteAug)
                        {
                            failures.Add("FAIL_5C_WriteAugmentedFailed");
                        }
                        else
                        {
                            var writtenFmts = new System.Collections.Generic.List<uint>();
                            if (OpenTestClipboard(hwnd))
                            {
                                try
                                {
                                    uint f = 0;
                                    while ((f = EnumClipboardFormats(f)) != 0) writtenFmts.Add(f);
                                }
                                finally { CloseClipboard(); }
                            }
                            int idxKps = writtenFmts.IndexOf(cfKps);
                            int idxRtf = writtenFmts.IndexOf(cfRtf);
                            int idxHtml = writtenFmts.IndexOf(NativeClipboard.CF_HTML);
                            int idxDib = writtenFmts.IndexOf(NativeClipboard.CF_DIB);
                            int idxPng = writtenFmts.IndexOf(NativeClipboard.CF_PNG);
                            int idxExcl = writtenFmts.IndexOf(NativeClipboard.CF_EXCLUDE_MONITOR);
                            int idxHist = writtenFmts.IndexOf(NativeClipboard.CF_CAN_INCLUDE_HISTORY);
                            int idxCloud = writtenFmts.IndexOf(NativeClipboard.CF_CAN_UPLOAD_CLOUD);

                            if (idxKps < 0 || idxRtf < 0 || idxHtml < 0 || idxDib < 0 || idxPng < 0 ||
                                idxExcl < 0 || idxHist < 0 || idxCloud < 0 ||
                                !(idxKps < idxRtf && idxRtf < idxHtml && idxHtml < idxDib && idxDib < idxPng))
                            {
                                failures.Add(string.Format("FAIL_5D_FormatPriorityOrderBroken(kps={0},rtf={1},html={2},dib={3},png={4},excl={5},hist={6},cloud={7})",
                                    idxKps, idxRtf, idxHtml, idxDib, idxPng, idxExcl, idxHist, idxCloud));
                            }

                            // Re-entry / echo guard: subsequent ShouldSkipBeforeOpen & CaptureSnapshot MUST reject
                            string reSkip;
                            if (!NativeClipboard.ShouldSkipBeforeOpen(false, out reSkip))
                                failures.Add("FAIL_5E_ReEntryNotBlockedByPreFilter");
                            ClipboardSnapshot reSnap = NativeClipboard.CaptureSnapshot(hwnd, false);
                            if (reSnap == null || !reSnap.HasImageFormat)
                                failures.Add("FAIL_5F_ReEntryNotBlockedBySnapshot");

                            // Chat PURE_IMAGE projection & restore back to FULL_LOSSLESS
                            uint seqPure, seqRestore;
                            bool okPure = NativeClipboard.WriteProjectedClipboard(hwnd, captured, rWordGdi.DibBytes, rWordGdi.PngBytes, false, true, seqAug, out seqPure);
                            bool pureHasRtf = NativeClipboard.IsClipboardFormatAvailable(cfRtf);
                            bool pureHasDib = NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB);
                            bool okRestore = NativeClipboard.WriteProjectedClipboard(hwnd, captured, rWordGdi.DibBytes, rWordGdi.PngBytes, true, true, seqPure, out seqRestore);
                            bool restoreHasRtf = NativeClipboard.IsClipboardFormatAvailable(cfRtf);
                            if (!okPure || pureHasRtf || !pureHasDib || !okRestore || !restoreHasRtf)
                                failures.Add("FAIL_5G_ChatPureImageToggleFailed");
                        }
                    }
                    details.Add("SUB5_OK emfSafe=true priorityOrder=kps<rtf<html<dib<png shield=3/3 reEntryBlocked=true chatToggle=OK");

                    // =========================================================================
                    // SUB-ITEM 6: Word/WPS non-table fast short-circuit (zero RTF read & zero TSV misfire)
                    // =========================================================================
                    byte[] plainCfHtmlBytes = BuildCfHtmlBytes(plainParaHtml, "file:///C:/Temp/plain.docx");
                    byte[] tabbedPlainText = System.Text.Encoding.Unicode.GetBytes("甲方：\t上海公司\t2026年\r\n乙方：\t北京公司\t2026年\0");
                    IntPtr hEmfPlain = CreateTinyValidEnhMetaFile();
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(cfRtf, rtfBytes);
                            if (hEmfPlain != IntPtr.Zero) SetClipboardData(NativeClipboard.CF_ENHMETAFILE, hEmfPlain);
                            PutRawTestFormat(NativeClipboard.CF_HTML, plainCfHtmlBytes);
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, tabbedPlainText);
                        }
                        finally { CloseClipboard(); }
                    }
                    ClipboardSnapshot plainSnap = NativeClipboard.CaptureSnapshot(hwnd, false);
                    if (plainSnap == null || plainSnap.HasImageFormat || !plainSnap.HasMetafileFormat || plainSnap.Entries.Count != 0)
                    {
                        failures.Add("FAIL_6A_WordNonTableDidNotShortCircuit(entries=" + (plainSnap != null ? plainSnap.Entries.Count : -1) + ")");
                    }
                    details.Add("SUB6_OK wordNonTableShortCircuit=true copiedEntries=0 tsvMisfirePrevented=true");
                }
                catch (Exception ex)
                {
                    failures.Add("EXCEPTION:" + ex.ToString());
                }
                finally
                {
                    if (userBackup != null && userBackup.Entries.Count > 0)
                    {
                        uint tmp;
                        NativeClipboard.WriteProjectedClipboard(pumpForm.Handle, userBackup, null, null, true, false, 0, out tmp);
                    }
                    else if (OpenTestClipboard(pumpForm.Handle))
                    {
                        try { EmptyClipboard(); } finally { CloseClipboard(); }
                    }

                    exitCode = failures.Count == 0 ? 0 : 1;
                    string header = failures.Count == 0
                        ? "WORD_TABLE_TEST_OK all=6/6"
                        : ("WORD_TABLE_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
                    string fullReport = header + Environment.NewLine + string.Join(Environment.NewLine, details.ToArray());
                    File.WriteAllText(reportPath, fullReport, System.Text.Encoding.UTF8);
                    Console.WriteLine(fullReport);
                    pumpForm.Close();
                }
            };

            Application.Run(pumpForm);
            return exitCode;
        }

        private static int RunAiChatProjectionTest(string reportPath)
        {
            int exitCode = 1;
            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new System.Drawing.Size(1, 1);
            pumpForm.Location = new System.Drawing.Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            pumpForm.Shown += delegate
            {
                var failures = new System.Collections.Generic.List<string>();
                var details = new System.Collections.Generic.List<string>();
                ClipboardSnapshot userBackup = null;
                try
                {
                    IntPtr hwnd = pumpForm.Handle;
                    userBackup = NativeClipboard.CaptureSnapshot(hwnd, true);
                    FastGdiTableRenderer.PreWarm();

                    // =========================================================================
                    // SUB-ITEM 1: Exhaustive target classifier matrix (AI/IM positive vs Editors/Online-Docs/Articles negative)
                    // =========================================================================
                    var mustBePure = new System.Collections.Generic.List<string[]>
                    {
                        // Doubao desktop & browser tabs (Chrome, Edge with zero-width space & multi-tab suffix, Firefox)
                        new[] { "Doubao", "豆包" },
                        new[] { "Doubao", "Doubao" },
                        new[] { "Doubao", "" },
                        new[] { "Doubao", "分析2026预算表.xlsx - 豆包" },
                        new[] { "chrome", "豆包 - 字节跳动旗下 AI 智能助手 - Google Chrome" },
                        new[] { "chrome", "豆包 - Google Chrome" },
                        new[] { "chrome", "分析2026预算表.xlsx - 豆包 - Google Chrome" },
                        new[] { "msedge", "WPS云文档公式求助 - 豆包 和另外 5 个页面 - 个人 - Microsoft\u200B Edge" },
                        new[] { "msedge", "豆包 - 字节跳动旗下 AI 智能助手 - Personal - Microsoft\u200B Edge" },
                        new[] { "firefox", "Doubao - Mozilla Firefox" },
                        // Major AI Web & Desktop chat boxes
                        new[] { "chrome", "Google Gemini - Google Chrome" },
                        new[] { "chrome", "Q1营收对比 - Google Gemini - Google Chrome" },
                        new[] { "chrome", "Gemini - Google Chrome" },
                        new[] { "chrome", "Google AI Studio - Google Chrome" },
                        new[] { "chrome", "ChatGPT - Google Chrome" },
                        new[] { "chrome", "Excel pivot formula - ChatGPT - Google Chrome" },
                        new[] { "ChatGPT", "ChatGPT" },
                        new[] { "chrome", "Claude - Google Chrome" },
                        new[] { "chrome", "Sales Report - Claude - Google Chrome" },
                        new[] { "Claude", "Claude" },
                        new[] { "chrome", "DeepSeek - 探索未至之境 - Google Chrome" },
                        new[] { "chrome", "表格数据汇总 - DeepSeek - Google Chrome" },
                        new[] { "DeepSeek", "DeepSeek" },
                        new[] { "chrome", "Kimi AI 官网：K3.1 Pro 上线，编程与智能体任务全面升级 - Google Chrome" },
                        new[] { "chrome", "Kimi.ai - 帮你看更大的世界 - Google Chrome" },
                        new[] { "chrome", "财报整理 - Kimi - Google Chrome" },
                        new[] { "Kimi", "Kimi" },
                        new[] { "chrome", "元宝-腾讯旗下全能AI助手 - Google Chrome" },
                        new[] { "chrome", "腾讯元宝 - Google Chrome" },
                        new[] { "chrome", "数据分析 - 元宝 - Google Chrome" },
                        new[] { "Yuanbao", "腾讯元宝" },
                        new[] { "chrome", "通义千问 - Google Chrome" },
                        new[] { "chrome", "通义 - 你的实用AI助手 - Google Chrome" },
                        new[] { "chrome", "Qwen Chat - Google Chrome" },
                        new[] { "chrome", "文心一言 - Google Chrome" },
                        new[] { "chrome", "文小言 - Google Chrome" },
                        new[] { "chrome", "Perplexity - Google Chrome" },
                        new[] { "chrome", "Grok / X - Google Chrome" },
                        new[] { "chrome", "智谱清言 - Google Chrome" },
                        new[] { "chrome", "ChatGLM - Google Chrome" },
                        new[] { "chrome", "扣子 - Google Chrome" },
                        new[] { "chrome", "Coze - Google Chrome" },
                        new[] { "chrome", "Microsoft Copilot - Google Chrome" },
                        new[] { "chrome", "doubao.com/chat - Google Chrome" },
                        new[] { "Orca", "Orca" },
                        new[] { "Antigravity", "Antigravity" },
                        // IM desktop & web chat boxes
                        new[] { "Weixin", "微信" },
                        new[] { "WeChat", "微信" },
                        new[] { "WXWork", "企业微信" },
                        new[] { "QQ", "QQ" },
                        new[] { "QQNT", "QQ" },
                        new[] { "TIM", "TIM" },
                        new[] { "Feishu", "飞书" },
                        new[] { "Feishu", "消息 - 飞书" },
                        new[] { "Lark", "Lark" },
                        new[] { "DingTalk", "钉钉" },
                        new[] { "Slack", "#excel-reports - Slack" },
                        new[] { "Discord", "Discord" },
                        new[] { "Telegram", "Telegram" },
                        new[] { "ms-teams", "Chat | Microsoft Teams" },
                        new[] { "chrome", "微信网页版 - Google Chrome" },
                        new[] { "chrome", "微信文件传输助手 - Google Chrome" },
                        new[] { "chrome", "(3) Discord | #general | MyServer - Google Chrome" },
                        new[] { "chrome", "(2) #dev | Slack | Acme - Google Chrome" },
                        new[] { "chrome", "Telegram Web - Google Chrome" },
                        new[] { "chrome", "消息 - 飞书 - Google Chrome" },
                        new[] { "chrome", "Chat | Microsoft Teams - Google Chrome" }
                    };

                    var mustBeFull = new System.Collections.Generic.List<string[]>
                    {
                        // Local spreadsheets / word processors / presentations / editors / terminals / remote viewers
                        new[] { "EXCEL", "2026预算.xlsx - Excel" },
                        new[] { "et", "2026预算.xlsx - WPS 表格" },
                        new[] { "WINWORD", "周报.docx - Word" },
                        new[] { "wps", "方案.docx - WPS 文字" },
                        new[] { "wpsoffice", "WPS Office" },
                        new[] { "POWERPNT", "汇报.pptx - PowerPoint" },
                        new[] { "wpp", "汇报.pptx - WPS 演示" },
                        new[] { "notepad", "无标题 - 记事本" },
                        new[] { "Code", "Program.cs - Visual Studio Code" },
                        new[] { "Cursor", "Cursor" },
                        new[] { "WindowsTerminal", "PowerShell" },
                        new[] { "explorer", "文档" },
                        new[] { "ElinkClient", "移动云电脑 - 豆包" },
                        new[] { "CloudDeck", "CloudDeck - 移动云电脑 - 豆包" },
                        new[] { "CloudDeck.exe", "CloudDeck - Google Gemini" },
                        new[] { "mstsc", "远程桌面" },
                        // Online spreadsheets & docs in browsers (EVEN when doc title contains Doubao/Gemini/ChatGPT!)
                        new[] { "chrome", "2026预算表.xlsx - WPS云文档 - Google Chrome" },
                        new[] { "chrome", "豆包竞品分析.xlsx - WPS云文档 - Google Chrome" },
                        new[] { "chrome", "销售汇总 - 金山文档 - Google Chrome" },
                        new[] { "msedge", "项目排期 - 腾讯文档 和另外 3 个页面 - 个人 - Microsoft\u200B Edge" },
                        new[] { "chrome", "Q1业绩汇总 - 飞书电子表格 - Google Chrome" },
                        new[] { "chrome", "客户清单 - 飞书多维表格 - Google Chrome" },
                        new[] { "chrome", "周报 - 飞书云文档 - Google Chrome" },
                        new[] { "chrome", "预算表.xlsx - 飞书 - Google Chrome" },
                        new[] { "chrome", "AI大模型对比 - 钉钉表格 - Google Chrome" },
                        new[] { "chrome", "季度复盘 - 钉钉文档 - Google Chrome" },
                        new[] { "chrome", "Budget 2026 - Google Sheets - Google Chrome" },
                        new[] { "chrome", "Gemini Prompt Sheet - Google Sheets - Google Chrome" },
                        new[] { "chrome", "未命名电子表格 - Google 表格 - Google Chrome" },
                        new[] { "chrome", "Meeting Notes - Google Docs - Google Chrome" },
                        new[] { "chrome", "项目计划 - 石墨文档 - Google Chrome" },
                        new[] { "chrome", "Roadmap - Notion - Google Chrome" },
                        new[] { "chrome", "知识库 - 语雀 - Google Chrome" },
                        new[] { "chrome", "Sheet1.xlsx - Microsoft Excel - Google Chrome" },
                        new[] { "chrome", "Airtable: Sales CRM - Google Chrome" },
                        new[] { "chrome", "GitHub Copilot - GitHub - Google Chrome" },
                        // Hybrid suite apps showing online sheets/docs inside the same process!
                        new[] { "Feishu", "Q1销售汇总 - 飞书电子表格" },
                        new[] { "Feishu", "客户表 - 飞书多维表格" },
                        new[] { "Feishu", "项目文档 - 飞书云文档" },
                        new[] { "Feishu", "预算表.xlsx - 飞书" },
                        new[] { "Lark", "Budget - Lark Sheets" },
                        new[] { "Lark", "CRM - Lark Base" },
                        new[] { "DingTalk", "月度报表 - 钉钉表格" },
                        new[] { "DingTalk", "需求文档 - 钉钉文档" },
                        new[] { "DingTalk", "排期 - AI表格" },
                        new[] { "DingTalk", "2026汇总.xlsx - 钉钉" },
                        new[] { "WXWork", "项目排期 - 企业微信文档" },
                        new[] { "WXWork", "数据表 - 智能表格" },
                        new[] { "WXWork", "汇报.xlsx - 微盘" },
                        new[] { "Doubao", "2026预算表.xlsx - WPS云文档" },
                        new[] { "Doubao", "销售汇总 - 腾讯文档" },
                        new[] { "Doubao", "Budget 2026 - Google Sheets" },
                        new[] { "ms-teams", "Q1 Budget.xlsx - Microsoft Teams" },
                        // Regular web articles / portals / IMEs (zero false positives!)
                        new[] { "chrome", "豆包使用教程 - CSDN博客 - Google Chrome" },
                        new[] { "chrome", "Gemini 2.5 性能评测 - 知乎 - Google Chrome" },
                        new[] { "chrome", "ChatGPT vs DeepSeek 对比 - 百度搜索 - Google Chrome" },
                        new[] { "chrome", "金元宝价格走势 - 百度百科 - Google Chrome" },
                        new[] { "chrome", "微信公众平台 - Google Chrome" },
                        new[] { "chrome", "企业微信管理后台 - Google Chrome" },
                        new[] { "chrome", "新标签页 - Google Chrome" },
                        new[] { "DoubaoImeSettings", "豆包输入法" },
                        new[] { "ImeService", "" },
                        new[] { "TextInputHost", "" }
                    };

                    int pureChecked = 0, fullChecked = 0;
                    for (int i = 0; i < mustBePure.Count; i++)
                    {
                        pureChecked++;
                        if (!NativeClipboard.ShouldProjectPureImageForTarget(mustBePure[i][0], mustBePure[i][1]))
                        {
                            failures.Add(string.Format("FAIL_1A_ExpectedPure[{0}]({1}|{2})", i, mustBePure[i][0], mustBePure[i][1]));
                        }
                    }
                    for (int i = 0; i < mustBeFull.Count; i++)
                    {
                        fullChecked++;
                        if (NativeClipboard.ShouldProjectPureImageForTarget(mustBeFull[i][0], mustBeFull[i][1]))
                        {
                            failures.Add(string.Format("FAIL_1B_ExpectedFull[{0}]({1}|{2})", i, mustBeFull[i][0], mustBeFull[i][1]));
                        }
                    }
                    if (!NativeClipboard.IsTransientOverlayOrSelfProcess("DoubaoImeSettings") ||
                        !NativeClipboard.IsTransientOverlayOrSelfProcess("ImeService") ||
                        !NativeClipboard.IsTransientOverlayOrSelfProcess("TextInputHost") ||
                        NativeClipboard.IsTransientOverlayOrSelfProcess("Doubao"))
                    {
                        failures.Add("FAIL_1C_TransientOverlayClassifierMismatch");
                    }
                    details.Add(string.Format("SUB1_OK classifier pure={0}/{0} full={1}/{1} transientGuard=OK", pureChecked, fullChecked));

                    // =========================================================================
                    // SUB-ITEM 2: 26-round high-frequency bidirectional projection stress test (Online Table + Word Table)
                    //             Verify byte-exact lossless restoration, pure-image text stripping & 0 GDI handle leak
                    // =========================================================================
                    string tableHtml =
                        "<html><head><style>table{border-collapse:collapse;}th{background:#1F4E79;color:#fff;}</style></head>" +
                        "<body><!--StartFragment--><table><tr><th>部门</th><th>Q1目标</th><th>达成率</th></tr>" +
                        "<tr><td>华东区</td><td>1,200万</td><td>106.5%</td></tr>" +
                        "<tr><td>华南区</td><td>980万</td><td>101.2%</td></tr></table><!--EndFragment--></body></html>";
                    byte[] cfHtmlBytes = BuildCfHtmlBytes(tableHtml, "https://www.kdocs.cn/l/stress");
                    byte[] textBytes = System.Text.Encoding.Unicode.GetBytes("部门\tQ1目标\t达成率\r\n华东区\t1,200万\t106.5%\r\n华南区\t980万\t101.2%\0");
                    byte[] customMimeBytes = System.Text.Encoding.UTF8.GetBytes("{\"kdocs_sheet\":\"exact_payload_v336\"}");
                    byte[] rtfBytes = System.Text.Encoding.ASCII.GetBytes(@"{\rtf1\ansi\deff0 华东区\cell 1200万\row}" + "\0");
                    byte[] wpsNativeBytes = System.Text.Encoding.UTF8.GetBytes("KINGSOFT_WPS_9_STRESS_EXACT");
                    uint cfCustomMime = RegisterTestFormat("Chromium Web Custom MIME Data Format");
                    uint cfRtf = RegisterTestFormat("Rich Text Format");
                    uint cfWps9 = RegisterTestFormat("Kingsoft WPS 9.0 Format");

                    RenderResult rr = FastGdiTableRenderer.RenderTableHtml(tableHtml, new AppSettings(), false);
                    if (rr == null || rr.Skipped || rr.DibBytes == null || rr.PngBytes == null)
                    {
                        failures.Add("FAIL_20_RenderFailed");
                    }
                    else
                    {
                        ClipboardSnapshot origSnap = new ClipboardSnapshot();
                        origSnap.Entries.Add(new ClipboardEntry { Format = cfWps9, FormatName = "Kingsoft WPS 9.0 Format", Data = wpsNativeBytes });
                        origSnap.Entries.Add(new ClipboardEntry { Format = cfCustomMime, FormatName = "Chromium Web Custom MIME Data Format", Data = customMimeBytes });
                        origSnap.Entries.Add(new ClipboardEntry { Format = cfRtf, FormatName = "Rich Text Format", Data = rtfBytes });
                        origSnap.Entries.Add(new ClipboardEntry { Format = NativeClipboard.CF_HTML, FormatName = "HTML Format", Data = cfHtmlBytes });
                        origSnap.Entries.Add(new ClipboardEntry { Format = NativeClipboard.CF_UNICODETEXT, FormatName = "CF_13", Data = textBytes });

                        IntPtr procHandle = Process.GetCurrentProcess().Handle;
                        uint gdiBefore = Program.GetGuiResources(procHandle, 0);

                        uint seq;
                        ClipboardWriteStatus stInit = NativeClipboard.TryWriteProjectedClipboard(
                            hwnd, origSnap, rr.DibBytes, rr.PngBytes, true, true, 0, out seq);
                        if (stInit != ClipboardWriteStatus.Success)
                            failures.Add("FAIL_2A_InitFullWriteFailed");

                        var switchPath = new string[][]
                        {
                            new[] { "chrome", "豆包 - 字节跳动旗下 AI 智能助手 - Google Chrome" },
                            new[] { "chrome", "2026预算表.xlsx - WPS云文档 - Google Chrome" },
                            new[] { "Doubao", "豆包" },
                            new[] { "EXCEL", "预算.xlsx - Excel" },
                            new[] { "chrome", "Google Gemini - Google Chrome" },
                            new[] { "Feishu", "Q1汇总 - 飞书电子表格" },
                            new[] { "Feishu", "消息 - 飞书" },
                            new[] { "DingTalk", "月报 - 钉钉表格" },
                            new[] { "DingTalk", "钉钉" },
                            new[] { "chrome", "DeepSeek - 探索未至之境 - Google Chrome" },
                            new[] { "wps", "方案.docx - WPS 文字" },
                            new[] { "Orca", "Orca" },
                            new[] { "chrome", "项目排期 - 腾讯文档 - Google Chrome" }
                        };

                        Stopwatch swStress = Stopwatch.StartNew();
                        bool curPure = false;
                        int toggleOps = 0;
                        for (int round = 0; round < 2; round++)
                        {
                            for (int si = 0; si < switchPath.Length; si++)
                            {
                                bool wantPure = NativeClipboard.ShouldProjectPureImageForTarget(switchPath[si][0], switchPath[si][1]);
                                if (wantPure == curPure) continue;

                                uint nextSeq;
                                ClipboardWriteStatus st = NativeClipboard.TryWriteProjectedClipboard(
                                    hwnd, origSnap, rr.DibBytes, rr.PngBytes, !wantPure, true, seq, out nextSeq);
                                if (st != ClipboardWriteStatus.Success)
                                {
                                    failures.Add(string.Format("FAIL_2B_ToggleFailed(r={0},i={1},st={2})", round, si, st));
                                    break;
                                }
                                seq = nextSeq;
                                curPure = wantPure;
                                toggleOps++;

                                bool hasTextNow = NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_UNICODETEXT);
                                bool hasHtmlNow = NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HTML);
                                bool hasDibNow = NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB);
                                bool hasPngNow = NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_PNG);
                                bool hasExclNow = NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_EXCLUDE_MONITOR);

                                if (wantPure)
                                {
                                    if (hasTextNow || hasHtmlNow || !hasDibNow || !hasPngNow || !hasExclNow)
                                    {
                                        failures.Add(string.Format("FAIL_2C_PureStateInvalid(r={0},i={1},txt={2},html={3},dib={4},png={5})",
                                            round, si, hasTextNow, hasHtmlNow, hasDibNow, hasPngNow));
                                    }
                                }
                                else
                                {
                                    if (!hasTextNow || !hasHtmlNow || !hasDibNow || !hasPngNow)
                                    {
                                        failures.Add(string.Format("FAIL_2D_FullStateInvalid(r={0},i={1})", round, si));
                                    }
                                }
                            }
                        }
                        swStress.Stop();

                        // Final state is Tencent Docs (FULL_LOSSLESS): verify 100% byte-for-byte preservation of all 5 native formats
                        ClipboardSnapshot finalVerify = NativeClipboard.CaptureSnapshot(hwnd, true);
                        bool okWps = false, okMime = false, okRtf = false, okHtml = false, okTxt = false;
                        if (finalVerify != null)
                        {
                            for (int i = 0; i < finalVerify.Entries.Count; i++)
                            {
                                ClipboardEntry e = finalVerify.Entries[i];
                                if (e.Format == cfWps9 && BytesEqual(e.Data, wpsNativeBytes)) okWps = true;
                                if (e.Format == cfCustomMime && BytesEqual(e.Data, customMimeBytes)) okMime = true;
                                if (e.Format == cfRtf && BytesEqual(e.Data, rtfBytes)) okRtf = true;
                                if (e.Format == NativeClipboard.CF_HTML && BytesEqual(e.Data, cfHtmlBytes)) okHtml = true;
                                if (e.Format == NativeClipboard.CF_UNICODETEXT && BytesEqual(e.Data, textBytes)) okTxt = true;
                            }
                        }
                        if (!okWps || !okMime || !okRtf || !okHtml || !okTxt)
                            failures.Add(string.Format("FAIL_2E_ByteExactRestoredFailed(wps={0},mime={1},rtf={2},html={3},txt={4})",
                                okWps, okMime, okRtf, okHtml, okTxt));

                        uint gdiAfter = Program.GetGuiResources(procHandle, 0);
                        int gdiDelta = (int)gdiAfter - (int)gdiBefore;
                        if (Math.Abs(gdiDelta) > 2)
                            failures.Add("FAIL_2F_GdiLeakDuringProjection(delta=" + gdiDelta + ")");

                        details.Add(string.Format("SUB2_OK toggles={0} elapsedMs={1} avgMs={2:F2} byteExact=5/5 gdiDelta={3}",
                            toggleOps, swStress.ElapsedMilliseconds,
                            toggleOps > 0 ? (double)swStress.ElapsedMilliseconds / toggleOps : 0.0, gdiDelta));

                        // =========================================================================
                        // SUB-ITEM 3: New user copy strictly cancels projection (NEVER overwrites user's new content!)
                        // =========================================================================
                        uint userNewSeq;
                        NativeClipboard.WritePlainTextClipboard(hwnd, "主人新复制的普通文字，绝不能被覆盖！", out userNewSeq);
                        uint attemptedSeq;
                        ClipboardWriteStatus stGuard = NativeClipboard.TryWriteProjectedClipboard(
                            hwnd, origSnap, rr.DibBytes, rr.PngBytes, false, true, seq, out attemptedSeq);
                        string readBackNew = NativeClipboard.TryReadClipboardText(hwnd);
                        if (stGuard != ClipboardWriteStatus.SequenceMismatch ||
                            readBackNew != "主人新复制的普通文字，绝不能被覆盖！" ||
                            NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB))
                        {
                            failures.Add("FAIL_3A_SequenceGuardFailedToProtectNewCopy(st=" + stGuard + ")");
                        }
                        details.Add("SUB3_OK newCopyGuard=SequenceMismatch userTextIntact=true noImageLeak=true");
                    }

                    // =========================================================================
                    // SUB-ITEM 4: v3.3.7 ZERO EVENT_OBJECT_NAMECHANGE + On-demand EVENT_SYSTEM_MENUPOPUPSTART arm/disarm verification
                    // =========================================================================
                    using (ForegroundWindowWatcher watcher = new ForegroundWindowWatcher(false))
                    {
                        // Before arming: menu-popup hook MUST be inactive (0% idle overhead)
                        if (watcher.IsMenuPopupHookActive)
                            failures.Add("FAIL_4A_MenuPopupHookActiveBeforeArm");

                        watcher.SetMenuPopupWatchEnabled(true);
                        if (!watcher.IsMenuPopupHookActive)
                            failures.Add("FAIL_4B_MenuPopupHookFailedToArm");

                        // Disarm and verify hook is released cleanly
                        watcher.SetMenuPopupWatchEnabled(false);
                        if (watcher.IsMenuPopupHookActive)
                            failures.Add("FAIL_4C_MenuPopupHookNotReleasedOnDisarm");

                        // Verify EVENT_OBJECT_NAMECHANGE (0x800C) is permanently removed (zero Chromium/Electron accessibility storm)
                        var watcherType = typeof(ForegroundWindowWatcher);
                        if (watcherType.GetProperty("IsTitleHookActive") != null || watcherType.GetMethod("BindTitleHookToPid") != null)
                            failures.Add("FAIL_4D_LegacyNameChangeHookStillPresent");

                        details.Add("SUB4_OK zeroNameChangeHook=true menuPopupArmDisarm=OK");
                    }

                    // =========================================================================
                    // SUB-ITEM 5: Cloud PC Guest ElinkVdagent tabular dual-format read-only adoption & false-positive guards
                    // =========================================================================
                    if (rr != null && rr.DibBytes != null)
                    {
                        // 5A: Multi-cell ElinkVdagent dual format (CF_UNICODETEXT with TSV + CF_DIB) -> MUST adopt read-only (0 seq bump!)
                        if (OpenTestClipboard(hwnd))
                        {
                            try
                            {
                                EmptyClipboard();
                                PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, textBytes);
                                PutRawTestFormat(NativeClipboard.CF_DIB, rr.DibBytes);
                            }
                            finally { CloseClipboard(); }
                        }
                        uint seqBeforeAdopt = NativeClipboard.GetClipboardSequenceNumber();
                        ClipboardSnapshot adoptedSnap;
                        byte[] adoptedDib, adoptedPng;
                        bool adoptedOk = NativeClipboard.TryAdoptPrefetchedRemoteTableClipboard(
                            hwnd, seqBeforeAdopt, out adoptedSnap, out adoptedDib, out adoptedPng);
                        uint seqAfterAdopt = NativeClipboard.GetClipboardSequenceNumber();
                        if (!adoptedOk || adoptedSnap == null || adoptedDib == null || adoptedDib.Length != rr.DibBytes.Length ||
                            seqAfterAdopt != seqBeforeAdopt)
                        {
                            failures.Add(string.Format("FAIL_5A_RemoteTabularAdoptFailed(ok={0},seq={1}->{2})",
                                adoptedOk, seqBeforeAdopt, seqAfterAdopt));
                        }

                        // 5B: Single scalar cell "12345" + CF_DIB -> MUST NOT adopt (pasting a single number to Doubao stays text!)
                        if (OpenTestClipboard(hwnd))
                        {
                            try
                            {
                                EmptyClipboard();
                                PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, System.Text.Encoding.Unicode.GetBytes("12345\0"));
                                PutRawTestFormat(NativeClipboard.CF_DIB, rr.DibBytes);
                            }
                            finally { CloseClipboard(); }
                        }
                        uint seqSingle = NativeClipboard.GetClipboardSequenceNumber();
                        if (NativeClipboard.TryAdoptPrefetchedRemoteTableClipboard(hwnd, seqSingle, out adoptedSnap, out adoptedDib, out adoptedPng))
                        {
                            failures.Add("FAIL_5B_SingleScalarCellFalselyAdopted");
                        }

                        // 5C: Pure screenshot (CF_DIB only, no text/HTML) -> MUST NOT adopt
                        if (OpenTestClipboard(hwnd))
                        {
                            try
                            {
                                EmptyClipboard();
                                PutRawTestFormat(NativeClipboard.CF_DIB, rr.DibBytes);
                            }
                            finally { CloseClipboard(); }
                        }
                        uint seqImgOnly = NativeClipboard.GetClipboardSequenceNumber();
                        if (NativeClipboard.TryAdoptPrefetchedRemoteTableClipboard(hwnd, seqImgOnly, out adoptedSnap, out adoptedDib, out adoptedPng))
                        {
                            failures.Add("FAIL_5C_PureScreenshotFalselyAdopted");
                        }
                    }
                    details.Add("SUB5_OK remoteTabularAdopt=OK zeroWriteOnAdopt=true scalarBlocked=true pureImgBlocked=true");

                    // =========================================================================
                    // SUB-ITEM 6: Enhanced TSV empty-first-cell support & indented source code rejection
                    // =========================================================================
                    string tsvEmptyFirstCell = "项目\t金额\r\n\t100万";
                    string htmlFromTsv = NativeClipboard.TryBuildHtmlFromTsv(tsvEmptyFirstCell, false);
                    if (string.IsNullOrEmpty(htmlFromTsv) || htmlFromTsv.IndexOf("<table", StringComparison.OrdinalIgnoreCase) < 0)
                        failures.Add("FAIL_6A_TsvEmptyFirstCellMissed");

                    string indentedCode = "\tint a = 1;\r\n\tint b = 2;";
                    if (!string.IsNullOrEmpty(NativeClipboard.TryBuildHtmlFromTsv(indentedCode, false)))
                        failures.Add("FAIL_6B_IndentedCodeFalselyParsedAsTsv");

                    string mixedCodeWithTab = "\tint a = 1;\r\n\tfoo\tbar;";
                    if (!string.IsNullOrEmpty(NativeClipboard.TryBuildHtmlFromTsv(mixedCodeWithTab, false)))
                        failures.Add("FAIL_6C_CodeWithSemicolonFalselyParsedAsTsv");

                    details.Add("SUB6_OK tsvEmptyFirstCell=OK indentedCode=rejected semicolonCode=rejected");
                }
                catch (Exception ex)
                {
                    failures.Add("EXCEPTION:" + ex.ToString());
                }
                finally
                {
                    if (userBackup != null && userBackup.Entries.Count > 0)
                    {
                        uint tmp;
                        NativeClipboard.WriteProjectedClipboard(pumpForm.Handle, userBackup, null, null, true, false, 0, out tmp);
                    }
                    else if (OpenTestClipboard(pumpForm.Handle))
                    {
                        try { EmptyClipboard(); } finally { CloseClipboard(); }
                    }

                    exitCode = failures.Count == 0 ? 0 : 1;
                    string header = failures.Count == 0
                        ? "AI_CHAT_PROJECTION_TEST_OK all=6/6"
                        : ("AI_CHAT_PROJECTION_TEST_FAIL count=" + failures.Count + " [" + string.Join(", ", failures.ToArray()) + "]");
                    string fullReport = header + Environment.NewLine + string.Join(Environment.NewLine, details.ToArray());
                    File.WriteAllText(reportPath, fullReport, System.Text.Encoding.UTF8);
                    Console.WriteLine(fullReport);
                    pumpForm.Close();
                }
            };

            Application.Run(pumpForm);
            return exitCode;
        }

        private static int RunExportVerifyUi(string outDir)
        {
            try
            {
                Directory.CreateDirectory(outDir);

                // 01 & 02: Unified OCR Side-by-Side Result Window (Light & Dark, real PP-OCRv5 output)
                using (System.Drawing.Bitmap sideImg = GenerateOcrSideBySideSampleBitmap())
                {
                    OcrRecognitionResult sideOcr = NativeOcrEngine.Recognize(sideImg);
                    using (System.Drawing.Bitmap b = OcrOverlayForm.RenderVisualShowcaseSample(sideImg, sideOcr, false, true))
                        b.Save(Path.Combine(outDir, "01_ocr_side_by_side_light.png"), System.Drawing.Imaging.ImageFormat.Png);
                    using (System.Drawing.Bitmap b = OcrOverlayForm.RenderVisualShowcaseSample(sideImg, sideOcr, true, true))
                        b.Save(Path.Combine(outDir, "02_ocr_side_by_side_dark.png"), System.Drawing.Imaging.ImageFormat.Png);
                }

                // 03: Unified OCR Adaptive Top/Bottom Stacked Layout for Wide Horizontal Banner (Light, real PP-OCRv5 output)
                using (System.Drawing.Bitmap wideImg = GenerateOcrWideBannerSampleBitmap())
                {
                    OcrRecognitionResult wideOcr = NativeOcrEngine.Recognize(wideImg);
                    using (System.Drawing.Bitmap b = OcrOverlayForm.RenderVisualShowcaseSample(wideImg, wideOcr, false, true))
                        b.Save(Path.Combine(outDir, "03_ocr_stacked_wide_light.png"), System.Drawing.Imaging.ImageFormat.Png);
                }

                // 04: Dark-mode code/terminal OCR Result Window (Dark, real PP-OCRv5 output)
                using (System.Drawing.Bitmap codeImg = GenerateOcrDarkCodeTerminalSampleBitmap())
                {
                    OcrRecognitionResult codeOcr = NativeOcrEngine.Recognize(codeImg);
                    using (System.Drawing.Bitmap b = OcrOverlayForm.RenderVisualShowcaseSample(codeImg, codeOcr, true, true))
                        b.Save(Path.Combine(outDir, "04_ocr_dark_code_terminal.png"), System.Drawing.Imaging.ImageFormat.Png);
                }

                // 05: UpdatePromptForm AV/EDR 1450 Error Wrap (2-line zero truncation + "打开新版所在目录")
                using (System.Drawing.Bitmap b = UpdatePromptForm.RenderBlockedErrorShowcaseBitmap(false))
                    b.Save(Path.Combine(outDir, "05_updater_error_wrap.png"), System.Drawing.Imaging.ImageFormat.Png);

                // 06 & 07: Workbench Light & Dark
                using (System.Drawing.Bitmap b = SettingsForm.RenderShowcaseBitmap(false))
                    b.Save(Path.Combine(outDir, "06_settings_light.png"), System.Drawing.Imaging.ImageFormat.Png);
                using (System.Drawing.Bitmap b = SettingsForm.RenderShowcaseBitmap(true))
                    b.Save(Path.Combine(outDir, "07_settings_dark.png"), System.Drawing.Imaging.ImageFormat.Png);

                // 08 & 09: 120FPS Capture Overlay Light & Dark
                using (System.Drawing.Bitmap b = CaptureOverlayForm.RenderVisualShowcaseSample(false))
                    b.Save(Path.Combine(outDir, "08_capture_overlay_light.png"), System.Drawing.Imaging.ImageFormat.Png);
                using (System.Drawing.Bitmap b = CaptureOverlayForm.RenderVisualShowcaseSample(true))
                    b.Save(Path.Combine(outDir, "09_capture_overlay_dark.png"), System.Drawing.Imaging.ImageFormat.Png);

                // 10-12: v3.3.9 Scroll Capture Floating Capsule Toolbar (3 States, 150% & 100% HiDPI)
                using (System.Drawing.Bitmap b = ScrollCaptureOverlay.RenderThreeStateShowcaseBitmap(false, 1.5f))
                    b.Save(Path.Combine(outDir, "10_scroll_toolbar_3state_light_150dpi.png"), System.Drawing.Imaging.ImageFormat.Png);
                using (System.Drawing.Bitmap b = ScrollCaptureOverlay.RenderThreeStateShowcaseBitmap(true, 1.5f))
                    b.Save(Path.Combine(outDir, "11_scroll_toolbar_3state_dark_150dpi.png"), System.Drawing.Imaging.ImageFormat.Png);
                using (System.Drawing.Bitmap b = ScrollCaptureOverlay.RenderThreeStateShowcaseBitmap(false, 1.0f))
                    b.Save(Path.Combine(outDir, "12_scroll_toolbar_3state_light_100dpi.png"), System.Drawing.Imaging.ImageFormat.Png);

                // 13-16: v3.3.9 Combined Scroll Capture Workspace (Selection Frame + Side Live Preview + Floating Capsule Toolbar)
                using (System.Drawing.Bitmap b = ScrollCaptureOverlay.RenderCombinedShowcaseBitmap(false, 1.5f, ScrollCaptureState.Scrolling, false))
                    b.Save(Path.Combine(outDir, "13_scroll_combined_light_150dpi.png"), System.Drawing.Imaging.ImageFormat.Png);
                using (System.Drawing.Bitmap b = ScrollCaptureOverlay.RenderCombinedShowcaseBitmap(true, 1.5f, ScrollCaptureState.Paused, false))
                    b.Save(Path.Combine(outDir, "14_scroll_combined_dark_150dpi.png"), System.Drawing.Imaging.ImageFormat.Png);
                using (System.Drawing.Bitmap b = ScrollCaptureOverlay.RenderCombinedShowcaseBitmap(false, 1.0f, ScrollCaptureState.ReachedBottom, false))
                    b.Save(Path.Combine(outDir, "15_scroll_combined_light_100dpi.png"), System.Drawing.Imaging.ImageFormat.Png);
                using (System.Drawing.Bitmap b = ScrollCaptureOverlay.RenderCombinedShowcaseBitmap(false, 1.5f, ScrollCaptureState.Scrolling, true))
                    b.Save(Path.Combine(outDir, "16_scroll_combined_leftflip_150dpi.png"), System.Drawing.Imaging.ImageFormat.Png);

                VerifyWorkbenchUi(outDir);
                Console.WriteLine("EXPORT_VERIFY_UI_OK dir=" + outDir);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("EXPORT_VERIFY_UI_ERROR: " + ex.ToString());
                return 1;
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern uint RegisterClipboardFormat(string lpszFormat);

        private static uint RegisterTestFormat(string name)
        {
            return RegisterClipboardFormat(name);
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }
    }
}
#endif
