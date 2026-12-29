using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FieldService.Api.Storage;

public class AppDb : DbContext
{
    public AppDb(DbContextOptions<AppDb> options) : base(options) { }

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<Contract> Contracts => Set<Contract>();
    public DbSet<ChecklistTemplate> ChecklistTemplates => Set<ChecklistTemplate>();
    public DbSet<PriceListVersion> PriceListVersions => Set<PriceListVersion>();
    public DbSet<WorkOrder> WorkOrders => Set<WorkOrder>();
    public DbSet<Assignment> Assignments => Set<Assignment>();
    public DbSet<Visit> Visits => Set<Visit>();
    public DbSet<ChecklistResult> ChecklistResults => Set<ChecklistResult>();
    public DbSet<MaterialMovement> MaterialMovements => Set<MaterialMovement>();
    public DbSet<FieldNote> FieldEvidence => Set<FieldNote>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<Consent> Consents => Set<Consent>();
    public DbSet<CaptureBundle> CaptureBundles => Set<CaptureBundle>();
    public DbSet<ExtractionRun> ExtractionRuns => Set<ExtractionRun>();
    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<QuoteLine> QuoteLines => Set<QuoteLine>();
    public DbSet<PaymentRecord> PaymentRecords => Set<PaymentRecord>();
    public DbSet<AcceptanceSnapshot> AcceptanceSnapshots => Set<AcceptanceSnapshot>();
    public DbSet<AcceptanceConfirmation> AcceptanceConfirmations => Set<AcceptanceConfirmation>();
    public DbSet<BillingRequest> BillingRequests => Set<BillingRequest>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<SyncOperation> SyncOperations => Set<SyncOperation>();
    public DbSet<ChangeFeedEntry> ChangeFeed => Set<ChangeFeedEntry>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        foreach (var e in new[] { typeof(Role), typeof(WoStatus), typeof(ServiceKind), typeof(Coverage), typeof(QuoteStatus),
                     typeof(SnapshotStatus), typeof(BillingStatus), typeof(MediaStatus), typeof(RunStatus) })
            b.Properties(e).HaveConversion<string>().HaveMaxLength(32);
        b.Properties<decimal>().HavePrecision(18, 4);
    }

    /// <summary>Mọi khóa ngoại nghiệp vụ là khóa ghép (tenant_id, id) nên không thể trỏ chéo tenant ở mức cơ sở dữ liệu.</summary>
    private static void Ref<T, TTo>(EntityTypeBuilder<T> e, string fk, bool required = true) where T : class, ITenantOwned where TTo : TenantEntity
        => e.HasOne<TTo>().WithMany().HasForeignKey("TenantId", fk).IsRequired(required).OnDelete(DeleteBehavior.Restrict);

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<Tenant>().HasKey(x => x.Id);
        m.Entity<User>(e => { e.HasKey(x => x.Id); e.HasIndex(x => x.Login).IsUnique(); });
        m.Entity<Membership>(e =>
        {
            e.HasKey(x => new { x.TenantId, x.UserId });
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
        });

        foreach (var t in m.Model.GetEntityTypes().Where(t => typeof(TenantEntity).IsAssignableFrom(t.ClrType)).ToList())
        {
            m.Entity(t.ClrType).HasKey("TenantId", "Id");
            m.Entity(t.ClrType).Property("Id").ValueGeneratedNever();
            m.Entity(t.ClrType).HasOne(typeof(Tenant)).WithMany().HasForeignKey("TenantId").OnDelete(DeleteBehavior.Restrict);
        }

        void Member<T>(string fk, bool required = true) where T : class, ITenantOwned
            => m.Entity<T>().HasOne<Membership>().WithMany().HasForeignKey("TenantId", fk).IsRequired(required).OnDelete(DeleteBehavior.Restrict);

        Member<Device>(nameof(Device.UserId));
        Ref<Site, Customer>(m.Entity<Site>(), nameof(Site.CustomerId));
        m.Entity<Asset>(e =>
        {
            Ref<Asset, Site>(e, nameof(Asset.SiteId));
            e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
            e.HasIndex(x => x.QrToken).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.Serial });
        });
        Ref<Contract, Customer>(m.Entity<Contract>(), nameof(Contract.CustomerId));

        m.Entity<WorkOrder>(e =>
        {
            Ref<WorkOrder, Customer>(e, nameof(WorkOrder.CustomerId));
            Ref<WorkOrder, Site>(e, nameof(WorkOrder.SiteId));
            Ref<WorkOrder, Asset>(e, nameof(WorkOrder.AssetId), false);
            Ref<WorkOrder, Contract>(e, nameof(WorkOrder.ContractId), false);
            Ref<WorkOrder, ChecklistTemplate>(e, nameof(WorkOrder.ChecklistTemplateId));
            Ref<WorkOrder, WorkOrder>(e, nameof(WorkOrder.ReopenedFromId), false);
            e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.AssigneeUserId, x.ScheduledStart, x.Status });
            e.HasIndex(x => new { x.TenantId, x.AssetId, x.CreatedAt });
            e.HasIndex(x => new { x.TenantId, x.CreatedAt, x.Id });
        });
        Member<WorkOrder>(nameof(WorkOrder.AssigneeUserId), false);

        void OfOrder<T>() where T : TenantEntity { Ref<T, WorkOrder>(m.Entity<T>(), "WorkOrderId"); m.Entity<T>().HasIndex("TenantId", "WorkOrderId"); }
        OfOrder<Assignment>(); OfOrder<Visit>(); OfOrder<MaterialMovement>(); OfOrder<FieldNote>(); OfOrder<Attachment>(); OfOrder<Consent>();
        OfOrder<CaptureBundle>(); OfOrder<ExtractionRun>(); OfOrder<Quote>(); OfOrder<PaymentRecord>(); OfOrder<AcceptanceConfirmation>();
        Ref<ChecklistResult, WorkOrder>(m.Entity<ChecklistResult>(), "WorkOrderId");
        m.Entity<ChecklistResult>().HasIndex(x => new { x.TenantId, x.WorkOrderId, x.ItemKey }).IsUnique();
        Member<Assignment>(nameof(Assignment.UserId));
        Ref<MaterialMovement, MaterialMovement>(m.Entity<MaterialMovement>(), nameof(MaterialMovement.ReversalOfId), false);
        Ref<Attachment, Consent>(m.Entity<Attachment>(), nameof(Attachment.ConsentId), false);
        Ref<ExtractionRun, CaptureBundle>(m.Entity<ExtractionRun>(), nameof(ExtractionRun.CaptureId));
        m.Entity<ExtractionRun>().HasIndex(x => new { x.Status, x.CreatedAt });

        m.Entity<Quote>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.Code, x.VersionNo }).IsUnique();
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => new { x.TenantId, x.QuoteId }).OnDelete(DeleteBehavior.Restrict);
        });
        Ref<AcceptanceSnapshot, WorkOrder>(m.Entity<AcceptanceSnapshot>(), "WorkOrderId");
        m.Entity<AcceptanceSnapshot>().HasIndex(x => new { x.TenantId, x.WorkOrderId, x.VersionNo }).IsUnique();
        Ref<AcceptanceConfirmation, AcceptanceSnapshot>(m.Entity<AcceptanceConfirmation>(), nameof(AcceptanceConfirmation.SnapshotId));
        m.Entity<AcceptanceConfirmation>().HasIndex(x => new { x.TenantId, x.SnapshotId }).IsUnique();
        Ref<BillingRequest, WorkOrder>(m.Entity<BillingRequest>(), "WorkOrderId");
        m.Entity<BillingRequest>().HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
        m.Entity<BillingRequest>().HasIndex(x => new { x.TenantId, x.WorkOrderId }).IsUnique().HasFilter("status <> 'Canceled'");

        m.Entity<AuditEvent>().HasIndex(x => new { x.TenantId, x.Seq });
        m.Entity<AuditEvent>().HasIndex(x => new { x.TenantId, x.WorkOrderId, x.Seq });
        m.Entity<SyncOperation>(e => { e.HasKey(x => new { x.TenantId, x.DeviceId, x.OpId }); Ref<SyncOperation, Device>(e, nameof(SyncOperation.DeviceId)); });
        m.Entity<ChangeFeedEntry>(e => { e.HasKey(x => new { x.TenantId, x.Seq }); e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId); });
        m.Entity<OutboxMessage>().HasIndex(x => x.ProcessedAt);

        static string Snake(string s) => Regex.Replace(s, "(?<=[a-z0-9])([A-Z])", "_$1").ToLowerInvariant();
        foreach (var t in m.Model.GetEntityTypes())
        {
            t.SetTableName(Snake(t.GetTableName()!));
            foreach (var p in t.GetProperties()) p.SetColumnName(Snake(p.Name));
            foreach (var k in t.GetKeys()) k.SetName(Snake(k.GetName()!));
            foreach (var f in t.GetForeignKeys()) f.SetConstraintName(Snake(f.GetConstraintName()!));
            foreach (var i in t.GetIndexes()) i.SetDatabaseName(Snake(i.GetDatabaseName()!));
        }
    }
}
