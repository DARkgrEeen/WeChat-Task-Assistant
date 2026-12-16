using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace WeChatTaskAssistant
{
    internal static class Contacts
    {
        static readonly HashSet<string> Unclear = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "", "对方", "我", "本人", "自己", "我方", "你", "您", "他", "她", "他们", "大家", "所有人",
            "联系人", "未知联系人", "未知", "未命名", "未填写", "未设置", "未指定", "未明确联系人", "未确认",
            "待确认", "待定", "其他", "无", "不详", "群友", "群聊", "同事", "客户", "负责人", "对方（待确认）",
            "对方(待确认)", "对方消息", "未知发言人", "未识别", "unknown", "null", "n/a"
        };

        internal static bool Active(Entry e)
        {
            return e != null && !e.Inbox && !e.DoneAt.HasValue && !e.Cancelled;
        }
        internal static string Name(string raw)
        {
            var name = (raw ?? "").Trim();
            var key = name.TrimStart('@','＠').Trim();
            return Unclear.Contains(key) || name.Any(char.IsControl) || !key.Any(char.IsLetterOrDigit) ? "" : name;
        }
        internal static int Count(IEnumerable<Entry> entries)
        {
            return entries.Where(Active).Select(e => Name(e.Person)).Where(n => n.Length > 0)
                .Distinct(StringComparer.Ordinal).Count();
        }

        // Use the same exact-name rule for preview, confirmation and mutation.
        // The operation deliberately includes hidden, archived and inbox entries.
        internal static List<Entry> Rename(IEnumerable<Entry> entries, string before, string after)
        {
            var old = Name(before);
            var name = Name(after);
            if (old.Length == 0 || name.Length == 0) throw new FormatException("请填写具体姓名或称呼，不能使用“对方”等泛称。");
            if (name.Length > 100) throw new FormatException("称呼最多 100 个字符。");
            if (old == name) throw new FormatException("新称呼与原称呼相同。");
            return entries.Select(e => {
                if (Name(e.Person) != old) return e;
                var changed = e.Copy();
                changed.Person = name;
                return changed;
            }).ToList();
        }

        internal static string Waiting(IEnumerable<Entry> tasks, DateTime now)
        {
            var follow = tasks.Where(e => Active(e) && e.Kind == "follow").ToList();
            if (follow.Count == 0) return "";
            var oldest = follow.Min(e => (e.LastFollow ?? e.Created).Date);
            int days = Math.Max(0, (now.Date - oldest).Days);
            if (days == 0) return follow.All(e => e.LastFollow.HasValue) ? "今天已跟进" : "今天新增待跟进";
            return (follow.Count > 1 ? "最长 " : "") + days + " 天未跟进";
        }

        internal enum Tone { List, Formal, Brief, Gentle }
        internal const int PageSize = 10;
        internal static List<Entry> ForMessage(IEnumerable<Entry> tasks, string person, Tone tone)
        {
            string name = Name(person);
            if (name.Length == 0) return new List<Entry>();
            return tasks.Where(e => Active(e) && Name(e.Person) == name &&
                (tone == Tone.List || e.Kind == "follow")).ToList();
        }
        internal static string Draft(IEnumerable<Entry> tasks, string person, Tone tone)
        {
            var selected = ForMessage(tasks, person, tone);
            if (selected.Count == 0) return "";
            string name = Name(person);
            string intro;
            switch (tone)
            {
                case Tone.List: intro = name + "，想和你核对一下这些安排。"; break;
                case Tone.Formal: intro = name + "，您好！烦请您反馈以下事项的进展和预计完成时间，谢谢。"; break;
                case Tone.Brief: intro = name + "，这些事进展如何？"; break;
                case Tone.Gentle: intro = name + "，打扰了。方便时能否告诉我下面事项的进展？需要我配合的话，随时告诉我。"; break;
                default: throw new ArgumentOutOfRangeException("tone");
            }
            var lines = new List<string>{ intro };
            foreach (var group in selected.GroupBy(e => e.Kind == "todo" ? 0 : e.Kind == "follow" ? 1 : 2).OrderBy(g => g.Key))
            {
                if (tone == Tone.List)
                    lines.Add("\r\n" + new[] { "我来处理", "想请你反馈进度", "需要一起确认" }[group.Key]);
                foreach (var task in group)
                {
                    string due = "";
                    if (task.Due.HasValue)
                    {
                        var d = task.Due.Value;
                        due = "（" + d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy年M月d日" : "yyyy年M月d日 HH:mm",
                            CultureInfo.InvariantCulture) + "）";
                    }
                    lines.Add("• " + (task.Title ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim() + due);
                }
            }
            return string.Join("\r\n", lines);
        }
    }

    internal partial class Board
    {
        readonly Dictionary<string,bool> contactOpen = new Dictionary<string,bool>(StringComparer.Ordinal);

        void ShowContacts(StackPanel rows, List<Entry> shown)
        {
            var people = shown.Where(Contacts.Active).GroupBy(e => Contacts.Name(e.Person), StringComparer.Ordinal)
                .OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Min(Deadline))
                .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
            int offset = 0;
            void Append()
            {
                int end = Math.Min(offset + 20, people.Count);
                for (; offset < end; offset++)
                {
                    var group = people[offset];
                    var list = group.OrderBy(Deadline).ThenByDescending(x => x.Created).ToList();
                    ContactSection(rows, group.Key, list, offset);
                }
                if (offset == people.Count) return;
                Button more = null;
                more = Btn("加载更多联系人  ·  剩余 " + (people.Count - offset) + " 组", () => {
                    rows.Children.Remove(more);
                    Append();
                }, "Plain");
                rows.Children.Add(more);
            }
            Append();
        }

        void ContactSection(StackPanel rows, string name, List<Entry> list, int index)
        {
            var header = Add(rows, new DockPanel(), index == 0 ? 0 : 10);
            string label = name == "" ? "未明确联系人" : name;
            void Command(string title, Action click)
            {
                var b = Docked(header, Btn(title, click, "Plain"), Dock.Right);
                b.Foreground = Color(Accent);
                b.FontSize = 13;
                b.Padding = new Thickness(8, 6, 8, 6);
                b.VerticalAlignment = VerticalAlignment.Center;
            }
            if (organizing)
            {
                Command("全选 / 取消", () => {
                    var ids = list.Select(e => e.Id).ToArray();
                    if (ids.All(selected.Contains)) selected.ExceptWith(ids);
                    else selected.UnionWith(ids);
                    Refresh();
                });
            }
            else if (name.Length > 0)
            {
                Command("拟沟通内容", () => ContactDraft(name, list));
                Command("统一称呼", () => RenameContact(name));
            }
            var heading = new DockPanel();
            var arrow = Docked(heading, Icon("", Muted, 12), Dock.Left);
            arrow.Margin = new Thickness(0, 0, 10, 0);
            var details = Add(heading, new StackPanel());
            var titleBlock = Add(details, Txt(label, 16, Ink, true));
            titleBlock.TextWrapping = TextWrapping.NoWrap;
            titleBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            int todo = list.Count(e => e.Kind == "todo"), follow = list.Count(e => e.Kind == "follow");
            int check = list.Count - todo - follow;
            var description = new[] { todo > 0 ? "我来做 " + todo : "", follow > 0 ? "等我跟进 " + follow : "",
                check > 0 ? "待确认 " + check : "", Contacts.Waiting(list, DateTime.Now) };
            Add(details, Txt(string.Join("   ·   ", description.Where(t => t.Length > 0)), 12, Muted), 4);
            var children = Add(rows, new StackPanel());
            bool drawn = false;
            if (!contactOpen.TryGetValue(name, out bool expanded)) expanded = index < 5;
            void Display()
            {
                arrow.Text = expanded ? "\uE70D" : "\uE76C";
                children.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
                if (expanded && !drawn) { DrawTasks(children, list); drawn = true; }
            }
            var toggle = Add(header, Btn("", () => {
                expanded = !expanded;
                contactOpen[name] = expanded;
                Display();
            }, "Plain"));
            toggle.Content = heading;
            toggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            toggle.Padding = new Thickness(8, 10, 8, 10);
            toggle.ToolTip = name.Length == 0 ? "请在每条任务中单独填写具体联系人。" :
                label + "  ·  未跟进天数从上次跟进或任务创建当天算起";
            Display();
        }

        void RenameContact(string source)
        {
            var affected = items.Where(e => Contacts.Name(e.Person) == source).ToList();
            int archived = affected.Count(e => e.DoneAt.HasValue || e.Cancelled);
            int inbox = affected.Count(e => !e.DoneAt.HasValue && !e.Cancelled && e.Inbox);
            string scope = "全部 " + affected.Count + " 项，含归档 " + archived + " 项、收集箱 " + inbox + " 项";
            var u = Make("统一联系人称呼", "修改「" + source + "」名下的" + scope + "。范围不受当前搜索限制。", 480);
            Add(u.Content, Txt("新称呼  ·  可选择已有联系人或直接输入", 13, Muted));
            var target = Add(u.Content, new ComboBox { IsEditable = true, IsTextSearchEnabled = false, MinHeight = 36,
                MaxDropDownHeight = 210, ItemsSource = items.Select(x => Contacts.Name(x.Person))
                .Where(n => n != "" && n != source).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray() }, 6);
            var error = Add(u.Content, Txt("", 13, Red), 8);
            u.Action("核对更改", () => {
                try
                {
                    string name = Contacts.Name(target.Text);
                    var changed = Contacts.Rename(items, source, name);
                    int other = items.Count(e => Contacts.Name(e.Person) == name);
                    string question = "将「" + source + "」统一改为「" + name + "」？\n\n" + scope + "。"
                        + (other > 0 ? "目标称呼下已有 " + other + " 项，请确认是同一人。" : "")
                        + "\n任务仍各自独立，状态、期限和提醒保持不变。";
                    if (MessageBox.Show(u.Win, question, "确认统一称呼", MessageBoxButton.YesNo,
                        MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    if (Save(changed)) u.Win.Close();
                }
                catch (FormatException ex) { error.Text = ex.Message; }
            }, true);
            u.Action("取消", () => u.Win.Close());
            u.Win.ContentRendered += (s,e) => target.Focus();
            Show(u);
        }

        void ContactDraft(string name, List<Entry> list)
        {
            int follow = list.Count(e => e.Kind == "follow");
            var u = Make("拟沟通内容", name + "  ·  当前筛选 " + list.Count + " 项。" +
                (follow == 0 ? "没有需要催办的事项。" : "催办仅包含“等我跟进”的 " + follow + " 项。"), 525, 625);
            var bar = Add(u.Content, new DockPanel());
            var tones = Docked(bar, new ComboBox { Width = 152, SelectedIndex = 0,
                ItemsSource = follow > 0 ? new[] { "沟通清单", "正式催办", "简短催办", "委婉催办" } : new[] { "沟通清单" } }, Dock.Left);
            tones.SelectedIndex = 0;
            var next = Docked(bar, Btn("下一页", null, "Plain"), Dock.Right);
            var at = Docked(bar, Txt("", 12, Muted), Dock.Right);
            var prev = Docked(bar, Btn("上一页", null, "Plain"), Dock.Right);
            bar.LastChildFill = false;
            var text = Add(u.Content, new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 300, IsUndoEnabled = false }, 10);
            const string note = "可直接编辑。仅在点击复制后写入剪贴板，不会自动发送或记录为已跟进。";
            var status = Add(u.Content, Txt(note, 13, Muted), 10);
            var drafts = new Dictionary<long,string>();
            int current = 0;
            long key = -1;
            void ShowPage(int target)
            {
                if (key >= 0) drafts[key] = text.Text;
                var tone = (Contacts.Tone)tones.SelectedIndex;
                var matching = Contacts.ForMessage(list, name, tone);
                int size = Contacts.PageSize;
                int count = (matching.Count + size - 1) / size;
                current = Math.Max(0, Math.Min(target, count - 1));
                key = (long)current * 4 + (int)tone;
                text.Text = drafts.TryGetValue(key, out var value) ? value :
                    Contacts.Draft(matching.Skip(current * size).Take(size), name, tone);
                text.ScrollToHome();
                at.Text = (current + 1) + " / " + count;
                prev.IsEnabled = current > 0;
                next.IsEnabled = current + 1 < count;
                prev.Visibility = next.Visibility = at.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
                status.Text = note;
            }
            tones.SelectionChanged += (s,e) => ShowPage(0);
            prev.Click += (s,e) => ShowPage(current - 1);
            next.Click += (s,e) => ShowPage(current + 1);
            text.TextChanged += (s,e) => status.Text = note;
            ShowPage(0);
            u.Action("复制本页", () => {
                if (string.IsNullOrWhiteSpace(text.Text)) { status.Text = "请先填写要复制的内容。"; return; }
                try { Clipboard.SetText(text.Text); status.Text = "已复制本页。请核对收件人后自行粘贴发送。"; }
                catch (System.Runtime.InteropServices.ExternalException) { status.Text = "剪贴板正被占用，请稍后再试。"; }
            }, true);
            u.Action("关闭", () => u.Win.Close());
            Show(u);
        }
    }
}
