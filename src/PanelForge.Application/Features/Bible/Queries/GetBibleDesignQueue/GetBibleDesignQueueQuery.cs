using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Queries.GetBibleDesignQueue;

/// <summary>
/// V2.5: Lấy hàng đợi việc thiết kế Bible (Pending Concept Art / Rework) cho Artist.
/// Trả về từng giai đoạn của mục Bible (Nhân vật, Bối cảnh, Đạo cụ...) đang ở trạng thái Draft, ReworkRequired hoặc ConceptSubmitted.
/// </summary>
public sealed record GetBibleDesignQueueQuery(Guid SeriesId) : IRequest<Result<IReadOnlyList<BibleDesignQueueItemDto>>>;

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

        var items = await BibleDesignItems.LoadAsync(_dbContext, [query.SeriesId], includeStubs: false, ct);
        var queue = new List<BibleDesignQueueItemDto>();

        foreach (var item in items)
        foreach (var stage in item.Stages)
        {
            var latestRev = stage.Revision!;
            var entry = item.Entry;

            // Draft (chưa nộp Concept), ReworkRequired (cần vẽ lại), hoặc ConceptSubmitted chưa khoá
            // (cho phép Artist xem lại hoặc nộp lại nếu gửi nhầm). Bàn vẽ TASK-41.3 dựa vào tập này.
            if (latestRev.ReviewStatus == BibleRevisionStatus.Draft ||
                latestRev.ReviewStatus == BibleRevisionStatus.ReworkRequired ||
                (latestRev.ReviewStatus == BibleRevisionStatus.ConceptSubmitted && !latestRev.IsLocked))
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
                    AssignedArtistUserId: entry.AssignedArtistFor(latestRev),
                    AssignmentDueDate: entry.AssignedArtistFor(latestRev) is null ? null : entry.AssignmentDueDateFor(latestRev),
                    EarliestWaitingDueDate: stage.EarliestWaitingDueDate
                ));
            }
        }

        var assigneeIds = queue.Where(q => q.AssignedArtistUserId.HasValue)
            .Select(q => q.AssignedArtistUserId!.Value).Distinct().ToList();
        if (assigneeIds.Count > 0)
        {
            var names = await _dbContext.Users.AsNoTracking()
                .Where(u => assigneeIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
            queue = queue.Select(q => q.AssignedArtistUserId is { } id && names.TryGetValue(id, out var name)
                ? q with { AssignedArtistName = name }
                : q).ToList();
        }

        // Ưu tiên ReworkRequired lên trước, sau đó tới Draft, rồi tới ConceptSubmitted
        var sorted = queue
            .OrderByDescending(q => q.Status == BibleRevisionStatus.ReworkRequired)
            .ThenByDescending(q => q.Status == BibleRevisionStatus.Draft)
            .ThenByDescending(q => q.UpdatedAt ?? q.CreatedAt)
            .ToList();

        return Result<IReadOnlyList<BibleDesignQueueItemDto>>.Success(sorted);
    }
}
