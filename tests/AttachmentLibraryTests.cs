using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WeChatTaskAssistant
{
    internal static class AttachmentLibraryTests
    {
        static void Check(bool ok, string scenario)
        {
            if (!ok) throw new InvalidOperationException("Attachment library: " + scenario);
        }

        static void Reject(Action operation, string scenario)
        {
            try { operation(); }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException ||
                ex is UnauthorizedAccessException || ex is ArgumentException ||
                ex is InvalidOperationException || ex is FormatException) { return; }
            throw new InvalidOperationException("Unexpectedly accepted " + scenario);
        }

        static string Sample(string directory, string name, string content)
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, name);
            File.WriteAllText(path, content);
            return path;
        }

        static int CountFiles(string directory)
        {
            return Directory.Exists(directory)
                ? Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Length : 0;
        }

        static bool Inside(string folder, string path)
        {
            return Path.GetFullPath(path).StartsWith(folder + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }

        static void CopyAndReuse(string root)
        {
            var store = new Storage(Path.Combine(root, "tasks"));
            var library = new AttachmentLibrary(store);
            string folder = Path.Combine(store.Folder, "附件");
            var items = library.Save(store.Load(), new List<Entry> { new Entry { Title = "整理资料" } });
            Check(library.DirectoryPath == folder && !Directory.Exists(folder), "lazy default directory");

            string source = Sample(root, "海报.psd", "version-A");
            string alias = Sample(root, "海报副本.psd", "version-A");
            var proposal = items.Single().Copy();
            proposal.Attachments.AddRange(new[] { source, alias });
            items = library.Save(items, new List<Entry> { proposal });
            string shared = items.Single().Attachments.Single();
            Check(Inside(folder, shared) && File.ReadAllText(shared) == "version-A" && CountFiles(folder) == 1 &&
                  proposal.Attachments.SequenceEqual(new[] { source, alias }), "deduplicate without mutating draft");

            store = new Storage(store.Folder);
            library = new AttachmentLibrary(store);
            items = store.Load();
            var second = new Entry { Title = "复核海报", Attachments = { alias } };
            items = library.Save(items, new List<Entry> { items[0], second });
            Check(items.All(e => e.Attachments.Single() == shared) && CountFiles(folder) == 1,
                  "separate tasks reuse one copy after restart");
            File.WriteAllText(source, "version-B");
            var revision = new Entry { Title = "修订海报", Attachments = { source } };
            items = library.Save(items, items.Concat(new[] { revision }).ToList());
            string other = items.Last().Attachments.Single();
            Check(other != shared && File.ReadAllText(other) == "version-B" &&
                  File.ReadAllText(shared) == "version-A" && CountFiles(folder) == 2,
                  "same filename and length do not overwrite a different version");

            // A user can edit a stored file directly, even preserving size and mtime.
            var modified = File.GetLastWriteTimeUtc(shared);
            File.WriteAllText(shared, "version-C");
            File.SetLastWriteTimeUtc(shared, modified);
            var reimport = new Entry { Title = "使用初稿", Attachments = { alias } };
            items = library.Save(items, items.Concat(new[] { reimport }).ToList());
            Check(File.ReadAllText(items.Last().Attachments.Single()) == "version-A" &&
                  File.ReadAllText(shared) == "version-C" && File.ReadAllText(alias) == "version-A",
                  "never trust a stale content hash or hard-link to the source");
            var removed = items.Select(e => e.Copy()).ToList();
            removed[0].Attachments.Clear();
            items = library.Save(items, removed);
            Check(items[1].Attachments.Single() == shared && File.Exists(shared), "other reference survives removal");
            library.Save(items, new List<Entry>());
            Check(File.Exists(shared) && File.Exists(other), "removing the last reference keeps stored files");
        }

        static void ChangeFolder(string root)
        {
            var store = new Storage(Path.Combine(root, "legacy"));
            string legacy = Sample(root, "进度表.txt", "old format");
            var current = new List<Entry> {
                new Entry { Title = "核对", Attachments = { legacy } },
                new Entry { Title = "初稿", DoneAt = DateTime.Today, Attachments = { legacy } }
            };
            store.Save(current);
            var library = new AttachmentLibrary(store);
            string folder = Path.Combine(root, "新目录");
            string setting = Path.Combine(store.Folder, "attachment-folder.dat");
            string data = Path.Combine(store.Folder, "tasks.dat");
            var before = File.ReadAllBytes(data);
            var unchanged = library.ChangeDirectory(current, folder, false);
            byte[] preference = File.ReadAllBytes(setting);
            Check(unchanged.All(e => e.Attachments.Single() == legacy) && CountFiles(folder) == 0 &&
                  File.ReadAllBytes(data).SequenceEqual(before), "settings only, no migration");
            Check(!Encoding.UTF8.GetString(preference).Contains(folder) &&
                  !Encoding.Unicode.GetString(preference).Contains(folder), "directory preference encrypted");
            store = new Storage(store.Folder);
            current = store.Load();
            library = new AttachmentLibrary(store);
            Check(library.DirectoryPath == folder, "restore custom directory");
            Reject(() => library.ChangeDirectory(current, legacy, false), "existing file as destination");
            Reject(() => library.ChangeDirectory(current, "", false), "empty destination");
            Check(library.DirectoryPath == folder && File.ReadAllBytes(setting).SequenceEqual(preference),
                  "invalid destination leaves configuration intact");

            string added = Sample(root, "会场.txt", "new files");
            var incoming = new Entry { Title = "确认会场", Attachments = { added } };
            current = library.Save(current, current.Concat(new[] { incoming }).ToList());
            string custom = current.Last().Attachments.Single();
            Check(Inside(folder, custom) && current[0].Attachments.Single() == legacy, "use new folder going forward");
            var migrated = library.ChangeDirectory(current, folder, true);
            string copy = migrated[0].Attachments.Single();
            Check(Inside(folder, copy) && migrated[1].Attachments.Single() == copy && migrated[1].DoneAt.HasValue &&
                  migrated[2].Attachments.Single() == custom && CountFiles(folder) == 2 &&
                  current[0].Attachments.Single() == legacy && File.ReadAllText(legacy) == File.ReadAllText(copy),
                  "explicit migration includes archived tasks and preserves existing copies and originals");
            Check(store.Load().SelectMany(e => e.Attachments).SequenceEqual(new[] { copy, copy, custom }),
                  "migrated paths persisted");
        }

        static void Rollback(string root)
        {
            var store = new Storage(Path.Combine(root, "rollback"));
            var library = new AttachmentLibrary(store);
            string first = Sample(root, "会议.txt", "minutes");
            string missing = Path.Combine(root, "缺失.txt");
            var current = new List<Entry> { new Entry { Title = "原任务", Attachments = { first, missing } } };
            store.Save(current);
            string folder = Path.Combine(root, "保存目录");
            library.ChangeDirectory(current, folder, false);
            var edit = current[0].Copy();
            edit.Title = "更新任务名称";
            current = library.Save(current, new List<Entry> { edit });
            Check(store.Load().Single().Attachments.SequenceEqual(new[] { first, missing }) && CountFiles(folder) == 0,
                  "unrelated edits never dereference missing legacy paths");

            string destination = Path.Combine(root, "迁入目录");
            string data = Path.Combine(store.Folder, "tasks.dat");
            var before = File.ReadAllBytes(data);
            Reject(() => library.ChangeDirectory(current, destination, true), "missing migration source");
            Check(CountFiles(destination) == 0 && library.DirectoryPath == folder &&
                  new AttachmentLibrary(new Storage(store.Folder)).DirectoryPath == folder &&
                  File.ReadAllBytes(data).SequenceEqual(before), "failed migration rolls back files, settings and list");

            var writer = new Storage(store.Folder);
            var newer = writer.Load();
            newer[0].Title = "其他实例已修改";
            writer.Save(newer);
            string source = Sample(root, "新增资料.txt", "pending");
            string prior = Sample(folder, "新增资料.txt", "unrelated");
            var proposal = new List<Entry> { new Entry { Title = "未保存", Attachments = { source } } };
            var attributes=File.GetAttributes(source);
            try
            {
                File.SetAttributes(source,attributes|FileAttributes.ReadOnly);
                Reject(() => library.Save(current, proposal), "stale list");
                Check((File.GetAttributes(source)&FileAttributes.ReadOnly)!=0,"read-only original preserved");
            }
            finally { File.SetAttributes(source,attributes); }
            Check(CountFiles(folder) == 1 && File.ReadAllText(prior) == "unrelated" &&
                  File.ReadAllText(source) == "pending" && writer.Load().Single().Title == newer[0].Title,
                  "concurrent save removes only its own new copies");
            File.WriteAllText(missing, "recovered");
            Reject(() => library.ChangeDirectory(current, destination, true), "stale migration");
            Check(CountFiles(destination) == 0 && new AttachmentLibrary(writer).DirectoryPath == folder &&
                  writer.Load().Single().Title == newer[0].Title, "stale migration preserves previous directory");
        }

        public static void Run()
        {
            string temp = Path.GetFullPath(Path.GetTempPath());
            string root = Path.Combine(temp, "Wxtask-Library-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                CopyAndReuse(root);
                ChangeFolder(root);
                Rollback(root);
            }
            finally
            {
                if (Path.GetDirectoryName(Path.GetFullPath(root)) == temp.TrimEnd(Path.DirectorySeparatorChar))
                    Directory.Delete(root, true);
            }
        }
    }
}
