using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// Một lỗi nhất quán do kiểm tra bằng code tìm ra trên script của một Chapter (CF3 bước 4–5, BR-21).
/// <see cref="Fingerprint"/> định danh "cùng một lỗi" qua các lần chạy: lỗi đã Ignored/Rejected không bị báo lại,
/// trừ khi nguồn đổi (fingerprint đổi). Không xoá: trạng thái chuyển theo triage và các lần kiểm tra lại.
/// </summary>
public class ConsistencyFinding : BaseEntity
{
    /// <summary>Concurrency token ánh xạ cột hệ thống <c>xmin</c> (BR-11): triage và lượt kiểm lại ghi chồng nhau → 409, không ghi đè lặng lẽ.</summary>
    public uint RowVersion { get; private set; }

    public Guid ChapterId { get; private set; }
    /// <summary>Mã luật, vd SPEAKER_MISSING, ENTRY_NOT_YET_EFFECTIVE, RULE_PATTERN.</summary>
    public string RuleCode { get; private set; } = default!;
    /// <summary>ConsistencyRule do Producer cấu hình đã sinh ra finding này (null = luật dựng sẵn).</summary>
    public Guid? ConsistencyRuleId { get; private set; }
    public ConsistencyFindingSeverity Severity { get; private set; }
    public string Message { get; private set; } = default!;
    /// <summary>Trích nguyên văn phần vi phạm (dòng script / mục Bible) làm bằng chứng.</summary>
    public string? Evidence { get; private set; }
    public Guid? SceneId { get; private set; }
    /// <summary>Panel của finding ảnh (IMAGE_INCONSISTENCY). Trước đây Panel bị lưu nhầm vào <see cref="SceneId"/>.</summary>
    public Guid? PanelId { get; private set; }
    public Guid? ScriptLineId { get; private set; }
    public Guid? BibleEntryId { get; private set; }
    public string Fingerprint { get; private set; } = default!;
    public ConsistencyFindingStatus Status { get; private set; }
    public string? TriageNote { get; private set; }
    public Guid? TriagedByUserId { get; private set; }
    public DateTime? TriagedAt { get; private set; }
    /// <summary>Lần kiểm tra gần nhất còn thấy lỗi này.</summary>
    public DateTime LastDetectedAt { get; private set; }

    /// <summary>
    /// Lịch sử append-only mọi lần đổi trạng thái (BR-01, BR-21): triage của người và các lần kiểm lại mở lại / đóng.
    /// Trường Triage* chỉ là quyết định HIỆN TẠI (bị xoá khi lỗi mở lại); quyết định cũ luôn còn ở đây.
    /// </summary>
    public ICollection<ConsistencyFindingEvent> Events { get; private set; } = [];

    private ConsistencyFinding() { }

    public static ConsistencyFinding Create(
        Guid chapterId, string ruleCode, ConsistencyFindingSeverity severity, string message, string fingerprint,
        string? evidence = null, Guid? sceneId = null, Guid? scriptLineId = null, Guid? bibleEntryId = null,
        Guid? consistencyRuleId = null, Guid? panelId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);

        var now = DateTime.UtcNow;
        return new ConsistencyFinding
        {
            ChapterId = chapterId,
            RuleCode = ruleCode,
            ConsistencyRuleId = consistencyRuleId,
            Severity = severity,
            Message = message,
            Evidence = evidence,
            SceneId = sceneId,
            PanelId = panelId,
            ScriptLineId = scriptLineId,
            BibleEntryId = bibleEntryId,
            Fingerprint = fingerprint,
            Status = ConsistencyFindingStatus.Open,
            LastDetectedAt = now,
            CreatedAt = now
        };
    }

    /// <summary>Lỗi còn mở: chưa được kết luận là không phải lỗi / đã sửa.</summary>
    public bool IsOpen => IsOpenStatus(Status);

    /// <summary>
    /// MỘT định nghĩa "lỗi đang mở" cho mọi nơi đếm (cổng duyệt, Readiness, thống kê review, báo cáo ảnh):
    /// Open + Confirmed (lỗi thật chưa sửa) + NeedsClarification (chưa kết luận). Đếm lệch nhau thì UI báo 0 lỗi mà cổng vẫn chặn.
    /// </summary>
    public static bool IsOpenStatus(ConsistencyFindingStatus status) => status is ConsistencyFindingStatus.Open
        or ConsistencyFindingStatus.Confirmed or ConsistencyFindingStatus.NeedsClarification;

    /// <summary>Bản dịch được sang SQL của <see cref="IsOpenStatus"/> cho truy vấn EF.</summary>
    public static readonly System.Linq.Expressions.Expression<Func<ConsistencyFinding, bool>> OpenFilter = f =>
        f.Status == ConsistencyFindingStatus.Open || f.Status == ConsistencyFindingStatus.Confirmed
        || f.Status == ConsistencyFindingStatus.NeedsClarification;

    /// <summary>
    /// Editor triage (BR-21): Confirmed / Rejected / Ignored / NeedsClarification. Ignored và NeedsClarification bắt buộc ghi lý do / câu hỏi.
    /// Chỉ triage được lỗi đang mở.
    /// </summary>
    public void Triage(ConsistencyFindingStatus decision, string? note, Guid byUserId)
    {
        if (decision is not (ConsistencyFindingStatus.Confirmed or ConsistencyFindingStatus.Rejected
            or ConsistencyFindingStatus.Ignored or ConsistencyFindingStatus.NeedsClarification))
            throw new ArgumentException("Chỉ chọn được Confirmed, Rejected, Ignored hoặc NeedsClarification.", nameof(decision));
        if (decision is ConsistencyFindingStatus.Ignored or ConsistencyFindingStatus.NeedsClarification
            && string.IsNullOrWhiteSpace(note))
            throw new ArgumentException(decision == ConsistencyFindingStatus.Ignored
                ? "Bỏ qua lỗi bắt buộc ghi lý do (BR-21)."
                : "Cần làm rõ bắt buộc ghi câu hỏi cụ thể.", nameof(note));
        if (!IsOpen)
            throw new InvalidOperationException($"Finding đang ở trạng thái {Status}, không triage được.");

        var at = DateTime.UtcNow;
        var trimmed = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        Record(Status, decision, trimmed, byUserId, at);
        Status = decision;
        TriageNote = trimmed;
        TriagedByUserId = byUserId;
        TriagedAt = at;
        UpdatedAt = at;
    }

    private void Record(ConsistencyFindingStatus from, ConsistencyFindingStatus to, string? note, Guid? byUserId, DateTime at) =>
        Events.Add(ConsistencyFindingEvent.Create(Id, from, to, note, byUserId, at));

    /// <summary>
    /// Lần kiểm tra lại vẫn thấy lỗi: lỗi đã Resolved/Stale mở lại thành Open; Ignored/Rejected giữ nguyên (không báo lại).
    /// Có truyền thì làm mới thông điệp / bằng chứng / mức độ theo nguồn hiện tại (fingerprint không chứa câu chữ nên câu chữ có thể đã đổi).
    /// </summary>
    public void Redetected(DateTime at, string? message = null, string? evidence = null, ConsistencyFindingSeverity? severity = null)
    {
        LastDetectedAt = at;
        if (!string.IsNullOrWhiteSpace(message) && message != Message) { Message = message; UpdatedAt = at; }
        if (evidence is not null && evidence != Evidence) { Evidence = evidence; UpdatedAt = at; }
        if (severity is { } s && s != Severity) { Severity = s; UpdatedAt = at; }
        if (Status is ConsistencyFindingStatus.Resolved or ConsistencyFindingStatus.Stale)
        {
            // Quyết định cũ (TriageNote/By/At) bị xoá khỏi trạng thái hiện tại nhưng vẫn nằm trong Events
            Record(Status, ConsistencyFindingStatus.Open, "Lượt kiểm lại phát hiện lại lỗi", null, at);
            Status = ConsistencyFindingStatus.Open;
            TriageNote = null;
            TriagedByUserId = null;
            TriagedAt = null;
            UpdatedAt = at;
        }
    }

    /// <summary>
    /// Nguồn đối chiếu đổi (vd. thiết kế Bible khoá canon bản mới) nên kết luận cũ không còn chắc đúng: lỗi đang mở → Stale
    /// tới lần kiểm sau (kiểm lại vẫn thấy thì <see cref="Redetected"/> mở lại). Ghi lịch sử, không người thực hiện.
    /// </summary>
    public void SourceChanged(string note, DateTime at)
    {
        if (!IsOpenStatus(Status)) return;
        Record(Status, ConsistencyFindingStatus.Stale, note, null, at);
        Status = ConsistencyFindingStatus.Stale;
        UpdatedAt = at;
    }

    /// <summary>Lần kiểm tra lại không còn thấy lỗi: Confirmed → Resolved (đã sửa); Open/NeedsClarification → Stale (nguồn đã đổi).</summary>
    public void NoLongerDetected(DateTime at)
    {
        var to = Status switch
        {
            ConsistencyFindingStatus.Confirmed => ConsistencyFindingStatus.Resolved,
            ConsistencyFindingStatus.Open or ConsistencyFindingStatus.NeedsClarification => ConsistencyFindingStatus.Stale,
            _ => (ConsistencyFindingStatus?)null
        };
        if (to is not { } next) return;
        Record(Status, next, "Lượt kiểm lại không còn thấy lỗi", null, at);
        Status = next;
        UpdatedAt = at;
    }
}
