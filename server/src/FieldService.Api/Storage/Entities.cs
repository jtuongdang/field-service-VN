namespace FieldService.Api.Storage;

public enum Role { Owner, Dispatcher, Technician, Supervisor, Accountant }
public enum WoStatus { New, Scheduled, Assigned, InProgress, WaitingApproval, WaitingParts, WorkCompleted, Closed, Canceled }
public enum ServiceKind { Maintenance, Repair, Installation }
public enum Coverage { Billable, Warranty, Contract }
public enum QuoteStatus { Draft, Approved, Accepted, Rejected, Superseded }
public enum SnapshotStatus { Draft, PendingSync, Confirmed, Rejected, Superseded }
public enum BillingStatus { Draft, ReadyForReview, Approved, Submitted, Issued, NeedsReconciliation, Failed, Canceled }
public enum MediaStatus { Pending, Ready, Rejected, Purged }
public enum RunStatus { Queued, Running, NeedsReview, NeedsManual, Failed, Reviewed }

public interface ITenantOwned { Guid TenantId { get; set; } }

public abstract class TenantEntity : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
}

// ---- Identity ----
public class Tenant
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string? TaxCode { get; set; }
    public string? Phone { get; set; }
    public long FeedSeq { get; set; }
    public long FeedFloor { get; set; }
    public int WorkOrderSeq { get; set; }
    public int QuoteSeq { get; set; }
}

public class User
{
    public Guid Id { get; set; }
    public string Login { get; set; } = "";
    public string Name { get; set; } = "";
    public string PasswordHash { get; set; } = "";
}

public class Membership : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Role Role { get; set; }
    public bool Active { get; set; } = true;
    public string? Skills { get; set; }
    /// <summary>Chứng chỉ xử lý môi chất lạnh, Điều 28 khoản 4 Nghị định 06/2022 (hợp nhất 112/VBHN-BNNMT).</summary>
    public string? RefrigerantCertificate { get; set; }
    public User User { get; set; } = null!;
}

public class Device : TenantEntity
{
    public Guid UserId { get; set; }
    public string Name { get; set; } = "";
    public DateTimeOffset RegisteredAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
}

// ---- Catalog ----
public class Customer : TenantEntity
{
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public string? TaxCode { get; set; }
    public string? BillingAddress { get; set; }
}

public class Site : TenantEntity
{
    public Guid CustomerId { get; set; }
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string? AccessNote { get; set; }
}

public class Asset : TenantEntity
{
    public Guid SiteId { get; set; }
    public string Code { get; set; } = "";
    public string QrToken { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Model { get; set; }
    public string? Serial { get; set; }
    public decimal? CoolingKw { get; set; }
    public string? Refrigerant { get; set; }
}

public class Contract : TenantEntity
{
    public Guid CustomerId { get; set; }
    public string Code { get; set; } = "";
    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }
    public string Scope { get; set; } = "";
}

public class ChecklistTemplate : TenantEntity
{
    public string Name { get; set; } = "";
    public int Version { get; set; }
    public ServiceKind ServiceKind { get; set; }
    public string ItemsJson { get; set; } = "[]";
}

public class PriceListVersion : TenantEntity
{
    public string Name { get; set; } = "";
    public int Version { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public string ItemsJson { get; set; } = "[]";
}

// ---- Field ----
public class WorkOrder : TenantEntity
{
    public string Code { get; set; } = "";
    public Guid CustomerId { get; set; }
    public Guid SiteId { get; set; }
    public Guid? AssetId { get; set; }
    public Guid? ContractId { get; set; }
    public Guid ChecklistTemplateId { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string Priority { get; set; } = "normal";
    public string? SourceRef { get; set; }
    public ServiceKind ServiceKind { get; set; }
    public Coverage Coverage { get; set; }
    public WoStatus Status { get; set; }
    public string? WaitReason { get; set; }
    public DateTimeOffset? ScheduledStart { get; set; }
    public DateTimeOffset? ScheduledEnd { get; set; }
    public Guid? AssigneeUserId { get; set; }
    public bool SafetyStop { get; set; }
    public string? SafetyNote { get; set; }
    public string? CompletionSummary { get; set; }
    /// <summary>Thời điểm hoàn thành nghiệp vụ do thiết bị ghi. Không bị dời khi đồng bộ muộn.</summary>
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? CompletedReceivedAt { get; set; }
    public string? CancelReason { get; set; }
    public Guid? ReopenedFromId { get; set; }
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class Assignment : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public Guid UserId { get; set; }
    public Guid AssignedBy { get; set; }
    public string? OverrideReason { get; set; }
    public DateTimeOffset AssignedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public class Visit : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
}

public class ChecklistResult : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public string ItemKey { get; set; } = "";
    public string State { get; set; } = "";
    public string? Value { get; set; }
    public string? Note { get; set; }
    public int Version { get; set; }
    public Guid ByUserId { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}

public class MaterialMovement : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public string Kind { get; set; } = "use";
    public Guid? ReversalOfId { get; set; }
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal Quantity { get; set; }
    public Guid ByUserId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}

public class FieldNote : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public string Kind { get; set; } = "note";
    public string Text { get; set; } = "";
    /// <summary>manual | ai-reviewed. Giá trị do AI gợi ý chỉ được ghi sau khi người dùng duyệt.</summary>
    public string Source { get; set; } = "manual";
    public Guid? ExtractionId { get; set; }
    public Guid ByUserId { get; set; }
    public DateTimeOffset LocalRecordedAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}

public class Attachment : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public string Kind { get; set; } = "photo";
    public string Mime { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string? Caption { get; set; }
    public bool InReport { get; set; }
    public MediaStatus Status { get; set; }
    public string? RejectReason { get; set; }
    public Guid? ConsentId { get; set; }
    public Guid ByUserId { get; set; }
    public DateTimeOffset CapturedAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset? PurgeAfter { get; set; }
}

/// <summary>Bằng chứng đồng ý theo từng mục đích (Luật 91/2025/QH15 Điều 9; NĐ 356/2025 Điều 6).</summary>
public class Consent : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public string Purpose { get; set; } = "";
    public string NoticeVersion { get; set; } = "";
    public string SubjectName { get; set; } = "";
    public bool Granted { get; set; }
    public Guid ByUserId { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public DateTimeOffset? WithdrawnAt { get; set; }
}

// ---- Intake ----
public class CaptureBundle : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public Guid? AudioAttachmentId { get; set; }
    public Guid? ImageAttachmentId { get; set; }
    public string? ManualText { get; set; }
    public Guid ByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class ExtractionRun : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public Guid CaptureId { get; set; }
    public RunStatus Status { get; set; }
    public string Provider { get; set; } = "";
    public string ProviderVersion { get; set; } = "";
    public bool IsFixture { get; set; }
    public string? Transcript { get; set; }
    public string? OcrText { get; set; }
    public string? DraftJson { get; set; }
    public string WarningsJson { get; set; } = "[]";
    public string? ReviewJson { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
}

// ---- Commercial ----
public class Quote : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public string Code { get; set; } = "";
    public int VersionNo { get; set; }
    public Guid? SupersedesId { get; set; }
    public QuoteStatus Status { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal Subtotal { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal Total { get; set; }
    public string RoundingRule { get; set; } = "";
    public Guid? PriceListId { get; set; }
    public DateOnly ValidUntil { get; set; }
    public string? PaymentTerms { get; set; }
    public string? WarrantyTerms { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecidedByName { get; set; }
    public string? DecisionEvidence { get; set; }
    public List<QuoteLine> Lines { get; set; } = new();
}

public class QuoteLine : TenantEntity
{
    public Guid QuoteId { get; set; }
    public int LineNo { get; set; }
    public string Kind { get; set; } = "material";
    public string? Sku { get; set; }
    public string Description { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountPercent { get; set; }
    /// <summary>Thuế suất do kế toán cấu hình. Null nghĩa là chưa xác định.</summary>
    public decimal? TaxRate { get; set; }
    public decimal Amount { get; set; }
}

public class PaymentRecord : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    /// <summary>deposit (đặt cọc) | prepayment (trả trước/trong khi cung cấp) | payment</summary>
    public string Kind { get; set; } = "payment";
    public decimal Amount { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public string? Note { get; set; }
    public Guid ByUserId { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}

public class AcceptanceSnapshot : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public int VersionNo { get; set; }
    public SnapshotStatus Status { get; set; }
    public string Payload { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class AcceptanceConfirmation : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public Guid SnapshotId { get; set; }
    public string Decision { get; set; } = "accept";
    public string SignerName { get; set; } = "";
    public string SignerRole { get; set; } = "";
    public string Statement { get; set; } = "";
    public string? Reason { get; set; }
    public string Method { get; set; } = "drawn-on-technician-device";
    public string? SignatureSvgPath { get; set; }
    public DateTimeOffset SignedAt { get; set; }
    public string TimeSource { get; set; } = "device-clock";
    public DateTimeOffset ReceivedAt { get; set; }
    public Guid? DeviceId { get; set; }
    public Guid ByUserId { get; set; }
}

public class BillingRequest : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public BillingStatus Status { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public string Payload { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public DateTimeOffset CompletedAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public int SubmitAttempts { get; set; }
    public string? Provider { get; set; }
    public string? ProviderRef { get; set; }
    public string? InvoiceNumber { get; set; }
    public DateOnly? InvoiceDate { get; set; }
    public string? Note { get; set; }
    public int Version { get; set; } = 1;
}

// ---- Platform ----
public class AuditEvent : TenantEntity
{
    public Guid? UserId { get; set; }
    public Guid? DeviceId { get; set; }
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public Guid EntityId { get; set; }
    public Guid? WorkOrderId { get; set; }
    public string? DetailJson { get; set; }
    public DateTimeOffset? LocalRecordedAt { get; set; }
    public DateTimeOffset ServerReceivedAt { get; set; }
    public long Seq { get; set; }
}

public class SyncOperation : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid OpId { get; set; }
    public Guid UserId { get; set; }
    public string Type { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public string Status { get; set; } = "";
    public string ResultJson { get; set; } = "{}";
    public DateTimeOffset ReceivedAt { get; set; }
}

public class ChangeFeedEntry : ITenantOwned
{
    public Guid TenantId { get; set; }
    public long Seq { get; set; }
    public string Kind { get; set; } = "upsert";
    public string EntityType { get; set; } = "workOrder";
    public Guid EntityId { get; set; }
    public Guid? AudienceUserId { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>Dành sẵn cho cổng hóa đơn và ký số thật. Bản này chưa ghi và chưa có tiến trình đọc.</summary>
public class OutboxMessage : TenantEntity
{
    public string Topic { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public int Attempts { get; set; }
}
