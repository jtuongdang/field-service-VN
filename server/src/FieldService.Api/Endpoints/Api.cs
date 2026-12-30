using FieldService.Api.Domain;
using FieldService.Api.Intake;
using FieldService.Api.Media;
using FieldService.Api.Papers;
using FieldService.Api.Security;
using FieldService.Api.Storage;
using FieldService.Api.Sync;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace FieldService.Api.Endpoints;

public static class Api
{
    public sealed record VersionInput(int BaseVersion, string? Reason, string? MaterialNote);
    public sealed record ReopenInput(Guid NewId, string? Reason);
    public sealed record DeviceInput(Guid Id, string? Name);
    public sealed record BillingAction(int BaseVersion, string Action, string? Note, string? InvoiceNumber, DateOnly? InvoiceDate, string? Scenario);
    public sealed record CustomerInput(Guid Id, string Name, string? Phone, string? TaxCode, string? BillingAddress);
    public sealed record SiteInput(Guid Id, Guid CustomerId, string Name, string Address, string? AccessNote);
    public sealed record AssetInput(Guid Id, Guid SiteId, string Code, string Name, string? Model, string? Serial, decimal? CoolingKw, string? Refrigerant, bool ConfirmDuplicate);
    public sealed record ExportInput(string Format, bool Gray);

    public static void MapApi(this WebApplication app)
    {
        app.MapGet("/healthz", async (AppDb db, CancellationToken ct) => await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ok" }) : Results.StatusCode(503));

        var v1 = app.MapGroup("/api/v1");
        v1.MapPost("/auth/login", Auth.Login).RequireRateLimiting("login");
        var api = v1.MapGroup("").RequireAuthorization();
        api.MapPost("/auth/logout", async (HttpContext h) => { await h.SignOutAsync(); return Results.NoContent(); });
        api.MapGet("/me", async (HttpContext h, AppDb db, PdfRenderer pdf, IConfiguration cfg, ITranscriber speech, IImageExtractor ocr, IDraftExtractor draft, IInvoiceGateway gw) =>
        {
            var a = h.Actor();
            var t = await db.Tenants.AsNoTracking().SingleAsync(x => x.Id == a.TenantId);
            return Results.Ok(new
            {
                csrf = Auth.CsrfOf(h), user = new { id = a.UserId, a.Name, a.Role }, tenant = new { t.Id, t.Name },
                features = new { pdf = pdf.Available, simulatedInvoice = gw.IsSimulated, ai = new { speech = speech.Name, ocr = ocr.Name, draft = $"{draft.Name}/{draft.Version}", fixture = speech.IsFixture || ocr.IsFixture } },
            });
        });

        MapCatalog(api);
        MapOrders(api);
        MapCommercial(api);
        MapFieldData(api);
        api.MapFallback("/{**rest}", (HttpContext h) => Problems.Result(h, 404, "not_found", "Không có đường dẫn API này."));
    }

    private static void MapCatalog(RouteGroupBuilder api)
    {
        api.MapGet("/catalog", async (HttpContext h, AppDb db, CancellationToken ct) => Results.Ok(await Views.Catalog(db, h.Actor(), ct)));
        api.MapPost("/customers", (CustomerInput c, HttpContext h, Unit u) => u.Run(h.Actor(), () =>
        {
            Can.Require(Can.Dispatch(u.Actor.Role));
            u.Db.Customers.Add(new Customer { TenantId = u.Actor.TenantId, Id = c.Id, Name = Clean.Required(c.Name, 240, "Tên khách hàng"), Phone = Clean.Text(c.Phone, 40, "Điện thoại"), TaxCode = Clean.Text(c.TaxCode, 20, "Mã số thuế"), BillingAddress = Clean.Text(c.BillingAddress, 500, "Địa chỉ") });
            u.Audit("customer.create", "customer", c.Id); u.TouchCatalog();
            return Task.FromResult(Results.Created($"/api/v1/customers/{c.Id}", new { c.Id }));
        }));
        api.MapPost("/sites", (SiteInput c, HttpContext h, Unit u) => u.Run(h.Actor(), async () =>
        {
            Can.Require(Can.Dispatch(u.Actor.Role));
            if (!await u.Db.Customers.AnyAsync(x => x.TenantId == u.Actor.TenantId && x.Id == c.CustomerId)) throw DomainException.Invalid("bad_customer", "Khách hàng không hợp lệ.");
            u.Db.Sites.Add(new Site { TenantId = u.Actor.TenantId, Id = c.Id, CustomerId = c.CustomerId, Name = Clean.Required(c.Name, 240, "Tên địa điểm"), Address = Clean.Required(c.Address, 500, "Địa chỉ"), AccessNote = Clean.Text(c.AccessNote, 1000, "Ghi chú ra vào") });
            u.Audit("site.create", "site", c.Id); u.TouchCatalog();
            return Results.Created($"/api/v1/sites/{c.Id}", new { c.Id });
        }));
        api.MapPost("/assets", (AssetInput c, HttpContext h, Unit u) => u.Run(h.Actor(), async () =>
        {
            Can.Require(Can.Dispatch(u.Actor.Role));
            if (!await u.Db.Sites.AnyAsync(x => x.TenantId == u.Actor.TenantId && x.Id == c.SiteId)) throw DomainException.Invalid("bad_site", "Địa điểm không hợp lệ.");
            var code = Clean.Required(c.Code, 60, "Mã thiết bị"); var serial = Clean.Text(c.Serial, 80, "Serial"); var model = Clean.Text(c.Model, 120, "Model");
            if (await u.Db.Assets.AnyAsync(x => x.TenantId == u.Actor.TenantId && x.Code == code)) throw DomainException.Conflict("code_taken", "Mã thiết bị đã được dùng.");
            var near = await u.Db.Assets.Where(x => x.TenantId == u.Actor.TenantId && ((serial != null && x.Serial == serial) || (serial == null && model != null && x.SiteId == c.SiteId && x.Model == model))).Select(x => new { x.Id, x.Code, x.Name, x.Model, x.Serial }).ToListAsync();
            if (near.Count > 0 && !c.ConfirmDuplicate) throw DomainException.Conflict("possible_duplicate", "Có thiết bị gần giống. Kiểm tra trước khi tạo.", new { candidates = near });
            u.Db.Assets.Add(new Asset { TenantId = u.Actor.TenantId, Id = c.Id, SiteId = c.SiteId, Code = code, QrToken = $"FSVN-{Guid.NewGuid():N}", Name = Clean.Required(c.Name, 240, "Tên thiết bị"), Model = model, Serial = serial, CoolingKw = c.CoolingKw, Refrigerant = Clean.Text(c.Refrigerant, 40, "Môi chất") });
            u.Audit("asset.create", "asset", c.Id); u.TouchCatalog();
            return Results.Created($"/api/v1/assets/{c.Id}", new { c.Id });
        }));
        api.MapGet("/assets/{id:guid}/history", async (Guid id, HttpContext h, AppDb db) =>
        {
            var a = h.Actor(); Can.Require(Can.SeeAll(a.Role));
            return Results.Ok(await db.WorkOrders.AsNoTracking().Where(x => x.TenantId == a.TenantId && x.AssetId == id).OrderByDescending(x => x.CreatedAt).Take(100).Select(x => new { x.Id, x.Code, x.Title, x.Status, x.CompletedAt, x.CompletionSummary }).ToListAsync());
        });
    }

    private static void MapOrders(RouteGroupBuilder api)
    {
        api.MapGet("/work-orders", async (HttpContext h, AppDb db, string? status, Guid? assignee, bool? unassigned, DateTimeOffset? from, DateTimeOffset? to, string? q, string? after, int? take) =>
        {
            var a = h.Actor();
            var s = db.WorkOrders.AsNoTracking().Where(x => x.TenantId == a.TenantId);
            if (!Can.SeeAll(a.Role)) s = s.Where(x => x.AssigneeUserId == a.UserId);
            if (!string.IsNullOrEmpty(status))
            {
                var want = status.Split(',').Select(v => Enum.TryParse<WoStatus>(v, out var e) ? e : throw DomainException.Invalid("bad_status", "Bộ lọc trạng thái không hợp lệ.")).ToArray();
                s = s.Where(x => want.Contains(x.Status));
            }
            if (assignee != null) s = s.Where(x => x.AssigneeUserId == assignee);
            if (unassigned == true) s = s.Where(x => x.AssigneeUserId == null);
            if (from != null) { var f = from.Value.ToUniversalTime(); s = s.Where(x => x.ScheduledEnd > f); }
            if (to != null) { var t = to.Value.ToUniversalTime(); s = s.Where(x => x.ScheduledStart < t); }
            if (Clean.Text(q, 100, "Từ khóa") is string text)
            {
                var like = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                s = s.Where(x => EF.Functions.ILike(x.Code, like) || EF.Functions.ILike(x.Title, like)
                    || db.Customers.Any(c => c.TenantId == x.TenantId && c.Id == x.CustomerId && EF.Functions.ILike(c.Name, like))
                    || db.Assets.Any(c => c.TenantId == x.TenantId && c.Id == x.AssetId && EF.Functions.ILike(c.Code, like)));
            }
            if (after != null)
            {
                var p = after.Split('_');
                if (p.Length != 2 || !long.TryParse(p[0], out var ms) || !Guid.TryParse(p[1], out var lastId)) throw DomainException.Invalid("bad_cursor", "Vị trí trang không hợp lệ.");
                var at = DateTimeOffset.FromUnixTimeMilliseconds(ms);
                s = s.Where(x => x.CreatedAt < at || (x.CreatedAt == at && x.Id.CompareTo(lastId) < 0));
            }
            var n = Math.Clamp(take ?? 50, 1, 200);
            var rows = await (from x in s
                              join c in db.Customers on new { x.TenantId, Id = x.CustomerId } equals new { c.TenantId, c.Id }
                              join t in db.Sites on new { x.TenantId, Id = x.SiteId } equals new { t.TenantId, t.Id }
                              orderby x.CreatedAt descending, x.Id descending
                              select new
                              {
                                  x.Id, x.Code, x.Title, x.Priority, x.Status, x.ServiceKind, x.Coverage, x.ScheduledStart, x.ScheduledEnd, x.AssigneeUserId, x.SafetyStop, x.WaitReason, x.Version, x.CreatedAt, x.CompletedAt,
                                  customer = c.Name, site = t.Name, asset = db.Assets.Where(z => z.TenantId == x.TenantId && z.Id == x.AssetId).Select(z => z.Code).FirstOrDefault(),
                              }).Take(n + 1).ToListAsync();
            var more = rows.Count > n; if (more) rows.RemoveAt(n);
            return Results.Ok(new { items = rows, next = more ? $"{rows[^1].CreatedAt.ToUnixTimeMilliseconds()}_{rows[^1].Id}" : null });
        });
        api.MapGet("/work-orders/{id:guid}", async (Guid id, HttpContext h, AppDb db, CancellationToken ct) => Results.Ok(await One(db, h.Actor(), id, ct)));
        api.MapPost("/work-orders", async (CreateOrder c, HttpContext h, Unit u, WorkOrders w, AppDb db, CancellationToken ct) =>
        {
            var wo = await u.Run(h.Actor(), () => w.Create(c), ct);
            return Results.Created($"/api/v1/work-orders/{wo.Id}", await One(db, h.Actor(), wo.Id, ct));
        });
        void Act<T>(string route, Func<WorkOrders, Guid, T, Task<WorkOrder>> f) where T : notnull
            => api.MapPost("/work-orders/{id:guid}/" + route, async (Guid id, T c, HttpContext h, Unit u, WorkOrders w, AppDb db, CancellationToken ct) =>
            {
                var wo = await u.Run(h.Actor(), () => f(w, id, c), ct);
                return Results.Ok(await One(db, h.Actor(), wo.Id, ct));
            });
        Act<AssignOrder>("assign", (w, id, c) => w.Assign(id, c));
        Act<VersionInput>("cancel", (w, id, c) => w.Cancel(id, c.BaseVersion, c.Reason, c.MaterialNote));
        Act<VersionInput>("close", (w, id, c) => w.Close(id, c.BaseVersion, c.Reason));
        Act<ReopenInput>("reopen", (w, id, c) => w.Reopen(id, c.NewId, c.Reason));
        Act<SafetyFlag>("safety", (w, id, c) => w.SetSafety(c with { WorkOrderId = id }, DateTimeOffset.UtcNow));
        api.MapGet("/work-orders/{id:guid}/audit", async (Guid id, HttpContext h, AppDb db) =>
        {
            var a = h.Actor(); Can.Require(Can.SeeAll(a.Role));
            return Results.Ok(await AuditRows(db, a, id, null));
        });
        api.MapGet("/audit", async (HttpContext h, AppDb db, long? before) =>
        {
            var a = h.Actor(); Can.Require(a.Role == Role.Owner);
            return Results.Ok(await AuditRows(db, a, null, before));
        });
    }

    private static async Task<object> AuditRows(AppDb db, Actor a, Guid? wo, long? before)
        => await (from e in db.AuditEvents.AsNoTracking()
                  where e.TenantId == a.TenantId && (wo == null || e.WorkOrderId == wo) && (before == null || e.Seq < before)
                  orderby e.Seq descending
                  select new { e.Seq, e.Action, e.EntityType, e.EntityId, e.WorkOrderId, e.DetailJson, e.LocalRecordedAt, e.ServerReceivedAt, e.DeviceId, user = db.Users.Where(u => u.Id == e.UserId).Select(u => u.Name).FirstOrDefault() }).Take(200).ToListAsync();

    private static async Task<object> One(AppDb db, Actor a, Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var found = await Views.Orders(db, a, new[] { id }, ct);
        if (found.Count > 0) return found[0];
        // Cùng tenant nhưng không được giao: 403. Khác tenant: 404 để không lộ sự tồn tại.
        throw await db.WorkOrders.AnyAsync(x => x.TenantId == a.TenantId && x.Id == id, ct) ? DomainException.Forbidden("Phiếu không được giao cho bạn.") : DomainException.NotFound("Không tìm thấy phiếu.");
    }

    private static void MapCommercial(RouteGroupBuilder api)
    {
        api.MapPost("/work-orders/{id:guid}/quotes", async (Guid id, QuoteInput c, HttpContext h, Unit u, Quotes q) => { var r = await u.Run(h.Actor(), () => q.Create(id, c)); return Results.Created($"/api/v1/quotes/{r.Id}", Views.QuoteView(r)); });
        api.MapPost("/quotes/{id:guid}/approve", async (Guid id, HttpContext h, Unit u, Quotes q) => Results.Ok(Views.QuoteView(await u.Run(h.Actor(), () => q.Approve(id)))));
        api.MapPost("/quotes/{id:guid}/decide", async (Guid id, QuoteDecide c, HttpContext h, Unit u, Quotes q) => Results.Ok(Views.QuoteView(await u.Run(h.Actor(), () => q.Decide(c with { QuoteId = id }, DateTimeOffset.UtcNow)))));
        api.MapGet("/quotes", async (HttpContext h, AppDb db, string? status) =>
        {
            var a = h.Actor(); Can.Require(Can.SeeAll(a.Role));
            QuoteStatus? want = status == null ? null : Enum.TryParse<QuoteStatus>(status, out var e) ? e : throw DomainException.Invalid("bad_status", "Bộ lọc không hợp lệ.");
            return Results.Ok(await (from q in db.Quotes.AsNoTracking() join w in db.WorkOrders on new { q.TenantId, Id = q.WorkOrderId } equals new { w.TenantId, w.Id }
                                     where q.TenantId == a.TenantId && (want == null ? q.Status != QuoteStatus.Superseded : q.Status == want) orderby q.CreatedAt descending
                                     select new { q.Id, q.Code, q.VersionNo, q.Status, q.Total, q.ValidUntil, q.CreatedAt, q.WorkOrderId, workOrder = w.Code, w.Title }).Take(200).ToListAsync());
        });
        api.MapPost("/work-orders/{id:guid}/payments", async (Guid id, PaymentInput c, HttpContext h, Unit u, Billing b) => { await u.Run(h.Actor(), () => b.AddPayment(id, c)); return Results.NoContent(); });
        api.MapPost("/work-orders/{id:guid}/billing", async (Guid id, BillingInput c, HttpContext h, Unit u, Billing b) => { var r = await u.Run(h.Actor(), () => b.Create(id, c)); return Results.Created($"/api/v1/billing/{r.Id}", Views.BillingView(r)); });
        api.MapGet("/billing", async (HttpContext h, AppDb db) =>
        {
            var a = h.Actor(); Can.Require(Can.Billing(a.Role));
            var rows = await (from b in db.BillingRequests.AsNoTracking() join w in db.WorkOrders on new { b.TenantId, Id = b.WorkOrderId } equals new { w.TenantId, w.Id }
                              where b.TenantId == a.TenantId orderby b.CreatedAt descending select new { b, w.Code, w.Title }).Take(200).ToListAsync();
            var ready = await db.WorkOrders.AsNoTracking().Where(w => w.TenantId == a.TenantId && (w.Status == WoStatus.WorkCompleted || w.Status == WoStatus.Closed) && !db.BillingRequests.Any(b => b.TenantId == w.TenantId && b.WorkOrderId == w.Id && b.Status != BillingStatus.Canceled))
                .OrderBy(w => w.CompletedAt).Take(100).Select(w => new { w.Id, w.Code, w.Title, w.CompletedAt, w.CompletedReceivedAt, w.Coverage }).ToListAsync();
            return Results.Ok(new { requests = rows.Select(r => new { r.Code, r.Title, request = Views.BillingView(r.b) }), ready });
        });
        api.MapPost("/billing/{id:guid}/transition", async (Guid id, BillingAction c, HttpContext h, Unit u, Billing b, CancellationToken ct) => Results.Ok(Views.BillingView(await u.Run(h.Actor(), () => b.Transition(id, c.BaseVersion, c.Action, c.Note, c.InvoiceNumber, c.InvoiceDate, c.Scenario, ct)))));

        api.MapGet("/documents/{kind}/{id:guid}/preview", async (string kind, Guid id, bool? gray, HttpContext h, PaperBuilder p) =>
        {
            var html = HtmlRenderer.Render(await p.Build(h.Actor(), kind, id, "html"), gray == true);
            // Trang riêng chỉ có kiểu chữ nội tuyến và ảnh data:, không script, không tài nguyên ngoài.
            h.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; frame-ancestors 'self'; sandbox allow-modals allow-same-origin";
            return Results.Text(html, "text/html; charset=utf-8");
        });
        api.MapPost("/documents/{kind}/{id:guid}/exports", async (string kind, Guid id, ExportInput c, HttpContext h, PaperBuilder p, PdfRenderer pdf, CancellationToken ct) =>
        {
            if (c.Format is not ("pdf" or "docx" or "xlsx")) throw DomainException.Invalid("bad_format", "Định dạng không được hỗ trợ.");
            if (c.Format == "xlsx" && kind is not ("quote" or "materials" or "billing")) throw DomainException.Invalid("bad_format", "Mẫu này không có bản Excel.");
            var paper = await p.Build(h.Actor(), kind, id, c.Format);
            var name = $"{paper.Code}-{kind}-v{paper.Version}.{c.Format}";
            return c.Format switch
            {
                "pdf" => Results.File(await pdf.Render(HtmlRenderer.Render(paper, c.Gray), ct), "application/pdf", name),
                "docx" => Results.File(DocxRenderer.Render(paper), "application/vnd.openxmlformats-officedocument.wordprocessingml.document", name),
                _ => Results.File(XlsxRenderer.Render(paper), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name),
            };
        }).RequireRateLimiting("heavy");
    }

    private static void MapFieldData(RouteGroupBuilder api)
    {
        api.MapPost("/devices", async (DeviceInput c, HttpContext h, SyncService s) => Results.Ok(await s.Register(h.Actor(), c.Id, c.Name)));
        api.MapGet("/bootstrap", async (Guid deviceId, HttpContext h, SyncService s, CancellationToken ct) => Results.Ok(await s.Bootstrap(h.Actor(), deviceId, ct)));
        api.MapGet("/sync/pull", async (Guid deviceId, string cursor, HttpContext h, SyncService s, CancellationToken ct) => Results.Ok(await s.Pull(h.Actor(), deviceId, cursor, ct)));
        api.MapPost("/sync/push", async (PushInput c, HttpContext h, SyncService s, CancellationToken ct) => Results.Ok(new { results = await s.Push(h.Actor(), c, ct) }));

        api.MapPost("/media/init", async (MediaInit c, HttpContext h, MediaStore m) => Results.Ok(await m.Init(h.Actor(), c)));
        api.MapPut("/media/{id:guid}/content", async (Guid id, HttpContext h, MediaStore m, MediaOptions o, CancellationToken ct) =>
        {
            if (h.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f) f.MaxRequestBodySize = Math.Max(o.MaxAudioBytes, o.MaxImageBytes) + 1024;
            await m.Upload(h.Actor(), id, h.Request.Body, ct);
            return Results.NoContent();
        }).RequireRateLimiting("media");
        api.MapPost("/media/{id:guid}/complete", async (Guid id, HttpContext h, MediaStore m) => Results.Ok(await m.Complete(h.Actor(), id)));
        api.MapGet("/media/{id:guid}", async (Guid id, HttpContext h, MediaStore m) =>
        {
            var (meta, path) = await m.Open(h.Actor(), id);
            h.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            h.Response.Headers.ContentDisposition = $"inline; filename=\"{meta.Id:N}.{meta.Mime.Split('/')[1]}\"";
            return Results.File(path, meta.Mime, enableRangeProcessing: true);
        });

        api.MapPost("/captures/{id:guid}/extract", async (Guid id, CaptureSubmit c, HttpContext h, Unit u, Captures s) => Results.Accepted($"/api/v1/extractions/{c.RunId}", Views.RunView(await u.Run(h.Actor(), () => s.Submit(c with { CaptureId = id }, DateTimeOffset.UtcNow)))));
        api.MapGet("/extractions/{id:guid}", async (Guid id, HttpContext h, AppDb db) =>
        {
            var a = h.Actor();
            var r = await db.ExtractionRuns.AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == a.TenantId && x.Id == id) ?? throw DomainException.NotFound();
            await One(db, a, r.WorkOrderId, default);
            if (await db.CaptureBundles.AnyAsync(c => c.TenantId == a.TenantId && c.Id == r.CaptureId &&
                db.Attachments.Any(m => m.TenantId == c.TenantId && m.Id == c.AudioAttachmentId
                    && (m.Status == MediaStatus.Purged || m.PurgeAfter <= DateTimeOffset.UtcNow))))
                Captures.RemoveAudioEvidence(r);
            return Results.Ok(Views.RunView(r));
        });
        api.MapPost("/extractions/{id:guid}/review", async (Guid id, ExtractionReview c, HttpContext h, Unit u, Captures s) => Results.Ok(Views.RunView(await u.Run(h.Actor(), () => s.Review(c with { RunId = id }, DateTimeOffset.UtcNow)))));
    }
}
