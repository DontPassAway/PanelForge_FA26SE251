using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.AiChapterSubmissions;

/// <summary>
/// Editor nộp cả chương ảnh AI cho Producer (Plan 19 §6, quyết định 3, 2026-12-06). Chỉ Editor của Series; Series bật AI; chương đang
/// sản xuất; mọi trang đã có ảnh chốt cho mọi panel, không còn ảnh đang sinh và không còn trang bị trả sửa chưa sửa. Sau khi nộp, ảnh của
/// chương bị khoá tới khi Editor bấm "Chỉnh sửa". Thông báo Producer; ghi một dòng nộp (chỉ thêm) và một dòng audit.
/// </summary>
public sealed record SubmitAiChapterCommand(Guid ChapterId, Guid UserId) : IRequest<Result<AiChapterSubmissionDto>>, ITransactionalCommand;

public sealed class SubmitAiChapterCommandHandler : IRequestHandler<SubmitAiChapterCommand, Result<AiChapterSubmissionDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;
    private readonly IPageRepository _pages;

    public SubmitAiChapterCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth, IPageRepository pages)
    {
        _db = db;
        _auth = auth;
        _pages = pages;
    }

    public async Task<Result<AiChapterSubmissionDto>> Handle(SubmitAiChapterCommand cmd, CancellationToken ct)
    {
        await _db.LockChapterAsync(cmd.ChapterId, ct);
        var access = await AiChapterSubmissionAccess.LoadForEditorAsync(_db, _auth, cmd.ChapterId, cmd.UserId, ct);
        if (!access.IsSuccess) return Result<AiChapterSubmissionDto>.Failure(access.ErrorMessage!, access.ErrorCode);
        var (chapter, series) = access.Value;

        var current = await AiChapterSubmissionRules.EvaluateAsync(_db, chapter.Id, ct);
        if (current.State != AiChapterSubmissionState.Editing)
            return Result<AiChapterSubmissionDto>.Failure("Chương đã nộp, đang chờ Producer duyệt.", ResultErrorCodes.AiChapterSubmitted);

        var pages = await AiPageReviewRules.EvaluateAsync(_db, series.Id, chapter.Id, ct);
        if (pages.Count == 0)
            return Result<AiChapterSubmissionDto>.Failure("Chương chưa có trang nào để nộp.", ResultErrorCodes.Conflict);
        var incomplete = pages.Where(p => p.State is AiPageState.Empty or AiPageState.InProgress).ToList();
        if (incomplete.Count > 0)
            return Result<AiChapterSubmissionDto>.Failure(
                $"Còn {incomplete.Count} trang chưa đủ ảnh chốt hoặc còn ảnh đang sinh (trang {string.Join(", ", incomplete.Select(p => p.PageNumber))}).",
                ResultErrorCodes.Conflict);
        var returned = pages.Where(p => p.State == AiPageState.ChangesRequested).ToList();
        if (returned.Count > 0)
            return Result<AiChapterSubmissionDto>.Failure(
                $"Producer đã trả sửa trang {string.Join(", ", returned.Select(p => p.PageNumber))}; chốt lại ảnh các trang này trước khi nộp.",
                ResultErrorCodes.Conflict);

        // Quyết định 2026-12-06 (lớp chữ tự động trước khi nộp): mọi dòng thoại / SFX đã neo panel phải có chữ, như cổng nộp Lettering
        if (await StageProgressRules.LetteringPagesBlockReasonAsync(_db, _pages, pages.Select(p => p.PageId).ToList(), ct) is { } lettering)
            return Result<AiChapterSubmissionDto>.Failure(lettering, ResultErrorCodes.Conflict);

        // Plan 19 §6.7: ngôn ngữ Producer đã mở phải dịch xong; nộp chương nộp luôn các trang bản dịch (trước khi chụp phiên bản trang)
        if (await AiTranslationRules.SubmitAsync(_db, _pages, chapter.Id, cmd.UserId, ct) is { } translation)
            return Result<AiChapterSubmissionDto>.Failure(translation, ResultErrorCodes.Conflict);

        var versions = await _pages.GetStreamVersionsAsync(pages.Select(p => p.PageId).ToList(), ct);
        var row = AiChapterSubmission.Create(series.WorkspaceId, series.Id, chapter.Id, AiChapterSubmissionAction.Submitted, cmd.UserId,
            JsonSerializer.Serialize(versions));
        _db.AiChapterSubmissions.Add(row);
        _db.AuditLogs.Add(AuditLog.Create("AI_CHAPTER_SUBMITTED", nameof(Chapter), chapter.Id.ToString(), series.WorkspaceId, cmd.UserId,
            changesJson: JsonSerializer.Serialize(new { ChapterId = chapter.Id, Pages = pages.Count,
                AwaitingReview = pages.Count(p => p.State == AiPageState.AwaitingReview) })));
        await AiChapterSubmissionRules.NotifyProducersAsync(_db, series.WorkspaceId, NotificationType.AiChapterSubmitted,
            $"Chương {chapter.ChapterNumber} đã nộp ảnh AI",
            $"Editor nộp {pages.Count} trang ảnh AI của chương {chapter.ChapterNumber} ({series.Title}) để duyệt.",
            series.Id, chapter.Id, ct);
        await _db.SaveChangesAsync(ct);

        return Result<AiChapterSubmissionDto>.Success(
            AiChapterSubmissionDto.From(chapter.Id, await AiChapterSubmissionRules.EvaluateAsync(_db, chapter.Id, ct)));
    }
}

/// <summary>
/// Editor bấm "Chỉnh sửa": rút chương đã nộp về để sửa ảnh, chữ và bản dịch (quyết định 4). Các quyết định duyệt trang cũ giữ nguyên và chỉ mất hiệu lực
/// ở trang nào Editor đổi ảnh sau đó (luật của <see cref="AiPageReviewRules"/>).
/// </summary>
public sealed record ReopenAiChapterCommand(Guid ChapterId, Guid UserId) : IRequest<Result<AiChapterSubmissionDto>>, ITransactionalCommand;

public sealed class ReopenAiChapterCommandHandler : IRequestHandler<ReopenAiChapterCommand, Result<AiChapterSubmissionDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public ReopenAiChapterCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<AiChapterSubmissionDto>> Handle(ReopenAiChapterCommand cmd, CancellationToken ct)
    {
        await _db.LockChapterAsync(cmd.ChapterId, ct);
        var access = await AiChapterSubmissionAccess.LoadForEditorAsync(_db, _auth, cmd.ChapterId, cmd.UserId, ct);
        if (!access.IsSuccess) return Result<AiChapterSubmissionDto>.Failure(access.ErrorMessage!, access.ErrorCode);
        var (chapter, series) = access.Value;

        if ((await AiChapterSubmissionRules.EvaluateAsync(_db, chapter.Id, ct)).State == AiChapterSubmissionState.Editing)
            return Result<AiChapterSubmissionDto>.Failure("Chương chưa nộp nên đang sửa được rồi.", ResultErrorCodes.AiChapterNotSubmitted);

        _db.AiChapterSubmissions.Add(AiChapterSubmission.Create(series.WorkspaceId, series.Id, chapter.Id,
            AiChapterSubmissionAction.Reopened, cmd.UserId));
        await AiTranslationRules.RecallAsync(_db, chapter.Id, cmd.UserId, ct);
        _db.AuditLogs.Add(AuditLog.Create("AI_CHAPTER_REOPENED", nameof(Chapter), chapter.Id.ToString(), series.WorkspaceId, cmd.UserId));
        await AiChapterSubmissionRules.NotifyProducersAsync(_db, series.WorkspaceId, NotificationType.AiChapterReopened,
            $"Chương {chapter.ChapterNumber} rút về chỉnh sửa",
            $"Editor rút chương {chapter.ChapterNumber} ({series.Title}) về để sửa ảnh / chữ; chờ Editor nộp lại rồi mới duyệt tiếp.",
            series.Id, chapter.Id, ct);
        await _db.SaveChangesAsync(ct);

        return Result<AiChapterSubmissionDto>.Success(
            AiChapterSubmissionDto.From(chapter.Id, await AiChapterSubmissionRules.EvaluateAsync(_db, chapter.Id, ct)));
    }
}

/// <summary>Trạng thái nộp của một chương: ai xem được tiến độ ảnh AI thì xem được.</summary>
public sealed record GetAiChapterSubmissionQuery(Guid ChapterId, Guid UserId) : IRequest<Result<AiChapterSubmissionDto>>;

public sealed class GetAiChapterSubmissionQueryHandler : IRequestHandler<GetAiChapterSubmissionQuery, Result<AiChapterSubmissionDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public GetAiChapterSubmissionQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<AiChapterSubmissionDto>> Handle(GetAiChapterSubmissionQuery q, CancellationToken ct)
    {
        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == q.ChapterId, ct);
        if (chapter is null) return Result<AiChapterSubmissionDto>.Failure("Chương không tồn tại.", ResultErrorCodes.NotFound);
        if (await _auth.GetSeriesMemberRoleAsync(q.UserId, chapter.SeriesId, ct) is null)
            return Result<AiChapterSubmissionDto>.Failure("Bạn không thuộc Series này.", ResultErrorCodes.Forbidden);
        return Result<AiChapterSubmissionDto>.Success(
            AiChapterSubmissionDto.From(chapter.Id, await AiChapterSubmissionRules.EvaluateAsync(_db, chapter.Id, ct)));
    }
}
