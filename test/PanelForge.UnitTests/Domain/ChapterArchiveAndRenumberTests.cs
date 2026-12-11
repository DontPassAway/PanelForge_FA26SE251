using FluentAssertions;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using Xunit;

namespace PanelForge.UnitTests.Domain;

/// <summary>SCR-43 (D9a) đổi số chương chỉ khi PreProduction; REL-11 (D3) lưu trữ / khôi phục chương.</summary>
public class ChapterArchiveAndRenumberTests
{
    private static Chapter InProduction()
    {
        var chapter = Chapter.Create(Guid.NewGuid(), 3m);
        chapter.SubmitScript(Guid.NewGuid());
        chapter.StartProduction(Guid.NewGuid(), "hash");
        return chapter;
    }

    [Fact]
    public void Renumber_PreProduction_AcceptsHalfChapter()
    {
        var chapter = Chapter.Create(Guid.NewGuid(), 12m);
        chapter.Renumber(12.5m);
        chapter.ChapterNumber.Should().Be(12.5m);
    }

    [Fact]
    public void Renumber_InProduction_Throws()
    {
        var chapter = InProduction();
        var act = () => chapter.Renumber(4m);
        act.Should().Throw<InvalidOperationException>();
        chapter.ChapterNumber.Should().Be(3m);
    }

    [Fact]
    public void Archive_ThenRestore_ReturnsToPreviousStatus()
    {
        var chapter = InProduction();
        var userId = Guid.NewGuid();

        chapter.Archive(userId, DateTime.UtcNow);
        chapter.Status.Should().Be(ChapterStatus.Archived);
        chapter.ArchivedById.Should().Be(userId);
        chapter.IsContentEditable.Should().BeFalse();

        chapter.RestoreFromArchive();
        chapter.Status.Should().Be(ChapterStatus.InProduction);
        chapter.ArchivedAt.Should().BeNull();
    }

    [Fact]
    public void Archive_Twice_Throws()
    {
        var chapter = Chapter.Create(Guid.NewGuid(), 1m);
        chapter.Archive(Guid.NewGuid(), DateTime.UtcNow);
        var act = () => chapter.Archive(Guid.NewGuid(), DateTime.UtcNow);
        act.Should().Throw<InvalidOperationException>();
    }
}
