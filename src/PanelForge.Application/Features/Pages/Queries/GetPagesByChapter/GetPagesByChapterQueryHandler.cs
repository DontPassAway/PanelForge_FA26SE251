using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Pages.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiImages.Common;

namespace PanelForge.Application.Features.Pages.Queries.GetPagesByChapter;

public sealed class GetPagesByChapterQueryHandler
    : IRequestHandler<GetPagesByChapterQuery, Result<IReadOnlyList<PageDto>>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public GetPagesByChapterQueryHandler(IPanelForgeDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Result<IReadOnlyList<PageDto>>> Handle(
        GetPagesByChapterQuery query,
        CancellationToken cancellationToken)
    {
        var chapterExists = await _dbContext.Chapters
            .AnyAsync(c => c.Id == query.ChapterId, cancellationToken);

        if (!chapterExists)
            return Result<IReadOnlyList<PageDto>>.Failure($"Chapter {query.ChapterId} không tồn tại.");

        var pages = await _dbContext.Pages
            .Where(p => p.ChapterId == query.ChapterId)
            .OrderBy(p => p.PageNumber)
            .Select(p => new PageDto(
                p.Id,
                p.ChapterId,
                p.PageNumber,
                p.LayoutFormat.ToString(),
                p.WidthPx,
                p.HeightPx,
                p.Dpi,
                p.Panels.Count,
                p.IsContentReady,
                p.ContentReadyAt,
                p.ContentReadyById,
                false,
                false
            ))
            .ToListAsync(cancellationToken);

        var flags = await AiImageProvenanceRules.PageFlagsAsync(_dbContext, pages.Select(p => p.Id).ToList(), cancellationToken);
        return Result<IReadOnlyList<PageDto>>.Success(pages
            .Select(p => p with { HasAiInFinal = flags[p.Id].HasAiInFinal, HasUneditedAi = flags[p.Id].HasUneditedAi }).ToList());
    }
}
