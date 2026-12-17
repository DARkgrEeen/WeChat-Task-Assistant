using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        void ProbeAttachmentSettings(bool preview)
        {
            const string current=@"D:\示例资料\任务附件",standard=@"C:\示例数据\附件";
            int calls=0;
            string saved=null;
            bool migrate=false;
            Task Apply(string path,bool move)
            {
                calls++;
                if(path==@"D:\只读目录")throw new IOException("目录不可写");
                saved=path;migrate=move;
                return Task.CompletedTask;
            }
            var dialog=AttachmentSettingsDialog(current,standard,Apply);
            TextBox PathBox()=>Controls<TextBox>(dialog.Content).Single();
            CheckBox Option()=>Controls<CheckBox>(dialog.Content).Single();
            Ensure(PathBox().Text==current && Option().IsChecked==false,"folder and migration defaults");
            var root=(DockPanel)dialog.Win.Content;
            root.FontAndColor(Home);
            Layout(root,532,363,"AttachmentSettings",preview);
            Layout(root,395,320,"AttachmentSettingsCompact",preview);
            Press(dialog.Actions,"恢复默认");
            Ensure(PathBox().Text==standard && calls==0,"reset waits for save");
            Press(dialog.Actions,"取消");
            Ensure(calls==0,"cancelled directory edit");

            dialog=AttachmentSettingsDialog(null,standard,Apply);
            Press(dialog.Actions,"保存目录");
            Ensure(calls==0,"empty folder must not be saved");
            PathBox().Text=@"D:\只读目录";
            Press(dialog.Actions,"保存目录");
            Ensure(calls==1 && saved==null && dialog.Actions.IsEnabled && dialog.Content.IsEnabled &&
                Controls<TextBlock>(dialog.Win).Any(t=>t.Text=="目录不可写"),"folder failure allows retry");
            PathBox().Text="  \""+current+"\"  ";
            Press(dialog.Actions,"保存目录");
            Ensure(calls==2 && saved==current && !migrate,"quoted path and opt-in only");

            dialog=AttachmentSettingsDialog(current,standard,Apply);
            Press(dialog.Actions,"恢复默认");
            Option().IsChecked=true;
            Press(dialog.Actions,"保存目录");
            Ensure(calls==3 && saved==standard && migrate,"explicit migration");
            Console.WriteLine("Attachment folder, reset, cancel, retry and migration choices OK");
        }
    }
}
