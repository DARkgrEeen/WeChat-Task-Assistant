using System;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WeChatTaskAssistant
{
    // Explicit, optional native integration test. Only the test process's
    // own non-activating window is captured. No foreground or desktop read.
    internal sealed class WindowCaptureProbe : Form
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr window,int attr,out Rectangle ltrb,int size);

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=e.Graphics;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            using(var font=new Font("Microsoft YaHei",21,GraphicsUnit.Pixel))
            using(var green=new SolidBrush(Color.FromArgb(149,236,105))) {
                g.Clear(Color.FromArgb(242,242,242));
                g.FillRectangle(Brushes.White,52,44,290,55);
                g.DrawString("请明天上午发给我报表",font,Brushes.Black,64,55);
                g.FillRectangle(green,285,153,260,55);
                g.DrawString("好的我来整理数据",font,Brushes.Black,298,165);
            }
        }
        async Task Check()
        {
            using(var reference=new Bitmap(ClientSize.Width,ClientSize.Height)) {
                using(var g=Graphics.FromImage(reference))OnPaint(new PaintEventArgs(g,ClientRectangle));
                var area=Rectangle.Inflate(ClientRectangle,-8,-8);
                using(var visible=reference.Clone(area,reference.PixelFormat)) {
                    // A small solid overlay in the lower right corner.
                    using(var g=Graphics.FromImage(visible))g.FillRectangle(Brushes.Red,462,217,87,24);
                    using(var frame=await WindowFrame.ReadAsync(Handle)) {
                        Rectangle edges;
                        if(DwmGetWindowAttribute(Handle,9,out edges,16)!=0)throw new Exception("No window bounds");
                        var window=new WeChatTaskAssistant.Capture.View {Frame=Rectangle.FromLTRB(edges.X,edges.Y,edges.Width,edges.Height),
                            Bounds=Bounds,Client=RectangleToScreen(ClientRectangle),Area=RectangleToScreen(area)};
                        using(var verified=WeChatTaskAssistant.Capture.MatchVisible(frame,visible,window.Crop(frame.Size))) {
                            if(verified.GetPixel(470,225).R==255)throw new Exception("Overlay leaked");
                            var lines=await WeChatTaskAssistant.Capture.RecognizeAsync(verified);
                            if(!lines.Any(x=>x.Mine==false && x.Text.Contains("明天")) ||
                               !lines.Any(x=>x.Mine==true && x.Text.Contains("整理")) ||
                               !Extractor.Extract(lines,DateTime.Now).Any())
                                throw new Exception("Native frame to task extraction failed");
                            Console.WriteLine("Native window + partial overlay + OCR + task detection OK, "+FormBorderStyle);
                        }
                    }
                }
            }
        }
        internal static int Run()
        {
            int status=1;
            using(var probe=new WindowCaptureProbe{
                ShowInTaskbar=false,StartPosition=FormStartPosition.CenterScreen,Text="合成对话测试",
                FormBorderStyle=FormBorderStyle.None,ClientSize=new Size(600,268)}) {
                probe.Shown+=async (s,e)=>{
                    try {
                        await Task.Delay(200);
                        await probe.Check();
                        probe.FormBorderStyle=FormBorderStyle.Sizable;
                        probe.ClientSize=new Size(600,268);
                        await Task.Delay(200);
                        await probe.Check();
                        status=0;
                    } catch(Exception ex) {Console.Error.WriteLine(ex);}
                    finally {probe.Close();}
                };
                Application.Run(probe);
            }
            return status;
        }
    }
}
