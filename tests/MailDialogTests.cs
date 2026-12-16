using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        void ProbeMail(bool preview)
        {
            var prior=mail.Send;
            int tests=0;
            mail.Send=(profile,subject,body,token)=>{
                if(!subject.Contains("测试邮件") || profile.Recipient!="notify@example.invalid")
                    throw new Exception("Unexpected test target");
                tests++;
                return Task.CompletedTask;
            };
            var u=MailDialog();
            TextBox InputFor(string name)=>Controls<TextBox>(u.Content).Single(v=>v.Name==name);
            PasswordBox Key()=>Controls<PasswordBox>(u.Content).Single();
            CheckBox Same()=>Controls<CheckBox>(u.Content).First();
            void Draw(string name,int height){
                var p=(DockPanel)u.Win.Content;
                p.FontAndColor(Home);
                Layout(p,538,height,name,preview);
            }
            Ensure(!mail.Profile.Enabled && InputFor("Recipient").Text=="" && Key().Password.Length==0 &&
                !Buttons(u.Actions).Single(x=>(string)x.Content=="发送测试邮件").IsEnabled,"email off by default");
            Ensure(ServerFor("a@qq.com")=="smtp.qq.com" && ServerFor("a@163.com")=="smtp.163.com" &&
                ServerFor("a@126.com")=="smtp.126.com" && ServerFor("a@GMAIL.com")=="smtp.gmail.com" &&
                ServerFor("a@qq.com.example.invalid")=="","exact preset domains");
            InputFor("Recipient").Text="notify@example.invalid";
            InputFor("Server").Text="smtp.example.invalid";
            Press(u.Actions,"开启邮件提醒");
            Ensure(!mail.Profile.Enabled && tests==0,"require authorization code");
            Key().Password="synthetic";
            Draw("Mail",605);
            Press(u.Actions,"发送测试邮件");
            Ensure(tests==1 && !mail.Profile.Enabled && !File.Exists(Path.Combine(store.Folder,"mail.dat")),"test without saving");
            Press(u.Actions,"开启邮件提醒");
            Ensure(tests==1 && mail.Profile.Enabled && mail.Profile.Sender==mail.Profile.Recipient &&
                !mail.Profile.IncludeTitles && MailProfile.Load(store.Folder).Secret=="synthetic","explicit opt-in");
            u=MailDialog();
            Ensure(Key().Password.Length==0,"never expose stored secret");
            InputFor("Server").Text="other.example.invalid";
            Press(u.Actions,"保存邮件设置");
            Press(u.Actions,"发送测试邮件");
            Ensure(mail.Profile.Host=="smtp.example.invalid" && tests==1,"never forward stored code to changed host");
            Press(u.Actions,"取消");
            u=MailDialog();
            Same().IsChecked=false;
            Same().RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            InputFor("Sender").Text="outgoing@example.invalid";
            InputFor("Server").Text="smtp.example.invalid";
            Key().Password="other-test";
            Controls<CheckBox>(u.Content).Last().IsChecked=true;
            Draw("MailCompact",460);
            Press(u.Actions,"保存邮件设置");
            Ensure(tests==1 && mail.Profile.IncludeTitles && mail.Profile.Sender=="outgoing@example.invalid" &&
                mail.Profile.Sender!=mail.Profile.Recipient,"separate sender");
            var previous=items;
            var oldMode=useCodex;
            var oldEntered=entered;
            var oldDialogs=dialogs;
            int batches=0;
            string lastBody="";
            mail.Send=(profile,subject,body,token)=>{
                batches++;lastBody=body;
                return Task.CompletedTask;
            };
            // A modal desktop reminder must not block the next email.
            try {
                items=new System.Collections.Generic.List<Entry>{
                    new Entry{Title="第一项",Remind=DateTime.Now.AddMinutes(-1)}
                };
                entered=true;dialogs=1;useCodex=false;
                Tick();Tick();
                Ensure(batches==1 && lastBody.Contains("第一项"),"local tick");
                items.Add(new Entry{Title="第二项",Remind=DateTime.Now.AddMinutes(-1)});
                useCodex=true;
                Tick();
                Ensure(batches==2 && lastBody.Contains("第二项") && !lastBody.Contains("第一项"),"Codex tick");
            } finally {
                items=previous;entered=oldEntered;dialogs=oldDialogs;useCodex=oldMode;
            }
            u=MailDialog();
            Press(u.Content,"清空地址");
            Press(u.Actions,"关闭并清除配置");
            Ensure(tests==1 && !mail.Profile.Enabled && mail.Profile.Secret=="" && !File.Exists(
                Path.Combine(store.Folder,"mail.dat")),"blank disables and removes credentials");
            mail.Send=prior;
            Console.WriteLine("Mail settings UI, synthetic test, account change and opt-out OK");
        }
    }
}
