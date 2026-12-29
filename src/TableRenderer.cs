using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace TableClipImg
{
    public class RenderResult
    {
        public bool Skipped;
        public string Reason;
        public byte[] PngBytes;
        public byte[] DibBytes;
        public int Rows, Cols, Cells, PixelWidth, PixelHeight;
        public long ElapsedMs;
    }

    public class OffscreenRenderForm : Form
    {
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        public WebView2 WebView { get; private set; }

        public OffscreenRenderForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            Size = new Size(1280, 900);
            Opacity = 0.01;
            WebView = new WebView2 { Dock = DockStyle.Fill };
            Controls.Add(WebView);
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE; return cp; }
        }
    }

    /// <summary>
    /// On-demand lazy WebView2 table renderer with automatic 60s idle teardown so daily steady-state
    /// keeps 0 background msedgewebview2.exe subprocesses and 0 MB browser RAM.
    /// </summary>
    public class TableRenderer : IDisposable
    {
        private const int IdleTeardownMs = 60000;
        private OffscreenRenderForm _hostForm;
        private System.Windows.Forms.Timer _idleTimer;
        private bool _initialized, _disposed;
        private readonly SemaphoreSlim _renderGate = new SemaphoreSlim(1, 1);
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };

        public bool IsReady { get { return _initialized && !_disposed && _hostForm != null && !_hostForm.IsDisposed; } }

        public Task InitializeAsync() { return EnsureInitializedAsync(); }

        public async Task EnsureInitializedAsync()
        {
            if (_disposed || IsReady) return;
            await _renderGate.WaitAsync();
            try
            {
                if (_disposed || IsReady) return;
                _hostForm = new OffscreenRenderForm();
                _hostForm.Show();

                string userDataDir = Path.Combine(AppSettings.DataDir, "WebView2Data");
                CoreWebView2EnvironmentOptions options = new CoreWebView2EnvironmentOptions
                {
                    AdditionalBrowserArguments =
                        "--disable-background-timer-throttling --disable-renderer-backgrounding " +
                        "--disable-backgrounding-occluded-windows --disable-extensions --disable-sync " +
                        "--disable-default-apps --disable-component-update --no-first-run " +
                        "--disable-features=Translate,OptimizationHints,MediaRouter,CalculateNativeWinOcclusion"
                };

                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, userDataDir, options);
                await _hostForm.WebView.EnsureCoreWebView2Async(env);

                CoreWebView2 core = _hostForm.WebView.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.Settings.IsScriptEnabled = true;

                TaskCompletionSource<bool> navDone = new TaskCompletionSource<bool>();
                EventHandler<CoreWebView2NavigationCompletedEventArgs> h = null;
                h = delegate(object s, CoreWebView2NavigationCompletedEventArgs e) { core.NavigationCompleted -= h; navDone.TrySetResult(e.IsSuccess); };
                core.NavigationCompleted += h;
                core.NavigateToString(HostTemplateHtml);
                await navDone.Task;

                _initialized = true;
                ArmIdleTimer();
                AppLogger.Log("WebView2 renderer lazily initialized (auto-unload after 60s idle).");
            }
            finally { _renderGate.Release(); }
        }

        private void ArmIdleTimer()
        {
            if (_disposed) return;
            if (_idleTimer == null)
            {
                _idleTimer = new System.Windows.Forms.Timer { Interval = IdleTeardownMs };
                _idleTimer.Tick += delegate { UnloadIdleNow(); };
            }
            _idleTimer.Stop();
            _idleTimer.Start();
        }

        public void UnloadIdleNow()
        {
            if (_idleTimer != null) _idleTimer.Stop();
            if (!_initialized) return;
            if (!_renderGate.Wait(0)) { ArmIdleTimer(); return; }
            try
            {
                _initialized = false;
                if (_hostForm != null && !_hostForm.IsDisposed)
                {
                    try { _hostForm.Close(); _hostForm.Dispose(); } catch { }
                    _hostForm = null;
                }
                AppLogger.Log("WebView2 renderer unloaded on idle (0 msedgewebview2 subprocesses).");
            }
            finally { _renderGate.Release(); }
        }

        public async Task<RenderResult> RenderTableHtmlAsync(string rawHtml, string sourceUrl, AppSettings settings, bool forceManual)
        {
            RenderResult result = new RenderResult();
            if (_disposed) { result.Skipped = true; result.Reason = "disposed"; return result; }
            if (!IsReady) await EnsureInitializedAsync();
            if (!IsReady) { result.Skipped = true; result.Reason = "renderer-not-ready"; return result; }

            Stopwatch sw = Stopwatch.StartNew();
            await _renderGate.WaitAsync();
            try
            {
                if (!IsReady) { result.Skipped = true; result.Reason = "renderer-not-ready"; return result; }
                if (_idleTimer != null) _idleTimer.Stop();

                CoreWebView2 core = _hostForm.WebView.CoreWebView2;
                var payload = new Dictionary<string, object>
                {
                    { "html", rawHtml ?? "" }, { "sourceUrl", sourceUrl ?? "" },
                    { "includeSingleCell", forceManual || settings.IncludeSingleCell }, { "forceManual", forceManual },
                    { "maxRows", forceManual ? 400 : settings.MaxRows }, { "maxCols", forceManual ? 80 : settings.MaxCols },
                    { "maxCells", forceManual ? 5000 : settings.MaxCells }
                };

                Dictionary<string, object> meta = ParseJsonObject(await core.ExecuteScriptAsync("window.__prepareTable(" + _json.Serialize(payload) + ");"));
                if (meta == null) { result.Skipped = true; result.Reason = "meta-parse-failed"; return result; }
                if (GetBool(meta, "skip")) { result.Skipped = true; result.Reason = GetString(meta, "reason"); return result; }

                if (GetBool(meta, "hasImages"))
                {
                    await Task.Delay(180);
                    Dictionary<string, object> m2 = ParseJsonObject(await core.ExecuteScriptAsync("window.__measureBox();"));
                    if (m2 != null && GetDouble(m2, "width") > 0)
                        foreach (string key in new[] { "x", "y", "width", "height" }) meta[key] = m2[key];
                }
                else await Task.Delay(16);

                double boxX = GetDouble(meta, "x"), boxY = GetDouble(meta, "y"), boxW = GetDouble(meta, "width"), boxH = GetDouble(meta, "height");
                result.Rows = GetInt(meta, "rows"); result.Cols = GetInt(meta, "cols"); result.Cells = GetInt(meta, "cells");
                if (boxW < 4 || boxH < 4) { result.Skipped = true; result.Reason = "empty-box"; return result; }

                double scale = settings.RenderScale;
                if (boxW * scale > 4200.0) scale = Math.Max(1.0, 4200.0 / boxW);
                if (boxH * scale > 6400.0) scale = Math.Max(1.0, Math.Min(scale, 6400.0 / boxH));
                if (boxW * scale > 6000.0 || boxH * scale > 10000.0) { result.Skipped = true; result.Reason = "pixel-too-large"; return result; }

                var cdpParams = new Dictionary<string, object>
                {
                    { "format", "png" }, { "fromSurface", true }, { "captureBeyondViewport", true },
                    { "clip", new Dictionary<string, object> { { "x", Math.Max(0, Math.Floor(boxX)) }, { "y", Math.Max(0, Math.Floor(boxY)) }, { "width", Math.Ceiling(boxW) }, { "height", Math.Ceiling(boxH) }, { "scale", scale } } }
                };

                Dictionary<string, object> cdpRes = _json.Deserialize<Dictionary<string, object>>(
                    await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", _json.Serialize(cdpParams)));
                string b64 = (cdpRes != null && cdpRes.ContainsKey("data")) ? (cdpRes["data"] as string) : null;
                if (string.IsNullOrEmpty(b64)) { result.Skipped = true; result.Reason = "cdp-empty"; return result; }

                result.PngBytes = Convert.FromBase64String(b64);
                result.PixelWidth = (int)Math.Round(boxW * scale);
                result.PixelHeight = (int)Math.Round(boxH * scale);
                result.ElapsedMs = sw.ElapsedMilliseconds;
                await core.ExecuteScriptAsync("window.__clearTable();");
                return result;
            }
            catch (Exception ex)
            {
                AppLogger.Log("RenderTableHtmlAsync error: " + ex.Message);
                result.Skipped = true; result.Reason = "exception:" + ex.Message;
                return result;
            }
            finally
            {
                if (IsReady) ArmIdleTimer();
                _renderGate.Release();
            }
        }

        private Dictionary<string, object> ParseJsonObject(string scriptReturn)
        {
            if (string.IsNullOrEmpty(scriptReturn) || scriptReturn == "null") return null;
            try
            {
                object obj = _json.DeserializeObject(scriptReturn);
                if (obj is string) obj = _json.DeserializeObject((string)obj);
                return obj as Dictionary<string, object>;
            }
            catch { return null; }
        }

        private static bool GetBool(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) && v is bool && (bool)v; }
        private static string GetString(Dictionary<string, object> d, string k) { object v; return (d != null && d.TryGetValue(k, out v) && v != null) ? v.ToString() : ""; }
        private static int GetInt(Dictionary<string, object> d, string k) { object v; return (d != null && d.TryGetValue(k, out v) && v != null) ? Convert.ToInt32(v) : 0; }
        private static double GetDouble(Dictionary<string, object> d, string k) { object v; return (d != null && d.TryGetValue(k, out v) && v != null) ? Convert.ToDouble(v) : 0.0; }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_idleTimer != null) { try { _idleTimer.Stop(); _idleTimer.Dispose(); } catch { } _idleTimer = null; }
            if (_hostForm != null && !_hostForm.IsDisposed) { try { _hostForm.Close(); _hostForm.Dispose(); } catch { } _hostForm = null; }
            _renderGate.Dispose();
        }

        private const string HostTemplateHtml = @"<!DOCTYPE html><html><head><meta charset=""utf-8""><style id=""__base_style"">
html,body{margin:0!important;padding:0!important;background:#fff!important;overflow:visible!important;width:max-content!important;min-width:100%;height:auto!important;}
#__wrap{display:inline-block;width:max-content;padding:12px;background:#fff;box-sizing:border-box;font-family:'Microsoft YaHei','PingFang SC','Segoe UI',Arial,sans-serif;color:#1f2329;-webkit-font-smoothing:antialiased;}
:where(#__wrap table){border-collapse:collapse;border-spacing:0;color:#1f2329;font-size:13px;line-height:1.45;}
:where(#__wrap td,#__wrap th){padding:4px 8px;min-width:24px;min-height:20px;box-sizing:border-box;vertical-align:middle;}
:where(#__wrap th){font-weight:600;}
#__wrap table{margin-left:0!important;margin-right:0!important;}
:where(#__wrap td,#__wrap th){overflow-wrap:break-word;}
#__wrap td p,#__wrap th p{margin-top:0!important;margin-bottom:2px!important;text-indent:0!important;}
#__wrap td p:last-child,#__wrap th p:last-child{margin-bottom:0!important;}
</style><style id=""__doc_style""></style></head><body><div id=""__wrap""></div><script>(function(){
var wrap=document.getElementById('__wrap'),docStyleEl=document.getElementById('__doc_style');
function sanitizeCss(t){return t?t.replace(/<!--|-->/g,'').replace(/@import[^;]+;/gi,'').replace(/@page[^{]*\{[^}]*\}/gi,'').replace(/\b(html|body)\s*\{/gi,'.____noop_$1{'):'';}
function hasVisBorder(cs){var s=[[cs.borderTopWidth,cs.borderTopStyle,cs.borderTopColor],[cs.borderRightWidth,cs.borderRightStyle,cs.borderRightColor],[cs.borderBottomWidth,cs.borderBottomStyle,cs.borderBottomColor],[cs.borderLeftWidth,cs.borderLeftStyle,cs.borderLeftColor]];for(var i=0;i<4;i++){if((parseFloat(s[i][0])||0)>0.1&&s[i][1]&&s[i][1]!=='none'&&s[i][1]!=='hidden'&&s[i][2]!=='rgba(0, 0, 0, 0)'&&s[i][2]!=='transparent')return true;}return false;}
function rgba(s){
    var m=/^rgba?\((\d+),\s*(\d+),\s*(\d+)(?:,\s*([\d.]+))?\)$/.exec(s);
    return m?[+m[1],+m[2],+m[3],m[4]===undefined?1:+m[4]]:null;
}
function composite(top,bottom){
    var a=top[3];
    return [top[0]*a+bottom[0]*(1-a),top[1]*a+bottom[1]*(1-a),top[2]*a+bottom[2]*(1-a)];
}
// Read all computed styles before changing any cell. Avoid treating translucent white as an opaque canvas.
var nowrapCells=[];
function planTable(tbl,changes,colors){
    var backgrounds=new Map([[wrap,[255,255,255,false]]]);
    function backdrop(el){
        if(backgrounds.has(el))return backgrounds.get(el);
        var cs=getComputedStyle(el),bg=rgba(cs.backgroundColor),out=null;
        if(bg&&cs.backgroundImage==='none'){
            var lower=bg[3]===1?[0,0,0]:backdrop(el.parentElement);
            if(lower)out=bg[3]===0?lower:composite(bg,lower).concat(true);
        }
        backgrounds.set(el,out);
        return out;
    }
    function planText(node){
        if(!/\S/.test(node.data))return;
        var el=node.parentElement,bg=backdrop(el),fg=rgba(getComputedStyle(el).color);
        if(!bg||!fg||!fg[3])return;
        var ink=composite(fg,bg);
        if(Math.max(Math.abs(ink[0]-bg[0]),Math.abs(ink[1]-bg[1]),Math.abs(ink[2]-bg[2]))>=28)return;
        var color=bg[0]*.299+bg[1]*.587+bg[2]*.114<120?'#fff':'#1f2329';
        // A wrapper could match an author rule such as td > span {text-decoration:line-through}.
        // Keep the original tree and pin each child's computed ink unless it needs its own fix.
        colors.set(el,color);
        for(var child=el.firstElementChild;child;child=child.nextElementSibling){
            if(!colors.has(child))colors.set(child,getComputedStyle(child).color);
        }
    }
    function hasWidth(el){
        return el.computedStyleMap().get('width').toString()!=='auto';
    }
    var ruled=hasVisBorder(getComputedStyle(tbl)),sized=hasWidth(tbl),cells=[];
    tbl.querySelectorAll('thead,tbody,tfoot,tr,td,th').forEach(function(el){
        if(el.closest('table')!==tbl)return;
        if(!ruled&&hasVisBorder(getComputedStyle(el)))ruled=true;
        if(el.tagName==='TD'||el.tagName==='TH')cells.push(el);
    });
    cells.forEach(function(c){
        var cs=getComputedStyle(c),bg=backdrop(c);
        var shade=c.tagName==='TH'&&bg&&!bg[3];
        var px=parseFloat(cs.paddingLeft)<2&&parseFloat(cs.paddingRight)<2;
        var py=parseFloat(cs.paddingTop)<2&&parseFloat(cs.paddingBottom)<2;
        var nw=cs.whiteSpace==='nowrap',auto=!sized&&!hasWidth(c);
        if(nw)nowrapCells.push(c);
        var walker=document.createTreeWalker(c,NodeFilter.SHOW_TEXT),node;
        while((node=walker.nextNode()))if(node.parentElement.closest('table')===tbl)planText(node);
        changes.push(function(){
            if(!ruled)c.style.border='1px solid #d4d8df';
            if(shade)c.style.backgroundColor='#f6f8fa';
            if(px){c.style.paddingLeft='6px';c.style.paddingRight='6px';}
            if(py){c.style.paddingTop='4px';c.style.paddingBottom='4px';}
            var tx=(c.textContent||'').trim();
            if(!tx&&!c.children.length)c.innerHTML='&nbsp;';
            else if(auto){
                var ml=c.querySelector('br')!==null||c.querySelectorAll('p,div').length>1||tx.indexOf('\n')>=0;
                if(c.colSpan===1&&!ml&&tx.length<=16){c.style.whiteSpace='nowrap';if(!nw)nowrapCells.push(c);}
                else if(tx.length>22){
                    if(!c.style.maxWidth)c.style.maxWidth=(360*c.colSpan)+'px';
                    if(nw)c.style.whiteSpace='normal';
                }
            }
        });
    });
}
function measureTable(){
    // Fixed columns may clip a price outside the screenshot. Wrap just the cells that overflow.
    var overflow=nowrapCells.filter(function(c){return c.scrollWidth>c.clientWidth;});
    overflow.forEach(function(c){
        c.style.setProperty('white-space','normal','important');
        c.style.setProperty('overflow-wrap','anywhere','important');
    });
    return wrap.getBoundingClientRect();
}
window.__clearTable=function(){nowrapCells=[];wrap.innerHTML='';docStyleEl.textContent='';};
window.__measureBox=function(){var r=measureTable();return{skip:false,x:r.left+window.scrollX,y:r.top+window.scrollY,width:r.width,height:r.height};};
window.__prepareTable=function(cfg){
window.__clearTable();
var parsed=new DOMParser().parseFromString(cfg.html||'','text/html');
parsed.querySelectorAll('script,iframe,object,embed,link,noscript,meta,title,template').forEach(function(e){e.remove();});
var cssParts=[];parsed.querySelectorAll('style').forEach(function(e){cssParts.push(sanitizeCss(e.textContent||''));e.remove();});
var topTables=[];(parsed.body?parsed.body.querySelectorAll('table'):[]).forEach(function(t){var p=t.parentElement,n=false;while(p){if(p.tagName==='TABLE'){n=true;break;}p=p.parentElement;}if(!n)topTables.push(t);});
if(!topTables.length)return{skip:true,reason:'no-table'};
var tblTxt=0,outTxt=0;topTables.forEach(function(t){tblTxt+=(t.textContent||'').replace(/\s+/g,'').length;});
if(parsed.body){var w=parsed.createTreeWalker(parsed.body,NodeFilter.SHOW_TEXT,null,false),nd;while((nd=w.nextNode())){var v=(nd.nodeValue||'').replace(/\s+/g,'');if(!v)continue;var c=nd.parentElement,ig=false;while(c){var g=c.tagName;if(g==='TABLE'||g==='STYLE'||g==='SCRIPT'||g==='NOSCRIPT'||g==='XML'||(c.hasAttribute&&(c.hasAttribute('hidden')||/display\s*:\s*none/i.test(c.getAttribute('style')||'')))){ig=true;break;}c=c.parentElement;}if(!ig)outTxt+=v.length;}}
if(!cfg.forceManual&&(outTxt>120||(outTxt>60&&outTxt*2>tblTxt)))return{skip:true,reason:'mixed-article('+outTxt+'/'+tblTxt+')'};
var rows=0,cols=0,cells=0;topTables.forEach(function(t){rows+=t.rows.length;for(var r=0;r<t.rows.length;r++){var cc=0;for(var c=0;c<t.rows[r].cells.length;c++){cells++;cc+=Math.max(1,t.rows[r].cells[c].colSpan||1);}if(cc>cols)cols=cc;}});
if(!cells)return{skip:true,reason:'empty-cells'};
if(!cfg.includeSingleCell&&cells<=1)return{skip:true,reason:'single-cell'};
if(rows>cfg.maxRows||cols>cfg.maxCols||cells>cfg.maxCells)return{skip:true,reason:'too-large('+rows+'x'+cols+')'};
docStyleEl.textContent=cssParts.join('\n');
topTables.forEach(function(t,idx){var imp=document.importNode(t,true);if(idx>0)imp.style.marginTop='12px';wrap.appendChild(imp);});
var changes=[],colors=new Map();
wrap.querySelectorAll('table').forEach(function(tbl){planTable(tbl,changes,colors);});
changes.forEach(function(apply){apply();});
colors.forEach(function(color,el){el.style.setProperty('color',color,'important');});
var r=measureTable();return{skip:false,rows:rows,cols:cols,cells:cells,hasImages:wrap.querySelectorAll('img').length>0,x:r.left+window.scrollX,y:r.top+window.scrollY,width:r.width,height:r.height};};})();</script></body></html>";
    }
}
