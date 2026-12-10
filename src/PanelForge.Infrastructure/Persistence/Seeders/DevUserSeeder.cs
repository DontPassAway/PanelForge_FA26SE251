using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Seeders;

/// <summary>
/// Seed tài khoản dùng chung cho team khi chạy local (CHỈ gọi ở môi trường Development hoặc Seed:Demo=true).
/// Idempotent theo email: tài khoản đã tồn tại thì bỏ qua, không ghi đè.
/// Tài khoản thường dùng <see cref="DefaultPassword"/>; tài khoản Admin chỉ được seed khi truyền <c>adminPassword</c> từ cấu hình/biến môi trường.
/// </summary>
public static class DevUserSeeder
{
    public const string DefaultPassword = "Bnt123#";

    /// <summary>Admin demo bật sẵn 2FA; ở bản test nhận mã cố định <see cref="DemoTwoFactorCode"/> (xem OtpNetTotpService).</summary>
    public const string DemoAdminEmail = "phamthanhdanh1207@gmail.com";
    public const string DemoTwoFactorSecret = "PANELFORGEDEMOADMIN2FASECRET2345";
    public const string DemoTwoFactorCode = "123456";

    private sealed record SeedUser(
        Guid Id,
        string Email,
        string FullName,
        string? PhoneNumber,
        SystemRole Role = SystemRole.User,
        bool CanCreateStudio = false,
        string? FirebaseUid = null,
        string? AvatarUrl = null);

    private static readonly SeedUser[] Users =
    [
        new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "admin@panelforge.com", "System Administrator", "0900000001", SystemRole.Admin),
        new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "moderator@panelforge.com", "System Moderator", "0900000002"),
        new(Guid.Parse("33333333-3333-3333-3333-333333333333"), "producer@panelforge.com", "Alex Producer", "0900000003", CanCreateStudio: true),
        new(Guid.Parse("44444444-4444-4444-4444-444444444444"), "writer@panelforge.com", "Brian Writer", "0900000004"),
        new(Guid.Parse("55555555-5555-5555-5555-555555555555"), "artist@panelforge.com", "Chloe Artist", "0900000005"),
        new(Guid.Parse("66666666-6666-6666-6666-666666666666"), "letterer@panelforge.com", "David Letterer", "0900000006"),
        new(Guid.Parse("77777777-7777-7777-7777-777777777777"), "editor@panelforge.com", "Emma Editor", "0900000007"),
        new(Guid.Parse("88888888-8888-8888-8888-888888888888"), "reader@panelforge.com", "Frank Reader", "0900000008"),
        new(Guid.Parse("99999999-9999-9999-9999-999999999999"), "publisher@panelforge.com", "Grace Publisher", "0900000009"),
        new(Guid.Parse("78780b6e-314f-4cdd-b813-2cbf24da0697"), "nguyentotrungkien.game@gmail.com", "Nguyen To Trung Kien", "0974867471"),
        new(Guid.Parse("aaaaaaaa-1207-4d4e-9a1b-000000000001"), DemoAdminEmail, "Pham Thanh Danh", null, SystemRole.Admin),
    ];

    public static async Task SeedAsync(
        PanelForgeDbContext dbContext,
        IPasswordHasher passwordHasher,
        string? adminPassword = null,
        CancellationToken ct = default)
    {
        await SeedUsersAsync(dbContext, passwordHasher, adminPassword, ct);
        if (!string.IsNullOrWhiteSpace(adminPassword))
            await EnsureDemoAdminAsync(dbContext, passwordHasher, adminPassword, ct);
    }

    /// <summary>
    /// Tài khoản có thể đã tồn tại với mật khẩu riêng: mỗi lần khởi động vẫn đưa về Admin, 2FA demo và mật khẩu
    /// <c>adminPassword</c> (Seed:AdminPassword) để đăng nhập được trên bản test.
    /// </summary>
    private static async Task EnsureDemoAdminAsync(PanelForgeDbContext dbContext, IPasswordHasher passwordHasher, string adminPassword, CancellationToken ct)
    {
        var admin = await dbContext.Users.FirstOrDefaultAsync(u => u.Email == DemoAdminEmail, ct);
        if (admin is null) return;
        var passwordOk = admin.PasswordHash is not null && passwordHasher.VerifyPassword(adminPassword, admin.PasswordHash);
        if (passwordOk && admin.IsEmailConfirmed && admin.Role == SystemRole.Admin && admin.TwoFactorEnabled
            && admin.TwoFactorSecret == DemoTwoFactorSecret) return;

        if (!passwordOk) admin.ResetPassword(passwordHasher.HashPassword(adminPassword));
        if (!admin.IsEmailConfirmed) admin.ConfirmEmail();

        admin.AssignSystemRole(SystemRole.Admin);
        if (admin.TwoFactorSecret != DemoTwoFactorSecret) admin.SetTwoFactorSecret(DemoTwoFactorSecret);
        admin.EnableTwoFactor();
        await dbContext.SaveChangesAsync(ct);
    }

    private static async Task SeedUsersAsync(PanelForgeDbContext dbContext, IPasswordHasher passwordHasher, string? adminPassword, CancellationToken ct)
    {
        var existingEmails = await dbContext.Users.Select(u => u.Email).ToListAsync(ct);
        var hasAdminPassword = !string.IsNullOrWhiteSpace(adminPassword);
        var missing = Users
            .Where(s => !existingEmails.Contains(s.Email) && (s.Role != SystemRole.Admin || hasAdminPassword))
            .ToList();
        if (missing.Count == 0) return;

        var defaultPasswordHash = passwordHasher.HashPassword(DefaultPassword);
        var adminPasswordHash = hasAdminPassword ? passwordHasher.HashPassword(adminPassword!) : null;

        foreach (var s in missing)
        {
            var passwordHash = s.Role == SystemRole.Admin ? adminPasswordHash! : defaultPasswordHash;
            var user = User.Create(s.Email, s.FullName, passwordHash, s.FirebaseUid, s.PhoneNumber, s.AvatarUrl, s.Role);
            // Giữ Id cố định để dữ liệu test/Postman của team dùng chung được.
            typeof(BaseEntity).GetProperty(nameof(BaseEntity.Id))!.SetValue(user, s.Id);
            user.ConfirmEmail();
            if (s.CanCreateStudio) user.GrantStudioCreation();
            dbContext.Users.Add(user);
        }

        await dbContext.SaveChangesAsync(ct);
    }
}
