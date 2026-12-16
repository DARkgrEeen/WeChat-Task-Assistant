using System;
using System.Collections.Generic;

namespace WeChatTaskAssistant
{
    public static class MatchingTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 16, 10, 0, 0);
        private static void Check(bool value, string note)
        {
            if (!value) throw new Exception("匹配测试失败，" + note);
        }

        private static void Project(string text, string expected, params string[] known)
        {
            string name = Matching.ProjectOf(text, known);
            Check(name == expected, text + "，识别为「" + name + "」，预期「" + expected + "」");
        }

        private static List<Candidate> Chat(params string[] texts)
        {
            var lines = new List<ChatLine>();
            foreach (var text in texts) lines.Add(new ChatLine { Text = text, Speaker = "小王", Mine = false });
            var found = Extractor.Extract(lines, Now);
            Matching.Annotate(found, null);
            return found;
        }

        private static void Update(string text, string expected)
        {
            var found = Chat(text);
            string actual = found.Count > 0 ? found[0].Change : "";
            Check(actual == expected, text + "，实际 " + actual + "，预期 " + expected);
            if (expected != "") Check(found.Count > 0 && found[0].Update, text + "，遗漏更新标识");
        }

        private static void Suggest(List<Entry> tasks, Entry expected, string text, string person = "小王", string kind = "todo")
        {
            var candidate = new Candidate { Title = text, Person = person, Kind = kind };
            Matching.Annotate(new List<Candidate> { candidate }, tasks);
            Entry suggestion = Matching.Suggest(tasks, candidate);
            Check(object.ReferenceEquals(suggestion, expected), text + "，匹配到「" + suggestion?.Title + "」，预期「" + expected?.Title + "」");
        }

        public static void Run()
        {
            Project("A项目的合同明天发我", "A项目");
            Project("把 A 项目的报价单发我", "A项目");
            Project("请把星河项目的合同发我", "星河项目");
            Project("【北斗升级项目】请提交报告", "北斗升级项目");
            Project("【XX项目】整理合同", "XX项目");
            Project("星 河 项 目 交付", "星河项目");
            Project("请跟进星河的合同", "星河项目", "星河项目", "火星项目");
            Project("请把星河项目的报价发我", "星河", "星河");
            Project("请看一下北斗二期的附件", "北斗二期", "北斗", "北斗二期");
            Project("请帮我发下项目报告", "");
            Project("这个项目明天到期", "");
            Project("请整理各个项目进度", "");
            Project("请把项目的材料给我", "");
            Project("明天给我发一份文档", "");
            Project("A项目和B项目分别报价", "");
            Project("星河项目和北斗项目的报告", "");
            Project("星河、北斗统一模板", "", "星河", "北斗");
            Project("请把PPT发我", "", "A项目");
            Project(null, "");

            var item = new Entry { Title = "提交合同", Person = "小王", Project = "A项目", Kind = "todo", Due = Now };
            var exact = new Candidate { Title = item.Title, Person = item.Person, Project = item.Project, Kind = item.Kind, Due = item.Due };
            Check(Matching.Exact(item, exact), "完全相同");
            var changed = item.Copy(); changed.Person = "小张";
            Check(!Matching.Exact(changed, exact), "联系人不同");
            changed = item.Copy(); changed.Title = "提交合同附件";
            Check(!Matching.Exact(changed, exact), "标题不同");
            changed = item.Copy(); changed.Project = "B项目";
            Check(!Matching.Exact(changed, exact), "项目不同");
            changed = item.Copy(); changed.Due = Now.AddMinutes(1);
            Check(!Matching.Exact(changed, exact), "期限不同");
            changed = item.Copy(); changed.Kind = "follow";
            Check(!Matching.Exact(changed, exact), "分类不同");
            changed = item.Copy(); changed.Cancelled = true;
            Check(!Matching.Exact(changed, exact), "取消的旧任务不自动合并");
            changed = item.Copy(); changed.DoneAt = Now;
            Check(!Matching.Exact(changed, exact), "已完成的旧任务不自动合并");
            exact.Update = true;
            Check(!Matching.Exact(item, exact), "变更不能被自动忽略");
            var review = item.Copy(); review.Title = "审核合同";
            var report = item.Copy(); report.Title = "提交验收报告";
            var other = item.Copy(); other.Project = "B项目";
            var tasks = new List<Entry> { item, review, report, other };
            Suggest(tasks, item, "请明天把A项目的合同发给小王");
            Suggest(tasks, item, "A项目合同已发");
            Suggest(tasks, review, "A项目合同已审核");
            Suggest(tasks, report, "A项目的验收报告改到明天下午");
            Suggest(tasks, other, "B项目提交合同");
            Suggest(tasks, null, "合同已提交");
            Suggest(tasks, null, "A项目合同已完成");
            Suggest(tasks, null, "A项目改到明天");
            Suggest(tasks, null, "A项目请提交合同附件");
            Suggest(tasks, null, "A项目请签署合同");
            Suggest(tasks, null, "A项目合同请盖章");
            Suggest(tasks, null, "C项目合同已提交");
            Suggest(tasks, null, "A项目合同已提交", "老赵");
            Suggest(tasks, null, "A项目提交合同", "小王", "follow");
            Suggest(new List<Entry> { changed }, null, "A项目合同已提交");
            var estimate = item.Copy(); estimate.Title = "把报价发给小王";
            Suggest(new List<Entry> { estimate }, estimate, "明天提交A项目报价单");
            Suggest(new List<Entry> { estimate }, estimate, "A项目报价单已经发给你了");
            Suggest(new List<Entry> { estimate }, null, "审核A项目报价单");

            Update("A项目合同已经发给你了", "complete");
            Update("合同已提交", "complete");
            Update("报价整理好了", "complete");
            Update("合同已经签署", "complete");
            Update("这个任务搞定了", "complete");
            Update("会议取消了", "cancel");
            Update("A项目的报价不用交了", "cancel");
            Update("A项目的报价不需要了", "cancel");
            Update("明天的例会改到周五", "reschedule");
            Update("合同延期至下周一", "reschedule");
            Update("合同发你了吗？", "");
            Update("会议是不是取消了？", "");
            Update("先别取消例会", "");
            Update("请取消预订", "");
            Update("还没完成", "");
            Update("请周五前完成", "");
            Update("如果已完成，请告诉我", "");
            Update("我提前准备一下合同", "");

            var batch = Chat("请明天提交A项目的合同", "改到周五下午三点");
            Check(batch.Count == 1 && batch[0].Project == "A项目" && batch[0].Change == "reschedule" &&
                batch[0].Title.Contains("合同") && batch[0].Source.Contains("周五") && batch[0].Due == Now.Date.AddDays(2).AddHours(15),
                "同一段消息改期保留原始任务");
            batch = Chat("请提交星河项目的验收报告", "请审核星河项目的合同", "星河项目验收报告已提交");
            Check(batch.Count == 2 && batch[0].Change == "complete" && batch[1].Change == "" &&
                batch[0].Title.Contains("报告") && batch[1].Title.Contains("合同"), "同一个项目的不同子任务");
            batch = Chat("请提交星河项目的合同", "请审核星河项目的合同", "星河项目合同已完成");
            Check(batch.Count == 3 && batch[2].Change == "complete", "同一对象存在两个动作，不能推断哪个完成");
            batch = Chat("A项目：请整理合同，另外请审核验收报告");
            Check(batch.Count == 2 && batch[0].Project == "A项目" && batch[1].Project == "A项目",
                "同一条消息的两个项目子任务");
            batch = Chat("A项目整理合同，B项目提交报价单");
            Check(batch.Count == 2 && batch[0].Project == "A项目" && batch[1].Project == "B项目",
                "同一条消息的两个项目分别归类");
            batch = Chat("请提交星河项目的合同", "星河项目合同改到周五", "合同已提交");
            Check(batch.Count == 1 && batch[0].Change == "complete" && batch[0].Title.Contains("合同")
                && batch[0].Source.Contains("周五") && batch[0].Due == Now.Date.AddDays(2),
                "连续更新保留上下文和期限");
            Check(item.Title == "提交合同" && !item.DoneAt.HasValue && item.Due == Now, "匹配不能改写原任务");
            Check(Matching.Suggest(null, null) == null && !Matching.Exact(null, null), "空输入");
        }
    }
}
