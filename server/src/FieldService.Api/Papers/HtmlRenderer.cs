using System.Text;

namespace FieldService.Api.Papers;

public static class HtmlRenderer
{
    private static string E(string? s) => (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;");
    private static string Css(string s) => new(s.Where(c => c is not ('\\' or '"' or '\n' or '<' or '>')).ToArray());
    private static bool Num(Col c) => c is Col.Number or Col.Money or Col.Percent;

    private const string Style = @"
* { box-sizing: border-box; }
html { background: #fff; color: #000; }
body { margin: 0; font: 12pt/1.35 'Times New Roman', Tinos, 'Liberation Serif', serif; overflow-wrap: anywhere; }
.org { border-bottom: 1px solid #000; padding-bottom: 2mm; } .org b { font-size: 13pt; }
h1 { font-size: 16pt; text-align: center; margin: 7mm 0 1mm; } .code { text-align: center; margin: 0 0 4mm; }
.banner { border: 1.5px solid #000; font-weight: bold; text-align: center; padding: 1.5mm; margin: 0 0 4mm; }
h2 { font-size: 12pt; margin: 5mm 0 1.5mm; break-after: avoid; }
p { margin: 0 0 2mm; white-space: pre-wrap; orphans: 3; widows: 3; }
dl { display: grid; grid-template-columns: 46mm 1fr; margin: 0; gap: 1mm 3mm; } dt, dd { margin: 0; } dt::after { content: ':'; }
.keep { break-after: avoid; break-inside: avoid; }
table { width: 100%; border-collapse: collapse; table-layout: fixed; font-size: 11pt; }
thead { display: table-header-group; } tr { break-inside: avoid; }
th, td { border: 1px solid #000; padding: 1mm 1.5mm; vertical-align: top; text-align: left; } th { font-weight: bold; }
.n { text-align: right; font-variant-numeric: tabular-nums; }
.totals { width: 62%; margin: 2mm 0 2mm auto; break-inside: avoid; } .totals td { border: 0; border-bottom: 1px solid #000; } .totals tr:last-child td { font-weight: bold; }
.signs { display: flex; gap: 8mm; margin-top: 8mm; break-inside: avoid; } .signs > div { flex: 1; text-align: center; }
.signs svg { display: block; width: 55mm; height: 22mm; margin: 1mm auto; } .signs .gap { height: 24mm; } .signs small { display: block; font-size: 9pt; }
.photos { display: grid; grid-template-columns: 1fr 1fr; gap: 4mm; } figure { margin: 0; break-inside: avoid; }
figure img { display: block; width: 100%; height: 75mm; object-fit: contain; border: 1px solid #000; } figcaption { font-size: 10pt; }
.gray img { filter: grayscale(1); }
.hash { font-size: 8.5pt; margin-top: 4mm; }
@media screen { body { width: 210mm; min-height: 297mm; padding: 20mm; margin: 0 auto; } }
";

    public static string Render(Paper p, bool gray)
    {
        var b = new StringBuilder();
        const string footFont = "font: 9pt 'Times New Roman', Tinos, 'Liberation Serif', serif;";
        b.Append("<!DOCTYPE html><html lang=\"vi\"><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; img-src data:\"><title>")
            .Append(E($"{p.Title} {p.Code} v{p.Version}")).Append("</title><style>")
            .Append("@page { size: A4 portrait; margin: 20mm; @bottom-left { content: \"")
            .Append(Css($"{p.Code} · phiên bản {p.Version} · phát hành {Vn.Time(p.IssuedAt)}")).Append("\"; ").Append(footFont)
            .Append(" } @bottom-right { content: \"Trang \" counter(page) \"/\" counter(pages); ").Append(footFont).Append(" } }")
            .Append(Style).Append("</style></head><body").Append(gray ? " class=\"gray\">" : ">");
        b.Append("<div class=\"org\"><b>").Append(E(p.OrgName)).Append("</b><br>").Append(E(p.OrgInfo)).Append("</div>");
        b.Append("<h1>").Append(E(p.Title)).Append("</h1><p class=\"code\">Số ").Append(E(p.Code)).Append(", phiên bản ").Append(E(p.Version)).Append("</p>");
        if (p.Banner != null) b.Append("<div class=\"banner\">").Append(E(p.Banner)).Append("</div>");
        foreach (var x in p.Blocks) Write(b, x);
        if (p.Sha256 != null) b.Append("<p class=\"hash\">Mã băm nội dung chốt (SHA-256): ").Append(E(p.Sha256)).Append("</p>");
        return b.Append("</body></html>").ToString();
    }

    private static void Write(StringBuilder b, Block x)
    {
        switch (x)
        {
            case Heading h: b.Append("<h2>").Append(E(h.Text)).Append("</h2>"); break;
            case Para t: b.Append(t.KeepNext ? "<p class=\"keep\">" : "<p>").Append(t.Strong ? "<b>" : "").Append(E(t.Text)).Append(t.Strong ? "</b></p>" : "</p>"); break;
            case Fields f:
                b.Append("<dl>");
                foreach (var (l, v) in f.Items) if (v != null) b.Append("<dt>").Append(E(l)).Append("</dt><dd>").Append(E(Vn.Show(v))).Append("</dd>");
                b.Append("</dl>");
                break;
            case Grid g: WriteGrid(b, g); break;
            case Signatures s:
                b.Append("<div class=\"signs\">");
                foreach (var (role, name, path, note) in s.People)
                {
                    b.Append("<div><b>").Append(E(role)).Append("</b>");
                    if (path != null) b.Append("<svg viewBox=\"0 0 1000 400\"><path fill=\"none\" stroke=\"#000\" stroke-width=\"7\" stroke-linecap=\"round\" stroke-linejoin=\"round\" d=\"").Append(E(path)).Append("\"/></svg>");
                    else b.Append("<div class=\"gap\"></div>");
                    b.Append(E(name));
                    if (note != null) b.Append("<small>").Append(E(note)).Append("</small>");
                    b.Append("</div>");
                }
                b.Append("</div>");
                break;
            case Photos ph:
                b.Append("<div class=\"photos\">");
                foreach (var (mime, bytes, cap) in ph.Items)
                    b.Append("<figure><img alt=\"\" src=\"data:").Append(E(mime)).Append(";base64,").Append(Convert.ToBase64String(bytes)).Append("\"><figcaption>").Append(E(cap ?? "Ảnh hiện trường")).Append("</figcaption></figure>");
                b.Append("</div>");
                break;
        }
    }

    private static void WriteGrid(StringBuilder b, Grid g)
    {
        b.Append("<table><colgroup>");
        foreach (var c in g.Columns) b.Append("<col style=\"width:").Append(c.Width).Append("%\">");
        b.Append("</colgroup><thead><tr>");
        foreach (var c in g.Columns) b.Append(Num(c.Kind) ? "<th class=\"n\">" : "<th>").Append(E(c.Title)).Append("</th>");
        b.Append("</tr></thead><tbody>");
        if (g.Rows.Count == 0) b.Append("<tr><td colspan=\"").Append(g.Columns.Count).Append("\">Chưa có dữ liệu</td></tr>");
        foreach (var r in g.Rows)
        {
            b.Append("<tr>");
            for (var i = 0; i < r.Length; i++) b.Append(Num(g.Columns[i].Kind) ? "<td class=\"n\">" : "<td>").Append(E(Vn.Show(r[i], g.Columns[i].Kind))).Append("</td>");
            b.Append("</tr>");
        }
        b.Append("</tbody></table>");
        if (g.Totals == null) return;
        b.Append("<table class=\"totals\"><tbody>");
        foreach (var (l, v) in g.Totals) b.Append("<tr><td>").Append(E(l)).Append("</td><td class=\"n\">").Append(E(Vn.Show(v, Col.Money))).Append("</td></tr>");
        b.Append("</tbody></table>");
    }
}
