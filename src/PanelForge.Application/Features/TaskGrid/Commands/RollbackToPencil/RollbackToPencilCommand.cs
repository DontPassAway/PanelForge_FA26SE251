using PanelForge.Domain.Entities.Audit;
using PanelForge.Application.Features.SeriesWork.Common;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Commands.RollbackToPencil;

/// <summary>
/// BR-27.1 mở lại Pencil đã duyệt của một trang, khi trang chưa vào duyệt ở công đoạn sau (không ô hạ nguồn nào đang UnderReview
/// hoặc đã được Editor duyệt). TASK-74.1 (chốt 2026-12-09): Pencil là cổng duyệt nên Pencil đã duyệt chỉ Editor hoặc Producer mở
/// lại, bắt buộc lý do, ghi audit và báo Artist giữ ô; Artist chỉ rút bài khi Pencil còn chờ duyệt (WithdrawStageTask).
/// Pencil về ReworkRequired; ô nhánh tranh chưa nộp của chính Artist đó quay về chờ; ô còn lại của nhánh tranh bị gắn cờ đầu vào
/// lỗi thời như khi Producer mở lại. Nhánh chữ không bị chặn (vị trí bóng thoại độc lập), chỉ được nhắc kiểm tra lại bóng thoại.
/// </summary>
public sealed record RollbackToPencilCommand(Guid ChapterId, Guid TaskId, Guid UserId, string Reason)
    : IRequest<Result<ReopenStageTaskResultDto>>, ITransactionalCommand;

public sealed class RollbackToPencilCommandHandler : IRequestHandler<RollbackToPencilCommand, Result<ReopenStageTaskResultDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public RollbackToPencilCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<ReopenStageTaskResultDto>> Handle(RollbackToPencilCommand cmd, CancellationToken ct)
    {
        static Result<ReopenStageTaskResultDto> Fail(string msg, string code = ResultErrorCodes.Validation) =>
            Result<ReopenStageTaskResultDto>.Failure(msg, code);

        if (string.IsNullOrWhiteSpace(cmd.Reason)) return Fail("Cần nêu lý do quay lại sửa Pencil.");

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        if (await TaskGridRules.LockEditableChapterAsync(_db, chapter.Id, ct) is { } nowLocked)
            return Fail(nowLocked, ResultErrorCodes.Conflict);

        var chapterTasks = await _db.StageTasks.Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
        var pencil = chapterTasks.FirstOrDefault(t => t.Id == cmd.TaskId);
        if (pencil is null) return Fail("Ô công việc này không thuộc chương đang mở. Tải lại trang rồi thử lại.", ResultErrorCodes.NotFound);

        var stages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
        var stage = stages.FirstOrDefault(s => s.Id == pencil.PipelineStageId);
        if (stage is null || pencil.PageId is null || stage.AllowedRole != WorkspaceRole.Artist
            || TaskGridRules.IsLaterArtStage(stage, stages))
            return Fail("Chỉ quay lại được công đoạn vẽ đầu tiên (Pencil) của một trang.", ResultErrorCodes.Conflict);

        var actor = await ReopenerRoleAsync(chapter.SeriesId, cmd.UserId, ct);
        if (actor is null) return Fail(ArtistMessage, ResultErrorCodes.Forbidden);

        var lots = await _db.StageTaskLots.AsNoTracking().Where(l => l.ChapterId == chapter.Id)
            .ToDictionaryAsync(l => l.Id, l => l.AssigneeUserId, ct);
        Guid? HolderOf(StageTask t) => t.LotId is { } id && lots.TryGetValue(id, out var u) ? u : null;
        var artistId = HolderOf(pencil);

        var downstream = TaskGridRules.Downstream(pencil, stages, chapterTasks);
        var stageById = stages.ToDictionary(s => s.Id);
        if (downstream.Any(t => t.Status == StageTaskStatus.UnderReview
                                || (t.Status == StageTaskStatus.Approved && stageById[t.PipelineStageId].IsApprovalGate)))
            return Fail("Trang đang được duyệt ở công đoạn sau. Trả bài hoặc mở lại công đoạn đó, không mở lại Pencil.", ResultErrorCodes.Conflict);

        var reason = cmd.Reason.Trim();
        try { pencil.Reopen(reason); }
        catch (InvalidOperationException ex) { return Fail(ex.Message, ResultErrorCodes.Conflict); }
        pencil.UpdatedBy = cmd.UserId.ToString();

        var outdated = new List<Guid>();
        var letterers = new HashSet<Guid>();
        var message = $"{stage.Name} trang này được {actor} mở lại để sửa: {reason}";
        foreach (var cell in downstream)
        {
            if (IsLettering(stageById[cell.PipelineStageId]))
            {
                if (HolderOf(cell) is { } letterer && letterer != artistId) letterers.Add(letterer);
                continue;
            }

            cell.ClearReady();
            if (artistId is not null && HolderOf(cell) == artistId && !cell.IsInputOutdated
                && cell.Status is StageTaskStatus.Assigned or StageTaskStatus.InProgress or StageTaskStatus.ReworkRequired)
                cell.ReturnToWaiting();
            else
            {
                var was = cell.IsInputOutdated;
                cell.MarkInputOutdated(message);
                if (cell.IsInputOutdated && !was) outdated.Add(cell.Id);
            }
            cell.UpdatedBy = cmd.UserId.ToString();
        }

        foreach (var group in chapterTasks.Where(t => outdated.Contains(t.Id))
                     .GroupBy(t => HolderOf(t)).Where(g => g.Key is { } u && u != artistId))
            _db.Notifications.Add(TaskGridNotifications.InputOutdated(group.Key!.Value, chapter.Id, group.Count(), message));
        if (artistId is { } artist)
            _db.Notifications.Add(TaskGridNotifications.ChangesRequested(artist, chapter.Id, stage.Name, message));
        var pageNumber = await _db.Pages.AsNoTracking().Where(p => p.Id == pencil.PageId).Select(p => (int?)p.PageNumber).FirstOrDefaultAsync(ct);
        _db.AuditLogs.Add(AuditLog.Create(
            action: "PENCIL_REOPENED",
            entityName: nameof(StageTask),
            entityId: pencil.Id.ToString(),
            workspaceId: await _db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId).Select(s => (Guid?)s.WorkspaceId).FirstOrDefaultAsync(ct),
            userId: cmd.UserId,
            changesJson: JsonSerializer.Serialize(new { ChapterId = chapter.Id, PageNumber = pageNumber, By = actor, ArtistId = artistId }),
            details: reason));
        // BR-27.1: trang đã đặt chữ thì nhắc người làm chữ kiểm tra lại vị trí bóng thoại sau khi Pencil đổi
        foreach (var letterer in letterers)
            _db.Notifications.Add(Notification.Create(letterer, NotificationType.AssignmentUpdated,
                "Kiểm tra lại vị trí bóng thoại", message, pencil.Id, chapter.Id));

        // ART-06: Pencil sẽ đổi nên bóng thoại đã đặt trên trang cần được kiểm tra lại
        await BalloonFitRules.FlagAsync(_db, _pages, pencil.PageId.Value, null, ct);

        await TaskGridRules.RefreshLotsAsync(_db, chapterTasks.Where(t => t.Id == pencil.Id || downstream.Contains(t)).Select(t => t.LotId),
            [pencil, .. downstream], ct);
        await _db.SaveChangesAsync(ct);

        return Result<ReopenStageTaskResultDto>.Success(new(
            (await TaskGridRules.WithSummaryAsync(_db, [StageTaskDto.From(pencil, artistId, isStartable: false)], ct))[0], outdated));
    }

    public const string ArtistMessage =
        "Pencil đã được Editor duyệt nên chỉ Editor hoặc Producer mở lại được. Pencil còn chờ duyệt thì bạn rút bài để sửa.";

    /// <summary>"Producer" hoặc "Editor" nếu người gọi được mở lại Pencil đã duyệt; null nếu không.</summary>
    private async Task<string?> ReopenerRoleAsync(Guid seriesId, Guid userId, CancellationToken ct)
    {
        if ((await SeriesCapabilities.GetSeriesAndStudioProducerIdsAsync(_db, seriesId, ct)).Contains(userId)) return "Producer";
        var workspaceId = await _db.Series.AsNoTracking().Where(s => s.Id == seriesId).Select(s => s.WorkspaceId).FirstOrDefaultAsync(ct);
        return await SeriesCapabilities.HasRoleAsync(_db, workspaceId, seriesId, userId, WorkspaceRole.Editor, ct) ? "Editor" : null;
    }

    private static bool IsLettering(PipelineStage s) =>
        s.AllowedRole == WorkspaceRole.Letterer || s.Slug is "letter" or "lettering";
}
