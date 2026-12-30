using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Consistency.Models;

/// <summary>
/// Một độ lệch chi tiết do AI phân tích Vision tìm ra (outfit, hair, face, accessory, ...).
/// </summary>
public sealed record ImageConsistencyDeviationDto(
    string Aspect,
    string Description,
    string? RegionHint = null
);

/// <summary>
/// Kết quả kiểm tra tính nhất quán hình ảnh giữa Artwork và Character Sheet đã khóa.
/// </summary>
public sealed record ImageConsistencyResultDto(
    Guid PanelId,
    Guid? CharacterId,
    string? CharacterName,
    int? CharacterSheetVersion,
    decimal Score,
    decimal Threshold,
    bool Passed,
    string? SummaryReason,
    IReadOnlyList<ImageConsistencyDeviationDto> Deviations,
    Guid? FindingId = null,
    string? RevisionRef = null,
    Guid? AssetReferenceId = null,
    string? ArtworkUrl = null,
    string? CharacterSheetUrl = null,
    /// <summary>true = KHÔNG gọi AI (panel chưa có ảnh, không gắn nhân vật, hoặc nhân vật chưa có character sheet); xem SummaryReason.</summary>
    bool Skipped = false,
    /// <summary>Kết quả từng nhân vật có mặt trong Panel; null khi không gọi AI.</summary>
    IReadOnlyList<ImageConsistencyResultDto>? Characters = null,
    /// <summary>Cờ chặn của nhân vật (TASK-453): wrongCharacter, extraCharacter, outfitMismatch, hairOrFaceMismatch.</summary>
    IReadOnlyList<string>? Flags = null
);

/// <summary>
/// Tham số đầu vào để chấm điểm nhất quán hình ảnh giữa 2 ảnh.
/// </summary>
public sealed record ImageConsistencyInput(
    Guid PanelId,
    string? RevisionRef,
    Guid? AssetReferenceId,
    Guid WorkspaceId,
    Guid ChapterId,
    string CharacterName,
    Guid CharacterId,
    int CharacterVersion,
    byte[] CharacterSheetBytes,
    string CharacterSheetMimeType,
    byte[] ArtworkBytes,
    string ArtworkMimeType,
    decimal? Threshold = null,
    Guid? UserId = null,
    // Kiểm bản artwork mới nhất của Panel (không chỉ định bản cụ thể): lỗi ảnh của các bản cũ hơn được đóng lại
    bool IsLatestArtwork = true,
    // Loại mục Bible được so (nhân vật / địa điểm / đạo cụ): báo cho Vision tiêu chí chấm và đặt lời cho finding
    PanelForge.Domain.Enums.BibleEntryCategory Category = PanelForge.Domain.Enums.BibleEntryCategory.Character,
    // false = chỉ chấm, không tạo/đóng finding (ảnh nháp AI chưa phải ảnh của panel, Plan 19 §6.8)
    bool RecordFinding = true,
    // TASK-453: ảnh đơn sắc thì không chấm màu; ảnh cả trang gồm nhiều khung
    bool Monochrome = false,
    bool WholePage = false
);
