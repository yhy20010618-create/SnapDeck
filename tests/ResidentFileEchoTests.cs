#if SNAPDECK_RESIDENT_ISOLATION
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Timer = System.Windows.Forms.Timer;

namespace TableClipImg
{
    using W = Win32Native;
    using R = ResidentIsolationTests;
    using F = RemoteFilePasteBridge;
    using Fake = ResidentFakes;

    internal static partial class ResidentFileEchoTests
    {
        internal static void Run(Action<string, Action> test)
        {
            foreach (string mode in new[] { "unchanged", "new-time", "empty", "descriptor", "contents", "mixed", "slow-echo", "new-bytes", "new-copy", "restore",
                "recopy-browser", "recopy-desktop", "recopy-late", "recopy-before-read", "recopy-stale", "recopy-host",
                "recopy-menu", "recopy-ctrl", "recopy-shift", "recopy-timeout", "empty-doc", "wechat-virtual",
                "wechat-drop", "wechat-cut", "wechat-preview", "wechat-change", "wechat-busy", "wechat-delayed", "wechat-image",
                "wechat-mixed", "wechat-mismatch", "wechat-pair", "wechat-wrong-bytes", "wechat-virtual-cut",
                "recopy-retarget", "recopy-held", "recopy-busy", "locked-busy", "locked-change",
                "locked-ppt", "locked-read-busy", "locked-save", "locked-pause", "locked-new-copy",
                "locked-cut", "locked-zero", "locked-unlocked", "locked-duplicate",
                "locked-render", "locked-replaced", "locked-switch-owner", "locked-after-render",
                "pptx-good", "pptx-bad", "pptx-retry", "pptx-stale", "pptx-paused", "pptx-switch", "pptx-zero", "pptx-busy",
                "wechat-startup", "wechat-startup-stream", "wechat-startup-cut",
                "switch-host", "switch-edited", "switch-paste", "switch-expired", "switch-guest",
                "switch-before-notify", "switch-stall", "switch-slow", "switch-rejected",
                "switch-late", "switch-late-edited", "switch-warning", "switch-stale-warning", "switch-ctrl",
                "switch-guest-late", "switch-guest-late-paste", "switch-guest-late-edited" })
                test("F14 file echo " + mode, delegate { Replay(mode); });
            foreach (string mode in new[]{"link-host","link-guest","link-busy","link-overwrite","link-recopy","link-viewer",
                "link-send","link-wechat","link-source-cut","link-no-content","link-wrong-size","link-cancel"})
                test("F15 file link " + mode, delegate { Replay(mode); });
            foreach (string mode in new[]{"wire-chat","wire-local","wire-swap","wire-cut","wire-echo","wire-busy",
                "wire-paste","wire-overwrite","wire-pause","wire-stale","wire-remote","wire-startup",
                "wire-vdi-empty","wire-vdi-hdrop","wire-early-chord"})
                test("F16 independent " + mode,delegate { Replay(mode); });
        }

        static void ReplayWire(string mode,TrayAppContext tray,R.QueueContext pump,string root,byte[] bytes,AppSettings cfg)
        {
            // Deliberately no mapped endpoint, remote viewer, virtual file or network.
            var peer=new WirePeer(null,root,null,null);
            Fake.Guest=false;
            Fake.Foreground="explorer";
            Fake.VirtualFile=false;
            W.Owner=Fake.FileOwner;
            R.Put(tray,"_wire",peer);
            F.IndependentFiles=true;
            F.SetCloudPcTransferSessionOverrideForTest(false);
            try
            {
                var a=Path.Combine(root,"A.pptx");
                var b=Path.Combine(root,"B.pptx");
                File.WriteAllBytes(a,Presentation(bytes));
                bytes[2]^=1;
                File.WriteAllBytes(b,Presentation(bytes));
                bool chat=mode=="wire-chat", blocked=mode=="wire-cut" || mode=="wire-echo" || mode=="wire-startup";
                if (chat || blocked || mode=="wire-local" || mode=="wire-swap")
                {
                    ResidentTableTests.Owner=chat?"Weixin":mode=="wire-echo"?"uSmartView_VDI_Client":"explorer";
                    Action<string> copy=path=>{
                        W.Reset(); W.Owner=Fake.FileOwner;
                        W.SetBytesToClipboard(NativeClipboard.CF_HDROP,W.BuildSingleDropFilesPayload(path));
                        W.SetBytesToClipboard(F.CF_PREFERRED_DROPEFFECT,BitConverter.GetBytes(mode=="wire-cut"?2u:1u));
                        if (mode=="wire-startup") R.Put(tray,"_wireOffered",W.Seq);
                        R.Call(tray,"OnClipboardChanged");
                        while ((uint)R.Field(tray,"_readingFileSeq")!=0) pump.RunNext();
                    };
                    copy(a);
                    var first=(WirePeer.Offer)R.Field(peer,"selected");
                    if (blocked ? first!=null : first==null || first.Stale() ||
                        !File.ReadAllBytes(first.Paths.Single()).SequenceEqual(File.ReadAllBytes(a))) throw new Exception("wrong offer");
                    if (mode=="wire-swap")
                    {
                        copy(b);
                        var second=(WirePeer.Offer)R.Field(peer,"selected");
                        if (!first.Retired.Task.IsCompleted || second==null || second.Paths.Single()!=b) throw new Exception("old offer");
                    }
                    if (Fake.DropWriteCalls!=(chat?1:0)) throw new Exception("local clipboard changed");
                }
                else if (mode=="wire-remote")
                {
                    ResidentTableTests.Owner="ElinkClipboard";
                    Fake.VirtualFile=true;
                    var spec=new MockVirtualFileSpec {Bytes=new byte[400],StreamMaxChunk=1,
                        Descriptor=new RemoteVirtualFileDescriptor{RawFileName="A.pptx",HasFileSize=true,ExpectedSize=200}};
                    int reads=0;
                    spec.OnStreamChunkRead=n=>Interlocked.Increment(ref reads);
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{spec});
                    var dispatch=F.DispatchRemoteVirtualFileStaAsync(false,()=>false,null,4000,2000,root,true,false,true,false,null,W.Seq).Result;
                    if (reads!=0 || dispatch.Kind!=RemoteVirtualFileKind.Cancelled) throw new Exception("native file read");
                }
                else
                {
                    var files=WireBatch.Describe(Guid.NewGuid(),new[]{a},()=>false).Files;
                    ResidentTableTests.Owner="explorer";
                    ((Task)R.Call(tray,"BeginWireDelivery")).GetAwaiter().GetResult();
                    long revBefore = (long)R.Field(peer, "revision");
                    if(mode=="wire-overwrite") W.Reset();
                    if(mode=="wire-vdi-empty")
                    {
                        W.Reset();
                        ResidentTableTests.Owner = "uSmartView_VDI_Client";
                        R.Call(tray, "OnClipboardChanged");
                        Fake.VirtualFile = true;
                        R.Call(tray, "OnClipboardChanged");
                        if ((long)R.Field(peer, "revision") != revBefore) throw new Exception("VDI transient empty cancelled wire");
                    }
                    if(mode=="wire-vdi-hdrop")
                    {
                        W.Reset();
                        W.Owner = Fake.FileOwner;
                        ResidentTableTests.Owner = "uSmartView_VDI_Client";
                        W.SetBytesToClipboard(NativeClipboard.CF_HDROP, W.BuildSingleDropFilesPayload(b));
                        R.Call(tray, "OnClipboardChanged");
                        if ((long)R.Field(peer, "revision") != revBefore) throw new Exception("VDI CF_HDROP sync cancelled wire");
                    }
                    if(mode=="wire-early-chord")
                    {
                        R.Put(peer, "recvTotalBytes", 1000L);
                        R.Put(peer, "recvDoneBytes", 450L);
                        R.Call(tray, "OnPasteIntentDetected", PasteIntentKind.PasteChord);
                        if (Fake.ToastCount != 1) throw new Exception("missing early paste feedback");
                        R.Put(peer, "recvTotalBytes", 0L);
                    }
                    if(mode=="wire-pause") cfg.Enabled=false;
                    if(mode=="wire-busy") Fake.DropBusyRemaining=2;
                    Func<bool> stale=()=>mode=="wire-stale";
                    var write=(Task<bool>)R.Call(tray,"PublishWireDelivery",files,stale);
                    while (!write.IsCompleted) pump.RunNext();
                    bool yes=mode=="wire-paste" || mode=="wire-busy" || mode=="wire-vdi-empty" || mode=="wire-vdi-hdrop" || mode=="wire-early-chord";
                    if (write.Result!=yes || Fake.DropWriteCalls!=(yes?1:0) ||
                        (yes && Fake.PublishedDropPaths.Single()!=a)) throw new Exception("clipboard overwrite");
                }
                if (Fake.ToastCount!=(mode=="wire-early-chord"?2:0)) throw new Exception("passive notice");
            }
            finally
            {
                peer.Dispose();
                F.IndependentFiles=false;
                F.SetCloudPcTransferSessionOverrideForTest(null);
            }
        }

        static void ReplayLink(string mode,TrayAppContext tray,R.QueueContext pump,Timer file,Timer retry,string root,byte[] bytes)
        {
            var endpoint=Path.Combine(Directory.CreateDirectory(Path.Combine(Fake.Root,"lk")).FullName,Guid.NewGuid().ToString("N"));
            Fake.LinkEndpoint=endpoint;
            Fake.Guest=mode=="link-guest" || mode=="link-send" || mode=="link-source-cut";
            Fake.Foreground=mode=="link-viewer"?"uSmartView_VDI_Client":"explorer";
            F.SetCloudPcTransferSessionOverrideForTest(true);
            MappedFileTransfer.Configure(true,Fake.Guest,root);
            try
            {
                bytes=Presentation(bytes);
                string name="演示文稿 (4).pptx";
                string path=Path.Combine(root,name);
                File.WriteAllBytes(path,bytes);
                var d=new RemoteVirtualFileDescriptor{RawFileName=name,HasFileSize=true,ExpectedSize=bytes.Length};
                W.Owner=Fake.FileOwner;
                if(mode=="link-send" || mode=="link-wechat" || mode=="link-source-cut")
                {
                    Fake.VirtualFile=false;
                    bool cut=mode=="link-source-cut", chat=mode=="link-wechat";
                    ResidentTableTests.Owner=chat?"Weixin":"explorer";
                    W.SetBytesToClipboard(NativeClipboard.CF_HDROP,W.BuildSingleDropFilesPayload(path));
                    W.SetBytesToClipboard(F.CF_PREFERRED_DROPEFFECT,BitConverter.GetBytes(cut?2u:1u));
                    var read=Task.Run(()=>MappedFileTransfer.Receive(endpoint,!Fake.Guest,new List<RemoteVirtualFileDescriptor>{d},
                        ()=>false,()=>{},root,cut?250:2200));
                    using(var editor=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
                    {
                        R.Call(tray,"OnClipboardChanged");
                        var deadline=DateTime.UtcNow.AddSeconds(4);
                        while(!read.IsCompleted && DateTime.UtcNow<deadline) pump.TryNext(30);
                        if(!read.IsCompleted || (cut ? read.Result!=null : read.Result==null ||
                            !File.ReadAllBytes(read.Result.FileResult.LocalFilePaths.Single()).SequenceEqual(bytes)))
                            throw new Exception("source did not serve live clipboard");
                        if(!cut)read.Result.FileResult.Discard();
                        while(pump.TryNext(200)) {}
                        if(Fake.DropWriteCalls!=(chat?1:0) || Fake.ToastCount!=0) throw new Exception("redundant source rewrite");
                    }
                    return;
                }
                ResidentTableTests.Owner=Fake.Guest?"ElinkClipboard":"uSmartView_VDI_Client";
                int nativeReads=0, count=mode=="link-recopy"?3:1;
                for(int i=0;i<count;i++)
                {
                    W.Reset(); W.Owner=Fake.FileOwner; Fake.VirtualFile=true;
                    if (i==1) {bytes=Presentation(Enumerable.Repeat((byte)59,14009).ToArray());File.WriteAllBytes(path,bytes);}
                    d.ExpectedSize=bytes.Length;
                    var spec=new MockVirtualFileSpec{Descriptor=d,Bytes=new byte[mode=="link-wrong-size"?2*bytes.Length:bytes.Length],
                        OnStreamChunkRead=n=>Interlocked.Increment(ref nativeReads)};
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{spec});
                    if(mode=="link-no-content") spec.Bytes=new byte[0];
                    if(mode=="link-busy" || mode=="link-overwrite") Fake.DropBusyRemaining=1;
                    var send=Task.Run(()=>MappedFileTransfer.Send(endpoint,!Fake.Guest,new[]{path},()=>false,2100));
                    R.Call(tray,"OnClipboardChanged");
                    R.Call(tray,"OnRemoteVirtualFileDebounceTick",file,EventArgs.Empty);
                    if(mode=="link-cancel") {++W.Seq;R.Call(tray,"CancelPendingRemoteVirtualFileDispatch");}
                    while ((uint)R.Field(tray,"_readingFileSeq")!=0) pump.RunNext();
                    if (mode=="link-overwrite") ++W.Seq;
                    if (retry.Enabled) R.Call(tray,"OnFileWriteRetryTick",retry,EventArgs.Empty);
                    if(!send.Wait(3000))throw new Exception("orphan send");
                    while(pump.TryNext(10)) {}
                    bool publish=mode!="link-overwrite" && mode!="link-cancel";
                    if(nativeReads!=0 || Fake.ToastCount!=0 || Fake.DropWriteCalls!=(publish?i+1:0) ||
                        (publish && !File.ReadAllBytes(Fake.PublishedDropPaths.Single()).SequenceEqual(bytes)))
                        throw new Exception("native reads="+nativeReads+" notices="+Fake.ToastCount+" writes="+Fake.DropWriteCalls);
                }
            }
            finally
            {
                MappedFileTransfer.Configure(false,false,null);
                F.SetCloudPcTransferSessionOverrideForTest(null);
                Fake.LinkEndpoint=null;
            }
        }

        static void ReceivePptx(string mode, TrayAppContext tray, R.QueueContext pump, Timer timer,
            AppSettings cfg, byte[] payload, string root)
        {
            byte[] good;
            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                    foreach (string name in new[] { "[Content_Types].xml", "ppt/presentation.xml", "ppt/media/image.png" })
                        using (var stream = zip.CreateEntry(name).Open()) stream.Write(payload,0,payload.Length);
                good=ms.ToArray();
            }
            var corrupt=(byte[])good.Clone();
            // Leave the archive, uncompressed lengths and actual contents intact, break a central CRC only.
            int central = BitConverter.ToInt32(good,good.Length-6);
            corrupt[central+16]^=1;
            if (mode=="pptx-zero") Array.Clear(corrupt,0,corrupt.Length);
            Fake.Guest=false; Fake.Foreground="explorer"; W.Owner=Fake.FileOwner; Fake.VirtualFile=true;
            int reads=0;
            var d=new RemoteVirtualFileDescriptor{ RawFileName="校验测试.pptx", HasFileSize=true, ExpectedSize=good.Length };
            Action<byte[]> provide = contents => {
                var spec=new MockVirtualFileSpec { Descriptor=d, Bytes=contents, StreamMaxChunk=4096 };
                spec.OnStreamChunkRead=n=>{ if(n==1) Interlocked.Increment(ref reads); };
                W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{spec});
            };
            bool ok=mode=="pptx-good" || mode=="pptx-busy" || mode=="pptx-retry";
            provide(ok && mode!="pptx-retry" ? good : corrupt);
            R.Call(tray,"OnClipboardChanged");
            R.Call(tray,"OnRemoteVirtualFileDebounceTick",timer,EventArgs.Empty);
            while ((uint)R.Field(tray,"_readingFileSeq")!=0) pump.RunNext();
            if (reads!=0 || Fake.ToastCount!=0 || Fake.DropEmptyCalls!=0 || !(bool)R.Call(tray,"CanReceivePptx"))
                throw new Exception("passive Explorer probe or unavailable action "+reads+"/"+Fake.ToastCount);
            if (mode=="pptx-busy") Fake.DropBusyRemaining=2;
            R.Call(tray,"ReceiveVerifiedPptxAsync");
            pump.RunNext();
            if(mode=="pptx-stale") ++W.Seq;
            if(mode=="pptx-paused") cfg.Enabled=false;
            if(mode=="pptx-switch") { d.RawFileName="changed.pptx"; provide(good); }
            if(mode=="pptx-retry") provide(good);
            while ((uint)R.Field(tray,"_readingFileSeq")!=0) pump.RunNext();
            while (pump.TryNext(0)) {}
            int writes=ok?1:0;
            if (Fake.DropWriteCalls!=writes || Fake.DropEmptyCalls!=writes || Directory.GetDirectories(root).Length!=writes ||
                (ok && !File.ReadAllBytes(Fake.PublishedDropPaths.Single()).SequenceEqual(good)) ||
                (mode=="pptx-bad" && reads!=2) || (mode=="pptx-retry" && reads!=2) ||
                Fake.ToastCount!=((mode=="pptx-stale" || mode=="pptx-paused") ? 0 : 1))
                throw new Exception("PPTX reads="+reads+" writes="+Fake.DropWriteCalls+" notices="+Fake.ToastCount+
                    " batches="+Directory.GetDirectories(root).Length);
        }

        static byte[] Presentation(byte[] data)
        {
            using (var ms=new MemoryStream())
            {
                using (var zip=new ZipArchive(ms,ZipArchiveMode.Create,true))
                {
                    foreach (var name in new[]{"[Content_Types].xml","ppt/presentation.xml"})
                    {
                        var entry=zip.CreateEntry(name);
                        entry.LastWriteTime=new DateTimeOffset(2020,1,1,0,0,0,TimeSpan.Zero);
                        using (var s=entry.Open()) s.Write(data,0,data.Length);
                    }
                }
                return ms.ToArray();
            }
        }

        // Keep one resident and one viewer window alive while the user switches files.
        // The viewer projects paths back as a new virtual copy with a fresh timestamp.
        static void ReplaySwitch(string mode, TrayAppContext tray, R.QueueContext pump,
            LocalHostRemoteFileCoordinator coordinator, Timer timer, byte[] a, string root)
        {
            byte[] b = (byte[])a.Clone();
            b[b.Length-1] ^= 1;
            a=Presentation(a);
            b=Presentation(b);
            Action drain = delegate {
                while ((uint)R.Field(tray,"_readingFileSeq") != 0 || (bool)R.Field(tray,"_speculativeFileInFlight"))
                    pump.RunNext();
                while (pump.TryNext(0)) {}
            };
            Action<string,byte[]> send = (name,bytes) => {
                W.Reset();
                W.Owner = Fake.FileOwner;
                Fake.VirtualFile = false;
                ResidentTableTests.Owner = "Weixin";
                string path = Path.Combine(root,name);
                File.WriteAllBytes(path,bytes);
                W.SetBytesToClipboard(NativeClipboard.CF_HDROP,W.BuildSingleDropFilesPayload(path));
                R.Call(tray,"OnClipboardChanged");
                drain();
            };
            int starts = 0;
            Action<string,byte[]> receive = (name,bytes) => {
                W.Reset();
                W.Owner = Fake.FileOwner;
                Fake.VirtualFile = true;
                ResidentTableTests.Owner = Fake.Guest ? "ElinkClipboard" : "CloudDeck";
                var spec = new MockVirtualFileSpec { Bytes=bytes, StreamMaxChunk=4096,
                    Descriptor=new RemoteVirtualFileDescriptor { RawFileName=name, HasFileSize=true,
                        ExpectedSize=bytes.Length, HasWriteTime=true, WriteTimeUtc=DateTime.UtcNow.AddSeconds(32 + Fake.DropWriteCalls) } };
                if (mode=="switch-stall" && name=="B.docx")
                    spec.OnStreamChunkRead = k => { if (k==1 && Interlocked.Increment(ref starts)==1) Thread.Sleep(380); };
                if (mode=="switch-slow")
                    spec.OnStreamChunkRead = k => { if (k==1) Thread.Sleep(F.SlowNoticeThresholdMs + 200); };
                W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{spec});
                R.Call(tray,"OnClipboardChanged");
                if (!timer.Enabled) throw new Exception("missing debounce");
                if (mode=="switch-before-notify") return;
                R.Call(tray,"OnRemoteVirtualFileDebounceTick",timer,EventArgs.Empty);
                drain();
                if (!Fake.Guest) { coordinator.OnDwellTimerElapsed(); drain(); }
            };
            Action<int,string,byte[]> expect = (writes,name,bytes) => {
                var paths = Fake.PublishedDropPaths;
                if (Fake.DropWriteCalls!=writes || Fake.DropEmptyCalls!=writes || paths==null ||
                    Path.GetFileName(paths.Single())!=name || !File.ReadAllBytes(paths.Single()).SequenceEqual(bytes))
                    throw new Exception("expected " + name + " writes=" + writes + " actual=" + Fake.DropWriteCalls +
                        " last=" + (paths==null ? "-" : Path.GetFileName(paths.Single())));
            };
            try
            {
                if (mode=="switch-before-notify")
                {
                    receive("A.pptx",a);
                    W.Reset();
                    W.Owner=Fake.FileOwner;
                    ResidentTableTests.Owner="Weixin";
                    W.SetBytesToClipboard(F.CF_PREFERRED_DROPEFFECT,BitConverter.GetBytes(2u));
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{
                        new MockVirtualFileSpec { Bytes=b, Descriptor=new RemoteVirtualFileDescriptor {
                            RawFileName="B.docx", HasFileSize=true, ExpectedSize=b.Length } } });
                    R.Call(tray,"OnRemoteVirtualFileDebounceTick",timer,EventArgs.Empty);
                    if (timer.Enabled) R.Call(tray,"OnRemoteVirtualFileDebounceTick",timer,EventArgs.Empty);
                    drain();
                    if (Fake.DispatchCalls!=0 || Fake.DropWriteCalls!=0) throw new Exception("old timer bypassed WeChat cut");
                    return;
                }
                if (mode=="switch-slow" || mode=="switch-rejected" || mode=="switch-warning" || mode=="switch-stale-warning")
                {
                    receive("A.pptx",mode=="switch-slow" ? a : new byte[0]);
                    if (Fake.ToastCount!=0) throw new Exception("passive HUD count=" + Fake.ToastCount);
                    if (mode.EndsWith("warning"))
                    {
                        if (mode=="switch-stale-warning") receive("B.docx",b);
                        R.Call(tray,"OnPasteIntentDetected",PasteIntentKind.PasteChord);
                        R.Call(tray,"OnPasteIntentDetected",PasteIntentKind.PasteChord);
                        if (Fake.ToastCount != (mode=="switch-warning" ? 1 : 0))
                            throw new Exception("wrong warning count=" + Fake.ToastCount);
                    }
                    return;
                }
                if (mode.StartsWith("switch-guest") || mode=="switch-stall")
                {
                    if (mode=="switch-stall")
                        Fake.OnDispatchVirtualFile=(ppt,cancel,slow,total,stall,unused,allow,bypass,active,single,paths,seq) =>
                            F.DispatchRemoteVirtualFileStaAsync(ppt,cancel,slow,5000,150,root,allow,bypass,active,single,paths,seq);
                    Fake.Foreground="explorer";
                    receive("A.pptx",a);
                    expect(1,"A.pptx",a);
                    receive("A.pptx",a);
                    expect(1,"A.pptx",a);
                    receive("B.docx",b);
                    R.Call(tray,"OnPasteIntentDetected",PasteIntentKind.PasteChord);
                    drain();
                    expect(2,"B.docx",b);
                    if (mode=="switch-stall" && starts!=2) throw new Exception("retry count=" + starts);
                    if (mode.StartsWith("switch-guest-late"))
                    {
                        receive("A.pptx",mode.EndsWith("edited") ? b : a);
                        if (mode.EndsWith("edited")) expect(3,"A.pptx",b);
                        else
                        {
                            expect(2,"B.docx",b);
                            if (mode.EndsWith("paste"))
                            {
                                R.Call(tray,"OnPasteIntentDetected",PasteIntentKind.PasteChord);
                                expect(3,"A.pptx",a);
                            }
                        }
                    }
                }
                else
                {
                    Fake.Guest=false;
                    Fake.Foreground="Weixin";
                    send("A.pptx",a);
                    expect(1,"A.pptx",a);
                    if (mode.StartsWith("switch-late"))
                    {
                        send("B.docx",b);
                        expect(2,"B.docx",b);
                        receive("A.pptx",mode=="switch-late" ? a : b);
                        if (mode=="switch-late") expect(2,"B.docx",b);
                        else expect(3,"A.pptx",b);
                        if (Fake.ToastCount!=0) throw new Exception("passive HUD");
                        return;
                    }
                    receive("A.pptx",mode=="switch-edited" ? b : a);
                    if (mode=="switch-edited") expect(2,"A.pptx",b);
                    else
                    {
                        expect(1,"A.pptx",a);
                        if (mode=="switch-paste" || mode=="switch-expired")
                        {
                            if (mode=="switch-expired")
                            {
                                R.Put(tray,"_stagedFileUtcTicks",DateTime.UtcNow.AddMinutes(-1).Ticks);
                                R.Call(tray,"TryStartSpeculativePrefetch");
                                drain();
                            }
                            R.Call(tray,"OnPasteIntentDetected",PasteIntentKind.PasteChord);
                            drain();
                            expect(2,"A.pptx",a);
                        }
                        else
                        {
                            if (mode=="switch-ctrl") R.Call(tray,"TryStartSpeculativePrefetch");
                            send("B.docx",b);
                            expect(2,"B.docx",b);
                            R.Call(tray,"OnPasteIntentDetected",PasteIntentKind.PasteChord);
                            expect(2,"B.docx",b);
                        }
                    }
                }
                if (Fake.ToastCount!=0) throw new Exception("unexpected HUD count=" + Fake.ToastCount);
            }
            finally { R.Call(tray,"DiscardStagedOnly"); }
        }

        static void Replay(string mode)
        {
            var old = SynchronizationContext.Current;
            var pump = new R.QueueContext();
            bool guest = Fake.Guest, virtualFile = Fake.VirtualFile;
            string previousOwner = ResidentTableTests.Owner, previousFg = Fake.Foreground;
            IntPtr previousWindow = Fake.ForegroundHandle;
            var tray = (TrayAppContext)FormatterServices.GetUninitializedObject(typeof(TrayAppContext));
            var cfg = new AppSettings { Enabled = true, TableAutoImageEnabled = false, PptBridgeEnabled = true };
            string root = Directory.CreateDirectory(Path.Combine(Fake.Root, "echo-" + mode)).FullName;
            using (var table = new Timer())
            using (var image = new Timer())
            using (var file = new Timer())
            using (var retry = new Timer())
            using (var guard = new ModifierKeyGuard(IntPtr.Zero))
            using (var input = new RemotePasteInput(guard,null))
            try
            {
                SynchronizationContext.SetSynchronizationContext(pump);
                W.Reset();
                F.ResetEchoTrackingForTest();
                Fake.ResetDropSimulation();
                Fake.ToastCount = 0;
                bool wechat = mode.StartsWith("wechat-");
                bool host = mode == "recopy-host";
                bool repeat = mode.StartsWith("recopy-");
                bool paste = repeat && mode != "recopy-stale";
                Fake.Guest = !wechat && !host;
                Fake.Foreground = wechat ? "CloudDeck" : mode == "recopy-desktop" ? "explorer" : "chrome";
                ResidentTableTests.Owner = wechat ? "Weixin" : "ElinkClipboard";
                R.Put(tray, "_settings", cfg);
                R.Put(tray, "_debounceTimer", table);
                R.Put(tray, "_remoteImagePrefetchDebounceTimer", image);
                R.Put(tray, "_remoteVirtualFileDebounceTimer", file);
                R.Put(tray, "_fileWriteRetryTimer", retry);
                R.Put(tray, "_projection", new TableProjectionCoordinator(() => IntPtr.Zero, () => cfg, () => false, () => false,
                    Fake.WindowInfo, null, null, null, null, null, null, null));
                var coordinator = new LocalHostRemoteFileCoordinator(() => true, () => true, () => Fake.Guest,
                    () => W.Seq, () => Fake.VirtualFile, () => Fake.Foreground, ms => {}, () => {}, () => {},
                    (seq, fg) => (long)R.Call(tray, "StartLocalHostOnDemandMaterialize", seq, fg));
                R.Put(tray, "_hostFileCoordinator", coordinator);
                Fake.OnDispatchVirtualFile = (ppt, cancel, slow, total, stall, unused, allow, bypass, active, single, paths, seq) =>
                    F.DispatchRemoteVirtualFileStaAsync(ppt, cancel, slow, total, stall, root, allow, bypass, active, single, paths, seq);

                var start = DateTime.UtcNow.AddMinutes(-1);
                byte[] bytes = new byte[mode == "empty-doc" ? 0 : repeat || wechat ? 87822 : 14009];
                new Random(3320).NextBytes(bytes);
                if (mode.StartsWith("wire-"))
                {
                    ReplayWire(mode,tray,pump,root,bytes,cfg);
                    return;
                }
                if (mode.StartsWith("link-"))
                {
                    ReplayLink(mode,tray,pump,file,retry,root,bytes);
                    return;
                }
                if (mode.StartsWith("pptx-"))
                {
                    ReceivePptx(mode,tray,pump,file,cfg,bytes,root);
                    return;
                }
                if (mode.StartsWith("switch-"))
                {
                    ReplaySwitch(mode, tray, pump, coordinator, file, bytes, root);
                    return;
                }
                if (mode.StartsWith("locked-") && mode!="locked-busy" && mode!="locked-change")
                {
                    // The first notification points to the WPS file. A receiver still busy with
                    // that notification for 180 ms will miss any replacement in that interval.
                    ResidentTableTests.Owner = "explorer";
                    Fake.VirtualFile=false;
                    F.SetCloudPcTransferSessionOverrideForTest(true);
                    string path=Path.Combine(root,"测试汇报 (1).pptx");
                    if (mode=="locked-zero") bytes=new byte[0];
                    File.WriteAllBytes(path,bytes);
                    W.Owner=Fake.FileOwner;
                    W.SetBytesToClipboard(NativeClipboard.CF_HDROP,W.BuildSingleDropFilesPayload(path));
                    W.SetBytesToClipboard(F.CF_PREFERRED_DROPEFFECT,BitConverter.GetBytes(mode=="locked-cut"?2u:5u));
                    W.Busy=mode=="locked-read-busy";
                    if (mode=="locked-render" || mode=="locked-after-render") W.AtRead=delegate { ++W.Seq; };
                    if (mode=="locked-replaced" || mode=="locked-after-render") W.AtClose=delegate { ++W.Seq; };
                    if (mode=="locked-switch-owner") W.AtRead=delegate { W.Owner=new IntPtr(920); };
                    using (var hold=mode=="locked-unlocked"?null:new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
                    {
                        if (hold!=null && !F.NeedsReadWriteShadow(path)) throw new Exception("original did not reproduce sharing violation");
                        var clock=System.Diagnostics.Stopwatch.StartNew();
                        R.Call(tray,"OnClipboardChanged");
                        W.Busy=false;
                        bool receive=mode=="locked-ppt" || mode=="locked-read-busy" || mode=="locked-save" || mode=="locked-duplicate" || mode=="locked-render";
                        if (mode=="locked-cut" || mode=="locked-unlocked") { while (pump.TryNext(350)) {} }
                        else
                        {
                            pump.TryNext(500);
                            if (mode=="locked-pause") cfg.Enabled=false;
                            if (mode=="locked-new-copy") ++W.Seq;
                            if (mode=="locked-duplicate") R.Call(tray,"OnClipboardChanged");
                            if (mode=="locked-save")
                            {
                                bytes[0]^=1;
                                hold.WriteByte(bytes[0]); hold.Flush();
                            }
                            while (Fake.DropWriteCalls==0 && pump.TryNext(500)) {}
                            if (receive && (Fake.DropWriteCalls==0 || clock.ElapsedMilliseconds<180))
                                throw new Exception("receiver still has locked original at " + clock.ElapsedMilliseconds + "ms, writes=" + Fake.DropWriteCalls);
                            while (pump.TryNext(350)) {}
                        }
                        if (Fake.DropWriteCalls!=(receive?1:0) || Fake.ToastCount!=0)
                            throw new Exception("unexpected publication or toast: "+Fake.DropWriteCalls+"/"+Fake.ToastCount);
                        if (receive)
                        {
                            string copy=Fake.PublishedDropPaths.Single();
                            if (copy==path || Path.GetFileName(copy)!=Path.GetFileName(path) || F.NeedsReadWriteShadow(copy) ||
                                !File.ReadAllBytes(copy).SequenceEqual(bytes)) throw new Exception("wrong or stale snapshot");
                            if ((string)R.Call(tray,"CurrentShadowFolder")!=Path.GetDirectoryName(copy))
                                throw new Exception("current snapshot unavailable");
                            ++W.Seq;
                            if (R.Call(tray,"CurrentShadowFolder")!=null) throw new Exception("stale snapshot offered");
                        }
                    }
                    return;
                }
                if (mode.StartsWith("locked-"))
                {
                    string path = Path.Combine(root,"locked.docx");
                    File.WriteAllBytes(path,bytes);
                    W.Owner = Fake.FileOwner;
                    Fake.DropBusyRemaining = 2;
                    F.SetCloudPcTransferSessionOverrideForTest(true);
                    using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                    {
                        W.SetBytesToClipboard(NativeClipboard.CF_HDROP,W.BuildSingleDropFilesPayload(path));
                        R.Call(tray, "StartLocalFileCopyAsync", W.Seq);
                        pump.RunNext();
                        if (mode=="locked-change") ++W.Seq;
                        while (pump.TryNext(500)) {}
                    }
                    bool success = mode=="locked-busy";
                    if (Fake.DropWriteCalls != (success ? 1 : 0) || (success &&
                        !File.ReadAllBytes(Fake.PublishedDropPaths.Single()).SequenceEqual(bytes)))
                        throw new Exception("locked file retry count " + Fake.DropWriteCalls);
                    return;
                }
                if (mode=="wechat-virtual-cut" || mode=="wechat-startup-cut")
                {
                    Fake.Foreground="chrome";
                    Fake.VirtualFile=true;
                    W.Owner=Fake.FileOwner;
                    W.SetBytesToClipboard(F.CF_PREFERRED_DROPEFFECT,BitConverter.GetBytes(2u));
                    W.Source=new MockMultiFileDataObject(new List<MockVirtualFileSpec>{
                        new MockVirtualFileSpec { Bytes=bytes, Descriptor=new RemoteVirtualFileDescriptor {
                            RawFileName="cut.docx", HasFileSize=true, ExpectedSize=bytes.Length } } });
                    if (mode=="wechat-startup-cut")
                    {
                        R.Call(tray,"ProcessClipboardAsync",false,true);
                        if (file.Enabled) throw new Exception("startup sent cut into remote path");
                    }
                    else R.Call(tray,"OnClipboardChanged");
                    while ((uint)R.Field(tray,"_readingFileSeq")!=0) pump.RunNext();
                    R.Call(tray,"TryStartSpeculativePrefetch");
                    R.Call(tray,"OnPasteIntentDetected",PasteIntentKind.PasteChord);
                    while ((bool)R.Field(tray,"_speculativeFileInFlight") || (uint)R.Field(tray,"_readingFileSeq")!=0) pump.RunNext();
                    if (Fake.DispatchCalls!=0 || Fake.DropWriteCalls!=0 || Fake.ToastCount!=0)
                        throw new Exception("cut redirected to remote transfer");
                    return;
                }
                if (wechat && mode != "wechat-virtual" && mode!="wechat-startup-stream")
                {
                    Fake.VirtualFile = false;
                    string path = Path.Combine(root, mode == "wechat-image" ? "图.png" : "附件 (3).docx");
                    bool pair = mode == "wechat-pair" || mode == "wechat-wrong-bytes";
                    bool mixed = mode == "wechat-mixed" || mode == "wechat-mismatch" || pair;
                    string second = Path.Combine(root,"第二份.pdf");
                    if (pair) File.WriteAllBytes(second,bytes);
                    File.WriteAllBytes(path, mode == "wechat-delayed" || mixed ? new byte[0] : bytes);
                    W.Owner = Fake.FileOwner;
                    W.SetBytesToClipboard(NativeClipboard.CF_HDROP, pair ? F.BuildMultiDropFilesPayload(new[]{path,second}) : W.BuildSingleDropFilesPayload(path));
                    W.SetBytesToClipboard(F.CF_PREFERRED_DROPEFFECT, BitConverter.GetBytes(mode == "wechat-cut" ? 2u : 1u));
                    if (mixed)
                    {
                        W.SetBytesToClipboard(PptClipboardBridge.CF_FILEDESCRIPTORW, new byte[8]);
                        W.SetBytesToClipboard(PptClipboardBridge.CF_FILECONTENTS, new byte[8]);
                        var specs = new List<MockVirtualFileSpec>{
                            new MockVirtualFileSpec { Bytes=bytes, Descriptor=new RemoteVirtualFileDescriptor {
                                RawFileName=mode != "wechat-mismatch" ? Path.GetFileName(path) : "wrong.docx",
                                HasFileSize=true, ExpectedSize=bytes.Length } } };
                        if (pair) specs.Add(new MockVirtualFileSpec {
                            Bytes=mode=="wechat-pair" ? bytes : new byte[bytes.Length], Descriptor=new RemoteVirtualFileDescriptor {
                                RawFileName=Path.GetFileName(second),HasFileSize=true,ExpectedSize=bytes.Length } });
                        W.Source = new MockMultiFileDataObject(specs);
                    }
                    if (mode == "wechat-preview" || mode == "wechat-image")
                        W.SetBytesToClipboard(NativeClipboard.CF_DIB, new byte[12]);
                    if (mode == "wechat-busy") Fake.DropBusyRemaining = 2;
                    if (mode=="wechat-startup") R.Call(tray,"ProcessClipboardAsync",false,true);
                    else R.Call(tray, "OnClipboardChanged");
                    if (mode == "wechat-change") ++W.Seq;
                    if (mode == "wechat-delayed") File.WriteAllBytes(path, bytes);
                    while ((uint)R.Field(tray, "_readingFileSeq") != 0) pump.RunNext();
                    while (pump.TryNext(0)) {}
                    bool deliver = mode != "wechat-cut" && mode != "wechat-change" && mode != "wechat-image" && mode != "wechat-mismatch" && mode != "wechat-wrong-bytes";
                    if (Fake.ToastCount != 0 || Fake.DropWriteCalls != (deliver ? 1 : 0) || Fake.DispatchCalls != (mixed ? 1 : 0))
                        throw new Exception("WeChat file write count or notice incorrect");
                    if (deliver)
                    {
                        if (Fake.PublishedDropPaths.Count!=(pair?2:1) || (pair && !File.ReadAllBytes(Fake.PublishedDropPaths[1]).SequenceEqual(bytes)))
                            throw new Exception("second document missing or changed");
                        string result = Fake.PublishedDropPaths[0];
                        if (result == path || Path.GetFileName(result) != Path.GetFileName(path) || !File.ReadAllBytes(result).SequenceEqual(bytes))
                            throw new Exception("WeChat snapshot mismatch");
                    }
                    return;
                }
                int arrivals = mode == "restore" ? 3 : mode == "new-time" || mode == "mixed" ? 31 : 2;
                int expected = mode == "restore" ? 3 : mode == "new-bytes" || mode == "new-copy" ? 2 : 1;
                if (wechat || bytes.Length == 0) arrivals = 1;
                if (paste) expected = 2;
                if (bytes.Length == 0) expected = 0;
                for (int i = 0; i < arrivals; ++i)
                {
                    if (i > 0 && (mode == "empty" || mode == "mixed" || mode == "descriptor" || mode == "contents" || mode == "new-copy"))
                    {
                        W.Reset();
                        Fake.VirtualFile = false;
                        uint format = mode == "new-copy" ? NativeClipboard.CF_UNICODETEXT :
                            mode == "descriptor" ? PptClipboardBridge.CF_FILEDESCRIPTORW :
                            mode == "contents" ? PptClipboardBridge.CF_FILECONTENTS : 0u;
                        if (format != 0) W.SetBytesToClipboard(format, new byte[] { 65, 0, 0, 0 });
                        R.Call(tray, "OnClipboardChanged");
                    }
                    W.Reset();
                    W.Owner = Fake.FileOwner;
                    Fake.VirtualFile = true;
                    if (i == 1 && (mode == "new-bytes" || mode == "restore")) bytes[bytes.Length - 1] = 77;
                    if (i == 2 && mode == "restore") bytes[bytes.Length - 1] = 0;
                    bool drift = mode == "new-time" || mode == "mixed" || mode == "new-bytes" || mode == "restore";
                    var d = new RemoteVirtualFileDescriptor {
                        RawFileName = "测试附件 (3).docx", HasFileSize = true, ExpectedSize = bytes.Length,
                        HasWriteTime = true, WriteTimeUtc = start.AddMilliseconds(!drift || i == 0 ? 0 : 24523 + (i-1)*590)
                    };
                    var spec = new MockVirtualFileSpec { Descriptor = d, Bytes = bytes, StreamMaxChunk = 4096 };
                    if (mode == "slow-echo" && i > 0)
                        spec.OnStreamChunkRead = chunk => { if (chunk == 1) Thread.Sleep(F.SlowNoticeThresholdMs + 250); };
                    W.Source = new MockMultiFileDataObject(new List<MockVirtualFileSpec> { spec });
                    if (i == 1 && mode == "recopy-late")
                    {
                        F.ResetEchoTrackingForTest();
                        F.RecordMaterializedRemoteFiles(new[] {d}, new long[]{bytes.Length},
                            new[] {F.TryComputeFileSha256Hex(Fake.PublishedDropPaths.Single())}, DateTime.UtcNow.AddSeconds(-40));
                    }
                    if (mode=="wechat-startup-stream") R.Call(tray,"ProcessClipboardAsync",false,true);
                    else R.Call(tray, "OnClipboardChanged");
                    if (mode == "recopy-held" && i == 1)
                    {
                        R.Put(tray,"_keyGuard",guard);
                        R.Put(tray,"_remotePasteInput",input);
                        guard.SimulateRawKeyboardForTest((IntPtr)1,0x11,0x1d,0,0,10);
                    }
                    if ((mode == "recopy-before-read" || mode=="recopy-retarget") && i == 1)
                    {
                        R.Call(tray, "OnPasteIntentDetected", PasteIntentKind.PasteChord);
                        if (mode=="recopy-retarget") Fake.ForegroundHandle=(IntPtr)12345;
                    }
                    else if (file.Enabled) R.Call(tray, "OnRemoteVirtualFileDebounceTick", file, EventArgs.Empty);
                    else if (!wechat) throw new Exception("missing file debounce");
                    while ((uint)R.Field(tray, "_readingFileSeq") != 0) pump.RunNext();
                    while (pump.TryNext(0)) {}
                    if (host)
                    {
                        coordinator.OnDwellTimerElapsed();
                        while ((uint)R.Field(tray, "_readingFileSeq") != 0) pump.RunNext();
                        while (pump.TryNext(0)) {}
                    }
                }
                if (repeat && mode != "recopy-before-read")
                {
                    if (Fake.DropWriteCalls != 1 || Fake.ToastCount != (mode=="recopy-retarget" ? 1 : 0)) throw new Exception("passive echo republished");
                    if (mode == "recopy-stale") { W.Reset(); Fake.VirtualFile = false; R.Call(tray, "OnClipboardChanged"); }
                    if (mode == "recopy-held")
                    {
                        if (R.Field(input,"_filePaste")==null) throw new Exception("held Ctrl missed ready attachment");
                        input.CompleteKey(0x56,15);
                    }
                    else if (mode == "recopy-ctrl" || mode == "recopy-menu" || mode == "recopy-shift" || mode=="recopy-busy")
                    {
                        R.Put(tray, "_keyGuard", guard);
                        R.Put(tray, "_remotePasteInput", input);
                        if (mode == "recopy-menu")
                        {
                            R.Call(tray, "OnMenuPopupStarted", (IntPtr)42);
                            input.CompleteMenuClick(false);
                            if (!Fake.VirtualFile) throw new Exception("cancelled menu published");
                            R.Call(tray, "OnMenuPopupStarted", (IntPtr)42);
                            input.CompleteMenuClick(true);
                        }
                        else
                        {
                            bool shift = mode == "recopy-shift";
                            guard.SimulateRawKeyboardForTest((IntPtr)1,(ushort)(shift ? 0x10 : 0x11),(ushort)(shift ? 0x2a : 0x1d),0,0,10);
                            R.Call(tray, "OnPasteIntentDetected", PasteIntentKind.ModifierDown);
                            if (!Fake.VirtualFile) throw new Exception("modifier alone published");
                            if (mode=="recopy-busy") Fake.DropBusyRemaining=1;
                            input.CompleteKey(shift ? 0x2d : 0x56, 15);
                            if (mode=="recopy-busy")
                            {
                                R.Call(tray,"OnPasteIntentDetected",PasteIntentKind.PasteChord);
                                if (!Fake.VirtualFile) throw new Exception("one key attempted two immediate writes");
                                ((Action)R.Field(tray,"_guestWriteRetryTick"))();
                            }
                            if (Fake.VirtualFile) throw new Exception("paste gesture did not publish before key delivery");
                            R.Call(tray, "OnPasteIntentDetected", PasteIntentKind.PasteChord);
                        }
                    }
                    else
                    {
                        if (mode == "recopy-timeout")
                        {
                            R.Put(tray, "_stagedFileUtcTicks", DateTime.UtcNow.AddMinutes(-1).Ticks);
                            R.Call(tray, "TryStartSpeculativePrefetch");
                            while ((bool)R.Field(tray, "_speculativeFileInFlight")) pump.RunNext();
                            ++arrivals;
                        }
                        R.Call(tray, "OnPasteIntentDetected", PasteIntentKind.PasteChord);
                    }
                    if (paste && Fake.VirtualFile) throw new Exception("browser still sees virtual files after explicit paste");
                }
                R.Call(tray, "DiscardStagedOnly");
                int kept = Directory.GetDirectories(root).Length;
                string counts = string.Format("arrivals={0} writes={1} notices={2} retained={3}",
                    Fake.DispatchCalls, Fake.DropWriteCalls, Fake.ToastCount, kept);
                Console.WriteLine("F14 " + mode + " " + counts);
                int notices = mode == "recopy-before-read" ? 2 : mode=="recopy-retarget" ? 1 : 0;
                if (Fake.DispatchCalls != (host ? 2 * arrivals : arrivals) || Fake.DropEmptyCalls != expected || Fake.DropWriteCalls != expected ||
                    Fake.ToastCount != notices || kept != expected ||
                    (expected != 0 && (Fake.PublishedDropPaths == null ||
                    !File.ReadAllBytes(Fake.PublishedDropPaths.Single()).SequenceEqual(bytes))))
                    throw new Exception(counts);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(old);
                Fake.Guest = guest;
                Fake.Foreground = previousFg;
                Fake.ForegroundHandle = previousWindow;
                if (mode.StartsWith("locked-")) F.SetCloudPcTransferSessionOverrideForTest(null);
                Fake.VirtualFile = virtualFile;
                ResidentTableTests.Owner = previousOwner;
                Fake.ResetDropSimulation();
                F.ResetEchoTrackingForTest();
                W.Reset();
            }
        }
    }
}
#endif
