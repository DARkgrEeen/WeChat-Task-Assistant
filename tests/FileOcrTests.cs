using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Windows.Globalization;
using Windows.Media.Ocr;

namespace WeChatTaskAssistant
{
    internal static class FileOcrTests
    {
        private const int Width = 760;
        private const int Height = 160;
        private const string First = "请明天上午提交客户名单";
        private const string Second = "请周五下午整理活动报告";

        internal static void Run()
        {
            var invalid = Encoding.UTF8.GetBytes("synthetic-invalid-payload");
            ExpectCancellation(invalid, new CancellationToken(true), null);
            ExpectError(invalid, ".jpg", "图片");
            ExpectError(invalid, ".pdf", "PDF");
            ExpectError(Picture(First, ImageFormat.Png), ".bmp", "扩展名");
            ExpectError(Picture(First, ImageFormat.Jpeg), ".pdf", "PDF");
            if (!OcrEngine.IsLanguageSupported(new Language("zh-Hans-CN")))
            {
                Console.WriteLine("跳过文件识别测试。本机未安装简体中文 OCR。");
                return;
            }

            CheckImage(ImageFormat.Png, ".png");
            CheckImage(ImageFormat.Jpeg, ".jpg");
            CheckImage(ImageFormat.Jpeg, ".jpeg");
            CheckImage(ImageFormat.Bmp, ".bmp");
            string multiline = Read(Picture(First + "\n" + Second, ImageFormat.Png), ".png");
            if (!multiline.Contains("客户") || !multiline.Contains("\n") || !multiline.Contains("活动"))
                throw new Exception("多行文档图片应保留换行。" + multiline);
            var transparent = Read(Picture(First, ImageFormat.Png, transparent: true), ".png");
            if (!transparent.Contains("客户")) throw new Exception("透明图片中的黑字应可识别。");
            ExpectError(new byte[] { 0x89, 0x50, 0x4e, 0x47, 13, 10, 26, 10 }, ".png", "图片");
            ExpectError(Encoding.ASCII.GetBytes("%PDF-1.4\ninvalid-payload"), ".pdf", "PDF");
            ExpectError(Picture("", ImageFormat.Png), ".png", "没有识别到文字");
            ExpectError(Picture("", ImageFormat.Png, 16385), ".png", "尺寸");

            var pdf = Pdf(First, Second);
            var progress = new PageProgress();
            var text = Read(pdf, ".pdf", CancellationToken.None, progress);
            var pages = text.Split(new[] { "\n\n" }, StringSplitOptions.None);
            if (pages.Length != 2 || !pages[0].Contains("客户") || !pages[1].Contains("活动") ||
                progress.Messages.Count != 2 || !progress.Messages[1].Contains("2 / 2"))
                throw new Exception("合成 PDF 的文字、页序或进度不正确。" + text);
            var tasks = DocumentTasks.Extract(DocumentTasks.Lines(text), new DateTime(2026,12,16,10,0,0));
            if (tasks.Count != 2 || !tasks[0].Title.Contains("客户") || !tasks[1].Title.Contains("活动"))
                throw new Exception("合成 PDF 中的两项任务没有分别提取。");
            string warning = null;
            var partial = FileOcr.ReadAsync(Pdf("", First, ""), ".pdf", CancellationToken.None, null,
                message => warning = message).GetAwaiter().GetResult();
            if (warning == null || !warning.Contains("第 1、3 页") || !partial.Contains("客户") || partial.Contains("跳过"))
                throw new Exception("PDF 空页提示应独立于识别文字。");
            ExpectError(Pdf(""), ".pdf", "没有识别到文字");
            ExpectError(Pdf(new string[41]), ".pdf", "40 页");

            using (var cancel = new CancellationTokenSource())
            {
                ExpectCancellation(pdf, cancel.Token, new PageProgress { CancelOnSecond = cancel });
            }
        }

        private static string Read(byte[] data, string extension, CancellationToken token = default,
                                   IProgress<string> progress = null)
        {
            return FileOcr.ReadAsync(data, extension, token, progress).GetAwaiter().GetResult();
        }

        private sealed class PageProgress : IProgress<string>
        {
            internal readonly List<string> Messages = new List<string>();
            internal CancellationTokenSource CancelOnSecond;

            public void Report(string message)
            {
                Messages.Add(message);
                if (Messages.Count == 2) CancelOnSecond?.Cancel();
            }
        }

        private static void ExpectCancellation(byte[] data, CancellationToken token, IProgress<string> progress)
        {
            try { Read(data, ".pdf", token, progress); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            throw new Exception("取消文件识别后不应返回部分结果。");
        }

        private static void ExpectError(byte[] data, string extension, string expected)
        {
            try { Read(data, extension); }
            catch (InvalidOperationException ex) when (ex.Message.Contains(expected) && !ex.Message.Contains("payload")) { return; }
            throw new Exception("文件识别未提示 " + expected);
        }

        private static void CheckImage(ImageFormat format, string extension)
        {
            var text = Read(Picture(First, format), extension);
            if (!text.Contains("客户") || !text.Contains("名单"))
                throw new Exception("未读到合成 " + extension + " 图片中的中文。" + text);
        }

        private static byte[] Picture(string message, ImageFormat format, int width = Width, bool transparent = false)
        {
            using (var bitmap = new Bitmap(width, Height, transparent ? PixelFormat.Format32bppArgb : PixelFormat.Format24bppRgb))
            using (var font = new Font("Microsoft YaHei", 36, GraphicsUnit.Pixel))
            using (var output = new MemoryStream())
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(transparent ? Color.Transparent : Color.White);
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    if (!string.IsNullOrEmpty(message)) g.DrawString(message, font, Brushes.Black, 40, 50);
                }
                bitmap.Save(output, format);
                return output.ToArray();
            }
        }

        // Each PDF page draws one synthetic JPEG, with no searchable text layer.
        private static byte[] Pdf(params string[] messages)
        {
            using (var output = new MemoryStream())
            {
                var offsets = new List<long>();
                void Write(string value)
                {
                    var bytes = Encoding.ASCII.GetBytes(value);
                    output.Write(bytes, 0, bytes.Length);
                }
                void BeginObject()
                {
                    offsets.Add(output.Position);
                    Write(offsets.Count + " 0 obj\n");
                }
                Write("%PDF-1.4\n");
                BeginObject();
                Write("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
                BeginObject();
                Write("<< /Type /Pages /Count " + messages.Length + " /Kids [");
                for (int i = 0; i < messages.Length; i++) Write((4 + 2 * i) + " 0 R ");
                Write("] >>\nendobj\n");
                BeginObject();
                const string content = "q 380 0 0 80 0 0 cm /Picture Do Q\n";
                Write("<< /Length " + content.Length + " >>\nstream\n" + content + "endstream\nendobj\n");
                foreach (var message in messages)
                {
                    BeginObject();
                    Write("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 380 80] /Contents 3 0 R " +
                          "/Resources << /XObject << /Picture " + (offsets.Count + 1) + " 0 R >> >> >>\nendobj\n");
                    BeginObject();
                    var jpeg = Picture(message, ImageFormat.Jpeg);
                    Write("<< /Type /XObject /Subtype /Image /Width " + Width + " /Height " + Height +
                          " /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length " +
                          jpeg.Length + " >>\nstream\n");
                    output.Write(jpeg, 0, jpeg.Length);
                    Write("\nendstream\nendobj\n");
                }
                long xref = output.Position;
                Write("xref\n0 " + (offsets.Count + 1) + "\n0000000000 65535 f \n");
                foreach (long offset in offsets) Write(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
                Write("trailer\n<< /Root 1 0 R /Size " + (offsets.Count + 1) + " >>\nstartxref\n" + xref + "\n%%EOF\n");
                return output.ToArray();
            }
        }
    }
}
