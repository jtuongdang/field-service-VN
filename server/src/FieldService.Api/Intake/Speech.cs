using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FieldService.Api.Intake;

/// <summary>Kết nối tới model chạy trên cùng máy. Không theo chuyển hướng và không qua proxy, nên dữ liệu không rời máy.</summary>
public static class LocalModel
{
    public static Uri Address(string url)
    {
        var u = new Uri(url);
        if (!(u.Host == "localhost" || (IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip)))) throw new InvalidOperationException("Model cục bộ phải dùng địa chỉ loopback.");
        return u;
    }
    public static HttpClient Client() => new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
}

public interface IAudioConverter
{
    /// <summary>Trả WAV 16 kHz một kênh, hoặc null kèm lý do.</summary>
    Task<(byte[]? Wav, string? Problem)> ToWav(byte[] audio, string mime, CancellationToken ct);
}

/// <summary>Đổi tệp ghi âm bằng ffmpeg cài trên máy chủ. Tệp tạm nằm trong thư mục riêng và bị xóa ngay sau khi đổi.</summary>
public sealed class FfmpegConverter : IAudioConverter
{
    /// <summary>Ứng dụng tự dừng ở 60 giây. Tệp chọn từ máy có thể dài hơn, phần sau mốc này không được đổi.</summary>
    public const int MaxSeconds = 65;
    private static readonly string[] Candidates = { "/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg", "/usr/bin/ffmpeg", @"C:\Program Files\ffmpeg\bin\ffmpeg.exe" };
    // Chỉ định bộ đọc theo loại tệp đã kiểm khi tải lên, không để ffmpeg tự đoán.
    private static readonly Dictionary<string, string> Demuxers = new() { ["audio/webm"] = "matroska", ["audio/ogg"] = "ogg", ["audio/mp4"] = "mov", ["audio/wav"] = "wav", ["audio/mpeg"] = "mp3" };
    private readonly string? _exe;

    public FfmpegConverter(string? path = null) => _exe = path is { Length: > 0 } ? path : Candidates.FirstOrDefault(File.Exists);
    public bool Available => _exe != null && File.Exists(_exe);

    public async Task<(byte[]? Wav, string? Problem)> ToWav(byte[] audio, string mime, CancellationToken ct)
    {
        if (!Available) return (null, "Máy chủ chưa có ffmpeg để đọc tệp ghi âm. Nghe lại bản ghi và nhập tay.");
        if (!Demuxers.TryGetValue(mime, out var demuxer)) return (null, "Loại tệp ghi âm này chưa chuyển thành chữ được. Nghe lại bản ghi và nhập tay.");
        var dir = Directory.CreateTempSubdirectory("fsvn-audio-").FullName;
        try
        {
            string input = Path.Combine(dir, "in"), output = Path.Combine(dir, "out.wav");
            await File.WriteAllBytesAsync(input, audio, ct);
            var psi = new ProcessStartInfo(_exe!) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, WorkingDirectory = dir };
            foreach (var a in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "file", "-f", demuxer, "-i", input, "-map", "0:a:0", "-t", MaxSeconds.ToString(), "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", "-f", "wav", output }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var drain = Task.WhenAll(p.StandardError.ReadToEndAsync(), p.StandardOutput.ReadToEndAsync());
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                p.Kill(true);
                await p.WaitForExitAsync(CancellationToken.None);
                ct.ThrowIfCancellationRequested();
                return (null, "Đọc tệp ghi âm quá lâu. Nghe lại bản ghi và nhập tay.");
            }
            await drain;
            // Phần đầu WAV dài 44 byte trở lên. Không có mẫu âm thanh nào thì coi như không đọc được.
            if (p.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length <= 100) return (null, "Không đọc được tệp ghi âm. Nghe lại bản ghi và nhập tay.");
            return (await File.ReadAllBytesAsync(output, ct), null);
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>
/// Chuyển giọng nói thành chữ qua whisper-server của whisper.cpp chạy trên cùng máy (POST /inference, trả {"text": ...}).
/// Máy chủ này xử lý từng yêu cầu một, nên thời gian chờ tính cả lượt đang xếp hàng.
/// </summary>
public sealed class WhisperTranscriber : ITranscriber
{
    /// <summary>Gợi từ trong nghề. Không đưa mã lỗi vào đây: gặp bản ghi gần như im lặng, model có thể chép lại đoạn gợi.</summary>
    public const string TradeWords = "Kỹ thuật viên điện lạnh ghi nhận hiện trường: máy số một, kho A, dàn nóng, dàn lạnh, máy nén, quạt, tụ điện, bo mạch, môi chất, nạp gas, ống đồng, nước ngưng, đệm chống rung, báo mã lỗi, dòng điện, ampe, checklist.";
    private const string Manual = " Nghe lại bản ghi và nhập tay.";
    // Whisper ghi tiếng động dạng [tiếng ồn] hoặc (nhạc).
    private static readonly Regex Noise = new(@"\[[^\]]{0,60}\]|\([^)]{0,60}\)|[♪♫*]", RegexOptions.None, TimeSpan.FromMilliseconds(200));
    private readonly HttpClient _http; private readonly IAudioConverter _audio;

    public WhisperTranscriber(HttpClient http, string baseUrl, IAudioConverter audio, TimeSpan? timeout = null)
    { _http = http; _http.BaseAddress = LocalModel.Address(baseUrl); _http.Timeout = timeout ?? TimeSpan.FromSeconds(120); _http.MaxResponseContentBufferSize = 1024 * 1024; _audio = audio; }

    public string Name => "whisper.cpp"; public string Version => "server"; public bool IsFixture => false;

    public async Task<TextResult> Transcribe(MediaInput audio, CancellationToken ct)
    {
        var (wav, problem) = await _audio.ToWav(audio.Bytes, audio.Mime, ct);
        if (wav == null) return new(null, problem);
        string? text;
        try
        {
            using var file = new ByteArrayContent(wav) { Headers = { ContentType = new MediaTypeHeaderValue("audio/wav") } };
            using var form = new MultipartFormDataContent { { file, "\"file\"", "\"audio.wav\"" } };
            foreach (var (k, v) in new[] { ("language", "vi"), ("response_format", "json"), ("temperature", "0"), ("prompt", TradeWords) }) form.Add(new StringContent(v), $"\"{k}\"");
            using var res = await _http.PostAsync("/inference", form, ct);
            if (!res.IsSuccessStatusCode) return new(null, "Bộ nhận giọng nói báo lỗi." + Manual);
            using var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            text = body.RootElement.ValueKind == JsonValueKind.Object && body.RootElement.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        }
        catch (HttpRequestException) { return new(null, "Bộ nhận giọng nói chưa chạy." + Manual); }
        catch (JsonException) { return new(null, "Bộ nhận giọng nói trả kết quả sai dạng." + Manual); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(null, "Bộ nhận giọng nói phản hồi quá lâu." + Manual); }

        text = Regex.Replace(Noise.Replace((text ?? "").Normalize(), " "), @"\s+", " ").Trim();
        if (!text.Any(char.IsLetterOrDigit) || TradeWords.Contains(text.TrimEnd('.', ' '), StringComparison.OrdinalIgnoreCase)) return new(null, "Không nghe rõ lời trong bản ghi." + Manual);
        const int second = 16000 * 2;
        return new(text, wav.Length > (FfmpegConverter.MaxSeconds - 1) * second ? $"Chỉ chuyển thành chữ {FfmpegConverter.MaxSeconds} giây đầu của bản ghi." : null);
    }
}

/// <summary>
/// Đưa mã lỗi đọc thành lời về dạng viết: "báo e ba" thành "báo E3", "lỗi hát mười một" thành "lỗi H11".
/// Chỉ đổi khi đứng ngay sau "lỗi", "mã", "báo", "hiện" hoặc "nháy", vì "kho a ba máy" không phải mã A3.
/// </summary>
public static class SpokenCodes
{
    private static readonly Dictionary<string, string> Letters = new()
    {
        ["a"] = "A", ["bê"] = "B", ["bờ"] = "B", ["b"] = "B", ["xê hát"] = "CH", ["cê hát"] = "CH", ["ch"] = "CH", ["xê"] = "C", ["cê"] = "C", ["c"] = "C", ["dê"] = "D", ["d"] = "D",
        ["e"] = "E", ["ê"] = "E", ["ép phờ"] = "F", ["ép"] = "F", ["phờ"] = "F", ["f"] = "F", ["hát"] = "H", ["hắt"] = "H", ["hờ"] = "H", ["h"] = "H", ["j"] = "J",
        ["en lờ"] = "L", ["e lờ"] = "L", ["lờ"] = "L", ["l"] = "L", ["pê"] = "P", ["pờ"] = "P", ["p"] = "P", ["u"] = "U",
    };
    private static readonly Dictionary<string, int> Digits = new()
    {
        ["không"] = 0, ["linh"] = 0, ["lẻ"] = 0, ["một"] = 1, ["mốt"] = 1, ["hai"] = 2, ["ba"] = 3, ["bốn"] = 4, ["tư"] = 4, ["năm"] = 5, ["lăm"] = 5, ["sáu"] = 6, ["bảy"] = 7, ["bẩy"] = 7, ["tám"] = 8, ["chín"] = 9,
    };
    /// <summary>Từ dẫn đứng ngay trước mã lỗi, kể cả vài từ đệm như "báo lỗi là".</summary>
    public const string Lead = @"(?<![\p{L}\d])(?:lỗi|mã|báo|hiện|hiển thị|nháy)(?:\s+(?:lỗi|mã|số|là|lên|ra|đang|vẫn|chữ|trên|màn hình)){0,4}[\s:]+";
    private static readonly Regex Pattern = Build();

    private static Regex Build()
    {
        static string Any(IEnumerable<string> words) => string.Join("|", words.OrderByDescending(w => w.Length).Select(w => w.Replace(" ", @"[\s-]+")));
        var d = $"(?:{Any(Digits.Keys)})";
        // Số đi liền đơn vị đếm là một cụm khác: "báo e ba hai lần" là E3, "báo e ba lần" thì chưa rõ nên để nguyên.
        const string count = @"(?!\s+(?:mươi|chục|trăm|lần|ngày|giờ|phút|giây|tiếng|hôm|tuần|tháng|độ|ampe)(?!\p{L}))";
        return new Regex(
            $@"(?<lead>{Lead})" +
            // "E3 12 giờ" là E3, còn "H 1 1" là H11: chỉ ghép các chữ số rời khi chữ cái cũng đứng rời.
            $@"(?<code>(?<letter>{Any(Letters.Keys)})(?:(?<num>\d{{1,3}})|[\s.-]+(?<num>\d(?:[\s-]\d){{1,2}}|\d{{1,3}})|[\s-]+(?<word>mười(?:\s+{d})?|{d}\s+mươi(?:\s+{d})?|{d}(?:\s+{d}){{0,2}})))" +
            @"(?![\p{L}\d?]|[.,]\d)" + count,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    }

    /// <summary>Trả câu đã đổi và những chỗ đã đổi, để người duyệt biết máy hiểu thế nào.</summary>
    public static (string Text, List<(string Heard, string Code)> Changes) Normalize(string text)
    {
        var changes = new List<(string, string)>();
        var result = Pattern.Replace(text.Normalize(), m =>
        {
            var heard = m.Groups["code"].Value;
            var code = Letters[Regex.Replace(m.Groups["letter"].Value.ToLowerInvariant(), @"[\s-]+", " ")]
                + (m.Groups["num"].Success ? Regex.Replace(m.Groups["num"].Value, @"[\s-]", "") : Number(m.Groups["word"].Value));
            if (code != heard) changes.Add((heard, code));
            return m.Groups["lead"].Value + code;
        });
        return (result, changes);
    }

    private static string Number(string words)
    {
        var w = words.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (w[0] == "mười") return "1" + (w.Length > 1 ? Digits[w[1]] : 0);
        if (w.Length > 1 && w[1] == "mươi") return Digits[w[0]].ToString() + (w.Length > 2 ? Digits[w[2]] : 0);
        return string.Concat(w.Select(x => Digits[x]));
    }
}
