using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        // Keep the normal, synchronous save contract used by the editor and
        // review dialogs, but do file IO off the UI thread while they wait.
        List<Entry> SaveNewAttachments(List<Entry> proposed)
        {
            var previous=items;
            var u=Make("正在保存附件","正在核对文件内容，重复的附件会共用同一份副本。",435);
            Add(u.Content,new ProgressBar{IsIndeterminate=true,Height=5},4);
            bool running=true;
            Exception failure=null;
            List<Entry> saved=null;
            u.Win.Closing+=(s,e)=>{if(running)e.Cancel=true;};
            u.Win.ContentRendered+=async (s,e)=>{
                try{saved=await Task.Run(()=>attachments.Save(previous,proposed));}
                catch(Exception ex){failure=ex;}
                finally{running=false;u.Win.Close();}
            };
            Show(u);
            if(failure!=null)throw failure;
            return saved;
        }

        async Task ChangeAttachmentDirectory(string directory,bool migrate)
        {
            var before=items;
            var updated=await Task.Run(()=>attachments.ChangeDirectory(before,directory,migrate));
            if(ReferenceEquals(before,updated))return;
            items=updated;
            // Undoing a title edit after relocation should not resurrect
            // links to a folder which the user has since retired.
            foreach(var snapshot in undo.Concat(redo)){
                var relinked=AttachmentLibrary.Rewrite(snapshot,path=>
                    attachments.Relocated.TryGetValue(path,out var next)?next:path);
                if(ReferenceEquals(snapshot,relinked))continue;
                snapshot.Clear();
                snapshot.AddRange(relinked);
            }
            Refresh();
        }

        void AddAttachmentSettings(Panel parent)
        {
            var row=Add(parent,new DockPanel(),10);
            var path=Txt("",13,Muted);
            path.TextWrapping=TextWrapping.NoWrap;
            path.TextTrimming=TextTrimming.CharacterEllipsis;
            void Update()
            {
                path.Text=AttachmentDirectory??"无法读取目录设置，请重新选择";
                path.ToolTip=path.Text;
                path.Foreground=Color(AttachmentDirectory==null?Red:Muted);
            }
            var open=Btn("附件目录",()=>{
                Show(AttachmentSettingsDialog(AttachmentDirectory,DefaultAttachmentDirectory,ChangeAttachmentDirectory));
                Update();
            });
            open.FontSize=13;open.Padding=new Thickness(12,6,12,6);
            open.Margin=new Thickness(0,0,12,0);
            Docked(row,open,Dock.Left);
            row.Children.Add(path);Update();
        }

        sealed class FolderPickerOwner : Forms.IWin32Window
        {
            public IntPtr Handle { get; }
            public FolderPickerOwner(Window owner){Handle=new WindowInteropHelper(owner).Handle;}
        }

        static string FolderInput(string text)
        {
            var path=text.Trim();
            if(path.Length>=2 && path[0]=='"' && path[path.Length-1]=='"')
                path=path.Substring(1,path.Length-2);
            return path;
        }

        Dialog AttachmentSettingsDialog(string current,string standard,Func<string,bool,Task> save)
        {
            var u=Make("附件目录","新附件会复制到这里。内容相同的文件只保存一份，可供多条任务共用。",548,560);
            var p=u.Content;
            Add(p,Txt("本机文件夹",14,Ink,true));
            var line=Add(p,new DockPanel(),7);
            var input=new TextBox{Text=current??"",MaxLength=32767,ToolTip="输入或粘贴本机文件夹的完整路径"};
            var status=Txt("",13,Red);
            status.Visibility=Visibility.Collapsed;
            status.Margin=new Thickness(0,10,0,0);
            var root=(DockPanel)u.Win.Content;
            DockPanel.SetDock(status,Dock.Bottom);
            root.Children.Insert(root.Children.Count-1,status);
            void Message(string text,string color)
            {
                status.Text=text;status.Foreground=Color(color);status.Visibility=Visibility.Visible;
            }
            if(current==null)Message("无法读取原目录设置，请重新选择并保存。",Red);
            input.TextChanged+=(s,e)=>status.Visibility=Visibility.Collapsed;
            var browse=Btn("浏览…",()=>{
                try{
                    using(var picker=new Forms.FolderBrowserDialog{Description="选择保存附件副本的本机文件夹"}){
                        var path=FolderInput(input.Text).TrimEnd('\\');
                        if(TaskAttachments.IsLocalPath(path))
                            picker.SelectedPath=path;
                        if(picker.ShowDialog(new FolderPickerOwner(u.Win))==Forms.DialogResult.OK)
                            input.Text=picker.SelectedPath;
                    }
                }catch(Exception){Message("无法打开文件夹选择器，请直接输入路径。",Red);}
            });
            Docked(line,browse,Dock.Right).Margin=new Thickness(8,0,0,0);
            line.Children.Add(input);
            Add(p,Txt("附件副本以普通文件保存，请选用只有你能访问的专用文件夹。",13,Muted),7).LineHeight=20;
            var options=Box(p,14);
            var copy=Add(options,new CheckBox{Content=Txt("将已有附件复制到新目录并更新引用",14,Ink,true),
                IsChecked=false,VerticalContentAlignment=VerticalAlignment.Center});
            Add(options,Txt("不勾选时，已有任务继续使用原来的文件。勾选后会包含已归档任务，全部复制成功后才更新引用，旧文件仍会保留。",13,Muted),8).LineHeight=21;
            bool running=false;
            u.Win.Closing+=(s,e)=>{if(running)e.Cancel=true;};
            u.Action("保存目录",async ()=>{
                if(running)return;
                var path=FolderInput(input.Text);
                if(string.IsNullOrWhiteSpace(path)){Message("请输入或选择附件目录。",Red);return;}
                var migrate=copy.IsChecked==true;
                running=true;u.Content.IsEnabled=u.Actions.IsEnabled=false;
                Message(migrate?"正在复制附件，请稍候…":"正在保存目录…",Accent);
                try{
                    await save(path,migrate);
                }catch(Exception ex){Message(ex.Message,Red);return;}
                finally{running=false;u.Content.IsEnabled=u.Actions.IsEnabled=true;}
                u.Win.Close();
            },true).IsDefault=true;
            u.Action("取消",()=>u.Win.Close());
            u.Action("恢复默认",()=>input.Text=standard,false,true);
            return u;
        }
    }
}
