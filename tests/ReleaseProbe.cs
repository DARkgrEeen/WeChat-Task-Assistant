#if RELEASE_PROBE
using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

internal static class ReleaseProbe
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;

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
                home.ShowActivated=false;home.Opacity=0;home.ShowInTaskbar=false;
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
                home.Hide();
                type.GetMethod("Quit",Flags).Invoke(board,null);
            }
            Console.WriteLine("Portable {0} startup, mode choice, hotkey, mail settings and shutdown OK",assembly.GetName().Version);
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
