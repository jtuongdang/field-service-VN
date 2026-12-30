using System.Security.Cryptography;
using System.Text.Json;
using FieldService.Api.Media;
using FieldService.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldService.Tests;

internal static class Voice
{
    public static readonly byte[] Webm = new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }.Concat(new byte[64]).ToArray();

    public static async Task<(Client Tech, Guid Order, Guid Consent)> Consented(Server s)
    {
        var tech = await s.Login("ky.thuat1");
        var wo = await Demo.Assigned(await s.Login("dieu.phoi"));
        var consent = Guid.NewGuid();
        await tech.Applied(Client.Op("wo.start", wo, new { workOrderId = wo, visitId = Guid.NewGuid() }, 2));
        await tech.Applied(Client.Op("consent.record", wo, new { id = consent, workOrderId = wo, purpose = "audio", noticeVersion = "v1", subjectName = "KT", granted = true }));
        return (tech, wo, consent);
    }

    public static Task Withdraw(Client tech, Guid wo, Guid consent) => tech.Applied(Client.Op("consent.withdraw", wo, new { workOrderId = wo, consentId = consent }));

    public static async Task<int> Purge(Server s)
    {
        await using var scope = s.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MediaStore>().Purge(default);
    }
}

/// <summary>Lớp riêng để có thư mục tệp còn trống.</summary>
public class MediaPurgeTests : IClassFixture<Server>
{
    private readonly Server _s;
    public MediaPurgeTests(Server s) => _s = s;

    [Fact]
    public async Task Purge_handles_canceled_upload_without_directory_and_isolates_failing_tenant()
    {
        var root = Path.Combine(_s.Home, "media");
        var (tech, wo, consent) = await Voice.Consented(_s);
        var pending = Guid.NewGuid();
        await tech.Ok("/media/init", new
        {
            id = pending, workOrderId = wo, kind = "audio", mime = "audio/webm", size = Voice.Webm.LongLength, sha256 = Convert.ToHexString(SHA256.HashData(Voice.Webm)).ToLowerInvariant(),
            caption = (string?)null, inReport = false, consentId = consent, capturedAt = DateTimeOffset.UtcNow,
        });
        await Voice.Withdraw(tech, wo, consent);
        var folder = Path.Combine(root, Seed.G("tenant-a").ToString("N"));
        Assert.False(Directory.Exists(folder));
        Assert.Equal(1, await Voice.Purge(_s));
        Assert.Equal(MediaStatus.Purged, await Status(pending));

        // Doanh nghiệp A mất thư mục tệp đã nhận. Doanh nghiệp B vẫn phải được xóa đúng hạn.
        var (tech2, wo2, consent2) = await Voice.Consented(_s);
        var lost = Guid.NewGuid();
        Assert.Equal("Ready", (await tech2.Upload(wo2, Voice.Webm, "audio", "audio/webm", lost, consent2)).Item2.GetProperty("status").GetString());
        await Voice.Withdraw(tech2, wo2, consent2);
        Directory.Delete(folder, true);
        var other = await OtherTenantAudio();
        Assert.Equal(1, await Voice.Purge(_s));
        Assert.Equal(MediaStatus.Purged, await Status(other));
        // Không báo đã xóa khi chưa xác nhận được. Lượt sau thử lại.
        Assert.Equal(MediaStatus.Ready, await Status(lost));
        Directory.CreateDirectory(folder);
        Assert.Equal(1, await Voice.Purge(_s));
        Assert.Equal(MediaStatus.Purged, await Status(lost));
    }

    private Task<MediaStatus> Status(Guid id) => _s.With(db => db.Attachments.Where(x => x.Id == id).Select(x => x.Status).SingleAsync());

    private Task<Guid> OtherTenantAudio() => _s.With(async db =>
    {
        var tenant = Seed.G("tenant-b"); var id = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        var site = await db.Sites.FirstAsync(x => x.TenantId == tenant);
        var user = await db.Memberships.Where(x => x.TenantId == tenant).Select(x => x.UserId).FirstAsync();
        var wo = new WorkOrder
        {
            TenantId = tenant, Id = Guid.NewGuid(), Code = "PURGE-B", Title = "Phiếu doanh nghiệp B", CustomerId = site.CustomerId, SiteId = site.Id,
            ChecklistTemplateId = await db.ChecklistTemplates.Where(x => x.TenantId == tenant).Select(x => x.Id).FirstAsync(),
            ServiceKind = ServiceKind.Repair, Coverage = Coverage.Billable, Status = WoStatus.InProgress, CreatedAt = now, UpdatedAt = now,
        };
        db.WorkOrders.Add(wo);
        await db.SaveChangesAsync();
        db.Attachments.Add(new Attachment
        {
            TenantId = tenant, Id = id, WorkOrderId = wo.Id, Kind = "audio", Mime = "audio/webm", Size = 68, Sha256 = new string('0', 64), Status = MediaStatus.Pending,
            ByUserId = user, CapturedAt = now, ReceivedAt = now, PurgeAfter = now.AddMinutes(-1),
        });
        await db.SaveChangesAsync();
        return id;
    });
}

public class VoiceReviewTests : IClassFixture<Server>
{
    private readonly Server _s;
    public VoiceReviewTests(Server s) => _s = s;

    private async Task<(Client Tech, Guid Order, Guid Consent, Guid Run, string Symptom)> Drafted()
    {
        var (tech, wo, consent) = await Voice.Consented(_s);
        Guid audio = Guid.NewGuid(), run = Guid.NewGuid();
        await tech.Upload(wo, Voice.Webm, "audio", "audio/webm", audio, consent);
        await tech.Applied(Client.Op("capture.submit", wo, new { captureId = Guid.NewGuid(), runId = run, workOrderId = wo, audioAttachmentId = audio, imageAttachmentId = (Guid?)null, manualText = (string?)null }));
        await _s.Work();
        var symptom = (await tech.Get($"/extractions/{run}")).Body.GetProperty("draft").GetProperty("symptom");
        Assert.Equal("transcript", symptom.GetProperty("source").GetProperty("kind").GetString());
        return (tech, wo, consent, run, symptom.GetProperty("value").GetString()!);
    }

    private static object Review(Guid wo, Guid run, string value, string? from, DateTimeOffset? at = null)
        => Client.Op("extraction.review", wo, new { runId = run, workOrderId = wo, fields = new[] { new { kind = "symptom", noteId = Guid.NewGuid(), value, suggestedFrom = from } } }, at: at);

    private async Task PurgeDraft(Guid run)
    {
        await Voice.Purge(_s);
        Assert.Null(await _s.With(db => db.ExtractionRuns.Where(x => x.Id == run).Select(x => x.DraftJson).SingleAsync()));
    }

    private Task<string[]> Sources(Guid wo) => _s.With(db => db.FieldEvidence.Where(n => n.WorkOrderId == wo).Select(n => n.Source).ToArrayAsync());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Review_approved_before_withdrawal_is_kept_and_labelled_ai_even_after_purge(bool purged)
    {
        var (tech, wo, consent, run, symptom) = await Drafted();
        var approved = Review(wo, run, symptom, "transcript");
        await tech.Applied(approved);
        await Voice.Withdraw(tech, wo, consent);
        if (purged) await PurgeDraft(run);
        // Mất phản hồi, gửi lại đúng mã lệnh không tạo ghi chú thứ hai.
        Assert.Equal("duplicate", Assert.Single(await tech.Push(approved)).GetProperty("status").GetString());
        Assert.Equal(new[] { "ai-reviewed" }, await Sources(wo));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Late_voice_review_is_rejected_even_if_the_other_device_clock_is_slow(bool supplement)
    {
        var (tech, wo, consent, run, symptom) = await Drafted();
        var second = await _s.Login("ky.thuat1");
        if (supplement) await tech.Applied(Review(wo, run, "Đã kiểm tra", "none"));
        await Voice.Withdraw(tech, wo, consent);
        var delayed = Client.Op("extraction.review", wo, new
        {
            runId = run, workOrderId = wo, supplement,
            fields = new[] { new { kind = "symptom", noteId = Guid.NewGuid(), value = symptom + ".", suggestedFrom = "transcript" } },
        }, at: DateTimeOffset.UtcNow.AddSeconds(-30));
        var result = Assert.Single(await second.Push(delayed));
        Assert.Equal("audio_unavailable", result.GetProperty("code").GetString());
        Assert.Equal(supplement ? 1 : 0, (await Sources(wo)).Length);
        Assert.False(await _s.With(db => db.FieldEvidence.AnyAsync(n => n.WorkOrderId == wo && n.Text.Contains(symptom))));
    }

    [Theory]
    [InlineData("transcript", false)]
    [InlineData("transcript", true)]
    [InlineData(null, false)] // Bản ứng dụng cũ chưa gửi nguồn gợi ý.
    [InlineData(null, true)]
    public async Task Voice_suggestion_cannot_be_approved_after_withdrawal(string? from, bool purged)
    {
        var (tech, wo, consent, run, symptom) = await Drafted();
        await Voice.Withdraw(tech, wo, consent);
        if (purged) await PurgeDraft(run);
        var oldClient = Client.Op("extraction.review", wo, new { runId = run, workOrderId = wo,
            fields = new[] { new { kind = "symptom", noteId = Guid.NewGuid(), value = symptom } } });
        var r = Assert.Single(await tech.Push(from == null ? oldClient : Review(wo, run, symptom, from)));
        Assert.Equal("conflict", r.GetProperty("status").GetString());
        Assert.Equal("audio_unavailable", r.GetProperty("code").GetString());
        Assert.Empty(await Sources(wo));

        // Nhập tay sau khi rút đồng ý vẫn được, và không bị ghi nhầm là gợi ý AI.
        await tech.Applied(Review(wo, run, "Tôi tự nghe thấy máy rung", "none"));
        Assert.Equal(new[] { "manual" }, await Sources(wo));
        var log = await _s.With(db => db.ExtractionRuns.Where(x => x.Id == run).Select(x => x.ReviewJson).SingleAsync());
        Assert.Equal(JsonValueKind.Null, JsonSerializer.Deserialize<JsonElement>(log!)[0].GetProperty("suggested").ValueKind);
    }

    [Fact]
    public async Task Supplement_retains_provenance_and_does_not_replace_the_original_review()
    {
        var (tech, wo, _, run, symptom) = await Drafted();
        var second = await _s.Login("ky.thuat1");
        object Supplement() => Client.Op("extraction.review", wo, new
        {
            runId = run, workOrderId = wo, supplement = true,
            fields = new[] { new { kind = "symptom", noteId = Guid.NewGuid(), value = symptom + ".", suggestedFrom = "transcript" } },
        });
        Assert.Equal("bad_status", Assert.Single(await second.Push(Supplement())).GetProperty("code").GetString());
        await tech.Applied(Review(wo, run, "Đã đo lại", "transcript"));
        Task<string?> Log() => _s.With(db => db.ExtractionRuns.Where(r => r.Id == run).Select(r => r.ReviewJson).SingleAsync());
        var before = await Log();
        await second.Applied(Supplement());
        Assert.NotNull(before);
        Assert.Equal(before, await Log());
        Assert.True(await _s.With(db => db.FieldEvidence.AnyAsync(n => n.WorkOrderId == wo && n.ExtractionId == run
            && n.Text == symptom + "." && n.Source == "ai-reviewed")));
    }

    [Fact]
    public async Task Unknown_suggestion_source_is_rejected()
    {
        var (tech, wo, _, run, symptom) = await Drafted();
        Assert.Equal("bad_source", Assert.Single(await tech.Push(Review(wo, run, symptom, "khac"))).GetProperty("code").GetString());
    }
}
