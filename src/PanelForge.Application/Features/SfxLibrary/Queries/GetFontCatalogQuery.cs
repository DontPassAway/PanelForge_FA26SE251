using MediatR;
using PanelForge.Application.Features.SfxLibrary.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SfxLibrary.Queries;

public sealed record GetFontCatalogQuery : IRequest<FontCatalogDto>;

public sealed class GetFontCatalogQueryHandler : IRequestHandler<GetFontCatalogQuery, FontCatalogDto>
{
    public Task<FontCatalogDto> Handle(GetFontCatalogQuery request, CancellationToken ct) =>
        Task.FromResult(new FontCatalogDto(
            FontCatalog.All
                .Select(f => new FontCatalogItemDto(
                    f.Family, f.Role.HasFlag(FontRole.Dialogue), f.Role.HasFlag(FontRole.Sfx), f.Scripts, f.License))
                .ToList(),
            Enum.GetValues<SfxSizeLevel>().ToDictionary(l => l, SfxSizeLevels.Fraction),
            TextStyle.MinFontSize,
            TextStyle.MaxFontSize));
}
