using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Series.Models;

public sealed record SeriesDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    string? Synopsis,
    ReadingDirection ReadingDirection,
    Guid? PipelineDefinitionId,
    string Genre,
    string Format,
    string? ReleaseScheduleJson,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    string? CreatedBy,
    int ChaptersCount,
    string? StoryArc = null,
    string? CoverUrl = null,
    string? AvatarUrl = null,
    string? BannerUrl = null,
    bool IsCompleted = false,
    string OriginalLanguage = ContentLanguages.Original,
    IReadOnlyList<string>? ReleaseLanguages = null,
    bool AllowSoloCreatorReview = false,
    WorkspaceRole? CurrentUserRole = null,
    AiImageLevel AiImageLevel = AiImageLevel.Off,
    AiReviewMode AiReviewMode = AiReviewMode.HoldForReview,
    SeriesColorMode ColorMode = SeriesColorMode.Monochrome,
    int? ColorFirstPageCount = null,
    ReaderLayout ReaderLayout = ReaderLayout.Paged,
    bool AiEnabled = true,
    SeriesOwnershipMode OwnershipMode = SeriesOwnershipMode.Studio,
    Guid? SourceSeriesId = null,
    /// <summary>COL-07: tên Writer nguyên tác của Series CoProduced.</summary>
    string? OriginAuthorName = null,
    /// <summary>COL-16: người gọi sửa được tên, giới thiệu, ảnh của Series.</summary>
    bool CanEditBasics = false,
    int AiTriesPerPageStage = 5,
    bool ReadingDirectionLocked = false,
    ReviewerLockPolicy ReviewerLockPolicy = ReviewerLockPolicy.SeriesScoped,
    SlaPreset SlaPreset = SlaPreset.Monthly
);

public sealed record SeriesChapterSummaryDto(
    Guid Id,
    decimal ChapterNumber,
    string? Title,
    DateOnly? TargetReleaseDate,
    long VersionVector,
    DateTime CreatedAt
);

public sealed record SeriesDetailDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    string? Synopsis,
    ReadingDirection ReadingDirection,
    Guid? PipelineDefinitionId,
    Guid? BibleId,
    string Genre,
    string Format,
    string? ReleaseScheduleJson,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    string? CreatedBy,
    IReadOnlyList<SeriesChapterSummaryDto> Chapters,
    string? StoryArc = null,
    string? CoverUrl = null,
    string? AvatarUrl = null,
    string? BannerUrl = null,
    string OriginalLanguage = ContentLanguages.Original,
    IReadOnlyList<string>? ReleaseLanguages = null,
    string? Logline = null,
    string? Teaser = null,
    string? AgeRating = null,
    bool AllowSoloCreatorReview = false,
    AiImageLevel AiImageLevel = AiImageLevel.Off,
    AiReviewMode AiReviewMode = AiReviewMode.HoldForReview,
    /// <summary>Spec D10: vai trò của người gọi trong Series (Producer của Studio = Producer; chưa gán = null).</summary>
    WorkspaceRole? CurrentUserRole = null,
    /// <summary>TASK-425.33: loại gói và số ngày lưu log của khoá sinh ảnh Studio đang dùng, hiện cạnh công tắc AI của Series.</summary>
    AiKeyDataUse AiImageKeyDataUse = AiKeyDataUse.Unknown,
    int? AiImageKeyLogRetentionDays = null,
    /// <summary>Plan 24: Administrator đã tắt sinh ảnh AI cho mọi Studio. Giao diện khoá công tắc AI ảnh của Series.</summary>
    bool AiImageDisabledByAdmin = false,
    /// <summary>TASK-425.34: model ảnh đã ghim cho Series (ghim ở ảnh AI đầu tiên); null = chưa ghim.</summary>
    string? AiImageProvider = null,
    string? AiImageModel = null,
    string? AiImageFallbackModel = null,
    /// <summary>TASK-53: kiểu màu của Series; số trang màu đầu mỗi chương khi là ColorFirstPages.</summary>
    SeriesColorMode ColorMode = SeriesColorMode.Monochrome,
    int? ColorFirstPageCount = null,
    /// <summary>Cách trình đọc hiển thị (trang | cuộn dọc); tách khỏi hướng sản xuất ReadingDirection.</summary>
    ReaderLayout ReaderLayout = ReaderLayout.Paged,
    /// <summary>Plan 28 Q8: AI của Series đang bật.</summary>
    bool AiEnabled = true,
    SeriesOwnershipMode OwnershipMode = SeriesOwnershipMode.Studio,
    Guid? SourceSeriesId = null,
    /// <summary>COL-07: tên Writer nguyên tác của Series CoProduced.</summary>
    string? OriginAuthorName = null,
    /// <summary>COL-16: người gọi sửa được tên, giới thiệu, ảnh của Series.</summary>
    bool CanEditBasics = false,
    int AiTriesPerPageStage = 5,
    /// <summary>Plan 41: loại việc người gọi từng giữ ở Series (chọn bàn làm việc). Thay dần <see cref="CurrentUserRole"/>.</summary>
    IReadOnlyList<WorkType>? CurrentUserWorkTypes = null,
    ReviewerLockPolicy ReviewerLockPolicy = ReviewerLockPolicy.SeriesScoped,
    SlaPreset SlaPreset = SlaPreset.Monthly
);

public sealed record CreateSeriesRequest(
    string Title,
    string? Format = "MANGA",
    ReadingDirection? ReadingDirection = null,
    string? Synopsis = null,
    string? Genre = null,
    string? StoryArc = null,
    AiImageLevel AiImageLevel = AiImageLevel.Off,
    SeriesColorMode? ColorMode = null,
    int? ColorFirstPageCount = null,
    ReaderLayout? ReaderLayout = null
);

public sealed record UpdateSeriesRequest(
    string Title,
    string? Synopsis,
    ReadingDirection ReadingDirection,
    string? Genre = null,
    string? Format = null,
    string? ReleaseScheduleJson = null,
    string? StoryArc = null,
    bool? IsCompleted = null,
    bool? AllowSoloCreatorReview = null,
    /// <summary>Mức AI sinh ảnh của Series (Off | SuggestOnly | DraftPerStep); null = giữ nguyên.</summary>
    AiImageLevel? AiImageLevel = null,
    /// <summary>Bài nộp có ảnh AI ở bước không cổng duyệt (HoldForReview | PassWithMark); null = giữ nguyên.</summary>
    AiReviewMode? AiReviewMode = null,
    /// <summary>TASK-425.34: true = bỏ ghim model ảnh; ảnh AI kế tiếp ghim theo model hiện tại của Studio (phong cách có thể đổi).</summary>
    bool ResetAiImageModelPin = false,
    /// <summary>TASK-36: kiểu màu mới; null = giữ nguyên. ColorFirstPages cần ColorFirstPageCount 1..100.</summary>
    SeriesColorMode? ColorMode = null,
    int? ColorFirstPageCount = null,
    /// <summary>Kiểu hiển thị cho người đọc; null = giữ nguyên.</summary>
    ReaderLayout? ReaderLayout = null,
    /// <summary>Plan 28 Q8: bật/tắt AI cho Series; null = giữ nguyên.</summary>
    bool? AiEnabled = null,
    int? AiTriesPerPageStage = null
);
