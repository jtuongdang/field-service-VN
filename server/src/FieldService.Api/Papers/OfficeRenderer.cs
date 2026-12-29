using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FieldService.Api.Papers;

/// <summary>Vẽ nét ký (chỉ gồm đoạn thẳng, khung 1000×400) thành PNG đen trắng để chèn vào Word.</summary>
public static class SignaturePng
{
    private const int W = 1000, H = 400;

    public static byte[] Render(string path)
    {
        var px = new byte[W * H];
        Array.Fill(px, (byte)255);
        int cx = 0, cy = 0;
        var tokens = path.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < tokens.Length; i += 2)
        {
            var move = tokens[i][0] == 'M';
            var x = int.Parse(tokens[i][1..], CultureInfo.InvariantCulture); var y = int.Parse(tokens[i + 1], CultureInfo.InvariantCulture);
            if (!move) Line(px, cx, cy, x, y);
            cx = x; cy = y;
        }
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Optimal, true))
            for (var y = 0; y < H; y++) { z.WriteByte(0); z.Write(px, y * W, W); }
        using var o = new MemoryStream();
        o.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, W); BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), H); head[8] = 8;
        Chunk(o, "IHDR", head); Chunk(o, "IDAT", raw.ToArray()); Chunk(o, "IEND", Array.Empty<byte>());
        return o.ToArray();
    }

    private static void Line(byte[] px, int x0, int y0, int x1, int y1)
    {
        var steps = Math.Max(1, Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)));
        for (var s = 0; s <= steps; s++)
        {
            int x = x0 + (x1 - x0) * s / steps, y = y0 + (y1 - y0) * s / steps;
            for (var dy = -3; dy <= 3; dy++)
                for (var dx = -3; dx <= 3; dx++)
                    if (dx * dx + dy * dy <= 10 && x + dx is >= 0 and < W && y + dy is >= 0 and < H) px[(y + dy) * W + x + dx] = 0;
        }
    }

    private static void Chunk(Stream o, string type, byte[] data)
    {
        var buf = new byte[4 + data.Length];
        Encoding.ASCII.GetBytes(type, buf); data.CopyTo(buf, 4);
        var n = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(n, data.Length); o.Write(n); o.Write(buf);
        var crc = 0xFFFFFFFFu;
        foreach (var b in buf) { crc ^= b; for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1; }
        BinaryPrimitives.WriteUInt32BigEndian(n, crc ^ 0xFFFFFFFFu); o.Write(n);
    }
}

/// <summary>
/// Open XML SDK ghi quan hệ gốc bằng đường dẫn tuyệt đối. Cách này hợp chuẩn OPC nhưng bộ đọc văn bản của macOS không mở được, nên đổi sang tương đối.
/// </summary>
public static class Package
{
    public static byte[] Normalize(MemoryStream package)
    {
        using (var zip = new ZipArchive(package, ZipArchiveMode.Update, true))
        {
            var entry = zip.GetEntry("_rels/.rels")!;
            string xml;
            using (var r = new StreamReader(entry.Open())) xml = r.ReadToEnd();
            entry.Delete();
            using var w = new StreamWriter(zip.CreateEntry("_rels/.rels").Open(), new UTF8Encoding(false));
            w.Write(xml.Replace("Target=\"/", "Target=\"", StringComparison.Ordinal));
        }
        return package.ToArray();
    }
}

public static class DocxRenderer
{
    private const int TextWidth = 9638; // 170 mm tính bằng twip
    private const string CopyNote = "Bản Word dùng để chỉnh sửa. Bản đối chiếu là PDF cùng mã và phiên bản.";

    public static byte[] Render(Paper p)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            doc.PackageProperties.Title = $"{p.Title} {p.Code}";
            doc.PackageProperties.Creator = p.OrgName;
            doc.PackageProperties.Created = p.IssuedAt.UtcDateTime;
            var main = doc.AddMainDocumentPart();
            var styles = main.AddNewPart<StyleDefinitionsPart>();
            styles.Styles = BuildStyles();
            var body = new Body();
            main.Document = new Document(body);
            body.Append(P(p.OrgName, bold: true, size: 26), P(p.OrgInfo, border: true));
            body.Append(P(p.Title, bold: true, size: 32, align: JustificationValues.Center, before: 240, style: "Heading1"), P($"Số {p.Code}, phiên bản {p.Version}", align: JustificationValues.Center));
            if (p.Banner != null) body.Append(P(p.Banner, bold: true, align: JustificationValues.Center));
            uint pic = 1;
            foreach (var b in p.Blocks) Write(main, body, b, ref pic);
            if (p.Sha256 != null) body.Append(P($"Mã băm nội dung chốt (SHA-256): {p.Sha256}", size: 17, before: 200));
            body.Append(P(CopyNote, size: 18, before: 120));

            var foot = main.AddNewPart<FooterPart>();
            foot.Footer = new Footer(new Paragraph(
                new ParagraphProperties(new Tabs(new TabStop { Val = TabStopValues.Right, Position = TextWidth })),
                R($"{p.Code} · phiên bản {p.Version} · phát hành {Vn.Time(p.IssuedAt)}", false, 18),
                new Run(Props(false, 18), new TabChar(), new Text("Trang ") { Space = SpaceProcessingModeValues.Preserve }),
                Field(" PAGE "), R("/", false, 18), Field(" NUMPAGES ")));
            body.Append(new SectionProperties(
                new FooterReference { Type = HeaderFooterValues.Default, Id = main.GetIdOfPart(foot) },
                new PageSize { Width = 11906, Height = 16838 },
                new PageMargin { Top = 1134, Right = 1134, Bottom = 1134, Left = 1134, Header = 567, Footer = 567, Gutter = 0 }));
        }
        return Package.Normalize(ms);
    }

    private static SimpleField Field(string code) => new(new Run(Props(false, 18), new Text("1"))) { Instruction = code };

    private static Styles BuildStyles()
    {
        var fonts = new RunFonts { Ascii = "Times New Roman", HighAnsi = "Times New Roman", ComplexScript = "Times New Roman", EastAsia = "Times New Roman" };
        return new Styles(
            new DocDefaults(new RunPropertiesDefault(new RunPropertiesBaseStyle(fonts, new FontSize { Val = "24" }, new FontSizeComplexScript { Val = "24" }, new Languages { Val = "vi-VN" })),
                new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(new SpacingBetweenLines { After = "80", Line = "264", LineRule = LineSpacingRuleValues.Auto }))),
            new Style(new StyleName { Val = "Normal" }) { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true },
            new Style(new StyleName { Val = "heading 1" }, new BasedOn { Val = "Normal" }, new StyleParagraphProperties(new KeepNext(), new OutlineLevel { Val = 0 })) { Type = StyleValues.Paragraph, StyleId = "Heading1" },
            new Style(new StyleName { Val = "heading 2" }, new BasedOn { Val = "Normal" }, new StyleParagraphProperties(new KeepNext(), new SpacingBetweenLines { Before = "200", After = "80" }, new OutlineLevel { Val = 1 }), new StyleRunProperties(new Bold())) { Type = StyleValues.Paragraph, StyleId = "Heading2" });
    }

    private static RunProperties Props(bool bold, int size)
    {
        var r = new RunProperties();
        if (bold) r.Append(new Bold());
        if (size > 0) { r.Append(new FontSize { Val = size.ToString(CultureInfo.InvariantCulture) }); }
        return r;
    }

    private static Run R(string text, bool bold, int size)
    {
        var r = new Run(Props(bold, size));
        var parts = text.Split('\n');
        for (var i = 0; i < parts.Length; i++) { if (i > 0) r.Append(new Break()); r.Append(new Text(parts[i]) { Space = SpaceProcessingModeValues.Preserve }); }
        return r;
    }

    private static Paragraph P(string? text, bool bold = false, int size = 0, JustificationValues? align = null, int before = 0, string? style = null, bool border = false, bool keep = false)
    {
        var pp = new ParagraphProperties();
        if (style != null) pp.Append(new ParagraphStyleId { Val = style });
        if (keep) pp.Append(new KeepNext());
        if (border) pp.Append(new ParagraphBorders(new BottomBorder { Val = BorderValues.Single, Size = 6, Space = 4, Color = "000000" }));
        if (before > 0) pp.Append(new SpacingBetweenLines { Before = before.ToString(CultureInfo.InvariantCulture) });
        if (align != null) pp.Append(new Justification { Val = align });
        return new Paragraph(pp, R(text ?? "", bold, size));
    }

    private static TableCell Cell(int width, params OpenXmlElement[] content)
    {
        var c = new TableCell(new TableCellProperties(new TableCellWidth { Type = TableWidthUnitValues.Dxa, Width = width.ToString(CultureInfo.InvariantCulture) }));
        c.Append(content);
        return c;
    }

    private static Table NewTable(bool borders, IEnumerable<int> widths)
    {
        var tp = new TableProperties(new TableWidth { Type = TableWidthUnitValues.Dxa, Width = TextWidth.ToString(CultureInfo.InvariantCulture) });
        if (borders)
            tp.Append(new TableBorders(new TopBorder { Val = BorderValues.Single, Size = 4 }, new LeftBorder { Val = BorderValues.Single, Size = 4 }, new BottomBorder { Val = BorderValues.Single, Size = 4 },
                new RightBorder { Val = BorderValues.Single, Size = 4 }, new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4 }, new InsideVerticalBorder { Val = BorderValues.Single, Size = 4 }));
        tp.Append(new TableLayout { Type = TableLayoutValues.Fixed });
        return new Table(tp, new TableGrid(widths.Select(w => new GridColumn { Width = w.ToString(CultureInfo.InvariantCulture) })));
    }

    private static void Write(MainDocumentPart main, Body body, Block b, ref uint pic)
    {
        switch (b)
        {
            case Heading h: body.Append(P(h.Text, style: "Heading2")); break;
            case Para t: body.Append(P(t.Text, t.Strong, keep: t.KeepNext)); break;
            case Fields f:
                var ft = NewTable(false, new[] { 2700, TextWidth - 2700 });
                foreach (var (l, v) in f.Items) if (v != null) ft.Append(new TableRow(new TableRowProperties(new CantSplit()), Cell(2700, P(l + ":")), Cell(TextWidth - 2700, P(Vn.Show(v)))));
                body.Append(ft);
                break;
            case Grid g:
                var widths = g.Columns.Select(c => TextWidth * c.Width / 100).ToArray();
                var gt = NewTable(true, widths);
                gt.Append(new TableRow(new List<OpenXmlElement> { new TableRowProperties(new CantSplit(), new TableHeader()) }.Concat(g.Columns.Select((c, i) => (OpenXmlElement)Cell(widths[i], P(c.Title, true, 22, Align(c.Kind)))))));
                foreach (var r in g.Rows)
                    gt.Append(new TableRow(new List<OpenXmlElement> { new TableRowProperties(new CantSplit()) }.Concat(r.Select((v, i) => (OpenXmlElement)Cell(widths[i], P(Vn.Show(v, g.Columns[i].Kind), false, 22, Align(g.Columns[i].Kind)))))));
                body.Append(gt);
                if (g.Totals != null)
                    for (var i = 0; i < g.Totals.Count; i++)
                        body.Append(P($"{g.Totals[i].Label}: {Vn.Show(g.Totals[i].Value, Col.Money)} đ", i == g.Totals.Count - 1, 0, JustificationValues.Right, i == 0 ? 120 : 0));
                break;
            case Signatures s:
                var w = TextWidth / s.People.Count;
                var row = new TableRow(new TableRowProperties(new CantSplit()));
                foreach (var (role, name, path, note) in s.People)
                {
                    var cell = Cell(w, P(role, true, 0, JustificationValues.Center, 240));
                    if (path != null) cell.Append(new Paragraph(new ParagraphProperties(new Justification { Val = JustificationValues.Center }), Image(main, "image/png", SignaturePng.Render(path), 1980000, 792000, pic++, "Nét ký xác nhận")));
                    else cell.Append(P(null, before: 900));
                    cell.Append(P(name, false, 0, JustificationValues.Center));
                    if (note != null) cell.Append(P(note, false, 18, JustificationValues.Center));
                    row.Append(cell);
                }
                var st = NewTable(false, s.People.Select(_ => w));
                st.Append(row);
                body.Append(st);
                break;
            case Photos ph:
                foreach (var (mime, bytes, cap) in ph.Items)
                {
                    var (_, iw, ih, _) = Media.Sniffer.Inspect(bytes);
                    const long maxW = 5400000, maxH = 4000000;
                    var scale = Math.Min((double)maxW / Math.Max(1, iw), (double)maxH / Math.Max(1, ih));
                    body.Append(new Paragraph(new ParagraphProperties(new KeepNext()), Image(main, mime, bytes, (long)(iw * scale), (long)(ih * scale), pic++, cap ?? "Ảnh hiện trường")));
                    body.Append(P(cap ?? "Ảnh hiện trường", false, 20));
                }
                break;
        }
    }

    private static JustificationValues? Align(Col c) => c is Col.Number or Col.Money or Col.Percent ? JustificationValues.Right : null;

    private static Run Image(MainDocumentPart main, string mime, byte[] bytes, long cx, long cy, uint id, string alt)
    {
        var part = main.AddImagePart(mime == "image/png" ? ImagePartType.Png : ImagePartType.Jpeg);
        using (var s = new MemoryStream(bytes)) part.FeedData(s);
        return new Run(new Drawing(new DW.Inline(
            new DW.Extent { Cx = cx, Cy = cy }, new DW.DocProperties { Id = id, Name = "Anh" + id, Description = alt },
            new A.Graphic(new A.GraphicData(new PIC.Picture(
                new PIC.NonVisualPictureProperties(new PIC.NonVisualDrawingProperties { Id = id, Name = "Anh" + id }, new PIC.NonVisualPictureDrawingProperties()),
                new PIC.BlipFill(new A.Blip { Embed = main.GetIdOfPart(part) }, new A.Stretch(new A.FillRectangle())),
                new PIC.ShapeProperties(new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = cx, Cy = cy }), new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
            { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
        { DistanceFromTop = 0, DistanceFromBottom = 0, DistanceFromLeft = 0, DistanceFromRight = 0 }));
    }
}

public static class XlsxRenderer
{
    private const uint Plain = 0, Bold = 1, Money = 2, Number = 3, Percent = 4, DateTimeFmt = 5, DateFmt = 6, TextFmt = 7;

    public static byte[] Render(Paper p)
    {
        using var ms = new MemoryStream();
        using (var doc = SpreadsheetDocument.Create(ms, SpreadsheetDocumentType.Workbook))
        {
            doc.PackageProperties.Title = $"{p.Title} {p.Code}";
            var wb = doc.AddWorkbookPart();
            wb.AddNewPart<WorkbookStylesPart>().Stylesheet = Styles();
            var sheets = new S.Sheets();
            var info = new List<S.Row>
            {
                Row(1, (p.Title, Bold)), Row(2, (p.Banner ?? "Bảng đối chiếu, không thay cho tài liệu đã xác nhận", Bold)),
                Row(3, ("Mã", Bold), (p.Code, TextFmt)), Row(4, ("Phiên bản", Bold), (p.Version, TextFmt)), Row(5, ("Phát hành", Bold), (p.IssuedAt, DateTimeFmt)), Row(6, ("Đơn vị", Bold), (p.OrgName, TextFmt)),
            };
            foreach (var (l, v) in p.Blocks.OfType<Fields>().SelectMany(f => f.Items).Where(i => i.Value != null)) info.Add(Row((uint)info.Count + 1, (l, Bold), (v, Style(v, Col.Text))));
            Sheet(wb, sheets, "Thông tin", info, new[] { 30, 70 }, 0);
            foreach (var g in p.Blocks.OfType<Grid>())
            {
                var rows = new List<S.Row> { Row(1, g.Columns.Select(c => ((object?)c.Title, Bold)).ToArray()) };
                foreach (var r in g.Rows) rows.Add(Row((uint)rows.Count + 1, r.Select((v, i) => (v, Style(v, g.Columns[i].Kind))).ToArray()));
                foreach (var (l, v) in g.Totals ?? Array.Empty<(string, object?)>())
                {
                    var cells = new (object?, uint)[g.Columns.Count];
                    cells[^2] = (l, Bold); cells[^1] = (v, Money);
                    rows.Add(Row((uint)rows.Count + 1, cells));
                }
                Sheet(wb, sheets, g.Name, rows, g.Columns.Select(c => Math.Max(12, c.Width)).ToArray(), 1);
            }
            wb.Workbook = new S.Workbook(sheets);
        }
        return Package.Normalize(ms);
    }

    private static uint Style(object? v, Col k) => v switch
    {
        decimal when k == Col.Money => Money,
        decimal when k == Col.Percent => Percent,
        decimal => Number,
        DateTimeOffset => DateTimeFmt,
        DateOnly => DateFmt,
        _ => TextFmt,
    };

    private static void Sheet(WorkbookPart wb, S.Sheets sheets, string name, List<S.Row> rows, int[] widths, int frozen)
    {
        var part = wb.AddNewPart<WorksheetPart>();
        var ws = new S.Worksheet();
        if (frozen > 0) ws.Append(new S.SheetViews(new S.SheetView(new S.Pane { VerticalSplit = frozen, TopLeftCell = "A2", ActivePane = S.PaneValues.BottomLeft, State = S.PaneStateValues.Frozen }) { WorkbookViewId = 0 }));
        ws.Append(new S.Columns(widths.Select((w, i) => new S.Column { Min = (uint)i + 1, Max = (uint)i + 1, Width = w, CustomWidth = true })));
        ws.Append(new S.SheetData(rows));
        ws.Append(new S.PageSetup { PaperSize = 9, Orientation = S.OrientationValues.Landscape, FitToWidth = 1, FitToHeight = 0 });
        part.Worksheet = ws;
        sheets.Append(new S.Sheet { Id = wb.GetIdOfPart(part), SheetId = (uint)sheets.Count() + 1, Name = name });
    }

    private static S.Row Row(uint n, params (object? Value, uint Style)[] cells)
    {
        var row = new S.Row { RowIndex = n };
        for (var i = 0; i < cells.Length; i++)
        {
            var (v, style) = cells[i];
            var c = new S.Cell { CellReference = $"{(char)('A' + i)}{n}", StyleIndex = style };
            switch (v)
            {
                case null: continue;
                case decimal d: c.DataType = S.CellValues.Number; c.CellValue = new S.CellValue(d.ToString(CultureInfo.InvariantCulture)); break;
                case DateTimeOffset t: c.DataType = S.CellValues.Number; c.CellValue = new S.CellValue(Vn.Local(t).ToOADate().ToString("0.##########", CultureInfo.InvariantCulture)); break;
                case DateOnly o: c.DataType = S.CellValues.Number; c.CellValue = new S.CellValue(o.ToDateTime(TimeOnly.MinValue).ToOADate().ToString(CultureInfo.InvariantCulture)); break;
                default:
                    // Chuỗi luôn ghi dạng inlineStr, không bao giờ thành phần tử <f>. Kiểu ô có quotePrefix để Excel giữ là văn bản khi sửa.
                    c.DataType = S.CellValues.InlineString;
                    c.InlineString = new S.InlineString(new S.Text(Vn.Show(v)) { Space = SpaceProcessingModeValues.Preserve });
                    break;
            }
            row.Append(c);
        }
        return row;
    }

    private static S.Stylesheet Styles()
    {
        S.CellFormat F(uint fmt, uint font = 0, bool wrap = false, bool quote = false)
        {
            var f = new S.CellFormat { NumberFormatId = fmt, FontId = font, FillId = 0, BorderId = 0, FormatId = 0, ApplyNumberFormat = true, ApplyFont = true, QuotePrefix = quote };
            if (wrap) { f.ApplyAlignment = true; f.Append(new S.Alignment { WrapText = true, Vertical = S.VerticalAlignmentValues.Top }); }
            return f;
        }
        return new S.Stylesheet(
            new S.NumberingFormats(new S.NumberingFormat { NumberFormatId = 164, FormatCode = "dd/mm/yyyy hh:mm" }, new S.NumberingFormat { NumberFormatId = 165, FormatCode = "dd/mm/yyyy" },
                new S.NumberingFormat { NumberFormatId = 166, FormatCode = "0.##\"%\"" }, new S.NumberingFormat { NumberFormatId = 167, FormatCode = "#,##0.####" }),
            new S.Fonts(new S.Font(new S.FontSize { Val = 11 }, new S.FontName { Val = "Times New Roman" }), new S.Font(new S.Bold(), new S.FontSize { Val = 11 }, new S.FontName { Val = "Times New Roman" })),
            new S.Fills(new S.Fill(new S.PatternFill { PatternType = S.PatternValues.None }), new S.Fill(new S.PatternFill { PatternType = S.PatternValues.Gray125 })),
            new S.Borders(new S.Border(new S.LeftBorder(), new S.RightBorder(), new S.TopBorder(), new S.BottomBorder(), new S.DiagonalBorder())),
            new S.CellStyleFormats(new S.CellFormat { NumberFormatId = 0, FontId = 0, FillId = 0, BorderId = 0 }),
            new S.CellFormats(F(0), F(0, 1, true, true), F(3), F(167), F(166), F(164), F(165), F(49, 0, true, true)),
            new S.CellStyles(new S.CellStyle { Name = "Normal", FormatId = 0, BuiltinId = 0 }));
    }
}
