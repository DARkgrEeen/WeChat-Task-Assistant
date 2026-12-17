using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace WeChatTaskAssistant
{
    internal static class OfficeTextTests
    {
        private const string WordOpen = "<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body>";
        private const string WordClose = "</w:body></w:document>";
        private const string Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string P = "http://schemas.openxmlformats.org/presentationml/2006/main";
        private const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";
        private const string X = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        private static byte[] Package(params string[] parts)
        {
            using (var buffer = new MemoryStream())
            {
                using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
                    for (int i = 0; i < parts.Length; i += 2)
                        using (var writer = new StreamWriter(archive.CreateEntry(parts[i]).Open(), new UTF8Encoding(false)))
                            writer.Write(parts[i + 1]);
                return buffer.ToArray();
            }
        }

        private static void Expect(string extension, string expected, params string[] parts)
        {
            string actual = OfficeText.Read(Package(parts), extension, CancellationToken.None);
            if (actual != expected) throw new InvalidOperationException("OfficeText " + extension + " unexpected: " + actual);
        }

        private static void Reject(byte[] input)
        {
            try { OfficeText.Read(input, ".docx", CancellationToken.None); }
            catch (InvalidOperationException e)
            {
                if (e.InnerException != null || e.Message.Contains("private-input")) throw;
                return;
            }
            throw new InvalidOperationException("OfficeText accepted invalid document");
        }

        private static void Word()
        {
            Expect(".docx", "请核对报价\n发送合同\t明天\n任务：核对库存，负责人：小王",
                "word/document.xml", WordOpen +
                "<w:p><w:r><w:t>请核</w:t><w:instrText>field</w:instrText></w:r>" +
                "<w:hyperlink><w:r><w:t>对报价</w:t></w:r></w:hyperlink>" +
                "<w:del><w:r><w:t>deleted</w:t></w:r></w:del><w:moveFrom><w:r><w:t>old</w:t></w:r></w:moveFrom>" +
                "<w:r><w:rPr><w:vanish/></w:rPr><w:t>hidden</w:t></w:r>" +
                "<w:r><w:rPr><w:rStyle w:val='Derived'/></w:rPr><w:t>hidden style</w:t></w:r>" +
                "<w:r><w:object><w:t>embedded</w:t></w:object></w:r></w:p>" +
                "<w:sdt><w:sdtContent><w:p><w:ins><w:r><w:t>发送合同</w:t><w:tab/><w:t>明天</w:t></w:r></w:ins></w:p></w:sdtContent></w:sdt>" +
                "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>任务</w:t></w:r></w:p></w:tc>" +
                "<w:tc><w:p><w:r><w:t>负责人</w:t></w:r></w:p></w:tc></w:tr>" +
                "<w:tr><w:trPr><w:del/></w:trPr><w:tc><w:p><w:r><w:t>deleted</w:t></w:r></w:p></w:tc></w:tr>" +
                "<w:tr><w:tc><w:p><w:r><w:t>核对库存</w:t></w:r></w:p></w:tc>" +
                "<w:tc><w:p><w:r><w:t>小王</w:t></w:r></w:p></w:tc></w:tr></w:tbl>" + WordClose,
                "word/styles.xml", "<w:styles xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'>" +
                "<w:style w:styleId='Derived'><w:basedOn w:val='Base'/></w:style>" +
                "<w:style w:styleId='Base'><w:rPr><w:vanish/></w:rPr></w:style></w:styles>",
                "word/header1.xml", "ignored", "word/embeddings/oleObject1.bin", "ignored");
        }

        private static void Slides()
        {
            string start = $"<p:sld xmlns:p='{P}' xmlns:a='{A}'";
            string close = "</p:spTree></p:cSld></p:sld>";
            Expect(".pptx", "预定会议室\n发邀请",
                "ppt/presentation.xml", $"<p:presentation xmlns:p='{P}' xmlns:r='{Relationships}'><p:sldIdLst>" +
                "<p:sldId id='101' r:id='second'/><p:sldId id='102' r:id='external'/>" +
                "<p:sldId id='103' r:id='first'/><p:sldId id='104' r:id='third'/></p:sldIdLst></p:presentation>",
                "ppt/_rels/presentation.xml.rels", "<Relationships>" +
                "<Relationship Id='first' Target='/ppt/slides/slide1.xml'/>" +
                "<Relationship Id='second' Target='slides/slide2.xml'/>" +
                "<Relationship Id='third' Target='slides/slide3.xml'/>" +
                "<Relationship Id='external' Target='slides/ignored.xml' TargetMode='External'/></Relationships>",
                "ppt/slides/slide1.xml", start + "><p:cSld><p:spTree><p:graphicFrame><a:graphic><a:graphicData><a:tbl><a:tr>" +
                "<a:tc><a:txBody><a:p><a:r><a:t>发邀请</a:t></a:r></a:p></a:txBody></a:tc>" +
                "</a:tr></a:tbl></a:graphicData></a:graphic></p:graphicFrame>" + close,
                "ppt/slides/slide2.xml", start + "><p:cSld><p:spTree>" +
                "<p:grpSp><p:sp><p:txBody><a:p><a:r><a:t>预定</a:t></a:r><a:r><a:t>会议室</a:t></a:r></a:p></p:txBody></p:sp></p:grpSp>" +
                "<p:sp><p:nvSpPr><p:cNvPr hidden='1'/></p:nvSpPr><p:txBody><a:p><a:r><a:t>hidden</a:t></a:r></a:p></p:txBody></p:sp>" + close,
                "ppt/slides/slide3.xml", start + " show='0'><p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>hidden</a:t></a:r></a:p></p:txBody></p:sp>" + close,
                "ppt/slides/ignored.xml", "invalid", "ppt/notesSlides/notesSlide1.xml", "ignored");
        }

        private static void Workbook(bool date1904)
        {
            string date = (new DateTime(2026, 12, 19, 15, 0, 0).ToOADate() - (date1904 ? 1462 : 0)).ToString(CultureInfo.InvariantCulture);
            Expect(".xlsx", "任务：发送样品，截止日期：2026-12-19 15:00，负责人：小李\n截止日期：2026-12-19 15:00\n任务：确认 数量",
                "xl/workbook.xml", $"<workbook xmlns='{X}' xmlns:r='{Relationships}'><workbookPr date1904='{(date1904 ? 1 : 0)}'/>" +
                "<sheets><sheet r:id='h' state='veryHidden'/><sheet r:id='v'/></sheets></workbook>",
                "xl/_rels/workbook.xml.rels", "<Relationships><Relationship Id='h' Target='worksheets/sheet1.xml'/>" +
                "<Relationship Id='v' Target='/xl/worksheets/sheet2.xml'/></Relationships>",
                "xl/worksheets/sheet1.xml", "invalid",
                "xl/styles.xml", $"<styleSheet xmlns='{X}'><numFmts><numFmt numFmtId='167' formatCode='yyyy/mm/dd hh:mm'/></numFmts>" +
                "<cellXfs><xf/><xf numFmtId='167'/><xf numFmtId='22'/></cellXfs></styleSheet>",
                "xl/sharedStrings.xml", $"<sst xmlns='{X}'><si><t>任务</t></si><si><r><t>发送</t></r><r><t>样品</t></r><rPh><t>pinyin</t></rPh></si></sst>",
                "xl/worksheets/sheet2.xml", $"<worksheet xmlns='{X}'><cols><col min='2' max='3' hidden='true'/></cols><sheetData>" +
                "<row><c r='A1' t='s'><v>0</v></c><c r='D1' t='inlineStr'><is><t>截止日期</t></is></c><c t='str'><v>负责人</v></c></row>" +
                "<row hidden='1'><c t='str'><v>hidden</v></c></row>" +
                "<row><c t='s'><v>1</v></c><c t='str'><v>hidden</v></c>" +
                $"<c r='D3' s='1'><v>{date}</v></c><c t='str'><f>ignored</f><v>小李</v></c></row>" +
                $"<row><c r='D4' s='2'><v>{date}</v></c></row>" +
                "<row><c t='inlineStr'><is><t>确认&#10;数量</t></is></c></row></sheetData></worksheet>");
        }

        internal static void Run()
        {
            Word();
            Slides();
            Workbook(false);
            Workbook(true);
            Reject(new byte[] { 0, 1, 2 });
            Reject(Package("word/document.xml", "<!DOCTYPE x [<!ENTITY data 'private-input'>]>" + WordOpen + "&data;" + WordClose));
            Reject(Package("word/document.xml", WordOpen + "<w:p><w:r><w:t>" + new string('x', 200001) + "</w:t></w:r></w:p>" + WordClose));
            Reject(Package("word/document.xml", WordOpen + new string(' ', 8 * 1024 * 1024) + WordClose));
            try { OfficeText.Read(new byte[0], ".docx", new CancellationToken(true)); }
            catch (OperationCanceledException) { return; }
            throw new InvalidOperationException("OfficeText ignored cancellation");
        }
    }
}
