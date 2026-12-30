using System.Data;
using System.Text.Json;
using FieldService.Api.Domain;
using FieldService.Api.Intake;
using FieldService.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FieldService.Api.Sync;

public sealed record SyncOp(Guid OpId, Guid EntityId, int? BaseVersion, string Type, DateTimeOffset CapturedAt, List<Guid>? DependsOn, JsonElement Payload);
public sealed record PushInput(Guid DeviceId, List<SyncOp> Ops);
public sealed record OpResult(Guid OpId, string Status, string? Code, string? Message, JsonElement? Detail, string? Original);

public sealed class SyncService
{
    public const int MaxOps = 50;
    private readonly Unit _u;
    private readonly AppDb _db;
    private readonly WorkOrders _orders;
    private readonly Quotes _quotes;
    private readonly Acceptance _acceptance;
    private readonly Captures _captures;
    private readonly ILogger<SyncService> _log;

    public SyncService(Unit u, AppDb db, WorkOrders orders, Quotes quotes, Acceptance acceptance, Captures captures, ILogger<SyncService> log)
    { _u = u; _db = db; _orders = orders; _quotes = quotes; _acceptance = acceptance; _captures = captures; _log = log; }

    public async Task<object> Register(Actor a, Guid deviceId, string? name)
        => await _u.Run<object>(a, async () =>
        {
            var d = await _db.Devices.SingleOrDefaultAsync(x => x.TenantId == a.TenantId && x.Id == deviceId);
            if (d != null && d.UserId != a.UserId) throw DomainException.Conflict("device_taken", "Mã thiết bị đã gắn với tài khoản khác.");
            if (d == null)
            {
                _db.Devices.Add(d = new Device { TenantId = a.TenantId, Id = deviceId, UserId = a.UserId, RegisteredAt = _u.Now });
                _u.Audit("device.register", "device", deviceId);
            }
            d.Name = Clean.Text(name, 120, "Tên thiết bị") ?? "Trình duyệt";
            d.LastSeenAt = _u.Now;
            return new { d.Id, d.Name };
        });

    private async Task RequireDevice(Actor a, Guid deviceId)
    {
        if (!await _db.Devices.AnyAsync(x => x.TenantId == a.TenantId && x.Id == deviceId && x.UserId == a.UserId))
            throw new DomainException(403, "unknown_device", "Thiết bị chưa đăng ký cho tài khoản này.");
    }

    private static string Cursor(Guid tenant, long seq) => $"1.{tenant.ToString("N")[..8]}.{seq}";

    private sealed class SyncOrder
    {
        public Guid Id { get; init; }
        public bool Archived { get; init; }
    }

    private IQueryable<SyncOrder> SyncOrders(Actor actor)
    {
        var since = DateTimeOffset.UtcNow.AddDays(-7);
        return _db.WorkOrders.Where(x => x.TenantId == actor.TenantId && (Can.SeeAll(actor.Role) || x.AssigneeUserId == actor.UserId))
            .Select(x => new SyncOrder { Id = x.Id, Archived = WorkOrders.Terminal.Contains(x.Status) && x.UpdatedAt <= since });
    }

    public async Task<object> Bootstrap(Actor a, Guid deviceId, CancellationToken ct)
    {
        await RequireDevice(a, deviceId);
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var seq = await _db.Tenants.Where(x => x.Id == a.TenantId).Select(x => x.FeedSeq).SingleAsync(ct);
        var ids = await SyncOrders(a).Where(x => !x.Archived).Select(x => x.Id).ToListAsync(ct);
        return new { cursor = Cursor(a.TenantId, seq), serverTime = DateTimeOffset.UtcNow, catalog = await Views.Catalog(_db, a, ct), workOrders = await Views.Orders(_db, a, ids, ct) };
    }

    public async Task<object> Pull(Actor a, Guid deviceId, string cursor, CancellationToken ct)
    {
        await RequireDevice(a, deviceId);
        var parts = (cursor ?? "").Split('.');
        if (parts.Length != 3 || parts[0] != "1" || parts[1] != a.TenantId.ToString("N")[..8] || !long.TryParse(parts[2], out var from))
            throw new DomainException(410, "cursor_invalid", "Cần tải lại dữ liệu ca. Hàng đợi trên máy được giữ nguyên.");
        const int page = 200;
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var tenant = await _db.Tenants.AsNoTracking().Where(x => x.Id == a.TenantId).Select(x => new { x.FeedSeq, x.FeedFloor }).SingleAsync(ct);
        if (from < tenant.FeedFloor || from > tenant.FeedSeq) throw new DomainException(410, "cursor_expired", "Cần tải lại dữ liệu ca. Hàng đợi trên máy được giữ nguyên.");
        var rows = await _db.ChangeFeed.AsNoTracking().Where(x => x.TenantId == a.TenantId && x.Seq > from).OrderBy(x => x.Seq).Take(page + 1).ToListAsync(ct);
        var more = rows.Count > page;
        if (more) rows.RemoveAt(page);
        var next = more ? rows[^1].Seq : tenant.FeedSeq;
        var changed = rows.Where(r => r.EntityType == "workOrder" && r.Kind == "upsert").Select(r => r.EntityId).Distinct().ToList();
        // Xóa tệp theo hạn lưu cũng tạo sự kiện cập nhật. Phiếu đã quá hạn chỉ cần gỡ khỏi máy từng nhận nó.
        var assigned = changed.Count == 0 ? new List<SyncOrder>() : await SyncOrders(a).Where(x => changed.Contains(x.Id)).ToListAsync(ct);
        var current = assigned.Where(x => !x.Archived).Select(x => x.Id).ToList();
        var archived = assigned.Where(x => x.Archived).Select(x => x.Id);
        var visible = current.Count == 0 ? new List<object>() : await Views.Orders(_db, a, current, ct);
        // Thu hồi chỉ gửi cho đúng người bị thu hồi, và chỉ khi hiện tại họ không còn được giao phiếu đó.
        var revoked = rows.Where(r => r.Kind == "revoke" && r.AudienceUserId == a.UserId).Select(r => r.EntityId).Distinct().ToList();
        var still = Can.SeeAll(a.Role) ? revoked : await _db.WorkOrders.Where(x => x.TenantId == a.TenantId && revoked.Contains(x.Id) && x.AssigneeUserId == a.UserId).Select(x => x.Id).ToListAsync(ct);
        return new
        {
            cursor = Cursor(a.TenantId, next), hasMore = more, serverTime = DateTimeOffset.UtcNow, workOrders = visible, tombstones = revoked.Except(still).Union(archived),
            catalog = rows.Any(r => r.EntityType == "catalog") ? await Views.Catalog(_db, a, ct) : null,
        };
    }

    public async Task<List<OpResult>> Push(Actor user, PushInput input, CancellationToken ct)
    {
        if (input.Ops.Count > MaxOps) throw DomainException.Invalid("too_many", $"Mỗi lô tối đa {MaxOps} lệnh.");
        await RequireDevice(user, input.DeviceId);
        var a = user with { DeviceId = input.DeviceId };
        var results = new List<OpResult>();
        foreach (var op in input.Ops)
        {
            ct.ThrowIfCancellationRequested();
            results.Add(await One(a, op));
        }
        return results;
    }

    private static string HashOf(SyncOp op) => Canonical.Hash($"{op.EntityId}|{op.BaseVersion}|{op.Type}|{Canonical.Time(op.CapturedAt)}|{op.Payload.GetRawText()}");

    private async Task<OpResult> One(Actor a, SyncOp op)
    {
        var hash = HashOf(op);
        try
        {
            return await _u.Run(a, async () =>
            {
                if (await Seen(a, op, hash) is OpResult old) return old;
                foreach (var dep in op.DependsOn ?? new())
                {
                    var s = await _db.SyncOperations.Where(x => x.TenantId == a.TenantId && x.DeviceId == a.DeviceId && x.OpId == dep).Select(x => x.Status).SingleOrDefaultAsync();
                    if (s == null) return new OpResult(op.OpId, "retryable", "dependency_missing", "Lệnh trước đó chưa tới máy chủ.", null, null);
                    if (s != "applied") return new OpResult(op.OpId, "conflict", "dependency_failed", "Lệnh trước đó chưa được chấp nhận.", JsonSerializer.SerializeToElement(new { dependsOn = dep }, Json.Web), null);
                }
                var detail = await Dispatch(op);
                var r = new OpResult(op.OpId, "applied", null, null, detail == null ? null : JsonSerializer.SerializeToElement(detail, Json.Web), null);
                Store(a, op, hash, r);
                return r;
            });
        }
        catch (DomainException e)
        {
            var status = e.Status switch { 403 => "forbidden", 404 => "forbidden", 409 => "conflict", _ => "invalid" };
            return await Reject(a, op, hash, new OpResult(op.OpId, status, e.Code, e.Message, e.Extra == null ? null : JsonSerializer.SerializeToElement(e.Extra, Json.Web), null));
        }
        catch (JsonException)
        {
            return await Reject(a, op, hash, new OpResult(op.OpId, "invalid", "bad_payload", "Lệnh sai cấu trúc hoặc có trường không được phép.", null, null));
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return await Reject(a, op, hash, new OpResult(op.OpId, "invalid", "duplicate_id", "Mã bản ghi đã tồn tại với nội dung khác.", null, null));
        }
        catch (Exception e) when (e is DbUpdateException or NpgsqlException or TimeoutException)
        {
            // Lỗi tạm thời không được lưu thành kết quả cuối.
            _log.LogWarning("Lệnh đồng bộ {OpId} gặp lỗi tạm thời {Type}", op.OpId, e.GetType().Name);
            return new OpResult(op.OpId, "retryable", "temporary", "Máy chủ bận, sẽ thử lại.", null, null);
        }
    }

    private async Task<OpResult?> Seen(Actor a, SyncOp op, string hash)
    {
        var row = await _db.SyncOperations.SingleOrDefaultAsync(x => x.TenantId == a.TenantId && x.DeviceId == a.DeviceId && x.OpId == op.OpId);
        if (row == null) return null;
        if (row.RequestHash != hash) return new OpResult(op.OpId, "invalid", "op_reused", "Mã lệnh đã dùng cho nội dung khác.", null, null);
        var r = JsonSerializer.Deserialize<OpResult>(row.ResultJson, Json.Web)!;
        return r with { Status = "duplicate", Original = row.Status };
    }

    private Task<OpResult> Reject(Actor a, SyncOp op, string hash, OpResult r)
        => _u.Run(a, async () =>
        {
            if (await Seen(a, op, hash) is OpResult old) return old;
            Store(a, op, hash, r);
            _u.Audit("sync.rejected", "syncOp", op.OpId, null, new { op.Type, r.Status, r.Code, op.EntityId }, op.CapturedAt);
            return r;
        });

    private void Store(Actor a, SyncOp op, string hash, OpResult r)
        => _db.SyncOperations.Add(new SyncOperation
        {
            TenantId = a.TenantId, DeviceId = a.DeviceId!.Value, OpId = op.OpId, UserId = a.UserId, Type = op.Type.Length > 60 ? op.Type[..60] : op.Type, RequestHash = hash, Status = r.Status,
            ResultJson = JsonSerializer.Serialize(r, Json.Web), ReceivedAt = _u.Now,
        });

    private async Task<object?> Dispatch(SyncOp op)
    {
        T P<T>(Func<T, Guid> wo)
        {
            var p = op.Payload.Deserialize<T>(Json.Strict) ?? throw new JsonException();
            if (wo(p) != op.EntityId) throw DomainException.Invalid("entity_mismatch", "Lệnh không khớp với phiếu.");
            return p;
        }
        int V() => op.BaseVersion ?? throw DomainException.Invalid("version_required", "Thiếu phiên bản gốc.");
        var at = op.CapturedAt;
        switch (op.Type)
        {
            case "wo.start": return new { (await _orders.Start(P<OrderStart>(x => x.WorkOrderId), V(), at)).Version };
            case "wo.wait": return new { (await _orders.Wait(P<OrderWait>(x => x.WorkOrderId), V(), at)).Version };
            case "wo.resume": return new { (await _orders.Resume(P<OrderResume>(x => x.WorkOrderId), V(), at)).Version };
            case "wo.complete": return new { (await _orders.Complete(P<OrderComplete>(x => x.WorkOrderId), V(), at)).Version };
            case "wo.amend": return new { (await _orders.Amend(P<OrderAmend>(x => x.WorkOrderId), V(), at)).Version };
            case "note.add": await _orders.AddNote(P<NoteAdd>(x => x.WorkOrderId), at); return null;
            case "checklist.set": return new { (await _orders.SetChecklist(P<ChecklistSet>(x => x.WorkOrderId), V(), at)).Version };
            case "material.use": await _orders.UseMaterial(P<MaterialUse>(x => x.WorkOrderId), at); return null;
            case "material.return": await _orders.ReturnMaterial(P<MaterialReturn>(x => x.WorkOrderId), at); return null;
            case "safety.set": await _orders.SetSafety(P<SafetyFlag>(x => x.WorkOrderId), at); return null;
            case "consent.record": await _orders.RecordConsent(P<ConsentRecord>(x => x.WorkOrderId), at); return null;
            case "consent.withdraw": await _orders.WithdrawConsent(P<ConsentWithdraw>(x => x.WorkOrderId), at); return null;
            case "quote.decide": await _quotes.Decide(P<QuoteDecide>(x => x.WorkOrderId), at); return null;
            case "acceptance.record": var (s, _) = await _acceptance.Record(P<AcceptanceRecord>(x => x.WorkOrderId), at); return new { s.VersionNo, s.Status, s.Sha256 };
            case "capture.submit": await _captures.Submit(P<CaptureSubmit>(x => x.WorkOrderId), at); return null;
            case "extraction.review": await _captures.Review(P<ExtractionReview>(x => x.WorkOrderId), at); return null;
            default: throw DomainException.Invalid("unknown_type", "Loại lệnh không được hỗ trợ.");
        }
    }
}
