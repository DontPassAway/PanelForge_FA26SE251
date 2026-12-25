using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using PanelForge.Infrastructure.Persistence;

namespace PanelForge.UnitTests.Common;

/// <summary>
/// InMemory bỏ qua unique index: chạy <paramref name="beforeFailure"/> (vd. request thắng cuộc lưu trước)
/// rồi ném đúng lỗi PostgreSQL trả cho request thua. <paramref name="once"/>: chỉ lần lưu đầu thua, lần thử lại lưu được.
/// </summary>
public sealed class FailingInsertInterceptor(string sqlState, string constraint, Func<Task>? beforeFailure = null,
    bool once = false)
    : SaveChangesInterceptor
{
    private bool _failed;

    public static PanelForgeDbContext CreateDb(string databaseName, FailingInsertInterceptor interceptor) =>
        new(new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseInMemoryDatabase(databaseName)
            .AddInterceptors(interceptor)
            .Options);

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (once && _failed) return result;
        _failed = true;
        if (beforeFailure != null) await beforeFailure();
        throw new DbUpdateException("insert failed",
            new PostgresException("insert failed", "ERROR", "ERROR", sqlState, constraintName: constraint));
    }
}
