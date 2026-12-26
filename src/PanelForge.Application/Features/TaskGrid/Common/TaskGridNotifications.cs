using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Common;

/// <summary>
/// Thông báo của lưới giao việc (BR-14). <c>assignmentId</c> để null, FE mở lưới theo <c>chapterId</c>. Handler thêm vào DbContext cùng lần Save với thay đổi ô.
/// </summary>
internal static class TaskGridNotifications
{
    /// <summary>Đoạn tiêu đề cố định để nhật ký Automation nhận ra thông báo R1 bỏ qua / R3 báo trễ.</summary>
    public const string SkippedTitleMarker = "có ô chưa tự giao được";
    public const string EscalatedTitlePrefix = "Lô việc trễ hạn quá";

    private static string Cells(int count) => count == 1 ? "1 ô" : $"{count} ô";

    public static Notification Assigned(StageTaskLot lot, int taskCount, string stageName)
    {
        var due = lot.DueDate is { } d ? $" (hạn {d:yyyy-MM-dd HH:mm} UTC)" : "";
        return Notification.Create(lot.AssigneeUserId, NotificationType.AssignmentAssigned,
            $"Bạn được giao {Cells(taskCount)} – {stageName}", (lot.Brief is { Length: > 0 } b ? b : stageName) + due,
            chapterId: lot.ChapterId);
    }

    public static Notification Submitted(Guid reviewerId, Guid chapterId, decimal chapterNumber, int taskCount) => Notification.Create(
        reviewerId, NotificationType.AssignmentSubmitted, $"Có {Cells(taskCount)} mới nộp chờ duyệt",
        $"Chương {chapterNumber}: mở lưới giao việc để duyệt.", chapterId: chapterId);

    public static Notification Unassigned(Guid userId, Guid chapterId, int taskCount) => Notification.Create(
        userId, NotificationType.AssignmentUnassigned, "Bạn đã được gỡ khỏi việc", $"Producer gỡ bạn khỏi {Cells(taskCount)}.",
        chapterId: chapterId);

    private static string ReasonText(HandoverReason reason) => reason switch
    {
        HandoverReason.Absent => "người làm vắng/nghỉ",
        HandoverReason.Slow => "tiến độ chậm",
        HandoverReason.Quality => "chất lượng chưa đạt",
        HandoverReason.MemberLeft => "người làm đã rời đội ngũ",
        _ => "lý do khác",
    };

    /// <summary>ASG-11: người cũ bị chuyển ô đang làm dở sang người khác; quyền ghi mất ngay.</summary>
    public static Notification HandedOver(Guid userId, Guid chapterId, int taskCount, HandoverReason reason, string? note) =>
        Notification.Create(userId, NotificationType.AssignmentUnassigned, $"{Cells(taskCount)} của bạn đã được chuyển cho người khác",
            $"Lý do: {ReasonText(reason)}." + (note is null ? "" : $" Ghi chú: {note}"), chapterId: chapterId);

    /// <summary>ASG-11: người mới nhận ô đang làm dở, kèm cách tiếp nhận và ghi chú bàn giao.</summary>
    public static Notification TakenOver(StageTaskLot lot, int taskCount, string stageName, HandoverTakeover takeover, string? note)
    {
        var how = takeover == HandoverTakeover.Restart
            ? "Làm lại từ bản đã duyệt của công đoạn trước; bản dở của người trước vẫn trong lịch sử."
            : "Làm tiếp từ bản người trước đang làm.";
        return Notification.Create(lot.AssigneeUserId, NotificationType.AssignmentAssigned,
            $"Bạn nhận bàn giao {Cells(taskCount)} – {stageName}", how + (note is null ? "" : $" Ghi chú: {note}"),
            chapterId: lot.ChapterId);
    }

    /// <summary>ASG-11: Editor đổi người ở công đoạn mình duyệt; Producer được báo.</summary>
    public static Notification HandoverByEditor(Guid producerId, Guid chapterId, decimal chapterNumber, int taskCount) =>
        Notification.Create(producerId, NotificationType.AssignmentUpdated, $"Chương {chapterNumber}: Editor vừa đổi người {Cells(taskCount)}",
            "Mở lưới giao việc để xem ai nhận và lý do.", chapterId: chapterId);

    /// <summary>R3 leo thang: lô trễ quá số giờ Studio đặt. Nội dung cố định theo lô + hạn để chỉ báo một lần.</summary>
    public static Notification LotEscalated(Guid producerId, StageTaskLot lot, int hours) => Notification.Create(
        producerId, NotificationType.AssignmentOverdue, $"{EscalatedTitlePrefix} {hours} giờ",
        $"Hạn {lot.DueDate:yyyy-MM-dd HH:mm} UTC · lô {lot.Id}. Gia hạn, chia lại hoặc nhắc người làm.", chapterId: lot.ChapterId);

    public const string StaleTitleSuffix = ": có ô bị ngâm";

    /// <summary>Mã lô trong nội dung nhắc hạn (<see cref="LotDue"/>, <see cref="LotEscalated"/>); null khi không có.</summary>
    public static Guid? LotIdOf(string message)
    {
        const string marker = "· lô ";
        var at = message.IndexOf(marker, StringComparison.Ordinal);
        return at >= 0 && message.Length >= at + marker.Length + 36 && Guid.TryParse(message.AsSpan(at + marker.Length, 36), out var id)
            ? id : null;
    }

    /// <summary>R3 vòng ô: ô đã có người và đủ tiền đề nhưng quá lâu chưa bắt đầu. Nội dung cố định theo chương để không báo lặp.</summary>
    public static Notification CellsStale(Guid producerId, Guid chapterId, decimal chapterNumber, int hours) => Notification.Create(
        producerId, NotificationType.AssignmentUpdated, $"Chương {chapterNumber}{StaleTitleSuffix}",
        $"Có ô đã giao và đủ điều kiện quá {hours} giờ mà chưa bắt đầu. Mở lưới giao việc để nhắc hoặc giao lại.", chapterId: chapterId);

    /// <summary>G3: mọi ô đã duyệt, không còn gì chặn; Producer vẫn tự bấm chốt chương.</summary>
    public static Notification ChapterReadyToLock(Guid producerId, Guid chapterId, decimal chapterNumber) => Notification.Create(
        producerId, NotificationType.AssignmentUpdated, $"Chương {chapterNumber} sẵn sàng chốt",
        "Mọi ô đã duyệt và không còn điều kiện chặn. Mở chương để duyệt/chốt.", chapterId: chapterId);

    public static Notification ChapterReadyForReview(Guid producerId, Guid chapterId, decimal chapterNumber) => Notification.Create(
        producerId, NotificationType.AssignmentUpdated, $"Chương {chapterNumber} chờ duyệt cả chương",
        "Mọi trang đã qua duyệt Final. Giao ô Duyệt cả chương cho Editor hoặc tự đọc lại và xác nhận.", chapterId: chapterId);

    /// <summary>R1 không tìm được người cho một số ô; báo Producer kèm lý do để giao tay.</summary>
    public static Notification AutoAssignSkipped(Guid userId, Guid chapterId, decimal chapterNumber, string reason) => Notification.Create(
        userId, NotificationType.AssignmentUpdated, $"Chương {chapterNumber}: {SkippedTitleMarker}", reason, chapterId: chapterId);

    public static Notification NeedsReassign(Guid userId, Guid chapterId, decimal chapterNumber, int taskCount) => Notification.Create(
        userId, NotificationType.AssignmentUpdated, $"Có {Cells(taskCount)} cần giao lại",
        $"Chương {chapterNumber}: người làm đã rời đội ngũ. Mở lưới giao việc và dùng Giao tự động để xem người thay.",
        chapterId: chapterId);

    public static Notification Approved(Guid userId, Guid chapterId, string stageName, int? pageNumber = null, int? count = null)
    {
        var targetDesc = count.HasValue && count.Value > 1
            ? $"{count.Value} trang {stageName} đã duyệt"
            : pageNumber.HasValue
                ? $"Trang {pageNumber.Value} · {stageName} đã duyệt"
                : $"Ô việc {stageName} đã được duyệt";

        return Notification.Create(
            userId, NotificationType.AssignmentApproved, "Ô việc của bạn đã được duyệt", targetDesc, chapterId: chapterId);
    }

    public static Notification ChangesRequested(Guid userId, Guid chapterId, string stageName, string comment) => Notification.Create(
        userId, NotificationType.AssignmentChangesRequested, $"Ô {stageName} bị trả về", comment, chapterId: chapterId);

    /// <summary>UHC-08: người nộp đã rời và Editor chọn "Để Producer giao".</summary>
    public static Notification ReworkNeedsAssignee(Guid producerId, Guid chapterId, decimal chapterNumber, string stageName, int? pageNumber) =>
        Notification.Create(producerId, NotificationType.ReworkNeedsAssignee, "Ô cần sửa chưa có người nhận",
            $"Chương {chapterNumber}{(pageNumber is { } p ? $", trang {p}" : "")} · {stageName}: người nộp đã rời. Mở lưới giao việc để giao người sửa.",
            chapterId: chapterId);

    public static Notification ReworkLoopWarning(Guid producerId, Guid chapterId, decimal chapterNumber, string stageName, int round, int? pageNumber = null)
    {
        var pageInfo = pageNumber.HasValue ? $" (trang {pageNumber.Value})" : "";
        return Notification.Create(
            producerId,
            NotificationType.ReworkLoopWarning,
            $"Cảnh báo vòng sửa: Chương {chapterNumber} - {stageName}",
            $"Ô {stageName}{pageInfo} đã bước vào vòng trả sửa thứ {round}.",
            chapterId: chapterId);
    }

    public static Notification InputOutdated(Guid userId, Guid chapterId, int taskCount, string reason) => Notification.Create(
        userId, NotificationType.AssignmentUpdated, $"Đầu vào của {Cells(taskCount)} đã thay đổi", reason, chapterId: chapterId);

    public static Notification Ready(Guid userId, Guid chapterId, int taskCount) => Notification.Create(
        userId, NotificationType.AssignmentReady, $"Đến lượt bạn: {Cells(taskCount)} đã sẵn sàng", "Công đoạn trước đã được duyệt.",
        chapterId: chapterId);

    /// <summary>Nhắc hạn lô (UC-14). Nội dung chứa mã lô + hạn để chống gửi trùng; đổi hạn thì nhắc lại.</summary>
    public static Notification LotDue(Guid userId, StageTaskLot lot, int openCount, bool overdue) => Notification.Create(
        userId, overdue ? NotificationType.AssignmentOverdue : NotificationType.AssignmentDueSoon,
        overdue ? $"Lô việc đã quá hạn: còn {Cells(openCount)} chưa xong" : $"Lô việc sắp đến hạn: còn {Cells(openCount)} chưa xong",
        $"Hạn {lot.DueDate:yyyy-MM-dd HH:mm} UTC · lô {lot.Id}", chapterId: lot.ChapterId);

    /// <summary>Producer xử lý Impact Review: giữ bài (làm tiếp/duyệt tiếp được) hoặc bắt làm lại.</summary>
    public static Notification ImpactResolved(Guid userId, Guid chapterId, string stageName, bool keep, bool byEditor = false) => Notification.Create(
        userId, NotificationType.AssignmentUpdated,
        keep ? $"Ô {stageName}: giữ nguyên bài, làm tiếp được" : $"Ô {stageName} cần làm lại theo đầu vào mới",
        keep ? $"{(byEditor ? "Editor" : "Producer")} xác nhận thay đổi đầu vào không ảnh hưởng bài của bạn." : "Đầu vào đã đổi; mở lưới để làm lại ô này.",
        chapterId: chapterId);

    /// <summary>ASG-12: Editor quyết định Impact Review ở công đoạn mình duyệt; Producer được báo.</summary>
    public static Notification ImpactResolvedByEditor(Guid producerId, Guid chapterId, decimal chapterNumber, string stageName, bool keep) =>
        Notification.Create(producerId, NotificationType.AssignmentUpdated,
            $"Chương {chapterNumber}: Editor xử lý Impact Review ô {stageName}",
            keep ? "Editor giữ nguyên bài." : "Editor yêu cầu làm lại theo đầu vào mới.", chapterId: chapterId);

    /// <summary>
    /// Sau khi <paramref name="approved"/> được duyệt: ô hạ nguồn trực tiếp đang Assigned và giờ đủ tiền đề → báo người nhận
    /// (một thông báo cho mỗi người). Truyền <paramref name="chapterTasks"/> đã phản ánh trạng thái mới.
    /// </summary>
    public static async Task AddReadyAsync(IPanelForgeDbContext db, IReadOnlyList<StageTask> approved,
        IReadOnlyList<PipelineStage> stages, IReadOnlyList<StageTask> chapterTasks, Guid chapterId, CancellationToken ct)
    {
        var approvedStageIds = approved.Select(t => t.PipelineStageId).ToHashSet();
        var ready = chapterTasks.Where(t => t.Status == StageTaskStatus.Assigned && t.LotId is not null
                && stages.FirstOrDefault(s => s.Id == t.PipelineStageId) is { } stage
                && StageDependencies.DirectPrerequisites(stage, TaskGridRules.StagesForPage(t.PageId, stages, chapterTasks))
                    .Any(p => approvedStageIds.Contains(p.Id))
                && approved.Any(a => a.PageId is null || t.PageId is null || a.PageId == t.PageId)
                && TaskGridRules.PrerequisitesApproved(t, stages, chapterTasks))
            .ToList();
        foreach (var t in ready) t.MarkReady(); // N4: tiền đề cuối cùng vừa duyệt
        if (ready.Count == 0) return;

        var assigneeByLot = await AssigneesByLotAsync(db, ready, ct);
        foreach (var group in ready.GroupBy(t => assigneeByLot.GetValueOrDefault(t.LotId!.Value)).Where(g => g.Key != Guid.Empty))
            db.Notifications.Add(Ready(group.Key, chapterId, group.Count()));
    }

    /// <summary>Người nhận của từng lô, cho các ô đang có lô.</summary>
    public static async Task<Dictionary<Guid, Guid>> AssigneesByLotAsync(IPanelForgeDbContext db, IEnumerable<StageTask> tasks, CancellationToken ct)
    {
        var lotIds = tasks.Select(t => t.LotId).OfType<Guid>().Distinct().ToList();
        return lotIds.Count == 0
            ? []
            : await db.StageTaskLots.AsNoTracking().Where(l => lotIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.AssigneeUserId, ct);
    }
}
