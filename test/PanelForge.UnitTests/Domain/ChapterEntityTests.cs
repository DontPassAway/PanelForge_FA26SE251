using FluentAssertions;
using PanelForge.Domain.Entities.Content;
using Xunit;

namespace PanelForge.UnitTests.Domain;

public class ChapterEntityTests
{
    [Fact]
    public void Chapter_Create_ValidParameters_ShouldInstantiateProperly()
    {
        // Arrange & Act
        var seriesId = Guid.NewGuid();
        var targetDate = new DateOnly(2026, 12, 31);
        var chapter = Chapter.Create(seriesId, 1.5m, "The Beginning", targetDate);

        // Assert
        chapter.Should().NotBeNull();
        chapter.SeriesId.Should().Be(seriesId);
        chapter.ChapterNumber.Should().Be(1.5m);
        chapter.Title.Should().Be("The Beginning");
        chapter.TargetReleaseDate.Should().Be(targetDate);
        chapter.VersionVector.Should().Be(0);

        // Act increment version
        chapter.IncrementVersion();
        chapter.VersionVector.Should().Be(1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Chapter_Create_InvalidChapterNumber_ShouldThrowArgumentOutOfRangeException(decimal invalidNumber)
    {
        // Act
        Action act = () => Chapter.Create(Guid.NewGuid(), invalidNumber);

        // Assert
        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
