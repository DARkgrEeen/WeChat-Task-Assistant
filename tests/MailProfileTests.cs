using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WeChatTaskAssistant
{
    internal static class MailProfileTests
    {
        private const string Sender = "test.account+mail@example.invalid";
        private const string Recipient = "receiver@example.invalid";
        private const string Host = "smtp-1.example.invalid";
        private const string Secret = "synthetic-test-only-123";
        private static readonly byte[] Purpose = Encoding.ASCII.GetBytes("WeChatTaskAssistant.MailProfile.v1");

        private static MailProfile Profile()
        {
            return new MailProfile { Sender = Sender, Recipient = Recipient, Host = Host, Secret = Secret };
        }

        private static void Check(bool ok, string scenario)
        {
            if (!ok) throw new InvalidOperationException("MailProfile: " + scenario);
        }

        private static void Reject<T>(Action operation) where T : Exception
        {
            try { operation(); }
            catch (T error)
            {
                Check(error.InnerException == null && !error.Message.Contains(Secret) &&
                      !error.Message.Contains(Sender) && !error.Message.Contains(Recipient) &&
                      !error.Message.Contains(Host), "error disclosed account data");
                return;
            }
            throw new InvalidOperationException("MailProfile: expected " + typeof(T).Name);
        }

        private static void ValidateInputs()
        {
            Profile().Validate();
            foreach (string bad in new[] {
                "a@example.invalid,b@example.invalid", "a@example.invalid;b@example.invalid",
                "Name <a@example.invalid>", "a@example.invalid\r\nBcc: b@example.invalid",
                "a@example.invalid\n", "a b@example.invalid", "a..b@example.invalid",
                ".a@example.invalid", "a.@example.invalid", "a@@example.invalid",
                "a@127.0.0.1", "a@[::1]", "a@host/path", "a@foo..example", "a@-foo.example",
                "a@localhost", new string('a', 65) + "@example.invalid" })
            {
                var wrongSender = Profile();
                wrongSender.Sender = bad;
                Reject<FormatException>(() => wrongSender.Validate());
                var wrongRecipient = Profile();
                wrongRecipient.Recipient = bad;
                Reject<FormatException>(() => wrongRecipient.Validate());
            }
            foreach (string bad in new[] {
                null, "", "localhost", "127.0.0.1", "127.1", "0x7f000001", "::1", "[::1]",
                "https://" + Host, Host + ":465", Host + "/", Host + "\\x", "name@" + Host,
                Host + "\n", Host + "\0", "smtp host.invalid", "a-.invalid", "a..example",
                new string('a', 64) + ".invalid" })
            {
                var cfg = Profile();
                cfg.Host = bad;
                Reject<FormatException>(() => cfg.Validate());
            }
            foreach (string bad in new[] { null, "", "  ", Secret + "\r", Secret + "\0", "\u2028",
                                           Secret + "\u2029", new string('a', 1025) })
            {
                var cfg = Profile();
                cfg.Secret = bad;
                Reject<FormatException>(() => cfg.Validate());
            }
            var invalid = Profile();
            invalid.Port = 25;
            Reject<FormatException>(() => invalid.Validate());
            invalid.Recipient = "";
            invalid.Validate();
            Check(!invalid.Enabled, "disabled even with stale fields");
        }

        public static void Run()
        {
            ValidateInputs();
            string dir = Path.Combine(Path.GetTempPath(), "MailProfile-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "mail.dat");
            try
            {
                var blank = MailProfile.Load(dir);
                Check(!blank.Enabled && blank.Sender == "" && blank.Recipient == "" && blank.Host == "" &&
                      blank.Secret == "" && blank.Port == 465 && !blank.IncludeTitles, "defaults");
                blank.Save(dir);
                Check(!Directory.Exists(dir), "disabled profile never created");
                var cfg = Profile();
                cfg.Save(dir);
                var first = MailProfile.Load(dir);
                Check(first.Enabled && first.Sender == Sender && first.Recipient == Recipient &&
                      first.Host == Host && first.Secret == Secret && first.Port == 465 && !first.IncludeTitles,
                      "minimal round trip");
                var bytes = File.ReadAllBytes(path);
                var raw = Encoding.UTF8.GetString(bytes);
                Check(!raw.Contains(Secret) && !raw.Contains(Sender) && !raw.Contains(Recipient) &&
                      !raw.Contains(Host), "no plaintext account data");
                byte[] plain = ProtectedData.Unprotect(bytes, Purpose, DataProtectionScope.CurrentUser);
                try
                {
                    Check(Encoding.UTF8.GetString(plain).Contains(Secret), "DPAPI protection");
                    plain[0] = 0;
                    File.WriteAllBytes(path, ProtectedData.Protect(plain, Purpose, DataProtectionScope.CurrentUser));
                    Reject<InvalidDataException>(() => MailProfile.Load(dir));
                }
                finally { Array.Clear(plain, 0, plain.Length); }

                File.WriteAllBytes(path, bytes);
                File.WriteAllBytes(path + ".tmp", bytes);
                Check(MailProfile.Load(dir).Enabled && !File.Exists(path + ".tmp"), "stale write cleanup");
                cfg.Secret = Secret + "\n";
                Reject<FormatException>(() => cfg.Save(dir));
                cfg.Secret = "replaced-synthetic-password";
                cfg.Port = 587;
                cfg.IncludeTitles = true;
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Reject<IOException>(() => cfg.Save(dir));
                Check(File.ReadAllBytes(path).SequenceEqual(bytes) && Directory.GetFiles(dir).Length == 1,
                      "failed write preserved old settings and removed staging file");
                cfg.Save(dir);
                var updated = MailProfile.Load(dir);
                Check(updated.Port == 587 && updated.IncludeTitles && updated.Secret == cfg.Secret &&
                      Directory.GetFiles(dir).SequenceEqual(new[] { path }), "updated with no backup");

                File.WriteAllBytes(path, new byte[] { 0, 1, 2 });
                Reject<InvalidDataException>(() => MailProfile.Load(dir));
                Check(new FileInfo(path).Length == 3, "failed load did not overwrite");
                using (var big = File.OpenWrite(path)) big.SetLength(16385);
                Reject<InvalidDataException>(() => MailProfile.Load(dir));
                cfg.Save(dir);
                File.WriteAllBytes(path + ".tmp", bytes);
                cfg.Recipient = "";
                cfg.Save(dir);
                Check(Directory.GetFiles(dir).Length == 0 && !MailProfile.Load(dir).Enabled,
                      "clear removes saved and pending credentials");
            }
            finally
            {
                if (Directory.Exists(dir))
                {
                    foreach (string file in Directory.GetFiles(dir)) File.Delete(file);
                    Directory.Delete(dir);
                }
            }
        }
    }
}
