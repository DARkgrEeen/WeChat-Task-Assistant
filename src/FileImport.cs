using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        bool CanImport => entered && !choosing && !busy && !exiting && dialogs == 0;

        void WireFiles()
        {
            Get<Button>("ImportFile").Click += (s,e) => ImportFile(null);
            Body.AllowDrop = true;
            Body.PreviewDragOver += (s,e) => {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                e.Effects = CanImport ? (e.AllowedEffects & DragDropEffects.Copy) : DragDropEffects.None;
                e.Handled = true;
            };
            Body.PreviewDrop += (s,e) => {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                e.Handled = true;
                e.Effects = CanImport ? (e.AllowedEffects & DragDropEffects.Copy) : DragDropEffects.None;
                if (e.Effects == DragDropEffects.None) return;
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                // End the shell drag before opening a modal window.
                Home.Dispatcher.BeginInvoke(new Action(() => {
                    if (!CanImport) return;
                    if (paths == null || paths.Length != 1) Say("请每次拖入一个文件。","从文件提取");
                    else ImportFile(paths[0]);
                }));
            };
        }

        async void ImportFile(string path)
        {
            if (!CanImport) return;
            busy = true;
            var button = Get<Button>("ImportFile");
            button.IsEnabled = false;
            try
            {
                if (path == null)
                {
                    var picker = new OpenFileDialog {
                        Title = "选择一个文件，在本机预览文字", Filter = DocumentFiles.Filter,
                        CheckFileExists = true, Multiselect = false, RestoreDirectory = true,
                        AddExtension = false, DereferenceLinks = false
                    };
                    dialogs++;
                    try { if (picker.ShowDialog(Home) != true) return; }
                    finally { dialogs--; }
                    path = picker.FileName;
                }
                if (exiting) return;
                string warning = null;
                string text = await ReadFileAsync(path, message => warning = message);
                if (text == null || exiting) return;

                List<ChatLine> chosen = null, ignored = null;
                bool send = false;
                var preview = FilePreview(Path.GetFileName(path), text, warning, useCodex,
                    (selection, online) => { chosen = selection; send = online; });
                Show(preview);
                if (chosen == null || exiting) return;
                var at = DateTime.Now;
                var tasks = send && useCodex
                    ? await AnalyzeAsync(chosen, at, lines => ignored = lines, document:true)
                    : await Task.Run(() => DocumentTasks.Extract(chosen, at));
                if (tasks == null || exiting) return;
                if (tasks.Count == 0)
                {
                    Say("在这段文字里没有找到明确的待办或跟进事项。请检查预览中的动作、负责人和表头。","未从文件中提取到任务");
                    return;
                }
                // A document may cover many projects. Never save it through quick collection.
                Show(ReviewWindow(tasks, false, ignored, document:true), true);
            }
            catch (OperationCanceledException) { }
            catch (InvalidOperationException ex) { if (!exiting) Say(ex.Message, "这次未能从文件提取"); }
            catch (Exception) {
                if (!exiting) Say("请确认文件已下载到本机、可以正常打开且没有被其他应用独占，再试一次。","这次未能从文件提取");
            }
            finally
            {
                busy = false;
                button.IsEnabled = true;
                if (!exiting) { tray.Text = "微信任务助手 · 工作清单"; RefreshMode(); }
            }
        }

        async Task<string> ReadFileAsync(string path, Action<string> warning)
        {
            var u = Make("读取文件", "在本机处理，取消后不会添加任务。", 430);
            var label = Add(u.Content, Txt("正在读取…", 13, Accent));
            Add(u.Content, new ProgressBar { Height = 4, IsIndeterminate = true }, 12);
            u.Action("取消", () => u.Win.Close());
            var progress = new Progress<string>(message => label.Text = message);
            using (var request = new CancellationTokenSource())
            {
                var load = Task.Run(() => DocumentFiles.ReadAsync(path, request.Token, progress, warning));
                bool finished = false;
                u.Win.Closed += (s,e) => { if (!finished) request.Cancel(); };
                var dispatcher = u.Win.Dispatcher;
                load.ConfigureAwait(false).GetAwaiter().OnCompleted(() => dispatcher.BeginInvoke(new Action(() => {
                    if (!u.Win.IsVisible) return;
                    finished = true;
                    u.Win.Close();
                })));
                Show(u);
                try { var result = await load; return finished ? result : null; }
                catch (Exception) when (!finished) { return null; }
            }
        }

        Dialog FilePreview(string name, string text, string warning, bool codex,
            Action<List<ChatLine>,bool> proceed)
        {
            var u = Make("从文件提取任务", codex
                ? "可直接修改文字或划选一段。确认后，Codex 只会收到指定范围的文字、其中的称呼与方向和本机时间。文件、文件名和路径留在本机。"
                : "在本机提取，不调用 Codex。可直接修改文字或划选一段，提取后再核对任务。", 680, 715);
            u.Win.SizeToContent = SizeToContent.Manual;
            u.Win.Height = Math.Min(u.Win.MaxHeight, codex ? 615 : 570);
            var bar = Add(u.Content, new DockPanel());
            var size = Docked(bar, Txt("", 13, Accent, true), Dock.Right);
            size.Margin = new Thickness(10,0,0,0);
            var title = Txt(name, 14, Ink, true);
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            bar.Children.Add(title);
            if (!string.IsNullOrWhiteSpace(warning)) Add(u.Content, Txt(warning, 13, Red), 8);
            var editor = Add(u.Content, new TextBox {
                Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
                IsInactiveSelectionHighlightEnabled = true, Height = 295,
                UndoLimit = 20, MaxLength = 400000, FontSize = 14
            }, 10);
            TextBlock.SetLineHeight(editor, 23);
            if (codex) Add(u.Content, Txt((aiSettingsDamaged ? "设置异常，本次使用默认值。" : "") + AiLabel(ai), 12, Accent), 10);
            Add(u.Content, Txt("有选区时只提取选中内容，否则提取全文。每次最多 24,000 字、160 段。", 13, Muted), 8);
            var error = Add(u.Content, Txt("", 13, Red), 5);
            // Keep the selection scope and any validation error visible on short displays.
            if (u.Content.Parent is ScrollViewer viewport)
                viewport.SizeChanged += (s,e) => {
                    double other = u.Content.ActualHeight - editor.ActualHeight;
                    editor.Height = Math.Max(115, Math.Floor(e.NewSize.Height - other) - 2);
                };
            void Submit(bool send)
            {
                try
                {
                    string chosen = editor.SelectionLength > 0 ? editor.SelectedText : editor.Text;
                    var lines = DocumentTasks.Lines(chosen);
                    proceed(lines, send);
                    u.Win.Close();
                }
                catch (InvalidOperationException ex) { error.Text = ex.Message; }
            }
            var main = u.Action("", () => Submit(codex), true);
            u.Action("取消", () => u.Win.Close());
            if (codex) u.Action("仅本次用本地模式", () => Submit(false), false, true);
            void Update()
            {
                bool part = editor.SelectionLength > 0;
                int count = part ? editor.SelectionLength : editor.Text.Length;
                size.Text = (part ? "选中 " : "全文 ") + count.ToString("N0") + " 字";
                string scope = part ? "选区" : "全文";
                main.Content = codex ? "发送" + scope + "给 Codex" : "本地提取" + scope;
                error.Text = count > 24000 ? "请划选较短的一段，分批提取。" : "";
            }
            editor.SelectionChanged += (s,e) => Update();
            editor.TextChanged += (s,e) => Update();
            Update();
            return u;
        }
    }
}
