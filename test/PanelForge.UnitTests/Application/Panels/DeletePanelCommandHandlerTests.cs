using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Panels.Commands.DeletePanel;
using PanelForge.Domain.Entities.Content;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Panels;

/// <summary>Xoá Panel: ô lưới giao việc là cấp Trang nên không chặn xoá Panel.</summary>
public class DeletePanelCommandHandlerTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Panel _panel = Panel.Create(Guid.NewGuid(), 1, 1, "{\"x\":0,\"y\":0,\"width\":10,\"height\":10}");

    public DeletePanelCommandHandlerTests()
    {
        _db.Panels.Add(_panel);
        _db.SaveChanges();
    }

    private Task<Result<bool>> Delete() =>
        new DeletePanelCommandHandler(_db).Handle(new DeletePanelCommand(_panel.Id, Guid.NewGuid()), default);

    [Fact]
    public async Task Handle_SoftDeletesPanel()
    {
        var result = await Delete();

        result.IsSuccess.Should().BeTrue();
        _db.Panels.Should().BeEmpty();
    }
}
