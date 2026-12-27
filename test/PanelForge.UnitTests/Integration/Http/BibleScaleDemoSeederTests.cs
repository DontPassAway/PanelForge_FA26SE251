using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Features.Bible.Queries.GetBibleDesignQueue;
using PanelForge.Application.Features.Chapters.Queries.GetChapterReadiness;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Persistence.Seeders;

namespace PanelForge.UnitTests.Integration.Http;

/// <summary>
/// Seeder demo plan 42 chạy qua command thật trên Postgres: kiểm trạng thái 42A §7 và chạy lại không tạo trùng.
/// </summary>
[Collection(PostgresCollection.Name)]
public class BibleScaleDemoSeederTests(PanelForgeApiFactory factory) : IClassFixture<PanelForgeApiFactory>
{
    private static readonly Guid Producer = Guid.Parse("c4200000-0000-0000-0000-000000000001");
    private static readonly Guid Artist = Guid.Parse("c4200000-0000-0000-0000-000000000003");
    private static readonly Guid Editor = Guid.Parse("c4200000-0000-0000-0000-000000000004");
    private static readonly Guid Ch2 = Guid.Parse("c4200000-0000-0000-0000-000000002002");
    private static readonly Guid Ch3 = Guid.Parse("c4200000-0000-0000-0000-000000002003");

    [Fact]
    public async Task Seed_BuildsDemoState_AndRerunIsNoOp()
    {
        (await SeedAsync()).Should().BeTrue();
        (await SeedAsync()).Should().BeFalse();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var seriesId = BibleScaleDemoSeeder.SeriesId;

        var chapters = await db.Chapters.Where(c => c.SeriesId == seriesId).OrderBy(c => c.ChapterNumber).ToListAsync();
        chapters.Select(c => c.ScriptStatus).Should().Equal(ScriptStatus.Frozen, ScriptStatus.InReview, ScriptStatus.InReview);
        chapters[0].Status.Should().Be(ChapterStatus.InProduction);

        // BR-06: Artist không giữ Review, Editor không giữ Artwork.
        var slots = await db.SeriesWorkSlots.Where(s => s.SeriesId == seriesId && s.EndedAt == null).ToListAsync();
        slots.Should().NotContain(s => s.UserId == Artist && s.WorkType == WorkType.Review);
        slots.Should().NotContain(s => s.UserId == Editor && s.WorkType == WorkType.Artwork);

        var bibleId = await db.SeriesBibles.Where(b => b.SeriesId == seriesId).Select(b => b.Id).SingleAsync();
        (await db.BibleEntries.CountAsync(e => e.SeriesBibleId == bibleId)).Should().Be(14);

        var ch2 = (await sender.Send(new GetChapterReadinessQuery(Ch2, Producer))).Value!;
        ch2.CanStartProduction.Should().BeFalse();
        ch2.Bible.EntityCount.Should().Be(4);
        ch2.Bible.InheritedCount.Should().Be(2);
        ch2.Bible.BlockingCount.Should().Be(2);
        ch2.Bible.OtherEntryCount.Should().Be(10);

        var ch3 = (await sender.Send(new GetChapterReadinessQuery(Ch3, Producer))).Value!;
        ch3.Bible.EntityCount.Should().Be(3);
        ch3.Bible.InheritedCount.Should().Be(1);

        var queue = (await sender.Send(new GetBibleDesignQueueQuery(seriesId))).Value!;
        queue.Take(2).Select(i => i.Name).Should().BeEquivalentTo(["Kuro", "Lính gác A"]);
        queue.Skip(2).Take(2).Select(i => i.Name).Should().BeEquivalentTo(["Bà Lam Khói", "Chợ Ngầm"]);
        queue.Single(i => i.Name == "Kuro").AssignedArtistUserId.Should().Be(Artist);
        queue.Select(i => i.Name).Should().NotContain(["Hạ Vân", "Ấn muối"]);
    }

    private async Task<bool> SeedAsync()
    {
        using var scope = factory.Services.CreateScope();
        return await BibleScaleDemoSeeder.SeedAsync(
            scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>(),
            scope.ServiceProvider.GetRequiredService<ISender>(),
            scope.ServiceProvider.GetRequiredService<IPasswordHasher>());
    }
}
