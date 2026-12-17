using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Globalization;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        readonly static CultureInfo Zh = CultureInfo.GetCultureInfo("zh-CN");
        static Brush Color(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze(); return b;
        }
        const string Ink="#172236", Accent="#245DF5", Muted="#607088", Red="#C6343D", Secondary="#475D7D";
        const string Line="#EAECEF";
        static TextBlock Txt(string t,double size=14,string color=Ink,bool bold=false)
        {
            return new TextBlock {Text=t, FontSize=size, Foreground=Color(color),
                FontWeight=bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment=VerticalAlignment.Center,
                TextWrapping=TextWrapping.Wrap};
        }
        static Button Btn(string label,Action click,string style=null)
        {
            var b=new Button {Content=label};
            if(style!=null) b.Style=(Style)Application.Current.FindResource(style);
            if(click!=null) b.Click+=(s,e)=>click();
            return b;
        }
        static T Add<T>(Panel p, T child,double top=0,double right=0) where T : FrameworkElement
        {
            child.Margin=new Thickness(0,top,right,0);
            p.Children.Add(child);return child;
        }
        static T Docked<T>(DockPanel panel,T child,Dock where) where T:FrameworkElement
        { DockPanel.SetDock(child,where); panel.Children.Add(child);return child; }
        static TextBlock Icon(string glyph,string color,double size=16)
        {var t=Txt(glyph,size,color);t.FontFamily=new FontFamily("Segoe MDL2 Assets");return t;}
        T Get<T>(string name) where T:FrameworkElement { return (T)Body.FindName(name); }

        static string Kind(string kind){return kind=="todo"?"我来做":kind=="follow"?"等我跟进":"待确认";}
        static string Hue(string kind){return kind=="check"?Muted:Accent;}
        static bool Late(Entry x) {
            return !x.DoneAt.HasValue && x.Due.HasValue && (x.Due.Value.TimeOfDay==TimeSpan.Zero?
                x.Due.Value.Date<DateTime.Today:x.Due.Value<DateTime.Now);
        }
        static DateTime Deadline(Entry x)
        {
            if(!x.Due.HasValue) return DateTime.MaxValue;
            var d=x.Due.Value;return d.TimeOfDay==TimeSpan.Zero?d.AddHours(23).AddMinutes(59):d;
        }
        static string When(DateTime? date)
        {
            if(!date.HasValue)return "未定期限";
            var d=date.Value;
            string day=d.Date==DateTime.Today?"今天":d.Date==DateTime.Today.AddDays(1)?"明天":
                d.Date==DateTime.Today.AddDays(-1)?"昨天":d.ToString(d.Year==DateTime.Today.Year?"M月d日":"yyyy年M月d日");
            return day+(d.TimeOfDay==TimeSpan.Zero?"":d.ToString(" HH:mm"));
        }
        static readonly string[] pages={"全部待办","我来做","等我跟进","待确认","已归档","今日到期","已逾期","项目进度","收集箱","防遗漏","联系人"};
        static readonly string[] icons={"\uE8FD","\uE77B","\uE823","\uE9CE","\uE73E","\uE787","\uE7BA","\uE838","\uE896","\uE7ED","\uE716"};
        int page;
        bool Filter(Entry x,int i)
        {
            if(i==8)return x.Inbox;
            if(x.Inbox)return false;
            if(i==7)return true;
            if(i==4) return x.DoneAt.HasValue;
            if(x.DoneAt.HasValue) return false;
            switch(i) {
                case 1:return x.Kind=="todo";
                case 2:return x.Kind=="follow";
                case 3:return x.Kind=="check";
                case 5:return x.Due?.Date==DateTime.Today;
                case 6:return Late(x);
                case 9:return Attention.Reason(x,DateTime.Now)!="";
                default:return true;
            }
        }
        internal void Navigate(int i)
        {
            if(i==8){organizing=false;selected.Clear();}
            page=i;
            Get<TextBox>("Query").Clear();Refresh();Get<ScrollViewer>("Scroller").ScrollToTop();
        }
        DateTime nextFlip=DateTime.MaxValue;
        int lastMinute;
        List<Entry> Filtered()
        {
            var q=Get<TextBox>("Query").Text.Trim();
            var list=items.Where(x=>Filter(x,page)&&
                ((x.Title+" "+x.Person+" "+x.Project).IndexOf(q,StringComparison.CurrentCultureIgnoreCase)>=0 ||
                 x.Attachments.Any(path=>System.IO.Path.GetFileName(path).IndexOf(q,StringComparison.CurrentCultureIgnoreCase)>=0)));
            if(page==8)return list.OrderBy(x=>x.Created).ToList();
            return (page==4?list.OrderByDescending(x=>x.DoneAt):list.OrderBy(Deadline).ThenByDescending(x=>x.Created)).ToList();
        }
        internal void Refresh()
        {
            lastMinute=DateTime.Now.Minute;
            nextFlip=items.Where(x=>!x.Inbox && !x.DoneAt.HasValue && x.Due>DateTime.Now)
                .Select(x=>x.Due.Value).DefaultIfEmpty(DateTime.MaxValue).Min();
            var nav=Get<StackPanel>("Nav");nav.Children.Clear();
            var sum=Get<StackPanel>("Summary");sum.Children.Clear();
            foreach(var i in new[]{0,8,9,1,2,3,7,10,4}){
                var active=page==i;
                var color=active?Accent:"#414F66";
                var row=new DockPanel();
                Docked(row,Icon(icons[i],color),Dock.Left).Margin=new Thickness(0,0,11,0);
                int count=i==7?Workflow.Projects(items).Length:i==10?Contacts.Count(items):items.Count(x=>Filter(x,i));
                Docked(row,Txt(count.ToString(),12,active||i==8 && count>0?Accent:Muted),Dock.Right);
                row.Children.Add(Txt(pages[i],14,color,active));
                if(i==1 || i==7) Add(nav,new Border{Height=1,Background=Color("#E2E6EC")},9).Margin=new Thickness(10,9,10,7);
                var b=Add(nav,Btn("",()=>Navigate(i),"Plain"),2);
                b.Padding=new Thickness(10,5,10,5);b.Content=row;
                b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                if(active)b.Background=Color("#E7EEFF");
            }
            foreach(var i in new[]{5,2,6}){
                int count=items.Count(x=>Filter(x,i));
                var b=Btn(pages[i]+"  "+count,()=>Navigate(page==i?0:i),"Plain");
                b.Margin=new Thickness(0,0,5,0);
                b.FontSize=13;b.Padding=new Thickness(6,5,6,5);
                b.Foreground=Color(i==6 && count>0?Red:page==i?Accent:Muted);
                if(page==i)b.Background=Color("#EFF4FF");
                sum.Children.Add(b);
            }
            var hot=labels[shortcut];
            Get<TextBlock>("Keycap").Text=hot;
            RefreshMode();
            Get<TextBlock>("QuickLabel").Visibility=hot.Length>9?Visibility.Collapsed:Visibility.Visible;
            Get<TextBlock>("KeyHelp").Text=!ocrReady?"中文识别不可用，查看设置":shortcut==Off?"在设置中启用快捷键":quickMode?"提取后放入收集箱":"提取后立即核对";
            Get<TextBlock>("Title").Text=pages[page];
            Get<TextBlock>("Date").Text=DateTime.Now.ToString("yyyy年M月d日  dddd",Zh);
            Get<Button>("Undo").IsEnabled=undo.Count>0;
            Get<Button>("Redo").IsEnabled=redo.Count>0;
            var q=Get<TextBox>("Query").Text.Trim();
            Get<TextBlock>("Placeholder").Visibility=q==""?Visibility.Visible:Visibility.Collapsed;
            var shown=Filtered();
            Get<Button>("Add").Visibility=page==8?Visibility.Collapsed:Visibility.Visible;
            var batch=Get<Button>("Batch");
            batch.Visibility=page==8?Visibility.Visible:Visibility.Collapsed;
            batch.Content=shown.Count>BatchSize?"核对前 "+BatchSize+" 项":"集中核对";
            batch.IsEnabled=shown.Count>0;
            Get<TextBlock>("ListCaption").Text=(page==7?Workflow.Projects(shown).Length+" 个项目   ·   ":
                page==10?Contacts.Count(shown)+" 位联系人   ·   ":"")+shown.Count+(page==8?" 条草稿":" 项任务");
            Get<TextBlock>("Status").Text=page==7?"进度不含已取消的任务":page==8?"核对后才会提醒":page==4?"按归档时间排序":
                page==9?"按截止时间排序":page==10?"只统计进行中的任务":"已设提醒 "+shown.Count(x=>x.Remind.HasValue)+" 项";
            Get<ScrollViewer>("Empty").Visibility=shown.Count==0?Visibility.Visible:Visibility.Collapsed;
            var sc=Get<ScrollViewer>("Scroller");sc.Visibility=shown.Count>0?Visibility.Visible:Visibility.Collapsed;
            Get<TextBlock>("EmptyHeader").Text=q!=""?"没有匹配的任务":page==0?"从聊天或文件提取任务":page==4?"还没有归档记录":
                page==7?"把相关任务放进同一个项目":page==8?"收集箱已清空":page==9?"暂时没有需要检查的任务":
                page==10?"暂无进行中的任务":"暂无"+pages[page]+"的任务";
            Get<TextBlock>("EmptyText").Text=q!=""?"试试其他关键词，或切换到全部待办。":page==0 && !ocrReady?"拖入 Office 文档或文本即可提取任务。\n微信、图片和 PDF 识别需要安装中文识别组件。":
                page==0 && items.Any(x=>x.Inbox)?"收集箱还有待核对的草稿。确认后，任务会出现在这里。":
                page==0 && shortcut!=Off?"把文件拖到这里预览，或在微信里按 "+hot+" 提取消息。\n"+
                (useCodex?(autoSend?"识别文字会直接发送给 Codex，可在设置里恢复预览。":"先选择并核对文字，再发送给 Codex 整理。"):
                quickMode?"微信草稿会放入收集箱，稍后可以集中核对。":"核对后保存，或直接新建一条任务。"):
                page==0?"把文件拖到这里预览，或在设置里启用微信提取快捷键。":
                page==4?"勾选任务后，可以在这里找回。":page==7?"新建任务时填写项目名，或用「批量整理」选择多条任务。":
                page==8?"开启左下角的「快速收集」，提取后就能继续阅读。":page==9?"临近截止、长期未跟进或缺少提醒的事项会出现在这里。":
                page==10?"任务按联系人分组，可统一称呼或整理沟通内容。":"可以切换清单，或手动新建任务。";
            var demo=Get<Button>("Demo");
            bool pending=items.Any(x=>x.Inbox);
            demo.Visibility=q==""&&page==0?Visibility.Visible:Visibility.Collapsed;
            demo.Content=pending?"打开收集箱":!ocrReady?"检查识别设置":shortcut==Off?"设置快捷键":"开始 1 分钟练习";
            if(q=="" && page==0 && pending){
                Get<TextBlock>("EmptyHeader").Text="还有 "+items.Count(x=>x.Inbox)+" 条草稿待核对";
                Get<TextBlock>("EmptyText").Text="打开收集箱，确认保存后才会收到提醒。";
            }
            Get<TextBlock>("DemoTip").Visibility=demo.Visibility==Visibility.Visible && !pending && ocrReady && shortcut!=Off?
                Visibility.Visible:Visibility.Collapsed;
            var rows=Get<StackPanel>("Rows");
            rows.Children.Clear();
            UpdateChoice();
            if(page==7){ShowProjects(rows,shown);return;}
            if(page==10){ShowContacts(rows,shown);return;}
            DrawTasks(rows,shown);
        }
        void DrawTasks(StackPanel rows,List<Entry> shown)
        {
            int offset=0;
            Action append=null;
            append=()=>{
                int end=Math.Min(shown.Count,offset+80);
                for(;offset<end;offset++)rows.Children.Add(Row(shown[offset]));
                if(offset<shown.Count) {
                    Button more=null;
                    more=Btn("加载更多  ·  剩余 "+(shown.Count-offset)+" 项",()=>{rows.Children.Remove(more);append();},"Plain");
                    rows.Children.Add(more);
                }
            };
            append();
        }
        FrameworkElement Row(Entry x)
        {
            if(x.Inbox)return InboxRow(x);
            bool done=x.DoneAt.HasValue;
            var row=new DockPanel{Margin=new Thickness(0,8,0,8)};
            var check=Btn("",()=>{var y=x.Copy();y.DoneAt=done?(DateTime?)null:DateTime.Now;y.Cancelled=false;
                if(done && y.Remind<=DateTime.Now)y.Remind=null; Put(y);},"Plain");
            check.Content=Icon(done?"\uE73D":"\uEA3A",done?Accent:"#8A99B0",18);
            check.Padding=new Thickness(8,10,8,10);check.VerticalAlignment=VerticalAlignment.Center;
            check.ToolTip=done?"重新打开":"标记完成";
            var select=new CheckBox{IsChecked=selected.Contains(x.Id),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,10,0),ToolTip="选择任务"};
            if(organizing) {
                Docked(row,select,Dock.Left);
                select.Click+=(s,e)=>Toggle(x,select.IsChecked==true);
            }else Docked(row,check,Dock.Left);
            if(!organizing && !done && x.Kind=="follow"){
                var follow=Docked(row,Btn("跟进",()=>FollowUp(x)),Dock.Right);
                follow.VerticalAlignment=VerticalAlignment.Center;follow.FontSize=13;
                follow.Padding=new Thickness(10,5,10,5);follow.Margin=new Thickness(9,0,5,0);
                follow.Foreground=Color(Accent);follow.ToolTip=FollowHistory(x);
            }
            if(!organizing && x.Attachments.Count>0){
                var files=Docked(row,Btn("",()=>ManageAttachments(x),"Plain"),Dock.Right);
                files.VerticalAlignment=VerticalAlignment.Center;
                files.Padding=new Thickness(7,6,7,6);
                files.Margin=new Thickness(4,0,0,0);
                var label=new StackPanel{Orientation=Orientation.Horizontal};
                Add(label,Icon("\uE723",Accent,15),0,4);
                Add(label,Txt(x.Attachments.Count.ToString(),12,Accent,true));
                files.Content=label;
                files.ToolTip="管理附件\n"+string.Join("\n",x.Attachments.Select(System.IO.Path.GetFileName));
                System.Windows.Automation.AutomationProperties.SetName(files,"管理附件，共 "+x.Attachments.Count+" 个");
            }
            var edit=Btn("",()=>{if(!organizing)Edit(x);else {select.IsChecked=select.IsChecked!=true;Toggle(x,select.IsChecked==true);}},"Plain");
            edit.Padding=new Thickness(6,4,6,4);
            edit.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            var details=new DockPanel();
            var dates=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,0,0)};
            Add(dates,Txt(done?(x.Cancelled?"已取消  ":"已完成  ")+When(x.DoneAt):(Late(x)?"已逾期  ":"")+When(x.Due),13,Late(x)?Red:Muted)).HorizontalAlignment=HorizontalAlignment.Right;
            if(!done && x.Remind.HasValue)Add(dates,Txt("提醒  "+When(x.Remind),12,Muted),4).HorizontalAlignment=HorizontalAlignment.Right;
            Docked(details,dates,Dock.Right);
            var desc=new StackPanel();
            var title=Add(desc,Txt(x.Title,15,done?Muted:Ink,true));title.MaxHeight=64;title.TextTrimming=TextTrimming.CharacterEllipsis;
            if(done)title.TextDecorations=TextDecorations.Strikethrough;
            var info=Add(desc,Txt(Kind(x.Kind)+(string.IsNullOrWhiteSpace(x.Person)?"":"   ·   "+x.Person)+(page==7||string.IsNullOrWhiteSpace(x.Project)?"":"   /   "+x.Project),12,Muted),5);
            info.TextWrapping=TextWrapping.NoWrap;info.TextTrimming=TextTrimming.CharacterEllipsis;
            if(page==9)Add(desc,Txt(Attention.Reason(x,DateTime.Now),12,Late(x)?Red:Accent),5);
            else if(page==2 && x.LastFollow.HasValue)Add(desc,Txt(FollowHistory(x),12,Muted),5);
            details.Children.Add(desc);edit.Content=details;edit.ToolTip=organizing?"选择任务":"编辑任务或查看进展";
            row.Children.Add(edit);
            return new Border{BorderThickness=new Thickness(0,0,0,1),BorderBrush=Color(Line),Child=row};
        }
    }
}
