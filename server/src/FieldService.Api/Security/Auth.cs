using System.Security.Claims;
using System.Security.Cryptography;
using FieldService.Api.Domain;
using FieldService.Api.Storage;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FieldService.Api.Security;

public static class Auth
{
    public const string CsrfHeader = "X-CSRF-Token";
    private const string TenantClaim = "tid", CsrfClaim = "csrf", StampClaim = "stamp";
    private static readonly PasswordHasher<User> Hasher = new();
    private static readonly string DummyHash = Hasher.HashPassword(new User(), Guid.NewGuid().ToString());

    public static string Hash(User u, string password) => Hasher.HashPassword(u, password);
    private static string Stamp(User u) => Canonical.Hash(u.PasswordHash)[..16];

    public sealed record LoginInput(string Login, string Password);

    public static void AddFieldAuth(this IServiceCollection s, bool secureOnly)
    {
        s.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.Name = secureOnly ? "__Host-fsvn" : "fsvn";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = secureOnly ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = TimeSpan.FromHours(12);
            o.SlidingExpiration = true;
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
        });
        s.AddAuthorization();
    }

    public static async Task<IResult> Login(LoginInput input, AppDb db, HttpContext http)
    {
        var login = (input.Login ?? "").Trim().ToLowerInvariant();
        var user = await db.Users.SingleOrDefaultAsync(x => x.Login == login);
        // Luôn băm để thời gian trả lời không lộ tài khoản có tồn tại.
        var ok = Hasher.VerifyHashedPassword(user ?? new User(), user?.PasswordHash ?? DummyHash, input.Password ?? "") != PasswordVerificationResult.Failed;
        var member = user == null ? null : await db.Memberships.Where(x => x.UserId == user.Id && x.Active).OrderBy(x => x.TenantId).FirstOrDefaultAsync();
        if (!ok || member == null) return Problems.Result(http, 401, "bad_credentials", "Tên đăng nhập hoặc mật khẩu không đúng.");
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user!.Id.ToString()), new Claim(TenantClaim, member.TenantId.ToString()),
            new Claim(CsrfClaim, Convert.ToHexString(RandomNumberGenerator.GetBytes(24))), new Claim(StampClaim, Stamp(user)),
        };
        await http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
        return Results.NoContent();
    }

    public static string? CsrfOf(HttpContext http) => http.User.FindFirstValue(CsrfClaim);

    /// <summary>Vai trò và tenant đọc lại từ cơ sở dữ liệu ở mỗi yêu cầu, nên thu hồi quyền có hiệu lực ngay khi máy có mạng.</summary>
    public static async Task Middleware(HttpContext http, RequestDelegate next)
    {
        if (http.Request.Path.StartsWithSegments("/api"))
        {
            http.Response.Headers.CacheControl = "no-store";
            var unsafeMethod = !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method));
            if (unsafeMethod)
            {
                var origin = http.Request.Headers.Origin.ToString();
                if (origin.Length > 0 && !string.Equals(origin, $"{http.Request.Scheme}://{http.Request.Host}", StringComparison.OrdinalIgnoreCase)
                    && !http.RequestServices.GetRequiredService<IConfiguration>().GetSection("AllowedOrigins").Get<string[]>().OrEmpty().Contains(origin))
                { await Problems.Result(http, 403, "bad_origin", "Nguồn gửi yêu cầu không được phép.").ExecuteAsync(http); return; }
            }
            if (http.User.Identity?.IsAuthenticated == true)
            {
                var db = http.RequestServices.GetRequiredService<AppDb>();
                var uid = Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
                var tid = Guid.Parse(http.User.FindFirstValue(TenantClaim)!);
                var m = await db.Memberships.AsNoTracking().Include(x => x.User).SingleOrDefaultAsync(x => x.TenantId == tid && x.UserId == uid && x.Active);
                if (m == null || Stamp(m.User) != http.User.FindFirstValue(StampClaim))
                { await http.SignOutAsync(); await Problems.Result(http, 401, "session_revoked", "Phiên làm việc không còn hiệu lực.").ExecuteAsync(http); return; }
                if (unsafeMethod)
                {
                    var sent = System.Text.Encoding.ASCII.GetBytes(http.Request.Headers[CsrfHeader].ToString());
                    var want = System.Text.Encoding.ASCII.GetBytes(CsrfOf(http) ?? "-");
                    if (!CryptographicOperations.FixedTimeEquals(sent, want))
                    { await Problems.Result(http, 403, "bad_csrf", "Phiên gửi yêu cầu không hợp lệ. Hãy tải lại trang.").ExecuteAsync(http); return; }
                }
                http.Items[nameof(Actor)] = new Actor(tid, uid, m.Role, m.User.Name);
            }
        }
        await next(http);
    }

    public static Actor Actor(this HttpContext http) => http.Items[nameof(Domain.Actor)] as Actor ?? throw new DomainException(401, "unauthenticated", "Cần đăng nhập.");
    private static string[] OrEmpty(this string[]? a) => a ?? Array.Empty<string>();
}

public static class Problems
{
    public static IResult Result(HttpContext http, int status, string code, string message, object? extra = null)
        => Results.Problem(statusCode: status, title: message, type: "urn:fsvn:" + code, extensions: new Dictionary<string, object?> { ["code"] = code, ["requestId"] = http.TraceIdentifier, ["detail"] = extra });

    public static async Task Middleware(HttpContext http, RequestDelegate next)
    {
        try { await next(http); }
        catch (DomainException e) when (!http.Response.HasStarted) { await Result(http, e.Status, e.Code, e.Message, e.Extra).ExecuteAsync(http); }
        catch (BadHttpRequestException e) when (!http.Response.HasStarted) { await Result(http, e.StatusCode, "bad_request", "Dữ liệu gửi lên không đúng định dạng.").ExecuteAsync(http); }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { }
        catch (Exception e) when (!http.Response.HasStarted)
        {
            // Chỉ ghi loại lỗi và mã yêu cầu; nội dung nghiệp vụ không vào log.
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Unhandled").LogError("Lỗi {Type} tại {Path}, yêu cầu {RequestId}\n{Stack}", e.GetType().FullName, http.Request.Path, http.TraceIdentifier, e.StackTrace);
            await Result(http, 500, "server_error", "Máy chủ gặp lỗi. Dữ liệu trên máy của bạn vẫn được giữ.").ExecuteAsync(http);
        }
    }
}
