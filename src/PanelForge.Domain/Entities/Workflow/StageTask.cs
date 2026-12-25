using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Workflow;

/// <summary>
/// Ô việc của lưới giao việc V3: một Trang × một Công đoạn (<see cref="PageId"/> null = công đoạn cấp Chương).
/// Mỗi ô tối đa một người qua lô <see cref="LotId"/> (<see cref="StageTaskLot"/>). Cờ <see cref="IsInputOutdated"/> bật khi công đoạn tiền đề
/// bị mở lại sau khi ô đã bắt đầu; khi cờ bật thì không Start/Submit/Approve được cho tới khi xử lý Impact Review.
/// </summary>
public class StageTask : BaseEntity
{
    public const int MaxOutdatedReasonLength = 500;

    public Guid SeriesId { get; private set; }
    public Guid ChapterId { get; private set; }
    public Guid PipelineStageId { get; private set; }
    public Guid? PageId { get; private set; }
    public Guid? LotId { get; private set; }
    public StageTaskStatus Status { get; private set; } = StageTaskStatus.Unassigned;
    public bool IsInputOutdated { get; private set; }
    public string? OutdatedReason { get; private set; }
    /// <summary>Lý do Producer/hệ thống mở lại ô đã duyệt; xoá khi nộp lại.</summary>
    public string? ReopenReason { get; private set; }
    /// <summary>
    /// Panel của trang cần xem/sửa lại ở lần gắn cờ hiện tại (đầu vào lỗi thời do kịch bản đổi, hoặc mở lại / yêu cầu sửa từ
    /// góp ý ghim trên Panel — Q27). Rỗng = cả trang. Ô vẫn là một việc cấp trang; danh sách chỉ khoanh phạm vi cho người làm,
    /// Panel ngoài danh sách giữ nguyên ảnh đã duyệt. Xoá khi nộp lại, Impact Review giữ nguyên, bỏ gán hoặc huỷ; giao lại thì giữ cho người mới.
    /// </summary>
    public List<Guid> FlaggedPanelIds { get; private set; } = [];
    public Guid? ReviewerUserId { get; private set; }
    /// <summary>UHC-S1: lúc Editor mở duyệt; chỉ có giá trị khi ô đang UnderReview.</summary>
    public DateTime? ReviewClaimedAt { get; private set; }
    public Guid? CurrentSubmissionId { get; private set; }
    public DateTime? StartedAt { get; private set; }
    /// <summary>
    /// Lúc ô vừa có người vừa đủ tiền đề mà chưa bắt đầu (Assign Automation N4). Mốc cho R3 tính 'bị ngâm'.
    /// Null khi chưa sẵn sàng, đã bắt đầu, bỏ gán, huỷ hoặc đầu vào lỗi thời.
    /// </summary>
    public DateTime? ReadyAt { get; private set; }
    public int ReworkRound { get; private set; }

    /// <summary>Concurrency token ánh xạ cột hệ thống <c>xmin</c> của PostgreSQL.</summary>
    public uint RowVersion { get; private set; }

    private StageTask() { }

    public static StageTask Create(Guid seriesId, Guid chapterId, Guid pipelineStageId, Guid? pageId) => new()
    {
        SeriesId = seriesId,
        ChapterId = chapterId,
        PipelineStageId = pipelineStageId,
        PageId = pageId,
        CreatedAt = DateTime.UtcNow
    };

    private bool HasStarted => Status is StageTaskStatus.InProgress or StageTaskStatus.Submitted
        or StageTaskStatus.UnderReview or StageTaskStatus.Approved or StageTaskStatus.ReworkRequired;

    /// <summary>
    /// Giao vào lô (lần đầu hoặc Transfer sang lô của người khác). Người mới chưa bắt đầu nên ô về Assigned, trừ ô đang
    /// Cần sửa: giữ ReworkRequired để người mới biết đây là việc sửa (ASG-08). Panel cần sửa đi theo ô sang người mới.
    /// </summary>
    /// <param name="prerequisitesApproved">Mọi tiền đề trực tiếp đã duyệt: ô sẵn sàng ngay nên ghi <see cref="ReadyAt"/>.</param>
    public void AssignTo(Guid lotId, bool prerequisitesApproved = false)
    {
        if (lotId == Guid.Empty) throw new ArgumentException("Thiếu lô giao việc.", nameof(lotId));
        if (Status is not (StageTaskStatus.Unassigned or StageTaskStatus.Assigned
            or StageTaskStatus.InProgress or StageTaskStatus.ReworkRequired))
            throw Invalid("giao việc");

        LotId = lotId;
        if (Status != StageTaskStatus.ReworkRequired) Status = StageTaskStatus.Assigned;
        ClearOutdated();
        ReadyAt = prerequisitesApproved ? DateTime.UtcNow : null;
        Touch();
    }

    /// <summary>
    /// Ô đang làm sang lô mới mà vẫn cùng người giữ (đổi hạn hoặc tách lô): giữ nguyên trạng thái và tiến độ.
    /// </summary>
    public void MoveToLot(Guid lotId)
    {
        if (lotId == Guid.Empty) throw new ArgumentException("Thiếu lô giao việc.", nameof(lotId));
        if (Status is not (StageTaskStatus.InProgress or StageTaskStatus.ReworkRequired)) throw Invalid("chuyển lô");
        LotId = lotId;
        Touch();
    }

    public void Unassign()
    {
        if (Status is not (StageTaskStatus.Assigned or StageTaskStatus.InProgress or StageTaskStatus.ReworkRequired))
            throw Invalid("bỏ gán");

        LotId = null;
        Status = StageTaskStatus.Unassigned;
        ReviewerUserId = null;
        ReadyAt = null;
        ClearOutdated();
        FlaggedPanelIds = [];
        Touch();
    }

    /// <summary>
    /// UHC-08 "Để Producer giao": người nộp đã rời, ô vừa bị yêu cầu sửa giữ ReworkRequired và Panel cần sửa nhưng không còn
    /// người nhận. Producer giao lại như ô chưa giao.
    /// </summary>
    public void DetachHolder()
    {
        if (Status != StageTaskStatus.ReworkRequired) throw Invalid("bỏ người giữ");
        LotId = null;
        Touch();
    }

    /// <summary>Ô chưa có người nhận: chưa giao lần nào, hoặc cần sửa mà người nộp đã rời.</summary>
    public bool AwaitsAssignee =>
        Status == StageTaskStatus.Unassigned || (Status == StageTaskStatus.ReworkRequired && LotId is null);

    /// <param name="prerequisitesApproved">Mọi ô tiền đề trực tiếp đã Approved và không mang cờ lỗi thời.</param>
    public void Start(bool prerequisitesApproved)
    {
        if (Status is not (StageTaskStatus.Assigned or StageTaskStatus.ReworkRequired)) throw Invalid("bắt đầu");
        if (!prerequisitesApproved) throw new InvalidOperationException("Công đoạn trước của trang này chưa được duyệt.");
        EnsureInputCurrent();

        Status = StageTaskStatus.InProgress;
        StartedAt ??= DateTime.UtcNow;
        ReadyAt = null;
        Touch();
    }

    public const string ResubmitUnderReviewMessage =
        "Editor đã mở duyệt ô này nên không nộp bản mới được nữa; chờ Editor duyệt xong, trả bài hoặc nhả khoá duyệt.";

    /// <summary>
    /// Nộp ô đang làm, hoặc nộp bản mới khi ô còn Submitted (BR-27, chốt 2026-12-03): bản mới thay bản đang chờ, người gọi
    /// chuyển lần nộp cũ sang Superseded. Editor đã mở duyệt (UnderReview) thì không nộp chồng được.
    /// </summary>
    /// <param name="submissionId">Lần nộp (<see cref="StageTaskSubmission"/>) vừa tạo cho lần nộp này.</param>
    /// <param name="isApprovalGate">Công đoạn có cổng duyệt; không có thì nộp là tự duyệt.</param>
    public void Submit(Guid? submissionId, bool isApprovalGate)
    {
        if (Status == StageTaskStatus.UnderReview) throw new InvalidOperationException(ResubmitUnderReviewMessage);
        var isResubmit = Status == StageTaskStatus.Submitted && isApprovalGate;
        if (Status != StageTaskStatus.InProgress && !isResubmit) throw Invalid("nộp");
        EnsureInputCurrent();

        CurrentSubmissionId = submissionId;
        ReopenReason = null;
        FlaggedPanelIds = []; // đã sửa xong phạm vi được khoanh, người duyệt xem lại cả trang
        ReviewerUserId = null; // N5: gợi ý người duyệt của lần nộp trước không còn đúng
        Status = isApprovalGate ? StageTaskStatus.Submitted : StageTaskStatus.Approved;
        Touch();
    }

    /// <summary>
    /// Duyệt cấp chương (Q42): Editor đọc lại cả chương rồi xác nhận, ô Review cấp chương xong luôn, không qua Nộp/Duyệt.
    /// </summary>
    public void ConfirmChapterReview(Guid editorUserId, bool prerequisitesApproved)
    {
        if (PageId is not null) throw new InvalidOperationException("Chỉ ô cấp chương mới xác nhận duyệt chương được.");
        if (Status is StageTaskStatus.Approved or StageTaskStatus.Cancelled) throw Invalid("xác nhận duyệt chương");
        if (!prerequisitesApproved) throw new InvalidOperationException("Còn trang chưa qua duyệt Final.");
        EnsureInputCurrent();

        ReviewerUserId = editorUserId;
        StartedAt ??= DateTime.UtcNow;
        ReadyAt = null;
        Status = StageTaskStatus.Approved;
        Touch();
    }

    public void Withdraw()
    {
        if (Status != StageTaskStatus.Submitted) throw Invalid("rút bài");
        ReviewerUserId = null;
        Status = StageTaskStatus.InProgress;
        Touch();
    }

    /// <summary>
    /// R2 (Assign Automation): gợi ý người duyệt cho ô vừa nộp. Gán mềm: ô vẫn Submitted, người khác vẫn mở duyệt được
    /// (OpenReview ghi đè), người làm vẫn rút bài được.
    /// </summary>
    public void SuggestReviewer(Guid reviewerUserId)
    {
        if (reviewerUserId == Guid.Empty) throw new ArgumentException("Thiếu người duyệt.", nameof(reviewerUserId));
        if (Status != StageTaskStatus.Submitted) throw Invalid("gợi ý người duyệt");
        ReviewerUserId = reviewerUserId;
        Touch();
    }

    public void OpenReview(Guid reviewerUserId)
    {
        if (Status != StageTaskStatus.Submitted) throw Invalid("mở duyệt");
        ReviewerUserId = reviewerUserId;
        Status = StageTaskStatus.UnderReview;
        ReviewClaimedAt = DateTime.UtcNow;
        Touch();
    }

    public void ReleaseReview()
    {
        if (Status != StageTaskStatus.UnderReview) throw Invalid("trả về hàng đợi duyệt");
        ReviewerUserId = null;
        Status = StageTaskStatus.Submitted;
        Touch();
    }

    public void Approve()
    {
        if (Status != StageTaskStatus.UnderReview) throw Invalid("duyệt");
        EnsureInputCurrent();
        Status = StageTaskStatus.Approved;
        Touch();
    }

    /// <summary>
    /// Editor yêu cầu sửa. Nếu tiền đề đã duyệt lại thì gỡ cờ lỗi thời luôn, để người làm Start lại được
    /// (nếu không, ô kẹt ở ReworkRequired mãi vì Start đòi cờ tắt).
    /// </summary>
    /// <param name="panelIds">Panel cần sửa (góp ý ghim trên Panel); null/rỗng = cả trang.</param>
    public void RequestChanges(bool prerequisitesApproved, IEnumerable<Guid>? panelIds = null)
    {
        if (Status != StageTaskStatus.UnderReview) throw Invalid("yêu cầu sửa");
        Status = StageTaskStatus.ReworkRequired;
        ReworkRound++;
        if (prerequisitesApproved)
        {
            ClearOutdated();
            ReadyAt = DateTime.UtcNow;
        }
        FlagPanels(panelIds, alreadyFlagged: IsInputOutdated);
        Touch();
    }

    /// <summary>Mở lại ô đã duyệt (thay cho ReturnWork). Không cho mở khi đầu vào đang lỗi thời: phải qua Impact Review.</summary>
    /// <param name="panelIds">Q27/REV-09: chỉ các Panel lỗi cần sửa, Panel khác giữ ảnh đã duyệt; null/rỗng = cả trang.</param>
    public void Reopen(string? reason = null, IEnumerable<Guid>? panelIds = null)
    {
        if (Status != StageTaskStatus.Approved) throw Invalid("mở lại");
        EnsureInputCurrent();
        var trimmed = reason?.Trim();
        ReopenReason = string.IsNullOrEmpty(trimmed) ? null : trimmed.Length <= MaxOutdatedReasonLength ? trimmed : trimmed[..MaxOutdatedReasonLength];
        FlagPanels(panelIds, alreadyFlagged: false);
        Status = StageTaskStatus.ReworkRequired;
        ReworkRound++;
        ReadyAt = DateTime.UtcNow; // ô đã duyệt nên tiền đề đã đủ (đầu vào lỗi thời bị chặn ở trên)
        Touch();
    }

    /// <summary>
    /// Ô đang sửa nhận thêm một lỗi (vd. Editor ghim góp ý thứ hai lên Panel khác): nới phạm vi Panel, không đổi trạng thái.
    /// Lỗi không gắn Panel (null/rỗng) → cả trang.
    /// </summary>
    public void ExtendRework(IEnumerable<Guid>? panelIds)
    {
        if (Status != StageTaskStatus.ReworkRequired) throw Invalid("thêm lỗi cần sửa vào");
        FlagPanels(panelIds, alreadyFlagged: true);
        Touch();
    }

    /// <summary>
    /// BR-27.1 Self-Rollback: chính người làm lùi công đoạn tiền đề (Pencil) của trang. Ô đang làm chưa nộp về Assigned
    /// (giữ lô, ảnh đã tải vẫn còn), chờ tiền đề nộp lại rồi Start lại; không cần Impact Review vì cùng một người tự sửa.
    /// </summary>
    public void ReturnToWaiting()
    {
        if (Status is not (StageTaskStatus.Assigned or StageTaskStatus.InProgress or StageTaskStatus.ReworkRequired))
            throw Invalid("đưa về chờ công đoạn trước");
        if (Status == StageTaskStatus.InProgress) Status = StageTaskStatus.Assigned;
        ReadyAt = null;
        Touch();
    }

    /// <summary>Công đoạn tiền đề bị mở lại. Chỉ gắn cờ cho ô đã bắt đầu; ô chưa bắt đầu vẫn bị chặn Start bởi tiền đề.</summary>
    /// <param name="panelIds">Panel bị ảnh hưởng (vd. dòng kịch bản đổi nằm ở Panel nào); null/rỗng = cả trang.</param>
    public void MarkInputOutdated(string reason, IEnumerable<Guid>? panelIds = null)
    {
        if (!HasStarted) return;
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        FlagPanels(panelIds, alreadyFlagged: IsInputOutdated || Status == StageTaskStatus.ReworkRequired);
        var trimmed = reason.Trim();
        IsInputOutdated = true;
        OutdatedReason = trimmed.Length <= MaxOutdatedReasonLength ? trimmed : trimmed[..MaxOutdatedReasonLength];
        ReadyAt = null;
        Touch();
    }

    /// <summary>
    /// Impact Review: Keep gỡ cờ và giữ nguyên trạng thái; Rework đưa ô về ReworkRequired và gỡ cờ.
    /// Chỉ chạy khi mọi tiền đề trực tiếp đã duyệt lại, nếu không cờ sẽ sai ngay khi tiền đề nộp lại.
    /// Người gọi lo từ chối Submission đang chờ và tạo Change Request khi Rework.
    /// </summary>
    public void ResolveImpact(bool keep, bool prerequisitesApproved)
    {
        if (!IsInputOutdated) throw new InvalidOperationException("Ô này không mang cờ đầu vào lỗi thời.");
        if (!HasStarted) throw Invalid("xử lý Impact Review");
        if (!prerequisitesApproved)
            throw new InvalidOperationException("Công đoạn trước chưa được duyệt lại, chưa xử lý Impact Review được.");

        if (!keep)
        {
            Status = StageTaskStatus.ReworkRequired; // giữ FlaggedPanelIds: người làm biết sửa Panel nào
            ReadyAt = DateTime.UtcNow;
        }
        else if (Status != StageTaskStatus.ReworkRequired)
        {
            FlaggedPanelIds = [];
        }
        ClearOutdated();
        Touch();
    }

    /// <summary>Trang bị xoá hoặc bỏ khỏi chương sau khi mở lại bước chốt trang.</summary>
    public void Cancel()
    {
        if (Status == StageTaskStatus.Cancelled) return;
        Status = StageTaskStatus.Cancelled;
        ReadyAt = null;
        ClearOutdated();
        FlaggedPanelIds = [];
        Touch();
    }

    /// <summary>Tiền đề cuối cùng vừa được duyệt: ô đã có người và chưa bắt đầu thì ghi mốc sẵn sàng (chỉ khi đang trống).</summary>
    public void MarkReady()
    {
        if (ReadyAt is not null || LotId is null || IsInputOutdated) return;
        if (Status is not (StageTaskStatus.Assigned or StageTaskStatus.ReworkRequired)) return;
        ReadyAt = DateTime.UtcNow;
        Touch();
    }

    /// <summary>Tiền đề bị mở lại: ô hạ nguồn không còn sẵn sàng. Cần riêng vì <see cref="MarkInputOutdated"/> bỏ qua ô chưa bắt đầu.</summary>
    public void ClearReady()
    {
        if (ReadyAt is null) return;
        ReadyAt = null;
        Touch();
    }

    /// <summary>N5: bỏ gợi ý người duyệt (Editor rời Studio hoặc đổi vai trò). Ô đang UnderReview dùng <see cref="ReleaseReview"/>.</summary>
    public void ClearSuggestedReviewer()
    {
        if (Status == StageTaskStatus.UnderReview) throw Invalid("bỏ gợi ý người duyệt");
        if (ReviewerUserId is null) return;
        ReviewerUserId = null;
        Touch();
    }

    /// <summary>Công đoạn được bật lại (hoặc trang được khôi phục): ô đã huỷ trở về chưa giao, không mang theo lô cũ.</summary>
    public void Revive()
    {
        if (Status != StageTaskStatus.Cancelled) throw Invalid("dùng lại");
        LotId = null;
        ReviewerUserId = null;
        CurrentSubmissionId = null;
        FlaggedPanelIds = [];
        Status = StageTaskStatus.Unassigned;
        Touch();
    }

    private void EnsureInputCurrent()
    {
        if (IsInputOutdated)
            throw new InvalidOperationException("Đầu vào của ô này đã lỗi thời, cần xử lý Impact Review trước.");
    }

    /// <summary>
    /// Khoanh phạm vi Panel. Cờ đang bật (lỗi thời hoặc đang sửa) thì gộp với phạm vi cũ: một trong hai là cả trang → cả trang,
    /// ngược lại hợp hai danh sách. Cờ mới hoàn toàn thì lấy đúng danh sách mới.
    /// </summary>
    private void FlagPanels(IEnumerable<Guid>? panelIds, bool alreadyFlagged)
    {
        var wanted = panelIds?.Where(id => id != Guid.Empty).Distinct().ToList() ?? [];
        FlaggedPanelIds = !alreadyFlagged ? wanted
            : FlaggedPanelIds.Count == 0 || wanted.Count == 0 ? []
            : FlaggedPanelIds.Union(wanted).ToList();
    }

    private void ClearOutdated()
    {
        IsInputOutdated = false;
        OutdatedReason = null;
    }

    private void Touch()
    {
        // Mọi chuyển trạng thái đều qua đây: rời UnderReview bằng đường nào thì khoá duyệt cũng hết.
        if (Status != StageTaskStatus.UnderReview) ReviewClaimedAt = null;
        UpdatedAt = DateTime.UtcNow;
    }

    private InvalidOperationException Invalid(string action) =>
        new($"Không thể {action} ô việc đang ở trạng thái {Status}.");
}
