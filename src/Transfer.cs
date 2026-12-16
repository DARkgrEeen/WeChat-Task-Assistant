using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace WeChatTaskAssistant
{
    // File format: magic | salt (16) | IV (16) | AES-CBC ciphertext | HMAC-SHA256.
    // The tag covers every preceding byte. All parameters are fixed by the version.
    // Version 2 adds a project, cancellation flag and bounded notes to each task.
    // Version 3 (app 2.1) appends the latest follow-up, count and inbox state.
    public static class Transfer
    {
        private const int Current = 3;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("WXTASK03");
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private const int SaltSize = 16, Block = 16, TagSize = 32, Iterations = 600000;
        private const int MaxBytes = 32 * 1024 * 1024, MaxTasks = 50000;
        private const string Invalid = "迁移文件格式错误、版本不支持或内容不完整。请重新导出。";
        private const string TooLarge = "迁移文件过大，最多支持 5 万条任务和 32 MB 文件。";
        private const string BadPassword = "口令不正确或迁移文件已损坏。请核对口令和文件。";

        private static void CheckPassword(string password)
        {
            if (password == null || password.Trim().Length < 8)
                throw new ArgumentException("请设置至少 8 个字符的迁移口令，首尾空格不计入长度。");
        }

        // Use distinct labeled keys while keeping the KDF work factor identical
        // for both encryption and authentication.
        private static void WithKeys(string password, byte[] salt, int version, Action<byte[], byte[]> action)
        {
            byte[] master = null, cipherKey = null, tagKey = null;
            try
            {
                using (var kdf = new Rfc2898DeriveBytes(password, salt, Iterations, HashAlgorithmName.SHA256))
                    master = kdf.GetBytes(32);
                using (var prf = new HMACSHA256(master))
                {
                    string prefix = (version < 3 ? "Shishi-v" : "WeChatTaskAssistant-v") + version.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-";
                    cipherKey = prf.ComputeHash(Encoding.ASCII.GetBytes(prefix + "encrypt"));
                    tagKey = prf.ComputeHash(Encoding.ASCII.GetBytes(prefix + "authenticate"));
                }
                action(cipherKey, tagKey);
            }
            finally
            {
                Wipe(master);
                Wipe(cipherKey);
                Wipe(tagKey);
            }
        }

        private static void Wipe(byte[] bytes)
        {
            if (bytes != null) Array.Clear(bytes, 0, bytes.Length);
        }

        private static void Validate(Entry item, HashSet<string> ids)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Id) || item.Id.Length > 128 ||
                !ids.Add(item.Id) || string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 8192 ||
                (item.Person != null && item.Person.Length > 1024) ||
                (item.Kind != "todo" && item.Kind != "follow" && item.Kind != "check"))
                throw new InvalidDataException("有任务的编号、标题、负责人或分类无效，请检查后重新导出。");
            if (item.Project != null && item.Project.Length > 100)
                throw new InvalidDataException("项目名称不能超过 100 个字符。");
            if (item.Cancelled && !item.DoneAt.HasValue)
                throw new InvalidDataException("已取消的任务缺少取消时间。");
            if (item.FollowCount < 0) throw new InvalidDataException("跟进次数不能为负数。");
            if (item.History != null && item.History.Exists(n => n == null || n.Text == null || n.Text.Length > 500))
                throw new InvalidDataException("进展记录不完整或超过 500 个字符。");
        }

        // Preserve the visible wall clock even if the other PC uses a different time zone.
        private static void WriteTime(BinaryWriter output, DateTime? value)
        {
            if (!value.HasValue) { output.Write((byte)255); return; }
            output.Write((byte)value.Value.Kind);
            output.Write(value.Value.Ticks);
        }

        private static DateTime? ReadTime(BinaryReader input)
        {
            byte kind = input.ReadByte();
            if (kind == 255) return null;
            long ticks = input.ReadInt64();
            if (kind > 2 || ticks < 0 || ticks > DateTime.MaxValue.Ticks)
                throw new InvalidDataException(Invalid);
            return new DateTime(ticks, (DateTimeKind)kind);
        }

        // Schema 3 uses one bounded byte. Zero and one retain the meanings
        // of the original inbox flag. No OCR sentence is stored in this field.
        private static readonly string[] InboxChanges = { "", "complete", "cancel", "reschedule", "check" };

        private static byte InboxCode(Entry item)
        {
            if (!item.Inbox) return 0;
            int code = Array.IndexOf(InboxChanges, item.InboxChange ?? "");
            if (code < 0) throw new InvalidDataException("无法识别收集箱中的任务变更类型。");
            return (byte)(code + 1);
        }

        // Explicit primitive fields only. No executable types, paths, serialized
        // objects or attachments can be restored from another machine.
        private static void WriteTasks(MemoryStream stream, List<Entry> items)
        {
            if (items == null) throw new ArgumentException("没有可导出的任务列表。");
            if (items.Count > MaxTasks) throw new InvalidDataException(TooLarge);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            using (var output = new BinaryWriter(stream, Utf8, true))
            {
                output.Write(items.Count);
                foreach (var item in items)
                {
                    Validate(item, ids);
                    output.Write(item.Id);
                    output.Write(item.Title);
                    output.Write(item.Kind);
                    output.Write(item.Person != null);
                    if (item.Person != null) output.Write(item.Person);
                    WriteTime(output, item.Due);
                    WriteTime(output, item.Remind);
                    WriteTime(output, item.DoneAt);
                    WriteTime(output, item.Created);
                    output.Write(item.Project != null);
                    if (item.Project != null) output.Write(item.Project);
                    output.Write(item.Cancelled);
                    var notes = item.History;
                    int total = notes == null ? 0 : notes.Count;
                    int keep = Math.Min(total, 60);
                    output.Write((byte)keep);
                    for (int i = total - keep; i < total; i++)
                    {
                        WriteTime(output, notes[i].At);
                        output.Write(notes[i].Text);
                    }
                    WriteTime(output, item.LastFollow);
                    output.Write(item.FollowCount);
                    output.Write(InboxCode(item));
                    if (stream.Length > MaxBytes - Magic.Length - SaltSize - Block * 2 - TagSize)
                        throw new InvalidDataException(TooLarge);
                }
            }
        }

        private sealed class TaskReader : BinaryReader
        {
            public TaskReader(byte[] plain) : base(new MemoryStream(plain, false), Utf8) { }

            // BinaryWriter.Write(string) stores a 7-bit encoded byte count.
            // Reject excessive lengths before allocating any field buffers,
            // even for a file deliberately crafted by a password holder.
            public string ReadField(int maxChars)
            {
                int count = Read7BitEncodedInt();
                if (count < 0 || count > 3 * maxChars || count > BaseStream.Length - BaseStream.Position)
                    throw new InvalidDataException(Invalid);
                var bytes = ReadBytes(count);
                try { return Utf8.GetString(bytes); }
                finally { Wipe(bytes); }
            }
        }

        private static List<Entry> ReadTasks(byte[] plain, int version)
        {
            using (var input = new TaskReader(plain))
            {
                int count = input.ReadInt32();
                if (count < 0 || count > MaxTasks) throw new InvalidDataException(Invalid);
                var items = new List<Entry>(count);
                var ids = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < count; i++)
                {
                    var entry = new Entry {
                        Id = input.ReadField(128), Title = input.ReadField(8192), Kind = input.ReadField(6),
                        Person = input.ReadBoolean() ? input.ReadField(1024) : null,
                        Due = ReadTime(input), Remind = ReadTime(input), DoneAt = ReadTime(input)
                    };
                    DateTime? created = ReadTime(input);
                    if (!created.HasValue) throw new InvalidDataException(Invalid);
                    entry.Created = created.Value;
                    if (version >= 2)
                    {
                        entry.Project = input.ReadBoolean() ? input.ReadField(100) : null;
                        entry.Cancelled = input.ReadBoolean();
                        int notes = input.ReadByte();
                        if (notes > 60) throw new InvalidDataException(Invalid);
                        for (int n = 0; n < notes; n++)
                        {
                            var at = ReadTime(input);
                            if (!at.HasValue) throw new InvalidDataException(Invalid);
                            entry.History.Add(new ProgressNote { At = at.Value, Text = input.ReadField(500) });
                        }
                    }
                    if (version >= 3)
                    {
                        entry.LastFollow = ReadTime(input);
                        entry.FollowCount = input.ReadInt32();
                        byte code = input.ReadByte();
                        if (code > InboxChanges.Length) throw new InvalidDataException(Invalid);
                        entry.Inbox = code != 0;
                        entry.InboxChange = code == 0 ? "" : InboxChanges[code - 1];
                    }
                    Validate(entry, ids);
                    items.Add(entry);
                }
                if (input.BaseStream.Position != input.BaseStream.Length) throw new InvalidDataException(Invalid);
                return items;
            }
        }

        public static void Export(string path, string password, List<Entry> items)
        {
            CheckPassword(password);
            if (!string.Equals(Path.GetExtension(path), ".wxtask", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("请把迁移文件保存为 .wxtask 格式。");
            string target = Path.GetFullPath(path);
            byte[] salt = new byte[SaltSize];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(salt);
            using (var plain = new MemoryStream())
            {
                try
                {
                    WriteTasks(plain, items);
                    WithKeys(password, salt, Current, (key, macKey) =>
                    {
                        using (var aes = Aes.Create())
                        using (var mac = new HMACSHA256(macKey))
                        using (var packet = new MemoryStream())
                        {
                            aes.Mode = CipherMode.CBC;
                            aes.Padding = PaddingMode.PKCS7;
                            aes.Key = key;
                            aes.GenerateIV();
                            packet.Write(Magic, 0, Magic.Length);
                            packet.Write(salt, 0, salt.Length);
                            packet.Write(aes.IV, 0, Block);
                            using (var encoder = aes.CreateEncryptor())
                            using (var stream = new CryptoStream(packet, encoder, CryptoStreamMode.Write, true))
                                stream.Write(plain.GetBuffer(), 0, (int)plain.Length);
                            var tag = mac.ComputeHash(packet.GetBuffer(), 0, (int)packet.Length);
                            packet.Write(tag, 0, tag.Length);
                            SaveAtomic(target, packet);
                        }
                    });
                }
                finally { Wipe(plain.GetBuffer()); }
            }
        }

        private static void SaveAtomic(string target, MemoryStream packet)
        {
            string tmp = Path.Combine(Path.GetDirectoryName(target), ".wxtask-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool owned = false;
            try
            {
                using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    owned = true;
                    packet.WriteTo(output);
                    output.Flush(true);
                }
                if (File.Exists(target)) File.Replace(tmp, target, null);
                else File.Move(tmp, target);
                owned = false;
            }
            finally { if (owned) File.Delete(tmp); }
        }

        public static List<Entry> Import(string path, string password)
        {
            CheckPassword(password);
            int headerSize = Magic.Length + SaltSize + Block;
            byte[] packet;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(file))
            {
                long size = file.Length;
                if (size > MaxBytes) throw new InvalidDataException(TooLarge);
                if (size < headerSize + Block + TagSize || (size - headerSize - TagSize) % Block != 0)
                    throw new InvalidDataException(Invalid);
                packet = reader.ReadBytes((int)size);
                if (packet.Length != size) throw new InvalidDataException(Invalid);
            }
            int version;
            switch (Encoding.ASCII.GetString(packet, 0, Magic.Length))
            {
                case "SHISHI01": version = 1; break;
                case "SHISHI02": version = 2; break;
                case "WXTASK03": version = 3; break;
                default: throw new InvalidDataException(Invalid);
            }
            var salt = new byte[SaltSize];
            var iv = new byte[Block];
            Buffer.BlockCopy(packet, Magic.Length, salt, 0, SaltSize);
            Buffer.BlockCopy(packet, Magic.Length + SaltSize, iv, 0, Block);
            List<Entry> result = null;
            WithKeys(password, salt, version, (key, macKey) =>
            {
                int signedBytes = packet.Length - TagSize;
                using (var mac = new HMACSHA256(macKey))
                {
                    var tag = mac.ComputeHash(packet, 0, signedBytes);
                    int difference = 0;
                    for (int i = 0; i < TagSize; i++) difference |= tag[i] ^ packet[signedBytes + i];
                    if (difference != 0) throw new InvalidDataException(BadPassword);
                }
                byte[] plain = null;
                try
                {
                    using (var aes = Aes.Create())
                    {
                        aes.Mode = CipherMode.CBC;
                        aes.Padding = PaddingMode.PKCS7;
                        using (var decryptor = aes.CreateDecryptor(key, iv))
                            plain = decryptor.TransformFinalBlock(packet, headerSize, signedBytes - headerSize);
                    }
                    result = ReadTasks(plain, version);
                }
                catch (Exception ex) when (ex is CryptographicException || ex is IOException ||
                    ex is ArgumentException || ex is FormatException)
                {
                    throw new InvalidDataException(Invalid);
                }
                finally { Wipe(plain); }
            });
            return result;
        }
    }
}
