using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Application.Features.Workspaces.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Commands.UpdateStageTaskLot;

/// <summary>Producer sửa brief / hạn của lô (gia hạn khi trễ). Brief null = giữ nguyên; ClearDueDate = bỏ hạn.</summary>
public sealed record UpdateStageTaskLotCommand(
    Guid ChapterId, Guid LotId, Guid UserId, string? Brief, DateTime? DueDate, bool ClearDueDate,
    uint? ExpectedRowVersion = null, bool ShiftDownstream = false)
    : IRequest<Result<StageTaskLotDto>>, ITransactionalCommand;

public sealed class UpdateStageTaskLotCommandHandler : IRequestHandler<UpdateStageTaskLotCommand, Result<StageTaskLotDto>>
{
    private readonly IPanelForgeDbContext _db;
    public UpdateStageTaskLotCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<StageTaskLotDto>> Handle(UpdateStageTaskLotCommand cmd, CancellationToken ct)
    {
        static Result<StageTaskLotDto> Fail(string msg, string code) => Result<StageTaskLotDto>.Failure(msg, code);

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        var lot = await _db.StageTaskLots.FirstOrDefaultAsync(l => l.Id == cmd.LotId && l.ChapterId == chapter.Id, ct);
        if (lot is null) return Fail("Lô việc này không thuộc chương đang mở.", ResultErrorCodes.NotFound);
        // BR-11: xmin client đã đọc phải khớp — chặn cả trường hợp mở màn hình rồi lưu nối tiếp, không chỉ ghi cùng lúc
        if (cmd.ExpectedRowVersion is { } expected && expected != lot.RowVersion)
            return Fail("Lô vừa được người khác cập nhật. Tải lại rồi thử lại.", ResultErrorCodes.StaleData);

        var oldDueDate = lot.DueDate;
        var dueDate = cmd.ClearDueDate ? null : cmd.DueDate ?? lot.DueDate;
        if (dueDate is { } due && dueDate != lot.DueDate && due < DateTime.UtcNow)
            return Fail("Hạn mới phải ở tương lai.", ResultErrorCodes.Validation);

        try { lot.UpdateDetails(cmd.Brief ?? lot.Brief, dueDate); }
        catch (ArgumentException ex) { return Fail(ex.Message, ResultErrorCodes.Validation); }
        catch (InvalidOperationException ex) { return Fail(ex.Message, ResultErrorCodes.Conflict); }

        lot.UpdatedBy = cmd.UserId.ToString();

        if (cmd.ShiftDownstream && !cmd.ClearDueDate && oldDueDate is { } oldDue && dueDate is { } newDue)
        {
            var workspaceId = await _db.Series.AsNoTracking().Where(x => x.Id == chapter.SeriesId).Select(x => x.WorkspaceId).FirstAsync(ct);
            var calendar = await StudioCalendar.LoadAsync(_db, workspaceId, ct);
            var deltaDays = ShiftWorkdays(calendar, oldDue, newDue);
            if (deltaDays != 0)
            {
                var stages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
                var chapterTasks = await _db.StageTasks.AsNoTracking().Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
                var downstreamLotIds = TaskGridRules.DownstreamTasksForLot(lot.Id, stages, chapterTasks)
                    .Select(t => t.LotId)
                    .OfType<Guid>()
                    .Distinct()
                    .ToList();
                if (downstreamLotIds.Count > 0)
                {
                    var downstreamLots = await _db.StageTaskLots
                        .Where(l => downstreamLotIds.Contains(l.Id) && l.ChapterId == chapter.Id
                            && l.Status == StageTaskLotStatus.Active && l.DueDate != null)
                        .ToListAsync(ct);
                    foreach (var downstreamLot in downstreamLots)
                    {
                        downstreamLot.UpdateDetails(downstreamLot.Brief, calendar.AddWorkdays(downstreamLot.DueDate!.Value, deltaDays));
                        downstreamLot.UpdatedBy = cmd.UserId.ToString();
                    }
                }
            }
        }

        await _db.SaveChangesAsync(ct);
        var tasks = await _db.StageTasks.AsNoTracking().Where(t => t.LotId == lot.Id).ToListAsync(ct);
        return Result<StageTaskLotDto>.Success(StageTaskLotDto.From(lot, tasks, DateTime.UtcNow));
    }

    /// <summary>SWS-D18: số ngày làm việc giữa ngày hạn cũ và mới theo lịch Studio, để dời khâu sau đúng số ngày làm việc đó.</summary>
    internal static int ShiftWorkdays(StudioCalendar calendar, DateTime oldDue, DateTime newDue)
    {
        DateTime DayStart(DateTime utc) => calendar.ToUtc(calendar.LocalDate(utc), TimeOnly.MinValue);
        return calendar.WorkdaysBetween(DayStart(oldDue), DayStart(newDue));
    }
}
