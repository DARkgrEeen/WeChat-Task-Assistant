using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        void Settings(){Show(SettingsDialog());}
        Dialog SettingsDialog()
        {
            var u=Make("使用与设置","微信任务助手 " + typeof(Board).Assembly.GetName().Version.ToString(3) +
                "  ·  仅在按快捷键时识别前台微信或企业微信。",560,735);
            var capture=Box(u.Content,0);
            var saveShortcut=ShortcutEditor(u,capture);
            var language=Capture.LanguageStatus();
            ocrReady=language.Contains("可用");
            Add(capture,Txt(language,13,ocrReady?Accent:Red),7);
            var rules=Box(u.Content);
            Add(rules,Txt("识别、提醒与附件",15,Ink,true));
            Add(rules,Txt(useCodex?"Codex 模式  ·  截图和文件留在本机。下方预览设置只影响微信快捷键，文件文字每次发送前都需确认。":"本地模式  ·  本机识别并分析，不调用 Codex。可在清单左侧选择「从文件提取」，也可拖入文件。",13,Muted),7).LineHeight=21;
            var preview=Add(rules,new CheckBox{Content=" 发送给 Codex 前先预览文字",IsChecked=!autoSend,
                Visibility=useCodex?Visibility.Visible:Visibility.Collapsed},9);
            preview.ToolTip="取消勾选后，本次运行按快捷键会直接发送本次识别的全部消息。";
            AddAiSettings(rules);
            Add(rules,Txt("提取的任务默认提前 15 分钟提醒。仅有日期时当天 9 点提醒，没写日期时次日 9 点提醒，均可修改。关闭主窗口后在托盘运行，退出后暂停提醒。",13,Muted),7).LineHeight=21;
            AddMailSettings(rules);
            AddAttachmentSettings(rules);
            var move=Box(u.Content);
            Add(move,Txt("换电脑使用",15,Ink,true));
            Add(move,Txt("各台电脑独立保存任务。复制程序即可使用本地模式，使用 Codex 需在该电脑上安装并确认登录。迁移时只添加本机没有的任务。",13,Muted),6).LineHeight=21;
            var options=Add(move,new WrapPanel());
            Choice(options,"导出加密文件",()=>Migrate(true));
            Choice(options,"导入任务",()=>Migrate(false));
            Choice(options,"示例体验",()=>Review(Demo(),true));
            Add(move,Txt("本机任务目录  "+store.Folder,12,Muted),7);
            u.Action("保存设置",()=>{
                if(!saveShortcut()) return;
                autoSend=useCodex && preview.IsChecked!=true;
                Refresh();u.Win.Close();
            },true);
            u.Action("取消",()=>u.Win.Close());
            u.Action("退出微信任务助手",()=>{u.Win.Close();Home.Dispatcher.BeginInvoke(new Action(Quit));},false,true);
            return u;
        }

        internal static List<Entry> Merge(List<Entry> local,List<Entry> incoming)
        {
            var ids=new HashSet<string>(local.Select(x=>x.Id),StringComparer.Ordinal);
            return local.Concat(incoming.Where(x=>ids.Add(x.Id))).ToList();
        }
        void Migrate(bool export)
        {
            if(export && items.Count==0){Say("保存第一条任务后，即可导出迁移文件。");return;}
            var u=Make(export?"导出加密文件":"导入任务",
              export?"迁移文件不含附件和本机路径。请设定至少 8 个字符的口令，忘记后无法找回。":"输入导出时使用的口令。已有任务保持不变。",455);
            var pass=Add(u.Content,new PasswordBox{Padding=new Thickness(8),MaxLength=512},4);
            var confirmation=new PasswordBox{Padding=new Thickness(8),MaxLength=512};
            if(export){Add(u.Content,Txt("再次输入口令",13,Muted),12);Add(u.Content,confirmation,4);}
            var tip=Add(u.Content,Txt("",13,Red),9);
            bool running=false;
            u.Win.Closing+=(s,e)=>{if(running)e.Cancel=true;};
            u.Action("选择文件", async ()=>{
                if(running) return;
                if(pass.Password.Trim().Length<8) {tip.Text="口令至少需要 8 个字符。";return;}
                if(export && confirmation.Password!=pass.Password){tip.Text="两次口令不同，请再输入一次。";return;}
                try{
                    FileDialog dialog=export ? (FileDialog)new SaveFileDialog{FileName="微信任务-"+DateTime.Now.ToString("yyyyMMdd-HHmm")+".wxtask",OverwritePrompt=true}:
                        new OpenFileDialog{CheckFileExists=true,Multiselect=false};
                    dialog.Filter=export?"加密任务文件 (*.wxtask)|*.wxtask":"加密任务文件 (*.wxtask, *.shishi)|*.wxtask;*.shishi";
                    dialog.DefaultExt=".wxtask";
                    if(dialog.ShowDialog(u.Win)!=true)return;
                    string path=dialog.FileName;
                    var secret=pass.Password;
                    pass.Clear();confirmation.Clear();
                    running=true;u.Actions.IsEnabled=false;tip.Foreground=Color(Accent);tip.Text="正在本机处理，请稍候…";
                    if(export){
                        var snapshot=items.ToList();
                        await Task.Run(()=>Transfer.Export(path,secret,snapshot));
                        running=false; u.Win.Close();Say("已导出 "+snapshot.Count+" 条任务。请保管好迁移文件和口令。");
                    }else{
                        var source=await Task.Run(()=>Transfer.Import(path,secret));
                        var next=Merge(items,source);
                        int count=next.Count-items.Count;
                        running=false;
                        if(count==0){u.Win.Close();Say("没有新任务。文件中的任务已存在或为空。");return;}
                        if(MessageBox.Show(u.Win,"将添加 "+count+" 条任务，跳过 "+(source.Count-count)+" 条已有任务，不覆盖本机内容。是否导入？",
                             "导入任务",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes && Save(next)){
                            u.Win.Close();Navigate(0);Say("成功导入 "+count+" 条任务。");
                        }else tip.Text="未导入任务。";
                    }
                }catch(Exception ex){tip.Text=ex.Message;tip.Foreground=Color(Red);}
                finally{running=false;u.Actions.IsEnabled=true;}
            },true).IsDefault=true;
            u.Action("取消",()=>u.Win.Close());u.Win.ContentRendered+=(s,e)=>pass.Focus();
            Show(u);
        }
    }
}
