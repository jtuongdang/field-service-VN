using System.Text.Json;
using System.Text.Json.Nodes;
using FieldService.Api.Domain;
using FieldService.Api.Intake;
using FieldService.Api.Media;
using FieldService.Api.Papers;

namespace FieldService.Tests;

public class QuoteMathTests
{
    private static MoneyLine L(decimal q, decimal p, decimal d = 0, decimal? t = 8) => new(q, p, d, t);

    [Fact] public void Zero_quote_is_allowed() { var r = QuoteMath.Compute(new[] { L(1, 0) }, 0); Assert.Equal((0m, 0m, 0m), (r.Subtotal, r.Tax, r.Total)); }
    [Fact] public void Rounds_half_up_per_line() { var r = QuoteMath.Compute(new[] { L(0.5m, 3333, 0, 0), L(0.5m, 1, 0, 0) }, 0); Assert.Equal(new[] { 1667m, 1m }, r.LineAmounts); }
    [Fact] public void Line_discount_and_tax() { var r = QuoteMath.Compute(new[] { L(1, 120000), L(1.5m, 250000, 10) }, 0); Assert.Equal((457500m, 36600m, 494100m), (r.Subtotal, r.Tax, r.Total)); }
    [Fact] public void Document_discount_is_allocated_exactly_across_tax_rates()
    {
        var r = QuoteMath.Compute(new[] { L(1, 100000, 0, 10), L(1, 200000, 0, 8), L(1, 1, 0, 0) }, 100001);
        Assert.Equal(300001m, r.Subtotal); Assert.Equal(200000m + r.Tax, r.Total);
        Assert.Equal(Math.Round((100000m - 33333m) * 0.10m, 0, MidpointRounding.AwayFromZero) + Math.Round((200000m - 66666m) * 0.08m, 0, MidpointRounding.AwayFromZero), r.Tax);
    }
    [Fact] public void Full_discount_gives_zero() { var r = QuoteMath.Compute(new[] { L(1, 333), L(2, 333) }, 999); Assert.Equal((0m, 0m), (r.Tax, r.Total)); }
    [Fact] public void Unknown_tax_is_flagged() => Assert.True(QuoteMath.Compute(new[] { L(1, 10, 0, null) }, 0).TaxPending);
    [Theory]
    [InlineData(0, 1, 0, 0)] [InlineData(1, -1, 0, 0)] [InlineData(1, 1, 101, 0)] [InlineData(1, 100, 0, 101)] [InlineData(1, 100, 0, -1)] [InlineData(1, 100, 0, 0.5)]
    public void Bad_input_is_rejected(decimal q, decimal p, decimal d, decimal discount) => Assert.Throws<DomainException>(() => QuoteMath.Compute(new[] { L(q, p, d) }, discount));
}

public class CanonicalTests
{
    [Fact]
    public void Matches_shared_fixture()
    {
        using var f = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "canonical-fixture.json")));
        foreach (var c in f.RootElement.GetProperty("cases").EnumerateArray())
        {
            var text = Canonical.Serialize(JsonNode.Parse(c.GetProperty("input").GetRawText()));
            Assert.Equal(c.GetProperty("canonical").GetString(), text);
            Assert.Equal(c.GetProperty("sha256").GetString(), Canonical.Hash(text));
        }
    }
    [Fact] public void Numbers_are_refused() => Assert.Throws<InvalidOperationException>(() => Canonical.Serialize(JsonNode.Parse("{\"a\":1}")));
}

public class SchemaTests
{
    private static string Example => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "field-capture.example.json"));
    private static List<string> Check(string json) => SchemaCheck.FieldCapture.Validate(JsonDocument.Parse(json).RootElement);

    [Fact] public void Example_is_valid() => Assert.Empty(Check(Example));
    [Theory]
    [InlineData("\"needsReview\": true", "\"needsReview\": false")]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": \"1\"")]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"price\": 100")]
    [InlineData("\"offsetMs\": 0", "\"offsetMs\": -1")]
    [InlineData("\"offsetMs\": 0", "\"offsetMs\": 1.5")]
    [InlineData("\"kind\": \"transcript\"", "\"kind\": \"model\"")]
    [InlineData("\"suggestedMaterials\": []", "\"suggestedMaterials\": {}")]
    [InlineData("\"value\": \"E3\"", "\"value\": \"\"")]
    [InlineData("e5d36b76-438b-4df0-a582-cd3041ed942e", "khong-phai-uuid")]
    public void Invalid_output_is_rejected(string from, string to) { var bad = Example.Replace(from, to); Assert.NotEqual(Example, bad); Assert.NotEmpty(Check(bad)); }
    [Fact] public void Unknown_keyword_fails_loudly() => Assert.Throws<NotSupportedException>(() => new SchemaCheck("{\"pattern\":\"x\"}"));

    [Fact]
    public async Task Rule_extractor_leaves_blurred_serial_empty_and_keeps_sources()
    {
        var ev = new[] { new Evidence("transcript", Guid.NewGuid(), FixtureTranscriber.Sample), new Evidence("imageOcr", Guid.NewGuid(), FixtureImageExtractor.Sample) };
        var (json, problems) = ExtractionProcessor.Vet(await new RuleDraftExtractor().Draft(ev, default), ev);
        Assert.Empty(problems);
        var o = JsonNode.Parse(json!)!;
        Assert.Equal("E3", o["errorCode"]!["value"]!.GetValue<string>());
        Assert.Null(o["assetSerial"]);
        Assert.Contains("rung", o["symptom"]!["value"]!.GetValue<string>());
    }

    [Fact]
    public void Ungrounded_values_are_removed()
    {
        var id = Guid.Parse("e5d36b76-438b-4df0-a582-cd3041ed942e");
        var (json, problems) = ExtractionProcessor.Vet(JsonNode.Parse(Example), new[] { new Evidence("transcript", id, "Máy chạy bình thường") });
        Assert.Equal(2, problems.Count);
        Assert.Null(JsonNode.Parse(json!)!["errorCode"]);
    }
    [Fact] public void Remote_model_address_is_refused() => Assert.Throws<InvalidOperationException>(() => new OllamaDraftExtractor(new HttpClient(), "https://example.com", "x"));
}

public class SnifferTests
{
    [Fact] public void Png_is_recognised() { var r = Sniffer.Inspect(Pics.Png()); Assert.Equal(("image/png", 1000, 400), (r.Mime, r.Width, r.Height)); }
    [Fact] public void Trailing_data_is_rejected() => Assert.Null(Sniffer.Inspect(Pics.Png().Concat(new byte[] { 1, 2, 3 }).ToArray()).Mime);
    [Theory] [InlineData("<svg onload=alert(1)>")] [InlineData("<!DOCTYPE html><script>1</script>")] [InlineData("PK\u0003\u0004 zip")] [InlineData("")]
    public void Active_or_unknown_content_is_rejected(string s) => Assert.Null(Sniffer.Inspect(System.Text.Encoding.UTF8.GetBytes(s)).Mime);

    [Fact]
    public void Jpeg_exif_is_stripped()
    {
        byte[] exif = { 0xFF, 0xE1, 0, 10, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, (byte)'G', (byte)'P' };
        byte[] sof = { 0xFF, 0xC0, 0, 11, 8, 0, 16, 0, 32, 1, 1, 0x11, 0 }, sos = { 0xFF, 0xDA, 0, 2, 7, 7, 0xFF, 0xD9 };
        var jpg = new byte[] { 0xFF, 0xD8 }.Concat(exif).Concat(sof).Concat(sos).ToArray();
        Assert.Equal(("image/jpeg", 32, 16), (Sniffer.Inspect(jpg).Mime, Sniffer.Inspect(jpg).Width, Sniffer.Inspect(jpg).Height));
        Assert.Equal(new byte[] { 0xFF, 0xD8 }.Concat(sof).Concat(sos), Sniffer.StripMetadata(jpg, "image/jpeg"));
    }
}

public class WordsTests
{
    [Theory]
    [InlineData(0, "Không đồng")] [InlineData(494100, "Bốn trăm chín mươi tư nghìn một trăm đồng")] [InlineData(1000005, "Một triệu không trăm lẻ năm đồng")]
    [InlineData(21015, "Hai mươi mốt nghìn không trăm mười lăm đồng")] [InlineData(2000000000, "Hai tỷ đồng")]
    public void Amount_in_words(decimal d, string s) => Assert.Equal(s, Vn.Words(d));
}
