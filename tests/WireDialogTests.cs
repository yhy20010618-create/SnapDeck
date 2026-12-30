using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace TableClipImg
{
    // Run on a fresh STA thread in a separate executable. Never show a window
    // or send keystrokes. Real clipboard access is limited to disposable CI.
    public static class WireDialogTests
    {
        const BindingFlags Flags=BindingFlags.NonPublic|BindingFlags.Instance;
        static int passed;
        static void Check(bool result,string name)
        {
            if (!result) throw new InvalidDataException(name);
            Console.WriteLine("PASS dialog "+name);
            passed++;
        }

        static object Field(Form f,string name)
        {
            return typeof(WirePairForm).GetField(name,Flags).GetValue(f);
        }

        static object Call(Form f,string name,params object[] args)
        {
            return typeof(WirePairForm).GetMethod(name,Flags).Invoke(f,args);
        }

        static void Key(Form f,Keys key)
        {
            var t=(TextBox)Field(f,"code");
            var msg=Message.Create(t.Handle,0x100,(IntPtr)(key&Keys.KeyCode),IntPtr.Zero);
            if (!(bool)typeof(TextBox).GetMethod("ProcessCmdKey",Flags).Invoke(t,new object[]{msg,key}))
                throw new InvalidOperationException("shortcut");
        }

        static void NativeClipboardRoundTrip(string invite)
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted") return;
            using (var owner=new WirePairForm(true))
            using (var guest=new WirePairForm(false))
            {
                var source=(TextBox)Field(owner,"code");
                var dest=(TextBox)Field(guest,"code");
                source.Text=invite;
                source.Select(2,4);
                Key(owner,Keys.Control|Keys.A);
                Key(owner,Keys.Control|Keys.C);
                Check(Clipboard.GetText()==invite,"native invitation copy");
                dest.Text="old";
                Key(guest,Keys.Control|Keys.V);
                Check(dest.Text==invite && ((Control)Field(guest,"primary")).Enabled,"native invitation paste");
            }
        }

        static void Wait(Func<bool> ready,string name)
        {
            var clock=Stopwatch.StartNew();
            while (!ready())
            {
                if (clock.ElapsedMilliseconds>8000) throw new TimeoutException(name);
                Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        static void CheckReason(Exception error,string expected)
        {
            var method=typeof(WirePairForm).GetMethod("Explain",BindingFlags.Static|BindingFlags.NonPublic);
            var text=(string)method.Invoke(null,new object[]{error,false});
            Check(text.Contains(expected),"diagnostic for "+expected);
        }

        public static void Run()
        {
            string root=Environment.GetEnvironmentVariable("WIRE_TEST_ROOT");
            if (!Directory.Exists(root) || Path.GetFullPath(root)!=Path.GetDirectoryName(typeof(WireDialogTests).Assembly.Location)
                || File.Exists(Path.Combine(root,WireIdentity.PairName))) throw new InvalidOperationException("test directory");
            typeof(AppSettings).GetField("_cachedDataDir",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,root);
            var invite=WireIdentity.Invite();
            if (!invite.Endpoint.IsLoopback || invite.Endpoint.Scheme!="ws") throw new InvalidOperationException("loopback required");
            NativeClipboardRoundTrip(invite.Code);
            CheckReason(new TimeoutException(),"超时");
            CheckReason(new InvalidDataException(),"无效");
            CheckReason(new IOException("test",new WebException("test",WebExceptionStatus.SecureChannelFailure)),"安全连接");
            CheckReason(new WebException("test",WebExceptionStatus.NameResolutionFailure),"解析");
            CheckReason(new WebException("test",WebExceptionStatus.TrustFailure),"证书");
            CheckReason(new WireCertificateException("RemoteCertificateNameMismatch",null),"域名");
            CheckReason(new WireCertificateException("NotTimeValid",null),"有效期");
            CheckReason(new WireCertificateException("PartialChain",null),"证书链");
            CheckReason(new WireCertificateException("ExplicitDistrust",null),"禁用");
            CheckReason(new WireCertificateException("Revoked",null),"吊销");
            string clip="",copy="";
            bool busy=false;
            Func<string> read=()=>{if (busy) throw new InvalidOperationException(); return clip;};
            Action<string> write=s=>{if (busy) throw new InvalidOperationException(); copy=s;};
            using (var guest=new WirePairForm(false,read,write))
            using (var host=new WirePairForm(true,read,write))
            {
                var h=host.Handle;
                var g=guest.Handle;
                var code=(TextBox)Field(guest,"code");
                var owner=(TextBox)Field(host,"code");
                var connect=(Control)Field(guest,"primary");
                var create=(Control)Field(host,"primary");
                var status=(Label)Field(guest,"status");
                Check(!connect.Enabled && !code.ReadOnly && owner.ReadOnly,"initial roles");
                clip=" SD1|bad "; Key(guest,Keys.Control|Keys.V);
                Check(!connect.Enabled && !code.ReadOnly,"invalid paste");
                clip=invite.Code; Key(guest,Keys.Control|Keys.V);
                Check(connect.Enabled && code.Text==clip,"valid paste");
                busy=true; Key(guest,Keys.Control|Keys.V);
                Check(status.Text.Contains("剪贴板") && code.Text==clip,"busy clipboard preserves input");
                busy=false;
                clip=new string('a',601); Key(guest,Keys.Control|Keys.V);
                Check(!connect.Enabled && code.Text=="","oversize paste cannot resubmit previous code");
                clip=invite.Code;
                Key(guest,Keys.Shift|Keys.Insert);
                Call(guest,"Submit");
                Wait(()=>Field(guest,"active")==null,"rejected invitation");
                Check((ServicePointManager.SecurityProtocol&SecurityProtocolType.Tls12)!=0,"TLS enabled without updater");
                Check(!code.ReadOnly && connect.Enabled && code.SelectedText==clip && connect.Text=="重试连接","retry unlocked after denial");
                Check(status.Text.Contains("失效"),"denied invitation explanation");
                Call(guest,"Submit");
                Wait(()=>Field(guest,"active")==null,"same invitation");
                Key(guest,Keys.Control|Keys.V);
                Check(connect.Enabled && code.Text==clip && connect.Text=="连接","paste same invitation again");
                code.Select(1,3); Key(guest,Keys.Control|Keys.A); Key(guest,Keys.Control|Keys.C);
                Check(copy==clip && code.SelectionLength==clip.Length,"guest select all and copy");
                ((IThemedWindow)guest).ApplyTheme(true);
                Check(guest.BackColor==ApplePalette.Create(true).WindowBg && code.BackColor==ApplePalette.Create(true).CardBg &&
                    code.Text==clip && ((AppleButton)connect).Palette.IsDark,"live dark theme preserves invitation");
                ((IThemedWindow)guest).ApplyTheme(false);
                Check(guest.BackColor==ApplePalette.Create(false).WindowBg && code.Text==clip && !((AppleButton)connect).Palette.IsDark,
                    "live light theme preserves invitation");
                Call(guest,"Submit");
                clip=WireIdentity.Invite().Code;
                Key(guest,Keys.Control|Keys.V);
                Check(Field(guest,"active")==null && !code.ReadOnly && code.Text==clip,"replace in-flight attempt");
                Call(host,"StartPair");
                Wait(()=>owner.TextLength>0 && create.Enabled,"first invitation");
                Check(code.Text==clip && connect.Enabled && status.Text.Contains("中继"),"late callbacks ignored");
                owner.Select(1,2); Key(host,Keys.Control|Keys.A); Key(host,Keys.Control|Keys.C);
                Check(copy==owner.Text && owner.SelectionLength==owner.TextLength,"owner select all and copy");
                var original=copy;
                Call(host,"StartPair");
                Call(host,"StartPair");
                Wait(()=>owner.TextLength>0 && create.Enabled,"rotated invitation");
                Check(owner.Text!=original,"rapid refresh releases old slot");
                Call(host,"Fail","expired");
                Check(owner.Text=="" && create.Enabled && Field(host,"active")==null,"expiry allows regeneration");
                Call(host,"StartPair");
                Wait(()=>owner.TextLength>0 && create.Enabled,"new invitation after expiry");
                busy=true;Call(host,"Submit");
                Check(((Label)Field(host,"status")).Text.Contains("剪贴板"),"copy contention recoverable");
                busy=false;Call(host,"Submit");clip=copy;
                Key(guest,Keys.Control|Keys.V);
                Check(code.Text==owner.Text && !code.ReadOnly,"new invitation replaces failed code");
                Call(guest,"Submit");
                Wait(()=>create.Text=="确认配对" && connect.Text=="等待确认","verification code");
                Check(code.Text==owner.Text && code.Text.Replace(" ","").Length==6 && code.ReadOnly && !connect.Enabled,
                    "match both screens before consent");
                Check(!File.Exists(Path.Combine(root,WireIdentity.PairName)),"no implicit pairing");
                // Both windows share one test directory. Cancel before saving.
                // The two independent role-specific saves are covered by WireTransferTests.
                Key(guest,Keys.Escape);
                Key(host,Keys.Escape);
                Application.DoEvents();
                Check(Field(host,"active")==null && Field(guest,"active")==null,"close during confirmation");
            }
            using (var host=new WirePairForm(true,read,write))
            using (var client=new WireChannel())
            using (var deadline=new CancellationTokenSource(8000))
            {
                var h=host.Handle;
                var code=(TextBox)Field(host,"code");
                Call(host,"StartPair");
                Wait(()=>code.TextLength>0,"second owner invitation");
                string pin=null;
                var accept=client.Connect(WireIdentity.Join(code.Text),digits=>{
                    pin=digits;
                    return System.Threading.Tasks.Task.FromResult(true);
                },deadline.Token);
                Wait(()=>((Control)Field(host,"primary")).Text=="确认配对" && pin!=null,"awaiting manual approval");
                Check(pin==code.Text.Replace(" ",""),"new confirmation after cancellation");
                Call(host,"Submit");
                Wait(()=>accept.IsCompleted && host.IsDisposed,"approval closes dialog");
                Check(accept.GetAwaiter().GetResult().IsOwner==false && WireIdentity.Restore().IsOwner,
                    "save and close after approval");
                File.Delete(Path.Combine(root,WireIdentity.PairName));
            }
            AppLogger.Flush();
            Console.WriteLine("DIALOG PASS "+passed);
        }
    }
}
