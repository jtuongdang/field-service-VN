using System.Text.Json;
using FieldService.Api.Domain;
using FieldService.Api.Intake;
using FieldService.Api.Storage;
using Microsoft.EntityFrameworkCore;

namespace FieldService.Api.Sync;

/// <summary>Dựng gói dữ liệu phiếu theo quyền. Cùng một hình dạng cho bootstrap, pull và màn hình điều phối.</summary>
public static class Views
{
    private static JsonElement Raw(string json) { using var d = JsonDocument.Parse(json); return d.RootElement.Clone(); }

    public static object QuoteView(Quote q) => new
    {
        q.Id, q.WorkOrderId, q.Code, q.VersionNo, q.Status, q.DiscountAmount, q.Subtotal, q.TaxAmount, q.Total, q.RoundingRule, q.ValidUntil, q.PaymentTerms, q.WarrantyTerms,
        q.CreatedAt, q.ApprovedAt, q.DecidedAt, q.DecidedByName, q.DecisionEvidence, taxPending = q.Lines.Any(l => l.TaxRate == null),
        lines = q.Lines.OrderBy(l => l.LineNo).Select(l => new { l.LineNo, l.Kind, l.Sku, l.Description, l.Unit, l.Quantity, l.UnitPrice, l.DiscountPercent, l.TaxRate, l.Amount }),
    };

    public static object BillingView(BillingRequest b) => new
    {
        b.Id, b.WorkOrderId, b.Status, b.Sha256, payload = Raw(b.Payload), b.CompletedAt, b.AcceptedAt, b.CreatedAt, b.ApprovedAt, b.SubmittedAt, b.SubmitAttempts, b.Provider, b.ProviderRef,
        b.InvoiceNumber, b.InvoiceDate, b.Note, b.Version,
    };

    public static object RunView(ExtractionRun r, CaptureBundle? cap = null) => new
    {
        cap?.AudioAttachmentId, cap?.ImageAttachmentId, cap?.ManualText,
        r.Id, r.CaptureId, r.WorkOrderId, r.Status, r.Provider, r.ProviderVersion, r.IsFixture, r.Transcript, r.OcrText, draft = r.DraftJson == null ? (JsonElement?)null : Raw(r.DraftJson),
        warnings = Raw(r.WarningsJson), review = r.ReviewJson == null ? (JsonElement?)null : Raw(r.ReviewJson), r.CreatedAt, r.FinishedAt, r.ReviewedAt,
    };

    public static async Task<List<object>> Orders(AppDb db, Actor a, IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        var t = a.TenantId;
        var q = db.WorkOrders.AsNoTracking().Where(x => x.TenantId == t && ids.Contains(x.Id));
        if (!Can.SeeAll(a.Role)) q = q.Where(x => x.AssigneeUserId == a.UserId);
        var orders = await q.OrderBy(x => x.ScheduledStart).ThenBy(x => x.Id).ToListAsync(ct);
        if (orders.Count == 0) return new();
        var wid = orders.Select(x => x.Id).ToList();
        Task<Dictionary<Guid, List<T>>> By<T>(IQueryable<T> s, Func<T, Guid> key) where T : TenantEntity
            => s.AsNoTracking().Where(x => x.TenantId == t).ToListAsync(ct).ContinueWith(r => r.Result.GroupBy(key).ToDictionary(g => g.Key, g => g.ToList()), ct, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);

        var customers = await db.Customers.AsNoTracking().Where(x => x.TenantId == t && orders.Select(o => o.CustomerId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var sites = await db.Sites.AsNoTracking().Where(x => x.TenantId == t && orders.Select(o => o.SiteId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var assets = await db.Assets.AsNoTracking().Where(x => x.TenantId == t && orders.Select(o => o.AssetId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var templates = await db.ChecklistTemplates.AsNoTracking().Where(x => x.TenantId == t && orders.Select(o => o.ChecklistTemplateId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var users = await db.Memberships.AsNoTracking().Where(x => x.TenantId == t).Select(x => new { x.UserId, x.User.Name }).ToDictionaryAsync(x => x.UserId, x => x.Name, ct);
        var visits = await By(db.Visits.Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId);
        var results = await By(db.ChecklistResults.Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId);
        var materials = await By(db.MaterialMovements.Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId);
        var notes = await By(db.FieldEvidence.Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId);
        var media = await By(db.Attachments.Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId);
        var consents = await By(db.Consents.Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId);
        var runs = await By(db.ExtractionRuns.Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId);
        var caps = (await By(db.CaptureBundles.Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId)).SelectMany(x => x.Value).ToDictionary(x => x.Id);
        // Máy chủ cũ có thể đã hẹn xóa tệp nhưng chưa dọn phần chép lời.
        var unavailable = media.Values.SelectMany(x => x)
            .Where(m => m.Kind == "audio" && (m.Status == MediaStatus.Purged || m.PurgeAfter <= DateTimeOffset.UtcNow))
            .Select(m => m.Id).ToHashSet();
        foreach (var run in runs.Values.SelectMany(x => x))
            if (caps.GetValueOrDefault(run.CaptureId)?.AudioAttachmentId is Guid id && unavailable.Contains(id))
                Captures.RemoveAudioEvidence(run);
        var quotes = await By(db.Quotes.Include(x => x.Lines).Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId);
        var snaps = await By(db.AcceptanceSnapshots.Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId);
        var confs = (await By(db.AcceptanceConfirmations.Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId)).SelectMany(x => x.Value).ToDictionary(x => x.SnapshotId);
        var office = Can.SeeAll(a.Role);
        var billing = office ? await By(db.BillingRequests.Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId) : new();
        var payments = office ? await By(db.PaymentRecords.Where(x => wid.Contains(x.WorkOrderId)), x => x.WorkOrderId) : new();
        static List<T> Of<T>(Dictionary<Guid, List<T>> d, Guid id) => d.TryGetValue(id, out var l) ? l : new List<T>();

        return orders.Select(o =>
        {
            var c = customers[o.CustomerId]; var s = sites[o.SiteId]; var tpl = templates[o.ChecklistTemplateId];
            var asset = o.AssetId is Guid aid ? assets[aid] : null;
            return (object)new
            {
                o.Id, o.Code, o.Title, o.Description, o.Priority, o.SourceRef, o.ServiceKind, o.Coverage, o.Status, o.WaitReason, o.ScheduledStart, o.ScheduledEnd, o.SafetyStop, o.SafetyNote,
                o.CompletionSummary, o.CompletedAt, o.CompletedReceivedAt, o.CancelReason, o.ReopenedFromId, o.Version, o.CreatedAt, o.UpdatedAt,
                assignee = o.AssigneeUserId is Guid u ? new { id = u, name = users.GetValueOrDefault(u) } : null,
                customer = new { c.Id, c.Name, c.Phone, taxCode = office ? c.TaxCode : null, billingAddress = office ? c.BillingAddress : null },
                site = new { s.Id, s.Name, s.Address, s.AccessNote },
                asset = asset == null ? null : new { asset.Id, asset.Code, asset.QrToken, asset.Name, asset.Model, asset.Serial, asset.CoolingKw, asset.Refrigerant },
                checklist = new { tpl.Name, tpl.Version, items = Raw(tpl.ItemsJson) },
                results = Of(results, o.Id).Select(x => new { x.ItemKey, x.State, x.Value, x.Note, x.Version, by = users.GetValueOrDefault(x.ByUserId), x.RecordedAt }),
                materials = Of(materials, o.Id).OrderBy(x => x.OccurredAt).Select(x => new { x.Id, x.Kind, x.ReversalOfId, x.Sku, x.Name, x.Unit, x.Quantity, x.OccurredAt }),
                notes = Of(notes, o.Id).OrderBy(x => x.LocalRecordedAt).Select(x => new { x.Id, x.Kind, x.Text, x.Source, by = users.GetValueOrDefault(x.ByUserId), x.LocalRecordedAt, x.ReceivedAt }),
                attachments = Of(media, o.Id).OrderBy(x => x.CapturedAt).Select(x => new { x.Id, x.Kind, x.Mime, x.Size, x.Sha256, x.Caption, x.InReport, x.ConsentId, x.Status, x.RejectReason, x.CapturedAt }),
                consents = Of(consents, o.Id).Select(x => new { x.Id, x.Purpose, x.SubjectName, x.Granted, x.NoticeVersion, x.RecordedAt, x.WithdrawnAt }),
                visits = Of(visits, o.Id).OrderBy(x => x.StartedAt).Select(x => new { x.Id, x.StartedAt, x.EndedAt }),
                runs = Of(runs, o.Id).OrderBy(x => x.CreatedAt).Select(x => RunView(x, caps.GetValueOrDefault(x.CaptureId))),
                quotes = Of(quotes, o.Id).Where(x => office || x.Status is QuoteStatus.Approved or QuoteStatus.Accepted or QuoteStatus.Rejected).OrderBy(x => x.VersionNo).Select(QuoteView),
                snapshots = Of(snaps, o.Id).OrderBy(x => x.VersionNo).Select(x => new
                {
                    x.Id, x.VersionNo, x.Status, x.Sha256, x.CreatedAt,
                    confirmation = confs.TryGetValue(x.Id, out var k) ? new { k.Decision, k.SignerName, k.SignerRole, k.Reason, k.Method, k.SignedAt, k.ReceivedAt } : null,
                }),
                billing = Of(billing, o.Id).OrderByDescending(x => x.CreatedAt).Select(BillingView),
                payments = Of(payments, o.Id).OrderBy(x => x.ReceivedAt).Select(x => new { x.Id, x.Kind, x.Amount, x.ReceivedAt, x.Note }),
            };
        }).ToList();
    }

    public static async Task<object> Catalog(AppDb db, Actor a, CancellationToken ct = default)
    {
        var t = a.TenantId;
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).Date);
        var price = await db.PriceListVersions.AsNoTracking().Where(x => x.TenantId == t && x.EffectiveFrom <= today).OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.Version).FirstOrDefaultAsync(ct);
        var items = price == null ? new() : JsonSerializer.Deserialize<List<PriceItem>>(price.ItemsJson, Json.Web)!;
        if (!Can.SeeAll(a.Role))
            // Kỹ thuật viên chỉ cần danh mục vật tư để ghi nhận, không nhận bảng giá hay danh sách khách hàng.
            return new { materials = items.Where(i => i.Kind == "material").Select(i => new { i.Sku, i.Name, i.Unit }) };
        return new
        {
            materials = items.Where(i => i.Kind == "material").Select(i => new { i.Sku, i.Name, i.Unit }),
            priceList = price == null ? null : new { price.Name, price.Version, price.EffectiveFrom, items },
            customers = await db.Customers.AsNoTracking().Where(x => x.TenantId == t).OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Phone, x.TaxCode, x.BillingAddress }).ToListAsync(ct),
            sites = await db.Sites.AsNoTracking().Where(x => x.TenantId == t).OrderBy(x => x.Name).Select(x => new { x.Id, x.CustomerId, x.Name, x.Address, x.AccessNote }).ToListAsync(ct),
            assets = await db.Assets.AsNoTracking().Where(x => x.TenantId == t).OrderBy(x => x.Code).Select(x => new { x.Id, x.SiteId, x.Code, x.QrToken, x.Name, x.Model, x.Serial, x.CoolingKw, x.Refrigerant }).ToListAsync(ct),
            contracts = await db.Contracts.AsNoTracking().Where(x => x.TenantId == t).Select(x => new { x.Id, x.CustomerId, x.Code, x.StartsOn, x.EndsOn, x.Scope }).ToListAsync(ct),
            technicians = await db.Memberships.AsNoTracking().Where(x => x.TenantId == t && x.Role == Role.Technician && x.Active).OrderBy(x => x.User.Name)
                .Select(x => new { id = x.UserId, x.User.Name, x.Skills, x.RefrigerantCertificate }).ToListAsync(ct),
        };
    }
}
