using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Assets.Models;
using PanelForge.Application.Features.Chapters.Common;

namespace PanelForge.Application.Features.Chapters.Queries.GetEditionPageArt;

/// <summary>
/// BR-34: tranh đã duyệt của một trang, KHÔNG có lớp chữ — nền cho màn dịch / thẩm định ấn bản dịch (FE tự vẽ bóng gốc
/// hoặc bóng của lớp bản dịch lên trên). Ghim theo snapshot bản gốc nếu có (như Reader).
/// </summary>
public sealed record GetEditionPageArtQuery(Guid ChapterId, Guid PageId) : IRequest<Result<AssetDownloadDto>>;

public sealed class GetEditionPageArtQueryHandler : IRequestHandler<GetEditionPageArtQuery, Result<AssetDownloadDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IAssetStorage _storage;
    private readonly IPageRepository _pages;
    private readonly IPageLetteringCompositor _compositor;

    public GetEditionPageArtQueryHandler(
        IPanelForgeDbContext db, IAssetStorage storage, IPageRepository pages, IPageLetteringCompositor compositor)
    {
        _db = db;
        _storage = storage;
        _pages = pages;
        _compositor = compositor;
    }

    public async Task<Result<AssetDownloadDto>> Handle(GetEditionPageArtQuery q, CancellationToken ct)
    {
        if (!await _db.Pages.AsNoTracking().AnyAsync(p => p.Id == q.PageId && p.ChapterId == q.ChapterId, ct))
            return Result<AssetDownloadDto>.Failure("Không tìm thấy trang.", ResultErrorCodes.NotFound);

        var artwork = (await FinalArtwork.SelectAsync(_db, q.ChapterId, ct, q.PageId)).FirstOrDefault();
        if (artwork is null)
            return Result<AssetDownloadDto>.Failure("Trang chưa có tranh.", ResultErrorCodes.NotFound);

        var image = await PageImageBuilder.BuildAsync(
            _db, _storage, _pages, _compositor, q.PageId, artwork.AssetReferenceIds.ToList(), ct, lettering: false);
        return image is null
            ? Result<AssetDownloadDto>.Failure("Không đọc được tranh của trang.", ResultErrorCodes.NotFound)
            : Result<AssetDownloadDto>.Success(
                new AssetDownloadDto(new MemoryStream(image.Content), image.ContentType, $"trang-{image.PageNumber}.png"));
    }
}
