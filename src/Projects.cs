using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        readonly HashSet<string> selected=new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> collapsed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool organizing;
        void WireProjects()
        {
            Get<Button>("Organize").Click+=(s,e)=>{organizing=!organizing;selected.Clear();Refresh();};
            Get<Button>("ClearChoice").Click+=(s,e)=>{selected.Clear();Refresh();};
            Get<Button>("Assign").Click+=(s,e)=>AssignProject();
            Get<Button>("Combine").Click+=(s,e)=>CombineTasks();
        }
        void Toggle(Entry x,bool active)
        {
            if(active)selected.Add(x.Id);else selected.Remove(x.Id);
            UpdateChoice();
        }
        void UpdateChoice()
        {
            if(organizing)selected.IntersectWith(items.Select(x=>x.Id));
            var b=Get<Button>("Organize");
            b.Content=organizing?"取消整理":"批量整理";
            b.IsEnabled=items.Any(x=>!x.Inbox)||organizing;
            b.Visibility=page==8?Visibility.Collapsed:Visibility.Visible;
            b.ToolTip="多选任务归入项目，或把重复任务合为一条";
            Get<DockPanel>("MultiBar").Visibility=organizing?Visibility.Visible:Visibility.Collapsed;
            Get<DockPanel>("Footer").Visibility=organizing?Visibility.Collapsed:Visibility.Visible;
            Get<Button>("Assign").IsEnabled=selected.Count>0;
            Get<Button>("Combine").IsEnabled=selected.Count>1;
            Get<Button>("ClearChoice").IsEnabled=selected.Count>0;
            Get<TextBlock>("ChoiceCount").Text="已选 "+selected.Count+" 项";
        }
        ComboBox ProjectField(Panel host,string current,string label="所属项目  ·  输入新名称或选择已有项目")
        {
            Add(host,Txt(label,13,Muted),12);
            var select=Add(host,new ComboBox{IsEditable=true,IsTextSearchEnabled=false,ItemsSource=Workflow.Projects(items),
                Text=current??"",MaxDropDownHeight=200,MinHeight=36},5);
            return select;
        }
        string ProjectName(string text)
        {
            var value=Workflow.Canonical(text,Workflow.Projects(items));
            if(value.Length>100)throw new FormatException("项目名称最多 100 个字符。");
            return value;
        }
        void FinishChoice(int destination)
        {
            organizing=false;selected.Clear();Navigate(destination);
        }
        void AssignProject()
        {
            if(selected.Count==0)return;
            var first=items.Where(x=>selected.Contains(x.Id)).Select(x=>Workflow.Name(x.Project)).Distinct().ToList();
            var u=Make("归入项目","已选 "+selected.Count+" 项。保留各自的期限、提醒和完成状态。",460);
            var project=ProjectField(u.Content,first.Count==1?first[0]:"","项目名称");
            var error=Add(u.Content,Txt("",13,Red),8);
            Action<bool> assign=remove=>{
                try{
                    var name=remove?"":ProjectName(project.Text);
                    if(!remove&&name.Length==0){error.Text="请输入或选择项目名称。";return;}
                    if(Save(Workflow.Assign(items,selected,name))){
                        collapsed.Remove(name);u.Win.Close();FinishChoice(7);
                    }
                }catch(FormatException ex){error.Text=ex.Message;}
            };
            u.Action("确定归入",()=>assign(false),true).IsDefault=true;
            u.Action("取消",()=>u.Win.Close());
            if(first.Any(x=>x.Length>0))u.Action("移出项目",()=>assign(true),false,true);
            u.Win.ContentRendered+=(s,e)=>project.Focus();
            Show(u);
        }
        void CombineTasks()
        {
            var chosen=items.Where(x=>selected.Contains(x.Id)).ToList();
            if(chosen.Count<2)return;
            var u=Make("将 "+chosen.Count+" 项合为一条","选择保留的主任务。其余任务会从清单移除，历史记录和附件并入主任务。联系人、项目、状态、期限和提醒沿用主任务。",525);
            var picks=new List<RadioButton>();
            foreach(var x in chosen){
                var box=Box(u.Content,7);
                var pick=Add(box,new RadioButton{GroupName="primary",Content=Txt(x.Title,14,Ink,true),VerticalContentAlignment=VerticalAlignment.Center,Tag=x});
                picks.Add(pick);
                Add(box,Txt(String.Join("  ·  ",new[]{x.Project,x.Person,x.DoneAt.HasValue?(x.Cancelled?"已取消":"已完成"):Kind(x.Kind),When(x.Due),
                    x.Remind.HasValue?"提醒 "+When(x.Remind):null}.Where(t=>!string.IsNullOrEmpty(t))),12,Muted),5);
            }
            Add(u.Content,Txt("本次运行中可撤销合并。若每项都要独立跟进，请使用「归入项目」。",13,Secondary),12);
            var apply=u.Action("确认合并",()=>{
                var primary=(Entry)picks.Single(x=>x.IsChecked==true).Tag;
                try{
                    if(Save(Workflow.Combine(items,selected,primary))){u.Win.Close();FinishChoice(primary.DoneAt.HasValue?4:0);}
                }catch(FormatException ex){Say(ex.Message,"未合并任务");}
            },true);
            apply.IsEnabled=false;
            foreach(var pick in picks)pick.Checked+=(s,e)=>apply.IsEnabled=true;
            u.Action("取消",()=>u.Win.Close());
            Show(u);
        }
        void ShowProjects(StackPanel rows,List<Entry> shown)
        {
            if(shown.Count==0)return;
            var all=items.Where(x=>!x.Inbox).ToLookup(x=>Workflow.Name(x.Project),StringComparer.OrdinalIgnoreCase);
            var projects=shown.GroupBy(x=>Workflow.Name(x.Project),StringComparer.OrdinalIgnoreCase)
                .OrderBy(g=>g.Key=="").ThenBy(g=>g.All(x=>x.DoneAt.HasValue))
                .ThenBy(g=>g.Where(x=>!x.DoneAt.HasValue).Select(Deadline).DefaultIfEmpty(DateTime.MaxValue).Min())
                .ThenBy(g=>g.Key,StringComparer.CurrentCultureIgnoreCase).ToList();
            int idx=0;
            Action more=null;
            more=()=>{
                int end=Math.Min(idx+24,projects.Count);
                for(;idx<end;idx++){
                    var group=projects[idx];
                    string name=group.Key;
                    var whole=all[name].ToList();
                    int count=whole.Count(x=>!x.Cancelled);
                    int done=whole.Count(x=>x.DoneAt.HasValue&&!x.Cancelled);
                    int percentage=Workflow.Percent(whole);
                    var header=new DockPanel{LastChildFill=true};
                    Add(rows,new Border{Background=Color("#F4F6FA"),Padding=new Thickness(7,7,10,7),
                        CornerRadius=new CornerRadius(8),Child=header},idx==0?0:8);
                    if(!organizing){
                        var time=Btn("时间线",()=>Timeline(whole,name==""?"未分组":name),"Plain");
                        time.Padding=new Thickness(7,6,7,6);time.FontSize=12;time.Foreground=Color(Accent);
                        Docked(header,time,Dock.Right);
                        if(name!=""){
                            var newTask=Btn("＋ 子任务",()=>Edit(null,name));
                            newTask.Padding=new Thickness(8,6,8,6);newTask.FontSize=12;
                            Docked(header,newTask,Dock.Right).Margin=new Thickness(4,0,0,0);
                        }
                    }else{
                        var ids=group.Select(x=>x.Id).ToArray();
                        var pick=Btn("全选 / 取消",()=>{
                            if(ids.All(id=>selected.Contains(id)))selected.ExceptWith(ids);else selected.UnionWith(ids);
                            Refresh();
                        });
                        Docked(header,pick,Dock.Right);
                    }
                    var stats=Docked(header,new StackPanel{Width=108,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,12,0)},Dock.Right);
                    var ratio=Add(stats,new DockPanel());
                    Docked(ratio,Txt(count==0?"—":percentage+"%",12,Accent,true),Dock.Right);
                    ratio.Children.Add(Txt(done+" / "+count,12,Muted));
                    Add(stats,new Border{Height=5,CornerRadius=new CornerRadius(2.5),Background=Color("#DFE6F1"),
                        Child=new Border{Width=percentage*1.08,HorizontalAlignment=HorizontalAlignment.Left,
                            Background=Color("#245DF5"),CornerRadius=new CornerRadius(2.5)}},4);
                    var children=Add(rows,new StackPanel());
                    bool populated=false;
                    var label=new DockPanel();
                    var arrow=Docked(label,Icon("\uE70D",Accent,12),Dock.Left);
                    arrow.Margin=new Thickness(0,0,9,0);
                    var heading=Txt(name==""?"未分组":name,15,Ink,true);
                    heading.TextWrapping=TextWrapping.NoWrap;heading.TextTrimming=TextTrimming.CharacterEllipsis;
                    label.Children.Add(heading);
                    Action display=()=>{
                        bool hide=collapsed.Contains(name);
                        arrow.Text=hide?"\uE76C":"\uE70D";
                        children.Visibility=hide?Visibility.Collapsed:Visibility.Visible;
                        if(!hide&&!populated){
                            DrawTasks(children,group.OrderBy(x=>x.DoneAt.HasValue).ThenBy(Deadline).ToList());
                            populated=true;
                        }
                    };
                    var toggle=Btn("",()=>{if(!collapsed.Remove(name))collapsed.Add(name);display();},"Plain");
                    toggle.Padding=new Thickness(7,7,4,7);toggle.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                    toggle.Content=label;toggle.ToolTip=(name==""?"未分组":name)+"  ·  展开或收起";
                    header.Children.Add(toggle);
                    display();
                }
                if(idx<projects.Count){
                    Button b=null;
                    b=Btn("加载更多项目",()=>{rows.Children.Remove(b);more();},"Plain");
                    rows.Children.Add(b);
                }
            };
            more();
        }
        static IEnumerable<ProgressNote> HistoryOf(Entry e)
        {
            yield return new ProgressNote{At=e.Created,Text="创建任务"};
            if(e.History!=null)foreach(var h in e.History)yield return h;
            if(e.DoneAt.HasValue&&(e.History==null||e.History.Count==0))
                yield return new ProgressNote{At=e.DoneAt.Value,Text=e.Cancelled?"已取消":"已完成"};
        }
        Dialog HistoryDialog(List<Entry> entries,string label)
        {
            var u=Make("进展时间线",label,558,650);
            var events=entries.SelectMany(e=>HistoryOf(e).Select(note=>new{e.Title,note.At,note.Text}))
                .OrderByDescending(x=>x.At).ToList();
            int from=0;
            Action append=null;
            append=()=>{
                var to=Math.Min(from+50,events.Count);
                for(;from<to;from++){
                    var record=events[from];
                    var card=Box(u.Content,6);
                    Add(card,Txt(record.At.ToString("yyyy/MM/dd   HH:mm"),12,Accent));
                    if(entries.Count>1)Add(card,Txt(record.Title,14,Ink,true),5);
                    Add(card,Txt(record.Text,13,Muted),4).LineHeight=20;
                }
                if(from<events.Count){
                    Button next=null;
                    next=Btn("更早的记录",()=>{u.Content.Children.Remove(next);append();},"Plain");
                    u.Content.Children.Add(next);
                }
            };
            append();
            u.Action("关闭",()=>u.Win.Close(),true);
            return u;
        }
        void Timeline(List<Entry> entries,string label){ Show(HistoryDialog(entries,label)); }
    }
}
