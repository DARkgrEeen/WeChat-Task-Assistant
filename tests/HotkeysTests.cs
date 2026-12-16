using System;
using System.Collections.Generic;
using System.IO;

namespace WeChatTaskAssistant
{
    public static class HotkeysTests
    {
        private static void Check(bool condition, string label)
        {
            if (!condition) throw new Exception("快捷键测试未通过，" + label);
        }

        public static void Run()
        {
            foreach (string name in new[] { "F8", "F9", "Ctrl+Alt+T", "Ctrl+Alt+Q", "停用",
                "Ctrl+Shift+J", "Ctrl+Alt+9", "Shift+F2", "Ctrl+Alt+Shift+Num9", "F24","Alt+R","Ctrl+Shift+Space" })
                Check(Hotkey.Parse(name)?.Label == name, "快捷键格式 " + name);
            Check(Hotkey.Parse("  shift + ctrl + g ")?.Label == "Ctrl+Shift+G", "修饰键顺序");
            Check(Hotkey.FromKey(0x77, 0)?.Label == "F8", "F8 虚拟键码");
            Check(Hotkey.FromKey(0x54, 3)?.Label == "Ctrl+Alt+T", "字母虚拟键码");
            Check(Hotkey.FromKey(0x41, 8) == null, "Win 组合键");
            for (uint mods = 0; mods < 16; ++mods)
                for (uint key = 0; key < 256; ++key)
                {
                    var input = Hotkey.FromKey(key, mods);
                    if (input == null) continue;
                    var stored = Hotkey.Parse(input.Label);
                    Check(stored?.KeyCode == key && stored.Modifiers == mods, "重新加载 " + input.Label);
                }
            foreach (string name in new[] { null, "", "Y", "3", "Ctrl+C", "Alt+F4", "Ctrl+F4",
                "F12", "Shift+F10", "Ctrl+Alt+Delete", "Ctrl+Shift+Esc", "Win+D", "Ctrl+Ctrl+Alt+T",
                "Alt+Tab", "F25", "Ctrl++G", "Ctrl+Alt+", "Ctrl+Alt+f00", "Ctrl+Alt+中", "Ctrl+Alt+Num" })
                Check(Hotkey.Parse(name) == null, "拒绝无效或保留组合 " + name);

            // Use a fake registry so testing cannot change desktop keyboard behavior or user settings.
            var active = new Dictionary<int,uint>();
            string saved = null;
            bool writeFails = false;
            var registration = new HotkeyRegistration((id, mods, key) =>
            {
                Check((mods & 0x4000u) != 0, "禁止按住重复触发");
                if (key == 0x78) return false;
                active.Add(id, key);
                return true;
            }, id => Check(active.Remove(id), "按注册编号释放"), name => {
                if (writeFails) throw new IOException();
                saved = name;
            });
            Check(registration.Apply("F8", false, out _) && saved == null, "启动时保留配置");
            int previous = registration.Id;
            Check(!registration.Apply("F9", true, out var conflict) && conflict.Contains("占用")
                && registration.Current == "F8" && saved == null && active.Count == 1 && active[previous] == 0x77,
                "冲突保留旧键");
            Check(registration.Apply("Ctrl+Shift+J", true, out _) && saved == "Ctrl+Shift+J"
                && !active.ContainsKey(previous) && active.Count == 1, "应用并持久化");
            previous = registration.Id;
            Check(registration.Apply("Ctrl+Shift+J", true, out _) && registration.Id == previous, "相同键不重复注册");
            writeFails = true;
            Check(!registration.Apply("Ctrl+Alt+K", true, out _) && registration.Id == previous &&
                active.Count == 1 && active[previous] == 0x4a && saved == "Ctrl+Shift+J", "写入失败回滚");
            Check(!registration.Apply("停用", true, out _) && active.Count == 1, "停用失败回滚");
            writeFails = false;
            Check(registration.Apply("Ctrl+Alt+K", true, out _) && registration.Id != previous && active.Count == 1,
                "同为自定义快捷键时也替换");
            Check(registration.Apply("停用", true, out _) && saved == "停用" && active.Count == 0 &&
                registration.Id == 0, "停用并释放");
            Check(registration.Apply("F8", true, out _) && saved == "F8" && active.Count == 1, "恢复默认");
            registration.Dispose();
            registration.Dispose();
            Check(active.Count == 0 && registration.Id == 0, "退出释放");
        }
    }
}
