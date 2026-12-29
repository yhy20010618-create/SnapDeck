using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Windows.Foundation;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace TableClipImg
{
    public sealed class OcrWordBox { public string Text, PrecedingSpace; public RectangleF Bounds; public int LineIndex, WordIndexInLine; }
    public sealed class OcrLineBox { public string FormattedText; public RectangleF Bounds; public List<OcrWordBox> Words = new List<OcrWordBox>(); }

    public sealed class OcrRecognitionResult
    {
        public bool Success, MissingLanguagePack, UsedFallbackEngine;
        public string ErrorMessage, LanguageTag, EngineName, EngineDisplayLabel, FallbackNotice, FullText;
        public long ElapsedMs;
        public List<OcrLineBox> Lines = new List<OcrLineBox>();
        public List<OcrWordBox> AllWords = new List<OcrWordBox>();
    }

    public static class NativeOcrEngine
    {
        public const string FallbackNoticeText = "当前为系统基础引擎（离线高精度引擎待联网自动下载）";

        public static OcrRecognitionResult Recognize(Bitmap sourceBitmap)
        {
            if (sourceBitmap == null || sourceBitmap.Width < 2 || sourceBitmap.Height < 2)
                return new OcrRecognitionResult { ErrorMessage = "图片尺寸过小，无法识别。" };
            if (OcrPackManager.IsPackReady())
            {
                OcrRecognitionResult onnx = OnnxOcrEngine.Recognize(sourceBitmap);
                if (onnx != null && onnx.Success) return onnx;
                AppLogger.Log("NativeOcrEngine: PP-OCRv5 fallback -> Windows.Media.Ocr: " + (onnx != null ? onnx.ErrorMessage : "null"));
            }
            return RecognizeWindowsFallback(sourceBitmap, FallbackNoticeText);
        }

        public static OcrRecognitionResult RecognizeWindowsFallback(Bitmap sourceBitmap, string fallbackNotice)
        {
            var output = new OcrRecognitionResult
            {
                EngineName = "Windows.Media.Ocr", EngineDisplayLabel = "系统基础 OCR", UsedFallbackEngine = true,
                FallbackNotice = string.IsNullOrEmpty(fallbackNotice) ? FallbackNoticeText : fallbackNotice
            };
            if (sourceBitmap == null || sourceBitmap.Width < 2 || sourceBitmap.Height < 2) { output.ErrorMessage = "图片尺寸过小，无法识别。"; return output; }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                string chosenLang;
                OcrEngine engine = CreateBestOcrEngine(out chosenLang);
                if (engine == null) { output.MissingLanguagePack = true; output.ErrorMessage = "当前系统未安装 Windows 离线 OCR 语言包，请在「Windows 设置 → 时间和语言 → 语言」中安装中文或英文语言包。"; return output; }
                output.LanguageTag = chosenLang;

                const int margin = 12;
                uint maxDim = OcrEngine.MaxImageDimension;
                float initScale = ((sourceBitmap.Width < 300 || sourceBitmap.Height < 140) && sourceBitmap.Width * 2 <= 4096 && sourceBitmap.Height * 2 <= 4096) ? 2f : 1f;
                float usedScale;
                OcrResult rawResult = RecognizeAtScale(engine, sourceBitmap, initScale, margin, maxDim, out usedScale);
                if (rawResult == null) { output.ErrorMessage = "文字识别超时，请重试。"; return output; }

                if (usedScale < 1.5f && sourceBitmap.Width * 2 <= 4096 && sourceBitmap.Height * 2 <= 4096 &&
                    (maxDim == 0 || (sourceBitmap.Width * 2 + margin * 2 <= maxDim && sourceBitmap.Height * 2 + margin * 2 <= maxDim)))
                {
                    int origLines = rawResult.Lines != null ? rawResult.Lines.Count : 0;
                    float medH = ComputeMedianLineHeight(rawResult);
                    if (origLines == 0 || (medH > 0f && medH < 25f))
                    {
                        float refScale;
                        OcrResult refined = RecognizeAtScale(engine, sourceBitmap, 2f, margin, maxDim, out refScale);
                        if (refined != null && refined.Lines != null && refined.Lines.Count >= origLines && refined.Lines.Count > 0)
                        { rawResult = refined; usedScale = refScale; }
                    }
                }

                BuildStructuredResult(rawResult, usedScale, margin, sourceBitmap.Width, sourceBitmap.Height, output);
                sw.Stop(); output.ElapsedMs = sw.ElapsedMilliseconds; output.Success = true;
                return output;
            }
            catch (Exception ex) { sw.Stop(); output.ElapsedMs = sw.ElapsedMilliseconds; AppLogger.Log("NativeOcrEngine error: " + ex.Message); output.ErrorMessage = "文字识别异常：" + ex.Message; return output; }
        }

        private static OcrResult RecognizeAtScale(OcrEngine engine, Bitmap src, float reqScale, int margin, uint maxDim, out float actualScale)
        {
            float scale = reqScale;
            int sw = (int)Math.Round(src.Width * scale), sh = (int)Math.Round(src.Height * scale);
            int ww = sw + margin * 2, wh = sh + margin * 2;
            if (maxDim > 0 && (ww > maxDim || wh > maxDim))
            {
                if (maxDim <= margin * 2) { actualScale = 0; return null; }
                int available = (int)maxDim - margin * 2;
                scale = (float)available / Math.Max(src.Width, src.Height);
                sw = Math.Max(1, Math.Min(available, (int)Math.Round(src.Width * scale)));
                sh = Math.Max(1, Math.Min(available, (int)Math.Round(src.Height * scale)));
                ww = sw + margin * 2; wh = sh + margin * 2;
            }
            actualScale = scale;

            using (Bitmap work = new Bitmap(ww, wh, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(work))
                {
                    Color pc = src.GetPixel(0, 0);
                    g.Clear(Color.FromArgb(255, pc.R, pc.G, pc.B));
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(margin, margin, sw, sh), new Rectangle(0, 0, src.Width, src.Height), GraphicsUnit.Pixel);
                }
                int rowBytes = ww * 4;
                byte[] bgra = new byte[rowBytes * wh];
                BitmapData bd = work.LockBits(new Rectangle(0, 0, ww, wh), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try { for (int y = 0; y < wh; y++) Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), bgra, y * rowBytes, rowBytes); }
                finally { work.UnlockBits(bd); }

                using (DataWriter writer = new DataWriter())
                {
                    writer.WriteBytes(bgra);
                    using (SoftwareBitmap sbmp = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8, ww, wh, BitmapAlphaMode.Premultiplied))
                        return AwaitWinRtOp(engine.RecognizeAsync(sbmp), 15000);
                }
            }
        }

        private static float ComputeMedianLineHeight(OcrResult res)
        {
            if (res == null || res.Lines == null || res.Lines.Count == 0) return 0f;
            var heights = new List<float>(res.Lines.Count);
            foreach (OcrLine line in res.Lines)
            {
                if (line == null || line.Words == null || line.Words.Count == 0) continue;
                float minY = float.MaxValue, maxY = float.MinValue;
                foreach (OcrWord w in line.Words) { float top = (float)w.BoundingRect.Y, bot = top + (float)w.BoundingRect.Height; if (top < minY) minY = top; if (bot > maxY) maxY = bot; }
                if (maxY > minY) heights.Add(maxY - minY);
            }
            if (heights.Count == 0) return 0f;
            heights.Sort();
            return heights[heights.Count / 2];
        }

        private static OcrEngine CreateBestOcrEngine(out string langTag)
        {
            langTag = "";
            var avail = OcrEngine.AvailableRecognizerLanguages;
            if (avail == null || avail.Count == 0) return null;
            foreach (string pfx in new string[] { "zh-Hans", "zh" })
            {
                foreach (Language l in avail)
                {
                    string t = l.LanguageTag ?? "";
                    if (t.StartsWith(pfx, StringComparison.OrdinalIgnoreCase)) { OcrEngine e = OcrEngine.TryCreateFromLanguage(l); if (e != null) { langTag = t; return e; } }
                }
            }
            OcrEngine prof = OcrEngine.TryCreateFromUserProfileLanguages();
            if (prof != null) { langTag = prof.RecognizerLanguage != null ? prof.RecognizerLanguage.LanguageTag : "profile"; return prof; }
            OcrEngine fb = OcrEngine.TryCreateFromLanguage(avail[0]);
            if (fb != null) langTag = avail[0].LanguageTag;
            return fb;
        }

        private static T AwaitWinRtOp<T>(IAsyncOperation<T> op, int timeoutMs)
        {
            using (ManualResetEventSlim done = new ManualResetEventSlim(false))
            {
                op.Completed = delegate { done.Set(); };
                if (!done.Wait(timeoutMs)) { try { op.Cancel(); } catch { } return default(T); }
                if (op.Status == AsyncStatus.Completed) return op.GetResults();
                if (op.ErrorCode != null) throw op.ErrorCode;
                return default(T);
            }
        }

        private static void BuildStructuredResult(OcrResult raw, float scale, int margin, int origW, int origH, OcrRecognitionResult output)
        {
            var lines = new List<OcrLineBox>();
            if (raw.Lines != null)
            {
                foreach (OcrLine line in raw.Lines)
                {
                    if (line == null || line.Words == null || line.Words.Count == 0) continue;
                    var lb = new OcrLineBox();
                    float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                    foreach (OcrWord w in line.Words)
                    {
                        if (w == null || string.IsNullOrEmpty(w.Text)) continue;
                        float rx = Math.Max(0f, Math.Min(origW - 1f, (float)((w.BoundingRect.X - margin) / scale)));
                        float ry = Math.Max(0f, Math.Min(origH - 1f, (float)((w.BoundingRect.Y - margin) / scale)));
                        float rw = Math.Max(2f, Math.Min(origW - rx, (float)(w.BoundingRect.Width / scale)));
                        float rh = Math.Max(2f, Math.Min(origH - ry, (float)(w.BoundingRect.Height / scale)));
                        RectangleF r = new RectangleF(rx, ry, rw, rh);
                        minX = Math.Min(minX, r.Left); minY = Math.Min(minY, r.Top); maxX = Math.Max(maxX, r.Right); maxY = Math.Max(maxY, r.Bottom);
                        lb.Words.Add(new OcrWordBox { Text = w.Text, Bounds = r });
                    }
                    if (lb.Words.Count == 0) continue;
                    lb.Words.Sort((a, b) => a.Bounds.X.CompareTo(b.Bounds.X));
                    lb.Bounds = new RectangleF(minX, minY, Math.Max(2f, maxX - minX), Math.Max(2f, maxY - minY));
                    lb.FormattedText = JoinWordsSmartCjk(lb.Words);
                    lines.Add(lb);
                }
            }
            lines.Sort(delegate(OcrLineBox a, OcrLineBox b)
            {
                float cyA = a.Bounds.Y + a.Bounds.Height * 0.5f, cyB = b.Bounds.Y + b.Bounds.Height * 0.5f;
                return Math.Abs(cyA - cyB) <= Math.Min(a.Bounds.Height, b.Bounds.Height) * 0.45f ? a.Bounds.X.CompareTo(b.Bounds.X) : cyA.CompareTo(cyB);
            });
            StringBuilder full = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                OcrLineBox lb = lines[i];
                for (int wi = 0; wi < lb.Words.Count; wi++) { lb.Words[wi].LineIndex = i; lb.Words[wi].WordIndexInLine = wi; output.AllWords.Add(lb.Words[wi]); }
                output.Lines.Add(lb);
                if (i > 0) full.AppendLine();
                full.Append(lb.FormattedText);
            }
            output.FullText = full.ToString();
        }

        public static string JoinWordsSmartCjk(IList<OcrWordBox> words)
        {
            if (words == null || words.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < words.Count; i++) AppendWord(sb, words[i], 0);
            return sb.ToString();
        }

        private static void AppendWord(StringBuilder sb, OcrWordBox word, int lineStart)
        {
            string tok = word.Text;
            if (string.IsNullOrEmpty(tok)) return;
            if (sb.Length > lineStart)
            {
                if (word.PrecedingSpace != null) sb.Append(word.PrecedingSpace);
                else if (NeedSpaceBetween(sb[sb.Length - 1], tok[0])) sb.Append(' ');
            }
            sb.Append(tok);
        }

        private static int CompareWords(OcrWordBox a, OcrWordBox b)
        {
            return a.LineIndex != b.LineIndex ? a.LineIndex.CompareTo(b.LineIndex) : a.WordIndexInLine.CompareTo(b.WordIndexInLine);
        }

        public static string FormatSelectedWords(IList<OcrWordBox> selectedWords)
        {
            if (selectedWords == null || selectedWords.Count == 0) return "";
            // Most drag selections are already in reading order. Never sort the caller's list.
            for (int i = 1; i < selectedWords.Count; i++)
            {
                if (CompareWords(selectedWords[i - 1], selectedWords[i]) <= 0) continue;
                var sorted = new List<OcrWordBox>(selectedWords);
                sorted.Sort(CompareWords);
                selectedWords = sorted;
                break;
            }
            var sb = new StringBuilder();
            int line = selectedWords[0].LineIndex, lineStart = 0;
            for (int i = 0; i < selectedWords.Count; i++)
            {
                OcrWordBox word = selectedWords[i];
                if (word.LineIndex != line)
                {
                    if (sb.Length > 0) sb.AppendLine();
                    lineStart = sb.Length;
                    line = word.LineIndex;
                }
                AppendWord(sb, word, lineStart);
            }
            return sb.ToString();
        }

        private static bool NeedSpaceBetween(char a, char b)
        {
            if (char.IsWhiteSpace(a) || char.IsWhiteSpace(b) || IsCjkOrPunct(a) || IsCjkOrPunct(b)) return false;
            if (b == ',' || b == '.' || b == '!' || b == '?' || b == ':' || b == ';' || b == ')' || b == ']') return false;
            if (a == '(' || a == '[' || a == '$' || a == '#') return false;
            return true;
        }

        private static bool IsCjkOrPunct(char c)
        {
            return (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) || (c >= 0x3000 && c <= 0x303F) ||
                   (c >= 0xFF00 && c <= 0xFFEF) || (c >= 0xF900 && c <= 0xFAFF) ||
                   c == '—' || c == '…' || c == '·' || c == '“' || c == '”' || c == '‘' || c == '’';
        }
    }
}
