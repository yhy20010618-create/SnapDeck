using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TableClipImg
{
    public class PptFormatPayload { public string FormatName; public byte[] Data; }

    public class PptDecodedPacket
    {
        public bool IsBridgeFile, WasCompressed;
        public string RemoteFileName, Error;
        public byte Kind;
        public int CompressedBytes, RawBytes;
        public long DownloadElapsedMs;
        public List<PptFormatPayload> Entries = new List<PptFormatPayload>();
    }

    public class PptPackResult
    {
        public bool Handled, TransientBusy, SkippedNoCloudAgent, UsedCompression;
        public uint NewSequence;
        public string BridgeFilePath, SummaryKind;
        public int FormatCount, RawBytes, WireBytes;
        public long ElapsedMs;
    }

    public class PptUnpackResult
    {
        public bool Handled, IgnoredNonBridgeFile;
        public uint NewSequence;
        public string RemoteFileName, SummaryKind, Error;
        public int FormatCount, RawBytes, WireBytes;
        public long ElapsedMs;
        public PptDecodedPacket DecodedPacket;
    }

    /// <summary>
    /// v2.0 Zero-race, zero-port lossless cross-machine PPT Slide &amp; Vector Shape bridge.
    /// Reuses shared Win32Native &amp; RemoteFilePasteBridge primitives (0 duplicate P/Invokes or Process.GetProcesses scans).
    /// </summary>
    public static class PptClipboardBridge
    {
        private const string BridgeFilePrefix = "__tci_ppt_";
        private const string BridgeFileSuffix = ".tclip";
        private static readonly byte[] MagicV1 = Encoding.ASCII.GetBytes("TCIPPT01");
        private static readonly byte[] MagicV2 = Encoding.ASCII.GetBytes("TCIPPT02");
        private const byte FlagRawUncompressed = 0, FlagDeflate = 1;
        private const int MaxPacketBytes = 64 * 1024 * 1024, StreamReadChunkBytes = 262144;

        public static readonly string InstanceId = Guid.NewGuid().ToString("N").Substring(0, 8);
        private static int _ringSlot = -1;
        private static long _lastCloudAgentCheckTicks;
        private static bool _cachedCloudAgentPresent;

        public static readonly uint CF_FILEDESCRIPTORW = Win32Native.RegisterClipboardFormat("FileGroupDescriptorW");
        public static readonly uint CF_FILECONTENTS = Win32Native.RegisterClipboardFormat("FileContents");
        public static readonly uint CF_TCI_PPT_PACKED = Win32Native.RegisterClipboardFormat("TableClipImg.PptPacked.v1");
        public static readonly uint CF_TCI_PPT_UNPACKED = Win32Native.RegisterClipboardFormat("TableClipImg.PptUnpacked.v1");

        private static readonly uint[] SlideTriggerFormatIds = Win32Native.RegisterFormatList(
            "PowerPoint 14.0 Slides Package", "PowerPoint 12.0 Internal Slides", "Kingsoft Wpp Clipboard Format", "WPSV6-PRES");

        private static readonly HashSet<string> EssentialSlideFormatNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PowerPoint 14.0 Slides Package", "PowerPoint 12.0 Internal Slides", "PowerPoint 12.0 Internal Theme",
            "PowerPoint 12.0 Internal Color Scheme", "PowerPoint 12.0 Internal Shapes",
            "Kingsoft Wpp Clipboard Format", "WPSV6-PRES", "Kingsoft Data Descriptor"
        };

        private static readonly uint[] ShapeTriggerFormatIds = Win32Native.RegisterFormatList(
            "PowerPoint 12.0 Internal Shapes", "WPS Drawing Shape Format", "Office Drawing Shape Format",
            "Art::GVML ClipFormat", "Kingsoft.Drawing.Clipboard.v6");

        private static readonly HashSet<string> EssentialShapeFormatNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Art::GVML ClipFormat", "PowerPoint 12.0 Internal Shapes", "PowerPoint 12.0 Internal Theme",
            "PowerPoint 12.0 Internal Color Scheme", "WPS Drawing Shape Format", "Office Drawing Shape Format",
            "Kingsoft.Drawing.Clipboard.v6", "Kingsoft Shapes Tag", "Kingsoft Data Descriptor", "Art::Text ClipFormat"
        };

        private static readonly uint[] NonPptDocumentFormatIds = Win32Native.RegisterFormatList(
            "XML Spreadsheet", "WPS Spreadsheets 6.0 Format", "Biff12", "Biff8", "Biff5", "Kingsoft WPS 9.0 Format", "MSWordDoc");

        private static readonly uint[] CrcT0 = new uint[256], CrcT1 = new uint[256], CrcT2 = new uint[256], CrcT3 = new uint[256];
        private static readonly byte[] PacketWarmBuf = new byte[64];

        static PptClipboardBridge()
        {
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = ((c & 1) != 0) ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                CrcT0[i] = c;
            }
            for (uint i = 0; i < 256; i++)
            {
                CrcT1[i] = (CrcT0[i] >> 8) ^ CrcT0[CrcT0[i] & 0xFF];
                CrcT2[i] = (CrcT1[i] >> 8) ^ CrcT0[CrcT1[i] & 0xFF];
                CrcT3[i] = (CrcT2[i] >> 8) ^ CrcT0[CrcT2[i] & 0xFF];
            }
        }

        private static string GetBridgeDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "tci_ppt");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return dir;
        }

        public static void PreWarm()
        {
            try { GetBridgeDir(); ComputeCrc32(PacketWarmBuf); IsCloudBridgeAgentRunning(); } catch { }
        }

        public static bool IsCloudBridgeAgentRunning()
        {
            if (RemoteFilePasteBridge.IsCloudPcTransferSessionActive()) return true;
            long now = Environment.TickCount & 0x7FFFFFFF;
            long prev = Volatile.Read(ref _lastCloudAgentCheckTicks);
            if (prev != 0 && Math.Abs(now - prev) < 8000) return _cachedCloudAgentPresent;

            bool found = RemoteFilePasteBridge.IsProcessRunning("mstsc") ||
                         RemoteFilePasteBridge.IsProcessRunning("rdpclip") ||
                         RemoteFilePasteBridge.IsProcessRunning("ctyunclient");
            _cachedCloudAgentPresent = found;
            Volatile.Write(ref _lastCloudAgentCheckTicks, now == 0 ? 1 : now);
            return found;
        }

        public static void CleanupStaleBridgeFiles()
        {
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "tci_ppt");
                if (!Directory.Exists(dir)) return;
                DateTime cutoff = DateTime.UtcNow.AddMinutes(-30);
                foreach (string f in Directory.GetFiles(dir, BridgeFilePrefix + "*" + BridgeFileSuffix))
                    try { if (File.GetLastWriteTimeUtc(f) < cutoff) File.Delete(f); } catch { }
            }
            catch { }
        }

        public static bool HasIncomingRemoteVirtualFile()
        {
            return CF_FILEDESCRIPTORW != 0 && CF_FILECONTENTS != 0 &&
                   NativeClipboard.IsClipboardFormatAvailable(CF_FILEDESCRIPTORW) &&
                   NativeClipboard.IsClipboardFormatAvailable(CF_FILECONTENTS) &&
                   !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP) &&
                   !(CF_TCI_PPT_PACKED != 0 && NativeClipboard.IsClipboardFormatAvailable(CF_TCI_PPT_PACKED)) &&
                   !(CF_TCI_PPT_UNPACKED != 0 && NativeClipboard.IsClipboardFormatAvailable(CF_TCI_PPT_UNPACKED));
        }

        public static bool HasRawLocalPptToPack()
        {
            if ((CF_TCI_PPT_PACKED != 0 && NativeClipboard.IsClipboardFormatAvailable(CF_TCI_PPT_PACKED)) ||
                (CF_TCI_PPT_UNPACKED != 0 && NativeClipboard.IsClipboardFormatAvailable(CF_TCI_PPT_UNPACKED)) ||
                (NativeClipboard.CF_EXCLUDE_MONITOR != 0 && NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_EXCLUDE_MONITOR)) ||
                NativeClipboard.HasFilePayload() ||
                (NativeClipboard.CF_OIME_STRICT_PASTE != 0 && NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_OIME_STRICT_PASTE)) ||
                (NativeClipboard.CF_OIME_INTERNAL != 0 && NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_OIME_INTERNAL)) ||
                (NativeClipboard.CF_OIME_WRITE_ORIGIN != 0 && NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_OIME_WRITE_ORIGIN)))
                return false;

            return Win32Native.AnyFormatAvailable(SlideTriggerFormatIds) ||
                   (Win32Native.AnyFormatAvailable(ShapeTriggerFormatIds) && !Win32Native.AnyFormatAvailable(NonPptDocumentFormatIds));
        }

        public static bool IsFlatImageOnlyGhostClipboard()
        {
            if ((CF_TCI_PPT_UNPACKED != 0 && NativeClipboard.IsClipboardFormatAvailable(CF_TCI_PPT_UNPACKED)) ||
                (CF_TCI_PPT_PACKED != 0 && NativeClipboard.IsClipboardFormatAvailable(CF_TCI_PPT_PACKED)) ||
                NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_UNICODETEXT) ||
                NativeClipboard.HasFilePayload() ||
                (NativeClipboard.CF_RTF != 0 && NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_RTF)) ||
                (NativeClipboard.CF_TEXT_HTML != 0 && NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_TEXT_HTML)) ||
                (NativeClipboard.CF_HTML != 0 && NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HTML)) ||
                Win32Native.AnyFormatAvailable(SlideTriggerFormatIds) || Win32Native.AnyFormatAvailable(ShapeTriggerFormatIds))
                return false;

            return NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB) ||
                   NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_BITMAP) ||
                   NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIBV5);
        }

        public static PptPackResult TryPackLocalPptClipboard(IntPtr hwnd, bool requireCloudAgent = false)
        {
            return TryPackLocalPptClipboard(hwnd, requireCloudAgent, NativeClipboard.GetClipboardSequenceNumber());
        }

        internal static PptPackResult TryPackLocalPptClipboard(IntPtr hwnd, bool requireCloudAgent, uint expectedSeq)
        {
            Stopwatch sw = Stopwatch.StartNew();
            PptPackResult result = new PptPackResult();
            if (expectedSeq == 0 || !HasRawLocalPptToPack()) return result;
            if (requireCloudAgent && !IsCloudBridgeAgentRunning()) { result.SkippedNoCloudAgent = true; return result; }
            if (!Win32Native.OpenClipboardRetry(hwnd, 12, 3)) { result.TransientBusy = true; return result; }

            try
            {
                if (NativeClipboard.GetClipboardSequenceNumber() != expectedSeq || !HasRawLocalPptToPack()) return result;
                List<uint> fmts = new List<uint>();
                uint f = 0;
                while ((f = Win32Native.EnumClipboardFormats(f)) != 0)
                {
                    if (f == NativeClipboard.CF_HDROP || f == CF_TCI_PPT_PACKED || f == CF_TCI_PPT_UNPACKED) return result;
                    fmts.Add(f);
                }

                bool hasSlide = ContainsAny(fmts, SlideTriggerFormatIds);
                bool hasShape = !hasSlide && ContainsAny(fmts, ShapeTriggerFormatIds) && !ContainsAny(fmts, NonPptDocumentFormatIds);
                if (!hasSlide && !hasShape) return result;

                byte kind = hasSlide ? (byte)1 : (byte)2;
                HashSet<string> whitelist = hasSlide ? EssentialSlideFormatNames : EssentialShapeFormatNames;
                List<ClipboardEntry> editableEntries = new List<ClipboardEntry>(6);
                List<PptFormatPayload> bridgeEntries = new List<PptFormatPayload>(6);
                int totalRawBytes = 0;

                for (int i = 0; i < fmts.Count; i++)
                {
                    uint fmt = fmts[i];
                    if (fmt < 0xC000) continue;
                    string fname = NativeClipboard.GetFormatNameSafe(fmt);
                    if (!whitelist.Contains(fname)) continue;
                    byte[] buf = Win32Native.TryReadClipboardHGlobalBytes(fmt, (ulong)(MaxPacketBytes - totalRawBytes));
                    // Never clear the editable source for an incomplete set, even if a theme was readable.
                    if (buf == null || buf.Length == 0) return result;
                    editableEntries.Add(new ClipboardEntry { Format = fmt, FormatName = fname, Data = buf });
                    bridgeEntries.Add(new PptFormatPayload { FormatName = fname, Data = buf });
                    totalRawBytes += buf.Length;
                }
                if (bridgeEntries.Count == 0 || NativeClipboard.GetClipboardSequenceNumber() != expectedSeq) return result;

                bool usedCompression;
                byte[] packetBytes = EncodePacketV2(kind, bridgeEntries, out usedCompression);
                if (packetBytes == null) return result;
                int slot = Interlocked.Increment(ref _ringSlot) & 7;
                string bridgeFile;
                try
                {
                    bridgeFile = Path.Combine(GetBridgeDir(), string.Format("{0}{1}_{2}{3}", BridgeFilePrefix, InstanceId, slot, BridgeFileSuffix));
                    File.WriteAllBytes(bridgeFile, packetBytes);
                }
                catch (IOException) { return result; }
                catch (UnauthorizedAccessException) { return result; }

                editableEntries.Add(new ClipboardEntry { Format = NativeClipboard.CF_HDROP, Data = Win32Native.BuildSingleDropFilesPayload(bridgeFile) });
                if (CF_TCI_PPT_PACKED != 0) editableEntries.Add(new ClipboardEntry { Format = CF_TCI_PPT_PACKED, Data = Win32Native.OneDwordBytes });
                if (Win32Native.ReplaceOpenClipboard(editableEntries, true, expectedSequence: expectedSeq) != ClipboardWriteStatus.Success) return result;

                result.Handled = true;
                result.BridgeFilePath = bridgeFile;
                result.FormatCount = bridgeEntries.Count;
                result.RawBytes = totalRawBytes;
                result.WireBytes = packetBytes.Length;
                result.UsedCompression = usedCompression;
                result.SummaryKind = kind == 1 ? "PPT幻灯片" : "PPT矢量元素";
            }
            finally
            {
                Win32Native.CloseClipboard();
                if (result.Handled)
                {
                    result.NewSequence = NativeClipboard.GetOwnedSequence(hwnd);
                    if (result.NewSequence == 0) result.Handled = false;
                }
                sw.Stop();
                result.ElapsedMs = sw.ElapsedMilliseconds;
            }
            return result;
        }

        public static bool WriteDecodedPacketToClipboard(IntPtr hwnd, PptDecodedPacket packet, out uint newSeq)
        {
            return WriteDecodedPacketToClipboard(hwnd, packet, out newSeq, NativeClipboard.GetClipboardSequenceNumber());
        }

        internal static bool WriteDecodedPacketToClipboard(IntPtr hwnd, PptDecodedPacket packet, out uint newSeq, uint expectedSeq, Func<bool> beforeEmptyCheck = null)
        {
            ClipboardWriteStatus status;
            return WriteDecodedPacketToClipboard(hwnd, packet, out newSeq, expectedSeq, beforeEmptyCheck, out status);
        }

        internal static bool WriteDecodedPacketToClipboard(IntPtr hwnd, PptDecodedPacket packet, out uint newSeq, uint expectedSeq, Func<bool> beforeEmptyCheck, out ClipboardWriteStatus writeStatus)
        {
            newSeq = 0;
            writeStatus = ClipboardWriteStatus.Failed;
            if (expectedSeq == 0 || NativeClipboard.GetClipboardSequenceNumber() != expectedSeq ||
                packet == null || packet.Entries == null || packet.Entries.Count == 0 || packet.Entries.Count > 64) return false;
            if (beforeEmptyCheck != null && !beforeEmptyCheck()) { writeStatus = ClipboardWriteStatus.TargetChanged; return false; }

            var entries = new List<ClipboardEntry>(packet.Entries.Count + 4);
            for (int i = 0; i < packet.Entries.Count; i++)
            {
                PptFormatPayload entry = packet.Entries[i];
                if (entry == null || string.IsNullOrEmpty(entry.FormatName) || entry.Data == null || entry.Data.Length == 0) return false;
                uint format = Win32Native.RegisterClipboardFormat(entry.FormatName);
                if (format == 0) return false;
                entries.Add(new ClipboardEntry { Format = format, Data = entry.Data });
            }
            if (!Win32Native.OpenClipboardRetry(hwnd, 12, 3)) { writeStatus = ClipboardWriteStatus.ClipboardBusy; return false; }
            try
            {
                if (NativeClipboard.GetClipboardSequenceNumber() != expectedSeq) { writeStatus = ClipboardWriteStatus.SequenceMismatch; return false; }
                if (beforeEmptyCheck != null && !beforeEmptyCheck()) { writeStatus = ClipboardWriteStatus.TargetChanged; return false; }
                if (CF_TCI_PPT_UNPACKED != 0) entries.Add(new ClipboardEntry { Format = CF_TCI_PPT_UNPACKED, Data = Win32Native.OneDwordBytes });
                writeStatus = Win32Native.ReplaceOpenClipboard(entries, true, stillValid: beforeEmptyCheck, expectedSequence: expectedSeq);
                if (writeStatus != ClipboardWriteStatus.Success) return false;
            }
            finally { Win32Native.CloseClipboard(); }
            newSeq = NativeClipboard.GetOwnedSequence(hwnd);
            if (newSeq == 0) { writeStatus = ClipboardWriteStatus.Failed; return false; }
            return true;
        }

        public static async Task<PptUnpackResult> TryReceiveAndUnpackRemotePptStaAsync(IntPtr hwnd, int timeoutMs = 15000)
        {
            Stopwatch sw = Stopwatch.StartNew();
            uint expectedSeq = NativeClipboard.GetClipboardSequenceNumber();
            RemoteVirtualFileDispatchResult d = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(false, null, null, timeoutMs, Math.Min(4000, timeoutMs), null, false);
            if (d != null && d.PptPacket == null && (d.Kind == RemoteVirtualFileKind.Skipped || d.Kind == RemoteVirtualFileKind.IgnoredOwnPptEcho))
                return new PptUnpackResult { IgnoredNonBridgeFile = true };
            return CompleteUnpackOnCallerThread(hwnd, d != null ? d.PptPacket : null, sw, expectedSeq);
        }

        public static PptUnpackResult TryReceiveAndUnpackRemotePpt(IntPtr hwnd, bool allowSameInstance = false)
        {
            Stopwatch sw = Stopwatch.StartNew();
            uint expectedSeq = NativeClipboard.GetClipboardSequenceNumber();
            RemoteVirtualFileDispatchResult d = RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(allowSameInstance, null, null, 15000, 4000, null, false).GetAwaiter().GetResult();
            if (d != null && d.PptPacket == null && (d.Kind == RemoteVirtualFileKind.Skipped || d.Kind == RemoteVirtualFileKind.IgnoredOwnPptEcho))
                return new PptUnpackResult { IgnoredNonBridgeFile = true };
            return CompleteUnpackOnCallerThread(hwnd, d != null ? d.PptPacket : null, sw, expectedSeq);
        }

        internal static PptUnpackResult CompleteUnpackOnCallerThread(IntPtr hwnd, PptDecodedPacket pkt, Stopwatch sw, uint expectedSeq, Func<bool> beforeEmptyCheck = null)
        {
            PptUnpackResult res = new PptUnpackResult();
            if (pkt == null) { res.Error = "null-packet"; return res; }
            res.RemoteFileName = pkt.RemoteFileName;
            if (!pkt.IsBridgeFile) { res.IgnoredNonBridgeFile = true; return res; }
            if (!string.IsNullOrEmpty(pkt.Error) || pkt.Entries == null || pkt.Entries.Count == 0) { res.Error = pkt.Error ?? "empty-entries"; return res; }

            uint newSeq;
            ClipboardWriteStatus writeStatus;
            if (!WriteDecodedPacketToClipboard(hwnd, pkt, out newSeq, expectedSeq, beforeEmptyCheck, out writeStatus))
            {
                res.Error = writeStatus == ClipboardWriteStatus.TargetChanged ? "target-changed" : "write-clipboard-failed";
                return res;
            }
            if (sw != null) sw.Stop();
            res.Handled = true;
            res.NewSequence = newSeq;
            res.FormatCount = pkt.Entries.Count;
            res.RawBytes = pkt.RawBytes;
            res.WireBytes = pkt.CompressedBytes;
            res.ElapsedMs = sw != null ? sw.ElapsedMilliseconds : pkt.DownloadElapsedMs;
            res.SummaryKind = pkt.Kind == 1 ? "PPT幻灯片" : "PPT矢量元素";
            res.DecodedPacket = pkt;
            return res;
        }

        internal static bool IsBridgeFilePattern(string fileName)
        {
            return !string.IsNullOrEmpty(fileName) &&
                   fileName.StartsWith(BridgeFilePrefix, StringComparison.OrdinalIgnoreCase) &&
                   fileName.EndsWith(BridgeFileSuffix, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsEligibleRemoteBridgeFileName(string fileName, bool allowSameInstance)
        {
            if (!IsBridgeFilePattern(fileName)) return false;
            return allowSameInstance || !fileName.StartsWith(BridgeFilePrefix + InstanceId + "_", StringComparison.OrdinalIgnoreCase);
        }

        internal static PptDecodedPacket ReadAndDecodeFromDataObject(
            IntPtr pDataObj, string fileName, long expectedSize, bool allowSameInstance, Action onProgress, out bool shouldRetry)
        {
            shouldRetry = false;
            Stopwatch sw = Stopwatch.StartNew();
            PptDecodedPacket pkt = new PptDecodedPacket { RemoteFileName = fileName ?? "" };
            if (!IsEligibleRemoteBridgeFileName(fileName, allowSameInstance)) { pkt.IsBridgeFile = false; return pkt; }
            pkt.IsBridgeFile = true;
            if (expectedSize < 0 || expectedSize > MaxPacketBytes) { pkt.Error = "invalid-file-size:" + expectedSize; return pkt; }

            IntPtr vtable = Marshal.ReadIntPtr(pDataObj);
            var getData = (Win32Native.DataObjectGetDataDelegate)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size), typeof(Win32Native.DataObjectGetDataDelegate));

            byte[] wireBytes = null;
            var contentFmt = new Win32Native.RawFormatEtc { cfFormat = unchecked((ushort)CF_FILECONTENTS), dwAspect = Win32Native.DVASPECT_CONTENT, lindex = 0, tymed = Win32Native.TYMED_ISTREAM };
            Win32Native.RawStgMedium contentMed;
            int hr = getData(pDataObj, ref contentFmt, out contentMed);
            if (hr >= 0 && contentMed.tymed == Win32Native.TYMED_ISTREAM && contentMed.unionmember != IntPtr.Zero)
            {
                try { wireBytes = ReadAllFromComStream(contentMed.unionmember, expectedSize, onProgress); }
                catch (Exception ex) { pkt.Error = "stream-read:" + ex.Message; shouldRetry = true; return pkt; }
                finally { Win32Native.ReleaseStgMedium(ref contentMed); }
            }
            else
            {
                if (hr >= 0) Win32Native.ReleaseStgMedium(ref contentMed);
                contentFmt.tymed = Win32Native.TYMED_HGLOBAL;
                hr = getData(pDataObj, ref contentFmt, out contentMed);
                if (hr < 0 || contentMed.unionmember == IntPtr.Zero) { pkt.Error = string.Format("GetData_FileContents(0x{0:X8})", hr); shouldRetry = true; return pkt; }
                try
                {
                    ulong hLen = Win32Native.GlobalSize(contentMed.unionmember).ToUInt64();
                    int copyLen = expectedSize > 0 ? (int)Math.Min((ulong)expectedSize, hLen) : (int)Math.Min((ulong)MaxPacketBytes, hLen);
                    IntPtr pMem = Win32Native.GlobalLock(contentMed.unionmember);
                    if (pMem != IntPtr.Zero && copyLen > 0)
                    {
                        try { wireBytes = new byte[copyLen]; Marshal.Copy(pMem, wireBytes, 0, copyLen); }
                        finally { Win32Native.GlobalUnlock(contentMed.unionmember); }
                    }
                }
                finally { Win32Native.ReleaseStgMedium(ref contentMed); }
            }

            if (wireBytes == null || wireBytes.Length < 17) { pkt.Error = "empty-or-truncated-stream"; shouldRetry = true; return pkt; }
            string decodeErr; byte kind; bool wasComp; int rawBytes;
            List<PptFormatPayload> entries = DecodePacketAnyVersion(wireBytes, out kind, out wasComp, out rawBytes, out decodeErr);
            if (entries == null || entries.Count == 0) { pkt.Error = decodeErr ?? "decode-failed"; shouldRetry = true; return pkt; }

            sw.Stop();
            pkt.Kind = kind; pkt.WasCompressed = wasComp; pkt.CompressedBytes = wireBytes.Length;
            pkt.RawBytes = rawBytes; pkt.Entries = entries; pkt.DownloadElapsedMs = sw.ElapsedMilliseconds;
            return pkt;
        }

        private static byte[] ReadAllFromComStream(IntPtr pStream, long expectedSize, Action onProgress)
        {
            IntPtr vtable = Marshal.ReadIntPtr(pStream);
            if (!Win32Native.RewindClipboardStream(pStream, vtable)) throw new IOException("istream-rewind-failed");
            var streamRead = (Win32Native.StreamReadDelegate)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size), typeof(Win32Native.StreamReadDelegate));
            IntPtr unmanagedChunk = Marshal.AllocHGlobal(StreamReadChunkBytes);
            try
            {
                if (expectedSize > 0)
                {
                    int target = (int)expectedSize, total = 0;
                    byte[] output = new byte[target];
                    while (total < target)
                    {
                        uint got;
                        int hr = streamRead(pStream, unmanagedChunk, (uint)Math.Min(StreamReadChunkBytes, target - total), out got);
                        if (hr < 0) throw new IOException(string.Format("IStream::Read failed hr=0x{0:X8}", hr));
                        if (got == 0) break;
                        int copy = (int)Math.Min(got, (uint)(target - total));
                        Marshal.Copy(unmanagedChunk, output, total, copy);
                        total += copy;
                        if (onProgress != null) onProgress();
                    }
                    if (total != target) throw new IOException(string.Format("IStream::Read short({0}/{1})", total, target));
                    return output;
                }
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] managedChunk = new byte[StreamReadChunkBytes];
                    while (ms.Length < MaxPacketBytes)
                    {
                        uint got;
                        int hr = streamRead(pStream, unmanagedChunk, (uint)StreamReadChunkBytes, out got);
                        if (hr < 0) throw new IOException(string.Format("IStream::Read failed hr=0x{0:X8}", hr));
                        if (got == 0) break;
                        int copy = (int)Math.Min(got, (uint)StreamReadChunkBytes);
                        Marshal.Copy(unmanagedChunk, managedChunk, 0, copy);
                        ms.Write(managedChunk, 0, copy);
                        if (onProgress != null) onProgress();
                    }
                    return ms.ToArray();
                }
            }
            finally { Marshal.FreeHGlobal(unmanagedChunk); }
        }

        private static byte[] EncodePacketV2(byte kind, List<PptFormatPayload> entries, out bool usedCompression)
        {
            usedCompression = false;
            const int headerLen = 18;
            int maxLen = 0, estLen = 4;
            bool primaryIsZip = false;
            for (int i = 0; i < entries.Count; i++)
            {
                byte[] d = entries[i].Data;
                int overhead = 6 + Encoding.UTF8.GetByteCount(entries[i].FormatName);
                if (d.Length > MaxPacketBytes - estLen - overhead) return null;
                estLen += overhead + d.Length;
                if (d.Length > maxLen) { maxLen = d.Length; primaryIsZip = d.Length >= 4 && d[0] == 0x50 && d[1] == 0x4B && d[2] == 0x03 && d[3] == 0x04; }
            }

            if (primaryIsZip && estLen > MaxPacketBytes - headerLen) return null;
            // Reserve the header up front so ZIP slide packages need only one payload buffer.
            byte[] packet = new byte[headerLen + estLen];
            using (MemoryStream innerMs = new MemoryStream(packet, headerLen, estLen, true))
            using (BinaryWriter bw = new BinaryWriter(innerMs, Encoding.UTF8))
            {
                bw.Write(entries.Count);
                for (int i = 0; i < entries.Count; i++)
                {
                    byte[] nb = Encoding.UTF8.GetBytes(entries[i].FormatName);
                    bw.Write((ushort)nb.Length); bw.Write(nb);
                    bw.Write(entries[i].Data.Length); bw.Write(entries[i].Data);
                }
            }

            uint crc = ComputeCrc32(packet, headerLen, estLen);
            if (!primaryIsZip && estLen >= 512)
            {
                using (MemoryStream compMs = new MemoryStream(estLen))
                {
                    using (DeflateStream ds = new DeflateStream(compMs, CompressionLevel.Fastest, true))
                        ds.Write(packet, headerLen, estLen);
                    if (compMs.Length < (estLen * 9L) / 10L)
                    {
                        packet = new byte[headerLen + (int)compMs.Length];
                        Buffer.BlockCopy(compMs.GetBuffer(), 0, packet, headerLen, (int)compMs.Length);
                        usedCompression = true;
                    }
                }
            }
            if (packet.Length > MaxPacketBytes) return null;
            Buffer.BlockCopy(MagicV2, 0, packet, 0, 8);
            packet[8] = kind; packet[9] = usedCompression ? FlagDeflate : FlagRawUncompressed;
            Win32Native.WriteUInt32LE(packet, 10, (uint)estLen);
            Win32Native.WriteUInt32LE(packet, 14, crc);
            return packet;
        }

        private static List<PptFormatPayload> DecodePacketAnyVersion(byte[] packet, out byte kind, out bool wasCompressed, out int rawLen, out string error)
        {
            kind = 0; wasCompressed = false; rawLen = 0; error = null;
            if (packet == null || packet.Length < 17) { error = "packet-too-short"; return null; }
            bool isV2 = BytesPrefixEqual(packet, MagicV2), isV1 = !isV2 && BytesPrefixEqual(packet, MagicV1);
            if (!isV2 && !isV1) { error = "bad-magic"; return null; }
            if (isV2 && packet.Length < 18) { error = "v2-too-short"; return null; }

            kind = packet[8];
            byte flags = isV2 ? packet[9] : FlagDeflate;
            int headerLen = isV2 ? 18 : 17;
            int expectedRawLen = Win32Native.ReadInt32LE(packet, isV2 ? 10 : 9);
            uint expectedCrc = Win32Native.ReadUInt32LE(packet, isV2 ? 14 : 13);
            if (expectedRawLen < 4 || expectedRawLen > MaxPacketBytes) { error = "bad-raw-len:" + expectedRawLen; return null; }

            byte[] rawInner;
            int offset = 0;
            if (flags == FlagRawUncompressed)
            {
                if (packet.Length - headerLen < expectedRawLen) { error = "raw-short"; return null; }
                rawInner = packet;
                offset = headerLen;
            }
            else if (flags == FlagDeflate)
            {
                wasCompressed = true;
                rawInner = new byte[expectedRawLen];
                try
                {
                    using (MemoryStream compMs = new MemoryStream(packet, headerLen, packet.Length - headerLen, false))
                    using (DeflateStream ds = new DeflateStream(compMs, CompressionMode.Decompress))
                    {
                        int off = 0;
                        while (off < expectedRawLen) { int n = ds.Read(rawInner, off, expectedRawLen - off); if (n <= 0) break; off += n; }
                        if (off != expectedRawLen) { error = "inflate-short"; return null; }
                    }
                }
                catch (InvalidDataException) { error = "bad-deflate"; return null; }
            }
            else { error = "unknown-flags:" + flags; return null; }

            if (ComputeCrc32(rawInner, offset, expectedRawLen) != expectedCrc) { error = "crc-mismatch"; return null; }
            rawLen = expectedRawLen;

            using (MemoryStream ms = new MemoryStream(rawInner, offset, expectedRawLen, false))
            using (BinaryReader br = new BinaryReader(ms, Encoding.UTF8))
            {
                int count = br.ReadInt32();
                if (count <= 0 || count > 64) { error = "bad-entry-count"; return null; }
                List<PptFormatPayload> list = new List<PptFormatPayload>(count);
                for (int i = 0; i < count; i++)
                {
                    if (ms.Length - ms.Position < 6) { error = "short-entry-header"; return null; }
                    ushort nl = br.ReadUInt16();
                    if (nl == 0 || nl > 512 || nl > ms.Length - ms.Position - 4) { error = "bad-name-len"; return null; }
                    string name = Encoding.UTF8.GetString(br.ReadBytes(nl));
                    int dl = br.ReadInt32();
                    if (dl <= 0 || dl > MaxPacketBytes || ms.Position + dl > ms.Length) { error = "bad-data-len"; return null; }
                    list.Add(new PptFormatPayload { FormatName = name, Data = br.ReadBytes(dl) });
                }
                return list;
            }
        }

        public static byte[] BuildFileGroupDescriptorW(string fileName, long fileSize)
        {
            return RemoteFilePasteBridge.BuildFileGroupDescriptorW(new RemoteVirtualFileDescriptor[]
            {
                new RemoteVirtualFileDescriptor { Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE, FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL, HasFileSize = true, ExpectedSize = fileSize, RawFileName = fileName ?? "" }
            });
        }

        private static bool ContainsAny(List<uint> list, uint[] targets)
        {
            for (int i = 0; i < targets.Length; i++) if (list.Contains(targets[i])) return true;
            return false;
        }

        private static bool BytesPrefixEqual(byte[] data, byte[] prefix)
        {
            if (data == null || prefix == null || data.Length < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++) if (data[i] != prefix[i]) return false;
            return true;
        }

        internal static uint UpdateCrc32(uint crc, byte[] data, int offset, int count)
        {
            int i = offset, len = offset + count;
            while (i + 4 <= len)
            {
                crc ^= (uint)(data[i] | (data[i + 1] << 8) | (data[i + 2] << 16) | (data[i + 3] << 24));
                crc = CrcT3[crc & 0xFF] ^ CrcT2[(crc >> 8) & 0xFF] ^ CrcT1[(crc >> 16) & 0xFF] ^ CrcT0[crc >> 24];
                i += 4;
            }
            while (i < len) crc = (crc >> 8) ^ CrcT0[(crc ^ data[i++]) & 0xFF];
            return crc;
        }

        internal static uint ComputeCrc32(byte[] data, int offset = 0, int count = -1)
        {
            int len = count < 0 ? (data.Length - offset) : count;
            return ~UpdateCrc32(0xFFFFFFFFu, data, offset, len);
        }
    }
}
