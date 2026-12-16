using FluentAssertions;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;
using Xunit;

namespace PanelForge.UnitTests.Domain;

/// <summary>Spec V3 §7.3, §7.7: luật arc trong entity (A2, A3, A6, T1, T3).</summary>
public class StoryArcTests
{
    private static readonly Guid SeriesId = Guid.NewGuid();

    private static Chapter FrozenChapter(decimal number)
    {
        var c = Chapter.Create(SeriesId, number);
        c.SubmitScript(Guid.NewGuid());
        c.StartProduction(Guid.NewGuid(), "hash");
        return c;
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithoutTitle_Throws(string title) =>
        FluentActions.Invoking(() => StoryArc.Create(SeriesId, title, null, 1)).Should().Throw<ArgumentException>();

    [Fact]
    public void LengthLimits_FollowT3()
    {
        FluentActions.Invoking(() => StoryArc.Create(SeriesId, new string('a', 151), null, 1)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => StoryArc.Create(SeriesId, "Arc", new string('a', 501), 1)).Should().Throw<ArgumentException>();
        var arc = StoryArc.Create(SeriesId, new string('a', 150), new string('a', 500), 1);
        arc.Status.Should().Be(StoryArcStatus.Planned);

        var chapter = Chapter.Create(SeriesId, 1);
        FluentActions.Invoking(() => chapter.SetStoryTime(1, new string('a', 101))).Should().Throw<ArgumentException>();
        chapter.SetStoryTime(3, "  Mùa đông  ");
        chapter.StoryTimeLabel.Should().Be("Mùa đông");
        chapter.InStoryOrder.Should().Be(3);
    }

    [Fact]
    public void Close_EmptyArc_IsBlocked()
    {
        var arc = StoryArc.Create(SeriesId, "Arc", null, 1);
        FluentActions.Invoking(() => arc.Close([])).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Close_WithChapterNotFrozen_IsBlocked()
    {
        var arc = StoryArc.Create(SeriesId, "Arc", null, 1);
        FluentActions.Invoking(() => arc.Close([FrozenChapter(1), Chapter.Create(SeriesId, 2)]))
            .Should().Throw<InvalidOperationException>().WithMessage("*2*");
        arc.Status.Should().Be(StoryArcStatus.Planned);
    }

    [Fact]
    public void Close_AllFrozen_ThenReopenNeedsReason()
    {
        var arc = StoryArc.Create(SeriesId, "Arc", null, 1);
        arc.Close([FrozenChapter(1), FrozenChapter(2)]);
        arc.Status.Should().Be(StoryArcStatus.Closed);

        FluentActions.Invoking(() => arc.Reopen(" ")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => arc.Reopen(new string('a', 501))).Should().Throw<ArgumentException>();
        arc.Reopen("Thêm chương ngoại truyện");
        arc.Status.Should().Be(StoryArcStatus.Active);
        arc.ReopenReason.Should().Be("Thêm chương ngoại truyện");
    }

    [Fact]
    public void Reopen_NotClosed_IsBlocked() =>
        FluentActions.Invoking(() => StoryArc.Create(SeriesId, "Arc", null, 1).Reopen("lý do"))
            .Should().Throw<InvalidOperationException>();

    [Fact]
    public void Link_OtherSeriesOrClosedArc_IsBlocked()
    {
        var arc = StoryArc.Create(SeriesId, "Arc", null, 1);
        FluentActions.Invoking(() => arc.Link(Chapter.Create(Guid.NewGuid(), 1))).Should().Throw<ArgumentException>();

        arc.Close([FrozenChapter(1)]);
        FluentActions.Invoking(() => arc.Link(Chapter.Create(SeriesId, 2))).Should().Throw<InvalidOperationException>();
    }
}
