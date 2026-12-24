using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PanelForge.Application.Features.Payments.Commands.UnlockChapter;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Integration;

/// <summary>
/// RDR-13 (BR-33.5): nhiều request mở khóa cùng một ấn bản chạy song song trên Postgres thật → chỉ trừ tiền một lần,
/// một quyền đọc, một giao dịch; mọi request đều nhận 200.
/// </summary>
[Collection(PostgresCollection.Name)]
public class WalletUnlockIdempotencyPostgresTests
{
    [Fact]
    public async Task ConcurrentUnlocks_DeductOnce_AllSucceed()
    {
        var dbName = $"panelforge_it_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(PostgresTestConnection.Admin))
        {
            await admin.OpenAsync();
            await new NpgsqlCommand($"CREATE DATABASE \"{dbName}\";", admin).ExecuteNonQueryAsync();
        }
        var options = new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseNpgsql(PostgresTestConnection.ForDatabase(dbName)).Options;
        try
        {
            Guid readerId, chapterId;
            await using (var db = new PanelForgeDbContext(options))
            {
                await db.Database.MigrateAsync();
                var producer = User.Create("producer.unlock@panelforge.local", "Producer");
                var reader = User.Create("reader.unlock@panelforge.local", "Reader");
                db.Users.AddRange(producer, reader);
                var studio = StudioWorkspace.Create("Studio Unlock", producer.Id);
                db.StudioWorkspaces.Add(studio);
                var series = DomainSeries.Create(studio.Id, "Unlock Series", ReadingDirection.RightToLeft, "Synopsis", "Fantasy");
                db.Series.Add(series);
                var chapter = Chapter.Create(series.Id, 1, "Trả phí");
                typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(chapter, ChapterStatus.HandedOffAndPublished);
                typeof(Chapter).GetProperty(nameof(Chapter.PublishedAt))!.SetValue(chapter, DateTime.UtcNow.AddDays(-1));
                db.Chapters.Add(chapter);
                var edition = ChapterEdition.Create(chapter.Id, ContentLanguages.Vietnamese, EditionStatus.Published);
                edition.SetMonetization(true, 10000m, 0, Guid.Empty);
                db.ChapterEditions.Add(edition);
                db.ReaderWallets.Add(ReaderWallet.Create(reader.Id, 50000m));
                await db.SaveChangesAsync();
                readerId = reader.Id;
                chapterId = chapter.Id;
            }

            var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
            {
                await using var db = new PanelForgeDbContext(options);
                return await new UnlockChapterCommandHandler(db, new DefaultBankSettings())
                    .Handle(new UnlockChapterCommand(readerId, new UnlockChapterRequest(chapterId, ExpectedPriceVnd: 10000)), default);
            }));

            results.Should().OnlyContain(r => r.IsSuccess);
            await using var check = new PanelForgeDbContext(options);
            (await check.ReaderWallets.SingleAsync(w => w.UserId == readerId)).BalanceVnd.Should().Be(40000m);
            (await check.ChapterEntitlements.CountAsync(e => e.UserId == readerId)).Should().Be(1);
            (await check.PaymentTransactions.CountAsync(t => t.UserId == readerId && t.Type == PaymentTransactionType.ChapterUnlock))
                .Should().Be(1);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(PostgresTestConnection.Admin);
            await admin.OpenAsync();
            await new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{dbName}\" WITH (FORCE);", admin).ExecuteNonQueryAsync();
        }
    }
}
