using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Account.Common;
using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Account.Queries.GetMySeries;

/// <summary>
/// CTR-01 (plan 17 §6): GET /api/me/series — mọi Series tài khoản được xem, xuyên Studio, kèm vai của tôi trong Series
/// (spec D10) và tiến độ phần việc của tôi. Cùng phạm vi với <see cref="AccountScope"/>: chỉ Studio còn là thành viên Active
/// hoặc chủ sở hữu; vai không phải Producer chỉ thấy Series còn được phân công.
/// </summary>
/// <param name="WorkspaceId">Null = mọi Studio; Studio không thuộc phạm vi thì 403.</param>
public sealed record GetMySeriesQuery(Guid UserId, Guid? WorkspaceId = null) : IRequest<Result<IReadOnlyList<MySeriesDto>>>;

/// <param name="MyRole">Vai trong Series; Producer của Studio không được gán riêng thì là Producer.</param>
/// <param name="ChaptersInProduction">Số chương InProduction của Series.</param>
/// <param name="NextDueDate">Hạn gần nhất trong các lô của tôi còn ô chưa duyệt (kể cả đã quá hạn).</param>
public sealed record MySeriesDto(
    Guid WorkspaceId, string WorkspaceName, Guid SeriesId, string Title, string? CoverUrl, WorkspaceRole MyRole,
    bool IsCompleted, int ChaptersInProduction, MyCellCountsDto MyCells, DateTime? NextDueDate);

/// <summary>
/// Ô việc (trang × công đoạn) trong lô của tôi, bỏ lô Closed, ô đã huỷ và chương Archived.
/// Done = Approved; PendingReview = Submitted + UnderReview; InProgress; Rework = ReworkRequired; NotStarted = Assigned.
/// </summary>
public sealed record MyCellCountsDto(int Done, int PendingReview, int InProgress, int Rework, int NotStarted)
{
    public int Total => Done + PendingReview + InProgress + Rework + NotStarted;
}

public sealed class GetMySeriesQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetMySeriesQuery, Result<IReadOnlyList<MySeriesDto>>>
{
    public async Task<Result<IReadOnlyList<MySeriesDto>>> Handle(GetMySeriesQuery query, CancellationToken ct)
    {
        var userId = query.UserId;
        var scope = await AccountScope.LoadAsync(db, userId, ct);
        if (query.WorkspaceId is { } workspaceId)
        {
            scope = new AccountScope(scope.Studios.Where(s => s.Id == workspaceId).ToList());
            if (scope.Studios.Count == 0)
                return Result<IReadOnlyList<MySeriesDto>>.Failure(
                    "Bạn không phải thành viên của Studio này.", ResultErrorCodes.Forbidden);
        }
        if (scope.Studios.Count == 0) return Result<IReadOnlyList<MySeriesDto>>.Success([]);

        var series = await scope.VisibleSeries(db, userId)
            .Select(s => new
            {
                s.Id,
                s.Title,
                s.CoverImageSha256,
                s.WorkspaceId,
                s.IsCompleted,
                InProduction = s.Chapters.Count(c => c.Status == ChapterStatus.InProduction),
                // Plan 41: vai chính từ khe việc, cùng thứ ưu tiên với SeriesCapabilities.PrimaryRole
                Role = db.SeriesWorkSlots.Where(w => w.SeriesId == s.Id && w.UserId == userId)
                    .OrderBy(w => w.WorkType == WorkType.Review ? 0 : w.WorkType == WorkType.Script ? 1
                        : w.WorkType == WorkType.Artwork ? 2 : w.WorkType == WorkType.Lettering ? 3 : 4)
                    .Select(w => (WorkspaceRole?)(w.WorkType == WorkType.Review ? WorkspaceRole.Editor
                        : w.WorkType == WorkType.Script ? WorkspaceRole.Writer
                        : w.WorkType == WorkType.Artwork ? WorkspaceRole.Artist : WorkspaceRole.Letterer))
                    .FirstOrDefault()
            })
            .ToListAsync(ct);
        var seriesIds = series.Select(s => s.Id).ToList();

        var cells = (await (
                from t in db.StageTasks.AsNoTracking()
                join l in db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
                join c in db.Chapters.AsNoTracking() on t.ChapterId equals c.Id
                where l.AssigneeUserId == userId && seriesIds.Contains(l.SeriesId)
                    && l.Status != StageTaskLotStatus.Closed && t.Status != StageTaskStatus.Cancelled
                    && c.Status != ChapterStatus.Archived
                select new { l.SeriesId, t.Status, l.DueDate })
            .ToListAsync(ct))
            .ToLookup(x => x.SeriesId);

        var names = scope.Studios.ToDictionary(s => s.Id, s => s.Name);
        var result = series
            .Select(s =>
            {
                var mine = cells[s.Id].ToList();
                var counts = new MyCellCountsDto(
                    mine.Count(x => x.Status == StageTaskStatus.Approved),
                    mine.Count(x => x.Status is StageTaskStatus.Submitted or StageTaskStatus.UnderReview),
                    mine.Count(x => x.Status == StageTaskStatus.InProgress),
                    mine.Count(x => x.Status == StageTaskStatus.ReworkRequired),
                    mine.Count(x => x.Status == StageTaskStatus.Assigned));
                var nextDue = mine.Where(x => x.Status != StageTaskStatus.Approved && x.DueDate != null)
                    .Min(x => x.DueDate);
                return new MySeriesDto(
                    s.WorkspaceId, names[s.WorkspaceId], s.Id, s.Title,
                    SetSeriesCoverCommandHandler.CoverUrl(s.Id, s.CoverImageSha256), s.Role ?? WorkspaceRole.Producer,
                    s.IsCompleted, s.InProduction, counts, nextDue);
            })
            .OrderBy(s => s.WorkspaceName).ThenBy(s => s.Title).ThenBy(s => s.SeriesId)
            .ToList();
        return Result<IReadOnlyList<MySeriesDto>>.Success(result);
    }
}
