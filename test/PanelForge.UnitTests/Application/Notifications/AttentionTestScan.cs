using Microsoft.Extensions.Options;
using PanelForge.Application.Features.Attention;
using PanelForge.Infrastructure.Persistence;

namespace PanelForge.UnitTests.Application.Notifications;

internal static class AttentionTestScan
{
    internal static Task<int> Run(PanelForgeDbContext db, DateTime now, Guid? producer = null) =>
        new ScanAttentionItemsCommandHandler(db, [new ChangeRequestDetector(db), new LotDetector(db),
            new CellsStaleDetector(db), new ThreadOverdueDetector(db),
            new ReviewLockDetector(db), new ReviewQueueDetector(db), new ReleaseRiskDetector(db), new EditionDueDetector(db),
            new BibleDesignDueDetector(db), new PreProductionIdleDetector(db), new OrphanWorkDetector(db),
            new DownstreamSqueezeDetector(db)], Options.Create(new AttentionOptions()))
            .Handle(new(now, producer), default);
}