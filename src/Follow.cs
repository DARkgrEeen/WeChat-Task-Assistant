using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace WeChatTaskAssistant
{
    internal static class Attention
    {
        private const string Stamp = @"\d{4}[-./]\d{2}[-./]\d{2}(?: \d{2}:\d{2})?";
        private static readonly Regex DateChange = new Regex(
            @"(?:^|  ·  )截止时间由 (?<from>" + Stamp + @") 改为 (?<to>" + Stamp + @")(?=$|  ·  )");
        private static readonly string[] Formats = { "yyyy/MM/dd", "yyyy/MM/dd HH:mm" };

        // A date without an hour remains valid throughout that day.
        internal static DateTime End(DateTime due)
        {
            return due.TimeOfDay == TimeSpan.Zero ? due.AddTicks(TimeSpan.TicksPerDay - 1) : due;
        }

        // Use the structured deadline changes recorded by Workflow.Tracked.
        // A first assignment, an earlier date or a reminder snooze is not a delay.
        private static bool Delayed(string text)
        {
            if (text == null || !text.Contains("截止时间由")) return false;
            var match = DateChange.Match(text);
            DateTime from, to;
            return match.Success &&
                DateTime.TryParseExact(match.Groups["from"].Value.Replace('-', '/').Replace('.', '/'), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out from) &&
                DateTime.TryParseExact(match.Groups["to"].Value.Replace('-', '/').Replace('.', '/'), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out to) &&
                End(to) > End(from);
        }

        public static string Reason(Entry e, DateTime now)
        {
            if (e == null || e.Inbox || e.Cancelled || e.DoneAt.HasValue) return "";
            var reasons = new List<string>();
            if (e.Due.HasValue)
            {
                var remaining = End(e.Due.Value) - now;
                if (remaining < TimeSpan.Zero) reasons.Add("已逾期");
                else if (e.Due.Value.Date == now.Date) reasons.Add("今天到期");
                else if (remaining <= TimeSpan.FromDays(1)) reasons.Add("24 小时内到期");
                else if (e.Remind > End(e.Due.Value)) reasons.Add("提醒晚于截止时间");
            }
            if (e.Remind <= now) reasons.Add(e.Kind == "follow" ? "该跟进了" : "提醒已到");

            int delays = 0;
            DateTime updated = e.LastFollow > e.Created ? e.LastFollow.Value : e.Created;
            if (e.History != null)
                foreach (var note in e.History)
                {
                    if (note == null || string.IsNullOrWhiteSpace(note.Text)) continue;
                    if (Delayed(note.Text)) delays++;
                    if (note.At > updated && !note.Text.StartsWith("提醒设为 ", StringComparison.Ordinal))
                        updated = note.At;
                }

            int waiting = (now - (e.LastFollow ?? e.Created)).Days;
            if (e.Kind == "follow" && waiting >= 2) reasons.Add(waiting + " 天未跟进");
            if (delays >= 2) reasons.Add("已延期 " + delays + " 次");
            if ((now - updated).Days >= 7 && !(e.Kind == "follow" && waiting >= 2))
                reasons.Add((now - updated).Days + " 天未更新");
            if (!e.Remind.HasValue && !e.Due.HasValue) reasons.Add("无提醒和截止时间");
            else if (!e.Remind.HasValue) reasons.Add("未设提醒");
            else if (!e.Due.HasValue) reasons.Add("未设截止时间");
            return string.Join("  ·  ", reasons);
        }
    }

    // Follow-up changes are local snapshots; the only write goes through Board.Put.
    internal static class Follow
    {
        public static DateTime NextWeekday(DateTime now)
        {
            DateTime next = now.Date.AddDays(1).AddHours(9);
            while (next.DayOfWeek == DayOfWeek.Saturday || next.DayOfWeek == DayOfWeek.Sunday)
                next = next.AddDays(1);
            return next;
        }

        // Aim for tomorrow morning. For an imminent deadline, remind again
        // fifteen minutes beforehand or at the deadline if already closer.
        public static DateTime Next(Entry task, DateTime now)
        {
            DateTime next = now.Date.AddDays(1).AddHours(9);
            if (task.Due.HasValue && Attention.End(task.Due.Value) > now)
            {
                DateTime limit = task.Due.Value;
                if (limit.TimeOfDay == TimeSpan.Zero)
                {
                    DateTime morning = limit.AddHours(9);
                    if (morning > now) return morning < next ? morning : next;
                    DateTime end = limit.AddHours(23).AddMinutes(59);
                    if (now >= end) return next;
                    return end - now < TimeSpan.FromHours(1) ? end : now.AddHours(1);
                }
                if (limit > now && limit <= next)
                {
                    DateTime ahead = limit.AddMinutes(-15);
                    return ahead > now ? ahead : limit;
                }
            }
            return next;
        }

        public static Entry Update(Entry original, DateTime now, DateTime? next, bool contacted, bool received, string memo)
        {
            if (original == null || original.Inbox || original.DoneAt.HasValue || original.Cancelled)
                throw new FormatException("这条任务已归档或尚未确认，无法记录跟进。");
            var result = original.Copy();
            if (received)
            {
                result.DoneAt = now;
                result.Remind = null;
                Workflow.Note(result, "已收到对方回复，完成跟进");
            }
            else
            {
                if (!next.HasValue || next.Value <= now)
                    throw new FormatException("请选择将来的跟进时间。");
                result.Remind = next;
                if (contacted)
                {
                    result.LastFollow = now;
                    result.FollowCount = Math.Max(0, result.FollowCount) + 1;
                    Workflow.Note(result, "已催第 " + result.FollowCount + " 次");
                }
            }
            Workflow.Note(result, memo);
            return result;
        }

        // The user may have edited or closed individual tasks from the alert.
        // Match by id AND original reminder instant so stale rows cannot undo that work.
        public static List<Entry> Postpone(List<Entry> current, IList<Entry> shown, DateTime now, bool snooze)
        {
            var shownAt = shown.ToDictionary(x => x.Id, x => x.Remind, StringComparer.Ordinal);
            return current.Select(x => {
                DateTime? old;
                if (x.Inbox || x.DoneAt.HasValue || x.Cancelled || !shownAt.TryGetValue(x.Id, out old)
                    || !old.HasValue || old != x.Remind || old > now) return x;
                var changed = x.Copy();
                changed.Remind = snooze ? now.AddMinutes(10) :
                    x.Kind == "follow" ? (DateTime?)Next(x, now) : null;
                return changed;
            }).ToList();
        }
    }

    internal partial class Board
    {
        static string FollowHistory(Entry x)
        {
            return x.LastFollow.HasValue
                ? "已催 " + x.FollowCount + " 次    ·    上次跟进 " + x.LastFollow.Value.ToString("M月d日 HH:mm")
                : "尚未记录催办";
        }

        void FollowUp(Entry x)
        {
            if (x == null || x.Inbox || x.DoneAt.HasValue || x.Cancelled) return;
            var u = Make("跟进任务", "这里只记录你已做的跟进，不会向联系人发消息。", 550, 650);
            var p = u.Content;
            var box = Box(p, 0);
            Add(box, Txt(x.Title, 16, Ink, true));
            var info = new List<string>();
            if (!string.IsNullOrWhiteSpace(x.Person)) info.Add(x.Person);
            if (!string.IsNullOrWhiteSpace(x.Project)) info.Add(x.Project);
            info.Add(x.Due.HasValue ? "截止 " + When(x.Due) : "未设截止时间");
            Add(box, Txt(string.Join("   ·   ", info), 13, Late(x) ? Red : Muted), 6);
            Add(box, Txt(FollowHistory(x), 13, Accent), 6);

            DateTime now = DateTime.Now;
            DateTime proposed = x.Remind > now ? x.Remind.Value : Follow.Next(x, now);
            if (proposed.Ticks / TimeSpan.TicksPerMinute <= now.Ticks / TimeSpan.TicksPerMinute)
                proposed = now.AddMinutes(1);
            var reminder = new Moment(p, "提醒我下次跟进  ·  可自选日期和时间，只选日期时上午 9 点提醒", proposed);
            var options = Add(p, new WrapPanel());
            var memo = Input(p, "补充进展  ·  可选，保存到时间线", "", 500);
            memo.TextWrapping = TextWrapping.Wrap;
            memo.MaxLines = 3;
            memo.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            var error = Add(p, Txt("", 13, Red), 9);
            Action<DateTime> choose = date => { reminder.Set(date); error.Text = ""; };
            Choice(options, "1 小时后", () => choose(DateTime.Now.AddHours(1)));
            Choice(options, "明早 9 点", () => choose(DateTime.Today.AddDays(1).AddHours(9)));
            Choice(options, "下个工作日 9 点", () => choose(Follow.NextWeekday(DateTime.Now)));
            ((Button)options.Children[options.Children.Count - 1]).ToolTip = "按周一到周五计算，不含节假日调休";
            Choice(options, "3 天后 9 点", () => choose(DateTime.Today.AddDays(3).AddHours(9)));

            Action<bool, bool> submit = (contacted, received) => {
                try
                {
                    DateTime? next = received ? null : reminder.Value(true);
                    var at = DateTime.Now;
                    var updated = Follow.Update(x, at, next, contacted, received, memo.Text);
                    if (x.Due.HasValue && Attention.End(x.Due.Value) > at && next > Attention.End(x.Due.Value) &&
                        MessageBox.Show(u.Win, "下次提醒晚于截止时间，仍要保留这个提醒时间吗？", "提醒晚于期限",
                            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    if (Put(updated)) u.Win.Close();
                }
                catch (FormatException ex) { error.Text = ex.Message; }
            };
            u.Action("已催，安排下次", () => submit(true, false), true);
            u.Action("只改提醒", () => submit(false, false));
            u.Action("取消", () => u.Win.Close());
            u.Action("已收到，完成", () => submit(false, true), false, true).Foreground = Color(Accent);
            Show(u);
        }
    }
}
