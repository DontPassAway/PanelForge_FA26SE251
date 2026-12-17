using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SeriesCollaborations;

public sealed record GetMySeriesCollaborationsQuery(Guid UserId) : IRequest<Result<IReadOnlyList<SeriesCollaborationDto>>>;

/// <summary>Hộp thư đề nghị của một Studio; chỉ Producer của Studio đó.</summary>
public sealed record GetStudioCollaborationInboxQuery(Guid WorkspaceId, Guid UserId) : IRequest<Result<IReadOnlyList<SeriesCollaborationDto>>>;

/// <summary>
/// COL-02: Producer đọc chương mẫu đúng bản kịch bản chụp lúc đề nghị, chỉ khi còn Pending; chương khác của Series không đọc được.
/// Writer đề nghị đọc được bất cứ lúc nào.
/// </summary>
public sealed record GetCollaborationSampleQuery(Guid CollaborationId, Guid ChapterId, Guid UserId)
    : IRequest<Result<CollaborationSampleScriptDto>>;

public sealed class SeriesCollaborationQueryHandlers(IPanelForgeDbContext db) :
    IRequestHandler<GetMySeriesCollaborationsQuery, Result<IReadOnlyList<SeriesCollaborationDto>>>,
    IRequestHandler<GetStudioCollaborationInboxQuery, Result<IReadOnlyList<SeriesCollaborationDto>>>,
    IRequestHandler<GetCollaborationSampleQuery, Result<CollaborationSampleScriptDto>>
{
    public async Task<Result<IReadOnlyList<SeriesCollaborationDto>>> Handle(GetMySeriesCollaborationsQuery q, CancellationToken ct)
    {
        var items = await db.SeriesCollaborations.AsNoTracking()
            .Where(c => c.ProposedByUserId == q.UserId)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync(ct);
        return Result<IReadOnlyList<SeriesCollaborationDto>>.Success(await SeriesCollaborationAccess.ToDtosAsync(db, items, ct));
    }

    public async Task<Result<IReadOnlyList<SeriesCollaborationDto>>> Handle(GetStudioCollaborationInboxQuery q, CancellationToken ct)
    {
        if (!await SeriesCollaborationAccess.IsProducerOfAsync(db, q.UserId, q.WorkspaceId, ct))
            return Result<IReadOnlyList<SeriesCollaborationDto>>.Failure(
                "Chỉ Producer của Studio xem được đề nghị hợp tác.", ResultErrorCodes.Forbidden);

        var items = await db.SeriesCollaborations.AsNoTracking()
            .Where(c => c.StudioWorkspaceId == q.WorkspaceId)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync(ct);
        return Result<IReadOnlyList<SeriesCollaborationDto>>.Success(await SeriesCollaborationAccess.ToDtosAsync(db, items, ct));
    }

    public async Task<Result<CollaborationSampleScriptDto>> Handle(GetCollaborationSampleQuery q, CancellationToken ct)
    {
        static Result<CollaborationSampleScriptDto> NotFound() =>
            Result<CollaborationSampleScriptDto>.Failure("Không tìm thấy chương mẫu.", ResultErrorCodes.NotFound);

        var collaboration = await db.SeriesCollaborations.AsNoTracking().FirstOrDefaultAsync(c => c.Id == q.CollaborationId, ct);
        var sample = collaboration?.Samples.FirstOrDefault(s => s.ChapterId == q.ChapterId);
        if (collaboration is null || sample is null) return NotFound();

        var allowed = collaboration.ProposedByUserId == q.UserId
            || (collaboration.Status == SeriesCollaborationStatus.Pending
                && await SeriesCollaborationAccess.IsProducerOfAsync(db, q.UserId, collaboration.StudioWorkspaceId, ct));
        if (!allowed) return NotFound();

        var version = await db.ScriptVersions.AsNoTracking()
            .FirstOrDefaultAsync(v => v.Id == sample.ScriptVersionId && v.ChapterId == sample.ChapterId, ct);
        var chapter = await db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == sample.ChapterId, ct);
        if (version is null || chapter is null) return NotFound();

        return Result<CollaborationSampleScriptDto>.Success(new CollaborationSampleScriptDto(
            collaboration.Id, chapter.Id, chapter.ChapterNumber, chapter.Title,
            version.Id, version.VersionNumber, ScriptSnapshotBuilder.Deserialize(version.RowsJson)));
    }
}
