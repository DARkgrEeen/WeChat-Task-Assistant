using System;
using System.IO;
using System.Text;
using System.Threading;

namespace WeChatTaskAssistant
{
    // Pure argument generation, in-memory pipes and synthetic diagnostics.
    // Never discover a CLI, check an account or make a model request here.
    internal static class CodexClientTests
    {
        const string Marker="PRIVATE-MARKER";

        static void Require(bool ok,string test)
        {
            if(!ok)throw new Exception("Codex client regression: "+test);
        }

        static void BadArguments(AiOptions options)
        {
            try {CodexClient.BuildArguments(options);}
            catch(FormatException ex) {
                Require(!ex.Message.Contains(Marker),"argument echo");
                return;
            }
            throw new Exception("Malformed CLI argument was accepted");
        }

        static string Read(byte[] bytes,int count=-1,CancellationToken token=default(CancellationToken))
        {
            var data=new MemoryStream(bytes,0,count<0?bytes.Length:count,false);
            using(var reader=new StreamReader(data,Encoding.UTF8))
                return CodexClient.ReadCatalogAsync(reader,token).GetAwaiter().GetResult();
        }

        static void BadCatalog(byte[] bytes)
        {
            try {Read(bytes);}
            catch(InvalidOperationException ex) {
                Require(ex.InnerException==null && !ex.Message.Contains(Marker) && ex.Message.Contains("模型列表"),
                    "catalog failure leaked details");
                return;
            }
            throw new Exception("Invalid catalog stream was accepted");
        }

        static void CheckError(string error,string hint)
        {
            var message=CodexClient.ExtractionError(Marker+"\n"+error+" "+Marker);
            Require(message.Contains(hint) && !message.Contains(Marker),"diagnostic "+hint);
        }

        internal static void Run()
        {
            const string prefix=
                "--no-daemon -a never exec --ephemeral --ignore-user-config --skip-git-repo-check --sandbox read-only --color never "+
                "-c features.shell_tool=false -c features.unified_exec=false -c features.apps=false -c features.plugins=false "+
                "-c features.hooks=false -c features.multi_agent=false -c features.memories=false -c features.shell_snapshot=false "+
                "-c web_search=disabled -c project_doc_max_bytes=0 "+
                "-c history.persistence=none -c analytics.enabled=false -c feedback.enabled=false";
            const string suffix=" --output-schema schema.json -";
            Require(CodexClient.Arguments==prefix+" -c model_reasoning_effort=low"+suffix,"default isolation");
            Require(CodexClient.BuildArguments(new AiOptions{Effort=""})==prefix+suffix,"both automatic");
            var selected=new AiOptions{Model="mock.A-1_2",Effort="",Polish=false};
            Require(CodexClient.BuildArguments(selected)==prefix+" --model mock.A-1_2"+suffix,"model only");
            selected.Effort="high";
            string both=prefix+" --model mock.A-1_2 -c model_reasoning_effort=high"+suffix;
            Require(CodexClient.BuildArguments(selected)==both,"explicit model and effort");
            selected.Polish=true;
            Require(CodexClient.BuildArguments(selected)==both,"polishing belongs in prompt");
            selected.Model="";
            foreach(var effort in new[]{"none","minimal","low","medium","high","xhigh","max","ultra","persistent"}) {
                selected.Effort=effort;
                Require(CodexClient.BuildArguments(selected)==prefix+" -c model_reasoning_effort="+effort+suffix,
                    "effort only "+effort);
            }
            Require(CodexClient.ExtractionTimeout("low")==90000 &&
                CodexClient.ExtractionTimeout("medium")>CodexClient.ExtractionTimeout("low") &&
                CodexClient.ExtractionTimeout("high")>CodexClient.ExtractionTimeout("medium") &&
                CodexClient.ExtractionTimeout("")>=CodexClient.ExtractionTimeout("high") &&
                CodexClient.ExtractionTimeout("xhigh")>CodexClient.ExtractionTimeout("high"),"reasoning time budget");
            BadArguments(null);
            foreach(string model in new[]{null,"--help",Marker+" -c features.apps=true",Marker+"\"","a\tb",
                    "a/b","a\\b","mock\0","mock\n",new string('x',81)})
                BadArguments(new AiOptions{Model=model});
            foreach(string effort in new[]{null,"HIGH"," high","high\n","low -c "+Marker,"low\0","--help"})
                BadArguments(new AiOptions{Effort=effort});

            Require(CodexClient.CatalogArguments=="--no-daemon debug models","catalog command");
            Require(CodexClient.CatalogLimit==8*1024*1024,"catalog byte limit");
            string catalog="{\"models\":[],\"extra\":\""+new string('x',921089)+"中文\"}";
            Require(Read(Encoding.UTF8.GetBytes("\uFEFF"+catalog+"\r\n"))==catalog,"large UTF-8 catalog");
            // One extra byte exceeds the cap even though UTF-16 length does not.
            byte[] boundary=new byte[CodexClient.CatalogLimit+1];
            for(int i=0;i<boundary.Length;i++)boundary[i]=(byte)' ';
            const string example="{\"label\":\"示例\"}";
            Encoding.UTF8.GetBytes(example).CopyTo(boundary,0);
            Require(Read(boundary,boundary.Length-1)==example,"exact byte cap");
            BadCatalog(boundary);
            BadCatalog(new byte[0]);
            BadCatalog(Encoding.UTF8.GetBytes(" \r\n\t"));
            BadCatalog(new byte[]{0xC3,0x28});
            try {
                Read(Encoding.UTF8.GetBytes(example),token:new CancellationToken(true));
                throw new Exception("Catalog cancellation ignored");
            } catch(OperationCanceledException) { }

            CheckError("The 'mock' model is not supported when using Codex with a ChatGPT account","模型 ID");
            CheckError("model_not_found","模型 ID");
            CheckError("Unsupported value: 'reasoning.effort' is not supported with this model.","推理强度");
            CheckError("invalid value for model_reasoning_effort","推理强度");
            CheckError("429 Too Many Requests","使用限制");
            CheckError("unexpected argument --abc","版本");
            CheckError("something else","检查网络");
        }
    }
}
