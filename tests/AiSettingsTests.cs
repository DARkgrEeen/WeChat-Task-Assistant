using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace WeChatTaskAssistant
{
    internal partial class Board
    {
        void ProbeAiSettings(bool preview)
        {
            const string fake=@"{""models"":[
                {""slug"":""example-fast"",""visibility"":""list"",""priority"":2,""supported_reasoning_levels"":[{""effort"":""low""}]},
                {""slug"":""example-deep"",""visibility"":""list"",""priority"":1,""default_reasoning_level"":""medium"",
                    ""supported_reasoning_levels"":[{""effort"":""low""},{""effort"":""medium""},{""effort"":""high""},{""effort"":""unknown""}]},
                {""slug"":""hidden"",""visibility"":""hide""},{""slug"":""evil --config"",""visibility"":""list""}
            ]}";
            var catalog=AiModel.Parse(fake);
            Ensure(catalog.Count==2 && catalog[0].Id=="example-deep" && catalog[0].Default=="medium" &&
                catalog[0].Efforts.Length==3 && catalog[1].Efforts.Single()=="low","dynamic model projection");
            foreach(var bad in new[]{"", "not json","{}",@"{""models"":[]}"}){
                try{AiModel.Parse(bad);throw new Exception("bad catalog accepted");}catch(InvalidOperationException){}
            }
            var prior=getModels;
            int count=0;
            getModels=token=>{count++;return Task.FromResult(catalog);};
            var u=AiSettingsDialog();
            ComboBox BoxFor(string name)=>Controls<ComboBox>(u.Content).Single(c=>c.Name==name);
            void Pick(string name,string tag){
                var box=BoxFor(name);
                box.SelectedItem=box.Items.Cast<ComboBoxItem>().Single(i=>(string)i.Tag==tag);
            }
            string Chosen(string name)=>(string)((ComboBoxItem)BoxFor(name).SelectedItem).Tag;
            TextBox Typed()=>Controls<TextBox>(u.Content).Single(c=>c.Name=="CustomModel");
            var localRefresh=Buttons(u.Content).Single(b=>b.Content as string=="刷新列表");
            Ensure(localRefresh.Visibility==Visibility.Collapsed,"no local refresh");
            Press(u.Content,"刷新列表");
            Ensure(count==0 && Chosen("Model")=="" && Chosen("Effort")=="low","offline defaults");
            Pick("Model","@manual");
            Typed().Text="unsafe --argument";
            Press(u.Actions,"保存选择");
            string file=Path.Combine(store.Folder,"ai-options.dat");
            Ensure(!File.Exists(file) && ai.Model=="","reject unsafe ID");
            Press(u.Actions,"取消");

            useCodex=true;
            u=AiSettingsDialog();
            Press(u.Content,"刷新列表");
            Ensure(count==1 && BoxFor("Model").Items.Count==4,"refresh contains visible models");
            Pick("Model","example-deep");
            Pick("Effort","medium");
            var panel=(DockPanel)u.Win.Content;
            panel.FontAndColor(Home);
            Layout(panel,534,558,"AiSettings",preview);
            Layout(panel,534,435,"AiCompact",preview);
            Pick("Model","example-fast");
            Ensure(Chosen("Effort")=="" && BoxFor("Effort").Items.Count==2,"unsupported effort removed");
            Pick("Model","example-deep");
            Pick("Effort","high");
            Controls<CheckBox>(u.Content).Single().IsChecked=false;
            Press(u.Actions,"保存选择");
            var saved=AiOptions.Load(store.Folder);
            Ensure(saved.Model=="example-deep" && saved.Effort=="high" && !saved.Polish &&
                ai.Model==saved.Model && CodexClient.BuildArguments(ai).Contains("--model example-deep"),"commit model and effort");
            u=AiSettingsDialog();
            Press(u.Content,"刷新列表");
            Ensure(Chosen("Model")==saved.Model && Chosen("Effort")==saved.Effort,"selection survives refresh");
            Press(u.Actions,"恢复默认");
            Press(u.Actions,"取消");
            Ensure(ai.Effort=="high" && !ai.Polish,"cancel discards defaults");
            u=AiSettingsDialog();
            Press(u.Actions,"恢复默认");Press(u.Actions,"保存选择");
            Ensure(ai.Effort=="low" && ai.Model=="" && ai.Polish,"restore baseline");
            File.Delete(file);
            getModels=prior;

            var input=new List<ChatLine>{
                new ChatLine{Text="早上好！",Speaker="同事"},
                new ChatLine{Text="请吧报\n价单核对一 下，明天下午三点前给我",Speaker="同事"},
                new ChatLine{Text="小张，合同编号是 A0 还是 AO？麻烦你核实。",Mine=true},
                new ChatLine{Text="今天天气真好。",Speaker="小张"}
            };
            var tasks=new List<Candidate>{
                new Candidate{Ai=true,Title="核对报价单并提交",Kind="todo",Due=DateTime.Today.AddDays(1).AddHours(15),
                    Person="同事",EvidenceIds=new[]{2},Cleaned="请把报价单核对一下，明天下午三点前给我。",Source="同事："+input[1].Text},
                new Candidate{Ai=true,Title="核实合同编号",Kind="check",Person="小张",EvidenceIds=new[]{3},Source="我："+input[2].Text,
                    Uncertain="编号中的 0 和 O 容易混淆，请对照原文核实。"}
            };
            var ignored=UnusedLines(input,tasks);
            Ensure(ignored.SequenceEqual(new[]{input[0],input[3]}),"exclude cited context");
            int repeats;
            var plan=Plan(tasks,items,out repeats);
            Ensure(plan[1].Action==Resolution.Skip && Resolve(items,plan).Count==1,"uncertain task not selected");
            var d=ReviewWindow(tasks,false,ignored);
            Controls<Expander>(d.Content).Single().IsExpanded=true;
            var detail=(DockPanel)d.Win.Content;
            detail.FontAndColor(Home);
            Layout(detail,588,675,"AiReview",preview);
            Press(d.Actions,"放弃");
            useCodex=false;
            Refresh();
            Console.WriteLine("Model UI, fallback, privacy, OCR comparison and filtering OK");
        }
    }
}
