using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SeriesCollaborations;

public sealed record SeriesCollaborationSampleDto(Guid ChapterId, decimal ChapterNumber, string? ChapterTitle, Guid ScriptVersionId);

public sealed record SeriesCollaborationDto(
    Guid Id,
    Guid SourceSeriesId,
    string SeriesTitle,
    Guid StudioWorkspaceId,
    string StudioName,
    Guid ProposedByUserId,
    string ProposedByName,
    SeriesCollaborationStatus Status,
    string? Message,
    DateTime TermsAcceptedAt,
    string? DeclineReason,
    DateTime CreatedAt,
    DateTime? RespondedAt,
    IReadOnlyList<SeriesCollaborationSampleDto> Samples,
    /// <summary>Series CoProduced trong Studio; có từ lúc Active (COL-04).</summary>
    Guid? StudioSeriesId = null);

/// <summary>Email Producer ứng với nhiều Studio: client gửi lại kèm <c>studioWorkspaceId</c> chọn từ danh sách này.</summary>
public sealed record CollaborationStudioOptionDto(Guid Id, string Name);

public sealed record CollaborationSampleScriptDto(
    Guid CollaborationId, Guid ChapterId, decimal ChapterNumber, string? ChapterTitle,
    Guid ScriptVersionId, int VersionNumber, IReadOnlyList<ScriptVersionRow> Rows);

public sealed record ProposeSeriesCollaborationRequest(
    string ProducerEmail,
    IReadOnlyList<Guid> SampleChapterIds,
    bool TermsAccepted,
    string? Message = null,
    Guid? StudioWorkspaceId = null);

public sealed record DeclineSeriesCollaborationRequest(string Reason);
