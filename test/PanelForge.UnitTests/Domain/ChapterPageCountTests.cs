using FluentAssertions;
using PanelForge.Domain.Entities.Content;
using Xunit;

namespace PanelForge.UnitTests.Domain;

/// <summary>Spec V3 §14: PG-2 trần 100 trang, PG-3 số trang mục tiêu, PG-4 cảnh báo lệch ±20%; X1 quyền xoá chương.</summary>
public class ChapterPageCountTests
{
    [Fact]
    public void Create_DefaultsTargetTo20()
    {
        Chapter.Create(Guid.NewGuid(), 1m).TargetPageCount.Should().Be(20);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Create_TargetOutOfRange_Throws(int target)
    {
        var act = () => Chapter.Create(Guid.NewGuid(), 1m, targetPageCount: target);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void SetTargetPageCount_AfterGate1_Throws()
    {
        var chapter = Chapter.Create(Guid.NewGuid(), 1m);
        chapter.SubmitScript(Guid.NewGuid());
        chapter.StartProduction(Guid.NewGuid(), "hash");

        var act = () => chapter.SetTargetPageCount(30);

        act.Should().Throw<InvalidOperationException>();
        chapter.TargetPageCount.Should().Be(20);
    }

    [Fact]
    public void PageLimitError_Only101AndAbove()
    {
        Chapter.PageLimitError(100).Should().BeNull();
        Chapter.PageLimitError(101).Should().NotBeNull();
    }

    [Theory]
    [InlineData(16, false)]
    [InlineData(24, false)]
    [InlineData(15, true)]
    [InlineData(25, true)]
    [InlineData(2, true)]
    public void PageCountWarning_OutsideTwentyPercentOfTarget(int pages, bool warns)
    {
        var warning = Chapter.Create(Guid.NewGuid(), 1m).PageCountWarning(pages);
        (warning != null).Should().Be(warns);
    }

    [Fact]
    public void CanBeDeletedBy_WriterOnlyOwnChapter_ProducerAny()
    {
        var writer = Guid.NewGuid();
        var chapter = Chapter.Create(Guid.NewGuid(), 1m);
        chapter.CreatedBy = writer.ToString();

        chapter.CanBeDeletedBy(writer, isProducer: false).Should().BeTrue();
        chapter.CanBeDeletedBy(Guid.NewGuid(), isProducer: false).Should().BeFalse();
        chapter.CanBeDeletedBy(Guid.NewGuid(), isProducer: true).Should().BeTrue();
    }
}
