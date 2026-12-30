// Windows CI only. Compiled separately against the production executable.
// All input is synthetic. Never run this on a user's clipboard.
using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows.Forms;
using TableClipImg;

internal static class BrowserFile
{
    static object Native(string name, params object[] values)
    {
        var type = typeof(NativeClipboard).Assembly.GetType("TableClipImg.Win32Native", true);
        return type.GetMethod(name, BindingFlags.Public | BindingFlags.Static).Invoke(null, values);
    }

    static void Require(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    static void Set(uint format, byte[] payload)
    {
        Require((bool)Native("SetBytesToClipboard", format, payload), "synthetic format");
    }

    // Keep both the sender HWND and receiving tray alive across A -> B. Exercise
    // the real Windows virtual-file/HDROP path, without starting the desktop app.
    static void ReceivePair(string[] paths, object tray, ClipboardListenerWindow source, ClipboardListenerWindow output,
        bool verify, bool direct)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(TrayAppContext);
        RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(!verify);
        using (var icon = new NotifyIcon())
        using (var status = new ToolStripMenuItem())
        {
            type.GetField("_trayIcon", flags).SetValue(tray, icon);
            type.GetField("_miStatus", flags).SetValue(tray, status);
            type.GetField("_virtualFileOwner", flags).SetValue(tray, source.Handle);
            foreach (var path in paths)
            {
                byte[] data = File.ReadAllBytes(path);
                var d = new RemoteVirtualFileDescriptor { RawFileName = Path.GetFileName(path),
                    HasFileSize = true, ExpectedSize = data.Length };
                Require((bool)Native("OpenClipboardRetry", source.Handle, 10, 10), "open virtual pair");
                try
                {
                    Require((bool)Native("EmptyClipboard"), "clear synthetic source");
                    Set(PptClipboardBridge.CF_FILEDESCRIPTORW, RemoteFilePasteBridge.BuildFileGroupDescriptorW(new[] { d }));
                    Set(PptClipboardBridge.CF_FILECONTENTS, direct ? new byte[data.Length*2] : data);
                }
                finally { Native("CloseClipboard"); }
                uint seq = NativeClipboard.GetClipboardSequenceNumber();
                if (direct)
                {
                    // Deliberately broken native stream. Copy an open source via the actual
                    // link protocol, publish through the production tray and paste in Chrome.
                    var link=type.Assembly.GetType("TableClipImg.MappedFileTransfer",true);
                    const BindingFlags methods=BindingFlags.NonPublic|BindingFlags.Static;
                    var endpoint=Path.Combine(Path.GetDirectoryName(path),Guid.NewGuid().ToString("N"));
                    Func<bool> stop=()=>false;
                    using (var editor=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
                    {
                        var send=Task.Run(()=>(bool)link.GetMethod("Send",methods).Invoke(null,
                            new object[]{endpoint,true,new[]{path},stop,2500}));
                        var batch=(RemoteVirtualFileDispatchResult)link.GetMethod("Receive",methods).Invoke(null,
                            new object[]{endpoint,false,new List<RemoteVirtualFileDescriptor>{d},stop,(Action)(()=>{}),null,2500});
                        Require(send.Result && batch!=null && batch.Kind==RemoteVirtualFileKind.MaterializedFiles,"link read");
                        type.GetMethod("CompleteRemoteVirtualFileDispatch",flags).Invoke(tray,
                            new object[]{batch,seq,0L,false,false,false,DateTime.UtcNow,Stopwatch.StartNew(),false,null});
                    }
                }
                else if (verify)
                {
                    var field = type.GetField("_hostFileCoordinator", flags);
                    var coordinator = FormatterServices.GetUninitializedObject(field.FieldType);
                    field.FieldType.GetField("_pendingSeq", flags).SetValue(coordinator,seq);
                    field.SetValue(tray,coordinator);
                    type.GetField("_remotePptxSeq", flags).SetValue(tray,seq);
                    type.GetField("_remotePptx", flags).SetValue(tray,d);
                    Require((bool)type.GetMethod("CanReceivePptx", flags).Invoke(tray,null), "PPTX verification unavailable");
                    type.GetMethod("ReceiveVerifiedPptxAsync",flags).Invoke(tray,null);
                }
                else type.GetMethod("StartRemoteVirtualFileDispatchAsync", flags).Invoke(tray, new object[] { seq, 0L, true, null, false });
                var sw = Stopwatch.StartNew();
                while ((uint)type.GetField("_readingFileSeq", flags).GetValue(tray) != 0 && sw.ElapsedMilliseconds < 8000)
                {
                    Application.DoEvents();
                    Thread.Sleep(2);
                }
                Require((IntPtr)Native("GetClipboardOwner") == output.Handle, "guest did not publish");
                var received = Clipboard.GetFileDropList().Cast<string>().Single();
                Require(Path.GetFileName(received)==d.RawFileName && File.ReadAllBytes(received).SequenceEqual(data),
                    "guest returned stale attachment");
            }
            if (verify) Require(status.Text.Contains("SHA-256"), "missing verified hash");
            else Require((int)type.GetField("_remoteFileBridgeCount",flags).GetValue(tray)==paths.Length, "wrong delivery count");
        }
        Console.WriteLine("PASS Windows virtual files in one guest session: " + paths.Length);
    }

    static void WirePaste(string path,byte[] original,object receiver,ClipboardListenerWindow source,ClipboardListenerWindow output)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var type=typeof(TrayAppContext);
        var sender=FormatterServices.GetUninitializedObject(type);
        var creds=type.Assembly.GetType("TableClipImg.WireIdentity",true);
        var peer=type.Assembly.GetType("TableClipImg.WirePeer",true);
        string url=Environment.GetEnvironmentVariable("WIRE_TEST_ENDPOINT");
        string owner=Environment.GetEnvironmentVariable("WIRE_TEST_OWNER");
        Require(url.StartsWith("ws://127.0.0.1:") && owner.Length==64,"loopback fixture");
        byte[] secret=Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray();
        Func<string,object> identity=token=>Activator.CreateInstance(creds,flags,null,new object[]{url,token,secret},null);
        Func<Task> start=()=> (Task)type.GetMethod("BeginWireDelivery",flags).Invoke(receiver,null);
        Func<RemoteFileMaterializeResult,Func<bool>,Task<bool>> publish=(files,cancel)=>
            (Task<bool>)type.GetMethod("PublishWireDelivery",flags).Invoke(receiver,new object[]{files,cancel});
        Func<string,IDisposable> make=token=>(IDisposable)Activator.CreateInstance(peer,flags,null,
            new object[]{identity(token),null,start,publish},null);
        using (var cloud=make(owner))
        using (var local=make(null))
        using (var marshal=new Control())
        using (var timer=new System.Windows.Forms.Timer())
        using (var icon=new NotifyIcon())
        using (var status=new ToolStripMenuItem())
        using (var editor=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
        {
            Require(marshal.Handle!=IntPtr.Zero,"marshal window");
            type.GetField("_uiMarshal",flags).SetValue(receiver,marshal);
            type.GetField("_remoteImagePrefetchDebounceTimer",flags).SetValue(receiver,timer);
            type.GetField("_trayIcon",flags).SetValue(receiver,icon);
            type.GetField("_miStatus",flags).SetValue(receiver,status);
            type.GetField("_settings",flags).SetValue(sender,new AppSettings {Enabled=true,PptBridgeEnabled=true});
            type.GetField("_listener",flags).SetValue(sender,source);
            type.GetField("_wire",flags).SetValue(sender,cloud);
            type.GetField("_wire",flags).SetValue(receiver,local);
            peer.GetMethod("Run",flags).Invoke(cloud,null);
            peer.GetMethod("Run",flags).Invoke(local,null);
            var sw=Stopwatch.StartNew();
            Func<IDisposable,bool> online=instance=>(bool)peer.GetProperty("Online",flags).GetValue(instance);
            while ((!online(cloud)||!online(local)) && sw.ElapsedMilliseconds<8000)
            { Application.DoEvents();Thread.Sleep(3); }
            Require(online(cloud) && online(local),"pair connected");
            Require((bool)Native("OpenClipboardRetry",source.Handle,10,10),"open local copy");
            try
            {
                Require((bool)Native("EmptyClipboard"),"clear previous test");
                Set(NativeClipboard.CF_HDROP,RemoteFilePasteBridge.BuildMultiDropFilesPayload(new[]{path}));
                Set(RemoteFilePasteBridge.CF_PREFERRED_DROPEFFECT,BitConverter.GetBytes(1u));
            }
            finally { Native("CloseClipboard"); }
            type.GetMethod("StartLocalFileCopyAsync",flags).Invoke(sender,new object[]{NativeClipboard.GetClipboardSequenceNumber()});
            while ((IntPtr)Native("GetClipboardOwner")!=output.Handle && sw.ElapsedMilliseconds<14000)
            { Application.DoEvents();Thread.Sleep(3); }
            Require((IntPtr)Native("GetClipboardOwner")==output.Handle,"wire never reached Windows clipboard");
            var landed=Clipboard.GetFileDropList().Cast<string>().Single();
            // Keep the editor's write handle open. ReadAllBytes on the original
            // would request FileShare.Read and conflict with that handle.
            Require(landed!=path && File.ReadAllBytes(landed).SequenceEqual(original),"wire bytes");
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        Require(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted", "Requires a disposable GitHub runner");
        bool stream = args[0] == "stream";
        bool locked = args[0] == "locked";
        string[] paths = args.Skip(1).Select(Path.GetFullPath).ToArray();
        string path = paths[0];
        var bytes = File.ReadAllBytes(path);
        using (var editor = locked ? new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read) : null)
        using (var source = new ClipboardListenerWindow())
        using (var output = new ClipboardListenerWindow())
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            var type = typeof(TrayAppContext);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var tray = FormatterServices.GetUninitializedObject(type);
            type.GetField("_settings", flags).SetValue(tray, new AppSettings { Enabled = true, PptBridgeEnabled = true });
            type.GetField("_listener", flags).SetValue(tray, output);
            if (args[0]=="wire")
            {
                WirePaste(path,bytes,tray,source,output);
                return 0;
            }
            if (args[0]=="receive" || args[0]=="verify" || args[0]=="link")
            {
                ReceivePair(paths, tray, source, output, args[0]=="verify", args[0]=="link");
                return 0;
            }
            Require((bool)Native("OpenClipboardRetry", source.Handle, 10, 10), "open");
            try
            {
                Require((bool)Native("EmptyClipboard"), "empty");
                if (stream)
                {
                    var d = new RemoteVirtualFileDescriptor { RawFileName = Path.GetFileName(path),
                        HasFileSize = true, ExpectedSize = bytes.Length };
                    Set(PptClipboardBridge.CF_FILEDESCRIPTORW, RemoteFilePasteBridge.BuildFileGroupDescriptorW(new[] { d }));
                    Set(PptClipboardBridge.CF_FILECONTENTS, bytes);
                }
                else Set(NativeClipboard.CF_HDROP, RemoteFilePasteBridge.BuildMultiDropFilesPayload(paths));
                Set(RemoteFilePasteBridge.CF_PREFERRED_DROPEFFECT, BitConverter.GetBytes(1u));
                if (!locked) Set(NativeClipboard.CF_UNICODETEXT, System.Text.Encoding.Unicode.GetBytes("chat metadata\0"));
            }
            finally { Native("CloseClipboard"); }
            uint seq = NativeClipboard.GetClipboardSequenceNumber();
            var sw = Stopwatch.StartNew();
            if (locked)
            {
                RemoteFilePasteBridge.SetCloudPcTransferSessionOverrideForTest(true);
                Require(RemoteFilePasteBridge.NeedsReadWriteShadow(path), "expected original sharing violation");
                type.GetMethod("StartLocalFileCopyAsync", flags).Invoke(tray, new object[] { seq });
            }
            else type.GetMethod("StartWeChatFileCopyAsync", flags).Invoke(tray, new object[] { seq, stream });
            while ((uint)type.GetField(locked ? "_localDropSeq" : "_readingFileSeq", flags).GetValue(tray) != 0 && sw.ElapsedMilliseconds < 8000)
            {
                Application.DoEvents();
                Thread.Sleep(2);
            }
            if ((IntPtr)Native("GetClipboardOwner") != output.Handle)
            {
                Console.WriteLine("Source seq={0} current={1} owner={2} source={3}", seq,
                    NativeClipboard.GetClipboardSequenceNumber(), Native("GetClipboardOwner"), source.Handle);
                if (stream)
                {
                    var read = RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(allowNormalFileMaterialization:true);
                    while (!read.IsCompleted && sw.ElapsedMilliseconds < 12000) { Application.DoEvents(); Thread.Sleep(2); }
                    if (read.IsCompleted) Console.WriteLine("OLE result={0} error={1} skip={2}", read.Result.Kind, read.Result.Error,
                        read.Result.FileResult == null ? "" : read.Result.FileResult.SkipReason);
                }
                throw new InvalidOperationException("normalization did not publish");
            }
            uint? effect;
            var list = RemoteFilePasteBridge.ReadDropFilesFromClipboard(output.Handle, out effect);
            Require(effect == 1 && list.Count == paths.Length && list.Distinct().Count() == paths.Length, "HDROP list or copy effect");
            if (locked)
            {
                Require(sw.ElapsedMilliseconds >= 180 && list.Single()!=path && Path.GetFileName(list.Single())==Path.GetFileName(path),
                    "original burst or wrong PPT name");
                string landed = Path.Combine(Path.GetDirectoryName(path), "received.pptx");
                using (var input = new FileStream(list.Single(), FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var file = File.Create(landed)) input.CopyTo(file);
                Require(File.ReadAllBytes(landed).SequenceEqual(bytes) && RemoteFilePasteBridge.NeedsReadWriteShadow(path),
                    "bytes did not survive Windows file transfer with editor still open");
                Require((string)type.GetMethod("CurrentShadowFolder", flags).Invoke(tray, null)==Path.GetDirectoryName(list.Single()),
                    "wrong fallback folder");
            }
            else for (int i = 0; i < paths.Length; i++)
                Require(list[i] != paths[i] && File.ReadAllBytes(list[i]).SequenceEqual(File.ReadAllBytes(paths[i])), "HDROP content");
            Require(!Clipboard.ContainsText() && Clipboard.GetFileDropList().Cast<string>().SequenceEqual(list), "consumer format");
            Console.WriteLine("PASS Windows file drop " + args[0] + " files=" + paths.Length);
        }
        return 0;
    }
}
