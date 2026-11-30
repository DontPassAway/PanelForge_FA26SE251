using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace PanelForge.Infrastructure.Persistence;

/// <summary>
/// Thông báo lưu trong transaction (UnitOfWork, ITransactionalCommand hay BeginTransaction trực tiếp) chỉ được báo
/// realtime sau khi commit; rollback thì bỏ. Bắt ở tầng EF nên đúng với mọi cách mở transaction.
/// </summary>
internal sealed class NotificationSignalInterceptor : DbTransactionInterceptor
{
    public override async Task TransactionCommittedAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is PanelForgeDbContext db)
            await db.FlushNotificationSignalsAsync(cancellationToken);
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (eventData.Context is PanelForgeDbContext db)
            db.FlushNotificationSignalsAsync().GetAwaiter().GetResult();
    }

    public override Task TransactionRolledBackAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        (eventData.Context as PanelForgeDbContext)?.DiscardNotificationSignals();
        return Task.CompletedTask;
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        (eventData.Context as PanelForgeDbContext)?.DiscardNotificationSignals();
}
