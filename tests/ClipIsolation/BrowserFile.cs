// Windows CI only. Compiled separately against the production executable.
// All input is synthetic. Never run this on a user's clipboard.
using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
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
    static void ReceivePair(string[] paths, object tray, ClipboardListenerWindow source, ClipboardListenerWindow output)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(TrayAppContext);
        RemoteFilePasteBridge.SetCloudPcGuestOverrideForTest(true);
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
                    Set(PptClipboardBridge.CF_FILECONTENTS, data);
                }
                finally { Native("CloseClipboard"); }
                uint seq = NativeClipboard.GetClipboardSequenceNumber();
                type.GetMethod("StartRemoteVirtualFileDispatchAsync", flags).Invoke(tray, new object[] { seq, 0L, true, null, false });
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
            Require((int)type.GetField("_remoteFileBridgeCount",flags).GetValue(tray)==paths.Length, "wrong delivery count");
        }
        Console.WriteLine("PASS Windows virtual files in one guest session: " + paths.Length);
    }

    [STAThread]
    static int Main(string[] args)
    {
        Require(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted", "Requires a disposable GitHub runner");
        bool stream = args[0] == "stream";
        string[] paths = args.Skip(1).Select(Path.GetFullPath).ToArray();
        string path = paths[0];
        var bytes = File.ReadAllBytes(path);
        using (var source = new ClipboardListenerWindow())
        using (var output = new ClipboardListenerWindow())
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            var type = typeof(TrayAppContext);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var tray = FormatterServices.GetUninitializedObject(type);
            type.GetField("_settings", flags).SetValue(tray, new AppSettings { Enabled = true, PptBridgeEnabled = true });
            type.GetField("_listener", flags).SetValue(tray, output);
            if (args[0]=="receive")
            {
                ReceivePair(paths, tray, source, output);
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
                Set(NativeClipboard.CF_UNICODETEXT, System.Text.Encoding.Unicode.GetBytes("chat metadata\0"));
            }
            finally { Native("CloseClipboard"); }
            uint seq = NativeClipboard.GetClipboardSequenceNumber();
            type.GetMethod("StartWeChatFileCopyAsync", flags).Invoke(tray, new object[] { seq, stream });
            var sw = Stopwatch.StartNew();
            while ((uint)type.GetField("_readingFileSeq", flags).GetValue(tray) != 0 && sw.ElapsedMilliseconds < 8000)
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
            for (int i = 0; i < paths.Length; i++)
                Require(list[i] != paths[i] && File.ReadAllBytes(list[i]).SequenceEqual(File.ReadAllBytes(paths[i])), "HDROP content");
            Require(!Clipboard.ContainsText() && Clipboard.GetFileDropList().Cast<string>().SequenceEqual(list), "consumer format");
            Console.WriteLine("PASS Windows file drop " + args[0] + " files=" + paths.Length);
        }
        return 0;
    }
}
