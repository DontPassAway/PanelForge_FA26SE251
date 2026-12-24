using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Npgsql;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Catalog;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Queries.GetChapterEditions;
using PanelForge.Application.Features.Publisher.Localization;
using PanelForge.Application.Features.Publisher.Monetization;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherRevenue;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Integration;

/// <summary>
/// REL-12 GAP-01/03/05/06/07 trên Postgres thật: kiểm migration và mọi truy vấn LINQ mới dịch được sang SQL
/// (InMemory không phát hiện lỗi dịch truy vấn).
/// </summary>
[Collection(PostgresCollection.Name)]
public class MultilingualPublishingPostgresIntegrationTests
{
    private static async Task AdminSqlAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(PostgresTestConnection.Admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task EditionScheduling_Localization_CatalogLanguageFilter_AndRevenueByLanguage_RunOnPostgres()
    {
        var dbName = $"panelforge_it_{Guid.NewGuid():N}";
        await AdminSqlAsync($"CREATE DATABASE \"{dbName}\";");
        try
        {
            var options = new DbContextOptionsBuilder<PanelForgeDbContext>()
                .UseNpgsql(PostgresTestConnection.ForDatabase(dbName)).Options;
            await using var db = new PanelForgeDbContext(options);
            await db.Database.MigrateAsync();
            db.Database.HasPendingModelChanges().Should().BeFalse();

            var owner = User.Create("owner.ml@panelforge.local", "Owner ML");
            var publisher = User.Create("publisher.ml@panelforge.local", "Publisher ML");
            db.Users.AddRange(owner, publisher);
            var publisherId = publisher.Id;
            var studio = StudioWorkspace.Create("Studio Moon", owner.Id);
            db.StudioWorkspaces.Add(studio);
            var series = DomainSeries.Create(studio.Id, "Lưỡi Kiếm Trăng", ReadingDirection.RightToLeft, "Gốc", "Fantasy");
            series.SetLanguages("vi", ["vi", "en"]);
            db.Series.Add(series);
            var chapter = Chapter.Create(series.Id, 1, "Khởi đầu");
            typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(chapter, ChapterStatus.HandedOffAndPublished);
            typeof(Chapter).GetProperty(nameof(Chapter.PublishedAt))!.SetValue(chapter, DateTime.UtcNow.AddDays(-1));
            db.Chapters.Add(chapter);
            var vi = ChapterEdition.Create(chapter.Id, "vi", EditionStatus.Approved);
            vi.SetMonetization(false, 0m, 0, publisherId);
            vi.Publish(DateTime.UtcNow.AddDays(-1));
            var en = ChapterEdition.Create(chapter.Id, "en", EditionStatus.Approved);
            en.SetMonetization(false, 0m, 0, publisherId);
            en.HandOver(owner.Id);
            db.ChapterEditions.AddRange(vi, en);
            await db.SaveChangesAsync();

            // GAP-01: hẹn giờ bản EN → Catalog chưa thấy EN
            (await new PublishEditionCommandHandler(db).Handle(
                new PublishEditionCommand(chapter.Id, "en", publisherId, DateTime.UtcNow.AddDays(1)), default))
                .Value!.ScheduledPublishAt.Should().NotBeNull();
            var catalog = new GetPublicCatalogQueryHandler(db);
            (await catalog.Handle(new GetPublicCatalogQuery(Language: "en"), default)).Value!.TotalCount.Should().Be(0);
            (await new GetChapterManageQueryHandler(db).Handle(new GetChapterManageQuery(chapter.Id), default))
                .Value!.Languages.Single(l => l.Language == "en").IsAvailable.Should().BeFalse();

            // Hủy hẹn rồi phát hành ngay → EN lên Catalog
            (await new UnscheduleEditionCommandHandler(db).Handle(
                new UnscheduleEditionCommand(chapter.Id, "en", publisherId), default)).IsSuccess.Should().BeTrue();
            (await new PublishEditionCommandHandler(db).Handle(
                new PublishEditionCommand(chapter.Id, "en", publisherId), default)).IsSuccess.Should().BeTrue();

            // GAP-03: bản địa hóa tên bộ truyện / chương
            (await new SetSeriesEditionMetadataCommandHandler(db).Handle(new SetSeriesEditionMetadataCommand(
                series.Id, "en", "Moon Blade", "Original", [new EditionChapterTitleInput(chapter.Id, "Beginning")],
                publisherId), default)).IsSuccess.Should().BeTrue();

            // GAP-05: lọc ngôn ngữ + ngôn ngữ khả dụng + tên đã bản địa hóa
            var item = (await catalog.Handle(new GetPublicCatalogQuery(Language: "en"), default)).Value!.Items.Single();
            item.Title.Should().Be("Moon Blade");
            item.AvailableLanguages.Should().Equal("vi", "en");
            item.OriginalLanguage.Should().Be("vi");
            var detail = (await new GetPublicSeriesDetailQueryHandler(db, Mock.Of<ICurrentUserService>())
                .Handle(new GetPublicSeriesDetailQuery(series.Id, "en"), default)).Value!;
            detail.Chapters.Single().Title.Should().Be("Beginning");

            // GAP-07
            (await new GetChapterEditionsQueryHandler(db).Handle(new GetChapterEditionsQuery(chapter.Id), default))
                .Value!.Single(e => e.IsOriginal).LanguageCode.Should().Be("vi");

            // GAP-06: truy vấn doanh thu theo ngôn ngữ dịch được sang SQL
            var revenue = (await new GetPublisherRevenueQueryHandler(db)
                .Handle(new GetPublisherRevenueQuery(Language: "en"), default)).Value!;
            revenue.ByLanguage.Should().ContainSingle().Which.Language.Should().Be("en");
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await AdminSqlAsync($"DROP DATABASE IF EXISTS \"{dbName}\" WITH (FORCE);");
        }
    }
}
