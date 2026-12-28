using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

public class Series : BaseEntity
{
    public Guid WorkspaceId { get; private set; }
    public Guid? PipelineDefinitionId { get; private set; }
    public string Title { get; private set; } = default!;
    public string? Synopsis { get; private set; }
    /// <summary>Metadata phát hành: giới thiệu một câu; null = chưa có.</summary>
    public string? Logline { get; private set; }
    /// <summary>Metadata phát hành: câu quảng bá; null = chưa có.</summary>
    public string? Teaser { get; private set; }
    /// <summary>Metadata phát hành: độ tuổi (All, 13+, 16+, 18+); null = chưa có.</summary>
    public string? AgeRating { get; private set; }
    /// <summary>V1.2: story arc của Series (Producer/Writer ghi), đưa vào input Writer Agent.</summary>
    public string? StoryArc { get; private set; }
    public ReadingDirection ReadingDirection { get; private set; }
    public ReaderLayout ReaderLayout { get; private set; }
    /// <summary>Chuỗi rỗng = chưa chọn (Series Writer tạo ở không gian viết riêng chỉ có tên).</summary>
    public string Genre { get; private set; } = "Action";
    public string Format { get; private set; } = "Manga";
    public string? ReleaseScheduleJson { get; private set; }
    /// <summary>SHA-256 ảnh bìa hiện tại (file trên kho asset theo hash); null = chưa có bìa.</summary>
    public string? CoverImageSha256 { get; private set; }
    /// <summary>SHA-256 avatar vuông của Series (nhận diện trong danh sách/breadcrumb); độc lập với bìa dọc.</summary>
    public string? AvatarImageSha256 { get; private set; }
    /// <summary>SHA-256 banner ngang (~3:1) đầu Series Dashboard; độc lập với bìa dọc và avatar.</summary>
    public string? BannerImageSha256 { get; private set; }
    /// <summary>Producer đánh dấu bộ truyện đã hoàn thành (Reader thấy "Hoàn thành" thay vì "Đang ra").</summary>
    public bool IsCompleted { get; private set; }

    /// <summary>Cho phép một người vừa vẽ Concept vừa khoá Canon (nới lỏng BR-06 cho solo-creator, mặc định false).</summary>
    public bool AllowSoloCreatorReview { get; private set; }
    /// <summary>Plan 28 Q8: Producer bật/tắt AI (viết, dịch, gợi ý) cho riêng Series này. Mặc định bật.</summary>
    public bool AiEnabled { get; private set; } = true;
    public int AiTriesPerPageStage { get; private set; } = 5;
    /// <summary>Mức AI sinh ảnh của Series (Tắt / Chỉ gợi ý / Nháp theo bước); Producer đặt, mặc định Tắt.</summary>
    public AiImageLevel AiImageLevel { get; private set; } = AiImageLevel.Off;
    /// <summary>Bài nộp có ảnh AI ở bước không cổng duyệt: giữ chờ duyệt (mặc định) hay cho qua kèm dấu (TASK-425.22).</summary>
    public AiReviewMode AiReviewMode { get; private set; } = AiReviewMode.HoldForReview;
    /// <summary>
    /// TASK-425.34: model ảnh ghim cho Series (ghim lúc có ảnh AI đầu tiên) để phong cách không trôi khi Admin đổi model của Studio.
    /// Null = chưa ghim. Producer bỏ ghim thì ảnh kế tiếp ghim lại theo model hiện tại.
    /// </summary>
    public string? AiImageProvider { get; private set; }
    public string? AiImageModel { get; private set; }
    public string? AiImageFallbackModel { get; private set; }

    /// <summary>TASK-53: kiểu màu chọn lúc tạo Series (đen trắng, màu mọi trang, màu N trang đầu mỗi chương).</summary>
    public SeriesColorMode ColorMode { get; private set; } = SeriesColorMode.Monochrome;
    /// <summary>Số trang đầu mỗi chương được tô màu khi <see cref="ColorMode"/> là ColorFirstPages; null ở kiểu khác.</summary>
    public int? ColorFirstPageCount { get; private set; }

    public const int MaxColorFirstPageCount = 100;

    /// <summary>Ngôn ngữ kịch bản gốc (BR-34), luôn là 'vi' (Q49c).</summary>
    public string OriginalLanguage { get; private set; } = ContentLanguages.Original;

    /// <summary>Các ngôn ngữ phát hành (BR-34): cố định Việt, Anh, Nhật cho mọi Series (quyết định 2026-12-10).</summary>
    public List<string> ReleaseLanguages { get; private set; } = [.. ContentLanguages.All];

    /// <summary>Spec V3 §15: CoProduced = bản sao nhập từ Series viết riêng của <see cref="OriginAuthorUserId"/> (COL-07).</summary>
    public SeriesOwnershipMode OwnershipMode { get; private set; } = SeriesOwnershipMode.Studio;
    /// <summary>Series nguyên tác trong không gian viết riêng; bản gốc không đổi khi Studio làm việc (COL-03).</summary>
    public Guid? SourceSeriesId { get; private set; }
    public Guid? OriginAuthorUserId { get; private set; }

    public StudioWorkspace Workspace { get; private set; } = default!;
    public SeriesBible? Bible { get; private set; }
    public PipelineDefinition? PipelineDefinition { get; private set; }

    public ICollection<Chapter> Chapters { get; private set; } = [];
    public ICollection<SeriesMember> Members { get; private set; } = [];

    private Series() { }

    public static Series Create(
        Guid workspaceId,
        string title,
        ReadingDirection readingDirection,
        string? synopsis = null,
        string genre = "Action",
        string format = "Manga",
        string? releaseScheduleJson = null,
        ReaderLayout readerLayout = ReaderLayout.Paged)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        return new Series
        {
            WorkspaceId = workspaceId,
            Title = title.Trim(),
            Synopsis = string.IsNullOrWhiteSpace(synopsis) ? null : synopsis.Trim(),
            ReadingDirection = readingDirection,
            ReaderLayout = readerLayout,
            Genre = genre?.Trim() ?? "",
            Format = string.IsNullOrWhiteSpace(format) ? "Manga" : format.Trim(),
            ReleaseScheduleJson = releaseScheduleJson?.Trim()
        };
    }

    /// <summary>COL-04: Series CoProduced trong Studio, chép phần chữ của nguyên tác (không ảnh, không thiết lập AI).
    /// Hướng đọc do Producer chọn khi nhận, không lấy từ nguyên tác (COL-19).</summary>
    public static Series CreateCoProduced(
        Series source, Guid studioWorkspaceId, Guid originAuthorUserId, ReadingDirection readingDirection)
    {
        var series = Create(studioWorkspaceId, source.Title, readingDirection, source.Synopsis,
            source.Genre, source.Format, readerLayout: source.ReaderLayout);
        series.Logline = source.Logline;
        series.Teaser = source.Teaser;
        series.AgeRating = source.AgeRating;
        series.StoryArc = source.StoryArc;
        series.ColorMode = source.ColorMode;
        series.ColorFirstPageCount = source.ColorFirstPageCount;
        series.OwnershipMode = SeriesOwnershipMode.CoProduced;
        series.SourceSeriesId = source.Id;
        series.OriginAuthorUserId = originAuthorUserId;
        return series;
    }

    /// <summary>
    /// Có chương thì hướng đọc đã định thứ tự khung nên khoá. Series nhập từ Writer luôn có chương ngay khi vào Studio, nên chỉ
    /// khoá khi một chương đã qua Gate 1 (COL-19). Cần nạp <see cref="Chapters"/>.
    /// </summary>
    public bool IsReadingDirectionLocked =>
        OwnershipMode == SeriesOwnershipMode.CoProduced ? Chapters.Any(c => c.IsScriptFrozen) : Chapters.Count > 0;

    /// <summary>MK-3 / X9: nhắc Producer khi chương ở Kho kịch bản quá N ngày; 0 là tắt.</summary>
    public int ScriptPoolReminderDays { get; private set; } = DefaultScriptPoolReminderDays;
    public const int DefaultScriptPoolReminderDays = 7;
    public const int MaxScriptPoolReminderDays = 365;

    public void SetScriptPoolReminderDays(int days)
    {
        if (days is < 0 or > MaxScriptPoolReminderDays)
            throw new ArgumentException($"Số ngày nhắc phải từ 0 đến {MaxScriptPoolReminderDays}.", nameof(days));
        if (ScriptPoolReminderDays == days) return;
        ScriptPoolReminderDays = days;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>SWS-D15: phạm vi khoá Duyệt.</summary>
    public ReviewerLockPolicy ReviewerLockPolicy { get; private set; } = ReviewerLockPolicy.SeriesScoped;
    /// <summary>SWS-D17: ngưỡng nhắc việc theo nhịp ra chương.</summary>
    public SlaPreset SlaPreset { get; private set; } = SlaPreset.Monthly;

    public void SetSchedulePolicy(ReviewerLockPolicy reviewerLockPolicy, SlaPreset slaPreset)
    {
        if (!Enum.IsDefined(reviewerLockPolicy)) throw new ArgumentOutOfRangeException(nameof(reviewerLockPolicy));
        if (!Enum.IsDefined(slaPreset)) throw new ArgumentOutOfRangeException(nameof(slaPreset));
        if (ReviewerLockPolicy == reviewerLockPolicy && SlaPreset == slaPreset) return;
        ReviewerLockPolicy = reviewerLockPolicy;
        SlaPreset = slaPreset;
        UpdatedAt = DateTime.UtcNow;
    }

    public void SetCompleted(bool isCompleted)
    {
        if (IsCompleted == isCompleted) return;
        IsCompleted = isCompleted;
        UpdatedAt = DateTime.UtcNow;
    }

    public void SetColorMode(SeriesColorMode mode, int? firstPageCount = null)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentException($"Kiểu màu '{mode}' không hợp lệ.", nameof(mode));
        if (mode == SeriesColorMode.ColorFirstPages
            && firstPageCount is not (>= 1 and <= MaxColorFirstPageCount))
            throw new ArgumentException(
                $"Kiểu màu vài trang đầu cần số trang màu từ 1 đến {MaxColorFirstPageCount}.", nameof(firstPageCount));

        ColorMode = mode;
        ColorFirstPageCount = mode == SeriesColorMode.ColorFirstPages ? firstPageCount : null;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Trang số <paramref name="pageNumber"/> của một chương có việc Color không (Color của pipeline vẫn phải bật).</summary>
    public bool IsColorPage(int pageNumber) => ColorMode switch
    {
        SeriesColorMode.Monochrome => false,
        SeriesColorMode.ColorFirstPages => pageNumber <= (ColorFirstPageCount ?? 0),
        _ => true
    };

    public void SetAiTriesPerPageStage(int value)
    {
        if (value is < 1 or > 50) throw new ArgumentOutOfRangeException(nameof(value));
        if (AiTriesPerPageStage == value) return;
        AiTriesPerPageStage = value;
        UpdatedAt = DateTime.UtcNow;
    }

    public void SetAiImageLevel(AiImageLevel level)
    {
        if (!Enum.IsDefined(level)) throw new ArgumentException($"Mức AI sinh ảnh '{level}' không hợp lệ.", nameof(level));
        if (AiImageLevel == level) return;
        AiImageLevel = level;
        UpdatedAt = DateTime.UtcNow;
    }

    public void PinAiImageModel(string provider, string model, string? fallbackModel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        AiImageProvider = provider;
        AiImageModel = model;
        AiImageFallbackModel = string.IsNullOrWhiteSpace(fallbackModel) || fallbackModel == model ? null : fallbackModel;
        UpdatedAt = DateTime.UtcNow;
    }

    public void ClearAiImageModelPin()
    {
        if (AiImageModel is null) return;
        AiImageProvider = AiImageModel = AiImageFallbackModel = null;
        UpdatedAt = DateTime.UtcNow;
    }

    public void SetAiReviewMode(AiReviewMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentException($"Chế độ duyệt ảnh AI '{mode}' không hợp lệ.", nameof(mode));
        if (AiReviewMode == mode) return;
        AiReviewMode = mode;
        UpdatedAt = DateTime.UtcNow;
    }

    public void SetAiEnabled(bool enabled)
    {
        if (AiEnabled == enabled) return;
        AiEnabled = enabled;
        UpdatedAt = DateTime.UtcNow;
    }

    public void SetAllowSoloCreatorReview(bool allowSoloCreatorReview)
    {
        if (AllowSoloCreatorReview == allowSoloCreatorReview) return;
        AllowSoloCreatorReview = allowSoloCreatorReview;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Đặt danh sách ngôn ngữ phát hành (BR-34). Ngôn ngữ gốc cố định là tiếng Việt (Q49c). Không còn API cho Producer đổi.</summary>
    public void SetLanguages(string originalLanguage, IEnumerable<string> releaseLanguages)
    {
        var original = ContentLanguages.Normalize(originalLanguage)
            ?? throw new ArgumentException($"Ngôn ngữ gốc '{originalLanguage}' không thuộc ContentLanguages.", nameof(originalLanguage));
        if (original != ContentLanguages.Original)
            throw new ArgumentException(
                $"Ngôn ngữ gốc của Series cố định là '{ContentLanguages.Original}'; '{original}' chỉ là ngôn ngữ dịch.",
                nameof(originalLanguage));

        var releases = new List<string>();
        foreach (var l in releaseLanguages)
        {
            var code = ContentLanguages.Normalize(l)
                ?? throw new ArgumentException($"Ngôn ngữ phát hành '{l}' không thuộc ContentLanguages.", nameof(releaseLanguages));
            if (!releases.Contains(code))
                releases.Add(code);
        }

        if (!releases.Contains(original))
            releases.Insert(0, original);

        OriginalLanguage = original;
        ReleaseLanguages = releases;
        UpdatedAt = DateTime.UtcNow;
    }

    public void UpdateDetails(
        string title,
        string? synopsis,
        ReadingDirection readingDirection,
        string? genre = null,
        string? format = null,
        string? releaseScheduleJson = null,
        string? storyArc = null,
        ReaderLayout? readerLayout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        Title = title.Trim();
        if (storyArc != null) StoryArc = string.IsNullOrWhiteSpace(storyArc) ? null : storyArc.Trim();
        Synopsis = string.IsNullOrWhiteSpace(synopsis) ? null : synopsis.Trim();
        ReadingDirection = readingDirection;
        if (readerLayout is { } layout) ReaderLayout = layout;
        if (!string.IsNullOrWhiteSpace(genre)) Genre = genre.Trim();
        if (!string.IsNullOrWhiteSpace(format)) Format = format.Trim();
        if (releaseScheduleJson != null) ReleaseScheduleJson = releaseScheduleJson.Trim();
    }

    /// <summary>Ghi metadata phát hành sau khi người có quyền chấp nhận đề xuất.</summary>
    public void SetReleaseMetadata(string logline, string teaser, string ageRating)
    {
        Logline = logline.Trim();
        Teaser = teaser.Trim();
        AgeRating = ageRating.Trim();
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Producer/Writer ghi story arc của Series; chuỗi rỗng = xoá.</summary>
    public void SetStoryArc(string? storyArc) => StoryArc = string.IsNullOrWhiteSpace(storyArc) ? null : storyArc.Trim();

    /// <summary>Producer đặt / xoá ảnh bìa (null = xoá).</summary>
    public void SetCover(string? sha256) => CoverImageSha256 = sha256;

    /// <summary>Producer đặt / xoá avatar Series (null = xoá).</summary>
    public void SetAvatar(string? sha256) => AvatarImageSha256 = sha256;

    /// <summary>Producer đặt / xoá banner Series (null = xoá).</summary>
    public void SetBanner(string? sha256) => BannerImageSha256 = sha256;

    public void AttachBible(SeriesBible bible)
    {
        ArgumentNullException.ThrowIfNull(bible);
        Bible = bible;
    }

    public void SetPipelineDefinition(Guid? pipelineDefinitionId) => PipelineDefinitionId = pipelineDefinitionId;
}
