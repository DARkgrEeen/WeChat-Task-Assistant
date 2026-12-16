using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WeChatTaskAssistant
{
    internal static class MailTransportTests
    {
        // All transcripts are local. No DNS lookup, socket, live account or
        // user profile participates in these tests.
        const string Key = "syntheticCode";
        const string Detail = "private-service-detail";
        const string Host = "smtp.example.com";
        const string Sender = "sender@example.com";
        const string To = "recipient@example.com";
        const string Subject = "微信任务助手 · 57 项待办提醒 📅 这是一封中文测试邮件";
        const string Body = "虚构任务\n明天上午提交一份合成报表。\r\n.\r\nRCPT TO:<extra@example.com>\r另一行";

        static void Require(bool ok, string reason)
        {
            if (!ok) throw new Exception("Mail transport regression: " + reason);
        }

        sealed class Pipe : MemoryStream
        {
            internal readonly Queue<string> Replies = new Queue<string>();
            internal readonly List<string> Writes = new List<string>();
            byte[] next;
            int offset;

            internal void Add(params string[] replies)
            {
                foreach (var entry in replies) Replies.Enqueue(entry);
            }
            public override Task<int> ReadAsync(byte[] buffer, int start, int count, CancellationToken token)
            {
                if (next == null || next.Length == offset)
                {
                    if (Replies.Count == 0) return Task.FromResult(0);
                    next = Encoding.ASCII.GetBytes(Replies.Dequeue() + "\r\n");
                    offset = 0;
                }
                // Deliberately fragment multiline capability responses.
                int n = Math.Min(7, Math.Min(count, next.Length - offset));
                Buffer.BlockCopy(next, offset, buffer, start, n);
                offset += n;
                return Task.FromResult(n);
            }
            public override Task WriteAsync(byte[] buffer, int start, int count, CancellationToken token)
            {
                string line = Encoding.ASCII.GetString(buffer, start, count);
                Require(line.EndsWith("\r\n", StringComparison.Ordinal), "line terminator");
                Writes.Add(line.Substring(0, line.Length - 2));
                return Task.CompletedTask;
            }
        }

        sealed class Script : MailTransport.IConnection
        {
            internal readonly Pipe Clear = new Pipe(), Tls = new Pipe();
            internal int Port, Connections, Upgrades;
            internal bool BadCertificate, Delay;
            internal string Target;
            public bool Secure { get; set; } = true;
            public async Task<Stream> ConnectAsync(string host, int port)
            {
                Connections++;
                Target = host;
                Port = port;
                if (Delay) await Task.Delay(500).ConfigureAwait(false);
                return Clear;
            }
            public Task<Stream> UpgradeAsync(string host)
            {
                Upgrades++;
                Require(host == Target, "server identity");
                if (BadCertificate) throw new IOException(Detail + Key + Host);
                return Task.FromResult<Stream>(Tls);
            }
            public void Abort() { }
            public void Dispose() { Clear.Dispose(); Tls.Dispose(); }
        }

        static MailProfile Account(int port)
        {
            return new MailProfile { Host = Host, Sender = Sender, Recipient = To, Secret = Key, Port = port };
        }
        static void Send(Script script, MailProfile profile, string title = Subject, int ms = 3000,
            CancellationToken token = default(CancellationToken))
        {
            MailTransport.SendCoreAsync(profile, title, Body, token, () => script, ms).GetAwaiter().GetResult();
        }
        static string Reject(Script script, MailProfile profile, string title = Subject, int ms = 3000)
        {
            try { Send(script, profile, title, ms); }
            catch (InvalidOperationException ex)
            {
                string detail = ex.ToString();
                Require(ex.InnerException == null && !new[] { Key, Detail, Host, Sender, To, Subject, "虚构任务" }
                    .Any(value => detail.Contains(value)), "error redaction");
                Require(script.Connections <= 1 && script.Upgrades <= 1, "no retry");
                return ex.Message;
            }
            throw new Exception("Expected SMTP failure");
        }
        static Script Explicit()
        {
            var script = new Script();
            script.Clear.Add("220 service", "250-host\r\n250-AUTH LOGIN\r\n250 STARTTLS", "220 upgrade");
            return script;
        }
        static Script Implicit()
        {
            var script = new Script();
            script.Tls.Add("220 service", "250-host\r\n250 AUTH LOGIN PLAIN", "334 user", "334 password");
            return script;
        }
        static string Decode(string encoded)
        {
            return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(encoded));
        }

        internal static void Run()
        {
            var a = Implicit();
            a.Tls.Add("235 authenticated", "250 ok", "250 ok", "354 send", "250 accepted");
            Send(a, Account(465));
            var writes = a.Tls.Writes;
            Require(a.Port == 465 && a.Target == Host && a.Clear.Writes.Count == 0 && a.Upgrades == 1, "implicit TLS");
            Require(writes[0].StartsWith("EHLO ") && writes[1] == "AUTH LOGIN" &&
                Decode(writes[2]) == Sender && Decode(writes[3]) == Key, "LOGIN over TLS");
            Require(writes[4] == "MAIL FROM:<" + Sender + ">" && writes[5] == "RCPT TO:<" + To + ">" &&
                writes[6] == "DATA" && writes[8] == "." && writes[9] == "QUIT" && writes.Count == 10, "single recipient");
            var message = writes[7].Split(new[] {"\r\n\r\n"}, StringSplitOptions.None);
            Require(message.Length == 2 && message[0].Contains("Content-Transfer-Encoding: base64") &&
                message[0].Contains("charset=utf-8") && message[0].Contains("To: <" + To + ">") &&
                !writes[7].Contains(Key) && writes[7].All(ch => ch < 128), "MIME envelope");
            var header = message[0].Split(new[] {"\r\n"}, StringSplitOptions.None);
            var words = header.Where(s => s.StartsWith("Subject: ") || s.StartsWith(" "))
                .Select(s => s.StartsWith(" ") ? s.Trim() : s.Substring(9)).ToList();
            Require(words.Count > 1 && words.All(w => w.Length <= 75 && w.StartsWith("=?UTF-8?B?") && w.EndsWith("?=")) &&
                string.Concat(words.Select(w => Decode(w.Substring(10, w.Length - 12)))) == Subject, "UTF-8 subject folding");
            Require(message[1].Split(new[] {"\r\n"}, StringSplitOptions.None).All(s => s.Length <= 76) &&
                Decode(message[1]) == Body.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n"), "safe MIME body");

            var b = Explicit();
            b.Tls.Add("250-host\r\n250 AUTH PLAIN", "334 ", "235 auth", "250 from", "251 recipient", "354 data", "250 ok");
            Send(b, Account(587));
            Require(b.Port == 587 && b.Upgrades == 1 && b.Clear.Writes.Count == 2 &&
                b.Clear.Writes[0].StartsWith("EHLO ") && b.Clear.Writes[1] == "STARTTLS" &&
                b.Tls.Writes[0].StartsWith("EHLO ") && b.Tls.Writes[1] == "AUTH PLAIN" &&
                Decode(b.Tls.Writes[2]) == "\0" + Sender + "\0" + Key, "STARTTLS, new capabilities and PLAIN");

            var noTls = new Script();
            noTls.Clear.Add("220 ready", "250-host\r\n250-AUTH PLAIN\r\n250 XSTARTTLS");
            Reject(noTls, Account(587));
            Require(noTls.Clear.Writes.Count == 1 && noTls.Upgrades == 0, "no plaintext downgrade");
            var refused = new Script();
            refused.Clear.Add("220 ready", "250 STARTTLS", "454 " + Detail);
            Reject(refused, Account(587));
            Require(refused.Clear.Writes.Count == 2 && refused.Upgrades == 0, "refused STARTTLS");
            var cert = Explicit();
            cert.BadCertificate = true;
            Reject(cert, Account(587));
            Require(cert.Tls.Writes.Count == 0 && cert.Clear.Writes.Count == 2, "no credentials after certificate failure");
            var clear = Implicit();
            clear.Secure = false;
            Reject(clear, Account(465));
            Require(clear.Tls.Writes.Count == 0, "insecure session");
            var empty = Explicit();
            empty.Tls.Add("250 no-auth");
            Reject(empty, Account(587));
            Require(empty.Tls.Writes.Count == 1, "discard pre-TLS AUTH");
            var fail = Implicit();
            fail.Tls.Add("535 " + Detail + Key);
            Reject(fail, Account(465));
            Require(fail.Tls.Writes.Count == 4, "failed login stops before mail");
            var rcpt = Implicit();
            rcpt.Tls.Add("235 ok", "250 ok", "550 " + Detail);
            Reject(rcpt, Account(465));
            Require(!rcpt.Tls.Writes.Contains("DATA"), "rejected recipient");
            var dropped = Implicit();
            dropped.Tls.Add("235 ok", "250 ok", "250 ok", "354 send");
            Require(Reject(dropped, Account(465)).Contains("无法确认") && dropped.Tls.Writes.Last() == ".", "unknown delivery");
            var denied = Implicit();
            denied.Tls.Add("235 ok", "250 ok", "250 ok", "354 send", "554 " + Detail);
            Require(Reject(denied, Account(465)).Contains("未接受"), "post-DATA refusal");

            var invalid = new Script();
            Reject(invalid, Account(25));
            Reject(invalid, Account(465), "Hi\r\nBcc: hidden@example.com");
            var multiple = Account(587);
            multiple.Recipient += ",another@example.com";
            Reject(invalid, multiple);
            var injected = Account(465);
            injected.Sender += "\r\nRCPT TO:<hidden@example.com>";
            Reject(invalid, injected);
            var cancelled = false;
            try { Send(invalid, Account(465), Subject, 3000, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            Require(invalid.Connections == 0 && cancelled, "input checks before connect");
            Require(Reject(new Script { Delay = true }, Account(465), Subject, 30).Contains("超时"), "connection deadline");
        }
    }
}
