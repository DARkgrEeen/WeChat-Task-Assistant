using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WeChatTaskAssistant
{
    // Entries still contain ordinary absolute paths, including older links.
    // A user-initiated save materializes only the new selections. Opening a
    // list, renaming a task and removing a link must not probe its files.
    public sealed class AttachmentLibrary
    {
        static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
        static readonly byte[] Purpose = Encoding.UTF8.GetBytes("WeChatTaskAssistant.AttachmentFolder.v1");
        readonly Storage store;
        readonly string preference;
        public string DefaultDirectory { get; private set; }
        public string DirectoryPath { get; private set; }
        internal Dictionary<string,string> Relocated { get; private set; }

        public AttachmentLibrary(Storage storage)
        {
            store = storage ?? throw new ArgumentNullException(nameof(storage));
            preference = Path.Combine(store.Folder, "attachment-folder.dat");
            DefaultDirectory = Path.Combine(store.Folder, "附件");
            DirectoryPath = ReadDirectory();
        }

        string ReadDirectory()
        {
            try
            {
                using (var stream = File.OpenRead(preference))
                using (var reader = new BinaryReader(stream))
                {
                    if (stream.Length == 0 || stream.Length > 128*1024) return null;
                    byte[] plain = ProtectedData.Unprotect(reader.ReadBytes((int)stream.Length),
                        Purpose, DataProtectionScope.CurrentUser);
                    try
                    {
                        string path = new UTF8Encoding(false,true).GetString(plain);
                        return TaskAttachments.IsLocalPath(path) ? path : null;
                    }
                    finally { Array.Clear(plain,0,plain.Length); }
                }
            }
            catch (FileNotFoundException) { return DefaultDirectory; }
            catch (DirectoryNotFoundException) { return DefaultDirectory; }
            // A damaged preference must not block unrelated task edits, or
            // silently redirect new files to an unintended location.
            catch (Exception) { return null; }
        }

        FileStream Acquire()
        {
            Directory.CreateDirectory(store.Folder);
            var gate = new FileStream(preference+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,
                FileShare.None,1,FileOptions.DeleteOnClose);
            if (Paths.Equals(DirectoryPath,ReadDirectory())) return gate;
            gate.Dispose();
            throw new IOException("附件目录已在别处更改，请重新打开程序。");
        }

        void CheckDirectory(string path)
        {
            if (!TaskAttachments.IsLocalPath(path) || Paths.Equals(path,store.Folder.TrimEnd('\\')) ||
                new DriveInfo(path).DriveType == DriveType.Network)
                throw new IOException("请选择本机上的专用附件文件夹，避开任务数据目录本身。");
            Directory.CreateDirectory(path);
        }

        // Keep the previous preference until the encrypted list commits. Old
        // source files are never removed, including when switching drives.
        void SetDirectory(string path, Action save)
        {
            string temp = preference+"."+Guid.NewGuid().ToString("N")+".tmp";
            string previous = temp+".bak";
            bool exists = File.Exists(preference);
            byte[] bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(path),Purpose,DataProtectionScope.CurrentUser);
            try
            {
                using (var file = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    file.Write(bytes,0,bytes.Length);
                    file.Flush(true);
                }
                if (exists) File.Replace(temp,preference,previous);
                else File.Move(temp,preference);
                try { save(); }
                catch
                {
                    if (exists) File.Replace(previous,preference,null);
                    else File.Delete(preference);
                    throw;
                }
                DirectoryPath = path;
                if (exists) TryDelete(previous);
            }
            finally { TryDelete(temp); }
        }

        static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static List<Entry> Rewrite(List<Entry> source, Func<string,string> map)
        {
            var result = new List<Entry>(source.Count);
            bool changed = false;
            foreach (var item in source)
            {
                if (item.Attachments.Count == 0) { result.Add(item); continue; }
                var links = item.Attachments.Select(map).Distinct(Paths).ToList();
                if (item.Attachments.SequenceEqual(links)) { result.Add(item); continue; }
                var copy = item.Copy();
                copy.Attachments = links;
                result.Add(copy);
                changed = true;
            }
            return changed ? result : source;
        }

        static HashSet<string> Known(List<Entry> items)
        {
            return new HashSet<string>(items.SelectMany(e=>e.Attachments),Paths);
        }

        internal static bool NeedsCopy(List<Entry> previous, List<Entry> proposed)
        {
            if (!proposed.Any(e=>e.Attachments.Count>0)) return false;
            var known = Known(previous);
            return proposed.Any(e=>e.Attachments.Any(p=>!known.Contains(p)));
        }

        public List<Entry> Save(List<Entry> previous, List<Entry> proposed)
        {
            if (!NeedsCopy(previous,proposed)) { store.Save(proposed); return proposed; }
            if (DirectoryPath == null) throw new IOException("请在「使用与设置」重新选择附件目录。");
            using (Acquire())
            {
                CheckDirectory(DirectoryPath);
                var known = Known(previous);
                using (var batch = new Copies(DirectoryPath,known))
                {
                    var result = Rewrite(proposed,p=>known.Contains(p) ? p : batch.Import(p));
                    store.Save(result);
                    batch.Commit();
                    return result;
                }
            }
        }

        public List<Entry> ChangeDirectory(List<Entry> current, string directory, bool migrate)
        {
            string path = (directory??"").Trim().Trim('"').Replace('/','\\').TrimEnd('\\');
            using (Acquire())
            {
                CheckDirectory(path);
                using (new FileStream(Path.Combine(path,Guid.NewGuid().ToString("N")+".tmp"),
                    FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)) { }
                using (var batch = new Copies(path,Known(current)))
                {
                    var result = migrate ? Rewrite(current,batch.Import) : current;
                    SetDirectory(path,()=>{ if (!ReferenceEquals(current,result)) store.Save(result); });
                    batch.Commit();
                    Relocated = batch.Mapping;
                    return result;
                }
            }
        }

        // One transaction per user action. Only compare linked files in the
        // chosen folder and direct name collisions, never scan unrelated files.
        sealed class Copies : IDisposable
        {
            readonly string directory;
            readonly List<string> existing;
            readonly Dictionary<string,string> hashes = new Dictionary<string,string>(Paths);
            readonly Dictionary<string,string> created = new Dictionary<string,string>(Paths);
            readonly Dictionary<string,string> byDigest = new Dictionary<string,string>();
            internal readonly Dictionary<string,string> Mapping = new Dictionary<string,string>(Paths);

            internal Copies(string directory, IEnumerable<string> known)
            {
                this.directory = directory;
                existing = known.Where(p=>Paths.Equals(Path.GetDirectoryName(p),directory)).ToList();
            }

            static string Digest(Stream file)
            {
                using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(file));
            }

            bool Same(string path, long length, string digest)
            {
                string other;
                if (hashes.TryGetValue(path,out other)) return other == digest;
                try
                {
                    var file = new FileInfo(path);
                    if (!file.Exists || file.Length != length || (file.Attributes & FileAttributes.ReparsePoint)!=0)
                        return false;
                    using (var stream = file.OpenRead()) other = hashes[path] = Digest(stream);
                    return other == digest;
                }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }

            internal string Import(string source)
            {
                if (!TaskAttachments.IsLocalPath(source) || new DriveInfo(source).DriveType==DriveType.Network)
                    throw new IOException("附件必须是可访问的本机文件。");
                string target;
                if (Mapping.TryGetValue(source,out target)) return target;
                try
                {
                    using (var file = File.OpenRead(source))
                    {
                        string digest = Digest(file);
                        if (!byDigest.TryGetValue(digest,out target))
                        {
                            target = existing.FirstOrDefault(p=>Same(p,file.Length,digest));
                            if (target == null) target = CopyUnique(source,file.Length,digest);
                            byDigest.Add(digest,target);
                        }
                        return Mapping[source] = target;
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw new IOException("无法保存附件「"+Path.GetFileName(source)+"」。请检查文件、目录权限和可用空间。",ex);
                }
            }

            string CopyUnique(string source, long length, string digest)
            {
                string name = Path.GetFileName(source);
                string stem = Path.GetFileNameWithoutExtension(source), ext = Path.GetExtension(source);
                string temp = Path.Combine(directory,Guid.NewGuid().ToString("N")+".tmp");
                bool staged = false;
                try
                {
                    for (int n=1; ;n++)
                    {
                        string path = Path.Combine(directory,n==1 ? name : stem+" ("+n+")"+ext);
                        if (Paths.Equals(path,source) || Same(path,length,digest)) return path;
                        if (File.Exists(path) || Directory.Exists(path)) continue;
                        if (!staged)
                        {
                            // Preserve the source's Windows metadata, including
                            // the download zone. Publish only a verified copy.
                            File.Copy(source,temp,false);
                            staged = true;
                            // A read-only source must not leave a read-only
                            // staging file behind if the list cannot be saved.
                            var attributes = File.GetAttributes(temp);
                            if ((attributes & FileAttributes.ReadOnly)!=0)
                                File.SetAttributes(temp,attributes & ~FileAttributes.ReadOnly);
                            using (var check = File.OpenRead(temp))
                                if (check.Length!=length || Digest(check)!=digest) throw new IOException("附件校验失败。");
                        }
                        try { File.Move(temp,path); }
                        catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { continue; }
                        staged = false;
                        created.Add(path,digest);
                        return path;
                    }
                }
                finally { if (staged) TryDelete(temp); }
            }

            internal void Commit() { created.Clear(); }
            public void Dispose()
            {
                // A failed task write must not delete a pre-existing or edited file.
                foreach (var pair in created)
                {
                    try
                    {
                        using (var stream=File.OpenRead(pair.Key))
                            if (Digest(stream)!=pair.Value) continue;
                        TryDelete(pair.Key);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
    }
}
