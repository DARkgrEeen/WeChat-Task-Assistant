using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WeChatTaskAssistant
{
    public static class StorageTests
    {
        private static void Expect(bool ok, string scenario)
        {
            if (!ok) throw new InvalidOperationException("Storage: " + scenario);
        }

        private static void Legacy(string dir)
        {
            // The original release serialized this synthetic record. Protect it
            // again here because DPAPI's current-user scope is not portable.
            const string xml = "<ArrayOfEntry xmlns=\"http://schemas.datacontract.org/2004/07/Shishi\" " +
                "xmlns:i=\"http://www.w3.org/2001/XMLSchema-instance\"><Entry>" +
                "<Created>2026-12-16T10:00:00</Created><DoneAt i:nil=\"true\"/>" +
                "<Due>2026-12-17T10:00:00</Due><Id>fixture-v1</Id><Kind>follow</Kind><Person>小李</Person>" +
                "<Remind>2026-12-16T10:10:00</Remind><Title>核对合同</Title></Entry></ArrayOfEntry>";
            var purpose = Encoding.UTF8.GetBytes("Shishi.Tasks.v1");
            var original = ProtectedData.Protect(Encoding.UTF8.GetBytes(xml), purpose, DataProtectionScope.CurrentUser);
            string file = Path.Combine(dir, "tasks.dat"), backup = Path.Combine(dir, "tasks.bak");
            File.WriteAllBytes(file, original);
            var storage = new Storage(dir);
            var entries = storage.Load();
            var item = entries.Single();
            Expect(item.Id == "fixture-v1" && item.Title == "核对合同" && item.Person == "小李" &&
                   item.Kind == "follow" && item.Due == item.Created.AddDays(1) &&
                   item.Remind == item.Created.AddMinutes(10) && item.DoneAt == null &&
                   item.LastFollow == null && item.FollowCount == 0 && !item.Inbox && item.InboxChange == "" &&
                   !item.Cancelled && item.History.Count == 0 && item.Attachments.Count == 0 && string.IsNullOrEmpty(item.Project),
                   "legacy fields and defaults");
            Expect(File.ReadAllBytes(file).SequenceEqual(original) && !File.Exists(backup), "read-only upgrade");
            item.Project = "试点项目";
            item.Cancelled = true;
            item.DoneAt = item.Created.AddHours(2);
            for (int i = 0; i < 64; i++)
                item.History.Add(new ProgressNote { At = item.Created.AddMinutes(i), Text = "进展 " + i });
            storage.Save(entries);
            Expect(File.ReadAllBytes(backup).SequenceEqual(original), "legacy backup intact");
            bool downgraded = false;
            try { ProtectedData.Unprotect(File.ReadAllBytes(file), purpose, DataProtectionScope.CurrentUser); downgraded = true; }
            catch (CryptographicException) { }
            Expect(!downgraded, "old client cannot silently strip data");
            var newer = storage.Load().Single();
            Expect(newer.Cancelled && newer.DoneAt == item.DoneAt && newer.Project == item.Project &&
                   newer.History.Count == 60 && newer.History[0].Text == "进展 4" &&
                   newer.History[59].At == item.Created.AddMinutes(63) && item.History.Count == 64,
                   "upgrade and retain 60 newest notes without mutating input");
            byte[] good = File.ReadAllBytes(file);
            item.Project = new string('新', 101);
            bool refused = false;
            try { storage.Save(entries); } catch (InvalidDataException) { refused = true; }
            Expect(refused, "project length");
            item.Project = null;
            item.History.Last().Text = new string('新', 501);
            refused = false;
            try { storage.Save(entries); } catch (InvalidDataException) { refused = true; }
            Expect(refused && File.ReadAllBytes(file).SequenceEqual(good), "note length and prior copy intact");
            File.Delete(file);
            File.Delete(backup);
        }

        private static void LegacyV2(string dir)
        {
            // Serialized by the 2.0 release with a synthetic project and progress note.
            const string xml = "<ArrayOfEntry xmlns=\"http://schemas.datacontract.org/2004/07/Shishi\" " +
                "xmlns:i=\"http://www.w3.org/2001/XMLSchema-instance\"><Entry><Cancelled>true</Cancelled>" +
                "<Created>2026-12-16T10:00:00</Created><DoneAt>2026-12-16T12:00:00</DoneAt>" +
                "<Due>2026-12-17T10:00:00</Due><History><ProgressNote><At>2026-12-16T11:00:00</At>" +
                "<Text>等待确认</Text></ProgressNote></History><Id>fixture-v2</Id><Kind>follow</Kind>" +
                "<Person>小李</Person><Project>项目乙</Project><Remind>2026-12-16T10:10:00</Remind>" +
                "<Title>核对合同</Title></Entry></ArrayOfEntry>";
            var purpose = Encoding.UTF8.GetBytes("Shishi.Tasks.v2");
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(xml), purpose, DataProtectionScope.CurrentUser);
            string file = Path.Combine(dir, "tasks.dat"), backup = Path.Combine(dir, "tasks.bak");
            File.WriteAllBytes(file, bytes);
            var storage = new Storage(dir);
            var entries = storage.Load();
            var old = entries.Single();
            Expect(old.Id == "fixture-v2" && old.Project == "项目乙" && old.History.Single().Text == "等待确认" &&
                   old.Cancelled && old.DoneAt == old.Created.AddHours(2) && old.LastFollow == null &&
                   !old.Inbox && old.InboxChange == "" && old.FollowCount == 0 && old.Attachments.Count == 0 &&
                   File.ReadAllBytes(file).SequenceEqual(bytes),
                   "read v2 without rewriting, no inferred follow-ups");
            var when = new DateTime(2026, 12, 17, 9, 35, 0, DateTimeKind.Local);
            entries.Add(new Entry { Title = "确认会议日期", Kind = "follow", FollowCount = 4, LastFollow = when });
            entries[1].InboxChange = "cancel";
            entries.Add(new Entry { Title = "记录待整理", Kind = "check", Inbox = true });
            foreach (var change in new[] { "complete", "cancel", "reschedule", "check" })
                entries.Add(new Entry { Title = "待确认的任务变更", Kind = "check", Inbox = true, InboxChange = change });
            storage.Save(entries);
            Expect(File.ReadAllBytes(backup).SequenceEqual(bytes), "v2 original retained on first update");
            var result = storage.Load();
            Expect(result.Count == 7 && result[0].Cancelled && result[0].History.Single().Text == "等待确认" &&
                   result[1].FollowCount == 4 && result[1].LastFollow == when && !result[1].Inbox &&
                   result[2].Inbox && result[2].FollowCount == 0 && result[2].LastFollow == null,
                   "follow-up and inbox state retained");
            Expect(entries[1].InboxChange == "cancel" && result[1].InboxChange == "" && result[2].InboxChange == "" &&
                   result.Skip(3).All(e => e.Inbox) && result.Skip(3).Select(e => e.InboxChange)
                         .SequenceEqual(new[] { "complete", "cancel", "reschedule", "check" }),
                   "only pending inbox work retains a whitelisted change");
            var protectedData = File.ReadAllBytes(file);
            bool blocked = false;
            try { ProtectedData.Unprotect(protectedData, purpose, DataProtectionScope.CurrentUser); }
            catch (CryptographicException) { blocked = true; }
            Expect(blocked, "v2 cannot read or overwrite the current schema");
            result[2].InboxChange = "extra text";
            bool rejected = false;
            try { storage.Save(result); } catch (InvalidDataException) { rejected = true; }
            Expect(rejected && File.ReadAllBytes(file).SequenceEqual(protectedData), "invalid change never written");
            result[2].InboxChange = "";
            result[1].FollowCount = -1;
            bool refused = false;
            try { storage.Save(result); } catch (InvalidDataException) { refused = true; }
            Expect(refused && File.ReadAllBytes(file).SequenceEqual(protectedData), "negative count leaves current data intact");
            File.Delete(file);
            File.Delete(backup);
        }

        private static void LegacyV3AndAttachments(string dir)
        {
            const string xml = "<ArrayOfEntry xmlns=\"http://schemas.datacontract.org/2004/07/Shishi\" " +
                "xmlns:i=\"http://www.w3.org/2001/XMLSchema-instance\"><Entry><Cancelled>false</Cancelled>" +
                "<Created>2026-12-16T10:00:00</Created><DoneAt i:nil=\"true\"/><Due i:nil=\"true\"/>" +
                "<FollowCount>2</FollowCount><History><ProgressNote><At>2026-12-16T11:00:00</At>" +
                "<Text>补充附件</Text></ProgressNote></History><Id>fixture-v3</Id><Inbox>false</Inbox>" +
                "<InboxChange/><Kind>follow</Kind><LastFollow>2026-12-16T12:00:00</LastFollow>" +
                "<Person>小李</Person><Project>示例项目</Project><Remind i:nil=\"true\"/>" +
                "<Title>确认版式</Title></Entry></ArrayOfEntry>";
            var purpose = Encoding.UTF8.GetBytes("WeChatTaskAssistant.Tasks.v3");
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(xml), purpose, DataProtectionScope.CurrentUser);
            string file = Path.Combine(dir, "tasks.dat"), backup = Path.Combine(dir, "tasks.bak");
            File.WriteAllBytes(file, bytes);
            var storage = new Storage(dir);
            var entries = storage.Load();
            var task = entries.Single();
            Expect(task.Id == "fixture-v3" && task.Attachments.Count == 0 && task.FollowCount == 2 &&
                   task.LastFollow == task.Created.AddHours(2) && task.History.Single().Text == "补充附件" &&
                   File.ReadAllBytes(file).SequenceEqual(bytes) && !File.Exists(backup), "v3 opens read-only");
            foreach (string invalid in new[] { null, "", "report.pdf", @"C:report.pdf", @"C:\", @"C:\dir\",
                @"\\server\dir\file", @"\\?\C:\file", @"\\.\PhysicalDrive0", "https://example.invalid/report",
                @"C:\dir\..\file", @"C:\file:stream", @"C:\a*file", @"C:\nul.txt", @"R:\COM1\file",
                @"C:\Lpt² .pdf", @"C:\file.", "C:\\file ", @"R:\a\\file", @"R:\one/two" })
                Expect(!TaskAttachments.IsLocalPath(invalid), "invalid attachment path rejected");

            // These files need not exist. Missing references must survive restarts.
            const string sample = @"R:\示例\fixture-local version 1.psd";
            task.Attachments.Add(sample);
            var draft = task.Copy();
            draft.Attachments.Clear();
            Expect(task.Attachments.Single() == sample, "attachment edits isolated on copy");
            for (int i = 1; i < TaskAttachments.Limit; ++i) task.Attachments.Add(@"r:\示例\" + i + ".pdf");
            storage.Save(entries);
            var saved = File.ReadAllBytes(file);
            Expect(File.ReadAllBytes(backup).SequenceEqual(bytes) && !Encoding.UTF8.GetString(saved).Contains("fixture-local"),
                   "encrypted attachment references and original v3 backup");
            bool blocked = false;
            try { ProtectedData.Unprotect(saved, purpose, DataProtectionScope.CurrentUser); }
            catch (CryptographicException) { blocked = true; }
            Expect(blocked, "v3 cannot silently drop attachments");
            var loaded = storage.Load().Single();
            Expect(loaded.Attachments.SequenceEqual(task.Attachments) && loaded.History.Single().Text == "补充附件" &&
                   loaded.LastFollow == task.LastFollow && loaded.Project == task.Project, "v4 round trip");
            void RejectFiles(string reason)
            {
                bool refused = false;
                try { storage.Save(entries); } catch (InvalidDataException) { refused = true; }
                Expect(refused && File.ReadAllBytes(file).SequenceEqual(saved), reason);
            }
            task.Attachments.Add(@"R:\other.pdf");
            RejectFiles("too many attachments");
            task.Attachments = new List<string> { sample, sample.ToUpperInvariant() };
            RejectFiles("duplicate attachment");
            task.Attachments = new List<string> { @"\\server\share\file" };
            RejectFiles("network attachment");
            task.Attachments.Clear();
            storage.Save(entries);
            Expect(storage.Load().Single().Attachments.Count == 0, "attachment removal persisted");
            File.Delete(file);
            File.Delete(backup);
        }

        public static void Run()
        {
            var dir = Path.Combine(Path.GetTempPath(), "Wxtask-Storage-" + Guid.NewGuid().ToString("N"));
            var now = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Local);
            var task = new Entry { Id = "1", Title = "核对报价单", Kind = "follow", Person = "张经理",
                Due = now.AddDays(1), Remind = now, Created = now.AddDays(-1) };
            var done = new Entry { Id = "2", Title = "核对报价单", Kind = "follow", Person = "张经理",
                Due = now.AddDays(1), DoneAt = now, Created = now.AddDays(-1) };
            var tasks = new List<Entry> { done, task };
            var proposal = new Candidate { Person = "张经理", Title = "请 明天 核对报价单 一下！",
                Kind = "follow", Due = now.AddDays(1) };
            Expect(Storage.FindSimilar(tasks, proposal) == task, "active task wins");
            var otherProject = task.Copy();
            otherProject.Project = "乙方";
            proposal.Project = "甲方";
            Expect(Storage.FindSimilar(new List<Entry> {otherProject}, proposal) == null, "different projects");
            proposal.Project = "乙方";
            var related = new List<Entry> {task, otherProject};
            Expect(Storage.FindSimilar(related, proposal) == otherProject, "same project preferred");
            otherProject.Inbox = true;
            Expect(Storage.FindSimilar(related, proposal) == task, "skip unconfirmed inbox suggestions");
            otherProject.Inbox = false;
            otherProject.Cancelled = true;
            otherProject.DoneAt = now;
            Expect(Storage.FindSimilar(related, proposal) == task, "skip cancelled tasks");
            proposal.Project = null;
            proposal.Person = "小林";
            Expect(Storage.FindSimilar(tasks, proposal) == null, "different person");
            proposal.Person = "张经理";
            proposal.Due = now.AddDays(3);
            Expect(Storage.FindSimilar(tasks, proposal) == null, "another day");
            proposal.Update = true;
            proposal.Title = "核对报价单改到周五";
            Expect(Storage.FindSimilar(tasks, proposal) == task, "rescheduled");
            proposal.Title = "核对发票";
            Expect(Storage.FindSimilar(tasks, proposal) == null, "different request");

            Directory.CreateDirectory(dir);
            try
            {
                Legacy(dir);
                LegacyV2(dir);
                LegacyV3AndAttachments(dir);
                var store = new Storage(dir);
                var data = Path.Combine(dir, "tasks.dat");
                var backup = Path.Combine(dir, "tasks.bak");
                var pending = Path.Combine(dir, "tasks.dat.new");
                File.WriteAllBytes(pending, new byte[] { 0 });
                Expect(store.Load().Count == 0 && !File.Exists(pending), "interrupted write cleanup");
                store.Save(tasks);
                var stale = new Storage(dir);
                var first = stale.Load();
                Expect(first.Count == 2 && first[0].DoneAt == now && first[1].DoneAt == null &&
                       first[1].Person == task.Person && first[1].Due == task.Due &&
                       first[1].Remind == task.Remind && first[1].Created == task.Created, "round trip");
                // A blocked atomic replace must not leak its staging file or
                // leave the store in a state that cannot be retried.
                bool replaceFailed = false;
                using (var reader = new FileStream(data, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    try { store.Save(new List<Entry>()); }
                    catch (IOException) { replaceFailed = true; }
                    catch (UnauthorizedAccessException) { replaceFailed = true; }
                }
                Expect(replaceFailed && !File.Exists(pending) && stale.Load().Count == 2,
                       "failed replace cleaned, original preserved");
                for (int i = 0; i < 12; ++i)
                {
                    task.Title = "Private-test-data-" + i.ToString();
                    store.Save(tasks);
                }
                Expect(Directory.GetFiles(dir).Length == 2 && File.Exists(backup), "bounded backup");
                foreach (string path in Directory.GetFiles(dir))
                    Expect(!Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("Private-test-data"),
                           "no raw task data on disk");
                bool blocked = false;
                try { stale.Save(first); } catch (IOException) { blocked = true; }
                Expect(blocked && stale.Load()[1].Title == task.Title, "concurrent update protected");

                var broken = new byte[] { 1, 2, 3 };
                File.WriteAllBytes(data, broken);
                bool alerted = false;
                try { store.Load(); }
                catch (InvalidDataException ex) { alerted = ex.Message.Contains("tasks.bak"); }
                Expect(alerted, "explain recovery");
                blocked = false;
                try { store.Save(new List<Entry>()); } catch (InvalidOperationException) { blocked = true; }
                Expect(blocked && File.ReadAllBytes(data).SequenceEqual(broken), "do not overwrite");
                File.Copy(backup, data, true);
                Expect(store.Load()[1].Title == "Private-test-data-10", "previous revision recoverable");
                store.Save(new List<Entry>());
                Expect(store.Load().Count == 0 && Directory.GetFiles(dir).Length == 2,
                       "empty state and safe cleanup");
            }
            finally
            {
                foreach (string name in new[] { "tasks.dat", "tasks.bak", "tasks.lock", "tasks.dat.new" })
                    File.Delete(Path.Combine(dir, name));
                Directory.Delete(dir);
            }
        }
    }
}
