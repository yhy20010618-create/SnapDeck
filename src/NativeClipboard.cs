using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace TableClipImg
{
    public struct ForegroundWindowInfo
    {
        public IntPtr Hwnd;
        public uint ProcessId;
        public string ProcessName;
        public string WindowTitle;
        public bool IsTitleChangeOnly;
    }

    public enum ClipboardWriteStatus { Success = 0, SequenceMismatch = 1, ClipboardBusy = 2, Failed = 3, TargetChanged = 4 }

    public enum ProjectionTrigger
    {
        RemoteArrival = 1,
        RemoteTabularReady = 2,
        RemotePrewarmReady = 3,
        ForegroundSwitch = 4,
        TabSwitch = 5,
        LocalPrewarmReady = 6,
        PostRender = 7,
        PasteKeyIntent = 10,
        CtrlTabSettled = 11,
        ContextMenuPopup = 12,
        RemotePasteIntentReady = 13,
        BusyRetryPasteIntent = 14,
        BusyRetryPassive = 15,
        MenuPasteCommand = 16
    }

    public enum ProjectionAction
    {
        None = 0,
        MemoryPrewarmOnly = 1,
        ProjectPureImage = 2,
        RestoreFullLossless = 3
    }

    public class ClipboardEntry
    {
        public uint Format;
        public string FormatName;
        public byte[] Data;
    }

    public class ClipboardSnapshot
    {
        public uint SequenceNumber;
        public bool HasImageFormat;
        public bool HasMetafileFormat;
        public bool HasFileDrop;
        public byte[] HtmlFormatBytes;
        public byte[] RawTextHtmlBytes;
        public string PlainText = "";
        public List<string> AllFormatNames = new List<string>();
        public List<ClipboardEntry> Entries = new List<ClipboardEntry>();
        public string OwnerProcess = "";
        public string ForegroundProcess = "";
    }

    public class ParsedCfHtml
    {
        public string FullHtml;
        public string FragmentHtml;
        public string SourceUrl;
    }

    public static class NativeClipboard
    {
        public const int WM_CLIPBOARDUPDATE = 0x031D;
        public const int WM_HOTKEY = 0x0312;

        public const uint CF_TEXT = 1, CF_BITMAP = 2, CF_METAFILEPICT = 3, CF_DIF = 5, CF_TIFF = 6,
            CF_OEMTEXT = 7, CF_DIB = 8, CF_PALETTE = 9, CF_PENDATA = 10, CF_RIFF = 11, CF_WAVE = 12,
            CF_UNICODETEXT = 13, CF_ENHMETAFILE = 14, CF_HDROP = 15, CF_LOCALE = 16, CF_DIBV5 = 17;

        public static readonly uint CF_HTML = Win32Native.RegisterClipboardFormat("HTML Format");
        public static readonly uint CF_TEXT_HTML = Win32Native.RegisterClipboardFormat("text/html");
        public static readonly uint CF_RTF = Win32Native.RegisterClipboardFormat("Rich Text Format");
        public static readonly uint CF_PNG = Win32Native.RegisterClipboardFormat("PNG");
        public static readonly uint CF_EXCLUDE_MONITOR = Win32Native.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        public static readonly uint CF_CAN_INCLUDE_HISTORY = Win32Native.RegisterClipboardFormat("CanIncludeInClipboardHistory");
        public static readonly uint CF_CAN_UPLOAD_CLOUD = Win32Native.RegisterClipboardFormat("CanUploadToCloudClipboard");
        public static readonly uint CF_OIME_WRITE_ORIGIN = Win32Native.RegisterClipboardFormat("OimeClipboardWriteOrigin.v1");
        public static readonly uint CF_OIME_INTERNAL = Win32Native.RegisterClipboardFormat("OimeClipboardInternal.v1");
        public static readonly uint CF_OIME_STRICT_PASTE = Win32Native.RegisterClipboardFormat("OimeStrictPastePayload");

        private static readonly uint[] VirtualFileFormats = Win32Native.RegisterFormatList(
            "FileGroupDescriptorW", "FileGroupDescriptor", "FileContents");
        internal static bool HasFilePayload()
        {
            return IsClipboardFormatAvailable(CF_HDROP) || Win32Native.AnyFormatAvailable(VirtualFileFormats);
        }

        private static readonly uint[] PptNativeFormatIds = Win32Native.RegisterFormatList(
            "PowerPoint 14.0 Slides Package", "PowerPoint 12.0 Internal Slides", "PowerPoint 12.0 Internal Shapes",
            "Kingsoft Wpp Clipboard Format", "WPSV6-PRES", "WPS Drawing Shape Format", "Office Drawing Shape Format");

        // Local desktop spreadsheet signature formats (covers et.exe, EXCEL.EXE, scalc.exe & WPS All-in-One wpsoffice.exe tabs)
        private static readonly uint[] LocalSheetSignatureFormatIds = Win32Native.RegisterFormatList(
            "WPS Spreadsheets 6.0 Format", "Biff12", "Biff8", "Biff5", "XML Spreadsheet", "Star Object Descriptor (XML)");

        // Fast lossless editable formats for local-sheet restore (strictly excludes slow OLE Embed Source/Link Source/Metafile!)
        private static readonly HashSet<string> LocalSheetEditableWhitelist = SetOf(
            "WPS Spreadsheets 6.0 Format", "Kingsoft Data Descriptor", "Biff12", "Biff8", "Biff5",
            "XML Spreadsheet", "HTML Format", "text/html", "Rich Text Format", "Csv", "Star Embed Source (XML)");

        private static readonly HashSet<string> RemoteDesktopOwnerProcesses = SetOf(
            "elinkvdagent", "elinkclipboard", "elinkclient", "clouddeck", "ctyun", "ctyunclient", "ecloud", "cloudcomputer", "usmartview_vdi_client",
            "rdpclip", "mstsc", "msrdc", "vmtoolsd", "vmware-tray", "vmware-view", "spice-vdagent",
            "rustdesk", "todesk", "todesk_service", "sunloginclient", "anydesk", "parsec", "moonlight", "teamviewer");

        private static readonly HashSet<string> SystemOrImeOwnerProcesses = SetOf(
            "imeservice", "doubaoimesettings", "cbdhsvc");

        private static readonly HashSet<string> RemoteForegroundBlocklist = SetOf(
            "mstsc", "msrdc", "vmware-view", "elinkclient", "clouddeck", "usmartview_vdi_client", "todesk", "sunloginclient", "anydesk",
            "parsec", "teamviewer", "rustdesk", "ctyun", "ctyunclient", "ecloud", "cloudcomputer", "moonlight");

        private static readonly HashSet<string> LocalSheetBlocklist = SetOf("et", "excel", "scalc");
        private static readonly HashSet<string> LocalPresentationBlocklist = SetOf("powerpnt", "wpp");
        private static readonly HashSet<string> WordProcessorProcesses = SetOf("winword", "wps", "wpsoffice");

        private static readonly HashSet<string> TransientOverlayProcesses = SetOf(
            "snapdeck", "tableclipimg", "textinputhost", "imeservice", "doubaoimesettings", "chsimetip",
            "shellexperiencehost", "searchhost", "startmenuexperiencehost", "lockapp", "ctfmon", "dwm");

        private static readonly HashSet<string> LocalOfficeProcesses = SetOf(
            "excel", "et", "scalc", "wps", "wpsoffice", "winword", "powerpnt", "wpp",
            "soffice", "soffice.bin", "swriter", "simpress", "onenote", "msaccess", "visio");

        private static readonly HashSet<string> HardFullLosslessProcesses = SetOf(
            "excel", "et", "scalc", "wps", "wpsoffice", "winword", "powerpnt", "wpp",
            "soffice", "soffice.bin", "swriter", "simpress", "onenote", "msaccess", "visio",
            "notepad", "notepad++", "wordpad", "code", "code - insiders", "cursor", "windsurf",
            "devenv", "rider64", "idea64", "pycharm64", "webstorm64", "goland64", "clion64",
            "phpstorm64", "datagrip64", "sublime_text", "zed", "obsidian", "typora", "logseq",
            "craft", "xmind", "figma", "photoshop", "illustrator", "mspaint",
            "windowsterminal", "wt", "cmd", "powershell", "pwsh", "conhost", "mintty", "putty",
            "xshell", "mobaxterm", "electerm", "tabby", "alacritty", "wezterm-gui", "explorer",
            "elinkclient", "clouddeck", "usmartview_vdi_client", "mstsc", "msrdc", "vmware-view", "anydesk", "todesk", "sunloginclient",
            "parsec", "moonlight", "rustdesk", "ctyun", "ctyunclient", "ecloud", "cloudcomputer", "teamviewer");

        private static readonly HashSet<string> DedicatedPureImageProcesses = SetOf(
            "Weixin", "WeChat", "QQ", "QQNT", "QQScLauncher", "TIM", "Telegram", "Discord",
            "Slack", "WhatsApp", "LINE", "Signal", "Skype",
            "ChatGPT", "Claude", "DeepSeek", "Kimi", "Yuanbao", "TencentYuanbao", "HunYuan", "Tongyi",
            "Qianwen", "Qwen", "Yiyan", "Wenxiaoyan", "ChatGLM", "Qingyan", "Coze",
            "Perplexity", "Grok", "Orca", "Antigravity", "Cherry Studio", "CherryStudio", "Chatbox", "DeepChat", "LobeChat");

        private static readonly HashSet<string> HybridChatAndDocProcesses = SetOf(
            "Feishu", "Lark", "DingTalk", "WXWork", "WeCom", "Doubao", "DoubaoDesktop", "DoubaoApp", "Teams", "ms-teams");

        private static readonly HashSet<string> BrowserHostProcesses = SetOf(
            "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc",
            "360chrome", "360chromex", "360se", "qqbrowser", "quark", "sogouexplorer", "2345explorer",
            "ucbrowser", "chromium", "waterfox", "librewolf", "zen", "floorp", "centbrowser",
            "maxthon", "liebao", "theworld", "wechatappex", "weixinappex", "msedgewebview2");

        private static readonly HashSet<string> BrowserAllowlist = SetOf(
            "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc",
            "360chrome", "360chromex", "360se", "qqbrowser", "quark", "sogouexplorer", "2345explorer",
            "ucbrowser", "chromium", "waterfox", "librewolf", "zen", "floorp", "centbrowser",
            "maxthon", "liebao", "theworld", "doubao", "doubaodesktop", "kdocs", "tencentdocs",
            "wpscloudsvr", "feishu", "lark", "dingtalk", "wxwork", "wecom", "wechatappex", "weixinappex", "notion", "shimo");

        private static readonly HashSet<string> SkipFormatNames = SetOf(
            "DataObject", "DataObjectAttributes", "DataObjectAttributesRequiringElevation", "Ole Private Data",
            "Object Descriptor", "Link Source", "Link Source Descriptor", "Embed Source", "Embedded Object",
            "OwnerLink", "ObjectLink", "Link", "Native", "CF_METAFILEPICT", "CF_ENHMETAFILE",
            "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory",
            "CanUploadToCloudClipboard", "CloudClipboardHandler",
            "OimeClipboardWriteOrigin.v1", "OimeClipboardInternal.v1", "OimeStrictPastePayload",
            "TableClipImg.PptPacked.v1", "TableClipImg.PptUnpacked.v1",
            "FileGroupDescriptorW", "FileContents", "Preferred DropEffect");

        private static readonly HashSet<string> ImageFormatNames = SetOf(
            "PNG", "image/png", "JFIF", "image/jpeg", "GIF", "image/gif", "image/bmp", "image/webp");

        private static readonly string[] TitleSegSeps = { " - ", " | ", " — ", " – ", " · ", " :: " };
        private static readonly Regex RxUnreadPrefix = new Regex(@"^(?:\(\d+\+?\)|\[\d+\+?\])\s*", RegexOptions.Compiled);
        private static readonly Regex RxDocExt = new Regex(@"\.(?:xlsx|xls|xlsm|xlsb|csv|tsv|et|docx|doc|wps|pptx|ppt|odt|ods|odp|numbers|pages|key)(?=$|[\s\-\|\—\–\)\]\】\）·,/])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxBrowserSuffix = new Regex(
            @"(?:(?:\s+(?:和另外\s*\d+\s*个页面|and\s+\d+\s+more\s+pages?))?(?:\s*[-–—]\s*(?:个人|工作|默认|访客|Personal|Work|Default|Guest|InPrivate|Profile\s*\d+|配置文件\s*\d+))?\s*[-–—]\s*Microsoft\s*Edge(?:\s*(?:Beta|Dev|Canary))?(?:\s*\([^)]*\))?|" +
            @"(?:\s*[-–—]\s*(?:正在播放音频|Audio\s+playing|内存节省程序|Memory\s+Saver))?\s*[-–—]\s*Google\s*Chrome(?:\s*(?:Beta|Dev|Canary))?(?:\s*[-–—].*|\s*\([^)]*\))?|" +
            @"\s*[-–—]\s*(?:Mozilla\s*Firefox|Brave|Opera|Vivaldi|Arc|Chromium|Waterfox|LibreWolf|Zen\s*Browser|Floorp|Cent\s*Browser|360安全浏览器|360极速浏览器X?|QQ浏览器|夸克浏览器|夸克|搜狗高速浏览器|UC浏览器|猎豹浏览器|傲游浏览器|世界之窗浏览器)(?:\s*[-–—].*|\s*\([^)]*\))?)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.RightToLeft);

        private static readonly HashSet<string> OnlineDocExactBrands = SetOf(
            "wps云文档", "wps 云文档", "wps 365", "wps365", "金山文档", "金山表格", "轻维表", "稻壳",
            "腾讯文档", "腾讯表格", "腾讯微云",
            "飞书云文档", "飞书文档", "飞书表格", "飞书电子表格", "飞书多维表格", "飞书知识库", "飞书妙记",
            "feishu sheets", "feishu docs", "lark sheets", "lark docs", "lark base", "bitable",
            "钉钉文档", "钉钉表格", "钉钉多维表", "钉钉知识库", "钉钉ai表格", "ai表格", "ai 表格",
            "企业微信文档", "微文档", "微盘", "微信文档", "石墨文档", "石墨表格", "shimo",
            "google sheets", "google docs", "google slides", "google drive",
            "google 表格", "google 文档", "google 幻灯片", "google 云端硬盘",
            "microsoft excel", "excel", "excel online", "microsoft word", "word", "word online",
            "microsoft powerpoint", "powerpoint", "powerpoint online", "microsoft 365", "office 365", "onedrive", "sharepoint", "onenote",
            "notion", "airtable", "smartsheet", "coda", "语雀", "yuque", "wolai", "flowus",
            "维格表", "vika", "伙伴云", "明道云", "简道云", "黑帕云", "有道云笔记", "印象笔记", "幕布",
            "confluence", "jira", "trello", "asana", "linear", "clickup", "monday.com",
            "github", "gitlab", "gitee", "bitbucket", "codepen", "codesandbox", "stackblitz", "jsfiddle", "replit", "jupyter", "google colab",
            "figma", "canva", "miro", "processon", "蓝湖", "墨刀", "即时设计", "mastergo", "pixso", "overleaf", "hackmd", "onlyoffice", "zoho sheet");

        private static readonly string[] OnlineDocPrefixes = {
            "wps云文档", "金山文档", "腾讯文档", "飞书云文档", "飞书电子表格", "飞书多维表格", "飞书文档", "飞书表格",
            "钉钉文档", "钉钉表格", "钉钉多维表", "钉钉ai表格", "石墨文档", "石墨表格",
            "google sheets", "google docs", "google 表格", "google 文档", "airtable:",
            "kdocs.cn", "www.kdocs.cn", "docs.qq.com", "docs.google.com", "sheets.google.com",
            "shimo.im", "yuque.com", "www.yuque.com", "notion.so", "www.notion.so",
            "airtable.com", "alidocs.dingtalk.com", "github.com", "gitlab.com", "gitee.com" };

        private static readonly string[] HybridOnlineDocKeywords = {
            "wps云文档", "wps 云文档", "wps 365", "wps365", "金山文档", "金山表格", "kdocs", "轻维表",
            "腾讯文档", "docs.qq.com", "腾讯表格",
            "飞书电子表格", "飞书多维表格", "飞书表格", "飞书文档", "飞书云文档", "飞书知识库", "飞书妙记",
            "feishu sheets", "feishu docs", "lark sheets", "lark docs", "lark base", "bitable",
            "钉钉表格", "钉钉文档", "钉钉多维表", "钉钉知识库", "ai表格", "ai 表格",
            "企业微信文档", "微文档", "微盘", "智能表格", "收集表",
            "电子表格", "多维表格", "多维表", "在线表格", "在线文档", "云文档", "知识库",
            "google sheets", "google docs", "google slides", "google 表格", "google 文档",
            "microsoft excel", "excel online", "microsoft word", "word online", "powerpoint online", "sharepoint",
            "石墨文档", "石墨表格", "shimo", "语雀", "yuque", "notion", "airtable", "smartsheet", "coda",
            "wolai", "flowus", "维格表", "简道云", "明道云", "confluence", "overleaf" };

        private static readonly HashSet<string> PureAiChatExactBrands = SetOf(
            "豆包", "doubao", "chatgpt", "openai chatgpt", "gemini", "google gemini", "google ai studio", "ai studio",
            "claude", "deepseek", "深度求索", "kimi", "kimi.ai", "kimi ai", "kimi智能助手", "kimi 智能助手", "kimi chat",
            "腾讯元宝", "元宝", "yuanbao", "通义千问", "通义", "千问", "tongyi", "qianwen", "qwen", "qwen chat",
            "文心一言", "文小言", "yiyan", "ernie bot", "perplexity", "perplexity ai", "grok", "grok / x",
            "智谱清言", "清言", "chatglm", "zhipu", "扣子", "coze", "poe", "microsoft copilot", "copilot", "le chat", "mistral",
            "秘塔ai搜索", "秘塔", "天工ai", "讯飞星火", "星火大模型", "纳米ai", "海螺ai", "hailuo ai", "notebooklm", "manus", "monica");

        private static readonly string[] PureAiChatCompactPrefixes = {
            "豆包-", "豆包：", "豆包:", "豆包 ", "doubao-", "doubao ",
            "元宝-腾讯", "元宝 - 腾讯", "腾讯元宝", "元宝ai", "元宝 ai",
            "kimi ai", "kimi.ai", "kimi-", "kimi智能助手", "kimi 智能助手", "kimi chat",
            "deepseek-", "deepseek：", "deepseek:", "chatgpt-", "chatgpt:",
            "google gemini", "google ai studio", "通义千问", "通义-", "通义：", "通义:", "qwen chat", "qwen-",
            "文心一言", "文小言", "智谱清言", "chatglm", "扣子-", "扣子：", "coze-",
            "perplexity-", "grok /", "grok-", "microsoft copilot", "秘塔ai", "讯飞星火", "海螺ai", "notebooklm" };

        private static readonly string[] PureAiChatHosts = {
            "doubao.com", "www.doubao.com", "chatgpt.com", "chat.openai.com", "gemini.google.com", "aistudio.google.com",
            "claude.ai", "chat.deepseek.com", "deepseek.com", "kimi.com", "www.kimi.com", "kimi.ai", "kimi.moonshot.cn",
            "yuanbao.tencent.com", "tongyi.aliyun.com", "qianwen.aliyun.com", "chat.qwen.ai", "qianwen.com",
            "yiyan.baidu.com", "perplexity.ai", "www.perplexity.ai", "grok.com", "x.com/i/grok",
            "chatglm.cn", "coze.cn", "www.coze.cn", "coze.com", "www.coze.com",
            "poe.com", "chat.mistral.ai", "copilot.microsoft.com", "notebooklm.google.com" };

        private static readonly HashSet<string> PureWebImExactBrands = SetOf(
            "微信网页版", "微信文件传输助手", "文件传输助手", "wechat web", "qq网页版",
            "slack", "discord", "telegram", "telegram web", "whatsapp", "whatsapp web", "messenger");

        private static readonly HashSet<string> HybridWebChatExactBrands = SetOf(
            "飞书", "飞书消息", "feishu", "lark", "钉钉", "钉钉网页版", "dingtalk",
            "企业微信", "wecom", "microsoft teams", "teams", "微信");

        private static readonly string[] WebPortalExclusions = {
            "公众平台", "微信公众号", "开放平台", "管理后台", "后台管理", "开发者文档", "开发文档", "帮助中心", "官网", "下载" };

        // Bounded PID -> ProcessName cache (5s TTL, 128 cap) -> cuts foreground lookup from ~33us to <3us
        private struct PidCacheEntry { public string Name; public long Ticks; }
        private static readonly object PidCacheLock = new object();
        private static readonly Dictionary<uint, PidCacheEntry> PidCache = new Dictionary<uint, PidCacheEntry>(32);
        private const long PidCacheTtlTicks = 5L * TimeSpan.TicksPerSecond;

        private static HashSet<string> SetOf(params string[] items)
        {
            return new HashSet<string>(items, StringComparer.OrdinalIgnoreCase);
        }

        // --- Public Win32 forwarding methods (preserved for cross-module & test compatibility) ---
        public static bool AddClipboardFormatListener(IntPtr hwnd) { return Win32Native.AddClipboardFormatListener(hwnd); }
        public static bool RemoveClipboardFormatListener(IntPtr hwnd) { return Win32Native.RemoveClipboardFormatListener(hwnd); }
        public static uint GetClipboardSequenceNumber() { return Win32Native.GetClipboardSequenceNumber(); }
        public static bool IsClipboardFormatAvailable(uint format) { return Win32Native.IsClipboardFormatAvailable(format); }
        public static bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk) { return Win32Native.RegisterHotKey(hWnd, id, fsModifiers, vk); }
        public static bool UnregisterHotKey(IntPtr hWnd, int id) { return Win32Native.UnregisterHotKey(hWnd, id); }
        public static bool HasAnyPptNativeFormat() { return Win32Native.AnyFormatAvailable(PptNativeFormatIds); }
        public static bool HasAnyLocalSheetFormat() { return Win32Native.AnyFormatAvailable(LocalSheetSignatureFormatIds); }

        private static bool IsPptNativeFormat(uint fmt)
        {
            for (int i = 0; i < PptNativeFormatIds.Length; i++) if (PptNativeFormatIds[i] == fmt) return true;
            return false;
        }

        private static bool HasMonitorExcludeOrOimeMarker()
        {
            return (CF_OIME_STRICT_PASTE != 0 && IsClipboardFormatAvailable(CF_OIME_STRICT_PASTE)) ||
                   (CF_OIME_INTERNAL != 0 && IsClipboardFormatAvailable(CF_OIME_INTERNAL)) ||
                   (CF_OIME_WRITE_ORIGIN != 0 && IsClipboardFormatAvailable(CF_OIME_WRITE_ORIGIN)) ||
                   (CF_EXCLUDE_MONITOR != 0 && IsClipboardFormatAvailable(CF_EXCLUDE_MONITOR));
        }

        /// <summary>
        /// Zero-lock (~1us) detection of a local desktop spreadsheet copy (WPS ET, Microsoft Excel,
        /// LibreOffice Calc, or WPS All-in-One spreadsheet tab inside wpsoffice.exe/wps.exe).
        /// Never opens clipboard or disturbs marching ants.
        /// </summary>
        public static bool IsLocalSpreadsheetCopy(string ownerProc, string fgProc)
        {
            if (IsRemoteClipboardOwner(ownerProc) || IsRemoteViewerProcess(fgProc))
                return false;
            if (!IsClipboardFormatAvailable(CF_UNICODETEXT) &&
                !(CF_HTML != 0 && IsClipboardFormatAvailable(CF_HTML)))
                return false;

            // Avoid probing every image, PPT, and file format for ordinary text copies.
            if (!HasAnyLocalSheetFormat() && !IsSpreadsheetSourceProcess(ownerProc, fgProc)) return false;
            return !HasMonitorExcludeOrOimeMarker() && !HasFilePayload() && !HasAnyPptNativeFormat();
        }

        private static bool IsSpreadsheetSourceProcess(string ownerProc, string fgProc)
        {
            string o = NormalizeProcessName(ownerProc);
            if (!string.IsNullOrEmpty(o))
            {
                if (LocalSheetBlocklist.Contains(o)) return true;
                if (LocalPresentationBlocklist.Contains(o) || WordProcessorProcesses.Contains(o)) return false;
            }
            string fg = NormalizeProcessName(fgProc);
            return !string.IsNullOrEmpty(fg) && LocalSheetBlocklist.Contains(fg);
        }

        /// <summary>
        /// Zero-lock (~1us) check for a remote-synced dual-format table candidate (CF_DIB + text/HTML/RTF, no files/PPT).
        /// </summary>
        public static bool HasRemoteTabularDualFormatCandidate()
        {
            if (!IsClipboardFormatAvailable(CF_DIB) || HasFilePayload() || HasAnyPptNativeFormat())
                return false;
            return IsClipboardFormatAvailable(CF_UNICODETEXT) ||
                   (CF_HTML != 0 && IsClipboardFormatAvailable(CF_HTML)) ||
                   (CF_RTF != 0 && IsClipboardFormatAvailable(CF_RTF));
        }

        /// <summary>
        /// Zero-lock (~1us) check for a remote-synced table without CF_DIB (e.g. LibreOffice Calc / RDP / RustDesk /
        /// CloudDeck syncing HTML Format or ElinkVdagent syncing Rich Text Format + CF_UNICODETEXT without image).
        /// Plain-text-only copies (Notepad/Terminal/logs without RTF/HTML) return false with zero network overhead.
        /// </summary>
        public static bool HasRemoteTextTableCandidate()
        {
            if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return false;
            if ((CF_HTML == 0 || !IsClipboardFormatAvailable(CF_HTML)) &&
                (CF_RTF == 0 || !IsClipboardFormatAvailable(CF_RTF))) return false;
            return !IsClipboardFormatAvailable(CF_DIB) && !HasFilePayload() && !HasAnyPptNativeFormat();
        }

        /// <summary>
        /// Zero-lock kernel pre-filter for online &amp; Word/WPS Writer table auto-imaging.
        /// </summary>
        public static bool ShouldSkipBeforeOpen(bool forceManual, out string skipReason)
        {
            skipReason = "";
            if (forceManual) return false;
            if (CF_OIME_STRICT_PASTE != 0 && IsClipboardFormatAvailable(CF_OIME_STRICT_PASTE)) { skipReason = "oime-strict-paste"; return true; }
            if (CF_OIME_INTERNAL != 0 && IsClipboardFormatAvailable(CF_OIME_INTERNAL)) { skipReason = "oime-internal"; return true; }
            if (CF_OIME_WRITE_ORIGIN != 0 && IsClipboardFormatAvailable(CF_OIME_WRITE_ORIGIN)) { skipReason = "oime-remote-write"; return true; }
            if (CF_EXCLUDE_MONITOR != 0 && IsClipboardFormatAvailable(CF_EXCLUDE_MONITOR)) { skipReason = "exclude-monitor"; return true; }
            if (HasFilePayload()) { skipReason = "file-drop"; return true; }
            if (HasAnyPptNativeFormat()) { skipReason = "ppt-native"; return true; }
            if (IsClipboardFormatAvailable(CF_DIB) || IsClipboardFormatAvailable(CF_DIBV5) ||
                IsClipboardFormatAvailable(CF_BITMAP) || (CF_PNG != 0 && IsClipboardFormatAvailable(CF_PNG)))
            {
                skipReason = "existing-image";
                return true;
            }
            bool hasHtml = (CF_HTML != 0 && IsClipboardFormatAvailable(CF_HTML)) ||
                           (CF_TEXT_HTML != 0 && IsClipboardFormatAvailable(CF_TEXT_HTML));
            if (!hasHtml && (IsClipboardFormatAvailable(CF_ENHMETAFILE) || IsClipboardFormatAvailable(CF_METAFILEPICT)))
            {
                skipReason = "existing-metafile";
                return true;
            }
            if (!hasHtml && !IsClipboardFormatAvailable(CF_UNICODETEXT))
            {
                skipReason = "no-text-or-html";
                return true;
            }
            return false;
        }

        public static bool IsPureImageClipboardStillMatching(IntPtr hwnd, int expectedDibLen, int expectedPngLen)
        {
            if (expectedDibLen <= 0 && expectedPngLen <= 0) return false;
            if (IsClipboardFormatAvailable(CF_UNICODETEXT) || (CF_HTML != 0 && IsClipboardFormatAvailable(CF_HTML)) || IsClipboardFormatAvailable(CF_HDROP))
                return false;
            bool hasDib = IsClipboardFormatAvailable(CF_DIB);
            bool hasPng = CF_PNG != 0 && IsClipboardFormatAvailable(CF_PNG);
            if (!hasDib && !hasPng) return false;
            if (!Win32Native.OpenClipboardRetry(hwnd, 3, 5)) return false;
            try
            {
                if (expectedPngLen > 0 && hasPng && MatchesHandleSize(CF_PNG, expectedPngLen)) return true;
                if (expectedDibLen > 0 && hasDib && MatchesHandleSize(CF_DIB, expectedDibLen)) return true;
                return false;
            }
            finally { Win32Native.CloseClipboard(); }
        }

        private static bool MatchesHandleSize(uint fmt, int expectedLen)
        {
            IntPtr h = Win32Native.GetClipboardData(fmt);
            if (h == IntPtr.Zero) return false;
            ulong sz = Win32Native.GlobalSize(h).ToUInt64();
            return sz >= (ulong)expectedLen && sz <= (ulong)expectedLen + 64UL;
        }

        // --- Process & Target Classification ---
        private static string NormalizeProcessName(string procName)
        {
            if (string.IsNullOrWhiteSpace(procName)) return "";
            string clean = procName.Trim();
            return clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? clean.Substring(0, clean.Length - 4) : clean;
        }

        public static bool IsWordProcessorProcess(string procName) { return !string.IsNullOrEmpty(procName) && WordProcessorProcesses.Contains(NormalizeProcessName(procName)); }
        public static bool IsLocalSpreadsheetProcess(string procName) { return !string.IsNullOrEmpty(procName) && LocalSheetBlocklist.Contains(NormalizeProcessName(procName)); }
        public static bool IsLocalOfficeProcess(string procName) { return !string.IsNullOrEmpty(procName) && LocalOfficeProcesses.Contains(NormalizeProcessName(procName)); }
        public static bool IsRemoteDesktopClipboardOwner(string procName)
        {
            string c = NormalizeProcessName(procName);
            if (c.Length == 0) return false;
            return RemoteDesktopOwnerProcesses.Contains(c) ||
                   c.StartsWith("elink", StringComparison.OrdinalIgnoreCase) ||
                   c.StartsWith("ecloud", StringComparison.OrdinalIgnoreCase) ||
                   c.StartsWith("ctyun", StringComparison.OrdinalIgnoreCase) ||
                   c.StartsWith("clouddeck", StringComparison.OrdinalIgnoreCase) ||
                   c.StartsWith("rustdesk", StringComparison.OrdinalIgnoreCase);
        }
        public static bool IsRemoteClipboardOwner(string procName)
        {
            string c = NormalizeProcessName(procName);
            return c.Length > 0 && (IsRemoteDesktopClipboardOwner(c) || SystemOrImeOwnerProcesses.Contains(c));
        }
        public static bool IsRemoteViewerProcess(string procName)
        {
            string c = NormalizeProcessName(procName);
            if (c.Length == 0) return false;
            return RemoteForegroundBlocklist.Contains(c) ||
                   c.StartsWith("elinkclient", StringComparison.OrdinalIgnoreCase) ||
                   c.StartsWith("clouddeck", StringComparison.OrdinalIgnoreCase) ||
                   c.StartsWith("rustdesk", StringComparison.OrdinalIgnoreCase);
        }
        public static bool IsRemoteClipboardSource(string ownerProc, string fgProc)
        {
            if (IsRemoteDesktopClipboardOwner(ownerProc)) return true;
            return string.IsNullOrEmpty(NormalizeProcessName(ownerProc)) && IsRemoteViewerProcess(fgProc);
        }
        public static bool IsBrowserOrWebHostProcess(string procName) { string c = NormalizeProcessName(procName); return c.Length > 0 && BrowserHostProcesses.Contains(c); }
        public static bool IsTitleSensitiveTargetProcess(string procName) { return IsBrowserOrWebHostProcess(procName) || IsHybridChatAndDocProcess(procName); }

        public static bool IsTransientOverlayOrSelfProcess(string procName)
        {
            string c = NormalizeProcessName(procName);
            return c.Length == 0 || TransientOverlayProcesses.Contains(c) ||
                   c.StartsWith("doubaoime", StringComparison.OrdinalIgnoreCase) ||
                   c.StartsWith("sogouime", StringComparison.OrdinalIgnoreCase) ||
                   c.StartsWith("baiduime", StringComparison.OrdinalIgnoreCase) ||
                   c.StartsWith("qqime", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsHardFullLosslessProcess(string procName)
        {
            string c = NormalizeProcessName(procName);
            return c.Length == 0 || HardFullLosslessProcesses.Contains(c) || IsRemoteClipboardOwner(c) || IsRemoteViewerProcess(c);
        }

        public static bool IsHybridChatAndDocProcess(string procName)
        {
            string c = NormalizeProcessName(procName);
            return c.Length > 0 && (HybridChatAndDocProcesses.Contains(c) || c.StartsWith("WXWork", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsWeChatEmbeddedWebHost(string cleanProc)
        {
            return cleanProc.Equals("WeChatAppEx", StringComparison.OrdinalIgnoreCase) ||
                   cleanProc.Equals("WeixinAppEx", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsDedicatedPureImageAppProcess(string cleanProc)
        {
            if (string.IsNullOrEmpty(cleanProc) || IsWeChatEmbeddedWebHost(cleanProc)) return false;
            return DedicatedPureImageProcesses.Contains(cleanProc) ||
                   cleanProc.StartsWith("Weixin", StringComparison.OrdinalIgnoreCase) ||
                   cleanProc.StartsWith("WeChat", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsChatAppProcess(string procName)
        {
            string c = NormalizeProcessName(procName);
            if (c.Length == 0 || IsWeChatEmbeddedWebHost(c)) return false;
            return IsDedicatedPureImageAppProcess(c) || IsHybridChatAndDocProcess(c);
        }

        // 1-slot hot-path cache for (procName, rawWindowTitle) -> ShouldProjectPureImageForTarget (<0.2us repeat hit)
        private static readonly object TargetEvalCacheLock = new object();
        private static string _lastEvalProc, _lastEvalTitle;
        private static bool _lastEvalPure;

        /// <summary>
        /// Single-source-of-truth clipboard projection policy (SnapDeck v3.3.12):
        /// - Remote-synced tables (Elink / RustDesk / CloudDeck / RDP) NEVER mutate the system clipboard on passive
        ///   arrival, idle foreground state, or passive window/tab switches -> zero reverse Elink clipboard echo
        ///   back to the source PC, preserving WPS/Excel CutCopyMode marching ants and editable paste!
        /// - Passive arrival/focus on a pure-image target only performs read-only in-memory prewarm (24bpp DIB + PNG
        ///   + original editable snapshot). Only an actual chord or selection of Paste can initiate a projection.
        ///   The coordinator separately validates continuations against the original paste.
        /// - Once projected by a real paste on this machine, returning to a local lossless app restores FULL_LOSSLESS,
        ///   while returning to a remote viewer (ElinkClient/RustDesk/CloudDeck/mstsc) performs zero reverse bounce.
        /// </summary>
        public static bool IsExplicitPasteIntentTrigger(ProjectionTrigger trigger)
        {
            return trigger == ProjectionTrigger.PasteKeyIntent || trigger == ProjectionTrigger.MenuPasteCommand;
        }

        public static ProjectionAction EvaluateProjectionAction(
            bool isRemoteTable,
            bool hasMaterializedCache,
            bool isCurrentlyPureImage,
            bool targetWantsPureImage,
            bool targetIsRemoteViewer,
            ProjectionTrigger trigger)
        {
            if (isRemoteTable)
            {
                if (targetWantsPureImage)
                {
                    if (isCurrentlyPureImage) return ProjectionAction.None;
                    if (IsExplicitPasteIntentTrigger(trigger)) return ProjectionAction.ProjectPureImage;
                    return hasMaterializedCache ? ProjectionAction.None : ProjectionAction.MemoryPrewarmOnly;
                }
                if (isCurrentlyPureImage && !targetIsRemoteViewer)
                    return ProjectionAction.RestoreFullLossless;
                return ProjectionAction.None;
            }

            if (targetWantsPureImage)
                return isCurrentlyPureImage ? ProjectionAction.None : ProjectionAction.ProjectPureImage;
            return isCurrentlyPureImage ? ProjectionAction.RestoreFullLossless : ProjectionAction.None;
        }

        /// <summary>
        /// 5-tier safety-first target classifier: returns true ONLY when foreground window/tab is an
        /// AI chat or IM chat input box where coexisting text/HTML would cause paste-as-text instead of image.
        /// </summary>
        public static bool ShouldProjectPureImageForTarget(string procName, string windowTitle)
        {
            string pKey = procName ?? "";
            string tKey = windowTitle ?? "";
            lock (TargetEvalCacheLock)
            {
                if (string.Equals(_lastEvalProc, pKey, StringComparison.Ordinal) &&
                    string.Equals(_lastEvalTitle, tKey, StringComparison.Ordinal))
                    return _lastEvalPure;
            }
            bool res = EvaluateShouldProjectPureImage(pKey, tKey);
            lock (TargetEvalCacheLock)
            {
                _lastEvalProc = pKey;
                _lastEvalTitle = tKey;
                _lastEvalPure = res;
            }
            return res;
        }

        private static bool EvaluateShouldProjectPureImage(string procName, string windowTitle)
        {
            string clean = NormalizeProcessName(procName);
            if (clean.Length == 0 || IsTransientOverlayOrSelfProcess(clean) || IsHardFullLosslessProcess(clean))
                return false;
            if (IsDedicatedPureImageAppProcess(clean)) return true;

            if (IsHybridChatAndDocProcess(clean))
            {
                string cleanTitle = NormalizeWindowTitle(windowTitle);
                if (clean.Equals("Doubao", StringComparison.OrdinalIgnoreCase) ||
                    clean.Equals("DoubaoDesktop", StringComparison.OrdinalIgnoreCase) ||
                    clean.Equals("DoubaoApp", StringComparison.OrdinalIgnoreCase))
                {
                    string[] segs = SplitTitleSegments(cleanTitle);
                    if (segs.Length >= 2)
                    {
                        string last = segs[segs.Length - 1];
                        if (last.Equals("豆包", StringComparison.OrdinalIgnoreCase) || last.Equals("Doubao", StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
                return !HasOnlineDocKeywordOrExtension(cleanTitle);
            }

            return IsBrowserOrWebHostProcess(clean) && IsPureImageBrowserTabTitle(windowTitle);
        }

        private static string NormalizeWindowTitle(string rawTitle)
        {
            if (string.IsNullOrEmpty(rawTitle)) return "";
            bool hasZw = false;
            for (int i = 0; i < rawTitle.Length; i++)
            {
                char ch = rawTitle[i];
                if (ch == '\u200B' || ch == '\u200C' || ch == '\u200D' || ch == '\uFEFF') { hasZw = true; break; }
            }
            if (!hasZw) return rawTitle.Trim();
            StringBuilder sb = new StringBuilder(rawTitle.Length);
            for (int i = 0; i < rawTitle.Length; i++)
            {
                char ch = rawTitle[i];
                if (ch != '\u200B' && ch != '\u200C' && ch != '\u200D' && ch != '\uFEFF') sb.Append(ch);
            }
            return sb.ToString().Trim();
        }

        public static string StripBrowserTitleSuffix(string rawTitle)
        {
            string s = NormalizeWindowTitle(rawTitle);
            return s.Length == 0 ? "" : RxBrowserSuffix.Replace(s, "").Trim();
        }

        private static string[] SplitTitleSegments(string pageTitle)
        {
            if (string.IsNullOrEmpty(pageTitle)) return EmptyStrings;
            string[] raw = pageTitle.Split(TitleSegSeps, StringSplitOptions.RemoveEmptyEntries);
            List<string> cleaned = new List<string>(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                string part = raw[i].Trim();
                if (i == 0 && part.Length > 0) part = RxUnreadPrefix.Replace(part, "").Trim();
                if (part.Length > 0) cleaned.Add(part);
            }
            return cleaned.ToArray();
        }

        private static readonly string[] EmptyStrings = new string[0];

        private static bool ContainsAnyIgnoreCase(string text, string[] needles)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < needles.Length; i++)
                if (text.IndexOf(needles[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static bool HasOnlineDocKeywordOrExtension(string text)
        {
            return !string.IsNullOrEmpty(text) && (RxDocExt.IsMatch(text) || ContainsAnyIgnoreCase(text, HybridOnlineDocKeywords));
        }

        private static bool MatchesHostPrefix(string seg, string[] hosts)
        {
            if (string.IsNullOrEmpty(seg)) return false;
            string s = seg.Trim();
            if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(8);
            else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(7);
            for (int i = 0; i < hosts.Length; i++)
            {
                string h = hosts[i];
                if (s.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                    s.StartsWith(h + "/", StringComparison.OrdinalIgnoreCase) ||
                    s.StartsWith(h + "?", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool IsOnlineDocBrandSegment(string seg)
        {
            if (string.IsNullOrEmpty(seg)) return false;
            if (OnlineDocExactBrands.Contains(seg)) return true;
            string s = seg.Trim();
            if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(8);
            else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(7);
            for (int i = 0; i < OnlineDocPrefixes.Length; i++)
                if (s.StartsWith(OnlineDocPrefixes[i], StringComparison.OrdinalIgnoreCase)) return true;
            return seg.StartsWith("Notion", StringComparison.OrdinalIgnoreCase) &&
                   (seg.Length == 6 || seg[6] == ' ' || seg[6] == '–' || seg[6] == '-' || seg[6] == ':');
        }

        private static bool IsPureAiChatBrandSegment(string seg)
        {
            if (string.IsNullOrEmpty(seg)) return false;
            if (PureAiChatExactBrands.Contains(seg) || MatchesHostPrefix(seg, PureAiChatHosts)) return true;
            for (int i = 0; i < PureAiChatCompactPrefixes.Length; i++)
            {
                string pfx = PureAiChatCompactPrefixes[i];
                if (seg.StartsWith(pfx, StringComparison.OrdinalIgnoreCase))
                {
                    if (pfx == "豆包 " && seg.Length > 3)
                    {
                        string rest = seg.Substring(3).TrimStart();
                        if (!rest.StartsWith("AI", StringComparison.OrdinalIgnoreCase) &&
                            !rest.StartsWith("Chat", StringComparison.OrdinalIgnoreCase) &&
                            !rest.StartsWith("网页", StringComparison.OrdinalIgnoreCase))
                            continue;
                    }
                    return true;
                }
            }
            return false;
        }

        private static bool IsPureWebImBrandSegment(string seg)
        {
            if (string.IsNullOrEmpty(seg)) return false;
            if (PureWebImExactBrands.Contains(seg)) return true;
            return seg.StartsWith("Telegram Web", StringComparison.OrdinalIgnoreCase) ||
                   (seg.StartsWith("WhatsApp", StringComparison.OrdinalIgnoreCase) && (seg.Length == 8 || seg[8] == ' ')) ||
                   seg.StartsWith("微信文件传输助手", StringComparison.OrdinalIgnoreCase) ||
                   seg.StartsWith("微信网页版", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsHybridWebChatOk(string seg, string pageTitle)
        {
            return !string.IsNullOrEmpty(seg) && HybridWebChatExactBrands.Contains(seg) &&
                   !HasOnlineDocKeywordOrExtension(pageTitle) && !ContainsAnyIgnoreCase(pageTitle, WebPortalExclusions);
        }

        public static bool IsPureImageBrowserTabTitle(string rawWindowTitle)
        {
            string pageTitle = StripBrowserTitleSuffix(rawWindowTitle);
            if (string.IsNullOrEmpty(pageTitle)) return false;
            string[] segs = SplitTitleSegments(pageTitle);
            if (segs.Length == 0) return false;

            if (segs.Length >= 2)
            {
                string last = segs[segs.Length - 1];
                if (IsOnlineDocBrandSegment(last)) return false;
                if (IsPureAiChatBrandSegment(last) || IsPureWebImBrandSegment(last) || IsHybridWebChatOk(last, pageTitle)) return true;
            }

            string first = segs[0];
            if (IsOnlineDocBrandSegment(first)) return false;
            if (IsPureAiChatBrandSegment(first) || IsPureWebImBrandSegment(first) || IsHybridWebChatOk(first, pageTitle)) return true;

            if (segs.Length >= 3)
            {
                for (int i = 1; i < segs.Length - 1; i++) if (IsOnlineDocBrandSegment(segs[i])) return false;
                for (int i = 1; i < segs.Length - 1; i++)
                    if (IsPureWebImBrandSegment(segs[i]) || IsHybridWebChatOk(segs[i], pageTitle)) return true;
            }
            return false;
        }

        // --- Fast Cached Window & Process Queries (< 3us hot path) ---
        public static string GetFormatNameSafe(uint format)
        {
            if (format < 0xC000) return "CF_" + format.ToString();
            StringBuilder sb = new StringBuilder(256);
            int len = Win32Native.GetClipboardFormatName(format, sb, sb.Capacity);
            return len > 0 ? sb.ToString() : ("FMT_" + format.ToString());
        }

        [ThreadStatic] private static StringBuilder _tlsTitleBuf;

        public static string GetWindowTitleSafe(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "";
            try
            {
                StringBuilder sb = _tlsTitleBuf ?? (_tlsTitleBuf = new StringBuilder(512));
                sb.Length = 0;
                int got = Win32Native.InternalGetWindowText(hwnd, sb, sb.Capacity);
                return got > 0 ? sb.ToString(0, got) : "";
            }
            catch { return ""; }
        }

        public static string GetProcessNameByPid(uint pid)
        {
            if (pid == 0) return "";
            long now = DateTime.UtcNow.Ticks;
            lock (PidCacheLock)
            {
                PidCacheEntry cached;
                if (PidCache.TryGetValue(pid, out cached) && (now - cached.Ticks) < PidCacheTtlTicks)
                    return cached.Name;
            }

            string name = "";
            try
            {
                IntPtr hProc = Win32Native.OpenProcess(Win32Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc != IntPtr.Zero)
                {
                    try
                    {
                        StringBuilder sb = new StringBuilder(512);
                        int size = sb.Capacity;
                        if (Win32Native.QueryFullProcessImageName(hProc, 0, sb, ref size) && size > 0)
                            name = Path.GetFileNameWithoutExtension(sb.ToString());
                    }
                    finally { Win32Native.CloseHandle(hProc); }
                }
                if (string.IsNullOrEmpty(name))
                {
                    try { using (Process p = Process.GetProcessById((int)pid)) { name = p.ProcessName; } }
                    catch { }
                }
            }
            catch { }

            // Cache both positive and negative (protected/elevated PID) lookups with 5s TTL so hot paths stay <3us
            lock (PidCacheLock)
            {
                if (PidCache.Count >= 128) PidCache.Clear();
                PidCache[pid] = new PidCacheEntry { Name = name ?? "", Ticks = now };
            }
            return name ?? "";
        }

        public static string GetProcessNameFromWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "";
            uint pid;
            Win32Native.GetWindowThreadProcessId(hwnd, out pid);
            return GetProcessNameByPid(pid);
        }

        public static ForegroundWindowInfo GetForegroundWindowInfo(IntPtr hwnd, bool isTitleChangeOnly = false)
        {
            ForegroundWindowInfo info = new ForegroundWindowInfo { Hwnd = hwnd, ProcessName = "", WindowTitle = "", IsTitleChangeOnly = isTitleChangeOnly };
            if (hwnd == IntPtr.Zero) return info;
            uint pid;
            Win32Native.GetWindowThreadProcessId(hwnd, out pid);
            info.ProcessId = pid;
            info.ProcessName = GetProcessNameByPid(pid);
            info.WindowTitle = GetWindowTitleSafe(hwnd);
            return info;
        }

        public static ForegroundWindowInfo GetCurrentForegroundWindowInfo() { return GetForegroundWindowInfo(Win32Native.GetForegroundWindow(), false); }
        public static string GetCurrentForegroundProcessName() { return GetProcessNameFromWindow(Win32Native.GetForegroundWindow()); }
        public static string GetClipboardOwnerProcessName() { return GetProcessNameFromWindow(Win32Native.GetClipboardOwner()); }

        public static bool IsSourceAllowed(bool browserOnly, bool forceManual, out string ownerProc, out string fgProc, out string rejectReason)
        {
            ownerProc = GetClipboardOwnerProcessName();
            fgProc = GetCurrentForegroundProcessName();
            rejectReason = "";
            return forceManual || ValidateCapturedSource(browserOnly, ownerProc, fgProc, out rejectReason);
        }

        public static bool ValidateCapturedSource(bool browserOnly, string ownerProc, string fgProc, out string rejectReason)
        {
            rejectReason = "";
            string normOwner = NormalizeProcessName(ownerProc);
            string normFg = NormalizeProcessName(fgProc);
            if (!string.IsNullOrEmpty(normOwner) && IsRemoteClipboardOwner(normOwner)) { rejectReason = "remote-owner:" + ownerProc; return false; }
            if (!string.IsNullOrEmpty(normFg) && (IsRemoteClipboardOwner(normFg) || IsRemoteViewerProcess(normFg))) { rejectReason = "remote-fg:" + fgProc; return false; }

            if (!string.IsNullOrEmpty(normOwner))
            {
                if (LocalSheetBlocklist.Contains(normOwner)) { rejectReason = "local-sheet:" + ownerProc; return false; }
                if (LocalPresentationBlocklist.Contains(normOwner)) { rejectReason = "local-ppt:" + ownerProc; return false; }
            }
            if (!IsWordProcessorProcess(normOwner))
            {
                if (!string.IsNullOrEmpty(normFg) && LocalSheetBlocklist.Contains(normFg)) { rejectReason = "local-sheet:" + fgProc; return false; }
                if (!string.IsNullOrEmpty(normFg) && LocalPresentationBlocklist.Contains(normFg)) { rejectReason = "local-ppt:" + fgProc; return false; }
            }

            if (browserOnly)
            {
                bool fgOk = !string.IsNullOrEmpty(normFg) && (BrowserAllowlist.Contains(normFg) || WordProcessorProcesses.Contains(normFg));
                bool ownerOk = !string.IsNullOrEmpty(normOwner) && (BrowserAllowlist.Contains(normOwner) || WordProcessorProcesses.Contains(normOwner));
                if (!fgOk && !ownerOk) { rejectReason = string.Format("non-browser(fg={0},owner={1})", fgProc, ownerProc); return false; }
            }
            return true;
        }

        private static bool IsNonHGlobalOrGdiFormat(uint fmt)
        {
            return fmt == CF_BITMAP || fmt == CF_METAFILEPICT || fmt == CF_PALETTE || fmt == CF_ENHMETAFILE || (fmt >= 0x0080 && fmt <= 0x008E);
        }

        private static bool IsSyntheticMarkerFormat(uint f)
        {
            return f == CF_EXCLUDE_MONITOR || f == CF_CAN_INCLUDE_HISTORY || f == CF_CAN_UPLOAD_CLOUD ||
                   f == CF_OIME_WRITE_ORIGIN || f == CF_OIME_INTERNAL || f == CF_OIME_STRICT_PASTE;
        }

        private static string DecodeUnicodeClipboardText(byte[] raw, out byte[] normalizedBytes)
        {
            normalizedBytes = NormalizeUnicodeClipboardBytes(raw);
            if (normalizedBytes == null || normalizedBytes.Length < 2) return "";
            string s = Encoding.Unicode.GetString(normalizedBytes);
            int z = s.IndexOf('\0');
            return z >= 0 ? s.Substring(0, z) : s;
        }

        // --- Accurate Excel/WPS RFC-4180 TSV Logical Grid Counter (Single-Cell Anti-False-Positive) ---
        public static void CountExcelTsvDimensions(string plainText, out int rows, out int cols, out bool hasNonWhitespace)
        {
            rows = 0; cols = 0; hasNonWhitespace = false;
            if (string.IsNullOrEmpty(plainText)) return;

            // Trim a single trailing \r\n or \n appended by Excel/WPS on every copy
            int end = plainText.Length;
            if (end > 0 && plainText[end - 1] == '\n') end--;
            if (end > 0 && plainText[end - 1] == '\r') end--;
            if (end <= 0) return;

            int curCols = 1;
            int maxCols = 1;
            int rowCount = 1;
            bool inQuotes = false;
            bool atFieldStart = true;

            for (int i = 0; i < end; i++)
            {
                char ch = plainText[i];
                if (!hasNonWhitespace && !char.IsWhiteSpace(ch) && ch != '"') hasNonWhitespace = true;

                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < end && plainText[i + 1] == '"') { i++; hasNonWhitespace = true; }
                        else { inQuotes = false; }
                    }
                    continue;
                }

                if (atFieldStart && ch == '"')
                {
                    inQuotes = true;
                    atFieldStart = false;
                    continue;
                }

                if (ch == '\t')
                {
                    curCols++;
                    if (curCols > maxCols) maxCols = curCols;
                    atFieldStart = true;
                }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < end && plainText[i + 1] == '\n') i++;
                    rowCount++;
                    curCols = 1;
                    atFieldStart = true;
                }
                else
                {
                    atFieldStart = false;
                }
            }

            if (!hasNonWhitespace) return;
            rows = rowCount;
            cols = maxCols;
        }

        public static bool IsMultiCellSpreadsheetText(string plainText, bool includeSingleCell, out int rows, out int cols)
        {
            bool hasContent;
            CountExcelTsvDimensions(plainText, out rows, out cols, out hasContent);
            if (!hasContent || rows <= 0 || cols <= 0) return false;
            // Reject tab-indented source code (every non-empty line begins with '\t', e.g. "\tint a = 1;\r\n\tint b = 2;")
            if (cols >= 2 && LooksLikeTabIndentedCode(plainText)) { rows = 0; cols = 0; return false; }
            return (rows * cols > 1) || includeSingleCell;
        }

        private static bool LooksLikeTabIndentedCode(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int nonEmpty = 0, leadingTab = 0, codeCue = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i];
                if (string.IsNullOrWhiteSpace(ln)) continue;
                nonEmpty++;
                if (ln[0] == '\t')
                {
                    leadingTab++;
                    string trimmed = ln.Trim();
                    if (trimmed.EndsWith(";") || trimmed.EndsWith("{") || trimmed.EndsWith("}") ||
                        trimmed.StartsWith("//") || trimmed.StartsWith("/*") || trimmed.IndexOf("=>", StringComparison.Ordinal) >= 0)
                        codeCue++;
                }
            }
            return nonEmpty > 0 && leadingTab == nonEmpty && (codeCue > 0 || nonEmpty >= 1 && !HasInternalTabAfterContent(lines));
        }

        private static bool HasInternalTabAfterContent(string[] lines)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i];
                if (string.IsNullOrWhiteSpace(ln)) continue;
                int p = 0;
                while (p < ln.Length && ln[p] == '\t') p++;
                if (p < ln.Length && ln.IndexOf('\t', p) > p) return true;
            }
            return false;
        }

        private static bool HtmlHasAtLeastCells(string html, int minCells)
        {
            if (string.IsNullOrEmpty(html) || !QuickContainsTableTag(html)) return false;
            int count = 0;
            int pos = 0;
            while (pos < html.Length)
            {
                int idx = html.IndexOf('<', pos);
                if (idx < 0 || idx + 3 >= html.Length) break;
                char c1 = char.ToLowerInvariant(html[idx + 1]);
                char c2 = char.ToLowerInvariant(html[idx + 2]);
                char c3 = html[idx + 3];
                if (c1 == 't' && (c2 == 'd' || c2 == 'h') && (c3 == '>' || char.IsWhiteSpace(c3)))
                {
                    count++;
                    if (count >= minCells) return true;
                }
                pos = idx + 1;
            }
            return false;
        }

        /// <summary>
        /// 100% READ-ONLY ultra-fast whitelisted snapshot for local desktop spreadsheets (WPS ET / Excel / Calc).
        /// - NEVER calls EmptyClipboard() (preserves CutCopyMode / marching ants / formulas!).
        /// - Strictly skips slow OLE/metafile formats (Embed Source, Link Source, CF_METAFILEPICT, etc.).
        /// - Reads CF_UNICODETEXT FIRST (~0.2ms): immediately aborts on single-cell plain text/numbers/Alt+Enter
        ///   without touching CF_DIB or HTML Format!
        /// - Extracts crisp 24bpp white-bg CF_DIB + PNG (reusing native PNG/CF_DIB/CF_BITMAP, falling back to
        ///   FastGdiTableRenderer only when no valid native bitmap exists).
        /// </summary>
        public static bool TryCaptureLocalSheetWhitelist(
            IntPtr hwnd,
            uint expectedSeq,
            AppSettings settings,
            out ClipboardSnapshot snapshot,
            out byte[] dibBytes,
            out byte[] pngBytes,
            out int rows,
            out int cols,
            out string skipReason)
        {
            snapshot = null; dibBytes = null; pngBytes = null; rows = 0; cols = 0; skipReason = "";
            bool includeSingleCell = settings != null && settings.IncludeSingleCell;
            if (expectedSeq != 0 && GetClipboardSequenceNumber() != expectedSeq) { skipReason = "seq-changed"; return false; }

            byte[] rawPng = null, rawDib = null;
            Bitmap hBitmapCopy = null;
            ClipboardSnapshot snap = null;

            if (!Win32Native.OpenClipboardRetry(hwnd, 4, 5)) { skipReason = "clipboard-busy"; return false; }
            try
            {
                uint curSeq = GetClipboardSequenceNumber();
                if (expectedSeq != 0 && curSeq != expectedSeq) { skipReason = "seq-changed"; return false; }
                if (HasFilePayload() || HasAnyPptNativeFormat()) { skipReason = "non-sheet"; return false; }

                // Step 1: Read CF_UNICODETEXT FIRST (~0.2ms) for instant single-cell rejection before touching CF_DIB!
                byte[] textBytes = IsClipboardFormatAvailable(CF_UNICODETEXT) ? Win32Native.TryReadClipboardHGlobalBytes(CF_UNICODETEXT) : null;
                byte[] normTextBytes = null;
                string plainText = textBytes != null ? DecodeUnicodeClipboardText(textBytes, out normTextBytes) : "";

                bool multiCellOk = IsMultiCellSpreadsheetText(plainText, includeSingleCell, out rows, out cols);
                byte[] htmlBytes = null;
                if (!multiCellOk)
                {
                    // If plainText had actual scalar content (1x1 cell such as "政企部" or "128.5" or single-cell Alt+Enter), reject immediately!
                    if (rows == 1 && cols == 1)
                    {
                        skipReason = "single-cell";
                        return false;
                    }
                    // Empty-text bordered grid? Check HTML Format as fallback.
                    if (CF_HTML != 0 && IsClipboardFormatAvailable(CF_HTML))
                    {
                        htmlBytes = Win32Native.TryReadClipboardHGlobalBytes(CF_HTML);
                        ParsedCfHtml parsed = ParseCfHtml(htmlBytes);
                        if (parsed == null || !HtmlHasAtLeastCells(parsed.FullHtml ?? parsed.FragmentHtml, includeSingleCell ? 1 : 2))
                        {
                            skipReason = "single-cell-or-empty";
                            return false;
                        }
                        rows = Math.Max(1, rows); cols = Math.Max(2, cols);
                    }
                    else
                    {
                        skipReason = "single-cell-or-empty";
                        return false;
                    }
                }

                snap = new ClipboardSnapshot
                {
                    SequenceNumber = curSeq,
                    OwnerProcess = GetClipboardOwnerProcessName(),
                    ForegroundProcess = GetCurrentForegroundProcessName(),
                    PlainText = plainText
                };

                // Step 2: Read ONLY whitelisted fast editable formats in original Win32 order (0 slow OLE/Metafile!)
                uint fmt = 0;
                while ((fmt = Win32Native.EnumClipboardFormats(fmt)) != 0)
                {
                    if (IsNonHGlobalOrGdiFormat(fmt) || IsSyntheticMarkerFormat(fmt) || fmt == CF_TEXT || fmt == CF_OEMTEXT ||
                        fmt == CF_DIB || fmt == CF_DIBV5 || fmt == CF_PNG)
                        continue;

                    if (fmt == CF_UNICODETEXT)
                    {
                        if (normTextBytes == null || normTextBytes.Length == 0) { skipReason = "unreadable-text"; return false; }
                        snap.Entries.Add(new ClipboardEntry { Format = CF_UNICODETEXT, FormatName = "CF_13", Data = normTextBytes });
                        continue;
                    }
                    if (fmt == CF_LOCALE)
                    {
                        byte[] loc = Win32Native.TryReadClipboardHGlobalBytes(CF_LOCALE, 64);
                        if (loc != null) snap.Entries.Add(new ClipboardEntry { Format = CF_LOCALE, FormatName = "CF_16", Data = loc });
                        continue;
                    }

                    string fname = GetFormatNameSafe(fmt);
                    if (!LocalSheetEditableWhitelist.Contains(fname)) continue;

                    byte[] data = (fmt == CF_HTML && htmlBytes != null) ? htmlBytes : Win32Native.TryReadClipboardHGlobalBytes(fmt);
                    if (data == null || data.Length == 0) { skipReason = "unreadable-editable-format"; return false; }

                    snap.Entries.Add(new ClipboardEntry { Format = fmt, FormatName = fname, Data = data });
                    if (fmt == CF_HTML) snap.HtmlFormatBytes = data;
                    else if (fmt == CF_TEXT_HTML) snap.RawTextHtmlBytes = data;
                }

                if (snap.Entries.Count == 0) { skipReason = "no-editable-entries"; return false; }

                // Step 3: Read ONLY ONE native raster image format (priority: PNG -> CF_DIB -> CF_BITMAP)
                if (CF_PNG != 0 && IsClipboardFormatAvailable(CF_PNG))
                    rawPng = Win32Native.TryReadClipboardHGlobalBytes(CF_PNG);
                if (rawPng == null && IsClipboardFormatAvailable(CF_DIB))
                    rawDib = Win32Native.TryReadClipboardHGlobalBytes(CF_DIB);
                if (rawPng == null && rawDib == null && IsClipboardFormatAvailable(CF_BITMAP))
                {
                    IntPtr hBmp = Win32Native.GetClipboardData(CF_BITMAP);
                    if (hBmp != IntPtr.Zero)
                    {
                        try { hBitmapCopy = Image.FromHbitmap(hBmp); } catch { }
                    }
                }
            }
            catch (Exception ex) { skipReason = "read-error:" + ex.Message; return false; }
            finally { Win32Native.CloseClipboard(); }

            // Step 4 (OUTSIDE OpenClipboard lock!): normalize bitmap to crisp 24bpp white-bg DIB + PNG
            try
            {
                if (rawPng != null && rawPng.Length > 8)
                {
                    dibBytes = ConvertPngToWhiteBgDib24(rawPng);
                    pngBytes = rawPng;
                }
                else if (rawDib != null && rawDib.Length >= 40)
                {
                    using (Bitmap bmp = DecodeDibToBitmap(rawDib))
                    {
                        if (bmp != null) EncodeBitmap24ToDibAndPng(bmp, out dibBytes, out pngBytes);
                    }
                }
                else if (hBitmapCopy != null)
                {
                    using (hBitmapCopy)
                    {
                        EncodeBitmap24ToDibAndPng(hBitmapCopy, out dibBytes, out pngBytes);
                    }
                    hBitmapCopy = null;
                }

                // Fallback: render from HTML via FastGdiTableRenderer if no native bitmap was available (e.g. Calc)
                if ((dibBytes == null || dibBytes.Length < 40) && snap != null)
                {
                    string html = ExtractCandidateTableHtml(snap);
                    if (!string.IsNullOrEmpty(html))
                    {
                        RenderResult rr = FastGdiTableRenderer.RenderTableHtml(html, settings ?? new AppSettings(), true);
                        if (rr != null && !rr.Skipped && (rr.DibBytes != null || rr.PngBytes != null))
                        {
                            dibBytes = rr.DibBytes ?? ConvertPngToWhiteBgDib24(rr.PngBytes);
                            pngBytes = rr.PngBytes;
                            if (rr.Rows > 0) rows = rr.Rows;
                            if (rr.Cols > 0) cols = rr.Cols;
                        }
                    }
                }
            }
            catch (Exception ex) { skipReason = "encode-error:" + ex.Message; return false; }
            finally { if (hBitmapCopy != null) hBitmapCopy.Dispose(); }

            if (dibBytes == null || dibBytes.Length < 40) { skipReason = "no-valid-image"; return false; }
            snapshot = snap;
            return true;
        }

        private static string ExtractCandidateTableHtml(ClipboardSnapshot snap)
        {
            if (snap == null) return null;
            if (snap.HtmlFormatBytes != null && snap.HtmlFormatBytes.Length > 0)
            {
                ParsedCfHtml p = ParseCfHtml(snap.HtmlFormatBytes);
                if (p != null)
                {
                    if (QuickContainsTableTag(p.FullHtml)) return p.FullHtml;
                    if (QuickContainsTableTag(p.FragmentHtml)) return p.FragmentHtml;
                }
            }
            if (snap.RawTextHtmlBytes != null && snap.RawTextHtmlBytes.Length > 0)
            {
                string raw = Win32Native.DecodeUtf8OrUtf16(snap.RawTextHtmlBytes);
                if (QuickContainsTableTag(raw)) return raw;
            }
            return null;
        }

        private static void EncodeBitmap24ToDibAndPng(Bitmap source, out byte[] dibBytes, out byte[] pngBytes)
        {
            dibBytes = null; pngBytes = null;
            if (source == null || source.Width <= 0 || source.Height <= 0) return;
            using (Bitmap rgb24 = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(rgb24))
                {
                    g.Clear(Color.White);
                    g.DrawImage(source, 0, 0, source.Width, source.Height);
                }
                dibBytes = ConvertBitmap24ToDib(rgb24);
                if ((long)rgb24.Width * rgb24.Height <= 2500000L)
                {
                    using (MemoryStream ms = new MemoryStream())
                    {
                        rgb24.Save(ms, ImageFormat.Png);
                        pngBytes = ms.ToArray();
                    }
                }
            }
        }

        /// <summary>
        /// Ultra-lightweight (<0.2ms) read-only check on an ALREADY-OPEN or fresh clipboard to decide whether a
        /// remote-synced CF_DIB + text/HTML clipboard is a multi-cell table — WITHOUT reading/copying multi-MB CF_DIB!
        /// </summary>
        public static bool CheckClipboardIsTabularDualFormatReadOnly(IntPtr hwnd, uint expectedSeq, bool includeSingleCell = false)
        {
            if (expectedSeq != 0 && GetClipboardSequenceNumber() != expectedSeq) return false;
            if (!HasRemoteTabularDualFormatCandidate()) return false;
            if (!Win32Native.OpenClipboardRetry(hwnd, 3, 5)) return false;
            try
            {
                if (expectedSeq != 0 && GetClipboardSequenceNumber() != expectedSeq) return false;
                if (!HasRemoteTabularDualFormatCandidate()) return false;
                byte[] htmlBytes = (CF_HTML != 0 && IsClipboardFormatAvailable(CF_HTML)) ? Win32Native.TryReadClipboardHGlobalBytes(CF_HTML, 4UL * 1024UL * 1024UL) : null;
                byte[] rtfBytes = (CF_RTF != 0 && IsClipboardFormatAvailable(CF_RTF)) ? Win32Native.TryReadClipboardHGlobalBytes(CF_RTF, 4UL * 1024UL * 1024UL) : null;
                byte[] textBytes = IsClipboardFormatAvailable(CF_UNICODETEXT) ? Win32Native.TryReadClipboardHGlobalBytes(CF_UNICODETEXT, 2UL * 1024UL * 1024UL) : null;
                byte[] norm;
                string plainText = textBytes != null ? DecodeUnicodeClipboardText(textBytes, out norm) : "";
                return LooksLikeTabularDualFormat(htmlBytes, rtfBytes, plainText, includeSingleCell);
            }
            catch { return false; }
            finally { Win32Native.CloseClipboard(); }
        }

        public static bool LooksLikeTabularDualFormat(byte[] cfHtmlBytes, string plainText, bool includeSingleCell = false)
        {
            return LooksLikeTabularDualFormat(cfHtmlBytes, null, plainText, includeSingleCell);
        }

        public static bool LooksLikeTabularDualFormat(byte[] cfHtmlBytes, byte[] rtfBytes, string plainText, bool includeSingleCell = false)
        {
            if (cfHtmlBytes != null && cfHtmlBytes.Length > 0)
            {
                ParsedCfHtml parsed = ParseCfHtml(cfHtmlBytes);
                if (parsed != null && HtmlHasAtLeastCells(parsed.FullHtml ?? parsed.FragmentHtml, includeSingleCell ? 1 : 2))
                    return true;
            }
            if (rtfBytes != null && rtfBytes.Length > 0 && RtfHasTableCells(rtfBytes, includeSingleCell ? 1 : 2))
                return true;
            if (string.IsNullOrEmpty(plainText) || plainText.Length > 300000) return false;
            int r, c;
            return IsMultiCellSpreadsheetText(plainText, includeSingleCell, out r, out c);
        }

        /// <summary>
        /// Fast zero-allocation ASCII scan of Rich Text Format bytes for \trowd and at least minCells \cell tokens
        /// (ElinkVdagent syncs Rich Text Format + CF_UNICODETEXT + CF_DIB across Cloud PC, stripping HTML Format).
        /// </summary>
        public static bool RtfHasTableCells(byte[] rtfBytes, int minCells)
        {
            if (rtfBytes == null || rtfBytes.Length < 12) return false;
            int limit = Math.Min(rtfBytes.Length, 65536);
            bool hasTrowd = false;
            int cells = 0;
            for (int i = 0; i < limit - 5; i++)
            {
                if (rtfBytes[i] != (byte)'\\') continue;
                // Match "\trowd" followed by non-ASCII-letter delimiter
                if (!hasTrowd && i + 5 < limit &&
                    rtfBytes[i + 1] == (byte)'t' && rtfBytes[i + 2] == (byte)'r' &&
                    rtfBytes[i + 3] == (byte)'o' && rtfBytes[i + 4] == (byte)'w' && rtfBytes[i + 5] == (byte)'d')
                {
                    if (i + 6 >= limit || !IsAsciiLetter(rtfBytes[i + 6]))
                    {
                        hasTrowd = true;
                        if (cells >= minCells) return true;
                        i += 5;
                        continue;
                    }
                }
                // Match "\cell" (strictly excluding "\cellx") followed by non-ASCII-letter delimiter
                if (rtfBytes[i + 1] == (byte)'c' && rtfBytes[i + 2] == (byte)'e' &&
                    rtfBytes[i + 3] == (byte)'l' && rtfBytes[i + 4] == (byte)'l')
                {
                    if (i + 5 >= limit || !IsAsciiLetter(rtfBytes[i + 5]))
                    {
                        cells++;
                        if (hasTrowd && cells >= minCells) return true;
                        i += 4;
                    }
                }
            }
            return false;
        }

        private static bool IsAsciiLetter(byte b)
        {
            return (b >= (byte)'a' && b <= (byte)'z') || (b >= (byte)'A' && b <= (byte)'Z');
        }

        public static ClipboardSnapshot CaptureSnapshot(IntPtr hwnd, bool ignoreExistingImage)
        {
            return CaptureSnapshot(hwnd, ignoreExistingImage, GetClipboardSequenceNumber());
        }

        internal static ClipboardSnapshot CaptureSnapshot(IntPtr hwnd, bool ignoreExistingImage, uint expectedSeq)
        {
            if (!Win32Native.OpenClipboardRetry(hwnd, 4, 5)) return null;
            try
            {
                if (expectedSeq == 0 || GetClipboardSequenceNumber() != expectedSeq) return null;
                ClipboardSnapshot snap = new ClipboardSnapshot
                {
                    SequenceNumber = expectedSeq,
                    OwnerProcess = GetClipboardOwnerProcessName(),
                    ForegroundProcess = GetCurrentForegroundProcessName()
                };

                List<uint> formats = new List<uint>();
                uint fmt = 0;
                while ((fmt = Win32Native.EnumClipboardFormats(fmt)) != 0) formats.Add(fmt);

                bool hasCandidateTextOrHtml = false, hasHtmlFormat = false, hasMetafile = false;
                bool hasRasterImage = false, hasPptNative = false, hasExcludeOrOime = false;
                bool hasCfHtml = false, hasRawTextHtml = false;

                for (int i = 0; i < formats.Count; i++)
                {
                    uint f = formats[i];
                    string fname = GetFormatNameSafe(f);
                    snap.AllFormatNames.Add(fname);

                    if (f == CF_HDROP || Array.IndexOf(VirtualFileFormats, f) >= 0)
                    { snap.HasFileDrop = snap.HasImageFormat = true; return snap; }
                    if (!ignoreExistingImage)
                    {
                        if (IsSyntheticMarkerFormat(f) || string.Equals(fname, "ExcludeClipboardContentFromMonitorProcessing", StringComparison.OrdinalIgnoreCase))
                            hasExcludeOrOime = true;
                        if (IsPptNativeFormat(f)) hasPptNative = true;
                        if (f == CF_BITMAP || f == CF_DIB || f == CF_DIBV5 || ImageFormatNames.Contains(fname)) hasRasterImage = true;
                        if (f == CF_ENHMETAFILE || f == CF_METAFILEPICT) hasMetafile = true;
                    }
                    if (f == CF_HTML) { hasHtmlFormat = hasCfHtml = hasCandidateTextOrHtml = true; }
                    else if (f == CF_TEXT_HTML) { hasHtmlFormat = hasRawTextHtml = hasCandidateTextOrHtml = true; }
                    else if (f == CF_UNICODETEXT) { hasCandidateTextOrHtml = true; }
                }

                snap.HasMetafileFormat = hasMetafile;
                if (!ignoreExistingImage && (hasExcludeOrOime || hasPptNative || hasRasterImage || (hasMetafile && !hasHtmlFormat)))
                {
                    snap.HasImageFormat = true;
                    return snap;
                }
                if (!hasCandidateTextOrHtml) return snap;

                // Pass 1.5: Word / WPS Writer / metafile fast pre-check (read HTML only before touching RTF/native!)
                byte[] preReadCfHtml = null, preReadTextHtml = null;
                if (!ignoreExistingImage && (hasMetafile || IsWordProcessorProcess(snap.OwnerProcess) || IsWordProcessorProcess(snap.ForegroundProcess)))
                {
                    bool foundTable = false;
                    if (hasCfHtml)
                    {
                        preReadCfHtml = Win32Native.TryReadClipboardHGlobalBytes(CF_HTML);
                        ParsedCfHtml p = ParseCfHtml(preReadCfHtml);
                        if (p != null && (QuickContainsTableTag(p.FullHtml) || QuickContainsTableTag(p.FragmentHtml))) foundTable = true;
                    }
                    if (!foundTable && hasRawTextHtml)
                    {
                        preReadTextHtml = Win32Native.TryReadClipboardHGlobalBytes(CF_TEXT_HTML);
                        if (QuickContainsTableTag(Win32Native.DecodeUtf8OrUtf16(preReadTextHtml))) foundTable = true;
                    }
                    if (!foundTable) return snap;
                }

                // Pass 2: Losslessly copy safe HGLOBAL entries in original Win32 priority order
                for (int i = 0; i < formats.Count; i++)
                {
                    uint f = formats[i];
                    if (IsNonHGlobalOrGdiFormat(f) || IsSyntheticMarkerFormat(f) || f == CF_TEXT || f == CF_OEMTEXT) continue;
                    if (ignoreExistingImage && (f == CF_DIB || f == CF_DIBV5 || f == CF_PNG)) continue;
                    string fname = GetFormatNameSafe(f);
                    if (SkipFormatNames.Contains(fname) || (ignoreExistingImage && ImageFormatNames.Contains(fname))) continue;

                    byte[] buf = (f == CF_HTML && preReadCfHtml != null) ? preReadCfHtml
                        : (f == CF_TEXT_HTML && preReadTextHtml != null) ? preReadTextHtml
                        : Win32Native.TryReadClipboardHGlobalBytes(f);
                    if (buf == null || buf.Length == 0)
                    {
                        if (IsEditableDocumentFormat(f, fname)) return null;
                        continue;
                    }

                    if (f == CF_UNICODETEXT) snap.PlainText = DecodeUnicodeClipboardText(buf, out buf);
                    snap.Entries.Add(new ClipboardEntry { Format = f, FormatName = fname, Data = buf });
                    if (f == CF_HTML) snap.HtmlFormatBytes = buf;
                    else if (f == CF_TEXT_HTML) snap.RawTextHtmlBytes = buf;
                }
                return snap;
            }
            finally { Win32Native.CloseClipboard(); }
        }

        private static bool IsEditableDocumentFormat(uint format, string name)
        {
            return format == CF_UNICODETEXT || LocalSheetEditableWhitelist.Contains(name) ||
                   string.Equals(name, "Kingsoft WPS 9.0 Format", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "MSWordDoc", StringComparison.OrdinalIgnoreCase);
        }

        private static byte[] NormalizeUnicodeClipboardBytes(byte[] raw)
        {
            if (raw == null || raw.Length < 2) return raw;
            int evenLen = raw.Length & ~1;
            int nullPos = -1;
            for (int i = 0; i < evenLen; i += 2) { if (raw[i] == 0 && raw[i + 1] == 0) { nullPos = i; break; } }
            int targetLen = nullPos >= 0 ? (nullPos + 2) : evenLen;
            if (targetLen == raw.Length) return raw;
            byte[] trimmed = new byte[targetLen];
            Buffer.BlockCopy(raw, 0, trimmed, 0, targetLen);
            return trimmed;
        }

        public static bool WriteAugmentedClipboard(IntPtr hwnd, ClipboardSnapshot snapshot, byte[] dibBytes, byte[] pngBytes, out uint newSeq)
        {
            return WriteProjectedClipboard(hwnd, snapshot, dibBytes, pngBytes, true, true, snapshot.SequenceNumber, out newSeq);
        }

        public static bool WriteProjectedClipboard(IntPtr hwnd, ClipboardSnapshot snapshot, byte[] dibBytes, byte[] pngBytes,
            bool includeOriginalFormats, bool includeImageFormats, uint expectedSeq, out uint newSeq)
        {
            return TryWriteProjectedClipboard(hwnd, snapshot, dibBytes, pngBytes, includeOriginalFormats, includeImageFormats, expectedSeq, out newSeq) == ClipboardWriteStatus.Success;
        }

        public static ClipboardWriteStatus TryWriteProjectedClipboard(IntPtr hwnd, ClipboardSnapshot snapshot, byte[] dibBytes, byte[] pngBytes,
            bool includeOriginalFormats, bool includeImageFormats, uint expectedSeq, out uint newSeq, Func<bool> stillValid = null)
        {
            newSeq = 0;
            if (expectedSeq != 0 && GetClipboardSequenceNumber() != expectedSeq) return ClipboardWriteStatus.SequenceMismatch;
            if (!Win32Native.OpenClipboardRetry(hwnd, 4, 5))
                return (expectedSeq != 0 && GetClipboardSequenceNumber() != expectedSeq) ? ClipboardWriteStatus.SequenceMismatch : ClipboardWriteStatus.ClipboardBusy;

            try
            {
                if (expectedSeq != 0 && GetClipboardSequenceNumber() != expectedSeq) return ClipboardWriteStatus.SequenceMismatch;
                List<ClipboardEntry> originals = includeOriginalFormats && snapshot != null ? snapshot.Entries : null;
                int originalCount = originals == null ? 0 : originals.Count;
                var entries = new List<ClipboardEntry>(originalCount + 5);
                if (originals != null) entries.AddRange(originals);
                if (includeImageFormats)
                {
                    if (dibBytes != null && dibBytes.Length > 0)
                        entries.Add(new ClipboardEntry { Format = CF_DIB, Data = dibBytes });
                    if (pngBytes != null && pngBytes.Length > 0 && CF_PNG != 0)
                        entries.Add(new ClipboardEntry { Format = CF_PNG, Data = pngBytes });
                }
                ClipboardWriteStatus status = Win32Native.ReplaceOpenClipboard(entries, entries.Count > originalCount, stillValid, expectedSequence: expectedSeq);
                if (status != ClipboardWriteStatus.Success) return status;
            }
            finally { Win32Native.CloseClipboard(); }

            // A copy may have won the race between CloseClipboard and the sequence read.
            newSeq = GetOwnedSequence(hwnd);
            return newSeq != 0 ? ClipboardWriteStatus.Success : ClipboardWriteStatus.SequenceMismatch;
        }

        internal static uint GetOwnedSequence(IntPtr hwnd)
        {
            uint seq = GetClipboardSequenceNumber();
            return Win32Native.GetClipboardOwner() == hwnd ? seq : 0;
        }

        public static bool TryAdoptPrefetchedRemoteTableClipboard(IntPtr hwnd, uint expectedSeq,
            out ClipboardSnapshot adoptedSnapshot, out byte[] dibBytes, out byte[] pngBytes)
        {
            string skip;
            return TryAdoptOrRenderRemoteTableClipboard(hwnd, expectedSeq, null, out adoptedSnapshot, out dibBytes, out pngBytes, out skip);
        }

        /// <summary>
        /// Read-only adoption / fallback rendering for remote-synced tables (ElinkVdagent / ElinkClient / RustDesk /
        /// CloudDeck / RDP):
        /// - Recognizes HTML Format, Rich Text Format (\trowd + \cell), and RFC-4180 multi-cell TSV.
        /// - Normalizes raw remote CF_DIB (which lacks PNG and may be 32bpp/BI_BITFIELDS) to crisp 24bpp white-bg
        ///   BI_RGB CF_DIB + PNG outside the OpenClipboard lock for 100% WeChat 3.x / 4.x (Weixin.exe) &amp; Electron fidelity.
        /// - When remote table arrives without CF_DIB (e.g. LibreOffice Calc / RDP / RustDesk / Elink text+RTF),
        ///   renders on-demand via FastGdiTableRenderer outside the lock while keeping original editable formats intact.
        /// - Explicitly distinguishes transient "clipboard-busy" from permanent "not-tabular" / "seq-changed".
        /// </summary>
        public static bool TryAdoptOrRenderRemoteTableClipboard(
            IntPtr hwnd,
            uint expectedSeq,
            AppSettings settings,
            out ClipboardSnapshot adoptedSnapshot,
            out byte[] dibBytes,
            out byte[] pngBytes,
            out string skipReason)
        {
            adoptedSnapshot = null; dibBytes = null; pngBytes = null; skipReason = "";
            bool includeSingleCell = settings != null && settings.IncludeSingleCell;
            if (expectedSeq != 0 && GetClipboardSequenceNumber() != expectedSeq) { skipReason = "seq-changed"; return false; }

            bool dualCand = HasRemoteTabularDualFormatCandidate();
            bool textCand = !dualCand && HasRemoteTextTableCandidate();
            if (!dualCand && !textCand) { skipReason = "no-candidate"; return false; }

            if (!Win32Native.OpenClipboardRetry(hwnd, 4, 5))
            {
                skipReason = (expectedSeq != 0 && GetClipboardSequenceNumber() != expectedSeq) ? "seq-changed" : "clipboard-busy";
                return false;
            }

            ClipboardSnapshot snap = null;
            byte[] rawDib = null, rawPng = null;
            string fallbackRenderHtml = null;
            bool renderTsv = false;

            try
            {
                uint curSeq = GetClipboardSequenceNumber();
                if (expectedSeq != 0 && curSeq != expectedSeq) { skipReason = "seq-changed"; return false; }
                if (HasFilePayload() || HasAnyPptNativeFormat()) { skipReason = "non-table"; return false; }

                bool hasDib = IsClipboardFormatAvailable(CF_DIB);
                bool hasPng = CF_PNG != 0 && IsClipboardFormatAvailable(CF_PNG);
                bool hasHtml = CF_HTML != 0 && IsClipboardFormatAvailable(CF_HTML);
                bool hasRtf = CF_RTF != 0 && IsClipboardFormatAvailable(CF_RTF);

                // Read CF_UNICODETEXT first (lightweight) and short-circuit before triggering any remote RTF/HTML/DIB render!
                byte[] textBytes = IsClipboardFormatAvailable(CF_UNICODETEXT) ? Win32Native.TryReadClipboardHGlobalBytes(CF_UNICODETEXT, 2UL * 1024UL * 1024UL) : null;
                byte[] normText = null;
                string plainText = textBytes != null ? DecodeUnicodeClipboardText(textBytes, out normText) : "";
                byte[] htmlBytes = null;
                byte[] rtfBytes = null;

                int tsvRows = 0, tsvCols = 0;
                bool textIsMultiCell = !string.IsNullOrEmpty(plainText) && plainText.Length <= 300000 &&
                                       IsMultiCellSpreadsheetText(plainText, includeSingleCell, out tsvRows, out tsvCols);

                if (hasDib || hasPng)
                {
                    bool isTabular = textIsMultiCell;
                    if (!isTabular && hasHtml)
                    {
                        htmlBytes = Win32Native.TryReadClipboardHGlobalBytes(CF_HTML, 4UL * 1024UL * 1024UL);
                        isTabular = LooksLikeTabularDualFormat(htmlBytes, null, "", includeSingleCell);
                    }
                    if (!isTabular && hasRtf)
                    {
                        rtfBytes = Win32Native.TryReadClipboardHGlobalBytes(CF_RTF, 4UL * 1024UL * 1024UL);
                        isTabular = RtfHasTableCells(rtfBytes, includeSingleCell ? 1 : 2);
                    }
                    if (!isTabular)
                    {
                        skipReason = "not-tabular";
                        return false;
                    }
                    if (hasPng) rawPng = Win32Native.TryReadClipboardHGlobalBytes(CF_PNG, 32UL * 1024UL * 1024UL);
                    if (hasDib) rawDib = Win32Native.TryReadClipboardHGlobalBytes(CF_DIB, 64UL * 1024UL * 1024UL);
                }

                if ((rawDib == null || rawDib.Length < 40) && (rawPng == null || rawPng.Length <= 8))
                {
                    // No usable remote bitmap -> allow on-demand render ONLY for verified HTML <table> or strict TSV table
                    // (strictly skips remote CF_RTF fetch for ordinary plain rich text paragraphs!)
                    if (hasHtml)
                    {
                        if (htmlBytes == null) htmlBytes = Win32Native.TryReadClipboardHGlobalBytes(CF_HTML, 4UL * 1024UL * 1024UL);
                        if (htmlBytes != null && htmlBytes.Length > 0)
                        {
                            ParsedCfHtml parsed = ParseCfHtml(htmlBytes);
                            if (parsed != null)
                            {
                                string candidate = QuickContainsTableTag(parsed.FullHtml) ? parsed.FullHtml
                                    : (QuickContainsTableTag(parsed.FragmentHtml) ? parsed.FragmentHtml : null);
                                if (!string.IsNullOrEmpty(candidate) && HtmlHasAtLeastCells(candidate, includeSingleCell ? 1 : 2))
                                    fallbackRenderHtml = candidate;
                            }
                        }
                    }
                    renderTsv = string.IsNullOrEmpty(fallbackRenderHtml) && textIsMultiCell;
                    if (!renderTsv && string.IsNullOrEmpty(fallbackRenderHtml))
                    {
                        skipReason = (hasDib || hasPng) ? "dib-null" : "not-tabular";
                        return false;
                    }
                }

                snap = new ClipboardSnapshot
                {
                    SequenceNumber = curSeq,
                    OwnerProcess = GetClipboardOwnerProcessName(),
                    ForegroundProcess = GetCurrentForegroundProcessName(),
                    HtmlFormatBytes = htmlBytes,
                    PlainText = plainText
                };

                uint fmt = 0;
                while ((fmt = Win32Native.EnumClipboardFormats(fmt)) != 0)
                {
                    if (IsNonHGlobalOrGdiFormat(fmt) || IsSyntheticMarkerFormat(fmt) ||
                        fmt == CF_DIB || fmt == CF_DIBV5 || fmt == CF_PNG || fmt == CF_TEXT || fmt == CF_OEMTEXT)
                        continue;
                    string fname = GetFormatNameSafe(fmt);
                    if (SkipFormatNames.Contains(fname) || ImageFormatNames.Contains(fname)) continue;
                    byte[] data = (fmt == CF_HTML && htmlBytes != null) ? htmlBytes
                        : (fmt == CF_RTF && rtfBytes != null) ? rtfBytes
                        : (fmt == CF_UNICODETEXT && normText != null) ? normText
                        : Win32Native.TryReadClipboardHGlobalBytes(fmt);
                    if (data != null && data.Length > 0)
                        snap.Entries.Add(new ClipboardEntry { Format = fmt, FormatName = fname, Data = data });
                    else if (IsEditableDocumentFormat(fmt, fname)) { skipReason = "unreadable-editable-format"; return false; }
                }
                if (snap.Entries.Count == 0) { skipReason = "no-editable-entries"; return false; }
            }
            catch (Exception ex) { skipReason = "adopt-error:" + ex.Message; return false; }
            finally { Win32Native.CloseClipboard(); }

            // Outside OpenClipboard lock: normalize remote image to crisp 24bpp white-bg BI_RGB CF_DIB + PNG,
            // or render fallback table HTML via FastGdiTableRenderer.
            try
            {
                if (renderTsv)
                {
                    fallbackRenderHtml = TryBuildHtmlFromTsv(snap.PlainText, includeSingleCell, snap);
                    if (fallbackRenderHtml == null) { skipReason = "not-tabular"; return false; }
                }
                if (rawPng != null && rawPng.Length > 8)
                {
                    dibBytes = ConvertPngToWhiteBgDib24(rawPng);
                    pngBytes = rawPng;
                }
                else if (rawDib != null && rawDib.Length >= 40)
                {
                    using (Bitmap bmp = DecodeDibToBitmap(rawDib))
                    {
                        if (bmp != null) EncodeBitmap24ToDibAndPng(bmp, out dibBytes, out pngBytes);
                    }
                }
                else if (!string.IsNullOrEmpty(fallbackRenderHtml))
                {
                    RenderResult rr = FastGdiTableRenderer.RenderTableHtml(fallbackRenderHtml, settings ?? new AppSettings(), includeSingleCell);
                    if (rr != null && !rr.Skipped && (rr.DibBytes != null || rr.PngBytes != null))
                    {
                        dibBytes = rr.DibBytes ?? ConvertPngToWhiteBgDib24(rr.PngBytes);
                        pngBytes = rr.PngBytes;
                    }
                }
            }
            catch (Exception ex) { skipReason = "encode-error:" + ex.Message; return false; }

            if (dibBytes == null || dibBytes.Length < 40) { skipReason = "no-valid-image"; return false; }
            adoptedSnapshot = snap;
            return true;
        }

        public static bool WriteStandaloneImageClipboard(IntPtr hwnd, Bitmap sourceBmp, out uint newSeq, bool transfer = false)
        {
            newSeq = 0;
            if (sourceBmp == null) return false;
            byte[] dibBytes, pngBytes;
            ScreenshotTransfer.Encode(sourceBmp, out dibBytes, out pngBytes);
            var entries = new List<ClipboardEntry>(3);
            if (pngBytes != null && CF_PNG != 0)
                entries.Add(new ClipboardEntry { Format = CF_PNG, Data = pngBytes });
            entries.Add(new ClipboardEntry { Format = CF_DIB, Data = dibBytes });
            if (transfer && CF_RTF != 0)
            {
                byte[] rtf = ScreenshotTransfer.PictureRtf(pngBytes);
                if (rtf != null) entries.Add(new ClipboardEntry { Format = CF_RTF, Data = rtf });
            }
            return WriteStandalone(hwnd, entries, out newSeq, 0);
        }

        internal static bool CanReadRemoteScreenshot()
        {
            return CF_RTF != 0 && IsClipboardFormatAvailable(CF_RTF) && IsClipboardFormatAvailable(CF_DIB)
                && !IsClipboardFormatAvailable(CF_PNG) && !IsClipboardFormatAvailable(CF_HDROP)
                && !IsClipboardFormatAvailable(CF_HTML) && !IsClipboardFormatAvailable(CF_TEXT_HTML)
                && !IsClipboardFormatAvailable(CF_UNICODETEXT) && !IsClipboardFormatAvailable(CF_TEXT);
        }

        // Only replace a standalone picture. Preserve unrelated application formats,
        // delayed file descriptors, and clipboard-history exclusion flags untouched.
        private static bool OnlyScreenshotFormatsOpen()
        {
            if (!CanReadRemoteScreenshot()) return false;
            uint f = 0;
            while ((f = Win32Native.EnumClipboardFormats(f)) != 0)
                if (f != CF_RTF && f != CF_DIB && f != CF_BITMAP && f != CF_DIBV5 && f != CF_PALETTE)
                    return false;
            return true;
        }

        internal static List<ClipboardEntry> ReadRemoteScreenshot(uint seq, IntPtr owner)
        {
            if (seq == 0 || owner == IntPtr.Zero || !Win32Native.OpenClipboardRetry(IntPtr.Zero, 3, 5)) return null;
            byte[] rtf;
            try
            {
                if (GetClipboardSequenceNumber() != seq || Win32Native.GetClipboardOwner() != owner || !OnlyScreenshotFormatsOpen()) return null;
                rtf = Win32Native.TryReadClipboardHGlobalBytes(CF_RTF, ScreenshotTransfer.MaxRtf);
            }
            finally { Win32Native.CloseClipboard(); }
            byte[] png = ScreenshotTransfer.ReadOriginal(rtf);
            if (png == null || GetClipboardSequenceNumber() != seq) return null;
            using (var ms = new MemoryStream(png, false))
            using (var bmp = new Bitmap(ms))
            {
                if (bmp.PixelFormat != PixelFormat.Format24bppRgb) return null;
                return new List<ClipboardEntry> {
                    new ClipboardEntry { Format = CF_PNG, Data = png },
                    new ClipboardEntry { Format = CF_DIB, Data = ConvertBitmap24ToDib(bmp) },
                    new ClipboardEntry { Format = CF_RTF, Data = rtf }
                };
            }
        }

        internal static bool RestoreRemoteScreenshot(IntPtr hwnd, uint seq, IntPtr owner, List<ClipboardEntry> entries, out uint newSeq)
        {
            newSeq = 0;
            if (seq == 0 || entries == null || !Win32Native.OpenClipboardRetry(hwnd, 3, 2)) return false;
            try
            {
                if (Win32Native.ReplaceOpenClipboard(entries, false,
                    delegate { return Win32Native.GetClipboardOwner() == owner && OnlyScreenshotFormatsOpen(); },
                    expectedSequence: seq) != ClipboardWriteStatus.Success) return false;
                newSeq = GetOwnedSequence(hwnd);
                return newSeq != 0;
            }
            finally { Win32Native.CloseClipboard(); }
        }

        public static bool WritePlainTextClipboard(IntPtr hwnd, string text, out uint newSeq, uint expectedSequence = 0)
        {
            byte[] utf16 = Encoding.Unicode.GetBytes((text ?? "") + "\0");
            var entries = new List<ClipboardEntry>(1);
            entries.Add(new ClipboardEntry { Format = CF_UNICODETEXT, Data = utf16 });
            return WriteStandalone(hwnd, entries, out newSeq, expectedSequence);
        }

        private static bool WriteStandalone(IntPtr hwnd, List<ClipboardEntry> entries, out uint newSeq, uint expectedSequence)
        {
            newSeq = 0;
            if (!Win32Native.OpenClipboardRetry(hwnd, 6, 6)) return false;
            try
            {
                if (Win32Native.ReplaceOpenClipboard(entries, false, expectedSequence: expectedSequence) != ClipboardWriteStatus.Success)
                    return false;
            }
            finally { Win32Native.CloseClipboard(); }
            newSeq = GetOwnedSequence(hwnd);
            return newSeq != 0;
        }

        public static Bitmap TryReadClipboardImage(IntPtr hwnd)
        {
            if (Win32Native.OpenClipboardRetry(hwnd, 4, 5))
            {
                try
                {
                    if (CF_PNG != 0 && IsClipboardFormatAvailable(CF_PNG))
                    {
                        byte[] pngData = Win32Native.TryReadClipboardHGlobalBytes(CF_PNG, 64UL * 1024UL * 1024UL);
                        if (pngData != null && pngData.Length > 8)
                        {
                            using (MemoryStream ms = new MemoryStream(pngData))
                            using (Bitmap tmp = new Bitmap(ms)) return new Bitmap(tmp);
                        }
                    }
                    if (IsClipboardFormatAvailable(CF_DIB))
                    {
                        byte[] dibData = Win32Native.TryReadClipboardHGlobalBytes(CF_DIB, 128UL * 1024UL * 1024UL);
                        Bitmap decoded = DecodeDibToBitmap(dibData);
                        if (decoded != null) return decoded;
                    }
                }
                catch { }
                finally { Win32Native.CloseClipboard(); }
            }
            try
            {
                if (System.Windows.Forms.Clipboard.ContainsImage())
                {
                    using (Image img = System.Windows.Forms.Clipboard.GetImage())
                        if (img != null) return new Bitmap(img);
                }
            }
            catch { }
            return null;
        }

        public static Bitmap DecodeDibToBitmap(byte[] dib)
        {
            if (dib == null || dib.Length < 40) return null;
            int headerSize = BitConverter.ToInt32(dib, 0);
            if (headerSize < 40 || headerSize > dib.Length) return null;
            int bitCount = BitConverter.ToInt16(dib, 14);
            int compression = BitConverter.ToInt32(dib, 16);
            int clrUsed = BitConverter.ToInt32(dib, 32);
            int paletteSize = (bitCount <= 8) ? (clrUsed > 0 ? clrUsed : (1 << bitCount)) * 4
                : (compression == 3 && headerSize == 40) ? 12 : 0;

            byte[] bmpFile = new byte[14 + dib.Length];
            bmpFile[0] = (byte)'B'; bmpFile[1] = (byte)'M';
            Win32Native.WriteInt32LE(bmpFile, 2, bmpFile.Length);
            Win32Native.WriteInt32LE(bmpFile, 10, 14 + headerSize + paletteSize);
            Buffer.BlockCopy(dib, 0, bmpFile, 14, dib.Length);
            using (MemoryStream ms = new MemoryStream(bmpFile))
            using (Bitmap tmp = new Bitmap(ms)) return new Bitmap(tmp);
        }

        public static string TryReadClipboardText(IntPtr hwnd)
        {
            if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return null;
            if (!Win32Native.OpenClipboardRetry(hwnd, 4, 5)) return null;
            try
            {
                byte[] raw = Win32Native.TryReadClipboardHGlobalBytes(CF_UNICODETEXT, 8UL * 1024UL * 1024UL);
                if (raw == null || raw.Length < 2) return null;
                byte[] norm;
                return DecodeUnicodeClipboardText(raw, out norm);
            }
            finally { Win32Native.CloseClipboard(); }
        }

        public static ParsedCfHtml ParseCfHtml(byte[] rawBytes)
        {
            if (rawBytes == null || rawBytes.Length == 0) return null;
            int actualLen = rawBytes.Length;
            while (actualLen > 0 && rawBytes[actualLen - 1] == 0) actualLen--;
            if (actualLen <= 0) return null;

            string header = Encoding.UTF8.GetString(rawBytes, 0, Math.Min(actualLen, 2048));
            int startHtml = ParseHeaderInt(header, "StartHTML:"), endHtml = ParseHeaderInt(header, "EndHTML:");
            int startFrag = ParseHeaderInt(header, "StartFragment:"), endFrag = ParseHeaderInt(header, "EndFragment:");

            ParsedCfHtml res = new ParsedCfHtml { SourceUrl = ParseHeaderString(header, "SourceURL:") };
            if (startHtml >= 0 && endHtml > startHtml && startHtml < actualLen)
                res.FullHtml = Encoding.UTF8.GetString(rawBytes, startHtml, Math.Min(endHtml, actualLen) - startHtml);
            if (startFrag >= 0 && endFrag > startFrag && startFrag < actualLen)
                res.FragmentHtml = Encoding.UTF8.GetString(rawBytes, startFrag, Math.Min(endFrag, actualLen) - startFrag);

            if (string.IsNullOrEmpty(res.FullHtml))
            {
                if (!string.IsNullOrEmpty(res.FragmentHtml)) res.FullHtml = res.FragmentHtml;
                else
                {
                    string all = Encoding.UTF8.GetString(rawBytes, 0, actualLen);
                    int idx = all.IndexOf("<html", StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) idx = all.IndexOf("<table", StringComparison.OrdinalIgnoreCase);
                    res.FullHtml = idx >= 0 ? all.Substring(idx) : all;
                }
            }
            return res;
        }

        private static int ParseHeaderInt(string header, string key)
        {
            int val;
            return int.TryParse(ParseHeaderString(header, key), out val) ? val : -1;
        }

        private static string ParseHeaderString(string header, string key)
        {
            int idx = header.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            idx += key.Length;
            int end = idx;
            while (end < header.Length && header[end] != '\r' && header[end] != '\n') end++;
            return header.Substring(idx, end - idx).Trim();
        }

        public static bool QuickContainsTableTag(string html)
        {
            return !string.IsNullOrEmpty(html) && html.IndexOf("<table", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Read only a bounded subset of RTF table formatting. TSV supplies every
        // character; any unmatched cell, control data or invalid group discards all spans.
        private static Dictionary<int, bool[]> TryReadStrikeMasks(ClipboardSnapshot source, List<List<string>> grid)
        {
            if (source == null) return null;
            byte[] data = null;
            foreach (ClipboardEntry entry in source.Entries)
                if (entry.Format == CF_RTF) { data = entry.Data; break; }
            if (data == null || data.Length > 1024 * 1024 || !RtfHasTableCells(data, 2)) return null;
            string text = Encoding.ASCII.GetString(data);
            if (!text.StartsWith(@"{\rtf", StringComparison.Ordinal) || text.IndexOf(@"\strike", StringComparison.Ordinal) < 0) return null;

            var masks = new Dictionary<int, bool[]>();
            var stack = new Stack<bool>();
            bool strike = false, inRow = false;
            int row = 0, col = 0, pos = 0, cell = 0;
            for (int i = 0; i < text.Length && text[i] != '\0'; )
            {
                char ch = text[i++];
                if (ch == '{') { if (stack.Count >= 64) return null; stack.Push(strike); continue; }
                if (ch == '}') { if (stack.Count == 0) return null; strike = stack.Pop(); continue; }
                if (ch == '\\')
                {
                    if (i >= text.Length) return null;
                    if (text[i] == '\\' || text[i] == '{' || text[i] == '}') ch = text[i++];
                    else
                    {
                        int start = i;
                        while (i < text.Length && IsAsciiLetter((byte)text[i])) i++;
                        if (i == start || i - start > 32) return null;
                        string word = text.Substring(start, i - start);
                        start = i;
                        if (i < text.Length && text[i] == '-') i++;
                        while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
                        int n = 1;
                        if (i > start && (i - start > 8 || !int.TryParse(text.Substring(start, i - start), out n))) return null;
                        if (i < text.Length && text[i] == ' ') i++;
                        if (word == "bin" || word == "pict" || word == "object" || word == "field" || (word == "uc" && n != 1)) return null;
                        if (word == "strike") strike = n != 0;
                        else if (word == "plain") strike = false;
                        else if (word == "trowd")
                        {
                            if (inRow || row >= grid.Count) return null;
                            inRow = true;
                        }
                        else if (word == "cell")
                        {
                            if (!inRow || col >= grid[row].Count) return null;
                            string value = grid[row][col++];
                            while (pos < value.Length && char.IsWhiteSpace(value[pos])) pos++;
                            if (pos != value.Length) return null;
                            pos = 0; cell++;
                        }
                        else if (word == "row")
                        {
                            if (!inRow || col != grid[row].Count) return null;
                            inRow = false; row++; col = 0;
                        }
                        if (word != "u") continue;
                        if (i >= text.Length || text[i++] != '?' || n < -32768 || n > 65535) return null;
                        ch = unchecked((char)n);
                    }
                }
                if (!inRow || char.IsWhiteSpace(ch)) continue;
                if (col >= grid[row].Count) return null;
                string expected = grid[row][col];
                while (pos < expected.Length && char.IsWhiteSpace(expected[pos])) pos++;
                if (pos == expected.Length || expected[pos] != ch) return null;
                if (strike)
                {
                    bool[] mask;
                    if (!masks.TryGetValue(cell, out mask)) masks[cell] = mask = new bool[expected.Length];
                    mask[pos] = true;
                }
                pos++;
            }
            return stack.Count == 0 && !inRow && row == grid.Count ? masks : null;
        }

        private static string EscapeCell(string v)
        {
            return v.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                .Replace("\"", "&quot;").Replace("\n", "<br>");
        }

        public static string TryBuildHtmlFromTsv(string plainText, bool includeSingleCell)
        {
            return TryBuildHtmlFromTsv(plainText, includeSingleCell, null);
        }

        internal static string TryBuildHtmlFromTsv(string plainText, bool includeSingleCell, ClipboardSnapshot source)
        {
            if (string.IsNullOrEmpty(plainText) || plainText.IndexOf('\t') < 0) return null;
            int end = plainText.Length;
            if (plainText[end - 1] == '\n') end--;
            if (end > 0 && plainText[end - 1] == '\r') end--;

            int maxCols = 0, rowsWithInnerTab = 0, rowsWithAnyTab = 0, rowsWithCodeEnd = 0;
            var grid = new List<List<string>>();
            int pos = 0;
            while (pos <= end)
            {
                if (grid.Count >= 250) return null;
                int rowStart = pos;
                var row = new List<string>();
                bool innerTab = false;
                while (true)
                {
                    if (row.Count >= 50) return null;
                    string value;
                    if (pos < end && plainText[pos] == '"')
                    {
                        // Excel quotes fields containing tabs/newlines and doubles literal quotes.
                        int start = ++pos;
                        while (pos < end)
                        {
                            if (plainText[pos] != '"') { pos++; continue; }
                            if (pos + 1 >= end || plainText[pos + 1] != '"') break;
                            pos += 2;
                        }
                        if (pos >= end) return null;
                        value = plainText.Substring(start, pos - start).Replace("\"\"", "\"")
                            .Replace("\r\n", "\n").Replace('\r', '\n');
                        pos++;
                        if (pos < end && plainText[pos] != '\t' && plainText[pos] != '\r' && plainText[pos] != '\n') return null;
                    }
                    else
                    {
                        int start = pos;
                        while (pos < end && plainText[pos] != '\t' && plainText[pos] != '\r' && plainText[pos] != '\n') pos++;
                        value = plainText.Substring(start, pos - start);
                    }
                    row.Add(value);
                    if (pos == end || plainText[pos] != '\t') break;
                    if (value.Length > 0) innerTab = true;
                    pos++;
                }
                if (row.Count > 1) rowsWithAnyTab++;
                if (innerTab) rowsWithInnerTab++;
                int last = pos - 1;
                while (last >= rowStart && char.IsWhiteSpace(plainText[last])) last--;
                if (last >= rowStart && (plainText[last] == ';' || plainText[last] == '{' || plainText[last] == '}')) rowsWithCodeEnd++;
                maxCols = Math.Max(maxCols, row.Count);
                grid.Add(row);
                if (pos == end) break;
                if (plainText[pos++] == '\r' && pos < end && plainText[pos] == '\n') pos++;
            }

            if (maxCols < 2) return null;
            if (grid.Count >= 2)
            {
                if (!(rowsWithInnerTab >= 2 || (rowsWithInnerTab >= 1 && rowsWithAnyTab >= 2 && rowsWithCodeEnd == 0))) return null;
            }
            else if (maxCols < 3 || rowsWithInnerTab < 1) return null;
            if (!includeSingleCell && grid.Count * maxCols <= 1) return null;

            var masks = TryReadStrikeMasks(source, grid);
            int index = 0;
            StringBuilder sb = new StringBuilder(plainText.Length * 2 + 64);
            sb.Append("<html><body><table>");
            for (int r = 0; r < grid.Count; r++)
            {
                sb.Append("<tr>");
                List<string> cols = grid[r];
                for (int c = 0; c < maxCols; c++)
                {
                    string v = c < cols.Count ? cols[c] : "";
                    sb.Append("<td>");
                    bool[] mask;
                    if (c >= cols.Count || masks == null || !masks.TryGetValue(index, out mask)) sb.Append(EscapeCell(v));
                    else
                    {
                        for (int start = 0; start < v.Length; )
                        {
                            int next = start + 1;
                            while (next < v.Length && mask[next] == mask[start]) next++;
                            if (mask[start]) sb.Append("<s>");
                            sb.Append(EscapeCell(v.Substring(start, next - start)));
                            if (mask[start]) sb.Append("</s>");
                            start = next;
                        }
                    }
                    if (c < cols.Count) index++;
                    sb.Append("</td>");
                }
                sb.Append("</tr>");
            }
            sb.Append("</table></body></html>");
            return sb.ToString();
        }

        /// <summary>
        /// Zero-temp-buffer direct 24bpp Bitmap -> bottom-up CF_DIB encoder (single-copy Marshal.Copy per scanline).
        /// </summary>
        public static byte[] ConvertBitmap24ToDib(Bitmap rgb24)
        {
            int width = rgb24.Width, height = rgb24.Height;
            int rowStride = ((width * 3 + 3) / 4) * 4;
            int imageSize = rowStride * height;
            const int headerSize = 40;
            byte[] dib = new byte[headerSize + imageSize];

            Win32Native.WriteInt32LE(dib, 0, headerSize);
            Win32Native.WriteInt32LE(dib, 4, width);
            Win32Native.WriteInt32LE(dib, 8, height);
            Win32Native.WriteInt16LE(dib, 12, 1);
            Win32Native.WriteInt16LE(dib, 14, 24);
            Win32Native.WriteInt32LE(dib, 20, imageSize);
            Win32Native.WriteInt32LE(dib, 24, 3780);
            Win32Native.WriteInt32LE(dib, 28, 3780);

            BitmapData bd = rgb24.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int srcStride = bd.Stride, copyLen = width * 3;
                for (int y = 0; y < height; y++)
                    Marshal.Copy(IntPtr.Add(bd.Scan0, (height - 1 - y) * srcStride), dib, headerSize + y * rowStride, copyLen);
            }
            finally { rgb24.UnlockBits(bd); }
            return dib;
        }

        public static byte[] ConvertPngToWhiteBgDib24(byte[] pngBytes)
        {
            using (MemoryStream ms = new MemoryStream(pngBytes))
            using (Bitmap src = new Bitmap(ms))
            using (Bitmap rgb24 = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(rgb24)) { g.Clear(Color.White); g.DrawImage(src, 0, 0, src.Width, src.Height); }
                return ConvertBitmap24ToDib(rgb24);
            }
        }
    }

    /// <summary>
    /// Zero-Accessibility-Impact Win32 system event watcher (SnapDeck v3.3.7):
    /// - Strictly NEVER hooks EVENT_OBJECT_NAMECHANGE (eliminating Chromium/Electron accessibility tree activation &amp; IPC storms).
    /// - Always listens to EVENT_SYSTEM_FOREGROUND (0x0003) for cross-window focus switches (0% idle CPU).
    /// - Dynamically watches the start and end of menus only while a projectable table exists.
    ///   Opening a menu is not a paste command.
    /// </summary>
    public class ForegroundWindowWatcher : IDisposable
    {
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint EVENT_SYSTEM_MENUPOPUPSTART = 0x0006;
        private const uint EVENT_SYSTEM_MENUPOPUPEND = 0x0007;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

        private delegate void WinEventDelegate(
            IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(
            uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        private readonly WinEventDelegate _fgCallback;
        private readonly WinEventDelegate _menuCallback;
        private IntPtr _fgHookHandle;
        private IntPtr _menuHookHandle;
        private bool _menuWatchEnabled;
        private readonly bool _skipOwnProcess;

        public event Action<string> ForegroundProcessChanged;
        public event Action<ForegroundWindowInfo> ForegroundTargetChanged;
        public event Action<IntPtr> MenuPopupStarted;
        public event Action<IntPtr> MenuPopupEnded;

        public bool IsMenuPopupHookActive { get { return _menuHookHandle != IntPtr.Zero; } }

        public ForegroundWindowWatcher() : this(true) { }

        internal ForegroundWindowWatcher(bool skipOwnProcess)
        {
            _skipOwnProcess = skipOwnProcess;
            _fgCallback = OnForegroundWinEvent;
            _menuCallback = OnMenuPopupWinEvent;
            EnsureHookAlive();
        }

        public void EnsureHookAlive()
        {
            Unhook(ref _fgHookHandle);
            uint flags = WINEVENT_OUTOFCONTEXT | (_skipOwnProcess ? WINEVENT_SKIPOWNPROCESS : 0u);
            _fgHookHandle = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _fgCallback, 0, 0, flags);
            if (_menuWatchEnabled) ArmMenuPopupHook();
            else Unhook(ref _menuHookHandle);
        }

        public void SetMenuPopupWatchEnabled(bool enabled)
        {
            if (_menuWatchEnabled == enabled) return;
            _menuWatchEnabled = enabled;
            if (enabled) ArmMenuPopupHook();
            else Unhook(ref _menuHookHandle);
        }

        private void ArmMenuPopupHook()
        {
            if (_menuHookHandle != IntPtr.Zero) return;
            uint flags = WINEVENT_OUTOFCONTEXT | (_skipOwnProcess ? WINEVENT_SKIPOWNPROCESS : 0u);
            _menuHookHandle = SetWinEventHook(EVENT_SYSTEM_MENUPOPUPSTART, EVENT_SYSTEM_MENUPOPUPEND, IntPtr.Zero, _menuCallback, 0, 0, flags);
        }

        private static void Unhook(ref IntPtr handle)
        {
            if (handle != IntPtr.Zero)
            {
                try { UnhookWinEvent(handle); } catch { }
                handle = IntPtr.Zero;
            }
        }

        private void OnForegroundWinEvent(IntPtr h, uint ev, IntPtr hwnd, int idObj, int idChild, uint tid, uint t)
        {
            if (hwnd == IntPtr.Zero) return;
            ForegroundWindowInfo info = NativeClipboard.GetForegroundWindowInfo(hwnd, false);
            if (string.IsNullOrEmpty(info.ProcessName)) return;
            Action<string> ph = ForegroundProcessChanged;
            if (ph != null) ph(info.ProcessName);
            Action<ForegroundWindowInfo> th = ForegroundTargetChanged;
            if (th != null) th(info);
        }

        private void OnMenuPopupWinEvent(IntPtr h, uint ev, IntPtr hwnd, int idObj, int idChild, uint tid, uint t)
        {
            if (!_menuWatchEnabled) return;
            Action<IntPtr> mh = ev == EVENT_SYSTEM_MENUPOPUPSTART ? MenuPopupStarted : MenuPopupEnded;
            if (mh != null) mh(hwnd);
        }

        public void Dispose()
        {
            _menuWatchEnabled = false;
            Unhook(ref _menuHookHandle);
            Unhook(ref _fgHookHandle);
        }
    }
}
