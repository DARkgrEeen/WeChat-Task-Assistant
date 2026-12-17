using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        CancellationTokenSource analysisRequest;
        void CancelAnalysis(){analysisRequest?.Cancel();}
        void ShowAnalysisStatus()
        {
            inboxNotice=false;
            tray.ShowBalloonTip(2400,"Codex 正在整理内容","完成后会显示结果。可右键托盘图标取消整理。",System.Windows.Forms.ToolTipIcon.Info);
        }
        static List<Candidate> LocalFallback(List<ChatLine> chosen,DateTime at)
        {
            var lines=chosen.Select(x=>new ChatLine{Mine=x.Mine,Speaker=x.Speaker,
                Text=x.Text.Replace("\r","").Replace("\n","")}).ToList();
            return Extractor.Extract(lines,at);
        }

        // Build a fresh list exclusively from the checked, editable controls.
        // The original OCR text and any excluded rows stay out of the prompt.
        sealed class PreviewLine {
            public CheckBox Include;
            public TextBox Speaker,Text;
            public ComboBox Direction;
            public ChatLine Read()
            {
                return new ChatLine{Speaker=Speaker.Text.Trim(),Text=Text.Text.Trim(),
                    Mine=Direction.SelectedIndex==0?(bool?)true:Direction.SelectedIndex==1?(bool?)false:null};
            }
        }
        Dialog PreviewDialog(List<ChatLine> lines,DateTime at,Action<List<ChatLine>,bool> proceed)
        {
            var u=Make("发送给 Codex 前核对",
                "只发送勾选的文字、称呼、方向和本机时间。可以修改错字、删掉隐私信息或取消勾选。截图和已有任务留在本机。",600,724);
            var rows=new List<PreviewLine>();
            Add(u.Content,Txt((aiSettingsDamaged?"设置无法读取，本次使用默认值。":"")+AiLabel(ai),12,Accent)).Margin=new Thickness(0,0,0,8);
            var bar=Add(u.Content,new DockPanel());
            var all=Docked(bar,new CheckBox{Content=" 全选",IsChecked=true,VerticalAlignment=VerticalAlignment.Center},Dock.Left);
            var amount=Txt("",13,Muted);
            amount.HorizontalAlignment=HorizontalAlignment.Right;
            bar.Children.Add(amount);
            Action update=()=>{
                int count=rows.Count(r=>r.Include.IsChecked==true);
                all.IsChecked=count==rows.Count;
                amount.Text="已选 "+count+" / "+rows.Count+" 条    ·    "+at.ToString("yyyy/MM/dd HH:mm");
            };
            all.Click+=(s,e)=>{foreach(var r in rows)r.Include.IsChecked=all.IsChecked;update();};
            foreach(var line in lines) {
                var card=Box(u.Content,10);
                var head=Add(card,new DockPanel());
                var r=new PreviewLine();
                r.Include=Docked(head,new CheckBox{IsChecked=true,VerticalAlignment=VerticalAlignment.Center,
                    ToolTip="只发送选中的消息",Margin=new Thickness(1,0,10,0)},Dock.Left);
                r.Direction=Docked(head,new ComboBox{Width=96,ItemsSource=new[]{"我发的","收到的","方向不明"},
                    SelectedIndex=line.Mine==true?0:line.Mine==false?1:2,Margin=new Thickness(0,0,8,0)},Dock.Left);
                r.Speaker=new TextBox{Text=line.Speaker??"",MaxLength=256,ToolTip="称呼，可清空",FontSize=13};
                head.Children.Add(r.Speaker);
                r.Text=Add(card,new TextBox{Text=line.Text??"",MaxLength=4096,TextWrapping=TextWrapping.Wrap,
                    AcceptsReturn=true,MaxLines=6,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},7);
                r.Include.Click+=(s,e)=>update();
                rows.Add(r);
            }
            update();
            var error=Add(u.Content,Txt("",13,Red),6);
            void Submit(bool ai)
            {
                var chosen=rows.Where(r=>r.Include.IsChecked==true).Select(r=>r.Read()).Where(x=>x.Text!="").ToList();
                if(chosen.Count==0){error.Text="请至少选中一条有文字的消息。";return;}
                proceed(chosen,ai);
                u.Win.Close();
            }
            u.Action("发送并整理",()=>Submit(true),true);
            u.Action("取消",()=>u.Win.Close());
            u.Action("仅本次用本地模式",()=>Submit(false),false,true);
            return u;
        }

        static List<ChatLine> UnusedLines(List<ChatLine> chosen,List<Candidate> tasks)
        {
            var cited=new HashSet<int>(tasks.SelectMany(t=>t.EvidenceIds??new int[0]));
            return chosen.Where((line,i)=>!cited.Contains(i+1)).ToList();
        }
        static void ShowUnused(Panel panel,List<ChatLine> lines,bool document=false)
        {
            if(lines==null || lines.Count==0)return;
            var list=new StackPanel();
            foreach(var line in lines){
                string who=string.IsNullOrWhiteSpace(line.Speaker)?(line.Mine==true?"我":line.Mine==false?"对方":"方向不明"):line.Speaker;
                Add(list,Txt(document && line.Mine==null && string.IsNullOrEmpty(line.Speaker)?line.Text:who+"："+line.Text,13,Muted),6).LineHeight=20;
            }
            Add(panel,new Expander{Header="未作为任务依据的"+(document?"段落":"消息")+"  ·  "+lines.Count+" 条",FontSize=13,
                Content=list,Foreground=Color(Secondary)},12);
        }
        async Task<List<Candidate>> AnalyzeAsync(List<ChatLine> input,DateTime at,Action<List<ChatLine>> report,bool document=false)
        {
            var chosen=input;
            bool send=autoSend;
            // A file always has its own explicit, per-request confirmation.
            if(!document && (!autoSend || aiSettingsDamaged)) {
                chosen=null;
                Show(PreviewDialog(input,at,(selection,ai)=>{chosen=selection;send=ai;}),true);
                if(chosen==null || exiting)return null;
                if(!send)return LocalFallback(chosen,at);
            }
            var request=analysisRequest=new CancellationTokenSource();
            RefreshMode();
            tray.Text="微信任务助手 · Codex 正在整理，右键可取消";
            string reason;
            bool empty=false;
            try {
                var options=ai;
                var prompt=AiTasks.Prompt(chosen,at,options.Polish,document);
                ShowAnalysisStatus();
                var result=await CodexClient.RunAsync(prompt,request.Token,options);
                request.Token.ThrowIfCancellationRequested();
                if(exiting)return null;
                var found=AiTasks.Parse(result,chosen,at,options.Polish,document);
                if(found.Count>0){report(UnusedLines(chosen,found));return found;}
                empty=true;
                reason="已分析 "+chosen.Count+(document?" 个段落":" 条消息")+"，没有发现需要你执行或跟进的事项，未添加任务。";
            } catch(OperationCanceledException) {return null;}
            catch(InvalidOperationException ex) {reason=ex.Message;}
            catch(Exception) {reason="Codex 暂时无法完成整理。";}
            finally {
                analysisRequest=null;
                request.Dispose();
                if(!exiting)RefreshMode();
            }
            if(exiting)return null;
            bool local=false;
            var u=Make(empty?"没有发现待办":"这次没有生成任务",reason,465);
            if(empty){
                ShowUnused(u.Content,chosen,document);
                u.Action("知道了",()=>u.Win.Close(),true);
                u.Action("改用本地提取",()=>{local=true;u.Win.Close();});
            }else{
                Add(u.Content,Txt("可以用本地规则重新分析刚才选中的文字，不会再次发送。",13,Muted)).LineHeight=21;
                u.Action("改用本地提取",()=>{local=true;u.Win.Close();},true);
                u.Action("取消",()=>u.Win.Close());
            }
            Show(u,true);
            if(!local)return null;
            return document?await Task.Run(()=>DocumentTasks.Extract(chosen,at)):LocalFallback(chosen,at);
        }
    }
}
