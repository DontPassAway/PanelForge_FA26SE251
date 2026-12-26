using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Consistency.Commands.CheckPanelImageConsistency;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Consistency;

/// <summary>Artist tự chạy Vision cho panel trước khi nộp, nhưng chỉ trong series mình là Artist.</summary>
public sealed class CheckPanelImageConsistencyArtistTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IImageConsistencyService> _vision = new();
    private readonly Guid _workspaceId;
    private readonly Series _series;
    private readonly Panel _panel;

    public CheckPanelImageConsistencyArtistTests()
    {
        var workspace = StudioWorkspace.Create("Studio", Guid.NewGuid(), 10_000_000);
        _workspaceId = workspace.Id;
        _db.StudioWorkspaces.Add(workspace);
        _series = Series.Create(workspace.Id, "Manga", ReadingDirection.RightToLeft);
        _db.Series.Add(_series);
        var chapter = Chapter.Create(_series.Id, 1m, "Chương 1");
        _db.Chapters.Add(chapter);
        var page = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        _db.Pages.Add(page);
        _panel = Panel.Create(page.Id, 1, 1);
        _db.Panels.Add(_panel);
        _db.SaveChanges();

        _vision.Setup(v => v.CheckPanelConsistencyAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<decimal?>(),
                It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageConsistencyResultDto(_panel.Id, null, null, null, 0.9m, 0.75m, true, "Khớp", []));
    }

    private Guid Member(WorkspaceRole workspaceRole, WorkspaceRole? seriesRole)
    {
        var user = Guid.NewGuid();
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_workspaceId, user, workspaceRole));
        if (seriesRole is { } role) _db.SeriesWorkSlots.Add(TestSlot.Of(_series.Id, user, role));
        _db.SaveChanges();
        return user;
    }

    private Task<Result<ImageConsistencyResultDto>> Run(Guid user) =>
        new CheckPanelImageConsistencyCommandHandler(_db, _vision.Object)
            .Handle(new CheckPanelImageConsistencyCommand(_panel.Id, user, null, null), default);

    [Fact]
    public async Task ArtistOfSeries_CanCheckOwnPanel()
    {
        var r = await Run(Member(WorkspaceRole.Artist, WorkspaceRole.Artist));

        r.IsSuccess.Should().BeTrue();
        _vision.Verify(v => v.CheckPanelConsistencyAsync(_panel.Id, null, null, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ArtistNotInSeries_IsForbidden_AndSpendsNoQuota()
    {
        var r = await Run(Member(WorkspaceRole.Artist, seriesRole: null));

        r.IsSuccess.Should().BeFalse();
        r.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        _vision.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EditorOfSeries_CanCheck_EditorOfOtherSeriesCannot()
    {
        // Plan 41: vai Duyệt nằm ở khe của từng Series
        (await Run(Member(WorkspaceRole.Member, WorkspaceRole.Editor))).IsSuccess.Should().BeTrue();
        (await Run(Member(WorkspaceRole.Member, seriesRole: null))).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }
}
