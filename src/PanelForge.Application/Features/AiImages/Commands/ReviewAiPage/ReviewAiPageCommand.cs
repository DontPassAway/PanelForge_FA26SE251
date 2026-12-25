using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiImages.Commands.AiChapterSubmissions;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.ReviewAiPage;

/// <summary>
/// Producer duyệt hoặc trả sửa ảnh AI của một trang (Q45 / Plan 19 §2.6). Chỉ Producer của Studio; Series phải bật AI; chương đang
/// sản xuất. Duyệt cần mọi panel của trang đã có ảnh chốt và không còn nháp đang sinh. Bốn mắt (BR-06): người đã sinh hoặc chốt ảnh
/// hiện hành của trang không tự duyệt được. Ghi thêm một dòng quyết định (chỉ thêm) và một dòng audit.
/// </summary>
public sealed record ReviewAiPageCommand(Guid ChapterId, Guid PageId, Guid UserId, AiPageReviewDecision Decision, string? Note)
    : IRequest<Result<AiPageReviewStateDto>>, ITransactionalCommand;

public sealed class ReviewAiPageCommandHandler : IRequestHandler<ReviewAiPageCommand, Result<AiPageReviewStateDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public ReviewAiPageCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    private static Result<AiPageReviewStateDto> Fail(string message, string code) => AiRunHelpers.Fail<AiPageReviewStateDto>(message, code);

    public async Task<Result<AiPageReviewStateDto>> Handle(ReviewAiPageCommand cmd, CancellationToken ct)
    {
        if (!Enum.IsDefined(cmd.Decision))
            return Fail("decision phải là Approved hoặc ChangesRequested.", ResultErrorCodes.Validation);
        var note = string.IsNullOrWhiteSpace(cmd.Note) ? null : cmd.Note.Trim();
        if (cmd.Decision == AiPageReviewDecision.ChangesRequested && note is null)
            return Fail("Trả sửa cần ghi lý do để Editor biết sửa gì.", ResultErrorCodes.Validation);
        if (note is { Length: > AiPageReview.MaxNoteLength })
            return Fail($"Ghi chú tối đa {AiPageReview.MaxNoteLength} ký tự.", ResultErrorCodes.Validation);

        await _db.LockChapterAsync(cmd.ChapterId, ct);
        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail("Chương không tồn tại.", ResultErrorCodes.NotFound);
        var series = await _db.Series.AsNoTracking().FirstAsync(s => s.Id == chapter.SeriesId, ct);
        if (!await _auth.IsOwnerOrProducerAsync(cmd.UserId, series.WorkspaceId, ct))
            return Fail("Chỉ Producer duyệt ảnh AI.", ResultErrorCodes.Forbidden);
        if (series.AiImageLevel == AiImageLevel.Off)
            return Fail("AI sinh ảnh đang tắt cho Series này.", ResultErrorCodes.AiDisabled);
        if (chapter.Status != ChapterStatus.InProduction)
            return Fail($"Chương đang ở trạng thái {chapter.Status}; chỉ duyệt ảnh AI khi chương đang sản xuất.", ResultErrorCodes.Conflict);
        if (await AiChapterSubmissionAccess.GridDeniedReasonAsync(_db, chapter.Id, ct) is { } grid)
            return Fail(grid, ResultErrorCodes.Conflict);

        var submission = await AiChapterSubmissionRules.EvaluateAsync(_db, chapter.Id, ct);
        if (submission.State == AiChapterSubmissionState.Editing)
            return Fail("Editor chưa nộp chương này (hoặc đã rút về để chỉnh sửa); chỉ duyệt khi chương đã được nộp.",
                ResultErrorCodes.AiChapterNotSubmitted);

        var page = (await AiPageReviewRules.EvaluateAsync(_db, series.Id, chapter.Id, ct)).FirstOrDefault(p => p.PageId == cmd.PageId);
        if (page is null) return Fail("Trang không thuộc chương này.", ResultErrorCodes.NotFound);
        if (page.State is AiPageState.Empty or AiPageState.InProgress && cmd.Decision == AiPageReviewDecision.Approved)
            return Fail($"Trang {page.PageNumber} còn {page.PanelsTotal - page.PanelsChosen} panel chưa có ảnh chốt"
                        + (page.Running > 0 ? $" và {page.Running} ảnh đang sinh" : "") + ", chưa duyệt được.", ResultErrorCodes.Conflict);
        if (page.State == AiPageState.Empty)
            return Fail($"Trang {page.PageNumber} chưa có ảnh AI nào để trả sửa.", ResultErrorCodes.Conflict);
        if (page.ImageContributorIds.Contains(cmd.UserId))
            return Fail("Bạn đã sinh hoặc chốt ảnh của trang này nên không tự duyệt được (BR-06).", ResultErrorCodes.Forbidden);

        var review = AiPageReview.Create(series.WorkspaceId, series.Id, chapter.Id, page.PageId, cmd.Decision, note, cmd.UserId);
        _db.AiPageReviews.Add(review);
        _db.AuditLogs.Add(AuditLog.Create(
            cmd.Decision == AiPageReviewDecision.Approved ? "AI_PAGE_APPROVED" : "AI_PAGE_CHANGES_REQUESTED",
            nameof(AiPageReview), review.Id.ToString(), series.WorkspaceId, cmd.UserId,
            changesJson: JsonSerializer.Serialize(new { chapter.Id, page.PageId, page.PageNumber, Decision = cmd.Decision.ToString() }),
            details: note));
        // Plan 19 §6.7: duyệt trang AI = duyệt luôn bản dịch đang chờ của trang này; trả sửa thì Editor rút chương về để sửa
        if (cmd.Decision == AiPageReviewDecision.Approved)
            await AiTranslationRules.ApprovePagesAsync(_db, chapter.Id, [page.PageId], cmd.UserId, ct);
        if (cmd.Decision == AiPageReviewDecision.ChangesRequested && submission.SubmittedByUserId is { } editorId)
            _db.Notifications.Add(Notification.Create(editorId, NotificationType.AiPageReturned,
                $"Trang {page.PageNumber} bị trả sửa",
                $"Producer trả sửa ảnh AI trang {page.PageNumber} chương {chapter.ChapterNumber}: {note}",
                chapterId: chapter.Id, seriesId: series.Id));
        await _db.SaveChangesAsync(ct);

        var updated = (await AiPageReviewRules.EvaluateAsync(_db, series.Id, chapter.Id, ct)).First(p => p.PageId == page.PageId);
        return Result<AiPageReviewStateDto>.Success(AiPageReviewStateDto.From(updated));
    }
}
