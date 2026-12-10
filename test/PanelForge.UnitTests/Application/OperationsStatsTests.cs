using FluentAssertions;
using PanelForge.Application.Features.Admin.Queries.GetSystemStats;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Platform;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application;

public class OperationsStatsTests
{
    [Fact]
    public async Task CompletedWeeks_SeparateFailuresAndForecastOnlyWithHistory()
    {
        await using var db = InMemoryDb.Create();
        var studio = StudioWorkspace.Create("Alpha", Guid.NewGuid(), 1000);
        var unlimited = StudioWorkspace.Create("Beta", Guid.NewGuid());
        var mail = EmailDeliveryLog.Create("example@example.org", "Test", "Hello", false, null, null, null, null);
        db.AddRange(studio, unlimited, mail);
        var now = DateTime.UtcNow.Date;
        foreach (var workspace in new[] { studio, unlimited })
        {
            var first = Asset.Create(workspace.Id, new string('a', 64), 100, "image/png");
            var second = Asset.Create(workspace.Id, new string('b', 64), 100, "image/png");
            db.AddRange(first, second);
            await db.SaveChangesAsync();
            workspace.CreatedAt = now.AddDays(-60);
            first.CreatedAt = now.AddDays(-12);
            second.CreatedAt = now.AddDays(-8);
        }
        mail.CreatedAt = now.AddDays(-8);
        await db.SaveChangesAsync();
        var result = await new GetSystemStatsQueryHandler(db).Handle(new GetSystemStatsQuery(), default);
        var stats = result.Value!;
        stats.Weeks!.Should().HaveCount(8);
        stats.Weeks!.Sum(x => x.RetainedBytes).Should().Be(400);
        stats.Weeks!.Sum(x => x.EmailsFailed).Should().Be(1);
        stats.Forecasts!.Single().DaysLeft.Should().Be(140);
        stats.Forecasts!.Single().WorkspaceId.Should().Be(studio.Id);
        var handler = new GetSystemStatsQueryHandler(db);
        var today = DateOnly.FromDateTime(now);
        var range = (await handler.Handle(new(today.AddDays(-6), today), default)).Value!;
        range.Weeks!.Should().HaveCount(7);
        range.Weeks!.Sum(x => x.EmailsFailed).Should().Be(0);
        range.Forecasts!.Single().DaysLeft.Should().Be(140);
        (await handler.Handle(new(today, today.AddDays(-1)), default)).IsSuccess.Should().BeFalse();
    }
}
