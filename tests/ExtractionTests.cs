using System;
using System.Collections.Generic;

namespace WeChatTaskAssistant
{
    public static class ExtractionTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 16, 10, 25, 19); // 周三

        private static void Check(bool ok, string detail)
        {
            if (!ok) throw new Exception("离线提取测试失败，" + detail);
        }

        private static ChatLine Message(string text, bool? mine = false)
        {
            return new ChatLine { Text = text, Mine = mine, Speaker = mine == false ? "陈晨" : "" };
        }

        private static Candidate One(string kind, params ChatLine[] lines)
        {
            List<Candidate> list = Extractor.Extract(lines, Now);
            Check(list.Count == 1, lines[0].Text + "，候选项数为 " + list.Count);
            Check(list[0].Kind == kind, lines[0].Text + "，错误归类为 " + list[0].Kind);
            Check(!string.IsNullOrEmpty(list[0].Title) && !string.IsNullOrEmpty(list[0].Hint), "缺少标题或依据");
            return list[0];
        }

        private static void Date(string input, DateTime? expected)
        {
            DateTime? value = Extractor.ParseDate(input, Now);
            Check(value == expected, input + "，预期 " + expected + "，得到 " + value);
        }

        public static void Run()
        {
            var today = Now.Date;
            Date("今天", today);
            Date("明 天 下 午 三 点 半 前", today.AddDays(1).AddHours(15.5));
            Date("明早九点一刻", today.AddDays(1).AddHours(9.25));
            Date("今晚８：３０", today.AddHours(20.5));
            Date("后天中午一点", today.AddDays(2).AddHours(13));
            Date("大后天", today.AddDays(3));
            Date("周三", today);
            Date("星期一", today.AddDays(5));
            Date("本周五", today.AddDays(2));
            Date("下周三下午两点", today.AddDays(7).AddHours(14));
            Date("下下周一", today.AddDays(12));
            Date("下星期日", today.AddDays(11));
            Date("月底前", new DateTime(2026, 12, 31));
            Date("下月五号", new DateTime(2027, 1, 5));
            Date("1月2日上午10:30", new DateTime(2027, 1, 2, 10, 30, 0));
            Date("2027年2月28号", new DateTime(2027, 2, 28));
            Date("2028-02-29 14:00", new DateTime(2028, 2, 29, 14, 0, 0));
            Date("半小时后", new DateTime(2026, 12, 16, 10, 55, 0));
            Date("两个小时内", new DateTime(2026, 12, 16, 12, 25, 0));
            Date("请尽快提交", null);
            Date("2026年2月30号", null);
            Date("37:99", null);
            Date("金额为3.5万元", null);
            Date(null, null);

            Candidate offer = One("todo", Message("好的，我明天上午把合同发给你", true));
            Check(offer.Due == today.AddDays(1).AddHours(9) && offer.Hint.Contains("09:00"), "未注明时段推测");
            Candidate request = One("todo", Message("麻烦你明天下午3点前把报价单发我，谢谢！"));
            Check(request.Person == "陈晨" && request.Due == today.AddDays(1).AddHours(15), "称呼和时间");
            One("follow", Message("你帮我把下周的会议安排一下", true));
            One("follow", Message("我负责整理这批数据，周五交给你"));
            One("follow", Message("我来准备方案"));
            One("todo", Message("请 帮 我 核 对 一 下 名 单"));
            One("check", Message("@小李 请明天下班前完成验收"));
            One("check", Message("王芳负责整理会议纪要"));
            One("check", Message("明天把报告发我", null));
            One("todo", Message("我：我来整理资料", null));
            One("todo", Message("小林：请你把合同发给我", null));
            One("todo", Message("报告提交了吗？"));
            Check(!One("follow", Message("合同已经发给我了吗？", true)).Update, "催问不应当作完成");
            Check(!One("todo", Message("帮我尽快确认一下订单")).Due.HasValue, "虚构截止时间");
            Check(One("check", Message("邮件已经发给你了")).Update, "漏掉完成");
            Check(One("check", Message("先取消明天的例会吧")).Update, "漏掉取消");
            var postpone = One("check", Message("原定明天下午的会议改到下周一上午十点"));
            Check(postpone.Update && postpone.Due == today.AddDays(5).AddHours(10), "改期取原时间");
            var take = One("todo", Message("谁来整理合同？"), Message("我来", true));
            Check(take.Title.Contains("合同") && take.Source.Contains("我来") && take.Person == "陈晨", "认领任务上下文丢失");
            var date = One("todo", Message("请帮我提交预算"), Message("周五下午三点前"));
            Check(date.Due == today.AddDays(2).AddHours(15), "补充期限");
            One("todo", Message("请把清单发我"), Message("请把清单发我"));
            Check(Extractor.Extract(new[] { Message("请发我合同；请帮我安排面试。") }, Now).Count == 2, "拆分任务");
            Check(Extractor.Extract(new[] { Message("谢谢！"), Message("好"), Message("收到"), Message("明天见"), Message("哈哈哈"), Message("12:30"), null }, Now).Count == 0, "过滤寒暄和时间标记");
            Check(Extractor.Extract(null, Now).Count == 0, "空消息");
            var demo = Extractor.Extract(new[] {
                new ChatLine { Mine=false, Speaker="王经理", Text="请你明天下午三点前把修改好的合同发给我。" },
                new ChatLine { Mine=true, Speaker="我", Text="好的，我来处理。" },
                new ChatLine { Mine=true, Speaker="我", Text="小张，麻烦你今天下班前整理好合同附件。" },
                new ChatLine { Mine=false, Speaker="小张", Text="好的。" }
            }, Now);
            Check(demo.Count == 2 && demo[0].Kind == "todo" && demo[0].Person == "王经理" &&
                demo[0].Due == today.AddDays(1).AddHours(15) && demo[1].Kind == "follow" &&
                demo[1].Person == "小张" && demo[1].Due == today.AddHours(18), "演示对话");
            Check(demo[0].Title=="把修改好的合同发给王经理" && demo[1].Title=="整理好合同附件", "任务视角或日期去重");
            One("todo", Message("你看一下我发你的文档"));
            One("follow", Message("我晚点帮你问问"));
            One("todo", Message("那我跑一趟吧", true));
            One("todo", Message("我回头盯一下", true));
            One("follow", Message("能不能帮我过一下这份清单", true));
            One("todo", Message("文档改成PDF发我"));
            One("check", Message("张三明天发合同给我"));
            Check(One("check", Message("文件已发")).Update, "口语完成");
            Check(Extractor.Extract(new[] { Message("我先吃饭"), Message("我明天休息"), Message("我会游泳") }, Now).Count == 0, "口语闲聊");
        }
    }
}
