using System.Text.Json;

namespace FieldService.Api.Intake;

/// <summary>
/// Bộ kiểm JSON Schema 2020-12 tối giản, đủ các từ khóa dùng trong contracts/field-capture.schema.json.
/// Gặp từ khóa lạ thì báo lỗi ngay khi nạp để không bỏ sót ràng buộc.
/// </summary>
public sealed class SchemaCheck
{
    private static readonly HashSet<string> Known = new() { "$schema", "$defs", "title", "description", "type", "additionalProperties", "required", "properties", "const", "enum", "$ref", "oneOf", "items", "maxItems", "minLength", "maxLength", "minimum", "format" };
    private readonly JsonElement _root;

    public SchemaCheck(string schema)
    {
        _root = JsonDocument.Parse(schema).RootElement.Clone();
        Scan(_root);
    }

    public static string FieldCaptureText { get; } = ReadEmbedded();
    public static SchemaCheck FieldCapture { get; } = new(FieldCaptureText);
    private static string ReadEmbedded()
    {
        using var s = new StreamReader(typeof(SchemaCheck).Assembly.GetManifestResourceStream("field-capture.schema.json")!);
        return s.ReadToEnd();
    }

    private static void Scan(JsonElement s)
    {
        foreach (var p in s.EnumerateObject())
        {
            if (!Known.Contains(p.Name)) throw new NotSupportedException($"Từ khóa schema chưa hỗ trợ: {p.Name}");
            if (p.Name is "properties" or "$defs") foreach (var c in p.Value.EnumerateObject()) Scan(c.Value);
            else if (p.Name == "items") Scan(p.Value);
            else if (p.Name == "oneOf") foreach (var c in p.Value.EnumerateArray()) Scan(c);
        }
    }

    public List<string> Validate(JsonElement value)
    {
        var errors = new List<string>();
        Check(_root, value, "$", errors);
        return errors;
    }

    private void Check(JsonElement s, JsonElement v, string at, List<string> e)
    {
        if (s.TryGetProperty("$ref", out var r)) { Check(_root.GetProperty("$defs").GetProperty(r.GetString()!["#/$defs/".Length..]), v, at, e); return; }
        if (s.TryGetProperty("oneOf", out var one))
        {
            var branches = one.EnumerateArray().Select(b => { var l = new List<string>(); Check(b, v, at, l); return l; }).ToList();
            if (branches.Count(b => b.Count == 0) != 1) e.AddRange(branches.OrderByDescending(b => b.Count).First().DefaultIfEmpty($"{at}: không khớp đúng một dạng"));
        }
        if (s.TryGetProperty("const", out var k) && !Same(k, v)) e.Add($"{at}: giá trị phải là {k.GetRawText()}");
        if (s.TryGetProperty("enum", out var en) && !en.EnumerateArray().Any(x => Same(x, v))) e.Add($"{at}: giá trị không thuộc danh sách cho phép");
        if (s.TryGetProperty("type", out var ty) && !IsType(ty.GetString()!, v)) { e.Add($"{at}: sai kiểu, cần {ty.GetString()}"); return; }
        if (v.ValueKind == JsonValueKind.Object)
        {
            if (s.TryGetProperty("required", out var req)) foreach (var n in req.EnumerateArray()) if (!v.TryGetProperty(n.GetString()!, out _)) e.Add($"{at}: thiếu {n.GetString()}");
            if (s.TryGetProperty("properties", out var props))
                foreach (var p in v.EnumerateObject())
                {
                    if (props.TryGetProperty(p.Name, out var ps)) Check(ps, p.Value, $"{at}.{p.Name}", e);
                    else if (s.TryGetProperty("additionalProperties", out var ap) && ap.ValueKind == JsonValueKind.False) e.Add($"{at}: trường thừa {p.Name}");
                }
            if (v.EnumerateObject().GroupBy(p => p.Name).Any(g => g.Count() > 1)) e.Add($"{at}: khóa lặp");
        }
        if (v.ValueKind == JsonValueKind.Array)
        {
            if (s.TryGetProperty("maxItems", out var mi) && v.GetArrayLength() > mi.GetInt32()) e.Add($"{at}: quá nhiều phần tử");
            if (s.TryGetProperty("items", out var it)) { var i = 0; foreach (var x in v.EnumerateArray()) Check(it, x, $"{at}[{i++}]", e); }
        }
        if (v.ValueKind == JsonValueKind.String)
        {
            var len = new System.Globalization.StringInfo(v.GetString()!).LengthInTextElements;
            if (s.TryGetProperty("minLength", out var mn) && len < mn.GetInt32()) e.Add($"{at}: chuỗi quá ngắn");
            if (s.TryGetProperty("maxLength", out var mx) && v.GetString()!.EnumerateRunes().Count() > mx.GetInt32()) e.Add($"{at}: chuỗi quá dài");
            if (s.TryGetProperty("format", out var f) && f.GetString() == "uuid" && !Guid.TryParseExact(v.GetString(), "D", out _)) e.Add($"{at}: không phải UUID");
        }
        if (v.ValueKind == JsonValueKind.Number && s.TryGetProperty("minimum", out var min) && v.GetDecimal() < min.GetDecimal()) e.Add($"{at}: nhỏ hơn mức tối thiểu");
    }

    private static bool Same(JsonElement a, JsonElement b) => a.ValueKind == b.ValueKind && a.ValueKind switch
    {
        JsonValueKind.Number => a.GetDecimal() == b.GetDecimal(),
        JsonValueKind.String => a.GetString() == b.GetString(),
        JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => true,
        _ => false,
    };

    private static bool IsType(string t, JsonElement v) => t switch
    {
        "null" => v.ValueKind == JsonValueKind.Null,
        "object" => v.ValueKind == JsonValueKind.Object,
        "array" => v.ValueKind == JsonValueKind.Array,
        "string" => v.ValueKind == JsonValueKind.String,
        "boolean" => v.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "integer" => v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) && d == Math.Truncate(d),
        "number" => v.ValueKind == JsonValueKind.Number,
        _ => throw new NotSupportedException(t),
    };
}
