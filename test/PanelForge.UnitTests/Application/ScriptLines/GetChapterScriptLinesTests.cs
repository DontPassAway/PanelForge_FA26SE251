using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.ScriptLines.Queries.GetChapterScriptLines;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.ScriptLines;

public class GetChapterScriptLinesTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IWorkspaceAuthorizationService> _auth = new();
    private readonly Chapter _chapter;
    private readonly Chapter _otherChapter;
    private readonly Guid _writerId = Guid.NewGuid();

    public GetChapterScriptLinesTests()
    {
        var studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
        var series = DomainSeries.Create(studio.Id, "Manga", ReadingDirection.RightToLeft);
        _chapter = Chapter.Create(series.Id, 1, "Chương 1");
        _otherChapter = Chapter.Create(series.Id, 2, "Chương 2");
        _db.AddRange(studio, series, _chapter, _otherChapter);
        _db.SaveChanges();
        _auth.Setup(a => a.GetSeriesMemberRoleAsync(_writerId, series.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(WorkspaceRole.Writer);
    }

    private Task<Result<IReadOnlyList<ChapterScriptLineDto>>> Get(Guid chapterId, Guid userId) =>
        new GetChapterScriptLinesQueryHandler(_db, _auth.Object).Handle(new GetChapterScriptLinesQuery(chapterId, userId), default);

    [Fact]
    public async Task ReturnsOnlyThisChaptersLines_InOrder_WithPanelPlacement()
    {
        var page = Page.CreateNew(_chapter.Id, 3, LayoutFormat.StandardPage, 1000, 1500, 300);
        var panel = Panel.Create(page.Id, 2, 1);
        var placed = ScriptLine.Create(_chapter.Id, 2, "Đứng lại!", speakerLabel: "An");
        placed.AssignToPanel(panel.Id);
        var unplaced = ScriptLine.Create(_chapter.Id, 1, stageDirection: "Trời mưa.");
        _db.AddRange(page, panel, placed, unplaced, ScriptLine.Create(_otherChapter.Id, 1, "Chương khác"));
        await _db.SaveChangesAsync();

        var lines = (await Get(_chapter.Id, _writerId)).Value!;

        lines.Select(l => l.Id).Should().Equal(unplaced.Id, placed.Id);
        lines[0].PageId.Should().BeNull();
        lines[1].Should().Match<ChapterScriptLineDto>(l =>
            l.PanelId == panel.Id && l.PageId == page.Id && l.PageNumber == 3 && l.PanelNumber == 2);
    }

    [Fact]
    public async Task NonMember_IsForbidden_AndUnknownChapter_IsNotFound()
    {
        (await Get(_chapter.Id, Guid.NewGuid())).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await Get(Guid.NewGuid(), _writerId)).ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }
}
