using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FieldService.Api.Domain;
using FieldService.Api.Intake;
using FieldService.Api.Storage;
using Microsoft.EntityFrameworkCore;

namespace FieldService.Api.Media;

public sealed record MediaInit(Guid Id, Guid WorkOrderId, string Kind, string Mime, long Size, string Sha256, string? Caption, bool InReport, Guid? ConsentId, DateTimeOffset CapturedAt);

public sealed class MediaOptions
{
    public string Root { get; set; } = "";
    public long MaxImageBytes { get; set; } = 8 * 1024 * 1024;
    public long MaxAudioBytes { get; set; } = 10 * 1024 * 1024;
    public long TenantQuotaBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    public int AudioRetentionDays { get; set; } = 90;
}

/// <summary>Nhận diện loại tệp theo byte đầu/cuối, không tin MIME hay tên tệp do máy khách gửi.</summary>
public static class Sniffer
{
    public static (string? Mime, int Width, int Height, string? Error) Inspect(byte[] b)
    {
        bool At(int i, string s) => b.Length >= i + s.Length && s.Select((c, k) => b[i + k] == (byte)c).All(x => x);
        if (b.Length > 24 && b[0] == 0x89 && At(1, "PNG\r\n\x1a\n"))
        {
            if (!At(b.Length - 8, "IEND")) return (null, 0, 0, "Ảnh PNG bị cắt hoặc có dữ liệu ghép phía sau.");
            return ("image/png", (int)BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(16)), (int)BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(20)), null);
        }
        if (b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        {
            if (b[^2] != 0xFF || b[^1] != 0xD9) return (null, 0, 0, "Ảnh JPEG bị cắt hoặc có dữ liệu ghép phía sau.");
            var i = 2;
            while (i + 9 < b.Length && b[i] == 0xFF)
            {
                var m = b[i + 1]; var len = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 2));
                if (m is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                    return ("image/jpeg", BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 7)), BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 5)), null);
                i += 2 + len;
            }
            return (null, 0, 0, "Không đọc được kích thước ảnh JPEG.");
        }
        if (b.Length > 16 && b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3) return ("audio/webm", 0, 0, null);
        if (At(0, "OggS")) return ("audio/ogg", 0, 0, null);
        if (At(4, "ftypM4A") || At(4, "ftypisom") || At(4, "ftypmp42") || At(4, "ftypiso5") || At(4, "ftypdash")) return ("audio/mp4", 0, 0, null);
        if (At(0, "RIFF") && At(8, "WAVE")) return ("audio/wav", 0, 0, null);
        if (At(0, "ID3") || (b.Length > 2 && b[0] == 0xFF && (b[1] & 0xE0) == 0xE0)) return ("audio/mpeg", 0, 0, null);
        return (null, 0, 0, "Loại tệp không được hỗ trợ. Dùng JPEG, PNG hoặc âm thanh ghi từ ứng dụng.");
    }

    /// <summary>Bỏ các đoạn APP1..APP15 và COM (EXIF, GPS, XMP) khỏi JPEG. Ảnh PNG được lọc các chunk văn bản và eXIf.</summary>
    public static byte[] StripMetadata(byte[] b, string mime)
    {
        using var o = new MemoryStream(b.Length);
        if (mime == "image/jpeg")
        {
            o.Write(b, 0, 2);
            var i = 2;
            while (i + 4 < b.Length && b[i] == 0xFF && b[i + 1] != 0xDA)
            {
                var len = 2 + BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 2));
                if (!(b[i + 1] is >= 0xE1 and <= 0xEF or 0xFE)) o.Write(b, i, Math.Min(len, b.Length - i));
                i += len;
            }
            if (i < b.Length) o.Write(b, i, b.Length - i);
            return o.ToArray();
        }
        if (mime == "image/png")
        {
            o.Write(b, 0, 8);
            var i = 8;
            while (i + 12 <= b.Length)
            {
                var len = (long)BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(i)) + 12;
                if (i + len > b.Length) break;
                var type = System.Text.Encoding.ASCII.GetString(b, i + 4, 4);
                if (type is not ("eXIf" or "tEXt" or "zTXt" or "iTXt" or "tIME")) o.Write(b, i, (int)len);
                i += (int)len;
            }
            return o.ToArray();
        }
        return b;
    }
}

public sealed class MediaStore
{
    private readonly Unit _u;
    private readonly WorkOrders _orders;
    private readonly MediaOptions _opt;
    private readonly ILogger<MediaStore> _log;
    public MediaStore(Unit u, WorkOrders orders, MediaOptions opt, ILogger<MediaStore> log) { _u = u; _orders = orders; _opt = opt; _log = log; }

    private string PathOf(Guid tenant, Guid id, string suffix = "") => Path.Combine(_opt.Root, tenant.ToString("N"), id.ToString("N") + suffix);

    private static void RequireAudioAvailable(Attachment m, DateTimeOffset now)
    {
        if (m.Kind == "audio" && (m.Status == MediaStatus.Purged || m.PurgeAfter <= now))
            throw DomainException.Conflict("audio_unavailable", "Bản ghi âm đã hết hạn hoặc đã rút đồng ý.");
    }

    public Task<object> Init(Actor a, MediaInit c) => _u.Run<object>(a, async () =>
    {
        var wo = await _orders.Load(c.WorkOrderId);
        var old = await _u.Db.Attachments.SingleOrDefaultAsync(x => x.TenantId == a.TenantId && x.Id == c.Id);
        if (old != null)
        {
            if (old.WorkOrderId != wo.Id || old.Sha256 != c.Sha256 || old.Size != c.Size) throw DomainException.Conflict("media_reused", "Mã tệp đã dùng cho nội dung khác.");
            if (old.Status != MediaStatus.Purged) RequireAudioAvailable(old, _u.Now);
            return new { old.Id, old.Status, old.RejectReason };
        }
        if (wo.Status is WoStatus.Closed or WoStatus.Canceled or WoStatus.New or WoStatus.Scheduled) throw DomainException.Conflict("bad_status", "Phiếu không nhận tệp ở trạng thái này.");
        var audio = c.Kind == "audio";
        if (c.Kind is not ("audio" or "before" or "after" or "nameplate" or "photo")) throw DomainException.Invalid("bad_kind", "Loại tệp không hợp lệ.");
        if (c.Sha256.Length != 64 || !c.Sha256.All(Uri.IsHexDigit)) throw DomainException.Invalid("bad_hash", "Mã băm không hợp lệ.");
        var max = audio ? _opt.MaxAudioBytes : _opt.MaxImageBytes;
        if (c.Size <= 0 || c.Size > max) throw new DomainException(413, "too_large", $"Tệp vượt giới hạn {max / 1024 / 1024} MB.");
        if (audio)
        {
            var ok = c.ConsentId != null && await _u.Db.Consents.AnyAsync(x => x.TenantId == a.TenantId && x.Id == c.ConsentId && x.WorkOrderId == wo.Id && x.Purpose == "audio" && x.Granted && x.WithdrawnAt == null);
            if (!ok) throw DomainException.Invalid("consent_required", "Bản ghi âm cần ghi nhận đồng ý trước khi tải lên.");
        }
        var used = await _u.Db.Attachments.Where(x => x.TenantId == a.TenantId && (x.Status == MediaStatus.Ready || x.Status == MediaStatus.Pending)).SumAsync(x => x.Size);
        if (used + c.Size > _opt.TenantQuotaBytes) throw new DomainException(413, "quota", "Doanh nghiệp đã dùng hết dung lượng tệp.");
        _u.Db.Attachments.Add(new Attachment
        {
            TenantId = a.TenantId, Id = c.Id, WorkOrderId = wo.Id, Kind = c.Kind, Mime = c.Mime.Length > 60 ? c.Mime[..60] : c.Mime, Size = c.Size, Sha256 = c.Sha256.ToLowerInvariant(),
            Caption = Clean.Text(c.Caption, 240, "Chú thích"), InReport = c.InReport && !audio, Status = MediaStatus.Pending, ConsentId = c.ConsentId, ByUserId = a.UserId,
            CapturedAt = Unit.Truncate(c.CapturedAt), ReceivedAt = _u.Now, PurgeAfter = audio ? _u.Now.AddDays(_opt.AudioRetentionDays) : null,
        });
        _u.Audit("media.init", "attachment", c.Id, wo.Id, new { c.Kind, c.Size }, c.CapturedAt);
        return new { c.Id, Status = MediaStatus.Pending, RejectReason = (string?)null };
    });

    // Không giữ khóa DB trong khi chờ mạng. Kiểm tra cả khi luồng dừng giữa chừng,
    // kể cả khi một tiến trình API khác nhận lệnh rút đồng ý.
    private async Task<int> ReadAudio(Attachment m, Stream body, Memory<byte> buffer, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var read = body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, stop.Token).AsTask();
        try
        {
            while (!read.IsCompleted)
            {
                if (await Task.WhenAny(read, Task.Delay(250, stop.Token)) == read) break;
                ct.ThrowIfCancellationRequested();
                var current = await _u.Db.Attachments.AsNoTracking().SingleAsync(x => x.TenantId == m.TenantId && x.Id == m.Id, ct);
                RequireAudioAvailable(current, DateTimeOffset.UtcNow);
            }
            return await read;
        }
        finally
        {
            await stop.CancelAsync();
            await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    public async Task Upload(Actor a, Guid id, Stream body, CancellationToken ct)
    {
        var m = await _u.Db.Attachments.AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == a.TenantId && x.Id == id, ct) ?? throw DomainException.NotFound("Không tìm thấy tệp.");
        if (m.ByUserId != a.UserId) throw DomainException.Forbidden();
        RequireAudioAvailable(m, DateTimeOffset.UtcNow);
        if (m.Status != MediaStatus.Pending) return;
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(a.TenantId, id))!);
        var tmp = PathOf(a.TenantId, id, $".{Guid.NewGuid():N}.part");
        try
        {
            await using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            {
                var audio = m.Kind == "audio";
                var buf = new byte[128 * 1024];
                long total = 0;
                while (true)
                {
                    int n = audio ? await ReadAudio(m, body, buf, ct) : await body.ReadAsync(buf, ct);
                    if (n == 0) break;
                    if ((total += n) > m.Size) throw new DomainException(413, "too_large", "Tệp lớn hơn kích thước đã đăng ký.");
                    if (!audio) { await f.WriteAsync(buf.AsMemory(0, n), ct); continue; }
                    // Cùng khóa với WithdrawConsent. Không có lần ghi nào sau khi lệnh rút đã commit.
                    var pending = await _u.Run(a, async () =>
                    {
                        var current = await _u.Db.Attachments.AsNoTracking().SingleAsync(x => x.TenantId == a.TenantId && x.Id == id, ct);
                        RequireAudioAvailable(current, _u.Now);
                        if (current.Status != MediaStatus.Pending) return false;
                        await f.WriteAsync(buf.AsMemory(0, n), ct);
                        await f.FlushAsync(ct);
                        return true;
                    }, ct);
                    if (!pending) return;
                }
                f.Flush(true);
            }
            await _u.Run(a, async () =>
            {
                var current = await _u.Db.Attachments.SingleAsync(x => x.TenantId == a.TenantId && x.Id == id, ct);
                RequireAudioAvailable(current, _u.Now);
                if (current.Status == MediaStatus.Pending) File.Move(tmp, PathOf(a.TenantId, id, ".upload"), true);
                return true;
            }, ct);
        }
        finally { File.Delete(tmp); }
    }

    public Task<object> Complete(Actor a, Guid id) => _u.Run<object>(a, async () =>
    {
        var m = await _u.Db.Attachments.SingleOrDefaultAsync(x => x.TenantId == a.TenantId && x.Id == id) ?? throw DomainException.NotFound("Không tìm thấy tệp.");
        if (m.ByUserId != a.UserId) throw DomainException.Forbidden();
        await _orders.Load(m.WorkOrderId);
        if (m.Status != MediaStatus.Purged) RequireAudioAvailable(m, _u.Now);
        if (m.Status != MediaStatus.Pending) return new { m.Id, m.Status, m.RejectReason };
        var up = PathOf(a.TenantId, id, ".upload");
        if (!File.Exists(up)) throw DomainException.Conflict("not_uploaded", "Tệp chưa tải lên xong.");
        var bytes = await File.ReadAllBytesAsync(up);
        string? error = null;
        if (bytes.LongLength != m.Size || Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != m.Sha256)
        {
            // Truyền hỏng: giữ Pending để máy khách tải lại cùng mã.
            File.Delete(up);
            throw DomainException.Conflict("checksum", "Tệp tới máy chủ không khớp mã băm. Sẽ tải lại.");
        }
        var (mime, w, h, bad) = Sniffer.Inspect(bytes);
        if (mime == null) error = bad;
        else if (mime.StartsWith("audio/") != (m.Kind == "audio")) error = "Loại tệp không khớp với mục đích đã chọn.";
        else if (w > 0 && (w > 8000 || h > 8000 || (long)w * h > 40_000_000)) error = "Ảnh vượt quá 8000 điểm mỗi cạnh hoặc 40 megapixel.";
        if (error != null)
        {
            File.Delete(up);
            m.Status = MediaStatus.Rejected; m.RejectReason = error;
        }
        else
        {
            m.Mime = mime!;
            File.Move(up, PathOf(a.TenantId, id), true);
            m.Status = MediaStatus.Ready;
        }
        _u.Audit("media.complete", "attachment", m.Id, m.WorkOrderId, new { m.Status, m.RejectReason });
        _u.Touch(m.WorkOrderId);
        return new { m.Id, m.Status, m.RejectReason };
    });

    public async Task<(Attachment Meta, string Path)> Open(Actor a, Guid id)
    {
        var m = await _u.Db.Attachments.AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == a.TenantId && x.Id == id) ?? throw DomainException.NotFound("Không tìm thấy tệp.");
        var assignee = await _u.Db.WorkOrders.Where(x => x.TenantId == a.TenantId && x.Id == m.WorkOrderId).Select(x => x.AssigneeUserId).SingleAsync();
        if (!Can.SeeAll(a.Role) && assignee != a.UserId) throw DomainException.Forbidden("Phiếu không còn được giao cho bạn.");
        if (m.Status == MediaStatus.Purged || (m.Kind == "audio" && m.PurgeAfter <= DateTimeOffset.UtcNow))
            throw DomainException.NotFound("Tệp đã đến hạn xóa theo lịch lưu giữ hoặc yêu cầu của chủ thể dữ liệu.");
        if (m.Status != MediaStatus.Ready) throw DomainException.NotFound("Tệp chưa sẵn sàng.");
        return (m, PathOf(a.TenantId, id));
    }

    /// <summary>Bản gửi nhà cung cấp xử lý: đã bỏ EXIF/GPS.</summary>
    public async Task<byte[]> ForProcessing(Attachment m) => Sniffer.StripMetadata(await File.ReadAllBytesAsync(PathOf(m.TenantId, m.Id)), m.Mime);

    public async Task<int> Purge(CancellationToken ct)
    {
        // Bản trước chỉ xóa Transcript. Dọn cả trích dẫn còn sót của các tệp đã xóa.
        var legacy = from run in _u.Db.ExtractionRuns
                     join cap in _u.Db.CaptureBundles on new { run.TenantId, Id = run.CaptureId } equals new { cap.TenantId, cap.Id }
                     where cap.AudioAttachmentId != null && run.DraftJson != null
                         && Regex.IsMatch(run.DraftJson, @"""kind""\s*:\s*""transcript""")
                     select new { run.TenantId, cap.AudioAttachmentId };
        var due = _u.Db.Attachments.Where(x => x.PurgeAfter <= DateTimeOffset.UtcNow &&
            (x.Status != MediaStatus.Purged || legacy.Any(r => r.TenantId == x.TenantId && r.AudioAttachmentId == x.Id)));
        var purged = 0;
        // Mỗi doanh nghiệp có lô và giao dịch riêng. Một nơi lỗi thì ghi nhật ký và thử lại lượt sau, không chặn nơi khác.
        foreach (var tenant in await due.Select(x => x.TenantId).Distinct().ToListAsync(ct))
        {
            try
            {
                var ids = await due.Where(x => x.TenantId == tenant).OrderBy(x => x.PurgeAfter).Take(100).Select(x => x.Id).ToListAsync(ct);
                purged += await PurgeTenant(tenant, ids, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException) { _log.LogWarning("Chưa xóa được tệp tới hạn của {TenantId}: {Type}", tenant, e.GetType().Name); }
        }
        await SweepParts(ct);
        return purged;
    }

    private static Guid? PartId(string path)
    {
        var parts = Path.GetFileName(path).Split('.');
        return parts.Length == 3 && parts[2] == "part" && Guid.TryParseExact(parts[0], "N", out var id)
            && Guid.TryParseExact(parts[1], "N", out _) ? id : null;
    }

    // Sau khi tiến trình bị dừng đột ngột, finally của Upload không chạy.
    // Chỉ xử lý đúng mẫu tên do Upload tạo trong thư mục của từng doanh nghiệp.
    private async Task SweepParts(CancellationToken ct)
    {
        if (!Directory.Exists(_opt.Root)) return;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var folder in Directory.EnumerateDirectories(_opt.Root, "*", options))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out var tenant)) continue;
            try
            {
                foreach (var path in Directory.EnumerateFiles(folder, "*.part", options))
                {
                    ct.ThrowIfCancellationRequested();
                    if (PartId(path) is not Guid id) continue;
                    if (File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddHours(-1) ||
                        !await _u.Db.Attachments.AnyAsync(x => x.TenantId == tenant && x.Id == id && x.Status == MediaStatus.Pending
                            && (x.PurgeAfter == null || x.PurgeAfter > DateTimeOffset.UtcNow), ct))
                        File.Delete(path);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning("Chưa dọn được tệp tạm của {TenantId}: {Type}", tenant, e.GetType().Name);
            }
        }
    }

    private Task<int> PurgeTenant(Guid tenant, List<Guid> ids, CancellationToken ct) => _u.Run(new Actor(tenant, Guid.Empty, Role.Owner, "worker"), async () =>
    {
        var files = await _u.Db.Attachments.Where(x => x.TenantId == tenant && ids.Contains(x.Id) && x.PurgeAfter <= _u.Now).ToListAsync(ct);
        var pending = files.Where(x => x.Status != MediaStatus.Purged).ToList();
        foreach (var m in pending)
        {
            // Đăng ký rồi hủy trước khi gửi thì chưa có gì trên đĩa. Tệp đã nhận mà mất cả thư mục là sự cố lưu trữ, phải để lỗi hiện ra.
            if (m.Status != MediaStatus.Pending || Directory.Exists(Path.GetDirectoryName(PathOf(tenant, m.Id))))
            {
                File.Delete(PathOf(tenant, m.Id));
                File.Delete(PathOf(tenant, m.Id, ".upload"));
                var folder = Path.GetDirectoryName(PathOf(tenant, m.Id))!;
                foreach (var part in Directory.EnumerateFiles(folder, $"{m.Id:N}.*.part"))
                    if (PartId(part) == m.Id) File.Delete(part);
            }
            m.Status = MediaStatus.Purged;
            _u.Touch(m.WorkOrderId);
        }
        await Captures.RemoveAudioEvidence(_u, files.Select(x => (Guid?)x.Id).ToArray(), ct);
        return pending.Count;
    }, ct);
}
