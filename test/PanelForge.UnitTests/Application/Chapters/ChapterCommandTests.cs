using PanelForge.Application.Common;
using FluentAssertions;
using Moq;
using PanelForge.Application.Features.Chapters.Commands.CreateChapter;
using PanelForge.Application.Features.Chapters.Commands.DeleteChapter;
using PanelForge.Application.Features.Chapters.Commands.UpdateChapter;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Chapters;

public class ChapterCommandTests
{
    private readonly Mock<IPanelForgeDbContext> _dbContextMock;

    public ChapterCommandTests()
    {
        _dbContextMock = new Mock<IPanelForgeDbContext>();
        // BR-34: ChapterEditions
        _dbContextMock.Setup(db => db.ChapterEditions).Returns(DbSetMockHelper.CreateDbSetMock(new List<ChapterEdition>()));
    }

    [Fact]
    public async Task CreateChapter_WhenSeriesExistsAndNumberNotDuplicate_ShouldCreateSuccessfully()
    {
        // Arrange
        var seriesId = Guid.NewGuid();
        var series = Series.Create(Guid.NewGuid(), "Manga", ReadingDirection.RightToLeft);
        typeof(Series).GetProperty("Id")!.SetValue(series, seriesId);

        var seriesDbSet = DbSetMockHelper.CreateDbSetMock(new List<Series> { series });
        var chaptersDbSet = DbSetMockHelper.CreateDbSetMock(new List<Chapter>());

        _dbContextMock.Setup(db => db.Series).Returns(seriesDbSet);
        _dbContextMock.Setup(db => db.Chapters).Returns(chaptersDbSet);
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var handler = new CreateChapterCommandHandler(_dbContextMock.Object);
        var command = new CreateChapterCommand(
            SeriesId: seriesId,
            UserId: Guid.NewGuid(),
            ChapterNumber: 1,
            Title: "Chapter 1: The Beginning",
            TargetReleaseDate: new DateOnly(2026, 12, 1)
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.ChapterNumber.Should().Be(1);
        result.Value.Title.Should().Be("Chapter 1: The Beginning");
    }

    [Theory]
    [InlineData("  An tìm thấy chìa khoá bạc.  ", "An tìm thấy chìa khoá bạc.")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public async Task CreateChapter_WithOutline_SavesItTrimmed_BlankMeansNone(string? outline, string? expected)
    {
        var seriesId = Guid.NewGuid();
        var series = Series.Create(Guid.NewGuid(), "Manga", ReadingDirection.RightToLeft);
        typeof(Series).GetProperty("Id")!.SetValue(series, seriesId);
        _dbContextMock.Setup(db => db.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series> { series }));
        _dbContextMock.Setup(db => db.Chapters).Returns(DbSetMockHelper.CreateDbSetMock(new List<Chapter>()));
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await new CreateChapterCommandHandler(_dbContextMock.Object).Handle(
            new CreateChapterCommand(seriesId, Guid.NewGuid(), 1, Outline: outline), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Outline.Should().Be(expected);
    }

    [Fact]
    public async Task CreateChapter_WhenNumberDuplicate_ShouldReturnFailure()
    {
        // Arrange
        var seriesId = Guid.NewGuid();
        var series = Series.Create(Guid.NewGuid(), "Manga", ReadingDirection.RightToLeft);
        typeof(Series).GetProperty("Id")!.SetValue(series, seriesId);

        var existingChapter = Chapter.Create(seriesId, 1, "Existing Chapter");
        var seriesDbSet = DbSetMockHelper.CreateDbSetMock(new List<Series> { series });
        var chaptersDbSet = DbSetMockHelper.CreateDbSetMock(new List<Chapter> { existingChapter });

        _dbContextMock.Setup(db => db.Series).Returns(seriesDbSet);
        _dbContextMock.Setup(db => db.Chapters).Returns(chaptersDbSet);

        var handler = new CreateChapterCommandHandler(_dbContextMock.Object);
        var command = new CreateChapterCommand(
            SeriesId: seriesId,
            UserId: Guid.NewGuid(),
            ChapterNumber: 1,
            Title: "Duplicate Chapter"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("đã tồn tại");
    }

    [Fact]
    public async Task UpdateChapter_WhenIncrementVersionIsTrue_ShouldIncrementVersionVector()
    {
        // Arrange
        var chapterId = Guid.NewGuid();
        var chapter = Chapter.Create(Guid.NewGuid(), 1, "Initial Chapter");
        typeof(Chapter).GetProperty("Id")!.SetValue(chapter, chapterId);

        var chaptersDbSet = DbSetMockHelper.CreateDbSetMock(new List<Chapter> { chapter });
        _dbContextMock.Setup(db => db.Chapters).Returns(chaptersDbSet);
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var handler = new UpdateChapterCommandHandler(_dbContextMock.Object);
        var command = new UpdateChapterCommand(
            ChapterId: chapterId,
            UserId: Guid.NewGuid(),
            Title: "Updated Title",
            TargetReleaseDate: null,
            IncrementVersion: true
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.VersionVector.Should().Be(1);
        result.Value.Title.Should().Be("Updated Title");
    }

    [Fact]
    public async Task DeleteChapter_WhenChapterExists_ShouldCallRemove()
    {
        // Arrange
        var chapterId = Guid.NewGuid();
        var chapter = Chapter.Create(Guid.NewGuid(), 1, "To Delete");
        typeof(Chapter).GetProperty("Id")!.SetValue(chapter, chapterId);
        var creatorId = Guid.NewGuid();
        chapter.CreatedBy = creatorId.ToString();

        var chapterList = new List<Chapter> { chapter };
        var chaptersDbSet = DbSetMockHelper.CreateDbSetMock(chapterList);
        _dbContextMock.Setup(db => db.Chapters).Returns(chaptersDbSet);
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        SetupEmptyChapterData();

        var handler = new DeleteChapterCommandHandler(_dbContextMock.Object);
        var command = new DeleteChapterCommand(chapterId, creatorId);

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        chapterList.Should().BeEmpty();
        _dbContextMock.Verify(m => m.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    private void SetupEmptyChapterData()
    {
        _dbContextMock.Setup(db => db.Pages).Returns(DbSetMockHelper.CreateDbSetMock(new List<Page>()));
        _dbContextMock.Setup(db => db.ScriptLines).Returns(DbSetMockHelper.CreateDbSetMock(new List<ScriptLine>()));
        _dbContextMock.Setup(db => db.ScriptVersions).Returns(DbSetMockHelper.CreateDbSetMock(new List<ScriptVersion>()));
        _dbContextMock.Setup(db => db.StageTasks).Returns(DbSetMockHelper.CreateDbSetMock(new List<PanelForge.Domain.Entities.Workflow.StageTask>()));
    }

    [Fact]
    public async Task DeleteChapter_WhenChapterHasPages_IsConflict()
    {
        var chapter = Chapter.Create(Guid.NewGuid(), 1, "Has data");
        var creatorId = Guid.NewGuid();
        chapter.CreatedBy = creatorId.ToString();
        _dbContextMock.Setup(db => db.Chapters).Returns(DbSetMockHelper.CreateDbSetMock(new List<Chapter> { chapter }));
        SetupEmptyChapterData();
        var page = (Page)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Page));
        typeof(Page).GetProperty("ChapterId")!.SetValue(page, chapter.Id);
        _dbContextMock.Setup(db => db.Pages).Returns(DbSetMockHelper.CreateDbSetMock(new List<Page> { page }));

        var result = await new DeleteChapterCommandHandler(_dbContextMock.Object)
            .Handle(new DeleteChapterCommand(chapter.Id, creatorId), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task DeleteChapter_ByWriterWhoDidNotCreateIt_IsForbidden()
    {
        var chapter = Chapter.Create(Guid.NewGuid(), 1, "Của Writer khác");
        chapter.CreatedBy = Guid.NewGuid().ToString();
        var chapterList = new List<Chapter> { chapter };
        _dbContextMock.Setup(db => db.Chapters).Returns(DbSetMockHelper.CreateDbSetMock(chapterList));
        SetupEmptyChapterData();

        var result = await new DeleteChapterCommandHandler(_dbContextMock.Object)
            .Handle(new DeleteChapterCommand(chapter.Id, Guid.NewGuid()), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        chapterList.Should().ContainSingle();
    }

    [Fact]
    public async Task DeleteChapter_ByStudioOwner_DeletesChapterCreatedByWriter()
    {
        var ownerId = Guid.NewGuid();
        var studio = PanelForge.Domain.Entities.Workspaces.StudioWorkspace.Create("Studio", ownerId);
        var series = Series.Create(studio.Id, "Manga", ReadingDirection.RightToLeft);
        var chapter = Chapter.Create(series.Id, 1, "Writer tạo");
        chapter.CreatedBy = Guid.NewGuid().ToString();
        var chapterList = new List<Chapter> { chapter };
        _dbContextMock.Setup(db => db.Chapters).Returns(DbSetMockHelper.CreateDbSetMock(chapterList));
        _dbContextMock.Setup(db => db.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series> { series }));
        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(
            new List<PanelForge.Domain.Entities.Workspaces.StudioWorkspace> { studio }));
        _dbContextMock.Setup(db => db.WorkspaceMembers).Returns(DbSetMockHelper.CreateDbSetMock(
            new List<PanelForge.Domain.Entities.Workspaces.WorkspaceMember>()));
        _dbContextMock.Setup(db => db.SeriesWorkSlots).Returns(DbSetMockHelper.CreateDbSetMock(new List<SeriesWorkSlot>()));
        SetupEmptyChapterData();

        var result = await new DeleteChapterCommandHandler(_dbContextMock.Object)
            .Handle(new DeleteChapterCommand(chapter.Id, ownerId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        chapterList.Should().BeEmpty();
    }
}
