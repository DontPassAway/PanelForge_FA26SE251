using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Queries.GetStoryOutline;

/// <summary>Khung cốt truyện của Series: arc theo thứ tự kèm chương, và mọi chương còn hiệu lực kèm thời gian truyện (T1).</summary>
public sealed record GetStoryOutlineQuery(Guid SeriesId, Guid UserId) : IRequest<Result<StoryOutlineDto>>;

public sealed class GetStoryOutlineQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<GetStoryOutlineQuery, Result<StoryOutlineDto>>
{
    public async Task<Result<StoryOutlineDto>> Handle(GetStoryOutlineQuery q, CancellationToken ct)
    {
        if (!await StoryAccess.CanReadAsync(auth, q.UserId, q.SeriesId, ct))
            return StoryAccess.Forbidden<StoryOutlineDto>("Bạn không thuộc Series này.");

        // Ba truy vấn cố định cho cả Series, không truy vấn theo từng arc hay chương
        var arcs = await db.StoryArcs.AsNoTracking()
            .Where(a => a.SeriesId == q.SeriesId)
            .OrderBy(a => a.Order).ThenBy(a => a.CreatedAt)
            .ToListAsync(ct);
        var chapters = await db.Chapters.AsNoTracking()
            .Where(c => c.SeriesId == q.SeriesId && c.Status != ChapterStatus.Archived)
            .OrderBy(c => c.ChapterNumber)
            .ToListAsync(ct);
        var links = await db.StoryArcChapters.AsNoTracking()
            .Where(l => db.StoryArcs.Any(a => a.Id == l.StoryArcId && a.SeriesId == q.SeriesId))
            .ToListAsync(ct);

        var summaries = await db.ChapterSummaries.AsNoTracking()
            .Where(s => db.Chapters.Any(c => c.Id == s.ChapterId && c.SeriesId == q.SeriesId))
            .ToDictionaryAsync(s => s.ChapterId, ct);

        var chapterRank = chapters.Select((c, i) => (c.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var arcRank = arcs.Select((a, i) => (a.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var visible = links.Where(l => chapterRank.ContainsKey(l.ChapterId) && arcRank.ContainsKey(l.StoryArcId)).ToList();

        var arcDtos = arcs.Select(a => StoryArcDto.From(a, visible
                .Where(l => l.StoryArcId == a.Id).OrderBy(l => chapterRank[l.ChapterId]).Select(l => l.ChapterId).ToList()))
            .ToList();
        var chapterDtos = chapters.Select(c => StoryChapterDto.From(c, visible
                .Where(l => l.ChapterId == c.Id).OrderBy(l => arcRank[l.StoryArcId]).Select(l => l.StoryArcId).ToList()) with
            { Summary = summaries.TryGetValue(c.Id, out var summary) ? ChapterSummaryDto.From(summary, c) : null })
            .ToList();

        return Result<StoryOutlineDto>.Success(new StoryOutlineDto(q.SeriesId, arcDtos, chapterDtos));
    }
}
