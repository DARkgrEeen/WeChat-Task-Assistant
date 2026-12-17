#if RELEASE_PROBE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;

internal static class ReleaseProbe
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;

    static IEnumerable<T> Controls<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T)yield return (T)root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var found in Controls<T>(child))yield return found;
    }

    static void Press(Window window,string text)
    {
        var button=Controls<Button>(window).Single(b=>Equals(b.Content,text));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static void CheckImport(object board,Window home,string folder)
    {
        const string part="我来核对报价单，明天下午三点前发给小周。";
        var path=Path.Combine(folder,"合成纪要.md");
        File.WriteAllText(path,part+"\n- [ ] 周五前整理演示材料。");
        var app=Application.Current;
        var original=(Style)app.Resources[typeof(Window)];
        var hidden=new Style(typeof(Window),original);
        hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
        hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
        hidden.Setters.Add(new Setter(Window.WindowStyleProperty,WindowStyle.None));
        hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0.0));
        var type=board.GetType();
        var button=(Button)((Grid)home.Content).FindName("ImportFile");
        var frame=new DispatcherFrame();
        var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(40) };
        var clock=Stopwatch.StartNew();
        bool preview=false,review=false;
        Exception failure=null;
        // The portable EXE uses ShowDialog and then resumes on the WPF dispatcher.
        // Drive only this process's synthetic local import. Never open the picker.
        timer.Tick+=delegate {
            var w=app.Windows.OfType<Window>().LastOrDefault(x=>x!=home && x.IsVisible);
            try {
                if(clock.Elapsed.TotalSeconds>15)throw new TimeoutException("Portable file import timed out");
                if(w==null) {
                    if(button.IsEnabled)frame.Continue=false;
                    return;
                }
                if(w.ShowActivated || w.ShowInTaskbar || w.Opacity!=0)
                    throw new Exception("Import probe window style mismatch");
                if(w.Title.Contains("读取文件") || w.Title.Contains("正在保存附件"))return;
                if(!preview && w.Title.Contains("从文件提取任务")) {
                    var editor=Controls<TextBox>(w).Single();
                    if(!editor.Text.StartsWith(part) || !editor.Text.Contains("演示材料"))
                        throw new Exception("Document preview mismatch");
                    editor.Select(0,part.Length);
                    Press(w,"本地提取选区");
                    preview=true;
                } else if(preview && !review && w.Title.Contains("文件提取") && w.Title.Contains("核对 1 项任务")) {
                    if(!Controls<TextBlock>(w).Any(t=>t.Text.Contains("报价")) ||
                        Controls<TextBlock>(w).Any(t=>t.Text.Contains("演示材料")))
                        throw new Exception("Review did not respect the selected text");
                    Press(w,"放弃");
                    review=true;
                } else throw new Exception("Unexpected import dialog: "+w.Title);
            } catch(Exception ex) {
                failure=ex;
                if(w!=null)w.Close();
                frame.Continue=false;
            }
        };
        try {
            if(button==null || !button.IsEnabled || (bool)type.GetField("useCodex",Flags).GetValue(board))
                throw new Exception("Local import unavailable");
            app.Resources[typeof(Window)]=hidden;
            timer.Start();
            home.Dispatcher.BeginInvoke(new Action(delegate {
                try { type.GetMethod("ImportFile",Flags).Invoke(board,new object[]{path}); }
                catch(Exception ex) { failure=ex;frame.Continue=false; }
            }));
            Dispatcher.PushFrame(frame);
            if(failure!=null)throw failure;
            var items=(System.Collections.ICollection)type.GetField("items",Flags).GetValue(board);
            if(!preview || !review || !button.IsEnabled || items.Count!=0 || Directory.GetFileSystemEntries(folder).Length!=2)
                throw new Exception("File preview, review or discard failed");
            CheckAttachmentCopies(board,folder,path);
            if(failure!=null)throw failure;
        } finally {
            timer.Stop();
            app.Resources[typeof(Window)]=original;
            File.Delete(path);
        }
    }

    static void CheckAttachmentCopies(object board,string folder,string source)
    {
        var type=board.GetType();
        var entry=type.Assembly.GetType("WeChatTaskAssistant.Entry");
        var links=entry.GetProperty("Attachments");
        string library=Path.Combine(folder,"附件");
        string expected=Path.Combine(library,Path.GetFileName(source));
        try {
            // First import a file, then reuse its saved path via a second task.
            foreach(string path in new[]{source,expected}){
                var task=Activator.CreateInstance(entry);
                entry.GetProperty("Title").SetValue(task,path==source?"整理会议纪要":"核对会议纪要");
                ((List<string>)links.GetValue(task)).Add(path);
                if(!(bool)type.GetMethod("Put",Flags).Invoke(board,new[]{task}))
                    throw new Exception("Portable attachment save failed");
            }
            var store=type.GetField("store",Flags).GetValue(board);
            var saved=(System.Collections.IList)store.GetType().GetMethod("Load").Invoke(store,null);
            if(saved.Count!=2 || Directory.GetFiles(library).Length!=1 ||
               !File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(expected)) ||
               saved.Cast<object>().Any(t=>((List<string>)links.GetValue(t)).Single()!=expected))
                throw new Exception("Portable attachments did not share one copy");
            Console.WriteLine("Portable attachment save and repeated reference OK");
        } finally {
            File.Delete(expected);
            if(Directory.Exists(library))Directory.Delete(library,false);
            File.Delete(Path.Combine(folder,"tasks.dat"));
            File.Delete(Path.Combine(folder,"tasks.bak"));
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        string folder=Path.Combine(Path.GetTempPath(),"wxtask-probe-"+Guid.NewGuid().ToString("N"));
        string hotkey=Path.Combine(folder,"hotkey.txt");
        Directory.CreateDirectory(folder);
        try {
            var assembly=Assembly.LoadFrom(args[0]);
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            using(var stream=assembly.GetManifestResourceStream("Theme.xaml"))
                app.Resources=(ResourceDictionary)XamlReader.Load(stream);
            File.WriteAllText(hotkey,"停用");
            var storage=Activator.CreateInstance(assembly.GetType("WeChatTaskAssistant.Storage"),folder);
            var type=assembly.GetType("WeChatTaskAssistant.Board");
            using(var board=(IDisposable)type.GetConstructors(Flags)[0].Invoke(new[]{storage})) {
                var home=(Window)type.GetField("Home",Flags).GetValue(board);
                home.ShowActivated=false;home.Opacity=0;home.ShowInTaskbar=false;home.WindowStyle=WindowStyle.None;
                app.MainWindow=home;
                type.GetMethod("Start",Flags).Invoke(board,null);
                home.UpdateLayout();
                var choices=(Grid)home.Content;
                if(choices.FindName("Codex")==null)throw new Exception("Codex choice missing");
                ((Button)choices.FindName("Local")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                home.UpdateLayout();
                var body=(Grid)home.Content;
                if(((TextBlock)body.FindName("Keycap")).Text!="停用" || ((Button)body.FindName("Demo")).ActualWidth<20)
                    throw new Exception("Hotkey or board layout mismatch");
                var dialog=type.GetMethod("MailDialog",Flags).Invoke(board,null);
                var mail=(Window)dialog.GetType().GetField("Win",Flags).GetValue(dialog);
                var stack=(StackPanel)dialog.GetType().GetField("Content",Flags).GetValue(dialog);
                if(!mail.Title.Contains("邮件提醒") || stack.Children.Count<5 || Directory.GetFiles(folder).Length!=1)
                    throw new Exception("Mail initialization failed");
                mail.Close();
                CheckImport(board,home,folder);
                home.Hide();
                type.GetMethod("Quit",Flags).Invoke(board,null);
            }
            Console.WriteLine("Portable {0} startup, mode choice, hotkey, mail settings, local file preview, review, discard and shutdown OK",assembly.GetName().Version);
            return 0;
        } catch(Exception e) {
            Console.Error.WriteLine(e);
            return 1;
        } finally {
            File.Delete(hotkey);
            Directory.Delete(folder,false);
        }
    }
}
#endif
