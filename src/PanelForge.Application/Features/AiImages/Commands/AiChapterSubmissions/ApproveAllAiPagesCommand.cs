using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.AiChapterSubmissions;

/// <summary>
/// Producer "Duyệt cả chương" (Plan 19 §6, quyết định 6): duyệt mọi trang còn chờ của chương đã nộp. Từ chối khi còn trang bị trả sửa
/// hoặc chưa đủ ảnh; bốn mắt (BR-06) như duyệt từng trang. Sau đó FE gọi duyệt chương (Gate 3) như thường; bàn giao vẫn là bước riêng.
/// </summary>
public sealed record ApproveAllAiPagesCommand(Guid ChapterId, Guid UserId)
    : IRequest<Result<IReadOnlyList<AiPageReviewStateDto>>>, ITransactionalCommand;

public sealed class ApproveAllAiPagesCommandHandler : IRequestHandler<ApproveAllAiPagesCommand, Result<IReadOnlyList<AiPageReviewStateDto>>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public ApproveAllAiPagesCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    private static Result<IReadOnlyList<AiPageReviewStateDto>> Fail(string message, string code) =>
        Result<IReadOnlyList<AiPageReviewStateDto>>.Failure(message, code);

    public async Task<Result<IReadOnlyList<AiPageReviewStateDto>>> Handle(ApproveAllAiPagesCommand cmd, CancellationToken ct)
    {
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
        if ((await AiChapterSubmissionRules.EvaluateAsync(_db, chapter.Id, ct)).State == AiChapterSubmissionState.Editing)
            return Fail("Editor chưa nộp chương này (hoặc đã rút về để chỉnh sửa).", ResultErrorCodes.AiChapterNotSubmitted);

        var pages = await AiPageReviewRules.EvaluateAsync(_db, series.Id, chapter.Id, ct);
        var blocked = pages.Where(p => p.State is not (AiPageState.AwaitingReview or AiPageState.Approved)).ToList();
        if (blocked.Count > 0)
            return Fail($"Trang {string.Join(", ", blocked.Select(p => p.PageNumber))} đang bị trả sửa hoặc chưa đủ ảnh; chưa duyệt cả chương được.",
                ResultErrorCodes.Conflict);
        var pending = pages.Where(p => p.State == AiPageState.AwaitingReview).ToList();
        if (pending.Any(p => p.ImageContributorIds.Contains(cmd.UserId)))
            return Fail("Bạn đã sinh hoặc chốt ảnh của chương này nên không tự duyệt được (BR-06).", ResultErrorCodes.Forbidden);

        foreach (var page in pending)
            _db.AiPageReviews.Add(AiPageReview.Create(series.WorkspaceId, series.Id, chapter.Id, page.PageId,
                AiPageReviewDecision.Approved, null, cmd.UserId));
        await AiTranslationRules.ApprovePagesAsync(_db, chapter.Id, pages.Select(p => p.PageId).ToList(), cmd.UserId, ct);
        _db.AuditLogs.Add(AuditLog.Create("AI_CHAPTER_PAGES_APPROVED", nameof(Chapter), chapter.Id.ToString(), series.WorkspaceId, cmd.UserId,
            changesJson: JsonSerializer.Serialize(new { ChapterId = chapter.Id, Approved = pending.Select(p => p.PageNumber) })));
        await _db.SaveChangesAsync(ct);

        var updated = await AiPageReviewRules.EvaluateAsync(_db, series.Id, chapter.Id, ct);
        return Result<IReadOnlyList<AiPageReviewStateDto>>.Success(updated.Select(AiPageReviewStateDto.From).ToList());
    }
}
