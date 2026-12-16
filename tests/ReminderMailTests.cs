using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WeChatTaskAssistant
{
    internal static class ReminderMailTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 16, 11, 30, 0, DateTimeKind.Local);
        private const string Secret = "synthetic-secret-only";

        // Every instance is created with this recorder. No SMTP transport is invoked.
        private sealed class Outbox
        {
            internal readonly List<string> Warnings = new List<string>();
            internal int Count;
            internal string Subject, Body;
            internal MailProfile Address;
            internal CancellationToken Token;
            internal Task Response = Task.CompletedTask;

            internal ReminderMail Open(string folder)
            {
                return new ReminderMail(folder, Warnings.Add) {
                    Send = (profile, subject, body, token) => {
                        ++Count;
                        Address = profile;
                        Subject = subject;
                        Body = body;
                        Token = token;
                        return Response;
                    }
                };
            }
        }

        private static MailProfile Profile(bool titles = false)
        {
            return new MailProfile { Sender = "tester@example.invalid", Recipient = "target@example.invalid",
                Host = "smtp.example.invalid", Secret = Secret, IncludeTitles = titles };
        }

        private static List<Entry> Tasks()
        {
            var first = new Entry { Id = "private-record-id", Title = "合同标题甲\r\n标记",
                Kind = "todo", Person = "私密联系人", Project = "保密项目",
                Remind = Now.AddMinutes(-5), Due = Now.AddMinutes(15) };
            first.History.Add(new ProgressNote { At = Now.AddHours(-1), Text = "历史备注" });
            return new List<Entry> {
                first,
                new Entry { Title = "报价标题乙", Kind = "follow", Remind = Now, Due = Now.Date.AddDays(1) },
                new Entry { Title = "待核对标题丙", Kind = "check", Remind = Now },
                new Entry { Title = "排除完成", DoneAt = Now, Remind = Now },
                new Entry { Title = "排除取消", Cancelled = true, Remind = Now },
                new Entry { Title = "排除草稿", Inbox = true, Remind = Now },
                new Entry { Title = "排除未来", Remind = Now.AddDays(2) },
                new Entry { Title = "排除无提醒", Due = Now }
            };
        }

        private static void Check(bool ok, string scenario)
        {
            if (!ok) throw new InvalidOperationException("ReminderMail: " + scenario);
        }

        private static void PrivateFieldsHidden(Outbox sink)
        {
            string message = sink.Subject + "\n" + sink.Body;
            foreach (string token in new[] { "private-record-id", "私密联系人", "保密项目", "历史备注",
                                              "排除", "example.invalid", Secret })
                Check(!message.Contains(token), "unrelated personal data in subject or body");
        }

        private static async Task TestMessage(string dir)
        {
            var sink = new Outbox();
            using (var mail = sink.Open(dir))
            using (var cancel = new CancellationTokenSource())
            {
                await mail.CheckAsync(Tasks(), Now);
                Check(!mail.Profile.Enabled && sink.Count == 0 && !mail.Failed, "disabled on first use");
                bool invalid = false;
                try { await mail.TestAsync(new MailProfile(), cancel.Token); }
                catch (FormatException) { invalid = true; }
                Check(invalid && sink.Count == 0, "disabled test rejected");
                var draft = Profile(true);
                await mail.TestAsync(draft, cancel.Token);
                Check(sink.Count == 1 && sink.Address == draft && sink.Token == cancel.Token &&
                      sink.Subject.Contains("测试") && !sink.Body.Contains("标题甲") && !sink.Body.Contains("提醒时间"),
                      "test message uses unsaved settings and has no task details");
                PrivateFieldsHidden(sink);
                Check(!mail.Profile.Enabled && Directory.GetFiles(dir).Length == 0, "test does not save or reserve");
            }
        }

        private static async Task Delivery(string dir)
        {
            var sink = new Outbox();
            var tasks = Tasks();
            using (var mail = sink.Open(dir))
            {
                mail.Configure(Profile());
                await mail.CheckAsync(tasks, Now);
                Check(sink.Count == 1 && !mail.Failed && sink.Subject.Contains("3 项") &&
                      sink.Body.Contains("我来做") && sink.Body.Contains("等我跟进") && sink.Body.Contains("待确认") &&
                      sink.Body.Contains(Now.AddMinutes(-5).ToString("yyyy/MM/dd HH:mm")) &&
                      sink.Body.Contains(tasks[0].Due.Value.ToString("yyyy/MM/dd HH:mm")) &&
                      sink.Body.Contains(tasks[1].Due.Value.ToString("yyyy/MM/dd")), "one digest for due active tasks");
                PrivateFieldsHidden(sink);
                Check(!sink.Body.Contains("标题甲") && !sink.Body.Contains("标题乙") &&
                      !sink.Body.Contains("标题丙") && !sink.Subject.Contains("标题甲"), "titles hidden by default");
                Check(tasks[0].Remind == Now.AddMinutes(-5) && tasks[0].DoneAt == null &&
                      tasks[0].History.Count == 1, "delivery did not change task");
                await mail.CheckAsync(tasks, Now);
                Check(sink.Count == 1 && sink.Warnings.Count == 0, "same reminder not repeated");
                string ledger = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "mail-events.dat")));
                Check(!ledger.Contains(tasks[0].Id) && !ledger.Contains("合同标题甲") && !ledger.Contains(Secret),
                      "ledger contains no raw IDs, titles or credentials");
            }
            using (var mail = sink.Open(dir))
            {
                await mail.CheckAsync(tasks, Now.AddMinutes(1));
                Check(sink.Count == 1, "restart does not repeat delivered reminders");
                mail.Configure(Profile(true));
                var moved = tasks[0].Copy();
                moved.Remind = Now.AddMinutes(5);
                tasks[0] = moved;
                await mail.CheckAsync(tasks, Now.AddMinutes(4));
                Check(sink.Count == 1, "explicit reschedule waits until due");
                await mail.CheckAsync(tasks, Now.AddMinutes(5));
                Check(sink.Count == 2 && sink.Subject.Contains("1 项") && sink.Body.Contains("合同标题甲") &&
                      !sink.Subject.Contains("合同标题甲") && !sink.Body.Contains("标题乙") &&
                      !sink.Body.Contains("标题甲\r\n标记"), "new reminder includes title on opt-in");
                PrivateFieldsHidden(sink);
                var later = tasks.Select(t => t.Copy()).ToList();
                later[0].Remind = Now.AddMinutes(15);
                mail.Snoozed(tasks, later);
                tasks = later;
                await mail.CheckAsync(tasks, Now.AddMinutes(15));
                Check(sink.Count == 2, "same notification after desktop snooze");
            }
            using (var mail = sink.Open(dir))
            {
                await mail.CheckAsync(tasks, Now.AddMinutes(16));
                Check(sink.Count == 2, "snooze persisted across restart");
                tasks.Add(new Entry { Title = "新任务", Remind = tasks[0].Remind });
                await mail.CheckAsync(tasks, Now.AddMinutes(16));
                Check(sink.Count == 3 && sink.Body.Contains("新任务") && !sink.Body.Contains("合同标题甲"),
                      "another task at the same time is independent");
                mail.Configure(new MailProfile());
                Check(!mail.Profile.Enabled && Directory.GetFiles(dir).Length == 0, "clear account and event log");
            }
        }

        private static async Task FailedDelivery(string dir)
        {
            var tasks = Tasks();
            var sink = new Outbox { Response = Task.FromException(new IOException(Secret)) };
            using (var mail = sink.Open(dir))
            {
                mail.Configure(Profile());
                await mail.CheckAsync(tasks, Now);
                Check(sink.Count == 1 && mail.Failed && sink.Warnings.Count == 1 &&
                      !sink.Warnings[0].Contains(Secret) && !mail.Status.Contains(Secret),
                      "failed delivery reports sanitized warning");
                await mail.CheckAsync(tasks, Now);
                Check(sink.Count == 1, "ambiguous failure not retried");
            }
            sink.Response = Task.CompletedTask;
            using (var mail = sink.Open(dir))
            {
                await mail.CheckAsync(tasks, Now);
                Check(sink.Count == 1, "failed delivery not retried after restart");
                tasks[1].Remind = Now.AddMinutes(8);
                await mail.CheckAsync(tasks, Now.AddMinutes(8));
                Check(sink.Count == 2 && !mail.Failed && sink.Warnings.Count == 1, "new reminder still eligible");
            }
            File.WriteAllBytes(Path.Combine(dir, "mail-events.dat"), new byte[] { 0, 1, 2 });
            using (var mail = sink.Open(dir))
            {
                Check(mail.Failed && !mail.Profile.Enabled, "corrupted ledger blocks delivery");
                await mail.CheckAsync(tasks, Now);
                Check(sink.Count == 2, "no send on corrupt ledger");
                mail.Configure(new MailProfile());
            }
        }

        private static async Task LedgerAndDigestLimits(string dir)
        {
            var sink = new Outbox();
            // Cross both the digest limit of 50 and the recent-event limit of 512.
            var tasks = Enumerable.Range(1, 513).Select(i => new Entry {
                Title = "item-" + i.ToString("D3"), Remind = Now
            }).ToList();
            using (var mail = sink.Open(dir))
            {
                mail.Configure(Profile(true));
                await mail.CheckAsync(tasks, Now);
                Check(sink.Count == 1 && sink.Body.Contains("item-050") && !sink.Body.Contains("item-051") &&
                      sink.Body.Contains("463 项"), "digest truncated with remaining count");
            }
            using (var mail = sink.Open(dir))
            {
                await mail.CheckAsync(tasks, Now);
                Check(sink.Count == 1, "all still-active reminders retained across ledger pruning");
                using (var locked = new FileStream(Path.Combine(dir, "mail-events.dat"), FileMode.Open,
                                                   FileAccess.Read, FileShare.Read))
                    await mail.CheckAsync(Tasks(), Now);
                Check(sink.Count == 1 && mail.Failed && sink.Warnings.Count == 1 &&
                      !File.Exists(Path.Combine(dir, "mail-events.dat.tmp")),
                      "do not send if the reservation cannot be saved");
                mail.Configure(new MailProfile());
            }
        }

        private static async Task CancelPending(string dir, bool disable)
        {
            var pause = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sink = new Outbox { Response = pause.Task };
            using (var mail = sink.Open(dir))
            {
                mail.Configure(Profile());
                var pending = mail.CheckAsync(Tasks(), Now);
                Check(sink.Count == 1 && !pending.IsCompleted && sink.Token.CanBeCanceled, "send pending");
                // A fresh set of IDs is due while a previous send is still in flight.
                var another = mail.CheckAsync(Tasks(), Now);
                Check(another.IsCompleted && sink.Count == 1, "overlapping tick does not start another send");
                await another;
                if (disable) mail.Configure(new MailProfile());
                else mail.Dispose();
                string status = mail.Status;
                Check(sink.Token.IsCancellationRequested, "disabling or disposing cancels in-flight send");
                pause.TrySetCanceled();
                await pending;
                Check(!mail.Failed && mail.Status == status && sink.Warnings.Count == 0,
                      "cancel does not overwrite status or warn");
                if (disable)
                {
                    await mail.CheckAsync(Tasks(), Now);
                    Check(sink.Count == 1 && Directory.GetFiles(dir).Length == 0, "disabled stays off");
                }
            }
        }

        private static async Task Exercise()
        {
            string dir = Path.Combine(Path.GetTempPath(), "ReminderMail-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                await TestMessage(dir);
                await Delivery(dir);
                await FailedDelivery(dir);
                await LedgerAndDigestLimits(dir);
                await CancelPending(dir, true);
                await CancelPending(dir, false);
            }
            finally
            {
                foreach (string path in Directory.GetFiles(dir)) File.Delete(path);
                Directory.Delete(dir);
            }
        }

        public static void Run()
        {
            // The application's dispatcher is not pumping messages during verification.
            // Keep the entire async call chain off its synchronization context.
            Task.Run(Exercise).GetAwaiter().GetResult();
        }
    }
}
