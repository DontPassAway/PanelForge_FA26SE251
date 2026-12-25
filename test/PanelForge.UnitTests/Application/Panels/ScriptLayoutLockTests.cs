using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Pages.Commands.CreatePage;
using PanelForge.Application.Features.Pages.Commands.DeletePage;
using PanelForge.Application.Features.Pages.Commands.ReorderPage;
using PanelForge.Application.Features.Pages.Models;
using PanelForge.Application.Features.Panels.Commands.AssignPanelScriptLines;
using PanelForge.Application.Features.Panels.Commands.AutoAssignScriptLines;
using PanelForge.Application.Features.Panels.Commands.CreatePanel;
using PanelForge.Application.Features.Panels.Commands.DeletePanel;
using PanelForge.Application.Features.Panels.Commands.ReplacePageLayout;
using PanelForge.Application.Features.Panels.Commands.UpdatePanelCoordinates;
using PanelForge.Application.Features.Panels.Common;
using PanelForge.Application.Features.Panels.Models;
using PanelForge.Application.Features.Panels.Services;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Panels;

/// <summary>TASK-74.1: sau Gate 1 trang, khung và dòng gắn khung đi theo kịch bản; trước Gate 1 Artist không sửa bố cục.</summary>
public class ScriptLayoutLockTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Mock<IWorkspaceAuthorizationService> _auth = new();
    private readonly Mock<ICurrentUserService> _currentUser = new();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _artistId = Guid.NewGuid();
    private readonly Chapter _chapter;
    private readonly Page _page;
    private readonly Page _page2;
    private readonly List<Panel> _panels;
    private readonly ScriptLine _line;

    public ScriptLayoutLockTests()
    {
        var studio = StudioWorkspace.Create("Studio", _producerId);
        _db.StudioWorkspaces.Add(studio);
        var series = DomainSeries.Create(studio.Id, "Lantern", ReadingDirection.RightToLeft);
        _db.Series.Add(series);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(studio.Id, _artistId, WorkspaceRole.Member));
        _db.SeriesMembers.Add(SeriesMember.Create(series.Id, _artistId, WorkspaceRole.Artist));
        _chapter = Chapter.Create(series.Id, 1, "Lá thư");
        _db.Chapters.Add(_chapter);
        _page = Page.CreateNew(_chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        _page2 = Page.CreateNew(_chapter.Id, 2, LayoutFormat.StandardPage, 1200, 1800, 300);
        _db.Pages.AddRange(_page, _page2);
        _panels = Enumerable.Range(1, 3).Select(i => Panel.Create(_page.Id, i, i, "{}")).ToList();
        _db.Panels.AddRange(_panels);
        _line = ScriptLine.Create(_chapter.Id, 1, dialogueText: "Chào");
        _line.AssignToPanel(_panels[1].Id);
        _db.ScriptLines.Add(_line);
        _db.SaveChanges();

        _auth.Setup(a => a.GetSeriesMemberRoleAsync(_artistId, series.Id, It.IsAny<CancellationToken>())).ReturnsAsync(WorkspaceRole.Artist);
        _auth.Setup(a => a.GetSeriesMemberRoleAsync(_producerId, series.Id, It.IsAny<CancellationToken>())).ReturnsAsync(WorkspaceRole.Producer);
        foreach (var page in new[] { _page, _page2 })
            _pages.Setup(r => r.GetAsync(page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(page);
    }

    private void PassGate1()
    {
        _chapter.InProduction();
        _db.SaveChanges();
    }

    private Task<Result<PageDto>> CreatePage(Guid user) =>
        new CreatePageCommandHandler(_db, _pages.Object, new PassThroughUnitOfWork(), _auth.Object)
            .Handle(new CreatePageCommand(_chapter.Id, UserId: user), default);

    private Task<Result<bool>> DeletePage(Guid user)
    {
        _currentUser.Setup(c => c.UserId).Returns(user);
        return new DeletePageCommandHandler(_db, _pages.Object, new PassThroughUnitOfWork(), _currentUser.Object)
            .Handle(new DeletePageCommand(_page2.Id), default);
    }

    private Task<Result<PageDto>> ReorderPage(Guid user) =>
        new ReorderPageCommandHandler(_db, _pages.Object, new PassThroughUnitOfWork())
            .Handle(new ReorderPageCommand(_page2.Id, 1, user), default);

    private Task<Result<PanelDto>> CreatePanel(Guid user) =>
        new CreatePanelCommandHandler(_db, _auth.Object).Handle(new CreatePanelCommand(_page.Id, user), default);

    private Task<Result<bool>> DeletePanel(Guid user) =>
        new DeletePanelCommandHandler(_db).Handle(new DeletePanelCommand(_panels[2].Id, user), default);

    private Task<Result<IReadOnlyList<Guid>>> AssignLines(Guid user) =>
        new AssignPanelScriptLinesCommandHandler(_db).Handle(new AssignPanelScriptLinesCommand(_panels[0].Id, [_line.Id], user), default);

    private Task<Result<AutoAssignScriptLinesResult>> AutoAssign(Guid user) =>
        new AutoAssignScriptLinesCommandHandler(_db).Handle(new AutoAssignScriptLinesCommand(_page.Id, DryRun: false, user), default);

    private Task<Result<PanelDto>> MovePanel(Guid user) =>
        new UpdatePanelCoordinatesCommandHandler(_db).Handle(new UpdatePanelCoordinatesCommand(_panels[0].Id, user, "{\"x\":10}"), default);

    private Task<Result<PageLayoutDto>> ReplaceLayout(Guid user, params int[] panelNumbers) =>
        new ReplacePageLayoutCommandHandler(_db, _pages.Object, new PageLayoutReplacer(_db, _pages.Object, new PassThroughUnitOfWork()))
            .Handle(new ReplacePageLayoutCommand(_page.Id, user,
                panelNumbers.Select(n => new CreatePanelRequest { PanelNumber = n, BoundingBox = "{}" }).ToList()), default);

    private static void ShouldBeFrozen<T>(Result<T> result)
    {
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.ScriptFrozen);
        result.ErrorMessage.Should().Be(ScriptLayoutLock.FrozenMessage);
    }

    private static void ShouldBeArtistPreProduction<T>(Result<T> result)
    {
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        result.ErrorMessage.Should().Be(ScriptLayoutLock.PreProductionMessage);
    }

    [Fact]
    public async Task AfterGate1_NoRoleAddsDeletesOrReordersPages()
    {
        PassGate1();

        foreach (var user in new[] { _producerId, _artistId })
        {
            ShouldBeFrozen(await CreatePage(user));
            ShouldBeFrozen(await DeletePage(user));
            ShouldBeFrozen(await ReorderPage(user));
        }
        (await _db.Pages.CountAsync()).Should().Be(2);
        _page2.PageNumber.Should().Be(2);
    }

    [Fact]
    public async Task AfterGate1_NoRoleAssignsUnassignsOrAutoAssignsLines()
    {
        PassGate1();

        foreach (var user in new[] { _producerId, _artistId })
        {
            ShouldBeFrozen(await AssignLines(user));
            ShouldBeFrozen(await AutoAssign(user));
        }
        _line.PanelId.Should().Be(_panels[1].Id);
    }

    [Fact]
    public async Task AfterGate1_AutoAssignDryRun_StillPreviews()
    {
        PassGate1();

        (await new AutoAssignScriptLinesCommandHandler(_db)
            .Handle(new AutoAssignScriptLinesCommand(_page.Id, DryRun: true, _producerId), default)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task AfterGate1_NoRoleAddsOrDeletesPanels_ButPanelCoordinatesStayEditable()
    {
        PassGate1();

        ShouldBeFrozen(await CreatePanel(_producerId));
        ShouldBeFrozen(await DeletePanel(_producerId));
        (await _db.Panels.CountAsync(p => p.PageId == _page.Id)).Should().Be(3);
        (await MovePanel(_producerId)).IsSuccess.Should().BeTrue("người giữ bước Pencil vẫn chỉnh toạ độ khung (luật WorkScopeGuard)");
    }

    [Fact]
    public async Task AfterGate1_ReplaceLayout_MustKeepScriptPanels()
    {
        PassGate1();

        var more = await ReplaceLayout(_producerId, 1, 2, 3, 4);
        more.ErrorCode.Should().Be(ResultErrorCodes.ScriptFrozen);
        (await ReplaceLayout(_producerId, 1, 2)).ErrorCode.Should().Be(ResultErrorCodes.ScriptFrozen);
        (await ReplaceLayout(_producerId, 1, 2, 5)).ErrorCode.Should().Be(ResultErrorCodes.ScriptFrozen);
        _panels.Should().OnlyContain(p => !p.IsDeleted);
    }

    [Fact]
    public async Task AfterGate1_ReplaceLayout_SamePanels_KeepsLinesOnTheirPanelNumber()
    {
        PassGate1();

        var result = await ReplaceLayout(_producerId, 1, 2, 3);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var panelTwo = result.Value!.Panels.Single(p => p.PanelNumber == 2);
        panelTwo.ReadingOrder.Should().Be(2);
        _line.PanelId.Should().Be(panelTwo.Id, "dòng gắn khung số 2 đi theo khung số 2 dù thứ tự đọc đổi");
    }

    [Fact]
    public async Task BeforeGate1_ArtistIsBlockedFromEveryLayoutChange_WithTheSameReason()
    {
        ShouldBeArtistPreProduction(await CreatePage(_artistId));
        ShouldBeArtistPreProduction(await DeletePage(_artistId));
        ShouldBeArtistPreProduction(await ReorderPage(_artistId));
        ShouldBeArtistPreProduction(await CreatePanel(_artistId));
        ShouldBeArtistPreProduction(await DeletePanel(_artistId));
        ShouldBeArtistPreProduction(await MovePanel(_artistId));
        ShouldBeArtistPreProduction(await AssignLines(_artistId));
        ShouldBeArtistPreProduction(await AutoAssign(_artistId));
        ShouldBeArtistPreProduction(await ReplaceLayout(_artistId, 1, 2, 3));
    }

    [Fact]
    public async Task BeforeGate1_ProducerStillShapesPagesAndPanels()
    {
        (await CreatePanel(_producerId)).IsSuccess.Should().BeTrue();
        (await ReorderPage(_producerId)).IsSuccess.Should().BeTrue();
        (await AssignLines(_producerId)).IsSuccess.Should().BeTrue();
        _line.PanelId.Should().Be(_panels[0].Id);
    }

    /// <summary>ASG-04: dựng lại bố cục cũng là đổi toạ độ khung; chỉ khung thật sự đổi mới bị ghi vào phạm vi xem lại.</summary>
    [Fact]
    public async Task ReplaceLayout_AfterPencilApproved_MarksInkOutdated_ForChangedPanelsOnly()
    {
        PassGate1();
        var def = PipelineDefinition.Create(Guid.NewGuid(), "Pipeline", seriesId: _chapter.SeriesId);
        var pencilStage = PipelineStage.Create(def.Id, "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isInitial: true);
        var inkStage = PipelineStage.Create(def.Id, "Ink", "ink", 2, allowedRole: WorkspaceRole.Artist);
        var pencilLot = StageTaskLot.Create(_chapter.SeriesId, _chapter.Id, pencilStage.Id, _artistId, WorkspaceRole.Artist, _producerId, null, null);
        var inkLot = StageTaskLot.Create(_chapter.SeriesId, _chapter.Id, inkStage.Id, _artistId, WorkspaceRole.Artist, _producerId, null, null);
        var pencil = StageTask.Create(_chapter.SeriesId, _chapter.Id, pencilStage.Id, _page.Id);
        pencil.AssignTo(pencilLot.Id, prerequisitesApproved: true);
        pencil.Start(prerequisitesApproved: true);
        pencil.Submit(null, isApprovalGate: false);
        var ink = StageTask.Create(_chapter.SeriesId, _chapter.Id, inkStage.Id, _page.Id);
        ink.AssignTo(inkLot.Id, prerequisitesApproved: true);
        ink.Start(prerequisitesApproved: true);
        _db.AddRange(def, pencilStage, inkStage, pencilLot, inkLot, pencil, ink);
        await _db.SaveChangesAsync();

        (await ReplaceLayout(_producerId, 1, 2, 3)).IsSuccess.Should().BeTrue();
        ink.IsInputOutdated.Should().BeFalse("bố cục y nguyên");

        var result = await new ReplacePageLayoutCommandHandler(_db, _pages.Object, new PageLayoutReplacer(_db, _pages.Object, new PassThroughUnitOfWork()))
            .Handle(new ReplacePageLayoutCommand(_page.Id, _producerId,
            [
                new CreatePanelRequest { PanelNumber = 1, BoundingBox = """{"x":0.1,"y":0.1,"w":0.5,"h":0.3}""" },
                new CreatePanelRequest { PanelNumber = 2, BoundingBox = "{}" },
                new CreatePanelRequest { PanelNumber = 3, BoundingBox = "{}" }
            ]), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        ink.IsInputOutdated.Should().BeTrue();
        ink.FlaggedPanelIds.Should().Equal(_db.Panels.Single(p => p.PageId == _page.Id && p.PanelNumber == 1).Id);
    }
}
