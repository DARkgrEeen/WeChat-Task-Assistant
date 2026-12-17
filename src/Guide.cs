using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        void Guide(){Show(GuideDialog());}

        // A disposable practice session. Use the ordinary extractor and
        // scheduler with fictional messages, no capture, writes or alerts.
        Dialog GuideDialog()
        {
            var ui=Make("新手引导","使用虚构消息练习。随时可以退出，练习不会保存或发送。",555,665);
            int step=0;
            var steps=new[]{"阅读对话","核对任务","安排跟进","开始使用"};
            var source=Examples();
            var at=DateTime.Now;
            var next=at.Date.AddDays(1).AddHours(9);
            Entry practice=null, recorded=null;
            var p=ui.Content;
            Action draw=null;
            void Explain(string label,string help)
            {
                Add(p,Txt(label,17,Ink,true),18);
                Add(p,Txt(help,13,Muted),6).LineHeight=21;
            }
            void Tip(string text)
            {
                var t=Add(p,Txt(text,13,Muted),15);
                t.LineHeight=21;
            }
            draw=()=>{
                p.Children.Clear();
                ui.Actions.Children.Clear();
                var rail=Add(p,new UniformGrid{Columns=steps.Length});
                for(int i=0;i<steps.Length;i++){
                    var label=Add(rail,new StackPanel(),0,5);
                    Add(label,new Border{Height=3,CornerRadius=new CornerRadius(2),
                        Background=Color(i<=step?Accent:Line)});
                    Add(label,Txt((i<step?"✓":(i+1).ToString())+"  "+steps[i],12,
                        step==i?Accent:Muted,step==i),7);
                }
                string action;
                if(step==0){
                    Explain("哪些事要自己做，哪些事要催办？","下面是两段对话。试着提取其中的任务，看看它们分别会去哪张清单。");
                    for(int i=0;i<source.Length;i+=2) {
                        var card=Box(p,12);
                        foreach(var line in source.Skip(i).Take(2)){
                            var row=Add(card,new DockPanel(),line==source[i]?0:8);
                            Docked(row,Txt(line.Speaker,13,line.Mine==true?Accent:Muted,true),Dock.Left).Width=60;
                            row.Children.Add(Txt(line.Text));
                        }
                    }
                    Tip("实际使用时，让微信聊天窗口位于最前方。"+(shortcut==Off?"先在设置中启用快捷键。":
                        "按一次 "+labels[shortcut]+"，只识别当前可见内容。")+"练习时请点击下方按钮。");
                    action="提取示例";
                }else if(step==1){
                    var found=Extractor.Extract(source,at);
                    Matching.Annotate(found,new System.Collections.Generic.List<Entry>());
                    Explain("核对责任人和时间","自己答应处理的放入「我来做」。交给别人办的放入「等我跟进」。");
                    foreach(var c in found){
                        var card=Box(p,12);
                        Add(card,Txt(Kind(c.Kind),13,Accent,true));
                        Add(card,Txt(c.Title,15,Ink,true),6);
                        Add(card,Txt(c.Person+"    ·    截止 "+When(c.Due),13,Muted),6);
                        if(c.Kind=="follow")practice=Draft(c);
                    }
                    Tip("提取后点「修改」可纠正识别结果。多项任务要用同一份文件时，点「添加附件」再选「引用已有」。现在试着跟进小张的附件。");
                    action="练习跟进";
                }else if(step==2){
                    Explain("已催过一次，还要再提醒吗？","假设你刚刚问过小张，附件还没收到。选一个时间再跟进。");
                    var card=Box(p,12);
                    Add(card,Txt(practice.Title,15,Ink,true));
                    Add(card,Txt(practice.Person+"    ·    截止 "+When(practice.Due),13,Muted),6);
                    Add(p,Txt("下次跟进",13,Muted),15);
                    var options=Add(p,new WrapPanel(),6);
                    var when=Add(p,Txt("",13,Accent),12);
                    var times=new[]{at.AddHours(1),at.Date.AddDays(1).AddHours(9)};
                    var choices=new[]{"1 小时后","明早 9 点"};
                    for(int i=0;i<times.Length;i++){
                        var value=times[i];
                        var b=Add(options,Btn((next==value?"✓  ":"")+choices[i],()=>{next=value;draw();}),0,8);
                        if(next==value){b.Foreground=Color(Accent);b.Background=Color("#EFF4FF");}
                    }
                    when.Text="将在 "+When(next)+" 提醒你，原截止时间保持不变。";
                    Tip("实际操作请点任务右侧的「跟进」。只有你已经联系过对方，才点「已催，安排下次」。这一步只做记录。");
                    action="模拟记录催办";
                }else{
                    Explain("完成第一次跟进","实际使用时，可以在「等我跟进」查看催办次数和上次跟进时间。");
                    var card=Box(p,12);
                    Add(card,Txt("练习结果    ·    已催 "+recorded.FollowCount+" 次",14,Accent,true));
                    Add(card,Txt(recorded.Title,15,Ink,true),6);
                    Add(card,Txt("下次跟进 "+When(recorded.Remind)+"    ·    截止 "+When(recorded.Due),13,Muted),6);
                    var ready=ocrReady && shortcut!=Off;
                    Explain(ready?"回到微信，按 "+labels[shortcut]:"先检查本机设置",
                        !ocrReady?"这台电脑缺少简体中文识别组件。请查看设置里的说明，也可以直接新建任务。":
                        shortcut==Off?"提取快捷键已停用。打开设置，可以恢复默认键或录制自己的组合。":
                        useCodex?(autoSend?"快捷键会直接把本屏识别文字发给 Codex。可在「使用与设置」恢复发送前预览。":
                        "先在预览中取消勾选无关消息、修改错字或称呼，再点「发送并整理」。也可仅本次使用本地模式。"):
                        quickMode?"快速收集已开启。按快捷键后可以继续阅读，稍后在「收集箱」集中核对。":
                        "默认弹窗核对。忙时可以开启左下角的「快速收集」，稍后再到「收集箱」核对。");
                    Tip("拖入会议纪要或点「从文件提取」，预览时可划选一段单独整理。");
                    Tip("「防遗漏」会标出临近截止或多日未跟进的任务。关窗后仍会提醒。");
                    action=ready?"完成练习":"打开设置";
                }
                ui.Action(action,()=>{
                    if(step==3){
                        ui.Win.Close();
                        if(!ocrReady || shortcut==Off) Settings();
                        return;
                    }
                    if(step==2)recorded=Follow.Update(practice,at,next,true,false,"");
                    step++;draw();
                },true).IsDefault=true;
                if(step>0) ui.Action("上一步",()=>{step--;draw();});
                if(step<3) ui.Action("跳过引导",()=>ui.Win.Close(),false,true);
                var host=p.Parent as ScrollViewer;
                if(host!=null)host.ScrollToTop();
            };
            draw();
            return ui;
        }
    }
}
