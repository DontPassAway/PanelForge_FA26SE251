using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Commands.CloseStoryArc;

/// <summary>
/// A2, A5, L13: Writer đóng arc khi mọi chương của arc đã Frozen và mỗi tuyến đến hạn trong arc có đúng một cách xử lý.
/// Backend tính lại danh sách tuyến đến hạn; lệch với <see cref="Resolutions"/> → 409 kèm danh sách hiện tại.
/// Arc và mọi tuyến được xử lý lưu trong một lần SaveChanges.
/// </summary>
public sealed record CloseStoryArcCommand(
    Guid SeriesId, Guid ArcId, Guid UserId, uint RowVersion, IReadOnlyList<ArcThreadResolution>? Resolutions = null)
    : IRequest<Result<ClosedStoryArcDto>>;

public sealed class CloseStoryArcCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<CloseStoryArcCommand, Result<ClosedStoryArcDto>>
{
    public async Task<Result<ClosedStoryArcDto>> Handle(CloseStoryArcCommand cmd, CancellationToken ct)
    {
        if (!await StoryAccess.IsSeriesWriterAsync(auth, cmd.UserId, cmd.SeriesId, ct))
            return StoryAccess.Forbidden<ClosedStoryArcDto>("Chỉ Writer của Series được đóng arc.");

        var arc = await StoryAccess.FindArcAsync(db, cmd.SeriesId, cmd.ArcId, ct);
        if (arc is null) return Result<ClosedStoryArcDto>.Failure("Không tìm thấy arc.", ResultErrorCodes.NotFound);
        if (arc.RowVersion != cmd.RowVersion) return StoryAccess.Stale<ClosedStoryArcDto>("Arc");

        var chapters = await db.Chapters.AsNoTracking()
            .Where(c => c.Status != ChapterStatus.Archived
                        && db.StoryArcChapters.Any(l => l.StoryArcId == arc.Id && l.ChapterId == c.Id))
            .OrderBy(c => c.ChapterNumber)
            .ToListAsync(ct);
        if (StoryAccess.Apply<ClosedStoryArcDto>(() => arc.EnsureCanClose(chapters)) is { } blocked) return blocked;

        // L13 (A7 tự thoả: tuyến đã xử lý ở arc đóng trước không còn đến hạn)
        var arcNumbers = chapters.Select(c => c.ChapterNumber).ToHashSet();
        var due = (await db.PlotThreads.Include(t => t.Beats)
                .Where(t => t.SeriesId == cmd.SeriesId && t.Status == PlotThreadStatus.Open && t.PlannedPayoffChapter != null)
                .ToListAsync(ct))
            .Where(t => t.IsDueIn(arcNumbers))
            .OrderBy(t => t.PlannedPayoffChapter).ThenBy(t => t.CreatedAt)
            .ToList();
        var resolutions = cmd.Resolutions ?? [];
        var resolvedIds = resolutions.Select(r => r.ThreadId).ToList();
        if (resolvedIds.Count != resolvedIds.Distinct().Count() || !resolvedIds.ToHashSet().SetEquals(due.Select(t => t.Id)))
            return Result<ClosedStoryArcDto>.Failure(
                "L13: danh sách tuyến đến hạn trong arc đã đổi hoặc còn tuyến chưa chọn cách xử lý.",
                ResultErrorCodes.Conflict,
                new { dueThreads = due.Select(t => new DueThreadDto(t.Id, t.Title, t.Kind, t.PlannedPayoffChapter!.Value, t.RowVersion)) });

        var positionOf = await PlotThreadStore.PositionsAsync(db, due, ct);
        var warnings = new List<ThreadWarningDto>();
        foreach (var resolution in resolutions)
        {
            var thread = due.Single(t => t.Id == resolution.ThreadId);
            if (await ResolveAsync(thread, resolution, arcNumbers, positionOf, warnings, cmd, ct) is { } failed) return failed;
            thread.UpdatedBy = cmd.UserId.ToString();
            thread.UpdatedAt = DateTime.UtcNow;
        }

        arc.Close(chapters);
        foreach (var thread in due)
            await StoryHistory.RecordAsync(db, auth, cmd.SeriesId, cmd.UserId, thread, ct);
        await StoryHistory.RecordAsync(db, auth, cmd.SeriesId, cmd.UserId, arc, ct);
        await db.SaveChangesAsync(ct);
        return Result<ClosedStoryArcDto>.Success(new ClosedStoryArcDto(
            arc.Id, arc.Title, arc.Order, arc.Goal, arc.Status, arc.ReopenReason, arc.RowVersion,
            chapters.Select(c => c.Id).ToList(), warnings));
    }

    private async Task<Result<ClosedStoryArcDto>?> ResolveAsync(
        PlotThread thread, ArcThreadResolution resolution, IReadOnlySet<decimal> arcNumbers,
        Func<PlotThreadBeat, ReadingPosition> positionOf, List<ThreadWarningDto> warnings, CloseStoryArcCommand cmd,
        CancellationToken ct)
    {
        string Label(string message) => $"Tuyến \"{thread.Title}\": {message}";
        switch (resolution.Action)
        {
            case ArcThreadAction.AttachPayoff:
                if (resolution.Payoff is null)
                    return Result<ClosedStoryArcDto>.Failure(Label("gắn P cần chỗ neo (payoff)."), ResultErrorCodes.Validation);
                var (anchor, error, code) = await PlotThreadStore.AnchorAsync(db, cmd.SeriesId, resolution.Payoff, ct);
                if (anchor is null) return Result<ClosedStoryArcDto>.Failure(Label(error!), code);
                IReadOnlyList<StoryWarning> added = [];
                if (StoryAccess.Apply<ClosedStoryArcDto>(() => added = thread.AddBeat(PlotBeatKind.Payoff, anchor, cmd.UserId, positionOf))
                    is { } invalidPayoff)
                    return Result<ClosedStoryArcDto>.Failure(Label(invalidPayoff.ErrorMessage!), invalidPayoff.ErrorCode);
                warnings.AddRange(added.Select(w => new ThreadWarningDto(thread.Id, w.Code, w.Message)));
                return null;

            case ArcThreadAction.MovePayoff:
                if (resolution.NewPlannedPayoffChapter is not { } moved || arcNumbers.Contains(moved))
                    return Result<ClosedStoryArcDto>.Failure(
                        Label("chương dự kiến mới phải nằm ngoài arc."), ResultErrorCodes.Validation);
                return Apply(() => thread.MovePlannedPayoff(moved, positionOf));

            case ArcThreadAction.Abandon:
                return Apply(() => thread.Abandon(resolution.Reason ?? ""));

            default:
                return Result<ClosedStoryArcDto>.Failure(Label("cách xử lý không hợp lệ."), ResultErrorCodes.Validation);
        }

        Result<ClosedStoryArcDto>? Apply(Action rule) =>
            StoryAccess.Apply<ClosedStoryArcDto>(rule) is { } failed
                ? Result<ClosedStoryArcDto>.Failure(Label(failed.ErrorMessage!), failed.ErrorCode)
                : null;
    }
}
