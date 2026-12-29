using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FieldService.Api.Storage;
using Microsoft.EntityFrameworkCore;

namespace FieldService.Api.Domain;

public sealed record Actor(Guid TenantId, Guid UserId, Role Role, string Name, Guid? DeviceId = null);

public sealed class DomainException : Exception
{
    public int Status { get; }
    public string Code { get; }
    public object? Extra { get; }
    public DomainException(int status, string code, string message, object? extra = null) : base(message)
    { Status = status; Code = code; Extra = extra; }

    public static DomainException Invalid(string code, string message, object? extra = null) => new(422, code, message, extra);
    public static DomainException Conflict(string code, string message, object? extra = null) => new(409, code, message, extra);
    public static DomainException Forbidden(string message = "Bạn không có quyền thực hiện thao tác này.") => new(403, "forbidden", message);
    public static DomainException NotFound(string what = "Không tìm thấy dữ liệu.") => new(404, "not_found", what);
}

public static class Json
{
    public static readonly System.Text.Encodings.Web.JavaScriptEncoder VietnameseSafe = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All);
    public static readonly JsonSerializerOptions Web = Make();
    /// <summary>Dùng cho lệnh đồng bộ: trường thừa bị từ chối.</summary>
    public static readonly JsonSerializerOptions Strict = MakeStrict();

    private static JsonSerializerOptions Make()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        o.Converters.Add(new JsonStringEnumConverter(null, false));
        o.RespectNullableAnnotations = true;
        // Giữ chữ Việt nguyên dạng cho gọn; các ký tự < > & vẫn được mã hóa.
        o.Encoder = VietnameseSafe;
        return o;
    }
    private static JsonSerializerOptions MakeStrict()
    {
        var o = Make();
        o.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        o.RespectRequiredConstructorParameters = true;
        o.NumberHandling = JsonNumberHandling.Strict;
        return o;
    }
}

/// <summary>
/// JSON chuẩn hóa để băm: khóa sắp theo mã UTF-16, không khoảng trắng, chỉ có chuỗi/null/mảng/đối tượng, chuỗi NFC.
/// Bản TypeScript tương ứng ở web/src/lib/canonical.ts; hai bên dùng chung contracts/canonical-fixture.json.
/// </summary>
public static class Canonical
{
    public static string Serialize(JsonNode? node)
    {
        var sb = new StringBuilder();
        Write(sb, node);
        return sb.ToString();
    }

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public static string Time(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    public static string Number(decimal d) => d.ToString("0.####", CultureInfo.InvariantCulture);

    private static void Write(StringBuilder sb, JsonNode? n)
    {
        switch (n)
        {
            case null: sb.Append("null"); break;
            case JsonObject o:
                sb.Append('{');
                var first = true;
                foreach (var kv in o.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Str(sb, kv.Key); sb.Append(':'); Write(sb, kv.Value);
                }
                sb.Append('}');
                break;
            case JsonArray a:
                sb.Append('[');
                for (var i = 0; i < a.Count; i++) { if (i > 0) sb.Append(','); Write(sb, a[i]); }
                sb.Append(']');
                break;
            default:
                if (n.GetValueKind() != JsonValueKind.String) throw new InvalidOperationException("Nội dung băm chỉ nhận chuỗi.");
                Str(sb, n.GetValue<string>());
                break;
        }
    }

    private static void Str(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (var c in s.Normalize(NormalizationForm.FormC))
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }
}

public static class Clean
{
    public static string? Text(string? s, int max, string field)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = new string(s.Normalize(NormalizationForm.FormC).Where(c => !char.IsControl(c) || c is '\n' or '\t').ToArray()).Trim();
        if (t.Length > max) throw DomainException.Invalid("too_long", $"{field} dài quá {max} ký tự.", new { field });
        return t.Length == 0 ? null : t;
    }
    public static string Required(string? s, int max, string field)
        => Text(s, max, field) ?? throw DomainException.Invalid("required", $"{field} là bắt buộc.", new { field });
}

public static class Can
{
    public static bool SeeAll(Role r) => r != Role.Technician;
    public static bool Dispatch(Role r) => r is Role.Owner or Role.Dispatcher;
    public static bool ApproveQuote(Role r) => r is Role.Owner or Role.Supervisor;
    public static bool DraftQuote(Role r) => r is Role.Owner or Role.Dispatcher or Role.Supervisor;
    public static bool Billing(Role r) => r is Role.Owner or Role.Accountant;
    public static bool Close(Role r) => r is Role.Owner or Role.Dispatcher or Role.Supervisor;
    public static void Require(bool ok) { if (!ok) throw DomainException.Forbidden(); }
}

/// <summary>
/// Một giao dịch ghi của một tenant. Khóa dòng tenant ngay từ đầu nên số thứ tự change feed được cấp đúng theo thứ tự commit.
/// Cập nhật thực thể, nhật ký, change feed và outbox cùng commit hoặc cùng hủy.
/// </summary>
public sealed class Unit
{
    private readonly TimeProvider _clock;
    private readonly HashSet<Guid> _touched = new();
    private readonly List<(Guid Wo, Guid User)> _revoked = new();
    private bool _catalog;

    public Unit(AppDb db, TimeProvider clock) { Db = db; _clock = clock; }
    public AppDb Db { get; }
    public Actor Actor { get; private set; } = null!;
    public Tenant Tenant { get; private set; } = null!;
    public DateTimeOffset Now { get; private set; }

    public async Task<T> Run<T>(Actor actor, Func<Task<T>> work, CancellationToken ct = default)
    {
        Db.ChangeTracker.Clear();
        _touched.Clear(); _revoked.Clear(); _catalog = false;
        Actor = actor;
        await using var tx = await Db.Database.BeginTransactionAsync(ct);
        Tenant = await Db.Tenants.FromSqlInterpolated($"select * from tenants where id = {actor.TenantId} for update").SingleAsync(ct);
        Now = Truncate(_clock.GetUtcNow());
        var result = await work();
        foreach (var r in _revoked) Feed("revoke", "workOrder", r.Wo, r.User);
        foreach (var id in _touched) Feed("upsert", "workOrder", id, null);
        if (_catalog) Feed("upsert", "catalog", actor.TenantId, null);
        await Db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public void Touch(Guid workOrderId) => _touched.Add(workOrderId);
    public void Revoke(Guid workOrderId, Guid userId) => _revoked.Add((workOrderId, userId));
    public void TouchCatalog() => _catalog = true;

    public void Audit(string action, string type, Guid id, Guid? wo = null, object? detail = null, DateTimeOffset? localAt = null)
        => Db.AuditEvents.Add(new AuditEvent
        {
            TenantId = Actor.TenantId, Id = Guid.NewGuid(), UserId = Actor.UserId == Guid.Empty ? null : Actor.UserId, DeviceId = Actor.DeviceId, Action = action, EntityType = type,
            EntityId = id, WorkOrderId = wo, DetailJson = detail == null ? null : JsonSerializer.Serialize(detail, Json.Web),
            LocalRecordedAt = localAt?.ToUniversalTime(), ServerReceivedAt = Now, Seq = ++Tenant.FeedSeq,
        });

    public void Enqueue(string topic, object payload)
        => Db.OutboxMessages.Add(new OutboxMessage { TenantId = Actor.TenantId, Id = Guid.NewGuid(), Topic = topic, Payload = JsonSerializer.Serialize(payload, Json.Web), CreatedAt = Now });

    private void Feed(string kind, string type, Guid id, Guid? audience)
        => Db.ChangeFeed.Add(new ChangeFeedEntry { TenantId = Actor.TenantId, Seq = ++Tenant.FeedSeq, Kind = kind, EntityType = type, EntityId = id, AudienceUserId = audience, At = Now });

    /// <summary>Làm tròn tới mili giây để PostgreSQL, C# và JavaScript cùng biểu diễn một giá trị.</summary>
    public static DateTimeOffset Truncate(DateTimeOffset t) => DateTimeOffset.FromUnixTimeMilliseconds(t.ToUnixTimeMilliseconds());
}
