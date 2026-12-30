using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TableClipImg
{
    // Only an explicit tray action enters pairing. Clipboard text never initiates
    // a connection. A single invitation expires after two minutes.
    internal sealed class WirePairForm : Form
    {
        readonly bool owner;
        readonly ApplePalette palette=AppleTheme.CurrentPalette();
        readonly Label heading, instructions, status;
        readonly TextBox code;
        readonly AppleButton primary;
        readonly CancellationTokenSource closing=new CancellationTokenSource();
        readonly TaskCompletionSource<bool> approval=
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer {Interval=500};
        readonly Stopwatch clock=new Stopwatch();
        bool started, verifying, ended;

        internal WirePairForm(bool provisioned)
        {
            owner=provisioned;
            Text="SnapDeck  ·  独立文件传输";
            FormBorderStyle=FormBorderStyle.FixedDialog;
            MaximizeBox=MinimizeBox=false;
            ShowIcon=false;
            StartPosition=FormStartPosition.CenterScreen;
            AutoScaleDimensions=new SizeF(96,96);
            AutoScaleMode=AutoScaleMode.Dpi;
            ClientSize=new Size(488,336);
            BackColor=palette.WindowBg;
            heading=Caption(owner?"配对本地电脑":"连接云电脑",20,40,16,FontStyle.Bold,palette.TextPrimary);
            instructions=Caption(owner?"把一次性邀请复制到本地电脑。右键本地 SnapDeck 托盘图标，选择「独立文件传输」，粘贴邀请后连接。":
                "在云电脑右键 SnapDeck 托盘图标，选择「独立文件传输」。只粘贴自己在云电脑上生成的一次性邀请。",66,52,10,FontStyle.Regular,palette.TextSecondary);
            code=new TextBox {Bounds=new Rectangle(26,128,436,32),Font=AppleTheme.CreateFont(11),
                MaxLength=600,ReadOnly=owner,ForeColor=palette.TextPrimary,BackColor=palette.CardBg,
                BorderStyle=BorderStyle.FixedSingle,ShortcutsEnabled=true};
            Controls.Add(code);
            status=Caption(owner?"正在生成一次性邀请…":"等待粘贴邀请",166,32,9.5f,FontStyle.Regular,palette.Accent);
            Caption("配对成功后，复制的普通文件会自动发给另一台电脑。每批最多 100 MiB，可在托盘随时解除配对。",206,49,9.5f,FontStyle.Regular,palette.TextSecondary);
            primary=MakeButton(owner?"复制邀请":"连接",316,146,AppleButtonVariant.Primary);
            var cancel=MakeButton("取消",204,100,AppleButtonVariant.Secondary);
            cancel.Click+=delegate { Close(); };
            primary.Click+=delegate { Submit(); };
            primary.Enabled=false;
            code.TextChanged+=delegate {
                if (owner || started) return;
                try
                {
                    var join=WireIdentity.Join(code.Text);
                    status.Text="中继  "+join.Endpoint.Host;
                    primary.Enabled=true;
                }
                catch { status.Text="请粘贴完整的一次性邀请"; primary.Enabled=false; }
            };
            timer.Tick+=delegate {
                if (clock.Elapsed.TotalSeconds>=120) {timer.Stop();closing.Cancel();approval.TrySetResult(false);}
                else if (!verifying && owner && !ended) status.Text="邀请剩余 "+(120-(int)clock.Elapsed.TotalSeconds)+" 秒，请勿转发";
            };
            Shown+=delegate {
                AppleTheme.ApplyWindowChrome(this,palette.IsDark);
                if (owner) StartPair(); else code.Focus();
            };
            FormClosed+=delegate { timer.Dispose();closing.Cancel();approval.TrySetResult(false); };
        }

        Label Caption(string text,int y,int height,float size,FontStyle style,Color color)
        {
            var label=new Label {Bounds=new Rectangle(24,y,440,height),Font=AppleTheme.CreateFont(size,style),
                Text=text,ForeColor=color,AutoEllipsis=true,UseMnemonic=false};
            Controls.Add(label);
            return label;
        }

        AppleButton MakeButton(string text,int x,int width,AppleButtonVariant kind)
        {
            var button=new AppleButton {Bounds=new Rectangle(x,272,width,40),Font=AppleTheme.CreateFont(10),
                Variant=kind,Palette=palette,Text=text,TabStop=true};
            Controls.Add(button);
            return button;
        }

        void Submit()
        {
            if (ended) {Close();return;}
            if (verifying)
            {
                if (owner) {primary.Enabled=false;approval.TrySetResult(true);}
                return;
            }
            if (!owner) {if (!started) StartPair();return;}
            try
            {
                var data=new DataObject();
                data.SetText(code.Text,TextDataFormat.UnicodeText);
                data.SetData("CanIncludeInClipboardHistory",false,new System.IO.MemoryStream(new byte[4]));
                data.SetData("CanUploadToCloudClipboard",false,new System.IO.MemoryStream(new byte[4]));
                Clipboard.SetDataObject(data,true,3,20);
                primary.Text="已复制";
            }
            catch {code.Focus();code.SelectAll();primary.Text="请按 Ctrl+C";}
        }

        Task<bool> Confirm(string pin)
        {
            if (closing.IsCancellationRequested) return Task.FromResult(false);
            BeginInvoke((MethodInvoker)delegate {
                if (closing.IsCancellationRequested) return;
                verifying=true;
                heading.Text="核对两台电脑的数字";
                instructions.Text=owner?"只在本地电脑显示相同数字时确认。看不到对方屏幕或数字不同，请取消。":
                    "在云电脑上核对这组数字并点击「确认配对」。如果数字不同，请取消。";
                code.ReadOnly=true;
                code.TextAlign=HorizontalAlignment.Center;
                code.Text=pin.Substring(0,3)+"   "+pin.Substring(3);
                primary.Text=owner?"确认配对":"等待确认";
                primary.Enabled=owner;
                status.Text=owner?"确认后，仅这台设备可以连接":"等待云电脑确认";
            });
            return owner?approval.Task:Task.FromResult(true);
        }

        async void StartPair()
        {
            started=true;
            timer.Start();
            clock.Start();
            code.ReadOnly=true;
            try
            {
                var initial=owner?WireIdentity.Invite():WireIdentity.Join(code.Text);
                if (owner) { code.Text=initial.Code; primary.Enabled=true; }
                else { primary.Enabled=false; status.Text="正在建立加密连接…"; }
                WireIdentity paired;
                using (var channel=new WireChannel())
                    paired=await channel.Connect(initial,Confirm,closing.Token);
                if (IsDisposed || closing.IsCancellationRequested) return;
                paired.Save();
                DialogResult=DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                timer.Stop();
                ended=true;
                code.Text="";
                status.Text=closing.IsCancellationRequested?"邀请已过期，请重新配对":"未能配对，请检查网络后使用新邀请";
                primary.Text="关闭";
                primary.Enabled=true;
                AppLogger.Log("WIRE pairing failed "+ex.GetType().Name);
            }
        }
    }
}
