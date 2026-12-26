using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Queries.GetBibleDesignQueue;

/// <summary>
/// V2.5: Lấy hàng đợi việc thiết kế Bible (Pending Concept Art / Rework) cho Artist.
/// Trả về từng giai đoạn của mục Bible (Nhân vật, Bối cảnh, Đạo cụ...) đang ở trạng thái Draft, ReworkRequired hoặc ConceptSubmitted.
/// </summary>
public sealed record GetBibleDesignQueueQuery(Guid SeriesId, bool IncludeCompleted = false, Guid? AssignedTo = null)
    : IRequest<Result<IReadOnlyList<BibleDesignQueueItemDto>>>;

public sealed class GetBibleDesignQueueQueryHandler : IRequestHandler<GetBibleDesignQueueQuery, Result<IReadOnlyList<BibleDesignQueueItemDto>>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public GetBibleDesignQueueQueryHandler(IPanelForgeDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Result<IReadOnlyList<BibleDesignQueueItemDto>>> Handle(GetBibleDesignQueueQuery query, CancellationToken ct)
    {
        var bibleExists = await _dbContext.SeriesBibles
            .AsNoTracking()
            .AnyAsync(b => b.SeriesId == query.SeriesId, ct);

        if (!bibleExists)
            return Result<IReadOnlyList<BibleDesignQueueItemDto>>.Failure("Series Bible không tồn tại.", ResultErrorCodes.NotFound);

        if (query.AssignedTo is { } userId && !await _dbContext.SeriesMembers.AsNoTracking().AnyAsync(
                m => m.SeriesId == query.SeriesId && m.UserId == userId && m.Role == WorkspaceRole.Artist && !m.IsDeleted, ct))
            return Result<IReadOnlyList<BibleDesignQueueItemDto>>.Failure("Chỉ Artist của Series có thể xem việc vẽ của mình.", ResultErrorCodes.Forbidden);

        var items = await BibleDesignItems.LoadAsync(_dbContext, [query.SeriesId], includeStubs: false, ct,
            includeProductionEvents: query.IncludeCompleted || query.AssignedTo.HasValue);
        var queue = new List<BibleDesignQueueItemDto>();

        foreach (var item in items)
        foreach (var stage in item.Stages)
        {
            var latestRev = stage.Revision!;
            var entry = item.Entry;
            var assignee = entry.AssignedArtistFor(latestRev);
            if (query.AssignedTo is { } assignedTo && assignee != assignedTo)
                continue;

            // Draft (chưa nộp Concept), ReworkRequired (cần vẽ lại), hoặc ConceptSubmitted chưa khoá
            // (cho phép Artist xem lại hoặc nộp lại nếu gửi nhầm). Bàn vẽ TASK-41.3 dựa vào tập này.
            if (latestRev.ReviewStatus == BibleRevisionStatus.Draft ||
                latestRev.ReviewStatus == BibleRevisionStatus.ReworkRequired ||
                (latestRev.ReviewStatus == BibleRevisionStatus.ConceptSubmitted && !latestRev.IsLocked) ||
                (query.IncludeCompleted && latestRev.IsLocked))
            {
                queue.Add(new BibleDesignQueueItemDto(
                    EntryId: entry.Id,
                    SeriesId: query.SeriesId,
                    Code: entry.Id.ToString("N")[..8].ToUpperInvariant(),
                    Name: entry.Name,
                    Category: entry.Category,
                    Description: entry.Description,
                    ReferenceImageUrl: latestRev.ConceptImageUrl ?? entry.ReferenceImageUrl,
                    StageName: latestRev.StageName,
                    Status: latestRev.ReviewStatus,
                    VersionNumber: latestRev.VersionNumber,
                    ReworkFeedback: latestRev.ReworkFeedback,
                    CreatedAt: entry.CreatedAt,
                    UpdatedAt: entry.UpdatedAt,
                    IsStub: entry.IsStub,
                    RevisionId: latestRev.Id,
                    WaitingChapterNumbers: stage.WaitingChapterNumbers,
                    IsPriorityRework: latestRev.ReviewStatus == BibleRevisionStatus.ReworkRequired,
                    PanelUsages: stage.PanelUsages,
                    AssignedArtistUserId: assignee,
                    AssignmentDueDate: assignee is null ? null : entry.AssignmentDueDateFor(latestRev),
                    EarliestWaitingDueDate: stage.EarliestWaitingDueDate,
                    AssignedByUserId: assignee is null ? null :
                        latestRev.AssignedArtistUserId.HasValue ? latestRev.AssignedById : entry.AssignedById,
                    InheritsAssignment: assignee.HasValue && !latestRev.AssignedArtistUserId.HasValue,
                    HasLockedCanon: entry.Revisions.Any(rev => rev.IsLocked &&
                        BibleNameNormalizer.Normalize(rev.StageName) == BibleNameNormalizer.Normalize(latestRev.StageName)),
                    ProductionStarted: assignee is { } artist && latestRev.HasStartedDesign(artist,
                        latestRev.AssignedArtistUserId.HasValue ? latestRev.AssignedAt : entry.AssignedAt)
                ));
            }
        }

        var userIds = queue.SelectMany(q => new[] { q.AssignedArtistUserId, q.AssignedByUserId })
            .OfType<Guid>().Distinct().ToList();
        if (userIds.Count > 0)
        {
            var names = await _dbContext.Users.AsNoTracking()
                .Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
            queue = queue.Select(q => q with
            {
                AssignedArtistName = q.AssignedArtistUserId is { } artistId ? names.GetValueOrDefault(artistId) : null,
                AssignedByName = q.AssignedByUserId is { } editorId ? names.GetValueOrDefault(editorId) : null
            }).ToList();
        }

        // BSC-3 (plan 42): mục chặn chương nhỏ nhất lên trước (so số decimal), mục không chặn chương nào xếp cuối;
        // cùng chương thì ReworkRequired → Draft → ConceptSubmitted.
        var sorted = queue
            .OrderBy(q => q.WaitingChapterNumbers is { Count: > 0 } waiting ? waiting.Min() : decimal.MaxValue)
            .ThenBy(q => q.Status switch
            {
                BibleRevisionStatus.ReworkRequired => 0,
                BibleRevisionStatus.Draft => 1,
                BibleRevisionStatus.ConceptSubmitted => 2,
                _ => 3
            })
            .ThenByDescending(q => q.UpdatedAt ?? q.CreatedAt)
            .ToList();

        return Result<IReadOnlyList<BibleDesignQueueItemDto>>.Success(sorted);
    }
}
