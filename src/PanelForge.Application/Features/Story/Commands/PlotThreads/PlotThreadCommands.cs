using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Commands.PlotThreads;

// STY-Q2 reserves thread creation and status transitions for the Writer.

public sealed record CreatePlotThreadCommand(
    Guid SeriesId, Guid UserId, string Title, PlotThreadKind Kind, BeatAnchorInput Setup, decimal? PlannedPayoffChapter)
    : IRequest<Result<PlotThreadChangeDto>>;

public sealed record UpdatePlotThreadCommand(Guid SeriesId, Guid ThreadId, Guid UserId, string Title, PlotThreadKind Kind, uint RowVersion)
    : IRequest<Result<PlotThreadChangeDto>>;

public sealed record AddThreadBeatCommand(
    Guid SeriesId, Guid ThreadId, Guid UserId, PlotBeatKind BeatKind, BeatAnchorInput Anchor, uint RowVersion)
    : IRequest<Result<PlotThreadChangeDto>>;

public sealed record RetractThreadBeatCommand(Guid SeriesId, Guid ThreadId, Guid BeatId, Guid UserId, string Reason, uint RowVersion)
    : IRequest<Result<PlotThreadChangeDto>>;

public sealed record AbandonPlotThreadCommand(Guid SeriesId, Guid ThreadId, Guid UserId, string Reason, uint RowVersion)
    : IRequest<Result<PlotThreadChangeDto>>;

public sealed record ReopenPlotThreadCommand(Guid SeriesId, Guid ThreadId, Guid UserId, string Reason, uint RowVersion)
    : IRequest<Result<PlotThreadChangeDto>>;

public sealed record MovePlannedPayoffCommand(Guid SeriesId, Guid ThreadId, Guid UserId, decimal? PlannedPayoffChapter, uint RowVersion)
    : IRequest<Result<PlotThreadChangeDto>>;

/// <summary>Gắn hoặc gỡ mục Series Bible (gọi lại an toàn, không cần token).</summary>
public sealed record SetPlotThreadEntryCommand(Guid SeriesId, Guid ThreadId, Guid BibleEntryId, Guid UserId, bool Linked)
    : IRequest<Result<PlotThreadChangeDto>>;

public sealed class PlotThreadCommandHandlers(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth) :
    IRequestHandler<CreatePlotThreadCommand, Result<PlotThreadChangeDto>>,
    IRequestHandler<UpdatePlotThreadCommand, Result<PlotThreadChangeDto>>,
    IRequestHandler<AddThreadBeatCommand, Result<PlotThreadChangeDto>>,
    IRequestHandler<RetractThreadBeatCommand, Result<PlotThreadChangeDto>>,
    IRequestHandler<AbandonPlotThreadCommand, Result<PlotThreadChangeDto>>,
    IRequestHandler<ReopenPlotThreadCommand, Result<PlotThreadChangeDto>>,
    IRequestHandler<MovePlannedPayoffCommand, Result<PlotThreadChangeDto>>,
    IRequestHandler<SetPlotThreadEntryCommand, Result<PlotThreadChangeDto>>
{
    private static readonly IReadOnlyList<StoryWarning> NoWarnings = [];

    public async Task<Result<PlotThreadChangeDto>> Handle(CreatePlotThreadCommand cmd, CancellationToken ct)
    {
        if (await ForbiddenAsync(cmd.SeriesId, cmd.UserId, ct) is { } forbidden) return forbidden;
        var (anchor, error, code) = await PlotThreadStore.AnchorAsync(db, cmd.SeriesId, cmd.Setup, ct);
        if (anchor is null) return Result<PlotThreadChangeDto>.Failure(error!, code);

        PlotThread thread = null!;
        if (StoryAccess.Apply<PlotThreadChangeDto>(() => thread = PlotThread.Create(
                cmd.SeriesId, cmd.Title, cmd.Kind, cmd.UserId, anchor, cmd.PlannedPayoffChapter)) is { } invalid)
            return invalid;
        db.PlotThreads.Add(thread);
        await StoryHistory.RecordAsync(db, auth, cmd.SeriesId, cmd.UserId, thread, ct);
        await db.SaveChangesAsync(ct);
        return Result<PlotThreadChangeDto>.Success(new(await PlotThreadStore.LoadDtoAsync(db, thread, ct), NoWarnings));
    }

    public async Task<Result<PlotThreadChangeDto>> Handle(UpdatePlotThreadCommand cmd, CancellationToken ct) =>
        await ForbiddenAsync(cmd.SeriesId, cmd.UserId, ct, writerOnly: false)
        ?? await MutateAsync(cmd.SeriesId, cmd.ThreadId, cmd.UserId, cmd.RowVersion,
            (t, _) => { t.UpdateDetails(cmd.Title, cmd.Kind); return NoWarnings; }, ct);

    public async Task<Result<PlotThreadChangeDto>> Handle(AddThreadBeatCommand cmd, CancellationToken ct)
    {
        if (await ForbiddenAsync(cmd.SeriesId, cmd.UserId, ct, cmd.BeatKind == PlotBeatKind.Payoff) is { } forbidden) return forbidden;
        var (anchor, error, code) = await PlotThreadStore.AnchorAsync(db, cmd.SeriesId, cmd.Anchor, ct);
        if (anchor is null) return Result<PlotThreadChangeDto>.Failure(error!, code);
        return await MutateAsync(cmd.SeriesId, cmd.ThreadId, cmd.UserId, cmd.RowVersion,
            (t, positionOf) => t.AddBeat(cmd.BeatKind, anchor, cmd.UserId, positionOf), ct);
    }

    public async Task<Result<PlotThreadChangeDto>> Handle(RetractThreadBeatCommand cmd, CancellationToken ct) =>
        await ForbiddenAsync(cmd.SeriesId, cmd.UserId, ct, writerOnly: false)
        ?? await MutateAsync(cmd.SeriesId, cmd.ThreadId, cmd.UserId, cmd.RowVersion,
            (t, _) => { t.RetractBeat(cmd.BeatId, cmd.UserId, cmd.Reason); return NoWarnings; }, ct, cmd.BeatId);

    public async Task<Result<PlotThreadChangeDto>> Handle(AbandonPlotThreadCommand cmd, CancellationToken ct) =>
        await ForbiddenAsync(cmd.SeriesId, cmd.UserId, ct)
        ?? await MutateAsync(cmd.SeriesId, cmd.ThreadId, cmd.UserId, cmd.RowVersion,
            (t, _) => { t.Abandon(cmd.Reason); return NoWarnings; }, ct);

    public async Task<Result<PlotThreadChangeDto>> Handle(ReopenPlotThreadCommand cmd, CancellationToken ct) =>
        await ForbiddenAsync(cmd.SeriesId, cmd.UserId, ct)
        ?? await MutateAsync(cmd.SeriesId, cmd.ThreadId, cmd.UserId, cmd.RowVersion,
            (t, _) => { t.Reopen(cmd.Reason); return NoWarnings; }, ct);

    public async Task<Result<PlotThreadChangeDto>> Handle(MovePlannedPayoffCommand cmd, CancellationToken ct) =>
        await ForbiddenAsync(cmd.SeriesId, cmd.UserId, ct, writerOnly: false)
        ?? await MutateAsync(cmd.SeriesId, cmd.ThreadId, cmd.UserId, cmd.RowVersion,
            (t, positionOf) => { t.MovePlannedPayoff(cmd.PlannedPayoffChapter, positionOf); return NoWarnings; }, ct);

    public async Task<Result<PlotThreadChangeDto>> Handle(SetPlotThreadEntryCommand cmd, CancellationToken ct)
    {
        if (await ForbiddenAsync(cmd.SeriesId, cmd.UserId, ct, writerOnly: false) is { } forbidden) return forbidden;
        var thread = await PlotThreadStore.FindAsync(db, cmd.SeriesId, cmd.ThreadId, ct);
        if (thread is null) return Result<PlotThreadChangeDto>.Failure("Không tìm thấy tuyến.", ResultErrorCodes.NotFound);
        var inSeriesBible = await db.BibleEntries.AnyAsync(e => e.Id == cmd.BibleEntryId
            && db.SeriesBibles.Any(b => b.Id == e.SeriesBibleId && b.SeriesId == cmd.SeriesId), ct);
        if (!inSeriesBible)
            return Result<PlotThreadChangeDto>.Failure("Không tìm thấy mục trong Series Bible của Series này.", ResultErrorCodes.NotFound);

        var link = await db.PlotThreadEntryLinks.FirstOrDefaultAsync(l => l.ThreadId == thread.Id && l.BibleEntryId == cmd.BibleEntryId, ct);
        if (cmd.Linked && link is null) db.PlotThreadEntryLinks.Add(new PlotThreadEntryLink(thread.Id, cmd.BibleEntryId));
        if (!cmd.Linked && link is not null) db.PlotThreadEntryLinks.Remove(link);
        var entries = await db.PlotThreadEntryLinks.Where(l => l.ThreadId == thread.Id && l.BibleEntryId != cmd.BibleEntryId)
            .Select(l => l.BibleEntryId).ToListAsync(ct);
        if (cmd.Linked) entries.Add(cmd.BibleEntryId);
        thread.UpdatedAt = DateTime.UtcNow;
        await StoryHistory.RecordAsync(db, auth, cmd.SeriesId, cmd.UserId, thread, ct, links: entries);
        await db.SaveChangesAsync(ct);
        return Result<PlotThreadChangeDto>.Success(new(await PlotThreadStore.LoadDtoAsync(db, thread, ct), NoWarnings));
    }

    private async Task<Result<PlotThreadChangeDto>?> ForbiddenAsync(Guid seriesId, Guid userId, CancellationToken ct, bool writerOnly = true) =>
        (writerOnly ? await StoryAccess.IsSeriesWriterAsync(auth, userId, seriesId, ct) : await StoryAccess.CanEditContentAsync(auth, userId, seriesId, ct))
            ? null
            : StoryAccess.Forbidden<PlotThreadChangeDto>("Insufficient series role for this thread action.");

    private async Task<Result<PlotThreadChangeDto>> MutateAsync(
        Guid seriesId, Guid threadId, Guid userId, uint rowVersion,
        Func<PlotThread, Func<PlotThreadBeat, ReadingPosition>, IReadOnlyList<StoryWarning>> change, CancellationToken ct, Guid? retractBeatId = null)
    {
        var thread = await PlotThreadStore.FindAsync(db, seriesId, threadId, ct);
        if (thread is null) return Result<PlotThreadChangeDto>.Failure("Không tìm thấy tuyến.", ResultErrorCodes.NotFound);
        if (retractBeatId.HasValue && thread.ResolvedByBeatId == retractBeatId && !await StoryAccess.IsSeriesWriterAsync(auth, userId, seriesId, ct))
            return StoryAccess.Forbidden<PlotThreadChangeDto>("Only the Writer can reopen a thread.");
        if (thread.RowVersion != rowVersion) return StoryAccess.Stale<PlotThreadChangeDto>("Tuyến");

        var positionOf = await PlotThreadStore.PositionsAsync(db, [thread], ct);
        var warnings = NoWarnings;
        if (StoryAccess.Apply<PlotThreadChangeDto>(() => warnings = change(thread, positionOf)) is { } invalid) return invalid;

        // Đổi xmin của tuyến cả khi chỉ thêm dấu mốc: hai lệnh ghi chồng nhau trên một tuyến thì lệnh sau 409
        thread.UpdatedBy = userId.ToString();
        thread.UpdatedAt = DateTime.UtcNow;
        await StoryHistory.RecordAsync(db, auth, seriesId, userId, thread, ct);
        await db.SaveChangesAsync(ct);
        return Result<PlotThreadChangeDto>.Success(new(await PlotThreadStore.LoadDtoAsync(db, thread, ct), warnings));
    }
}
