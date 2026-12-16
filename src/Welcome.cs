using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        bool choosing,entered,useCodex,autoSend;
        Grid welcome;
        CancellationTokenSource loginRequest;
        CodexClient.State? loginState;
        Func<bool,CancellationToken,Task<CodexClient.State>> checkLogin=CodexClient.StatusAsync;
        T StartItem<T>(string name) where T:FrameworkElement { return (T)welcome.FindName(name); }

        void CancelLogin()
        {
            var request=loginRequest;
            loginRequest=null;
            if(request!=null) request.Cancel();
        }
        void ChooseMode()
        {
            if(busy || dialogs>0 || exiting)return;
            CancelLogin();
            choosing=true;
            loginState=null;
            welcome=Program.Load<Grid>("Welcome.xaml");
            if(mail.Failed)StartItem<TextBlock>("StartNote").Text="邮件提醒需要检查   ·   请前往「使用与设置」查看";
            else if(mail.Profile.Enabled)StartItem<TextBlock>("StartNote").Text="两种模式共用本机任务清单   ·   已开启邮件提醒"+
                (mail.Profile.IncludeTitles?"（含任务标题）":"（隐藏任务标题）");
            Home.Title="微信任务助手  ·  选择模式";
            Home.Content=welcome;
            StartItem<Button>("Local").Click+=(s,e)=>EnterMode(false);
            StartItem<Button>("Codex").Click+=async(s,e)=>{
                StartItem<StackPanel>("Choices").Visibility=Visibility.Collapsed;
                StartItem<Border>("Login").Visibility=Visibility.Visible;
                Home.Title="微信任务助手  ·  登录 Codex";
                await CheckConnection(false);
            };
            StartItem<Button>("Back").Click+=(s,e)=>ChooseMode();
            StartItem<Button>("Retry").Click+=async(s,e)=>await CheckConnection(false);
            StartItem<Button>("Connect").Click+=async(s,e)=>{
                if(loginState==CodexClient.State.Ready)EnterMode(true);
                else if(loginState==CodexClient.State.SignedOut)await CheckConnection(true);
                else if(loginState==CodexClient.State.Missing) {
                    try{Process.Start(new ProcessStartInfo("https://developers.openai.com/codex/cli/"){UseShellExecute=true});}
                    catch{StartItem<TextBlock>("LoginHelp").Text="请从 OpenAI 官网安装 Codex，登录后再点「重新检测」。";}
                }else await CheckConnection(false);
            };
        }
        void SetLoginState(CodexClient.State? state,string error=null)
        {
            loginState=state;
            var action=StartItem<Button>("Connect");
            var status=StartItem<TextBlock>("Connection");
            var hint=StartItem<TextBlock>("LoginHelp");
            action.IsEnabled=true;
            StartItem<Button>("Retry").IsEnabled=true;
            StartItem<CheckBox>("Auto").IsEnabled=state==CodexClient.State.Ready;
            StartItem<CheckBox>("Auto").IsChecked=false;
            if(state==CodexClient.State.Ready) {
                status.Text="已检测到本机的 ChatGPT 登录";
                hint.Text="请确认当前 Codex 账号属于你。进入清单时不会发送任何聊天。";
                action.Content="确认使用 Codex";
            } else if(state==CodexClient.State.SignedOut) {
                status.Text="这台电脑尚未登录";
                hint.Text="在浏览器完成官方登录，再回到这里确认。也可以先登录 Codex 应用，再点「重新检测」。";
                action.Content="在浏览器登录 ChatGPT";
            } else if(state==CodexClient.State.Missing) {
                status.Text="未检测到可用的 Codex";
                hint.Text="请安装 Windows 版 Codex 并登录，再点「重新检测」。也可以返回选择本地模式。";
                action.Content="查看官方安装说明";
            } else if(state==CodexClient.State.Other) {
                status.Text="当前未使用 ChatGPT 账号登录";
                hint.Text="请在 Codex 中切换到自己的 ChatGPT 登录，再重新检测。助手不会替换已有凭据。";
                action.Content="检查登录状态";
            } else {
                status.Text="暂时无法连接";
                hint.Text=error??"请检查本机 Codex 后重试。";
                action.Content="重试";
            }
        }
        async Task CheckConnection(bool login)
        {
            CancelLogin();
            loginState=null;
            var request=loginRequest=new CancellationTokenSource();
            StartItem<Button>("Connect").IsEnabled=false;
            StartItem<Button>("Retry").IsEnabled=false;
            StartItem<CheckBox>("Auto").IsEnabled=false;
            StartItem<TextBlock>("Connection").Text=login?"等待浏览器登录…":"正在检查本机登录状态…";
            StartItem<TextBlock>("LoginHelp").Text=login?"如未弹出浏览器，可返回并在本机 Codex 中登录。":"仅检查当前 Windows 用户的 Codex，不会读取其他电脑的凭据。";
            try {
                var result=await checkLogin(login,request.Token);
                if(loginRequest==request && !exiting)SetLoginState(result);
            } catch(OperationCanceledException) { }
            catch(Exception) {
                if(loginRequest==request && !exiting)SetLoginState(null,"请在这台电脑上打开 Codex 并完成登录，再点「重新检测」。");
            } finally {
                if(loginRequest==request)loginRequest=null;
                request.Dispose();
            }
        }
        void EnterMode(bool codex)
        {
            if(!choosing || (codex && loginState!=CodexClient.State.Ready))return;
            CancelLogin();
            useCodex=codex;
            autoSend=codex && StartItem<CheckBox>("Auto").IsChecked==true;
            bool ok=entered || StartShortcut();
            entered=true;
            ShowBoard();
            if(!ok) Say("原快捷键被其他程序占用。" + (shortcut==Off ? "请在「使用与设置」中更换快捷键。" : "本次改用 "+labels[shortcut]+"。"));
            Home.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(Tick));
        }
        void ShowBoard()
        {
            choosing=false;
            welcome=null;
            Home.Content=Body;
            Home.Title="微信任务助手  ·  工作清单";
            Refresh();
        }
        void RefreshMode()
        {
            var mode=Get<Button>("Mode");
            mode.Content=analysisRequest!=null?"正在整理  ·  取消":useCodex?(autoSend?"Codex · 直接发送":"Codex · 发送前预览")+"  ⇄":"本地模式  ⇄";
            mode.ToolTip=analysisRequest!=null?"取消本次 AI 整理":useCodex?AiLabel(ai)+"\n点击更换模式，模型可在「使用与设置」中调整。":"更换整理模式，不会删除本机任务";
        }
    }
}
