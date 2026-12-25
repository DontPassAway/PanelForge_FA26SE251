using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Application.Features.StudioPlans.Commands.PurchaseStudioPlan;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.DemoSeed;

/// <summary>
/// Doanh thu gói Studio cho Admin (Doanh thu → Gói Studio, Kiên yêu cầu 2026-12-12): tài khoản "người sáng tác" demo
/// mở Studio bằng một gói mở Studio, rồi vài người mua thêm gói token/dung lượng ở các tháng sau, rải từ tháng 1 năm nay.
/// Mua qua PurchaseStudioPlanCommand bằng Ví, Ví được nạp đúng số cần ngay trước (mã PFDSD), nên số dư khớp sổ.
/// Chỉ dùng gói đang bán; người sáng tác đã có thì bỏ qua, nên chạy lại không thêm lượt mua.
/// </summary>
public static class StudioPlanSales
{
    public const int CreatorCount = 14;
    private const int CreatorKeyBase = 100;

    private static readonly string[] CreatorNames =
    [
        "Nguyễn Hữu Phong", "Trần Mỹ Duyên", "Lê Quang Vinh", "Phạm Thanh Hằng", "Hoàng Gia Khang", "Vũ Ngọc Trâm",
        "Đặng Minh Trí", "Bùi Hải Anh", "Đỗ Khánh Vy", "Hồ Tấn Lộc", "Ngô Thùy Linh", "Dương Quốc Bảo",
        "Lý Hạnh Nguyên", "Võ Thành Đạt",
    ];

    public static Guid Creator(int n) => Guid.Parse($"d5d00000-0000-4000-8000-{CreatorKeyBase + n:D12}");
    private static string CreatorEmail(int n) => $"creator{n:D2}@{DemoIds.EmailDomain}";

    private sealed record Buy(StudioPlan Plan, DateTime At);
    private sealed record CreatorPlan(int N, DateTime CreatedAt, List<Buy> Buys);

    public static async Task RunAsync(SeedContext ctx)
    {
        var plans = await ctx.Db.StudioPlans.AsNoTracking().Where(p => p.IsActive && !p.IsDeleted).ToListAsync();
        var open = plans.Where(p => p.Kind == StudioPlanKind.OpenStudio).OrderBy(p => p.PriceVnd).ToList();
        var topUps = plans.Where(p => p.Kind == StudioPlanKind.TopUp).OrderBy(p => p.PriceVnd).ToList();
        var ids = Enumerable.Range(1, CreatorCount).Select(Creator).ToList();
        var existing = (await ctx.Db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => u.Id).ToListAsync()).ToHashSet();

        var yearStart = new DateTime(ctx.Now.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var span = (ctx.Now.Date.AddDays(-2) - yearStart).TotalDays;
        var creators = new List<CreatorPlan>();
        for (var n = 1; n <= CreatorCount && open.Count > 0; n++)
        {
            if (existing.Contains(Creator(n))) continue;
            var rng = SeedContext.Rng($"studio-plan-{n}");
            // Lần mở Studio rải đều từ đầu năm tới hai ngày trước, để mỗi tháng có lượt mua.
            var openedAt = yearStart.AddDays(span * (n - 0.5 + rng.NextDouble() * 0.8 - 0.4) / CreatorCount).AddHours(rng.Next(8, 22));
            var roll = rng.NextDouble();
            var first = open[roll < 0.15 ? 0 : roll < 0.65 ? Math.Min(1, open.Count - 1) : open.Count - 1];
            var buys = new List<Buy> { new(first, openedAt) };
            var at = openedAt;
            while (topUps.Count > 0 && rng.NextDouble() < 0.55)
            {
                at = at.AddDays(rng.Next(18, 70)).AddHours(rng.Next(-6, 6));
                if (at > ctx.Now.AddHours(-6)) break;
                buys.Add(new Buy(topUps[rng.Next(topUps.Count)], at));
            }
            creators.Add(new CreatorPlan(n, openedAt.AddDays(-rng.Next(1, 10)), buys));
        }

        var paid = creators.SelectMany(c => c.Buys).Where(b => !b.Plan.IsFree).ToList();
        ctx.Log($"[Gói Studio] người sáng tác demo cần tạo: {creators.Count}/{CreatorCount}; {creators.SelectMany(c => c.Buys).Count()} lượt mua/nhận, " +
                $"{paid.Count} lượt trả tiền {paid.Sum(b => b.Plan.PriceVnd):N0}đ");
        foreach (var g in creators.SelectMany(c => c.Buys).GroupBy(b => b.At.Month).OrderBy(g => g.Key))
            ctx.Log($"  T{g.Key}: " + string.Join(", ", g.GroupBy(b => b.Plan.Name).Select(p => $"{p.Key} ×{p.Count()}")));
        if (!ctx.Options.Apply || creators.Count == 0) return;

        foreach (var c in creators)
        {
            var user = User.Create(CreatorEmail(c.N), CreatorNames[c.N - 1]);
            typeof(PanelForge.Domain.Common.BaseEntity).GetProperty("Id")!.SetValue(user, Creator(c.N));
            user.ConfirmEmail();
            ctx.Db.Users.Add(user);
        }
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();

        var fallback = ctx.Services.GetService<IOptions<DefaultBankSettings>>()?.Value ?? new DefaultBankSettings();
        var bank = await PlatformBank.CurrentAsync(ctx.Db, fallback, default);
        foreach (var c in creators)
        {
            var userId = Creator(c.N);
            await ctx.SetTimesAsync<User>(userId, c.CreatedAt);
            var seq = 0;
            foreach (var buy in c.Buys)
            {
                if (!buy.Plan.IsFree)
                    await Wallets.TopupAsync(ctx, bank, userId, $"{DemoIds.OrderPrefix}{CreatorKeyBase + c.N}{++seq:D3}",
                        buy.Plan.PriceVnd, buy.At.AddMinutes(-SeedContext.Rng($"plan-topup-{c.N}-{seq}").Next(5, 60)));
                var result = await ctx.SendAs(userId, new PurchaseStudioPlanCommand(userId, buy.Plan.Id, buy.Plan.PriceVnd));
                if (!string.IsNullOrEmpty(result.OrderCode))
                {
                    var txId = await ctx.Db.PaymentTransactions.AsNoTracking()
                        .Where(t => t.OrderCode == result.OrderCode).Select(t => t.Id).FirstAsync();
                    await ctx.SetTimesAsync<PaymentTransaction>(txId, buy.At, "CreatedAt", "UpdatedAt", "ConfirmedAt");
                }
            }
            var poolId = await ctx.Db.StudioResourcePools.AsNoTracking().Where(p => p.OwnerId == userId).Select(p => p.Id).FirstAsync();
            await ctx.SetTimesAsync<StudioResourcePool>(poolId, c.Buys[0].At);
            var walletId = await ctx.Db.ReaderWallets.AsNoTracking().Where(w => w.UserId == userId).Select(w => (Guid?)w.Id).FirstOrDefaultAsync();
            if (walletId is { } wid) await ctx.SetTimesAsync<ReaderWallet>(wid, c.Buys[0].At.AddHours(-1), "CreatedAt");
            ctx.Db.ChangeTracker.Clear();
        }
    }
}
