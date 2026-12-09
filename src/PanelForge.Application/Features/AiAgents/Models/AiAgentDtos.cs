using System.Text.Json;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiAgents.Models;

/// <summary>Body POST /ai/copilot. maxChars bắt buộc với letterer.shorten (FE đo khung chữ bằng measureText).</summary>
public sealed record RunCopilotRequest(
    string Task, Guid? LineId = null, string? Instruction = null, int? MaxChars = null,
    Guid? PageId = null, Guid? ElementId = null, Guid? RevisionOfSuggestionId = null);

/// <summary>
/// TASK-358: body POST /ai/copilot/next-line. Kind: Dialogue | Sfx | Action; AfterLineId null = cuối Scene;
/// Speaker (chỉ Dialogue, tuỳ chọn) phải là tên nhân vật trong Series Bible, bỏ trống để AI chọn.
/// </summary>
public sealed record RunNextLineRequest(
    Guid SceneId, string Kind, Guid? AfterLineId = null, string? Speaker = null, string? Instruction = null,
    Guid? RevisionOfSuggestionId = null);

/// <summary>Body POST /ai/copilot/publisher-metadata: chapter đang phát hành + chỉ dẫn tuỳ chọn (≤500 ký tự).</summary>
public sealed record RunPublisherMetadataRequest(Guid ChapterId, string? Instruction = null);
public sealed record RunBibleStubDraftRequest(string? Instruction = null);
public sealed record RunThumbnailRequest(Guid PanelId, string? Instruction = null);

public sealed record RunWorkflowRequest(
    Guid ChapterId,
    /// <summary>Bắt buộc với mọi workflow nội dung; bỏ trống với Producer (báo cáo cấp Chapter).</summary>
    Guid? SceneId,
    string Brief,
    ReadingDirection ReadingDirection,
    /// <summary>Chapter.VersionVector mà client đang thấy (cơ chế version nguồn thực tế của Chapter).</summary>
    long ChapterVersion,
    /// <summary>Id ContentRevision script mới nhất client thấy; null nếu Scene chưa có revision.</summary>
    Guid? BaseScriptRevisionId = null,
    /// <summary>Nhiệm vụ cần chạy. Không gửi = FullScene (hành vi của API demo cũ). Quyền KHÔNG lấy từ client: Backend tự xác định.</summary>
    AiWorkflowType WorkflowType = AiWorkflowType.FullScene,
    /// <summary>Chỉ với Artist: chỉ soạn mô tả vẽ cho các panel này (null/rỗng = mọi panel của layout đã duyệt).</summary>
    IReadOnlyList<Guid>? PanelIds = null,
    /// <summary>Chạy lại từ đề xuất đang ChangesRequested: lý do của người duyệt được đưa vào brief.</summary>
    Guid? RevisionOfSuggestionId = null,
    /// <summary>Chỉ với Script: viết nối thêm dòng sau script có sẵn, giữ nguyên dòng cũ (kể cả dòng đã gắn Panel).</summary>
    bool AppendScript = false);

public sealed record RunWorkflowResponse(Guid RunId, AiRunStatus Status, string Provider, string Model);

public sealed record ReviewSuggestionRequest(string? Reason, long? ChapterVersion);

public sealed record ReviewSuggestionResponse(
    Guid SuggestionId, AiSuggestionStatus Status, Guid DecisionId, Guid? ResultRevisionId, long ChapterVersion);

public sealed record AiStepDto(
    Guid Id,
    int StepIndex,
    AiAgentType Agent,
    int Round,
    Guid? ParentStepId,
    AiStepStatus Status,
    string Provider,
    string Model,
    string PromptVersion,
    string PromptRef,
    JsonElement? Parameters,
    JsonElement? Input,
    JsonElement? Output,
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    int DurationMs,
    long? PromptTokens,
    long? CompletionTokens,
    int RepairAttempts,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record AiDecisionDto(
    Guid Id,
    AiSuggestionStatus Decision,
    Guid DecidedByUserId,
    string? Reason,
    DateTime DecidedAtUtc,
    long ChapterVersionAtDecision,
    Guid? ResultRevisionId,
    string ModificationLevel);

public sealed record AiSuggestionDto(
    Guid Id,
    Guid RunId,
    Guid StepId,
    Guid SceneId,
    AiSuggestionKind Kind,
    AiSuggestionStatus Status,
    string Summary,
    JsonElement? Payload,
    string PayloadHash,
    long BaseChapterVersion,
    Guid? BaseScriptRevisionId,
    IReadOnlyList<Guid> BibleRevisionIds,
    Guid? ParentSuggestionId,
    bool HasBlockingFindings,
    DateTime CreatedAt,
    IReadOnlyList<AiDecisionDto> Decisions,
    /// <summary>Vai trò Workspace được phép quyết định loại đề xuất này (theo chính sách của Backend).</summary>
    IReadOnlyList<WorkspaceRole> DecisionRoles,
    /// <summary>Người gọi API có thể Accept/Reject/RequestChanges ngay lúc này (đúng vai trò + đề xuất còn Pending).</summary>
    bool CanDecide,
    /// <summary>Vai trò của người gọi được Accept loại đề xuất này (còn Pending). Phân công và trạng thái khoá vẫn do lúc Accept kiểm.</summary>
    bool CanAccept,
    bool IsFallbackUsed = false);   // plan 24: lượt AI do API dự phòng trả lời

public sealed record ContentRevisionDto(
    Guid Id,
    ContentRevisionKind Kind,
    int VersionNumber,
    string Summary,
    string ContentHash,
    Guid? PreviousRevisionId,
    Guid? SourceSuggestionId,
    JsonElement? Mapping,
    DateTime CreatedAt);

public sealed record AiRunDto(
    Guid Id,
    Guid SeriesId,
    Guid ChapterId,
    Guid? SceneId,
    Guid RequestedByUserId,
    AiRunStatus Status,
    string Provider,
    string Model,
    string Brief,
    ReadingDirection ReadingDirection,
    int RevisionRounds,
    int MaxRevisionRounds,
    long BaseChapterVersion,
    Guid? BaseScriptRevisionId,
    IReadOnlyList<Guid> BibleRevisionIds,
    string? ErrorCode,
    string? ErrorMessage,
    DateTime CreatedAt,
    DateTime LastActivityAtUtc,
    DateTime? CompletedAtUtc,
    IReadOnlyList<AiStepDto> Steps,
    IReadOnlyList<AiSuggestionDto> Suggestions,
    /// <summary>Loại nhiệm vụ; run tạo trước khi có loại workflow = FullScene.</summary>
    AiWorkflowType WorkflowType);

/// <summary>Một điều kiện còn thiếu để chạy workflow. Kind: Permission | Config | State | Context.</summary>
public sealed record AiMissingConditionDto(string Code, string Kind, string Message);

public sealed record AiWorkflowAvailabilityDto(
    AiWorkflowType WorkflowType,
    string Title,
    string Description,
    IReadOnlyList<string> Agents,
    IReadOnlyList<WorkspaceRole> RequiredRoles,
    /// <summary>Loại kết quả: các AiSuggestionKind có thể áp dụng, hoặc "Report" (báo cáo tham khảo, không Accept/Reject).</summary>
    IReadOnlyList<string> ResultKinds,
    bool CanRun,
    IReadOnlyList<AiMissingConditionDto> Missing);

public sealed record AiWorkflowAvailabilityResponse(
    WorkspaceRole? YourRole,
    Guid ChapterId,
    Guid? SceneId,
    IReadOnlyList<AiWorkflowAvailabilityDto> Workflows);