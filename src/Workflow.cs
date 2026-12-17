using System;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace WeChatTaskAssistant
{
    // Projects are collections of independent tasks. Changing the project never
    // changes a task's owner, reminder, status or persistent identity.
    internal static class Workflow
    {
        public static string Name(string name)
        {
            return Regex.Replace((name??"").Normalize(NormalizationForm.FormKC).Trim(),@"\s+"," ");
        }
        public static string[] Projects(IEnumerable<Entry> items)
        {
            return items.Where(x=>!x.Inbox).Select(x=>Name(x.Project)).Where(x=>x.Length>0)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        public static string Canonical(string project,IEnumerable<string> names)
        {
            string value=Name(project);
            return names.FirstOrDefault(x=>String.Equals(x,value,StringComparison.OrdinalIgnoreCase))??value;
        }
        public static int Percent(IEnumerable<Entry> entries)
        {
            int count=0,done=0;
            foreach(var e in entries){if(e.Cancelled)continue; count++;if(e.DoneAt!=null)done++;}
            return count==0?0:(int)Math.Round(done*100.0/count,MidpointRounding.AwayFromZero);
        }
        static string TrimNote(string text)
        {
            if(text.Length<=500)return text;
            return text.Substring(0,char.IsHighSurrogate(text[498])?498:499)+"…";
        }
        public static void Note(Entry e,string text)
        {
            if(string.IsNullOrWhiteSpace(text))return;
            if(e.History==null)e.History=new List<ProgressNote>();
            e.History.Add(new ProgressNote{At=DateTime.Now,Text=TrimNote(text.Trim())});
            if(e.History.Count>60)e.History.RemoveRange(0,e.History.Count-60);
        }
        static string Date(DateTime? date)
        {
            if(!date.HasValue)return "未设置";
            return date.Value.ToString(date.Value.TimeOfDay==TimeSpan.Zero?"yyyy/MM/dd":"yyyy/MM/dd HH:mm");
        }
        static string Status(Entry e){return e.Cancelled?"已取消":e.DoneAt.HasValue?"已完成":"已重新打开";}
        static string Summary(Entry a,Entry b)
        {
            var changes=new List<string>();
            if(a.DoneAt.HasValue!=b.DoneAt.HasValue || a.Cancelled!=b.Cancelled) changes.Add(Status(b));
            if(a.Title!=b.Title) changes.Add("原任务名「"+a.Title+"」");
            if(Name(a.Project)!=Name(b.Project))changes.Add(string.IsNullOrEmpty(b.Project)?"移出「"+a.Project+"」":
                (string.IsNullOrEmpty(a.Project)?"加入「"+b.Project+"」":"从「"+a.Project+"」移至「"+b.Project+"」"));
            if(a.Due!=b.Due)changes.Add("截止时间由 "+Date(a.Due)+" 改为 "+Date(b.Due));
            if((a.Person??"")!=(b.Person??""))changes.Add(string.IsNullOrWhiteSpace(b.Person)?"清除联系人":"联系人改为 "+b.Person);
            if(a.Kind!=b.Kind)changes.Add("移至"+(b.Kind=="todo"?"我来做":b.Kind=="follow"?"等我跟进":"待确认"));
            if(a.Remind!=b.Remind && !b.DoneAt.HasValue && b.Remind.HasValue)
                changes.Add("提醒设为 "+Date(b.Remind));
            return String.Join("  ·  ",changes);
        }
        // Build a snapshot before committing, so a failed write cannot leak edits
        // or duplicate history in a retry. Imported history remains intact.
        public static List<Entry> Tracked(List<Entry> previous,List<Entry> proposed)
        {
            var lookup=previous.ToDictionary(x=>x.Id,StringComparer.Ordinal);
            var next=new List<Entry>(proposed.Count);
            foreach(var item in proposed){
                Entry old;
                if(lookup.TryGetValue(item.Id,out old)){
                    if(Object.ReferenceEquals(old,item)){next.Add(old);continue;}
                    var e=item.Copy();
                    Note(e,Summary(old,e));next.Add(e);
                }else next.Add(item);
            }
            return next;
        }
        public static List<Entry> Assign(IEnumerable<Entry> items,HashSet<string> ids,string project)
        {
            return items.Select(x=>{
                if(!ids.Contains(x.Id))return x;
                var e=x.Copy(); e.Project=project;return e;
            }).ToList();
        }

        static void MergeAttachments(Entry target,Entry source)
        {
            foreach(var path in source.Attachments){
                if(target.Attachments.Contains(path,StringComparer.OrdinalIgnoreCase))continue;
                if(target.Attachments.Count>=TaskAttachments.Limit)
                    throw new FormatException("合并后附件将超过 "+TaskAttachments.Limit+" 个。请移除部分附件或保留为独立任务。");
                target.Attachments.Add(path);
            }
        }
        // Only used for a user-confirmed manual merge. Preserve the primary
        // task's fields and fold the remaining events into its bounded timeline.
        public static List<Entry> Combine(List<Entry> items,HashSet<string> ids,Entry primary)
        {
            if(!ids.Contains(primary.Id)||ids.Count<2)throw new ArgumentException("请至少选中两项任务。");
            var others=items.Where(x=>ids.Contains(x.Id)&&x.Id!=primary.Id).ToList();
            var keep=primary.Copy();
            foreach(var task in others){
                MergeAttachments(keep,task);
                if(task.History!=null)keep.History.AddRange(task.History);
            }
            keep.History=keep.History.OrderByDescending(x=>x.At).Take(59).Reverse().ToList();
            Note(keep,"合入 "+others.Count+" 项任务  ·  "+string.Join("、",others.Select(x=>x.Title)));
            return items.Where(x=>!ids.Contains(x.Id)).Concat(new[]{keep}).ToList();
        }
        public static Candidate AsCandidate(Entry e)
        {
            return new Candidate{Title=e.Title,Person=e.Person,Kind=e.Kind,Due=e.Due,Project=e.Project};
        }
        public static Entry Update(Entry old,Entry incoming,string action,DateTime now)
        {
            var e=old.Copy();
            MergeAttachments(e,incoming);
            if(action=="complete"||action=="cancel") {
                e.DoneAt=now; e.Cancelled=action=="cancel"; e.Remind=null;
                return e;
            }
            if(incoming.Due.HasValue && incoming.Due!=e.Due) {
                e.Due=incoming.Due; e.Remind=incoming.Remind;
            }
            if((String.IsNullOrWhiteSpace(e.Person)||e.Person=="对方") && !string.IsNullOrWhiteSpace(incoming.Person))e.Person=incoming.Person;
            if(string.IsNullOrWhiteSpace(e.Project))e.Project=incoming.Project;
            if(e.Kind=="check" && incoming.Kind!="check")e.Kind=incoming.Kind;
            if(Summary(old,e)=="")Note(e,"再次确认任务");
            return e;
        }
    }
}
