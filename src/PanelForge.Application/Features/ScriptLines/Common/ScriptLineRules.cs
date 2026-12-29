using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.ScriptLines.Common;

/// <summary>Luật dùng chung của viết script thủ công (UC-06): quyền, khoá chương, xung đột phiên bản, speaker, lịch sử revision.</summary>
internal static class ScriptLineRules
{
    public const int MaxTextLength = 4000;

    /// <summary>Chữ của dòng như Lettering so khớp (BR-05): thoại, không có thì chỉ dẫn.</summary>
    public static string? LetteringText(ScriptLine line) => line.DialogueText ?? line.StageDirection;

    /// <summary>
    /// CF4 (BR-05, BR-06): Writer sửa/xoá dòng đã đặt bóng → ô Lettering đã duyệt của các trang có bóng gắn dòng đó mở lại,
    /// ô hạ nguồn của nó mất trạng thái sẵn sàng.
    /// Gọi trước SaveChanges của thao tác sửa (BR-18). Trả lỗi hoặc null.
    /// </summary>
    public static async Task<string?> ReworkApprovedLetteringAsync(
        IPanelForgeDbContext db, IPageRepository pages, Guid chapterId, ScriptLine line, string reason, CancellationToken ct)
    {
        var gridLetteringQuery = from t in db.StageTasks
                                 join s in db.PipelineStages.AsNoTracking() on t.PipelineStageId equals s.Id
                                 where t.ChapterId == chapterId && t.Status == StageTaskStatus.Approved && !t.IsInputOutdated
                                       && s.AllowedRole == WorkspaceRole.Letterer
                                 select t;

        // Bản dịch làm độc lập với chữ gốc nên chỉ việc Lettering đã duyệt mới cần mở lại.
        var gridLettering = await gridLetteringQuery.ToListAsync(ct);
        if (gridLettering.Count == 0)
            return null;

        var pageIds = await db.Pages.AsNoTracking().Where(p => p.ChapterId == chapterId).Select(p => p.Id).ToListAsync(ct);
        var boundByPage = new List<(Guid pageId, List<ElementState> bound)>();

        var pageAggs = await pages.GetManyAsync(pageIds, ct);
        foreach (var pageId in pageIds)
        {
            var bound = pageAggs.TryGetValue(pageId, out var page)
                ? page.Elements.Values.Where(e => !e.IsRemoved && e.ScriptLineId == line.Id).ToList()
                : [];
            if (bound.Count > 0)
            {
                boundByPage.Add((pageId, bound));
            }
        }

        var reopened = new List<Domain.Entities.Workflow.StageTask>();
        foreach (var (pageId, bound) in boundByPage)
        {
            foreach (var cell in gridLettering.Where(t => t.PageId == pageId))
            {
                cell.Reopen("Thoại trên trang đã thay đổi, cần dàn chữ lại.");
                reopened.Add(cell);
            }
        }

        if (reopened.Count > 0)
        {
            // N4: ô hạ nguồn của ô Lettering vừa mở lại không còn đủ tiền đề
            var stages = await TaskGrid.Common.TaskGridRules.LoadStagesAsync(db, reopened[0].SeriesId, ct);
            var chapterTasks = await db.StageTasks.Where(t => t.ChapterId == chapterId).ToListAsync(ct);
            foreach (var cell in reopened)
                foreach (var downstream in TaskGrid.Common.TaskGridRules.Downstream(cell, stages, chapterTasks))
                    downstream.ClearReady();
        }

        return null;
    }

    /// <summary>Nội dung hợp lệ: có thoại hoặc chỉ dẫn, không quá dài. Trả lỗi hoặc null.</summary>
    public static string? ValidateContent(string? dialogue, string? stageDirection)
    {
        if (string.IsNullOrWhiteSpace(dialogue) && string.IsNullOrWhiteSpace(stageDirection))
            return "Dòng script phải có thoại hoặc chỉ dẫn cảnh.";
        if ((dialogue?.Length ?? 0) > MaxTextLength || (stageDirection?.Length ?? 0) > MaxTextLength)
            return $"Thoại và chỉ dẫn tối đa {MaxTextLength} ký tự.";
        return null;
    }

    /// <summary>
    /// Kiểm tra quyền sửa kịch bản (BR-07, Q24, §5.1):
    /// - Producer chỉ đọc kịch bản (403 Forbidden); không có quyền chỉnh sửa, lưu, xóa dòng, Page, Panel.
    /// - Artist / Letterer / Editor luôn 403 Forbidden kể cả khi có assignment.
    /// - Chỉ Writer mới có quyền chỉnh sửa / lưu kịch bản.
    /// - Nếu Chapter đã giao kịch bản cho Writer cụ thể thì chỉ Writer được giao mới được sửa.
    /// - Khi kịch bản đã đóng băng (Frozen) hoặc Chapter không còn chỉnh sửa được -> 409 Conflict.
    /// - Phiên bản không khớp -> 409 Conflict.
    /// </summary>
    public static async Task<Result<(Chapter Chapter, Guid WorkspaceId)>> AuthorizeAsync(
        IPanelForgeDbContext db, IWorkspaceAuthorizationService auth, Guid userId, Guid chapterId, long? expectedVersion, CancellationToken ct)
    {
        var chapter = await db.Chapters.FirstOrDefaultAsync(c => c.Id == chapterId, ct);
        if (chapter is null)
            return Result<(Chapter, Guid)>.Failure($"Chapter {chapterId} không tồn tại.", ResultErrorCodes.NotFound);

        var workspaceId = await db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId).Select(s => s.WorkspaceId).FirstAsync(ct);
        var role = await auth.GetSeriesMemberRoleAsync(userId, chapter.SeriesId, ct);
        if (role is null)
            return Result<(Chapter, Guid)>.Failure("Bạn không phải thành viên của Workspace này.", ResultErrorCodes.Forbidden);

        // Q24 & BR-07: Producer chỉ đọc kịch bản (403). Sửa/xoá/sắp xếp dòng, Page, Panel của kịch bản: chỉ Writer.
        if (role == WorkspaceRole.Producer)
            return Result<(Chapter, Guid)>.Failure(
                "Producer chỉ có quyền xem và nhận xét kịch bản, không có quyền chỉnh sửa (BR-07, Q24).",
                ResultErrorCodes.Forbidden);

        // Spec §5.1: Artist/Letterer/Editor luôn 403 đối với thao tác sửa kịch bản ngay cả khi có assignment.
        // SWS-D6: người kiêm việc Duyệt vẫn sửa kịch bản nếu đang giữ việc Kịch bản (vai chính chỉ trả một vai).
        if (role != WorkspaceRole.Writer && !await HoldsScriptAsync(db, chapter.SeriesId, userId, ct))
            return Result<(Chapter, Guid)>.Failure(
                $"Vai trò {role} không có quyền chỉnh sửa kịch bản. Chỉ Writer mới có quyền chỉnh sửa (BR-07, §5.1).",
                ResultErrorCodes.Forbidden);

        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked)
            return Result<(Chapter, Guid)>.Failure(locked, ResultErrorCodes.Conflict);

        // D12: chỉ Frozen khoá sửa; InReview Writer vẫn sửa (Editor đọc bản đã nộp)
        if (chapter.ScriptLockReason is { } scriptLocked)
            return Result<(Chapter, Guid)>.Failure(scriptLocked, ResultErrorCodes.Conflict);

        if (expectedVersion is { } v && v != chapter.VersionVector)
            return Result<(Chapter, Guid)>.Failure(
                $"Chapter đã đổi (version hiện tại {chapter.VersionVector}, bạn đang sửa bản {v}). Tải lại rồi thử lại.", ResultErrorCodes.Conflict);

        // Chương đã giao kịch bản (lô Writer còn hiệu lực) thì chỉ (các) Writer đó được sửa; chưa giao ai thì vẫn tự do.
        var writerIds = await (from t in db.StageTasks.AsNoTracking()
                                  join l in db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
                                  where t.ChapterId == chapter.Id && l.AssignedRole == WorkspaceRole.Writer
                                        && t.Status != StageTaskStatus.Cancelled
                                  select l.AssigneeUserId).Distinct().ToListAsync(ct);
        if (writerIds.Count > 0 && !writerIds.Contains(userId))
            return Result<(Chapter, Guid)>.Failure(
                "Kịch bản chương này đã được giao cho Writer khác. Chỉ Writer được giao mới có quyền chỉnh sửa (BR-07).",
                ResultErrorCodes.Forbidden);

        return Result<(Chapter, Guid)>.Success((chapter, workspaceId));
    }

    private static async Task<bool> HoldsScriptAsync(IPanelForgeDbContext db, Guid seriesId, Guid userId, CancellationToken ct) =>
        (await SeriesCapabilities.HeldWorkTypesAsync(db, seriesId, userId, ct)).Contains(WorkType.Script);

    /// <summary>
    /// Writer tạo Page/Panel khi lưu kịch bản (khung xương Trang → Panel để neo dòng thoại) theo đúng luật sửa ScriptLine:
    /// chương còn sản xuất, kịch bản chưa đóng băng, và nếu chương đã giao Writer thì chỉ người được giao.
    /// Vai trò khác giữ luật cũ của endpoint (Producer / Artist + WorkScopeGuard). Trả (lý do, mã lỗi) hoặc null.
    /// </summary>
    public static async Task<(string Error, string? Code)?> WriterStructureBlockedReasonAsync(
        IPanelForgeDbContext db, IWorkspaceAuthorizationService auth, Guid userId, Guid chapterId, CancellationToken ct)
    {
        var seriesId = await db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => (Guid?)c.SeriesId).FirstOrDefaultAsync(ct);
        if (seriesId is null) return null; // handler tự báo không tồn tại
        var workspaceId = await db.Series.AsNoTracking().Where(s => s.Id == seriesId).Select(s => s.WorkspaceId).FirstAsync(ct);
        var role = await auth.GetSeriesMemberRoleAsync(userId, seriesId.Value, ct);
        if (role is null || role == WorkspaceRole.Producer) return null;
        if (role != WorkspaceRole.Writer && !await HoldsScriptAsync(db, seriesId.Value, userId, ct)) return null;

        var authorized = await AuthorizeAsync(db, auth, userId, chapterId, expectedVersion: null, ct);
        return authorized.IsSuccess ? null : (authorized.ErrorMessage!, authorized.ErrorCode);
    }

    /// <summary>
    /// Đọc các dòng của một revision Script. Payload có hai dạng: mảng dòng (sửa tay, baseline) hoặc object có <c>lines</c>
    /// (đề xuất AI). Trả null khi payload không đọc được.
    /// </summary>
    public static IReadOnlyList<BaselineScriptLine>? ParseRevisionLines(string payloadJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("lines", out var lines)) root = lines;
            if (root.ValueKind != JsonValueKind.Array) return null;
            return root.Deserialize<List<BaselineScriptLine>>(AiJson.Options)?.OrderBy(l => l.Order).ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
