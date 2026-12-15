using FluentAssertions;
using Moq;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Panels.Commands.CreatePanel;
using PanelForge.Application.Features.Panels.Commands.UpdatePanelCoordinates;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Panels;

public class PanelAndElementCommandTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Page _page;

    public PanelAndElementCommandTests()
    {
        var series = DomainSeries.Create(Guid.NewGuid(), "S", ReadingDirection.RightToLeft);
        var chapter = Chapter.Create(series.Id, 1);
        _page = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        _db.Series.Add(series);
        _db.Chapters.Add(chapter);
        _db.Pages.Add(_page);
        _db.SaveChanges();
    }

    [Fact]
    public async Task CreatePanel_WhenPageExists_ShouldCreateWithPolygonCoordinates()
    {
        var result = await new CreatePanelCommandHandler(_db, Mock.Of<IWorkspaceAuthorizationService>()).Handle(
            new CreatePanelCommand(_page.Id, Guid.NewGuid(), PanelNumber: 1,
                BoundingBox: "{\"points\":[{\"x\":0,\"y\":0},{\"x\":100,\"y\":0},{\"x\":100,\"y\":100},{\"x\":0,\"y\":100}]}"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.PanelNumber.Should().Be(1);
        result.Value.BoundingBox.Should().Contain("points");
    }

    [Fact]
    public async Task CreatePanel_RecomputesReadingOrderOfWholePage_ByMangaDirection()
    {
        var left = Panel.Create(_page.Id, 1, 1, "{\"normalized\":{\"x\":0.02,\"y\":0.02,\"w\":0.47,\"h\":0.45}}");
        _db.Panels.Add(left);
        await _db.SaveChangesAsync();

        var result = await new CreatePanelCommandHandler(_db, Mock.Of<IWorkspaceAuthorizationService>()).Handle(
            new CreatePanelCommand(_page.Id, Guid.NewGuid(), BoundingBox: "{\"normalized\":{\"x\":0.51,\"y\":0.02,\"w\":0.47,\"h\":0.45}}"),
            CancellationToken.None);

        result.Value!.ReadingOrder.Should().Be(1);
        left.ReadingOrder.Should().Be(2);
    }

    [Fact]
    public async Task UpdatePanelCoordinates_UpdatesBox_AndRecomputesReadingOrder()
    {
        var panel = Panel.Create(_page.Id, 1, 3, "{}");
        _db.Panels.Add(panel);
        await _db.SaveChangesAsync();

        var result = await new UpdatePanelCoordinatesCommandHandler(_db).Handle(
            new UpdatePanelCoordinatesCommand(panel.Id, Guid.NewGuid(), "{\"x\":10,\"y\":20,\"w\":300,\"h\":400}"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.BoundingBox.Should().Be("{\"x\":10,\"y\":20,\"w\":300,\"h\":400}");
        result.Value.ReadingOrder.Should().Be(1);
    }
}
