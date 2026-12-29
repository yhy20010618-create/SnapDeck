#if SNAPDECK_TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace TableClipImg
{
    internal static partial class SnapDeckSelfTests
    {
        private static int RunV3310CrossMachinePasteTest(string reportPath)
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
                ClipboardSnapshot userBackup = null;
                string tempRoot = Path.Combine(Path.GetTempPath(), "snapdeck_v3310_test_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                string testDropRoot = Path.Combine(tempRoot, "Drop");
                Directory.CreateDirectory(testDropRoot);

                try
                {
                    IntPtr hwnd = pumpForm.Handle;
                    userBackup = NativeClipboard.CaptureSnapshot(hwnd, true);
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();

                    // =========================================================================
                    // SUB 1: Full Target Matrix (WeChat 3.x / Weixin 4.x / WeixinAppEx / IM / Browsers / Protected Passthrough)
                    // =========================================================================
                    string[] mustMaterializeHdrop = {
                        "WeChat.exe", "Weixin.exe", "WeChat", "Weixin", "WeChatAppEx.exe", "WeixinAppEx.exe",
                        "WXWork.exe", "WeCom.exe", "QQ.exe", "QQNT.exe", "TIM.exe",
                        "Feishu.exe", "Lark.exe", "DingTalk.exe", "Doubao.exe", "DoubaoDesktop.exe",
                        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "360chrome.exe", "quark.exe",
                        "Telegram.exe", "Discord.exe", "Slack.exe", "Teams.exe", "ms-teams.exe", "WhatsApp.exe",
                        "ChatGPT.exe", "Claude.exe", "Orca.exe", "Antigravity.exe", "Cursor.exe", "Code.exe",
                        "Cherry Studio.exe", "Notion.exe", "Foxmail.exe", "MailMaster.exe", "Thunderbird.exe"
                    };
                    foreach (string proc in mustMaterializeHdrop)
                    {
                        if (!RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(proc))
                            failures.Add("FAIL_1A_HdropTargetMissed:" + proc);
                    }

                    string[] mustPassthroughZeroTouch = {
                        "", "explorer.exe", "explorer", "ElinkClient.exe", "CloudDeck.exe", "RustDesk.exe",
                        "mstsc.exe", "msrdc.exe", "ToDesk.exe", "AnyDesk.exe", "SunloginClient.exe", "vmware-view.exe",
                        "totalcmd64.exe", "dopus.exe", "7zFM.exe", "WinRAR.exe", "Bandizip.exe",
                        "EXCEL.EXE", "et.exe", "WINWORD.EXE", "wps.exe", "wpsoffice.exe", "POWERPNT.EXE", "wpp.exe",
                        "SnapDeck.exe", "TableClipImg.exe", "ImeService.exe", "DoubaoImeSettings.exe", "TextInputHost.exe", "SearchHost.exe"
                    };
                    foreach (string proc in mustPassthroughZeroTouch)
                    {
                        if (RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(proc))
                            failures.Add("FAIL_1B_PassthroughFalselyMaterialized:" + proc);
                    }

                    // WeChat 4.x main window vs embedded WeixinAppEx (must mirror WeChatAppEx title-aware isolation!)
                    if (!NativeClipboard.ShouldProjectPureImageForTarget("Weixin.exe", "微信"))
                        failures.Add("FAIL_1C_Weixin4NotPureImage");
                    if (!NativeClipboard.ShouldProjectPureImageForTarget("WeChat.exe", "微信"))
                        failures.Add("FAIL_1D_WeChat3NotPureImage");
                    if (NativeClipboard.ShouldProjectPureImageForTarget("WeixinAppEx.exe", "Q2预算.xlsx - 腾讯文档"))
                        failures.Add("FAIL_1E_WeixinAppExOnlineDocFalselyPureImage");
                    if (!NativeClipboard.ShouldProjectPureImageForTarget("WeixinAppEx.exe", "豆包 - 字节跳动旗下AI智能助手"))
                        failures.Add("FAIL_1F_WeixinAppExDoubaoMissed");

                    // Remote clipboard source recognition (named clients + child helpers + NULL-owner remote fg fallback)
                    if (!NativeClipboard.IsRemoteClipboardSource("ElinkClient", "Weixin")) failures.Add("FAIL_1G_ElinkClientNotRemoteSource");
                    if (!NativeClipboard.IsRemoteClipboardSource("RustDesk.exe", "Weixin")) failures.Add("FAIL_1H_RustDeskNotRemoteSource");
                    if (!NativeClipboard.IsRemoteClipboardSource("CloudDeck.exe", "chrome")) failures.Add("FAIL_1I_CloudDeckNotRemoteSource");
                    if (!NativeClipboard.IsRemoteClipboardSource("mstsc.exe", "WeChat")) failures.Add("FAIL_1J_MstscNotRemoteSource");
                    if (!NativeClipboard.IsRemoteClipboardSource("ElinkClipHelper", "Weixin")) failures.Add("FAIL_1K_ElinkPrefixNotRemoteSource");
                    if (!NativeClipboard.IsRemoteClipboardSource("", "ElinkClient")) failures.Add("FAIL_1L_NullOwnerRemoteFgMissed");
                    if (!NativeClipboard.IsRemoteClipboardSource("", "RustDesk")) failures.Add("FAIL_1M_NullOwnerRustDeskFgMissed");
                    if (NativeClipboard.IsRemoteClipboardSource("ImeService", "Weixin")) failures.Add("FAIL_1N_ImeFalselyRemoteSource");
                    if (NativeClipboard.IsRemoteClipboardSource("", "Weixin")) failures.Add("FAIL_1O_NullOwnerWeixinFalselyRemoteSource");
                    details.Add(string.Format("SUB1_OK hdropTargets={0}/{0} passthrough={1}/{1} weixin4+appex=OK remoteSources=OK",
                        mustMaterializeHdrop.Length, mustPassthroughZeroTouch.Length));

                    // =========================================================================
                    // SUB 2: Local Host Foreground-Gated On-Demand File Materialization (Zero-Touch Explorer -> Instant Weixin CF_HDROP)
                    // =========================================================================
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(false);
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();

                    byte[] docxBytes = new byte[42183]; // Matches real 政企部工作汇报 (1).docx size
                    docxBytes[0] = 0x50; docxBytes[1] = 0x4B; docxBytes[2] = 0x03; docxBytes[3] = 0x04;
                    var rng = new Random(20261222);
                    byte[] docxTail = new byte[docxBytes.Length - 4];
                    rng.NextBytes(docxTail);
                    Buffer.BlockCopy(docxTail, 0, docxBytes, 4, docxTail.Length);
                    string docxSha = ComputeSha256Hex(docxBytes);

                    byte[] xlsxBytes = new byte[18432];
                    rng.NextBytes(xlsxBytes);
                    string xlsxSha = ComputeSha256Hex(xlsxBytes);

                    var cloudFiles = new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true,
                                ExpectedSize = docxBytes.Length,
                                RawFileName = "政企部工作汇报 (1).docx"
                            },
                            Bytes = docxBytes,
                            StreamMaxChunk = 8192
                        },
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES | RemoteFilePasteBridge.FD_FILESIZE,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_NORMAL,
                                HasFileSize = true,
                                ExpectedSize = xlsxBytes.Length,
                                RawFileName = "附件_2026销售目录.xlsx"
                            },
                            Bytes = xlsxBytes,
                            StreamMaxChunk = 8192
                        }
                    };

                    var hostMockObj = new MockMultiFileDataObject(cloudFiles);
                    OleSetClipboardWithRetry(hostMockObj);
                    uint seqBefore = NativeClipboard.GetClipboardSequenceNumber();

                    // Step 2A: While foreground is ElinkClient or Explorer -> MUST NOT touch FileContents or clipboard!
                    bool allowExplorer = RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget("explorer.exe");
                    RemoteVirtualFileDispatchResult dExplorer = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot, allowExplorer, false, false);
                    if (dExplorer == null || dExplorer.Kind != RemoteVirtualFileKind.Skipped ||
                        dExplorer.FileResult == null || dExplorer.FileResult.SkipReason != "local-host-passthrough" ||
                        hostMockObj.FileContentsRequestCount != 0 ||
                        NativeClipboard.GetClipboardSequenceNumber() != seqBefore ||
                        !PptClipboardBridge.HasIncomingRemoteVirtualFile())
                    {
                        failures.Add("FAIL_2A_ExplorerZeroTouchBroken(fc=" + hostMockObj.FileContentsRequestCount + ")");
                    }

                    // Step 2B: User switches to Local WeChat 4.x (Weixin.exe) -> On-demand STA materialization -> CF_HDROP!
                    bool allowWeixin = RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget("Weixin.exe");
                    RemoteVirtualFileDispatchResult dWeixin = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot, allowWeixin, true, false);
                    if (dWeixin == null || dWeixin.Kind != RemoteVirtualFileKind.MaterializedFiles ||
                        dWeixin.FileResult == null || !dWeixin.FileResult.Handled ||
                        dWeixin.FileResult.LocalFilePaths.Count != 2)
                    {
                        failures.Add("FAIL_2B_WeixinOnDemandMaterializeFailed(" + (dWeixin != null ? dWeixin.Kind + ":" + dWeixin.Error : "null") + ")");
                    }
                    else
                    {
                        string p0 = dWeixin.FileResult.LocalFilePaths[0];
                        string p1 = dWeixin.FileResult.LocalFilePaths[1];
                        if (Path.GetFileName(p0) != "政企部工作汇报 (1).docx" || Path.GetFileName(p1) != "附件_2026销售目录.xlsx")
                            failures.Add("FAIL_2C_ChineseFileNamesCorrupted");
                        if (ComputeSha256Hex(File.ReadAllBytes(p0)) != docxSha || ComputeSha256Hex(File.ReadAllBytes(p1)) != xlsxSha)
                            failures.Add("FAIL_2D_MaterializedBytesCorrupted");

                        uint newSeq;
                        bool wrote = RemoteFilePasteBridge.WriteDropFilesToClipboard(hwnd, dWeixin.FileResult.LocalFilePaths, seqBefore, out newSeq);
                        uint? eff;
                        List<string> pastedPaths = RemoteFilePasteBridge.ReadDropFilesFromClipboard(hwnd, out eff);
                        if (!wrote || pastedPaths.Count != 2 || pastedPaths[0] != p0 || pastedPaths[1] != p1 ||
                            !eff.HasValue || eff.Value != RemoteFilePasteBridge.DROPEFFECT_COPY ||
                            PptClipboardBridge.HasIncomingRemoteVirtualFile())
                        {
                            failures.Add("FAIL_2E_HdropWriteReadMismatch");
                        }
                    }

                    // Step 2C: Directory & traversal batches MUST STILL be rejected even when foreground is Weixin.exe (0 FileContents!)
                    var dirMockObj = new MockMultiFileDataObject(new List<MockVirtualFileSpec>
                    {
                        new MockVirtualFileSpec
                        {
                            Descriptor = new RemoteVirtualFileDescriptor
                            {
                                Flags = RemoteFilePasteBridge.FD_ATTRIBUTES,
                                FileAttributes = RemoteFilePasteBridge.FILE_ATTRIBUTE_DIRECTORY,
                                RawFileName = "敏感目录"
                            },
                            Bytes = new byte[0]
                        }
                    });
                    OleSetClipboardWithRetry(dirMockObj);
                    RemoteVirtualFileDispatchResult dDir = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                        false, null, null, 5000, 3000, testDropRoot, true, true, false);
                    if (dDir == null || dDir.Kind != RemoteVirtualFileKind.Skipped || dirMockObj.FileContentsRequestCount != 0)
                        failures.Add("FAIL_2F_DirectoryNotBlockedOnLocalHost");

                    details.Add("SUB2_OK explorerZeroTouch=0_reads weixinOnDemand=2_files_sha256_exact dirBlocked=OK");

                    // =========================================================================
                    // SUB 3: Bidirectional Anti-Echo Shield (>12s Active Outgoing & Active Materialized)
                    // =========================================================================
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    DateTime t0 = new DateTime(2026, 12, 22, 13, 36, 30, DateTimeKind.Utc);
                    RemoteFilePasteBridge.RecordLocalOutgoingFiles(
                        new FileFingerprintItem[] { new FileFingerprintItem { FileName = "政企部工作汇报 (1).docx", HasSize = true, Size = 42183L } }, t0);
                    var docDesc = new RemoteVirtualFileDescriptor[]
                    {
                        new RemoteVirtualFileDescriptor { RawFileName = "政企部工作汇报 (1).docx", HasFileSize = true, ExpectedSize = 42183L }
                    };
                    string echoReason;
                    // Legacy 12s TTL check unchanged
                    if (RemoteFilePasteBridge.ShouldSuppressEcho(docDesc, out echoReason, t0.AddSeconds(15)))
                        failures.Add("FAIL_3A_Legacy12sTtlBroken");
                    // Active outgoing echo on Cloud PC Guest blocks >12s delayed Local WeChat bounce (e.g. 45s later)
                    if (!RemoteFilePasteBridge.ShouldSuppressEcho(docDesc, out echoReason, t0.AddSeconds(45), false, true) ||
                        echoReason != "local-outgoing-active-echo")
                        failures.Add("FAIL_3B_DelayedActiveOutgoingEchoNotSuppressed:" + echoReason);
                    // Active outgoing expires after 3 minutes
                    if (RemoteFilePasteBridge.ShouldSuppressEcho(docDesc, out echoReason, t0.AddSeconds(190), false, true))
                        failures.Add("FAIL_3C_ActiveOutgoingEchoDidNotExpire");
                    // Clearing active outgoing batch on unrelated clipboard copy immediately allows re-copy
                    RemoteFilePasteBridge.RecordLocalOutgoingFiles(
                        new FileFingerprintItem[] { new FileFingerprintItem { FileName = "政企部工作汇报 (1).docx", HasSize = true, Size = 42183L } }, t0);
                    RemoteFilePasteBridge.ClearActiveOutgoingBatch();
                    if (RemoteFilePasteBridge.ShouldSuppressEcho(docDesc, out echoReason, t0.AddSeconds(20), false, true))
                        failures.Add("FAIL_3D_ClearedActiveOutgoingStillSuppressed");

                    // Local -> Cloud -> Local WeChat recovery: bypassOutgoingEchoCheck=true allows Local Host recovery while Cloud PC active-materialized blocks bounce
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    RemoteFilePasteBridge.RecordLocalOutgoingFiles(
                        new FileFingerprintItem[] { new FileFingerprintItem { FileName = "政企部工作汇报 (1).docx", HasSize = true, Size = 42183L } }, t0);
                    if (RemoteFilePasteBridge.ShouldSuppressEcho(docDesc, out echoReason, t0.AddSeconds(3), true, false))
                        failures.Add("FAIL_3E_LocalHostBypassOutgoingFailed");
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    RemoteFilePasteBridge.RecordMaterializedRemoteFiles(docDesc, new long[] { 42183L }, t0);
                    if (!RemoteFilePasteBridge.ShouldSuppressEcho(docDesc, out echoReason, t0.AddSeconds(25), false, true) ||
                        echoReason != "active-materialized-echo")
                        failures.Add("FAIL_3F_ActiveMaterializedEchoNotSuppressed:" + echoReason);
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    details.Add("SUB3_OK legacy12s=OK activeOutgoing180s=OK clearOnOtherCopy=OK activeMaterialized60s=OK");

                    // =========================================================================
                    // SUB 4: Remote Table Adoption (ElinkVdagent CF_UNICODETEXT + RTF \trowd + 32bpp CF_DIB, NO HTML, NO PNG)
                    // =========================================================================
                    uint cfRtf = NativeClipboard.CF_RTF;
                    byte[] rtfTableBytes = Encoding.ASCII.GetBytes(@"{\rtf1\ansi\trowd\cellx1000\cellx2000\intbl 部门\cell 营收\cell\row\trowd\cellx1000\cellx2000\intbl 政企部\cell 128.5\cell\row}");
                    byte[] rtfPlainBytes = Encoding.ASCII.GetBytes(@"{\rtf1\ansi 请查收本季度政企部汇报材料。\par}");
                    byte[] dib32 = Build32bppBitfieldsDib(200, 64);

                    if (!NativeClipboard.RtfHasTableCells(rtfTableBytes, 2)) failures.Add("FAIL_4A_RtfTableNotDetected");
                    if (NativeClipboard.RtfHasTableCells(rtfPlainBytes, 1)) failures.Add("FAIL_4B_RtfPlainFalselyTable");

                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, Encoding.Unicode.GetBytes("部门\t营收\r\n政企部\t128.5\r\n\0"));
                            PutRawTestFormat(cfRtf, rtfTableBytes);
                            PutRawTestFormat(NativeClipboard.CF_DIB, dib32);
                        }
                        finally { CloseClipboard(); }
                    }
                    uint rTableSeq = NativeClipboard.GetClipboardSequenceNumber();
                    if (!NativeClipboard.HasRemoteTabularDualFormatCandidate())
                        failures.Add("FAIL_4C_DualFormatCandidateMissed");

                    ClipboardSnapshot adoptedSnap; byte[] normDib, normPng; string skip;
                    if (!NativeClipboard.TryAdoptOrRenderRemoteTableClipboard(hwnd, rTableSeq, new AppSettings(), out adoptedSnap, out normDib, out normPng, out skip))
                    {
                        failures.Add("FAIL_4D_RemoteTableAdoptFailed:" + skip);
                    }
                    else
                    {
                        short bpp = BitConverter.ToInt16(normDib, 14);
                        int comp = BitConverter.ToInt32(normDib, 16);
                        bool validPng = normPng != null && normPng.Length > 32 && normPng[0] == 0x89 && normPng[1] == 0x50 && normPng[2] == 0x4E && normPng[3] == 0x47;
                        if (bpp != 24 || comp != 0) failures.Add("FAIL_4E_RemoteDibNotNormalized24bpp(bpp=" + bpp + ",comp=" + comp + ")");
                        if (!validPng) failures.Add("FAIL_4F_RemoteTableMissingSynthesizedPng");
                        if (adoptedSnap == null || adoptedSnap.Entries.Count < 2) failures.Add("FAIL_4G_EditableEntriesLost");
                    }

                    // Word/WPS table where CF_UNICODETEXT has NO tabs (one cell per line), detected via RTF \trowd + \cell!
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, Encoding.Unicode.GetBytes("单格标题\r\n\0"));
                            PutRawTestFormat(cfRtf, rtfTableBytes);
                            PutRawTestFormat(NativeClipboard.CF_DIB, dib32);
                        }
                        finally { CloseClipboard(); }
                    }
                    if (!NativeClipboard.TryAdoptOrRenderRemoteTableClipboard(hwnd, NativeClipboard.GetClipboardSequenceNumber(), new AppSettings(), out adoptedSnap, out normDib, out normPng, out skip))
                        failures.Add("FAIL_4H_RtfOnlyTableCueMissed:" + skip);

                    // Non-tabular image + plain RTF text MUST be rejected as "not-tabular"
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, Encoding.Unicode.GetBytes("请查收本季度政企部汇报材料。\0"));
                            PutRawTestFormat(cfRtf, rtfPlainBytes);
                            PutRawTestFormat(NativeClipboard.CF_DIB, dib32);
                        }
                        finally { CloseClipboard(); }
                    }
                    if (NativeClipboard.TryAdoptOrRenderRemoteTableClipboard(hwnd, NativeClipboard.GetClipboardSequenceNumber(), new AppSettings(), out adoptedSnap, out normDib, out normPng, out skip) ||
                        skip != "not-tabular")
                        failures.Add("FAIL_4I_PlainRtfWithImageFalselyAdopted:" + skip);

                    details.Add("SUB4_OK dib32->24bpp+PNG=OK rtfTrowd=OK plainRtfRejected=OK");

                    // =========================================================================
                    // SUB 5: No-DIB Remote Table On-Demand Fallback + Strict Anti-False-Positive
                    // =========================================================================
                    // 5A: Remote RTF + multi-cell TSV WITHOUT CF_DIB (e.g. Cloud Calc / Elink without DIB)
                    // (Include monitor exclusion marker in test writes so any concurrently running live SnapDeck tray instance skips!)
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, Encoding.Unicode.GetBytes("部门\tQ1\tQ2\r\n政企部\t128.5\t156.2\r\n云计算\t98.0\t114.6\r\n\0"));
                            PutRawTestFormat(cfRtf, rtfTableBytes);
                            Win32Native.WriteMonitorExclusionShield();
                        }
                        finally { CloseClipboard(); }
                    }
                    if (!NativeClipboard.HasRemoteTextTableCandidate())
                        failures.Add("FAIL_5A_NoDibTextTableCandidateMissed");
                    if (!NativeClipboard.TryAdoptOrRenderRemoteTableClipboard(hwnd, NativeClipboard.GetClipboardSequenceNumber(), new AppSettings(), out adoptedSnap, out normDib, out normPng, out skip) ||
                        normDib == null || normDib.Length < 40 || normPng == null || normPng.Length < 32)
                        failures.Add("FAIL_5B_NoDibTsvRenderFailed:" + skip);

                    // 5C: Remote HTML <table> WITHOUT CF_DIB (e.g. RDP / RustDesk / CloudDeck)
                    byte[] cfHtmlTable = BuildCfHtmlBytes("<table><tr><th>产品</th><th>销量</th></tr><tr><td>云电脑</td><td>9800</td></tr></table>", "https://kdocs.cn");
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, Encoding.Unicode.GetBytes("产品\t销量\r\n云电脑\t9800\r\n\0"));
                            PutRawTestFormat(NativeClipboard.CF_HTML, cfHtmlTable);
                            Win32Native.WriteMonitorExclusionShield();
                        }
                        finally { CloseClipboard(); }
                    }
                    if (!NativeClipboard.HasRemoteTextTableCandidate() ||
                        !NativeClipboard.TryAdoptOrRenderRemoteTableClipboard(hwnd, NativeClipboard.GetClipboardSequenceNumber(), new AppSettings(), out adoptedSnap, out normDib, out normPng, out skip))
                        failures.Add("FAIL_5C_NoDibHtmlRenderFailed:" + skip);

                    // 5D: Plain rich text paragraph (NO CF_DIB) MUST be rejected!
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, Encoding.Unicode.GetBytes("这是一段普通微信回复文字，不是表格。\0"));
                            PutRawTestFormat(cfRtf, rtfPlainBytes);
                            Win32Native.WriteMonitorExclusionShield();
                        }
                        finally { CloseClipboard(); }
                    }
                    if (NativeClipboard.TryAdoptOrRenderRemoteTableClipboard(hwnd, NativeClipboard.GetClipboardSequenceNumber(), new AppSettings(), out adoptedSnap, out normDib, out normPng, out skip) ||
                        skip != "not-tabular")
                        failures.Add("FAIL_5D_PlainRichTextFalselyRendered:" + skip);

                    // 5E: Tab-indented source code with RTF MUST be rejected!
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, Encoding.Unicode.GetBytes("\tint a = 1;\r\n\tint b = 2;\r\n\0"));
                            PutRawTestFormat(cfRtf, rtfPlainBytes);
                            Win32Native.WriteMonitorExclusionShield();
                        }
                        finally { CloseClipboard(); }
                    }
                    if (NativeClipboard.TryAdoptOrRenderRemoteTableClipboard(hwnd, NativeClipboard.GetClipboardSequenceNumber(), new AppSettings(), out adoptedSnap, out normDib, out normPng, out skip))
                        failures.Add("FAIL_5E_IndentedCodeFalselyRendered");

                    // 5F: Plain text ONLY (no RTF, no HTML, no DIB) MUST skip at zero-lock HasRemoteTextTableCandidate (0 network reads!)
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, Encoding.Unicode.GetBytes("hello plain text\0"));
                            Win32Native.WriteMonitorExclusionShield();
                        }
                        finally { CloseClipboard(); }
                    }
                    if (NativeClipboard.HasRemoteTextTableCandidate())
                        failures.Add("FAIL_5F_PlainTextOnlyTriggeredRemoteCandidate");

                    details.Add("SUB5_OK noDibRtfTsv=OK noDibHtml=OK plainRtfRejected=OK codeRejected=OK plainTextZeroLock=OK");

                    // =========================================================================
                    // SUB 6: Screenshot/Long-Screenshot Format Contract + Cloud PC Locked-File Shadow Symmetry
                    // =========================================================================
                    using (Bitmap sampleShot = new Bitmap(320, 180))
                    {
                        using (Graphics g = Graphics.FromImage(sampleShot)) { g.Clear(Color.CornflowerBlue); }
                        uint shotSeq;
                        if (!NativeClipboard.WriteStandaloneImageClipboard(hwnd, sampleShot, out shotSeq))
                            failures.Add("FAIL_6A_WriteStandaloneImageFailed");
                        if (!NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB) ||
                            !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_PNG))
                            failures.Add("FAIL_6B_StandaloneImageMissingDibOrPng");
                        if (NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_EXCLUDE_MONITOR) ||
                            NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_CAN_INCLUDE_HISTORY) ||
                            NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_CAN_UPLOAD_CLOUD))
                            failures.Add("FAIL_6C_StandaloneImageHasMonitorExcludeMarker");
                    }

                    // Locked file on Cloud PC Guest -> shadow snapshot succeeds byte-exact!
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(true);
                    string lockedPath = Path.Combine(tempRoot, "云电脑正在编辑的汇报.docx");
                    File.WriteAllBytes(lockedPath, docxBytes);
                    using (var wpsLock = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                    {
                        LockedShadowResult sh = RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(
                            new string[] { lockedPath }, RemoteFilePasteBridge.DROPEFFECT_COPY, null, testDropRoot);
                        if (sh == null || !sh.Created || sh.LockedCount != 1 || sh.FinalPaths.Count != 1 ||
                            Path.GetFileName(sh.FinalPaths[0]) != "云电脑正在编辑的汇报.docx" ||
                            ComputeSha256Hex(File.ReadAllBytes(sh.FinalPaths[0])) != docxSha)
                        {
                            failures.Add("FAIL_6D_CloudGuestLockedShadowFailed(" + (sh != null ? sh.SkipReason + "/" + sh.Error : "null") + ")");
                        }
                    }
                    details.Add("SUB6_OK standaloneShot24bpp+PNG+noExclude=OK cloudLockedShadow=OK");

                    // =========================================================================
                    // SUB 7: Microsecond Classifier Performance + Zero GDI Leak
                    // =========================================================================
                    IntPtr procHandle = Process.GetCurrentProcess().Handle;
                    GC.Collect(); GC.WaitForPendingFinalizers();
                    uint gdiBefore = Program.GetGuiResources(procHandle, 0);

                    // Warmup + 10,000 target classification iterations
                    for (int i = 0; i < 200; i++)
                    {
                        RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(mustMaterializeHdrop[i % mustMaterializeHdrop.Length]);
                        NativeClipboard.IsRemoteClipboardSource("ElinkClient", "Weixin");
                    }
                    Stopwatch perfSw = Stopwatch.StartNew();
                    for (int i = 0; i < 10000; i++)
                    {
                        RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(mustMaterializeHdrop[i % mustMaterializeHdrop.Length]);
                        RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(mustPassthroughZeroTouch[i % mustPassthroughZeroTouch.Length]);
                        NativeClipboard.IsRemoteClipboardSource("ElinkClient", "Weixin");
                    }
                    perfSw.Stop();
                    double usPerClassify = (perfSw.Elapsed.TotalMilliseconds * 1000.0) / 30000.0;
                    if (usPerClassify > 5.0)
                        failures.Add(string.Format("FAIL_7A_ClassifyTooSlow({0:F2}us)", usPerClassify));

                    // 25 iterations of remote 32bpp DIB -> 24bpp DIB+PNG adoption -> assert 0 GDI leak
                    if (OpenTestClipboard(hwnd))
                    {
                        try
                        {
                            EmptyClipboard();
                            PutRawTestFormat(NativeClipboard.CF_UNICODETEXT, Encoding.Unicode.GetBytes("部门\t营收\r\n政企部\t128.5\r\n\0"));
                            PutRawTestFormat(cfRtf, rtfTableBytes);
                            PutRawTestFormat(NativeClipboard.CF_DIB, dib32);
                        }
                        finally { CloseClipboard(); }
                    }
                    uint benchSeq = NativeClipboard.GetClipboardSequenceNumber();
                    Stopwatch adoptSw = Stopwatch.StartNew();
                    for (int i = 0; i < 25; i++)
                    {
                        ClipboardSnapshot s; byte[] d, p; string sk;
                        if (!NativeClipboard.TryAdoptOrRenderRemoteTableClipboard(hwnd, benchSeq, new AppSettings(), out s, out d, out p, out sk))
                        {
                            failures.Add("FAIL_7B_AdoptStressFailedAtIter" + i + ":" + sk);
                            break;
                        }
                    }
                    adoptSw.Stop();
                    double msPerAdopt = adoptSw.Elapsed.TotalMilliseconds / 25.0;

                    GC.Collect(); GC.WaitForPendingFinalizers();
                    uint gdiAfter = Program.GetGuiResources(procHandle, 0);
                    int gdiDelta = (int)gdiAfter - (int)gdiBefore;
                    if (gdiDelta > 2)
                        failures.Add(string.Format("FAIL_7C_GdiHandleLeak(before={0},after={1},delta={2})", gdiBefore, gdiAfter, gdiDelta));

                    details.Add(string.Format("SUB7_OK classify={0:F3}us adoptNorm={1:F2}ms gdiDelta={2}", usPerClassify, msPerAdopt, gdiDelta));

                    bool ok = failures.Count == 0;
                    string summary = ok
                        ? string.Format("V3310_CROSS_MACHINE_PASS classify={0:F3}us adopt={1:F2}ms gdiDelta={2}", usPerClassify, msPerAdopt, gdiDelta)
                        : ("V3310_CROSS_MACHINE_FAIL: " + string.Join("; ", failures));
                    var lines = new List<string> { summary };
                    lines.AddRange(details);
                    if (!ok) lines.AddRange(failures);
                    File.WriteAllLines(reportPath, lines.ToArray(), Encoding.UTF8);
                    exitCode = ok ? 0 : 2;
                }
                catch (Exception ex)
                {
                    try { File.WriteAllText(reportPath, "V3310_CROSS_MACHINE_EXCEPTION: " + ex, Encoding.UTF8); } catch { }
                    exitCode = 3;
                }
                finally
                {
                    RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(null);
                    RemoteFilePasteBridge.SetCloudPcTransferSessionOverrideForTest(null);
                    RemoteFilePasteBridge.ResetEchoTrackingForTest();
                    try
                    {
                        if (userBackup != null && userBackup.Entries != null && userBackup.Entries.Count > 0)
                        {
                            uint restoredSeq;
                            NativeClipboard.WriteProjectedClipboard(pumpForm.Handle, userBackup, null, null, true, false, 0, out restoredSeq);
                        }
                    }
                    catch { }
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
