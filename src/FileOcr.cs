using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace WeChatTaskAssistant
{
    // Only receives the bytes selected by the user. No file paths, screen capture or chat layout rules.
    internal static class FileOcr
    {
        private const int MaxPages = 40;
        private const int MaxCharacters = 200000;
        private const string InstallOcr = "请在 Windows 设置的“时间和语言 → 语言和区域”中安装简体中文及光学字符识别组件。";

        // Only messages generated here can go to the UI, never native error details.
        private sealed class ReadError : InvalidOperationException
        {
            internal ReadError(string message) : base(message) { }
        }

        internal static Task<string> ReadAsync(byte[] data, string extension, CancellationToken token,
                                               IProgress<string> progress, Action<string> warning = null)
        {
            return Task.Run(async () =>
            {
                var failure = "无法启动 Windows 本地文字识别。" + InstallOcr;
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (data == null || data.Length == 0) throw new ReadError("文件为空，请选择有内容的文件。");
                    ValidateSignature(data, extension);
                    var engine = OcrEngine.TryCreateFromLanguage(new Language("zh-Hans-CN"));
                    if (engine == null) throw new ReadError(InstallOcr);
                    var text = new StringBuilder();
                    using (var input = new MemoryStream(data, false).AsRandomAccessStream())
                    {
                        if (extension == ".pdf")
                        {
                            failure = "无法读取 PDF。请确认文件完整且未加密，再试一次。";
                            var pdf = await PdfDocument.LoadFromStreamAsync(input).AsTask(token).ConfigureAwait(false);
                            if (pdf.PageCount == 0) throw new ReadError("PDF 没有可读取的页面。");
                            if (pdf.PageCount > MaxPages)
                                throw new ReadError("PDF 最多可识别 " + MaxPages + " 页，请拆分后分批导入。");
                            var emptyPages = new List<uint>();
                            for (uint i = 0; i < pdf.PageCount; i++)
                            {
                                token.ThrowIfCancellationRequested();
                                string label = "PDF 第 " + (i + 1) + " 页";
                                failure = label + "读取失败，请检查该页或将它另存为图片后重试。";
                                progress?.Report("正在本机识别 PDF 第 " + (i + 1) + " / " + pdf.PageCount + " 页…");
                                token.ThrowIfCancellationRequested();
                                using (var page = pdf.GetPage(i))
                                using (var rendered = new InMemoryRandomAccessStream())
                                {
                                    var size = page.Size;
                                    if (!(size.Width > 0 && size.Height > 0)) throw new ReadError(failure);
                                    double scale = Math.Min(3.0, 2600.0 / Math.Max(size.Width, size.Height));
                                    var options = new PdfPageRenderOptions
                                    {
                                        DestinationWidth = (uint)Math.Max(1, size.Width * scale),
                                        DestinationHeight = (uint)Math.Max(1, size.Height * scale)
                                    };
                                    await page.RenderToStreamAsync(rendered, options).AsTask(token).ConfigureAwait(false);
                                    rendered.Seek(0);
                                    int before = text.Length;
                                    await ReadImageAsync(engine, rendered, ".pdf", text, token).ConfigureAwait(false);
                                    if (text.Length == before) emptyPages.Add(i + 1);
                                }
                            }
                            token.ThrowIfCancellationRequested();
                            if (text.Length == 0) throw new ReadError("PDF 中没有识别到文字，请选择文字更清晰的文档。");
                            if (emptyPages.Count > 0)
                            {
                                var message = "PDF 第 " + string.Join("、", emptyPages) + " 页未识别到文字，已跳过。";
                                if (warning == null) throw new ReadError(message);
                                warning(message);
                            }
                        }
                        else
                        {
                            failure = "无法识别这张图片。请确认文件完整、格式与扩展名相符，或换一张清晰图片。";
                            progress?.Report("正在本机识别图片文字…");
                            await ReadImageAsync(engine, input, extension, text, token).ConfigureAwait(false);
                            if (text.Length == 0) throw new ReadError("图片中没有识别到文字，请选择文字更清晰的图片。");
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    return text.ToString();
                }
                catch (ReadError) { throw; }
                catch (Exception)
                {
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException(failure);
                }
            }, token);
        }

        private static void ValidateSignature(byte[] data, string extension)
        {
            bool StartsWith(params byte[] header)
            {
                if (data.Length < header.Length) return false;
                for (int i = 0; i < header.Length; i++) if (data[i] != header[i]) return false;
                return true;
            }
            switch (extension)
            {
                case ".pdf":
                    if (!StartsWith(0x25, 0x50, 0x44, 0x46, 0x2d)) throw new ReadError("文件不是有效的 PDF，请检查格式。");
                    return;
                case ".png": if (StartsWith(0x89, 0x50, 0x4e, 0x47, 13, 10, 26, 10)) return; break;
                case ".jpg":
                case ".jpeg": if (StartsWith(0xff, 0xd8, 0xff)) return; break;
                case ".bmp": if (StartsWith(0x42, 0x4d)) return; break;
            }
            throw new ReadError("图片格式与扩展名不符。请选择 PNG、JPG、JPEG 或 BMP 图片。");
        }

        private static async Task ReadImageAsync(OcrEngine engine, IRandomAccessStream input, string extension,
                                                 StringBuilder text, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Guid format = extension == ".jpg" || extension == ".jpeg" ? BitmapDecoder.JpegDecoderId :
                extension == ".bmp" ? BitmapDecoder.BmpDecoderId : BitmapDecoder.PngDecoderId;
            var decoder = await BitmapDecoder.CreateAsync(format, input).AsTask(token).ConfigureAwait(false);
            if (decoder.FrameCount != 1) throw new ReadError("请将多帧图片拆分为单张图片后导入。");
            uint width = decoder.PixelWidth, height = decoder.PixelHeight;
            if (width == 0 || height == 0 || width > 16384 || height > 16384 || (long)width * height > 40000000)
                throw new ReadError("图片尺寸不合适。请将长边缩至 16384 像素以内，总像素不超过 4000 万。");

            double scale = Math.Min(extension == ".pdf" ? 1.0 : 2.0,
                Math.Min(3200.0, OcrEngine.MaxImageDimension) / Math.Max(width, height));
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, width * scale),
                ScaledHeight = (uint)Math.Max(1, height * scale)
            };
            using (var pixels = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage)
                .AsTask(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                if (extension == ".png" && decoder.BitmapAlphaMode != BitmapAlphaMode.Ignore)
                    AddWhiteBackground(pixels);
                var result = await engine.RecognizeAsync(pixels).AsTask(token).ConfigureAwait(false);
                int start = text.Length;
                foreach (var line in result.Lines)
                {
                    token.ThrowIfCancellationRequested();
                    var row = new StringBuilder();
                    double previousRight = 0;
                    foreach (var word in line.Words)
                    {
                        if (string.IsNullOrWhiteSpace(word.Text)) continue;
                        var rect = word.BoundingRect;
                        if (row.Length != 0 && rect.Left - previousRight > rect.Height * .2 &&
                            row[row.Length - 1] < 128 && word.Text[0] < 128) row.Append(' ');
                        row.Append(word.Text);
                        previousRight = rect.Right;
                    }
                    if (row.Length == 0) continue;
                    if (text.Length > 0) text.Append(text.Length == start ? "\n\n" : "\n");
                    text.Append(row);
                    if (text.Length > MaxCharacters) throw new ReadError("识别文字超过 20 万字，请拆分后分批导入。");
                }
            }
        }

        // OCR ignores alpha. In premultiplied BGRA, transparent pixels and black ink both have RGB = 0.
        private static void AddWhiteBackground(SoftwareBitmap pixels)
        {
            var bytes = new byte[pixels.PixelWidth * pixels.PixelHeight * 4];
            var buffer = bytes.AsBuffer();
            pixels.CopyToBuffer(buffer);
            for (int i = 0; i < bytes.Length; i += 4)
            {
                int white = 255 - bytes[i + 3];
                if (white == 0) continue;
                bytes[i] = (byte)(bytes[i] + white);
                bytes[i + 1] = (byte)(bytes[i + 1] + white);
                bytes[i + 2] = (byte)(bytes[i + 2] + white);
                bytes[i + 3] = 255;
            }
            pixels.CopyFromBuffer(buffer);
        }
    }
}
