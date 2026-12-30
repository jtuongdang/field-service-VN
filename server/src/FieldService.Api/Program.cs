using System.Threading.RateLimiting;
using FieldService.Api.Domain;
using FieldService.Api.Endpoints;
using FieldService.Api.Intake;
using FieldService.Api.Media;
using FieldService.Api.Papers;
using FieldService.Api.Security;
using FieldService.Api.Storage;
using FieldService.Api.Sync;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

var command = args.FirstOrDefault(a => a is "migrate" or "seed");
var b = WebApplication.CreateBuilder(args.Where(a => a != command).ToArray());
var cfg = b.Configuration;
var home = Path.GetFullPath(cfg["Storage:Home"] ?? ".local");
var secure = cfg.GetValue("Security:SecureCookie", !b.Environment.IsDevelopment());

b.WebHost.ConfigureKestrel(k => { k.AddServerHeader = false; k.Limits.MaxRequestBodySize = 2 * 1024 * 1024; });
b.Services.AddDbContext<AppDb>(o => o.UseNpgsql(cfg.GetConnectionString("Main") ?? throw new InvalidOperationException("Thiếu ConnectionStrings:Main."), n => n.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)));
b.Services.AddDataProtection().SetApplicationName("fsvn").PersistKeysToFileSystem(Directory.CreateDirectory(Path.Combine(home, "keys")));
b.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(null, false));
    o.SerializerOptions.RespectNullableAnnotations = true;
    o.SerializerOptions.Encoder = Json.VietnameseSafe;
});
b.Services.AddFieldAuth(secure);
b.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    RateLimitPartition<string> Window(HttpContext h, string name, int fallback) => RateLimitPartition.GetFixedWindowLimiter(
        $"{name}:{h.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? h.Connection.RemoteIpAddress?.ToString()}", _ => new FixedWindowRateLimiterOptions { PermitLimit = cfg.GetValue($"RateLimit:{name}", fallback), Window = TimeSpan.FromMinutes(1) });
    o.AddPolicy("login", h => Window(h, "login", 10));
    o.AddPolicy("media", h => Window(h, "media", 120));
    o.AddPolicy("heavy", h => Window(h, "heavy", 30));
});
b.Services.AddSingleton(TimeProvider.System);
b.Services.AddSingleton(new MediaOptions { Root = Path.Combine(home, "media"), AudioRetentionDays = cfg.GetValue("Media:AudioRetentionDays", 90) });
b.Services.AddSingleton<PdfRenderer>();
b.Services.AddSingleton<IInvoiceGateway, SimulatedInvoiceGateway>();
foreach (var t in new[] { typeof(Unit), typeof(WorkOrders), typeof(Quotes), typeof(Acceptance), typeof(Billing), typeof(Captures), typeof(ExtractionProcessor), typeof(MediaStore), typeof(SyncService), typeof(PaperBuilder) }) b.Services.AddScoped(t);
b.Services.AddSingleton<IAudioConverter>(_ => new FfmpegConverter(cfg["Ai:Ffmpeg"]));
b.Services.AddSingleton<ITranscriber>(s => cfg["Ai:Speech"] switch
{
    "fixture" => new FixtureTranscriber(),
    "whisper" => new WhisperTranscriber(LocalModel.Client(), cfg["Ai:WhisperUrl"] ?? "http://127.0.0.1:8080", s.GetRequiredService<IAudioConverter>()),
    _ => new NoTranscriber(),
});
b.Services.AddSingleton<IImageExtractor>(_ => cfg["Ai:Ocr"] == "fixture" ? new FixtureImageExtractor() : new NoImageExtractor());
b.Services.AddSingleton<IDraftExtractor>(_ => cfg["Ai:Draft"] == "ollama" ? new OllamaDraftExtractor(LocalModel.Client(), cfg["Ai:OllamaUrl"] ?? "http://127.0.0.1:11434", cfg["Ai:OllamaModel"] ?? "qwen2.5:1.5b") : new RuleDraftExtractor());
if (cfg.GetValue("Worker:Enabled", true) && command == null) b.Services.AddHostedService<Worker>();

var app = b.Build();

if (command != null)
{
    await using var s = app.Services.CreateAsyncScope();
    var db = s.ServiceProvider.GetRequiredService<AppDb>();
    await db.Database.MigrateAsync();
    if (command == "seed")
    {
        var pw = Environment.GetEnvironmentVariable("FSVN_DEMO_PASSWORD");
        if (string.IsNullOrEmpty(pw) || pw.Length < 12) throw new InvalidOperationException("Đặt FSVN_DEMO_PASSWORD dài từ 12 ký tự trước khi seed.");
        await Seed.Run(db, pw);
    }
    Console.WriteLine($"{command}: xong");
    return;
}

app.Use((http, next) =>
{
    var h = http.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h["Referrer-Policy"] = "no-referrer";
    h["Permissions-Policy"] = "camera=(self), microphone=(self), geolocation=(), payment=()";
    h["Cross-Origin-Opener-Policy"] = "same-origin";
    h.ContentSecurityPolicy = "default-src 'self'; img-src 'self' blob: data:; media-src 'self' blob:; style-src 'self' 'unsafe-inline'; font-src 'self'; connect-src 'self'; worker-src 'self'; frame-src 'self' blob:; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'self'";
    return next(http);
});
if (secure) app.UseHsts();
app.Use(Problems.Middleware);

var web = Path.GetFullPath(cfg["Web:Root"] ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot"));
if (Directory.Exists(web))
{
    var files = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(web);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = files,
        OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = c.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache",
    });
    app.UseRouting();
    app.MapFallback(async c =>
    {
        c.Response.Headers.CacheControl = "no-cache"; c.Response.ContentType = "text/html; charset=utf-8";
        await c.Response.SendFileAsync(Path.Combine(web, "index.html"));
    });
}
else app.UseRouting();
app.UseAuthentication();
app.Use(Auth.Middleware);
app.UseRateLimiter();
app.UseAuthorization();
app.MapApi();
app.Run();

public partial class Program { }
