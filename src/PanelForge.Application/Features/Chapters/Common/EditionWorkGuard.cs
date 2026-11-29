using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.SeriesMembers.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Common;

/// <summary>Chương + ngôn ngữ dịch đã chuẩn hoá + ấn bản (tracked) của một lệnh làm bản dịch.</summary>
internal sealed record EditionWorkContext(Chapter Chapter, Guid WorkspaceId, string Language, ChapterEdition Edition);

/// <summary>
/// BR-34: luật chung cho ấn bản dịch rẽ nhánh. Ngôn ngữ phải thuộc ReleaseLanguages và khác ngôn ngữ gốc; chương gốc phải đã
/// duyệt khóa (ChapterApproved hoặc đã phát hành) — mở lại chương thì mọi việc dịch dừng tới khi duyệt lại.
/// </summary>
internal static class EditionWorkGuard
{
    /// <summary>Nạp chương (kèm Series) và ấn bản; chưa xét đã mở hay quyền.</summary>
    public static async Task<Result<EditionWorkContext>> LoadAsync(
        IPanelForgeDbContext db, Guid chapterId, string? languageCode, CancellationToken ct)
    {
        var chapter = await db.Chapters.Include(c => c.Series).FirstOrDefaultAsync(c => c.Id == chapterId, ct);
        if (chapter is null)
            return Result<EditionWorkContext>.Failure($"Chương {chapterId} không tồn tại.", ResultErrorCodes.NotFound);

        var lang = ContentLanguages.Normalize(languageCode);
        if (string.IsNullOrWhiteSpace(languageCode) || lang is null || !chapter.Series.ReleaseLanguages.Contains(lang)
            || lang.Equals(chapter.Series.OriginalLanguage, StringComparison.OrdinalIgnoreCase))
            return Result<EditionWorkContext>.Failure(
                $"Ngôn ngữ '{languageCode}' không hợp lệ: phải thuộc ReleaseLanguages và khác ngôn ngữ gốc ('{chapter.Series.OriginalLanguage}').",
                ResultErrorCodes.Validation);

        if (chapter.Status != ChapterStatus.ChapterApproved && chapter.Status != ChapterStatus.HandedOffAndPublished)
            return Result<EditionWorkContext>.Failure(
                "Chương gốc phải được Producer duyệt khóa (ChapterApproved) thì mới làm ấn bản dịch (BR-34).",
                ResultErrorCodes.Conflict);

        var edition = await db.ChapterEditions.FirstOrDefaultAsync(e => e.ChapterId == chapterId && e.LanguageCode == lang, ct);
        if (edition is null)
        {
            edition = ChapterEdition.Create(chapterId, lang, EditionStatus.Draft);
            db.ChapterEditions.Add(edition);
        }
        return Result<EditionWorkContext>.Success(new EditionWorkContext(chapter, chapter.Series.WorkspaceId, lang, edition));
    }

    /// <summary>Ấn bản đã mở, đang Draft, và <paramref name="userId"/> là người được giao hoặc Producer.</summary>
    public static async Task<Result<EditionWorkContext>> ForWriteAsync(
        IPanelForgeDbContext db, Guid chapterId, string? languageCode, Guid userId, CancellationToken ct)
    {
        var loaded = await LoadAsync(db, chapterId, languageCode, ct);
        if (!loaded.IsSuccess) return loaded;
        var ctx = loaded.Value!;

        if (!ctx.Edition.IsOpened)
            return Result<EditionWorkContext>.Failure(
                $"Ấn bản '{ctx.Language}' chưa được Producer mở cho chương này.", ResultErrorCodes.Conflict);
        if (ctx.Edition.Status != EditionStatus.Draft)
            return Result<EditionWorkContext>.Failure(
                $"Ấn bản '{ctx.Language}' đang ở trạng thái {ctx.Edition.Status}, chỉ sửa được khi ở Draft (BR-34).",
                ResultErrorCodes.Conflict);
        if (ctx.Edition.AssigneeUserId != userId && !await IsProducerAsync(db, ctx.WorkspaceId, userId, ct))
            return Result<EditionWorkContext>.Failure(
                "Chỉ người được giao ấn bản này (hoặc Producer) mới sửa được bản dịch.", ResultErrorCodes.Forbidden);

        return loaded;
    }

    /// <summary>BR-20 trên lớp bản dịch: tràn chữ và đè Key Artwork Region của bản gốc (thứ tự đọc giữ theo bản gốc nên không xét).</summary>
    public static List<ElementWarningDto> LayerWarnings(Page page, string language, ReadingDirection direction) =>
        LetteringWarningRules.Evaluate(
            page.ActiveTranslationLayer(language)
                .Concat(page.Elements.Values.Where(e => !e.IsRemoved && e.ElementType == LetteringWarningRules.KeyRegionType))
                .ToList(),
            direction, new Dictionary<Guid, (int, int)>());

    /// <summary>Bóng lớp bản dịch → DTO. IsSourceChanged: chữ bóng gốc đã khác lúc rẽ nhánh, hoặc bóng gốc đã bị xóa.</summary>
    public static TranslationElementDto ToDto(Page page, ElementState e)
    {
        var changed = e.SourceElementId is { } sid
            && (!page.Elements.TryGetValue(sid, out var source) || source.IsRemoved
                || (source.RenderedText ?? source.Content) != e.SourceText);
        return new TranslationElementDto(e.ElementId, e.SourceElementId, e.ElementType, e.X, e.Y, e.Width, e.Height,
            e.Rotation, e.ZIndex, e.Content, e.Style, e.ScriptLineId, e.SourceText, changed, e.OverflowAckReason, e.Version);
    }

    /// <summary>Người được giao phải là Letterer, Writer hoặc Artist của Series (D10). Null = hợp lệ.</summary>
    public static async Task<string?> AssigneeErrorAsync(
        IPanelForgeDbContext db, EditionWorkContext ctx, Guid assigneeUserId, CancellationToken ct)
    {
        var role = await SeriesRoles.RoleOfAsync(db, ctx.WorkspaceId, ctx.Chapter.SeriesId, assigneeUserId, ct);
        return role is WorkspaceRole.Letterer or WorkspaceRole.Writer or WorkspaceRole.Artist
            ? null
            : "Người làm bản dịch phải là Letterer, Writer hoặc Artist của Series.";
    }

    /// <summary>Báo người được giao (dùng loại AssignmentAssigned, gắn chương).</summary>
    public static Notification AssignedNotification(EditionWorkContext ctx, Guid assigneeUserId) =>
        Notification.Create(assigneeUserId, NotificationType.AssignmentAssigned,
            $"Được giao dịch ấn bản {ctx.Language.ToUpperInvariant()}",
            $"Chương {ctx.Chapter.ChapterNumber} của \"{ctx.Chapter.Series.Title}\" cần làm bản {ctx.Language.ToUpperInvariant()}.",
            chapterId: ctx.Chapter.Id);

    public static async Task<bool> IsProducerAsync(IPanelForgeDbContext db, Guid workspaceId, Guid userId, CancellationToken ct) =>
        await db.StudioWorkspaces.AsNoTracking().AnyAsync(w => w.Id == workspaceId && w.OwnerId == userId, ct)
        || await db.WorkspaceMembers.AsNoTracking().AnyAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId
            && m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active, ct);
}
