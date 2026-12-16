using System;
using System.IO;
using System.Linq;
using System.Text;

namespace WeChatTaskAssistant
{
    internal static class AiOptionsTests
    {
        private static void Check(bool ok, string scenario)
        {
            if (!ok) throw new InvalidOperationException("AiOptions: " + scenario);
        }

        private static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T error)
            {
                Check(error.InnerException == null && !error.Message.Contains("private-input"),
                      "validation exposed original input");
                return;
            }
            throw new InvalidOperationException("AiOptions: expected " + typeof(T).Name);
        }

        private static void ValidateInputs()
        {
            foreach (var model in new[] { "", "A", "9", "Example-v1.test_2", new string('m', 80) })
            {
                Check(AiOptions.ValidModel(model), "valid model");
                new AiOptions { Model = model }.Validate();
            }
            foreach (var model in new[] { null, " ", "-x", "_x", ".x", "x y", " x", "x ", "x\n", "x\r\n",
                "x\t", "x\u3000", "x\0", "模型", "x/y", "x\\y", "a;foo", "a\"b", "a=b", "a&b",
                "private-input --flag", new string('x', 81) })
            {
                Check(!AiOptions.ValidModel(model), "invalid model");
                Reject<FormatException>(() => new AiOptions { Model = model }.Validate());
            }
            foreach (var effort in new[] { "", "none", "minimal", "low", "medium", "high", "xhigh",
                                           "max", "ultra", "persistent" })
            {
                Check(AiOptions.ValidEffort(effort), "supported effort");
                new AiOptions { Effort = effort }.Validate();
            }
            foreach (var effort in new[] { null, " ", "Low", "auto", "low\n", "medium ", " xhigh", "low\0",
                                           "private-input --flag" })
            {
                Check(!AiOptions.ValidEffort(effort), "invalid effort");
                Reject<FormatException>(() => new AiOptions { Effort = effort }.Validate());
            }
        }

        public static void Run()
        {
            ValidateInputs();
            string dir = Path.Combine(Path.GetTempPath(), "AiOptions-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(dir, "ai-options.dat");
            try
            {
                var defaults = AiOptions.Load(dir);
                Check(defaults.Model == "" && defaults.Effort == "low" && defaults.Polish &&
                      !Directory.Exists(dir), "missing folder defaults");
                Directory.CreateDirectory(dir);
                Check(AiOptions.Load(dir).Polish && Directory.GetFiles(dir).Length == 0, "missing file");
                var settings = new AiOptions { Model = new string('Z', 80), Effort = "persistent", Polish = false };
                settings.Save(dir);
                var saved = File.ReadAllBytes(file);
                Check(Encoding.ASCII.GetString(saved) == settings.Model + "\npersistent\n0" &&
                      Directory.GetFiles(dir).SequenceEqual(new[] { file }), "only three fields saved");
                var copy = AiOptions.Load(dir);
                Check(copy.Model == settings.Model && copy.Effort == "persistent" && !copy.Polish,
                      "maximum-length settings");
                Reject<FormatException>(() => new AiOptions { Model = "private-input\nlow" }.Save(dir));
                Reject<FormatException>(() => new AiOptions { Effort = "private-input" }.Save(dir));
                Check(saved.SequenceEqual(File.ReadAllBytes(file)), "validation before replacement");

                bool locked = false;
                using (var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    try { defaults.Save(dir); }
                    catch (IOException) { locked = true; }
                    catch (UnauthorizedAccessException) { locked = true; }
                }
                Check(locked && saved.SequenceEqual(File.ReadAllBytes(file)) && Directory.GetFiles(dir).Length == 1,
                      "failed commit preserves original and removes temporary files");
                File.WriteAllText(file + ".tmp", "unfinished");
                Check(AiOptions.Load(dir).Model == settings.Model && !File.Exists(file + ".tmp"), "stale file cleanup");
                new AiOptions { Effort = "" }.Save(dir);
                var automatic = AiOptions.Load(dir);
                Check(automatic.Model == "" && automatic.Effort == "" && automatic.Polish,
                      "explicit empty effort preserved");

                foreach (var malformed in new[] { "", "test\nlow", "test\nlow\n2", "test\nlow\n1\n",
                    "test\nlow\n1\nprivate-input", "private-input --flag\nlow\n1", "m\r\nlow\n1",
                    "m\nunknown\n1", "m\nlow\ntrue", "模型\nlow\n1", new string('m', 4096) })
                {
                    byte[] raw = Encoding.UTF8.GetBytes(malformed);
                    File.WriteAllBytes(file, raw);
                    Reject<InvalidDataException>(() => AiOptions.Load(dir));
                    Check(File.ReadAllBytes(file).SequenceEqual(raw), "bad input left untouched");
                }
                defaults.Save(dir);
                Check(AiOptions.Load(dir).Effort == "low" && Directory.GetFiles(dir).Length == 1, "reset after corruption");
            }
            finally
            {
                if (Directory.Exists(dir))
                {
                    foreach (string path in new[] { file, file + ".tmp", file + ".lock" }) File.Delete(path);
                    Directory.Delete(dir);
                }
            }
        }
    }
}
