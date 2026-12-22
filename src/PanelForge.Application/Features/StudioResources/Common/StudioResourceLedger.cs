using PanelForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Application.Features.StudioResources.Models;
using PanelForge.Application.Features.Workspaces.Models;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Application.Features.StudioResources.Common;

/// <summary>Tính dung lượng đã chia / còn lại và token đã dùng của kho Producer (D12; token dùng chung từ 2026-12-09).</summary>
public static class StudioResourceLedger
{
    public static async Task<IReadOnlyList<StudioAllocationDto>> OwnedStudiosAsync(
        IPanelForgeDbContext db, Guid ownerId, CancellationToken ct)
    {
        var studios = await db.StudioWorkspaces.AsNoTracking()
            .Where(w => w.OwnerId == ownerId && !w.IsDeleted && w.Kind == WorkspaceKind.Studio)
            .OrderBy(w => w.CreatedAt)
            .Select(w => new
            {
                w.Id,
                w.Name,
                w.StorageQuotaBytes,
                w.UsedStorageBytes,
                Ai = db.WorkspaceAiConfigs
                    .Where(c => c.WorkspaceId == w.Id)
                    .Select(c => new { c.UsedTokensCurrentMonth })
                    .FirstOrDefault()
            })
            .ToListAsync(ct);

        return studios
            .Select(s => new StudioAllocationDto(
                s.Id, s.Name, s.StorageQuotaBytes, s.UsedStorageBytes,
                s.Ai?.UsedTokensCurrentMonth ?? 0))
            .ToList();
    }

    public static async Task<StudioResourcesDto> LoadAsync(
        IPanelForgeDbContext db, WorkspaceDefaultsSettings defaults, Guid ownerId, CancellationToken ct)
    {
        var pool = await db.StudioResourcePools.AsNoTracking()
            .FirstOrDefaultAsync(p => p.OwnerId == ownerId && !p.IsDeleted, ct);
        var studios = await OwnedStudiosAsync(db, ownerId, ct);
        var policy = await QuotaPolicies.GetEffectiveAsync(db, defaults, ct);
        var price = await CurrentPriceAsync(db, ct);

        if (pool is null)
            return new StudioResourcesDto(false, null, null, studios, policy.StorageQuotaBytes,
                price?.PricePerGbVnd, price?.PricePerMillionTokensVnd);

        var storageAllocated = studios.Sum(s => s.StorageQuotaBytes);
        // Gợi ý phần chia cho Studio mới không vượt phần kho còn lại (kho gói Miễn phí nhỏ hơn chính sách mặc định).
        return new StudioResourcesDto(
            true,
            Budget(pool.StorageBytes, storageAllocated),
            new TokenPoolDto(pool.Tokens, pool.UsedTokens, pool.RemainingTokens),
            studios,
            Math.Min(policy.StorageQuotaBytes, Math.Max(0, pool.StorageBytes - storageAllocated)),
            price?.PricePerGbVnd,
            price?.PricePerMillionTokensVnd,
            pool.MaxStudios);
    }

    /// <summary>Kho của chủ Studio (đang theo dõi để ghi); null khi chủ Studio chưa có kho (hạn mức Studio do Admin đặt).</summary>
    public static Task<StudioResourcePool?> PoolOfWorkspaceAsync(IPanelForgeDbContext db, Guid workspaceId, CancellationToken ct) =>
        db.StudioResourcePools.FirstOrDefaultAsync(
            p => !p.IsDeleted && db.StudioWorkspaces.Any(w => w.Id == workspaceId && w.OwnerId == p.OwnerId), ct);

    public static Task<StudioResourcePrice?> CurrentPriceAsync(IPanelForgeDbContext db, CancellationToken ct) =>
        db.StudioResourcePrices.AsNoTracking()
            .Where(p => !p.IsDeleted)
            .OrderByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Lấy kho (đang theo dõi để ghi) của Producer; chưa có thì tạo từ đúng phần các Studio hiện có đang giữ,
    /// để phần cộng thêm sau đó là phần còn lại. Studio cũ không giới hạn (0) không chiếm kho. Token của các Studio
    /// gộp vào kho chung: tổng token đang cấp thành token của kho, phần đã dùng thành phần kho đã dùng (2026-12-09).
    /// </summary>
    public static async Task<StudioResourcePool> EnsurePoolAsync(IPanelForgeDbContext db, Guid ownerId, CancellationToken ct)
    {
        var pool = await db.StudioResourcePools.FirstOrDefaultAsync(p => p.OwnerId == ownerId && !p.IsDeleted, ct);
        if (pool is not null) return pool;

        var studioIds = await db.StudioWorkspaces.Where(w => w.OwnerId == ownerId && !w.IsDeleted).Select(w => w.Id).ToListAsync(ct);
        var storage = await db.StudioWorkspaces.Where(w => studioIds.Contains(w.Id)).SumAsync(w => w.StorageQuotaBytes, ct);
        var configs = await db.WorkspaceAiConfigs.Where(c => studioIds.Contains(c.WorkspaceId)).ToListAsync(ct);
        pool = StudioResourcePool.Create(ownerId, storage, configs.Where(c => c.MonthlyTokenQuota > 0).Sum(c => c.MonthlyTokenQuota));
        pool.SettleTokens(0, configs.Sum(c => c.UsedTokensCurrentMonth));
        foreach (var config in configs) config.UseSharedTokenPool();
        db.StudioResourcePools.Add(pool);
        return pool;
    }

    /// <summary>
    /// Admin đổi hạn mức dung lượng / token của một Studio (màn Tài nguyên, duyệt yêu cầu tăng, đặt quota):
    /// chủ Studio đã có kho thì không đặt token riêng (mọi Studio dùng chung kho token, 2026-12-09), dung lượng mới
    /// phải lớn hơn 0 (0 = không giới hạn sẽ không chiếm kho) và tổng các Studio của họ không vượt kho.
    /// Hợp lệ thì đánh dấu kho đã đổi để xmin bắt lần chia song song.
    /// Trả null khi hợp lệ hoặc chủ Studio chưa có kho (Producer trước D12 giữ cách cũ).
    /// </summary>
    public static async Task<string?> CheckAdminQuotaWithinPoolAsync(
        IPanelForgeDbContext db, StudioWorkspace workspace, long storageQuotaBytes, bool changesTokens, CancellationToken ct)
    {
        var pool = await db.StudioResourcePools
            .FirstOrDefaultAsync(p => p.OwnerId == workspace.OwnerId && !p.IsDeleted, ct);
        if (pool is null) return null;

        if (changesTokens)
            return SharedTokenPoolMessage;
        if (storageQuotaBytes <= 0)
            return "Studio này dùng kho tài nguyên của Producer: dung lượng phải lớn hơn 0 (không đặt không giới hạn).";

        var others = (await OwnedStudiosAsync(db, workspace.OwnerId, ct)).Where(s => s.WorkspaceId != workspace.Id).ToList();
        var storageLeft = Math.Max(0, pool.StorageBytes - others.Sum(s => s.StorageQuotaBytes));
        if (storageQuotaBytes > storageLeft)
            return $"Kho tài nguyên của Producer không đủ: Studio này nhận tối đa {FormatBytes(storageLeft)}. " +
                   "Producer cần mua thêm tài nguyên bằng Ví trước khi tăng hạn mức.";

        pool.MarkAllocationChanged();
        return null;
    }

    public const string SharedTokenPoolMessage =
        "Studio này dùng chung kho token AI của chủ Studio, không đặt token riêng. Chủ Studio mua thêm token để tăng.";

    public const long BytesPerGb = 1L << 30;
    public const long TokensPerUnit = 1_000_000;

    private static ResourceBudgetDto Budget(long total, long allocated)
        => new(total, allocated, Math.Max(0, total - allocated));

    public static string FormatBytes(long bytes)
        => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.##} GB" : $"{bytes / (double)(1L << 20):0.##} MB";
}
