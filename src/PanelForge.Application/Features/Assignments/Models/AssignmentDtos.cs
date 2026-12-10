using System.Text.Json;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Assignments.Models;

/// <summary>
/// ASG-10: một dải trang của một công đoạn trong kế hoạch chia việc cũ (<c>chapters.split_plan</c>).
/// Gate 1 không ghi kế hoạch nữa; R1 và gợi ý tự giao vẫn đọc kế hoạch của các chương đã bắt đầu trước đó.
/// </summary>
public sealed record ProductionStageAssignmentRequest(
    Guid PipelineStageId, Guid AssigneeId, int PageFrom, int PageTo, DateTime? DueDate = null);

/// <param name="ExpectedSubmittedVersionId">
/// Q26: ID bản kịch bản đã nộp mà Producer đang xem. Thiếu ID trả về 400. Khác bản nộp hiện tại
/// trả về 409 <c>SCRIPT_VERSION_OUTDATED</c> trước khi đóng băng kịch bản.
/// </param>
public sealed record StartChapterProductionRequest(Guid? ExpectedSubmittedVersionId = null);

/// <summary>Chi tiết đính kèm 409 <c>SCRIPT_VERSION_OUTDATED</c> để FE mở bản mới cho Producer xem lại.</summary>
/// <param name="CurrentSubmittedVersionId">Bản nộp hiện tại của chương (null nếu chưa nộp bản nào).</param>
/// <param name="CurrentVersionNumber">Số phiên bản của bản nộp hiện tại (v2, v3...).</param>
public sealed record ScriptVersionOutdatedDto(
    Guid ExpectedSubmittedVersionId,
    Guid? CurrentSubmittedVersionId,
    int? CurrentVersionNumber);

public sealed record StartChapterProductionResultDto(
    ChapterDetailDto Chapter);

/// <summary>Một yêu cầu sửa cụ thể. RegionJson tuỳ chọn: <c>{ "x", "y", "w", "h" }</c> chuẩn hóa 0–1.</summary>
/// <summary>AssetReferenceId: phiên bản artwork (của Chapter) mà RegionJson khoanh trên đó; PanelId: Panel của vùng (thuộc Chapter). Đều tuỳ chọn.</summary>
/// <summary>ScriptLineId/QuotedText: neo của nhận xét kịch bản (cổng Script); dòng phải thuộc Chapter.</summary>
public sealed record ChangeRequestItemRequest(
    string Description, string? RegionJson = null, DateTime? DueDate = null, Guid? AssetReferenceId = null,
    Guid? PanelId = null, Guid? GroupId = null, ChangeRequestLayer Layer = ChangeRequestLayer.Artwork,
    Guid? ScriptLineId = null, string? QuotedText = null);

/// <summary>Người chịu trách nhiệm báo đã sửa, ghi chú tuỳ chọn.</summary>
public sealed record ResolveChangeRequestRequest(string? Note);

/// <summary>Dùng cho mở lại (comment) và từ chối (lý do): đều bắt buộc.</summary>
public sealed record ChangeRequestCommentRequest(string? Comment);

/// <summary>Một Panel trong bố cục chụp lúc nộp. Cùng tên field với <c>PanelDto</c> để FE ghép trang bằng một kiểu dữ liệu.</summary>
public sealed record SubmissionPanelDto(Guid Id, Guid PageId, int PanelNumber, int ReadingOrder, string BoundingBox)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public static string Serialize(IEnumerable<Panel> panels) => JsonSerializer.Serialize(
        panels.OrderBy(p => p.PageId).ThenBy(p => p.PanelNumber)
            .Select(p => new SubmissionPanelDto(p.Id, p.PageId, p.PanelNumber, p.ReadingOrder, p.BoundingBox)), JsonOpts);

    /// <summary>JSON hỏng hoặc rỗng → danh sách rỗng (FE quay về bố cục hiện tại), không làm hỏng cả lịch sử nộp.</summary>
    public static IReadOnlyList<SubmissionPanelDto> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<SubmissionPanelDto>>(json, JsonOpts) ?? []; }
        catch (JsonException) { return []; }
    }
}

public sealed record ChangeRequestDto(
    Guid Id,
    Guid AssignmentId,
    Guid ChapterId,
    Guid ResponsibleUserId,
    Guid CreatedByUserId,
    string Description,
    string? RegionJson,
    DateTime? DueDate,
    ChangeRequestStatus Status,
    string? ResolutionNote,
    DateTime? ResolvedAt,
    string? ReviewerComment,
    Guid? ClosedByUserId,
    DateTime? ClosedAt,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    Guid? AssetReferenceId = null,  // phiên bản artwork mà vùng khoanh thuộc về
    Guid? PanelId = null,           // Panel của vùng khoanh
    Guid? ScriptLineId = null,      // dòng kịch bản bị nhận xét
    string? QuotedText = null,      // nguyên văn tại lần nộp
    Guid? PageId = null,            // Trang của yêu cầu (suy ra từ khung / việc bị trả về); chỉ có ở danh sách theo chương
    Guid? PipelineStageId = null)   // Công đoạn của việc bị trả về; chỉ có ở danh sách theo chương
{
    public Guid? GroupId { get; init; }
    public ChangeRequestLayer Layer { get; init; }
    public ChangeRequestReason Reason { get; init; }
    /// <summary>Ô lưới nhận yêu cầu; <c>AssignmentId</c> mang cùng id này vì client vẫn gom yêu cầu theo tên trường cũ.</summary>
    public Guid? StageTaskId { get; init; }
    public string? ObjectionReason { get; init; }
    public DateTime? ObjectedAt { get; init; }
    public int DisputeRound { get; init; }
    public DateTime? KeptAt { get; init; }
    public string? KeepReason { get; init; }

    public static ChangeRequestDto From(ChangeRequest c) => new(
        c.Id, c.WorkItemId, c.ChapterId, c.ResponsibleUserId, c.CreatedByUserId, c.Description,
        c.RegionJson, c.DueDate, c.Status, c.ResolutionNote, c.ResolvedAt, c.ReviewerComment, c.ClosedByUserId,
        c.ClosedAt, c.CreatedAt, c.UpdatedAt, c.AssetReferenceId, c.PanelId, c.ScriptLineId, c.QuotedText)
        {
            GroupId = c.GroupId,
            Layer = c.Layer,
            Reason = c.Reason,
            StageTaskId = c.StageTaskId,
            ObjectionReason = c.ObjectionReason,
            ObjectedAt = c.ObjectedAt,
            DisputeRound = c.DisputeRound,
            KeptAt = c.KeptAt,
            KeepReason = c.KeepReason
        };
}
