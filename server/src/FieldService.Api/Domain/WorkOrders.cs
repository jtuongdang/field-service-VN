using System.Text.Json;
using FieldService.Api.Intake;
using FieldService.Api.Storage;
using Microsoft.EntityFrameworkCore;

namespace FieldService.Api.Domain;

public sealed record ChecklistItem(string Key, string Group, string Label, string Type, string? Unit, bool Required, decimal? Min, decimal? Max);
public sealed record PriceItem(string Sku, string Kind, string Name, string Unit, decimal Price, decimal? TaxRate);

public sealed record CreateOrder(Guid Id, Guid CustomerId, Guid SiteId, Guid? AssetId, Guid? ContractId, string Title, string? Description, string? Priority,
    string? SourceRef, ServiceKind ServiceKind, Coverage Coverage, DateTimeOffset? ScheduledStart, DateTimeOffset? ScheduledEnd);
public sealed record AssignOrder(int BaseVersion, Guid? UserId, DateTimeOffset? ScheduledStart, DateTimeOffset? ScheduledEnd, string? OverrideReason);

public sealed record NoteAdd(Guid Id, Guid WorkOrderId, string Kind, string Text, bool ManualEntry = false);
public sealed record ChecklistSet(Guid WorkOrderId, string ItemKey, string State, string? Value, string? Note);
public sealed record MaterialUse(Guid Id, Guid WorkOrderId, string Sku, string Name, string Unit, decimal Quantity);
public sealed record MaterialReturn(Guid Id, Guid WorkOrderId, Guid ReversalOfId, decimal Quantity);
public sealed record OrderStart(Guid WorkOrderId, Guid VisitId);
public sealed record OrderWait(Guid WorkOrderId, string Kind, string Reason);
public sealed record OrderResume(Guid WorkOrderId);
public sealed record OrderComplete(Guid WorkOrderId, string Summary);
public sealed record OrderAmend(Guid WorkOrderId, string Reason);
public sealed record SafetyFlag(Guid WorkOrderId, bool Stop, string Note);
public sealed record ConsentRecord(Guid Id, Guid WorkOrderId, string Purpose, string NoticeVersion, string SubjectName, bool Granted);
public sealed record ConsentWithdraw(Guid WorkOrderId, Guid ConsentId);

public sealed class WorkOrders
{
    public static readonly WoStatus[] Terminal = { WoStatus.Closed, WoStatus.Canceled };
    private static readonly WoStatus[] Working = { WoStatus.InProgress, WoStatus.WaitingApproval, WoStatus.WaitingParts };
    private static readonly string[] NoteKinds = { "symptom", "diagnosis", "action", "errorCode", "serial", "note", "safety" };
    private static readonly string[] Purposes = { "audio", "photo" };

    private readonly Unit _u;
    public WorkOrders(Unit u) => _u = u;
    private AppDb Db => _u.Db;
    private Actor A => _u.Actor;

    public async Task<WorkOrder> Load(Guid id)
    {
        var wo = await Db.WorkOrders.SingleOrDefaultAsync(x => x.TenantId == A.TenantId && x.Id == id) ?? throw DomainException.NotFound("Không tìm thấy phiếu.");
        if (!Can.SeeAll(A.Role) && wo.AssigneeUserId != A.UserId)
            throw DomainException.Forbidden("Phiếu không còn được giao cho bạn.");
        return wo;
    }

    private static void CheckVersion(WorkOrder wo, int baseVersion)
    {
        if (wo.Version != baseVersion)
            throw DomainException.Conflict("version_conflict", "Phiếu đã được cập nhật ở nơi khác.", new { serverVersion = wo.Version, baseVersion, serverStatus = wo.Status });
    }

    private void Bump(WorkOrder wo) { wo.Version++; wo.UpdatedAt = _u.Now; _u.Touch(wo.Id); }

    private DateTimeOffset DeviceTime(DateTimeOffset at)
    {
        var t = Unit.Truncate(at);
        if (t > _u.Now.AddMinutes(10)) throw DomainException.Invalid("clock_ahead", "Đồng hồ thiết bị chạy nhanh hơn máy chủ. Hãy chỉnh giờ rồi gửi lại.");
        return t;
    }

    // ---- Điều phối ----
    public async Task<WorkOrder> Create(CreateOrder c)
    {
        Can.Require(Can.Dispatch(A.Role));
        if (await Db.WorkOrders.AnyAsync(x => x.TenantId == A.TenantId && x.Id == c.Id)) throw DomainException.Conflict("exists", "Phiếu đã tồn tại.");
        var site = await Db.Sites.SingleOrDefaultAsync(x => x.TenantId == A.TenantId && x.Id == c.SiteId && x.CustomerId == c.CustomerId)
                   ?? throw DomainException.Invalid("bad_site", "Địa điểm không thuộc khách hàng đã chọn.");
        if (c.AssetId is Guid aid && !await Db.Assets.AnyAsync(x => x.TenantId == A.TenantId && x.Id == aid && x.SiteId == site.Id))
            throw DomainException.Invalid("bad_asset", "Thiết bị không thuộc địa điểm đã chọn.");
        if (c.ContractId is Guid kid && !await Db.Contracts.AnyAsync(x => x.TenantId == A.TenantId && x.Id == kid && x.CustomerId == c.CustomerId))
            throw DomainException.Invalid("bad_contract", "Hợp đồng không thuộc khách hàng đã chọn.");
        if (c.Coverage == Coverage.Contract && c.ContractId == null) throw DomainException.Invalid("contract_required", "Chọn hợp đồng khi phiếu tính theo hợp đồng.");
        CheckWindow(c.ScheduledStart, c.ScheduledEnd);
        var template = await Db.ChecklistTemplates.Where(x => x.TenantId == A.TenantId && x.ServiceKind == c.ServiceKind).OrderByDescending(x => x.Version).FirstOrDefaultAsync()
                       ?? throw DomainException.Invalid("no_template", "Chưa có mẫu checklist cho loại dịch vụ này.");
        var wo = new WorkOrder
        {
            TenantId = A.TenantId, Id = c.Id, Code = NextCode(), CustomerId = c.CustomerId, SiteId = c.SiteId, AssetId = c.AssetId, ContractId = c.ContractId,
            ChecklistTemplateId = template.Id, Title = Clean.Required(c.Title, 200, "Tiêu đề"), Description = Clean.Text(c.Description, 4000, "Mô tả"),
            Priority = c.Priority is "low" or "normal" or "high" or "urgent" ? c.Priority : "normal", SourceRef = Clean.Text(c.SourceRef, 200, "Nguồn yêu cầu"),
            ServiceKind = c.ServiceKind, Coverage = c.Coverage, ScheduledStart = c.ScheduledStart?.ToUniversalTime(), ScheduledEnd = c.ScheduledEnd?.ToUniversalTime(),
            Status = c.ScheduledStart == null ? WoStatus.New : WoStatus.Scheduled, CreatedAt = _u.Now, UpdatedAt = _u.Now,
        };
        Db.WorkOrders.Add(wo);
        _u.Audit("workOrder.create", "workOrder", wo.Id, wo.Id, new { wo.Code, wo.Status });
        _u.Touch(wo.Id);
        return wo;
    }

    private string NextCode() => $"PCV-{_u.Now.ToOffset(TimeSpan.FromHours(7)):yy}-{++_u.Tenant.WorkOrderSeq:00000}";

    private static void CheckWindow(DateTimeOffset? s, DateTimeOffset? e)
    {
        if (s == null != (e == null)) throw DomainException.Invalid("bad_window", "Nhập đủ giờ bắt đầu và kết thúc.");
        if (s != null && (e <= s || e - s > TimeSpan.FromDays(7))) throw DomainException.Invalid("bad_window", "Giờ kết thúc phải sau giờ bắt đầu và không quá 7 ngày.");
    }

    public async Task<WorkOrder> Assign(Guid id, AssignOrder c)
    {
        Can.Require(Can.Dispatch(A.Role));
        var wo = await Load(id);
        CheckVersion(wo, c.BaseVersion);
        if (wo.Status is WoStatus.WorkCompleted or WoStatus.Closed or WoStatus.Canceled) throw DomainException.Conflict("bad_status", "Phiếu đã hoàn thành hoặc đã đóng, không thể giao lại.");
        var start = (c.ScheduledStart ?? wo.ScheduledStart)?.ToUniversalTime();
        var end = (c.ScheduledEnd ?? wo.ScheduledEnd)?.ToUniversalTime();
        CheckWindow(start, end);
        var reason = Clean.Text(c.OverrideReason, 500, "Lý do ngoại lệ");
        var before = new { wo.AssigneeUserId, wo.ScheduledStart, wo.ScheduledEnd };

        if (c.UserId is Guid uid)
        {
            if (start == null) throw DomainException.Invalid("schedule_required", "Cần có khung giờ trước khi giao việc.");
            var member = await Db.Memberships.SingleOrDefaultAsync(x => x.TenantId == A.TenantId && x.UserId == uid && x.Active && x.Role == Role.Technician)
                         ?? throw DomainException.Invalid("bad_technician", "Người được giao không phải kỹ thuật viên đang hoạt động.");
            var issues = new List<object>();
            var clash = await Db.WorkOrders.Where(x => x.TenantId == A.TenantId && x.Id != wo.Id && x.AssigneeUserId == uid && !Terminal.Contains(x.Status)
                    && x.Status != WoStatus.WorkCompleted && x.ScheduledStart < end && x.ScheduledEnd > start)
                .Select(x => x.Code).ToListAsync();
            if (clash.Count > 0) issues.Add(new { code = "schedule_overlap", message = $"Trùng khung giờ với {string.Join(", ", clash)}." });
            var refrigerant = wo.AssetId == null ? null : await Db.Assets.Where(x => x.TenantId == A.TenantId && x.Id == wo.AssetId).Select(x => x.Refrigerant).SingleAsync();
            if (refrigerant != null && member.RefrigerantCertificate == null)
                issues.Add(new { code = "missing_certificate", message = $"Thiết bị dùng môi chất {refrigerant}. Hồ sơ kỹ thuật viên chưa có chứng chỉ phù hợp." });
            if (issues.Count > 0 && reason == null)
                throw DomainException.Conflict("assignment_warning", "Cần ghi lý do ngoại lệ trước khi giao.", new { issues });
            if (wo.AssigneeUserId != uid)
            {
                await CloseAssignment(wo);
                Db.Assignments.Add(new Assignment { TenantId = A.TenantId, Id = Guid.NewGuid(), WorkOrderId = wo.Id, UserId = uid, AssignedBy = A.UserId, AssignedAt = _u.Now, OverrideReason = reason });
                wo.AssigneeUserId = uid;
            }
            if (wo.Status is WoStatus.New or WoStatus.Scheduled) wo.Status = WoStatus.Assigned;
        }
        else
        {
            if (Working.Contains(wo.Status) && reason == null) throw DomainException.Invalid("reason_required", "Cần lý do khi thu hồi phiếu đang thực hiện.");
            await CloseAssignment(wo);
            wo.AssigneeUserId = null;
            if (wo.Status == WoStatus.Assigned) wo.Status = WoStatus.Scheduled;
            if (wo.Status == WoStatus.New && start != null) wo.Status = WoStatus.Scheduled;
        }
        wo.ScheduledStart = start; wo.ScheduledEnd = end;
        _u.Audit("workOrder.assign", "workOrder", wo.Id, wo.Id, new { before, after = new { wo.AssigneeUserId, wo.ScheduledStart, wo.ScheduledEnd }, reason });
        Bump(wo);
        return wo;
    }

    private async Task CloseAssignment(WorkOrder wo)
    {
        if (wo.AssigneeUserId is not Guid old) return;
        foreach (var a in await Db.Assignments.Where(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id && x.RevokedAt == null).ToListAsync()) a.RevokedAt = _u.Now;
        _u.Revoke(wo.Id, old);
    }

    public async Task<WorkOrder> Cancel(Guid id, int baseVersion, string? reason, string? materialNote)
    {
        Can.Require(Can.Dispatch(A.Role));
        var wo = await Load(id);
        CheckVersion(wo, baseVersion);
        if (wo.Status is WoStatus.WorkCompleted or WoStatus.Closed or WoStatus.Canceled) throw DomainException.Conflict("bad_status", "Không thể hủy phiếu ở trạng thái này.");
        var net = await Db.MaterialMovements.Where(x => x.TenantId == A.TenantId && x.WorkOrderId == id).SumAsync(x => x.Kind == "use" ? x.Quantity : -x.Quantity);
        var note = Clean.Text(materialNote, 1000, "Đối soát vật tư");
        if (net != 0 && note == null) throw DomainException.Conflict("materials_open", "Phiếu còn vật tư chưa hoàn trả. Ghi kết quả đối soát trước khi hủy.");
        wo.CancelReason = Clean.Required(reason, 500, "Lý do hủy");
        wo.Status = WoStatus.Canceled;
        _u.Audit("workOrder.cancel", "workOrder", wo.Id, wo.Id, new { wo.CancelReason, materialNote = note });
        Bump(wo);
        return wo;
    }

    public async Task<WorkOrder> Close(Guid id, int baseVersion, string? reason)
    {
        Can.Require(Can.Close(A.Role));
        var wo = await Load(id);
        CheckVersion(wo, baseVersion);
        if (wo.Status != WoStatus.WorkCompleted) throw DomainException.Conflict("bad_status", "Chỉ đóng phiếu đã hoàn thành.");
        var confirmed = await Db.AcceptanceSnapshots.AnyAsync(x => x.TenantId == A.TenantId && x.WorkOrderId == id && x.Status == SnapshotStatus.Confirmed);
        var note = Clean.Text(reason, 500, "Lý do đóng");
        if (!confirmed && note == null) throw DomainException.Conflict("not_accepted", "Khách chưa xác nhận nghiệm thu. Ghi lý do nếu vẫn đóng phiếu.");
        wo.Status = WoStatus.Closed;
        _u.Audit("workOrder.close", "workOrder", wo.Id, wo.Id, new { confirmed, reason = note });
        Bump(wo);
        return wo;
    }

    /// <summary>Mở lại tạo phiếu mới có liên kết, không sửa phiếu đã đóng.</summary>
    public async Task<WorkOrder> Reopen(Guid id, Guid newId, string? reason)
    {
        Can.Require(Can.Dispatch(A.Role));
        var old = await Load(id);
        if (old.Status != WoStatus.Closed) throw DomainException.Conflict("bad_status", "Chỉ mở lại phiếu đã đóng.");
        var why = Clean.Required(reason, 500, "Lý do mở lại");
        var wo = await Create(new CreateOrder(newId, old.CustomerId, old.SiteId, old.AssetId, old.ContractId, old.Title, $"Mở lại từ {old.Code}: {why}", old.Priority, old.SourceRef, old.ServiceKind, old.Coverage, null, null));
        wo.ReopenedFromId = old.Id;
        _u.Audit("workOrder.reopen", "workOrder", wo.Id, wo.Id, new { from = old.Code, reason = why });
        _u.Touch(old.Id);
        return wo;
    }

    // ---- Hiện trường (dùng chung cho REST và lệnh đồng bộ) ----
    private void RequireFieldRole()
        => Can.Require(A.Role is Role.Technician or Role.Owner or Role.Dispatcher);

    private async Task<WorkOrder> LoadWorking(Guid id)
    {
        RequireFieldRole();
        var wo = await Load(id);
        if (!Working.Contains(wo.Status)) throw DomainException.Conflict("bad_status", "Phiếu không ở trạng thái đang thực hiện.", new { serverStatus = wo.Status, serverVersion = wo.Version });
        return wo;
    }

    public async Task<WorkOrder> Start(OrderStart c, int baseVersion, DateTimeOffset at)
    {
        RequireFieldRole();
        var wo = await Load(c.WorkOrderId);
        CheckVersion(wo, baseVersion);
        if (wo.Status != WoStatus.Assigned) throw DomainException.Conflict("bad_status", "Phiếu chưa sẵn sàng để bắt đầu.", new { serverStatus = wo.Status, serverVersion = wo.Version });
        var t = DeviceTime(at);
        Db.Visits.Add(new Visit { TenantId = A.TenantId, Id = c.VisitId, WorkOrderId = wo.Id, UserId = A.UserId, StartedAt = t });
        wo.Status = WoStatus.InProgress;
        _u.Audit("workOrder.start", "workOrder", wo.Id, wo.Id, null, t);
        Bump(wo);
        return wo;
    }

    public async Task<WorkOrder> Wait(OrderWait c, int baseVersion, DateTimeOffset at)
    {
        RequireFieldRole();
        var wo = await Load(c.WorkOrderId);
        CheckVersion(wo, baseVersion);
        if (wo.Status != WoStatus.InProgress) throw DomainException.Conflict("bad_status", "Phiếu không ở trạng thái đang thực hiện.", new { serverStatus = wo.Status, serverVersion = wo.Version });
        wo.Status = c.Kind switch { "approval" => WoStatus.WaitingApproval, "parts" => WoStatus.WaitingParts, _ => throw DomainException.Invalid("bad_kind", "Loại chờ không hợp lệ.") };
        wo.WaitReason = Clean.Required(c.Reason, 500, "Lý do chờ");
        _u.Audit("workOrder.wait", "workOrder", wo.Id, wo.Id, new { wo.Status, wo.WaitReason }, at);
        Bump(wo);
        return wo;
    }

    public async Task<WorkOrder> Resume(OrderResume c, int baseVersion, DateTimeOffset at)
    {
        RequireFieldRole();
        var wo = await Load(c.WorkOrderId);
        CheckVersion(wo, baseVersion);
        if (wo.Status is not (WoStatus.WaitingApproval or WoStatus.WaitingParts)) throw DomainException.Conflict("bad_status", "Phiếu không ở trạng thái chờ.", new { serverStatus = wo.Status, serverVersion = wo.Version });
        wo.Status = WoStatus.InProgress; wo.WaitReason = null;
        _u.Audit("workOrder.resume", "workOrder", wo.Id, wo.Id, null, at);
        Bump(wo);
        return wo;
    }

    public async Task<WorkOrder> Complete(OrderComplete c, int baseVersion, DateTimeOffset at)
    {
        RequireFieldRole();
        var wo = await Load(c.WorkOrderId);
        CheckVersion(wo, baseVersion);
        if (wo.Status != WoStatus.InProgress) throw DomainException.Conflict("bad_status", "Phiếu không ở trạng thái đang thực hiện.", new { serverStatus = wo.Status, serverVersion = wo.Version });
        if (wo.SafetyStop) throw DomainException.Conflict("safety_stop", "Phiếu đang dừng vì lý do an toàn.");
        var t = DeviceTime(at);
        var visits = await Db.Visits.Where(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id).ToListAsync();
        if (visits.Any(v => v.StartedAt > t)) throw DomainException.Invalid("bad_time", "Giờ hoàn thành sớm hơn giờ bắt đầu.");
        var items = await Items(wo);
        var done = await Db.ChecklistResults.Where(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id).Select(x => x.ItemKey).ToListAsync();
        var missing = items.Where(i => i.Required && !done.Contains(i.Key)).Select(i => i.Label).ToList();
        if (missing.Count > 0) throw DomainException.Invalid("checklist_incomplete", $"Còn {missing.Count} mục bắt buộc chưa ghi.", new { missing });
        wo.CompletionSummary = Clean.Required(c.Summary, 4000, "Kết quả thực hiện");
        wo.Status = WoStatus.WorkCompleted;
        wo.CompletedAt = t;
        wo.CompletedReceivedAt = _u.Now;
        foreach (var v in visits.Where(v => v.EndedAt == null)) v.EndedAt = t;
        _u.Audit("workOrder.complete", "workOrder", wo.Id, wo.Id, new { completedAt = t, receivedAt = _u.Now }, t);
        Bump(wo);
        return wo;
    }

    /// <summary>Sửa sau khi hoàn thành. Bản đã xác nhận bị thay thế và phải xác nhận lại.</summary>
    public async Task<WorkOrder> Amend(OrderAmend c, int baseVersion, DateTimeOffset at)
    {
        RequireFieldRole();
        var wo = await Load(c.WorkOrderId);
        CheckVersion(wo, baseVersion);
        if (wo.Status != WoStatus.WorkCompleted) throw DomainException.Conflict("bad_status", "Chỉ sửa được phiếu đã hoàn thành và chưa đóng.", new { serverStatus = wo.Status, serverVersion = wo.Version });
        if (await Db.BillingRequests.AnyAsync(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id && x.Status != BillingStatus.Canceled))
            throw DomainException.Conflict("billing_open", "Phiếu đã chuyển kế toán. Kế toán cần hủy yêu cầu trước khi sửa.");
        var reason = Clean.Required(c.Reason, 500, "Lý do sửa");
        foreach (var s in await Db.AcceptanceSnapshots.Where(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id && x.Status != SnapshotStatus.Superseded).ToListAsync())
            s.Status = SnapshotStatus.Superseded;
        wo.Status = WoStatus.InProgress;
        Db.Visits.Add(new Visit { TenantId = A.TenantId, Id = Guid.NewGuid(), WorkOrderId = wo.Id, UserId = A.UserId, StartedAt = wo.CompletedAt ?? _u.Now });
        _u.Audit("workOrder.amend", "workOrder", wo.Id, wo.Id, new { reason }, at);
        Bump(wo);
        return wo;
    }

    public async Task<FieldNote> AddNote(NoteAdd c, DateTimeOffset at, string source = "manual", Guid? extractionId = null)
    {
        var wo = await LoadWorking(c.WorkOrderId);
        if (!NoteKinds.Contains(c.Kind)) throw DomainException.Invalid("bad_kind", "Loại ghi chú không hợp lệ.");
        // Các bản cũ lưu phần sửa gợi ý thành note.add, thiếu cả nguồn lẫn mã lượt.
        // Phân biệt với nhập tay mới và với các trường không có trong biểu mẫu gợi ý.
        if (extractionId == null && !c.ManualEntry && c.Kind is "symptom" or "serial" or "errorCode"
            && await Db.CaptureBundles.AnyAsync(cap => cap.TenantId == A.TenantId && cap.WorkOrderId == wo.Id && cap.AudioAttachmentId != null
                && Db.Attachments.Any(m => m.TenantId == cap.TenantId && m.Id == cap.AudioAttachmentId
                    && (m.Status == MediaStatus.Purged || m.PurgeAfter <= _u.Now ||
                        Db.Consents.Any(k => k.TenantId == m.TenantId && k.Id == m.ConsentId && k.WithdrawnAt != null)))))
            throw DomainException.Conflict("legacy_voice_unverified", "Không xác định được nguồn ghi nhận cũ. Hãy nhập lại từ nguồn còn sử dụng được.");
        var n = new FieldNote
        {
            TenantId = A.TenantId, Id = c.Id, WorkOrderId = wo.Id, Kind = c.Kind, Text = Clean.Required(c.Text, 4000, "Nội dung"), Source = source,
            ExtractionId = extractionId, ByUserId = A.UserId, LocalRecordedAt = DeviceTime(at), ReceivedAt = _u.Now,
        };
        Db.FieldEvidence.Add(n);
        _u.Audit("note.add", "note", n.Id, wo.Id, new { n.Kind, n.Source }, at);
        _u.Touch(wo.Id);
        return n;
    }

    public async Task<List<ChecklistItem>> Items(WorkOrder wo)
        => JsonSerializer.Deserialize<List<ChecklistItem>>(await Db.ChecklistTemplates.Where(x => x.TenantId == wo.TenantId && x.Id == wo.ChecklistTemplateId).Select(x => x.ItemsJson).SingleAsync(), Json.Web)!;

    public async Task<ChecklistResult> SetChecklist(ChecklistSet c, int baseVersion, DateTimeOffset at)
    {
        var wo = await LoadWorking(c.WorkOrderId);
        var item = (await Items(wo)).SingleOrDefault(i => i.Key == c.ItemKey) ?? throw DomainException.Invalid("bad_item", "Mục checklist không thuộc mẫu của phiếu.");
        if (c.State is not ("ok" or "issue" or "na")) throw DomainException.Invalid("bad_state", "Kết quả checklist không hợp lệ.");
        var value = Clean.Text(c.Value, 200, item.Label);
        var note = Clean.Text(c.Note, 1000, "Ghi chú");
        if (item.Type == "number" && c.State != "na")
        {
            if (value == null || !decimal.TryParse(value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d))
                throw DomainException.Invalid("bad_number", $"{item.Label} cần một số đo.");
            if ((item.Min != null && d < item.Min) || (item.Max != null && d > item.Max))
                throw DomainException.Invalid("out_of_range", $"{item.Label} nằm ngoài khoảng nhập {item.Min}–{item.Max} {item.Unit}. Kiểm tra lại đơn vị.");
            value = Canonical.Number(d);
        }
        if (c.State == "na" && item.Required && note == null) throw DomainException.Invalid("note_required", "Ghi lý do khi bỏ qua mục bắt buộc.");
        var row = await Db.ChecklistResults.SingleOrDefaultAsync(x => x.TenantId == A.TenantId && x.WorkOrderId == wo.Id && x.ItemKey == c.ItemKey);
        if ((row?.Version ?? 0) != baseVersion)
            throw DomainException.Conflict("version_conflict", $"Mục “{item.Label}” đã được sửa ở máy khác.",
                new { serverVersion = row?.Version ?? 0, baseVersion, server = row == null ? null : new { row.State, row.Value, row.Note, row.Version } });
        if (row == null) Db.ChecklistResults.Add(row = new ChecklistResult { TenantId = A.TenantId, Id = Guid.NewGuid(), WorkOrderId = wo.Id, ItemKey = c.ItemKey });
        var before = row.Version == 0 ? null : new { row.State, row.Value, row.Note };
        row.State = c.State; row.Value = value; row.Note = note; row.Version++; row.ByUserId = A.UserId; row.RecordedAt = DeviceTime(at);
        _u.Audit("checklist.set", "checklist", row.Id, wo.Id, new { c.ItemKey, before, after = new { row.State, row.Value, row.Note } }, at);
        _u.Touch(wo.Id);
        return row;
    }

    public async Task<MaterialMovement> UseMaterial(MaterialUse c, DateTimeOffset at)
    {
        var wo = await LoadWorking(c.WorkOrderId);
        if (c.Quantity is <= 0 or > 100_000) throw DomainException.Invalid("bad_quantity", "Số lượng phải lớn hơn 0.");
        var m = new MaterialMovement
        {
            TenantId = A.TenantId, Id = c.Id, WorkOrderId = wo.Id, Kind = "use", Sku = Clean.Required(c.Sku, 64, "Mã vật tư"), Name = Clean.Required(c.Name, 240, "Tên vật tư"),
            Unit = Clean.Required(c.Unit, 24, "Đơn vị"), Quantity = decimal.Round(c.Quantity, 4), ByUserId = A.UserId, OccurredAt = DeviceTime(at), ReceivedAt = _u.Now,
        };
        Db.MaterialMovements.Add(m);
        _u.Audit("material.use", "material", m.Id, wo.Id, new { m.Sku, m.Quantity }, at);
        _u.Touch(wo.Id);
        return m;
    }

    /// <summary>Hoàn trả là bút toán đối ứng, không sửa dòng đã ghi.</summary>
    public async Task<MaterialMovement> ReturnMaterial(MaterialReturn c, DateTimeOffset at)
    {
        var wo = await LoadWorking(c.WorkOrderId);
        var src = await Db.MaterialMovements.SingleOrDefaultAsync(x => x.TenantId == A.TenantId && x.Id == c.ReversalOfId && x.WorkOrderId == wo.Id && x.Kind == "use") ?? throw DomainException.NotFound("Không tìm thấy dòng vật tư gốc.");
        var returned = await Db.MaterialMovements.Where(x => x.TenantId == A.TenantId && x.ReversalOfId == src.Id).SumAsync(x => x.Quantity);
        if (c.Quantity <= 0 || returned + c.Quantity > src.Quantity) throw DomainException.Invalid("bad_quantity", "Số lượng hoàn trả vượt số đã dùng.");
        var m = new MaterialMovement
        {
            TenantId = A.TenantId, Id = c.Id, WorkOrderId = wo.Id, Kind = "return", ReversalOfId = src.Id, Sku = src.Sku, Name = src.Name, Unit = src.Unit,
            Quantity = decimal.Round(c.Quantity, 4), ByUserId = A.UserId, OccurredAt = DeviceTime(at), ReceivedAt = _u.Now,
        };
        Db.MaterialMovements.Add(m);
        _u.Audit("material.return", "material", m.Id, wo.Id, new { m.Sku, m.Quantity, of = src.Id }, at);
        _u.Touch(wo.Id);
        return m;
    }

    public async Task<WorkOrder> SetSafety(SafetyFlag c, DateTimeOffset at)
    {
        RequireFieldRole();
        var wo = await Load(c.WorkOrderId);
        if (wo.Status is WoStatus.Closed or WoStatus.Canceled) throw DomainException.Conflict("bad_status", "Phiếu đã đóng.");
        // Kỹ thuật viên dừng được ngay. Gỡ cờ là quyết định của điều phối hoặc chủ đội.
        if (!c.Stop) Can.Require(Can.Dispatch(A.Role));
        wo.SafetyStop = c.Stop;
        wo.SafetyNote = Clean.Required(c.Note, 1000, "Ghi chú an toàn");
        _u.Audit(c.Stop ? "safety.stop" : "safety.clear", "workOrder", wo.Id, wo.Id, new { wo.SafetyNote }, at);
        _u.Touch(wo.Id);
        return wo;
    }

    public async Task<Consent> RecordConsent(ConsentRecord c, DateTimeOffset at)
    {
        RequireFieldRole();
        var wo = await Load(c.WorkOrderId);
        if (!Purposes.Contains(c.Purpose)) throw DomainException.Invalid("bad_purpose", "Mục đích xử lý không hợp lệ.");
        var k = new Consent
        {
            TenantId = A.TenantId, Id = c.Id, WorkOrderId = wo.Id, Purpose = c.Purpose, NoticeVersion = Clean.Required(c.NoticeVersion, 40, "Phiên bản thông báo"),
            SubjectName = Clean.Required(c.SubjectName, 160, "Người đồng ý"), Granted = c.Granted, ByUserId = A.UserId, RecordedAt = DeviceTime(at),
        };
        Db.Consents.Add(k);
        _u.Audit("consent.record", "consent", k.Id, wo.Id, new { k.Purpose, k.Granted, k.NoticeVersion }, at);
        _u.Touch(wo.Id);
        return k;
    }

    public async Task<Consent> WithdrawConsent(ConsentWithdraw c, DateTimeOffset at)
    {
        var wo = await Load(c.WorkOrderId);
        var k = await Db.Consents.SingleOrDefaultAsync(x => x.TenantId == A.TenantId && x.Id == c.ConsentId && x.WorkOrderId == wo.Id) ?? throw DomainException.NotFound();
        k.WithdrawnAt ??= _u.Now;
        // NĐ 356/2025 Điều 5 khoản 2: thực hiện trong 15 ngày. Tệp vào lịch xóa, hồ sơ chứng từ đã ký giữ nguyên.
        var files = await Db.Attachments.Where(x => x.TenantId == A.TenantId && x.ConsentId == k.Id).ToListAsync();
        foreach (var m in files)
            if (m.PurgeAfter == null || m.PurgeAfter > _u.Now) m.PurgeAfter = _u.Now;
        // Dọn dữ liệu đọc được qua API trong cùng giao dịch. Worker xóa tệp trên đĩa sau.
        var audio = files.Where(m => m.Kind == "audio").Select(m => (Guid?)m.Id).ToArray();
        if (audio.Length > 0)
            await Captures.RemoveAudioEvidence(_u, audio, default);
        _u.Audit("consent.withdraw", "consent", k.Id, wo.Id, null, at);
        _u.Touch(wo.Id);
        return k;
    }
}
