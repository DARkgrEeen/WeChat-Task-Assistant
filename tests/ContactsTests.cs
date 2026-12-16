using System;
using System.Collections.Generic;
using System.Linq;

namespace WeChatTaskAssistant
{
    public static class ContactsTests
    {
        static void Check(bool pass, string what)
        {
            if (!pass) throw new Exception("联系人测试未通过，" + what);
        }

        static void Reject(IEnumerable<Entry> data, string from, string to)
        {
            try { Contacts.Rename(data, from, to); }
            catch (FormatException) { return; }
            throw new Exception("统一称呼不应接受 " + from + " → " + to);
        }

        public static void Run()
        {
            const string name = "林经理";
            var now = new DateTime(2026, 12, 16, 14, 0, 0);
            var follow = new Entry { Person = name, Kind = "follow", Title = "确认合同", Project = "内部代号",
                Created = now.AddDays(-10), LastFollow = now.AddDays(-3), FollowCount = 2,
                Due = now.AddDays(1), Remind = now.AddHours(1) };
            follow.History.Add(new ProgressNote { At = now, Text = "内部备注" });
            var mine = new Entry { Person = " 林经理 ", Kind = "todo", Title = "整理附件", Due = now.Date };
            var other = new Entry { Person = "林总", Kind = "follow", Title = "核对收据" };
            var done = new Entry { Person = name, Kind = "follow", Title = "归档任务", DoneAt = now };
            var inbox = new Entry { Person = name, Kind = "follow", Title = "收件任务", Inbox = true };
            var check = new Entry { Person = name, Kind = "check", Title = "分配场地" };
            var cancelled = new Entry { Person = name, Kind = "follow", Title = "取消任务", Cancelled = true, DoneAt = now };
            var unknown = new Entry { Person = "对方", Kind = "follow", Title = "不明任务" };
            var data = new List<Entry> { follow, mine, other, done, inbox, check, cancelled, unknown,
                new Entry { Person = null }, new Entry { Person = "王总", Inbox = true },
                new Entry { Person = "孙总", DoneAt = now }, new Entry { Person = "陈总", Cancelled = true } };
            Check(Contacts.Count(data) == 2, "仅统计有待办的明确联系人");
            foreach (var vague in new string[] { "", null, "对方", "未知", "@对方", "未明确联系人", "？", "  ", "群聊" })
            {
                Reject(data, vague, name);
                Reject(data, name, vague);
                Check(Contacts.Draft(data, vague, Contacts.Tone.List) == "", "禁止生成泛称沟通内容");
            }
            Reject(data, name, new string('王', 101));
            Reject(data, name, " 林经理 ");
            var renamed = Contacts.Rename(data, name, "林总");
            Check(renamed.Count == data.Count && renamed.Select(e => e.Id).SequenceEqual(data.Select(e => e.Id)), "不合并或重排任务");
            Check(renamed.Count(x => x.Person == "林总") == 7 && Contacts.Count(renamed) == 1, "改写所有状态的同名联系人");
            Check(renamed[0].Remind == follow.Remind && renamed[0].Due == follow.Due && renamed[0].FollowCount == 2 &&
                renamed[0].LastFollow == follow.LastFollow && renamed[0].Project == follow.Project &&
                renamed[3].DoneAt == now && renamed[4].Inbox && renamed[6].Cancelled, "保留状态和跟进数据");
            renamed[0].History.Clear();
            Check(follow.History.Count == 1 && follow.Person == name && unknown.Person == "对方" && renamed[7].Person == "对方",
                "复制后更改，保留原数据和其他称呼");
            var all = Contacts.Draft(data, name, Contacts.Tone.List);
            Check(all.Contains(mine.Title) && all.Contains(follow.Title) && all.Contains(check.Title) &&
                all.Contains("2026年12月17日 14:00") && !all.Contains("00:00"), "分工与期限");
            foreach (var text in new[] { other.Title, done.Title, inbox.Title, cancelled.Title, unknown.Title, follow.Project, "内部备注" })
                Check(!all.Contains(text), "排除无关内容");
            var drafts = new HashSet<string>();
            foreach (var tone in new[] { Contacts.Tone.Formal, Contacts.Tone.Brief, Contacts.Tone.Gentle })
            {
                var draft = Contacts.Draft(data, name, tone);
                Check(draft.Contains(follow.Title) && !draft.Contains(mine.Title) && !draft.Contains(check.Title)
                    && !draft.Contains(other.Title) && drafts.Add(draft), "催办只含待跟进事项，语气不同");
                Check(Contacts.Draft(new[] { mine }, name, tone) == "", "没有跟进任务时不催办");
            }
            Check(Contacts.Waiting(new[] { follow, done, mine, inbox }, now) == "3 天未跟进", "上次跟进以来的自然日数");
            var waiting = new Entry { Kind = "follow", Created = now.AddDays(-7) };
            Check(Contacts.Waiting(new[] { waiting, follow }, now) == "最长 7 天未跟进", "没有跟进记录时从创建日算起");
            waiting.LastFollow = now;
            Check(Contacts.Waiting(new[] { waiting }, now) == "今天已跟进" &&
                Contacts.Waiting(new[] { mine, done, inbox }, now) == "", "当天跟进和无待跟进状态");
            var many = Enumerable.Range(0, 24).Select(i => new Entry { Title = "任务" + i, Kind = "follow", Person = name });
            var page = Contacts.ForMessage(many, name, Contacts.Tone.Formal).Skip(Contacts.PageSize).Take(Contacts.PageSize);
            Check(page.Count() == 10 && page.First().Title == "任务10" && page.Last().Title == "任务19", "按当前清单分页");
        }
    }
}
