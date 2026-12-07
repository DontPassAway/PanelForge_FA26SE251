using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Models;

public sealed record AiPageReviewInfoDto(AiPageReviewDecision Decision, string? Note, Guid ReviewedByUserId, DateTime CreatedAt);

/// <summary>Một trang trong hàng chờ duyệt ảnh AI (Q45). <c>State</c>: Empty | InProgress | AwaitingReview | ChangesRequested | Approved.</summary>
public sealed record AiPageReviewStateDto(
    Guid ChapterId, Guid PageId, int PageNumber, int PanelsTotal, int PanelsChosen, int Running, DateTime? LastChosenAt,
    AiPageState State, AiPageReviewInfoDto? LatestReview)
{
    public static AiPageReviewStateDto From(AiPageStatus s) => new(s.ChapterId, s.PageId, s.PageNumber, s.PanelsTotal, s.PanelsChosen,
        s.Running, s.LastChosenAt, s.State,
        s.LatestReview is { } r ? new AiPageReviewInfoDto(r.Decision, r.Note, r.ReviewedByUserId, r.CreatedAt) : null);
}

/// <summary>Tiến độ ảnh AI của một chương trên bảng Series (màn "AI sinh ảnh" của Producer).</summary>
public sealed record AiChapterProgressDto(
    Guid ChapterId, decimal ChapterNumber, string? Title, ChapterStatus Status, int PagesTotal, int PanelsTotal, int PanelsChosen,
    int PagesAwaitingReview, int PagesChangesRequested, int PagesApproved,
    AiChapterSubmissionState SubmissionState = AiChapterSubmissionState.Editing, DateTime? SubmittedAt = null,
    ScriptStatus ScriptStatus = ScriptStatus.Draft);

/// <summary>Trạng thái nộp chương ảnh AI: Editing | Submitted | Returned (Plan 19 §6).</summary>
public sealed record AiChapterSubmissionDto(Guid ChapterId, AiChapterSubmissionState State, Guid? SubmittedByUserId, DateTime? SubmittedAt)
{
    public static AiChapterSubmissionDto From(Guid chapterId, AiChapterSubmissionInfo s) =>
        new(chapterId, s.State, s.SubmittedByUserId, s.SubmittedAt);
}

/// <summary>Body duyệt / trả sửa ảnh AI của một trang. Trả sửa bắt buộc có <c>Note</c>.</summary>
public sealed record ReviewAiPageRequest(AiPageReviewDecision Decision, string? Note);
