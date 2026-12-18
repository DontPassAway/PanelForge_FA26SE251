using Microsoft.Extensions.Options;
using PanelForge.Application.Features.Attention;
using PanelForge.Infrastructure.Persistence;

namespace PanelForge.UnitTests.Application.Notifications;

internal static class AttentionTestScan
{
    internal static Task<int> Run(PanelForgeDbContext db, DateTime now, Guid? producer = null) =>
        new ScanAttentionItemsCommandHandler(db, [new ChangeRequestDetector(db), new LotDetector(db),
            new CellsStaleDetector(db), new ThreadOverdueDetector(db)], Options.Create(new AttentionOptions()))
            .Handle(new(now, producer), default);
}