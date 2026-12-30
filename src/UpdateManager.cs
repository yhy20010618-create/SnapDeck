using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace TableClipImg
{
    public class UpdateManifest
    {
        public string version { get; set; }
        public string tag { get; set; }
        public string publishedAt { get; set; }
        public long size { get; set; }
        public string sha256 { get; set; }
        public string sig { get; set; }
        public string downloadUrl { get; set; }
        public string notes { get; set; }
    }

    public class UpdateCheckResult
    {
        public bool Success, HasUpdate;
        public UpdateManifest Manifest;
        public Version CurrentVersion, RemoteVersion;
        public string Error;
    }

    public delegate void ProcessLaunchAction(ProcessStartInfo psi);

    public sealed class UpdateLaunchAttemptResult
    {
        public bool Succeeded, UsedShellExecuteFallback, RolledBack;
        public int Attempts, LastWin32ErrorCode;
        public string LastErrorMessage, PreservedPendingPath;
    }

    public sealed class UpdateLaunchBlockedException : IOException
    {
        public string PreservedPendingPath { get; private set; }
        public int Win32ErrorCode { get; private set; }
        public int Attempts { get; private set; }
        public UpdateLaunchBlockedException(string message, string preservedPendingPath, int win32ErrorCode, int attempts, Exception inner = null) : base(message, inner)
        { PreservedPendingPath = preservedPendingPath; Win32ErrorCode = win32ErrorCode; Attempts = attempts; }
    }

    public static class UpdateManager
    {
        public sealed class DownloadCandidate
        {
            public readonly string Label, Url;
            public DownloadCandidate(string label, string url) { Label = label; Url = url; }
        }

        public const string ReleaseRepo = "yhy20010618-create/table-clip-img-releases";
        public const string RelayOrigin = "https://sub.haoyulab.loc.cc";
        public const string RelayManifestUrl = RelayOrigin + "/snapdeck/latest.json";
        public const string RelayDownloadBaseUrl = RelayOrigin + "/snapdeck/dl/";
        public const string DirectManifestUrl = "https://github.com/" + ReleaseRepo + "/releases/latest/download/latest.json";
        public const string PublicMirrorPrefix = "https://gh-proxy.com/";
        private const string AllowedDownloadPrefix = "https://github.com/" + ReleaseRepo + "/releases/download/";
        private static readonly Regex SafeReleaseTagRegex = new Regex(@"^v\d+\.\d+\.\d+(\.\d+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public const string ReleasePublicKeyXml =
            "<RSAKeyValue><Modulus>0HRX9MgZBp9Qb1jPBXv3LJOgWNwWCNZc10lv747BQFE0V0q8rAs+ggmvbJdkixuslBuB4jnLqfn+0yVMXW/96F4fmvVgg2+oYr5Uqm+lxjnwPfzZbcrYRcyyGxLlGLdrQlbBBBpjXQFJJvylmd1sFzmiI9+QMp4so3egKsIaeCN64kIZ6N7+D+iRwyzUZUOuVgQqTpNcLnLRoaSjUugYidUeh3YDA+nPUR4REetl492kkO0a1ZHDXDaR/JU9sGupkI/aBe0kk7DSePpAfYdbsl22KscXxWXwJIhpqY7pvoMl/cy9UceNN4Gkm/Lg3muoB21MPwYO2CvyqnOkjTn3gQ==</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        public static readonly int[] DefaultLaunchBackoffMs = new int[] { 250, 600, 1200, 1800 };
        private static readonly object TlsLock = new object();
        private static bool _tlsConfigured;
        private static int _checkInFlight;

        public static string PendingUpdateDir { get { return Path.Combine(AppSettings.DataDir, "PendingUpdate"); } }
        internal const string ExeName = "SnapDeck.exe";
        private const string LegacyExeName = "TableClipImg.exe";
        public static string PendingUpdateExePath { get { return Path.Combine(PendingUpdateDir, ExeName); } }

        public static Version GetCurrentVersion()
        {
            try { Version v = Assembly.GetExecutingAssembly().GetName().Version; if (v != null) return v; } catch { }
            return new Version(3, 4, 2, 0);
        }

        public static string FormatShortVersion(Version v)
        {
            if (v == null) return "v0.0.0";
            return v.Revision > 0 ? string.Format("v{0}.{1}.{2}.{3}", v.Major, v.Minor, v.Build, v.Revision) : string.Format("v{0}.{1}.{2}", v.Major, v.Minor, v.Build);
        }

        public static string ResolveReleaseTag(UpdateManifest m)
        {
            if (m == null) return null;
            if (!string.IsNullOrWhiteSpace(m.tag) && SafeReleaseTagRegex.IsMatch(m.tag.Trim())) return m.tag.Trim();
            if (!string.IsNullOrWhiteSpace(m.downloadUrl) && m.downloadUrl.StartsWith(AllowedDownloadPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string tail = m.downloadUrl.Substring(AllowedDownloadPrefix.Length);
                int slash = tail.IndexOf('/');
                if (slash > 0) { string t = tail.Substring(0, slash).Trim(); if (SafeReleaseTagRegex.IsMatch(t)) return t; }
            }
            Version parsed;
            if (!string.IsNullOrWhiteSpace(m.version) && Version.TryParse(m.version.Trim(), out parsed))
            {
                string t = "v" + m.version.Trim();
                if (SafeReleaseTagRegex.IsMatch(t)) return t;
            }
            return null;
        }

        public static DownloadCandidate[] BuildManifestCandidates(long ts)
        {
            return new DownloadCandidate[]
            {
                new DownloadCandidate("自有高速通道", RelayManifestUrl + "?t=" + ts),
                new DownloadCandidate("GitHub 直连", DirectManifestUrl + "?t=" + ts),
                new DownloadCandidate("公共容灾镜像", PublicMirrorPrefix + DirectManifestUrl + "?t=" + ts)
            };
        }

        public static DownloadCandidate[] BuildBinaryCandidates(UpdateManifest manifest)
        {
            if (manifest == null || string.IsNullOrWhiteSpace(manifest.downloadUrl) ||
                !manifest.downloadUrl.StartsWith(AllowedDownloadPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("untrusted-download-url");

            var list = new List<DownloadCandidate>(4);
            string tag = ResolveReleaseTag(manifest);
            if (!string.IsNullOrEmpty(tag))
            {
                list.Add(new DownloadCandidate("自有高速通道", RelayDownloadBaseUrl + tag + "/app.bin"));
                // The existing relay has a fixed allowlist, including old installations.
                list.Add(new DownloadCandidate("自有高速通道(备用)", RelayDownloadBaseUrl + tag + "/" + LegacyExeName));
            }
            list.Add(new DownloadCandidate("GitHub 直连", manifest.downloadUrl));
            list.Add(new DownloadCandidate("公共容灾镜像", PublicMirrorPrefix + manifest.downloadUrl));
            return list.ToArray();
        }

        internal static string SummarizeRouteError(Exception ex)
        {
            if (ex == null) return "未知错误";
            WebException wex = ex as WebException;
            if (wex != null)
            {
                HttpWebResponse hr = wex.Response as HttpWebResponse;
                if (hr != null) return "HTTP " + (int)hr.StatusCode;
                switch (wex.Status)
                {
                    case WebExceptionStatus.NameResolutionFailure: return "DNS解析失败";
                    case WebExceptionStatus.ProxyNameResolutionFailure: return "代理DNS失败";
                    case WebExceptionStatus.Timeout: return "连接超时";
                    case WebExceptionStatus.ConnectFailure: return "无法连接";
                    case WebExceptionStatus.ConnectionClosed: case WebExceptionStatus.ReceiveFailure:
                    case WebExceptionStatus.SendFailure: case WebExceptionStatus.KeepAliveFailure: return "连接中断";
                    case WebExceptionStatus.SecureChannelFailure: case WebExceptionStatus.TrustFailure: return "TLS握手失败";
                }
            }
            return SummarizeRouteReason(ex.Message);
        }

        internal static string SummarizeRouteReason(string reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return "失败";
            string s = reason.Replace("\r", " ").Replace("\n", " ").Trim();
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s.Length > 28 ? (s.Substring(0, 27) + "…") : s;
        }

        public static void EnsureTlsConfigured()
        {
            lock (TlsLock)
            {
                if (_tlsConfigured) return;
                try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)(3072 | 12288); }
                catch (NotSupportedException) { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
                ServicePointManager.Expect100Continue = false;
                _tlsConfigured = true;
            }
        }

        public static void CleanupPostUpdateArtifacts(int waitForOldPid, string explicitOldExePath)
        {
            if (waitForOldPid > 0) try { using (Process p = Process.GetProcessById(waitForOldPid)) p.WaitForExit(4500); } catch { }
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(explicitOldExePath)) candidates.Add(explicitOldExePath);
            try
            {
                string cur = Application.ExecutablePath;
                if (!string.IsNullOrEmpty(cur)) { candidates.Add(cur + ".old"); candidates.Add(cur + ".new"); }
                if (waitForOldPid > 0) candidates.Add(PendingUpdateExePath);
            }
            catch { }

            foreach (string path in candidates)
            {
                if (string.IsNullOrEmpty(path)) continue;
                for (int r = 0; r < 6; r++)
                {
                    try { if (!File.Exists(path)) break; File.Delete(path); break; }
                    catch { Thread.Sleep(150); }
                }
            }
        }

        public static bool VerifyManifest(UpdateManifest m, out Version parsedVersion, out string error)
        {
            parsedVersion = null; error = null;
            if (m == null) { error = "empty-manifest"; return false; }
            if (string.IsNullOrWhiteSpace(m.version) || !Version.TryParse(m.version.Trim(), out parsedVersion)) { error = "invalid-version"; return false; }
            if (m.size < 100 * 1024 || m.size > 50 * 1024 * 1024) { error = "invalid-size:" + m.size; return false; }
            if (string.IsNullOrWhiteSpace(m.sha256) || m.sha256.Trim().Length != 64) { error = "invalid-sha256"; return false; }
            if (string.IsNullOrWhiteSpace(m.sig)) { error = "missing-signature"; return false; }
            if (string.IsNullOrWhiteSpace(m.downloadUrl) || !m.downloadUrl.StartsWith(AllowedDownloadPrefix, StringComparison.OrdinalIgnoreCase)) { error = "untrusted-download-url"; return false; }

            try
            {
                string canonical = string.Format("{0}|{1}|{2}", m.version.Trim(), m.size, m.sha256.Trim().ToLowerInvariant());
                using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider())
                {
                    rsa.FromXmlString(ReleasePublicKeyXml);
                    if (!rsa.VerifyData(Encoding.UTF8.GetBytes(canonical), CryptoConfig.MapNameToOID("SHA256"), Convert.FromBase64String(m.sig.Trim())))
                    { error = "rsa-signature-mismatch"; return false; }
                }
            }
            catch (Exception ex) { error = "rsa-verify-exception:" + ex.Message; return false; }
            return true;
        }

        public static bool IsNewerVersion(Version remote, Version current) { return remote != null && current != null && remote.CompareTo(current) > 0; }

        public static bool VerifyDownloadedBinary(string filePath, long expectedSize, string expectedSha256, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) { error = "file-missing"; return false; }
            FileInfo fi = new FileInfo(filePath);
            if (fi.Length != expectedSize) { error = string.Format("size-mismatch({0}!={1})", fi.Length, expectedSize); return false; }

            byte[] hdr = new byte[2];
            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (fs.Read(hdr, 0, 2) != 2 || hdr[0] != 0x4D || hdr[1] != 0x5A) { error = "invalid-pe-header"; return false; }
                fs.Position = 0;
                using (SHA256 sha = SHA256.Create())
                {
                    string hex = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                    if (!string.Equals(hex, (expectedSha256 ?? "").Trim().ToLowerInvariant(), StringComparison.OrdinalIgnoreCase)) { error = "sha256-mismatch"; return false; }
                }
            }
            return true;
        }

        public static Task<UpdateCheckResult> CheckForUpdateAsync()
        {
            return Task.Run(delegate
            {
                var res = new UpdateCheckResult { CurrentVersion = GetCurrentVersion() };
                if (Interlocked.CompareExchange(ref _checkInFlight, 1, 0) != 0) { res.Error = "check-already-running"; return res; }
                try
                {
                    EnsureTlsConfigured();
                    long ts = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
                    var routeErrors = new List<string>(3);
                    foreach (var c in BuildManifestCandidates(ts))
                    {
                        try
                        {
                            string json = DownloadStringWithTimeout(c.Url, 8000);
                            if (string.IsNullOrWhiteSpace(json)) { routeErrors.Add(c.Label + ":空响应"); continue; }
                            UpdateManifest m = new JavaScriptSerializer().Deserialize<UpdateManifest>(json);
                            Version remoteVer; string err;
                            if (!VerifyManifest(m, out remoteVer, out err)) { routeErrors.Add(c.Label + ":验签失败(" + SummarizeRouteReason(err) + ")"); continue; }
                            AppLogger.Log(string.Format("Update check succeeded via [{0}]: current={1}, remote={2}", c.Label, res.CurrentVersion, remoteVer));
                            res.Success = true; res.Manifest = m; res.RemoteVersion = remoteVer; res.HasUpdate = IsNewerVersion(remoteVer, res.CurrentVersion);
                            return res;
                        }
                        catch (Exception ex) { AppLogger.Log(string.Format("Update check failed [{0}]: {1}", c.Label, ex.Message)); routeErrors.Add(c.Label + ":" + SummarizeRouteError(ex)); }
                    }
                    res.Error = routeErrors.Count > 0 ? string.Join("；", routeErrors.ToArray()) : "network-unavailable";
                    return res;
                }
                finally { Interlocked.Exchange(ref _checkInFlight, 0); }
            });
        }

        private static string DownloadStringWithTimeout(string url, int timeoutMs)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET"; req.Timeout = req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = true; req.MaximumAutomaticRedirections = 6;
            req.UserAgent = "SnapDeck-Updater/" + GetCurrentVersion();
            req.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                if (resp.StatusCode != HttpStatusCode.OK) throw new IOException("HTTP " + (int)resp.StatusCode);
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return sr.ReadToEnd();
            }
        }

        public static Task<string> DownloadAndVerifyUpdateAsync(UpdateManifest manifest, string targetExePath, Action<long, long> onProgress, CancellationToken cancelToken)
        {
            return Task.Run(delegate
            {
                EnsureTlsConfigured();
                Version ignoredVer; string manifestErr;
                if (!VerifyManifest(manifest, out ignoredVer, out manifestErr)) throw new IOException("更新清单校验失败：" + manifestErr);

                string stagedPath = targetExePath + ".new";
                var routeErrors = new List<string>(4);
                foreach (var c in BuildBinaryCandidates(manifest))
                {
                    cancelToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (File.Exists(stagedPath)) File.Delete(stagedPath);
                        HttpWebRequest req = (HttpWebRequest)WebRequest.Create(c.Url);
                        req.Method = "GET"; req.Timeout = 12000; req.ReadWriteTimeout = 30000;
                        req.AllowAutoRedirect = true; req.MaximumAutomaticRedirections = 6;
                        req.UserAgent = "SnapDeck-Updater/" + GetCurrentVersion();

                        using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                        {
                            if (resp.StatusCode != HttpStatusCode.OK) throw new IOException("HTTP " + (int)resp.StatusCode);
                            long total = resp.ContentLength > 0 ? resp.ContentLength : manifest.size;
                            using (Stream net = resp.GetResponseStream())
                            using (FileStream fs = new FileStream(stagedPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                            {
                                byte[] buf = new byte[32768];
                                long done = 0; int read;
                                while ((read = net.Read(buf, 0, buf.Length)) > 0)
                                {
                                    cancelToken.ThrowIfCancellationRequested();
                                    fs.Write(buf, 0, read); done += read;
                                    if (onProgress != null) onProgress(done, total);
                                }
                                fs.Flush();
                            }
                        }

                        string verifyErr;
                        if (VerifyDownloadedBinary(stagedPath, manifest.size, manifest.sha256, out verifyErr))
                        { AppLogger.Log(string.Format("Update binary verified via [{0}] ({1} bytes).", c.Label, manifest.size)); return stagedPath; }
                        routeErrors.Add(c.Label + ":校验失败(" + SummarizeRouteReason(verifyErr) + ")");
                        try { File.Delete(stagedPath); } catch { }
                    }
                    catch (OperationCanceledException) { try { File.Delete(stagedPath); } catch { } throw; }
                    catch (Exception ex) { routeErrors.Add(c.Label + ":" + SummarizeRouteError(ex)); try { File.Delete(stagedPath); } catch { } }
                }
                string summary = routeErrors.Count > 0 ? string.Join("；", routeErrors.ToArray()) : "所有线路均不可用";
                throw new IOException("更新包下载或校验失败（" + summary + "）");
            }, cancelToken);
        }

        public static bool PerformAtomicFileSwap(string currentExePath, string stagedNewExePath, string backupOldExePath, out string error)
        {
            error = null;
            if (!File.Exists(stagedNewExePath)) { error = "staged-file-missing"; return false; }
            if (!File.Exists(currentExePath)) { error = "current-exe-missing"; return false; }
            try
            {
                if (File.Exists(backupOldExePath)) File.Delete(backupOldExePath);
                File.Move(currentExePath, backupOldExePath);
                try { File.Move(stagedNewExePath, currentExePath); return true; }
                catch (Exception ex) { try { File.Move(backupOldExePath, currentExePath); } catch { } error = "move-new-failed:" + ex.Message; return false; }
            }
            catch (Exception ex) { error = "rename-current-failed:" + ex.Message; return false; }
        }

        public static bool IsRetryableLaunchWin32Error(int code)
        {
            return code == 1450 || code == 32 || code == 33 || code == 5 || code == 225 || code == 226 || code == 740 || code == 1260;
        }

        public static UpdateLaunchAttemptResult TryLaunchUpdatedExecutable(string targetExePath, string arguments, int[] backoffDelaysMs = null, ProcessLaunchAction launcher = null, Action<int> sleeper = null)
        {
            int[] delays = (backoffDelaysMs != null && backoffDelaysMs.Length > 0) ? backoffDelaysMs : DefaultLaunchBackoffMs;
            ProcessLaunchAction launchFn = launcher ?? delegate(ProcessStartInfo p) { Process.Start(p); };
            Action<int> sleepFn = sleeper ?? delegate(int ms) { if (ms > 0) Thread.Sleep(ms); };

            var res = new UpdateLaunchAttemptResult();
            int totalAttempts = delays.Length + 1;
            bool useShell = false;

            for (int attempt = 1; attempt <= totalAttempts; attempt++)
            {
                res.Attempts = attempt;
                if (attempt >= 3) useShell = true;
                var psi = new ProcessStartInfo { FileName = targetExePath, Arguments = arguments ?? "", UseShellExecute = useShell, WorkingDirectory = Path.GetDirectoryName(targetExePath) };
                try
                {
                    launchFn(psi);
                    res.Succeeded = true; res.UsedShellExecuteFallback = useShell;
                    AppLogger.Log(string.Format("OTA launch succeeded attempt={0} shell={1}.", attempt, useShell));
                    return res;
                }
                catch (Win32Exception wex)
                {
                    res.LastWin32ErrorCode = wex.NativeErrorCode; res.LastErrorMessage = wex.Message;
                    if (!IsRetryableLaunchWin32Error(wex.NativeErrorCode)) break;
                    if (wex.NativeErrorCode == 740) useShell = true;
                    if (attempt < totalAttempts) sleepFn(delays[attempt - 1]);
                }
                catch (Exception ex)
                {
                    res.LastWin32ErrorCode = 0; res.LastErrorMessage = ex.Message;
                    if (attempt < totalAttempts) sleepFn(delays[attempt - 1]);
                }
            }
            return res;
        }

        internal static bool TryRenameLegacyUpdate(string currentExe, int myPid,
            ProcessLaunchAction launcher = null, Action<int> sleeper = null)
        {
            if (!string.Equals(Path.GetFileName(currentExe), LegacyExeName, StringComparison.OrdinalIgnoreCase))
                return false;
            string target = Path.Combine(Path.GetDirectoryName(currentExe), ExeName);
            try
            {
                // Never replace or launch a pre-existing file, or clean up its pending update.
                if (File.Exists(target + ".new") || File.Exists(target + ".old") ||
                    (File.GetAttributes(currentExe) & FileAttributes.ReparsePoint) != 0) return false;
                File.Move(currentExe, target);
            }
            catch (Exception ex)
            {
                AppLogger.Log("Keeping original update filename: " + ex.Message);
                return false;
            }

            // The child waits for this process to exit before acquiring the same mutex.
            var result = TryLaunchUpdatedExecutable(target, "--post-update " + myPid,
                null, launcher, sleeper);
            if (result.Succeeded) return true;
            try { File.Move(target, currentExe); }
            catch (Exception ex) { AppLogger.Log("Could not restore original update filename: " + ex.Message); }
            return false;
        }

        public static UpdateLaunchAttemptResult ApplyAndRestartCore(
            string currentExe, string stagedNewExePath, string pendingUpdateDir, int myPid,
            Action onBeforeLaunch, Action onRollbackReacquire,
            ProcessLaunchAction launcher = null, Action<int> sleeper = null, int initialSettleMs = 250, int[] backoffDelaysMs = null)
        {
            Action<int> sleepFn = sleeper ?? delegate(int ms) { if (ms > 0) Thread.Sleep(ms); };
            string backupOld = currentExe + ".old", targetToLaunch = currentExe, oldToCleanup = backupOld, swapErr;
            bool swapped = PerformAtomicFileSwap(currentExe, stagedNewExePath, backupOld, out swapErr);
            if (!swapped)
            {
                string fb = Path.Combine(AppSettings.DataDir, ExeName);
                File.Copy(stagedNewExePath, fb, true);
                try { File.Delete(stagedNewExePath); } catch { }
                targetToLaunch = fb; oldToCleanup = "";
                if (AppSettings.IsAutoStartEnabled()) AppSettings.SetAutoStart(true, fb);
            }

            if (initialSettleMs > 0) sleepFn(initialSettleMs);
            if (onBeforeLaunch != null) onBeforeLaunch();

            UpdateLaunchAttemptResult launchRes = TryLaunchUpdatedExecutable(targetToLaunch, string.Format("--post-update {0} \"{1}\"", myPid, oldToCleanup), backoffDelaysMs, launcher, sleepFn);
            if (launchRes.Succeeded) return launchRes;

            string preservedPath = null;
            try
            {
                if (!string.IsNullOrEmpty(pendingUpdateDir) && File.Exists(targetToLaunch))
                {
                    Directory.CreateDirectory(pendingUpdateDir);
                    preservedPath = Path.Combine(pendingUpdateDir, ExeName);
                    File.Copy(targetToLaunch, preservedPath, true);
                    AppLogger.Log("Preserved verified update binary at: " + preservedPath);
                }
            }
            catch { }
            launchRes.PreservedPendingPath = preservedPath;

            if (swapped)
            {
                for (int r = 0; r < 5; r++)
                {
                    try
                    {
                        if (File.Exists(currentExe)) File.Delete(currentExe);
                        if (File.Exists(backupOld)) { File.Move(backupOld, currentExe); launchRes.RolledBack = true; break; }
                    }
                    catch { sleepFn(150); }
                }
            }
            if (onRollbackReacquire != null) try { onRollbackReacquire(); } catch { }

            string hint = launchRes.LastWin32ErrorCode != 0 ? string.Format("（错误码 {0}）", launchRes.LastWin32ErrorCode) : "";
            string msg = !string.IsNullOrEmpty(preservedPath)
                ? string.Format("安全软件拦截了自动启动{0}，已保留验签新版文件，可将目录加入信任区后手动启动。", hint)
                : string.Format("启动新版本失败{0}（已自动回滚原版本）：{1}", hint, launchRes.LastErrorMessage ?? "未知错误");
            throw new UpdateLaunchBlockedException(msg, preservedPath, launchRes.LastWin32ErrorCode, launchRes.Attempts);
        }

        public static void ApplyAndRestart(string stagedNewExePath, Action onReleaseAndExit)
        {
            ApplyAndRestartCore(Application.ExecutablePath, stagedNewExePath, PendingUpdateDir, Process.GetCurrentProcess().Id,
                delegate { Program.ReleaseSingleInstanceMutex(); }, delegate { Program.AcquireSingleInstance(false); });
            if (onReleaseAndExit != null) onReleaseAndExit();
        }
    }

    public sealed class UpdatePromptForm : Form, IThemedWindow
    {
        private readonly UpdateManifest _manifest;
        private readonly Action<string> _onSkipVersion;
        private readonly Action _onRequestExitForUpdate;
        private ApplePalette _pal;
        private readonly AppleButton _btnUpdate, _btnLater;
        private readonly LinkLabel _lnkSkip;
        private readonly Panel _progressHost;
        private readonly Label _lblProgress;
        private Bitmap _appIconBmp;
        private CancellationTokenSource _cts;
        private bool _isDownloading;
        private int _progressPercent, _pad, _contentW, _footY, _btnH;
        private string _preservedPendingPath;
        private readonly float _dpi;

        public UpdatePromptForm(UpdateManifest manifest, Version currentVer, Version remoteVer, Icon appIcon, Action<string> onSkipVersion, Action onRequestExitForUpdate, bool? overrideDarkMode = null)
        {
            _manifest = manifest; _onSkipVersion = onSkipVersion; _onRequestExitForUpdate = onRequestExitForUpdate;
            _pal = ApplePalette.Create(overrideDarkMode ?? AppleTheme.IsDarkMode());

            Text = "SnapDeck 更新可用";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = DoubleBuffered = TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = _pal.WindowBg; ForeColor = _pal.TextPrimary;
            if (appIcon != null) Icon = appIcon; else try { Icon = AppleTheme.CreateSnapDeckIcon(32, true); } catch { }

            _dpi = AppleTheme.GetDpiScale(this);
            ClientSize = new Size(AppleTheme.S(506, _dpi), AppleTheme.S(396, _dpi));
            _pad = AppleTheme.S(24, _dpi); _contentW = ClientSize.Width - _pad * 2;
            int iconSz = AppleTheme.S(56, _dpi);
            _appIconBmp = AppleTheme.RenderSnapDeckIconBitmap(iconSz, true);
            Controls.Add(new PictureBox { Bounds = new Rectangle(_pad, AppleTheme.S(18, _dpi), iconSz, iconSz), SizeMode = PictureBoxSizeMode.StretchImage, BackColor = Color.Transparent, Image = _appIconBmp });
            int tx = _pad + iconSz + AppleTheme.S(13, _dpi);
            int textWidth = ClientSize.Width - _pad - tx;
            Controls.Add(new AppleLabel {
                Text = "SnapDeck 有新版本", Font = AppleTheme.CreateFont(14f, FontStyle.Bold), ForeColor = _pal.TextPrimary,
                Bounds = new Rectangle(tx, AppleTheme.S(17, _dpi), textWidth, AppleTheme.S(30, _dpi))
            });
            Controls.Add(new AppleLabel {
                Text = string.Format("{0}  →  {1}    ·    {2:F2} MB", UpdateManager.FormatShortVersion(currentVer), UpdateManager.FormatShortVersion(remoteVer), manifest.size / 1048576.0),
                Font = AppleTheme.CreateFont(10f), ForeColor = _pal.TextSecondary,
                Bounds = new Rectangle(tx, AppleTheme.S(47, _dpi), textWidth, AppleTheme.S(24, _dpi))
            });

            var notesCard = new AppleCardPanel { Palette = _pal, CornerRadius = 16f, BackColor = _pal.CardBg,
                Bounds = new Rectangle(_pad, AppleTheme.S(90, _dpi), _contentW, AppleTheme.S(152, _dpi)) };
            Controls.Add(notesCard);
            notesCard.Controls.Add(new AppleLabel { Text = "更新内容", Font = AppleTheme.CreateFont(11f, FontStyle.Bold),
                ForeColor = _pal.TextPrimary, Bounds = new Rectangle(AppleTheme.S(19, _dpi), AppleTheme.S(12, _dpi),
                    _contentW - AppleTheme.S(38, _dpi), AppleTheme.S(24, _dpi)) });

            string notesText = string.IsNullOrWhiteSpace(manifest.notes) ? "常规稳定性与性能优化。" : manifest.notes.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            var txtNotes = new TextBox
            {
                Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = _pal.CardBg, ForeColor = _pal.TextPrimary,
                Font = AppleTheme.CreateFont(10f, FontStyle.Regular),
                Bounds = new Rectangle(AppleTheme.S(19, _dpi), AppleTheme.S(46, _dpi), _contentW - AppleTheme.S(38, _dpi), notesCard.Height - AppleTheme.S(60, _dpi)),
                Text = notesText
            };
            int measured = TextRenderer.MeasureText(notesText, txtNotes.Font, new Size(txtNotes.Width - 6, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height;
            txtNotes.ScrollBars = measured > txtNotes.Height ? ScrollBars.Vertical : ScrollBars.None;
            int shrink = Math.Max(0, txtNotes.Height - Math.Max(AppleTheme.S(32, _dpi), measured + AppleTheme.S(8, _dpi)));
            txtNotes.Height -= shrink;
            notesCard.Height -= shrink;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height - shrink);
            notesCard.Controls.Add(txtNotes);

            _lblProgress = new Label { Text = "更新包通过签名校验后，SnapDeck 将自动重启。", Font = AppleTheme.CreateFont(9.6f, FontStyle.Regular), ForeColor = _pal.TextSecondary, BackColor = Color.Transparent, TextAlign = ContentAlignment.TopLeft, Bounds = new Rectangle(_pad + AppleTheme.S(2, _dpi), AppleTheme.S(258, _dpi) - shrink, _contentW - AppleTheme.S(4, _dpi), AppleTheme.S(60, _dpi)) };
            Controls.Add(_lblProgress);

            _progressHost = new Panel { Bounds = new Rectangle(_pad, AppleTheme.S(301, _dpi) - shrink, _contentW, AppleTheme.S(6, _dpi)), BackColor = _pal.WindowBg, Visible = false };
            _progressHost.Paint += delegate(object s, PaintEventArgs pe)
            {
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF tr = new RectangleF(0, 0, _progressHost.Width - 1, _progressHost.Height - 1);
                using (GraphicsPath tgp = AppleTheme.BuildRoundedRect(tr, tr.Height * 0.5f))
                using (SolidBrush tb = new SolidBrush(_pal.ToggleOff)) pe.Graphics.FillPath(tb, tgp);
                if (_progressPercent > 0)
                {
                    RectangleF fill = new RectangleF(0, 0, Math.Min(tr.Width, Math.Max(tr.Height, tr.Width * (_progressPercent / 100f))), tr.Height);
                    using (GraphicsPath fgp = AppleTheme.BuildRoundedRect(fill, tr.Height * 0.5f))
                    using (SolidBrush fb = new SolidBrush(_pal.Accent)) pe.Graphics.FillPath(fb, fgp);
                }
            };
            Controls.Add(_progressHost);

            _footY = AppleTheme.S(332, _dpi) - shrink; _btnH = AppleTheme.S(39, _dpi);
            _lnkSkip = new LinkLabel { Text = "跳过此版本", Font = AppleTheme.CreateFont(9.6f, FontStyle.Regular), AutoSize = true, LinkBehavior = LinkBehavior.HoverUnderline, LinkColor = _pal.TextSecondary, ActiveLinkColor = _pal.TextPrimary, BackColor = Color.Transparent, Location = new Point(_pad + AppleTheme.S(2, _dpi), _footY + AppleTheme.S(10, _dpi)) };
            _lnkSkip.Click += delegate { if (!_isDownloading) { if (_onSkipVersion != null) _onSkipVersion(_manifest.version); Close(); } };
            Controls.Add(_lnkSkip);

            int btnUpdW = AppleTheme.S(108, _dpi), btnLatW = AppleTheme.S(98, _dpi), gap = AppleTheme.S(8, _dpi);
            _btnLater = new AppleButton { Palette = _pal, Variant = AppleButtonVariant.Secondary, CornerRadius = 11f, Font = AppleTheme.CreateFont(10f, FontStyle.Regular), Text = "稍后提醒", Bounds = new Rectangle(_pad + _contentW - btnUpdW - gap - btnLatW, _footY, btnLatW, _btnH) };
            _btnLater.Click += delegate { if (_isDownloading && _cts != null) _cts.Cancel(); else Close(); };
            Controls.Add(_btnLater);

            _btnUpdate = new AppleButton { Palette = _pal, Variant = AppleButtonVariant.Primary, CornerRadius = 11f, Font = AppleTheme.CreateFont(10f, FontStyle.Bold), Text = "立即更新", Bounds = new Rectangle(_pad + _contentW - btnUpdW, _footY, btnUpdW, _btnH) };
            _btnUpdate.Click += OnUpdateClick;
            Controls.Add(_btnUpdate);
            ActiveControl = _btnLater;

            FormClosing += delegate { if (_cts != null) try { _cts.Cancel(); } catch { } };
        }

        void IThemedWindow.ApplyTheme(bool dark)
        {
            if (_pal.IsDark == dark) return;
            var previous = _pal;
            _pal = ApplePalette.Create(dark);
            AppleTheme.RecolorDialog(this, previous, _pal);
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); AppleTheme.ApplyWindowChrome(this, _pal.IsDark); }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { if (!_isDownloading) Close(); else if (_cts != null) _cts.Cancel(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private async void OnUpdateClick(object sender, EventArgs e)
        {
            if (!string.IsNullOrEmpty(_preservedPendingPath))
            {
                try
                {
                    if (File.Exists(_preservedPendingPath)) Process.Start("explorer.exe", "/select,\"" + _preservedPendingPath + "\"");
                    else { string d = Path.GetDirectoryName(_preservedPendingPath); if (!string.IsNullOrEmpty(d) && Directory.Exists(d)) Process.Start("explorer.exe", "\"" + d + "\""); }
                }
                catch { }
                return;
            }
            if (_isDownloading) return;
            _isDownloading = true; _btnUpdate.Enabled = false; _btnUpdate.Text = "更新中…"; _btnLater.Text = "取消"; _lnkSkip.Enabled = false;
            _progressPercent = 0; _progressHost.Visible = true; _progressHost.Invalidate();
            _lblProgress.ForeColor = _pal.Accent; _lblProgress.Text = "正在连接发布节点并下载更新包…";

            _cts = new CancellationTokenSource();
            try
            {
                string staged = await UpdateManager.DownloadAndVerifyUpdateAsync(_manifest, Application.ExecutablePath, delegate(long done, long total)
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke((Action)delegate
                    {
                        if (IsDisposed) return;
                        _progressPercent = total > 0 ? (int)Math.Min(100, (done * 100L) / total) : 0;
                        _progressHost.Invalidate();
                        _lblProgress.Text = string.Format("正在下载 {0}%（{1:N0} KB / {2:N0} KB）…", _progressPercent, done / 1024, Math.Max(1, total / 1024));
                    });
                }, _cts.Token);

                _progressPercent = 100; _progressHost.Invalidate();
                _lblProgress.Text = "签名和文件校验通过，正在重启 SnapDeck…";
                Application.DoEvents();
                await Task.Run(delegate { UpdateManager.ApplyAndRestart(staged, delegate { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)delegate { Close(); if (_onRequestExitForUpdate != null) _onRequestExitForUpdate(); }); }); });
            }
            catch (OperationCanceledException) { _lblProgress.ForeColor = _pal.TextSecondary; _lblProgress.Text = "已取消更新。"; ResetButtonsAfterAbort(); }
            catch (UpdateLaunchBlockedException ex) { ApplyBlockedDegradedUiState(ex.Message, ex.PreservedPendingPath); }
            catch (Exception ex) { _lblProgress.ForeColor = _pal.Danger; _lblProgress.Text = ex.Message; ResetButtonsAfterAbort(); }
        }

        private void ApplyBlockedDegradedUiState(string message, string preservedPendingPath)
        {
            _isDownloading = false; _progressHost.Visible = false; _lnkSkip.Enabled = true;
            _lblProgress.ForeColor = _pal.Danger; _lblProgress.Text = message;
            if (!string.IsNullOrEmpty(preservedPendingPath))
            {
                _preservedPendingPath = preservedPendingPath;
                int bw = AppleTheme.S(155, _dpi), lw = AppleTheme.S(98, _dpi), gap = AppleTheme.S(8, _dpi);
                _btnUpdate.Text = "打开新版所在目录"; _btnUpdate.Enabled = true; _btnUpdate.Bounds = new Rectangle(_pad + _contentW - bw, _footY, bw, _btnH);
                _btnLater.Text = "稍后处理"; _btnLater.Bounds = new Rectangle(_pad + _contentW - bw - gap - lw, _footY, lw, _btnH);
            }
            else ResetButtonsAfterAbort();
        }

        private void ResetButtonsAfterAbort()
        {
            _isDownloading = false; _preservedPendingPath = null; _lnkSkip.Enabled = true; _progressHost.Visible = false;
            int bw = AppleTheme.S(108, _dpi), lw = AppleTheme.S(98, _dpi), gap = AppleTheme.S(8, _dpi);
            _btnUpdate.Enabled = true; _btnUpdate.Text = "重试更新"; _btnUpdate.Bounds = new Rectangle(_pad + _contentW - bw, _footY, bw, _btnH);
            _btnLater.Text = "稍后提醒"; _btnLater.Bounds = new Rectangle(_pad + _contentW - bw - gap - lw, _footY, lw, _btnH);
        }

        public static Bitmap RenderShowcaseBitmap(bool isDark)
        {
            var demo = new UpdateManifest { version = "3.3.9.0", size = 820 * 1024, notes = "• 长截图选区旁新增实时拼接预览窗，智能避障且防入画不抢焦\n• 抗企业水印零隔断长截图与悬停不误停悬浮胶囊工具栏" };
            using (var f = new UpdatePromptForm(demo, new Version(3, 3, 8, 0), new Version(3, 3, 9, 0), null, null, null, isDark)) return AppleTheme.CaptureFormBitmap(f, true);
        }

        public static Bitmap RenderBlockedErrorShowcaseBitmap(bool isDark)
        {
            var demo = new UpdateManifest { version = "3.3.9.0", size = 820 * 1024, notes = "• 抗企业杀软热替换加固" };
            using (var f = new UpdatePromptForm(demo, new Version(3, 3, 8, 0), new Version(3, 3, 9, 0), null, null, null, isDark))
            {
                f.ApplyBlockedDegradedUiState("安全软件拦截了自动启动（错误码 1450），已保留验签新版文件，可将目录加入信任区后手动启动。", @"%LOCALAPPDATA%\TableClipImg\PendingUpdate\SnapDeck.exe");
                return AppleTheme.CaptureFormBitmap(f, true);
            }
        }

        protected override void Dispose(bool disposing) { if (disposing && _appIconBmp != null) { _appIconBmp.Dispose(); _appIconBmp = null; } base.Dispose(disposing); }
    }
}
