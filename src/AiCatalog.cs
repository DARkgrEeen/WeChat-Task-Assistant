using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;

namespace WeChatTaskAssistant
{
    internal sealed class AiModel
    {
        internal string Id;
        internal string[] Efforts;
        internal string Default;
        internal int Order;

        // Project the catalog down to visible model IDs and supported effort
        // values. In particular, never retain or display model instructions.
        internal static List<AiModel> Parse(string json)
        {
            const int limit=8*1024*1024;
            try {
                if(string.IsNullOrEmpty(json) || json.Length>limit)throw new FormatException();
                var reader=new JavaScriptSerializer{MaxJsonLength=limit,RecursionLimit=64};
                var root=(Dictionary<string,object>)reader.DeserializeObject(json);
                var models=new List<AiModel>();
                string Text(Dictionary<string,object> obj,string key) =>
                    obj.TryGetValue(key,out var value)?value as string:null;
                var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var row in ((object[])root["models"]).OfType<Dictionary<string,object>>()){
                    var id=Text(row,"slug");
                    if(Text(row,"visibility")!="list" || string.IsNullOrEmpty(id) ||
                       !AiOptions.ValidModel(id) || !ids.Add(id))continue;
                    var levels=new List<string>();
                    if(row.TryGetValue("supported_reasoning_levels",out var raw) && raw is object[] choices)
                        foreach(var x in choices) {
                            var v=x is Dictionary<string,object> rec ? Text(rec,"effort") : x as string;
                            if(!string.IsNullOrEmpty(v) && AiOptions.ValidEffort(v) && !levels.Contains(v))
                                levels.Add(v);
                        }
                    var d=Text(row,"default_reasoning_level");
                    models.Add(new AiModel{Id=id,Efforts=levels.ToArray(),Default=levels.Contains(d)?d:"",
                        Order=row.TryGetValue("priority",out var p) && p is int?(int)p:int.MaxValue});
                }
                if(models.Count>0)return models.OrderBy(m=>m.Order).ToList();
            } catch(Exception) { }
            throw new InvalidOperationException("未能读取模型列表。可更新 Codex 后重试，或手动填写模型 ID。");
        }
    }
}
