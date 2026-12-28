using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Bible.Commands.AssignBibleDesign;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.MemberWork.Models;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Features.TaskGrid.Commands.AssignStageTaskLots;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.MemberWork.Common;

/// <summary>Ném ra để transaction rollback trọn vẹn khi một dòng giao lại không hợp lệ.</summary>
internal sealed class MemberWorkAbortException(string message, string code) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// UHC-07: giao lại việc của người rời bằng chính các lệnh giao việc sẵn có của từng loại. Gọi bên trong một transaction,
/// sau khi tư cách thành viên của người cũ đã được lưu là không còn.
/// </summary>
internal static class MemberWorkReassigner
{
    /// <summary>Chạy trong một transaction; một dòng giao lại hỏng thì rollback tất cả và trả lỗi thường.</summary>
    public static async Task<Result<MemberWorkResultDto>> RunAsync(
        IUnitOfWork unitOfWork, Func<CancellationToken, Task<MemberWorkResultDto>> operation, CancellationToken ct)
    {
        try { return Result<MemberWorkResultDto>.Success(await unitOfWork.ExecuteInTransactionAsync(operation, ct)); }
        catch (MemberWorkAbortException ex) { return Result<MemberWorkResultDto>.Failure(ex.Message, ex.Code); }
    }

    /// <param name="owned">Việc của người rời trong phạm vi lệnh; dòng giao lại ngoài danh sách này bị từ chối.</param>
    public static async Task ApplyAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid leaverId, Guid actorId,
        IReadOnlyList<MemberWorkReassignment> reassignments, IReadOnlyList<MemberWorkItemDto> owned, CancellationToken ct)
    {
        if (reassignments.Count == 0) return;
        if (reassignments.DistinctBy(r => (r.ItemType, r.ItemId)).Count() != reassignments.Count)
            throw new MemberWorkAbortException("Một việc xuất hiện hai lần trong danh sách giao lại.", ResultErrorCodes.Validation);

        var ownedByKey = owned.ToDictionary(o => (o.ItemType, o.ItemId));
        var work = new List<(MemberWorkItemDto Item, Guid To)>(reassignments.Count);
        foreach (var r in reassignments)
        {
            if (!ownedByKey.TryGetValue((r.ItemType, r.ItemId), out var item))
                throw new MemberWorkAbortException("Có việc không thuộc người này hoặc vừa có người nhận. Tải lại danh sách rồi thử lại.",
                    ResultErrorCodes.Conflict);
            if (!item.CanReassign)
                throw new MemberWorkAbortException("Có việc đang chờ duyệt hoặc đã khoá, không giao lại được.", ResultErrorCodes.Conflict);
            work.Add((item, r.NewUserId));
        }
        foreach (var series in work.GroupBy(w => w.Item.SeriesId))
        {
            var active = await SeriesCapabilities.ActiveUserIdsAsync(db, workspaceId, ct);
            if (series.Any(w => w.To == leaverId || !active.Contains(w.To)))
                throw new MemberWorkAbortException("Người nhận không phải thành viên đang hoạt động của Series.", ResultErrorCodes.Conflict);
        }

        List<(MemberWorkItemDto Item, Guid To)> Of(params MemberWorkItemType[] types) =>
            work.Where(w => types.Contains(w.Item.ItemType)).ToList();
        // Ô đi trước vì phiếu sửa đang mở đi theo ô; phiếu được chọn người riêng ghi đè sau.
        await CellsAsync(db, actorId, Of(MemberWorkItemType.StageTask), ct);
        await ChangeRequestsAsync(db, workspaceId, actorId, Of(MemberWorkItemType.ChangeRequest), ct);
        // Trang được chọn người riêng đi trước; ấn bản sau đó chỉ mang theo các trang còn lại của người cũ.
        await PagesAsync(db, actorId, Of(MemberWorkItemType.TranslationPage), ct);
        foreach (var (item, to) in Of(MemberWorkItemType.Edition))
            Check(await new ReassignDepartedTranslatorCommandHandler(db).Handle(
                new ReassignDepartedTranslatorCommand(item.ChapterId!.Value, item.LanguageCode!, to, actorId), ct));
        await BibleAsync(db, actorId, Of(MemberWorkItemType.BibleEntry, MemberWorkItemType.BibleRevision), ct);

        db.AuditLogs.Add(AuditLog.Create("MEMBER_WORK_REASSIGNED", nameof(User), leaverId.ToString(), workspaceId, actorId,
            changesJson: JsonSerializer.Serialize(work.Select(w => new { ItemType = w.Item.ItemType.ToString(), w.Item.ItemId, w.To })),
            details: "Người giữ việc đã rời đội ngũ."));
        await db.SaveChangesAsync(ct);
    }

    private static async Task CellsAsync(
        IPanelForgeDbContext db, Guid actorId, List<(MemberWorkItemDto Item, Guid To)> work, CancellationToken ct)
    {
        foreach (var chapter in work.GroupBy(w => w.Item.ChapterId!.Value).OrderBy(g => g.Key))
        {
            var to = chapter.ToDictionary(w => w.Item.ItemId, w => w.To);
            var ids = to.Keys.ToList();
            var cells = await db.StageTasks.AsNoTracking().Where(t => ids.Contains(t.Id)).ToListAsync(ct);
            var lotIds = cells.Select(c => c.LotId).OfType<Guid>().ToList();
            var lots = await db.StageTaskLots.AsNoTracking().Where(l => lotIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
            var requests = cells.GroupBy(c => (c.PipelineStageId, c.LotId, To: to[c.Id])).Select(g =>
            {
                var old = g.Key.LotId is { } id ? lots[id] : null;
                return new StageTaskLotRequest(g.Key.PipelineStageId, g.Key.To, g.Select(c => c.Id).ToList(), old?.Brief, old?.DueDate);
            }).ToList();
            Check(await new AssignStageTaskLotsCommandHandler(db).Handle(new AssignStageTaskLotsCommand(
                chapter.Key, actorId, requests, DryRun: false, Reassign: lotIds.Count > 0, ConfirmStartedWork: true,
                ExpectedRowVersions: cells.ToDictionary(c => c.Id, c => c.RowVersion), Reason: HandoverReason.MemberLeft), ct));
        }
    }

    private static async Task ChangeRequestsAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid actorId, List<(MemberWorkItemDto Item, Guid To)> work, CancellationToken ct)
    {
        foreach (var series in work.GroupBy(w => w.Item.SeriesId))
        {
            var assignable = await SeriesCapabilities.AssignableUserIdsAsync(db, workspaceId, ct);
            foreach (var (item, to) in series)
            {
                if (!assignable.Contains(to))
                    throw new MemberWorkAbortException($"Người nhận phiếu sửa của công đoạn '{item.StageName}' không còn trong Studio.",
                        ResultErrorCodes.Conflict);
                if (item.ReceiverRoles.Count > 0 && WorkTypes.FromRole(item.ReceiverRoles[0]) is { } type
                    && await WorkConflictValidator.EnsureCanTakeAsync(db, series.Key, to, type, actorId, ct, item.ChapterId) is { } conflict)
                    throw new MemberWorkAbortException(conflict.Message, ResultErrorCodes.WorkConflict);
                var request = await db.ChangeRequests.FirstAsync(c => c.Id == item.ItemId, ct);
                request.TransferStageTaskTo(to);
                request.UpdatedBy = actorId.ToString();
                db.Notifications.Add(TaskGridNotifications.ChangesRequested(to, request.ChapterId, item.StageName!, request.Description));
            }
        }
    }

    private static async Task PagesAsync(
        IPanelForgeDbContext db, Guid actorId, List<(MemberWorkItemDto Item, Guid To)> work, CancellationToken ct)
    {
        foreach (var group in work.GroupBy(w => (ChapterId: w.Item.ChapterId!.Value, Language: w.Item.LanguageCode!, w.To)))
        {
            var reviewIds = group.Select(w => w.Item.ItemId).ToList();
            var pageIds = await db.PageTranslationReviews.Where(r => reviewIds.Contains(r.Id)).Select(r => r.PageId).ToListAsync(ct);
            Check(await new ReassignDepartedTranslatorCommandHandler(db).Handle(
                new ReassignDepartedTranslatorCommand(group.Key.ChapterId, group.Key.Language, group.Key.To, actorId, pageIds), ct));
        }
    }

    private static async Task BibleAsync(
        IPanelForgeDbContext db, Guid actorId, List<(MemberWorkItemDto Item, Guid To)> work, CancellationToken ct)
    {
        foreach (var series in work.GroupBy(w => w.Item.SeriesId))
        {
            var revisionIds = series.Where(w => w.Item.ItemType == MemberWorkItemType.BibleRevision).Select(w => w.Item.ItemId).ToList();
            var entryOf = await db.BibleEntryRevisions.Where(r => revisionIds.Contains(r.Id))
                .Select(r => new { r.Id, r.BibleEntryId }).ToDictionaryAsync(r => r.Id, r => r.BibleEntryId, ct);
            var items = series.Select(w =>
            {
                DateOnly? due = w.Item.DueDate is { } d ? DateOnly.FromDateTime(d) : null;
                return entryOf.TryGetValue(w.Item.ItemId, out var entryId)
                    ? new BibleDesignAssignmentItem(entryId, w.Item.ItemId, w.To, due)
                    : new BibleDesignAssignmentItem(w.Item.ItemId, null, w.To, due);
            }).ToList();
            // Không truyền dịch vụ quyền: người gọi đã được kiểm là Producer, còn đường giao Bible thường chỉ cho Editor.
            Check(await new AssignBibleDesignCommandHandler(db).Handle(new AssignBibleDesignCommand(series.Key, actorId, items), ct));
        }
    }

    private static void Check<T>(Result<T> result)
    {
        if (!result.IsSuccess)
            throw new MemberWorkAbortException(result.ErrorMessage!, result.ErrorCode ?? ResultErrorCodes.Validation);
    }
}
