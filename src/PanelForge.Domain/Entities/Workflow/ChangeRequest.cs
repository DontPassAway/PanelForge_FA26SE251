using System.Text.Json;
using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Workflow;

/// <summary>
/// Yêu cầu sửa do Editor tạo khi trả việc về (CF3 bước 7–9). Gắn Assignment, lần nộp bị từ chối, người chịu trách nhiệm,
/// hạn, và vùng tuỳ chọn (tọa độ chuẩn hóa 0–1 của ảnh gốc). Vòng đời: Open → Resolved → Verified;
/// Resolved → Open nếu chưa đạt; Open → Rejected khi chấp nhận phản đối.
/// </summary>
public class ChangeRequest : BaseEntity
{
    /// <summary>Việc V2 nhận yêu cầu; null khi yêu cầu thuộc ô lưới V3 (<see cref="StageTaskId"/>). Đúng một trong hai có giá trị.</summary>
    public Guid? AssignmentId { get; private set; }
    /// <summary>Ô lưới V3 (công đoạn × trang) nhận yêu cầu sửa; null với việc V2.</summary>
    public Guid? StageTaskId { get; private set; }
    public Guid ChapterId { get; private set; }
    public Guid? SubmissionId { get; private set; }
    public Guid ResponsibleUserId { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public string Description { get; private set; } = default!;
    /// <summary>JSON <c>{ "x", "y", "w", "h" }</c> trong khoảng 0–1; null = áp dụng cho cả item.</summary>
    public string? RegionJson { get; private set; }
    /// <summary>Phiên bản artwork (AssetReference) mà vùng khoanh thuộc về; null = không gắn ảnh cụ thể (CF3 bước 3).</summary>
    public Guid? AssetReferenceId { get; private set; }
    /// <summary>Panel mà vùng khoanh thuộc về (FE suy từ vùng giao lớn nhất); null = không xác định.</summary>
    public Guid? PanelId { get; private set; }
    public Guid? GroupId { get; private set; }
    public ChangeRequestLayer Layer { get; private set; }
    /// <summary>Phân cảnh kịch bản bị nhận xét (cổng Script); null với yêu cầu sửa trên tranh.</summary>
    public Guid? SceneId { get; private set; }
    /// <summary>Dòng kịch bản bị nhận xét; null = nhận xét cả phân cảnh hoặc cả bài nộp.</summary>
    public Guid? ScriptLineId { get; private set; }
    /// <summary>
    /// Nguyên văn đoạn kịch bản tại lần nộp bị nhận xét. Dòng có thể bị Writer sửa sau đó; trích dẫn giữ yêu cầu sửa
    /// gắn đúng phiên bản Editor đã đọc (CF3 bước 3).
    /// </summary>
    public string? QuotedText { get; private set; }
    /// <summary>BR-34: Ngôn ngữ nhận xét cho công đoạn Lettering (null = ngôn ngữ gốc/artwork).</summary>
    public string? LanguageCode { get; private set; }
    public DateTime? DueDate { get; private set; }
    public ChangeRequestStatus Status { get; private set; }

    public string? ResolutionNote { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    /// <summary>Comment của Editor khi mở lại hoặc từ chối.</summary>
    public string? ReviewerComment { get; private set; }
    public Guid? ClosedByUserId { get; private set; }
    public DateTime? ClosedAt { get; private set; }
    public string? ObjectionReason { get; private set; }
    public DateTime? ObjectedAt { get; private set; }
    /// <summary>Số vòng tranh luận (tăng mỗi lần người làm phản đối).</summary>
    public int DisputeRound { get; private set; }
    /// <summary>Thời điểm Editor/Producer bác phản đối, giữ nguyên yêu cầu sửa.</summary>
    public DateTime? KeptAt { get; private set; }
    /// <summary>Lý do giữ yêu cầu sau khi bị phản đối.</summary>
    public string? KeepReason { get; private set; }

    private ChangeRequest() { }

    public static ChangeRequest Create(
        Guid assignmentId, Guid chapterId, Guid? submissionId, Guid responsibleUserId, Guid createdByUserId,
        string description, string? regionJson = null, DateTime? dueDate = null, Guid? assetReferenceId = null, Guid? panelId = null,
        Guid? sceneId = null, Guid? scriptLineId = null, string? quotedText = null,
        Guid? groupId = null, ChangeRequestLayer layer = ChangeRequestLayer.Artwork, string? languageCode = null)
    {
        if (scriptLineId is not null && sceneId is null)
            throw new ArgumentException("Nhận xét dòng kịch bản phải kèm phân cảnh chứa dòng đó.", nameof(sceneId));

        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (ValidateRegion(regionJson) is { } regionError) throw new ArgumentException(regionError, nameof(regionJson));

        return new ChangeRequest
        {
            AssignmentId = assignmentId,
            ChapterId = chapterId,
            SubmissionId = submissionId,
            ResponsibleUserId = responsibleUserId,
            CreatedByUserId = createdByUserId,
            Description = description.Trim(),
            RegionJson = string.IsNullOrWhiteSpace(regionJson) ? null : regionJson.Trim(),
            AssetReferenceId = assetReferenceId,
            PanelId = panelId,
            GroupId = groupId,
            Layer = layer,
            SceneId = sceneId,
            ScriptLineId = scriptLineId,
            QuotedText = string.IsNullOrWhiteSpace(quotedText) ? null : quotedText.Trim(),
            LanguageCode = string.IsNullOrWhiteSpace(languageCode) ? null : languageCode.Trim(),
            DueDate = dueDate,
            Status = ChangeRequestStatus.Open,
            CreatedAt = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Lưới V3 (Module 3 mục 1, REV-01/02): yêu cầu sửa khoanh trên một khung của ô (công đoạn × trang). Người chịu trách nhiệm là
    /// người giữ ô; các yêu cầu sinh từ cùng một vùng khoanh dùng chung <paramref name="groupId"/>.
    /// </summary>
    public static ChangeRequest CreateForStageTask(
        Guid stageTaskId, Guid chapterId, Guid responsibleUserId, Guid createdByUserId, string description,
        string? regionJson = null, Guid? panelId = null, Guid? groupId = null,
        ChangeRequestLayer layer = ChangeRequestLayer.Artwork, Guid? assetReferenceId = null, DateTime? dueDate = null)
    {
        var cr = Create(Guid.Empty, chapterId, null, responsibleUserId, createdByUserId, description, regionJson, dueDate,
            assetReferenceId, panelId, groupId: groupId, layer: layer);
        cr.AssignmentId = null;
        cr.StageTaskId = stageTaskId;
        return cr;
    }

    /// <summary>Id việc nhận yêu cầu (V2) hoặc ô lưới (V3), dùng làm đích thông báo.</summary>
    public Guid WorkItemId => AssignmentId ?? StageTaskId ?? Guid.Empty;

    public void SetLanguageCode(string? languageCode) => LanguageCode = string.IsNullOrWhiteSpace(languageCode) ? null : languageCode.Trim();

    /// <summary>Open → Resolved (người chịu trách nhiệm báo đã sửa).</summary>
    public void Resolve(string? note)
    {
        Require(ChangeRequestStatus.Open, ChangeRequestStatus.Resolved);
        Status = ChangeRequestStatus.Resolved;
        ResolutionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        ResolvedAt = DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Resolved → Verified (Editor xác minh đã đạt).</summary>
    public void Verify(Guid byUserId, string? comment = null)
    {
        Require(ChangeRequestStatus.Resolved, ChangeRequestStatus.Verified);
        Close(ChangeRequestStatus.Verified, byUserId, string.IsNullOrWhiteSpace(comment) ? null : comment.Trim());
    }

    /// <summary>Resolved → Open (Editor thấy chưa đạt); comment bắt buộc.</summary>
    public void Reopen(string comment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(comment);
        Require(ChangeRequestStatus.Resolved, ChangeRequestStatus.Open);
        Status = ChangeRequestStatus.Open;
        ReviewerComment = comment.Trim();
        ResolvedAt = null;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Open → Rejected (chấp nhận phản đối); lý do bắt buộc.</summary>
    public void Reject(Guid byUserId, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Require(ChangeRequestStatus.Open, ChangeRequestStatus.Rejected);
        Close(ChangeRequestStatus.Rejected, byUserId, reason.Trim());
    }

    /// <summary>Ghi nhận phản đối của người chịu trách nhiệm (CR vẫn Open); lý do bắt buộc.</summary>
    public void Object(Guid byUserId, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (byUserId != ResponsibleUserId)
            throw new InvalidOperationException("Chỉ người chịu trách nhiệm mới có quyền phản đối yêu cầu sửa.");
        if (Status != ChangeRequestStatus.Open)
            throw new InvalidOperationException($"Chỉ phản đối được khi yêu cầu sửa đang mở (Open), hiện là {Status}.");

        ObjectionReason = reason.Trim();
        ObjectedAt = DateTime.UtcNow;
        DisputeRound++;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Bác bỏ phản đối, giữ nguyên yêu cầu sửa (CR vẫn Open, xoá trạng thái phản đối hiện tại nhưng lưu lịch sử KeptAt, KeepReason và DisputeRound).</summary>
    public void KeepAfterObjection(Guid byUserId, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (Status != ChangeRequestStatus.Open)
            throw new InvalidOperationException($"Chỉ có thể giữ yêu cầu khi yêu cầu sửa đang mở (Open), hiện là {Status}.");
        if (ObjectedAt is null && string.IsNullOrWhiteSpace(ObjectionReason))
            throw new InvalidOperationException("Yêu cầu sửa hiện không ở trạng thái bị phản đối.");

        KeepReason = reason.Trim();
        KeptAt = DateTime.UtcNow;
        ObjectionReason = null;
        ObjectedAt = null;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Chuyển giao: yêu cầu còn mở đi theo phần việc sang việc/người mới. Lịch sử (người tạo, lần nộp gốc, mô tả) giữ nguyên;
    /// yêu cầu đã đóng ở lại với việc cũ.
    /// </summary>
    public void TransferTo(Guid assignmentId, Guid responsibleUserId)
    {
        if (IsClosed) throw new InvalidOperationException("Yêu cầu sửa đã đóng, không chuyển giao.");
        AssignmentId = assignmentId;
        ResponsibleUserId = responsibleUserId;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Lưới V3: ô đổi người thì yêu cầu còn mở đi theo ô sang người mới (ASG-08). Yêu cầu người cũ đã báo sửa (Resolved) nhưng
    /// chưa nộp về lại Open để người mới rà soát, nếu không người mới không thấy mà Editor vẫn không duyệt được (guard 5a).
    /// </summary>
    public void TransferStageTaskTo(Guid responsibleUserId)
    {
        if (StageTaskId is null) throw new InvalidOperationException("Chỉ chuyển yêu cầu sửa của ô lưới.");
        if (IsClosed) throw new InvalidOperationException("Yêu cầu sửa đã đóng, không chuyển giao.");
        if (responsibleUserId == ResponsibleUserId) return;
        ResponsibleUserId = responsibleUserId;
        if (Status == ChangeRequestStatus.Resolved)
        {
            Status = ChangeRequestStatus.Open;
            ReviewerComment = "Chuyển người phụ trách — cần rà soát lại yêu cầu sửa.";
            ResolvedAt = null;
        }
        UpdatedAt = DateTime.UtcNow;
    }

    public void ReassignPanel(Guid? panelId) => PanelId = panelId;

    /// <summary>Còn mở thì chặn nộp lại / duyệt: Open và Resolved (chưa xác minh) đều chưa đóng.</summary>
    public bool IsClosed => Status is ChangeRequestStatus.Verified or ChangeRequestStatus.Rejected;

    /// <summary>Trả thông báo lỗi nếu <paramref name="regionJson"/> không phải <c>{x,y,w,h}</c> hợp lệ trong 0–1; null nếu hợp lệ hoặc bỏ trống.</summary>
    public static string? ValidateRegion(string? regionJson)
    {
        if (string.IsNullOrWhiteSpace(regionJson)) return null;

        const string Format = "Vùng phải là JSON { \"x\", \"y\", \"w\", \"h\" } theo tọa độ chuẩn hóa 0–1 (w, h > 0, không vượt khỏi ảnh).";
        try
        {
            using var doc = JsonDocument.Parse(regionJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return Format;

            double Get(string name) =>
                doc.RootElement.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : double.NaN;

            double x = Get("x"), y = Get("y"), w = Get("w"), h = Get("h");
            if (double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(w) || double.IsNaN(h)) return Format;
            if (x < 0 || y < 0 || w <= 0 || h <= 0 || x + w > 1.0000001 || y + h > 1.0000001) return Format;
            return null;
        }
        catch (JsonException)
        {
            return Format;
        }
    }

    private void Close(ChangeRequestStatus status, Guid byUserId, string? comment)
    {
        Status = status;
        ClosedByUserId = byUserId;
        ClosedAt = DateTime.UtcNow;
        if (comment is not null) ReviewerComment = comment;
        UpdatedAt = DateTime.UtcNow;
    }

    private void Require(ChangeRequestStatus from, ChangeRequestStatus to)
    {
        if (Status != from)
            throw new InvalidOperationException($"Yêu cầu sửa đang ở trạng thái {Status}, cần {from} để chuyển sang {to}.");
    }
}
