using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Commands.CreateBibleEntry;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.Chapters.Commands.FreezeScript;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.Pages.Commands.TogglePageContentReady;
using PanelForge.Application.Features.ScriptLines.Models;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.ScriptLines;

/// <summary>
/// V2.5 Unit Tests: Dynamic Entity Linking, Stub Auto-Matching, Per-Page Content-Ready và Targeted Impact Scope (Phụ lục A DS01 & DS04).
/// </summary>
public class DynamicEntityLinkingAndScriptFlowTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IWorkspaceAuthorizationService> _auth = new();
    private readonly Mock<IMediator> _mediator = new();
    private readonly StudioWorkspace _studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Scene _scene;
    private readonly Page _page;
    private readonly Panel _panel1;
    private readonly Panel _panel2;
    private readonly ScriptLine _line1;
    private readonly ScriptLine _line2;
    private readonly SeriesBible _bible;
    private readonly Guid _writer = Guid.NewGuid();
    private readonly Guid _producer = Guid.NewGuid();
    private readonly Guid _artist = Guid.NewGuid();

    public DynamicEntityLinkingAndScriptFlowTests()
    {
        _series = DomainSeries.Create(_studio.Id, "Manga V2.5", ReadingDirection.RightToLeft);
        _chapter = Chapter.Create(_series.Id, 1);
        _scene = Scene.Create(_chapter.Id, 1);
        _page = Page.CreateNew(_chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        _panel1 = Panel.Create(_page.Id, 1, 1, "0,0,600,900");
        _panel2 = Panel.Create(_page.Id, 2, 2, "600,0,600,900");

        _line1 = ScriptLine.Create(_scene.Id, 1, "Lời thoại panel 1", "Chỉ dẫn 1");
        _line1.AssignToPanel(_panel1.Id);
        _line2 = ScriptLine.Create(_scene.Id, 2, "Lời thoại panel 2", "Chỉ dẫn 2");
        _line2.AssignToPanel(_panel2.Id);

        _bible = SeriesBible.Create(_series.Id, _studio.Id, "Series Bible", "Mô tả");

        _db.StudioWorkspaces.Add(_studio);
        _db.Series.Add(_series);
        _db.Chapters.Add(_chapter);
        _db.Scenes.Add(_scene);
        _db.Pages.Add(_page);
        _db.Panels.AddRange(_panel1, _panel2);
        _db.ScriptLines.AddRange(_line1, _line2);
        _db.SeriesBibles.Add(_bible);
        _db.SaveChanges();

        _auth.Setup(a => a.GetMemberRoleAsync(_writer, _studio.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(WorkspaceRole.Writer);
        _auth.Setup(a => a.GetSeriesMemberRoleAsync(_writer, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(WorkspaceRole.Writer);
        _auth.Setup(a => a.GetMemberRoleAsync(_producer, _studio.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(WorkspaceRole.Producer);
        _auth.Setup(a => a.GetSeriesMemberRoleAsync(_producer, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(WorkspaceRole.Producer);
    }

    [Fact]
    public async Task CreateBibleEntry_AutoMatching_RemapsExistingStubLinks()
    {
        // Arrange: Tạo trước 1 Stub Entity cho "Akira" và liên kết vào dòng 1
        var stub = BibleEntry.CreateStub(_bible.Id, BibleEntryCategory.Character, "Akira");
        _db.BibleEntries.Add(stub);
        var stubLink = ScriptLineBibleLink.Create(_line1.Id, stub.Id);
        _db.ScriptLineBibleLinks.Add(stubLink);
        await _db.SaveChangesAsync();

        var createHandler = new CreateBibleEntryCommandHandler(_db);
        var command = new CreateBibleEntryCommand(
            SeriesId: _series.Id,
            Category: BibleEntryCategory.Character,
            Code: "CHR_AKIRA",
            Name: "Akira",
            Description: "Nhân vật chính thức Akira",
            UserId: _producer
        );

        // Act: Tạo BibleEntry chính thức
        var createResult = await createHandler.Handle(command, default);

        // Assert
        createResult.IsSuccess.Should().BeTrue();
        var formalEntryId = createResult.Value!.Id;
        formalEntryId.Should().Be(stub.Id);

        // Link vẫn trỏ tới cùng ID vì stub được định nghĩa tại chỗ.
        var updatedLink = await _db.ScriptLineBibleLinks.FirstAsync(l => l.ScriptLineId == _line1.Id);
        updatedLink.BibleEntryId.Should().Be(formalEntryId);

        // Stub trở thành entry chính thức.
        var definedEntry = await _db.BibleEntries.FirstAsync(e => e.Id == stub.Id);
        definedEntry.IsStub.Should().BeFalse();
        definedEntry.Name.Should().Be("Akira");
    }

    [Fact]
    public async Task Page_ContentReady_Toggle_WorksForWriter()
    {
        // Arrange
        var markHandler = new MarkPageContentReadyCommandHandler(_db, _auth.Object);
        var unmarkHandler = new UnmarkPageContentReadyCommandHandler(_db, _auth.Object);

        // Act 1: Đánh dấu Content-Ready
        var markResult = await markHandler.Handle(
            new MarkPageContentReadyCommand(_chapter.Id, _page.Id, _writer), default);

        markResult.IsSuccess.Should().BeTrue();
        markResult.Value!.IsContentReady.Should().BeTrue();
        markResult.Value!.ContentReadyById.Should().Be(_writer);

        var pageDb = await _db.Pages.FirstAsync(p => p.Id == _page.Id);
        pageDb.IsContentReady.Should().BeTrue();
        pageDb.ContentReadyAt.Should().NotBeNull();

        // Act 2: Hủy cờ Content-Ready
        var unmarkResult = await unmarkHandler.Handle(
            new UnmarkPageContentReadyCommand(_chapter.Id, _page.Id, _writer), default);

        unmarkResult.IsSuccess.Should().BeTrue();
        unmarkResult.Value!.IsContentReady.Should().BeFalse();

        pageDb = await _db.Pages.FirstAsync(p => p.Id == _page.Id);
        pageDb.IsContentReady.Should().BeFalse();
    }
}

