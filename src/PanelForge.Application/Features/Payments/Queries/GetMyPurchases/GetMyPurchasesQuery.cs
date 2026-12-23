using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Catalog;

namespace PanelForge.Application.Features.Payments.Queries.GetMyPurchases;

/// <summary>Tập đã mua (quyền đọc vĩnh viễn theo ấn bản) của chính độc giả — Mobile M11 "Truyện đã mua".</summary>
public sealed record GetMyPurchasesQuery(Guid UserId) : IRequest<Result<IReadOnlyList<PurchasedEpisodeDto>>>;

public sealed record PurchasedEpisodeDto(
    Guid SeriesId,
    string SeriesTitle,
    string? SeriesCoverUrl,
    Guid ChapterId,
    decimal ChapterNumber,
    string? ChapterTitle,
    string Language,
    int PricePaidVnd,
    DateTime UnlockedAt);

public sealed class GetMyPurchasesQueryHandler
    : IRequestHandler<GetMyPurchasesQuery, Result<IReadOnlyList<PurchasedEpisodeDto>>>
{
    private readonly IPanelForgeDbContext _db;

    public GetMyPurchasesQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<PurchasedEpisodeDto>>> Handle(GetMyPurchasesQuery q, CancellationToken ct)
    {
        var rows = await _db.ChapterEntitlements
            .AsNoTracking()
            .Where(e => e.UserId == q.UserId && !e.IsDeleted)
            .OrderByDescending(e => e.UnlockedAt)
            .Select(e => new
            {
                e.SeriesId,
                SeriesTitle = e.Series.Title,
                e.Series.CoverImageSha256,
                e.ChapterId,
                e.Chapter.ChapterNumber,
                ChapterTitle = e.Chapter.Title,
                e.Language,
                e.PricePaidVnd,
                e.UnlockedAt,
            })
            .ToListAsync(ct);

        var result = rows.Select(r => new PurchasedEpisodeDto(
            SeriesId: r.SeriesId,
            SeriesTitle: r.SeriesTitle,
            SeriesCoverUrl: GetPublicSeriesCoverQueryHandler.CoverUrl(r.SeriesId, r.CoverImageSha256),
            ChapterId: r.ChapterId,
            ChapterNumber: r.ChapterNumber,
            ChapterTitle: r.ChapterTitle,
            Language: r.Language,
            PricePaidVnd: (int)r.PricePaidVnd,
            UnlockedAt: r.UnlockedAt)).ToList();

        return Result<IReadOnlyList<PurchasedEpisodeDto>>.Success(result);
    }
}
