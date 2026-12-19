using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Assets;

/// <summary>
/// Một lần dùng Asset làm artwork của một Page ở một Stage (BR-13). Đây cũng là phiên bản artwork: chỉ thêm, không sửa
/// hay xoá, nên lịch sử các lần tải lên được giữ nguyên (BR-01). <see cref="VersionNumber"/> tăng dần theo (Page, Panel, Stage).
/// </summary>
public class AssetReference : BaseEntity
{
    public Guid AssetId { get; private set; }
    public Guid WorkspaceId { get; private set; }
    public Guid ChapterId { get; private set; }
    public Guid PageId { get; private set; }
    /// <summary>Panel mà ảnh này dành cho (Artist upload theo khung); null = artwork của cả Page.</summary>
    public Guid? PanelId { get; private set; }
    public Guid PipelineStageId { get; private set; }
    public int VersionNumber { get; private set; }
    /// <summary>Mã loại Element mà Artist khai báo cho layer này (vd ARTWORK_LAYER); null = không khai báo.</summary>
    public string? LayerType { get; private set; }
    public string FileName { get; private set; } = default!;
    public Guid UploadedByUserId { get; private set; }
    /// <summary>
    /// Đề xuất AI (AiSuggestion) mà ảnh này lấy nguyên từ "Dùng ảnh này"; null = người tải lên. Là truy vết nguồn AI của version
    /// (cờ AI theo trang, dấu "AI chưa sửa"), không đổi sau khi tạo.
    /// </summary>
    public Guid? SourceAiSuggestionId { get; private set; }
    /// <summary>Nháp ảnh AI (AiImageDraft) mà ảnh này lấy nguyên từ "Dùng"; null = không phải nháp AI. Không đổi sau khi tạo.</summary>
    public Guid? SourceAiImageDraftId { get; private set; }

    /// <summary>
    /// Các nháp ảnh AI người tải lên đã "Tải PNG gốc" trước lần tải lên này (TASK-425.27). Khác <see cref="SourceAiImageDraftId"/>:
    /// đây là bản người tải lên (thường đã sửa), không phải ảnh AI dùng nguyên, nên không tính "AI chưa sửa". Không đổi sau khi tạo.
    /// </summary>
    public List<Guid> AiDownloadDraftIds { get; private set; } = [];
    /// <summary>Người tải lên khai báo "Tôi không dùng ảnh AI đã tải": không tính dòng AI, chỉ để dấu nhỏ cho Editor kiểm.</summary>
    public bool AiDownloadDeclined { get; private set; }
    /// <summary>Đã đối chiếu SHA-256 của artwork với nháp AI. Bản cũ chưa kiểm tra có giá trị false.</summary>
    public bool AiDraftHashChecked { get; private set; }

    /// <summary>
    /// Editor/Producer đã gỡ dấu "dựa trên AI" / "từng tải AI" của version này khi duyệt (TASK-425.28, KE_HOACH mục 4, 7): ghi một lần,
    /// không gỡ ngược. Version đã gỡ không còn tính dòng AI (luật 2, cờ trang, nhãn IPTC). Ảnh AI dùng nguyên thì không gỡ được.
    /// </summary>
    public Guid? AiMarkClearedByUserId { get; private set; }
    public DateTime? AiMarkClearedAt { get; private set; }
    /// <summary>
    /// Khai báo "Bản này có giữ nền AI không?" lúc nộp bước vẽ cuối có điểm ảnh vào bản cuối, cho panel từng dùng ảnh "chỉ nền" AI
    /// (TASK-425.29, KE_HOACH mục 4). null = chưa hỏi. Ghi một lần cùng người trả lời và thời điểm; version mới thì hỏi lại.
    /// Chỉ tính khi là version hiện hành (cờ trang HasAiInFinal), không vào dòng AI <see cref="HasAiLineage"/>.
    /// </summary>
    public bool? AiBackgroundKept { get; private set; }
    public Guid? AiBackgroundAnsweredByUserId { get; private set; }
    public DateTime? AiBackgroundAnsweredAt { get; private set; }

    /// <summary>Version lấy nguyên từ ảnh AI (đề xuất thumbnail hoặc nháp ảnh AI).</summary>
    public bool IsAiSourced => SourceAiSuggestionId is not null || SourceAiImageDraftId is not null;
    /// <summary>Có dòng AI: lấy nguyên từ AI, hoặc tải lên sau khi tải ảnh AI gốc mà không khai báo không dùng.</summary>
    public bool HasAiLineage => IsAiSourced || (AiDownloadDraftIds.Count > 0 && !AiDownloadDeclined && AiMarkClearedAt is null);
    /// <summary>Còn dấu tải AI Editor gỡ được: bản người tải lên sau "Tải PNG gốc" (dù có khai báo không dùng), chưa gỡ.</summary>
    public bool CanClearAiMark => !IsAiSourced && AiDownloadDraftIds.Count > 0 && AiMarkClearedAt is null;

    private AssetReference() { }

    /// <summary>Ghi kết quả đã đối chiếu trước khi lưu phiên bản artwork mới.</summary>
    public void MarkAiDraftHashChecked() => AiDraftHashChecked = true;

    public static AssetReference Create(
        Guid assetId, Guid workspaceId, Guid chapterId, Guid pageId, Guid pipelineStageId,
        int versionNumber, string? layerType, string fileName, Guid uploadedByUserId, Guid? panelId = null,
        Guid? sourceAiSuggestionId = null, Guid? sourceAiImageDraftId = null,
        IReadOnlyCollection<Guid>? aiDownloadDraftIds = null, bool aiDownloadDeclined = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(versionNumber);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return new AssetReference
        {
            AssetId = assetId,
            WorkspaceId = workspaceId,
            ChapterId = chapterId,
            PageId = pageId,
            PanelId = panelId,
            PipelineStageId = pipelineStageId,
            VersionNumber = versionNumber,
            LayerType = string.IsNullOrWhiteSpace(layerType) ? null : layerType.Trim(),
            FileName = fileName.Trim(),
            UploadedByUserId = uploadedByUserId,
            SourceAiSuggestionId = sourceAiSuggestionId,
            SourceAiImageDraftId = sourceAiImageDraftId,
            AiDownloadDraftIds = aiDownloadDraftIds?.Distinct().ToList() ?? [],
            AiDownloadDeclined = aiDownloadDeclined && aiDownloadDraftIds is { Count: > 0 },
            CreatedAt = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Ngoại lệ có chủ đích của append-only: PageLayoutReplacer gán lại khung khi bố cục trang đổi. Chỉ đổi PanelId,
    /// không đổi ảnh, phiên bản hay người tải lên. Nên tách liên kết khung sang bảng riêng ở đợt sau (follow-up).
    /// </summary>
    public void ReassignPanel(Guid? panelId) => PanelId = panelId;

    /// <summary>
    /// Ngoại lệ có chủ đích thứ hai của append-only (BR-01, ghi một lần): Editor/Producer gỡ dấu tải AI của version khi duyệt.
    /// Không đổi ảnh hay nguồn AI đã ghi, chỉ thêm người gỡ và thời điểm.
    /// </summary>
    public void ClearAiMark(Guid reviewerUserId)
    {
        if (IsAiSourced) throw new InvalidOperationException("Version lấy nguyên từ ảnh AI, không gỡ dấu được.");
        if (AiMarkClearedAt is not null) throw new InvalidOperationException("Dấu AI của version này đã được gỡ.");
        if (AiDownloadDraftIds.Count == 0) throw new InvalidOperationException("Version này không mang dấu tải AI.");
        AiMarkClearedByUserId = reviewerUserId;
        AiMarkClearedAt = DateTime.UtcNow;
        UpdatedAt = AiMarkClearedAt;
    }

    /// <summary>Ghi một lần câu trả lời "giữ nền AI" của người nộp (TASK-425.29).</summary>
    public void AnswerAiBackground(bool kept, Guid userId)
    {
        if (AiBackgroundKept is not null) throw new InvalidOperationException("Version này đã có khai báo giữ nền AI.");
        AiBackgroundKept = kept;
        AiBackgroundAnsweredByUserId = userId;
        AiBackgroundAnsweredAt = DateTime.UtcNow;
        UpdatedAt = AiBackgroundAnsweredAt;
    }

    /// <summary>Khôi phục về vK lấy đúng dòng AI của vK (KE_HOACH mục 7), kể cả dấu đã gỡ và khai báo giữ nền AI (cùng điểm ảnh).</summary>
    public void InheritAiDeclarations(AssetReference source)
    {
        AiMarkClearedByUserId = source.AiMarkClearedByUserId;
        AiMarkClearedAt = source.AiMarkClearedAt;
        AiBackgroundKept = source.AiBackgroundKept;
        AiBackgroundAnsweredByUserId = source.AiBackgroundAnsweredByUserId;
        AiBackgroundAnsweredAt = source.AiBackgroundAnsweredAt;
    }
}
