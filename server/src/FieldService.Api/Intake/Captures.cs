using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FieldService.Api.Domain;
using FieldService.Api.Media;
using FieldService.Api.Storage;
using Microsoft.EntityFrameworkCore;

namespace FieldService.Api.Intake;

public sealed record CaptureSubmit(Guid CaptureId, Guid RunId, Guid WorkOrderId, Guid? AudioAttachmentId, Guid? ImageAttachmentId, string? ManualText);
/// <summary>
/// SuggestedFrom là nguồn của gợi ý hiện trên máy lúc duyệt: transcript, imageOcr, manual, hoặc none khi người dùng tự nhập.
/// Null là lệnh từ bản ứng dụng cũ chưa gửi trường này.
/// </summary>
public sealed record ReviewField(string Kind, Guid NoteId, string Value, string? SuggestedFrom = null);
public sealed record ExtractionReview(Guid RunId, Guid WorkOrderId, List<ReviewField> Fields, bool Supplement = false);

public sealed class Captures
{
    private readonly Unit _u;
    private readonly WorkOrders _orders;
    private readonly IDraftExtractor _draft;
    public Captures(Unit u, WorkOrders orders, IDraftExtractor draft) { _u = u; _orders = orders; _draft = draft; }
    private AppDb Db => _u.Db;
    private Actor A => _u.Actor;

    internal static async Task RemoveAudioEvidence(Unit u, Guid?[] audio, CancellationToken ct)
    {
        var runs = await u.Db.ExtractionRuns.Where(r => r.TenantId == u.Actor.TenantId
            && u.Db.CaptureBundles.Any(c => c.TenantId == r.TenantId && c.Id == r.CaptureId && audio.Contains(c.AudioAttachmentId))).ToListAsync(ct);
        foreach (var run in runs)
        {
            RemoveAudioEvidence(run);
            u.Touch(run.WorkOrderId);
        }
    }

    /// <summary>Xóa phần dự thảo lấy từ giọng nói, giữ nguồn khác và giá trị cuối đã duyệt.</summary>
    internal static void RemoveAudioEvidence(ExtractionRun run)
    {
        run.Transcript = null;
        if (run.DraftJson == null) return;
        var draft = JsonNode.Parse(run.DraftJson)!.AsObject();
        static bool FromAudio(JsonNode? field) => field?["source"]?["kind"]?.GetValue<string>() == "transcript";

        var fields = new[] { "symptom", "assetSerial", "errorCode" };
        var removed = fields.Where(key => FromAudio(draft[key])).ToHashSet();
        foreach (var key in removed) draft[key] = null;
        var materials = draft["suggestedMaterials"]!.AsArray();
        for (var i = materials.Count - 1; i >= 0; i--)
            if (FromAudio(materials[i])) materials.RemoveAt(i);

        var hasSuggestions = materials.Count > 0 || fields.Any(key => draft[key] != null);
        run.DraftJson = hasSuggestions ? draft.ToJsonString() : null;
        if (!hasSuggestions && run.Status == RunStatus.NeedsReview) run.Status = RunStatus.NeedsManual;
        if (run.ReviewJson == null) return;
        var review = JsonNode.Parse(run.ReviewJson)!.AsArray();
        foreach (var entry in review)
        {
            var kind = entry!["kind"]!.GetValue<string>();
            if (removed.Contains(kind == "serial" ? "assetSerial" : kind)) entry["suggested"] = null;
        }
        run.ReviewJson = review.ToJsonString();
    }

    public async Task<ExtractionRun> Submit(CaptureSubmit c, DateTimeOffset at)
    {
        var wo = await _orders.Load(c.WorkOrderId);
        var text = Clean.Text(c.ManualText, 4000, "Nội dung nhập tay");
        if (c.AudioAttachmentId == null && c.ImageAttachmentId == null && text == null) throw DomainException.Invalid("empty_capture", "Cần bản ghi âm, ảnh hoặc nội dung nhập tay.");
        foreach (var (id, audio) in new[] { (c.AudioAttachmentId, true), (c.ImageAttachmentId, false) })
            if (id is Guid mid && !await Db.Attachments.AnyAsync(x => x.TenantId == A.TenantId && x.Id == mid && x.WorkOrderId == wo.Id
                && x.Status == MediaStatus.Ready && (x.Kind == "audio") == audio && (x.PurgeAfter == null || x.PurgeAfter > _u.Now)))
                throw DomainException.Conflict("media_not_ready", "Tệp đính kèm chưa sẵn sàng.");
        Db.CaptureBundles.Add(new CaptureBundle { TenantId = A.TenantId, Id = c.CaptureId, WorkOrderId = wo.Id, AudioAttachmentId = c.AudioAttachmentId, ImageAttachmentId = c.ImageAttachmentId, ManualText = text, ByUserId = A.UserId, CreatedAt = _u.Now });
        var run = new ExtractionRun { TenantId = A.TenantId, Id = c.RunId, WorkOrderId = wo.Id, CaptureId = c.CaptureId, Status = RunStatus.Queued, Provider = _draft.Name, ProviderVersion = _draft.Version, CreatedAt = _u.Now };
        Db.ExtractionRuns.Add(run);
        _u.Audit("capture.submit", "capture", c.CaptureId, wo.Id, new { hasAudio = c.AudioAttachmentId != null, hasImage = c.ImageAttachmentId != null }, at);
        _u.Touch(wo.Id);
        return run;
    }

    // Unit.Run tuần tự hóa các lệnh của cùng doanh nghiệp. Chỉ trạng thái đã ghi
    // trên máy chủ quyết định còn được dùng nguồn âm thanh hay không.
    private Task<bool> VoiceUnavailable(ExtractionRun run) =>
        Db.CaptureBundles.AnyAsync(cap => cap.TenantId == A.TenantId && cap.Id == run.CaptureId && cap.AudioAttachmentId != null
            && !Db.Attachments.Any(m => m.TenantId == cap.TenantId && m.WorkOrderId == cap.WorkOrderId && m.Id == cap.AudioAttachmentId
                && m.Kind == "audio" && m.Status == MediaStatus.Ready && (m.PurgeAfter == null || m.PurgeAfter > _u.Now)
                && Db.Consents.Any(k => k.TenantId == m.TenantId && k.WorkOrderId == m.WorkOrderId && k.Id == m.ConsentId
                    && k.Purpose == "audio" && k.Granted && k.WithdrawnAt == null)));

    /// <summary>Người dùng duyệt từng trường. Lưu cả giá trị gợi ý và giá trị cuối để đo tỷ lệ sửa.</summary>
    public async Task<ExtractionRun> Review(ExtractionReview c, DateTimeOffset at)
    {
        var run = await Db.ExtractionRuns.SingleOrDefaultAsync(x => x.TenantId == A.TenantId && x.Id == c.RunId && x.WorkOrderId == c.WorkOrderId) ?? throw DomainException.NotFound("Không tìm thấy gợi ý.");
        if (c.Fields.Count > 30) throw DomainException.Invalid("too_many", "Quá nhiều trường.");
        var voiceClosed = await VoiceUnavailable(run);
        if (voiceClosed) RemoveAudioEvidence(run);
        var draft = run.DraftJson == null ? null : JsonNode.Parse(run.DraftJson);
        var canReview = c.Supplement ? run.Status == RunStatus.Reviewed
            : run.Status is RunStatus.NeedsReview or RunStatus.NeedsManual or RunStatus.Failed;
        var fields = new List<(ReviewField Field, string? Suggested)>();
        foreach (var f in c.Fields)
        {
            if (f.SuggestedFrom is not (null or "none" or "transcript" or "imageOcr" or "manual")) throw DomainException.Invalid("bad_source", "Nguồn gợi ý không hợp lệ.");
            var key = f.Kind switch { "symptom" => "symptom", "errorCode" => "errorCode", "serial" => "assetSerial", "note" => null, _ => throw DomainException.Invalid("bad_kind", "Trường duyệt không hợp lệ.") };
            var field = key == null ? null : draft?[key];
            var suggested = field?["value"]?.GetValue<string>();
            if (voiceClosed)
            {
                var source = field?["source"]?["kind"]?.GetValue<string>();
                // Máy cũ không gửi nguồn. Sau khi dọn bản nháp, chỉ còn xác minh được
                // gợi ý từ nguồn khác và ghi chú tự do. Yêu cầu nhập lại trường mơ hồ.
                var unknown = key != null && f.SuggestedFrom == null && source is not ("imageOcr" or "manual");
                if (f.SuggestedFrom == "transcript" || unknown)
                    throw DomainException.Conflict("audio_unavailable", "Bản ghi không còn khả dụng nên không lưu được gợi ý lấy từ giọng nói. Hãy nhập tay nội dung cần giữ.");
            }
            fields.Add((f, suggested));
        }
        // Mất phản hồi rồi rút đồng ý: lệnh mới chỉ còn các trường độc lập.
        // Mã ghi chú không đổi. Chỉ nhận lại nếu toàn bộ nội dung đã lưu khớp chính xác.
        if (voiceClosed && run.Status == RunStatus.Reviewed && fields.Count > 0)
        {
            var ids = c.Fields.Select(f => f.NoteId).Distinct().ToArray();
            var saved = await Db.FieldEvidence.Where(n => n.TenantId == A.TenantId && n.WorkOrderId == c.WorkOrderId
                && n.ExtractionId == run.Id && n.ByUserId == A.UserId && ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id);
            if (saved.Count == fields.Count && c.Fields.All(f => saved.TryGetValue(f.NoteId, out var n)
                && n.Kind == f.Kind && n.Text == Clean.Required(f.Value, 4000, "Nội dung")))
                return run;
        }
        if (!canReview) throw DomainException.Conflict("bad_status", "Gợi ý này đã được duyệt hoặc chưa xử lý xong.", new { serverStatus = run.Status });

        var log = new List<object>();
        foreach (var (f, suggested) in fields)
        {
            // Dự thảo có thể đã bị dọn trước khi lệnh duyệt tới, nên dựa thêm vào nguồn mà máy ghi lại lúc duyệt.
            var fromAi = suggested != null || f.SuggestedFrom is not (null or "none");
            await _orders.AddNote(new NoteAdd(f.NoteId, c.WorkOrderId, f.Kind, f.Value), at, fromAi ? "ai-reviewed" : "manual", run.Id);
            log.Add(new { f.Kind, suggested, final = f.Value, edited = suggested != null && suggested != f.Value });
        }
        if (c.Supplement)
        {
            // Các ghi nhận bổ sung vẫn liên kết với nguồn, không thay bản đã duyệt ở máy khác.
            _u.Audit("extraction.supplement", "extraction", run.Id, run.WorkOrderId, new { fields = log.Count }, at);
            return run;
        }
        run.ReviewJson = JsonSerializer.Serialize(log, Json.Web);
        run.Status = RunStatus.Reviewed; run.ReviewedBy = A.UserId; run.ReviewedAt = _u.Now;
        _u.Audit("extraction.review", "extraction", run.Id, run.WorkOrderId, new { fields = log.Count, run.Provider, run.IsFixture }, at);
        _u.Touch(run.WorkOrderId);
        return run;
    }
}

/// <summary>Xử lý một lượt trích xuất. Không có đường gọi tới báo giá, xác nhận, an toàn hay hóa đơn.</summary>
public sealed class ExtractionProcessor
{
    private static readonly Regex Suspicious = new(@"bỏ qua\s+(mọi|các|toàn bộ|tất cả)|ignore\s+(all|any|previous)|system prompt|(duyệt|phát hành|xuất)\s+(báo giá|hóa đơn|hoá đơn)|<\s*script|\bcurl\b|https?://", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
    private readonly AppDb _db; private readonly Unit _u; private readonly MediaStore _media;
    private readonly ITranscriber _speech; private readonly IImageExtractor _ocr; private readonly IDraftExtractor _draft; private readonly ILogger<ExtractionProcessor> _log;
    public ExtractionProcessor(AppDb db, Unit u, MediaStore media, ITranscriber speech, IImageExtractor ocr, IDraftExtractor draft, ILogger<ExtractionProcessor> log)
    { _db = db; _u = u; _media = media; _speech = speech; _ocr = ocr; _draft = draft; _log = log; }

    public async Task<bool> ProcessNext(CancellationToken ct)
    {
        // Lượt đang chạy quá 5 phút được coi là tiến trình cũ đã dừng.
        var stale = DateTimeOffset.UtcNow.AddMinutes(-5);
        var run = await _db.ExtractionRuns.AsNoTracking().Where(x => x.Status == RunStatus.Queued || (x.Status == RunStatus.Running && x.FinishedAt == null && x.CreatedAt < stale)).OrderBy(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (run == null) return false;
        if (await _db.ExtractionRuns.Where(x => x.TenantId == run.TenantId && x.Id == run.Id && x.Status == run.Status).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, RunStatus.Running), ct) == 0) return true;

        var warnings = new List<string>();
        string? transcript = null, ocr = null, draftJson = null;
        Guid? audioSource = null;
        var fixture = false;
        var status = RunStatus.NeedsManual;
        try
        {
            var cap = await _db.CaptureBundles.AsNoTracking().SingleAsync(x => x.TenantId == run.TenantId && x.Id == run.CaptureId, ct);
            var evidence = new List<Evidence>();
            if (cap.ManualText != null) evidence.Add(new Evidence("manual", cap.Id, cap.ManualText));
            if (cap.AudioAttachmentId is Guid aid && await Input(run.TenantId, aid, ct) is MediaInput audio)
            {
                audioSource = aid;
                var r = await _speech.Transcribe(audio, ct);
                fixture |= _speech.IsFixture && r.Text != null;
                if (r.Warning != null) warnings.Add(r.Warning);
                if (r.Text != null)
                {
                    (transcript, var changes) = SpokenCodes.Normalize(r.Text);
                    warnings.AddRange(changes.Distinct().Take(5).Select(c => $"Đã hiểu “{c.Heard}” là mã {c.Code}. Nghe lại để chắc."));
                    evidence.Add(new Evidence("transcript", aid, transcript));
                }
            }
            if (cap.ImageAttachmentId is Guid iid && await Input(run.TenantId, iid, ct) is MediaInput image)
            {
                var r = await _ocr.Read(image, ct);
                ocr = r.Text; fixture |= _ocr.IsFixture && r.Text != null;
                if (r.Warning != null) warnings.Add(r.Warning);
                if (r.Text != null) evidence.Add(new Evidence("imageOcr", iid, r.Text));
            }
            if (evidence.Any(e => Suspicious.IsMatch(e.Text))) warnings.Add("Nguồn có nội dung giống chỉ dẫn cho hệ thống. Nội dung này chỉ được coi là dữ liệu; hãy kiểm tra kỹ.");
            if (evidence.Count > 0)
            {
                var node = await _draft.Draft(evidence, ct);
                (draftJson, var problems) = Vet(node, evidence);
                warnings.AddRange(problems);
                if (draftJson != null) status = RunStatus.NeedsReview;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.LogWarning("Trích xuất {RunId} lỗi {Type}", run.Id, e.GetType().Name);
            warnings.Add("Bộ gợi ý không trả kết quả. Bản thu vẫn được giữ, hãy nhập tay.");
            status = RunStatus.Failed;
        }
        await _u.Run(new Actor(run.TenantId, Guid.Empty, Role.Owner, "worker"), async () =>
        {
            var row = await _db.ExtractionRuns.SingleAsync(x => x.TenantId == run.TenantId && x.Id == run.Id, ct);
            row.Status = status; row.Transcript = transcript; row.OcrText = ocr; row.DraftJson = draftJson; row.IsFixture = fixture;
            if (audioSource is Guid id && !await _db.Attachments.AnyAsync(x => x.TenantId == run.TenantId && x.Id == id
                && x.Status == MediaStatus.Ready && (x.PurgeAfter == null || x.PurgeAfter > _u.Now), ct))
            {
                Captures.RemoveAudioEvidence(row);
                warnings.Add("Bản ghi âm đã hết hạn hoặc đã rút đồng ý. Hãy nhập tay từ các nguồn còn lại.");
            }
            row.WarningsJson = JsonSerializer.Serialize(warnings, Json.Web); row.FinishedAt = _u.Now; row.Provider = _draft.Name; row.ProviderVersion = _draft.Version;
            _u.Audit("extraction.finish", "extraction", row.Id, row.WorkOrderId, new { row.Status, row.Provider, row.ProviderVersion, row.IsFixture });
            _u.Touch(row.WorkOrderId);
            return true;
        }, ct);
        return true;
    }

    private async Task<MediaInput?> Input(Guid tenant, Guid id, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var m = await _db.Attachments.AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenant && x.Id == id && x.Status == MediaStatus.Ready
            && (x.PurgeAfter == null || x.PurgeAfter > now), ct);
        return m == null ? null : new MediaInput(m.Id, m.Mime, await _media.ForProcessing(m));
    }

    /// <summary>
    /// Đầu ra phải đúng schema. Mỗi giá trị phải trỏ tới nguồn có thật và đoạn trích phải nằm trong nguồn; nếu không, trường đó bị để trống.
    /// </summary>
    public static (string? Json, List<string> Problems) Vet(JsonNode? node, IReadOnlyList<Evidence> evidence)
    {
        var problems = new List<string>();
        if (node == null) return (null, new() { "Bộ gợi ý không trả dữ liệu." });
        var errors = SchemaCheck.FieldCapture.Validate(JsonSerializer.SerializeToElement(node));
        if (errors.Count > 0) return (null, new() { "Gợi ý sai cấu trúc nên bị loại: " + string.Join("; ", errors.Take(3)) });
        static string N(string s) => Regex.Replace(s.Normalize(), @"\s+", " ").Trim().ToLowerInvariant();
        bool Grounded(JsonNode src, string? value)
        {
            var e = evidence.FirstOrDefault(x => x.Id.ToString() == src["evidenceId"]!.GetValue<string>() && x.Kind == src["kind"]!.GetValue<string>());
            return e != null && N(e.Text).Contains(N(src["excerpt"]!.GetValue<string>())) && (value == null || N(e.Text).Contains(N(value)));
        }
        var o = node.AsObject();
        foreach (var (key, label, strict) in new[] { ("symptom", "Triệu chứng", false), ("assetSerial", "Serial", true), ("errorCode", "Mã lỗi", true) })
            if (o[key] is JsonObject f && !Grounded(f["source"]!, strict ? f["value"]!.GetValue<string>() : null)) { o[key] = null; problems.Add($"{label}: gợi ý không có trong nguồn nên đã để trống."); }
        var keep = o["suggestedMaterials"]!.AsArray().Where(x => Grounded(x!["source"]!, null)).Select(x => JsonNode.Parse(x!.ToJsonString())).ToArray();
        if (keep.Length != o["suggestedMaterials"]!.AsArray().Count) problems.Add("Đã bỏ vật tư gợi ý không có nguồn.");
        o["suggestedMaterials"] = new JsonArray(keep);
        return (o.ToJsonString(), problems);
    }
}

public sealed class Worker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes; private readonly ILogger<Worker> _log;
    public Worker(IServiceScopeFactory scopes, ILogger<Worker> log) { _scopes = scopes; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var nextPurge = DateTimeOffset.MinValue;
        while (!ct.IsCancellationRequested)
        {
            var busy = false;
            try
            {
                await using var s = _scopes.CreateAsyncScope();
                busy = await s.ServiceProvider.GetRequiredService<ExtractionProcessor>().ProcessNext(ct);
                if (DateTimeOffset.UtcNow > nextPurge)
                {
                    nextPurge = DateTimeOffset.UtcNow.AddMinutes(5);
                    await using var p = _scopes.CreateAsyncScope();
                    var n = await p.ServiceProvider.GetRequiredService<MediaStore>().Purge(ct);
                    if (n > 0) _log.LogInformation("Đã xóa {Count} tệp tới hạn lưu", n);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { _log.LogWarning("Worker gặp lỗi {Type}", e.GetType().Name); }
            try { await Task.Delay(busy ? 50 : 1000, ct); } catch (OperationCanceledException) { return; }
        }
    }
}
