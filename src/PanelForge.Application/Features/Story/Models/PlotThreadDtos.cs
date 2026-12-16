using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Models;

public sealed record PlotBeatDto(
    Guid Id,
    PlotBeatKind BeatKind,
    Guid ChapterId,
    decimal ChapterNumber,
    Guid? ScriptLineId,
    int? LineOrder,
    // B5: nhãn hồi tưởng, mơ, nói dối của dòng được neo
    NarrationMode? NarrationMode,
    string? QuotedText,
    bool IsLineDeleted,
    bool IsRetracted,
    Guid CreatedBy,
    DateTime CreatedAt,
    DateTime? RetractedAt,
    Guid? RetractedBy,
    string? RetractedReason);

public sealed record PlotThreadEntryDto(Guid BibleEntryId, string Name, BibleEntryCategory Category);

public sealed record PlotThreadDto(
    Guid Id,
    string Title,
    PlotThreadKind Kind,
    PlotThreadStatus Status,
    Guid OpenedInChapterId,
    decimal? PlannedPayoffChapter,
    Guid? ResolvedInChapterId,
    Guid OwnerUserId,
    string? AbandonReason,
    string? ReopenReason,
    uint RowVersion,
    IReadOnlyList<PlotBeatDto> Beats,
    IReadOnlyList<PlotThreadEntryDto> Entries);

/// <summary>Kết quả mọi lệnh ghi tuyến: tuyến sau khi đổi và cảnh báo không chặn (L1, L9, L10).</summary>
public sealed record PlotThreadChangeDto(PlotThreadDto Thread, IReadOnlyList<StoryWarning> Warnings);

/// <summary>Chỗ neo dấu mốc: dòng phải là dòng kịch bản đã lưu (id từ GET script-lines); trích đoạn cần dòng.</summary>
public sealed record BeatAnchorInput(Guid ChapterId, Guid? ScriptLineId = null, string? QuotedText = null);

/// <summary>L13: tuyến đến hạn khi đóng arc.</summary>
public sealed record DueThreadDto(Guid ThreadId, string Title, PlotThreadKind Kind, decimal PlannedPayoffChapter, uint RowVersion);

public enum ArcThreadAction
{
    AttachPayoff,
    MovePayoff,
    Abandon
}

/// <summary>L13: cách xử lý một tuyến đến hạn. AttachPayoff cần <see cref="Payoff"/>; MovePayoff cần số chương ngoài arc; Abandon cần lý do.</summary>
public sealed record ArcThreadResolution(
    Guid ThreadId,
    ArcThreadAction Action,
    BeatAnchorInput? Payoff = null,
    decimal? NewPlannedPayoffChapter = null,
    string? Reason = null);

public sealed record ThreadWarningDto(Guid ThreadId, string Code, string Message);

public sealed record ClosedStoryArcDto(
    Guid Id, string Title, int Order, string? Goal, StoryArcStatus Status, string? ReopenReason, uint RowVersion,
    IReadOnlyList<Guid> ChapterIds, IReadOnlyList<ThreadWarningDto> Warnings)
    : StoryArcDto(Id, Title, Order, Goal, Status, ReopenReason, RowVersion, ChapterIds);
