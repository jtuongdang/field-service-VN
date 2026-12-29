using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using FieldService.Api.Papers;
using FieldService.Api.Storage;
using Microsoft.EntityFrameworkCore;

namespace FieldService.Tests;

public class CommercialTests : IClassFixture<Server>
{
    private readonly Server _s;
    public CommercialTests(Server s) => _s = s;
    private static string Code(JsonElement r) => r.GetProperty("code").GetString()!;

    [Fact]
    public async Task Quote_versions_approval_and_decision()
    {
        var d = await _s.Login("dieu.phoi"); var g = await _s.Login("giam.sat"); var t = await _s.Login("ky.thuat1"); var wo = await Demo.Assigned(d);
        var q1 = Guid.NewGuid(); var q2 = Guid.NewGuid();
        var a = await d.Ok($"/work-orders/{wo}/quotes", Demo.Quote(q1));
        Assert.Equal(494100m, a.GetProperty("total").GetDecimal());
        Assert.Equal(HttpStatusCode.Forbidden, (await d.Post($"/quotes/{q1}/approve")).Status);
        await g.Ok($"/quotes/{q1}/approve", new { });
        var b = await d.Ok($"/work-orders/{wo}/quotes", Demo.Quote(q2, 57500));
        Assert.Equal((2, a.GetProperty("code").GetString()), (b.GetProperty("versionNo").GetInt32(), b.GetProperty("code").GetString()));
        object Decide(Guid q, string x = "accept") => Client.Op("quote.decide", wo, new { workOrderId = wo, quoteId = q, decision = x, customerName = "Ông Khách", evidence = "Đồng ý tại chỗ" });
        Assert.Equal("quote_not_open", Code((await t.Push(Decide(q1)))[0]));
        Assert.Equal("quote_not_open", Code((await t.Push(Decide(q2)))[0]));
        await g.Ok($"/quotes/{q2}/approve", new { });
        await t.Applied(Decide(q2));
        Assert.Equal("quote_not_open", Code((await t.Push(Decide(q2, "reject")))[0]));
        Assert.Equal(494100m, await _s.With(db => db.Quotes.Where(x => x.Id == q1).Select(x => x.Total).SingleAsync()));
        await Assert.ThrowsAnyAsync<Exception>(() => _s.With(db => db.Quotes.Where(x => x.Id == q1).ExecuteUpdateAsync(x => x.SetProperty(m => m.Total, 1))));
    }

    [Fact]
    public async Task Acceptance_requires_same_content_and_is_immutable()
    {
        var d = await _s.Login("dieu.phoi"); var t = await _s.Login("ky.thuat1"); var wo = await Demo.Assigned(d, coverage: "Warranty");
        await Demo.Complete(t, wo);
        const string note = "Theo dõi rung trong 7 ngày";
        object Op(object p) => Client.Op("acceptance.record", wo, p);
        Assert.Equal("content_changed", Code((await t.Push(Op(Demo.Accept(wo, new string('0', 64)))))[0]));
        var hash = await Demo.Hash(_s, wo, note);
        Assert.Equal("bad_signature", Code((await t.Push(Op(Demo.Accept(wo, hash, signature: "M0 0\"/><script>", reservations: note))))[0]));
        Assert.Equal("reason_required", Code((await t.Push(Op(Demo.Accept(wo, hash, "reject", null, reservations: note))))[0]));
        await t.Applied(Op(Demo.Accept(wo, hash, "reject", null, "Chưa vệ sinh lưới lọc", reservations: note)));
        var snap = Guid.NewGuid();
        await t.Applied(Op(Demo.Accept(wo, hash, reservations: note, snapshot: snap)));
        Assert.Equal("already_accepted", Code((await t.Push(Op(Demo.Accept(wo, hash, reservations: note))))[0]));
        Assert.Equal(new[] { SnapshotStatus.Superseded, SnapshotStatus.Confirmed }, await _s.With(db => db.AcceptanceSnapshots.Where(x => x.WorkOrderId == wo).OrderBy(x => x.VersionNo).Select(x => x.Status).ToArrayAsync()));
        await Assert.ThrowsAnyAsync<Exception>(() => _s.With(db => db.AcceptanceSnapshots.Where(x => x.Id == snap).ExecuteUpdateAsync(x => x.SetProperty(m => m.Payload, "{}"))));

        // Sửa sau ký: bản cũ bị thay thế, phải ký lại bản mới
        await t.Applied(Client.Op("wo.amend", wo, new { workOrderId = wo, reason = "Bổ sung số đo" }, 4));
        await t.Applied(Client.Op("checklist.set", wo, new { workOrderId = wo, itemKey = "ap-suat", state = "ok", value = "8.1", note = (string?)null }, 0), Client.Op("wo.complete", wo, new { workOrderId = wo, summary = "Đã bổ sung" }, 5));
        Assert.Equal("content_changed", Code((await t.Push(Op(Demo.Accept(wo, hash, reservations: note))))[0]));
        await t.Applied(Op(Demo.Accept(wo, await Demo.Hash(_s, wo))));
        Assert.Equal(3, await _s.With(db => db.AcceptanceSnapshots.Where(x => x.WorkOrderId == wo && x.Status == SnapshotStatus.Confirmed).Select(x => x.VersionNo).SingleAsync()));
        Assert.Contains("ĐÃ ĐƯỢC THAY BẰNG PHIÊN BẢN MỚI", await (await d.Http.GetAsync($"/api/v1/documents/acceptance/{snap}/preview")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Billing_keeps_separate_dates_and_reconciles_after_timeout()
    {
        var d = await _s.Login("dieu.phoi"); var g = await _s.Login("giam.sat"); var t = await _s.Login("ky.thuat1"); var k = await _s.Login("ke.toan"); var wo = await Demo.Assigned(d);
        var q = Guid.NewGuid();
        await d.Ok($"/work-orders/{wo}/quotes", Demo.Quote(q)); await g.Ok($"/quotes/{q}/approve", new { });
        await t.Applied(Client.Op("quote.decide", wo, new { workOrderId = wo, quoteId = q, decision = "accept", customerName = "Ông Khách", evidence = (string?)null }));
        object Buyer(string tax) => new { name = "Kho Lạnh Minh họa", taxCode = tax, address = "KCN Ví Dụ", email = (string?)null };
        Assert.Equal(HttpStatusCode.Conflict, (await k.Post($"/work-orders/{wo}/billing", new { id = Guid.NewGuid(), buyer = Buyer("0123456789") })).Status);
        var completed = DateTimeOffset.UtcNow.AddHours(-5);
        await k.Ok($"/work-orders/{wo}/payments", new { id = Guid.NewGuid(), kind = "deposit", amount = 100000, receivedAt = completed.AddDays(-3) });
        await k.Ok($"/work-orders/{wo}/payments", new { id = Guid.NewGuid(), kind = "prepayment", amount = 200000, receivedAt = completed.AddDays(-1) });
        await Demo.Complete(t, wo, completed);
        await t.Applied(Client.Op("acceptance.record", wo, Demo.Accept(wo, await Demo.Hash(_s, wo)), at: completed.AddHours(2)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await k.Post($"/work-orders/{wo}/billing", new { id = Guid.NewGuid(), buyer = Buyer("12") })).Status);
        var id = Guid.NewGuid();
        var b = await k.Ok($"/work-orders/{wo}/billing", new { id, buyer = Buyer("0123456789") });
        var ms = b.GetProperty("payload").GetProperty("milestones").EnumerateArray().Select(x => x.GetProperty("kind").GetString()).ToArray();
        Assert.Equal(new[] { "prepayment", "deposit", "completed" }, ms);
        Assert.Equal(1, b.GetProperty("payload").GetProperty("variances").GetArrayLength());
        Assert.Equal(HttpStatusCode.Conflict, (await k.Post($"/work-orders/{wo}/billing", new { id = Guid.NewGuid(), buyer = Buyer("0123456789") })).Status);

        var v = 1;
        async Task<(HttpStatusCode, JsonElement)> Go(string action, string? scenario = null, string? note = null, string? no = null, string? date = null)
        { var r = await k.Post($"/billing/{id}/transition", new { baseVersion = v, action, note, scenario, invoiceNumber = no, invoiceDate = date }); if ((int)r.Status < 300) v++; return r; }
        Assert.Equal(HttpStatusCode.Conflict, (await Go("submit")).Item1);
        await Go("review");
        Assert.Equal("variance_note", Code((await Go("approve")).Item2));
        Assert.Equal("Approved", (await Go("approve", note: "Đệm chưa dùng, khách đồng ý giữ báo giá")).Item2.GetProperty("status").GetString());
        Assert.Equal("NeedsReconciliation", (await Go("submit", "timeout")).Item2.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await Go("submit")).Item1);
        var done = (await Go("reconcile")).Item2;
        Assert.Equal("Submitted", done.GetProperty("status").GetString()); Assert.StartsWith("SIM-", done.GetProperty("providerRef").GetString());
        Assert.Equal(1, done.GetProperty("submitAttempts").GetInt32());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Go("issue")).Item1);
        Assert.Equal("Issued", (await Go("issue", note: "Đối chiếu cổng nhà cung cấp (giả lập)", no: "GIA-LAP-0001", date: "2026-12-30")).Item2.GetProperty("status").GetString());
        Assert.True(b.GetProperty("completedAt").GetDateTimeOffset() < b.GetProperty("acceptedAt").GetDateTimeOffset());
        Assert.True(b.GetProperty("acceptedAt").GetDateTimeOffset() < b.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal("billing_open", Code((await t.Push(Client.Op("wo.amend", wo, new { workOrderId = wo, reason = "x" }, 4)))[0]));
    }

    [Fact]
    public void Installation_uses_handover_milestone()
    {
        var wo = new WorkOrder { ServiceKind = ServiceKind.Installation, CompletedAt = DateTimeOffset.UtcNow.AddDays(-2) }; var signed = DateTimeOffset.UtcNow;
        var m = JsonSerializer.SerializeToElement(Api.Domain.Billing.Milestones(wo, signed, Array.Empty<PaymentRecord>()))[0];
        Assert.Equal("handover", m.GetProperty("kind").GetString()); Assert.Contains("khoản 4 điểm c", m.GetProperty("basis").GetString());
    }

    [Fact]
    public async Task Documents_render_in_every_format()
    {
        var d = await _s.Login("dieu.phoi"); var g = await _s.Login("giam.sat"); var t = await _s.Login("ky.thuat1"); var wo = await Demo.Assigned(d); var q = Guid.NewGuid(); var snap = Guid.NewGuid();
        await d.Ok($"/work-orders/{wo}/quotes", Demo.Quote(q, tax: null));
        async Task<string> Preview(string path) => await (await d.Http.GetAsync("/api/v1/documents/" + path + "/preview")).Content.ReadAsStringAsync();
        Assert.Contains("DỰ THẢO", await Preview($"quote/{q}"));
        await g.Ok($"/quotes/{q}/approve", new { });
        await t.Applied(Client.Op("wo.start", wo, new { workOrderId = wo, visitId = Guid.NewGuid() }, 2), Client.Op("note.add", wo, new { id = Guid.NewGuid(), workOrderId = wo, kind = "symptom", text = "<img src=x onerror=alert(1)> rung & ồn" }));
        await t.Upload(wo, Pics.Png(), caption: "=HYPERLINK(\"http://x\")");
        await t.Applied(Client.Op("material.use", wo, new { id = Guid.NewGuid(), workOrderId = wo, sku = "=1+1", name = "+cmd|' /C calc'!A0", unit = "cái", quantity = 1.25 }));
        await t.Applied(Demo.Checklist(wo));
        await t.Applied(Client.Op("wo.complete", wo, new { workOrderId = wo, summary = string.Join("\n", Enumerable.Repeat("Đã vệ sinh dàn nóng, siết lại ốc chân đế và thay đệm chống rung theo hướng dẫn.", 40)) }, 3));
        await t.Applied(Client.Op("acceptance.record", wo, Demo.Accept(wo, await Demo.Hash(_s, wo), snapshot: snap)));

        var incident = await Preview($"incident/{wo}");
        Assert.DoesNotContain("<img src=x", incident); Assert.Contains("&lt;img src=x", incident);
        Assert.DoesNotContain("120.000", await Preview($"work-order/{wo}"));

        async Task<byte[]> Export(string kind, Guid id, string f)
        {
            using var r = await d.Http.PostAsync($"/api/v1/documents/{kind}/{id}/exports", new StringContent(JsonSerializer.Serialize(new { format = f, gray = false }), Encoding.UTF8, "application/json"));
            Assert.True(r.IsSuccessStatusCode, $"{kind} {f} {r.StatusCode}");
            Assert.Contains("attachment", r.Content.Headers.ContentDisposition!.ToString());
            return await r.Content.ReadAsByteArrayAsync();
        }
        void Valid(OpenXmlPackage p, string kind)
        {
            var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2019).Validate(p).Select(e => $"{kind}: {e.Description} {e.Path?.XPath}").ToList();
            Assert.True(errors.Count == 0, string.Join("\n", errors.Take(5)));
        }
        foreach (var (kind, id) in new[] { ("quote", q), ("acceptance", snap), ("incident", wo), ("work-order", wo), ("materials", wo) })
        {
            using var doc = WordprocessingDocument.Open(new MemoryStream(await Export(kind, id, "docx")), false);
            Valid(doc, kind);
            if (kind == "acceptance") Assert.Equal(2, doc.MainDocumentPart!.ImageParts.Count());
        }
        foreach (var (kind, id) in new[] { ("quote", q), ("materials", wo) })
        {
            var bytes = await Export(kind, id, "xlsx");
            using (var x = SpreadsheetDocument.Open(new MemoryStream(bytes), false)) Valid(x, kind);
            using var zip = new ZipArchive(new MemoryStream(bytes));
            var xml = string.Concat(zip.Entries.Where(e => e.FullName.Contains("worksheets/")).Select(e => new StreamReader(e.Open()).ReadToEnd()));
            Assert.DoesNotMatch(new Regex("<(x:)?f[ >]"), xml);
            Assert.Matches(new Regex("t=\"n\""), xml);
            if (kind == "materials") { Assert.Contains("=1+1", xml); Assert.Contains("1.25", xml); }
        }
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await d.Post($"/documents/acceptance/{snap}/exports", new { format = "xlsx", gray = false })).Status);
        if (_s.Services.GetService(typeof(PdfRenderer)) is PdfRenderer { Available: true })
        {
            var pdf = await Export("acceptance", snap, "pdf");
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
            Assert.True(Regex.Matches(Encoding.Latin1.GetString(pdf), @"/Type\s*/Page[^s]").Count >= 2);
        }
        Assert.True(await _s.With(db => db.AuditEvents.CountAsync(x => x.Action == "document.export" && x.WorkOrderId == wo)) >= 6);
    }
}
