using System.Globalization;

namespace FieldService.Api.Papers;

public enum Col { Text, Number, Money, Percent, Date }
public abstract record Block;
public sealed record Heading(string Text) : Block;
public sealed record Para(string Text, bool Strong = false, bool KeepNext = false) : Block;
public sealed record Fields(IReadOnlyList<(string Label, object? Value)> Items) : Block;
public sealed record Grid(string Name, IReadOnlyList<(string Title, Col Kind, int Width)> Columns, IReadOnlyList<object?[]> Rows, IReadOnlyList<(string Label, object? Value)>? Totals = null) : Block;
public sealed record Signatures(IReadOnlyList<(string Role, string? Name, string? Path, string? Note)> People) : Block;
public sealed record Photos(IReadOnlyList<(string Mime, byte[] Bytes, string? Caption)> Items) : Block;

/// <summary>Một nguồn duy nhất cho xem trước, PDF, Word và Excel.</summary>
public sealed record Paper(string Kind, string Title, string Code, string Version, string? Banner, string OrgName, string OrgInfo, DateTimeOffset IssuedAt, IReadOnlyList<Block> Blocks, string? Sha256);

public static class Vn
{
    public static readonly CultureInfo Culture = Make();
    private static CultureInfo Make()
    {
        var c = (CultureInfo)CultureInfo.GetCultureInfo("vi-VN").Clone();
        c.NumberFormat.NumberGroupSeparator = "."; c.NumberFormat.NumberDecimalSeparator = ",";
        return CultureInfo.ReadOnly(c);
    }
    private static readonly TimeSpan Offset = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh").BaseUtcOffset;
    public static DateTime Local(DateTimeOffset t) => t.ToOffset(Offset).DateTime;
    public static string Time(DateTimeOffset t) => Local(t).ToString("HH:mm 'ngày' dd/MM/yyyy", CultureInfo.InvariantCulture);
    public static string Date(DateOnly d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    public static string Money(decimal d) => d.ToString("#,##0", Culture) + " đ";

    public static string Show(object? v, Col kind = Col.Text) => v switch
    {
        null => "",
        string s => s,
        decimal d when kind == Col.Money => d.ToString("#,##0", Culture),
        decimal d when kind == Col.Percent => d.ToString("0.##", Culture) + "%",
        decimal d => d.ToString("#,##0.####", Culture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        DateTimeOffset t => Time(t),
        DateOnly o => Date(o),
        _ => Convert.ToString(v, Culture) ?? "",
    };

    public static string Words(decimal amount)
    {
        var n = (long)amount;
        if (n == 0) return "Không đồng";
        string[] d = { "không", "một", "hai", "ba", "bốn", "năm", "sáu", "bảy", "tám", "chín" }, u = { "", " nghìn", " triệu", " tỷ", " nghìn tỷ", " triệu tỷ" };
        string Three(int x, bool full)
        {
            int a = x / 100, b = x / 10 % 10, c = x % 10; var p = new List<string>();
            if (a > 0 || full) p.Add(d[a] + " trăm");
            if (b > 1) p.Add(d[b] + " mươi"); else if (b == 1) p.Add("mười"); else if (c > 0 && (a > 0 || full)) p.Add("lẻ");
            if (c > 0) p.Add(c == 1 && b > 1 ? "mốt" : c == 5 && b > 0 ? "lăm" : c == 4 && b > 1 ? "tư" : d[c]);
            return string.Join(" ", p);
        }
        var groups = new List<int>(); for (var x = n; x > 0; x /= 1000) groups.Add((int)(x % 1000));
        var words = new List<string>();
        for (var i = groups.Count - 1; i >= 0; i--) if (groups[i] > 0) words.Add(Three(groups[i], i < groups.Count - 1) + u[i]);
        var s = string.Join(" ", words) + " đồng";
        return char.ToUpper(s[0], Culture) + s[1..];
    }
}
