using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Identity;

namespace PanelForge.DemoSeed;

/// <summary>
/// Độc giả demo không mật khẩu (không đăng nhập được) cho lượt đọc, đánh giá, Ví. Ngày tạo rải 8 tuần để biểu đồ
/// tăng trưởng người dùng của Admin có số. --login-accounts thêm tài khoản theo vai (email như DevUserSeeder) còn thiếu,
/// mật khẩu lấy từ biến môi trường DEMO_LOGIN_PASSWORD (Kiên chốt mật khẩu 2026-12-12; không ghi vào mã nguồn).
/// Tài khoản đã có theo email thì giữ nguyên, kể cả mật khẩu.
/// </summary>
public static class Accounts
{
    private static readonly string[] ReaderNames =
    [
        "Nguyễn Minh Anh", "Trần Gia Bảo", "Lê Thu Hà", "Phạm Quốc Huy", "Hoàng Ngọc Lan", "Vũ Đức Minh",
        "Đặng Khánh Linh", "Bùi Tuấn Kiệt", "Đỗ Phương Thảo", "Hồ Nhật Nam", "Ngô Bảo Ngọc", "Dương Thành Long",
        "Lý Mai Chi", "Võ Hoàng Phúc", "Trịnh Hải Yến", "Phan Anh Tú", "Đinh Quỳnh Như", "Tạ Minh Khoa",
        "Lương Thanh Tâm", "Mai Xuân Trường", "Cao Bích Ngân", "Châu Gia Huy", "Tống Diệu Linh", "Kiều Văn Đạt",
        "La Thùy Dung", "Quách Bảo Châu", "Âu Minh Nhật", "Thái Hồng Nhung", "Lâm Đăng Khoa", "Triệu Vy An",
    ];

    private static readonly (Guid Id, string Email, string Name, bool CanCreateStudio)[] LoginAccounts =
    [
        (Guid.Parse("33333333-3333-3333-3333-333333333333"), "producer@panelforge.com", "Alex Producer", true),
        (Guid.Parse("44444444-4444-4444-4444-444444444444"), "writer@panelforge.com", "Brian Writer", false),
        (Guid.Parse("55555555-5555-5555-5555-555555555555"), "artist@panelforge.com", "Chloe Artist", false),
        (Guid.Parse("66666666-6666-6666-6666-666666666666"), "letterer@panelforge.com", "David Letterer", false),
        (Guid.Parse("77777777-7777-7777-7777-777777777777"), "editor@panelforge.com", "Emma Editor", false),
        (DemoIds.LoginReader, "reader@panelforge.com", "Frank Reader", false),
        (Guid.Parse("99999999-9999-9999-9999-999999999999"), "publisher@panelforge.com", "Grace Publisher", false),
    ];

    public static async Task RunAsync(SeedContext ctx)
    {
        var db = ctx.Db;
        var readerIds = Enumerable.Range(1, DemoIds.ReaderCount).Select(DemoIds.Reader).ToList();
        var existing = await db.Users.Where(u => readerIds.Contains(u.Id)).Select(u => u.Id).ToListAsync();
        var missing = Enumerable.Range(1, DemoIds.ReaderCount).Where(n => !existing.Contains(DemoIds.Reader(n))).ToList();

        var logins = new List<(Guid Id, string Email, string Name, bool CanCreateStudio)>();
        if (ctx.Options.LoginAccounts)
        {
            var emails = LoginAccounts.Select(a => a.Email).ToList();
            var taken = await db.Users.Where(u => emails.Contains(u.Email) || LoginAccounts.Select(a => a.Id).Contains(u.Id))
                .Select(u => new { u.Id, u.Email }).ToListAsync();
            logins = LoginAccounts.Where(a => !taken.Any(t => t.Email == a.Email || t.Id == a.Id)).ToList();
        }

        ctx.Log($"[Tài khoản] độc giả demo cần tạo: {missing.Count}/{DemoIds.ReaderCount}; tài khoản theo vai cần tạo: " +
                (logins.Count == 0 ? "0" : string.Join(", ", logins.Select(l => l.Email))));
        if (!ctx.Options.Apply || (missing.Count == 0 && logins.Count == 0)) return;

        foreach (var n in missing)
        {
            var user = User.Create(DemoIds.ReaderEmail(n), ReaderNames[n - 1]);
            SetId(user, DemoIds.Reader(n));
            user.ConfirmEmail();
            db.Users.Add(user);
        }

        if (logins.Count > 0)
        {
            var password = Environment.GetEnvironmentVariable("DEMO_LOGIN_PASSWORD");
            if (string.IsNullOrWhiteSpace(password))
                throw new InvalidOperationException("Thiếu biến môi trường DEMO_LOGIN_PASSWORD cho tài khoản đăng nhập demo.");
            var hash = ctx.Services.GetRequiredService<IPasswordHasher>().HashPassword(password);
            foreach (var a in logins)
            {
                var user = User.Create(a.Email, a.Name, hash);
                SetId(user, a.Id);
                user.ConfirmEmail();
                if (a.CanCreateStudio) user.GrantStudioCreation();
                db.Users.Add(user);
            }
        }
        await db.SaveChangesAsync();

        // Ngày tạo trước mọi hoạt động demo của người đó (Readership chỉ chọn người đã có tài khoản tại thời điểm đọc).
        foreach (var n in missing)
            await ctx.SetTimesAsync<User>(DemoIds.Reader(n), ReaderCreatedAt(ctx, n));
        if (logins.Any(l => l.Id == DemoIds.LoginReader))
            await ctx.SetTimesAsync<User>(DemoIds.LoginReader, ctx.Now.AddDays(-ctx.Options.Days - 2));
    }

    /// <summary>Độc giả 1 tạo sớm nhất (trước cửa sổ seed), độc giả cuối trong tuần trước.</summary>
    public static DateTime ReaderCreatedAt(SeedContext ctx, int n)
    {
        var span = ctx.Options.Days + 2 - 7;
        return ctx.Now.Date.AddDays(-(ctx.Options.Days + 2) + span * (n - 1) / (double)(DemoIds.ReaderCount - 1))
            .AddHours(2 + SeedContext.Rng($"reader-created-{n}").Next(0, 12));
    }

    private static void SetId(BaseEntity entity, Guid id) =>
        typeof(BaseEntity).GetProperty(nameof(BaseEntity.Id))!.SetValue(entity, id);
}
