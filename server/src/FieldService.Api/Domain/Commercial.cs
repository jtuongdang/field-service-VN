using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FieldService.Api.Storage;
using Microsoft.EntityFrameworkCore;

namespace FieldService.Api.Domain;

public sealed record QuoteLineInput(string Kind, string? Sku, string Description, string Unit, decimal Quantity, decimal UnitPrice, decimal DiscountPercent, decimal? TaxRate);
public sealed record QuoteInput(Guid Id, DateOnly ValidUntil, decimal DiscountAmount, string? PaymentTerms, string? WarrantyTerms, List<QuoteLineInput> Lines);
public sealed record QuoteDecide(Guid WorkOrderId, Guid QuoteId, string Decision, string CustomerName, string? Evidence);
public sealed record AcceptanceRecord(Guid ConfirmationId, Guid SnapshotId, Guid WorkOrderId, string ContentHash, string? Reservations, string Decision,
    string SignerName, string SignerRole, string Statement, string? Reason, string Method, string? SignaturePath);
public sealed record PaymentInput(Guid Id, string Kind, decimal Amount, DateTimeOffset ReceivedAt, string? Note);
public sealed record BuyerInput(string Name, string? TaxCode, string Address, string? Email);
public sealed record BillingInput(Guid Id, BuyerInput Buyer, string? Note);

public sealed class Quotes
{
    private readonly Unit _u;
    private readonly WorkOrders _orders;
    public Quotes(Unit u, WorkOrders orders) { _u = u; _orders = orders; }
    private AppDb Db => _u.Db;
    private Actor A => _u.Actor;

    public async Task<Quote> Load(Guid id)
    {
        var q = await Db.Quotes.Include(x => x.Lines).SingleOrDefaultAsync(x => x.TenantId == A.TenantId && x.Id == id) ?? throw DomainException.NotFound("Không tìm thấy báo giá.");
        await _orders.Load(q.WorkOrderId);
        return q;
    }

    /// <summary>Tạo báo giá đầu tiên hoặc phiên bản kế tiếp. Phiên bản cũ giữ nguyên nội dung và chuyển Superseded.</summary>
    public async Task<Quote> Create(Guid workOrderId, QuoteInput c)
    {
        Can.Require(Can.DraftQuote(A.Role));
        var wo = await _orders.Load(workOrderId);
        if (wo.Status is WoStatus.Closed or WoStatus.Canceled) throw DomainException.Conflict("bad_status", "Phiếu đã đóng.");
        if (await Db.BillingRequests.AnyAsync(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id && x.Status != BillingStatus.Canceled))
            throw DomainException.Conflict("billing_open", "Phiếu đã chuyển kế toán, không thể đổi báo giá.");
        if (await Db.AcceptanceSnapshots.AnyAsync(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id && x.Status == SnapshotStatus.Confirmed))
            throw DomainException.Conflict("already_accepted", "Khách đã xác nhận nghiệm thu. Mở sửa phiếu trước khi đổi báo giá.");
        if (c.Lines.Count is 0 or > 200) throw DomainException.Invalid("no_lines", "Báo giá cần từ 1 đến 200 dòng.");
        var today = DateOnly.FromDateTime(_u.Now.ToOffset(TimeSpan.FromHours(7)).Date);
        if (c.ValidUntil < today) throw DomainException.Invalid("expired", "Hạn hiệu lực phải từ hôm nay trở đi.");

        var totals = QuoteMath.Compute(c.Lines.Select(l => new MoneyLine(l.Quantity, l.UnitPrice, l.DiscountPercent, l.TaxRate)).ToList(), c.DiscountAmount);
        var prev = await Db.Quotes.Where(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id).OrderByDescending(x => x.VersionNo).FirstOrDefaultAsync();
        var price = await Db.PriceListVersions.Where(x => x.TenantId == A.TenantId && x.EffectiveFrom <= today).OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.Version).FirstOrDefaultAsync();
        var q = new Quote
        {
            TenantId = A.TenantId, Id = c.Id, WorkOrderId = wo.Id, Code = prev?.Code ?? $"BG-{_u.Now.ToOffset(TimeSpan.FromHours(7)):yy}-{++_u.Tenant.QuoteSeq:00000}",
            VersionNo = (prev?.VersionNo ?? 0) + 1, SupersedesId = prev?.Id, Status = QuoteStatus.Draft, DiscountAmount = totals.Discount, Subtotal = totals.Subtotal,
            TaxAmount = totals.Tax, Total = totals.Total, RoundingRule = QuoteMath.Rule, PriceListId = price?.Id, ValidUntil = c.ValidUntil,
            PaymentTerms = Clean.Text(c.PaymentTerms, 1000, "Điều kiện thanh toán"), WarrantyTerms = Clean.Text(c.WarrantyTerms, 1000, "Bảo hành"), CreatedBy = A.UserId, CreatedAt = _u.Now,
            Lines = c.Lines.Select((l, i) => new QuoteLine
            {
                TenantId = A.TenantId, Id = Guid.NewGuid(), LineNo = i + 1, Kind = l.Kind is "labor" ? "labor" : "material", Sku = Clean.Text(l.Sku, 64, "Mã hàng"),
                Description = Clean.Required(l.Description, 500, "Diễn giải"), Unit = Clean.Required(l.Unit, 24, "Đơn vị"), Quantity = l.Quantity, UnitPrice = l.UnitPrice,
                DiscountPercent = l.DiscountPercent, TaxRate = l.TaxRate, Amount = totals.LineAmounts[i],
            }).ToList(),
        };
        if (prev != null && prev.Status != QuoteStatus.Superseded) prev.Status = QuoteStatus.Superseded;
        Db.Quotes.Add(q);
        _u.Audit("quote.create", "quote", q.Id, wo.Id, new { q.Code, q.VersionNo, q.Total });
        _u.Touch(wo.Id);
        return q;
    }

    public async Task<Quote> Approve(Guid id)
    {
        Can.Require(Can.ApproveQuote(A.Role));
        var q = await Load(id);
        if (q.Status != QuoteStatus.Draft) throw DomainException.Conflict("bad_status", "Chỉ duyệt được báo giá nháp.", new { q.Status });
        q.Status = QuoteStatus.Approved; q.ApprovedBy = A.UserId; q.ApprovedAt = _u.Now;
        _u.Audit("quote.approve", "quote", q.Id, q.WorkOrderId, new { q.VersionNo, q.Total });
        _u.Touch(q.WorkOrderId);
        return q;
    }

    public async Task<Quote> Decide(QuoteDecide c, DateTimeOffset at)
    {
        Can.Require(A.Role != Role.Accountant);
        var q = await Load(c.QuoteId);
        if (q.WorkOrderId != c.WorkOrderId) throw DomainException.NotFound();
        if (q.Status != QuoteStatus.Approved) throw DomainException.Conflict("quote_not_open", "Phiên bản báo giá này không còn chờ khách quyết định.", new { serverStatus = q.Status });
        var t = Unit.Truncate(at);
        if (DateOnly.FromDateTime(t.ToOffset(TimeSpan.FromHours(7)).Date) > q.ValidUntil) throw DomainException.Conflict("quote_expired", "Báo giá đã hết hiệu lực. Hãy lập phiên bản mới.");
        q.Status = c.Decision switch { "accept" => QuoteStatus.Accepted, "reject" => QuoteStatus.Rejected, _ => throw DomainException.Invalid("bad_decision", "Quyết định không hợp lệ.") };
        q.DecidedAt = t; q.DecidedByName = Clean.Required(c.CustomerName, 160, "Người quyết định");
        q.DecisionEvidence = Clean.Text(c.Evidence, 1000, "Bằng chứng");
        _u.Audit("quote.decide", "quote", q.Id, q.WorkOrderId, new { q.Status, q.VersionNo, q.DecidedByName }, t);
        _u.Touch(q.WorkOrderId);
        return q;
    }
}

public sealed class Acceptance
{
    public const string ContentSchema = "acceptance-content/1";
    private static readonly Regex PathRule = new("^(M\\d{1,4} \\d{1,4}( L\\d{1,4} \\d{1,4})*)( M\\d{1,4} \\d{1,4}( L\\d{1,4} \\d{1,4})*)*$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private readonly Unit _u;
    private readonly WorkOrders _orders;
    public Acceptance(Unit u, WorkOrders orders) { _u = u; _orders = orders; }
    private AppDb Db => _u.Db;
    private Actor A => _u.Actor;

    /// <summary>
    /// Nội dung khách xác nhận, dựng từ dữ liệu máy chủ. Thiết bị dựng cùng cấu trúc khi ngoại tuyến;
    /// chỉ khi mã băm trùng nhau thì bản ký mới được ghi là đã xác nhận.
    /// </summary>
    public async Task<string> BuildContent(WorkOrder wo, string? reservations)
    {
        var customer = await Db.Customers.SingleAsync(x => x.TenantId == wo.TenantId && x.Id == wo.CustomerId);
        var site = await Db.Sites.SingleAsync(x => x.TenantId == wo.TenantId && x.Id == wo.SiteId);
        var asset = wo.AssetId == null ? null : await Db.Assets.SingleAsync(x => x.TenantId == wo.TenantId && x.Id == wo.AssetId);
        var tech = wo.AssigneeUserId == null ? null : await Db.Users.Where(x => x.Id == wo.AssigneeUserId).Select(x => x.Name).SingleAsync();
        var started = await Db.Visits.Where(x => x.TenantId == wo.TenantId && x.WorkOrderId == wo.Id).OrderBy(x => x.StartedAt).Select(x => (DateTimeOffset?)x.StartedAt).FirstOrDefaultAsync();
        var items = await _orders.Items(wo);
        var results = await Db.ChecklistResults.Where(x => x.TenantId == wo.TenantId && x.WorkOrderId == wo.Id).ToDictionaryAsync(x => x.ItemKey);
        var moves = await Db.MaterialMovements.Where(x => x.TenantId == wo.TenantId && x.WorkOrderId == wo.Id).ToListAsync();
        var quote = await Db.Quotes.Where(x => x.TenantId == wo.TenantId && x.WorkOrderId == wo.Id && x.Status == QuoteStatus.Accepted).OrderByDescending(x => x.VersionNo).FirstOrDefaultAsync();
        var photos = await Db.Attachments.Where(x => x.TenantId == wo.TenantId && x.WorkOrderId == wo.Id && x.InReport && x.Status == MediaStatus.Ready).ToListAsync();

        var o = new JsonObject
        {
            ["schema"] = ContentSchema,
            ["workOrder"] = new JsonObject { ["id"] = wo.Id.ToString(), ["code"] = wo.Code, ["title"] = wo.Title, ["serviceKind"] = wo.ServiceKind.ToString(), ["coverage"] = wo.Coverage.ToString() },
            ["customer"] = new JsonObject { ["name"] = customer.Name, ["site"] = site.Name, ["address"] = site.Address },
            ["asset"] = asset == null ? null : new JsonObject { ["code"] = asset.Code, ["name"] = asset.Name, ["model"] = asset.Model, ["serial"] = asset.Serial },
            ["technician"] = tech,
            ["startedAt"] = started == null ? null : Canonical.Time(started.Value),
            ["completedAt"] = wo.CompletedAt == null ? null : Canonical.Time(wo.CompletedAt.Value),
            ["summary"] = wo.CompletionSummary,
            ["reservations"] = Clean.Text(reservations, 2000, "Bảo lưu"),
            ["checklist"] = new JsonArray(items.Where(i => results.ContainsKey(i.Key)).Select(i => (JsonNode)new JsonObject
            {
                ["key"] = i.Key, ["group"] = i.Group, ["label"] = i.Label, ["unit"] = i.Unit, ["state"] = results[i.Key].State, ["value"] = results[i.Key].Value, ["note"] = results[i.Key].Note,
            }).ToArray()),
            ["materials"] = new JsonArray(moves.GroupBy(x => (x.Sku, x.Name, x.Unit)).Select(g => (g.Key, Net: g.Sum(x => x.Kind == "use" ? x.Quantity : -x.Quantity)))
                .Where(x => x.Net != 0).OrderBy(x => x.Key.Sku, StringComparer.Ordinal).ThenBy(x => x.Key.Name, StringComparer.Ordinal).ThenBy(x => x.Key.Unit, StringComparer.Ordinal)
                .Select(x => (JsonNode)new JsonObject { ["sku"] = x.Key.Sku, ["name"] = x.Key.Name, ["unit"] = x.Key.Unit, ["quantity"] = Canonical.Number(x.Net) }).ToArray()),
            ["quote"] = quote == null ? null : new JsonObject { ["code"] = quote.Code, ["version"] = quote.VersionNo.ToString(System.Globalization.CultureInfo.InvariantCulture), ["total"] = Canonical.Number(quote.Total) },
            ["photos"] = new JsonArray(photos.OrderBy(p => p.Id.ToString(), StringComparer.Ordinal).Select(p => (JsonNode)new JsonObject { ["id"] = p.Id.ToString(), ["sha256"] = p.Sha256, ["caption"] = p.Caption }).ToArray()),
        };
        return Canonical.Serialize(o);
    }

    public async Task<(AcceptanceSnapshot Snapshot, AcceptanceConfirmation Confirmation)> Record(AcceptanceRecord c, DateTimeOffset signedAt)
    {
        Can.Require(A.Role is Role.Technician or Role.Owner or Role.Dispatcher or Role.Supervisor);
        var wo = await _orders.Load(c.WorkOrderId);
        if (wo.Status != WoStatus.WorkCompleted) throw DomainException.Conflict("bad_status", "Phiếu chưa hoàn thành hoặc đã đóng nên chưa thể xác nhận.", new { serverStatus = wo.Status, serverVersion = wo.Version });
        var content = await BuildContent(wo, c.Reservations);
        var hash = Canonical.Hash(content);
        if (!string.Equals(hash, c.ContentHash, StringComparison.Ordinal))
            throw DomainException.Conflict("content_changed", "Nội dung khách đã xem khác với dữ liệu trên máy chủ. Cần cho khách xem và ký lại.", new { serverHash = hash, clientHash = c.ContentHash });

        var accepted = c.Decision switch { "accept" => true, "reject" => false, _ => throw DomainException.Invalid("bad_decision", "Quyết định không hợp lệ.") };
        var reason = Clean.Text(c.Reason, 1000, "Lý do");
        if (!accepted && reason == null) throw DomainException.Invalid("reason_required", "Ghi lý do khách từ chối.");
        if (c.Method is not ("drawn-on-technician-device" or "verbal-witnessed")) throw DomainException.Invalid("bad_method", "Phương thức xác nhận không hợp lệ.");
        string? path = null;
        if (accepted && c.Method == "drawn-on-technician-device")
        {
            path = c.SignaturePath;
            if (string.IsNullOrEmpty(path) || path.Length > 60_000 || !PathRule.IsMatch(path)) throw DomainException.Invalid("bad_signature", "Thiếu nét ký hoặc nét ký không hợp lệ.");
        }
        if (accepted && c.Method == "verbal-witnessed" && reason == null) throw DomainException.Invalid("reason_required", "Ghi lý do không ký trên màn hình và người chứng kiến.");
        var t = Unit.Truncate(signedAt);
        if (t > _u.Now.AddMinutes(10)) throw DomainException.Invalid("clock_ahead", "Đồng hồ thiết bị chạy nhanh hơn máy chủ.");
        if (wo.CompletedAt > t) throw DomainException.Invalid("bad_time", "Giờ xác nhận sớm hơn giờ hoàn thành.");

        var existing = await Db.AcceptanceSnapshots.Where(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id).ToListAsync();
        if (existing.Any(x => x.Status == SnapshotStatus.Confirmed)) throw DomainException.Conflict("already_accepted", "Phiếu đã có bản xác nhận. Mở sửa phiếu để tạo bản mới.");
        foreach (var s in existing.Where(x => x.Status != SnapshotStatus.Superseded)) s.Status = SnapshotStatus.Superseded;
        var snap = new AcceptanceSnapshot
        {
            TenantId = A.TenantId, Id = c.SnapshotId, WorkOrderId = wo.Id, VersionNo = existing.Select(x => x.VersionNo).DefaultIfEmpty().Max() + 1,
            Status = accepted ? SnapshotStatus.Confirmed : SnapshotStatus.Rejected, Payload = content, Sha256 = hash, CreatedBy = A.UserId, CreatedAt = _u.Now,
        };
        var conf = new AcceptanceConfirmation
        {
            TenantId = A.TenantId, Id = c.ConfirmationId, WorkOrderId = wo.Id, SnapshotId = snap.Id, Decision = c.Decision, SignerName = Clean.Required(c.SignerName, 160, "Người xác nhận"),
            SignerRole = Clean.Required(c.SignerRole, 160, "Vai trò"), Statement = Clean.Required(c.Statement, 1000, "Tuyên bố đồng ý"), Reason = reason, Method = c.Method,
            SignatureSvgPath = path, SignedAt = t, ReceivedAt = _u.Now, DeviceId = A.DeviceId, ByUserId = A.UserId,
        };
        Db.AcceptanceSnapshots.Add(snap);
        Db.AcceptanceConfirmations.Add(conf);
        _u.Audit(accepted ? "acceptance.confirm" : "acceptance.reject", "snapshot", snap.Id, wo.Id, new { snap.VersionNo, snap.Sha256, conf.SignerName, conf.Method }, t);
        _u.Touch(wo.Id);
        return (snap, conf);
    }
}

public sealed record GatewayResult(string Outcome, string? Reference, string? Message);

/// <summary>Cổng phát hành hóa đơn. Bản này chỉ có cổng mô phỏng, không gọi ra ngoài.</summary>
public interface IInvoiceGateway
{
    string Name { get; }
    bool IsSimulated { get; }
    Task<GatewayResult> Submit(string idempotencyKey, string payload, string? scenario, CancellationToken ct);
    Task<GatewayResult> Lookup(string idempotencyKey, CancellationToken ct);
}

public sealed class SimulatedInvoiceGateway : IInvoiceGateway
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _received = new();
    public string Name => "MO-PHONG";
    public bool IsSimulated => true;
    public int DistinctReceived => _received.Count;

    public Task<GatewayResult> Submit(string key, string payload, string? scenario, CancellationToken ct)
    {
        if (scenario == "reject") return Task.FromResult(new GatewayResult("failed", null, "Mô phỏng: nhà cung cấp từ chối dữ liệu."));
        var reference = _received.GetOrAdd(key, k => "SIM-" + Canonical.Hash(k)[..12].ToUpperInvariant());
        return Task.FromResult(scenario == "timeout" ? new GatewayResult("unknown", null, "Mô phỏng: hết thời gian chờ, chưa rõ kết quả.") : new GatewayResult("received", reference, null));
    }

    public Task<GatewayResult> Lookup(string key, CancellationToken ct)
        => Task.FromResult(_received.TryGetValue(key, out var r) ? new GatewayResult("received", r, null) : new GatewayResult("not_found", null, null));
}

public sealed class Billing
{
    private readonly Unit _u;
    private readonly WorkOrders _orders;
    private readonly IInvoiceGateway _gateway;
    public Billing(Unit u, WorkOrders orders, IInvoiceGateway gateway) { _u = u; _orders = orders; _gateway = gateway; }
    private AppDb Db => _u.Db;
    private Actor A => _u.Actor;

    public async Task<PaymentRecord> AddPayment(Guid workOrderId, PaymentInput c)
    {
        Can.Require(A.Role is Role.Owner or Role.Accountant or Role.Dispatcher);
        var wo = await _orders.Load(workOrderId);
        if (c.Kind is not ("deposit" or "prepayment" or "payment")) throw DomainException.Invalid("bad_kind", "Bản chất khoản thu không hợp lệ.");
        if (c.Amount <= 0 || c.Amount != Math.Round(c.Amount, 0)) throw DomainException.Invalid("bad_amount", "Số tiền phải là số đồng nguyên dương.");
        if (c.ReceivedAt > _u.Now.AddMinutes(10)) throw DomainException.Invalid("bad_time", "Ngày thu không thể ở tương lai.");
        var p = new PaymentRecord { TenantId = A.TenantId, Id = c.Id, WorkOrderId = wo.Id, Kind = c.Kind, Amount = c.Amount, ReceivedAt = Unit.Truncate(c.ReceivedAt), Note = Clean.Text(c.Note, 500, "Ghi chú"), ByUserId = A.UserId, RecordedAt = _u.Now };
        Db.PaymentRecords.Add(p);
        _u.Audit("payment.record", "payment", p.Id, wo.Id, new { p.Kind, p.Amount, p.ReceivedAt });
        _u.Touch(wo.Id);
        return p;
    }

    public async Task<BillingRequest> Load(Guid id)
    {
        Can.Require(Can.Billing(A.Role));
        return await Db.BillingRequests.SingleOrDefaultAsync(x => x.TenantId == A.TenantId && x.Id == id) ?? throw DomainException.NotFound("Không tìm thấy yêu cầu.");
    }

    public async Task<BillingRequest> Create(Guid workOrderId, BillingInput c)
    {
        Can.Require(Can.Billing(A.Role) || Can.Dispatch(A.Role));
        var wo = await _orders.Load(workOrderId);
        if (wo.Status is not (WoStatus.WorkCompleted or WoStatus.Closed) || wo.CompletedAt == null) throw DomainException.Conflict("bad_status", "Phiếu chưa hoàn thành.");
        if (await Db.BillingRequests.AnyAsync(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id && x.Status != BillingStatus.Canceled))
            throw DomainException.Conflict("exists", "Phiếu đã có yêu cầu chuyển kế toán.");
        var quote = await Db.Quotes.Include(x => x.Lines).Where(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id && x.Status == QuoteStatus.Accepted).OrderByDescending(x => x.VersionNo).FirstOrDefaultAsync();
        if (quote == null && wo.Coverage == Coverage.Billable) throw DomainException.Conflict("quote_required", "Phiếu tính phí cần báo giá đã được khách chấp nhận.");
        var signedAt = await (from s in Db.AcceptanceSnapshots join k in Db.AcceptanceConfirmations on new { s.TenantId, S = s.Id } equals new { k.TenantId, S = k.SnapshotId }
                              where s.TenantId == A.TenantId && s.WorkOrderId == wo.Id && s.Status == SnapshotStatus.Confirmed select (DateTimeOffset?)k.SignedAt).FirstOrDefaultAsync();
        var payments = await Db.PaymentRecords.Where(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id).OrderBy(x => x.ReceivedAt).ToListAsync();
        var used = await Db.MaterialMovements.Where(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id).ToListAsync();
        var buyer = new { name = Clean.Required(c.Buyer.Name, 240, "Tên người mua"), taxCode = Clean.Text(c.Buyer.TaxCode, 20, "Mã số thuế"), address = Clean.Required(c.Buyer.Address, 500, "Địa chỉ người mua"), email = Clean.Text(c.Buyer.Email, 200, "Email") };
        if (buyer.taxCode != null && !Regex.IsMatch(buyer.taxCode, @"^\d{10}(-\d{3})?$|^\d{12}$")) throw DomainException.Invalid("bad_tax_code", "Mã số thuế gồm 10 số, 10 số kèm -3 số, hoặc 12 số định danh.");

        var net = used.GroupBy(x => x.Sku).ToDictionary(g => g.Key, g => g.Sum(x => x.Kind == "use" ? x.Quantity : -x.Quantity));
        var quoted = (quote?.Lines ?? new()).Where(l => l.Kind == "material" && l.Sku != null).GroupBy(l => l.Sku!).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        var variances = net.Keys.Union(quoted.Keys).OrderBy(k => k, StringComparer.Ordinal)
            .Select(k => new { sku = k, quoted = quoted.GetValueOrDefault(k), used = net.GetValueOrDefault(k) }).Where(v => v.quoted != v.used).ToList();
        var payload = JsonSerializer.Serialize(new
        {
            schema = "billing-transfer/1",
            workOrder = new { wo.Code, wo.Title, wo.ServiceKind, wo.Coverage },
            buyer,
            quote = quote == null ? null : new { quote.Code, quote.VersionNo, quote.Subtotal, quote.DiscountAmount, quote.TaxAmount, quote.Total, quote.RoundingRule },
            lines = (quote?.Lines ?? new()).OrderBy(l => l.LineNo).Select(l => new { l.LineNo, l.Kind, l.Sku, l.Description, l.Unit, l.Quantity, l.UnitPrice, l.DiscountPercent, l.TaxRate, l.Amount }),
            milestones = Milestones(wo, signedAt, payments),
            variances,
            note = Clean.Text(c.Note, 1000, "Ghi chú"),
        }, Json.Web);
        var b = new BillingRequest
        {
            TenantId = A.TenantId, Id = c.Id, WorkOrderId = wo.Id, Status = BillingStatus.Draft, IdempotencyKey = $"{wo.Code}:{c.Id:N}", Payload = payload, Sha256 = Canonical.Hash(payload),
            CompletedAt = wo.CompletedAt.Value, AcceptedAt = signedAt, CreatedAt = _u.Now, Provider = _gateway.Name,
        };
        Db.BillingRequests.Add(b);
        _u.Audit("billing.create", "billing", b.Id, wo.Id, new { b.Sha256 });
        _u.Touch(wo.Id);
        return b;
    }

    /// <summary>
    /// Nêu các mốc cần kế toán đối chiếu theo Điều 9 NĐ 254/2026/NĐ-CP. Phần mềm không tự chọn ngày lập hóa đơn.
    /// </summary>
    public static List<object> Milestones(WorkOrder wo, DateTimeOffset? signedAt, IEnumerable<PaymentRecord> payments)
    {
        var list = new List<object>();
        foreach (var p in payments.Where(p => p.Kind == "prepayment" || (p.Kind == "payment" && p.ReceivedAt < wo.CompletedAt)))
            list.Add(new { kind = "prepayment", at = p.ReceivedAt, amount = p.Amount, basis = "Điều 9 khoản 2: thu tiền trước hoặc trong khi cung cấp dịch vụ thì thời điểm lập là thời điểm thu tiền." });
        foreach (var p in payments.Where(p => p.Kind == "deposit"))
            list.Add(new { kind = "deposit", at = p.ReceivedAt, amount = p.Amount, basis = "Điều 9 khoản 2: tiền đặt cọc bảo đảm thực hiện hợp đồng được loại trừ. Kế toán xác minh bản chất khoản thu." });
        if (wo.ServiceKind == ServiceKind.Installation)
            list.Add(new { kind = "handover", at = signedAt ?? wo.CompletedAt!.Value, amount = (decimal?)null, basis = "Điều 9 khoản 4 điểm c: xây dựng, lắp đặt theo thời điểm nghiệm thu, bàn giao khối lượng hoàn thành." });
        else
            list.Add(new { kind = "completed", at = wo.CompletedAt!.Value, amount = (decimal?)null, basis = "Điều 9 khoản 2: thời điểm hoàn thành cung cấp dịch vụ, không phân biệt đã thu tiền hay chưa." });
        return list;
    }

    public async Task<BillingRequest> Transition(Guid id, int baseVersion, string action, string? note, string? invoiceNumber, DateOnly? invoiceDate, string? scenario, CancellationToken ct)
    {
        var b = await Load(id);
        if (b.Version != baseVersion) throw DomainException.Conflict("version_conflict", "Yêu cầu đã được cập nhật ở nơi khác.", new { serverVersion = b.Version });
        var text = Clean.Text(note, 1000, "Ghi chú");
        void From(params BillingStatus[] allowed) { if (!allowed.Contains(b.Status)) throw DomainException.Conflict("bad_status", "Thao tác không phù hợp với trạng thái hiện tại.", new { serverStatus = b.Status }); }
        switch (action)
        {
            case "review": From(BillingStatus.Draft); b.Status = BillingStatus.ReadyForReview; break;
            case "approve":
                From(BillingStatus.ReadyForReview);
                using (var doc = JsonDocument.Parse(b.Payload))
                {
                    if (doc.RootElement.GetProperty("lines").EnumerateArray().Any(l => l.GetProperty("taxRate").ValueKind == JsonValueKind.Null))
                        throw DomainException.Invalid("tax_pending", "Còn dòng chưa có thuế suất. Lập lại báo giá với thuế suất đã được kế toán xác định.");
                    if (doc.RootElement.GetProperty("variances").GetArrayLength() > 0 && text == null)
                        throw DomainException.Invalid("variance_note", "Vật tư thực dùng lệch báo giá. Ghi chú kết quả đối chiếu trước khi duyệt.");
                }
                b.Status = BillingStatus.Approved; b.ApprovedAt = _u.Now; break;
            case "submit":
                From(BillingStatus.Approved, BillingStatus.Failed);
                if (_gateway.IsSimulated == false && scenario != null) throw DomainException.Invalid("no_simulation", "Kịch bản mô phỏng chỉ dùng với cổng mô phỏng.");
                b.SubmitAttempts++; b.SubmittedAt ??= _u.Now;
                Apply(b, await _gateway.Submit(b.IdempotencyKey, b.Payload, scenario, ct));
                break;
            case "reconcile":
                // Chưa rõ kết quả thì tra cứu theo khóa, không gửi lại.
                From(BillingStatus.NeedsReconciliation);
                var found = await _gateway.Lookup(b.IdempotencyKey, ct);
                if (found.Outcome == "not_found") { b.Status = BillingStatus.Approved; b.Note = "Nhà cung cấp chưa nhận yêu cầu. Có thể gửi lại cùng khóa."; }
                else Apply(b, found);
                break;
            case "issue":
                From(BillingStatus.Submitted);
                b.InvoiceNumber = Clean.Required(invoiceNumber, 60, "Số hóa đơn đã đối soát");
                b.InvoiceDate = invoiceDate ?? throw DomainException.Invalid("required", "Nhập ngày hóa đơn đã đối soát.");
                if (text == null) throw DomainException.Invalid("required", "Ghi nguồn đối soát hóa đơn.");
                b.Status = BillingStatus.Issued; break;
            case "cancel":
                From(BillingStatus.Draft, BillingStatus.ReadyForReview, BillingStatus.Approved, BillingStatus.Failed);
                if (text == null) throw DomainException.Invalid("required", "Ghi lý do hủy.");
                b.Status = BillingStatus.Canceled; break;
            default: throw DomainException.Invalid("bad_action", "Thao tác không hợp lệ.");
        }
        if (text != null) b.Note = text;
        b.Version++;
        _u.Audit("billing." + action, "billing", b.Id, b.WorkOrderId, new { b.Status, b.ProviderRef, note = text, simulated = _gateway.IsSimulated });
        _u.Touch(b.WorkOrderId);
        return b;
    }

    private static void Apply(BillingRequest b, GatewayResult r)
    {
        b.Status = r.Outcome switch { "received" => BillingStatus.Submitted, "unknown" => BillingStatus.NeedsReconciliation, _ => BillingStatus.Failed };
        if (r.Reference != null) b.ProviderRef = r.Reference;
        b.Note = r.Message;
    }
}
