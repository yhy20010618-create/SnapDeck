using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TableClipImg
{
    internal sealed class WirePairForm : Form, IThemedWindow
    {
        sealed class Attempt
        {
            internal readonly CancellationTokenSource Stop=new CancellationTokenSource();
            internal readonly TaskCompletionSource<bool> Approved=
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal volatile WireChannel LiveChannel;
            internal bool Listening, Confirming;
        }

        readonly bool owner;
        ApplePalette colors=AppleTheme.CurrentPalette();
        readonly Label heading, instructions, status;
        readonly TextBox code;
        readonly AppleButton primary, secondary;
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer { Interval=500 };
        readonly Stopwatch clock=new Stopwatch();
        readonly Func<string> readText;
        readonly Action<string> writeText;
        Icon ownedIcon;
        Attempt active;
        bool closed;

        internal WirePairForm(bool provisioned):this(provisioned,()=>Clipboard.GetText(),CopyPrivate) {}

        internal WirePairForm(bool provisioned,Func<string> read,Action<string> write)
        {
            owner=provisioned;
            readText=read;
            writeText=write;
            Text="SnapDeck  ·  独立文件传输";
            FormBorderStyle=FormBorderStyle.FixedDialog;
            MaximizeBox=MinimizeBox=ShowIcon=false;
            try
            {
                ownedIcon = AppleTheme.CreateSnapDeckIcon(32, true);
                if (ownedIcon != null) { Icon = ownedIcon; ShowIcon = true; }
            }
            catch { }
            StartPosition=FormStartPosition.CenterScreen;
            AutoScaleDimensions=new SizeF(96,96);
            AutoScaleMode=AutoScaleMode.Dpi;
            ClientSize=new Size(504,352);
            BackColor=colors.WindowBg;
            heading=Caption(20,40,16,colors.TextPrimary,FontStyle.Bold);
            instructions=Caption(64,52,10,colors.TextSecondary);
            code=new TextBox {Bounds=new Rectangle(26,124,452,32),Font=AppleTheme.CreateFont(11),TabIndex=0,
                MaxLength=600,ReadOnly=owner,ForeColor=colors.TextPrimary,BackColor=colors.CardBg,
                BorderStyle=BorderStyle.FixedSingle,ShortcutsEnabled=true};
            Controls.Add(code);
            status=Caption(163,44,9.5f,colors.Accent);
            Caption(211,48,9.5f,colors.TextSecondary).Text=
                "配对后，复制的普通文件会自动加密发给另一台电脑。每批最多 100 MiB，随时可在托盘或工作台解除配对。";
            primary=MakeButton("",342,136,AppleButtonVariant.Primary);
            secondary=MakeButton(owner?"换新邀请":"粘贴邀请",207,124,AppleButtonVariant.Secondary);
            var help=MakeButton("如何自建中继",16,138,AppleButtonVariant.Ghost);
            help.Click+=delegate {
                try { Process.Start("https://github.com/yhy20010618-create/SnapDeck/blob/main/relay/README.md"); }
                catch { status.Text="请在 SnapDeck 源码仓库中查看 relay 目录的自建说明。"; }
            };
            primary.Click+=delegate { Submit(); };
            secondary.Click+=delegate { if (owner) StartPair(); else PasteInvite(); };
            code.TextChanged+=delegate { if (!owner && active==null) ValidateCode(); };
            timer.Tick+=delegate {
                if (clock.Elapsed.TotalSeconds>=120) Fail("邀请已过期，请使用新邀请。");
                else if (owner && active!=null && active.Listening && !active.Confirming)
                    status.Text="邀请剩余 "+(120-(int)clock.Elapsed.TotalSeconds)+" 秒，请勿转发";
            };
            ResetView();
            Shown+=delegate {
                AppleTheme.ApplyWindowChrome(this,colors.IsDark);
                if (owner) StartPair(); else code.Focus();
            };
            FormClosed+=delegate {
                closed=true;
                CancelAttempt();
                timer.Dispose();
                if (ownedIcon != null) { try { ownedIcon.Dispose(); } catch { } ownedIcon = null; }
            };
        }

        void IThemedWindow.ApplyTheme(bool dark)
        {
            if (colors.IsDark == dark) return;
            var previous = colors;
            colors = ApplePalette.Create(dark);
            AppleTheme.RecolorDialog(this, previous, colors);
        }

        Label Caption(int y,int height,float size,Color color,FontStyle style=FontStyle.Regular)
        {
            var label=new Label {Bounds=new Rectangle(24,y,456,height),Font=AppleTheme.CreateFont(size,style),
                ForeColor=color,AutoEllipsis=true,UseMnemonic=false};
            Controls.Add(label);
            return label;
        }

        AppleButton MakeButton(string text,int x,int width,AppleButtonVariant kind)
        {
            var button=new AppleButton {Bounds=new Rectangle(x,284,width,42),Font=AppleTheme.CreateFont(10),
                Variant=kind,Palette=colors,Text=text,TabStop=true};
            Controls.Add(button);
            return button;
        }

        void ResetView()
        {
            heading.Text=owner?"配对本地电脑":"连接云电脑";
            instructions.Text=owner?"将一次性邀请复制到本地电脑。右键本地 SnapDeck 托盘图标或打开工作台，进入「独立文件传输」并粘贴邀请。请保持本窗口打开。":
                "在云电脑的「独立文件传输」中复制邀请，再粘贴到这里。只使用自己的邀请。没有私有中继时，请先查看自建说明。";
            code.TextAlign=HorizontalAlignment.Left;
            code.ReadOnly=owner;
            primary.Text=owner?"生成邀请":"连接";
            secondary.Enabled=true;
            status.ForeColor=colors.Accent;
            if (owner) { code.Clear(); primary.Enabled=true; }
            else ValidateCode();
        }

        void ValidateCode()
        {
            primary.Text="连接";
            status.ForeColor=colors.Accent;
            try
            {
                var join=WireIdentity.Join(code.Text);
                status.Text="中继  "+join.Endpoint.Host;
                primary.Enabled=true;
            }
            catch { primary.Enabled=false; status.Text=code.TextLength==0?"等待粘贴邀请":"请粘贴完整的一次性邀请"; }
        }

        protected override bool ProcessCmdKey(ref Message msg,Keys key)
        {
            if (key==Keys.Escape) {Close();return true;}
            if (key==(Keys.Control|Keys.A)) {SelectCode();return true;}
            if (key==(Keys.Control|Keys.C) || key==(Keys.Control|Keys.Insert))
            { CopyCode(); return true; }
            if (!owner && (key==(Keys.Control|Keys.V) || key==(Keys.Shift|Keys.Insert)))
            { PasteInvite();return true; }
            if (key==Keys.Enter && code.Focused && !owner && active==null && primary.Enabled)
            { Submit();return true; }
            return base.ProcessCmdKey(ref msg,key);
        }

        void SelectCode() { code.Focus();code.SelectAll(); }

        static void CopyPrivate(string value)
        {
            var data=new DataObject();
            data.SetText(value,TextDataFormat.UnicodeText);
            data.SetData("CanIncludeInClipboardHistory",false,new MemoryStream(new byte[4]));
            data.SetData("CanUploadToCloudClipboard",false,new MemoryStream(new byte[4]));
            Clipboard.SetDataObject(data,true,3,20);
        }

        void CopyCode()
        {
            if (code.TextLength==0 || (active!=null && active.Confirming)) return;
            try
            {
                writeText(code.SelectionLength>0?code.SelectedText:code.Text);
                if (owner) primary.Text="再次复制";
                status.Text="已复制邀请";
            }
            catch {SelectCode();status.Text="剪贴板正忙，请重新复制。";}
        }

        void PasteInvite()
        {
            string value;
            try { value=readText().Trim(); }
            catch { status.Text="剪贴板正忙，请重新粘贴。";return; }
            if (string.IsNullOrEmpty(value) || value.Length>600)
            {
                if (active==null) code.Clear();
                status.Text="未读到有效邀请，请从云电脑重新复制。";
                return;
            }
            // Pasting a new invitation replaces the whole field, including after
            // a failed connection. It never transmits or approves it automatically.
            CancelAttempt();
            ResetView();
            code.Text=value;
            ValidateCode();
            SelectCode();
        }

        void Submit()
        {
            if (active==null) { if (primary.Enabled) StartPair(); return; }
            if (!owner) return;
            if (active.Confirming) { primary.Enabled=false;active.Approved.TrySetResult(true); }
            else if (active.Listening) { SelectCode(); CopyCode(); }
        }

        void CancelAttempt()
        {
            timer.Stop();
            var old=active;
            active=null;
            if (old!=null)
            {
                old.Approved.TrySetResult(false);
                var ch = old.LiveChannel;
                if (ch != null) { Task.Run(new Func<Task>(ch.TryCloseGracefullyAsync)); }
                old.Stop.Cancel();
            }
        }

        void Fail(string reason)
        {
            var failed=active;
            if (failed==null) return;
            CancelAttempt();
            if (failed.Confirming) code.Clear();
            ResetView();
            if (!owner) SelectCode();
            primary.Text=owner?"重新生成":primary.Enabled?"重试连接":"连接";
            status.ForeColor=colors.Warning;
            status.Text=reason;
        }

        void Post(Attempt attempt,Action action)
        {
            try { BeginInvoke((MethodInvoker)delegate { if (!closed && active==attempt) action(); }); }
            catch (InvalidOperationException) { attempt.Approved.TrySetResult(false); }
        }

        Task<bool> Confirm(Attempt attempt,string pin)
        {
            Post(attempt,delegate {
                attempt.Confirming=true;
                heading.Text="核对两台电脑的数字";
                instructions.Text=owner?"只在本地电脑显示相同数字时确认。数字不同请关闭窗口或换新邀请。":
                    "在云电脑上核对这组数字并点击「确认配对」。如果数字不同，请关闭窗口。";
                code.TextAlign=HorizontalAlignment.Center;
                code.Text=pin.Substring(0,3)+"   "+pin.Substring(3);
                primary.Text=owner?"确认配对":"等待确认";
                primary.Enabled=owner;
                status.Text=owner?"确认后，仅这台设备可以连接":"等待云电脑确认";
            });
            return owner?attempt.Approved.Task:Task.FromResult(true);
        }

        static bool IsHttpForbidden(Exception error)
        {
            for (var ex=error;ex!=null;ex=ex.InnerException)
            {
                var web=ex as WebException;
                if (web==null) continue;
                var response=web.Response as HttpWebResponse;
                if (response!=null && response.StatusCode==HttpStatusCode.Forbidden) return true;
            }
            return false;
        }

        static string Explain(Exception error,bool host)
        {
            if (error is WireCertificateException) return WireTrust.Explain(error.Message);
            for (var ex=error;ex!=null;ex=ex.InnerException)
            {
                var web=ex as WebException;
                if (web==null) continue;
                var response=web.Response as HttpWebResponse;
                if (response!=null && response.StatusCode==HttpStatusCode.Forbidden)
                    return host?"中继拒绝授权或另一窗口仍在线。请稍后重新生成。":"邀请已失效或云电脑不在线。请保持云端窗口打开并粘贴新邀请。";
                if (web.Status==WebExceptionStatus.TrustFailure || web.Status==WebExceptionStatus.SecureChannelFailure)
                    return "安全连接失败，请检查系统时间和中继证书。";
                if (web.Status==WebExceptionStatus.NameResolutionFailure) return "无法解析中继地址，请检查网络后重试。";
            }
            if (error is OperationCanceledException || error is TimeoutException) return "连接超时，请检查网络后重试。";
            if (error is InvalidDataException || error is FormatException || error is UriFormatException)
                return "邀请或连接数据无效，请使用新邀请。";
            if (error is UnauthorizedAccessException || error is FileNotFoundException)
                return "无法读取配对配置，请检查当前用户的访问权限。";
            return "连接已中断。请保持两端窗口打开，再重试连接。";
        }

        async void StartPair()
        {
            bool refreshing=owner && active!=null;
            CancelAttempt();
            ResetView();
            var attempt=active=new Attempt();
            code.ReadOnly=true;
            primary.Enabled=false;
            status.Text=owner?"正在连接私有中继…":"正在建立加密连接…";
            clock.Restart();
            timer.Start();
            try
            {
                var initial=owner?WireIdentity.Invite():WireIdentity.Join(code.Text);
                // Let the server release the previous owner's live slot.
                if (refreshing) await Task.Delay(250,attempt.Stop.Token);
                attempt.Stop.Token.ThrowIfCancellationRequested();
                WireIdentity paired = null;
                for (int slotTry = 0; ; slotTry++)
                {
                    bool retrySlot = false;
                    using (var channel=new WireChannel())
                    {
                        attempt.LiveChannel = channel;
                        try
                        {
                            paired=await channel.Connect(initial,pin=>Confirm(attempt,pin),attempt.Stop.Token,delegate {
                                if (owner) Post(attempt,delegate {
                                    attempt.Listening=true;
                                    code.Text=initial.Code;
                                    primary.Text="复制邀请";
                                    primary.Enabled=true;
                                    status.Text="中继已就绪，邀请有效期两分钟。";
                                    SelectCode();
                                });
                            });
                            break;
                        }
                        catch (Exception retryEx)
                        {
                            attempt.LiveChannel = null;
                            if (owner && slotTry == 0 && !attempt.Listening && IsHttpForbidden(retryEx))
                                retrySlot = true;
                            else
                                throw;
                        }
                        finally { attempt.LiveChannel = null; }
                    }
                    if (retrySlot) await Task.Delay(400, attempt.Stop.Token);
                }
                if (closed || active!=attempt) return;
                try { paired.Save(); }
                catch (Exception ex)
                {
                    AppLogger.Log("WIRE pairing save failed "+ex.GetType().Name);
                    Fail("无法保存配对。请检查磁盘和目录权限，解除另一端的配对后重试。");
                    return;
                }
                timer.Stop();
                active=null;
                DialogResult=DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                if (closed || active!=attempt) return;
                var web=ex.GetBaseException() as WebException ?? ex.InnerException as WebException;
                AppLogger.Log("WIRE pairing failed "+(owner?"owner ":"companion ")+ex.GetType().Name+
                    (web==null?"":" "+web.Status.ToString())+(ex is WireCertificateException?" "+ex.Message:""));
                Fail(Explain(ex,owner));
            }
            finally { attempt.Stop.Dispose(); }
        }
    }
}
