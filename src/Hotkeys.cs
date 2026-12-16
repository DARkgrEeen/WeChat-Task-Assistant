using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WeChatTaskAssistant
{
    // Keep hotkey.txt readable and compatible with the original four presets.
    internal sealed class Hotkey
    {
        internal readonly string Label;
        internal readonly uint KeyCode, Modifiers;
        internal const string Disabled = "停用";
        internal const string Allowed = "按 F1 至 F11、F13 至 F24，或用 Alt、Ctrl+Alt、Ctrl+Shift 搭配字母或数字。按 Esc 取消录制。";

        private Hotkey(string label, uint code, uint mods)
        {
            Label = label;
            KeyCode = code;
            Modifiers = mods;
        }

        internal static string Prefix(uint mods)
        {
            return ((mods & 2) != 0 ? "Ctrl+" : "") + ((mods & 1) != 0 ? "Alt+" : "") +
                   ((mods & 4) != 0 ? "Shift+" : "");
        }

        internal static Hotkey FromKey(uint code, uint mods)
        {
            if ((mods & ~7u) != 0) return null;
            string key;
            if (code >= 0x70 && code <= 0x87)
            {
                // F12 belongs to the debugger. Don't replace system/window controls.
                if (code == 0x7b || (code == 0x73 && (mods & 3) != 0) ||
                    (code == 0x79 && mods == 4)) return null;
                key = "F" + (code - 0x6f).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                if ((mods & 1) == 0 && mods != 6) return null;
                if ((code >= 'A' && code <= 'Z') || (code >= '0' && code <= '9'))
                    key = ((char)code).ToString();
                else if(code==0x20 && (mods&2)!=0) key="Space";
                else if (code >= 0x60 && code <= 0x69)
                    key = "Num" + (code - 0x60).ToString(CultureInfo.InvariantCulture);
                else return null;
            }
            return new Hotkey(Prefix(mods) + key, code, mods);
        }

        internal static Hotkey Parse(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 100) return null;
            if (value.Trim() == Disabled) return new Hotkey(Disabled, 0, 0);
            var parts = value.ToUpperInvariant().Split('+');
            uint mods = 0;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                var m = parts[i].Trim();
                uint bit = m == "CTRL" ? 2u : m == "ALT" ? 1u : m == "SHIFT" ? 4u : 0u;
                if (bit == 0 || (mods & bit) != 0) return null;
                mods |= bit;
            }
            string key = parts[parts.Length - 1].Trim();
            if(key=="SPACE")return FromKey(0x20,mods);
            if (key.Length == 1 && ((key[0] >= 'A' && key[0] <= 'Z') || (key[0] >= '0' && key[0] <= '9')))
                return FromKey(key[0], mods);
            if (key.Length == 4 && key.StartsWith("NUM", StringComparison.Ordinal) && key[3] >= '0' && key[3] <= '9')
                return FromKey((uint)(0x60 + key[3] - '0'), mods);
            uint n;
            if (key.Length >= 2 && key.Length <= 3 && key[0] == 'F' && key[1] != '0' &&
                uint.TryParse(key.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out n) && n <= 24)
                return FromKey(0x6f + n, mods);
            return null;
        }
    }

    internal sealed class HotkeyRegistration : IDisposable
    {
        readonly Func<int, uint, uint, bool> register;
        readonly Action<int> release;
        readonly Action<string> save;
        internal int Id { get; private set; }
        internal string Current { get; private set; } = Hotkey.Disabled;

        internal HotkeyRegistration(Func<int, uint, uint, bool> register, Action<int> release, Action<string> save)
        {
            this.register = register;
            this.release = release;
            this.save = save;
        }

        internal bool Apply(string value, bool persist, out string error)
        {
            error = "";
            var next = Hotkey.Parse(value);
            if (next == null) { error = Hotkey.Allowed; return false; }
            // Hold the previous registration until BOTH the new key and its
            // setting have been secured. The IDs must differ even for custom→custom.
            bool change = next.Label != Current;
            int newId = next.KeyCode == 0 ? 0 : Id == 0x520 ? 0x521 : 0x520;
            if (change && newId != 0 && !register(newId, next.Modifiers | 0x4000u, next.KeyCode))
            {
                error = next.Label + " 已被占用或由系统保留。原设置未变，请换一个组合。";
                return false;
            }
            try { if (persist) save(next.Label); }
            catch (Exception)
            {
                if (change && newId != 0) release(newId);
                error = "无法保存快捷键，原设置未变。请检查任务目录的写入权限。";
                return false;
            }
            if (change)
            {
                if (Id != 0) release(Id);
                Id = newId;
                Current = next.Label;
            }
            return true;
        }

        public void Dispose()
        {
            if (Id != 0) release(Id);
            Id = 0;
            Current = Hotkey.Disabled;
        }
    }

    internal partial class Board
    {
        void SaveShortcut(string name)
        {
            Directory.CreateDirectory(store.Folder);
            string temp = HotkeyFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, name);
                if (File.Exists(HotkeyFile)) File.Replace(temp, HotkeyFile, null);
                else File.Move(temp, HotkeyFile);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        bool StartShortcut()
        {
            registered = new HotkeyRegistration(
                (id, modifiers, key) => RegisterHotKey(hwnd, id, modifiers, key),
                id => UnregisterHotKey(hwnd, id), SaveShortcut);
            string name = labels[0];
            try
            {
                if (File.Exists(HotkeyFile))
                    name = Hotkey.Parse(File.ReadAllText(HotkeyFile))?.Label ?? labels[0];
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (ApplyShortcut(name, false, out _)) return true;
            foreach (int i in new[] { 2, 1, 3, 0 })
                if (labels[i] != name && ApplyShortcut(labels[i], false, out _)) break;
            return false;
        }

        bool ApplyShortcut(string value, bool persist, out string error)
        {
            if (!registered.Apply(value, persist, out error)) return false;
            shortcut = Array.IndexOf(labels, registered.Current, 0, Off + 1);
            if (shortcut < 0)
            {
                shortcut = Off + 1;
                labels[shortcut] = registered.Current;
            }
            return true;
        }

        // Only this focused WPF button receives keystrokes. The existing global
        // shortcut stays registered and WM_HOTKEY can feed it into this editor.
        Func<bool> ShortcutEditor(Dialog dialog, Panel panel)
        {
            string pending = labels[shortcut];
            var title = Add(panel, new DockPanel());
            var shown = Docked(title, Txt(pending, 15, Accent, true), Dock.Right);
            title.Children.Add(Txt("全局提取快捷键", 15, Ink, true));
            var buttons = Add(panel, new WrapPanel(), 3);
            var record = Add(buttons, Btn("录制新快捷键", null), 6, 6);
            record.Padding = new Thickness(10, 5, 10, 5);
            record.FontSize = 12;
            InputMethod.SetIsInputMethodEnabled(record, false);
            string normal = shortcut == Off ? "当前已停用快捷键。录制新组合或恢复 F8，保存后即可启用。" :
                "让微信聊天窗口完整可见，再按快捷键提取。全局快捷键会占用其他程序中的同一组合。";
            var hint = Add(panel, Txt(normal, 13, Muted), 7);
            hint.LineHeight = 20;
            bool recording = false;
            dialog.Win.PreviewKeyDown+=(s,e)=>{
                if(recording && e.Key==Key.Escape){e.Handled=true;Finish(pending);}
            };
            void Note(string text, string color)
            {
                hint.Text = text;
                hint.Foreground = Color(color);
            }
            void Finish(string value)
            {
                recordExisting = null;
                recording = false;
                pending = shown.Text = value;
                record.Content = "录制新快捷键";
                Note(value == labels[shortcut] ? normal : "点击“保存设置”后生效，取消将保留原设置。", Muted);
            }
            Choice(buttons, "恢复默认 F8", () => Finish(labels[0]));
            Choice(buttons, "停用", () => Finish(labels[Off]));
            record.Click += (s,e) =>
            {
                if (recording) { Finish(pending); return; }
                record.Focus();
                recording = true;
                record.Content = "取消录制";
                shown.Text = "请按键…";
                Note(Hotkey.Allowed, Accent);
                recordExisting = () => {
                    if (dialog.Win.IsActive && record.IsKeyboardFocused) Finish(labels[shortcut]);
                };
            };
            record.PreviewKeyDown += (s,e) =>
            {
                if (!recording) return;
                Key key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Tab) { Finish(pending); return; }
                e.Handled = true;
                if (e.IsRepeat) return;
                uint mods = (uint)Keyboard.Modifiers;
                if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt ||
                    key == Key.RightAlt || key == Key.LeftShift || key == Key.RightShift)
                {
                    shown.Text = Hotkey.Prefix(mods) + "…";
                    return;
                }
                var selected = Hotkey.FromKey((uint)KeyInterop.VirtualKeyFromKey(key), mods);
                if (selected != null) Finish(selected.Label);
                else { shown.Text = "请重新按键"; Note("不支持此组合。" + Hotkey.Allowed, Red); }
            };
            record.PreviewKeyUp += (s,e) => {
                if (recording) shown.Text = Keyboard.Modifiers == ModifierKeys.None ? "请按键…" :
                    Hotkey.Prefix((uint)Keyboard.Modifiers) + "…";
            };
            record.LostKeyboardFocus += (s,e) => { if (recording) Finish(pending); };
            dialog.Win.Deactivated += (s,e) => { if (recording) Finish(pending); };
            dialog.Win.Closed += (s,e) => { recordExisting = null; };
            return () => {
                if (ApplyShortcut(pending, true, out var reason)) return true;
                Note(reason, Red);
                hint.BringIntoView();
                return false;
            };
        }
    }
}
