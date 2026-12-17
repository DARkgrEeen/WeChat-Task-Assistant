using System;
using System.Collections.Generic;
using System.Linq;

namespace WeChatTaskAssistant
{
    public static class DocumentTasksTests
    {
        static readonly DateTime Now = new DateTime(2026, 12, 16, 10, 0, 0);
        static List<Candidate> Extract(string text)
        {
            return DocumentTasks.Extract(DocumentTasks.Lines(text), Now);
        }
        static void Check(bool ok, string detail)
        {
            if (!ok) throw new Exception("文件提取测试失败，" + detail);
        }
        static void Reject(Action action, string expected)
        {
            try { action(); }
            catch (InvalidOperationException e) { Check(e.Message.Contains(expected), e.Message); return; }
            throw new Exception("未提示用户 " + expected);
        }

        public static void Run()
        {
            Reject(() => DocumentTasks.Lines(" \t\r\n "), "文字");
            Reject(() => DocumentTasks.Lines(new string('甲', 24001)), "24000");
            Reject(() => DocumentTasks.Lines(string.Join("\n", Enumerable.Repeat("甲", 161))), "160");
            Reject(() => Extract(string.Join("；", Enumerable.Range(1,161).Select(i => "请提交资料" + i))), "160");
            Check(DocumentTasks.Lines(string.Join("\r\n", Enumerable.Repeat("甲", 160))).Count == 160, "160 行边界");
            string full = new string('甲', 4095) + "😀" + new string('乙', 19903);
            var split = DocumentTasks.Lines(full);
            Check(split.All(l => l.Text.Length <= 4096 && !char.IsHighSurrogate(l.Text.Last())) &&
                string.Concat(split.Select(l => l.Text)) == full, "长段落截断或拆开代理对");
            Check(DocumentTasks.Lines(new string('甲', 3000) + "。" + new string('乙', 2000))[0].Text.EndsWith("。"), "优先按标点分段");

            var lines = DocumentTasks.Lines("  通知：请周五提交清单\r\n\n\t \r任务：整理报告\u2028我：我来准备材料\n小林: 请你核对人数");
            Check(lines.Count == 4 && lines[0].Mine == null && lines[0].Text.StartsWith("通知：") &&
                lines[1].Mine == null && lines[2].Mine == true && lines[3].Mine == false &&
                lines[3].Speaker == "小林" && lines[3].Text == "请你核对人数", "文件字段不应当成发言人");
            Check(Extract("# 明天会议安排\n会议主题：明天准备开会\n地点：会议室\n参会人员：陈晨、我\n好的！\n收到，谢谢\n请知悉。").Count == 0, "纯标题、元数据和闲聊");
            var agenda = Extract("会议纪要\n行动项：\n1. 我负责周五前整理报告\n2. 小林负责核对人数\n3. 我委托小李联系供应商\n" +
                "## 已完成\n- 提交预案\n## 通知\n请各组明天下午三点前提交预算。");
            Check(agenda.Count == 4 && agenda[0].Kind == "todo" && agenda[0].Due == Now.Date.AddDays(2) &&
                agenda[1].Kind == "check" && agenda[1].Person == "小林" &&
                agenda[2].Kind == "follow" && agenda[2].Person == "小李" &&
                agenda[3].Kind == "check" && agenda[3].Due == Now.Date.AddDays(1).AddHours(15), "纪要、委派与通知");
            var chat = Extract("王经理：请你明天把报价单发给我\n我：好的，我来处理。\n我：小林，麻烦你周五提交预算\n小林：收到。");
            Check(chat.Count == 2 && chat[0].Kind == "todo" && chat[0].Person == "王经理" &&
                chat[0].Source.Contains("我来处理") && chat[1].Kind == "follow" && chat[1].Person == "小林", "对话和认领");
            const string price = "我来核对报价单，明天下午三点前发给小周。";
            const string slides = "我已请小林整理演示材料，周五前交付。";
            var delivery = Extract("行动项\n" + price + "\n" + slides + "\n已完成\n更新项目通讯录。");
            Check(delivery.Count == 2 && delivery[0].Source == price && delivery[0].Kind == "todo" &&
                delivery[0].Due == Now.Date.AddDays(1).AddHours(15) && delivery[1].Source == slides &&
                delivery[1].Kind == "follow" && delivery[1].Due == Now.Date.AddDays(2), "同一交付物的时间和接收人");
            var separate = Extract("我来核对报价单，明天下午三点前提交预算。");
            Check(separate.Count == 2 && separate[0].Title.Contains("报价单") && separate[1].Title.Contains("预算"), "不同交付物不能合并");
            var assigned = Extract("我已请小林提交报价。\n我已经委托王明发送样品。");
            Check(assigned.Count == 2 && assigned.All(c => c.Kind == "follow" && !c.Update && Extractor.ChangeOf(c.Source) == ""),
                "已发出委托并不代表对方已办完");

            var list = Extract("- [ ] 安装演示插件\n- [x] 发送简报。请核对数据\n- [X] 明天整理样品\n" +
                "☑ 提交合同\n报价已提交。\n- [ ] 安装演示插件\n待办：预算评估；待办：草拟排期");
            Check(list.Select(c => c.Title).SequenceEqual(new[] { "安装演示插件", "预算评估", "草拟排期" }) &&
                list.All(c => c.Kind == "check" && !c.Ai && !string.IsNullOrWhiteSpace(c.Hint)) &&
                list[0].Source == "- [ ] 安装演示插件", "清单、重复、已办或证据");
            string label = "任务：核对报价，负责人：小林，截止日期：2026-12-19 15:00，项目：晨星，状态：未完成，备注：线下";
            var office = Extract(label + "\n任务：整理样本，负责人：我，状态：已完成\n截止日期：周五");
            Check(office.Count == 1 && office[0].Person == "小林" && office[0].Kind == "check" &&
                office[0].Due == new DateTime(2026,12,19,15,0,0) && office[0].Project == "晨星" && office[0].Source == label, "带字段的表格行");
            var table = Extract("|任务|负责人|状态|截止日期|\n|:--|:--|:--|:--|\n|准备预算|我|未完成|明天|\n" +
                "|编写报价|小王|已完成|后天|\n|整理报价|小王|待办|后天|\n负责人\t任务\t状态\t截止日期\n本人\t校验样品\t待办\t周五");
            Check(table.Count == 3 && table[0].Kind == "todo" && table[1].Kind == "check" && table[1].Person == "小王" &&
                table[2].Kind == "todo" && table[2].Title == "校验样品" && table[2].Due == Now.Date.AddDays(2), "Markdown 与制表符表格");
        }
    }
}
