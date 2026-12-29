using PanelForge.Application.Common.Interfaces.Persistence;
using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Pages.Models;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Common;

namespace PanelForge.Application.Features.Pages.Queries.GetPageById;

public sealed class GetPageByIdQueryHandler
    : IRequestHandler<GetPageByIdQuery, Result<PageDetailDto>>
{
    private readonly IPageRepository _pageRepository;
    private readonly IPanelForgeDbContext _db;

    public GetPageByIdQueryHandler(IPageRepository pageRepository, IPanelForgeDbContext db)
    {
        _pageRepository = pageRepository;
        _db = db;
    }

    public async Task<Result<PageDetailDto>> Handle(
        GetPageByIdQuery query,
        CancellationToken cancellationToken)
    {
        var page = await _pageRepository.GetAsync(query.PageId, cancellationToken);
        if (page is null)
            return Result<PageDetailDto>.Failure("Trang này không tồn tại hoặc đã bị xoá.");

        var activeElements = page.Elements.Values.Count(e => !e.IsRemoved);
        // Cờ AI tính từ version artwork (bảng asset_references), không nằm trong luồng sự kiện của Page (TASK-425.24)
        var flags = (await AiImageProvenanceRules.PageFlagsAsync(_db, [page.Id], cancellationToken))[page.Id];

        return Result<PageDetailDto>.Success(new PageDetailDto(
            Id:                  page.Id,
            ChapterId:           page.ChapterId,
            PageNumber:          page.PageNumber,
            LayoutFormat:        page.LayoutFormat.ToString(),
            WidthPx:             page.WidthPx,
            HeightPx:            page.HeightPx,
            Dpi:                 page.Dpi,
            Version:             page.Version,
            ActiveElementsCount: activeElements,
            HasAiInFinal:        flags.HasAiInFinal,
            HasUneditedAi:       flags.HasUneditedAi
        ));
    }
}
