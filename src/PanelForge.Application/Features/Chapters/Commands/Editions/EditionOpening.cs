using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>Các bước mở một ấn bản dịch (BR-34), dùng chung cho mở một ngôn ngữ và mở nhiều ngôn ngữ (TASK-56.2).</summary>
internal static class EditionOpening
{
    /// <summary>Lỗi (thông điệp, mã) nếu ấn bản không mở được cho người dịch và hạn này; null = hợp lệ.</summary>
    public static async Task<(string Message, string Code)?> ValidateAsync(
        IPanelForgeDbContext db, EditionWorkContext ctx, Guid assigneeUserId, DateTime? dueDate, Guid assignedById, CancellationToken ct)
    {
        if (ctx.Edition.IsOpened)
            return ($"Ấn bản '{ctx.Language}' đã được mở.", ResultErrorCodes.Conflict);
        if (ctx.Edition.Status != EditionStatus.Draft)
            return ($"Ấn bản '{ctx.Language}' đang ở trạng thái {ctx.Edition.Status}, không mở được.", ResultErrorCodes.Conflict);
        if (await EditionWorkGuard.AssigneeErrorAsync(db, ctx, assigneeUserId, assignedById, ct) is { } assigneeError)
            return assigneeError;
        if (dueDate is { } due && due.ToUniversalTime() < DateTime.UtcNow)
            return ("Hạn nộp bản dịch phải ở tương lai.", ResultErrorCodes.Validation);
        return null;
    }

    /// <summary>
    /// Rẽ nhánh lớp dịch các trang đã đủ điều kiện khi chương đã nghiệm thu, rồi mở ấn bản và báo người dịch.
    /// Chưa lưu DbContext; trả lỗi xung đột phiên bản trang nếu có.
    /// </summary>
    public static async Task<(string Message, string Code)?> OpenAsync(
        IPanelForgeDbContext db, IPageRepository pages, EditionWorkContext ctx, Guid assigneeUserId, DateTime? dueDate,
        Guid userId, CancellationToken ct)
    {
        // Bản gốc mà ấn bản rẽ nhánh: snapshot của ấn bản gốc (tạo khi Producer duyệt khóa chương)
        var original = ctx.Chapter.Series.OriginalLanguage;
        var baseSnapshotId = await db.ChapterEditions.AsNoTracking()
            .Where(e => e.ChapterId == ctx.Chapter.Id && e.LanguageCode == original)
            .Select(e => e.CurrentSnapshotId).FirstOrDefaultAsync(ct);

        // Giữ cách khởi tạo từ bản gốc đã nghiệm thu. Ấn bản mở sớm rẽ nhánh khi sửa từng trang.
        if (ctx.Chapter.Status is ChapterStatus.ChapterApproved or ChapterStatus.HandedOffAndPublished)
        {
            var pageIds = await db.Pages.AsNoTracking().Where(p => p.ChapterId == ctx.Chapter.Id && !p.IsDeleted)
                .Select(p => p.Id).ToListAsync(ct);
            var locks = await EditionWorkGuard.PageTranslationLocksAsync(db, ctx.Chapter, pageIds, ct);
            try
            {
                foreach (var pageId in pageIds.Where(id => locks[id] is null))
                {
                    var page = await pages.GetAsync(pageId, ct);
                    if (page is not null && page.BranchTranslationLayer(ctx.Language, userId) > 0)
                        await pages.SaveAsync(page, ct);
                }
            }
            catch (ConcurrentPageUpdateException ex)
            {
                return (ex.Message, ResultErrorCodes.StaleData);
            }
        }

        ctx.Edition.Open(assigneeUserId, baseSnapshotId, userId, dueDate?.ToUniversalTime());
        db.Notifications.Add(EditionWorkGuard.AssignedNotification(ctx, assigneeUserId));
        return null;
    }
}
