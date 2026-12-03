using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Events;

/// <summary>
/// BR-34: thêm hoặc sửa một bóng chữ trên lớp bản dịch <paramref name="LanguageCode"/> của Page (ấn bản rẽ nhánh từ bản gốc).
/// Mang toàn bộ trạng thái của bóng nên một event dùng cho cả thêm, dời, đổi cỡ, đổi chữ, đổi kiểu.
/// <paramref name="SourceElementId"/>/<paramref name="SourceText"/>: bóng gốc và chữ gốc lúc rẽ nhánh (null = bóng thêm mới).
/// </summary>
public sealed record TranslationElementUpsertedEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid PageId,
    string LanguageCode,
    Guid ElementId,
    Guid? SourceElementId,
    string ElementType,
    int ZIndex,
    double X,
    double Y,
    double Width,
    double Height,
    double Rotation,
    string? Text,
    TextStyle? Style,
    Guid? PanelId,
    Guid? ScriptLineId,
    string? SourceText,
    string? OverflowAckReason,
    Guid UpdatedByUserId,
    TranslationDisposition? Disposition = null,
    string? DispositionReason = null,
    TranslationProvider? ProviderUsed = null,
    bool? IsFallbackUsed = null,
    bool? IsHumanEdited = null,
    string? Gloss = null,
    double? GlossX = null,
    double? GlossY = null
) : IDomainEvent;

/// <summary>BR-34: xóa mềm một bóng khỏi lớp bản dịch.</summary>
public sealed record TranslationElementRemovedEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid PageId,
    string LanguageCode,
    Guid ElementId,
    Guid RemovedByUserId
) : IDomainEvent;
