using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Controls;

namespace WeChatTaskAssistant
{
    internal static class DocumentFileTests
    {
        static void Check(bool ok) { if (!ok) throw new Exception("File reader test failed"); }

        internal static void Run()
        {
            string dir = Path.Combine(Path.GetTempPath(), "wxtask-file-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string Read(string ext, byte[] data, CancellationToken token = default(CancellationToken))
            {
                string name = Path.Combine(dir, "sample." + ext);
                try
                {
                    File.WriteAllBytes(name, data);
                    var value = DocumentFiles.ReadAsync(name, token).GetAwaiter().GetResult();
                    Check(File.ReadAllBytes(name).SequenceEqual(data));
                    return value;
                }
                finally { File.Delete(name); }
            }
            void Refuse(string ext, byte[] data)
            {
                try { Read(ext, data); throw new Exception("Unexpectedly accepted " + ext); }
                catch (InvalidOperationException e) { Check(!e.Message.Contains(dir)); }
            }
            try
            {
                const string sample = "行动项\r\n我来核对报价。";
                foreach (var encoding in new [] { new UTF8Encoding(true), new UTF8Encoding(false), Encoding.Unicode,
                    Encoding.BigEndianUnicode, Encoding.UTF32, new UTF32Encoding(true,true), Encoding.GetEncoding(936) })
                    Check(Read("TXT",encoding.GetPreamble().Concat(encoding.GetBytes(sample)).ToArray()) == sample.Replace("\r",""));
                const string csv = "任务,负责人,状态\r\n\"核对报价,并发送给\"\"小周\"\"\",我,待办\r\n\"更新\n海报\",我,已完成";
                var data = Read("csv",Encoding.UTF8.GetBytes(csv));
                Check(data == "任务\t负责人\t状态\n核对报价,并发送给\"小周\"\t我\t待办\n更新 海报\t我\t已完成");
                var list = DocumentTasks.Extract(DocumentTasks.Lines(data),DateTime.Today);
                Check(list.Count==1 && list[0].Kind=="todo" && list[0].Title.Contains("核对报价"));
                Refuse("csv",Encoding.UTF8.GetBytes("任务,\"错误"));
                Refuse("exe",new byte[]{1,2});
                Refuse("txt",new byte[]{65,0,66});
                Refuse("log",new byte[]{0xef,0xbb,0xbf,0xc0});
                Refuse("md",new byte[0]);
                Refuse("md",Encoding.UTF8.GetBytes(new string('a',200001)));
                Refuse("tsv",Encoding.UTF8.GetBytes("   \t\n"));
                Refuse("pdf",Encoding.UTF8.GetBytes("sample"));
                Refuse("docx",Encoding.UTF8.GetBytes("sample"));
                string large = Path.Combine(dir, "large.png");
                try
                {
                    using(var fs = File.Create(large)) fs.SetLength(24*1024*1024+1);
                    try { DocumentFiles.ReadAsync(large,CancellationToken.None).GetAwaiter().GetResult(); throw new Exception("Size limit"); }
                    catch(InvalidOperationException ex) { Check(ex.Message.Contains("24 MB")); }
                }
                finally { File.Delete(large); }
                try { Read("txt", new byte[]{65}, new CancellationToken(true)); throw new Exception("Cancellation"); }
                catch (OperationCanceledException) {}
                Check(!Directory.EnumerateFileSystemEntries(dir).Any());
            }
            finally { Directory.Delete(dir); }
        }
    }

    internal partial class Board
    {
        void ProbeFiles(bool preview)
        {
            Ensure(Body.AllowDrop && Get<Button>("ImportFile") != null && !CanImport,"file import mode gate");
            entered = true;
            Ensure(CanImport,"available after startup");
            busy = true;
            Ensure(!CanImport,"one file at a time");
            busy = false;
            entered = false;
            const string name = "产品周会纪要.docx";
            const string part = "我来核对报价单，明天下午三点前发给小周。";
            const string sample = "星河项目  ·  周会纪要\n\n讨论进展\n新版视觉方案已通过评审。\n\n行动项\n" + part +
                "\n我已请小林整理演示材料，周五前交付。\n\n已完成\n更新项目通讯录。";
            List<ChatLine> chosen = null;
            bool sent = false;
            void Record(List<ChatLine> lines,bool send) { chosen=lines;sent=send; }
            autoSend = true;
            var dlg = FilePreview(name,sample,null,true,Record);
            var root = (DockPanel)dlg.Win.Content;
            root.FontAndColor(Home);
            Layout(root,662,570,"FilePreview",preview);
            Ensure(chosen==null && !sent,"direct send must not skip file preview");
            var editor = Controls<TextBox>(dlg.Content).Single();
            editor.Text = "预览中的未选内容\n" + part.Replace("小周","小林") + "\n这句仅供本机预览";
            editor.Select(editor.Text.IndexOf("我来",StringComparison.Ordinal),part.Length);
            Layout(root,560,442,"FileCompact",preview);
            Press(dlg.Actions,"发送选区给 Codex");
            Ensure(sent && chosen.Count==1 && chosen[0].Text==part.Replace("小周","小林"),"file selection after editing");
            var at = new DateTime(2026,12,16,10,0,0);
            var prompt = AiTasks.Prompt(chosen,at,false,true);
            Ensure(!prompt.Contains(name) && !prompt.Contains("仅供本机") && !prompt.Contains("未选内容") &&
                !prompt.Contains("小周") && prompt.Contains("小林") && prompt.Contains("文件段落") && prompt.Contains("关闭文字整理"),"document prompt minimization");
            const string json = @"{""tasks"":[{""title"":""核对报价单"",""kind"":""todo"",""person"":""小林"",""project"":"""",""due"":"""",""change"":"""",""lines"":[1],""cleaned"":"""",""uncertain"":""""}]}";
            var tasks=AiTasks.Parse(json,chosen,at,false,true);
            Ensure(tasks.Single().Source == chosen[0].Text && tasks[0].EvidenceIds.Single()==1,"document evidence");
            var review=ReviewWindow(tasks,false,new List<ChatLine>{new ChatLine{Text="讨论进展"}},true);
            Ensure(Controls<Expander>(review.Content).Single().Header.ToString().Contains("段落"),"unused document text");
            Press(review.Actions,"放弃");
            chosen = null;
            dlg = FilePreview(name,sample,null,true,Record);
            Press(dlg.Actions,"取消");
            Ensure(chosen==null,"cancel before sending");
            dlg = FilePreview(name,part,null,true,Record);
            Press(dlg.Actions,"仅本次用本地模式");
            Ensure(!sent && chosen.Single().Text==part && autoSend,"one-time local override");
            autoSend = false;
            chosen = null;
            dlg = FilePreview("演示文档.pdf",new string('a',24001),"第 2 页未识别到文字。",false,Record);
            Press(dlg.Actions,"本地提取全文");
            Ensure(chosen==null && Controls<TextBlock>(dlg.Content).Any(t=>t.Text.Contains("第 2 页")),"visible PDF warning and input limit");
            editor = Controls<TextBox>(dlg.Content).Single();
            editor.Text = part;
            Press(dlg.Actions,"本地提取全文");
            var found=DocumentTasks.Extract(chosen,at);
            Ensure(!sent && found.Count==1 && found[0].Title.Contains("报价"),"local file flow");
            int repeats;
            var saved=Resolve(items,Plan(found,items,out repeats));
            Ensure(saved.Count==1 && Plan(found,saved,out repeats).Count==0 && repeats==1,"re-import deduplication");
            Ensure(items.Count==0 && !undo.Any() && !Directory.EnumerateFiles(store.Folder).Any(),"preview must not persist content");
            Console.WriteLine("File preview, editing, selected text, privacy, review and re-import OK");
        }
    }
}
