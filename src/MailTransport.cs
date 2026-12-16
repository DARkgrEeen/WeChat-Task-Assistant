using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WeChatTaskAssistant
{
    internal static class MailTransport
    {
        const string Invalid = "邮件设置或内容无效，请检查发件邮箱、收件邮箱和授权码。";
        const string Network = "无法连接邮件服务，请检查网络、SMTP 服务器和端口。";
        const string Security = "无法建立安全的邮件连接。请检查 SMTP 端口和服务器证书，未发送授权码。";
        const string Auth = "邮箱认证失败。请确认已开启 SMTP 服务，并使用邮箱授权码。";
        const string Delivery = "邮件服务器未接受提醒，请检查邮箱设置和发送额度。";
        const string Unknown = "无法确认邮件是否已送达。请先检查收件箱，避免重复发送。";
        const string Hello = "EHLO [127.0.0.1]";
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        // Tests substitute a scripted stream. The public path always uses the
        // OS trust store, certificate name validation and revocation checks.
        internal interface IConnection : IDisposable
        {
            Task<Stream> ConnectAsync(string host, int port);
            Task<Stream> UpgradeAsync(string host);
            bool Secure { get; }
            void Abort();
        }

        sealed class SmtpConnection : IConnection
        {
            readonly TcpClient client = new TcpClient();
            SslStream tls;
            public async Task<Stream> ConnectAsync(string host, int port)
            {
                await client.ConnectAsync(host, port).ConfigureAwait(false);
                return client.GetStream();
            }
            public async Task<Stream> UpgradeAsync(string host)
            {
                tls = new SslStream(client.GetStream(), false);
                await tls.AuthenticateAsClientAsync(host, null, SslProtocols.None, true).ConfigureAwait(false);
                return tls;
            }
            public bool Secure
            {
                get { return tls != null && tls.IsAuthenticated && tls.IsEncrypted &&
                    (int)tls.SslProtocol >= (int)SslProtocols.Tls12; }
            }
            public void Abort() { client.Close(); }
            public void Dispose()
            {
                try { tls?.Dispose(); }
                finally { client.Close(); }
            }
        }

        static string Base64(string value, bool wrap = false)
        {
            var bytes = Utf8.GetBytes(value);
            try { return Convert.ToBase64String(bytes, wrap ? Base64FormattingOptions.InsertLineBreaks : Base64FormattingOptions.None); }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        static string Message(MailProfile p, string subject, string body)
        {
            if (string.IsNullOrWhiteSpace(subject) || subject.Length > 1024 ||
                subject.Any(c => char.IsControl(c) || c == '\u2028' || c == '\u2029') || body == null)
                throw new FormatException();
            // Keep each RFC 2047 word on its own line. Split only at Unicode
            // code point boundaries, even for a long title containing emoji.
            var words = new List<string>();
            for (int start = 0; start < subject.Length;)
            {
                int end = start;
                while (end < subject.Length)
                {
                    int next = end + (char.IsSurrogatePair(subject, end) ? 2 : 1);
                    if (Utf8.GetByteCount(subject.Substring(start, next - start)) > 42) break;
                    end = next;
                }
                words.Add("=?UTF-8?B?" + Base64(subject.Substring(start, end - start)) + "?=");
                start = end;
            }
            string domain = p.Sender.Substring(p.Sender.IndexOf('@') + 1);
            string normalized = body.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
            // No base64 line can start with a dot or inject SMTP commands.
            return "Date: " + DateTime.UtcNow.ToString("ddd, dd MMM yyyy HH:mm:ss +0000", CultureInfo.InvariantCulture) +
                "\r\nMessage-ID: <" + Guid.NewGuid().ToString("N") + "@" + domain + ">" +
                "\r\nFrom: <" + p.Sender + ">\r\nTo: <" + p.Recipient + ">" +
                "\r\nSubject: " + string.Join("\r\n ", words) +
                "\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8" +
                "\r\nContent-Transfer-Encoding: base64\r\n\r\n" + Base64(normalized, true);
        }

        sealed class Session
        {
            readonly CancellationToken token;
            Stream stream;
            internal volatile string Failure = Network;
            internal volatile bool Accepted;

            internal Session(CancellationToken token) { this.token = token; }

            async Task Write(string text)
            {
                token.ThrowIfCancellationRequested();
                var bytes = Encoding.ASCII.GetBytes(text + "\r\n");
                try { await stream.WriteAsync(bytes, 0, bytes.Length, token).ConfigureAwait(false); }
                finally { Array.Clear(bytes, 0, bytes.Length); }
            }

            // Accept one bounded, well-formed multiline response per command.
            // Never carry unconsumed cleartext bytes across STARTTLS.
            async Task<List<string>> Reply(int expected, int alternate = -1)
            {
                var result = new List<string>();
                var buffer = new byte[2048];
                var line = new StringBuilder();
                int first = -1;
                for (;;)
                {
                    token.ThrowIfCancellationRequested();
                    int count = await stream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                    if (count == 0) throw new IOException();
                    for (int i = 0; i < count; i++)
                    {
                        char c = (char)buffer[i];
                        if (line.Length >= 2048 || (line.Length > 0 && line[line.Length - 1] == '\r' && c != '\n'))
                            throw new IOException();
                        if (c != '\n') { line.Append(c); continue; }
                        if (line.Length < 4 || line[line.Length - 1] != '\r' || result.Count >= 64)
                            throw new IOException();
                        string value = line.ToString(0, line.Length - 1);
                        line.Clear();
                        int code;
                        if (!int.TryParse(value.Substring(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out code) ||
                            (first >= 0 && code != first) ||
                            (value.Length > 3 && value[3] != '-' && value[3] != ' ')) throw new IOException();
                        if (code != expected && code != alternate)
                        {
                            if (Failure == Unknown && code >= 400 && code < 600) Failure = Delivery;
                            throw new IOException();
                        }
                        first = code;
                        result.Add(value.Length > 4 ? value.Substring(4).Trim() : "");
                        if (value.Length > 3 && value[3] == '-') continue;
                        if (i != count - 1) throw new IOException();
                        return result;
                    }
                }
            }

            async Task Command(string text, int code, int alternate = -1)
            {
                await Write(text).ConfigureAwait(false);
                await Reply(code, alternate).ConfigureAwait(false);
            }

            internal async Task Submit(IConnection connection, MailProfile p, string message)
            {
                token.ThrowIfCancellationRequested();
                stream = await connection.ConnectAsync(p.Host, p.Port).ConfigureAwait(false);
                Failure = Security;
                if (p.Port == 587)
                {
                    await Reply(220).ConfigureAwait(false);
                    await Write(Hello).ConfigureAwait(false);
                    var plain = await Reply(250).ConfigureAwait(false);
                    if (!plain.Contains("STARTTLS", StringComparer.OrdinalIgnoreCase)) throw new IOException();
                    await Command("STARTTLS", 220).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                stream = await connection.UpgradeAsync(p.Host).ConfigureAwait(false);
                if (stream == null || !connection.Secure) throw new AuthenticationException();
                if (p.Port == 465) await Reply(220).ConfigureAwait(false);
                // Query the secure channel from scratch. Never trust an AUTH
                // capability announced before the TLS handshake.
                await Write(Hello).ConfigureAwait(false);
                var extensions = await Reply(250).ConfigureAwait(false);
                var methods = extensions.Where(x => x.StartsWith("AUTH ", StringComparison.OrdinalIgnoreCase) ||
                    x.StartsWith("AUTH=", StringComparison.OrdinalIgnoreCase))
                    .SelectMany(x => x.Substring(5).Split(' ', '\t')).ToArray();
                Failure = Auth;
                if (methods.Contains("LOGIN", StringComparer.OrdinalIgnoreCase))
                {
                    await Command("AUTH LOGIN", 334).ConfigureAwait(false);
                    await Command(Base64(p.Sender), 334).ConfigureAwait(false);
                    await Command(Base64(p.Secret), 235).ConfigureAwait(false);
                }
                else if (methods.Contains("PLAIN", StringComparer.OrdinalIgnoreCase))
                {
                    await Command("AUTH PLAIN", 334).ConfigureAwait(false);
                    await Command(Base64("\0" + p.Sender + "\0" + p.Secret), 235).ConfigureAwait(false);
                }
                else throw new AuthenticationException();

                Failure = "邮件服务器拒绝了发件地址，请核对发件邮箱。";
                await Command("MAIL FROM:<" + p.Sender + ">", 250).ConfigureAwait(false);
                Failure = "邮件服务器拒绝了收件地址，请核对收件邮箱。";
                await Command("RCPT TO:<" + p.Recipient + ">", 250, 251).ConfigureAwait(false);
                Failure = Delivery;
                await Command("DATA", 354).ConfigureAwait(false);
                await Write(message).ConfigureAwait(false);
                Failure = Unknown;
                await Command(".", 250).ConfigureAwait(false);
                Accepted = true;
                try { await Write("QUIT").ConfigureAwait(false); } catch { /* Already accepted. */ }
            }
        }

        internal static Task SendAsync(MailProfile profile, string subject, string body, CancellationToken token)
        {
            return SendCoreAsync(profile, subject, body, token, () => new SmtpConnection(), 45000);
        }

        internal static async Task SendCoreAsync(MailProfile profile, string subject, string body,
            CancellationToken token, Func<IConnection> open, int timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            if (profile == null) throw new InvalidOperationException(Invalid);
            var snapshot = new MailProfile { Host = profile.Host, Port = profile.Port, Sender = profile.Sender,
                Recipient = profile.Recipient, Secret = profile.Secret };
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var cancel = deadline.Token;
                var session = new Session(cancel) { Failure = Invalid };
                var stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                deadline.CancelAfter(timeoutMs);
                using (cancel.Register(() => stop.TrySetResult(true)))
                {
                    var work = Task.Run(async () => {
                        snapshot.Validate();
                        if (!snapshot.Enabled) throw new FormatException();
                        string message = Message(snapshot, subject, body);
                        cancel.ThrowIfCancellationRequested();
                        session.Failure = Network;
                        using (var connection = open())
                        using (cancel.Register(() => {
                            // Framework TCP and TLS calls may ignore cancellation.
                            // Do not block the UI while interrupting a socket.
                            _ = Task.Run(() => { try { connection.Abort(); } catch { } });
                        }))
                            await session.Submit(connection, snapshot, message).ConfigureAwait(false);
                    }, cancel);
                    try
                    {
                        if (await Task.WhenAny(work, stop.Task).ConfigureAwait(false) != work)
                        {
                            _ = work.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                            cancel.ThrowIfCancellationRequested();
                        }
                        await work.ConfigureAwait(false);
                    }
                    catch
                    {
                        if (session.Accepted) return;
                        if (session.Failure == Unknown) throw new InvalidOperationException(Unknown);
                        token.ThrowIfCancellationRequested();
                        throw new InvalidOperationException(deadline.IsCancellationRequested
                            ? "邮件发送超时，请检查网络后再试。" : session.Failure);
                    }
                }
            }
        }
    }
}
