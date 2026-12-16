using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WeChatTaskAssistant
{
    // Deliberately separate from Entry, task backups and migration files.
    internal sealed class MailProfile
    {
        private const int MaxBytes = 16384;
        private const string Name = "mail.dat";
        private static readonly byte[] Purpose = Encoding.ASCII.GetBytes("WeChatTaskAssistant.MailProfile.v1");
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Regex Label = new Regex(@"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\z");
        private static readonly Regex Suffix = new Regex(@"\A[A-Za-z]{2,63}\z");
        private static readonly Regex LocalPart = new Regex(@"\A[A-Za-z0-9!#$%&'*+=?^_`{|}~-]+(?:\.[A-Za-z0-9!#$%&'*+=?^_`{|}~-]+)*\z");

        internal string Sender { get; set; } = "";
        internal string Recipient { get; set; } = "";
        internal string Host { get; set; } = "";
        internal string Secret { get; set; } = "";
        internal int Port { get; set; } = 465;
        internal bool IncludeTitles { get; set; }
        internal bool Enabled { get { return !string.IsNullOrEmpty(Recipient); } }

        // Check DNS syntax only. Do not resolve names or contact the provider.
        private static bool Domain(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 253) return false;
            IPAddress ip;
            if (IPAddress.TryParse(value, out ip)) return false;
            var labels = value.Split('.');
            if (labels.Length < 2 || !Suffix.IsMatch(labels[labels.Length - 1])) return false;
            foreach (string label in labels)
                if (!Label.IsMatch(label)) return false;
            return true;
        }

        private static bool Address(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 254) return false;
            int at = value.IndexOf('@');
            return at > 0 && at <= 64 && at == value.LastIndexOf('@') &&
                   LocalPart.IsMatch(value.Substring(0, at)) && Domain(value.Substring(at + 1));
        }

        internal void Validate()
        {
            if (!Enabled) return;
            if (!Address(Sender)) throw new FormatException("请填写一个有效的发件邮箱，不要附带姓名或空格。");
            if (!Address(Recipient)) throw new FormatException("请只填写一个有效的收件邮箱。");
            if (!Domain(Host)) throw new FormatException("请填写 SMTP 服务器域名，不要包含协议、端口、路径或 IP 地址。");
            if (Port != 465 && Port != 587) throw new FormatException("SMTP 端口请选择 465 或 587。");
            if (string.IsNullOrWhiteSpace(Secret) || Secret.Length > 1024)
                throw new FormatException("请填写邮箱授权码，最长 1024 个字符。");
            foreach (char c in Secret)
                if (char.IsControl(c) || c == '\u2028' || c == '\u2029')
                    throw new FormatException("邮箱授权码中不能包含换行或控制字符。");
            try { Utf8.GetByteCount(Secret); }
            catch (EncoderFallbackException) { throw new FormatException("邮箱授权码包含无效字符。"); }
        }

        private byte[] Encrypt()
        {
            // Fixed capacity keeps plaintext in one memory buffer until DPAPI
            // takes a copy. The staging file only ever receives encrypted bytes.
            using (var stream = new MemoryStream(MaxBytes))
            {
                byte[] plain = null;
                try
                {
                    using (var output = new BinaryWriter(stream, Utf8, true))
                    {
                        output.Write((byte)1);
                        output.Write(Sender);
                        output.Write(Recipient);
                        output.Write(Host);
                        output.Write(Secret);
                        output.Write(Port);
                        output.Write(IncludeTitles);
                    }
                    plain = stream.ToArray();
                    return ProtectedData.Protect(plain, Purpose, DataProtectionScope.CurrentUser);
                }
                finally
                {
                    Array.Clear(stream.GetBuffer(), 0, (int)stream.Length);
                    if (plain != null) Array.Clear(plain, 0, plain.Length);
                }
            }
        }

        private static MailProfile Decrypt(byte[] encrypted)
        {
            byte[] plain = ProtectedData.Unprotect(encrypted, Purpose, DataProtectionScope.CurrentUser);
            try
            {
                using (var reader = new BinaryReader(new MemoryStream(plain, false), Utf8))
                {
                    if (reader.ReadByte() != 1) throw new InvalidDataException();
                    var profile = new MailProfile {
                        Sender = reader.ReadString(), Recipient = reader.ReadString(),
                        Host = reader.ReadString(), Secret = reader.ReadString(), Port = reader.ReadInt32()
                    };
                    byte titles = reader.ReadByte();
                    if (!profile.Enabled || titles > 1 || reader.BaseStream.Position != plain.Length)
                        throw new InvalidDataException();
                    profile.IncludeTitles = titles == 1;
                    profile.Validate();
                    return profile;
                }
            }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        private static FileStream Acquire(string path)
        {
            return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                                  FileShare.None, 1, FileOptions.DeleteOnClose);
        }

        internal static MailProfile Load(string folder)
        {
            try
            {
                string path = Path.Combine(folder, Name);
                using (Acquire(path))
                {
                    File.Delete(path + ".tmp");
                    using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var reader = new BinaryReader(file))
                    {
                        long size = file.Length;
                        if (size == 0 || size > MaxBytes) throw new InvalidDataException();
                        byte[] bytes = reader.ReadBytes((int)size);
                        if (bytes.Length != size) throw new InvalidDataException();
                        return Decrypt(bytes);
                    }
                }
            }
            catch (FileNotFoundException) { return new MailProfile(); }
            catch (DirectoryNotFoundException) { return new MailProfile(); }
            catch (Exception)
            {
                throw new InvalidDataException("无法读取邮箱设置。请使用原 Windows 用户，或重新配置邮箱。");
            }
        }

        internal void Save(string folder)
        {
            Validate();
            try
            {
                string path = Path.Combine(folder, Name);
                string pending = path + ".tmp";
                if (Enabled) Directory.CreateDirectory(folder);
                using (Acquire(path))
                {
                    File.Delete(pending);
                    if (!Enabled) { File.Delete(path); return; }
                    byte[] bytes = Encrypt();
                    if (bytes.Length > MaxBytes) throw new InvalidDataException();
                    try
                    {
                        using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            file.Write(bytes, 0, bytes.Length);
                            file.Flush(true);
                        }
                        if (File.Exists(path)) File.Replace(pending, path, null);
                        else File.Move(pending, path);
                    }
                    finally { File.Delete(pending); }
                }
            }
            catch (DirectoryNotFoundException) when (!Enabled) { }
            catch (Exception) { throw new IOException("无法更新邮箱设置。请检查本机目录权限或稍后再试。"); }
        }
    }
}
