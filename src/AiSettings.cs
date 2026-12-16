using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        AiOptions ai=new AiOptions();
        bool aiSettingsDamaged;
        Func<CancellationToken,Task<List<AiModel>>> getModels=ReadCatalog;
        static async Task<List<AiModel>> ReadCatalog(CancellationToken token)
        {
            var json=await CodexClient.CatalogAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return AiModel.Parse(json);
        }

        static string EffortName(string id)
        {
            switch(id){
                case "none":return "关闭";
                case "minimal":return "最低";
                case "low":return "低";
                case "medium":return "中";
                case "high":return "高";
                case "xhigh":return "很高";
                case "max":return "最高";
                case "ultra":return "超强";
                case "persistent":return "持续";
                default:return "模型默认";
            }
        }
        static string AiLabel(AiOptions value)
        {
            return (value.Model==""?"跟随 Codex":value.Model)+"  ·  推理"+EffortName(value.Effort)+
                "  ·  "+(value.Polish?"自动纠错":"保留措辞");
        }
        void AddAiSettings(Panel parent)
        {
            var line=Add(parent,new DockPanel(),10);
            var label=Txt("",13,Muted);
            void RefreshLabel(){
                label.Text=aiSettingsDamaged?"无法读取设置，请重新保存":AiLabel(ai);
                label.Foreground=Color(aiSettingsDamaged?Red:Muted);
            }
            var open=Btn("模型与推理",()=>{Show(AiSettingsDialog());RefreshLabel();});
            open.FontSize=13;open.Padding=new Thickness(12,6,12,6);open.Margin=new Thickness(0,0,12,0);
            Docked(line,open,Dock.Left);line.Children.Add(label);RefreshLabel();
        }

        Dialog AiSettingsDialog()
        {
            const string manual="@manual";
            var u=Make("模型与推理","仅影响本机助手的 Codex 模式。保存后从下一次提取开始使用。",550,680);
            var panel=u.Content;
            var options=Box(panel,0);
            var top=Add(options,new DockPanel());
            var refresh=Btn("刷新列表",null,"Plain");
            refresh.Padding=new Thickness(5,1,5,1);refresh.FontSize=12;refresh.Foreground=Color(Accent);
            refresh.Visibility=useCodex?Visibility.Visible:Visibility.Collapsed;
            Docked(top,refresh,Dock.Right);top.Children.Add(Txt("模型",14,Ink,true));
            var model=Add(options,new ComboBox{Name="Model",MaxDropDownHeight=275},7);
            var custom=Add(options,new TextBox{Name="CustomModel",MaxLength=80,ToolTip="输入 Codex 支持的模型 ID"},6);
            var guidance=Add(options,Txt("",12,Muted),6);guidance.LineHeight=19;
            Add(options,Txt("推理强度",14,Ink,true),14);
            var effort=Add(options,new ComboBox{Name="Effort",MaxDropDownHeight=278},7);
            var message=Add(options,Txt("",12,Muted),6);message.LineHeight=19;
            var scan=Box(panel,12);
            var polish=Add(scan,new CheckBox{Content=" 自动纠错并整理成通顺的语句",IsChecked=ai.Polish,
                FontWeight=FontWeights.SemiBold,VerticalContentAlignment=VerticalAlignment.Center});
            Add(scan,Txt("修正常见错字和多余换行，补全标点。人名、数字、时间和否定词不确定时，提示你核对。",13,Muted),8).LineHeight=21;
            var example=Add(scan,Txt("例如「请吧报 价单核对一 下」整理为「请把报价单核对一下。」",12,Accent),7);
            example.LineHeight=19;
            Add(panel,Txt("无论是否开启纠错，AI 都会结合上下文筛选待办。闲聊和单独的「收到」不会单独建任务。一次请求完成筛选与提取。",13,Muted),11).LineHeight=21;
            var status=Txt("",12,Red);
            status.Margin=new Thickness(0,6,0,0);
            var root=(DockPanel)u.Win.Content;
            DockPanel.SetDock(status,Dock.Bottom);
            root.Children.Insert(root.Children.Count-1,status);
            var models=new List<AiModel>();
            bool changing=false;
            var cancel=new CancellationTokenSource();
            string Value(ComboBox c)=>(c.SelectedItem as ComboBoxItem)?.Tag as string??"";
            void Item(ComboBox box,string id,string label){
                box.Items.Add(new ComboBoxItem{Tag=id,Content=label});
            }
            void Select(ComboBox box,string value){
                box.SelectedItem=box.Items.Cast<ComboBoxItem>().FirstOrDefault(i=>(string)i.Tag==value);
            }
            string ModelId()=>Value(model)==manual?custom.Text.Trim():Value(model);
            void Describe()
            {
                string v=Value(effort);
                message.Text=v==""?"交给所选模型决定推理强度。":
                    v=="none" || v=="minimal" || v=="low"?"适合清晰的短消息。跨多条消息的任务可尝试「中」。":
                    v=="medium"?"适合多段对话、多人分工和时间变更。":
                    v=="persistent"?"面向长任务，可能超过整理时限。建议短消息选择「低」或「中」。":
                    v=="ultra"?"耗时和用量可能较高。助手仍限制工具及子任务，部分版本可能不支持。":
                    "适合复杂约定。强度越高，可能等待更久、使用更多额度。";
            }
            void BindEfforts(string wanted)
            {
                var known=models.FirstOrDefault(m=>m.Id==ModelId());
                var levels=known?.Efforts??new[]{"low","medium","high","xhigh","max"};
                if(known==null && wanted!="" && !levels.Contains(wanted))levels=levels.Concat(new[]{wanted}).ToArray();
                changing=true;
                effort.Items.Clear();
                Item(effort,"","模型默认"+(string.IsNullOrEmpty(known?.Default)?"":"   ·   "+EffortName(known.Default)));
                foreach(var level in levels)Item(effort,level,EffortName(level)+"   ·   "+level);
                Select(effort,wanted);
                if(effort.SelectedIndex<0){
                    effort.SelectedIndex=0;
                    status.Text="此模型不支持之前的推理档位，已选择「模型默认」。请核对后保存。";
                }
                changing=false;
                Describe();
            }
            void BindModels(string id,string level)
            {
                changing=true;
                model.Items.Clear();
                Item(model,"","跟随 Codex 默认模型");
                foreach(var m in models)Item(model,m.Id,m.Id);
                Item(model,manual,"手动填写模型 ID");
                bool typed=id!="" && !models.Any(m=>m.Id==id);
                Select(model,typed?manual:id);
                custom.Text=typed?id:"";
                custom.Visibility=typed?Visibility.Visible:Visibility.Collapsed;
                changing=false;
                BindEfforts(level);
            }
            model.SelectionChanged+=(s,e)=>{
                if(changing)return;
                status.Text="";
                custom.Visibility=Value(model)==manual?Visibility.Visible:Visibility.Collapsed;
                BindEfforts(Value(effort));
            };
            custom.TextChanged+=(s,e)=>{
                if(changing || Value(model)!=manual)return;
                status.Text="";
                BindEfforts(Value(effort));
            };
            effort.SelectionChanged+=(s,e)=>{if(!changing){status.Text="";Describe();}};
            polish.Click+=(s,e)=>example.Visibility=polish.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            example.Visibility=ai.Polish?Visibility.Visible:Visibility.Collapsed;
            async Task LoadModels()
            {
                if(!useCodex || !refresh.IsEnabled || cancel.IsCancellationRequested)return;
                refresh.IsEnabled=false;
                guidance.Text="正在读取本机 Codex 模型列表，不会发送聊天…";
                try {
                    var next=await getModels(cancel.Token);
                    if(cancel.IsCancellationRequested)return;
                    models=next;
                    bool blankManual=Value(model)==manual && ModelId()=="";
                    if(!blankManual)BindModels(ModelId(),Value(effort));
                    guidance.Text="本机列出 "+models.Count+" 个模型。实际可用性以当前账号为准。";
                } catch(OperationCanceledException) { }
                catch(Exception) {
                    if(!cancel.IsCancellationRequested)guidance.Text="无法刷新列表。可跟随 Codex 或手动填写模型 ID，请检查登录和版本。";
                } finally {if(!cancel.IsCancellationRequested)refresh.IsEnabled=true;}
            }
            refresh.Click+=async(s,e)=>await LoadModels();
            u.Win.ContentRendered+=async(s,e)=>await LoadModels();
            u.Win.Closed+=(s,e)=>{cancel.Cancel();cancel.Dispose();};
            guidance.Text=useCodex?"按所选模型显示可用的推理档位。":"本地模式不调用 Codex。切换到 Codex 模式后可读取模型列表。";
            BindModels(ai.Model,ai.Effort);
            if(aiSettingsDamaged)status.Text="上次设置无法读取，请重新保存。";
            u.Action("保存选择",()=>{
                var next=new AiOptions{Model=ModelId(),Effort=Value(effort),Polish=polish.IsChecked==true};
                if(Value(model)==manual && next.Model==""){status.Text="请填写模型 ID，或选择跟随 Codex。";return;}
                try {
                    next.Save(store.Folder);
                    ai=next;
                    aiSettingsDamaged=false;
                    RefreshMode();
                    u.Win.Close();
                }catch(FormatException e){status.Text=e.Message;}
                catch(Exception){status.Text="保存失败，请检查本机存储权限及可用空间。";}
            },true);
            u.Action("取消",()=>u.Win.Close());
            u.Action("恢复默认",()=>{
                status.Text="";BindModels("","low");
                polish.IsChecked=true;example.Visibility=Visibility.Visible;
            },false,true);
            return u;
        }
    }
}
