using System;
using System.Windows;
using System.Windows.Markup;
using System.Reflection;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Forms = System.Windows.Forms;
using System.Security.Principal;

[assembly: AssemblyTitle("微信任务助手")]
[assembly: AssemblyDescription("本地识别与任务跟进")]
[assembly: AssemblyVersion("2.7.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace WeChatTaskAssistant
{
    internal static class Program
    {
        public static T Load<T>(string name)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                return (T)XamlReader.Load(stream);
        }

        [STAThread]
        static int Main(string[] args)
        {
            try {
#if TESTS
                if(args.Contains("--window-test")) return WindowCaptureProbe.Run();
                if(args.Contains("--ai-test")) return AiIntegrationTests.Live();
#endif
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources = Load<ResourceDictionary>("Theme.xaml");
#if TESTS
                return Verify.Run(args);
#else
                var key = @"Local\Shishi-Desktop-" + WindowsIdentity.GetCurrent().User.Value;
                bool first;
                using(var start = new EventWaitHandle(false, EventResetMode.AutoReset,key,out first))
                {
                    if (!first) { start.Set(); return 0; }
                    var board = new Board(new Storage());
                    app.MainWindow = board.Home;
                    var reopen = ThreadPool.RegisterWaitForSingleObject(start,
                        (o,b) => app.Dispatcher.BeginInvoke(new Action(board.Open)), null,-1,false);
                    app.Exit += (s,e) => { reopen.Unregister(null); board.Dispose(); };
                    board.Start();
                    return app.Run();
                }
#endif
            } catch (Exception e) {
#if TESTS
                Console.Error.WriteLine(e.ToString());
#else
                MessageBox.Show("微信任务助手未能正常运行。\n\n" + e.GetBaseException().Message,
                    "微信任务助手",MessageBoxButton.OK,MessageBoxImage.Warning);
#endif
                return 1;
            }
        }
    }

    internal partial class Board : IDisposable
    {
        [DllImport("user32.dll", SetLastError=true)]
        static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint key);
        [DllImport("user32.dll", SetLastError=true)]
        static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        internal readonly Window Home;
        internal readonly Grid Body;
        readonly Storage store;
        readonly AttachmentLibrary attachments;
        string AttachmentDirectory => attachments.DirectoryPath;
        string DefaultAttachmentDirectory => attachments.DefaultDirectory;
        readonly ReminderMail mail;
        bool editingMail;
        internal List<Entry> items;
        readonly string[] labels = { "F8", "F9", "Ctrl+Alt+T", "Ctrl+Alt+Q", "停用", "" };
        const int Off = 4;
        int shortcut = Off;
        HotkeyRegistration registered;
        Action recordExisting;
        IntPtr hwnd;
        bool ocrReady=true;
        Forms.NotifyIcon tray;
        System.Drawing.Icon ico;
        readonly DispatcherTimer pulse = new DispatcherTimer { Interval=TimeSpan.FromSeconds(15) };
        DateTime lastDay = DateTime.Today;
        bool busy, exiting, hiddenNotice;
        int dialogs;
        string HotkeyFile { get { return Path.Combine(store.Folder, "hotkey.txt"); } }

        internal Board(Storage storage)
        {
            store = storage;
            items = store.Load();
            attachments = new AttachmentLibrary(store);
            try{ai=AiOptions.Load(store.Folder);}
            catch(InvalidDataException){aiSettingsDamaged=true;}
            mail = new ReminderMail(store.Folder, message=>{
                if(tray==null || exiting)return;
                inboxNotice=false;
                tray.ShowBalloonTip(5000,"微信任务助手 · 请检查邮件提醒",message,Forms.ToolTipIcon.Warning);
            });
            var work = SystemParameters.WorkArea;
            Home = new Window { Title = "微信任务助手  ·  工作清单", Width=Math.Min(work.Width,1000), Height=Math.Min(work.Height,700),
                MinWidth=Math.Min(work.Width,760), MinHeight=Math.Min(work.Height,530), WindowStartupLocation=WindowStartupLocation.CenterScreen };
            Body = Program.Load<Grid>("Home.xaml");
            Home.Content = Body;
            WireInbox();
            WireFiles();
            Get<Button>("Mode").Click += (s,e) => { if(analysisRequest!=null)CancelAnalysis();else ChooseMode(); };
            Get<Button>("Add").Click += (s,e) => Edit(null);
            Get<Button>("Guide").Click += (s,e) => Guide();
            Get<Button>("Demo").Click += (s,e) => {
                if(items.Any(x=>x.Inbox)) Navigate(8);
                else if(!ocrReady || shortcut==Off)Settings();
                else Guide();
            };
            Get<Button>("Settings").Click += (s,e) => Settings();
            Get<TextBox>("Query").TextChanged += (s,e) => Refresh();
            Home.Closing += (s,e) => {
                if (exiting) return;
                e.Cancel = true;
                if(choosing) {
                    CancelLogin();
                    if(!entered) Home.Dispatcher.BeginInvoke(new Action(Quit));
                    else ShowBoard();
                    return;
                }
                Home.Hide();
                if(!hiddenNotice && tray != null) {
                    inboxNotice=false;
                    tray.ShowBalloonTip(3200,"微信任务助手仍在运行","双击托盘图标打开清单，右键可退出。",Forms.ToolTipIcon.Info);
                    hiddenNotice=true;
                }
            };
            Home.IsVisibleChanged += (s,e)=> { if(Home.IsVisible) Refresh(); };
            WireProjects();
        }

        internal void Start()
        {
            ico = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("微信任务助手  " + Assembly.GetExecutingAssembly().GetName().Version.ToString(3)).Enabled=false;
            menu.Items.Add("打开微信任务助手",null,(s,e)=>Open());
            menu.Items.Add("新建任务",null,(s,e)=>{Open();if(!choosing && !busy && dialogs==0)Edit(null);});
            menu.Items.Add("从文件提取",null,(s,e)=>{Open();ImportFile(null);});
            menu.Items.Add("使用与设置",null,(s,e)=>{Open();if(!choosing && !busy && dialogs==0)Settings();});
            menu.Items.Add("切换整理模式",null,(s,e)=>{Open();if(!choosing && !busy && dialogs==0)ChooseMode();});
            menu.Items.Add("取消本次 AI 整理",null,(s,e)=>CancelAnalysis());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出微信任务助手",null,(s,e)=>Quit());
            tray = new Forms.NotifyIcon { Text="微信任务助手 · 工作清单", Icon=ico, ContextMenuStrip=menu, Visible=true };
            tray.DoubleClick += (s,e)=> Open();
            tray.BalloonTipClicked += (s,e)=>{Open();if(dialogs==0 && inboxNotice)Navigate(8);};
            hwnd = new WindowInteropHelper(Home).EnsureHandle();
            HwndSource.FromHwnd(hwnd).AddHook(Message);
            ocrReady=Capture.LanguageStatus().Contains("可用");
            ChooseMode();
            Open();
            pulse.Tick += (s,e)=>Tick();
            pulse.Start();
        }
        IntPtr Message(IntPtr window,int msg,IntPtr wp,IntPtr lp,ref bool handled)
        {
            if (msg==0x312 && registered!=null && registered.Id!=0 && wp.ToInt32()==registered.Id) {
                handled=true;
                if (choosing) Open();
                else if (recordExisting!=null) recordExisting();
                else if(!busy && dialogs==0 && !exiting) Collect();
                else if(dialogs>0) Open();
                else if(analysisRequest!=null) ShowAnalysisStatus();
            }
            return IntPtr.Zero;
        }
        async void Collect()
        {
            busy=true;
            try {
                var time=DateTime.Now;
                tray.Text="微信任务助手 · 正在本机识别";
                var lines=await Capture.ReadForegroundAsync(useCodex);
                if(exiting) return;
                List<ChatLine> ignored=null;
                var found=useCodex ? await AnalyzeAsync(lines,time,value=>ignored=value) : Extractor.Extract(lines,time);
                if(found==null) return;
                if(exiting) return;
                if(found.Count==0) {
                    Say("读到了文字，但没能确定待办或跟进事项。没有保存截图或新建任务。\n\n请让任务和上下文同时出现在屏幕上，再按一次快捷键。","没有识别到任务");
                    return;
                }
                if(quickMode) Queue(found,time);
                else Review(found,false,ignored);
            } catch(OperationCanceledException) { }
              catch(InvalidOperationException e) { if(!exiting) Say(e.Message,"这次未能提取"); }
              catch(Exception) { if(!exiting) Say("这次识别未完成。请确认聊天窗口完整可见，或到「使用与设置」检查中文识别组件。","这次未能提取"); }
            finally {busy=false; if(!exiting){tray.Text="微信任务助手 · 工作清单";RefreshMode();}}
        }

        public void Open()
        {
            if(exiting) return;
            var top=Application.Current.Windows.OfType<Window>().LastOrDefault(w=>w.IsVisible && w!=Home);
            if(top!=null) { top.Activate();return; }
            if(!Home.IsVisible) Home.Show();
            if(Home.WindowState==WindowState.Minimized) Home.WindowState=WindowState.Normal;
            Home.Activate();
        }
        async void Quit()
        {
            if(exiting)return;
            if(dialogs>0){Open();return;}
            exiting=true;
            CancelLogin(); CancelAnalysis();
            mail.Dispose();
            pulse.Stop(); registered?.Dispose();
            await CodexClient.FinishAsync();
            Application.Current.Shutdown();
        }
        public void Dispose()
        {
            exiting=true; CancelLogin(); CancelAnalysis(); mail.Dispose(); pulse.Stop(); registered?.Dispose();
            if(tray!=null){ tray.Visible=false; tray.ContextMenuStrip?.Dispose(); tray.Dispose(); }
            ico?.Dispose();
        }

        internal static DateTime? AlertTime(DateTime? due,DateTime now)
        {
            if(!due.HasValue) return null;
            var d=due.Value;
            if(d.TimeOfDay==TimeSpan.Zero) d=d.Date.AddHours(9);
            else if(d.AddMinutes(-15)>now) d=d.AddMinutes(-15);
            return d>now ? (DateTime?)d : now.AddMinutes(1);
        }
        internal static List<Entry> Alerts(IEnumerable<Entry> data,DateTime now)
        { return data.Where(e=>!e.Inbox && !e.Cancelled && !e.DoneAt.HasValue && e.Remind<=now).OrderBy(e=>e.Remind).ToList(); }
        void Tick()
        {
            if(exiting || choosing || !entered) return;
            // A previous desktop reminder can still be open when the next mail is due.
            if(!editingMail && mail.Profile.Enabled)_=mail.CheckAsync(items,DateTime.Now);
            if(busy || dialogs>0) return;
            if(Home.IsVisible && (lastDay!=DateTime.Today || nextFlip<=DateTime.Now || lastMinute!=DateTime.Now.Minute)) Refresh();
            lastDay=DateTime.Today;
            var due=Alerts(items,DateTime.Now);
            if(due.Count==0) return;
            Reminders(due);
        }
        bool Save(List<Entry> next)
        {
            try {
                next=Workflow.Tracked(items,next);
                if(AttachmentLibrary.NeedsCopy(items,next)) next=SaveNewAttachments(next);
                else store.Save(next);
            }
            catch(Exception ex){Say("没有写入改动。"+ex.Message,"保存失败"); return false;}
            Remember(items);
            items=next;
            Refresh();
            return true;
        }
        bool Put(Entry entry)
        { return Save(items.Where(x=>x.Id!=entry.Id).Concat(new[]{entry}).ToList()); }
        static ChatLine[] Examples()
        {
            return new[]{
                new ChatLine{Mine=false,Speaker="王经理",Text="请你明天下午三点前把星河项目的合同发给我。"},
                new ChatLine{Mine=true,Speaker="我",Text="好的，我来处理。"},
                new ChatLine{Mine=true,Speaker="我",Text="小张，麻烦你明天下班前整理好星河项目的附件。"},
                new ChatLine{Mine=false,Speaker="小张",Text="好的。"}
            };
        }
        internal static List<Candidate> Demo() { return Extractor.Extract(Examples(), DateTime.Now); }
    }
}
