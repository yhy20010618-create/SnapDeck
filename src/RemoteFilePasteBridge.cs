using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TableClipImg
{
    public sealed class RemoteVirtualFileDescriptor
    {
        public uint Flags, FileAttributes;
        public bool HasFileSize;
        public long ExpectedSize;
        public bool HasWriteTime;
        public DateTime WriteTimeUtc;
        public string RawFileName;
    }

    public sealed class FileFingerprintItem
    {
        public string FileName;
        public bool HasSize;
        public long Size;
        public bool HasWriteTime;
        public DateTime WriteTimeUtc;
        public string ContentSha256;
        internal string PendingHashSourcePath;
        // Recent and active records of the same copy share the original request.
        // A later copy of the same path must never inherit its background result.
        internal FileFingerprintItem HashOrigin;
    }

    public enum RemoteVirtualFileKind { None = 0, PptPacket = 1, IgnoredOwnPptEcho = 2, MaterializedFiles = 3, Skipped = 4, Cancelled = 5, Failed = 6 }

    public sealed class RemoteFileMaterializeResult
    {
        public bool Handled, Skipped, Cancelled, RecoveredFromLocalBounce;
        // Equal bytes cannot distinguish transport feedback from a new user copy.
        // Only a paste command may publish this sequence's private snapshot.
        internal bool AwaitPaste;
        internal string DirectTicket;
        // At least one member had only a declared length and a larger storage allocation.
        public bool UsedDeclaredLength;
        public string SkipReason, Error, BatchDir;
        public List<string> LocalFilePaths = new List<string>();
        public List<RemoteVirtualFileDescriptor> Descriptors = new List<RemoteVirtualFileDescriptor>();
        public List<long> ActualFileSizes = new List<long>();
        public List<string> ActualFileSha256s = new List<string>();
        public long TotalBytes, ElapsedMs;

        // Standalone callers can ask for verified original paths. A clipboard consumer may
        // open HDROP much later, so the tray always selects the private copy before writing.
        internal readonly List<FileStream> BounceReaders = new List<FileStream>();
        internal List<string> SnapshotPaths;

        internal void UseIncomingSnapshot()
        {
            FinishBounceAttempt(false);
        }

        internal void FinishBounceAttempt(bool published)
        {
            foreach (FileStream reader in BounceReaders) reader.Dispose();
            BounceReaders.Clear();
            if (SnapshotPaths == null) return;
            if (published)
            {
                RemoteFilePasteBridge.SafeDeleteDirectory(BatchDir);
                BatchDir = null;
            }
            else
            {
                LocalFilePaths = SnapshotPaths;
                RecoveredFromLocalBounce = false;
            }
            SnapshotPaths = null;
        }

        internal void Discard()
        {
            FinishBounceAttempt(false);
            RemoteFilePasteBridge.SafeDeleteDirectory(BatchDir);
        }
    }

    public sealed class RemoteVirtualFileDispatchResult
    {
        public RemoteVirtualFileKind Kind;
        public PptDecodedPacket PptPacket;
        public RemoteFileMaterializeResult FileResult;
        public string Error;
        public uint ObservedSequenceAfterRead;
        public bool DelayedRenderSeqFollowed;
    }

    public sealed class LockedShadowResult
    {
        public bool Created, Skipped, Cancelled, Retryable;
        public string SkipReason, Error, BatchDir, FirstLockedFileName;
        public int LockedCount, TotalCount;
        public long CopiedBytes, ElapsedMs;
        public List<string> FinalPaths = new List<string>();
        public List<FileFingerprintItem> OutgoingFingerprints = new List<FileFingerprintItem>();
    }

    public sealed class RemoteImagePrefetchResult
    {
        public bool Prefetched, Skipped, Cancelled, EmptyOrFailed, LooksLikeTabular;
        public string SkipReason, Error, OwnerProcess;
        public long DibBytes, ElapsedMs;
        public uint SequenceBefore, SequenceAfterRenderLocked, SequenceAfter;
    }

    /// <summary>
    /// Lossless cross-cloud-PC original file bridge, WPS/Office locked-file shadow snapshot engine,
    /// remote delayed-render CF_DIB in-place prefetcher (with zero-copy tabular probe), &amp; unified STA virtual-file dispatcher.
    /// </summary>
    public static class RemoteFilePasteBridge
    {
        public const string DropRootFolderName = "SnapDeck_Drop";
        public const string RemoteImagePrefetchOwnerProcess = "ElinkVdagent";
        public const int FileGroupHeaderSize = 4, FileDescriptorSize = 592;
        private const int OffFlags = 0, OffAttributes = 36, OffLastWriteTime = 56, OffSizeHigh = 64, OffSizeLow = 68, OffFileName = 72, FileNameFieldBytes = 520;

        public const uint FD_ATTRIBUTES = 0x00000004, FD_WRITESTIME = 0x00000020, FD_FILESIZE = 0x00000040, FILE_ATTRIBUTE_DIRECTORY = 0x00000010, FILE_ATTRIBUTE_NORMAL = 0x00000080;
        public const uint DROPEFFECT_COPY = 0x00000001, DROPEFFECT_MOVE = 0x00000002;
        private const long SyncHashMaxBatchBytes = 2L * 1024L * 1024L;

        public const long MaxBatchTotalBytes = 100L * 1024L * 1024L, MaxCacheTotalBytes = 300L * 1024L * 1024L;
        internal static volatile bool IndependentFiles;
        public const int StreamChunkBytes = 256 * 1024, MaxFilesPerBatch = 128;
        public const int DefaultChunkStallTimeoutMs = 12000, DefaultBatchTotalTimeoutMs = 60000, SlowNoticeThresholdMs = 400, CacheAlwaysKeepNewestBatches = 2;

        public static readonly TimeSpan OutgoingEchoTtl = TimeSpan.FromSeconds(12);
        public static readonly TimeSpan ActiveOutgoingEchoTtl = TimeSpan.FromMinutes(3);
        public static readonly TimeSpan ActiveMaterializedEchoTtl = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan MaterializedDedupTtl = TimeSpan.FromSeconds(8);
        public static readonly TimeSpan LocalBounceRecoveryTtl = TimeSpan.FromSeconds(8);
        public static readonly TimeSpan CacheStaleMaxAge = TimeSpan.FromHours(2);
        public static readonly uint CF_PREFERRED_DROPEFFECT = Win32Native.RegisterClipboardFormat("Preferred DropEffect");

        internal sealed class LocalOutgoingPathExpectation
        {
            public string FullPath;
            public string FileName;
            public long Size;
            public bool HasWriteTime;
            public DateTime LastWriteTimeUtc;
            public string ContentSha256;
        }

        private sealed class LocalOutgoingPathBatch
        {
            public DateTime RecordedUtc;
            public List<LocalOutgoingPathExpectation> SortedItems;
        }

        // Local host shell / file managers that natively consume FileGroupDescriptorW + FileContents:
        // NEVER touch FileContents or EmptyClipboard while foreground is here!
        private static readonly HashSet<string> LocalHostFileManagerPassthrough = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "totalcmd", "totalcmd64", "dopus", "xyplorer", "files", "onecommander",
            "doublecmd", "freecommander", "7zfm", "winrar", "bandizip", "peazip"
        };

        // Additional Electron / Qt / Desktop collaboration, IDE chat, email & note clients on local host
        // that only support CF_HDROP for Ctrl+V file attachment (in addition to all Chat & Browser processes).
        private static readonly HashSet<string> LocalHostExtraHdropTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "zoom", "element", "mattermost", "rocketchat",
            "code", "code - insiders", "cursor", "windsurf", "trae", "zed",
            "notion", "obsidian", "typora", "foxmail", "mailmaster", "thunderbird",
            "youdaonote", "yinxiang", "yuque", "wolai", "flowus", "shimo", "kdocs", "tencentdocs"
        };

        private static readonly HashSet<string> WindowsReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        private sealed class FileBatchFingerprint { public DateTime RecordedUtc; public List<FileFingerprintItem> SortedItems; }
        private static readonly object EchoLock = new object(), GuestDetectLock = new object(), TransferSessionLock = new object();
        private static readonly List<FileBatchFingerprint> RecentOutgoingFingerprints = new List<FileBatchFingerprint>();
        // A viewer may deliver the previous WeChat file after the next copy. Only
        // fingerprints of completed snapshots belong here, never paths or file bytes.
        private static readonly List<FileBatchFingerprint> WeChatSent = new List<FileBatchFingerprint>();
        private static readonly List<FileBatchFingerprint> RecentMaterializedFingerprints = new List<FileBatchFingerprint>();
        private static FileBatchFingerprint _activeOutgoingFingerprint;
        private static LocalOutgoingPathBatch _recentOutgoingLocalPaths;

        private static bool? _cloudPcGuestOverrideForTest, _cloudPcTransferSessionOverrideForTest;
        private static bool _cachedCloudPcGuest, _cachedElinkClientRunning;
        private static long _lastGuestCheckTicks, _lastElinkClientCheckTicks;
        private const long GuestCheckCacheTtlTicks = 15L * TimeSpan.TicksPerSecond, ElinkClientCheckCacheTtlTicks = 5L * TimeSpan.TicksPerSecond;

        public static void SetCloudPcTransferSessionOverrideForTest(bool? v) { lock (TransferSessionLock) { _cloudPcTransferSessionOverrideForTest = v; _lastElinkClientCheckTicks = 0; } }
        public static void SetCloudPcGuestOverrideForTest(bool? v) { lock (GuestDetectLock) { _cloudPcGuestOverrideForTest = v; _lastGuestCheckTicks = 0; } }

        public static bool IsLocalHostFileManagerProcess(string procName)
        {
            if (string.IsNullOrWhiteSpace(procName)) return false;
            string clean = procName.Trim();
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(0, clean.Length - 4);
            return clean.Length > 0 && LocalHostFileManagerPassthrough.Contains(clean);
        }

        /// <summary>
        /// Local host foreground-gated decision: returns true ONLY when the active local window is an IM, AI,
        /// browser, or Electron/desktop app that requires standard CF_HDROP to paste files (e.g. WeChat 3.x /
        /// Weixin 4.x / WXWork / QQ / TIM / Feishu / DingTalk / Doubao / Chrome / Edge / Orca / Antigravity).
        /// Strictly returns false for remote desktop viewers (ElinkClient/CloudDeck/RustDesk/mstsc), Windows
        /// Explorer &amp; file managers, transient overlays/IMEs, and desktop Office suites so Explorer exclusively
        /// owns ElinkClient's non-reentrant virtual file channel with zero contention.
        /// </summary>
        public static bool ShouldMaterializeRemoteFilesForLocalTarget(string procName)
        {
            if (string.IsNullOrWhiteSpace(procName)) return false;
            string clean = procName.Trim();
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(0, clean.Length - 4);
            if (clean.Length == 0) return false;

            if (NativeClipboard.IsTransientOverlayOrSelfProcess(clean) ||
                NativeClipboard.IsRemoteViewerProcess(clean) ||
                NativeClipboard.IsRemoteDesktopClipboardOwner(clean) ||
                LocalHostFileManagerPassthrough.Contains(clean) ||
                NativeClipboard.IsLocalOfficeProcess(clean))
                return false;

            return NativeClipboard.IsChatAppProcess(clean) ||
                   NativeClipboard.IsBrowserOrWebHostProcess(clean) ||
                   LocalHostExtraHdropTargets.Contains(clean);
        }

        public static bool IsCloudPcTransferSessionActive()
        {
            lock (TransferSessionLock) { if (_cloudPcTransferSessionOverrideForTest.HasValue) return _cloudPcTransferSessionOverrideForTest.Value; }
            if (IsCloudPcGuestEnvironment()) return true;
            lock (TransferSessionLock)
            {
                if (_cloudPcTransferSessionOverrideForTest.HasValue) return _cloudPcTransferSessionOverrideForTest.Value;
                long now = DateTime.UtcNow.Ticks;
                if (_lastElinkClientCheckTicks != 0 && (now - _lastElinkClientCheckTicks) < ElinkClientCheckCacheTtlTicks) return _cachedElinkClientRunning;
                _cachedElinkClientRunning = IsProcessRunning("ElinkClient") || IsProcessRunning("CloudDeck") || IsProcessRunning("uSmartView_VDI_Client") ||
                                            IsProcessRunning("RustDesk") || IsProcessRunning("mstsc");
                _lastElinkClientCheckTicks = now;
                return _cachedElinkClientRunning;
            }
        }

        public static bool IsCloudPcGuestEnvironment()
        {
            lock (GuestDetectLock)
            {
                if (_cloudPcGuestOverrideForTest.HasValue) return _cloudPcGuestOverrideForTest.Value;
                long now = DateTime.UtcNow.Ticks;
                if (_lastGuestCheckTicks != 0 && (now - _lastGuestCheckTicks) < GuestCheckCacheTtlTicks) return _cachedCloudPcGuest;
                _cachedCloudPcGuest = DetectCloudPcGuestUncached();
                _lastGuestCheckTicks = now;
                return _cachedCloudPcGuest;
            }
        }

        private static bool DetectCloudPcGuestUncached()
        {
            try
            {
                if (Directory.Exists(@"C:\ProgramData\Ecloud\ElinkGuestOS")) return true;
                string cad = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                if (!string.IsNullOrEmpty(cad) && Directory.Exists(Path.Combine(cad, "Ecloud", "ElinkGuestOS"))) return true;
            }
            catch { }
            if (IsProcessRunning("ElinkClipboard") || IsProcessRunning("ElinkVdagent")) return true;
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ElinkVdservice"))
                    if (k != null && ((k.GetValue("ImagePath") as string) ?? "").IndexOf("ElinkGuestOS", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                using (var k2 = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Ecloud\ElinkGuestOS"))
                    if (k2 != null) return true;
            }
            catch { }
            return false;
        }

        internal static bool IsProcessRunning(string processName)
        {
            Process[] procs = null;
            try { procs = Process.GetProcessesByName(processName); return procs != null && procs.Length > 0; }
            catch { return false; }
            finally { if (procs != null) for (int i = 0; i < procs.Length; i++) try { procs[i].Dispose(); } catch { } }
        }

        public static bool IsRemoteImagePrefetchOwner(string ownerProc, string overrideAllowedOwner = null)
        {
            if (string.IsNullOrEmpty(ownerProc)) return false;
            return string.Equals(ownerProc, string.IsNullOrEmpty(overrideAllowedOwner) ? RemoteImagePrefetchOwnerProcess : overrideAllowedOwner, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Cloud PC Guest-only, zero-heap-copy in-place prefetch for ElinkVdagent delayed-rendered CF_DIB.
        /// Also runs a lightweight (<0.2ms) tabular probe on CF_UNICODETEXT/HTML while clipboard is already open
        /// so TrayAppContext can register a zero-byte PendingLazyTable without copying multi-MB DIB onto UI thread.
        /// </summary>
        public static RemoteImagePrefetchResult PrefetchRemoteDibInPlace(
            uint expectedSeq, Func<bool> isCancelled = null, string overrideAllowedOwner = null, bool bypassOwnerCheckForTest = false)
        {
            RemoteImagePrefetchResult res = new RemoteImagePrefetchResult { SequenceBefore = expectedSeq, SequenceAfter = expectedSeq };
            if (!IsCloudPcGuestEnvironment()) { res.Skipped = true; res.SkipReason = "local-host-passthrough"; return res; }
            if (isCancelled != null && isCancelled()) { res.Cancelled = true; return res; }

            uint seqNow = NativeClipboard.GetClipboardSequenceNumber();
            res.SequenceBefore = res.SequenceAfter = seqNow;
            if (expectedSeq != 0 && seqNow != expectedSeq) { res.Cancelled = true; return res; }
            if (!NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB)) { res.Skipped = true; res.SkipReason = "no-dib"; return res; }
            if (NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP)) { res.Skipped = true; res.SkipReason = "has-hdrop"; return res; }
            if (PptClipboardBridge.HasIncomingRemoteVirtualFile()) { res.Skipped = true; res.SkipReason = "has-virtual-file"; return res; }

            string ownerPre = NativeClipboard.GetClipboardOwnerProcessName();
            res.OwnerProcess = ownerPre;
            if (!bypassOwnerCheckForTest && !IsRemoteImagePrefetchOwner(ownerPre, overrideAllowedOwner))
            { res.Skipped = true; res.SkipReason = "owner-mismatch:" + (string.IsNullOrEmpty(ownerPre) ? "none" : ownerPre); return res; }

            bool opened = false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if ((isCancelled != null && isCancelled()) || (expectedSeq != 0 && NativeClipboard.GetClipboardSequenceNumber() != expectedSeq))
                { res.Cancelled = true; return res; }
                if (Win32Native.OpenClipboard(IntPtr.Zero)) { opened = true; break; }
                if (attempt + 1 < 3) Thread.Sleep(10);
            }
            if (!opened) { res.Skipped = true; res.SkipReason = "clipboard-busy"; res.SequenceAfter = NativeClipboard.GetClipboardSequenceNumber(); return res; }

            try
            {
                if (isCancelled != null && isCancelled()) { res.Cancelled = true; return res; }
                uint lockedSeq = NativeClipboard.GetClipboardSequenceNumber();
                res.SequenceBefore = lockedSeq;
                if (expectedSeq != 0 && lockedSeq != expectedSeq) { res.Cancelled = true; return res; }

                string lockedOwner = NativeClipboard.GetClipboardOwnerProcessName();
                res.OwnerProcess = lockedOwner;
                if (!bypassOwnerCheckForTest && !IsRemoteImagePrefetchOwner(lockedOwner, overrideAllowedOwner))
                { res.Skipped = true; res.SkipReason = "owner-changed:" + (string.IsNullOrEmpty(lockedOwner) ? "none" : lockedOwner); return res; }

                if (!NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB)) { res.Skipped = true; res.SkipReason = "no-dib-under-lock"; return res; }
                if (NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP)) { res.Skipped = true; res.SkipReason = "has-hdrop-under-lock"; return res; }
                if (PptClipboardBridge.HasIncomingRemoteVirtualFile()) { res.Skipped = true; res.SkipReason = "has-virtual-file-under-lock"; return res; }

                Stopwatch renderSw = Stopwatch.StartNew();
                IntPtr hDib = Win32Native.GetClipboardData(NativeClipboard.CF_DIB);
                renderSw.Stop();
                res.ElapsedMs = renderSw.ElapsedMilliseconds;
                res.SequenceAfterRenderLocked = NativeClipboard.GetClipboardSequenceNumber();

                if (hDib == IntPtr.Zero) { res.EmptyOrFailed = true; res.Error = "get-dib-null"; return res; }
                ulong dibSize = Win32Native.GlobalSize(hDib).ToUInt64();
                if (dibSize == 0UL) { res.EmptyOrFailed = true; res.Error = "get-dib-zero-size"; return res; }

                res.DibBytes = dibSize > (ulong)long.MaxValue ? long.MaxValue : (long)dibSize;
                res.Prefetched = true;

                // Lightweight zero-DIB-copy tabular probe while clipboard is already open on background STA thread!
                // Short-circuits on CF_UNICODETEXT before requesting remote HTML/RTF over the wire.
                bool hasTxt = NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_UNICODETEXT);
                bool hasHtml = NativeClipboard.CF_HTML != 0 && NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HTML);
                bool hasRtf = NativeClipboard.CF_RTF != 0 && NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_RTF);
                if (hasTxt || hasHtml || hasRtf)
                {
                    string txt = "";
                    if (hasTxt)
                    {
                        byte[] txtB = Win32Native.TryReadClipboardHGlobalBytes(NativeClipboard.CF_UNICODETEXT, 2UL * 1024UL * 1024UL);
                        if (txtB != null && txtB.Length >= 2)
                        {
                            string s = Encoding.Unicode.GetString(txtB);
                            int z = s.IndexOf('\0');
                            txt = z >= 0 ? s.Substring(0, z) : s;
                        }
                    }
                    bool tabular = NativeClipboard.LooksLikeTabularDualFormat(null, null, txt);
                    if (!tabular && hasHtml)
                    {
                        byte[] htmlB = Win32Native.TryReadClipboardHGlobalBytes(NativeClipboard.CF_HTML, 4UL * 1024UL * 1024UL);
                        tabular = NativeClipboard.LooksLikeTabularDualFormat(htmlB, null, "");
                    }
                    if (!tabular && hasRtf)
                    {
                        byte[] rtfB = Win32Native.TryReadClipboardHGlobalBytes(NativeClipboard.CF_RTF, 4UL * 1024UL * 1024UL);
                        tabular = NativeClipboard.RtfHasTableCells(rtfB, 2);
                    }
                    res.LooksLikeTabular = tabular;
                }
                // Other delayed formats may have rendered during the probe. Never infer this sequence after unlocking.
                res.SequenceAfterRenderLocked = NativeClipboard.GetClipboardSequenceNumber();
                return res;
            }
            catch (Exception ex) { res.EmptyOrFailed = true; res.Error = "prefetch-exception:" + ex.Message; return res; }
            finally { Win32Native.CloseClipboard(); res.SequenceAfter = NativeClipboard.GetClipboardSequenceNumber(); }
        }

        public static Task<RemoteImagePrefetchResult> PrefetchRemoteDibInPlaceStaAsync(
            uint expectedSeq, Func<bool> isCancelled = null, string overrideAllowedOwner = null, bool bypassOwnerCheckForTest = false)
        {
            if (!IsCloudPcGuestEnvironment())
                return Task.FromResult(new RemoteImagePrefetchResult { Skipped = true, SkipReason = "local-host-passthrough", SequenceBefore = expectedSeq, SequenceAfter = expectedSeq });

            var tcs = new TaskCompletionSource<RemoteImagePrefetchResult>();
            Thread t = new Thread((ThreadStart)delegate
            {
                try { tcs.TrySetResult(PrefetchRemoteDibInPlace(expectedSeq, isCancelled, overrideAllowedOwner, bypassOwnerCheckForTest)); }
                catch (Exception ex) { tcs.TrySetResult(new RemoteImagePrefetchResult { EmptyOrFailed = true, Error = "sta-exception:" + ex.Message, SequenceBefore = expectedSeq, SequenceAfter = NativeClipboard.GetClipboardSequenceNumber() }); }
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return tcs.Task;
        }

        public static string GetDropRootDir(bool ensureExists)
        {
            string dir = Path.Combine(Path.GetTempPath(), DropRootFolderName);
            if (ensureExists && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return dir;
        }

        public static bool IsPathInsideDropCache(string filePath)
        {
            return IsPathInsideDirectory(filePath, GetDropRootDir(false)) ||
                   IsPathInsideDirectory(filePath, Path.Combine(Path.GetTempPath(), "tci_ppt"));
        }

        private static bool IsPathInsideDirectory(string filePath, string rootDir)
        {
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(rootDir)) return false;
            try
            {
                string fullRoot = EnsureTrailingSeparator(Path.GetFullPath(rootDir));
                return Path.GetFullPath(filePath).StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static string EnsureTrailingSeparator(string p)
        {
            return (string.IsNullOrEmpty(p) || p[p.Length - 1] == Path.DirectorySeparatorChar || p[p.Length - 1] == Path.AltDirectorySeparatorChar) ? p : (p + Path.DirectorySeparatorChar);
        }

        public static List<RemoteVirtualFileDescriptor> ParseFileGroupDescriptorW(byte[] rawBytes, out string error)
        {
            error = null;
            if (rawBytes == null || rawBytes.Length < FileGroupHeaderSize + FileDescriptorSize) { error = "descriptor-too-short"; return null; }
            uint cItems = Win32Native.ReadUInt32LE(rawBytes, 0);
            if (cItems == 0) { error = "descriptor-zero-items"; return null; }
            if (cItems > MaxFilesPerBatch) { error = "descriptor-too-many-items:" + cItems; return null; }
            ulong req = (ulong)FileGroupHeaderSize + (ulong)cItems * (ulong)FileDescriptorSize;
            if ((ulong)rawBytes.Length < req) { error = string.Format("descriptor-truncated({0}<{1})", rawBytes.Length, req); return null; }

            var list = new List<RemoteVirtualFileDescriptor>((int)cItems);
            for (int i = 0; i < (int)cItems; i++)
            {
                int b = FileGroupHeaderSize + i * FileDescriptorSize;
                uint dwFlags = Win32Native.ReadUInt32LE(rawBytes, b + OffFlags);
                uint dwAttrs = Win32Native.ReadUInt32LE(rawBytes, b + OffAttributes);
                uint ftLo = Win32Native.ReadUInt32LE(rawBytes, b + OffLastWriteTime);
                uint ftHi = Win32Native.ReadUInt32LE(rawBytes, b + OffLastWriteTime + 4);
                long ft = unchecked((long)(((ulong)ftHi << 32) | (ulong)ftLo));
                bool hasWriteTime = ((dwFlags & FD_WRITESTIME) != 0) && ft > 0;
                DateTime writeTimeUtc = DateTime.MinValue;
                if (hasWriteTime)
                {
                    try { writeTimeUtc = DateTime.FromFileTimeUtc(ft); }
                    catch { hasWriteTime = false; }
                }
                uint szHi = Win32Native.ReadUInt32LE(rawBytes, b + OffSizeHigh);
                uint szLo = Win32Native.ReadUInt32LE(rawBytes, b + OffSizeLow);
                // The size fields are undefined without FD_FILESIZE, even if nonzero.
                bool hasSize = (dwFlags & FD_FILESIZE) != 0;
                string rawName = Encoding.Unicode.GetString(rawBytes, b + OffFileName, FileNameFieldBytes);
                int z = rawName.IndexOf('\0');
                if (z >= 0) rawName = rawName.Substring(0, z);
                list.Add(new RemoteVirtualFileDescriptor
                {
                    Flags = dwFlags, FileAttributes = dwAttrs, HasFileSize = hasSize,
                    ExpectedSize = hasSize ? unchecked((long)(((ulong)szHi << 32) | (ulong)szLo)) : 0L,
                    HasWriteTime = hasWriteTime, WriteTimeUtc = writeTimeUtc,
                    RawFileName = rawName
                });
            }
            return list;
        }

        public static byte[] BuildFileGroupDescriptorW(IList<RemoteVirtualFileDescriptor> items)
        {
            if (items == null || items.Count == 0) throw new ArgumentException("items empty");
            byte[] buf = new byte[FileGroupHeaderSize + items.Count * FileDescriptorSize];
            Win32Native.WriteUInt32LE(buf, 0, (uint)items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                RemoteVirtualFileDescriptor it = items[i];
                int b = FileGroupHeaderSize + i * FileDescriptorSize;
                uint flags = it.Flags == 0 ? (FD_ATTRIBUTES | (it.HasFileSize ? FD_FILESIZE : 0u)) : (it.HasFileSize ? (it.Flags | FD_FILESIZE) : it.Flags);
                if (it.HasWriteTime && it.WriteTimeUtc > DateTime.MinValue) flags |= FD_WRITESTIME;
                uint attrs = (it.Flags == 0 && it.FileAttributes == 0) ? FILE_ATTRIBUTE_NORMAL : it.FileAttributes;
                Win32Native.WriteUInt32LE(buf, b + OffFlags, flags);
                Win32Native.WriteUInt32LE(buf, b + OffAttributes, attrs);
                if (it.HasWriteTime && it.WriteTimeUtc > DateTime.MinValue)
                {
                    ulong ft = unchecked((ulong)it.WriteTimeUtc.ToFileTimeUtc());
                    Win32Native.WriteUInt32LE(buf, b + OffLastWriteTime, (uint)(ft & 0xFFFFFFFFUL));
                    Win32Native.WriteUInt32LE(buf, b + OffLastWriteTime + 4, (uint)(ft >> 32));
                }
                if (it.HasFileSize && it.ExpectedSize >= 0)
                {
                    ulong sz = (ulong)it.ExpectedSize;
                    Win32Native.WriteUInt32LE(buf, b + OffSizeHigh, (uint)(sz >> 32));
                    Win32Native.WriteUInt32LE(buf, b + OffSizeLow, (uint)(sz & 0xFFFFFFFFUL));
                }
                string name = it.RawFileName ?? "";
                if (name.Length > 259) name = name.Substring(0, 259);
                byte[] nb = Encoding.Unicode.GetBytes(name);
                Buffer.BlockCopy(nb, 0, buf, b + OffFileName, nb.Length);
            }
            return buf;
        }

        public static bool ValidateDescriptorsForMaterialization(IList<RemoteVirtualFileDescriptor> descriptors, out string rejectReason, out long declaredTotalBytes)
        {
            rejectReason = null; declaredTotalBytes = 0;
            if (descriptors == null || descriptors.Count == 0) { rejectReason = "empty-descriptors"; return false; }
            if (descriptors.Count > MaxFilesPerBatch) { rejectReason = "too-many-files:" + descriptors.Count; return false; }
            for (int i = 0; i < descriptors.Count; i++)
            {
                RemoteVirtualFileDescriptor d = descriptors[i];
                if (d == null) { rejectReason = "null-descriptor"; return false; }
                if ((d.Flags & FD_ATTRIBUTES) != 0 && (d.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) { rejectReason = "contains-directory"; return false; }
                string raw = d.RawFileName != null ? d.RawFileName.Trim() : "";
                if (string.IsNullOrEmpty(raw)) { rejectReason = "empty-filename"; return false; }
                if (raw.IndexOf('\\') >= 0 || raw.IndexOf('/') >= 0) { rejectReason = "subdirectory-or-traversal"; return false; }
                if (raw == "." || raw == "..") { rejectReason = "path-traversal"; return false; }
                if (string.IsNullOrEmpty(SanitizeFileName(raw))) { rejectReason = "invalid-filename"; return false; }
                if (d.HasFileSize)
                {
                    if (d.ExpectedSize < 0) { rejectReason = "negative-file-size"; return false; }
                    if (d.ExpectedSize > MaxBatchTotalBytes || declaredTotalBytes > MaxBatchTotalBytes - d.ExpectedSize) { rejectReason = "exceeds-100mb-limit"; return false; }
                    declaredTotalBytes += d.ExpectedSize;
                }
            }
            return true;
        }

        private static string LimitNamePart(string value, int max)
        {
            if (value.Length <= max) return value;
            return value.Substring(0, char.IsHighSurrogate(value[max - 1]) ? max - 1 : max);
        }

        public static string SanitizeFileName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return null;
            string s = rawName.Trim();
            if (s.IndexOf('\\') >= 0 || s.IndexOf('/') >= 0 || s == "." || s == "..") return null;
            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                bool bad = ch < 0x20 || ch == '\\' || ch == '/' || Array.IndexOf(invalid, ch) >= 0;
                sb.Append(bad ? '_' : ch);
            }
            string cleaned = sb.ToString().TrimEnd(' ', '.');
            if (string.IsNullOrEmpty(cleaned) || cleaned == "." || cleaned == "..") return null;
            string stemCheck = Path.GetFileNameWithoutExtension(cleaned);
            if (!string.IsNullOrEmpty(stemCheck) && WindowsReservedDeviceNames.Contains(stemCheck)) cleaned = "_" + cleaned;
            if (cleaned.Length > 160)
            {
                string ext = LimitNamePart(Path.GetExtension(cleaned), 24);
                string stem = LimitNamePart(Path.GetFileNameWithoutExtension(cleaned), 160 - ext.Length).TrimEnd(' ', '.');
                cleaned = (string.IsNullOrEmpty(stem) ? "file" : stem) + ext;
            }
            return cleaned;
        }

        internal static string AllocateUniquePathInBatch(string batchDir, string sanitizedFileName, HashSet<string> usedLowerNames)
        {
            string candidate = sanitizedFileName;
            if (usedLowerNames.Contains(candidate.ToLowerInvariant()))
            {
                string stem = Path.GetFileNameWithoutExtension(sanitizedFileName), ext = Path.GetExtension(sanitizedFileName);
                int suffix = 2;
                while (usedLowerNames.Contains(candidate.ToLowerInvariant())) candidate = string.Format("{0}_{1}{2}", stem, suffix++, ext);
            }
            usedLowerNames.Add(candidate.ToLowerInvariant());
            string fullDest = Path.GetFullPath(Path.Combine(batchDir, candidate));
            if (!fullDest.StartsWith(EnsureTrailingSeparator(Path.GetFullPath(batchDir)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("path-escape-blocked");
            return fullDest;
        }

        public static bool NeedsReadWriteShadow(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;
            try { using (new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read)) return false; }
            catch (IOException ioEx) { int code = ioEx.HResult & 0xFFFF; return code == 32 || code == 33; }
            catch { return false; }
        }

        internal static bool IsWeChatFileOwner(string owner)
        {
            if (string.IsNullOrWhiteSpace(owner)) return false;
            if (owner.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) owner = owner.Substring(0, owner.Length - 4);
            return string.Equals(owner, "WeChat", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(owner, "Weixin", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(owner, "WeChatAppEx", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(owner, "WeixinAppEx", StringComparison.OrdinalIgnoreCase);
        }

        // Do not interpret message text, URLs or private WeChat data as paths.
        // A null list on success denotes a virtual-only copy (read via OLE).
        internal static bool TryReadWeChatCopy(uint seq, IntPtr owner, bool virtualOnly, out List<string> paths)
        {
            paths = null;
            if (seq == 0 || owner == IntPtr.Zero || !Win32Native.OpenClipboardRetry(IntPtr.Zero, 3, 0)) return false;
            try
            {
                if (NativeClipboard.GetClipboardSequenceNumber() != seq || Win32Native.GetClipboardOwner() != owner) return false;
                uint effect;
                if (!TryReadCopyEffect(out effect)) return false;
                if (!virtualOnly)
                {
                    IntPtr drop = Win32Native.GetClipboardData(NativeClipboard.CF_HDROP);
                    if (drop == IntPtr.Zero) return false;
                    paths = Win32Native.ReadDropFilesFromHGlobal(drop, MaxFilesPerBatch);
                    if (paths.Count == 0) return false;
                }
                return NativeClipboard.GetClipboardSequenceNumber() == seq && Win32Native.GetClipboardOwner() == owner;
            }
            finally { Win32Native.CloseClipboard(); }
        }

        private static bool TryReadCopyEffect(out uint flags)
        {
            flags = 0;
            if (CF_PREFERRED_DROPEFFECT == 0 || !NativeClipboard.IsClipboardFormatAvailable(CF_PREFERRED_DROPEFFECT)) return true;
            byte[] effect = Win32Native.TryReadClipboardHGlobalBytes(CF_PREFERRED_DROPEFFECT, 64);
            if (effect == null || effect.Length < 4) return false;
            flags = Win32Native.ReadUInt32LE(effect, 0);
            return (flags & DROPEFFECT_MOVE) == 0 && (flags == 0 || (flags & DROPEFFECT_COPY) != 0);
        }

        internal static bool IsImageFile(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".png": case ".bmp": case ".gif": case ".jpg": case ".jpeg":
                case ".webp": case ".tif": case ".tiff": case ".heic": case ".avif":
                    return true;
                default: return false;
            }
        }

        // A genuine empty text file is valid. A zero-length Office/PDF file cannot
        // contain a document and may be a not-yet-downloaded chat attachment.
        internal static bool EmptyDocument(string name, long size)
        {
            if (size != 0) return false;
            switch (Path.GetExtension(name).ToLowerInvariant())
            {
                case ".doc": case ".docx": case ".docm": case ".wps":
                case ".xls": case ".xlsx": case ".xlsm": case ".et":
                case ".ppt": case ".pptx": case ".pptm": case ".dps": case ".pdf":
                    return true;
                default: return false;
            }
        }

        internal static bool IsLocalWeChatPath(string path)
        {
            return !string.IsNullOrEmpty(path) && path.Length >= 3 && path[1] == ':' && path[2] == '\\' &&
                path.IndexOf(':', 2) < 0 && new DriveInfo(path.Substring(0, 1)).DriveType == DriveType.Fixed;
        }

        // A missing/placeholder path can coexist with valid paths. Verify every
        // available original before replacing the entire selection with streams.
        internal static bool MatchesWeChatSelection(IList<string> originals, RemoteFileMaterializeResult files, Func<bool> stale)
        {
            if (originals.Count != files.LocalFilePaths.Count) return false;
            for (int i = 0; i < originals.Count; i++)
            {
                string path = originals[i];
                if (stale() || !IsLocalWeChatPath(path) || IsPathInsideDropCache(path) ||
                    !string.Equals(Path.GetFileName(files.LocalFilePaths[i]), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
                    return false;
                FileAttributes attrs;
                try { attrs = File.GetAttributes(path); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return false;
                var fi = new FileInfo(path);
                long length = fi.Length;
                if (EmptyDocument(fi.Name, length)) continue;
                DateTime modified = fi.LastWriteTimeUtc;
                if (length != files.ActualFileSizes[i] || string.IsNullOrEmpty(files.ActualFileSha256s[i]) ||
                    !string.Equals(TryComputeFileSha256Hex(path), files.ActualFileSha256s[i], StringComparison.OrdinalIgnoreCase))
                    return false;
                fi.Refresh();
                if (!fi.Exists || fi.Length != length || fi.LastWriteTimeUtc != modified) return false;
            }
            return !stale();
        }

        public static LockedShadowResult CreateShadowCopiesForLockedFiles(
            IList<string> filePaths, uint preferredDropEffect = 0, Func<bool> isCancelled = null, string overrideDropRoot = null,
            bool weChatCopy = false)
        {
            Stopwatch sw = Stopwatch.StartNew();
            LockedShadowResult res = new LockedShadowResult();
            if ((preferredDropEffect & DROPEFFECT_MOVE) != 0) { res.Skipped = true; res.SkipReason = "move-cut-passthrough"; return res; }
            if (!weChatCopy && !IsCloudPcTransferSessionActive()) { res.Skipped = true; res.SkipReason = "no-cloud-session"; return res; }
            if (isCancelled != null && isCancelled()) { res.Cancelled = true; return res; }
            if (filePaths == null || filePaths.Count == 0) { res.Skipped = true; res.SkipReason = "empty-paths"; return res; }
            if (filePaths.Count > MaxFilesPerBatch) { res.Skipped = true; res.SkipReason = "too-many-files:" + filePaths.Count; return res; }
            res.TotalCount = filePaths.Count;

            long[] declaredSizes = new long[filePaths.Count];
            DateTime[] sourceTimes = new DateTime[filePaths.Count];
            string[] fileNames = new string[filePaths.Count];
            long declaredBatchTotal = 0;
            for (int i = 0; i < filePaths.Count; i++)
            {
                if (isCancelled != null && isCancelled()) { res.Cancelled = true; return res; }
                string p = filePaths[i];
                if (string.IsNullOrWhiteSpace(p)) { res.Skipped = true; res.SkipReason = "empty-path"; return res; }
                if (IsPathInsideDropCache(p) || (!string.IsNullOrEmpty(overrideDropRoot) && IsPathInsideDirectory(p, overrideDropRoot))) { res.Skipped = true; res.SkipReason = "inside-drop-cache"; return res; }
                try
                {
                    if (weChatCopy && !IsLocalWeChatPath(p))
                    { res.Skipped = true; res.SkipReason = "non-local-path"; return res; }
                    if (Directory.Exists(p)) { res.Skipped = true; res.SkipReason = "contains-directory"; return res; }
                    FileInfo fi = new FileInfo(p);
                    if (!fi.Exists) { res.Skipped = true; res.SkipReason = "file-missing"; return res; }
                    if (weChatCopy && (fi.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                    { res.Skipped = true; res.SkipReason = "not-local-file"; return res; }
                    if (weChatCopy && EmptyDocument(fi.Name, fi.Length))
                    { res.Skipped = true; res.SkipReason = "empty-document"; return res; }
                    if (fi.Length < 0 || fi.Length > MaxBatchTotalBytes || declaredBatchTotal > MaxBatchTotalBytes - fi.Length) { res.Skipped = true; res.SkipReason = "exceeds-100mb-limit"; return res; }
                    sourceTimes[i] = fi.LastWriteTimeUtc;
                    declaredSizes[i] = fi.Length; fileNames[i] = fi.Name; declaredBatchTotal += fi.Length;
                }
                catch { res.Skipped = true; res.SkipReason = "stat-failed"; return res; }
            }

            bool[] isLocked = new bool[filePaths.Count];
            int lockedCount = 0; long unlockedTotalBytes = 0;
            for (int i = 0; i < filePaths.Count; i++)
            {
                if (isCancelled != null && isCancelled()) { res.Cancelled = true; return res; }
                if (weChatCopy || NeedsReadWriteShadow(filePaths[i])) { isLocked[i] = true; lockedCount++; }
                else unlockedTotalBytes += declaredSizes[i];
            }
            if (lockedCount == 0) { res.Skipped = true; res.SkipReason = "no-locked-files"; return res; }
            for (int i = 0; i < fileNames.Length; i++)
                if (EmptyDocument(fileNames[i], declaredSizes[i]))
                { res.Skipped = res.Retryable = true; res.SkipReason = "empty-document"; return res; }

            string batchDir = CreateBatchDir(overrideDropRoot);
            res.BatchDir = batchDir;
            byte[] buffer = new byte[StreamChunkBytes];
            var usedLowerNames = new HashSet<string>(StringComparer.Ordinal);
            bool succeeded = false;
            try
            {
                long copiedLockedBytes = 0;
                for (int i = 0; i < filePaths.Count; i++)
                {
                    if (isCancelled != null && isCancelled()) { res.Cancelled = true; return res; }
                    string srcPath = filePaths[i];
                    if (!isLocked[i])
                    {
                        res.FinalPaths.Add(srcPath);
                        res.OutgoingFingerprints.Add(new FileFingerprintItem
                        {
                            FileName = fileNames[i], HasSize = true, Size = declaredSizes[i],
                            HasWriteTime = true, WriteTimeUtc = sourceTimes[i],
                            ContentSha256 = TryComputeFileSha256Hex(srcPath)
                        });
                        continue;
                    }
                    string safeName = SanitizeFileName(fileNames[i]);
                    if (string.IsNullOrEmpty(safeName)) { res.Skipped = true; res.SkipReason = "invalid-filename"; return res; }
                    string destPath = AllocateUniquePathInBatch(batchDir, safeName, usedLowerNames);
                    long fileCopied = 0;
                    string copiedSha = null;
                    using (var sha = SHA256.Create())
                    using (var srcFs = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, StreamChunkBytes))
                    using (var dstFs = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, StreamChunkBytes))
                    {
                        int read;
                        while ((read = srcFs.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (isCancelled != null && isCancelled()) { res.Cancelled = true; return res; }
                            if (unlockedTotalBytes + copiedLockedBytes + fileCopied + read > MaxBatchTotalBytes) { res.Skipped = true; res.SkipReason = "exceeds-100mb-limit"; return res; }
                            sha.TransformBlock(buffer, 0, read, null, 0);
                            dstFs.Write(buffer, 0, read); fileCopied += read;
                        }
                        sha.TransformFinalBlock(buffer, 0, 0);
                        copiedSha = BytesToLowerHex(sha.Hash);
                        dstFs.Flush();
                    }
                    if (fileCopied != declaredSizes[i])
                    { res.Skipped = res.Retryable = true; res.SkipReason = "source-changing"; return res; }
                    copiedLockedBytes += fileCopied;
                    string destName = Path.GetFileName(destPath);
                    if (string.IsNullOrEmpty(res.FirstLockedFileName)) res.FirstLockedFileName = destName;
                    res.FinalPaths.Add(destPath);
                    res.OutgoingFingerprints.Add(new FileFingerprintItem
                    {
                        FileName = destName, HasSize = true, Size = fileCopied,
                        HasWriteTime = true, WriteTimeUtc = sourceTimes[i], ContentSha256 = copiedSha
                    });
                }
                // An earlier file can change while a later one is being copied.
                for (int i = 0; i < filePaths.Count; i++)
                {
                    if (isCancelled != null && isCancelled()) { res.Cancelled = true; return res; }
                    var fi = new FileInfo(filePaths[i]);
                    if (!fi.Exists || fi.Length != declaredSizes[i] || fi.LastWriteTimeUtc != sourceTimes[i])
                    { res.Skipped = res.Retryable = true; res.SkipReason = "source-changing"; return res; }
                }
                sw.Stop();
                res.LockedCount = lockedCount; res.CopiedBytes = copiedLockedBytes; res.ElapsedMs = sw.ElapsedMilliseconds;
                succeeded = res.Created = (res.FinalPaths.Count == filePaths.Count && lockedCount > 0);
                return res;
            }
            catch (Exception ex)
            {
                int code = ex.HResult & 0xffff;
                res.Retryable = ex is IOException && (code == 32 || code == 33 || code == 2);
                res.Error = "shadow-copy-failed:" + code;
                return res;
            }
            finally { if (!succeeded) { res.FinalPaths.Clear(); res.OutgoingFingerprints.Clear(); SafeDeleteDirectory(batchDir); } }
        }

        // The editor may save in place without changing the length or the visible write time.
        // Also exercise the receiver's stricter sharing mode before advertising the paths.
        internal static bool CanTransferShadow(IList<string> sources, LockedShadowResult shadow, Func<bool> stale)
        {
            if (!shadow.Created || sources.Count != shadow.FinalPaths.Count ||
                sources.Count != shadow.OutgoingFingerprints.Count) return false;
            for (int i = 0; i < sources.Count; i++)
            {
                if (stale()) return false;
                var item = shadow.OutgoingFingerprints[i];
                string path = shadow.FinalPaths[i];
                if (string.IsNullOrEmpty(item.ContentSha256) ||
                    TryComputeFileSha256Hex(path, item.Size, FileShare.Read) != item.ContentSha256) return false;
                if (path != sources[i] && (stale() ||
                    TryComputeFileSha256Hex(sources[i], item.Size) != item.ContentSha256)) return false;
            }
            return !stale();
        }

        internal static string CreateBatchDir(string overrideDropRoot)
        {
            string dropRoot = string.IsNullOrEmpty(overrideDropRoot) ? GetDropRootDir(true) : overrideDropRoot;
            if (!Directory.Exists(dropRoot)) Directory.CreateDirectory(dropRoot);
            string batchDir = Path.Combine(dropRoot, string.Format("{0:yyyyMMdd_HHmmss_fff}_{1}", DateTime.Now, Guid.NewGuid().ToString("N").Substring(0, 8)));
            Directory.CreateDirectory(batchDir);
            return batchDir;
        }

        public static int RecordLocalOutgoingClipboardFiles(IntPtr hwnd)
        {
            List<string> p; uint e;
            return RecordLocalOutgoingClipboardFiles(hwnd, out p, out e);
        }

        public static int RecordLocalOutgoingClipboardFiles(IntPtr hwnd, out List<string> eligibleLocalPaths, out uint preferredDropEffect)
        {
            bool busy;
            uint seq = 0;
            return RecordLocalOutgoingClipboardFiles(hwnd, out eligibleLocalPaths, out preferredDropEffect, out busy, ref seq, IntPtr.Zero);
        }

        internal static int RecordLocalOutgoingClipboardFiles(IntPtr hwnd, out List<string> eligibleLocalPaths,
            out uint preferredDropEffect, out bool busy, ref uint expected, IntPtr owner)
        {
            busy = false;
            eligibleLocalPaths = null; preferredDropEffect = 0;
            if (!NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP)) return 0;
            List<string> paths = null;
            bool guarded = expected != 0;
            if (!Win32Native.OpenClipboardRetry(hwnd, guarded ? 1 : 8, 3)) { busy = true; return 0; }
            try
            {
                if (guarded && (NativeClipboard.GetClipboardSequenceNumber() != expected || Win32Native.GetClipboardOwner() != owner)) return 0;
                IntPtr hDrop = Win32Native.GetClipboardData(NativeClipboard.CF_HDROP);
                if (hDrop == IntPtr.Zero) return 0;
                paths = Win32Native.ReadDropFilesFromHGlobal(hDrop, MaxFilesPerBatch);
                if (paths.Count == 0) return 0;
                if (!TryReadCopyEffect(out preferredDropEffect)) return 0;
                // GetClipboardData may render an Explorer format lazily. Only follow a
                // render observed under this lock, never a copy which races CloseClipboard.
                if (guarded)
                {
                    uint rendered = NativeClipboard.GetClipboardSequenceNumber();
                    if (rendered == 0 || Win32Native.GetClipboardOwner() != owner ||
                        (rendered != expected && owner == IntPtr.Zero)) return 0;
                    expected = rendered;
                }
            }
            catch { return 0; }
            finally { Win32Native.CloseClipboard(); }

            if (guarded && (NativeClipboard.GetClipboardSequenceNumber() != expected || Win32Native.GetClipboardOwner() != owner)) return 0;
            if (paths == null || paths.Count == 0) return 0;
            var items = new List<FileFingerprintItem>(paths.Count);
            var localPathItems = new List<LocalOutgoingPathExpectation>(paths.Count);
            long totalSize = 0;
            for (int i = 0; i < paths.Count; i++)
            {
                string p = paths[i];
                if (string.IsNullOrWhiteSpace(p) || IsPathInsideDropCache(p)) return 0;
                try
                {
                    if (Directory.Exists(p)) return 0;
                    FileInfo fi = new FileInfo(p);
                    if (!fi.Exists) return 0;
                    totalSize += fi.Length;
                    items.Add(new FileFingerprintItem
                    {
                        FileName = fi.Name, HasSize = true, Size = fi.Length,
                        HasWriteTime = true, WriteTimeUtc = fi.LastWriteTimeUtc,
                        PendingHashSourcePath = fi.FullName
                    });
                    localPathItems.Add(new LocalOutgoingPathExpectation
                    {
                        FullPath = fi.FullName, FileName = fi.Name, Size = fi.Length,
                        HasWriteTime = true, LastWriteTimeUtc = fi.LastWriteTimeUtc
                    });
                }
                catch { return 0; }
            }
            if (items.Count > 0)
            {
                bool hashSync = totalSize <= SyncHashMaxBatchBytes;
                if (hashSync)
                {
                    for (int i = 0; i < localPathItems.Count; i++)
                    {
                        string sha = TryHashOriginal(items[i]);
                        items[i].ContentSha256 = sha;
                        localPathItems[i].ContentSha256 = sha;
                    }
                }
                DateTime nowUtc = DateTime.UtcNow;
                RecordLocalOutgoingFiles(items, nowUtc);
                RecordLocalOutgoingPathExpectations(localPathItems, nowUtc);
                if (!hashSync && totalSize <= MaxBatchTotalBytes)
                {
                    var localSnapshot = localPathItems;
                    Task.Run(delegate
                    {
                        for (int i = 0; i < localSnapshot.Count; i++)
                        {
                            string sha = TryHashOriginal(items[i]);
                            if (string.IsNullOrEmpty(sha)) continue;
                            lock (EchoLock)
                            {
                                localSnapshot[i].ContentSha256 = sha;
                                BackfillHashLocked(items[i], sha);
                            }
                        }
                    });
                }
                eligibleLocalPaths = paths;
            }
            return items.Count;
        }

        private static string TryHashOriginal(FileFingerprintItem original)
        {
            if (!original.HasSize || !original.HasWriteTime || string.IsNullOrEmpty(original.PendingHashSourcePath)) return null;
            try
            {
                var fi = new FileInfo(original.PendingHashSourcePath);
                if (!fi.Exists || fi.Length != original.Size || fi.LastWriteTimeUtc != original.WriteTimeUtc) return null;
                string digest = TryComputeFileSha256Hex(fi.FullName);
                fi.Refresh();
                return fi.Exists && fi.Length == original.Size && fi.LastWriteTimeUtc == original.WriteTimeUtc ? digest : null;
            }
            catch { return null; }
        }

        private static void BackfillHashLocked(FileFingerprintItem original, string sha)
        {
            for (int b = 0; b < RecentOutgoingFingerprints.Count; b++)
                BackfillBatchHashLocked(RecentOutgoingFingerprints[b].SortedItems, original, sha);
            if (_activeOutgoingFingerprint != null)
                BackfillBatchHashLocked(_activeOutgoingFingerprint.SortedItems, original, sha);
        }

        private static void BackfillBatchHashLocked(List<FileFingerprintItem> items, FileFingerprintItem original, string sha)
        {
            if (items == null) return;
            for (int i = 0; i < items.Count; i++)
                if (items[i].HashOrigin == original && string.IsNullOrEmpty(items[i].ContentSha256))
                    items[i].ContentSha256 = sha;
        }

        [ThreadStatic] private static byte[] _tlsHashBuffer;
        [ThreadStatic] private static SHA256Cng _tlsSha256;

        internal static string TryComputeFileSha256Hex(string filePath, long maxBytes = MaxBatchTotalBytes)
        {
            return TryComputeFileSha256Hex(filePath, maxBytes, FileShare.ReadWrite | FileShare.Delete);
        }

        private static string TryComputeFileSha256Hex(string filePath, long maxBytes, FileShare share)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return null;
            try
            {
                FileInfo fi = new FileInfo(filePath);
                if (!fi.Exists || fi.Length < 0 || fi.Length > maxBytes) return null;
                byte[] buf = _tlsHashBuffer ?? (_tlsHashBuffer = new byte[StreamChunkBytes]);
                SHA256Cng sha = _tlsSha256;
                if (sha == null) _tlsSha256 = sha = new SHA256Cng();
                else sha.Initialize();
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, share, 4096, FileOptions.SequentialScan))
                {
                    int read; long bytes = 0;
                    while ((read = fs.Read(buf, 0, buf.Length)) > 0)
                    {
                        bytes += read;
                        if (bytes > maxBytes) return null;
                        sha.TransformBlock(buf, 0, read, null, 0);
                    }
                    if (bytes != fi.Length) return null;
                    sha.TransformFinalBlock(buf, 0, 0);
                    return BytesToLowerHex(sha.Hash);
                }
            }
            catch { _tlsSha256 = null; return null; }
        }

        internal static string BytesToLowerHex(byte[] hash)
        {
            if (hash == null || hash.Length == 0) return null;
            char[] c = new char[hash.Length * 2];
            const string hex = "0123456789abcdef";
            for (int i = 0; i < hash.Length; i++)
            {
                c[i * 2] = hex[hash[i] >> 4];
                c[i * 2 + 1] = hex[hash[i] & 0x0F];
            }
            return new string(c);
        }

        private static void RecordLocalOutgoingPathExpectations(List<LocalOutgoingPathExpectation> items, DateTime nowUtc)
        {
            if (items == null || items.Count == 0) return;
            var sorted = new List<LocalOutgoingPathExpectation>(items);
            sorted.Sort(delegate(LocalOutgoingPathExpectation a, LocalOutgoingPathExpectation b)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(a.FileName, b.FileName);
                return c != 0 ? c : a.Size.CompareTo(b.Size);
            });
            lock (EchoLock) { _recentOutgoingLocalPaths = new LocalOutgoingPathBatch { RecordedUtc = nowUtc, SortedItems = sorted }; }
        }

        internal static void RecordLocalOutgoingPathsForTest(IList<string> paths, DateTime? nowUtc = null)
        {
            if (paths == null || paths.Count == 0) return;
            var items = new List<FileFingerprintItem>(paths.Count);
            var localItems = new List<LocalOutgoingPathExpectation>(paths.Count);
            for (int i = 0; i < paths.Count; i++)
            {
                FileInfo fi = new FileInfo(paths[i]);
                if (!fi.Exists) continue;
                string sha = TryComputeFileSha256Hex(fi.FullName);
                items.Add(new FileFingerprintItem
                {
                    FileName = fi.Name, HasSize = true, Size = fi.Length,
                    HasWriteTime = true, WriteTimeUtc = fi.LastWriteTimeUtc, ContentSha256 = sha
                });
                localItems.Add(new LocalOutgoingPathExpectation
                {
                    FullPath = fi.FullName, FileName = fi.Name, Size = fi.Length,
                    HasWriteTime = true, LastWriteTimeUtc = fi.LastWriteTimeUtc, ContentSha256 = sha
                });
            }
            if (items.Count > 0)
            {
                DateTime ts = nowUtc ?? DateTime.UtcNow;
                RecordLocalOutgoingFiles(items, ts);
                RecordLocalOutgoingPathExpectations(localItems, ts);
            }
        }

        /// <summary>
        /// Candidate matcher for local bounce recovery (within LocalBounceRecoveryTtl = 8s):
        /// matches count, filename, exact byte size, and (when present) modification timestamp.
        /// Production Local Host further verifies actual remote FileContents SHA-256 against the local file
        /// before restoring the local path so same-name same-size different-content files never collide!
        /// </summary>
        internal static List<LocalOutgoingPathExpectation> TryMatchRecentOutgoingLocalPaths(
            IList<RemoteVirtualFileDescriptor> descriptors, DateTime? arrivalUtc = null)
        {
            if (descriptors == null || descriptors.Count == 0) return null;
            DateTime ts = arrivalUtc ?? DateTime.UtcNow;
            var incoming = new List<FileFingerprintItem>(descriptors.Count);
            for (int i = 0; i < descriptors.Count; i++)
            {
                RemoteVirtualFileDescriptor d = descriptors[i];
                if (d == null || !d.HasFileSize || d.ExpectedSize < 0) return null;
                string name = (d.RawFileName ?? "").Trim();
                if (name.Length == 0) return null;
                incoming.Add(new FileFingerprintItem
                {
                    FileName = name, HasSize = true, Size = d.ExpectedSize,
                    HasWriteTime = d.HasWriteTime, WriteTimeUtc = d.WriteTimeUtc
                });
            }
            List<FileFingerprintItem> sortedIn = SortFingerprintItems(incoming);

            List<LocalOutgoingPathExpectation> candidates = null;
            lock (EchoLock)
            {
                if (_recentOutgoingLocalPaths == null) return null;
                TimeSpan age = ts - _recentOutgoingLocalPaths.RecordedUtc;
                if (age < TimeSpan.Zero || age > LocalBounceRecoveryTtl) { _recentOutgoingLocalPaths = null; return null; }
                List<LocalOutgoingPathExpectation> stored = _recentOutgoingLocalPaths.SortedItems;
                if (stored == null || stored.Count != sortedIn.Count) return null;
                for (int i = 0; i < stored.Count; i++)
                {
                    if (!string.Equals(stored[i].FileName, sortedIn[i].FileName, StringComparison.OrdinalIgnoreCase) ||
                        stored[i].Size != sortedIn[i].Size)
                        return null;
                    if (stored[i].HasWriteTime && sortedIn[i].HasWriteTime &&
                        Math.Abs((stored[i].LastWriteTimeUtc - sortedIn[i].WriteTimeUtc).Ticks) > TimeSpan.TicksPerMillisecond)
                        return null;
                }
                candidates = new List<LocalOutgoingPathExpectation>(stored.Count);
                for (int i = 0; i < stored.Count; i++)
                    candidates.Add(new LocalOutgoingPathExpectation
                    {
                        FullPath = stored[i].FullPath, FileName = stored[i].FileName, Size = stored[i].Size,
                        HasWriteTime = stored[i].HasWriteTime, LastWriteTimeUtc = stored[i].LastWriteTimeUtc,
                        ContentSha256 = stored[i].ContentSha256
                    });
            }

            // Only match cached metadata here. File I/O and the live hash belong on the
            // materialization STA (or in the explicit direct-recovery callback).
            return candidates;
        }

        internal static List<string> TryVerifyLocalBounceRecoveryPaths(IList<LocalOutgoingPathExpectation> expected)
        {
            if (expected == null || expected.Count == 0) return null;
            var verified = new List<string>(expected.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                LocalOutgoingPathExpectation item = expected[i];
                if (item == null || string.IsNullOrWhiteSpace(item.FullPath) || IsPathInsideDropCache(item.FullPath)) return null;
                try
                {
                    if (Directory.Exists(item.FullPath)) return null;
                    FileInfo fi = new FileInfo(item.FullPath);
                    if (!fi.Exists || fi.Length != item.Size) return null;
                    if (item.HasWriteTime && fi.LastWriteTimeUtc != item.LastWriteTimeUtc) return null;
                    if (!string.IsNullOrEmpty(item.ContentSha256))
                    {
                        string liveSha = TryComputeFileSha256Hex(fi.FullName);
                        if (string.IsNullOrEmpty(liveSha) || !string.Equals(liveSha, item.ContentSha256, StringComparison.OrdinalIgnoreCase))
                            return null;
                    }
                    verified.Add(fi.FullName);
                }
                catch { return null; }
            }
            return verified;
        }

        private static List<string> TryMatchVerifiedLocalBounceByContent(
            IList<LocalOutgoingPathExpectation> candidates,
            IList<RemoteVirtualFileDescriptor> descriptors,
            IList<long> actualSizes,
            IList<string> actualSha256s, List<FileStream> readers, Func<bool> cancelled, Action progress)
        {
            if (candidates == null || descriptors == null || actualSizes == null || actualSha256s == null ||
                candidates.Count == 0 || candidates.Count != descriptors.Count ||
                actualSizes.Count != descriptors.Count || actualSha256s.Count != descriptors.Count)
                return null;

            var incoming = new List<FileFingerprintItem>(descriptors.Count);
            for (int i = 0; i < descriptors.Count; i++)
            {
                if (string.IsNullOrEmpty(actualSha256s[i])) return null;
                incoming.Add(new FileFingerprintItem
                {
                    FileName = descriptors[i] != null && descriptors[i].RawFileName != null ? descriptors[i].RawFileName.Trim() : "",
                    HasSize = true,
                    Size = actualSizes[i],
                    HasWriteTime = descriptors[i] != null && descriptors[i].HasWriteTime,
                    WriteTimeUtc = descriptors[i] != null ? descriptors[i].WriteTimeUtc : DateTime.MinValue,
                    ContentSha256 = actualSha256s[i]
                });
            }
            var order = new List<int>(incoming.Count);
            for (int i = 0; i < incoming.Count; i++) order.Add(i);
            order.Sort(delegate(int a, int b) { return CompareFingerprintItems(incoming[a], incoming[b]); });

            var sortedCand = new List<LocalOutgoingPathExpectation>(candidates);
            sortedCand.Sort(delegate(LocalOutgoingPathExpectation a, LocalOutgoingPathExpectation b)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(a.FileName, b.FileName);
                if (c != 0) return c;
                c = a.Size.CompareTo(b.Size);
                if (c != 0) return c;
                return StringComparer.OrdinalIgnoreCase.Compare(a.ContentSha256 ?? "", b.ContentSha256 ?? "");
            });

            // Verify every local candidate's live on-disk SHA-256 matches the exact incoming FileContents SHA-256!
            var verifiedPaths = new string[sortedCand.Count];
            byte[] buffer = new byte[StreamChunkBytes];
            for (int i = 0; i < sortedCand.Count; i++)
            {
                LocalOutgoingPathExpectation cand = sortedCand[i];
                FileFingerprintItem inc = incoming[order[i]];
                if (!string.Equals(cand.FileName, inc.FileName, StringComparison.OrdinalIgnoreCase) || cand.Size != inc.Size)
                    return null;
                if (cand.HasWriteTime && inc.HasWriteTime &&
                    Math.Abs((cand.LastWriteTimeUtc - inc.WriteTimeUtc).Ticks) > TimeSpan.TicksPerMillisecond)
                    return null;
                if (string.IsNullOrWhiteSpace(cand.FullPath) || IsPathInsideDropCache(cand.FullPath)) return null;
                try
                {
                    if (Directory.Exists(cand.FullPath)) return null;
                    FileInfo fi = new FileInfo(cand.FullPath);
                    if (!fi.Exists || fi.Length != cand.Size) return null;
                    if (cand.HasWriteTime && fi.LastWriteTimeUtc != cand.LastWriteTimeUtc) return null;
                    if (!string.IsNullOrEmpty(cand.ContentSha256) &&
                        !string.Equals(cand.ContentSha256, inc.ContentSha256, StringComparison.OrdinalIgnoreCase)) return null;
                    var reader = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
                    readers.Add(reader);
                    if (reader.Length != inc.Size) return null;
                    using (var sha = SHA256.Create())
                    {
                        int count;
                        while ((count = reader.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            if (cancelled()) return null;
                            sha.TransformBlock(buffer, 0, count, null, 0);
                            progress();
                        }
                        sha.TransformFinalBlock(buffer, 0, 0);
                        if (!string.Equals(BytesToLowerHex(sha.Hash), inc.ContentSha256, StringComparison.OrdinalIgnoreCase))
                            return null;
                    }
                    // The HDROP payload, descriptors and per-file hashes must share one order.
                    verifiedPaths[order[i]] = fi.FullName;
                }
                catch { return null; }
            }
            return new List<string>(verifiedPaths);
        }

        public static void RecordLocalOutgoingFiles(IList<FileFingerprintItem> items, DateTime? nowUtc = null)
        {
            if (items == null || items.Count == 0) return;
            DateTime ts = nowUtc ?? DateTime.UtcNow;
            AddFingerprint(RecentOutgoingFingerprints, items, ts, OutgoingEchoTtl);
            var activeFp = new FileBatchFingerprint { RecordedUtc = ts, SortedItems = SortFingerprintItems(items) };
            lock (EchoLock) { _activeOutgoingFingerprint = activeFp; }
        }

        internal static void RecordWeChatOutgoingFiles(IList<FileFingerprintItem> items, DateTime? nowUtc = null)
        {
            if (items == null || items.Count == 0) return;
            DateTime ts = nowUtc ?? DateTime.UtcNow;
            RecordLocalOutgoingFiles(items, ts);
            AddFingerprint(WeChatSent, items, ts, ActiveOutgoingEchoTtl);
        }

        public static void ClearActiveOutgoingBatch()
        {
            lock (EchoLock)
            {
                _activeOutgoingFingerprint = null;
                _recentOutgoingLocalPaths = null;
                RecentMaterializedFingerprints.Clear();
            }
        }

        public static void RecordMaterializedRemoteFiles(IList<RemoteVirtualFileDescriptor> descriptors, IList<long> actualFileSizes, DateTime? nowUtc = null)
        {
            RecordMaterializedRemoteFiles(descriptors, actualFileSizes, null, nowUtc);
        }

        public static void RecordMaterializedRemoteFiles(
            IList<RemoteVirtualFileDescriptor> descriptors, IList<long> actualFileSizes, IList<string> actualFileSha256s, DateTime? nowUtc = null)
        {
            if (descriptors == null || descriptors.Count == 0) return;
            DateTime ts = nowUtc ?? DateTime.UtcNow;
            var items = new List<FileFingerprintItem>(descriptors.Count);
            for (int i = 0; i < descriptors.Count; i++)
            {
                bool hasSz = actualFileSizes != null && i < actualFileSizes.Count;
                string sha = (actualFileSha256s != null && i < actualFileSha256s.Count) ? actualFileSha256s[i] : null;
                items.Add(new FileFingerprintItem
                {
                    FileName = descriptors[i].RawFileName != null ? descriptors[i].RawFileName.Trim() : "",
                    HasSize = hasSz || descriptors[i].HasFileSize,
                    Size = hasSz ? actualFileSizes[i] : (descriptors[i].HasFileSize ? descriptors[i].ExpectedSize : 0L),
                    HasWriteTime = descriptors[i].HasWriteTime,
                    WriteTimeUtc = descriptors[i].WriteTimeUtc,
                    ContentSha256 = sha
                });
            }
            AddFingerprint(RecentMaterializedFingerprints, items, ts, ActiveMaterializedEchoTtl);
        }

        private static void AddFingerprint(List<FileBatchFingerprint> list, IList<FileFingerprintItem> items, DateTime ts, TimeSpan ttl)
        {
            var fp = new FileBatchFingerprint { RecordedUtc = ts, SortedItems = SortFingerprintItems(items) };
            lock (EchoLock)
            {
                PruneExpiredLocked(list, ts, ttl);
                list.Add(fp);
                while (list.Count > 8) list.RemoveAt(0);
            }
        }

        public static bool ShouldSuppressEcho(IList<RemoteVirtualFileDescriptor> descriptors) { string r; return ShouldSuppressEcho(descriptors, out r, null, false, false); }

        public static bool ShouldSuppressEcho(IList<RemoteVirtualFileDescriptor> descriptors, out string reason, DateTime? nowUtc = null)
        {
            return ShouldSuppressEcho(descriptors, out reason, nowUtc, false, false);
        }

        /// <summary>
        /// Checks whether an incoming remote virtual file batch is an echo/duplicate:
        /// - RecentOutgoingFingerprints (12s TTL) catches fast Elink bounces;
        /// - Both tray receivers check delayed returns, including the last eight WeChat
        ///   snapshots for up to three minutes. Only verified bytes defer publication.
        /// - Local WeChat stream extraction bypasses outgoing checks.
        /// </summary>
        public static bool ShouldSuppressEcho(
            IList<RemoteVirtualFileDescriptor> descriptors,
            out string reason,
            DateTime? nowUtc,
            bool bypassOutgoingEchoCheck,
            bool checkActiveOutgoingEcho)
        {
            bool needsContentVerify;
            return EvaluateEchoCandidate(BuildFingerprintItems(descriptors, null, null), out reason, out needsContentVerify,
                nowUtc, bypassOutgoingEchoCheck, checkActiveOutgoingEcho, false);
        }

        public static bool ShouldSuppressEchoWithContentHashes(
            IList<RemoteVirtualFileDescriptor> descriptors,
            IList<long> actualFileSizes,
            IList<string> actualFileSha256s,
            out string reason,
            DateTime? nowUtc = null,
            bool bypassOutgoingEchoCheck = false,
            bool checkActiveOutgoingEcho = false)
        {
            ResolvePendingOutgoingHashesIfNeeded();
            bool needsContentVerify;
            return EvaluateEchoCandidate(BuildFingerprintItems(descriptors, actualFileSizes, actualFileSha256s),
                out reason, out needsContentVerify, nowUtc, bypassOutgoingEchoCheck, checkActiveOutgoingEcho, true);
        }

        private static void ResolvePendingOutgoingHashesIfNeeded()
        {
            var pending = new HashSet<FileFingerprintItem>();
            lock (EchoLock)
            {
                foreach (var batch in RecentOutgoingFingerprints) CollectPendingHashesLocked(batch.SortedItems, pending);
                if (_activeOutgoingFingerprint != null) CollectPendingHashesLocked(_activeOutgoingFingerprint.SortedItems, pending);
            }
            foreach (var original in pending)
            {
                string sha = TryHashOriginal(original);
                if (!string.IsNullOrEmpty(sha))
                    lock (EchoLock) { BackfillHashLocked(original, sha); }
            }
        }

        private static void CollectPendingHashesLocked(List<FileFingerprintItem> items, HashSet<FileFingerprintItem> pending)
        {
            if (items == null) return;
            foreach (var item in items)
                if (string.IsNullOrEmpty(item.ContentSha256) && item.HashOrigin != null) pending.Add(item.HashOrigin);
        }

        private static List<FileFingerprintItem> BuildFingerprintItems(
            IList<RemoteVirtualFileDescriptor> descriptors, IList<long> actualFileSizes, IList<string> actualFileSha256s)
        {
            if (descriptors == null || descriptors.Count == 0) return null;
            var items = new List<FileFingerprintItem>(descriptors.Count);
            for (int i = 0; i < descriptors.Count; i++)
            {
                RemoteVirtualFileDescriptor d = descriptors[i];
                bool hasSz = actualFileSizes != null && i < actualFileSizes.Count;
                string sha = (actualFileSha256s != null && i < actualFileSha256s.Count) ? actualFileSha256s[i] : null;
                items.Add(new FileFingerprintItem
                {
                    FileName = d != null && d.RawFileName != null ? d.RawFileName.Trim() : "",
                    HasSize = hasSz || (d != null && d.HasFileSize),
                    Size = hasSz ? actualFileSizes[i] : (d != null ? d.ExpectedSize : 0L),
                    HasWriteTime = d != null && d.HasWriteTime,
                    WriteTimeUtc = d != null ? d.WriteTimeUtc : DateTime.MinValue,
                    ContentSha256 = sha
                });
            }
            return SortFingerprintItems(items);
        }

        private static bool EvaluateEchoCandidate(
            List<FileFingerprintItem> sorted,
            out string reason,
            out bool requiresContentVerification,
            DateTime? nowUtc,
            bool bypassOutgoingEchoCheck,
            bool checkActiveOutgoingEcho,
            bool incomingHasContentHashes)
        {
            reason = null;
            requiresContentVerification = false;
            if (sorted == null || sorted.Count == 0) return false;
            DateTime ts = nowUtc ?? DateTime.UtcNow;

            string deferredReason = null;
            lock (EchoLock)
            {
                if (!bypassOutgoingEchoCheck)
                {
                    if (checkActiveOutgoingEcho && WeChatSent.Count != 0)
                    {
                        PruneExpiredLocked(WeChatSent, ts, ActiveOutgoingEchoTtl);
                        foreach (var sent in WeChatSent)
                        {
                            // Returned copies acquire a new timestamp on every hop.
                            // A positive content match still permits explicit paste.
                            if (!FingerprintsMatch(sorted, sent.SortedItems, incomingHasContentHashes, true)) continue;
                            if (incomingHasContentHashes) { reason = "wechat-outgoing-echo"; return true; }
                            deferredReason = "wechat-outgoing-echo";
                        }
                    }
                    PruneExpiredLocked(RecentOutgoingFingerprints, ts, OutgoingEchoTtl);
                    for (int i = RecentOutgoingFingerprints.Count - 1; i >= 0; i--)
                    {
                        if (FingerprintsMatch(sorted, RecentOutgoingFingerprints[i].SortedItems, incomingHasContentHashes,
                            i == RecentOutgoingFingerprints.Count - 1 && _activeOutgoingFingerprint != null))
                        {
                            if (!incomingHasContentHashes && (checkActiveOutgoingEcho || BatchNeedsContentCheck(RecentOutgoingFingerprints[i].SortedItems)))
                            { if (deferredReason == null) deferredReason = "local-outgoing-echo"; continue; }
                            reason = "local-outgoing-echo"; return true;
                        }
                    }

                    if (checkActiveOutgoingEcho && _activeOutgoingFingerprint != null)
                    {
                        TimeSpan age = ts - _activeOutgoingFingerprint.RecordedUtc;
                        if (age < TimeSpan.Zero || age > ActiveOutgoingEchoTtl) _activeOutgoingFingerprint = null;
                        else if (FingerprintsMatch(sorted, _activeOutgoingFingerprint.SortedItems, incomingHasContentHashes, true))
                        {
                            if (!incomingHasContentHashes && (checkActiveOutgoingEcho || BatchNeedsContentCheck(_activeOutgoingFingerprint.SortedItems)))
                            { if (deferredReason == null) deferredReason = "local-outgoing-active-echo"; }
                            else { reason = "local-outgoing-active-echo"; return true; }
                        }
                    }
                }
                // A viewer can return A.pptx after B.docx, with another write time.
                // Only the newest version for each selection of names may ignore
                // time drift. Preserve deliberate edits/reverts of a single file.
                PruneExpiredLocked(RecentMaterializedFingerprints, ts, ActiveMaterializedEchoTtl);
                bool findLatest = checkActiveOutgoingEcho && !bypassOutgoingEchoCheck;
                for (int i = RecentMaterializedFingerprints.Count - 1; i >= 0; i--)
                {
                    var batch = RecentMaterializedFingerprints[i];
                    bool latest = findLatest && SameFileNames(sorted, batch.SortedItems);
                    if (latest) findLatest = false;
                    bool recent = ts - batch.RecordedUtc <= MaterializedDedupTtl;
                    if (!recent && !latest) continue;
                    if (!FingerprintsMatch(sorted, batch.SortedItems, incomingHasContentHashes,
                        latest || i == RecentMaterializedFingerprints.Count - 1)) continue;
                    string match = recent ? "recent-materialized-dedup" : "active-materialized-echo";
                    if (!incomingHasContentHashes && (checkActiveOutgoingEcho || BatchNeedsContentCheck(batch.SortedItems)))
                    { if (deferredReason == null) deferredReason = match; continue; }
                    reason = match;
                    return true;
                }
            }
            if (deferredReason != null)
            {
                reason = deferredReason;
                requiresContentVerification = true;
                return true;
            }
            return false;
        }

        private static bool BatchNeedsContentCheck(List<FileFingerprintItem> items)
        {
            // A pending path is a request to verify, never proof of equal content.
            for (int i = 0; i < items.Count; i++)
                if (!string.IsNullOrEmpty(items[i].ContentSha256) || !string.IsNullOrEmpty(items[i].PendingHashSourcePath)) return true;
            return false;
        }

        public static void ResetEchoTrackingForTest() { lock (EchoLock) { RecentOutgoingFingerprints.Clear(); WeChatSent.Clear(); RecentMaterializedFingerprints.Clear(); _activeOutgoingFingerprint = null; _recentOutgoingLocalPaths = null; } }

        private static bool SameFileNames(List<FileFingerprintItem> a, List<FileFingerprintItem> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; ++i)
                if (!string.Equals(a[i].FileName, b[i].FileName, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static List<FileFingerprintItem> SortFingerprintItems(IList<FileFingerprintItem> items)
        {
            var copy = new List<FileFingerprintItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
                copy.Add(new FileFingerprintItem
                {
                    FileName = items[i].FileName ?? "", HasSize = items[i].HasSize, Size = items[i].Size,
                    HasWriteTime = items[i].HasWriteTime, WriteTimeUtc = items[i].WriteTimeUtc,
                    ContentSha256 = items[i].ContentSha256, PendingHashSourcePath = items[i].PendingHashSourcePath,
                    HashOrigin = string.IsNullOrEmpty(items[i].PendingHashSourcePath) ? null : (items[i].HashOrigin ?? items[i])
                });
            copy.Sort(CompareFingerprintItems);
            return copy;
        }

        private static int CompareFingerprintItems(FileFingerprintItem a, FileFingerprintItem b)
        {
            int c = StringComparer.OrdinalIgnoreCase.Compare(a.FileName, b.FileName);
            if (c != 0) return c;
            c = a.Size.CompareTo(b.Size);
            if (c != 0) return c;
            return StringComparer.OrdinalIgnoreCase.Compare(a.ContentSha256 ?? "", b.ContentSha256 ?? "");
        }

        private static void PruneExpiredLocked(List<FileBatchFingerprint> list, DateTime nowUtc, TimeSpan ttl)
        {
            for (int i = list.Count - 1; i >= 0; i--) { TimeSpan age = nowUtc - list[i].RecordedUtc; if (age < TimeSpan.Zero || age > ttl) list.RemoveAt(i); }
        }

        private static bool FingerprintsMatch(List<FileFingerprintItem> a, List<FileFingerprintItem> b,
            bool requireContent, bool latestBatch)
        {
            if (a == null || b == null || a.Count != b.Count || a.Count == 0) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i].FileName, b[i].FileName, StringComparison.OrdinalIgnoreCase)) return false;
                if (a[i].HasSize && b[i].HasSize && a[i].Size != b[i].Size) return false;
                // A bridge may re-stamp a file on each hop. Relax the timestamp only
                // for the latest verifiable batch, never a historical version (A -> B -> A).
                bool canVerify = !string.IsNullOrEmpty(b[i].ContentSha256) || !string.IsNullOrEmpty(b[i].PendingHashSourcePath);
                if ((!latestBatch || !canVerify) && a[i].HasWriteTime && b[i].HasWriteTime &&
                    Math.Abs((a[i].WriteTimeUtc - b[i].WriteTimeUtc).Ticks) > TimeSpan.TicksPerMillisecond)
                    return false;
                if (requireContent && (string.IsNullOrEmpty(a[i].ContentSha256) || string.IsNullOrEmpty(b[i].ContentSha256)))
                    return false;
                if (!string.IsNullOrEmpty(a[i].ContentSha256) && !string.IsNullOrEmpty(b[i].ContentSha256) &&
                    !string.Equals(a[i].ContentSha256, b[i].ContentSha256, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }

        public static Task<RemoteVirtualFileDispatchResult> DispatchRemoteVirtualFileStaAsync(
            bool allowSameInstancePpt = false, Func<bool> isCancelled = null, Action onSlowTransferNotice = null,
            int maxTotalTimeoutMs = DefaultBatchTotalTimeoutMs, int chunkStallTimeoutMs = DefaultChunkStallTimeoutMs,
            string overrideDropRoot = null, bool? allowNormalFileMaterialization = null,
            bool bypassOutgoingEchoCheck = false, bool checkActiveOutgoingEcho = false,
            bool singleAttemptDescriptorProbe = false)
        {
            return DispatchRemoteVirtualFileStaAsync(allowSameInstancePpt, isCancelled, onSlowTransferNotice,
                maxTotalTimeoutMs, chunkStallTimeoutMs, overrideDropRoot, allowNormalFileMaterialization,
                bypassOutgoingEchoCheck, checkActiveOutgoingEcho, singleAttemptDescriptorProbe, null);
        }

        // A timeout ends the caller's wait, not an outstanding COM read. The slot
        // belongs to the STA until it has released every medium and uninitialized OLE.
        private static readonly SemaphoreSlim FileChannel = new SemaphoreSlim(1,1);

        // Keep the original descriptor and medium requirements across a stalled read.
        // Only the current STA touches this state. A second one starts after release.
        private sealed class DispatchAttempts
        {
            internal readonly HashSet<int> RequiredStreams = new HashSet<int>();
            internal byte[] Descriptor;
            internal Task Released;
            internal bool Retrying;
        }

        internal static async Task<RemoteVirtualFileDispatchResult> DispatchRemoteVirtualFileStaAsync(
            bool allowSameInstancePpt, Func<bool> isCancelled, Action onSlowTransferNotice,
            int maxTotalTimeoutMs, int chunkStallTimeoutMs, string overrideDropRoot, bool? allowNormalFileMaterialization,
            bool bypassOutgoingEchoCheck, bool checkActiveOutgoingEcho, bool singleAttemptDescriptorProbe,
            IList<LocalOutgoingPathExpectation> localBounceCandidates, uint? expectedSequence = null)
        {
            var attempts = new DispatchAttempts();
            var clock = Stopwatch.StartNew();
            IntPtr owner = expectedSequence.HasValue ? Win32Native.GetClipboardOwner() : IntPtr.Zero;
            int remaining = maxTotalTimeoutMs;
            while (true)
            {
                while (!await FileChannel.WaitAsync(50).ConfigureAwait(false))
                {
                    if ((isCancelled != null && isCancelled()) || (expectedSequence.HasValue &&
                        (Win32Native.GetClipboardOwner()!=owner || NativeClipboard.GetClipboardSequenceNumber()!=expectedSequence.Value)))
                        return CancelDispatch(null);
                    if (maxTotalTimeoutMs>0 && clock.ElapsedMilliseconds>=maxTotalTimeoutMs)
                        return new RemoteVirtualFileDispatchResult { Kind=RemoteVirtualFileKind.Failed, Error="batch-total-timeout-queue" };
                }
                Task<RemoteVirtualFileDispatchResult> work;
                bool transferred = false;
                try
                {
                    if (expectedSequence.HasValue && (Win32Native.GetClipboardOwner()!=owner ||
                        NativeClipboard.GetClipboardSequenceNumber()!=expectedSequence.Value)) return CancelDispatch(null);
                    if (maxTotalTimeoutMs>0) remaining=Math.Max(1,maxTotalTimeoutMs-(int)clock.ElapsedMilliseconds);
                    work = StartDispatchSta(attempts, allowSameInstancePpt, isCancelled, onSlowTransferNotice,
                        remaining, chunkStallTimeoutMs, overrideDropRoot, allowNormalFileMaterialization, bypassOutgoingEchoCheck,
                        checkActiveOutgoingEcho, singleAttemptDescriptorProbe, localBounceCandidates, expectedSequence);
                    transferred = true;
                }
                finally { if (!transferred) FileChannel.Release(); }
                var result = await work.ConfigureAwait(false);
                if (result.Kind != RemoteVirtualFileKind.Failed || attempts.Retrying || !expectedSequence.HasValue ||
                    owner == IntPtr.Zero || allowNormalFileMaterialization != true || !checkActiveOutgoingEcho ||
                    maxTotalTimeoutMs <= 0 || result.Error == null ||
                    !result.Error.StartsWith("chunk-stall-timeout-", StringComparison.Ordinal)) return result;

                // Elink has a single file channel. Never compete with its outstanding
                // GetData/Read, or let an old attempt publish after a new copy.
                int grace = Math.Min(12000, maxTotalTimeoutMs - (int)clock.ElapsedMilliseconds);
                if (grace <= 0 || await Task.WhenAny(attempts.Released, Task.Delay(grace)).ConfigureAwait(false) != attempts.Released)
                    return result;
                if ((isCancelled != null && isCancelled()) || Win32Native.GetClipboardOwner() != owner ||
                    NativeClipboard.GetClipboardSequenceNumber() != expectedSequence.Value) return CancelDispatch(null);
                remaining = maxTotalTimeoutMs - (int)clock.ElapsedMilliseconds;
                if (remaining <= 0) return result;
                attempts.Retrying = true;
            }
        }

        private static Task<RemoteVirtualFileDispatchResult> StartDispatchSta(
            DispatchAttempts attempts, bool allowSameInstancePpt, Func<bool> isCancelled, Action onSlowTransferNotice,
            int maxTotalTimeoutMs, int chunkStallTimeoutMs, string overrideDropRoot, bool? allowNormalFileMaterialization,
            bool bypassOutgoingEchoCheck, bool checkActiveOutgoingEcho, bool singleAttemptDescriptorProbe,
            IList<LocalOutgoingPathExpectation> localBounceCandidates, uint? expectedSequence)
        {
            var tcs = new TaskCompletionSource<RemoteVirtualFileDispatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            attempts.Released = tcs.Task;
            long lastProgressUtcTicks = DateTime.UtcNow.Ticks;
            int localCancelFlag = 0, fileTransferStartedFlag = 0;

            Func<bool> combinedCancel = delegate { if (Volatile.Read(ref localCancelFlag) != 0) return true; try { return isCancelled != null && isCancelled(); } catch { return true; } };
            Action touch = delegate { Volatile.Write(ref lastProgressUtcTicks, DateTime.UtcNow.Ticks); };

            Thread sta = new Thread((ThreadStart)delegate
            {
                int oleHr = Win32Native.OleInitialize(IntPtr.Zero);
                RemoteVirtualFileDispatchResult result;
                try { result = DispatchOnCurrentSta(allowSameInstancePpt, combinedCancel, touch, delegate { Volatile.Write(ref fileTransferStartedFlag, 1); }, maxTotalTimeoutMs, overrideDropRoot, allowNormalFileMaterialization, bypassOutgoingEchoCheck, checkActiveOutgoingEcho, singleAttemptDescriptorProbe, localBounceCandidates, expectedSequence, attempts); }
                catch (Exception ex) { result = new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.Failed, Error = "sta-exception:" + ex.Message }; }
                finally { if (oleHr >= 0) try { Win32Native.OleUninitialize(); } catch { } }
                FileChannel.Release();
                tcs.TrySetResult(result);
            }) { IsBackground = true };
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();

            return MonitorDispatchWithAdaptiveTimeoutAsync(tcs.Task,
                delegate { return Volatile.Read(ref lastProgressUtcTicks); },
                delegate { return Volatile.Read(ref fileTransferStartedFlag) != 0; },
                delegate { Volatile.Write(ref localCancelFlag, 1); },
                isCancelled, onSlowTransferNotice, maxTotalTimeoutMs, chunkStallTimeoutMs);
        }

        // The STA can finish streaming just before cancellation and return only after COM release.
        // Once the monitor has given up, it alone owns any successfully completed temporary batch.
        private static void DiscardLateBatch(Task<RemoteVirtualFileDispatchResult> workerTask)
        {
            workerTask.ContinueWith(delegate(Task<RemoteVirtualFileDispatchResult> finished)
            {
                RemoteVirtualFileDispatchResult late = finished.Result;
                if (late != null && late.Kind == RemoteVirtualFileKind.MaterializedFiles && late.FileResult != null)
                    late.FileResult.Discard();
            }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private static async Task<RemoteVirtualFileDispatchResult> MonitorDispatchWithAdaptiveTimeoutAsync(
            Task<RemoteVirtualFileDispatchResult> workerTask, Func<long> getLastTicks, Func<bool> isStarted, Action cancelLocal,
            Func<bool> isCancelled, Action onSlow, int maxTotalMs, int chunkStallMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            bool slowNotified = false;
            while (true)
            {
                bool completed = await Task.WhenAny(workerTask, Task.Delay(100)).ConfigureAwait(false) == workerTask;
                bool extCancel = false;
                if (isCancelled != null) { try { extCancel = isCancelled(); } catch { extCancel = true; } }
                if (extCancel)
                {
                    if (!completed) cancelLocal();
                    // Retain the cooperative cleanup grace period, but never publish a late success.
                    if (!completed) await Task.WhenAny(workerTask, Task.Delay(500)).ConfigureAwait(false);
                    DiscardLateBatch(workerTask);
                    return new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.Cancelled, FileResult = new RemoteFileMaterializeResult { Cancelled = true } };
                }
                if (completed) return await workerTask.ConfigureAwait(false);
                long elapsed = sw.ElapsedMilliseconds;
                if (!slowNotified && onSlow != null && isStarted() && elapsed >= SlowNoticeThresholdMs) { slowNotified = true; try { onSlow(); } catch { } }
                if (maxTotalMs > 0 && elapsed >= maxTotalMs) { cancelLocal(); DiscardLateBatch(workerTask); return new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.Failed, Error = "batch-total-timeout-" + maxTotalMs + "ms" }; }
                long idleMs = (DateTime.UtcNow.Ticks - getLastTicks()) / TimeSpan.TicksPerMillisecond;
                if (chunkStallMs > 0 && idleMs >= chunkStallMs) { cancelLocal(); DiscardLateBatch(workerTask); return new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.Failed, Error = "chunk-stall-timeout-" + idleMs + "ms" }; }
            }
        }

        private static RemoteVirtualFileDispatchResult CancelDispatch(RemoteFileMaterializeResult result)
        {
            if (result != null) result.Discard();
            return new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.Cancelled,
                FileResult = new RemoteFileMaterializeResult { Cancelled = true } };
        }

        private static bool IsSameVirtualFileSource(IntPtr original, IntPtr owner, uint sequence,
            byte[] descriptor, int count)
        {
            // A window can copy A and B before the UI receives WM_CLIPBOARDUPDATE.
            // Pin COM identity on this same STA, and bracket the check with the sequence.
            if (owner == IntPtr.Zero || Win32Native.GetClipboardOwner() != owner ||
                NativeClipboard.GetClipboardSequenceNumber() != sequence || !PptClipboardBridge.HasIncomingRemoteVirtualFile())
                return false;
            IntPtr current = IntPtr.Zero, initialId = IntPtr.Zero, currentId = IntPtr.Zero;
            try
            {
                if (Win32Native.OleGetClipboard(out current) < 0 || current == IntPtr.Zero) return false;
                Guid iid = new Guid("00000000-0000-0000-C000-000000000046");
                if (Marshal.QueryInterface(original, ref iid, out initialId) != 0 || initialId == IntPtr.Zero ||
                    Marshal.QueryInterface(current, ref iid, out currentId) != 0 || initialId != currentId) return false;

                // One COM object can publish multiple clipboard versions. Ignore only allocator slack.
                var getData = (Win32Native.DataObjectGetDataDelegate)Marshal.GetDelegateForFunctionPointer(
                    Marshal.ReadIntPtr(Marshal.ReadIntPtr(current), 3 * IntPtr.Size), typeof(Win32Native.DataObjectGetDataDelegate));
                var format = new Win32Native.RawFormatEtc { cfFormat = unchecked((ushort)PptClipboardBridge.CF_FILEDESCRIPTORW),
                    dwAspect = Win32Native.DVASPECT_CONTENT, lindex = -1, tymed = Win32Native.TYMED_HGLOBAL };
                Win32Native.RawStgMedium medium;
                if (getData(current, ref format, out medium) < 0) return false;
                try
                {
                    int used = FileGroupHeaderSize + count * FileDescriptorSize;
                    if (medium.tymed != Win32Native.TYMED_HGLOBAL || medium.unionmember == IntPtr.Zero ||
                        Win32Native.GlobalSize(medium.unionmember).ToUInt64() < (ulong)used) return false;
                    IntPtr data = Win32Native.GlobalLock(medium.unionmember);
                    if (data == IntPtr.Zero) return false;
                    try
                    {
                        for (int i = 0; i < used; i++)
                        {
                            if (Marshal.ReadByte(data, i) == descriptor[i]) continue;
                            // Only unused size fields may vary. Flags themselves were compared first.
                            int field = (i - FileGroupHeaderSize) % FileDescriptorSize;
                            if (field < OffSizeHigh || field >= OffSizeLow + sizeof(uint) ||
                                (Win32Native.ReadUInt32LE(descriptor, i - field + OffFlags) & FD_FILESIZE) != 0)
                                return false;
                        }
                    }
                    finally { Win32Native.GlobalUnlock(medium.unionmember); }
                }
                finally { Win32Native.ReleaseStgMedium(ref medium); }
                return Win32Native.GetClipboardOwner() == owner && NativeClipboard.GetClipboardSequenceNumber() == sequence;
            }
            catch { return false; }
            finally
            {
                if (currentId != IntPtr.Zero) Marshal.Release(currentId);
                if (initialId != IntPtr.Zero) Marshal.Release(initialId);
                if (current != IntPtr.Zero) Marshal.Release(current);
            }
        }

        // A previously opened stream may still be A after its provider republishes B. Read fresh
        // contents only on a sequence change, on the original STA and within the original deadline.
        private static bool VerifyDelayedRender(IntPtr source, Win32Native.DataObjectGetDataDelegate getData,
            IntPtr owner, byte[] descriptor, RemoteFileMaterializeResult batch, uint before, ref uint sequence,
            Func<bool> cancelled, Action progress, Stopwatch clock, int timeoutMs)
        {
            if (!IsSameVirtualFileSource(source, owner, sequence, descriptor, batch.Descriptors.Count)) return false;
            for (int pass = 0; pass < 2; pass++)
            {
                if (cancelled() || NativeClipboard.GetClipboardSequenceNumber() != sequence) return false;
                uint firstProgress = sequence;
                bool started = false, retry;
                Action touch = delegate
                {
                    if (!started) { firstProgress = NativeClipboard.GetClipboardSequenceNumber(); started = true; }
                    progress();
                };
                var proof = ReadFileBatch(source, getData, batch.Descriptors, cancelled, touch, clock, timeoutMs, null, true, out retry);
                if (!proof.Handled || cancelled()) return false;
                batch.UsedDeclaredLength |= proof.UsedDeclaredLength;
                for (int i = 0; i < batch.Descriptors.Count; i++)
                    if (proof.ActualFileSizes[i] != batch.ActualFileSizes[i] ||
                        proof.ActualFileSha256s[i] != batch.ActualFileSha256s[i]) return false;

                uint after = NativeClipboard.GetClipboardSequenceNumber();
                if (!IsSameVirtualFileSource(source, owner, after, descriptor, batch.Descriptors.Count)) return false;
                if (after == sequence) return true;
                // Allow one more pass after a single render on the first chunk.
                // Only a complete pass at a stable sequence may authorize publication.
                if (!started || firstProgress != after || unchecked(sequence - before) != 1 ||
                    unchecked(after - sequence) != 1) return false;
                before = sequence;
                sequence = after;
            }
            // The last stream opened before the last change. Even a reproducible first-
            // chunk bump cannot establish what a mutable provider is offering now.
            return false;
        }

        private static RemoteVirtualFileDispatchResult DispatchOnCurrentSta(
            bool allowSameInstancePpt, Func<bool> isCancelled, Action onProgress, Action onFileTransferStarted,
            int maxTotalTimeoutMs, string overrideDropRoot, bool? allowNormalFileMaterialization,
            bool bypassOutgoingEchoCheck, bool checkActiveOutgoingEcho, bool singleAttemptDescriptorProbe,
            IList<LocalOutgoingPathExpectation> localBounceCandidates, uint? expectedSequence, DispatchAttempts attempts)
        {
            Stopwatch sw = Stopwatch.StartNew();
            var lastFail = new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.Failed, Error = "dispatch-not-completed" };
            int[] retryDelays = { 0, 15, 45, 100 };
            // A failed stream read must never turn into a successful prefix on retry.
            var requiredStreams = attempts.RequiredStreams;
            bool isPassiveFileMgrProbe = singleAttemptDescriptorProbe && !(allowNormalFileMaterialization ?? IsCloudPcGuestEnvironment());
            uint seqBefore = expectedSequence ?? NativeClipboard.GetClipboardSequenceNumber();
            IntPtr ownerBefore = Win32Native.GetClipboardOwner();

            for (int attempt = 0; attempt < retryDelays.Length; attempt++)
            {
                if (retryDelays[attempt] > 0) Thread.Sleep(retryDelays[attempt]);
                if (expectedSequence.HasValue && NativeClipboard.GetClipboardSequenceNumber() != seqBefore)
                    return CancelDispatch(null);
                if (isCancelled != null && isCancelled()) return new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.Cancelled, FileResult = new RemoteFileMaterializeResult { Cancelled = true } };
                if (onProgress != null) onProgress();

                IntPtr pDataObj;
                int hr = Win32Native.OleGetClipboard(out pDataObj);
                if (hr < 0 || pDataObj == IntPtr.Zero)
                {
                    if (isPassiveFileMgrProbe) return MakeSkip("local-host-filemgr-busy", null);
                    lastFail.Error = string.Format("OleGetClipboard(0x{0:X8})", hr);
                    continue;
                }

                try
                {
                    if (expectedSequence.HasValue && NativeClipboard.GetClipboardSequenceNumber() != seqBefore)
                        return CancelDispatch(null);
                    IntPtr vtable = Marshal.ReadIntPtr(pDataObj);
                    var getData = (Win32Native.DataObjectGetDataDelegate)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size), typeof(Win32Native.DataObjectGetDataDelegate));

                    var descFmt = new Win32Native.RawFormatEtc { cfFormat = unchecked((ushort)PptClipboardBridge.CF_FILEDESCRIPTORW), dwAspect = Win32Native.DVASPECT_CONTENT, lindex = -1, tymed = Win32Native.TYMED_HGLOBAL };
                    Win32Native.RawStgMedium descMed;
                    hr = getData(pDataObj, ref descFmt, out descMed);
                    if (hr < 0 || descMed.unionmember == IntPtr.Zero)
                    {
                        if (isPassiveFileMgrProbe) return MakeSkip("local-host-filemgr-busy", null);
                        lastFail.Error = string.Format("GetData_Descriptor(0x{0:X8})", hr);
                        continue;
                    }

                    byte[] descBytes = null;
                    try
                    {
                        ulong descLen = Win32Native.GlobalSize(descMed.unionmember).ToUInt64();
                        if (descLen < (ulong)(FileGroupHeaderSize + FileDescriptorSize) || descLen > (ulong)(FileGroupHeaderSize + MaxFilesPerBatch * FileDescriptorSize + 65536))
                            return MakeSkip("descriptor-size-out-of-range:" + descLen, null);
                        IntPtr pDesc = Win32Native.GlobalLock(descMed.unionmember);
                        if (pDesc == IntPtr.Zero) { lastFail.Error = "GlobalLock_Descriptor_Null"; continue; }
                        try { descBytes = new byte[(int)descLen]; Marshal.Copy(pDesc, descBytes, 0, (int)descLen); }
                        finally { Win32Native.GlobalUnlock(descMed.unionmember); }
                    }
                    finally { Win32Native.ReleaseStgMedium(ref descMed); }

                    if (onProgress != null) onProgress();
                    string parseErr;
                    List<RemoteVirtualFileDescriptor> descriptors = ParseFileGroupDescriptorW(descBytes, out parseErr);
                    if (descriptors == null || descriptors.Count == 0) return MakeSkip(parseErr ?? "descriptor-parse-failed", null);
                    if (attempts.Descriptor != null && (attempts.Retrying || expectedSequence.HasValue))
                    {
                        int used = FileGroupHeaderSize + descriptors.Count * FileDescriptorSize;
                        if (attempts.Descriptor.Length < used) return CancelDispatch(null);
                        for (int i = 0; i < used; i++)
                            if (attempts.Descriptor[i] != descBytes[i]) return CancelDispatch(null);
                    }
                    attempts.Descriptor = descBytes;
                    if (isCancelled()) return CancelDispatch(null);

                    // FAST LANE 1: PPT .tclip packet (bidirectional)
                    if (descriptors.Count == 1)
                    {
                        string leafName = "";
                        try { leafName = Path.GetFileName((descriptors[0].RawFileName ?? "").Trim()); } catch { }
                        if (PptClipboardBridge.IsBridgeFilePattern(leafName))
                        {
                            if (!PptClipboardBridge.IsEligibleRemoteBridgeFileName(leafName, allowSameInstancePpt))
                                return new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.IgnoredOwnPptEcho, PptPacket = new PptDecodedPacket { IsBridgeFile = false, RemoteFileName = leafName } };
                            bool shouldRetryPpt;
                            PptDecodedPacket pkt = PptClipboardBridge.ReadAndDecodeFromDataObject(pDataObj, leafName, descriptors[0].HasFileSize ? descriptors[0].ExpectedSize : 0L, allowSameInstancePpt, onProgress, out shouldRetryPpt);
                            if (shouldRetryPpt && attempt + 1 < retryDelays.Length) { lastFail.Error = pkt != null ? pkt.Error : "ppt-retry"; continue; }
                            return new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.PptPacket, PptPacket = pkt, Error = pkt != null ? pkt.Error : null };
                        }
                    }

                    // Packed slide selections above still use the original format.
                    // A paired file transfer never consumes a second native stream.
                    if (IndependentFiles && checkActiveOutgoingEcho &&
                        NativeClipboard.IsRemoteDesktopClipboardOwner(NativeClipboard.GetClipboardOwnerProcessName()))
                        return CancelDispatch(null);
                    // The VDI clipboard only supplies the selection. A matched peer
                    // never needs FileContents, even for Explorer or a locked file.
                    if (attempt==0 && expectedSequence.HasValue && checkActiveOutgoingEcho && ownerBefore!=IntPtr.Zero)
                    {
                        var direct = MappedFileTransfer.TryReceive(descriptors, delegate {
                            return isCancelled() || NativeClipboard.GetClipboardSequenceNumber()!=seqBefore ||
                                Win32Native.GetClipboardOwner()!=ownerBefore;
                        }, onProgress, overrideDropRoot);
                        if (direct!=null) return direct;
                        if (isCancelled() || NativeClipboard.GetClipboardSequenceNumber()!=seqBefore ||
                            Win32Native.GetClipboardOwner()!=ownerBefore) return CancelDispatch(null);
                    }

                    // FAST LANE 2: Ordinary files -> Cloud PC Guest eagerly; Local Host only when foreground-gated
                    // (allowNormalFileMaterialization == true), otherwise returns Skipped BEFORE touching FileContents!
                    if (!(allowNormalFileMaterialization ?? IsCloudPcGuestEnvironment()))
                        return MakeSkip("local-host-passthrough", descriptors);

                    string rejectReason; long declaredTotal;
                    if (!ValidateDescriptorsForMaterialization(descriptors, out rejectReason, out declaredTotal)) return MakeSkip(rejectReason, descriptors);

                    string echoReason; bool requiresContentVerify;
                    bool metaEcho = EvaluateEchoCandidate(BuildFingerprintItems(descriptors, null, null), out echoReason, out requiresContentVerify,
                        null, bypassOutgoingEchoCheck, checkActiveOutgoingEcho, false);
                    if (metaEcho && !requiresContentVerify)
                    {
                        // A missing size may match any earlier file by name alone.
                        if (!descriptors.Exists(d => !d.HasFileSize)) return MakeSkip(echoReason, descriptors);
                        requiresContentVerify = true;
                    }

                    // Keep verification quiet, even on a slow link. A changed file still
                    // gets the normal ready notice after publication.
                    if (!requiresContentVerify && onFileTransferStarted != null) onFileTransferStarted();
                    bool shouldRetryFile;
                    RemoteFileMaterializeResult matRes = ReadFileBatch(pDataObj, getData, descriptors, isCancelled, onProgress,
                        sw, maxTotalTimeoutMs, overrideDropRoot, false, out shouldRetryFile, requiredStreams);
                    if (matRes.Cancelled) return new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.Cancelled, FileResult = matRes };
                    if (matRes.Skipped) return new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.Skipped, FileResult = matRes };
                    if (matRes.Handled)
                    {
                        uint seqAfter = NativeClipboard.GetClipboardSequenceNumber();
                        bool delayedFollowed = seqAfter != seqBefore;
                        if (delayedFollowed && !VerifyDelayedRender(pDataObj, getData, ownerBefore, descBytes,
                            matRes, seqBefore, ref seqAfter, isCancelled, onProgress, sw, maxTotalTimeoutMs))
                        {
                            var stale = CancelDispatch(matRes);
                            stale.ObservedSequenceAfterRead = seqAfter;
                            stale.Error = "unconfirmed-source";
                            return stale;
                        }
                        if (isCancelled() || NativeClipboard.GetClipboardSequenceNumber() != seqAfter) return CancelDispatch(matRes);

                        // Check already published batches before local path recovery can return
                        // early. Host recovery bypasses outgoing matches, not published copies.
                        if (requiresContentVerify)
                        {
                            string confirmedEchoReason;
                            if (ShouldSuppressEchoWithContentHashes(descriptors, matRes.ActualFileSizes, matRes.ActualFileSha256s,
                                out confirmedEchoReason, null, bypassOutgoingEchoCheck, checkActiveOutgoingEcho))
                            {
                                if (!expectedSequence.HasValue)
                                {
                                    matRes.Discard();
                                    return MakeSkip(confirmedEchoReason, descriptors);
                                }
                                // The tray can retain one verified, sequence-bound batch. Never
                                // return a previous file or re-open an original path for this paste.
                                matRes.AwaitPaste = true;
                                return new RemoteVirtualFileDispatchResult {
                                    Kind = RemoteVirtualFileKind.MaterializedFiles, FileResult = matRes,
                                    ObservedSequenceAfterRead = seqAfter, DelayedRenderSeqFollowed = delayedFollowed
                                };
                            }
                        }

                        // Local path recovery keeps its own stricter timestamp and SHA-256 checks.
                        if (localBounceCandidates != null && localBounceCandidates.Count > 0)
                        {
                            List<string> verifiedBouncePaths = TryMatchVerifiedLocalBounceByContent(
                                localBounceCandidates, descriptors, matRes.ActualFileSizes, matRes.ActualFileSha256s, matRes.BounceReaders, isCancelled, onProgress);
                            if (isCancelled() || NativeClipboard.GetClipboardSequenceNumber() != seqAfter)
                                return CancelDispatch(matRes);
                            if (verifiedBouncePaths != null && verifiedBouncePaths.Count == descriptors.Count)
                            {
                                matRes.SnapshotPaths = matRes.LocalFilePaths;
                                matRes.LocalFilePaths = verifiedBouncePaths;
                                matRes.RecoveredFromLocalBounce = true;
                                // Standalone readers return the verified paths directly.
                                // The tray keeps the received batch beyond its first publication.
                                if (!expectedSequence.HasValue) matRes.FinishBounceAttempt(true);
                                return new RemoteVirtualFileDispatchResult
                                {
                                    Kind = RemoteVirtualFileKind.MaterializedFiles, FileResult = matRes,
                                    ObservedSequenceAfterRead = seqAfter, DelayedRenderSeqFollowed = delayedFollowed
                                };
                            }
                            matRes.FinishBounceAttempt(false);
                        }

                        return new RemoteVirtualFileDispatchResult
                        {
                            Kind = RemoteVirtualFileKind.MaterializedFiles, FileResult = matRes,
                            ObservedSequenceAfterRead = seqAfter, DelayedRenderSeqFollowed = delayedFollowed
                        };
                    }
                    lastFail.FileResult = matRes;
                    if (matRes.Error=="office-package-invalid" && checkActiveOutgoingEcho && attempt==0)
                    {
                        lastFail.Error = matRes.Error;
                        continue;
                    }
                    if (shouldRetryFile && attempt + 1 < retryDelays.Length) { lastFail.Error = matRes.Error; continue; }
                    return new RemoteVirtualFileDispatchResult { Kind = RemoteVirtualFileKind.Failed, FileResult = matRes, Error = matRes.Error };
                }
                finally { Marshal.Release(pDataObj); }
            }

            // A later busy OLE call can mask an earlier short read. Without a complete
            // incoming digest there is no proof that local A was the source of this batch.
            if (lastFail.FileResult != null && !string.IsNullOrEmpty(lastFail.FileResult.Error))
                lastFail.Error = lastFail.FileResult.Error + " / " + lastFail.Error;
            return lastFail;
        }

        private static RemoteVirtualFileDispatchResult MakeSkip(string reason, List<RemoteVirtualFileDescriptor> descs)
        {
            return new RemoteVirtualFileDispatchResult
            {
                Kind = RemoteVirtualFileKind.Skipped,
                FileResult = new RemoteFileMaterializeResult { Skipped = true, SkipReason = reason, Descriptors = descs ?? new List<RemoteVirtualFileDescriptor>() }
            };
        }

        private static RemoteFileMaterializeResult StreamMaterializeBatch(
            IntPtr pDataObj, Win32Native.DataObjectGetDataDelegate getData, List<RemoteVirtualFileDescriptor> descriptors,
            Func<bool> isCancelled, Action onProgress, Stopwatch sw, int maxTotalTimeoutMs, string overrideDropRoot, out bool shouldRetry)
        {
            return ReadFileBatch(pDataObj, getData, descriptors, isCancelled, onProgress, sw, maxTotalTimeoutMs,
                overrideDropRoot, false, out shouldRetry);
        }

        private static RemoteFileMaterializeResult ReadFileBatch(
            IntPtr pDataObj, Win32Native.DataObjectGetDataDelegate getData, List<RemoteVirtualFileDescriptor> descriptors,
            Func<bool> isCancelled, Action onProgress, Stopwatch sw, int maxTotalTimeoutMs, string overrideDropRoot,
            bool hashOnly, out bool shouldRetry, HashSet<int> requiredStreams = null)
        {
            shouldRetry = false;
            var res = new RemoteFileMaterializeResult { Descriptors = descriptors, BatchDir = hashOnly ? null : CreateBatchDir(overrideDropRoot) };
            IntPtr unmanagedChunk = IntPtr.Zero;
            byte[] managedChunk = new byte[StreamChunkBytes];
            var usedLowerNames = new HashSet<string>(StringComparer.Ordinal);
            bool succeeded = false;

            try
            {
                unmanagedChunk = Marshal.AllocHGlobal(StreamChunkBytes);
                long batchWrittenTotal = 0;
                for (int i = 0; i < descriptors.Count; i++)
                {
                    if (isCancelled != null && isCancelled()) { res.Cancelled = true; return res; }
                    if (maxTotalTimeoutMs > 0 && sw.ElapsedMilliseconds >= maxTotalTimeoutMs) { res.Error = "batch-total-timeout"; return res; }

                    RemoteVirtualFileDescriptor desc = descriptors[i];
                    string safeName = SanitizeFileName(desc.RawFileName);
                    if (string.IsNullOrEmpty(safeName)) { res.Skipped = true; res.SkipReason = "invalid-filename"; return res; }
                    string destPath = hashOnly ? null : AllocateUniquePathInBatch(res.BatchDir, safeName, usedLowerNames);

                    Win32Native.RawStgMedium contentMed, original = default(Win32Native.RawStgMedium);
                    bool needStream = requiredStreams != null && requiredStreams.Contains(i);
                    int matchedIndex;
                    int hr = GetFileContentsMedium(pDataObj, getData, i, descriptors.Count == 1, out contentMed, false, requiredStreams, out matchedIndex);
                    if (hr < 0)
                    {
                        res.Error = string.Format("GetData_FileContents[{0}](0x{1:X8})", i, hr);
                        shouldRetry = IsTemporaryDataError(hr);
                        return res;
                    }

                    long fileBytesWritten = 0;
                    string fileSha256 = null;
                    try
                    {
                        // A provider can put the allocation size in FD_FILESIZE. Always ask for
                        // independent EOF, even when the two numbers happen to match.
                        if (contentMed.tymed == Win32Native.TYMED_HGLOBAL)
                        {
                            if (isCancelled != null && isCancelled()) { res.Cancelled = true; return res; }
                            if (maxTotalTimeoutMs > 0 && sw.ElapsedMilliseconds >= maxTotalTimeoutMs)
                            { res.Error = "batch-total-timeout"; return res; }
                            Win32Native.RawStgMedium stream;
                            int streamIndex;
                            hr = GetFileContentsMedium(pDataObj, getData, i, descriptors.Count == 1, out stream, true, requiredStreams, out streamIndex, matchedIndex);
                            if (hr == 0)
                            {
                                original = contentMed;
                                contentMed = stream;
                            }
                            else if (!MediumUnavailable(hr))
                            {
                                res.Error = string.Format("GetData_IStream[{0}](0x{1:X8})", i, hr);
                                shouldRetry = IsTemporaryDataError(hr);
                                return res;
                            }
                        }

                        bool isStream = contentMed.tymed == Win32Native.TYMED_ISTREAM;
                        if (needStream && !isStream) { res.Error = "istream-unavailable-after-error"; return res; }
                        bool hitCancel = false, hitLimit = false, declared = false;
                        string err = isStream
                            ? StreamComIStreamToFile(contentMed.unionmember, destPath, desc, batchWrittenTotal, unmanagedChunk, managedChunk, isCancelled, onProgress, sw, maxTotalTimeoutMs, out fileBytesWritten, out fileSha256, out hitCancel, out hitLimit)
                            : StreamHGlobalToFile(contentMed.unionmember, destPath, desc, batchWrittenTotal, managedChunk, isCancelled, onProgress, sw, maxTotalTimeoutMs, out fileBytesWritten, out fileSha256, out hitCancel, out hitLimit, out declared);
                        if (isStream && requiredStreams != null) requiredStreams.Add(i);
                        if (original.tymed != 0 && err == null && !hitCancel && !hitLimit)
                        {
                            // A second medium (including a provider returning HGLOBAL again)
                            // must not contradict the bytes, capacity or archive boundary already seen.
                            long firstSize;
                            string firstHash;
                            bool firstDeclared;
                            var knownLength = desc.HasFileSize ? desc :
                                new RemoteVirtualFileDescriptor { HasFileSize = true, ExpectedSize = fileBytesWritten };
                            err = StreamHGlobalToFile(original.unionmember, null, knownLength, batchWrittenTotal, managedChunk,
                                isCancelled, onProgress, sw, maxTotalTimeoutMs, out firstSize, out firstHash, out hitCancel, out hitLimit, out firstDeclared, isStream);
                            if (err == null && (firstSize != fileBytesWritten || firstHash != fileSha256)) err = "file-medium-mismatch";
                            if (!isStream) declared |= firstDeclared;
                        }
                        res.UsedDeclaredLength |= declared;
                        if (hitCancel) { res.Cancelled = true; return res; }
                        if (hitLimit) { res.Skipped = true; res.SkipReason = "exceeds-100mb-limit"; return res; }
                        if (!string.IsNullOrEmpty(err))
                        {
                            res.Error = err;
                            shouldRetry = err.StartsWith("istream-truncated", StringComparison.Ordinal) ||
                                          err.StartsWith("istream-read-failed", StringComparison.Ordinal) ||
                                          err == "hglobal-lock-failed";
                            return res;
                        }
                    }
                    finally
                    {
                        Win32Native.ReleaseStgMedium(ref contentMed);
                        if (original.tymed != 0) Win32Native.ReleaseStgMedium(ref original);
                    }

                    if (EmptyDocument(safeName, fileBytesWritten))
                    {
                        res.Error = "empty-document";
                        shouldRetry = true;
                        return res;
                    }
                    // Native streams do not carry a sender hash. Check the internal
                    // package CRC even when a faulty viewer returns the expected size.
                    if (!hashOnly && !ValidPresentation(destPath, isCancelled))
                    {
                        res.Error = "office-package-invalid";
                        return res;
                    }
                    batchWrittenTotal += fileBytesWritten;
                    if (!hashOnly) res.LocalFilePaths.Add(destPath);
                    res.ActualFileSizes.Add(fileBytesWritten); res.ActualFileSha256s.Add(fileSha256);
                }

                if (isCancelled != null && isCancelled()) { res.Cancelled = true; return res; }
                res.TotalBytes = batchWrittenTotal; res.ElapsedMs = sw.ElapsedMilliseconds;
                succeeded = res.Handled = res.ActualFileSizes.Count > 0;
                return res;
            }
            catch (Exception ex) { res.Error = "materialize-exception:" + ex.Message; return res; }
            finally
            {
                if (unmanagedChunk != IntPtr.Zero) Marshal.FreeHGlobal(unmanagedChunk);
                if (!succeeded) { res.LocalFilePaths.Clear(); res.ActualFileSizes.Clear(); res.ActualFileSha256s.Clear(); SafeDeleteDirectory(res.BatchDir); }
            }
        }

        private static bool MediumUnavailable(int hr)
        {
            return hr == unchecked((int)0x80040069) || hr == unchecked((int)0x80040064) || // DV_E_TYMED, DV_E_FORMATETC
                hr == unchecked((int)0x80004001); // E_NOTIMPL
        }

        private static bool IsTemporaryDataError(int hr)
        {
            return hr == unchecked((int)0x800700AA) || // HRESULT_FROM_WIN32(ERROR_BUSY)
                hr == unchecked((int)0x8000000A) || hr == unchecked((int)0x800401D0) || // E_PENDING, CLIPBRD_E_CANT_OPEN
                hr == unchecked((int)0x80010001) || hr == unchecked((int)0x8001010A) || // RPC_E_CALL_REJECTED, RPC_E_SERVERCALL_RETRYLATER
                hr == unchecked((int)0x80030020) || hr == unchecked((int)0x80030021); // STG_E_SHAREVIOLATION, STG_E_LOCKVIOLATION
        }

        private static int GetFileContentsMedium(IntPtr pDataObj, Win32Native.DataObjectGetDataDelegate getData,
            int lindex, bool allowNegOneFallback, out Win32Native.RawStgMedium medium, bool streamOnly, HashSet<int> requiredStreams,
            out int matchedIndex, int? priorHGlobalIndex = null)
        {
            matchedIndex = int.MinValue;
            uint[] modes = streamOnly ? new uint[] { Win32Native.TYMED_ISTREAM }
                : new uint[] { Win32Native.TYMED_ISTREAM | Win32Native.TYMED_HGLOBAL, Win32Native.TYMED_ISTREAM, Win32Native.TYMED_HGLOBAL };
            const int badIndex = unchecked((int)0x80040068);
            const int clipBadData = unchecked((int)0x800401D3);
            int unavailable = badIndex;
            int[] indices = allowNegOneFallback ? new int[] { lindex, -1 } : new int[] { lindex };
            foreach (int index in indices)
            {
                foreach (uint mode in modes)
                {
                    var fmt = new Win32Native.RawFormatEtc { cfFormat = unchecked((ushort)PptClipboardBridge.CF_FILECONTENTS), dwAspect = Win32Native.DVASPECT_CONTENT, lindex = index, tymed = mode };
                    int hr = getData(pDataObj, ref fmt, out medium);
                    if (hr == badIndex) break;
                    // On real Windows ole32.dll (CClipDataObject), probing fallback lindex=-1 for TYMED_ISTREAM
                    // after HGLOBAL already matched at lindex>=0 falls through to GetClipboardData(CF_FILECONTENTS),
                    // translating the provider's DV_E_LINDEX into CLIPBRD_E_BAD_DATA (0x800401D3).
                    // Never swallow 0x800401D3 on the matched index itself or on initial GetData.
                    if (streamOnly && hr == clipBadData && index == -1 && priorHGlobalIndex.HasValue && priorHGlobalIndex.Value != -1)
                        break;
                    if (MediumUnavailable(hr)) { unavailable = hr; continue; }
                    if (hr < 0)
                    {
                        if (mode == Win32Native.TYMED_ISTREAM && requiredStreams != null) requiredStreams.Add(lindex);
                        return hr;
                    }
                    if (hr == 0 && medium.unionmember != IntPtr.Zero &&
                        (medium.tymed == Win32Native.TYMED_ISTREAM || medium.tymed == Win32Native.TYMED_HGLOBAL))
                    {
                        matchedIndex = index;
                        return 0;
                    }
                    // S_OK with no storage is not an empty file or an unsupported format.
                    bool missing = medium.unionmember == IntPtr.Zero;
                    Win32Native.ReleaseStgMedium(ref medium);
                    medium = default(Win32Native.RawStgMedium);
                    return missing ? unchecked((int)0x80004003) : unchecked((int)0x8000FFFF);
                }
            }
            medium = default(Win32Native.RawStgMedium);
            return unavailable;
        }

        private static string StreamComIStreamToFile(
            IntPtr pStream, string destPath, RemoteVirtualFileDescriptor desc, long batchBytesBefore,
            IntPtr unmanagedChunk, byte[] managedChunk, Func<bool> isCancelled, Action onProgress, Stopwatch sw, int maxTotalTimeoutMs,
            out long fileWritten, out string sha256Hex, out bool hitCancel, out bool hitLimit)
        {
            fileWritten = 0; sha256Hex = null; hitCancel = false; hitLimit = false;
            IntPtr vtable = Marshal.ReadIntPtr(pStream);
            var streamRead = (Win32Native.StreamReadDelegate)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size), typeof(Win32Native.StreamReadDelegate));
            if (!Win32Native.RewindClipboardStream(pStream, vtable)) return "istream-rewind-failed";
            // Sequential providers may reject Seek. Keep the full length/EOF checks below.
            using (var sha = SHA256.Create())
            using (Stream fs = destPath == null ? Stream.Null : new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, StreamChunkBytes))
            {
                while (true)
                {
                    if (isCancelled != null && isCancelled()) { hitCancel = true; return null; }
                    if (maxTotalTimeoutMs > 0 && sw.ElapsedMilliseconds >= maxTotalTimeoutMs) return "batch-total-timeout";
                    uint got;
                    int hr = streamRead(pStream, unmanagedChunk, (uint)StreamChunkBytes, out got);
                    if (hr < 0) return string.Format("istream-read-failed(0x{0:X8})", hr);
                    if (got == 0) break;
                    if (got > StreamChunkBytes) return "istream-overrun(buffer)";
                    int chunkLen = (int)got;
                    if (desc.HasFileSize && desc.ExpectedSize >= 0 && fileWritten + chunkLen > desc.ExpectedSize)
                        return string.Format("istream-overrun({0}/{1})", fileWritten + chunkLen, desc.ExpectedSize);
                    if (batchBytesBefore + fileWritten + chunkLen > MaxBatchTotalBytes) { hitLimit = true; return null; }
                    Marshal.Copy(unmanagedChunk, managedChunk, 0, chunkLen);
                    sha.TransformBlock(managedChunk, 0, chunkLen, null, 0);
                    fs.Write(managedChunk, 0, chunkLen);
                    fileWritten += chunkLen;
                    if (onProgress != null) onProgress();
                }
                sha.TransformFinalBlock(managedChunk, 0, 0);
                sha256Hex = BytesToLowerHex(sha.Hash);
                fs.Flush();
            }
            if (desc.HasFileSize && desc.ExpectedSize >= 0 && fileWritten != desc.ExpectedSize)
                return fileWritten < desc.ExpectedSize
                    ? string.Format("istream-truncated({0}/{1})", fileWritten, desc.ExpectedSize)
                    : string.Format("istream-overrun({0}/{1})", fileWritten, desc.ExpectedSize);
            return null;
        }

        // Look only in the bounded EOCD/comment tail. A normal central directory must
        // actually end at this record. This also recognizes empty archives and SFX prefixes.
        private static int FindZipEnd(IntPtr bytes, int capacity, int padding)
        {
            int end = 0;
            int first = Math.Max(0, capacity - padding - 22 - ushort.MaxValue);
            for (int pos = capacity - 22; pos >= first; pos--)
            {
                if (Marshal.ReadInt32(bytes, pos) != 0x06054b50) continue;
                int candidate = pos + 22 + (ushort)Marshal.ReadInt16(bytes, pos + 20);
                if (candidate > capacity || candidate < capacity - padding) continue;
                uint size = unchecked((uint)Marshal.ReadInt32(bytes, pos + 12));
                uint offset = unchecked((uint)Marshal.ReadInt32(bytes, pos + 16));
                if ((long)offset + size != pos) continue;
                int entries = (ushort)Marshal.ReadInt16(bytes, pos + 10);
                if (entries == 0 ? size != 0 : size < 46 || Marshal.ReadInt32(bytes, (int)offset) != 0x02014b50)
                    continue;
                if (end != 0 && end != candidate) return -1;
                end = candidate;
            }
            return end;
        }

        private enum SevenZipProbeResult { NotSevenZip = 0, Valid = 1, InvalidHeader = 2 }

        // Three-state 7z SignatureHeader probe:
        // - NotSevenZip: no 7z magic + official format version (0.0..0.4);
        // - Valid: StartHeaderCRC, bounded NextHeader range, and NextHeaderCRC all verified -> exact archive end;
        // - InvalidHeader: recognized 7z magic + official version, but header truncated/corrupted/out-of-bounds.
        private static SevenZipProbeResult ProbeSevenZipHeader(IntPtr bytes, int capacity, int padding, byte[] scratchChunk, out int archiveEnd)
        {
            archiveEnd = 0;
            if (bytes == IntPtr.Zero || capacity < 8) return SevenZipProbeResult.NotSevenZip;
            if (Marshal.ReadByte(bytes, 0) != 0x37 || Marshal.ReadByte(bytes, 1) != 0x7A ||
                Marshal.ReadByte(bytes, 2) != 0xBC || Marshal.ReadByte(bytes, 3) != 0xAF ||
                Marshal.ReadByte(bytes, 4) != 0x27 || Marshal.ReadByte(bytes, 5) != 0x1C)
                return SevenZipProbeResult.NotSevenZip;
            // Official 7z ArchiveVersion is major=0, minor=0..4 (distinguishes real 7z headers from non-7z synthetic prefixes).
            if (Marshal.ReadByte(bytes, 6) != 0x00 || Marshal.ReadByte(bytes, 7) > 0x04)
                return SevenZipProbeResult.NotSevenZip;
            if (capacity < 32) return SevenZipProbeResult.InvalidHeader;

            byte[] header = new byte[32];
            Marshal.Copy(bytes, header, 0, 32);
            if (PptClipboardBridge.ComputeCrc32(header, 12, 20) != Win32Native.ReadUInt32LE(header, 8))
                return SevenZipProbeResult.InvalidHeader;
            ulong nextOff = (ulong)Win32Native.ReadUInt32LE(header, 12) | ((ulong)Win32Native.ReadUInt32LE(header, 16) << 32);
            ulong nextSize = (ulong)Win32Native.ReadUInt32LE(header, 20) | ((ulong)Win32Native.ReadUInt32LE(header, 24) << 32);
            if (nextOff > (ulong)capacity || nextSize > (ulong)capacity)
                return SevenZipProbeResult.InvalidHeader;
            ulong end = 32UL + nextOff + nextSize;
            if (end > (ulong)capacity || end < (ulong)Math.Max(32, capacity - padding))
                return SevenZipProbeResult.InvalidHeader;
            uint expectedNextCrc = Win32Native.ReadUInt32LE(header, 28);
            if (nextSize > 0)
            {
                uint crc = 0xFFFFFFFFu;
                long pos = (long)(32UL + nextOff);
                long rem = (long)nextSize;
                byte[] buf = scratchChunk ?? new byte[Math.Min(65536, (int)rem)];
                while (rem > 0)
                {
                    int take = (int)Math.Min(buf.Length, rem);
                    Marshal.Copy(new IntPtr(bytes.ToInt64() + pos), buf, 0, take);
                    crc = PptClipboardBridge.UpdateCrc32(crc, buf, 0, take);
                    pos += take;
                    rem -= take;
                }
                if (~crc != expectedNextCrc) return SevenZipProbeResult.InvalidHeader;
            }
            else if (expectedNextCrc != 0)
            {
                return SevenZipProbeResult.InvalidHeader;
            }
            archiveEnd = (int)end;
            return SevenZipProbeResult.Valid;
        }

        private static string StreamHGlobalToFile(
            IntPtr hGlobal, string destPath, RemoteVirtualFileDescriptor desc, long batchBytesBefore,
            byte[] managedChunk, Func<bool> isCancelled, Action onProgress, Stopwatch sw, int maxTotalTimeoutMs,
            out long fileWritten, out string sha256Hex, out bool hitCancel, out bool hitLimit, out bool declared,
            bool slackConfirmedByStream = false)
        {
            fileWritten = 0; sha256Hex = null; hitCancel = false; hitLimit = false; declared = false;
            if (hGlobal == IntPtr.Zero) return "hglobal-null";
            ulong hLen = Win32Native.GlobalSize(hGlobal).ToUInt64();
            if (desc.HasFileSize && desc.ExpectedSize > 0 && hLen < (ulong)desc.ExpectedSize)
                return string.Format("hglobal-truncated({0}/{1})", hLen, desc.ExpectedSize);

            // GlobalSize is storage capacity. Keep the bounded compatibility allowance
            // for FD_FILESIZE (including irregular heap alignment slack and nonempty empty-file placeholders).
            const int maxPaddingBytes = 64;
            if (desc.HasFileSize && desc.ExpectedSize >= 0 && hLen > (ulong)desc.ExpectedSize + maxPaddingBytes)
                return string.Format("hglobal-overrun({0}/{1})", hLen, desc.ExpectedSize);

            long targetBytes;
            if (desc.HasFileSize && desc.ExpectedSize >= 0) targetBytes = desc.ExpectedSize;
            else if (hLen > (ulong)MaxBatchTotalBytes) { hitLimit = true; return null; }
            else targetBytes = (long)hLen;

            IntPtr pMem = hLen > 0 ? Win32Native.GlobalLock(hGlobal) : IntPtr.Zero;
            if (hLen > 0 && pMem == IntPtr.Zero) return "hglobal-lock-failed";
            try
            {
                // Independent structural proof first: ZIP EOCD or CRC-verified 7z SignatureHeader.
                // Never guess file body vs heap alignment padding from unstructured slack byte shapes.
                int end = FindZipEnd(pMem, (int)hLen, maxPaddingBytes);
                string endTag = "zip-end";
                if (end == 0)
                {
                    int szEnd;
                    SevenZipProbeResult szProbe = ProbeSevenZipHeader(pMem, (int)hLen, maxPaddingBytes, managedChunk, out szEnd);
                    if (szProbe == SevenZipProbeResult.InvalidHeader && !slackConfirmedByStream)
                        return "hglobal-invalid-7z-header";
                    if (szProbe == SevenZipProbeResult.Valid)
                    {
                        end = szEnd;
                        endTag = "7z-end";
                    }
                }
                if (end < 0) return "hglobal-ambiguous-zip-end";
                if (desc.HasFileSize && end > 0 && end != targetBytes)
                    return string.Format("hglobal-{0}({1}/{2}):{3}", end < targetBytes ? "truncated" : "overrun", end, targetBytes, endTag);
                if (!desc.HasFileSize)
                {
                    if (end == 0) return "hglobal-length-unconfirmed";
                    if (endTag == "zip-end")
                    {
                        int signature = Marshal.ReadInt32(pMem);
                        if (signature != 0x04034b50 && signature != 0x06054b50)
                            return "hglobal-length-unconfirmed";
                    }
                    targetBytes = end;
                }
                else if (end == 0 && hLen > (ulong)targetBytes)
                {
                    declared = true;
                }
                if (batchBytesBefore + targetBytes > MaxBatchTotalBytes) { hitLimit = true; return null; }
                using (var sha = SHA256.Create())
                using (Stream fs = destPath == null ? Stream.Null : new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, StreamChunkBytes))
                {
                    long off = 0;
                    while (off < targetBytes)
                    {
                        if (isCancelled != null && isCancelled()) { hitCancel = true; return null; }
                        if (maxTotalTimeoutMs > 0 && sw.ElapsedMilliseconds >= maxTotalTimeoutMs) return "batch-total-timeout";
                        int chunkLen = (int)Math.Min((long)StreamChunkBytes, targetBytes - off);
                        Marshal.Copy(new IntPtr(pMem.ToInt64() + off), managedChunk, 0, chunkLen);
                        sha.TransformBlock(managedChunk, 0, chunkLen, null, 0);
                        fs.Write(managedChunk, 0, chunkLen);
                        off += chunkLen; fileWritten += chunkLen;
                        if (onProgress != null) onProgress();
                    }
                    sha.TransformFinalBlock(managedChunk, 0, 0);
                    sha256Hex = BytesToLowerHex(sha.Hash);
                    fs.Flush();
                }
                return null;
            }
            finally { if (pMem != IntPtr.Zero) Win32Native.GlobalUnlock(hGlobal); }
        }

        internal static bool ValidPresentation(string path, Func<bool> stale)
        {
            if (!string.Equals(Path.GetExtension(path),".pptx",StringComparison.OrdinalIgnoreCase)) return true;
            try
            {
                // Encrypted OOXML uses a compound document. It has no exposed ZIP
                // members. Leave it opaque and preserve the regular byte checks.
                using (var file = File.OpenRead(path))
                using (var reader = new BinaryReader(file))
                    if (reader.ReadUInt64()==0xe11ab1a1e011cfd0UL) return true;
                return VerifyPptx(path,stale ?? delegate { return false; });
            }
            catch (IOException) { return false; }
        }

        // ZipArchive on .NET Framework can inflate damaged same-length members without
        // checking their CRC. Compare every member with its central directory record.
        // No extraction, XML execution, Office automation or external references.
        internal static bool VerifyPptx(string path, Func<bool> stale)
        {
            const int maxEntries = 16384;
            const long maxInflated = 512L * 1024 * 1024;
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = new BinaryReader(file, Encoding.UTF8, true))
                {
                    if (file.Length < 22 || file.Length > MaxBatchTotalBytes || reader.ReadUInt32() != 0x04034b50) return false;
                    int tailSize = (int)Math.Min(file.Length, 65535 + 22);
                    file.Position = file.Length - tailSize;
                    byte[] tail = reader.ReadBytes(tailSize);
                    int end = tail.Length - 22;
                    for (; end >= 0; end--)
                        if (BitConverter.ToUInt32(tail,end)==0x06054b50 &&
                            end + 22 + BitConverter.ToUInt16(tail,end+20)==tail.Length) break;
                    if (end < 0 || BitConverter.ToUInt32(tail,end+4)!=0) return false;
                    int count = BitConverter.ToUInt16(tail,end+10);
                    long directory = BitConverter.ToUInt32(tail,end+16);
                    long limit = file.Length - tailSize + end;
                    if (count < 2 || count > maxEntries || count != BitConverter.ToUInt16(tail,end+8) ||
                        directory + BitConverter.ToUInt32(tail,end+12) != limit) return false;
                    var crc = new uint[count];
                    file.Position = directory;
                    long total = 0;
                    for (int i = 0; i < count; i++)
                    {
                        if (stale() || file.Position + 46 > limit || reader.ReadUInt32()!=0x02014b50) return false;
                        file.Position += 12;
                        crc[i] = reader.ReadUInt32();
                        file.Position += 4;
                        total += reader.ReadUInt32();
                        if (total > maxInflated) return false;
                        int skip = reader.ReadUInt16() + reader.ReadUInt16() + reader.ReadUInt16();
                        file.Position += 12 + skip;
                    }
                    if (file.Position != limit) return false;
                    file.Position = 0;
                    using (var archive = new ZipArchive(file, ZipArchiveMode.Read, true))
                    {
                        if (archive.Entries.Count != count) return false;
                        var names = new HashSet<string>(StringComparer.Ordinal);
                        byte[] buffer = new byte[65536];
                        for (int i = 0; i < count; i++)
                        {
                            var entry = archive.Entries[i];
                            if (stale() || !names.Add(entry.FullName)) return false;
                            uint digest = 0xffffffff;
                            long bytes = 0;
                            using (var stream = entry.Open())
                            {
                                int n;
                                while ((n = stream.Read(buffer,0,buffer.Length)) > 0)
                                {
                                    bytes += n;
                                    total -= n;
                                    if (stale() || bytes > entry.Length || total < 0) return false;
                                    digest = PptClipboardBridge.UpdateCrc32(digest,buffer,0,n);
                                }
                            }
                            if (~digest != crc[i] || bytes != entry.Length) return false;
                        }
                        var presentation = archive.GetEntry("ppt/presentation.xml");
                        var types = archive.GetEntry("[Content_Types].xml");
                        return total == 0 && presentation != null && presentation.Length > 0 &&
                            types != null && types.Length > 0 && !stale();
                    }
                }
            }
            catch (Exception) { return false; }
        }

        public static byte[] BuildMultiDropFilesPayload(IList<string> filePaths) { return Win32Native.BuildDropFilesPayload(filePaths); }

        public static bool WriteDropFilesToClipboard(IntPtr hwnd, IList<string> filePaths, uint expectedSequence, out uint newSeq, Func<bool> beforeEmptyCheck = null)
        {
            return WriteDropFilesToClipboardWithStatus(hwnd, filePaths, expectedSequence, out newSeq, beforeEmptyCheck) == ClipboardWriteStatus.Success;
        }

        public static ClipboardWriteStatus WriteDropFilesToClipboardWithStatus(IntPtr hwnd, IList<string> filePaths, uint expectedSequence, out uint newSeq, Func<bool> beforeEmptyCheck = null)
        {
            newSeq = 0;
            if (filePaths == null || filePaths.Count == 0) return ClipboardWriteStatus.Failed;
            if (expectedSequence != 0 && NativeClipboard.GetClipboardSequenceNumber() != expectedSequence) return ClipboardWriteStatus.SequenceMismatch;
            if (beforeEmptyCheck != null && !beforeEmptyCheck()) return ClipboardWriteStatus.TargetChanged;
            byte[] hdropBytes = BuildMultiDropFilesPayload(filePaths);
            // The tray already schedules bounded retries. Do not sleep on the UI thread.
            if (!Win32Native.OpenClipboardRetry(hwnd, 10, 0))
            {
                if (expectedSequence != 0 && NativeClipboard.GetClipboardSequenceNumber() != expectedSequence) return ClipboardWriteStatus.SequenceMismatch;
                if (beforeEmptyCheck != null && !beforeEmptyCheck()) return ClipboardWriteStatus.TargetChanged;
                return ClipboardWriteStatus.ClipboardBusy;
            }
            try
            {
                if (expectedSequence != 0 && NativeClipboard.GetClipboardSequenceNumber() != expectedSequence) return ClipboardWriteStatus.SequenceMismatch;
                var entries = new List<ClipboardEntry>(5);
                entries.Add(new ClipboardEntry { Format = NativeClipboard.CF_HDROP, Data = hdropBytes });
                if (CF_PREFERRED_DROPEFFECT != 0)
                    entries.Add(new ClipboardEntry { Format = CF_PREFERRED_DROPEFFECT, Data = Win32Native.OneDwordBytes });
                // Once Windows accepts HDROP its paths must remain usable even if it rejects an auxiliary format.
                ClipboardWriteStatus status = Win32Native.ReplaceOpenClipboard(entries, true, beforeEmptyCheck, optionalAfterFirst: true, expectedSequence: expectedSequence);
                // Remember the exact owned write (including a refused HDROP after EmptyClipboard).
                // A newer copy can use the same owner before CloseClipboard returns.
                if (status == ClipboardWriteStatus.Success || status == ClipboardWriteStatus.Failed)
                    newSeq = NativeClipboard.GetOwnedSequence(hwnd);
                if (status != ClipboardWriteStatus.Success) return status;
            }
            finally { Win32Native.CloseClipboard(); }
            if (newSeq != 0 && NativeClipboard.GetOwnedSequence(hwnd) == newSeq) return ClipboardWriteStatus.Success;
            newSeq = 0;
            return ClipboardWriteStatus.SequenceMismatch;
        }

        public static List<string> ReadDropFilesFromClipboard(IntPtr hwnd, out uint? preferredDropEffect)
        {
            preferredDropEffect = null;
            var res = new List<string>();
            if (!Win32Native.OpenClipboardRetry(hwnd, 8, 3)) return res;
            try
            {
                IntPtr hDrop = Win32Native.GetClipboardData(NativeClipboard.CF_HDROP);
                if (hDrop != IntPtr.Zero) res = Win32Native.ReadDropFilesFromHGlobal(hDrop);
                if (CF_PREFERRED_DROPEFFECT != 0 && NativeClipboard.IsClipboardFormatAvailable(CF_PREFERRED_DROPEFFECT))
                {
                    byte[] eff = Win32Native.TryReadClipboardHGlobalBytes(CF_PREFERRED_DROPEFFECT, 8);
                    if (eff != null && eff.Length >= 4) preferredDropEffect = Win32Native.ReadUInt32LE(eff, 0);
                }
            }
            catch { }
            finally { Win32Native.CloseClipboard(); }
            return res;
        }

        public static void CleanupStaleDropCacheBackground() { Task.Run(delegate { CleanupStaleDropCache(null, null, null); }); }

        public static int CleanupStaleDropCache(string overrideDropRoot = null, DateTime? nowUtc = null, long? maxTotalBytes = null)
        {
            int deleted = 0;
            try
            {
                string root = string.IsNullOrEmpty(overrideDropRoot) ? GetDropRootDir(false) : overrideDropRoot;
                if (!Directory.Exists(root)) return 0;
                DateTime now = nowUtc ?? DateTime.UtcNow;
                long cap = maxTotalBytes ?? MaxCacheTotalBytes;

                string[] dirs = Directory.GetDirectories(root);
                var batches = new List<Tuple<string, DateTime, long>>(dirs.Length);
                for (int i = 0; i < dirs.Length; i++)
                {
                    try
                    {
                        var di = new DirectoryInfo(dirs[i]);
                        long sz = 0;
                        foreach (FileInfo fi in di.GetFiles("*", SearchOption.AllDirectories)) sz += fi.Length;
                        batches.Add(Tuple.Create(dirs[i], di.LastWriteTimeUtc, sz));
                    }
                    catch { }
                }
                batches.Sort(delegate(Tuple<string, DateTime, long> a, Tuple<string, DateTime, long> b) { return b.Item2.CompareTo(a.Item2); });

                long total = 0;
                for (int i = 0; i < batches.Count; i++) total += batches[i].Item3;

                for (int i = batches.Count - 1; i >= CacheAlwaysKeepNewestBatches; i--)
                {
                    bool expired = (now - batches[i].Item2) > CacheStaleMaxAge;
                    if ((expired || total > cap) && SafeDeleteDirectory(batches[i].Item1))
                    {
                        total -= batches[i].Item3;
                        deleted++;
                    }
                }
            }
            catch { }
            return deleted;
        }

        public static bool SafeDeleteDirectory(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return false;
            try { if (Directory.Exists(dirPath)) { Directory.Delete(dirPath, true); return true; } } catch { }
            return false;
        }

        public static string FormatSkipNoticeText(string skipReason, IList<RemoteVirtualFileDescriptor> descriptors, long declaredBytes = 0)
        {
            if (string.IsNullOrEmpty(skipReason)) return null;
            if (string.Equals(skipReason, "exceeds-100mb-limit", StringComparison.Ordinal))
            {
                long sz = declaredBytes;
                if (sz <= 0 && descriptors != null)
                {
                    for (int i = 0; i < descriptors.Count; i++)
                        if (descriptors[i] != null && descriptors[i].HasFileSize && descriptors[i].ExpectedSize > 0)
                            sz += descriptors[i].ExpectedSize;
                }
                return sz > 0
                    ? string.Format("跨机文件超过 100MB 上限（{0}），请粘贴到桌面/资源管理器", FormatHumanSize(sz))
                    : "跨机文件超过 100MB 上限，请粘贴到桌面/资源管理器";
            }
            if (string.Equals(skipReason, "contains-directory", StringComparison.Ordinal) ||
                string.Equals(skipReason, "subdirectory-or-traversal", StringComparison.Ordinal))
                return "暂不支持跨机文件夹/子目录直贴聊天窗，请先粘贴到桌面";
            return null;
        }

        public static string FormatReadyToastText(IList<string> paths, long totalBytes)
        {
            if (paths == null || paths.Count == 0) return "跨机文件已就绪";
            string sz = FormatHumanSize(totalBytes);
            if (paths.Count == 1)
            {
                string n = Path.GetFileName(paths[0]);
                if (n.Length > 28) n = n.Substring(0, 25) + "…";
                return string.Format("跨机文件已就绪：{0} ({1})", n, sz);
            }
            return string.Format("已就绪 {0} 个跨机文件 ({1})", paths.Count, sz);
        }

        public static string FormatTrayStatusText(IList<string> paths, long totalBytes, long elapsedMs)
        {
            int n = paths != null ? paths.Count : 0;
            if (totalBytes >= 65536 && elapsedMs > 0)
            {
                double mbps = (totalBytes / 1000000.0) / (elapsedMs / 1000.0);
                return string.Format("跨机原文件 {0} 个 · {1} ({2:0.0}MB/s)", n, FormatHumanSize(totalBytes), mbps);
            }
            return string.Format("跨机原文件 {0} 个 · {1} ({2}ms)", n, FormatHumanSize(totalBytes), elapsedMs);
        }

        private static string FormatHumanSize(long bytes)
        {
            if (bytes < 1024) return bytes + "B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + "KB";
            return (bytes / (1024.0 * 1024.0)).ToString("0.##") + "MB";
        }
    }
}
