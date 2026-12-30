#if SNAPDECK_TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TableClipImg
{
    internal static partial class SnapDeckSelfTests
    {
        private static byte[] CreateDeterministicValidZipExactSize(string entryName, string tag, int targetTotalBytes)
        {
            // Build an uncompressed (Store) ZIP so payload length directly determines exact byte size (e.g., 65677B)
            byte[] probe = BuildStoreZipBytes(entryName, Encoding.UTF8.GetBytes(tag));
            int overhead = probe.Length - Encoding.UTF8.GetByteCount(tag);
            int payloadLen = Math.Max(Encoding.UTF8.GetByteCount(tag), targetTotalBytes - overhead);
            byte[] zipBytes = BuildTaggedZipWithPayloadLen(entryName, tag, payloadLen);
            if (zipBytes.Length != targetTotalBytes)
            {
                payloadLen -= (zipBytes.Length - targetTotalBytes);
                zipBytes = BuildTaggedZipWithPayloadLen(entryName, tag, payloadLen);
            }
            if (zipBytes.Length != targetTotalBytes)
                throw new InvalidOperationException(string.Format("Zip size mismatch: got {0}, expected {1}", zipBytes.Length, targetTotalBytes));
            return zipBytes;
        }

        private static byte[] BuildTaggedZipWithPayloadLen(string entryName, string tag, int payloadLen)
        {
            byte[] payload = new byte[payloadLen];
            byte[] tagBytes = Encoding.UTF8.GetBytes(tag);
            Buffer.BlockCopy(tagBytes, 0, payload, 0, Math.Min(tagBytes.Length, payload.Length));
            byte fill = (byte)(tag.Length > 0 ? (0x41 + (tag[0] % 26)) : 0x58);
            for (int i = tagBytes.Length; i < payload.Length; i++) payload[i] = (byte)((fill + (i % 13)) & 0x7F);
            return BuildStoreZipBytes(entryName, payload);
        }

        private static byte[] BuildStoreZipBytes(string entryName, byte[] payload)
        {
            using (var ms = new MemoryStream())
            {
                using (var za = new ZipArchive(ms, ZipArchiveMode.Create, true, Encoding.UTF8))
                {
                    ZipArchiveEntry entry = za.CreateEntry(entryName, CompressionLevel.NoCompression);
                    entry.LastWriteTime = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
                    using (Stream s = entry.Open()) s.Write(payload, 0, payload.Length);
                }
                return ms.ToArray();
            }
        }

        private static bool VerifyValidZipAndReadPrefix(string zipPath, string entryName, string expectedPrefix)
        {
            try
            {
                using (var za = ZipFile.OpenRead(zipPath))
                {
                    ZipArchiveEntry entry = za.GetEntry(entryName);
                    if (entry == null) return false;
                    using (var sr = new StreamReader(entry.Open(), Encoding.UTF8))
                    {
                        char[] head = new char[expectedPrefix.Length];
                        int got = sr.ReadBlock(head, 0, head.Length);
                        return got == expectedPrefix.Length && new string(head) == expectedPrefix;
                    }
                }
            }
            catch { return false; }
        }

        private sealed class FailingMockStream : System.Runtime.InteropServices.ComTypes.IStream
        {
            private readonly int _failHr;
            public FailingMockStream(int failHr) { _failHr = failHr; }
            public void Read(byte[] pv, int cb, IntPtr pcbRead) { throw new System.Runtime.InteropServices.COMException("ReadFault", _failHr); }
            public void Write(byte[] pv, int cb, IntPtr pcbWritten) { throw new NotSupportedException(); }
            public void Seek(long d, int o, IntPtr p) { if (p != IntPtr.Zero) System.Runtime.InteropServices.Marshal.WriteInt64(p, 0); }
            public void SetSize(long s) { throw new NotSupportedException(); }
            public void CopyTo(System.Runtime.InteropServices.ComTypes.IStream s, long cb, IntPtr r, IntPtr w) { throw new NotSupportedException(); }
            public void Commit(int f) { }
            public void Revert() { }
            public void LockRegion(long a, long b, int c) { }
            public void UnlockRegion(long a, long b, int c) { }
            public void Stat(out System.Runtime.InteropServices.ComTypes.STATSTG st, int f) { st = new System.Runtime.InteropServices.ComTypes.STATSTG { cbSize = 0, type = 2 }; }
            public void Clone(out System.Runtime.InteropServices.ComTypes.IStream s) { s = new FailingMockStream(_failHr); }
        }

        private sealed class OleIndexProbeDataObject : System.Runtime.InteropServices.ComTypes.IDataObject
        {
            private readonly RemoteVirtualFileDescriptor _desc;
            private readonly int _hIndex;
            private readonly byte[] _hBytes;
            private readonly int _hPad;
            private readonly int _sIndex;
            private readonly byte[] _sBytes;
            private readonly System.Runtime.InteropServices.ComTypes.TYMED _advTymed;
            private readonly int? _streamErrorLindex;
            private readonly int _streamErrorHr;
            private readonly int _streamReadFailHr;

            public OleIndexProbeDataObject(
                RemoteVirtualFileDescriptor desc, int hIndex, byte[] hBytes, int hPad,
                int sIndex, byte[] sBytes, System.Runtime.InteropServices.ComTypes.TYMED advTymed,
                int? streamErrorLindex = null, int streamErrorHr = 0, int streamReadFailHr = 0)
            {
                _desc = desc; _hIndex = hIndex; _hBytes = hBytes; _hPad = hPad;
                _sIndex = sIndex; _sBytes = sBytes; _advTymed = advTymed;
                _streamErrorLindex = streamErrorLindex; _streamErrorHr = streamErrorHr; _streamReadFailHr = streamReadFailHr;
            }

            public void GetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC format, out System.Runtime.InteropServices.ComTypes.STGMEDIUM medium)
            {
                uint cf = (uint)(ushort)format.cfFormat;
                medium = new System.Runtime.InteropServices.ComTypes.STGMEDIUM();
                if (cf == PptClipboardBridge.CF_FILEDESCRIPTORW)
                {
                    if ((format.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL) == 0)
                        throw new System.Runtime.InteropServices.COMException("DV_E_TYMED", unchecked((int)0x80040069));
                    byte[] fgd = RemoteFilePasteBridge.BuildFileGroupDescriptorW(new List<RemoteVirtualFileDescriptor> { _desc });
                    IntPtr hMem = GlobalAlloc(0x0042, (UIntPtr)fgd.Length);
                    IntPtr ptr = GlobalLock(hMem);
                    System.Runtime.InteropServices.Marshal.Copy(fgd, 0, ptr, fgd.Length);
                    GlobalUnlock(hMem);
                    medium.tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL;
                    medium.unionmember = hMem;
                    return;
                }
                if (cf != PptClipboardBridge.CF_FILECONTENTS)
                    throw new System.Runtime.InteropServices.COMException("DV_E_FORMATETC", unchecked((int)0x80040064));

                if (_streamErrorLindex.HasValue && format.lindex == _streamErrorLindex.Value &&
                    format.tymed == System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM)
                    throw new System.Runtime.InteropServices.COMException("InjectedError", _streamErrorHr);

                bool hasH = _hIndex == format.lindex && _hBytes != null;
                bool hasS = _sIndex == format.lindex && _sBytes != null;
                if (!hasH && !hasS)
                    throw new System.Runtime.InteropServices.COMException("DV_E_LINDEX", unchecked((int)0x80040068));

                bool wantH = (format.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL) != 0;
                bool wantS = (format.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM) != 0;

                if (hasH && wantH)
                {
                    int allocLen = _hBytes.Length + Math.Max(0, _hPad);
                    IntPtr hMem = GlobalAlloc(0x0042, (UIntPtr)Math.Max(1, allocLen));
                    IntPtr ptr = GlobalLock(hMem);
                    if (_hBytes.Length > 0) System.Runtime.InteropServices.Marshal.Copy(_hBytes, 0, ptr, _hBytes.Length);
                    if (_hPad > 0)
                    {
                        byte[] pad = new byte[_hPad];
                        for (int k = 0; k < pad.Length; k++) pad[k] = 0xCC;
                        System.Runtime.InteropServices.Marshal.Copy(pad, 0, new IntPtr(ptr.ToInt64() + _hBytes.Length), pad.Length);
                    }
                    GlobalUnlock(hMem);
                    medium.tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL;
                    medium.unionmember = hMem;
                    return;
                }
                if (hasS && wantS)
                {
                    System.Runtime.InteropServices.ComTypes.IStream stm = _streamReadFailHr < 0
                        ? (System.Runtime.InteropServices.ComTypes.IStream)new FailingMockStream(_streamReadFailHr)
                        : new MockStreamingSource(_sBytes, 0, 16384, null);
                    medium.tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM;
                    medium.unionmember = System.Runtime.InteropServices.Marshal.GetComInterfaceForObject(
                        stm, typeof(System.Runtime.InteropServices.ComTypes.IStream));
                    return;
                }
                throw new System.Runtime.InteropServices.COMException("DV_E_TYMED", unchecked((int)0x80040069));
            }

            public int QueryGetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC format)
            {
                uint cf = (uint)(ushort)format.cfFormat;
                if (cf == PptClipboardBridge.CF_FILEDESCRIPTORW || cf == PptClipboardBridge.CF_FILECONTENTS) return 0;
                return unchecked((int)0x80040064);
            }

            public System.Runtime.InteropServices.ComTypes.IEnumFORMATETC EnumFormatEtc(System.Runtime.InteropServices.ComTypes.DATADIR direction)
            {
                if (direction != System.Runtime.InteropServices.ComTypes.DATADIR.DATADIR_GET) throw new NotImplementedException();
                var fmts = new System.Runtime.InteropServices.ComTypes.FORMATETC[2];
                fmts[0].cfFormat = unchecked((short)(ushort)PptClipboardBridge.CF_FILEDESCRIPTORW);
                fmts[0].dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT;
                fmts[0].lindex = -1;
                fmts[0].tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL;

                fmts[1].cfFormat = unchecked((short)(ushort)PptClipboardBridge.CF_FILECONTENTS);
                fmts[1].dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT;
                fmts[1].lindex = -1;
                fmts[1].tymed = _advTymed;

                System.Runtime.InteropServices.ComTypes.IEnumFORMATETC e;
                int hr = SHCreateStdEnumFmtEtc(2, fmts, out e);
                if (hr < 0) System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(hr);
                return e;
            }

            public void GetDataHere(ref System.Runtime.InteropServices.ComTypes.FORMATETC f, ref System.Runtime.InteropServices.ComTypes.STGMEDIUM m) { throw new NotImplementedException(); }
            public int GetCanonicalFormatEtc(ref System.Runtime.InteropServices.ComTypes.FORMATETC i, out System.Runtime.InteropServices.ComTypes.FORMATETC o) { o = i; return unchecked((int)0x00040130); }
            public void SetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC i, ref System.Runtime.InteropServices.ComTypes.STGMEDIUM m, bool r) { throw new NotImplementedException(); }
            public int DAdvise(ref System.Runtime.InteropServices.ComTypes.FORMATETC p, System.Runtime.InteropServices.ComTypes.ADVF a, System.Runtime.InteropServices.ComTypes.IAdviseSink s, out int c) { c = 0; return unchecked((int)0x80040003); }
            public void DUnadvise(int c) { }
            public int EnumDAdvise(out System.Runtime.InteropServices.ComTypes.IEnumSTATDATA e) { e = null; return unchecked((int)0x80040003); }
        }

        private static int RunV3314ArchiveFileCopyTest(string reportPath)
        {
            int exitCode = 1;
            Form pumpForm = new Form();
            pumpForm.FormBorderStyle = FormBorderStyle.None;
            pumpForm.ShowInTaskbar = false;
            pumpForm.Size = new Size(1, 1);
            pumpForm.Location = new Point(-32000, -32000);
            pumpForm.Opacity = 0.01;

            pumpForm.Shown += async delegate
            {
                var failures = new List<string>();
                var details = new List<string>();
                List<ClipboardEntry> fullBackup = null;
                string tempRoot = Path.Combine(Path.GetTempPath(), "snapdeck_v3314_file_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                string testDropRoot = Path.Combine(tempRoot, "Drop");
                Directory.CreateDirectory(testDropRoot);

                try
                {
                    IntPtr hwnd = pumpForm.Handle;
                    try { fullBackup = CaptureFullClipboardBackup(hwnd); } catch { }
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();

                    // Build two valid, unzippable ZIP files with the EXACT SAME filename and EXACT SAME 65677-byte size,
                    // but different contents (A vs B) -> reproduces GPT项目总管's exact Defect #1 & #2 corpus!
                    const int ExactZipSize = 65677;
                    byte[] zipABytes = CreateDeterministicValidZipExactSize("report.txt", "ZIP_PAYLOAD_A_2026_", ExactZipSize);
                    byte[] zipBBytes = CreateDeterministicValidZipExactSize("report.txt", "ZIP_PAYLOAD_B_2026_", ExactZipSize);
                    string shaA = ComputeSha256Hex(zipABytes);
                    string shaB = ComputeSha256Hex(zipBBytes);
                    if (zipABytes.Length != ExactZipSize || zipBBytes.Length != ExactZipSize || shaA == shaB)
                        failures.Add("FAIL_0_ZipCorpusPrepInvalid");

                    // Build .7z (valid 7z header) & .rar (valid RAR5 header) & ordinary Chinese .docx bytes
                    var rng = new Random(20261225);
                    byte[] sevenZBytes = new byte[18432];
                    rng.NextBytes(sevenZBytes);
                    byte[] sevenZMagic = { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C };
                    Buffer.BlockCopy(sevenZMagic, 0, sevenZBytes, 0, sevenZMagic.Length);
                    string sha7z = ComputeSha256Hex(sevenZBytes);

                    byte[] rarBytes = new byte[22528];
                    rng.NextBytes(rarBytes);
                    byte[] rar5Magic = { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00 };
                    Buffer.BlockCopy(rar5Magic, 0, rarBytes, 0, rar5Magic.Length);
                    string shaRar = ComputeSha256Hex(rarBytes);

                    byte[] txtBytes = Encoding.UTF8.GetBytes("SnapDeck 普通文件完整性校验_2026\r\n第二行中文内容");
                    string shaTxt = ComputeSha256Hex(txtBytes);

                    // =========================================================================
                    // SUB 1: Multi-archive (.zip/.7z/.rar) + Ordinary File Integrity + Locked .zip Shadow + Inside-ZIP Virtual File
                    // =========================================================================
                    int sub1Start = failures.Count;
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(true);
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();

                    var multiSpecs = new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE | RemoteFilePasteBridge.FD_WRITESTIME,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true, ExpectedSize = zipABytes.Length,
                                HasWriteTime = true, WriteTimeUtc = new DateTime(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc),
                                RawFileName = "项目归档 (中文).zip"
                            },
                            Bytes = zipABytes, UseHGlobal = false, StreamMaxChunk = 16384
                        },
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true, ExpectedSize = sevenZBytes.Length,
                                RawFileName = "备份包_v2.7z"
                            },
                            Bytes = sevenZBytes, UseHGlobal = true, HGlobalExtraPaddingBytes = 48
                        },
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true, ExpectedSize = rarBytes.Length,
                                RawFileName = "客户资料.rar"
                            },
                            Bytes = rarBytes, UseHGlobal = false, StreamMaxChunk = 8192
                        },
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true, ExpectedSize = txtBytes.Length,
                                RawFileName = "说明文档.txt"
                            },
                            Bytes = txtBytes, UseHGlobal = true, HGlobalExtraPaddingBytes = 16
                        }
                    };
                    var multiObj = new MockMultiFileDataObject(multiSpecs);
                    OleSetClipboardWithRetry(multiObj);
                    uint seqSub1 = NativeClipboard.GetClipboardSequenceNumber();
                    RemoteVirtualFileDispatchResult dMulti = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 10000, 5000, testDropRoot);
                    if (dMulti == null || dMulti.Kind != RemoteVirtualFileKind.MaterializedFiles ||
                        dMulti.FileResult == null || dMulti.FileResult.LocalFilePaths.Count != 4)
                    {
                        failures.Add("FAIL_1A_MultiArchiveMaterializeFailed:" + (dMulti != null ? dMulti.Kind + "/" + dMulti.Error : "null"));
                    }
                    else
                    {
                        var paths = dMulti.FileResult.LocalFilePaths;
                        if (ComputeFileSha256Hex(paths[0]) != shaA || !VerifyValidZipAndReadPrefix(paths[0], "report.txt", "ZIP_PAYLOAD_A_2026_"))
                            failures.Add("FAIL_1B_ZipIntegrityOrUnzipFailed");
                        if (ComputeFileSha256Hex(paths[1]) != sha7z || new FileInfo(paths[1]).Length != sevenZBytes.Length)
                            failures.Add("FAIL_1C_7zIntegrityFailed");
                        if (ComputeFileSha256Hex(paths[2]) != shaRar || new FileInfo(paths[2]).Length != rarBytes.Length)
                            failures.Add("FAIL_1D_RarIntegrityFailed");
                        if (ComputeFileSha256Hex(paths[3]) != shaTxt || new FileInfo(paths[3]).Length != txtBytes.Length)
                            failures.Add("FAIL_1E_OrdinaryTxtIntegrityFailed");
                        if (dMulti.FileResult.Descriptors[0].HasWriteTime != true ||
                            dMulti.FileResult.Descriptors[0].WriteTimeUtc != new DateTime(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc))
                            failures.Add("FAIL_1F_WriteTimeRoundtripBroken");
                    }

                    // 1G: Locked .zip shadow snapshot preserves exact SHA-256 & unzippability
                    RemoteFilePasteBridge.SetCloudPcTransferSessionOverrideForTest(true);
                    string lockedZipPath = Path.Combine(tempRoot, "占用中的归档.zip");
                    File.WriteAllBytes(lockedZipPath, zipABytes);
                    using (var archiverLock = new FileStream(lockedZipPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                    {
                        LockedShadowResult lsr = RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(
                            new string[] { lockedZipPath }, RemoteFilePasteBridge.DROPEFFECT_COPY, null, testDropRoot);
                        if (lsr == null || !lsr.Created || lsr.FinalPaths.Count != 1 ||
                            ComputeFileSha256Hex(lsr.FinalPaths[0]) != shaA ||
                            !VerifyValidZipAndReadPrefix(lsr.FinalPaths[0], "report.txt", "ZIP_PAYLOAD_A_2026_"))
                            failures.Add("FAIL_1G_LockedZipShadowCorrupted");
                    }

                    // 1H: Inside-ZIP nested subpath ("sub\\inner.txt") cleanly skipped with 0 FileContents reads (preserving Explorer native paste)
                    var nestedZipEntry = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true, ExpectedSize = txtBytes.Length,
                                RawFileName = @"sub\inner.txt"
                            },
                            Bytes = txtBytes
                        }
                    });
                    OleSetClipboardWithRetry(nestedZipEntry);
                    RemoteVirtualFileDispatchResult dNested = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (dNested == null || dNested.Kind != RemoteVirtualFileKind.Skipped ||
                        dNested.FileResult.SkipReason != "subdirectory-or-traversal" || nestedZipEntry.FileContentsRequestCount != 0)
                        failures.Add("FAIL_1H_InsideZipSubpathNotSkippedSafely");

                    if (failures.Count == sub1Start)
                        details.Add(string.Format("SUB1_OK zip={0}B(unzip=OK) 7z={1}B rar={2}B txt={3}B lockedZipShadow=OK insideZipSubpath=blocked",
                            zipABytes.Length, sevenZBytes.Length, rarBytes.Length, txtBytes.Length));
                    else
                        details.Add("SUB1_FAIL count=" + (failures.Count - sub1Start));

                    // =========================================================================
                    // SUB 2: Defect #1 — Same-name, same-65677B valid ZIP A vs B:
                    //        2A: HOST-LOCAL-RECOVER delivers NEW B (not stale A!), while true bounce A recovers local A!
                    //        2B: recent-materialized-dedup delivers NEW B after A, while TRUE ECHO of B is still suppressed!
                    //        2C: local-outgoing-echo delivers NEW B, while TRUE ECHO of A is still suppressed!
                    // =========================================================================
                    int sub2Start = failures.Count;
                    string dirA = Path.Combine(tempRoot, "LocalA");
                    Directory.CreateDirectory(dirA);
                    string localZipA = Path.Combine(dirA, "pkg.zip");
                    File.WriteAllBytes(localZipA, zipABytes);

                    // 2A: Local Host copies A locally -> within 1s receives B (same name "pkg.zip", same 65677B, NO FD_WRITESTIME!)
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(false);
                    DateTime t0 = DateTime.UtcNow;
                    RemoteFilePasteBridge.RecordLocalOutgoingPathsForTest(new string[] { localZipA }, t0);

                    var descBNoTime = new RemoteVirtualFileDescriptor
                    {
                        Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                        FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                        HasFileSize = true, ExpectedSize = ExactZipSize,
                        RawFileName = "pkg.zip"
                    };
                    var descBDiffTime = new RemoteVirtualFileDescriptor
                    {
                        Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE | RemoteFilePasteBridge.FD_WRITESTIME,
                        FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                        HasFileSize = true, ExpectedSize = ExactZipSize,
                        HasWriteTime = true, WriteTimeUtc = File.GetLastWriteTimeUtc(localZipA).AddSeconds(5),
                        RawFileName = "pkg.zip"
                    };
                    // With different FD_WRITESTIME, TryMatchRecentOutgoingLocalPaths immediately rejects B at descriptor stage!
                    if (RemoteFilePasteBridge.TryMatchRecentOutgoingLocalPaths(new[] { descBDiffTime }, t0.AddSeconds(1)) != null)
                        failures.Add("FAIL_2A0_DiffWriteTimeBounceNotRejectedAtDescriptorStage");

                    // Even WITHOUT FD_WRITESTIME, candidate bounce MUST be content-verified on STA -> delivers NEW B (shaB), NOT stale A!
                    var bounceCand = RemoteFilePasteBridge.TryMatchRecentOutgoingLocalPaths(new[] { descBNoTime }, t0.AddSeconds(1));
                    var objB = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec { Descriptor = descBNoTime, Bytes = zipBBytes, StreamMaxChunk = 16384 }
                    });
                    OleSetClipboardWithRetry(objB);
                    RemoteVirtualFileDispatchResult dHostB = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 10000, 5000, testDropRoot, true, true, false, false, bounceCand);
                    if (dHostB == null || dHostB.Kind != RemoteVirtualFileKind.MaterializedFiles ||
                        dHostB.FileResult == null || dHostB.FileResult.LocalFilePaths.Count != 1 ||
                        dHostB.FileResult.RecoveredFromLocalBounce || objB.FileContentsRequestCount == 0)
                    {
                        failures.Add("FAIL_2A1_HostLocalRecoverWronglySwallowedB(" + (dHostB != null ? dHostB.Kind + "/" + dHostB.Error : "null") + ")");
                    }
                    else
                    {
                        string gotPath = dHostB.FileResult.LocalFilePaths[0];
                        string gotSha = ComputeFileSha256Hex(gotPath);
                        if (gotSha != shaB || !VerifyValidZipAndReadPrefix(gotPath, "report.txt", "ZIP_PAYLOAD_B_2026_"))
                            failures.Add("FAIL_2A2_HostDeliveredStaleAInsteadOfB(sha=" + gotSha + ")");
                    }

                    // 2A3: True bounce of A (exact same content shaA) -> DOES recover localZipA and deletes temp batch!
                    var objTrueBounceA = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec { Descriptor = descBNoTime, Bytes = zipABytes, StreamMaxChunk = 16384 }
                    });
                    OleSetClipboardWithRetry(objTrueBounceA);
                    int dropDirsBeforeBounce = Directory.GetDirectories(testDropRoot).Length;
                    RemoteVirtualFileDispatchResult dHostTrueA = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 10000, 5000, testDropRoot, true, true, false, false, bounceCand);
                    int dropDirsAfterBounce = Directory.GetDirectories(testDropRoot).Length;
                    if (dHostTrueA == null || dHostTrueA.Kind != RemoteVirtualFileKind.MaterializedFiles ||
                        dHostTrueA.FileResult == null || !dHostTrueA.FileResult.RecoveredFromLocalBounce ||
                        dHostTrueA.FileResult.LocalFilePaths.Count != 1 ||
                        !string.Equals(dHostTrueA.FileResult.LocalFilePaths[0], localZipA, StringComparison.OrdinalIgnoreCase) ||
                        dropDirsAfterBounce != dropDirsBeforeBounce)
                    {
                        failures.Add("FAIL_2A3_TrueBounceADidNotRecoverLocalPathCleanly");
                    }

                    // 2B: Consecutive receive A -> B (same name "pkg.zip", same 65677B, different content) -> B MUST succeed!
                    //     Then true echo B -> B (same content shaB) within 8s -> MUST be suppressed as recent-materialized-dedup!
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(true);
                    var objRecvA = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec { Descriptor = descBNoTime, Bytes = zipABytes, StreamMaxChunk = 16384 }
                    });
                    OleSetClipboardWithRetry(objRecvA);
                    RemoteVirtualFileDispatchResult dRecvA = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 10000, 5000, testDropRoot);
                    if (dRecvA == null || dRecvA.Kind != RemoteVirtualFileKind.MaterializedFiles || dRecvA.FileResult.ActualFileSha256s[0] != shaA)
                        failures.Add("FAIL_2B1_FirstReceiveAFailed");
                    else
                        RemoteFilePasteBridge.RecordMaterializedRemoteFiles(dRecvA.FileResult.Descriptors, dRecvA.FileResult.ActualFileSizes, dRecvA.FileResult.ActualFileSha256s);

                    // Immediately receive B (same name, same 65677B, different content shaB) -> MUST NOT be swallowed!
                    var objRecvB = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec { Descriptor = descBNoTime, Bytes = zipBBytes, StreamMaxChunk = 16384 }
                    });
                    OleSetClipboardWithRetry(objRecvB);
                    RemoteVirtualFileDispatchResult dRecvB = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 10000, 5000, testDropRoot);
                    if (dRecvB == null || dRecvB.Kind != RemoteVirtualFileKind.MaterializedFiles ||
                        dRecvB.FileResult == null || dRecvB.FileResult.LocalFilePaths.Count != 1 ||
                        ComputeFileSha256Hex(dRecvB.FileResult.LocalFilePaths[0]) != shaB ||
                        !VerifyValidZipAndReadPrefix(dRecvB.FileResult.LocalFilePaths[0], "report.txt", "ZIP_PAYLOAD_B_2026_"))
                    {
                        failures.Add("FAIL_2B2_ConsecutiveSameSizeBWasSwallowed(" + (dRecvB != null ? dRecvB.Kind + "/" + (dRecvB.FileResult != null ? dRecvB.FileResult.SkipReason : dRecvB.Error) : "null") + ")");
                    }
                    else
                    {
                        RemoteFilePasteBridge.RecordMaterializedRemoteFiles(dRecvB.FileResult.Descriptors, dRecvB.FileResult.ActualFileSizes, dRecvB.FileResult.ActualFileSha256s);
                    }

                    // Immediately replay TRUE ECHO of B (same shaB!) -> MUST be suppressed as recent-materialized-dedup & temp cleaned!
                    int dropDirsBeforeEcho = Directory.GetDirectories(testDropRoot).Length;
                    var objEchoB = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec { Descriptor = descBNoTime, Bytes = zipBBytes, StreamMaxChunk = 16384 }
                    });
                    OleSetClipboardWithRetry(objEchoB);
                    RemoteVirtualFileDispatchResult dEchoB = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 10000, 5000, testDropRoot);
                    int dropDirsAfterEcho = Directory.GetDirectories(testDropRoot).Length;
                    if (dEchoB == null || dEchoB.Kind != RemoteVirtualFileKind.Skipped ||
                        dEchoB.FileResult == null || dEchoB.FileResult.SkipReason != "recent-materialized-dedup" ||
                        dropDirsAfterEcho != dropDirsBeforeEcho)
                    {
                        failures.Add("FAIL_2B3_TrueEchoBNotSuppressedOrLeakedDir(" + (dEchoB != null ? dEchoB.Kind + "/" + (dEchoB.FileResult != null ? dEchoB.FileResult.SkipReason : dEchoB.Error) : "null") + ")");
                    }

                    // 2C: Local outgoing A (shaA) -> Guest receives TRUE ECHO A (shaA) blocked, Guest receives NEW B (shaB) delivered!
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    RemoteFilePasteBridge.RecordLocalOutgoingPathsForTest(new string[] { localZipA }, DateTime.UtcNow);
                    int dirsBeforeOutEcho = Directory.GetDirectories(testDropRoot).Length;
                    var objOutEchoA = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec { Descriptor = descBNoTime, Bytes = zipABytes, StreamMaxChunk = 16384 }
                    });
                    OleSetClipboardWithRetry(objOutEchoA);
                    RemoteVirtualFileDispatchResult dOutEchoA = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 10000, 5000, testDropRoot, true, false, true);
                    if (dOutEchoA == null || dOutEchoA.Kind != RemoteVirtualFileKind.Skipped ||
                        dOutEchoA.FileResult.SkipReason != "local-outgoing-echo" ||
                        Directory.GetDirectories(testDropRoot).Length != dirsBeforeOutEcho)
                    {
                        failures.Add("FAIL_2C1_TrueOutgoingEchoANotBlocked");
                    }

                    var objOutNewB = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec { Descriptor = descBNoTime, Bytes = zipBBytes, StreamMaxChunk = 16384 }
                    });
                    OleSetClipboardWithRetry(objOutNewB);
                    RemoteVirtualFileDispatchResult dOutNewB = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 10000, 5000, testDropRoot, true, false, true);
                    if (dOutNewB == null || dOutNewB.Kind != RemoteVirtualFileKind.MaterializedFiles ||
                        ComputeFileSha256Hex(dOutNewB.FileResult.LocalFilePaths[0]) != shaB)
                    {
                        failures.Add("FAIL_2C2_NewFileBSuppressedByOutgoingA");
                    }
                    if (failures.Count == sub2Start)
                        details.Add(string.Format("SUB2_OK hostBounceB->shaB={0}... trueBounceA=recovered consecA->B=OK trueEchoB=suppressed outEchoA=suppressed",
                            shaB.Substring(0, 12)));
                    else
                        details.Add("SUB2_FAIL count=" + (failures.Count - sub2Start));

                    // =========================================================================
                    // SUB 3: Defect #2 — HGLOBAL Short-Read, HGLOBAL Legal Padding, IStream Overrun (+4096), IStream Short-Read,
                    //        Real ole32 lindex=0/-1, Split-Index HGLOBAL+IStream, Genuine 0x800401D3 / Read-Fault Retention
                    // =========================================================================
                    int sub3Start = failures.Count;
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(true);

                    // 3A: HGLOBAL declared 65677, actual only 61581 (-4096) -> MUST FAIL & clean up temp batch dir!
                    byte[] shortBytes = new byte[ExactZipSize - 4096];
                    Buffer.BlockCopy(zipABytes, 0, shortBytes, 0, shortBytes.Length);
                    var hShortObj = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec { Descriptor = descBNoTime, Bytes = shortBytes, UseHGlobal = true }
                    });
                    OleSetClipboardWithRetry(hShortObj);
                    int dirsBefore3A = Directory.GetDirectories(testDropRoot).Length;
                    RemoteVirtualFileDispatchResult d3A = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                    int dirsAfter3A = Directory.GetDirectories(testDropRoot).Length;
                    if (d3A == null || d3A.Kind != RemoteVirtualFileKind.Failed ||
                        string.IsNullOrEmpty(d3A.Error) || !d3A.Error.StartsWith("hglobal-truncated(61581/65677)", StringComparison.Ordinal) ||
                        dirsAfter3A != dirsBefore3A)
                    {
                        failures.Add("FAIL_3A_HGlobalShortReadNotBlockedOrLeaked(" + (d3A != null ? d3A.Kind + "/" + d3A.Error : "null") + ")");
                    }

                    // 3B: HGLOBAL declared 65677, actual 65677 + 64B legal heap alignment padding -> MUST SUCCEED exact 65677B!
                    var hPadObj = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec { Descriptor = descBNoTime, Bytes = zipABytes, UseHGlobal = true, HGlobalExtraPaddingBytes = 64 }
                    });
                    OleSetClipboardWithRetry(hPadObj);
                    RemoteVirtualFileDispatchResult d3B = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (d3B == null || d3B.Kind != RemoteVirtualFileKind.MaterializedFiles ||
                        d3B.FileResult == null || d3B.FileResult.LocalFilePaths.Count != 1 ||
                        new FileInfo(d3B.FileResult.LocalFilePaths[0]).Length != ExactZipSize ||
                        ComputeFileSha256Hex(d3B.FileResult.LocalFilePaths[0]) != shaA ||
                        !VerifyValidZipAndReadPrefix(d3B.FileResult.LocalFilePaths[0], "report.txt", "ZIP_PAYLOAD_A_2026_"))
                    {
                        failures.Add("FAIL_3B_HGlobalLegalPaddingBroken");
                    }

                    // 3C: IStream declared 65677, actual 65677 + 4096 overrun -> MUST FAIL & clean up temp batch dir!
                    byte[] overrunBytes = new byte[ExactZipSize + 4096];
                    Buffer.BlockCopy(zipABytes, 0, overrunBytes, 0, ExactZipSize);
                    var sOverObj = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec { Descriptor = descBNoTime, Bytes = overrunBytes, UseHGlobal = false, StreamMaxChunk = 16384 }
                    });
                    OleSetClipboardWithRetry(sOverObj);
                    int dirsBefore3C = Directory.GetDirectories(testDropRoot).Length;
                    RemoteVirtualFileDispatchResult d3C = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                    int dirsAfter3C = Directory.GetDirectories(testDropRoot).Length;
                    if (d3C == null || d3C.Kind != RemoteVirtualFileKind.Failed ||
                        string.IsNullOrEmpty(d3C.Error) || !d3C.Error.StartsWith("istream-overrun(", StringComparison.Ordinal) ||
                        dirsAfter3C != dirsBefore3C)
                    {
                        failures.Add("FAIL_3C_IStreamOverrunNotBlockedOrLeaked(" + (d3C != null ? d3C.Kind + "/" + d3C.Error : "null") + ")");
                    }

                    // 3D: IStream declared 65677, actual 61581 (-4096 short) -> MUST FAIL & clean up temp batch dir!
                    var sShortObj = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec { Descriptor = descBNoTime, Bytes = shortBytes, UseHGlobal = false, StreamMaxChunk = 16384 }
                    });
                    OleSetClipboardWithRetry(sShortObj);
                    int dirsBefore3D = Directory.GetDirectories(testDropRoot).Length;
                    RemoteVirtualFileDispatchResult d3D = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                    int dirsAfter3D = Directory.GetDirectories(testDropRoot).Length;
                    if (d3D == null || d3D.Kind != RemoteVirtualFileKind.Failed ||
                        string.IsNullOrEmpty(d3D.Error) || !d3D.Error.StartsWith("istream-truncated(61581/65677)", StringComparison.Ordinal) ||
                        dirsAfter3D != dirsBefore3D)
                    {
                        failures.Add("FAIL_3D_IStreamShortReadNotBlockedOrLeaked(" + (d3D != null ? d3D.Kind + "/" + d3D.Error : "null") + ")");
                    }
                    // A complete ZIP with a longer actual payload is not heap alignment slack.
                    // +8 also exercises truncation inside the end-of-central-directory record.
                    foreach (int extra in new int[] { 8, 4096 })
                    {
                        byte[] larger = CreateDeterministicValidZipExactSize("report.txt", "VALID_LONGER_", ExactZipSize + extra);
                        string validSource = Path.Combine(testDropRoot, "longer-" + extra + ".zip");
                        File.WriteAllBytes(validSource, larger);
                        if (!VerifyValidZipAndReadPrefix(validSource, "report.txt", "VALID_LONGER_") ||
                            ComputeFileSha256Hex(validSource) != ComputeSha256Hex(larger))
                            failures.Add("FAIL_3E_InvalidLargerZipFixture:" + extra);
                        var longerObj = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                        {
                            new MockVirtualFileSpec { Descriptor = descBNoTime, Bytes = larger, UseHGlobal = true }
                        });
                        OleSetClipboardWithRetry(longerObj);
                        int before = Directory.GetDirectories(testDropRoot).Length;
                        RemoteVirtualFileDispatchResult d3E = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                            false, null, null, 5000, 3000, testDropRoot);
                        if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                        if (d3E == null || d3E.Kind != RemoteVirtualFileKind.Failed || string.IsNullOrEmpty(d3E.Error) ||
                            !d3E.Error.StartsWith("hglobal-overrun(", StringComparison.Ordinal) ||
                            Directory.GetDirectories(testDropRoot).Length != before)
                            failures.Add("FAIL_3E_HGlobalLongZipNotBlockedOrLeaked:" + extra);
                    }

                    // 3F: Real ole32 HGLOBAL-only at lindex=-1 (honest EnumFormatEtc TYMED_HGLOBAL) with 64B legal padding -> exact 65677B + unzip OK
                    var obj3F = new OleIndexProbeDataObject(descBNoTime, -1, zipABytes, 64, -999, null,
                        System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL);
                    OleSetClipboardWithRetry(obj3F);
                    RemoteVirtualFileDispatchResult d3F = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                    if (d3F == null || d3F.Kind != RemoteVirtualFileKind.MaterializedFiles ||
                        d3F.FileResult == null || d3F.FileResult.LocalFilePaths.Count != 1 ||
                        new FileInfo(d3F.FileResult.LocalFilePaths[0]).Length != ExactZipSize ||
                        ComputeFileSha256Hex(d3F.FileResult.LocalFilePaths[0]) != shaA ||
                        !VerifyValidZipAndReadPrefix(d3F.FileResult.LocalFilePaths[0], "report.txt", "ZIP_PAYLOAD_A_2026_"))
                    {
                        failures.Add("FAIL_3F_HGlobalNeg1LegalPaddingBroken(" + (d3F != null ? d3F.Kind + "/" + d3F.Error : "null") + ")");
                    }
                    else d3F.FileResult.Discard();

                    // 3G: Real ole32 Split-Index HGLOBAL + IStream (0/-1 AND -1/0, both exact and +4096 overrun!)
                    // 3G1: HGLOBAL@0 (pad 16B) + exact IStream@-1 -> exact bytes with UsedDeclaredLength == false
                    var obj3G1 = new OleIndexProbeDataObject(descBNoTime, 0, zipABytes, 16, -1, zipABytes,
                        System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL | System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM);
                    OleSetClipboardWithRetry(obj3G1);
                    RemoteVirtualFileDispatchResult d3G1 = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                    if (d3G1 == null || d3G1.Kind != RemoteVirtualFileKind.MaterializedFiles ||
                        d3G1.FileResult == null || d3G1.FileResult.UsedDeclaredLength ||
                        d3G1.FileResult.LocalFilePaths.Count != 1 ||
                        ComputeFileSha256Hex(d3G1.FileResult.LocalFilePaths[0]) != shaA ||
                        !VerifyValidZipAndReadPrefix(d3G1.FileResult.LocalFilePaths[0], "report.txt", "ZIP_PAYLOAD_A_2026_"))
                    {
                        failures.Add("FAIL_3G1_SplitHGlobal0IStreamNeg1Exact(" + (d3G1 != null ? d3G1.Kind + "/" + d3G1.Error : "null") + ")");
                    }
                    else d3G1.FileResult.Discard();

                    // 3G2: HGLOBAL@0 (pad 16B) + OVERRUN IStream@-1 (+4096B) -> MUST catch istream-overrun & clean temp dir!
                    var obj3G2 = new OleIndexProbeDataObject(descBNoTime, 0, zipABytes, 16, -1, overrunBytes,
                        System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL | System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM);
                    OleSetClipboardWithRetry(obj3G2);
                    int dirsBefore3G2 = Directory.GetDirectories(testDropRoot).Length;
                    RemoteVirtualFileDispatchResult d3G2 = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                    if (d3G2 == null || d3G2.Kind != RemoteVirtualFileKind.Failed || string.IsNullOrEmpty(d3G2.Error) ||
                        !d3G2.Error.StartsWith("istream-overrun(", StringComparison.Ordinal) ||
                        Directory.GetDirectories(testDropRoot).Length != dirsBefore3G2)
                    {
                        failures.Add("FAIL_3G2_SplitHGlobal0IStreamNeg1OverrunNotBlocked(" + (d3G2 != null ? d3G2.Kind + "/" + d3G2.Error : "null") + ")");
                    }

                    // 3G3: Reverse Split HGLOBAL@-1 + exact IStream@0 -> exact bytes with UsedDeclaredLength == false
                    var obj3G3 = new OleIndexProbeDataObject(descBNoTime, -1, zipABytes, 16, 0, zipABytes,
                        System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL | System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM);
                    OleSetClipboardWithRetry(obj3G3);
                    RemoteVirtualFileDispatchResult d3G3 = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                    if (d3G3 == null || d3G3.Kind != RemoteVirtualFileKind.MaterializedFiles ||
                        d3G3.FileResult == null || d3G3.FileResult.UsedDeclaredLength ||
                        d3G3.FileResult.LocalFilePaths.Count != 1 ||
                        ComputeFileSha256Hex(d3G3.FileResult.LocalFilePaths[0]) != shaA ||
                        !VerifyValidZipAndReadPrefix(d3G3.FileResult.LocalFilePaths[0], "report.txt", "ZIP_PAYLOAD_A_2026_"))
                    {
                        failures.Add("FAIL_3G3_SplitHGlobalNeg1IStream0Exact(" + (d3G3 != null ? d3G3.Kind + "/" + d3G3.Error : "null") + ")");
                    }
                    else d3G3.FileResult.Discard();

                    // 3G4: Reverse Split HGLOBAL@-1 + OVERRUN IStream@0 (+4096B) -> MUST catch istream-overrun & clean temp dir!
                    var obj3G4 = new OleIndexProbeDataObject(descBNoTime, -1, zipABytes, 16, 0, overrunBytes,
                        System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL | System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM);
                    OleSetClipboardWithRetry(obj3G4);
                    int dirsBefore3G4 = Directory.GetDirectories(testDropRoot).Length;
                    RemoteVirtualFileDispatchResult d3G4 = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                    if (d3G4 == null || d3G4.Kind != RemoteVirtualFileKind.Failed || string.IsNullOrEmpty(d3G4.Error) ||
                        !d3G4.Error.StartsWith("istream-overrun(", StringComparison.Ordinal) ||
                        Directory.GetDirectories(testDropRoot).Length != dirsBefore3G4)
                    {
                        failures.Add("FAIL_3G4_SplitHGlobalNeg1IStream0OverrunNotBlocked(" + (d3G4 != null ? d3G4.Kind + "/" + d3G4.Error : "null") + ")");
                    }

                    // 3H1: Genuine CLIPBRD_E_BAD_DATA (0x800401D3) on matched lindex=-1 TYMED_ISTREAM MUST NOT be swallowed!
                    var obj3H1 = new OleIndexProbeDataObject(descBNoTime, -1, zipABytes, 16, -999, null,
                        System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL | System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM,
                        -1, unchecked((int)0x800401D3));
                    OleSetClipboardWithRetry(obj3H1);
                    int dirsBefore3H1 = Directory.GetDirectories(testDropRoot).Length;
                    RemoteVirtualFileDispatchResult d3H1 = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                    if (d3H1 == null || d3H1.Kind != RemoteVirtualFileKind.Failed || string.IsNullOrEmpty(d3H1.Error) ||
                        !d3H1.Error.Contains("0x800401D3") || Directory.GetDirectories(testDropRoot).Length != dirsBefore3H1)
                    {
                        failures.Add("FAIL_3H1_MatchedNeg1BadDataWasSwallowed(" + (d3H1 != null ? d3H1.Kind + "/" + d3H1.Error : "null") + ")");
                    }

                    // 3H2: Genuine IStream::Read failure (STG_E_READFAULT 0x8003001E) on matched lindex=0 MUST NOT be swallowed or downgraded!
                    var obj3H2 = new OleIndexProbeDataObject(descBNoTime, 0, zipABytes, 0, 0, zipABytes,
                        System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL | System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM,
                        null, 0, unchecked((int)0x8003001E));
                    OleSetClipboardWithRetry(obj3H2);
                    int dirsBefore3H2 = Directory.GetDirectories(testDropRoot).Length;
                    RemoteVirtualFileDispatchResult d3H2 = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot);
                    if (OpenTestClipboard(hwnd)) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
                    if (d3H2 == null || d3H2.Kind != RemoteVirtualFileKind.Failed || string.IsNullOrEmpty(d3H2.Error) ||
                        !d3H2.Error.Contains("istream-read-failed(0x8003001E)") || Directory.GetDirectories(testDropRoot).Length != dirsBefore3H2)
                    {
                        failures.Add("FAIL_3H2_StreamReadFaultWasSwallowed(" + (d3H2 != null ? d3H2.Kind + "/" + d3H2.Error : "null") + ")");
                    }

                    if (failures.Count == sub3Start)
                        details.Add("SUB3_OK hglobalShort=blocked+cleaned hglobalPad64=exact65677B istreamOverrun4096=blocked+cleaned istreamShort=blocked+cleaned hglobalLongZip8+4096=blocked+cleaned hglobalNeg1=OK splitIdx0Neg1=OK badDataAndReadFault=retained");
                    else
                        details.Add("SUB3_FAIL count=" + (failures.Count - sub3Start));

                    // =========================================================================
                    // SUB 4: Defect #3 — OpenClipboard Busy -> Conditional Bounded Retry
                    //        4A: Real Win32 OpenClipboard lock held then released -> retry delivers CF_HDROP without window switch!
                    //        4B: Sequence changed (new copy) while busy -> retry immediately cancels & deletes temp batch!
                    //        4C: Foreground leaves Weixin to explorer.exe while busy -> retry immediately cancels, deletes temp, preserves pending!
                    //        4D: Permanent busy -> stops cleanly after MaxWriteBusyRetries (4), deletes temp!
                    //        4E: Explicit Ctrl+V (OnPasteIntentInTarget) flushes dwell in Weixin, zero effect in explorer!
                    // =========================================================================
                    int sub4Start = failures.Count;
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(false);

                    // 4A: Real Win32 clipboard lock contention on secondary STA thread -> released after 1 retry tick!
                    string retryBatch4A = Path.Combine(testDropRoot, "retry_4A");
                    Directory.CreateDirectory(retryBatch4A);
                    string retryZip4A = Path.Combine(retryBatch4A, "busy_recover.zip");
                    File.WriteAllBytes(retryZip4A, zipBBytes);

                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, Encoding.Unicode.GetBytes("virtual-slot-4A\0"));
                            Win32Native.WriteMonitorExclusionShield();
                        }
                        finally { CloseClipboard(); }
                    }
                    uint seq4A = NativeClipboard.GetClipboardSequenceNumber();

                    var lockHeld = new ManualResetEventSlim(false);
                    var releaseLock = new ManualResetEventSlim(false);
                    var lockDone = new ManualResetEventSlim(false);
                    Thread lockerThread = new Thread((ThreadStart)delegate
                    {
                        Form lockForm = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, Size = new Size(1, 1), Location = new Point(-32000, -32000), Opacity = 0.01 };
                        IntPtr lh = lockForm.Handle;
                        bool locked = false;
                        for (int k = 0; k < 20; k++) { if (OpenClipboard(lh)) { locked = true; break; } Thread.Sleep(5); }
                        lockHeld.Set();
                        if (locked)
                        {
                            releaseLock.Wait(3000);
                            CloseClipboard();
                        }
                        lockForm.Dispose();
                        lockDone.Set();
                    }) { IsBackground = true };
                    lockerThread.SetApartmentState(ApartmentState.STA);
                    lockerThread.Start();
                    lockHeld.Wait(2000);

                    string liveFg4 = "Weixin.exe";
                    uint outSeq4A;
                    ClipboardWriteStatus busyStatus = RemoteFilePasteBridge.WriteDropFilesToClipboardWithStatus(
                        hwnd, new string[] { retryZip4A }, seq4A, out outSeq4A,
                        delegate { return RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(liveFg4); });

                    using (var retryTimer = new System.Windows.Forms.Timer())
                    {
                        bool succeeded4A = false, aborted4A = false;
                        LocalHostRemoteFileCoordinator coord4 = null;
                        retryTimer.Tick += delegate { if (coord4 != null) coord4.OnBusyWriteRetryTick(); };
                        coord4 = new LocalHostRemoteFileCoordinator(
                            delegate { return true; }, delegate { return true; }, delegate { return false; },
                            NativeClipboard.GetClipboardSequenceNumber, delegate { return true; }, delegate { return liveFg4; },
                            null, null, null, null, null, null, 200,
                            delegate(int ms) { retryTimer.Stop(); retryTimer.Interval = ms; retryTimer.Start(); },
                            delegate { retryTimer.Stop(); });

                        if (busyStatus != ClipboardWriteStatus.ClipboardBusy)
                        {
                            releaseLock.Set();
                            failures.Add("FAIL_4A1_ExpectedClipboardBusyGot:" + busyStatus);
                        }
                        else
                        {
                            bool scheduled = coord4.ScheduleBusyWriteRetry(
                                seq4A, 1,
                                delegate
                                {
                                    uint ns;
                                    return RemoteFilePasteBridge.WriteDropFilesToClipboardWithStatus(
                                        hwnd, new string[] { retryZip4A }, seq4A, out ns,
                                        delegate { return coord4.ValidatePreWriteTarget(seq4A); });
                                },
                                delegate { succeeded4A = true; },
                                delegate { aborted4A = true; RemoteFilePasteBridge.SafeDeleteDirectory(retryBatch4A); });

                            // Release Win32 clipboard lock after 25ms (before retry tick fires at 40ms!)
                            PumpForMs(25);
                            releaseLock.Set();
                            lockDone.Wait(2000);
                            Stopwatch sw4A = Stopwatch.StartNew();
                            while (!succeeded4A && !aborted4A && sw4A.ElapsedMilliseconds < 1500) { Application.DoEvents(); Thread.Sleep(5); }

                            uint? eff4A;
                            List<string> pasted4A = RemoteFilePasteBridge.ReadDropFilesFromClipboard(hwnd, out eff4A);
                            if (!scheduled || !succeeded4A || aborted4A || coord4.IsWriteRetryPending ||
                                coord4.PendingSeq != 0 || pasted4A.Count != 1 ||
                                !string.Equals(pasted4A[0], retryZip4A, StringComparison.OrdinalIgnoreCase) ||
                                ComputeFileSha256Hex(pasted4A[0]) != shaB ||
                                !VerifyValidZipAndReadPrefix(pasted4A[0], "report.txt", "ZIP_PAYLOAD_B_2026_"))
                            {
                                failures.Add(string.Format("FAIL_4A2_BusyRetryRecoveryFailed(sched={0},ok={1},ab={2},att={3},cnt={4})",
                                    scheduled, succeeded4A, aborted4A, coord4.WriteRetryAttemptCount, pasted4A.Count));
                            }
                        }

                        // 4B: Sequence changes (new copy!) while retry is pending -> IMMEDIATELY cancels & deletes temp dir!
                        string retryBatch4B = Path.Combine(testDropRoot, "retry_4B");
                        Directory.CreateDirectory(retryBatch4B);
                        File.WriteAllBytes(Path.Combine(retryBatch4B, "stale.zip"), zipABytes);
                        uint fakeSeq = 9100;
                        bool aborted4B = false;
                        int writeCalls4B = 0;
                        var coord4B = new LocalHostRemoteFileCoordinator(
                            delegate { return true; }, delegate { return true; }, delegate { return false; },
                            delegate { return fakeSeq; }, delegate { return true; }, delegate { return "Weixin.exe"; },
                            null, null, null, null);
                        coord4B.ScheduleBusyWriteRetry(fakeSeq, 1,
                            delegate { writeCalls4B++; return ClipboardWriteStatus.ClipboardBusy; },
                            delegate { },
                            delegate { aborted4B = true; RemoteFilePasteBridge.SafeDeleteDirectory(retryBatch4B); });
                        fakeSeq = 9101; // new copy!
                        coord4B.OnBusyWriteRetryTick();
                        if (!aborted4B || writeCalls4B != 0 || coord4B.IsWriteRetryPending || coord4B.PendingSeq != 0 || Directory.Exists(retryBatch4B))
                            failures.Add("FAIL_4B_NewCopyDidNotCancelBusyRetry");

                        // 4C: Foreground leaves Weixin to explorer.exe while retry pending -> cancels retry, deletes temp, preserves PendingSeq!
                        string retryBatch4C = Path.Combine(testDropRoot, "retry_4C");
                        Directory.CreateDirectory(retryBatch4C);
                        File.WriteAllBytes(Path.Combine(retryBatch4C, "left_target.zip"), zipABytes);
                        string fg4C = "Weixin.exe";
                        bool aborted4C = false;
                        int writeCalls4C = 0;
                        var coord4C = new LocalHostRemoteFileCoordinator(
                            delegate { return true; }, delegate { return true; }, delegate { return false; },
                            delegate { return 9200u; }, delegate { return true; }, delegate { return fg4C; },
                            null, null, null, null);
                        coord4C.ScheduleBusyWriteRetry(9200u, 1,
                            delegate { writeCalls4C++; return ClipboardWriteStatus.ClipboardBusy; },
                            delegate { },
                            delegate { aborted4C = true; RemoteFilePasteBridge.SafeDeleteDirectory(retryBatch4C); });
                        fg4C = "explorer.exe";
                        coord4C.OnForegroundChanged(fg4C);
                        if (!aborted4C || writeCalls4C != 0 || coord4C.IsWriteRetryPending || coord4C.PendingSeq != 9200u || Directory.Exists(retryBatch4C))
                            failures.Add("FAIL_4C_LeaveTargetDidNotCancelBusyRetryOrLostPending");

                        // 4D: Permanent busy -> stops cleanly after MaxWriteBusyRetries (4) & cleans temp dir!
                        string retryBatch4D = Path.Combine(testDropRoot, "retry_4D");
                        Directory.CreateDirectory(retryBatch4D);
                        File.WriteAllBytes(Path.Combine(retryBatch4D, "perm_busy.zip"), zipABytes);
                        bool aborted4D = false;
                        int writeCalls4D = 0;
                        var coord4D = new LocalHostRemoteFileCoordinator(
                            delegate { return true; }, delegate { return true; }, delegate { return false; },
                            delegate { return 9300u; }, delegate { return true; }, delegate { return "Weixin.exe"; },
                            null, null, null, null);
                        coord4D.ScheduleBusyWriteRetry(9300u, 1,
                            delegate { writeCalls4D++; return ClipboardWriteStatus.ClipboardBusy; },
                            delegate { },
                            delegate { aborted4D = true; RemoteFilePasteBridge.SafeDeleteDirectory(retryBatch4D); });
                        for (int k = 0; k < 10; k++) coord4D.OnBusyWriteRetryTick();
                        if (!aborted4D || writeCalls4D != LocalHostRemoteFileCoordinator.MaxWriteBusyRetries ||
                            coord4D.IsWriteRetryPending || Directory.Exists(retryBatch4D))
                            failures.Add("FAIL_4D_PermanentBusyNotBounded(calls=" + writeCalls4D + ")");

                        // 4E: OnPasteIntentInTarget flushes dwell immediately in Weixin, zero trigger in explorer.exe
                        string fg4E = "explorer.exe";
                        int matStarts4E = 0;
                        var coord4E = new LocalHostRemoteFileCoordinator(
                            delegate { return true; }, delegate { return true; }, delegate { return false; },
                            delegate { return 9400u; }, delegate { return true; }, delegate { return fg4E; },
                            null, null, null, delegate(uint s, string fg) { matStarts4E++; return 1; });
                        coord4E.RegisterPending(9400u, null, "explorer.exe");
                        coord4E.OnPasteIntentInTarget();
                        if (matStarts4E != 0) failures.Add("FAIL_4E1_PasteIntentTriggeredInExplorer");
                        fg4E = "Weixin.exe";
                        coord4E.OnForegroundChanged(fg4E);
                        if (!coord4E.IsDwelling || matStarts4E != 0) failures.Add("FAIL_4E2_WeixinShouldArmDwell");
                        coord4E.OnPasteIntentInTarget();
                        if (matStarts4E != 1 || coord4E.IsDwelling || !coord4E.IsMaterializing)
                            failures.Add("FAIL_4E3_PasteIntentDidNotFlushWeixinDwell");
                    }
                    if (failures.Count == sub4Start)
                        details.Add("SUB4_OK realBusyRecover=OK newCopyCancel=OK leaveTargetCancel=OK boundedMax4=OK pasteIntentFlush=OK");
                    else
                        details.Add("SUB4_FAIL count=" + (failures.Count - sub4Start));

                    // =========================================================================
                    // SUB 5: Over-100MB Archive Notice + Preserved Guard Invariants (FileMgr Passthrough & 100MB Cap)
                    // =========================================================================
                    int sub5Start = failures.Count;
                    var bigDesc = new RemoteVirtualFileDescriptor[]
                    {
                        new RemoteVirtualFileDescriptor
                        {
                            Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                            FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                            HasFileSize = true, ExpectedSize = 135L * 1024L * 1024L,
                            RawFileName = "超大视频归档.zip"
                        }
                    };
                    string rejReason; long declBytes;
                    if (RemoteFilePasteBridge.ValidateDescriptorsForMaterialization(bigDesc, out rejReason, out declBytes) ||
                        rejReason != "exceeds-100mb-limit")
                        failures.Add("FAIL_5A_100MbCapBroken");

                    string noticeText = RemoteFilePasteBridge.FormatSkipNoticeText(rejReason, bigDesc, declBytes);
                    if (string.IsNullOrEmpty(noticeText) || noticeText.IndexOf("100MB", StringComparison.Ordinal) < 0)
                        failures.Add("FAIL_5B_Over100MbNoticeEmpty");

                    // Focus and dwell stay silent. A file warning belongs to a paste.
                    string fg5 = "explorer.exe";
                    int noticeCount = 0; string lastNotice = "";
                    var coord5 = new LocalHostRemoteFileCoordinator(
                        delegate { return true; }, delegate { return true; }, delegate { return false; },
                        delegate { return 9500u; }, delegate { return true; }, delegate { return fg5; },
                        null, null, null, null, null, null, 200, null, null,
                        delegate(string r, string t) { noticeCount++; lastNotice = t; });
                    coord5.RegisterSkippedNotice(9500u, rejReason, noticeText, fg5);
                    if (noticeCount != 0 || coord5.IsDwelling) failures.Add("FAIL_5C_Over100MbSpammedInExplorer");
                    fg5 = "Weixin.exe";
                    coord5.OnForegroundChanged(fg5);
                    coord5.OnDwellTimerElapsed();
                    coord5.OnForegroundChanged("chrome.exe");
                    coord5.OnDwellTimerElapsed();
                    if (noticeCount != 0) failures.Add("FAIL_5D_Over100MbSpammedOnFocus");
                    coord5.OnPasteIntentInTarget();
                    coord5.OnPasteIntentInTarget();
                    if (noticeCount != 1 || lastNotice != noticeText)
                        failures.Add("FAIL_5D_Over100MbNoticeCountWrong(" + noticeCount + ")");

                    // Native file managers & archivers still strictly passthrough
                    foreach (string fm in new[] { "explorer.exe", "7zFM.exe", "WinRAR.exe", "Bandizip.exe", "PeaZip.exe" })
                        if (RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(fm))
                            failures.Add("FAIL_5E_FileManagerPassthroughBroken:" + fm);

                    if (failures.Count == sub5Start)
                        details.Add("SUB5_OK over100MbCap=100MB dwellNotices=0 pasteNotices=1 fileMgrPassthrough=OK");
                    else
                        details.Add("SUB5_FAIL count=" + (failures.Count - sub5Start));

                    bool ok = failures.Count == 0;
                    string summary = ok
                        ? "V3314_ARCHIVE_FILE_COPY_PASS all=5/5"
                        : ("V3314_ARCHIVE_FILE_COPY_FAIL count=" + failures.Count + " [" + string.Join("; ", failures.ToArray()) + "]");
                    var lines = new List<string> { summary };
                    lines.AddRange(details);
                    if (!ok) lines.AddRange(failures);
                    File.WriteAllLines(reportPath, lines.ToArray(), Encoding.UTF8);
                    exitCode = ok ? 0 : 2;
                }
                catch (Exception ex)
                {
                    try { File.WriteAllText(reportPath, "V3314_ARCHIVE_FILE_COPY_EXCEPTION: " + ex, Encoding.UTF8); } catch { }
                    exitCode = 3;
                }
                finally
                {
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(null);
                    RemoteFilePasteBridge.SetCloudPcTransferSessionOverrideForTest(null);
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    try { OleSetClipboard(null); } catch { }
                    try { if (fullBackup != null && fullBackup.Count > 0) RestoreFullClipboardBackup(pumpForm.Handle, fullBackup); } catch { }
                    RemoteFilePasteBridge.SafeDeleteDirectory(tempRoot);
                    pumpForm.Close();
                }
            };

            Application.Run(pumpForm);
            return exitCode;
        }
    }
}
#endif
