using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WeChatTaskAssistant
{
    /// <summary>
    /// Exact is the only predicate intended for automatic de-duplication.
    /// All other decisions are review suggestions. No Entry is mutated.
    /// </summary>
    public static class Matching
    {
        private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
        private static string Trim(string value) { return (value ?? "").Trim(); }
        private static string Root(string value)
        {
            return Regex.Replace(Trim(value), @"\s*项目$", "").Trim();
        }

        private static readonly Regex ProjectWord = new Regex(
            @"(?<word>(?:(?!项目)[\u3400-\u9fffA-Za-z0-9_+·-]){1,36})\s*项目");
        private static readonly Regex ProjectBoundary = new Regex(
            @"麻烦|辛苦|劳烦|拜托|记得|务必|最晚|最迟|之前|截止|关于|有关|针对|负责|处理|跟进|整理|汇总|提交|核对|核实|审批|检查|安排|确认|准备|审核|修改|更新|设计|填写|开会|交付|报送|完成|发送|发给|看下|看一下|先做|还要|顺便|还有|另外|然后|请|帮忙|帮我|你|你们|我来|我会|我|您|把|将|给|在|对|为|跟|到|看|发|交|做|催|和|与|或|及|的|之前|已|要|需要|尽快|一下|前");
        private static readonly Regex GenericProject = new Regex(
            @"^(?:项目|工程|本|此|某|该|其|这|那|新|旧|各|两个?|三个?|几个?|每个?|所有|全部|某个|这[个些项次边]|那[个些边]|同一?个?|一个|另一个|相关|重点|其他|近期|目前|客户|公司|团队|当前|合作|所有的|最近|下一个|上一个|这个新|今天|明天|各个|本次|临时|新建|进行中|负责|开发|产品|管理|推进|进度|完成|上线|启动|负责的|待办|内容|具体|刚才|刚刚|需求|上次|大家|一样|新老|多个|所有人|不同)$|[个些]$|^(?:有|没|此|这|那|第|已经|请|各位|我|你|您|(?:我们|你们))");

        private static string ReadProject(string word)
        {
            // A bracketed tag or Latin code has a well-defined boundary. For
            // inline Chinese names strip the surrounding request and dates.
            Match code = Regex.Match(word, @"[A-Za-z][A-Za-z0-9_+-]{0,19}$");
            if (code.Success) return code.Value + "项目";
            string name = Extractor.WithoutDate(word);
            MatchCollection boundaries = ProjectBoundary.Matches(name);
            if (boundaries.Count > 0)
            {
                Match last = boundaries[boundaries.Count - 1];
                name = name.Substring(last.Index + last.Length);
            }
            if (name.Length < 2 || name.Length > 12 || GenericProject.IsMatch(name)
                || Regex.IsMatch(name, @"^[0-9]+$|[周号时点前]$|^(?:整理|更新|安排|报送|跟进|提供|反馈|所有|具体|工作|推进|发送|同步|关于)"))
                return "";
            return name + "项目";
        }

        private static bool ContainsName(string text, string name)
        {
            bool ascii = Regex.IsMatch(name, @"^[a-zA-Z0-9_+.-]+$");
            if (name.Length < 2) return false;
            if (ascii)
                return Regex.IsMatch(text, @"(?<![a-zA-Z0-9])" + Regex.Escape(name) + @"(?![a-zA-Z0-9])", RegexOptions.IgnoreCase);
            return text.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string ProjectOf(string text, IEnumerable<string> known)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var names = (known ?? Enumerable.Empty<string>()).Select(Trim).Where(x => x.Length > 0)
                .Distinct(IgnoreCase).OrderByDescending(x => x.Length).ToList();
            text = Regex.Replace(text, @"(?<=[\u3400-\u9fff])[\t 　]+(?=[\u3400-\u9fff])", "");
            var projects = new HashSet<string>(IgnoreCase);
            foreach (Match m in ProjectWord.Matches(text))
            {
                string word = m.Groups["word"].Value;
                string knownName = names.FirstOrDefault(x => Root(x).Length > 0 &&
                    word.EndsWith(Root(x), StringComparison.OrdinalIgnoreCase) &&
                    (!Regex.IsMatch(Root(x), @"^[A-Za-z0-9]") || word.Length == Root(x).Length ||
                        !Regex.IsMatch(word.Substring(word.Length - Root(x).Length - 1, 1), "[A-Za-z0-9]")));
                string name = knownName ?? ReadProject(word);
                if (name != "") projects.Add(name);
            }
            foreach (Match m in Regex.Matches(text, @"(?:【|\[)(?<tag>[\u3400-\u9fffA-Za-z0-9·+_-]{1,20}项目)(?:】|\])"))
            {
                string tag = m.Groups["tag"].Value;
                if (GenericProject.IsMatch(Root(tag))) continue;
                string plain = ReadProject(Root(tag));
                if (plain.Length > 0 && !IgnoreCase.Equals(tag, plain)) projects.Remove(plain);
                projects.Add(names.FirstOrDefault(x => IgnoreCase.Equals(Root(x), Root(tag))) ?? tag);
            }
            // Longest known spelling wins for nested names. If two projects
            // are referenced, prefer leaving the field for the user to fill.
            foreach (string name in names)
            {
                string root = Root(name);
                if (root.Length < 2 || GenericProject.IsMatch(root) || !ContainsName(text, root)) continue;
                if (projects.Any(p => Root(p).IndexOf(root, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                projects.Add(name);
            }
            return projects.Count == 1 ? projects.First() : "";
        }

        private static bool Active(Entry item)
        {
            return item != null && !item.Inbox && !item.Cancelled && !item.DoneAt.HasValue && !string.IsNullOrWhiteSpace(item.Title);
        }

        public static bool Exact(Entry entry, Candidate c)
        {
            return Active(entry) && c != null && !c.Update && string.IsNullOrEmpty(c.Change)
                && !string.IsNullOrWhiteSpace(c.Kind) && entry.Kind == c.Kind && entry.Due == c.Due
                && Trim(entry.Title) == Trim(c.Title) && Trim(entry.Person) == Trim(c.Person)
                && Trim(entry.Project) == Trim(c.Project);
        }

        // Each family maps paraphrases of a single action. For example,
        // checking a quote and sending it are different responsibilities.
        private static readonly Regex[] Verbs = new[]
        {
            @"寄出|寄给|邮寄|快递",
            @"上传|传到|传至",
            @"发送|传给|给我发|给你发|发给|发至|发到|发群|转发|抄送|提交|上交|递交|交上去|交给|交付|交一下|发一下|发下|发来|发出|发过|发我|发你|发您|(?<![研开])发(?![票现展生布起放言行货])|交(?=[报方案材料文件了好完])",
            @"整理|梳理|汇总|归整|归纳|捋一下",
            @"统计|清点",
            @"收集|搜集|征集",
            @"准备|备好",
            @"写好|写完|起草|撰写|编写|拟定|写一份|写(?=[方报计文])",
            @"修改|调整|改好|改完|改一下|优化|修订|更新|改(?=[方报计文])",
            @"核对|检查|核实|校对|确认|对一下|对齐|查一下|复核",
            @"审核|审阅|过一下|看一下|看下|看看|看一眼|审完|审好",
            @"审批|批复|批准",
            @"签字|签署|签名|签好|签完|签(?=了|合同|协议)",
            @"盖章|用印",
            @"开票|开发票|开具|开完票",
            @"打款|付款|支付|转账|付了",
            @"收款|回款|收钱",
            @"跟进|跟一下|催一下|催促|催办|盯一下|催",
            @"沟通|联系|对接|协调|打电话|打个电话",
            @"安排|组织|预定|预订|预约",
            @"参会|参加|出席",
            @"回复|答复|反馈|回我|回你|回给",
            @"通知|告知|转告", @"提醒", @"报销(?!单|表)", @"申请(?!单|表|书|材料)", @"登记|填写|填报",
            @"打印", @"设计(?!图|稿|方案)", @"测试(?!用例|报告|文档)|验证", @"上线|发布", @"修复|修好|修正",
            @"验收(?!会议|报告|文档|清单|材料|单|表)", @"采购(?!单|清单)|购买|下单", @"培训", @"复盘", @"制作|做一份", @"汇报|上报|报备",
            @"同步", @"补充|补齐|补全", @"部署", @"对账", @"评审", @"分析", @"下载"
        }.Select(s => new Regex(s)).ToArray();

        private static readonly Regex ChangeWords = new Regex(
            @"(?:截止)?时间|原定|最晚|最迟|之前|改(?:期|到|至|在|成|为)|顺延|延(?:期|至|到|后)|推迟|提前|挪到|换到|调整(?:到|为|至)|取消|作废|撤销|不再需要|无需再|不用|不需要|不做|不开|已(?:经)?|完成|搞定|办妥|办结|做完|做好|弄好|解决|处理好|处理完毕|完毕|延期|截至|截止");
        private static readonly Regex Filler = new Regex(
            @"能不能|麻烦|辛苦|帮忙|帮我|劳烦|拜托|务必|尽快|稍后|回头|抽空|记得|别忘了|一下|一份|一个|一版|再来|这边|那边|负责|可以|对方|那份|这份|这件事|这个|那个|这次|上次|原来|还要|需要|是否|确认下|怎么|建议|准备好|已经|刚刚|刚才|先把|给我|给你|给您|给他|给她|(?:我|你|您)(?:来|会|要|先|再|打算|准备)?|我方|[把将请的了吧吗呢呀哦啦]|^[好到在前再先帮给与要]|[给至到和好完前]$");

        private sealed class Subject
        {
            public string Noun;
            public readonly HashSet<int> Actions = new HashSet<int>();
            public Subject(string text, string project, string person)
            {
                string body = Trim(text).ToLowerInvariant();
                string projectName = Trim(project).ToLowerInvariant();
                if (projectName != "")
                {
                    body = body.Replace(projectName, "");
                    string root = Root(projectName);
                    if (root.Length >= 2) body = body.Replace(root, "");
                }
                if (Trim(person).Length >= 2) body = body.Replace(Trim(person).ToLowerInvariant(), "");
                body = Extractor.WithoutDate(body);
                body = ChangeWords.Replace(body, "");
                body = Regex.Replace(body, @"(?:开会|碰头会|例会|会议|开个会)", "会议");
                body = Regex.Replace(body, @"(?:报价单|报价表)", "报价");
                body = Regex.Replace(body, @"(?:开票|开完票|开具发票)", "开发票");
                for (int i = 0; i < Verbs.Length; i++)
                {
                    string stripped = Verbs[i].Replace(body, "");
                    if (stripped != body) Actions.Add(i);
                    body = stripped;
                }
                body = Regex.Replace(body, @"[^\p{L}\p{Nd}]", "");
                body = Filler.Replace(body, "");
                Noun = Filler.Replace(body, "").Replace("项目", "");
            }
        }

        private static HashSet<string> Pairs(string s)
        {
            var result = new HashSet<string>();
            for (int i = 0; i + 1 < s.Length; i++) result.Add(s.Substring(i, 2));
            return result;
        }

        private static double Similarity(Subject a, Subject b, bool update)
        {
            bool sameAction = a.Actions.SetEquals(b.Actions);
            if (!sameAction && (!update || (a.Actions.Count != 0 && b.Actions.Count != 0))) return 0;
            if (a.Noun.Length < 2 || b.Noun.Length < 2) return 0;
            if (a.Noun == b.Noun) return sameAction ? 1 : .91;
            // Preserve identifiers, revisions and different document parts.
            const string distinct = @"[a-z]+|\d+|附件|正文|主表|附表|初稿|终稿|草稿|定稿|终版|最终版|清单|明细|模板|复印件|原件|名单|预算|报价|合同|发票|报告|协议|会议|纪要|方案|材料|文档|邮件|链接|数据|进度|计划|结算|封面|首页|尾页|第[一二三四五六七八九十]+[期版轮次]";
            var markers = new HashSet<string>(Regex.Matches(a.Noun, distinct).Cast<Match>().Select(m => m.Value));
            if (!markers.SetEquals(Regex.Matches(b.Noun, distinct).Cast<Match>().Select(m => m.Value))) return 0;
            var p = Pairs(a.Noun);
            var q = Pairs(b.Noun);
            double overlap = 2.0 * p.Count(q.Contains) / (p.Count + q.Count);
            return overlap >= .80 ? overlap * .95 : 0;
        }

        public static Entry Suggest(List<Entry> items, Candidate c)
        {
            if (items == null || c == null || string.IsNullOrWhiteSpace(c.Title)) return null;
            string person = Trim(c.Person);
            string project = Trim(c.Project);
            if (project == "") project = ProjectOf(c.Title, items.Where(Active).Select(e => e.Project));
            bool update = c.Update || !string.IsNullOrEmpty(c.Change);
            var target = new Subject(c.Title, project, person);
            Entry winner = null;
            double best = 0, second = 0;
            foreach (Entry e in items.Where(Active))
            {
                string who = Trim(e.Person);
                string name = Trim(e.Project);
                if (person != "" && who != "" && person != who) continue;
                if (name == "" && e.Title.Contains("项目")) name = ProjectOf(e.Title, null);
                if (project != "" && name != "" && !IgnoreCase.Equals(Root(project), Root(name))) continue;
                if (!update && c.Kind != "check" && e.Kind != "check" && Trim(c.Kind) != "" && e.Kind != c.Kind) continue;
                double score;
                if (Trim(e.Title) == Trim(c.Title)) score = 1;
                else
                {
                    score = Similarity(target, new Subject(e.Title, name, who), update);
                    if (score == 0) continue;
                }
                if (person != "" && person == who) score += .11;
                if (project != "" && name != "") score += .13;
                if (!update && c.Due.HasValue && e.Due == c.Due) score += .10;
                if (score > best)
                {
                    second = best;
                    best = score;
                    winner = e;
                }
                else second = Math.Max(second, score);
            }
            // Deliberately abstain when two open tasks are comparably likely.
            return best - second > .08 ? winner : null;
        }

        private static string LastMessage(Candidate c)
        {
            string text = Trim(c.Source);
            if (text == "") text = Trim(c.Title);
            int index = text.LastIndexOf('\n');
            if (index >= 0) text = text.Substring(index + 1).Trim();
            int marker = text.LastIndexOf(" · ", StringComparison.Ordinal);
            if (marker >= 0) text = text.Substring(marker + 3).Trim();
            return Regex.Replace(text, @"^(?![^：:]{1,18}项目[：:])[^:：\s]{1,20}[：:](?!\d)", "");
        }

        private static Entry Draft(Candidate c)
        {
            return new Entry { Title = c.Title, Person = c.Person, Kind = c.Kind, Project = c.Project, Due = c.Due };
        }

        public static void Annotate(List<Candidate> found, List<Entry> items)
        {
            if (found == null) return;
            var known = (items ?? new List<Entry>()).Where(x => x != null && !x.Inbox && !string.IsNullOrWhiteSpace(x.Project))
                .Select(x => x.Project).Distinct(IgnoreCase).ToList();
            var drafts = new List<Entry>();
            var originals = new Dictionary<Entry, Candidate>();
            var keep = new List<Candidate>();
            foreach (var c in found.Where(x => x != null))
            {
                // A model has already reconciled all source lines. Running the
                // single-message change heuristic here could undo a split.
                if (c.Ai) { keep.Add(c); continue; }
                string body = LastMessage(c);
                if (string.IsNullOrWhiteSpace(c.Project))
                {
                    c.Project = ProjectOf(body, known);
                    if (c.Project == "") c.Project = ProjectOf(c.Title, known);
                    if (c.Project == "" && !body.Contains("项目和") && keep.Count > 0 &&
                        Regex.IsMatch(body, @"^(?:另外|同时|还要|然后|同一项目|这个项目|该项目|此项目|该项目的)") &&
                        keep.Last().Person == c.Person && Trim(keep.Last().Project) != "")
                    {
                        c.Project = keep.Last().Project;
                        c.Hint = Trim(c.Hint + "  项目沿用上一条，请核对");
                    }
                }
                if (c.Project != "" && !known.Contains(c.Project, IgnoreCase)) known.Add(c.Project);
                c.Change = Extractor.ChangeOf(body);
                if (c.Change != "")
                {
                    c.Update = true;
                    var target = Suggest(drafts, c);
                    if (target == null && drafts.Count == 1 &&
                        Regex.IsMatch(body, @"^(?:那|这个|这件事|已|已经|我|就|刚刚)*(?:取消|作废|改期|改到|延期|推迟|提前至|完成|做完|弄好|处理好|搞定|办妥|解决|不用了)(?:了|啦|吧|。|！|!|[ ]|$|到|至|下|今|明|周)"))
                    {
                        Entry d = drafts[0];
                        if ((Trim(c.Person) == "" || Trim(d.Person) == "" || c.Person == d.Person) &&
                            (Trim(c.Project) == "" || Trim(d.Project) == "" || c.Project == d.Project))
                            target = d;
                    }
                    string label = c.Change == "complete" ? "完成" : c.Change == "cancel" ? "取消" : "改期";
                    if (target != null)
                    {
                        Candidate original = originals[target];
                        original.Change = c.Change;
                        original.Update = true;
                        if (c.Change == "reschedule") original.Due = target.Due = c.Due;
                        if (Trim(original.Project) == "") original.Project = target.Project = c.Project;
                        if (Trim(original.Person) == "") original.Person = target.Person = c.Person;
                        string before = Trim(original.Source);
                        if (before == "") before = original.Title;
                        string after = Trim(c.Source);
                        if (after == "") after = c.Title;
                        original.Source = after.StartsWith(before, StringComparison.Ordinal) ? after : before + Environment.NewLine + after;
                        original.Hint = "后续消息提到" + label + "，已保留原任务，请核对两条消息";
                        int estimate = Trim(c.Hint).IndexOf("暂按", StringComparison.Ordinal);
                        if (estimate >= 0) original.Hint += "，" + c.Hint.Substring(estimate);
                        if (c.Change != "reschedule") drafts.Remove(target);
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(c.Hint)) c.Hint = "可能是" + label + "，请核对原任务";
                }
                else if (!c.Update)
                {
                    Entry draft = Draft(c);
                    originals.Add(draft, c);
                    drafts.Add(draft);
                }
                keep.Add(c);
            }
            if (keep.Count != found.Count)
            {
                found.Clear();
                found.AddRange(keep);
            }
        }
    }
}
