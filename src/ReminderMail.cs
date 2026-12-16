using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WeChatTaskAssistant
{
    // Called on the UI dispatcher. Message delivery is asynchronous and never
    // owns or modifies a task. A desktop reminder doesn't wait for SMTP.
    internal sealed class ReminderMail : IDisposable
    {
        readonly string folder, log;
        static readonly byte[] Purpose=Encoding.ASCII.GetBytes("WeChatTaskAssistant.Mail.Events.v1");
        readonly HashSet<string> reserved=new HashSet<string>(StringComparer.Ordinal);
        readonly List<string> recent=new List<string>();
        CancellationTokenSource active;
        readonly Action<string> warn;
        internal MailProfile Profile { get; private set; } = new MailProfile();
        internal string Status { get; private set; } = "";
        internal bool Failed { get; private set; }
        internal Func<MailProfile,string,string,CancellationToken,Task> Send=MailTransport.SendAsync;

        internal ReminderMail(string folder,Action<string> warn)
        {
            this.folder=folder;
            this.warn=warn;
            log=Path.Combine(folder,"mail-events.dat");
            try {
                var profile=MailProfile.Load(folder);
                if(profile.Enabled)File.Delete(log+".tmp");
                if(profile.Enabled && File.Exists(log)) {
                    var data=ProtectedData.Unprotect(File.ReadAllBytes(log),Purpose,DataProtectionScope.CurrentUser);
                    foreach(var key in Encoding.ASCII.GetString(data).Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries)){
                        if(key.Length!=44)throw new InvalidDataException();
                        if(reserved.Add(key))recent.Add(key);
                    }
                }
                Profile=profile;
            } catch {
                Failed=true;
                Status="无法读取邮件配置或发送记录，已暂停发信。请清除配置后重新设置。";
            }
        }

        internal void Configure(MailProfile profile)
        {
            profile.Validate();
            profile.Save(folder);
            Cancel();
            Profile=profile.Enabled?profile:new MailProfile();
            Failed=false;
            Status=Profile.Enabled?"已保存，提醒到时将同时发送邮件。":"已关闭邮件提醒。";
            if(!Profile.Enabled) {
                recent.Clear();reserved.Clear();
                try{File.Delete(log);File.Delete(log+".tmp");}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }

        internal Task TestAsync(MailProfile profile,CancellationToken token)
        {
            if(!profile.Enabled)throw new FormatException("请先填写收件邮箱。");
            profile.Validate();
            return Send(profile,"微信任务助手 · 测试邮件",
                "这是一封测试邮件。收到这封邮件说明发信设置可用。\r\n\r\n未包含任何任务信息。请回到微信任务助手保存设置。",token);
        }

        static string Key(Entry task)
        {
            using(var sha=SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(
                    task.Id+"|"+task.Remind.Value.Ticks.ToString(CultureInfo.InvariantCulture))));
        }

        // Reserve before delivery. In particular, an interrupted SMTP connection
        // after DATA cannot reliably tell us if the server accepted the message.
        void Remember(IEnumerable<string> keys,List<Entry> current)
        {
            foreach(var key in keys)if(reserved.Add(key))recent.Add(key);
            if(recent.Count>512) {
                var keep=new HashSet<string>(current.Where(e=>e.Remind.HasValue && !e.Inbox &&
                    !e.Cancelled && !e.DoneAt.HasValue).Select(Key));
                keep.UnionWith(recent.Skip(recent.Count-512));
                reserved.IntersectWith(keep);
                recent.RemoveAll(k=>!reserved.Contains(k));
            }
            var bytes=ProtectedData.Protect(Encoding.ASCII.GetBytes(string.Join("\n",recent)),Purpose,DataProtectionScope.CurrentUser);
            var temp=log+".tmp";
            try{
                File.WriteAllBytes(temp,bytes);
                if(File.Exists(log))File.Replace(temp,log,null);
                else File.Move(temp,log);
            } finally {try{File.Delete(temp);}catch{}}
        }

        // A desktop snooze is the same notification. A newly scheduled follow-up
        // or a time changed by the user is a different reminder.
        internal void Snoozed(List<Entry> before,List<Entry> after)
        {
            if(!Profile.Enabled)return;
            try {
                var copy=after.Where(t=>t.Remind.HasValue).ToDictionary(t=>t.Id);
                var skip=new List<string>();
                foreach(var e in before) {
                    if(!e.Remind.HasValue || !reserved.Contains(Key(e)))continue;
                    if(copy.TryGetValue(e.Id,out var next) && next.Remind!=e.Remind)skip.Add(Key(next));
                }
                if(skip.Count>0)Remember(skip,after);
            } catch { Problem("无法保存邮件去重记录，请检查本机存储空间。"); }
        }
        void Problem(string reason)
        {
            Failed=true;
            Status=reason;
            warn?.Invoke(reason);
        }

        internal static string Body(IList<Entry> tasks,bool titles)
        {
            var b=new StringBuilder();
            b.AppendLine("有 "+tasks.Count+" 项任务到了提醒时间。").AppendLine();
            foreach(var t in tasks.Take(50)){
                string type=t.Kind=="follow"?"等我跟进":t.Kind=="todo"?"我来做":"待确认";
                b.Append(type);
                if(titles)b.Append("  ·  ").Append((t.Title??"").Replace('\r',' ').Replace('\n',' '));
                b.AppendLine().Append("提醒 ").Append(t.Remind.Value.ToString("yyyy/MM/dd HH:mm"));
                if(t.Due.HasValue)b.Append("    截止 ").Append(t.Due.Value.ToString(
                    t.Due.Value.TimeOfDay==TimeSpan.Zero?"yyyy/MM/dd":"yyyy/MM/dd HH:mm"));
                b.AppendLine().AppendLine();
            }
            if(tasks.Count>50)b.AppendLine("其余 "+(tasks.Count-50)+" 项请在清单中查看。");
            b.AppendLine("请打开微信任务助手查看或处理任务。");
            if(!titles)b.AppendLine("你已选择在邮件中隐藏任务标题。");
            return b.ToString();
        }

        internal async Task CheckAsync(List<Entry> tasks,DateTime now)
        {
            if(!Profile.Enabled || active!=null)return;
            var due=Board.Alerts(tasks,now).Where(t=>!reserved.Contains(Key(t))).ToList();
            if(due.Count==0)return;
            var job=active=new CancellationTokenSource();
            try {
                try{Remember(due.Select(Key),tasks);}
                catch{Problem("无法保存邮件发送记录，本次仅显示桌面提醒。请检查本机存储空间。");return;}
                Failed=false;
                Status="正在发送 "+due.Count+" 项提醒…";
                await Send(Profile,"微信任务助手 · "+due.Count+" 项待办提醒",Body(due,Profile.IncludeTitles),job.Token);
                if(!job.IsCancellationRequested)Status=DateTime.Now.ToString("MM/dd HH:mm")+"  发件服务器已接收 "+due.Count+" 项提醒。";
            } catch(Exception e){
                if(!job.IsCancellationRequested)Problem(e is InvalidOperationException?e.Message:
                    "未能发送提醒邮件，请检查网络及发信配置。");
            } finally {
                if(active==job)active=null;
                job.Dispose();
            }
        }

        void Cancel()
        {
            var job=active;
            active=null;
            job?.Cancel();
        }
        public void Dispose(){Cancel();}
    }
}
