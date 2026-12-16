using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        static void Ensure(bool test,string info){if(!test)throw new Exception(info);}
        static IEnumerable<Button> Buttons(DependencyObject root)
        {
            if(root is Button button)yield return button;
            foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach(var b in Buttons(child))yield return b;
        }
        static void Press(DependencyObject root,string label)
        {
            var b=Buttons(root).Single(button=>button.Content as string==label);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        internal static void FlowTests()
        {
            int repeated;
            var now=DateTime.Now;
            var t=new Entry{Title="提交合同",Project="A项目",Kind="todo",Person="小王",Due=now.AddDays(1),Remind=now.AddHours(3)};
            var other=new Entry{Title="审核合同",Project="A项目",Person="小王",Kind="todo",Due=now.AddDays(1)};
            var all=new List<Entry>{t,other};
            var skip=Plan(new List<Candidate>{Workflow.AsCandidate(t)},all,out repeated);
            Ensure(skip.Count==0&&repeated==1,"stored exact");
            var completed=t.Copy();completed.DoneAt=DateTime.Now;
            var archivedAgain=Plan(new List<Candidate>{Workflow.AsCandidate(t)},new List<Entry>{completed},out repeated);
            Ensure(archivedAgain.Single().Archived&&archivedAgain[0].Action==Resolution.Skip,"prevent re-adding archived item");
            var batch=Plan(new List<Candidate>{Workflow.AsCandidate(t),Workflow.AsCandidate(t),Workflow.AsCandidate(other)},new List<Entry>(),out repeated);
            Ensure(batch.Count==2 && repeated==1&&batch.All(x=>x.Action==Resolution.New),"duplicate in batch");
            var testDate=DateTime.Today.AddDays(3).AddHours(15);
            var incoming=new Candidate{Title="A项目合同改到周五下午",Source="小王：A项目合同改到周五下午",Person="小王",Kind="check",Due=testDate};
            var unclear=Plan(new List<Candidate>{incoming},all,out repeated);
            Ensure(unclear[0].Similar==null&&unclear[0].Action==Resolution.Skip,"must distinguish contract review from submission");
            incoming.Title="A项目提交合同改到周五下午";incoming.Source="小王：A项目提交合同改到周五下午";
            var resched=Plan(new List<Candidate>{incoming},all,out repeated);
            Ensure(resched[0].Similar==t&&resched[0].Action==Resolution.Skip&&resched[0].Input.Change=="reschedule","reschedule match");
            resched[0].Action=Resolution.Update;
            var moved=Workflow.Tracked(all,Resolve(all,resched));
            Ensure(moved[0].Due==testDate&&moved[0].Remind==testDate.AddMinutes(-15)&&moved[0].Id==t.Id&&
                t.Due!=moved[0].Due&&moved[0].History.Single().Text.Contains("截止时间")&&moved.Count==2,"date update");
            foreach(var word in new[]{"A项目合同已经提交","A项目合同取消了"}){
                var choices=Plan(new List<Candidate>{new Candidate{Title=word,Person="小王",Kind="check"}},new List<Entry>{t},out repeated);
                Ensure(choices.Single().Action==Resolution.Skip && choices[0].Similar==t,"update suggestion "+word);
                choices[0].Action=Resolution.Update;
                var archived=Workflow.Tracked(all,Resolve(all,choices));
                Ensure(archived[0].DoneAt.HasValue && archived[0].Cancelled==word.Contains("取消") && archived[0].Remind==null,
                    "resolution failed "+word);
                Ensure(Workflow.Percent(archived)==(word.Contains("取消")?0:50),"progress counts cancellation");
                Ensure(archived[0].History.Count==1&&t.History.Count==0&&!t.DoneAt.HasValue,"isolated history");
            }
            var selection=new HashSet<string>{t.Id,other.Id};
            var assigned=Workflow.Tracked(all,Workflow.Assign(all,selection,"客户交付"));
            Ensure(assigned.Count==2&&assigned.All(x=>x.Project=="客户交付"&&x.History.Count==1)&&assigned[0].Due==t.Due&&assigned[0].Remind==t.Remind,"project assign");
            var merged=Workflow.Combine(assigned,selection,assigned[0]);
            Ensure(merged.Count==1&&merged[0].Title==t.Title&&merged[0].History.Count==3&&assigned[0].History.Count==1,"combine");
            for(int n=0;n<75;n++)Workflow.Note(merged[0],"进度"+n);
            Ensure(merged[0].History.Count==60&&merged[0].History.First().Text=="进度15","history bound");
        }

        void ProbeProjects(bool preview)
        {
            if(!preview){
                // Reserve an uncommon combination on the current temporary
                // window, then test a real conflict without generating input.
                File.WriteAllText(HotkeyFile,"停用");
                Ensure(StartShortcut()&&shortcut==Off,"disabled preference");
                Ensure(ApplyShortcut("Ctrl+Alt+Shift+F24",true,out string err),err);
                Ensure(RegisterHotKey(hwnd,0x5a1,0x4007,0x86),"reserve F23");
                try{
                    Ensure(!ApplyShortcut("Ctrl+Alt+Shift+F23",true,out err)&&!String.IsNullOrEmpty(err)&&
                        labels[shortcut]=="Ctrl+Alt+Shift+F24"&&File.ReadAllText(HotkeyFile)==labels[shortcut],"real conflict");
                }finally{UnregisterHotKey(hwnd,0x5a1);}
                registered.Dispose();
                Ensure(StartShortcut() && labels[shortcut]=="Ctrl+Alt+Shift+F24","reload preferences");
                Ensure(ApplyShortcut("停用",true,out err),err);
                Ensure(!Directory.EnumerateFiles(store.Folder,"*.tmp").Any(),"hotkey temp");
                File.Delete(HotkeyFile);
                Console.WriteLine("Native hotkey conflict, persistence, restart and disable OK");
            }
            int ignored;
            var grouped=items.Select(x=>x.Copy()).ToList();
            foreach(var x in grouped)x.Project="星河项目";
            grouped[0].Title="整理合同附件";
            grouped[1].Title="把修改好的合同发给王经理";
            grouped[2].Title="确认产品发布会的议程";
            grouped[2].Due=DateTime.Today.AddHours(17);
            grouped.Add(new Entry{Title="提交报价单",Kind="todo",Project="星河项目",DoneAt=DateTime.Now.AddDays(-1),Created=DateTime.Now.AddDays(-2),Person="王经理"});
            grouped.Add(new Entry{Title="安排验收会议",Kind="todo",Project="北斗项目",Due=DateTime.Today.AddDays(2),Person="林工"});
            grouped.Add(new Entry{Title="核对发票金额",Kind="follow",Project="北斗项目",Person="陈会计"});
            Ensure(Save(grouped),"save project");
            labels[Off+1]="Ctrl+Shift+K";shortcut=Off+1;
            Navigate(7);
            Layout(Body,984,708,"Projects",preview);
            Get<Button>("Organize").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Toggle(items[0],true);Toggle(items[1],true);Refresh();
            Ensure(Get<Button>("Combine").IsEnabled&&Get<Button>("Assign").IsEnabled&&selected.Count==2,"multi-select");
            Layout(Body,748,501,"Multi",preview);
            FinishChoice(7);
            var dialog=HistoryDialog(items.Take(3).ToList(),"星河项目");
            var dp=(DockPanel)dialog.Win.Content;
            dp.FontAndColor(Home);
            Layout(dp,540,590,"History",preview);
            var options=SettingsDialog();
            var settings=(DockPanel)options.Win.Content;
            settings.FontAndColor(Home);Layout(settings,540,680,"Settings",preview);
            var input=Extractor.Extract(new List<ChatLine>{
                new ChatLine{Mine=false,Speaker="林工",Text="北斗项目的验收会议改到下周五上午九点。"},
                new ChatLine{Mine=false,Speaker="小张",Text="星河项目的合同附件已经整理好了。"}},DateTime.Now);
            var review=ReviewWindow(input,false);
            var panel=(DockPanel)review.Win.Content;panel.FontAndColor(Home);Layout(panel,592,640,"Suggestion",preview);
            var matches=Plan(input,items,out ignored);
            Ensure(matches.Count==2 && matches[0].Similar?.Title=="安排验收会议" && matches[1].Similar?.Title=="整理合同附件",
                "end-to-end suggestions "+string.Join(" / ",matches.Select(m=>m.Task.Title+" => "+m.Similar?.Title)));
            var dup=Plan(new List<Candidate>{Workflow.AsCandidate(items[0])},items,out ignored);
            Ensure(dup.Count==0&&ignored==1,"UI duplicate");
            Ensure(store.Load().Count(x=>x.Project=="星河项目")==4,"stored grouping");
            if(!preview){
                Press(review.Content,"更新期限");Press(review.Content,"标为完成");
                Ensure(items[0].DoneAt==null&&items[4].Due!=input[0].Due,"pending changes");
                Press(review.Actions,"确认保存");
                var saved=store.Load();
                Ensure(saved.Count==6&&saved[0].DoneAt.HasValue&&saved[0].Remind==null&&saved[4].Due==input[0].Due
                    &&saved[4].History.Last().Text.Contains("截止时间"),"applying reviewed changes");
                Console.WriteLine("UI reschedule + completion committed once without duplicates");
            }
            Console.WriteLine("WPF projects and batch controls OK");
        }
    }
}
