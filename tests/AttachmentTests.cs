using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        void ProbeReuseAttachments(bool preview)
        {
            const string agenda=@"D:\示例资料\发布会议程.docx", map=@"D:\示例资料\会场示意图.psd",
                other=@"D:\往期活动\发布会议程.docx", list=@"D:\示例资料\物资清单.xlsx";
            var previous=items;
            try{
                items=new List<Entry>{
                    new Entry{Title="布置会场",Attachments={agenda,map}},
                    new Entry{Title="准备物资",Attachments={agenda.ToUpperInvariant(),list}},
                    new Entry{Title="回顾上次活动",DoneAt=DateTime.Today,Attachments={other}}
                };
                var draft=new List<string>();
                var picker=ReuseAttachmentDialog(draft);
                var filter=Controls<TextBox>(picker.Content).Single();
                List<CheckBox> Picks()=>Controls<CheckBox>(picker.Content).ToList();
                Ensure(Picks().Count==4 && Controls<TextBlock>(picker.Content).Any(t=>t.Text=="2 项任务引用"),
                    "one row per path, with saved reference count");
                Ensure(!Buttons(picker.Actions).Single(b=>Equals(b.Content,"引用所选")).IsEnabled,"empty picker");
                filter.Text="发布会议程";
                Ensure(Picks().Count==2,"same name in distinct directories");
                Picks().Single(b=>Equals(b.Tag,agenda)).IsChecked=true;
                filter.Text=".PSD";
                Picks().Single().IsChecked=true;
                filter.Clear();
                Ensure(Picks().Count(b=>b.IsChecked==true)==2 && draft.Count==0,"selection persists across searches");
                var panel=(DockPanel)picker.Win.Content;
                panel.FontAndColor(Home);
                Layout(panel,524,544,"ReuseAttachments",preview);
                Layout(panel,398,390,"ReuseAttachmentsCompact",preview);
                Press(picker.Actions,"引用所选");
                Ensure(draft.Count==2 && draft.Contains(agenda) && draft.Contains(map),"multi-select reuse");
                items.Add(new Entry{Title="核对发布安排",Attachments=draft});
                var another=new List<string>();
                picker=ReuseAttachmentDialog(another);
                Ensure(Controls<TextBlock>(picker.Content).Any(t=>t.Text=="3 项任务引用"),"updated shared count");
                Picks().Single(b=>Equals(b.Tag,agenda)).IsChecked=true;
                Press(picker.Actions,"引用所选");
                Ensure(another.Single()==agenda && draft.Count==2,"same file available to successive tasks");

                picker=ReuseAttachmentDialog(draft);
                Ensure(Picks().Count==2,"do not offer already attached paths");
                Controls<TextBox>(picker.Content).Single().Text="往期活动";
                Picks().Single().IsChecked=true;
                Press(picker.Actions,"取消");
                Ensure(draft.Count==2 && !draft.Contains(other),"cancel preserves prior selection");
                var almostFull=Enumerable.Range(0,TaskAttachments.Limit-1).Select(i=>@"D:\资料\"+i+".txt").ToList();
                picker=ReuseAttachmentDialog(almostFull);
                Picks().Single(b=>Equals(b.Tag,other)).IsChecked=true;
                Ensure(Picks().Count(b=>b.IsEnabled)==1,"remaining attachment capacity");
                Press(picker.Actions,"引用所选");
                Ensure(almostFull.Count==TaskAttachments.Limit && almostFull.Contains(other),"reuse archived attachment");
                Ensure(items[0].Attachments.SequenceEqual(new[]{agenda,map}) && items[2].Attachments.Single()==other,
                    "reusing files never edits original tasks");
            }finally{items=previous;}
        }

        void ProbeAttachments(bool preview)
        {
            ProbeReuseAttachments(preview);
            var original=items.Single(x=>x.Attachments.Count==2);
            var paths=original.Attachments;
            var search=Get<TextBox>("Query");
            search.Text=".PSD";
            Ensure(Filtered().Single()==original,"attachment name search");
            search.Text="示例资料";
            Ensure(!Filtered().Any(),"private parent folder should not be searchable");
            search.Clear();
            var dialog=AttachmentDialog(original.Title,paths,x=>{throw new Exception("cancel committed links");});
            var root=(DockPanel)dialog.Win.Content;
            root.FontAndColor(Home);
            Layout(root,524,344,"Attachments",preview);
            Layout(root,398,303,"AttachmentsCompact",preview);
            Buttons(dialog.Content).First(b=>Equals(b.Content,"移除")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Press(dialog.Actions,"取消");
            Ensure(paths.Count==2 && store.Load().Single(x=>x.Id==original.Id).Attachments.SequenceEqual(paths),
                "cancelled attachment change");
            List<string> saved=null;
            var edit=AttachmentDialog(original.Title,paths,x=>{saved=x;return true;});
            Buttons(edit.Content).Last(b=>Equals(b.Content,"移除")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Press(edit.Actions,"保存");
            Ensure(saved.Single()==paths[0] && paths.Count==2,"remove only the selected link");
            var editor=Make("编辑任务",null,525,770);
            Entry submitted=null;
            FillEditor(editor,original,true,e=>{submitted=e;return true;});
            Ensure(Buttons(editor.Actions).Any(b=>Equals(b.Content,"附件  2")),"editor path count");
            Press(editor.Actions,"保存");
            Ensure(submitted.Attachments.SequenceEqual(paths) && submitted.Attachments!=paths,"editor copies links");
            var duplicate=new ReviewItem{Input=new Candidate(),Action=Resolution.New,Task=original.Copy()};
            bool blocked=false;
            try{Resolve(items,new List<ReviewItem>{duplicate});}catch(FormatException){blocked=true;}
            Ensure(blocked,"do not silently discard attachments during duplicate review");

            var incoming=new Entry{Title="补充议程",Attachments={paths[0].ToUpperInvariant(),@"D:\示例资料\日程表.xlsx"}};
            var source=new List<Entry>{original,incoming};
            var ids=new HashSet<string>(source.Select(e=>e.Id));
            var combined=Workflow.Combine(source,ids,original).Single();
            var updated=Workflow.Update(original,incoming,"complete",DateTime.Now);
            Ensure(combined.Attachments.Count==3 && combined.Attachments.SequenceEqual(updated.Attachments)
                && updated.DoneAt.HasValue && original.Attachments.Count==2 && incoming.Attachments.Count==2,
                "both kinds of merge preserve distinct local paths");
            incoming.Attachments=Enumerable.Range(0,TaskAttachments.Limit).Select(i=>@"D:\资料\"+i+".txt").ToList();
            var full=AttachmentDialog(incoming.Title,incoming.Attachments,x=>true);
            Ensure(!Buttons(full.Actions).Single(b=>Equals(b.Content,"添加文件")).IsEnabled &&
                   !Buttons(full.Actions).Single(b=>Equals(b.Content,"引用已有")).IsEnabled,"attachment limit");
            full.Win.Close();
            bool refused=false;
            try{Workflow.Combine(source,ids,original);}catch(FormatException){refused=true;}
            Ensure(refused && original.Attachments.Count==2 && incoming.Attachments.Count==TaskAttachments.Limit,
                "merging too many links must not lose files");
            var copy=original.Copy();
            copy.Attachments=saved;
            Ensure(Save(items.Select(e=>e==original?copy:e).ToList()),"save links");
            Restore(false);
            Ensure(store.Load().Single(e=>e.Id==original.Id).Attachments.SequenceEqual(paths),"undo link removal");
            Restore(true);
            Ensure(store.Load().Single(e=>e.Id==original.Id).Attachments.SequenceEqual(saved),"redo link removal");
            Restore(false);
            Console.WriteLine("Attachment layout, search, cancel, merge, limits and undo OK");
        }
    }
}
