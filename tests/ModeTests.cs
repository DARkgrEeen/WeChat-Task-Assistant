using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        static IEnumerable<T> Controls<T>(DependencyObject root) where T:FrameworkElement
        {
            if(root is T element)yield return element;
            foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach(var nested in Controls<T>(child))yield return nested;
        }
        void ProbeModes(bool preview)
        {
            // No real registration, login, or network calls in UI tests.
            Ensure(CodexClient.ParseStatus(0,"","Logged in using ChatGPT\r\n")==CodexClient.State.Ready &&
                CodexClient.ParseStatus(1,"Not logged in","")==CodexClient.State.SignedOut &&
                CodexClient.ParseStatus(0,"","API key configured - mock")==CodexClient.State.Other,"login methods");
            foreach(string status in new[]{"Error checking login status (mock)","Logged in using ChatGPT\nNot logged in"}){
                try { CodexClient.ParseStatus(1,"",status);throw new Exception("Ambiguous login status"); }
                catch(InvalidOperationException e){Ensure(!e.Message.Contains("mock"),"provider diagnostics displayed");}
            }
            entered=true;
            var calls=new List<bool>();
            var state=CodexClient.State.Missing;
            checkLogin=(login,token)=>{calls.Add(login);return Task.FromResult(state);};
            void Click(string id) { StartItem<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
            ChooseMode();
            welcome.FontAndColor(Home);
            Layout(welcome,984,645,"Welcome",preview);
            Layout(welcome,745,485,"CompactWelcome",preview);
            Ensure(choosing && !useCodex && Home.Content==welcome && calls.Count==0,"choice must be offline");
            Click("Local");
            Ensure(!choosing && !useCodex && !autoSend && Home.Content==Body && calls.Count==0,"direct local entry");
            Get<Button>("Mode").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("Codex");
            Ensure(choosing && StartItem<Border>("Login").Visibility==Visibility.Visible &&
                loginState==CodexClient.State.Missing && !StartItem<CheckBox>("Auto").IsEnabled,"missing Codex");
            Click("Back");
            Ensure(choosing && loginState==null && StartItem<StackPanel>("Choices").Visibility==Visibility.Visible,"back");
            state=CodexClient.State.Other;
            Click("Codex");
            Ensure(!StartItem<CheckBox>("Auto").IsEnabled && !calls.Any(c=>c),"no automatic login");
            state=CodexClient.State.SignedOut;
            Click("Retry");
            EnterMode(true);
            Ensure(choosing && !useCodex && loginState==CodexClient.State.SignedOut,"login gate");
            state=CodexClient.State.Ready;
            Click("Connect");
            Ensure(choosing && loginState==CodexClient.State.Ready && calls.Count(c=>c)==1,"confirm after browser");
            welcome.FontAndColor(Home);
            Layout(welcome,984,645,"Login",preview);
            Layout(welcome,745,485,"CompactLogin",preview);
            Click("Connect");
            Ensure(!choosing && useCodex && !autoSend && Home.Content==Body,"preview by default");
            Layout(Body,745,485,"CompactCodex",preview);

            var at=new DateTime(2026,12,16,10,0,0);
            var lines=Examples().Take(3).ToList();
            List<ChatLine> chosen=null;
            bool sent=false;
            var dialog=PreviewDialog(lines,at,(pick,ai)=>{chosen=pick;sent=ai;});
            var panel=(DockPanel)dialog.Win.Content;
            panel.FontAndColor(Home);
            Layout(panel,584,675,"SendPreview",preview);
            var boxes=Controls<CheckBox>(dialog.Content).ToList();
            var text=Controls<TextBox>(dialog.Content).ToList();
            Ensure(boxes.Count==4 && text.Count==6,"selection layout");
            foreach(var box in boxes)box.IsChecked=false;
            Press(dialog.Actions,"发送并整理");
            Ensure(chosen==null,"empty input should not submit");
            boxes[1].IsChecked=true;
            text[0].Text="同事";
            text[1].Text="请核对报价。";
            Press(dialog.Actions,"发送并整理");
            var prompt=AiTasks.Prompt(chosen,at);
            Ensure(sent && chosen.Count==1 && prompt.Contains("同事") && prompt.Contains("请核对报价。") &&
                !prompt.Contains("王经理") && lines.All(x=>!prompt.Contains(x.Text)),"unselected and unedited text excluded");
            var local=PreviewDialog(lines,at,(pick,ai)=>{chosen=pick;sent=ai;});
            Press(local.Actions,"仅本次用本地模式");
            Ensure(!sent && LocalFallback(chosen,at).Count==2,"local processing before submission");
            chosen=null;
            var cancel=PreviewDialog(lines,at,(pick,ai)=>{chosen=pick;sent=ai;});
            Press(cancel.Actions,"取消");
            Ensure(chosen==null,"preview cancellation");
            var split=new List<Candidate>{
                new Candidate{Title="审核报价",Kind="todo",Source="报价取消了，会议照常。",Ai=true,Change="cancel",Update=true},
                new Candidate{Title="预订会议室",Kind="todo",Source="报价取消了，会议照常。",Ai=true,Change=""}
            };
            var drafts=CollectDrafts(split,items,at);
            Ensure(drafts.Count==2 && drafts[0].InboxChange=="cancel" && drafts[1].InboxChange=="","preserve AI split");
            ChooseMode();
            Click("Codex");
            StartItem<CheckBox>("Auto").IsChecked=true;
            Click("Connect");
            Ensure(useCodex && autoSend,"explicit direct send");
            ChooseMode();
            Click("Local");
            Ensure(!useCodex && !autoSend && items.Count==0 && !undo.Any(),"reset consent on local entry");
            checkLogin=CodexClient.StatusAsync;
            entered=false;
            Console.WriteLine("Mode choice, login, consent, edits, exclusions and fallback OK");
        }
    }
}
