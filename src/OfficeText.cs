using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace WeChatTaskAssistant
{
    // Read only the main text parts of the selected Open XML package. No Office automation,
    // file extraction, relationship fetching, formula evaluation or macro execution.
    internal static class OfficeText
    {
        private const int MiB = 1024 * 1024, MaxText = 200000;
        private sealed class LimitExceeded : Exception { }

        internal static string Read(byte[] data, string extension, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (data == null || data.Length > 24 * MiB) throw new LimitExceeded();
                using (var stream = new MemoryStream(data, false))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    if (archive.Entries.Count > 4096) throw new LimitExceeded();
                    var reader = new Reader(archive, token);
                    switch (extension)
                    {
                        case ".docx": reader.Word(); break;
                        case ".pptx": reader.Slides(); break;
                        case ".xlsx": reader.Workbook(); break;
                        default: throw new InvalidDataException();
                    }
                    return reader.Text.ToString();
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (LimitExceeded) { throw new InvalidOperationException("Office 文档过大或结构过于复杂，请拆分后再试（最多 20 万字）。"); }
            catch (Exception) { throw new InvalidOperationException("无法读取 Office 文档，请确认文件未损坏、未加密，且格式与扩展名一致。"); }
        }

        private static bool On(string value) => value == "true" || value == "1" || value == "on";
        private static bool Off(string value) => value == "false" || value == "0" || value == "off";

        private sealed class Reader
        {
            private readonly ZipArchive archive;
            private readonly CancellationToken token;
            private int remaining = 32 * MiB;
            internal readonly StringBuilder Text = new StringBuilder();

            internal Reader(ZipArchive archive, CancellationToken token)
            {
                this.archive = archive;
                this.token = token;
            }

            private XElement Part(string path, bool optional = false)
            {
                token.ThrowIfCancellationRequested();
                var entry = archive.GetEntry(path);
                if (entry == null && optional) return null;
                if (entry == null) throw new InvalidDataException();
                if (entry.Length > Math.Min(8 * MiB, remaining)) throw new LimitExceeded();

                // Verify actual expansion, even for forged ZIP lengths. Bound depth and node
                // count before building a tree, so tiny nested tags cannot exhaust the stack.
                var bytes = new byte[(int)entry.Length];
                using (var input = entry.Open())
                {
                    int read;
                    for (int i = 0; i < bytes.Length; i += read)
                    {
                        token.ThrowIfCancellationRequested();
                        read = input.Read(bytes, i, Math.Min(65536, bytes.Length - i));
                        if (read == 0) throw new InvalidDataException();
                    }
                    if (input.ReadByte() != -1) throw new LimitExceeded();
                }
                remaining -= bytes.Length;
                var settings = new XmlReaderSettings {
                    XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit,
                    MaxCharactersInDocument = 8 * MiB, IgnoreComments = true, IgnoreProcessingInstructions = true
                };
                using (var memory = new MemoryStream(bytes, false))
                {
                    int count = 0;
                    using (var xml = XmlReader.Create(memory, settings))
                    {
                        while (xml.Read())
                        {
                            token.ThrowIfCancellationRequested();
                            count += 1 + xml.AttributeCount;
                            if (xml.Depth > 96 || count > 500000) throw new LimitExceeded();
                        }
                    }
                    memory.Position = 0;
                    using (var xml = XmlReader.Create(memory, settings))
                        return XElement.Load(xml, LoadOptions.PreserveWhitespace);
                }
            }

            // Resolve only standard internal slide and sheet parts in the declared order.
            private IEnumerable<XElement> Parts(string root, string file, string folder, IEnumerable<XElement> items)
            {
                var rels = Part(root + "_rels/" + file + ".rels");
                var paths = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var rel in rels.Elements(rels.Name.Namespace + "Relationship"))
                {
                    string path = (string)rel.Attribute("Target") ?? "";
                    if (path.StartsWith("/" + root, StringComparison.Ordinal)) path = path.Substring(1 + root.Length);
                    if (!path.StartsWith(folder + "/", StringComparison.Ordinal) ||
                        !Regex.IsMatch(path.Substring(folder.Length + 1), @"\A[A-Za-z0-9_-]+\.xml\z") ||
                        ((string)rel.Attribute("TargetMode") ?? "Internal") != "Internal") continue;
                    paths.Add((string)rel.Attribute("Id"), root + path);
                }
                var visited = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in items)
                {
                    if ((string)item.Attribute("state") == "hidden" || (string)item.Attribute("state") == "veryHidden") continue;
                    var id = item.Attributes().FirstOrDefault(a => a.Name.LocalName == "id" && a.Name.Namespace != XNamespace.None);
                    if (id != null && paths.TryGetValue(id.Value, out string path) && visited.Add(path)) yield return Part(path);
                }
            }

            private void Line(string value)
            {
                token.ThrowIfCancellationRequested();
                string line = value.Trim();
                if (line.Length == 0) return;
                if (Text.Length != 0) Text.Append('\n');
                if (line.Length > MaxText - Text.Length) throw new LimitExceeded();
                Text.Append(line);
            }

            // A labelled row stays intelligible when only a few lines are selected for review.
            private static readonly Regex TaskHeading = new Regex(
                @"^(任务(名称|内容|描述)?|待办(事项)?|事项|工作内容|工作事项|具体任务|行动项|task|todo)$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            private static Dictionary<int, string> Cells(IEnumerable<string> values)
            {
                var cells = new Dictionary<int, string>();
                int column = 0;
                foreach (var value in values)
                {
                    column++;
                    if (!string.IsNullOrWhiteSpace(value)) cells.Add(column, value.Trim());
                }
                return cells;
            }

            private static string OneLine(string value) => value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');

            private static string Row(Dictionary<int, string> cells, ref Dictionary<int, string> headers)
            {
                if (cells.Count == 0) return "";
                if (cells.Values.All(v => v.Length <= 32) && cells.Values.Any(v => TaskHeading.IsMatch(v)))
                {
                    headers = cells;
                    return "";
                }
                var row = new StringBuilder();
                foreach (var cell in cells.OrderBy(c => c.Key))
                {
                    if (row.Length > 0) row.Append(headers == null ? "\t" : "，");
                    if (headers != null && headers.TryGetValue(cell.Key, out string key)) row.Append(OneLine(key)).Append('：');
                    if (cell.Value.Length > MaxText - row.Length) throw new LimitExceeded();
                    row.Append(OneLine(cell.Value));
                }
                return row.ToString();
            }

            private XNamespace w;
            private readonly HashSet<string> hiddenStyles = new HashSet<string>();

            private bool Hidden(XElement props)
            {
                if (props == null) return false;
                return props.Elements().Any(e =>
                    ((e.Name == w + "vanish" || e.Name == w + "webHidden" || e.Name == w + "specVanish" || e.Name == w + "hidden") &&
                        !Off((string)e.Attribute(w + "val"))) ||
                    ((e.Name == w + "rStyle" || e.Name == w + "pStyle") && hiddenStyles.Contains((string)e.Attribute(w + "val"))));
            }

            internal void Word()
            {
                var document = Part("word/document.xml");
                w = document.Name.Namespace;
                var body = document.Element(w + "body");
                if (body == null) throw new InvalidDataException();
                var styles = Part("word/styles.xml", true);
                if (styles != null)
                {
                    var named = styles.Elements(w + "style").Where(s => s.Attribute(w + "styleId") != null);
                    var children = named.ToLookup(s => (string)s.Element(w + "basedOn")?.Attribute(w + "val"));
                    var queue = new Queue<XElement>(named.Where(s => Hidden(s.Element(w + "rPr"))));
                    while (queue.Count > 0)
                    {
                        string id = (string)queue.Dequeue().Attribute(w + "styleId");
                        if (!hiddenStyles.Add(id)) continue;
                        foreach (var child in children[id]) queue.Enqueue(child);
                    }
                }
                foreach (var line in WordLines(body)) Line(line);
            }

            // Allow only displayed runs and known content wrappers, excluding w:del,
            // moveFrom, field instructions, drawings, embedded objects and fallback copies.
            private IEnumerable<string> WordLines(XElement parent)
            {
                foreach (var e in parent.Elements())
                {
                    token.ThrowIfCancellationRequested();
                    if (e.Name == w + "p")
                    {
                        var props = e.Element(w + "pPr");
                        if (!Hidden(props) && !Hidden(props?.Element(w + "rPr"))) yield return string.Concat(WordRuns(e));
                    }
                    else if (e.Name == w + "tbl")
                    {
                        Dictionary<int, string> headers = null;
                        foreach (var tr in e.Elements(w + "tr"))
                        {
                            var props = tr.Element(w + "trPr");
                            if (props?.Element(w + "del") != null || Hidden(props)) continue;
                            var cells = Cells(tr.Elements(w + "tc").Select(tc =>
                                tc.Element(w + "tcPr")?.Element(w + "cellDel") == null ? string.Join(" ", WordLines(tc)) : ""));
                            yield return Row(cells, ref headers);
                        }
                    }
                    else if (Wrapper(e))
                        foreach (var line in WordLines(e)) yield return line;
                }
            }

            private bool Wrapper(XElement e) => e.Name == w + "sdt" || e.Name == w + "sdtContent" ||
                e.Name == w + "ins" || e.Name == w + "moveTo" || e.Name == w + "customXml";

            private IEnumerable<string> WordRuns(XElement parent)
            {
                foreach (var e in parent.Elements())
                {
                    if (e.Name == w + "r" && !Hidden(e.Element(w + "rPr")))
                    {
                        foreach (var item in e.Elements())
                        {
                            if (item.Name == w + "t") yield return item.Value;
                            else if (item.Name == w + "tab") yield return "\t";
                            else if (item.Name == w + "br" || item.Name == w + "cr") yield return "\n";
                        }
                    }
                    else if (Wrapper(e) || e.Name == w + "hyperlink" || e.Name == w + "fldSimple" || e.Name == w + "smartTag")
                        foreach (var text in WordRuns(e)) yield return text;
                }
            }

            internal void Slides()
            {
                var presentation = Part("ppt/presentation.xml");
                XNamespace p = presentation.Name.Namespace;
                XNamespace a = p.NamespaceName.StartsWith("http://purl.oclc.org/", StringComparison.Ordinal)
                    ? "http://purl.oclc.org/ooxml/drawingml/main" : "http://schemas.openxmlformats.org/drawingml/2006/main";
                var ids = presentation.Element(p + "sldIdLst");
                if (ids == null) throw new InvalidDataException();
                foreach (var slide in Parts("ppt/", "presentation.xml", "slides", ids.Elements(p + "sldId")))
                {
                    if (Off((string)slide.Attribute("show"))) continue;
                    var tree = slide.Element(p + "cSld")?.Element(p + "spTree");
                    if (tree != null) Shapes(tree, p, a);
                }
            }

            private static IEnumerable<string> Paragraphs(XElement body, XNamespace a)
            {
                if (body == null) yield break;
                foreach (var para in body.Elements(a + "p"))
                    yield return string.Concat(para.Elements().Select(e => e.Name == a + "br" ? "\n" :
                        e.Name == a + "r" || e.Name == a + "fld" ? (string)e.Element(a + "t") : ""));
            }

            private void Shapes(XElement tree, XNamespace p, XNamespace a)
            {
                foreach (var shape in tree.Elements())
                {
                    if (shape.Elements().Elements(p + "cNvPr").Any(n => On((string)n.Attribute("hidden")))) continue;
                    if (shape.Name == p + "grpSp") Shapes(shape, p, a);
                    if (shape.Name == p + "sp")
                        foreach (var text in Paragraphs(shape.Element(p + "txBody"), a)) Line(text);
                    if (shape.Name != p + "graphicFrame") continue;
                    var table = shape.Element(a + "graphic")?.Element(a + "graphicData")?.Element(a + "tbl");
                    if (table == null) continue;
                    Dictionary<int, string> headers = null;
                    foreach (var tr in table.Elements(a + "tr"))
                    {
                        var cells = Cells(tr.Elements(a + "tc").Select(tc =>
                            string.Join(" ", Paragraphs(tc.Element(a + "txBody"), a))));
                        Line(Row(cells, ref headers));
                    }
                }
            }

            private readonly List<string> shared = new List<string>();
            private readonly List<int> formats = new List<int>();
            private readonly HashSet<int> dateFormats = new HashSet<int>();
            private readonly HashSet<int> hiddenFormats = new HashSet<int>();
            private bool date1904;
            private XNamespace x;

            internal void Workbook()
            {
                var book = Part("xl/workbook.xml");
                x = book.Name.Namespace;
                var sheets = book.Element(x + "sheets");
                if (sheets == null) throw new InvalidDataException();
                date1904 = On((string)book.Element(x + "workbookPr")?.Attribute("date1904"));
                var strings = Part("xl/sharedStrings.xml", true);
                if (strings != null)
                    foreach (var item in strings.Elements(x + "si")) shared.Add(RichText(item));

                var styles = Part("xl/styles.xml", true);
                if (styles != null)
                {
                    foreach (var fmt in styles.Elements(x + "numFmts").Elements(x + "numFmt"))
                    {
                        int id = (int)fmt.Attribute("numFmtId");
                        string code = (string)fmt.Attribute("formatCode") ?? "";
                        if (code.Length > 512) throw new LimitExceeded();
                        var plain = Regex.Replace(code, @"""[^""]*""|\[[^\]]*\]|\\.", "");
                        if (Regex.IsMatch(plain, "[yYdDhH]")) dateFormats.Add(id);
                        if (plain.Trim() == ";;;") hiddenFormats.Add(id);
                    }
                    foreach (var xf in styles.Elements(x + "cellXfs").Elements(x + "xf"))
                        formats.Add((int?)xf.Attribute("numFmtId") ?? 0);
                }

                foreach (var sheet in Parts("xl/", "workbook.xml", "worksheets", sheets.Elements(x + "sheet")))
                    Sheet(sheet);
            }

            private string RichText(XElement item)
            {
                if (item == null) return "";
                // Exclude supplementary phonetic guides (rPh).
                return string.Concat(item.Elements().Select(e => e.Name == x + "t" ? e.Value :
                    e.Name == x + "r" ? (string)e.Element(x + "t") : "")).Trim();
            }

            private static int Column(string address, int previous)
            {
                if (string.IsNullOrEmpty(address)) return previous + 1;
                int column = 0;
                foreach (char c in address)
                {
                    if (c < 'A' || c > 'Z') break;
                    column = column * 26 + c - 'A' + 1;
                    if (column > 16384) throw new InvalidDataException();
                }
                return column;
            }

            private void Sheet(XElement sheet)
            {
                // Mark column ranges in linear time, including overlapping hidden groups.
                int[] hidden = new int[16386];
                foreach (var col in sheet.Elements(x + "cols").Elements(x + "col"))
                {
                    if (!On((string)col.Attribute("hidden")) && (double?)col.Attribute("width") != 0) continue;
                    int first = (int)col.Attribute("min"), last = (int)col.Attribute("max");
                    if (first < 1 || last > 16384 || first > last) throw new InvalidDataException();
                    hidden[first]++;
                    hidden[last + 1]--;
                }
                for (int i = 1; i < hidden.Length; ++i) hidden[i] += hidden[i - 1];

                var zeroHeight = On((string)sheet.Element(x + "sheetFormatPr")?.Attribute("zeroHeight"));
                Dictionary<int, string> headers = null;
                foreach (var row in sheet.Elements(x + "sheetData").Elements(x + "row"))
                {
                    token.ThrowIfCancellationRequested();
                    var invisible = (string)row.Attribute("hidden");
                    var height = (double?)row.Attribute("ht");
                    if (On(invisible) || height == 0 || (zeroHeight && height == null && !Off(invisible))) continue;
                    var cells = new Dictionary<int, string>();
                    int col = 0;
                    foreach (var cell in row.Elements(x + "c"))
                    {
                        col = Column((string)cell.Attribute("r"), col);
                        if (col < 1 || col > 16384) throw new InvalidDataException();
                        if (hidden[col] != 0) continue;
                        var value = Cell(cell);
                        if (value.Length > 0) cells.Add(col, value);
                    }
                    Line(Row(cells, ref headers));
                }
            }

            private string Cell(XElement cell)
            {
                int style = (int?)cell.Attribute("s") ?? 0;
                int fmt = style >= 0 && style < formats.Count ? formats[style] : 0;
                if (hiddenFormats.Contains(fmt)) return "";
                var value = ((string)cell.Element(x + "v") ?? "").Trim();
                switch ((string)cell.Attribute("t"))
                {
                    case "s": return int.TryParse(value, out int index) && index >= 0 && index < shared.Count ? shared[index] : "";
                    case "inlineStr": return RichText(cell.Element(x + "is"));
                    case "e": return "";
                    case "b": return On(value) ? "TRUE" : "FALSE";
                    case "d": return value.Replace('T', ' ');
                    case null: case "n": break;
                    default: return value;
                }
                bool date = (fmt >= 14 && fmt <= 22) || (fmt >= 27 && fmt <= 36) ||
                    (fmt >= 45 && fmt <= 47) || (fmt >= 50 && fmt <= 58) || dateFormats.Contains(fmt);
                if (!date || !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double days) ||
                    !(days >= 0 && days < 2957000)) return value;
                // Excel's 1900 calendar includes a fictitious leap day. 1904 workbooks use a different epoch.
                if (!date1904 && days >= 60 && days < 61) return "1900-02-29";
                var stamp = DateTime.FromOADate(days + (date1904 ? 1462 : days < 60 ? 1 : 0));
                string pattern = (fmt >= 18 && fmt <= 21) || (fmt >= 45 && fmt <= 47) || (days < 1 && days > 0)
                    ? "HH:mm" : stamp.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm";
                return stamp.ToString(pattern, CultureInfo.InvariantCulture);
            }
        }
    }
}
