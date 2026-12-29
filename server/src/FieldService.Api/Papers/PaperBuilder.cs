using System.Globalization;
using System.Text.Json;
using FieldService.Api.Domain;
using FieldService.Api.Media;
using FieldService.Api.Storage;
using Microsoft.EntityFrameworkCore;

namespace FieldService.Api.Papers;

public sealed class PaperBuilder
{
    public const string Template = "fsvn-2026.1";
    private readonly AppDb _db;
    private readonly WorkOrders _orders;
    private readonly MediaStore _media;
    private readonly Unit _u;
    public PaperBuilder(AppDb db, WorkOrders orders, MediaStore media, Unit u) { _db = db; _orders = orders; _media = media; _u = u; }

    /// <summary>Dựng tài liệu trong một giao dịch có kiểm quyền theo từng loại, đồng thời ghi nhật ký xuất.</summary>
    public Task<Paper> Build(Actor a, string kind, Guid id, string format) => _u.Run(a, async () =>
    {
        var (paper, wo) = kind switch
        {
            "work-order" => await WorkOrderPaper(id),
            "incident" => await Incident(id),
            "quote" => await QuotePaper(id),
            "acceptance" => await AcceptancePaper(id),
            "materials" => await Materials(id),
            "billing" => await BillingPaper(id),
            _ => throw DomainException.NotFound("Loại tài liệu không hợp lệ."),
        };
        if (format != "html") _u.Audit("document.export", "document", id, wo, new { kind, format, paper.Code, paper.Version, template = Template });
        return paper;
    });

    private Paper Make(string kind, string title, string code, string version, string? banner, List<Block> blocks, string? sha = null)
    {
        var t = _u.Tenant;
        var info = string.Join(" · ", new[] { t.Address, t.TaxCode == null ? null : "MST " + t.TaxCode, t.Phone == null ? null : "ĐT " + t.Phone }.Where(x => !string.IsNullOrEmpty(x)));
        return new Paper(kind, title, code, version, banner, t.Name, info, _u.Now, blocks, sha);
    }

    private static string Service(ServiceKind k) => k switch { ServiceKind.Maintenance => "Bảo trì", ServiceKind.Repair => "Sửa chữa", _ => "Lắp đặt" };
    private static string Cover(Coverage c) => c switch { Coverage.Billable => "Tính phí", Coverage.Warranty => "Bảo hành", _ => "Theo hợp đồng" };
    private static string State(string s) => s switch { "ok" => "Đạt", "issue" => "Cần xử lý", _ => "Không áp dụng" };
    private static decimal Dec(string s) => decimal.Parse(s, CultureInfo.InvariantCulture);
    private static string? S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static object? D(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;

    private async Task<List<(string, object?)>> Head(WorkOrder wo)
    {
        var c = await _db.Customers.SingleAsync(x => x.TenantId == wo.TenantId && x.Id == wo.CustomerId);
        var s = await _db.Sites.SingleAsync(x => x.TenantId == wo.TenantId && x.Id == wo.SiteId);
        var asset = wo.AssetId == null ? null : await _db.Assets.SingleAsync(x => x.TenantId == wo.TenantId && x.Id == wo.AssetId);
        var tech = wo.AssigneeUserId == null ? null : await _db.Users.Where(x => x.Id == wo.AssigneeUserId).Select(x => x.Name).SingleAsync();
        var contract = wo.ContractId == null ? null : await _db.Contracts.Where(x => x.TenantId == wo.TenantId && x.Id == wo.ContractId).Select(x => x.Code).SingleAsync();
        return new()
        {
            ("Số phiếu", wo.Code),
            ("Khách hàng", c.Name),
            ("Địa điểm", $"{s.Name}, {s.Address}"),
            ("Thiết bị", asset == null ? null : string.Join(" · ", new[] { asset.Code, asset.Name, asset.Model, asset.Serial == null ? null : "S/N " + asset.Serial }.Where(x => x != null))),
            ("Loại dịch vụ", $"{Service(wo.ServiceKind)} · {Cover(wo.Coverage)}"),
            ("Hợp đồng", contract),
            ("Lịch hẹn", wo.ScheduledStart == null ? null : $"{Vn.Time(wo.ScheduledStart.Value)} đến {Vn.Time(wo.ScheduledEnd!.Value)}"),
            ("Người thực hiện", tech),
        };
    }

    private static Signatures Blank(params string[] roles) => new(roles.Select(r => (r, (string?)null, (string?)null, (string?)null)).ToList());

    private static Grid ChecklistGrid(IEnumerable<(string Group, string Label, string? Unit, string State, string? Value, string? Note)> rows)
        => new("Checklist", new[] { ("Nhóm", Col.Text, 16), ("Hạng mục", Col.Text, 34), ("Kết quả", Col.Text, 14), ("Số đo", Col.Text, 14), ("Ghi chú", Col.Text, 22) },
            rows.Select(r => new object?[] { r.Group, r.Label, r.State, r.Value == null ? null : r.Value.Replace('.', ',') + (r.Unit == null ? "" : " " + r.Unit), r.Note }).ToList());

    private async Task<Photos?> PhotoBlock(Guid tenant, IReadOnlyCollection<Guid> ids)
    {
        var list = new List<(string, byte[], string?)>();
        foreach (var m in await _db.Attachments.Where(x => x.TenantId == tenant && ids.Contains(x.Id) && x.Status == MediaStatus.Ready && x.Kind != "audio").OrderBy(x => x.CapturedAt).Take(12).ToListAsync())
            list.Add((m.Mime, await _media.ForProcessing(m), m.Caption));
        return list.Count == 0 ? null : new Photos(list);
    }

    private async Task<(Paper, Guid)> WorkOrderPaper(Guid id)
    {
        var wo = await _orders.Load(id);
        var items = await _orders.Items(wo);
        var res = await _db.ChecklistResults.Where(x => x.TenantId == wo.TenantId && x.WorkOrderId == id).ToDictionaryAsync(x => x.ItemKey);
        var blocks = new List<Block> { new Fields(await Head(wo)), new Heading("Nội dung công việc"), new Para(wo.Title, true) };
        if (wo.Description != null) blocks.Add(new Para(wo.Description));
        blocks.Add(new Heading("Hạng mục kiểm tra"));
        blocks.Add(ChecklistGrid(items.Select(i => { var r = res.GetValueOrDefault(i.Key); return (i.Group, i.Label, i.Unit, r == null ? "" : State(r.State), r?.Value, r?.Note); })));
        blocks.Add(Blank("Người giao việc", "Người thực hiện"));
        return (Make("work-order", "PHIẾU CÔNG VIỆC", wo.Code, wo.Version.ToString(CultureInfo.InvariantCulture), "Bản nội bộ, không thể hiện giá", blocks), wo.Id);
    }

    private async Task<(Paper, Guid)> Incident(Guid id)
    {
        var wo = await _orders.Load(id);
        var notes = await _db.FieldEvidence.Where(x => x.TenantId == wo.TenantId && x.WorkOrderId == id).OrderBy(x => x.LocalRecordedAt).ToListAsync();
        static string Kind(string k) => k switch { "symptom" => "Triệu chứng", "errorCode" => "Mã lỗi", "diagnosis" => "Nhận định", "action" => "Xử lý", "serial" => "Serial đọc được", "safety" => "An toàn", _ => "Ghi chú" };
        var blocks = new List<Block>
        {
            new Fields(await Head(wo)), new Heading("Ghi nhận tại hiện trường"),
            new Grid("Ghi nhận", new[] { ("Thời gian", Col.Date, 24), ("Loại", Col.Text, 18), ("Nội dung", Col.Text, 42), ("Nguồn", Col.Text, 16) },
                notes.Select(n => new object?[] { n.LocalRecordedAt, Kind(n.Kind), n.Text, n.Source == "ai-reviewed" ? "Gợi ý AI, người duyệt" : "Nhập tay" }).ToList()),
        };
        if (wo.SafetyNote != null) { blocks.Add(new Heading("An toàn")); blocks.Add(new Para((wo.SafetyStop ? "Đang dừng công việc. " : "") + wo.SafetyNote)); }
        blocks.Add(Blank("Người ghi nhận"));
        var ids = await _db.Attachments.Where(x => x.TenantId == wo.TenantId && x.WorkOrderId == id && x.InReport).Select(x => x.Id).ToListAsync();
        if (await PhotoBlock(wo.TenantId, ids) is Photos p) { blocks.Add(new Heading("Phụ lục ảnh")); blocks.Add(p); }
        return (Make("incident", "PHIẾU GHI NHẬN SỰ CỐ", wo.Code, wo.Version.ToString(CultureInfo.InvariantCulture), null, blocks), wo.Id);
    }

    private async Task<(Paper, Guid)> QuotePaper(Guid id)
    {
        var q = await _db.Quotes.Include(x => x.Lines).SingleOrDefaultAsync(x => x.TenantId == _u.Actor.TenantId && x.Id == id) ?? throw DomainException.NotFound("Không tìm thấy báo giá.");
        var wo = await _orders.Load(q.WorkOrderId);
        if (!Can.SeeAll(_u.Actor.Role) && q.Status is QuoteStatus.Draft or QuoteStatus.Superseded) throw DomainException.Forbidden();
        var head = await Head(wo);
        head.RemoveAll(x => x.Item1 is "Lịch hẹn" or "Người thực hiện");
        head.Add(("Hiệu lực đến", q.ValidUntil));
        var lines = q.Lines.OrderBy(l => l.LineNo).ToList();
        var pending = lines.Any(l => l.TaxRate == null);
        var totals = new List<(string, object?)> { ("Tạm tính", q.Subtotal) };
        if (q.DiscountAmount > 0) totals.Add(("Giảm giá", -q.DiscountAmount));
        totals.Add((pending ? "Thuế (chưa gồm dòng chờ kế toán xác định)" : "Thuế", q.TaxAmount));
        totals.Add(("Tổng cộng", q.Total));
        var blocks = new List<Block>
        {
            new Fields(head), new Heading("Chi tiết báo giá"),
            new Grid("Báo giá", new[] { ("STT", Col.Number, 7), ("Diễn giải", Col.Text, 31), ("ĐVT", Col.Text, 8), ("SL", Col.Number, 8), ("Đơn giá", Col.Money, 14), ("CK", Col.Percent, 7), ("Thuế", Col.Percent, 9), ("Thành tiền", Col.Money, 16) },
                lines.Select(l => new object?[] { (decimal)l.LineNo, l.Description + (l.Sku == null ? "" : $" ({l.Sku})"), l.Unit, l.Quantity, l.UnitPrice, l.DiscountPercent, l.TaxRate, l.Amount }).ToList(), totals),
            new Para("Bằng chữ: " + Vn.Words(q.Total) + "."),
        };
        if (q.PaymentTerms != null) { blocks.Add(new Heading("Điều kiện thanh toán")); blocks.Add(new Para(q.PaymentTerms)); }
        if (q.WarrantyTerms != null) { blocks.Add(new Heading("Bảo hành")); blocks.Add(new Para(q.WarrantyTerms)); }
        var approver = q.ApprovedBy == null ? null : await _db.Users.Where(x => x.Id == q.ApprovedBy).Select(x => x.Name).SingleAsync();
        var decided = q.DecidedAt == null ? null : (q.Status == QuoteStatus.Rejected ? "Từ chối " : "Đồng ý ") + Vn.Time(q.DecidedAt.Value);
        blocks.Add(new Signatures(new List<(string, string?, string?, string?)>
        {
            ("Đại diện nhà cung cấp", approver, null, q.ApprovedAt == null ? null : "Duyệt " + Vn.Time(q.ApprovedAt.Value)),
            ("Đại diện khách hàng", q.DecidedByName, null, decided),
        }));
        var banner = q.Status switch { QuoteStatus.Draft => "DỰ THẢO", QuoteStatus.Superseded => "ĐÃ ĐƯỢC THAY BẰNG PHIÊN BẢN MỚI", QuoteStatus.Rejected => "KHÁCH HÀNG KHÔNG CHẤP NHẬN", _ => null };
        return (Make("quote", "BÁO GIÁ DỊCH VỤ", q.Code, q.VersionNo.ToString(CultureInfo.InvariantCulture), banner, blocks), wo.Id);
    }

    private async Task<(Paper, Guid)> AcceptancePaper(Guid id)
    {
        var s = await _db.AcceptanceSnapshots.SingleOrDefaultAsync(x => x.TenantId == _u.Actor.TenantId && x.Id == id) ?? throw DomainException.NotFound("Không tìm thấy biên bản.");
        var wo = await _orders.Load(s.WorkOrderId);
        if (Canonical.Hash(s.Payload) != s.Sha256) throw new DomainException(500, "integrity", "Bản chốt không khớp mã băm. Không xuất tài liệu.");
        var k = await _db.AcceptanceConfirmations.SingleAsync(x => x.TenantId == s.TenantId && x.SnapshotId == s.Id);
        using var doc = JsonDocument.Parse(s.Payload);
        var r = doc.RootElement;
        static object? T(string? v) => v == null ? null : DateTimeOffset.Parse(v, CultureInfo.InvariantCulture);
        var w = r.GetProperty("workOrder"); var c = r.GetProperty("customer"); var a = r.GetProperty("asset"); var q = r.GetProperty("quote");
        var blocks = new List<Block>
        {
            new Fields(new List<(string, object?)>
            {
                ("Số phiếu", S(w, "code")), ("Khách hàng", S(c, "name")), ("Địa điểm", $"{S(c, "site")}, {S(c, "address")}"),
                ("Thiết bị", a.ValueKind == JsonValueKind.Null ? null : string.Join(" · ", new[] { S(a, "code"), S(a, "name"), S(a, "model"), S(a, "serial") is string sn ? "S/N " + sn : null }.Where(x => x != null))),
                ("Người thực hiện", S(r, "technician")), ("Bắt đầu", T(S(r, "startedAt"))), ("Hoàn thành", T(S(r, "completedAt"))),
                ("Báo giá liên quan", q.ValueKind == JsonValueKind.Null ? null : $"{S(q, "code")} phiên bản {S(q, "version")}, tổng {Vn.Money(Dec(S(q, "total")!))}"),
            }),
            new Heading("Phạm vi và kết quả thực hiện"), new Para(S(w, "title")!, true), new Para(S(r, "summary") ?? ""),
            new Heading("Kết quả kiểm tra"),
            ChecklistGrid(r.GetProperty("checklist").EnumerateArray().Select(i => (S(i, "group")!, S(i, "label")!, S(i, "unit"), State(S(i, "state")!), S(i, "value"), S(i, "note"))).ToList()),
        };
        if (r.GetProperty("materials").GetArrayLength() > 0)
        {
            blocks.Add(new Heading("Vật tư đã dùng"));
            blocks.Add(new Grid("Vật tư", new[] { ("Mã", Col.Text, 20), ("Tên vật tư", Col.Text, 50), ("ĐVT", Col.Text, 12), ("Số lượng", Col.Number, 18) },
                r.GetProperty("materials").EnumerateArray().Select(m => new object?[] { S(m, "sku"), S(m, "name"), S(m, "unit"), Dec(S(m, "quantity")!) }).ToList()));
        }
        blocks.Add(new Heading("Ý kiến và bảo lưu của khách hàng"));
        blocks.Add(new Para(S(r, "reservations") ?? "Không có."));
        blocks.Add(new Heading("Xác nhận"));
        blocks.Add(new Para(k.Statement, KeepNext: true));
        if (k.Reason != null) blocks.Add(new Para((k.Decision == "reject" ? "Lý do từ chối: " : "Ghi chú xác nhận: ") + k.Reason, KeepNext: true));
        blocks.Add(new Signatures(new List<(string, string?, string?, string?)>
        {
            ("Người thực hiện", S(r, "technician"), null, null),
            ("Đại diện khách hàng", $"{k.SignerName}, {k.SignerRole}", k.SignatureSvgPath, $"{(k.Decision == "accept" ? "Xác nhận" : "Từ chối")} {Vn.Time(k.SignedAt)} (giờ thiết bị). Máy chủ nhận {Vn.Time(k.ReceivedAt)}"),
        }));
        var ids = r.GetProperty("photos").EnumerateArray().Select(p => Guid.Parse(S(p, "id")!)).ToList();
        if (ids.Count > 0)
        {
            blocks.Add(new Heading("Phụ lục ảnh"));
            var ph = await PhotoBlock(s.TenantId, ids);
            if (ph != null) blocks.Add(ph);
            var absent = ids.Count - (ph?.Items.Count ?? 0);
            if (absent > 0) blocks.Add(new Para($"{absent} ảnh không kèm theo do giới hạn phụ lục hoặc đã xóa theo lịch lưu giữ."));
        }
        var banner = s.Status switch { SnapshotStatus.Superseded => "ĐÃ ĐƯỢC THAY BẰNG PHIÊN BẢN MỚI", SnapshotStatus.Rejected => "KHÁCH HÀNG TỪ CHỐI XÁC NHẬN", SnapshotStatus.Confirmed => null, _ => "DỰ THẢO" };
        return (Make("acceptance", "BIÊN BẢN HOÀN THÀNH VÀ XÁC NHẬN DỊCH VỤ", wo.Code, s.VersionNo.ToString(CultureInfo.InvariantCulture), banner, blocks, s.Sha256), wo.Id);
    }

    private async Task<(Paper, Guid)> Materials(Guid id)
    {
        var wo = await _orders.Load(id);
        var rows = await _db.MaterialMovements.Where(x => x.TenantId == wo.TenantId && x.WorkOrderId == id).OrderBy(x => x.OccurredAt).ToListAsync();
        var blocks = new List<Block>
        {
            new Fields(await Head(wo)), new Heading("Giao dịch vật tư"),
            new Grid("Vật tư", new[] { ("Thời gian", Col.Date, 24), ("Giao dịch", Col.Text, 12), ("Mã hàng", Col.Text, 16), ("Tên vật tư", Col.Text, 28), ("ĐVT", Col.Text, 8), ("Số lượng", Col.Number, 12) },
                rows.Select(m => new object?[] { m.OccurredAt, m.Kind == "use" ? "Dùng" : "Hoàn trả", m.Sku, m.Name, m.Unit, m.Kind == "use" ? m.Quantity : -m.Quantity }).ToList()),
            new Para("Phiếu ghi nhận vật tư theo công việc. Chưa thay cho sổ kho."),
            Blank("Người giao", "Người nhận"),
        };
        return (Make("materials", "PHIẾU VẬT TƯ", wo.Code, wo.Version.ToString(CultureInfo.InvariantCulture), null, blocks), wo.Id);
    }

    private async Task<(Paper, Guid)> BillingPaper(Guid id)
    {
        Can.Require(Can.Billing(_u.Actor.Role));
        var b = await _db.BillingRequests.SingleOrDefaultAsync(x => x.TenantId == _u.Actor.TenantId && x.Id == id) ?? throw DomainException.NotFound("Không tìm thấy yêu cầu.");
        using var doc = JsonDocument.Parse(b.Payload);
        var r = doc.RootElement; var buyer = r.GetProperty("buyer"); var q = r.GetProperty("quote");
        var blocks = new List<Block>
        {
            new Fields(new List<(string, object?)>
            {
                ("Phiếu công việc", S(r.GetProperty("workOrder"), "code")), ("Người mua", S(buyer, "name")), ("Mã số thuế / định danh", S(buyer, "taxCode") ?? "Chưa có, cần xác minh"),
                ("Địa chỉ", S(buyer, "address")), ("Hoàn thành dịch vụ", b.CompletedAt), ("Khách xác nhận", b.AcceptedAt), ("Lập yêu cầu", b.CreatedAt), ("Kế toán duyệt", b.ApprovedAt), ("Gửi yêu cầu", b.SubmittedAt),
                ("Khóa đối soát", b.IdempotencyKey), ("Hóa đơn đã đối soát", b.InvoiceNumber == null ? null : $"{b.InvoiceNumber} ngày {Vn.Date(b.InvoiceDate!.Value)}"),
            }),
            new Heading("Mốc nghiệp vụ cần đối chiếu"),
            new Grid("Mốc", new[] { ("Thời điểm", Col.Date, 24), ("Số tiền", Col.Money, 16), ("Căn cứ cần kế toán xem", Col.Text, 60) },
                r.GetProperty("milestones").EnumerateArray().Select(m => new object?[] { m.GetProperty("at").GetDateTimeOffset(), D(m, "amount"), S(m, "basis") }).ToList()),
        };
        var lines = r.GetProperty("lines");
        if (lines.GetArrayLength() > 0)
        {
            blocks.Add(new Heading("Danh mục dịch vụ"));
            blocks.Add(new Grid("Danh mục", new[] { ("STT", Col.Number, 7), ("Diễn giải", Col.Text, 37), ("ĐVT", Col.Text, 8), ("SL", Col.Number, 8), ("Đơn giá", Col.Money, 14), ("Thuế", Col.Percent, 9), ("Thành tiền", Col.Money, 17) },
                lines.EnumerateArray().Select(l => new[] { D(l, "lineNo"), S(l, "description"), S(l, "unit"), D(l, "quantity"), D(l, "unitPrice"), D(l, "taxRate"), D(l, "amount") }).ToList(),
                new List<(string, object?)> { ("Tạm tính", D(q, "subtotal")), ("Giảm giá", D(q, "discountAmount")), ("Thuế", D(q, "taxAmount")), ("Tổng cộng", D(q, "total")) }));
        }
        else blocks.Add(new Para("Phiếu bảo hành hoặc theo hợp đồng, không có dòng tính phí. Kế toán xác định nghĩa vụ lập hóa đơn."));
        if (r.GetProperty("variances").GetArrayLength() > 0)
        {
            blocks.Add(new Heading("Chênh lệch vật tư"));
            blocks.Add(new Grid("Chênh lệch", new[] { ("Mã hàng", Col.Text, 40), ("Theo báo giá", Col.Number, 30), ("Thực dùng", Col.Number, 30) },
                r.GetProperty("variances").EnumerateArray().Select(v => new[] { S(v, "sku"), D(v, "quoted"), D(v, "used") }).ToList()));
        }
        if (b.Note != null) { blocks.Add(new Heading("Ghi chú")); blocks.Add(new Para(b.Note)); }
        blocks.Add(Blank("Người lập", "Kế toán"));
        return (Make("billing", "PHIẾU CHUYỂN DỮ LIỆU LẬP HÓA ĐƠN", S(r.GetProperty("workOrder"), "code")!, b.Version.ToString(CultureInfo.InvariantCulture), "DỮ LIỆU CHUYỂN KẾ TOÁN, KHÔNG PHẢI HÓA ĐƠN", blocks, b.Sha256), b.WorkOrderId);
    }
}
