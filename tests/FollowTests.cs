using System;
using System.Collections.Generic;
using System.Linq;

namespace WeChatTaskAssistant
{
    public static class FollowTests
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception("跟进测试失败，" + message);
        }

        static Entry Move(Entry x, DateTime due)
        {
            var change = x.Copy();
            change.Due = due;
            return Workflow.Tracked(new List<Entry> { x }, new List<Entry> { change }).Single();
        }

        public static void Run()
        {
            var now = new DateTime(2026, 12, 18, 15, 10, 0); // 星期五
            var tomorrow = now.Date.AddDays(1).AddHours(9);
            var monday = now.Date.AddDays(3).AddHours(9);
            Check(Follow.NextWeekday(now) == monday, "星期五的下个工作日");
            Check(Follow.NextWeekday(now.AddDays(1)) == monday, "星期六的下个工作日");
            Check(Follow.NextWeekday(now.AddDays(2)) == monday, "星期日的下个工作日");
            Check(Follow.NextWeekday(monday) == monday.AddDays(1), "星期一的下个工作日");

            var follow = new Entry { Title = "等小林提供报价", Kind = "follow", Person = "小林",
                Created = now.AddDays(-3), Due = now.AddDays(5), Remind = now, Project = "星河项目" };
            var chased = Follow.Update(follow, now, monday, true, false, "对方约好周一回复");
            Check(chased.FollowCount == 1 && chased.LastFollow == now && chased.Remind == monday, "计次与下次提醒");
            Check(chased.Due == follow.Due && chased.Kind == follow.Kind && chased.Person == follow.Person &&
                chased.Title == follow.Title && chased.Project == follow.Project && chased.Id == follow.Id, "保留原任务和交付期限");
            Check(chased.History.Any(x => x.Text.Contains("已催")) && chased.History.Any(x => x.Text.Contains("周一回复")), "保留催办记录");
            Check(follow.History.Count == 0 && follow.Remind == now && !follow.LastFollow.HasValue && follow.FollowCount == 0,
                "没有直接改写旧记录");
            var adjusted = Follow.Update(chased, now.AddHours(1), tomorrow, false, false, "");
            Check(adjusted.FollowCount == 1 && adjusted.LastFollow == now && adjusted.Remind == tomorrow,
                "只调整提醒不能虚增跟进次数");
            var again = Follow.Update(adjusted, tomorrow, monday, true, false, null);
            Check(again.FollowCount == 2 && again.LastFollow == tomorrow && again.Due == follow.Due, "多次记录");
            var finished = Follow.Update(again, monday, null, false, true, "收到");
            Check(finished.DoneAt == monday && !finished.Cancelled && finished.Remind == null && finished.FollowCount == 2,
                "已收到的任务停止提醒");
            foreach (var invalid in new DateTime?[] { null, now, now.AddSeconds(-1) })
            {
                bool rejected = false;
                try { Follow.Update(follow, now, invalid, true, false, ""); }
                catch (FormatException) { rejected = true; }
                Check(rejected, "禁止空时间或过去时间");
            }

            var today = follow.Copy();
            today.Due = now.Date;
            Check(Follow.Next(today, now) == now.AddHours(1), "今天已过上午九点的整日任务");
            Check(Follow.Next(today, now.Date.AddHours(8)) == now.Date.AddHours(9), "今天尚未到九点的整日任务");
            Check(Follow.Next(today, now.Date.AddHours(23).AddMinutes(58)) == now.Date.AddHours(23).AddMinutes(59), "临近午夜");
            today.Due = now.AddMinutes(8);
            Check(Follow.Next(today, now) == today.Due, "不足十五分钟，按截止时刻提醒");
            today.Due = now.AddHours(2);
            Check(Follow.Next(today, now) == now.AddMinutes(105), "早于明天的交付期限");
            today.Due = now.AddDays(-1);
            Check(Follow.Next(today, now) == tomorrow, "已逾期仍继续跟进");
            today.Due = null;
            Check(Follow.Next(today, now) == tomorrow, "无截止时间也继续跟进");

            var todo = new Entry { Title = "整理报价", Kind = "todo", Remind = now.AddHours(-1) };
            var inbox = new Entry { Title = "未确认的内容", Kind = "follow", Inbox = true, Remind = now };
            var other = new Entry { Title = "不在本次提醒内", Kind = "follow", Remind = now };
            var shown = new List<Entry> { follow, todo, inbox };
            var data = new List<Entry> { follow, todo, inbox, other };
            var ack = Follow.Postpone(data, shown, now, false);
            Check(ack[0].Remind == tomorrow && !ack[0].LastFollow.HasValue && ack[0].FollowCount == 0,
                "知道了保留跟进提醒，不等于已催");
            Check(ack[1].Remind == null && ack[1].DoneAt == null && ack[2] == inbox && ack[3] == other,
                "普通任务只清提醒，跳过收件箱和未显示任务");
            var snooze = Follow.Postpone(data, shown, now, true);
            Check(snooze[0].Remind == now.AddMinutes(10) && snooze[1].Remind == now.AddMinutes(10), "稍后再提醒");
            var saved = Follow.Postpone(new List<Entry> { chased }, shown, now, false);
            Check(saved[0] == chased && saved[0].Remind == monday, "逐项改好时间后不受弹窗批量操作影响");
            saved = Follow.Postpone(new List<Entry> { finished }, shown, now, true);
            Check(saved[0] == finished && !saved[0].Remind.HasValue, "已完成项不被重新激活");

            Check(Attention.Reason(follow, now).Contains("3 天未跟进"), "首次催办缺失");
            Check(Attention.Reason(chased, now) == "", "已催且已安排下次");
            Check(Attention.Reason(chased, now.AddDays(2)).Contains("2 天未跟进"), "等待两天");
            Check(Attention.Reason(finished, now) == "" && Attention.Reason(inbox, now) == "" &&
                Attention.Reason(new Entry { Cancelled = true }, now) == "" && Attention.Reason(null, now) == "", "排除收件箱与归档");
            var plan = new Entry { Created = now.AddDays(-8), Remind = tomorrow, Due = monday };
            Check(Attention.Reason(plan, now).Contains("8 天未更新"), "长期无进展");
            plan.History.Add(new ProgressNote { At = now, Text = "提醒设为 2026/12/19 09:00" });
            Check(Attention.Reason(plan, now).Contains("未更新"), "提醒顺延不算业务进展");
            plan.History.Add(new ProgressNote { At = now, Text = "合同送审" });
            Check(Attention.Reason(plan, now) == "", "已补充进展");
            plan.Due = now.AddHours(24);
            Check(Attention.Reason(plan, now).Contains("24 小时"), "即将到期");
            plan.Due = now.Date;
            Check(Attention.Reason(plan, now).Contains("今天到期") && !Attention.Reason(plan, now).Contains("逾期"), "仅指定日期");
            plan.Due = now.AddMinutes(-1);
            Check(Attention.Reason(plan, now).Contains("逾期"), "超时");
            plan.Remind = null;
            Check(Attention.Reason(plan, now).Contains("提醒"), "无提醒");
            plan.Due = null; plan.Remind = tomorrow;
            Check(Attention.Reason(plan, now).Contains("截止"), "无期限");
            var moved = Move(plan, monday);
            moved = Move(moved, monday.AddDays(1));
            moved = Move(moved, monday);
            Check(!Attention.Reason(moved, now).Contains("延期"), "初次定期与提前不计延期");
            moved = Move(moved, monday.AddDays(2));
            Check(Attention.Reason(moved, now).Contains("延期 2 次"), "识别连续延期");
        }
    }
}
