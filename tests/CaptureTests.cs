using System;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;

namespace WeChatTaskAssistant
{
    public static class CaptureTests
    {
        // Synthetic images only. These tests never call the foreground capture path.
        public static void Run()
        {
            var status = Capture.LanguageStatus();
            if (!status.Contains("可用"))
            {
                Console.WriteLine("跳过文字识别测试。" + status);
                return;
            }
            TestChat(false);
            TestChat(true);
            TestTwoLines();
            using (var blank = new Bitmap(520, 300))
            {
                using (var g = Graphics.FromImage(blank)) g.Clear(Color.White);
                try
                {
                    Capture.RecognizeAsync(blank).GetAwaiter().GetResult();
                    throw new Exception("空白截图应明确提示无法识别。");
                }
                catch (InvalidOperationException ex)
                {
                    if (!ex.Message.Contains("没有识别")) throw;
                }
            }
        }

        private static void TestTwoLines()
        {
            using (var img = new Bitmap(556, 260, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            using (var font = new Font("Microsoft YaHei", 15, GraphicsUnit.Pixel))
            using (var green = new SolidBrush(Color.FromArgb(149, 236, 105)))
            {
                using (var g = Graphics.FromImage(img))
                {
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.FromArgb(242, 242, 242));
                    g.FillRectangle(Brushes.White, 59, 26, 240, 66);
                    g.DrawString("麻烦你把客户名单整理好", font, Brushes.Black, 68, 33);
                    g.DrawString("明天上午发给我", font, Brushes.Black, 68, 58);
                    g.FillRectangle(green, 280, 144, 212, 44);
                    g.DrawString("好的我会准时发给你", font, Brushes.Black, 291, 155);
                }
                var rows = Capture.RecognizeAsync(img).GetAwaiter().GetResult();
                string result = string.Join(" | ", rows.Select(r => r.Speaker + " " + r.Text));
                Console.WriteLine("合成小字识别 " + result);
                if (!rows.Any(r => r.Mine == false && r.Text.Contains("客户") && r.Text.Contains("明天")) ||
                    !rows.Any(r => r.Mine == true && r.Text.Contains("准时")) || rows.Count != 2 ||
                    rows.Any(r => r.Text.Contains("\n")))
                    throw new Exception("多行消息重组失败。" + result);

                var structured = Capture.RecognizeAsync(img, keepLineBreaks: true).GetAwaiter().GetResult();
                if (structured.Count != rows.Count || structured.Where((r, i) =>
                    r.Mine != rows[i].Mine || r.Speaker != rows[i].Speaker ||
                    r.Text.Replace("\n", "") != rows[i].Text).Any())
                    throw new Exception("保留换行不应改动消息边界、发言人或文字。");
                var parts = structured[0].Text.Split('\n');
                if (parts.Length != 2 || !parts[0].Contains("客户") || !parts[1].Contains("明天") ||
                    structured[1].Text.Contains("\n"))
                    throw new Exception("AI 提取时应保留同一气泡内的两行，并保持单行回复不变。");
            }
        }

        private static void TestChat(bool dark)
        {
            using (var img = new Bitmap(1020, 704))
            using (var font = new Font("Microsoft YaHei", 22, GraphicsUnit.Pixel))
            using (var name = new Font("Microsoft YaHei", 17, GraphicsUnit.Pixel))
            using (var green = new SolidBrush(dark ? Color.FromArgb(50, 193, 99) : Color.FromArgb(149, 236, 105)))
            using (var incoming = new SolidBrush(dark ? Color.FromArgb(55, 55, 55) : Color.White))
            {
                var fg = dark ? Brushes.White : Brushes.Black;
                var divider = dark ? Pens.DimGray : Pens.LightGray;
                using (var g = Graphics.FromImage(img))
                {
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(dark ? Color.FromArgb(28, 28, 28) : Color.FromArgb(242, 242, 242));
                    g.FillRectangle(incoming, 0, 0, 275, img.Height);
                    g.DrawLine(divider, 274, 0, 274, img.Height);
                    g.DrawLine(divider, 275, 69, img.Width, 69);
                    g.DrawLine(divider, 275, 523, img.Width, 523);
                    g.DrawString("明天提交合同", font, fg, 24, 125);
                    g.DrawString("周末会议", font, fg, 299, 15);
                    g.DrawString("今天发送报价", font, fg, 333, 606);
                    g.DrawString("10:30", name, Brushes.Gray, 615, 85);
                    g.DrawString("张经理", name, dark ? Brushes.Silver : Brushes.DimGray, 359, 132);
                    g.FillRectangle(incoming, 346, 164, 300, 60);
                    g.DrawString("请明天上午发给我报表", font, fg, 357, 178);
                    g.FillRectangle(green, 669, 303, 273, 60);
                    g.DrawString("好的我来整理数据", font, Brushes.Black, 680, 317);
                }
                var rows = Capture.RecognizeAsync(img).GetAwaiter().GetResult();
                string result = string.Join(" | ", rows.Select(r => r.Speaker + " " + r.Text));
                Console.WriteLine("合成聊天识别 " + result);
                if (!rows.Any(r => r.Mine == false && r.Text.Contains("明天")) ||
                    !rows.Any(r => r.Mine == true && r.Text.Contains("整理")) ||
                    rows.Count != 2 || result.Contains("合同") || result.Contains("会议") || result.Contains("报价"))
                    throw new Exception("聊天区域或收发方向识别失败。" + result);
            }
        }
    }
}
