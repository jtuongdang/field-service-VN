using System.Diagnostics;
using System.Text;
using FieldService.Api.Domain;

namespace FieldService.Api.Papers;

/// <summary>In PDF bằng Chrome/Chromium đã cài, hồ sơ tạm riêng và chặn mọi truy cập mạng. CSP trong tài liệu chặn script (cờ scriptEnabled=false làm hỏng lệnh in của Chrome 159).</summary>
public sealed class PdfRenderer
{
    private static readonly string[] Candidates =
    {
        "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", "/Applications/Chromium.app/Contents/MacOS/Chromium",
        "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser",
        @"C:\Program Files\Google\Chrome\Application\chrome.exe", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    };
    private readonly SemaphoreSlim _gate = new(2);
    private readonly string? _browser;

    public PdfRenderer(IConfiguration cfg) => _browser = cfg["Pdf:Browser"] is { Length: > 0 } p ? p : Candidates.FirstOrDefault(File.Exists);
    public bool Available => _browser != null && File.Exists(_browser);

    public async Task<byte[]> Render(string html, CancellationToken ct)
    {
        if (!Available) throw new DomainException(503, "pdf_unavailable", "Máy chủ chưa có Chrome hoặc Chromium để xuất PDF.");
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(20), ct)) throw new DomainException(503, "pdf_busy", "Đang có nhiều yêu cầu in. Thử lại sau ít giây.");
        var dir = Directory.CreateTempSubdirectory("fsvn-pdf-").FullName;
        try
        {
            var input = Path.Combine(dir, "in.html");
            var output = Path.Combine(dir, "out.pdf");
            await File.WriteAllTextAsync(input, html, new UTF8Encoding(false), ct);
            var psi = new ProcessStartInfo(_browser!) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
            var args = new[]
            {
                "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-background-networking",
                "--disable-component-update", "--disable-sync", "--use-mock-keychain", "--host-resolver-rules=MAP * ~NOTFOUND",
                "--user-data-dir=" + Path.Combine(dir, "profile"), "--no-pdf-header-footer", "--print-to-pdf=" + output, new Uri(input).AbsoluteUri,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var drain = Task.WhenAll(p.StandardError.ReadToEndAsync(), p.StandardOutput.ReadToEndAsync());
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(45));
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                p.Kill(true);
                throw new DomainException(504, "pdf_timeout", "Xuất PDF quá thời gian cho phép.");
            }
            await Task.WhenAny(drain, Task.Delay(1000, CancellationToken.None));
            if (!File.Exists(output)) throw new DomainException(500, "pdf_failed", "Không tạo được PDF.");
            return await File.ReadAllBytesAsync(output, ct);
        }
        finally
        {
            _gate.Release();
            await Remove(dir);
        }
    }

    private static async Task Remove(string dir)
    {
        // Chrome có thể còn đóng tệp hồ sơ trong tích tắc sau khi thoát.
        for (var i = 0; i < 10; i++)
        {
            try { Directory.Delete(dir, true); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (IOException) { await Task.Delay(200); }
        }
    }
}
