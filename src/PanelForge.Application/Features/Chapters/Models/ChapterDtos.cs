using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Models;

public record ChapterDto(
    Guid Id,
    Guid SeriesId,
    decimal ChapterNumber,
    string? Title,
    DateOnly? TargetReleaseDate,
    long VersionVector,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    string? CreatedBy,
    int PagesCount,
    ChapterStatus Status = ChapterStatus.InProduction,
    DateTime? PublishedAt = null,
    string? Outline = null,
    bool IsScriptFrozen = false,
    DateTime? ScriptFrozenAt = null,
    Guid? ScriptFrozenById = null,
    // Ảnh bìa chương (null = FE dùng badge số tập); có ?v= theo nội dung, tải bằng fetch + Bearer
    string? CoverUrl = null,
    string? ScriptContentHash = null,
    // D12: vòng đời kịch bản Draft ↔ InReview → Frozen
    ScriptStatus ScriptStatus = ScriptStatus.Draft,
    DateTime? ScriptSubmittedAt = null,
    // Phiên bản đã gửi duyệt gần nhất và lần trước (so sánh từng dòng)
    Guid? LastSubmittedVersionId = null,
    Guid? PreviousSubmittedVersionId = null,
    bool IsHandedOff = false,
    DateTime? HandedOffAt = null,
    Guid? HandedOffById = null,
    Guid? FrozenScriptVersionId = null,
    // PG-3 (spec V3 §14): số trang mục tiêu, mặc định 20
    int TargetPageCount = 20
);

/// <summary>PUT /api/chapters/{id}: ChapterDto cộng các tuyến còn hẹn trả ở số chương cũ (N2, không tự sửa tuyến).</summary>
public sealed record UpdateChapterResultDto : ChapterDto
{
    public UpdateChapterResultDto(ChapterDto chapter, IReadOnlyList<ThreadRefDto> threadsPointingAtOldNumber) : base(chapter)
        => ThreadsPointingAtOldNumber = threadsPointingAtOldNumber;

    public IReadOnlyList<ThreadRefDto> ThreadsPointingAtOldNumber { get; init; }
}

public sealed record ThreadRefDto(Guid ThreadId, string Title);

public sealed record ChapterPageSummaryDto(
    Guid Id,
    int PageNumber,
    string LayoutFormat,
    int WidthPx,
    int HeightPx,
    int Dpi
);

public sealed record ChapterDetailDto(
    Guid Id,
    Guid SeriesId,
    decimal ChapterNumber,
    string? Title,
    DateOnly? TargetReleaseDate,
    long VersionVector,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    string? CreatedBy,
    IReadOnlyList<ChapterPageSummaryDto> Pages,
    ChapterStatus Status = ChapterStatus.InProduction,
    DateTime? PublishedAt = null,
    string? Outline = null,
    bool IsScriptFrozen = false,
    DateTime? ScriptFrozenAt = null,
    Guid? ScriptFrozenById = null,
    // Ảnh bìa chương (null = FE dùng badge số tập); có ?v= theo nội dung, tải bằng fetch + Bearer
    string? CoverUrl = null,
    string? ScriptContentHash = null,
    // D12: vòng đời kịch bản Draft ↔ InReview → Frozen
    ScriptStatus ScriptStatus = ScriptStatus.Draft,
    DateTime? ScriptSubmittedAt = null,
    // Phiên bản đã gửi duyệt gần nhất và lần trước (so sánh từng dòng)
    Guid? LastSubmittedVersionId = null,
    Guid? PreviousSubmittedVersionId = null,
    bool IsHandedOff = false,
    DateTime? HandedOffAt = null,
    Guid? HandedOffById = null,
    Guid? FrozenScriptVersionId = null,
    // PG-3 (spec V3 §14): số trang mục tiêu, mặc định 20
    int TargetPageCount = 20
);

public sealed record CreateChapterRequest(
    decimal ChapterNumber,
    string? Title = null,
    DateOnly? TargetReleaseDate = null,
    string? Outline = null,
    int? TargetPageCount = null
);

public sealed record UpdateChapterRequest(
    string? Title,
    DateOnly? TargetReleaseDate,
    bool IncrementVersion = false,
    string? Outline = null,
    long? ExpectedChapterVersion = null,
    decimal? ChapterNumber = null,
    int? TargetPageCount = null
);
