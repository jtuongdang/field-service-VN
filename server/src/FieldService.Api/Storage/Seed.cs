using System.Text.Json;
using FieldService.Api.Domain;
using FieldService.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace FieldService.Api.Storage;

/// <summary>Dữ liệu giả cho môi trường demo và kiểm thử. Chạy lại không tạo bản ghi trùng.</summary>
public static class Seed
{
    public static Guid G(string key) => new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("fsvn-seed:" + key)).AsSpan(0, 16));

    public static async Task Run(AppDb db, string password)
    {
        await Tenant(db, password, "a", "Công ty Dịch vụ Lạnh Minh Họa", "12 Đường Số 1, TP. Hồ Chí Minh", new[]
        {
            ("chu.doi", "Lê Thị Chủ Đội", Role.Owner), ("dieu.phoi", "Trần Văn Điều Phối", Role.Dispatcher), ("giam.sat", "Phạm Thị Giám Sát", Role.Supervisor),
            ("ke.toan", "Đỗ Thị Kế Toán", Role.Accountant), ("ky.thuat1", "Nguyễn Văn Kỹ Thuật", Role.Technician), ("ky.thuat2", "Hoàng Văn Thợ Máy", Role.Technician),
        });
        await Tenant(db, password, "b", "Đội Bảo Trì Ví Dụ B", "34 Đường Số 2, Hà Nội", new[] { ("b.dieu.phoi", "Vũ Thị Điều Phối B", Role.Dispatcher), ("b.ky.thuat", "Bùi Văn Kỹ Thuật B", Role.Technician) });
    }

    private static async Task Tenant(AppDb db, string password, string k, string name, string address, (string Login, string Name, Role Role)[] people)
    {
        var tid = G("tenant-" + k);
        if (!await db.Tenants.AnyAsync(x => x.Id == tid)) db.Tenants.Add(new Tenant { Id = tid, Name = name, Address = address, TaxCode = null, Phone = "0900 000 000" });
        await db.SaveChangesAsync();
        foreach (var p in people)
        {
            var uid = G("user-" + p.Login);
            if (await db.Users.AnyAsync(x => x.Id == uid)) continue;
            var u = new User { Id = uid, Login = p.Login, Name = p.Name };
            u.PasswordHash = Auth.Hash(u, password);
            db.Users.Add(u);
            db.Memberships.Add(new Membership { TenantId = tid, UserId = uid, Role = p.Role, Skills = p.Role == Role.Technician ? "hvac" : null, RefrigerantCertificate = p.Login is "ky.thuat1" or "b.ky.thuat" ? "CC-DEMO-001 (dữ liệu giả)" : null });
        }
        await db.SaveChangesAsync();
        if (await db.Customers.AnyAsync(x => x.TenantId == tid)) return;

        var cust = new Customer { TenantId = tid, Id = G("cust-" + k), Name = k == "a" ? "Kho Lạnh Minh họa" : "Siêu thị Ví dụ B", Phone = "0900 111 222", BillingAddress = "KCN Ví Dụ, Lô 5" };
        var site = new Site { TenantId = tid, Id = G("site-" + k), CustomerId = cust.Id, Name = "Kho A", Address = "KCN Ví Dụ, Lô 5", AccessNote = "Đăng ký tại cổng bảo vệ, mang giày bảo hộ." };
        db.Add(cust); db.Add(site);
        db.Add(new Contract { TenantId = tid, Id = G("contract-" + k), CustomerId = cust.Id, Code = "HD-DEMO-01", StartsOn = new DateOnly(2026, 1, 1), EndsOn = new DateOnly(2027, 12, 31), Scope = "Bảo trì định kỳ điều hòa kho" });
        if (k == "a")
        {
            var c2 = new Customer { TenantId = tid, Id = G("cust-a2"), Name = "Văn phòng Thử Nghiệm", Phone = "0900 333 444" };
            var s2 = new Site { TenantId = tid, Id = G("site-a2"), CustomerId = c2.Id, Name = "Tầng 3", Address = "56 Đường Số 3, TP. Hồ Chí Minh" };
            db.Add(c2); db.Add(s2);
            db.Add(new Asset { TenantId = tid, Id = G("asset-f01"), SiteId = site.Id, Code = "HVAC-F01", QrToken = "FSVN-DEMO-F01", Name = "Điều hòa kho A, máy số 1", Model = "DEMO-48R32", Refrigerant = "R32", CoolingKw = 14 });
            db.Add(new Asset { TenantId = tid, Id = G("asset-f02"), SiteId = site.Id, Code = "HVAC-F02", QrToken = "FSVN-DEMO-F02", Name = "Điều hòa kho A, máy số 2", Model = "DEMO-48R32", Serial = "DM2026002", Refrigerant = "R32", CoolingKw = 14 });
            db.Add(new Asset { TenantId = tid, Id = G("asset-v01"), SiteId = s2.Id, Code = "HVAC-V01", QrToken = "FSVN-DEMO-V01", Name = "Quạt thông gió tầng 3", Model = "DEMO-FAN" });
        }
        else db.Add(new Asset { TenantId = tid, Id = G("asset-b01"), SiteId = site.Id, Code = "HVAC-F01", QrToken = "FSVN-DEMO-B01", Name = "Điều hòa siêu thị", Model = "DEMO-24", Refrigerant = "R410A" });

        var items = new List<ChecklistItem>
        {
            new("an-toan-dien", "An toàn", "Đã cắt nguồn và treo biển trước khi mở máy", "check", null, true, null, null),
            new("loc-gio", "Dàn lạnh", "Lưới lọc và mặt nạ sạch", "check", null, true, null, null),
            new("nuoc-ngung", "Dàn lạnh", "Khay và ống nước ngưng thoát tốt", "check", null, false, null, null),
            new("dan-nong", "Dàn nóng", "Dàn trao đổi nhiệt và quạt không cản trở", "check", null, true, null, null),
            new("rung-on", "Dàn nóng", "Độ rung, tiếng ồn bất thường", "check", null, false, null, null),
            new("dong-dien", "Đo kiểm", "Dòng điện máy nén", "number", "A", true, 0, 500),
            new("nhiet-gio-ra", "Đo kiểm", "Nhiệt độ gió ra", "number", "°C", true, -40, 60),
            new("ap-suat", "Đo kiểm", "Áp suất gas phía hút", "number", "bar", false, 0, 60),
        };
        foreach (var kind in Enum.GetValues<ServiceKind>())
            db.Add(new ChecklistTemplate { TenantId = tid, Id = G($"tpl-{k}-{kind}"), Name = "Checklist HVAC cơ bản (mẫu demo)", Version = 1, ServiceKind = kind, ItemsJson = JsonSerializer.Serialize(items, Json.Web) });
        var price = new List<PriceItem>
        {
            new("CONG-KT", "labor", "Công kỹ thuật tại chỗ", "giờ", 250000, null), new("DI-CHUYEN", "labor", "Phí di chuyển nội thành", "lượt", 150000, null),
            new("TU-35UF", "material", "Tụ điện quạt 35 µF", "cái", 180000, null), new("CAO-SU-CR", "material", "Đệm cao su chống rung", "bộ", 120000, null),
            new("LOC-G4", "material", "Lọc gió G4 600x600", "tấm", 95000, null), new("ONG-NN21", "material", "Ống nước ngưng D21", "m", 25000, null),
        };
        db.Add(new PriceListVersion { TenantId = tid, Id = G("price-" + k), Name = "Bảng giá demo", Version = 1, EffectiveFrom = new DateOnly(2026, 7, 1), ItemsJson = JsonSerializer.Serialize(price, Json.Web) });
        await db.SaveChangesAsync();
    }
}
