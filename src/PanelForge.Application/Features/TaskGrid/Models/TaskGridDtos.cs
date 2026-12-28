using System.Text.Json.Serialization;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Models;

public sealed record TaskGridDto(
    Guid ChapterId,
    IReadOnlyList<TaskGridStageDto> Stages,
    IReadOnlyList<TaskGridPageDto> Pages,
    IReadOnlyList<StageTaskDto> Tasks,
    IReadOnlyList<StageTaskLotDto> Lots);

/// <param name="PrerequisiteStageIds">Công đoạn tiền đề trực tiếp theo nhánh (BR-19).</param>
public sealed record TaskGridStageDto(
    Guid Id, string Name, int StageOrder, string? Track, WorkspaceRole? AllowedRole, bool IsApprovalGate,
    WorkflowEntityType Granularity, bool IsEnabled, IReadOnlyList<Guid> PrerequisiteStageIds, string? Slug = null);

public sealed record TaskGridPageDto(Guid Id, int PageNumber);

/// <param name="PageId">null = ô cấp Chương.</param>
/// <param name="IsStartable">Người nhận bấm Start được ngay (đã giao, tiền đề đã duyệt, không lỗi thời).</param>
/// <param name="RowVersion">Gửi lại khi sửa để chống ghi đè (xmin).</param>
/// <param name="LastDecisionComment">Nhận xét của lần bị yêu cầu sửa gần nhất (chỉ trả ở GET lưới).</param>
/// <param name="AttemptCount">Số lần đã nộp (chỉ trả ở GET lưới).</param>
/// <param name="CurrentSubmissionId">Lần nộp mới nhất của ô (bản Editor duyệt khi ô đang chờ duyệt).</param>
public sealed record StageTaskDto(
    Guid Id, Guid PipelineStageId, Guid? PageId, StageTaskStatus Status, Guid? LotId, Guid? AssigneeUserId,
    bool IsInputOutdated, string? OutdatedReason, Guid? ReviewerUserId, bool IsStartable, DateTime? StartedAt, uint RowVersion,
    string? LastDecisionComment = null, int AttemptCount = 0, string? ReopenReason = null, int ReworkRound = 0,
    IReadOnlyList<Guid>? FlaggedPanelIds = null, DateTime? LastActivityAt = null, int ArtPanelCount = 0, int PanelCount = 0,
    int OpenChangeRequestCount = 0, DateTime? ReworkDueDate = null, Guid? CurrentSubmissionId = null,
    int? UpstreamDelayDays = null)
{
    public static StageTaskDto From(StageTask t, Guid? assigneeUserId, bool isStartable) => new(
        t.Id, t.PipelineStageId, t.PageId, t.Status, t.LotId, assigneeUserId,
        t.IsInputOutdated, t.OutdatedReason, t.ReviewerUserId, isStartable, t.StartedAt, t.RowVersion,
        ReopenReason: t.ReopenReason, ReworkRound: t.ReworkRound, FlaggedPanelIds: t.FlaggedPanelIds,
        CurrentSubmissionId: t.CurrentSubmissionId);
}

public sealed record StageTaskLotDto(
    Guid Id, Guid PipelineStageId, Guid AssigneeUserId, WorkspaceRole AssignedRole, string? Brief, DateTime? DueDate,
    StageTaskLotStatus Status, bool IsOverdue, int TaskCount, int ApprovedCount, uint RowVersion,
    bool IsAutoAssigned = false, string? AutoAssignReason = null)
{
    public static StageTaskLotDto From(StageTaskLot l, IReadOnlyCollection<StageTask> tasks, DateTime nowUtc) => new(
        l.Id, l.PipelineStageId, l.AssigneeUserId, l.AssignedRole, l.Brief, l.DueDate, l.Status, l.IsOverdue(nowUtc),
        tasks.Count, tasks.Count(t => t.Status == StageTaskStatus.Approved), l.RowVersion, l.IsAutoAssigned, l.AutoAssignReason);
}

// ─── Requests ─────────────────────────────────────────────────────────────────

/// <param name="TaskIds">Các ô cùng công đoạn <paramref name="PipelineStageId"/>, đang Unassigned.</param>
public sealed record StageTaskLotRequest(
    Guid PipelineStageId, Guid AssigneeUserId, IReadOnlyList<Guid> TaskIds, string? Brief = null, DateTime? DueDate = null);

/// <param name="DryRun">true = chỉ kiểm tra, không lưu.</param>
/// <param name="Reassign">true = cho chuyển cả ô Assigned/InProgress/ReworkRequired (không lỗi thời) sang lô mới. Chỉ Producer.</param>
/// <param name="ConfirmStartedWork">Bắt buộc true khi đổi người ở ô InProgress/ReworkRequired (người đang làm bị gỡ khỏi ô).</param>
/// <param name="ExpectedRowVersions">taskId → rowVersion lúc người dùng xem; bắt buộc cho ô InProgress/ReworkRequired khi Reassign.</param>
/// <param name="Reason">ASG-11: bắt buộc khi chuyển ô đang làm dở; Other cần kèm Note.</param>
/// <param name="Takeover">ASG-11: Continue = người mới làm tiếp bản đang có; Restart = bắt đầu từ bản đã duyệt của công đoạn trước.</param>
public sealed record AssignStageTaskLotsRequest(IReadOnlyList<StageTaskLotRequest> Lots, bool DryRun = false, bool Reassign = false,
    bool ConfirmStartedWork = false, IReadOnlyDictionary<Guid, uint>? ExpectedRowVersions = null,
    HandoverReason? Reason = null, string? Note = null, HandoverTakeover Takeover = HandoverTakeover.Continue);

/// <summary>ASG-11: kết quả kiểm tra từng ô khi chạy thử đổi người.</summary>
public enum StageTaskCheckOutcome
{
    /// <summary>Chưa bắt đầu: đổi người ngay.</summary>
    Change,
    /// <summary>Đang làm dở: chuyển được, cần xác nhận và lý do.</summary>
    NeedsConfirmation,
    /// <summary>Đã nộp, đang duyệt, đã duyệt hoặc đầu vào lỗi thời: không chuyển, bỏ qua.</summary>
    Locked
}

public sealed record StageTaskCheckDto(Guid TaskId, StageTaskCheckOutcome Outcome, string? Reason = null);

/// <summary>Sửa hạn / brief của lô (Producer). Trường null = giữ nguyên; ClearDueDate = true để bỏ hạn.</summary>
public sealed record UpdateStageTaskLotRequest(
    string? Brief, DateTime? DueDate, bool ClearDueDate = false, uint? ExpectedRowVersion = null, bool ShiftDownstream = false);

/// <summary>Plan 43 C3: tác động lên một lô khâu sau khi dời hạn lô khâu trước.</summary>
public sealed record LotDueImpactDto(
    Guid LotId, string StageName, DateTime CurrentDue, int AvailableDaysAfter, bool Squeezed, IReadOnlyList<int> Pages, int NeedDays);

/// <summary>Plan 43 C3: xem trước tác động khi Producer dời hạn lô.</summary>
public sealed record LotDueChangePreviewDto(
    IReadOnlyList<LotDueImpactDto> Downstream, DateOnly? ProjectedFinish, bool PassesRelease);

/// <summary>Nộp ô. <c>AiBackgroundAnswers</c>: trả lời "giữ nền AI" cho panel được hỏi (GET ai-background-questions), TASK-425.29.</summary>
public sealed record SubmitStageTasksRequest(IReadOnlyList<Guid> TaskIds, IReadOnlyList<AiBackgroundAnswerDto>? AiBackgroundAnswers = null);

/// <summary>Kept = true: bản nộp còn giữ điểm ảnh nền do AI sinh → trang bật cờ HasAiInFinal.</summary>
public sealed record AiBackgroundAnswerDto(Guid PanelId, bool Kept);

/// <summary>Duyệt nhiều ô một lần (N3), tất cả hoặc không.</summary>
/// <param name="SubmissionIds">Lần nộp đang xem của các ô (BR-27): ô đã có bản mới hơn → 409.</param>
public sealed record ApproveStageTasksRequest(IReadOnlyList<Guid> TaskIds, IReadOnlyList<Guid>? SubmissionIds = null);

/// <param name="SubmissionId">Lần nộp người duyệt đang xem (BR-27): đã có bản mới hơn → 409.</param>
public sealed record ApproveStageTaskRequest([property: JsonRequired] Guid SubmissionId, bool AcceptCurrentCanvas = false);

/// <summary>Lần nộp có ảnh AI đã cho qua bước không cổng, chờ Editor xác nhận (TASK-425.22).</summary>
public sealed record AiMarkDto(Guid SubmissionId, Guid TaskId, Guid? PageId, int? PageNumber, Guid PipelineStageId, string StageName,
    Guid SubmittedByUserId, DateTime SubmittedAt, IReadOnlyList<Guid> ArtworkReferenceIds);

public sealed record AcknowledgeAiMarksRequest(IReadOnlyList<Guid> SubmissionIds);

/// <summary>Version artwork (thường là bản hiện hành của từng panel) để gỡ dấu tải AI, gồm cả các version trước của cùng panel và bước.</summary>
public sealed record ClearPanelAiMarksRequest(IReadOnlyList<Guid> AssetReferenceIds);

public sealed record RegionCoordinateDto(double X, double Y, double W, double H);

/// <summary>Q35 / BR-39: Một mục yêu cầu sửa theo Panel.</summary>
public sealed record StageTaskChangeItemRequest(
    Guid PanelId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))]
    ChangeRequestLayer Layer,
    string Comment,
    RegionCoordinateDto? Region = null,
    string? RegionJson = null,
    // TASK-425.36: lý do có sẵn; AiDeviatesFromPreviousStage chỉ khi trả bản Lên nét / Tô phẳng có AI (lớp Artwork)
    [property: JsonConverter(typeof(JsonStringEnumConverter))]
    ChangeRequestReason Reason = ChangeRequestReason.None);

/// <summary>
/// Q35 / BR-39: Trả sửa theo Panel. Items bắt buộc (panelId, layer, comment), comment tổng tùy chọn.
/// </summary>
/// <param name="ReworkDueDate">ASG-12: hạn sửa do người trả về chọn (FE gợi ý +2 ngày); lưu trên từng yêu cầu sửa, không đổi hạn lô.</param>
/// <param name="ReassignToUserId">UHC-08: người nộp đã rời, giao cho người này sửa. Không gửi cùng LeaveForProducer.</param>
/// <param name="LeaveForProducer">UHC-08: người nộp đã rời, để Producer giao người sửa.</param>
public sealed record RequestStageTaskChangesRequest(
    IReadOnlyList<StageTaskChangeItemRequest>? Items = null,
    string? Comment = null,
    IReadOnlyList<PanelForge.Application.Features.Assignments.Models.ChangeRequestItemRequest>? Changes = null,
    DateTime? ReworkDueDate = null,
    Guid? ReassignToUserId = null,
    bool LeaveForProducer = false);

/// <summary>Vì sao gợi ý người này sửa (spec V3 §12.2): làm bước trước của trang, hoặc làm cùng công đoạn ở trang kế bên.</summary>
public enum ReworkSuggestionReason { PreviousStage, NeighborPage }

public sealed record ReworkSuggestionDto(Guid UserId, string FullName, ReworkSuggestionReason Reason);

public sealed record ReworkReceiverDto(Guid UserId, string FullName, WorkspaceRole Role);

/// <param name="TaskId">Ô sẽ nhận yêu cầu sửa của lớp được hỏi (có thể là ô nhánh kia của cùng trang).</param>
/// <param name="HolderLeft">true: người giữ ô đã rời, cần chọn người sửa hoặc để Producer giao.</param>
public sealed record ReworkCandidatesDto(
    Guid TaskId, Guid? HolderUserId, string? HolderName, bool HolderLeft,
    IReadOnlyList<ReworkSuggestionDto> Suggestions, IReadOnlyList<ReworkReceiverDto> Receivers);

public sealed record StageTaskSubmissionDto(Guid Id, int AttemptNumber, string Status, Guid SubmittedByUserId, DateTime SubmittedAt,
    IReadOnlyList<Guid> ArtworkReferenceIds, Guid? DecidedByUserId, DateTime? DecidedAt, string? DecisionComment,
    string PanelLayoutJson = "[]", string CanvasVersionsJson = "{}", Guid? ScriptVersionId = null,
    bool AiMarked = false, Guid? AiReviewedByUserId = null, DateTime? AiReviewedAt = null);

public sealed record UnassignStageTasksRequest(IReadOnlyList<Guid> TaskIds);

/// <summary>Plan 43 A6: lý do khi Producer gỡ khoá duyệt của người khác (≥ 10 ký tự). Người giữ khoá tự nhả thì bỏ trống.</summary>
public sealed record ReleaseReviewRequest(string? Reason);

/// <summary>Reason bắt buộc; ghi vào OutdatedReason của các ô hạ nguồn bị gắn cờ.</summary>
/// <param name="PanelIds">Q27/REV-09: chỉ các Panel lỗi của trang cần sửa; bỏ trống = cả trang.</param>
public sealed record ReopenStageTaskRequest(string Reason, IReadOnlyList<Guid>? PanelIds = null,
    IReadOnlyList<StageTaskChangeItemRequest>? Items = null);

/// <summary>Keep = giữ bài hiện tại; false = đưa ô về ReworkRequired.</summary>
public sealed record ResolveStageTaskImpactRequest(bool Keep);

public sealed record ReopenStageTaskResultDto(StageTaskDto Task, IReadOnlyList<Guid> OutdatedTaskIds);

/// <param name="Lots">Lô đã tạo; rỗng khi DryRun.</param>
/// <param name="Cells">Chỉ trả khi DryRun: kết quả từng ô (ASG-11).</param>
public sealed record AssignStageTaskLotsResultDto(
    bool DryRun, int TaskCount, IReadOnlyList<StageTaskLotDto> Lots, IReadOnlyList<StageTaskCheckDto>? Cells = null);

/// <summary>Phương án giao tự động, chưa lưu. Xác nhận bằng POST /lots với TaskIds và AssigneeUserId của từng lô.</summary>
/// <param name="UnassignedCount">Tổng số ô chưa giao của chương, gồm cả ô ở Skipped và ô của công đoạn đang tắt.</param>
public sealed record AutoAssignPlanDto(
    Guid ChapterId, int UnassignedCount, IReadOnlyList<AutoAssignLotDto> Lots, IReadOnlyList<AutoAssignSkippedDto> Skipped);

/// <param name="PageNumbers">Số trang của lô; rỗng với ô cấp Chương.</param>
/// <param name="OpenTaskCount">Số ô chưa xong người này đang giữ trong Workspace, trước phương án.</param>
/// <param name="WorkUnits">Khối lượng của lô: tổng số panel các trang (mỗi ô tối thiểu 1).</param>
/// <param name="OpenWorkUnits">Khối lượng việc chưa xong người này đang giữ trong Workspace, trước phương án.</param>
/// <param name="SuggestedDueDate">Hạn gợi ý (UTC) tính ngược từ ngày phát hành dự kiến của chương; null nếu chương chưa có ngày.</param>
public sealed record AutoAssignLotDto(
    Guid PipelineStageId, string StageName, Guid AssigneeUserId, string AssigneeName, WorkspaceRole AssignedRole,
    IReadOnlyList<Guid> TaskIds, IReadOnlyList<int> PageNumbers, int OpenTaskCount,
    int WorkUnits, int OpenWorkUnits, DateTime? SuggestedDueDate);

public sealed record AutoAssignSkippedDto(Guid PipelineStageId, string StageName, int TaskCount, string Reason);

public sealed record GenerateStageTasksResultDto(int Created, int Cancelled, int Total);

/// <summary>Một lô của người gọi, xuyên chương (thay cho my-assignments V2).</summary>
public sealed record MyTaskLotDto(
    Guid Id, Guid SeriesId, string SeriesTitle, Guid ChapterId, decimal ChapterNumber, string? ChapterTitle,
    Guid PipelineStageId, string StageName, int StageOrder, string? StageColorCode, WorkspaceRole AssignedRole,
    string? Brief, DateTime? DueDate, StageTaskLotStatus Status, bool IsOverdue, IReadOnlyList<MyTaskCellDto> Tasks);

/// <param name="PageNumber">null = ô cấp Chương.</param>
/// <param name="FlaggedPanelIds">Panel cần xem/sửa lại của lần gắn cờ hiện tại; rỗng = cả trang.</param>
public sealed record MyTaskCellDto(
    Guid Id, Guid? PageId, int? PageNumber, StageTaskStatus Status, bool IsStartable, bool IsInputOutdated, string? OutdatedReason,
    string? LastDecisionComment = null, int AttemptCount = 0, string? ReopenReason = null,
    IReadOnlyList<Guid>? FlaggedPanelIds = null);

/// <summary>Ô đang chờ duyệt (Submitted) hoặc đang được duyệt (UnderReview).</summary>
public sealed record TaskGridReviewItemDto(
    Guid TaskId, Guid SeriesId, string SeriesTitle, Guid ChapterId, decimal ChapterNumber, string? ChapterTitle,
    Guid PipelineStageId, string StageName, Guid? PageId, int? PageNumber, StageTaskStatus Status,
    Guid? AssigneeUserId, Guid? ReviewerUserId, int? AttemptNumber, DateTime? SubmittedAt,
    string? ReviewerName = null, bool IsInputOutdated = false,
    // Gate 2 ghép: tên công đoạn nhánh song song của trang chưa nộp; khác null thì chưa duyệt được
    string? AwaitingStageName = null,
    // Bắt buộc khi duyệt: đúng lần nộp đang hiển thị (BR-27)
    Guid? CurrentSubmissionId = null);

/// <summary>AG-16: Ô việc đang hoạt động của series ở các chương InProduction (Producer + Editor).</summary>
public sealed record SeriesActiveTaskDto(
    Guid TaskId,
    Guid ChapterId,
    decimal ChapterNumber,
    string? ChapterTitle,
    Guid? PageId,
    int? PageNumber,
    Guid PipelineStageId,
    string StageName,
    int StageOrder,
    bool IsApprovalGate,
    StageTaskStatus Status,
    Guid? AssigneeUserId,
    string? AssigneeName,
    WorkspaceRole? AssignedRole,
    DateTime? DueDate,
    bool IsOverdue,
    DateTime? StartedAt,
    DateTime? ReadyAt,
    DateTime? SubmittedAt,
    Guid? ReviewerUserId,
    string? ReviewerName,
    int OpenChangeRequests,
    bool IsInputOutdated,
    string? AwaitingStageName,
    int ReworkRound = 0,
    DateTime? ReworkDueDate = null);

/// <summary>ART-06: body xác nhận Check Balloon Fit; PanelId null = mọi khung đang bật cờ của trang.</summary>
public sealed record AcknowledgeBalloonCheckRequest(Guid? PanelId = null);

public sealed record BalloonCheckAckDto(int Cleared);
