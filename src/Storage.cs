using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Keep the XML data contract stable for encrypted v1-v3 lists.
[assembly: ContractNamespace("http://schemas.datacontract.org/2004/07/Shishi", ClrNamespace="WeChatTaskAssistant")]
namespace WeChatTaskAssistant
{
    // Only approved task fields cross this boundary. Screenshots and OCR input
    // never enter the serializer, even when a write fails.
    public sealed class Storage
    {
        // Schema 4 adds local attachment paths. A new DPAPI purpose for each schema
        // prevents older builds from silently discarding fields on save.
        private static readonly byte[][] Purposes = {
            Encoding.UTF8.GetBytes("WeChatTaskAssistant.Tasks.v4"),
            Encoding.UTF8.GetBytes("WeChatTaskAssistant.Tasks.v3"),
            Encoding.UTF8.GetBytes("Shishi.Tasks.v2"),
            Encoding.UTF8.GetBytes("Shishi.Tasks.v1")
        };
        private readonly string data, backup, pending, gate;
        private byte[] revision;
        private bool faulted;
        public string Folder { get; private set; }

        internal static string DefaultFolder(string root)
        {
            string current = Path.Combine(root, "WeChatTaskAssistant");
            string older = Path.Combine(root, "Shishi");
            bool hasTasks(string path) => File.Exists(Path.Combine(path,"tasks.dat")) ||
                File.Exists(Path.Combine(path,"tasks.bak"));
            if (hasTasks(current)) return current;
            if (hasTasks(older) || (!Directory.Exists(current) && File.Exists(Path.Combine(older,"hotkey.txt"))))
                return older;
            return current;
        }

        public Storage(string folder = null)
        {
            Folder = Path.GetFullPath(folder ?? DefaultFolder(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
            data = Path.Combine(Folder, "tasks.dat");
            backup = Path.Combine(Folder, "tasks.bak");
            pending = Path.Combine(Folder, "tasks.dat.new");
            gate = Path.Combine(Folder, "tasks.lock");
        }

        private FileStream Acquire()
        {
            Directory.CreateDirectory(Folder);
            // A second instance must never clean up a writer's active file.
            return new FileStream(gate, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, 1, FileOptions.DeleteOnClose);
        }

        private static byte[] Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(bytes);
        }

        private static DataContractSerializer Serializer()
        {
            return new DataContractSerializer(typeof(List<Entry>),
                new DataContractSerializerSettings { MaxItemsInObjectGraph = Int32.MaxValue });
        }

        private static Entry Prepare(Entry item)
        {
            if (item == null) throw new InvalidDataException("任务数据不完整。");
            if (item.Project != null && item.Project.Length > 100)
                throw new InvalidDataException("项目名称不能超过 100 个字符。");
            if (item.Cancelled && !item.DoneAt.HasValue)
                throw new InvalidDataException("已取消的任务缺少取消时间。");
            if (item.FollowCount < 0) throw new InvalidDataException("跟进次数不能为负数。");
            // Never persist free-form chat text as an update marker. Clear
            // the marker when a task leaves the inbox, including older files.
            string change = item.Inbox ? item.InboxChange ?? "" : "";
            if (change != "" && change != "complete" && change != "cancel" && change != "reschedule" && change != "check")
                throw new InvalidDataException("无法识别收集箱中的任务变更类型。");
            var history = item.History;
            if (history != null && history.Any(n => n == null || n.Text == null || n.Text.Length > 500))
                throw new InvalidDataException("进展记录不完整或超过 500 个字符。");
            var files = item.Attachments;
            if (files != null && (files.Count > TaskAttachments.Limit || files.Any(path => !TaskAttachments.IsLocalPath(path)) ||
                                  files.Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count))
                throw new InvalidDataException("任务附件路径无效、重复或超过 " + TaskAttachments.Limit + " 个。");
            if (files != null && history != null && history.Count <= 60 && change == item.InboxChange) return item;
            // Older records may lack History or Attachments. Keep older snapshots in memory
            // untouched when limiting the on-disk copy to the latest 60 notes.
            var copy = item.Copy();
            copy.InboxChange = change;
            if (copy.History.Count > 60) copy.History.RemoveRange(0, copy.History.Count - 60);
            return copy;
        }

        private static byte[] Encrypt(List<Entry> items)
        {
            using (var stream = new MemoryStream())
            {
                Serializer().WriteObject(stream, items.Select(Prepare).ToList());
                var plain = stream.ToArray();
                try { return ProtectedData.Protect(plain, Purposes[0], DataProtectionScope.CurrentUser); }
                finally
                {
                    Array.Clear(plain, 0, plain.Length);
                    Array.Clear(stream.GetBuffer(), 0, (int)stream.Length);
                }
            }
        }

        // Opening old data is read-only. The first approved save upgrades
        // it atomically and keeps the previous version as the .bak file.
        private static byte[] Unprotect(byte[] bytes)
        {
            for (int i = 0; i < Purposes.Length; ++i)
            {
                try { return ProtectedData.Unprotect(bytes, Purposes[i], DataProtectionScope.CurrentUser); }
                catch (CryptographicException) when (i + 1 < Purposes.Length) { }
            }
            throw new CryptographicException();
        }

        private static List<Entry> Decrypt(byte[] bytes)
        {
            byte[] plain = Unprotect(bytes);
            try
            {
                using (var stream = new MemoryStream(plain, false))
                {
                    var items = (List<Entry>)Serializer().ReadObject(stream);
                    if (items == null) throw new InvalidDataException();
                    return items.Select(Prepare).ToList();
                }
            }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        private InvalidDataException RecoveryMessage()
        {
            bool validBackup = false;
            if (File.Exists(backup))
            {
                try { Decrypt(File.ReadAllBytes(backup)); validBackup = true; }
                catch (Exception) { /* Keep both originals untouched. */ }
            }
            string action = validBackup
                ? "上一次备份可读取。请先退出程序，另存现有的 tasks.dat，再把 tasks.bak 复制为 tasks.dat 后重新打开。备份可能缺少最近的改动。"
                : "请核对是否为原电脑上的原 Windows 用户，或从可信备份恢复 tasks.dat。";
            return new InvalidDataException("无法读取任务文件，已停止写入并保留原件。" + action +
                Environment.NewLine + "文件夹  " + Folder);
        }

        public List<Entry> Load()
        {
            faulted = true;
            using (Acquire())
            {
                // Only this exact, uncommitted file may remain after a crash.
                File.Delete(pending);
                if (!File.Exists(data))
                {
                    if (File.Exists(backup)) throw RecoveryMessage();
                    revision = null;
                    faulted = false;
                    return new List<Entry>();
                }
                var bytes = File.ReadAllBytes(data);
                List<Entry> items;
                try { items = Decrypt(bytes); }
                catch (Exception) { throw RecoveryMessage(); }
                revision = Hash(bytes);
                faulted = false;
                return items;
            }
        }

        public void Save(List<Entry> items)
        {
            if (items == null || items.Any(x => x == null)) throw new ArgumentException("任务数据不完整。");
            if (faulted) throw new InvalidOperationException("上次读取失败，文件已保护。请先恢复任务文件。");
            using (Acquire())
            {
                bool exists = File.Exists(data);
                if (revision == null ? exists || File.Exists(backup)
                                     : !exists || !Hash(File.ReadAllBytes(data)).SequenceEqual(revision))
                    throw new IOException("任务文件已在别处更改。请重新打开程序以读取最新任务。");

                byte[] encrypted = Encrypt(items);
                byte[] next = Hash(encrypted);
                File.Delete(pending);
                try
                {
                    using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        file.Write(encrypted, 0, encrypted.Length);
                        file.Flush(true);
                    }
                    if (exists) File.Replace(pending, data, backup);
                    else File.Move(pending, data);
                    revision = next;
                }
                finally { File.Delete(pending); }
            }
        }

        private static string Key(string value)
        {
            return Regex.Replace((value ?? "").Normalize(NormalizationForm.FormKC).ToLowerInvariant(),
                                 @"[^\p{L}\p{N}]", "");
        }

        private static string TaskKey(string value)
        {
            string key = Key(value);
            string core = Regex.Replace(key,
                @"(?:今天|今日|明天|明日|后天|昨天|今晚|明晚|今早|明早|(?:本|这|下)?(?:周|星期|礼拜)[一二三四五六日天]|上午|下午|中午|晚上|早上|下班前|尽快|麻烦|帮忙|帮我|一下|改到|改为|延至|推迟到|[0-9一二三四五六七八九十两]{1,2}点(?:半)?前?)", "");
            core = Regex.Replace(core, @"^(?:请你|请|你把|我来|跟进|提醒|确认一下)+", "");
            return core.Length >= 2 ? core : key;
        }

        private static HashSet<string> Pairs(string key)
        {
            var pairs = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 1; i < key.Length; i++) pairs.Add(key.Substring(i - 1, 2));
            return pairs;
        }

        // Suggestions only. An update still needs to be accepted in the UI.
        public static Entry FindSimilar(List<Entry> items, Candidate candidate)
        {
            if (items == null || candidate == null) return null;
            string title = TaskKey(candidate.Title), person = Key(candidate.Person);
            if (title.Length == 0) return null;
            var pairs = Pairs(title);
            string project = (candidate.Project ?? "").Trim();
            Entry best = null;
            double bestScore = 0;
            foreach (var entry in items)
            {
                if (entry == null || entry.Cancelled || entry.Inbox) continue;
                string existingProject = (entry.Project ?? "").Trim();
                bool bothProjects = project.Length > 0 && existingProject.Length > 0;
                if (bothProjects && !string.Equals(project, existingProject, StringComparison.OrdinalIgnoreCase)) continue;
                string who = Key(entry.Person);
                if (who.Length > 0 && person.Length > 0 && who != person) continue;
                if (!candidate.Update && entry.Kind != candidate.Kind && entry.Kind != "check" &&
                    candidate.Kind != "check") continue;
                bool changedDay = entry.Due.HasValue && candidate.Due.HasValue &&
                                  entry.Due.Value.Date != candidate.Due.Value.Date;
                if (changedDay && !candidate.Update) continue;
                string existing = TaskKey(entry.Title);
                double score = 1;
                if (existing != title)
                {
                    if (Math.Min(existing.Length, title.Length) < 4 || entry.DoneAt.HasValue) continue;
                    var other = Pairs(existing);
                    score = 2.0 * pairs.Count(other.Contains) / (pairs.Count + other.Count);
                    if (candidate.Update && (existing.Contains(title) || title.Contains(existing)))
                        score = Math.Max(score, 0.85);
                    if (score < (candidate.Update ? 0.66 : 0.79)) continue;
                }
                if (!entry.DoneAt.HasValue) score += 2;
                if (bothProjects) score += 0.1;
                if (who.Length > 0 && who == person) score += 0.1;
                if (entry.Due.HasValue && candidate.Due == entry.Due) score += 0.1;
                if (score > bestScore) { best = entry; bestScore = score; }
            }
            return best;
        }
    }
}
