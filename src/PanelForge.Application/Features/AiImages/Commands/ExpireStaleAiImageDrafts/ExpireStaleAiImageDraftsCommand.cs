using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.ExpireStaleAiImageDrafts;

/// <summary>
/// Nháp AI chờ duyệt bị bỏ quên quá <see cref="AiImageDraftRules.StaleReadyDays"/> ngày thì tự chuyển "đã bỏ" (KE_HOACH mục 6, 13;
/// TASK-425.30). Người quyết định để trống (hệ thống bỏ). File ảnh được dọn sau theo hạn giữ của nháp đã bỏ (TASK-425.23).
/// Chạy trong worker nền. Trả số nháp đã bỏ; mỗi lần tối đa <see cref="BatchSize"/>.
/// </summary>
public sealed record ExpireStaleAiImageDraftsCommand(DateTime? NowUtc = null) : IRequest<int>
{
    public const int BatchSize = 500;
}

public sealed class ExpireStaleAiImageDraftsCommandHandler : IRequestHandler<ExpireStaleAiImageDraftsCommand, int>
{
    private readonly IPanelForgeDbContext _db;

    public ExpireStaleAiImageDraftsCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<int> Handle(ExpireStaleAiImageDraftsCommand cmd, CancellationToken ct)
    {
        var cutoff = (cmd.NowUtc ?? DateTime.UtcNow).AddDays(-AiImageDraftRules.StaleReadyDays);
        var stale = await _db.AiImageDrafts
            .Where(d => d.Status == AiImageDraftStatus.Ready && (d.CompletedAt ?? d.CreatedAt) < cutoff)
            .OrderBy(d => d.CompletedAt ?? d.CreatedAt).Take(ExpireStaleAiImageDraftsCommand.BatchSize).ToListAsync(ct);
        if (stale.Count == 0) return 0;
        foreach (var draft in stale) draft.Expire();
        // Nháp vừa được người dùng / bỏ cùng lúc (xmin đổi) thì bỏ qua lượt này, lần sau quét lại
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return 0; }
        return stale.Count;
    }
}
