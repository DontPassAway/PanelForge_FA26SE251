using PanelForge.Domain.Entities.Publishing;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Exports.Models;

/// <param name="LanguageCode">Ngôn ngữ ấn bản dịch được xuất; null = bản gốc.</param>
public sealed record ExportJobDto(
    Guid Id,
    Guid ChapterId,
    string Format,
    ExportJobStatus Status,
    Guid RequestedByUserId,
    long ChapterVersion,
    int PageCount,
    string? FileName,
    long? SizeBytes,
    string? Sha256,
    string? Error,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    int DownloadCount,
    string? LanguageCode = null)
{
    /// <param name="pageCount">Số trang của snapshot; trang ghép có nhiều artwork nên không bằng số artwork.</param>
    public static ExportJobDto From(ExportJob j, int pageCount, string? languageCode = null) => new(
        j.Id, j.ChapterId, j.Format, j.Status, j.RequestedByUserId, j.ChapterVersion, pageCount,
        j.ResultFileName, j.ResultSizeBytes, j.ResultSha256, j.Error, j.CreatedAt, j.StartedAt, j.CompletedAt, j.DownloadCount, languageCode);
}

/// <summary>PresetCode: mã ExportPreset (CBZ, PDF, PAGE_IMAGES, WEBTOON, OPEN_JSON = manifest bản duyệt + provenance).
/// LanguageCode: ấn bản dịch cần xuất (en, ja); bỏ trống = bản gốc.</summary>
public sealed record CreateExportJobRequest(string PresetCode, string? LanguageCode = null);
