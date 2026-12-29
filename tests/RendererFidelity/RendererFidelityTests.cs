using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace TableClipImg
{
    // Standalone, compiles with Replay.ps1 only. No clipboard listener or live app startup.
    internal static class RendererFidelityTests
    {
        private static readonly AppSettings Config = new AppSettings { RenderScale = 1.5 };
        private static readonly List<string> Log = new List<string>();
        private static int failures, checks, resourceRequests;
        private static string dir;

        private static void Record(string text) { Log.Add(text); Console.WriteLine(text); }
        private static void Check(bool ok, string name)
        {
            checks++;
            if (!ok) { failures++; Record("FAIL " + name); }
        }

        private static string Page(string tables, string css = "")
        {
            return "<!doctype html><html><head><meta charset='utf-8'>" +
                "<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; style-src 'unsafe-inline'\">" +
                "<style>body{margin:12px}table{border-collapse:collapse;font-family:Microsoft YaHei;font-size:13px;line-height:1.45}" +
                "th,td{padding:4px 8px;box-sizing:border-box}" + css + "</style></head><body>" + tables + "</body></html>";
        }

        private static Dictionary<string,string> Cases()
        {
            var cases = new Dictionary<string,string>();
            cases["layers"] = Page("<table style='background:#1e293b;color:white'>" +
                "<thead style='background:rgba(234,88,12,0.25)'><tr><th>H H H H</th><th>H H H H</th></tr></thead>" +
                "<tbody style='background:rgba(255,255,255,0.12)'><tr><td>B B B B</td><td>B B B B</td></tr></tbody>" +
                "<tfoot style='color:#ffcf51'><tr><td>F F F F</td><td>F F F F</td></tr></tfoot></table>" +
                "<table><tr style='background:#1e293b;color:white'><td style='background:rgba(234,88,12,0.25)'>C C C</td>" +
                "<td style='background:rgba(255,255,255,0.12)'>D D D</td></tr><tr><td style='background:rgba(0,0,0,0.04)'>G G G G</td><td></td></tr></table>");
            cases["header"] = Page("<table><tr style='background:#1e293b;color:#fff'><th>HEADER HHH</th><th>HEADER HHH</th></tr></table>");
            cases["alpha"] = Page("<table><tr style='background:#1e293b;color:white'><td style='background:rgba(255,255,255,.4)'>WHITE HHHH</td><td style='background:rgba(255,255,255,.4)'>WHITE HHHH</td></tr></table>");
            cases["contrast"] = Page("<table><tr><td style='background:#fff'><span style='color:white'>WHITE HHH</span></td><td></td></tr></table>");
            var rows = new StringBuilder("<table class='tl'>");
            for (int r=0; r<14; r++)
            {
                rows.Append(r==13?"<tr class='bot-row'>":"<tr>");
                for (int c=0;c<4;c++) rows.Append(r==0?"<th>Title</th>":"<td>Item</td>");
                rows.Append("</tr>");
            }
            cases["sparse"] = Page(rows + "</table>",
                "td,th{border:none}table.tl th{border-top:3px solid #168042;border-bottom:2px solid #006ae6}" +
                "table.tl tr.bot-row td{border-bottom:3px solid #dc2626}");
            cases["scope"] = Page("<table class='tl'><tbody class='group'><tr class='bot-row'><td class='cost'>A</td><td>B</td></tr></tbody></table>" +
                "<table><tbody class='group'><tr class='bot-row'><td class='cost'>C</td><td>D</td></tr></tbody></table>",
                "table.tl>tbody.group tr.bot-row>td.cost{background:#218559}" +
                "td.cost{background:#f0bd14} td[hidden]{background:#dd1177}");
            cases["plain"] = Page("<table><tr><th>Header</th><th>Header</th></tr><tr><td>11</td><td>22</td></tr></table>");
            cases["size"] = Page("<table style='width:300px;table-layout:fixed'><tr style='height:70px'>" +
                "<td style='width:110px;background:#2166cc'>L</td><td style='background:#c55010'>R</td></tr>" +
                "<tr><td colspan='2' style='background:#f8eebb'>这是合并后的长文说明，需要按合并后的宽度换行，保留指定行高和颜色，长内容不能挤宽整张表格或被裁剪。</td></tr></table>");
            const string full = "1 1 1   2 2 2   3 3 3";
            Func<string,string,string> decorated = (style,body)=>Page("<table><tr><td style='" + style + "'>" + body +
                "</td><td>对照无样式</td></tr></table>");
            const string strike = "text-decoration:line-through";
            cases["full"] = decorated(strike,full);
            cases["inline"] = decorated(strike,"1 1 1   <span style='text-decoration:none'>2 2 2</span>   3 3 3");
            cases["block"] = decorated(strike,"1 1 1   <span style='display:inline-block;text-decoration:none'>2 2 2</span>   3 3 3");
            cases["colored"] = decorated("", "<del style='text-decoration-color:#dc2626'>1 1 1</del>   2 2 2   3 3 3");
            cases["inline-line"] = cases["inline"].Replace("text-decoration:", "text-decoration-line:");
            cases["block-line"] = cases["block"].Replace("text-decoration:", "text-decoration-line:");
            cases["colored-short"] = decorated("", "<span style='text-decoration:#dc2626 line-through'>1 1 1</span>   2 2 2   3 3 3");
            cases["last"] = Page(rows + "</table>", "table.tl tr.bot-row td{border-bottom:3px solid #dc2626}");
            cases["attrs"] = Page("<table width='280'><tr height='60'><td width='88' bgcolor='#2166cc'>ABC</td>" +
                "<td style='height:52.5pt;background:#c55010'>DEF</td></tr></table>");
            cases["nested"] = Page("<table><tr><td style='color:white;background:white'>HHHH " +
                "<span style='background:#1e293b'>HHHHHH</span></td><td></td></tr></table>");
            cases["prices"] = Page("<table><tr><td class='old'><span>1 1 1</span> 2 2 2 3 3 3</td>" +
                "<td><span>1 1 1</span> 2 2 2 3 3 3</td></tr></table>", ".old span{text-decoration:line-through}");
            cases["stack"] = Page("<table class='sheet'><tr class='layer'><td><b>HHHHHH</b></td><td class='tint'>HHHHHH</td></tr></table>",
                "table.sheet{background:#1e293b;color:#fff}table.sheet>tbody{background:rgba(255,255,255,.12)}" +
                "tr.layer{background:rgba(234,88,12,.25);color:#ffcf51}tr.layer>td.tint{background:rgba(255,255,255,.4);color:#fff}" +
                "table.sheet>tr.layer td{background:#dd1177}");
            cases["plain-borderless"] = Page("<table><tr><td>AAA</td><td>BBB</td></tr><tr><td>11</td><td>22</td></tr></table>",
                "td{border:none}");
            return cases;
        }

        private static Dictionary<string,string> ReviewCases()
        {
            var cases = new Dictionary<string,string>();
            const string grid="td{width:160px}td,th{border:1px solid #8896a5}";
            const string row="<table><tr><td>{0}</td><td>3 3 3 3</td></tr></table>";
            const string prices="<span class='old'>199.00</span> 89.00";
            cases["light"]=Page(string.Format(row,prices).Replace("<td><span","<td style='color:#e6e6e6;background:#fff'><span"),
                grid+"td>span{color:#333;text-decoration:line-through}");
            cases["merged-cut"]=Page("<table style='table-layout:fixed;width:190px'><tr style='height:48pt'>"+
                "<td rowspan='2' style='background:#e9f2f7;width:70px'>Name</td>"+
                "<td colspan='2' style='background:#ffeeb2;white-space:nowrap'><del>123456789.00</del> 优惠价 "+
                "<strong style='color:#d21117'>899.00</strong></td></tr><tr><td style='background:#adcdee'>L</td>"+
                "<td style='background:#39a785'>R</td></tr></table>");
            cases["merged-soft"]=cases["merged-cut"].Replace("white-space:nowrap","");
            cases["attr-end"]=Page("<table style='table-layout:fixed;width:180px'><tr><td>特价</td>"+
                "<td nowrap><del>123456789.00</del> <b style='color:#d21117'>899.00</b></td></tr></table>");
            cases["visreset"]=Page(string.Format(row,prices.Replace("class='old'","style='text-decoration:line-through'")),
                grid+"td span{text-decoration-color:#fff}");
            cases["printref"]=Page(string.Format(row,prices),grid+".old{text-decoration:line-through}");
            cases["printclear"]=Page(string.Format(row,prices),grid+".old{text-decoration:line-through}"+
                "@media print{td > span.old{text-decoration:none}}");
            var two=string.Format(row,"1 1 1 1 2 2 2 2");
            string grouped=two.Replace("<table>","<table class='first'>")+two.Replace("<table>","<table class='second'>");
            cases["cond-group"]=Page(grouped,grid+"table.first td, .foo:not(.sale){text-decoration:line-through}");
            cases["cond-comma"]=Page(grouped,grid+"@media print{@media all{td{color:red}}}"+
                "table.first td, .foo:is(.sale, td, .other){text-decoration:line-through}");
            // Verify the color of the ancestor's line separately from the child's glyphs.
            const string scoped="<table><tr><td class='scope'>{0} 新价66</td><td><span>对照</span></td><td>1</td></tr></table>";
            const string old="<span>旧价99</span>";
            cases["child-scope"]=Page(string.Format(scoped,old),".scope > span{text-decoration:line-through}");
            cases["row-scope"]=Page(string.Format(scoped,old),"tr .scope span{text-decoration:line-through}");
            cases["scope-ref"]=Page(string.Format(scoped,"<s>旧价99</s>"));
            cases["own-line"]=Page(string.Format(scoped,
                "<span style='text-decoration-line:line-through;color:#c01518;font-weight:bold;font-style:italic'>旧价99</span>"));
            cases["parent-line"]=Page(string.Format(scoped,"<b><i><s><span style='color:#c01518'>旧价99</span></s></i></b>"));
            return cases;
        }

        private static void CheckDatesAndLimits()
        {
            const string row="<tr><td style='width:70px;white-space:nowrap'>2026-12-26</td><td>99</td></tr>";
            foreach(int count in new[]{1,129,130}){
                string key="date-"+count;
                var r=FastGdiTableRenderer.RenderTableHtml(Page("<table>"+string.Concat(Enumerable.Repeat(row,count))+"</table>"),Config,false);
                bool ok=!r.Skipped && r.Rows==count && r.Cells==count*2 && r.DibBytes!=null && r.PngBytes!=null;
                if(ok){
                    File.WriteAllBytes(PathFor("gdi",key),r.PngBytes);
                    var p=new Pixels(PathFor("gdi",key));
                    int lines=p.TextLines(new Rectangle(30,19,120,p.H-38));
                    Record("gdi "+key+" "+p.W+"x"+p.H+" text lines="+lines+" dib="+r.DibBytes.Length);
                    ok=lines==count && p.H<=count*60+40 && p.W>=240 && p.W<320;
                }
                Check(ok,"gdi "+key+" rows and one visible date per row");
            }
            var wide=FastGdiTableRenderer.RenderTableHtml(Page("<table style='table-layout:fixed;width:4000px'><tr>"+
                string.Concat(Enumerable.Repeat("<td>99</td>",25))+"</tr></table>"),Config,false);
            Check(!wide.Skipped && wide.Cols==25 && wide.PixelWidth>=4000 && wide.PixelWidth<=6000 &&
                wide.DibBytes!=null && wide.PngBytes!=null && Config.RenderScale==1.5,"gdi fit at native scale without changing settings");
        }

        private static void InspectReview(string engine)
        {
            Func<string,Pixels> img=k=>new Pixels(PathFor(engine,k));
            foreach(string key in new[]{"light","visreset","printref","printclear"}){
                var p=img(key);
                int bar=p.Longest(20,170,22,60),current=p.Longest(102,152,22,60);
                Record(engine+" "+key+" strike="+bar+" current="+current);
                Check(bar>=45 && bar<80 && current<15,engine+" "+key+" only old price struck");
                if(key=="light" && engine!="edge") Check(p.Count(0,120,102,22,152,60)>60,engine+" current price is legible");
            }
            foreach(string key in new[]{"cond-group","cond-comma"}){
                var p=img(key);
                int second=engine=="edge"?66:engine=="gdi"?94:84;
                Check(p.Longest(20,190,22,60)>100 && p.Longest(20,190,second,second+31)<20 &&
                    p.Count(0,120,28,second,173,second+31)>75,engine+" "+key+" first table only");
            }
            var reference=img("scope-ref");
            foreach(string key in new[]{"child-scope","row-scope"}){
                var scoped=img(key);
                Check(scoped.Longest(25,108,22,60)>45 && reference.Data.SequenceEqual(scoped.Data),engine+" "+key+" exact first span only");
            }
            var own=img("own-line");var parent=img("parent-line");
            int childRed=Enumerable.Range(22,38).Max(y=>own.Count(0xc01518,4,24,y,110,y+1));
            int parentBar=parent.Longest(24,110,22,60);
            Record(engine+" red strike pixels="+childRed+" inherited dark strike="+parentBar);
            Check(childRed>=45 && parentBar>=45 && own.Longest(24,110,22,60)<14 &&
                own.Bounds(0xc01518).Right<110 && parent.Bounds(0xc01518).Right<110 &&
                parent.Count(0xc01518,4)>100,engine+" local red ink with distinct own and ancestor line colors");
            foreach(string key in new[]{"merged-cut","merged-soft","attr-end"}){
                var p=img(key);
                int red=p.Count(0xd21117,2);
                var box=p.Bounds(0xd21117);
                Record(engine+" "+key+" red="+red+" box="+box);
                Check(red>220 && box.Width>=56 && box.Right<p.W-8 && box.Left>120,engine+" "+key+" full red price");
                if(engine!="edge" && key=="merged-cut")
                    Check(p.Data.SequenceEqual(img("merged-soft").Data) && p.Bounds(0xffeeb2).Contains(box),engine+" wrap price in its merged cell");
            }
        }

        private static void Edge(string edge, string html, string png)
        {
            var start = new ProcessStartInfo(edge, "--headless=new --window-size=700,680 --force-device-scale-factor=1.5 " +
                "--disable-gpu --disable-extensions --disable-default-apps --no-first-run --no-default-browser-check " +
                Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS") +
                " --user-data-dir=\"" + Path.Combine(Path.GetTempPath(),"edge") + "\" --screenshot=\"" + png +
                "\" \"" + new Uri(html).AbsoluteUri + "\"");
            start.UseShellExecute=false;
            start.CreateNoWindow=true;
            start.WindowStyle=ProcessWindowStyle.Hidden;
            using(var p=Process.Start(start))
            {
                if (!p.WaitForExit(25000) || p.ExitCode!=0 || !File.Exists(png)) throw new Exception("Edge failed " + html);
            }
        }

        private static string PathFor(string engine,string key) { return Path.Combine(dir,engine+"-"+key+".png"); }
        private static async Task<RenderResult> Draw(TableRenderer w,string html)
        {
            var r=w==null ? FastGdiTableRenderer.RenderTableHtml(html,Config,false) :
                await w.RenderTableHtmlAsync(html,"",Config,false);
            if (r==null||r.Skipped||r.PngBytes==null||r.Rows==0) throw new Exception("render skipped: "+(r==null?"null":r.Reason));
            return r;
        }

        private static async Task Perf(TableRenderer w,string name,string html,int n)
        {
            for(int i=0;i<3;i++) await Draw(w,html);
            var times=new List<double>();
            for(int i=0;i<n;i++){
                var sw=Stopwatch.StartNew(); await Draw(w,html); sw.Stop();
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            Record(string.Format(CultureInfo.InvariantCulture,"BENCH {0} n={1} p50={2:F2} p95={3:F2} mean={4:F2}ms",
                name,n,times[(n-1)/2],times[(int)Math.Ceiling(n*.95)-1],times.Average()));
        }
        private static async Task Guards(TableRenderer w)
        {
            string engine=w==null?"gdi":"wv";
            var inputs=new Dictionary<string,string>{
                {"no-table", Page("<p>No table</p>")},
                {"mixed-article", Page(new string('x',121)+"<table><tr><td>A</td><td>B</td></tr></table>")},
                {"single-cell", Page("<table><tr><td>A</td></tr></table>")},
                {"too-large", Page("<table><tr><td colspan='41'>A</td><td>B</td></tr></table>")},
                {"pixel-too-large", Page("<table style='width:9000px'><tr><td>A</td><td>B</td></tr></table>")}
            };
            foreach(var pair in inputs){
                var r=w==null ? FastGdiTableRenderer.RenderTableHtml(pair.Value,Config,false) :
                    await w.RenderTableHtmlAsync(pair.Value,"",Config,false);
                Record(engine+" guard "+pair.Key+"="+(r.Reason??"rendered"));
                Check(r.Skipped&&r.Reason.StartsWith(pair.Key,StringComparison.Ordinal)&&r.PngBytes==null,engine+" guard "+pair.Key);
            }
            var merge=await Draw(w, Page("<table><tr><td rowspan='2'>A</td><td rowspan='2'>B</td></tr>" +
                "<tr></tr><tr><td>C</td><td>D</td></tr></table>"));
            Check(merge.Rows==3&&merge.Cols==2&&merge.Cells==4,engine+" full rowspan");
        }

        // Reject any subresource requests even if a future generated fixture accidentally adds an external URL.
        private static void BlockSubresources(TableRenderer renderer)
        {
            var host = typeof(TableRenderer).GetField("_hostForm",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var web = ((OffscreenRenderForm)host.GetValue(renderer)).WebView.CoreWebView2;
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += delegate(object sender, CoreWebView2WebResourceRequestedEventArgs args) {
                resourceRequests++;
                args.Response = web.Environment.CreateWebResourceResponse(null,403,"Offline","");
            };
        }

        private static async Task Run(string[] a)
        {
            var pages=Cases();
            foreach(var pair in ReviewCases()) pages.Add(pair.Key,pair.Value);
            var timer=Stopwatch.StartNew();
            foreach(var pair in pages){
                string file=Path.Combine(dir,pair.Key+".html");
                File.WriteAllText(file,pair.Value,new UTF8Encoding(false));
                if(a.Length>2 && a[2].Length>0) {
                    if (File.ReadAllText(Path.Combine(a[2],pair.Key+".html"))!=pair.Value) throw new Exception("Reference HTML mismatch");
                    File.Copy(Path.Combine(a[2],"edge-"+pair.Key+".png"),PathFor("edge",pair.Key));
                } else Edge(a[1],file,PathFor("edge",pair.Key));
            }
            Record("EDGE "+FileVersionInfo.GetVersionInfo(a[1]).FileVersion+" "+(a.Length>2?"reused":"fresh")+" batchMs="+timer.ElapsedMilliseconds);
            string legacy=Path.Combine(dir,"legacy.txt");
            Check(SnapDeckSelfTests.Legacy(legacy)==0,"legacy");
            Record(File.ReadAllLines(legacy)[0]);
            using(var renderer=new TableRenderer()){
                timer.Restart(); await renderer.InitializeAsync();
                BlockSubresources(renderer);
                Record("WV "+Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString(null)+" initMs="+timer.ElapsedMilliseconds);
                foreach(var pair in pages){
                    var g=await Draw(null,pair.Value);var w=await Draw(renderer,pair.Value);
                    File.WriteAllBytes(PathFor("gdi",pair.Key),g.PngBytes);
                    File.WriteAllBytes(PathFor("wv",pair.Key),w.PngBytes);
                }
                await Guards(null);
                await Guards(renderer);
                string grid=Page("<table>"+string.Concat(Enumerable.Repeat("<tr>"+
                    string.Concat(Enumerable.Repeat("<td><b>99</b></td><td>99</td>",4))+"</tr>",20))+"</table>");
                await Perf(null,"gdi-grid160",grid,25);
                await Perf(renderer,"wv-grid160",grid,15);
                await Perf(null,"gdi-sparse",pages["sparse"],50);
                await Perf(null,"gdi-layers",pages["layers"],50);
                await Perf(renderer,"wv-sparse",pages["sparse"],15);
                await Perf(renderer,"wv-layers",pages["layers"],15);
            }
            Record("blocked resource requests="+resourceRequests);
            Check(resourceRequests==0,"unexpected subresource requests");
            foreach(string engine in new[]{"edge","gdi","wv"}) Inspect(engine);
            Record("ORIGINAL checks="+checks+" failures="+failures);
            CheckDatesAndLimits();
            foreach(string engine in new[]{"edge","gdi","wv"}) InspectReview(engine);
        }
        [STAThread]
        public static int Main(string[] args)
        {
            dir=args[0];
            EventHandler start=null;
            start=async delegate {
                Application.Idle-=start;
                try { await Run(args); }
                catch(Exception e){failures++;Record(e.ToString());}
                finally{Application.ExitThread();}
            };
            Application.Idle+=start;
            Application.Run();
            Record("checks="+checks+" failures="+failures);
            File.WriteAllLines(Path.Combine(dir,"measurements.txt"),Log.ToArray(),Encoding.UTF8);
            return failures==0?0:1;
        }
        private sealed class Pixels
        {
            public int W,H;
            public int[] Data;
            public Pixels(string file)
            {
                using(var b=new Bitmap(file)){
                    W=b.Width; H=b.Height; Data=new int[W*H];
                    var d=b.LockBits(new Rectangle(0,0,W,H),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                    try{ Marshal.Copy(d.Scan0,Data,0,Data.Length); }
                    finally{ b.UnlockBits(d); }
                }
            }
            public int Count(int rgb,int tol=0,int left=0,int top=0,int right=int.MaxValue,int bottom=int.MaxValue)
            {
                int n=0;
                for(int y=top;y<Math.Min(bottom,H);y++)for(int x=left;x<Math.Min(right,W);x++){
                    int p=Data[y*W+x];
                    if(Math.Abs((p&255)-(rgb&255))<=tol&&Math.Abs(((p>>8)&255)-((rgb>>8)&255))<=tol&&Math.Abs(((p>>16)&255)-(rgb>>16))<=tol)n++;
                }
                return n;
            }
            public int Longest(int l,int r,int y0,int y1)
            {
                int longest=0;
                for(int y=y0;y<Math.Min(H,y1);y++){
                    int len=0;
                    for(int x=l;x<Math.Min(W,r);x++) {
                        int p=Data[y*W+x];
                        len=(p&255)<150&&((p>>8)&255)<150&&((p>>16)&255)<150?len+1:0;
                        longest=Math.Max(len,longest);
                    }
                }
                return longest;
            }
            public int Bands(int rgb,int tol)
            {
                int n=0;bool prev=false;
                for(int y=0;y<H;y++){
                    bool hit=Count(rgb,tol,0,y,W,y+1)>90;
                    if(hit&&!prev)n++;
                    prev=hit;
                }
                return n;
            }
            public Rectangle Bounds(int rgb)
            {
                int l=W,r=-1,t=H,b=-1;
                for(int y=0;y<H;y++)for(int x=0;x<W;x++)if((Data[y*W+x]&0xffffff)==rgb){
                    l=Math.Min(l,x);r=Math.Max(r,x);t=Math.Min(t,y);b=Math.Max(b,y);
                }
                return r<l ? Rectangle.Empty : Rectangle.FromLTRB(l,t,r+1,b+1);
            }
            public int TextLines(Rectangle zone)
            {
                int last=-100,lines=0;
                for(int y=zone.Top;y<zone.Bottom;y++){
                    if(Count(0,105,zone.Left,y,zone.Right,y+1)<3)continue;
                    if(y-last>4)lines++;
                    last=y;
                }
                return lines;
            }
            public string Dominant()
            {
                return string.Join(" ",Data.Where(p=>(p&0xffffff)!=0xffffff).GroupBy(p=>p&0xffffff).OrderByDescending(g=>g.Count()).Take(5).Select(g=>g.Key.ToString("x6")+"="+g.Count()));
            }
        }
        private static void Inspect(string engine)
        {
            Func<string,Pixels> img=k=>new Pixels(PathFor(engine,k));
            foreach(var k in Cases().Keys) {
                var p=img(k);
                Record(engine+" "+k+" "+p.W+"x"+p.H+" "+p.Dominant());
            }
            var layers=img("layers");var sparse=img("sparse");
            Record(engine+" fills orange="+layers.Count(0x51342f,2)+" white12="+layers.Count(0x394352,2)+" black4="+layers.Count(0xf5f5f5,1)+" foot="+layers.Count(0xffcf51,10));
            Record(engine+" RGB bands "+sparse.Bands(0x168042,3)+"/"+sparse.Bands(0x006ae6,3)+"/"+sparse.Bands(0xdc2626,3));
            Check(layers.Count(0x51342f,2)>9000 && layers.Count(0x394352,2)>9000 &&
                layers.Count(0xf5f5f5,1)>2200 && layers.Count(0xffcf51,10)>100,engine+" stacked fills and footer color");
            var stack=img("stack");
            // Implicit tbody must be present. A bare table > tr selector must not match.
            Check(stack.Count(0x654841,2)>1000 && stack.Count(0xa3918d,2)>1000 &&
                stack.Count(0xdd1177)==0 && stack.Count(0xffcf51,12)>80,engine+" four stacked backgrounds");
            var scope=img("scope");
            Check(scope.Count(0x218559)>1200 && scope.Count(0xf0bd14)>1200 && scope.Count(0xdd1177)==0,engine+" scoped rule");
            Check(sparse.Bands(0x168042,3)==1 && sparse.Bands(0x006ae6,3)==1 &&
                sparse.Bands(0xdc2626,3)==1,engine+" three rules");
            int top=sparse.Bounds(0x168042).Height,sub=sparse.Bounds(0x006ae6).Height,bottom=sparse.Bounds(0xdc2626).Height;
            Record(engine+" three-line thickness="+top+"/"+sub+"/"+bottom);
            Check(top==4 && sub==3 && bottom==4,engine+" distinct 3px / 2px / 3px rules");
            var last=img("last");
            Check(last.Bands(0xdc2626,3)==1 && last.Bounds(0xdc2626).Top>500,engine+" final rule after 48 cells");
            if(engine!="edge"){
                var plain=img("plain");
                Check(img("plain-borderless").Count(0xd4d8df,1)>150,engine+" explicit borderless grid");
                Check(plain.Count(0xf6f8fa)>3500 && plain.Count(0xd4d8df,1)>200,engine+" default grid and header");
                Check(sparse.Count(0xd4d8df,1)<40 && sparse.Count(0xd8dde4,1)<40 &&
                    last.Count(0xd4d8df,1)<40,engine+" no added grid on sparse tables");
            }
            var header=img("header");var alpha=img("alpha");var nested=img("nested");
            int headerWhite=header.Count(0xffffff,20,28,24,230,55),alphaWhite=alpha.Count(0xffffff,20,28,24,230,55);
            int inner=img("contrast").Count(0,65,28,24,175,55),direct=nested.Count(0,65,28,24,89,55);
            int backed=nested.Count(0xffffff,20,105,34,175,48);
            Record(engine+" ink headerWhite="+headerWhite+" alphaWhite="+alphaWhite+" whiteOnWhiteFixed="+inner+" nestedDark="+direct+" nestedLight="+backed);
            Check(header.Count(0x1e293b)>8000 && headerWhite>500,engine+" dark header");
            Check(alpha.Count(0x787e89,1)>8000 && alphaWhite>200 && alpha.Count(0x1f2329,3)<5,engine+" alpha contrast");
            Check(nested.Count(0x1e293b)>700 && backed>65,engine+" readable nested inherited white");
            Check(engine=="edge" ? inner==0 && direct==0 : inner>140 && direct>40,engine+" white-on-white readability exception");
            foreach(string k in new[]{"size","attrs"}){
                var p=img(k);
                var left=p.Bounds(0x2166cc);var right=p.Bounds(0xc55010);var merged=p.Bounds(0xf8eebb);
                int width=right.Right-left.Left,lines=p.TextLines(merged);
                Record(engine+" "+k+" geometry="+width+" left="+left.Width+" height="+left.Height+" merged="+merged.Width+"x"+merged.Height+" lines="+lines);
                Check(Math.Abs(width-(k=="size"?450:420))<=4 && Math.Abs(left.Height-105)<=4 &&
                    Math.Abs(left.Width-(k=="size"?165:132))<=4,engine+" "+k+" explicit dimensions");
                if(k=="size")Check(Math.Abs(merged.Width-width)<=2 && merged.Height>=88 && lines==3,engine+" wrapped merged text");
            }
            foreach(string k in new[]{"full","inline","inline-line","block","block-line","prices"}){
                var p=img(k);
                int whole=p.Longest(20,188,22,60),mid=p.Longest(81,123,22,60);
                int left=p.Longest(28,80,22,60),right=p.Longest(143,187,22,60),adj=p.Longest(226,375,22,60);
                Record(engine+" "+k+" longest="+whole+" middle="+mid+" left="+left+" right="+right+" adjacent="+adj);
                if(k=="prices")Check(left>=38 && mid<14 && right<14 && adj<14,engine+" local price only");
                else if(k.StartsWith("block",StringComparison.Ordinal))Check(left>=38 && right>=32 && mid<14 && whole<65,engine+" "+k+" atomic inline");
                else Check(whole>=140 && mid==42 && left>=38 && right>=32,engine+" "+k+" propagated line");
            }
            foreach(string k in new[]{"colored","colored-short"}){
                var p=img(k);
                int red=p.Count(0xdc2626,3,25,22,84,60),outside=p.Count(0xdc2626,3)-red;
                Record(engine+" "+k+" red="+red+" outside="+outside);
                Check(red>=38 && outside==0,engine+" "+k+" local red strike");
            }
        }
    }
}
