using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PanelForge.Application.Features.Payments.Commands.UnlockChapter;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;

namespace PanelForge.DemoSeed;

/// <summary>
/// Nạp Ví và mua chương của độc giả demo. Tiền chỉ vào Ví qua giao dịch Nạp đã duyệt (mã PFDSD, không khớp mẫu
/// webhook SePay <c>PF\d…</c>) và PaymentFulfillment.GrantAsync; chỉ ra Ví qua UnlockChapterCommand. Nhờ vậy số dư
/// luôn bằng tổng giao dịch (plan 29 §4.4) và doanh thu Studio/Admin đến từ đúng luồng mua thật.
/// Chỉ mua ở bộ chưa có lượt mua demo nào, nên chạy lại sau khi nhập bộ mới chỉ thêm lượt mua cho bộ mới. Mỗi đợt
/// có lần nạp riêng ngay trước lượt mua, để số dư trong lịch sử Ví không bao giờ âm dù đợt mới ghi lùi ngày.
/// </summary>
public static class Wallets
{
    private static readonly int[] TopupSizes = [20_000, 50_000, 100_000];

    private sealed record Purchase(PublishedEdition Edition, DateTime At);
    private sealed record Plan(Guid UserId, int Key, int FirstSeq, List<(DateTime At, int Amount)> Topups, List<Purchase> Purchases);

    public static async Task RunAsync(SeedContext ctx)
    {
        var paid = (await Catalog.LoadAsync(ctx)).Where(e => e.IsPaid && e.PriceVnd > 0).ToList();
        var users = Enumerable.Range(1, DemoIds.ReaderCount).Select(n => (Key: n, Id: DemoIds.Reader(n), Since: Accounts.ReaderCreatedAt(ctx, n))).ToList();
        var loginReader = await ctx.Db.Users.AsNoTracking().Where(u => u.Id == DemoIds.LoginReader).Select(u => new { u.Id, u.CreatedAt }).FirstOrDefaultAsync();
        if (loginReader is not null) users.Add((0, loginReader.Id, ctx.Now.AddDays(-ctx.Options.Days)));

        var ids = users.Select(u => u.Id).ToList();
        var codes = await ctx.Db.PaymentTransactions.AsNoTracking()
            .Where(t => ids.Contains(t.UserId) && t.OrderCode.StartsWith(DemoIds.OrderPrefix))
            .GroupBy(t => t.UserId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count);
        var seededSeries = (await ctx.Db.ChapterEntitlements.AsNoTracking()
            .Where(e => ids.Contains(e.UserId) && e.PricePaidVnd > 0).Select(e => e.SeriesId).Distinct().ToListAsync()).ToHashSet();
        paid = paid.Where(e => !seededSeries.Contains(e.SeriesId)).ToList();
        var owned = (await ctx.Db.ChapterEntitlements.AsNoTracking().Where(e => ids.Contains(e.UserId))
            .Select(e => new { e.UserId, e.ChapterId, e.Language }).ToListAsync()).Select(e => (e.UserId, e.ChapterId, e.Language)).ToHashSet();

        var plans = new List<Plan>();
        foreach (var (key, id, since) in users)
        {
            var rng = SeedContext.Rng($"wallet-{key}");
            // reader@ (key 0) luôn có Ví và vài chương đã mua để màn Ví/Thư viện của tài khoản đăng nhập có số.
            if (key != 0 && rng.NextDouble() > 0.55) continue;
            var buys = paid
                .Where(e => !owned.Contains((id, e.ChapterId, e.Language)) && Ratings.Max(e.PublishedAt, since) < ctx.Now.AddHours(-3))
                .Select(e => (Edition: e, Rng: SeedContext.Rng($"buy-{key}-{e.ChapterId}-{e.Language}")))
                .Where(x => x.Rng.NextDouble() < (key == 0 ? 0.5 : 0.3))
                .Select(x => new Purchase(x.Edition, Ratings.Between(Ratings.Max(x.Edition.PublishedAt, since).AddHours(1), ctx.Now, x.Rng)))
                .OrderBy(p => p.At).ToList();
            if (buys.Count == 0) continue;

            var topups = new List<(DateTime, int)>();
            var balance = 0m;
            foreach (var b in buys)
            {
                while (balance < b.Edition.PriceVnd)
                {
                    var amount = TopupSizes[rng.Next(TopupSizes.Length)];
                    topups.Add((b.At.AddMinutes(-rng.Next(3, 90)), amount));
                    balance += amount;
                }
                balance -= b.Edition.PriceVnd;
            }
            plans.Add(new Plan(id, key, codes.GetValueOrDefault(id), topups, buys));
        }

        ctx.Log($"[Ví] {plans.Count} người nạp/mua: {plans.Sum(p => p.Topups.Count)} lần nạp " +
                $"{plans.Sum(p => p.Topups.Sum(t => t.Amount)):N0}đ, {plans.Sum(p => p.Purchases.Count)} chương mua " +
                $"{plans.Sum(p => p.Purchases.Sum(b => b.Edition.PriceVnd)):N0}đ");
        foreach (var g in plans.SelectMany(p => p.Purchases).GroupBy(b => b.Edition.SeriesTitle))
            ctx.Log($"  {g.Key}: {g.Count()} lượt mua, {g.Sum(b => b.Edition.PriceVnd):N0}đ");
        if (!ctx.Options.Apply) return;

        var fallback = ctx.Services.GetService<IOptions<DefaultBankSettings>>()?.Value ?? new DefaultBankSettings();
        var bank = await PlatformBank.CurrentAsync(ctx.Db, fallback, default);
        foreach (var plan in plans)
        {
            var events = plan.Topups.Select(t => (t.At, Topup: (int?)t.Amount, Buy: (Purchase?)null))
                .Concat(plan.Purchases.Select(b => (b.At, Topup: (int?)null, Buy: (Purchase?)b)))
                .OrderBy(e => e.At).ToList();
            var seq = plan.FirstSeq;
            foreach (var ev in events)
            {
                if (ev.Topup is { } amount)
                    await TopupAsync(ctx, bank, plan.UserId, $"{DemoIds.OrderPrefix}{plan.Key:D2}{++seq:D3}", amount, ev.At);
                else
                    await BuyAsync(ctx, plan.UserId, ev.Buy!);
            }
        }
    }

    internal static async Task TopupAsync(SeedContext ctx, PlatformBank.Account bank, Guid userId, string code, int amount, DateTime at)
    {
        var qr = $"https://img.vietqr.io/image/{bank.Bin}-{bank.AccountNo}-compact2.png?amount={amount}&addInfo={code}" +
                 $"&accountName={Uri.EscapeDataString(bank.AccountName)}";
        var tx = PaymentTransaction.Create(userId, code, PaymentTransactionType.Topup, amount, qr, bank.Bin, bank.AccountNo, bank.AccountName);
        tx.Approve(null, at, $"DSD-{code}");
        ctx.Db.PaymentTransactions.Add(tx);
        await PaymentFulfillment.GrantAsync(ctx.Db, tx, Guid.Empty, default);
        ctx.Actor.Set(userId, null);
        await ctx.Db.SaveChangesAsync();
        ctx.Actor.Set(null, null);
        await ctx.SetTimesAsync<PaymentTransaction>(tx.Id, at, "CreatedAt", "UpdatedAt", "ConfirmedAt");
    }

    private static async Task BuyAsync(SeedContext ctx, Guid userId, Purchase buy)
    {
        var e = buy.Edition;
        await ctx.SendAs(userId, new UnlockChapterCommand(userId,
            new UnlockChapterRequest(e.ChapterId, SeriesId: e.SeriesId, Language: e.Language, ExpectedPriceVnd: (int)e.PriceVnd)));
        var entitlement = await ctx.Db.ChapterEntitlements.AsNoTracking()
            .Where(x => x.UserId == userId && x.ChapterId == e.ChapterId && x.Language == e.Language)
            .Select(x => new { x.Id, x.TransactionId }).FirstAsync();
        await ctx.SetTimesAsync<ChapterEntitlement>(entitlement.Id, buy.At, "CreatedAt", "UpdatedAt", "UnlockedAt");
        if (entitlement.TransactionId is { } txId)
            await ctx.SetTimesAsync<PaymentTransaction>(txId, buy.At, "CreatedAt", "UpdatedAt", "ConfirmedAt");
    }

    /// <summary>Số dư Ví của mọi độc giả demo phải bằng tổng giao dịch; lệch thì dừng để không để lại số liệu sai.</summary>
    public static async Task CheckLedgerAsync(SeedContext ctx)
    {
        var ids = Enumerable.Range(1, DemoIds.ReaderCount).Select(DemoIds.Reader).Append(DemoIds.LoginReader)
            .Concat(Enumerable.Range(1, StudioPlanSales.CreatorCount).Select(StudioPlanSales.Creator)).ToList();
        var wallets = await ctx.Db.ReaderWallets.AsNoTracking().Where(w => ids.Contains(w.UserId)).ToListAsync();
        var txs = await ctx.Db.PaymentTransactions.AsNoTracking()
            .Where(t => ids.Contains(t.UserId) && t.Status == PaymentTransactionStatus.Approved).ToListAsync();
        var bad = new List<string>();
        foreach (var w in wallets)
        {
            var mine = txs.Where(t => t.UserId == w.UserId).ToList();
            var ledger = mine.Where(t => t.Type is PaymentTransactionType.Topup or PaymentTransactionType.Refund).Sum(t => t.AmountVnd)
                         - mine.Where(t => t.Type == PaymentTransactionType.ChapterUnlock && t.QrImageUrl == "").Sum(t => t.AmountVnd)
                         - mine.Where(t => t.Type == PaymentTransactionType.StudioPackage).Sum(t => t.AmountVnd);
            if (ledger != w.BalanceVnd) bad.Add($"{w.UserId}: số dư {w.BalanceVnd:N0}đ, tổng giao dịch {ledger:N0}đ");
        }
        ctx.Log($"[Kiểm tra Ví] {wallets.Count} Ví, lệch {bad.Count}");
        bad.ForEach(b => ctx.Log("  " + b));
        if (bad.Any(b => !b.StartsWith(DemoIds.LoginReader.ToString())))
            throw new InvalidOperationException("Số dư Ví demo lệch tổng giao dịch.");
    }
}
