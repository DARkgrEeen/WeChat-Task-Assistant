using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WeChatTaskAssistant
{
    internal static class AiIntegrationTests
    {
        // Opt-in. This is the only test that contacts Codex. Never reference
        // the task store or screen contents in this test.
        internal static int Live()
        {
            var lines=new List<ChatLine>{
                new ChatLine{Mine=false,Speaker="王经理",Text="早上好，楼下今天很热闹。"},
                new ChatLine{Mine=false,Speaker="王经理",Text="请你吧星河项目的报\n价单核对一 下"},
                new ChatLine{Mine=false,Speaker="王经理",Text="明天下午三点前给我。另外，帮我预订周五的会议室。"},
                new ChatLine{Mine=true,Speaker="我",Text="好的，这两件都我来办。"},
                new ChatLine{Mine=true,Speaker="我",Text="小张，请你把合同附件整理好，下周二发给我。"},
                new ChatLine{Mine=false,Speaker="小张",Text="没问题。"},
                new ChatLine{Mine=false,Speaker="小张",Text="顺便说一句，楼下的花开了。"}
            };
            var at=new DateTime(2026,12,16,10,0,0);
            var catalog=AiModel.Parse(CodexClient.CatalogAsync(CancellationToken.None).GetAwaiter().GetResult());
            var chosen=catalog.First(m=>m.Efforts.Contains("medium"));
            var settings=new AiOptions{Model=chosen.Id,Effort="medium"};
            Console.WriteLine("Listed "+catalog.Count+" models. Testing "+chosen.Id+" / "+settings.Effort);
            string json=CodexClient.RunAsync(AiTasks.Prompt(lines,at),CancellationToken.None,settings).GetAwaiter().GetResult();
            var tasks=AiTasks.Parse(json,lines,at);
            foreach(var t in tasks)Console.WriteLine(t.Kind+" "+t.Title+" "+t.Person+" "+t.Due?.ToString("yyyy-MM-dd HH:mm")+" / "+t.Cleaned+" / "+t.Uncertain);
            if(tasks.Count!=3 || !tasks.All(t=>t.Ai && !string.IsNullOrWhiteSpace(t.Source)) ||
                tasks.Count(t=>t.Kind=="todo")!=2 || !tasks.Any(t=>t.Kind=="follow"&&t.Person.Contains("小张")) ||
                tasks.Any(t=>t.EvidenceIds.Contains(1)||t.EvidenceIds.Contains(7)) ||
                !tasks.Any(t=>t.Title.Contains("报价") && t.Cleaned.Contains("报价单") &&
                    !t.Cleaned.Contains("吧星河") && t.Source.Contains("吧星河") && t.Due==at.Date.AddDays(1).AddHours(15)))
                throw new Exception("Unexpected semantic result for fictional conversation");
            Console.WriteLine("Live Codex extraction from synthetic conversation OK");
            var file=DocumentTasks.Lines("星河项目例会纪要\n会议室已预订。\n行动项\n- [ ] 我负责明天下午三点前提交报价单。\n- [x] 更新已归档的项目通讯录。\n- [ ] 我已请小林周五前交付演示材料，我来跟进。");
            string document=CodexClient.RunAsync(AiTasks.Prompt(file,at,document:true),CancellationToken.None,settings).GetAwaiter().GetResult();
            var found=AiTasks.Parse(document,file,at,document:true);
            foreach(var t in found)Console.WriteLine(t.Kind+" "+t.Title+" "+t.Person+" "+t.Due?.ToString("yyyy-MM-dd HH:mm"));
            if(found.Count!=2 || !found.Any(t=>t.Kind=="todo" && t.Title.Contains("报价") && t.EvidenceIds.Contains(4) &&
                t.Due==at.Date.AddDays(1).AddHours(15)) || !found.Any(t=>t.Kind=="follow" && t.Person.Contains("小林") &&
                t.EvidenceIds.Contains(6)) || found.Any(t=>t.EvidenceIds.Contains(5)))
                throw new Exception("Unexpected semantic result for fictional minutes");
            Console.WriteLine("Live Codex extraction from synthetic document OK");
            return 0;
        }
    }
}
