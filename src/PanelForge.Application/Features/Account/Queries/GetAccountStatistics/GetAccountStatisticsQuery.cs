using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Account.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Account.Queries.GetAccountStatistics;

/// <summary>
/// GET /api/account/statistics — số liệu theo vai trò, chỉ tính trên các Series tài khoản còn được xem.
/// Trừ phần Producer (phạm vi quản lý), mọi con số là việc của chính người đó.
/// </summary>
/// <param name="WorkspaceId">Null = mọi Studio của tài khoản.</param>
public sealed record GetAccountStatisticsQuery(Guid UserId, Guid? WorkspaceId = null) : IRequest<Result<AccountStatisticsDto>>;

public sealed record AccountStatisticsDto(
    ProducerStatisticsDto Producer, WriterStatisticsDto Writer, IReadOnlyList<TaskStatisticsDto> Tasks, ReviewStatisticsDto Reviews);

/// <param name="ChaptersInProduction">Chương InProduction trong các Studio quản lý.</param>
/// <param name="CompletedChapters">Chương ChapterApproved hoặc HandedOffAndPublished.</param>
public sealed record ProducerStatisticsDto(int ManagedStudios, int ManagedSeries, int ChaptersInProduction, int CompletedChapters);

/// <summary>Chương có lần nộp kịch bản gần nhất là của tài khoản này.</summary>
/// <param name="PendingReview">Kịch bản đang InReview.</param>
/// <param name="Approved">Kịch bản đã Frozen (Producer bắt đầu sản xuất).</param>
public sealed record WriterStatisticsDto(int SubmittedScripts, int PendingReview, int Approved);

/// <summary>Ô việc (trang × công đoạn) được giao cho tài khoản, gộp theo vai trò lúc giao. Không tính ô đã huỷ.</summary>
/// <param name="CompletedPages">Số trang khác nhau có ít nhất một ô đã duyệt.</param>
/// <param name="ContributedChapters">Số chương khác nhau có ít nhất một ô đã duyệt (chương có thể chưa xong toàn bộ).</param>
public sealed record TaskStatisticsDto(
    WorkspaceRole Role, int Assigned, int InReview, int Approved, int CompletedPages, int ContributedChapters);

/// <param name="Pending">Ô đang được tài khoản này duyệt hoặc được gợi ý cho họ duyệt.</param>
/// <param name="Completed">Lần nộp tài khoản này đã quyết định = Approved + ChangesRequested.</param>
public sealed record ReviewStatisticsDto(int Pending, int Completed, int Approved, int ChangesRequested);

public sealed class GetAccountStatisticsQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetAccountStatisticsQuery, Result<AccountStatisticsDto>>
{
    public async Task<Result<AccountStatisticsDto>> Handle(GetAccountStatisticsQuery query, CancellationToken ct)
    {
        var userId = query.UserId;
        var scope = await AccountScope.LoadAsync(db, userId, ct);
        if (query.WorkspaceId is { } workspaceId)
        {
            scope = new AccountScope(scope.Studios.Where(s => s.Id == workspaceId).ToList());
            if (scope.Studios.Count == 0)
                return Result<AccountStatisticsDto>.Failure("Bạn không phải thành viên của Studio này.", ResultErrorCodes.Forbidden);
        }

        var managed = scope.Studios.Where(s => s.IsManager).Select(s => s.Id).ToList();
        var managedChapters = db.Chapters.AsNoTracking().Where(c => managed.Contains(c.Series.WorkspaceId));
        var producer = new ProducerStatisticsDto(
            managed.Count,
            await db.Series.CountAsync(s => managed.Contains(s.WorkspaceId), ct),
            await managedChapters.CountAsync(c => c.Status == ChapterStatus.InProduction, ct),
            await managedChapters.CountAsync(
                c => c.Status == ChapterStatus.ChapterApproved || c.Status == ChapterStatus.HandedOffAndPublished, ct));

        var seriesIds = await scope.VisibleSeries(db, userId).Select(s => s.Id).ToListAsync(ct);

        var scripts = await db.Chapters.AsNoTracking()
            .Where(c => c.ScriptSubmittedById == userId && seriesIds.Contains(c.SeriesId))
            .GroupBy(c => c.ScriptStatus).Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, ct);

        var tasks = await (
                from t in db.StageTasks.AsNoTracking()
                join l in db.StageTaskLots.AsNoTracking() on t.LotId equals l.Id
                where l.AssigneeUserId == userId && seriesIds.Contains(t.SeriesId) && t.Status != StageTaskStatus.Cancelled
                select new { l.AssignedRole, t.Status, t.PageId, t.ChapterId })
            .ToListAsync(ct);

        var decisions = await db.StageTaskSubmissions.AsNoTracking()
            .Where(s => s.DecidedByUserId == userId
                        && db.Chapters.Any(c => c.Id == s.ChapterId && seriesIds.Contains(c.SeriesId)))
            .GroupBy(s => s.Status).Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, ct);
        var approvedReviews = decisions.GetValueOrDefault(SubmissionStatus.Approved);
        var changesRequested = decisions.GetValueOrDefault(SubmissionStatus.Rejected);

        return Result<AccountStatisticsDto>.Success(new AccountStatisticsDto(
            producer,
            new WriterStatisticsDto(
                scripts.Values.Sum(), scripts.GetValueOrDefault(ScriptStatus.InReview), scripts.GetValueOrDefault(ScriptStatus.Frozen)),
            tasks.GroupBy(t => t.AssignedRole).OrderBy(g => g.Key).Select(g =>
            {
                var approved = g.Where(t => t.Status == StageTaskStatus.Approved).ToList();
                return new TaskStatisticsDto(
                    g.Key,
                    g.Count(),
                    g.Count(t => t.Status is StageTaskStatus.Submitted or StageTaskStatus.UnderReview),
                    approved.Count,
                    approved.Select(t => t.PageId).OfType<Guid>().Distinct().Count(),
                    approved.Select(t => t.ChapterId).Distinct().Count());
            }).ToList(),
            new ReviewStatisticsDto(
                await db.StageTasks.CountAsync(t => t.ReviewerUserId == userId && seriesIds.Contains(t.SeriesId)
                    && (t.Status == StageTaskStatus.Submitted || t.Status == StageTaskStatus.UnderReview), ct),
                approvedReviews + changesRequested, approvedReviews, changesRequested)));
    }
}
