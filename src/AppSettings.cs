using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace TableClipImg
{
    internal static class AppearanceMode
    {
        internal const string SystemDefault = "System", Light = "Light", Dark = "Dark";

        internal static string Normalize(string mode)
        {
            if (string.Equals(mode, Light, StringComparison.OrdinalIgnoreCase)) return Light;
            if (string.Equals(mode, Dark, StringComparison.OrdinalIgnoreCase)) return Dark;
            return SystemDefault;
        }
    }

    public class AppSettings
    {
        public int ConfigVersion { get; set; }
        // Track actual edits only while recovering. A control can change a value and then
        // deliberately set it back to its temporary default before a successful save.
        private System.Collections.Generic.HashSet<string> _recoveryEdits;
        private void SetOption<T>(ref T field, T value,
            [System.Runtime.CompilerServices.CallerMemberName] string name = null)
        {
            if (_recoveryEdits != null && !object.Equals(field, value)) _recoveryEdits.Add(name);
            field = value;
        }

        private string _appearance = AppearanceMode.SystemDefault;
        public string Appearance
        {
            get { return _appearance; }
            set { SetOption(ref _appearance, AppearanceMode.Normalize(value)); }
        }
        private bool _enabled;
        public bool Enabled { get { return _enabled; } set { SetOption(ref _enabled, value); } }
        private bool _autoMode;
        public bool AutoMode { get { return _autoMode; } set { SetOption(ref _autoMode, value); } }
        private bool _browserOnly;
        public bool BrowserOnly { get { return _browserOnly; } set { SetOption(ref _browserOnly, value); } }
        private bool _includeSingleCell;
        public bool IncludeSingleCell { get { return _includeSingleCell; } set { SetOption(ref _includeSingleCell, value); } }
        private bool _showNotification;
        public bool ShowNotification { get { return _showNotification; } set { SetOption(ref _showNotification, value); } }
        private bool _useWebView2Engine;
        public bool UseWebView2Engine { get { return _useWebView2Engine; } set { SetOption(ref _useWebView2Engine, value); } }
        private bool _chatPureImageLock;
        public bool ChatPureImageLock { get { return _chatPureImageLock; } set { SetOption(ref _chatPureImageLock, value); } }
        private bool _modifierKeyGuard;
        public bool ModifierKeyGuard { get { return _modifierKeyGuard; } set { SetOption(ref _modifierKeyGuard, value); } }
        private bool _autoCheckUpdates;
        public bool AutoCheckUpdates { get { return _autoCheckUpdates; } set { SetOption(ref _autoCheckUpdates, value); } }
        private string _skippedUpdateVersion;
        public string SkippedUpdateVersion { get { return _skippedUpdateVersion; } set { SetOption(ref _skippedUpdateVersion, value); } }
        private double _renderScale;
        public double RenderScale { get { return _renderScale; } set { SetOption(ref _renderScale, value); } }
        private int _maxRows;
        public int MaxRows { get { return _maxRows; } set { SetOption(ref _maxRows, value); } }
        private int _maxCols;
        public int MaxCols { get { return _maxCols; } set { SetOption(ref _maxCols, value); } }
        private int _maxCells;
        public int MaxCells { get { return _maxCells; } set { SetOption(ref _maxCells, value); } }
        private bool _captureEnabled;
        public bool CaptureEnabled { get { return _captureEnabled; } set { SetOption(ref _captureEnabled, value); } }
        private bool _autoBypassHotkeysInRemote;
        public bool AutoBypassHotkeysInRemote { get { return _autoBypassHotkeysInRemote; } set { SetOption(ref _autoBypassHotkeysInRemote, value); } }
        private bool _tableAutoImageEnabled;
        public bool TableAutoImageEnabled { get { return _tableAutoImageEnabled; } set { SetOption(ref _tableAutoImageEnabled, value); } }
        private bool _pptBridgeEnabled;
        public bool PptBridgeEnabled { get { return _pptBridgeEnabled; } set { SetOption(ref _pptBridgeEnabled, value); } }
        private string _hotkeyCapture;
        public string HotkeyCapture { get { return _hotkeyCapture; } set { SetOption(ref _hotkeyCapture, value); } }
        private string _hotkeyPin;
        public string HotkeyPin { get { return _hotkeyPin; } set { SetOption(ref _hotkeyPin, value); } }
        private string _hotkeyTogglePins;
        public string HotkeyTogglePins { get { return _hotkeyTogglePins; } set { SetOption(ref _hotkeyTogglePins, value); } }
        private string _hotkeyOcr;
        public string HotkeyOcr { get { return _hotkeyOcr; } set { SetOption(ref _hotkeyOcr, value); } }
        private string _hotkeySilentOcr;
        public string HotkeySilentOcr { get { return _hotkeySilentOcr; } set { SetOption(ref _hotkeySilentOcr, value); } }

        public AppSettings()
        {
            ConfigVersion = 6;
            Enabled = AutoMode = ChatPureImageLock = ModifierKeyGuard = AutoCheckUpdates = true;
            CaptureEnabled = AutoBypassHotkeysInRemote = TableAutoImageEnabled = PptBridgeEnabled = true;
            SkippedUpdateVersion = "";
            RenderScale = 1.5;
            MaxRows = 200;
            MaxCols = 40;
            MaxCells = 2500;
            HotkeyCapture = "Ctrl+1";
            HotkeyPin = "F3";
            HotkeyTogglePins = "Shift+F3";
            HotkeyOcr = "F4";
            HotkeySilentOcr = "Shift+F4";
        }

        private static string _cachedDataDir;
        public static string DataDir
        {
            get
            {
                if (_cachedDataDir == null)
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TableClipImg");
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    _cachedDataDir = dir;
                }
                return _cachedDataDir;
            }
        }

        public static string SettingsPath { get { return Path.Combine(DataDir, "settings.json"); } }
        public static string LogPath { get { return Path.Combine(DataDir, "app.log"); } }

        internal bool LoadFailed { get; private set; }
        internal bool MigrationSaveFailed { get; private set; }
        internal event Action SaveFailed;
        internal event Action ReadRecovered;
        private System.Collections.Generic.Dictionary<string, object> _additionalOptions;

        private static readonly System.Reflection.PropertyInfo[] Options = typeof(AppSettings).GetProperties(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);

        private static AppSettings ReadSettings(string path, out bool dirty)
        {
            var serializer = new JavaScriptSerializer();
            var values = serializer.Deserialize<System.Collections.Generic.Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
            if (values == null) throw new InvalidDataException("Empty settings");
            var s = serializer.ConvertToType<AppSettings>(values);
            // Preserve fields added by a different build, and reject ambiguous duplicate keys.
            var extra = new System.Collections.Generic.Dictionary<string, object>(values, StringComparer.OrdinalIgnoreCase);
            dirty = false;
            if (s.ConfigVersion < 3) { s.BrowserOnly = s.UseWebView2Engine = false; s.ChatPureImageLock = true; s.ConfigVersion = 3; dirty = true; }
            if (s.ConfigVersion < 4) { s.ModifierKeyGuard = true; s.ConfigVersion = 4; dirty = true; }
            if (s.ConfigVersion < 5) { s.AutoCheckUpdates = true; s.ConfigVersion = 5; dirty = true; }
            if (s.ConfigVersion < 6)
            {
                // Constructor defaults fill missing v6 properties. Keep any explicit values
                // already written by another client between migration attempts.
                if (!extra.ContainsKey("TableAutoImageEnabled")) s.TableAutoImageEnabled = s.AutoMode;
                s.ConfigVersion = 6; dirty = true;
            }
            foreach (var property in Options) extra.Remove(property.Name);
            if (extra.Count != 0) s._additionalOptions = extra;
            if (s.SkippedUpdateVersion == null) s.SkippedUpdateVersion = "";
            if (s.HotkeyCapture == null) s.HotkeyCapture = "Ctrl+1";
            if (s.HotkeyPin == null) s.HotkeyPin = "F3";
            if (s.HotkeyTogglePins == null) s.HotkeyTogglePins = "Shift+F3";
            if (s.HotkeyOcr == null) s.HotkeyOcr = "F4";
            if (s.HotkeySilentOcr == null) s.HotkeySilentOcr = "Shift+F4";
            if (double.IsNaN(s.RenderScale) || s.RenderScale < 1.0 || s.RenderScale > 3.0) s.RenderScale = 1.5;
            if (s.MaxRows <= 0) s.MaxRows = 200;
            if (s.MaxCols <= 0) s.MaxCols = 40;
            if (s.MaxCells <= 0) s.MaxCells = 2500;
            return s;
        }

        public static AppSettings Load()
        {
            try
            {
                bool dirty;
                var s = ReadSettings(SettingsPath, out dirty);
                // The tray is not subscribed yet. Carry migration failures to startup.
                if (dirty && !s.TrySave())
                {
                    s.LoadFailed = s.MigrationSaveFailed = true;
                    s._recoveryEdits = new System.Collections.Generic.HashSet<string>();
                }
                return s;
            }
            catch (FileNotFoundException) { return new AppSettings(); }
            catch (Exception ex)
            {
                AppLogger.Log("Load settings failed: " + ex.Message);
                return new AppSettings { LoadFailed = true, _recoveryEdits = new System.Collections.Generic.HashSet<string>() };
            }
        }

        private static void CopyOptions(AppSettings source, AppSettings target,
            System.Collections.Generic.HashSet<string> edited)
        {
            foreach (var property in Options)
            {
                if (!property.CanRead || !property.CanWrite || (edited != null && !edited.Contains(property.Name))) continue;
                property.SetValue(target, property.GetValue(source, null), null);
            }
        }

        private string SerializeOptions()
        {
            var serializer = new JavaScriptSerializer();
            if (_additionalOptions == null) return serializer.Serialize(this);
            var values = new System.Collections.Generic.Dictionary<string, object>(_additionalOptions);
            foreach (var property in Options)
                if (property.CanRead && property.CanWrite) values[property.Name] = property.GetValue(this, null);
            return serializer.Serialize(values);
        }

        public void Save() { TrySave(); }

        private bool TrySave()
        {
            string temp = null;
            AppSettings recovered = null;
            try
            {
                string path = SettingsPath;
                if (_recoveryEdits != null)
                {
                    // Require a successful fresh read on every retry, including after
                    // a refused replace. A missing or malformed original stays untouched.
                    bool dirty;
                    recovered = ReadSettings(path, out dirty);
                    CopyOptions(this, recovered, _recoveryEdits);
                }
                temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, (recovered ?? this).SerializeOptions(), Encoding.UTF8);
                if (recovered != null || File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                temp = null;
            }
            catch (Exception ex)
            {
                AppLogger.Log("Save settings failed: " + ex.Message);
                var notify = SaveFailed;
                if (notify != null) notify();
                return false;
            }
            finally { if (temp != null) try { File.Delete(temp); } catch { } }

            LoadFailed = MigrationSaveFailed = false;
            if (recovered != null)
            {
                _recoveryEdits = null;
                _additionalOptions = recovered._additionalOptions;
                CopyOptions(recovered, this, null);
                var refresh = ReadRecovered;
                if (refresh != null) refresh();
            }
            return true;
        }

        private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "TableClipImg";

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegPath, false))
                    return key != null && !string.IsNullOrEmpty(key.GetValue(RunValueName) as string);
            }
            catch { return false; }
        }

        public static void SetAutoStart(bool enable, string exePath)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegPath, true))
                {
                    if (key == null) return;
                    if (enable) key.SetValue(RunValueName, "\"" + exePath + "\"");
                    else if (key.GetValue(RunValueName) != null) key.DeleteValue(RunValueName, false);
                }
            }
            catch (Exception ex) { AppLogger.Log("SetAutoStart failed: " + ex.Message); }
        }
    }

    /// <summary>
    /// Non-blocking batched async logger: Log() enqueues in ~0.3us with ZERO UI-thread disk I/O.
    /// Background threadpool drain batches writes and rotates at 512 KB.
    /// </summary>
    public static class AppLogger
    {
        private static readonly ConcurrentQueue<string> Queue = new ConcurrentQueue<string>();
        private static readonly object FileLock = new object();
        private static int _draining = 0;

        public static void Log(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            Queue.Enqueue(string.Format("[{0:yyyy-MM-dd HH:mm:ss.fff}] {1}{2}", DateTime.Now, msg, Environment.NewLine));
            if (Interlocked.CompareExchange(ref _draining, 1, 0) == 0)
            {
                ThreadPool.QueueUserWorkItem(DrainCallback);
            }
        }

        public static void Flush()
        {
            DrainNow();
        }

        private static void DrainCallback(object state)
        {
            try
            {
                DrainNow();
            }
            finally
            {
                Interlocked.Exchange(ref _draining, 0);
                if (!Queue.IsEmpty && Interlocked.CompareExchange(ref _draining, 1, 0) == 0)
                {
                    ThreadPool.QueueUserWorkItem(DrainCallback);
                }
            }
        }

        private static void DrainNow()
        {
            if (Queue.IsEmpty) return;
            StringBuilder sb = new StringBuilder(512);
            string line;
            while (Queue.TryDequeue(out line)) sb.Append(line);
            if (sb.Length == 0) return;
            try
            {
                lock (FileLock)
                {
                    string path = AppSettings.LogPath;
                    FileInfo fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 512 * 1024)
                    {
                        string bak = path + ".old";
                        if (File.Exists(bak)) File.Delete(bak);
                        File.Move(path, bak);
                    }
                    File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
                }
            }
            catch { }
        }
    }
}
