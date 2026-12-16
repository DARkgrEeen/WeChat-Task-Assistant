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
                new ChatLine{Mine=false,Speaker="王经理",Text="请你把星河项目的报价单核对一下"},
                new ChatLine{Mine=false,Speaker="王经理",Text="明天下午三点前给我。另外，帮我预订周五的会议室。"},
                new ChatLine{Mine=true,Speaker="我",Text="好的，这两件都我来办。"},
                new ChatLine{Mine=true,Speaker="我",Text="小张，请你把合同附件整理好，下周二发给我。"},
                new ChatLine{Mine=false,Speaker="小张",Text="没问题。"}
            };
            var at=new DateTime(2026,12,16,10,0,0);
            string json=CodexClient.RunAsync(AiTasks.Prompt(lines,at),CancellationToken.None).GetAwaiter().GetResult();
            var tasks=AiTasks.Parse(json,lines,at);
            foreach(var t in tasks)Console.WriteLine(t.Kind+" "+t.Title+" "+t.Person+" "+t.Due?.ToString("yyyy-MM-dd HH:mm"));
            if(tasks.Count!=3 || !tasks.All(t=>t.Ai && !string.IsNullOrWhiteSpace(t.Source)) ||
                tasks.Count(t=>t.Kind=="todo")!=2 || !tasks.Any(t=>t.Kind=="follow"&&t.Person.Contains("小张")) ||
                !tasks.Any(t=>t.Title.Contains("报价")&&t.Due==at.Date.AddDays(1).AddHours(15)))
                throw new Exception("Unexpected semantic result for fictional conversation");
            Console.WriteLine("Live Codex extraction from synthetic conversation OK");
            return 0;
        }
    }
}
