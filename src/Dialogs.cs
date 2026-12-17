using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;
using System.Linq;
using System.Windows.Threading;
using System.Globalization;
using System.Windows.Interop;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        sealed class Dialog
        {
            public Window Win;
            public StackPanel Content = new StackPanel();
            public DockPanel Actions = new DockPanel();
            public Button Action(string label,Action click,bool primary=false,bool left=false)
            {
                var button=Btn(label,click,primary?"Fill":left?"Plain":null);
                button.Margin=new Thickness(left?0:8,0,0,0);
                return Docked(Actions,button,left?Dock.Left:Dock.Right);
            }
        }
        Dialog Make(string title,string subtitle,int width=520,int maxHeight=700)
        {
            var work=SystemParameters.WorkArea;
            var w=new Window{ Title="微信任务助手  ·  "+title,Width=Math.Min(work.Width,width),SizeToContent=SizeToContent.Height,
                MaxHeight=Math.Min(work.Height-8,maxHeight),ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterScreen};
            w.KeyDown+=(s,e)=> { if(e.Key==Key.Escape){ e.Handled=true; w.Close();} };
            var ui=new Dialog{Win=w};
            var root=new DockPanel{Margin=new Thickness(23,18,23,18)};
            var head=Docked(root,new StackPanel(),Dock.Top);
            Add(head,Txt(title,20,Ink,true));
            if(!string.IsNullOrEmpty(subtitle))Add(head,Txt(subtitle,13,Muted),6);
            head.Margin=new Thickness(0,0,0,14);
            ui.Actions.LastChildFill=false;
            ui.Actions.Margin=new Thickness(0,18,0,0);
            Docked(root,ui.Actions,Dock.Bottom);
            root.Children.Add(new ScrollViewer{Content=ui.Content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
            w.Content=root;
            return ui;
        }
        void Show(Dialog ui,bool alert=false)
        {
            var w=ui.Win;
            var owner=Application.Current.Windows.OfType<Window>().LastOrDefault(x=>x!=w && x.IsActive && x.IsVisible && x.WindowState!=WindowState.Minimized);
            if(owner!=null){ w.Owner=owner;w.WindowStartupLocation=WindowStartupLocation.CenterOwner;w.ShowInTaskbar=false;}
            if(alert || owner==null) {
                w.Topmost=true;
                w.ContentRendered+=(s,e)=>{w.Activate();w.Topmost=false;};
            }
            dialogs++;
            try{w.ShowDialog();}finally{dialogs--;}
        }
        void Say(string text,string title="微信任务助手")
        {
            var u=Make(title,null,420);
            Add(u.Content,Txt(text,14,Muted)).LineHeight=23;
            u.Action("知道了",()=>u.Win.Close(),true).IsDefault=true;
            Show(u,true);
        }
        static StackPanel Box(Panel parent,int top=10)
        {
            var stack=new StackPanel();
            Add(parent,new Border{Padding=new Thickness(14,12,14,12),CornerRadius=new CornerRadius(9),
                BorderBrush=Color("#E4E8EF"),BorderThickness=new Thickness(1),Background=Color("#FBFCFE"),Child=stack},top);
            return stack;
        }
        static TextBox Input(Panel p,string label,string val,int max=180)
        {
            if(label!="")Add(p,Txt(label,13,Muted),12);
            return Add(p,new TextBox{Text=val??"",MaxLength=max},5);
        }

        // Show a date and time separately. An empty time means a date without a deadline hour.
        class Moment
        {
            readonly DatePicker date;
            readonly TextBox clock;
            public Moment(Panel p,string name,DateTime? val)
            {
                Add(p,Txt(name,13,Muted),13);
                var line=Add(p,new DockPanel{LastChildFill=false},5);
                date=Docked(line,new DatePicker{Width=164,Height=35,Language=System.Windows.Markup.XmlLanguage.GetLanguage("zh-CN"),
                    VerticalContentAlignment=VerticalAlignment.Center},Dock.Left);
                clock=Docked(line,new TextBox{Width=78,Margin=new Thickness(8,0,8,0),ToolTip="时间格式为 09:30",MaxLength=5},Dock.Left);
                var clear=Btn("清除",()=>Set(null),"Plain");clear.Padding=new Thickness(8,6,8,6);
                Docked(line,clear,Dock.Left);
                Set(val);
                if(name.StartsWith("提醒") && val.HasValue && val.Value.TimeOfDay==TimeSpan.Zero)clock.Text="00:00";
            }
            public void Set(DateTime? t)
            {
                date.SelectedDate=t?.Date;clock.Text=t.HasValue && t.Value.TimeOfDay!=TimeSpan.Zero?t.Value.ToString("HH:mm"):"";
            }
            public DateTime? Value(bool alert=false)
            {
                var v=date.SelectedDate;
                var s=clock.Text.Trim().Replace('：',':');
                if(s.Length==0) return v.HasValue && alert ? v.Value.AddHours(9) : v;
                DateTime tm;
                if(!v.HasValue || !DateTime.TryParseExact(s,new[]{"H:mm","HH:mm","HHmm"},CultureInfo.InvariantCulture,DateTimeStyles.None,out tm))
                    throw new FormatException("请选择日期，并用 09:30 这样的格式填写时间。");
                if(tm.TimeOfDay==TimeSpan.Zero && !alert)throw new FormatException("零点用于表示仅日期。请留空截止时间或改为 00:01。");
                return v.Value.Date+tm.TimeOfDay;
            }
        }
        static void Choice(Panel p,string title,Action click)
        {
            var b=Add(p,Btn(title,click),6,6);b.FontSize=12;b.Padding=new Thickness(10,5,10,5);
        }
        void Edit(Entry existing,string targetProject=null)
        {
            var entry=existing?.Copy()??new Entry{Project=targetProject};
            var u=Make(existing==null?(targetProject==null?"新建任务":"新建子任务"):"编辑任务",null,525,770);
            FillEditor(u,entry,existing!=null,updated=>{
                var probe=Workflow.AsCandidate(updated);
                if(!updated.DoneAt.HasValue && items.Any(x=>x.Id!=updated.Id && Matching.Exact(x,probe))){
                    Say("已存在标题、联系人、项目、清单和期限都相同的待办。请修改本条信息，或返回清单查看原任务。","没有重复添加");
                    return false;
                }
                if(!Put(updated)) return false;
                if(existing==null) {collapsed.Remove(updated.Project??"");Navigate(string.IsNullOrEmpty(updated.Project)?0:7);}return true;
            });
            Show(u);
        }
        void FillEditor(Dialog u,Entry entry,bool allowDelete,Func<Entry,bool> submit)
        {
            var p=u.Content;
            var title=Input(p,"",entry.Title,500);
            title.TextWrapping=TextWrapping.Wrap;title.MinLines=1;title.MaxLines=4;title.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            var fields=Add(p,new DockPanel(),12);
            var select=Docked(fields,new StackPanel{Width=134,Margin=new Thickness(0,0,12,0)},Dock.Left);
            Add(select,Txt("清单",13,Muted));
            var kind=Add(select,new ComboBox{ItemsSource=new[]{"我来做","等我跟进","待确认"},SelectedIndex=entry.Kind=="todo"?0:entry.Kind=="follow"?1:2},5);
            var other=new StackPanel();fields.Children.Add(other);
            Add(other,Txt("联系人",13,Muted));
            var person=Input(other,"",entry.Person,100);
            var project=ProjectField(p,entry.Project);
            if(!allowDelete && string.IsNullOrWhiteSpace(entry.Title) && string.IsNullOrWhiteSpace(entry.Project)){
                string auto="";
                bool userEdited=false;
                project.GotKeyboardFocus+=(s,e)=>userEdited=true;
                var known=Workflow.Projects(items);
                title.TextChanged+=(s,e)=>{
                    if(userEdited||project.Text!=auto)return;
                    auto=Matching.ProjectOf(title.Text,known);
                    project.Text=auto;
                };
            }
            ComboBox state=null;
            TextBox memo=null;
            if(allowDelete) {
                var status=Add(p,new DockPanel(),10);
                Docked(status,Txt("状态    ",13,Muted),Dock.Left);
                var history=Btn("查看时间线",()=>Timeline(new List<Entry>{entry},entry.Title),"Plain");
                history.Foreground=Color(Accent);history.FontSize=13;
                Docked(status,history,Dock.Right);
                state=new ComboBox{ItemsSource=new[]{"进行中","已完成","已取消"},SelectedIndex=entry.Cancelled?2:entry.DoneAt.HasValue?1:0};
                status.Children.Add(state);
                memo=Input(p,"补充进展  ·  保存后记入时间线","",500);
            }
            var due=new Moment(p,"截止日期和时间  ·  时间可留空",entry.Due);
            var when=Add(p,new WrapPanel());
            Choice(when,"今天",()=>due.Set(DateTime.Today));Choice(when,"明天",()=>due.Set(DateTime.Today.AddDays(1)));
            Choice(when,"下周一",()=>due.Set(DateTime.Today.AddDays(7-((int)DateTime.Today.DayOfWeek+6)%7)));
            var reminder=new Moment(p,"提醒日期和时间  ·  只选日期时，上午 9 点提醒",entry.Remind);
            var times=Add(p,new WrapPanel());
            var error=Add(p,Txt("",13,Red),9);
            Choice(times,"根据截止时间",()=>{try{var d=due.Value(); if(!d.HasValue){error.Text="请先选择截止日期。";return;}
                reminder.Set(AlertTime(d,DateTime.Now));error.Text="";}catch(FormatException ex){error.Text=ex.Message;}});
            Choice(times,"一小时后",()=>reminder.Set(DateTime.Now.AddHours(1)));
            Choice(times,"明早 9 点",()=>reminder.Set(DateTime.Today.AddDays(1).AddHours(9)));
            var followInfo=Add(p,new StackPanel(),6);
            Add(followInfo,Txt(FollowHistory(entry)+"。提醒时间就是下次跟进时间，不会改变截止日期。",12,Accent));
            var followTimes=Add(followInfo,new WrapPanel());
            Choice(followTimes,"下个工作日 9 点",()=>reminder.Set(Follow.NextWeekday(DateTime.Now)));
            Choice(followTimes,"3 天后 9 点",()=>reminder.Set(DateTime.Today.AddDays(3).AddHours(9)));
            Action showFollow=()=>followInfo.Visibility=kind.SelectedIndex==1 && (state==null || state.SelectedIndex==0)?
                Visibility.Visible:Visibility.Collapsed;
            kind.SelectionChanged+=(s,e)=>showFollow();
            if(state!=null)state.SelectionChanged+=(s,e)=>showFollow();
            showFollow();
            var files=AttachmentField(u,title,entry.Attachments);
            u.Action("保存",()=>{
                try{
                    var copy=entry.Copy();copy.Title=title.Text.Trim();copy.Person=person.Text.Trim();
                    copy.Attachments=files.ToList();
                    if(copy.Title.Length==0)throw new FormatException("请填写任务。");
                    copy.Kind=kind.SelectedIndex==0?"todo":kind.SelectedIndex==1?"follow":"check";
                    copy.Project=ProjectName(project.Text);
                    copy.Due=due.Value();
                    copy.Remind=reminder.Value(true);
                    if(state!=null){
                        if(state.SelectedIndex==0){copy.Cancelled=false;copy.DoneAt=null;}
                        else{
                            copy.Cancelled=state.SelectedIndex==2;
                            if(!copy.DoneAt.HasValue||entry.Cancelled!=copy.Cancelled)copy.DoneAt=DateTime.Now;
                            copy.Remind=null;
                        }
                        Workflow.Note(copy,memo.Text);
                    }
                    if(copy.Remind<DateTime.Now && entry.Remind?.Ticks/TimeSpan.TicksPerMinute!=copy.Remind?.Ticks/TimeSpan.TicksPerMinute)
                        throw new FormatException("提醒时间已过，请选择未来时间或清除提醒。");
                    if(submit(copy))u.Win.Close();
                } catch(FormatException ex){error.Text=ex.Message;}
            },true).IsDefault=true;
            u.Action("取消",()=>u.Win.Close());
            if(allowDelete)u.Action("删除",()=>{
                if(MessageBox.Show(u.Win,"确定删除这条任务吗？","删除任务",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes &&
                    Save(items.Where(x=>x.Id!=entry.Id).ToList()))u.Win.Close();
            },false,true).Foreground=Color(Red);
            u.Win.ContentRendered+=(s,e)=>title.Focus();
        }

        static Entry Draft(Candidate c)
        {
            return new Entry{Title=c.Title,Kind=c.Kind,Person=c.Person,Due=c.Due,Project=c.Project,
                Remind=c.Due.HasValue ? AlertTime(c.Due,DateTime.Now) : DateTime.Today.AddDays(1).AddHours(9)};
        }
        void Reminders(List<Entry> entries)
        {
            entries=entries.Where(x=>!x.Inbox && !x.Cancelled && !x.DoneAt.HasValue && x.Remind<=DateTime.Now).ToList();
            if(entries.Count==0)return;
            var u=Make("待办提醒","关闭或查看清单后，剩余事项将在 10 分钟后再次提醒。",520,610);
            bool handled=false,openList=false;
            Func<bool,bool> apply=snooze=>{
                var previous=items;
                var next=Follow.Postpone(previous,entries,DateTime.Now,snooze);
                if(next.SequenceEqual(previous))return true;
                if(!Save(next))return false;
                if(snooze)mail.Snoozed(previous,items);
                return true;
            };
            var shownAt=entries.ToDictionary(x=>x.Id,x=>x.Remind,StringComparer.Ordinal);
            Action redraw=null;
            redraw=()=>{
                var due=Alerts(items,DateTime.Now).Where(x=>!x.Inbox && !x.Cancelled && shownAt.ContainsKey(x.Id) && shownAt[x.Id]==x.Remind).ToList();
                if(due.Count==0){handled=true;u.Win.Close();return;}
                u.Content.Children.Clear();
                string hint=due.Any(x=>x.Kind=="follow")?
                    "点「知道了」后，跟进事项会再次提醒，其他事项清除本次提醒。":
                    "点「知道了」清除本次提醒，任务仍在清单中。";
                Add(u.Content,Txt("还有 "+due.Count+" 项。"+hint,13,Muted));
                foreach(var x in due) {
                    bool follow=x.Kind=="follow";
                    var box=Box(u.Content,8);
                    var row=Add(box,new DockPanel());
                    var go=Docked(row,Btn(follow?"跟进":"编辑",()=>{
                        if(follow)FollowUp(x);else Edit(x);
                        redraw();
                    }),Dock.Right);
                    go.Margin=new Thickness(10,0,0,0);
                    go.Padding=new Thickness(11,6,11,6);
                    go.VerticalAlignment=VerticalAlignment.Center;
                    var detail=new StackPanel();row.Children.Add(detail);
                    Add(detail,Txt(x.Title,15,Ink,true));
                    Add(detail,Txt(Kind(x.Kind)+"   "+x.Person+"   "+When(x.Due),13,Hue(x.Kind)),4);
                    if(follow)Add(detail,Txt("点「知道了」后将在 "+When(Follow.Next(x,DateTime.Now))+" 再提醒",12,Accent),5);
                }
            };
            redraw();
            if(handled)return;
            u.Action("查看清单",()=>{if(apply(true)){handled=true;openList=true;u.Win.Close();}},true);
            u.Action("10 分钟后",()=>{if(apply(true)){handled=true;u.Win.Close();}});
            u.Action("知道了",()=>{if(apply(false)){handled=true;u.Win.Close();}},false,true);
            Show(u,true);
            if(!handled && !exiting)apply(true);
            if(openList && !exiting){Open();Navigate(0);}
        }
    }
}
