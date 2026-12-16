using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        void ProbeInbox(bool preview)
        {
            var now = DateTime.Now;
            var date = now.Date.AddDays(2).AddHours(16);
            var job = new Entry { Title="提交合同", Project="A项目", Kind="todo", Person="小王",
                Due=now.AddHours(5), Remind=now.AddHours(4) };
            var task = new Entry { Title="核对付款凭证", Kind="follow", Person="陈会计", Created=now.AddDays(-4),
                Project="结算项目", Remind=now.AddDays(1) };
            var baseline = new List<Entry>{job,task};
            Ensure(Save(baseline),"inbox setup");
            var quick = Get<CheckBox>("Quick");
            Ensure(!quickMode && quick.IsChecked==false,"quick must be opt-in");
            quick.IsChecked=true;
            quick.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Ensure(quickMode && File.Exists(ModeFile) && new FileInfo(ModeFile).Length==0,"quick flag only");
            var drafts = new List<Candidate>{
                Workflow.AsCandidate(job),
                new Candidate {Title="准备样品清单",Kind="todo",Person="林工",Project="试产项目", Due=date,
                    Source="不要保存这段原始上下文",Hint="敏感提示"},
                new Candidate {Title="准备样品清单",Kind="todo",Person="林工",Project="试产项目", Due=date},
                new Candidate {Title="A项目提交合同改到周五下午",Source="小王：A项目提交合同改到周五下午",
                    Person="小王",Kind="check",Due=date},
                new Candidate {Title="整理验收材料",Kind="follow",Person="小张",Project="试产项目"}
            };
            Queue(drafts,now);
            Ensure(items.Count==5 && items.Count(x=>x.Inbox)==3, "skip duplicates on capture");
            int steps=undo.Count;
            Queue(drafts,now);
            Ensure(steps==undo.Count && items.Count==5, "duplicate capture should not consume undo");
            var loaded = store.Load();
            var pending = loaded.Where(x=>x.Inbox).ToList();
            Ensure(pending.Count==3 && pending.All(x=>!x.Remind.HasValue && x.History.Count==0 &&
                !x.Title.Contains("原始上下文") && !x.Title.Contains("敏感提示")),"inbox data minimization");
            Ensure(Workflow.Projects(loaded).Length==2 && Contacts.Count(loaded)==2,"drafts isolated");
            Ensure(!Alerts(pending,now.AddYears(1)).Any(),"drafts must not alert");
            Navigate(8);
            Ensure(Filtered().Count==3 && Get<Button>("Batch").IsEnabled,"inbox navigation");
            Layout(Body,984,645,"Inbox",preview);
            Get<TextBox>("Query").Text="林工";
            Ensure(Filtered().Count==1 && Filtered().Single().Due==date,"filtered batch");
            int ignored;
            var plan=Plan(pending.Select(FromInbox).ToList(),loaded,out ignored);
            Ensure(plan.Count==3 && ignored==0 && plan.All(p=>string.IsNullOrEmpty(p.Input.Source)),"restore draft choices");
            var change = plan.Single(p=>p.Input.Change=="reschedule");
            Ensure(change.Similar?.Id==job.Id && change.Action==Resolution.Skip && !change.Task.Inbox,
                "preserve suggested reschedule");
            var sample = plan.Single(p=>p.Task.Title=="准备样品清单");
            Ensure(sample.Action==Resolution.New && sample.Task.Due==date && sample.Task.Remind==date.AddMinutes(-15),
                "review uses capture date and now enables reminders");
            plan.Single(p=>p.Task.Title=="整理验收材料").Action=Resolution.Skip;
            Ensure(Save(Resolve(items,plan)) && items.Count==5 && items.Count(e=>e.Inbox)==2 &&
                items.First().Due==job.Due,"partial review removes only accepted drafts");
            Restore(false);
            Ensure(store.Load().Count(x=>x.Inbox)==3,"undo review");
            Restore(true);
            Ensure(store.Load().Count(x=>x.Inbox)==2,"redo review");
            var approved=Plan(items.Where(x=>x.Inbox).Select(FromInbox).ToList(),items,out ignored);
            approved.Single(p=>p.Input.Change=="reschedule").Action=Resolution.Update;
            Ensure(Save(Resolve(items,approved)) && !items.Any(x=>x.Inbox) && items.Single(x=>x.Id==job.Id).Due==date,
                "apply update once");
            Navigate(10);
            Layout(Body,984,645,"Contacts",preview);
            Navigate(9);
            Ensure(Filtered().Any(x=>x.Id==task.Id),"neglected follow-up");
            Layout(Body,984,645,"Attention",preview);
            var previous = items.Count;
            var ids = new HashSet<string>(items.Take(2).Select(e=>e.Id));
            var first = items.First();
            Ensure(Save(Workflow.Combine(items,ids,first)) && items.Count==previous-1,"combine");
            Get<Button>("Undo").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Ensure(store.Load().Count==previous && items.Any(x=>x.Id==task.Id),"undo merge");
            Ensure(Put(Follow.Update(task,now,now.AddDays(2),true,false,"已联系")) && !redo.Any(),"redo cleared");
            Restore(false);
            Ensure(store.Load().Single(x=>x.Id==task.Id).FollowCount==0,"undo follow-up");
            quick.IsChecked=false;
            quick.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Ensure(!File.Exists(ModeFile) && !quickMode,"disable quick");
            if(!preview){
                for(int i=0;i<26;i++) Remember(items);
                Ensure(undo.Count==20,"bounded undo stack");
                Ensure(Storage.DefaultFolder(store.Folder)==Path.Combine(store.Folder,"WeChatTaskAssistant"),"new folder");
                Console.WriteLine("Inbox isolation, reschedule, undo / redo, contacts and attention views OK");
            }
        }
    }
}
