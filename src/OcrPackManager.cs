using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TableClipImg
{
    public enum OcrPackDownloadStage { Checking = 0, Downloading = 1, Verifying = 2, Extracting = 3, Ready = 4, Failed = 5 }
    public sealed class OcrPackProgress { public OcrPackDownloadStage Stage; public long DownloadedBytes, TotalBytes; public int Percent; public string StatusText; }
    public sealed class OcrPackInstallResult { public bool Success, AlreadyInstalled; public string UsedMirror, ErrorMessage; }

    public static class OcrPackManager
    {
        public const int PackVersion = 1;
        public const string PackTag = "ocr-pack-v1";
        public const string PackFileName = "snapdeck-ocr-pack-v1.zip";
        public const string RelayDownloadUrl = UpdateManager.RelayDownloadBaseUrl + PackTag + "/ocr-pack.bin";
        public const string DirectDownloadUrl = "https://github.com/yhy20010618-create/table-clip-img-releases/releases/download/" + PackTag + "/" + PackFileName;
        public const string PublicMirrorDownloadUrl = UpdateManager.PublicMirrorPrefix + DirectDownloadUrl;
        public const long ExpectedPackSize = 24900694L;
        public const string ExpectedPackSha256 = "6bd4a90c686300351fbacbc3ae4a405604807b75a22f333236e0bbb38d7ee42e";

        public static UpdateManager.DownloadCandidate[] BuildDownloadCandidates()
        {
            return new UpdateManager.DownloadCandidate[]
            {
                new UpdateManager.DownloadCandidate("自有高速通道", RelayDownloadUrl),
                new UpdateManager.DownloadCandidate("GitHub 直连", DirectDownloadUrl),
                new UpdateManager.DownloadCandidate("公共容灾镜像", PublicMirrorDownloadUrl)
            };
        }

        public sealed class ExpectedFileSpec
        {
            public readonly string Name, Sha256;
            public readonly long Size;
            public ExpectedFileSpec(string name, long size, string sha256) { Name = name; Size = size; Sha256 = sha256; }
        }

        public static readonly ExpectedFileSpec[] RequiredFiles = new ExpectedFileSpec[]
        {
            new ExpectedFileSpec("onnxruntime.dll", 16783672L, "efa14dc0f3e8d6e4fc7ce0b9b5aa70d6e27deec908af05c1fa9a37270f57460b"),
            new ExpectedFileSpec("vcruntime140.dll", 178616L, "d1f4225df2cd877dbf130d5668a021dce3f94118455ff5ec952061c30afc9ce7"),
            new ExpectedFileSpec("vcruntime140_1.dll", 50112L, "a7146c08f89fe5b04541ab507cdb59ff7b44534d4ba3c668a426c6450a03434e"),
            new ExpectedFileSpec("msvcp140.dll", 643512L, "7c26614e1d733892c2deac7e245ce115504b1d80592dd0a01b08e3e5a55f89ca"),
            new ExpectedFileSpec("msvcp140_1.dll", 35768L, "206c931bf90fdad8816de3b5e2ef80b2bcaa9406c89ecc05fe6fddffe251e982"),
            new ExpectedFileSpec("ch_PP-OCRv5_det_mobile.onnx", 4819576L, "4d97c44a20d30a81aad087d6a396b08f786c4635742afc391f6621f5c6ae78ae"),
            new ExpectedFileSpec("ch_PP-OCRv5_rec_mobile.onnx", 16631306L, "5825fc7ebf84ae7a412be049820b4d86d77620f204a041697b0494669b1742c5")
        };

        private static string _overrideOcrDir;
        private static readonly object _downloadGate = new object();
        private sealed class Download
        {
            internal readonly CancellationTokenSource Stop = new CancellationTokenSource();
            internal readonly List<Action<OcrPackProgress>> Listeners = new List<Action<OcrPackProgress>>();
            internal Task<OcrPackInstallResult> Work;
            internal int Users;
        }
        private static Download _active;

        public static string OverrideOcrDir { get { return _overrideOcrDir; } set { _overrideOcrDir = value; } }
        public static string OcrDir { get { return !string.IsNullOrEmpty(_overrideOcrDir) ? _overrideOcrDir : Path.Combine(AppSettings.DataDir, "ocr"); } }
        public static string DetModelPath { get { return Path.Combine(OcrDir, "ch_PP-OCRv5_det_mobile.onnx"); } }
        public static string RecModelPath { get { return Path.Combine(OcrDir, "ch_PP-OCRv5_rec_mobile.onnx"); } }
        public static string OnnxRuntimeDllPath { get { return Path.Combine(OcrDir, "onnxruntime.dll"); } }

        public static bool IsPackReady()
        {
            try { return IsPackReady(OcrDir); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static bool IsPackReady(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            try
            {
                for (int i = 0; i < RequiredFiles.Length; i++)
                {
                    FileInfo fi = new FileInfo(Path.Combine(dir, RequiredFiles[i].Name));
                    if (!fi.Exists || fi.Length != RequiredFiles[i].Size) return false;
                }
                return File.Exists(Path.Combine(dir, "manifest.json"));
            }
            catch { return false; }
        }

        public static bool VerifyPackDirectoryDeep(string dir, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { error = "directory-missing"; return false; }
            try
            {
                for (int i = 0; i < RequiredFiles.Length; i++)
                {
                    ExpectedFileSpec s = RequiredFiles[i];
                    string fp = Path.Combine(dir, s.Name);
                    FileInfo fi = new FileInfo(fp);
                    if (!fi.Exists) { error = "missing:" + s.Name; return false; }
                    if (fi.Length != s.Size) { error = string.Format("size-mismatch:{0}({1}!={2})", s.Name, fi.Length, s.Size); return false; }
                    if (!string.Equals(ComputeFileSha256Lower(fp), s.Sha256, StringComparison.OrdinalIgnoreCase)) { error = "sha256-mismatch:" + s.Name; return false; }
                }
                if (!File.Exists(Path.Combine(dir, "manifest.json"))) { error = "missing:manifest.json"; return false; }
                return true;
            }
            catch (Exception ex) { error = "exception:" + ex.Message; return false; }
        }

        private static OcrPackInstallResult RunDownload(Download job)
        {
            try { return DownloadVerifyAndInstallCore(job.Stop.Token); }
            catch (Exception ex)
            {
                AppLogger.Log("OCR pack unavailable: " + ex.Message);
                return new OcrPackInstallResult { ErrorMessage = "离线引擎暂不可用" };
            }
            finally
            {
                lock (_downloadGate)
                {
                    _active = null;
                    job.Listeners.Clear();
                    job.Stop.Dispose();
                }
            }
        }

        public static async Task<OcrPackInstallResult> EnsurePackReadyAsync(Action<OcrPackProgress> onProgress, CancellationToken cancelToken)
        {
            while (!cancelToken.IsCancellationRequested)
            {
                if (IsPackReady())
                {
                    if (onProgress != null) onProgress(new OcrPackProgress { Stage = OcrPackDownloadStage.Ready, DownloadedBytes = ExpectedPackSize, TotalBytes = ExpectedPackSize, Percent = 100, StatusText = "PP-OCRv5 离线高精度引擎已就绪" });
                    return new OcrPackInstallResult { Success = true, AlreadyInstalled = true };
                }

                Download job;
                bool joined;
                lock (_downloadGate)
                {
                    job = _active;
                    if (job == null)
                    {
                        job = _active = new Download();
                        job.Work = Task.Run(delegate { return RunDownload(job); });
                    }
                    // Let an abandoned install unwind before starting a new one in the same directory.
                    joined = !job.Stop.IsCancellationRequested;
                    if (joined)
                    {
                        job.Users++;
                        if (onProgress != null) job.Listeners.Add(onProgress);
                    }
                }

                try
                {
                    if (cancelToken.CanBeCanceled)
                    {
                        var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        using (cancelToken.Register(delegate { canceled.TrySetResult(true); }))
                            await Task.WhenAny(job.Work, canceled.Task).ConfigureAwait(false);
                        if (cancelToken.IsCancellationRequested) break;
                    }
                    OcrPackInstallResult result = await job.Work.ConfigureAwait(false);
                    if (joined) return result;
                }
                finally
                {
                    if (joined) lock (_downloadGate)
                    {
                        if (onProgress != null) job.Listeners.Remove(onProgress);
                        if (--job.Users == 0 && _active == job) job.Stop.Cancel();
                    }
                }
            }
            return new OcrPackInstallResult { ErrorMessage = "已取消下载" };
        }

        private static void BroadcastProgress(OcrPackDownloadStage stage, long downloaded, long total, int percent, string statusText)
        {
            Action<OcrPackProgress>[] listeners;
            lock (_downloadGate) { if (_active == null || _active.Listeners.Count == 0) return; listeners = _active.Listeners.ToArray(); }
            var p = new OcrPackProgress { Stage = stage, DownloadedBytes = downloaded, TotalBytes = total, Percent = Math.Max(0, Math.Min(100, percent)), StatusText = statusText };
            for (int i = 0; i < listeners.Length; i++) try { listeners[i](p); } catch { }
        }

        private static OcrPackInstallResult DownloadVerifyAndInstallCore(CancellationToken cancelToken)
        {
            var result = new OcrPackInstallResult();
            if (IsPackReady()) { result.Success = result.AlreadyInstalled = true; return result; }
            UpdateManager.EnsureTlsConfigured();

            string targetDir = OcrDir, parentDir = Path.GetDirectoryName(targetDir);
            if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir)) Directory.CreateDirectory(parentDir);
            string runId = Guid.NewGuid().ToString("N").Substring(0, 8);
            string tempZip = Path.Combine(parentDir, "ocr_pack_" + runId + ".zip.tmp");
            string stageDir = Path.Combine(parentDir, "ocr_stage_" + runId);
            UpdateManager.DownloadCandidate[] candidates = BuildDownloadCandidates();
            var routeErrors = new List<string>(candidates.Length);

            try
            {
                foreach (var c in candidates)
                {
                    if (cancelToken.IsCancellationRequested) { result.ErrorMessage = "已取消下载"; return result; }
                    try
                    {
                        if (File.Exists(tempZip)) File.Delete(tempZip);
                        BroadcastProgress(OcrPackDownloadStage.Downloading, 0, ExpectedPackSize, 0, string.Format("首次使用正在下载 PP-OCRv5 高精度引擎 ({0})…", c.Label));

                        HttpWebRequest req = (HttpWebRequest)WebRequest.Create(c.Url);
                        req.Method = "GET"; req.Timeout = 12000; req.ReadWriteTimeout = 45000;
                        req.AllowAutoRedirect = true; req.MaximumAutomaticRedirections = 6;
                        req.UserAgent = "SnapDeck-OcrPack/" + UpdateManager.GetCurrentVersion();

                        using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                        {
                            if (resp.StatusCode != HttpStatusCode.OK) throw new IOException("HTTP " + (int)resp.StatusCode);
                            long total = resp.ContentLength > 0 ? resp.ContentLength : ExpectedPackSize;
                            using (Stream net = resp.GetResponseStream())
                            using (FileStream fs = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                            {
                                byte[] buf = new byte[65536];
                                long dl = 0, lastTick = 0; int read;
                                while ((read = net.Read(buf, 0, buf.Length)) > 0)
                                {
                                    if (cancelToken.IsCancellationRequested) { result.ErrorMessage = "已取消下载"; return result; }
                                    fs.Write(buf, 0, read); dl += read;
                                    long tick = Environment.TickCount;
                                    if (tick - lastTick >= 80 || dl >= total)
                                    {
                                        lastTick = tick;
                                        BroadcastProgress(OcrPackDownloadStage.Downloading, dl, total, total > 0 ? (int)Math.Min(92, (dl * 92L) / total) : 0,
                                            string.Format("正在下载离线高精度引擎 {0:F1} / {1:F1} MB…", dl / 1048576.0, total / 1048576.0));
                                    }
                                }
                                fs.Flush();
                            }
                        }

                        BroadcastProgress(OcrPackDownloadStage.Verifying, ExpectedPackSize, ExpectedPackSize, 94, "正在校验离线引擎 SHA-256 完整性…");
                        FileInfo zfi = new FileInfo(tempZip);
                        if (!zfi.Exists || zfi.Length != ExpectedPackSize) throw new IOException(string.Format("size-mismatch({0}!={1})", zfi.Exists ? zfi.Length : -1, ExpectedPackSize));
                        if (!string.Equals(ComputeFileSha256Lower(tempZip), ExpectedPackSha256, StringComparison.OrdinalIgnoreCase)) throw new IOException("zip-sha256-mismatch");

                        BroadcastProgress(OcrPackDownloadStage.Extracting, ExpectedPackSize, ExpectedPackSize, 97, "正在解压安装 PP-OCRv5 模型与签名运行时…");
                        if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true);
                        Directory.CreateDirectory(stageDir);
                        ExtractZipSafely(tempZip, stageDir);

                        string verifyErr;
                        if (!VerifyPackDirectoryDeep(stageDir, out verifyErr)) throw new IOException("extracted-verify-failed:" + verifyErr);

                        InstallStagedDirectoryAtomically(stageDir, targetDir);
                        BroadcastProgress(OcrPackDownloadStage.Ready, ExpectedPackSize, ExpectedPackSize, 100, "PP-OCRv5 离线高精度引擎已就绪");
                        AppLogger.Log("OcrPackManager installed ocr-pack-v1 via " + c.Label);
                        result.Success = true; result.UsedMirror = c.Label;
                        return result;
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Log(string.Format("OcrPackManager failed [{0}]: {1}", c.Label, ex.Message));
                        routeErrors.Add(c.Label + ":" + UpdateManager.SummarizeRouteError(ex));
                        try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                        try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }
                    }
                }
                BroadcastProgress(OcrPackDownloadStage.Failed, 0, ExpectedPackSize, 0, "高精度引擎暂未下载完成，已切换至系统基础引擎");
                result.ErrorMessage = routeErrors.Count > 0 ? string.Join("；", routeErrors.ToArray()) : "network-unavailable";
                return result;
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }
            }
        }

        public static void ExtractZipSafely(string zipPath, string destDir)
        {
            string fullDest = Path.GetFullPath(destDir);
            if (!fullDest.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)) fullDest += Path.DirectorySeparatorChar;
            using (ZipArchive archive = ZipFile.OpenRead(zipPath))
            {
                foreach (ZipArchiveEntry e in archive.Entries)
                {
                    if (string.IsNullOrEmpty(e.Name)) continue;
                    string outPath = Path.GetFullPath(Path.Combine(fullDest, e.FullName));
                    if (!outPath.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase)) throw new IOException("Blocked unsafe zip entry: " + e.FullName);
                    string dir = Path.GetDirectoryName(outPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    e.ExtractToFile(outPath, true);
                }
            }
        }

        private static void InstallStagedDirectoryAtomically(string stageDir, string targetDir)
        {
            string backupDir = targetDir + "_old_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            bool movedOld = false;
            try
            {
                if (Directory.Exists(targetDir)) { Directory.Move(targetDir, backupDir); movedOld = true; }
                Directory.Move(stageDir, targetDir);
                if (movedOld) try { Directory.Delete(backupDir, true); } catch { }
            }
            catch
            {
                if (!Directory.Exists(targetDir) && movedOld && Directory.Exists(backupDir)) try { Directory.Move(backupDir, targetDir); } catch { }
                throw;
            }
        }

        public static string ComputeFileSha256Lower(string filePath)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(filePath))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }
    }
}
