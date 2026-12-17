using FluentAssertions;
using PanelForge.Application.Features.Chapters.Commands.UpdateChapter;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Chapters;

/// <summary>N2 (spec V3 §5.1): đổi số chương PreProduction trả các tuyến còn hẹn trả ở số cũ, không tự sửa tuyến.</summary>
public class UpdateChapterRenumberTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Chapter _chapter3;
    private readonly PlotThread _dueAt3;

    public UpdateChapterRenumberTests()
    {
        var series = DomainSeries.Create(Guid.NewGuid(), "Lantern", ReadingDirection.RightToLeft);
        var chapter1 = Chapter.Create(series.Id, 1, "Mở đầu");
        _chapter3 = Chapter.Create(series.Id, 3, "Lá thư");
        _dueAt3 = PlotThread.Create(series.Id, "Lá thư bí ẩn", PlotThreadKind.Foreshadowing, _writerId, new BeatAnchor(chapter1), 3);
        var dueAt5 = PlotThread.Create(series.Id, "Người lạ", PlotThreadKind.Foreshadowing, _writerId, new BeatAnchor(chapter1), 5);
        _db.AddRange(series, chapter1, _chapter3, _dueAt3, dueAt5);
        _db.SaveChanges();
    }

    [Fact]
    public async Task Renumber_ReturnsThreadsPointingAtOldNumber_WithoutChangingThem()
    {
        var result = await new UpdateChapterCommandHandler(_db).Handle(
            new UpdateChapterCommand(_chapter3.Id, _writerId, null, null, false, ChapterNumber: 3.5m), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.ChapterNumber.Should().Be(3.5m);
        result.Value.ThreadsPointingAtOldNumber.Should().Equal(new ThreadRefDto(_dueAt3.Id, "Lá thư bí ẩn"));
        _dueAt3.PlannedPayoffChapter.Should().Be(3);
    }

    [Fact]
    public async Task SameNumber_ReturnsEmptyList()
    {
        var result = await new UpdateChapterCommandHandler(_db).Handle(
            new UpdateChapterCommand(_chapter3.Id, _writerId, "Tên mới", null, false, ChapterNumber: 3), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.ThreadsPointingAtOldNumber.Should().BeEmpty();
    }
}
