using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Readership;

public sealed record StudioSaleDto(Guid SeriesId, string Title, string Language, int Year, int Month, decimal Amount);
public sealed record GetStudioSalesQuery(Guid WorkspaceId) : IRequest<IReadOnlyList<StudioSaleDto>>;

public sealed class GetStudioSalesQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetStudioSalesQuery, IReadOnlyList<StudioSaleDto>>
{
    public async Task<IReadOnlyList<StudioSaleDto>> Handle(GetStudioSalesQuery request, CancellationToken ct)
    {
        var sales = from tx in db.PaymentTransactions.AsNoTracking()
                    join chapter in db.Chapters on tx.ChapterId equals (Guid?)chapter.Id
                    join series in db.Series on chapter.SeriesId equals series.Id
                    where series.WorkspaceId == request.WorkspaceId && !tx.IsDeleted
                          && tx.Type == PaymentTransactionType.ChapterUnlock
                          && tx.Status == PaymentTransactionStatus.Approved
                    let at = tx.ConfirmedAt ?? tx.CreatedAt
                    group tx by new { series.Id, series.Title, Language = tx.Language ?? ContentLanguages.Original,
                        at.Year, at.Month } into bucket
                    select new StudioSaleDto(bucket.Key.Id, bucket.Key.Title, bucket.Key.Language,
                        bucket.Key.Year, bucket.Key.Month, bucket.Sum(tx => tx.AmountVnd));
        return await sales.ToListAsync(ct);
    }
}
