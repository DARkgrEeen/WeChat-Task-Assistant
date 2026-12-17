using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WeChatTaskAssistant
{
    // Both modes start from the edited selection. A document has no implicit
    // sender or recipient. Keep list markers, status and table cells for AI.
    internal static class DocumentTasks
    {
        const int MaxInput = 24000, MaxLines = 160, MaxLine = 4096;
        static readonly char[] Breaks = "。！？；.!?;，, \t".ToCharArray();
        static readonly Regex Self = new Regex(@"^(我|本人|自己|me)$", RegexOptions.IgnoreCase);
        static readonly Regex Dialogue = new Regex(
            @"^(?!周[一二三四五六日末]|汇总|小组|小结|(?i:task|todo|owner|status)[:：])(?<who>我|本人|自己|[Mm][Ee]|对方|[小老][\u3400-\u9fff]|[\u3400-\u9fff]{1,3}(?:经理|老师|主任|总|姐|哥|工)|" +
            @"[赵钱孙李周吴郑王冯陈褚卫蒋沈韩杨朱秦许何吕张孔曹华金魏陶姜谢邹苏潘范彭马林钟刘邓胡黄徐高罗萧郭宋梁唐肖董袁][\u3400-\u9fff]{1,2}|" +
            @"[A-Za-z][A-Za-z0-9_.-]{0,15}(?=\s*[:：]\s*(?:请|麻烦|我|你|您|记得)))\s*[:：]\s*(?<text>.+)$");

        internal static List<ChatLine> Lines(string text)
        {
            if ((text ?? "").Length > MaxInput)
                throw new InvalidOperationException("选中文字超过 24000 字，请分段提取。");
            var lines = new List<ChatLine>();
            foreach (string paragraph in Regex.Split(text ?? "", @"[\r\n\f\u0085\u2028\u2029]+"))
            {
                for (int start = 0; start < paragraph.Length;)
                {
                    int end = Math.Min(start + MaxLine, paragraph.Length);
                    if (end < paragraph.Length)
                    {
                        int boundary = paragraph.LastIndexOfAny(Breaks, end - 1, MaxLine / 2);
                        if (boundary >= 0) end = boundary + 1;
                        else if (char.IsHighSurrogate(paragraph[end - 1])) end--;
                    }
                    string part = paragraph.Substring(start, end - start).Trim(' ', '　', '\ufeff');
                    start = end;
                    if (string.IsNullOrWhiteSpace(part)) continue;
                    if (lines.Count == MaxLines)
                        throw new InvalidOperationException("选中文字分段后超过 160 行，请减少内容后分批提取。");
                    var match = Dialogue.Match(part);
                    if (match.Success && !string.IsNullOrWhiteSpace(match.Groups["text"].Value))
                    {
                        string who = match.Groups["who"].Value;
                        lines.Add(new ChatLine { Speaker = who, Mine = Self.IsMatch(who), Text = match.Groups["text"].Value });
                    }
                    else lines.Add(new ChatLine { Text = part });
                }
            }
            if (lines.Count == 0) throw new InvalidOperationException("没有可提取的文字，请选中有内容的段落。");
            return lines;
        }

        const string TaskName = "任务(?:名称|内容|描述)?|待办(?:事项)?|行动项|事项|工作内容|工作事项|具体任务|TODO|task";
        const string Columns = "(?<title>" + TaskName + ")|(?<owner>负责人|责任人|执行人|经办人|指派给|负责|owner)|" +
            "(?<date>截止(?:日期|时间)?|截至|期限|完成时间|到期(?:日期|时间)?|due date)|(?<status>状态|进度|完成情况|status)|" +
            "(?<project>项目(?:名称)?|project)|备注|优先级|序号|编号|跟进人|部门|创建时间";
        static readonly Regex Header = new Regex("^(?:" + Columns + ")$", RegexOptions.IgnoreCase);
        static readonly Regex Field = new Regex(@"(?:^|[,，;；（(、|]\s*|\s)(?:" + Columns + @")\s*[:：]\s*", RegexOptions.IgnoreCase);
        static readonly Regex Bullet = new Regex(@"^(?:[-*+•●▪·]|\d{1,3}[.、)）](?!\d)|[（(]?[一二三四五六七八九十]{1,3}[、)）]|[（(]\d{1,3}[)）])\s*");
        static readonly Regex Open = new Regex(@"^(?:\[\s*\]|☐|□)\s*");
        static readonly Regex Section = new Regex("^(?:" + TaskName + "|待办清单|任务清单|行动计划|下一步(?:计划)?|后续安排|工作安排)$", RegexOptions.IgnoreCase);
        static readonly Regex CompletedSection = new Regex(@"^(?:已完成(?:事项|任务)?|已办(?:事项)?|已取消|done)$", RegexOptions.IgnoreCase);
        static readonly Regex NextTask = new Regex(@"(?<=[。；;])(?=\s*(?:" + TaskName + @")\s*[:：])", RegexOptions.IgnoreCase);
        static readonly Regex Checked = new Regex(@"^(?:\[\s*[xX✓✔√]\s*\]|✅|☑|✓|✔|√|~~)");
        static readonly Regex Closed = new Regex(@"^(?:【?已(?:完成|办结|取消|关闭|结束)|完成$|办结$|取消$|done\b)", RegexOptions.IgnoreCase);
        static readonly Regex Verb = new Regex(
            @"^(?:需(?:要)?|务必|尽快|记得|我负责|由我负责|跟进|落实|核对|确认|整理|汇总|准备|提交|发送|修订|修改|补齐|补充|更新|完善|检查|协调|联系|安排|审核|复核|撰写|起草|制定|完成|回访|排查|修复|部署|交付|验收|采购|报销|预订|收集|填写|填报|上传|签署|通知|参加|反馈|处理|对接)(?!了).{2,}");
        static readonly Regex Delegate = new Regex(@"^我(?:已经|已)?(?:请|让|委托|安排|交给|指派给)(?<who>[\u3400-\u9fff]{2,4}?|[A-Za-z][\w.-]{1,15})(?=负责|处理|提交|整理|核对|跟进|发|确认|准备|联系|今天|明天|周|来)");
        static readonly Regex Assigned = new Regex(@"^(?:由)?(?<who>[\u3400-\u9fff]{2,4}|[A-Za-z][\w.-]{1,15})负责(?=.{2,})");
        static readonly Regex Delivery = new Regex(
            @"^(?:最迟|最晚|在)?(?:之?前)?(?:交付|提交|发出|上交|完成|交稿|(?:发给|交给|提交给|发至|发送给|发到|寄给)[\u3400-\u9fffA-Za-z0-9_.-]{1,12})[。！!；;]?$");
        static readonly Regex Ignore = new Regex(
            @"^(?:[^\p{L}\p{N}]+|收到(?:[，, ]*谢谢)?|好的?|谢谢(?:大家)?|明白|没问题|辛苦了|暂无?|无|会议纪要|会议通知|会议安排|会议主题|讨论事项|通知|提醒|备注|任务清单|待办清单|行动计划|下一步|工作安排|后续安排|负责人|截止日期|状态|项目|OK)[。！!，, ]*$|" +
            @"^(?:主题|议题|标题|时间|日期|地点|主持人|记录人|参会(?:人|人员)?|会议(?:名称|时间|地点|主题|日期)|背景|备注|摘要|说明|附件|https?)\s*[:：]|^请知悉[。！!]*$", RegexOptions.IgnoreCase);

        // Office rows may already have labels. Also accept Markdown and TSV
        // tables in pasted text. Only a header with a task column starts a table.
        sealed class Row
        {
            public string Title = "", Owner = "", Date = "", Status = "", Project = "";
            public void Set(Match key, string value)
            {
                if (key.Groups["title"].Success) Title = value;
                else if (key.Groups["owner"].Success) Owner = value;
                else if (key.Groups["date"].Success) Date = value;
                else if (key.Groups["status"].Success) Status = value;
                else if (key.Groups["project"].Success) Project = value;
            }
        }

        static Row ReadRow(string text, ref Match[] columns)
        {
            if (text.Contains("\t") || text.Contains("|"))
            {
                string[] cells = text.Contains("\t") ? text.Split('\t') : Regex.Replace(text, @"^\||\|$", "").Split('|');
                Match[] keys = cells.Select(x => Header.Match(x.Trim())).ToArray();
                if (keys.Any(k => k.Groups["title"].Success) && keys.Count(k => k.Success) >= 2)
                {
                    columns = keys;
                    return new Row();
                }
                if (columns != null)
                {
                    var row = new Row();
                    for (int i = 0; i < Math.Min(cells.Length, columns.Length); i++)
                        row.Set(columns[i], cells[i].Trim());
                    return row;
                }
            }
            columns = null;
            var fields = Field.Matches(text);
            if (fields.Count == 0) return new Row { Title = text };
            var data = new Row { Title = text.Substring(0, fields[0].Index).Trim() };
            for (int i = 0; i < fields.Count; i++)
            {
                Match key = fields[i];
                int start = key.Index + key.Length, end = i + 1 < fields.Count ? fields[i + 1].Index : text.Length;
                data.Set(key, text.Substring(start, end - start).Trim().TrimEnd(')', '）'));
            }
            return data;
        }

        static bool Finished(string body)
        {
            string change = Extractor.ChangeOf(body);
            return change == "complete" || change == "cancel" || Closed.IsMatch(body) || Checked.IsMatch(body);
        }

        static IEnumerable<Candidate> Items(Row row, string raw, bool marked, DateTime at)
        {
            if (Closed.IsMatch(row.Status) || Checked.IsMatch(row.Status) || Checked.IsMatch(row.Title)) yield break;
            string title = Open.Replace(row.Title, "");
            marked |= title != row.Title || row.Owner != "" || row.Date != "" || row.Status != "";
            var sentences = Regex.Split(title, @"(?<=[。；;！!？?])").Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            foreach (string part in sentences)
            {
                string body = part.Trim();
                if (body.Length < 2 || Ignore.IsMatch(body) || Finished(body)) continue;
                // “整理报价，周五前交付” has one deliverable. Keep a
                // separate object such as “周五前提交预算” independent.
                int comma = body.LastIndexOfAny(new[] { '，', ',' });
                string suffix = comma > 0 ? body.Substring(comma + 1).Trim() : "";
                bool delivery = comma > 0 && Delivery.IsMatch(Extractor.WithoutDate(suffix));
                string input = delivery ? body.Substring(0, comma) + "、" + suffix : body;
                var tasks = Extractor.Extract(new[] { new ChatLine { Text = input } }, at);
                if (tasks.Count == 0 && (marked || Assigned.IsMatch(body) || Delegate.IsMatch(body) || Verb.IsMatch(body)))
                {
                    string label = body.TrimEnd('。', '！', '!', '；', ';');
                    if (label.Length < 2 || Extractor.WithoutDate(label).Trim().Length < 2) continue;
                    tasks.Add(new Candidate { Title = label.Length <= 200 ? label :
                        label.Substring(0, char.IsHighSurrogate(label[198]) ? 198 : 199) + "…", Due = Extractor.ParseDate(body, at) });
                }
                foreach (var task in tasks)
                {
                    string action = tasks.Count == 1 ? body : task.Source;
                    if (Finished(action)) continue;
                    bool self = Self.IsMatch(row.Owner) || (row.Owner == "" && Regex.IsMatch(action, @"^(?:由我负责|我负责|我来|我会|我将)"));
                    Match delegated = Delegate.Match(action);
                    string who = row.Owner != "" ? row.Owner : delegated.Success ? delegated.Groups["who"].Value : Assigned.Match(action).Groups["who"].Value;
                    task.Kind = self ? "todo" : delegated.Success ? "follow" : "check";
                    task.Hint = self ? "文件注明由你处理，请核对时间" : delegated.Success ? "你已交给他人处理，建议跟进" : "文件中的事项，请核对负责人和时间";
                    task.Person = self || who.Length > 100 ? "" : who;
                    if (row.Project.Length <= 100) task.Project = row.Project;
                    int pause = task.Title.LastIndexOf('、');
                    if (delivery && tasks.Count == 1 && pause > 0 && !task.Title.EndsWith("…", StringComparison.Ordinal))
                        task.Title = task.Title.Substring(0, pause) + "，" + task.Title.Substring(pause + 1);
                    if (row.Date != "") task.Due = Extractor.ParseDate(row.Date, at);
                    else if (delivery && tasks.Count == 1) task.Due = Extractor.ParseDate(suffix, at) ?? task.Due;
                    if (tasks.Count == 1) task.Source = sentences.Count == 1 ? raw : body;
                    yield return task;
                }
            }
        }

        internal static List<Candidate> Extract(List<ChatLine> lines, DateTime at)
        {
            var result = new List<Candidate>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Match[] columns = null;
            bool actionSection = false, completedSection = false;
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                string raw = line.Text;
                IEnumerable<Candidate> found;
                if (line.Mine.HasValue)
                {
                    // Keep adjacent turns together so a reply can supply the
                    // deadline or accept an earlier request.
                    int start = i;
                    while (i + 1 < lines.Count && lines[i + 1].Mine.HasValue) i++;
                    columns = null;
                    completedSection = actionSection = false;
                    found = Extractor.Extract(lines.GetRange(start, i - start + 1), at)
                        .Where(c => !Finished(c.Source.Substring(c.Source.IndexOf('：') + 1)));
                }
                else
                {
                    string text = raw.TrimStart('#', ' ', '　').Replace("**", "").Trim(' ', '　');
                    string heading = text.TrimEnd(':', '：');
                    if (Section.IsMatch(heading) || CompletedSection.IsMatch(heading) ||
                        raw.StartsWith("#", StringComparison.Ordinal) || Regex.IsMatch(text, @"^[^：:]{1,20}[:：]$"))
                    {
                        actionSection = Section.IsMatch(heading);
                        completedSection = CompletedSection.IsMatch(heading);
                        columns = null;
                        continue;
                    }
                    string item = Bullet.Replace(text, "");
                    if (Checked.IsMatch(item)) continue;
                    string body = Open.Replace(item, "");
                    bool marked = item != body || (actionSection && item != text)
                        || Regex.IsMatch(body, "^(?:" + TaskName + @"|下一步|工作安排)\s*[:：]", RegexOptions.IgnoreCase);
                    if (completedSection && !marked) continue;
                    completedSection = false;
                    string unlabelled = Regex.Replace(body, @"^(?:通知|提醒|要求|下一步|工作安排)\s*[:：]\s*", "");
                    string[] parts = NextTask.Split(unlabelled);
                    found = parts.SelectMany(p => Items(ReadRow(p, ref columns), parts.Length == 1 ? raw : p, marked, at));
                }
                foreach (Candidate c in found)
                {
                    string key = string.Join("\n", c.Kind, c.Person, c.Project, c.Title, c.Due?.Ticks.ToString(),
                        c.Title.EndsWith("…", StringComparison.Ordinal) ? c.Source : "");
                    if (!seen.Add(key)) continue;
                    if (result.Count == MaxLines) throw new InvalidOperationException("候选任务超过 160 项，请分段提取。");
                    result.Add(c);
                }
            }
            return result;
        }
    }
}
