using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FieldService.Api.Domain;
using FieldService.Api.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

[assembly: CollectionBehavior(DisableTestParallelization = false)]

namespace FieldService.Tests;

/// <summary>
/// Mỗi lớp test có một cơ sở dữ liệu PostgreSQL riêng, nên các lớp chạy song song mà không ảnh hưởng nhau.
/// FSVN_TEST_PG là chuỗi kết nối tới một máy chủ PostgreSQL dành cho kiểm thử.
/// </summary>
public sealed class Server : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string Password = "mat-khau-chi-dung-trong-test";
    private readonly string _name = "fsvn_test_" + Guid.NewGuid().ToString("N");
    private readonly string _home = Path.Combine(Path.GetTempPath(), "fsvn-test-" + Guid.NewGuid().ToString("N"));
    private string _admin = "";
    public string Home => _home;
    public string Connection { get; private set; } = "";

    public async Task InitializeAsync()
    {
        _admin = Environment.GetEnvironmentVariable("FSVN_TEST_PG") ?? throw new InvalidOperationException("Đặt FSVN_TEST_PG hoặc chạy scripts/check.");
        await using (var c = new NpgsqlConnection(_admin)) { await c.OpenAsync(); await using var q = new NpgsqlCommand($"create database {_name}", c); await q.ExecuteNonQueryAsync(); }
        Connection = new NpgsqlConnectionStringBuilder(_admin) { Database = _name, MaxPoolSize = 20 }.ConnectionString;
        Directory.CreateDirectory(_home);
        await With(async db => { await db.Database.MigrateAsync(); await Seed.Run(db, Password); await Seed.Run(db, Password); return 0; });
    }

    protected override void ConfigureWebHost(IWebHostBuilder b)
    {
        b.UseSetting("environment", "Development");
        foreach (var (k, v) in new[] { ("ConnectionStrings:Main", Connection), ("Storage:Home", _home), ("Web:Root", Path.Combine(_home, "none")), ("Ai:Speech", "fixture"), ("Ai:Ocr", "fixture"), ("Worker:Enabled", "false"), ("RateLimit:login", "1000"), ("RateLimit:media", "1000"), ("RateLimit:heavy", "1000") })
            b.UseSetting(k, v);
    }

    public async Task<T> With<T>(Func<AppDb, Task<T>> f)
    {
        await using var s = Services.CreateAsyncScope();
        return await f(s.ServiceProvider.GetRequiredService<AppDb>());
    }

    public async Task Work()
    {
        while (true) { await using var s = Services.CreateAsyncScope(); if (!await s.ServiceProvider.GetRequiredService<Api.Intake.ExtractionProcessor>().ProcessNext(default)) return; }
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using (var c = new NpgsqlConnection(_admin)) { await c.OpenAsync(); await using var q = new NpgsqlCommand($"drop database if exists {_name} with (force)", c); await q.ExecuteNonQueryAsync(); }
        Directory.Delete(_home, true);
    }

    public async Task<Client> Login(string login)
    {
        var c = new Client(CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }));
        await c.Login(login, Password);
        return c;
    }
}

public sealed class Client
{
    public static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    public HttpClient Http { get; }
    public Guid Device { get; } = Guid.NewGuid();
    public Client(HttpClient http) => Http = http;

    public async Task Login(string login, string password)
    {
        var r = await Http.PostAsJsonAsync("/api/v1/auth/login", new { login, password });
        r.EnsureSuccessStatusCode();
        var me = await Http.GetFromJsonAsync<JsonElement>("/api/v1/me");
        Http.DefaultRequestHeaders.Remove("X-CSRF-Token");
        Http.DefaultRequestHeaders.Add("X-CSRF-Token", me.GetProperty("csrf").GetString());
        (await Http.PostAsJsonAsync("/api/v1/devices", new { id = Device, name = "test" })).EnsureSuccessStatusCode();
    }

    public async Task<(HttpStatusCode Status, JsonElement Body)> Call(HttpMethod m, string url, object? body = null)
    {
        using var q = new HttpRequestMessage(m, "/api/v1" + url) { Content = body == null ? null : JsonContent.Create(body) };
        using var r = await Http.SendAsync(q);
        var text = await r.Content.ReadAsStringAsync();
        return (r.StatusCode, text.Length > 0 && text[0] is '{' or '[' ? JsonSerializer.Deserialize<JsonElement>(text) : default);
    }
    public Task<(HttpStatusCode Status, JsonElement Body)> Get(string url) => Call(HttpMethod.Get, url);
    public Task<(HttpStatusCode Status, JsonElement Body)> Post(string url, object? body = null) => Call(HttpMethod.Post, url, body ?? new { });
    public async Task<JsonElement> Ok(string url, object body)
    {
        var (s, b) = await Post(url, body);
        Assert.True((int)s < 300, $"{url}: {s} {b}");
        return b;
    }

    public static object Op(string type, Guid wo, object payload, int? baseVersion = null, Guid? opId = null, DateTimeOffset? at = null, params Guid[] dependsOn)
        => new { opId = opId ?? Guid.NewGuid(), entityId = wo, baseVersion, type, capturedAt = at ?? DateTimeOffset.UtcNow, dependsOn, payload };

    public async Task<List<JsonElement>> Push(params object[] ops)
    {
        var (s, b) = await Post("/sync/push", new { deviceId = Device, ops });
        Assert.Equal(HttpStatusCode.OK, s);
        return b.GetProperty("results").EnumerateArray().ToList();
    }
    public async Task Applied(params object[] ops)
    {
        foreach (var r in await Push(ops)) Assert.True(r.GetProperty("status").GetString() == "applied", r.ToString());
    }

    public async Task<(HttpStatusCode, JsonElement)> Upload(Guid wo, byte[] bytes, string kind = "photo", string mime = "image/png", Guid? id = null, Guid? consent = null, bool inReport = true, string? sha = null, string caption = "Tem máy")
    {
        var mid = id ?? Guid.NewGuid();
        var (s, b) = await Post("/media/init", new { id = mid, workOrderId = wo, kind, mime, size = bytes.LongLength, sha256 = sha ?? Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), caption, inReport, consentId = consent, capturedAt = DateTimeOffset.UtcNow });
        if (s != HttpStatusCode.OK) return (s, b);
        using var c = new ByteArrayContent(bytes); c.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var r = await Http.PutAsync($"/api/v1/media/{mid}/content", c);
        if (!r.IsSuccessStatusCode) return (r.StatusCode, default);
        return await Post($"/media/{mid}/complete");
    }
}

public static class Demo
{
    public static readonly Guid Customer = Seed.G("cust-a"), Site = Seed.G("site-a"), F01 = Seed.G("asset-f01"), V01 = Seed.G("asset-v01"), Tech1 = Seed.G("user-ky.thuat1"), Tech2 = Seed.G("user-ky.thuat2");
    private static int _slot;

    /// <summary>Mỗi lần gọi lấy một khung giờ khác nhau để không tự gây trùng lịch.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) Slot() { var s = new DateTimeOffset(2027, 1, 4, 1, 0, 0, TimeSpan.Zero).AddHours(3 * Interlocked.Increment(ref _slot)); return (s, s.AddHours(2)); }

    public static object NewOrder(Guid id, string coverage = "Billable", string kind = "Repair", Guid? asset = null, DateTimeOffset? start = null, DateTimeOffset? end = null)
        => new { id, customerId = Customer, siteId = Site, assetId = asset ?? F01, contractId = (Guid?)null, title = "Máy số 1 báo lỗi và rung", description = "Khách gọi điện", priority = "high", sourceRef = "Điện thoại", serviceKind = kind, coverage, scheduledStart = start, scheduledEnd = end };

    public static async Task<Guid> Assigned(Client dispatcher, Guid? tech = null, string coverage = "Billable", string kind = "Repair")
    {
        var id = Guid.NewGuid(); var (s, e) = Slot();
        await dispatcher.Ok("/work-orders", NewOrder(id, coverage, kind, null, s, e));
        await dispatcher.Ok($"/work-orders/{id}/assign", new { baseVersion = 1, userId = tech ?? Tech1, overrideReason = tech == null ? null : "test" });
        return id;
    }

    public static object[] Checklist(Guid wo) => new[]
    {
        Client.Op("checklist.set", wo, new { workOrderId = wo, itemKey = "an-toan-dien", state = "ok", value = (string?)null, note = (string?)null }, 0),
        Client.Op("checklist.set", wo, new { workOrderId = wo, itemKey = "loc-gio", state = "ok", value = (string?)null, note = (string?)null }, 0),
        Client.Op("checklist.set", wo, new { workOrderId = wo, itemKey = "dan-nong", state = "issue", value = (string?)null, note = "Bám bụi" }, 0),
        Client.Op("checklist.set", wo, new { workOrderId = wo, itemKey = "dong-dien", state = "ok", value = "12.50", note = (string?)null }, 0),
        Client.Op("checklist.set", wo, new { workOrderId = wo, itemKey = "nhiet-gio-ra", state = "ok", value = "9.4", note = (string?)null }, 0),
    };

    public static async Task Complete(Client tech, Guid wo, DateTimeOffset? at = null)
    {
        await tech.Applied(Client.Op("wo.start", wo, new { workOrderId = wo, visitId = Guid.NewGuid() }, 2, at: (at ?? DateTimeOffset.UtcNow).AddMinutes(-30)));
        await tech.Applied(Checklist(wo));
        await tech.Applied(Client.Op("wo.complete", wo, new { workOrderId = wo, summary = "Đã vệ sinh dàn nóng, thay đệm chống rung." }, 3, at: at));
    }

    /// <summary>Nội dung chốt do máy chủ dựng, dùng để lấy mã băm đúng trong test API.</summary>
    public static async Task<string> Hash(Server s, Guid wo, string? reservations = null)
    {
        await using var scope = s.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        return Canonical.Hash(await scope.ServiceProvider.GetRequiredService<Acceptance>().BuildContent(await db.WorkOrders.SingleAsync(x => x.Id == wo), reservations));
    }

    public static object Accept(Guid wo, string hash, string decision = "accept", string? signature = "M10 10 L200 200 L300 50", string? reason = null, string method = "drawn-on-technician-device", string? reservations = null, Guid? snapshot = null)
        => new { confirmationId = Guid.NewGuid(), snapshotId = snapshot ?? Guid.NewGuid(), workOrderId = wo, contentHash = hash, reservations, decision, signerName = "Ông Nguyễn Khách", signerRole = "Quản lý kho", statement = "Tôi đã xem nội dung và đồng ý xác nhận dịch vụ.", reason, method, signaturePath = signature };

    public static object Quote(Guid id, decimal discount = 0, decimal? tax = 8) => new
    {
        id, validUntil = "2027-12-31", discountAmount = discount, paymentTerms = "Chuyển khoản trong 7 ngày", warrantyTerms = "3 tháng",
        lines = new[]
        {
            new { kind = "material", sku = (string?)"CAO-SU-CR", description = "Đệm cao su chống rung", unit = "bộ", quantity = 1m, unitPrice = 120000m, discountPercent = 0m, taxRate = tax },
            new { kind = "labor", sku = (string?)null, description = "Công kỹ thuật tại chỗ", unit = "giờ", quantity = 1.5m, unitPrice = 250000m, discountPercent = 10m, taxRate = tax },
        },
    };
}

public static class Pics
{
    public static byte[] Png() => Api.Papers.SignaturePng.Render("M10 10 L900 300 L20 380");
}
