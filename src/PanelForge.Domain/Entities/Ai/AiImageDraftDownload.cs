using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Ai;

/// <summary>
/// Một lần "Tải PNG gốc" của nháp ảnh AI (KE_HOACH_AI_SINH_ANH mục 7, TASK-425.27). Lần tải lên artwork kế tiếp của chính người tải,
/// ở cùng trang và bước (cùng khung, hoặc cả trang), ghi nháp này làm nguồn AI rồi đánh dấu đã dùng lượt tải
/// (<see cref="ConsumedByAssetReferenceId"/>). Chỉ thêm; lượt tải chưa dùng là lượt đang chờ.
/// </summary>
public class AiImageDraftDownload : BaseEntity
{
    public Guid WorkspaceId { get; private set; }
    public Guid DraftId { get; private set; }
    public Guid PageId { get; private set; }
    public Guid PanelId { get; private set; }
    public Guid PipelineStageId { get; private set; }
    public Guid UserId { get; private set; }
    /// <summary>Version artwork đã ghi lượt tải này (dấu nguồn AI hoặc dấu "từng tải AI"); null = chưa có lần tải lên nào sau đó.</summary>
    public Guid? ConsumedByAssetReferenceId { get; private set; }

    private AiImageDraftDownload() { }

    public static AiImageDraftDownload Create(AiImageDraft draft, Guid userId) => new()
    {
        WorkspaceId = draft.WorkspaceId,
        DraftId = draft.Id,
        PageId = draft.PageId ?? throw new InvalidOperationException("Nháp Model Sheet Bible không gắn panel."),
        PanelId = draft.PanelId ?? throw new InvalidOperationException("Nháp Model Sheet Bible không gắn panel."),
        PipelineStageId = draft.PipelineStageId
            ?? throw new InvalidOperationException("Ảnh tham khảo không có bước, không tải ảnh gốc được."),
        UserId = userId,
        CreatedAt = DateTime.UtcNow
    };

    public void Consume(Guid assetReferenceId)
    {
        if (ConsumedByAssetReferenceId is not null) throw new InvalidOperationException("Lượt tải này đã được ghi vào một version.");
        ConsumedByAssetReferenceId = assetReferenceId;
    }
}
