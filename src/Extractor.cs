using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WeChatTaskAssistant
{
    /// <summary>离线规则只产生供复核的候选项，不会变更已有任务。</summary>
    public static class Extractor
    {
        private const string Number = @"(?:[0-9]{1,2}|[零〇一二两三四五六七八九十]{1,3})";
        private const string Week = @"(?<prefix>下下|下|本|这)?(?:周|星期|礼拜)(?<weekday>[一二三四五六日天末1-7])";
        private const string Day = @"(?<!\d)(?:(?<year>\d{4})年)?(?<month>" + Number + @")月(?<day>" + Number + @")(?:号|日)?(?!\d)"
            + @"|(?<![\d.])(?:(?<year>\d{4})[-/.])?(?<month>\d{1,2})[-/](?<day>\d{1,2})(?![\d./-])"
            + @"|(?<!\d)(?<year>\d{4})\.(?<month>\d{1,2})\.(?<day>\d{1,2})(?![\d.])"
            + @"|(?<nextMonth>下个?月|本月|这个?月)?(?<!\d)(?<day>" + Number + @")(?:号|日)(?!期|志|常|报|元)"
            + @"|(?<endmonth>下个?月底|本月底|这个?月底|月底)|" + Week
            + @"|(?<relative>大后天|后天|明天|明日|明早|明晚|今天|今日|今晚|今早|今晨|当天)";
        private const string Period = @"凌晨|清晨|早上|早晨|上午|中午|午后|下午|傍晚|晚上|今晚|明晚|今早|明早|夜里|下班前";
        private const string Time = @"(?<![\d.])(?<hour>" + Number + @")(?::(?<minutes>\d{2})(?!\d)|[点时](?:(?<part>半|一刻|三刻)|(?<minutes>"
            + Number + @")分?)?)(?!钟后|小时|间|文件|资料|东西|意见|建议)";

        private static readonly Regex Dates = new Regex(Day);
        private static readonly Regex Times = new Regex(Time);
        private static readonly Regex Periods = new Regex(Period);
        private static readonly Regex Durations = new Regex(@"(?<![\d.])(?<n>半|\d{1,3}|[一二两三四五六七八九十]{1,3})个?(?<u>小时|分钟|天)(?<half>半)?(?:以?内|之?后)");

        private static int ReadNumber(string text)
        {
            int n;
            if (int.TryParse(text, out n)) return n;
            const string digits = "零一二三四五六七八九";
            text = text.Replace('两', '二').Replace('〇', '零');
            int i = text.IndexOf('十');
            if (i < 0)
            {
                n = 0;
                foreach (char c in text) n = n * 10 + digits.IndexOf(c);
                return n;
            }
            return (i == 0 ? 1 : digits.IndexOf(text[0])) * 10 + (i + 1 < text.Length ? digits.IndexOf(text[i+1]) : 0);
        }

        private static string Clean(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var result = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c == '\u200b' || c == '\ufeff') continue;
                result.Append((c >= '０' && c <= '９') || c == '：' || c == '＠' ? (char)(c - 0xfee0) : c);
            }
            // OCR 经常在相邻汉字、日期、数字和冒号之间引入空格。
            return Regex.Replace(result.ToString().Trim(), @"(?<!\d:\d{2})(?<![-./]\d{1,2})(?<=[\u3400-\u9fff0-9:])[\t \u3000]+(?=[\u3400-\u9fff0-9:])", "");
        }

        private static DateTime? ReadDay(Match m, DateTime today)
        {
            GroupCollection g = m.Groups;
            if (g["relative"].Success)
            {
                string r = m.Value;
                return today.AddDays(r == "大后天" ? 3 : r == "后天" ? 2 : r[0] == '明' ? 1 : 0);
            }
            if (g["endmonth"].Success)
                return today.AddDays(1 - today.Day).AddMonths(m.Value[0] == '下' ? 2 : 1).AddDays(-1);
            if (g["weekday"].Success)
            {
                char day = g["weekday"].Value[0];
                int target = day == '末' ? 5 : day == '天' ? 6 : char.IsDigit(day) ? day - '1' : "一二三四五六日".IndexOf(day);
                int delta = target - ((int)today.DayOfWeek + 6) % 7;
                string prefix = g["prefix"].Value;
                if (prefix == "下下") delta += 14;
                else if (prefix == "下" || (prefix == "" && delta < 0)) delta += 7;
                return today.AddDays(delta);
            }
            DateTime baseDate = g["nextMonth"].Value.StartsWith("下", StringComparison.Ordinal) ? today.AddMonths(1) : today;
            int y = g["year"].Success ? ReadNumber(g["year"].Value) : baseDate.Year;
            int mo = g["month"].Success ? ReadNumber(g["month"].Value) : baseDate.Month;
            int d = ReadNumber(g["day"].Value);
            if (!g["year"].Success && g["month"].Success && (mo < today.Month || (mo == today.Month && d < today.Day))) y++;
            if (!g["month"].Success && !g["nextMonth"].Success && d < today.Day)
            {
                baseDate = today.AddMonths(1);
                y = baseDate.Year;
                mo = baseDate.Month;
            }
            if (y < 1 || y > 9999 || mo < 1 || mo > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo)) return null;
            return new DateTime(y, mo, d, 0, 0, 0, today.Kind);
        }

        public static DateTime? ParseDate(string text, DateTime now)
        {
            string ignored;
            return ParseWhen(Clean(text), now, out ignored);
        }

        // 00:00 表示只提到了日期。时段、相对日期和省略的信息在提示中注明。
        private static DateTime? ParseWhen(string text, DateTime now, out string hint)
        {
            hint = "";
            if (text.Length == 0) return null;
            var duration = Durations.Match(text);
            Match day = Dates.Match(text);
            if (duration.Success && !day.Success)
            {
                double n = duration.Groups["n"].Value == "半" ? 0.5 : ReadNumber(duration.Groups["n"].Value);
                if (duration.Groups["half"].Success) n += .5;
                string unit = duration.Groups["u"].Value;
                hint = "按本次整理时间推算，请核对消息时间";
                return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute)).AddMinutes(n * (unit == "天" ? 1440 : unit == "小时" ? 60 : 1));
            }
            DateTime? date = day.Success ? ReadDay(day, now.Date) : now.Date;
            if (!date.HasValue) { hint = "日期无效，请核对原文"; return null; }

            // 只使用目标日期之后的时刻，避免将聊天时间当成期限。
            int start = day.Success ? day.Index : 0;
            var period = Periods.Match(text, start);
            var clock = Times.Match(text, day.Success ? day.Index + day.Length : start);
            if (!day.Success && !clock.Success && !period.Success) return null;
            if (!day.Success) hint = "未写日期，暂按今天";
            else if (day.Groups["relative"].Success || day.Groups["weekday"].Success)
                hint = day.Value.EndsWith("末", StringComparison.Ordinal) ? "周末暂按周六" : "按整理日期推算「" + day.Value + "」";
            else if (!day.Groups["year"].Success && day.Groups["day"].Success)
                hint = "请核对省略的" + (day.Groups["month"].Success ? "年份" : "年月");
            if (!clock.Success && !period.Success) return date;

            int hour, minutes = 0;
            string p = period.Value;
            if (clock.Success)
            {
                hour = ReadNumber(clock.Groups["hour"].Value);
                string part = clock.Groups["part"].Value;
                minutes = part == "半" ? 30 : part == "一刻" ? 15 : part == "三刻" ? 45 : ReadNumber(clock.Groups["minutes"].Value);
                if (hour < 12 && (Regex.IsMatch(p, "午后|下午|傍晚|晚|夜") || (p == "中午" && hour <= 4))) hour += 12;
                if (p == "凌晨" && hour == 12) hour = 0;
                if (hour < 0 || hour > 23 || minutes < 0 || minutes > 59) { hint = "时间无效，请核对原文"; return null; }
                if (p == "" && hour < 8 && !clock.Value.Contains(":")) hint = AddHint(hint, "请核对上下午");
            }
            else
            {
                hour = p == "凌晨" ? 2 : p == "中午" ? 12 : p == "下午" || p == "午后" ? 15 :
                    p == "下班前" || p == "傍晚" ? 18 : Regex.IsMatch(p, "晚|夜") ? 20 : 9;
                hint = AddHint(hint, "「" + p + "」暂按 " + hour.ToString("00", CultureInfo.InvariantCulture) + ":00");
            }
            return date.Value.AddHours(hour).AddMinutes(minutes);
        }

        private static string AddHint(string first, string second)
        {
            return string.IsNullOrEmpty(first) ? second : string.IsNullOrEmpty(second) ? first : first + "，" + second;
        }

        // Matching uses the same time vocabulary; quantities and version numbers
        // are left intact so that distinct deliverables remain distinguishable.
        internal static string WithoutDate(string text)
        {
            text = Dates.Replace(Durations.Replace(text ?? "", ""), "");
            return Times.Replace(Periods.Replace(text, ""), "");
        }

        private static readonly Regex Action = new Regex(
            "发送|发给|发我|发你|发下|发一下|发一份|发到|发个|发来|发出|发过|发群|转发|抄送|上交|提交|交付|交给|交一下|交作业|汇报|报备|上报|传给|上传|下载|给我|给你|给客户|发至|交稿|出稿|" +
            "回复|答复|反馈|回我|回你|打电话|沟通|联系|对接|跟进|跟一下|同步|通知|确认|核对|核实|对齐|提醒|催一下|问一下|问下|协调|约一下|预约|答疑|跑一趟|打个电话|打个招呼|问问|催催|盯一下|盯下|过一下|捋一下|弄一下|搞一下|对一下|看一眼|给个答复|碰一下|对一遍|敲定|给个结果|[交发写做改签][。！!吧]?$|" +
            "开会|参会|参加|出席|培训|面试|评审|签到|报名|预订|预定|请款|报销|开票|付款|支付|打款|收款|对账|采购|申请|审批|审核|审阅|签字|签署|盖章|签收|" +
            "整理|汇总|统计|收集|清点|梳理|准备|打印|补充|补齐|填写|填报|填表|出一[份个版]|起草|撰写|写一|制作|设计|安排|落实|处理|解决|检查|完成|搞定|改好|做好|" +
            "修改|改一下|调整|更新|优化|校对|复核|测试|验证|修复|上线|发布|部署|验收|交接|复盘|复查|排查|看一下|看下|看看|查一下|查下|查收|提供|寄出|寄给|" +
            "(?:发|交|写|做|改|填|出|补|传|看|查|定|签)(?:完|好|下|一[下个份版]|这|那|个|份|表|报|PPT|文档|材料|资料|方案|合同|清单|预算|报价|数据|邮件|链接|需求)", RegexOptions.IgnoreCase);
        private static readonly Regex Request = new Regex(
            @"请(?!假|款|问候)|麻烦|辛苦|劳烦|拜托|能否|能不能|可不可以|方便.{0,8}(?:吗|么|帮)|帮(?:我|忙|咱)|记得|别忘|务必|尽快|抓紧|抽空|给我|发我|回我|交我|你[来把先再得去]|(?:你|您)(?:们|这边)?.{0,7}(?:要|需要|能|可以|负责|安排|一下|下吧|一下吧)|提醒一下");
        private static readonly Regex Offer = new Regex(
            @"(?:^|[，,：: ])(?:我(?!们|司|方|觉得|想问|建议|希望|认为|看你|这边需要你)|这边我)|(?:由|交给|让|还是|那|行了|要不|这事|这个|这次|回头)我|算我的|包在我|我来|我负责|我会|我先|我再|我[给把去]|给你|发你|回你|给您|发您|答复你|反馈你|稍后.{0,8}(?:发|给|处理|回)");
        private static readonly Regex Redirect = new Regex(
            @"改(?:到|至|在)|(?:改成|改为|调整为|换成)(?=今|明|后天|下|本周|周|星期|[早晚上中午]|\d|[一二三四五六七八九十])|改期(?:到|至)?|延(?:至|到|后到?|期到?)|推迟(?:到|至)?|提前(?:到|至)|挪到|换到|调整(?:到|至)|顺延(?:到|至)?|取消|作废|不(?:用|需要).{0,12}了|不(?:需|做|交|发|开|用)了|暂缓|先别|暂停|停止|不再需要|无需再|撤销");
        private static readonly Regex Done = new Regex(
            @"已(?:经)?[签交发付寄][。！!啦了]?$|(?:已(?:经)?|都|刚刚|刚才).{0,8}(?:做完|完成|提交|处理|确认|解决|发出|发送|发给|发了|发你|交付|上传|搞定|更新|寄出|付了|通过|结清|签收|发到|发群|发过|整理好|办妥|办结|签署|付款|审核|批准|交上|开票)|(?:发给你|发你|确认|处理|交上去|提交|寄出|解决|完成|搞定|付过|办妥|开完票)(?:过|好|完|出)?了|(?<!研|开)(?:整理|发|交|写|做|改|弄|签|审|办)(?:(?:过|好|完|出)了|了(?=[。！!，,]|$))|(?:已完成|已办结|搞定|整理完毕|已办妥|处理完毕|已结清|已签字|已盖章|已验收|已审批|已核对|已提交|已交付|已修复|已支付|已解决|已发送|已签署|已上传)[。！!啦了]?$");

        // Asking someone to submit the work does not mean they have submitted it.
        static bool IsDone(string body) => Done.IsMatch(body) &&
            !Regex.IsMatch(body, @"已经?(?:要求|通知|让|安排|请|委托)|能完成|没提交|没处理|已收到");

        internal static string ChangeOf(string text)
        {
            string body = Clean(text);
            if (Regex.IsMatch(body, @"[?？]|[吗么呢][。！! ]*$|没有|是否|能否|有没有|要不要|还没|尚未|没[有发交做完]|未[结做完处理发交]|不(?:用|要)?(?:改期|延期|延后|取消)|别取消|暂缓|暂停|如果|假如|等到|之前已|不是已|未能|没能|差点|尚需|一旦|完成后|取消后|完成再|完成前|完成时|预计|计划中|待确认")) return "";
            if (Regex.IsMatch(body, @"^(?:(?:请|麻烦|你帮我|你来|我来|记得|帮我|需要|请你|务必).{0,10})(?:取消|撤销|作废)")) return "";
            if (Regex.IsMatch(body, @"取消|作废|不(?:需要|用|需|做|交|发|开).{0,12}了|不再需要|无需再|撤销")) return "cancel";
            if (Redirect.IsMatch(body) && !Regex.IsMatch(body, @"先别|停止")) return "reschedule";
            if (IsDone(body)) return "complete";
            return "";
        }
        private static readonly Regex GroupMention = new Regex(
            @"@|(?:大家|各位|所有人|全员|各组|各部门|每人|谁来|哪位|有人|同学们|我们|咱们)|(?:他|她|对方|[小老][\u4e00-\u9fff]|[\u4e00-\u9fff][总哥姐老师])(?:那边|这边)?(?:会|来|负责|处理|跟进|发|整理|给|提交)|^(?!我|你|您)(?:[\u4e00-\u9fffA-Za-z]{2,5})(?:负责|来做|来跟)|(?:让|请|麻烦|交给|辛苦)(?:小|老)[\u4e00-\u9fff]|(?:麻烦|请|辛苦)[\u4e00-\u9fff]{1,3}(?:总|老师|经理|主任)");
        private static readonly Regex Prefix = new Regex(
            @"^(?:(?:好[的哒嘞]?|嗯+|收到|没问题|可以的|行|行的|OK|谢谢|您好|你好|辛苦了)[,，、!！.。 ]+|(?:麻烦|辛苦|劳烦|拜托|请问|请)(?:一下)?(?:你|您)?(?:帮我|帮忙)?[,， ]*|(?:我来|帮我|帮忙|记得|别忘了|你来|请你|你帮我))+", RegexOptions.IgnoreCase);

        private static bool IsMe(string name)
        {
            return name == "我" || name == "自己" || name == "本人" || string.Equals(name, "me", StringComparison.OrdinalIgnoreCase);
        }

        private static string MakeTitle(string body)
        {
            string title = Prefix.Replace(body, "").Trim(' ', '，', ',', '。', '！', '!', '？', '?');
            title = Regex.Replace(title, @"(?:[,， ]*(?:谢谢(?:你|您)?|辛苦了|拜托了|可以吗|好吗|行吗|好不好|可以不|吧|哈|哦|啦|呀|啊|呢))+$", "");
            if (title.Length < 2) title = body;
            return title.Length > 80 ? title.Substring(0, 79) + "…" : title;
        }

        // Make a request understandable from the owner's point of view. The
        // unmodified sentence stays visible in the review for comparison.
        private static string TaskTitle(string body, bool? mine, string person, string kind, DateTime? due)
        {
            var title = MakeTitle(body);
            if (kind == "check") return title;
            if (due.HasValue) {
                string shorter = Regex.Replace(title,
                    @"^(?:我(?:会|要|来)?|你(?:们)?|您)?(?:最迟|最晚|在)?(?:(?:" + Day + @")|(?:" +
                    Period + @")|(?:" + Time + @"))+(?:钟)?(?:之?前|以内)?[，, ]*", "");
                if (shorter.Length >= 3 && Action.IsMatch(shorter)) title = shorter;
            }
            title = Regex.Replace(title, @"^(?:我会|我来|我负责|你帮忙|你负责|帮忙)(?=.{3,})", "");
            string name = string.IsNullOrWhiteSpace(person) ? "对方" : person;
            if (mine == false && kind == "todo") {
                title = Regex.Replace(title, @"(给|回|通知|联系|提醒|抄送|告诉|转告)我(?!们|司|方|的|这边)", m=>m.Groups[1].Value + name);
                title = Regex.Replace(title, @"(发|传|交)我(?!们|司|方|的|这边)", m=>m.Groups[1].Value+"给"+name);
            } else if (mine == false && kind == "follow") {
                title = Regex.Replace(title, @"(给|回|通知|联系|提醒|抄送|告诉|转告)(?:你|您)(?!们|的)", "$1我");
                title = Regex.Replace(title, @"^(?:我|这边)(?=.{3,})", "");
            }
            return title;
        }

        private static IEnumerable<string> Sentences(string message)
        {
            foreach (string part in Regex.Split(message, @"(?<=[。；;！!？?])|[\r\n]+"))
            {
                // 逗号常把截止日期与任务隔开，只在两边各有独立动作和指向时拆开。
                string current = "";
                foreach (string item in Regex.Split(part, @"(?<=[,，])"))
                {
                    string next = item.Trim();
                    if (current.Length > 0 && Action.IsMatch(current) && Action.IsMatch(next)
                        && Regex.IsMatch(next, @"^(?:我|你|您|再|另外|然后|同时|还要|再请|麻烦|请|辛苦|@|今天|明天|后天|(?:下|本)?周|审核|整理|核对|提交|确认|签署|安排|跟进|(?:【|\[)?[A-Za-z0-9\u4e00-\u9fff]{1,10}项目)")
                        && !Regex.IsMatch(next, @"(?:交给|发给?|给|回)(?:你|您|我)(?:就行|即可)?[。！!哈]?$"))
                    {
                        yield return current.TrimEnd('，', ',');
                        current = "";
                    }
                    current += next;
                }
                if (!string.IsNullOrEmpty(current)) yield return current;
            }
        }

        // 只有用户显式选入的相邻消息可以补全省略语，每次提取都从空上下文开始。
        public static List<Candidate> Extract(IEnumerable<ChatLine> lines, DateTime now)
        {
            var results = new List<Candidate>();
            if (lines == null) return results;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Candidate last = null;
            string previous = "", previousBody = "", previousPerson = "";
            foreach (ChatLine line in lines)
            {
                if (line == null || string.IsNullOrWhiteSpace(line.Text)) continue;
                foreach (string sentence in Sentences(Clean(line.Text)))
                {
                    string body = Regex.Replace(sentence, @"^(?:\[\d{1,2}:\d{2}\]|(?:昨天|今天|前天)?\d{1,2}:\d{2}(?::\d{2})?(?=\s))\s*", "").Trim();
                    string name = Clean(line.Speaker);
                    bool? mine = line.Mine;
                    if (string.IsNullOrEmpty(name))
                    {
                        var label = Regex.Match(body, @"^(?<name>[\u3400-\u9fffA-Za-z][\u3400-\u9fffA-Za-z0-9_.-]{0,15}):(?<body>.+)$");
                        if (label.Success && !Regex.IsMatch(label.Groups["name"].Value, @"^(?:通知|提醒|任务|待办|安排|备注|要求|注意|截止|时间|会议|地址|地点|主题|http|https)|项目$"))
                        {
                            name = label.Groups["name"].Value;
                            body = label.Groups["body"].Value.Trim();
                        }
                    }
                    if (!mine.HasValue && name != "") mine = IsMe(name);
                    string person = mine == true || IsMe(name) ? "" : name;
                    string evidence = (name != "" ? name + "：" : mine == true ? "我：" : "") + body;
                    var address = Regex.Match(body, @"^(?!好的|你好|您好|收到|麻烦|谢谢|明天|今天|后天|明早|今晚|周[一二三四五六日]|下[周午]|上午|大家|各位|另外|还有|我|你|您)(?<name>[\u4e00-\u9fff]{2,4}|[A-Za-z][\w.-]{1,16})[,，](?=请|麻烦|辛苦|拜托|你|您|帮|记得|别忘|能否|把)");
                    if (address.Success && address.Groups["name"].Value.EndsWith("项目", StringComparison.Ordinal)) address = Match.Empty;
                    if (address.Success && mine == true)
                    {
                        person = address.Groups["name"].Value;
                        body = body.Substring(address.Length);
                    }
                    if (body.Length < 2 || Regex.IsMatch(body, @"^(?:[\[【](?:图片|文件|语音|动画表情|视频)[\]】]|(?:昨天|今天|前天)?\d{1,2}:\d{2}|撤回了一条消息|(?:嗯+|收到|好[的哒]?|明白|谢谢|辛苦了|没问题|OK|可以|行)[。!！，, ]*)$", RegexOptions.IgnoreCase)) continue;

                    Match change = Redirect.Match(body);
                    bool question = Regex.IsMatch(body, @"(?:[吗么呢]|没有|了吗|了没|好了没|完没|怎么样|如何|进度)[?？。!！]*$|[?？]$|是否|有没有|还没|尚未|未完成|没完成|没发");
                    bool update = change.Success || (!question && IsDone(body));
                    bool offer = Offer.IsMatch(body);
                    bool request = Request.IsMatch(body);
                    bool action = Action.IsMatch(body);
                    bool vague = Regex.IsMatch(body, @"^(?:好[的嘞]?|行|收到|没问题)?[,， ]*(?:我来(?:吧|做|处理|负责|跟进)?|交给我|包在我身上|我负责|算我的|我处理|我跟进|我来搞定|我接[了手]|我搞定|我去吧|我这边来)[。！!吧 ]*$");
                    bool third = GroupMention.IsMatch(body) || (address.Success && mine != true) ||
                        Regex.IsMatch(body, @"^(?:小.|老.|[赵钱孙李周吴郑王冯陈蒋沈韩杨朱何吕张刘胡郭黄林马董徐高许谢宋唐罗彭][\u4e00-\u9fff]{1,2})(?:明天|今天|后天|下午|上午|会|要|说|周[一二三四五六日])");
                    string timeHint;
                    DateTime? due = ParseWhen(change.Success ? body.Substring(change.Index) : body, now, out timeHint);
                    bool onlyTime = due.HasValue && !action && !update && !vague &&
                        Regex.IsMatch(Periods.Replace(Times.Replace(Dates.Replace(body, ""), ""), ""),
                            @"^(?:最晚|截至|截止|到|在|之前|前|以内|吧|就行|可以吗|为止|，|。|,|[?？!！ ]|定在)*$");
                    if (onlyTime && last != null)
                    {
                        last.Due = due;
                        last.Source += Environment.NewLine + evidence;
                        last.Hint = AddHint("时间来自后一句，请核对", timeHint);
                        continue;
                    }
                    if (vague && last != null && !last.Update)
                    {
                        last.Kind = mine == true ? "todo" : mine == false ? "follow" : "check";
                        if (person != "") last.Person = person;
                        last.Source += Environment.NewLine + evidence;
                        last.Hint = AddHint(last.Hint, "根据后一句认领，请核对负责人");
                        continue;
                    }
                    bool planned = due.HasValue || Regex.IsMatch(body, "尽快|抓紧|抽空|稍后|回头|稍等|等下|一会|晚点|务必|需要|得把|别忘|记得|截止|之前|记一下|待办|负责|再跟|等你|请问|进度");
                    bool projectTask = Regex.IsMatch(body, @"[A-Za-z0-9\u4e00-\u9fff]{1,12}项目(?:[】\]:，,]|.{0,8}(?:整理|提交|审核|核对|发送|汇总|准备|确认|修改|跟进|交付|审批|签署|回访|联系|安排))");
                    bool meaningful = update || vague || (action && (offer || request || planned || third || question || projectTask ||
                        Regex.IsMatch(body, @"^(?:把|去|帮|再|先|跟|请|查|发|交|做|改|填)|一下|给我|给你|[吧下]$"))) ||
                        (request && body.Length >= 4 && !Regex.IsMatch(body, @"^(?:谢谢|麻烦你了|辛苦|请问|给我[的了])")) ||
                        (offer && Regex.IsMatch(body, @"我负责|我把|我帮|我.{0,8}(?:来做|来写|来改|来弄|去问|问问|交稿|弄好|发给|给你|发你|跑一趟)|我这边.{0,6}(?:会|来|负责)")) ||
                        (planned && Regex.IsMatch(body, "例会|碰头|碰个头|培训|会议|截止|交稿|出稿|ddl|前交|提醒", RegexOptions.IgnoreCase));
                    if (onlyTime || !meaningful || Regex.IsMatch(body, @"^(?:https?://|我来[了啦]|我来了|我会了|我知道|我明白|我先走|辛苦你了|麻烦你了|你看过吗|我想问|请问你是|请问您是|我[也还]?没收到|我收到了)"))
                    {
                        previous = evidence;
                        previousPerson = person;
                        previousBody = body;
                        last = null;
                        continue;
                    }

                    string kind = "check", reason;
                    bool eventForAll = Regex.IsMatch(body, "开会|例会|碰头|培训|会议") && due.HasValue && !offer && !request;
                    bool explicitRequest = Regex.IsMatch(body, "^(?:你|您|请|麻烦|辛苦)|帮我|你来|您来|你负责|请你|请您|给我|发我|回我|需要你|麻烦你|你能|您能");
                    bool self = offer && !explicitRequest && !Regex.IsMatch(body, "我.{0,5}(?:想请|想让|需要|麻烦|请)你|我问你");
                    if (update) reason = "可能是改期、取消或完成，请核对原任务";
                    else if (third && !vague) reason = "涉及群成员或第三人，请确认是否与你有关";
                    else if (eventForAll) { kind = "todo"; reason = "疑似日程，请确认是否参加"; }
                    else if (!mine.HasValue) reason = "发言人不明，请确认由谁执行";
                    else if (self)
                    {
                        kind = mine.Value ? "todo" : "follow";
                        reason = mine.Value ? "你主动承诺了这件事" : "对方答应处理，建议跟进";
                    }
                    else if (request || question || Regex.IsMatch(body, @"^(?:把|请|你|您|再|帮)|一下|下吧|记得|前把|交给我|发给我|进度|了吗|发下|给一下"))
                    {
                        kind = mine.Value ? "follow" : "todo";
                        reason = mine.Value ? "你向对方提出了请求" : "对方可能需要你处理";
                    }
                    else reason = "只识别到事项，请确认负责人";

                    string title = TaskTitle(body, mine, person, kind, due);
                    string source = evidence;
                    bool refersBack = change.Success && Regex.IsMatch(body.Substring(0, change.Index), @"^(?:这个|这件事|那个|还是|就|先|那|改为|时间|截止时间|现在|刚才的|直接|已|已经)?$");
                    if (previousBody != "" && (vague || refersBack || (!due.HasValue && Dates.IsMatch(previousBody) && previousBody.Length <= 12 && !Action.IsMatch(previousBody))))
                    {
                        if (vague || change.Success) title = MakeTitle(previousBody) + " · " + title;
                        if (person == "") person = previousPerson;
                        source = previous + Environment.NewLine + source;
                        if (!due.HasValue && !change.Success) due = ParseWhen(previousBody, now, out timeHint);
                        reason = AddHint(reason, "参考了上一句");
                    }
                    if (!seen.Add(kind + "\n" + person + "\n" + title + "\n" + body + "\n" + due?.Ticks)) continue;
                    last = new Candidate
                    {
                        Title = title, Kind = kind, Person = person, Due = due, Source = source,
                        Hint = AddHint(reason, timeHint), Update = update
                    };
                    results.Add(last);
                    previousBody = body;
                    previous = evidence;
                    previousPerson = person;
                }
            }
            return results;
        }
    }
}
