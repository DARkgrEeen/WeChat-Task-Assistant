using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WeChatTaskAssistant
{
    internal static class DocumentFiles
    {
        const int MaxBytes = 24 * 1024 * 1024;
        const int MaxChars = 200000;
        const string TextTypes = "*.txt;*.md;*.log;*.csv;*.tsv";
        const string OfficeTypes = "*.docx;*.xlsx;*.pptx";
        const string ImageTypes = "*.pdf;*.png;*.jpg;*.jpeg;*.bmp";
        const string All = TextTypes + ";" + OfficeTypes + ";" + ImageTypes;
        internal const string Filter = "支持的文件|" + All + "|文本和表格|" + TextTypes +
            "|Office 文档|" + OfficeTypes + "|PDF 和图片|" + ImageTypes;

        internal static async Task<string> ReadAsync(string path, CancellationToken token,
            IProgress<string> progress = null, Action<string> warning = null)
        {
            token.ThrowIfCancellationRequested();
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (!All.Split(';').Contains("*" + ext))
                throw new InvalidOperationException("请选择 PDF、图片、TXT、MD、LOG、CSV、TSV 或 DOCX、XLSX、PPTX。旧版 Office 文件请先另存为新格式。");
            progress?.Report("正在本机读取文件…");
            byte[] data;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long length = stream.Length;
                if (length > MaxBytes) throw new InvalidOperationException("文件超过 24 MB，请拆分或压缩后再试。");
                if (length == 0) throw Empty();
                if (TextTypes.Split(';').Contains("*" + ext) && length > MaxChars * 4 + 4) throw TooLong();
                data = new byte[(int)length];
                int offset = 0;
                while (offset < data.Length)
                {
                    token.ThrowIfCancellationRequested();
                    int n = stream.Read(data, offset, Math.Min(65536, data.Length - offset));
                    if (n == 0) throw new EndOfStreamException();
                    offset += n;
                }
            }
            token.ThrowIfCancellationRequested();
            string result;
            if (OfficeTypes.Split(';').Contains("*" + ext))
                result = OfficeText.Read(data, ext, token);
            else if (ImageTypes.Split(';').Contains("*" + ext))
                result = await FileOcr.ReadAsync(data, ext, token, progress, warning).ConfigureAwait(false);
            else
            {
                result = Decode(data);
                if (ext == ".csv") result = Csv(result);
            }
            token.ThrowIfCancellationRequested();
            if (result.Length > MaxChars) throw TooLong();
            if (string.IsNullOrWhiteSpace(result)) throw Empty();
            return result.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n', ' ');
        }

        static InvalidOperationException TooLong() =>
            new InvalidOperationException("预览最多支持 20 万字，请将文件拆分后再导入。");
        static InvalidOperationException Empty() =>
            new InvalidOperationException("文件中没有可提取的文字，请检查内容或换一个文件。");
        static InvalidOperationException BadText() =>
            new InvalidOperationException("无法识别文本编码或文件含有二进制数据，请另存为 UTF-8 文本再试。");

        static string Decode(byte[] data)
        {
            string s;
            try
            {
                Encoding encoding = new UTF8Encoding(true, true);
                if (data.Length >= 4 && BitConverter.ToUInt32(data, 0) == 0x0000feff) encoding = new UTF32Encoding(false, true, true);
                else if (data.Length >= 4 && BitConverter.ToUInt32(data, 0) == 0xfffe0000) encoding = new UTF32Encoding(true, true, true);
                else if (data.Length >= 2 && BitConverter.ToUInt16(data, 0) == 0xfeff) encoding = new UnicodeEncoding(false, true, true);
                else if (data.Length >= 2 && BitConverter.ToUInt16(data, 0) == 0xfffe) encoding = new UnicodeEncoding(true, true, true);
                var bom = encoding.GetPreamble();
                int skip = data.Take(bom.Length).SequenceEqual(bom) ? bom.Length : 0;
                try { s = encoding.GetString(data, skip, data.Length - skip); }
                catch (DecoderFallbackException) when (skip == 0)
                {
                    s = Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback,
                        DecoderFallback.ExceptionFallback).GetString(data);
                }
            }
            catch (DecoderFallbackException) { throw BadText(); }
            if (s.Any(c => char.IsControl(c) && c != '\n' && c != '\r' && c != '\t')) throw BadText();
            return s;
        }

        // Flatten quoted line breaks so a spreadsheet row stays together in the preview.
        static string Csv(string input)
        {
            var output = new StringBuilder();
            bool quoted = false, start = true, closed = false;
            for (int i = 0; i < input.Length; ++i)
            {
                char c = input[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < input.Length && input[i+1] == '"') { output.Append('"'); ++i; }
                        else { quoted = false; closed = true; }
                    }
                    else output.Append(c == '\t' || c == '\n' || c == '\r' ? ' ' : c);
                }
                else if (c == ',' || c == '\n' || c == '\r')
                {
                    output.Append(c == ',' ? '\t' : c);
                    start = true;
                    closed = false;
                }
                else if (start && c == '"') { quoted = true; start = false; }
                else
                {
                    if (closed && !char.IsWhiteSpace(c)) throw BadCsv();
                    output.Append(c == '\t' ? ' ' : c);
                    start = false;
                }
            }
            if (quoted) throw BadCsv();
            return output.ToString();
        }
        static InvalidOperationException BadCsv() =>
            new InvalidOperationException("CSV 引号或分隔符不完整，请检查文件，或另存为 XLSX 后再试。");
    }
}
