using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WeChatTaskAssistant
{
    public static class TransferTests
    {
        private static void Expect(bool success, string scenario)
        {
            if (!success) throw new InvalidOperationException("Transfer: " + scenario);
        }

        private static void Reject<T>(Action action, string scenario) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Transfer did not reject: " + scenario);
        }

        private static void Legacy(string path)
        {
            // A synthetic export produced by the original EXE, not the current writer.
            const string sample = "U0hJU0hJMDEO4rdta18/WZbXsmhz+sk68BzNzWxJnpdk12ZtDQ+JFPSsAGwJWOgAMnSICaXEJEsM" +
                "b5GSIZat5ifmgTi3RcGmfwciOypIIs4DjZ/abif7DuAsgYRRF3oyoAYMn2dVNaqNqTyA5sRpsWZt42nvvHcMCHn0vl1UsZUl7AabitmqBCimr0cZlJ9YRZQiWtsRboY=";
            File.WriteAllBytes(path, Convert.FromBase64String(sample));
            var old = Transfer.Import(path, "legacy-test-password").Single();
            Expect(old.Id == "fixture-v1" && old.Title == "核对合同" && old.Person == "小李" &&
                   old.Kind == "follow" && old.Remind == old.Created.AddMinutes(10) &&
                   old.Due == old.Created.AddDays(1) && !old.Cancelled && old.DoneAt == null &&
                   old.LastFollow == null && old.FollowCount == 0 && !old.Inbox && old.InboxChange == "" &&
                   old.Attachments.Count == 0 && old.History.Count == 0 && string.IsNullOrEmpty(old.Project),
                   "import original v1 export");
            // A synthetic cancelled task with one progress note, exported by the 2.0 EXE.
            const string sampleV2 = "U0hJU0hJMDIySamGbL+10jJinbDABi1US///oRTj2MitK4k5UeVM7KWLmdH01ex1rtzeMW+x5XyJ3PwCkCHWRrYJDq" +
                "48fPuMQe0X62TiF0VLD0dQZrenFcmsT2xP+0hUbfRxuf7JdlAh5xPDSVRCGQ06i+rQIEkRVydqgIw94QU8wD6Bd1W4nxv" +
                "Fyqt+GRb2k1zYJo7O4cgfn0YLQZUPMgzOh2qtyeWs1lPGKx739iCWCpNU9a4ry785P70B+pF5vdfbvrMyU4s=";
            var v2 = Convert.FromBase64String(sampleV2);
            string display = Encoding.UTF8.GetString(v2);
            Expect(display.StartsWith("SHISHI02", StringComparison.Ordinal) &&
                !display.Contains("核对合同") && !display.Contains("legacy-test-password") &&
                !display.Contains("项目乙") && !display.Contains("等待确认"), "v2, no clear text");
            File.WriteAllBytes(path, v2);
            var previous = Transfer.Import(path, "legacy-test-password").Single();
            Expect(previous.Id == "fixture-v2" && previous.Project == "项目乙" && previous.Cancelled &&
                    previous.History.Single().Text == "等待确认" && previous.DoneAt == previous.Created.AddHours(2) &&
                    previous.LastFollow == null && previous.FollowCount == 0 && !previous.Inbox && previous.InboxChange == "" &&
                    previous.Attachments.Count == 0,
                    "import original v2 export, no automatic follow-ups");
            File.Delete(path);
        }

        public static void Run()
        {
            string dir = Path.Combine(Path.GetTempPath(), "Wxtask-Transfer-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "payload.wxtask");
            const string password = "试用口令-12345";
            var date = new DateTime(2026, 12, 16, 17, 12, 1, DateTimeKind.Local);
            var items = new List<Entry>
            {
                new Entry { Title = "私密合同-📝", Kind = "follow", Person = "同事甲", Due = date.Date,
                            Remind = date, Created = date.AddDays(-1), LastFollow = date.AddHours(-1), FollowCount = 2 },
                new Entry { Title = "Report", Kind = "todo", Person = null,
                            DoneAt = date.ToUniversalTime(), Created = date.AddDays(-3), Cancelled = true },
                new Entry { Title = "待核对", Kind = "check", Person = "", Inbox = true }
            };
            items[0].Project = "市场拓展";
            items[0].Attachments.Add(@"R:\示例\fixture-local version 1.psd");
            items[0].InboxChange = "complete";
            foreach (var change in new[] { "complete", "cancel", "reschedule", "check" })
                items.Add(new Entry { Title = "更新待核对", Kind = "check", Inbox = true, InboxChange = change });
            for (int i = 0; i < 65; ++i)
                items[0].History.Add(new ProgressNote { At = date.AddMinutes(i), Text = "测试进度 " + i });
            items[2].History.Add(new ProgressNote { At = date, Text = new string('数', 500) });
            Directory.CreateDirectory(dir);
            try
            {
                Legacy(path);
                Reject<ArgumentException>(() => Transfer.Export(path, "1234567", items), "short password");
                Reject<ArgumentException>(() => Transfer.Export(path, "           ", items), "blank password");
                var invalid = items[0].Copy();
                invalid.Inbox = true;
                invalid.InboxChange = "not a status";
                Reject<InvalidDataException>(() => Transfer.Export(path, password,
                    new List<Entry> { invalid }), "reject unrecognized inbox status");
                invalid.Inbox = false;
                invalid.InboxChange = "";
                invalid.FollowCount = -1;
                Reject<InvalidDataException>(() => Transfer.Export(path, password,
                    new List<Entry> { invalid }), "invalid follow-up count");
                invalid.FollowCount = items[0].FollowCount;
                invalid.Project = new string('个', 101);
                Reject<InvalidDataException>(() => Transfer.Export(path, password,
                    new List<Entry> { invalid }), "project too long");
                invalid.Project = null;
                invalid.History.Last().Text = new string('个', 501);
                Reject<InvalidDataException>(() => Transfer.Export(path, password,
                    new List<Entry> { invalid }), "note too long");
                Reject<InvalidDataException>(() => Transfer.Export(path, password,
                    new List<Entry> { items[0], items[0] }), "duplicate IDs");
                Expect(!File.Exists(path), "invalid input left no file");
                Transfer.Export(path, password, items);
                byte[] a = File.ReadAllBytes(path);
                var display = Encoding.UTF8.GetString(a);
                Expect(display.StartsWith("WXTASK03", StringComparison.Ordinal) &&
                    !display.Contains(items[0].Title) && !display.Contains(password) &&
                    !display.Contains(items[0].Project) && !display.Contains("测试进度"), "schema 3, no clear text");
                var result = Transfer.Import(path, password);
                Expect(items[0].Attachments.Count == 1 && result.All(entry => entry.Attachments.Count == 0),
                       "local attachment references remain on the source device");
                Expect(result.Count == items.Count && result[0].Title == items[0].Title &&
                    result[0].Id == items[0].Id && result[0].Created == items[0].Created &&
                    result[0].Remind == date && result[0].Remind.Value.Kind == date.Kind &&
                    result[0].Due == date.Date && result[0].Person == items[0].Person &&
                    result[1].DoneAt == items[1].DoneAt && result[1].DoneAt.Value.Kind == DateTimeKind.Utc &&
                    result[1].Person == null && result[2].Person == "" && result[2].Kind == "check",
                    "round trip across task kinds and dates");
                Expect(result[0].Project == items[0].Project && !result[0].Cancelled && result[1].Cancelled &&
                    result[0].History.Count == 60 && result[0].History.First().Text == "测试进度 5" &&
                    result[0].History.Last().At == date.AddMinutes(64) && items[0].History.Count == 65 &&
                    result[1].History.Count == 0 && result[2].History.Single().Text.Length == 500,
                    "new fields and history bounds");
                Expect(result[0].LastFollow == date.AddHours(-1) && result[0].LastFollow.Value.Kind == date.Kind &&
                    result[0].FollowCount == 2 && !result[0].Inbox && !result[1].Inbox && result[2].Inbox &&
                    result[2].LastFollow == null && result[2].FollowCount == 0, "follow-up and inbox round trip");
                Expect(result[0].InboxChange == "" && items[0].InboxChange == "complete" && result[2].InboxChange == "" &&
                    result.Skip(3).All(e => e.Inbox) && result.Skip(3).Select(e => e.InboxChange)
                        .SequenceEqual(new[] { "complete", "cancel", "reschedule", "check" }), "bounded inbox flags");
                Reject<InvalidDataException>(() => Transfer.Import(path, "错误口令-12345"), "incorrect password");
                items[0].Attachments.Clear();
                Transfer.Export(path, password, items);
                byte[] b = File.ReadAllBytes(path);
                Expect(a.Length == b.Length, "attachment paths do not increase the transfer payload");
                Expect(!a.SequenceEqual(b), "new random salt and IV");

                bool failed = false;
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    try { Transfer.Export(path, password, new List<Entry>()); }
                    catch (IOException) { failed = true; }
                    catch (UnauthorizedAccessException) { failed = true; }
                }
                Expect(failed && File.ReadAllBytes(path).SequenceEqual(b) && Directory.GetFiles(dir).Length == 1,
                       "failed replace preserves original and cleans staging file");

                a[45] ^= 1;
                File.WriteAllBytes(path, a);
                Reject<InvalidDataException>(() => Transfer.Import(path, password), "modified ciphertext");
                b[b.Length - 1] ^= 1;
                File.WriteAllBytes(path, b);
                Reject<InvalidDataException>(() => Transfer.Import(path, password), "modified tag");
                b[0] ^= 1;
                File.WriteAllBytes(path, b);
                Reject<InvalidDataException>(() => Transfer.Import(path, password), "unknown version");
                File.WriteAllBytes(path, new byte[3]);
                Reject<InvalidDataException>(() => Transfer.Import(path, password), "truncated");
                using (var big = File.OpenWrite(path)) big.SetLength(32 * 1024 * 1024 + 1);
                Reject<InvalidDataException>(() => Transfer.Import(path, password), "oversized");
            }
            finally
            {
                foreach (string file in Directory.GetFiles(dir)) File.Delete(file);
                Directory.Delete(dir);
            }
        }
    }
}
