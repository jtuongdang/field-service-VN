using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using FieldService.Api.Intake;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace FieldService.Tests;

public class SpokenCodeTests
{
    [Theory]
    [InlineData("Máy số một kho a báo e ba, rung nhẹ", "Máy số một kho a báo E3, rung nhẹ")]
    [InlineData("Máy báo ê ba", "Máy báo E3")]
    [InlineData("báo lỗi E 3", "báo lỗi E3")] [InlineData("báo lỗi e-3.", "báo lỗi E3.")] [InlineData("mã lỗi là e3", "mã lỗi là E3")]
    [InlineData("lỗi e không ba", "lỗi E03")] [InlineData("lỗi H 1 1 nhấp nháy", "lỗi H11 nhấp nháy")]
    [InlineData("mã hát một một", "mã H11")] [InlineData("mã hát mười một", "mã H11")] [InlineData("lỗi hát chín mươi bảy", "lỗi H97")]
    [InlineData("hiện ép chín mốt", "hiện F91")] [InlineData("hiện trên màn hình u bốn", "hiện trên màn hình U4")]
    [InlineData("lỗi xê hát không năm", "lỗi CH05")] [InlineData("Lỗi En-lờ năm", "Lỗi L5")] [InlineData("lỗi pê tám mươi", "lỗi P80")]
    [InlineData("báo e ba hai lần từ sáng", "báo E3 hai lần từ sáng")] [InlineData("báo E3 12 giờ trưa", "báo E3 12 giờ trưa")]
    [InlineData("báo e ba rồi mất, sau đó báo lỗi u hai", "báo E3 rồi mất, sau đó báo lỗi U2")]
    public void Spoken_codes_are_written_out(string heard, string text) => Assert.Equal(text, SpokenCodes.Normalize(heard).Text);

    [Theory]
    [InlineData("Kho a ba máy đều chạy")] [InlineData("gọi e ba lần không được")] [InlineData("báo e ba lần")] [InlineData("báo e ba mươi phút nữa tới")]
    [InlineData("báo a 12,5 ampe")] [InlineData("báo cho chị Ba biết")] [InlineData("lỗi ép suất hai bên")] [InlineData("cảnh báo ba máy")] [InlineData("Máy chạy êm, không lỗi")] [InlineData("")]
    public void Ordinary_words_are_left_alone(string text) { var r = SpokenCodes.Normalize(text); Assert.Equal(text, r.Text); Assert.Empty(r.Changes); }

    [Fact] public void Changes_tell_what_was_heard() => Assert.Equal(new[] { ("e ba", "E3") }, SpokenCodes.Normalize("báo e ba").Changes);
    [Fact] public void Decomposed_accents_are_understood() => Assert.Equal("lỗi H11", SpokenCodes.Normalize("lỗi hát một một".Normalize(NormalizationForm.FormD)).Text);

    [Theory]
    [InlineData("Máy HVAC-F01 dùng gas R32 báo E3", "E3")] [InlineData("Phòng B12 báo lỗi U4", "U4")] [InlineData("Khách báo phòng B12 lỗi E3", "E3")]
    [InlineData("Khách nói hôm trước E5", "E5")] [InlineData("Đã nạp gas R32, máy chạy êm", null)]
    public async Task Error_code_is_not_confused_with_asset_room_or_refrigerant(string text, string? code)
    {
        var ev = new[] { new Evidence("transcript", Guid.NewGuid(), text) };
        var (json, problems) = ExtractionProcessor.Vet(await new RuleDraftExtractor().Draft(ev, default), ev);
        Assert.Empty(problems);
        Assert.Equal(code, JsonDocument.Parse(json!).RootElement.GetProperty("errorCode") is { ValueKind: JsonValueKind.Object } e ? e.GetProperty("value").GetString() : null);
    }
}

public class WhisperTests
{
    private sealed class Wav : IAudioConverter
    {
        private readonly int _seconds; public Wav(int seconds = 3) => _seconds = seconds;
        public Task<(byte[]? Wav, string? Problem)> ToWav(byte[] a, string m, CancellationToken ct) => Task.FromResult<(byte[]?, string?)>((new byte[44 + _seconds * 32000], null));
    }
    private sealed class Reply : HttpMessageHandler
    {
        private readonly Func<CancellationToken, Task<HttpResponseMessage>> _f; public Reply(Func<CancellationToken, Task<HttpResponseMessage>> f) => _f = f;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage q, CancellationToken ct) => _f(ct);
    }
    private static Reply Says(string body, HttpStatusCode status = HttpStatusCode.OK) => new(_ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) }));
    private static string Json(string text) => JsonSerializer.Serialize(new { text });
    private static Task<TextResult> Run(HttpMessageHandler h, IAudioConverter? c = null, TimeSpan? timeout = null) => new WhisperTranscriber(new HttpClient(h), "http://127.0.0.1:8080", c ?? new Wav(), timeout).Transcribe(new MediaInput(Guid.NewGuid(), "audio/webm", new byte[] { 1 }), default);

    [Fact] public async Task Segments_are_joined_into_one_line() { var r = await Run(Says(Json(" Máy số một báo e ba,\n rung nhẹ.\n"))); Assert.Equal(new TextResult("Máy số một báo e ba, rung nhẹ.", null), r); }
    [Fact] public async Task Long_recording_says_it_was_cut() { var r = await Run(Says(Json("Máy rung")), new Wav(FfmpegConverter.MaxSeconds)); Assert.Equal("Máy rung", r.Text); Assert.Contains("65 giây đầu", r.Warning); }

    [Theory]
    [InlineData("")] [InlineData(" [BLANK_AUDIO]\n")] [InlineData("(tiếng nhạc) ♪")] [InlineData("...")] [InlineData("Dàn nóng, dàn lạnh, máy nén.")]
    public async Task Silence_noise_or_echoed_hint_is_not_a_transcript(string text) { var r = await Run(Says(Json(text))); Assert.Null(r.Text); Assert.Contains("Không nghe rõ", r.Warning); }

    [Theory]
    [InlineData(500, "{\"error\":\"failed to process audio\"}", "báo lỗi")] [InlineData(503, "{\"status\":\"loading model\"}", "báo lỗi")] [InlineData(302, "", "báo lỗi")]
    [InlineData(200, "<html>", "sai dạng")] [InlineData(200, "[]", "Không nghe rõ")] [InlineData(200, "{\"text\":5}", "Không nghe rõ")]
    public async Task Bad_answers_lead_to_manual_entry(int status, string body, string warning) { var r = await Run(Says(body, (HttpStatusCode)status)); Assert.Null(r.Text); Assert.Contains(warning, r.Warning); Assert.Contains("nhập tay", r.Warning); }

    [Fact] public async Task Stopped_server_leads_to_manual_entry() { var r = await Run(new Reply(_ => throw new HttpRequestException("refused"))); Assert.Null(r.Text); Assert.Contains("chưa chạy", r.Warning); }
    [Fact] public async Task Slow_server_is_given_up() { var r = await Run(new Reply(async ct => { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); }), timeout: TimeSpan.FromMilliseconds(100)); Assert.Null(r.Text); Assert.Contains("quá lâu", r.Warning); }
    [Theory] [InlineData("https://example.com")] [InlineData("http://192.168.1.5:8080")] [InlineData("http://localhost.example.com")]
    public void Remote_speech_address_is_refused(string url) => Assert.Throws<InvalidOperationException>(() => new WhisperTranscriber(new HttpClient(), url, new Wav()));
    [Fact] public void Hint_has_no_error_code() { Assert.Equal(TradeWordsPlain, SpokenCodes.Normalize(TradeWordsPlain).Text); Assert.DoesNotMatch(@"[A-Z]\d", TradeWordsPlain); }
    private const string TradeWordsPlain = WhisperTranscriber.TradeWords;
}

public class FfmpegConverterTests
{
    /// <summary>Âm 440 Hz, 44,1 kHz, hai kênh.</summary>
    private static byte[] Tone(double seconds)
    {
        var n = (int)(44100 * seconds); using var m = new MemoryStream(); using var w = new BinaryWriter(m);
        w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + n * 4); w.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(44100); w.Write(44100 * 4); w.Write((short)4); w.Write((short)16); w.Write(Encoding.ASCII.GetBytes("data")); w.Write(n * 4);
        for (var i = 0; i < n; i++) { var v = (short)(8000 * Math.Sin(2 * Math.PI * 440 * i / 44100)); w.Write(v); w.Write(v); }
        return m.ToArray();
    }
    private static async Task<byte[]> Encode(byte[] wav, params string[] args)
    {
        var dir = Directory.CreateTempSubdirectory("fsvn-test-audio-").FullName;
        try
        {
            string i = Path.Combine(dir, "i.wav"), o = Path.Combine(dir, "o"); await File.WriteAllBytesAsync(i, wav);
            var exe = new[] { "/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg", "/usr/bin/ffmpeg" }.First(File.Exists);
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false }; foreach (var a in new[] { "-nostdin", "-loglevel", "error", "-i", i }.Concat(args).Append(o)) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!; await p.WaitForExitAsync(); Assert.Equal(0, p.ExitCode); return await File.ReadAllBytesAsync(o);
        }
        finally { Directory.Delete(dir, true); }
    }

    // Loại tệp Chrome (webm), Safari (mp4) và Firefox (ogg) ghi ra. Máy không có ffmpeg thì kiểm nhánh báo thiếu.
    [Theory]
    [InlineData("audio/wav")] [InlineData("audio/webm", "-c:a", "libopus", "-f", "webm")] [InlineData("audio/ogg", "-c:a", "libopus", "-f", "ogg")]
    [InlineData("audio/mp4", "-c:a", "aac", "-f", "mp4")] [InlineData("audio/mp4", "-c:a", "aac", "-f", "mp4", "-movflags", "frag_keyframe+empty_moov")]
    public async Task Browser_recordings_become_16_khz_mono(string mime, params string[] args)
    {
        var c = new FfmpegConverter();
        if (!c.Available) { Assert.Contains("ffmpeg", (await c.ToWav(Tone(0.1), mime, default)).Problem); return; }
        var source = args.Length == 0 ? Tone(2) : await Encode(Tone(2), args);
        Assert.Equal(mime, Api.Media.Sniffer.Inspect(source).Mime);
        var (wav, problem) = await c.ToWav(source, mime, default);
        Assert.Null(problem);
        Assert.Equal((1, 16000), (BitConverter.ToInt16(wav!, 22), BitConverter.ToInt32(wav!, 24)));
        Assert.InRange(wav!.Length, 1.9 * 32000, 2.2 * 32000);
    }

    [Theory] [InlineData("audio/webm")] [InlineData("audio/mp4")] [InlineData("image/png")]
    public async Task Unreadable_file_is_reported(string mime)
    {
        var (wav, problem) = await new FfmpegConverter().ToWav(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }.Concat(new byte[64]).ToArray(), mime, default);
        Assert.Null(wav); Assert.Contains("nhập tay", problem);
    }
    [Fact] public async Task Missing_ffmpeg_is_reported() { var r = await new FfmpegConverter("/khong/co/ffmpeg").ToWav(Tone(0.1), "audio/wav", default); Assert.Null(r.Wav); Assert.Contains("ffmpeg", r.Problem); }
}

/// <summary>Đi trọn đường: tải bản ghi, gọi máy chủ Whisper giả qua HTTP thật, ra gợi ý chờ duyệt.</summary>
public class WhisperFlowTests : IClassFixture<Server>
{
    private readonly Server _s; public WhisperFlowTests(Server s) => _s = s;
    private sealed class Raw : IAudioConverter { public Task<(byte[]? Wav, string? Problem)> ToWav(byte[] a, string m, CancellationToken ct) => Task.FromResult<(byte[]?, string?)>((a, null)); }

    private async Task<JsonElement> Capture(string? url)
    {
        var a = await _s.Login("dieu.phoi"); var t = await _s.Login("ky.thuat1"); var wo = await Demo.Assigned(a);
        await t.Applied(Client.Op("wo.start", wo, new { workOrderId = wo, visitId = Guid.NewGuid() }, 2));
        Guid consent = Guid.NewGuid(), audio = Guid.NewGuid(), run = Guid.NewGuid();
        await t.Applied(Client.Op("consent.record", wo, new { id = consent, workOrderId = wo, purpose = "audio", noticeVersion = "2026-12", subjectName = "Nguyễn Văn Kỹ Thuật", granted = true }));
        await t.Upload(wo, new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }.Concat(new byte[64]).ToArray(), "audio", "audio/webm", audio, consent);
        await t.Applied(Client.Op("capture.submit", wo, new { captureId = Guid.NewGuid(), runId = run, workOrderId = wo, audioAttachmentId = audio, imageAttachmentId = (Guid?)null, manualText = (string?)null }));
        using var app = _s.WithWebHostBuilder(b => { b.UseSetting("Ai:Speech", "whisper"); b.UseSetting("Ai:WhisperUrl", url); b.ConfigureTestServices(x => x.AddSingleton<IAudioConverter, Raw>()); });
        await using (var scope = app.Services.CreateAsyncScope()) while (await scope.ServiceProvider.GetRequiredService<ExtractionProcessor>().ProcessNext(default)) { }
        return (await t.Get($"/extractions/{run}")).Body;
    }

    [Fact]
    public async Task Spoken_code_reaches_the_review_with_a_note_and_nothing_is_saved_yet()
    {
        var b = WebApplication.CreateBuilder(); b.WebHost.UseUrls("http://127.0.0.1:0"); await using var whisper = b.Build();
        Dictionary<string, string>? seen = null; var size = 0L;
        whisper.MapPost("/inference", async (HttpRequest q) => { var f = await q.ReadFormAsync(); seen = f.ToDictionary(x => x.Key, x => x.Value.ToString()); size = f.Files["file"]!.Length; return Results.Text("{\"text\":\" Máy số một kho a báo e ba,\\n rung nhẹ.\\n\"}", "application/json"); });
        await whisper.StartAsync();
        var x = await Capture(whisper.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());

        Assert.Equal(("vi", "json", 68L), (seen!["language"], seen["response_format"], size)); Assert.Equal(WhisperTranscriber.TradeWords, seen["prompt"]);
        Assert.Equal("NeedsReview", x.GetProperty("status").GetString()); Assert.False(x.GetProperty("isFixture").GetBoolean());
        Assert.Equal("Máy số một kho a báo E3, rung nhẹ.", x.GetProperty("transcript").GetString());
        var code = x.GetProperty("draft").GetProperty("errorCode"); Assert.Equal("E3", code.GetProperty("value").GetString()); Assert.Equal("transcript", code.GetProperty("source").GetProperty("kind").GetString());
        Assert.Equal("Đã hiểu “e ba” là mã E3. Nghe lại để chắc.", Assert.Single(x.GetProperty("warnings").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task Stopped_whisper_leaves_the_recording_for_manual_entry()
    {
        // Cổng vừa đóng nên chắc chắn không ai nghe.
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); l.Start(); var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        var x = await Capture($"http://127.0.0.1:{port}");
        Assert.Equal("NeedsManual", x.GetProperty("status").GetString()); Assert.Contains("chưa chạy", x.GetProperty("warnings").ToString());
    }
}
