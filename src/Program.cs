using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("SnapDeck - 极速截图·贴图·高精度离线OCR·表格补图·跨机PPT与原文件直通·防卡键")]
[assembly: AssemblyDescription("SnapDeck v3.4.3 · 截图、长截图、贴图、离线文字识别、在线表格转图与高速独立跨机直通，支持浅色、深色和跟随系统。")]
[assembly: AssemblyProduct("SnapDeck")]
[assembly: AssemblyVersion("3.4.3.0")]
[assembly: AssemblyFileVersion("3.4.3.0")]

namespace TableClipImg
{
    public static class Program
    {
        private const string WebView2SdkVersion = "1.0.2903.40";
        private static Mutex _singleInstanceMutex;
        private static bool _nativeLoaderPrepared;
        private static readonly object _nativeLoaderLock = new object();

        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] internal static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetDllDirectory(string lpPathName);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibrary(string lpFileName);
        [DllImport("kernel32.dll")] internal static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        public static int Main(string[] args)
        {
            EnableDpiAwareness();
            RegisterLazyWebView2Resolver();
            try
            {
                return RunApp(args);
            }
            finally
            {
                ReleaseSingleInstanceMutex();
                AppLogger.Flush();
            }
        }

        private static void EnableDpiAwareness()
        {
            try { if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware(); }
            catch { try { SetProcessDPIAware(); } catch { } }
        }

        private static byte[] ReadEmbeddedOrDeflateResource(string name)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream raw = asm.GetManifestResourceStream(name))
            {
                if (raw != null)
                {
                    using (MemoryStream ms = new MemoryStream()) { raw.CopyTo(ms); return ms.ToArray(); }
                }
            }
            using (Stream comp = asm.GetManifestResourceStream(name + ".deflate"))
            {
                if (comp == null) return null;
                using (DeflateStream ds = new DeflateStream(comp, CompressionMode.Decompress))
                using (MemoryStream ms = new MemoryStream()) { ds.CopyTo(ms); return ms.ToArray(); }
            }
        }

        internal static void EnsureNativeWebView2Loader()
        {
            if (_nativeLoaderPrepared) return;
            lock (_nativeLoaderLock)
            {
                if (_nativeLoaderPrepared) return;
                try
                {
                    string nativeDir = Path.Combine(AppSettings.DataDir, "native", WebView2SdkVersion, "x64");
                    if (!Directory.Exists(nativeDir)) Directory.CreateDirectory(nativeDir);
                    string loaderPath = Path.Combine(nativeDir, "WebView2Loader.dll");
                    byte[] bytes = ReadEmbeddedOrDeflateResource("WebView2Loader.dll");
                    if (bytes != null && (!File.Exists(loaderPath) || new FileInfo(loaderPath).Length != bytes.Length))
                        File.WriteAllBytes(loaderPath, bytes);
                    if (File.Exists(loaderPath)) { SetDllDirectory(nativeDir); LoadLibrary(loaderPath); }
                    _nativeLoaderPrepared = true;
                }
                catch (Exception ex) { AppLogger.Log("Prepare native WebView2Loader failed: " + ex.Message); }
            }
        }

        private static void RegisterLazyWebView2Resolver()
        {
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
            {
                string shortName = new AssemblyName(e.Name).Name + ".dll";
                if (shortName.StartsWith("Microsoft.Web.WebView2.", StringComparison.OrdinalIgnoreCase))
                    EnsureNativeWebView2Loader();
                byte[] data = ReadEmbeddedOrDeflateResource(shortName);
                return data != null ? Assembly.Load(data) : null;
            };
        }

        internal static void ReleaseSingleInstanceMutex()
        {
            Mutex m = Interlocked.Exchange(ref _singleInstanceMutex, null);
            if (m != null) m.Dispose();
        }

        internal static bool AcquireSingleInstance(bool waitForExit)
        {
            // Presence of the handle is the guard. OTA releases it from a background thread.
            if (_singleInstanceMutex != null) return false;
            for (int attempt = 0; ; ++attempt)
            {
                bool created;
                Mutex m = new Mutex(false, @"Local\TableClipImg_SingleInstance_v1", out created);
                if (created) { _singleInstanceMutex = m; return true; }
                m.Dispose();
                if (!waitForExit || attempt >= 4) return false;
                Thread.Sleep(100);
            }
        }

        private static int RunApp(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

#if SNAPDECK_TESTS
            int testRc;
            if (SnapDeckSelfTests.TryRun(args, out testRc)) return testRc;
#endif

            if (args != null && args.Length >= 1 && string.Equals(args[0], "--inspect-clip", StringComparison.OrdinalIgnoreCase))
            {
                AttachConsole(-1);
                ClipboardSnapshot snap = NativeClipboard.CaptureSnapshot(IntPtr.Zero, true);
                if (snap == null) { Console.WriteLine("FAILED to open clipboard."); return 1; }
                Console.WriteLine("Seq={0} Owner={1} Fg={2} Entries={3}", snap.SequenceNumber, snap.OwnerProcess, snap.ForegroundProcess, snap.Entries.Count);
                for (int i = 0; i < snap.Entries.Count; i++)
                    Console.WriteLine("  [{0}] fmt={1} ({2}) bytes={3}", i, snap.Entries[i].Format, snap.Entries[i].FormatName, snap.Entries[i].Data.Length);
                return 0;
            }

            bool openSettings = false, justUpdated = false;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                    if (string.Equals(args[i], "--show-settings", StringComparison.OrdinalIgnoreCase)) openSettings = true;
            }

            if (args != null && args.Length >= 2 && string.Equals(args[0], "--post-update", StringComparison.OrdinalIgnoreCase))
            {
                justUpdated = true;
                int oldPid = 0; int.TryParse(args[1], out oldPid);
                UpdateManager.CleanupPostUpdateArtifacts(oldPid, args.Length >= 3 ? args[2] : null);
            }

            if (!AcquireSingleInstance(justUpdated))
            {
                MessageBox.Show("SnapDeck 已在右下角系统托盘运行中。", "SnapDeck", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            if (!justUpdated) UpdateManager.CleanupPostUpdateArtifacts(0, null);
            // Legacy updaters replace the old filename in place. Hand off only after
            // their cleanup, while this instance still owns the single-instance lock.
            if (justUpdated && UpdateManager.TryRenameLegacyUpdate(Application.ExecutablePath,
                    System.Diagnostics.Process.GetCurrentProcess().Id)) return 0;
            if (AppSettings.IsAutoStartEnabled()) AppSettings.SetAutoStart(true, Application.ExecutablePath);
            AppLogger.Log("SnapDeck " + UpdateManager.FormatShortVersion(UpdateManager.GetCurrentVersion()) + " started: " + Application.ExecutablePath + (justUpdated ? " (post-update)" : ""));

            using (TrayAppContext ctx = new TrayAppContext(justUpdated))
            {
                if (openSettings) ctx.ShowSettingsDialog();
                Application.Run(ctx);
            }
            return 0;
        }
    }
}
