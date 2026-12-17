using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Linq;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        enum Resolution { Skip=0, New=1, Update=2 }

        sealed class ReviewItem
        {
            public Candidate Input;
            public Entry Task;
            public Entry Similar;
            public Resolution Action;
            public bool InBatch;
            public bool Archived;
            public string Verb
            {
                get{
                    switch(Input.Change){
                        case "complete":return "标为完成";
                        case "cancel":return "标为取消";
                        case "reschedule":return "更新期限";
                        default:return "合入原任务";
                    }
                }
            }
        }
        static List<ReviewItem> Plan(List<Candidate> found,List<Entry> stored,out int repeats)
        {
            // Inbox items may come from unrelated conversations. Their context
            // and dates were resolved at capture time.
            if (!found.Any(c=>c.DraftId!=null)) Matching.Annotate(found,stored);
            var plan=new List<ReviewItem>();
            var drafts=new List<Entry>();
            repeats=0;
            foreach(var c in found){
                if(stored.Any(x=>Matching.Exact(x,c))||drafts.Any(x=>Matching.Exact(x,c))){repeats++;continue;}
                var match=Matching.Suggest(stored,c);
                bool inBatch=match==null && Matching.Suggest(drafts,c)!=null;
                bool archived=match==null&&!c.Update&&stored.Any(x=>x.DoneAt.HasValue&&
                    x.Title==c.Title&&(x.Project??"")== (c.Project??"")&&(x.Person??"")== (c.Person??"")&&x.Kind==c.Kind&&x.Due==c.Due);
                var draft=Draft(c);
                plan.Add(new ReviewItem{Input=c,Task=draft,Similar=match,InBatch=inBatch,Archived=archived,
                    Action=match==null&&!inBatch&&!archived&&!c.Update&&string.IsNullOrEmpty(c.Uncertain)?Resolution.New:Resolution.Skip});
                if(!c.Update)drafts.Add(draft);
            }
            return plan;
        }

        // Apply choices to an isolated list. No partial updates are written when
        // the batch contains a conflict or the user dismisses the dialog.
        static List<Entry> Resolve(List<Entry> original,List<ReviewItem> plan)
        {
            var next=original.ToList();
            var affected=new HashSet<string>();
            foreach(var p in plan.Where(p=>p.Action==Resolution.Update)) {
                if(p.Similar==null)throw new FormatException("请先选择要更新的原任务。");
                int idx=next.FindIndex(x=>x.Id==p.Similar.Id&&!x.Inbox&&!x.DoneAt.HasValue);
                if(idx<0)throw new FormatException("原任务已改变，请重新核对。");
                if(!affected.Add(p.Similar.Id))throw new FormatException("同一任务有多条修改建议，请保留一条，其余选择跳过。");
                if(p.Input.Change=="reschedule"&&!p.Task.Due.HasValue)throw new FormatException("未能确定新期限，请先点「修改」填写日期。");
                next[idx]=Workflow.Update(next[idx],p.Task,p.Input.Change,DateTime.Now);
            }
            foreach(var p in plan.Where(p=>p.Action==Resolution.New)){
                var probe=Workflow.AsCandidate(p.Task);
                if(next.Any(x=>Matching.Exact(x,probe))){
                    if(p.Task.Attachments.Count>0)
                        throw new FormatException("带附件的「"+p.Task.Title+"」与其他任务重复，请合入原任务或修改标题。");
                    continue;
                }
                next.Add(p.Task);
            }
            var accepted = new HashSet<string>(plan.Where(p=>p.Action!=Resolution.Skip && p.Input.DraftId!=null)
                .Select(p=>p.Input.DraftId));
            if(accepted.Any(id=>!original.Any(x=>x.Inbox && x.Id==id)))
                throw new FormatException("收集箱内容已改变，请重新核对。");
            next.RemoveAll(x=>x.Inbox && accepted.Contains(x.Id));
            if(affected.Count==0 && accepted.Count==0 && next.Count==original.Count)
                throw new FormatException("没有需要写入的变动。请核对选择，或关闭窗口。");
            return next;
        }
        void PickOriginal(Action<Entry> picked)
        {
            var u=Make("选择原任务","仅列出进行中的任务。选定后仍需在提取窗口确认。",510,595);
            var search=Input(u.Content,"搜索标题、联系人或项目","",120);
            var list=Add(u.Content,new StackPanel(),9);
            Action populate=()=>{
                list.Children.Clear();
                var filter=search.Text.Trim();
                var targets=items.Where(x=>!x.Inbox && !x.DoneAt.HasValue&&
                    (x.Title+" "+x.Person+" "+x.Project).IndexOf(filter,StringComparison.CurrentCultureIgnoreCase)>=0)
                    .OrderBy(Deadline).Take(51).ToList();
                foreach(var x in targets.Take(50)){
                    var b=Add(list,Btn("",()=>{picked(x);u.Win.Close();}),4);
                    var stack=new StackPanel();
                    Add(stack,Txt(x.Title,14,Ink,true));
                    Add(stack,Txt(Meta(x),12,Muted),4);
                    b.Content=stack;b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                }
                if(targets.Count==0)Add(list,Txt("没有找到进行中的任务。",13,Muted),8);
                if(targets.Count>50)Add(list,Txt("已列出前 50 项，输入关键词可缩小范围。",13,Muted),8);
            };
            search.TextChanged+=(s,e)=>populate();populate();
            u.Action("返回",()=>u.Win.Close());
            u.Win.ContentRendered+=(s,e)=>search.Focus();Show(u);
        }
        static string Meta(Entry x)
        {
            return String.Join("  ·  ",new[]{Kind(x.Kind),x.Project,x.Person,When(x.Due),
                x.Attachments.Count>0?x.Attachments.Count+" 个附件":null}.Where(t=>!string.IsNullOrWhiteSpace(t)));
        }

        void ReviewCard(Dialog u,ReviewItem model,bool demo)
        {
            var c=model.Input;
            var box=Box(u.Content,9);
            var top=Add(box,new DockPanel());
            var title=Txt("",15,Ink,true);
            var details=Add(box,Txt("",13),6);
            var reminder=Add(box,Txt("",12,Muted),4);
            if(!string.IsNullOrWhiteSpace(c.Cleaned))Add(box,Txt("整理后   "+c.Cleaned,13,Secondary),8).LineHeight=20;
            if(!string.IsNullOrWhiteSpace(c.Source))Add(box,Txt((c.Ai?"原文   ":"")+c.Source,13,Muted),7).LineHeight=19;
            if(!string.IsNullOrWhiteSpace(c.Uncertain))Add(box,Txt("需核对   "+c.Uncertain,13,"#9A520C",true),6).LineHeight=20;
            if(!String.IsNullOrEmpty(c.Hint)){
                var hint=String.IsNullOrEmpty(c.Change)?c.Hint:c.Hint.Replace("可能是改期、取消或完成，请核对原任务",
                    c.Change=="complete"?"对方可能已办完，请核对":c.Change=="cancel"?"可能已取消，请核对":"可能已改期，请核对");
                Add(box,Txt(hint,12,Muted),4);
            }
            var prompt=Add(box,Txt("",13,Secondary),7);
            var actions=Add(box,new WrapPanel(),4);
            var options=Add(actions,new WrapPanel());
            Action drawOptions=null;
            drawOptions=()=>{
                options.Children.Clear();
                Action<Resolution,string> option=(mode,label)=>{
                    var current=model.Action==mode;
                    var button=Btn(label,()=>{model.Action=mode;drawOptions();});
                    button.Padding=new Thickness(10,5,10,5);button.FontSize=13;
                    if(current){
                        button.Background=Color("#EBF2FF");button.Foreground=Color(Accent);
                        button.BorderBrush=Color("#A4BFFF");button.FontWeight=FontWeights.SemiBold;
                        button.Content="✓  "+label;
                    }
                    Add(options,button,5,6);
                };
                if(model.Similar!=null)option(Resolution.Update,model.Verb);
                option(Resolution.New,model.Similar==null?"新建任务":"另存为新任务");
                option(Resolution.Skip,"跳过");
            };
            Action paint=()=>{
                var x=model.Task;
                title.Text=x.Title;
                details.Text=Meta(x);
                details.Foreground=Color(Hue(x.Kind));
                bool closing=c.Change=="complete"||c.Change=="cancel";
                reminder.Text=x.Remind.HasValue?"建议提醒  "+When(x.Remind):"未设提醒";
                reminder.Visibility=closing?Visibility.Collapsed:Visibility.Visible;
                if(model.Similar!=null){
                    var target=model.Similar;
                    var detail=closing?"确认后将停止提醒，移至已归档。":
                        x.Due.HasValue && x.Due!=target.Due?"期限从「"+When(target.Due)+"」改为「"+When(x.Due)+"」。":
                        c.Change=="reschedule"&&!x.Due.HasValue?"请先填写新期限。":"保留原任务标题和已有期限，补充缺失的资料。";
                    prompt.Text="匹配到「"+target.Title+"」  ·  "+Meta(target)+"\n"+detail;
                }else if(c.Update)prompt.Text="未匹配到唯一的原任务。可手动选择，或作为新任务保存。";
                else if(model.Archived)prompt.Text="已有相同任务归档。如需再次处理，选择「新建任务」。";
                else if(model.InBatch)prompt.Text="与本次提取的另一项相似，请核对是否需要分别保存。";
                else prompt.Text="";
                prompt.Visibility=prompt.Text==""?Visibility.Collapsed:Visibility.Visible;
                drawOptions();
            };
            if(!demo&&items.Any(x=>!x.Inbox && !x.DoneAt.HasValue)){
                var choose=Btn(model.Similar==null?"选择原任务":"更换原任务",()=>PickOriginal(x=>{model.Similar=x;model.Action=Resolution.Update;paint();}),"Plain");
                choose.HorizontalAlignment=HorizontalAlignment.Left;choose.Padding=new Thickness(10,6,10,6);choose.FontSize=13;
                choose.Foreground=Color(Accent);Add(actions,choose,5);
            }
            var change=Btn("修改",()=>{
                var dialog=Make("核对任务",null,490,740);
                FillEditor(dialog,model.Task,false,updated=>{
                    model.Task=updated;
                    if(model.Action==Resolution.Skip&&model.Similar==null&&!c.Update)model.Action=Resolution.New;
                    paint();return true;
                });
                Show(dialog);
            });
            change.Padding=new Thickness(10,5,10,5);change.FontSize=12;
            Docked(top,change,Dock.Right);
            title.Margin=new Thickness(0,0,8,0);
            top.Children.Add(title);paint();
        }
        Dialog ReviewWindow(List<Candidate> found,bool demo,List<ChatLine> ignored=null,bool document=false)
        {
            int repeats;
            bool fromInbox=found.Any(c=>c.DraftId!=null);
            var plan=Plan(found,demo?new List<Entry>():items,out repeats);
            string label=document?"文件提取  ·  ":found.Any(c=>c.Ai)?"Codex 整理  ·  ":"";
            var u=Make(demo?"示例提取":plan.Count==0?"这些任务已经在清单里":label+"核对 "+plan.Count+" 项任务",
                demo?"以下为虚构对话，体验结束后不会保存。":
                plan.Count==0?"已自动跳过 "+repeats+" 项完全重复的待办。原任务和提醒保持不变。"+(fromInbox?"可以在收集箱移除这些草稿。":""):
                (repeats>0?"已自动跳过 "+repeats+" 项重复任务。":"")+
                (fromInbox?"日期按收集当天推算。跳过的草稿会留在收集箱。":
                found.Any(c=>c.Ai)?"日期按提取当天推算。相似、变动和有疑点的任务默认跳过，请核对后选择。":
                "日期按今天推算。相似或有变动的任务默认跳过，请选择处理方式。"),604,710);
            if(document && found.Count==32 && found.All(c=>c.Ai))
                Add(u.Content,Txt("已达到 Codex 单次 32 项上限，建议分段提取并检查遗漏。",13,Red));
            foreach(var item in plan)ReviewCard(u,item,demo);
            ShowUnused(u.Content,ignored,document);
            if(!demo&&plan.Count!=0){
                u.Action("确认保存",()=>{
                    try{
                        var next=Resolve(items,plan);
                        if(Save(next)){u.Win.Close();FinishChoice(fromInbox && next.Any(x=>x.Inbox)?8:plan.All(x=>x.Action!=Resolution.New)&&plan.Any(x=>x.Action==Resolution.Update&&
                            (x.Input.Change=="complete"||x.Input.Change=="cancel"))?4:0);}
                    }catch(FormatException ex){Say(ex.Message,"请核对处理方式");}
                },true).IsDefault=true;
                u.Action(fromInbox?"稍后核对":"放弃",()=>u.Win.Close());
            }else u.Action(demo?"结束体验":"知道了",()=>u.Win.Close(),true).IsDefault=true;
            return u;
        }
        internal void Review(List<Candidate> found,bool demo,List<ChatLine> ignored=null){ Show(ReviewWindow(found,demo,ignored),!demo); }
    }
}
