using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows.Interop;

namespace WeChatTaskAssistant
{
    internal static class Verify
    {
        static void Require(bool ok,string message){if(!ok) throw new Exception(message);}
        public static int Run(string[] args)
        {
            bool preview=args.Contains("--preview");
            if(!preview)
            {
                ExtractionTests.Run();Console.WriteLine("Extraction OK");
                DocumentFileTests.Run();Console.WriteLine("File reading, encodings, CSV and input limits OK");
                DocumentTasksTests.Run();Console.WriteLine("Document task rules, tables and checklists OK");
                OfficeTextTests.Run();Console.WriteLine("Word, PowerPoint and Excel OK");
                FileOcrTests.Run();Console.WriteLine("Local PDF and image OCR OK");
                AiTasksTests.Run();Console.WriteLine("AI schema, grounding and validation OK");
                AiOptionsTests.Run();CodexClientTests.Run();Console.WriteLine("Model preferences, catalog and arguments OK");
                MatchingTests.Run();Console.WriteLine("Matching OK");
                HotkeysTests.Run();Console.WriteLine("Hotkeys OK");
                ContactsTests.Run(); Console.WriteLine("Contacts OK");
                FollowTests.Run(); Console.WriteLine("Follow-up OK");
                MailProfileTests.Run(); Console.WriteLine("Encrypted mail profile OK");
                MailTransportTests.Run(); Console.WriteLine("SMTP tests OK");
                ReminderMailTests.Run(); Console.WriteLine("Mail scheduling, privacy and suppression OK");
                Board.FlowTests();Console.WriteLine("Project, history and review decisions OK");
                StorageTests.Run();Console.WriteLine("Storage OK");
                AttachmentLibraryTests.Run();Console.WriteLine("Attachment copy, deduplication, migration and rollback OK");
                TransferTests.Run();Console.WriteLine("Transfer OK");
                ScreenMatchTests.Run();Console.WriteLine("Window frame alignment and overlay masking OK");
                Console.WriteLine(Capture.LanguageStatus());CaptureTests.Run();Console.WriteLine("OCR OK");
                using(var empty=new System.Drawing.Region(new System.Drawing.Rectangle(-120,40,240,200)))
                using(var transform=new System.Drawing.Drawing2D.Matrix()){
                    empty.Exclude(new System.Drawing.Rectangle(-1920,0,1920,1080));
                    empty.Exclude(new System.Drawing.Rectangle(0,0,1920,1080));
                    Require(empty.GetRegionScans(transform).Length==0,"cross-monitor coverage");
                }
            }
            string temp=Path.Combine(Path.GetTempPath(),"Wxtask.UI."+Guid.NewGuid().ToString("N"));
            try { using(var board=new Board(new Storage(temp))){ board.Probe(preview); } }
            finally {
                if(Directory.Exists(temp)){
                    foreach(var f in new[]{"tasks.dat","tasks.bak","hotkey.txt","quick-mode"}) File.Delete(Path.Combine(temp,f));
                    Directory.Delete(temp);
                }
            }
            var now=DateTime.Today.AddHours(11);
            var all=new List<Entry> {
                new Entry{Title="核对",Remind=now.AddSeconds(-1)},
                new Entry{Title="完成",Remind=now.AddSeconds(-1),DoneAt=now},
                new Entry{Title="稍后",Remind=now.AddMinutes(10)},
                new Entry{Title="无需提醒"}
            };
            Require(Board.Alerts(all,now).Single().Title=="核对","unexpected reminder");
            Require(Board.Merge(all,all.Select(x=>x.Copy()).ToList()).Count==4,"import must not duplicate");
            Require(Board.AlertTime(now.AddHours(1),now)==now.AddMinutes(45),"lead time");
            Require(Board.AlertTime(now.Date.AddDays(1),now)==now.Date.AddDays(1).AddHours(9),"day-only reminder");
            Console.WriteLine("WPF, filters, deduplication and reminder schedule OK");
            return 0;
        }
    }
    internal partial class Board
    {
        void Layout(FrameworkElement element,int width,int height,string name,bool preview)
        {
            var size=new Size(width,height);
            element.Width=width-element.Margin.Left-element.Margin.Right;
            element.Height=height-element.Margin.Top-element.Margin.Bottom;
            element.Measure(size);element.Arrange(new Rect(size));element.UpdateLayout();
            Ensure(Math.Abs(element.ActualWidth-element.Width)<2 && Math.Abs(element.ActualHeight-element.Height)<2,
                "Unexpected layout bounds for "+name+" "+element.RenderSize);
            if(!preview) return;
            var rendered=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            var visual=new DrawingVisual();
            using(var context=visual.RenderOpen()){
                context.DrawRectangle(Brushes.White,null,new Rect(size));
                context.DrawRectangle(new VisualBrush(element){ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=new Rect(size)},null,new Rect(size));
            }
            rendered.Render(visual);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(rendered));
            using(var file=File.Create(Path.Combine("build",name+".png")))png.Save(file);
        }
        internal void Probe(bool preview)
        {
            if(!preview) {
                hwnd=new WindowInteropHelper(Home).EnsureHandle();
                HwndSource.FromHwnd(hwnd).AddHook(Message);
                if(!RegisterHotKey(hwnd,0x5a0,0x4007,0x87))
                    throw new Exception("Windows hotkey registration failed");
                if(!UnregisterHotKey(hwnd,0x5a0))throw new Exception("Windows hotkey release failed");
                Console.WriteLine("Hidden native window & hotkey lifetime OK");
            }
            shortcut=0;
            Body.FontAndColor(Home);
            Refresh();
            ProbeModes(preview);
            ProbeAiSettings(preview);
            ProbeFiles(preview);
            ProbeMail(preview);
            Layout(Body,984,645,"Home",preview);
            var guide=GuideDialog();
            var panel=(DockPanel)guide.Win.Content;
            panel.FontAndColor(Home);
            Layout(panel,539,501,"Guide",preview);
            Press(guide.Actions,"提取示例");
            Layout(panel,539,525,"GuideTasks",preview);
            Press(guide.Actions,"练习跟进");
            Press(guide.Content,"1 小时后");
            Layout(panel,539,515,"GuideFollow",preview);
            Press(guide.Actions,"模拟记录催办");
            Layout(panel,539,526,"GuideDone",preview);
            Press(guide.Actions,"上一步");
            Press(guide.Actions,"跳过引导");
            Ensure(items.Count==0 && !undo.Any() && !Directory.EnumerateFiles(store.Folder).Any(),"guide wrote data");
            Console.WriteLine("Practice tour, history and storage isolation OK");
            var demo=Demo();
            if(demo.Count!=2)throw new Exception("demo");
            foreach(var c in demo)Console.WriteLine(c.Kind+" "+c.Title+" "+c.Person+" "+When(c.Due));
            var dialog=ReviewWindow(demo,true);
            var dp=(DockPanel)dialog.Win.Content;
            dp.FontAndColor(Home);
            Layout(dp,590,652,"Review",preview);
            if(!Save(demo.Select(c=>Draft(c)).ToList()))throw new Exception("storing");
            // Simulate links saved by 2.6 without opening the example paths.
            items.Add(new Entry{Title="整理产品发布会的议程",Person="市场组",Kind="check",
                Attachments={@"D:\示例资料\发布会议程.docx",@"D:\示例资料\会场示意图.psd"}});
            store.Save(items);
            Refresh();
            Layout(Body,984,645,"Tasks",preview);
            ProbeAttachments(preview);
            ProbeAttachmentSettings(preview);
            Navigate(2);
            if(Get<StackPanel>("Rows").Children.Count!=1)throw new Exception("filter");
            Get<TextBox>("Query").Text="12345";
            if(Get<StackPanel>("Rows").Children.Count!=0)throw new Exception("search");
            Navigate(0);
            Layout(Body,745,485,"Compact",preview);
            var entry=items[0].Copy();entry.DoneAt=DateTime.Now;
            if(!Put(entry) || store.Load().Count(x=>x.DoneAt.HasValue)!=1)throw new Exception("complete");
            var edit=Make("编辑任务",null,525,770);
            FillEditor(edit,items[0],true,x=>false);
            var ep=(DockPanel)edit.Win.Content;
            ep.FontAndColor(Home);
            Layout(ep,508,725,"Edit",preview);
            Layout(ep,462,455,"EditCompact",preview);
            ProbeProjects(preview);
            ProbeInbox(preview);
            if(!preview){
                for(int i=0;i<25;i++)store.Save(items);
                string[] paths=Directory.GetFiles(store.Folder);
                if(paths.Length!=2 || paths.Any(x=>!x.EndsWith("tasks.dat")&&!x.EndsWith("tasks.bak")))
                    throw new Exception("Unexpected persistent data");
                Console.WriteLine("Repeated save left only tasks.dat and tasks.bak");
                var imported=Enumerable.Range(1,190).Select(i=>new Entry{Title="样例"+i}).ToList();
                items=imported;Navigate(0);
                if(Get<StackPanel>("Rows").Children.Count!=81)throw new Exception("pagination");
                var more=(Button)Get<StackPanel>("Rows").Children[80];
                more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(Get<StackPanel>("Rows").Children.Count!=161)throw new Exception("more items");
            }
            shortcut=Off;
        }
    }
    internal static class LayoutStyle
    {
        public static void FontAndColor(this FrameworkElement el,Window window)
        {
            TextBlock.SetFontFamily(el,new FontFamily("Microsoft YaHei UI"));
            TextBlock.SetFontSize(el,14);
            TextBlock.SetForeground(el,(Brush)Application.Current.FindResource("Ink"));
            el.UseLayoutRounding=true;
        }
    }
}
