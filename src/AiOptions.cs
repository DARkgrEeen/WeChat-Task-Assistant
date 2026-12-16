using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WeChatTaskAssistant
{
    // Local, non-secret preferences only. No account, prompt, task or CLI
    // arguments are serialized here or added to task migration packages.
    internal sealed class AiOptions
    {
        private const string FileName = "ai-options.dat";
        private const int MaxBytes = 80 + 1 + 10 + 1 + 1;
        private static readonly Regex ModelName = new Regex(@"\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,79}\z");

        internal string Model { get; set; } = "";
        internal string Effort { get; set; } = "low";
        internal bool Polish { get; set; } = true;

        internal static bool ValidModel(string value)
        {
            return value != null && (value == "" || ModelName.IsMatch(value));
        }

        internal static bool ValidEffort(string value)
        {
            switch (value)
            {
                case "":
                case "none":
                case "minimal":
                case "low":
                case "medium":
                case "high":
                case "xhigh":
                case "max":
                case "ultra":
                case "persistent": return true;
                default: return false;
            }
        }

        internal void Validate()
        {
            if (!ValidModel(Model))
                throw new FormatException("模型名可留空，或以英文字母或数字开头，只含英文字母、数字、点、下划线和短横线，最多 80 个字符。");
            if (!ValidEffort(Effort))
                throw new FormatException("请选择有效的推理强度，或留空使用模型默认值。");
        }

        private static FileStream Acquire(string path)
        {
            // Coordinate staging-file cleanup even if two processes overlap.
            return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                                  FileShare.None, 1, FileOptions.DeleteOnClose);
        }

        internal static AiOptions Load(string folder)
        {
            try
            {
                string path = Path.Combine(folder, FileName);
                using (Acquire(path))
                {
                    File.Delete(path + ".tmp");
                    using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var reader = new BinaryReader(file))
                    {
                        long length = file.Length;
                        if (length < 3 || length > MaxBytes) throw new InvalidDataException();
                        byte[] bytes = reader.ReadBytes((int)length);
                        if (bytes.Length != length) throw new InvalidDataException();
                        // Exactly three ASCII fields. Never trim or accept extra arguments.
                        string[] fields = Encoding.ASCII.GetString(bytes).Split('\n');
                        if (fields.Length != 3 || (fields[2] != "0" && fields[2] != "1"))
                            throw new InvalidDataException();
                        var settings = new AiOptions {
                            Model = fields[0], Effort = fields[1], Polish = fields[2] == "1"
                        };
                        settings.Validate();
                        return settings;
                    }
                }
            }
            catch (FileNotFoundException) { return new AiOptions(); }
            catch (DirectoryNotFoundException) { return new AiOptions(); }
            catch (Exception)
            {
                throw new InvalidDataException("无法读取本机模型设置。请重新选择模型和推理强度。");
            }
        }

        internal void Save(string folder)
        {
            var snapshot = new AiOptions { Model = Model, Effort = Effort, Polish = Polish };
            snapshot.Validate();
            byte[] bytes = Encoding.ASCII.GetBytes(snapshot.Model + "\n" + snapshot.Effort + "\n" +
                                                   (snapshot.Polish ? "1" : "0"));
            string path = Path.Combine(folder, FileName);
            string pending = path + ".tmp";
            Directory.CreateDirectory(folder);
            using (Acquire(path))
            {
                File.Delete(pending);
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
    }
}
