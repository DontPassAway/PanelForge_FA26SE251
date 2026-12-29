using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Panels.Common;

internal sealed record ScriptLayoutDenial(string Message, string Code);

/// <summary>
/// TASK-74.1 (chốt 2026-12-09): kịch bản định sẵn cây Trang → Khung → Dòng. Sau Gate 1 (chương rời PreProduction) không vai nào
/// thêm/xoá/đổi thứ tự trang, thêm/xoá khung hay gắn lại dòng; Artist chỉ vẽ theo kịch bản. Trước Gate 1 bố cục thuộc
/// Writer/Producer, nên vai sản xuất khác (Artist, Letterer, Editor) bị chặn với cùng một lý do.
/// </summary>
internal static class ScriptLayoutLock
{
    public const string FrozenMessage =
        "Kịch bản đã khoá khi bắt đầu sản xuất. Không thêm, xoá, đổi thứ tự hay gắn lại trang, khung và lời thoại được.";

    public const string PreProductionMessage =
        "Không thể sửa bố cục (trang, khung, gắn dòng) trong giai đoạn Tiền sản xuất (PreProduction). Kịch bản cần được chốt trước khi phân khung.";

    private static readonly WorkspaceRole[] PreProductionBlockedRoles = [WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor];

    /// <summary>Thêm/xoá/đổi thứ tự trang, thêm/xoá khung, gắn dòng: sau Gate 1 chặn mọi vai; trước Gate 1 chặn vai sản xuất.</summary>
    public static async Task<ScriptLayoutDenial?> StructureDeniedAsync(
        IPanelForgeDbContext db, Guid chapterId, Guid? userId, CancellationToken ct, IWorkspaceAuthorizationService? auth = null)
    {
        var chapter = await LoadAsync(db, chapterId, ct);
        if (chapter is null) return null;
        if (chapter.Status != ChapterStatus.PreProduction) return new(FrozenMessage, ResultErrorCodes.ScriptFrozen);
        return await RoleDeniedAsync(db, chapter.SeriesId, userId, auth, ct);
    }

    /// <summary>Thao tác bố cục còn mở sau Gate 1 cho người giữ Pencil (toạ độ, dựng lại khung): chỉ chặn vai sản xuất trước Gate 1.</summary>
    public static async Task<ScriptLayoutDenial?> PreProductionDeniedAsync(
        IPanelForgeDbContext db, Guid chapterId, Guid? userId, CancellationToken ct, IWorkspaceAuthorizationService? auth = null)
    {
        var chapter = await LoadAsync(db, chapterId, ct);
        if (chapter is not { Status: ChapterStatus.PreProduction }) return null;
        return await RoleDeniedAsync(db, chapter.SeriesId, userId, auth, ct);
    }

    /// <summary>Dựng lại bố cục sau Gate 1 phải giữ đúng tập khung của kịch bản (cùng số khung, theo PanelNumber).</summary>
    public static async Task<ScriptLayoutDenial?> PanelSetMismatchAsync(
        IPanelForgeDbContext db, Guid pageId, IEnumerable<int> newPanelNumbers, CancellationToken ct)
    {
        var current = await db.Panels.AsNoTracking().Where(p => p.PageId == pageId)
            .Select(p => p.PanelNumber).OrderBy(n => n).ToListAsync(ct);
        var wanted = newPanelNumbers.OrderBy(n => n).ToList();
        return current.SequenceEqual(wanted)
            ? null
            : new($"Bố cục mới phải giữ đúng {current.Count} khung của kịch bản (khung số {string.Join(", ", current)}); "
                  + "chương đã bắt đầu sản xuất nên không thêm hay bớt khung.", ResultErrorCodes.ScriptFrozen);
    }

    private static Task<ChapterInfo?> LoadAsync(IPanelForgeDbContext db, Guid chapterId, CancellationToken ct) =>
        db.Chapters.AsNoTracking().Where(c => c.Id == chapterId)
            .Select(c => new ChapterInfo(c.Status, c.SeriesId)).FirstOrDefaultAsync(ct);

    private static async Task<ScriptLayoutDenial?> RoleDeniedAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid? userId, IWorkspaceAuthorizationService? auth, CancellationToken ct)
    {
        if (userId is not { } uid) return null;
        WorkspaceRole? role;
        if (auth is not null)
            role = await auth.GetSeriesMemberRoleAsync(uid, seriesId, ct);
        else
        {
            var workspaceId = await db.Series.AsNoTracking().Where(s => s.Id == seriesId).Select(s => s.WorkspaceId).FirstOrDefaultAsync(ct);
            role = await SeriesCapabilities.RoleOfAsync(db, workspaceId, seriesId, uid, ct);
        }
        return role is { } r && PreProductionBlockedRoles.Contains(r) ? new(PreProductionMessage, ResultErrorCodes.Forbidden) : null;
    }

    private sealed record ChapterInfo(ChapterStatus Status, Guid SeriesId);
}
