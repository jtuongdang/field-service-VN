using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FieldService.Api.Storage;
using Microsoft.EntityFrameworkCore;

namespace FieldService.Tests;

public class AccessTests : IClassFixture<Server>
{
    private readonly Server _s;
    public AccessTests(Server s) => _s = s;

    [Fact]
    public async Task Seed_is_idempotent_and_has_two_tenants()
    {
        Assert.Equal(2, await _s.With(db => db.Tenants.CountAsync()));
        Assert.Equal(8, await _s.With(db => db.Users.CountAsync()));
        Assert.Equal(4, await _s.With(db => db.Assets.CountAsync()));
    }

    [Fact]
    public async Task Anonymous_bad_password_csrf_and_origin_are_refused()
    {
        var http = _s.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/v1/work-orders")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/v1/auth/login", new { login = "dieu.phoi", password = "sai" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/v1/auth/login", new { login = "khong.co", password = "sai" })).StatusCode);
        var c = await _s.Login("dieu.phoi");
        c.Http.DefaultRequestHeaders.Remove("X-CSRF-Token");
        var (st, b) = await c.Post("/work-orders", Demo.NewOrder(Guid.NewGuid()));
        Assert.Equal((HttpStatusCode.Forbidden, "bad_csrf"), (st, b.GetProperty("code").GetString()));
        var d = await _s.Login("dieu.phoi");
        d.Http.DefaultRequestHeaders.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await d.Post("/work-orders", Demo.NewOrder(Guid.NewGuid()))).Status);
    }

    [Fact]
    public async Task Other_tenant_cannot_reach_orders_media_documents_or_sync()
    {
        var a = await _s.Login("dieu.phoi"); var tech = await _s.Login("ky.thuat1");
        var wo = await Demo.Assigned(a);
        await tech.Applied(Client.Op("wo.start", wo, new { workOrderId = wo, visitId = Guid.NewGuid() }, 2));
        var mid = Guid.NewGuid();
        Assert.Equal("Ready", (await tech.Upload(wo, Pics.Png(), id: mid)).Item2.GetProperty("status").GetString());
        var qid = Guid.NewGuid();
        await a.Ok($"/work-orders/{wo}/quotes", Demo.Quote(qid));

        foreach (var login in new[] { "b.dieu.phoi", "b.ky.thuat" })
        {
            var b = await _s.Login(login);
            foreach (var url in new[] { $"/work-orders/{wo}", $"/media/{mid}", $"/documents/work-order/{wo}/preview", $"/documents/quote/{qid}/preview", $"/documents/materials/{wo}/preview" })
                Assert.Equal(HttpStatusCode.NotFound, (await b.Get(url)).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await b.Post($"/documents/quote/{qid}/exports", new { format = "docx", gray = false })).Status);
            var r = await b.Push(Client.Op("note.add", wo, new { id = Guid.NewGuid(), workOrderId = wo, kind = "note", text = "xâm nhập" }), Client.Op("safety.set", wo, new { workOrderId = wo, stop = true, note = "x" }));
            Assert.All(r, x => Assert.Equal("forbidden", x.GetProperty("status").GetString()));
            Assert.Equal(HttpStatusCode.NotFound, (await b.Upload(wo, Pics.Png())).Item1);
            var boot = (await b.Get($"/bootstrap?deviceId={b.Device}")).Body.ToString();
            Assert.DoesNotContain(wo.ToString(), boot); Assert.DoesNotContain("Kho Lạnh Minh họa", boot);
            // Dùng cursor của tenant khác
            var cursorA = (await a.Get($"/bootstrap?deviceId={a.Device}")).Body.GetProperty("cursor").GetString();
            Assert.Equal(HttpStatusCode.Gone, (await b.Get($"/sync/pull?deviceId={b.Device}&cursor={cursorA}")).Status);
            // Thiết bị đăng ký cho người khác
            Assert.Equal(HttpStatusCode.Forbidden, (await b.Get($"/bootstrap?deviceId={a.Device}")).Status);
        }
        Assert.Equal(0, await _s.With(db => db.FieldEvidence.CountAsync(x => x.Text == "xâm nhập")));
        // Không thể tạo phiếu ở tenant B trỏ tới khách của tenant A
        var bd = await _s.Login("b.dieu.phoi");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bd.Post("/work-orders", Demo.NewOrder(Guid.NewGuid()))).Status);
    }

    [Fact]
    public async Task Database_refuses_cross_tenant_reference()
    {
        await Assert.ThrowsAsync<DbUpdateException>(() => _s.With(async db =>
        {
            db.Assets.Add(new Asset { TenantId = Seed.G("tenant-b"), Id = Guid.NewGuid(), SiteId = Demo.Site, Code = "X", QrToken = "X", Name = "X" });
            return await db.SaveChangesAsync();
        }));
    }

    [Fact]
    public async Task Technician_sees_only_assigned_orders_and_no_prices()
    {
        var a = await _s.Login("dieu.phoi"); var t1 = await _s.Login("ky.thuat1"); var t2 = await _s.Login("ky.thuat2");
        var wo = await Demo.Assigned(a); var qid = Guid.NewGuid();
        await a.Ok($"/work-orders/{wo}/quotes", Demo.Quote(qid));
        Assert.Equal(HttpStatusCode.Forbidden, (await t2.Get($"/work-orders/{wo}")).Status);
        Assert.DoesNotContain(wo.ToString(), (await t2.Get("/work-orders")).Body.ToString());
        var mine = (await t1.Get($"/work-orders/{wo}")).Body;
        Assert.Equal(0, mine.GetProperty("quotes").GetArrayLength());
        Assert.Equal(HttpStatusCode.Forbidden, (await t1.Get($"/documents/quote/{qid}/preview")).Status);
        var catalog = (await t1.Get("/catalog")).Body;
        Assert.False(catalog.TryGetProperty("priceList", out _)); Assert.DoesNotContain("250000", catalog.ToString());
        foreach (var (url, body) in new (string, object)[] { ($"/work-orders/{wo}/assign", new { baseVersion = 2, userId = Demo.Tech2 }), ($"/work-orders/{wo}/quotes", Demo.Quote(Guid.NewGuid())), ($"/quotes/{qid}/approve", new { }), ($"/work-orders/{wo}/cancel", new { baseVersion = 2, reason = "x" }) })
            Assert.Equal(HttpStatusCode.Forbidden, (await t1.Post(url, body)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await t1.Get("/audit")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.Get("/billing")).Status);
    }

    [Fact]
    public async Task Deactivated_member_loses_access_immediately()
    {
        var t = await _s.Login("b.ky.thuat");
        await _s.With(db => db.Memberships.Where(x => x.UserId == Seed.G("user-b.ky.thuat")).ExecuteUpdateAsync(x => x.SetProperty(m => m.Active, false)));
        try { Assert.Equal(HttpStatusCode.Unauthorized, (await t.Get("/work-orders")).Status); }
        finally { await _s.With(db => db.Memberships.Where(x => x.UserId == Seed.G("user-b.ky.thuat")).ExecuteUpdateAsync(x => x.SetProperty(m => m.Active, true))); }
    }
}

public class DispatchTests : IClassFixture<Server>
{
    private readonly Server _s;
    public DispatchTests(Server s) => _s = s;

    [Fact]
    public async Task Overlap_and_missing_certificate_need_a_reason()
    {
        var a = await _s.Login("dieu.phoi"); var (s, e) = Demo.Slot();
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        await a.Ok("/work-orders", Demo.NewOrder(first, start: s, end: e));
        await a.Ok("/work-orders", Demo.NewOrder(second, start: s.AddMinutes(30), end: e.AddHours(1)));
        await a.Ok($"/work-orders/{first}/assign", new { baseVersion = 1, userId = Demo.Tech1 });
        var (st, b) = await a.Post($"/work-orders/{second}/assign", new { baseVersion = 1, userId = Demo.Tech1 });
        Assert.Equal(HttpStatusCode.Conflict, st);
        Assert.Contains("schedule_overlap", b.ToString());
        var (_, c) = await a.Post($"/work-orders/{second}/assign", new { baseVersion = 1, userId = Demo.Tech2 });
        Assert.Contains("missing_certificate", c.ToString());
        var ok = await a.Ok($"/work-orders/{second}/assign", new { baseVersion = 1, userId = Demo.Tech1, overrideReason = "Hai máy cùng kho, làm nối tiếp" });
        Assert.Equal("Assigned", ok.GetProperty("status").GetString());
        Assert.Contains("nối tiếp", (await a.Get($"/work-orders/{second}/audit")).Body.ToString());
    }

    [Fact]
    public async Task Stale_version_is_a_conflict_and_cancel_needs_reason()
    {
        var a = await _s.Login("dieu.phoi"); var wo = await Demo.Assigned(a);
        Assert.Equal(HttpStatusCode.Conflict, (await a.Post($"/work-orders/{wo}/assign", new { baseVersion = 1, userId = Demo.Tech1 })).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await a.Post($"/work-orders/{wo}/cancel", new { baseVersion = 2 })).Status);
        Assert.Equal("Canceled", (await a.Ok($"/work-orders/{wo}/cancel", new { baseVersion = 2, reason = "Khách đổi lịch" })).GetProperty("status").GetString());
    }

    [Fact]
    public async Task List_filters_search_and_keyset_paging()
    {
        var a = await _s.Login("dieu.phoi");
        for (var i = 0; i < 5; i++) await a.Ok("/work-orders", Demo.NewOrder(Guid.NewGuid()));
        var seen = new HashSet<string>(); string? after = null; var pages = 0;
        do
        {
            var p = (await a.Get("/work-orders?take=2" + (after == null ? "" : "&after=" + after))).Body;
            foreach (var x in p.GetProperty("items").EnumerateArray()) Assert.True(seen.Add(x.GetProperty("id").GetString()!));
            after = p.GetProperty("next").GetString(); pages++;
        } while (after != null && pages < 50);
        Assert.Equal(await _s.With(db => db.WorkOrders.CountAsync(x => x.TenantId == Seed.G("tenant-a"))), seen.Count);
        Assert.NotEqual(0, (await a.Get("/work-orders?q=hvac-f01&status=New")).Body.GetProperty("items").GetArrayLength());
        Assert.Equal(0, (await a.Get("/work-orders?q=100%25")).Body.GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await a.Get("/work-orders?status=Bad")).Status);
    }

    [Fact]
    public async Task Near_duplicate_asset_is_warned()
    {
        var a = await _s.Login("dieu.phoi");
        object Asset(bool confirm) => new { id = Guid.NewGuid(), siteId = Demo.Site, code = "NEW-" + confirm, name = "Máy mới", model = "DEMO-48R32", serial = "DM2026002", confirmDuplicate = confirm };
        var (s, b) = await a.Post("/assets", Asset(false));
        Assert.Equal((HttpStatusCode.Conflict, "possible_duplicate"), (s, b.GetProperty("code").GetString()));
        await a.Ok("/assets", Asset(true));
    }

    [Fact]
    public async Task Close_then_reopen_creates_linked_order()
    {
        var a = await _s.Login("dieu.phoi"); var t = await _s.Login("ky.thuat1"); var wo = await Demo.Assigned(a, coverage: "Warranty");
        await Demo.Complete(t, wo);
        Assert.Equal(HttpStatusCode.Conflict, (await a.Post($"/work-orders/{wo}/close", new { baseVersion = 4 })).Status);
        await a.Ok($"/work-orders/{wo}/close", new { baseVersion = 4, reason = "Khách vắng, xác nhận qua điện thoại" });
        var id = Guid.NewGuid();
        var n = await a.Ok($"/work-orders/{wo}/reopen", new { newId = id, reason = "Lỗi tái diễn" });
        Assert.Equal(wo.ToString(), n.GetProperty("reopenedFromId").GetString());
        Assert.Equal("Closed", (await a.Get($"/work-orders/{wo}")).Body.GetProperty("status").GetString());
    }
}
