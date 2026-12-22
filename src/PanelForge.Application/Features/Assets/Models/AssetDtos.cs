using PanelForge.Domain.Entities.Assets;

namespace PanelForge.Application.Features.Assets.Models;

/// <summary>
/// Một phiên bản artwork của Page ở một Stage. <see cref="Reused"/> chỉ có nghĩa ở response upload:
/// true = nội dung đã có trong Workspace nên không lưu thêm byte nào (BR-13).
/// </summary>
/// <param name="InputFreshness">Trạng thái đầu vào bước trước của artwork sinh từ nháp AI: <c>Current</c> | <c>Outdated</c> | <c>Unknown</c>. <c>null</c> nghĩa là artwork vẽ tay, nháp không có đầu vào bước trước, hoặc endpoint không tính.</param>
public sealed record AssetReferenceDto(
    Guid Id,
    Guid AssetId,
    Guid ChapterId,
    Guid PageId,
    Guid PipelineStageId,
    int VersionNumber,
    string? LayerType,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Sha256,
    bool Reused,
    Guid UploadedByUserId,
    DateTime CreatedAt,
    Guid? PanelId = null,  // null = artwork cả trang
    Guid? SourceAiSuggestionId = null,  // khác null = ảnh lấy nguyên từ đề xuất AI ("Dùng ảnh này")
    Guid? SourceAiImageDraftId = null,  // khác null = ảnh lấy nguyên từ nháp ảnh AI ("Dùng")
    IReadOnlyList<Guid>? AiDownloadDraftIds = null,  // nháp AI người tải lên đã "Tải PNG gốc" trước đó (TASK-425.27)
    bool AiDownloadDeclined = false,  // đã khai báo "Tôi không dùng ảnh AI đã tải": chỉ là dấu nhỏ "từng tải AI"
    bool HasAiLineage = false,  // có dòng AI: lấy nguyên từ AI, hoặc dựa trên ảnh AI đã tải (chưa bị Editor gỡ dấu)
    Guid? AiMarkClearedByUserId = null,  // Editor/Producer đã gỡ dấu tải AI của version này (TASK-425.28)
    DateTime? AiMarkClearedAt = null,
    bool? AiBackgroundKept = null,  // khai báo "giữ nền AI" lúc nộp bước vẽ cuối (TASK-425.29); null = chưa hỏi
    Guid? AiBackgroundAnsweredByUserId = null,
    DateTime? AiBackgroundAnsweredAt = null,
    string? InputFreshness = null)
{
    public static AssetReferenceDto From(AssetReference r, Asset a, bool reused = false, string? inputFreshness = null) => new(
        r.Id, r.AssetId, r.ChapterId, r.PageId, r.PipelineStageId, r.VersionNumber, r.LayerType, r.FileName,
        a.ContentType, a.SizeBytes, a.Sha256, reused, r.UploadedByUserId, r.CreatedAt, r.PanelId, r.SourceAiSuggestionId, r.SourceAiImageDraftId,
        r.AiDownloadDraftIds, r.AiDownloadDeclined, r.HasAiLineage, r.AiMarkClearedByUserId, r.AiMarkClearedAt,
        r.AiBackgroundKept, r.AiBackgroundAnsweredByUserId, r.AiBackgroundAnsweredAt, inputFreshness);
}

/// <summary>Link tải ngắn hạn: <c>Url</c> là đường dẫn tương đối của API, hết hạn lúc <c>ExpiresAtUtc</c> (BR-16).</summary>
public sealed record ArtworkAccessLinkDto(string Url, DateTime ExpiresAtUtc);

/// <summary>Nội dung để trả về cho client; người nhận dispose <see cref="Content"/>.</summary>
public sealed record AssetDownloadDto(Stream Content, string ContentType, string FileName);
