using FluentAssertions;
using Moq;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Workspaces;

/// <summary>Dọn gợi ý người duyệt khi Editor rời vai trò (N5).</summary>
public class ReleaseReviewerTests
{
    private readonly Mock<IPanelForgeDbContext> _db = new();

    [Fact]
    public async Task ReleaseReviewer_ReturnsUnderReviewToQueue_AndLeavesOtherReviewersAlone()
    {
        var editor = Guid.NewGuid();
        var otherEditor = Guid.NewGuid();
        var seriesId = Guid.NewGuid();
        StageTask Reviewing(Guid reviewer)
        {
            var t = StageTask.Create(seriesId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            t.AssignTo(Guid.NewGuid(), true);
            t.Start(true);
            t.Submit(null, true);
            t.OpenReview(reviewer);
            return t;
        }
        var mine = Reviewing(editor);
        var theirs = Reviewing(otherEditor);
        _db.Setup(d => d.StageTasks).Returns(DbSetMockHelper.CreateDbSetMock(new List<StageTask> { mine, theirs }));

        await TaskGridRules.ReleaseReviewerAsync(_db.Object, editor, [seriesId], default);

        mine.Status.Should().Be(StageTaskStatus.Submitted);
        mine.ReviewerUserId.Should().BeNull();
        theirs.Status.Should().Be(StageTaskStatus.UnderReview);
        theirs.ReviewerUserId.Should().Be(otherEditor);
    }
}