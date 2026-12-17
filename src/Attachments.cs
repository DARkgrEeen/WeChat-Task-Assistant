using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        // Keep the editor's draft separate from live tasks and review candidates.
        List<string> AttachmentField(Dialog editor, TextBox title, List<string> original)
        {
            var files = original?.ToList() ?? new List<string>();
            var button = editor.Action("", null, false, true);
            button.Click += (s,e) => {
                Show(AttachmentDialog(title.Text, files, updated => {
                    files.Clear();
                    files.AddRange(updated);
                    return true;
                }, true));
                RefreshLabel();
            };
            button.Foreground = Color(Accent);
            void RefreshLabel()
            {
                button.Content = files.Count == 0 ? "添加附件" : "附件  " + files.Count;
                button.ToolTip = files.Count == 0 ? "添加本机文件，或引用其他任务的附件" :
                    string.Join(Environment.NewLine, files.Select(Path.GetFileName));
            }
            RefreshLabel();
            return files;
        }

        void ManageAttachments(Entry entry)
        {
            Show(AttachmentDialog(entry.Title, entry.Attachments, updated => {
                var copy = entry.Copy();
                if (copy.Attachments.SequenceEqual(updated)) return true;
                copy.Attachments = updated;
                return Put(copy);
            }));
        }

        Dialog AttachmentDialog(string title, List<string> paths, Func<List<string>,bool> apply, bool draft = false)
        {
            var files = paths?.ToList() ?? new List<string>();
            var u = Make("任务附件", "保存时复制新文件，内容相同可共用。移除附件会保留文件。", 540, 590);
            var header = Add(u.Content, new DockPanel());
            var count = Docked(header, Txt("", 13, Muted), Dock.Right);
            count.Margin = new Thickness(10,0,0,0);
            var task = Txt(string.IsNullOrWhiteSpace(title) ? "未命名任务" : title, 15, Ink, true);
            task.TextWrapping = TextWrapping.NoWrap;
            task.TextTrimming = TextTrimming.CharacterEllipsis;
            header.Children.Add(task);
            var rows = Add(u.Content, new StackPanel());
            u.Action(draft ? "确定" : "保存", () => {
                if (apply(files.ToList())) u.Win.Close();
            }, true).IsDefault = true;
            u.Action("取消", () => u.Win.Close());
            var add = u.Action("添加文件", null, false, true);
            var reuse = u.Action("引用已有", null, false, true);
            add.Click += (s,e) => {
                PickAttachments(u.Win, files);
                Draw();
            };
            add.Foreground = Color(Accent);
            reuse.Click += (s,e) => {
                Show(ReuseAttachmentDialog(files));
                Draw();
            };
            reuse.Foreground = Color(Accent);
            add.Padding = reuse.Padding = new Thickness(9,9,9,9);
            void Draw()
            {
                count.Text = files.Count + " / " + TaskAttachments.Limit;
                add.IsEnabled = reuse.IsEnabled = files.Count < TaskAttachments.Limit;
                rows.Children.Clear();
                if (files.Count == 0) Add(rows, Txt("可从电脑添加文件，或点「引用已有」选择其他任务的附件。", 13, Muted), 14);
                foreach (var path in files)
                {
                    var row = Add(Box(rows), new DockPanel());
                    var remove = Docked(row, Btn("移除", () => { files.Remove(path); Draw(); }, "Plain"), Dock.Right);
                    remove.Foreground = Color(Red);
                    var locate = Docked(row, Btn("定位", () => LocateAttachment(path)), Dock.Right);
                    locate.Foreground = Color(Accent);
                    locate.ToolTip = "在文件资源管理器中选中此文件";
                    remove.Padding = locate.Padding = new Thickness(10,5,10,5);
                    remove.VerticalAlignment = locate.VerticalAlignment = VerticalAlignment.Center;
                    row.Children.Add(AttachmentDetail(path));
                }
            }
            Draw();
            return u;
        }

        static StackPanel AttachmentDetail(string path)
        {
            var detail = new StackPanel { ToolTip = path, Margin = new Thickness(0,0,8,0) };
            var name = Path.GetFileName(path);
            var file = Add(detail, Txt(name, 14, Ink, true));
            var folder = Add(detail, Txt(path.Substring(0, path.Length-name.Length), 12, Muted), 4);
            file.TextWrapping = folder.TextWrapping = TextWrapping.NoWrap;
            file.TextTrimming = folder.TextTrimming = TextTrimming.CharacterEllipsis;
            return detail;
        }

        // Build the picker only from saved references, including archived tasks.
        // Neither opening nor filtering the list touches the files on disk.
        Dialog ReuseAttachmentDialog(List<string> files)
        {
            var available = items.SelectMany(e => e.Attachments)
                .GroupBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Where(g => !files.Contains(g.Key, StringComparer.OrdinalIgnoreCase))
                .Select(g => new { Path = g.Key, Count = g.Count() })
                .OrderByDescending(f => f.Count)
                .ThenBy(f => Path.GetFileName(f.Path), StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            var u = Make("引用已有附件", "可从其他任务中多选文件，已归档任务的附件也能引用。", 540, 620);
            var search = Input(u.Content, "搜索文件名或文件夹", "", 200);
            var rows = Add(u.Content, new StackPanel());
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int remaining = TaskAttachments.Limit - files.Count;
            var confirm = u.Action("引用所选", () => {
                files.AddRange(available.Where(f => selected.Contains(f.Path)).Select(f => f.Path));
                u.Win.Close();
            }, true);
            confirm.IsDefault = true;
            u.Action("取消", () => u.Win.Close());
            var status = Docked(u.Actions, Txt("", 13, Muted), Dock.Left);
            var visible = new List<CheckBox>();
            void UpdateSelection()
            {
                confirm.IsEnabled = selected.Count > 0 && selected.Count <= remaining;
                status.Text = "已选 " + selected.Count + " / " + remaining;
                foreach (var box in visible) box.IsEnabled = box.IsChecked == true || selected.Count < remaining;
            }
            void FilterFiles()
            {
                rows.Children.Clear();
                visible.Clear();
                var query = search.Text.Trim();
                var matches = available.Where(f => f.Path.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
                if (matches.Count == 0)
                    Add(rows, Txt(available.Count == 0 ? "暂无可引用的附件，可返回选择「添加文件」。" : "没有匹配的附件。", 13, Muted), 14);
                void Append()
                {
                    foreach (var match in matches.Skip(visible.Count).Take(50))
                    {
                        var row = new DockPanel { Margin = new Thickness(8,0,0,0) };
                        Docked(row, Txt(match.Count + " 项任务引用", 12, Muted), Dock.Right);
                        row.Children.Add(AttachmentDetail(match.Path));
                        var pick = Add(Box(rows), new CheckBox {
                            Content = row, IsChecked = selected.Contains(match.Path), Tag = match.Path,
                            HorizontalContentAlignment = HorizontalAlignment.Stretch,
                            VerticalContentAlignment = VerticalAlignment.Center
                        });
                        visible.Add(pick);
                        pick.Checked += (s,e) => { selected.Add(match.Path); UpdateSelection(); };
                        pick.Unchecked += (s,e) => { selected.Remove(match.Path); UpdateSelection(); };
                    }
                    UpdateSelection();
                    if (visible.Count < matches.Count)
                    {
                        var more = Add(rows, Btn("加载更多附件", null, "Plain"), 6);
                        more.Click += (s,e) => { rows.Children.Remove(more); Append(); };
                    }
                }
                Append();
            }
            search.TextChanged += (s,e) => FilterFiles();
            FilterFiles();
            u.Win.ContentRendered += (s,e) => search.Focus();
            return u;
        }

        // Only probe a path when the user selects or locates the file.
        static bool AvailableAttachment(string path)
        {
            return TaskAttachments.IsLocalPath(path) && new DriveInfo(path).DriveType != DriveType.Network && File.Exists(path);
        }

        void PickAttachments(Window owner, List<string> files)
        {
            var picker = new OpenFileDialog {
                Title = "添加附件（可多选，保存任务时复制到附件文件夹）", Filter = "所有文件|*.*",
                CheckFileExists = true, Multiselect = true, RestoreDirectory = true,
                AddExtension = false, DereferenceLinks = false
            };
            try
            {
                if (picker.ShowDialog(owner) != true) return;
                var incoming = picker.FileNames.Except(files, StringComparer.OrdinalIgnoreCase).ToList();
                if (incoming.Count == 0) Say("所选文件已经在附件列表中。");
                else if (files.Count + incoming.Count > TaskAttachments.Limit)
                    Say("每项任务最多关联 " + TaskAttachments.Limit + " 个文件。本次未添加，请减少选择。");
                else if (!incoming.All(AvailableAttachment)) Say("本次未添加。请选择可访问的本机文件。");
                else files.AddRange(incoming);
            }
            catch (Exception) { Say("无法选择附件，请检查文件路径和访问权限。"); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SHParseDisplayName(string path, IntPtr context, out IntPtr item, uint flags, out uint attributes);
        [DllImport("shell32.dll", ExactSpelling = true)]
        static extern int SHOpenFolderAndSelectItems(IntPtr item, uint count, IntPtr children, uint flags);

        void LocateAttachment(string path)
        {
            IntPtr item = IntPtr.Zero;
            try
            {
                if (!AvailableAttachment(path)) {
                    Say("无法访问附件。若文件已移动或改名，请移除旧链接并重新添加。", "未找到附件");
                    return;
                }
                // Select the file via its shell item ID. Never launch its handler
                // or interpret the stored path as a command line.
                Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out item, 0, out _));
                Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0));
            }
            catch (Exception) { Say("无法在文件资源管理器中定位附件，请检查路径和访问权限。"); }
            finally { if (item != IntPtr.Zero) Marshal.FreeCoTaskMem(item); }
        }
    }
}
