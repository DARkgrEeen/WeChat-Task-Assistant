using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        void AddMailSettings(Panel parent)
        {
            var row=Add(parent,new DockPanel(),10);
            var status=Txt("",13,Muted);
            void Update()
            {
                status.Text=mail.Failed?"邮件提醒需要检查":mail.Profile.Enabled?"已开启  ·  同时保留桌面弹窗":"未开启  ·  仅桌面弹窗";
                status.Foreground=Color(mail.Failed?Red:Muted);
                status.ToolTip=mail.Status;
            }
            var open=Btn("邮件提醒",()=>{
                editingMail=true;
                try{Show(MailDialog());}
                finally{editingMail=false;Update();}
            });
            open.FontSize=13;open.Padding=new Thickness(12,6,12,6);
            open.Margin=new Thickness(0,0,12,0);
            Docked(row,open,Dock.Left);
            row.Children.Add(status);Update();
        }

        static string ServerFor(string address)
        {
            int at=address.LastIndexOf('@');
            switch(at<1?"":address.Substring(at+1).ToLowerInvariant()) {
                case "qq.com":return "smtp.qq.com";
                case "163.com":return "smtp.163.com";
                case "126.com":return "smtp.126.com";
                case "gmail.com":return "smtp.gmail.com";
                default:return "";
            }
        }

        Dialog MailDialog()
        {
            var current=mail.Profile;
            var u=Make("邮件提醒","两种模式都可使用。开启后，到时会弹窗并发邮件，含已到提醒时间的未处理任务。清空收件邮箱并保存即可关闭。",554,738);
            var p=u.Content;
            var head=Add(p,new DockPanel());
            var clear=Btn("清空地址",null,"Plain");
            clear.Padding=new Thickness(4,0,4,0);clear.FontSize=12;
            Docked(head,clear,Dock.Right);
            head.Children.Add(Txt("收件邮箱",14,Ink,true));
            var recipient=Input(p,"",current.Recipient,254);
            recipient.Name="Recipient";
            var same=Add(p,new CheckBox{Content=" 使用同一个邮箱发给自己",IsChecked=current.Sender==current.Recipient},10);
            var fields=Box(p,12);
            var senderLabel=Add(fields,Txt("发件邮箱",13,Muted));
            var sender=Input(fields,"",current.Sender,254);
            sender.Name="Sender";
            var line=Add(fields,new DockPanel(),4);
            var ports=Docked(line,new StackPanel{Width=152,Margin=new Thickness(10,0,0,0)},Dock.Right);
            Add(ports,Txt("加密端口",13,Muted));
            var port=Add(ports,new ComboBox{ItemsSource=new[]{"465  ·  TLS","587  ·  STARTTLS"},
                SelectedIndex=current.Port==587?1:0,MinHeight=36},5);
            var left=new StackPanel();line.Children.Add(left);
            Add(left,Txt("SMTP 发件服务器",13,Muted));
            var host=Input(left,"",current.Host,253);
            host.Name="Server";
            var keyLabel=Add(fields,Txt("",13,Muted),10);
            var key=Add(fields,new PasswordBox{MaxLength=1024,MinHeight=36,Padding=new Thickness(9,6,9,6),
                VerticalContentAlignment=VerticalAlignment.Center,BorderBrush=Color("#DDE3EB")},5);
            Add(fields,Txt("请在发件邮箱的设置中开启 SMTP，生成授权码或应用专用密码。授权码由本机 Windows 用户加密保存，不随任务导出。",12,Muted),7).LineHeight=19;
            var titles=Add(p,new CheckBox{Content=" 邮件正文附带任务标题",IsChecked=current.IncludeTitles},14);
            Add(p,Txt("默认只发数量、类型和时间。标题可能含姓名或聊天原句。仅向信任的邮箱发送，测试邮件不含任务。",12,Muted),6).LineHeight=19;
            // Keep validation and delivery feedback visible on shorter screens.
            var root=(DockPanel)u.Win.Content;
            var feedback=Txt("",13,Muted);
            feedback.Margin=new Thickness(0,9,0,0);
            DockPanel.SetDock(feedback,Dock.Bottom);
            root.Children.Insert(root.Children.Count-1,feedback);
            feedback.LineHeight=20;
            void Tell(string message,bool error) {
                feedback.Text=message;feedback.Foreground=Color(error?Red:Accent);
            }
            string Sender()=>same.IsChecked==true?recipient.Text.Trim():sender.Text.Trim();
            int Port()=>port.SelectedIndex==1?587:465;
            bool SameAccount()=>current.Enabled && current.Sender==Sender() && current.Port==Port() &&
                string.Equals(current.Host,host.Text.Trim(),StringComparison.OrdinalIgnoreCase);
            MailProfile Read()
            {
                var address=recipient.Text.Trim();
                if(address=="")return new MailProfile();
                var profile=new MailProfile{Recipient=address,Sender=Sender(),Host=host.Text.Trim(),
                    Port=Port(),IncludeTitles=titles.IsChecked==true,Secret=key.Password};
                if(profile.Secret=="" && SameAccount())profile.Secret=current.Secret;
                profile.Validate();
                return profile;
            }

            CancellationTokenSource test=null;
            var save=u.Action("保存邮件设置",()=>{
                if(test!=null)return;
                try{
                    mail.Configure(Read());
                    u.Win.Close();
                }catch(FormatException e){Tell(e.Message,true);}
                catch(Exception){Tell("未能更新邮件设置，请检查本机存储权限和可用空间。",true);}
            },true);
            u.Action("取消",()=>u.Win.Close());
            var check=u.Action("发送测试邮件",async ()=>{
                if(test!=null)return;
                MailProfile profile;
                try{
                    profile=Read();
                    if(!profile.Enabled){Tell("请先填写收件邮箱。",true);return;}
                }catch(FormatException e){Tell(e.Message,true);return;}
                var request=test=new CancellationTokenSource();
                p.IsEnabled=false;save.IsEnabled=false;
                Tell("正在发送测试邮件，关闭窗口可取消等待…",false);
                try {
                    await mail.TestAsync(profile,request.Token);
                    if(!request.IsCancellationRequested)Tell("发件服务器已接收测试邮件。请检查收件箱，确认后保存设置。",false);
                }catch(InvalidOperationException e){if(!request.IsCancellationRequested)Tell(e.Message,true);}
                catch(Exception){if(!request.IsCancellationRequested)Tell("测试未完成，请检查网络和邮箱设置。",true);}
                finally {
                    p.IsEnabled=true;save.IsEnabled=true;
                    test=null;request.Dispose();
                }
            },false,true);
            void Update(bool suggest)
            {
                if(test!=null)return;
                bool one=same.IsChecked==true, on=recipient.Text.Trim()!="";
                sender.Visibility=senderLabel.Visibility=one?Visibility.Collapsed:Visibility.Visible;
                if(suggest) {
                    var preset=ServerFor(Sender());
                    if(host.Text!=preset)host.Text=preset;
                    key.Clear();
                }
                keyLabel.Text=SameAccount()?"邮箱授权码   ·   留空沿用已保存的授权码":"邮箱授权码或应用专用密码";
                fields.IsEnabled=on;titles.IsEnabled=on;
                clear.IsEnabled=check.IsEnabled=on;
                save.Content=on?(current.Enabled?"保存邮件设置":"开启邮件提醒"):(current.Enabled || mail.Failed?"关闭并清除配置":"保存邮件设置");
                Tell(on?(host.Text==""?"请按发件服务商的说明填写 SMTP 服务器。":"可先发送测试邮件。邮件设置在此页保存后立即生效。"):
                    current.Enabled?"保存后会停止发信，并清除本机邮箱及授权码。":"收件邮箱留空时，仅在桌面弹窗提醒。",false);
            }
            clear.Click+=(s,e)=>{recipient.Clear();recipient.Focus();};
            recipient.TextChanged+=(s,e)=>Update(same.IsChecked==true);
            same.Click+=(s,e)=>Update(true);
            sender.TextChanged+=(s,e)=>Update(true);
            host.TextChanged+=(s,e)=>{key.Clear();Update(false);};
            port.SelectionChanged+=(s,e)=>{key.Clear();Update(false);};
            key.PasswordChanged+=(s,e)=>Update(false);
            u.Win.Closed+=(s,e)=>{test?.Cancel();key.Clear();};
            Update(false);
            if(mail.Status.Length>0)Tell(mail.Status,mail.Failed);
            u.Win.ContentRendered+=(s,e)=>recipient.Focus();
            return u;
        }
    }
}
