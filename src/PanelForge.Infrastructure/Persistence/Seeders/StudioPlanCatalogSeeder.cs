using Microsoft.EntityFrameworkCore;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Seeders;

/// <summary>
/// Danh mục gói Studio mặc định (OPS-43, Kiên chốt 2026-12-08): bậc giá Miễn phí (1 Studio), 50.000đ (3 Studio), 100.000đ (5 Studio) cho gói mở Studio,
/// cùng ba gói mua thêm. Token trong gói dành cho AI kịch bản. Chỉ chèn gói còn thiếu theo Id cố định, nên gói Admin
/// đã sửa hoặc ẩn không bị ghi đè, gói cũ trong DB giữ nguyên để Admin tự ẩn. Người tạo là Admin seed, hoặc Admin
/// đầu tiên; chưa có Admin thì bỏ qua và chạy lại ở lần khởi động sau (changed_by_user_id có FK tới users).
/// </summary>
public static class StudioPlanCatalogSeeder
{
    private const long Gb = 1024L * 1024 * 1024;
    private static readonly Guid SeedAdminId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private sealed record SeedPlan(
        Guid Id, StudioPlanKind Kind, string Name, string Description, int PriceVnd, long StorageBytes, long AiTokens,
        int? MaxStudios, bool IsHighlighted, int SortOrder);

    private static readonly SeedPlan[] Plans =
    [
        new(Guid.Parse("5a3c0000-0000-4000-8000-000000000001"), StudioPlanKind.OpenStudio, "Miễn phí",
            "Mở 1 Studio để thử. Token dùng cho AI kịch bản.", 0, 1 * Gb, 200_000, 1, false, 10),
        new(Guid.Parse("5a3c0000-0000-4000-8000-000000000002"), StudioPlanKind.OpenStudio, "Cơ bản",
            "Mở tối đa 3 Studio. Token dùng cho AI kịch bản.", 50_000, 5 * Gb, 1_000_000, 3, true, 20),
        new(Guid.Parse("5a3c0000-0000-4000-8000-000000000003"), StudioPlanKind.OpenStudio, "Nâng cao",
            "Mở tối đa 5 Studio. Token dùng cho AI kịch bản.", 100_000, 15 * Gb, 3_000_000, 5, false, 30),
        new(Guid.Parse("5a3c0000-0000-4000-8000-000000000011"), StudioPlanKind.TopUp, "+1 triệu token",
            "Thêm token cho AI kịch bản vào kho.", 30_000, 0, 1_000_000, null, false, 10),
        new(Guid.Parse("5a3c0000-0000-4000-8000-000000000012"), StudioPlanKind.TopUp, "+5 GB",
            "Thêm dung lượng lưu trữ vào kho.", 20_000, 5 * Gb, 0, null, false, 20),
        new(Guid.Parse("5a3c0000-0000-4000-8000-000000000013"), StudioPlanKind.TopUp, "Combo",
            "3 GB dung lượng và 2 triệu token cho AI kịch bản.", 50_000, 3 * Gb, 2_000_000, null, true, 30),
    ];

    public static async Task<int> SeedAsync(PanelForgeDbContext db, CancellationToken ct = default)
    {
        var ids = Plans.Select(p => p.Id).ToList();
        var existing = await db.StudioPlans.IgnoreQueryFilters().Where(p => ids.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct);
        var missing = Plans.Where(p => !existing.Contains(p.Id)).ToList();
        if (missing.Count == 0) return 0;

        var adminId = await db.Users.Where(u => u.Id == SeedAdminId).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct)
                      ?? await db.Users.Where(u => u.Role == SystemRole.Admin).OrderBy(u => u.CreatedAt)
                          .Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (adminId is null) return 0;

        foreach (var s in missing)
        {
            var plan = StudioPlan.Create(s.Kind, s.Name, s.Description, s.PriceVnd, s.StorageBytes, s.AiTokens, s.MaxStudios,
                s.IsHighlighted, s.SortOrder, isActive: true, adminId.Value);
            typeof(BaseEntity).GetProperty(nameof(BaseEntity.Id))!.SetValue(plan, s.Id);
            db.StudioPlans.Add(plan);
        }
        await db.SaveChangesAsync(ct);
        return missing.Count;
    }
}
