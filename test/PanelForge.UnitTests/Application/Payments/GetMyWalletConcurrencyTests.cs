using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PanelForge.Application.Features.Payments.Queries.GetMyWallet;
using PanelForge.Domain.Entities.Payments;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Payments;

/// <summary>GET /api/wallet/me tạo Ví khi đọc lần đầu: các request đầu tiên đồng thời không được trả 500.</summary>
public class GetMyWalletConcurrencyTests
{
    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly Guid _userId = Guid.NewGuid();

    [Fact]
    public async Task LosingFirstRequest_ReturnsWalletCreatedByTheOther()
    {
        await using var winner = InMemoryDb.Create(databaseName: _dbName);
        await using var loser = FailingInsertInterceptor.CreateDb(_dbName, new(
            PostgresErrorCodes.UniqueViolation, "ix_reader_wallets_user_id", async () =>
            {
                winner.ReaderWallets.Add(ReaderWallet.Create(_userId, 5_000m));
                await winner.SaveChangesAsync();
            }));

        var result = await new GetMyWalletQueryHandler(loser).Handle(new GetMyWalletQuery(_userId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.BalanceVnd.Should().Be(5_000);
        loser.ChangeTracker.HasChanges().Should().BeFalse();
        (await winner.ReaderWallets.CountAsync(w => w.UserId == _userId)).Should().Be(1);
    }

    [Theory]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation, "fk_reader_wallets_users_user_id")]
    [InlineData(PostgresErrorCodes.UniqueViolation, "pk_reader_wallets")]
    [InlineData(PostgresErrorCodes.UniqueViolation, "ix_reader_wallets_user_id")] // trùng khoá nhưng không có Ví để đọc lại
    public async Task OtherSaveErrors_AreNotSwallowed(string sqlState, string constraint)
    {
        await using var db = FailingInsertInterceptor.CreateDb(_dbName, new(sqlState, constraint));

        var act = () => new GetMyWalletQueryHandler(db).Handle(new GetMyWalletQuery(_userId), default);

        await act.Should().ThrowAsync<DbUpdateException>();
    }
}
