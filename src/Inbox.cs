using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Forms = System.Windows.Forms;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        const int BatchSize = 20;
        bool quickMode, inboxNotice;
        string ModeFile { get { return Path.Combine(store.Folder, "quick-mode"); } }

        // Each commit replaces entries using copy-on-write. Keep the previous
        // list only in this process, with no on-disk undo journal.
        readonly List<List<Entry>> undo = new List<List<Entry>>();
        readonly Stack<List<Entry>> redo = new Stack<List<Entry>>();
        void Remember(List<Entry> previous)
        {
            redo.Clear();
            undo.Add(previous);
            if (undo.Count > 20) undo.RemoveAt(0);
        }
        void Restore(bool forward)
        {
            if (dialogs != 0 || busy || (forward ? redo.Count == 0 : undo.Count == 0)) return;
            var target = forward ? redo.Peek() : undo[undo.Count - 1];
            try { store.Save(target); }
            catch (Exception ex) { Say(ex.Message, "未能恢复改动"); return; }
            if (forward) { redo.Pop(); undo.Add(items); }
            else { undo.RemoveAt(undo.Count - 1); redo.Push(items); }
            items = target;
            organizing = false;
            selected.Clear();
            Refresh();
        }

        void WireInbox()
        {
            var toggle = Get<CheckBox>("Quick");
            toggle.IsChecked = quickMode = File.Exists(ModeFile);
            toggle.Click += (s,e) => {
                bool desired = toggle.IsChecked == true;
                try {
                    if (desired) {
                        Directory.CreateDirectory(store.Folder);
                        using (File.Create(ModeFile)) { }
                    } else File.Delete(ModeFile);
                    quickMode = desired;
                    Refresh();
                } catch (Exception ex) {
                    toggle.IsChecked = quickMode;
                    Say("收集模式没有改变。\n" + ex.Message, "无法保存偏好");
                }
            };
            Get<Button>("Undo").Click += (s,e) => Restore(false);
            Get<Button>("Redo").Click += (s,e) => Restore(true);
            Get<Button>("Batch").Click += (s,e) => ReviewDrafts(Filtered().Take(BatchSize));
            Home.PreviewKeyDown += (s,e) => {
                if (choosing || Keyboard.Modifiers != ModifierKeys.Control) return;
                if (e.Key == Key.F) {
                    var box = Get<TextBox>("Query");
                    box.Focus(); box.SelectAll(); e.Handled = true; return;
                }
                if (Keyboard.FocusedElement is TextBox || (e.Key!=Key.Z && e.Key!=Key.Y)) return;
                e.Handled = true;
                Restore(e.Key == Key.Y);
            };
        }

        static string ChangeLabel(string kind)
        {
            switch (kind) {
                case "complete":return "可能已完成";
                case "cancel":return "可能已取消";
                case "reschedule":return "可能已改期";
                case "check":return "变更待核对";
                default:return "";
            }
        }
        // Resolve relative dates and context exactly once, within one capture.
        // Never retain the OCR source, hints, or a screenshot in the inbox.
        static List<Entry> CollectDrafts(List<Candidate> found, List<Entry> stored, DateTime at)
        {
            Matching.Annotate(found,stored);
            var pending = stored.Where(x=>x.Inbox).ToList();
            var added = new List<Entry>();
            foreach (var c in found) {
                string change = !string.IsNullOrEmpty(c.Change) ? c.Change : c.Update ? "check" : "";
                if (stored.Any(e=>Matching.Exact(e,c))) continue;
                if (pending.Any(e=>e.Title==c.Title && e.Kind==c.Kind && (e.Person??"")== (c.Person??"") &&
                    e.Due==c.Due && (e.Project??"")== (c.Project??"") && (e.InboxChange??"")==change)) continue;
                var draft = new Entry { Inbox=true, InboxChange=change, Created=at, Title=c.Title,
                    Person=c.Person, Project=c.Project, Kind=c.Kind, Due=c.Due };
                added.Add(draft);
                pending.Add(draft);
            }
            return added;
        }
        void Queue(List<Candidate> found, DateTime at)
        {
            var added = CollectDrafts(found,items,at);
            if (added.Count>0 && !Save(items.Concat(added).ToList())) return;
            if (tray == null) return;
            inboxNotice = true;
            var count = items.Count(x=>x.Inbox);
            string msg = added.Count>0 ? "新收集 "+added.Count+" 项，收集箱共 "+count+" 项。核对后才会提醒。" :
                "已跳过重复项，清单保持不变。";
            tray.ShowBalloonTip(2200,"微信任务助手 · 快速收集",msg,Forms.ToolTipIcon.Info);
        }
        static Candidate FromInbox(Entry draft)
        {
            var c = Workflow.AsCandidate(draft);
            c.DraftId = draft.Id;
            c.Change = draft.InboxChange ?? "";
            c.Update = c.Change != "";
            c.Hint = "收集于 " + draft.Created.ToString("M月d日 HH:mm") +
                (c.Update ? "  ·  "+ChangeLabel(c.Change) : "");
            return c;
        }
        void ReviewDrafts(IEnumerable<Entry> entries)
        {
            var found = entries.Where(x=>x.Inbox).Select(FromInbox).ToList();
            if (found.Count>0) Review(found,false);
        }
        FrameworkElement InboxRow(Entry x)
        {
            var row = new DockPanel { Margin=new Thickness(0,8,0,8) };
            var discard = Btn("移除",()=>Save(items.Where(i=>i.Id!=x.Id).ToList()),"Plain");
            discard.ToolTip = "从收集箱移除，可撤销";
            discard.VerticalAlignment = VerticalAlignment.Center;
            Docked(row,discard,Dock.Right);
            Action review = ()=>ReviewDrafts(new[]{x});
            var check = Docked(row,Btn("核对",review),Dock.Right);
            check.Padding=new Thickness(12,6,12,6);
            check.VerticalAlignment=VerticalAlignment.Center;
            var body = new StackPanel();
            Add(body,Txt(x.Title,15,Ink,true));
            var hint = string.Join("   ·   ",new[]{x.Created.ToString("M/d HH:mm"),ChangeLabel(x.InboxChange),Meta(x)}
                .Where(t=>t.Length>0));
            Add(body,Txt(hint,12,Muted),5);
            var open = Btn("",review,"Plain");
            open.Content=body; open.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            open.Padding=new Thickness(6,5,10,5);
            row.Children.Add(open);
            return new Border{BorderThickness=new Thickness(0,0,0,1),BorderBrush=Color(Line),Child=row};
        }
    }
}
